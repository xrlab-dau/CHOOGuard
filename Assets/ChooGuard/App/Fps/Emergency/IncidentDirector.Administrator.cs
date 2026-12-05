// [AI-ATTRIBUTION-20261202] GPT-6.1-sol 활용 출처
// [AI] GPT-6.1-sol; 사용일 2026-11-25; 프롬프트 기록부 #23.
// 활용 범위: 자율모드 채점·행동 연동·관리자 생성 제어의 생성·수정 초안 및 결함 보완.
// [AI] GPT-6.1-sol; 사용일 2026-11-26; 프롬프트 기록부 #26.
// 활용 범위: 중복·지연 응답·일시정지·전환 상태 처리의 생성·수정 초안 및 결함 보완.
// [AI] GPT-6.1-sol; 사용일 2026-11-26; 프롬프트 기록부 #27.
// 활용 범위: F8 관리자 활성화 조건과 실행 환경 설정의 생성·수정 초안 및 결함 보완.
// 사용자 검토: 실제 조작에서 막히는 조건을 제보하고 수정 요구사항과 적용 범위를 판단했습니다.
// 세부 근거: 프롬프트 기록부의 해당 번호와 결과보고서 「AI 활용 코드 출처」 부록.
// [/AI-ATTRIBUTION-20261202]
using System;
using System.Collections.Generic;
using ChooGuard.App.Fps.Shell;
using UnityEngine;

namespace ChooGuard.App.Fps.Emergency
{
    public sealed partial class IncidentDirector
    {
        public static bool LocalAdministratorEnabled => UnityEngine.Application.isEditor ||
            string.Equals(Environment.GetEnvironmentVariable("CHOOGUARD_LOCAL_ADMIN"), "1", StringComparison.Ordinal);
        public bool NaturalGenerationPaused { get; private set; }
        public bool AdministratorIncident { get; private set; }
        int compositionEpoch;
        bool administratorCommitting;

        public bool CanUseAdministrator => LocalAdministratorEnabled && session != null && PracticeShift.Free && !SceneFlow.Loading && !Practicing && Stage != Phase.Ended;
        public bool CanStartAdministratorIncident => CanUseAdministrator && Stage == Phase.Calm && Main == null && composedOrigins.Count == 0;

        void InvalidateComposition()
        {
            compositionEpoch++;
            beat?.Dispose(); beat = null;
            candidates.Clear(); listed?.Clear(); drawn.Clear(); rates.Clear();
            judging = applying = beatWanted = false;
            integratedAt = session.ShiftSeconds;
            nextBeat = nextWatch = 0;
        }

        public bool SetNaturalGenerationPaused(bool paused, out string feedback)
        {
            feedback = "관리자는 자율 근무에서만 사용할 수 있습니다";
            if (!CanUseAdministrator) return false;
            if (!paused && AdministratorIncident) { feedback = "관리자 사건 대응 중에는 자연발생을 재개할 수 없습니다 · 새 근무에서 재개됩니다"; return false; }
            if (paused != NaturalGenerationPaused) { InvalidateComposition(); NaturalGenerationPaused = paused; }
            feedback = paused ? "자연발생 판단 중지 · 실제 사건과 기관 출동은 계속됩니다" : "자연발생 판단 재개";
            log.Add("관리자 · " + feedback);
            return true;
        }

        /// <summary>Synchronous commit on Unity's main thread. No second origin; callbacks from the old epoch cannot apply.</summary>
        public bool TryStartAdministratorIncident(PracticeLesson lesson, out string feedback)
        {
            feedback = "이미 대응 중이거나 종료된 근무입니다 · 기존 사건을 마치고 새 근무에서 실행하세요";
            if (!CanStartAdministratorIncident) return false;
            if (lesson != PracticeLesson.Fire && lesson != PracticeLesson.Cardiac) { feedback = "완성된 화재·심정지 상황만 선택할 수 있습니다"; return false; }
            if (world == null || crowd == null || session.Hands == null) { feedback = "역과 승객을 준비 중입니다"; return false; }
            Passenger subject = null;
            var eligible = new List<Passenger>();
            foreach (var person in crowd.People)
            {
                if (!Eligible(person) || person.Current == Passenger.Activity.InTrain || lesson == PracticeLesson.Fire && !person.CarriesPowerBank) continue;
                if (person.Body.Scripted || lesson == PracticeLesson.Cardiac && person.Body.Seat != PersonBody.SeatPhase.None) continue;
                var offset = person.transform.position - PlayerPosition;
                if (Mathf.Abs(offset.y) > 3f) continue;
                eligible.Add(person);
            }
            Vector3 playerPosition = PlayerPosition;
            eligible.Sort((a, b) => (a.transform.position - playerPosition).sqrMagnitude.CompareTo((b.transform.position - playerPosition).sqrMagnitude));
            var start = StationWorld.OnNavMesh(playerPosition);
            foreach (var person in eligible)
            {
                var approach = StationWorld.OnNavMesh(person.transform.position);
                if (world.IsClosed(approach, 1) || float.IsInfinity(world.PathLength(start, approach))) continue;
                subject = person;
                break;
            }
            if (subject == null) { feedback = lesson == PracticeLesson.Fire ? "같은 층에서 이동 가능한 보조배터리 승객을 찾지 못했습니다 · 이동 후 다시 실행하세요" : "같은 층에서 이동 가능한 승객을 찾지 못했습니다 · 이동 후 다시 실행하세요"; return false; }
            var chosen = Bound(subject, p => Eligible(p) ? lesson == PracticeLesson.Fire ? Overheat(p) : Medical(p, ChestPain) : null);
            var fresh = chosen?.Recheck?.Invoke();
            if (fresh == null) { feedback = "대상 상태가 바뀌었습니다 · 다시 실행하세요"; return false; }
            bool previousPause = NaturalGenerationPaused;
            InvalidateComposition();
            NaturalGenerationPaused = true;
            AdministratorIncident = true;
            administratorCommitting = true;
            try { Execute(fresh, lesson == PracticeLesson.Fire ? .2f : 1f, 1, "local-administrator"); }
            finally { administratorCommitting = false; }
            if (Main == null || Stage != Phase.Incident)
            {
                AdministratorIncident = false; NaturalGenerationPaused = previousPause;
                feedback = "실제 현장 조건 때문에 생성하지 못했습니다 · 기존 근무는 보존했습니다";
                return false;
            }
            Know(Main, "개발자 사건 발생 알림");
            feedback = "개발자 사건 발생 · " + (lesson == PracticeLesson.Fire ? "소규모 화재" : "심정지·AED") + "\n위치: " + Main.Where + "\nM 지도 · 나침반과 이동 경로로 현장을 확인하세요";
            log.Add(feedback);
            session.PresentAdministratorIncident(Main, feedback);
            return true;
        }
    }
}

using System;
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

        public bool CanUseAdministrator => LocalAdministratorEnabled && session != null && PracticeShift.Free && !Practicing && Stage != Phase.Ended;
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
            float distance = float.PositiveInfinity;
            foreach (var person in crowd.People)
            {
                if (!Eligible(person) || person.Current == Passenger.Activity.InTrain || lesson == PracticeLesson.Fire && !person.CarriesPowerBank) continue;
                if (person.Body.Scripted || lesson == PracticeLesson.Cardiac && person.Body.Seat != PersonBody.SeatPhase.None) continue;
                var offset = person.transform.position - PlayerPosition;
                if (Mathf.Abs(offset.y) > 3f) continue;
                float candidateDistance = offset.sqrMagnitude;
                if (candidateDistance < distance) { distance = candidateDistance; subject = person; }
            }
            if (subject == null) { feedback = lesson == PracticeLesson.Fire ? "같은 층에 보조배터리를 가진 적합한 승객이 없습니다 · 이동 후 다시 실행하세요" : "같은 층에 적합한 승객이 없습니다 · 이동 후 다시 실행하세요"; return false; }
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
            feedback = "관리자 발생 · " + Main.Label + " · " + Main.Where + "\n자연발생은 이 근무가 끝날 때까지 중지됩니다";
            log.Add(feedback);
            session.Hud.Toast(feedback, 8f);
            return true;
        }
    }
}

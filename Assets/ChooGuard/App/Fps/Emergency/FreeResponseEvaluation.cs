// [AI-ATTRIBUTION-20261202] GPT-6.1-sol 활용 출처
// [AI] GPT-6.1-sol; 사용일 2026-11-25; 프롬프트 기록부 #23.
// 활용 범위: 자율모드 채점·행동 연동·관리자 생성 제어의 생성·수정 초안 및 결함 보완.
// 사용자 검토: 실제 조작에서 막히는 조건을 제보하고 수정 요구사항과 적용 범위를 판단했습니다.
// 세부 근거: 프롬프트 기록부의 해당 번호와 결과보고서 「AI 활용 코드 출처」 부록.
// [/AI-ATTRIBUTION-20261202]
using UnityEngine;

namespace ChooGuard.App.Fps.Emergency
{
    /// <summary>One independent incident per retained shift. Observes existing verbs; never starts a tutorial or controls its patient.</summary>
    public sealed class FreeResponseEvaluation
    {
        readonly EmergencySession session;
        float seconds, effectiveSpray;
        Facilities.CallPointButton[] callPoints;
        public Hazard Target { get; private set; }
        public ResponseAssessment Assessment { get; private set; }
        public FreeResponseEvaluation(EmergencySession owner) { session = owner; }

        public void Consider(Hazard hazard, bool administrator)
        {
            if (Assessment != null || hazard == null || hazard != session.Incidents.Main) return;
            bool fire = hazard is FireHazard f && !f.Aboard && !f.Electric && !f.Oil && f.FeedName == null;
            if (!fire && !(hazard is CollapseHazard c && c.NotBreathingNormally)) return;
            Target = hazard;
            Assessment = new ResponseAssessment(fire, administrator);
            RefreshAlarmRequirement();
            session.Log.Add("자율 평가 시작 · " + Assessment.Title + (administrator ? " · 관리자 발생" : " · 자연발생"));
        }
        public void Observe(Hazard target)
        {
            Consider(target, session.Incidents.AdministratorIncident);
            if (target == Target) Record(ResponseAction.Aware);
        }
        public bool Matches(Hazard target) => Assessment != null && target != null && target == Target;
        public void RefreshAlarmRequirement()
        {
            if (!(Target is FireHazard) || Assessment == null || Assessment.Has(ResponseAction.Alarm) || Assessment.Excluded(ResponseAction.Alarm)) return;
            if (session.Incidents.AlarmRinging) { Assessment.Exclude(ResponseAction.Alarm, "이미 화재경보가 작동 중"); return; }
            if (Assessment.Has(ResponseAction.Withdraw)) { Assessment.Exclude(ResponseAction.Alarm, "안전한 대피 전환 · 발신기 재접근 생략"); return; }
            callPoints ??= UnityEngine.Object.FindObjectsByType<Facilities.CallPointButton>(FindObjectsSortMode.None);
            foreach (var button in callPoints)
                if (button != null && button.enabled && button.gameObject.activeInHierarchy && !button.Pressed &&
                    button.GetComponentInChildren<Collider>() is Collider collider && collider.enabled && EquipmentAccess.TryVisibleBounds(button, out _)) return;
            Assessment.Exclude(ResponseAction.Alarm, "현재 장면에 조작 가능한 발신기가 없음");
        }
        public void Record(ResponseAction action)
        {
            if (Assessment == null) return;
            if (Assessment.Mark(action, seconds))
            {
                session.Log.Add("자율 평가 · " + action);
                session.RefreshGuide();
            }
        }
        public void Fire(ResponseAction action, Hazard target = null)
        {
            if (!(Target is FireHazard) || target != null && target != Target) return;
            Record(action);
        }
        public void Help(Hazard target)
        {
            if (!Matches(target)) return;
            if (Target is FireHazard) Fire(ResponseAction.Dispatch, target);
            else Record(ResponseAction.Help);
        }
        public void Report(Hazard target)
        {
            if (!Matches(target)) return;
            if (Target is FireHazard) Fire(ResponseAction.Report, target);
        }
        public string CheckPatient(CollapseHazard casualty)
        {
            if (casualty == null) return null;
            if (!Matches(casualty) || Assessment.Fire || !casualty.NotBreathingNormally || casualty.Treated) return null;
            if (!Assessment.Has(ResponseAction.Response))
            {
                Record(ResponseAction.Response);
                return "반응이 없습니다 · 119·AED 도움을 요청하고 호흡을 확인하세요 (환자에 E)";
            }
            if (!Assessment.Has(ResponseAction.Breathing))
            {
                Record(ResponseAction.Breathing);
                return "정상 호흡이 없습니다 · 손을 비우고 환자에 R로 가슴압박을 시작하세요";
            }
            return null;
        }
        public void Compressions(CollapseHazard casualty)
        {
            if (!Matches(casualty) || Assessment.Fire) return;
            if (casualty.Aed != null && (casualty.Aed.Current == AedProcedure.Stage.Analysing || casualty.Aed.Current == AedProcedure.Stage.ShockAdvised))
            { Assessment.Unsafe("AED 분석·충격 대기 중 환자 접촉"); return; }
            if (casualty.Aed != null && (casualty.Aed.Shocks > 0 || casualty.Aed.LastAdvice == false)) Record(ResponseAction.Decision);
            Record(ResponseAction.Compressions);
            if (Assessment.Has(ResponseAction.Decision)) Record(ResponseAction.Resume);
        }
        public void AedLift(CollapseHazard patient)
        {
            if (Matches(patient) && !Assessment.Fire) Assessment.Unsafe("사용 중인 AED를 들어 전원 끔");
        }
        public void EffectiveSpray(FireHazard fire, float dt)
        {
            if (!Matches(fire) || dt <= 0 || session.Player.IsPaused) return;
            effectiveSpray += dt;
            if (effectiveSpray >= 2 || fire.Extinguished) Fire(ResponseAction.Suppress, fire);
        }
        public string Withdraw()
        {
            if (!(Target is FireHazard fire) || Assessment == null || Assessment.Finalized) return "평가 중인 화재가 없습니다";
            if (!Assessment.Has(ResponseAction.Report) || !Assessment.Has(ResponseAction.Dispatch) || !Assessment.Has(ResponseAction.Evacuate)) return "먼저 화재 보고·119 요청과 대피 안내를 하세요";
            if (Vector3.Distance(session.Player.transform.position, fire.Position) < fire.DangerRadius + 2) return "위험 구역에서 벗어나 안전거리를 먼저 확보하세요";
            if (!Assessment.Has(ResponseAction.SprayStarted)) Assessment.Exclude(ResponseAction.Pin, "소화기 사용 없이 대피 전환");
            Record(ResponseAction.Withdraw);
            session.Hud.Radio.Push(Hud.RadioChannel.Self, "초기진화를 중단하고 안전거리를 확보했습니다. 승객 대피와 소방대 인계를 우선하겠습니다.");
            return "초기진화 중단·대피 전환을 보고했습니다";
        }
        public void Handover(Responder responder)
        {
            if (Assessment == null || responder == null) return;
            if (responder.Agency == (Assessment.Fire ? Agency.Fire : Agency.Medical))
            { Record(ResponseAction.Handover); Assessment.Freeze(); }
        }
        public void Tick(float dt)
        {
            if (session.Player == null || session.Player.IsPaused || dt <= 0) return;
            seconds += dt;
            if (Assessment == null) Consider(session.Incidents.Main, session.Incidents.AdministratorIncident);
            if (Assessment?.Excluded(ResponseAction.Alarm) == false) RefreshAlarmRequirement();
            if (!(Target is CollapseHazard patient) || Assessment == null || Assessment.Finalized) return;
            if (patient.Treated) return;
            if (!patient.NotBreathingNormally)
            {
                foreach (var action in new[] { ResponseAction.Compressions, ResponseAction.Delivered, ResponseAction.Power, ResponseAction.Pads, ResponseAction.Clear, ResponseAction.Decision, ResponseAction.Resume })
                    Assessment.Exclude(action, "정상 호흡 회복");
                return;
            }
            if (patient.AedAt >= 0) Record(ResponseAction.Delivered);
            var device = patient.Aed;
            if (device == null) return;
            if (device.Current != AedProcedure.Stage.Off) Record(ResponseAction.Power);
            if (device.Pads == AedProcedure.PadsNeeded) Record(ResponseAction.Pads);
            if (device.ClearCalls > 0) Record(ResponseAction.Clear);
            if (device.Shocks > 0 || device.LastAdvice == false) Record(ResponseAction.Decision);
        }
        public void Freeze() { Assessment?.Freeze(); }
        public string Report() => Assessment?.Report() ?? "화재·심정지 평가 대상 사건이 아직 없습니다.\n다른 종류의 사건은 이번 평가 범위에 포함되지 않습니다.\n\n평가 기준\n수행 50점 · 필수 선후관계 30점 · 주요 대응 시간 20점\n미수행 항목에는 점수를 주지 않습니다.\n\n화재\n경보·상황 보고·119 요청·대피 안내·소화기 조작·인계\n초기진화가 어렵다면 안전거리에서 대피 전환 보고를 인정합니다.\n인지 → 119 요청 / 대피 안내: 각각 게임 목표 60초\n\n심정지·AED\n반응 → 119·AED 요청 → 호흡 → 압박 → AED 지시 → 압박 재개·인계\n반응 → 도움 요청: 게임 목표 15초\n호흡 확인 → 첫 압박 / 분석·충격 → 재개: 각각 게임 목표 10초\n\n일시정지 중에는 평가 시간이 흐르지 않습니다.\n교육용 자체 배점·조작 목표이며 공식 의료·소방 합격 기준이 아닙니다.\n근거: 2025 한국 CPR 지침·AHA 성인 실기표·소방훈련 평가 체크리스트";
    }
}

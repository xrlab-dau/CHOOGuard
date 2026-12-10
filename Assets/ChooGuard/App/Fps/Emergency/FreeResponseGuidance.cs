// [AI-ATTRIBUTION-20261202] GPT-6.1-sol 활용 출처
// [AI] GPT-6.1-sol; 사용일 2026-11-26; 프롬프트 기록부 #28.
// 활용 범위: 다음 행동·장비 위치·도착 경계 안내의 생성·수정 초안 및 결함 보완.
// 사용자 검토: 실제 조작에서 막히는 조건을 제보하고 수정 요구사항과 적용 범위를 판단했습니다.
// 세부 근거: 프롬프트 기록부의 해당 번호와 결과보고서 「AI 활용 코드 출처」 부록.
// [/AI-ATTRIBUTION-20261202]
using System;
using System.Collections.Generic;
using ChooGuard.App.Fps.Facilities;
using ChooGuard.App.Fps.Shell;
using UnityEngine;

namespace ChooGuard.App.Fps.Emergency
{
    /// <summary>Reads actual free-shift actions. Never performs, scores or stages an action for the player.</summary>
    public sealed class FreeResponseGuidance
    {
        readonly EmergencySession session;
        readonly Waypoint waypoint = new Waypoint();
        readonly List<Vector3> trial = new List<Vector3>();
        readonly List<Component> candidates = new List<Component>();
        readonly List<Vector3> approaches = new List<Vector3>();
        Extinguisher[] extinguishers;
        CallPointButton[] callPoints;
        AedCabinet[] cabinets;
        Component selected;
        string selectedKind;
        Vector3 selectedApproach;
        GuideRoute planner;
        public string Instruction { get; private set; } = "";
        public bool HoldPosition { get; private set; }
        public bool TargetsEquipment(Hazard target) => ReferenceEquals(target, waypoint) && waypoint.HasApproach;
        public bool EquipmentInReach => selected != null && EquipmentAccess.CanSeeAndReach(selected, session.Player, session.Player.transform.position);

        public FreeResponseGuidance(EmergencySession session) { this.session = session; }

        public bool TryGetTarget(out Hazard target)
        {
            target = null; Instruction = ""; HoldPosition = false;
            var evaluation = session.Evaluation;
            var score = evaluation?.Assessment;
            if (!GameSettings.Guided || score == null || score.Finalized || !session.Incidents.PlayerKnowsIncident) return false;
            target = evaluation.Target;
            if (target is FireHazard fire) Fire(fire, score, ref target);
            else if (target is CollapseHazard patient) Cardiac(patient, score, ref target);
            return target != null;
        }

        void Fire(FireHazard fire, ResponseAssessment score, ref Hazard target)
        {
            session.Evaluation.RefreshAlarmRequirement();
            if (!score.Has(ResponseAction.Report)) { Instruction = "1 · 안전한 곳에서 화재 상황 보고\nQ를 누른 채 ‘역무실 · … 보고’ 선택 → Q 놓기\n견학 모드의 화재 보고는 119 소방 요청을 함께 전달합니다."; return; }
            if (!score.Has(ResponseAction.Dispatch)) { Instruction = "2 · 119 소방 출동 요청\nQ 무전에서 119 소방 요청을 선택하세요."; return; }
            if (!score.Has(ResponseAction.Evacuate)) { Instruction = "3 · 승객 대피 안내\nQ를 누른 채 ‘대피 안내방송 요청’ 선택 → Q 놓기\n승객에게 직접 대피 방향을 안내해도 반영됩니다."; return; }
            if (!score.Excluded(ResponseAction.Alarm) && !score.Has(ResponseAction.Alarm))
            {
                callPoints ??= UnityEngine.Object.FindObjectsByType<CallPointButton>(FindObjectsSortMode.None);
                if (Equipment("callpoint", callPoints, c => !c.Pressed, "발신기", out var point))
                { target = point; Instruction = "4 · 발신기로 화재 경보\n표시된 발신기를 바라보고 E · 비상벨 울리기\n대피 통로를 확보하고 연기 속으로 들어가지 마세요."; return; }
                Instruction = "4 · 발신기 접근 경로 확인 불가\n위험 구역으로 들어가지 말고 대피를 유지하세요.\n안전거리에서 F7 → ‘초기진화 중단·대피 전환 보고’";
                HoldPosition = true;
                return;
            }
            if (!fire.Extinguished && !score.Has(ResponseAction.Withdraw))
            {
                var held = session.Hands.Held;
                if (held == null || held.Defective || held.Agent <= .01f || held.Type != ExtinguishAgent.Powder)
                {
                    extinguishers ??= UnityEngine.Object.FindObjectsByType<Extinguisher>(FindObjectsSortMode.None);
                    if (Equipment("extinguisher", extinguishers, e => !e.Held && !e.Defective && e.Agent > .01f && e.Type == ExtinguishAgent.Powder && e.Hands == session.Hands, "소화기", out var tool))
                    { target = tool; Instruction = "5 · 소화기 확보\n표시된 소화기를 가까이서 바라보고 E · 들기\n장비 표식과 M 지도·바닥 경로를 따라가세요."; return; }
                    Instruction = "사용 가능한 소화기까지의 안전한 경로를 찾지 못했습니다.\n무리하게 진입하지 말고 안전거리에서 대피를 우선하세요.\nF7 → ‘초기진화 중단·대피 전환 보고’";
                    HoldPosition = true;
                    return;
                }
                selected = null;
                Instruction = !held.PinPulled ? "6 · 소화기 안전핀 제거\n좌클릭을 누르고 유지 · 안전핀 뽑기\n다음: 화재 접근 지점에서 불의 아랫부분을 조준" :
                    "7 · 안전거리에서 초기 진화\n불의 아랫부분을 향해 좌클릭 유지 · 좌우로 쓸듯이 분사\n위험하면 즉시 물러나 F7에서 대피 전환을 보고하세요.";
                return;
            }
            Instruction = score.Has(ResponseAction.Withdraw) ? "8 · 대피 유지 · 소방대 인계\n소방대가 현장에 도착하면 대장을 바라보고 E\n진화하지 못한 구역과 실제 대응 내용을 전달하세요." :
                "8 · 진화 상황 보고 · 소방대 인계\nQ → ‘초기 진화 완료 보고’ · 도착한 소방대장에 E\n현장 도착 전에는 안전거리에서 대피를 유지하세요.";
            Handover(Agency.Fire, ref target);
        }

        void Cardiac(CollapseHazard patient, ResponseAssessment score, ref Hazard target)
        {
            if (patient.Treated || !patient.NotBreathingNormally)
            { Instruction = "환자 상태를 다시 확인하며 구급 지원을 기다리세요.\n도착한 구급대장에 E · 실제 대응 내용 인계"; Handover(Agency.Medical, ref target); return; }
            if (!score.Has(ResponseAction.Response)) { Instruction = "1 · 환자 반응 확인\n표시된 환자에게 접근 → 환자를 바라보고 E\n사건 알림만으로 반응 확인이 완료되지는 않습니다."; return; }
            if (!score.Has(ResponseAction.Help)) { Instruction = "2 · 119·AED 도움 요청\nQ 무전에서 구급·AED 지원 요청을 선택하세요."; return; }
            if (!score.Has(ResponseAction.Breathing)) { Instruction = "3 · 정상 호흡 확인\n환자를 바라보고 E · 호흡 확인\n정상 호흡이 없으면 손을 비우고 R · 가슴압박"; return; }
            if (!score.Has(ResponseAction.Compressions)) { Instruction = "4 · 가슴압박 시작\n손을 비우고 환자를 바라본 뒤 R\nAED를 찾으러 가기 전에 첫 압박 조작을 수행하세요."; return; }
            if (patient.AedAt < 0)
            {
                if (session.Hands.Aed != null) { Instruction = "6 · AED를 환자 곁에 놓기\n환자에게 돌아가 바라보고 E · AED 내려놓기\n이후 덮개·패드를 직접 조작하세요."; return; }
                cabinets ??= UnityEngine.Object.FindObjectsByType<AedCabinet>(FindObjectsSortMode.None);
                if (Equipment("aed", cabinets, c => c.Stored && c.Unit != null && c.Hands == session.Hands, "AED 보관함", out var cabinet))
                { target = cabinet; Instruction = "5 · AED 확보\n표시된 AED 보관함을 바라보고 E · 꺼내기\nAED를 들면 안내 목적지가 환자로 돌아옵니다."; return; }
                Instruction = "접근 가능한 AED 보관함을 찾지 못했습니다.\n구급 지원을 기다리며 환자에게 R · 가슴압박 유지"; return;
            }
            switch (patient.Aed?.Current ?? AedProcedure.Stage.Off)
            {
                case AedProcedure.Stage.Off: Instruction = "7 · AED 전원 켜기\n환자 곁 AED 덮개를 바라보고 E · 열기"; break;
                case AedProcedure.Stage.PadsWanted: Instruction = "8 · AED 패드 두 장 부착\n덮개의 패드에 E → 환자 가슴의 부착 위치에 E\n패드 두 장을 모두 붙이고 기기 지시를 따르세요."; break;
                case AedProcedure.Stage.ClearWanted: Instruction = "9 · 환자에게서 손 떼기\n환자에 E · ‘물러나세요’ 외치기\n가슴압박을 멈추고 AED의 분석 안내를 따르세요."; break;
                case AedProcedure.Stage.Analysing: Instruction = "10 · AED 분석 중\n환자를 만지지 말고 기기의 분석 결과를 기다리세요."; break;
                case AedProcedure.Stage.ShockAdvised: Instruction = "11 · AED 충격 지시\n모두 떨어진 상태를 확인하고 충전 후 충격 버튼에 E\n기기가 충격을 지시한 경우에만 조작하세요."; break;
                default:
                    Instruction = "12 · 즉시 가슴압박 재개\n환자를 바라보고 R · 구급대가 이어받을 때까지 압박\n도착한 구급대장에 E · 실제 대응 내용 인계";
                    Handover(Agency.Medical, ref target); break;
            }
        }

        void Handover(Agency agency, ref Hazard target)
        {
            var lead = session.Incidents.GuidanceLead(agency);
            if (lead != null && lead.OnScene) target = waypoint.Place(lead, "현장 인계 · " + (agency == Agency.Fire ? "소방대장" : "구급대장"), session.World.Describe(lead.transform.position));
        }

        bool Equipment<T>(string kind, T[] available, Func<T, bool> valid, string label, out Hazard target) where T : Component
        {
            target = null;
            planner ??= new GuideRoute(session.World);
            session.Incidents.GiveKnownObstructions(planner);
            if (selectedKind != kind || selected == null || !(selected is T cached) || !cached.gameObject.activeInHierarchy || !valid(cached) ||
                planner.BlocksKnownDestination(cached.transform.position) || cached is Extinguisher &&
                (planner.BlocksKnownDestination(selectedApproach) || !EquipmentAccess.CanSeeAndReach(cached, session.Player, selectedApproach)))
            {
                selected = null; selectedKind = kind; candidates.Clear();
                foreach (var item in available) if (item != null && item.gameObject.activeInHierarchy && valid(item)) candidates.Add(item);
                var origin = session.Player.transform.position;
                candidates.Sort((a, b) => (a.transform.position - origin).sqrMagnitude.CompareTo((b.transform.position - origin).sqrMagnitude));
                foreach (var item in candidates)
                {
                    if (planner.BlocksKnownDestination(item.transform.position)) continue;
                    if (!(item is Extinguisher))
                    {
                        var destination = waypoint.Place(item, label, session.World.Describe(item.transform.position));
                        if (planner.Plan(origin, destination, trial) != GuideRoute.Outcome.NoRoute) { selected = item; break; }
                        continue;
                    }
                    EquipmentAccess.Approaches(item, session.Player, approaches);
                    foreach (var approach in approaches)
                    {
                        if (planner.BlocksKnownDestination(approach)) continue;
                        var proposed = waypoint.Place(item, label, session.World.Describe(item.transform.position), approach);
                        if (planner.Plan(origin, proposed, trial, .6f) == GuideRoute.Outcome.NoRoute) continue;
                        selected = item; selectedApproach = approach; break;
                    }
                    if (selected != null) break;
                }
            }
            if (selected == null) return false;
            target = waypoint.Place(selected, label, session.World.Describe(selected.transform.position), selected is Extinguisher ? selectedApproach : (Vector3?)null);
            return true;
        }

        sealed class Waypoint : Hazard
        {
            string label;
            Vector3 approach;
            public bool HasApproach { get; private set; }
            public Hazard Place(Component item, string name, string where, Vector3? access = null)
            { Id = "response-waypoint-" + item.GetInstanceID(); Position = item.transform.position; Where = where; label = name; HasApproach = access.HasValue; approach = access ?? Position; return this; }
            public override Vector3 Scene => approach;
            public override string Label => label;
            public override float NoticeRadius => 0;
            public override float DangerRadius => 0;
            public override float ApproachRadius => HasApproach ? 0 : .8f;
            public override bool Blocks(Vector3 position) => false;
            public override bool Reportable => false;
            public override string Visible => label;
            public override Agency Command => Agency.Fire;
            public override string ReportLine => "";
            public override string OfficeReply => "";
            public override PaRequest Announcement => default;
            public override string State => "현재 조작 대상";
        }
    }
}

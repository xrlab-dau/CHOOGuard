// [AI-ATTRIBUTION-20261202] GPT-6.1-sol 활용 출처
// [AI] GPT-6.1-sol; 사용일 2026-11-25; 프롬프트 기록부 #23.
// 활용 범위: 자율모드 채점·행동 연동·관리자 생성 제어의 생성·수정 초안 및 결함 보완.
// [AI] GPT-6.1-sol; 사용일 2026-11-25; 프롬프트 기록부 #24.
// 활용 범위: 공개 지침을 참고한 수행·순서·시간 배점의 생성·수정 초안 및 결함 보완.
// 사용자 검토: 실제 조작에서 막히는 조건을 제보하고 수정 요구사항과 적용 범위를 판단했습니다.
// 세부 근거: 프롬프트 기록부의 해당 번호와 결과보고서 「AI 활용 코드 출처」 부록.
// [/AI-ATTRIBUTION-20261202]
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ChooGuard.App.Fps.Emergency
{
    public enum ResponseAction
    {
        Aware, Alarm, Report, Dispatch, Evacuate, Pin, SprayStarted, Suppress, Withdraw, Handover,
        Response, Help, Breathing, Compressions, Delivered, Power, Pads, Clear, Decision, Resume
    }

    /// <summary>Observed game actions, not a medical qualification or survival estimate. See docs/free-mode-assessment.md.</summary>
    public sealed class ResponseAssessment
    {
        public const string Revision = "2026-11-25-r1";
        public sealed class Item
        {
            public ResponseAction Action;
            public string Label;
            public float Weight;
            public bool Critical;
            public Item(ResponseAction action, string label, float weight, bool critical = false)
            { Action = action; Label = label; Weight = weight; Critical = critical; }
        }
        sealed class Stamp { public float Seconds; public int Sequence; }
        sealed class Order
        {
            public ResponseAction Before, After;
            public float Points;
            public string Label;
            public Order(ResponseAction before, ResponseAction after, float points, string label)
            { Before = before; After = after; Points = points; Label = label; }
        }
        sealed class Timing
        {
            public ResponseAction From, To;
            public float Goal, Points;
            public string Label;
            public Timing(ResponseAction from, ResponseAction to, float goal, float points, string label)
            { From = from; To = to; Goal = goal; Points = points; Label = label; }
        }
        readonly Dictionary<ResponseAction, Stamp> actions = new Dictionary<ResponseAction, Stamp>();
        readonly Dictionary<ResponseAction, string> exclusions = new Dictionary<ResponseAction, string>();
        readonly HashSet<string> violations = new HashSet<string>();
        readonly Order[] orders;
        readonly Timing[] timings;
        readonly Item[] items;
        int sequence;
        public bool Fire { get; }
        public bool Administrator { get; }
        public bool Finalized { get; private set; }
        public IReadOnlyList<Item> Items => items;
        public IReadOnlyCollection<string> SafetyViolations => violations;
        public string Title => Fire ? "소규모 화재 대응" : "성인 심정지·AED";

        public ResponseAssessment(bool fire, bool administrator)
        {
            Fire = fire; Administrator = administrator;
            items = fire ? new[]
            {
                new Item(ResponseAction.Alarm, "발신기 경보", 5),
                new Item(ResponseAction.Report, "역무실 상황 보고", 5, true),
                new Item(ResponseAction.Dispatch, "119 소방 출동 요청", 5, true),
                new Item(ResponseAction.Evacuate, "대피 안내", 15, true),
                new Item(ResponseAction.Pin, "소화기 안전핀", 3),
                new Item(ResponseAction.Suppress, "유효 분사 또는 안전한 대피 전환", 7),
                new Item(ResponseAction.Handover, "소방대 현장 인계", 10, true)
            } : new[]
            {
                new Item(ResponseAction.Response, "직접 반응 확인", 4),
                new Item(ResponseAction.Help, "119·AED 도움 요청", 8, true),
                new Item(ResponseAction.Breathing, "직접 호흡 확인", 4),
                new Item(ResponseAction.Compressions, "직접 가슴압박 시작", 10, true),
                new Item(ResponseAction.Delivered, "환자에게 AED 운반", 4),
                new Item(ResponseAction.Power, "AED 전원 켜기", 2),
                new Item(ResponseAction.Pads, "패드 2장 부착", 5),
                new Item(ResponseAction.Clear, "물러나기·분석", 4),
                new Item(ResponseAction.Decision, "기기 지시에 따른 충격/분석 완료", 4),
                new Item(ResponseAction.Resume, "분석·충격 후 압박 재개", 3),
                new Item(ResponseAction.Handover, "구급대 현장 인계", 2, true)
            };
            orders = fire ? new[]
            {
                new Order(ResponseAction.Dispatch, ResponseAction.SprayStarted, 10, "신고 후 초기 대응"),
                new Order(ResponseAction.Evacuate, ResponseAction.SprayStarted, 10, "대피 안내 후 초기 대응"),
                new Order(ResponseAction.Report, ResponseAction.Handover, 5, "보고 후 인계"),
                new Order(ResponseAction.Evacuate, ResponseAction.Handover, 5, "대피 안내 후 인계")
            } : new[]
            {
                new Order(ResponseAction.Response, ResponseAction.Help, 10, "반응 확인 후 도움 요청"),
                new Order(ResponseAction.Help, ResponseAction.Breathing, 10, "도움 요청 후 호흡 확인"),
                new Order(ResponseAction.Breathing, ResponseAction.Compressions, 10, "호흡 확인 후 첫 압박")
            };
            timings = fire ? new[]
            {
                new Timing(ResponseAction.Aware, ResponseAction.Dispatch, 60, 10, "인지 → 소방 요청"),
                new Timing(ResponseAction.Aware, ResponseAction.Evacuate, 60, 10, "인지 → 대피 안내")
            } : new[]
            {
                new Timing(ResponseAction.Response, ResponseAction.Help, 15, 8, "반응 확인 → 도움 요청"),
                new Timing(ResponseAction.Breathing, ResponseAction.Compressions, 10, 6, "호흡 확인 → 첫 압박"),
                new Timing(ResponseAction.Decision, ResponseAction.Resume, 10, 6, "분석·충격 → 압박 재개")
            };
        }

        public bool Has(ResponseAction action) => actions.ContainsKey(action);
        public bool Excluded(ResponseAction action) => exclusions.ContainsKey(action);
        public bool Mark(ResponseAction action, float seconds)
        {
            if (Finalized || Has(action) || Excluded(action) || float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0) return false;
            actions.Add(action, new Stamp { Seconds = seconds, Sequence = ++sequence });
            return true;
        }
        public void Exclude(ResponseAction action, string reason)
        {
            if (!Finalized && !Has(action)) exclusions[action] = reason;
        }
        public void Unsafe(string reason) { if (!Finalized) violations.Add(reason); }
        public void Freeze() { Finalized = true; }
        public bool Before(ResponseAction before, ResponseAction after) =>
            actions.TryGetValue(before, out var a) && actions.TryGetValue(after, out var b) && a.Sequence < b.Sequence;
        public float? Duration(ResponseAction from, ResponseAction to) => Before(from, to) ? actions[to].Seconds - actions[from].Seconds : (float?)null;
        bool Complete(Item item) => Has(item.Action) || Fire && item.Action == ResponseAction.Suppress && Has(ResponseAction.Withdraw);
        ResponseAction After(Order order) => Fire && order.After == ResponseAction.SprayStarted && !Has(ResponseAction.SprayStarted) && Has(ResponseAction.Withdraw) ? ResponseAction.Withdraw : order.After;
        float ActionWeight => items.Where(i => !Excluded(i.Action)).Sum(i => i.Weight);
        public int Done => items.Count(i => !Excluded(i.Action) && Complete(i));
        public int Total => items.Count(i => !Excluded(i.Action));
        public float Performance => ActionWeight > 0 ? 50 * items.Where(i => !Excluded(i.Action) && Complete(i)).Sum(i => i.Weight) / ActionWeight : 0;
        public float OrderPoints
        {
            get
            {
                var applicable = orders.Where(o => !Excluded(o.After) && !Excluded(o.Before)).ToArray();
                float maximum = applicable.Sum(o => o.Points);
                return Math.Max(0, (maximum > 0 ? 30 * applicable.Where(o => Before(o.Before, After(o))).Sum(o => o.Points) / maximum : 0) - 15 * violations.Count);
            }
        }
        float TimedPoints(Timing timing)
        {
            var elapsed = Duration(timing.From, timing.To);
            return !elapsed.HasValue ? 0 : timing.Points * Math.Max(0, Math.Min(1, 2 - elapsed.Value / timing.Goal));
        }
        public float TimePoints
        {
            get
            {
                var applicable = timings.Where(t => !Excluded(t.From) && !Excluded(t.To)).ToArray();
                float maximum = applicable.Sum(t => t.Points);
                return maximum > 0 ? 20 * applicable.Sum(TimedPoints) / maximum : 0;
            }
        }
        public int Score => (int)Math.Round(Performance + OrderPoints + TimePoints, MidpointRounding.AwayFromZero);
        public string CriticalStatus => violations.Count > 0 ? "안전 위반 있음 · 재연습 필요" : items.Any(i => i.Critical && !Excluded(i.Action) && !Complete(i)) ? "핵심 대응 미완료" : orders.Any(o => !Excluded(o.After) && !Excluded(o.Before) && Has(After(o)) && !Before(o.Before, After(o))) ? "필수 순서 위반 · 재연습 필요" : "핵심 대응 수행";

        public string Report()
        {
            var text = new StringBuilder();
            text.AppendLine(Title + " · " + (Administrator ? "관리자 발생" : "자연발생"));
            text.AppendLine("종합 " + Score + " / 100 · " + CriticalStatus);
            text.AppendLine($"수행 {Performance:0.#}/50 · 순서 {OrderPoints:0.#}/30 · 시간 {TimePoints:0.#}/20");
            text.AppendLine($"수행 항목 {Done}/{Total} · {(Total > 0 ? 100f * Done / Total : 0):0}% (개수 기준)");
            text.AppendLine("\n수행 내역");
            foreach (var item in items)
                text.AppendLine(Excluded(item.Action) ? "— " + item.Label + " · 해당 없음: " + exclusions[item.Action] :
                    (Complete(item) ? "완료 · " : "미수행 · ") + item.Label + " · " + (Complete(item) ? 50 * item.Weight / ActionWeight : 0).ToString("0.#") + "/" + (50 * item.Weight / ActionWeight).ToString("0.#") + "점");
            if (Has(ResponseAction.Withdraw)) text.AppendLine("대응 선택: 초기진화 중단·안전거리 확보·대피 전환");
            text.AppendLine("\n필수 선후관계");
            foreach (var order in orders)
            {
                if (Excluded(order.After) || Excluded(order.Before)) continue;
                var after = After(order);
                text.AppendLine((!Has(after) ? "미평가 · " : Before(order.Before, after) ? "준수 · " : "위반 · ") + order.Label);
            }
            foreach (var violation in violations) text.AppendLine("안전 위반 · " + violation);
            text.AppendLine("\n주요 대응 시간 (게임 목표)");
            foreach (var timing in timings)
            {
                if (Excluded(timing.From) || Excluded(timing.To)) continue;
                var elapsed = Duration(timing.From, timing.To);
                text.AppendLine(timing.Label + " · " + (elapsed.HasValue ? elapsed.Value.ToString("0.0") + "초" : "미완료/순서 위반") + " / 목표 " + timing.Goal + "초");
            }
            text.AppendLine("\n교육용 게임 평가 · 공식 자격/생존율 평가 아님");
            text.AppendLine("실제 압박 깊이·속도·이완·인공호흡은 평가하지 않음");
            text.Append("기준: 2025 한국 CPR 지침·AHA 실기표·소방훈련 체크리스트\n배점/목표 시간: CHOOGuard 자체 설계 · " + Revision);
            return text.ToString();
        }

        public JObject ToJson() => new JObject
        {
            ["rubric"] = Revision, ["scenario"] = Title, ["administrator"] = Administrator,
            ["finalized"] = Finalized, ["score"] = Score, ["performance"] = Performance,
            ["order"] = OrderPoints, ["time"] = TimePoints, ["performed"] = Done, ["applicable"] = Total,
            ["actions"] = new JArray(actions.OrderBy(p => p.Value.Sequence).Select(p => new JObject
                { ["action"] = p.Key.ToString(), ["seconds"] = p.Value.Seconds, ["sequence"] = p.Value.Sequence })),
            ["exclusions"] = JObject.FromObject(exclusions.ToDictionary(p => p.Key.ToString(), p => p.Value)),
            ["safety_violations"] = new JArray(violations), ["report"] = Report()
        };
    }
}

using ChooGuard.App.Fps.Emergency;
using ChooGuard.App.Fps.Shell;
using TMPro;
using UnityEngine;

namespace ChooGuard.App.Fps.Hud
{
    /// <summary>Persistent destination label, including at arrival. Floor marks remain depth tested.</summary>
    public sealed class RouteGuidanceView : MonoBehaviour
    {
        EmergencySession session;
        TMP_Text instruction, destination;
        Canvas canvas;
        float nextText;
        public string InstructionText => instruction != null ? instruction.text : "";
        public bool DestinationVisible => destination != null && destination.enabled && canvas.enabled;

        public static RouteGuidanceView Create(EmergencySession session)
        {
            var root = FpsUiFactory.Canvas("현재 대응 안내", session.transform, 24);
            var view = root.AddComponent<RouteGuidanceView>();
            view.session = session; view.canvas = root.GetComponent<Canvas>();
            view.instruction = FpsUiFactory.Text(root.transform, session.KoreanFont, "현재 해야 할 행동", new Vector2(0, 1), new Vector2(24, -155), new Vector2(510, 165), 19, TextAlignmentOptions.TopLeft);
            view.destination = FpsUiFactory.Text(root.transform, session.KoreanFont, "목적지 표시", new Vector2(.5f, .7f), Vector2.zero, new Vector2(560, 78), 20, TextAlignmentOptions.Center);
            foreach (var text in new[] { view.instruction, view.destination })
            {
                text.outlineColor = Color.black; text.outlineWidth = .18f; text.raycastTarget = false;
                text.color = FpsUiFactory.Accent;
            }
            return view;
        }

        void LateUpdate()
        {
            if (session == null || session.Player == null) return;
            canvas.enabled = !session.Player.IsPaused && session.Incidents != null && session.Incidents.Stage != IncidentDirector.Phase.Ended;
            if (!canvas.enabled) return;
            var target = session.GuideTarget;
            instruction.enabled = GameSettings.Guided && !string.IsNullOrEmpty(session.ResponseGuide?.Instruction);
            bool refreshText = Time.unscaledTime >= nextText;
            if (refreshText)
            {
                nextText = Time.unscaledTime + .2f;
                instruction.text = session.ResponseGuide?.Instruction ?? "";
            }
            destination.enabled = target != null && session.GuideStatus != EmergencySession.GuideState.Off && !session.Wheel.Open;
            if (!destination.enabled || session.Player.PlayerCamera == null) return;
            var at = target.Position + Vector3.up * 1.1f;
            var screen = session.Player.PlayerCamera.WorldToViewportPoint(at);
            bool behind = screen.z <= 0;
            float x = behind ? (screen.x < .5f ? .78f : .22f) : Mathf.Clamp(screen.x, .22f, .78f);
            float y = behind ? .58f : Mathf.Clamp(screen.y + .08f, .25f, .58f);
            destination.rectTransform.anchorMin = destination.rectTransform.anchorMax = new Vector2(x, y);
            destination.rectTransform.anchoredPosition = Vector2.zero;
            if (!refreshText) return;
            float metres = Vector3.Distance(session.Player.transform.position, target.Position);
            string arrow = behind ? "뒤쪽으로 돌아보세요 · " : screen.x < .22f ? "← " : screen.x > .78f ? "→ " : screen.y > .5f ? "↑ " : screen.y < .17f ? "↓ " : "▼ ";
            destination.text = arrow + target.Label + " · " + metres.ToString("F0") + "m\n<size=14>" +
                (session.GuideStatus == EmergencySession.GuideState.Blocked ? "통행 경로 확인 불가 · 장애물을 통과하지 마세요" : session.GuideStatus == EmergencySession.GuideState.Arrived ? "접근 지점 · 실제 조작을 해야 다음 단계로 진행됩니다" : "목적지 표식 · M 지도와 바닥 경로를 따라 이동") + "</size>";
        }
    }
}

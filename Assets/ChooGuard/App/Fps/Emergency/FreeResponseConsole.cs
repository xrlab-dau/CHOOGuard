// [AI-ATTRIBUTION-20261202] GPT-6.1-sol 활용 출처
// [AI] GPT-6.1-sol; 사용일 2026-11-26; 프롬프트 기록부 #25.
// 활용 범위: 관리자 사건 알림과 발생 정보 표시의 생성·수정 초안 및 결함 보완.
// [AI] GPT-6.1-sol; 사용일 2026-11-26; 프롬프트 기록부 #26.
// 활용 범위: 중복·지연 응답·일시정지·전환 상태 처리의 생성·수정 초안 및 결함 보완.
// 사용자 검토: 실제 조작에서 막히는 조건을 제보하고 수정 요구사항과 적용 범위를 판단했습니다.
// 세부 근거: 프롬프트 기록부의 해당 번호와 결과보고서 「AI 활용 코드 출처」 부록.
// [/AI-ATTRIBUTION-20261202]
using ChooGuard.App.Fps.Shell;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ChooGuard.App.Fps.Emergency
{
    /// <summary>F7 assessment; F8 local training administrator. A game panel, not OS administrator access.</summary>
    public sealed class FreeResponseConsole : MonoBehaviour
    {
        EmergencySession session;
        GameObject overlay;
        TMP_Text badge, report, status, heading, incidentNotice;
        Button fire, cardiac, natural, close, withdraw;
        RectTransform content;
        bool resumeOnClose, previousSuppression, final;
        float nextBadge;
        float noticeRemaining;
        string lastIncidentNotice;
        public bool Open => overlay != null && overlay.activeSelf;
        public bool AdministratorNoticeVisible => incidentNotice != null && incidentNotice.enabled;

        public static FreeResponseConsole Create(EmergencySession session)
        {
            var owner = new GameObject("자율 평가·로컬 관리자");
            owner.transform.SetParent(session.transform, false);
            var view = owner.AddComponent<FreeResponseConsole>();
            view.session = session;
            var hud = FpsUiFactory.Canvas("자율 평가 상태", owner.transform, 25);
            view.badge = FpsUiFactory.Text(hud.transform, session.KoreanFont, "점수", new Vector2(1, 1), new Vector2(-24, -95), new Vector2(390, 80), 17, TextAlignmentOptions.TopRight);
            view.badge.raycastTarget = false;
            view.incidentNotice = FpsUiFactory.Text(hud.transform, session.KoreanFont, "개발자 사건 발생 알림", new Vector2(.5f, 0), new Vector2(0, 120), new Vector2(900, 100), 21, TextAlignmentOptions.Bottom);
            view.incidentNotice.raycastTarget = false;
            view.incidentNotice.color = FpsUiFactory.Accent;
            view.incidentNotice.outlineColor = Color.black;
            view.incidentNotice.outlineWidth = .15f;
            view.incidentNotice.enabled = false;
            view.overlay = FpsUiFactory.InteractiveCanvas("자율 평가·관리자 창", owner.transform, 75);
            var root = (RectTransform)view.overlay.transform;
            var shade = FpsUiFactory.Panel(root, "배경", Vector2.zero, Vector2.zero, new Color(.015f, .025f, .045f, .96f));
            FpsUiFactory.Stretch(shade.rectTransform); shade.raycastTarget = true;
            var panel = FpsUiFactory.Node(root, "평가 내용");
            FpsUiFactory.Place(panel, new Vector2(.5f, .5f), Vector2.zero, new Vector2(1260, 780));
            view.heading = FpsUiFactory.Text(panel, session.KoreanFont, "제목", new Vector2(0, 1), Vector2.zero, new Vector2(1240, 52), 32, TextAlignmentOptions.TopLeft);
            view.status = FpsUiFactory.Text(panel, session.KoreanFont, "발생 상태", new Vector2(0, 1), new Vector2(0, -62), new Vector2(390, 164), 16, TextAlignmentOptions.TopLeft);
            view.status.overflowMode = TextOverflowModes.Ellipsis;
            view.fire = FpsUiFactory.Button(panel, session.KoreanFont, "소규모 화재 즉시 발생", new Vector2(0, 1), new Vector2(0, -240), new Vector2(380, 52), () => view.Trigger(PracticeLesson.Fire), 21);
            view.cardiac = FpsUiFactory.Button(panel, session.KoreanFont, "심정지·AED 즉시 발생", new Vector2(0, 1), new Vector2(0, -304), new Vector2(380, 52), () => view.Trigger(PracticeLesson.Cardiac), 21);
            view.natural = FpsUiFactory.Button(panel, session.KoreanFont, "자연발생 중지 / 재개", new Vector2(0, 1), new Vector2(0, -368), new Vector2(380, 52), () =>
            {
                session.Incidents.SetNaturalGenerationPaused(!session.Incidents.NaturalGenerationPaused, out var message);
                view.Refresh(message);
            }, 21);
            view.withdraw = FpsUiFactory.Button(panel, session.KoreanFont, "초기진화 중단·대피 전환 보고", new Vector2(0, 1), new Vector2(0, -450), new Vector2(380, 60), () => view.Refresh(session.Evaluation.Withdraw()), 19);
            var note = FpsUiFactory.Text(panel, session.KoreanFont, "관리자 설명", new Vector2(0, 1), new Vector2(0, -530), new Vector2(390, 130), 16, TextAlignmentOptions.TopLeft);
            note.text = "기존 사건 진행 중 추가 생성은 거절됩니다.\n관리자 사건 중 자연발생 판단은 중지됩니다.\n대응을 다시 하려면 새 근무를 시작하세요.\n\nF7 평가 · F8 로컬 관리자 · 휠로 결과 스크롤";

            var viewport = FpsUiFactory.Panel(panel, "평가 스크롤", Vector2.zero, Vector2.zero, new Color(.05f, .075f, .11f, 1));
            FpsUiFactory.Place(viewport.rectTransform, new Vector2(0, 1), new Vector2(425, -65), new Vector2(820, 620));
            viewport.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            view.content = FpsUiFactory.Node(viewport.transform, "스크롤 내용");
            view.content.anchorMin = view.content.anchorMax = new Vector2(0, 1);
            view.content.pivot = new Vector2(0, 1); view.content.anchoredPosition = Vector2.zero;
            view.report = FpsUiFactory.Text(view.content, session.KoreanFont, "평가 항목", new Vector2(0, 1), new Vector2(20, -16), new Vector2(770, 1800), 19, TextAlignmentOptions.TopLeft);
            view.report.richText = false;
            scroll.content = view.content; scroll.viewport = viewport.rectTransform;
            scroll.horizontal = false; scroll.movementType = ScrollRect.MovementType.Clamped; scroll.scrollSensitivity = 34;
            view.close = FpsUiFactory.Button(panel, session.KoreanFont, "닫기 · 계속하기", new Vector2(0, 0), Vector2.zero, new Vector2(380, 54), view.Close, 22);
            FpsUiFactory.Button(panel, session.KoreanFont, "새 자율 근무", new Vector2(0, 0), new Vector2(425, 0), new Vector2(300, 54), () =>
            {
                session.Evaluation.Freeze(); session.Log.Save("assessment_restart"); SceneFlow.StartShift(session.KoreanFont, null);
            }, 22);
            FpsUiFactory.Button(panel, session.KoreanFont, "타이틀로", new Vector2(0, 0), new Vector2(750, 0), new Vector2(300, 54), () =>
            {
                session.Evaluation.Freeze(); session.Log.Save("assessment_exit"); SceneFlow.ToTitle();
            }, 22);
            view.overlay.SetActive(false);
            session.Hud.Toast("자율 평가: F7 결과·평가기준" + (IncidentDirector.LocalAdministratorEnabled ? " · F8 관리자 사건 생성" : ""), 8);
            return view;
        }

        public void ShowResults()
        {
            final = true; Show(); Refresh(); close.gameObject.SetActive(false);
        }
        public void NotifyAdministratorIncident(string message)
        {
            lastIncidentNotice = message;
            incidentNotice.text = message;
            noticeRemaining = 12;
            incidentNotice.enabled = false;
        }
        void AdvanceAdministratorNotice(float seconds)
        {
            bool visible = noticeRemaining > 0 && !session.Player.IsPaused && !Open && !final;
            incidentNotice.enabled = visible;
            if (visible && seconds > 0) noticeRemaining = Mathf.Max(0, noticeRemaining - seconds);
        }
        void Show()
        {
            if (Open) return;
            resumeOnClose = !session.Player.IsPaused;
            previousSuppression = session.Pause.Suppressed;
            session.Player.Pause(); session.Pause.Suppressed = true;
            overlay.SetActive(true); content.anchoredPosition = Vector2.zero;
            Refresh();
        }
        void Close()
        {
            if (final) return;
            overlay.SetActive(false); session.Pause.Suppressed = previousSuppression;
            if (resumeOnClose) session.Pause.TryContinue();
        }
        void Trigger(PracticeLesson lesson)
        {
            if (session.Incidents.TryStartAdministratorIncident(lesson, out var message)) { Refresh(message); resumeOnClose = true; Close(); }
            else Refresh(message);
        }
        void Refresh(string message = null)
        {
            heading.text = final ? "자율모드 대응 결과" : "자율모드 대응 평가 · 로컬 관리자";
            bool administrator = IncidentDirector.LocalAdministratorEnabled;
            fire.gameObject.SetActive(administrator); cardiac.gameObject.SetActive(administrator); natural.gameObject.SetActive(administrator);
            fire.interactable = cardiac.interactable = session.Incidents.CanStartAdministratorIncident;
            natural.interactable = session.Incidents.CanUseAdministrator && !session.Incidents.AdministratorIncident;
            withdraw.interactable = !final && session.Evaluation.Target is FireHazard && session.Evaluation.Assessment?.Finalized == false;
            status.text = (session.Incidents.AdministratorIncident ? "관리자 발생 사건 대응 중" : session.Incidents.Main != null ? "자연발생 사건 대응 중" : "사건 대기 중") +
                "\n자연발생: " + (session.Incidents.NaturalGenerationPaused ? "중지" : "활성") + "\n\n" + (message ?? lastIncidentNotice ?? "실제 수행 행동만 점수에 반영합니다.\n오른쪽에서 배점·시간 목표를 확인하세요.");
            report.text = session.Evaluation.Report();
            report.ForceMeshUpdate();
            float height = Mathf.Max(620, report.preferredHeight + 40);
            content.sizeDelta = new Vector2(800, height); report.rectTransform.sizeDelta = new Vector2(770, height - 32);
        }
        void Update()
        {
            if (session == null || session.Player == null) return;
            var keyboard = Keyboard.current;
            if (!final && keyboard != null && (keyboard.f7Key.wasPressedThisFrame || IncidentDirector.LocalAdministratorEnabled && keyboard.f8Key.wasPressedThisFrame))
            { if (Open) Close(); else Show(); }
            if (!final && Open && keyboard != null && keyboard.escapeKey.wasPressedThisFrame) Close();
            if (!final && Open && !session.Player.IsPaused) Close();
            AdvanceAdministratorNotice(Time.unscaledDeltaTime);
            if (Time.unscaledTime < nextBadge) return;
            nextBadge = Time.unscaledTime + .5f;
            var assessment = session.Evaluation.Assessment;
            badge.text = assessment == null ? "자율모드 · 평가 대상 대기\nF7 평가" + (IncidentDirector.LocalAdministratorEnabled ? " · F8 관리자" : "") :
                $"{(assessment.Administrator ? "관리자 발생 · " : "")}{assessment.Title}  {assessment.Score}/100\n수행 {assessment.Done}/{assessment.Total} · F7 상세";
        }
    }
}

#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Linq;
using ChooGuard.App.Fps;
using ChooGuard.App.Fps.Emergency;
using ChooGuard.App.Fps.Shell;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using static ChooGuard.App.Fps.Emergency.PracticeLabel;
using static ChooGuard.Tests.PlayMode.PracticeLessonSceneTests;
using Key = ChooGuard.Tests.PlayMode.PromoFilm.Key;

namespace ChooGuard.Tests.PlayMode
{
    /// <summary>
    /// Promo footage (docs: 홍보 영상 1–2분): 60 fps shots of the twin station and of practice scenarios, filmed in the real
    /// scene by <see cref="PromoFilm"/>. Runs only when CG_PROMO_VIDEO names an output folder (a graphics device is needed);
    /// otherwise every test is ignored, so CI never films. Each shot lands in its own folder of JPGs plus notes.txt.
    /// Coordinates come from Art/Emergency/station-points.json (2층 맞이방 y≈7, 3층 y≈12, 승강장 y≈0).
    /// </summary>
    public sealed class PromoFilmTests
    {
        private string savedKey;
        private PromoFilm film;
        private bool recordingSetupCompleted;

        [SetUp]
        public void SetUp()
        {
            if (!PromoFilm.On) Assert.Ignore(PromoFilm.Variable + " 가 없어 홍보 영상을 찍지 않습니다.");
            savedKey = Environment.GetEnvironmentVariable(JevKey.Variable);
            Environment.SetEnvironmentVariable(JevKey.Variable, "off");
            recordingSetupCompleted = true;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            // Unity calls this coroutine even when the NUnit setup ignored the shot.
            if (!recordingSetupCompleted) yield break;
            recordingSetupCompleted = false;
            Time.captureFramerate = 0;
            if (film != null) UnityEngine.Object.Destroy(film.gameObject);
            Environment.SetEnvironmentVariable(JevKey.Variable, savedKey);
            yield return SceneManager.LoadSceneAsync(SceneFlow.TitleScene, LoadSceneMode.Single);
            yield return null;
        }

        // ── 평면도 ───────────────────────────────────────────────────────────

        /// <summary>Top-down plans of the 2F hall, 3F and the platforms (plans/*.png) for choosing camera paths that miss walls.</summary>
        [UnityTest, Timeout(1800000)]
        public IEnumerator SurveyFloorPlans()
        {
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            EmergencySession.Current.Player.SetExternalInputMode(true);
            Assert.That(EmergencySession.Current.Player.Resume(false), Is.True);
            yield return WaitFor(() => EmergencySession.Current.ShiftSeconds > 5, 600, "근무 시계가 가지 않습니다.");
            // 바닥까지 보는 판(무엇이 어디 있는지)과, 카메라 높이 한 켜만 보는 판(바닥은 빠지고 부딪힐 것만 남는다)을 함께 찍는다.
            PromoFilm.Plan("2f-floor", new Vector3(55, 9.8f, 20), 180, 4.6f);
            PromoFilm.Plan("2f-at-9m", new Vector3(55, 10.4f, 20), 180, 2.6f);   // y 7.8–10.4: 높은 카메라
            PromoFilm.Plan("2f-at-head", new Vector3(55, 9.2f, 20), 180, 1.6f);  // y 7.6–9.2: 눈높이~머리 위 카메라
            PromoFilm.Plan("3f-floor", new Vector3(55, 15.8f, 0), 140, 4.4f);
            PromoFilm.Plan("3f-at-head", new Vector3(55, 14.6f, 0), 140, 2.0f);  // y 12.6–14.6
            PromoFilm.Plan("platforms-floor", new Vector3(60, 3.4f, 0), 330, 3.8f, 6);
            PromoFilm.Plan("platforms-at-head", new Vector3(60, 3.2f, 0), 330, 2.0f, 6);  // y 1.2–3.2
            // 천장(아래를 향한 면)은 위에서 안 보인다: 2층 바닥 바로 위에서 올려다본 판(y 7.4–11.4)과 충돌체 지도를 더한다.
            PromoFilm.Plan("2f-ceiling-below-11m", new Vector3(55, 7.4f, 20), 180, 4.0f, 12, true);
            PromoFilm.Plan("3f-ceiling-below-17m", new Vector3(55, 12.6f, 0), 140, 4.4f, 12, true);
            PromoFilm.Plan("platforms-ceiling-below-6m", new Vector3(60, .4f, 0), 330, 5.6f, 6, true);
            foreach (float y in new[] { 8.6f, 9.6f, 10.6f }) PromoFilm.Occupancy("2f-solid-y" + y.ToString("0.0"), new Vector3(55, y, 20), 180);
            PromoFilm.Occupancy("3f-solid-y14.0", new Vector3(55, 14f, 0), 140);
            PromoFilm.Occupancy("platforms-solid-y2.2", new Vector3(60, 2.2f, 0), 330);
            yield return null;
        }

        // ── 트윈 공간 ─────────────────────────────────────────────────────────

        /// <summary>The station itself in an ordinary free shift (no incident): the 2F hall, the 2F→3F escalators, a platform, the deck from above.</summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator FilmTwinSpace()
        {
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            // 승객이 자리를 잡을 때까지 둔다.
            yield return WaitFor(() => session.ShiftSeconds > 25, 600, "근무 시계가 가지 않습니다.");

            // 2층 맞이방: 북쪽 벽·선로 상층부(z≈40) 안쪽 z 36.5 줄을 따라 옆으로 지나가며 의자 구역을 내려다본다
            // (충돌체 지도 y 9.6: 가장 가까운 기둥 (89,33)·(62,26) 에서 3 m 이상 떨어진다).
            yield return Roll(PromoFilm.Cinematic("twin-01-hall", 10, PromoFilm.Track(10,
                new Key(new Vector3(93, 9.6f, 36.5f), new Vector3(70, 7, 14)),
                new Key(new Vector3(77, 9.4f, 37), new Vector3(64, 7, 11)),
                new Key(new Vector3(60, 9.2f, 36.5f), new Vector3(60, 7, 10)))));

            // 2층 → 3층 에스컬레이터: 정면(북쪽)에서는 기둥과 검은 광고판이 가리므로, 서쪽 옆에서 계단과 나란히 올라가며 본다
            // (광고판은 에스컬레이터 동쪽이라 뒤로 숨는다).
            yield return Roll(PromoFilm.Cinematic("twin-02-escalator", 7, PromoFilm.Track(7,
                new Key(new Vector3(65, 8.8f, 6), new Vector3(78, 9.2f, -1)),
                new Key(new Vector3(66.5f, 10f, -5), new Vector3(76, 11.6f, -8)))));

            // 5·6 타는 곳: 기둥 줄을 비켜 열차 쪽으로 2.4 m 옮긴 선을 따라 선로 방향으로 밀고 들어간다(1.6 m 는 3초쯤 기둥을 스쳤다).
            var axis = new Vector3(116.7f, 0, 315.1f).normalized;
            var side = new Vector3(axis.z, 0, -axis.x) * 2.4f;
            var deck = new Vector3(63, 0, 22) + side;
            yield return Roll(PromoFilm.Cinematic("twin-03-platform", 7, PromoFilm.Track(7,
                new Key(deck - axis * 14 + Vector3.up * 2.4f, deck + axis * 30 + Vector3.up * 1.2f),
                new Key(deck - axis * 4 + Vector3.up * 2.0f, deck + axis * 40 + Vector3.up * 1.2f))));

            // 역 전체를 위에서: 맞이방 지붕과 승강장이 한눈에 들어오게 크게 돈다.
            var centre = new Vector3(60, 10, 15);
            yield return Roll(PromoFilm.Cinematic("twin-04-aerial", 9, PromoFilm.Orbit(9, () => centre, 95, 48, 200, 45, 0), 55));
        }

        // ── 시나리오 ──────────────────────────────────────────────────────────

        /// <summary>A passenger with chest pain in the 2F hall: the incident from outside, then the player's E · 상태 확인, 119, and the AED.</summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator FilmChestPain()
        {
            EmergencySession session = null;
            yield return StartPractice("환자·가슴통증", s => session = s);
            var director = session.Incidents;
            yield return WaitFor(() => director.Main != null && director.Main.Localized, 420, "가슴 통증 환자가 생기지 않았습니다.");
            var main = director.Main;
            var body = (main as CollapseHazard)?.Person?.transform;
            // 쓰러지는 순간부터 바깥에서 본다. 의자에 앉은 승객·벤치에 덜 가리는 출발 각도를 고른다.
            float onset = PromoFilm.ClearOrbit(main.Position, 5f, 2.4f, 50, .5f, body, 140);
            yield return Roll(PromoFilm.Cinematic("chest-01-onset", 7, PromoFilm.Orbit(7, () => main.Position, 5f, 2.4f, onset, 50, .5f)));
            HeadClearance((main as CollapseHazard)?.Person?.Body, "chest-01-onset");

            Look(session.Player, main.Position);
            yield return WaitFor(() => director.PlayerKnowsIncident, 60, "환자를 알아채지 못했습니다.");
            var patient = Targets(CheckPatient, main).FirstOrDefault().Target;
            Assert.That(patient, Is.Not.Null, "'" + CheckPatient + "' 대상이 없습니다.");
            Assert.That(Aim(session.Player, patient.GetComponentsInChildren<Collider>(), CheckPatient), Is.True, "환자를 조준하지 못했습니다.");
            film = Gameplay("chest-02-check", 7, session.Player);
            yield return LookDown(session.Player);
            film.Note("E 상태 확인 " + session.Player.TryInteract());
            while (film.Seconds < 3.8f) yield return null;
            Radio(session, "RequestTeam", 1);   // "119 구급"
            film.Note("Q 119 구급");
            yield return Finish();

            var cabinet = Targets(AedTake, main).FirstOrDefault().Target;
            Assert.That(cabinet, Is.Not.Null, "AED 보관함이 없습니다.");
            Assert.That(Aim(session.Player, cabinet.GetComponentsInChildren<Collider>(), AedTake), Is.True, "AED 보관함을 조준하지 못했습니다.");
            film = Gameplay("chest-03-aed-take", 4, session.Player);
            yield return LookDown(session.Player);
            film.Note("E AED 꺼내기 " + session.Player.TryInteract());
            yield return Finish();

            var beside = Targets(AedPlace, main).FirstOrDefault().Target;
            Assert.That(beside, Is.Not.Null, "'" + AedPlace + "' 대상이 없습니다.");
            Assert.That(Aim(session.Player, beside.GetComponentsInChildren<Collider>(), AedPlace), Is.True, "환자 곁을 조준하지 못했습니다.");
            film = Gameplay("chest-04-aed-place", 5, session.Player);
            yield return LookDown(session.Player);
            film.Note("E AED 곁에 두기 " + session.Player.TryInteract());
            yield return Finish();

            float after = PromoFilm.ClearOrbit(main.Position, 4f, 2.2f, 45, .3f, body, 220);
            yield return Roll(PromoFilm.Cinematic("chest-05-aed-orbit", 7, PromoFilm.Orbit(7, () => main.Position, 4f, 2.2f, after, 45, .3f)));
        }

        /// <summary>
        /// Check for the KTX flicker seen in twin-03-platform (the depth-only support children z-fought the transparent shell):
        /// the same 2 s platform move filmed by a cinematic camera and through the player's own camera.
        /// </summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator FilmTrainFlicker()
        {
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            yield return WaitFor(() => session.ShiftSeconds > 20 && session.Train != null && session.Train.AtPlatform, 900, "열차가 승강장에 서지 않았습니다.");

            var ktx = GameObject.Find("FPSWorld/KTXSource");
            Assert.That(ktx, Is.Not.Null, "KTXSource 없음");
            var all = ktx.GetComponentsInChildren<MeshRenderer>(true);
            var supports = all.Where(r => r.name == "__KtxOpaqueTexelDepth").ToArray();
            var colour = all.Where(r => r.name != "__KtxOpaqueTexelDepth").ToArray();
            var mats = colour.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToArray();
            var cam = session.Player.PlayerCamera;
            var data = UnityEngine.Rendering.Universal.CameraExtensions.GetUniversalAdditionalCameraData(cam);
            Debug.Log($"CG_FLICKER renderers={colour.Length} supports={supports.Length} (enabled {supports.Count(r => r.enabled)}) " +
                      $"materials={mats.Length} transparent={mats.Count(m => m.renderQueue >= 2501)} zwriteOff={mats.Count(m => m.HasProperty("_ZWrite") && m.GetFloat("_ZWrite") == 0)} " +
                      $"player near={cam.nearClipPlane} far={cam.farClipPlane} aa={data.antialiasing} depthTex={data.requiresDepthTexture}");

            var axis = new Vector3(116.7f, 0, 315.1f).normalized;
            var side = new Vector3(axis.z, 0, -axis.x) * 1.6f;
            var deck = new Vector3(63, 0, 22) + side;
            var move = PromoFilm.Track(7,
                new Key(deck - axis * 14 + Vector3.up * 2.4f, deck + axis * 30 + Vector3.up * 1.2f),
                new Key(deck - axis * 4 + Vector3.up * 2.0f, deck + axis * 40 + Vector3.up * 1.2f));

            yield return Roll(PromoFilm.Cinematic("flick-a-as-is", 2, move));

            // 플레이어 카메라(실제 게임 화면) 로 같은 길을 따라간다: 발 위치 = 눈 높이 1.6 m 아래.
            film = PromoFilm.Gameplay("flick-d-player", 2, cam);
            while (film.Rolling)
            {
                move(film.Seconds, out var eye, out var look);
                var e = look.eulerAngles;
                session.Player.RestorePhysicalPose(eye - Vector3.up * 1.6f, e.y, e.x > 180 ? e.x - 360 : e.x);
                yield return null;
            }
            yield return Finish();
        }

        /// <summary>
        /// The end of a practice: the chest-pain lesson done in order (상태 확인 → 119 → AED → … → 구급대 인계, the walkthrough of
        /// <see cref="PracticeLessonSceneTests.Walk"/>), then the result screen with the order score, filmed as the player sees it.
        /// </summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator FilmScoreboard()
        {
            const string id = "환자·가슴통증";
            EmergencySession session = null;
            yield return StartPractice(id, s => session = s);
            var report = new System.Collections.Generic.List<string>();
            yield return Walk(session, id, report, new System.Collections.Generic.List<string>());
            ShiftResult result = null;
            yield return WaitFor(() => (result = UnityEngine.Object.FindFirstObjectByType<ShiftResult>()) != null, 120, "결과 화면이 뜨지 않았습니다:\n" + string.Join("\n", report));
            for (int i = 0; i < 10; i++) yield return null;
            var lesson = session.OrderLesson;
            film = PromoFilm.Gameplay("score-01-result", 6, session.Player.PlayerCamera);
            film.Note("순서 점수 " + lesson.OrderScore + " / " + PracticeOrderLesson.FullScore + " · 감점 " + lesson.Mistakes.Count + "건");
            yield return Finish();
            Debug.Log("CG_PROMO_SCORE " + lesson.OrderScore + "/" + PracticeOrderLesson.FullScore + " | " + string.Join(" | ", report));
        }

        /// <summary>The whole station loses power: a wide shot of the 2F hall across the moment the lights go.</summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator FilmPowerCut()
        {
            EmergencySession session = null;
            yield return StartPractice("시설·정전", s => session = s);
            yield return WaitFor(() => session.ShiftSeconds > 26, 600, "근무 시계가 가지 않습니다.");
            film = PromoFilm.Cinematic("outage-01-hall", 11, PromoFilm.Track(11,
                new Key(new Vector3(56, 9.4f, 36.5f), new Vector3(68, 7, 12)),
                new Key(new Vector3(82, 9.4f, 36.5f), new Vector3(74, 7, 12))));
            bool noted = false;
            while (film.Rolling)
            {
                if (!noted && session.Incidents.Main != null) { film.Note("정전 발생"); noted = true; }
                yield return null;
            }
            yield return Finish();
        }

        /// <summary>An earthquake: the 2F hall shakes, then the crowd is moved on.</summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator FilmEarthquake()
        {
            EmergencySession session = null;
            yield return StartPractice("지진", s => session = s);
            yield return WaitFor(() => session.ShiftSeconds > 26, 600, "근무 시계가 가지 않습니다.");
            float quakeAt = float.MaxValue;
            film = PromoFilm.Cinematic("quake-01-hall", 12, PromoFilm.Shake(PromoFilm.Track(12,
                new Key(new Vector3(72, 9.4f, 37), new Vector3(66, 7, 12)),
                new Key(new Vector3(68, 8.8f, 31), new Vector3(64, 7, 9))), () => quakeAt));
            while (film.Rolling)
            {
                if (quakeAt == float.MaxValue && session.Incidents.Main != null) { quakeAt = film.Seconds; film.Note("지진 발생"); }
                yield return null;
            }
            yield return Finish();
        }

        // ── 촬영 ─────────────────────────────────────────────────────────────

        /// <summary>A gameplay shot that opens with the player looking ahead, not yet down at the target the test aimed them at.</summary>
        private PromoFilm Gameplay(string name, float seconds, FirstPersonResponder player)
        {
            aimed = (player.transform.position, player.transform.eulerAngles.y, player.PitchDegrees);
            player.RestorePhysicalPose(aimed.At, aimed.Yaw, Mathf.Min(aimed.Pitch, 12f));
            return PromoFilm.Gameplay(name, seconds, player.PlayerCamera);
        }

        private (Vector3 At, float Yaw, float Pitch) aimed;

        /// <summary>Over the shot's first second the player looks down onto the aimed target (as a player would); E follows at 1.2 s.</summary>
        private IEnumerator LookDown(FirstPersonResponder player)
        {
            float from = Mathf.Min(aimed.Pitch, 12f);
            while (film.Seconds < 1f)
            {
                float u = film.Seconds;
                u = u * u * (3 - 2 * u);
                player.RestorePhysicalPose(aimed.At, aimed.Yaw, Mathf.Lerp(from, aimed.Pitch, u));
                yield return null;
            }
            player.RestorePhysicalPose(aimed.At, aimed.Yaw, aimed.Pitch);
            while (film.Seconds < 1.2f) yield return null;
        }

        /// <summary>
        /// 맞이방 작은 불 (팀의 화재 연습, PracticeCatalog "화재"): the bin fire starts, the staff member takes the nearest
        /// extinguisher, pulls the pin (hold) and sweeps the base of the fire from about 3 m until it is out.
        /// </summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator FilmFire()
        {
            Assert.That(PracticeShift.Arm(PracticeShift.FireFamily), Is.True, "화재 연습을 무장하지 못했습니다.");
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null && EmergencySession.Current.Incidents.Practicing, 600, "화재 연습 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            Assert.That(session.FireLesson, Is.Not.Null, "화재 연습에 FireLesson 이 없습니다.");
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            yield return WaitFor(() => HazardRegistry.Active.OfType<FireHazard>().Any(), 420, "불이 나지 않았습니다.");
            var fire = HazardRegistry.Active.OfType<FireHazard>().First();
            var director = session.Incidents;
            var main = director.Main ?? fire;

            // 불이 붙어 커지는 모습을 바깥에서 본다.
            float onset = PromoFilm.ClearOrbit(fire.Position, 4.5f, 2.2f, 50, .4f, null, 200);
            yield return Roll(PromoFilm.Cinematic("fire-01-onset", 7, PromoFilm.Orbit(7, () => fire.Position, 4.5f, 2.2f, onset, 50, .4f)));

            Look(session.Player, fire.Position);
            yield return WaitFor(() => director.PlayerKnowsIncident, 60, "불을 알아채지 못했습니다.");
            var tool = Targets(ExtinguisherPick, main).Select(t => t.Target).FirstOrDefault();
            Assert.That(tool, Is.Not.Null, "'" + ExtinguisherPick + "' 대상이 없습니다.");
            Assert.That(Aim(session.Player, tool.GetComponentsInChildren<Collider>(), ExtinguisherPick), Is.True, "소화기를 조준하지 못했습니다.");
            film = Gameplay("fire-02-take", 4, session.Player);
            yield return LookDown(session.Player);
            film.Note("E 소화기 들기 " + session.Player.TryInteract());
            yield return Finish();
            Assert.That(session.Hands.Held, Is.Not.Null, "소화기를 들지 못했습니다.");

            // 불 바닥에서 3 m, 소화기를 가져온 쪽에 선다.
            var away = Vector3.ProjectOnPlane(session.Player.transform.position - fire.Position, Vector3.up);
            if (away.sqrMagnitude < .01f) away = Vector3.forward;
            Vector3 stand = fire.Position + away.normalized * 3f;
            if (NavMesh.SamplePosition(stand, out var floor, 1.5f, NavMesh.AllAreas)) stand = floor.position;
            var eye = stand + Vector3.up * session.Player.EyeHeight;
            var toward = fire.Position + Vector3.up * .3f - eye;
            float yaw = Mathf.Atan2(toward.x, toward.z) * Mathf.Rad2Deg;
            float pitch = -Mathf.Atan2(toward.y, new Vector2(toward.x, toward.z).magnitude) * Mathf.Rad2Deg;
            session.Player.RestorePhysicalPose(stand, yaw, pitch);
            var press = (Action)typeof(EmergencySession).GetField("Primary", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(session);
            var release = (Action)typeof(EmergencySession).GetField("PrimaryReleased", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(session);

            film = Gameplay("fire-03-spray", 10, session.Player);
            yield return LookDown(session.Player);
            press();   // 좌클릭 길게: 안전핀
            while (!session.Hands.Held.PinPulled && film.Seconds < 3.5f) yield return null;
            release();
            film.Note("안전핀 " + session.Hands.Held.PinPulled);
            while (film.Seconds < 2.6f) yield return null;
            press();   // 좌클릭: 불 바닥을 쓸듯이 분사
            film.Note("분사 시작");
            float outAt = -1;
            while (film.Rolling)
            {
                float sweep = 5f * Mathf.Sin((film.Seconds - 2.6f) * Mathf.PI * 1.4f);
                session.Player.RestorePhysicalPose(stand, yaw + sweep, pitch);
                if (fire.Extinguished && outAt < 0) { outAt = film.Seconds; film.Note("불 꺼짐"); }
                if (outAt >= 0 && film.Seconds > outAt + .8f) release();
                yield return null;
            }
            release();
            yield return Finish();
            Debug.Log("CG_PROMO fire 꺼짐 " + fire.Extinguished + " · 남은 약제 " + session.Hands.Held?.Agent.ToString("0.00"));

            float after = PromoFilm.ClearOrbit(fire.Position, 4.5f, 2.2f, 45, .4f, null, 30);
            yield return Roll(PromoFilm.Cinematic("fire-04-out", 6, PromoFilm.Orbit(6, () => fire.Position, 4.5f, 2.2f, after, 45, .4f)));
        }

        /// <summary>Logs whether the collapsed patient's head is inside anything solid (the AED shots must not show a head in a wall).</summary>
        private static void HeadClearance(PersonBody body, string shot)
        {
            var head = body != null && body.Animator != null && body.Animator.isHuman ? body.Animator.GetBoneTransform(HumanBodyBones.Head) : null;
            if (head == null) { Debug.Log("CG_PROMO " + shot + " 머리 뼈 없음"); return; }
            var inside = Physics.OverlapSphere(head.position, .12f, ~0, QueryTriggerInteraction.Ignore)
                .Where(c => c.GetComponentInParent<PersonBody>() == null).Select(c => c.name).ToArray();
            Debug.Log("CG_PROMO " + shot + " 머리 " + head.position.ToString("F2") + " 겹친 물체 " + (inside.Length == 0 ? "없음" : string.Join(", ", inside)));
        }

        private IEnumerator Roll(PromoFilm shot)
        {
            film = shot;
            yield return Finish();
        }

        private IEnumerator Finish()
        {
            while (film != null && film.Rolling) yield return null;
            if (film != null) UnityEngine.Object.Destroy(film.gameObject);
            film = null;
            yield return null;
        }
    }

    public sealed class PromoFilmSetupTests
    {
        [Test]
        public void SkippingAnUnconfiguredRecordingPreservesTheTestEnvironment()
        {
            string output = Environment.GetEnvironmentVariable(PromoFilm.Variable);
            string key = Environment.GetEnvironmentVariable(JevKey.Variable);
            float captureDelta = Time.captureDeltaTime;
            try
            {
                Environment.SetEnvironmentVariable(PromoFilm.Variable, null);
                Environment.SetEnvironmentVariable(JevKey.Variable, "off");
                Time.captureFramerate = 24;
                var fixture = new PromoFilmTests();
                Assert.Throws<IgnoreException>(() => fixture.SetUp());
                Assert.That(fixture.TearDown().MoveNext(), Is.False, "Skipped filming must not start a scene load.");
                Assert.That(Environment.GetEnvironmentVariable(JevKey.Variable), Is.EqualTo("off"));
                Assert.That(Time.captureFramerate, Is.EqualTo(24));
            }
            finally
            {
                Time.captureDeltaTime = captureDelta;
                Environment.SetEnvironmentVariable(JevKey.Variable, key);
                Environment.SetEnvironmentVariable(PromoFilm.Variable, output);
            }
        }
    }
}
#endif

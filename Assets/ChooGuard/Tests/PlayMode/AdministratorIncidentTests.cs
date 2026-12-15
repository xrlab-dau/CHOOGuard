#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ChooGuard.App.Fps.Emergency;
using ChooGuard.App.Fps.Shell;
using ChooGuard.App.Fps.Facilities;
using ChooGuard.App.Fps.Hud;
using NUnit.Framework;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace ChooGuard.Tests.PlayMode
{
    public sealed class AdministratorIncidentTests : RetainedEmergencySessionFixture
    {
        const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        string oldKey;
        EmergencySession session;
        static object Field(object owner, string name) => owner.GetType().GetField(name, Members).GetValue(owner);
        static void Set(object owner, string name, object value) => owner.GetType().GetField(name, Members).SetValue(owner, value);
        static object Call(object owner, string name, params object[] args) => owner.GetType().GetMethod(name, Members).Invoke(owner, args);

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            oldKey = Environment.GetEnvironmentVariable(JevKey.Variable);
            Environment.SetEnvironmentVariable(JevKey.Variable, "off");
            EmergencySession.NextSeed = 20261013;
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return Ready();
        }
        IEnumerator Ready()
        {
            float deadline = Time.realtimeSinceStartup + 180;
            while ((EmergencySession.Current?.Incidents == null || EmergencySession.Current.Crowd == null || EmergencySession.Current.Crowd.People.Count < 20) && Time.realtimeSinceStartup < deadline) yield return null;
            session = EmergencySession.Current;
            Assert.That(session?.Evaluation, Is.Not.Null);
            session.Player.SetExternalInputMode(true);
            session.Player.Resume(false);
            session.Incidents.enabled = false;
            for (int frame = 0; frame < 300 && session.Crowd.People.Count < session.Passengers; frame++) yield return null;
            Time.timeScale = 0;
        }
        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Environment.SetEnvironmentVariable(JevKey.Variable, oldKey);
            EmergencySession.NextSeed = 0;
            Time.timeScale = 1;
            yield return SceneManager.LoadSceneAsync(SceneFlow.TitleScene, LoadSceneMode.Single);
            HazardRegistry.Clear();
        }
        [UnityTest, Timeout(1200000)]
        public IEnumerator ManualCommitInvalidatesPendingNaturalReplyAndBothScenariosUseRealActions()
        {
            yield return CheckConsoleKeyboard();
            CheckExtinguisherAimBindings();
            CheckExtinguisherAccessPoints();
            var director = session.Incidents;
            Assert.That(director.TryStartAdministratorIncident(PracticeLesson.None, out _), Is.False);
            Assert.That(director.NaturalGenerationPaused, Is.False);

            // A real passenger-bound natural candidate, with a held offline magnitude reply.
            Environment.SetEnvironmentVariable(JevKey.Variable, "issue346-offline-administrator-test-key");
            var offline = new JevClient(null);
            Assert.That(offline.Available, Is.True, "The injected offline client must accept the test key format; it never sends HTTP.");
            Environment.SetEnvironmentVariable(JevKey.Variable, "off");
            Set(director, "jev", offline);
            var natural = ((IEnumerable)Call(director, "Origins")).Cast<object>().First(t => t != null && (string)Field(t, "Kind") == "overheat");
            var candidateType = typeof(IncidentDirector).GetNestedType("Candidate", BindingFlags.NonPublic);
            var candidate = Activator.CreateInstance(candidateType, true);
            Set(candidate, "Key", Field(natural, "Key")); Set(candidate, "Transition", natural);
            Set(candidate, "Scale", ImminenceScale.CalmOrigin);
            Set(candidate, "Levels", new[] { 0f, 0f, 0f, 0f, 1f });
            Set(candidate, "Rate", 100000f); Set(candidate, "JudgedAt", session.ShiftSeconds);
            Set(candidate, "JudgedState", Field(director, "stateHash"));
            ((IDictionary)Field(director, "candidates")).Add(Field(natural, "Key"), candidate);
            session.Player.Pause();
            Call(director, "Integrate", session.ShiftSeconds + 1);
            Assert.That(director.Stage, Is.EqualTo(IncidentDirector.Phase.Calm), "A delayed natural rating must not draw behind the administrator/pause window.");
            Assert.That((bool)Field(director, "applying"), Is.False);
            session.Player.Resume(false); Time.timeScale = 0;
            Func<Dictionary<string, object>, JevChoice, Action<Dictionary<string, JevAnswer>>, IEnumerator> ask = (state, question, done) => Reply(question, done);
            var pending = (IEnumerator)Call(director, "CompleteChosen", candidate, "offline admin collision", ask);
            Assert.That(pending.MoveNext(), Is.True, "Natural magnitude must actually be suspended before committing manually.");

            var console = session.GetComponentInChildren<FreeResponseConsole>(true);
            Assert.That(console, Is.Not.Null);
            session.Player.Pause();
            Call(console, "Show");
            Assert.That(console.Open, Is.True);
            const string routeKey = "chooguard.showRoute.v2";
            bool hadRoute = PlayerPrefs.HasKey(routeKey);
            int previousRoute = PlayerPrefs.GetInt(routeKey);
            try
            {
                // Do not save preferences: the local drill temporarily overrides visibility without changing them.
                PlayerPrefs.SetInt(routeKey, 0);
                Call(console, "Trigger", PracticeLesson.Fire);
                Assert.That(console.Open, Is.False);
                Assert.That(session.Player.IsPaused, Is.False, "Generating from the initial briefing must actually enter play.");
                Assert.That(session.Pause.BriefingDone, Is.True);
                Assert.That(GameSettings.ShowRoute, Is.False, "The drill must not rewrite the user's saved preference.");
                Assert.That(director.PlayerKnowsIncident, Is.True);
                Assert.That(session.GuideTarget, Is.SameAs(director.Main));
                Assert.That(session.GuideStatus, Is.EqualTo(EmergencySession.GuideState.Guiding).Or.EqualTo(EmergencySession.GuideState.Arrived));
                Assert.That(((IDictionary)Field(session.Map, "sources")).Contains("incident-" + director.Main.Id), Is.True);
                Assert.That(((IDictionary)Field(session.Hud.Compass, "markers")).Contains("incident-" + director.Main.Id), Is.True);
            }
            finally
            {
                if (hadRoute) PlayerPrefs.SetInt(routeKey, previousRoute); else PlayerPrefs.DeleteKey(routeKey);
            }
            Time.timeScale = 0;
            Assert.That(director.Main, Is.TypeOf<FireHazard>());
            Assert.That(session.Evaluation.Assessment.Administrator, Is.True);
            Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Aware), Is.True);
            Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Report), Is.False, "An administrator announcement must not count as the player's report.");
            Call(console, "AdvanceAdministratorNotice", .1f);
            Assert.That(console.AdministratorNoticeVisible, Is.True);
            float remaining = (float)Field(console, "noticeRemaining");
            session.Player.Pause(); Call(console, "AdvanceAdministratorNotice", 30f);
            Assert.That(console.AdministratorNoticeVisible, Is.False);
            Assert.That((float)Field(console, "noticeRemaining"), Is.EqualTo(remaining), "The notice must not expire behind a paused HUD.");
            session.Player.Resume(false); Time.timeScale = 0;
            Call(console, "AdvanceAdministratorNotice", .1f);
            Assert.That(console.AdministratorNoticeVisible, Is.True);
            Call(console, "Show"); Call(console, "AdvanceAdministratorNotice", 30f);
            Assert.That(console.AdministratorNoticeVisible, Is.False);
            Assert.That((float)Field(console, "noticeRemaining"), Is.GreaterThan(11));
            Call(console, "Close"); Time.timeScale = 0;
            var main = director.Main;
            int events = session.Log.Events;
            var delayed = (IEnumerator)pending.Current;
            while (delayed.MoveNext()) { }
            Set(director, "applying", true); // An obsolete finally must not clear the new epoch's flag.
            Assert.That(pending.MoveNext(), Is.False);
            Assert.That((bool)Field(director, "applying"), Is.True);
            Set(director, "applying", false);
            Assert.That(session.Log.Events, Is.EqualTo(events));
            Assert.That(director.Main, Is.SameAs(main));
            Assert.That(director.TryStartAdministratorIncident(PracticeLesson.Cardiac, out _), Is.False);
            Assert.That(director.SetNaturalGenerationPaused(false, out _), Is.False);
            Assert.That(HazardRegistry.Active.Count(h => h is FireHazard), Is.EqualTo(1));
            Assert.That(session.Evaluation.Assessment.Score, Is.Zero);
            CheckGuidedFireActions(director, (FireHazard)main);
            Call(director, "Finish", "검사 종료", "admin_collision_test");
            Assert.That(director.TryStartAdministratorIncident(PracticeLesson.Fire, out _), Is.False);

            // Fresh session, same loaded station. No private incident-state reset or second origin in one shift.
            yield return SceneManager.UnloadSceneAsync(SceneManager.GetSceneByName(SceneFlow.EmergencyScene));
            yield return null;
            EmergencySession.NextSeed = 20261013;
            typeof(PracticeShift).GetMethod("EnsureSession", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            yield return Ready();
            director = session.Incidents;
            Assert.That(director.AdministratorIncident, Is.False);
            Assert.That(director.NaturalGenerationPaused, Is.False);
            Assert.That(director.PlayerKnowsIncident, Is.False);
            Assert.That(session.Evaluation.Target, Is.Null);
            Assert.That(director.TryStartAdministratorIncident(PracticeLesson.Cardiac, out var cardiacFeedback), Is.True, cardiacFeedback);
            var patient = director.Main as CollapseHazard;
            Assert.That(patient?.NotBreathingNormally, Is.True);
            Assert.That(session.Evaluation.Target, Is.SameAs(patient));
            Assert.That(director.PlayerKnowsIncident, Is.True);
            Assert.That(director.TryGetKnownGuideTarget(out var firstTarget), Is.True);
            Assert.That(firstTarget, Is.SameAs(patient), "The initial notification must guide to the patient, not skip the examination and send the player to the AED.");
            Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Response), Is.False);
            Assert.That(session.Evaluation.Assessment.Score, Is.Zero);
            director.CheckInjured(patient.Person, true);
            Call(director, "RequestTeam", 1);
            Assert.That(director.TryGetKnownGuideTarget(out var assessedTarget), Is.True);
            Assert.That(assessedTarget, Is.SameAs(patient), "Breathing still needs to be checked before an AED errand.");
            director.CheckInjured(patient.Person, true);
            director.ToggleCompressions(patient.Person);
            Assert.That(patient.Compressing, Is.True);
            Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Response), Is.True);
            Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Help), Is.True);
            Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Breathing), Is.True);
            Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Compressions), Is.True);
            Assert.That(session.Evaluation.Assessment.OrderPoints, Is.EqualTo(30));
            CheckGuidedAedErrand(patient);
            Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Handover), Is.False);
            Assert.That(director.TryStartAdministratorIncident(PracticeLesson.Fire, out _), Is.False);
            var beforePause = session.Evaluation.Assessment.ToJson().ToString();
            session.Player.Pause(); session.Evaluation.Tick(90);
            Assert.That(session.Evaluation.Assessment.ToJson().ToString(), Is.EqualTo(beforePause));
            Assert.That(session.Log.ToJson("test")["response_assessment"]?["administrator"]?.Value<bool>(), Is.True);
        }
        static IEnumerator Reply(JevChoice question, Action<Dictionary<string, JevAnswer>> done)
        {
            yield return null;
            done(new Dictionary<string, JevAnswer> { [question.Id] = new JevAnswer { Score = 1 } });
        }

        IEnumerator CheckConsoleKeyboard()
        {
            var console = session.GetComponentInChildren<FreeResponseConsole>(true);
            // Match IntegratedInputPlayModeTests: a batch Editor has no focused
            // Game view, so its default focus policy discards injected keys.
            var previousSettings = InputSystem.settings.hideFlags == HideFlags.HideAndDontSave
                ? UnityEngine.Object.Instantiate(InputSystem.settings) : InputSystem.settings;
            var testSettings = UnityEngine.Object.Instantiate(previousSettings);
            testSettings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            testSettings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            InputSystem.settings = testSettings;
            var keyboard = InputSystem.AddDevice<Keyboard>();
            try
            {
                foreach (var key in new[] { Key.F8, Key.F8, Key.F7, Key.F7 })
                {
                    bool wasOpen = console.Open;
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState(key));
                    yield return null;
                    Assert.That(console.Open, Is.EqualTo(!wasOpen), key + " must toggle the console through its keyboard update.");
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                    yield return null;
                }
                Assert.That(console.Open, Is.False);
                Assert.That(session.Player.IsPaused, Is.False);
                Assert.That(session.Pause.Suppressed, Is.False);
            }
            finally
            {
                InputSystem.RemoveDevice(keyboard);
                InputSystem.settings = previousSettings;
                UnityEngine.Object.Destroy(testSettings);
                Time.timeScale = 0;
            }
        }

        void CheckExtinguisherAccessPoints()
        {
            var origin = session.Player.transform.position;
            float yaw = session.Player.YawDegrees;
            var approaches = new List<Vector3>();
            var rows = new JArray();
            int accessible = 0;
            try
            {
                foreach (var tool in UnityEngine.Object.FindObjectsByType<Extinguisher>(FindObjectsSortMode.None).Where(t => t.Hands == session.Hands))
                {
                    EquipmentAccess.Approaches(tool, session.Player, approaches);
                    rows.Add(new JObject { ["serial"] = tool.Serial, ["approaches"] = approaches.Count });
                    if (approaches.Count == 0) continue; // Guidance must exclude an inaccessible original placement.
                    Assert.That(tool.TryVisibleBounds(out var bounds), Is.True);
                    foreach (var feet in approaches)
                    {
                        var aim = bounds.center - (feet + Vector3.up * session.Player.EyeHeight);
                        session.Player.RestorePhysicalPose(feet, Mathf.Atan2(aim.x, aim.z) * Mathf.Rad2Deg,
                            -Mathf.Atan2(aim.y, new Vector2(aim.x, aim.z).magnitude) * Mathf.Rad2Deg);
                        Physics.SyncTransforms(); session.Player.RefreshInteraction();
                        Assert.That(session.Player.CurrentInteraction, Is.SameAs(tool), tool.Serial + " approach must target its actual body.");
                    }
                    accessible++;
                }
                Assert.That(accessible, Is.GreaterThan(0), "At least one registered extinguisher must remain available.");
                System.IO.File.WriteAllText("Library/LocalReview/fire-equipment-access-points.json", rows.ToString());
                Debug.Log("CG_FIRE_EQUIPMENT_ACCESS_POINTS " + rows);
            }
            finally { session.Player.RestorePhysicalPose(origin, yaw, 0); }
        }

        void CheckExtinguisherAimBindings()
        {
            var origin = session.Player.transform.position;
            float yaw = session.Player.YawDegrees;
            var rows = new JArray();
            var inaccessible = new List<string>();
            foreach (var tool in UnityEngine.Object.FindObjectsByType<Extinguisher>(FindObjectsSortMode.None).Where(t => t.Hands == session.Hands))
            {
                var renderers = tool.GetComponentsInChildren<Renderer>().Where(r => r.enabled && !r.forceRenderingOff).ToArray();
                var bounds = new Bounds(tool.transform.position, Vector3.zero);
                if (renderers.Length > 0) { bounds = renderers[0].bounds; foreach (var r in renderers) bounds.Encapsulate(r.bounds); }
                bool visible = false;
                var blockers = new JArray();
                for (int i = 0; i < 16 && !visible; i++)
                {
                    var offset = Quaternion.Euler(0, i * 22.5f, 0) * Vector3.forward * 1.25f;
                    if (!NavMesh.SamplePosition(tool.transform.position + offset, out var floor, .5f, NavMesh.AllAreas) || Mathf.Abs(floor.position.y - tool.transform.position.y) > 1) continue;
                    var eye = floor.position + Vector3.up * session.Player.EyeHeight;
                    var direction = bounds.center - eye;
                    if (Physics.Raycast(eye, direction.normalized, out var hit, direction.magnitude + .03f, ~(1 << 2), QueryTriggerInteraction.Ignore))
                        blockers.Add(hit.collider.name);
                    else continue;
                    if (!hit.collider.transform.IsChildOf(tool.transform)) continue;
                    float aimYaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                    float pitch = -Mathf.Atan2(direction.y, new Vector2(direction.x, direction.z).magnitude) * Mathf.Rad2Deg;
                    session.Player.RestorePhysicalPose(floor.position, aimYaw, pitch);
                    Physics.SyncTransforms(); session.Player.RefreshInteraction();
                    visible = renderers.Length > 0 && ReferenceEquals(session.Player.CurrentInteraction, tool);
                }
                rows.Add(new JObject { ["serial"] = tool.Serial, ["position"] = tool.transform.position.ToString("F3"), ["visualCentre"] = bounds.center.ToString("F3"), ["visualSize"] = bounds.size.ToString("F3"), ["renderers"] = renderers.Length, ["physicalAimHit"] = visible, ["firstHits"] = blockers });
                if (!visible) inaccessible.Add(tool.Serial);
            }
            session.Player.RestorePhysicalPose(origin, yaw, 0);
            System.IO.File.WriteAllText("Library/LocalReview/fire-equipment-aim-bindings.json", rows.ToString());
            Debug.Log("CG_FIRE_EQUIPMENT_AIM_BINDINGS " + rows);
            Assert.That(inaccessible, Is.Empty, "Each body must have an aimable collider. Render visibility and real pickup are checked separately at the guidance endpoint.");
        }

        void CheckGuidedAedErrand(CollapseHazard patient)
        {
            const string key = "chooguard.guidance";
            bool had = PlayerPrefs.HasKey(key);
            int previous = PlayerPrefs.GetInt(key);
            var origin = session.Player.transform.position;
            float yaw = session.Player.YawDegrees;
            AedCabinet cabinet = null;
            try
            {
                PlayerPrefs.SetInt(key, (int)GuidanceLevel.Guided);
                session.RefreshGuide();
                if (session.GuideTarget?.Label != "AED 보관함")
                    foreach (var device in UnityEngine.Object.FindObjectsByType<AedCabinet>(FindObjectsSortMode.None).Where(c => c.Hands == session.Hands))
                    {
                        var probes = new List<Vector3>(); EquipmentAccess.Approaches(device, session.Player, probes);
                        Debug.Log("CG_AED_ACCESS position=" + device.transform.position + " approaches=" + probes.Count);
                        var views = (IDictionary)typeof(EquipmentAccess).GetField("views", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                        if (views.Contains(device)) Debug.Log("CG_AED_VISUAL_DIAGNOSTICS " + string.Join(" | ", ((ChooGuard.App.Fps.TrainDeparture.VisualSceneIndex)Field(views[device], "Index")).Diagnostics));
                    }
                Assert.That(session.GuideTarget?.Label, Is.EqualTo("AED 보관함"));
                Assert.That(session.ResponseGuide.Instruction, Does.Contain("AED 확보"));
                cabinet = UnityEngine.Object.FindObjectsByType<AedCabinet>(FindObjectsSortMode.None)
                    .First(c => c.Hands == session.Hands && (c.transform.position - session.GuideTarget.Position).sqrMagnitude < .01f);
                Assert.That(cabinet.Hands, Is.SameAs(session.Hands));
                Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Delivered), Is.False);
                session.Player.RestorePhysicalPose(StationWorld.OnNavMesh(cabinet.transform.position), yaw, 0);
                Assert.That(cabinet.TryInteract(session.Player, out _), Is.True);
                Assert.That(session.GuideTarget, Is.SameAs(patient), "Taking the AED must immediately guide back to the patient.");
                Assert.That(session.ResponseGuide.Instruction, Does.Contain("AED를 환자 곁에 놓기"));
                Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Delivered), Is.False, "Taking an AED is not delivering it.");
                Assert.That(cabinet.TryInteract(session.Player, out _), Is.True);
                Assert.That(session.GuideTarget?.Label, Is.EqualTo("AED 보관함"), "Returning the AED must restore its errand immediately.");
            }
            finally
            {
                if (cabinet != null && session.Hands.Aed == cabinet.Unit) session.Hands.StoreAed(cabinet);
                session.Player.RestorePhysicalPose(origin, yaw, 0);
                if (had) PlayerPrefs.SetInt(key, previous); else PlayerPrefs.DeleteKey(key);
            }
        }

        void CheckGuidedFireActions(IncidentDirector director, FireHazard fire)
        {
            const string key = "chooguard.guidance";
            bool had = PlayerPrefs.HasKey(key);
            int previous = PlayerPrefs.GetInt(key);
            var origin = session.Player.transform.position;
            float yaw = session.Player.YawDegrees;
            try
            {
                PlayerPrefs.SetInt(key, (int)GuidanceLevel.Guided); // never persist the fixture's preference
                session.RefreshGuide();
                Assert.That(session.ResponseGuide.Instruction, Does.Contain("상황 보고"));
                Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Report), Is.False);
                Call(director, "Call", Agency.Fire, "시민 신고", fire, null);
                Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Dispatch), Is.False, "A citizen's dispatch must not award the player's request.");
                Call(director, "Report", fire);
                Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Dispatch), Is.True, "The guided radio report actually requests dispatch and must not leave the guide stuck asking for it again.");
                Assert.That(session.ResponseGuide.Instruction, Does.Contain("승객 대피 안내"));
                Call(director, "Announce");
                session.RefreshGuide();
                var callPoints = UnityEngine.Object.FindObjectsByType<CallPointButton>(FindObjectsSortMode.None);
                if (callPoints.Length == 0)
                {
                    Assert.That(session.Evaluation.Assessment.Excluded(ResponseAction.Alarm), Is.True, "A station with no call point must not lose points for it.");
                    Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Alarm), Is.False, "Exclusion is not a performed action.");
                    Assert.That(session.Evaluation.Report(), Does.Contain("현재 장면에 조작 가능한 발신기가 없음"));
                }
                if (session.GuideTarget?.Label == "발신기")
                {
                    var buttons = UnityEngine.Object.FindObjectsByType<CallPointButton>(FindObjectsSortMode.None);
                    var button = buttons.First(b => (b.transform.position - session.GuideTarget.Position).sqrMagnitude < .01f);
                    Assert.That(button.TryInteract(session.Player, out _), Is.True);
                    session.Evaluation.Tick(.01f);
                    session.RefreshGuide();
                }
                Assert.That(session.ResponseGuide.HoldPosition, Is.False, "The real station must have a usable, reachable extinguisher; do not merely say that one exists.");
                Assert.That(session.GuideTarget?.Label, Is.EqualTo("소화기"));
                var tool = UnityEngine.Object.FindObjectsByType<Extinguisher>(FindObjectsSortMode.None)
                    .First(e => (e.transform.position - session.GuideTarget.Position).sqrMagnitude < .01f);
                Assert.That(tool.Defective, Is.False);
                Assert.That(session.ResponseGuide.Instruction, Does.Contain("소화기 확보"));
                var goal = session.GuideTarget.Position;
                session.RefreshGuide(); session.RefreshGuide();
                Assert.That(session.GuideTarget.Position, Is.EqualTo(goal), "Repeated refresh must not keep choosing another appliance.");
                var access = session.GuideTarget.Scene;
                var aim = tool.GetComponentsInChildren<Renderer>().First(r => r.enabled).bounds.center - (access + Vector3.up * session.Player.EyeHeight);
                float accessYaw = Mathf.Atan2(aim.x, aim.z) * Mathf.Rad2Deg;
                float accessPitch = -Mathf.Atan2(aim.y, new Vector2(aim.x, aim.z).magnitude) * Mathf.Rad2Deg;
                session.Player.RestorePhysicalPose(access, accessYaw, accessPitch);
                Physics.SyncTransforms(); session.Player.RefreshInteraction();
                Assert.That(session.Player.CurrentInteraction, Is.SameAs(tool), "The actual guidance endpoint must expose the real extinguisher, not a wall or empty marker.");
                CaptureEquipmentView();
                session.RefreshGuide();
                Assert.That(session.GuideStatus, Is.EqualTo(EmergencySession.GuideState.Arrived));
                Assert.That(((IDictionary)Field(session.Hud.Compass, "markers")).Contains("guide-next"), Is.True, "Arrival must not erase the destination.");
                var view = session.GetComponentInChildren<RouteGuidanceView>(true);
                Call(view, "LateUpdate");
                Assert.That(view.DestinationVisible, Is.True);
                Assert.That(session.GuideTarget?.Label, Is.EqualTo("소화기"), "Arrival alone must not advance the objective.");
                Assert.That(session.Player.TryInteract(), Is.True);
                session.RefreshGuide();
                Assert.That(session.GuideTarget, Is.SameAs(fire));
                Assert.That(session.ResponseGuide.Instruction, Does.Contain("안전핀"));
                Assert.That(session.Evaluation.Assessment.Has(ResponseAction.Pin), Is.False);
                var knownPlanner = new GuideRoute(session.World);
                director.GiveKnownObstructions(knownPlanner);
                Assert.That(knownPlanner.BlocksKnownDestination(fire.Position), Is.True, "A nearby extinguisher inside known fire danger must still be excluded.");

                var route = new List<Vector3>();
                var planner = new GuideRoute(session.World);
                var boundary = fire.Scene + Vector3.right * (fire.ApproachRadius + 2.5f);
                Assert.That(planner.Plan(boundary, fire, route, 3f), Is.EqualTo(GuideRoute.Outcome.Arrived));
                Assert.That(planner.Plan(boundary, fire, route), Is.Not.EqualTo(GuideRoute.Outcome.Arrived));
            }
            finally
            {
                session.Hands.Drop();
                session.Player.RestorePhysicalPose(origin, yaw, 0);
                if (had) PlayerPrefs.SetInt(key, previous); else PlayerPrefs.DeleteKey(key);
            }
        }

        void CaptureEquipmentView()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
            var target = RenderTexture.GetTemporary(1024, 576, 24, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            Texture2D picture = null;
            try
            {
                var request = new UnityEngine.Rendering.RenderPipeline.StandardRequest { destination = target };
                if (!UnityEngine.Rendering.RenderPipeline.SupportsRenderRequest(session.Player.PlayerCamera, request)) return;
                UnityEngine.Rendering.RenderPipeline.SubmitRenderRequest(session.Player.PlayerCamera, request);
                RenderTexture.active = target;
                picture = new Texture2D(1024, 576, TextureFormat.RGB24, false);
                picture.ReadPixels(new Rect(0, 0, 1024, 576), 0, 0); picture.Apply();
                System.IO.File.WriteAllBytes("Library/LocalReview/extinguisher-visible-approach.png", picture.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                if (picture != null) UnityEngine.Object.Destroy(picture);
                RenderTexture.ReleaseTemporary(target);
            }
        }
    }
}
#endif

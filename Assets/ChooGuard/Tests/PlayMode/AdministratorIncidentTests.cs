#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ChooGuard.App.Fps.Emergency;
using ChooGuard.App.Fps.Shell;
using NUnit.Framework;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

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
            Call(director, "Finish", "검사 종료", "admin_collision_test");
            Assert.That(director.TryStartAdministratorIncident(PracticeLesson.Fire, out _), Is.False);

            // Fresh session, same loaded station. No private incident-state reset or second origin in one shift.
            yield return SceneManager.UnloadSceneAsync(SceneManager.GetSceneByName(SceneFlow.EmergencyScene));
            yield return null;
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
    }
}
#endif

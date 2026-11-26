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
            Func<Dictionary<string, object>, JevChoice, Action<Dictionary<string, JevAnswer>>, IEnumerator> ask = (state, question, done) => Reply(question, done);
            var pending = (IEnumerator)Call(director, "CompleteChosen", candidate, "offline admin collision", ask);
            Assert.That(pending.MoveNext(), Is.True, "Natural magnitude must actually be suspended before committing manually.");

            Assert.That(director.TryStartAdministratorIncident(PracticeLesson.Fire, out var fireFeedback), Is.True, fireFeedback);
            Assert.That(director.Main, Is.TypeOf<FireHazard>());
            Assert.That(session.Evaluation.Assessment.Administrator, Is.True);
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
            Assert.That(director.TryStartAdministratorIncident(PracticeLesson.Cardiac, out var cardiacFeedback), Is.True, cardiacFeedback);
            var patient = director.Main as CollapseHazard;
            Assert.That(patient?.NotBreathingNormally, Is.True);
            Assert.That(session.Evaluation.Target, Is.SameAs(patient));
            director.CheckInjured(patient.Person, true);
            Call(director, "RequestTeam", 1);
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

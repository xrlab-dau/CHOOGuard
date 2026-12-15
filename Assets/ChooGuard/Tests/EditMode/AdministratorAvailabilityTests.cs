#if UNITY_INCLUDE_TESTS
using System.Reflection;
using ChooGuard.App.Fps.Emergency;
using ChooGuard.App.Fps.Shell;
using NUnit.Framework;
using UnityEngine;

namespace ChooGuard.Tests.EditMode
{
    public sealed class AdministratorAvailabilityTests
    {
        GameObject owner;
        IncidentDirector director;
        bool previousFree, previousLoading;
        static void Free(bool value) => typeof(PracticeShift).GetProperty(nameof(PracticeShift.Free)).SetValue(null, value);
        static void Loading(bool value) => typeof(SceneFlow).GetProperty(nameof(SceneFlow.Loading)).SetValue(null, value);
        [SetUp]
        public void SetUp()
        {
            previousFree = PracticeShift.Free; previousLoading = SceneFlow.Loading;
            Free(true); Loading(false);
            owner = new GameObject("Inactive administrator availability fixture"); owner.SetActive(false);
            var session = owner.AddComponent<EmergencySession>();
            director = owner.AddComponent<IncidentDirector>();
            typeof(IncidentDirector).GetField("session", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(director, session);
        }
        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(owner);
            Free(previousFree); Loading(previousLoading);
        }
        [Test]
        public void LoadingDisablesTheOldConsoleWithoutConsumingAnIncidentOrPauseSetting()
        {
            Assert.That(director.CanStartAdministratorIncident, Is.True);
            Loading(true);
            Assert.That(director.CanUseAdministrator, Is.False);
            Assert.That(director.CanStartAdministratorIncident, Is.False);
            Assert.That(director.TryStartAdministratorIncident(PracticeLesson.Fire, out _), Is.False);
            Assert.That(director.SetNaturalGenerationPaused(true, out _), Is.False);
            Assert.That(director.Main, Is.Null);
            Assert.That(director.AdministratorIncident, Is.False);
            Assert.That(director.NaturalGenerationPaused, Is.False);
            Loading(false);
            Assert.That(director.CanStartAdministratorIncident, Is.True);
        }
        [Test]
        public void LeavingFreeModeDisablesBothAdministratorCommands()
        {
            Assert.That(director.CanUseAdministrator, Is.True);
            Free(false);
            Assert.That(director.CanUseAdministrator, Is.False);
            Assert.That(director.TryStartAdministratorIncident(PracticeLesson.Cardiac, out _), Is.False);
            Assert.That(director.SetNaturalGenerationPaused(true, out _), Is.False);
            Assert.That(director.Main, Is.Null);
        }
    }
}
#endif

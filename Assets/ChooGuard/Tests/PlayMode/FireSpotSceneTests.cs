#if UNITY_INCLUDE_TESTS
using System.Collections;
using System.Linq;
using System.Reflection;
using ChooGuard.App.Fps.Emergency;
using ChooGuard.App.Fps.Shell;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using static ChooGuard.Tests.PlayMode.PracticeLessonSceneTests;

namespace ChooGuard.Tests.PlayMode
{
    /// <summary>
    /// The overheating bag of a passenger (맞이방 작은 불) lights a natural distance away: on the floor beside its owner, not under
    /// anyone, not on or under a bench (2026-12-01 홍보 영상: 벤치 끝에 앉은 승객 바로 발밑에서 불이 났다).
    /// </summary>
    public sealed class FireSpotSceneTests
    {
        private string savedKey;

        [SetUp]
        public void SetUp()
        {
            savedKey = System.Environment.GetEnvironmentVariable(JevKey.Variable);
            System.Environment.SetEnvironmentVariable(JevKey.Variable, "off");
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            System.Environment.SetEnvironmentVariable(JevKey.Variable, savedKey);
            yield return SceneManager.LoadSceneAsync(SceneFlow.TitleScene, LoadSceneMode.Single);
            yield return null;
        }

        [UnityTest, Timeout(1200000)]
        public IEnumerator OverheatingBagLightsBesideItsOwnerClearOfPeopleAndBenches()
        {
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            yield return WaitFor(() => session.ShiftSeconds > 25, 600, "근무 시계가 가지 않습니다.");

            var bagSpot = typeof(IncidentDirector).GetMethod("BagSpot", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(bagSpot, Is.Not.Null, "IncidentDirector.BagSpot 이 없습니다.");
            var people = Object.FindObjectsByType<Passenger>(FindObjectsSortMode.None).Where(p => p.Body != null && !p.Aboard).ToArray();
            // 2층 맞이방 의자에 앉은 사람 먼저(이웃이 붙어 앉아 가장 어렵다), 그다음 서 있는 사람.
            var owners = people.Where(p => p.transform.position.y > 6 && p.transform.position.y < 9 && !p.Body.Scripted)
                .OrderBy(p => p.Body.Seat == PersonBody.SeatPhase.Seated ? 0 : 1).Take(16).ToArray();
            Assert.That(owners.Count(p => p.Body.Seat == PersonBody.SeatPhase.Seated), Is.GreaterThan(3), "맞이방 의자에 앉은 사람이 너무 적습니다.");

            var faults = new System.Collections.Generic.List<string>();
            int found = 0;
            foreach (var owner in owners)
            {
                var spot = (Vector3?)bagSpot.Invoke(session.Incidents, new object[] { owner });
                if (spot == null) continue;
                found++;
                var at = spot.Value;
                float own = Flat(at - owner.transform.position);
                float others = people.Where(p => p != owner && Mathf.Abs(p.transform.position.y - at.y) < 2.5f).Select(p => Flat(p.transform.position - at)).DefaultIfEmpty(99).Min();
                bool overhead = Physics.RaycastAll(at + Vector3.up * .05f, Vector3.up, 1.2f, ~0, QueryTriggerInteraction.Ignore).Any(h => h.collider.GetComponentInParent<PersonBody>() == null);
                var line = owner.name + (owner.Body.Seat == PersonBody.SeatPhase.Seated ? "(앉음)" : "(섬)") + " 불 " + at.ToString("F2") + " · 주인과 " + own.ToString("0.00") +
                           " m · 가장 가까운 남 " + others.ToString("0.00") + " m · 위가 막힘 " + overhead;
                Debug.Log("CG_FIRE_SPOT " + line);
                if (own < IncidentDirector.BagFromOwner - .05f || own > 1.8f || others < .9f || overhead) faults.Add(line);
            }
            Assert.That(found, Is.GreaterThan(owners.Length / 2), "가방 둘 자리를 거의 찾지 못했습니다(" + found + "/" + owners.Length + ").");
            Assert.That(faults, Is.Empty, "사람에게 너무 가깝거나 의자 아래인 불 자리:\n" + string.Join("\n", faults));
        }

        private static float Flat(Vector3 v) { v.y = 0; return v.magnitude; }
    }
}
#endif

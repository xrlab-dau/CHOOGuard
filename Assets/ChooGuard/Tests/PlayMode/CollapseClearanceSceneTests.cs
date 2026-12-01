#if UNITY_INCLUDE_TESTS
using System.Collections;
using System.Linq;
using ChooGuard.App.Fps.Emergency;
using ChooGuard.App.Fps.Shell;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using static ChooGuard.Tests.PlayMode.PracticeLessonSceneTests;

namespace ChooGuard.Tests.PlayMode
{
    /// <summary>
    /// A passenger who collapses with their back to a wall must not end up with the head inside it (2026-12-01 홍보 영상: 유리벽을 보고 서
    /// 있던 승객이 쓰러지자 머리가 난간에 묻혀 AED 장면 내내 보였다). PersonBody.TurnToLieClear turns them along the wall first.
    /// </summary>
    public sealed class CollapseClearanceSceneTests
    {
        private string savedKey;

        [SetUp]
        public void SetUp()
        {
            // 외부 판정(JEV)에 연결하지 않는다.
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
        public IEnumerator PassengerCollapsingWithBackToAWallLiesClearOfIt()
        {
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            yield return WaitFor(() => session.ShiftSeconds > 5, 300, "근무 시계가 가지 않습니다.");

            // 2층 맞이방에 서 있는 승객 하나를, 가까운 벽 바로 앞에 벽을 등지고 세운다.
            Passenger person = null;
            Vector3 stand = default, toWall = default;
            foreach (var candidate in Object.FindObjectsByType<Passenger>(FindObjectsSortMode.None))
            {
                if (candidate.Hurt || candidate.Body == null || candidate.Body.Seat != PersonBody.SeatPhase.None || candidate.Body.Scripted) continue;
                var at = candidate.transform.position;
                if (at.y < 6f || at.y > 9f) continue;
                for (int k = 0; k < 16 && person == null; k++)
                {
                    var direction = Quaternion.AngleAxis(k * 22.5f, Vector3.up) * Vector3.forward;
                    foreach (var hit in Physics.SphereCastAll(at + Vector3.up * .35f, .22f, direction, 8f, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
                    {
                        if (hit.distance <= 0 || hit.collider.GetComponentInParent<PersonBody>() != null) continue;
                        // 벽처럼 서 있는 면만(바닥 턱·의자 다리가 아니라): 1.2 m 높이에서도 막혀야 한다.
                        if (!Physics.Raycast(at + Vector3.up * 1.2f, direction, hit.distance + .6f, ~0, QueryTriggerInteraction.Ignore)) break;
                        var guess = at + direction * Mathf.Max(0, hit.distance - .2f);
                        if (NavMesh.SamplePosition(guess, out var floor, .4f, NavMesh.AllAreas) && Vector3.Distance(floor.position, guess) < .3f)
                        {
                            person = candidate; stand = floor.position; toWall = direction;
                        }
                        break;
                    }
                }
                if (person != null) break;
            }
            Assert.That(person, Is.Not.Null, "벽 가까이 세울 승객을 찾지 못했습니다.");
            Assert.That(person.Body.ReturnToNavMesh(stand), Is.True);
            person.Body.Stop();
            // 쓰러지는 자세는 뒤로 넘어간다: 벽(유리 난간)에 등을 대고 선 사람이 머리를 벽에 묻었다.
            person.transform.rotation = Quaternion.LookRotation(-toWall, Vector3.up);
            yield return null;

            // 카메라에 안 보이는 사람의 애니메이터는 뼈를 갱신하지 않을 수 있다: 쓰러지는 자세가 실제로 돌도록 한다.
            person.Body.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            Look(session.Player, stand + Vector3.up * .3f);
            float before = person.transform.eulerAngles.y;
            person.Injure("테스트 · 벽 앞에서 쓰러짐", true);
            float turnedAtOnce = Mathf.DeltaAngle(before, person.transform.eulerAngles.y);
            yield return new WaitForSeconds(4f);

            var animator = person.Body.Animator;
            Assert.That(animator != null && animator.isHuman, Is.True, "사람 뼈대가 없습니다.");
            var head = animator.GetBoneTransform(HumanBodyBones.Head).position;
            var hips = animator.GetBoneTransform(HumanBodyBones.Hips).position;
            var root = person.transform.position;
            var inside = Physics.OverlapSphere(head, .12f, ~0, QueryTriggerInteraction.Ignore)
                .Where(c => c.GetComponentInParent<PersonBody>() == null).Select(c => c.name).ToArray();
            float turned = Vector3.Angle(Vector3.ProjectOnPlane(person.transform.forward, Vector3.up), toWall);
            Debug.Log("CG_COLLAPSE_CLEAR 서 있던 곳 " + stand.ToString("F2") + " 벽 방향 " + toWall.ToString("F2") + " · 쓰러질 때 " + turnedAtOnce.ToString("0") +
                      "° 돎 · 4초 뒤 벽 쪽에서 " + turned.ToString("0") + "° · 뿌리 " + root.ToString("F2") + " 엉덩이 높이 " + (hips.y - root.y).ToString("F2") +
                      " 머리 " + head.ToString("F2") + " (바닥 위 " + (head.y - root.y).ToString("F2") + ") · 겹침 " + (inside.Length == 0 ? "없음" : string.Join(", ", inside)));
            Assert.That(head.y - root.y, Is.LessThan(.6f), "쓰러진 승객이 바닥에 눕지 않았습니다(머리가 바닥 위 " + (head.y - root.y).ToString("F2") + " m).");
            Assert.That(inside, Is.Empty, "쓰러진 승객의 머리가 벽 안에 있습니다: " + string.Join(", ", inside));
        }
    }
}
#endif

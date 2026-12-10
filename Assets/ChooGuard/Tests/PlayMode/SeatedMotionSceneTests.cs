#if UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
    /// Nobody moves across the floor in a sitting pose (2026-12-01 홍보 영상: 앉은 자세 그대로 미끄러져 가는 시민이 보였다). A person
    /// whose animator is in a chair pose (앉기·앉은 채·일어서기·앉은 채 늘어짐), crouched (숙이기), kneeling (처치) or down on the floor
    /// must stay where they are, relative to what they sit in (the train carrier for riders); to go anywhere they first stand
    /// up. Watched over an ordinary shift and the practice scenarios that move people out of their seats.
    /// </summary>
    public sealed class SeatedMotionSceneTests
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

        [UnityTest, Timeout(1800000)]
        public IEnumerator NobodySlidesWhileSitting([Values("", "지진", "시설·정전", "환자·가슴통증", "화재")] string practice)
        {
            EmergencySession session = null;
            if (practice == "")
            {
                Assert.That(PracticeShift.ArmFree(), Is.True);
                yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
                yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
                session = EmergencySession.Current;
                session.Player.SetExternalInputMode(true);
                Assert.That(session.Player.Resume(false), Is.True);
            }
            else if (practice == "화재")
            {
                Assert.That(PracticeShift.Arm(PracticeShift.FireFamily), Is.True);
                yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
                yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null && EmergencySession.Current.Incidents.Practicing, 600, "연습 세션이 생기지 않았습니다.");
                session = EmergencySession.Current;
                session.Player.SetExternalInputMode(true);
                Assert.That(session.Player.Resume(false), Is.True);
            }
            else yield return StartPractice(practice, s => session = s);

            var watch = new SeatWatch();
            float until = Time.time + 75f;
            while (Time.time < until)
            {
                watch.Sample();
                yield return null;
            }
            Debug.Log("CG_SEATED_MOTION " + (practice == "" ? "자유 근무" : practice) + " · 앉은 자세로 본 사람 " + watch.SeatedSeen + "명 · 움직인 사람 " + watch.Offences.Count +
                      (watch.Offences.Count == 0 ? "" : "\n" + string.Join("\n", watch.Offences.Values.Take(25))));
            Assert.That(watch.SeatedSeen, Is.GreaterThan(0), "앉은 사람을 한 명도 보지 못했습니다(측정이 비었습니다).");
            Assert.That(watch.Offences, Is.Empty, "앉은 자세로 움직인 사람이 있습니다:\n" + string.Join("\n", watch.Offences.Values.Take(10)));
        }

        /// <summary>Per body: how far it has gone, in its own parent's frame, while its animator stayed in a chair pose.</summary>
        private sealed class SeatWatch
        {
            // 의자에 앉은 자세, 쪼그려 앉은 자세(숙이기), 무릎 꿇은 자세(처치), 바닥에 쓰러진 자세.
            private static readonly Dictionary<int, string> chairStates = new[]
            {
                PersonBody.SitDown, PersonBody.SitIdle, PersonBody.StandUp, "앉은 채 늘어짐",
                "숙이기", "숙인 채", "일어서기", "무릎 꿇기", "처치", "무릎 펴기", "쓰러지는 중", "쓰러짐",
            }.ToDictionary(Animator.StringToHash, n => n);

            private readonly Dictionary<PersonBody, (Transform Parent, Vector3 Local, Vector3 Start, PersonBody.SeatPhase Phase)> last =
                new Dictionary<PersonBody, (Transform, Vector3, Vector3, PersonBody.SeatPhase)>();
            private readonly HashSet<PersonBody> seen = new HashSet<PersonBody>();
            public readonly Dictionary<PersonBody, string> Offences = new Dictionary<PersonBody, string>();
            public int SeatedSeen => seen.Count;

            public void Sample()
            {
                foreach (var body in PersonBody.All.ToArray())
                {
                    if (body == null || body.Animator == null || !body.isActiveAndEnabled) continue;
                    var info = body.Animator.GetCurrentAnimatorStateInfo(0);
                    bool chair = chairStates.TryGetValue(info.shortNameHash, out var state);
                    // 앉는 중(돌아서 물러섬·몸 낮춤)과 일어서는 중(내려서는 걸음)은 PersonBody 가 원점을 정해 옮긴다: 따로 본다.
                    var phase = body.Seat;
                    bool steady = phase == PersonBody.SeatPhase.Seated || phase == PersonBody.SeatPhase.None;
                    // 에스컬레이터·엘리베이터에 탄 채(웅크린 부상자 등)는 탈것이 옮긴다.
                    if (!chair || !steady || body.Riding != null) { last.Remove(body); continue; }
                    seen.Add(body);
                    var parent = body.transform.parent;
                    var local = parent != null ? parent.InverseTransformPoint(body.transform.position) : body.transform.position;
                    if (!last.TryGetValue(body, out var before) || before.Parent != parent || before.Phase != phase)
                    {
                        last[body] = (parent, local, local, phase);
                        continue;
                    }
                    // 한 프레임에 25 cm 넘게 옮겨진 것은 코드가 일부러 옮긴 것(Warp)이지 미끄러짐이 아니다: 거기서부터 다시 잰다.
                    var step = local - before.Local; step.y = 0;
                    last[body] = (parent, local, step.magnitude > .25f ? local : before.Start, phase);
                    var moved = local - last[body].Start;
                    moved.y = 0;
                    if (moved.magnitude < .3f || Offences.ContainsKey(body)) continue;
                    var person = body.GetComponent<Passenger>();
                    Offences[body] = body.name + " · " + state + " 자세로 " + moved.magnitude.ToString("0.00") + " m 움직임 · Seat " + phase +
                                     " · Scripted " + body.Scripted + " · 활동 " + (person != null ? person.Current.ToString() : "-") +
                                     " · 다침 " + (person != null && person.Hurt) + " · 부모 " + (parent != null ? parent.name : "-") +
                                     " · 위치 " + body.transform.position.ToString("F1") + " · t " + Time.time.ToString("0.0");
                }
            }
        }
    }
}
#endif

#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ChooGuard.App.Fps;
using ChooGuard.App.Fps.Emergency;
using ChooGuard.App.Fps.Shell;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using static ChooGuard.Tests.PlayMode.PracticeLessonSceneTests;
using Object = UnityEngine.Object;

namespace ChooGuard.Tests.PlayMode
{
    /// <summary>
    /// 맵 점검(로컬 전용): 역 씬에서 지지직거리는 면(같은 평면에 겹친 면, z-fighting)과 서로 파고든 물체, 물체를 뚫고 걷는 승객을 찾는다.
    /// CG_MAP_SURVEY 가 출력 폴더를 가리킬 때만 돈다. report.txt 와 shots/*.jpg 를 남긴다.
    /// </summary>
    public sealed class MapSurveyTests
    {
        private const string Variable = "CG_MAP_SURVEY";
        private string root, savedKey;

        [SetUp]
        public void SetUp()
        {
            root = Environment.GetEnvironmentVariable(Variable);
            if (string.IsNullOrEmpty(root) || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore(Variable + " 가 없어 맵 점검을 하지 않습니다.");
            Directory.CreateDirectory(Path.Combine(root, "shots"));
            savedKey = Environment.GetEnvironmentVariable(JevKey.Variable);
            Environment.SetEnvironmentVariable(JevKey.Variable, "off");
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Environment.SetEnvironmentVariable(JevKey.Variable, savedKey);
            yield return SceneManager.LoadSceneAsync(SceneFlow.TitleScene, LoadSceneMode.Single);
            yield return null;
        }

        [UnityTest, Timeout(3600000)]
        public IEnumerator SurveyStation()
        {
            LogAssert.ignoreFailingMessages = true;
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            yield return WaitFor(() => session.ShiftSeconds > 20, 600, "근무 시계가 가지 않습니다.");

            var report = new StringBuilder();
            var shooter = new Shooter(640, 360);
            try
            {
                // 1. 같은 평면에 겹친 면
                var fights = ZFights(report);
                Flush(report);
                yield return null;
                int k = 0;
                foreach (var spot in fights.Take(40))
                {
                    var view = shooter.FaceView(spot.At, spot.Normal);
                    if (view == null) { report.Append("Z").Append(k.ToString("00")).Append(" 찍을 자리 없음\n"); k++; continue; }
                    float score = shooter.Save(Path.Combine(root, "shots", "z" + k.ToString("00") + ".jpg"), view.Value.pos, view.Value.rot);
                    report.Append("Z").Append(k.ToString("00")).Append(" 지지직 ").Append((score * 100).ToString("0.00")).Append("% cam ").Append(view.Value.pos.ToString("F1")).Append('\n');
                    k++;
                    if (k % 5 == 0) yield return null;
                }
                Flush(report);

                // 2. 서로 파고든 충돌체
                var overlaps = StaticOverlaps(report);
                Flush(report);
                k = 0;
                foreach (var spot in overlaps.Take(30))
                {
                    var view = shooter.AroundView(spot.At);
                    if (view != null) shooter.Save(Path.Combine(root, "shots", "o" + k.ToString("00") + ".jpg"), view.Value.pos, view.Value.rot);
                    report.Append("O").Append(k.ToString("00")).Append(view == null ? " 찍을 자리 없음" : " cam " + view.Value.pos.ToString("F1")).Append('\n');
                    k++;
                    if (k % 5 == 0) yield return null;
                }
                Flush(report);

                // 3. 둘러보기: 걸을 수 있는 곳 곳곳에서 네 방향을 보고, 아주 조금 움직였을 때 깜빡이는 화소를 센다.
                var tour = new List<(float score, Vector3 pos, Quaternion rot)>();
                var stands = TourPoints(7f, 420);
                report.Append("\n## 둘러보기 ").Append(stands.Count).Append("곳 x 4방향\n");
                int done = 0;
                foreach (var stand in stands)
                {
                    for (int yaw = 0; yaw < 360; yaw += 90)
                    {
                        var eye = stand + Vector3.up * 1.6f;
                        var rot = Quaternion.Euler(8, yaw + 20, 0);
                        if (Physics.CheckSphere(eye, .2f, ~0, QueryTriggerInteraction.Ignore)) continue;
                        tour.Add((shooter.Score(eye, rot), eye, rot));
                    }
                    if (++done % 10 == 0) yield return null;
                }
                k = 0;
                foreach (var view in tour.OrderByDescending(view => view.score).Take(40))
                {
                    shooter.Save(Path.Combine(root, "shots", "t" + k.ToString("00") + ".jpg"), view.pos, view.rot);
                    report.Append("T").Append(k.ToString("00")).Append(' ').Append((view.score * 100).ToString("0.00")).Append("% eye ").Append(view.pos.ToString("F1"))
                        .Append(" yaw ").Append(view.rot.eulerAngles.y.ToString("0")).Append(" 근처 ").Append(Near(view.pos + view.rot * Vector3.forward * 4, 4f)).Append('\n');
                    k++;
                }
                var all = tour.Select(view => view.score).OrderBy(score => score).ToArray();
                if (all.Length > 0)
                    report.Append("둘러보기 점수 중앙값 ").Append((all[all.Length / 2] * 100).ToString("0.000")).Append("% 90% ").Append((all[all.Length * 9 / 10] * 100).ToString("0.000")).Append("%\n");
                Flush(report);
            }
            finally { shooter.Dispose(); }

            // 4. 걷는 승객이 물체를 뚫는 곳(2분 지켜봄)
            var clips = new Dictionary<string, Clip>();
            var probe = new GameObject("SurveyProbe").AddComponent<CapsuleCollider>();
            probe.isTrigger = true; probe.radius = .17f; probe.height = 1.3f; probe.direction = 1;
            probe.gameObject.layer = 2;
            float until = Time.realtimeSinceStartup + 120;
            int samples = 0, people = 0;
            while (Time.realtimeSinceStartup < until)
            {
                people += Sample(probe, clips);
                samples++;
                yield return new WaitForSeconds(.5f);
            }
            Object.Destroy(probe.gameObject);
            report.Append("\n## 승객이 물체를 뚫는 곳 (").Append(samples).Append("회 표본, 사람-표본 ").Append(people).Append(")\n");
            foreach (var clip in clips.Values.OrderByDescending(clip => clip.Count * clip.Depth).Take(60))
                report.Append("W ").Append(clip.Count).Append("회 최대 ").Append((clip.Depth * 100).ToString("0")).Append("cm ").Append(clip.What).Append(" @").Append(clip.At.ToString("F1")).Append(" (").Append(clip.Who).Append(")\n");
            Flush(report);
            var shooter2 = new Shooter(640, 360);
            try
            {
                int k = 0;
                foreach (var clip in clips.Values.Where(clip => clip.What != "사람끼리").OrderByDescending(clip => clip.Count * clip.Depth).Take(20))
                {
                    var view = shooter2.AroundView(clip.At + Vector3.up * .9f);
                    if (view != null) shooter2.Save(Path.Combine(root, "shots", "w" + k.ToString("00") + ".jpg"), view.Value.pos, view.Value.rot);
                    k++;
                }
            }
            finally { shooter2.Dispose(); }
            Flush(report);
            Debug.Log("CG_MAP_SURVEY done " + Path.Combine(root, "report.txt"));
        }

        /// <summary>2차: 1차에서 깜빡임이 보인 시점에서 빨간 화소 덩어리마다 광선을 쏘아 무엇이 깜빡이는지 이름을 찾고, 가까이 가서 다시 찍는다.</summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator ExplainSpots()
        {
            LogAssert.ignoreFailingMessages = true;
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            yield return WaitFor(() => session.ShiftSeconds > 20, 600, "근무 시계가 가지 않습니다.");
            var views = new (string name, Vector3 eye, float yaw)[]
            {
                ("A-2f-lockers-200", new Vector3(8.9f, 8.6f, -42.7f), 200), ("A-2f-lockers-290", new Vector3(8.9f, 8.6f, -42.7f), 290),
                ("A-2f-lockers-110", new Vector3(8.9f, 8.6f, -42.7f), 110), ("B-2f-corridor-floor", new Vector3(-11.4f, 8.6f, -66.9f), 20),
                ("C-stair-landing", new Vector3(-20.7f, 5.1f, 31.2f), 290), ("D-out-eurasia", new Vector3(-75.6f, 1.6f, 21.1f), 290),
                ("E-out-left-bldg", new Vector3(-14.7f, 1.6f, 148f), 200), ("F-1f-wall", new Vector3(29.9f, 1.6f, 50.7f), 110),
                ("G-1f-col", new Vector3(27.9f, 6.0f, 37.9f), 20), ("H-2f-somidam", new Vector3(97.6f, 8.6f, 14.1f), 110),
                ("I-2f-floor", new Vector3(13.7f, 8.6f, 49.2f), 110), ("J-1f-shop", new Vector3(-35f, 2.6f, 10f), 20),
                ("K-2f-wc", new Vector3(-32.7f, 8.6f, -75.8f), 200), ("L-2f-lounge", new Vector3(-20.5f, 8.6f, -13.5f), 200),
            };
            var report = new StringBuilder();
            var shooter = new Shooter(640, 360);
            try
            {
                foreach (var view in views)
                {
                    var rot = Quaternion.Euler(8, view.yaw, 0);
                    report.Append("\n## ").Append(view.name).Append(" eye ").Append(view.eye.ToString("F1")).Append(" yaw ").Append(view.yaw).Append('\n');
                    int n = 0;
                    foreach (var (uv, count) in shooter.Hotspots(view.eye, rot).Take(6))
                    {
                        var ray = shooter.Ray(view.eye, rot, uv);
                        var hits = Physics.RaycastAll(ray, 300, ~0, QueryTriggerInteraction.Ignore).OrderBy(hit => hit.distance).ToArray();
                        report.Append("  덩어리 ").Append(count).Append("px uv ").Append(uv.ToString("F2"));
                        if (hits.Length == 0) { report.Append(" 충돌체 없음\n"); continue; }
                        var point = hits[0].point;
                        report.Append(" 거리 ").Append(hits[0].distance.ToString("0.0")).Append("m @").Append(point.ToString("F2")).Append(" 충돌체 ").Append(Named(hits[0].collider.transform)).Append('\n');
                        foreach (var renderer in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
                        {
                            if (!renderer.enabled) continue;
                            var b = renderer.bounds; b.Expand(.03f);
                            if (!b.Contains(point) || b.size.magnitude > 60) continue;
                            report.Append("     · ").Append(Named(renderer.transform)).Append(" [").Append(string.Join(",", renderer.sharedMaterials.Where(m => m != null).Select(m => m.name + "/" + m.shader.name + "/q" + m.renderQueue))).Append("] 크기 ").Append(b.size.ToString("F2")).Append('\n');
                        }
                        if (n < 2)
                        {
                            var eye = point - ray.direction * 1.6f;
                            shooter.Save(Path.Combine(root, "shots", "x-" + view.name + "-" + n + ".jpg"), eye, Quaternion.LookRotation(ray.direction));
                        }
                        n++;
                    }
                    Flush2(report);
                    yield return null;
                }
                // 2층 기둥을 뚫은 진열대(starlight-sand): 멀리서라도 찍는다.
                var shelf = new Vector3(48.1f, 8.3f, -5.4f);
                foreach (float distance in new[] { 3f, 4.5f, 6f })
                    for (int yaw = 0; yaw < 360; yaw += 30)
                    {
                        var eye = shelf + Quaternion.Euler(0, yaw, 0) * Vector3.forward * distance + Vector3.up * .6f;
                        if (Physics.CheckSphere(eye, .2f, ~0, QueryTriggerInteraction.Ignore)) continue;
                        shooter.Save(Path.Combine(root, "shots", "x-shelf-" + distance + "-" + yaw + ".jpg"), eye, Quaternion.LookRotation(shelf - eye));
                    }
            }
            finally { shooter.Dispose(); }
            Flush2(report);
        }

        // ── 수정 전후 기록 ─────────────────────────────────────────────────

        /// <summary>
        /// 세 곳을 같은 카메라 경로로 4초씩 찍는다(PromoFilm, 60fps). CG_PROMO_VIDEO 가 출력 폴더, CG_FIX_LABEL 이 before/after.
        /// </summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator FilmFixSpots()
        {
            if (!PromoFilm.On) Assert.Ignore("CG_PROMO_VIDEO 가 없어 찍지 않습니다.");
            string label = Environment.GetEnvironmentVariable("CG_FIX_LABEL") ?? "take";
            LogAssert.ignoreFailingMessages = true;
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            yield return WaitFor(() => session.ShiftSeconds > 20, 600, "근무 시계가 가지 않습니다.");
            if (Environment.GetEnvironmentVariable("CG_FIX_RUNTIME") == "1")
            {
                var log = new StringBuilder();
                foreach (var (path, slot) in CullTargets)
                {
                    string[] parts = path.Split('/');
                    foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(r => r.name == parts[1]))
                    {
                        var mats = r.sharedMaterials;
                        log.Append(Named(r.transform)).Append(" parent ").Append(r.transform.parent != null ? r.transform.parent.name : "-").Append(" active ").Append(r.gameObject.activeInHierarchy)
                            .Append(" enabled ").Append(r.enabled).Append(" batched ").Append(r.isPartOfStaticBatch).Append(" slots ").Append(mats.Length);
                        if (slot < mats.Length)
                        {
                            var culled = new Material(mats[slot]) { name = mats[slot].name + "_cullback" };
                            culled.SetFloat("_Cull", 2);
                            log.Append(" slot ").Append(slot).Append(' ').Append(mats[slot].name).Append(" Cull ").Append(mats[slot].GetFloat("_Cull"));
                            mats[slot] = culled; r.sharedMaterials = mats;
                            log.Append(" → ").Append(r.sharedMaterials[slot].name).Append(" Cull ").Append(r.sharedMaterials[slot].GetFloat("_Cull"));
                        }
                        log.Append('\n');
                    }
                }
                File.WriteAllText(Path.Combine(root, "runtime-fix.txt"), log.ToString(), new UTF8Encoding(false));
                for (int i = 0; i < 120; i++) yield return null;
            }
            if (Environment.GetEnvironmentVariable("CG_FIX_STAIR") == "1")
            {
                var stair = GameObject.Find("MAIN1F_NEW_INDOOR_ST_WEST_SOUTH_LOW");
                var r = stair.GetComponent<MeshRenderer>();
                string note = "stair static " + stair.isStatic + " batched " + (r != null && r.isPartOfStaticBatch) + " y " + stair.transform.position.y.ToString("F4");
                stair.transform.position += Vector3.up * .003f;
                File.WriteAllText(Path.Combine(root, "runtime-stair.txt"), note + " → " + stair.transform.position.y.ToString("F4") + "\n", new UTF8Encoding(false));
                for (int i = 0; i < 30; i++) yield return null;
            }
            var previewLog = new StringBuilder();
            // 실제 자산에 넣은 깊이 우선 값과 역무원 카메라의 안티에일리어싱을 기록한다(실행 중 교체는 하지 않는다).
            foreach (var (parent, name, slot) in BiasTargets)
                foreach (var hit in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(x => x.name == name && x.transform.parent != null && x.transform.parent.name == parent))
                {
                    var mat = hit.sharedMaterials[slot];
                    previewLog.Append(name).Append(" slot ").Append(slot).Append(' ').Append(mat.name).Append(" shader ").Append(mat.shader.name)
                        .Append(" bias ").Append(mat.GetFloat("_DepthBiasFactor")).Append(',').Append(mat.GetFloat("_DepthBiasUnits")).Append("\n");
                }
            foreach (var responder in Object.FindObjectsByType<FirstPersonResponder>(FindObjectsSortMode.None))
                if (responder.PlayerCamera != null)
                {
                    var data = UnityEngine.Rendering.Universal.CameraExtensions.GetUniversalAdditionalCameraData(responder.PlayerCamera);
                    previewLog.Append("player camera ").Append(responder.name).Append(" aa ").Append(data.antialiasing).Append(" post ").Append(data.renderPostProcessing).Append("\n");
                }
            int msaa = int.TryParse(Environment.GetEnvironmentVariable("CG_FIX_MSAA"), out var m) ? m : 1;
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            int pipelineMsaa = pipeline != null ? pipeline.msaaSampleCount : 1;
            if (msaa > 1 && pipeline != null) { pipeline.msaaSampleCount = msaa; PromoFilm.Msaa = msaa; previewLog.Append("msaa ").Append(pipelineMsaa).Append(" -> ").Append(msaa).Append("\n"); }
            if (Environment.GetEnvironmentVariable("CG_FIX_AA") == "taa") PromoFilm.Antialiasing = UnityEngine.Rendering.Universal.AntialiasingMode.TemporalAntiAliasing;
            File.WriteAllText(Path.Combine(root, "preview-fix.txt"), previewLog.ToString(), new UTF8Encoding(false));
            for (int i = 0; i < 60; i++) yield return null;
            string only = Environment.GetEnvironmentVariable("CG_FIX_ONLY");
            try
            {
                foreach (var spot in FixSpots().Where(x => string.IsNullOrEmpty(only) || x.name == only))
                {
                    var film = PromoFilm.Cinematic(label + "-" + spot.name, 4, PromoFilm.Track(4,
                        new PromoFilm.Key(spot.from, spot.lookFrom), new PromoFilm.Key(spot.to, spot.lookTo)), 50);
                    while (film.Rolling) yield return null;
                    Object.Destroy(film.gameObject);
                    yield return null;
                }
            }
            finally { Time.captureFramerate = 0; PromoFilm.Msaa = 1; PromoFilm.Antialiasing = UnityEngine.Rendering.Universal.AntialiasingMode.SubpixelMorphologicalAntiAliasing; if (pipeline != null) pipeline.msaaSampleCount = pipelineMsaa; }
        }

        private static IEnumerable<(string name, Vector3 from, Vector3 lookFrom, Vector3 to, Vector3 lookTo)> FixSpots()
        {
            // 1. 2층 사물함 A면: 사물함 줄(0.94,0,-0.34)을 따라 옆으로 천천히 지나간다. 면은 (0.34,0,0.94) 쪽을 본다.
            var along = new Vector3(.94f, 0, -.34f); var face = new Vector3(.34f, 0, .94f);
            var centre = new Vector3(8.7f, 8.1f, -43.0f);
            yield return ("1-lockers", centre + face * 2.4f - along * 1.6f + Vector3.up * .45f, centre - along * .4f,
                                       centre + face * 2.4f + along * 1.6f + Vector3.up * .45f, centre + along * .4f);
            // 2. 2층 동쪽 통로 바닥: 바닥의 긴 띠를 따라 앞으로 천천히.
            yield return ("2-corridor-floor", new Vector3(-11.7f, 8.5f, -67.6f), new Vector3(-10.1f, 6.7f, -63.0f),
                                              new Vector3(-11.1f, 8.5f, -66.0f), new Vector3(-9.6f, 6.7f, -61.4f));
            // 3. 바깥 유라시아 건물 벽: 벽(법선 (-0.35,0,-0.94))을 따라 옆으로.
            var wall = new Vector3(-76.15f, 1.3f, 21.68f); var normal = new Vector3(-.35f, 0, -.94f); var side = new Vector3(.94f, 0, -.35f);
            yield return ("3-eurasia-wall", wall + normal * 3f - side * 1.5f + Vector3.up * .3f, wall - side * .5f,
                                            wall + normal * 3f + side * 1.5f + Vector3.up * .3f, wall + side * .5f);
            // 4. 1층 서쪽 계단참: 위 계단에서 내려다보며 천천히.
            yield return ("4-stair-landing", new Vector3(-20.9f, 5.1f, 31.0f), new Vector3(-25.0f, 1.75f, 33.6f),
                                             new Vector3(-21.3f, 4.8f, 31.5f), new Vector3(-25.1f, 1.75f, 33.3f));
        }

        /// <summary>
        /// 고칠 내용(편집기 MapFixApply 와 같은 것)을 실행 중에 걸었다 풀었다 하며 맵 곳곳(둘러보기 자리)을 찍어 비교한다.
        /// 지지직이 사라진 것 말고 큰 덩어리가 바뀐 곳(구멍)이 있으면 report-verify.txt 와 v*.jpg 로 남긴다.
        /// </summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator VerifyFix()
        {
            LogAssert.ignoreFailingMessages = true;
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            yield return WaitFor(() => session.ShiftSeconds > 20, 600, "근무 시계가 가지 않습니다.");
            var report = new StringBuilder();
            var slots = CullSlots(report);
            Flush3(report);
            // 고칠 칸마다 따로: 그 렌더러 근처(30 m) 둘러보기 자리 160곳에서 켜기 전후를 비교한다.
            var shooter = new Shooter(480, 270);
            try
            {
                for (int target = 0; target < slots.Count; target++)
                {
                    var one = new List<(Renderer renderer, int slot, Material original, Material culled)> { slots[target] };
                    var b = slots[target].renderer.bounds; b.Expand(60f);
                    var stands = TourPoints(3f, 100000).Where(p => b.Contains(p)).ToList();
                    var rng = new System.Random(3); stands = stands.OrderBy(_ => rng.Next()).Take(160).ToList();
                    var results = new List<(float changed, float blob, Vector3 eye, Quaternion rot)>();
                    int views = 0;
                    foreach (var stand in stands)
                    {
                        for (int yaw = 0; yaw < 360; yaw += 90)
                            foreach (float pitch in new[] { 10f, -35f })
                            {
                                var eye = stand + Vector3.up * 1.6f;
                                if (Physics.CheckSphere(eye, .2f, ~0, QueryTriggerInteraction.Ignore)) continue;
                                var rot = Quaternion.Euler(pitch, yaw + 10, 0);
                                Toggle(one, false);
                                var before = shooter.Raw(eye, rot);
                                Toggle(one, true);
                                var after = shooter.Raw(eye, rot);
                                Toggle(one, false);
                                views++;
                                shooter.Compare(before, after, out float changed, out float blob);
                                if (changed > 0) results.Add((changed, blob, eye, rot));
                            }
                        yield return null; yield return null;
                    }
                    report.Append("\n## 칸 ").Append(target).Append(' ').Append(slots[target].renderer.name).Append(" 자리 ").Append(stands.Count).Append(" 장면 ").Append(views).Append(" 바뀐 장면 ").Append(results.Count)
                        .Append(" (1% 넘게 바뀐 장면 ").Append(results.Count(r => r.changed > .01f)).Append(")\n");
                    int k = 0;
                    foreach (var r in results.OrderByDescending(r => r.blob).Take(10))
                    {
                        report.Append("V").Append(target).Append('-').Append(k.ToString("00")).Append(" 바뀐 화소 ").Append((r.changed * 100).ToString("0.00")).Append("% 가장 큰 덩어리 ").Append((r.blob * 100).ToString("0.00"))
                            .Append("% eye ").Append(r.eye.ToString("F1")).Append(" rot ").Append(r.rot.eulerAngles.ToString("F0")).Append('\n');
                        Toggle(one, false);
                        var before = shooter.Raw(r.eye, r.rot);
                        Toggle(one, true);
                        shooter.SavePair(Path.Combine(root, "shots", "v" + target + "-" + k.ToString("00") + ".jpg"), before, r.eye, r.rot);
                        Toggle(one, false);
                        k++;
                        yield return null;
                    }
                    Flush3(report);
                }
            }
            finally { Toggle(slots, false); shooter.Dispose(); }
            Flush3(report);
        }

        /// <summary>사물함 깜빡임이 어느 부품(또는 그림자) 때문인지: 부품 묶음을 하나씩 끄고 같은 시점들의 깜빡임 점수를 비교한다.</summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator LockerDiag()
        {
            LogAssert.ignoreFailingMessages = true;
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            yield return WaitFor(() => session.ShiftSeconds > 20, 600, "근무 시계가 가지 않습니다.");
            var roots = new[] { GameObject.Find("R26_BLUE_LOCKERS_901_926_SOURCE_MODEL"), GameObject.Find("R26_BLUE_LOCKERS_VISIBLE_BANKS_SUPPLEMENT_002") };
            var all = roots.SelectMany(r => r.GetComponentsInChildren<MeshRenderer>(false)).ToArray();
            var views = new List<(Vector3 eye, Quaternion rot)>();
            foreach (float yaw in new[] { 110f, 200f, 290f }) views.Add((new Vector3(8.9f, 8.6f, -42.7f), Quaternion.Euler(8, yaw, 0)));
            var spot = FixSpots().First();
            for (int i = 0; i <= 4; i++)
            {
                float t = i / 4f;
                var eye = Vector3.Lerp(spot.from, spot.to, t);
                views.Add((eye, Quaternion.LookRotation(Vector3.Lerp(spot.lookFrom, spot.lookTo, t) - eye)));
            }
            var groups = new (string name, Func<MeshRenderer, bool> pick)[]
            {
                ("없음(기준)", r => false),
                ("HollowShell", r => r.name.Contains("HollowShell")),
                ("Door", r => r.name.Contains("PowdercoatDoor")),
                ("InspectionGlazing", r => r.name.Contains("Inspection")),
                ("Hood", r => r.name.Contains("Hood")),
                ("BaseRail", r => r.name.Contains("BaseRail")),
                ("EndCap 전부", r => r.transform.parent != null && r.transform.parent.name.EndsWith("EndCaps")),
                ("BackSheet", r => r.name.Contains("BackSheet")),
                ("PaymentTerminal", r => r.transform.parent != null && r.transform.parent.name.EndsWith("PaymentTerminal")),
                ("PhysicalSourceArtwork", r => r.transform.parent != null && r.transform.parent.name.EndsWith("PhysicalSourceArtwork")),
                ("SOURCE_MODEL 전체", r => r.transform.IsChildOf(roots[0].transform)),
                ("A_HALL_FACE 전체", r => r.transform.parent != null && r.transform.parent.name.StartsWith("A_HALL_FACE__")),
            };
            var report = new StringBuilder();
            var shooter = new Shooter(640, 360);
            try
            {
                foreach (var (name, pick) in groups)
                {
                    var off = all.Where(pick).ToArray();
                    foreach (var r in off) r.enabled = false;
                    var scores = new List<float>();
                    foreach (var v in views) { scores.Add(shooter.Score(v.eye, v.rot)); yield return null; }
                    foreach (var r in off) r.enabled = true;
                    report.Append(name.PadRight(24)).Append(" 끈 렌더러 ").Append(off.Length.ToString().PadLeft(4)).Append("  합 ").Append((scores.Sum() * 100).ToString("0.000"))
                        .Append("%  ").Append(string.Join(" ", scores.Select(s => (s * 100).ToString("0.000")))).Append('\n');
                    File.WriteAllText(Path.Combine(root, "locker-diag.txt"), report.ToString(), new UTF8Encoding(false));
                }
                // 그림자 끄기
                var modes = all.Select(r => (r, r.shadowCastingMode, r.receiveShadows)).ToArray();
                foreach (var r in all) { r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false; }
                var shadowScores = new List<float>();
                foreach (var v in views) { shadowScores.Add(shooter.Score(v.eye, v.rot)); yield return null; }
                foreach (var (r, cast, receive) in modes) { r.shadowCastingMode = cast; r.receiveShadows = receive; }
                report.Append("그림자 끔".PadRight(24)).Append("               합 ").Append((shadowScores.Sum() * 100).ToString("0.000")).Append("%  ").Append(string.Join(" ", shadowScores.Select(s => (s * 100).ToString("0.000")))).Append('\n');
                for (int i = 0; i < views.Count; i++)
                    shooter.Save(Path.Combine(root, "shots", "L" + i + ".jpg"), views[i].eye, views[i].rot);
            }
            finally { shooter.Dispose(); }
            File.WriteAllText(Path.Combine(root, "locker-diag.txt"), report.ToString(), new UTF8Encoding(false));
        }

        /// <summary>
        /// 깊이 싸움(z-fighting)과 가장자리 계단(aliasing)을 가른다: 같은 자리에서 near 평면만 바꿔 찍어 바뀌는 화소만 센다.
        /// 사물함은 부품 묶음을 하나씩 끄고, 바닥·벽은 고칠 재질을 끼우고 다시 센다. 예전 검사에서 크게 바뀐 바깥 시점들은 전·후·차이를 저장한다.
        /// </summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator Discriminate()
        {
            LogAssert.ignoreFailingMessages = true;
            Assert.That(PracticeShift.ArmFree(), Is.True);
            yield return SceneManager.LoadSceneAsync(SceneFlow.StationScene, LoadSceneMode.Single);
            yield return WaitFor(() => EmergencySession.Current != null && EmergencySession.Current.Incidents != null, 600, "근무 세션이 생기지 않았습니다.");
            var session = EmergencySession.Current;
            session.Player.SetExternalInputMode(true);
            Assert.That(session.Player.Resume(false), Is.True);
            yield return WaitFor(() => session.ShiftSeconds > 20, 600, "근무 시계가 가지 않습니다.");
            var report = new StringBuilder();
            var slots = CullSlots(report);
            var shooter = new Shooter(640, 360);
            string Out(string n) => Path.Combine(root, "shots", n);
            try
            {
                // 고친 재질 셰이더를 미리 컴파일해 둔다.
                Toggle(slots, true);
                for (int i = 0; i < 60; i++) { shooter.Raw(new Vector3(-75.6f, 1.6f, 21.1f), Quaternion.Euler(-35, 10, 0)); shooter.Raw(new Vector3(-11.4f, 8.6f, -66.9f), Quaternion.Euler(20, 20, 0)); yield return null; }
                Toggle(slots, false);
                var views = new List<(string name, Vector3 eye, Quaternion rot)>();
                foreach (var spot in FixSpots())
                    for (int i = 0; i <= 2; i++)
                    {
                        float t = i / 2f; var eye = Vector3.Lerp(spot.from, spot.to, t);
                        views.Add((spot.name + "-" + i, eye, Quaternion.LookRotation(Vector3.Lerp(spot.lookFrom, spot.lookTo, t) - eye)));
                    }
                foreach (float yaw in new[] { 110f, 200f, 290f }) views.Add(("1-lockers-near-" + yaw, new Vector3(8.9f, 8.6f, -42.7f), Quaternion.Euler(8, yaw, 0)));
                views.Add(("2-corridor-explain", new Vector3(-11.4f, 8.6f, -66.9f), Quaternion.Euler(8, 20, 0)));
                views.Add(("3-eurasia-explain", new Vector3(-75.6f, 1.6f, 21.1f), Quaternion.Euler(8, 290, 0)));
                views.Add(("4-stair-explain", new Vector3(-20.7f, 5.1f, 31.2f), Quaternion.Euler(8, 290, 0)));
                report.Append("\n## 시점별: 움직임 깜빡임 / 깊이 싸움 (고치기 전) → 깊이 싸움 (바닥·벽 고친 뒤)\n");
                foreach (var v in views)
                {
                    float motion = shooter.Score(v.eye, v.rot);
                    float depth = shooter.DepthScore(v.eye, v.rot, Out("d-" + v.name + "-before.jpg"));
                    Toggle(slots, true);
                    float fixedDepth = shooter.DepthScore(v.eye, v.rot, Out("d-" + v.name + "-after.jpg"));
                    Toggle(slots, false);
                    report.Append(v.name.PadRight(26)).Append((motion * 100).ToString("0.000")).Append("% / ").Append((depth * 100).ToString("0.000")).Append("% → ").Append((fixedDepth * 100).ToString("0.000")).Append("%\n");
                    File.WriteAllText(Path.Combine(root, "discriminate.txt"), report.ToString(), new UTF8Encoding(false));
                    yield return null;
                }
                // 사물함 부품별 깊이 싸움
                var lockerRoots = new[] { GameObject.Find("R26_BLUE_LOCKERS_901_926_SOURCE_MODEL"), GameObject.Find("R26_BLUE_LOCKERS_VISIBLE_BANKS_SUPPLEMENT_002") };
                var all = lockerRoots.SelectMany(r => r.GetComponentsInChildren<MeshRenderer>(false)).ToArray();
                var lockerViews = views.Where(v => v.name.StartsWith("1-")).ToList();
                var groups = new (string name, Func<MeshRenderer, bool> pick)[]
                {
                    ("기준", r => false),
                    ("Door", r => r.name.Contains("PowdercoatDoor")),
                    ("HollowShell", r => r.name.Contains("HollowShell")),
                    ("InspectionGlazing", r => r.name.Contains("Inspection")),
                    ("PaymentTerminal", r => r.transform.parent != null && r.transform.parent.name.EndsWith("PaymentTerminal")),
                    ("PhysicalSourceArtwork", r => r.transform.parent != null && r.transform.parent.name.EndsWith("PhysicalSourceArtwork")),
                    ("Hood+EndCap+BaseRail+BackSheet", r => r.name.Contains("Hood") || r.name.Contains("BaseRail") || r.name.Contains("BackSheet") || (r.transform.parent != null && r.transform.parent.name.EndsWith("EndCaps"))),
                    ("나머지 문 부속(손잡이·번호 등)", r => r.transform.parent != null && (r.transform.parent.name.Contains("CompartmentPair") || r.transform.parent.name.StartsWith("Compartments_")) && !r.name.Contains("PowdercoatDoor") && !r.name.Contains("HollowShell") && !r.name.Contains("Inspection") && !r.name.Contains("BaseRail")),
                };
                report.Append("\n## 사물함 부품을 끄고 잰 깊이 싸움 (사물함 시점 ").Append(lockerViews.Count).Append("개 합)\n");
                foreach (var (name, pick) in groups)
                {
                    var off = all.Where(pick).ToArray();
                    foreach (var r in off) r.enabled = false;
                    float sum = 0; var each = new List<float>();
                    foreach (var v in lockerViews) { float d = shooter.DepthScore(v.eye, v.rot); sum += d; each.Add(d); yield return null; }
                    foreach (var r in off) r.enabled = true;
                    report.Append(name.PadRight(34)).Append(off.Length.ToString().PadLeft(4)).Append("개  합 ").Append((sum * 100).ToString("0.000")).Append("%  ").Append(string.Join(" ", each.Select(e => (e * 100).ToString("0.00")))).Append("\n");
                    File.WriteAllText(Path.Combine(root, "discriminate.txt"), report.ToString(), new UTF8Encoding(false));
                }
                // 예전 검사에서 크게 바뀐 바깥 시점: 셰이더가 준비된 뒤 다시 전·후·차이
                var old = new (Vector3 eye, Vector3 euler)[]
                {
                    (new Vector3(-75.6f, 1.6f, 21.1f), new Vector3(325, 10, 0)), (new Vector3(-75.6f, 1.6f, 21.1f), new Vector3(10, 10, 0)),
                    (new Vector3(-71.5f, 6.6f, -0.4f), new Vector3(325, 100, 0)), (new Vector3(-88.7f, 1.6f, 22.8f), new Vector3(325, 280, 0)),
                    (new Vector3(-71.5f, 6.6f, -0.4f), new Vector3(10, 190, 0)), (new Vector3(-89.6f, 1.6f, -30.9f), new Vector3(325, 100, 0)),
                };
                report.Append("\n## 예전 검사에서 크게 바뀐 시점 다시 (셰이더 준비 뒤)\n");
                for (int i = 0; i < old.Length; i++)
                {
                    var rot = Quaternion.Euler(old[i].euler);
                    Toggle(slots, false); var before = shooter.Raw(old[i].eye, rot);
                    Toggle(slots, true); var after = shooter.Raw(old[i].eye, rot);
                    shooter.Compare(before, after, out float changed, out float blob);
                    shooter.SavePair(Out("h" + i + ".jpg"), before, old[i].eye, rot);
                    Toggle(slots, false);
                    report.Append("h").Append(i).Append(" 바뀐 화소 ").Append((changed * 100).ToString("0.00")).Append("% 가장 큰 덩어리 ").Append((blob * 100).ToString("0.00")).Append("%\n");
                    yield return null;
                }
            }
            finally { Toggle(slots, false); shooter.Dispose(); }
            File.WriteAllText(Path.Combine(root, "discriminate.txt"), report.ToString(), new UTF8Encoding(false));
        }

        private void Flush3(StringBuilder report) => File.WriteAllText(Path.Combine(root, "report-verify.txt"), report.ToString(), new UTF8Encoding(false));

        /// <summary>The renderer slots whose double-sided official material gets a back-culled copy (same list as the editor fix).</summary>
        /// <summary>The face that should win each coplanar pair: the corridor's white line (up-facing slot 21) and the Eurasia wall plate (slot 4).</summary>
        internal static readonly (string parent, string name, int slot)[] BiasTargets =
        {
            ("MainShell", "OfficialStation_-부산역_5", 21),
            ("ContextNeighbours", "OfficialStation_-유라시아 건물_3", 4),
        };

        internal static readonly (string path, int slot)[] CullTargets =
        {
            ("MainShell/OfficialStation_-부산역_5", 29),
            ("ContextNeighbours/OfficialStation_-유라시아 건물_1", 51),
        };

        private static List<(Renderer renderer, int slot, Material original, Material culled)> CullSlots(StringBuilder report)
        {
            var found = new List<(Renderer, int, Material, Material)>();
            foreach (var (path, slot) in CullTargets)
            {
                string[] parts = path.Split('/');
                var renderer = Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None)
                    .FirstOrDefault(r => r.name == parts[1] && r.transform.parent != null && r.transform.parent.name == parts[0]);
                if (renderer == null || slot >= renderer.sharedMaterials.Length) { report.Append("못 찾음 ").Append(path).Append('\n'); continue; }
                var original = renderer.sharedMaterials[slot];
                var culled = new Material(original) { name = original.name + "_cullback" };
                culled.SetFloat("_Cull", 2);
                found.Add((renderer, slot, original, culled));
                report.Append("대상 ").Append(path).Append(" slot ").Append(slot).Append(' ').Append(original.name).Append(" 재질 칸 ").Append(renderer.sharedMaterials.Length)
                    .Append(" 같은 재질을 쓰는 다른 칸 ").Append(renderer.sharedMaterials.Count(m => m == original) - 1).Append('\n');
            }
            return found;
        }

        private static void Toggle(List<(Renderer renderer, int slot, Material original, Material culled)> slots, bool on)
        {
            foreach (var s in slots)
            {
                var materials = s.renderer.sharedMaterials;
                materials[s.slot] = on ? s.culled : s.original;
                s.renderer.sharedMaterials = materials;
            }
        }

        private void Flush2(StringBuilder report) => File.WriteAllText(Path.Combine(root, "explain.txt"), report.ToString(), new UTF8Encoding(false));

        private void Flush(StringBuilder report) => File.WriteAllText(Path.Combine(root, "report.txt"), report.ToString(), new UTF8Encoding(false));

        // ── 같은 평면에 겹친 면 ─────────────────────────────────────────────

        private struct Tri { public Vector3 A, B, C, N; public float D; public int Owner; }

        private sealed class Spot
        {
            public Vector3 At, Normal; public float Area, Gap; public int Count; public string What;
        }

        private static List<Spot> ZFights(StringBuilder report)
        {
            var tris = new List<Tri>(1 << 20);
            var owners = new List<string>();
            var vertexCache = new Dictionary<Mesh, Vector3[]>();
            int renderers = 0, unreadable = 0, skippedTransparent = 0;
            foreach (var renderer in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            {
                if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                if (renderer.GetComponentInParent<PersonBody>() != null) continue;
                var filter = renderer.GetComponent<MeshFilter>();
                var mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null) continue;
                if (!vertexCache.TryGetValue(mesh, out var vertices))
                {
                    try { vertices = mesh.vertices; } catch { vertices = null; }
                    if ((vertices == null || vertices.Length == 0) && mesh.vertexCount > 0)
                    {
                        try
                        {
                            using (var data = Mesh.AcquireReadOnlyMeshData(mesh))
                            {
                                var list = new Unity.Collections.NativeArray<Vector3>(data[0].vertexCount, Unity.Collections.Allocator.Temp);
                                data[0].GetVertices(list);
                                vertices = list.ToArray();
                                list.Dispose();
                            }
                        }
                        catch { vertices = null; }
                    }
                    if (vertices == null || vertices.Length == 0) { unreadable++; vertices = null; }
                    vertexCache[mesh] = vertices;
                }
                if (vertices == null) continue;
                renderers++;
                bool batched = renderer.isPartOfStaticBatch;
                var matrix = batched ? Matrix4x4.identity : renderer.localToWorldMatrix;
                int start = batched ? renderer.subMeshStartIndex : 0;
                var materials = renderer.sharedMaterials;
                int owner = owners.Count;
                owners.Add(Named(renderer.transform));
                for (int m = 0; m < materials.Length; m++)
                {
                    int sub = start + m;
                    if (sub >= mesh.subMeshCount) break;
                    var material = materials[m];
                    if (material == null) continue;
                    if (material.renderQueue >= 2500) { skippedTransparent++; continue; }
                    int[] indices;
                    try { indices = mesh.GetTriangles(sub); } catch { continue; }
                    for (int i = 0; i + 2 < indices.Length; i += 3)
                    {
                        var a = matrix.MultiplyPoint3x4(vertices[indices[i]]);
                        var b = matrix.MultiplyPoint3x4(vertices[indices[i + 1]]);
                        var c = matrix.MultiplyPoint3x4(vertices[indices[i + 2]]);
                        var cross = Vector3.Cross(b - a, c - a);
                        float twice = cross.magnitude;
                        if (twice < .001f) continue;   // 0.0005 m² 보다 작은 삼각형은 뺀다
                        var n = cross / twice;
                        tris.Add(new Tri { A = a, B = b, C = c, N = n, D = Vector3.Dot(n, a), Owner = owner });
                    }
                }
            }
            report.Append("## 같은 평면에 겹친 면\n렌더러 ").Append(renderers).Append(" 삼각형 ").Append(tris.Count)
                .Append(" 못 읽은 메시 ").Append(unreadable).Append(" 투명 재질 제외 ").Append(skippedTransparent).Append('\n');

            // 평면별로 나눈다: 법선(약 3°)과 원점 거리(1 cm).
            var planes = new Dictionary<long, List<int>>();
            for (int i = 0; i < tris.Count; i++)
            {
                long key = PlaneKey(tris[i].N, tris[i].D);
                if (!planes.TryGetValue(key, out var list)) planes[key] = list = new List<int>();
                list.Add(i);
            }
            var pairs = new Dictionary<long, Spot>();
            var seen = new HashSet<long>();
            foreach (var entry in planes)
            {
                var group = new List<int>(entry.Value);
                if (planes.TryGetValue(entry.Key + 1, out var next)) group.AddRange(next);   // 1 cm 경계에 걸친 짝
                if (group.Count < 2) continue;
                var n0 = tris[group[0]].N;
                var u = Vector3.Cross(n0, Mathf.Abs(n0.y) < .9f ? Vector3.up : Vector3.right).normalized;
                var v = Vector3.Cross(n0, u);
                const float cell = 1f;
                var grid = new Dictionary<long, List<int>>();
                var big = new List<int>();
                foreach (int t in group)
                {
                    var tri = tris[t];
                    float minU = Mathf.Min(Vector3.Dot(tri.A, u), Mathf.Min(Vector3.Dot(tri.B, u), Vector3.Dot(tri.C, u)));
                    float maxU = Mathf.Max(Vector3.Dot(tri.A, u), Mathf.Max(Vector3.Dot(tri.B, u), Vector3.Dot(tri.C, u)));
                    float minV = Mathf.Min(Vector3.Dot(tri.A, v), Mathf.Min(Vector3.Dot(tri.B, v), Vector3.Dot(tri.C, v)));
                    float maxV = Mathf.Max(Vector3.Dot(tri.A, v), Mathf.Max(Vector3.Dot(tri.B, v), Vector3.Dot(tri.C, v)));
                    int u0 = Mathf.FloorToInt(minU / cell), u1 = Mathf.FloorToInt(maxU / cell), v0 = Mathf.FloorToInt(minV / cell), v1 = Mathf.FloorToInt(maxV / cell);
                    if ((long)(u1 - u0 + 1) * (v1 - v0 + 1) > 400) { big.Add(t); continue; }
                    for (int x = u0; x <= u1; x++)
                        for (int y = v0; y <= v1; y++)
                        {
                            long key = ((long)x << 32) ^ (uint)y;
                            if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>();
                            list.Add(t);
                        }
                }
                seen.Clear();
                foreach (var list in grid.Values)
                    for (int i = 0; i < list.Count; i++)
                        for (int j = i + 1; j < list.Count; j++) Test(tris, list[i], list[j], u, v, seen, pairs, owners);
                foreach (int b in big)
                    foreach (int t in group)
                        if (t != b) Test(tris, b, t, u, v, seen, pairs, owners);
            }
            var spots = pairs.Values.Where(spot => spot.Area >= .01f).OrderByDescending(spot => spot.Area).ToList();
            report.Append("겹친 짝(0.01 m² 이상) ").Append(spots.Count).Append('\n');
            int k = 0;
            foreach (var spot in spots.Take(80))
            {
                report.Append(k < 40 ? "Z" + k.ToString("00") : "  ").Append(' ').Append(spot.Area.ToString("0.000")).Append("m² 간격 ").Append((spot.Gap * 1000).ToString("0.0"))
                    .Append("mm 법선 ").Append(spot.Normal.ToString("F2")).Append(" @").Append(spot.At.ToString("F2")).Append("  ").Append(spot.What).Append('\n');
                k++;
            }
            return spots;
        }

        private static long PlaneKey(Vector3 n, float d)
        {
            long x = Mathf.RoundToInt(n.x * 20) + 32, y = Mathf.RoundToInt(n.y * 20) + 32, z = Mathf.RoundToInt(n.z * 20) + 32;
            long dist = Mathf.FloorToInt(d * 100) + (1L << 24);
            return (((x << 6 | y) << 6 | z) << 26) | dist;
        }

        private static void Test(List<Tri> tris, int i, int j, Vector3 u, Vector3 v, HashSet<long> seen, Dictionary<long, Spot> pairs, List<string> owners)
        {
            if (i > j) { int s = i; i = j; j = s; }
            if (!seen.Add(((long)i << 32) | (uint)j)) return;
            var p = tris[i]; var q = tris[j];
            if (Vector3.Dot(p.N, q.N) < .996f) return;
            var centre = (q.A + q.B + q.C) / 3f;
            float gap = Mathf.Abs(Vector3.Dot(p.N, centre) - p.D);
            if (gap > .005f) return;
            float area = Overlap(p, q, u, v, out var mid);
            if (area < .002f) return;
            int a = Math.Min(p.Owner, q.Owner), b = Math.Max(p.Owner, q.Owner);
            long key = ((long)a << 32) | (uint)b;
            var at = mid.x * u + mid.y * v + p.N * p.D;
            if (!pairs.TryGetValue(key, out var spot))
                pairs[key] = spot = new Spot { Normal = p.N, What = a == b ? owners[a] + " (같은 메시)" : owners[a] + " ↔ " + owners[b] };
            spot.At = (spot.At * spot.Area + at * area) / (spot.Area + area);
            spot.Area += area; spot.Count++; spot.Gap = Mathf.Max(spot.Gap, gap);
        }

        private static float Overlap(Tri p, Tri q, Vector3 u, Vector3 v, out Vector2 centre)
        {
            Vector2 P(Vector3 w) => new Vector2(Vector3.Dot(w, u), Vector3.Dot(w, v));
            var poly = new List<Vector2> { P(p.A), P(p.B), P(p.C) };
            var clip = new[] { P(q.A), P(q.B), P(q.C) };
            float orient = Cross(clip[1] - clip[0], clip[2] - clip[0]);
            for (int e = 0; e < 3 && poly.Count > 0; e++)
            {
                var s = clip[e]; var t = clip[(e + 1) % 3];
                var output = new List<Vector2>();
                for (int k = 0; k < poly.Count; k++)
                {
                    var cur = poly[k]; var prev = poly[(k + poly.Count - 1) % poly.Count];
                    bool inCur = Cross(t - s, cur - s) * orient >= 0, inPrev = Cross(t - s, prev - s) * orient >= 0;
                    if (inCur)
                    {
                        if (!inPrev) output.Add(Cut(prev, cur, s, t));
                        output.Add(cur);
                    }
                    else if (inPrev) output.Add(Cut(prev, cur, s, t));
                }
                poly = output;
            }
            centre = Vector2.zero;
            if (poly.Count < 3) return 0;
            float area = 0; var sum = Vector2.zero;
            for (int k = 0; k < poly.Count; k++)
            {
                float c = Cross(poly[k], poly[(k + 1) % poly.Count]);
                area += c; sum += (poly[k] + poly[(k + 1) % poly.Count]) * c;
            }
            if (Mathf.Abs(area) < 1e-8f) return 0;
            centre = sum / (3 * area);
            return Mathf.Abs(area) * .5f;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        private static Vector2 Cut(Vector2 a, Vector2 b, Vector2 s, Vector2 t)
        {
            var r = b - a; var d = t - s;
            float den = Cross(r, d);
            if (Mathf.Abs(den) < 1e-9f) return a;
            return a + r * (Cross(s - a, d) / den);
        }

        // ── 서로 파고든 충돌체 ──────────────────────────────────────────────

        private static List<Spot> StaticOverlaps(StringBuilder report)
        {
            var colliders = Object.FindObjectsByType<Collider>(FindObjectsSortMode.None)
                .Where(c => c.enabled && !c.isTrigger && c.gameObject.activeInHierarchy && c.GetComponentInParent<PersonBody>() == null && !(c is CharacterController)).ToArray();
            var found = new List<Spot>();
            var seen = new HashSet<long>();
            var hits = new Collider[256];
            foreach (var c in colliders)
            {
                var bounds = c.bounds;
                if (bounds.size.x * bounds.size.y * bounds.size.z > 20000) continue;   // 역 껍데기 같은 큰 충돌체는 상대편으로만 본다
                int n = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents, hits, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    var o = hits[i];
                    if (o == c || o is CharacterController || o.GetComponentInParent<PersonBody>() != null) continue;
                    if (o.transform.IsChildOf(c.transform) || c.transform.IsChildOf(o.transform)) continue;
                    if (o.transform.parent != null && o.transform.parent == c.transform.parent) continue;   // 한 물건의 부품끼리
                    int a = Math.Min(c.GetInstanceID(), o.GetInstanceID()), b = Math.Max(c.GetInstanceID(), o.GetInstanceID());
                    if (!seen.Add(((long)a << 32) ^ (uint)b)) continue;
                    if (!Physics.ComputePenetration(c, c.transform.position, c.transform.rotation, o, o.transform.position, o.transform.rotation, out var dir, out float depth)) continue;
                    if (depth < .05f) continue;
                    var ob = o.bounds;
                    var min = Vector3.Max(bounds.min, ob.min); var max = Vector3.Min(bounds.max, ob.max);
                    found.Add(new Spot { At = (min + max) * .5f, Normal = dir, Gap = depth, Area = depth, What = Named(c.transform) + " ↔ " + Named(o.transform) + (Mathf.Abs(dir.y) > .8f ? " [위아래]" : "") });
                }
            }
            found = found.OrderByDescending(spot => spot.Gap).ToList();
            report.Append("\n## 서로 파고든 충돌체 (5 cm 이상): 충돌체 ").Append(colliders.Length).Append(" 짝 ").Append(found.Count).Append('\n');
            int k = 0;
            foreach (var spot in found.Take(120))
            {
                report.Append(k < 30 ? "O" + k.ToString("00") : "   ").Append(' ').Append((spot.Gap * 100).ToString("0")).Append("cm @").Append(spot.At.ToString("F1")).Append("  ").Append(spot.What).Append('\n');
                k++;
            }
            return found;
        }

        // ── 걷는 승객 ────────────────────────────────────────────────────────

        private sealed class Clip { public int Count; public float Depth; public Vector3 At; public string What, Who; }

        private static int Sample(CapsuleCollider probe, Dictionary<string, Clip> clips)
        {
            var hits = new Collider[16];
            var walkers = PersonBody.All.Where(body => body != null && body.isActiveAndEnabled && body.Visible && body.Seat == PersonBody.SeatPhase.None
                && body.Riding == null && !body.Scripted && !body.LowPose).ToList();
            foreach (var body in walkers)
            {
                var feet = body.transform.position;
                var centre = feet + Vector3.up * .95f;
                int n = Physics.OverlapCapsuleNonAlloc(feet + Vector3.up * .47f, feet + Vector3.up * 1.43f, .17f, hits, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    var hit = hits[i];
                    if (hit is CharacterController || hit.GetComponentInParent<PersonBody>() != null) continue;
                    probe.transform.position = centre;
                    if (!Physics.ComputePenetration(probe, centre, Quaternion.identity, hit, hit.transform.position, hit.transform.rotation, out _, out float depth)) continue;
                    if (depth < .06f) continue;
                    Add(clips, Named(hit.transform), feet, depth, body.name);
                }
            }
            for (int i = 0; i < walkers.Count; i++)
                for (int j = i + 1; j < walkers.Count; j++)
                {
                    var a = walkers[i].transform.position; var b = walkers[j].transform.position;
                    if (Mathf.Abs(a.y - b.y) > .5f) continue;
                    float flat = new Vector2(a.x - b.x, a.z - b.z).magnitude;
                    if (flat < .22f) Add(clips, "사람끼리", (a + b) * .5f, .34f - flat, walkers[i].name + "+" + walkers[j].name);
                }
            return walkers.Count;
        }

        private static void Add(Dictionary<string, Clip> clips, string what, Vector3 at, float depth, string who)
        {
            string key = what + "|" + Mathf.FloorToInt(at.x / 2) + "," + Mathf.FloorToInt(at.y / 2) + "," + Mathf.FloorToInt(at.z / 2);
            if (!clips.TryGetValue(key, out var clip)) clips[key] = clip = new Clip { What = what, At = at, Who = who };
            clip.Count++;
            if (depth > clip.Depth) { clip.Depth = depth; clip.At = at; clip.Who = who; }
        }

        // ── 둘러보기 자리 ───────────────────────────────────────────────────

        private static List<Vector3> TourPoints(float spacing, int cap)
        {
            var mesh = NavMesh.CalculateTriangulation();
            var taken = new Dictionary<long, Vector3>();
            for (int i = 0; i + 2 < mesh.indices.Length; i += 3)
            {
                var c = (mesh.vertices[mesh.indices[i]] + mesh.vertices[mesh.indices[i + 1]] + mesh.vertices[mesh.indices[i + 2]]) / 3f;
                long key = ((long)Mathf.FloorToInt(c.x / spacing) << 40) ^ ((long)Mathf.FloorToInt(c.y / 3f) << 20) ^ (uint)(Mathf.FloorToInt(c.z / spacing) & 0xFFFFF);
                if (!taken.ContainsKey(key)) taken[key] = c;
            }
            var points = taken.Values.ToList();
            if (points.Count > cap)
            {
                var rng = new System.Random(5);
                points = points.OrderBy(_ => rng.Next()).Take(cap).ToList();
            }
            return points;
        }

        private static string Near(Vector3 at, float radius)
        {
            return string.Join(", ", Physics.OverlapSphere(at, radius, ~0, QueryTriggerInteraction.Ignore)
                .Where(c => c.GetComponentInParent<PersonBody>() == null).Select(c => c.name).Distinct().Take(4));
        }

        private static string Named(Transform t)
        {
            var parts = new List<string>();
            for (int i = 0; t != null && i < 3; i++, t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        // ── 찍기 ────────────────────────────────────────────────────────────

        private sealed class Shooter : IDisposable
        {
            private readonly int w, h;
            private readonly Camera camera;
            private readonly RenderTexture target;
            private readonly Texture2D picture;

            public Shooter(int width, int height)
            {
                w = width; h = height;
                camera = new GameObject("SurveyCamera").AddComponent<Camera>();
                camera.enabled = false;
                camera.nearClipPlane = .05f; camera.farClipPlane = 1500; camera.fieldOfView = 60;
                camera.clearFlags = CameraClearFlags.Skybox;
                target = new RenderTexture(w, h, 32, RenderTextureFormat.ARGB32);
                camera.targetTexture = target;
                camera.aspect = w / (float)h;
                picture = new Texture2D(w, h, TextureFormat.RGB24, false);
            }

            private Color32[] Grab(Vector3 position, Quaternion rotation)
            {
                camera.transform.SetPositionAndRotation(position, rotation);
                camera.Render();
                var was = RenderTexture.active;
                RenderTexture.active = target;
                picture.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                picture.Apply(false);
                RenderTexture.active = was;
                return picture.GetPixels32();
            }

            /// <summary>Renders three times, the camera moved 0.4 mm and 0.8 mm sideways; returns the changed-pixel mask (edges thinned away).</summary>
            private bool[] Flicker(Vector3 position, Quaternion rotation, out Color32[] first)
            {
                var right = rotation * Vector3.right;
                first = Grab(position, rotation);
                var b = Grab(position + right * .0004f, rotation);
                var c = Grab(position + right * .0008f + rotation * Vector3.up * .0003f, rotation);
                var changed = new bool[w * h];
                for (int i = 0; i < changed.Length; i++) changed[i] = Diff(first[i], b[i]) > 60 || Diff(first[i], c[i]) > 60;
                var core = new bool[w * h];
                for (int y = 1; y < h - 1; y++)
                    for (int x = 1; x < w - 1; x++)
                    {
                        int i = y * w + x;
                        if (!changed[i]) continue;
                        int around = (changed[i - 1] ? 1 : 0) + (changed[i + 1] ? 1 : 0) + (changed[i - w] ? 1 : 0) + (changed[i + w] ? 1 : 0);
                        core[i] = around >= 3;
                    }
                return core;
            }

            /// <summary>Same pose, only the near plane moves (depth precision changes, the image does not): pixels that still change are depth fighting, not edge aliasing.</summary>
            public float DepthScore(Vector3 position, Quaternion rotation, string save = null)
            {
                var first = (Color32[])Grab(position, rotation).Clone();
                camera.nearClipPlane = .02f; var b = (Color32[])Grab(position, rotation).Clone();
                camera.nearClipPlane = .12f; var c = Grab(position, rotation);
                camera.nearClipPlane = .05f;
                var changed = new bool[w * h];
                for (int i = 0; i < changed.Length; i++) changed[i] = Diff(first[i], b[i]) > 60 || Diff(first[i], c[i]) > 60;
                int on = 0;
                var core = new bool[w * h];
                for (int y = 1; y < h - 1; y++)
                    for (int x = 1; x < w - 1; x++)
                    {
                        int i = y * w + x;
                        if (!changed[i]) continue;
                        core[i] = (changed[i - 1] ? 1 : 0) + (changed[i + 1] ? 1 : 0) + (changed[i - w] ? 1 : 0) + (changed[i + w] ? 1 : 0) >= 2;
                        if (core[i]) on++;
                    }
                if (save != null)
                {
                    var sheet = new Texture2D(w * 2, h, TextureFormat.RGB24, false);
                    var pixels = new Color32[w * 2 * h];
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            var q = first[y * w + x]; byte g = (byte)((q.r + q.g + q.b) / 6);
                            pixels[y * w * 2 + x] = q;
                            pixels[y * w * 2 + w + x] = changed[y * w + x] ? new Color32(255, 30, 30, 255) : new Color32(g, g, g, 255);
                        }
                    sheet.SetPixels32(pixels); sheet.Apply(false);
                    File.WriteAllBytes(save, sheet.EncodeToJPG(85));
                    Object.DestroyImmediate(sheet);
                }
                return on / (float)core.Length;
            }

            private static int Diff(Color32 a, Color32 b) => Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b);

            /// <summary>Flickering pixels grouped in 16 px blocks, biggest first: viewport centre of each block and its pixel count.</summary>
            public List<(Vector2 uv, int count)> Hotspots(Vector3 position, Quaternion rotation)
            {
                var core = Flicker(position, rotation, out _);
                var blocks = new Dictionary<int, (int count, float sx, float sy)>();
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        if (!core[y * w + x]) continue;
                        int key = (y / 16) * 1000 + x / 16;
                        blocks.TryGetValue(key, out var b);
                        blocks[key] = (b.count + 1, b.sx + x, b.sy + y);
                    }
                return blocks.Values.Where(b => b.count >= 6).OrderByDescending(b => b.count)
                    .Select(b => (new Vector2(b.sx / b.count / w, b.sy / b.count / h), b.count)).ToList();
            }

            public Ray Ray(Vector3 position, Quaternion rotation, Vector2 uv)
            {
                camera.transform.SetPositionAndRotation(position, rotation);
                return camera.ViewportPointToRay(new Vector3(uv.x, uv.y, 0));
            }

            public Color32[] Raw(Vector3 position, Quaternion rotation) => (Color32[])Grab(position, rotation).Clone();

            /// <summary>Share of pixels that differ, and the share of the biggest 4-connected changed region (a hole is one big region; removed flicker is many small ones).</summary>
            public void Compare(Color32[] a, Color32[] b, out float changed, out float blob)
            {
                var on = new bool[a.Length]; int count = 0;
                for (int i = 0; i < a.Length; i++) if (Diff(a[i], b[i]) > 60) { on[i] = true; count++; }
                changed = count / (float)a.Length; blob = 0;
                if (count == 0) return;
                var seen = new bool[a.Length]; var stack = new Stack<int>(); int best = 0;
                for (int i = 0; i < a.Length; i++)
                {
                    if (!on[i] || seen[i]) continue;
                    int size = 0; stack.Push(i); seen[i] = true;
                    while (stack.Count > 0)
                    {
                        int p = stack.Pop(); size++;
                        int x = p % w, y = p / w;
                        if (x > 0 && on[p - 1] && !seen[p - 1]) { seen[p - 1] = true; stack.Push(p - 1); }
                        if (x < w - 1 && on[p + 1] && !seen[p + 1]) { seen[p + 1] = true; stack.Push(p + 1); }
                        if (y > 0 && on[p - w] && !seen[p - w]) { seen[p - w] = true; stack.Push(p - w); }
                        if (y < h - 1 && on[p + w] && !seen[p + w]) { seen[p + w] = true; stack.Push(p + w); }
                    }
                    best = Math.Max(best, size);
                }
                blob = best / (float)a.Length;
            }

            /// <summary>Saves before (left) and the current render (right) side by side.</summary>
            public void SavePair(string file, Color32[] before, Vector3 position, Quaternion rotation)
            {
                var after = Grab(position, rotation);
                var sheet = new Texture2D(w * 3, h, TextureFormat.RGB24, false);
                var pixels = new Color32[w * 3 * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x, o = y * w * 3;
                        pixels[o + x] = before[i];
                        pixels[o + w + x] = after[i];
                        byte g = (byte)((after[i].r + after[i].g + after[i].b) / 6);
                        pixels[o + 2 * w + x] = Diff(before[i], after[i]) > 60 ? new Color32(255, 40, 40, 255) : new Color32(g, g, g, 255);
                    }
                sheet.SetPixels32(pixels);
                sheet.Apply(false);
                File.WriteAllBytes(file, sheet.EncodeToJPG(85));
                Object.DestroyImmediate(sheet);
            }

            public float Score(Vector3 position, Quaternion rotation)
            {
                var core = Flicker(position, rotation, out _);
                return core.Count(on => on) / (float)core.Length;
            }

            /// <summary>Saves the view (left) and the same view with flickering pixels in red (right); returns the flicker share.</summary>
            public float Save(string file, Vector3 position, Quaternion rotation)
            {
                var core = Flicker(position, rotation, out var first);
                var sheet = new Texture2D(w * 2, h, TextureFormat.RGB24, false);
                var pixels = new Color32[w * 2 * h];
                int on = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        var p = first[y * w + x];
                        pixels[y * w * 2 + x] = p;
                        byte grey = (byte)((p.r + p.g + p.b) / 6);
                        if (core[y * w + x]) on++;
                        pixels[y * w * 2 + w + x] = core[y * w + x] ? new Color32(255, 30, 30, 255) : new Color32(grey, grey, grey, 255);
                    }
                sheet.SetPixels32(pixels);
                sheet.Apply(false);
                File.WriteAllBytes(file, sheet.EncodeToJPG(85));
                Object.DestroyImmediate(sheet);
                return on / (float)core.Length;
            }

            private static bool Clear(Vector3 eye, Vector3 at)
            {
                if (Physics.CheckSphere(eye, .2f, ~0, QueryTriggerInteraction.Ignore)) return false;
                var to = at - eye;
                if (!Physics.Raycast(eye, to.normalized, out var hit, to.magnitude + .5f, ~0, QueryTriggerInteraction.Ignore)) return true;
                return (hit.point - at).magnitude < .35f || hit.distance > to.magnitude - .35f;
            }

            /// <summary>A camera that sees <paramref name="at"/> from the side <paramref name="normal"/> faces.</summary>
            public (Vector3 pos, Quaternion rot)? FaceView(Vector3 at, Vector3 normal)
            {
                var side = Vector3.Cross(normal, Mathf.Abs(normal.y) < .9f ? Vector3.up : Vector3.forward).normalized;
                var lift = Vector3.Cross(side, normal).normalized;
                foreach (float distance in new[] { 2.5f, 1.4f, 4f, 7f })
                    foreach (var tilt in new[] { Vector3.zero, side * .6f, -side * .6f, lift * .6f, -lift * .6f, side * 1.2f, -side * 1.2f })
                    {
                        var eye = at + (normal + tilt).normalized * distance;
                        if (Clear(eye, at)) return (eye, Quaternion.LookRotation(at - eye, Mathf.Abs((at - eye).normalized.y) > .95f ? Vector3.forward : Vector3.up));
                    }
                return null;
            }

            /// <summary>A camera 3 m around <paramref name="at"/>, a little above it, that sees it.</summary>
            public (Vector3 pos, Quaternion rot)? AroundView(Vector3 at)
            {
                foreach (float distance in new[] { 3f, 2f, 4.5f })
                    for (int yaw = 0; yaw < 360; yaw += 45)
                    {
                        var eye = at + Quaternion.Euler(0, yaw, 0) * Vector3.forward * distance + Vector3.up * 1.1f;
                        if (Clear(eye, at)) return (eye, Quaternion.LookRotation(at - eye));
                    }
                return null;
            }

            public void Dispose()
            {
                camera.targetTexture = null;
                target.Release();
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(picture);
                Object.DestroyImmediate(camera.gameObject);
            }
        }
    }
}
#endif

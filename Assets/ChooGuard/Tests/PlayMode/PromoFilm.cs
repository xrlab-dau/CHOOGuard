#if UNITY_INCLUDE_TESTS
using System;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace ChooGuard.Tests.PlayMode
{
    /// <summary>
    /// Films promo shots in the real station at a fixed 60 frames per second when CG_PROMO_VIDEO names a folder. While a shot
    /// rolls, <see cref="Time.captureFramerate"/> holds game time to exactly 1/60 s per rendered frame, so crowds, animation and
    /// the shift clock move as in real time however slowly the machine renders; ffmpeg joins the JPGs at 60 fps afterwards.
    /// A cinematic shot uses its own camera (URP post-processing and SMAA on, no HUD: screen overlay canvases never reach it);
    /// a gameplay shot films the player's camera with the HUD drawn into it. Each take gets a directory under the shot name.
    /// The Unity log records its path. Off by default; needs a graphics device.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    internal sealed class PromoFilm : MonoBehaviour
    {
        public const string Variable = "CG_PROMO_VIDEO";
        public const int Fps = 60;
        private const int Width = 1920, Height = 1080;
        /// <summary>MSAA samples for the capture target (1 = off). Set before a take to preview pipeline MSAA.</summary>
        internal static int Msaa = 1;
        /// <summary>Post anti-aliasing for cinematic takes (SMAA by default).</summary>
        internal static AntialiasingMode Antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;

        /// <summary>Where the camera stands and looks, <paramref name="t"/> seconds into the shot.</summary>
        public delegate void Pose(float t, out Vector3 position, out Quaternion rotation);

        public static string Root => Environment.GetEnvironmentVariable(Variable);
        public static bool On => !string.IsNullOrEmpty(Root) && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null;

        private Camera view;
        private bool ownsCamera;
        private RenderTexture target;
        private Texture2D shot;
        private string folder;
        private Pose pose;
        private int frame, frames;
        private float fieldOfView = 50f;
        private readonly StringBuilder notes = new StringBuilder();

        /// <summary>True while frames are still to be filmed; a coroutine waits on <c>while (film.Rolling) yield return null;</c>.</summary>
        public bool Rolling => folder != null && frame < frames;
        /// <summary>Seconds of the shot filmed so far (game time, 1/60 s per frame).</summary>
        public float Seconds => frame / (float)Fps;

        /// <summary>A cinematic shot: its own camera moved by <paramref name="pose"/> for <paramref name="seconds"/>.</summary>
        public static PromoFilm Cinematic(string name, float seconds, Pose pose, float fieldOfView = 50f)
        {
            var film = new GameObject("PromoFilm " + name).AddComponent<PromoFilm>();
            var camera = new GameObject("PromoCamera").AddComponent<Camera>();
            camera.transform.SetParent(film.transform, false);
            camera.nearClipPlane = .05f;
            camera.farClipPlane = 1500f;
            camera.fieldOfView = fieldOfView;
            var data = camera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = true;
            data.antialiasing = Antialiasing;
            data.antialiasingQuality = AntialiasingQuality.High;
            camera.enabled = false;   // 화면에는 안 그리고, 찍을 때만 직접 Render 한다.
            film.ownsCamera = true;
            film.fieldOfView = fieldOfView;
            film.pose = pose;
            film.Open(name, seconds, camera);
            string blocked = Check(pose, seconds);
            if (blocked != null)
            {
                film.Note("경로가 막힘:\n" + blocked);
                Debug.LogWarning("CG_PROMO " + name + " 카메라 경로가 막힘:\n" + blocked);
            }
            return film;
        }

        /// <summary>A gameplay shot: the player's own camera with the HUD drawn into it. The player stays where the test puts them.</summary>
        public static PromoFilm Gameplay(string name, float seconds, Camera playerCamera)
        {
            var film = new GameObject("PromoFilm " + name).AddComponent<PromoFilm>();
            film.Open(name, seconds, playerCamera);
            return film;
        }

        /// <summary>Writes a line into the shot's notes.txt next to the frame it happened on.</summary>
        public void Note(string text) => notes.Append('f').Append(frame.ToString("00000")).Append(' ').Append(text).Append('\n');

        private void Open(string name, float seconds, Camera camera)
        {
            folder = PracticeVideoRecorder.CreateTakeDirectory(Path.Combine(Root, name));
            Debug.Log("CG_PROMO_VIDEO " + folder);
            view = camera;
            frames = Mathf.CeilToInt(seconds * Fps);
            target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = Msaa };
            target.Create();
            shot = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            view.targetTexture = target;
            view.aspect = (float)Width / Height;
            if (!ownsCamera) DrawHudInto(view);
            Time.captureFramerate = Fps;
            Note("촬영 시작 · " + frames + "프레임 · " + (ownsCamera ? "시네마틱" : "플레이어 시점+HUD"));
        }

        private static void DrawHudInto(Camera camera)
        {
            // 화면 오버레이 캔버스는 카메라 렌더에 안 들어가므로 찍는 동안 그 카메라 앞에 둔다(테스트가 끝나면 씬째 버려진다).
            foreach (var canvas in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            {
                if (!canvas.isRootCanvas || canvas.renderMode != RenderMode.ScreenSpaceOverlay) continue;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = .2f - Mathf.Clamp(canvas.sortingOrder, 0, 100) * .0005f;
            }
        }

        private void LateUpdate()
        {
            if (!Rolling || view == null) return;
            if (pose != null)
            {
                pose(Seconds, out var position, out var rotation);
                view.transform.SetPositionAndRotation(position, rotation);
                view.fieldOfView = fieldOfView;
            }
            if (view.targetTexture != target) view.targetTexture = target;
            view.Render();
            var wasActive = RenderTexture.active;
            RenderTexture.active = target;
            shot.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            shot.Apply(false);
            RenderTexture.active = wasActive;
            File.WriteAllBytes(Path.Combine(folder, "f" + frame.ToString("00000") + ".jpg"), shot.EncodeToJPG(92));
            frame++;
            if (!Rolling) Close();
        }

        private void Close()
        {
            if (folder == null) return;
            Time.captureFramerate = 0;
            Note("촬영 끝 · " + frame + "프레임");
            File.WriteAllText(Path.Combine(folder, "notes.txt"), notes.ToString(), new UTF8Encoding(false));
            if (view != null && view.targetTexture == target) view.targetTexture = null;
            if (view != null && !ownsCamera) view.ResetAspect();
            if (target != null) { target.Release(); DestroyImmediate(target); }
            if (shot != null) DestroyImmediate(shot);
            folder = null;
        }

        private void OnDestroy() => Close();

        // ── 사전 점검 ─────────────────────────────────────────────────────────

        /// <summary>
        /// A floor plan for choosing camera paths: an orthographic picture looking straight down from <paramref name="eye"/>
        /// that only sees <paramref name="depth"/> metres below it (so the roof above and the floor below drop out). The picture
        /// is <paramref name="metres"/> wide and tall around the eye, +x right and +z up, <paramref name="pixelsPerMetre"/> px a metre.
        /// </summary>
        public static void Plan(string name, Vector3 eye, float metres, float depth, int pixelsPerMetre = 12, bool fromBelow = false)
        {
            int size = Mathf.RoundToInt(metres * pixelsPerMetre);
            var camera = new GameObject("PromoPlan").AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = metres * .5f;
            camera.nearClipPlane = .01f;
            camera.farClipPlane = depth;
            // 아래에서 올려다보면 천장·처마처럼 아래를 향한 면이 보인다. 이 그림은 좌우가 뒤집혀 있다(+x 왼쪽): 투영을 뒤집으면
            // 면 뒤집기(culling)도 뒤집혀 천장이 빠지므로, 그림은 나중에 좌우로 뒤집어 본다.
            camera.transform.SetPositionAndRotation(eye, fromBelow ? Quaternion.LookRotation(Vector3.up, Vector3.forward) : Quaternion.Euler(90, 0, 0));
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.enabled = false;
            var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32);
            camera.targetTexture = target;
            camera.aspect = 1;
            camera.Render();
            var picture = new Texture2D(size, size, TextureFormat.RGB24, false);
            var wasActive = RenderTexture.active;
            RenderTexture.active = target;
            picture.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            picture.Apply(false);
            RenderTexture.active = wasActive;
            Directory.CreateDirectory(Path.Combine(Root, "plans"));
            File.WriteAllBytes(Path.Combine(Root, "plans", name + ".png"), picture.EncodeToPNG());
            File.WriteAllText(Path.Combine(Root, "plans", name + ".txt"),
                "eye " + eye.ToString("F1") + " metres " + metres + " depth " + depth + " px/m " + pixelsPerMetre +
                " left x " + (eye.x - metres * .5f).ToString("F1") + " top z " + (eye.z + metres * .5f).ToString("F1") + "\n", new UTF8Encoding(false));
            camera.targetTexture = null;
            target.Release();
            DestroyImmediate(target);
            DestroyImmediate(picture);
            DestroyImmediate(camera.gameObject);
        }

        /// <summary>
        /// What the colliders say about one height: a picture <paramref name="metres"/> wide around <paramref name="centre"/>
        /// (+x right, +z up, 4 px a metre) where each 0.25 m cell is white when a 0.3 m ball at <paramref name="centre"/>.y would
        /// touch something solid (people excluded), black when the camera could stand there.
        /// </summary>
        public static void Occupancy(string name, Vector3 centre, float metres, int pixelsPerMetre = 4)
        {
            int size = Mathf.RoundToInt(metres * pixelsPerMetre);
            var picture = new Texture2D(size, size, TextureFormat.RGB24, false);
            var pixels = new Color32[size * size];
            float step = 1f / pixelsPerMetre, left = centre.x - metres * .5f, bottom = centre.z - metres * .5f;
            var hits = new Collider[8];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    var at = new Vector3(left + (x + .5f) * step, centre.y, bottom + (y + .5f) * step);
                    int n = Physics.OverlapSphereNonAlloc(at, .3f, hits, ~0, QueryTriggerInteraction.Ignore);
                    bool solid = false;
                    for (int i = 0; i < n && !solid; i++) solid = hits[i].GetComponentInParent<ChooGuard.App.Fps.Emergency.PersonBody>() == null;
                    pixels[y * size + x] = solid ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 255);
                }
            picture.SetPixels32(pixels);
            picture.Apply(false);
            Directory.CreateDirectory(Path.Combine(Root, "plans"));
            File.WriteAllBytes(Path.Combine(Root, "plans", name + ".png"), picture.EncodeToPNG());
            File.WriteAllText(Path.Combine(Root, "plans", name + ".txt"),
                "occupancy y " + centre.y.ToString("F1") + " metres " + metres + " px/m " + pixelsPerMetre +
                " left x " + left.ToString("F1") + " top z " + (bottom + metres).ToString("F1") + "\n", new UTF8Encoding(false));
            DestroyImmediate(picture);
        }

        /// <summary>
        /// Walks <paramref name="pose"/> before filming and lists where the camera would stand inside or pass through something
        /// solid (people excluded: they move). Written to the shot's notes and the log, so a bad path is seen before the frames.
        /// </summary>
        private static string Check(Pose pose, float seconds)
        {
            var found = new StringBuilder();
            Vector3? last = null;
            for (float t = 0; t <= seconds + 1e-3f; t += .1f)
            {
                pose(t, out var position, out _);
                string what = Solid(Physics.OverlapSphere(position, .35f, ~0, QueryTriggerInteraction.Ignore));
                if (what == null && last is Vector3 from && (position - from).sqrMagnitude > 1e-4f)
                    what = Solid(Array.ConvertAll(Physics.RaycastAll(from, position - from, (position - from).magnitude, ~0, QueryTriggerInteraction.Ignore), hit => hit.collider));
                if (what != null) found.Append(t.ToString("0.0")).Append("s ").Append(what).Append(" @").Append(position.ToString("F1")).Append('\n');
                last = position;
            }
            return found.Length == 0 ? null : found.ToString();
        }

        private static string Solid(Collider[] colliders)
        {
            foreach (var collider in colliders)
                if (collider != null && collider.GetComponentInParent<ChooGuard.App.Fps.Emergency.PersonBody>() == null) return collider.name;
            return null;
        }

        /// <summary>
        /// The start angle (degrees) for an <see cref="Orbit"/> around <paramref name="centre"/> whose camera keeps the clearest
        /// view: every 15° start is tried and the sightlines along its sweep counted where something (seated passengers, benches,
        /// pillars) stands between camera and subject. Colliders under <paramref name="subject"/> do not count.
        /// </summary>
        public static float ClearOrbit(Vector3 centre, float radius, float height, float sweepDegrees, float lookHeight, Transform subject, float preferred)
        {
            float best = preferred; int fewest = int.MaxValue;
            for (int k = 0; k < 24; k++)
            {
                float start = preferred + k * 15;
                int blocked = 0;
                for (int s = 0; s <= 8; s++)
                {
                    float angle = (start + sweepDegrees * s / 8f) * Mathf.Deg2Rad;
                    var eye = centre + new Vector3(Mathf.Sin(angle) * radius, height, Mathf.Cos(angle) * radius);
                    var look = centre + Vector3.up * lookHeight;
                    if (Physics.CheckSphere(eye, .35f, ~0, QueryTriggerInteraction.Ignore)) { blocked += 3; continue; }
                    foreach (var hit in Physics.RaycastAll(eye, look - eye, Vector3.Distance(eye, look) - .5f, ~0, QueryTriggerInteraction.Ignore))
                        if (subject == null || !hit.collider.transform.IsChildOf(subject)) { blocked++; break; }
                }
                if (blocked < fewest) { fewest = blocked; best = start; }
            }
            return best;
        }

        // ── 카메라 길 ────────────────────────────────────────────────────────

        /// <summary>One stop on a camera path: where the camera stands and the point it looks at.</summary>
        public readonly struct Key
        {
            public readonly Vector3 At, LookAt;
            public Key(Vector3 at, Vector3 lookAt) { At = at; LookAt = lookAt; }
        }

        /// <summary>
        /// A smooth path through <paramref name="keys"/> over <paramref name="seconds"/>: Catmull-Rom through the stops, eased in
        /// and out so the move starts and ends at rest, both the position and the look point.
        /// </summary>
        public static Pose Track(float seconds, params Key[] keys) => (float t, out Vector3 position, out Quaternion rotation) =>
        {
            float u = Mathf.Clamp01(t / seconds);
            u = u * u * (3 - 2 * u);
            position = Spline(keys, u, true);
            var look = Spline(keys, u, false);
            rotation = Quaternion.LookRotation((look - position).normalized, Vector3.up);
        };

        /// <summary>A slow circle around <paramref name="centre"/>: from <paramref name="fromDegrees"/> by <paramref name="sweepDegrees"/>.</summary>
        public static Pose Orbit(float seconds, Func<Vector3> centre, float radius, float height, float fromDegrees, float sweepDegrees, float lookHeight = .7f) =>
            (float t, out Vector3 position, out Quaternion rotation) =>
            {
                float u = Mathf.Clamp01(t / seconds);
                float angle = (fromDegrees + sweepDegrees * u) * Mathf.Deg2Rad;
                var c = centre();
                position = c + new Vector3(Mathf.Sin(angle) * radius, height, Mathf.Cos(angle) * radius);
                rotation = Quaternion.LookRotation((c + Vector3.up * lookHeight - position).normalized, Vector3.up);
            };

        /// <summary><paramref name="pose"/> with a decaying shake after <paramref name="from"/> seconds (an earthquake felt by the camera).</summary>
        public static Pose Shake(Pose pose, Func<float> from, float amplitude = .06f, float decay = .25f) =>
            (float t, out Vector3 position, out Quaternion rotation) =>
            {
                pose(t, out position, out rotation);
                float start = from();
                if (t < start) return;
                float s = t - start, a = amplitude * Mathf.Exp(-decay * s) * Mathf.Clamp01(s * 4);
                position += new Vector3(Mathf.PerlinNoise(t * 9, 0) - .5f, Mathf.PerlinNoise(0, t * 11) - .5f, Mathf.PerlinNoise(t * 7, 5) - .5f) * 2 * a;
                rotation *= Quaternion.Euler((Mathf.PerlinNoise(t * 8, 9) - .5f) * 40 * a, (Mathf.PerlinNoise(3, t * 8) - .5f) * 40 * a, 0);
            };

        private static Vector3 Spline(Key[] keys, float u, bool at)
        {
            if (keys.Length == 1) return at ? keys[0].At : keys[0].LookAt;
            float f = u * (keys.Length - 1);
            int i = Mathf.Min((int)f, keys.Length - 2);
            float s = f - i;
            Vector3 P(int k) { k = Mathf.Clamp(k, 0, keys.Length - 1); return at ? keys[k].At : keys[k].LookAt; }
            var p0 = P(i - 1); var p1 = P(i); var p2 = P(i + 1); var p3 = P(i + 2);
            return .5f * (2 * p1 + (-p0 + p2) * s + (2 * p0 - 5 * p1 + 4 * p2 - p3) * s * s + (-p0 + 3 * p1 - 3 * p2 + p3) * s * s * s);
        }
    }
}
#endif

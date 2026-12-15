using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using ChooGuard.App.Fps.TrainDeparture;

namespace ChooGuard.App.Fps.Emergency
{
    /// <summary>Equipment guidance must end on a walkable side from which the real body can be seen and reached.</summary>
    public static class EquipmentAccess
    {
        static readonly RaycastHit[] hits = new RaycastHit[32];
        sealed class View { public VisualSceneIndex Index; public Vector3 Centre; }
        static readonly Dictionary<Component, View> views = new Dictionary<Component, View>();
        static readonly Dictionary<Mesh, VisualMeshData> geometry = new Dictionary<Mesh, VisualMeshData>();
        static Camera probeCamera;
        static int sceneHandle;
        static EquipmentAccess()
        {
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded += scene =>
            {
                if (scene.handle != sceneHandle) return;
                views.Clear(); geometry.Clear(); probeCamera = null; sceneHandle = 0;
            };
        }

        public static void Prepare(Component item)
        {
            if (item == null) return;
            int scene = item.gameObject.scene.handle;
            if (scene != sceneHandle)
            {
                views.Clear(); geometry.Clear(); sceneHandle = scene;
                if (probeCamera != null) Object.Destroy(probeCamera.gameObject);
                probeCamera = null;
            }
            var sources = new List<Renderer>();
            var area = new Bounds(item.transform.position + Vector3.up, new Vector3(7, 5, 7));
            foreach (var renderer in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            {
                if (renderer.gameObject.scene.handle != scene || !renderer.enabled || !area.Intersects(renderer.bounds) ||
                    renderer.transform.IsChildOf(item.transform) || renderer.GetComponentInParent<Extinguisher>() != null) continue;
                var filter = renderer.GetComponent<MeshFilter>();
                var collider = renderer.GetComponent<Collider>();
                if (collider != null && collider.enabled && !collider.isTrigger)
                {
                    if (collider is MeshCollider mesh && filter != null && mesh.sharedMesh == filter.sharedMesh) continue;
                    if (collider is BoxCollider box && filter != null && filter.sharedMesh != null)
                    {
                        var local = filter.sharedMesh.bounds;
                        var volume = new Bounds(box.center, box.size);
                        if (volume.Contains(local.min) && volume.Contains(local.max)) continue;
                    }
                }
                sources.Add(renderer);
            }
            var index = new VisualSceneIndex();
            index.Build(sources.ToArray(), null, new HashSet<Transform>(), System.Array.Empty<VisualAlphaCache>(), sharedGeometry: geometry);
            views[item] = new View { Index = index, Centre = item.transform.position };
            Debug.Log("CG_EQUIPMENT_VISUAL serial=" + item.name + " renderOnly=" + index.RendererCount + " unsupported=" + index.UnsupportedCount + " staticBatchMissing=" + index.StaticBatchMissing + " geometryKB=" + (index.GeometryBytes / 1024) + " ms=" + index.InitializationMs.ToString("F1"));
        }

        static bool VisuallyClear(Component item, FirstPersonResponder player, Vector3 eye, Vector3 direction)
        {
            if (!views.TryGetValue(item, out var view) || (view.Centre - item.transform.position).sqrMagnitude > 1) { Prepare(item); view = views[item]; }
            if (view.Index.RendererCount == 0) return true;
            if (probeCamera == null)
            {
                var owner = new GameObject("Equipment visibility query") { hideFlags = HideFlags.HideAndDontSave };
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(owner, item.gameObject.scene);
                probeCamera = owner.AddComponent<Camera>(); probeCamera.enabled = false;
            }
            probeCamera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(direction));
            probeCamera.nearClipPlane = .01f; probeCamera.farClipPlane = Mathf.Max(.02f, direction.magnitude - .03f);
            probeCamera.fieldOfView = player.PlayerCamera != null ? player.PlayerCamera.fieldOfView : 70;
            probeCamera.cullingMask = player.PlayerCamera != null ? player.PlayerCamera.cullingMask : player.InteractionMask;
            bool blocked = view.Index.Resolve(probeCamera, out _, opaqueOnly: true);
            return !blocked && !view.Index.LastQueryUncertain;
        }

        public static bool VisibleBounds(Renderer[] renderers, out Bounds bounds)
        {
            bounds = default; bool found = false;
            foreach (var renderer in renderers)
            {
                if (renderer == null || !renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy ||
                    renderer.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly || renderer.bounds.size.sqrMagnitude < .0001f) continue;
                if (!found) { bounds = renderer.bounds; found = true; } else bounds.Encapsulate(renderer.bounds);
            }
            return found;
        }

        public static bool TryVisibleBounds(Component item, out Bounds bounds)
        {
            bounds = default;
            if (item == null || !item.gameObject.activeInHierarchy) return false;
            return item is Extinguisher tool ? tool.TryVisibleBounds(out bounds) : VisibleBounds(item.GetComponentsInChildren<Renderer>(true), out bounds);
        }

        public static bool CanSeeAndReach(Component item, FirstPersonResponder player, Vector3 feet)
        {
            if (player == null || !TryVisibleBounds(item, out var bounds)) return false;
            var eye = feet + Vector3.up * player.EyeHeight;
            var direction = bounds.center - eye;
            float reach = Mathf.Clamp(player.InteractionDistance, .25f, 3);
            if ((bounds.ClosestPoint(eye) - eye).sqrMagnitude > reach * reach) return false;
            if (!NearestSolidRay.TryCast(eye, direction.normalized, Mathf.Min(reach, direction.magnitude + .03f), player.InteractionMask,
                hits, player.transform, null, null, out var first, out _) || !first.collider.transform.IsChildOf(item.transform)) return false;
            // Imported thin walls can expose the back of a MeshCollider while their material still draws both sides.
            // Query both directions, as SourceLeafClearance does, without changing global Physics backface settings.
            bool reverseBlocked = NearestSolidRay.TryCast(bounds.center, -direction.normalized, Mathf.Max(0, direction.magnitude - .03f), player.InteractionMask,
                hits, player.transform, item.transform, null, out _, out bool saturated);
            return !reverseBlocked && !saturated && VisuallyClear(item, player, eye, direction);
        }

        public static void Approaches(Component item, FirstPersonResponder player, List<Vector3> into)
        {
            into.Clear();
            if (!TryVisibleBounds(item, out _)) return;
            for (int ring = 0; ring < 2; ring++)
                for (int i = 0; i < 16; i++)
                {
                    var probe = item.transform.position + Quaternion.Euler(0, i * 22.5f, 0) * Vector3.forward * (ring == 0 ? 1f : 1.5f);
                    if (!NavMesh.SamplePosition(probe, out var floor, 2.5f, NavMesh.AllAreas) || Mathf.Abs(floor.position.y - probe.y) > 2.2f) continue;
                    var horizontal = floor.position - probe; horizontal.y = 0;
                    if (horizontal.sqrMagnitude > .25f || !CanSeeAndReach(item, player, floor.position)) continue;
                    bool duplicate = false;
                    foreach (var previous in into) if ((previous - floor.position).sqrMagnitude < .04f) { duplicate = true; break; }
                    if (!duplicate) into.Add(floor.position);
                }
            var origin = player.transform.position;
            into.Sort((a, b) => (a - origin).sqrMagnitude.CompareTo((b - origin).sqrMagnitude));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DeathWish.Protocol;
using UnityEditor;
using UnityEngine;

namespace DeathWish.UnitySceneChecks
{
    [InitializeOnLoad]
    public static class BarrierSceneCheck
    {
        private const string RUNNING = "DeathWish.BarrierSceneCheck.Running";
        private const BindingFlags INSTANCE = BindingFlags.Instance | BindingFlags.NonPublic;
        private const float EPSILON_METERS = 0.001f;
        private const int TEXTURE_SIZE = 128;

        static BarrierSceneCheck()
        {
            EditorApplication.update += CheckInPlayMode;
        }

        public static void Run()
        {
            SessionState.SetBool(RUNNING, true);
            EditorApplication.EnterPlaymode();
        }

        private static void CheckInPlayMode()
        {
            if (!SessionState.GetBool(RUNNING, false) || !EditorApplication.isPlaying)
            {
                return;
            }
            SessionState.SetBool(RUNNING, false);
            int result = 0;
            var parent = new GameObject("Barrier test owner");
            try
            {
                Verify(parent.transform);
                VerifyRenderClock(parent.transform);
                Debug.Log("PASS barrier visual: both faces, rotated mesh and collider, transparent material and render-clock lifetime.");
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                result = 1;
            }
            finally
            {
                UnityEngine.Object.Destroy(parent);
                EditorApplication.Exit(result);
            }
        }

        private static void Verify(Transform parent)
        {
            Type type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("DeathWish.Client.BarrierWorldView")).First(t => t != null);
            object view = Activator.CreateInstance(type, INSTANCE, null, new object[] { parent }, null);
            void Apply(params BarrierState[] roster) => type.GetMethod("Apply", INSTANCE).Invoke(view, new object[] { roster });
            try
            {
                var center = new Vector3(10f, 20f, -12f);
                const short YAW_CENTIDEGREES = 3700;
                var first = new BarrierState(7, center.x, center.y, center.z, YAW_CENTIDEGREES, 5_000_000);
                var other = new BarrierState(9, -20f, 10f, 5f, -9000, 5_000_000);
                Apply(first, other);
                Transform root = parent.Find("Barriers");
                Transform panel = root.Find("Barrier 7");
                Require(panel != null && root.GetComponentsInChildren<BoxCollider>().Length == 2, "Two owners must produce two panels.");
                Vector3 normal = Quaternion.Euler(0f, YAW_CENTIDEGREES * 0.01f, 0f) * Vector3.forward;
                Require(Vector3.Distance(panel.position, center) < EPSILON_METERS && Vector3.Dot(panel.forward, normal) > 0.99999f,
                    "A panel must use the roster's world center and yaw.");
                var size = new Vector3(BarrierState.WIDTH_METERS, BarrierState.HEIGHT_METERS, BarrierState.DEPTH_METERS);
                BoxCollider box = panel.GetComponent<BoxCollider>();
                Mesh mesh = panel.GetComponent<MeshFilter>().sharedMesh;
                MeshRenderer renderer = panel.GetComponent<MeshRenderer>();
                Require(Vector3.Distance(mesh.bounds.size, size) < EPSILON_METERS && Vector3.Distance(box.size, size) < EPSILON_METERS &&
                    mesh.bounds.center.sqrMagnitude < EPSILON_METERS * EPSILON_METERS && box.center == Vector3.zero,
                    "Visible mesh and camera collider must cover the same centered protocol volume.");
                Require(renderer.enabled && renderer.sharedMaterial.shader == Resources.Load<Shader>("BarrierField") &&
                    renderer.sharedMaterial.shader.isSupported && renderer.sharedMaterial.renderQueue >= 3000,
                    "The barrier must use the supported transparent field shader.");
                foreach (float side in new[] { -1f, 1f })
                {
                    var ray = new Ray(center + side * normal * 3f, -side * normal);
                    Require(box.Raycast(ray, out RaycastHit hit, 4f) && Mathf.Abs(hit.distance - (3f - size.z * 0.5f)) < EPSILON_METERS,
                        "Camera rays must hit the correct face from either side.");
                    Require(!box.Raycast(new Ray(ray.origin + panel.right * (size.x * 0.5f + 0.01f), ray.direction), out _, 4f),
                        "Rays outside the panel width must pass.");
                    CheckPixels(panel, ray.origin);
                }

                Apply(first, other);
                Require(root.Find("Barrier 7") == panel, "Repeated rosters must reuse a living panel.");
                Apply(other);
                Require(!panel.gameObject.activeInHierarchy && root.GetComponentsInChildren<BoxCollider>().Length == 1,
                    "An expired owner must immediately stop rendering and obstructing the camera.");
                Apply();
                Require(root.GetComponentsInChildren<BoxCollider>().Length == 0, "An empty roster must clear all panels.");
                Apply();
                Require(root.GetComponentsInChildren<MeshRenderer>().Length == 0, "An empty cooldown roster must stay empty.");
                Apply(new BarrierState(7, -4f, 2f, 3f, -4500, 15_000_000));
                BoxCollider again = root.GetComponentsInChildren<BoxCollider>().Single();
                Require(again != box && again.transform.position == new Vector3(-4f, 2f, 3f),
                    "A later server-approved re-summon must create a fresh panel at its new center.");
                type.GetMethod("Clear", INSTANCE).Invoke(view, null);
                Require(root.GetComponentsInChildren<BoxCollider>().Length == 0, "Disconnect cleanup must disable the last collider.");
            }
            finally
            {
                type.GetMethod("Dispose", INSTANCE).Invoke(view, null);
            }
        }

        private static void VerifyRenderClock(Transform parent)
        {
            var host = new GameObject("Barrier render clock");
            host.transform.SetParent(parent, false);
            // Invoke only the roster/render path; a scene controller normally initializes its UI in Awake.
            host.SetActive(false);
            Type type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("DeathWish.Client.SyncTestClient")).First(t => t != null);
            Component controller = host.AddComponent(type);
            var positions = (Dictionary<long, Vector3>)type.GetField("_positions", INSTANCE).GetValue(controller);
            positions.Add(7, Vector3.zero);
            void Stage(params BarrierState[] states) => type.GetMethod("ApplyBarrierRoster", INSTANCE).Invoke(controller, new object[] { states });
            void At(long time) => type.GetMethod("RenderBarriers", INSTANCE).Invoke(controller, new object[] { time });
            BoxCollider[] ActivePanels() => host.GetComponentsInChildren<BoxCollider>(true).Where(b => b.gameObject.activeSelf).ToArray();

            const long START = 1_000_000;
            long end = START + BarrierState.LIFETIME_MICROSECONDS;
            var first = new BarrierState(7, 3f, 1f, 5f, 0, end);
            var next = new BarrierState(7, 8f, 1f, 7f, 9000, end + BarrierState.LIFETIME_MICROSECONDS);
            Stage(first);
            At(START - 1);
            Require(ActivePanels().Length == 0, "A future panel must wait for the displayed snapshot.");
            At(START);
            Require(ActivePanels().Single().transform.position.x == first.CenterX, "Panel start must be inclusive.");
            Stage();
            At(end - 1);
            Require(ActivePanels().Single().transform.position.x == first.CenterX, "An early empty roster must retain the displayed panel until expiry.");
            Stage(next);
            At(end);
            Require(ActivePanels().Single().transform.position.x == next.CenterX, "The new lifetime must replace the same owner's panel at the exclusive old end.");
            At(next.ExpiresAtMicroseconds);
            Require(ActivePanels().Length == 0, "Expiry must remove the panel even with no newer roster.");

            var later = new BarrierState(7, 4f, 1f, 2f, 0, next.ExpiresAtMicroseconds + BarrierState.LIFETIME_MICROSECONDS);
            Stage(later);
            At(next.ExpiresAtMicroseconds);
            Require(ActivePanels().Length == 1, "A fresh lifetime must be eligible after expiry.");
            Stage();
            positions.Remove(7);
            At(next.ExpiresAtMicroseconds + 1);
            Require(ActivePanels().Length == 0, "An owner departure must immediately remove its unlisted wall.");
            type.GetMethod("ClearBarriers", INSTANCE).Invoke(controller, null);
        }

        private static void CheckPixels(Transform panel, Vector3 cameraPosition)
        {
            const int TEST_LAYER = 31;
            panel.gameObject.layer = TEST_LAYER;
            var cameraObject = new GameObject("Barrier observation camera");
            var camera = cameraObject.AddComponent<Camera>();
            camera.enabled = false;
            camera.orthographic = true;
            camera.orthographicSize = 2f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.cullingMask = 1 << TEST_LAYER;
            camera.transform.SetPositionAndRotation(cameraPosition, Quaternion.LookRotation(panel.position - cameraPosition));
            var target = RenderTexture.GetTemporary(TEXTURE_SIZE, TEXTURE_SIZE, 24);
            var pixels = new Texture2D(TEXTURE_SIZE, TEXTURE_SIZE, TextureFormat.RGBA32, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, TEXTURE_SIZE, TEXTURE_SIZE), 0, 0);
                Color field = pixels.GetPixel(TEXTURE_SIZE / 2, TEXTURE_SIZE / 2);
                Color outside = pixels.GetPixel(4, 4);
                Require(field.b > 0.015f && field.b > field.r && field.b < 0.95f && outside.maxColorComponent < 0.01f,
                    $"The panel must draw a translucent cyan center from this side. Center {field}, outside {outside}.");
            }
            finally
            {
                RenderTexture.active = previous;
                camera.targetTexture = null;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.Destroy(pixels);
                UnityEngine.Object.Destroy(cameraObject);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}

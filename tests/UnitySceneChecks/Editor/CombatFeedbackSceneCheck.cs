using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DeathWish.Client;
using DeathWish.MockClient.Core;
using DeathWish.Protocol;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace DeathWish.UnitySceneChecks
{
    [InitializeOnLoad]
    public static class CombatFeedbackSceneCheck
    {
        private const string RUNNING = "DeathWish.CombatFeedbackSceneCheck.Running";
        private const long PLAYER_ID = 91;
        private const BindingFlags INSTANCE = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static double _playStartedAt;

        static CombatFeedbackSceneCheck()
        {
            EditorApplication.update += Check;
        }

        public static void Run()
        {
            EditorSceneManager.OpenScene("Assets/DeathWish/Scenes/SyncTestScene.unity");
            SessionState.SetBool(RUNNING, true);
            EditorApplication.EnterPlaymode();
        }

        private static void Check()
        {
            if (!SessionState.GetBool(RUNNING, false) || !EditorApplication.isPlaying)
            {
                return;
            }
            var client = UnityEngine.Object.FindAnyObjectByType<SyncTestClient>();
            if (client == null || Field(client, "_damageScreen").GetValue(client) == null)
            {
                if (_playStartedAt == 0) _playStartedAt = EditorApplication.timeSinceStartup;
                if (EditorApplication.timeSinceStartup - _playStartedAt < 10d) return;
                SessionState.SetBool(RUNNING, false);
                Debug.LogError("Combat feedback was not initialized by the gameplay scene.");
                EditorApplication.Exit(1);
                return;
            }
            SessionState.SetBool(RUNNING, false);
            try
            {
                VerifyDamage(client);
                VerifyAudio(client);
                client.Disconnect();
                Debug.Log("PASS combat feedback scene.");
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        private static void VerifyDamage(SyncTestClient client)
        {
            Field(client, "_playerId").SetValue(client, PLAYER_ID);
            var transport = new ConnectionTestClient();
            Field(client, "_client").SetValue(client, transport);
            var events = (Queue<DamageTaken>)Field(transport, "_damageEvents").GetValue(transport);
            object screen = Field(client, "_damageScreen").GetValue(client);
            var hud = (GameObject)Field(client, "_aimHud").GetValue(client);
            hud.SetActive(true);
            var mask = hud.transform.Find("CombatFeedback/DamageVignette").GetComponent<Graphic>();
            Transform ring = hud.transform.Find("CombatFeedback/IncomingDamageRing");
            long tick = 0;
            float Health(byte health, uint life = 0)
            {
                tick++;
                var player = new GaitPlayer(PLAYER_ID, 0, false, 0, default, health, life);
                var positions = new WorldSnapshot(1, tick, new[] { new SnapshotPlayer(PLAYER_ID, 0, 0, 0) });
                Call(client, "ApplyGaitSnapshot", new GaitWorldSnapshot(positions, tick * 100_000, new[] { player }), tick / 10d);
                Call(screen, "Render", 0f, 10f);
                return mask.gameObject.activeSelf ? mask.canvasRenderer.GetAlpha() : 0f;
            }

            float full = Health(100);
            float wounded = Health(50);
            float critical = Health(25);
            Require(full == 0f && wounded > full && critical > wounded,
                $"Vignette opacity must increase as health drops. 100/50/25 HP: {full:F3}/{wounded:F3}/{critical:F3}");
            Canvas.ForceUpdateCanvases();
            using (var vertices = new VertexHelper())
            {
                Call(mask, "OnPopulateMesh", vertices);
                var triangles = new List<UIVertex>();
                vertices.GetUIVertexStream(triangles);
                Require(triangles.Count > 0, "The low-health mask must submit visible geometry.");
                Vector2 center = mask.rectTransform.rect.center;
                for (int index = 0; index < triangles.Count; index += 3)
                {
                    Vector2 a = triangles[index].position, b = triangles[index + 1].position, c = triangles[index + 2].position;
                    float ab = Cross(a, b, center), bc = Cross(b, c, center), ca = Cross(c, a, center);
                    bool containsCenter = (ab > 0 && bc > 0 && ca > 0) || (ab < 0 && bc < 0 && ca < 0);
                    Require(!containsCenter, "The blood mask must leave the crosshair clear.");
                }
            }
            events.Enqueue(new DamageTaken(0, 9_000));
            events.Enqueue(new DamageTaken(0, -9_000));
            Call(client, "ReadDamageEvents", 10f);
            Call(screen, "Render", 0f, 10f);
            ArcAngles(ring, -90f, 90f);
            Call(screen, "Render", 90f, 10.1f);
            ArcAngles(ring, 0f, 180f);
            Call(screen, "Render", 90f, 15f);
            ArcAngles(ring);

            events.Enqueue(new DamageTaken(1, 0));
            Call(client, "ReadDamageEvents", 16f);
            Call(screen, "Render", 0f, 16f);
            ArcAngles(ring);
            Require(Health(100, 1) == 0f, "Respawn must clear the health vignette.");
            Call(client, "ReadDamageEvents", 17f);
            Call(screen, "Render", 0f, 17f);
            ArcAngles(ring, 0f);
            events.Enqueue(new DamageTaken(0, -9_000));
            Call(client, "ReadDamageEvents", 17f);
            Call(screen, "Render", 0f, 17f);
            ArcAngles(ring, 0f);
            client.Disconnect();
            ArcAngles(ring);
        }

        private static void ArcAngles(Transform ring, params float[] expected)
        {
            float[] actual = ring.Cast<Transform>().Where(arc => arc.gameObject.activeSelf)
                .Select(arc => arc.localEulerAngles.z).ToArray();
            Require(actual.Length == expected.Length && expected.All(angle =>
                actual.Any(observed => Mathf.Abs(Mathf.DeltaAngle(observed, angle)) < 0.1f)),
                $"Expected arc angles [{string.Join(", ", expected)}], observed [{string.Join(", ", actual)}].");
        }

        private static void VerifyAudio(SyncTestClient client)
        {
            Require(UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None).Length == 1,
                "The gameplay scene must have one active audio listener.");
            const long PEER_ID = PLAYER_ID + 1;
            const double NOW_SECONDS = 2;
            Field(client, "_playerId").SetValue(client, PLAYER_ID);
            var actors = new[] { new GaitPlayer(PLAYER_ID, 0, false, 0), new GaitPlayer(PEER_ID, 0, false, 0) };
            var positions = new WorldSnapshot(1, 1, new[] {
                new SnapshotPlayer(PLAYER_ID, 0, 0, 0), new SnapshotPlayer(PEER_ID, 4, 0, 2)
            });
            Call(client, "ApplyGaitSnapshot", new GaitWorldSnapshot(positions, 2_000_000, actors), NOW_SECONDS);
            Call(client, "QueueRemoteShot", new ShotFired(PEER_ID, 2_000_000), NOW_SECONDS);
            Call(client, "RenderWorld", NOW_SECONDS + 0.2);
            Transform marker = ((Dictionary<long, Transform>)Field(client, "_markers").GetValue(client))[PLAYER_ID];
            Call(client, "QueueLocalShot", marker, NOW_SECONDS + 0.2);

            AudioSource[] Voices() => client.GetComponentsInChildren<AudioSource>(true).Where(s => s.clip != null).ToArray();
            var rifle = Resources.Load<AudioClip>("CombatSounds/Rifle");
            Require(rifle != null && rifle.samples > 0, "Missing rifle sound resource.");
            AudioSource[] shots = Voices().Where(s => s.clip == rifle).ToArray();
            Require(shots.Count(s => s.spatialBlend == 0) == 1 && shots.Count(s => s.spatialBlend == 1) == 1,
                "One local trigger and one remote notification must assign a 2D and a 3D rifle voice.");
            Vector3 source = shots.Single(s => s.spatialBlend == 1).transform.position;
            Require(Mathf.Abs(source.x - 4f) < .01f && Mathf.Abs(source.z - 2f) < .01f,
                "The remote shot must originate at the shooter's rendered position.");

            object audio = Field(client, "_worldAudio").GetValue(client);
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var feet = new Vector3(1000f, 100f, 1000f);
            floor.transform.position = feet + Vector3.down * 0.5f;
            Physics.SyncTransforms();
            int CountSteps() => Voices().Count(s => s.clip.name.StartsWith("Step", StringComparison.Ordinal));
            void Step(uint phase, Vector3 point, uint life = 0) =>
                Call(audio, "UpdateSteps", PEER_ID, life, phase, true, LocomotionMode.Walk, point, false);
            Step(0, feet);
            Step(32768, feet);
            Step(32768, feet);
            Require(CountSteps() == 1 && Voices().Any(s => s.clip.name.StartsWith("Step") && s.spatialBlend == 1),
                "Crossing a half-cycle must emit one spatial footstep, even across a repeated sample.");
            Step(65536, feet + Vector3.up * 3);
            Step(98304, feet, 1);
            Require(CountSteps() == 1, "Airborne steps and a new life must remain silent.");
            UnityEngine.Object.Destroy(floor);
        }

        private static float Cross(Vector2 a, Vector2 b, Vector2 point) =>
            (b.x - a.x) * (point.y - a.y) - (b.y - a.y) * (point.x - a.x);

        private static FieldInfo Field(object instance, string name) => instance.GetType().GetField(name, INSTANCE)
            ?? throw new MissingFieldException(instance.GetType().FullName, name);

        private static object Call(object instance, string name, params object[] arguments)
        {
            Type[] types = arguments.Select(argument => argument.GetType()).ToArray();
            MethodInfo method = instance.GetType().GetMethod(name, INSTANCE, null, types, null)
                ?? throw new MissingMethodException(instance.GetType().FullName, name);
            return method.Invoke(instance, arguments);
        }

        private static void Require(bool success, string message)
        {
            if (!success)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}

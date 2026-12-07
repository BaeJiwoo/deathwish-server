using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DeathWish.Client;
using DeathWish.MockClient.Core;
using DeathWish.Protocol;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.UI;
using MessageType = DeathWish.Protocol.MessageType;

namespace DeathWish.Client.Editor
{
    [InitializeOnLoad]
    public static class ServerAnimationSceneCheck
    {
        private const string RUNNING = "DeathWish.ServerAnimationSceneCheck.Running";
        private const string LOCOMOTION_ONLY = "DeathWish.ServerAnimationSceneCheck.LocomotionOnly";
        private const string PORT_ENV = "DW_ANIMATION_TEST_PORT";
        private const string REQUIRE_BOB_ENV = "DW_ANIMATION_REQUIRE_BOB";
        private const string SCENE_PATH = "Assets/DeathWish/Scenes/SyncTestScene.unity";
        private const string POSITION_GIZMOS_NAME = "Position Gizmos";
        private const long LOCAL_ID = 7;
        private const long REMOTE_ID = 8;
        private const int ROOM_ID = 1;
        private const float POSITION_TOLERANCE_METERS = 0.002f;
        private const float ANGLE_TOLERANCE_DEGREES = 0.1f;
        private const float MOVING_THIGH_ANGLE_DEGREES = 2f;
        private const double NETWORK_TIMEOUT_SECONDS = 25;
        private const double INPUT_INTERVAL_SECONDS = 1.0 / 30;
        private const BindingFlags PRIVATE_INSTANCE = BindingFlags.Instance | BindingFlags.NonPublic;

        private static SyncTestClient _client;
        private static ConnectionTestClient _peer;
        private static CancellationTokenSource _timeout;
        private static Task<JoinAck> _peerAdmission;
        private static Task _lastSend;
        private static uint _nextSequence;
        private static bool _verifiedIdleAim;
        private static bool _verifiedWalking;
        private static int _remoteShotsSeen;
        private static bool _sentRemoteShot;
        private static bool _sawRemoteKick;
        private static bool _receivedShotResult;
        private static bool _sentLocalShot;
        private static readonly AimAngles PeerIdleAim = new AimAngles(-8_000, -4_000);
        private static readonly AimAngles PeerMovingAim = new AimAngles(-8_000, 3_000);
        private static readonly AimAngles LocalIdleAim = new AimAngles(7_000, 4_000);
        private static double _nextInputSeconds;
        private static bool _requiresBob;
        private static Transform _bobThigh;
        private static Quaternion _bobStandingThighRotation;
        private static float _standingHipHeight;
        private static int _motionStep;
        private static bool _sentDash;
        private static bool _observerSawMode;
        private static bool _peerSawMode;
        private static readonly (MovementButtons Buttons, float X, LocomotionMode Mode, string ClipPrefix)[] Motions =
        {
            (MovementButtons.Crouch, 0f, LocomotionMode.Crouch, "ShooterCrouchIdle"),
            (MovementButtons.Crouch, 1f, LocomotionMode.Crouch, "ShooterCrouchWalk"),
            (MovementButtons.Sprint, -1f, LocomotionMode.Sprint, "ShooterRun"),
            (MovementButtons.Dash, 1f, LocomotionMode.Dash, "ShooterSprint"),
            (MovementButtons.None, 0f, LocomotionMode.Walk, "ShooterStand")
        };

        static ServerAnimationSceneCheck()
        {
            EditorApplication.update += RunCheck;
        }

        public static void Run()
        {
            Start(false);
        }

        public static void RunLocomotion()
        {
            Start(true);
        }

        private static void Start(bool locomotionOnly)
        {
            EditorSceneManager.OpenScene(SCENE_PATH);
            SessionState.SetBool(LOCOMOTION_ONLY, locomotionOnly);
            SessionState.SetBool(RUNNING, true);
            EditorApplication.EnterPlaymode();
        }

        private static void RunCheck()
        {
            if (!SessionState.GetBool(RUNNING, false) || !EditorApplication.isPlaying)
            {
                return;
            }

            EditorApplication.QueuePlayerLoopUpdate();
            try
            {
                if (_client == null)
                {
                    _client = UnityEngine.Object.FindFirstObjectByType<SyncTestClient>();
                    Require(_client != null, "SyncTestScene must provide a controller.");
                    if (!SessionState.GetBool(LOCOMOTION_ONLY, false))
                    {
                        VerifyOffline(_client);
                        _client.Disconnect();
                        if (Resources.Load<GameObject>("bob_rigged") != null)
                        {
                            VerifyAtriumWall(_client);
                            _client.Disconnect();
                            ShooterAimSceneCheck.Verify(_client);
                            _client.Disconnect();
                        }
                    }

                    VerifyLocalCrouchCamera(_client);
                    VerifyCameraPerspective(_client);
                    _client.Disconnect();
                    string configuredPort = Environment.GetEnvironmentVariable(PORT_ENV);
                    _requiresBob = Environment.GetEnvironmentVariable(REQUIRE_BOB_ENV) == "1" ||
                        SessionState.GetBool(LOCOMOTION_ONLY, false);
                    if (string.IsNullOrEmpty(configuredPort))
                    {
                        Require(!_requiresBob, REQUIRE_BOB_ENV + " requires " + PORT_ENV + " for the live Bob check.");
                        Finish(0);
                        return;
                    }
                    Require(int.TryParse(configuredPort, out int port) && port is > 0 and <= 65535,
                        PORT_ENV + " must name a valid local TCP port.");
                    StartNetworkCheck(port);
                    return;
                }

                if (VerifyNetworkFrame())
                {
                    Finish(0);
                }
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                Finish(1);
            }
        }

        private static void VerifyOffline(SyncTestClient client)
        {
            Invoke(client, "SelectMap", GameMaps.FLAT, 0u);
            SetField(client, "_playerId", LOCAL_ID);
            SetField(client, "_usesServerAnimation", true);
            SetField(client, "_yawDegrees", 35f);
            SetField(client, "_pitchDegrees", 0f);
            SetField(client, "_showPositionGizmos", true);
            var localStart = new Vector3(2f, 0f, -1f);
            var localEnd = new Vector3(4f, 0f, 1f);
            var remoteStart = new Vector3(-2f, 0f, 0f);
            var remoteEnd = new Vector3(-4f, 0f, 2f);
            const uint START_PHASE = 0xfffff000;
            const uint END_PHASE = 0x1000;

            Apply(client, 1, 1_000_000, 10, localStart, remoteStart, 17_500, true, START_PHASE);
            Apply(client, 2, 1_100_000, 10.1, localEnd, remoteEnd, -17_500, true, END_PHASE);
            Render(client, 10.1);
            Transform local = Marker(client, LOCAL_ID);
            Require(Vector3.Distance(local.position, localStart) < POSITION_TOLERANCE_METERS,
                "A received future endpoint must wait for the playback delay.");

            Render(client, 10.15);
            Transform localRig = local.Find("ServerRig");
            Transform remote = Marker(client, REMOTE_ID);
            Vector3 localMidpoint = Vector3.Lerp(localStart, localEnd, 0.5f);
            Vector3 remoteMidpoint = Vector3.Lerp(remoteStart, remoteEnd, 0.5f);
            Require(Vector3.Distance(local.position, localMidpoint) < POSITION_TOLERANCE_METERS &&
                Vector3.Distance(remote.position, remoteMidpoint) < POSITION_TOLERANCE_METERS,
                "The local and remote marker must use the delayed snapshot bracket.");
            Require(Quaternion.Angle(remote.Find("ServerRig").rotation, Quaternion.Euler(0f, 180f, 0f)) < ANGLE_TOLERANCE_DEGREES,
                "Remote aim yaw must take the shortest path across the 180-degree boundary.");
            Require(Quaternion.Angle(localRig.rotation, Quaternion.Euler(0f, 35f, 0f)) < ANGLE_TOLERANCE_DEGREES,
                "Local yaw must follow the camera in the current frame.");

            if (localRig.GetComponentInChildren<Animator>() != null)
            {
                foreach (Transform marker in new[] { local, remote })
                {
                    Transform grip = marker.GetComponentsInChildren<Transform>().Single(t => t.name == "Grip");
                    ShooterAimSceneCheck.VerifyWeapon(grip);
                }
                ShooterAimSceneCheck.VerifyClipAt(localRig, "ShooterWalk", 0f);
                AssertBarrel(remote, Quaternion.Euler(5f, 180f, 0f) * Vector3.forward);
                SetField(client, "_pitchDegrees", -53.5f);
                SetField(client, "_yawDegrees", 261.25f);
                Render(client, 10.15);
                AssertBarrel(local, GetField<Transform>(client, "_viewCamera").forward);
                Require(Vector3.Distance(local.position, localMidpoint) < POSITION_TOLERANCE_METERS,
                    "Rotating the local camera between snapshots must keep the displayed feet in place.");
                SetField(client, "_yawDegrees", 35f);
                SetField(client, "_pitchDegrees", 0f);
                Render(client, 10.15);
            }

            Transform localGizmos = local.Find(POSITION_GIZMOS_NAME);
            Transform remoteGizmos = remote.Find(POSITION_GIZMOS_NAME);
            VerifyPositionGizmos(localGizmos, localEnd, localMidpoint);
            VerifyPositionGizmos(remoteGizmos, remoteEnd, remoteMidpoint);

            SetField(client, "_showPositionGizmos", false);
            Render(client, 10.15);
            Require(!localGizmos.gameObject.activeInHierarchy && !remoteGizmos.gameObject.activeInHierarchy,
                "Disabling the position gizmos must hide the local and remote overlays.");
            SetField(client, "_showPositionGizmos", true);
            Render(client, 10.15);
            VerifyPositionGizmos(localGizmos, localEnd, localMidpoint);
            VerifyPositionGizmos(remoteGizmos, remoteEnd, remoteMidpoint);

            if (Resources.Load<GameObject>("bob_rigged") != null)
            {
                VerifyDelayedShot(client, local, 10.9);
                VerifyLateRemoteShots(client, remote);
            }
            else
            {
                Render(client, 10.9);
            }
            VerifyHeldPose(local, localEnd, 3500, true, END_PHASE);
            VerifyHeldPose(remote, remoteEnd, -17_500, true, END_PHASE, 3_000);
            VerifyPositionGizmos(localGizmos, localEnd, localEnd);
            VerifyPositionGizmos(remoteGizmos, remoteEnd, remoteEnd);
            Debug.Log("PASS offline gait: phase wrap, root interpolation, and held playback after the last snapshot");

            var fresh = new Vector3(7f, 0f, -3f);
            Apply(client, 3, 2_250_000, 11.25, fresh, null, 0, false, END_PHASE);
            Render(client, 11.25);
            Require(!remote.gameObject.activeSelf, "A departing player's marker must be hidden immediately.");
            Require(!remoteGizmos.gameObject.activeInHierarchy,
                "A departing player's server and client position gizmos must disappear with their marker.");
            Debug.Log("PASS offline position gizmos: latest tick, delayed interpolation, toggle, convergence, and departure");
            VerifyHeldPose(local, fresh, 3500, false, END_PHASE);

            // A stalled receive clock can have a long gap while the server advances only one fixed step.
            Apply(client, 4, 2_350_000, 12.5, localStart, null, 0, false, END_PHASE);
            Apply(client, 5, 2_450_000, 12.6, localEnd, null, 0, false, END_PHASE);
            Render(client, 12.65);
            Require(Vector3.Distance(local.position, Vector3.Lerp(localStart, localEnd, 0.5f)) < POSITION_TOLERANCE_METERS,
                "A receive gap must reset the clock so delayed interpolation resumes.");

            client.Disconnect();
            SetField(client, "_playerId", 9L);
            var legacy = new WorldSnapshot(ROOM_ID, 1, new[] { Position(9, Vector3.zero) });
            Invoke(client, "ApplySnapshot", legacy, 13.0);
            Render(client, 13.0);
            Transform legacyMarker = Marker(client, 9);
            Require(legacyMarker.Find("Body") != null && legacyMarker.Find("ServerRig") == null,
                "A standard room snapshot must keep the legacy body view.");
            Debug.Log("PASS offline animation: clock and receive gap reset, departure and legacy view after disconnect");
        }

        private static void VerifyPositionGizmos(Transform gizmos, Vector3 expectedServer, Vector3 expectedClient)
        {
            Require(gizmos != null && gizmos.gameObject.activeInHierarchy, "The position gizmos must be visible.");
            LineRenderer server = gizmos.Find("Server position (latest tick)")?.GetComponent<LineRenderer>();
            LineRenderer client = gizmos.Find("Client position (interpolated)")?.GetComponent<LineRenderer>();
            LineRenderer offset = gizmos.Find("Position offset")?.GetComponent<LineRenderer>();
            Require(server != null && server.enabled && client != null && client.enabled && offset != null,
                "The overlay must draw both positions and provide an offset line.");
            Require(server.startColor != client.startColor, "The two position outlines must use different colors.");
            Require(Vector3.Distance(server.transform.position, expectedServer) < POSITION_TOLERANCE_METERS &&
                Vector3.Distance(client.transform.position, expectedClient) < POSITION_TOLERANCE_METERS,
                "The server outline must follow the latest tick and the client outline must follow the delayed sample.");
            Require(offset.enabled == (expectedServer != expectedClient),
                "The offset line must be visible only when the server and client positions differ.");
        }

        private static void Apply(SyncTestClient client, long tick, long timeMicroseconds, double receivedAtSeconds,
            Vector3 localPosition, Vector3? remotePosition, short yawCentidegrees, bool walking, uint phase,
            LocomotionMode mode = LocomotionMode.Walk)
        {
            SnapshotPlayer[] positions = remotePosition.HasValue
                ? new[] { Position(LOCAL_ID, localPosition), Position(REMOTE_ID, remotePosition.Value) }
                : new[] { Position(LOCAL_ID, localPosition) };
            var aim = new AimAngles(yawCentidegrees, yawCentidegrees >= 0 ? (short)-2_000 : (short)3_000);
            var local = new GaitPlayer(LOCAL_ID, 0, walking, phase, aim, GaitPlayer.MAX_HEALTH, 0, mode);
            var players = remotePosition.HasValue
                ? new[] { local, new GaitPlayer(REMOTE_ID, 0, walking, phase, aim) }
                : new[] { local };
            var snapshot = new GaitWorldSnapshot(new WorldSnapshot(ROOM_ID, tick, positions), timeMicroseconds, players);
            Invoke(client, "ApplyGaitSnapshot", snapshot, receivedAtSeconds);
        }

        private static void VerifyLocalCrouchCamera(SyncTestClient client)
        {
            SetField(client, "_usesServerAnimation", true);
            SetField(client, "_playerId", LOCAL_ID);
            var feet = new Vector3(0f, 20f, 0f);
            Apply(client, 1, 1_000_000, 1d, feet, null, 0, false, 0);
            Render(client, 1.1d);
            Transform camera = GetField<Transform>(client, "_viewCamera");
            float standingHeight = camera.position.y;
            Apply(client, 2, 1_100_000, 1.1d, feet, null, 0, false, 0, LocomotionMode.Crouch);
            Render(client, 1.25d);
            float drop = standingHeight - camera.position.y;
            Require(Mathf.Abs(drop - AnimationRig.GetCrouchDropMeters(false)) < POSITION_TOLERANCE_METERS,
                $"Crouching must lower the shoulder camera by the idle stance drop, observed {drop:F3} m.");
            Transform marker = Marker(client, LOCAL_ID);
            object shot = typeof(SyncTestClient).GetMethod("CaptureShot", PRIVATE_INSTANCE).Invoke(client, new object[] { marker });
            var ray = (CameraRay)shot.GetType().GetField("Request").GetValue(shot);
            Vector3 origin = marker.position + new Vector3(ray.Offset.X, ray.Offset.Y, ray.Offset.Z);
            Require(Vector3.Distance(origin, camera.position) < POSITION_TOLERANCE_METERS && ray.ViewTime.HasValue,
                "A crouched shot must start at the displayed camera and carry its snapshot time.");
            Debug.Log($"PASS local crouch: camera lowered {drop:F3} m and its ray starts at the displayed position.");
        }

        private static void VerifyCameraPerspective(SyncTestClient client)
        {
            const string PREF = "DeathWish.Camera.FirstPerson";
            bool hadPreference = PlayerPrefs.HasKey(PREF);
            int saved = PlayerPrefs.GetInt(PREF, 0);
            try
            {
                PlayerPrefs.SetInt(PREF, 0);
                client.ApplyCameraOptions();
                Render(client, 1.25d);
                Transform camera = GetField<Transform>(client, "_viewCamera");
                Quaternion direction = camera.rotation;
                bool leftShoulder = GetField<bool>(client, "_isLeftShoulder");
                Transform marker = Marker(client, LOCAL_ID);
                client.TogglePerspective();
                Render(client, 1.25d);
                Require(PlayerPrefs.GetInt(PREF) == 1, "The first-person choice must be saved.");
                Require(Vector2.Distance(new Vector2(camera.position.x, camera.position.z),
                    new Vector2(marker.position.x, marker.position.z)) < POSITION_TOLERANCE_METERS,
                    "First person must place the camera over the displayed player.");
                Require(Quaternion.Angle(direction, camera.rotation) < ANGLE_TOLERANCE_DEGREES,
                    "Changing perspective must preserve the current aim rotation.");
                object shot = typeof(SyncTestClient).GetMethod("CaptureShot", PRIVATE_INSTANCE)
                    .Invoke(client, new object[] { marker });
                var request = (CameraRay)shot.GetType().GetField("Request").GetValue(shot);
                Require(request.ViewTime.HasValue, "First-person shots must retain the displayed snapshot time.");
                client.SwapShoulder();
                Require(GetField<bool>(client, "_isLeftShoulder") == leftShoulder,
                    "V must leave the saved shoulder alone while in first person.");
                client.TogglePerspective();
                Render(client, 1.25d);
                Require(!GetField<bool>(client, "_isFirstPerson") && PlayerPrefs.GetInt(PREF) == 0,
                    "The second toggle must restore third person and save it.");
                Debug.Log("PASS perspective: saved toggles, stable aim, eye position and captured shot.");
            }
            finally
            {
                if (hadPreference)
                {
                    PlayerPrefs.SetInt(PREF, saved);
                }
                else
                {
                    PlayerPrefs.DeleteKey(PREF);
                }
                PlayerPrefs.Save();
                client.ApplyCameraOptions();
            }
        }

        private static void VerifyHeldPose(Transform marker, Vector3 feet, short yaw, bool walking, uint phase,
            short pitch = 0)
        {
            Transform rig = marker.Find("ServerRig");
            Require(Vector3.Distance(marker.position, feet) < POSITION_TOLERANCE_METERS,
                "A held gait frame must keep the authoritative feet position.");
            float cycle = (phase & 0xffff) / 65536f;
            if (rig.GetComponentInChildren<Animator>() != null)
            {
                ShooterAimSceneCheck.VerifyClipAt(rig, walking ? "ShooterWalk" : "ShooterStand", cycle);
                return;
            }
            var pitches = new short[AnimationRig.BONE_COUNT];
            AnimationRig.SampleWalk(cycle, walking, pitches);
            for (int index = 0; index < AnimationRig.Bones.Count; index++)
            {
                if (AnimationRig.Bones[index].Name == "Torso")
                {
                    pitches[index] += pitch;
                }
            }
            ServerAnimationPoseReferenceCheck.Verify(marker, feet, yaw, pitches);
        }

        private static SnapshotPlayer Position(long id, Vector3 feet)
        {
            return new SnapshotPlayer(id, feet.x, feet.y, feet.z);
        }

        private static void StartNetworkCheck(int port)
        {
            _timeout = new CancellationTokenSource(TimeSpan.FromSeconds(NETWORK_TIMEOUT_SECONDS));
            _peer = new ConnectionTestClient();
            SetField(_client, "_useServerAnimation", true);
            GetField<InputField>(_client, "_hostInput").text = "127.0.0.1";
            GetField<InputField>(_client, "_portInput").text = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            GetField<InputField>(_client, "_roomInput").text = ROOM_ID.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _client.Connect();
            _peerAdmission = JoinPeerAsync(port, _timeout.Token);
        }

        private static async Task<JoinAck> JoinPeerAsync(int port, CancellationToken cancellationToken)
        {
            await _peer.ConnectAsync("127.0.0.1", port, cancellationToken).ConfigureAwait(false);
            JoinRoomResponse response = await _peer.JoinLocomotionRoomAsync(ROOM_ID, cancellationToken).ConfigureAwait(false);
            Require(response.Result == RoomJoinResult.Success, "The network peer must join the test room.");
            return await _peer.WaitForAdmissionAsync(cancellationToken).ConfigureAwait(false);
        }

        private static bool VerifyNetworkFrame()
        {
            Require(!_timeout.IsCancellationRequested, $"Timed out waiting for remote animation. Locomotion step {_motionStep}.");
            ConnectionTestClient realClient = GetField<ConnectionTestClient>(_client, "_client");
            Require(realClient != null && !realClient.Disconnected.IsCompleted,
                "The real Unity client must remain connected.");
            if (!_peerAdmission.IsCompleted || realClient.LatestGaitSnapshot == null)
            {
                return false;
            }

            JoinAck peer = _peerAdmission.GetAwaiter().GetResult();
            Transform remoteMarker = _client.transform.Find($"Player {peer.PlayerId}");
            Transform remoteRig = remoteMarker == null ? null : remoteMarker.Find("ServerRig");
            if (remoteRig == null || !remoteMarker.gameObject.activeInHierarchy)
            {
                return false;
            }

            if (_requiresBob && _bobThigh == null)
            {
                _bobThigh = FindBobThigh(remoteRig);
                _bobStandingThighRotation = _bobThigh.localRotation;
                _standingHipHeight = _bobThigh.parent.position.y - remoteMarker.position.y;
            }

            SetField(_client, "_yawDegrees", LocalIdleAim.YawCentidegrees / 100f);
            SetField(_client, "_pitchDegrees", LocalIdleAim.PitchCentidegrees / 100f);
            double nowSeconds = EditorApplication.timeSinceStartup;
            if (_verifiedWalking)
            {
                if (_motionStep < Motions.Length)
                {
                    VerifyLiveMotion(realClient, remoteMarker, peer.PlayerId, nowSeconds);
                    return false;
                }
                if (SessionState.GetBool(LOCOMOTION_ONLY, false))
                {
                    return true;
                }
                return VerifyReplicatedFire(realClient, remoteMarker, peer.PlayerId);
            }
            if (nowSeconds >= _nextInputSeconds && (_lastSend == null || _lastSend.IsCompleted))
            {
                _lastSend?.GetAwaiter().GetResult();
                float strafe = _verifiedIdleAim ? 1f : 0f;
                AimAngles aim = _verifiedIdleAim ? PeerMovingAim : PeerIdleAim;
                _lastSend = _peer.SendLocomotionAsync(new MoveInput(_nextSequence++, strafe, 0f), aim, _timeout.Token);
                _nextInputSeconds = nowSeconds + INPUT_INTERVAL_SECONDS;
            }

            GaitPlayer gait = realClient.LatestGaitSnapshot.Players.FirstOrDefault(player => player.PlayerId == peer.PlayerId);
            if (!_verifiedIdleAim)
            {
                var peerView = _peer.LatestGaitSnapshot;
                long localId = GetField<long>(_client, "_playerId");
                GaitPlayer local = peerView?.Players.FirstOrDefault(player => player.PlayerId == localId) ?? default;
                if (!SameAim(local.Aim, LocalIdleAim) || !SameAim(gait.Aim, PeerIdleAim) ||
                    (_requiresBob && !BarrelMatches(remoteMarker, Direction(PeerIdleAim))))
                {
                    return false;
                }
                Require(!gait.IsWalking && !local.IsWalking && gait.CyclePhase == 0 && local.CyclePhase == 0,
                    "Aiming without movement input must leave both gait cycles idle.");
                Require(Vector2.Distance(new Vector2(peer.X, peer.Z), new Vector2(remoteMarker.position.x, remoteMarker.position.z)) <
                    POSITION_TOLERANCE_METERS, "Remote camera rotation must keep the player in place.");
                if (_requiresBob)
                {
                    AssertBarrel(Marker(_client, localId), GetField<Transform>(_client, "_viewCamera").forward);
                }
                _verifiedIdleAim = true;
                Debug.Log("PASS live TCP aim: two stationary players see the other player's yaw and pitch without firing.");
                return false;
            }

            if (!gait.IsWalking || !SameAim(gait.Aim, PeerMovingAim) || remoteMarker.position.x < peer.X + 0.2f)
            {
                return false;
            }
            if (_requiresBob && (!BarrelMatches(remoteMarker, Direction(PeerMovingAim)) ||
                Quaternion.Angle(_bobStandingThighRotation, _bobThigh.localRotation) < MOVING_THIGH_ANGLE_DEGREES))
            {
                return false;
            }
            Require(realClient.LatestAnimatedSnapshot == null, "The new Unity connection must receive gait and aim together.");
            Debug.Log("PASS live TCP gait and aim: a strafing Bob walks in +X while aiming toward -X and down.");
            _verifiedWalking = true;
            return !_requiresBob;
        }

        private static void VerifyLiveMotion(ConnectionTestClient observer, Transform marker, long peerId, double nowSeconds)
        {
            var motion = Motions[_motionStep];
            bool isMoving = motion.X != 0f;
            bool Matches(GaitWorldSnapshot snapshot) => snapshot != null && snapshot.Players.Any(
                p => p.PlayerId == peerId && p.Mode == motion.Mode && p.IsWalking == isMoving);

            _observerSawMode |= Matches(observer.LatestGaitSnapshot);
            _peerSawMode |= Matches(_peer.LatestGaitSnapshot);
            if (_observerSawMode && _peerSawMode && GetDisplayedClipWeight(marker, motion.ClipPrefix) > 0.7f)
            {
                float hipDrop = _standingHipHeight - (_bobThigh.parent.position.y - marker.position.y);
                if (motion.Mode == LocomotionMode.Crouch)
                {
                    Require(hipDrop > 0.12f, $"Crouched Bob's hips must visibly lower, observed {hipDrop:F3} m.");
                }
                Debug.Log($"PASS live locomotion: both clients received {motion.Mode}, moving={isMoving}. " +
                    $"Remote Bob sampled {motion.ClipPrefix}, hip drop {hipDrop:F3} m.");
                _motionStep++;
                _observerSawMode = false;
                _peerSawMode = false;
                return;
            }

            if (nowSeconds < _nextInputSeconds || (_lastSend != null && !_lastSend.IsCompleted))
            {
                return;
            }
            _lastSend?.GetAwaiter().GetResult();
            MovementButtons buttons = motion.Buttons;
            if (buttons == MovementButtons.Dash)
            {
                if (_sentDash)
                {
                    buttons = MovementButtons.None;
                }
                _sentDash = true;
            }
            var input = new MoveInput(_nextSequence++, motion.X, 0f, buttons);
            _lastSend = _peer.SendLocomotionAsync(input, PeerMovingAim, _timeout.Token);
            _nextInputSeconds = nowSeconds + INPUT_INTERVAL_SECONDS;
        }

        private static float GetDisplayedClipWeight(Transform marker, string clipPrefix)
        {
            Component gait = marker.Find("ServerRig/Root/Bob").GetComponent("ClipGaitAnimator");
            var mixer = (AnimationMixerPlayable)gait.GetType().GetField("_mixer", PRIVATE_INSTANCE).GetValue(gait);
            float weight = 0f;
            for (int index = 0; index < mixer.GetInputCount(); index++)
            {
                var clip = (AnimationClipPlayable)mixer.GetInput(index);
                if (clip.GetAnimationClip().name.StartsWith(clipPrefix, StringComparison.Ordinal))
                {
                    weight += mixer.GetInputWeight(index);
                }
            }
            return weight;
        }

        private static bool VerifyReplicatedFire(ConnectionTestClient realClient, Transform remote, long peerId)
        {
            if (_lastSend != null && !_lastSend.IsCompleted)
            {
                return false;
            }
            _lastSend?.GetAwaiter().GetResult();
            long localId = GetField<long>(_client, "_playerId");
            if (_remoteShotsSeen == 2)
            {
                if (!_sentLocalShot)
                {
                    Require(!_peer.TryReadShotFired(out _), "Joining, looking and walking must never broadcast a shot.");
                    Invoke(_client, "QueueLocalShot", Marker(_client, localId), Time.unscaledTimeAsDouble);
                    _sentLocalShot = true;
                }
                if (!_peer.TryReadShotFired(out ShotFired accepted))
                {
                    return false;
                }
                Require(accepted.PlayerId == localId, "The observer must receive the local click exactly from its shooter.");
                Debug.Log("PASS live TCP fire: two repeated peer shots kicked and recovered. A local click was visible to the observer.");
                return true;
            }

            GaitPlayer gait = realClient.LatestGaitSnapshot.Players.First(player => player.PlayerId == peerId);
            if (gait.IsWalking)
            {
                return false;
            }
            Vector3 aim = Direction(PeerMovingAim);
            float recoil = Vector3.Angle(FindMuzzle(remote).forward, aim);
            if (!_sentRemoteShot)
            {
                if (recoil > ANGLE_TOLERANCE_DEGREES)
                {
                    return false;
                }
                var ray = new CameraRay(System.Numerics.Vector3.Zero,
                    new System.Numerics.Vector3(aim.x, aim.y, aim.z));
                _lastSend = _peer.SendRayAsync(ray, _timeout.Token);
                _sentRemoteShot = true;
                return false;
            }
            _receivedShotResult |= _peer.TryReadRaycastResult(out _);
            _sawRemoteKick |= recoil > 2f;
            if (_receivedShotResult && _sawRemoteKick && recoil < ANGLE_TOLERANCE_DEGREES)
            {
                _remoteShotsSeen++;
                _sentRemoteShot = false;
                _sawRemoteKick = false;
                _receivedShotResult = false;
            }
            return false;
        }

        private static bool SameAim(AimAngles actual, AimAngles expected)
        {
            return actual.YawCentidegrees == expected.YawCentidegrees &&
                actual.PitchCentidegrees == expected.PitchCentidegrees;
        }

        private static Vector3 Direction(AimAngles aim)
        {
            return Quaternion.Euler(aim.PitchCentidegrees / 100f, aim.YawCentidegrees / 100f, 0f) * Vector3.forward;
        }

        private static bool BarrelMatches(Transform marker, Vector3 direction)
        {
            return Vector3.Angle(FindMuzzle(marker).forward, direction) <= ANGLE_TOLERANCE_DEGREES;
        }

        private static Transform FindMuzzle(Transform marker)
        {
            return marker.GetComponentsInChildren<Transform>().Single(t => t.name == "Muzzle");
        }

        private static void AssertBarrel(Transform marker, Vector3 direction)
        {
            Require(BarrelMatches(marker, direction), "The visible weapon must be parallel to the camera aim direction.");
        }

        private static Transform FindBobThigh(Transform rig)
        {
            Transform bob = rig.Find("Root/Bob");
            Require(bob != null && bob.gameObject.activeInHierarchy, "The installed Bob model must be visible under ServerRig/Root.");
            foreach (SkinnedMeshRenderer renderer in bob.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!renderer.enabled || renderer.forceRenderingOff || renderer.sharedMesh == null ||
                    renderer.sharedMesh.vertexCount == 0)
                {
                    continue;
                }

                Transform thigh = Array.Find(renderer.bones,
                    bone => bone != null && bone.name.EndsWith("LeftUpLeg", StringComparison.Ordinal));
                if (thigh != null)
                {
                    return thigh;
                }
            }

            throw new InvalidOperationException("Bob must have a visible skinned mesh bound to a left thigh bone.");
        }

        private static void VerifyAtriumWall(SyncTestClient client)
        {
            Invoke(client, "SelectMap", GameMaps.ATRIUM, 0u);
            Transform wall = client.transform.Find("Atrium/CoverTall_NE");
            Bounds wallBounds = wall.GetComponent<MeshCollider>().bounds;
            float nearFace = wallBounds.min.x;
            SetField(client, "_playerId", LOCAL_ID);
            SetField(client, "_usesServerAnimation", true);
            SetField(client, "_yawDegrees", 90f);
            SetField(client, "_pitchDegrees", 0f);
            var close = new Vector3(nearFace - 0.42f, 0f, 3f);
            Apply(client, 60, 2_000_000, 20.0, close, null, 9_000, false, 0);
            Apply(client, 63, 2_100_000, 20.1, close, null, 9_000, false, 0);
            var actions = GetField<System.Collections.ICollection>(client, "_actions");
            for (int frame = 0; frame < 4; frame++)
            {
                double now = 20.2 + frame * INPUT_INTERVAL_SECONDS;
                Render(client, now);
                Transform marker = Marker(client, LOCAL_ID);
                Transform muzzle = FindMuzzle(marker);
                var rifleMeshes = muzzle.parent.GetComponentsInChildren<MeshRenderer>(true);
                Require(muzzle.position.x < nearFace && rifleMeshes.Length > 0 &&
                    rifleMeshes.All(mesh => !mesh.bounds.Intersects(wallBounds)),
                    "The full rifle, including its stock and barrel, must remain clear of the Atrium wall.");
                Invoke(client, "QueueLocalShot", marker, now);
                Require(actions.Count == 0 && !GetField<Dictionary<long, double>>(client, "_shotStarts").ContainsKey(LOCAL_ID) &&
                    !client.GetComponentsInChildren<LineRenderer>().Any(line => line.name == "BulletTrail" && line.enabled),
                    "A held cover pose must block the request, recoil and tracer on every frame.");
            }
            var clear = close + Vector3.left;
            Apply(client, 66, 2_200_000, 20.2, clear, null, 9_000, false, 0);
            Render(client, 20.5);
            Transform clearMarker = Marker(client, LOCAL_ID);
            Require(Vector3.Dot(FindMuzzle(clearMarker).forward, Vector3.right) > 0.99f,
                "Stepping back must restore the normal aim pose.");
            Invoke(client, "QueueLocalShot", clearMarker, 20.5);
            Require(actions.Count == 1, "Clearing the wall must allow the next shot.");
        }

        private static void VerifyDelayedShot(SyncTestClient client, Transform marker, double nextRenderSeconds)
        {
            Transform muzzle = FindMuzzle(marker);
            Vector3 clickPosition = muzzle.position;
            Vector3 view = GetField<Transform>(client, "_viewCamera").forward;
            AssertBarrel(marker, view);
            const double CLICK_SECONDS = 10.15;
            Invoke(client, "QueueLocalShot", marker, CLICK_SECONDS);
            LineRenderer trail = client.transform.Find("BulletTrail").GetComponent<LineRenderer>();
            Vector3 tracerEnd = trail.GetPosition(1);
            Require(trail.enabled && Vector3.Distance(trail.GetPosition(0), clickPosition) < POSITION_TOLERANCE_METERS &&
                Vector3.Distance(clickPosition, tracerEnd) > POSITION_TOLERANCE_METERS,
                "A local click must draw the complete visible ray from the captured muzzle before a reply.");
            object shotFeedback = GetField<object>(client, "_feedback");
            MethodInfo tickEffects = shotFeedback.GetType().GetMethod("Update");
            tickEffects.Invoke(shotFeedback, new object[] { (float)CLICK_SECONDS + 0.035f });
            Require(trail.enabled && trail.GetPosition(0) == clickPosition && trail.GetPosition(1) == tracerEnd,
                "The hitscan trace must fade in place without moving its leading or trailing endpoint.");
            var queue = (System.Collections.IEnumerable)GetField<object>(client, "_actions");
            object shot = queue.Cast<object>().Single();
            var request = (CameraRay)shot.GetType().GetField("Request").GetValue(shot);
            byte[] packet = ActionCodec.EncodeRay(request);
            Require((MessageType)packet[2] == MessageType.RenderedMuzzleRay, "Bob must send the captured muzzle.");
            CameraRay decoded = ActionCodec.DecodeRay(MessageType.RenderedMuzzleRay, packet.Skip(PacketCodec.HEADER_SIZE).ToArray());
            Require(decoded.MuzzleOffset.HasValue, "The muzzle offset must survive the protocol round trip.");
            var offset = decoded.MuzzleOffset.Value;
            Vector3 wireMuzzle = marker.position + new Vector3(offset.X, offset.Y, offset.Z);
            Require(Vector3.Distance(wireMuzzle, muzzle.position) <= 0.001f &&
                Vector3.Distance(wireMuzzle, trail.GetPosition(0)) <= 0.001f,
                "On the firing frame the rendered barrel, tracer and transmitted muzzle must coincide.");
            var rayDirection = new Vector3(request.Direction.X, request.Direction.Y, request.Direction.Z);
            Require(Vector3.Angle(rayDirection, view) < ANGLE_TOLERANCE_DEGREES,
                "Recoil must leave the click-time camera ray intact.");
            ShooterAimSceneCheck.VerifyClipAt(marker.Find("ServerRig"), "ShooterWalk", 0f);
            Transform[] bones = marker.GetComponentsInChildren<Transform>();
            Transform upperArm = bones.Single(t => t.name.EndsWith("RightArm", StringComparison.Ordinal));
            Quaternion kickRotation = upperArm.rotation;
            Render(client, CLICK_SECONDS + 0.04);
            float firstKick = Vector3.Angle(muzzle.forward, view);
            Require(firstKick > 2f && Quaternion.Angle(kickRotation, upperArm.rotation) > 0.2f,
                "The shoulder and the held rifle must animate together after the click.");
            foreach (string side in new[] { "Right", "Left" })
            {
                Transform wrist = bones.Single(t => t.name.EndsWith(side + "Hand", StringComparison.Ordinal));
                Transform knuckle = bones.Single(t => t.name.EndsWith(side + "HandIndex1", StringComparison.Ordinal));
                Transform socket = bones.Single(t => t.name == (side == "Right" ? "Grip" : "SupportHand"));
                Require(Vector3.Distance(Vector3.Lerp(wrist.position, knuckle.position, 0.72f), socket.position) < 0.01f,
                    $"{side} palm must stay on its rifle socket during recoil.");
            }
            Render(client, CLICK_SECONDS + 0.18);
            Invoke(client, "QueueLocalShot", marker, CLICK_SECONDS + 0.18);
            Render(client, CLICK_SECONDS + 0.22);
            Require(Vector3.Angle(muzzle.forward, view) > firstKick * 0.8f && queue.Cast<object>().Count() == 2,
                "A second click during recovery must restart the kick and enqueue a second ray.");
            Render(client, nextRenderSeconds);
            AssertBarrel(marker, view);
            Require(Vector3.Distance(muzzle.position, clickPosition) > POSITION_TOLERANCE_METERS,
                "The player must have moved before the raycast response.");
            tickEffects.Invoke(shotFeedback, new object[] { (float)nextRenderSeconds });
            Require(!trail.enabled, "The old trace must have expired while the reply was delayed.");
            VerifyHitFeedback(client, shot);
            Require(!client.GetComponentsInChildren<LineRenderer>().Any(line => line.name == "BulletTrail" && line.enabled),
                "Confirmed hits must not replay a delayed muzzle trace.");
            Debug.Log($"PASS local fire: rendered and transmitted muzzle coincide, followed by recoil, a second click and return to aim. Sample kick {firstKick:F2}°.");
        }

        private static void VerifyHitFeedback(SyncTestClient client, object shot)
        {
            GameObject hud = GetField<GameObject>(client, "_aimHud");
            hud.SetActive(true);
            Transform marker = hud.transform.Find("CombatFeedback/HitMarker");
            Require(marker != null && !marker.gameObject.activeSelf, "Firing alone must leave the hit marker hidden.");
            object sent = GetField<object>(client, "_sentShots");
            MethodInfo enqueue = sent.GetType().GetMethod("Enqueue");
            void Receive(string report)
            {
                enqueue.Invoke(sent, new[] { shot });
                Invoke(client, "ApplyShotResult", report);
            }

            const string PLAYER = "Raycast hit player 8 at (0.00, 1.20, 3.00), 3.00 m";
            object worldFeedback = GetField<object>(client, "_feedback");
            worldFeedback.GetType().GetMethod("Clear").Invoke(worldFeedback, null);
            MeshRenderer[] ActiveImpacts() => client.GetComponentsInChildren<MeshRenderer>()
                .Where(renderer => renderer.name == "BulletImpact" && renderer.enabled).ToArray();
            Invoke(client, "ApplyShotResult", PLAYER + " [Head]");
            Receive("Raycast miss");
            Receive("Raycast rejected: muzzle obstructed");
            Require(ActiveImpacts().Length == 0, "Unpaired, missed and obstructed shots must not burst.");
            Receive("Raycast hit terrain at (0.00, 0.00, 3.00), 3.00 m");
            MeshRenderer terrainImpact = ActiveImpacts().Single();
            Require(terrainImpact.GetComponent<MeshFilter>().sharedMesh.vertexCount > 12,
                "A confirmed terrain hit must draw the three-dimensional impact mesh.");
            Receive(PLAYER + " [Protected]");
            Require(!marker.gameObject.activeSelf, "Unpaired results, terrain, protected targets and misses must leave the marker hidden.");
            Receive(PLAYER + " [Body]");
            Image[] strokes = marker.GetComponentsInChildren<Image>();
            Require(marker.gameObject.activeInHierarchy && strokes.Length == 4 && strokes.All(s => s.color == Color.white),
                "A confirmed body hit must display four white strokes.");
            Receive(PLAYER + " [Head]");
            Require(ActiveImpacts().Length == 4, "Closely spaced confirmed hits must keep their individual bursts.");
            worldFeedback.GetType().GetMethod("Update").Invoke(worldFeedback, new object[] { Time.unscaledTime + 1f });
            Require(ActiveImpacts().Length == 0, "The fragments must disappear when their lifetime ends.");
            Require(strokes.All(s => s.color.r > 0.9f && s.color.g < 0.5f && s.color.b < 0.5f),
                "A head hit immediately after a body hit must switch the marker to red.");

            object feedback = GetField<object>(client, "_hitFeedback");
            AudioClip Clip(string field) => (AudioClip)feedback.GetType().GetField(field, PRIVATE_INSTANCE).GetValue(feedback);
            float bodyHz = EstimatePitch(Clip("_bodyTick"));
            Require(bodyHz > 0f && EstimatePitch(Clip("_headTick")) > bodyHz,
                "The generated head tick must be audibly higher than the body tick.");
            feedback.GetType().GetMethod("Update").Invoke(feedback, new object[] { Time.unscaledTime + 1f });
            Require(!marker.gameObject.activeSelf, "The confirmed hit marker must expire.");
            hud.SetActive(false);
            Debug.Log("PASS confirmed hit feedback: body/head colors, distinct tick pitches, marker expiry, terrain and miss.");
        }

        private static float EstimatePitch(AudioClip clip)
        {
            var samples = new float[clip.samples];
            Require(clip.GetData(samples, 0), "The generated tick must have readable PCM samples.");
            int risingCrossings = 0;
            for (int i = 1; i < samples.Length; i++)
            {
                if (samples[i - 1] < 0f && samples[i] >= 0f)
                {
                    risingCrossings++;
                }
            }
            return risingCrossings / clip.length;
        }

        private static void VerifyLateRemoteShots(SyncTestClient client, Transform remote)
        {
            const double ARRIVAL_SECONDS = 10.9;
            Transform muzzle = FindMuzzle(remote);
            Vector3 rest = muzzle.forward;
            // The captured clock is server + 9s, plus a 100ms render delay. Both events
            // therefore arrive after their original recoil would already have finished.
            Invoke(client, "QueueRemoteShot", new ShotFired(REMOTE_ID, 1_400_000), ARRIVAL_SECONDS);
            Invoke(client, "QueueRemoteShot", new ShotFired(REMOTE_ID, 1_450_000), ARRIVAL_SECONDS);
            Render(client, ARRIVAL_SECONDS);
            Require(Vector3.Angle(rest, muzzle.forward) > 1f, "An overdue live shot must still be shown on arrival.");
            Require(client.GetComponentsInChildren<LineRenderer>().Any(line => line.name == "BulletTrail" && line.enabled &&
                Vector3.Distance(line.GetPosition(0), muzzle.position) < POSITION_TOLERANCE_METERS),
                "A remote event must draw a directional trace from the muzzle of the visible pose.");
            Render(client, ARRIVAL_SECONDS + 0.035);
            float firstPeak = Vector3.Angle(rest, muzzle.forward);
            Render(client, ARRIVAL_SECONDS + 0.081);
            float secondStart = Vector3.Angle(rest, muzzle.forward);
            Render(client, ARRIVAL_SECONDS + 0.12);
            float secondPeak = Vector3.Angle(rest, muzzle.forward);
            Require(firstPeak > 5f && secondStart < firstPeak - 2f && secondPeak > secondStart + 2f,
                $"A batch must play both shots, measured {firstPeak:F2}°, {secondStart:F2}°, {secondPeak:F2}°.");
            Render(client, ARRIVAL_SECONDS + 0.40);
            AssertBarrel(remote, rest);
            Debug.Log("PASS remote fire: both delayed events kicked on a stalled snapshot timeline, then recovered.");
        }

        private static void Finish(int result)
        {
            SessionState.SetBool(RUNNING, false);
            _timeout?.Cancel();
            _peer?.Dispose();
            _timeout?.Dispose();
            _client?.Disconnect();
            EditorApplication.Exit(result);
        }

        private static Transform Marker(SyncTestClient client, long id)
        {
            var markers = GetField<Dictionary<long, Transform>>(client, "_markers");
            Require(markers.TryGetValue(id, out Transform marker), "Missing player marker " + id);
            return marker;
        }

        private static void Render(SyncTestClient client, double nowSeconds)
        {
            Invoke(client, "RenderWorld", nowSeconds);
        }

        private static void Invoke(SyncTestClient client, string name, params object[] arguments)
        {
            typeof(SyncTestClient).GetMethod(name, PRIVATE_INSTANCE).Invoke(client, arguments);
        }

        private static T GetField<T>(SyncTestClient client, string name)
        {
            return (T)typeof(SyncTestClient).GetField(name, PRIVATE_INSTANCE).GetValue(client);
        }

        private static void SetField(SyncTestClient client, string name, object value)
        {
            typeof(SyncTestClient).GetField(name, PRIVATE_INSTANCE).SetValue(client, value);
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

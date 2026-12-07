using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;
using DeathWish.MockClient.Core;
using DeathWish.Protocol;
using UnityEngine;
using UnityEngine.UI;

namespace DeathWish.Client
{
    public sealed partial class SyncTestClient : MonoBehaviour
    {
        private const float INPUT_INTERVAL_SECONDS = 1f / 30f;
        private const float LOOK_SENSITIVITY = 2f;
        private const float DEGREES_PER_TURN = 360f;
        private const float CENTIDEGREES_PER_DEGREE = 100f;
        private const float POSITION_LABEL_HEIGHT_METERS = 0.70f;
        private const float DEFAULT_PITCH_DEGREES = 8f;
        private const float MIN_PITCH_DEGREES = -65f;
        private const float MAX_PITCH_DEGREES = 75f;
        private const float CAMERA_CLEARANCE_METERS = 0.2f;
        private const float FIRST_PERSON_EYE_HEIGHT_METERS = 1.62f;
        private const float FIRST_PERSON_NEAR_CLIP_METERS = 0.025f;
        private const float STANDING_BODY_HALF_HEIGHT_METERS = 0.9f;
        private const float ZOOM_FOV_FACTOR = 0.6f;
        private const float ZOOM_TRANSITION_DEGREES_PER_SECOND = 180f;
        private static readonly Vector3 TrailOriginLocalMeters = new Vector3(0.25f, 1.24f, 0.36f);
        private const string SHOULDER_PREF = "DeathWish.Camera.LeftShoulder";
        private const float FLOOR_SIZE_METERS = 100f;
        private const int MSAA_SAMPLES = 4;
        // Horizontal position of the sun in SkyPanorama.jpg; the sky is turned so it sits behind the key light.
        private const float SKY_PANORAMA_SUN_U = 0.381f;
        private const float LAB_WALL_OFFSET_METERS = 54f;
        private const float LAB_WALL_HEIGHT_METERS = 12f;
        private static readonly Color LocalAccent = new Color32(18, 78, 218, 255);
        private static readonly Color RemoteAccent = new Color32(255, 196, 24, 255);
        // Valve-style developer textures: each 512 px tile covers 4 m. Map faces get world-projected UVs
        // and a texture by surface type: walls, flat floors, and walkable slopes.
        private const float TEXTURE_TILE_METERS = 4f;
        private const float SURFACE_SMOOTHNESS = 0.12f;
        // Same threshold as the server's PlayerPhysicsSimulation.MIN_SUPPORT_NORMAL_Y.
        private const float MIN_WALKABLE_NORMAL_Y = 0.6f;
        private const float MIN_FLAT_NORMAL_Y = 0.98f;
        private const int WALL_SUBMESH = 0;
        private const int FLOOR_SUBMESH = 1;
        private const int SLOPE_SUBMESH = 2;
        private const float SHADOW_DISTANCE_METERS = 80f;
        private const float FOG_DENSITY_PER_METER = 0.004f;
        private static readonly Color FogColor = new Color32(189, 214, 242, 255);
        private const double SNAPSHOT_BLEND_SECONDS = 0.1;
        private const int TIMEOUT_SECONDS = 5;
        private const int MAX_PORT = 65535;
        private static int PRACTICE_PORT => ServerConnectionSettings.PracticePort;
        private const int PRACTICE_ROOM_ID = 2;

        [SerializeField] private InputField _hostInput = null;
        [SerializeField] private InputField _portInput = null;
        [SerializeField] private InputField _roomInput = null;
        [SerializeField] private Button _connectButton = null;
        [SerializeField] private Button _captureButton = null;
        [SerializeField] private Button _disconnectButton = null;
        [SerializeField] private Text _statusText = null;
        [SerializeField] private Text _sessionText = null;
        [SerializeField] private Text _positionText = null;
        [SerializeField] private Text _inputText = null;
        [SerializeField] private GameObject _connectionPanel = null;
        [SerializeField] private bool _useMatchMenu = false;
        [SerializeField] private GameObject _aimHud = null;
        [SerializeField] private Text _shoulderLabel = null;
        [SerializeField] private Text _aimResult = null;
        [SerializeField] private ShoulderCameraSettings _shoulderCamera = new ShoulderCameraSettings();
        [SerializeField] private bool _showRaycastGizmos = true;
        [SerializeField, Tooltip("Show the latest server position (magenta circle) and the interpolated client position (cyan diamond).")]
        private bool _showPositionGizmos = true;
        [SerializeField, Tooltip("Animate Bob from the server locomotion and aim. Disable to display simple player bodies.")]
        private bool _useServerAnimation = true;

        private readonly Dictionary<long, Vector3> _positions = new Dictionary<long, Vector3>();
        private readonly Dictionary<long, Vector3> _blendStarts = new Dictionary<long, Vector3>();
        private double _blendStartSeconds;
        private bool _hasSnapshot;
        private ShotViewTime? _renderedShotTime;
        private float _renderedLocalCrouchDropMeters;
        private readonly RifleCoverQuery _rifleCover = new RifleCoverQuery();
        private bool _localRifleBlocked;
        private readonly Dictionary<long, Transform> _markers = new Dictionary<long, Transform>();
        private readonly Dictionary<long, PositionGizmos> _positionGizmos = new Dictionary<long, PositionGizmos>();
        private readonly Dictionary<long, ServerCharacterView> _serverCharacters = new Dictionary<long, ServerCharacterView>();
        private readonly ServerAnimationTimeline _animationTimeline = new ServerAnimationTimeline();
        private readonly List<long> _departedPlayers = new List<long>();
        private Transform _viewCamera;
        private Camera _sceneCamera;
        private float _defaultFieldOfViewDegrees;
        private float _defaultNearClipMeters;
        private bool _isFirstPerson;
        private bool _isLeftShoulder;
        private GameObject _flatMap;
        private readonly Dictionary<byte, LoadedMap> _maps = new Dictionary<byte, LoadedMap>();
        private readonly List<Mesh> _labMeshes = new List<Mesh>();
        private Mesh _playerMesh;
        private Mesh _boxMesh;
        private Material[] _mapMaterials;
        private Material _floorMaterial;
        private Material _wallMaterial;
        private Material _cautionMaterial;
        private Shader _worldShader;
        private Material _skyMaterial;
        private readonly Dictionary<CharacterId, Material> _characterMaterials = new Dictionary<CharacterId, Material>();
        private Material _localMaterial;
        private Material _remoteMaterial;
        private Material _positionGizmoMaterial;
        private ConnectionTestClient _client;
        private CancellationTokenSource _cancellation;
        private string _status = "PhysicsLab preview | Disconnected";
        private string _latestRayResult = string.Empty;
        private long _playerId;
        private readonly Dictionary<long, GaitPlayer> _combatPlayers = new Dictionary<long, GaitPlayer>();
        private long _lastTick;
        private uint _sequence;
        private float _yawDegrees;
        private float _pitchDegrees = DEFAULT_PITCH_DEGREES;
        private float _nextInputSeconds;
        private bool _isConnecting;
        private bool _isSending;
        private bool _usesServerAnimation;
        private (MoveInput Input, AimAngles Aim)? _pendingDash;
        private int _captureFrame;
        private const int MAX_BUFFERED_ACTIONS = 16;
        private readonly Queue<ClientShot?> _actions = new Queue<ClientShot?>();
        private readonly Queue<ClientShot> _sentShots = new Queue<ClientShot>();
        private ulong _nextLocalTraceId;
        // At most the visible room capacity times four pending shots across a render-delay window.
        private const int MAX_PENDING_VISUAL_SHOTS = 4096;
        private const double MAX_SHOT_WAIT_SECONDS = 0.5;
        private const double CATCH_UP_SHOT_INTERVAL_SECONDS = 0.08;
        private readonly Queue<(ShotFired Shot, double ReceivedAtSeconds)> _pendingVisualShots =
            new Queue<(ShotFired, double)>();
        private readonly Dictionary<long, double> _shotStarts = new Dictionary<long, double>();
        private readonly HashSet<long> _deferredShooters = new HashSet<long>();
        private readonly HashSet<long> _firingThisFrame = new HashSet<long>();
        private RaycastFeedback _feedback;
        private CrosshairHitFeedback _hitFeedback;
        private DamageScreenFeedback _damageScreen;
        private CombatAudio _worldAudio;
        private DamageTaken? _nextDamage;
        private bool _hasFocus;
        private bool _wantsCapture;
        private bool _isConfigured;
        private bool _isPracticeLaunch;
        private int _generation;

        public ushort LocalMaxHealth { get; private set; } = GaitPlayer.MAX_HEALTH;
        public ushort LocalHealth { get; private set; } = GaitPlayer.MAX_HEALTH;
        public event Action<ushort> LocalHealthChanged;
        public CombatScore LocalScore { get; private set; }
        public event Action<CombatScore> LocalScoreChanged;
        private bool _teamMode;
        public TeamMatchState TeamMatch => _playerId > 0 ? _client?.LatestTeamMatch : null;
        public MatchTeam LocalTeam => TeamMatch?.TeamOf(_playerId) ?? MatchTeam.None;
        private bool CanPlay => !_teamMode || TeamMatch?.Phase == MatchPhase.Playing;

        /// <summary>Projects a living remote player's nameplate on the Unity main thread.</summary>
        /// <summary>Reads the latest confirmed roster on Unity's main thread.</summary>
        public string GetMatchOverview()
        {
            var text = new System.Text.StringBuilder();
            TeamMatchState state = TeamMatch;
            text.AppendLine(state == null ? "MATCH STATUS" : $"BLUE {state.BlueScore}   —   {state.RedScore} RED");
            if (state != null)
            {
                int seconds = Math.Max(0, (int)Math.Ceiling((state.DeadlineMicroseconds - state.NowMicroseconds) / 1_000_000d));
                text.AppendLine($"{state.Phase}    {seconds / 60}:{seconds % 60:00}");
            }
            text.AppendLine();
            foreach (var player in _combatPlayers.Values)
            {
                if (!_positions.ContainsKey(player.PlayerId))
                {
                    continue;
                }
                string team = state == null ? "PLAYER" : state.TeamOf(player.PlayerId).ToString().ToUpperInvariant();
                string self = player.PlayerId == _playerId ? "  (YOU)" : "";
                text.AppendLine($"{team}  #{player.PlayerId}  {player.Character}{self}    {player.Health}/{player.MaxHealth} HP");
            }
            text.AppendLine();
            text.Append($"YOUR K / D / A    {LocalScore.Kills} / {LocalScore.Deaths} / {LocalScore.Assists}");
            return text.ToString();
        }

        public bool TryGetTeamLabel(long id, out Vector3 screen)
        {
            screen = Vector3.zero;
            if (id <= 0 || id == _playerId || _sceneCamera == null || !_markers.TryGetValue(id, out Transform marker) ||
                !marker.gameObject.activeInHierarchy || !_combatPlayers.TryGetValue(id, out var gait) || gait.Health == 0)
            {
                return false;
            }
            Vector3 point = marker.position + Vector3.up * 2.1f;
            screen = _sceneCamera.WorldToScreenPoint(point);
            return screen.z > 0 && _sceneCamera.pixelRect.Contains(screen) &&
                !Physics.Linecast(_sceneCamera.transform.position, point, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        }

        public bool IsMatchReady => _playerId != 0;
        public bool IsMatchPending => _isConnecting;
        public string MatchStatus => _status;

        private void SetLocalScore(CombatScore score)
        {
            if (LocalScore.Kills == score.Kills && LocalScore.Deaths == score.Deaths && LocalScore.Assists == score.Assists)
            {
                return;
            }
            LocalScore = score;
            LocalScoreChanged?.Invoke(score);
            if (_isPracticeLaunch && _playerId != 0)
            {
                Debug.Log($"FFA score | K {score.Kills} D {score.Deaths} A {score.Assists}");
            }
        }

        private void SetLocalHealth(ushort health, ushort maximum = GaitPlayer.MAX_HEALTH)
        {
            _damageScreen?.SetHealth(health, maximum);
            if (LocalHealth == health && LocalMaxHealth == maximum)
            {
                return;
            }
            LocalMaxHealth = maximum;
            LocalHealth = health;
            LocalHealthChanged?.Invoke(health);
        }

        private void Awake()
        {
            _isPracticeLaunch = Array.IndexOf(Environment.GetCommandLineArgs(), "-practice-ffa") >= 0;
            _isConfigured = _useMatchMenu ? _aimHud != null : _hostInput != null && _portInput != null && _roomInput != null &&
                _connectButton != null && _captureButton != null && _disconnectButton != null &&
                _statusText != null && _sessionText != null && _positionText != null && _inputText != null;
            if (!_isConfigured)
            {
                Debug.LogError("SyncTestScene is missing Canvas references. Open the supplied scene and check SyncTestClient in the Inspector.");
                enabled = false;
                return;
            }

            _isLeftShoulder = PlayerPrefs.GetInt(SHOULDER_PREF, 0) != 0;
            _isFirstPerson = PlayerPrefs.GetInt(ShoulderCameraSettings.FIRST_PERSON_PREF, 0) == 1;
            _shoulderCamera.Initialize();
            UpdateShoulderLabel();
            Shader feedbackShader = Resources.Load<Shader>("ShotFeedback");
            if (feedbackShader != null && feedbackShader.isSupported)
            {
                _feedback = new RaycastFeedback(transform, feedbackShader);
                _positionGizmoMaterial = new Material(feedbackShader);
            }
            _sceneCamera = Camera.main;
            if (_sceneCamera != null)
            {
                _defaultFieldOfViewDegrees = _sceneCamera.fieldOfView;
                _defaultNearClipMeters = _sceneCamera.nearClipPlane;
                if (FindAnyObjectByType<AudioListener>() == null)
                {
                    _sceneCamera.gameObject.AddComponent<AudioListener>();
                }
                _worldAudio = new CombatAudio(transform);
            }
            if (_aimHud != null)
            {
                _hitFeedback = _aimHud.GetComponentInChildren<CrosshairHitFeedback>(true);
                if (_hitFeedback == null)
                {
                    // Older installed test scenes predate the authored feedback prefab.
                    var feedback = Resources.Load<GameObject>("CombatFeedback");
                    var instance = Instantiate(feedback, _aimHud.transform, false);
                    instance.name = feedback.name;
                    instance.transform.SetAsFirstSibling();
                    _hitFeedback = instance.GetComponent<CrosshairHitFeedback>();
                }
                _damageScreen = _hitFeedback.GetComponent<DamageScreenFeedback>();
            }
            Shader shader = Resources.Load<Shader>("SyncTestWorld");
            var characterMatte = Resources.Load<Material>("CharacterMatte");
            Mesh floorMesh = Resources.GetBuiltinResource<Mesh>("Plane.fbx");
            _playerMesh = Resources.GetBuiltinResource<Mesh>("Capsule.fbx");
            _boxMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            if (_sceneCamera != null && shader != null && shader.isSupported && characterMatte != null && floorMesh != null &&
                _playerMesh != null && _boxMesh != null)
            {
                _viewCamera = _sceneCamera.transform;
                CreateWorldView(shader, characterMatte, floorMesh);
                Light sun = EnsurePreviewLighting();
                ApplyGraphics(sun);
                SelectMap(GameMaps.PHYSICS_LAB, 0);
            }
            else
            {
                Debug.LogWarning("Third-person view needs a MainCamera, built-in meshes, SyncTestWorld shader and CharacterMatte material.");
            }

            Application.runInBackground = true;
            _hasFocus = Application.isFocused;
            RefreshView();
        }

        private void Start()
        {
            if (_isConfigured && !_useMatchMenu)
            {
                _hostInput.text = ServerConnectionSettings.Host;
                _portInput.text = ServerConnectionSettings.Port.ToString(CultureInfo.InvariantCulture);
            }
            if (!_useMatchMenu && _isConfigured && _isPracticeLaunch)
            {
                _hostInput.text = ServerConnectionSettings.Host;
                _portInput.text = PRACTICE_PORT.ToString(CultureInfo.InvariantCulture);
                _roomInput.text = PRACTICE_ROOM_ID.ToString(CultureInfo.InvariantCulture);
                Connect();
            }
        }

        /// <summary>Called by the scene's Connect button on Unity's main thread.</summary>
        public void Connect()
        {
            if (_useMatchMenu || !_isConfigured || !isActiveAndEnabled || _client != null || _isConnecting)
            {
                return;
            }

            string host = _hostInput.text.Trim();
            if (host.Length == 0 || !int.TryParse(_portInput.text, out int port) || port < 1 || port > MAX_PORT ||
                !int.TryParse(_roomInput.text, out int room) || room <= 0)
            {
                _status = "Enter a host, port (1-65535), and positive room ID.";
                RefreshView();
                return;
            }
            _ = ConnectAsync(host, port, room, port == PRACTICE_PORT && room == PRACTICE_ROOM_ID);
        }

        /// <summary>Begins one menu-requested match on the Unity main thread.</summary>
        public void BeginMatch(string host, int port, CharacterId character = CharacterId.Bob, bool teamMode = false)
        {
            if (!_isConfigured || !isActiveAndEnabled || _client != null || _isConnecting)
            {
                return;
            }
            if (_isPracticeLaunch && !teamMode)
            {
                host = ServerConnectionSettings.Host;
                port = PRACTICE_PORT;
            }
            if (string.IsNullOrWhiteSpace(host) || port < 1 || port > MAX_PORT)
            {
                _status = "서버 주소와 포트(1–65535)를 확인해 주세요.";
                return;
            }
            _teamMode = teamMode;
            int room = _teamMode ? JoinRoomRequest.TEAM_ROOM_ID :
                _isPracticeLaunch ? PRACTICE_ROOM_ID : JoinRoomRequest.AUTO_ROOM_ID;
            _ = ConnectAsync(host.Trim(), port, room, true, character);
        }

        private async Task ConnectAsync(string host, int port, int room, bool requestScores, CharacterId? character = null)
        {
            _isConnecting = true;
            int generation = ++_generation;
            _cancellation = new CancellationTokenSource();
            var client = new ConnectionTestClient();
            _client = client;
            _status = "Connecting...";
            bool useServerAnimation = _useServerAnimation;
            RefreshView();
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(TIMEOUT_SECONDS));
                    await client.ConnectAsync(host, port, timeout.Token);
                    JoinRoomResponse response = character.HasValue
                        ? await client.JoinCharacterRoomAsync(room, character.Value, timeout.Token)
                        : requestScores
                        ? await client.JoinScoredCombatRoomAsync(room, timeout.Token)
                        : await client.JoinCombatFeedbackRoomAsync(room, timeout.Token);
                    if (response.Result != RoomJoinResult.Success)
                    {
                        if (response.Result == RoomJoinResult.RoomFull)
                        {
                            throw new InvalidOperationException("입장할 수 있는 빈자리가 없습니다. 잠시 후 다시 시도해 주세요.");
                        }
                        throw new InvalidOperationException("Join failed: " + response.Result);
                    }

                    JoinAck ack = await client.WaitForAdmissionAsync(timeout.Token);
                    if (generation != _generation)
                    {
                        return;
                    }
                    bool isMapCurrent = SelectMap(ack.MapId, ack.MapChecksum);
                    _usesServerAnimation = useServerAnimation;
                    _playerId = ack.PlayerId;
                    _lastTick = ack.ServerTick;
                    _positions[_playerId] = new Vector3(ack.X, ack.Y, ack.Z);
                    _status = "Connected | " + (ack.MapId == GameMaps.FLAT ? "Flat map" : GameMaps.GetDisplayName(ack.MapId)) +
                        (isMapCurrent ? string.Empty : " | Map differs from the server; rerun Install.ps1");
                    if (_isPracticeLaunch)
                    {
                        Debug.Log($"FFA joined | room {room} | player {_playerId} | {GameMaps.GetDisplayName(ack.MapId)}");
                    }
                }
            }
            catch (Exception error)
            {
                if (generation == _generation)
                {
                    Disconnect();
                    _status = error.Message;
                    RefreshView();
                }
            }
            finally
            {
                if (generation == _generation)
                {
                    _isConnecting = false;
                    RefreshView();
                }
            }
        }

        private void Update()
        {
            if (_client == null)
            {
                return;
            }
            if (_client.Disconnected.IsCompleted)
            {
                string reason = _client.DisconnectError?.Message ?? "Server closed connection.";
                Disconnect();
                _status = reason;
                RefreshView();
                return;
            }
            if (_playerId == 0)
            {
                return;
            }

            if (!_useMatchMenu && Input.GetKeyDown(KeyCode.Escape))
            {
                ReleaseInput();
            }
            ReadSnapshot(Time.unscaledTimeAsDouble);
            SetLocalScore(_client.LatestCombatScore);
            ReadDamageEvents(Time.unscaledTime);
            bool canControl = CanPlay && LocalHealth > 0 && _hasFocus && Cursor.lockState == CursorLockMode.Locked;
            if (canControl)
            {
                if (Input.GetKeyDown(KeyCode.C))
                {
                    TogglePerspective();
                }
                if (Input.GetKeyDown(KeyCode.V))
                {
                    SwapShoulder();
                }
                _yawDegrees = Mathf.Repeat(_yawDegrees + Input.GetAxisRaw("Mouse X") * LOOK_SENSITIVITY, DEGREES_PER_TURN);
                _pitchDegrees = Mathf.Clamp(_pitchDegrees - Input.GetAxisRaw("Mouse Y") * LOOK_SENSITIVITY,
                    MIN_PITCH_DEGREES, MAX_PITCH_DEGREES);
                if (Time.frameCount != _captureFrame && Input.GetKeyDown(KeyCode.LeftAlt) && !_pendingDash.HasValue)
                {
                    // Preserve the key-down direction even if the current send finishes after the keys are released.
                    _pendingDash = CaptureMovement(true, MovementButtons.Dash);
                }
            }

            while (_client.TryReadRaycastResult(out string result))
            {
                ApplyShotResult(result);
            }
            RefreshTelemetry();

            // A synchronous send failure can disconnect. Do not read connection state afterward.
            if ((LocalHealth > 0 || _teamMode) && !_isSending && (Time.unscaledTime >= _nextInputSeconds || _actions.Count > 0 || _pendingDash.HasValue))
            {
                var movement = _pendingDash ?? CaptureMovement(canControl, MovementButtons.None);
                _pendingDash = null;
                _nextInputSeconds = Time.unscaledTime + INPUT_INTERVAL_SECONDS;
                _ = SendInputAsync(movement.Input, movement.Aim);
            }
        }

        private (MoveInput Input, AimAngles Aim) CaptureMovement(bool canControl, MovementButtons buttons)
        {
            float strafe = 0;
            float forward = 0;
            if (canControl)
            {
                strafe = Axis(KeyCode.D, KeyCode.A);
                forward = Axis(KeyCode.W, KeyCode.S);
                if (Input.GetKey(KeyCode.LeftControl))
                {
                    buttons |= MovementButtons.Crouch;
                }
                else if (Input.GetKey(KeyCode.LeftShift))
                {
                    buttons |= MovementButtons.Sprint;
                }
            }

            MoveInput input = MovementInput.FromLocalAxes(_sequence++, strafe, forward, _yawDegrees, buttons);
            var aim = new AimAngles(
                (short)Mathf.RoundToInt(Mathf.DeltaAngle(0f, _yawDegrees) * CENTIDEGREES_PER_DEGREE),
                (short)Mathf.RoundToInt(_pitchDegrees * CENTIDEGREES_PER_DEGREE));
            return (input, aim);
        }

        private void ApplyShotResult(string result)
        {
            if (!_useMatchMenu)
            {
                _statusText.text = _status = result;
            }
            _latestRayResult = result;
            Debug.Log(result);
            if (_sentShots.Count == 0)
            {
                return;
            }
            ClientShot shot = _sentShots.Dequeue();
            if (RaycastFeedback.TryResolve(shot, result, out Vector3 origin, out Vector3 end, out ShotTarget target))
            {
                _feedback?.ConfirmShot(shot, origin, end, target, Time.unscaledTime, _barrierView?.GetOwnedCollider(_playerId));
                _hitFeedback?.Show(target, Time.unscaledTime);
            }
        }

        // Continuations return to Unity's main thread; only one write can be in flight.
        private async Task SendInputAsync(MoveInput input, AimAngles aim)
        {
            ConnectionTestClient client = _client;
            CancellationTokenSource cancellation = _cancellation;
            if (client == null || cancellation == null)
            {
                return;
            }

            int generation = _generation;
            _isSending = true;
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(TIMEOUT_SECONDS));
                    bool hasAction = _actions.Count > 0;
                    ClientShot? shot = hasAction ? _actions.Dequeue() : null;
                    await client.SendLocomotionAsync(input, aim, timeout.Token);
                    if (hasAction && LocalHealth > 0 && generation == _generation)
                    {
                        if (shot.HasValue)
                        {
                            // TCP replies follow send order. Register before awaiting a possibly synchronous response.
                            _sentShots.Enqueue(shot.Value);
                            await client.SendRayAsync(shot.Value.Request, timeout.Token);
                        }
                        else
                        {
                            await client.SendJumpAsync(timeout.Token);
                        }
                    }
                }
            }
            catch (Exception error)
            {
                if (generation == _generation)
                {
                    Disconnect();
                    _status = error.Message;
                    RefreshView();
                }
            }
            finally
            {
                if (generation == _generation)
                {
                    _isSending = false;
                }
            }
        }

        private void ApplySnapshot(WorldSnapshot snapshot, double nowSeconds)
        {
            // If a target arrives early, continue from the current blend to keep the path continuous.
            float fraction = BlendFraction(nowSeconds);
            foreach (var player in _positions)
            {
                _blendStarts[player.Key] = DisplayPosition(player.Key, player.Value, fraction);
            }
            _blendStartSeconds = nowSeconds;
            SetPositions(snapshot);
        }

        private void ReadSnapshot(double nowSeconds)
        {
            ApplyBarrierRoster(_client.LatestBarriers);
            GaitWorldSnapshot snapshot = _client.LatestGaitSnapshot;
            if (snapshot != null && (!_hasSnapshot || snapshot.Positions.ServerTick > _lastTick))
            {
                ApplyGaitSnapshot(snapshot, nowSeconds);
            }
        }

        private void ReadDamageEvents(float nowSeconds)
        {
            if (!_combatPlayers.TryGetValue(_playerId, out GaitPlayer local))
            {
                return;
            }
            while (true)
            {
                if (!_nextDamage.HasValue)
                {
                    if (!_client.TryReadDamageTaken(out DamageTaken received))
                    {
                        return;
                    }
                    _nextDamage = received;
                }
                DamageTaken damage = _nextDamage.Value;
                // Reliable events can arrive before the replaceable snapshot for the new life.
                if (MoveInput.IsNewerSequence(damage.Life, local.Life))
                {
                    return;
                }
                _nextDamage = null;
                if (damage.Life == local.Life)
                {
                    _damageScreen?.ShowIncoming(damage.IncomingYawCentidegrees, nowSeconds);
                }
            }
        }

        private void ApplyGaitSnapshot(GaitWorldSnapshot snapshot, double nowSeconds)
        {
            _animationTimeline.Add(snapshot, nowSeconds);
            SetPositions(snapshot.Positions);

            foreach (GaitPlayer player in snapshot.Players)
            {
                bool wasPresent = _combatPlayers.TryGetValue(player.PlayerId, out GaitPlayer previous);
                bool respawned = wasPresent && previous.Life != player.Life;
                if (respawned || (wasPresent && previous.Health > 0 && player.Health == 0))
                {
                    _worldAudio?.Remove(player.PlayerId);
                }
                if (respawned)
                {
                    _blendStarts.Remove(player.PlayerId);
                    _shotStarts.Remove(player.PlayerId);
                }
                _combatPlayers[player.PlayerId] = player;
                if (player.PlayerId == _playerId)
                {
                    if (respawned)
                    {
                        _damageScreen?.Clear();
                    }
                    if (player.Health == 0 || respawned)
                    {
                        _actions.Clear();
                        _pendingDash = null;
                    }
                    if (_teamMode && (respawned || !wasPresent))
                    {
                        _yawDegrees = player.YawCentidegrees / 100f;
                    }
                    SetLocalHealth(player.Health, player.MaxHealth);
                }
            }
        }

        private void SetPositions(WorldSnapshot snapshot)
        {
            _lastTick = snapshot.ServerTick;
            _hasSnapshot = true;
            _positions.Clear();
            foreach (SnapshotPlayer player in snapshot.Players)
            {
                _positions.Add(player.PlayerId, new Vector3(player.X, player.Y, player.Z));
            }
        }

        private float BlendFraction(double nowSeconds)
        {
            return Mathf.Clamp01((float)((nowSeconds - _blendStartSeconds) / SNAPSHOT_BLEND_SECONDS));
        }

        private Vector3 DisplayPosition(long id, Vector3 target, float fraction)
        {
            return _blendStarts.TryGetValue(id, out Vector3 start) ? Vector3.Lerp(start, target, fraction) : target;
        }

        /// <summary>Returns the scene's active directional light, creating one if needed, with soft shadows enabled.</summary>
        private Light EnsurePreviewLighting()
        {
            Light sun = null;
            foreach (Light light in FindObjectsByType<Light>(FindObjectsSortMode.None))
            {
                if (light.isActiveAndEnabled && light.type == LightType.Directional)
                {
                    sun = light;
                    break;
                }
            }
            if (sun == null)
            {
                var key = new GameObject("Character preview light");
                key.transform.SetParent(transform, false);
                key.transform.rotation = Quaternion.Euler(45f, -140f, 0f);
                sun = key.AddComponent<Light>();
                sun.type = LightType.Directional;
            }

            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.75f;
            QualitySettings.shadowDistance = SHADOW_DISTANCE_METERS;
            return sun;
        }

        private void CreateWorldView(Shader shader, Material characterMatte, Mesh floorMesh)
        {
            _worldShader = shader;
            Texture2D wallTexture = LoadPrototypeTexture("PrototypeWall");
            Texture2D floorTexture = LoadPrototypeTexture("PrototypeFloor");
            Texture2D slopeTexture = LoadPrototypeTexture("PrototypeSlope");
            _mapMaterials = new Material[3];
            _mapMaterials[WALL_SUBMESH] = CreateTextureMaterial(characterMatte, wallTexture, Vector2.one);
            _mapMaterials[FLOOR_SUBMESH] = CreateTextureMaterial(characterMatte, floorTexture, Vector2.one);
            _mapMaterials[SLOPE_SUBMESH] = CreateTextureMaterial(characterMatte, slopeTexture, Vector2.one);
            // The flat room uses Unity's built-in plane and cube, whose UVs span each face once.
            float floorTiles = FLOOR_SIZE_METERS / TEXTURE_TILE_METERS;
            _floorMaterial = CreateTextureMaterial(characterMatte, floorTexture, new Vector2(floorTiles, floorTiles));
            _localMaterial = new Material(characterMatte) { color = LocalAccent };
            _remoteMaterial = new Material(characterMatte) { color = RemoteAccent };

            _flatMap = new GameObject("Flat map");
            _flatMap.transform.SetParent(transform, false);
            Vector3 meshSize = floorMesh.bounds.size;
            var floorScale = new Vector3(FLOOR_SIZE_METERS / meshSize.x, 1f, FLOOR_SIZE_METERS / meshSize.z);
            CreateVisual("Grid floor", floorMesh, _flatMap.transform, Vector3.zero, floorScale, _floorMaterial, true);

            float span = 2 * LAB_WALL_OFFSET_METERS;
            float height = LAB_WALL_HEIGHT_METERS;
            _wallMaterial = CreateTextureMaterial(characterMatte, wallTexture,
                new Vector2(span / TEXTURE_TILE_METERS, height / TEXTURE_TILE_METERS));
            foreach (float side in new[] { -LAB_WALL_OFFSET_METERS, LAB_WALL_OFFSET_METERS })
            {
                    CreateVisual("Observation wall", _boxMesh, _flatMap.transform, new Vector3(0, height / 2, side),
                    new Vector3(span, height, 0.4f), _wallMaterial, true);
                    CreateVisual("Observation wall", _boxMesh, _flatMap.transform, new Vector3(side, height / 2, 0),
                    new Vector3(0.4f, height, span), _wallMaterial, true);
            }
        }

        /// <summary>
        /// Sky panorama, 4x MSAA and the screen finish (bloom, grading, vignette) on the scene camera.
        /// Missing resources leave the scene's solid background and an unprocessed image.
        /// </summary>
        private void ApplyGraphics(Light sun)
        {
            if (_sceneCamera == null)
            {
                return;
            }
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.fogDensity = FOG_DENSITY_PER_METER;
            RenderSettings.fogColor = FogColor;
            Shader skyShader = Resources.Load<Shader>("PanoramaSky");
            var skyImage = Resources.Load<Texture2D>("SkyPanorama");
            if (skyShader != null && skyShader.isSupported && skyImage != null)
            {
                _skyMaterial = new Material(skyShader);
                _skyMaterial.mainTexture = skyImage;
                // The skybox shader reads u = azimuth / 2pi + _UOffset, so this puts the image's sun behind the light.
                Vector3 towardSun = -sun.transform.forward;
                float sunAzimuthTurns = Mathf.Atan2(towardSun.z, towardSun.x) / (2f * Mathf.PI);
                _skyMaterial.SetFloat("_UOffset", Mathf.Repeat(SKY_PANORAMA_SUN_U - sunAzimuthTurns, 1f));
                RenderSettings.skybox = _skyMaterial;
                _sceneCamera.clearFlags = CameraClearFlags.Skybox;
                // Refresh ambient light from the new sky for the Standard materials.
                DynamicGI.UpdateEnvironment();
            }

            QualitySettings.antiAliasing = MSAA_SAMPLES;
            _sceneCamera.allowMSAA = true;
            Shader postShader = Resources.Load<Shader>("PrototypePost");
            if (postShader != null && postShader.isSupported)
            {
                var post = _sceneCamera.GetComponent<PrototypePostProcess>();
                if (post == null)
                {
                    post = _sceneCamera.gameObject.AddComponent<PrototypePostProcess>();
                }
                post.Initialize(postShader);
            }
        }

        private static Texture2D LoadPrototypeTexture(string name)
        {
            var texture = Resources.Load<Texture2D>(name);
            if (texture == null)
            {
                Debug.LogWarning("Missing prototype texture Resources/" + name + ". Run Install.ps1.");
            }
            return texture;
        }

        /// <summary>A lit Standard material (copied from CharacterMatte, so the shader ships with the build) showing a tiled texture.</summary>
        private static Material CreateTextureMaterial(Material template, Texture2D texture, Vector2 tiling)
        {
            var material = new Material(template) { color = Color.white, mainTexture = texture, mainTextureScale = tiling };
            material.SetFloat("_Glossiness", SURFACE_SMOOTHNESS);
            material.SetFloat("_Metallic", 0f);
            return material;
        }

        private sealed class LoadedMap
        {
            public GameObject Root;
            public uint Checksum;
        }

        [DataContract]
        private sealed class LabData
        {
            [DataMember(Name = "objects", IsRequired = true)] public LabObject[] Objects { get; set; }
            [DataMember(Name = "caution")] public LabObject Caution { get; set; }
        }

        [DataContract]
        private sealed class LabObject
        {
            [DataMember(Name = "name", IsRequired = true)] public string Name { get; set; }
            [DataMember(Name = "vertices", IsRequired = true)] public float[][] Vertices { get; set; }
            [DataMember(Name = "triangles", IsRequired = true)] public int[][] Triangles { get; set; }
        }

        // Install.ps1 copies maps/<Name>/<Name>.json to Resources/Maps/<Name>.json.
        private const string MAP_RESOURCE_FOLDER = "Maps/";
        private const string MAP_OVERRIDE_VARIABLE = "DEATHWISH_MAP_PATH";

        private static byte[] ReadMapJson(byte mapId, string name)
        {
            // Mirrors the server: the override replaces PhysicsLab only, for local map experiments.
            string path = Environment.GetEnvironmentVariable(MAP_OVERRIDE_VARIABLE);
            if (mapId == GameMaps.PHYSICS_LAB && !string.IsNullOrWhiteSpace(path))
            {
                return File.ReadAllBytes(path);
            }
            TextAsset asset = Resources.Load<TextAsset>(MAP_RESOURCE_FOLDER + name);
            if (asset == null)
            {
                throw new InvalidOperationException("Missing map asset Resources/" + MAP_RESOURCE_FOLDER + name + ". Run Install.ps1.");
            }
            return asset.bytes;
        }

        /// <summary>
        /// Shows the map for a server map ID, loading it on first use. Returns false when the server sent a
        /// checksum and the local file differs. Only Unity's main thread may call this method.
        /// </summary>
        private bool SelectMap(byte mapId, uint serverChecksum)
        {
            if (_flatMap == null)
            {
                return true;
            }
            LoadedMap selected = mapId == GameMaps.FLAT ? null : GetOrLoadMap(mapId);
            _flatMap.SetActive(selected == null);
            foreach (LoadedMap map in _maps.Values)
            {
                map.Root.SetActive(map == selected);
            }
            Physics.SyncTransforms();
            bool isChecksumProvided = serverChecksum != 0;
            return selected == null || !isChecksumProvided || selected.Checksum == serverChecksum;
        }

        private LoadedMap GetOrLoadMap(byte mapId)
        {
            if (_maps.TryGetValue(mapId, out LoadedMap loaded))
            {
                return loaded;
            }
            if (!GameMaps.TryGetResourceName(mapId, out string name))
            {
                throw new InvalidOperationException("Unknown map ID " + mapId + ". Update the client.");
            }

            byte[] json = ReadMapJson(mapId, name);
            LabData data;
            using (var stream = new MemoryStream(json, false))
            {
                data = (LabData)new DataContractJsonSerializer(typeof(LabData)).ReadObject(stream);
            }
            var root = new GameObject(name);
            root.transform.SetParent(transform, false);
            foreach (LabObject part in data.Objects)
            {
                CreateLabPart(part, root.transform, _mapMaterials, true);
            }
            if (data.Caution != null)
            {
                if (_cautionMaterial == null)
                {
                    _cautionMaterial = new Material(_worldShader);
                    _cautionMaterial.SetFloat("_Caution", 1f);
                }
                CreateLabPart(data.Caution, root.transform, new[] { _cautionMaterial }, false);
            }

            loaded = new LoadedMap { Root = root, Checksum = GameMaps.ComputeChecksum(json) };
            _maps.Add(mapId, loaded);
            return loaded;
        }

        private static Vector3 ToVector(float[] xyz) => new Vector3(xyz[0], xyz[1], xyz[2]);

        /// <summary>
        /// Builds a flat-shaded mesh: every triangle has its own vertices, world-projected UVs and, when three
        /// materials are given, a submesh chosen by its normal (wall, flat floor or walkable slope).
        /// </summary>
        private void CreateLabPart(LabObject part, Transform parent, Material[] materials, bool blocksCamera)
        {
            var mesh = new Mesh { name = part.Name };
            int vertexCount = part.Triangles.Length * 3;
            if (vertexCount > ushort.MaxValue)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }
            _labMeshes.Add(mesh);
            var vertices = new Vector3[vertexCount];
            var uvs = new Vector2[vertexCount];
            var submeshes = new List<int>[materials.Length];
            for (int submesh = 0; submesh < submeshes.Length; submesh++)
            {
                submeshes[submesh] = new List<int>();
            }
            bool isSortedBySurface = materials.Length == _mapMaterials.Length;
            for (int i = 0; i < part.Triangles.Length; i++)
            {
                // The export uses AC x AB; Unity draws AB x AC.
                int[] triangle = part.Triangles[i];
                int offset = i * 3;
                vertices[offset] = ToVector(part.Vertices[triangle[0]]);
                vertices[offset + 1] = ToVector(part.Vertices[triangle[2]]);
                vertices[offset + 2] = ToVector(part.Vertices[triangle[1]]);
                Vector3 normal = Vector3.Cross(vertices[offset + 1] - vertices[offset], vertices[offset + 2] - vertices[offset]).normalized;
                List<int> target = submeshes[isSortedBySurface ? ClassifySurface(normal) : 0];
                for (int corner = 0; corner < 3; corner++)
                {
                    uvs[offset + corner] = ProjectToTexture(vertices[offset + corner], normal);
                    target.Add(offset + corner);
                }
            }
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.subMeshCount = materials.Length;
            for (int submesh = 0; submesh < submeshes.Length; submesh++)
            {
                mesh.SetTriangles(submeshes[submesh], submesh);
            }
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            GameObject visual = CreateVisual(part.Name, mesh, parent, Vector3.zero, Vector3.one, materials[0], blocksCamera);
            visual.GetComponent<MeshRenderer>().sharedMaterials = materials;
        }

        private static int ClassifySurface(Vector3 normal)
        {
            if (normal.y >= MIN_FLAT_NORMAL_Y)
            {
                return FLOOR_SUBMESH;
            }
            return normal.y >= MIN_WALKABLE_NORMAL_Y ? SLOPE_SUBMESH : WALL_SUBMESH;
        }

        /// <summary>World-space UVs on the plane of the normal's dominant axis, so tiles stay square on walls and ramps.</summary>
        private static Vector2 ProjectToTexture(Vector3 position, Vector3 normal)
        {
            float x = Mathf.Abs(normal.x);
            float y = Mathf.Abs(normal.y);
            float z = Mathf.Abs(normal.z);
            Vector2 planar = y >= Mathf.Max(x, z) ? new Vector2(position.x, position.z)
                : x >= z ? new Vector2(position.z, position.y) : new Vector2(position.x, position.y);
            return planar / TEXTURE_TILE_METERS;
        }

        private void LateUpdate()
        {
            _feedback?.Update(Time.unscaledTime);
            _hitFeedback?.Render(Time.unscaledTime);
            if (_sceneCamera != null)
            {
                bool isZooming = _playerId != 0 && LocalHealth > 0 && _hasFocus && Cursor.lockState == CursorLockMode.Locked &&
                    Input.GetMouseButton(1);
                var post = _sceneCamera.GetComponent<PrototypePostProcess>();
                if (post != null)
                {
                    post.SetAiming(isZooming);
                }
                float targetFovDegrees = _defaultFieldOfViewDegrees * (isZooming ? ZOOM_FOV_FACTOR : 1f);
                _sceneCamera.fieldOfView = Mathf.MoveTowards(_sceneCamera.fieldOfView, targetFovDegrees,
                    ZOOM_TRANSITION_DEGREES_PER_SECOND * Time.unscaledDeltaTime);
            }
            RenderWorld(Time.unscaledTimeAsDouble);
            _damageScreen?.Render(_yawDegrees, Time.unscaledTime);
            if (!CanPlay || _playerId == 0 || LocalHealth == 0 || !_hasFocus || Cursor.lockState != CursorLockMode.Locked ||
                Time.frameCount == _captureFrame)
            {
                return;
            }

            if (Input.GetKeyDown(KeyCode.Space) && _actions.Count < MAX_BUFFERED_ACTIONS)
            {
                _actions.Enqueue(null);
            }
            if (Input.GetMouseButtonDown(0) && _sentShots.Count + _actions.Count < MAX_BUFFERED_ACTIONS &&
                _viewCamera != null && _markers.TryGetValue(_playerId, out Transform marker))
            {
                QueueLocalShot(marker, Time.unscaledTimeAsDouble);
            }
        }

        private void QueueLocalShot(Transform marker, double nowSeconds)
        {
            if (!_renderedShotTime.HasValue || _localRifleBlocked)
            {
                return;
            }
            // The ray and tracer refer to the visible muzzle at the instant of the click.
            ClientShot shot = CaptureShot(marker);
            _actions.Enqueue(shot);
            _feedback?.ShowLocalTrace(shot, _barrierView?.GetOwnedCollider(_playerId), (float)nowSeconds);
            _worldAudio?.PlayShot(shot.TrailStart, true);
            if (_usesServerAnimation)
            {
                // This frame still displays the captured barrel tip. RenderWorld applies recoil on the next frame.
                _shotStarts[_playerId] = nowSeconds;
            }
        }

        private void QueueRemoteShot(ShotFired shot, double receivedAtSeconds)
        {
            _pendingVisualShots.Enqueue((shot, receivedAtSeconds));
        }

        private void ReadShotEvents(double nowSeconds, bool hasAnimation, AnimationRenderSample sample)
        {
            while (_client != null && _pendingVisualShots.Count < MAX_PENDING_VISUAL_SHOTS &&
                _client.TryReadShotFired(out ShotFired shot))
            {
                if (shot.PlayerId != _playerId)
                {
                    QueueRemoteShot(shot, nowSeconds);
                }
            }

            _deferredShooters.Clear();
            _firingThisFrame.Clear();
            int count = _pendingVisualShots.Count;
            for (int index = 0; index < count; index++)
            {
                var pending = _pendingVisualShots.Dequeue();
                if (nowSeconds - pending.ReceivedAtSeconds > MAX_SHOT_WAIT_SECONDS)
                {
                    continue;
                }

                long id = pending.Shot.PlayerId;
                // An event can precede the first visible bracket for this actor. Retain it briefly.
                if (_deferredShooters.Contains(id) || !hasAnimation || !_positions.ContainsKey(id) ||
                    !sample.TryGetPlayer(id, out _, out _))
                {
                    _pendingVisualShots.Enqueue(pending);
                    continue;
                }

                double scheduledSeconds = _animationTimeline.GetShotStartSeconds(pending.Shot.ServerTimeMicroseconds);
                if (_shotStarts.TryGetValue(id, out double previousStart) && scheduledSeconds <= previousStart)
                {
                    // Network bursts may contain several live shots whose nominal times have
                    // already passed. Show their retriggers in order without blocking other actors.
                    scheduledSeconds = previousStart + CATCH_UP_SHOT_INTERVAL_SECONDS;
                }
                if (nowSeconds < scheduledSeconds)
                {
                    _pendingVisualShots.Enqueue(pending);
                }
                else
                {
                    // A late live notification starts a fresh kick on this frame.
                    _shotStarts[id] = nowSeconds;
                    _firingThisFrame.Add(id);
                }
                _deferredShooters.Add(id);
            }
        }

        private ClientShot CaptureShot(Transform marker)
        {
            Vector3 offset = _viewCamera.position - marker.position;
            Vector3 forward = _sceneCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f)).direction;
            var cameraOffset = new System.Numerics.Vector3(offset.x, offset.y, offset.z);
            var direction = new System.Numerics.Vector3(forward.x, forward.y, forward.z);
            var aim = new Ray(_viewCamera.position, forward);
            if (_serverCharacters.TryGetValue(_playerId, out ServerCharacterView character) &&
                character.TryGetMuzzlePosition(out Vector3 muzzle))
            {
                Vector3 relative = muzzle - marker.position;
                var request = new CameraRay(cameraOffset, direction, _renderedShotTime,
                    new System.Numerics.Vector3(relative.x, relative.y, relative.z));
                return new ClientShot(request, aim, muzzle, ++_nextLocalTraceId);
            }

            // The diagnostic capsule has no weapon socket. Use its existing camera-ray request.
            Vector3 fallback = marker.TransformPoint(TrailOriginLocalMeters - Vector3.up * _renderedLocalCrouchDropMeters);
            return new ClientShot(new CameraRay(cameraOffset, direction, _renderedShotTime), aim, fallback, ++_nextLocalTraceId);
        }

        private void RenderWorld(double nowSeconds)
        {
            _renderedShotTime = null;
            _renderedLocalCrouchDropMeters = 0f;
            _localRifleBlocked = false;
            if (_viewCamera == null)
            {
                return;
            }

            _departedPlayers.Clear();
            foreach (var marker in _markers)
            {
                if (!_positions.ContainsKey(marker.Key))
                {
                    RemoveMarker(marker.Value);
                    _departedPlayers.Add(marker.Key);
                }
            }
            foreach (long playerId in _departedPlayers)
            {
                _combatPlayers.Remove(playerId);
                _markers.Remove(playerId);
                _positionGizmos.Remove(playerId);
                _blendStarts.Remove(playerId);
                _serverCharacters.Remove(playerId);
                _shotStarts.Remove(playerId);
                _worldAudio?.Remove(playerId);
            }

            float fraction = BlendFraction(nowSeconds);
            bool hasAnimation = _animationTimeline.TrySample(nowSeconds, out AnimationRenderSample animation);
            if (hasAnimation)
            {
                RenderBarriers(animation.ShotTime.RenderMicroseconds);
            }
            ReadShotEvents(nowSeconds, hasAnimation, animation);
            foreach (var player in _positions)
            {
                bool isLocalPlayer = player.Key == _playerId;
                if (!_markers.TryGetValue(player.Key, out Transform marker))
                {
                    marker = new GameObject(isLocalPlayer ? $"Me {player.Key}" : $"Player {player.Key}").transform;
                    marker.SetParent(transform, false);
                    if (!_usesServerAnimation)
                    {
                        CreateVisual("Body", _playerMesh, marker, Vector3.up * STANDING_BODY_HALF_HEIGHT_METERS,
                            new Vector3(0.65f, STANDING_BODY_HALF_HEIGHT_METERS, 0.65f), isLocalPlayer ? _localMaterial : _remoteMaterial);
                    }
                    _markers.Add(player.Key, marker);
                }

                if (_combatPlayers.TryGetValue(player.Key, out GaitPlayer combat) && combat.Health == 0)
                {
                    marker.position = player.Value;
                    marker.gameObject.SetActive(false);
                    UpdatePositionGizmos(player.Key, marker, player.Value);
                    continue;
                }
                if (isLocalPlayer)
                {
                    marker.rotation = Quaternion.Euler(0f, _yawDegrees, 0f);
                }
                if (hasAnimation || _usesServerAnimation)
                {
                    RenderSnapshotPlayer(marker, player.Key, player.Value, hasAnimation, animation, isLocalPlayer, nowSeconds);
                }
                else
                {
                    if (!marker.gameObject.activeSelf)
                    {
                        marker.gameObject.SetActive(true);
                    }
                    marker.position = DisplayPosition(player.Key, player.Value, fraction);
                }

                UpdatePositionGizmos(player.Key, marker, player.Value);
            }

            if (_playerId == 0)
            {
                _sceneCamera.nearClipPlane = _defaultNearClipMeters;
                var overview = new Vector3(15f, 32f, 22f);
                var target = new Vector3(-5f, 2f, -5f);
                _viewCamera.SetPositionAndRotation(overview, Quaternion.LookRotation(target - overview));
                return;
            }
            Vector3 position = _markers.TryGetValue(_playerId, out Transform localMarker) ? localMarker.position : Vector3.zero;
            Quaternion yaw = Quaternion.Euler(0f, _yawDegrees, 0f);
            Quaternion orbit = Quaternion.Euler(_pitchDegrees, _yawDegrees, 0f);
            _sceneCamera.nearClipPlane = _isFirstPerson ? FIRST_PERSON_NEAR_CLIP_METERS : _defaultNearClipMeters;
            if (_serverCharacters.TryGetValue(_playerId, out ServerCharacterView localCharacter))
            {
                localCharacter.SetFirstPerson(_isFirstPerson);
            }
            if (_isFirstPerson)
            {
                float eyeHeightMeters = FIRST_PERSON_EYE_HEIGHT_METERS - _renderedLocalCrouchDropMeters;
                _viewCamera.SetPositionAndRotation(position + Vector3.up * eyeHeightMeters, orbit);
                return;
            }
            float pivotHeightMeters = Mathf.Max(CAMERA_CLEARANCE_METERS, _shoulderCamera.HeightMeters - _renderedLocalCrouchDropMeters);
            Vector3 pivot = position + Vector3.up * pivotHeightMeters;
            float side = _isLeftShoulder ? -1f : 1f;
            Vector3 boom = orbit * Vector3.back * _shoulderCamera.DistanceMeters +
                yaw * Vector3.right * (side * _shoulderCamera.SideMeters);
            if (Physics.SphereCast(pivot, CAMERA_CLEARANCE_METERS, boom.normalized, out RaycastHit hit,
                boom.magnitude, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                boom = boom.normalized * hit.distance;
            }
            _viewCamera.SetPositionAndRotation(pivot + boom, orbit);
        }

        private Material CharacterMaterial(CharacterId id)
        {
            if (!_characterMaterials.TryGetValue(id, out Material material))
            {
                material = new Material(_localMaterial) { color = CharacterAppearanceCatalog.Get(id).Tint };
                _characterMaterials.Add(id, material);
            }
            return material;
        }

        private void RenderSnapshotPlayer(Transform marker, long id, Vector3 position, bool hasAnimation,
            AnimationRenderSample sample, bool isLocalPlayer, double nowSeconds)
        {
            if (!hasAnimation || !sample.TryGetPlayer(id, out AnimationFramePlayer previous, out AnimationFramePlayer next))
            {
                marker.position = position;
                if (marker.gameObject.activeSelf)
                {
                    marker.gameObject.SetActive(false);
                }
                return;
            }

            if (sample.Fraction >= 1f)
            {
                previous = next;
            }
            // A respawn becomes hittable and visible together on the new life's timeline.
            if (previous.Gait.Life != next.Gait.Life ||
                (_combatPlayers.TryGetValue(id, out GaitPlayer current) && previous.Gait.Life != current.Life))
            {
                marker.position = position;
                marker.gameObject.SetActive(false);
                return;
            }
            marker.position = Vector3.Lerp(previous.Position, next.Position, sample.Fraction);
            // Use the unwrapped phase advance so the counter can cross uint.MaxValue during a render bracket.
            uint advance = unchecked(next.Gait.CyclePhase - previous.Gait.CyclePhase);
            uint phase = unchecked(previous.Gait.CyclePhase + (uint)(advance * (double)sample.Fraction));
            GaitPlayer gait = sample.Fraction < 0.5f ? previous.Gait : next.Gait;
            _worldAudio?.UpdateSteps(id, gait.Life, phase, gait.IsWalking, gait.Mode, marker.position, isLocalPlayer);
            float crouchDropMeters = RenderedCrouchDrop(previous.Gait, next.Gait, sample.Fraction);
            if (isLocalPlayer)
            {
                _renderedShotTime = sample.ShotTime;
                _renderedLocalCrouchDropMeters = crouchDropMeters;
            }
            if (!marker.gameObject.activeSelf)
            {
                marker.gameObject.SetActive(true);
            }
            float aimYawDegrees = _yawDegrees;
            float aimPitchDegrees = _pitchDegrees;
            if (!isLocalPlayer)
            {
                AimAngles from = previous.Gait.Aim;
                AimAngles to = next.Gait.Aim;
                aimYawDegrees = Mathf.LerpAngle(from.YawCentidegrees / CENTIDEGREES_PER_DEGREE,
                    to.YawCentidegrees / CENTIDEGREES_PER_DEGREE, sample.Fraction);
                aimPitchDegrees = Mathf.Lerp(from.PitchCentidegrees, to.PitchCentidegrees, sample.Fraction) /
                    CENTIDEGREES_PER_DEGREE;
            }
            ServerCharacterView character = null;
            if (_usesServerAnimation)
            {
                if (!_serverCharacters.TryGetValue(id, out character))
                {
                    Material material = isLocalPlayer ? _localMaterial : _remoteMaterial;
                    GameObject model = null;
                    if (_useMatchMenu)
                    {
                        CharacterId selected = next.Gait.Character;
                        var appearance = CharacterAppearanceCatalog.Get(selected);
                        model = appearance.Model;
                        material = CharacterMaterial(selected);
                    }
                    character = new ServerCharacterView(marker, _boxMesh, material, model);
                    _serverCharacters.Add(id, character);
                }
                double shotAgeSeconds = _shotStarts.TryGetValue(id, out double startSeconds)
                    ? nowSeconds - startSeconds : double.PositiveInfinity;
                character.Apply(previous.Gait, next.Gait, sample.Fraction, sample.ServerTimeSeconds, aimYawDegrees,
                    aimPitchDegrees, shotAgeSeconds);
            }
            else
            {
                Transform body = marker.GetChild(0);
                if (_useMatchMenu) body.GetComponent<MeshRenderer>().sharedMaterial = CharacterMaterial(next.Gait.Character);
                float halfHeightMeters = STANDING_BODY_HALF_HEIGHT_METERS - crouchDropMeters * 0.5f;
                body.localPosition = Vector3.up * halfHeightMeters;
                body.localScale = new Vector3(body.localScale.x, halfHeightMeters, body.localScale.z);
            }
            Vector3 direction = Quaternion.Euler(aimPitchDegrees, aimYawDegrees, 0f) * Vector3.forward;
            if (character == null || !character.TryGetMuzzlePosition(out Vector3 muzzle))
            {
                muzzle = marker.position + Quaternion.Euler(0f, aimYawDegrees, 0f) *
                    (TrailOriginLocalMeters - Vector3.up * crouchDropMeters);
            }
            Collider ownBarrier = _barrierView?.GetOwnedCollider(id);
            Vector3 chest = marker.position + Vector3.up * (AnimationRig.STANDING_CHEST_HEIGHT_METERS - crouchDropMeters);
            // Sample the unconstrained rifle every frame so a tucked barrel cannot clear its own obstruction.
            bool blocked = _rifleCover.TryFind(chest, muzzle, direction, ownBarrier, out Vector3 contact, out Vector3 normal);
            if (blocked)
            {
                character?.ApplyCoverPose(chest, contact, normal, direction);
            }
            if (isLocalPlayer)
            {
                _localRifleBlocked = blocked;
            }
            if (_firingThisFrame.Remove(id) && !blocked)
            {
                _feedback?.ShowRemoteTrace(muzzle, direction, ownBarrier, (float)nowSeconds);
                _worldAudio?.PlayShot(muzzle, false);
            }
        }

        private static float RenderedCrouchDrop(GaitPlayer previous, GaitPlayer next, float fraction)
        {
            return Mathf.Lerp(
                previous.Mode == LocomotionMode.Crouch ? AnimationRig.GetCrouchDropMeters(previous.IsWalking) : 0f,
                next.Mode == LocomotionMode.Crouch ? AnimationRig.GetCrouchDropMeters(next.IsWalking) : 0f, fraction);
        }

        private void UpdatePositionGizmos(long id, Transform marker, Vector3 serverPosition)
        {
            _positionGizmos.TryGetValue(id, out PositionGizmos gizmos);
            if (!_showPositionGizmos || _positionGizmoMaterial == null || !marker.gameObject.activeSelf)
            {
                gizmos?.SetVisible(false);
                return;
            }

            if (gizmos == null)
            {
                gizmos = new PositionGizmos(marker, _positionGizmoMaterial);
                _positionGizmos.Add(id, gizmos);
            }

            gizmos.Update(serverPosition, marker.position);
            gizmos.SetVisible(true);
        }

        public void SwapShoulder()
        {
            if (_isFirstPerson)
            {
                return;
            }
            _isLeftShoulder = !_isLeftShoulder;
            PlayerPrefs.SetInt(SHOULDER_PREF, _isLeftShoulder ? 1 : 0);
            PlayerPrefs.Save();
            UpdateShoulderLabel();
        }

        /// <summary>Switches and saves the local camera perspective on Unity's main thread.</summary>
        public void TogglePerspective()
        {
            _isFirstPerson = !_isFirstPerson;
            PlayerPrefs.SetInt(ShoulderCameraSettings.FIRST_PERSON_PREF, _isFirstPerson ? 1 : 0);
            PlayerPrefs.Save();
            UpdateShoulderLabel();
        }

        private void UpdateShoulderLabel()
        {
            if (_shoulderLabel != null)
            {
                _shoulderLabel.text = _isFirstPerson ? "First person [C]" :
                    (_isLeftShoulder ? "Third person [C] · Left [V]" : "Third person [C] · Right [V]");
            }
        }

        private static GameObject CreateVisual(string name, Mesh mesh, Transform parent,
            Vector3 offsetMeters, Vector3 scale, Material material, bool blocksCamera = false)
        {
            var visual = new GameObject(name);
            visual.transform.SetParent(parent, false);
            visual.transform.localPosition = offsetMeters;
            visual.transform.localScale = scale;
            visual.AddComponent<MeshFilter>().sharedMesh = mesh;
            visual.AddComponent<MeshRenderer>().sharedMaterial = material;
            if (blocksCamera)
            {
                visual.AddComponent<MeshCollider>().sharedMesh = mesh;
            }
            return visual;
        }

        private static void RemoveMarker(Transform marker)
        {
            if (marker == null)
            {
                return;
            }

            marker.gameObject.SetActive(false);
            Destroy(marker.gameObject);
        }

        /// <summary>Applies saved perspective and camera distances on the Unity main thread.</summary>
        public void ApplyCameraOptions()
        {
            _shoulderCamera.ReloadDistances();
            _isFirstPerson = PlayerPrefs.GetInt(ShoulderCameraSettings.FIRST_PERSON_PREF, 0) == 1;
            UpdateShoulderLabel();
        }

        /// <summary>Releases controls for the pause menu on the Unity main thread.</summary>
        public void PauseInput()
        {
            _wantsCapture = false;
            ReleaseInput();
        }

        /// <summary>Captures gameplay controls on the Unity main thread.</summary>
        public void CaptureInput()
        {
            if (_playerId == 0 || !isActiveAndEnabled)
            {
                return;
            }

            _wantsCapture = true;
            if (!_hasFocus)
            {
                return;
            }
            UnityEngine.EventSystems.EventSystem.current?.SetSelectedGameObject(null);
            _captureFrame = Time.frameCount;
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            _nextInputSeconds = 0;
            RefreshTelemetry();
        }

        private void RefreshView()
        {
            if (!_isConfigured || !isActiveAndEnabled)
            {
                return;
            }

            if (_useMatchMenu)
            {
                if (_connectionPanel != null && _connectionPanel.activeSelf)
                {
                    _connectionPanel.SetActive(false);
                }
                RefreshTelemetry();
                return;
            }
            bool canConnect = _client == null && !_isConnecting;
            _hostInput.interactable = canConnect;
            _portInput.interactable = canConnect;
            _roomInput.interactable = canConnect;
            _connectButton.interactable = canConnect;
            _captureButton.interactable = _playerId != 0;
            _disconnectButton.interactable = _client != null;
            _statusText.text = _status;
            RefreshTelemetry();
        }

        private void RefreshTelemetry()
        {
            if (!_isConfigured || !isActiveAndEnabled)
            {
                return;
            }

            bool canControl = _hasFocus && Cursor.lockState == CursorLockMode.Locked && _playerId != 0;
            if (_useMatchMenu)
            {
                bool showHud = canControl || (_teamMode && TeamMatch?.Phase == MatchPhase.Playing);
                if (_aimHud.activeSelf != showHud)
                {
                    _aimHud.SetActive(showHud);
                }
                if (_aimResult != null && canControl)
                {
                    _aimResult.text = LocalHealth == 0 ? "부활 대기 중" : string.Empty;
                }
                return;
            }
            _sessionText.text = $"Player ID: {_playerId}    Tick: {_lastTick}    Players: {_positions.Count}";
            Vector3 position = Vector3.zero;
            _positionText.text = _playerId != 0 && _positions.TryGetValue(_playerId, out position)
                ? "My server position (m)\n" + FormatPosition(position)
                : "My server position (m)\nX: --    Y: --    Z: --";
            if (_aimHud != null && _connectionPanel != null)
            {
                _aimHud.SetActive(canControl);
                _connectionPanel.SetActive(!canControl);
                if (canControl && _aimResult != null)
                {
                    _aimResult.text = LocalHealth == 0 ? "Eliminated | Waiting to respawn" : FormatPosition(position) + "\n" + _latestRayResult;
                }
            }
            _inputText.text = string.Format(CultureInfo.InvariantCulture, "Input: {0}    Yaw: {1:F1} deg",
                canControl ? "WASD / Space jump / LMB ray / Esc" : "Released", _yawDegrees);
        }

        private void OnDrawGizmos()
        {
#if UNITY_EDITOR
            if (Camera.current == null || Camera.current.cameraType != CameraType.SceneView)
            {
                return;
            }

            if (_showRaycastGizmos)
            {
                Color previousColor = Gizmos.color;
                _feedback?.DrawGizmos(Time.unscaledTime);
                Gizmos.color = previousColor;
            }

            if (!_showPositionGizmos)
            {
                return;
            }

            foreach (var player in _positions)
            {
                string identity = player.Key == _playerId ? "ME " : "PLAYER ";
                Vector3 labelPosition = player.Value + Vector3.up * POSITION_LABEL_HEIGHT_METERS;
                UnityEditor.Handles.Label(labelPosition, identity + player.Key + "\n" + FormatPosition(player.Value));
            }
#endif
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            _hasFocus = hasFocus;
            if (!hasFocus)
            {
                ReleaseInput();
            }
            else if (_useMatchMenu && _wantsCapture)
            {
                CaptureInput();
            }
        }

        private void ReleaseInput()
        {
            _actions.Clear();
            _pendingDash = null;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            _nextInputSeconds = 0;
            RefreshTelemetry();
        }

        private void OnEnable()
        {
            RefreshView();
        }

        private void OnDisable()
        {
            Disconnect();
            if (_sceneCamera != null)
            {
                _sceneCamera.fieldOfView = _defaultFieldOfViewDegrees;
                _sceneCamera.nearClipPlane = _defaultNearClipMeters;
            }
        }

        private void OnDestroy()
        {
            _barrierView?.Dispose();
            _feedback?.Dispose();
            _worldAudio?.Dispose();
            foreach (Mesh mesh in _labMeshes)
            {
                Destroy(mesh);
            }
            if (_mapMaterials != null)
            {
                foreach (Material material in _mapMaterials)
                {
                    Destroy(material);
                }
            }
            Destroy(_floorMaterial);
            Destroy(_wallMaterial);
            Destroy(_cautionMaterial);
            Destroy(_skyMaterial);
            foreach (Material material in _characterMaterials.Values) Destroy(material);
            Destroy(_localMaterial);
            Destroy(_remoteMaterial);
            Destroy(_positionGizmoMaterial);
        }

        /// <summary>Cancels the active connection and clears snapshot markers on Unity's main thread.</summary>
        public void Disconnect()
        {
            ++_generation;
            CancellationTokenSource cancellation = _cancellation;
            ConnectionTestClient client = _client;
            _cancellation = null;
            _client = null;
            // Release the socket even when Unity has already destroyed parts of the scene.
            cancellation?.Cancel();
            client?.Dispose();
            cancellation?.Dispose();
            if (!_useMatchMenu && isActiveAndEnabled && _maps.ContainsKey(GameMaps.PHYSICS_LAB))
            {
                SelectMap(GameMaps.PHYSICS_LAB, 0);
            }
            _isConnecting = false;
            _isSending = false;
            _usesServerAnimation = false;
            _playerId = 0;
            _lastTick = 0;
            _hasSnapshot = false;
            _renderedShotTime = null;
            _localRifleBlocked = false;
            _sequence = 0;
            _yawDegrees = 0;
            _pitchDegrees = DEFAULT_PITCH_DEGREES;
            _positions.Clear();
            _blendStarts.Clear();
            _animationTimeline.Clear();
            ClearBarriers();
            _combatPlayers.Clear();
            _nextDamage = null;
            _damageScreen?.Clear();
            SetLocalHealth(GaitPlayer.MAX_HEALTH);
            SetLocalScore(default);
            _latestRayResult = string.Empty;
            _sentShots.Clear();
            _pendingVisualShots.Clear();
            _shotStarts.Clear();
            _feedback?.Clear();
            _hitFeedback?.Clear();
            _worldAudio?.Clear();
            foreach (Transform marker in _markers.Values)
            {
                RemoveMarker(marker);
            }
            _markers.Clear();
            _positionGizmos.Clear();
            _serverCharacters.Clear();
            _wantsCapture = false;
            ReleaseInput();
            _status = "PhysicsLab preview | Disconnected";
            RefreshView();
        }

        private static string FormatPosition(Vector3 position)
        {
            return string.Format(CultureInfo.InvariantCulture, "X: {0:F3}    Y: {1:F3}    Z: {2:F3}",
                position.x, position.y, position.z);
        }

        private static float Axis(KeyCode positive, KeyCode negative)
        {
            return (Input.GetKey(positive) ? 1 : 0) - (Input.GetKey(negative) ? 1 : 0);
        }

        private sealed class PositionGizmos
        {
            private const int CIRCLE_SEGMENTS = 24;
            private const int DIAMOND_SEGMENTS = 4;
            private const float SERVER_RADIUS_METERS = 0.50f;
            private const float CLIENT_RADIUS_METERS = 0.36f;
            private const float FLOOR_CLEARANCE_METERS = 0.04f;
            private const float OUTLINE_WIDTH_METERS = 0.028f;
            private const float OFFSET_WIDTH_METERS = 0.022f;
            private static readonly Color ServerColor = new Color32(211, 15, 129, 255);
            private static readonly Color ClientColor = new Color32(0, 148, 188, 255);
            private static readonly Vector3 FloorClearance = Vector3.up * FLOOR_CLEARANCE_METERS;

            private readonly Transform _root;
            private readonly LineRenderer _server;
            private readonly LineRenderer _client;
            private readonly LineRenderer _offset;

            internal PositionGizmos(Transform marker, Material material)
            {
                _root = new GameObject("Position Gizmos").transform;
                _root.SetParent(marker, false);
                _server = CreateOutline("Server position (latest tick)", material, ServerColor,
                    SERVER_RADIUS_METERS, CIRCLE_SEGMENTS);
                _client = CreateOutline("Client position (interpolated)", material, ClientColor,
                    CLIENT_RADIUS_METERS, DIAMOND_SEGMENTS);
                _offset = CreateLine("Position offset", material, ServerColor, OFFSET_WIDTH_METERS, 2);
                _offset.endColor = ClientColor;
                _offset.useWorldSpace = true;
            }

            internal void Update(Vector3 serverPosition, Vector3 clientPosition)
            {
                _server.transform.SetPositionAndRotation(serverPosition, Quaternion.identity);
                _client.transform.SetPositionAndRotation(clientPosition, Quaternion.identity);
                _offset.enabled = serverPosition != clientPosition;
                _offset.SetPosition(0, serverPosition + FloorClearance);
                _offset.SetPosition(1, clientPosition + FloorClearance);
            }

            internal void SetVisible(bool isVisible)
            {
                if (_root.gameObject.activeSelf != isVisible)
                {
                    _root.gameObject.SetActive(isVisible);
                }
            }

            private LineRenderer CreateOutline(string name, Material material, Color color, float radiusMeters, int segments)
            {
                LineRenderer line = CreateLine(name, material, color, OUTLINE_WIDTH_METERS, segments);
                line.useWorldSpace = false;
                line.loop = true;
                for (int i = 0; i < segments; i++)
                {
                    float angle = 2f * Mathf.PI * i / segments;
                    line.SetPosition(i, FloorClearance + radiusMeters * new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)));
                }

                return line;
            }

            private LineRenderer CreateLine(string name, Material material, Color color, float widthMeters, int points)
            {
                var container = new GameObject(name);
                container.transform.SetParent(_root, false);
                var line = container.AddComponent<LineRenderer>();
                line.sharedMaterial = material;
                line.startColor = color;
                line.endColor = color;
                line.widthMultiplier = widthMeters;
                line.positionCount = points;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                return line;
            }
        }
    }
}

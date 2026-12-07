using System.Numerics;
using System.Diagnostics;
using BepuPhysics;
using BepuPhysics.Collidables;
using DeathWish.Protocol;
using DeathWish.Server.Physics;

namespace DeathWish.Server;

public sealed partial class GameWorld
{
    internal const string MUZZLE_OBSTRUCTED_RESULT = "Raycast rejected: muzzle obstructed";
    private const long ASSIST_WINDOW_MICROSECONDS = 5_000_000;
    private const int SHOT_DAMAGE = 25;
    private const long RESPAWN_DELAY_MICROSECONDS = 5_000_000;
    // After a respawn the player neither takes damage nor fires for this long.
    internal const long SPAWN_PROTECTION_MICROSECONDS = 3_000_000;
    private const double SNAPSHOT_INTERVAL_SECONDS = 0.1;
    private const double MICROSECONDS_PER_SECOND = 1_000_000;
    private const float FLOOR_SIDE_LENGTH_METERS = 100f;
    private const float MIN_WALK_SPEED_METERS_PER_SECOND = 0.05f;
    private const float POSITION_TOLERANCE_METERS = 0.00001f;
    private const float CENTIDEGREES_PER_RADIAN = 18_000f / MathF.PI;
    private const int SPAWN_MIN_X_METERS = -7;
    private const int SPAWN_MAX_X_METERS = 24;
    private const int SPAWN_MIN_ABS_Z_METERS = 2;
    private const int SPAWN_MAX_ABS_Z_METERS = 24;
    internal const float MOVEMENT_SPEED_METERS_PER_SECOND = 5f;
    internal const float SPRINT_SPEED_METERS_PER_SECOND = 8f;
    internal const float CROUCH_SPEED_METERS_PER_SECOND = 2.5f;
    internal const float DASH_SPEED_METERS_PER_SECOND = 15f;
    internal const long DASH_DURATION_MICROSECONDS = 200_000;
    internal const long DASH_COOLDOWN_MICROSECONDS = 1_000_000;
    internal const int DEFAULT_ADMISSION_CAPACITY = 1024;
    internal const int DEFAULT_MAX_COMMANDS_PER_TICK = 128;

    // Keep the spawn strips clear of the ramp and ring. Prefer the floor nearest the origin.
    private static readonly (int X, int Z)[] SpawnCells =
        (from z in Enumerable.Range(-SPAWN_MAX_ABS_Z_METERS, SPAWN_MAX_ABS_Z_METERS * 2 + 1)
         from x in Enumerable.Range(SPAWN_MIN_X_METERS, SPAWN_MAX_X_METERS - SPAWN_MIN_X_METERS + 1)
         where Math.Abs(z) >= SPAWN_MIN_ABS_Z_METERS
         orderby (x + 1) * (x + 1) + (z - SPAWN_MIN_ABS_Z_METERS) * (z - SPAWN_MIN_ABS_Z_METERS)
         select (x, z)).ToArray();
    private static readonly float HitboxReachSquared = CalculateHitboxReachSquared();

    private readonly Dictionary<WorldAdmission, WorldPlayer> _players = new();
    private PlayerPhysicsSimulation? _physics;
    private readonly IReadOnlyList<Vector3> _mapSpawns = Array.Empty<Vector3>();
    private int _spawnRotation;

    /// <summary>
    /// When false, joins and respawns ignore the map's spawn markers and use the origin search, as maps without
    /// markers do. Tests that script a walk from the origin turn it off; servers leave it on.
    /// </summary>
    internal bool UsesMapSpawns { get; set; } = true;
    private readonly CharacterCatalog _characters;
    private readonly int _maxCommandsPerTick;
    private readonly float _gravityMetersPerSecondSquared;
    private PlayerState[] _publishedPlayers = Array.Empty<PlayerState>();
    private long _lastPlayerId;
    private long _currentTick;
    private bool _stopped;
    private double _snapshotElapsedSeconds;
    private double _simulationTimeSeconds;

    private long SimulationTimeMicroseconds => checked((long)Math.Round(_simulationTimeSeconds * MICROSECONDS_PER_SECOND));

    public int RoomId { get; }
    public long CurrentTick => Interlocked.Read(ref _currentTick);
    public int PlayerCount => Volatile.Read(ref _publishedPlayers).Length;
    internal WorldCommandQueue Commands { get; }

    /// <summary>World-owned colliders. After startup only the owning world loop may access them.</summary>
    internal IReadOnlyList<Collider> Colliders { get; }

    /// <summary>The room's map from <see cref="GameMaps"/>, sent to clients in JoinAck.</summary>
    internal byte MapId { get; }

    /// <summary>Checksum of the loaded map JSON; zero for a flat room.</summary>
    internal uint MapChecksum { get; }

    internal GameWorld(int roomId, int admissionCapacity = DEFAULT_ADMISSION_CAPACITY,
        int maxCommandsPerTick = DEFAULT_MAX_COMMANDS_PER_TICK, TimeProvider? timeProvider = null,
        float gravityMetersPerSecondSquared = ServerOptions.DEFAULT_GRAVITY_METERS_PER_SECOND_SQUARED,
        byte mapId = GameMaps.FLAT, CharacterCatalog? characters = null)
    {
        _characters = characters ?? CharacterCatalog.Default;
        if (roomId < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(roomId));
        }
        if (maxCommandsPerTick < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCommandsPerTick));
        }
        RoomId = roomId;
        _maxCommandsPerTick = maxCommandsPerTick;
        _gravityMetersPerSecondSquared = gravityMetersPerSecondSquared;
        Commands = new WorldCommandQueue(admissionCapacity, timeProvider);
        MapId = mapId;
        if (mapId == GameMaps.FLAT)
        {
            Colliders = [new PlaneCollider(Vector3.Zero, FLOOR_SIDE_LENGTH_METERS, FLOOR_SIDE_LENGTH_METERS)];
        }
        else
        {
            MapResource map = MapResources.Load(mapId);
            Colliders = map.Colliders;
            MapChecksum = map.Checksum;
            _mapSpawns = map.Spawns;
            if (IsTeamWorld)
            {
                _teamSpawns = map.Markers.GroupBy(marker => marker.Team).ToDictionary(g => g.Key, g => g.ToArray());
                foreach (MatchTeam team in new[] { MatchTeam.Blue, MatchTeam.Red })
                {
                    if (!_teamSpawns.TryGetValue(team, out var markers) || markers.Length < JoinRoomRequest.TEAM_SIZE)
                    {
                        throw new InvalidDataException($"Insufficient spawns for {team}.");
                    }
                }
            }
        }
    }

    /// <summary>Creates a simulation from the room's static geometry and gravity. The caller owns and disposes it.</summary>
    internal PlayerPhysicsSimulation CreatePhysicsSimulation() => new(Colliders, _gravityMetersPerSecondSquared);

    /// <summary>Returns a defensive copy of the player states published after the last completed update.</summary>
    public PlayerState[] GetPlayers() => Volatile.Read(ref _publishedPlayers).ToArray();

    /// <summary>
    /// Writes the current animated world pose and oriented hitboxes for an active player into caller-owned storage.
    /// Only the owning world loop may call this method. A missing player leaves the destination unchanged.
    /// </summary>
    internal bool TryGetPlayerAnimationPose(long playerId, Span<AnimationBonePose> destination)
    {
        foreach ((WorldAdmission admission, WorldPlayer player) in _players)
        {
            if (player.State.PlayerId != playerId || !player.State.IsAlive || admission.IsDeparted || admission.Session.IsDisconnected)
            {
                continue;
            }

            player.GetShotPose().WriteBones(destination);
            return true;
        }
        return false;
    }

    /// <summary>Runs one synchronous update using a finite, positive delta in seconds. Only the owning world loop may call this method.</summary>
    internal void Tick(float deltaTimeSeconds)
    {
        WorldStageTimes unused = default;
        Tick(deltaTimeSeconds, false, ref unused);
    }

    /// <summary>Runs on the world loop. Adds timings to the caller's private accumulator when sampling is enabled.</summary>
    internal void Tick(float deltaTimeSeconds, bool isTimingEnabled, ref WorldStageTimes stageTimes)
    {
        if (!float.IsFinite(deltaTimeSeconds) || deltaTimeSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTimeSeconds));
        }
        if (_stopped)
        {
            throw new InvalidOperationException("The world has stopped.");
        }
        long completedTick = checked(_currentTick + 1);
        long stageStarted = isTimingEnabled ? Stopwatch.GetTimestamp() : 0;

        bool changed = false;
        for (int count = 0; count < _maxCommandsPerTick && Commands.TryDequeue(out WorldCommand command); count++)
        {
            WorldAdmission admission = command.Admission;
            switch (command.Type)
            {
                case WorldCommandType.Join:
                    if (admission.IsDeparted || admission.Session.IsDisconnected)
                    {
                        break;
                    }
                    long playerId = checked(_lastPlayerId + 1);
                    _physics ??= CreatePhysicsSimulation();
                    MatchTeam team = IsTeamWorld ? NextTeam() : MatchTeam.None;
                    SpawnMarker? marker = IsTeamWorld ? ChooseTeamSpawn(team) : null;
                    Vector3 spawn = IsTeamWorld
                        ? (marker ?? throw new InvalidDataException("No free team starting marker.")).Position
                        : UsesMapSpawns && _mapSpawns.Count > 0 ? ChooseMapSpawn() ?? FindSpawnPosition() : FindSpawnPosition();
                    if (IsSpawnBlockedByBarrier(spawn)) spawn = FindSpawnPosition();
                    BodyHandle body = _physics.AddPlayer(spawn);
                    admission.Movement.StartConnectionTimeout();
                    var profile = _characters[admission.Character ?? CharacterId.Bob];
                    var state = new PlayerState(playerId, admission.Session.SessionId, spawn)
                    {
                        Character = admission.Character ?? CharacterId.Bob,
                        Health = profile.MaxHealth
                    };
                    var joined = new WorldPlayer(body, state, profile);
                    if (IsTeamWorld)
                    {
                        joined.Team = team;
                        joined.YawCentidegrees = marker!.Value.YawCentidegrees;
                    }
                    _players.Add(admission, joined);
                    _lastPlayerId = playerId;
                    changed = true;
                    admission.Session.Send(PacketCodec.EncodeJoinAck(new JoinAck(RoomId, playerId, completedTick, spawn.X, spawn.Y, spawn.Z, MapId, MapChecksum)));
                    SendCombatScore(admission, joined);
                    break;
                case WorldCommandType.Leave:
                    if (_players.Remove(admission, out WorldPlayer? leaving))
                    {
                        if (leaving.State.IsAlive)
                        {
                            _physics!.RemovePlayer(leaving.Body);
                        }
                        changed = true;
                    }
                    Commands.Release(admission);
                    break;
                default:
                    throw new InvalidOperationException("Unknown world command.");
            }
        }

        // Lifecycle commands run first; movement never adds commands to the bounded Join/Leave queue.
        if (isTimingEnabled)
        {
            long simulationStarted = Stopwatch.GetTimestamp();
            stageTimes.LifecycleTicks += simulationStarted - stageStarted;
            stageStarted = simulationStarted;
        }
        _simulationTimeSeconds += deltaTimeSeconds;
        foreach (WorldAdmission admission in _players.Keys)
        {
            if (admission.Mode is (SnapshotMode.CombatFeedback or SnapshotMode.ScoredCombat) && !admission.IsDeparted &&
                !admission.Session.IsDisconnected && admission.Movement.HasConnectionTimedOut())
            {
                admission.Session.CloseInactiveConnection();
            }
        }
        bool rosterChanged = changed;
        if (IsTeamWorld)
        {
            UpdateTeamPhase(rosterChanged);
        }
        if (!IsTeamWorld || _teamPhase == MatchPhase.Playing)
        {
            changed |= TickBarriers();
            changed |= StepPhysics(deltaTimeSeconds, isTimingEnabled, ref stageTimes);
        }
        else
        {
            DiscardLobbyInput();
        }
        if (IsTeamWorld)
        {
            FinishAndPublishTeamMatch(rosterChanged);
        }
        if (isTimingEnabled)
        {
            stageTimes.SimulationTicks += Stopwatch.GetTimestamp() - stageStarted;
        }
        if (changed)
        {
            Volatile.Write(ref _publishedPlayers, _players.Values.Select(player => player.State).ToArray());
        }

        _snapshotElapsedSeconds += deltaTimeSeconds;
        if (_snapshotElapsedSeconds >= SNAPSHOT_INTERVAL_SECONDS)
        {
            _snapshotElapsedSeconds %= SNAPSHOT_INTERVAL_SECONDS;
            if (_players.Count > 0)
            {
                stageStarted = isTimingEnabled ? Stopwatch.GetTimestamp() : 0;
                BroadcastSnapshot(completedTick);
                if (isTimingEnabled)
                {
                    stageTimes.SnapshotTicks += Stopwatch.GetTimestamp() - stageStarted;
                }
            }
        }

        // Publish completion after simulation work; readers do not acquire ownership of world state.
        Interlocked.Exchange(ref _currentTick, completedTick);
    }

    /// <summary>
    /// A map spawn chosen by <see cref="SpawnSelector"/> against the living players, or null when players occupy
    /// every spawn. Only the world loop may call this, and the physics simulation must exist.
    /// </summary>
    private Vector3? ChooseMapSpawn()
    {
        Vector3[] living = _players.Values.Where(player => player.State.IsAlive).Select(player => player.State.Position).ToArray();
        int index = SpawnSelector.Select(_mapSpawns, living, HasTerrainLineOfSight, _spawnRotation);
        _spawnRotation = (_spawnRotation + 1) % _mapSpawns.Count;
        return index >= 0 ? _mapSpawns[index] : null;
    }

    private bool HasTerrainLineOfSight(Vector3 from, Vector3 to)
    {
        Vector3 offset = to - from;
        float distanceMeters = offset.Length();
        if (distanceMeters < 1e-3f)
        {
            return true;
        }
        float? hitMeters = _physics!.CastTerrainRay(from, offset / distanceMeters);
        return hitMeters is null || hitMeters.Value >= distanceMeters;
    }

    private Vector3 FindSpawnPosition()
    {
        // Block the integer grid points that would overlap a standing player's footprint.
        var occupied = new HashSet<(int X, int Z)>();
        var nearestCells = new HashSet<(int X, int Z)>();
        foreach (WorldPlayer player in _players.Values)
        {
            if (!player.State.IsAlive)
            {
                continue;
            }
            Vector3 foot = player.State.Position;
            bool outsideSpawnArea = MathF.Abs(foot.Y) >= PlayerPhysicsSimulation.PLAYER_HEIGHT_METERS ||
                foot.X < SPAWN_MIN_X_METERS - 1 || foot.X > SPAWN_MAX_X_METERS + 1 ||
                MathF.Abs(foot.Z) > SPAWN_MAX_ABS_Z_METERS + 1;
            if (outsideSpawnArea)
            {
                continue;
            }
            nearestCells.Add(((int)MathF.Round(foot.X), (int)MathF.Round(foot.Z)));
            int maxX = (int)MathF.Floor(foot.X + PlayerPhysicsSimulation.PLAYER_WIDTH_METERS);
            int maxZ = (int)MathF.Floor(foot.Z + PlayerPhysicsSimulation.PLAYER_DEPTH_METERS);
            for (int x = (int)MathF.Ceiling(foot.X - PlayerPhysicsSimulation.PLAYER_WIDTH_METERS); x <= maxX; x++)
            {
                for (int z = (int)MathF.Ceiling(foot.Z - PlayerPhysicsSimulation.PLAYER_DEPTH_METERS); z <= maxZ; z++)
                {
                    occupied.Add((x, z));
                }
            }
        }
        if (!occupied.Contains((0, 0)) && !IsSpawnBlockedByBarrier(Vector3.Zero))
        {
            return Vector3.Zero;
        }

        Vector3? crowdedFallback = null;
        Vector3? guardedFallback = null;
        foreach ((int x, int z) in SpawnCells)
        {
            var spawn = new Vector3(x, 0, z);
            if (IsSpawnBlockedByBarrier(spawn))
            {
                if (!nearestCells.Contains((x, z)))
                {
                    guardedFallback ??= spawn;
                }
                continue;
            }
            if (!occupied.Contains((x, z)))
            {
                return spawn;
            }
            if (crowdedFallback == null && !nearestCells.Contains((x, z)))
            {
                crowdedFallback = spawn;
            }
        }
        if (crowdedFallback.HasValue)
        {
            return crowdedFallback.Value;
        }
        // Even if barriers cover every free ground cell, the strips contain more cells than players.
        Vector3 fallback = guardedFallback ?? throw new InvalidOperationException("Spawn area exhausted.");
        while (IsSpawnBlockedByBarrier(fallback))
        {
            fallback.Y += BarrierState.HEIGHT_METERS;
        }
        return fallback;
    }

    private void BroadcastSnapshot(long serverTick)
    {
        var activePlayers = _players.Where(pair => !pair.Key.IsDeparted && !pair.Key.Session.IsDisconnected)
            .OrderBy(pair => pair.Value.State.PlayerId).ToArray();
        var positions = new WorldSnapshot(RoomId, serverTick, activePlayers.Select(pair =>
        {
            PlayerState state = pair.Value.State;
            return new SnapshotPlayer(state.PlayerId, state.Position.X, state.Position.Y, state.Position.Z);
        }).ToArray());

        byte[]? positionFrame = null;
        byte[]? animationFrame = null;
        byte[]? gaitFrame = null;
        byte[]? aimedGaitFrame = null;
        byte[]? characterFrame = null;
        byte[]? combatFrame = null;
        byte[]? locomotionFrame = null;
        long timeMicroseconds = SimulationTimeMicroseconds;
        foreach (var pair in activePlayers)
        {
            WorldAdmission admission = pair.Key;
            if (pair.Value.State.IsAlive)
            {
                pair.Value.ShotHistory.Record(timeMicroseconds, pair.Value.GetShotPose());
            }
            // Each format shares the replaceable snapshot slot; all records come from this tick.
            if (!admission.IsDeparted && !admission.Session.IsDisconnected)
            {
                if (admission.Movement.IsSkillHudSubscribed && admission.Character.HasValue)
                {
                    SendSkillHudIfChanged(admission, pair.Value, timeMicroseconds);
                }
                byte[] frame = admission.Mode switch
                {
                    SnapshotMode.ScoredCombat when admission.Character.HasValue => characterFrame ??= EncodeGaitSnapshot(positions, activePlayers, timeMicroseconds, SnapshotMode.ScoredCombat),
                    SnapshotMode.Locomotion or SnapshotMode.CombatFeedback or SnapshotMode.ScoredCombat => locomotionFrame ??= EncodeGaitSnapshot(positions, activePlayers, timeMicroseconds, SnapshotMode.Locomotion),
                    SnapshotMode.Combat => combatFrame ??= EncodeGaitSnapshot(positions, activePlayers, timeMicroseconds, SnapshotMode.Combat),
                    SnapshotMode.Gait => gaitFrame ??= EncodeGaitSnapshot(positions, activePlayers, timeMicroseconds, SnapshotMode.Gait),
                    SnapshotMode.AimedGait or SnapshotMode.AimedGaitWithShots => aimedGaitFrame ??= EncodeGaitSnapshot(positions, activePlayers, timeMicroseconds, SnapshotMode.AimedGait),
                    SnapshotMode.BonePoses => animationFrame ??= EncodeAnimationSnapshot(positions, activePlayers, timeMicroseconds),
                    _ => positionFrame ??= SnapshotCodec.Encode(positions)
                };
                admission.Session.SendSnapshot(frame);
            }
        }
    }

    private static byte[] EncodeGaitSnapshot(WorldSnapshot positions, KeyValuePair<WorldAdmission, WorldPlayer>[] activePlayers,
        long timeMicroseconds, SnapshotMode mode)
    {
        var gait = new GaitPlayer[activePlayers.Length];
        for (int index = 0; index < gait.Length; index++)
        {
            WorldPlayer player = activePlayers[index].Value;
            double cycles = player.WalkPhaseSeconds / AnimationRig.WALK_DURATION_SECONDS;
            uint phase = unchecked((uint)(ulong)(cycles * GaitPlayer.PHASE_UNITS_PER_CYCLE));
            AimAngles aim = player.Aim ?? new AimAngles(player.YawCentidegrees, 0);
            gait[index] = new GaitPlayer(player.State.PlayerId, player.YawCentidegrees, player.IsWalking, phase, aim,
                player.State.Health, player.State.Life, player.Mode, player.State.Character, player.MaxHealth);
        }
        var snapshot = new GaitWorldSnapshot(positions, timeMicroseconds, gait);
        return mode switch
        {
            SnapshotMode.ScoredCombat => GaitSnapshotCodec.EncodeCharacters(snapshot),
            SnapshotMode.Locomotion => GaitSnapshotCodec.EncodeLocomotion(snapshot),
            SnapshotMode.Combat => GaitSnapshotCodec.EncodeCombat(snapshot),
            _ => GaitSnapshotCodec.Encode(snapshot, mode == SnapshotMode.AimedGait)
        };
    }

    private static byte[] EncodeAnimationSnapshot(WorldSnapshot positions, KeyValuePair<WorldAdmission, WorldPlayer>[] activePlayers,
        long timeMicroseconds)
    {
        var poses = new AnimatedPlayer[activePlayers.Length];
        for (int index = 0; index < activePlayers.Length; index++)
        {
            WorldPlayer player = activePlayers[index].Value;
            var pitches = new short[AnimationRig.BONE_COUNT];
            AnimationRig.SampleWalk(player.WalkPhaseSeconds, player.IsWalking, pitches);
            poses[index] = new AnimatedPlayer(player.State.PlayerId, player.YawCentidegrees, pitches);
        }

        return AnimatedSnapshotCodec.Encode(new AnimatedWorldSnapshot(positions, timeMicroseconds, poses));
    }

    private bool StepPhysics(float deltaTimeSeconds, bool isTimingEnabled, ref WorldStageTimes stageTimes)
    {
        if (_physics is null || _players.Count == 0)
        {
            return false;
        }

        foreach ((WorldAdmission admission, WorldPlayer player) in _players)
        {
            if (!player.State.IsAlive || admission.IsDeparted || admission.Session.IsDisconnected)
            {
                continue;
            }

            Vector3 direction = admission.Movement.GetDirection(out AimAngles? aim, out MovementButtons buttons, out Vector3? dash);
            player.Aim = aim;
            SkillDefinition? dashSkill = player.QueuedSkillDash.HasValue ? player.Profile.Skill : null;
            Vector3 velocity = GetMovementVelocity(player, direction, buttons, player.QueuedSkillDash ?? dash, dashSkill, deltaTimeSeconds);
            player.QueuedSkillDash = null;
            player.HasMovementIntent = velocity != Vector3.Zero;
            _physics.SetHorizontalVelocity(player.Body, velocity.X, velocity.Z);
            if (player.IsJumping && _physics.GetMotion(player.Body).VerticalVelocityMetersPerSecond <= 0 &&
                _physics.HasGroundSupport(player.Body))
            {
                player.IsJumping = false;
            }
        }

        bool changed = false;
        // All targets have this tick's aim before any shot is resolved.
        foreach ((WorldAdmission admission, WorldPlayer player) in _players)
        {
            if (!player.State.IsAlive || admission.IsDeparted || admission.Session.IsDisconnected)
            {
                continue;
            }
            if (admission.Movement.TryTakeAction(out CameraRay? ray))
            {
                if (ray.HasValue && IsSpawnProtected(player))
                {
                    admission.Session.Send(ActionCodec.EncodeResult("Raycast rejected: spawn protection"));
                }
                else if (ray.HasValue)
                {
                    changed |= ResolveShot(admission, player, ray.Value);
                }
                else if (player.Mode != LocomotionMode.Crouch && !player.IsJumping &&
                    _gravityMetersPerSecondSquared > 0 && _physics.HasGroundSupport(player.Body))
                {
                    _physics.ApplyJumpImpulse(player.Body, _gravityMetersPerSecondSquared, deltaTimeSeconds);
                    player.IsJumping = true;
                }
            }
        }

        long physicsStarted = isTimingEnabled ? Stopwatch.GetTimestamp() : 0;
        _physics.Step(deltaTimeSeconds);
        if (isTimingEnabled)
        {
            stageTimes.PhysicsTicks += Stopwatch.GetTimestamp() - physicsStarted;
        }
        foreach ((WorldAdmission admission, WorldPlayer player) in _players)
        {
            if (admission.IsDeparted || admission.Session.IsDisconnected)
            {
                continue;
            }

            if (!player.State.IsAlive)
            {
                int rejectedShots = admission.Movement.DiscardDeadInput();
                for (int index = 0; index < rejectedShots; index++)
                {
                    admission.Session.Send(ActionCodec.EncodeResult("Raycast rejected: player is dead"));
                }
                if (SimulationTimeMicroseconds >= player.RespawnAtMicroseconds)
                {
                    // Insert after physics so the first published foot position is exactly the spawn point.
                    // Maps without spawn markers keep the original respawn at the origin.
                    SpawnMarker? marker = IsTeamWorld ? ChooseTeamSpawn(player.Team) : null;
                    if (IsTeamWorld && !marker.HasValue)
                    {
                        continue;
                    }
                    Vector3 respawn = marker?.Position ?? (UsesMapSpawns && _mapSpawns.Count > 0 ? ChooseMapSpawn() ?? Vector3.Zero : Vector3.Zero);
                    if (marker.HasValue)
                    {
                        player.YawCentidegrees = marker.Value.YawCentidegrees;
                        player.Aim = null;
                    }
                    if (IsSpawnBlockedByBarrier(respawn)) respawn = FindSpawnPosition();
                    player.Body = _physics.AddPlayer(respawn);
                    player.State = player.State with { Position = respawn, Health = player.MaxHealth, Life = player.State.Life + 1 };
                    player.ProtectedUntilMicroseconds = SimulationTimeMicroseconds + SPAWN_PROTECTION_MICROSECONDS;
                    changed = true;
                }
                continue;
            }

            Vector3 position = _physics.GetMotion(player.Body).FootPositionMeters;
            Vector3 travel = position - player.State.Position;
            UpdateAnimation(player, travel, deltaTimeSeconds);
            // Ignore micrometer-scale contact solver jitter at rest, including a player newly placed on the floor.
            if (travel.LengthSquared() > POSITION_TOLERANCE_METERS * POSITION_TOLERANCE_METERS)
            {
                player.State = player.State with { Position = position };
                changed = true;
            }
        }
        return changed;
    }

    private Vector3 GetMovementVelocity(WorldPlayer player, Vector3 direction, MovementButtons buttons,
        Vector3? dash, SkillDefinition? dashSkill, float deltaTimeSeconds)
    {
        if (_physics!.SetCrouched(player.Body, (buttons & MovementButtons.Crouch) != 0))
        {
            player.DashEndsAtMicroseconds = 0;
            player.Mode = LocomotionMode.Crouch;
            return direction * (player.WalkSpeed * CROUCH_SPEED_METERS_PER_SECOND / MOVEMENT_SPEED_METERS_PER_SECOND);
        }

        bool isSprinting = direction != Vector3.Zero && (buttons & MovementButtons.Sprint) != 0;
        player.Mode = isSprinting ? LocomotionMode.Sprint : LocomotionMode.Walk;
        Vector3 normalVelocity = direction * player.WalkSpeed * (isSprinting ? SPRINT_SPEED_METERS_PER_SECOND / MOVEMENT_SPEED_METERS_PER_SECOND : 1f);
        long tickStart = (long)Math.Round((_simulationTimeSeconds - deltaTimeSeconds) * MICROSECONDS_PER_SECOND);
        if (dash is Vector3 requestedDirection && tickStart >= player.NextDashAtMicroseconds)
        {
            float yaw = (player.Aim?.YawCentidegrees ?? player.YawCentidegrees) / CENTIDEGREES_PER_RADIAN;
            player.DashDirection = requestedDirection.LengthSquared() > 0f
                ? Vector3.Normalize(requestedDirection) : new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
            player.DashEndsAtMicroseconds = tickStart + DASH_DURATION_MICROSECONDS;
            player.DashSpeed = dashSkill?.DashSpeedMetersPerSecond ?? DASH_SPEED_METERS_PER_SECOND;
            player.DashCooldownMicroseconds = dashSkill?.CooldownMicroseconds ?? DASH_COOLDOWN_MICROSECONDS;
            player.NextDashAtMicroseconds = tickStart + player.DashCooldownMicroseconds;
        }
        long remainingMicroseconds = player.DashEndsAtMicroseconds - tickStart;
        if (remainingMicroseconds <= 0)
        {
            return normalVelocity;
        }

        // Weight the last partial tick so dash distance stays independent of the server tick rate.
        float dashFraction = (float)Math.Min(1, remainingMicroseconds / (deltaTimeSeconds * MICROSECONDS_PER_SECOND));
        player.Mode = LocomotionMode.Dash;
        return Vector3.Lerp(normalVelocity, player.DashDirection * player.DashSpeed, dashFraction);
    }

    private static void UpdateAnimation(WorldPlayer player, Vector3 travel, float deltaTimeSeconds)
    {
        var horizontalTravel = new Vector2(travel.X, travel.Z);
        float distanceMeters = horizontalTravel.Length();
        player.IsWalking = player.HasMovementIntent && distanceMeters > MIN_WALK_SPEED_METERS_PER_SECOND * deltaTimeSeconds;
        if (!player.IsWalking)
        {
            return;
        }

        double walkSeconds = distanceMeters / (double)MOVEMENT_SPEED_METERS_PER_SECOND;
        player.WalkPhaseSeconds += walkSeconds;
        player.YawCentidegrees = checked((short)MathF.Round(MathF.Atan2(travel.X, travel.Z) * CENTIDEGREES_PER_RADIAN));
    }

    private readonly record struct ShotHit(float DistanceMeters, WorldPlayer? Player = null,
        WorldAdmission? Admission = null, Vector3 Feet = default, int BoneIndex = 0);

    private bool ResolveShot(WorldAdmission firingAdmission, WorldPlayer shooter, CameraRay ray)
    {
        IWorldSession session = firingAdmission.Session;
        ShotPose current = shooter.GetShotPose();
        var shooterPose = new ShotPoseSample(current, current, 0f);
        if (ray.ViewTime is ShotViewTime time)
        {
            long now = SimulationTimeMicroseconds;
            if (time.ToMicroseconds > now || now - time.RenderMicroseconds > ShotPoseHistory.MAX_REWIND_MICROSECONDS ||
                time.ToMicroseconds - time.FromMicroseconds > ShotPoseHistory.MAX_BRACKET_MICROSECONDS ||
                !shooter.ShotHistory.TrySample(time, out shooterPose))
            {
                session.Send(ActionCodec.EncodeResult("Raycast rejected: render time unavailable"));
                return false;
            }
        }

        Vector3 camera = shooterPose.Feet + ray.Offset;
        long shotTime = ray.ViewTime?.RenderMicroseconds ?? SimulationTimeMicroseconds;
        Vector3 origin = camera;
        Vector3 direction = ray.Direction;
        ShotHit hit;
        if (ray.MuzzleOffset.HasValue || firingAdmission.Mode == SnapshotMode.ScoredCombat)
        {
            float crouchDrop = float.Lerp(shooterPose.From.CrouchDropMeters, shooterPose.To.CrouchDropMeters, shooterPose.Fraction);
            Vector3 chest = shooterPose.Feet + Vector3.UnitY * (AnimationRig.STANDING_CHEST_HEIGHT_METERS - crouchDrop);
            Vector3 right = Vector3.Cross(Vector3.UnitY, direction);
            right = right.LengthSquared() > 0f ? Vector3.Normalize(right) : Vector3.UnitX;
            origin = shooterPose.Feet + (ray.MuzzleOffset ?? EstimateMuzzleOffset(direction, right, crouchDrop));
            if (ray.MuzzleOffset.HasValue && !IsMuzzleWithinReach(origin - chest, direction))
            {
                session.Send(ActionCodec.EncodeResult("Raycast rejected: muzzle outside rifle reach"));
                return false;
            }
            Vector3 clearanceEnd = origin + direction * CameraRay.MUZZLE_CLEARANCE_METERS;
            if (IsBarrelObstructed(chest, origin, shotTime, shooter.State.PlayerId) ||
                IsBarrelObstructed(origin, clearanceEnd, shotTime, shooter.State.PlayerId))
            {
                session.Send(ActionCodec.EncodeResult(MUZZLE_OBSTRUCTED_RESULT));
                return false;
            }
            hit = CastMuzzleShot(shooter, ray, shotTime, camera, origin, out direction);
        }
        else
        {
            hit = CastShotRay(shooter, ray.ViewTime, shotTime, camera, direction, PlayerPhysicsSimulation.RAY_RANGE_METERS);
            if (hit.Player != null && TryBlockShoulderShot(shooter, shooterPose, shotTime,
                camera + direction * hit.DistanceMeters, out Vector3 cover))
            {
                Vector3 path = cover - camera;
                float distance = path.Length();
                direction = distance > 0f ? path / distance : ray.Direction;
                hit = new ShotHit(distance);
            }
        }

        bool dealtDamage = false;
        string result = "Raycast miss";
        if (float.IsFinite(hit.DistanceMeters))
        {
            Vector3 point = origin + direction * hit.DistanceMeters;
            string name = hit.Player != null ? $"player {hit.Player.State.PlayerId}" : "terrain";
            result = FormattableString.Invariant($"Raycast hit {name} at ({point.X:F2}, {point.Y:F2}, {point.Z:F2}), {hit.DistanceMeters:F2} m");
            if (IsTeamWorld && hit.Player != null && hit.Player.Team == shooter.Team)
            {
                result += " [Friendly]";
            }
            else if (hit.Player != null && IsSpawnProtected(hit.Player))
            {
                result += " [Protected]";
                Console.WriteLine($"[Hit] room={RoomId} shooter={shooter.State.PlayerId} target={hit.Player.State.PlayerId} zone=Protected");
            }
            else if (hit.Player != null && hit.Admission != null)
            {
                ApplyShotDamage(firingAdmission, shooter, hit.Admission, hit.Player);
                dealtDamage = true;
                if (hit.Admission.Mode is (SnapshotMode.CombatFeedback or SnapshotMode.ScoredCombat) &&
                    TryGetIncomingYaw(shooterPose.Feet - hit.Feet, direction, out short incomingYaw))
                {
                    hit.Admission.Session.Send(ActionCodec.EncodeDamageTaken(new DamageTaken(hit.Player.State.Life, incomingYaw)));
                }
                string bone = AnimationRig.Bones[hit.BoneIndex].Name;
                string zone = bone == "Head" ? "Head" : "Body";
                result += $" [{zone}]";
                Console.WriteLine($"[Hit] room={RoomId} shooter={shooter.State.PlayerId} target={hit.Player.State.PlayerId} zone={zone} bone={bone}");
            }
        }
        session.Send(ActionCodec.EncodeResult(result));
        BroadcastShot(firingAdmission, shooter.State.PlayerId);
        return dealtDamage;
    }

    // The server owns the torso and shot time. The rifle socket varies with the hand animation and recoil.
    private static bool IsMuzzleWithinReach(Vector3 barrelFromChest, Vector3 aim)
    {
        const float MAX_RIFLE_REACH_METERS = 1.35f;
        const float MAX_LATERAL_REACH_METERS = 0.75f;
        const float BACKWARD_TOLERANCE_METERS = 0.30f;
        float forward = Vector3.Dot(barrelFromChest, aim);
        Vector3 lateral = barrelFromChest - aim * forward;
        return barrelFromChest.LengthSquared() <= MAX_RIFLE_REACH_METERS * MAX_RIFLE_REACH_METERS &&
            forward >= -BACKWARD_TOLERANCE_METERS &&
            lateral.LengthSquared() <= MAX_LATERAL_REACH_METERS * MAX_LATERAL_REACH_METERS;
    }

    // Measured from the feet of a standing Bob. Headless bots and older scored clients have no animated socket.
    internal static Vector3 EstimateMuzzleOffset(Vector3 aim, Vector3 right, float crouchDropMeters)
    {
        const float RIGHT_METERS = 0.21f;
        const float STANDING_HEIGHT_METERS = 1.47f;
        const float FORWARD_METERS = 0.74f;
        return right * RIGHT_METERS + Vector3.UnitY * (STANDING_HEIGHT_METERS - crouchDropMeters) + aim * FORWARD_METERS;
    }

    private ShotHit CastMuzzleShot(WorldPlayer shooter, CameraRay ray, long shotTime,
        Vector3 camera, Vector3 muzzle, out Vector3 direction)
    {
        // A shoulder camera may sit behind the weapon. The weapon's range is measured from the socket.
        float aimRange = PlayerPhysicsSimulation.RAY_RANGE_METERS + Vector3.Distance(camera, muzzle);
        ShotHit sight = CastShotRay(shooter, ray.ViewTime, shotTime, camera, ray.Direction, aimRange);
        Vector3 aimPoint = camera + ray.Direction * Math.Min(sight.DistanceMeters, aimRange);
        Vector3 path = aimPoint - muzzle;
        bool isAheadOfMuzzle = Vector3.Dot(path, ray.Direction) > 0f &&
            path.LengthSquared() > POSITION_TOLERANCE_METERS * POSITION_TOLERANCE_METERS;
        direction = isAheadOfMuzzle ? Vector3.Normalize(path) : ray.Direction;
        return CastShotRay(shooter, ray.ViewTime, shotTime, muzzle, direction, PlayerPhysicsSimulation.RAY_RANGE_METERS);
    }

    private float CastCoverRay(Vector3 origin, Vector3 direction, long shotTime, long shooterId, float rangeMeters)
    {
        float terrain = _physics!.CastTerrainRay(origin, direction, includeBarriers: false, maxDistanceMeters: rangeMeters)
            ?? float.PositiveInfinity;
        return Math.Min(terrain, CastBarrierRay(origin, direction, shotTime, shooterId, rangeMeters));
    }

    private ShotHit CastShotRay(WorldPlayer shooter, ShotViewTime? viewTime, long shotTime,
        Vector3 origin, Vector3 direction, float rangeMeters)
    {
        var hit = new ShotHit(CastCoverRay(origin, direction, shotTime, shooter.State.PlayerId, rangeMeters));
        Span<RigidPose> boxes = stackalloc RigidPose[AnimationRig.BONE_COUNT];
        foreach ((WorldAdmission admission, WorldPlayer candidate) in _players)
        {
            if (candidate == shooter || !candidate.State.IsAlive || admission.IsDeparted || admission.Session.IsDisconnected)
            {
                continue;
            }

            ShotPoseSample targetSample;
            if (viewTime is ShotViewTime targetTime)
            {
                if (!candidate.ShotHistory.TrySample(targetTime, out targetSample))
                {
                    continue;
                }
            }
            else
            {
                ShotPose current = candidate.GetShotPose();
                targetSample = new ShotPoseSample(current, current, 0f);
            }
            Vector3 feet = targetSample.Feet;
            float alongSegment = Math.Clamp(Vector3.Dot(feet - origin, direction), 0f, Math.Min(hit.DistanceMeters, rangeMeters));
            if (Vector3.DistanceSquared(feet, origin + direction * alongSegment) > HitboxReachSquared)
            {
                continue;
            }

            targetSample.WriteBoxes(boxes);
            // Root is a transform only. Every other bone contributes its own oriented box.
            for (int index = 1; index < boxes.Length; index++)
            {
                Vector3 size = AnimationRig.Bones[index].BoxSize;
                var box = new Box(size.X, size.Y, size.Z);
                if (box.RayTest(boxes[index], origin, direction, out float distance, out _) &&
                    distance <= rangeMeters && distance < hit.DistanceMeters)
                {
                    hit = new ShotHit(distance, candidate, admission, feet, index);
                }
            }
        }
        return hit;
    }

    private static bool TryGetIncomingYaw(Vector3 towardShooter, Vector3 shotDirection, out short yawCentidegrees)
    {
        const float MIN_DIRECTION_LENGTH_SQUARED = 0.000001f;
        var direction = new Vector2(towardShooter.X, towardShooter.Z);
        if (direction.LengthSquared() < MIN_DIRECTION_LENGTH_SQUARED)
        {
            // Overlapping XZ positions can occur after respawn or while crossing. Use the incoming trajectory.
            direction = new Vector2(-shotDirection.X, -shotDirection.Z);
        }
        if (direction.LengthSquared() < MIN_DIRECTION_LENGTH_SQUARED)
        {
            yawCentidegrees = 0;
            return false;
        }
        yawCentidegrees = (short)MathF.Round(MathF.Atan2(direction.X, direction.Y) * CENTIDEGREES_PER_RADIAN);
        return true;
    }

    private bool IsSpawnProtected(WorldPlayer player) => SimulationTimeMicroseconds < player.ProtectedUntilMicroseconds;

    private static void SendCombatScore(WorldAdmission admission, WorldPlayer player)
    {
        if (admission.Mode == SnapshotMode.ScoredCombat)
        {
            admission.Session.Send(CombatScoreCodec.Encode(new CombatScore(player.Kills, player.Deaths, player.Assists)));
        }
    }

    private void ApplyShotDamage(WorldAdmission firingAdmission, WorldPlayer shooter, WorldAdmission targetAdmission, WorldPlayer target)
    {
        target.State = target.State with { Health = (ushort)Math.Max(0, target.State.Health - SHOT_DAMAGE) };
        if (target.State.IsAlive)
        {
            target.LastDamageByPlayerId[shooter.State.PlayerId] = SimulationTimeMicroseconds;
        }
        else
        {
            if (IsTeamWorld)
            {
                if (shooter.Team == MatchTeam.Blue)
                {
                    _blueKills++;
                }
                else
                {
                    _redKills++;
                }
                _teamStateDirty = true;
            }
            shooter.Kills++;
            target.Deaths++;
            SendCombatScore(firingAdmission, shooter);
            SendCombatScore(targetAdmission, target);
            foreach ((WorldAdmission admission, WorldPlayer contributor) in _players)
            {
                if (contributor != shooter && !admission.IsDeparted && !admission.Session.IsDisconnected &&
                    target.LastDamageByPlayerId.TryGetValue(contributor.State.PlayerId, out long lastDamage) &&
                    SimulationTimeMicroseconds - lastDamage <= ASSIST_WINDOW_MICROSECONDS)
                {
                    contributor.Assists++;
                    SendCombatScore(admission, contributor);
                }
            }
            target.LastDamageByPlayerId.Clear();
            target.ShotHistory.Clear();
            _physics!.RemovePlayer(target.Body);
            target.RespawnAtMicroseconds = SimulationTimeMicroseconds + RESPAWN_DELAY_MICROSECONDS;
            target.IsWalking = false;
            target.HasMovementIntent = false;
            target.IsJumping = false;
            target.Mode = LocomotionMode.Walk;
            target.DashEndsAtMicroseconds = 0;
            target.NextDashAtMicroseconds = 0;
            target.WalkPhaseSeconds = 0;
            target.YawCentidegrees = 0;
            target.Aim = null;
        }
    }

    private static float CalculateHitboxReachSquared()
    {
        // Joint-chain lengths plus the furthest box corner bound every possible pose about the feet.
        Span<float> jointReach = stackalloc float[AnimationRig.BONE_COUNT];
        float radius = 0f;
        for (int index = 0; index < jointReach.Length; index++)
        {
            AnimationBoneDefinition bone = AnimationRig.Bones[index];
            float parentReach = bone.ParentIndex < 0 ? 0f : jointReach[bone.ParentIndex];
            jointReach[index] = parentReach + bone.LocalPosition.Length();
            float boxReach = jointReach[index] + bone.BoxOffset.Length() + bone.BoxSize.Length() * 0.5f;
            radius = Math.Max(radius, boxReach);
        }
        return radius * radius;
    }

    private void BroadcastShot(WorldAdmission shooter, long playerId)
    {
        byte[]? frame = null;
        foreach (WorldAdmission observer in _players.Keys)
        {
            if (observer != shooter && observer.Mode is (SnapshotMode.AimedGaitWithShots or SnapshotMode.Combat or SnapshotMode.Locomotion or SnapshotMode.CombatFeedback or SnapshotMode.ScoredCombat) &&
                !observer.IsDeparted && !observer.Session.IsDisconnected)
            {
                // The shooter already predicted the animation. Remote shots use the reliable FIFO, not the snapshot slot.
                frame ??= ActionCodec.EncodeShotFired(new ShotFired(playerId, SimulationTimeMicroseconds));
                observer.Session.Send(frame);
            }
        }
    }

    // Only the world loop performs terminal cleanup, after its last update or on failure.
    internal void Shutdown()
    {
        Commands.Complete();
        _players.Clear();
        _barriers.Clear();
        _endedBarriers.Clear();
        _physics?.Dispose();
        _physics = null;
        Volatile.Write(ref _publishedPlayers, Array.Empty<PlayerState>());
        _stopped = true;
    }

    private sealed class WorldPlayer(BodyHandle body, PlayerState state, CharacterProfile profile)
    {
        private const int FULL_TURN_CENTIDEGREES = 36_000;
        private const int HALF_TURN_CENTIDEGREES = FULL_TURN_CENTIDEGREES / 2;
        private const int BACKWARD_THRESHOLD_CENTIDEGREES = 9_000;
        private const int MAX_HIP_TWIST_CENTIDEGREES = 7_500;

        internal MatchTeam Team { get; set; }
        internal int Kills { get; set; }
        internal int Deaths { get; set; }
        internal int Assists { get; set; }
        internal Dictionary<long, long> LastDamageByPlayerId { get; } = new();

        internal bool IsJumping { get; set; }
        internal bool HasReceivedBarrierRoster { get; set; }
        internal bool HasMovementIntent { get; set; }
        internal bool IsWalking { get; set; }
        internal LocomotionMode Mode { get; set; }
        internal Vector3 DashDirection { get; set; }
        internal long DashEndsAtMicroseconds { get; set; }
        internal long NextDashAtMicroseconds { get; set; }
        internal long NextSkillAtMicroseconds { get; set; }
        internal long DashCooldownMicroseconds { get; set; }
        internal SkillHudState? LastSkillHud { get; set; }
        internal double WalkPhaseSeconds { get; set; }
        internal short YawCentidegrees { get; set; }
        internal AimAngles? Aim { get; set; }
        internal long RespawnAtMicroseconds { get; set; }
        /// <summary>Simulation time when respawn protection ends; zero (never protected) until the first respawn.</summary>
        internal long ProtectedUntilMicroseconds { get; set; }
        internal CharacterProfile Profile { get; } = profile;
        internal float DashSpeed { get; set; }
        internal ushort MaxHealth => Profile.MaxHealth;
        internal float WalkSpeed => Profile.MoveSpeedMetersPerSecond;
        internal Vector3? QueuedSkillDash { get; set; }
        internal BodyHandle Body { get; set; } = body;
        internal PlayerState State { get; set; } = state;
        internal ShotPoseHistory ShotHistory { get; } = new();

        internal ShotPose GetShotPose()
        {
            short hipYaw = YawCentidegrees;
            double phase = WalkPhaseSeconds;
            if (Aim is AimAngles aim)
            {
                // Match the Unity box rig's hip twist, backward stride and independent torso aim.
                int relativeYaw = WrapYaw(YawCentidegrees - aim.YawCentidegrees);
                if (Math.Abs(relativeYaw) > BACKWARD_THRESHOLD_CENTIDEGREES)
                {
                    relativeYaw = WrapYaw(relativeYaw + HALF_TURN_CENTIDEGREES);
                    phase = -phase;
                }
                int twist = IsWalking ? Math.Clamp(relativeYaw, -MAX_HIP_TWIST_CENTIDEGREES, MAX_HIP_TWIST_CENTIDEGREES) : 0;
                hipYaw = (short)WrapYaw(aim.YawCentidegrees + twist);
            }
            return new ShotPose(State.Position, hipYaw, phase, IsWalking, Aim, Mode == LocomotionMode.Crouch);
        }

        private static int WrapYaw(int yaw) =>
            (yaw + FULL_TURN_CENTIDEGREES + HALF_TURN_CENTIDEGREES) % FULL_TURN_CENTIDEGREES - HALF_TURN_CENTIDEGREES;
    }
}

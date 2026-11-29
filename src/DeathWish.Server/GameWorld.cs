using System.Numerics;
using System.Diagnostics;
using BepuPhysics;
using BepuPhysics.Collidables;
using DeathWish.Protocol;
using DeathWish.Server.Physics;

namespace DeathWish.Server;

public sealed partial class GameWorld
{
    private const int SHOT_DAMAGE = 25;
    private const long RESPAWN_DELAY_MICROSECONDS = 5_000_000;
    private const double SNAPSHOT_INTERVAL_SECONDS = 0.1;
    private const double MICROSECONDS_PER_SECOND = 1_000_000;
    private const float FLOOR_SIDE_LENGTH_METERS = 100f;
    private const float MIN_WALK_SPEED_METERS_PER_SECOND = 0.05f;
    private const float CENTIDEGREES_PER_RADIAN = 18_000f / MathF.PI;
    private const int SPAWN_MIN_X_METERS = -7;
    private const int SPAWN_MAX_X_METERS = 24;
    private const int SPAWN_MIN_ABS_Z_METERS = 2;
    private const int SPAWN_MAX_ABS_Z_METERS = 24;
    internal const float MOVEMENT_SPEED_METERS_PER_SECOND = 5f;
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
    private readonly bool _isPhysicsLab;
    private PlayerPhysicsSimulation? _physics;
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

    internal GameWorld(int roomId, int admissionCapacity = DEFAULT_ADMISSION_CAPACITY,
        int maxCommandsPerTick = DEFAULT_MAX_COMMANDS_PER_TICK, TimeProvider? timeProvider = null,
        float gravityMetersPerSecondSquared = ServerOptions.DEFAULT_GRAVITY_METERS_PER_SECOND_SQUARED,
        bool isPhysicsLab = false)
    {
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
        _isPhysicsLab = isPhysicsLab;
        Colliders = isPhysicsLab
            ? PhysicsLabMap.LoadColliders()
            : [new PlaneCollider(Vector3.Zero, FLOOR_SIDE_LENGTH_METERS, FLOOR_SIDE_LENGTH_METERS)];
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
                    Vector3 spawn = FindSpawnPosition();
                    BodyHandle body = _physics.AddPlayer(spawn);
                    _players.Add(admission, new WorldPlayer(body, new PlayerState(playerId, admission.Session.SessionId, spawn)));
                    _lastPlayerId = playerId;
                    changed = true;
                    admission.Session.Send(PacketCodec.EncodeJoinAck(new JoinAck(RoomId, playerId, completedTick, spawn.X, spawn.Y, spawn.Z, _isPhysicsLab)));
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
        TickBarriers();
        changed |= StepPhysics(deltaTimeSeconds, isTimingEnabled, ref stageTimes);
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
        byte[]? combatFrame = null;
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
                byte[] frame = admission.Mode switch
                {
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
            gait[index] = new GaitPlayer(player.State.PlayerId, player.YawCentidegrees, player.IsWalking, phase, aim, player.State.Health, player.State.Life);
        }
        var snapshot = new GaitWorldSnapshot(positions, timeMicroseconds, gait);
        return mode == SnapshotMode.Combat ? GaitSnapshotCodec.EncodeCombat(snapshot) : GaitSnapshotCodec.Encode(snapshot, mode == SnapshotMode.AimedGait);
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

            Vector3 velocity = admission.Movement.GetDirection(out AimAngles? aim) * MOVEMENT_SPEED_METERS_PER_SECOND;
            player.Aim = aim;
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
                if (ray.HasValue)
                {
                    changed |= ResolveShot(admission, player, ray.Value);
                }
                else if (!player.IsJumping && _gravityMetersPerSecondSquared > 0 && _physics.HasGroundSupport(player.Body))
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
                    // Preserve the origin respawn unless a temporary wall occupies the player's standing volume.
                    Vector3 spawn = IsSpawnBlockedByBarrier(Vector3.Zero) ? FindSpawnPosition() : Vector3.Zero;
                    player.Body = _physics.AddPlayer(spawn);
                    player.State = player.State with { Position = spawn, Health = GaitPlayer.MAX_HEALTH, Life = player.State.Life + 1 };
                    changed = true;
                }
                continue;
            }

            Vector3 position = _physics.GetMotion(player.Body).FootPositionMeters;
            UpdateAnimation(player, position - player.State.Position, deltaTimeSeconds);
            if (position != player.State.Position)
            {
                player.State = player.State with { Position = position };
                changed = true;
            }
        }
        return changed;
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

    private bool ResolveShot(WorldAdmission firingAdmission, WorldPlayer shooter, CameraRay ray)
    {
        ClientSession session = firingAdmission.Session;
        Vector3 shooterFeet = shooter.State.Position;
        ShotPoseSample? historicalShooter = null;
        if (ray.ViewTime is ShotViewTime time)
        {
            long now = SimulationTimeMicroseconds;
            if (time.ToMicroseconds > now || now - time.RenderMicroseconds > ShotPoseHistory.MAX_REWIND_MICROSECONDS ||
                time.ToMicroseconds - time.FromMicroseconds > ShotPoseHistory.MAX_BRACKET_MICROSECONDS ||
                !shooter.ShotHistory.TrySample(time, out ShotPoseSample sample))
            {
                session.Send(ActionCodec.EncodeResult("Raycast rejected: render time unavailable"));
                return false;
            }
            shooterFeet = sample.Feet;
            historicalShooter = sample;
        }
        Vector3 origin = shooterFeet + ray.Offset;
        float? terrainDistance = _physics!.CastTerrainRay(origin, ray.Direction, includeBarriers: false);
        long shotTime = ray.ViewTime?.RenderMicroseconds ?? SimulationTimeMicroseconds;
        float closest = Math.Min(terrainDistance ?? float.PositiveInfinity, CastBarrierRay(origin, ray.Direction, shotTime));
        WorldPlayer? target = null;
        int hitBone = 0;
        Span<RigidPose> boxes = stackalloc RigidPose[AnimationRig.BONE_COUNT];
        foreach ((WorldAdmission admission, WorldPlayer candidate) in _players)
        {
            if (candidate == shooter || !candidate.State.IsAlive || admission.IsDeparted || admission.Session.IsDisconnected)
            {
                continue;
            }

            ShotPoseSample targetSample;
            if (ray.ViewTime is ShotViewTime targetTime)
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
            float projection = Vector3.Dot(feet - origin, ray.Direction);
            float alongSegment = Math.Clamp(projection, 0f, Math.Min(closest, PlayerPhysicsSimulation.RAY_RANGE_METERS));
            if (Vector3.DistanceSquared(feet, origin + ray.Direction * alongSegment) > HitboxReachSquared)
            {
                continue;
            }

            targetSample.WriteBoxes(boxes);
            // Root is a transform only. Every other bone contributes its own oriented box.
            for (int index = 1; index < boxes.Length; index++)
            {
                Vector3 size = AnimationRig.Bones[index].BoxSize;
                var box = new Box(size.X, size.Y, size.Z);
                if (box.RayTest(boxes[index], origin, ray.Direction, out float distance, out _) &&
                    distance <= PlayerPhysicsSimulation.RAY_RANGE_METERS && distance < closest)
                {
                    closest = distance;
                    target = candidate;
                    hitBone = index;
                }
            }
        }

        string result = "Raycast miss";
        if (float.IsFinite(closest))
        {
            Vector3 point = origin + ray.Direction * closest;
            if (target != null && TryBlockShoulderShot(shooter, historicalShooter, shotTime, point, out Vector3 coverPoint))
            {
                target = null;
                point = coverPoint;
                closest = Vector3.Distance(origin, coverPoint);
            }
            string name = target != null ? $"player {target.State.PlayerId}" : "terrain";
            result = FormattableString.Invariant($"Raycast hit {name} at ({point.X:F2}, {point.Y:F2}, {point.Z:F2}), {closest:F2} m");
            if (target != null)
            {
                ApplyShotDamage(target);
                string bone = AnimationRig.Bones[hitBone].Name;
                string zone = bone == "Head" ? "Head" : "Body";
                result += $" [{zone}]";
                Console.WriteLine($"[Hit] room={RoomId} shooter={shooter.State.PlayerId} target={target.State.PlayerId} zone={zone} bone={bone}");
            }
        }
        session.Send(ActionCodec.EncodeResult(result));
        BroadcastShot(firingAdmission, shooter.State.PlayerId);
        return target != null;
    }

    private void ApplyShotDamage(WorldPlayer target)
    {
        target.State = target.State with { Health = (byte)Math.Max(0, target.State.Health - SHOT_DAMAGE) };
        if (!target.State.IsAlive)
        {
            target.ShotHistory.Clear();
            _physics!.RemovePlayer(target.Body);
            target.RespawnAtMicroseconds = SimulationTimeMicroseconds + RESPAWN_DELAY_MICROSECONDS;
            target.IsWalking = false;
            target.HasMovementIntent = false;
            target.IsJumping = false;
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
            if (observer != shooter && observer.Mode is (SnapshotMode.AimedGaitWithShots or SnapshotMode.Combat) &&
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

    private sealed class WorldPlayer(BodyHandle body, PlayerState state)
    {
        private const int FULL_TURN_CENTIDEGREES = 36_000;
        private const int HALF_TURN_CENTIDEGREES = FULL_TURN_CENTIDEGREES / 2;
        private const int BACKWARD_THRESHOLD_CENTIDEGREES = 9_000;
        private const int MAX_HIP_TWIST_CENTIDEGREES = 7_500;

        internal bool IsJumping { get; set; }
        internal bool HasReceivedBarrierRoster { get; set; }
        internal bool HasMovementIntent { get; set; }
        internal bool IsWalking { get; set; }
        internal double WalkPhaseSeconds { get; set; }
        internal short YawCentidegrees { get; set; }
        internal AimAngles? Aim { get; set; }
        internal long RespawnAtMicroseconds { get; set; }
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
            return new ShotPose(State.Position, hipYaw, phase, IsWalking, Aim);
        }

        private static int WrapYaw(int yaw) =>
            (yaw + FULL_TURN_CENTIDEGREES + HALF_TURN_CENTIDEGREES) % FULL_TURN_CENTIDEGREES - HALF_TURN_CENTIDEGREES;
    }
}

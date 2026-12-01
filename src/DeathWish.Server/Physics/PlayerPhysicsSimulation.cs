using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Trees;
using BepuUtilities.Memory;

namespace DeathWish.Server.Physics;

/// <summary>Room-local simulation. Its owner must use it on one world thread and dispose it after the last step.</summary>
internal sealed partial class PlayerPhysicsSimulation : IDisposable
{
    internal const float PLAYER_WIDTH_METERS = 0.65f;
    internal const float PLAYER_HEIGHT_METERS = 1.8f;
    // The moving crouch clip is taller than the idle crouch. Allow room for both throughout the stance.
    internal const float CROUCHED_HEIGHT_METERS = 1.56f;
    internal const float PLAYER_DEPTH_METERS = 0.65f;
    private const float CLEARANCE_TOLERANCE_METERS = 0.001f;
    private const float FOOT_BEVEL_INSET_METERS = 0.08f;
    private const float FOOT_BEVEL_HEIGHT_METERS = 0.03f;
    private const int SOLVER_ITERATIONS = 8;
    private const int SUBSTEPS = 4;
    private const float DISABLED_SLEEP_THRESHOLD = -1;

    internal const float RAY_RANGE_METERS = 100f;
    private const float GROUND_PROBE_START_METERS = 0.12f;
    private const float GROUND_TOLERANCE_METERS = 0.035f;
    private const float MIN_SUPPORT_NORMAL_Y = 0.6f;
    private const float SOLE_X = PLAYER_WIDTH_METERS / 2 - FOOT_BEVEL_INSET_METERS;
    private const float SOLE_Z = PLAYER_DEPTH_METERS / 2 - FOOT_BEVEL_INSET_METERS;
    private static readonly Vector3[] SupportOffsets =
    [
        Vector3.Zero, new(-SOLE_X, 0, -SOLE_Z), new(-SOLE_X, 0, SOLE_Z),
        new(SOLE_X, 0, -SOLE_Z), new(SOLE_X, 0, SOLE_Z)
    ];

    private readonly BufferPool _pool = new();
    private readonly Simulation _simulation;
    private readonly TypedIndex _playerShape;
    private readonly float _centerHeightMeters;
    private readonly TypedIndex _crouchedShape;
    private readonly float _crouchedCenterHeightMeters;

    private readonly bool _usesArenaCylinder;

    public PlayerPhysicsSimulation(IReadOnlyList<Collider> staticColliders, float gravityMetersPerSecondSquared, bool usesArenaCylinder = false)
    {
        _simulation = Simulation.Create(_pool, new PlayerContactCallbacks(_barrierHandles),
            new GravityIntegrator(gravityMetersPerSecondSquared), new SolveDescription(SOLVER_ITERATIONS, SUBSTEPS));
        _usesArenaCylinder = usesArenaCylinder;
        if (usesArenaCylinder)
        {
            _playerShape = _simulation.Shapes.Add(new Cylinder(PLAYER_RADIUS_METERS, PLAYER_HEIGHT_METERS));
            _centerHeightMeters = PLAYER_HEIGHT_METERS / 2;
            _crouchedShape = _simulation.Shapes.Add(new Cylinder(PLAYER_RADIUS_METERS, CROUCHED_HEIGHT_METERS));
            _crouchedCenterHeightMeters = CROUCHED_HEIGHT_METERS / 2;
        }
        else
        {
            _playerShape = _simulation.Shapes.Add(CreatePlayerHull(PLAYER_HEIGHT_METERS, out _centerHeightMeters));
            _crouchedShape = _simulation.Shapes.Add(CreatePlayerHull(CROUCHED_HEIGHT_METERS, out _crouchedCenterHeightMeters));
        }

        foreach (Collider collider in staticColliders)
        {
            collider.RegisterStatic(_simulation);
        }
    }

    public BodyHandle AddPlayer(Vector3 footPositionMeters, float verticalVelocityMetersPerSecond = 0)
    {
        Vector3 center = footPositionMeters + Vector3.UnitY * _centerHeightMeters;
        // Zero inverse angular inertia keeps the player upright even with partial support.
        var inertia = new BodyInertia { InverseMass = 1 };
        var collidable = new CollidableDescription(_playerShape, ContinuousDetection.Continuous());
        return _simulation.Bodies.Add(BodyDescription.CreateDynamic(center,
            new BodyVelocity(Vector3.UnitY * verticalVelocityMetersPerSecond), inertia, collidable, DISABLED_SLEEP_THRESHOLD));
    }

    public void RemovePlayer(BodyHandle handle)
    {
        _simulation.Bodies.Remove(handle);
    }

    public void SetHorizontalVelocity(BodyHandle handle, float xMetersPerSecond, float zMetersPerSecond)
    {
        BodyReference body = _simulation.Bodies.GetBodyReference(handle);
        body.Velocity.Linear.X = xMetersPerSecond;
        body.Velocity.Linear.Z = zMetersPerSecond;
    }

    /// <summary>Applies the requested stance at the current feet and returns whether the player is now crouched.</summary>
    internal bool SetCrouched(BodyHandle handle, bool wantsCrouch)
    {
        BodyReference body = _simulation.Bodies.GetBodyReference(handle);
        bool isCrouched = body.Collidable.Shape.Packed == _crouchedShape.Packed;
        if (wantsCrouch == isCrouched)
        {
            return isCrouched;
        }

        if (!wantsCrouch)
        {
            // Sweep the whole newly occupied volume. A thin slab starting inside the crouched hull avoids floor contacts.
            Vector3 top = body.Pose.Position + Vector3.UnitY * (CROUCHED_HEIGHT_METERS - _crouchedCenterHeightMeters);
            var slab = new Box(PLAYER_WIDTH_METERS - 2 * CLEARANCE_TOLERANCE_METERS,
                2 * CLEARANCE_TOLERANCE_METERS, PLAYER_DEPTH_METERS - 2 * CLEARANCE_TOLERANCE_METERS);
            var pose = new RigidPose(top - Vector3.UnitY * CLEARANCE_TOLERANCE_METERS, Quaternion.Identity);
            var query = new StandClearanceQuery(_barrierHandles);
            _simulation.Sweep(slab, pose, new BodyVelocity(Vector3.UnitY),
                PLAYER_HEIGHT_METERS - CROUCHED_HEIGHT_METERS, _pool, ref query);
            if (query.IsBlocked)
            {
                return true;
            }
        }

        float centerDeltaMeters = _crouchedCenterHeightMeters - _centerHeightMeters;
        body.Pose.Position.Y += wantsCrouch ? centerDeltaMeters : -centerDeltaMeters;
        body.SetShape(wantsCrouch ? _crouchedShape : _playerShape);
        return wantsCrouch;
    }

    private struct StandClearanceQuery(HashSet<StaticHandle> barriers) : ISweepHitHandler
    {
        internal bool IsBlocked;

        public bool AllowTest(CollidableReference collidable) =>
            collidable.Mobility == CollidableMobility.Static && !barriers.Contains(collidable.StaticHandle);
        public bool AllowTest(CollidableReference collidable, int childIndex) => AllowTest(collidable);

        public void OnHit(ref float maximumT, float t, in Vector3 location, in Vector3 normal, CollidableReference collidable)
        {
            IsBlocked = true;
            maximumT = 0;
        }

        public void OnHitAtZeroT(ref float maximumT, CollidableReference collidable)
        {
            IsBlocked = true;
            maximumT = 0;
        }
    }

    internal bool HasGroundSupport(BodyHandle player)
    {
        Vector3 foot = GetMotion(player).FootPositionMeters;
        if (_usesArenaCylinder)
        {
            return FindGroundSupport(player, foot).Hit.HasValue;
        }
        foreach (Vector3 offset in SupportOffsets)
        {
            Vector3 start = foot + offset + Vector3.UnitY * GROUND_PROBE_START_METERS;
            var query = new ClosestTerrainHit(groundOnly: true);
            _simulation.RayCast(start, -Vector3.UnitY, GROUND_PROBE_START_METERS + GROUND_TOLERANCE_METERS, ref query);
            if (query.Hit.HasValue)
            {
                return true;
            }
        }
        return false;
    }

    internal void ApplyJumpImpulse(BodyHandle player, float gravityMetersPerSecondSquared, float deltaTimeSeconds)
    {
        BodyReference body = _simulation.Bodies.GetBodyReference(player);
        // Account for the first velocity integration in the discrete ballistic trajectory.
        float launchSpeed = MathF.Sqrt(2 * gravityMetersPerSecondSquared * PLAYER_HEIGHT_METERS);
        float deltaSpeed = launchSpeed + gravityMetersPerSecondSquared * deltaTimeSeconds / 2 - body.Velocity.Linear.Y;
        body.ApplyLinearImpulse(Vector3.UnitY * (deltaSpeed / body.LocalInertia.InverseMass));
    }

    internal float? CastTerrainRay(Vector3 origin, Vector3 direction, bool includeBarriers = true)
    {
        var query = new ClosestTerrainHit(groundOnly: false, includeBarriers ? null : _barrierHandles);
        _simulation.RayCast(origin, direction, RAY_RANGE_METERS, ref query);
        return query.Hit.HasValue ? query.Distance : null;
    }

    private struct ClosestTerrainHit(bool groundOnly, HashSet<StaticHandle>? excluded = null) : IRayHitHandler
    {
        internal CollidableReference? Hit;
        internal float Distance;

        public bool AllowTest(CollidableReference collidable) =>
            collidable.Mobility == CollidableMobility.Static && (excluded == null || !excluded.Contains(collidable.StaticHandle));

        public bool AllowTest(CollidableReference collidable, int childIndex) => AllowTest(collidable);

        public void OnRayHit(in RayData ray, ref float maximumT, float t, in Vector3 normal,
            CollidableReference collidable, int childIndex)
        {
            if (groundOnly && normal.Y < MIN_SUPPORT_NORMAL_Y)
            {
                return;
            }
            maximumT = t;
            Distance = t;
            Hit = collidable;
        }
    }

    public void Step(float deltaTimeSeconds)
    {
        if (_usesArenaCylinder)
        {
            StepArena(deltaTimeSeconds);
        }
        else
        {
            _simulation.Timestep(deltaTimeSeconds);
        }
    }

    public (Vector3 FootPositionMeters, float VerticalVelocityMetersPerSecond) GetMotion(BodyHandle handle)
    {
        BodyReference body = _simulation.Bodies.GetBodyReference(handle);
        float centerHeight = body.Collidable.Shape.Packed == _crouchedShape.Packed ? _crouchedCenterHeightMeters : _centerHeightMeters;
        return (body.Pose.Position - Vector3.UnitY * centerHeight, body.Velocity.Linear.Y);
    }

    private ConvexHull CreatePlayerHull(float heightMeters, out float centerHeightMeters)
    {
        float halfWidth = PLAYER_WIDTH_METERS / 2;
        float halfDepth = PLAYER_DEPTH_METERS / 2;
        Span<Vector3> corners = stackalloc Vector3[12];
        int index = 0;
        // The inset sole keeps the body's vertical leading face off the toe of an ascending triangle.
        for (int x = -1; x <= 1; x += 2)
        {
            for (int z = -1; z <= 1; z += 2)
            {
                corners[index++] = new Vector3(x * (halfWidth - FOOT_BEVEL_INSET_METERS), 0, z * (halfDepth - FOOT_BEVEL_INSET_METERS));
                corners[index++] = new Vector3(x * halfWidth, FOOT_BEVEL_HEIGHT_METERS, z * halfDepth);
                corners[index++] = new Vector3(x * halfWidth, heightMeters, z * halfDepth);
            }
        }

        var hull = new ConvexHull(corners, _pool, out Vector3 center);
        centerHeightMeters = center.Y;
        return hull;
    }

    public void Dispose()
    {
        _simulation.Dispose();
        _pool.Clear();
    }
}

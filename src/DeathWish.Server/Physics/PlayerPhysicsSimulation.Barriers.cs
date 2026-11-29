using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using DeathWish.Protocol;

namespace DeathWish.Server.Physics;

internal sealed partial class PlayerPhysicsSimulation
{
    private const float PLACEMENT_FLOOR_TOLERANCE_METERS = 0.015f;
    internal static readonly Box BarrierBox = new(BarrierState.WIDTH_METERS, BarrierState.HEIGHT_METERS, BarrierState.DEPTH_METERS);
    private readonly HashSet<StaticHandle> _barrierHandles = new();
    private TypedIndex? _barrierShape;

    /// <summary>On the world thread, sweeps the wall's footprint from the caster to its destination, then inserts it.</summary>
    internal bool TryAddBarrier(BodyHandle caster, in RigidPose pose, Vector3 forward, out StaticHandle handle)
    {
        // Ignore the small support penetration at a player's feet while still checking the entire top and both ends.
        var probe = new Box(BarrierState.WIDTH_METERS, BarrierState.HEIGHT_METERS - PLACEMENT_FLOOR_TOLERANCE_METERS,
            BarrierState.DEPTH_METERS);
        var start = new RigidPose(pose.Position - forward * BarrierState.PLACEMENT_DISTANCE_METERS +
            Vector3.UnitY * (PLACEMENT_FLOOR_TOLERANCE_METERS / 2), pose.Orientation);
        var query = new BarrierPlacementQuery(caster);
        _simulation.Sweep(probe, start, new BodyVelocity(forward), BarrierState.PLACEMENT_DISTANCE_METERS, _pool, ref query);
        if (query.IsBlocked)
        {
            handle = default;
            return false;
        }

        _barrierShape ??= _simulation.Shapes.Add(BarrierBox);
        handle = _simulation.Statics.Add(new StaticDescription(pose.Position, pose.Orientation, _barrierShape.Value));
        _barrierHandles.Add(handle);
        return true;
    }

    internal void RemoveBarrier(StaticHandle handle)
    {
        _simulation.Statics.Remove(handle);
        _barrierHandles.Remove(handle);
    }

    private struct BarrierPlacementQuery(BodyHandle caster) : ISweepHitHandler
    {
        internal bool IsBlocked;

        public bool AllowTest(CollidableReference collidable) =>
            collidable.Mobility == CollidableMobility.Static || collidable.BodyHandle.Value != caster.Value;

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
}

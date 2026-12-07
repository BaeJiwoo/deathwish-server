using System.Numerics;
using BepuPhysics;
using DeathWish.Protocol;
using DeathWish.Server.Physics;

namespace DeathWish.Server;

public sealed partial class GameWorld
{
    private readonly Dictionary<WorldAdmission, Barrier> _barriers = new();
    private readonly List<Barrier> _endedBarriers = new();

    // Run before shots and movement so every participant observes the same cast/expiry order within a tick.
    private bool TickBarriers()
    {
        long now = SimulationTimeMicroseconds;
        for (int index = _endedBarriers.Count - 1; index >= 0; index--)
        {
            if (_endedBarriers[index].EndedAtMicroseconds <= now - ShotPoseHistory.MAX_REWIND_MICROSECONDS)
            {
                _endedBarriers.RemoveAt(index);
            }
        }

        bool changed = false;
        foreach ((WorldAdmission owner, Barrier barrier) in _barriers)
        {
            if (now < barrier.EndedAtMicroseconds && !owner.IsDeparted && !owner.Session.IsDisconnected)
            {
                continue;
            }
            _physics!.RemoveBarrier(barrier.Handle);
            _barriers.Remove(owner);
            long ended = Math.Min(now, barrier.EndedAtMicroseconds);
            if (ended > now - ShotPoseHistory.MAX_REWIND_MICROSECONDS)
            {
                _endedBarriers.Add(barrier with { EndedAtMicroseconds = ended });
            }
            changed = true;
        }

        bool healthChanged = false;
        bool hasNewSubscriber = false;
        foreach ((WorldAdmission admission, WorldPlayer player) in _players)
        {
            if (admission.IsDeparted || admission.Session.IsDisconnected ||
                (!player.HasReceivedBarrierRoster && !admission.Movement.BarriersSubscribed))
            {
                continue;
            }
            hasNewSubscriber |= !player.HasReceivedBarrierRoster;
            if (!admission.Movement.TryTakeBarrierRequest(out short yaw, out bool equipped) || !player.State.IsAlive)
            {
                continue;
            }
            if (IsTeamWorld || player.Profile.Skill is not SkillDefinition skill)
            {
                continue;
            }
            switch (skill.Id)
            {
                case SkillId.Dash when equipped:
                    float radians = yaw / CENTIDEGREES_PER_RADIAN;
                    player.QueuedSkillDash = new Vector3(MathF.Sin(radians), 0, MathF.Cos(radians));
                    break;
                case SkillId.Recover when equipped && now >= player.NextSkillAtMicroseconds && player.State.Health < player.MaxHealth:
                    player.State = player.State with { Health = (ushort)Math.Min(player.MaxHealth, player.State.Health + skill.HealAmount) };
                    player.NextSkillAtMicroseconds = now + skill.CooldownMicroseconds;
                    healthChanged = true;
                    break;
                case SkillId.Barrier when now >= player.NextSkillAtMicroseconds && !_barriers.ContainsKey(admission):
                    if (TrySummonBarrier(admission, player, yaw, now))
                    {
                        player.NextSkillAtMicroseconds = now + skill.CooldownMicroseconds;
                        changed = true;
                    }
                    break;
            }
        }
        if (changed || hasNewSubscriber)
        {
            SendBarrierRoster(changed);
        }
        return healthChanged;
    }

    private void SendSkillHudIfChanged(WorldAdmission owner, WorldPlayer player, long now)
    {
        if (player.Profile.Skill is not SkillDefinition skill)
        {
            return;
        }
        long readyAt = player.NextSkillAtMicroseconds;
        long duration = skill.CooldownMicroseconds;
        if (skill.Id == SkillId.Dash)
        {
            readyAt = player.NextDashAtMicroseconds;
            duration = player.DashCooldownMicroseconds;
        }
        else if (skill.Id == SkillId.Barrier && _barriers.TryGetValue(owner, out Barrier barrier))
        {
            readyAt = Math.Max(readyAt, barrier.EndedAtMicroseconds);
            duration = Math.Max(duration, BarrierState.LIFETIME_MICROSECONDS);
        }

        long remaining = Math.Max(0, readyAt - now);
        SkillAvailability status = !player.State.IsAlive ? SkillAvailability.Eliminated :
            remaining > 0 ? SkillAvailability.CoolingDown :
            skill.Id == SkillId.Recover && player.State.Health == player.MaxHealth ? SkillAvailability.FullHealth :
            skill.Id == SkillId.Dash && player.Mode == LocomotionMode.Crouch ? SkillAvailability.Crouched :
            SkillAvailability.Ready;
        ushort tenths = status == SkillAvailability.CoolingDown ? ToTenths(remaining) : (ushort)0;
        ushort total = status == SkillAvailability.CoolingDown ? ToTenths(duration) : (ushort)0;
        SkillHudState? last = player.LastSkillHud;
        if (last != null && last.Availability == status && last.RemainingTenths == tenths && last.TotalTenths == total)
        {
            return;
        }
        var state = new SkillHudState(player.State.Character, skill.Id, status, tenths, total);
        player.LastSkillHud = state;
        owner.Session.Send(state.Encode());
    }

    private static ushort ToTenths(long microseconds)
    {
        const long MICROSECONDS_PER_TENTH = 100_000;
        return checked((ushort)((microseconds + MICROSECONDS_PER_TENTH - 1) / MICROSECONDS_PER_TENTH));
    }

    private bool TrySummonBarrier(WorldAdmission owner, WorldPlayer player, short yaw, long now)
    {
        var orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw / CENTIDEGREES_PER_RADIAN);
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, orientation);
        Vector3 center = player.State.Position + forward * BarrierState.PLACEMENT_DISTANCE_METERS +
            Vector3.UnitY * (BarrierState.HEIGHT_METERS / 2);
        var pose = new RigidPose(center, orientation);
        if (!_physics!.TryAddBarrier(player.Body, pose, forward, out StaticHandle handle))
        {
            return false;
        }
        long expires = checked(now + BarrierState.LIFETIME_MICROSECONDS);
        var state = new BarrierState(player.State.PlayerId, center.X, center.Y, center.Z, yaw, expires);
        _barriers.Add(owner, new Barrier(state, pose, handle, now, expires));
        return true;
    }

    private void SendBarrierRoster(bool hasChanges)
    {
        byte[]? frame = null;
        foreach ((WorldAdmission admission, WorldPlayer player) in _players)
        {
            if (admission.IsDeparted || admission.Session.IsDisconnected || !admission.Movement.BarriersSubscribed ||
                (!hasChanges && player.HasReceivedBarrierRoster))
            {
                continue;
            }
            frame ??= BarrierCodec.EncodeRoster(_barriers.Values.Select(barrier => barrier.State).OrderBy(state => state.OwnerId).ToArray());
            admission.Session.Send(frame);
            player.HasReceivedBarrierRoster = true;
        }
    }

    private bool IsSpawnBlockedByBarrier(Vector3 feet)
    {
        foreach (Barrier barrier in _barriers.Values)
        {
            Vector3 offset = feet - barrier.Pose.Position;
            const float HALF_HEIGHT = BarrierState.HEIGHT_METERS / 2;
            if (offset.Y >= HALF_HEIGHT || offset.Y + PlayerPhysicsSimulation.PLAYER_HEIGHT_METERS <= -HALF_HEIGHT)
            {
                continue;
            }
            // Test both pairs of horizontal separating axes (upright player and oriented wall).
            const float PLAYER_X = PlayerPhysicsSimulation.PLAYER_WIDTH_METERS / 2;
            const float PLAYER_Z = PlayerPhysicsSimulation.PLAYER_DEPTH_METERS / 2;
            const float WALL_X = BarrierState.WIDTH_METERS / 2;
            const float WALL_Z = BarrierState.DEPTH_METERS / 2;
            Vector3 right = Vector3.Transform(Vector3.UnitX, barrier.Pose.Orientation);
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, barrier.Pose.Orientation);
            if (MathF.Abs(offset.X) < PLAYER_X + MathF.Abs(right.X) * WALL_X + MathF.Abs(forward.X) * WALL_Z &&
                MathF.Abs(offset.Z) < PLAYER_Z + MathF.Abs(right.Z) * WALL_X + MathF.Abs(forward.Z) * WALL_Z &&
                MathF.Abs(Vector3.Dot(offset, right)) < WALL_X + MathF.Abs(right.X) * PLAYER_X + MathF.Abs(right.Z) * PLAYER_Z &&
                MathF.Abs(Vector3.Dot(offset, forward)) < WALL_Z + MathF.Abs(forward.X) * PLAYER_X + MathF.Abs(forward.Z) * PLAYER_Z)
            {
                return true;
            }
        }
        return false;
    }

    private float CastBarrierRay(Vector3 origin, Vector3 direction, long shotTime, long shooterId,
        float maxDistanceMeters = PlayerPhysicsSimulation.RAY_RANGE_METERS)
    {
        float closest = float.PositiveInfinity;
        foreach (Barrier barrier in _barriers.Values)
        {
            if (barrier.State.OwnerId == shooterId)
            {
                continue;
            }
            closest = Math.Min(closest, barrier.RayDistance(origin, direction, shotTime));
        }
        foreach (Barrier barrier in _endedBarriers)
        {
            if (barrier.State.OwnerId == shooterId)
            {
                continue;
            }
            closest = Math.Min(closest, barrier.RayDistance(origin, direction, shotTime));
        }
        return closest <= maxDistanceMeters ? closest : float.PositiveInfinity;
    }

    private bool IsBarrelObstructed(Vector3 start, Vector3 end, long shotTime, long shooterId)
    {
        if (_physics!.DoesTerrainObstructBarrel(start, end, CameraRay.BARREL_RADIUS_METERS))
        {
            return true;
        }
        foreach (Barrier barrier in _barriers.Values)
        {
            if (barrier.ObstructsBarrel(start, end, shotTime, shooterId))
            {
                return true;
            }
        }
        foreach (Barrier barrier in _endedBarriers)
        {
            if (barrier.ObstructsBarrel(start, end, shotTime, shooterId))
            {
                return true;
            }
        }
        return false;
    }

    // Older camera-only clients have no muzzle socket. Preserve their torso-to-target barrier check.
    private bool TryBlockShoulderShot(WorldPlayer shooter, ShotPoseSample sample, long shotTime,
        Vector3 hitPoint, out Vector3 coverPoint)
    {
        coverPoint = default;
        if (_barriers.Count == 0 && _endedBarriers.Count == 0)
        {
            return false;
        }
        Span<RigidPose> boxes = stackalloc RigidPose[AnimationRig.BONE_COUNT];
        sample.WriteBoxes(boxes);
        const int TORSO_BONE_INDEX = 1;
        Vector3 origin = boxes[TORSO_BONE_INDEX].Position;
        Vector3 path = hitPoint - origin;
        float length = path.Length();
        if (length <= 0)
        {
            return false;
        }
        Vector3 direction = path / length;
        float distance = CastBarrierRay(origin, direction, shotTime, shooter.State.PlayerId, length);
        if (distance >= length)
        {
            return false;
        }
        coverPoint = origin + direction * distance;
        return true;
    }

    private readonly record struct Barrier(BarrierState State, RigidPose Pose, StaticHandle Handle,
        long StartedAtMicroseconds, long EndedAtMicroseconds)
    {
        internal bool ObstructsBarrel(Vector3 start, Vector3 end, long shotTime, long shooterId)
        {
            if (State.OwnerId == shooterId || shotTime < StartedAtMicroseconds || shotTime >= EndedAtMicroseconds)
            {
                return false;
            }
            Quaternion inverse = Quaternion.Conjugate(Pose.Orientation);
            Vector3 a = Vector3.Transform(start - Pose.Position, inverse);
            Vector3 b = Vector3.Transform(end - Pose.Position, inverse);
            var half = new Vector3(BarrierState.WIDTH_METERS, BarrierState.HEIGHT_METERS, BarrierState.DEPTH_METERS) * 0.5f;
            Vector3 bounds = half + new Vector3(CameraRay.BARREL_RADIUS_METERS);
            if (Vector3.GreaterThanAny(Vector3.Min(a, b), bounds) || Vector3.LessThanAny(Vector3.Max(a, b), -bounds))
            {
                return false;
            }

            // Distance squared to a box is convex along a segment. Bisect its derivative to
            // test the capsule against the rounded edges as well as the flat barrier faces.
            const int BISECTION_STEPS = 20;
            Vector3 delta = b - a;
            float lo = 0f;
            float hi = 1f;
            for (int i = 0; i < BISECTION_STEPS; i++)
            {
                float t = (lo + hi) * 0.5f;
                Vector3 point = a + delta * t;
                Vector3 offset = point - Vector3.Clamp(point, -half, half);
                if (offset.LengthSquared() <= CameraRay.BARREL_RADIUS_METERS * CameraRay.BARREL_RADIUS_METERS)
                {
                    return true;
                }
                if (Vector3.Dot(offset, delta) < 0f)
                {
                    lo = t;
                }
                else
                {
                    hi = t;
                }
            }
            return Vector3.DistanceSquared(a, Vector3.Clamp(a, -half, half)) <= CameraRay.BARREL_RADIUS_METERS * CameraRay.BARREL_RADIUS_METERS ||
                Vector3.DistanceSquared(b, Vector3.Clamp(b, -half, half)) <= CameraRay.BARREL_RADIUS_METERS * CameraRay.BARREL_RADIUS_METERS;
        }

        internal float RayDistance(Vector3 origin, Vector3 direction, long shotTime)
        {
            if (shotTime < StartedAtMicroseconds || shotTime >= EndedAtMicroseconds)
            {
                return float.PositiveInfinity;
            }
            return PlayerPhysicsSimulation.BarrierBox.RayTest(Pose, origin, direction, out float distance, out _)
                ? distance : float.PositiveInfinity;
        }
    }
}

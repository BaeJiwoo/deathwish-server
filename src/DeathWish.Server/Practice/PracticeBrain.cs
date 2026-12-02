using System.Numerics;
using DeathWish.Protocol;

namespace DeathWish.Server;

internal readonly record struct PracticeInput(MoveInput Movement, AimAngles Aim, bool Jump, CameraRay? Ray);

/// <summary>One bot's decision state. Its owner supplies published room snapshots and serializes calls.</summary>
internal sealed class PracticeBrain
{
    private const int FIRST_SHOT_DELAY_MS = 500;
    private const int SHOT_JITTER_MS = 240;
    private const int BLOCKED_TARGET_DELAY_MS = 1500;
    private const int MIN_STEER_INTERVAL_MS = 700;
    private const int MAX_STEER_INTERVAL_MS = 2200;
    private const float TORSO_HEIGHT_METERS = 1.18f;
    private const float CENTIDEGREES_PER_RADIAN = 18000f / MathF.PI;
    private const float RANGE_TOLERANCE_METERS = 3;
    private const float MIN_AIM_ERROR_METERS = 0.12f;
    private const float AIM_ERROR_PER_METER = 0.023f;

    private sealed record Style(string Name, float RangeMeters, float Strafe, MovementButtons Stance,
        int ShotIntervalMs, int JumpIntervalMs, int DashIntervalMs);

    private static readonly Style[] Styles =
    [
        new("Rusher",       3, 0.25f, MovementButtons.Sprint,  980,    0,    0),
        new("Jumper",       6, 0.70f, MovementButtons.None,   1100, 2400,    0),
        new("Flanker",     10, 1.00f, MovementButtons.Sprint, 1200,    0,    0),
        new("Skirmisher",   7, 0.85f, MovementButtons.None,   1050,    0, 4400),
        new("Marksman",    17, 0.30f, MovementButtons.Crouch, 1350,    0,    0),
        new("Strafer",      9, 1.20f, MovementButtons.None,    950,    0,    0),
        new("Scout",       13, 0.75f, MovementButtons.Sprint, 1400, 5200,    0),
        new("Ambusher",     8, 0.50f, MovementButtons.Crouch, 1050,    0, 6500),
        new("Raider",       4, 0.50f, MovementButtons.Sprint, 1150, 4500, 5600)
    ];

    private readonly Random _random;
    private readonly Style _style;
    private long _nextShotMs;
    private long _nextSteerMs;
    private long _nextJumpMs;
    private long _nextDashMs;
    private long _blockedTargetId;
    private long _blockedUntilMs;
    private long _lastShotTargetId;
    private uint _sequence;
    private float _side = 1;
    private Vector2 _wander = Vector2.UnitX;

    internal static int Count => Styles.Length;
    internal string Name => _style.Name;

    internal PracticeBrain(int styleIndex, int? seed = null)
    {
        _style = Styles[styleIndex];
        _random = new Random(seed ?? Random.Shared.Next());
        _nextShotMs = FIRST_SHOT_DELAY_MS + _random.Next(_style.ShotIntervalMs);
        _nextJumpMs = _random.Next(_style.JumpIntervalMs + 1);
        _nextDashMs = _random.Next(_style.DashIntervalMs + 1);
    }

    internal void OnRayResult(string result, long nowMs)
    {
        if (result.StartsWith("Raycast hit terrain", StringComparison.Ordinal) || result == GameWorld.MUZZLE_OBSTRUCTED_RESULT)
        {
            _blockedTargetId = _lastShotTargetId;
            _blockedUntilMs = nowMs + BLOCKED_TARGET_DELAY_MS;
            _nextSteerMs = nowMs;
        }
    }

    internal PracticeInput? Think(GaitWorldSnapshot snapshot, long playerId, long nowMs)
    {
        int selfIndex = 0;
        while (selfIndex < snapshot.Players.Count && snapshot.Players[selfIndex].PlayerId != playerId)
        {
            selfIndex++;
        }
        if (selfIndex == snapshot.Players.Count || snapshot.Players[selfIndex].Health == 0)
        {
            return null;
        }
        if (nowMs >= _nextSteerMs)
        {
            _side = _random.Next(2) == 0 ? -1 : 1;
            float bearing = _random.NextSingle() * MathF.Tau;
            _wander = new Vector2(MathF.Sin(bearing), MathF.Cos(bearing));
            _nextSteerMs = nowMs + _random.Next(MIN_STEER_INTERVAL_MS, MAX_STEER_INTERVAL_MS);
        }

        Vector3 self = Feet(snapshot.Positions.Players[selfIndex]);
        int target = FindTarget(snapshot, selfIndex, self, nowMs < _blockedUntilMs ? _blockedTargetId : 0);
        var aimDirection = new Vector3(_wander.X, 0, _wander.Y);
        Vector2 movement = _wander;
        MovementButtons buttons = MovementButtons.None;
        float eyeHeightMeters = TORSO_HEIGHT_METERS - CrouchDrop(snapshot.Players[selfIndex]);
        CameraRay? ray = null;
        if (target >= 0)
        {
            Vector3 delta = Feet(snapshot.Positions.Players[target]) - self;
            delta.Y += TORSO_HEIGHT_METERS - CrouchDrop(snapshot.Players[target]) - eyeHeightMeters;
            Vector2 horizontal = new(delta.X, delta.Z);
            float distanceMeters = horizontal.Length();
            Vector2 forward = distanceMeters > 0 ? horizontal / distanceMeters : _wander;
            Vector2 tangent = new(forward.Y, -forward.X);
            float approach = Math.Clamp((distanceMeters - _style.RangeMeters) / RANGE_TOLERANCE_METERS, -1f, 1f);
            movement = forward * approach + tangent * (_side * _style.Strafe) + _wander * 0.25f;
            buttons = _style.Stance == MovementButtons.Crouch && approach > 0.75f ? MovementButtons.None : _style.Stance;

            float spreadMeters = MIN_AIM_ERROR_METERS + AIM_ERROR_PER_METER * distanceMeters;
            delta += new Vector3(tangent.X, 0, tangent.Y) * ((_random.NextSingle() * 2 - 1) * spreadMeters);
            delta.Y += (_random.NextSingle() - 0.5f) * spreadMeters;
            if (delta.LengthSquared() > 0)
            {
                aimDirection = Vector3.Normalize(delta);
            }
            if (nowMs >= _nextShotMs)
            {
                long time = snapshot.ServerTimeMicroseconds;
                Vector3 eye = Vector3.UnitY * eyeHeightMeters;
                var right = new Vector3(forward.Y, 0f, -forward.X);
                Vector3 muzzle = GameWorld.EstimateMuzzleOffset(aimDirection, right, CrouchDrop(snapshot.Players[selfIndex]));
                ray = new CameraRay(eye, aimDirection, new ShotViewTime(time, time, time), muzzle);
                _lastShotTargetId = snapshot.Players[target].PlayerId;
                _nextShotMs = nowMs + _style.ShotIntervalMs + _random.Next(SHOT_JITTER_MS);
            }
        }

        movement /= Math.Max(1, movement.Length());
        if (_style.DashIntervalMs > 0 && nowMs >= _nextDashMs)
        {
            buttons |= MovementButtons.Dash;
            _nextDashMs = nowMs + _style.DashIntervalMs;
        }
        bool jump = _style.JumpIntervalMs > 0 && nowMs >= _nextJumpMs;
        if (jump)
        {
            _nextJumpMs = nowMs + _style.JumpIntervalMs;
        }
        var aim = new AimAngles((short)MathF.Round(MathF.Atan2(aimDirection.X, aimDirection.Z) * CENTIDEGREES_PER_RADIAN),
            (short)MathF.Round(-MathF.Asin(Math.Clamp(aimDirection.Y, -1, 1)) * CENTIDEGREES_PER_RADIAN));
        return new PracticeInput(new MoveInput(_sequence++, movement.X, movement.Y, buttons), aim, jump, ray);
    }

    private static int FindTarget(GaitWorldSnapshot snapshot, int selfIndex, Vector3 self, long blockedTargetId)
    {
        int nearest = -1;
        float nearestSquared = float.PositiveInfinity;
        for (int i = 0; i < snapshot.Players.Count; i++)
        {
            var candidate = snapshot.Players[i];
            if (i == selfIndex || candidate.Health == 0 || candidate.PlayerId == blockedTargetId)
            {
                continue;
            }
            float squared = Vector3.DistanceSquared(self, Feet(snapshot.Positions.Players[i]));
            if (squared < nearestSquared)
            {
                nearestSquared = squared;
                nearest = i;
            }
        }
        return nearest;
    }

    private static Vector3 Feet(SnapshotPlayer player) => new(player.X, player.Y, player.Z);

    private static float CrouchDrop(GaitPlayer player) =>
        player.Mode == LocomotionMode.Crouch ? AnimationRig.GetCrouchDropMeters(player.IsWalking) : 0;
}

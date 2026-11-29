using System.Numerics;
using BepuPhysics;
using DeathWish.Protocol;

namespace DeathWish.Server;

internal readonly record struct ShotPose(Vector3 Feet, short HipYaw, double PhaseSeconds, bool IsWalking, AimAngles? Aim,
    bool IsCrouched = false)
{
    internal float CrouchDropMeters => IsCrouched ? AnimationRig.GetCrouchDropMeters(IsWalking) : 0f;

    internal void WriteBones(Span<AnimationBonePose> bones)
    {
        Span<short> pitches = stackalloc short[AnimationRig.BONE_COUNT];
        AnimationRig.SampleWalk(PhaseSeconds, IsWalking, pitches);
        AnimationRig.ApplyCrouchPitches(pitches, CrouchDropMeters);
        AnimationRig.GetWorldPose(Feet, HipYaw, pitches, bones, Aim, CrouchDropMeters);
    }
}

internal readonly record struct ShotPoseSample(ShotPose From, ShotPose To, float Fraction)
{
    internal Vector3 Feet => Vector3.Lerp(From.Feet, To.Feet, Fraction);

    internal void WriteBoxes(Span<RigidPose> boxes)
    {
        Span<AnimationBonePose> first = stackalloc AnimationBonePose[AnimationRig.BONE_COUNT];
        From.WriteBones(first);
        if (Fraction == 0)
        {
            for (int index = 1; index < first.Length; index++)
            {
                boxes[index] = new RigidPose(first[index].BoxCenter, first[index].Rotation);
            }
            return;
        }

        Span<AnimationBonePose> second = stackalloc AnimationBonePose[AnimationRig.BONE_COUNT];
        To.WriteBones(second);
        // Rebuild joint positions from their parents so turning between snapshots preserves limb lengths.
        Span<Vector3> joints = stackalloc Vector3[AnimationRig.BONE_COUNT];
        joints[0] = Feet;
        boxes[0] = new RigidPose(Feet, Quaternion.Slerp(first[0].Rotation, second[0].Rotation, Fraction));
        float crouchDropMeters = float.Lerp(From.CrouchDropMeters, To.CrouchDropMeters, Fraction);
        for (int index = 1; index < first.Length; index++)
        {
            AnimationBoneDefinition bone = AnimationRig.Bones[index];
            int parent = bone.ParentIndex;
            joints[index] = joints[parent] + Vector3.Transform(AnimationRig.GetLocalPosition(index, crouchDropMeters),
                boxes[parent].Orientation);
            Quaternion rotation = Quaternion.Slerp(first[index].Rotation, second[index].Rotation, Fraction);
            Vector3 center = joints[index] + Vector3.Transform(bone.BoxOffset, rotation);
            boxes[index] = new RigidPose(center, rotation);
        }
    }
}

/// <summary>World-loop-owned history of one life. Records only poses at the times actually published to clients.</summary>
internal sealed class ShotPoseHistory
{
    internal const long MAX_REWIND_MICROSECONDS = 250_000;
    internal const long MAX_BRACKET_MICROSECONDS = 300_000;
    // At 10 snapshots/s, eight slots cover the rewind window plus the oldest interpolation endpoint.
    private const int SNAPSHOT_CAPACITY = 8;
    private readonly (long Time, ShotPose Pose)[] _frames = new (long, ShotPose)[SNAPSHOT_CAPACITY];
    private int _next;
    private int _count;

    internal void Record(long timeMicroseconds, ShotPose pose)
    {
        _frames[_next] = (timeMicroseconds, pose);
        _next = (_next + 1) % SNAPSHOT_CAPACITY;
        _count = Math.Min(_count + 1, SNAPSHOT_CAPACITY);
    }

    internal void Clear()
    {
        _count = 0;
        _next = 0;
    }

    internal bool TrySample(ShotViewTime time, out ShotPoseSample sample)
    {
        sample = default;
        long from = time.FromMicroseconds;
        long to = time.ToMicroseconds;
        if (!TryGet(from, out ShotPose first))
        {
            return false;
        }
        if (from == to)
        {
            sample = new ShotPoseSample(first, first, 0f);
            return true;
        }
        if (!TryGet(to, out ShotPose second))
        {
            return false;
        }
        float fraction = (float)((time.RenderMicroseconds - from) / (double)(to - from));
        sample = new ShotPoseSample(first, second, fraction);
        return true;
    }

    private bool TryGet(long timeMicroseconds, out ShotPose pose)
    {
        for (int index = 0; index < _count; index++)
        {
            if (_frames[index].Time == timeMicroseconds)
            {
                pose = _frames[index].Pose;
                return true;
            }
        }
        pose = default;
        return false;
    }
}

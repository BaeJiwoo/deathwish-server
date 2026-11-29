using System;
using System.IO;

namespace DeathWish.Protocol;

[Flags]
public enum MovementButtons : byte
{
    None = 0,
    Sprint = 1,
    Crouch = 2,
    Dash = 4
}

public readonly struct MoveInput
{
    private const uint SEQUENCE_HALF_RANGE = 0x80000000;

    public uint Sequence { get; }
    public float X { get; }
    public float Z { get; }
    public MovementButtons Buttons { get; }

    public MoveInput(uint sequence, float x, float z)
        : this(sequence, x, z, MovementButtons.None)
    {
    }

    public MoveInput(uint sequence, float x, float z, MovementButtons buttons)
    {
        Sequence = sequence;
        X = x;
        Z = z;
        Buttons = buttons;
    }

    public void Validate()
    {
        if ((Buttons & ~(MovementButtons.Sprint | MovementButtons.Crouch | MovementButtons.Dash)) != 0)
        {
            throw new InvalidDataException("Unknown movement buttons.");
        }
        if (float.IsNaN(X) || float.IsInfinity(X) || X < -1 || X > 1 ||
            float.IsNaN(Z) || float.IsInfinity(Z) || Z < -1 || Z > 1)
        {
            throw new InvalidDataException("Movement components must be finite and within [-1, 1].");
        }
    }

    public static bool IsNewerSequence(uint candidate, uint previous)
    {
        uint distance = unchecked(candidate - previous);
        return distance != 0 && distance < SEQUENCE_HALF_RANGE;
    }
}

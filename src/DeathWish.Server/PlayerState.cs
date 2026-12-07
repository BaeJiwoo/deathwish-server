using System.Numerics;
using DeathWish.Protocol;

namespace DeathWish.Server;

/// <summary>A copied player state. Player IDs are positive, unique within one world run, and never reused in that run.</summary>
public readonly record struct PlayerState(long PlayerId, Guid SessionId, Vector3 Position)
{
    public CharacterId Character { get; init; }
    public ushort Health { get; init; } = GaitPlayer.MAX_HEALTH;
    public uint Life { get; init; }
    public bool IsAlive => Health > 0;
}

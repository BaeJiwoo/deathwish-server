using System.Net;
using DeathWish.Protocol;

namespace DeathWish.Server;

public sealed class ServerOptions
{
    public const string DefaultAddress = "127.0.0.1";
    public const int DefaultPort = 7777;
    public const int DefaultRoomCount = 2;
    public const int DefaultTickRate = 30;
    public const float DEFAULT_GRAVITY_METERS_PER_SECOND_SQUARED = 9.81f;

    public string Address { get; }
    public int Port { get; }
    public int RoomCount { get; }
    public int TickRate { get; }
    public int? PracticeRoomId { get; }
    public float GravityMetersPerSecondSquared { get; }

    /// <summary>Map ID of each room in order, starting with room 1.</summary>
    public IReadOnlyList<byte> RoomMaps { get; }

    /// <param name="roomMaps">One map ID per room; null selects <see cref="CreateDefaultRoomMaps"/>.</param>
    public ServerOptions(string address = DefaultAddress, int port = DefaultPort,
        int roomCount = DefaultRoomCount, int tickRate = DefaultTickRate,
        float gravityMetersPerSecondSquared = DEFAULT_GRAVITY_METERS_PER_SECOND_SQUARED,
        IReadOnlyList<byte>? roomMaps = null, int? practiceRoomId = null)
    {
        if (!IPAddress.TryParse(address, out _)) throw new ArgumentException("Expected an IP address.", nameof(address));
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (roomCount < 1) throw new ArgumentOutOfRangeException(nameof(roomCount));
        if (tickRate < 1) throw new ArgumentOutOfRangeException(nameof(tickRate));
        if (practiceRoomId.HasValue && (practiceRoomId < 1 || practiceRoomId > roomCount))
        {
            throw new ArgumentOutOfRangeException(nameof(practiceRoomId), "Practice room must be a configured room.");
        }

        if (!float.IsFinite(gravityMetersPerSecondSquared) || gravityMetersPerSecondSquared < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(gravityMetersPerSecondSquared));
        }

        byte[] maps = roomMaps?.ToArray() ?? CreateDefaultRoomMaps(roomCount).ToArray();
        if (maps.Length != roomCount) throw new ArgumentException("Expected one map per room.", nameof(roomMaps));
        if (maps.Any(mapId => !GameMaps.IsKnown(mapId))) throw new ArgumentOutOfRangeException(nameof(roomMaps));

        Address = address;
        Port = port;
        RoomCount = roomCount;
        TickRate = tickRate;
        PracticeRoomId = practiceRoomId;
        GravityMetersPerSecondSquared = gravityMetersPerSecondSquared;
        RoomMaps = Array.AsReadOnly(maps);
    }

    /// <summary>Atrium in every room except the last, which is PhysicsLab. A single room is PhysicsLab.</summary>
    public static IReadOnlyList<byte> CreateDefaultRoomMaps(int roomCount)
    {
        if (roomCount < 1) throw new ArgumentOutOfRangeException(nameof(roomCount));

        var maps = new byte[roomCount];
        Array.Fill(maps, GameMaps.ATRIUM);
        maps[^1] = GameMaps.PHYSICS_LAB;
        return Array.AsReadOnly(maps);
    }
}

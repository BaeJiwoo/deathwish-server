using System;

namespace DeathWish.Protocol;

/// <summary>
/// Map identifiers shared by the server and clients. The server names a room's map by ID in JoinAck,
/// and both sides load the same JSON resource for that ID. A flat room has no map resource.
/// </summary>
public static class GameMaps
{
    public const byte FLAT = 0;
    public const byte PHYSICS_LAB = 1;
    public const byte ATRIUM = 2;
    public const byte TEAM_DEATHMATCH = 3;

    private const uint CRC32_POLYNOMIAL = 0xEDB88320;
    private const byte CARRIAGE_RETURN = (byte)'\r';
    private const byte LINE_FEED = (byte)'\n';

    // Index = map ID. Entries after FLAT are also the resource file names.
    private static readonly string[] Names = { "Flat", "PhysicsLab", "Atrium", "TeamDeathmatch" };
    private static readonly uint[] CrcTable = CreateCrcTable();

    /// <summary>Returns the resource name of a map with geometry, such as "Atrium". Flat and unknown IDs return false.</summary>
    public static bool TryGetResourceName(byte mapId, out string name)
    {
        if (mapId == FLAT || mapId >= Names.Length)
        {
            name = string.Empty;
            return false;
        }

        name = Names[mapId];
        return true;
    }

    /// <summary>Returns true for FLAT and for every ID that has a map resource.</summary>
    public static bool IsKnown(byte mapId) => mapId < Names.Length;

    /// <summary>Human-readable map name; unknown IDs are shown by number.</summary>
    public static string GetDisplayName(byte mapId) => IsKnown(mapId) ? Names[mapId] : "Map " + mapId;

    /// <summary>Parses a map name such as "Atrium", "physicslab" or "Flat", ignoring case and surrounding spaces.</summary>
    public static bool TryParse(string? text, out byte mapId)
    {
        string trimmed = text?.Trim() ?? string.Empty;
        for (int index = 0; index < Names.Length; index++)
        {
            if (string.Equals(Names[index], trimmed, StringComparison.OrdinalIgnoreCase))
            {
                mapId = (byte)index;
                return true;
            }
        }

        mapId = FLAT;
        return false;
    }

    /// <summary>
    /// CRC-32 (IEEE) of a map JSON file. CRLF pairs count as LF so Windows and Unix checkouts of the same
    /// file match. Zero in JoinAck means "not provided"; clients then skip the comparison.
    /// </summary>
    public static uint ComputeChecksum(ReadOnlySpan<byte> json)
    {
        uint crc = uint.MaxValue;
        for (int index = 0; index < json.Length; index++)
        {
            bool isCrlfCarriageReturn = json[index] == CARRIAGE_RETURN && index + 1 < json.Length && json[index + 1] == LINE_FEED;
            if (isCrlfCarriageReturn)
            {
                continue;
            }

            crc = CrcTable[(crc ^ json[index]) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint value = index;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? CRC32_POLYNOMIAL ^ (value >> 1) : value >> 1;
            }

            table[index] = value;
        }

        return table;
    }
}

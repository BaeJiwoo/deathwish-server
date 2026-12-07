using System.Numerics;
using System.Text.Json;
using BepuPhysics.Collidables;
using DeathWish.Protocol;

namespace DeathWish.Server.Physics;

internal readonly record struct SpawnMarker(Vector3 Position, MatchTeam Team, short YawCentidegrees);

/// <summary>Static geometry and checksum of one built-in map.</summary>
internal sealed class MapResource
{
    internal byte MapId { get; }
    internal uint Checksum { get; }
    internal IReadOnlyList<Collider> Colliders { get; }

    /// <summary>Foot positions of the map's spawn markers in file order; empty when the map has none.</summary>
    internal IReadOnlyList<Vector3> Spawns { get; }

    internal IReadOnlyList<SpawnMarker> Markers { get; }

    internal MapResource(byte mapId, uint checksum, IReadOnlyList<Collider> colliders, IReadOnlyList<SpawnMarker> markers)
    {
        MapId = mapId;
        Checksum = checksum;
        Colliders = colliders;
        Markers = markers;
        Spawns = Array.AsReadOnly(markers.Select(marker => marker.Position).ToArray());
    }
}

/// <summary>Loads the map JSON files embedded in the server build (maps/&lt;Name&gt;/&lt;Name&gt;.json).</summary>
internal static class MapResources
{
    private const string RESOURCE_PREFIX = "DeathWish.Maps.";
    private const string RESOURCE_SUFFIX = ".json";
    private const string OVERRIDE_PATH_VARIABLE = "DEATHWISH_MAP_PATH";

    /// <summary>
    /// Parses the map for <paramref name="mapId"/> into new collider objects owned by the caller.
    /// DEATHWISH_MAP_PATH replaces the PhysicsLab geometry for local map experiments; the client honours the
    /// same variable, and the JoinAck checksum exposes a mismatch. Throws for FLAT, unknown IDs and invalid files.
    /// </summary>
    internal static MapResource Load(byte mapId)
    {
        if (!GameMaps.TryGetResourceName(mapId, out string name))
        {
            throw new ArgumentOutOfRangeException(nameof(mapId), mapId, "The map ID has no map resource.");
        }

        byte[] json = ReadJson(mapId, name);
        return new MapResource(mapId, GameMaps.ComputeChecksum(json), ParseColliders(json, name), ParseSpawns(json));
    }

    private static byte[] ReadJson(byte mapId, string name)
    {
        string? overridePath = Environment.GetEnvironmentVariable(OVERRIDE_PATH_VARIABLE);
        bool isOverridden = mapId == GameMaps.PHYSICS_LAB && !string.IsNullOrWhiteSpace(overridePath);
        if (isOverridden)
        {
            return File.ReadAllBytes(overridePath!);
        }

        string resourceName = RESOURCE_PREFIX + name + RESOURCE_SUFFIX;
        using Stream stream = typeof(MapResources).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException($"Missing embedded map {resourceName}.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static IReadOnlyList<Collider> ParseColliders(byte[] json, string name)
    {
        // The stream overload skips a UTF-8 byte order mark, matching the earlier loader.
        using var stream = new MemoryStream(json, writable: false);
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement map = document.RootElement;
        bool isSupported = map.GetProperty("version").GetInt32() == 1 &&
            map.GetProperty("units").GetString() == "meters" && map.GetProperty("upAxis").GetString() == "Y" &&
            map.GetProperty("frontFace").GetString() == "clockwise";
        if (!isSupported)
        {
            throw new InvalidDataException($"Unsupported {name} map coordinate contract.");
        }

        var colliders = new List<Collider>();
        foreach (JsonElement obj in map.GetProperty("objects").EnumerateArray())
        {
            colliders.Add(ReadMesh(obj));
        }
        return colliders.AsReadOnly();
    }

    /// <summary>Reads the optional "spawns" array written by the map exporter.</summary>
    private static IReadOnlyList<SpawnMarker> ParseSpawns(byte[] json)
    {
        using var stream = new MemoryStream(json, writable: false);
        using JsonDocument document = JsonDocument.Parse(stream);
        var spawns = new List<SpawnMarker>();
        if (document.RootElement.TryGetProperty("spawns", out JsonElement markers))
        {
            foreach (JsonElement marker in markers.EnumerateArray())
            {
                JsonElement position = marker.GetProperty("position");
                var foot = new Vector3(position[0].GetSingle(), position[1].GetSingle(), position[2].GetSingle());
                if (!float.IsFinite(foot.X) || !float.IsFinite(foot.Y) || !float.IsFinite(foot.Z))
                {
                    throw new InvalidDataException("Spawn positions must be finite.");
                }
                var team = marker.TryGetProperty("team", out var teamValue) ? (MatchTeam)teamValue.GetByte() : MatchTeam.None;
                short yaw = 0;
                if (marker.TryGetProperty("forward", out var forward))
                {
                    const float CENTIDEGREES_PER_RADIAN = 18_000f / MathF.PI;
                    yaw = checked((short)MathF.Round(MathF.Atan2(forward[0].GetSingle(), forward[2].GetSingle()) * CENTIDEGREES_PER_RADIAN));
                }
                spawns.Add(new SpawnMarker(foot, team, yaw));
            }
        }
        return spawns.AsReadOnly();
    }

    private static StaticMeshCollider ReadMesh(JsonElement obj)
    {
        JsonElement points = obj.GetProperty("vertices");
        var vertices = new Vector3[points.GetArrayLength()];
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        int index = 0;
        foreach (JsonElement point in points.EnumerateArray())
        {
            var vertex = new Vector3(point[0].GetSingle(), point[1].GetSingle(), point[2].GetSingle());
            vertices[index++] = vertex;
            min = Vector3.Min(min, vertex);
            max = Vector3.Max(max, vertex);
        }

        // Exported vertices are world-space; Bepu applies the static's center when placing the mesh.
        Vector3 center = (min + max) / 2;
        JsonElement faces = obj.GetProperty("triangles");
        var triangles = new Triangle[faces.GetArrayLength()];
        index = 0;
        foreach (JsonElement face in faces.EnumerateArray())
        {
            triangles[index++] = new Triangle(vertices[face[0].GetInt32()] - center,
                vertices[face[1].GetInt32()] - center, vertices[face[2].GetInt32()] - center);
        }
        return new StaticMeshCollider(center, (max - min) / 2, triangles);
    }
}

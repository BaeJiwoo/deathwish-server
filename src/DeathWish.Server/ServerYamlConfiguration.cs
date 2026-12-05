using System.Globalization;
using DeathWish.Protocol;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DeathWish.Server;

internal sealed class ServerYamlConfiguration
{
    public ServerSection? Server { get; set; }
    public RoomsSection? Rooms { get; set; }

    internal static ServerYamlConfiguration? Load(string path, bool isRequired)
    {
        string yaml;
        try
        {
            yaml = File.ReadAllText(path);
        }
        catch (FileNotFoundException) when (!isRequired)
        {
            return null;
        }
        catch (DirectoryNotFoundException) when (!isRequired)
        {
            return null;
        }

        try
        {
            var deserializer = new DeserializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .WithDuplicateKeyChecking()
                .Build();
            return deserializer.Deserialize<ServerYamlConfiguration>(yaml)
                ?? throw new FormatException($"YAML configuration '{path}' must contain a mapping.");
        }
        catch (YamlException exception)
        {
            throw new FormatException($"Invalid YAML configuration '{path}' at line {exception.Start.Line}, " +
                $"column {exception.Start.Column}: {exception.Message}", exception);
        }
    }

    internal Dictionary<string, string> GetValues()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        Add("SERVER_ADDRESS", Server?.Address);
        Add("SERVER_PORT", Server?.Port);
        Add("SERVER_TICK_RATE", Server?.TickRate);
        Add("SERVER_GRAVITY_METERS_PER_SECOND_SQUARED", Server?.GravityMetersPerSecondSquared);
        Add("SERVER_ROOM_COUNT", Rooms?.Count);
        return values;

        void Add(string key, object? value)
        {
            if (value is not null)
            {
                values.Add(key, Convert.ToString(value, CultureInfo.InvariantCulture)!);
            }
        }
    }

    internal IReadOnlyList<byte>? GetMapPool()
    {
        MapSelectionSection? selection = Rooms?.MapSelection;
        if (selection is null)
        {
            return null;
        }
        if (!string.Equals(selection.Mode, "random", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("rooms.mapSelection.mode must be 'random'.");
        }
        if (selection.Pool is null || selection.Pool.Count == 0)
        {
            throw new ArgumentException("rooms.mapSelection.pool must contain at least one registered map.");
        }

        var maps = new List<byte>(selection.Pool.Count);
        var uniqueMaps = new HashSet<byte>();
        foreach (string name in selection.Pool)
        {
            if (!GameMaps.TryParse(name, out byte mapId))
            {
                throw new ArgumentException($"Unknown map '{name}' in rooms.mapSelection.pool; expected Flat, PhysicsLab or Atrium.");
            }
            if (!uniqueMaps.Add(mapId))
            {
                throw new ArgumentException($"Duplicate map '{name}' in rooms.mapSelection.pool.");
            }
            maps.Add(mapId);
        }
        return maps.AsReadOnly();
    }

    public sealed class ServerSection
    {
        public string? Address { get; set; }
        public int? Port { get; set; }
        public int? TickRate { get; set; }
        public float? GravityMetersPerSecondSquared { get; set; }
    }

    public sealed class RoomsSection
    {
        public int? Count { get; set; }
        public MapSelectionSection? MapSelection { get; set; }
    }

    public sealed class MapSelectionSection
    {
        public string Mode { get; set; } = "random";
        public List<string>? Pool { get; set; }
    }
}

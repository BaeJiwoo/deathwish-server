using System.Globalization;
using System.Net;
using DeathWish.Protocol;

namespace DeathWish.Server;

public static class ServerOptionsLoader
{
    private const string YAML_FILE_NAME = "server.yaml";
    private const string USAGE = "Usage: DeathWish.Server [--config path] [IP address] [port 1-65535]";

    /// <summary>
    /// Reads configuration once and chooses the room maps before networking starts. Precedence is CLI address/port,
    /// process environment, YAML, then defaults. The legacy .env is read only when YAML is absent.
    /// Relative paths use the working directory; an implicit YAML also falls back to the executable directory.
    /// </summary>
    public static ServerOptions Load(string[] args, string envFilePath = ".env", string? yamlFilePath = null)
        => Load(args, envFilePath, yamlFilePath, Random.Shared);

    internal static ServerOptions Load(string[] args, string envFilePath, string? yamlFilePath, Random random)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(random);
        (string[] positional, string? explicitPath) = ParseArguments(args);
        string path = explicitPath ?? yamlFilePath ?? FindDefaultYaml();
        ServerYamlConfiguration? yaml = ServerYamlConfiguration.Load(path, explicitPath is not null);
        IReadOnlyList<byte>? mapPool = yaml?.GetMapPool();

        Dictionary<string, string> values = yaml?.GetValues() ?? ReadFile(envFilePath);
        string? ResolveOptional(string key)
            => Environment.GetEnvironmentVariable(key) ?? values.GetValueOrDefault(key);
        string Resolve(string key, string fallback)
            => ResolveOptional(key) ?? fallback;

        string address = positional.ElementAtOrDefault(0) ?? Resolve("SERVER_ADDRESS", ServerOptions.DefaultAddress);
        string portText = positional.ElementAtOrDefault(1) ?? Resolve("SERVER_PORT", ServerOptions.DefaultPort.ToString(CultureInfo.InvariantCulture));
        string? roomCountText = ResolveOptional("SERVER_ROOM_COUNT");
        byte[]? roomMaps = ParseRoomMaps(ResolveOptional("SERVER_ROOM_MAPS"));
        // A map list alone also sets the room count; both together must agree.
        string roomText = roomCountText ??
            (roomMaps?.Length ?? ServerOptions.DefaultRoomCount).ToString(CultureInfo.InvariantCulture);
        string tickText = Resolve("SERVER_TICK_RATE", ServerOptions.DefaultTickRate.ToString(CultureInfo.InvariantCulture));
        if (!IPAddress.TryParse(address, out _))
        {
            throw new ArgumentException("SERVER_ADDRESS / server.address must be an IP address.");
        }
        if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
        {
            throw new ArgumentException("SERVER_PORT / server.port must be an integer from 1 to 65535.");
        }
        if (!int.TryParse(roomText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int roomCount) || roomCount < 1)
        {
            throw new ArgumentException("SERVER_ROOM_COUNT / rooms.count must be a positive integer.");
        }
        if (roomMaps is not null && roomMaps.Length != roomCount)
        {
            throw new ArgumentException("SERVER_ROOM_MAPS must list exactly SERVER_ROOM_COUNT / rooms.count maps.");
        }
        if (!int.TryParse(tickText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tickRate) || tickRate < 1)
        {
            throw new ArgumentException("SERVER_TICK_RATE / server.tickRate must be a positive integer.");
        }

        string gravityText = Resolve("SERVER_GRAVITY_METERS_PER_SECOND_SQUARED",
            ServerOptions.DEFAULT_GRAVITY_METERS_PER_SECOND_SQUARED.ToString(CultureInfo.InvariantCulture));
        if (!float.TryParse(gravityText, NumberStyles.Float, CultureInfo.InvariantCulture, out float gravityMetersPerSecondSquared) ||
            !float.IsFinite(gravityMetersPerSecondSquared) || gravityMetersPerSecondSquared < 0)
        {
            throw new ArgumentException("SERVER_GRAVITY_METERS_PER_SECOND_SQUARED / server.gravityMetersPerSecondSquared must be a nonnegative finite number.");
        }

        string? practiceText = ResolveOptional("DEATHWISH_PRACTICE_ROOM");
        int? practiceRoomId = null;
        if (!string.IsNullOrWhiteSpace(practiceText))
        {
            if (!int.TryParse(practiceText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int roomId) ||
                roomId < 1 || roomId > roomCount)
            {
                throw new ArgumentException("DEATHWISH_PRACTICE_ROOM must be a configured room number.");
            }
            practiceRoomId = roomId;
        }

        if (roomMaps is null && mapPool is not null)
        {
            roomMaps = new byte[roomCount];
            for (int index = 0; index < roomMaps.Length; index++)
            {
                roomMaps[index] = mapPool[random.Next(mapPool.Count)];
            }
        }
        return new ServerOptions(address, port, roomCount, tickRate, gravityMetersPerSecondSquared, roomMaps, practiceRoomId);
    }

    private static string FindDefaultYaml()
    {
        if (File.Exists(YAML_FILE_NAME))
        {
            return YAML_FILE_NAME;
        }
        return Path.Combine(AppContext.BaseDirectory, YAML_FILE_NAME);
    }

    private static (string[] Positional, string? ConfigPath) ParseArguments(string[] args)
    {
        var positional = new List<string>();
        string? configPath = null;
        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            if (argument == "--config")
            {
                if (configPath is not null || index + 1 == args.Length || string.IsNullOrWhiteSpace(args[index + 1]) ||
                    args[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ArgumentException(USAGE);
                }
                configPath = args[++index];
                continue;
            }
            if (argument.StartsWith("--", StringComparison.Ordinal) || positional.Count == 2)
            {
                throw new ArgumentException(USAGE);
            }
            positional.Add(argument);
        }
        return (positional.ToArray(), configPath);
    }

    /// <summary>Parses a comma-separated map list such as "Atrium, Flat, PhysicsLab"; blank means the default layout.</summary>
    private static byte[]? ParseRoomMaps(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string[] names = text.Split(',');
        var maps = new byte[names.Length];
        for (int index = 0; index < names.Length; index++)
        {
            if (!GameMaps.TryParse(names[index], out maps[index]))
            {
                throw new ArgumentException("SERVER_ROOM_MAPS entries must be Flat, PhysicsLab or Atrium.");
            }
        }
        return maps;
    }

    private static Dictionary<string, string> ReadFile(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] lines;
        try { lines = File.ReadAllLines(path); }
        catch (FileNotFoundException) { return values; }
        catch (DirectoryNotFoundException) { return values; }

        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            int separator = line.IndexOf('=');
            if (separator < 1) throw InvalidLine(index);
            string key = line[..separator].Trim();
            if (!(char.IsAsciiLetter(key[0]) || key[0] == '_') ||
                key.Any(character => !(char.IsAsciiLetterOrDigit(character) || character == '_')))
                throw InvalidLine(index);

            string value = line[(separator + 1)..].Trim();
            if (value.StartsWith('"') || value.StartsWith('\''))
            {
                int closing = value.IndexOf(value[0], 1);
                if (closing < 0) throw InvalidLine(index);
                string trailing = value[(closing + 1)..].Trim();
                if (trailing.Length != 0 && !trailing.StartsWith('#')) throw InvalidLine(index);
                value = value[1..closing];
            }
            else
            {
                for (int offset = 0; offset < value.Length; offset++)
                {
                    if (value[offset] == '#' && (offset == 0 || char.IsWhiteSpace(value[offset - 1])))
                    {
                        value = value[..offset].TrimEnd();
                        break;
                    }
                }
            }

            values[key] = value;
        }
        return values;
    }

    private static FormatException InvalidLine(int index)
        => new($"Invalid .env syntax at line {index + 1}. Expected KEY=VALUE.");
}

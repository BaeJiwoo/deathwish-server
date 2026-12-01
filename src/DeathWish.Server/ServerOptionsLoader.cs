using System.Globalization;
using System.Net;
using DeathWish.Protocol;

namespace DeathWish.Server;

public static class ServerOptionsLoader
{
    /// <summary>Loads CLI, environment, file, then defaults. Relative file paths use the working directory.</summary>
    public static ServerOptions Load(string[] args, string envFilePath = ".env")
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length > 2) throw new ArgumentException("Usage: DeathWish.Server [IP address] [port 1-65535]");

        var values = ReadFile(envFilePath);
        string? ResolveOptional(string key)
            => Environment.GetEnvironmentVariable(key) ?? values.GetValueOrDefault(key);
        string Resolve(string key, string fallback)
            => ResolveOptional(key) ?? fallback;

        string address = args.ElementAtOrDefault(0) ?? Resolve("SERVER_ADDRESS", ServerOptions.DefaultAddress);
        string portText = args.ElementAtOrDefault(1) ?? Resolve("SERVER_PORT", ServerOptions.DefaultPort.ToString(CultureInfo.InvariantCulture));
        string? roomCountText = ResolveOptional("SERVER_ROOM_COUNT");
        byte[]? roomMaps = ParseRoomMaps(ResolveOptional("SERVER_ROOM_MAPS"));
        bool useDefaultLayout = roomCountText is null && roomMaps is null &&
            ResolveOptional("SERVER_TDM_ROOM_ID") is null && ResolveOptional("SERVER_TRAINING_ROOM_ID") is null;
        if (useDefaultLayout)
        {
            roomMaps = [GameMaps.ATRIUM, GameMaps.PHYSICS_LAB, GameMaps.TEAM_DEATHMATCH];
        }
        // A map list alone also sets the room count; both together must agree.
        string roomText = roomCountText ??
            (roomMaps?.Length ?? ServerOptions.DefaultRoomCount).ToString(CultureInfo.InvariantCulture);
        string tickText = Resolve("SERVER_TICK_RATE", ServerOptions.DefaultTickRate.ToString(CultureInfo.InvariantCulture));
        if (!IPAddress.TryParse(address, out _)) throw new ArgumentException("SERVER_ADDRESS must be an IP address.");
        if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
            throw new ArgumentException("SERVER_PORT must be an integer from 1 to 65535.");
        if (!int.TryParse(roomText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int roomCount) || roomCount < 1)
            throw new ArgumentException("SERVER_ROOM_COUNT must be a positive integer.");
        if (roomMaps is not null && roomMaps.Length != roomCount)
            throw new ArgumentException("SERVER_ROOM_MAPS must list exactly SERVER_ROOM_COUNT maps.");
        if (!int.TryParse(tickText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tickRate) || tickRate < 1)
            throw new ArgumentException("SERVER_TICK_RATE must be a positive integer.");

        string gravityText = Resolve("SERVER_GRAVITY_METERS_PER_SECOND_SQUARED",
            ServerOptions.DEFAULT_GRAVITY_METERS_PER_SECOND_SQUARED.ToString(CultureInfo.InvariantCulture));
        if (!float.TryParse(gravityText, NumberStyles.Float, CultureInfo.InvariantCulture, out float gravityMetersPerSecondSquared))
        {
            throw new ArgumentException("SERVER_GRAVITY_METERS_PER_SECOND_SQUARED must be a nonnegative finite number.");
        }

        int? ResolveRoomId(string key)
        {
            string? roomIdText = ResolveOptional(key);
            if (roomIdText is null)
            {
                return null;
            }
            if (!int.TryParse(roomIdText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int roomId) ||
                roomId < 1 || roomId > roomCount)
            {
                throw new ArgumentException($"{key} must be an integer from 1 to SERVER_ROOM_COUNT.");
            }

            return roomId;
        }
        int? teamDeathmatchRoomId = useDefaultLayout ? roomCount : ResolveRoomId("SERVER_TDM_ROOM_ID");
        int? trainingRoomId = ResolveRoomId("SERVER_TRAINING_ROOM_ID");

        string teamSizeText = Resolve("SERVER_TDM_TEAM_SIZE",
            ServerOptions.DEFAULT_TDM_TEAM_SIZE.ToString(CultureInfo.InvariantCulture));
        if (!int.TryParse(teamSizeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int teamDeathmatchTeamSize) ||
            teamDeathmatchTeamSize is < 1 or > MatchState.MAX_TEAM_SIZE)
        {
            throw new ArgumentException($"SERVER_TDM_TEAM_SIZE must be an integer from 1 to {MatchState.MAX_TEAM_SIZE}.");
        }

        return new ServerOptions(address, port, roomCount, tickRate, gravityMetersPerSecondSquared, roomMaps,
            teamDeathmatchRoomId, teamDeathmatchTeamSize, trainingRoomId);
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
                throw new ArgumentException("SERVER_ROOM_MAPS entries must be Flat, PhysicsLab, Atrium or TeamDeathmatch.");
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

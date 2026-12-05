using DeathWish.Protocol;
using DeathWish.Server;
using DeathWish.Server.Physics;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static class ServerYamlTests
{
    private const int RANDOM_SEED = 17;
    private const int RANDOM_ROOM_COUNT = 32;
    private const float TICK_SECONDS = 1f / 30;
    private const string CONFIGURATION = """
        server:
          address: "127.0.0.2"
          port: 8000
          tickRate: 60
          gravityMetersPerSecondSquared: 1.25
        rooms:
          count: 4
          mapSelection:
            mode: random
            pool: [Atrium, PhysicsLab]
        """;

    private static readonly string[] OverrideKeys =
    [
        "SERVER_ADDRESS", "SERVER_PORT", "SERVER_ROOM_COUNT", "SERVER_ROOM_MAPS", "SERVER_TICK_RATE",
        "SERVER_GRAVITY_METERS_PER_SECOND_SQUARED", "DEATHWISH_PRACTICE_ROOM", "DEATHWISH_MAP_PATH"
    ];

    internal static void Run()
    {
        var previous = OverrideKeys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        string directory = Path.Combine(Path.GetTempPath(), $"deathwish-yaml-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string yamlPath = Path.Combine(directory, "server.yaml");
        string envPath = Path.Combine(directory, ".env");
        try
        {
            ClearOverrides();
            VerifyPrecedence(yamlPath, envPath);
            ClearOverrides();
            VerifyRandomSelection(yamlPath, envPath);
            VerifyRoomAdmission(yamlPath, envPath);
            VerifyInvalidConfiguration(yamlPath, envPath);
            Console.WriteLine("PASS YAML startup, schema errors, override precedence, random room maps and matching JoinAck checksums");
        }
        finally
        {
            foreach (string key in OverrideKeys)
            {
                Environment.SetEnvironmentVariable(key, previous[key]);
            }
            File.Delete(yamlPath);
            File.Delete(envPath);
            Directory.Delete(directory);
        }
    }

    private static void VerifyPrecedence(string yamlPath, string envPath)
    {
        File.WriteAllText(yamlPath, CONFIGURATION);
        File.WriteAllText(envPath, "invalid legacy file deliberately ignored when YAML exists");
        ServerOptions yaml = ServerOptionsLoader.Load([], envPath, yamlPath);
        Require(yaml.Address == "127.0.0.2" && yaml.Port == 8000 && yaml.TickRate == 60 && yaml.RoomCount == 4 &&
            yaml.GravityMetersPerSecondSquared == 1.25f, "YAML replaces the legacy file");
        Require(Environment.GetEnvironmentVariable("SERVER_PORT") is null, "YAML does not mutate the process environment");

        Environment.SetEnvironmentVariable("SERVER_PORT", "9000");
        Environment.SetEnvironmentVariable("SERVER_ROOM_COUNT", "3");
        Environment.SetEnvironmentVariable("SERVER_TICK_RATE", "120");
        Environment.SetEnvironmentVariable("SERVER_ROOM_MAPS", "Flat,Atrium,PhysicsLab");
        ServerOptions environment = ServerOptionsLoader.Load([], envPath, yamlPath);
        Require(environment.Port == 9000 && environment.TickRate == 120 && environment.RoomCount == 3 &&
            environment.RoomMaps.SequenceEqual(new[] { GameMaps.FLAT, GameMaps.ATRIUM, GameMaps.PHYSICS_LAB }),
            "Environment and an explicit room layout override YAML");
        Environment.SetEnvironmentVariable("SERVER_PORT", "invalid");
        ServerOptions cli = ServerOptionsLoader.Load(["--config", yamlPath, "::1", "10000"], envPath, "missing.yaml");
        Require(cli.Address == "::1" && cli.Port == 10000 && cli.RoomCount == 3, "CLI config path and address/port take precedence");
        Reject<ArgumentException>(() => ServerOptionsLoader.Load([], envPath, yamlPath));
        ClearOverrides();

        File.Delete(yamlPath);
        File.WriteAllText(envPath, "SERVER_PORT=8111\nSERVER_ROOM_MAPS=Flat,Atrium\n");
        ServerOptions legacy = ServerOptionsLoader.Load([], envPath, yamlPath);
        Require(legacy.Port == 8111 && legacy.RoomMaps.SequenceEqual(new[] { GameMaps.FLAT, GameMaps.ATRIUM }),
            "Missing implicit YAML retains legacy configuration");
        Reject<FileNotFoundException>(() => ServerOptionsLoader.Load(["--config", yamlPath], envPath, yamlPath));
        File.WriteAllText(yamlPath, CONFIGURATION);
    }

    private static void VerifyRandomSelection(string yamlPath, string envPath)
    {
        Environment.SetEnvironmentVariable("SERVER_ROOM_COUNT", RANDOM_ROOM_COUNT.ToString());
        ServerOptions options = ServerOptionsLoader.Load([], envPath, yamlPath, new Random(RANDOM_SEED));
        var expectedRandom = new Random(RANDOM_SEED);
        byte[] pool = [GameMaps.ATRIUM, GameMaps.PHYSICS_LAB];
        byte[] expected = Enumerable.Range(0, RANDOM_ROOM_COUNT).Select(_ => pool[expectedRandom.Next(pool.Length)]).ToArray();
        Require(options.RoomMaps.SequenceEqual(expected), "Each room independently samples the pool, with replacement");
        Require(options.RoomMaps.Distinct().Count() == pool.Length, "The deterministic scenario uses both registered maps");
        Require(options.RoomMaps.SequenceEqual(expected), "Reading options does not reroll the maps");
        Environment.SetEnvironmentVariable("SERVER_ROOM_COUNT", null);

        File.WriteAllText(yamlPath, "rooms:\n  count: 3\n  mapSelection:\n    pool: [Atrium]\n");
        Require(ServerOptionsLoader.Load([], envPath, yamlPath).RoomMaps.All(mapId => mapId == GameMaps.ATRIUM),
            "A one-map pool also covers the final room");
        File.WriteAllText(yamlPath, CONFIGURATION);
    }

    private static void VerifyRoomAdmission(string yamlPath, string envPath)
    {
        ServerOptions options = ServerOptionsLoader.Load([], envPath, yamlPath, new Random(RANDOM_SEED));
        var sessions = new SessionManager();
        var rooms = new RoomManager(sessions, options.RoomCount, 4, 4, roomMaps: options.RoomMaps);
        GameWorld[] worlds = rooms.GetWorlds();
        try
        {
            foreach (GameWorld world in worlds)
            {
                byte expectedMap = options.RoomMaps[world.RoomId - 1];
                MapResource resource = MapResources.Load(expectedMap);
                Require(world.MapId == expectedMap && world.Colliders.Count == resource.Colliders.Count,
                    "The room owns the selected geometry");
                for (int player = 0; player < 2; player++)
                {
                    var channel = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
                    try
                    {
                        channel.WriteInbound(Unpooled.WrappedBuffer(PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(world.RoomId))));
                        world.Tick(TICK_SECONDS);
                        byte[] response = ReadFrame(channel);
                        Require(response[2] == (byte)MessageType.JoinRoomResponse, "Reservation precedes admission");
                        JoinAck ack = PacketCodec.DecodeJoinAck(ReadFrame(channel)[PacketCodec.HEADER_SIZE..]);
                        Require(ack.MapId == expectedMap && ack.MapChecksum == resource.Checksum,
                            "Repeated admissions retain the map and advertise the matching checksum");
                    }
                    finally
                    {
                        channel.FinishAndReleaseAll();
                    }
                }
            }
        }
        finally
        {
            foreach (GameWorld world in worlds)
            {
                world.Shutdown();
            }
        }
    }

    private static void VerifyInvalidConfiguration(string yamlPath, string envPath)
    {
        foreach (string invalid in new[]
        {
            "", "[]", "server: [", "server:\n  prot: 7777", "server:\n  port: 7777\n  port: 8888",
            "server:\n  port: 0", "server:\n  port: nope", "server:\n  address: invalid",
            "server:\n  tickRate: 0", "server:\n  gravityMetersPerSecondSquared: -1",
            "rooms:\n  count: 0", "rooms:\n  mapSelection:\n    mode: unknown\n    pool: [Atrium]",
            "rooms:\n  mapSelection:\n    pool: []", "rooms:\n  mapSelection:\n    mode: random",
            "rooms:\n  mapSelection:\n    pool: [Unknown]", "rooms:\n  mapSelection:\n    pool: [Atrium, atrium]",
            "rooms:\n  mapSelection:\n    pool: [null]", "server: {}\n---\nrooms: {}"
        })
        {
            File.WriteAllText(yamlPath, invalid);
            bool isRejected = false;
            try
            {
                ServerOptionsLoader.Load([], envPath, yamlPath);
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException)
            {
                isRejected = true;
            }
            Require(isRejected, $"Invalid YAML/configuration is rejected: {invalid}");
        }
        File.WriteAllText(yamlPath, "server:\n  port: [\n");
        FormatException syntax = Reject<FormatException>(() => ServerOptionsLoader.Load([], envPath, yamlPath));
        Require(syntax.Message.Contains(yamlPath) && syntax.Message.Contains("line") && syntax.Message.Contains("column"),
            "Syntax errors identify the file, line and column");
        File.WriteAllText(yamlPath, CONFIGURATION);
        foreach (string[] invalidArguments in new[]
        {
            new[] { "--config" }, new[] { "--unknown" }, new[] { "--config", "--config" },
            new[] { "--config", yamlPath, "--config", yamlPath }
        })
        {
            Reject<ArgumentException>(() => ServerOptionsLoader.Load(invalidArguments, envPath, yamlPath));
        }
    }

    private static byte[] ReadFrame(EmbeddedChannel channel)
    {
        IByteBuffer buffer = channel.ReadOutbound<IByteBuffer>() ?? throw new Exception("Missing outbound frame");
        try
        {
            var bytes = new byte[buffer.ReadableBytes];
            buffer.ReadBytes(bytes);
            return bytes;
        }
        finally
        {
            buffer.Release();
        }
    }

    private static void ClearOverrides()
    {
        foreach (string key in OverrideKeys)
        {
            Environment.SetEnvironmentVariable(key, null);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static T Reject<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T exception)
        {
            return exception;
        }
        throw new Exception($"Expected {typeof(T).Name}");
    }
}

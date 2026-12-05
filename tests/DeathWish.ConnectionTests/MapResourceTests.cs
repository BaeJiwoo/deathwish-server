using System.Numerics;
using System.Text;
using DeathWish.Protocol;
using DeathWish.Server;
using DeathWish.Server.Physics;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static class MapResourceTests
{
    private const int ATRIUM_MESH_COUNT = 47;
    private const int PHYSICS_LAB_MESH_COUNT = 7;
    private const int MAPPED_JOIN_ACK_PAYLOAD_SIZE = 37;
    private const uint CRC32_CHECK_VALUE = 0xCBF43926;
    private const string OVERRIDE_PATH_VARIABLE = "DEATHWISH_MAP_PATH";

    internal static void Run()
    {
        VerifyMapIds();
        VerifyResources();
        VerifyRoomLayout();
        VerifySpawnSelector();
        VerifyAtriumSpawns();
        Console.WriteLine("PASS map IDs, CRC-32 checksums, embedded Atrium and PhysicsLab, room layout and JoinAck map extension");
    }

    private static void VerifyMapIds()
    {
        Require(GameMaps.ComputeChecksum(Ascii("123456789")) == CRC32_CHECK_VALUE, "CRC-32 check value");
        Require(GameMaps.ComputeChecksum(Ascii("a\r\nb")) == GameMaps.ComputeChecksum(Ascii("a\nb")), "CRLF reads as LF");
        Require(GameMaps.ComputeChecksum(Ascii("a\rb")) != GameMaps.ComputeChecksum(Ascii("a\nb")), "A lone CR is content");
        Require(GameMaps.TryParse(" atrium ", out byte atrium) && atrium == GameMaps.ATRIUM, "Map names ignore case and spaces");
        Require(GameMaps.TryParse("FLAT", out byte flat) && flat == GameMaps.FLAT && !GameMaps.TryParse("Lab", out _),
            "Flat parses and unknown names are rejected");
        Require(!GameMaps.TryGetResourceName(GameMaps.FLAT, out _) && !GameMaps.TryGetResourceName(3, out _) &&
            GameMaps.TryGetResourceName(GameMaps.ATRIUM, out string name) && name == "Atrium", "Resource names by map ID");
    }

    private static void VerifyResources()
    {
        MapResource atrium = MapResources.Load(GameMaps.ATRIUM);
        Require(atrium.Colliders.Count == ATRIUM_MESH_COUNT && atrium.Colliders.All(collider => collider is StaticMeshCollider),
            "Atrium collision meshes");
        byte[] embedded = ReadEmbedded("Atrium");
        Require(atrium.Checksum != 0 && atrium.Checksum == GameMaps.ComputeChecksum(embedded), "Atrium checksum matches its embedded JSON");
        string lfText = Encoding.UTF8.GetString(embedded).Replace("\r\n", "\n");
        byte[] unixCheckout = Encoding.UTF8.GetBytes(lfText);
        byte[] windowsCheckout = Encoding.UTF8.GetBytes(lfText.Replace("\n", "\r\n"));
        Require(GameMaps.ComputeChecksum(unixCheckout) == atrium.Checksum, "An LF checkout of the same map has the same checksum");
        Require(GameMaps.ComputeChecksum(windowsCheckout) == atrium.Checksum, "A CRLF checkout of the same map has the same checksum");

        MapResource lab = MapResources.Load(GameMaps.PHYSICS_LAB);
        Require(lab.Colliders.Count == PHYSICS_LAB_MESH_COUNT && lab.Checksum != atrium.Checksum, "PhysicsLab stays separate");
        RequireThrows<ArgumentOutOfRangeException>(() => MapResources.Load(GameMaps.FLAT), "Flat has no map resource");

        // The local override replaces PhysicsLab only, on the server as in Unity.
        string? previous = Environment.GetEnvironmentVariable(OVERRIDE_PATH_VARIABLE);
        try
        {
            Environment.SetEnvironmentVariable(OVERRIDE_PATH_VARIABLE, Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.json"));
            Require(MapResources.Load(GameMaps.ATRIUM).Checksum == atrium.Checksum, "Override leaves Atrium unchanged");
            RequireThrows<FileNotFoundException>(() => MapResources.Load(GameMaps.PHYSICS_LAB), "Override replaces PhysicsLab");
        }
        finally
        {
            Environment.SetEnvironmentVariable(OVERRIDE_PATH_VARIABLE, previous);
        }
    }

    private static void VerifyRoomLayout()
    {
        IReadOnlyList<byte> layout = ServerOptions.CreateDefaultRoomMaps(2);
        Require(layout.SequenceEqual(new[] { GameMaps.ATRIUM, GameMaps.PHYSICS_LAB }), "Default layout: Atrium, then PhysicsLab last");
        Require(ServerOptions.CreateDefaultRoomMaps(1).SequenceEqual(new[] { GameMaps.PHYSICS_LAB }), "A single room is PhysicsLab");
        Require(ServerOptions.CreateDefaultRoomMaps(4).SequenceEqual(
            new[] { GameMaps.ATRIUM, GameMaps.ATRIUM, GameMaps.ATRIUM, GameMaps.PHYSICS_LAB }), "Every room but the last is Atrium");
        RequireThrows<ArgumentException>(() => new RoomManager(new SessionManager(), 2, 4, 4, roomMaps: new[] { GameMaps.ATRIUM }),
            "One map per room");

        var sessions = new SessionManager();
        var rooms = new RoomManager(sessions, 2, 4, 4, roomMaps: layout);
        GameWorld[] worlds = rooms.GetWorlds();
        var channel = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        try
        {
            Require(worlds[0].MapId == GameMaps.ATRIUM && worlds[0].Colliders.Count == ATRIUM_MESH_COUNT &&
                worlds[1].MapId == GameMaps.PHYSICS_LAB && worlds[1].Colliders.Count == PHYSICS_LAB_MESH_COUNT, "Rooms follow the layout");
            channel.WriteInbound(Unpooled.WrappedBuffer(PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(1))));
            worlds[0].Tick(1f / 30);
            Require(Read(channel)[2] == (byte)MessageType.JoinRoomResponse, "Reservation precedes admission");
            byte[] frame = Read(channel);
            JoinAck ack = PacketCodec.DecodeJoinAck(frame[PacketCodec.HEADER_SIZE..]);
            Require(frame.Length == PacketCodec.HEADER_SIZE + MAPPED_JOIN_ACK_PAYLOAD_SIZE && ack.MapId == GameMaps.ATRIUM &&
                ack.MapChecksum == worlds[0].MapChecksum, "JoinAck names Atrium with the server's checksum");
            Vector3 firstSpawn = MapResources.Load(GameMaps.ATRIUM).Spawns[0];
            Require(new Vector3(ack.X, ack.Y, ack.Z) == firstSpawn, "Atrium admission at the first spawn marker");
        }
        finally
        {
            channel.FinishAndReleaseAll();
            foreach (GameWorld world in worlds)
            {
                world.Shutdown();
            }
        }
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static void VerifySpawnSelector()
    {
        Vector3[] spawns = [new(0, 0, 0), new(10, 0, 0), new(20, 0, 0), new(30, 0, 0)];
        static bool Open(Vector3 from, Vector3 to) => true;
        Require(SpawnSelector.Select(spawns, [], Open, 0) == 0 && SpawnSelector.Select(spawns, [], Open, 2) == 2,
            "An empty room follows the rotation");
        Require(SpawnSelector.Select(spawns, [new(0, 0, 0)], Open, 0) == 3, "With everything visible, the farthest point wins");
        Require(SpawnSelector.Select(spawns, [new(30.4f, 0, 0)], Open, 3) == 0, "An occupied point is skipped");
        bool BlockedToTen(Vector3 from, Vector3 to) => MathF.Abs(to.X - 10) > 0.01f;
        Require(SpawnSelector.Select(spawns, [new(0, 0, 0)], BlockedToTen, 0) == 1, "A hidden point beats a farther visible one");
        Require(SpawnSelector.Select([new Vector3(0, 0, 0)], [new(0.2f, 0, 0)], Open, 0) == -1, "Every point occupied");
    }

    /// <summary>Four arrivals in one Atrium room land on four different spawn markers, well apart.</summary>
    private static void VerifyAtriumSpawns()
    {
        const int PLAYER_COUNT = 4;
        const float MIN_SEPARATION_METERS = 6;
        IReadOnlyList<Vector3> markers = MapResources.Load(GameMaps.ATRIUM).Spawns;
        Require(markers.Count == 16, "Atrium carries sixteen spawn markers");

        var sessions = new SessionManager();
        var rooms = new RoomManager(sessions, 1, PLAYER_COUNT, 4, roomMaps: new[] { GameMaps.ATRIUM });
        GameWorld world = rooms.GetWorlds().Single();
        var channels = new List<EmbeddedChannel>();
        var arrivals = new List<Vector3>();
        try
        {
            for (int i = 0; i < PLAYER_COUNT; i++)
            {
                var channel = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
                channels.Add(channel);
                channel.WriteInbound(Unpooled.WrappedBuffer(PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(1))));
                world.Tick(1f / 30);
                Require(Read(channel)[2] == (byte)MessageType.JoinRoomResponse, "Reservation precedes admission");
                JoinAck ack = PacketCodec.DecodeJoinAck(Read(channel)[PacketCodec.HEADER_SIZE..]);
                arrivals.Add(new Vector3(ack.X, ack.Y, ack.Z));
            }

            Require(arrivals.All(markers.Contains), "Every arrival stands on a spawn marker");
            for (int a = 0; a < arrivals.Count; a++)
            {
                for (int b = a + 1; b < arrivals.Count; b++)
                {
                    Require(Vector3.Distance(arrivals[a], arrivals[b]) >= MIN_SEPARATION_METERS,
                        $"Arrivals {a} and {b} are at least {MIN_SEPARATION_METERS} m apart ({arrivals[a]} / {arrivals[b]})");
                }
            }
            Console.WriteLine($"PASS: Atrium arrivals {string.Join(", ", arrivals)}");
        }
        finally
        {
            foreach (EmbeddedChannel channel in channels)
            {
                channel.FinishAndReleaseAll();
            }
            world.Shutdown();
        }
    }

    private static byte[] ReadEmbedded(string name)
    {
        using Stream stream = typeof(GameWorld).Assembly.GetManifestResourceStream($"DeathWish.Maps.{name}.json")
            ?? throw new Exception($"Missing embedded map {name}");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static byte[] Read(EmbeddedChannel channel)
    {
        IByteBuffer buffer = channel.ReadOutbound<IByteBuffer>() ?? throw new Exception("Missing output");
        try
        {
            byte[] bytes = new byte[buffer.ReadableBytes];
            buffer.ReadBytes(bytes);
            return bytes;
        }
        finally
        {
            buffer.Release();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void RequireThrows<T>(Action action, string message) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"{message}: expected {typeof(T).Name}");
    }
}

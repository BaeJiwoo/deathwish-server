using DeathWish.Protocol;
using DeathWish.Server;

static class ServerOptionsTests
{
    public static void Run()
    {
        const string GRAVITY_KEY = "SERVER_GRAVITY_METERS_PER_SECOND_SQUARED";
        const string PRACTICE_KEY = "DEATHWISH_PRACTICE_ROOM";
        string[] keys = { "SERVER_ADDRESS", "SERVER_PORT", "SERVER_ROOM_COUNT", "SERVER_ROOM_MAPS", "SERVER_TICK_RATE", GRAVITY_KEY, PRACTICE_KEY };
        var previous = keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        string path = Path.Combine(Path.GetTempPath(), $"deathwish-options-{Guid.NewGuid():N}.env");
        try
        {
            foreach (string key in keys) Environment.SetEnvironmentVariable(key, null);
            ServerOptions defaults = ServerOptionsLoader.Load(Array.Empty<string>(), path);
            Require(defaults.PracticeRoomId is null, "Normal startup leaves all rooms empty");
            Environment.SetEnvironmentVariable(PRACTICE_KEY, "2");
            Require(ServerOptionsLoader.Load([], path).PracticeRoomId == 2, "Practice selects a configured room");
            Environment.SetEnvironmentVariable(PRACTICE_KEY, "3");
            Reject<ArgumentException>(() => ServerOptionsLoader.Load([], path));
            Environment.SetEnvironmentVariable(PRACTICE_KEY, null);
            Require(defaults.GravityMetersPerSecondSquared == 9.81f, "Default gravity magnitude");
            File.WriteAllText(path, $"{GRAVITY_KEY}=1.25");
            Require(ServerOptionsLoader.Load([], path).GravityMetersPerSecondSquared == 1.25f, "Gravity from file");
            Environment.SetEnvironmentVariable(GRAVITY_KEY, "0");
            Require(ServerOptionsLoader.Load([], path).GravityMetersPerSecondSquared == 0, "Environment can disable gravity");
            Environment.SetEnvironmentVariable(GRAVITY_KEY, null);
            foreach (string invalidGravity in new[] { "-1", "NaN", "Infinity", "1e100", "invalid" })
            {
                File.WriteAllText(path, $"{GRAVITY_KEY}={invalidGravity}");
                Reject<ArgumentException>(() => ServerOptionsLoader.Load([], path));
            }

            Require(defaults.RoomCount == ServerOptions.DefaultRoomCount && defaults.Port == ServerOptions.DefaultPort && defaults.TickRate == 30, "Missing file defaults");
            File.WriteAllText(path, "# Test settings\nSERVER_ADDRESS='127.0.0.2'\nSERVER_PORT = 8000 # port\nSERVER_ROOM_COUNT=4\nSERVER_ROOM_COUNT=5\nSERVER_TICK_RATE=60\n");
            ServerOptions file = ServerOptionsLoader.Load(Array.Empty<string>(), path);
            Require(file.Address == "127.0.0.2" && file.Port == 8000 && file.RoomCount == 5 && file.TickRate == 60, "File parsing and last duplicate wins");
            Require(Environment.GetEnvironmentVariable("SERVER_PORT") is null, "File does not mutate process environment");
            Environment.SetEnvironmentVariable("SERVER_PORT", "9000");
            Environment.SetEnvironmentVariable("SERVER_ROOM_COUNT", "6");
            Environment.SetEnvironmentVariable("SERVER_TICK_RATE", "120");
            ServerOptions environment = ServerOptionsLoader.Load(Array.Empty<string>(), path);
            Require(environment.Port == 9000 && environment.RoomCount == 6 && environment.TickRate == 120, "Environment overrides file");
            ServerOptions cli = ServerOptionsLoader.Load(new[] { "::1", "10000" }, path);
            Require(cli.Address == "::1" && cli.Port == 10000 && cli.RoomCount == 6 && cli.TickRate == 120, "CLI overrides environment");
            Environment.SetEnvironmentVariable("SERVER_PORT", "invalid");
            Require(ServerOptionsLoader.Load(new[] { "127.0.0.1", "7777" }, path).Port == 7777, "CLI shadows invalid lower priority value");
            Reject<ArgumentException>(() => ServerOptionsLoader.Load(Array.Empty<string>(), path));
            foreach (string key in keys) Environment.SetEnvironmentVariable(key, null);

            foreach (string invalid in new[] { "SERVER_PORT=0", "SERVER_PORT=65536", "SERVER_PORT=abc", "SERVER_ADDRESS=nope",
                "SERVER_ROOM_COUNT=0", "SERVER_ROOM_COUNT=-1", "SERVER_ROOM_COUNT=2147483648", "SERVER_ROOM_COUNT=",
                "SERVER_TICK_RATE=0", "SERVER_TICK_RATE=-1", "SERVER_TICK_RATE=2147483648",
                "SERVER_TICK_RATE=", "SERVER_TICK_RATE=abc", "SERVER_TICK_RATE=30.5" })
            {
                File.WriteAllText(path, invalid);
                Reject<ArgumentException>(() => ServerOptionsLoader.Load(Array.Empty<string>(), path));
            }
            foreach (string invalid in new[] { "SERVER_PORT", "SERVER_PORT=\"7777", "SERVER_PORT='7777' garbage", "BAD KEY=1" })
            {
                File.WriteAllText(path, invalid);
                Reject<FormatException>(() => ServerOptionsLoader.Load(Array.Empty<string>(), path));
            }
            File.WriteAllText(path, "SERVER_PORT=\"7777\" # comment\nSERVER_ROOM_COUNT=3\n");
            Require(ServerOptionsLoader.Load(Array.Empty<string>(), path).RoomCount == 3, "Quoted values and comments");
            Reject<ArgumentException>(() => ServerOptionsLoader.Load(new[] { "127.0.0.1", "7777", "3" }, path));
            File.WriteAllText(path, "SERVER_TICK_RATE=60\n");
            Environment.SetEnvironmentVariable("SERVER_TICK_RATE", "invalid");
            Reject<ArgumentException>(() => ServerOptionsLoader.Load(Array.Empty<string>(), path));
            Environment.SetEnvironmentVariable("SERVER_TICK_RATE", "2147483647");
            Require(ServerOptionsLoader.Load(Array.Empty<string>(), path).TickRate == int.MaxValue, "Positive int32 tick rate accepted");
            Reject<ArgumentOutOfRangeException>(() => new ServerOptions(tickRate: 0));
            Reject<ArgumentOutOfRangeException>(() => new ServerOptions(tickRate: -1));
            Require(new ServerOptions("127.0.0.1", 7777, 3).TickRate == 30, "Existing option constructor keeps default tick rate");
            Require(defaults.RoomMaps.SequenceEqual(new[] { GameMaps.ATRIUM, GameMaps.PHYSICS_LAB }), "Default rooms: Atrium, then PhysicsLab");
            File.WriteAllText(path, "SERVER_ROOM_MAPS=atrium, Flat ,PhysicsLab\n");
            ServerOptions listed = ServerOptionsLoader.Load([], path);
            Require(listed.RoomCount == 3 && listed.RoomMaps.SequenceEqual(new[] { GameMaps.ATRIUM, GameMaps.FLAT, GameMaps.PHYSICS_LAB }),
                "A map list sets the room count");
            File.WriteAllText(path, "SERVER_ROOM_COUNT=3\nSERVER_ROOM_MAPS=Atrium,Atrium,PhysicsLab\n");
            Require(ServerOptionsLoader.Load([], path).RoomMaps.Count == 3, "Matching room count and map list");
            File.WriteAllText(path, "SERVER_ROOM_COUNT=3\nSERVER_ROOM_MAPS=\n");
            Require(ServerOptionsLoader.Load([], path).RoomMaps.SequenceEqual(ServerOptions.CreateDefaultRoomMaps(3)),
                "A blank map list keeps the default layout");
            foreach (string invalid in new[] { "SERVER_ROOM_COUNT=2\nSERVER_ROOM_MAPS=Atrium", "SERVER_ROOM_MAPS=Lab",
                "SERVER_ROOM_MAPS=Atrium,,PhysicsLab" })
            {
                File.WriteAllText(path, invalid);
                Reject<ArgumentException>(() => ServerOptionsLoader.Load([], path));
            }
            Reject<ArgumentException>(() => new ServerOptions(roomCount: 2, roomMaps: new[] { GameMaps.ATRIUM }));
            Reject<ArgumentOutOfRangeException>(() => new ServerOptions(roomCount: 1, roomMaps: new byte[] { 9 }));
            Console.WriteLine("PASS .env parsing, configuration precedence, defaults, room maps, and validation");
        }
        finally
        {
            foreach (string key in keys) Environment.SetEnvironmentVariable(key, previous[key]);
            File.Delete(path);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }
}

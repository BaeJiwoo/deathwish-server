using System.Numerics;
using DeathWish.Protocol;
using DeathWish.Server;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

/// <summary>
/// Walks Atrium's critical path on foot: yard, balcony ramp, balcony, bridge and crown, then back down the bridge.
/// Coordinates follow docs/AtriumMapDesign.md; each leg stays clear of cover by at least half a player width.
/// </summary>
internal static class AtriumTraversalTests
{
    private const float TICK_SECONDS = 1f / 30;
    private const float STEP_METERS = GameWorld.MOVEMENT_SPEED_METERS_PER_SECOND * TICK_SECONDS;
    private const float HEIGHT_TOLERANCE_METERS = 0.03f;
    private const float POSITION_TOLERANCE_METERS = 0.05f;
    private const float BALCONY_HEIGHT_METERS = 3f;
    private const float CROWN_HEIGHT_METERS = 5f;
    private const float RAMP_LOW_Z_METERS = -4f;
    private const float RAMP_HIGH_Z_METERS = 8f;
    private const float MIN_PROGRESS_METERS = 0.12f;
    private const float CREST_DROP_TOLERANCE_METERS = 0.15f;
    // Bridge deck ends on the diagonal, lips included, and the crown cover's edge plus half a player width.
    private const float BRIDGE_BALCONY_END_METERS = 17.6f;
    private const float BRIDGE_CROWN_END_METERS = 2.8f;
    private const float CROWN_COVER_CLEARANCE_METERS = 1.2f;

    internal static void Run()
    {
        using var player = new TestPlayer();
        Require(player.Position.Length() < HEIGHT_TOLERANCE_METERS, "Spawn on the floor under the crown", player.Position);

        // Under the crown, then east along Z = -2 past the pinwheel and the tall cover.
        player.Walk(0, -1, 12);
        player.Walk(1, 0, 108);
        player.Walk(0, -1, 18);
        player.Walk(1, 0, 18);
        RequireNear(player.Position, new Vector3(21, 0, -5), "Foot of the ramp up to the NE balcony");

        for (int tick = 0; tick < 102; tick++)
        {
            Vector3 previous = player.Position;
            Vector3 next = player.Move(0, 1);
            float rampHeight = Math.Clamp((next.Z - RAMP_LOW_Z_METERS) / (RAMP_HIGH_Z_METERS - RAMP_LOW_Z_METERS), 0, 1) * BALCONY_HEIGHT_METERS;
            // Leaving the crest at walking speed lifts the player a few centimetres before it settles on the
            // balcony, so check against the ramp surface rather than requiring height never to drop.
            Require(next.Z - previous.Z > MIN_PROGRESS_METERS && next.Y >= rampHeight - HEIGHT_TOLERANCE_METERS &&
                next.Y <= rampHeight + 0.35f, $"Continuous climb up the ramp at tick {tick} from {previous}", next);
        }
        // Climbing costs a little horizontal distance, so later legs start from where the player actually is.
        Vector3 balcony = player.Position;
        Require(MathF.Abs(balcony.Y - BALCONY_HEIGHT_METERS) < HEIGHT_TOLERANCE_METERS && balcony.Z > 11.5f && balcony.Z < 12.1f &&
            MathF.Abs(balcony.X - 21) < POSITION_TOLERANCE_METERS, "On the NE balcony", balcony);

        // Along the balcony to the bridge's diagonal (X = Z), keeping clear of the balcony crate.
        player.Walk(-1, 0, 13);
        int northTicks = (int)MathF.Round((player.Position.X - player.Position.Z) / STEP_METERS);
        player.Walk(0, 1, northTicks);
        Vector3 bridgeStart = player.Position;
        Require(MathF.Abs(bridgeStart.Y - BALCONY_HEIGHT_METERS) < HEIGHT_TOLERANCE_METERS &&
            MathF.Abs(bridgeStart.X - bridgeStart.Z) < STEP_METERS && bridgeStart.X > BRIDGE_BALCONY_END_METERS,
            "Balcony end of the bridge", bridgeStart);
        float diagonalOffset = bridgeStart.X - bridgeStart.Z;

        for (int tick = 0; tick < 142; tick++)
        {
            Vector3 previous = player.Position;
            Vector3 next = player.Move(-1, -1);
            // Cresting onto the crown can lift the player briefly, as at the top of the ramp.
            Require(previous.X - next.X > MIN_PROGRESS_METERS / 2 &&
                MathF.Abs(next.X - next.Z - diagonalOffset) < POSITION_TOLERANCE_METERS &&
                next.Y >= previous.Y - CREST_DROP_TOLERANCE_METERS, $"Continuous climb along the bridge at tick {tick} from {previous}", next);
        }
        // Past the bridge's crown end and short of the low cover in the middle of the crown.
        Vector3 crown = player.Position;
        Require(MathF.Abs(crown.Y - CROWN_HEIGHT_METERS) < HEIGHT_TOLERANCE_METERS && crown.X > CROWN_COVER_CLEARANCE_METERS &&
            crown.X < BRIDGE_CROWN_END_METERS && crown.Z > CROWN_COVER_CLEARANCE_METERS && crown.Z < BRIDGE_CROWN_END_METERS,
            "On the crown", crown);

        player.Walk(1, 1, 142);
        Vector3 back = player.Position;
        Require(MathF.Abs(back.Y - BALCONY_HEIGHT_METERS) < HEIGHT_TOLERANCE_METERS && back.X > BRIDGE_BALCONY_END_METERS &&
            back.Z > BRIDGE_BALCONY_END_METERS, "Back down the bridge to the balcony", back);
        Console.WriteLine($"PASS Atrium critical path on foot: ramp to the NE balcony, bridge to the crown {crown} and back");
    }

    private static void RequireNear(Vector3 position, Vector3 expected, string message)
    {
        Require(MathF.Abs(position.Y - expected.Y) < HEIGHT_TOLERANCE_METERS &&
            MathF.Abs(position.X - expected.X) < POSITION_TOLERANCE_METERS &&
            MathF.Abs(position.Z - expected.Z) < POSITION_TOLERANCE_METERS, $"{message}, expected {expected}", position);
    }

    private static void Require(bool condition, string message, Vector3 position)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"{message}: {position}");
        }
    }

    private sealed class TestPlayer : IDisposable
    {
        private readonly ManualTimeProvider _clock = new();
        private readonly EmbeddedChannel _channel;
        private readonly GameWorld _world;
        private uint _sequence;

        internal Vector3 Position => _world.GetPlayers().Single().Position;

        internal TestPlayer()
        {
            var sessions = new SessionManager();
            var rooms = new RoomManager(sessions, 1, 4, 4, _clock, roomMaps: new[] { GameMaps.ATRIUM });
            _world = rooms.GetWorlds().Single();
            // The scripted path starts at the origin; spawn markers are covered by MapResourceTests.
            _world.UsesMapSpawns = false;
            _channel = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
            _channel.WriteInbound(Unpooled.WrappedBuffer(PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(1))));
            _world.Tick(TICK_SECONDS);
        }

        internal Vector3 Move(float x, float z)
        {
            _clock.Advance(TimeSpan.FromSeconds(TICK_SECONDS));
            var input = new MoveInput(_sequence++, x, z);
            _channel.WriteInbound(Unpooled.WrappedBuffer(PacketCodec.EncodeMoveInput(input)));
            _world.Tick(TICK_SECONDS);
            return Position;
        }

        internal void Walk(float x, float z, int ticks)
        {
            for (int tick = 0; tick < ticks; tick++)
            {
                Move(x, z);
            }
        }

        public void Dispose()
        {
            _channel.FinishAndReleaseAll();
            _world.Shutdown();
        }
    }
}

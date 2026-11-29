using DeathWish.Protocol;
using DeathWish.Server;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static partial class AnimationWorldTests
{
    internal static void VerifyLocomotionObserverModes()
    {
        var sessions = new SessionManager();
        var rooms = new RoomManager(sessions, 1, 8, 8, new ManualTimeProvider(), roomMaps: [GameMaps.FLAT]);
        GameWorld world = rooms.GetWorlds()[0];
        var actor = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        var observer = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        try
        {
            JoinAck admission = Join(actor, world, SnapshotMode.Locomotion);
            Join(observer, world, SnapshotMode.Combat);
            var input = new MoveInput(0, 0, 0, MovementButtons.Crouch);
            actor.WriteInbound(Unpooled.WrappedBuffer(PacketCodec.EncodeLocomotionInput(input, default)));
            world.Tick(TICK_SECONDS);

            byte[] actorFrame = ReadFrame(actor);
            byte[] observerFrame = ReadFrame(observer);
            Require(actorFrame[2] == (byte)MessageType.LocomotionWorldSnapshot &&
                observerFrame[2] == (byte)MessageType.CombatWorldSnapshot, "Observers receive their negotiated frame type");
            GaitWorldSnapshot locomotion = GaitSnapshotCodec.DecodeLocomotion(actorFrame[PacketCodec.HEADER_SIZE..]);
            GaitWorldSnapshot combat = GaitSnapshotCodec.DecodeCombat(observerFrame[PacketCodec.HEADER_SIZE..]);
            GaitPlayer crouched = locomotion.Players.Single(p => p.PlayerId == admission.PlayerId);
            Require(!crouched.IsWalking && crouched.Mode == LocomotionMode.Crouch &&
                combat.Players.Single(p => p.PlayerId == admission.PlayerId).Mode == LocomotionMode.Walk &&
                locomotion.Positions.Players.SequenceEqual(combat.Positions.Players),
                "A stationary crouch replicates to the new observer and the old observer receives compatible positions");
            Console.WriteLine("PASS embedded mode 6 and combat observers receive compatible authoritative snapshots");
        }
        finally
        {
            observer.FinishAndReleaseAll();
            actor.FinishAndReleaseAll();
            world.Shutdown();
        }
    }
}

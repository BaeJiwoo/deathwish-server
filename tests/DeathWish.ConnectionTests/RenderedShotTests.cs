using System.Numerics;
using DeathWish.Protocol;
using DeathWish.Server;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static partial class AnimationWorldTests
{
    internal static void VerifyRenderedShots()
    {
        VerifySkippedSnapshot();
        var sessions = new SessionManager();
        var rooms = CreateRoomWithWall(sessions);
        GameWorld world = rooms.GetWorlds()[0];
        var shooter = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        var target = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        try
        {
            JoinAck a = Join(shooter, world, SnapshotMode.Combat);
            JoinAck b = Join(target, world, SnapshotMode.CombatFeedback);
            var feet = new Vector3(a.X, a.Y, a.Z);
            var chest = new Vector3(b.X, b.Y + 1.2f, b.Z);
            Vector3 clearOrigin = chest - Vector3.UnitZ * 0.5f;
            Tick(world, 4);
            long FrameTime(long tick) => (long)Math.Round(tick * (double)TICK_SECONDS * 1_000_000);
            ShotViewTime Latest() => At(FrameTime(world.CurrentTick / TICKS_PER_SNAPSHOT * TICKS_PER_SNAPSHOT));
            ushort TargetHealth() => world.GetPlayers().Single(p => p.PlayerId == b.PlayerId).Health;
            string Fire(Vector3 origin, Vector3 direction, ShotViewTime time)
            {
                return FireRendered(world, shooter, origin - feet, direction, time);
            }

            ShotViewTime midpoint = new(FrameTime(3), FrameTime(6), FrameTime(4) + 100);
            string cover = Fire(feet + Vector3.UnitY * 1.2f, Vector3.Normalize(chest - feet - Vector3.UnitY * 1.2f), midpoint);
            Require(cover.StartsWith("Raycast hit terrain") && TargetHealth() == 100, "The wall at Z=1 occludes the historical torso");
            string miss = Fire(clearOrigin + Vector3.UnitX, Vector3.UnitZ, midpoint);
            Require(miss == "Raycast miss" && TargetHealth() == 100, "A ray beside the torso must miss");
            Require(ReadDamageEvents(target).Count == 0, "Cover and misses cannot trigger a victim indicator");
            string hit = Fire(clearOrigin, Vector3.UnitZ, midpoint);
            Require(hit.EndsWith("[Body]") && TargetHealth() == 75, "An interpolated torso takes damage");

            string Reject(ShotViewTime time) => Fire(clearOrigin, Vector3.UnitZ, time);
            Require(Reject(At(FrameTime(world.CurrentTick + 3))).StartsWith("Raycast rejected"), "Reject future render time");
            Require(Reject(At(FrameTime(8))).StartsWith("Raycast rejected"), "Reject an unpublished endpoint");
            Require(Reject(At(FrameTime(3))).StartsWith("Raycast rejected") && TargetHealth() == 75, "Reject an expired view");
            Tick(world, 6);
            Require(Reject(new ShotViewTime(FrameTime(3), FrameTime(18), FrameTime(17))).StartsWith("Raycast rejected"),
                "Reject an excessive interpolation interval even when the render time is recent");
            ShotViewTime priorLife = Latest();
            for (int i = 0; i < 3; i++)
            {
                Require(Fire(clearOrigin, Vector3.UnitZ, Latest()).EndsWith("[Body]"), "Accepted shot in first life");
            }
            Require(TargetHealth() == 0, "Four accepted hits kill the target");
            Tick(world, 150);
            Require(TargetHealth() == 100, "Target respawned");
            var firstLife = ReadDamageEvents(target);
            Require(firstLife.Count == 4 && firstLife.All(damage => damage.Life == 0),
                "Each damaging shot, including the lethal one, identifies the victim's first life");
            var newOrigin = new Vector3(0, 1.2f, -2f);
            Require(Reject(priorLife).StartsWith("Raycast rejected"), "Pre-death click cannot damage a new life");
            ShotViewTime whileDead = At(FrameTime((world.CurrentTick / 3 - 1) * 3));
            Require(!Fire(newOrigin, Vector3.UnitZ, whileDead).StartsWith("Raycast hit player") && TargetHealth() == 100,
                "A recent view from before respawn must not see the new target body");
            Require(FireRendered(world, target, Vector3.UnitY, Vector3.UnitZ, whileDead).StartsWith("Raycast rejected"),
                "The new shooter life cannot fire from its previous history");
            Tick(world, TICKS_PER_SNAPSHOT);
            Require(Fire(newOrigin, Vector3.UnitZ, Latest()).EndsWith("[Protected]") && TargetHealth() == 100 &&
                ReadDamageEvents(target).Count == 0, "A freshly respawned body stops the shot but takes no damage");
            Require(FireRendered(world, target, new Vector3(-1, 1.2f, 0), Vector3.UnitX, Latest()) == "Raycast rejected: spawn protection" &&
                world.GetPlayers().Single(p => p.PlayerId == a.PlayerId).Health == GaitPlayer.MAX_HEALTH,
                "A protected player cannot fire");
            Tick(world, (int)Math.Ceiling(GameWorld.SPAWN_PROTECTION_MICROSECONDS / 1_000_000.0 / TICK_SECONDS));
            Require(Fire(newOrigin, Vector3.UnitZ, Latest()).EndsWith("[Body]") && TargetHealth() == 75,
                "After three seconds of protection, new-life snapshots can be hit normally");
            DamageTaken respawnHit = ReadDamageEvents(target).Single();
            Require(respawnHit.Life == 1 && Math.Abs((int)respawnHit.IncomingYawCentidegrees) == 18_000,
                "After respawn at the shooter's feet, the event identifies the new life and reverse shot direction");
            Require(Fire(Vector3.UnitY * 3f, -Vector3.UnitY, Latest()).EndsWith("[Head]") &&
                TargetHealth() == 50 && ReadDamageEvents(target).Count == 0,
                "A vertical shot between overlapping players applies damage without inventing a horizontal direction");
            string legacyHit = FireRendered(world, target, new Vector3(-1, 1.2f, 0), Vector3.UnitX, Latest());
            Require(legacyHit.EndsWith("[Body]") && ReadDamageEvents(shooter).Count == 0,
                "A legacy combat client can take damage without receiving the opt-in packet");
            Console.WriteLine("PASS timed shots: sub-tick hit, intentional miss, wall, invalid times, death and respawn");
        }
        finally
        {
            shooter.FinishAndReleaseAll();
            target.FinishAndReleaseAll();
            world.Shutdown();
        }
    }

    private static void VerifyDamageBearing()
    {
        var sessions = new SessionManager();
        var rooms = new RoomManager(sessions, 1, 8, 8, new ManualTimeProvider(), roomMaps: [GameMaps.FLAT]);
        GameWorld world = rooms.GetWorlds()[0];
        var shooter = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        var victim = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        var observer = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        try
        {
            Join(shooter, world, SnapshotMode.CombatFeedback);
            Join(victim, world, SnapshotMode.CombatFeedback);
            Join(observer, world, SnapshotMode.CombatFeedback);
            SendMovement(victim, 0, 1f, 0f);
            Tick(world, 6);
            SendMovement(victim, 1, 0f, 1f);
            SendMovement(shooter, 0, 1f, 0f);
            Tick(world, 3);
            SendMovement(victim, 2, 0f, 0f);
            SendMovement(shooter, 1, 0f, 0f);
            string rearHit = FireRendered(world, shooter, Vector3.UnitY * 1.25f, Vector3.UnitZ, At(300_000));
            DamageTaken rear = ReadDamageEvents(victim).Single();
            Require(rearHit.EndsWith("[Body]") && Math.Abs((int)rear.IncomingYawCentidegrees) == 18_000,
                "The bearing uses both actors' rewind poses, before the shooter strafed and the victim moved");

            SendMovement(shooter, 2, 0f, 1f);
            Tick(world, 15);
            SendMovement(shooter, 3, 0f, 0f);
            Tick(world, 2);
            string sideHit = FireRendered(world, shooter, Vector3.UnitY * 1.25f, -Vector3.UnitX, At(1_000_000));
            DamageTaken side = ReadDamageEvents(victim).Single();
            Require(sideHit.EndsWith("[Body]") && side.IncomingYawCentidegrees == EAST_YAW_CENTIDEGREES,
                "The recipient sees +90 degrees when the shooter is directly east");
            Require(ReadDamageEvents(observer).Count == 0, "A bystander receives no damage indicator");
            Console.WriteLine("PASS victim damage bearings: rewound rear shot, side shot and private delivery");
        }
        finally
        {
            shooter.FinishAndReleaseAll();
            victim.FinishAndReleaseAll();
            observer.FinishAndReleaseAll();
            world.Shutdown();
        }
    }

    private static List<DamageTaken> ReadDamageEvents(EmbeddedChannel channel)
    {
        var events = new List<DamageTaken>();
        while (channel.ReadOutbound<IByteBuffer>() is { } buffer)
        {
            byte[] frame = CopyFrame(buffer);
            if ((MessageType)frame[2] == MessageType.DamageTaken)
            {
                events.Add(ActionCodec.DecodeDamageTaken(frame[PacketCodec.HEADER_SIZE..]));
            }
        }
        return events;
    }

    private static ShotViewTime At(long time) => new(time, time, time);

    private static string FireRendered(GameWorld world, EmbeddedChannel channel, Vector3 offset, Vector3 direction,
        ShotViewTime time, Vector3? muzzleOffset = null)
    {
        CameraRay ray = muzzleOffset is Vector3 muzzle
            ? new CameraRay(offset, direction, time, muzzle)
            : new CameraRay(offset, direction, time);
        channel.WriteInbound(Unpooled.WrappedBuffer(ActionCodec.EncodeRay(ray)));
        world.Tick(TICK_SECONDS);
        var replies = new List<string>();
        while (channel.ReadOutbound<IByteBuffer>() is { } buffer)
        {
            byte[] frame = CopyFrame(buffer);
            if ((MessageType)frame[2] == MessageType.RaycastResult)
            {
                replies.Add(PacketCodec.DecodeEcho(frame[PacketCodec.HEADER_SIZE..]));
            }
        }
        return replies.Single();
    }

    private static void VerifySkippedSnapshot()
    {
        var history = new ShotPoseHistory();
        var still = new ShotPose(Vector3.Zero, 0, 0, false, new AimAngles(0, 0));
        history.Record(100_000, still);
        history.Record(200_000, still with { Feet = Vector3.UnitX });
        history.Record(300_000, still);
        Require(history.TrySample(new ShotViewTime(100_000, 300_000, 200_000), out var sampled) && sampled.Feet == Vector3.Zero,
            "Use the endpoints displayed by the client when a middle snapshot was coalesced");
        Require(history.TrySample(At(200_000), out sampled) && sampled.Feet == Vector3.UnitX, "Exact received snapshot");
        var left = still with { HipYaw = -6000, Aim = new AimAngles(-6000, 0) };
        var right = still with { HipYaw = 6000, Aim = new AimAngles(6000, 0) };
        var turning = new ShotPoseSample(left, right, 0.5f);
        Span<BepuPhysics.RigidPose> boxes = stackalloc BepuPhysics.RigidPose[AnimationRig.BONE_COUNT];
        Span<AnimationBonePose> facingForward = stackalloc AnimationBonePose[AnimationRig.BONE_COUNT];
        turning.WriteBoxes(boxes);
        still.WriteBones(facingForward);
        for (int index = 1; index < boxes.Length; index++)
        {
            Require(Vector3.Distance(boxes[index].Position, facingForward[index].BoxCenter) < POSE_TOLERANCE_METERS,
                "An interpolated turn preserves each bone's attachment and box offset");
        }
    }

    private static RoomManager CreateRoomWithWall(SessionManager sessions, CharacterCatalog? characters = null)
    {
        return CreateRoomWithMap(sessions, """
            {"version":1,"units":"meters","upAxis":"Y","frontFace":"clockwise","objects":[
              {"name":"floor","vertices":[[-10,0,-10],[10,0,-10],[10,0,10],[-10,0,10]],"triangles":[[0,1,2],[0,2,3],[2,1,0],[3,2,0]]},
              {"name":"wall","vertices":[[-4,0,1],[-4,3,1],[4,3,1],[4,0,1]],"triangles":[[0,1,2],[0,2,3],[2,1,0],[3,2,0]]}]}
            """, characters);
    }

    private static RoomManager CreateRoomWithMap(SessionManager sessions, string mapJson, CharacterCatalog? characters = null)
    {
        const string MAP_VARIABLE = "DEATHWISH_MAP_PATH";
        string? previous = Environment.GetEnvironmentVariable(MAP_VARIABLE);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, mapJson);
            Environment.SetEnvironmentVariable(MAP_VARIABLE, path);
            return new RoomManager(sessions, 1, 8, 8, new ManualTimeProvider(), characters: characters ?? EquippedCharacterFixture.Catalog);
        }
        finally
        {
            Environment.SetEnvironmentVariable(MAP_VARIABLE, previous);
            File.Delete(path);
        }
    }
}

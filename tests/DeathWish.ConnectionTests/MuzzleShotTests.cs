using System.Numerics;
using DeathWish.Protocol;
using DeathWish.Server;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static partial class AnimationWorldTests
{
    private static void VerifyMuzzleShots()
    {
        VerifyAtriumPillarClearance();
        const string SHOOTING_LANE = """
            {"version":1,"units":"meters","upAxis":"Y","frontFace":"clockwise",
             "spawns":[{"position":[0,0,0]},{"position":[0,0,5]}],"objects":[
              {"name":"floor","vertices":[[-5,0,-6],[5,0,-6],[5,0,110],[-5,0,110]],"triangles":[[0,1,2],[0,2,3],[2,1,0],[3,2,0]]},
              {"name":"cover","vertices":[[-0.35,0,1],[-0.35,3,1],[0.35,3,1],[0.35,0,1]],"triangles":[[0,1,2],[0,2,3],[2,1,0],[3,2,0]]},
              {"name":"near-panel","vertices":[[-3,0,102],[-3,1.45,102],[3,1.45,102],[3,0,102]],"triangles":[[0,1,2],[0,2,3],[2,1,0],[3,2,0]]},
              {"name":"far-panel","vertices":[[-3,1.45,106.4],[-3,3,106.4],[3,3,106.4],[3,1.45,106.4]],"triangles":[[0,1,2],[0,2,3],[2,1,0],[3,2,0]]}]}
            """;
        var sessions = new SessionManager();
        RoomManager rooms = CreateRoomWithMap(sessions, SHOOTING_LANE);
        GameWorld world = rooms.GetWorlds()[0];
        var shooter = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        var target = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        try
        {
            JoinAck a = Join(shooter, world, SnapshotMode.ScoredCombat);
            JoinAck b = Join(target, world, SnapshotMode.ScoredCombat);
            Tick(world, TICKS_PER_SNAPSHOT);
            Vector3 Chest() => world.GetPlayers().Single(p => p.PlayerId == b.PlayerId).Position + Vector3.UnitY * 1.2f;
            Vector3 ShooterFeet() => world.GetPlayers().Single(p => p.PlayerId == a.PlayerId).Position;
            ushort Health() => world.GetPlayers().Single(p => p.PlayerId == b.PlayerId).Health;
            ShotViewTime Latest() => At(BarrierTime(world.CurrentTick / TICKS_PER_SNAPSHOT * TICKS_PER_SNAPSHOT));
            var camera = new Vector3(1.3f, 1.4f, -2f);
            var muzzle = new Vector3(0.2f, 1.4f, 0.72f);
            Vector3 aimed = Vector3.Normalize(Chest() - (ShooterFeet() + camera));
            string blocked = FireRendered(world, shooter, camera, aimed, Latest(), muzzle);
            Require(blocked.StartsWith("Raycast hit terrain") && blocked.Contains(", 1.00)") && Health() == 100,
                $"When the shoulder camera sees the torso past cover, the barrel hits the wall: {blocked}");
            string emptyLane = FireRendered(world, shooter, camera, Vector3.UnitZ, Latest(), muzzle);
            Require(emptyLane.StartsWith("Raycast hit terrain") && emptyLane.EndsWith("0.28 m"),
                $"Cover still stops a shot when the crosshair sees open space; distance starts at the socket: {emptyLane}");
            string throughWall = FireRendered(world, shooter, camera, aimed, Latest(), new Vector3(0.2f, 1.4f, 1.12f));
            Require(throughWall == "Raycast rejected: muzzle obstructed" && Health() == 100,
                $"An animated barrel poking through thin cover cannot damage a player beyond it: {throughWall}");
            string unreachable = FireRendered(world, shooter, camera, aimed, Latest(), new Vector3(-1.2f, 1.4f, 0.2f));
            Require(unreachable.StartsWith("Raycast rejected") && Health() == 100,
                "The server rejects a socket displaced outside the rifle's reach even when the wire offset is in bounds");

            ShotViewTime atCover = Latest();
            SendMovement(shooter, 0, 1, 0);
            Tick(world, 4);
            SendMovement(shooter, 1, 0, 0);
            Require(ShooterFeet().X > 0.5f, "The shooter stepped clear of the cover after the click");
            string historical = FireRendered(world, shooter, camera, aimed, atCover, muzzle);
            Require(historical.StartsWith("Raycast hit terrain") && historical.Contains(", 1.00)") && Health() == 100,
                $"A late shot uses the displayed feet to place its muzzle behind cover: {historical}");
            Tick(world, TICKS_PER_SNAPSHOT);
            aimed = Vector3.Normalize(Chest() - (ShooterFeet() + camera));
            string body = FireRendered(world, shooter, camera, aimed, Latest(), muzzle);
            Require(body.EndsWith("[Body]") && Health() == 75 && ReadDamageEvents(target).Count == 1,
                $"The unobstructed barrel converges on the torso visible under the crosshair: {body}");
            string intercepted = FireRendered(world, target, new Vector3(2f, 1.2f, 3f), -Vector3.UnitZ,
                Latest(), new Vector3(0.6f, 1.2f, -0.72f));
            Require(intercepted.StartsWith($"Raycast hit player {a.PlayerId} ") &&
                world.GetPlayers().Single(p => p.PlayerId == a.PlayerId).Health == 75,
                $"A player standing across the barrel path takes the shot even when the camera ray misses them: {intercepted}");

            var rangeCamera = new Vector3(0.2f, 1.4f, 4f);
            string nearPanel = FireRendered(world, target, rangeCamera, Vector3.UnitZ, Latest(), muzzle);
            Require(nearPanel.Contains(", 102.00)") && nearPanel.EndsWith("96.28 m"),
                $"Caster at Z=5 with a barrel 0.72 metres ahead reports distance from Z=5.72: {nearPanel}");
            rangeCamera.Y = 1.5f;
            muzzle.Y = 1.5f;
            string farPanel = FireRendered(world, target, rangeCamera, Vector3.UnitZ, Latest(), muzzle);
            Require(farPanel == "Raycast miss",
                $"A panel within 100m of the camera but beyond the muzzle's 100m range is a miss: {farPanel}");
            Console.WriteLine("PASS muzzle shots: shoulder convergence, near cover, protruding socket, rewound muzzle, damage and range");
        }
        finally
        {
            target.FinishAndReleaseAll();
            shooter.FinishAndReleaseAll();
            world.Shutdown();
        }
    }

    private static void VerifyAtriumPillarClearance()
    {
        var sessions = new SessionManager();
        var rooms = new RoomManager(sessions, 1, 8, 8, new ManualTimeProvider(), roomMaps: [GameMaps.ATRIUM], characters: EquippedCharacterFixture.Catalog);
        GameWorld world = rooms.GetWorlds().Single();
        world.UsesMapSpawns = false;
        var shooter = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        var target = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        try
        {
            JoinAck a = Join(shooter, world, SnapshotMode.ScoredCombat);
            JoinAck b = Join(target, world, SnapshotMode.ScoredCombat);
            Vector3 Feet(long id) => world.GetPlayers().Single(player => player.PlayerId == id).Position;
            ushort Health() => world.GetPlayers().Single(player => player.PlayerId == b.PlayerId).Health;
            ShotViewTime Latest() => At(BarrierTime(world.CurrentTick / TICKS_PER_SNAPSHOT * TICKS_PER_SNAPSHOT));
            var camera = new Vector3(1.55f, 1.55f, -3.3f);
            var muzzle = new Vector3(0.21f, 1.47f, 0.74f);
            Vector3 Aim() => Vector3.Normalize(Feet(b.PlayerId) + Vector3.UnitY * 1.2f - (Feet(a.PlayerId) + camera));
            int DrainRemoteShots()
            {
                int shots = 0;
                while (target.ReadOutbound<IByteBuffer>() is { } buffer)
                {
                    if (CopyFrame(buffer)[2] == (byte)MessageType.ShotFired)
                    {
                        shots++;
                    }
                }
                return shots;
            }

            uint sequence = 0;
            void WalkShooter(float x, float z, int ticks)
            {
                SendMovement(shooter, sequence++, x, z);
                Tick(world, ticks);
                SendMovement(shooter, sequence++, 0, 0);
                Tick(world, TICKS_PER_SNAPSHOT);
            }

            // Walk the target up the west side of CrownPillar_N, then place it in the lane behind the pillar.
            SendMovement(target, 0, 0, 1);
            Tick(world, 36);
            SendMovement(target, 1, 1, 0);
            Tick(world, 10);
            SendMovement(target, 2, 0, 0);
            WalkShooter(0, 1, 22);
            string clearBarrel = FireRendered(world, shooter, camera, Aim(), Latest(), muzzle);
            Require(clearBarrel.StartsWith("Raycast hit terrain") && clearBarrel.Contains(", 4.60)") &&
                DrainRemoteShots() == 1 && Health() == 100, $"A clear rifle fires into the near face of CrownPillar_N: {clearBarrel}");
            WalkShooter(0, 1, 1);
            float gap = 4.6f - (Feet(a.PlayerId).Z + muzzle.Z);
            Require(gap > 0 && gap < CameraRay.MUZZLE_CLEARANCE_METERS, $"Real Atrium muzzle gap {gap}m");
            string nearFace = FireRendered(world, shooter, camera, Aim(), Latest(), muzzle);
            int observed = DrainRemoteShots();

            WalkShooter(0, 1, 1);
            string embedded = FireRendered(world, shooter, camera, Aim(), Latest(), muzzle);
            string legacy = FireRendered(world, shooter, camera, Aim(), Latest());
            int embeddedEvents = DrainRemoteShots();
            Require(Feet(a.PlayerId).Z + muzzle.Z > 4.6f, "The rendered barrel is inside CrownPillar_N");
            WalkShooter(1, 0, 3);
            var grazingSocket = new Vector3(0.417f - Feet(a.PlayerId).X, 1.47f, 0.74f);
            string grazing = FireRendered(world, shooter, camera, Aim(), Latest(), grazingSocket);
            int grazingEvents = DrainRemoteShots();
            Require(grazing == "Raycast rejected: muzzle obstructed" && grazingEvents == 0 && Health() == 100,
                $"A barrel whose centreline clears the pillar's side by 17 mm still overlaps it: {grazing}; remote shots={grazingEvents}, HP={Health()}");
            Require(nearFace == "Raycast rejected: muzzle obstructed" && observed == 0,
                $"A muzzle {gap:F3}m before the pillar must not fire: {nearFace}; remote shots={observed}");
            Require(embedded == "Raycast rejected: muzzle obstructed" && legacy == embedded && embeddedEvents == 0,
                $"Both current and legacy scored shots stop when the muzzle penetrates the pillar: {embedded}, {legacy}");
            WalkShooter(1, 0, 5);
            string free = FireRendered(world, shooter, camera, Aim(), Latest(), muzzle);
            Require(free.EndsWith("[Body]") && Health() == 75 && DrainRemoteShots() == 1,
                $"Stepping out from the same Atrium pillar restores damage and remote fire: {free}");
            Console.WriteLine($"PASS Atrium CrownPillar_N: muzzle gap {gap:F3}m and embedded muzzle suppress damage and remote shots; clear shot resumes");
        }
        finally
        {
            target.FinishAndReleaseAll();
            shooter.FinishAndReleaseAll();
            world.Shutdown();
        }
    }
}

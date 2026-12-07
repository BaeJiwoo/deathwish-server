using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using DeathWish.Protocol;
using DeathWish.Server;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static partial class AnimationWorldTests
{
    private const int FIRST_CLICK_TICK = 66;
    private const int LAST_CLICK_TICK = 71;
    private const int STRAFE_START_TICK = 56;

    private sealed record StrafeCase(string Name, int ShooterX, int TargetX);
    private static readonly StrafeCase[] StrafeCases =
    [
        new("standing", 0, 0), new("shooter-right", 1, 0), new("shooter-left", -1, 0),
        new("target-right", 0, 1), new("both-right", 1, 1)
    ];

    internal static void RunMovingAimReplay(string stage, string directory)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (stage == "prepare")
        {
            Directory.CreateDirectory(directory);
            foreach (StrafeCase scenario in StrafeCases)
            {
                using var snapshots = File.CreateText(Path.Combine(directory, scenario.Name + ".frames"));
                ReplayWorld(scenario, LAST_CLICK_TICK, snapshots, null, "original", null);
            }
            File.WriteAllLines(Path.Combine(directory, "click-ticks.txt"),
                Enumerable.Range(FIRST_CLICK_TICK, LAST_CLICK_TICK - FIRST_CLICK_TICK + 1).Select(tick => tick.ToString()));
            return;
        }
        if (stage != "resolve")
        {
            throw new ArgumentException("Expected prepare or resolve.");
        }

        var shots = File.ReadLines(Path.Combine(directory, "unity-rays.jsonl"))
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line))
            .ToDictionary(row => (row.GetProperty("scenario").GetString()!, row.GetProperty("tick").GetInt32()));
        bool isTimed = shots.Values.All(row => (MessageType)Convert.FromBase64String(row.GetProperty("frame").GetString()!)[2]
            is MessageType.RenderedCameraRay or MessageType.RenderedMuzzleRay);
        if (isTimed)
        {
            using var verification = File.CreateText(Path.Combine(directory, "moving-aim-compensated.csv"));
            verification.WriteLine("scenario,clickTick,resolveTick,fromUs,toUs,renderUs,crosshairErrorPx,hpBefore,hpAfter,serverReply,wireFrameBase64");
            foreach (StrafeCase scenario in StrafeCases)
            {
                for (int tick = FIRST_CLICK_TICK; tick <= LAST_CLICK_TICK; tick++)
                {
                    ReplayWorld(scenario, tick, null, shots[(scenario.Name, tick)], "compensated", verification);
                }
            }
            Console.WriteLine("PASS 30 rendered camera rays: body hit and 25 damage at all six click times in each movement case.");
            return;
        }
        using var log = File.CreateText(Path.Combine(directory, "moving-aim.csv"));
        log.WriteLine("scenario,mode,clickTick,serverStateTick,resolveTick,renderTimeSeconds,displayShooterM,serverShooterM," +
            "displayTargetM,serverTargetM,cameraOriginM,serverRayOriginM,rayDirection,aimPointM,clearPixelAlpha,bodyPixelAlpha," +
            "scenePixelWithBody,scenePixelWithoutBody,crosshairErrorPx,originShiftXM,targetShiftXM," +
            "distanceToCurrentAimPointM,hpBefore,hpAfter,serverReply,wireFrameBase64");
        foreach (StrafeCase scenario in StrafeCases)
        {
            for (int tick = FIRST_CLICK_TICK; tick <= LAST_CLICK_TICK; tick++)
            {
                JsonElement capture = shots[(scenario.Name, tick)];
                ReplayWorld(scenario, tick, null, capture, "original", log);
                if (scenario.ShooterX != 0 && scenario.TargetX == 0)
                {
                    ReplayWorld(scenario, tick, null, capture, "camera-origin-control", log);
                }
                if (scenario.ShooterX == 0 && scenario.TargetX != 0)
                {
                    double renderTick = capture.GetProperty("renderTimeSeconds").GetDouble() / TICK_SECONDS;
                    int sampledTick = (int)Math.Round(renderTick);
                    Require(Math.Abs(renderTick - sampledTick) < 0.001, "This control requires an exact historical tick");
                    ReplayWorld(scenario, sampledTick, null, capture, "render-tick-control", log);
                }
            }
        }
    }

    private static void ReplayWorld(StrafeCase scenario, int stateTick, TextWriter? snapshots,
        JsonElement? capture, string mode, TextWriter? log)
    {
        var sessions = new SessionManager();
        var clock = new ManualTimeProvider();
        var rooms = new RoomManager(sessions, 2, 8, 8, clock);
        GameWorld world = rooms.GetWorlds()[0];
        var shooter = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        var target = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        try
        {
            long shooterId = Join(shooter, world, SnapshotMode.Combat).PlayerId;
            long targetId = Join(target, world, SnapshotMode.Combat).PlayerId;
            for (int tick = (int)world.CurrentTick + 1; tick <= stateTick; tick++)
            {
                // Establish a clear lane, then strafe for long enough to fill the interpolation buffer.
                bool strafe = tick >= STRAFE_START_TICK;
                SendReplayMovement(shooter, tick, strafe ? scenario.ShooterX : 0, 0);
                SendReplayMovement(target, tick, strafe ? scenario.TargetX : 0, tick <= 45 ? 1 : 0);
                clock.Advance(TimeSpan.FromSeconds(TICK_SECONDS));
                world.Tick(TICK_SECONDS);
                while (shooter.ReadOutbound<IByteBuffer>() is { } buffer)
                {
                    byte[] frame = CopyFrame(buffer);
                    if ((MessageType)frame[2] == MessageType.CombatWorldSnapshot)
                    {
                        snapshots?.WriteLine(Convert.ToBase64String(frame));
                    }
                }
            }
            if (capture is JsonElement row)
            {
                PlayerState shooterState = world.GetPlayers().Single(p => p.PlayerId == shooterId);
                PlayerState targetState = world.GetPlayers().Single(p => p.PlayerId == targetId);
                ResolveCapturedRay(world, shooter, shooterState, targetState, row, mode, log!);
            }
        }
        finally
        {
            shooter.FinishAndReleaseAll();
            target.FinishAndReleaseAll();
            world.Shutdown();
        }
    }

    private static void SendReplayMovement(EmbeddedChannel channel, int tick, float x, float z)
    {
        var movement = new MoveInput((uint)tick, x, z);
        channel.WriteInbound(Unpooled.WrappedBuffer(PacketCodec.EncodeAimedMoveInput(movement, new AimAngles(0, 0))));
    }

    private static void ResolveCapturedRay(GameWorld world, EmbeddedChannel channel, PlayerState shooter,
        PlayerState target, JsonElement capture, string mode, TextWriter log)
    {
        Vector3 ReadVector(string key)
        {
            JsonElement v = capture.GetProperty(key);
            return new Vector3(v.GetProperty("x").GetSingle(), v.GetProperty("y").GetSingle(), v.GetProperty("z").GetSingle());
        }
        static string VectorField(Vector3 v) => $"{v.X:F5} {v.Y:F5} {v.Z:F5}";

        byte[] frame = Convert.FromBase64String(capture.GetProperty("frame").GetString()!);
        CameraRay ray = ActionCodec.DecodeRay((MessageType)frame[2], frame[PacketCodec.HEADER_SIZE..]);
        Vector3 camera = ReadVector("camera");
        Vector3 shownShooter = ReadVector("shooter");
        Vector3 shownTarget = ReadVector("target");
        Vector3 aim = ReadVector("aim");
        Require(capture.GetProperty("clearPixelAlpha").GetInt32() == 0 && capture.GetProperty("bodyPixelAlpha").GetInt32() == 255 &&
            capture.GetProperty("scenePixelWithBody").GetString() != capture.GetProperty("scenePixelWithoutBody").GetString() &&
            capture.GetProperty("errorPx").GetSingle() < 0.5f &&
            Vector3.Distance(shownShooter + ray.Offset, camera) < 0.0001f, "Unity ray capture must match its camera");
        if (mode == "camera-origin-control")
        {
            ray = new CameraRay(camera - shooter.Position, ray.Direction);
            frame = ActionCodec.EncodeRay(ray);
        }
        Vector3 origin = shooter.Position + ray.Offset;
        Vector3 currentAim = aim + (target.Position - shownTarget);
        float distance = Vector3.Cross(currentAim - origin, ray.Direction).Length();
        long stateTick = world.CurrentTick;
        channel.WriteInbound(Unpooled.WrappedBuffer(frame));
        world.Tick(TICK_SECONDS);
        string? reply = null;
        while (channel.ReadOutbound<IByteBuffer>() is { } buffer)
        {
            byte[] response = CopyFrame(buffer);
            if ((MessageType)response[2] == MessageType.RaycastResult)
            {
                Require(reply == null, "One reply per shot");
                reply = Encoding.UTF8.GetString(response.AsSpan(PacketCodec.HEADER_SIZE));
            }
        }
        Require(reply != null, "Missing shot result");
        ushort health = world.GetPlayers().Single(p => p.PlayerId == target.PlayerId).Health;
        if (ray.ViewTime is ShotViewTime view)
        {
            long renderUs = (long)Math.Round(capture.GetProperty("renderTimeSeconds").GetDouble() * 1_000_000);
            Require(view.RenderMicroseconds == renderUs && health == 75 &&
                reply!.StartsWith($"Raycast hit player {target.PlayerId} at ", StringComparison.Ordinal) &&
                reply.EndsWith("[Body]", StringComparison.Ordinal), $"Unexpected timed shot: {reply}, HP {health}");
            log.WriteLine(string.Join(",", capture.GetProperty("scenario").GetString(), capture.GetProperty("tick"),
                world.CurrentTick, view.FromMicroseconds, view.ToMicroseconds, view.RenderMicroseconds,
                capture.GetProperty("errorPx"), target.Health, health, "\"" + reply + "\"", Convert.ToBase64String(frame)));
            return;
        }
        log.WriteLine(string.Join(",", capture.GetProperty("scenario").GetString(), mode,
            capture.GetProperty("tick"), stateTick, world.CurrentTick,
            capture.GetProperty("renderTimeSeconds"), VectorField(shownShooter), VectorField(shooter.Position),
            VectorField(shownTarget), VectorField(target.Position), VectorField(camera), VectorField(origin),
            VectorField(ray.Direction), VectorField(aim), capture.GetProperty("clearPixelAlpha"),
            capture.GetProperty("bodyPixelAlpha"), capture.GetProperty("scenePixelWithBody"), capture.GetProperty("scenePixelWithoutBody"),
            capture.GetProperty("errorPx"),
            (origin.X - camera.X).ToString("F5"), (target.Position.X - shownTarget.X).ToString("F5"),
            distance.ToString("F5"), target.Health, health, "\"" + reply + "\"", Convert.ToBase64String(frame)));
    }
}

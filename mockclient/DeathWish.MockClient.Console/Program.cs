using DeathWish.MockClient.Core;
using DeathWish.Protocol;
using System.Globalization;
using System.Numerics;

if (args.Length > 3 || !int.TryParse(args.ElementAtOrDefault(1) ?? "7777", out int port) || port is < 1 or > 65535)
{
    Console.Error.WriteLine("Usage: DeathWish.MockClient.Console [host] [port] [message]");
    return 1;
}

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancelHandler;

try
{
    using var client = new ConnectionTestClient();
    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token))
    {
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(args.ElementAtOrDefault(0) ?? "127.0.0.1", port, timeout.Token);
    }
    Console.WriteLine("Connected. Enter a message, /join <roomId>, /joinshoot <roomId>, /aim <yaw> <pitch>, /fire, /jump, /state, /move <x> <z>, /wasd, or /quit to disconnect.");
    uint movementSequence = 0;
    var aim = new AimAngles(0, 0);
    bool hasWorldAdmission = false;
    bool hasShootingAdmission = false;
    long localPlayerId = 0;

    do
    {
        string? message;
        if (args.Length == 3)
        {
            message = args[2];
        }
        else
        {
            // Console input can block synchronously even through ReadLineAsync.
            Task<string?> input = Task.Run(() => Console.ReadLine());
            await Task.WhenAny(input, client.Disconnected).WaitAsync(cancellation.Token);
            if (client.Disconnected.IsCompleted)
            {
                Console.WriteLine($"Server connection closed. {client.DisconnectError?.Message}");
                return client.DisconnectError is null ? 0 : 1;
            }

            message = await input;
        }
        if (message is null or "/quit") break;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        string[] parts = message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.FirstOrDefault() is "/join" or "/joinshoot")
        {
            if (parts.Length != 2 || !int.TryParse(parts[1], out int roomId) || roomId < JoinRoomRequest.AUTO_ROOM_ID)
            {
                Console.Error.WriteLine($"Usage: {parts[0]} <roomId> (0 for automatic matchmaking)");
                if (args.Length == 3) return 1;
                continue;
            }

            JoinRoomResponse response = parts[0] == "/joinshoot"
                ? await client.JoinShootingRoomAsync(roomId, timeout.Token)
                : await client.JoinRoomAsync(roomId, timeout.Token);
            Console.WriteLine($"Join room {response.RoomId}: {response.Result}");
            if (response.Result == RoomJoinResult.Success)
            {
                JoinAck ack = await client.WaitForAdmissionAsync(timeout.Token);
                hasWorldAdmission = true;
                hasShootingAdmission = parts[0] == "/joinshoot";
                localPlayerId = ack.PlayerId;
                Console.WriteLine($"World ready: PlayerId={ack.PlayerId}, ServerTick={ack.ServerTick}, Spawn=({ack.X}, {ack.Y}, {ack.Z})");
            }
            if (args.Length == 3 && response.Result != RoomJoinResult.Success) return 1;
        }
        else if (parts.FirstOrDefault() is "/aim" or "/fire" or "/jump" or "/state")
        {
            if (!hasWorldAdmission)
            {
                Console.Error.WriteLine("Join a room first. Use /joinshoot <roomId> for aim and shot replication.");
                if (args.Length == 3)
                {
                    return 1;
                }
                continue;
            }
            switch (parts[0])
            {
                case "/aim":
                    const float CENTIDEGREES_PER_DEGREE = 100;
                    if (parts.Length != 3 ||
                        !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float yawDegrees) ||
                        !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float pitchDegrees) ||
                        !float.IsFinite(yawDegrees) || !float.IsFinite(pitchDegrees) ||
                        Math.Abs(yawDegrees) > 180 || Math.Abs(pitchDegrees) > 90)
                    {
                        Console.Error.WriteLine("Usage: /aim <yaw degrees -180..180> <pitch degrees -90..90>");
                        continue;
                    }
                    aim = new AimAngles((short)(yawDegrees * CENTIDEGREES_PER_DEGREE),
                        (short)(pitchDegrees * CENTIDEGREES_PER_DEGREE));
                    await client.SendAimedMoveAsync(new MoveInput(movementSequence++, 0, 0), aim, timeout.Token);
                    Console.WriteLine("Aim sent (movement stopped).");
                    break;
                case "/jump":
                    await client.SendJumpAsync(timeout.Token);
                    Console.WriteLine("Jump sent.");
                    break;
                case "/fire":
                    const float RADIANS_PER_CENTIDEGREE = MathF.PI / 18000;
                    float yawRadians = aim.YawCentidegrees * RADIANS_PER_CENTIDEGREE;
                    float pitchRadians = aim.PitchCentidegrees * RADIANS_PER_CENTIDEGREE;
                    var direction = new Vector3(MathF.Sin(yawRadians) * MathF.Cos(pitchRadians),
                        -MathF.Sin(pitchRadians), MathF.Cos(yawRadians) * MathF.Cos(pitchRadians));
                    await client.SendRayAsync(new CameraRay(Vector3.Zero, direction), timeout.Token);
                    Console.WriteLine("Shot sent. Use /state to read the result.");
                    break;
                case "/state":
                    Console.WriteLine($"Tick={client.LatestSnapshot?.ServerTick}");
                    if (client.LatestGaitSnapshot is { } gaitSnapshot)
                    {
                        foreach (GaitPlayer player in gaitSnapshot.Players)
                        {
                            Console.WriteLine($"Player={player.PlayerId} Walking={player.IsWalking} Phase={player.CyclePhase} Aim=({player.Aim.YawCentidegrees / 100f}, {player.Aim.PitchCentidegrees / 100f})");
                        }
                    }
                    while (client.TryReadRaycastResult(out string? result))
                    {
                        Console.WriteLine(result);
                    }
                    while (client.TryReadShotFired(out ShotFired shot))
                    {
                        Console.WriteLine($"Shot Player={shot.PlayerId} TimeUs={shot.ServerTimeMicroseconds}");
                    }
                    break;
            }
        }
        else if (parts.FirstOrDefault() == "/wasd")
        {
            if (!hasWorldAdmission)
            {
                Console.Error.WriteLine("Join a room before starting WASD mode.");
                continue;
            }
            movementSequence = await WasdMode.RunAsync(client, localPlayerId, movementSequence, cancellation.Token);
            Console.WriteLine("Enter /wasd, /move, a message, or /quit.");
        }
        else if (parts.FirstOrDefault() == "/move")
        {
            if (parts.Length != 3 ||
                !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
                !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
                !float.IsFinite(x) || !float.IsFinite(z) || Math.Abs(x) > 1 || Math.Abs(z) > 1)
            {
                Console.Error.WriteLine("Usage: /move <x> <z>, each component within [-1, 1]. Use /move 0 0 to stop.");
                if (args.Length == 3)
                {
                    return 1;
                }
                continue;
            }
            if (!hasWorldAdmission)
            {
                Console.Error.WriteLine("Join a room before sending movement.");
                if (args.Length == 3)
                {
                    return 1;
                }
                continue;
            }

            if (hasShootingAdmission)
            {
                await client.SendAimedMoveAsync(new MoveInput(movementSequence, x, z), aim, timeout.Token);
            }
            else
            {
                await client.SendMoveAsync(new MoveInput(movementSequence, x, z), timeout.Token);
            }
            Console.WriteLine($"Movement sent: sequence={movementSequence}, X={x}, Z={z}. Expires without refresh; snapshots arrive asynchronously.");
            movementSequence = unchecked(movementSequence + 1);
        }
        else
        {
            string response = await client.EchoAsync(message, timeout.Token);
            Console.WriteLine($"Sent: {message}");
            Console.WriteLine($"Received: {response}");
            Console.WriteLine("Echo PASS");
        }
    } while (args.Length != 3);
    return 0;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Connection test timed out after 5 seconds.");
    return 1;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Connection test failed: {exception.Message}");
    return 1;
}
finally
{
    Console.CancelKeyPress -= cancelHandler;
    Console.WriteLine("Disconnected.");
}

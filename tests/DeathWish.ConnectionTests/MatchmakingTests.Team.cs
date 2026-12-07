using System.Numerics;
using DeathWish.Server;
using DeathWish.Protocol;
using DotNetty.Transport.Channels.Embedded;

internal static partial class MatchmakingTests
{
    internal static void VerifyTeamMatch()
    {
        using var match = new Match(1, enableTeamMatch: true);
        var clients = Enumerable.Range(0, 7).Select(_ => match.Connect()).ToArray();
        RoomJoinResult Enter(EmbeddedChannel client)
        {
            Send(client, PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(JoinRoomRequest.TEAM_ROOM_ID, CharacterId.Bob)));
            return PacketCodec.DecodeJoinRoomResponse(ReadFrame(client)[PacketCodec.HEADER_SIZE..]).Result;
        }

        var results = clients.AsParallel().AsOrdered().Select(Enter).ToArray();
        Require(results.Count(r => r == RoomJoinResult.Success) == 6 && results.Count(r => r == RoomJoinResult.RoomFull) == 1,
            "Exactly six team seats admitted under simultaneous requests");
        match.Tick();
        Require(match.Rooms.GetWorlds().First().PlayerCount == 0 && match.Rooms.GetWorlds().Last().PlayerCount == 6,
            "Team players occupy only the dedicated world");
        TeamMatchState Latest(EmbeddedChannel client)
        {
            byte[] frame = Drain(client).Last(f => (MessageType)f[2] == MessageType.TeamMatchState);
            return TeamMatchState.Decode(frame[PacketCodec.HEADER_SIZE..]);
        }
        var joined = clients.Where((_, i) => results[i] == RoomJoinResult.Success).ToArray();
        var waiting = clients.Single(c => !joined.Contains(c));
        var countdown = Latest(joined[0]);
        Require(countdown.Phase == MatchPhase.Countdown && countdown.Slots.Distinct().Count() == 6 &&
            countdown.Slots.All(id => id > 0), "Six distinct players start countdown");
        var spawns = DeathWish.Server.Physics.MapResources.Load(GameMaps.ATRIUM).Markers;
        var players = match.Rooms.GetWorlds().Last().GetPlayers();
        Require(players.Select(p => p.Position).Distinct().Count() == 6 && players.All(p => spawns.Any(m =>
            m.Position == p.Position && m.Team == countdown.TeamOf(p.PlayerId))), "Every player uses a distinct own-team marker");
        joined[5].CloseAsync().GetAwaiter().GetResult();
        match.Tick();
        Require(Latest(joined[0]).Phase == MatchPhase.Waiting, "Departure cancels countdown");
        Require(Enter(waiting) == RoomJoinResult.Success, "Vacant seat can be reclaimed");
        joined[5] = waiting;
        match.Tick();
        for (int i = 0; i < 95; i++)
        {
            match.Tick();
        }
        foreach (var client in joined)
        {
            TeamMatchState state = Latest(client);
            Require(state.Phase == MatchPhase.Playing && state.MatchId == countdown.MatchId &&
                state.DeadlineMicroseconds - state.NowMicroseconds <= 300_000_000 &&
                state.DeadlineMicroseconds - state.NowMicroseconds > 299_000_000,
                "All six clients enter the same five-minute match");
        }
        var world = match.Rooms.GetWorlds().Last();
        var roster = world.GetPlayers();
        var sockets = joined.ToDictionary(c => roster.Single(p =>
            p.SessionId == c.Pipeline.Get<GameChannelHandler>().Session!.SessionId).PlayerId);
        for (int i = 0; i < 9; i++)
        {
            match.Tick();
        }
        var current = Latest(joined[0]);
        bool sawFriendly = false;
        bool sawEnemyDeath = false;
        uint sequence = 0;
        for (int tick = 0; tick < 1800 && !sawEnemyDeath; tick++)
        {
            var living = world.GetPlayers().Where(p => p.IsAlive).ToArray();
            foreach (PlayerState player in living)
            {
                MatchTeam team = current.TeamOf(player.PlayerId);
                var socket = sockets[player.PlayerId];
                float angle = tick * 0.013f + player.PlayerId;
                var direction = new Vector3(-player.Position.X, 0, -player.Position.Z);
                direction = Vector3.Normalize(Vector3.Normalize(direction) + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)));
                Send(socket, PacketCodec.EncodeMoveInput(new MoveInput(++sequence, direction.X, direction.Z)));
                if (team != MatchTeam.Blue)
                {
                    continue;
                }
                var targets = living.Where(p => p != player && (current.TeamOf(p.PlayerId) == team) != sawFriendly).ToArray();
                var target = targets[(tick / 6) % targets.Length];
                var aim = Vector3.Normalize(target.Position - player.Position);
                Send(socket, ActionCodec.EncodeRay(new CameraRay(Vector3.UnitY, aim)));
            }
            match.Tick();
            foreach (var socket in joined)
            {
                var frames = Drain(socket);
                if (!sawFriendly && frames.Any(f => f[2] == (byte)MessageType.RaycastResult &&
                    PacketCodec.DecodeEcho(f[PacketCodec.HEADER_SIZE..]).Contains("[Friendly]")))
                {
                    Require(world.GetPlayers().Where(p => current.TeamOf(p.PlayerId) == MatchTeam.Blue).All(p => p.Health == 300),
                        "Allies keep full health on friendly contact");
                    sawFriendly = true;
                }
            }
            sawEnemyDeath = world.GetPlayers().Any(p => !p.IsAlive);
        }
        Require(sawFriendly && sawEnemyDeath, "Observe friendly contact and an enemy kill via normal TCP frames");
        int dead = world.GetPlayers().Count(p => !p.IsAlive);
        foreach (var socket in joined)
        {
            Send(socket, PacketCodec.EncodeMoveInput(new MoveInput(++sequence, 0, 0)));
        }
        for (int i = 0; i < 160; i++)
        {
            match.Tick();
        }
        var respawned = world.GetPlayers().Where(p => p.Life > 0).ToArray();
        Require(respawned.Length == dead && respawned.All(p => p.IsAlive && spawns.Any(m =>
            m.Team == MatchTeam.Red && Vector3.Distance(m.Position, p.Position) < 0.1f)), "Respawn in own territory");
        var finals = new Dictionary<EmbeddedChannel, TeamMatchState>();
        void AdvanceToResult()
        {
            finals.Clear();
            for (int i = 0; i < 9200 && finals.Count < joined.Length; i++)
            {
                match.Tick();
                if (i % 40 != 0)
                {
                    continue;
                }
                foreach (var socket in joined)
                {
                    foreach (var frame in Drain(socket).Where(f => f[2] == (byte)MessageType.TeamMatchState))
                    {
                        var state = TeamMatchState.Decode(frame[PacketCodec.HEADER_SIZE..]);
                        if (state.Phase == MatchPhase.Finished)
                        {
                            finals[socket] = state;
                        }
                    }
                }
            }
            Require(finals.Count == joined.Length, "Every client received the final state");
        }
        AdvanceToResult();
        foreach (var socket in joined)
        {
            var final = finals[socket];
            Require(final.Winner == MatchTeam.Blue && final.BlueScore == dead && final.RedScore == 0,
                "All clients observe the same timed victory");
            Send(socket, ActionCodec.EncodeRay(new CameraRay(Vector3.UnitY, Vector3.UnitX)));
        }
        match.Tick();
        foreach (var socket in joined)
        {
            Require(Drain(socket).Any(f => f[2] == (byte)MessageType.RaycastResult &&
                PacketCodec.DecodeEcho(f[PacketCodec.HEADER_SIZE..]).Contains("match inactive")), "No shots after result");
            socket.CloseAsync().GetAwaiter().GetResult();
        }
        match.Tick();
        var next = match.Connect();
        Require(Enter(next) == RoomJoinResult.Success, "Room accepts a new match");
        match.Tick();
        var reset = Latest(next);
        Require(reset.MatchId != current.MatchId && reset.BlueScore == 0 && reset.RedScore == 0 &&
            reset.Phase == MatchPhase.Waiting, "Second match has a fresh score and identity");
        joined[0] = next;
        for (int i = 1; i < joined.Length; i++)
        {
            joined[i] = match.Connect();
            Require(Enter(joined[i]) == RoomJoinResult.Success, "Second match admission");
        }
        AdvanceToResult();
        Require(finals.Values.All(s => s.Winner == MatchTeam.None && s.BlueScore == 0 && s.RedScore == 0),
            "A five-minute scoreless match is drawn");
        foreach (var socket in joined)
        {
            socket.CloseAsync().GetAwaiter().GetResult();
        }
        match.Tick();
        for (int i = 0; i < joined.Length; i++)
        {
            joined[i] = match.Connect();
            Require(Enter(joined[i]) == RoomJoinResult.Success, "Third match admission");
        }
        for (int i = 0; i < 95; i++)
        {
            match.Tick();
        }
        var third = Latest(joined[0]);
        foreach (var socket in joined)
        {
            var session = socket.Pipeline.Get<GameChannelHandler>().Session!;
            var id = world.GetPlayers().Single(p => p.SessionId == session.SessionId).PlayerId;
            if (third.TeamOf(id) == MatchTeam.Red)
            {
                socket.CloseAsync().GetAwaiter().GetResult();
                Require(Enter(match.Connect()) == RoomJoinResult.RoomFull, "No backfill during play");
            }
        }
        match.Tick();
        Require(Latest(joined[0]).Winner == MatchTeam.Blue, "A team leaving forfeits");
        Console.WriteLine($"PASS six-seat admission, countdown recovery, team spawn, allied blocking, {dead} kills, respawn, timed victory and reuse");
        VerifyDeadlineShot();
    }

    private static void VerifyDeadlineShot()
    {
        using var match = new Match(1, enableTeamMatch: true);
        var sockets = new Dictionary<long, EmbeddedChannel>();
        var world = match.Rooms.GetWorlds().Last();
        for (int slot = 0; slot < TeamMatchState.CAPACITY; slot++)
        {
            var client = match.Connect();
            Send(client, PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(JoinRoomRequest.TEAM_ROOM_ID, CharacterId.Bob)));
            match.Tick();
            Guid session = client.Pipeline.Get<GameChannelHandler>().Session!.SessionId;
            sockets.Add(world.GetPlayers().Single(p => p.SessionId == session).PlayerId, client);
        }
        for (int tick = 0; tick < 100; tick++)
        {
            match.Tick();
        }
        TeamMatchState state = TeamMatchState.Decode(Drain(sockets.Values.First())
            .Last(f => f[2] == (byte)MessageType.TeamMatchState)[PacketCodec.HEADER_SIZE..]);
        uint sequence = 0;
        long shooterId = 0;
        long victimId = 0;
        Vector3 aim = default;
        // Find an unobstructed stationary pair using real movement and ray queries on Atrium.
        for (int attempt = 0; attempt < 14 && victimId == 0; attempt++)
        {
            foreach (var player in world.GetPlayers())
            {
                var toCenter = new Vector3(-player.Position.X, 0, -player.Position.Z);
                var direction = Vector3.Normalize(toCenter + new Vector3(MathF.Cos(attempt + player.PlayerId), 0, MathF.Sin(attempt + player.PlayerId)) * 5);
                Send(sockets[player.PlayerId], PacketCodec.EncodeMoveInput(new MoveInput(++sequence, direction.X, direction.Z)));
            }
            for (int tick = 0; tick < 36; tick++)
            {
                match.Tick();
            }
            foreach (var socket in sockets.Values)
            {
                Send(socket, PacketCodec.EncodeMoveInput(new MoveInput(++sequence, 0, 0)));
            }
            for (int tick = 0; tick < 12; tick++)
            {
                match.Tick();
            }
            var roster = world.GetPlayers();
            foreach (var shooter in roster.Where(p => state.TeamOf(p.PlayerId) == MatchTeam.Blue))
            {
                foreach (var target in roster.Where(p => state.TeamOf(p.PlayerId) == MatchTeam.Red))
                {
                    aim = Vector3.Normalize(target.Position - shooter.Position);
                    Send(sockets[shooter.PlayerId], ActionCodec.EncodeRay(new CameraRay(Vector3.UnitY, aim)));
                    match.Tick();
                    victimId = world.GetPlayers().FirstOrDefault(p => p.Health < 300).PlayerId;
                    if (victimId != 0)
                    {
                        shooterId = shooter.PlayerId;
                        break;
                    }
                }
                if (victimId != 0)
                {
                    break;
                }
            }
        }
        Require(victimId != 0, "Find an enemy in line of sight for the deadline shot");
        for (int shot = 0; shot < 10; shot++)
        {
            Send(sockets[shooterId], ActionCodec.EncodeRay(new CameraRay(Vector3.UnitY, aim)));
            match.Tick();
        }
        Require(world.GetPlayers().Single(p => p.PlayerId == victimId).Health == 25, "Target ready for one lethal shot");
        while (Math.Round((world.CurrentTick + 1) * (double)TICK_SECONDS * 1_000_000) < state.DeadlineMicroseconds)
        {
            match.Tick();
            if (world.CurrentTick % 60 == 0)
            {
                foreach (var socket in sockets.Values)
                {
                    Drain(socket);
                }
            }
        }
        Send(sockets[shooterId], ActionCodec.EncodeRay(new CameraRay(Vector3.UnitY, aim)));
        match.Tick();
        foreach (var socket in sockets.Values)
        {
            var final = TeamMatchState.Decode(Drain(socket).Last(f => f[2] == (byte)MessageType.TeamMatchState)[PacketCodec.HEADER_SIZE..]);
            Require(final.Phase == MatchPhase.Finished && final.NowMicroseconds >= state.DeadlineMicroseconds &&
                final.BlueScore == 1 && final.RedScore == 0 && final.Winner == MatchTeam.Blue, "Last-tick kill decides a tied match");
        }
        Console.WriteLine("PASS a lethal shot on the final server tick changes a draw to a win for all six clients");
    }
}

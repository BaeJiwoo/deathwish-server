using System.Numerics;
using DeathWish.Protocol;
using DeathWish.Server;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static partial class MatchmakingTests
{
    internal static void VerifyCharacterSelection()
    {
        VerifyUnequippedCharacters();
        using var match = new Match(1, EquippedCharacterFixture.Catalog);
        GameWorld world = match.Rooms.GetWorlds()[0];
        EmbeddedChannel Enter(CharacterId id, out long playerId)
        {
            var client = match.Connect();
            Send(client, PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(AUTO, id)));
            Require(PacketCodec.DecodeJoinRoomResponse(ReadFrame(client)[3..]).Result == RoomJoinResult.Success, "Character entry");
            match.Tick();
            playerId = PacketCodec.DecodeJoinAck(ReadFrame(client)[3..]).PlayerId;
            Send(client, BarrierCodec.EncodeSubscribe());
            return client;
        }

        var shooter = match.Connect();
        Send(shooter, PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(1)));
        ReadFrame(shooter);
        match.Tick();
        long shooterId = PacketCodec.DecodeJoinAck(ReadFrame(shooter)[3..]).PlayerId;
        var jade = Enter(CharacterId.Jade, out long jadeId);
        void AdvanceSnapshot()
        {
            for (int i = 0; i < 4; i++)
            {
                match.Tick();
            }
        }
        SkillHudState ReadHud(EmbeddedChannel owner)
        {
            byte[] frame = Drain(owner).Last(f => f[2] == (byte)MessageType.SkillHudState);
            return SkillHudState.Decode(frame[PacketCodec.HEADER_SIZE..]);
        }

        AdvanceSnapshot();
        Require(!Drain(jade).Any(f => f[2] == (byte)MessageType.SkillHudState), "Skill HUD is opt-in");
        Send(jade, SkillHudState.Subscribe());
        AdvanceSnapshot();
        SkillHudState initialHud = ReadHud(jade);
        Require(initialHud.Character == CharacterId.Jade && initialHud.Skill == SkillId.Recover &&
            initialHud.Availability == SkillAvailability.FullHealth, "Owner HUD starts with the actual equipped skill");
        Send(jade, BarrierCodec.EncodeEquippedSkill(0));
        AdvanceSnapshot();
        Require(!Drain(jade).Any(f => f[2] == (byte)MessageType.SkillHudState), "Rejected full-health heal starts no timer");

        PlayerState State(long id) => world.GetPlayers().Single(p => p.PlayerId == id);
        void Shoot()
        {
            Vector3 direction = Vector3.Normalize(State(jadeId).Position - State(shooterId).Position);
            Send(shooter, ActionCodec.EncodeRay(new CameraRay(Vector3.UnitY, direction)));
            match.Tick();
        }

        Require(State(jadeId).Health == 90 && State(jadeId).Character == CharacterId.Jade, "Profile spawns at configured health");
        Shoot();
        Require(State(jadeId).Health == 65, "Shot damages selected character");
        AdvanceSnapshot();
        Require(ReadHud(jade).Availability == SkillAvailability.Ready, "Damage unlocks healing");
        Send(jade, BarrierCodec.EncodeEquippedSkill(0));
        match.Tick();
        Require(State(jadeId).Health == 90, "Recover heals to profile maximum");
        AdvanceSnapshot();
        SkillHudState cooling = ReadHud(jade);
        Require(cooling.Availability == SkillAvailability.CoolingDown && cooling.TotalTenths == 50 &&
            cooling.RemainingTenths is > 0 and <= 50, "Accepted heal publishes its actual configured cooldown");
        Shoot();
        Send(jade, BarrierCodec.EncodeEquippedSkill(0));
        match.Tick();
        Require(State(jadeId).Health == 65, "Recovery cooldown enforced");
        for (int i = 0; i < 3; i++) Shoot();
        Require(State(jadeId).Health == 0, "Selected character dies");
        Send(jade, BarrierCodec.EncodeEquippedSkill(0));
        match.Tick();
        Require(State(jadeId).Health == 0, "Dead character cannot heal");
        AdvanceSnapshot();
        Require(ReadHud(jade).Availability == SkillAvailability.Eliminated, "Death suppresses the skill");
        for (int i = 0; i < 151; i++) match.Tick();
        Require(State(jadeId).Health == 90 && State(jadeId).Life == 1 && State(jadeId).Character == CharacterId.Jade,
            "Respawn retains identity and maximum HP");

        Require(ReadHud(jade).Availability == SkillAvailability.FullHealth, "Respawn restores full-health skill state");
        var ember = Enter(CharacterId.Ember, out long emberId);
        var bob = Enter(CharacterId.Bob, out long bobId);
        var duplicate = Enter(CharacterId.Ember, out long duplicateId);
        for (int i = 0; i < 4; i++) match.Tick();
        foreach (var client in new[] { jade, ember, bob, duplicate })
        {
            var snapshot = LatestCharacters(client);
            Require(snapshot.Players.Count == 5 &&
                snapshot.Players.Single(p => p.PlayerId == jadeId).MaxHealth == 90 &&
                snapshot.Players.Single(p => p.PlayerId == bobId).Character == CharacterId.Bob &&
                snapshot.Players.Where(p => p.Character == CharacterId.Ember).Select(p => p.PlayerId)
                    .SequenceEqual(new[] { emberId, duplicateId }), "All observers see the same roster including duplicates and late joins");
        }
        Send(ember, PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(AUTO, CharacterId.Jade)));
        Require(PacketCodec.DecodeJoinRoomResponse(ReadFrame(ember)[3..]).Result == RoomJoinResult.CharacterLocked,
            "In-match character change rejected");
        Send(ember, PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(AUTO, CharacterId.Ember)));
        Require(PacketCodec.DecodeJoinRoomResponse(ReadFrame(ember)[3..]).Result == RoomJoinResult.Success, "Retry is idempotent");

        Send(ember, BarrierCodec.EncodeSummon(0));
        match.Tick();
        Require(!Drain(ember).Any(f => f[2] == (byte)MessageType.BarrierRoster), "Dash character cannot summon a barrier");
        Send(ember, SkillHudState.Subscribe());
        AdvanceSnapshot();
        Require(ReadHud(ember).Availability == SkillAvailability.Ready, "Ember initially ready");
        float beforeDash = State(emberId).Position.Z;
        Send(ember, BarrierCodec.EncodeEquippedSkill(0));
        for (int i = 0; i < 3; i++) match.Tick();
        Require(LatestCharacters(ember).Players.Single(p => p.PlayerId == emberId).Mode == LocomotionMode.Dash,
            "Equipped dash reaches observers");
        Require(State(emberId).Position.Z - beforeDash > GameWorld.DASH_SPEED_METERS_PER_SECOND * 3 * TICK_SECONDS,
            "Equipped dash is faster than the common movement dash");
        AdvanceSnapshot();
        SkillHudState dashHud = ReadHud(ember);
        Require(dashHud.Skill == SkillId.Dash && dashHud.Availability == SkillAvailability.CoolingDown &&
            dashHud.TotalTenths == 10, "Enhanced dash publishes its cooldown");
        Send(bob, SkillHudState.Subscribe());
        // Give the caster clear space: placement correctly rejects a wall overlapping other players.
        Send(bob, PacketCodec.EncodeMoveInput(new MoveInput(1, -1, 0)));
        for (int i = 0; i < 60; i++) match.Tick();
        Send(bob, PacketCodec.EncodeMoveInput(new MoveInput(2, 0, 0)));
        Require(ReadHud(bob).Availability == SkillAvailability.Ready, "Barrier initially ready");
        Send(bob, BarrierCodec.EncodeEquippedSkill(-9000));
        match.Tick();
        Require(Drain(bob).Any(f => f[2] == (byte)MessageType.BarrierRoster &&
            BarrierCodec.DecodeRoster(f[3..]).Any(b => b.OwnerId == bobId)), "Equipped barrier belongs to the selected player");

        AdvanceSnapshot();
        SkillHudState barrierHud = ReadHud(bob);
        Require(barrierHud.Skill == SkillId.Barrier && barrierHud.Availability == SkillAvailability.CoolingDown &&
            barrierHud.TotalTenths == 50, "Successful barrier placement starts its HUD timer");
        Require(ReadHud(ember).Availability == SkillAvailability.Ready, "Dash timer returns to ready");
        var aim = new AimAngles(0, 0);
        Send(ember, PacketCodec.EncodeLocomotionInput(new MoveInput(1, 0, 0, MovementButtons.Crouch), aim));
        AdvanceSnapshot();
        Require(ReadHud(ember).Availability == SkillAvailability.Crouched, "Crouched dash shows a stance restriction");
        Send(ember, BarrierCodec.EncodeEquippedSkill(0));
        AdvanceSnapshot();
        Require(!Drain(ember).Any(f => f[2] == (byte)MessageType.SkillHudState), "Rejected crouched dash starts no timer");
        Send(ember, PacketCodec.EncodeLocomotionInput(new MoveInput(2, 0, 1, MovementButtons.Dash), aim));
        AdvanceSnapshot();
        Require(ReadHud(ember).Availability == SkillAvailability.CoolingDown, "Normal dash starts the shared enhanced dash timer");

        duplicate.CloseAsync().GetAwaiter().GetResult();
        duplicate.RunPendingTasks();
        var reconnect = Enter(CharacterId.Jade, out long newId);
        for (int i = 0; i < 4; i++) match.Tick();
        var roster = LatestCharacters(reconnect).Players;
        Require(roster.All(p => p.PlayerId != duplicateId) && roster.Single(p => p.PlayerId == newId).Character == CharacterId.Jade,
            "Reconnect can choose again without retaining the old avatar");

        VerifyCharacterMovementAndPractice();
        var invalid = PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(1, CharacterId.Bob))[3..];
        invalid[^1] = 255;
        try
        {
            PacketCodec.DecodeJoinRoomRequest(invalid);
            throw new InvalidOperationException("Unknown ID accepted");
        }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS character selection: profiles, admission lock, observer roster, damage, skills, cooldown, respawn and reconnect");
    }

    private static void VerifyUnequippedCharacters()
    {
        foreach (CharacterId character in Enum.GetValues<CharacterId>())
        {
            Require(CharacterCatalog.Default[character].Skill == null, $"No live skill assigned to {character}");
            using var match = new Match(1);
            var world = match.Rooms.GetWorlds()[0];
            var shooter = match.Connect();
            Send(shooter, PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(AUTO)));
            match.Tick();
            var client = match.Connect();
            Send(client, PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(AUTO, character)));
            match.Tick();
            var players = world.GetPlayers().OrderBy(p => p.PlayerId).ToArray();
            long id = players[1].PlayerId;
            Vector3 aim = Vector3.Normalize(players[1].Position - players[0].Position);
            Send(shooter, ActionCodec.EncodeRay(new CameraRay(Vector3.UnitY, aim)));
            match.Tick();
            PlayerState CurrentState() => world.GetPlayers().Single(p => p.PlayerId == id);
            var before = CurrentState();
            Require(before.Health < CharacterCatalog.Default[character].MaxHealth, "Target was damaged before testing recovery");
            Send(client, BarrierCodec.EncodeSubscribe());
            Send(client, SkillHudState.Subscribe());
            foreach (byte[] request in new[] { BarrierCodec.EncodeEquippedSkill(0), BarrierCodec.EncodeSummon(0) })
            {
                Send(client, request);
                for (int tick = 0; tick < 4; tick++)
                {
                    match.Tick();
                }
                var frames = Drain(client);
                Require(!frames.Any(f => f[2] == (byte)MessageType.SkillHudState), "No equipped skill HUD");
                Require(frames.Where(f => f[2] == (byte)MessageType.BarrierRoster)
                    .All(f => BarrierCodec.DecodeRoster(f[PacketCodec.HEADER_SIZE..]).Count == 0), "No barrier spawned");
                var after = CurrentState();
                Require(after.Health == before.Health && Math.Abs(after.Position.Z - before.Position.Z) < 0.05f,
                    "Skill input cannot heal or dash");
                Require(frames.Any(f => f[2] == (byte)MessageType.CharacterWorldSnapshot), "Client still receives snapshots");
            }
            var movement = new MoveInput(1, 0, 1, MovementButtons.Dash);
            Send(client, PacketCodec.EncodeLocomotionInput(movement, new AimAngles(0, 0)));
            for (int tick = 0; tick < 3; tick++)
            {
                match.Tick();
            }
            Require(LatestCharacters(client).Players.Single(p => p.PlayerId == id).Mode == LocomotionMode.Dash,
                "Ordinary movement dash remains available");
        }
        Console.WriteLine("PASS shipped loadouts: no skill HUD, heal, barrier or enhanced dash; ordinary dash works");
    }

    private static void VerifyCharacterMovementAndPractice()
    {
        foreach (var (id, expectedSpeed) in new[] { (CharacterId.Bob, 5f), (CharacterId.Ember, 6f), (CharacterId.Jade, 5.25f) })
        {
            using var match = new Match(1);
            var world = match.Rooms.GetWorlds()[0];
            var client = match.Connect();
            Send(client, PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(AUTO, id)));
            match.Tick();
            ushort expectedHealth = id == CharacterId.Bob ? (ushort)300 : id == CharacterId.Ember ? (ushort)240 : (ushort)270;
            Require(world.GetPlayers().Single().Health == expectedHealth, $"Shipped health for {id}");
            for (int tick = 0; tick < 4; tick++)
            {
                match.Tick();
            }
            GaitPlayer confirmed = LatestCharacters(client).Players.Single();
            Require(confirmed.Health == expectedHealth && confirmed.MaxHealth == expectedHealth, $"Confirmed health for {id}");
            float start = world.GetPlayers().Single().Position.X;
            Send(client, PacketCodec.EncodeMoveInput(new MoveInput(1, 1, 0)));
            for (int tick = 0; tick < 30; tick++) match.Tick();
            float distance = world.GetPlayers().Single().Position.X - start;
            Require(Math.Abs(distance - expectedSpeed) < 0.05f, $"Configured walk speed for {id}: {distance}");
        }
        using var practice = new Match(1);
        practice.Rooms.StartPractice(1, 1234);
        var human = practice.Connect();
        Send(human, PacketCodec.EncodeJoinRoomRequest(new JoinRoomRequest(1, CharacterId.Jade)));
        for (int tick = 0; tick < 4; tick++) practice.Tick();
        var frame = LatestCharacters(human);
        Require(frame.Players.Count == 10 && frame.Players.Count(p => p.Character == CharacterId.Bob) == 9 &&
            frame.Players.Single(p => p.Character == CharacterId.Jade).MaxHealth == 270, "Selected human alongside nine default practice bots");
    }

    private static void Send(EmbeddedChannel channel, byte[] frame) => channel.WriteInbound(Unpooled.WrappedBuffer(frame));

    private static List<byte[]> Drain(EmbeddedChannel channel)
    {
        var frames = new List<byte[]>();
        while (channel.ReadOutbound<IByteBuffer>() is { } buffer)
        {
            try
            {
                var frame = new byte[buffer.ReadableBytes];
                buffer.ReadBytes(frame);
                frames.Add(frame);
            }
            finally { buffer.Release(); }
        }
        return frames;
    }

    private static GaitWorldSnapshot LatestCharacters(EmbeddedChannel channel)
    {
        byte[] frame = Drain(channel).Last(f => f[2] == (byte)MessageType.CharacterWorldSnapshot);
        return GaitSnapshotCodec.DecodeCharacters(frame[PacketCodec.HEADER_SIZE..]);
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using DeathWish.Protocol;

namespace DeathWish.LoadTest;

public sealed class Scenario
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public string Name { get; set; } = "test";
    public int Seed { get; set; } = 42;
    public int BotCount { get; set; } = 10;
    public int[] RoomIds { get; set; } = [2];
    public int ConnectIntervalMs { get; set; } = 200;
    public int InputRateHz { get; set; } = 30;
    public int RequestTimeoutMs { get; set; } = 5000;
    public int EchoIntervalMs { get; set; } = 1000;
    public Phase[] Phases { get; set; } = [];

    public static Scenario Load(string path)
    {
        var scenario = JsonSerializer.Deserialize<Scenario>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("Scenario cannot be null.");
        scenario.Validate();
        return scenario;
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || BotCount is < 1 or > 10000 ||
            RoomIds is null || RoomIds.Length == 0 || RoomIds.Any(id => id < 1) ||
            RoomIds.Distinct().Count() != RoomIds.Length ||
            (BotCount + RoomIds.Length - 1) / RoomIds.Length > SnapshotCodec.MAX_PLAYERS ||
            ConnectIntervalMs is < 0 or > 60000 || InputRateHz is < 1 or > 240 ||
            RequestTimeoutMs is < 100 or > 60000 || EchoIntervalMs is < 100 or > 60000 ||
            Phases is null || Phases.Length == 0)
        {
            throw new InvalidDataException("Invalid scenario settings; check bot/room limits, rates, timeouts and phases.");
        }
        foreach (Phase? phase in Phases)
        {
            if (phase is null || string.IsNullOrWhiteSpace(phase.Name) ||
                phase.Behavior is not ("idle" or "wander" or "combat" or "reconnect") ||
                !double.IsFinite(phase.DurationSeconds) || phase.DurationSeconds is <= 0 or > 86400 ||
                phase.ChangeDirectionEveryMs is < 1 or > 60000 ||
                phase.JumpIntervalMs is < 0 or > 60000 || phase.ShootIntervalMs is < 1 or > 60000 ||
                phase.ReconnectIntervalMs is < 100 or > 60000 ||
                phase.Target is not ("nearestPlayer" or "random"))
            {
                throw new InvalidDataException("Invalid phase. Behaviors: idle, wander, combat, reconnect; target: nearestPlayer or random.");
            }
        }
    }
}

public sealed class Phase
{
    public string Name { get; set; } = "phase";
    public string Behavior { get; set; } = "idle";
    public double DurationSeconds { get; set; } = 10;
    public int ChangeDirectionEveryMs { get; set; } = 1500;
    public int JumpIntervalMs { get; set; }
    public int ShootIntervalMs { get; set; } = 500;
    public int ReconnectIntervalMs { get; set; } = 1000;
    public string Target { get; set; } = "nearestPlayer";
}

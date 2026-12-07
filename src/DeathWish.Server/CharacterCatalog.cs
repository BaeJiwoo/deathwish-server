using DeathWish.Protocol;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DeathWish.Server;

internal sealed record CharacterProfile(ushort MaxHealth, float MoveSpeedMetersPerSecond, SkillDefinition? Skill);
internal sealed record SkillDefinition(SkillId Id, long CooldownMicroseconds, byte HealAmount, float DashSpeedMetersPerSecond);

internal sealed class CharacterCatalog
{
    internal static CharacterCatalog Default { get; } = Load(Path.Combine(AppContext.BaseDirectory, "data", "characters"),
        Path.Combine(AppContext.BaseDirectory, "data", "skills"));
    private readonly Dictionary<CharacterId, CharacterProfile> _profiles = new();
    internal CharacterProfile this[CharacterId id] => _profiles[id];

    internal static CharacterCatalog Load(string charactersDirectory, string skillsDirectory)
    {
        var yaml = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
            .WithDuplicateKeyChecking().Build();
        var skills = new Dictionary<SkillId, SkillDefinition>();
        foreach (string path in Directory.GetFiles(skillsDirectory, "*.yaml"))
        {
            var row = yaml.Deserialize<SkillData>(File.ReadAllText(path));
            if (row == null || !TryReadId(row.Id, out SkillId id) || row.CooldownMs is <= 0 or > 600000 ||
                (id == SkillId.Recover) != (row.HealAmount > 0) ||
                !float.IsFinite(row.DashSpeedMetersPerSecond) || row.DashSpeedMetersPerSecond is < 0 or > 40 ||
                (id == SkillId.Dash) != (row.DashSpeedMetersPerSecond > 0) ||
                !skills.TryAdd(id, new SkillDefinition(id, row.CooldownMs * 1000L, row.HealAmount, row.DashSpeedMetersPerSecond)))
            {
                throw new InvalidDataException($"Invalid or duplicate skill in {path}.");
            }
        }

        var catalog = new CharacterCatalog();
        foreach (string path in Directory.GetFiles(charactersDirectory, "*.yaml"))
        {
            var row = yaml.Deserialize<CharacterData>(File.ReadAllText(path));
            SkillDefinition? definition = null;
            if (row == null || !TryReadId(row.Id, out CharacterId id) || row.MaxHealth == 0 ||
                !float.IsFinite(row.MoveSpeedMetersPerSecond) || row.MoveSpeedMetersPerSecond is <= 0 or > 20 ||
                (!string.IsNullOrWhiteSpace(row.Skill) && (!TryReadId(row.Skill, out SkillId skill) || !skills.TryGetValue(skill, out definition))) ||
                !catalog._profiles.TryAdd(id, new CharacterProfile(row.MaxHealth, row.MoveSpeedMetersPerSecond, definition)))
            {
                throw new InvalidDataException($"Invalid character, duplicate ID or missing skill in {path}.");
            }
        }
        if (catalog._profiles.Count != Enum.GetValues<CharacterId>().Length)
        {
            throw new InvalidDataException("Every playable character requires a YAML definition.");
        }
        return catalog;
    }

    private static bool TryReadId<T>(string? value, out T id) where T : struct, Enum =>
        Enum.TryParse(value, true, out id) && string.Equals(Enum.GetName(id), value, StringComparison.OrdinalIgnoreCase);

    private sealed class CharacterData
    {
        public string? Id { get; set; }
        public ushort MaxHealth { get; set; }
        public float MoveSpeedMetersPerSecond { get; set; }
        public string? Skill { get; set; }
    }

    private sealed class SkillData
    {
        public string? Id { get; set; }
        public int CooldownMs { get; set; }
        public float DashSpeedMetersPerSecond { get; set; }
        public byte HealAmount { get; set; }
    }
}

using DeathWish.Server;

internal static class EquippedCharacterFixture
{
    internal static CharacterCatalog Catalog { get; } = CharacterCatalog.Load(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "EquippedCharacters"),
        Path.Combine(AppContext.BaseDirectory, "data", "skills"));
}

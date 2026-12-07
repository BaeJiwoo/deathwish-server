using System.IO;

namespace DeathWish.Protocol;

public enum CharacterId : byte
{
    Bob = 0,
    Ember = 1,
    Jade = 2
}

public static class Characters
{
    public static void Validate(CharacterId character)
    {
        if (character > CharacterId.Jade)
        {
            throw new InvalidDataException("Unknown character ID.");
        }
    }
}

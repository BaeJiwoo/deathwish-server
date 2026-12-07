using System.Numerics;

namespace DeathWish.Server;

/// <summary>
/// Chooses where a player enters or respawns on a map with spawn markers. Points no living player can see
/// come first; among those, the point farthest from its nearest living player wins. Points a standing player
/// occupies are skipped. Only the owning world loop may call it.
/// </summary>
internal static class SpawnSelector
{
    internal const float EYE_HEIGHT_METERS = 1.6f;
    private const float OCCUPIED_RADIUS_METERS = 1.0f;
    private const float OCCUPIED_HEIGHT_METERS = 2.0f;

    /// <param name="spawns">Foot positions from the map, in file order.</param>
    /// <param name="livingPlayers">Foot positions of the players currently alive in the room.</param>
    /// <param name="hasLineOfSight">True when nothing blocks the segment between two eye points.</param>
    /// <param name="rotation">Nonnegative start index. The caller advances it per selection so arrivals in an
    /// empty room, where every point scores the same, still spread over the map.</param>
    /// <returns>An index into <paramref name="spawns"/>, or -1 when players occupy every spawn.</returns>
    internal static int Select(IReadOnlyList<Vector3> spawns, IReadOnlyList<Vector3> livingPlayers,
        Func<Vector3, Vector3, bool> hasLineOfSight, int rotation, IReadOnlyList<Vector3>? opponents = null)
    {
        int best = -1;
        bool isBestHidden = false;
        float bestDistanceMeters = -1;
        for (int step = 0; step < spawns.Count; step++)
        {
            int index = (rotation + step) % spawns.Count;
            Vector3 spawn = spawns[index];
            if (IsOccupied(spawn, livingPlayers))
            {
                continue;
            }

            bool isHidden = true;
            float nearestMeters = float.MaxValue;
            foreach (Vector3 player in opponents ?? livingPlayers)
            {
                nearestMeters = MathF.Min(nearestMeters, Vector3.Distance(spawn, player));
                if (isHidden && hasLineOfSight(Eye(player), Eye(spawn)))
                {
                    isHidden = false;
                }
            }

            // Hidden beats visible; within the same visibility, distance decides. Ties keep rotation order.
            bool isBetter = best < 0 || (isHidden && !isBestHidden) ||
                (isHidden == isBestHidden && nearestMeters > bestDistanceMeters);
            if (isBetter)
            {
                best = index;
                isBestHidden = isHidden;
                bestDistanceMeters = nearestMeters;
            }
        }
        return best;
    }

    internal static Vector3 Eye(Vector3 foot) => foot + new Vector3(0, EYE_HEIGHT_METERS, 0);

    private static bool IsOccupied(Vector3 spawn, IReadOnlyList<Vector3> livingPlayers)
    {
        foreach (Vector3 player in livingPlayers)
        {
            Vector2 horizontal = new(player.X - spawn.X, player.Z - spawn.Z);
            bool isOverlapping = horizontal.Length() < OCCUPIED_RADIUS_METERS && MathF.Abs(player.Y - spawn.Y) < OCCUPIED_HEIGHT_METERS;
            if (isOverlapping)
            {
                return true;
            }
        }
        return false;
    }
}

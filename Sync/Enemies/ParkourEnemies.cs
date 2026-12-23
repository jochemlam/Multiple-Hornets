using System;
using System.Collections.Generic;

namespace MultipleHornetsMod.Sync.Enemies;

/// <summary>
/// Enemies that are there to bounce on: nearly all come back at their own spot (after a moment, or when the hero
/// is put back after a fall) and none is in an arena. Shared, the first player used up the route for whoever came behind.
/// Every player has their own, with single-player HP.
/// </summary>
internal static class ParkourEnemies
{
    // Object names of the game, checked against all rooms (December 2026).
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "White Palace Fly Red Memory", // Wingmould
        "Crystal Drifter", // Mnemonid
        "Crystal Drifter Giant", // Mnemonord
        "Peaks Drifter", // Driftlin
        "Understore Automaton", // Cogwork Underfly ("Understore Automaton EX" fights in arenas and stays shared)
        "Bone Goomba Bounce Fly", // the climb out of the Abyss, Weavenest
        "Spike Lazy Flyer", // the climb through the destroyed Cradle
        "Clam Air", "Clam Ground", // Sea of Sorrow, their updraft carries the hero
    };

    public static bool Contains(HealthManager health) => Names.Contains(BaseName(health.name));

    /// <summary>Copies in a room are called "Name (3)".</summary>
    private static string BaseName(string name)
    {
        var bracket = name.IndexOf('(');
        return bracket < 0 ? name : name.Substring(0, bracket).TrimEnd();
    }
}

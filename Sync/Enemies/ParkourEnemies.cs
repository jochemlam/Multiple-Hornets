using System;
using System.Collections.Generic;
using HarmonyLib;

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
        "Swamp Drifter", // Bilewater's floaters: one hit and they never come back
        "Clam Air", "Clam Ground", // Sea of Sorrow, their updraft carries the hero

        // Not for bouncing: the Wormways nests drop these on whoever is near, endlessly, and every game runs its own nests.
        // Shared, each player also got the worms of the other: twice as many at one nest.
        "Bone Worm",
    };

    /// <summary>
    /// Platforms that are put back, with whoever stands on them, for a hero who fell (game update of December 2026). Every
    /// game does that for its own hero, so what stands on them is personal too. By name: older game versions lack it.
    /// </summary>
    private static readonly Type? RestoredPlatform = AccessTools.TypeByName("HazardRespawnRestore");

    public static bool Contains(HealthManager health) =>
        Names.Contains(BaseName(health.name)) || IsAboveLava(health) ||
        (RestoredPlatform != null && !health.battleScene && health.GetComponentInParent(RestoredPlatform, true));

    /// <summary>On the way up from the rising lava (Far Fields). They only wake up once the battle below them is won.</summary>
    private static bool IsAboveLava(HealthManager health)
    {
        var parent = health.transform.parent;
        return parent && parent.name == "Ascent Enemies" && health.gameObject.scene.name == World.LavaChallenge.Scene;
    }

    /// <summary>Copies in a room are called "Name (3)".</summary>
    private static string BaseName(string name)
    {
        var bracket = name.IndexOf('(');
        return bracket < 0 ? name : name.Substring(0, bracket).TrimEnd();
    }
}

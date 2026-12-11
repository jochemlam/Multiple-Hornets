using System;
using System.Linq;
using MultipleHornetsMod.Sync.Enemies;
using UnityEngine;

namespace MultipleHornetsMod.Sync.World;

/// <summary>
/// The long climbs (Mount Fay, the Slab, the way back out of the Abyss) are played by everybody on their own: each
/// player has their own enemies (with single-player HP) and traps, so whoever arrives last is not stuck behind or killed
/// by what the first one set off. Boss rooms and arenas in these areas stay shared.
/// </summary>
internal static class SoloAreas
{
    private static readonly string[] Prefixes = { "Peak_", "Slab_", "Abyss_" };

    private static string _scene = "";
    private static bool _solo;

    public static bool Contains(string scene)
    {
        if (scene == _scene) return _solo;

        _scene = scene;
        _solo = Prefixes.Any(prefix => scene.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                && !BossCatalog.Fights.Any(fight => fight.Scene == scene)
                && !BossCatalog.ArenaBosses.Any(boss => boss.Scene == scene)
                && !UnityEngine.Object.FindAnyObjectByType<BattleScene>(FindObjectsInactive.Include);
        return _solo;
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;
using UnityEngine;

namespace MultipleHornetsMod.Sync.Enemies;

/// <summary>
/// Enemies created at runtime (summons, waves taken from a pool) have no place in the room's hierarchy, so they got no id
/// and every player fought their own copy. Puppets play the owner's states, spawn actions included, so the same spawn
/// happens in every game: an object spawned by an enemy's or a room script's spawn action is named after that action
/// (spawner, FSM, state, action) and how often it spawned so far in this room. The same name in every game gives the
/// same id, and the summon is shared like any other enemy.
/// shortcut: a spawn action that spawns a different number of times per game (random counts, time-based "over time"
/// spawns) gives different names, and such summons stay local as before; upgrade to an owner-sent spawn list if a
/// real test shows one.
/// </summary>
internal static class RuntimeSpawns
{
    private static readonly Dictionary<GameObject, string> Origins = new();
    private static readonly Dictionary<string, int> Counts = new();

    /// <summary>The spawn action running right now (spawn actions can nest through pools).</summary>
    internal static FsmStateAction? Current;

    /// <summary>Name for a runtime-created enemy, or false when it was not spawned by a known action.</summary>
    public static bool TryGetOrigin(GameObject go, out string origin)
    {
        origin = "";
        for (var t = go.transform; t; t = t.parent)
        {
            if (!Origins.TryGetValue(t.gameObject, out var root)) continue;
            origin = t == go.transform ? root : root + "/" + RelativePath(t, go.transform);
            return true;
        }

        return false;
    }

    /// <summary>A new room: counting starts again (in every game at its own room entry).</summary>
    public static void Reset()
    {
        Counts.Clear();
        Origins.Clear();
    }

    public static void OnSpawned(FsmStateAction action, GameObject spawned)
    {
        if (!spawned || action?.Fsm == null || !Session.IsConnected) return;
        if (spawned.GetComponentInChildren<HealthManager>(true) == null) return; // projectiles: the puppets spawn their own

        var state = action.State;
        if (state == null) return;
        var si = Array.IndexOf(action.Fsm.States, state);
        var ai = Array.IndexOf(state.Actions, action);
        if (si < 0 || ai < 0) return;

        string spawner;
        if (EnemySync.TryGetBinding(action.Fsm, out var entityId, out var fsmIndex)) spawner = $"{entityId:X8}/{fsmIndex}";
        else if (action.Fsm.GameObject && ScenePaths.TryGetPath(action.Fsm.GameObject, out var path)) spawner = $"{path}/{action.Fsm.Name}";
        else return;

        var key = $"spawn:{spawner}/{si}/{ai}";
        Counts.TryGetValue(key, out var n);
        Counts[key] = ++n;

        // A pooled object comes back for the next spawn: its old entity goes first.
        foreach (var health in spawned.GetComponentsInChildren<HealthManager>(true)) EnemySync.Forget(health);
        Origins[spawned] = $"{key}/{n}";
        Log.Debug($"Runtime enemy {spawned.name} named {key}/{n}");
    }

    private static string RelativePath(Transform root, Transform child)
    {
        var parts = new List<string>();
        for (var t = child; t && t != root; t = t.parent) parts.Add(t.name);
        parts.Reverse();
        return string.Join("/", parts);
    }
}

/// <summary>Marks the spawn action that is running, so pool spawns can be traced back to it.</summary>
[HarmonyPatch]
internal static class SpawnActionPatch
{
    private static readonly string[] Actions =
    {
        nameof(SpawnObjectFromGlobalPool), nameof(SpawnObjectFromGlobalPoolV2), "SpawnObjectFromGlobalPoolDelay",
        nameof(SpawnObjectFromGlobalPoolOverTime), "SpawnObjectFromGlobalPoolOverTimeV2", "SpawnRandomObjectsRadial",
        "SpawnRandomObjectsRadialV2", "SpawnRandomObjectsRadialRandom", "SpawnProjectile", "SpawnProjectileV2", nameof(CreateObject),
    };

    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var name in Actions)
        {
            var type = AccessTools.TypeByName("HutongGames.PlayMaker.Actions." + name);
            if (type == null) continue;
            foreach (var method in new[] { "OnEnter", "OnUpdate" })
            {
                var info = type.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                    null, Type.EmptyTypes, null);
                if (info != null) yield return info;
            }
        }
    }

    private static void Prefix(FsmStateAction __instance, out FsmStateAction? __state)
    {
        __state = RuntimeSpawns.Current;
        RuntimeSpawns.Current = __instance;
    }

    private static void Postfix(FsmStateAction __instance)
    {
        // CreateObject instantiates without the pool: its result is in its store variable.
        if (__instance is CreateObject create && create.storeObject?.Value is GameObject made)
        {
            try { RuntimeSpawns.OnSpawned(create, made); }
            catch (Exception e) { Log.Exception("RuntimeSpawns.CreateObject", e); }
        }
    }

    private static Exception? Finalizer(Exception? __exception, FsmStateAction? __state)
    {
        RuntimeSpawns.Current = __state;
        return __exception;
    }
}

/// <summary>Pool spawns made by a running spawn action (outermost call only).</summary>
[HarmonyPatch(typeof(ObjectPool), nameof(ObjectPool.Spawn),
    new[] { typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool) })]
internal static class PoolSpawnPatch
{
    private static int _depth;

    private static void Prefix() => _depth++;

    private static void Postfix(GameObject prefab, GameObject __result)
    {
        var action = RuntimeSpawns.Current;
        var isTool = false;
        if (_depth == 1 && __result)
        {
            try { isTool = Game.Players.ToolSync.OnSpawned(prefab, __result, action); }
            catch (Exception e) { Log.Exception("ToolSync.OnSpawned", e); }
        }

        if (_depth != 1 || action == null || !__result || action is CreateObject) return;
        try { RuntimeSpawns.OnSpawned(action, __result); }
        catch (Exception e) { Log.Exception("RuntimeSpawns.Pool", e); }
        if (isTool) return;
        try { Game.Players.HeroSpawnMirror.OnSpawned(action, __result); }
        catch (Exception e) { Log.Exception("HeroSpawnMirror.OnSpawned", e); }
    }

    private static Exception? Finalizer(Exception? __exception)
    {
        _depth--;
        return __exception;
    }
}

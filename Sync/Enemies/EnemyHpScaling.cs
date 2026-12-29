using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker.Actions;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MultipleHornetsMod.Sync.Enemies;

/// <summary>
/// More enemy HP in co-op: multiplier = (players - 1) x factor, unchanged when playing alone. Bosses (BossCatalog) and
/// minibosses (base HP of 100 or more) use 1.75 per extra player, other enemies 1.5. A boss's phase thresholds in its
/// FSM are scaled with it, or its phases would start late. Every game applies the same rule, so the owner's HP is valid
/// everywhere. The host switches it in the menu ("Scale enemy HP").
/// Ported from the Silksong Co-op fork (EnemyHpScaling, MIT, see THIRD-PARTY-NOTICES.md).
/// shortcut: an enemy keeps the multiplier of the moment it was scaled (a third player joining later does not raise it);
/// upgrade when 3+ player sessions are played.
/// </summary>
internal static class EnemyHpScaling
{
    private const float BossFactor = 1.75f, EnemyFactor = 1.5f;
    private const int MinibossHp = 100;

    private sealed class Scaled
    {
        public float Multiplier;
    }

    private static readonly ConditionalWeakTable<HealthManager, Scaled> Done = new();
    private static readonly AccessTools.FieldRef<HealthManager, int> InitHp = AccessTools.FieldRefAccess<HealthManager, int>("initHp");

    public static void Init() => Session.PlayerJoined += _ => ScaleAllActive();

    /// <summary>For a boss that keeps its health somewhere else.</summary>
    public static float BossMultiplier => Session.Settings.ScaleEnemyHp ? Math.Max(1f, (PlayerCount - 1) * BossFactor) : 1f;

    private static int PlayerCount => Session.IsConnected ? 1 + Session.Players.Count : 1;

    public static void Scale(HealthManager health)
    {
        try
        {
            if (!health || health.isDead || !Session.Settings.ScaleEnemyHp || ParkourEnemies.Contains(health)) return;
            var players = PlayerCount;
            if (players <= 1 || Done.TryGetValue(health, out _)) return;

            var baseHp = InitHp(health);
            if (baseHp <= 0) return;
            var fight = FindBossFight(health);
            var boss = fight != null || IsArenaBoss(health) || baseHp >= MinibossHp;
            var multiplier = Math.Max(1f, (players - 1) * (boss ? BossFactor : EnemyFactor));
            Done.Add(health, new Scaled { Multiplier = multiplier });
            if (Mathf.Approximately(multiplier, 1f)) return;

            InitHp(health) = Mathf.RoundToInt(baseHp * multiplier);
            health.hp = Mathf.Max(1, Mathf.RoundToInt(health.hp * multiplier));
            if (fight != null) ScalePhases(fight, multiplier);
            Log.Debug($"Scaled {health.name} x{multiplier:0.##} for {players} players");
        }
        catch (Exception e)
        {
            Log.Exception("EnemyHpScaling.Scale", e);
        }
    }

    /// <summary>A boss that sets its own HP when its fight is prepared would throw the scaling away.</summary>
    public static void RescaleSetHp(HealthManager health)
    {
        if (!Done.TryGetValue(health, out var scaled)) return;
        health.hp = Mathf.RoundToInt(health.hp * scaled.Multiplier);
        Log.Debug($"Scaled {health.name} again x{scaled.Multiplier:0.##}");
    }

    /// <summary>The multiplier applied to this enemy (1 when not scaled). Used by the test bot.</summary>
    public static float AppliedMultiplier(HealthManager health) => Done.TryGetValue(health, out var scaled) ? scaled.Multiplier : 1f;

    private static void ScaleAllActive()
    {
        foreach (var health in UnityEngine.Object.FindObjectsByType<HealthManager>(FindObjectsSortMode.None)) Scale(health);
    }

    private static BossFight? FindBossFight(HealthManager health)
    {
        var scene = SceneManager.GetActiveScene().name;
        foreach (var fight in BossCatalog.Fights)
            if (fight.Scene == scene && Array.IndexOf(fight.Boss.Split('|'), health.name) >= 0) return fight; // "Dancer A|Dancer B"
        return null;
    }

    private static bool IsArenaBoss(HealthManager health)
    {
        var scene = SceneManager.GetActiveScene().name;
        foreach (var (s, b) in BossCatalog.ArenaBosses)
            if (s == scene && b == health.name) return true;
        return false;
    }

    private static void ScalePhases(BossFight fight, float multiplier)
    {
        foreach (var phase in fight.Phases)
        {
            foreach (var fsm in UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None))
            {
                if (!fsm || fsm.FsmName != phase.Fsm || fsm.gameObject.name != phase.Object) continue;
                var intVar = fsm.FsmVariables.FindFsmInt(phase.Var);
                if (intVar != null) intVar.Value = Mathf.RoundToInt(phase.Value * multiplier);
                var floatVar = intVar == null ? fsm.FsmVariables.FindFsmFloat(phase.Var) : null;
                if (floatVar != null) floatVar.Value = phase.Value * multiplier;
            }
        }
    }
}

[HarmonyPatch(typeof(HealthManager), "Start")]
internal static class HealthManagerStartPatch
{
    private static void Postfix(HealthManager __instance) => EnemyHpScaling.Scale(__instance);
}

/// <summary>shortcut: only this boss, others that set their HP were tuned with it as it is; extend when another one needs it.</summary>
[HarmonyPatch(typeof(SetHP), nameof(SetHP.OnEnter))]
internal static class SetHpPatch
{
    private static void Postfix(SetHP __instance)
    {
        var owner = __instance.Owner;
        if (!owner || owner.name != "Bay Pirate Boss") return;

        var health = owner.GetComponent<HealthManager>();
        if (health) EnemyHpScaling.RescaleSetHp(health);
    }
}

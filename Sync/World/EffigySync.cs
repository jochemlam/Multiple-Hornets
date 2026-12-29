using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;
using MultipleHornetsMod.Net;
using MultipleHornetsMod.Sync.Enemies;
using UnityEngine;

namespace MultipleHornetsMod.Sync.World;

/// <summary>
/// Father of the Flame has no HealthManager, so for the enemy sync it does not exist. Its four lanterns and its core
/// count damage in scripts of their own, and every game played its own boss: one player could be in phase 2, or done,
/// while the other still fought the lanterns. Every hit now takes the same health in every game, which makes the
/// lanterns, the core and with them the phases and the end fall together. The core's flame wave starts for everybody at
/// once too. The wisps it summons stay personal, they hunt the hero of their own game.
/// </summary>
internal static class EffigySync
{
    private const string Scene = "Belltown_08", Boss = "Wisp Pyre Effigy";
    private const string ControlFsm = "Summon Control", LanternFsm = "wisp_brazier_arm", CoreFsm = "Take Damage";
    private const string IntroState = "Intro", HitState = "Hit", BreakState = "Break", WaveState = "Flame Wave Antic";
    private const string Health = "HP", Hits = "Total Times Hit";

    /// <summary>A lantern or the core that can be hit. Before these it is not lit yet, after these it is broken.</summary>
    private static readonly HashSet<string> LitStates = new()
    {
        "Idle", "Increment Hit Total?", HitState, "Check Recoil Dir", "Recoil U", "Recoil D", "Wobble Dir", "Wobble L", "Wobble R", "Recover",
    };

    private static readonly HashSet<string> BrokenStates = new() { BreakState, "Pop Core" };

    /// <summary>The second phase between two flame waves.</summary>
    private static readonly HashSet<string> BetweenWaves = new()
    {
        "Set Wait", "Final Wait", "Flame Wave?", "Get Summon Pos", "Retry", "Summon", "Repeat?",
    };

    /// <summary>The hit count of each part that the others know about.</summary>
    private static readonly Dictionary<Fsm, int> KnownHits = new();
    private static bool _applying;

    public static void Init() => Session.RegisterHandler(Msg.EffigyHit, OnEffigyHit);

    /// <summary>Whether a hit on this object is shared from here, with its damage.</summary>
    public static bool Handles(GameObject target) =>
        GameState.CurrentScene == Scene && target.GetComponentsInParent<PlayMakerFSM>(true).Any(IsPart);

    public static void OnFsmEnterState(Fsm fsm, FsmState state)
    {
        if (state.Name is not (HitState or IntroState or WaveState) || !Session.IsConnected || GameState.CurrentScene != Scene) return;

        var go = fsm.GameObject;
        if (!go) return;

        if (state.Name == IntroState)
        {
            if (go.name == Boss && fsm.Name == ControlFsm) Prepare(go, fsm);
            return;
        }

        if (_applying) return;

        if (state.Name == WaveState)
        {
            if (go.name == Boss && fsm.Name == ControlFsm) Send(fsm, 0, 0, 0, 0);
            return;
        }

        if (fsm.Name is not (LanternFsm or CoreFsm)) return;

        // The state took the damage off already.
        var hits = fsm.Variables.GetFsmInt(Hits).Value;
        KnownHits.TryGetValue(fsm, out var known);
        KnownHits[fsm] = hits;
        Send(fsm, fsm.Variables.GetFsmInt("Damage Dealt").Value, hits - known, fsm.Variables.GetFsmInt(Health).Value, hits);
    }

    private static bool IsPart(PlayMakerFSM fsm) => fsm.FsmName is LanternFsm or CoreFsm;

    /// <summary>More health in co-op like every other boss. A part also breaks after a number of hits, that goes along.</summary>
    private static void Prepare(GameObject boss, Fsm control)
    {
        KnownHits.Clear();
        var multiplier = EnemyHpScaling.BossMultiplier;
        if (Mathf.Approximately(multiplier, 1f)) return;

        foreach (var part in boss.GetComponentsInChildren<PlayMakerFSM>(true).Where(IsPart))
        {
            Multiply(part.Fsm.Variables.GetFsmInt(Health), multiplier);
            if (MaxHits(part.Fsm) is { } maxHits) Multiply(maxHits, multiplier);
        }

        Multiply(control.Variables.GetFsmInt("Lanterns Half HP"), multiplier);
        Log.Debug($"Scaled {Boss} x{multiplier:0.##}");
    }

    private static void Multiply(FsmInt value, float multiplier) => value.Value = Mathf.RoundToInt(value.Value * multiplier);

    /// <summary>One hit more than this breaks the part, whatever health it has left.</summary>
    private static FsmInt? MaxHits(Fsm part) =>
        part.GetState(HitState)?.Actions.OfType<IntCompare>().FirstOrDefault(compare => compare.integer1.Name == Hits)?.integer2;

    private static void Send(Fsm fsm, int damage, int newHits, int health, int hits)
    {
        var hero = HeroController.SilentInstance;
        if (!hero || !ScenePaths.TryGetPath(fsm.GameObject, out var path)) return;

        Log.Debug($"{fsm.GameObject.name} {fsm.Name}/{fsm.ActiveStateName}: damage {damage}, hp {health}, hits {hits}");
        var writer = GameClient.Begin(Msg.EffigyHit);
        writer.Put(path);
        writer.Put(fsm.Name);
        writer.Put(damage);
        writer.Put(newHits);
        writer.Put(health);
        writer.Put(hits);
        writer.Put((Vector2)hero!.transform.position);
        Session.Client?.Send(writer, Protocol.ChannelEntity, DeliveryMethod.ReliableOrdered);
    }

    private static void OnEffigyHit(NetDataReader reader)
    {
        reader.GetUShort();
        var path = reader.GetSafeString(1024);
        var fsmName = reader.GetSafeString(128);
        var damage = reader.GetInt();
        var newHits = reader.GetInt();
        var health = reader.GetInt();
        var hits = reader.GetInt();
        var position = reader.GetVector2();

        var target = ScenePaths.Find(path);
        var fsm = target ? target!.GetComponents<PlayMakerFSM>().FirstOrDefault(component => component.FsmName == fsmName)?.Fsm : null;
        if (fsm?.ActiveState == null) return;

        // No hit stop and no recoil for a teammate's hit.
        _applying = true;
        RemoteHit.Active = true;
        try
        {
            if (fsmName == ControlFsm) FollowWave(fsm);
            else if (fsmName is LanternFsm or CoreFsm) ApplyHit(fsm, damage, newHits, health, hits, position);
        }
        catch (Exception e)
        {
            Log.Exception("EffigySync", e);
        }
        finally
        {
            _applying = false;
            RemoteHit.Active = false;
        }
    }

    private static void FollowWave(Fsm control)
    {
        if (!BetweenWaves.Contains(control.ActiveStateName) || !control.Variables.GetFsmBool("Core Exposed").Value) return;

        Log.Debug($"{Boss} follows a teammate: {control.ActiveStateName} -> {WaveState}");
        Switch(control, WaveState);
    }

    private static void ApplyHit(Fsm part, int damage, int newHits, int senderHealth, int senderHits, Vector2 position)
    {
        // The core only opens once all lanterns are gone. Whoever came back into a running fight still has them.
        if (part.Name == CoreFsm)
        {
            foreach (var lantern in part.GameObject.GetComponentsInChildren<PlayMakerFSM>().Where(fsm => fsm.FsmName == LanternFsm))
            {
                if (lantern.Fsm.ActiveState != null && !BrokenStates.Contains(lantern.ActiveStateName)) Switch(lantern.Fsm, BreakState);
            }
        }

        var state = part.ActiveStateName;
        if (BrokenStates.Contains(state)) return;

        // Hits cross each other on the way, so both games add up what they are told. What the sender has left is only
        // ever lower when hits before this one were missed here.
        var health = part.Variables.GetFsmInt(Health);
        var hits = part.Variables.GetFsmInt(Hits);
        health.Value = Mathf.Min(health.Value - damage, senderHealth);
        hits.Value = Mathf.Max(hits.Value + newHits, senderHits);
        KnownHits[part] = hits.Value;
        Log.Debug($"{part.GameObject.name} {part.Name}/{state}: a teammate's damage {damage}, hp {health.Value}, hits {hits.Value}");

        if (!LitStates.Contains(state))
        {
            if (health.Value <= 0 || hits.Value > MaxHits(part)?.Value) Switch(part, BreakState);
            return;
        }

        var source = RemoteHit.GetSource();
        source.transform.position = position;
        part.Variables.GetFsmGameObject("Damager").Value = source;

        // The state shows the hit, takes its damage off itself and breaks the part when that was the last of it.
        part.Variables.GetFsmInt("Damage Dealt").Value = damage;
        health.Value += damage;
        Switch(part, HitState);
    }

    private static void Switch(Fsm fsm, string stateName)
    {
        var state = fsm.GetState(stateName);
        if (state != null) EnemySync.ForceSwitchState(fsm, state);
    }
}

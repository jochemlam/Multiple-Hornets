using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;
using MultipleHornetsMod.Game.Players;
using MultipleHornetsMod.Net;
using MultipleHornetsMod.Sync.Enemies;
using UnityEngine;

namespace MultipleHornetsMod.Sync.World;

/// <summary>
/// Whiteward's room script runs in every game by itself: it darkens the arena, sends the husk waves and lightens it
/// again wave by wave. Somebody who walks into a fight that already runs started it from the beginning, waited in the
/// dark for a first wave that was long over, and never got the silk heart at the end. They ask how far the others are
/// and continue from there.
/// shortcut: only this room, other bosses' scripts start from different states; extend when another one needs it.
/// </summary>
internal static class WhitewardCatchUp
{
    private const string Room = "Ward_02";
    private const string ScriptObject = "Boss Scene";
    private const string ScriptFsm = "Control";
    private const string FirstState = "Arena Start";

    /// <summary>What follows is about the silk heart, and each player takes their own.</summary>
    private const string LastState = "Silk Heart";

    /// <summary>Everybody starts at the same moment, up to the connection. Only a script older than this is ahead.</summary>
    private const float LateSeconds = 5f;

    private static readonly List<string> Passed = new();
    private static Fsm? _script;
    private static float _startedAt;

    public static void Init()
    {
        Session.RegisterHandler(Msg.RoomScript, OnRoomScript);
        Session.RegisterServerModule(server => server.Register(Msg.RoomScript, (player, reader) =>
            server.BroadcastToScene(player.Scene, GameServer.BeginRelay(Msg.RoomScript, player, reader),
                Protocol.ChannelEntity, DeliveryMethod.ReliableOrdered, player)));
    }

    public static void OnFsmEnterState(Fsm fsm, FsmState state)
    {
        if (fsm.Name != ScriptFsm || GameState.CurrentScene != Room || !fsm.GameObject || fsm.GameObject.name != ScriptObject) return;

        if (state.Name == FirstState)
        {
            _script = fsm;
            _startedAt = Time.unscaledTime;
            Passed.Clear();

            // An empty list asks the others for theirs.
            if (Session.IsConnected) Send(new List<string>());
        }

        if (fsm != _script || Passed.Contains(LastState)) return;

        // The waves go back and forth between two states, the last one is always where the script is now.
        Passed.Remove(state.Name);
        Passed.Add(state.Name);
    }

    private static void Send(List<string> states)
    {
        var writer = GameClient.Begin(Msg.RoomScript);
        writer.Put((byte)states.Count);
        foreach (var state in states) writer.Put(state);
        Session.Client?.Send(writer, Protocol.ChannelEntity, DeliveryMethod.ReliableOrdered);
    }

    private static void OnRoomScript(NetDataReader reader)
    {
        reader.GetUShort();
        var states = new List<string>();
        var count = reader.GetByte();
        for (var i = 0; i < count; i++) states.Add(reader.GetSafeString(64));

        if (_script == null || !_script.GameObject || GameState.CurrentScene != Room) return;

        if (count == 0)
        {
            if (Time.unscaledTime - _startedAt > LateSeconds) Send(Passed);
            return;
        }

        // Only whoever just walked in still waits here, for anybody else this answers a question of a third player.
        if (_script.ActiveStateName == FirstState) CatchUp(_script, states);
    }

    private static void CatchUp(Fsm script, List<string> states)
    {
        var current = script.GetState(states[states.Count - 1]);
        if (current == null || current.Name == FirstState) return;

        Log.Debug($"Whiteward runs already, continuing from {current.Name}");
        foreach (var state in states) RunLasting(script.GetState(state));

        // The boss changes its own rules on the way. Whoever takes it over later would start its first phase again.
        var root = script.GameObject.transform;
        var boss = FindFsm(root, "Conductor Boss");
        if (states.Contains("Boss Phase 1")) RunLasting(boss, "Intro Roar Antic", "Intro Recover");
        if (states.Contains("Boss Phase 2")) RunLasting(boss, "Set P2", "Intro?");
        if (states.Contains("Boss Phase 3")) RunLasting(boss, "Set P3");

        // Sucked into the floor to dress the boss, and thrown by it from then on.
        if (states.Contains("Headpiece Suck")) Hide(root, "Conductor Headpiece");
        if (states.Contains("Suck Spears")) Hide(root, "Suck Spears");

        // The script counts the husks still waiting under this object, those that fight already have left it.
        var husks = root.Find("Husks");
        for (var i = husks ? husks.childCount - 1 : -1; i >= 0; i--)
        {
            var husk = husks!.GetChild(i);
            var control = FindFsm(husks, husk.name);
            if (control != null && control.ActiveStateName is not ("Init" or "Set Spawner" or "Dormant" or "Reset")) husk.SetParent(null, true);
        }

        EnemySync.ForceSwitchState(script, current);
    }

    private static Fsm? FindFsm(Transform parent, string name)
    {
        var child = parent.Find(name);
        return child ? child.GetComponents<PlayMakerFSM>().FirstOrDefault(fsm => fsm.FsmName == ScriptFsm)?.Fsm : null;
    }

    private static void Hide(Transform root, string name)
    {
        var child = root.Find(name);
        if (child) child.gameObject.SetActive(false);
    }

    private static void RunLasting(Fsm? fsm, params string[] states)
    {
        if (fsm == null) return;
        foreach (var state in states) RunLasting(fsm.GetState(state));
    }

    /// <summary>What stays after a state: light, music and what the boss remembers. No title, shake or spawn a second time.</summary>
    private static void RunLasting(FsmState? state)
    {
        if (state == null) return;

        foreach (var action in state.Actions)
        {
            if (!action.Enabled || action is not (SetDarknessLevel or ApplyMusicCue or TransitionToAudioSnapshot or SetBoolValue or SetIntValue or SetFloatValue)) continue;

            action.Init(state);
            action.OnEnter();
        }
    }
}

/// <summary>
/// A husk that pins its victim wraps the hero in slashes of silk. On a puppet that is the owner's hero, so the slashes
/// belong around that teammate and not around ours, who was not even hit.
/// </summary>
[HarmonyLib.HarmonyPatch(typeof(SpawnObjectFromGlobalPoolOverTimeV2), nameof(SpawnObjectFromGlobalPoolOverTimeV2.OnUpdate))]
internal static class VictimEffectPatch
{
    private static bool Prefix(SpawnObjectFromGlobalPoolOverTimeV2 __instance, out FsmGameObject? __state)
    {
        __state = null;
        var hero = HeroController.SilentInstance;
        if (!hero || __instance.spawnPoint?.Value != hero.gameObject || !EnemySync.TryGetPuppetOwner(__instance.Fsm, out var owner)) return true;

        var victim = PlayerSync.RemotePlayers.FirstOrDefault(player => player && player.PlayerId == owner);
        if (!victim || !victim!.IsShown) return false;

        __state = __instance.spawnPoint;
        __instance.spawnPoint = new FsmGameObject { Value = victim.gameObject };
        return true;
    }

    private static void Finalizer(SpawnObjectFromGlobalPoolOverTimeV2 __instance, FsmGameObject? __state)
    {
        if (__state != null) __instance.spawnPoint = __state;
    }
}

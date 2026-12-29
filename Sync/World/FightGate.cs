using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using HutongGames.PlayMaker;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;
using MultipleHornetsMod.Net;
using MultipleHornetsMod.Sync.Enemies;
using MultipleHornetsMod.UI;
using UnityEngine;

namespace MultipleHornetsMod.Sync.World;

/// <summary>
/// Nobody fights a boss or an arena alone. Whoever would start one freezes on the spot instead, nothing has happened
/// yet at that point, so there is no way to walk past it and hit a sleeping boss. The fight starts when the last player
/// gets there. Dying is the way out for anybody who does not want to wait.
/// </summary>
internal static class FightGate
{
    private const float GiveUpSeconds = 1.5f;
    private const float FollowUpSeconds = 10f;
    private const string OpenGatesEvent = "BG OPEN";

    /// <summary>Started in this room, or part of what started. Some fights start in two steps or through a second object.</summary>
    private static readonly HashSet<string> Started = new();
    private static readonly Dictionary<ushort, string> Waiting = new();

    private static HeldStart? _held;
    private static string _scene = "";
    private static bool _tookControl;
    private static Vector3 _position;
    private static float _giveUpHeld;
    private static float _followUpsUntil;
    private static bool _fightRunning;
    private static bool _sawBoss;
    private static bool _sawBattle;

    /// <summary>How many of the room's boss defeat flags were set when the running fight was first seen.</summary>
    private static int? _defeatedAtStart;

    public static void Init()
    {
        Session.RegisterHandler(Msg.FightStatus, OnFightStatus);
        Session.RegisterHandler(Msg.FightRelease, OnFightRelease);
        Session.RegisterHandler(Msg.FightRuns, OnFightRuns);
        Session.PlayerSceneChanged += OnPlayerSceneChanged;
        Session.Disconnected += OnDisconnected;
    }

    public static bool IsHolding => _held != null;

    /// <summary>
    /// A fight that was held and started, for as long as it was not seen to end. Being wrong about the end only means
    /// a teammate has to free somebody from a cocoon by hand, so a fight with no clear end just counts as running.
    /// </summary>
    public static bool IsFightRunning => _fightRunning || BattleSync.IsAnyRunning;

    /// <summary>Memories are personal. Not all of them have it at the start of their name, some only the game knows about.</summary>
    public static bool IsMemoryRoom
    {
        get
        {
            var gm = GameManager.SilentInstance;
            return (gm && gm!.IsMemoryScene()) || GameState.CurrentScene.IndexOf("memory", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    public static void Update()
    {
        var scene = GameState.CurrentScene;
        if (scene != _scene)
        {
            _scene = scene;
            Started.Clear();
            _followUpsUntil = 0f;
            EndFight();

            // The server forgets about us by itself when the room changes. What was not sent yet can belong to the
            // new room: a fight can start while its room is loading, before we get here.
            if (_held is { Sent: true }) Drop();
        }

        // Most boss arenas never send the gate event, what they do have is a boss that was alive and now is not. Some
        // controllers run a wave arena instead, or next to an enemy that is never meant to die.
        if (_fightRunning)
        {
            if (EnemySync.HasLivingBoss) _sawBoss = true;
            else if (_sawBoss) EndFight();

            if (BattleSync.IsAnyRunning) _sawBattle = true;
            else if (_sawBattle) EndFight();

            // A boss room whose boss got its defeat flag during this fight ends it, even when the boss's hazards or
            // minions under "Boss Scene" still count as boss-like (Sister Splinter's spikes never die).
            var defeated = BossCatalog.DefeatedFlags(GameState.CurrentScene);
            _defeatedAtStart ??= defeated;
            if (defeated > _defeatedAtStart) EndFight();
        }
        else
        {
            _defeatedAtStart = null;
        }

        if (_held != null) Hold();
    }

    /// <summary>Whether this transition has to wait for the others. Runs for every transition in the game.</summary>
    public static bool HoldsBack(Fsm fsm, FsmTransition transition)
    {
        if (!Session.IsConnected) return false;

        // What opens the gates of an arena, sent by whatever ends the fight.
        if (_fightRunning && transition.EventName == OpenGatesEvent) EndFight();

        var state = transition.ToState;
        if (!TriggerSync.IsArenaStart(fsm, state)) return false;

        try
        {
            // A teammate's hit replayed on a boss web is not our hero being there.
            return !MayStart(fsm.GameObject, () =>
            {
                _fightRunning = true;
                _sawBoss = false;
                _sawBattle = false;
                TriggerSync.StartHeld(fsm, state);
            }, !RemoteHit.Active);
        }
        catch (Exception e)
        {
            Log.Exception("FightGate.HoldsBack", e);
            return false;
        }
    }

    /// <summary>A fight that starts without waiting for everybody. Whoever comes in later has to get straight in.</summary>
    public static void StartedAlone(GameObject go)
    {
        _fightRunning = true;
        _sawBoss = false;
        _sawBattle = false;
        if (ScenePaths.TryGetPath(go, out var key) && Started.Add(key)) SendKey(Msg.FightStarted, key);
    }

    /// <summary>
    /// The touch and not the start, so a battle that some controller starts later is not held a second time.
    /// The same checks as the game, anything it would refuse is none of our business.
    /// </summary>
    public static bool MayTouch(BattleScene battle, Collider2D collision)
    {
        if (!Session.IsConnected || !collision.CompareTag("Player")) return true;

        var hero = collision.GetComponent<HeroController>();
        if (!hero || !hero.isHeroInPosition || battle.currentWave != 0 || battle.completed || battle.loopsUntilDeactivate > 0) return true;
        if (BattleSync.IsRunning(battle)) return true;

        return MayStart(battle.gameObject, () =>
        {
            if (battle && !battle.completed) battle.StartBattle();
        }, true);
    }

    private static bool MayStart(GameObject go, Action start, bool byLocalHero)
    {
        // A puppet only does what the fight of its owner already does.
        if (IsMemoryRoom || EnemySync.PuppetActionOwner) return true;
        if (!ScenePaths.TryGetPath(go, out var key) || Started.Contains(key)) return true;

        if (Session.Players.Count == 0 || Time.unscaledTime < _followUpsUntil)
        {
            // Somebody joining later has to find out that it runs.
            Started.Add(key);
            SendKey(Msg.FightStarted, key);
            return true;
        }

        if (!byLocalHero) return false;

        // Whatever else starts during the wait: the event that got us here will not come a second time.
        if (_held != null)
        {
            _held.Add(key, start);
            return false;
        }

        _held = new HeldStart(go, key, start);
        return false;
    }

    private static void Hold()
    {
        var held = _held!;

        // Its room is gone, we did not get there after all.
        if (!held.Source)
        {
            Cancel();
            return;
        }

        var hero = HeroController.SilentInstance;
        if (!hero) return;

        if (hero!.cState.dead)
        {
            Cancel();
            return;
        }

        var inPosition = hero.isHeroInPosition && !hero.cState.transitioning;

        // Only now, the server still has us in the last room while this one loads and would forget about us right away.
        // Somebody still talking (to the NPC that starts the fight, or watching the other's conversation) is not there
        // yet: the boss comes once everybody finished (Last Judge's gate NPC). Never longer than TalkWait.
        if (!held.Sent && inPosition && (!Talking || Time.unscaledTime - held.Since > TalkWait))
        {
            if (IsMemoryRoom || Session.Players.Count == 0)
            {
                Drop();
                Run(held);
                return;
            }

            Log.Debug($"Fight {held.Key} waits for the others");
            held.Sent = true;
            SendKey(Msg.FightReady, held.Key);
        }

        // Not while walking in through a door, and a conversation or a stagger has control already. It comes back later.
        if (!_tookControl && hero.acceptingInput && inPosition) TakeControl(hero);

        if (_tookControl)
        {
            if (hero.acceptingInput) hero.RelinquishControl();
            hero.ResetVelocity();
            hero.transform.position = _position;
        }

        var giving = (Input.GetKey(ModConfig.GiveUpKey) || InControl.InputManager.ActiveDevice.RightStickButton.IsPressed)
                     && !InputBlocker.IsBlocking && Time.timeScale > 0f;
        _giveUpHeld = giving ? _giveUpHeld + Time.unscaledDeltaTime : 0f;
        if (_giveUpHeld >= GiveUpSeconds) GiveUp(hero);
    }

    /// <summary>R3 for whoever plays with a controller, the keyboard key otherwise.</summary>
    private static string GiveUpButton =>
        InputHandler.SilentInstance?.lastActiveController == InControl.BindingSourceType.DeviceBindingSource ? "R3" : ModConfig.GiveUpKey.ToString();

    private const float TalkWait = 30f;

    private static readonly AccessTools.FieldRef<DialogueBox, bool> BoxOpen = AccessTools.FieldRefAccess<DialogueBox, bool>("isBoxOpen");

    /// <summary>A conversation runs here: our own, one we watch, or its box is still open.</summary>
    private static bool Talking
    {
        get
        {
            if (DialogueMirror.InConversation) return true;
            var box = AccessTools.StaticFieldRefAccess<DialogueBox, DialogueBox>("_instance");
            return box && BoxOpen(box);
        }
    }

    private static void TakeControl(HeroController hero)
    {
        _tookControl = true;
        _position = hero.transform.position;

        // The hero's own FSMs can be moving it, in the middle of a silk skill for example.
        EventRegister.SendEvent(EventRegisterEvents.FsmCancel);
        hero.RelinquishControl();
        hero.AffectedByGravity(false);
        hero.ResetVelocity();
    }

    private static void GiveUp(HeroController hero)
    {
        Log.Debug("Gave up waiting for a fight");
        Cancel();
        Cocoon.DieForReal(hero);
    }

    private static void EndFight()
    {
        _fightRunning = false;
        _sawBoss = false;
        _sawBattle = false;
    }

    private static void Cancel()
    {
        SendKey(Msg.FightCancel, "");
        Drop();
    }

    private static void Drop()
    {
        _held = null;
        _giveUpHeld = 0f;
        if (!_tookControl) return;

        _tookControl = false;
        var hero = HeroController.SilentInstance;
        if (!hero) return;

        hero!.AffectedByGravity(true);
        if (!hero.cState.transitioning) hero.RegainControl();
    }

    private static void Run(HeldStart held)
    {
        foreach (var start in held.Starts)
        {
            Started.Add(start.Key);

            // The server only heard of the first one, somebody coming back has to get in through the others too.
            if (start.Key != held.Key && Session.IsConnected) SendKey(Msg.FightStarted, start.Key);

            try
            {
                start.Run();
            }
            catch (Exception e)
            {
                Log.Exception("FightGate.Run", e);
            }
        }
    }

    private static void SendKey(Msg type, string key)
    {
        var writer = GameClient.Begin(type);
        writer.Put(key);

        // The same channel as room changes, so the server knows which room this came from.
        Session.Client?.Send(writer, Protocol.ChannelControl, DeliveryMethod.ReliableOrdered);
    }

    private static void OnFightStatus(NetDataReader reader)
    {
        Waiting.Clear();
        var count = reader.GetUShort();
        for (var i = 0; i < count; i++)
        {
            var id = reader.GetUShort();
            Waiting[id] = reader.GetSafeString(128);
        }
    }

    private static void OnFightRelease(NetDataReader reader)
    {
        var key = reader.GetSafeString(1024);
        var held = _held;
        if (held == null || held.Key != key) return;

        Log.Debug($"Fight {key} starts");
        Started.Add(key);

        // The last page of the conversation that led here stayed on screen for the whole fight.
        if (Talking) DialogueBox.EndConversation(true, null);
        _followUpsUntil = Time.unscaledTime + FollowUpSeconds;
        Drop();
        Run(held);
    }

    private static void OnPlayerSceneChanged(PlayerInfo player, string oldScene)
    {
        if (_fightRunning && player.Scene == _scene) SendKey(Msg.FightRuns, _scene);
    }

    /// <summary>
    /// A boss that starts its own fight (Trobbio, Seth) is past that already for somebody who comes back, and never told them.
    /// Going down then counted as outside a fight: winning it did not free them, and the cocoon could be outside the arena.
    /// </summary>
    private static void OnFightRuns(NetDataReader reader)
    {
        reader.GetUShort();
        if (_fightRunning || reader.GetSafeString(128) != _scene || _scene != GameState.CurrentScene) return;

        Log.Debug($"The fight in {_scene} still runs");
        _fightRunning = true;
        _sawBoss = false;
        _sawBattle = false;
    }

    /// <summary>Nobody is left to wait for. The trigger will not fire again, so the fight has to start from here.</summary>
    private static void OnDisconnected()
    {
        var held = _held;
        Drop();
        Started.Clear();
        Waiting.Clear();

        // The fight goes on in this room, and nothing starts it again for whoever reconnects. The enemies are only known
        // again after that, so until then their absence does not mean the fight is over.
        _sawBoss = false;
        _sawBattle = false;
        if (held != null) Run(held);
    }

    /// <summary>What the overlay shows: who we wait for, or who waits for us.</summary>
    public static bool TryGetNotice(out string title, out string detail)
    {
        title = detail = "";

        var others = Session.Players.Values;
        if (_held != null)
        {
            var missing = others.Where(player => !Waiting.ContainsKey(player.Id)).ToList();
            title = missing.Count > 0
                ? $"Waiting for {string.Join(", ", missing.Select(player => player.Name))}"
                : "Everybody is waiting at a different fight";

            var where = string.Join(", ", others.Select(player => $"{player.Name}: {RoomOf(player)}"));
            detail = _giveUpHeld > 0f
                ? "Keep holding to kill yourself..."
                : $"{where}\nHold {GiveUpButton} to kill yourself and leave";
            return true;
        }

        var waiting = others.Where(player => Waiting.ContainsKey(player.Id)).ToList();
        if (waiting.Count == 0) return false;

        detail = string.Join("\n", waiting.Select(player => $"{player.Name} is waiting for you at a fight in {RoomOf(player)}"));
        return true;
    }

    private static string RoomOf(PlayerInfo player)
    {
        if (Waiting.TryGetValue(player.Id, out var scene)) return scene;
        return player.Scene.Length > 0 ? player.Scene : "not in the game";
    }

    private sealed class HeldStart
    {
        public HeldStart(GameObject source, string key, Action run)
        {
            Source = source;
            Key = key;
            Starts.Add(new Start(key, run));
        }

        public GameObject Source { get; }
        public string Key { get; }
        public bool Sent { get; set; }
        public float Since { get; } = Time.unscaledTime;
        public List<Start> Starts { get; } = new();

        /// <summary>A sensor keeps firing while the hero stands in it.</summary>
        public void Add(string key, Action run)
        {
            if (Starts.All(start => start.Key != key)) Starts.Add(new Start(key, run));
        }
    }

    private readonly struct Start
    {
        public Start(string key, Action run)
        {
            Key = key;
            Run = run;
        }

        public string Key { get; }
        public Action Run { get; }
    }
}

[HarmonyPatch(typeof(BattleScene), "OnTriggerEnter2D")]
internal static class BattleTouchPatch
{
    private static bool Prefix(BattleScene __instance, Collider2D collision)
    {
        try
        {
            return FightGate.MayTouch(__instance, collision);
        }
        catch (Exception e)
        {
            Log.Exception("BattleTouchPatch", e);
            return true;
        }
    }
}

/// <summary>Frozen with no way to dodge. Not through the invincible flag of the save, that would end up on disk.</summary>
[HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeDamage))]
internal static class HeldHeroDamagePatch
{
    private static bool Prefix(GlobalEnums.HazardType hazardType)
    {
        if (FightGate.IsHolding || Cocoon.IsProtected) return false;

        Cocoon.LastHazard = hazardType;
        return true;
    }
}

[HarmonyPatch(typeof(HeroController), nameof(HeroController.CanTakeDamage))]
internal static class HeldHeroCanTakeDamagePatch
{
    private static bool Prefix(ref bool __result)
    {
        if (!FightGate.IsHolding && !Cocoon.IsProtected) return true;

        __result = false;
        return false;
    }
}

using System;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;
using MultipleHornetsMod.Game.Players;
using MultipleHornetsMod.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MultipleHornetsMod.Sync.World;

/// <summary>
/// Speech bubbles shown to everybody close by. When a player starts a conversation (an NPC near the other players, or a
/// boss's opening lines), the others in the room get the same speech bubble at the same time. Only the player who
/// started it can click it on; each click and the end go along, so it starts and ends together. Only the bubble is
/// copied, not the NPC's script (no second reward, no shop). For a boss conversation the others are first brought next
/// to the player, so everybody starts the fight together.
/// Ported from the Silksong Co-op fork (DialogueMirror, MIT, see THIRD-PARTY-NOTICES.md): there it was one partner,
/// here every follower follows the player who started the conversation.
/// </summary>
[HarmonyPatch]
internal static class DialogueMirror
{
    private const byte KindStart = 0, KindAdvance = 1, KindEnd = 2;
    private const float NearPlayers = 8f, NearNpc = 10f, PullInFrom = 5f;
    private const float PartnerMayClickAfter = 5f, FollowTimeout = 20f;
    private const int MaxText = 6000;

    private static bool _applying, _leading, _leadingBoss, _following, _heldHero, _mirrorBox;
    private static ushort _leader;
    private static float _boxAt;
    private static string _scene = "";

    internal static bool InConversation => _leading || _following || _heldHero;

    /// <summary>A boss's conversation runs in our game, started while we ran that boss.</summary>
    internal static bool LeadingBossConversation => _leading && _leadingBoss;

    /// <summary>
    /// Another player's bubble is still on screen here, closing animation included. When it is gone, the game ends the
    /// dialogue of the NPC it belongs to, also when that NPC is by then talking to us.
    /// </summary>
    private static bool MirrorBoxOpen => _mirrorBox && (_mirrorBox = BoxRunning());

    public static void Init()
    {
        Session.RegisterHandler(Msg.Dialogue, OnMessage);
        Session.RegisterServerModule(server => server.Register(Msg.Dialogue, (player, reader) =>
            server.BroadcastToScene(player.Scene, GameServer.BeginRelay(Msg.Dialogue, player, reader),
                Protocol.ChannelControl, DeliveryMethod.ReliableOrdered, player)));
        Session.Disconnected += Reset;
    }

    /// <summary>Forgets any conversation and gives Hornet back.</summary>
    internal static void Reset()
    {
        _leading = false;
        _mirrorBox = false;
        StopFollowing();
    }

    /// <summary>
    /// A conversation that never got its end (shops close their own way) must not hold a follower for good: let go when
    /// the room changes or no bubble moved on for 20 s.
    /// </summary>
    public static void Update()
    {
        var scene = SceneManager.GetActiveScene().name;
        var changed = scene != _scene;
        _scene = scene;
        if (changed) _leading = false;
        if (!_following && !MirrorBoxOpen) return;
        if (!changed && Time.unscaledTime - _boxAt < FollowTimeout) return;
        Log.Info($"[Dialogue] Conversation of player {_leader} let go ({(changed ? "room changed" : "no bubble for 20 s")})");
        try { Apply(() => DialogueBox.EndConversation(true, null)); } catch (Exception e) { Log.Exception("DialogueMirror.Update", e); }
        _boxAt = Time.unscaledTime; // the box needs a moment to close: do not end it again every frame
        StopFollowing();
    }

    private static void StopFollowing()
    {
        _following = false;
        if (!_heldHero) return;
        _heldHero = false;
        var hero = HeroController.SilentInstance;
        if (!hero || hero!.cState.dead) return;
        hero.RegainControl();
        hero.StartAnimationControl();
    }

    // ---- The player who starts it ---------------------------------------------------------------------------------

    [HarmonyPostfix]
    [HarmonyPatch(typeof(DialogueBox), nameof(DialogueBox.StartConversation),
        new[] { typeof(string), typeof(NPCControlBase), typeof(bool), typeof(DialogueBox.DisplayOptions), typeof(Action), typeof(Action) })]
    private static void PostfixStart(string text, NPCControlBase instigator, bool overrideContinue, DialogueBox.DisplayOptions displayOptions)
    {
        if (!_applying) _mirrorBox = false; // our own conversation took the box over
        if (!Session.IsConnected || _applying || _following || string.IsNullOrEmpty(text)) return;
        var hero = HeroController.SilentInstance;
        if (!hero) return;
        // Shops close their own way (no EndConversation): the followers were never let go.
        if (instigator && instigator.name.IndexOf("Shop", StringComparison.OrdinalIgnoreCase) >= 0) return;
        var boss = IsBossConversation(instigator);
        if (!boss && !AnyPlayerNear(hero!.transform.position, instigator)) return;
        try
        {
            var w = Begin(KindStart);
            w.Put(SceneManager.GetActiveScene().name);
            w.Put(text.Length > MaxText ? text.Substring(0, MaxText) : text);
            w.Put(instigator ? NpcPath(instigator) : "");
            w.Put((byte)((overrideContinue ? 1 : 0) | (boss ? 2 : 0)));
            w.Put(JsonUtility.ToJson(displayOptions));
            w.Put((Vector2)hero!.transform.position);
            Send(w);
            _leading = true;
            _leadingBoss = boss;
            _boxAt = Time.unscaledTime;
        }
        catch (Exception e) { Log.Exception("DialogueMirror.Start", e); }
    }

    /// <summary>A follower clicks on only once the player who started it has left a bubble for 5 s.</summary>
    [HarmonyPrefix]
    [HarmonyPatch(typeof(DialogueBox), "AdvanceConversation")]
    private static bool PrefixAdvance() => !_following || _applying || Time.unscaledTime - _boxAt >= PartnerMayClickAfter;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(DialogueBox), "AdvanceConversation")]
    private static void PostfixAdvance()
    {
        _boxAt = Time.unscaledTime; // every new bubble starts the 5 s again
        if ((!_leading && !_following) || _applying || !Session.IsConnected) return;
        var w = Begin(KindAdvance);
        w.Put(_leading ? Session.LocalId : _leader);
        Send(w);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(DialogueBox), nameof(DialogueBox.EndConversation))]
    private static void PostfixEnd()
    {
        if (_applying) return;
        if (_leading && Session.IsConnected) Send(Begin(KindEnd));
        _leading = false;
        StopFollowing();
    }

    /// <summary>
    /// No talking or sitting down while another player's bubble is still closing. The end of that bubble broke off
    /// Hornet's walk to the same NPC: she walked on into the wall and never got control back (Wormways, 29 Dec 2026).
    /// </summary>
    [HarmonyPostfix]
    [HarmonyPatch(typeof(InteractManager), nameof(InteractManager.CanInteract), MethodType.Getter)]
    private static void PostfixCanInteract(ref bool __result)
    {
        if (__result && MirrorBoxOpen) __result = false;
    }

    // ---- The others ---------------------------------------------------------------------------------------------

    private static void OnMessage(NetDataReader reader)
    {
        var sender = reader.GetUShort();
        var kind = reader.GetByte();
        try
        {
            switch (kind)
            {
                case KindStart:
                    ReadStart(sender, reader);
                    break;
                case KindAdvance:
                    // From the leader, or from another follower after the 5 s: every bubble of that conversation moves on.
                    var leader = reader.GetUShort();
                    if (!(_following && leader == _leader) && !(_leading && leader == Session.LocalId)) return;
                    _boxAt = Time.unscaledTime;
                    Apply(() => AccessTools.Method(typeof(DialogueBox), "AdvanceConversation")
                        ?.Invoke(AccessTools.Field(typeof(DialogueBox), "_instance").GetValue(null), null));
                    break;
                case KindEnd:
                    // Also when our copy of the text ran out first: the box stays open until this end.
                    if (sender != _leader || (!_following && !MirrorBoxOpen)) return;
                    Log.Debug($"[Dialogue] Conversation of player {sender} ended");
                    Apply(() => DialogueBox.EndConversation(true, null));
                    StopFollowing();
                    break;
            }
        }
        catch (Exception e) { Log.Exception("DialogueMirror.OnMessage", e); }
    }

    private static void ReadStart(ushort sender, NetDataReader r)
    {
        var scene = r.GetSafeString(128);
        var text = r.GetSafeString(MaxText);
        var npcPath = r.GetSafeString(512);
        var flags = r.GetByte();
        var optionsJson = r.GetSafeString(4096);
        var at = r.GetVector2();
        if (scene != SceneManager.GetActiveScene().name || text.Length == 0 || !float.IsFinite(at.x) || !float.IsFinite(at.y)) return;
        var hero = HeroController.SilentInstance;
        if (!hero || hero!.cState.dead || _leading) return;
        var options = optionsJson.Length > 0 ? JsonUtility.FromJson<DialogueBox.DisplayOptions>(optionsJson) : default;
        var npc = FindNpc(npcPath);

        // A boss talks in several conversations in a row (Lace: Convo 1..4, no end between): the next part replaces it.
        if (_following)
        {
            if (sender != _leader) return;
            _boxAt = Time.unscaledTime;
            _mirrorBox = true;
            Apply(() => DialogueBox.StartConversation(text, npc, (flags & 1) != 0, options, StopFollowing, StopFollowing));
            return;
        }

        var boss = (flags & 2) != 0;
        Vector2 here = hero.transform.position;
        if (boss)
        {
            // Everybody starts the fight together: come to the player whose game runs the boss.
            if (Vector2.Distance(here, at) > PullInFrom)
            {
                hero.transform.position = new Vector3(at.x, at.y, hero.transform.position.z);
                var rb = hero.GetComponent<Rigidbody2D>();
                if (rb) rb.linearVelocity = Vector2.zero;
                GameManager.instance?.cameraCtrl?.PositionToHero(forceDirect: true);
            }
        }
        else if (Vector2.Distance(here, at) > NearPlayers || (npc && Vector2.Distance(here, npc!.transform.position) > NearNpc))
        {
            return;
        }

        // Already walking or talking to an NPC of our own: another bubble would break that off for good.
        if (!boss && InteractManager.BlockingInteractable is NPCControlBase own && own)
        {
            Log.Info($"[Dialogue] Conversation of player {sender} not shown: busy with {own.name}");
            return;
        }

        _following = true;
        _mirrorBox = true;
        _leader = sender;
        _boxAt = Time.unscaledTime;
        // Moving on during the bubbles left followers stuck in animations: hold Hornet still until it ends.
        if (!hero.controlReqlinquished)
        {
            hero.RelinquishControl();
            hero.StopAnimationControl();
            _heldHero = true;
        }

        Apply(() => DialogueBox.StartConversation(text, npc, (flags & 1) != 0, options, StopFollowing, StopFollowing));
        Log.Info($"[Dialogue] Showing the conversation of player {sender}{(boss ? " (boss)" : "")}{(npc ? " with " + npc!.name : "")}");
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------

    private static void Apply(Action action)
    {
        _applying = true;
        try { action(); }
        finally { _applying = false; }
    }

    private static bool BoxRunning()
    {
        var box = AccessTools.Field(typeof(DialogueBox), "_instance").GetValue(null) as DialogueBox;
        return box && (bool)AccessTools.Field(typeof(DialogueBox), "isDialogueRunning").GetValue(box);
    }

    private static bool IsBossConversation(NPCControlBase? npc)
    {
        if (!npc) return FightGate.IsFightRunning;
        return npc!.GetComponentInParent<HealthManager>() != null;
    }

    private static bool AnyPlayerNear(Vector2 here, NPCControlBase? npc)
    {
        foreach (var other in PlayerSync.RemotePlayers)
        {
            if (!other || !other.HasPosition) continue;
            Vector2 there = other.transform.position;
            if (Vector2.Distance(here, there) > NearPlayers) continue;
            if (!npc || Vector2.Distance(there, npc!.transform.position) <= NearNpc) return true;
        }

        return false;
    }

    private static string NpcPath(NPCControlBase npc) => ScenePaths.TryGetPath(npc.gameObject, out var path) ? path : "";

    private static NPCControlBase? FindNpc(string path)
    {
        if (path.Length == 0) return null;
        var go = ScenePaths.Find(path);
        return go ? go!.GetComponent<NPCControlBase>() : null;
    }

    private static NetDataWriter Begin(byte kind)
    {
        var w = GameClient.Begin(Msg.Dialogue);
        w.Put(kind);
        return w;
    }

    private static void Send(NetDataWriter w) => Session.Client?.Send(w, Protocol.ChannelControl, DeliveryMethod.ReliableOrdered);
}

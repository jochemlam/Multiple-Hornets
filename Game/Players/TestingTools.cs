using System.Collections;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MultipleHornetsMod.Game.Players;

/// <summary>
/// Testing tools for the host (F5 menu, host setting "Testing tools", off by default): send everybody to a boss room,
/// respawn a beaten boss for everybody, send everybody to their last bench, and free the others when they are stuck.
/// The server passes a command on only when it comes from the host and the setting is on.
/// Ported from the Silksong Co-op fork (TestingTools, MIT, see THIRD-PARTY-NOTICES.md).
/// shortcut: a respawned boss counts as beaten again after a reconnect (the playthrough remembers the defeat); fine for
/// testing, upgrade if respawns have to survive a reconnect.
/// </summary>
internal static class TestingTools
{
    private const byte KindBench = 0, KindScene = 1, KindRespawn = 2, KindUnstuck = 3;

    /// <summary>
    /// Bosses in the players' test order: name, scene, entry gate, and the PlayerData flags a respawn sets (comma
    /// separated, "flag" = false, "flag=1" = true; the first is the defeat flag).
    /// </summary>
    public static readonly (string Name, string Scene, string Gate, string Flags)[] Bosses =
    {
        ("1 Moss Mother", "Tut_03", "right1", "defeatedMossMother"),
        ("2 Bell Beast", "Bone_05", "left1", "defeatedBellBeast"),
        ("3 Lace", "Bone_East_12", "bot1", "defeatedLace1"),
        ("4 Fourth Chorus", "Bone_East_08", "@right", "defeatedSongGolem,encounteredSongGolem"),
        ("5 Savage Beastfly", "Ant_19", "left1", "defeatedBoneFlyerGiant"),
        ("6 Sister Splinter", "Shellwood_18", "left1", "defeatedSplinterQueen"),
        ("7 Skull Tyrant", "Bone_15", "left1", "skullKingDefeated"),
        ("8 Skull Tyrant (Bone Bottom)", "Bonetown", "left1", "skullKingKilled,skullKingInvaded,skullKingWillInvade=1"),
        ("9 Moorwing", "Greymoor_08", "right2", "defeatedVampireGnatBoss,garmondMoorwingConvo,garmondMoorwingConvoReady"),
        ("10 Widow", "Belltown_Shrine", "right1", "spinnerDefeated"),
        ("11 Moss Mother Duo", "Weave_03", "left1", ""),
        ("12 Savage Beastfly 2", "Bone_East_08", "left1", "defeatedBoneFlyerGiantGolemScene"),
        ("13 Great Conchflies", "Coral_11", "left1", "defeatedCoralDrillers"),
        ("14 Last Judge", "Coral_Judge_Arena", "right1", "defeatedLastJudge"),
        ("15 Phantom", "Organ_01", "left2", "defeatedPhantom"),
        ("16 Cogwork Dancers", "Cog_Dancers", "bot1", "defeatedCogworkDancers"),
        ("17 Trobbio", "Library_13", "left1", "defeatedTrobbio"),
        ("19 Forebrothers Signis and Gron", "Dock_09", "left1", "defeatedDockForemen"),
        ("20 The Unravelled", "Ward_02", "right1", "wardBossDefeated,wardBossEncountered,wardBossHatchOpened,collectedWardBossKey=1"),
        ("21 Disgraced Chef Lugoli", "Dust_Chef", "left1", "defeatedRoachkeeperChef"),
        ("22 Father of the Flame", "Belltown_08", "right1", "defeatedWispPyreEffigy"),
        ("23 Groal the Great", "Shadow_18", "left1", "DefeatedSwampShaman"),
        ("24 Voltvyrm", "Coral_29", "left1", "defeatedZapCoreEnemy"),
        ("25 Raging Conchfly", "Coral_27", "left1", "defeatedCoralDrillerSolo"),
        ("27 Broodmother", "Slab_16b", "left1", "defeatedBroodMother"),
        ("28 Second Sentinel", "Hang_07", "right1", "defeatedSongChevalierBoss"),
        ("30 Lace 2", "Song_Tower_01", "right1", "defeatedLaceTower"),
        ("34 Lost Garmond", "Coral_33", "right1", "garmondBlackThreadDefeated"),
        ("35 Crawfather", "Room_CrowCourt_02", "top1", "defeatedCrowCourt"),
        ("38 Palestag", "Clover_19", "left1", "defeatedWhiteCloverstag"),
        ("39 Clover Dancers", "Clover_10", "left1", "defeatedCloverDancers"),
        ("40 Gurr the Outcast", "Bone_East_18b", "top1", "defeatedAntTrapper"),
        ("41 Tormented Trobbio", "Library_13", "left1", "defeatedTormentedTrobbio"),
        ("43 Shrine Guardian Seth", "Shellwood_22", "right1", "defeatedSeth"),
        ("44 Nyleth", "Shellwood_11b_Memory", "door_wakeInMemory", "defeatedFlowerQueen"),
        ("45 Skarrsinger Karmelita", "Memory_Ant_Queen", "door_wakeInMemory", "defeatedAntQueen"),
        ("46 Crust King Khann", "Memory_Coral_Tower", "door_wakeInMemory", "defeatedCoralKing"),
    };

    public static int Selected { get; set; }

    public static bool CanUse => Session.IsHost && Session.Settings.TestingTools;

    public static void Init()
    {
        Session.RegisterHandler(Msg.TestCommand, OnCommand);
        Session.RegisterServerModule(server => server.Register(Msg.TestCommand, (player, reader) =>
        {
            // Only the host's own game (the server runs in it) may send these, and only while the host allows it.
            if (player.Id != Session.LocalId || !server.Settings.TestingTools) return;
            server.Broadcast(GameServer.BeginRelay(Msg.TestCommand, player, reader), Protocol.ChannelControl, DeliveryMethod.ReliableOrdered, player);
        }));
    }

    public static void GoToBoss(int index) => Run(KindScene, Bosses[index].Scene, Bosses[index].Gate, "");
    public static void RespawnBoss(int index) => Run(KindRespawn, Bosses[index].Scene, Bosses[index].Gate, Bosses[index].Flags);
    public static void BenchAll() => Run(KindBench, "", "", "");

    /// <summary>Frees the others (the host presses "I'm stuck" for itself).</summary>
    public static void UnstuckOthers() => Run(KindUnstuck, "", "", "", others: true);

    private static void Run(byte kind, string scene, string gate, string flags, bool others = false)
    {
        if (!CanUse) return;
        Log.Info($"[Testing] {Describe(kind, scene, gate)} for {(others ? "the others" : "everyone")}");
        var w = GameClient.Begin(Msg.TestCommand);
        w.Put(kind);
        w.Put(scene);
        w.Put(gate);
        w.Put(flags);
        Session.Client?.Send(w, Protocol.ChannelControl, DeliveryMethod.ReliableOrdered);
        if (!others) Execute(kind, scene, gate, flags);
    }

    private static string Describe(byte kind, string scene, string gate) =>
        kind == KindUnstuck ? "unstuck" : kind == KindBench ? "bench" : (kind == KindRespawn ? "respawn boss at " : "") + scene + "/" + gate;

    private static void OnCommand(NetDataReader reader)
    {
        reader.GetUShort(); // sender: the server only passes the host's commands on
        var kind = reader.GetByte();
        var scene = reader.GetSafeString(64);
        var gate = reader.GetSafeString(64);
        var flags = reader.GetSafeString(256);
        if (kind > KindUnstuck) return;
        Log.Info($"[Testing] Host sent {Describe(kind, scene, gate)}");
        Execute(kind, scene, gate, flags);
    }

    private static void Execute(byte kind, string scene, string gate, string flags)
    {
        var gm = GameManager.instance;
        if (gm) gm.StartCoroutine(ExecuteUnpaused(kind, scene, gate, flags));
    }

    // The host opens the pause menu to click in the menu; a room change while paused left Hornet frozen until the pause
    // button was pressed again. Leave the pause first, the way the game does.
    private static IEnumerator ExecuteUnpaused(byte kind, string scene, string gate, string flags)
    {
        var gm = GameManager.instance;
        if (gm && gm.IsGamePaused())
        {
            yield return gm.StartCoroutine(gm.PauseGameToggle(false));
            yield return new WaitForSecondsRealtime(0.2f);
        }

        if (kind == KindUnstuck)
        {
            Unstuck.Self("host's Unstuck button");
            yield break;
        }

        if (kind == KindRespawn) ClearDefeat(flags);
        // "@right": enter through left1 (always there), then stand at the room's right entrance. Fourth Chorus's arena
        // can no longer be reached from the left once the way there has changed.
        var atRight = gate == "@right";
        if (!Act(kind, scene, atRight ? "left1" : gate) || kind == KindBench) yield break;
        var until = Time.realtimeSinceStartup + 30f;
        while (Time.realtimeSinceStartup < until && SceneManager.GetActiveScene().name != scene) yield return null;
        yield return new WaitForSecondsRealtime(0.5f);
        if (atRight)
        {
            while (Time.realtimeSinceStartup < until && (!HeroController.SilentInstance || !HeroController.instance.acceptingInput)) yield return null;
            MoveToRightEntrance();
        }

        if (kind != KindRespawn) yield break;
        // In the boss room: its arena counts as not fought yet.
        foreach (var battle in Object.FindObjectsByType<BattleScene>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            AccessTools.Field(typeof(BattleScene), "completed").SetValue(battle, false);
            AccessTools.Field(typeof(BattleScene), "started").SetValue(battle, false);
        }

        Log.Info($"[Testing] Boss in {scene} respawned");
    }

    /// <summary>
    /// Clears the boss's defeat flags (and sets the ones it needs) in this game. Progression sync only passes flags that
    /// become true, so the others are not told; every game clears its own.
    /// </summary>
    private static void ClearDefeat(string flags)
    {
        var pd = PlayerData.instance;
        if (pd == null || flags.Length == 0) return;
        foreach (var part in flags.Split(','))
        {
            var kv = part.Split('=');
            var name = kv[0].Trim();
            if (name.Length == 0 || typeof(PlayerData).GetField(name) == null) continue;
            pd.SetBool(name, kv.Length > 1 && kv[1].Trim() == "1");
        }
    }

    /// <summary>Puts Hornet at the respawn spot of the rightmost "right" entrance (inside the room, never in the trigger).</summary>
    private static void MoveToRightEntrance()
    {
        var hero = HeroController.SilentInstance;
        TransitionPoint? best = null;
        foreach (var point in Object.FindObjectsByType<TransitionPoint>(FindObjectsSortMode.None))
            if (point && point.name.StartsWith("right") && (best == null || point.transform.position.x > best.transform.position.x)) best = point;
        if (!hero || best == null)
        {
            Log.Warn("[Testing] No right entrance found: staying at the left");
            return;
        }

        var spot = best.respawnMarker ? best.respawnMarker.transform.position : best.transform.position + new Vector3(-3f, 0f, 0f);
        hero!.transform.position = new Vector3(spot.x, spot.y, hero.transform.position.z);
        Log.Info($"[Testing] Moved to the right entrance {best.name} at ({spot.x:0.0},{spot.y:0.0})");
    }

    private static bool Act(byte kind, string scene, string gate)
    {
        var gm = GameManager.instance;
        if (!gm || !HeroController.SilentInstance) return false;
        if (kind == KindBench)
        {
            // The game's own return to the last bench (as after loading a save), without a death.
            gm.ReadyForRespawn(false);
            return true;
        }

        if (scene.Length == 0) return false;
        gm.BeginSceneTransition(new GameManager.SceneLoadInfo
        {
            SceneName = scene, EntryGateName = gate, HeroLeaveDirection = LeaveDirection(gate),
            EntryDelay = 0f, Visualization = GameManager.SceneLoadVisualizations.Default,
        });
        return true;
    }

    private static GlobalEnums.GatePosition LeaveDirection(string gate)
    {
        if (gate.StartsWith("left")) return GlobalEnums.GatePosition.right;
        if (gate.StartsWith("right")) return GlobalEnums.GatePosition.left;
        if (gate.StartsWith("top")) return GlobalEnums.GatePosition.bottom;
        if (gate.StartsWith("bot")) return GlobalEnums.GatePosition.top;
        return GlobalEnums.GatePosition.door;
    }
}

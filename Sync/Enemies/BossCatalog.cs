// Boss fight list from Silksong Together's bosses.json (BossRule add-on, MIT, Copyright (c) 2026 Ceplargo,
// https://github.com/Ceplargo/SilksongTogether), as kept by the Silksong Co-op fork (MIT): the boss objects (for HP
// scaling) and FSM phase thresholds (scaled with the boss HP).
namespace MultipleHornetsMod.Sync.Enemies;

internal sealed class BossPhase
{
    public readonly string Object, Fsm, Var;
    public readonly int Value;
    public BossPhase(string obj, string fsm, string var, int value) { Object = obj; Fsm = fsm; Var = var; Value = value; }
}

internal sealed class BossFight
{
    public readonly string Scene, Flag, Object, Fsm, Boss;
    public readonly string[] WaitStates;
    public readonly BossPhase[] Phases;
    public BossFight(string scene, string flag, string obj, string fsm, string waitStates, string boss, params BossPhase[] phases)
    {
        Scene = scene; Flag = flag; Object = obj; Fsm = fsm; WaitStates = waitStates.Split('|'); Boss = boss; Phases = phases;
    }
}

internal static class BossCatalog
{
    /// <summary>How many boss fights of this room have their defeat flag set.</summary>
    public static int DefeatedFlags(string scene)
    {
        var pd = PlayerData.instance;
        if (pd == null) return 0;
        var count = 0;
        foreach (var fight in Fights)
            if (fight.Scene == scene && fight.Flag.Length > 0 && pd.GetBool(fight.Flag)) count++;
        return count;
    }

    // Fights that start through a FSM. BattleScene bosses are covered by the arena check and listed in ArenaBosses.
    public static readonly BossFight[] Fights =
    {
        new BossFight("Memory_Ant_Queen", "defeatedAntQueen", "Hunter Queen Boss", "Control", "BG Dance", "Hunter Queen Boss", new BossPhase("Hunter Queen Boss", "Control", "P3 HP", 524), new BossPhase("Hunter Queen Boss", "Control", "P2 HP", 974)),
        new BossFight("Bone_East_18b", "defeatedAntTrapper", "Boss Scene", "Control", "Wait For Bench Break", "Bone Hunter Trapper", new BossPhase("Bone Hunter Trapper", "Control", "P2 HP", 600), new BossPhase("Bone Hunter Trapper", "Control", "Rage HP", 400)),
        new BossFight("Bone_05", "defeatedBellBeast", "Bone Beast", "Control", "Dormant", "Bone Beast", new BossPhase("Bone Beast", "Control", "P2 HP", 120), new BossPhase("Bone Beast", "Control", "Rage HP", 75)),
        new BossFight("Ant_19", "defeatedBoneFlyerGiant", "Boss Scene", "Control", "Idle", "Bone Flyer Giant", new BossPhase("Bone Flyer Giant", "Control", "P2 HP", 440), new BossPhase("Bone Flyer Giant", "Control", "P3 HP", 247)),
        new BossFight("Bone_East_08", "defeatedBoneFlyerGiantGolemScene", "Bone Flyer Giant", "Control", "Rematch Ready", "Bone Flyer Giant", new BossPhase("Bone Flyer Giant", "Control", "P2 HP", 520), new BossPhase("Bone Flyer Giant", "Control", "P3 HP", 292)),
        new BossFight("Clover_10", "defeatedCloverDancers", "Dancer Control", "Control", "Dormant", "Dancer A|Dancer B"),
        new BossFight("Cog_Dancers", "defeatedCogworkDancers", "Dancer Control", "Control", "Dormant", "Dancer A|Dancer B"),
        new BossFight("Coral_11", "defeatedCoralDrillers", "Boss Scene", "Control", "Ready", "Driller A|Driller B"),
        new BossFight("Memory_Coral_Tower", "defeatedCoralKing", "Coral King", "Control", "Dormant", "Coral King", new BossPhase("Coral King", "Control", "P2 HP", 1237), new BossPhase("Coral King", "Control", "P3 HP", 660)),
        new BossFight("Room_CrowCourt_02", "defeatedCrowCourt", "Battle Start", "Battle Start", "Idle", "Crawfather", new BossPhase("Crawfather", "Control", "P2 HP", 780)),
        new BossFight("Dock_09", "defeatedDockForemen", "Boss Scene", "Control", "Battle Ready", "Dock Guard Slasher|Dock Guard Thrower", new BossPhase("Dock Guard Slasher", "Control", "P2 HP", 647), new BossPhase("Dock Guard Slasher", "Control", "P3 HP", 503), new BossPhase("Dock Guard Slasher", "Control", "P4 HP", 360)),
        new BossFight("Shellwood_11b_Memory", "defeatedFlowerQueen", "Flower Queen Boss", "Control", "Dormant", "Flower Queen Boss", new BossPhase("Flower Queen Boss", "Control", "P2 HP", 874)),
        new BossFight("Coral_39", "defeatedGreyWarrior", "Coral Warrior Grey", "Control", "Sleep", "Coral Warrior Grey"),
        new BossFight("Bone_East_25", "defeatedGuardBoneEast25", "Bone Hunter Throw", "Control", "Rest", "Bone Hunter Throw"),
        new BossFight("Bone_East_12", "defeatedLace1", "Lace Boss1", "Control", "Dormant", "Lace Boss1", new BossPhase("Lace Boss1", "Control", "Rage HP", 125)),
        new BossFight("Song_Tower_01", "defeatedLaceTower", "Lace Boss2 New", "Control", "Start Battle Wait", "Lace Boss2 New", new BossPhase("Lace Boss2 New", "Control", "P3 HP", 320), new BossPhase("Lace Boss2 New", "Control", "P2 HP", 600)),
        new BossFight("Coral_Judge_Arena", "defeatedLastJudge", "Boss Scene", "Control", "Out of Range|Encountered", "Last Judge", new BossPhase("Last Judge", "Control", "HP P2", 540), new BossPhase("Last Judge", "Control", "HP P3", 216)),
        new BossFight("Organ_01", "defeatedPhantom", "Boss Scene", "Control", "Init", "Phantom", new BossPhase("Phantom", "Control", "Dragoon HP", 454), new BossPhase("Phantom", "Control", "Rage HP", 227)),
        new BossFight("Shellwood_22", "defeatedSeth", "Seth", "Control", "Dormant", "Seth", new BossPhase("Seth", "Phase Control", "P2 HP", 888), new BossPhase("Seth", "Phase Control", "P3 HP", 474)),
        new BossFight("Hang_07", "defeatedSongChevalierBoss", "Song Knight", "Control", "Sleeping|Enc Dormant", "Song Knight", new BossPhase("Song Knight", "Control", "P2 HP", 0)),
        new BossFight("Bone_East_08", "defeatedSongGolem", "Boss Scene", "Control", "Meet Ready|Remeet Ready", "SG_head"),
        new BossFight("Shellwood_18", "defeatedSplinterQueen", "Boss Scene", "Battle Control", "Idle|Start Tension", "Splinter Queen", new BossPhase("Splinter Queen", "Control", "P2 HP", 248), new BossPhase("Splinter Queen", "Control", "P3 HP", 124)),
        new BossFight("Library_13", "defeatedTormentedTrobbio", "Tormented Trobbio", "Control", "Wait", "Tormented Trobbio", new BossPhase("Tormented Trobbio", "Control", "P2 HP", 475), new BossPhase("Tormented Trobbio", "Control", "CrossFlash HP", 902)),
        new BossFight("Library_13", "defeatedTrobbio", "Trobbio", "Control", "Wait", "Trobbio", new BossPhase("Trobbio", "Control", "P2 HP", 350)),
        new BossFight("Greymoor_08", "defeatedVampireGnatBoss", "Vampire Gnat Scene", "Control", "Idle", "Vampire Gnat", new BossPhase("Vampire Gnat", "Control", "P2 HP", 389)),
        new BossFight("Clover_19", "defeatedWhiteCloverstag", "Cloverstag White Boss", "Control", "Rest", "Cloverstag White Boss", new BossPhase("Cloverstag White Boss", "Cast Timer", "P2 HP", 215), new BossPhase("Cloverstag White Boss", "Control", "P2 HP", 215)),
        new BossFight("Belltown_08", "defeatedWispPyreEffigy", "Wisp Pyre Effigy", "Summon Control", "Set HP|Dormant", "Wisp Pyre Effigy"),
        new BossFight("Coral_29", "defeatedZapCoreEnemy", "Zap Core Enemy", "Control", "Dormant", "Zap Core Enemy", new BossPhase("Zap Core Enemy", "Control", "P2 HP", 494), new BossPhase("Zap Core Enemy", "Control", "P3 HP", 275)),
        new BossFight("Belltown_Shrine", "spinnerDefeated", "Spinner Boss", "Control", "Dormant", "Spinner Boss", new BossPhase("Spinner Boss", "Control", "P2 HP", 250), new BossPhase("Spinner Boss", "Control", "P3 HP", 150), new BossPhase("Spinner Boss", "Fake Death", "P3 HP", 150)),
        new BossFight("Bone_15", "skullKingDefeated", "Skull King", "Behaviour", "State Check", "Skull King"),
        new BossFight("Bone_15", "skullKingDefeatedBlackThreaded", "Skull King", "Behaviour", "State Check", "Skull King"),
        new BossFight("Ward_02", "wardBossDefeated", "Boss Scene", "Control", "Idle", "Conductor Boss", new BossPhase("Conductor Boss", "Control", "P2 HP", 800), new BossPhase("Conductor Boss", "Control", "P3 HP", 400), new BossPhase("Conductor Boss", "Custom Stun Control", "P2 HP", 750), new BossPhase("Conductor Boss", "Custom Stun Control", "P3 HP", 400)),
        new BossFight("Coral_33", "garmondBlackThreadDefeated", "Garmond Black Threaded Fighter", "Control", "Out of Start Range", "Garmond Black Threaded Fighter"),
        new BossFight("Bonetown", "skullKingKilled", "Skull King", "Behaviour", "Invade Ready", "Skull King"),
        new BossFight("Bay_Cave_10", "defeatedBlueAngel", "Boss Scene", "Intro Sequence", "Unencountered|Encountered", "Blue Angel", new BossPhase("Blue Angel", "Control", "Max HP", 1750), new BossPhase("Blue Angel", "Control", "Double Heatseeker HP", 1662), new BossPhase("Blue Angel", "Control", "P2 HP", 1312), new BossPhase("Blue Angel", "Control", "P3 HP", 875), new BossPhase("Blue Angel", "Control", "P4 HP", 525), new BossPhase("Blue Angel", "Control", "Final Floor HP", 350), new BossPhase("Blue Angel", "Control", "Can Heal HP", 1575)),
        new BossFight("Bay_Island_Basement", "", "Boss Scene", "Control", "Idle", "Head", new BossPhase("Head", "Control", "P2 HP", 475)),
        new BossFight("Bay_Island_Pillars", "defeatedBayGull", "Bay Gull Huge", "Control", "Rest", "Bay Gull Huge", new BossPhase("Bay Gull Huge", "Control", "P2 HP", 800), new BossPhase("Bay Gull Huge", "Control", "P3 HP", 550), new BossPhase("Bay Gull Huge", "Control", "P4 HP", 300)),
        new BossFight("Bay_Treasure_Island", "", "Final Intro NPC", "Control", "Idle", "Bay Pirate Boss", new BossPhase("Bay Pirate Boss", "Control", "P2 HP", 1280), new BossPhase("Bay Pirate Boss", "Control", "P3 HP", 800)),
        new BossFight("Greymoor_05", "defeatedVampireGnatBoss", "Vampire Gnat Boss Scene", "Control", "Idle", "Vampire Gnat", new BossPhase("Vampire Gnat", "Control", "P2 HP", 389)),
    };

    // Scene and boss object of the bosses that start through a BattleScene.
    public static readonly (string Scene, string Boss)[] ArenaBosses =
    {
        ("Slab_16b", "Slab Fly Broodmother"),
        ("Coral_27", "Coral Conch Driller Giant Solo"),
        ("Tut_03", "Mossbone Mother"),
        ("Dust_Chef", "Roachkeeper Chef (1)"),
        ("Shadow_18", "Swamp Shaman"),
    };
}

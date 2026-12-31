using System;
using System.Reflection;
using BepInEx;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;
using MultipleHornetsMod.Game.Players;
using MultipleHornetsMod.Net;
using MultipleHornetsMod.Sync.Enemies;
using MultipleHornetsMod.Sync.World;
using MultipleHornetsMod.UI;
using UnityEngine;

namespace MultipleHornetsMod;

[BepInAutoPlugin(id: "io.github.siroxcw.multiplehornetsmod")]
public partial class MultipleHornetsModPlugin : BaseUnityPlugin
{
    private void Awake()
    {
        Log.Init(Logger);
        SessionLog.Init();
        Watchdog.Start();
        ModConfig.Init(Config);

        PlayerSync.Init();
        AttackEffects.Init();
        HeroEffects.Init();
        MapIcons.Init();
        CloakColors.Init();
        WorldServer.Init();
        WorldSync.Init();
        HitSync.Init();
        BerrySync.Init();
        TriggerSync.Init();
        EffigySync.Init();
        WhitewardCatchUp.Init();
        BattleSync.Init();
        ArenaRescue.Init();
        FightGateServer.Init();
        FightGate.Init();
        CocoonServer.Init();
        Cocoon.Init();
        EntityServer.Init();
        EnemySync.Init();
        DialogueMirror.Init();
        EnemyHpScaling.Init();
        TestingTools.Init();
        HeroSpawnMirror.Init();
        ToolSync.Init();
        SteamBridge.Init();
        LogSharing.Init();

        Patching.PatchAll(Id);

        // A dedicated object keeps the mod running independently of the BepInEx manager object.
        var runner = new GameObject("Multiple Hornets");
        DontDestroyOnLoad(runner);
        runner.AddComponent<Runner>();
        runner.AddComponent<Overlay>();

        // All builds share one version number, the commit in this one tells whose log came from which build.
        var build = typeof(MultipleHornetsModPlugin).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Logger.LogInfo($"Multiple Hornets {Version} (build {build}, protocol {Protocol.Version}) loaded. Detailed log: {SessionLog.FilePath}");
    }
}

/// <summary>Drives networking and all sync modules once per frame.</summary>
internal sealed class Runner : MonoBehaviour
{
    private void Update()
    {
        try
        {
            Diagnostics.Update();
            GameState.Refresh();
            Session.Update();

            // Carries the connection over Steam, so before everything that can fail: an error below cut players off.
            SteamBridge.Update();
            PlayerSync.Update();
            ToolSync.Update();
            MapIcons.Update();
            CloakColors.Update();
            WorldSync.Update();
            WorldServer.Current?.Update();
            BerrySync.Update();
            LavaChallenge.Update();
            TriggerSync.Update();
            BattleSync.Update();
            FightGate.Update();
            Cocoon.Update();
            EnemySync.Update();
            ArenaRescue.Update();
            DialogueMirror.Update();
            Unstuck.Update();
            HeroSpawnMirror.Update();
            LogSharing.Update();
        }
        catch (Exception e)
        {
            Log.Exception("Runner.Update", e);
        }
    }

    private void LateUpdate()
    {
        try
        {
            PlayerSync.LateUpdate();
            EnemySync.LateUpdate();
            ToolSync.LateUpdate();
        }
        catch (Exception e)
        {
            Log.Exception("Runner.LateUpdate", e);
        }
    }

    private void OnApplicationQuit() => Session.Leave();
}

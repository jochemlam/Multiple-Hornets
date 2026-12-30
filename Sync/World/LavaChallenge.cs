using System.Reflection;
using HarmonyLib;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;
using UnityEngine;

namespace MultipleHornetsMod.Sync.World;

/// <summary>
/// The shaft at the far right of the Far Fields. Blowing up its floor starts a battle above the lava, and after that
/// the lava chases the hero all the way up. The floor and the end of the battle are shared, so it starts for everybody
/// at once. The climb is personal: every game has its own lava, platforms and enemies (see ParkourEnemies), and whoever
/// dies there really dies, a cocoon would be under the lava before anybody could hit it.
/// </summary>
internal static class LavaChallenge
{
    public const string Scene = "Bone_East_LavaChallenge";
    public const string FloorName = "explode_floor_battle";
    public const string FloorStrike = "Strike";
    public const string BattleName = "Battle Scene";
    public const string RiseStart = "Lava Start";

    /// <summary>Just below the roof that closes the arena during the battle.</summary>
    private const float ArenaTop = 19f;

    /// <summary>Measured from the object that rises: where the lava starts, and a bit below where it ends.</summary>
    private const float SurfaceOffset = -1.3f;
    private const float BelowLavaOffset = -8f;

    private const float RescueInterval = 3f;
    private const float BattleCheckInterval = 1f;

    /// <summary>The platform the game raises for a hero who fell into the lava, the only ground here that is sure to come.</summary>
    private static readonly Vector2 PlatformTop = new(14.73f, 2.1f);

    /// <summary>By name: the game update of December 2026 gave it another parameter, a direct call does not exist there.</summary>
    private static readonly MethodInfo? TakeDamage = AccessTools.Method(typeof(HeroController), nameof(HeroController.TakeDamage));

    private static BattleScene? _battle;
    private static PlayMakerFSM? _floor;
    private static PlayMakerFSM? _rise;
    private static PlayMakerFSM? _platform;
    private static PlayMakerFSM? _door;
    private static Vector2? _followed;
    private static float _nextRescue;
    private static float _nextBattleCheck;

    public static bool IsHere => GameState.CurrentScene == Scene;

    /// <summary>From the last kill of the battle until the lava stopped, in our own game.</summary>
    public static bool IsRising => IsHere && _battle && _battle!.completed && _rise && !HasRisen;

    /// <summary>Where the teammate stood who blew up the floor for us, null if we did it.</summary>
    public static Vector2? FollowedAt => IsHere ? _followed : null;

    private static bool HasRisen => _rise!.ActiveStateName is "End" or "Reset Camlocks" or "Already Completed";

    private static bool IsFloorGone => _floor && _floor!.ActiveStateName == "Explode";

    public static void Update()
    {
        if (!IsHere)
        {
            _battle = null;
            _floor = _rise = _platform = _door = null;
            _followed = null;
            return;
        }

        if (!_battle || !_floor || !_rise || !_platform || !_door) FindObjects();
        if (!_floor || !_rise) return;

        // A teammate finished it while we were back at the start of the room. Nothing opens the door for us otherwise.
        if (_door && _door!.ActiveStateName == "Close" && _floor!.ActiveStateName == "Idle" && PlayerData.instance.completedLavaChallenge)
            EventRegister.SendEvent("LAVA CHALLENGE COMPLETE");

        EndWonBattle();
        RescueFromBelow();
    }

    /// <summary>Whether our hero is in the arena, and not still on the way down to it.</summary>
    public static bool IsInArena(Vector2 position) => position.y < ArenaTop;

    public static bool IsUnderLava(Vector2 ground) => IsHere && _rise && ground.y < _rise!.transform.position.y + SurfaceOffset;

    /// <summary>The battle has no other ground than platforms that sink, and the bottom of the shaft far below the lava.</summary>
    public static bool TryGetArenaGround(Vector2 position, out Vector2 ground)
    {
        ground = PlatformTop;
        return IsHere && _rise && IsFloorGone && !HasRisen && IsInArena(position);
    }

    /// <summary>Raises that platform the way the game does it for a hero who fell, long enough to jump off again.</summary>
    public static void RaisePlatform()
    {
        if (_platform) _platform!.SetState("Appear");
    }

    public static void OnFloorFollowed(Vector2 position) => _followed = position;

    /// <summary>A teammate's battle runs. Ours has to start with the floor too, without that the lava never comes and the door stays shut.</summary>
    public static bool FollowBattle(Vector2 position)
    {
        if (!IsHere || !_floor || _floor!.ActiveStateName != "Idle") return false;

        TriggerSync.Follow(_floor.gameObject, _floor.FsmName, FloorStrike, position);
        return true;
    }

    /// <summary>The lava starts for a teammate. An enemy that is left over here must not hold ours back.</summary>
    public static void FollowRise()
    {
        if (!_battle || !_battle!.started || _battle.completed) return;

        Log.Debug("The battle above the lava is over for a teammate, ending ours");
        _battle.DoEndBattle();
    }

    /// <summary>
    /// Somebody who comes back while a teammate is still in the room finds the enemies of the battle dead before it
    /// starts, and the waves only count who dies during it.
    /// </summary>
    private static void EndWonBattle()
    {
        if (!_battle || !_battle!.started || _battle.completed || Time.unscaledTime < _nextBattleCheck) return;

        _nextBattleCheck = Time.unscaledTime + BattleCheckInterval;
        foreach (var wave in _battle.waves)
        {
            foreach (var health in wave.GetComponentsInChildren<HealthManager>(true))
            {
                if (!health.isDead) return;
            }
        }

        Log.Debug("Every enemy above the lava is dead, ending the battle");
        _battle.DoEndBattle();
    }

    /// <summary>
    /// The mod protects a hero who was just freed, also from the lava, which then lets it through to the bottom of the
    /// shaft with no way back. Taking the hit there after all brings it back up like any other fall.
    /// </summary>
    private static void RescueFromBelow()
    {
        if (!IsFloorGone || HasRisen || Cocoon.IsProtected || Time.unscaledTime < _nextRescue) return;

        var hero = HeroController.SilentInstance;
        if (!hero || hero!.transform.position.y > _rise!.transform.position.y + BelowLavaOffset) return;

        var state = hero.cState;
        if (state.dead || state.hazardDeath || state.hazardRespawning || state.transitioning) return;

        _nextRescue = Time.unscaledTime + RescueInterval;
        Log.Debug($"Hero is under the lava at {(Vector2)hero.transform.position}, bringing it back");
        if (TakeDamage == null) return;

        // What is left out is passed as its default.
        var arguments = new object?[TakeDamage.GetParameters().Length];
        arguments[0] = _rise.gameObject;
        arguments[1] = GlobalEnums.CollisionSide.other;
        arguments[2] = 1;
        arguments[3] = GlobalEnums.HazardType.LAVA;
        TakeDamage.Invoke(hero, arguments);
    }

    private static void FindObjects()
    {
        var battle = ScenePaths.Find($"{Scene}:{BattleName}#0");
        _battle = battle ? battle!.GetComponent<BattleScene>() : null;
        _floor = FindFsm($"{FloorName}#0", "Control");
        _rise = FindFsm($"{BattleName}#0/Rising Lava#0", "Rise Control");
        _platform = FindFsm($"{BattleName}#0/lava_crumble_plat respawn#0", "Control");
        _door = FindFsm("entrance_door#0", "FSM");
    }

    private static PlayMakerFSM? FindFsm(string path, string name)
    {
        var target = ScenePaths.Find($"{Scene}:{path}");
        if (!target) return null;

        foreach (var fsm in target!.GetComponents<PlayMakerFSM>())
        {
            if (fsm.FsmName == name) return fsm;
        }

        return null;
    }
}

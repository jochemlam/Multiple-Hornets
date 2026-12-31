using System.Collections.Generic;
using System.Linq;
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
/// An arena with waves opens once every enemy is dead, so one enemy that nobody can reach, or that only one game counted,
/// locks the players in for good. Whatever the cause is, three rules get every such arena going again:
/// an enemy nobody can get to comes back next to a player, an enemy that stays dead in one game dies in the others too,
/// and a game that is left behind a wave with nothing to fight goes on to the next one.
/// </summary>
internal static class ArenaRescue
{
    private const float CheckInterval = 1f;
    private const float StatusInterval = 2f;

    /// <summary>Everything normal is long over by then: a death on its way, the pause before a wave, an entrance.</summary>
    private const float DisagreementPatience = 8f;

    /// <summary>The longest normal entrance in the logs of real fights keeps an enemy out of reach for about 6 seconds.</summary>
    private const float HiddenPatience = 8f;

    /// <summary>Bosses leave the stage for a while by themselves.</summary>
    private const float HiddenBossPatience = 30f;

    /// <summary>In plain sight but nobody hits it and it hits nobody, like an enemy hanging too high.</summary>
    private const float UntouchedPatience = 45f;

    private const float ContactWindow = 2f;
    private const float AboveHero = 4f;
    private const float Headroom = 1.5f;
    private const string WaveStartEvent = "BATTLE START";
    private const int TerrainMask = 1 << (int)GlobalEnums.PhysLayers.TERRAIN;

    /// <summary>Since when a teammate reports an enemy dead that lives here.</summary>
    private static readonly Dictionary<(ushort Player, uint Id), float> DeadElsewhere = new();

    private static BattleScene? _battle;
    private static int _wave;
    private static int _health;
    private static float _hidden;
    private static float _untouched;
    private static float _behindSince = -1f;
    private static float _checkTimer;
    private static float _statusTimer;

    public static void Init()
    {
        Session.RegisterHandler(Msg.ArenaStatus, OnArenaStatus);
        Session.Disconnected += Reset;
    }

    public static void Update()
    {
        if (!Session.IsConnected || Time.timeScale <= 0f) return;

        _checkTimer += Time.unscaledDeltaTime;
        if (_checkTimer < CheckInterval) return;

        // A game that hung for a while did not see the fight stand still.
        var passed = Mathf.Min(_checkTimer, CheckInterval * 2f);
        _checkTimer = 0f;

        var battle = BattleSync.CurrentBattle;
        if (battle != _battle || (battle && battle!.currentWave != _wave))
        {
            Reset();
            _battle = battle;
            _wave = battle ? battle!.currentWave : 0;
        }

        if (!battle) return;

        CheckStandstill(battle!, passed);

        _statusTimer += passed;
        if (_statusTimer < StatusInterval) return;
        _statusTimer = 0f;
        SendStatus(battle!);
    }

    private static void Reset()
    {
        DeadElsewhere.Clear();
        _battle = null;
        _hidden = 0f;
        _untouched = 0f;
        _behindSince = -1f;
    }

    /// <summary>The enemies this battle waits for right now, those of later waves are still behind the scenes.</summary>
    private static List<Entity> Fighting(BattleScene battle) =>
        EnemySync.All.Where(entity => entity.IsValid && !entity.Health.isDead && BelongsTo(entity, battle)).ToList();

    private static bool BelongsTo(Entity entity, BattleScene battle)
    {
        // Spawned during the fight and only told which battle it is part of.
        if (!entity.Wave) return entity.IsValid && entity.Health.battleScene == battle.gameObject;

        var wave = battle.waves.IndexOf(entity.Wave);
        return wave >= 0 && wave <= battle.currentWave;
    }

    // ---- Nobody can get to it ---------------------------------------------------------------------------------

    /// <summary>
    /// Only when the whole fight stands still. As long as one enemy can be fought, one that stays away may well be
    /// waiting for its turn.
    /// </summary>
    private static void CheckStandstill(BattleScene battle, float passed)
    {
        var enemies = Fighting(battle);
        var heroes = StandingHeroes(battle);
        var now = Time.realtimeSinceStartup;

        // The hits of teammates on enemies that are not ours only show in their health.
        var health = enemies.Sum(e => e.Health.hp);
        var hurt = health != _health;
        _health = health;
        if (enemies.Count == 0 || heroes.Count == 0 || hurt ||
            enemies.Any(e => now - Mathf.Max(e.LastLocalEngage, e.LastRemoteHitTime) < ContactWindow))
        {
            _hidden = 0f;
            _untouched = 0f;
            return;
        }

        // Counting down instead of starting over: an enemy above the ceiling can pass a hole in it.
        var patience = enemies.Any(e => e.IsBossLike) ? HiddenBossPatience : HiddenPatience;
        _hidden = Mathf.Clamp(_hidden + (enemies.Any(e => IsWithinReach(e, heroes)) ? -passed : passed), 0f, patience);
        _untouched += passed;
        if (_hidden < patience && _untouched < UntouchedPatience) return;

        // Every game keeps watch, but only the owner can move an enemy. Whoever does not own one lets the clock run on.
        var owned = enemies.Where(e => !e.IsPuppet).ToList();
        if (owned.Count == 0) return;

        foreach (var entity in owned) BringBack(entity, heroes);
        _hidden = 0f;
        _untouched = 0f;
    }

    private static List<Vector2> StandingHeroes(BattleScene battle)
    {
        var heroes = new List<Vector2>();
        var hero = HeroController.SilentInstance;
        if (hero && !hero!.cState.dead && !Cocoon.IsDown && BattleSync.MayLock(battle)) heroes.Add(hero.transform.position);

        foreach (var remote in PlayerSync.RemotePlayers)
        {
            if (remote && remote.HasPosition && !Cocoon.IsPlayerDown(remote.PlayerId)) heroes.Add(remote.transform.position);
        }

        return heroes;
    }

    private static bool IsWithinReach(Entity entity, List<Vector2> heroes)
    {
        if (!entity.GameObject.activeInHierarchy) return false;

        // Without its collider nothing can hit it, wherever it is.
        var collider = entity.Health.GetComponent<Collider2D>();
        if (collider && !collider.enabled) return false;

        Vector2 position = entity.Transform.position;
        return heroes.Any(hero => !Physics2D.Linecast(hero, position, TerrainMask));
    }

    private static void BringBack(Entity entity, List<Vector2> heroes)
    {
        Vector2 from = entity.Transform.position;
        var hero = heroes.OrderBy(position => (position - from).sqrMagnitude).First();
        var ceiling = Physics2D.Raycast(hero, Vector2.up, AboveHero + Headroom, TerrainMask);
        var height = ceiling ? Mathf.Max(0f, ceiling.distance - Headroom) : AboveHero;
        var to = hero + Vector2.up * height;

        Log.Info($"Arena stands still, {entity.Name} comes back from {from} to {to} " +
                 $"in {string.Join(",", entity.Fsms.Select(binding => binding.Fsm.ActiveStateName))}");
        entity.MoveTo(to);

        // One that missed the start of its wave still waits for this, all others ignore it.
        FSMUtility.SendEventToGameObject(entity.GameObject, WaveStartEvent);
    }

    // ---- The games do not agree -------------------------------------------------------------------------------

    private static void SendStatus(BattleScene battle)
    {
        var scene = GameState.CurrentScene;
        if (!Session.Players.Values.Any(player => player.Scene == scene)) return;
        if (!ScenePaths.TryGetPath(battle.gameObject, out var path)) return;

        // Died and not just marked dead by a script. One that gets up again by itself is none of our business.
        var dead = EnemySync.All.Where(entity => entity.Died && entity.Wave && battle.waves.Contains(entity.Wave!) &&
                                                 (!entity.IsValid || (entity.Health.isDead && !entity.Health.deathReset))).ToList();

        var writer = GameClient.Begin(Msg.ArenaStatus);
        writer.Put(path);
        writer.Put(battle.currentWave);
        writer.Put((ushort)dead.Count);
        foreach (var entity in dead) writer.Put(entity.Id);
        Session.Client?.Send(writer, Protocol.ChannelEntity, DeliveryMethod.ReliableOrdered);
    }

    private static void OnArenaStatus(NetDataReader reader)
    {
        var player = reader.GetUShort();
        var path = reader.GetSafeString(1024);
        var wave = reader.GetInt();
        var dead = new HashSet<uint>();
        for (var count = reader.GetUShort(); count > 0; count--) dead.Add(reader.GetUInt());

        var battle = BattleSync.CurrentBattle;
        if (!battle || battle != _battle || battle!.currentWave != _wave) return;
        if (!ScenePaths.TryGetPath(battle.gameObject, out var ours) || ours != path) return;

        // A teammate who is still in an earlier wave has not seen yet who gets up again for this one.
        if (wave < battle.currentWave) return;

        var now = Time.realtimeSinceStartup;
        var enemies = Fighting(battle);
        foreach (var entity in enemies)
        {
            var key = (player, entity.Id);
            if (!dead.Contains(entity.Id)) DeadElsewhere.Remove(key);
            else if (!DeadElsewhere.TryGetValue(key, out var since)) DeadElsewhere[key] = now;
            else if (now - since > DisagreementPatience)
            {
                DeadElsewhere.Remove(key);
                Log.Info($"Arena: {entity.Name} died for player {player} and still lives here, it dies here too");
                if (entity.IsPuppet) entity.ApplyDeath(null, AttackTypes.Generic);
                else entity.RemoveDead();
            }
        }

        if (wave == battle.currentWave || HasLivingEnemy(battle, enemies))
        {
            _behindSince = -1f;
            return;
        }

        if (_behindSince < 0f) _behindSince = now;
        if (now - _behindSince <= DisagreementPatience) return;

        Log.Info($"Arena {battle.name} hangs in wave {battle.currentWave} with nobody left, player {player} is in wave {wave}: on to the next");
        _behindSince = -1f;
        battle.currentEnemies = 0;
        battle.WaveEnd();
    }

    /// <summary>Includes the enemies that are not shared and run in this game only.</summary>
    private static bool HasLivingEnemy(BattleScene battle, List<Entity> shared) =>
        shared.Count > 0 || battle.waves.Take(battle.currentWave + 1).Any(wave => wave &&
            wave.GetComponentsInChildren<HealthManager>().Any(health => !health.isDead));
}

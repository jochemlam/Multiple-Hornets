using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game.Players;
using MultipleHornetsMod.Net;
using UnityEngine;

namespace MultipleHornetsMod.Sync.Enemies;

/// <summary>One PlayMaker FSM of an enemy, addressed on the network by its index within the enemy.</summary>
internal sealed class FsmBinding
{
    private readonly Dictionary<FsmState, int> _stateIndices = new();

    public FsmBinding(Entity entity, int index, PlayMakerFSM component)
    {
        Entity = entity;
        Index = index;
        Component = component;
        Fsm = component.Fsm;

        var states = Fsm.States ?? System.Array.Empty<FsmState>();
        for (var i = 0; i < states.Length; i++) _stateIndices[states[i]] = i;
    }

    public Entity Entity { get; }
    public int Index { get; }
    public PlayMakerFSM Component { get; }
    public Fsm Fsm { get; }

    /// <summary>Where the attack lands, when the FSM picks that itself around its own hero or at random.</summary>
    public FsmFloat[] Aims { get; set; } = System.Array.Empty<FsmFloat>();

    /// <summary>State the owner is in, applied as soon as this FSM is running.</summary>
    public int DesiredState { get; set; } = -1;

    /// <summary>What the owner's FSM remembers (phase, counters), applied together with <see cref="DesiredState"/>.</summary>
    public float[] DesiredMemory { get; set; } = System.Array.Empty<float>();

    public float[] ReadMemory()
    {
        var variables = Fsm.Variables;
        return variables.BoolVariables.Select(v => v.Value ? 1f : 0f)
            .Concat(variables.IntVariables.Select(v => (float)v.Value))
            .Concat(variables.FloatVariables.Select(v => v.Value)).ToArray();
    }

    public void ApplyMemory()
    {
        var memory = DesiredMemory;
        if (memory.Length == 0) return;

        DesiredMemory = System.Array.Empty<float>();
        var variables = Fsm.Variables;
        if (memory.Length != variables.BoolVariables.Length + variables.IntVariables.Length + variables.FloatVariables.Length) return;

        var next = 0;
        foreach (var variable in variables.BoolVariables) variable.Value = memory[next++] > 0f;
        foreach (var variable in variables.IntVariables) variable.Value = (int)memory[next++];
        foreach (var variable in variables.FloatVariables) variable.Value = memory[next++];
    }

    public bool IsRunning => Component && Component.enabled && Component.gameObject.activeInHierarchy && Fsm.Started &&
                             Fsm.ActiveState != null;

    /// <summary>The frame this FSM entered its first state.</summary>
    public int StartFrame { get; set; } = -1000;

    /// <summary>
    /// Setup often waits a frame before it runs, and it is what makes an enemy hidden, untouchable and able to die.
    /// A puppet has to get through it too, the owner's state only takes over after that.
    /// </summary>
    public bool IsStartingUp => Time.frameCount - StartFrame <= StartupFrames;

    /// <summary>The longest wait before setup is two frames, in all enemies of the game.</summary>
    private const int StartupFrames = 3;

    public int IndexOf(FsmState state) => state != null && _stateIndices.TryGetValue(state, out var index) ? index : -1;

    public int ActiveStateIndex => IndexOf(Fsm.ActiveState);

    /// <summary>
    /// The state in which this puppet wanted to move on by itself, and since when. The owner's copy does the same
    /// moments later if both see the same world. If it does not, something only we have caused it, usually our hero
    /// being somewhere the owner's hero is not.
    /// </summary>
    public FsmState? OwnDecisionState { get; set; }

    /// <summary>States a dead puppet went through, it plays out its death by itself.</summary>
    public HashSet<FsmState> PlayedAfterDeath { get; } = new();

    public float OwnDecisionTime { get; set; }
    public int OwnDecisionCount { get; set; }
    public float LastOwnDecision { get; set; } = -100f;

    /// <summary>The running state that moves the enemy by a fixed distance, and where it was when that began.</summary>
    private FsmState? _entrance;
    private Vector3 _entranceFrom;

    public bool IsEntering => _entrance != null && IsRunning && Fsm.ActiveState == _entrance && _entrance.StateTime < EntranceTime;

    /// <summary>The longest an enemy is kept from changing hands, in case such a state never ends.</summary>
    private const float EntranceTime = 3f;

    public void RememberEntrance(FsmState state, bool restarted)
    {
        if (restarted && state == _entrance) return;

        _entrance = state.Actions.Any(MovesByDistance) ? state : null;
        _entranceFrom = Entity.Transform.position;
    }

    /// <summary>
    /// Flying in is "10 up, then 10 down". Started over halfway, by whoever takes the enemy over, it ended that much too
    /// high: above the ceiling of the arena in the Slab, which then waited for it for good.
    /// </summary>
    public void ReturnToEntrance()
    {
        if (_entrance == null || Fsm.ActiveState != _entrance) return;

        Entity.Transform.position = _entranceFrom;
        if (Entity.Body) Entity.Body!.position = _entranceFrom;
    }

    private bool MovesByDistance(FsmStateAction action)
    {
        var moved = action switch
        {
            AnimatePositionBy move => move.gameObject,
            iTweenMoveBy move => move.gameObject,
            _ => null,
        };

        return moved != null && action.Enabled && Fsm.GetOwnerDefaultTarget(moved) == Entity.Transform.gameObject;
    }

    /// <summary>The last event a puppet refused that came from outside this FSM (a sensor, trigger or hit).</summary>
    public FsmEvent? BlockedEvent { get; set; }

    public float BlockedEventTime { get; set; } = -100f;
}

/// <summary>State of an enemy as sent to players that just entered the room.</summary>
internal struct EntitySnapshot
{
    public bool Dead;
    public Vector2 Position;
    public float ScaleX;
    public float Rotation;
    public float RotationY;
    public bool FlipX;
    public int Hp;
    public short[] States;
    public string[] Clips;

    /// <summary>Per FSM what a boss remembers, empty for other enemies.</summary>
    public float[][] Memories;

    public static EntitySnapshot Read(NetDataReader reader)
    {
        var snapshot = new EntitySnapshot
        {
            Dead = reader.GetBool(),
            Position = new Vector2(reader.GetFloat(), reader.GetFloat()),
            ScaleX = reader.GetFloat(),
            Rotation = reader.GetFloat(),
            RotationY = reader.GetFloat(),
            FlipX = reader.GetBool(),
            Hp = reader.GetInt(),
        };

        var count = reader.GetByte();
        snapshot.States = new short[count];
        for (var i = 0; i < count; i++) snapshot.States[i] = reader.GetShort();

        var clips = reader.GetByte();
        snapshot.Clips = new string[clips];
        for (var i = 0; i < clips; i++) snapshot.Clips[i] = reader.GetSafeString(128);

        snapshot.Memories = new float[reader.GetByte()][];
        for (var i = 0; i < snapshot.Memories.Length; i++) snapshot.Memories[i] = reader.GetFloatArray();
        return snapshot;
    }
}

/// <summary>
/// A synced enemy. Owned enemies run normally and report what they do; puppets keep running their FSM actions
/// (animations, hitboxes, projectiles, sounds) but cannot decide anything themselves: every state change comes
/// from the owner, and position, health and death are taken from the owner too.
/// </summary>
internal sealed class Entity
{
    /// <summary>The boss of the Exhaust Organ.</summary>
    public const string PhantomName = "Phantom";

    private const int MaxDeathAttempts = 3;
    private const float DeathCleanupTime = 2f;
    private const float DeathCleanupTimeNoEffects = 15f;
    private const string MultiHitVariable = "Hero Event";
    private const string CatchingHeroVariable = "Catching Hero";
    private const string HeroDeadEvent = "HORNET DEAD";
    private const string HeroDefeatedEvent = "HORNET DEFEATED";
    private const string HeroDeathEvent = "HORNET DEATH";
    private const string HeroDeadVariable = "Hornet Dead";

    /// <summary>
    /// Bosses built from parts: the health sits on one part (Fourth Chorus: the head, deep in the skeleton), while the
    /// object above it decides the attacks and moves everything. That object is what has to follow the owner.
    /// </summary>
    private static readonly HashSet<string> BodyObjects = new() { "song_golem", "Blue Whale Boss" };

    /// <summary>
    /// Their death only counts from a late state on, which a puppet that came in later never saw. The owner reports a
    /// death once it really happened, so there is nothing left to wait for.
    /// </summary>
    private static readonly HashSet<string> LateDeaths = new() { "Blue Angel" };

    /// <summary>What a beaten boss leaves for every player to use, although it hangs below the boss.</summary>
    private const string PersonalRewardBoss = "Bay Pirate Boss", PersonalReward = "Crest Get Shrine";

    private readonly SnapshotInterpolator _interpolator = new();
    private RigidbodyType2D _storedBodyType;
    private bool _bodyStored;
    private bool _hasRemoteTransform;
    private float _remoteScaleX = 1f;
    private float _remoteRotation;
    private float _remoteRotationY;
    private bool _remoteFlipX;
    private readonly IHitEffectReciever? _hitEffects;
    private readonly List<MonoBehaviour> _enabledMovers = new();
    private float _deathAppliedAt = -1f;
    private bool _wasDead;

    /// <summary>The health its owner reported last.</summary>
    private int? _ownerHp;

    /// <summary>The game's own death ran, which is what an arena counts. A script can also just mark an enemy dead.</summary>
    public bool Died { get; set; }

    private int _deathAttempts;

    /// <summary>When a reported death was refused because this puppet still waited for a death sequence of its own.</summary>
    private float _refusedAt = -1f;

    private Entity(uint id, HealthManager health)
    {
        Id = id;
        Health = health;
        GameObject = health.gameObject;
        Name = GameObject.name;
        _fullHp = health.hp;
        Transform = FindBody(health);
        Wave = health.GetComponentInParent<BattleWave>(true);
        Body = Transform.GetComponent<Rigidbody2D>();
        Sprite = Transform.GetComponent<tk2dBaseSprite>();
        Renderer2D = Sprite ? null : Transform.GetComponent<SpriteRenderer>();
        _hitEffects = health.GetComponent<IHitEffectReciever>();

        // These move and animate an enemy by themselves, which on a puppet fights what the owner does.
        Movers.AddRange(health.GetComponents<Crawler>());
        Movers.AddRange(health.GetComponents<Walker>());
        Movers.AddRange(health.GetComponents<WalkerV2>());
        Movers.AddRange(health.GetComponents<Climber>());

        foreach (var animator in Transform.GetComponentsInChildren<tk2dSpriteAnimator>(true))
        {
            // Effects parented to the enemy at runtime differ between games, and nested enemies sync themselves.
            if (animator.name.Contains("(Clone)") || BelongsToOtherEnemy(animator, health)) continue;
            if (IsPartOfCorpse(health, animator.transform) || IsPersonalReward(health, animator.transform)) continue;
            Animators.Add(animator);
        }
    }

    public uint Id { get; }
    public string Name { get; }
    public HealthManager Health { get; }
    public GameObject GameObject { get; }
    public Transform Transform { get; }
    public Rigidbody2D? Body { get; }

    /// <summary>The wave of an arena it is part of, looked up before anything in the fight can move it elsewhere.</summary>
    public BattleWave? Wave { get; }
    public tk2dBaseSprite? Sprite { get; }

    /// <summary>Newer enemies draw with a SpriteRenderer instead of tk2d and face by its flipX.</summary>
    public SpriteRenderer? Renderer2D { get; }

    /// <summary>
    /// Which way the enemy faces, whatever it uses: the scale is sent separately, this is the sprite's flip. Some
    /// enemies also face by turning 180 degrees around Y (sent as RotationY). Clockwork knights (Song Automaton)
    /// faced the wrong way for whoever did not own them.
    /// </summary>
    public bool Flipped => Sprite ? Sprite!.FlipX : Renderer2D && Renderer2D!.flipX;
    public List<tk2dSpriteAnimator> Animators { get; } = new();
    public List<MonoBehaviour> Movers { get; } = new();
    public List<FsmBinding> Fsms { get; } = new();
    public bool IsBossLike { get; private set; }
    public bool IsPuppet { get; private set; }

    public bool IsValid => GameObject && Health;

    private const string CrowRoost = "Battle Roost", CrowCall = "CROW CALL";
    private const float CrowPatience = 5f;
    private readonly int _fullHp;

    /// <summary>
    /// Crow Court: a crow on its perch waits for one call. If that call came while the crow changed hands it sat there for
    /// good, and the court never went on. Only one that was hit already, the others may still have to wait their turn.
    /// </summary>
    public void WakeForgottenCrow()
    {
        if (!Name.StartsWith("Crow") || Health.hp >= _fullHp) return;

        foreach (var binding in Fsms)
        {
            if (!binding.IsRunning || binding.Fsm.ActiveStateName != CrowRoost || binding.Fsm.ActiveState.StateTime < CrowPatience) continue;

            Log.Debug($"Enemy {Name} missed its call");
            binding.Fsm.Event(CrowCall);
        }
    }

    private const string ArenaEnemyVariable = "Battler", FallState = "Hop Fall", DiveState = "Splash In";
    private const float FallPatience = 4f;
    private static readonly HashSet<string> EntranceStates = new() { "Water Exit", "Water Exit Low", "Water Exit Q", "Fly In" };

    /// <summary>
    /// The enemies of Bilewater jump out of the water or fly in without touching walls. A new owner starts that state over
    /// from where they are, so a second jump took one through the ceiling and its arena waited for it for good.
    /// </summary>
    public bool IsEntering
    {
        get
        {
            if (Fsms.Any(binding => binding.IsEntering)) return true;
            if (!Name.StartsWith("Swamp M")) return false;

            foreach (var binding in Fsms)
            {
                if (binding.IsRunning && EntranceStates.Contains(binding.Fsm.ActiveStateName)) return true;
            }

            return false;
        }
    }

    /// <summary>
    /// An owner who goes down or leaves still hands over in the middle of a jump. Whoever keeps falling lies on top of the
    /// ceiling: diving is how it gets back to the water, and it comes up again from there.
    /// </summary>
    public void ReturnToWater()
    {
        if (!Name.StartsWith("Swamp Muckman")) return;

        foreach (var binding in Fsms)
        {
            if (!binding.IsRunning || binding.Fsm.ActiveStateName != FallState || binding.Fsm.ActiveState.StateTime < FallPatience) continue;
            if (binding.Fsm.Variables.FindFsmBool(ArenaEnemyVariable) is not { Value: true }) continue;

            var dive = binding.Fsm.GetState(DiveState);
            if (dive == null) continue;

            Log.Debug($"Enemy {Name} is stuck at {(Vector2)Transform.position}, back to the water");
            EnemySync.ForceSwitchState(binding.Fsm, dive);
        }
    }

    /// <summary>The owner reported this enemy dead while it could not die here yet (e.g. it was inactive).</summary>
    public bool PendingDeath { get; set; }

    /// <summary>The enemy was dead before we got here and is kept out of the room.</summary>
    public bool RemovedDead { get; private set; }

    /// <summary>Last time the local hero hit this enemy or was hit by it.</summary>
    public float LastLocalEngage { get; set; } = -100f;

    public float LastOwnerChange { get; set; } = -100f;

    /// <summary>Last time anything arrived from the owner, used to detect enemies the owner does not know.</summary>
    public float LastRemoteUpdate { get; set; }

    public ushort LastRemoteHitter { get; set; }
    public float LastRemoteHitTime { get; set; } = -100f;

    // Owner side bookkeeping of what was sent last.
    public int LastSentHp { get; set; } = int.MinValue;
    public bool ForceHpSend { get; set; }
    public Vector2 LastSentPosition { get; set; }
    public float LastSentScaleX { get; set; }
    public float LastSentRotation { get; set; }
    public float LastSentRotationY { get; set; }
    public float LastTransformSend { get; set; } = -100f;
    public bool Moving { get; set; }
    public bool LastSentFlipX { get; set; }
    public float LastAnimSync { get; set; }

    public static Entity Create(uint id, HealthManager health, string path)
    {
        var entity = new Entity(id, health);

        foreach (var fsm in entity.Transform.GetComponentsInChildren<PlayMakerFSM>(true))
        {
            // FSMs below a nested enemy belong to that enemy.
            if (BelongsToOtherEnemy(fsm, health) || fsm.Fsm == null) continue;
            if (IsPartOfCorpse(health, fsm.transform) || IsPersonalReward(health, fsm.transform) || IsMultiHit(fsm)) continue;
            entity.Fsms.Add(new FsmBinding(entity, entity.Fsms.Count, fsm));
        }

        // His needle flies along this angle and his fog rises at this spot. Every game aimed at its own hero, so the
        // needle went one way for the other player and the boss dashed after it another way.
        if (entity.Name == PhantomName)
        {
            foreach (var binding in entity.Fsms)
            {
                var variables = binding.Component.FsmVariables;
                if (binding.Fsm.Name == "Control") binding.Aims = new[] { variables.FindFsmFloat("Angle"), variables.FindFsmFloat("Tele X") };
            }
        }

        if (entity.Name == "Conductor Boss") entity.AddSpears();
        if (entity.Name == "Blue Angel") entity.AddPlatformControl();

        var lowerPath = path.ToLowerInvariant();
        // The HP of the game, before the co-op HP scaling: scaled-up normal enemies are no bosses (they kept a fight
        // "running" after Sister Splinter died).
        var baseHp = health.hp / EnemyHpScaling.AppliedMultiplier(health);
        entity.IsBossLike = baseHp >= 100 || health.bigEnemyDeath || lowerPath.Contains("boss");
        entity.LastRemoteUpdate = Time.realtimeSinceStartup;
        return entity;
    }

    /// <summary>
    /// The Unravelled's spears lie next to the boss in the room. Every game picked its own spear and aimed it at its own
    /// hero, so both players saw other spears burst out of the floor. As part of the boss they follow its owner too.
    /// </summary>
    private void AddSpears()
    {
        var folder = Transform.parent ? Transform.parent.Find("Attack Spears") : null;
        if (!folder) return;

        foreach (var spear in folder!.Cast<Transform>().OrderBy(child => child.name, StringComparer.Ordinal))
        {
            var fsm = spear.GetComponent<PlayMakerFSM>();
            if (fsm && fsm.Fsm != null) Fsms.Add(new FsmBinding(this, Fsms.Count, fsm) { Aims = new[] { fsm.FsmVariables.FindFsmFloat("Attack X") } });
        }
    }

    /// <summary>
    /// This boss's floor changes by a random choice of an object next to it. Every game chose for itself, so one player
    /// stood on what was gone for the other. As part of the boss the choice follows its owner.
    /// </summary>
    private void AddPlatformControl()
    {
        var control = Transform.parent ? Transform.parent.Find("Drop Plat Control") : null;
        var fsm = control ? control!.GetComponent<PlayMakerFSM>() : null;
        if (fsm && fsm!.Fsm != null) Fsms.Add(new FsmBinding(this, Fsms.Count, fsm));
    }

    private static bool IsPersonalReward(HealthManager health, Transform part)
    {
        if (health.name != PersonalRewardBoss) return false;

        for (var t = part; t && t != health.transform; t = t.parent)
        {
            if (t.name == PersonalReward) return true;
        }

        return false;
    }

    private static Transform FindBody(HealthManager health)
    {
        for (var parent = health.transform.parent; parent; parent = parent.parent)
        {
            if (BodyObjects.Contains(parent.name)) return parent;
        }

        return health.transform;
    }

    private static bool BelongsToOtherEnemy(Component component, HealthManager health)
    {
        var nearest = component.GetComponentInParent<HealthManager>(true);
        return nearest && nearest != health;
    }

    /// <summary>
    /// Bigger enemies keep their corpse ready as an inactive child. It runs its own death sequence once the enemy
    /// has died, in every game by itself, and is no part of what the owner decides.
    /// </summary>
    private static bool IsPartOfCorpse(HealthManager health, Transform transform)
    {
        var effects = health.GetComponent<EnemyDeathEffects>();
        if (!effects) return false;

        foreach (var corpse in InstantiatedCorpses(effects!))
        {
            if (corpse && transform.IsChildOf(corpse.transform)) return true;
        }

        return false;
    }

    // The game update of December 2026 (Sea of Sorrow) moved the corpses into corpse sets; the test copies still run the
    // game before it. shortcut: reflection for both versions, drop the old field once no copy runs the old game.
    private static readonly FieldInfo? OldCorpses = AccessTools.Field(typeof(EnemyDeathEffects), "instantiatedCorpses");
    private static readonly FieldInfo? CorpseSets = AccessTools.Field(typeof(EnemyDeathEffects), "corpseSets");

    private static IEnumerable<GameObject> InstantiatedCorpses(EnemyDeathEffects effects)
    {
        if (OldCorpses?.GetValue(effects) is GameObject[] old) return old;
        if (CorpseSets?.GetValue(effects) is not System.Collections.IDictionary sets) return Array.Empty<GameObject>();

        return sets.Values.Cast<object>()
            .SelectMany(set => AccessTools.Field(set.GetType(), "instantiatedCorpses")?.GetValue(set) as GameObject[] ?? Array.Empty<GameObject>());
    }

    /// <summary>
    /// Attacks that keep wounding whoever stands in them react to the local hero by touch and damage that hero. Every
    /// game has to run them for its own hero: following the owner, ours would never get hurt by touching them and
    /// would get hurt whenever the owner's hero does.
    /// </summary>
    private static bool IsMultiHit(PlayMakerFSM fsm)
    {
        var name = fsm.FsmName.ToLowerInvariant();
        return name.Contains("wounder") || name.Contains("multihit") || fsm.FsmVariables.FindFsmString(MultiHitVariable) != null;
    }

    /// <summary>
    /// A jailer that carries its catch away is gone with it. Continuing here would either hold nothing forever or
    /// drag the new owner off to the prison too.
    /// </summary>
    private bool IsCarryingOwnerAway()
    {
        foreach (var binding in Fsms)
        {
            if (binding.Fsm.Variables.FindFsmBool(CatchingHeroVariable) is { Value: true }) return true;
        }

        return false;
    }

    /// <summary>
    /// Bosses stop fighting for good when their hero dies and pose until the room reloads. That was the previous
    /// owner's hero, and somebody else is still fighting: back to where the boss looks at its hero again.
    /// </summary>
    private FsmState? FindStateBeforeHeroDied(Fsm fsm)
    {
        var active = fsm.ActiveState;
        var states = fsm.States;
        if (active == null || states == null) return null;

        foreach (var state in states)
        {
            foreach (var transition in state.Transitions)
            {
                if (transition.EventName is not (HeroDeadEvent or HeroDefeatedEvent or HeroDeathEvent)) continue;
                if (string.IsNullOrEmpty(transition.ToState) || !active.Name.StartsWith(transition.ToState)) continue;

                Log.Debug($"Enemy {Name} {fsm.Name} was done with its previous owner, back to {state.Name}");
                return state;
            }
        }

        return null;
    }

    public void SetPuppet(bool puppet)
    {
        if (IsPuppet == puppet) return;
        IsPuppet = puppet;
        LastOwnerChange = Time.realtimeSinceStartup;
        LastRemoteUpdate = Time.realtimeSinceStartup;

        if (puppet)
        {
            _ownerHp = null;
            _interpolator.Clear();
            _hasRemoteTransform = false;
            if (Body)
            {
                _storedBodyType = Body!.bodyType;
                _bodyStored = true;
                Body.bodyType = RigidbodyType2D.Kinematic;
                Body.linearVelocity = Vector2.zero;
            }

            _enabledMovers.Clear();
            foreach (var mover in Movers)
            {
                if (!mover.enabled) continue;
                _enabledMovers.Add(mover);
                mover.enabled = false;
            }

            return;
        }

        foreach (var mover in _enabledMovers)
        {
            if (mover) mover.enabled = true;
        }

        _enabledMovers.Clear();

        if (Body && _bodyStored)
        {
            Body!.bodyType = _storedBodyType;
            Body.linearVelocity = Vector2.zero;
        }

        _bodyStored = false;
        LastSentHp = int.MinValue;

        if (Health.isDead) return;

        // The states of the owner can refill it here too (Muckmen heal when they dive), and that copy decides from now on.
        // Less is fine, those are hits of ours the owner did not see anymore.
        if (_ownerHp < Health.hp)
        {
            Log.Debug($"Enemy {Name} had {Health.hp} hp here, its owner left it at {_ownerHp}");
            Health.hp = _ownerHp.Value;
        }

        if (IsCarryingOwnerAway())
        {
            Log.Debug($"Enemy {Name} left with its previous owner");
            Health.isDead = true;
            GameObject.SetActive(false);
            return;
        }

        // Remembered for a pose some attacks later. Whose hero died is what matters, and it was not ours.
        foreach (var binding in Fsms)
        {
            var heroDead = binding.Fsm.Variables.FindFsmBool(HeroDeadVariable);
            if (heroDead != null) heroDead.Value = false;
        }

        // Waits and timers that finished while transitions were blocked would leave the FSM stuck forever,
        // restarting the current state lets the AI continue from where the previous owner was.
        // (Restarting only stuck states, for Crow Court, left Trobbio under the stage floor when he changed owner
        // during his "Exit"/"Move" dive; reverted 15 December.)
        var now = Time.realtimeSinceStartup;
        foreach (var binding in Fsms)
        {
            if (!binding.IsRunning) continue;

            EnemySync.TakingOver = true;
            try
            {
                EnemySync.ForceSwitchState(binding.Fsm, FindStateBeforeHeroDied(binding.Fsm) ?? binding.Fsm.ActiveState);
            }
            finally
            {
                EnemySync.TakingOver = false;
            }

            // Whatever woke this enemy for us (e.g. walking into a boss arena) was refused while it was a
            // puppet; deliver it now so the enemy reacts to us.
            var blocked = binding.BlockedEvent;
            binding.BlockedEvent = null;
            if (blocked != null && now - binding.BlockedEventTime < RecentEventWindow && binding.IsRunning)
            {
                binding.Fsm.Event(blocked);
            }
        }
    }

    /// <summary>
    /// The body of a puppet stays kinematic whatever its FSM says, so this is the only record of what the FSM wanted.
    /// Whoever takes over gets it back. A stale one lets a summon parked outside the room fall out of the world, and
    /// the game then kills it every frame, because one that only plays dead never counts as dead.
    /// </summary>
    public void RememberBodyType(GameObject? target, bool kinematic)
    {
        if (!IsPuppet || !Body || target != Body!.gameObject) return;

        _storedBodyType = kinematic ? RigidbodyType2D.Kinematic : RigidbodyType2D.Dynamic;
        _bodyStored = true;
    }

    /// <summary>How long a refused event is considered fresh enough to replay.</summary>
    public const float RecentEventWindow = 3f;

    /// <summary>Last time one of this puppet's FSMs refused an outside event.</summary>
    public float LastInterest { get; set; } = -100f;

    public void ForceState(int fsmIndex, int stateIndex, bool reenter)
    {
        if (fsmIndex < 0 || fsmIndex >= Fsms.Count) return;

        var binding = Fsms[fsmIndex];
        var states = binding.Fsm.States;
        if (states == null || stateIndex < 0 || stateIndex >= states.Length) return;

        if (!binding.IsRunning || binding.IsStartingUp)
        {
            binding.DesiredState = stateIndex;
            return;
        }

        binding.DesiredState = -1;
        binding.OwnDecisionState = null;
        binding.ApplyMemory();
        var target = states[stateIndex];
        if (!reenter && binding.Fsm.ActiveState == target) return;

        // The owner's report of a state this death already passed would start that part over.
        if (Health.isDead && binding.PlayedAfterDeath.Contains(target)) return;

        EnemySync.ForceSwitchState(binding.Fsm, target);
    }

    public void ApplyRemoteTransform(double senderTime, Vector2 position, float scaleX, float rotation, float rotationY, bool flipX, double now)
    {
        _interpolator.Add(senderTime, position, now);
        _remoteScaleX = scaleX;
        _remoteRotation = rotation;
        _remoteRotationY = rotationY;
        _remoteFlipX = flipX;
        _hasRemoteTransform = true;
        LastRemoteUpdate = Time.realtimeSinceStartup;
    }

    /// <summary>
    /// Plays what the owner plays. A check of what is playing anyway (<paramref name="restart"/> false) does not
    /// restart a clip that already ended here.
    /// </summary>
    public void ApplyAnimation(int index, string clipName, bool restart)
    {
        if (index < 0 || index >= Animators.Count) return;

        var animator = Animators[index];
        if (!animator || !animator.gameObject.activeInHierarchy) return;

        var current = animator.CurrentClip;
        if (current != null && current.name == clipName && (animator.Playing || !restart)) return;

        // Starts are sent as they happen, so a check finding something else means this puppet missed or lost one.
        if (!restart) Log.Debug($"Puppet {Name} shows {current?.name ?? "nothing"} on animator {index}, the owner plays {clipName}");

        var clip = animator.GetClipByName(clipName);
        if (clip != null) animator.Play(clip);
        else Log.Debug($"Puppet {Name} has no clip {clipName} on animator {index}");
    }

    /// <summary>Flash and blood of a hit somebody else dealt. The damage itself arrives from the owner.</summary>
    public void ShowHitEffect(float direction, AttackTypes attackType)
    {
        if (Health.isDead || !GameObject.activeInHierarchy || _hitEffects == null) return;

        Log.Debug($"Puppet {Name} shows a teammate's hit");

        // The game shows a hit without damage as a weak one, which has neither flash nor sound.
        _hitEffects.ReceiveHitEffect(new HitInstance
        {
            Direction = direction,
            AttackType = attackType,
            DamageDealt = 1,
            Multiplier = 1f,
            MagnitudeMultiplier = 1f,
            IsHeroDamage = true,
            HitEffectsType = EnemyHitEffectsProfile.EffectsTypes.Full,
        });
    }

    public void ApplyHp(int hp)
    {
        _ownerHp = hp;
        if (!Health.isDead) Health.hp = hp;
    }

    public string DescribeState(int fsmIndex, int stateIndex)
    {
        if (fsmIndex < 0 || fsmIndex >= Fsms.Count) return $"unknown FSM {fsmIndex}";

        var fsm = Fsms[fsmIndex].Fsm;
        var states = fsm.States;
        return states != null && stateIndex >= 0 && stateIndex < states.Length
            ? $"{fsm.Name}/{states[stateIndex].Name} (was {fsm.ActiveStateName})"
            : $"{fsm.Name}/unknown state {stateIndex}";
    }

    /// <summary>Performs a death the owner reported.</summary>
    public void ApplyDeath(float? direction, AttackTypes attackType)
    {
        // The small enemies of Bilewater mark themselves dead in their "Die" state, which a puppet plays before this.
        // Their arena then never counted them here, and the next wave only started for the owner.
        if (Health.isDead && !Died && Health.battleScene && !Health.hasSpecialDeath) Health.isDead = false;

        if (Health.isDead) return;

        if (!GameObject.activeInHierarchy)
        {
            PendingDeath = true;
            return;
        }

        PendingDeath = false;
        _deathAttempts++;
        Log.Debug($"Puppet {Name} dies, attempt {_deathAttempts}");

        if (LateDeaths.Contains(Name)) Health.hasSpecialDeath = false;

        EnemySync.AuthorizedDeath = true;
        try
        {
            Health.Die(direction, attackType, NailElements.None, null, ignoreEvasion: true, corpseFlingMultiplier: 1f,
                overrideSpecialDeath: false, disallowDropFling: false);
        }
        catch (Exception e)
        {
            Log.Exception($"Death of {Name}", e);
        }
        finally
        {
            EnemySync.AuthorizedDeath = false;
        }

        _deathAppliedAt = Time.realtimeSinceStartup;
        Log.Debug($"Puppet {Name} after death: dead={Health.isDead} active={GameObject.activeInHierarchy}");
        if (Health.isDead) return;
        if (Health.hasSpecialDeath)
        {
            _refusedAt = Time.realtimeSinceStartup;
            return;
        }

        // Some enemies refuse to die while the local hero is dead; the owner already decided, so try again.
        if (_deathAttempts < MaxDeathAttempts || (HeroController.SilentInstance is { } hero && hero.cState.dead)) PendingDeath = true;
    }

    /// <summary>
    /// Removes an enemy that died before we got here. Nothing drops. Outside of arenas nothing is shown either, but
    /// an arena has to count the enemy and only dying does that, which leaves a corpse.
    /// </summary>
    public void RemoveDead()
    {
        if (RemovedDead || Health.isDead) return;

        RemovedDead = true;
        PendingDeath = false;
        Log.Debug($"Enemy {Name} is already dead, removing it");

        if (!Health.battleScene)
        {
            Health.isDead = true;
            Transform.gameObject.SetActive(false);
            if (IsBossLike) World.TriggerSync.ReleaseArena();
            return;
        }

        EnemySync.AuthorizedDeath = true;
        try
        {
            Health.Die(null, AttackTypes.Generic, NailElements.None, null, ignoreEvasion: true, corpseFlingMultiplier: 1f,
                overrideSpecialDeath: true, disallowDropFling: true);
        }
        catch (Exception e)
        {
            Log.Exception($"Removal of {Name}", e);
        }
        finally
        {
            EnemySync.AuthorizedDeath = false;
        }

        _deathAppliedAt = Time.realtimeSinceStartup;
    }

    /// <summary>True once when an enemy that was dead is alive again (reused in a later wave).</summary>
    public bool CameBack()
    {
        if (Health.isDead)
        {
            _wasDead = true;
            return false;
        }

        if (!_wasDead) return false;

        // Its next death starts from nothing, or it would count as one that failed to finish.
        _wasDead = false;
        _ownerHp = null;
        Died = false;
        _deathAppliedAt = -1f;
        _deathAttempts = 0;
        foreach (var binding in Fsms) binding.PlayedAfterDeath.Clear();
        return true;
    }

    /// <summary>We removed it as dead when we got here, and now it is used again.</summary>
    public void UndoRemoval()
    {
        if (!RemovedDead || Health.battleScene) return;

        Log.Debug($"Enemy {Name} is used again");
        RemovedDead = false;
        Health.isDead = false;
        Transform.gameObject.SetActive(true);
    }

    /// <summary>
    /// A dead enemy normally disappears by itself. If that failed, it would stay in the room as a frozen statue that
    /// cannot be hit anymore.
    /// </summary>
    private void CheckDeathFinished()
    {
        if (_deathAppliedAt < 0f || !GameObject.activeSelf) return;

        var limit = GameObject.GetComponent<EnemyDeathEffects>() ? DeathCleanupTime : DeathCleanupTimeNoEffects;
        if (Time.realtimeSinceStartup - _deathAppliedAt < limit) return;

        Log.Warn($"Dead enemy {Name} was still in the room, removing it.");
        GameObject.SetActive(false);
    }

    public void ApplySnapshot(EntitySnapshot snapshot)
    {
        LastRemoteUpdate = Time.realtimeSinceStartup;

        if (snapshot.Dead)
        {
            RemoveDead();
            return;
        }

        ApplyHp(snapshot.Hp);

        var position = Transform.position;
        Transform.position = new Vector3(snapshot.Position.x, snapshot.Position.y, position.z);
        _interpolator.Clear();
        _remoteScaleX = snapshot.ScaleX;
        _remoteRotation = snapshot.Rotation;
        _remoteRotationY = snapshot.RotationY;
        _remoteFlipX = snapshot.FlipX;

        // Somebody who comes in later never saw how the boss got here, and would start its first phase over on taking it.
        for (var i = 0; i < snapshot.Memories.Length && i < Fsms.Count; i++) Fsms[i].DesiredMemory = snapshot.Memories[i];

        for (var i = 0; i < snapshot.States.Length && i < Fsms.Count; i++)
        {
            if (snapshot.States[i] >= 0) ForceState(i, snapshot.States[i], reenter: false);
        }

        for (var i = 0; i < snapshot.Clips.Length; i++)
        {
            if (snapshot.Clips[i].Length > 0) ApplyAnimation(i, snapshot.Clips[i], restart: false);
        }
    }

    public void WriteSnapshot(NetDataWriter writer)
    {
        writer.Put(Id);
        writer.Put(Health.isDead);
        var position = Transform.position;
        writer.Put(position.x);
        writer.Put(position.y);
        writer.Put(Transform.localScale.x);
        writer.Put(Transform.eulerAngles.z);
        writer.Put(Transform.eulerAngles.y);
        writer.Put(Flipped);
        writer.Put(Health.hp);
        writer.Put((byte)Mathf.Min(Fsms.Count, 255));
        for (var i = 0; i < Fsms.Count && i < 255; i++)
        {
            writer.Put((short)(Fsms[i].IsRunning ? Fsms[i].ActiveStateIndex : -1));
        }

        writer.Put((byte)Mathf.Min(Animators.Count, 255));
        for (var i = 0; i < Animators.Count && i < 255; i++)
        {
            var clip = Animators[i] ? Animators[i].CurrentClip : null;
            writer.Put(clip != null && Animators[i].Playing ? clip.name : "");
        }

        var remembering = IsBossLike ? Mathf.Min(Fsms.Count, 255) : 0;
        writer.Put((byte)remembering);
        for (var i = 0; i < remembering; i++) writer.PutArray(Fsms[i].ReadMemory());
    }

    /// <summary>Puppet work that has to happen every frame before rendering.</summary>
    public void PuppetUpdate()
    {
        if (RemovedDead && !Health.battleScene && Transform.gameObject.activeSelf) Transform.gameObject.SetActive(false);

        if (Health.isDead)
        {
            CheckDeathFinished();
            return;
        }

        if (PendingDeath && GameObject.activeInHierarchy)
        {
            ApplyDeath(null, AttackTypes.Generic);
            return;
        }

        // The state that ends such a sequence arrives after the death (Great Conchflies: one hung in the air for good after
        // the win). It had its time to tell the room, and the owner's copy is gone.
        if (_refusedAt >= 0f && Time.realtimeSinceStartup - _refusedAt > DeathCleanupTime && GameObject.activeInHierarchy)
        {
            _refusedAt = -1f;
            Health.hasSpecialDeath = false;
            ApplyDeath(null, AttackTypes.Generic);
            return;
        }

        // It cannot be made to die, so at least it does not stay behind.
        if (_deathAttempts >= MaxDeathAttempts && !PendingDeath && !Health.hasSpecialDeath)
        {
            Log.Warn($"Enemy {Name} refused to die, removing it.");
            Health.isDead = true;
            GameObject.SetActive(false);
            return;
        }

        foreach (var binding in Fsms)
        {
            if (binding.DesiredState >= 0 && binding.IsRunning) ForceState(binding.Index, binding.DesiredState, reenter: false);
        }

        foreach (var mover in Movers)
        {
            // FSM actions start these again, and a crawler keeps moving by a coroutine even while disabled.
            if (!mover.enabled && mover is not Crawler { IsCrawling: true }) continue;
            mover.enabled = false;
            if (mover is Crawler crawler) crawler.StopCrawling();
        }

        // FSM actions sometimes switch the body back to dynamic; physics must never move a puppet.
        if (Body && Body!.bodyType != RigidbodyType2D.Kinematic)
        {
            _storedBodyType = Body.bodyType;
            _bodyStored = true;
            Body.bodyType = RigidbodyType2D.Kinematic;
        }
    }

    /// <summary>Moves the puppet to where the owner shows it. Runs after all game logic of the frame.</summary>
    public void PuppetLateUpdate(double now)
    {
        if (!_hasRemoteTransform || !_interpolator.HasData || Health.isDead || !GameObject.activeInHierarchy) return;

        var sampled = _interpolator.Sample(now);
        var position = Transform.position;
        position.x = sampled.x;
        position.y = sampled.y;
        Transform.position = position;

        if (Body)
        {
            Body!.position = position;
            Body.linearVelocity = Vector2.zero;
        }

        var scale = Transform.localScale;
        if (!Mathf.Approximately(scale.x, _remoteScaleX))
        {
            scale.x = _remoteScaleX;
            Transform.localScale = scale;
        }

        if (Sprite && Sprite!.FlipX != _remoteFlipX) Sprite.FlipX = _remoteFlipX;
        else if (Renderer2D && Renderer2D!.flipX != _remoteFlipX) Renderer2D.flipX = _remoteFlipX;

        var euler = Transform.eulerAngles;
        if (Mathf.Abs(Mathf.DeltaAngle(euler.z, _remoteRotation)) > 0.1f || Mathf.Abs(Mathf.DeltaAngle(euler.y, _remoteRotationY)) > 0.1f)
        {
            Transform.rotation = Quaternion.Euler(euler.x, _remoteRotationY, _remoteRotation);
        }
    }

    /// <summary>Puts an enemy we own somewhere else.</summary>
    public void MoveTo(Vector2 position)
    {
        Transform.position = new Vector3(position.x, position.y, Transform.position.z);
        if (!Body) return;

        Body!.position = position;
        Body.linearVelocity = Vector2.zero;
    }

    public float DistanceTo(Vector3 point) => Vector2.Distance(Transform.position, point);
}

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Net;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MultipleHornetsMod.Game.Players;

/// <summary>
/// Shows the tools of the other players: pins, traps, bombs, the flying cogwork critters and what they burst into. Their
/// silk skills are shown the same way, like the spear and the storm of silk.
/// A tool only really exists in the game of the player who used it, where it flies, hits and breaks. That game tells the
/// others where its objects are and what they look like, and they show copies in that player's color that can only be
/// seen and heard. Nothing is sent while nobody else is in the room.
/// </summary>
internal static class ToolSync
{
    private const float MoveInterval = 1f / 20f;

    /// <summary>Everything is shown this much later, like the other Hornets themselves (see SnapshotInterpolator).</summary>
    private const double ShowDelay = 0.1;

    /// <summary>One packet of places has to stay below the size a network lets through in one piece.</summary>
    private const int MaxTracked = 30;
    private const int MaxCopiesPerPlayer = 60;
    private const float FadeTime = 1.5f;
    private const float SoundDistance = 0.3f;

    private static readonly Dictionary<GameObject, Tracked> Own = new();
    private static readonly List<GameObject> Gone = new();

    /// <summary>Objects of ours without anything to see, that only bring out the ones that matter.</summary>
    private static readonly HashSet<GameObject> Spawners = new();
    private static readonly Dictionary<(ushort Player, ushort Id), Copy> Copies = new();
    private static readonly List<(ushort, ushort)> GoneCopies = new();
    private static readonly List<(double Due, ushort Player, Action Run)> Later = new();
    private static readonly Dictionary<string, AudioClip> Clips = new();
    private static readonly HashSet<string> MissingClips = new();

    private static readonly NetDataWriter Body = new();

    private static HeroController? _hero;
    private static PlayMakerFSM? _skills;
    private static readonly List<(GameObject Obj, string Path, VisualPart[] Parts)> Attached = new();
    private static float _attachedAt;

    private static ushort _nextId;
    private static string _scene = "";
    private static float _moveTimer;
    private static bool _playing;

    /// <summary>More than zero while the game runs code of Hornet that brings out a tool.</summary>
    internal static int Throwing;

    /// <summary>The fling action running right now. Those are not known to RuntimeSpawns.</summary>
    internal static FsmStateAction? Flinging;

    public static int Sent { get; private set; }
    public static int Copied { get; private set; }
    public static int SoundsPlayed { get; private set; }

    public static void Init()
    {
        Session.RegisterHandler(Msg.ToolSpawn, OnSpawnMessage);
        Session.RegisterHandler(Msg.ToolParts, OnPartsMessage);
        Session.RegisterHandler(Msg.ToolMove, OnMoveMessage);
        Session.RegisterHandler(Msg.ToolEnd, OnEndMessage);
        Session.RegisterHandler(Msg.ToolSound, OnSoundMessage);
        Session.RegisterServerModule(server =>
        {
            foreach (var type in new[] { Msg.ToolSpawn, Msg.ToolParts, Msg.ToolMove, Msg.ToolEnd, Msg.ToolSound })
            {
                var method = type == Msg.ToolMove ? DeliveryMethod.Sequenced : DeliveryMethod.ReliableOrdered;
                server.Register(type, (player, reader) => server.BroadcastToScene(player.Scene,
                    GameServer.BeginRelay(type, player, reader), Protocol.ChannelControl, method, player));
            }
        });

        Session.PlayerLeft += player => Clear(player.Id);
        Session.PlayerSceneChanged += (player, _) =>
        {
            Clear(player.Id);
            if (player.Scene == _scene && _scene.Length > 0) AnnounceAll();
        };
        Session.Disconnected += () =>
        {
            Clear(null);
            Own.Clear();
            Spawners.Clear();
        };
    }

    private static bool HasCompany
    {
        get
        {
            foreach (var player in Session.Players.Values)
            {
                if (player.Scene == _scene) return true;
            }

            return false;
        }
    }

    // ---- The tools of this player ------------------------------------------------------------------------------------

    /// <summary>Called for every object the game takes from a pool. True when it is one of our tools.</summary>
    public static bool OnSpawned(GameObject prefab, GameObject spawned, FsmStateAction? action)
    {
        // A pooled object that comes back is a new one for the others.
        if (Own.TryGetValue(spawned, out var old)) End(old);
        Spawners.Remove(spawned);

        if (!Session.IsConnected || !IsOurTool(action ?? Flinging)) return false;

        // The flash of a skill lights up the whole screen, which only its player should see.
        if (prefab.name == "White Flash R") return true;

        // The blasts of a skill are spawned below Hornet, although they stand on their own.
        var isSkill = _skills && action?.Fsm == _skills!.Fsm;
        if ((spawned.transform.parent && !isSkill) || Own.Count >= MaxTracked) return false;
        if (spawned.GetComponentInChildren<HealthManager>(true)) return false;

        var template = VisualTemplate.Of(prefab);
        if (template.IsVisible) Track(spawned, prefab.name, false, template.Resolve(spawned));
        else if (spawned.GetComponent<PlayMakerFSM>()) Spawners.Add(spawned);
        return true;
    }

    private static bool IsOurTool(FsmStateAction? action)
    {
        if (action == null) return Throwing > 0;

        var owner = action.Fsm?.GameObject;
        if (!owner) return false;

        var hero = HeroController.SilentInstance;
        if (hero && owner == hero!.gameObject)
        {
            return (hero.toolEventTarget && action.Fsm == hero.toolEventTarget.Fsm) ||
                   (_skills && action.Fsm == _skills!.Fsm && IsUsingSkill(hero));
        }

        return Spawners.Contains(owner!) || FindOwn(owner!.transform) != null;
    }

    /// <summary>The script of the silk skills also does taunts and fast travel, which are not meant here.</summary>
    private static bool IsUsingSkill(HeroController hero) => hero.GetState("isUsingSilkSkill");

    /// <summary>The tool this object is a part of.</summary>
    private static Tracked? FindOwn(Transform t)
    {
        if (Own.Count == 0) return null;
        for (var at = t; at; at = at.parent)
        {
            if (Own.TryGetValue(at.gameObject, out var tracked)) return tracked;
        }

        return null;
    }

    private static void Track(GameObject obj, string name, bool attached, VisualPart[] parts) =>
        Own[obj] = new Tracked(++_nextId, obj, name, attached, parts);

    /// <summary>
    /// Runs after the game moved and animated everything. A new tool is announced here and not when it is spawned: its
    /// speed, size and direction are set right after that.
    /// </summary>
    public static void LateUpdate()
    {
        RunLater();

        if (Session.IsConnected && _scene.Length > 0)
        {
            WatchAttached();
            if (Own.Count > 0) SendOwn();
        }

        if (Copies.Count > 0) UpdateCopies();
    }

    public static void Update()
    {
        if (!Session.IsConnected || GameState.CurrentScene == _scene) return;

        // Runs right after PlayerSync told the others which room we are in.
        _scene = GameState.CurrentScene;
        Clear(null);
        Spawners.Clear();
        MissingClips.Clear();
        if (_scene.Length == 0) return;

        AnnounceAll();
        if (Session.Players.Count == 0) return;
        VisualCopy.Warm();
        if (Clips.Count == 0) SearchClips();
    }

    private static void SendOwn()
    {
        var company = HasCompany;
        _moveTimer -= Time.unscaledDeltaTime;
        var moves = _moveTimer <= 0f;
        if (moves) _moveTimer = MoveInterval;

        var count = 0;
        Body.Reset();
        foreach (var pair in Own)
        {
            var tracked = pair.Value;
            if (!tracked.Obj || !tracked.Obj.activeInHierarchy || (tracked.Attached && !tracked.IsShowing))
            {
                Gone.Add(pair.Key);
                continue;
            }

            if (!company) continue;
            if (!tracked.Announced)
            {
                Announce(tracked);
                continue;
            }

            SendParts(tracked, moves);
            if (!moves || !tracked.HasMoved()) continue;

            Body.Put(tracked.Id);
            tracked.WritePlace(Body);
            count++;
        }

        if (count > 0)
        {
            var writer = GameClient.Begin(Msg.ToolMove);
            writer.Put(Time.realtimeSinceStartup);
            writer.Put((byte)count);
            writer.Put(Body.Data, 0, Body.Length);
            Session.Client?.Send(writer, Protocol.ChannelControl, DeliveryMethod.Sequenced);
        }

        foreach (var obj in Gone)
        {
            if (Own.TryGetValue(obj, out var tracked)) End(tracked);
        }

        Gone.Clear();
    }

    private static void AnnounceAll()
    {
        // The next LateUpdate sends them, with everything about their parts.
        foreach (var tracked in Own.Values) tracked.Announced = false;
    }

    private static void Announce(Tracked tracked)
    {
        tracked.Announced = true;
        tracked.HasMoved();

        var writer = GameClient.Begin(Msg.ToolSpawn);
        writer.Put(tracked.Id);
        writer.Put(tracked.Attached);
        writer.Put(tracked.Name);
        writer.Put(Time.realtimeSinceStartup);
        tracked.WritePlace(writer);
        WriteParts(writer, tracked, true, true);
        Session.Client?.Send(writer, Protocol.ChannelControl, DeliveryMethod.ReliableOrdered);
        Sent++;
    }

    private static readonly NetDataWriter PartsBody = new();

    private static void SendParts(Tracked tracked, bool places)
    {
        PartsBody.Reset();
        PartsBody.Put(tracked.Id);
        if (!WriteParts(PartsBody, tracked, false, places)) return;

        var writer = GameClient.Begin(Msg.ToolParts);
        writer.Put(PartsBody.Data, 0, PartsBody.Length);
        Session.Client?.Send(writer, Protocol.ChannelControl, DeliveryMethod.ReliableOrdered);
    }

    /// <summary>Every part with its number, 255 ends the list.</summary>
    private static bool WriteParts(NetDataWriter writer, Tracked tracked, bool everything, bool places)
    {
        var any = false;
        for (var i = 0; i < tracked.Parts.Length; i++) any |= tracked.Parts[i].Write(writer, (byte)i, everything, places);
        writer.Put((byte)255);
        return any;
    }

    private static void End(Tracked tracked)
    {
        Own.Remove(tracked.Obj);
        if (!tracked.Announced || !Session.IsConnected) return;

        var writer = GameClient.Begin(Msg.ToolEnd);
        writer.Put(tracked.Id);
        Session.Client?.Send(writer, Protocol.ChannelControl, DeliveryMethod.ReliableOrdered);
    }

    /// <summary>
    /// Some tools never leave Hornet, like a drill: they are objects below her that her tool script switches on.
    /// </summary>
    private static void WatchAttached()
    {
        var hero = HeroController.SilentInstance;
        if (!hero) return;
        if (hero != _hero)
        {
            // Give the new hero a moment, so that what is always visible about her can be told apart.
            _hero = hero;
            _attachedAt = Time.time + 2f;
            Attached.Clear();
            _skills = Array.Find(hero!.GetComponents<PlayMakerFSM>(), f => f.FsmName == "Silk Specials");
        }

        if (_attachedAt > 0f)
        {
            if (Time.time < _attachedAt) return;
            _attachedAt = 0f;
            FindAttached(hero!);
        }

        foreach (var (obj, path, parts) in Attached)
        {
            if (!obj || !obj.activeInHierarchy || Own.ContainsKey(obj) || Own.Count >= MaxTracked) continue;
            if (Array.Exists(parts, p => p.IsShowing)) Track(obj, path, true, parts);
        }
    }

    private static void FindAttached(HeroController hero)
    {
        var fsm = hero.toolEventTarget;
        if (!fsm) return;

        var found = new HashSet<Transform>();
        void Add(GameObject? go)
        {
            if (go && go!.transform != hero.transform && go.transform.IsChildOf(hero.transform)) found.Add(go.transform);
        }

        foreach (var variable in fsm.FsmVariables.GameObjectVariables) Add(variable.Value);
        foreach (var state in fsm.FsmStates)
        {
            foreach (var action in state.Actions)
            {
                foreach (var field in action.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    switch (field.GetValue(action))
                    {
                        case FsmOwnerDefault { OwnerOption: OwnerDefaultOption.SpecifyGameObject } owner: Add(owner.GameObject?.Value); break;
                        case FsmGameObject value: Add(value.Value); break;
                        case GameObject go: Add(go); break;
                    }
                }
            }
        }

        // The skill script knows many more things than its attacks, but all of those are in one place.
        if (hero.transform.Find("Special Attacks") is { } skills && skills)
        {
            foreach (Transform child in skills)
            {
                if (child.name.StartsWith("Super Jump", StringComparison.Ordinal)) continue;

                // These two kinds are always on, the script switches what is below them.
                if (child.name != "Silk Charge WallBonk" && !child.name.EndsWith("Offset Parent", StringComparison.Ordinal)) Add(child.gameObject);
                else foreach (Transform effect in child) Add(effect.gameObject);
            }
        }

        foreach (var name in new[] { "Silk Charge Particles", "Silk Charge Particles Zap", "Hornet_finger_blade_cast_silk" })
        {
            var effect = hero.transform.Find("Effects/" + name);
            if (effect) Add(effect.gameObject);
        }

        foreach (var t in found)
        {
            var nested = false;
            for (var p = t.parent; p && !nested; p = p.parent) nested = found.Contains(p);
            var template = VisualTemplate.Of(t.gameObject);
            if (nested || !template.IsVisible) continue;

            var parts = template.Resolve(t.gameObject);
            if (!Array.Exists(parts, p => p.IsShowing)) Attached.Add((t.gameObject, PathBelow(hero.transform, t), parts));
        }

        Log.Debug($"Tools on Hornet herself: {string.Join(", ", Attached.ConvertAll(a => a.Path))}");
    }

    private static string PathBelow(Transform root, Transform child)
    {
        var path = child.name;
        for (var t = child.parent; t && t != root; t = t.parent) path = t.name + "/" + path;
        return path;
    }

    /// <summary>Called for every sound that is played once. The game plays the sounds of a tool right where it is.</summary>
    public static void OnSound(AudioSource source, AudioClip clip, float volume)
    {
        if (_playing || !clip || !Session.IsConnected || !HasCompany) return;

        var at = source.transform.position;
        var isOurs = _hero && IsNear(_hero!.gameObject, at) && IsUsingSkill(_hero);
        foreach (var tracked in Own.Values) isOurs = isOurs || (tracked.Obj && IsNear(tracked.Obj, at));
        if (!isOurs) return;

        var writer = GameClient.Begin(Msg.ToolSound);
        writer.Put(clip.name);
        writer.Put(at);
        writer.Put(source.volume * volume);
        writer.Put(source.pitch);
        Session.Client?.Send(writer, Protocol.ChannelControl, DeliveryMethod.ReliableOrdered);
    }

    private static bool IsNear(GameObject obj, Vector3 place) =>
        ((Vector2)(obj.transform.position - place)).sqrMagnitude <= SoundDistance * SoundDistance;

    // ---- The tools of the others -------------------------------------------------------------------------------------

    private static void RunLater()
    {
        var now = Time.realtimeSinceStartupAsDouble;
        var done = 0;
        while (done < Later.Count && Later[done].Due <= now)
        {
            try
            {
                Later[done].Run();
            }
            catch (Exception e)
            {
                Log.Exception("ToolSync", e);
            }

            done++;
        }

        if (done > 0) Later.RemoveRange(0, done);
    }

    /// <summary>The messages stay in order, and the reader is only valid now: its rest is copied.</summary>
    private static void Delay(ushort player, NetDataReader reader, Action<NetDataReader> run)
    {
        if (Later.Count > 2000 || !Session.TryGetPlayer(player, out var info) || info.Scene != _scene || _scene.Length == 0) return;

        var rest = new NetDataReader(reader.GetRemainingBytes());
        Later.Add((Time.realtimeSinceStartupAsDouble + ShowDelay, player, () => run(rest)));
    }

    private static void OnSpawnMessage(NetDataReader reader)
    {
        var player = reader.GetUShort();
        var now = Time.realtimeSinceStartupAsDouble;
        Delay(player, reader, r => Spawn(player, r, now));
    }

    private static void Spawn(ushort player, NetDataReader r, double arrived)
    {
        var id = r.GetUShort();
        var attached = r.GetBool();
        var name = r.GetSafeString(256);
        var time = r.GetFloat();
        var place = Place.Read(r);

        // The same tool again: its player told everything once more because somebody entered the room.
        if (Copies.TryGetValue((player, id), out var old)) old.Destroy();
        Copies.Remove((player, id));
        if (!place.IsValid || CountOf(player) >= MaxCopiesPerPlayer) return;

        var hero = HeroController.SilentInstance;
        var source = attached ? hero ? hero!.transform.Find(name)?.gameObject : null : VisualCopy.FindPrefab(name);
        if (!source)
        {
            Log.Debug($"Tool {name} of player {player} does not exist here");
            return;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var obj = VisualCopy.Create(source!, $"Multiple Hornets Tool {name}");
        var copy = new Copy(player, obj, VisualTemplate.Of(source!).Resolve(obj));
        copy.Move(time, place, arrived);
        copy.Apply(place);
        copy.Tint(PlayerTint.Of(player));
        ReadParts(r, copy);
        Copies[(player, id)] = copy;
        Copied++;
        Log.Debug($"Tool {name} of player {player} shown in {watch.Elapsed.TotalMilliseconds:0.0} ms");
    }

    private static int CountOf(ushort player)
    {
        var count = 0;
        foreach (var key in Copies.Keys)
        {
            if (key.Player == player) count++;
        }

        return count;
    }

    private static void OnPartsMessage(NetDataReader reader)
    {
        var player = reader.GetUShort();
        Delay(player, reader, r =>
        {
            if (Copies.TryGetValue((player, r.GetUShort()), out var copy) && copy.Obj) ReadParts(r, copy);
        });
    }

    private static void ReadParts(NetDataReader r, Copy copy)
    {
        for (var index = r.GetByte(); index != 255; index = r.GetByte())
        {
            VisualPart.Apply(r, index < copy.Parts.Length ? copy.Parts[index] : null);
        }
    }

    private static void OnMoveMessage(NetDataReader reader)
    {
        var player = reader.GetUShort();
        var time = reader.GetFloat();
        var now = Time.realtimeSinceStartupAsDouble;
        for (int i = reader.GetByte(); i > 0; i--)
        {
            var id = reader.GetUShort();
            var place = Place.Read(reader);
            if (place.IsValid && Copies.TryGetValue((player, id), out var copy)) copy.Move(time, place, now);
        }
    }

    private static void OnEndMessage(NetDataReader reader)
    {
        var player = reader.GetUShort();
        Delay(player, reader, r =>
        {
            var key = (player, r.GetUShort());
            if (!Copies.TryGetValue(key, out var copy)) return;

            Copies.Remove(key);
            copy.Finish();
        });
    }

    private static void OnSoundMessage(NetDataReader reader)
    {
        var player = reader.GetUShort();
        Delay(player, reader, r =>
        {
            var clip = FindClip(r.GetSafeString(256));
            var at = r.GetVector3();
            var volume = r.GetFloat();
            var pitch = r.GetFloat();
            var prefab = GlobalSettings.Audio.DefaultAudioSourcePrefab;
            if (!clip || !prefab || !at.IsFinite() || !(volume > 0f) || !(pitch > 0f)) return;

            // The game's own sound player: volume settings, distance and recycling work like for any other sound.
            _playing = true;
            try
            {
                var source = prefab.Spawn(at);
                source.volume = Mathf.Min(volume, 1f);
                source.pitch = Mathf.Min(pitch, 3f);
                source.PlayOneShot(clip!);
                SoundsPlayed++;
            }
            finally
            {
                _playing = false;
            }
        });
    }

    private static AudioClip? FindClip(string name)
    {
        if (Clips.TryGetValue(name, out var clip) && clip) return clip;
        if (MissingClips.Contains(name)) return null;

        SearchClips();
        if (Clips.TryGetValue(name, out clip)) return clip;

        MissingClips.Add(name);
        return null;
    }

    /// <summary>Slow, so all sounds are remembered in one go.</summary>
    private static void SearchClips()
    {
        Clips.Clear();
        foreach (var loaded in Resources.FindObjectsOfTypeAll<AudioClip>()) Clips[loaded.name] = loaded;
    }

    private static void UpdateCopies()
    {
        var now = Time.realtimeSinceStartupAsDouble;
        foreach (var pair in Copies)
        {
            var copy = pair.Value;
            if (!copy.Obj)
            {
                GoneCopies.Add(pair.Key);
                continue;
            }

            copy.Update(now);
        }

        foreach (var key in GoneCopies) Copies.Remove(key);
        GoneCopies.Clear();
    }

    /// <summary>Removes the copies of one player, or of everybody.</summary>
    private static void Clear(ushort? player)
    {
        Later.RemoveAll(l => player == null || l.Player == player);
        foreach (var pair in Copies)
        {
            if (player != null && pair.Key.Player != player) continue;
            pair.Value.Destroy();
            GoneCopies.Add(pair.Key);
        }

        foreach (var key in GoneCopies) Copies.Remove(key);
        GoneCopies.Clear();
    }

    private readonly struct Place
    {
        private Place(Vector3 position, Vector3 rotation, Vector3 scale)
        {
            Position = position;
            Rotation = rotation;
            Scale = scale;
        }

        public Vector3 Position { get; }
        public Vector3 Rotation { get; }
        public Vector3 Scale { get; }
        public bool IsValid => Position.IsFinite() && Rotation.IsFinite() && Scale.IsFinite() && Scale.sqrMagnitude < 10000f;

        public static Place Of(Transform t) => new(t.position, t.eulerAngles, t.lossyScale);

        public static Place Read(NetDataReader r) => new(r.GetVector3(), r.GetVector3(), r.GetVector3());

        public void Write(NetDataWriter w)
        {
            w.Put(Position);
            w.Put(Rotation);
            w.Put(Scale);
        }

        public bool IsSame(Place o) => Position == o.Position && Rotation == o.Rotation && Scale == o.Scale;
    }

    private sealed class Tracked
    {
        private Place _place;

        public Tracked(ushort id, GameObject obj, string name, bool attached, VisualPart[] parts)
        {
            Id = id;
            Obj = obj;
            Name = name;
            Attached = attached;
            Parts = parts;
        }

        public ushort Id { get; }
        public GameObject Obj { get; }
        public string Name { get; }
        public bool Attached { get; }
        public VisualPart[] Parts { get; }
        public bool Announced { get; set; }
        public bool IsShowing => Array.Exists(Parts, p => p.IsShowing);

        /// <summary>
        /// Remembers the place. One more message goes out after the tool stopped, so that a lost packet or the
        /// others' guess of where it was going does not leave it in the wrong spot.
        /// </summary>
        public bool HasMoved()
        {
            var place = Place.Of(Obj.transform);
            _still = place.IsSame(_place) ? _still + 1 : 0;
            _place = place;
            return _still < 5;
        }

        private int _still;

        public void WritePlace(NetDataWriter writer) => _place.Write(writer);
    }

    private sealed class Copy
    {
        private readonly SnapshotInterpolator _interpolator = new();
        private readonly ushort _player;
        private Place _latest;
        private Color _color;

        public Copy(ushort player, GameObject obj, VisualPart[] parts)
        {
            _player = player;
            Obj = obj;
            Parts = parts;
        }

        public GameObject Obj { get; }
        public VisualPart[] Parts { get; }

        public void Move(double time, Place place, double now)
        {
            _interpolator.Add(time, place.Position, now);
            _latest = place;
        }

        public void Apply(Place place)
        {
            var t = Obj.transform;
            t.position = place.Position;
            t.eulerAngles = place.Rotation;
            t.localScale = place.Scale;
        }

        public void Tint(Color color)
        {
            _color = color;
            foreach (var part in Parts) part.Tint(_player, color);
        }

        public void Update(double now)
        {
            var t = Obj.transform;
            t.position = _interpolator.Sample(now);
            t.rotation = Quaternion.Slerp(t.rotation, Quaternion.Euler(_latest.Rotation), 20f * Time.unscaledDeltaTime);
            t.localScale = _latest.Scale;

            var color = PlayerTint.Of(_player);
            if (color != _color) Tint(color);
            foreach (var part in Parts) part.KeepTint();
        }

        public void Finish()
        {
            if (!Obj) return;
            foreach (var part in Parts) part.Finish();
            Object.Destroy(Obj, FadeTime);
        }

        public void Destroy()
        {
            if (Obj) Object.Destroy(Obj);
        }
    }
}

/// <summary>What Hornet's own code spawns while it runs belongs to her tool.</summary>
[HarmonyPatch]
internal static class ToolThrowPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var name in new[] { "ThrowTool", "ActivateQuickening" })
        {
            var method = AccessTools.Method(typeof(HeroController), name);
            if (method != null) yield return method;
        }
    }

    private static void Prefix() => ToolSync.Throwing++;

    private static Exception? Finalizer(Exception? __exception)
    {
        ToolSync.Throwing--;
        return __exception;
    }
}

/// <summary>Tacks and empty cartridges are thrown by actions of their own.</summary>
[HarmonyPatch]
internal static class ToolFlingPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var name in new[] { "FlingObjectsFromGlobalPool", "FlingObjectsFromGlobalPoolV2", "FlingObjectsFromGlobalPoolV3", "FlingObjectsFromGlobalPoolVel" })
        {
            var method = AccessTools.TypeByName("HutongGames.PlayMaker.Actions." + name)?.GetMethod("OnEnter", Type.EmptyTypes);
            if (method != null) yield return method;
        }
    }

    private static void Prefix(FsmStateAction __instance, out FsmStateAction? __state)
    {
        __state = ToolSync.Flinging;
        ToolSync.Flinging = __instance;
    }

    private static Exception? Finalizer(Exception? __exception, FsmStateAction? __state)
    {
        ToolSync.Flinging = __state;
        return __exception;
    }
}

[HarmonyPatch(typeof(AudioSource), nameof(AudioSource.PlayOneShot), typeof(AudioClip), typeof(float))]
internal static class ToolSoundPatch
{
    private static void Prefix(AudioSource __instance, AudioClip clip, float volumeScale)
    {
        try
        {
            ToolSync.OnSound(__instance, clip, volumeScale);
        }
        catch (Exception e)
        {
            Log.Exception("ToolSoundPatch", e);
        }
    }
}

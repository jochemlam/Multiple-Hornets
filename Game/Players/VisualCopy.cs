using System;
using System.Collections.Generic;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Net;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MultipleHornetsMod.Game.Players;

/// <summary>
/// The parts of a prefab that can be seen or heard: every object with a sprite, particles or a sound, and what is
/// above it. Built from the prefab, so both games number the parts of a tool the same way.
/// </summary>
internal sealed class VisualTemplate
{
    public const int MaxParts = 200;

    private static readonly Dictionary<GameObject, VisualTemplate> Cache = new();

    private readonly List<Node> _nodes = new();

    /// <summary>False when the object has nothing to see, like the game's sound players.</summary>
    public bool IsVisible { get; private set; }

    public static VisualTemplate Of(GameObject prefab)
    {
        if (Cache.TryGetValue(prefab, out var template)) return template;

        // Hornet's own children are templates too, and they are gone after a trip to the menu.
        if (Cache.Count > 300) Cache.Clear();
        template = new VisualTemplate();
        template.Add(prefab.transform, -1, 0);
        Cache[prefab] = template;
        return template;
    }

    private bool Add(Transform t, int parent, int sibling)
    {
        if (_nodes.Count >= MaxParts) return false;

        var index = _nodes.Count;
        _nodes.Add(new Node(t.name, parent, sibling, Collections(t)));
        var used = parent < 0 || t.GetComponent<Renderer>() || t.GetComponent<AudioSource>();
        IsVisible |= t.GetComponent<Renderer>();

        for (var i = 0; i < t.childCount; i++)
        {
            // Things the game hung on Hornet while playing are not part of her prefab.
            var child = t.GetChild(i);
            if (!child.name.EndsWith("(Clone)", StringComparison.Ordinal)) used |= Add(child, index, i);
        }

        // Nothing was added below an unused object, so it is the last one.
        if (!used) _nodes.RemoveAt(index);
        return used;
    }

    /// <summary>The sprite collections a part can show, in the order of its animations.</summary>
    private static List<tk2dSpriteCollectionData> Collections(Transform t)
    {
        var result = new List<tk2dSpriteCollectionData>();
        var sprite = t.GetComponent<tk2dBaseSprite>();
        if (!sprite) return result;

        if (sprite.Collection) result.Add(sprite.Collection);
        var animator = t.GetComponent<tk2dSpriteAnimator>();
        if (!animator || !animator.Library || animator.Library.clips == null) return result;

        foreach (var clip in animator.Library.clips)
        {
            if (clip?.frames == null) continue;
            foreach (var frame in clip.frames)
            {
                if (frame?.spriteCollection && !result.Contains(frame!.spriteCollection)) result.Add(frame.spriteCollection);
            }
        }

        return result;
    }

    /// <summary>The same parts in an object made from this prefab. A part that is gone is left empty.</summary>
    public VisualPart[] Resolve(GameObject root)
    {
        var parts = new VisualPart[_nodes.Count];
        for (var i = 0; i < parts.Length; i++)
        {
            var node = _nodes[i];
            Transform? t = null;
            if (node.Parent < 0) t = root.transform;
            else if (parts[node.Parent].Transform is { } parent && parent)
            {
                if (node.Sibling < parent.childCount) t = parent.GetChild(node.Sibling);
                if (!t || t!.name != node.Name) t = parent.Find(node.Name);
            }

            var animated = false;
            for (var p = node.Parent; p >= 0 && !animated; p = _nodes[p].Parent)
            {
                animated = parts[p].Transform is { } above && above && above.GetComponent<Animator>();
            }

            parts[i] = new VisualPart(t, node.Collections, animated);
        }

        return parts;
    }

    private sealed class Node
    {
        public Node(string name, int parent, int sibling, List<tk2dSpriteCollectionData> collections)
        {
            Name = name;
            Parent = parent;
            Sibling = sibling;
            Collections = collections;
        }

        public string Name { get; }
        public int Parent { get; }
        public int Sibling { get; }
        public List<tk2dSpriteCollectionData> Collections { get; }
    }
}

/// <summary>One object of a tool: read in the game of its owner, written in the games of the others.</summary>
internal sealed class VisualPart
{
    private const byte FlagActive = 1;
    private const byte FlagShown = 2;
    private const byte FlagParticles = 4;
    private const byte FlagSound = 8;

    private const byte HasSprite = 1;
    private const byte HasAnimation = 2;
    private const byte HasPlace = 4;
    private const byte HasAlpha = 8;

    /// <summary>Hornet's body during some tools, an object of its own.</summary>
    private const string BodyName = "Tool Hornet";

    private readonly List<tk2dSpriteCollectionData> _collections;
    private readonly Renderer? _renderer;
    private readonly tk2dBaseSprite? _sprite;
    private readonly SpriteRenderer? _spriteRenderer;
    private readonly ParticleSystem? _particles;
    private readonly Animator? _animator;
    private readonly AudioSource? _audio;

    /// <summary>An animation above this part moves and fades it, in the copies as well.</summary>
    private readonly bool _animated;

    private State _sent;
    private Color? _tint;

    public VisualPart(Transform? transform, List<tk2dSpriteCollectionData> collections, bool animated)
    {
        Transform = transform;
        _animated = animated;
        _collections = collections;
        if (!transform) return;

        _renderer = transform!.GetComponent<Renderer>();
        _sprite = transform.GetComponent<tk2dBaseSprite>();
        _spriteRenderer = _renderer as SpriteRenderer;
        _particles = transform.GetComponent<ParticleSystem>();
        _animator = transform.GetComponent<Animator>();
        _audio = transform.GetComponent<AudioSource>();
    }

    public Transform? Transform { get; }

    /// <summary>True while a player looking at this part would see something.</summary>
    public bool IsShowing => Transform && Transform!.gameObject.activeInHierarchy &&
                             (_particles ? IsEmitting(_particles!) : _renderer && _renderer!.enabled);

    /// <summary>
    /// Writes what changed since the last time, or everything. Returns false when there is nothing to tell. A part that
    /// spins moves every frame, so places are left out most of the time.
    /// </summary>
    public bool Write(NetDataWriter writer, byte index, bool everything, bool places)
    {
        if (!Transform) return false;

        var state = Read(index == 0);
        if (!places && !everything)
        {
            state.Position = _sent.Position;
            state.Rotation = _sent.Rotation;
            state.Scale = _sent.Scale;
        }

        if (!everything && state.Equals(_sent)) return false;

        var content = (byte)((_sprite && (everything || state.Sprite != _sent.Sprite || state.Collection != _sent.Collection) ? HasSprite : 0) |
                             (_animator && state.Animation != 0 && (everything || state.Animation != _sent.Animation) ? HasAnimation : 0) |
                             (index != 0 && (everything || state.Position != _sent.Position || state.Rotation != _sent.Rotation || state.Scale != _sent.Scale) ? HasPlace : 0) |
                             (everything || state.Alpha != _sent.Alpha ? HasAlpha : 0));
        _sent = state;

        writer.Put(index);
        writer.Put(state.Flags);
        writer.Put(content);
        if ((content & HasAlpha) != 0) writer.Put(state.Alpha);
        if ((content & HasSprite) != 0)
        {
            writer.Put(state.Collection);
            writer.Put(state.Sprite);
        }

        if ((content & HasAnimation) != 0)
        {
            writer.Put(state.Animation);
            writer.Put(_animator!.isActiveAndEnabled ? _animator.GetCurrentAnimatorStateInfo(0).normalizedTime : 0f);
        }

        if ((content & HasPlace) != 0)
        {
            writer.Put(state.Position);
            writer.Put(state.Rotation);
            writer.Put(state.Scale);
        }

        return true;
    }

    private State Read(bool isRoot)
    {
        var t = Transform!;
        var state = new State { Alpha = 255 };
        if (t.gameObject.activeSelf) state.Flags |= FlagActive;
        if (_renderer && _renderer!.enabled) state.Flags |= FlagShown;
        if (_particles && IsEmitting(_particles!)) state.Flags |= FlagParticles;
        if (_audio && _audio!.loop && _audio.isPlaying) state.Flags |= FlagSound;

        if (_sprite)
        {
            state.Alpha = ToByte(_sprite!.color.a);
            state.Sprite = (ushort)_sprite.spriteId;
            state.Collection = (byte)Mathf.Clamp(_collections.IndexOf(_sprite.Collection), 0, 255);
        }
        else if (_spriteRenderer && !_animated) state.Alpha = ToByte(_spriteRenderer!.color.a);

        if (_animator && _animator!.isActiveAndEnabled && _animator.runtimeAnimatorController)
        {
            state.Animation = _animator.GetCurrentAnimatorStateInfo(0).fullPathHash;
        }

        // The place of the whole object is sent apart from its parts, many times a second.
        if (isRoot || _animated) return state;
        state.Position = Round(t.localPosition, 100f);
        state.Rotation = Round(t.localEulerAngles, 1f);
        state.Scale = Round(t.localScale, 100f);
        return state;
    }

    /// <summary>Reads a part's message and applies it. Has to read all of it, even when the part is missing here.</summary>
    public static void Apply(NetDataReader reader, VisualPart? part)
    {
        var flags = reader.GetByte();
        var content = reader.GetByte();
        var alpha = (content & HasAlpha) != 0 ? reader.GetByte() / 255f : 1f;
        byte collection = 0;
        ushort sprite = 0;
        int animation = 0;
        float animationTime = 0f;
        Vector3 position = default, rotation = default, scale = default;
        if ((content & HasSprite) != 0)
        {
            collection = reader.GetByte();
            sprite = reader.GetUShort();
        }

        if ((content & HasAnimation) != 0)
        {
            animation = reader.GetInt();
            animationTime = reader.GetFloat();
        }

        if ((content & HasPlace) != 0)
        {
            position = reader.GetVector3();
            rotation = reader.GetVector3();
            scale = reader.GetVector3();
        }

        if (part == null || !part.Transform) return;
        if ((content & HasPlace) != 0 && !part._animated && position.IsFinite() && rotation.IsFinite() && scale.IsFinite())
        {
            part.Transform!.localPosition = position;
            part.Transform.localEulerAngles = rotation;
            part.Transform.localScale = scale;
        }

        part.Transform!.gameObject.SetActive((flags & FlagActive) != 0);
        if (part._renderer && !part._particles) part._renderer!.enabled = (flags & FlagShown) != 0;

        if ((content & HasSprite) != 0 && part._sprite && collection < part._collections.Count)
        {
            var data = part._collections[collection];
            if (data && data.IsValidSpriteId(sprite)) part._sprite!.SetSprite(data, sprite);
        }

        if ((content & HasAlpha) != 0 && !(part._animated && part._spriteRenderer)) part.SetAlpha(alpha);

        if (animation != 0 && part._animator && part._animator!.isActiveAndEnabled && part._animator.HasState(0, animation))
        {
            part._animator.Play(animation, 0, float.IsNaN(animationTime) || float.IsInfinity(animationTime) ? 0f : animationTime);
        }

        if (part._particles)
        {
            var emits = (flags & FlagParticles) != 0;
            var emission = part._particles!.emission;
            emission.enabled = emits;
            if (emits && !part._particles.isEmitting) part._particles.Play(false);
            else if (!emits && part._particles.isEmitting) part._particles.Stop(false, ParticleSystemStopBehavior.StopEmitting);
        }

        if (part._audio && part._audio!.isActiveAndEnabled)
        {
            var plays = (flags & FlagSound) != 0;
            if (plays && !part._audio.isPlaying) part._audio.Play();
            else if (!plays && part._audio.loop && part._audio.isPlaying) part._audio.Stop();
        }
    }

    /// <summary>Gives this part of a copy the color of its player.</summary>
    public void Tint(ushort player, Color color)
    {
        if (!Transform || !_renderer) return;
        if (Transform!.name == BodyName)
        {
            // Only the cloak has the color, like on the rest of that Hornet.
            var painter = Transform.GetComponent<CloakPainter>();
            if (!painter) painter = Transform.gameObject.AddComponent<CloakPainter>();
            painter.PlayerId = player;
            return;
        }

        // Cuts a hole in the darkness around a light, its color means something else.
        if (Transform.name.IndexOf("vignette", StringComparison.OrdinalIgnoreCase) >= 0) return;

        _tint = color;
        if (_particles) PlayerTint.Apply(_particles!, color);
        else if (_sprite is tk2dSprite sprite) PlayerTint.Apply(sprite, color, sprite.color.a);
        else if (_spriteRenderer) PlayerTint.Apply(_spriteRenderer!, color, _spriteRenderer!.color.a);
    }

    /// <summary>The game's animations of effects write the color of their sprites every frame.</summary>
    public void KeepTint()
    {
        if (_tint is not { } tint || !_spriteRenderer) return;

        var color = _spriteRenderer!.color;
        if (color.r != tint.r || color.g != tint.g || color.b != tint.b) _spriteRenderer.color = new Color(tint.r, tint.g, tint.b, color.a);
    }

    private void SetAlpha(float alpha)
    {
        var color = _tint ?? Color.white;
        if (_sprite) _sprite!.color = new Color(color.r, color.g, color.b, alpha);
        else if (_spriteRenderer)
        {
            if (_tint == null) color = _spriteRenderer!.color;
            _spriteRenderer!.color = new Color(color.r, color.g, color.b, alpha);
        }
    }

    /// <summary>Some particles always run, and the game only opens and closes them.</summary>
    private static bool IsEmitting(ParticleSystem particles) => particles.isEmitting && particles.emission.enabled;

    /// <summary>The object is over: what is still in the air may fade out, the rest disappears.</summary>
    public void Finish()
    {
        if (_particles) _particles!.Stop(false, ParticleSystemStopBehavior.StopEmitting);
        else if (_renderer) _renderer!.enabled = false;
        if (_audio && _audio!.loop) _audio.Stop();
    }

    private static byte ToByte(float value) => (byte)(Mathf.Clamp01(value) * 255f + 0.5f);

    private static Vector3 Round(Vector3 v, float steps) =>
        new(Mathf.Round(v.x * steps) / steps, Mathf.Round(v.y * steps) / steps, Mathf.Round(v.z * steps) / steps);

    private struct State : IEquatable<State>
    {
        public byte Flags;
        public byte Alpha;
        public byte Collection;
        public ushort Sprite;
        public int Animation;
        public Vector3 Position;
        public Vector3 Rotation;
        public Vector3 Scale;

        public bool Equals(State o) => Flags == o.Flags && Alpha == o.Alpha && Collection == o.Collection && Sprite == o.Sprite &&
                                       Animation == o.Animation && Position == o.Position && Rotation == o.Rotation && Scale == o.Scale;
    }
}

/// <summary>Copies of the game's objects that can only be seen and heard.</summary>
internal static class VisualCopy
{
    private static readonly Dictionary<string, GameObject> Prefabs = new();
    private static readonly HashSet<string> Missing = new();

    /// <summary>
    /// A copy without anything that could act on this game: no scripts, no colliders, no physics. Which of its
    /// parts are active is up to the caller.
    /// </summary>
    public static GameObject Create(GameObject source, string name)
    {
        // Below a sleeping object nothing of the copy runs before it is taken out.
        var holder = new GameObject("Multiple Hornets Holder");
        holder.SetActive(false);
        try
        {
            var copy = Object.Instantiate(source, holder.transform, false);
            copy.name = name;

            // A glow over the whole screen is for the player who made it.
            foreach (var glow in copy.GetComponentsInChildren<FollowCamera>(true))
            {
                if (glow && glow.gameObject != copy) Object.DestroyImmediate(glow.gameObject);
            }

            // Some scripts need another one on the same object and can only go after it.
            for (var pass = 0; pass < 4; pass++)
            {
                var left = false;
                foreach (var script in copy.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (!script || script is tk2dBaseSprite || IsFade(script)) continue;
                    if (pass < 3 && IsNeeded(script))
                    {
                        left = true;
                        continue;
                    }

                    Object.DestroyImmediate(script);
                }

                if (!left) break;
            }

            foreach (var joint in copy.GetComponentsInChildren<Joint2D>(true)) Object.DestroyImmediate(joint);
            foreach (var collider in copy.GetComponentsInChildren<Collider2D>(true)) Object.DestroyImmediate(collider);
            foreach (var body in copy.GetComponentsInChildren<Rigidbody2D>(true)) Object.DestroyImmediate(body);
            foreach (var animator in copy.GetComponentsInChildren<Animator>(true)) animator.fireEvents = false;

            copy.transform.SetParent(null, false);
            Wake(copy);
            return copy;
        }
        finally
        {
            Object.Destroy(holder);
        }
    }

    /// <summary>
    /// The game's sprites cannot be changed before they were active once. Switching everything on for a moment, with
    /// particles and sounds held back, makes all of them ready.
    /// </summary>
    private static void Wake(GameObject copy)
    {
        var particles = Array.FindAll(copy.GetComponentsInChildren<ParticleSystem>(true), p => p.main.playOnAwake);
        var sounds = Array.FindAll(copy.GetComponentsInChildren<AudioSource>(true), a => a.playOnAwake);
        SetPlayOnAwake(particles, sounds, false);
        foreach (var t in copy.GetComponentsInChildren<Transform>(true)) t.gameObject.SetActive(true);
        SetPlayOnAwake(particles, sounds, true);
    }

    private static void SetPlayOnAwake(ParticleSystem[] particles, AudioSource[] sounds, bool value)
    {
        foreach (var p in particles)
        {
            var main = p.main;
            main.playOnAwake = value;
        }

        foreach (var sound in sounds) sound.playOnAwake = value;
    }

    /// <summary>The game's animations of effects fade them through these. They touch nothing but the sprites.</summary>
    private static bool IsFade(MonoBehaviour script) => script.GetType().Name.StartsWith("NestedFadeGroup", StringComparison.Ordinal);

    private static readonly Dictionary<Type, Type[]> Requirements = new();

    /// <summary>True while another script on the same object requires this one.</summary>
    private static bool IsNeeded(MonoBehaviour script)
    {
        var type = script.GetType();
        foreach (var other in script.GetComponents<MonoBehaviour>())
        {
            if (!other || other == script) continue;

            var otherType = other.GetType();
            if (!Requirements.TryGetValue(otherType, out var required))
            {
                var list = new List<Type>();
                foreach (RequireComponent r in otherType.GetCustomAttributes(typeof(RequireComponent), true))
                {
                    if (r.m_Type0 != null) list.Add(r.m_Type0);
                    if (r.m_Type1 != null) list.Add(r.m_Type1);
                    if (r.m_Type2 != null) list.Add(r.m_Type2);
                }

                Requirements[otherType] = required = list.ToArray();
            }

            foreach (var r in required)
            {
                if (r.IsAssignableFrom(type)) return true;
            }
        }

        return false;
    }

    /// <summary>A loaded prefab by name. All of them are looked up in one go, because the search is slow.</summary>
    public static GameObject? FindPrefab(string name)
    {
        if (Prefabs.TryGetValue(name, out var prefab) && prefab) return prefab;
        if (Missing.Contains(name)) return null;

        Search();
        if (Prefabs.TryGetValue(name, out prefab)) return prefab;

        Missing.Add(name);
        return null;
    }

    /// <summary>Does the slow search while a room loads, instead of when the first tool flies by.</summary>
    public static void Warm()
    {
        Missing.Clear();
        if (Prefabs.Count == 0) Search();
    }

    private static void Search()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Prefabs.Clear();
        foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (go.transform.parent || go.scene.IsValid()) continue;
            Prefabs[go.name] = go;
        }

        Log.Debug($"Found {Prefabs.Count} prefabs in {watch.ElapsedMilliseconds} ms");
    }

    public static bool IsFinite(this Vector3 v) =>
        !(float.IsNaN(v.x) || float.IsInfinity(v.x) || float.IsNaN(v.y) || float.IsInfinity(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.z));
}

/// <summary>
/// The color of a player on anything that is theirs. The game's own shader can recolor a sprite (it does so for poisoned
/// tools), which keeps the drawing and costs nothing.
/// </summary>
internal static class PlayerTint
{
    private const string RecolorKeyword = "RECOLOUR";

    /// <summary>Hornet's cloak, a bit brighter than in the game: for players who kept the original color.</summary>
    private static readonly Color DefaultColor = new(0.8f, 0.2f, 0.22f);

    public static Color Of(ushort playerId) =>
        OfCloak(Session.TryGetPlayer(playerId, out var player) ? player.CloakColor : CloakPixels.NoColor);

    public static Color OfCloak(int cloakColor) => cloakColor >= 0 ? CloakColors.ToUnityColor(cloakColor) : DefaultColor;

    public static void Apply(tk2dSprite sprite, Color color, float alpha)
    {
        sprite.EnableKeyword(RecolorKeyword);
        sprite.color = new Color(color.r, color.g, color.b, alpha);
    }

    public static void Apply(SpriteRenderer renderer, Color color, float alpha)
    {
        var material = renderer.sharedMaterial;
        if (material && material.shader.name == "Sprites/Default-ColorFlash") renderer.material.EnableKeyword(RecolorKeyword);
        renderer.color = new Color(color.r, color.g, color.b, alpha);
    }

    public static void Apply(ParticleSystem particles, Color color)
    {
        var main = particles.main;
        var alpha = main.startColor.mode == ParticleSystemGradientMode.Color ? main.startColor.color.a : 1f;
        main.startColor = new Color(color.r, color.g, color.b, alpha);
    }
}

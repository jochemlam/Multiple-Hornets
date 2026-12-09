using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Net;
using UnityEngine;

namespace MultipleHornetsMod.Game.Players;

/// <summary>
/// Hornet's thrown tools and silk skills are objects her FSMs spawn, so the other players never saw them. The thrower
/// names the spawn action (FSM, state, action index under Hornet) and the object's place and speed; the others spawn
/// the same prefab from the same action of their own Hornet as a visual-only copy: it cannot hurt enemies (the thrower's
/// real hit is already shared) and is removed after a few seconds. Effects attached to Hornet herself are left out.
/// Ported from the Silksong Co-op fork (HeroSpawnMirror, MIT, see THIRD-PARTY-NOTICES.md).
/// </summary>
internal static class HeroSpawnMirror
{
    private const float CopyLifetime = 8f;
    private static readonly List<(int Fsm, int State, int Action, GameObject Obj, int Frame)> Pending = new();
    private static readonly Dictionary<FsmStateAction, float> LastSpawnAt = new();
    private static readonly Dictionary<string, GameObject?> LoadedPrefabs = new();

    public static int Sent { get; private set; }
    public static int Copied { get; private set; }

    public static void Init()
    {
        Session.RegisterHandler(Msg.HeroSpawn, OnMessage);
        Session.RegisterServerModule(server => server.Register(Msg.HeroSpawn, (player, reader) =>
            server.BroadcastToScene(player.Scene, GameServer.BeginRelay(Msg.HeroSpawn, player, reader),
                Protocol.ChannelControl, DeliveryMethod.ReliableOrdered, player)));
    }

    /// <summary>Called for every object a running spawn action takes from the pool.</summary>
    public static void OnSpawned(FsmStateAction action, GameObject spawned)
    {
        if (!Session.IsConnected) return;
        var hero = HeroController.SilentInstance;
        var owner = action.Fsm?.GameObject;
        if (!hero || !owner || !owner!.transform.IsChildOf(hero!.transform)) return;
        if (spawned.transform.IsChildOf(hero.transform)) return;
        if (spawned.GetComponentInChildren<HealthManager>(true) != null) return;
        // Tools and skills only (they move or deal damage). Dust and other particle effects are spawned many times a
        // second while running. Silk Spear has neither at spawn time, so anything with a sprite counts too.
        if (spawned.GetComponent<Rigidbody2D>() == null && spawned.GetComponentInChildren<DamageEnemies>(true) == null
            && !Array.Exists(spawned.GetComponentsInChildren<Renderer>(true), r => r is not ParticleSystemRenderer)) return;
        // Repeating spawners fire many times a second; one copy per action per 0.3 s is plenty.
        if (LastSpawnAt.TryGetValue(action, out var last) && Time.unscaledTime - last < 0.3f) return;
        LastSpawnAt[action] = Time.unscaledTime;
        var fsms = hero.GetComponentsInChildren<PlayMakerFSM>(true);
        var fi = Array.FindIndex(fsms, f => f && f.Fsm == action.Fsm);
        var si = action.State == null ? -1 : Array.IndexOf(action.Fsm!.States, action.State);
        var ai = action.State == null ? -1 : Array.IndexOf(action.State.Actions, action);
        if (fi < 0 || fi > 255 || si < 0 || si > ushort.MaxValue || ai < 0 || ai > 255 || Pending.Count > 32) return;
        Pending.Add((fi, si, ai, spawned, Time.frameCount));
    }

    /// <summary>Sends a frame after the spawn: the tool's speed is usually set right after it.</summary>
    public static void Update()
    {
        for (var i = Pending.Count - 1; i >= 0; i--)
        {
            var p = Pending[i];
            if (p.Frame >= Time.frameCount) continue;
            Pending.RemoveAt(i);
            if (!p.Obj || !p.Obj.activeInHierarchy || !Session.IsConnected) continue;
            var t = p.Obj.transform;
            var rb = p.Obj.GetComponent<Rigidbody2D>();
            var v = rb ? rb.linearVelocity : Vector2.zero;
            var w = GameClient.Begin(Msg.HeroSpawn);
            w.Put((byte)p.Fsm);
            w.Put((ushort)p.State);
            w.Put((byte)p.Action);
            w.Put(PrefabName(p.Obj));
            w.Put(t.position);
            w.Put(t.eulerAngles.z);
            w.Put((Vector2)t.localScale);
            w.Put(v);
            Session.Client?.Send(w, Protocol.ChannelControl, DeliveryMethod.ReliableOrdered);
            Sent++;
        }

        if (Pending.Count > 0 && !Session.IsConnected) Pending.Clear();
    }

    private static void OnMessage(NetDataReader r)
    {
        r.GetUShort(); // sender, in this room (the server relays to the room only)
        int fi = r.GetByte(), si = r.GetUShort(), ai = r.GetByte();
        var name = r.GetSafeString(64);
        var pos = r.GetVector3();
        var rot = r.GetFloat();
        var scale = r.GetVector2();
        var v = r.GetVector2();
        if (!Finite(pos.x) || !Finite(pos.y) || !Finite(pos.z) || !Finite(rot) || !Finite(scale.x) || !Finite(scale.y) ||
            !Finite(v.x) || !Finite(v.y) || Mathf.Abs(scale.x) > 100f || Mathf.Abs(scale.y) > 100f) return;

        var hero = HeroController.SilentInstance;
        if (!hero) return;
        var fsms = hero!.GetComponentsInChildren<PlayMakerFSM>(true);
        if (fi >= fsms.Length || !fsms[fi]) return;
        var states = fsms[fi].FsmStates;
        if (si >= states.Length || ai >= states[si].Actions.Length) return;
        var prefab = PrefabOf(states[si].Actions[ai], name);
        if (!prefab) return;

        try
        {
            // Instantiate under an inactive holder so the copy's damage is off before anything runs.
            var holder = new GameObject("MultipleHornetsSpawnHolder");
            holder.SetActive(false);
            var copy = UnityEngine.Object.Instantiate(prefab!, holder.transform, false);
            // Trigger events still reach disabled scripts, so the damager is removed; if something requires it, the
            // copy gets no colliders at all.
            foreach (var d in copy.GetComponentsInChildren<DamageEnemies>(true)) UnityEngine.Object.DestroyImmediate(d);
            if (copy.GetComponentInChildren<DamageEnemies>(true) != null)
                foreach (var c in copy.GetComponentsInChildren<Collider2D>(true)) c.enabled = false;
            copy.transform.SetParent(null, false);
            UnityEngine.Object.Destroy(holder);
            copy.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, 0f, rot));
            copy.transform.localScale = new Vector3(scale.x, scale.y, copy.transform.localScale.z);
            copy.SetActive(true);
            var rb = copy.GetComponent<Rigidbody2D>();
            if (rb) rb.linearVelocity = v;
            UnityEngine.Object.Destroy(copy, CopyLifetime);
            Copied++;
        }
        catch (Exception e)
        {
            Log.Exception("HeroSpawnMirror", e);
        }
    }

    /// <summary>
    /// The prefab a spawn action uses: its GameObject field whose name matches; otherwise the loaded prefab asset with
    /// that name (an action that did not run here yet has no object in its variable).
    /// </summary>
    private static GameObject? PrefabOf(FsmStateAction action, string name)
    {
        GameObject? first = null;
        foreach (var f in action.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
        {
            var value = f.GetValue(action);
            var go = value is FsmGameObject fg ? fg.Value : value as GameObject;
            if (!go) continue;
            if (go!.name == name) return go;
            first ??= go;
        }

        // One search per name (a miss is cached too): FindObjectsOfTypeAll is slow.
        if (!LoadedPrefabs.TryGetValue(name, out var asset))
        {
            foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (g && g.name == name && !g.scene.IsValid() && g.transform.parent == null)
                {
                    asset = g;
                    break;
                }
            }

            LoadedPrefabs[name] = asset;
        }

        return asset ?? first;
    }

    private static string PrefabName(GameObject obj)
    {
        var n = obj.name;
        var i = n.IndexOf("(Clone)", StringComparison.Ordinal);
        n = (i >= 0 ? n.Substring(0, i) : n).Trim();
        return n.Length > 64 ? n.Substring(0, 64) : n;
    }

    private static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
}

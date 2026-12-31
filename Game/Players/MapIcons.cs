using System;
using System.Collections.Generic;
using GlobalEnums;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Net;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MultipleHornetsMod.Game.Players;

/// <summary>
/// The map also shows where the other players are. Everybody always reports their place on the map, so it does not
/// matter which rooms they have visited or what they have equipped. The quick map shows every player, ourselves
/// included, without a compass. On the full map whoever looks at it decides by their own compass, as they do for their
/// own icon.
/// </summary>
internal static class MapIcons
{
    private const float SendInterval = 0.5f;
    private const float RefreshInterval = 3f;
    private const string BobFsm = "Mapwalk Bob";
    private const string MazeScene = "DustMazeCompassMarker";

    /// <summary>How much of the cloak color an icon takes, a light tint keeps the drawing readable.</summary>
    private const float TintStrength = 0.6f;

    /// <summary>How close to the edge of the screen an icon may come, as a part of the screen.</summary>
    private const float EdgeMargin = 0.06f;

    private static readonly Dictionary<ushort, Vector2> Positions = new();
    private static readonly Dictionary<ushort, GameObject> Icons = new();

    private static Vector2 _lastSent;
    private static float _sendTimer;
    private static float _refreshTimer;
    private static bool _mapOpen;
    private static bool _quickMap;

    public static void Init()
    {
        Session.RegisterHandler(Msg.PlayerMapPosition, OnPlayerMapPosition);
        Session.Disconnected += RemoveAll;
        Session.PlayerLeft += player =>
        {
            Positions.Remove(player.Id);
            if (Icons.TryGetValue(player.Id, out var icon))
            {
                if (icon) Object.Destroy(icon);
                Icons.Remove(player.Id);
            }
        };
    }

    public static void Update()
    {
        if (!Session.IsConnected || !GameState.InGameplay) return;

        // The quick map slides and scales into view, and an icon at the edge of the screen has to stay there.
        if (_quickMap && GameManager.instance && GameManager.instance.gameMap) ShowIcons(GameManager.instance.gameMap);

        var dt = Time.unscaledDeltaTime;
        _refreshTimer -= dt;
        _sendTimer -= dt;
        if (_sendTimer > 0f) return;
        _sendTimer = SendInterval;

        // A position that got lost, or that a new player has not heard yet, would stay wrong while we stand still.
        if (!TryGetMapPosition(out var position) || (position == _lastSent && _refreshTimer > 0f)) return;

        _lastSent = position;
        _refreshTimer = RefreshInterval;

        var writer = GameClient.Begin(Msg.PlayerMapPosition);
        writer.Put(position);
        Session.Client?.Send(writer, Protocol.ChannelControl, DeliveryMethod.Sequenced);
    }

    public static void OnMapOpened(GameMap map, bool quickMap)
    {
        if (!Session.IsConnected) return;

        _mapOpen = true;
        _quickMap = quickMap;

        // The game moves our own icon along while this is set, and clears it when the map closes.
        if (quickMap && map.currentSceneObj)
        {
            map.displayingCompass = true;
            map.compassIcon.SetActive(true);
        }

        ShowIcons(map);
    }

    public static void OnMapClosed()
    {
        _mapOpen = false;
        _quickMap = false;
        foreach (var icon in Icons.Values)
        {
            if (icon) icon.SetActive(false);
        }
    }

    private static bool TryGetMapPosition(out Vector2 position)
    {
        position = default;

        var manager = GameManager.instance;
        var hero = HeroController.SilentInstance;
        var map = manager ? manager.gameMap : null;
        if (!hero || !map || manager!.IsInSceneTransition) return false;

        string sceneName;
        MapZone zone;
        if (!string.IsNullOrEmpty(map!.overriddenSceneName))
        {
            sceneName = map.overriddenSceneName;
            zone = map.overriddenSceneRegion;
        }
        else
        {
            sceneName = MazeController.NewestInstance && !MazeController.NewestInstance.IsCapScene ? MazeScene : manager.sceneName;
            zone = map.currentSceneMapZone;
        }

        map.GetSceneInfo(sceneName, zone, out var scene, out var sceneObject, out var scenePosition);
        if (!sceneObject) return false;

        position = map.GetMapPosition(hero!.transform.position, scene, sceneObject, scenePosition, map.currentSceneSize);
        return true;
    }

    private static void OnPlayerMapPosition(NetDataReader reader)
    {
        var id = reader.GetUShort();
        var position = reader.GetVector2();
        Positions[id] = position;

        var manager = GameManager.instance;
        if (_mapOpen && manager && manager.gameMap) ShowIcon(manager.gameMap, id, position);
    }

    private static void ShowIcons(GameMap map)
    {
        Tint(map.compassIcon, PlayerTint.OfCloak(CloakColors.Local));
        foreach (var pair in Positions) ShowIcon(map, pair.Key, pair.Value);
    }

    private static void ShowIcon(GameMap map, ushort id, Vector2 position)
    {
        var visible = (_quickMap || map.displayingCompass) && Session.TryGetPlayer(id, out var player) && player.Scene.Length > 0;

        // The map is rebuilt when a save is loaded, which takes the icons with it.
        if (!Icons.TryGetValue(id, out var icon) || !icon)
        {
            if (!visible) return;

            icon = CreateIcon(map);
            Icons[id] = icon;
        }

        Tint(icon, PlayerTint.Of(id));

        icon.transform.localPosition = new Vector3(position.x, position.y, map.compassIcon.transform.localPosition.z);
        if (_quickMap) KeepOnScreen(map, icon.transform);
        icon.SetActive(visible);
    }

    private static GameObject CreateIcon(GameMap map)
    {
        var icon = Object.Instantiate(map.compassIcon, map.transform);

        // The bob follows the walking hero, and these are not the local hero.
        var bob = icon.LocateMyFSM(BobFsm);
        if (bob) Object.Destroy(bob);

        return icon;
    }

    /// <summary>The quick map only shows the area we are in: a player outside of it is at the edge, on their side.</summary>
    private static void KeepOnScreen(GameMap map, Transform icon)
    {
        // The map lies far off to the side, with a camera of its own next to it.
        var rendering = map.transform.parent;
        var camera = rendering ? rendering.GetComponentInChildren<Camera>() : null;
        if (!camera) return;

        var point = camera!.WorldToViewportPoint(icon.position);
        var x = Mathf.Clamp(point.x, EdgeMargin, 1f - EdgeMargin);
        var y = Mathf.Clamp(point.y, EdgeMargin, 1f - EdgeMargin);
        if (x != point.x || y != point.y) icon.position = camera.ViewportToWorldPoint(new Vector3(x, y, point.z));
    }

    /// <summary>The icon is a tk2d sprite, white in the game.</summary>
    private static void Tint(GameObject icon, Color color)
    {
        var sprite = icon.GetComponent<tk2dBaseSprite>();
        if (!sprite) return;

        var tint = Color.Lerp(Color.white, color, TintStrength);
        tint.a = sprite.color.a;
        sprite.color = tint;
    }

    private static void RemoveAll()
    {
        foreach (var icon in Icons.Values)
        {
            if (icon) Object.Destroy(icon);
        }

        Icons.Clear();
        Positions.Clear();
        _mapOpen = false;
        _quickMap = false;

        var manager = GameManager.SilentInstance;
        if (manager && manager.gameMap && manager.gameMap.compassIcon) Tint(manager.gameMap.compassIcon, Color.white);
    }
}

[HarmonyPatch(typeof(GameMap), nameof(GameMap.PositionCompassAndCorpse))]
internal static class MapOpenedPatch
{
    private static void Postfix(GameMap __instance)
    {
        try
        {
            MapIcons.OnMapOpened(__instance, false);
        }
        catch (Exception e)
        {
            Log.Exception("MapOpenedPatch", e);
        }
    }
}

/// <summary>The quick map does not go through PositionCompassAndCorpse.</summary>
[HarmonyPatch(typeof(GameMap), nameof(GameMap.TryOpenQuickMap))]
internal static class QuickMapOpenedPatch
{
    private static void Postfix(GameMap __instance, bool __result)
    {
        if (!__result) return;

        try
        {
            MapIcons.OnMapOpened(__instance, true);
        }
        catch (Exception e)
        {
            Log.Exception("QuickMapOpenedPatch", e);
        }
    }
}

[HarmonyPatch(typeof(GameMap), nameof(GameMap.CloseQuickMap))]
internal static class MapClosedPatch
{
    private static void Postfix() => MapIcons.OnMapClosed();
}

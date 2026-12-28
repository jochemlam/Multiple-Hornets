using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;
using UnityEngine;

namespace MultipleHornetsMod.Sync.World;

/// <summary>
/// What a wish asks to collect counts for everybody, whoever picks it up. The enemy that dropped it died in every game
/// and left its drop in every game, so the same find lies there once per player: taking one takes away the others.
/// Two players can also grab theirs before they hear from each other. Every find therefore tells which finds of the
/// others its player knew of, one that was not known yet is the same find and does not count again.
/// </summary>
internal static class WishItems
{
    /// <summary>Far longer than a message travels. Later, a find the other did not know of is one they missed.</summary>
    private const float CrossingSeconds = 10f;

    private static readonly FieldInfo GlobPickedUp = AccessTools.Field(typeof(LifebloodGlob), "PickedUp");

    private static readonly HashSet<CollectableItem> Items = new();
    private static readonly List<Find> Finds = new();
    private static readonly Dictionary<ushort, int> Known = new();

    /// <summary>Pickups our hero was already reaching for when a teammate got the item.</summary>
    private static readonly HashSet<CollectableItemPickup> Taken = new();

    /// <summary>Things of this room that come back after a rest, already emptied by a teammate.</summary>
    private static readonly HashSet<string> TakenPlaces = new();
    private static string _placesScene = "";

    public static void Reset()
    {
        Finds.Clear();
        Known.Clear();
        Taken.Clear();
        TakenPlaces.Clear();
    }

    public static bool Contains(CollectableItem item)
    {
        if (Items.Count == 0) FindItems();
        return Items.Contains(item);
    }

    public static bool WasTaken(CollectableItemPickup? pickup) => pickup && Taken.Contains(pickup!);

    public static bool WasTaken(string place) => _placesScene == GameState.CurrentScene && TakenPlaces.Contains(place);

    public static void Forget(CollectableItemPickup? pickup)
    {
        if (pickup) Taken.Remove(pickup!);
    }

    public static void Report(CollectableItem item, int amount, int number, Vector2 position, string place)
    {
        var scene = GameState.CurrentScene;
        Finds.Add(new Find(Session.LocalId, number, item, scene));

        var known = string.Join(",", Known.Select(pair => $"{pair.Key}:{pair.Value}"));
        var extra = string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2:0.#}|{3:0.#}|{4}|{5}", item.name, scene, position.x, position.y, known, place);
        if (extra.Length > WorldEntry.MaxText) extra = extra.Substring(0, extra.Length - place.Length);
        WorldSync.Changes.Report($"{WorldKeys.GiftWish}{Session.LocalId}:{number}", amount, WorldCategory.Items, extra);
    }

    public static string? Apply(WorldEntry entry)
    {
        var id = entry.Key.Substring(WorldKeys.GiftWish.Length).Split(':');
        var parts = entry.Extra.Split('|');
        if (id.Length != 2 || !ushort.TryParse(id[0], out var player) || !int.TryParse(id[1], out var number)) return null;
        if (parts.Length < 6 || !TryParse(parts[2], out var x) || !TryParse(parts[3], out var y)) return null;

        var item = CollectableItemManager.GetItemByName(parts[0]);
        if (!item) return null;

        Known[player] = number;
        Finds.RemoveAll(find => Time.realtimeSinceStartup - find.Time > CrossingSeconds);

        var knew = new HashSet<string>(parts[4].Split(','));
        foreach (var find in Finds)
        {
            if (find.Player == player || find.Item != item || find.Scene != parts[1] || KnewOf(knew, find) || !find.SameAs.Add(player)) continue;

            Log.Debug($"Player {player} took the same {item.name} as player {find.Player}, it counts once");
            return null;
        }

        Finds.Add(new Find(player, number, item, parts[1]));
        if (parts[1] == GameState.CurrentScene)
        {
            // The place holds a divider itself (room|object).
            var place = string.Join("|", parts.Skip(5));
            if (place.Length == 0) TakeOurs(item, new Vector2(x, y));
            else TakePlace(place);
        }

        item.Collect(entry.Value, showPopup: true);
        return $"found {item.GetPopupName()}";
    }

    private static bool KnewOf(HashSet<string> knew, Find find)
    {
        var prefix = find.Player + ":";
        return knew.Any(entry => entry.StartsWith(prefix) && int.TryParse(entry.Substring(prefix.Length), out var last) && last >= find.Number);
    }

    private static bool TryParse(string text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static void TakePlace(string place)
    {
        if (_placesScene != GameState.CurrentScene) TakenPlaces.Clear();
        _placesScene = GameState.CurrentScene;
        TakenPlaces.Add(place);
    }

    /// <summary>
    /// Bodies and drops land somewhere else in every game, so it is the closest one. If that belonged to another enemy,
    /// the others still have that enemy's left: the count stays right.
    /// </summary>
    private static void TakeOurs(CollectableItem item, Vector2 position)
    {
        var pickup = Object.FindObjectsByType<CollectableItemPickup>(FindObjectsSortMode.None)
            .Where(p => Gives(p.Item, item) && !p.persistent && string.IsNullOrEmpty(p.playerDataBool) && !p.activatedRead && !Taken.Contains(p))
            .OrderBy(p => Vector2.Distance(p.transform.position, position)).FirstOrDefault();
        var body = Object.FindObjectsByType<CorpseItems>(FindObjectsSortMode.None)
            .Where(b => b.pickupItems != null && b.pickupItems.Any(single => Gives(single.Item, item)))
            .OrderBy(b => Vector2.Distance(b.transform.position, position)).FirstOrDefault();

        if (pickup && (!body || Vector2.Distance(pickup!.transform.position, position) <= Vector2.Distance(body!.transform.position, position)))
        {
            // Our hero is bending over it: switched off now, she would never get up again.
            if (pickup!.pickupRoutine != null) Taken.Add(pickup);
            else pickup.gameObject.Recycle();
            return;
        }

        if (!body)
        {
            // Lifeblood that an enemy left behind heals whoever touches it, only what it holds for the wish is gone.
            var glob = Object.FindObjectsByType<LifebloodGlob>(FindObjectsSortMode.None)
                .Where(g => g.isPlinkActive && !g.broken && g.pickup == item)
                .OrderBy(g => Vector2.Distance(g.transform.position, position)).FirstOrDefault();
            if (!glob) return;

            GlobPickedUp.SetValue(glob, null);
            glob!.ShowPlink(false);
            return;
        }

        body!.pickupItems.RemoveAt(body.pickupItems.FindIndex(single => Gives(single.Item, item)));
        if (body.pickupItems.Count > 0) return;

        body.DeactivatePickup();
        if (body.pickupEffect) body.pickupEffect.SetActive(false);
    }

    /// <summary>Bodies mostly carry the wish itself, which hands out what it asks for.</summary>
    private static bool Gives(SavedItem carried, CollectableItem item) => carried switch
    {
        FullQuestBase quest => quest.Targets.Any(target => target.Counter == item),
        SubQuest step => step.GetCurrent().TargetCounter == item,
        _ => carried == item,
    };

    private static void FindItems()
    {
        foreach (var quest in QuestManager.GetAllQuests().OfType<FullQuestBase>())
        {
            foreach (var target in quest.Targets) Add(target.Counter);
            if (quest is not MainQuest main) continue;

            foreach (var first in main.SubQuests)
            {
                for (var step = first; step; step = step.GetNext()) Add(step.TargetCounter);
            }
        }
    }

    private static void Add(QuestTargetCounter? counter)
    {
        // Courier goods belong to whoever carries them.
        if (counter is CollectableItem item and not DeliveryQuestItem) Items.Add(item);
    }

    private sealed class Find
    {
        public Find(ushort player, int number, CollectableItem item, string scene)
        {
            Player = player;
            Number = number;
            Item = item;
            Scene = scene;
        }

        public ushort Player { get; }
        public int Number { get; }
        public CollectableItem Item { get; }
        public string Scene { get; }
        public float Time { get; } = UnityEngine.Time.realtimeSinceStartup;

        /// <summary>Whose find turned out to be this same one.</summary>
        public HashSet<ushort> SameAs { get; } = new();
    }
}

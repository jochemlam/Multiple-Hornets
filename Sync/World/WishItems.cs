using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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

    private static readonly HashSet<CollectableItem> Items = new();
    private static readonly List<Find> Finds = new();
    private static readonly Dictionary<ushort, int> Known = new();

    /// <summary>Pickups our hero was already reaching for when a teammate got the item.</summary>
    private static readonly HashSet<CollectableItemPickup> Taken = new();

    public static void Reset()
    {
        Finds.Clear();
        Known.Clear();
        Taken.Clear();
    }

    public static bool Contains(CollectableItem item)
    {
        if (Items.Count == 0) FindItems();
        return Items.Contains(item);
    }

    public static bool WasTaken(CollectableItemPickup? pickup) => pickup && Taken.Contains(pickup!);

    public static void Forget(CollectableItemPickup? pickup)
    {
        if (pickup) Taken.Remove(pickup!);
    }

    public static void Report(CollectableItem item, int amount, int number, Vector2 position)
    {
        var scene = GameState.CurrentScene;
        Finds.Add(new Find(Session.LocalId, number, item, scene));

        var known = string.Join(",", Known.Select(pair => $"{pair.Key}:{pair.Value}"));
        var extra = string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2:0.#}|{3:0.#}|{4}", item.name, scene, position.x, position.y, known);
        WorldSync.Changes.Report($"{WorldKeys.GiftWish}{Session.LocalId}:{number}", amount, WorldCategory.Items, extra);
    }

    public static string? Apply(WorldEntry entry)
    {
        var id = entry.Key.Substring(WorldKeys.GiftWish.Length).Split(':');
        var parts = entry.Extra.Split('|');
        if (id.Length != 2 || !ushort.TryParse(id[0], out var player) || !int.TryParse(id[1], out var number)) return null;
        if (parts.Length != 5 || !TryParse(parts[2], out var x) || !TryParse(parts[3], out var y)) return null;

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
        if (parts[1] == GameState.CurrentScene) TakeOurs(item, new Vector2(x, y));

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

        if (!body) return;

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

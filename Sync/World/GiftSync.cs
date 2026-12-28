using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;

namespace MultipleHornetsMod.Sync.World;

/// <summary>
/// Inventory items (keys, key items, crafting materials, wish items, mementos...) are counted, so they are shared
/// as "player got N of item X" events. Where an item came from decides how it is shared:
/// <list type="bullet">
/// <item>A world pickup is tied to that pickup, so it is shared once and late joiners get it too.</item>
/// <item>A unique item is shared once.</item>
/// <item>What a wish asks to collect counts for everybody, once per find (<see cref="WishItems"/>).</item>
/// <item>Other enemy drops, repeatable purchases and courier deliveries stay personal, everyone gets their own.</item>
/// <item>Anything else (NPC gifts, wish rewards) is shared live.</item>
/// </list>
/// </summary>
internal static class GiftSync
{
    /// <summary>Turns rosaries into strings of them whenever somebody pays for it, a gift would be free money.</summary>
    private const string RosaryMachine = "rosary_string_machine";

    private static readonly HashSet<string> Handled = new();
    private static readonly HashSet<string> FromTeammates = new();
    private static CollectableItemPickup? _pickup;
    private static PersistentBoolItem? _fsmSource;
    private static bool _paidForByCollector;
    private static CorpseItems? _body;
    private static ShopItem? _shop;
    private static bool _catchUp;

    /// <summary>Starts at the clock: a player who restarts the game gets the same id, and their gifts are new ones.</summary>
    private static int _counter = (int)(DateTime.UtcNow - new DateTime(2026, 1, 1)).TotalSeconds;

    public static IWorldDomain Domain { get; } = new GiftDomain();

    public static void BeginCatchUp() => _catchUp = true;

    public static void EndCatchUp() => _catchUp = false;

    public static void OnPickupStart(CollectableItemPickup pickup)
    {
        _pickup = pickup;
        if (!string.IsNullOrEmpty(pickup.playerDataBool))
        {
            PlayerDataDomain.Instance?.LearnBool(pickup.playerDataBool, WorldCategory.Items);
        }
    }

    public static void OnPickupEnd()
    {
        WishItems.Forget(_pickup);
        _pickup = null;
    }

    public static void OnFsmCollectStart(Fsm fsm)
    {
        _fsmSource = BerrySync.FindSource(fsm);
        _paidForByCollector = fsm.GameObject && fsm.GameObject.name.Contains(RosaryMachine);
    }

    public static void OnFsmCollectEnd()
    {
        _fsmSource = null;
        _paidForByCollector = false;
    }

    public static void OnCorpseLootStart(CorpseItems body) => _body = body;

    public static void OnCorpseLootEnd() => _body = null;

    public static void OnShopStart(ShopItem shop)
    {
        _shop = shop;
        var domain = PlayerDataDomain.Instance;
        if (domain == null) return;

        domain.LearnBool(shop.playerDataBoolName, WorldCategory.Items);
        if (shop.setExtraPlayerDataBools == null) return;

        foreach (var extra in shop.setExtraPlayerDataBools) domain.LearnBool(extra, WorldCategory.Items);
    }

    public static void OnShopEnd() => _shop = null;

    public static void OnCollected(CollectableItem item, int gained)
    {
        if (gained <= 0 || WorldSync.IsApplying || !WorldSync.IsActive) return;

        if (IsWishFind(item))
        {
            var source = _body ? _body!.transform : _pickup ? _pickup!.transform : HeroController.instance.transform;
            WishItems.Report(item, gained, _counter++, source.position, Place ? PersistentKey(Place!) : "");
            return;
        }

        var key = GiftKey(item);
        if (key == null) return;

        Handled.Add(key);
        WorldSync.Changes.Report(key, gained, WorldCategory.Items, item.name);
    }

    /// <summary>
    /// Two players can pick up their own copy of the same thing at once. Whoever hears from the other first already has
    /// it by then, and the pickup in their hands must not count a second time. Only for what never comes back.
    /// </summary>
    public static bool TeammateGotIt()
    {
        if (WorldSync.IsApplying || !WorldSync.IsActive) return false;
        if (WishItems.WasTaken(_pickup) || (Place && WishItems.WasTaken(PersistentKey(Place!)))) return true;

        var key = OnceOnlyKey();
        return key != null && FromTeammates.Contains(key);
    }

    /// <summary>The place in the world that remembers this pickup.</summary>
    private static PersistentBoolItem? Place => _fsmSource ? _fsmSource : _pickup ? _pickup!.persistent : null;

    /// <summary>What has a place of its own in the world and never comes back there is already shared once by that.</summary>
    private static bool IsWishFind(CollectableItem item) =>
        !item.IsUnique && !_paidForByCollector && WishItems.Contains(item) &&
        !(Place && !Place!.GetIsSemiPersistent()) &&
        !(_pickup && !string.IsNullOrEmpty(_pickup!.playerDataBool)) &&
        !(_shop && !string.IsNullOrEmpty(_shop!.playerDataBoolName));

    private static string? OnceOnlyKey()
    {
        var persistent = Place;
        if (persistent) return persistent!.GetIsSemiPersistent() ? null : PersistentKey(persistent);

        return _pickup && !string.IsNullOrEmpty(_pickup!.playerDataBool) ? WorldKeys.GiftPlayerDataPickup + _pickup.playerDataBool : null;
    }

    private static string PersistentKey(PersistentBoolItem persistent)
    {
        var data = persistent.ItemData;
        return $"{WorldKeys.GiftPickup}{data.SceneName}|{data.ID}";
    }

    private static string? GiftKey(CollectableItem item)
    {
        // A delivery belongs to the wish of whoever carries it, and those stay personal too.
        if (_paidForByCollector || item is DeliveryQuestItem) return null;

        // The body lies in every game and everyone searches their own, sharing it as well counts one enemy twice.
        if (_body) return item.IsUnique ? WorldKeys.GiftUnique + item.name : null;

        if (_fsmSource) return PersistentKey(_fsmSource!);

        if (_pickup)
        {
            var persistent = _pickup!.persistent;
            if (persistent) return PersistentKey(persistent);

            if (!string.IsNullOrEmpty(_pickup.playerDataBool)) return WorldKeys.GiftPlayerDataPickup + _pickup.playerDataBool;
            if (item.IsUnique) return WorldKeys.GiftUnique + item.name;

            // Enemy drops and pickups that come back: everyone collects their own.
            return null;
        }

        if (_shop)
        {
            if (item.IsUnique) return WorldKeys.GiftUnique + item.name;
            if (!string.IsNullOrEmpty(_shop!.playerDataBoolName)) return WorldKeys.GiftPlayerDataPickup + _shop.playerDataBoolName;

            // Repeatable purchases cost each player their own money.
            return null;
        }

        return item.IsUnique ? WorldKeys.GiftUnique + item.name : $"{WorldKeys.Gift}e:{Session.LocalId}:{_counter++}";
    }

    private sealed class GiftDomain : IWorldDomain
    {
        public bool Handles(string key) => key.StartsWith(WorldKeys.Gift);

        public void Reset()
        {
            Handled.Clear();
            FromTeammates.Clear();
            WishItems.Reset();
        }

        public void CaptureAll(WorldReporter reporter)
        {
        }

        public void Poll(WorldReporter reporter)
        {
        }

        public string? Apply(WorldEntry entry)
        {
            if (entry.Value <= 0 || !Handled.Add(entry.Key)) return null;
            if (entry.Key.StartsWith(WorldKeys.GiftWish)) return WishItems.Apply(entry);

            var item = CollectableItemManager.GetItemByName(entry.Extra);
            if (!item) return null;

            if (entry.Key.StartsWith(WorldKeys.GiftUnique) && !item.CanGetMore()) return null;
            if (_catchUp && AlreadyCollectedInOwnSave(entry.Key)) return null;

            FromTeammates.Add(entry.Key);
            item.Collect(entry.Value, showPopup: !WorldSync.IsCatchingUp);
            return $"found {item.GetPopupName()}";
        }

        /// <summary>
        /// During catch-up our save is still untouched, so a pickup that is marked as taken there was taken by us
        /// and its item is already in our inventory.
        /// </summary>
        private static bool AlreadyCollectedInOwnSave(string key)
        {
            if (key.StartsWith(WorldKeys.GiftPickup))
            {
                var body = key.Substring(WorldKeys.GiftPickup.Length);
                var split = body.IndexOf('|');
                return split > 0 && SceneData.instance.PersistentBools.GetValueOrDefault(body.Substring(0, split), body.Substring(split + 1));
            }

            if (key.StartsWith(WorldKeys.GiftPlayerDataPickup))
            {
                var name = key.Substring(WorldKeys.GiftPlayerDataPickup.Length);
                var field = AccessTools.Field(typeof(PlayerData), name);
                return field != null && field.FieldType == typeof(bool) && (bool)field.GetValue(PlayerData.instance);
            }

            return false;
        }
    }
}

[HarmonyPatch(typeof(CollectableItemPickup), "DoPickupAction")]
internal static class PickupActionPatch
{
    private static void Prefix(CollectableItemPickup __instance)
    {
        try
        {
            GiftSync.OnPickupStart(__instance);
        }
        catch (Exception e)
        {
            Log.Exception("PickupActionPatch", e);
        }
    }

    private static void Finalizer() => GiftSync.OnPickupEnd();
}

[HarmonyPatch(typeof(CollectableItemCollect), "DoAction")]
internal static class FsmCollectPatch
{
    private static void Prefix(CollectableItemCollect __instance)
    {
        try
        {
            GiftSync.OnFsmCollectStart(__instance.Fsm);
        }
        catch (Exception e)
        {
            Log.Exception("FsmCollectPatch", e);
        }
    }

    private static void Finalizer() => GiftSync.OnFsmCollectEnd();
}

[HarmonyPatch(typeof(CorpseItems), "DoPickupItems")]
internal static class CorpseLootPatch
{
    private static void Prefix(CorpseItems __instance) => GiftSync.OnCorpseLootStart(__instance);

    private static void Finalizer() => GiftSync.OnCorpseLootEnd();
}

[HarmonyPatch(typeof(ShopItem), nameof(ShopItem.SetPurchased))]
internal static class ShopPurchasePatch
{
    private static void Prefix(ShopItem __instance)
    {
        try
        {
            GiftSync.OnShopStart(__instance);
        }
        catch (Exception e)
        {
            Log.Exception("ShopPurchasePatch", e);
        }
    }

    private static void Finalizer() => GiftSync.OnShopEnd();
}

[HarmonyPatch(typeof(CollectableItem), nameof(CollectableItem.Collect))]
internal static class CollectableCollectPatch
{
    private static bool Prefix(CollectableItem __instance, out int __state)
    {
        __state = -1;
        try
        {
            if (GiftSync.TeammateGotIt())
            {
                Log.Debug($"Pickup of {__instance.name} does not count, a teammate was first");
                return false;
            }

            __state = __instance.CollectedAmount;
        }
        catch (Exception e)
        {
            Log.Exception("CollectableCollectPatch.Prefix", e);
        }

        return true;
    }

    private static void Postfix(CollectableItem __instance, int __state)
    {
        if (__state < 0) return;

        try
        {
            GiftSync.OnCollected(__instance, __instance.CollectedAmount - __state);
        }
        catch (Exception e)
        {
            Log.Exception("CollectableCollectPatch.Postfix", e);
        }
    }
}

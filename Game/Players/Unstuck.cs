using System;
using HutongGames.PlayMaker;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Sync.World;
using UnityEngine;

namespace MultipleHornetsMod.Game.Players;

/// <summary>
/// A way out when Hornet cannot move any more (real tests of the Silksong Co-op fork: stuck with the map open on a bench,
/// unable to get off a bench, held after another player's shop talk). Undoes everything that can hold her: a mirrored
/// conversation, the map/inventory, a roar lock, sitting on a bench, held input and lost control. Button in the F5 menu.
/// Ported from the Silksong Co-op fork (Unstuck, MIT, see THIRD-PARTY-NOTICES.md).
/// </summary>
internal static class Unstuck
{
    private static float _nextCheck, _badFor;
    private static PlayMakerFSM? _inventory;

    public static void Self(string why)
    {
        var hero = HeroController.SilentInstance;
        var gm = GameManager.instance;
        var pd = PlayerData.instance;
        if (!hero || !gm || pd == null || hero!.cState.dead || Cocoon.IsDown) return;
        Log.Info($"[Unstuck] {why}: control {(hero.controlReqlinquished ? "held" : "free")}, inventory {pd.isInventoryOpen}, bench {pd.atBench}, {Describe()}");
        ResetInput(why);
        DialogueMirror.Reset();
        try { DialogueBox.EndConversation(true, null); }
        catch (Exception e) { Log.Exception("Unstuck.EndConversation", e); }

        if (pd.isInventoryOpen)
        {
            pd.isInventoryOpen = false;
            gm.SetIsInventoryOpen(false);
        }

        var inventory = InventoryFsm();
        if (inventory)
        {
            // A menu that refuses to close ("Do Not Close" stuck): close it the game's own way (unfreezes the view).
            var keep = inventory!.FsmVariables.FindFsmBool("Do Not Close");
            if (keep != null) keep.Value = false;
            if (inventory.ActiveStateName != "Closed") inventory.SendEvent("INVENTORY CANCEL");
            if (inventory.ActiveStateName == "Closed") SetOpen(inventory, false);
        }

        foreach (var fsm in hero.GetComponents<PlayMakerFSM>())
            if (fsm && fsm.FsmName == "Map Control" && fsm.ActiveStateName != "Inactive") TrySetState(fsm, "Inactive");
        FSMUtility.SendEventToGameObject(hero.gameObject, "ROAR EXIT", false);
        if (gm.IsGamePaused()) gm.StartCoroutine(gm.PauseGameToggle(false));

        // Sitting on a bench: let the bench stand her up its own way (it hands control back itself).
        var bench = RestingBench();
        if (bench)
        {
            bench!.SendEvent("GET UP");
            return;
        }

        if (pd.atBench) pd.atBench = false;
        hero.RegainControl();
        hero.StartAnimationControl();
        hero.AffectedByGravity(true);
    }

    /// <summary>
    /// A bench refuses every way of getting up while the inventory's own "Open" flag is set, and only the inventory
    /// clears it. Its "NO INV" route goes back to Closed without clearing it (and without clearing isInventoryOpen,
    /// which keeps all input away in co-op, see CoopPauseHooks). Inventory closed but still marked open: clear it.
    /// </summary>
    public static void Update()
    {
        if (Time.unscaledTime < _nextCheck) return;
        _nextCheck = Time.unscaledTime + 1f;
        var inventory = InventoryFsm();
        var pd = PlayerData.instance;
        var gm = GameManager.instance;
        if (!inventory || pd == null || !gm || inventory!.ActiveStateName != "Closed" || !(IsOpen(inventory) || pd.isInventoryOpen))
        {
            _badFor = 0f;
            return;
        }

        _badFor += 1f;
        if (_badFor < 2f) return;
        _badFor = 0f;
        Log.Warn($"[Unstuck] Inventory closed but still marked open (isInventoryOpen {pd.isInventoryOpen}, bench {pd.atBench}): cleared. {Describe()}");
        SetOpen(inventory, false);
        if (pd.isInventoryOpen) gm.SetIsInventoryOpen(false);
        pd.disablePause = false;
        var hero = HeroController.SilentInstance;
        if (hero && !hero!.cState.dead && hero.controlReqlinquished && !pd.atBench && !DialogueMirror.InConversation && !Cocoon.IsDown)
        {
            hero.RegainControl();
            hero.StartAnimationControl();
        }
    }

    /// <summary>
    /// Clears all held input. The Steam overlay (Shift+Tab) takes the release of Tab, the map key: Tab stayed held and the
    /// map open for good after joining through the overlay.
    /// </summary>
    public static void ResetInput(string why)
    {
        try
        {
            Input.ResetInputAxes();
            InControl.InputManager.ClearInputState();
            InputHandler.Instance?.inputActions?.ClearInputState();
            Log.Info($"[Unstuck] Input cleared ({why})");
        }
        catch (Exception e)
        {
            Log.Warn($"[Unstuck] Input clear failed: {e.Message}");
        }
    }

    private static string Describe()
    {
        var inventory = InventoryFsm();
        var bench = AnyBench();
        var inv = inventory ? $"{inventory!.ActiveStateName}/open={IsOpen(inventory)}/doNotClose={inventory.FsmVariables.FindFsmBool("Do Not Close")?.Value == true}" : "-";
        return $"inv={inv} bench={(bench ? bench!.ActiveStateName : "-")}";
    }

    private static PlayMakerFSM? InventoryFsm()
    {
        if (_inventory) return _inventory;
        try
        {
            var top = GameObject.FindGameObjectWithTag("Inventory Top");
            if (top)
                foreach (var fsm in top.GetComponents<PlayMakerFSM>())
                    if (fsm && fsm.FsmName == "Inventory Control") return _inventory = fsm;
        }
        catch (UnityException)
        {
            // The tag does not exist before the game's cameras are loaded.
        }

        return null;
    }

    private static bool IsOpen(PlayMakerFSM inventory) => inventory.FsmVariables.FindFsmBool("Open")?.Value == true;

    private static void SetOpen(PlayMakerFSM inventory, bool value)
    {
        var flag = inventory.FsmVariables.FindFsmBool("Open");
        if (flag != null) flag.Value = value;
    }

    private static PlayMakerFSM? AnyBench()
    {
        PlayMakerFSM? any = null;
        foreach (var fsm in UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None))
        {
            if (!fsm || fsm.FsmName != "Bench Control") continue;
            if (fsm.ActiveStateName == "Resting") return fsm;
            any ??= fsm;
        }

        return any;
    }

    private static PlayMakerFSM? RestingBench()
    {
        var bench = AnyBench();
        return bench && bench!.ActiveStateName == "Resting" ? bench : null;
    }

    private static void TrySetState(PlayMakerFSM fsm, string state)
    {
        try { fsm.Fsm.SetState(state); }
        catch (Exception e) { Log.Warn($"[Unstuck] {fsm.FsmName} could not go to {state}: {e.Message}"); }
    }
}

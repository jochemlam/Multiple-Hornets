using System;
using HarmonyLib;
using MultipleHornetsMod.Core;
using MultipleHornetsMod.Game;

namespace MultipleHornetsMod.Game.Players
{
    /// <summary>
    /// Fork: in co-op the pause menu and the inventory no longer stop time. Both go through
    /// GameManager.SetPausedState(true), which sets the time scale to 0 and mutes the world; with a
    /// partner connected that froze one game while the other kept running (desync) and made the
    /// menu a safe hiding spot. The menu still opens and the hero still stands still, but the world
    /// keeps running and the hero can be hit (CanTakeDamage does not look at pause). Here an enemy follows the player
    /// who owns it, so a paused owner also froze that enemy for everybody.
    /// Ported from the Silksong Co-op fork (CoopPauseHooks, MIT, see THIRD-PARTY-NOTICES.md).
    /// </summary>
    [HarmonyPatch]
    internal static class CoopPauseHooks
    {
        internal static bool Active => Session.IsConnected && Session.Players.Count > 0;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(GameManager), "SetPausedState")]
        public static void PostfixSetPausedState(GameManager __instance, bool value)
        {
            if (!value || !Active) return;
            try
            {
                __instance.SetTimeScale(1f);
                // Keep enemies, Hornet and the world audible: the world is still running.
                __instance.actorSnapshotUnpaused?.TransitionTo(0f);
            }
            catch (Exception ex)
            {
                Log.Warn($"[CoopPause] {ex.Message}");
            }
        }

        private static readonly System.Reflection.MethodInfo? JumpReleased =
            AccessTools.Method(typeof(HeroController), "JumpReleased");

        /// <summary>
        /// Fork: LookForInput returns early while paused without clearing the last input, and the
        /// inventory/map (isInventoryOpen, not isPaused) does not stop it at all: with time still
        /// running a held stick kept Hornet walking. While either is open in co-op, input is not
        /// read; move and look input are cleared and a held jump ends.
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch(typeof(HeroController), "LookForInput")]
        public static bool PrefixLookForInput(HeroController __instance, ref float ___move_input, ref float ___vertical_input)
        {
            var gm = GameManager.instance;
            bool inventory = PlayerData.instance != null && PlayerData.instance.isInventoryOpen;
            if (gm == null || !(gm.isPaused || inventory) || !Active) return true;
            ___move_input = 0f;
            ___vertical_input = 0f;
            try
            {
                if (__instance.cState.jumping) JumpReleased?.Invoke(__instance, null);
            }
            catch (Exception ex)
            {
                Log.Warn($"[CoopPause] {ex.Message}");
            }
            return false;
        }

        /// <summary>
        /// Fork: HeroController.Pause (pause menu) only turns input off; Hornet's velocity stays. With
        /// time running in co-op she kept walking/sliding until the menu closed. Stop her horizontally
        /// and forget the input she had, so closing the menu does not restart the walk either.
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(HeroController), nameof(HeroController.Pause))]
        public static void PostfixHeroPause(HeroController __instance, ref float ___move_input, ref UnityEngine.Vector2 ___lastInputState)
        {
            if (!Active) return;
            ___move_input = 0f;
            ___lastInputState = UnityEngine.Vector2.zero;
            var rb = __instance.GetComponent<UnityEngine.Rigidbody2D>();
            if (rb != null && !__instance.cState.dashing) rb.linearVelocity = new UnityEngine.Vector2(0f, rb.linearVelocity.y);
        }

        private static readonly AccessTools.FieldRef<HeroController, bool> ControlRelinquished =
            AccessTools.FieldRefAccess<HeroController, bool>("controlReqlinquished");

        /// <summary>
        /// Fork: in co-op a scripted sequence (lying on the ground at the start, cutscenes) keeps
        /// running behind the pause menu, and pausing in the middle of it left player 2 unable to get
        /// up or move. Opening the pause menu waits until the game hands control back to the player.
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch(typeof(GameManager), nameof(GameManager.PauseGameToggle))]
        public static bool PrefixPauseGameToggle(GameManager __instance, ref System.Collections.IEnumerator __result)
        {
            if (!Active || __instance.isPaused) return true; // closing the menu always works
            var hero = HeroController.instance;
            if (hero == null || (!ControlRelinquished(hero) && !hero.cState.dead)) return true;
            __result = Nothing();
            return false;
        }

        private static System.Collections.IEnumerator Nothing() { yield break; }

        private static readonly AccessTools.FieldRef<DisplayFrozenCamera, UnityEngine.Camera> FrozenCamera =
            AccessTools.FieldRefAccess<DisplayFrozenCamera, UnityEngine.Camera>("frozenCamera");
        private static readonly AccessTools.FieldRef<DisplayFrozenCamera, UnityEngine.RenderTexture> FrozenTexture =
            AccessTools.FieldRefAccess<DisplayFrozenCamera, UnityEngine.RenderTexture>("baseTexture");
        private static readonly System.Reflection.MethodInfo? UpdateFrozenBlur = AccessTools.Method(typeof(DisplayFrozenCamera), "UpdateBlur");
        private static readonly System.Reflection.MethodInfo? SetFrozenRendering = AccessTools.PropertySetter(typeof(DisplayFrozenCamera), "IsRendering");
        private static bool _frozenFailed;
        internal static int LiveInventoryFrames; // bot test: snapshots retaken while the inventory is open

        /// <summary>
        /// Fork: the inventory shows one blurred snapshot of the game and switches the game camera off
        /// (DisplayFrozenCamera.Freeze), so the world looked paused while it kept running in co-op. In co-op
        /// the snapshot is taken again every frame (same steps as Freeze, then the game's own blur).
        /// </summary>
        [HarmonyPostfix]
        [HarmonyPatch(typeof(DisplayFrozenCamera), "Update")]
        public static void PostfixFrozenCameraUpdate(DisplayFrozenCamera __instance)
        {
            if (_frozenFailed || !Active) return;
            var cam = FrozenCamera(__instance);
            var tex = FrozenTexture(__instance);
            if (cam == null || tex == null) return;
            var previous = cam.targetTexture;
            try
            {
                cam.targetTexture = tex;
                SetFrozenRendering?.Invoke(null, new object[] { true });
                cam.Render();
                LiveInventoryFrames++;
            }
            catch (Exception ex)
            {
                _frozenFailed = true;
                Log.Warn($"[CoopPause] Live inventory background failed: {ex.Message}");
            }
            finally
            {
                SetFrozenRendering?.Invoke(null, new object[] { false });
                cam.targetTexture = previous;
            }
            try { UpdateFrozenBlur?.Invoke(__instance, null); }
            catch (Exception ex) { _frozenFailed = true; Log.Warn($"[CoopPause] Inventory blur failed: {ex.Message}"); }
        }
    }
}

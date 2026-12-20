using HarmonyLib;
using HutongGames.PlayMaker.Actions;
using MultipleHornetsMod.Core;

namespace MultipleHornetsMod.Sync.World;

/// <summary>
/// Logs every darkness change a room script makes. Whiteward lowers its darkness after each husk wave, and for one player
/// it stayed dark; the bot could not reproduce that, so the next real session has to show where it stops.
/// </summary>
[HarmonyPatch(typeof(SetDarknessLevel), nameof(SetDarknessLevel.OnEnter))]
internal static class DarknessLog
{
    private static void Postfix(SetDarknessLevel __instance)
    {
        Log.Debug($"Darkness level {__instance.SetLevel?.Value} by {__instance.Fsm?.GameObject?.name}/{__instance.Fsm?.Name}/{__instance.State?.Name}");
    }
}

using System.Linq;
using HarmonyLib;
using Verse;

namespace Avir
{
    /// <summary>The dead are not invisible (30 Nov, found by the Linarian autotest): a pawn who died under one of our veils
    /// (the Linarian veil, the artifacts' phasing and unseeing, the mire) kept its invisibility on the corpse; the game's
    /// fade of it reads the living pawn's map, which a corpse's pawn has not - and a performance mod that asks it every
    /// frame threw every frame, and the whole interface fell apart. On death our invisible states are taken off.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Kill))]
    public static class Patch_AvirInvisibleDead
    {
        public static void Postfix(Pawn __instance)
        {
            if (__instance == null || !__instance.Dead || __instance.health?.hediffSet == null) return;
            foreach (Hediff h in __instance.health.hediffSet.hediffs.ToList())
                if (h.def.defName.StartsWith("Avir_") && h is HediffWithComps hc && hc.comps != null && hc.comps.Any(c => c is HediffComp_Invisibility))
                    __instance.health.RemoveHediff(h);
        }
    }
}

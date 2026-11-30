using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Avir
{
    /// <summary>Our trees' crowns over what stands behind them (the author, 30 Nov: a bush behind the Shelterwing drew over its
    /// crown). The game prints a plant as one flat picture whose top edge is lifted a little in height (0.1) to give depth;
    /// a bush one drawing layer up (0.37 apart) therefore lies over a crown even when it stands behind the tree. For our big
    /// trees the top edge is lifted further: the foot of the trunk stays where it was - what stands in front of the tree
    /// still covers it - while the crown, which reaches back over the cells behind, lies over the bushes and grass there.
    /// Our own; no other mod is needed.</summary>
    public static class AvirTreePerspective
    {
        [System.ThreadStatic] private static bool printingTree;

        /// <summary>How much the crown's top edge is lifted: about two drawing layers.</summary>
        public const float CrownLift = 0.85f;

        public static bool Ours(Plant p) => p?.def != null && p.def.defName.StartsWith("Avir_Tree") && p.def.plant != null && p.def.plant.visualSizeRange.max * (p.def.graphicData?.drawSize.y ?? 1f) >= 2f;   // big: drawn two cells tall or more

        [HarmonyPatch(typeof(Plant), nameof(Plant.Print))]
        public static class Patch_PlantPrint
        {
            public static void Prefix(Plant __instance) { printingTree = Ours(__instance); }
            public static void Finalizer() { printingTree = false; }
        }

        [HarmonyPatch(typeof(Printer_Plane), nameof(Printer_Plane.PrintPlane))]
        public static class Patch_PrintPlane
        {
            public static void Prefix(ref float topVerticesAltitudeBias)
            {
                if (printingTree && topVerticesAltitudeBias < CrownLift) topVerticesAltitudeBias = CrownLift;
            }
        }
    }
}

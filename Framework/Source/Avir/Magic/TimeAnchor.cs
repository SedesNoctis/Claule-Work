using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Avir.Ritualistics;

namespace Avir.Magic
{
    /// <summary>
    /// TIME'S ANCHOR (the author's concept, «Концепт-Время», answer 4; Fix297). Anchor among the own runes of a circle of Time:
    ///  - SELF-ANCHOR (no Step): the mage fixes themself where they stand. If they truly die while it holds, a second before
    ///    the last blow time takes them back to the anchor - with 80% of every wound they bear now, less with a stronger
    ///    cast, down to none. Missing parts lost since the anchor come back. The price: the body crumbles a little (sudden
    ///    age). It holds 4 hours x power; one anchor a mage.
    ///  - CHRONO-KNIGHT (with Step): the mage fixes themself, then steps through a grain of stopped time into the target -
    ///    and when the anchor runs out (10 s x power, at least 6) returns in time to where they began: what they took in
    ///    the fight is rewound the same way. Death on the way returns them at once.
    /// </summary>
    public class TimeAnchor : IExposable
    {
        public Pawn pawn;
        public IntVec3 at;
        public float power;
        public int until;
        public bool knight;
        public List<int> had = new List<int>();   // the hediffs it bore when anchored

        public void ExposeData()
        {
            Scribe_References.Look(ref pawn, "pawn");
            Scribe_Values.Look(ref at, "at");
            Scribe_Values.Look(ref power, "power");
            Scribe_Values.Look(ref until, "until");
            Scribe_Values.Look(ref knight, "knight");
            Scribe_Collections.Look(ref had, "had", LookMode.Value);
            if (had == null) had = new List<int>();
        }
    }

    public static class TimeAnchors
    {
        public const int KnightTicks = 600, KnightMin = 360;

        public static bool Is(SpellCircle box) => box != null && box.Great && TimeMagic.Is(box.element) && box.OwnRunes.Any(r => r.kind == RuneKind.Anchor);

        /// <summary>What is kept of a wound when time takes the mage back: 80%, less with power, down to none.</summary>
        public static float Keep(float power) => Mathf.Clamp(0.8f - 0.4f * (power - 1f), 0f, 0.8f);

        public static void Set(Pawn p, float power, bool knight)
        {
            var c = MapComponent_TimeAnchors.Of(p?.Map);
            if (c == null) return;
            c.anchors.RemoveAll(a => a.pawn == p);
            int now = Find.TickManager.TicksGame;
            c.anchors.Add(new TimeAnchor
            {
                pawn = p, at = p.Position, power = power, knight = knight,
                until = now + (knight ? Mathf.Max(KnightMin, Mathf.RoundToInt(KnightTicks * power)) : Mathf.RoundToInt(GenDate.TicksPerHour * 4f * Mathf.Max(0.5f, power))),
                had = p.health.hediffSet.hediffs.Select(h => h.loadID).ToList()
            });
            Sand(p.Map, p.Position, 1.2f);
        }

        /// <summary>The knight's step: through a grain of stopped time into the target (the nearest cell one may stand on).</summary>
        public static void Step(Pawn p, IntVec3 to)
        {
            Map map = p.Map;
            if (map == null || !to.InBounds(map)) return;
            if (!to.Standable(map) && !CellFinder.TryFindRandomCellNear(to, map, 2, c => c.Standable(map), out to)) return;
            if (to == p.Position) return;
            Sand(map, p.Position, 1f);
            p.Position = to;
            p.Notify_Teleported(false, true);
            Sand(map, to, 1.3f);
        }

        /// <summary>Time takes the mage back to the anchor. `all`: every wound is kept by the share (a death undone);
        /// else only what was taken since the anchor (the knight's return).</summary>
        public static bool Return(TimeAnchor a, bool all)
        {
            Pawn p = a.pawn;
            Map map = p?.MapHeld;
            if (p == null || map == null) return false;
            float keep = Keep(a.power);
            var hs = p.health.hediffSet;
            foreach (Hediff h in hs.hediffs.ToList())
            {
                bool fresh = !a.had.Contains(h.loadID);
                if (h is Hediff_MissingPart) { if (fresh) p.health.RemoveHediff(h); continue; }
                if (!(h is Hediff_Injury) && h.def != HediffDefOf.BloodLoss) continue;
                if (!all && !fresh) continue;
                if (keep <= 0.01f) p.health.RemoveHediff(h); else h.Severity *= keep;
            }
            if (p.Spawned)
            {
                Sand(map, p.Position, 1f);
                if (p.Position != a.at && a.at.InBounds(map)) { p.Position = a.at; p.Notify_Teleported(true, true); }
                p.pather?.StopDead();
                Sand(map, a.at, 1.4f);
            }
            MapComponent_TimeTraps.SpringFx(map, a.at, 1.2f);
            return true;
        }

        public static void Sand(Map map, IntVec3 c, float size)
        {
            if (map == null) return;
            Color tc = TimeMagic.TimeColor;
            for (int i = 0; i < 4; i++) FleckMaker.ThrowDustPuffThick(c.ToVector3Shifted() + new Vector3(Rand.Range(-0.6f, 0.6f), 0f, Rand.Range(-0.6f, 0.6f)), map, size * Rand.Range(0.7f, 1.2f), new Color(tc.r, tc.g, tc.b, 0.75f));
        }

        public static TimeAnchor Of(Pawn p) => p?.MapHeld == null ? null : MapComponent_TimeAnchors.Of(p.MapHeld)?.anchors.FirstOrDefault(a => a.pawn == p);
    }

    public class MapComponent_TimeAnchors : MapComponent
    {
        public List<TimeAnchor> anchors = new List<TimeAnchor>();
        public MapComponent_TimeAnchors(Map map) : base(map) { }
        public static MapComponent_TimeAnchors Of(Map m) => m?.GetComponent<MapComponent_TimeAnchors>();

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref anchors, "timeAnchors", LookMode.Deep);
            if (anchors == null) anchors = new List<TimeAnchor>();
            if (Scribe.mode == LoadSaveMode.PostLoadInit) anchors.RemoveAll(a => a?.pawn == null);
        }

        public override void MapComponentTick()
        {
            if (anchors.Count == 0 || Find.TickManager.TicksGame % 15 != 0) return;
            int now = Find.TickManager.TicksGame;
            for (int i = anchors.Count - 1; i >= 0; i--)
            {
                TimeAnchor a = anchors[i];
                if (a.pawn == null || a.pawn.Dead || a.pawn.MapHeld != map) { anchors.RemoveAt(i); continue; }
                if (now < a.until) continue;
                anchors.RemoveAt(i);
                if (a.knight) TimeAnchors.Return(a, false);   // the knight comes back from the fight
            }
        }

        // the anchor shows to the player: a small mark of Time where it was cast, faintly turning
        public override void MapComponentUpdate()
        {
            if (anchors.Count == 0 || Find.CurrentMap != map) return;
            Texture2D mark = MapComponent_TimeTraps.MarkTex;
            if (mark == null) return;
            float now = Time.realtimeSinceStartup;
            Color tc = TimeMagic.TimeColor;
            foreach (TimeAnchor a in anchors)
            {
                if (a.pawn?.Faction != Faction.OfPlayer) continue;
                Vector3 v = a.at.ToVector3Shifted(); v.y = AltitudeLayer.MoteLow.AltitudeFor();
                Material m = MaterialPool.MatFrom(mark, ShaderDatabase.MoteGlow, new Color(tc.r, tc.g, tc.b, 0.3f + 0.1f * Mathf.Sin(now * 2f)));
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(v, Quaternion.AngleAxis(now * 20f % 360f, Vector3.up), new Vector3(1.3f, 1f, 1.3f)), m, 0);
            }
        }
    }

    /// <summary>A death undone: the anchored mage is taken back a second before the last blow.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Kill))]
    public static class Patch_TimeAnchorDeath
    {
        private static bool busy;

        [HarmonyPriority(Priority.First)]
        public static bool Prefix(Pawn __instance)
        {
            if (busy || __instance == null || __instance.Dead) return true;
            TimeAnchor a = TimeAnchors.Of(__instance);
            if (a == null) return true;
            busy = true;
            try
            {
                MapComponent_TimeAnchors.Of(__instance.MapHeld)?.anchors.Remove(a);
                TimeAnchors.Return(a, true);
                if (__instance.health.ShouldBeDead()) return true;   // nothing to come back to: death stands
                TimeMagic.AgeBody(__instance, 0.5f, null);            // the price: years fall on the body
                if (__instance.Faction == Faction.OfPlayer)
                    Messages.Message(__instance.LabelShort + " was taken back by time to the anchor - alive, the years heavier on them.", __instance, MessageTypeDefOf.PositiveEvent, false);
                return false;
            }
            finally { busy = false; }
        }
    }

    public static class TimeAnchorDev
    {
        [LudeonTK.DebugAction("Magic", "Time: anchor this pawn (death returns here)", actionType = LudeonTK.DebugActionType.ToolMapForPawns, allowedGameStates = LudeonTK.AllowedGameStates.PlayingOnMap)]
        private static void Anchor(Pawn p) { if (p != null) TimeAnchors.Set(p, 1f, false); }

        [LudeonTK.DebugAction("Magic", "Time: chrono-knight (anchor, return in 10 s)", actionType = LudeonTK.DebugActionType.ToolMapForPawns, allowedGameStates = LudeonTK.AllowedGameStates.PlayingOnMap)]
        private static void Knight(Pawn p) { if (p != null) TimeAnchors.Set(p, 1f, true); }
    }
}

using System.Collections.Generic;
using System.Linq;
using Avir.Ritualistics;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Avir.Magic
{
    /// <summary>
    /// THE BUBBLE OF STOPPED TIME (the author, 24 Nov - 4 Dec; ВМ-04). Hold in a great circle of Time: where the spell is
    /// aimed (a place, or round a foe) time stops in a sphere - radius 2.5 + 1.5 for each Breadth, 6 s + 4 s for each Growth.
    ///  - STASIS falls on everyone inside, unless someone is set apart by the outermost section, by the common rule: two
    ///    Barriers - only foes stand still (one's own move); two Barriers and a Thread - only one's own stand still (the foes
    ///    move). Who stands still cannot be hurt, and all that is theirs stands too - wounds, sickness, needs, what they do.
    ///  - It CATCHES EVERYTHING that flies: arrows, bullets, magic, shells hang in the air. When it bursts, magic and shells
    ///    fly on; arrows and bullets fall - the speed the shot gave them is lost.
    ///  - What is laid on the ground acts at once - on those who move; the still are not touched.
    ///  - Its mage may let it go sooner. It is dear: the dearer the wider and the longer (WeaveSpell.Cost).
    /// </summary>
    public class TimeBubble : IExposable
    {
        public const byte All = 0, Foes = 1, Own = 2;
        public Pawn caster;
        public Faction faction;
        public IntVec3 at;
        public float radius;
        public int from, until;
        public byte freeze;

        public bool Holds(Vector3 v) => (v.x - (at.x + 0.5f)) * (v.x - (at.x + 0.5f)) + (v.z - (at.z + 0.5f)) * (v.z - (at.z + 0.5f)) <= radius * radius;

        public bool Stills(Pawn p)
        {
            if (p == null || p.Dead) return false;
            if (freeze == All || faction == null) return true;
            bool foe = p.HostileTo(faction);
            return freeze == Foes ? foe : !foe;
        }

        public void ExposeData()
        {
            Scribe_References.Look(ref caster, "caster");
            Scribe_References.Look(ref faction, "faction");
            Scribe_Values.Look(ref at, "at");
            Scribe_Values.Look(ref radius, "radius");
            Scribe_Values.Look(ref from, "from");
            Scribe_Values.Look(ref until, "until");
            Scribe_Values.Look(ref freeze, "freeze", (byte)0);
        }
    }

    public static class TimeBubbles
    {
        public const float BaseRadius = 2.5f, RadiusPer = 1.5f;
        public const int BaseTicks = 360, TicksPer = 240;

        /// <summary>Is this great circle of Time a bubble? Its own Hold makes it one.</summary>
        public static bool Is(SpellCircle box) => box != null && box.Great && TimeMagic.Is(box.element) && box.OwnRunes.Any(r => r.kind == RuneKind.Hold);

        public static float RadiusOf(SpellCircle box) => BaseRadius + RadiusPer * box.OwnRunes.Count(r => r.kind == RuneKind.Breadth);
        public static int TicksOf(SpellCircle box) => BaseTicks + TicksPer * box.OwnRunes.Count(r => r.kind == RuneKind.Growth);

        /// <summary>The price (the author: dear, and the dearer the wider and the longer): x (1 + radius/3) x (1 + seconds/10).</summary>
        public static float CostFactor(SpellCircle root)
        {
            float f = 1f;
            if (root == null) return f;
            foreach (SpellCircle b in root.All().Where(Is))
                f *= (1f + RadiusOf(b) / 3f) * (1f + TicksOf(b) / 60f / 10f);
            return f;
        }

        /// <summary>Who stands still, by the outermost section: two Barriers - the foes; two Barriers and a Thread - one's own.</summary>
        public static byte FreezeOf(SpellCircle box)
        {
            if (box?.sections == null || box.sections.Count < 2) return TimeBubble.All;
            if (!SpellSculpt.ShapedOf(box)) return TimeBubble.All;
            return SpellSculpt.AidOf(box) ? TimeBubble.Own : TimeBubble.Foes;
        }

        // ------------------------------------------------------------------ what stands still (read every tick: kept cheap)

        /// <summary>Bubbles anywhere: while there are none, nothing below looks further.</summary>
        public static int live;
        private static readonly HashSet<Pawn> still = new HashSet<Pawn>();

        public static bool Still(Pawn p) => live > 0 && p != null && still.Contains(p);

        public static bool Hangs(Projectile pr)
        {
            if (live <= 0 || pr == null || !pr.Spawned) return false;
            var c = MapComponent_TimeBubbles.Of(pr.Map);
            if (c == null || c.bubbles.Count == 0) return false;
            Vector3 v = pr.ExactPosition;
            for (int i = 0; i < c.bubbles.Count; i++) if (c.bubbles[i].Holds(v)) return true;
            return false;
        }

        internal static void Refresh(MapComponent_TimeBubbles comp)
        {
            still.RemoveWhere(p => p == null || p.Dead || !p.Spawned || p.Map == comp.map);
            foreach (TimeBubble b in comp.bubbles)
                foreach (Thing t in GenRadial.RadialDistinctThingsAround(b.at, comp.map, b.radius, true))
                    if (t is Pawn p && b.Stills(p) && b.Holds(p.DrawPos)) still.Add(p);
        }

        internal static void Forget(Map map) => still.RemoveWhere(p => p == null || p.MapHeld == null || p.MapHeld == map);

        /// <summary>Lay a bubble (from a spell, or from a dev action).</summary>
        public static TimeBubble Lay(Map map, Pawn caster, IntVec3 at, float radius, int ticks, byte freeze)
        {
            var c = MapComponent_TimeBubbles.Of(map);
            if (c == null || !at.InBounds(map)) return null;
            int now = Find.TickManager.TicksGame;
            var b = new TimeBubble { caster = caster, faction = caster?.Faction, at = at, radius = radius, from = now, until = now + ticks, freeze = freeze };
            c.bubbles.Add(b);
            live++;
            Refresh(c);
            Color tc = TimeMagic.TimeColor;
            MapComponent_SpellSprites.PutTintedGrowing(map, "Aura_Time", tc, at.ToVector3Shifted(), radius * 2f, 40, 1.15f);
            for (int i = 0; i < 8; i++) FleckMaker.ThrowDustPuffThick(at.ToVector3Shifted() + new Vector3(Rand.Range(-radius, radius), 0f, Rand.Range(-radius, radius)) * 0.6f, map, Rand.Range(0.7f, 1.3f), new Color(tc.r, tc.g, tc.b, 0.6f));
            return b;
        }

        /// <summary>A bubble that bursts: time runs again. What hung flies on - magic and shells; arrows and bullets fall.</summary>
        public static void Burst(Map map, TimeBubble b)
        {
            var c = MapComponent_TimeBubbles.Of(map);
            if (c == null || !c.bubbles.Remove(b)) return;
            live = Mathf.Max(0, live - 1);
            foreach (Projectile pr in map.listerThings.AllThings.OfType<Projectile>().Where(x => x.Spawned && b.Holds(x.ExactPosition)).ToList())
            {
                if (c.bubbles.Any(o => o.Holds(pr.ExactPosition))) continue;   // still held by another bubble
                if (FliesOn(pr)) continue;
                FleckMaker.ThrowDustPuff(pr.ExactPosition, map, 0.5f);
                pr.Destroy(DestroyMode.Vanish);
            }
            Refresh(c);
            Color tc = TimeMagic.TimeColor;
            MapComponent_TimeTraps.SpringFx(map, b.at, b.radius);
            FleckMaker.ThrowDustPuffThick(b.at.ToVector3Shifted(), map, 1.6f, new Color(tc.r, tc.g, tc.b, 0.5f));
        }

        /// <summary>Magic and shells keep their way through stopped time; a shot's speed is lost.</summary>
        public static bool FliesOn(Projectile pr)
        {
            if (pr is Projectile_Explosive) return true;
            ProjectileProperties pp = pr.def.projectile;
            if (pp != null && (pp.explosionRadius > 0f || pp.flyOverhead)) return true;
            return pr.def.defName.StartsWith("Avir");   // our magic
        }
    }

    public class MapComponent_TimeBubbles : MapComponent
    {
        public List<TimeBubble> bubbles = new List<TimeBubble>();
        public MapComponent_TimeBubbles(Map map) : base(map) { }
        public static MapComponent_TimeBubbles Of(Map m) => m?.GetComponent<MapComponent_TimeBubbles>();

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref bubbles, "timeBubbles", LookMode.Deep);
            if (bubbles == null) bubbles = new List<TimeBubble>();
            if (Scribe.mode == LoadSaveMode.PostLoadInit) { bubbles.RemoveAll(b => b == null); TimeBubbles.live += bubbles.Count; }
        }

        public override void MapRemoved()
        {
            TimeBubbles.live = Mathf.Max(0, TimeBubbles.live - bubbles.Count);
            bubbles.Clear();
            TimeBubbles.Forget(map);
        }

        public override void MapComponentTick()
        {
            if (bubbles.Count == 0) return;
            int now = Find.TickManager.TicksGame;
            for (int i = bubbles.Count - 1; i >= 0; i--)
                if (now >= bubbles[i].until) TimeBubbles.Burst(map, bubbles[i]);
            if (bubbles.Count > 0 && now % 5 == 0) TimeBubbles.Refresh(this);
        }

        // the look: a still sphere of amber light, slowly breathing, a ring at its edge; sand hangs in it; who stands still
        // is touched with the same amber. (Its own picture, Time/Bubble, replaces the aura when it is drawn.)
        public static Texture2D BubbleTex => ContentFinder<Texture2D>.Get("Things/Mote/Avir/Magic/Time/Bubble", false) ?? ContentFinder<Texture2D>.Get("Things/Mote/Avir/Magic/Aura_Time", false);

        public override void MapComponentUpdate()
        {
            if (bubbles.Count == 0 || Find.CurrentMap != map) return;
            Texture2D own = ContentFinder<Texture2D>.Get("Things/Mote/Avir/Magic/Time/Bubble", false);   // painted on a transparent ground (the author)
            Texture2D tex = own ?? BubbleTex;
            float now = Time.realtimeSinceStartup;
            Color tc = TimeMagic.TimeColor;
            foreach (TimeBubble b in bubbles)
            {
                Vector3 at = b.at.ToVector3Shifted(); at.y = AltitudeLayer.MetaOverlays.AltitudeFor();
                float breathe = 0.5f + 0.5f * Mathf.Sin(now * 0.9f + b.at.z);
                if (tex != null)
                {
                    float d = b.radius * 2f + 0.4f;
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(at, Quaternion.identity, new Vector3(d, 1f, d)), (own != null ? MaterialPool.MatFrom(own, ShaderDatabase.Transparent, new Color(1f, 1f, 1f, 0.55f + 0.15f * breathe)) : MaterialPool.MatFrom(tex, ShaderDatabase.MoteGlow, new Color(tc.r, tc.g, tc.b, 0.16f + 0.06f * breathe))), 0);
                }
                GenDraw.DrawCircleOutline(b.at.ToVector3Shifted(), b.radius, SimpleColor.Yellow);
                if (Rand.Chance(0.03f)) FleckMaker.ThrowDustPuffThick(at + new Vector3(Rand.Range(-b.radius, b.radius), 0f, Rand.Range(-b.radius, b.radius)) * 0.6f, map, 0.45f, new Color(tc.r, tc.g, tc.b, 0.3f));
            }
            Texture2D glow = ContentFinder<Texture2D>.Get("Things/Mote/Avir/Magic/Aura_Time", false);
            if (glow == null) return;
            Material m = MaterialPool.MatFrom(glow, ShaderDatabase.MoteGlow, new Color(tc.r, tc.g, tc.b, 0.35f));
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                if (TimeBubbles.Still(p))
                {
                    Vector3 v = p.DrawPos; v.y = AltitudeLayer.MetaOverlays.AltitudeFor() + 0.01f;
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(v, Quaternion.identity, new Vector3(1.3f, 1f, 1.3f)), m, 0);
                }
        }
    }

    // ====================================================================== stasis

    /// <summary>Who stands in stopped time does not live on: no step, no deed, no wound bleeding, no need growing.</summary>
    [HarmonyPatch(typeof(Pawn), "Tick")]
    public static class Patch_TimeStillTick
    {
        public static bool Prefix(Pawn __instance) => !TimeBubbles.Still(__instance);
    }

    [HarmonyPatch(typeof(Pawn), "TickInterval")]
    public static class Patch_TimeStillTickInterval
    {
        public static bool Prefix(Pawn __instance) => !TimeBubbles.Still(__instance);
    }

    /// <summary>... and cannot be hurt.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.PreApplyDamage))]
    public static class Patch_TimeStillHarm
    {
        public static bool Prefix(Pawn __instance, ref bool __1)
        {
            if (!TimeBubbles.Still(__instance)) return true;
            __1 = true;
            return false;
        }
    }

    /// <summary>Nothing new takes hold of the still (a healing laid in the bubble passes them by, as does a curse).</summary>
    [HarmonyPatch]
    public static class Patch_TimeStillHediff
    {
        static System.Reflection.MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(Pawn_HealthTracker))
            .First(m => m.Name == nameof(Pawn_HealthTracker.AddHediff) && m.GetParameters().Length > 0 && m.GetParameters()[0].ParameterType == typeof(Hediff));

        public static bool Prefix(Pawn_HealthTracker __instance, Hediff hediff)
        {
            if (TimeBubbles.live <= 0 || hediff == null) return true;
            Pawn p = Traverse.Create(__instance).Field("pawn").GetValue<Pawn>();
            return !TimeBubbles.Still(p);
        }
    }

    [HarmonyPatch(typeof(Hediff_Injury), nameof(Hediff_Injury.Heal))]
    public static class Patch_TimeStillHeal
    {
        public static bool Prefix(Hediff_Injury __instance) => !TimeBubbles.Still(__instance?.pawn);
    }

    /// <summary>What flies hangs in stopped time.</summary>
    [HarmonyPatch(typeof(Projectile), "TickInterval")]
    public static class Patch_TimeHangsProjectile
    {
        public static bool Prefix(Projectile __instance) => !TimeBubbles.Hangs(__instance);
    }

    [HarmonyPatch(typeof(Projectile), "Tick")]
    public static class Patch_TimeHangsProjectileTick
    {
        public static bool Prefix(Projectile __instance) => !TimeBubbles.Hangs(__instance);
    }

    // ====================================================================== letting it go sooner

    /// <summary>Its mage may let the bubble go sooner (the author).</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    public static class Patch_TimeBubbleRelease
    {
        public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, Pawn __instance)
        {
            foreach (Gizmo g in __result) yield return g;
            Pawn p = __instance;
            if (TimeBubbles.live <= 0 || p == null || !p.Spawned || p.Faction != Faction.OfPlayer) yield break;
            var c = MapComponent_TimeBubbles.Of(p.Map);
            var mine = c?.bubbles.Where(b => b.caster == p).ToList();
            if (mine == null || mine.Count == 0) yield break;
            yield return new Command_Action
            {
                defaultLabel = "Let time run",
                defaultDesc = "Let the bubble" + (mine.Count > 1 ? "s" : "") + " of stopped time go now: whoever stood still moves again, what hung in the air flies on - magic and shells; arrows and bullets fall.",
                icon = ContentFinder<Texture2D>.Get("UI/Designators/Avir/TimeRelease", false) ?? ContentFinder<Texture2D>.Get("Things/Mote/Avir/Magic/Aura_Time", false) ?? BaseContent.BadTex,
                action = () => { foreach (TimeBubble b in mine) TimeBubbles.Burst(p.Map, b); }
            };
        }
    }

    public static class TimeBubbleDev
    {
        [LudeonTK.DebugAction("Magic", "Time: bubble here (all stand still)", actionType = LudeonTK.DebugActionType.ToolMap, allowedGameStates = LudeonTK.AllowedGameStates.PlayingOnMap)]
        private static void BubbleAll() => Lay(TimeBubble.All);

        [LudeonTK.DebugAction("Magic", "Time: bubble here (foes stand still)", actionType = LudeonTK.DebugActionType.ToolMap, allowedGameStates = LudeonTK.AllowedGameStates.PlayingOnMap)]
        private static void BubbleFoes() => Lay(TimeBubble.Foes);

        [LudeonTK.DebugAction("Magic", "Time: bubble here (own stand still)", actionType = LudeonTK.DebugActionType.ToolMap, allowedGameStates = LudeonTK.AllowedGameStates.PlayingOnMap)]
        private static void BubbleOwn() => Lay(TimeBubble.Own);

        [LudeonTK.DebugAction("Magic", "Time: burst all bubbles", allowedGameStates = LudeonTK.AllowedGameStates.PlayingOnMap)]
        private static void BurstAll()
        {
            var c = MapComponent_TimeBubbles.Of(Find.CurrentMap);
            if (c == null) return;
            foreach (TimeBubble b in c.bubbles.ToList()) TimeBubbles.Burst(Find.CurrentMap, b);
        }

        private static void Lay(byte freeze)
        {
            Map m = Find.CurrentMap;
            Pawn mage = m.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            TimeBubbles.Lay(m, mage, Verse.UI.MouseCell(), TimeBubbles.BaseRadius + TimeBubbles.RadiusPer, TimeBubbles.BaseTicks * 3, freeze);
        }
    }
}

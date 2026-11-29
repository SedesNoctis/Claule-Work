using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avir.Ritualistics;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace Avir.Magic
{
    /// <summary>The spells tried by themselves (the author, 29 Nov: "I cannot check every feature of the casters by hand").
    /// An archmage (every element at Grandmaster, the hold never lost) casts, one after another, each small element, each
    /// pair, each meeting of three, each meeting of Life, the Light and the Time - every one at a fresh place, on a fresh
    /// downed foe. Before and after: the foe's wounds and states, his place, the ground and the things round. The report
    /// goes to the log and to Config/Avir/SpellsTest.txt. Beauty it cannot judge; "did nothing" and "threw" it catches.</summary>
    public static class SpellsTest
    {
        private class Test
        {
            public string name;
            public Func<SpellCircle> make;
            public bool atCell;        // aimed at a cell, not at the foe (a trap)
            public string result, slip;   // phase 1 (held), phase 2 (the hold lost)
            public bool light;
            public int life;   // 1 - Life draws (its store emptied first, to see it fill), 2 - Life gives (store full, the foe wounded first)
        }

        private static readonly List<Test> tests = new List<Test>();
        private static Map map;
        private static Pawn caster, foe;
        private static int index = -1, phaseUntil, spentBefore;
        private static float arcanaBefore;
        private static string foeBefore, groundBefore;
        private static int thingsBefore, phase = 1;
        private static string casterBefore;
        private static float storeBefore;
        private static readonly Dictionary<IntVec3, TerrainDef> terrainBefore = new Dictionary<IntVec3, TerrainDef>();
        private static readonly HashSet<int> thingIdsBefore = new HashSet<int>();
        private const float Area = 4.5f;
        /// <summary>Phase 1 (the author, 29 Nov): the archmage cannot be hurt.</summary>
        public static bool Shielded(Pawn p) => running && phase == 1 && p != null && p == caster;
        private static IntVec3 place;
        private static readonly List<IntVec3> places = new List<IntVec3>();
        public static bool running;

        public static string FilePath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "SpellsTest.txt");
        public static string FlagPath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "autotest-spells.flag");

        private static RuneDef R(string n) => DefDatabase<RuneDef>.GetNamedSilentFail("Avir_Rune_" + n);

        private static SpellCircle C(string spec)
        {
            string[] p = spec.Split(':');
            var k = new SpellCircle { element = R(p[0]) };
            foreach (string sec in (p.Length > 1 ? p[1] : "Release").Split('|'))
            {
                var runes = sec.Split(',').Select(x => R(x.Trim())).Where(x => x != null).ToList();
                k.sections.Add(new RitualRing { runes = runes, slots = Math.Max(1, runes.Count) });
            }
            return k;
        }

        private static SpellCircle Weave(params string[] circles)
        {
            var root = new SpellCircle { binding = true };
            foreach (string c in circles) root.inner.Add(C(c));
            return root;
        }

        /// <summary>A great circle (Life, Light, Time) with its own rune and small circles inside.</summary>
        private static SpellCircle Great(string element, string rune, params string[] inside)
        {
            var box = new SpellCircle { element = R(element) };
            box.sections.Add(new RitualRing { runes = new List<RuneDef> { R(rune) }.Where(x => x != null).ToList(), slots = 1 });
            foreach (string c in inside) box.inner.Add(C(c));
            var root = new SpellCircle { binding = true };
            root.inner.Add(box);
            return root;
        }

        private static void Build()
        {
            tests.Clear();
            void Add(string n, Func<SpellCircle> f, bool cell = false) => tests.Add(new Test { name = n, make = f, atCell = cell, light = n.StartsWith("Light") });
            var smalls = new[] { "Fire", "Water", "Earth", "Air" };
            foreach (string a in smalls) Add(a, () => Weave(a));
            for (int i = 0; i < 4; i++) for (int j = i + 1; j < 4; j++) { string a = smalls[i], b = smalls[j]; Add(a + "+" + b, () => Weave(a, b)); }
            foreach (SecondKind y in Enum.GetValues(typeof(SecondKind)).Cast<SecondKind>().Where(y => y != SecondKind.None))
            {
                RuneKind[] pr = Combos.Parts(SecondOrder.PairOf(y));
                RuneKind third = SecondOrder.Third(y);
                SecondKind yy = y;
                Add("second: " + yy, () => Weave(pr[0].ToString(), pr[1].ToString(), third.ToString()));
            }
            // Life (the author, 29 Nov): its drawing is tried from an empty store, to see it fill; its giving - from a full
            // store, on a foe wounded first, to see him healed and the store spent
            void Life(string n, Func<SpellCircle> f, int kind) { Add(n, f); tests[tests.Count - 1].life = kind; }
            Life("Life: drain", () => Great("Life", "Drain"), 1);
            Life("Life: restore", () => Great("Life", "Restore"), 2);
            foreach (string a in smalls) Life("Life wide + " + a + ": drain", () => Great("Life", "Drain", a), 1);
            foreach (string a in smalls) Life("Life wide + " + a + ": restore", () => Great("Life", "Restore", a), 2);
            foreach (string a in smalls) Life("Life deep " + a + "+" + a + ": drain", () => Great("Life", "Drain", a, a), 1);
            foreach (string a in smalls) Life("Life deep " + a + "+" + a + ": restore", () => Great("Life", "Restore", a, a), 2);
            for (int i = 0; i < 4; i++) for (int j = i + 1; j < 4; j++) { string a = smalls[i], b = smalls[j]; Life("Life mix " + a + "+" + b + ": drain", () => Great("Life", "Drain", a, b), 1); Life("Life mix " + a + "+" + b + ": restore", () => Great("Life", "Restore", a, b), 2); }
            Add("Light", () => Great("Light", "Release"));
            foreach (string a in smalls) Add("Light + " + a, () => Great("Light", "Release", a));
            Add("Time: release at the foe", () => Great("Time", "Release"));
            Add("Time: hold at a cell (trap)", () => Great("Time", "Hold"), true);
        }

        [DebugAction("Magic", "Spells: TEST ALL (archmage casts every meeting, report)", actionType = DebugActionType.ToolMap, allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Run() => Start(Find.CurrentMap, Verse.UI.MouseCell());

        [DebugAction("Magic", "Spells: test report now (and stop)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ReportNow() { if (tests.Count > 0) Finish(); }

        public static void Start(Map m, IntVec3 at)
        {
            if (!AvirMagic.On || running) return;
            map = m;
            Build();
            caster = WorksTest.MakeArchmage(m, at);
            if (caster == null) return;
            caster.Name = new NameTriple("Test", "Spell archmage", "Spell archmage");
            // places for the tests: open cells far apart, so one spell's ground does not spoil the next
            places.Clear();
            foreach (IntVec3 c in GenRadial.RadialCellsAround(at, 60f, true))
            {
                if (places.Count >= tests.Count) break;
                if (!c.InBounds(m) || !c.Standable(m) || c.Roofed(m) || c.GetTerrain(m).IsWater) continue;
                if (places.Any(x => x.DistanceTo(c) < 9f)) continue;
                places.Add(c);
            }
            index = -1; phase = 1; running = true;
            Spells.DevHold = 1;   // the hold never lost: the test is of the spells, not of the luck
            if (Current.Game.GetComponent<GameComponent_SpellsTest>() == null) Current.Game.components.Add(new GameComponent_SpellsTest(Current.Game));
            Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            Next();
        }

        private static void Next()
        {
            index++;
            if (index >= tests.Count || index >= places.Count)
            {
                // phase 2 (the author, 29 Nov): the same spells with the hold always lost - what the slip does to the caster
                // and round him; after each, the caster made whole and the place wiped
                if (phase == 1) { phase = 2; Spells.DevHold = -1; index = 0; Write("phase 2"); }
                else { Finish(); return; }
            }
            Test t = tests[index];
            place = places[index];
            try
            {
                if (foe != null && !foe.Destroyed) foe.Destroy();
                Faction enemy = Find.FactionManager.RandomEnemyFaction(false, false, true, TechLevel.Industrial) ?? Find.FactionManager.RandomEnemyFaction();
                foe = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, enemy));
                GenSpawn.Spawn(foe, place, map);
                foe.health.AddHediff(HediffDefOf.Anesthetic).Severity = 1f;   // downed: a still target that does not fight back
                IntVec3 stand = CellFinder.RandomClosewalkCellNear(place + new IntVec3(-4, 0, 0), map, 1);
                caster.Position = stand; caster.Notify_Teleported();
                caster.jobs?.StopAll();
                Hediff_ArcaneCore c = Mages.Core(caster);
                if (c != null) { c.arcana = c.Capacity; for (int i = 0; i < 5; i++) c.Book.cooldown[i] = 0; }
                if (c != null && t.life == 1) { c.SetStore(LifeMagic.None, 0f); foreach (RuneKind k in c.stores.Keys.ToList()) c.SetStore(k, 0f); }
                if (c != null && t.life == 2)
                {
                    c.SetStore(LifeMagic.None, c.VitaMax);
                    foreach (RuneKind k in new[] { RuneKind.Fire, RuneKind.Water, RuneKind.Earth, RuneKind.Air }) c.SetStore(k, c.VitaMax);
                    // a foe to heal: a few cuts first
                    for (int i = 0; i < 3; i++) foe.TakeDamage(new DamageInfo(DamageDefOf.Cut, 6f));
                }
                storeBefore = c?.StoreAll ?? 0f;
                arcanaBefore = c?.arcana ?? 0f;
                foeBefore = State(foe);
                casterBefore = State(caster);
                terrainBefore.Clear(); thingIdsBefore.Clear();
                foreach (IntVec3 x in GenRadial.RadialCellsAround(place, Area + 2f, true)) if (x.InBounds(map)) terrainBefore[x] = x.GetTerrain(map);
                foreach (Thing x in GenRadial.RadialDistinctThingsAround(place, map, Area + 2f, true)) thingIdsBefore.Add(x.thingIDNumber);
                groundBefore = Ground(place);
                thingsBefore = Things(place);
                if (t.name == "Light + Water")
                {
                    // the Mirror casts only through shining water: a pool of it laid beside the foe first
                    IntVec3 w = place + new IntVec3(2, 0, 0);
                    TerrainDef shallow = DefDatabase<TerrainDef>.GetNamedSilentFail("WaterShallow");
                    if (w.InBounds(map) && shallow != null) { map.terrainGrid.SetTerrain(w, shallow); if (LightMirror.GlowDef != null) GenSpawn.Spawn(LightMirror.GlowDef, w, map); }
                }
                var s = new RitualSchema { name = "Test: " + t.name, weave = t.make() };
                LocalTargetInfo target = t.atCell ? new LocalTargetInfo(place + new IntVec3(1, 0, 1)) : new LocalTargetInfo(foe);
                Spells.Resolve(caster, c, s, target);
                spentBefore = c != null && c.arcana < arcanaBefore - 0.01f ? 1 : 0;
            }
            catch (Exception e) { string r = "THREW when cast: " + e.GetType().Name + ": " + e.Message; if (phase == 1) t.result = r; else t.slip = r; }
            phaseUntil = Find.TickManager.TicksGame + (t.atCell ? 600 : t.life != 0 ? 900 : 300);   // Life puts what it took into the store only when the whole spell is over
            if (t.atCell && foe != null && foe.Spawned) foe.Position = place + new IntVec3(1, 0, 1);   // the foe dragged into the trap
            Write("running");
        }

        public static void Tick()
        {
            if (!running || map == null) return;
            // the archmage's upkeep: Arcana back at once, no hunger, no sleep (the author, 29 Nov)
            if (caster != null && !caster.Dead)
            {
                Hediff_ArcaneCore c = Mages.Core(caster);
                if (c != null && Find.TickManager.TicksGame % 30 == 0) c.arcana = c.Capacity;
                if (caster.needs?.food != null) caster.needs.food.CurLevelPercentage = 1f;
                if (caster.needs?.rest != null) caster.needs.rest.CurLevelPercentage = 1f;
                if (caster.needs?.joy != null) caster.needs.joy.CurLevelPercentage = 1f;
            }
            if (Find.TickManager.TicksGame < phaseUntil) return;
            Test t = tests[index];
            if ((phase == 1 ? t.result : t.slip) == null)
            {
                try
                {
                    string after = foe == null ? "gone" : foe.Dead ? "dead" : foe.Destroyed
                        ? (map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>().Any(cp => cp.InnerPawn == foe) ? "dead (body left)" : "VANISHED (no body left)")
                        : State(foe);
                    string ground = Ground(place);
                    int things = Things(place);
                    var parts = new List<string>();
                    if (spentBefore == 0) parts.Add("NOT LET GO (no Arcana spent)");
                    if (after != foeBefore) parts.Add("foe: " + Diff(foeBefore, after));
                    if (ground != groundBefore) parts.Add("ground changed");
                    if (things != thingsBefore) parts.Add("things round: " + thingsBefore + " -> " + things);
                    Hediff_ArcaneCore cc = Mages.Core(caster);
                    if (t.life != 0 && cc != null) { float st = cc.StoreAll; parts.Add("life store " + storeBefore.ToString("0") + " -> " + st.ToString("0") + (t.life == 1 && st <= storeBefore + 0.01f ? " (DID NOT FILL)" : t.life == 2 && st >= storeBefore - 0.01f ? " (NOT SPENT)" : "")); }
                    if (phase == 2) { string ca = State(caster); if (ca != casterBefore) parts.Add("CASTER: " + Diff(casterBefore, ca)); }
                    string res = parts.Count == 0 ? "NOTHING SEEN (no wound, no state, no ground, no thing)" : string.Join("; ", parts);
                    if (phase == 1) t.result = res; else t.slip = res;
                }
                catch (Exception e) { if (phase == 1) t.result = "THREW when read: " + e.GetType().Name; else t.slip = "THREW when read: " + e.GetType().Name; }
            }
            Clean(t);
            Next();
        }

        /// <summary>The place wiped after a spell (the Light keeps its reflectors - the author's exception): the ground as it
        /// was, the things the spell left taken away, fire put out; the caster made whole.</summary>
        private static void Clean(Test t)
        {
            try
            {
                if (foe != null && !foe.Destroyed) { foe.Destroy(); foe = null; }
                if (!t.light)
                {
                    foreach (var kv in terrainBefore) if (kv.Key.InBounds(map) && kv.Key.GetTerrain(map) != kv.Value) map.terrainGrid.SetTerrain(kv.Key, kv.Value);
                    foreach (Thing x in GenRadial.RadialDistinctThingsAround(place, map, Area + 2f, true).ToList())
                        if (!thingIdsBefore.Contains(x.thingIDNumber) && x != caster && !(x is Pawn pw && pw.Faction == Faction.OfPlayerSilentFail) && !x.Destroyed) x.Destroy();
                    foreach (IntVec3 x in GenRadial.RadialCellsAround(place, Area + 2f, true)) if (x.InBounds(map)) foreach (Thing f in x.GetThingList(map).OfType<Fire>().ToList()) f.Destroy();
                    // steam and smoke spread wider than the place: clouds of ours (things) and the game's gas grid, in a wider ring
                    foreach (Thing g in GenRadial.RadialDistinctThingsAround(place, map, 14f, true).Where(x => x is Gas_AvirCloud).ToList()) if (!g.Destroyed) g.Destroy();
                }
            }
            catch (Exception e) { Log.Warning("[Avir spells test] cleaning after " + t.name + ": " + e.GetType().Name); }
            Restore();
        }

        /// <summary>The archmage whole again: alive, every wound and bad state gone, out of any mental state, Arcana full.</summary>
        private static void Restore()
        {
            if (caster == null) return;
            try
            {
                if (caster.Dead) ResurrectionUtility.TryResurrect(caster);
                foreach (Hediff h in caster.health.hediffSet.hediffs.ToList())
                    if (h is Hediff_Injury || h is Hediff_MissingPart || (h.def.isBad && !(h is Hediff_ArcaneCore))) caster.health.RemoveHediff(h);
                caster.MentalState?.RecoverFromState();
                Hediff_ArcaneCore c = Mages.Core(caster);
                if (c != null) { c.arcana = c.Capacity; c.outsideTicks = 0; }
                if (!caster.Spawned) GenSpawn.Spawn(caster, place, map);
            }
            catch (Exception e) { Log.Warning("[Avir spells test] restoring the archmage: " + e.GetType().Name); }
        }

        private static string State(Pawn p)
        {
            if (p.Dead) return "dead";
            var hs = p.health.hediffSet.hediffs.Where(h => h.def != HediffDefOf.Anesthetic).Select(h => h.def.defName).OrderBy(x => x);
            return string.Join(",", hs) + " | hp " + (p.health.summaryHealth.SummaryHealthPercent * 100f).ToString("0") + " | at " + p.Position;
        }

        private static string Diff(string a, string b)
        {
            if (b.StartsWith("dead") || b == "gone" || b.StartsWith("VANISHED")) return b;
            string[] pa = a.Split('|'), pb = b.Split('|');
            var ha = pa[0].Split(',').Where(x => x.Trim() != "").ToList(); var hb = pb[0].Split(',').Where(x => x.Trim() != "").ToList();
            var added = hb.Except(ha).Distinct().ToList();
            var bits = new List<string>();
            if (added.Count > 0) bits.Add("+" + string.Join(" +", added));
            if (pa.Length > 1 && pb.Length > 1 && pa[1] != pb[1]) bits.Add(pa[1].Trim() + "->" + pb[1].Trim());
            if (pa.Length > 2 && pb.Length > 2 && pa[2] != pb[2]) bits.Add("moved");
            return bits.Count > 0 ? string.Join(", ", bits) : "changed";
        }

        private static string Ground(IntVec3 c) => string.Join(",", GenRadial.RadialCellsAround(c, 3.5f, true).Where(x => x.InBounds(map)).Select(x => x.GetTerrain(map)?.defName));
        private static int Things(IntVec3 c) => GenRadial.RadialDistinctThingsAround(c, map, 3.5f, true).Count(x => !(x is Pawn) && x.def.category != ThingCategory.Mote && x.def.category != ThingCategory.Ethereal);

        private static void Finish()
        {
            running = false;
            Spells.DevHold = 0;
            if (foe != null && !foe.Destroyed) foe.Destroy();
            Restore();
            Write("finished");
            int nothing = tests.Count(t => t.result != null && (t.result.StartsWith("NOTHING") || t.result.StartsWith("THREW") || t.result.StartsWith("NOT LET")));
            Log.Warning("[Avir spells test] finished: " + tests.Count(t => t.result != null) + " spells, " + nothing + " did nothing or threw. Report: " + FilePath);
            Messages.Message("Spells test finished. Report: " + FilePath, MessageTypeDefOf.NeutralEvent, false);
        }

        private static void Write(string state)
        {
            try
            {
                var lines = new List<string> { "Spells test - " + state + " - build " + Avir.AvirDiag.BuildStamp, "" };
                foreach (Test t in tests) lines.Add(t.name + " => HELD: " + (t.result ?? "-") + "  ||  SLIPPED: " + (t.slip ?? "-"));
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, lines);
                if (state == "finished") Log.Message("[Avir spells test]\n" + string.Join("\n", lines));
            }
            catch (Exception ex) { Log.Error("[Avir spells test] could not write the report: " + ex); }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Pawn), nameof(Pawn.PreApplyDamage))]
    public static class Patch_SpellsTestShield
    {
        public static bool Prefix(Pawn __instance, ref bool __1)
        {
            if (!SpellsTest.Shielded(__instance)) return true;
            __1 = true;   // absorbed
            return false;
        }
    }

    public class GameComponent_SpellsTest : GameComponent
    {
        private int autoAt = -1;
        public GameComponent_SpellsTest(Game game) { }
        public override void StartedNewGame() { try { if (autoAt < 0 && !SpellsTest.running && File.Exists(SpellsTest.FlagPath)) { File.Delete(SpellsTest.FlagPath); autoAt = 600; } } catch { } }
        public override void GameComponentTick()
        {
            if (autoAt > 0 && --autoAt == 0)
            {
                Map m = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
                Pawn first = m?.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                if (m != null) SpellsTest.Start(m, first?.Position ?? m.Center);
            }
            if (SpellsTest.running) SpellsTest.Tick();
        }
    }
}

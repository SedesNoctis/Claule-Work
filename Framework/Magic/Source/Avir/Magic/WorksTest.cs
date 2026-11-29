using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avir.Ritualistics;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Avir.Magic
{
    /// <summary>The arcane works tried by themselves (the author, 29 Nov: "I cannot test every feature of the casters by hand").
    /// One dev action: three archmages (every element at Grandmaster, arcana kept full, only magic work), every arcane order
    /// marked on the nearest cell that takes it, the game run fast, and each order watched - taken up? finished? what the cell
    /// became? If not - why (the rules, no work giver takes the cell, cannot reach). The report goes to the log and to
    /// Config/Avir/ArcaneWorksTest.txt, so Claude reads it from the logs without the author having to look.</summary>
    public static class WorksTest
    {
        public class Entry
        {
            public string label, key;
            public IntVec3 cell;
            public DesignationDef def;
            public string before, after, result;
            public bool started, done;
            public int doneTick;
        }

        public static readonly List<Entry> Entries = new List<Entry>();
        public static readonly List<Pawn> Testers = new List<Pawn>();
        public static Map map;
        public static int startTick, untilTick;
        public static bool running;
        private static readonly RuneKind[] All = { RuneKind.Fire, RuneKind.Water, RuneKind.Earth, RuneKind.Air, RuneKind.Life, RuneKind.Light };

        public static string FilePath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "ArcaneWorksTest.txt");

        [DebugAction("Magic", "Arcane works: TEST ALL (archmages, every order marked, report)", actionType = DebugActionType.ToolMap, allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Run() => Start(Find.CurrentMap, Verse.UI.MouseCell());

        /// <summary>Config/Avir/autotest.flag: the test starts by itself a little after a new game (quicktest) begins, by the
        /// first colonist; the flag is removed. So Claude can run it with no clicks in the game.</summary>
        public static string FlagPath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "autotest.flag");

        public static void Start(Map m, IntVec3 at)
        {
            if (!AvirMagic.On) { Messages.Message("Magic is off.", MessageTypeDefOf.RejectInput, false); return; }
            if (running) { Messages.Message("The arcane works test is already running.", MessageTypeDefOf.RejectInput, false); return; }
            map = m;
            Entries.Clear(); Testers.Clear();
            for (int i = 0; i < 3; i++) { Pawn p = MakeArchmage(map, at); if (p != null) Testers.Add(p); }
            var used = new HashSet<IntVec3>();
            Prepare(at, used);
            foreach (Designator_Arcane d in AllOrders()) Mark(d, at, used);
            startTick = Find.TickManager.TicksGame;
            untilTick = startTick + GenDate.TicksPerDay * 2;
            running = true;
            if (Current.Game.GetComponent<GameComponent_WorksTest>() == null) Current.Game.components.Add(new GameComponent_WorksTest(Current.Game));
            Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            Write("started");
            Messages.Message("Arcane works test: " + Entries.Count + " orders, " + Testers.Count + " archmages. Report: " + FilePath, MessageTypeDefOf.NeutralEvent, false);
        }

        [DebugAction("Magic", "Arcane works: test report now (and stop)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ReportNow() { if (Entries.Count > 0) Finish(); }

        // ------------------------------------------------------------------ the orders and the casters

        private static IEnumerable<Designator_Arcane> AllOrders()
        {
            var seen = new HashSet<Type>();
            foreach (DesignationCategoryDef cat in DefDatabase<DesignationCategoryDef>.AllDefsListForReading)
                foreach (Designator d in cat.AllResolvedDesignators)
                {
                    IEnumerable<Designator_Arcane> list = d is Designator_ArcaneGroup g ? g.Protos : d is Designator_Arcane a ? new[] { a } : Enumerable.Empty<Designator_Arcane>();
                    foreach (Designator_Arcane x in list)
                        if (x != null && seen.Add(x.GetType())) yield return x;
                }
        }

        public static Pawn MakeArchmage(Map m, IntVec3 at)
        {
            try
            {
                // a pawn whose life story bars no work (an "Incompetent" archmage could not mine or build even by magic -
                // the second run did nothing for 13 hours)
                Pawn p = null;
                for (int tries = 0; tries < 60; tries++)
                {
                    Pawn q = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, mustBeCapableOfViolence: false));
                    if (p != null) p.Discard();
                    p = q;
                    if (p.CombinedDisabledWorkTags == WorkTags.None) break;
                }
                IntVec3 c = CellFinder.RandomClosewalkCellNear(at, m, 4);
                GenSpawn.Spawn(p, c, m);
                Mages.Gift(p, Mages.Learned);
                Hediff_ArcaneCore core = Mages.Core(p);
                if (core == null) return p;
                // all six at Grandmaster, but one stands above the rest: the deep types (Emerald, Blood, Wild Flame) and the
                // "adept of" second orders (silt is earth's, quagmire water's) go by the element known best - with all equal
                // they all fell to fire (the author, 29 Nov: Emerald statue and Silt pit could not be done even by hand)
                RuneKind lead = new[] { RuneKind.Earth, RuneKind.Water, RuneKind.Fire }[Testers.Count % 3];
                // a stage, not a few points, must stand above: Life's deep type weighs stages, and above Grandmaster there are
                // none - so the lead element, Life and Light at Grandmaster, the other small three at Master
                int top = MageClass.StageAt.Length - 1;
                foreach (RuneKind k in All) core.xp[k] = MageClass.StageAt[k == lead || k == RuneKind.Life || k == RuneKind.Light ? top : top - 1];
                p.Name = new NameTriple("Test", "Archmage " + (Testers.Count + 1) + " (" + lead + ")", "Archmage " + lead);
                MageClass.Grow(core);
                core.arcana = core.Capacity;
                core.workFrom.Clear();
                p.workSettings?.EnableAndInitialize();
                // the arcane works ride on the ordinary ones (Mine, Construct, Grow...): on, but "by magic only", so the
                // archmages do not haul or build by hand; work types with no arcane side stay off
                foreach (WorkTypeDef w in DefDatabase<WorkTypeDef>.AllDefsListForReading)
                {
                    if (p.WorkTypeIsDisabled(w)) continue;
                    bool magic = w.defName == "Avir_MagicWork" || ArcaneWork.OfVanilla(w) != null;
                    p.workSettings.SetPriority(w, magic ? 1 : 0);
                    if (magic && ArcaneWork.OfVanilla(w) != null) ArcaneWork.SetMagicOnly(core, w, true);
                }
                foreach (ArcaneWork.Group g in ArcaneWork.Groups) ArcaneWork.SetPrio(core, g, 1);
                p.Notify_DisabledWorkTypesChanged();
                return p;
            }
            catch (Exception e) { Log.Error("[Avir works test] could not make an archmage: " + e); return null; }
        }

        private static void Mark(Designator_Arcane d, IntVec3 at, HashSet<IntVec3> used)
        {
            var e = new Entry { label = SafeLabel(d), key = d.GetType().Name };
            try { e.def = d.TestDesignation; e.key = e.def?.defName ?? e.key; } catch { }
            Entries.Add(e);
            IntVec3 cell = IntVec3.Invalid;
            string err = null;
            try
            {
                foreach (IntVec3 c in GenRadial.RadialCellsAround(at, 40f, true).Concat(map.AllCells.OrderBy(x => x.DistanceToSquared(at))))
                {
                    if (!c.InBounds(map) || used.Contains(c)) continue;
                    AcceptanceReport r;
                    try { r = d.CanDesignateCell(c); } catch (Exception ex) { err = ex.GetType().Name + ": " + ex.Message; break; }
                    if (r.Accepted && Testers.Any(t => t.CanReach(c, PathEndMode.Touch, Danger.Deadly))) { cell = c; break; }   // a cell the archmages can reach
                }
            }
            catch (Exception ex) { err = ex.GetType().Name; }
            if (err != null) { e.done = true; e.result = "ERROR in the order's own check: " + err; return; }
            if (!cell.IsValid) { e.done = true; e.result = "NO CELL on this map takes the order (needs ground/water/rock/item that is not here)"; return; }
            e.cell = cell; used.Add(cell);
            e.before = Describe(cell);
            try { d.DesignateSingleCell(cell); }
            catch (Exception ex) { e.done = true; e.result = "ERROR marking: " + ex.GetType().Name + ": " + ex.Message; return; }
            if (e.def != null && map.designationManager.DesignationAt(cell, e.def) == null)
            {
                // some orders mark another cell than the one clicked (a geyser - at its own cell)
                Designation near = map.designationManager.SpawnedDesignationsOfDef(e.def).FirstOrDefault(x => x.target.Cell.DistanceTo(cell) <= 2.5f);
                if (near != null) { e.cell = near.target.Cell; used.Add(e.cell); }
                else if (map.designationManager.AllDesignationsAt(cell).Count == 0) { e.done = true; e.result = "the order took the cell but laid no designation"; }
            }
        }

        /// <summary>What the map may lack, made beforehand so every order finds its place: a pool of lava (for "seal a lava
        /// core" and "let the lava set") and still shining water on shallow water (for "fill shining flasks").</summary>
        private static void Prepare(IntVec3 at, HashSet<IntVec3> used)
        {
            try
            {
                IntVec3 lava = CellFinder.RandomClosewalkCellNear(at + new IntVec3(10, 0, 0), map, 3);
                if (lava.IsValid && LavaPools.Pour(map, lava)) used.Add(lava);
                IntVec3 w = CellFinder.RandomClosewalkCellNear(at + new IntVec3(-10, 0, 0), map, 3);
                TerrainDef shallow = DefDatabase<TerrainDef>.GetNamedSilentFail("WaterShallow");
                if (w.IsValid && shallow != null && LightMirror.StillDef != null && w.GetEdifice(map) == null)
                { map.terrainGrid.SetTerrain(w, shallow); GenSpawn.Spawn(LightMirror.StillDef, w, map); }
            }
            catch (Exception e) { Log.Warning("[Avir works test] preparing the places: " + e.GetType().Name + " " + e.Message); }
        }

        private static string SafeLabel(Designator d) { try { return d.Label; } catch { return d.GetType().Name; } }

        private static string Describe(IntVec3 c)
        {
            string t = c.GetTerrain(map)?.defName ?? "?";
            var things = c.GetThingList(map).Where(x => !(x is Pawn) && x.def.category != ThingCategory.Mote && x.def.category != ThingCategory.Filth).Select(x => x.def.defName).ToList();
            return t + (things.Count > 0 ? " + " + string.Join(", ", things) : "");
        }

        // ------------------------------------------------------------------ watching

        public static void Tick()
        {
            if (!running || map == null || Find.CurrentMap != map) return;
            int now = Find.TickManager.TicksGame;
            foreach (Pawn p in Testers) { Hediff_ArcaneCore c = Mages.Core(p); if (c != null) c.arcana = c.Capacity; if (p?.needs?.food != null) p.needs.food.CurLevelPercentage = 1f; if (p?.needs?.rest != null) p.needs.rest.CurLevelPercentage = 1f; }   // arcana, food, rest kept full: the test is of the works, not of the store
            foreach (Entry e in Entries)
            {
                if (e.done) continue;
                if (!e.started && Testers.Any(p => Targets(p?.CurJob, e.cell))) e.started = true;
                bool marked = e.def != null ? map.designationManager.DesignationAt(e.cell, e.def) != null : map.designationManager.AllDesignationsAt(e.cell).Count > 0;
                if (!marked)
                {
                    e.done = true; e.doneTick = now; e.after = Describe(e.cell);
                    // the mark taken off by the work is the work done; some change what the cell alone does not show (a plant's
                    // growth, a crystal beside it) - so said, not failed
                    e.result = (e.after == e.before ? "DONE (the change is not on the cell itself)" : "DONE") + " in " + ((now - startTick) / 2500f).ToString("0.0") + " h";
                }
            }
            if (now % 2500 == 0) Write("running");
            if (now >= untilTick || Entries.All(e => e.done)) Finish();
        }

        private static bool Targets(Job j, IntVec3 c)
        {
            if (j == null) return false;
            return j.targetA.Cell == c || j.targetB.Cell == c || j.targetC.Cell == c || (j.targetQueueA != null && j.targetQueueA.Any(t => t.Cell == c));
        }

        private static void Finish()
        {
            running = false;
            foreach (Entry e in Entries.Where(x => !x.done))
            {
                e.after = Describe(e.cell);
                // a standing order (clay, marsh gas, a silt pit) keeps its mark: it worked if the cell shows its fruit
                if (e.after != e.before) { e.done = true; e.result = "DONE (a standing order - the mark stays; the cell changed)"; continue; }
                e.result = (e.started ? "TAKEN UP but not finished" : "NOT TAKEN UP") + " - " + Why(e);
            }
            Write("finished");
            int ok = Entries.Count(e => e.result != null && e.result.StartsWith("DONE"));
            Log.Warning("[Avir works test] finished: " + ok + " of " + Entries.Count + " done. Report: " + FilePath);
            Messages.Message("Arcane works test finished: " + ok + " of " + Entries.Count + " done. Report: " + FilePath, MessageTypeDefOf.NeutralEvent, false);
        }

        private static string Why(Entry e)
        {
            var alive = Testers.Where(x => x != null && x.Spawned && !x.Dead).ToList();
            if (alive.Count == 0) return "no archmage left alive";
            return string.Join(" || ", alive.Select(p => p.LabelShort + ": " + WhyFor(e, p)));
        }

        private static string WhyFor(Entry e, Pawn p)
        {
            var why = new List<string>();
            Hediff_ArcaneCore c = Mages.Core(p);
            if (e.def != null && c != null && ArcaneWork.KindsOf(e.def.defName, c) != null) { string w = ArcaneWork.Why(c, e.def.defName); if (w != null) why.Add("rules: " + w); }
            if (!p.CanReach(e.cell, PathEndMode.Touch, Danger.Deadly)) why.Add("cannot reach the cell");
            var takers = new List<string>(); var errs = new List<string>();
            var givers = DefDatabase<WorkGiverDef>.AllDefsListForReading.Where(x => x.Worker is WorkGiver_Scanner && (x.workType?.defName == "Avir_MagicWork" || x.defName.StartsWith("Avir_"))).ToList();
            var own = e.def == null ? givers : givers.Where(g => g.defName == e.def.defName || Uses((WorkGiver_Scanner)g.Worker, e.def)).ToList();
            if (own.Count == 0) own = givers;
            foreach (WorkGiverDef g in own)
            {
                var s = (WorkGiver_Scanner)g.Worker;
                if (own.Count == givers.Count && !s.HasJobOnCell(p, e.cell, true) && !e.cell.GetThingList(map).Any(t => s.HasJobOnThing(p, t, true))) continue;
                if (g.workType != null && p.workSettings != null) { int pr = p.workSettings.GetPriority(g.workType); if (pr == 0) takers.Add(g.defName + ": its work type " + g.workType.defName + " is OFF for him" + (p.WorkTypeIsDisabled(g.workType) ? " (barred by his story)" : "")); }
                // only the givers of this order's own designation (or any, when the order's designation is unknown); each asked
                // twice - by itself (as a caster looks for work) and forced (as when the player orders it by hand)
                try
                {
                    bool self = s.HasJobOnCell(p, e.cell, false), forced = s.HasJobOnCell(p, e.cell, true);
                    if (!self && !forced)
                        foreach (Thing t in e.cell.GetThingList(map)) { self |= s.HasJobOnThing(p, t, false); forced |= s.HasJobOnThing(p, t, true); }
                    if (self || forced) takers.Add(g.defName + (self ? " (takes it itself)" : " (ONLY when ordered by hand)"));
                    if (s.ShouldSkip(p, false)) takers.Add(g.defName + ": ShouldSkip=true (it never looks)");
                    if (s.PotentialWorkCellsGlobal(p) is IEnumerable<IntVec3> cells && !cells.Contains(e.cell)) takers.Add(g.defName + ": the cell is NOT in its list of work cells");
                }
                catch (Exception ex) { errs.Add(g.defName + ": " + ex.GetType().Name); }
            }
            why.Add(takers.Count == 0 ? "its own work giver does not take this cell (or there is none of its name)" : string.Join("; ", takers));
            if (errs.Count > 0) why.Add("ERRORS in: " + string.Join("; ", errs));
            return string.Join("; ", why);
        }

        private static bool Uses(WorkGiver_Scanner s, DesignationDef d)
        {
            try { return s.def.defName.EndsWith(d.defName.Replace("Avir_", "")); } catch { return false; }
        }

        private static void Write(string state)
        {
            try
            {
                var lines = new List<string>
                {
                    "Arcane works test - " + state + " - build " + Avir.AvirDiag.BuildStamp,
                    "game hours since start: " + ((Find.TickManager.TicksGame - startTick) / 2500f).ToString("0.0") + ", archmages: " + Testers.Count,
                    ""
                };
                foreach (Pawn p in Testers.Where(x => x != null))
                    lines.Add("ARCHMAGE " + p.LabelShort + ": " + (p.Dead ? "dead" : p.CurJobDef?.defName ?? "no job") + ", food " + ((p.needs?.food?.CurLevelPercentage ?? 1f) * 100f).ToString("0") + "%, barred work: " + p.CombinedDisabledWorkTags + (p.InMentalState ? ", mental state " + p.MentalStateDef.defName : ""));
                lines.Add("");
                foreach (Entry e in Entries)
                    lines.Add(e.key + " | " + e.label + " | cell " + e.cell + " | before: " + e.before + " | after: " + (e.after ?? "-") + " | " + (e.result ?? (e.started ? "in work" : "waiting")));
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, lines);
                if (state == "finished") Log.Message("[Avir works test]\n" + string.Join("\n", lines));
            }
            catch (Exception ex) { Log.Error("[Avir works test] could not write the report: " + ex); }
        }
    }

    public class GameComponent_WorksTest : GameComponent
    {
        private int autoAt = -1;
        public GameComponent_WorksTest(Game game) { }
        public override void StartedNewGame() { try { if (autoAt < 0 && !WorksTest.running && File.Exists(WorksTest.FlagPath)) { File.Delete(WorksTest.FlagPath); autoAt = 600; } } catch { } }
        public override void GameComponentTick()
        {
            if (autoAt > 0 && --autoAt == 0)
            {
                Map m = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
                Pawn first = m?.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                if (m != null) WorksTest.Start(m, first?.Position ?? m.Center);
            }
            if (WorksTest.running) WorksTest.Tick();
        }
    }
}

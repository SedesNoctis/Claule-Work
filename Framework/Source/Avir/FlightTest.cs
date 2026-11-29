using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlightGene;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Avir
{
    /// <summary>The Avir's flight tried by itself (the author, 29 Nov: "close with autotests what I cannot check by hand").
    /// First the defs and the patch (the arriveModes slip of Fix272, the Vanilla Expanded trouble of Fix276); then the raids
    /// of the Avir factions out of the sky - both ways in, through the game's own raid and straight through the worker with
    /// a big flock (Fix274: a cell of its own for each); then the Soar: off the map onto the world (the Avir_Flight object),
    /// down as a caravan, the Soar of a caravan (the one who cannot fly stays behind), and down at a place on a map that is
    /// there. What needs a new map made (a place with no map, an attack on a settlement) is tried only as far as the API
    /// goes and marked "not checked by code". Report: the log and Config/Avir/FlightTest.txt. Each line: what / result / why.</summary>
    public static class FlightTest
    {
        private class Step
        {
            public string name;
            public Action start;
            public Func<bool> done;     // null - nothing to wait for
            public Action check;
            public int timeout = 1500;
        }

        private static readonly List<string> lines = new List<string>();
        private static readonly List<Step> steps = new List<Step>();
        private static int index = -1, startedAt, errorsAt;
        private static Map map;
        private static IntVec3 home;
        private static PlanetTile far1 = PlanetTile.Invalid, far2 = PlanetTile.Invalid;
        public static bool running;
        public static readonly List<string> errors = new List<string>();
        private static readonly List<Pawn> made = new List<Pawn>();
        private static readonly HashSet<int> skyBefore = new HashSet<int>();
        private static readonly List<AvirFlightIncoming> skies = new List<AvirFlightIncoming>();
        private static readonly List<Pawn> flock = new List<Pawn>();
        private static IncidentParms parms;
        private static Pawn flyer, companion;
        private static TravellingTransporters flight;
        private static Caravan caravan;
        private static IntVec3 landCell;
        private static int lettersBefore;

        public static string FilePath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "FlightTest.txt");
        public static string FlagPath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "autotest-flight.flag");

        private const string OK = "OK", FAIL = "FAIL", SKIP = "SKIPPED", NOT = "NOT CHECKED BY CODE";

        private static void Line(string what, string result, string why)
        {
            lines.Add(what + " / " + result + " / " + why);
        }

        private static void Check(string what, bool ok, string why) => Line(what, ok ? OK : FAIL, why);

        private static void Guard(string what, Action a)
        {
            try { a(); }
            catch (Exception e) { Line(what, FAIL, "THREW: " + e.GetType().Name + ": " + e.Message); }
        }

        [DebugAction("Avir", "Flight: TEST ALL (raids out of the sky, mass landing, Soar; report)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Run() => Start(Find.CurrentMap);

        [DebugAction("Avir", "Flight: test report now (and stop)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ReportNow() { if (steps.Count > 0) Finish("stopped by hand"); }

        public static void Start(Map m)
        {
            if (running || m == null) return;
            map = m;
            lines.Clear(); errors.Clear(); made.Clear();
            Pawn first = m.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            home = first?.Position ?? m.Center;
            Build();
            index = -1; running = true;
            if (Current.Game.GetComponent<GameComponent_FlightTest>() == null) Current.Game.components.Add(new GameComponent_FlightTest(Current.Game));
            Find.TickManager.CurTimeSpeed = TimeSpeed.Superfast;
            Next();
        }

        private static void Build()
        {
            steps.Clear();
            steps.Add(new Step { name = "defs and patch", start = Statics });
            steps.Add(new Step { name = "raid at the edge (game's raid)", start = () => RaidIncident("Avir_FlyIn"), done = Down, check = () => CheckFlock("raid at the edge (game's raid)", false) });
            steps.Add(new Step { name = "raid into the colony (game's raid)", start = () => RaidIncident("Avir_FlyInCenter"), done = Down, check = () => CheckFlock("raid into the colony (game's raid)", true) });
            steps.Add(new Step { name = "mass landing at the edge (worker, 16)", start = () => RaidWorker("Avir_FlyIn", 16), done = Down, check = () => CheckFlock("mass landing at the edge (worker, 16)", false) });
            steps.Add(new Step { name = "mass landing into the colony (worker, 16)", start = () => RaidWorker("Avir_FlyInCenter", 16), done = Down, check = () => CheckFlock("mass landing into the colony (worker, 16)", true) });
            steps.Add(new Step { name = "Soar off the map, down as a caravan", start = SoarFromMap, done = Arrived, check = CheckCaravanArrival, timeout = 60000 });
            steps.Add(new Step { name = "Soar of a caravan (one stays behind)", start = SoarFromCaravan, done = Arrived, check = CheckCaravanSoar, timeout = 60000 });
            steps.Add(new Step { name = "flight down at a place on this map", start = LandAtPlace, done = LandedYet, check = CheckLanded, timeout = 60000 });
            steps.Add(new Step { name = "the ways that make a map (API only)", start = MapMaking });
        }

        private static void Next()
        {
            Cleanup();
            index++;
            if (index >= steps.Count) { Finish("finished"); return; }
            Step s = steps[index];
            startedAt = Find.TickManager.TicksGame;
            errorsAt = errors.Count;
            try { s.start?.Invoke(); }
            catch (Exception e) { Line(s.name + ": start", FAIL, "THREW: " + e.GetType().Name + ": " + e.Message); s.done = null; s.check = null; }
            Write("running");
            if (s.done == null) { Errors(s.name); Next(); }
        }

        public static void Tick()
        {
            if (!running || index < 0 || index >= steps.Count) return;
            Step s = steps[index];
            bool timedOut = Find.TickManager.TicksGame - startedAt > s.timeout;
            bool ready;
            try { ready = s.done == null || s.done(); }
            catch (Exception e) { Line(s.name + ": waiting", FAIL, "THREW: " + e.GetType().Name + ": " + e.Message); ready = true; }
            if (!ready && !timedOut) return;
            if (!ready) Line(s.name, FAIL, "did not end in " + s.timeout + " ticks");
            if (s.check != null) Guard(s.name + ": check", s.check);
            Errors(s.name);
            Next();
        }

        private static void Errors(string name)
        {
            int n = errors.Count - errorsAt;
            Check(name + ": errors in the log", n == 0, n == 0 ? "none" : n + ": " + string.Join(" | ", errors.Skip(errorsAt).Take(3).Select(x => x.Length > 160 ? x.Substring(0, 160) : x)));
        }

        // ---------------------------------------------------------------- the defs, the patch, the workers

        private static void Statics()
        {
            Guard("defs", () =>
            {
                ThingDef inc = AvirFlight.Incoming;
                Check("Avir_FlightIncoming (the fall without a pod)", inc != null && inc.thingClass == typeof(AvirFlightIncoming), inc == null ? "def missing" : "class " + inc.thingClass?.Name);
                WorldObjectDef wo = DefDatabase<WorldObjectDef>.GetNamedSilentFail("Avir_Flight");
                Check("Avir_Flight (a flight on the world map)", wo != null && typeof(TravellingTransporters).IsAssignableFrom(wo.worldObjectClass), wo == null ? "def missing - the Soar would fall back to a drop pod" : "class " + wo.worldObjectClass?.Name);
                Check("Avir_FlightExhaustion (tired after the flight)", AvirFlight.Tired != null, AvirFlight.Tired == null ? "def missing" : "there");
                Check("Avir_CrimsonRage (the A'Shai drink it on landing)", AvirFlight.Rage != null, AvirFlight.Rage == null ? "def missing" : "there");
                AbilityDef soar = DefDatabase<AbilityDef>.GetNamedSilentFail("Flight_Soar");
                Check("Flight_Soar ability with its world flight", soar?.comps?.Any(c => c is CompProperties_AbilityFlyToTile) == true, soar == null ? "def missing" : "comp " + (soar.comps?.Any(c => c is CompProperties_AbilityFlyToTile) == true ? "there" : "missing"));
            });
            foreach (string m in new[] { "Avir_FlyIn", "Avir_FlyInCenter" })
            {
                string mm = m;
                Guard("arrival mode " + mm, () =>
                {
                    PawnsArrivalModeDef d = DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail(mm);
                    Type want = mm == "Avir_FlyIn" ? typeof(PawnsArrivalModeWorker_AvirFlyIn) : typeof(PawnsArrivalModeWorker_AvirFlyInCenter);
                    Check("arrival mode " + mm, d?.Worker != null && d.Worker.GetType() == want, d == null ? "def missing" : "worker " + d.Worker?.GetType().Name);
                    foreach (string sname in new[] { "ImmediateAttack", "ImmediateAttackSmart" })
                    {
                        RaidStrategyDef sd = DefDatabase<RaidStrategyDef>.GetNamedSilentFail(sname);
                        if (sd == null) { Line(mm + " in the raid strategy " + sname, SKIP, "no such strategy"); continue; }
                        bool inIt = sd.arriveModes?.Contains(d) == true;
                        Check(mm + " in the raid strategy " + sname, inIt, inIt ? "the patch Avir_FlightRaids.xml took" : "not in arriveModes - the patch did not take (the Fix272 slip)");
                    }
                });
            }
            Guard("Vanilla Expanded and the centre worker", () =>
            {
                Type decl = typeof(PawnsArrivalModeWorker_AvirFlyInCenter).GetMethod("Arrive").DeclaringType;
                Check("the centre worker has its own Arrive (Fix276)", decl == typeof(PawnsArrivalModeWorker_AvirFlyInCenter), "declared by " + decl?.Name + (decl == typeof(PawnsArrivalModeWorker_AvirFlyInCenter) ? "" : " - Vanilla Expanded would log an error on every start"));
            });
            Guard("who may fly in", () =>
            {
                var avir = Find.FactionManager.AllFactions.Where(f => AvirFlight.AvirFaction(f)).ToList();
                Line("Avir factions in this game", avir.Count > 0 ? OK : SKIP, avir.Count == 0 ? "none - the raid checks below are skipped" : string.Join(", ", avir.Select(f => f.def.defName + (f.HostileTo(Faction.OfPlayer) ? " (hostile)" : " (not hostile)"))));
                PawnsArrivalModeDef d = DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail("Avir_FlyIn");
                if (d == null) return;
                Faction a = avir.FirstOrDefault(f => f.HostileTo(Faction.OfPlayer)) ?? avir.FirstOrDefault();
                if (a != null) Check("an Avir faction may fly in", d.Worker.CanUseWith(new IncidentParms { target = map, faction = a, points = 600f }), a.def.defName);
                Faction other = Find.FactionManager.AllFactions.FirstOrDefault(f => !AvirFlight.AvirFaction(f) && !f.IsPlayer && f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction);
                if (other != null) Check("a non-Avir faction may not fly in", !d.Worker.CanUseWith(new IncidentParms { target = map, faction = other, points = 600f }), other.def.defName);
            });
            Guard("a landing cell", () =>
            {
                int bad = 0; var seen = new HashSet<IntVec3>();
                for (int i = 0; i < 30; i++)
                {
                    IntVec3 c = AvirFlight.Spot(home, map, 8, seen);
                    if (!c.InBounds(map) || !c.Standable(map) || c.Roofed(map) || seen.Contains(c)) bad++;
                    seen.Add(c);
                }
                Check("AvirFlight.Spot: 30 cells round the colony, each open, under the sky, not taken", bad == 0, bad == 0 ? "all good" : bad + " bad (roofed, not standable or taken twice)");
            });
        }

        // ---------------------------------------------------------------- the raids

        private static void NoteSkies()
        {
            skyBefore.Clear();
            foreach (Thing t in map.listerThings.AllThings) if (t is AvirFlightIncoming) skyBefore.Add(t.thingIDNumber);
        }

        private static void TakeSkies()
        {
            skies.Clear(); flock.Clear();
            foreach (Thing t in map.listerThings.AllThings.ToList())
                if (t is AvirFlightIncoming s && !skyBefore.Contains(s.thingIDNumber)) { skies.Add(s); flock.AddRange(s.innerContainer.OfType<Pawn>()); }
        }

        private static Faction AvirEnemy() => Find.FactionManager.AllFactions.Where(f => AvirFlight.AvirFaction(f) && f.HostileTo(Faction.OfPlayer) && !f.defeated).RandomElementWithFallback();

        private static void RaidIncident(string mode)
        {
            skies.Clear(); flock.Clear();
            Faction f = AvirEnemy();
            string name = mode == "Avir_FlyIn" ? "raid at the edge (game's raid)" : "raid into the colony (game's raid)";
            if (f == null) { Line(name, SKIP, "no hostile Avir faction in this game"); steps[index].done = null; steps[index].check = null; return; }
            NoteSkies();
            parms = new IncidentParms { target = map, faction = f, points = 600f, raidStrategy = RaidStrategyDefOf.ImmediateAttack, raidArrivalMode = DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail(mode), forced = true };
            bool went = IncidentDefOf.RaidEnemy.Worker.TryExecute(parms);
            TakeSkies();
            Check(name + ": the raid fired", went, f.def.defName + ", 600 points, mode " + (parms.raidArrivalMode?.defName ?? "?"));
            Check(name + ": they come down on wings (no pod)", skies.Count > 0 && flock.Count > 0, skies.Count + " falls, " + flock.Count + " pawns in them");
            Cells(name);
            if (skies.Count == 0) { steps[index].done = null; steps[index].check = null; }
        }

        private static void RaidWorker(string mode, int count)
        {
            skies.Clear(); flock.Clear();
            string name = "mass landing " + (mode == "Avir_FlyIn" ? "at the edge" : "into the colony") + " (worker, " + count + ")";
            Faction f = AvirEnemy() ?? Find.FactionManager.AllFactions.Where(x => AvirFlight.AvirFaction(x) && !x.defeated).RandomElementWithFallback();
            if (f == null) { Line(name, SKIP, "no Avir faction in this game"); steps[index].done = null; steps[index].check = null; return; }
            PawnKindDef kind = f.def.basicMemberKind ?? f.def.pawnGroupMakers?.SelectMany(g => g.options).Select(o => o.kind).FirstOrDefault(k => k.RaceProps.Humanlike);
            if (kind == null) { Line(name, SKIP, f.def.defName + " has no pawn kind to make"); steps[index].done = null; steps[index].check = null; return; }
            var pawns = new List<Pawn>();
            for (int i = 0; i < count; i++) { Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f)); pawns.Add(p); made.Add(p); }
            NoteSkies();
            PawnsArrivalModeDef d = DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail(mode);
            parms = new IncidentParms { target = map, faction = f, points = 600f, spawnCenter = IntVec3.Invalid };
            bool ok = d.Worker.TryResolveRaidSpawnCenter(parms);
            Check(name + ": a centre found", ok && parms.spawnCenter.IsValid && parms.spawnCenter.InBounds(map), "centre " + parms.spawnCenter);
            d.Worker.Arrive(pawns, parms);
            TakeSkies();
            Check(name + ": every pawn has its own fall", skies.Count == count && flock.Count == count, skies.Count + " falls, " + flock.Count + " of " + count + " pawns in them");
            Cells(name);
        }

        /// <summary>Fix274: a cell of its own for each, under the open sky, a loose flock.</summary>
        private static void Cells(string name)
        {
            if (skies.Count == 0) return;
            var cells = skies.Select(s => s.Position).ToList();
            int distinct = cells.Distinct().Count();
            Check(name + ": a cell of its own for each (Fix274)", distinct == cells.Count, distinct + " cells for " + cells.Count + " falls");
            int roofed = cells.Count(c => c.Roofed(map)), stand = cells.Count(c => !c.Standable(map));
            Check(name + ": under the open sky, on standing ground", roofed == 0 && stand == 0, roofed + " roofed, " + stand + " not standable");
            int ticks0 = skies.Min(s => s.ticksToImpact), ticks1 = skies.Max(s => s.ticksToImpact);
            Line(name + ": they touch down one after another", skies.Count < 2 || ticks1 > ticks0 ? OK : FAIL, "falls of " + ticks0 + ".." + ticks1 + " ticks");
        }

        private static bool Down() => skies.Count > 0 && skies.All(s => !s.Spawned) && Find.TickManager.TicksGame - startedAt > 5;

        private static void CheckFlock(string name, bool center)
        {
            var landed = flock.Where(p => p.Spawned && p.Map == map && !p.Dead).ToList();
            Check(name + ": all stand on the map", landed.Count == flock.Count, landed.Count + " of " + flock.Count + (flock.Count - landed.Count > 0 ? " (" + string.Join(", ", flock.Except(landed).Select(p => p.LabelShort + (p.Dead ? " dead" : p.Spawned ? " elsewhere" : " not spawned"))) + ")" : ""));
            var humans = flock.Where(p => p.RaceProps.Humanlike && !p.Dead).ToList();
            var ashai = humans.Where(p => AvirFlight.AShai(p.Faction)).ToList();
            var others = humans.Except(ashai).ToList();
            if (ashai.Count > 0)
            {
                HediffDef rage = DefDatabase<HediffDef>.GetNamedSilentFail("Avir_CrimsonRage");
                int r = rage == null ? 0 : ashai.Count(p => p.health.hediffSet.HasHediff(rage));
                Check(name + ": the A'Shai drank Crimson Rage", rage != null && r == ashai.Count, r + " of " + ashai.Count);
            }
            if (others.Count > 0)
            {
                int t = AvirFlight.Tired == null ? 0 : others.Count(p => p.health.hediffSet.HasHediff(AvirFlight.Tired));
                Check(name + ": the others are tired from the flight", AvirFlight.Tired != null && t == others.Count, t + " of " + others.Count);
            }
            if (skies.Count > 0)
            {
                IntVec3 mid = new IntVec3(Mathf.RoundToInt((float)skies.Average(s => s.Position.x)), 0, Mathf.RoundToInt((float)skies.Average(s => s.Position.z)));
                int edge = Mathf.Min(Mathf.Min(mid.x, mid.z), Mathf.Min(map.Size.x - 1 - mid.x, map.Size.z - 1 - mid.z));
                float col = map.mapPawns.FreeColonistsSpawned.Select(c => c.Position.DistanceTo(mid)).DefaultIfEmpty(-1f).Min();
                Line(name + ": where they came down", center ? (col >= 0f && col < 40f ? OK : FAIL) : OK, "centre " + mid + ", " + edge + " cells from the edge, " + (col < 0 ? "no colonist" : col.ToString("0") + " from the nearest colonist") + (center ? " (into the colony: wanted < 40)" : " (at the edge: by the game's distant drop spot)"));
            }
        }

        // ---------------------------------------------------------------- the Soar

        private static bool FindTiles()
        {
            if (far1.Valid && far2.Valid) return true;
            PlanetTile t1, t2;
            if (!TileFinder.TryFindPassableTileWithTraversalDistance(map.Tile, 2, 4, out t1, t => Find.WorldObjects.MapParentAt(t) == null)) return false;
            PlanetTile a = t1;
            if (!TileFinder.TryFindPassableTileWithTraversalDistance(t1, 2, 4, out t2, t => t != map.Tile && t != a && Find.WorldObjects.MapParentAt(t) == null)) return false;
            far1 = t1; far2 = t2;
            return true;
        }

        private static Pawn MakeFlyer(string name)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true));
            p.Name = new NameTriple("Test", name, name);
            AbilityDef soar = DefDatabase<AbilityDef>.GetNamedSilentFail("Flight_Soar");
            if (soar != null && p.abilities?.GetAbility(soar) == null) p.abilities?.GainAbility(soar);
            made.Add(p);
            return p;
        }

        private static TravellingTransporters FlightWith(Pawn p) =>
            Find.WorldObjects.AllWorldObjects.OfType<TravellingTransporters>().FirstOrDefault(t => !t.Destroyed && t.ContainsPawn(p));

        private static bool Arrived() => flight == null || flight.Destroyed || !Find.WorldObjects.Contains(flight);

        private static bool LandedYet()
        {
            if (Arrived() && skies.Count == 0) TakeSkies();
            return flyer != null && flyer.Spawned;
        }

        private static void Halt() { steps[index].done = null; steps[index].check = null; }

        private static void SoarFromMap()
        {
            const string n = "Soar off the map";
            if (!FindTiles()) { Line(n, SKIP, "no free passable tile 2-4 away on the world"); Halt(); return; }
            flyer = MakeFlyer("Soar flyer");
            GenSpawn.Spawn(flyer, CellFinder.RandomClosewalkCellNear(home, map, 5), map);
            CompAbilityEffect_FlyToTile comp = CaravanSoar.SoarOf(flyer);
            Check(n + ": the flyer has the Soar", comp != null, comp == null ? "no Flight_Soar ability on the test pawn" : "there, range " + comp.FlyProps.maxTileDistance);
            if (comp == null) { Halt(); return; }
            Check(n + ": the target is in range", Find.WorldGrid.TraversalDistanceBetween(map.Tile, far1) <= comp.FlyProps.maxTileDistance, "tile " + far1 + ", " + Find.WorldGrid.TraversalDistanceBetween(map.Tile, far1) + " away");
            // the same launch the ability makes after the world targeter and the panel (both need a click)
            AccessTools.Method(typeof(CompAbilityEffect_FlyToTile), "LaunchTo").Invoke(comp, new object[] { new List<Pawn> { flyer }, (int)map.Tile, (int)far1, new TransportersArrivalAction_FormCaravan() });
            Check(n + ": the flyer left the map", !flyer.Spawned, flyer.Spawned ? "still on the map" : "gone up");
            flight = FlightWith(flyer);
            Check(n + ": a flight of Avir on the world map, not a pod", flight != null && flight.def.defName == "Avir_Flight", flight == null ? "no world object carries the flyer" : "world object " + flight.def.defName);
            Check(n + ": the flyer is tired at take-off", AvirFlight.Tired != null && flyer.health.hediffSet.HasHediff(AvirFlight.Tired), "Avir_FlightExhaustion " + (flyer.health.hediffSet.HasHediff(AvirFlight.Tired) ? "there" : "missing"));
            if (flight == null) Halt();
        }

        private static void CheckCaravanArrival()
        {
            const string n = "Soar off the map: down as a caravan";
            caravan = Find.WorldObjects.Caravans.FirstOrDefault(c => c.ContainsPawn(flyer));
            Check(n, caravan != null && caravan.Tile == far1, caravan == null ? "no caravan holds the flyer" : "caravan at tile " + caravan.Tile + " (wanted " + far1 + ")");
            Line(n + ": the flight itself took", OK, (Find.TickManager.TicksGame - startedAt) + " ticks");
        }

        private static void SoarFromCaravan()
        {
            const string n = "Soar of a caravan";
            if (!FindTiles()) { Line(n, SKIP, "no free tiles on the world"); Halt(); return; }
            flyer = MakeFlyer("Caravan flyer");
            companion = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true));
            companion.Name = new NameTriple("Test", "Walker", "Walker");
            made.Add(companion);
            caravan = CaravanMaker.MakeCaravan(new[] { flyer, companion }, Faction.OfPlayer, far1, true);
            Check(n + ": the flyer can fly, the walker cannot", CaravanSoar.CanFly(flyer) && !CaravanSoar.CanFly(companion), "flyer " + CaravanSoar.CanFly(flyer) + ", walker " + CaravanSoar.CanFly(companion));
            bool gizmo = CaravanSoar.Gizmos(caravan).OfType<Command_Action>().Any(g => g.defaultLabel == "Soar");
            Check(n + ": the caravan has the Soar command", gizmo, gizmo ? "there" : "missing");
            object plan = AccessTools.Method(typeof(CaravanSoar), "Make").Invoke(null, new object[] { caravan });
            var tr = Traverse.Create(plan);
            string refusal = tr.Field("refusal").GetValue<string>();
            bool holds = tr.Field("groundHolds").GetValue<bool>();
            Check(n + ": the plan - the walker stays and goes on as a caravan", refusal == null && holds, refusal ?? ("ground holds: " + holds));
            if (refusal != null) { Halt(); return; }
            // the same launch the command makes after the world targeter (a click)
            AccessTools.Method(typeof(CaravanSoar), "Launch").Invoke(null, new object[] { caravan, plan, far2 });
            flight = FlightWith(flyer);
            Check(n + ": a flight of Avir on the world map", flight != null && flight.def.defName == "Avir_Flight", flight == null ? "no world object carries the flyer" : flight.def.defName);
            Check(n + ": the walker stays at the old tile", !caravan.Destroyed && caravan.ContainsPawn(companion) && !caravan.ContainsPawn(flyer), caravan.Destroyed ? "the caravan is gone" : "caravan of " + caravan.PawnsListForReading.Count);
            if (flight == null) Halt();
        }

        private static void CheckCaravanSoar()
        {
            const string n = "Soar of a caravan: down as a caravan";
            Caravan c = Find.WorldObjects.Caravans.FirstOrDefault(x => x.ContainsPawn(flyer));
            Check(n, c != null && c.Tile == far2, c == null ? "no caravan holds the flyer" : "caravan at tile " + c.Tile + " (wanted " + far2 + ")");
        }

        private static void LandAtPlace()
        {
            const string n = "flight down at a place on this map";
            if (!FindTiles()) { Line(n, SKIP, "no free tiles on the world"); Halt(); return; }
            flyer = MakeFlyer("Landing flyer");
            landCell = AvirFlight.Spot(home, map, 10);
            lettersBefore = Find.LetterStack.LettersListForReading.Count;
            var action = new TransportersArrivalAction_AvirLand(landCell);
            Check(n + ": no long event on a map that is there", !action.ShouldUseLongEvent(new List<ActiveTransporterInfo>(), map.Tile), "map tile " + map.Tile);
            var info = new ActiveTransporterInfo { openDelay = 110 };
            info.innerContainer.TryAddOrTransfer(flyer);
            flight = (TravellingTransporters)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamedSilentFail("Avir_Flight") ?? WorldObjectDefOf.TravellingTransporters);
            flight.Tile = far1;
            flight.SetFaction(Faction.OfPlayer);
            flight.destinationTile = map.Tile;
            flight.arrivalAction = action;
            Find.WorldObjects.Add(flight);
            flight.AddTransporter(info, false);
            NoteSkies();
        }

        private static void CheckLanded()
        {
            const string n = "flight down at a place on this map";
            Line(n + ": the fall", skies.Count > 0 ? OK : FAIL, skies.Count > 0 ? "a fall on wings at " + skies[0].Position + " (" + skies[0].def.defName + ")" : "no Avir fall seen");
            Check(n + ": the flyer stands on this map", flyer.Spawned && flyer.Map == map, flyer.Spawned ? "at " + flyer.Position : "not spawned");
            if (!flyer.Spawned) return;
            float d = flyer.Position.DistanceTo(landCell);
            Check(n + ": near the cell chosen", d <= 12f, d.ToString("0.0") + " cells from " + landCell);
            Check(n + ": under the open sky", !flyer.Position.Roofed(map), flyer.Position.Roofed(map) ? "under a roof" : "open");
            bool letter = Find.LetterStack.LettersListForReading.Skip(lettersBefore).Any(l => l.Label.ToString() == "Landed");
            Check(n + ": the letter", letter, letter ? "\"Landed\" sent" : "no letter");
        }

        private static void MapMaking()
        {
            Guard("down at a place with no map", () =>
            {
                var a = new TransportersArrivalAction_AvirLand();
                bool longEv = far1.Valid && a.ShouldUseLongEvent(new List<ActiveTransporterInfo>(), far1);
                Check("down at a place with no map: it would make the map (long event, GeneratesMap)", far1.Valid && longEv && a.GeneratesMap, far1.Valid ? "tile " + far1 + ": long event " + longEv + ", GeneratesMap " + a.GeneratesMap : "no free tile");
                Line("down at a place with no map: the map made and the landing near its middle", NOT, "making a new map in the test game is heavy and leaves a map behind; try once by hand");
            });
            Guard("attack a settlement", () =>
            {
                Settlement st = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Faction != null && s.Faction.HostileTo(Faction.OfPlayer) && !s.HasMap);
                if (st == null) { Line("attack a settlement: the ways in", SKIP, "no hostile settlement without a map"); return; }
                foreach (string m in new[] { "Avir_FlyIn", "Avir_FlyInCenter" })
                {
                    PawnsArrivalModeDef d = DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail(m);
                    var a = new TransportersArrivalAction_AttackSettlement(st, d);
                    PawnsArrivalModeDef got = Traverse.Create(a).Field("arrivalMode").GetValue<PawnsArrivalModeDef>();
                    Check("attack a settlement (" + m + "): the action carries our way in", d != null && got == d, st.LabelCap + ", mode " + (got?.defName ?? "null"));
                }
                Line("attack a settlement: the settlement's map made and the flight coming down in it", NOT, "needs the enemy settlement's map made; the coming-down itself is the same worker as the raids above");
            });
            Line("the world targeter and the panel \"Where to come down\"", NOT, "they wait for a click; the launches behind them are called straight");
            Line("chicks on the backs of the flyers", NOT, "the test makes no chicks");
            Line("drawing: the wings coming down, the shadow, the flight's icon on the world map", NOT, "look by eye");
        }

        // ---------------------------------------------------------------- the end

        private static void Cleanup()
        {
            try
            {
                foreach (Pawn p in flock.ToList()) if (p != null && !p.Destroyed) { if (!made.Contains(p)) made.Add(p); }
                flock.Clear(); skies.Clear();
                foreach (Pawn p in made.ToList())
                {
                    if (p == null || p.Destroyed) continue;
                    Caravan c = p.GetCaravan();
                    if (c != null) { c.RemovePawn(p); if (!c.Destroyed && c.PawnsListForReading.Count == 0) c.Destroy(); }
                    p.Destroy(DestroyMode.Vanish);
                    if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
                }
                made.Clear();
                foreach (Caravan c in Find.WorldObjects.Caravans.Where(x => x.PawnsListForReading.Count == 0).ToList()) c.Destroy();
            }
            catch (Exception e) { Log.Warning("[Avir flight test] cleaning: " + e.GetType().Name + ": " + e.Message); }
        }

        private static void Finish(string state)
        {
            index = steps.Count;
            Cleanup();
            running = false;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            Write(state);
            int fails = lines.Count(l => l.Contains(" / " + FAIL + " / "));
            Log.Warning("[Avir flight test] " + state + ": " + lines.Count + " lines, " + fails + " FAIL. Report: " + FilePath);
            Messages.Message("Flight test " + state + ": " + fails + " FAIL. Report: " + FilePath, fails > 0 ? MessageTypeDefOf.NegativeEvent : MessageTypeDefOf.NeutralEvent, false);
        }

        private static void Write(string state)
        {
            try
            {
                var all = new List<string> { "Flight test - " + state + " - build " + AvirDiag.BuildStamp, "what / result / why", "" };
                all.AddRange(lines);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, all);
                if (state != "running") Log.Message("[Avir flight test]\n" + string.Join("\n", all));
            }
            catch (Exception ex) { Log.Warning("[Avir flight test] could not write the report: " + ex.Message); }
        }
    }

    /// <summary>Every error the log takes while the flight test runs is kept for its report.</summary>
    [HarmonyPatch(typeof(Log), nameof(Log.Error), new[] { typeof(string) })]
    public static class Patch_FlightTestErrors
    {
        public static void Prefix(string text)
        {
            if (FlightTest.running && FlightTest.errors.Count < 500) FlightTest.errors.Add(text ?? "");
        }
    }

    public class GameComponent_FlightTest : GameComponent
    {
        private int autoAt = -1;
        public GameComponent_FlightTest(Game game) { }
        public override void StartedNewGame() { try { if (autoAt < 0 && !FlightTest.running && File.Exists(FlightTest.FlagPath)) { File.Delete(FlightTest.FlagPath); autoAt = 900; } } catch { } }
        public override void GameComponentTick()
        {
            if (autoAt > 0 && --autoAt == 0)
            {
                Map m = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
                if (m != null) FlightTest.Start(m);
            }
            if (FlightTest.running) FlightTest.Tick();
        }
    }
}

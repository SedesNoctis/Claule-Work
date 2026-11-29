using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Avir.Linarian
{
    /// <summary>The Singers tried by themselves (the author, 29 Nov: "close with autotests what I cannot check by hand").
    /// A test Singer of the player (every star lit, the shadow open, unhurt, never hungry) sings every tactic through
    /// LinarianActs.Do - the very function the buttons and the Heralds call - each at a fresh place, over three fresh
    /// unarmed foes, a wild beast and one of her own. Before and after: their states (hediffs, mental state, faction,
    /// downed, form, veil), what she said, new pawns, things and conditions of the map. Then the forms, the veil and the
    /// cult are checked by hand-written asserts. The report goes to the log and to Config/Avir/LinarianTest.txt.
    /// Chance-made songs ("No one sleeps") are tried up to three times before "NOTHING SEEN" is written.</summary>
    public static class LinarianTest
    {
        private class Test
        {
            public string name, tactic;
            public Action prep;            // after the scene is made, before the song (sleepers, cultists, a wound to lift)
            public Action<Gene_LinarianSong> toggle;   // a variant of the tactic (mass sowing, age mode...)
            public Func<string> custom;    // a hand-written check instead of the song (forms, veil, cult): sung at once
            public Func<string> read;      // ...and read after the wait (null - the custom result stands)
            public int wait = 250;
            public int tries;
            public string result;
        }

        private static readonly List<Test> tests = new List<Test>();
        private static Map map;
        private static Pawn her, ally, beast;
        private static Gene_LinarianSong g;
        private static readonly List<Pawn> foes = new List<Pawn>();
        private static int index = -1, until;
        private static IntVec3 place;
        private static readonly List<IntVec3> places = new List<IntVec3>();
        private static readonly Dictionary<Pawn, string> before = new Dictionary<Pawn, string>();
        private static readonly HashSet<int> pawnsBefore = new HashSet<int>(), thingsBefore = new HashSet<int>(), herHediffs = new HashSet<int>();
        private static readonly List<GameCondition> conditionsBefore = new List<GameCondition>();
        private static WeatherDef weatherBefore;
        private static HashSet<Message> messagesBefore = new HashSet<Message>();
        private static string customResult;
        private const float Sweep = 12f;
        public static bool running;

        public static string FilePath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "LinarianTest.txt");
        public static string FlagPath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "autotest-linarians.flag");

        /// <summary>The test Singer cannot be hurt (her foes are real and fight back).</summary>
        public static bool Shielded(Pawn p) => running && p != null && p == her;

        // ---------------------------------------------------------------- the list

        private static void Build()
        {
            tests.Clear();
            var sleepers = new HashSet<string> { "D1", "D2", "D3", "D4", "D5" };
            var cult = new HashSet<string> { "C2", "C3", "C4", "C5" };
            var scarred = new HashSet<string> { "SL", "S4", "S5" };
            var keys = LinarianTactics.All.Distinct().ToList();
            if (!keys.Contains("SL")) keys.Add("SL");
            foreach (string t in keys)
            {
                var x = new Test { name = t + " " + Safe(() => LinarianTactics.Label(t)), tactic = t };
                if (sleepers.Contains(t)) x.prep = SleepFoes;
                else if (cult.Contains(t)) x.prep = () => MakeCultists(2, 0.7f);
                else if (scarred.Contains(t)) x.prep = () => LinarianActs.Do(her, g, "S1", new LocalTargetInfo(foes[0]));
                else if (t == "F3") x.prep = () => g.store = Mathf.Max(g.store, 50f);
                if (t == "T5" || t == "T4" || t == "P4" || t == "P5") x.wait = 400;
                tests.Add(x);
            }
            // the variants the Singer can tick
            void Variant(string t, string what, Action<Gene_LinarianSong> on, Action prep = null)
                => tests.Add(new Test { name = t + " (" + what + ")", tactic = t, toggle = on, prep = prep });
            Variant("C1", "mass sowing", s => s.adoreMass = true);
            Variant("C4", "last order to all", s => s.lastOrderMass = true, () => MakeCultists(2, 0.7f));
            Variant("C5", "convert one", s => s.convertOne = true, () => MakeCultists(1, 0.7f));
            Variant("S1", "rend a crowd", s => s.rendMass = true);
            Variant("T2", "age mode", s => s.ageMode = true);
            Variant("T4", "flare mode", s => s.flareMode = true);
            Variant("L1", "own too", s => s.lullOwn = true);
            // the dead voice (F1): aimed at a voice, not a pawn or a cell - not in Do
            tests.Add(new Test { name = "F1 the dead voice", custom = DeadVoice });
            // hand-written asserts
            foreach (string form in new[] { LinarianTactics.Doe, LinarianTactics.Crow, LinarianTactics.Wolf })
            {
                string f = form;
                tests.Add(new Test { name = "FORM " + f + ": enter, hold, leave", custom = () => FormEnter(f), read = () => FormLeave(f), wait = 300 });
            }
            tests.Add(new Test { name = "VEIL: veil, hold, unveil", custom = VeilOn, read = VeilOff, wait = 300 });
            tests.Add(new Test { name = "CULT: sow, devoted, not hostile, stays on the map, converted", custom = CultSow, read = CultRead, wait = 600 });
        }

        // ---------------------------------------------------------------- dev actions

        [DebugAction("Avir", "Linarians: TEST ALL (a test Singer sings every tactic, report)", actionType = DebugActionType.ToolMap, allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Run() => Start(Find.CurrentMap, Verse.UI.MouseCell());

        [DebugAction("Avir", "Linarians: test report now (and stop)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ReportNow() { if (tests.Count > 0) Finish(); }

        public static void Start(Map m, IntVec3 at)
        {
            if (running || m == null) return;
            if (LinarianDefOf.Avir_Linarian == null || LinarianDefOf.Avir_LinarianSong == null) { Log.Error("[Avir linarian test] no Linarian defs"); return; }
            map = m;
            her = MakeSinger(m, at);
            if (her == null) return;
            g = Linarian.Song(her);
            if (g == null) { Log.Error("[Avir linarian test] the test Singer has no song gene"); return; }
            Build();
            // every star lit, the shadow open, every point given (the dev buttons of the song tab, by hand)
            g.shadow = true;
            foreach (LinarianNode n in LinarianNetwork.Nodes) g.opened.Add(n.key);
            g.songLevel = Mathf.Max(g.songLevel, g.opened.Count - Gene_LinarianSong.StartPoints);
            g.ready.Clear();
            herHediffs.Clear();
            foreach (Hediff h in her.health.hediffSet.hediffs) herHediffs.Add(h.loadID);
            // places: open cells far apart and away from the colonists, so one song does not reach the next or the colony
            places.Clear();
            var colonists = m.mapPawns.FreeColonistsSpawned.Where(p => p != her).ToList();
            foreach (IntVec3 c in GenRadial.RadialCellsAround(at, 70f, true))
            {
                if (places.Count >= tests.Count) break;
                if (!c.InBounds(m) || !c.Standable(m) || c.Fogged(m) || c.GetTerrain(m).IsWater || c.CloseToEdge(m, 8)) continue;
                if (places.Any(x => x.DistanceTo(c) < 14f)) continue;
                if (colonists.Any(x => x.Position.DistanceTo(c) < 16f)) continue;
                places.Add(c);
            }
            if (places.Count == 0) places.Add(at);
            index = -1; running = true;
            if (Current.Game.GetComponent<GameComponent_LinarianTest>() == null) Current.Game.components.Add(new GameComponent_LinarianTest(Current.Game));
            Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            Next();
        }

        /// <summary>A Singer of the player made as the wild ones are (LinarianPresence.MakeHerOwn), then given to the colony.</summary>
        private static Pawn MakeSinger(Map m, IntVec3 at)
        {
            try
            {
                PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Avir_Herald") ?? PawnKindDefOf.Colonist;
                var req = new PawnGenerationRequest(kind, Faction.OfPlayer, PawnGenerationContext.NonPlayer, m.Tile,
                    forceGenerateNewPawn: true, fixedGender: Gender.Female, forcedXenotype: LinarianDefOf.Avir_Linarian);
                Pawn p = PawnGenerator.GeneratePawn(req);
                LinarianPresence.MakeHerOwn(p);
                if (p.Faction != Faction.OfPlayer) p.SetFaction(Faction.OfPlayer);
                p.Name = new NameTriple("Test", "Singer", "Singer");
                GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(at, m, 3), m);
                if (!Linarian.Is(p)) Log.Warning("[Avir linarian test] the test Singer is not a Linarian: " + p.genes?.Xenotype?.defName);
                return p;
            }
            catch (Exception e) { Log.Error("[Avir linarian test] could not make the test Singer: " + e); return null; }
        }

        // ---------------------------------------------------------------- one test

        private static void Next()
        {
            index++;
            if (index >= tests.Count) { Finish(); return; }
            Setup(tests[index]);
        }

        private static void Setup(Test t)
        {
            place = places[index % places.Count];
            customResult = null;
            try
            {
                Scene();
                g.lullOwn = g.adoreMass = g.lastOrderMass = g.convertOne = g.rendMass = g.ageMode = g.flareMode = false;
                t.toggle?.Invoke(g);
                LinarianTactics.firstZone = place;
                t.prep?.Invoke();
                Snapshot();
                if (t.custom != null) customResult = t.custom();
                else
                {
                    LocalTargetInfo target;
                    switch (LinarianTactics.AimOf(t.tactic, g))
                    {
                        case LinarianTactics.Aim.Pawn: target = new LocalTargetInfo(foes[0]); break;
                        case LinarianTactics.Aim.Cell: target = new LocalTargetInfo(place); break;
                        default: target = new LocalTargetInfo(her); break;
                    }
                    LinarianActs.Do(her, g, t.tactic, target);
                }
            }
            catch (Exception e) { t.result = "THREW when sung: " + e.GetType().Name + ": " + e.Message; }
            until = Find.TickManager.TicksGame + t.wait;
            Write("running");
        }

        /// <summary>The scene: three unarmed foes round the place, a wild beast, one of her own, and her five steps away.</summary>
        private static void Scene()
        {
            foreach (Pawn f in foes) Kill(f);
            foes.Clear();
            Kill(ally); Kill(beast);
            Faction enemy = Find.FactionManager.RandomEnemyFaction(false, false, true, TechLevel.Industrial) ?? Find.FactionManager.RandomEnemyFaction();
            for (int i = 0; i < 3; i++)
            {
                Pawn f = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, enemy, forceGenerateNewPawn: true));
                f.equipment?.DestroyAllEquipment();
                f.Name = new NameTriple("Test", "Foe " + (i + 1), "Foe " + (i + 1));
                GenSpawn.Spawn(f, CellFinder.RandomClosewalkCellNear(place + new IntVec3(i - 1, 0, 1), map, 1), map);
                foes.Add(f);
            }
            PawnKindDef animal = DefDatabase<PawnKindDef>.GetNamedSilentFail("Muffalo") ?? DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(k => k.RaceProps != null && k.RaceProps.Animal && !k.RaceProps.predator);
            if (animal != null)
            {
                beast = PawnGenerator.GeneratePawn(new PawnGenerationRequest(animal, null));
                GenSpawn.Spawn(beast, CellFinder.RandomClosewalkCellNear(place + new IntVec3(2, 0, -2), map, 1), map);
            }
            ally = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true));
            ally.Name = new NameTriple("Test", "Her own", "Her own");
            GenSpawn.Spawn(ally, CellFinder.RandomClosewalkCellNear(place + new IntVec3(-4, 0, 3), map, 1), map);
            Restore();
            her.Position = CellFinder.RandomClosewalkCellNear(place + new IntVec3(-5, 0, 0), map, 1);
            her.Notify_Teleported();
            her.jobs?.StopAll();
        }

        private static void Snapshot()
        {
            before.Clear();
            foreach (Pawn p in Watched()) before[p] = State(p);
            pawnsBefore.Clear();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned) pawnsBefore.Add(p.thingIDNumber);
            thingsBefore.Clear();
            foreach (Thing x in GenRadial.RadialDistinctThingsAround(place, map, Sweep, true)) thingsBefore.Add(x.thingIDNumber);
            conditionsBefore.Clear();
            conditionsBefore.AddRange(map.gameConditionManager.ActiveConditions);
            weatherBefore = map.weatherManager.curWeather;
            messagesBefore = new HashSet<Message>(LiveMessages());
        }

        private static IEnumerable<Pawn> Watched()
        {
            yield return her;
            foreach (Pawn f in foes) yield return f;
            if (beast != null) yield return beast;
            if (ally != null) yield return ally;
        }

        public static void Tick()
        {
            if (!running || map == null) return;
            if (her != null && !her.Dead)
            {
                if (her.needs?.food != null) her.needs.food.CurLevelPercentage = 1f;
                if (her.needs?.rest != null) her.needs.rest.CurLevelPercentage = 1f;
                if (Find.TickManager.TicksGame % 60 == 0) Safe(() => { Gene_ArcaneHunger.Feed(her, 1f); return ""; });
            }
            if (Find.TickManager.TicksGame < until) return;
            Test t = tests[index];
            if (t.result == null)
            {
                try
                {
                    if (t.custom != null) t.result = t.read != null ? t.read() : customResult;
                    else
                    {
                        string r = Read();
                        if (r == null && t.tries < 2) { t.tries++; Clean(); Setup(t); return; }   // a chance-made song: once more
                        t.result = (r ?? "NOTHING SEEN") + Said() + (t.tries > 0 ? "  [try " + (t.tries + 1) + "]" : "");
                    }
                }
                catch (Exception e) { t.result = "THREW when read: " + e.GetType().Name + ": " + e.Message; }
            }
            Clean();
            Next();
        }

        /// <summary>What changed since the song; null - nothing.</summary>
        private static string Read()
        {
            var parts = new List<string>();
            foreach (var kv in before)
            {
                Pawn p = kv.Key;
                string now = p.Destroyed && !p.Dead ? "gone" : State(p);
                if (now != kv.Value) parts.Add(Who(p) + ": " + Diff(kv.Value, now));
            }
            var newPawns = map.mapPawns.AllPawnsSpawned.Where(p => !pawnsBefore.Contains(p.thingIDNumber)).ToList();
            if (newPawns.Count > 0) parts.Add("new pawns: " + string.Join(", ", newPawns.Select(p => p.kindDef.defName).Distinct()) + " x" + newPawns.Count);
            var newThings = GenRadial.RadialDistinctThingsAround(place, map, Sweep, true)
                .Where(x => !thingsBefore.Contains(x.thingIDNumber) && !(x is Pawn) && x.def.category != ThingCategory.Mote && x.def.category != ThingCategory.Ethereal && x.def.category != ThingCategory.Filth).ToList();
            if (newThings.Count > 0) parts.Add("new things: " + string.Join(", ", newThings.Select(x => x.def.defName).Distinct()));
            var newCond = map.gameConditionManager.ActiveConditions.Where(c => !conditionsBefore.Contains(c)).ToList();
            if (newCond.Count > 0) parts.Add("conditions: +" + string.Join(" +", newCond.Select(c => c.def.defName)));
            if (map.weatherManager.curWeather != weatherBefore) parts.Add("weather -> " + map.weatherManager.curWeather?.defName);
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }

        private static string Said()
        {
            var said = LiveMessages().Where(m => !messagesBefore.Contains(m)).Select(m => m.text).Where(x => !x.NullOrEmpty()).Take(2).ToList();
            return said.Count == 0 ? "" : "  | said: " + string.Join(" / ", said.Select(x => x.Length > 90 ? x.Substring(0, 90) + "..." : x));
        }

        private static List<Message> LiveMessages()
        {
            try { return (HarmonyLib.AccessTools.Field(typeof(Messages), "liveMessages")?.GetValue(null) as List<Message>) ?? new List<Message>(); }
            catch { return new List<Message>(); }
        }

        private static string Who(Pawn p) => p == her ? "SINGER" : p == ally ? "her own" : p == beast ? "beast" : "foe " + (foes.IndexOf(p) + 1);

        // ---------------------------------------------------------------- the forms, the veil, the cult (asserts)

        private static string FormEnter(string form)
        {
            string was = LinarianVeil.InForm(her);
            LinarianActs.Do(her, g, form, new LocalTargetInfo(her));
            string now = LinarianVeil.InForm(her);
            customResult = "before: " + (was ?? "none") + ", after the song: " + (now ?? "none") + (now == form ? " OK" : " FAIL (not in the form)");
            return customResult;
        }

        private static string FormLeave(string form)
        {
            string held = LinarianVeil.InForm(her);
            string r = customResult + "; after 5 s: " + (held ?? "none") + (held == form ? " OK" : " FAIL (fell out)");
            LinarianVeil.ClearForm(her);
            string left = LinarianVeil.InForm(her);
            return r + "; ClearForm: " + (left ?? "none") + (left == null ? " OK" : " FAIL (still in it)");
        }

        private static string VeilOn()
        {
            bool was = LinarianVeil.Veiled(her);
            LinarianActs.Do(her, g, LinarianTactics.Veil, new LocalTargetInfo(her));
            bool now = LinarianVeil.Veiled(her);
            customResult = "before: " + was + ", after G1: " + now + (now ? " OK" : " FAIL");
            return customResult;
        }

        private static string VeilOff()
        {
            bool held = LinarianVeil.Veiled(her);
            LinarianVeil.Unveil(her);
            bool after = LinarianVeil.Veiled(her);
            return customResult + "; after 5 s: " + held + (held ? " OK" : " FAIL") + "; Unveil: " + after + (!after ? " OK" : " FAIL");
        }

        private static string CultSow()
        {
            Pawn q = foes[0];
            var r = new List<string>();
            r.Add("before: hostile to her " + q.HostileTo(her) + ", to the colony " + q.HostileTo(Faction.OfPlayer));
            LinarianCult.SowOne(her, g, q);
            float w = LinarianActs.Worship(q);
            r.Add("sown: worship " + w.ToString("0.00") + (w > 0f ? " OK" : " FAIL (no adoration)"));
            // the stream grows by the hours: raised by hand to fervent, as days of it would
            Hediff h = q.health.hediffSet.GetFirstHediffOfDef(LinarianHediffs.Avir_Adoration);
            if (h != null) h.Severity = 0.7f;
            bool cultist = LinarianCult.IsCultist(q);
            r.Add("cultist " + cultist + (cultist ? " OK" : " FAIL"));
            r.Add("hostile to her " + q.HostileTo(her) + (q.HostileTo(her) ? " FAIL" : " OK"));
            r.Add("to the colony " + q.HostileTo(Faction.OfPlayer) + (q.HostileTo(Faction.OfPlayer) ? " FAIL" : " OK"));
            r.Add("to her own " + q.HostileTo(ally) + (ally != null && q.HostileTo(ally) ? " FAIL" : " OK"));
            // ordered off the map: the job must not start
            IntVec3 edge = CellFinder.RandomEdgeCell(map);
            var leave = JobMaker.MakeJob(JobDefOf.Goto, edge);
            leave.exitMapOnArrival = true;
            q.jobs.StartJob(leave, JobCondition.InterruptForced);
            bool left = q.CurJob == leave || q.CurJob?.exitMapOnArrival == true;
            r.Add("ordered to leave: " + (left ? "took the job FAIL" : "refused OK"));
            customResult = string.Join("; ", r);
            return customResult;
        }

        private static string CultRead()
        {
            Pawn q = foes[0];
            var r = new List<string> { customResult };
            bool here = q.Spawned && q.Map == map && !q.Dead;
            r.Add("after 10 s: on the map " + here + (here ? " OK" : " FAIL") + ", still cultist " + LinarianCult.IsCultist(q) + ", worship " + LinarianActs.Worship(q).ToString("0.00"));
            r.Add("comrades not of the cult: " + LinarianCult.Comrades(q).Count(x => foes.Contains(x)));
            bool turned = LinarianActs.ConvertOne(her, q);
            r.Add("converted: " + turned + ", faction " + (q.Faction == Faction.OfPlayer ? "player OK" : (q.Faction?.Name ?? "none") + " FAIL"));
            return string.Join("; ", r);
        }

        private static string DeadVoice()
        {
            var v = new SongVoice { name = "Test voice", skill = SkillDefOf.Shooting, level = 14, worth = 1f };
            g.voices.Add(v);
            int skillBefore = her.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? -1;
            string st = State(her);
            LinarianActs.DeadVoice(her, g, v);
            string now = State(her);
            int skillAfter = her.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? -1;
            g.voices.Remove(v);
            return "shooting " + skillBefore + " -> " + skillAfter + "; singer: " + (st == now ? "no change" : Diff(st, now)) + Said();
        }

        // ---------------------------------------------------------------- preparations

        private static void SleepFoes()
        {
            foreach (Pawn f in foes) LinarianHediffs.Sleep(f, GenDate.TicksPerHour * 2, her);
        }

        private static void MakeCultists(int n, float worship)
        {
            for (int i = 0; i < n && i < foes.Count; i++) LinarianSource.Add(foes[i], LinarianHediffs.Avir_Adoration, her, -1, worship);
        }

        // ---------------------------------------------------------------- cleaning

        /// <summary>The place wiped: every test pawn gone, every new pawn and thing of the song gone, new conditions ended,
        /// the weather back; the Singer whole and out of any form.</summary>
        private static void Clean()
        {
            try
            {
                foreach (Pawn f in foes) Kill(f);
                foes.Clear();
                Kill(ally); ally = null;
                Kill(beast); beast = null;
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
                    if (p != her && !pawnsBefore.Contains(p.thingIDNumber) && !p.Destroyed) p.Destroy();
                foreach (Thing x in GenRadial.RadialDistinctThingsAround(place, map, Sweep, true).ToList())
                    if (!thingsBefore.Contains(x.thingIDNumber) && x != her && !x.Destroyed && !(x is Pawn pw && pw.Faction == Faction.OfPlayer && pawnsBefore.Contains(pw.thingIDNumber))) x.Destroy();
                foreach (GameCondition c in map.gameConditionManager.ActiveConditions.ToList())
                    if (!conditionsBefore.Contains(c)) c.End();
                if (weatherBefore != null && map.weatherManager.curWeather != weatherBefore) map.weatherManager.TransitionTo(weatherBefore);
            }
            catch (Exception e) { Log.Warning("[Avir linarian test] cleaning: " + e.GetType().Name + ": " + e.Message); }
            Restore();
        }

        private static void Kill(Pawn p)
        {
            if (p == null) return;
            try
            {
                if (p.Corpse != null && !p.Corpse.Destroyed) p.Corpse.Destroy();
                if (!p.Destroyed) p.Destroy();
            }
            catch { }
        }

        /// <summary>The Singer whole again: alive, out of every form and veil, every hediff the songs gave her gone, out of
        /// any mental state, every cooldown cleared.</summary>
        private static void Restore()
        {
            if (her == null) return;
            try
            {
                if (her.Dead) ResurrectionUtility.TryResurrect(her);
                if (LinarianVeil.InForm(her) != null) LinarianVeil.ClearForm(her);
                if (LinarianVeil.Veiled(her)) LinarianVeil.Unveil(her);
                foreach (Hediff h in her.health.hediffSet.hediffs.ToList())
                    if (!herHediffs.Contains(h.loadID) && !(h is Hediff_AddedPart)) her.health.RemoveHediff(h);
                her.MentalState?.RecoverFromState();
                g.ready.Clear();
                g.chantSince = Enumerable.Repeat(-999999, Gene_LinarianSong.Slots).ToList();
                LinarianTactics.firstZone = IntVec3.Invalid;
                if (!her.Spawned && !her.Dead) GenSpawn.Spawn(her, place, map);
            }
            catch (Exception e) { Log.Warning("[Avir linarian test] restoring the Singer: " + e.GetType().Name + ": " + e.Message); }
        }

        // ---------------------------------------------------------------- reading a pawn

        private static string State(Pawn p)
        {
            if (p.Dead) return "dead";
            var hs = p.health.hediffSet.hediffs.Select(h => h.def.defName).OrderBy(x => x);
            string ms = p.MentalStateDef?.defName ?? "-";
            string form = LinarianVeil.InForm(p) ?? "-";
            return string.Join(",", hs) + " | mind " + ms + " | faction " + (p.Faction?.Name ?? "none") + " | " + (p.Downed ? "downed" : "up")
                   + " | form " + form + (LinarianVeil.Veiled(p) ? " veiled" : "") + " | at " + p.Position.x + "," + p.Position.z;
        }

        private static string Diff(string a, string b)
        {
            if (b == "dead" || b == "gone") return b.ToUpperInvariant();
            string[] pa = a.Split('|'), pb = b.Split('|');
            var ha = pa[0].Split(',').Select(x => x.Trim()).Where(x => x != "").ToList();
            var hb = pb[0].Split(',').Select(x => x.Trim()).Where(x => x != "").ToList();
            var bits = new List<string>();
            var added = hb.Except(ha).Distinct().ToList();
            var gone = ha.Except(hb).Distinct().ToList();
            if (added.Count > 0) bits.Add("+" + string.Join(" +", added));
            if (gone.Count > 0) bits.Add("-" + string.Join(" -", gone));
            for (int i = 1; i < Math.Min(pa.Length, pb.Length) - 1; i++) if (pa[i] != pb[i]) bits.Add(pa[i].Trim() + " -> " + pb[i].Trim());
            if (pa.Length > 5 && pb.Length > 5)
            {
                IntVec3 A = Cell(pa[pa.Length - 1]), B = Cell(pb[pb.Length - 1]);
                float d = A.DistanceTo(B);
                if (d > 4f) bits.Add("moved " + d.ToString("0"));
            }
            return bits.Count > 0 ? string.Join(", ", bits) : "moved a little";
        }

        private static IntVec3 Cell(string s)
        {
            string[] xz = s.Replace("at", "").Trim().Split(',');
            return xz.Length == 2 && int.TryParse(xz[0], out int x) && int.TryParse(xz[1], out int z) ? new IntVec3(x, 0, z) : IntVec3.Zero;
        }

        private static string Safe(Func<string> f) { try { return f(); } catch { return "?"; } }

        // ---------------------------------------------------------------- report

        private static void Finish()
        {
            running = false;
            Clean();
            Write("finished");
            int bad = tests.Count(t => t.result != null && (t.result.StartsWith("NOTHING") || t.result.StartsWith("THREW") || t.result.Contains("FAIL")));
            Log.Warning("[Avir linarian test] finished: " + tests.Count(t => t.result != null) + " checks, " + bad + " did nothing, failed or threw. Report: " + FilePath);
            Messages.Message("Linarian test finished. Report: " + FilePath, MessageTypeDefOf.NeutralEvent, false);
        }

        private static void Write(string state)
        {
            try
            {
                var lines = new List<string> { "Linarian test - " + state + " - build " + Avir.AvirDiag.BuildStamp, "" };
                foreach (Test t in tests) lines.Add(t.name + " => " + (t.result ?? "-"));
                lines.Add("");
                lines.Add("NOT CHECKED BY CODE: how the songs look and sound; the Herald (non-player) branches of D1/C2-C4; the song tab and its buttons");
                lines.Add("(the hunger paid, cooldowns, warming up); long effects (adoration growing over days, the cult's hourly life, the map guard");
                lines.Add("lasting 9-12 h, sleep wards at night); wild Heralds arriving and their courtship; the wild gods ritual.");
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, lines);
                if (state == "finished") Log.Message("[Avir linarian test]\n" + string.Join("\n", lines));
            }
            catch (Exception ex) { Log.Error("[Avir linarian test] could not write the report: " + ex); }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Pawn), nameof(Pawn.PreApplyDamage))]
    public static class Patch_LinarianTestShield
    {
        public static bool Prefix(Pawn __instance, ref bool __1)
        {
            if (!LinarianTest.Shielded(__instance)) return true;
            __1 = true;   // absorbed
            return false;
        }
    }

    public class GameComponent_LinarianTest : GameComponent
    {
        private int autoAt = -1;
        public GameComponent_LinarianTest(Game game) { }
        public override void StartedNewGame() { try { if (autoAt < 0 && !LinarianTest.running && File.Exists(LinarianTest.FlagPath)) { File.Delete(LinarianTest.FlagPath); autoAt = 600; } } catch { } }
        public override void GameComponentTick()
        {
            if (autoAt > 0 && --autoAt == 0)
            {
                Map m = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
                Pawn first = m?.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                if (m != null) LinarianTest.Start(m, first?.Position ?? m.Center);
            }
            if (LinarianTest.running) LinarianTest.Tick();
        }
    }
}

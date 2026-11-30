using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace Avir.Artifactorics
{
    /// <summary>The artifacts tried by themselves (the author, 29 Nov: "close with autotests what I cannot check by hand").
    /// A test artificer (an Avir of the colony, drafted so he stands still, unhurt but for the measured blows) takes, one
    /// after another: every amulet of every necklace and core, every artifact of every rim and heart, every arm of a
    /// garment and of a weapon opened to its last cell, the telekinesis circle, every ability stone (cast at a downed foe),
    /// every amulet path with its slot (its ability cast too), the named amulets, a battery into a drained artifact; then
    /// every artifact building is raised with stones in its sockets and left working. Before and after: his stats, his
    /// hediffs and abilities, the charge, blows taken and dealt (the same blows before the stone and after), the foe's
    /// state, new things round. The report goes to the log and to Config/Avir/ArtifactsTest.txt.</summary>
    public static class ArtifactsTest
    {
        private class Test
        {
            public string name;
            public Func<string> setup;   // returns a first part of the result (or null)
            public Func<string> read;    // after the wait
            public int wait = 60;
            public string first, result;
        }

        private static readonly List<Test> tests = new List<Test>();
        private static Map map;
        private static Pawn smith, foe;
        private static int index = -1, until;
        private static IntVec3 place;
        private static readonly List<IntVec3> places = new List<IntVec3>();
        private static readonly HashSet<int> smithHediffs = new HashSet<int>(), pawnsBefore = new HashSet<int>(), thingsBefore = new HashSet<int>();
        private static readonly HashSet<AbilityDef> smithAbilities = new HashSet<AbilityDef>();
        private static readonly List<GameCondition> conditionsBefore = new List<GameCondition>();
        private static Dictionary<StatDef, float> statsBefore = new Dictionary<StatDef, float>();
        private static string smithBefore, foeBefore;
        private static float takenBefore, dealtBefore;
        private static ThingDef garmentDef, weaponDef;
        private static Thing building;
        private static readonly List<float> chargeBefore = new List<float>();
        private static ArtifactState current;
        private static bool measuring;
        private const float Sweep = 9f;
        public static bool running;

        public static string FilePath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "ArtifactsTest.txt");
        public static string FlagPath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "autotest-artifacts.flag");

        /// <summary>The test artificer cannot be hurt, except by the blows the test measures.</summary>
        public static bool Shielded(Pawn p) => running && !measuring && p != null && p == smith;

        private static IEnumerable<ArtifactMetalDef> Metals => ArtifactoricsDatabase.Metals ?? new List<ArtifactMetalDef>();
        private static ArtifactMetalDef Heart(bool psychic) => Metals.Where(m => m.allowedAsHeart && m.IsPsychic == psychic).FirstOrDefault() ?? Metals.FirstOrDefault(m => m.allowedAsHeart);
        private static ArtifactMetalDef RimFor(ArtifactMetalDef heart) => ArtifactMetalChoice.Rims.FirstOrDefault(m => m != heart);

        // ---------------------------------------------------------------- the list

        private static void Build()
        {
            tests.Clear();
            void Add(string n, Func<string> s, Func<string> r, int wait = 60) => tests.Add(new Test { name = n, setup = s, read = r, wait = wait });

            // 1. every amulet of every necklace and core: made, worn, known as the worn amulet
            foreach (ArtifactMetalDef n in ArtifactMetalChoice.Necklaces.ToList())
                foreach (ArtifactMetalDef c in ArtifactMetalChoice.CoresFor(n).ToList())
                {
                    ArtifactMetalDef nn = n, cc = c;
                    Add("AMULET " + nn.defName + " + " + cc.defName, () => WearAmulet(nn, cc, null), ReadAmuletWorn, 30);
                }
            // 2. every artifact of every rim and heart: made as an item, set into a garment, worn
            foreach (ArtifactMetalDef rim in ArtifactMetalChoice.Rims.ToList())
                foreach (ArtifactMetalDef heart in ArtifactMetalChoice.HeartsFor(rim).ToList())
                {
                    ArtifactMetalDef r = rim, h = heart;
                    Add("ARTIFACT rim " + r.defName + " + heart " + h.defName, () => WearArtifact(r, h), ReadArtifactWorn, 30);
                }
            // 3. every arm, to its last cell
            foreach (ArtifactArmDef arm in DefDatabase<ArtifactArmDef>.AllDefsListForReading.Where(a => a.carrier != ArtifactCarrier.Building).OrderBy(a => a.carrier).ThenBy(a => a.armNumber))
            {
                ArtifactArmDef a = arm;
                Add("ARM " + a.carrier + " " + a.defName + " (all cells)", () => SetArm(a), ReadEffect, 300);
            }
            Add("TELEKINESIS circle (all sockets)", SetTelekinesis, ReadEffect, 300);
            // 4. every ability stone, cast
            foreach (ArtifactAbilityDef d in DefDatabase<ArtifactAbilityDef>.AllDefsListForReading)
            {
                ArtifactAbilityDef dd = d;
                Add("STONE " + dd.defName, () => SetStone(dd), () => ReadCast(dd.ability), 300);
            }
            // 5. every amulet path with its slot
            foreach (AmuletSubclassDef s in DefDatabase<AmuletSubclassDef>.AllDefsListForReading)
            {
                AmuletSubclassDef ss = s;
                Add("AMULET PATH " + ss.caste?.defName + " / " + ss.defName, () => SetPath(ss), () => ReadCast(ss.slotAbility), 300);
            }
            // 6. the named amulets of the factions (the dev buttons)
            Add("NAMED AMULET A'Shaign (silver + tisserium)", () => WearNamed("ArtifactMetal_Silver", "ArtifactMetal_Tisserium"), ReadAmuletWorn, 60);
            Add("NAMED AMULET A'Schialis (gold + essentium)", () => WearNamed("ArtifactMetal_Gold", "ArtifactMetal_Essentium"), ReadAmuletWorn, 60);
            // 7. charge: a drained artifact and a battery
            Add("CHARGE: drained to 10%, one battery used", SetCharge, ReadCharge, 30);
            Add("CHARGE: spent by a working arm over 10 s (shields, drafted)", () => SetArm(ArtifactArmDefOf.ArtifactArm_Shields), ReadEffect, 600);
            // 8. every artifact building
            foreach (ThingDef d in DefDatabase<ThingDef>.AllDefsListForReading.Where(x => x.GetCompProperties<CompProperties_ArtifactHost>() != null))
            {
                ThingDef dd = d;
                Add("BUILDING " + dd.defName, () => SetBuilding(dd), ReadBuilding, 2500);
            }
        }

        // ---------------------------------------------------------------- dev actions

        [DebugAction("Artifactorics", "Artifacts: TEST ALL (a test artificer tries every amulet, artifact, arm, stone, building; report)", actionType = DebugActionType.ToolMap, allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Run() => Start(Find.CurrentMap, Verse.UI.MouseCell());

        [DebugAction("Artifactorics", "Artifacts: test report now (and stop)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ReportNow() { if (tests.Count > 0) Finish(); }

        public static void Start(Map m, IntVec3 at)
        {
            if (running || m == null) return;
            if (ArtifactoricsDatabase.Metals == null || ArtifactoricsDatabase.Metals.Count == 0) { Log.Error("[Avir artifacts test] no artifact metals"); return; }
            map = m;
            smith = MakeSmith(m, at);
            if (smith == null) return;
            garmentDef = PickGarment(smith);
            weaponDef = PickWeapon();
            Build();
            places.Clear();
            var colonists = m.mapPawns.FreeColonistsSpawned.Where(p => p != smith).ToList();
            foreach (IntVec3 c in GenRadial.RadialCellsAround(at, 60f, true))
            {
                if (places.Count >= 40) break;
                if (!c.InBounds(m) || !c.Standable(m) || c.Fogged(m) || c.GetTerrain(m).IsWater || c.CloseToEdge(m, 8)) continue;
                if (places.Any(x => x.DistanceTo(c) < 12f)) continue;
                if (colonists.Any(x => x.Position.DistanceTo(c) < 14f)) continue;
                if (GenRadial.RadialCellsAround(c, 2.9f, true).Any(x => !x.InBounds(m) || !x.Standable(m))) continue;   // room for a building
                places.Add(c);
            }
            if (places.Count == 0) places.Add(at);
            index = -1; running = true;
            if (Current.Game.GetComponent<GameComponent_ArtifactsTest>() == null) Current.Game.components.Add(new GameComponent_ArtifactsTest(Current.Game));
            Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            Next();
        }

        /// <summary>An Avir of the colony (fearborn - the A'Shaign amulets are for the Avir alone), naked and empty-handed.</summary>
        private static Pawn MakeSmith(Map m, IntVec3 at)
        {
            try
            {
                XenotypeDef avir = DefDatabase<XenotypeDef>.GetNamedSilentFail("Avir");
                PawnKindDef kind = Faction.OfPlayer.def.basicMemberKind ?? PawnKindDefOf.Colonist;
                Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, Faction.OfPlayer, forceGenerateNewPawn: true, forcedXenotype: avir));
                if (!ArtifactFocus.HasFearborn(p))
                {
                    GeneDef fear = DefDatabase<GeneDef>.GetNamedSilentFail("Fearborn");
                    if (fear != null) p.genes?.AddGene(fear, false);
                }
                p.apparel?.DestroyAll();
                p.equipment?.DestroyAllEquipment();
                p.inventory?.DestroyAll();
                p.Name = new NameTriple("Test", "Artificer", "Artificer");
                GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(at, m, 3), m);
                foreach (Hediff h in p.health.hediffSet.hediffs) smithHediffs.Add(h.loadID);
                if (p.abilities != null) foreach (Ability a in p.abilities.abilities) smithAbilities.Add(a.def);
                if (!ArtifactFocus.HasFearborn(p)) Log.Warning("[Avir artifacts test] the test artificer is not fearborn");
                return p;
            }
            catch (Exception e) { Log.Error("[Avir artifacts test] could not make the test artificer: " + e); return null; }
        }

        /// <summary>The garment for the stones: one that takes an artifact and he can wear, with the least armour (so the
        /// blows show the stone, not the cloth).</summary>
        private static ThingDef PickGarment(Pawn p)
        {
            return DefDatabase<ThingDef>.AllDefsListForReading
                .Where(d => d.IsApparel && d.HasComp(typeof(CompArtifactSocket)) && !d.HasComp(typeof(CompAvirAmulet)) && ApparelUtility.HasPartsToWear(p, d))
                .Where(d => { try { var ap = (Apparel)ThingMaker.MakeThing(d, d.MadeFromStuff ? GenStuff.DefaultStuffFor(d) : null); bool ok = ap.PawnCanWear(p); ap.Destroy(); return ok; } catch { return false; } })
                .OrderBy(d => { try { return d.GetStatValueAbstract(StatDefOf.ArmorRating_Sharp, d.MadeFromStuff ? GenStuff.DefaultStuffFor(d) : null); } catch { return 9f; } })
                .FirstOrDefault();
        }

        private static ThingDef PickWeapon() =>
            DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.IsMeleeWeapon && d.HasComp(typeof(CompArtifactSocket)) && ArtifactCarrierUtility.IsSocketableWeapon(d))
                .OrderBy(d => d.techLevel).FirstOrDefault();

        // ---------------------------------------------------------------- one test

        private static void Next()
        {
            index++;
            if (index >= tests.Count) { Finish(); return; }
            Test t = tests[index];
            place = places[index % places.Count];
            try
            {
                Scene();
                t.first = t.setup();
            }
            catch (Exception e) { t.result = "THREW in setup: " + e.GetType().Name + ": " + e.Message; }
            until = Find.TickManager.TicksGame + t.wait;
            Write("running");
        }

        public static void Tick()
        {
            if (!running || map == null) return;
            if (smith != null && !smith.Dead)
            {
                if (smith.needs?.food != null) smith.needs.food.CurLevelPercentage = 1f;
                if (smith.needs?.rest != null) smith.needs.rest.CurLevelPercentage = 1f;
            }
            if (Find.TickManager.TicksGame < until) return;
            Test t = tests[index];
            if (t.result == null)
            {
                try { string r = t.read(); t.result = (t.first.NullOrEmpty() ? "" : t.first + "; ") + (r ?? ""); }
                catch (Exception e) { t.result = (t.first ?? "") + " THREW when read: " + e.GetType().Name + ": " + e.Message; }
            }
            Clean();
            Next();
        }

        /// <summary>The scene: a downed foe four steps off, the artificer at the place, drafted (he stands still).</summary>
        private static void Scene()
        {
            Kill(foe);
            Faction enemy = Find.FactionManager.RandomEnemyFaction(false, false, true, TechLevel.Industrial) ?? Find.FactionManager.RandomEnemyFaction();
            foe = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, enemy, forceGenerateNewPawn: true));
            foe.equipment?.DestroyAllEquipment();
            foe.Name = new NameTriple("Test", "Foe", "Foe");
            GenSpawn.Spawn(foe, CellFinder.RandomClosewalkCellNear(place + new IntVec3(4, 0, 0), map, 1), map);
            foe.health.AddHediff(HediffDefOf.Anesthetic).Severity = 1f;
            Restore();
            smith.Position = CellFinder.RandomClosewalkCellNear(place, map, 1);
            smith.Notify_Teleported();
            smith.jobs?.StopAll();
            if (smith.drafter != null) smith.drafter.Drafted = true;
            pawnsBefore.Clear();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned) pawnsBefore.Add(p.thingIDNumber);
            thingsBefore.Clear();
            foreach (Thing x in GenRadial.RadialDistinctThingsAround(place, map, Sweep, true)) thingsBefore.Add(x.thingIDNumber);
            conditionsBefore.Clear();
            conditionsBefore.AddRange(map.gameConditionManager.ActiveConditions);
            current = null;
            building = null;
        }

        // ---------------------------------------------------------------- setups

        private static string WearAmulet(ArtifactMetalDef n, ArtifactMetalDef c, AmuletSubclassDef sub)
        {
            Thing t = ThingMaker.MakeThing(AvirAmuletDefOf.Avir_TraditionalAmulet);
            CompAvirAmulet a = t.TryGetComp<CompAvirAmulet>();
            if (a == null) return "FAIL: the amulet has no amulet comp";
            a.caste = null; a.subclass = null;
            ArtifactMetalChoice.SetAmuletMetals(a, n, c);
            ArtifactMetalChoice.SetAmuletQuality(a, QualityCategory.Excellent);
            string block = AvirAmuletCraft.CoreBlockReason(n, c);
            string label = t.LabelCap;
            return (block != null ? "FAIL core blocked: " + block + "; " : "") + "made: " + label + Wear((Apparel)t);
        }

        private static string WearNamed(string necklace, string core)
        {
            ArtifactMetalDef n = DefDatabase<ArtifactMetalDef>.GetNamedSilentFail(necklace), c = DefDatabase<ArtifactMetalDef>.GetNamedSilentFail(core);
            if (n == null || c == null) return "FAIL: no metal " + (n == null ? necklace : core);
            Apparel t = AvirFactionGear.MakeAmulet(n, new List<ArtifactMetalDef> { c }, null, QualityCategory.Excellent);
            if (t == null) return "FAIL: MakeAmulet gave nothing";
            CompAvirAmulet a = t.TryGetComp<CompAvirAmulet>();
            return "made: " + t.LabelCap + ", path " + (a?.subclass?.defName ?? "none") + ", multiclass " + (a?.IsMulticlass ?? false) + Wear(t);
        }

        private static string Wear(Apparel ap)
        {
            if (!ap.PawnCanWear(smith)) { ap.Destroy(); return "; FAIL: cannot be worn by an Avir"; }
            smith.apparel.Wear(ap, false, true);
            Refresh();
            return smith.apparel.WornApparel.Contains(ap) ? "; worn OK" : "; FAIL: not worn";
        }

        private static string ReadAmuletWorn()
        {
            CompAvirAmulet a = AmuletDevelopment.WornBy(smith);
            if (a == null) return "FAIL: not known as his amulet (AmuletDevelopment.WornBy)";
            return "his amulet OK, works for him " + AmuletDevelopment.WorksFor(a, smith) + ", points " + AmuletDevelopment.PointsAvailable(a)
                   + NewAbilities() + NewHediffs();
        }

        private static string WearArtifact(ArtifactMetalDef rim, ArtifactMetalDef heart)
        {
            ArtifactState st = ArtifactMetalChoice.NewArtifact(heart, rim, QualityCategory.Excellent);
            Thing item = CompArtifactHost.MakeItem(st);
            string label = item.LabelCap, inspect = item.GetInspectString();
            item.Destroy();
            string r = "item: " + label + (inspect.NullOrEmpty() ? "" : " (inspect OK)");
            if (garmentDef == null) return r + "; NOT CHECKED: no garment takes an artifact";
            return r + Inlay(garmentDef, st, true);
        }

        private static string ReadArtifactWorn()
        {
            if (current == null) return "";
            bool worn = ArtifactWearCache.Worn(smith).Any(s => s.inlaid == current);
            float cap = ArtifactCharge.Capacity(current, smith);
            return "in his worn artifacts " + (worn ? "OK" : "FAIL") + ", capacity " + cap.ToString("0") + (cap > 0f ? "" : " FAIL") + ", charge " + current.charge.ToString("P0");
        }

        /// <summary>The carrier worn empty first (stats, blows taken and dealt measured), then the stone set into it.</summary>
        private static string Inlay(ThingDef carrier, ArtifactState st, bool apparel)
        {
            Thing t = ThingMaker.MakeThing(carrier, carrier.MadeFromStuff ? GenStuff.DefaultStuffFor(carrier) : null);
            if (apparel) smith.apparel.Wear((Apparel)t, false, true);
            else { smith.equipment.DestroyAllEquipment(); smith.equipment.AddEquipment((ThingWithComps)t); }
            Refresh();
            Measure(out takenBefore, out dealtBefore);
            statsBefore = Stats();
            smithBefore = State(smith);
            foeBefore = State(foe);
            CompArtifactSocket s = t.TryGetComp<CompArtifactSocket>();
            if (s == null) return "; FAIL: " + carrier.defName + " has no socket";
            s.inlaid = st;
            current = st;
            Refresh();
            return "; set into " + carrier.defName;
        }

        private static string SetArm(ArtifactArmDef arm)
        {
            if (arm == null) return "NOT CHECKED: no such arm";
            ArtifactMetalDef heart = Heart(arm.requiresPsychicHeart);
            ArtifactState st = ArtifactMetalChoice.NewArtifact(heart, RimFor(heart), QualityCategory.Excellent);
            for (int guard = 0; guard < 2000 && st.PointsAvailable < 400; guard++) st.xpEarned += 5000f;
            int opened = 0;
            for (int guard = 0; guard < 50 && st.TryOpenNext(arm); guard++) opened++;
            string why = st.CannotOpenReason(arm);
            bool apparel = arm.carrier == ArtifactCarrier.Apparel;
            ThingDef carrier = apparel ? garmentDef : weaponDef;
            if (carrier == null) return "NOT CHECKED: no " + (apparel ? "garment" : "melee weapon") + " takes an artifact";
            return "heart " + heart?.defName + ", cells opened " + opened + " (then: " + why + ")" + Inlay(carrier, st, apparel);
        }

        private static string SetTelekinesis()
        {
            ArtifactMetalDef heart = Heart(true);
            ArtifactState st = ArtifactMetalChoice.NewArtifact(heart, RimFor(heart), QualityCategory.Excellent);
            for (int guard = 0; guard < 2000 && st.PointsAvailable < 400; guard++) st.xpEarned += 5000f;
            int n = 0;
            for (int guard = 0; guard < 20 && st.TryOpenTelekinesis(); guard++) n++;
            if (garmentDef == null) return "NOT CHECKED: no garment";
            return "sockets opened " + n + " (then: " + st.CannotOpenTelekinesisReason() + ")" + Inlay(garmentDef, st, true);
        }

        private static string SetStone(ArtifactAbilityDef d)
        {
            ArtifactMetalDef heart = Heart(false);
            ArtifactState st = ArtifactMetalChoice.NewArtifact(heart, RimFor(heart), QualityCategory.Excellent);
            ArtifactMetalDef metal = Metals.FirstOrDefault(m => m.allowedAsStone && !m.IsPsychic) ?? Metals.First();
            st.stone = new AbilityStoneState { ability = d, metal = metal, quality = QualityCategory.Excellent };
            if (d.usesEnergy) st.stone.energy = DefDatabase<SpearEnergyDef>.AllDefsListForReading.FirstOrDefault();
            bool weapon = d.weaponOnly;
            ThingDef carrier = weapon ? (d.onlyWeapons.NullOrEmpty() ? weaponDef : d.onlyWeapons[0]) : garmentDef;
            if (carrier == null) return "NOT CHECKED: no carrier for it";
            string r = "stone " + metal.defName + " in " + carrier.defName + Inlay(carrier, st, !weapon);
            ArtifactWearCache.Invalidate(smith);   // the weapon just put in hand: the cache of worn artifacts must see it
            ArtifactAbilities.Sync(smith);
            if (d.ability == null) return r + "; passive stone (no ability)";
            Ability ab = smith.abilities?.GetAbility(d.ability);
            if (ab == null) return r + "; FAIL: ability " + d.ability.defName + " not given";
            return r + "; ability given OK; " + Cast(ab);
        }

        private static string SetPath(AmuletSubclassDef sub)
        {
            var combos = ArtifactMetalChoice.Necklaces.SelectMany(n => ArtifactMetalChoice.CoresFor(n).Select(c => (n, c))).ToList();
            foreach (bool multi in new[] { false, true })
                foreach (var (n, c) in combos.Where(x => x.n.MulticlassWith(x.c) == multi))
                {
                    Thing t = ThingMaker.MakeThing(AvirAmuletDefOf.Avir_TraditionalAmulet);
                    CompAvirAmulet a = t.TryGetComp<CompAvirAmulet>();
                    if (a == null) return "FAIL: no amulet comp";
                    a.necklaceMetal = n; a.coreMetal = c;
                    a.caste = multi ? null : sub.caste;
                    a.subclass = sub;
                    ArtifactMetalChoice.SetAmuletQuality(a, QualityCategory.Excellent);
                    if (!AmuletDevelopment.HasBranch(a, sub)) { t.Destroy(); continue; }
                    for (int guard = 0; guard < 2000 && AmuletDevelopment.PointsAvailable(a) < 400; guard++) a.xpEarned += 5000f;
                    int opened = 0;
                    for (int guard = 0; guard < 60 && AmuletDevelopment.TryOpenNext(a, sub); guard++) opened++;
                    bool slot = AmuletDevelopment.TryOpenSlot(a);
                    statsBefore = Stats();
                    smithBefore = State(smith);
                    foeBefore = State(foe);
                    string w = Wear((Apparel)t);
                    return n.defName + " + " + c.defName + ", stones opened " + opened + ", slot " + (slot ? "awake" : "not (" + AmuletDevelopment.SlotBlockReason(a) + ")") + w;
                }
            return "NOT CHECKED: no necklace and core give this path";
        }

        private static string SetCharge()
        {
            ArtifactMetalDef heart = Heart(false);
            ArtifactState st = ArtifactMetalChoice.NewArtifact(heart, RimFor(heart), QualityCategory.Excellent);
            if (garmentDef == null) return "NOT CHECKED: no garment";
            string r = Inlay(garmentDef, st, true);
            st.charge = 0.1f;
            Thing b = ThingMaker.MakeThing(ArtifactBatteryDefOf.Avir_CrystalBattery);
            b.stackCount = 5;
            b.TryGetComp<CompCrystalBattery>().stored = CompCrystalBattery.Capacity;
            smith.inventory.innerContainer.TryAdd(b);
            bool used = ArtifactBattery.Use(smith, true);
            return "charge 10% -> " + st.charge.ToString("P0") + (st.charge > 0.1f ? " OK" : " FAIL") + ", battery used " + used + r;
        }

        private static string ReadCharge()
        {
            int full = smith.inventory.innerContainer.Where(x => x.def == ArtifactBatteryDefOf.Avir_CrystalBattery).Sum(x => x.stackCount);
            int empty = smith.inventory.innerContainer.Where(x => x.def == ArtifactBatteryDefOf.Avir_CrystalBatteryEmpty).Sum(x => x.stackCount)
                        + GenRadial.RadialDistinctThingsAround(smith.Position, map, 3f, true).Where(x => x.def == ArtifactBatteryDefOf.Avir_CrystalBatteryEmpty).Sum(x => x.stackCount);
            return "charged batteries left " + full + " of 5, empty ones " + empty + ", charge now " + (current?.charge.ToString("P0") ?? "?");
        }

        private static string SetBuilding(ThingDef d)
        {
            CompProperties_ArtifactHost props = d.GetCompProperties<CompProperties_ArtifactHost>();
            Thing b = ThingMaker.MakeThing(d, d.MadeFromStuff ? GenStuff.DefaultStuffFor(d) : null);
            b.SetFaction(Faction.OfPlayer);
            IntVec3 at = place + new IntVec3(0, 0, 3);
            GenSpawn.Spawn(b, at, map, Rot4.North, WipeMode.Vanish);
            building = b;
            CompArtifactHost host = b.TryGetComp<CompArtifactHost>();
            if (host == null) return "FAIL: no host comp";
            host.EnsureSize();
            var rules = (b as ThingWithComps)?.AllComps.OfType<IArtifactSocketRule>().ToList() ?? new List<IArtifactSocketRule>();
            if (b is IArtifactSocketRule own) rules.Add(own);
            int filled = 0;
            for (int i = 0; i < props.sockets; i++)
            {
                (ArtifactMetalDef rim, ArtifactMetalDef heart) pick = (null, null);
                foreach (ArtifactMetalDef heart in Metals.Where(m => m.allowedAsHeart).OrderByDescending(m => m.IsPsychic))
                {
                    if (props.allowedHearts.Count > 0 && !props.allowedHearts.Contains(heart)) continue;
                    ArtifactMetalDef rim = ArtifactMetalChoice.Rims.FirstOrDefault(r => r != heart && (props.allowedRims.Count == 0 || props.allowedRims.Contains(r)) && rules.All(x => x.SocketAccepts(i, r, heart)));
                    if (rim != null) { pick = (rim, heart); break; }
                }
                if (pick.heart == null) continue;
                host.slots[i] = ArtifactMetalChoice.NewArtifact(pick.heart, pick.rim, QualityCategory.Masterwork);
                filled++;
            }
            chargeBefore.Clear();
            foreach (ArtifactState s in host.slots) chargeBefore.Add(s?.charge ?? -1f);
            // a foe to work on: awake, standing near the building (the scarer, the totems)
            Hediff sleep = foe.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Anesthetic);
            if (sleep != null) foe.health.RemoveHediff(sleep);
            foe.Position = CellFinder.RandomClosewalkCellNear(at + new IntVec3(3, 0, 0), map, 1); foe.Notify_Teleported();
            smithBefore = State(smith);
            foeBefore = State(foe);
            bool power = b.TryGetComp<CompPowerTrader>() != null;
            return "sockets " + props.sockets + ", filled " + filled + (filled < props.sockets ? " (no stone fits the rest)" : "") + ", power " + host.Power.ToString("0.00") + (power ? ", NEEDS POWER (none given)" : "");
        }

        private static string ReadBuilding()
        {
            if (building == null || building.Destroyed) return "BUILDING GONE";
            CompArtifactHost host = building.TryGetComp<CompArtifactHost>();
            var bits = new List<string>();
            var spent = new List<string>();
            for (int i = 0; i < host.slots.Count; i++)
                if (host.slots[i] != null && i < chargeBefore.Count) spent.Add(chargeBefore[i].ToString("P1") + "->" + host.slots[i].charge.ToString("P1"));
            bits.Add("charge " + (spent.Count > 0 ? string.Join(" ", spent) : "-"));
            bits.Add("working " + host.Working);
            string f = foe == null || foe.Destroyed ? "gone" : State(foe);
            if (f != foeBefore) bits.Add("foe: " + Diff(foeBefore, f));
            string s = State(smith);
            if (s != smithBefore) bits.Add("artificer: " + Diff(smithBefore, s));
            string things = NewThings();
            if (things != null) bits.Add(things);
            if (spent.All(x => x.Split('>')[0].TrimEnd('-') == x.Split('>')[1]) && f == foeBefore && s == smithBefore && things == null) bits.Add("NOTHING SEEN");
            return string.Join("; ", bits);
        }

        // ---------------------------------------------------------------- reading

        /// <summary>What the stone did: stats, hediffs, abilities, charge, the blows taken and dealt (the same blows as with
        /// the empty carrier).</summary>
        private static string ReadEffect()
        {
            var bits = new List<string>();
            string stats = StatDiff();
            if (stats != null) bits.Add("stats: " + stats);
            string ab = NewAbilities(), hd = NewHediffs();
            if (ab != "") bits.Add(ab.TrimStart(';', ' '));
            if (hd != "") bits.Add(hd.TrimStart(';', ' '));
            if (current != null) bits.Add("charge " + current.charge.ToString("P1") + ", milestone level " + (ArtifactMilestones.For(smith).Count));
            Measure(out float taken, out float dealt);
            bits.Add("taken " + takenBefore.ToString("0.0") + " -> " + taken.ToString("0.0") + (taken < takenBefore - 0.5f ? " (LESS)" : ""));
            if (smith.equipment?.Primary != null) bits.Add("dealt " + dealtBefore.ToString("0.0") + " -> " + dealt.ToString("0.0") + (dealt > dealtBefore + 0.5f ? " (MORE)" : ""));
            if (stats == null && ab == "" && hd == "" && Math.Abs(taken - takenBefore) < 0.5f && Math.Abs(dealt - dealtBefore) < 0.5f) bits.Add("NOTHING SEEN");
            return string.Join("; ", bits);
        }

        /// <summary>After a cast: the foe, the artificer, the charge.</summary>
        private static string ReadCast(AbilityDef def)
        {
            var bits = new List<string>();
            string stats = StatDiff();
            if (stats != null) bits.Add("stats: " + stats);
            string ab = NewAbilities(), hd = NewHediffs();
            if (ab != "") bits.Add(ab.TrimStart(';', ' '));
            if (hd != "") bits.Add(hd.TrimStart(';', ' '));
            if (def != null && smith.abilities?.GetAbility(def) != null && (tests[index].first == null || !tests[index].first.Contains("cast")))
                bits.Add("cast now: " + Cast(smith.abilities.GetAbility(def)));
            string f = foe == null || foe.Destroyed ? "gone" : State(foe);
            if (foeBefore != null && f != foeBefore) bits.Add("foe: " + Diff(foeBefore, f));
            string s = State(smith);
            if (smithBefore != null && s != smithBefore) bits.Add("artificer: " + Diff(smithBefore, s));
            if (current != null) bits.Add("charge " + current.charge.ToString("P1"));
            string things = NewThings();
            if (things != null) bits.Add(things);
            if (def != null && smith.abilities?.GetAbility(def) == null) bits.Add("ability " + def.defName + " NOT GIVEN");
            return string.Join("; ", bits);
        }

        private static string Cast(Ability ab)
        {
            try
            {
                var tp = ab.verb?.verbProps?.targetParams;
                LocalTargetInfo target = tp == null || (!tp.canTargetPawns && !tp.canTargetLocations) ? new LocalTargetInfo(smith)
                    : tp.canTargetPawns ? new LocalTargetInfo(foe) : new LocalTargetInfo(foe.Position);
                ab.ResetCooldown();
                bool done = ab.Activate(target, target);
                return "cast at " + (target.Pawn == smith ? "himself" : target.HasThing ? "the foe" : "the foe's cell") + (done ? " OK" : " - REFUSED");
            }
            catch (Exception e) { return "cast THREW: " + e.GetType().Name + ": " + e.Message; }
        }

        /// <summary>Three shots and three cuts at him (from the foe), three cuts of his weapon at a fresh foe; the wounds
        /// summed, then healed.</summary>
        private static void Measure(out float taken, out float dealt)
        {
            taken = dealt = 0f;
            measuring = true;
            try
            {
                ThingDef gun = DefDatabase<ThingDef>.GetNamedSilentFail("Gun_Revolver");
                float a = Wounds(smith);
                for (int i = 0; i < 3; i++) smith.TakeDamage(new DamageInfo(DamageDefOf.Bullet, 6f, 0f, -1f, foe, null, gun));
                for (int i = 0; i < 3; i++) smith.TakeDamage(new DamageInfo(DamageDefOf.Cut, 6f, 0f, -1f, foe));
                taken = Wounds(smith) - a;
                Heal(smith);
                if (smith.equipment?.Primary != null && foe != null && !foe.Dead)
                {
                    float b = Wounds(foe);
                    for (int i = 0; i < 3; i++) foe.TakeDamage(new DamageInfo(DamageDefOf.Cut, 6f, 0f, -1f, smith, null, smith.equipment.Primary.def));
                    dealt = foe.Dead ? 99f : Wounds(foe) - b;
                    if (!foe.Dead) Heal(foe);
                }
            }
            finally { measuring = false; }
        }

        private static float Wounds(Pawn p) => p.Dead ? 99f : p.health.hediffSet.hediffs.OfType<Hediff_Injury>().Sum(h => h.Severity);

        private static void Heal(Pawn p)
        {
            foreach (Hediff h in p.health.hediffSet.hediffs.ToList())
                if (h is Hediff_Injury || h is Hediff_MissingPart || h.def == HediffDefOf.BloodLoss) p.health.RemoveHediff(h);
        }

        private static readonly StatDef[] Always = { StatDefOf.MoveSpeed, StatDefOf.PsychicSensitivity, StatDefOf.MeleeDodgeChance, StatDefOf.ShootingAccuracyPawn,
            StatDefOf.MeleeHitChance, StatDefOf.WorkSpeedGlobal, StatDefOf.ArmorRating_Sharp, StatDefOf.ArmorRating_Blunt, StatDefOf.ArmorRating_Heat, StatDefOf.GlobalLearningFactor };

        private static Dictionary<StatDef, float> Stats()
        {
            var d = new Dictionary<StatDef, float>();
            foreach (StatDef s in Always.Concat(ArtifactBonusCache.AffectedStats).Concat(AmuletBonusCache.AffectedStats).Where(x => x != null).Distinct())
                try { d[s] = smith.GetStatValue(s); } catch { }
            return d;
        }

        private static string StatDiff()
        {
            Refresh();
            var now = Stats();
            var bits = new List<string>();
            foreach (var kv in now)
                if (statsBefore.TryGetValue(kv.Key, out float b) && Mathf.Abs(kv.Value - b) > 0.0005f + Mathf.Abs(b) * 0.001f)
                    bits.Add(kv.Key.defName + " " + b.ToString("0.###") + "->" + kv.Value.ToString("0.###"));
            return bits.Count == 0 ? null : string.Join(", ", bits.Take(14)) + (bits.Count > 14 ? " (+" + (bits.Count - 14) + " more)" : "");
        }

        private static string NewAbilities()
        {
            var a = smith.abilities?.abilities.Where(x => !smithAbilities.Contains(x.def)).Select(x => x.def.defName).ToList() ?? new List<string>();
            return a.Count == 0 ? "" : "; abilities +" + string.Join(" +", a);
        }

        private static string NewHediffs()
        {
            var h = smith.health.hediffSet.hediffs.Where(x => !smithHediffs.Contains(x.loadID) && !(x is Hediff_Injury)).Select(x => x.def.defName).Distinct().ToList();
            return h.Count == 0 ? "" : "; hediffs +" + string.Join(" +", h);
        }

        private static string NewThings()
        {
            var t = GenRadial.RadialDistinctThingsAround(place, map, Sweep, true)
                .Where(x => !thingsBefore.Contains(x.thingIDNumber) && x != building && !(x is Pawn) && x.def.category != ThingCategory.Mote && x.def.category != ThingCategory.Ethereal && x.def.category != ThingCategory.Filth)
                .Select(x => x.def.defName).Distinct().ToList();
            var p = map.mapPawns.AllPawnsSpawned.Where(x => !pawnsBefore.Contains(x.thingIDNumber)).Select(x => x.kindDef.defName).Distinct().ToList();
            var c = map.gameConditionManager.ActiveConditions.Where(x => !conditionsBefore.Contains(x)).Select(x => x.def.defName).ToList();
            var bits = new List<string>();
            if (t.Count > 0) bits.Add("new things: " + string.Join(", ", t));
            if (p.Count > 0) bits.Add("new pawns: " + string.Join(", ", p));
            if (c.Count > 0) bits.Add("conditions +" + string.Join(" +", c));
            return bits.Count == 0 ? null : string.Join("; ", bits);
        }

        private static void Refresh()
        {
            ArtifactWearCache.Invalidate(smith);
            ArtifactMilestones.Invalidate(smith);
            ArtifactBonusCache.ClearAll();
            AmuletBonusCache.Invalidate(smith);
        }

        private static string State(Pawn p)
        {
            if (p == null) return "none";
            if (p.Dead) return "dead";
            var hs = p.health.hediffSet.hediffs.Where(h => h.def != HediffDefOf.Anesthetic).Select(h => h.def.defName).OrderBy(x => x);
            return string.Join(",", hs) + " | mind " + (p.MentalStateDef?.defName ?? "-") + " | " + (p.Downed ? "downed" : "up") + " | at " + p.Position.x + "," + p.Position.z;
        }

        private static string Diff(string a, string b)
        {
            if (a == null) return b;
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
            if (pa[pa.Length - 1] != pb[pb.Length - 1]) bits.Add("moved");
            return bits.Count > 0 ? string.Join(", ", bits) : "changed";
        }

        // ---------------------------------------------------------------- cleaning

        private static void Clean()
        {
            try
            {
                Kill(foe); foe = null;
                if (building != null && !building.Destroyed) building.Destroy();
                building = null;
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
                    if (p != smith && !pawnsBefore.Contains(p.thingIDNumber) && !p.Destroyed) p.Destroy();
                foreach (Thing x in GenRadial.RadialDistinctThingsAround(place, map, Sweep, true).ToList())
                    if (!thingsBefore.Contains(x.thingIDNumber) && x != smith && !x.Destroyed && !(x is Pawn)) x.Destroy();
                foreach (GameCondition c in map.gameConditionManager.ActiveConditions.ToList())
                    if (!conditionsBefore.Contains(c)) c.End();
            }
            catch (Exception e) { Log.Warning("[Avir artifacts test] cleaning: " + e.GetType().Name + ": " + e.Message); }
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

        /// <summary>The artificer bare and whole again: no garment, no weapon, no batteries, every hediff and ability the
        /// stones gave him gone.</summary>
        private static void Restore()
        {
            if (smith == null) return;
            try
            {
                if (smith.Dead) ResurrectionUtility.TryResurrect(smith);
                smith.apparel?.DestroyAll();
                smith.equipment?.DestroyAllEquipment();
                smith.inventory?.DestroyAll();
                Refresh();
                foreach (Hediff h in smith.health.hediffSet.hediffs.ToList())
                    if (!smithHediffs.Contains(h.loadID) && !(h is Hediff_AddedPart)) smith.health.RemoveHediff(h);
                if (smith.abilities != null)
                    foreach (Ability a in smith.abilities.abilities.ToList()) if (!smithAbilities.Contains(a.def)) smith.abilities.RemoveAbility(a.def);
                smith.MentalState?.RecoverFromState();
                if (!smith.Spawned && !smith.Dead) GenSpawn.Spawn(smith, place, map);
                current = null;
                statsBefore = new Dictionary<StatDef, float>();
                smithBefore = foeBefore = null;
                takenBefore = dealtBefore = 0f;
            }
            catch (Exception e) { Log.Warning("[Avir artifacts test] restoring the artificer: " + e.GetType().Name + ": " + e.Message); }
        }

        // ---------------------------------------------------------------- report

        private static void Finish()
        {
            running = false;
            Clean();
            if (smith?.drafter != null && !smith.Dead) smith.drafter.Drafted = false;
            Write("finished");
            int bad = tests.Count(t => t.result != null && (t.result.Contains("NOTHING SEEN") || t.result.Contains("THREW") || t.result.Contains("FAIL") || t.result.Contains("NOT GIVEN") || t.result.Contains("REFUSED")));
            Log.Warning("[Avir artifacts test] finished: " + tests.Count(t => t.result != null) + " checks, " + bad + " did nothing, failed or threw. Report: " + FilePath);
            Messages.Message("Artifacts test finished. Report: " + FilePath, MessageTypeDefOf.NeutralEvent, false);
        }

        private static void Write(string state)
        {
            try
            {
                var lines = new List<string> { "Artifacts test - " + state + " - build " + Avir.AvirDiag.BuildStamp,
                    "garment for the stones: " + (garmentDef?.defName ?? "NONE") + ", weapon: " + (weaponDef?.defName ?? "NONE"), "" };
                foreach (Test t in tests) lines.Add(t.name + " => " + (t.result ?? "-"));
                lines.Add("");
                lines.Add("NOT CHECKED BY CODE: crafting at the artificer's table (bills, the creation and inlay dialogs, the jobs of inlay and");
                lines.Add("extraction); how stones and amulets look; milestones that need a real fight, a path walked or a kill (blinks on");
                lines.Add("entering a cell, storm of blades, the feast); telekinetic work and hauling; the satchel; the strider bow and spears'");
                lines.Add("own paths; constellations of several buildings; buildings that need power; the attuner topping buildings up.");
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, lines);
                if (state == "finished") Log.Message("[Avir artifacts test]\n" + string.Join("\n", lines));
            }
            catch (Exception ex) { Log.Error("[Avir artifacts test] could not write the report: " + ex); }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Pawn), nameof(Pawn.PreApplyDamage))]
    public static class Patch_ArtifactsTestShield
    {
        public static bool Prefix(Pawn __instance, ref bool __1)
        {
            if (!ArtifactsTest.Shielded(__instance)) return true;
            __1 = true;   // absorbed
            return false;
        }
    }

    public class GameComponent_ArtifactsTest : GameComponent
    {
        private int autoAt = -1;
        public GameComponent_ArtifactsTest(Game game) { }
        public override void StartedNewGame() { try { if (autoAt < 0 && !ArtifactsTest.running && File.Exists(ArtifactsTest.FlagPath)) { File.Delete(ArtifactsTest.FlagPath); autoAt = 600; } } catch { } }
        public override void GameComponentTick()
        {
            if (autoAt > 0 && --autoAt == 0)
            {
                Map m = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
                Pawn first = m?.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                if (m != null) ArtifactsTest.Start(m, first?.Position ?? m.Center);
            }
            if (ArtifactsTest.running) ArtifactsTest.Tick();
        }
    }
}

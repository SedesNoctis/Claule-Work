using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorld;
using Verse;

namespace Avir.Magic
{
    /// <summary>All the autotests one after another in one game (the author, 30 Nov: one load, one unpause, every report):
    /// Config/Avir/autotest-all.flag at a new game - spells, works, flight, Linarians, artifacts; when one is over the next
    /// starts by itself. Each writes its own report as before.</summary>
    public static class TestSuite
    {
        public static string FlagPath => Path.Combine(GenFilePaths.ConfigFolderPath, "Avir", "autotest-all.flag");

        private static readonly List<string> queue = new List<string>();
        private static int waitUntil = -1;
        public static bool Active => queue.Count > 0 || waitUntil >= 0;

        private static bool AnyRunning => SpellsTest.running || WorksTest.running || Avir.FlightTest.running
            || Avir.Linarian.LinarianTest.running || Avir.Artifactorics.ArtifactsTest.running;

        [LudeonTK.DebugAction("Magic", "All autotests in a row (spells, works, flight, Linarians, artifacts)", allowedGameStates = LudeonTK.AllowedGameStates.PlayingOnMap)]
        public static void Begin() => Begin(null);

        /// <summary>Only some, if the flag names them ("linarians,artifacts"); all, if it is empty or says "run".</summary>
        public static void Begin(string only)
        {
            queue.Clear();
            var all = new[] { "spells", "works", "flight", "linarians", "artifacts" };
            var want = (only ?? "").Split(new[] { ',', ' ', (char)10, (char)13 }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().ToLower()).Where(all.Contains).ToList();
            queue.AddRange(want.Count > 0 ? want : all.ToList());
            waitUntil = Find.TickManager.TicksGame + 120;
            Log.Message("[Avir autotests] the row begins: " + string.Join(", ", queue));
        }

        public static void Tick()
        {
            if (!Active || AnyRunning) return;
            int now = Find.TickManager.TicksGame;
            if (waitUntil > now) return;
            if (queue.Count == 0) { waitUntil = -1; Log.Warning("[Avir autotests] the row is over: every report is in Config/Avir."); Messages.Message("All autotests are over. Reports: Config/Avir.", MessageTypeDefOf.PositiveEvent, false); return; }
            string next = queue[0]; queue.RemoveAt(0);
            waitUntil = now + 300;   // a pause between tests, for the last one's traces to settle
            Map m = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
            if (m == null) return;
            IntVec3 at = m.mapPawns.FreeColonistsSpawned.FirstOrDefault()?.Position ?? m.Center;
            Log.Message("[Avir autotests] starting: " + next);
            try
            {
                switch (next)
                {
                    case "spells": SpellsTest.Start(m, at); break;
                    case "works": WorksTest.Start(m, at); break;
                    case "flight": Avir.FlightTest.Start(m); break;
                    case "linarians": Avir.Linarian.LinarianTest.Start(m, at); break;
                    case "artifacts": Avir.Artifactorics.ArtifactsTest.Start(m, at); break;
                }
            }
            catch (Exception e) { Log.Error("[Avir autotests] " + next + " could not start: " + e); }
        }
    }

    public class GameComponent_TestSuite : GameComponent
    {
        private int autoAt = -1;
        private string only;
        public GameComponent_TestSuite(Game game) { }
        public override void StartedNewGame() { try { if (File.Exists(TestSuite.FlagPath)) { only = File.ReadAllText(TestSuite.FlagPath); File.Delete(TestSuite.FlagPath); autoAt = 600; } } catch { } }
        public override void GameComponentTick()
        {
            if (autoAt > 0 && --autoAt == 0) TestSuite.Begin(only);
            TestSuite.Tick();
        }
    }

    /// <summary>The works test's archmages cannot be hurt (the author, 30 Nov: they were burnt by their own charms and steam).</summary>
    [HarmonyLib.HarmonyPatch(typeof(Pawn), nameof(Pawn.PreApplyDamage))]
    public static class Patch_WorksTestShield
    {
        public static bool Prefix(Pawn __instance, ref bool __1)
        {
            if (!WorksTest.running || __instance == null || !WorksTest.Testers.Contains(__instance)) return true;
            __1 = true;
            return false;
        }
    }
}

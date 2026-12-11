using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// (0.25, the audit, batch 6: the game adapter and saves) Date-based weapons follow the campaign's year, the ships'
// stocks moved with them (F31); a grounded ship is never put on top of another (F34); a ship brings her hull and flooding damage into
// a battle, clear of the game's sinking rules, and a damaged runner isn't taken as under attack from the start (F35). (F32, F33 and
// F63 are in the game adapter alone, checked in game.)
internal static class AdapterAuditTests
{
    // --- F31: date-based weapons ----------------------------------------------------------------------------------------------------

    // A Los Angeles' torpedoes: DateBased_HWT=0,usn_mk48|1982,usn_mk48_mod4|1986,usn_mk48_mod4_adcap, in her magazine (22) and her
    // four tubes, renamed alike; her Harpoons, not date-based, as they were.
    private static readonly List<(string, string, int)> LosAngeles1986 = new List<(string, string, int)>
    {
        ("usn_mk48_mod4", "usn_mk48_mod4_adcap", 22), ("usn_mk48_mod4", "usn_mk48_mod4_adcap", 4), ("usn_ugm-84a", "usn_ugm-84a", 4),
    };

    // (The audit's scenario: from 1 January 1986 a Los Angeles fired ADCAPs her stock never knew, and was never charged.) Every round
    // of a weapon renamed in all its slots goes to the new name, those already spent stay spent; the rest stay as they were.
    public static void AShipsStockMovesToTheNewYearsNames()
    {
        var aboard = new Dictionary<string, int> { ["usn_mk48_mod4"] = 17, ["usn_ugm-84a"] = 4 };
        DatedWeapons.Migrate(aboard, LosAngeles1986);
        Assert.True(!aboard.ContainsKey("usn_mk48_mod4") && aboard["usn_mk48_mod4_adcap"] == 17 && aboard["usn_ugm-84a"] == 4,
                    $"17 of 26 torpedoes, now ADCAPs; the Harpoons kept: {string.Join(", ", aboard.Select(e => $"{e.Value} {e.Key}"))}");
        // A weapon held under its own name in another slot too: only the renamed slots' share moves (12 of 20 rounds: 6 of 10).
        aboard = new Dictionary<string, int> { ["mk46"] = 10 };
        DatedWeapons.Migrate(aboard, new[] { ("mk46", "mk46_mod5", 12), ("mk46", "mk46", 8) });
        Assert.True(aboard["mk46_mod5"] == 6 && aboard["mk46"] == 4, $"the renamed slots' share: {string.Join(", ", aboard.Select(e => $"{e.Value} {e.Key}"))}");
        // Two years at once, Mk48 to mod 4 in one slot while mod 4 goes to ADCAP in another: each moves once.
        aboard = new Dictionary<string, int> { ["mk48"] = 4, ["mk48_mod4"] = 6 };
        DatedWeapons.Migrate(aboard, new[] { ("mk48", "mk48_mod4", 4), ("mk48_mod4", "mk48_adcap", 6) });
        Assert.True(aboard["mk48_mod4"] == 4 && aboard["mk48_adcap"] == 6 && !aboard.ContainsKey("mk48"), "a chain moves each weapon once");
        // None aboard: nothing moves.
        aboard = new Dictionary<string, int> { ["spent"] = 0 };
        DatedWeapons.Migrate(aboard, new[] { ("spent", "new", 2) });
        Assert.True(aboard["spent"] == 0 && !aboard.ContainsKey("new"), "none aboard: nothing moves");
        // A slot with no weapon in the new year ("None"): its share taken off, as the game loads none there; a
        // weapon wholly gone, gone.
        aboard = new Dictionary<string, int> { ["old"] = 3, ["mixed"] = 10 };
        DatedWeapons.Migrate(aboard, new[] { ("old", (string)null, 3), ("mixed", "", 4), ("mixed", "mixed", 4) });
        Assert.True(!aboard.ContainsKey("old") && aboard["mixed"] == 5, $"no weapon after: taken off ({string.Join(", ", aboard.Select(e => $"{e.Value} {e.Key}"))})");
    }

    // A catalog naming date-based weapons by year: torpedoes renamed from 1986 (Los Angeles), the year it names them for, and the
    // years it was asked about.
    private sealed class DatedCatalog : IDatedWeapons
    {
        public int WeaponsYear { get; private set; }
        public readonly List<(int From, int To)> Asked = new List<(int, int)>();

        public DatedCatalog(int year) => WeaponsYear = year;

        public void SetWeaponsYear(int year) => WeaponsYear = year;

        public List<(string From, string To, int Count)> Changes(string unitIni, string loadout, int fromYear, int toYear)
        {
            Asked.Add((fromYear, toYear));
            return fromYear < 1986 && toYear >= 1986 ? LosAngeles1986 : LosAngeles1986.Select(s => (s.Item1, s.Item1, s.Item3)).ToList();
        }
    }

    // The campaign's clock turning to 1986: the catalog names the weapons for it and every ship's stock moves with it, once (not
    // again on the next step, nor on a load of the save); an older save (no WeaponsYear) past the new year, from its start year.
    public static void TheWeaponsFollowTheCampaignsYear()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        int start = state.Definition.start.Year;
        Assert.True(start == 1985, $"(the test campaign starts in 1985: {start})");
        Hull boat = state.TaskForces.SelectMany(t => t.Ships).First();
        boat.Ammo.Clear();
        boat.Ammo["usn_mk48_mod4"] = 20;
        var catalog = new DatedCatalog(start);
        DatedWeapons.Follow(state, catalog);
        Assert.True(state.WeaponsYear == start && catalog.WeaponsYear == start && boat.Ammo["usn_mk48_mod4"] == 20 && catalog.Asked.Count == 0,
                    "1985: named for 1985, nothing moved");
        state.Now = new DateTime(1986, 1, 1, 0, 1, 0, DateTimeKind.Utc);
        DatedWeapons.Follow(state, catalog);
        Assert.True(state.WeaponsYear == 1986 && catalog.WeaponsYear == 1986 && boat.Ammo["usn_mk48_mod4_adcap"] == 20 && !boat.Ammo.ContainsKey("usn_mk48_mod4"),
                    $"1 January 1986: ADCAPs aboard ({string.Join(", ", boat.Ammo.Select(e => $"{e.Value} {e.Key}"))})");
        int asked = catalog.Asked.Count;
        DatedWeapons.Follow(state, catalog);
        Assert.True(catalog.Asked.Count == asked && boat.Ammo["usn_mk48_mod4_adcap"] == 20, "the next step: nothing moved again");
        // The save loaded: a new catalog, named for the start year, made to follow the save's year with nothing moved.
        var loaded = new DatedCatalog(start);
        DatedWeapons.Follow(state, loaded);
        Assert.True(loaded.WeaponsYear == 1986 && loaded.Asked.Count == 0 && boat.Ammo["usn_mk48_mod4_adcap"] == 20, "a save of 1986 loaded: nothing moved");
        // An older save (WeaponsYear 0), in 1986 with its stocks named for 1985.
        state.WeaponsYear = 0;
        boat.Ammo.Clear();
        boat.Ammo["usn_mk48_mod4"] = 9;
        DatedWeapons.Follow(state, new DatedCatalog(start));
        Assert.True(state.WeaponsYear == 1986 && boat.Ammo["usn_mk48_mod4_adcap"] == 9, "an older save past the new year: moved from its start year");
        // A catalog that doesn't name weapons by year (the tests' own): nothing done.
        state.WeaponsYear = 0;
        DatedWeapons.Follow(state, sim.Catalog);
        Assert.True(state.WeaponsYear == 0, "no dated catalog: nothing");
    }

    // --- F34: grounded ships kept apart ---------------------------------------------------------------------------------------------

    private static readonly GeoPoint Harbour = new GeoPoint(33.16, 129.72);

    // Places each of `ships` in turn (index = its place in its group) as the battle's afloat check does: clear of the others where they
    // are or were put. Returns where each ended (null: left where placed) and how.
    private static List<(GeoPoint? At, AfloatSpots.Way Way)> Place(List<GeoPoint> ships, Func<GeoPoint, bool> deep)
    {
        var now = new List<GeoPoint>(ships);
        var result = new List<(GeoPoint?, AfloatSpots.Way)>();
        for (int i = 0; i < ships.Count; i++)
        {
            int me = i;
            double Apart(GeoPoint p) => now.Where((_, k) => k != me).Select(o => GeoPoint.DistanceNm(o, p)).DefaultIfEmpty(double.MaxValue).Min();
            var (to, way) = AfloatSpots.Find(ships[i], i, deep, Apart, null);
            if (to is GeoPoint moved)
                now[i] = moved;
            result.Add((to, way));
        }
        return result;
    }

    // (Ships must not spawn on top of each other and collide or capsize.) Three ships of a group aground side by side, the deep water a
    // small pocket 1 nm off (0.25 nm across: no point in it 0.3 nm clear of the others for all three): each goes into it or farther, and
    // never closer than AfloatSpots.TightNm to another (the old last way out put them all on its first deep point).
    public static void GroundedShipsAreNeverPutOnTopOfEachOther()
    {
        GeoPoint pocket = GeoPoint.Offset(Harbour, 90, 1);
        bool Deep(GeoPoint p) => GeoPoint.DistanceNm(p, pocket) <= 0.25;
        var ships = new List<GeoPoint> { Harbour, GeoPoint.Offset(Harbour, 0, 0.05), GeoPoint.Offset(Harbour, 180, 0.05) };
        List<(GeoPoint? At, AfloatSpots.Way Way)> placed = Place(ships, Deep);
        List<GeoPoint> moved = placed.Where(p => p.At != null).Select(p => p.At.Value).ToList();
        Assert.True(moved.All(Deep), "every ship moved is in deep water");
        for (int a = 0; a < moved.Count; a++)
            for (int b = a + 1; b < moved.Count; b++)
                Assert.True(GeoPoint.DistanceNm(moved[a], moved[b]) >= AfloatSpots.TightNm - 1e-6,
                            $"ships {a} and {b} {GeoPoint.DistanceNm(moved[a], moved[b]):0.000} nm apart ({string.Join(", ", placed.Select(p => p.Way))})");
        Assert.True(placed[0].Way == AfloatSpots.Way.Near, $"the first goes into the pocket, clear: {placed[0].Way}");
        Assert.True(placed.Any(p => p.Way == AfloatSpots.Way.Tight || p.Way == AfloatSpots.Way.Left),
                    $"the pocket too small for three, clear: one closer in or left aground ({string.Join(", ", placed.Select(p => p.Way))})");
        // Neighbours scan from bearings of their own.
        Assert.True(AfloatSpots.Bearing(0) != AfloatSpots.Bearing(1) && AfloatSpots.Bearing(0) == AfloatSpots.Bearing(2), "every other ship half a step round");
    }

    // In turn: deep water clear of the others within 3 nm; else astern of its leader (clear by the same test); else farther out, to
    // 6 nm, still 0.3 nm clear; else, a packed harbour, the nearest 0.2 nm clear; with none, left where placed. Deep water everywhere
    // from 1 nm out here; how far the nearest other ship is, given.
    public static void AGroundedShipLooksFartherBeforeCrowdingAnother()
    {
        bool Deep(GeoPoint p) => GeoPoint.DistanceNm(p, Harbour) >= 1 - 1e-6;
        double Nm(GeoPoint p) => GeoPoint.DistanceNm(p, Harbour);
        GeoPoint astern = GeoPoint.Offset(Harbour, 200, 2);
        GeoPoint? Beside(Func<GeoPoint, bool> clear) => clear(astern) ? astern : (GeoPoint?)null;

        var (near, way) = AfloatSpots.Find(Harbour, 0, Deep, _ => 5, Beside);
        Assert.True(way == AfloatSpots.Way.Near && near is GeoPoint n && Math.Abs(Nm(n) - 1) < 0.01, $"clear within 3 nm: the nearest, 1 nm out ({way})");
        // Every point within 3 nm crowded (0.1 nm from another ship), its leader's stern clear: astern of her.
        var (beside, wayBeside) = AfloatSpots.Find(Harbour, 0, Deep, p => p.Equals(astern) || Nm(p) > 3 + 1e-6 ? 5 : 0.1, Beside);
        Assert.True(wayBeside == AfloatSpots.Way.Beside && beside.Equals(astern), $"astern of its leader: {wayBeside}");
        // No leader: farther, past 3 nm, clear.
        var (far, wayFar) = AfloatSpots.Find(Harbour, 0, Deep, p => Nm(p) > 3 + 1e-6 ? 5 : 0.1, Beside);
        Assert.True(wayFar == AfloatSpots.Way.Far && far is GeoPoint f && Nm(f) > AfloatSpots.SearchNm && Nm(f) <= AfloatSpots.WideNm + 1e-6,
                    $"farther, clear: {wayFar}, {(far is GeoPoint at ? Nm(at) : -1):0.0} nm out");
        // Nothing 0.3 nm clear within 6 nm, but 0.25 nm clear from 1 nm: there, never on top of another.
        var (tight, wayTight) = AfloatSpots.Find(Harbour, 0, Deep, _ => 0.25, _ => null);
        Assert.True(wayTight == AfloatSpots.Way.Tight && tight is GeoPoint t && Math.Abs(Nm(t) - 1) < 0.01, $"a packed harbour: {wayTight}");
        // Every deep point 0.1 nm from another ship: left where placed (the old last way out took one).
        var (crowded, wayCrowded) = AfloatSpots.Find(Harbour, 0, Deep, _ => 0.1, _ => null);
        Assert.True(crowded == null && wayCrowded == AfloatSpots.Way.Left, "every deep point on top of another: left where placed");
        var (none, wayNone) = AfloatSpots.Find(Harbour, 0, _ => false, _ => double.MaxValue, null);
        Assert.True(none == null && wayNone == AfloatSpots.Way.Left, "no deep water within 6 nm: left where placed");
    }

    // --- F35: hull and flooding damage carried into a battle -------------------------------------------------------------------------

    // (Hull and flooding damage carried between battles, not reset.) Her hull keeps the share of its integrity her damage
    // leaves (from 5 %), its flooding the water her pumps can't clear at that integrity (the game's floor: (100 - integrity) / 2, a
    // submarine's / 3); whatever her damage, clear of the game's rules that sink or surface a ship at once: under 40 % flooding overall
    // and 33 % in a compartment, integrity above 50 %; a submarine's flooding under 10 %. Her systems as before (75 % at most).
    public static void AShipsHullDamageIsCarriedClearOfTheSinkingRules()
    {
        Assert.True(CarriedDamage.Hull(0.04, submarine: false) == null && CarriedDamage.Hull(0, submarine: true) == null, "under 5 %: her hull whole");
        Assert.True(CarriedDamage.Hull(0.3, submarine: false) is ValueTuple<double, double> spruance
                    && Math.Abs(spruance.Item1 - 0.7) < 1e-9 && Math.Abs(spruance.Item2 - 15) < 1e-9, "30 % damaged: her hull at 70 %, 15 % flooding");
        for (double damage = 0.05; damage <= 1.0001; damage += 0.05)
        {
            var (integrity, flooding) = CarriedDamage.Hull(damage, submarine: false).Value;
            Assert.True(integrity > 0.5 && flooding < 33 && flooding < 40 && integrity >= 1 - damage - 1e-9,
                        $"a ship {damage:P0} damaged: {integrity:P0} integrity, {flooding:0.0} % flooding");
            var (boatIntegrity, boatFlooding) = CarriedDamage.Hull(damage, submarine: true).Value;
            Assert.True(boatIntegrity > 0.5 && boatFlooding < 10, $"a submarine {damage:P0} damaged: {boatIntegrity:P0}, {boatFlooding:0.0} % flooding");
        }
        Assert.True(CarriedDamage.Systems(0.004) == 0 && CarriedDamage.Systems(0.6) == 0.6 && CarriedDamage.Systems(0.95) == CarriedDamage.MaxSystemDamage,
                    "her systems: from 0.5 %, three quarters at most");
    }

    // An enemy group leaving the battle with a damaged ship: that ship is "under attack" below 95 % of what she comes in with (her own
    // condition, or'd with the whole ships' at 95 %), not from the start, as one condition at 95 % had it.
    public static void ADamagedRunnerIsNotUnderAttackFromTheStart()
    {
        Assert.True(BattleOrders.UnderAttackAt(new BattleUnit { Kind = BattleUnitKind.Ship }) == 95, "a whole ship: 95 %");
        Assert.True(BattleOrders.UnderAttackAt(new BattleUnit { Kind = BattleUnitKind.Ship, Hull = new Hull { Damage = 0.3 } }) == 66, "30 % damaged: below 66 %");
        Assert.True(BattleOrders.UnderAttackAt(new BattleUnit { Kind = BattleUnitKind.Ship, Hull = new Hull { Damage = 0.9 } }) == 52, "90 %: her hull at 55 %, below 52 %");
        Assert.True(BattleOrders.UnderAttackAt(new BattleUnit { Kind = BattleUnitKind.Submarine, Hull = new Hull { Damage = 0.9 } }) == 69, "a submarine: at 73 %, below 69 %");

        CampaignSim sim = AiInBattleTests.Calm(fog: false);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", AiInBattleTests.FarOut);
        frunze.Route.Add(new RoutePoint { Point = GeoPoint.Offset(frunze.Position, 90, 300), IsWaypoint = true });
        frunze.SpeedKnots = 15;
        AiInBattleTests.Tasked(sim, frunze, new DynamicCampaignMod.Core.AI.ReturnTask());
        Assert.True(frunze.Ships.Count >= 2, $"(the Frunze Group has {frunze.Ships.Count} ships)");
        Hull damaged = frunze.Ships[frunze.Ships.Count - 1];
        damaged.Damage = 0.3;
        TaskForce subs = AiInBattleTests.AtSea(sim, "SUBRON 15", GeoPoint.Offset(frunze.Position, 180, 20));
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, subs, frunze), AiInBattleTests.Deploy(subs));
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "f35");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "F35", folder, new MissionWriterTests.Stores()));
            Dictionary<string, string> trigger = ini.Values.First(s => s.TryGetValue("Name", out string n) && n.StartsWith(frunze.Name) && n.Contains(MissionWriter.Withdrawing));
            string sectionOfDamaged = ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && plan.Units.Any(u => u.Tag == t && u.Hull == damaged)).Key;
            var thresholds = Enumerable.Range(1, 10).Where(n => trigger.TryGetValue($"Condition_Condition{n}_Type", out string type) && type == "UnitDamageState")
                .ToDictionary(n => trigger[$"Condition_Condition{n}_DamageThresholdPercent"], n => trigger[$"Condition_Condition{n}_Units"].Split(','));
            Assert.True(thresholds.Count == 2 && thresholds["66"].Length == 1 && thresholds["66"][0].Equals(sectionOfDamaged, StringComparison.OrdinalIgnoreCase)
                        && !thresholds["95"].Contains(sectionOfDamaged, StringComparer.OrdinalIgnoreCase),
                        $"the damaged ship's own condition: {string.Join("; ", thresholds.Select(t => $"{t.Key}: {string.Join(",", t.Value)}"))}");
            Assert.True(trigger["ConditionsCompleted"].Split(new[] { " OR " }, StringSplitOptions.None).Length == trigger.Keys.Count(k => k.EndsWith("_Type")),
                        $"every condition or'd: {trigger["ConditionsCompleted"]}");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // --- F63: a failing map group logged once ---------------------------------------------------------------------------------------

    // (Before, the symbol working cleared the route line's failure too, so a route line failing every frame was logged
    // every frame.) Each part of a group is logged once until that part works again; the other part working changes nothing; a
    // group gone is forgotten, and logged again if it comes back failing.
    public static void AFailingGroupIsLoggedOncePerPart()
    {
        var log = new FailureLog<string>();
        int logged = 0;
        void Frame(bool symbolFails, bool routeFails)
        {
            if (symbolFails) { if (log.Failed("TG 70.1", "symbol")) logged++; }
            else log.Worked("TG 70.1", "symbol");
            if (routeFails) { if (log.Failed("TG 70.1", "route")) logged++; }
            else log.Worked("TG 70.1", "route");
        }
        for (int i = 0; i < 100; i++)
            Frame(symbolFails: false, routeFails: true);
        Assert.True(logged == 1, $"a route line failing 100 frames while its symbol works: logged once ({logged})");
        Frame(false, false);
        Frame(false, true);
        Assert.True(logged == 2, "once it worked, a new failure is logged again");
        for (int i = 0; i < 10; i++)
            Frame(true, true);
        Assert.True(logged == 3 && log.IsFailing("TG 70.1", "route") && log.IsFailing("TG 70.1", "symbol"), $"the symbol failing too: once more ({logged})");
        log.Keep(g => g != "TG 70.1");
        Assert.True(log.Count == 0, "the group gone: forgotten");
        Frame(false, true);
        Assert.True(logged == 4, "back and failing: logged again");
    }

    // --- F33: the autosave before the last battle kept ------------------------------------------------------------------------------

    // (Before, the autosave after each battle pushed the one before it out one autosave sooner.) The newest 3 autosaves
    // kept, the newest one made before a battle too, the last good one never pruned; named saves never.
    public static void TheAutosaveBeforeTheLastBattleIsKept()
    {
        // Newest first: (name, autosave, before a battle).
        var saves = new List<(string Name, bool Auto, bool Battle)>
        {
            ("after battle 2", true, false), ("daily 3", true, false), ("after battle 1", true, false), ("mine", false, false),
            ("before battle 2", true, true), ("daily 2", true, false), ("before battle 1", true, true), ("daily 1", true, false),
        };
        List<string> Pruned(Func<(string Name, bool Auto, bool Battle), bool> keep) =>
            SaveSlots.Pruned(saves, s => s.Auto, s => s.Battle, keep, 3).Select(s => s.Name).ToList();
        List<string> pruned = Pruned(_ => false);
        Assert.True(pruned.SequenceEqual(new[] { "daily 2", "before battle 1", "daily 1" }),
                    $"the 3 newest and the newest before a battle kept: pruned {string.Join(", ", pruned)}");
        pruned = Pruned(s => s.Name == "daily 1");
        Assert.True(!pruned.Contains("daily 1") && pruned.Count == 2, $"the last good one never pruned: {string.Join(", ", pruned)}");
        saves.Insert(0, ("before battle 3", true, true));
        pruned = Pruned(_ => false);
        Assert.True(pruned.Contains("before battle 2") && !pruned.Contains("before battle 3") && !pruned.Contains("mine"),
                    $"the newest before a battle among the 3: no other kept for it ({string.Join(", ", pruned)})");
    }

    // --- Allied battle AI, package 2: the game adapter's rules, pinned on its source -----------------
    // The adapter can't run here (it is compiled against the game). What a regression in it would break silently, a friend of the
    // allied commander's prosecuted, is pinned on the source itself, as the other audits of the adapter are.

    private static string GameSource => Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Game");

    // The code lines of a source file (comment lines left out), with their numbers.
    private static List<(int Number, string Text)> CodeLines(string path) =>
        File.ReadAllLines(path).Select((text, i) => (Number: i + 1, Text: text)).Where(l => !l.Text.TrimStart().StartsWith("//")).ToList();

    // The partials of the battle AI's commander and everything it steers: no side is compared in them but through the helpers.
    private static readonly string[] CommanderPartials =
    {
        "Commander", "AirOps", "Asw", "CapRules", "Convoys", "Decks", "Detach", "Ew", "Helm", "Identify", "Leaders", "Raids", "Salvo", "Sead", "Stations", "Submarines",
        // ((Allied battle AI, package 3) The player's requests to the allies.)
        "Requests",
    };

    // "Friend and foe by campaign side, command by the key": the commander's partials never compare a unit's side themselves. Own
    // units, others and the units the computer steers go through the helpers of BattleSession.Sides (Commands, Foe, AiRun, EnemyUnit,
    // Players), whose rules are these and no others. (Before: `u.SideId == side` found no unit for the allied key, and
    // `u.SideId != side` would have made the player's units the allied commander's contacts.)
    public static void TheCommandersPartialsCompareNoSideThemselves()
    {
        var compares = new System.Text.RegularExpressions.Regex(@"SideId\s*(==|!=)");
        foreach (string partial in CommanderPartials)
        {
            string path = Path.Combine(GameSource, "Battle", $"BattleSession.{partial}.cs");
            List<string> found = CodeLines(path).Where(l => compares.IsMatch(l.Text)).Select(l => $"{partial}:{l.Number}").ToList();
            Assert.True(found.Count == 0, $"a side compared outside the helpers: {string.Join(", ", found)}");
        }
        // (The reversed form (`side == ...SideId`) and every comparison of a TASKFORCE (a game side: `_taskforce ==`,
        // `tables.Contains(x._taskforce)`, IsPlayerObject, IsEnemyObject) in those partials: each one left is listed here with why it
        // is right for the allied key; a new one fails until it is looked at and listed.
        var other = new System.Text.RegularExpressions.Regex(
            @"(==|!=)\s*[A-Za-z_\.\?]*SideId\b|_taskforce\s*(==|!=)|(==|!=)\s*[A-Za-z_\.\?\(\)]*_taskforce\b|(==|!=)\s*Globals\._(player|enemy)Taskforce|tables\.Contains\(|IsPlayerObject|IsEnemyObject");
        (string Partial, string Line, string Why)[] right =
        {
            ("Commander", ": side == Plan.Engagement.PlayerSideId ? new[] { Globals._playerTaskforce } : new[] { Globals._enemyTaskforce }.Where(t => t != null);",
             "TablesOf: a KEY against the player's side id, to pick its table; the allied key is tested first and gets the allied taskforce"),
            ("Commander", "if (ship._taskforce == null || ship._incomingWeapons == null)", "InboundAt: a null test"),
            ("AirOps", "aircraft._spawnTime < double.MaxValue && tables.Contains(aircraft._taskforce))", "its own aircraft shot down: of its own table's taskforce (TablesOf(key))"),
            ("AirOps", "if (aircraft == null || aircraft.IsDestroyed || !tables.Contains(aircraft._taskforce))", "its own aircraft: of its own table's taskforce"),
            ("AirOps", "|| !string.IsNullOrEmpty(unit._campaignTag) || tables.Contains(unit._taskforce)", "an air track: not of its own taskforce; then Foe(side, unit) on the next lines"),
            ("Asw", "if (!tables.Contains(aircraft._taskforce))", "its own ASW aircraft: of its own table's taskforce"),
            ("Ew", "aircraft is Aircraft { _isInFlight: true } && tables.Contains(aircraft._taskforce))", "its own aircraft's strobes: of its own table's taskforce"),
            ("Submarines", "else if (tables.Contains(torpedo._launchPlatform._taskforce))", "a torpedo of its own side's running at an enemy unit (Covered): of its own table's taskforce"),
            ("Stations", "&& !unit.IsAirUnit && !unit.IsPlayerObject", "the north-up stations the mod holds: any unit that is not the player's own (an ally's is not)"),
            ("Stations", "|| unit.IsAirUnit || unit.IsPlayerObject || unit.Formation == null", "the same, at the game's re-task"),
            ("Stations", "if (lead?.UnitObject == null || lead.UnitObject._taskforce != Globals._playerTaskforce)", "report #26's box: the player's own formations alone"),
        };
        var seen = new HashSet<int>();
        var unlisted = new List<string>();
        foreach (string partial in CommanderPartials)
            foreach (var (number, text) in CodeLines(Path.Combine(GameSource, "Battle", $"BattleSession.{partial}.cs")).Where(l => other.IsMatch(l.Text)))
            {
                int at = Array.FindIndex(right, r => r.Partial == partial && text.Contains(r.Line));
                if (at < 0)
                    unlisted.Add($"{partial}:{number}: {text.Trim()}");
                else
                    seen.Add(at);
            }
        Assert.True(unlisted.Count == 0, $"a side or a taskforce compared in the commander's partials and not listed as right: {string.Join(" | ", unlisted)}");
        Assert.True(seen.Count == right.Length, $"(every listed comparison is still there: {string.Join(", ", Enumerable.Range(0, right.Length).Where(i => !seen.Contains(i)).Select(i => right[i].Line))})");
        string sides = File.ReadAllText(Path.Combine(GameSource, "Battle", "BattleSession.Sides.cs"));
        Assert.True(sides.Contains("private static string CommandKey(BattleUnit unit) => unit == null ? null : _alliedWritten ? BattleSides.KeyOf(unit) : unit.SideId;")
                    && sides.Contains("private static bool Commands(string key, BattleUnit unit) => unit != null && CommandKey(unit) == key;"),
                    "own units: by the command key, the allied key only in a mission written with an allied side");
        Assert.True(sides.Contains("private static bool Foe(string key, BattleUnit unit) => unit != null && unit.SideId != BattleSides.CampaignSide(key);"),
                    "others: of another campaign side than the key's");
        Assert.True(sides.Contains("!BattleSides.IsAlliedKey(key) || (object)unit != null && HostileSides(AlliedSide(), unit._taskforce);")
                    && sides.Contains("private static bool ReadHostile(Taskforce a, Taskforce b) => a.RelationshipTo(b) == RelationsState.Hostile;"),
                    "what is no campaign unit: for the allied key by the game's own relation to the allied taskforce, for an enemy's key as before");
        Assert.True(sides.Contains("private static bool AiRun(BattleUnit unit) => unit != null && !Players(unit);")
                    && sides.Contains("private static bool EnemyUnit(BattleUnit unit) => unit != null && Plan != null && unit.SideId != Plan.Engagement.PlayerSideId;"),
                    "the units the computer steers, and the enemy's");
        // The reads that would let a friend into the allied commander's picture: each goes through Foe.
        string Partial(string name) => File.ReadAllText(Path.Combine(GameSource, "Battle", $"BattleSession.{name}.cs"));
        Assert.True(Partial("AirOps").Contains("if (!Foe(side, unit))") && Partial("Asw").Contains("if (!Foe(side, torpedo))"), "its air tracks and torpedo datums");
        Assert.True(Partial("Submarines").Contains("!string.IsNullOrEmpty(t._campaignTag) && Foe(side, t))") && Partial("Submarines").Contains("Foe(side, t._targetObject))")
                    && System.Text.RegularExpressions.Regex.Matches(Partial("Submarines"), @"Plan\.Units\.Where\(u => Foe\(side, u\)").Count == 2,
                    "a boat's own tracks, identified targets, engagements and covered units");
        Assert.True(Partial("Commander").Contains("foreach (BattleUnit ours in Plan.Units.Where(u => Foe(side, u) && (")
                    && Partial("Commander").Contains("Plan.Units.Where(u => !Foe(side, u) && !Commands(side, u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))")
                    && Partial("Commander").Contains("minutes, units, tracks, commanded, sunk, friends);"),
                    "its tracks on the others alone, the player's ships and boats read as its friends");
        Assert.True(Partial("Commander").Contains("if (Allies(ship) && !HostileSides(ship._taskforce, weapon._taskforce))")
                    && Partial("Identify").Contains("if (Allies(aircraft) && !HostileSides(aircraft._taskforce, target._taskforce))")
                    && System.Text.RegularExpressions.Regex.Matches(Partial("Convoys"), @"if \(Allies\(escort\) && !HostileSides\(escort\._taskforce, submarine\._taskforce\)\)").Count == 2,
                    "an allied ship's inbound weapons, an allied aircraft's identification, an allied convoy escort's hunts");
    }

    // The last guard: every order of the adapter's to fire at, or attack, a target OBJECT is given in a method that asked MayEngage
    // first (the target of a side hostile to the shooter's by the game's relation); fire at a datum (no target object) is not. The
    // five places: a salvo's engage task, a SEAD shot, a torpedo shot, the one attack order on an aircraft, an air strike's target.
    public static void EveryEngageOrderGoesThroughTheGuard()
    {
        var method = new System.Text.RegularExpressions.Regex(@"^        (private|public|internal) static ");
        var guarded = new List<string>();
        var bare = new List<string>();
        var sent = new List<string>();
        foreach (string path in Directory.GetFiles(Path.Combine(GameSource, "Battle"), "*.cs").Concat(Directory.GetFiles(Path.Combine(GameSource, "Patches"), "*.cs")))
        {
            string file = Path.GetFileNameWithoutExtension(path);
            string[] all = File.ReadAllLines(path);
            bool Code(int i) => !all[i].TrimStart().StartsWith("//");
            for (int i = 0; i < all.Length; i++)
            {
                if (!Code(i) || method.IsMatch(all[i]))
                    continue;
                string line = all[i];
                bool engages = false;
                int at = line.IndexOf("InsertEngageTask(", StringComparison.Ordinal);
                if (at >= 0)
                {
                    // (Its second argument: the target object; null: a datum.)
                    string[] arguments = line.Substring(at + "InsertEngageTask(".Length).Split(',');
                    engages = arguments.Length < 2 || arguments[1].Trim() != "null";
                }
                at = line.IndexOf("SetAttackAtWaypointTask(", StringComparison.Ordinal);
                if (at >= 0)
                {
                    string[] arguments = line.Substring(at + "SetAttackAtWaypointTask(".Length).Split(',');
                    engages |= arguments.Length < 2 || arguments[1].Trim() != "null";
                }
                engages |= line.Contains("setOrder(Order.Type.Attack") || line.Contains("_initialTargets.Add(") || line.Contains("AddEngageTask(")
                           || line.Contains("_objectsToDestroyList.Add(") || line.Contains("_objectToDestroy = ") && !line.Contains("_objectToDestroy = null");
                int start = i;
                while (start > 0 && !method.IsMatch(all[start]))
                    start--;
                // (What sends a unit at a contact without firing: an identification, an investigation. Each in a
                // method that, before it, leaves out what is not of a side hostile to an allied unit (`!HostileSides(`).
                if (line.Contains("_objectToIdentify = ") && !line.Contains("_objectToIdentify = null") || line.Contains("_contactsToInvestigate.Add(")
                    || line.Contains("_enemiesInvestigatingThisUnit.Add("))
                {
                    bool left = Enumerable.Range(start, i - start).Any(k => Code(k) && all[k].Contains("!HostileSides("));
                    (left ? sent : bare).Add($"{file}:{i + 1}");
                }
                if (!engages)
                    continue;
                // (Not any MayEngage earlier in the method: one that asks of THIS order's target (the engage call's
                // target argument), as `if (!MayEngage(shooter, <target>, ...))`, with its way out (a return or a continue) within the
                // next few lines.
                var named = System.Text.RegularExpressions.Regex.Match(line, @"InsertEngageTask\([^,]+,\s*(\w+)|setOrder\(Order\.Type\.Attack,\s*(\w+)|_initialTargets\.Add\((\w+)\)");
                string target = named.Success ? named.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1).First(g => g.Success).Value : null;
                bool asked = target != null && Enumerable.Range(start, i - start).Any(k =>
                    Code(k) && System.Text.RegularExpressions.Regex.IsMatch(all[k], @"if \(!MayEngage\([^,]+,\s*" + System.Text.RegularExpressions.Regex.Escape(target) + @",")
                    && Enumerable.Range(k + 1, Math.Min(4, i - k)).Any(n => all[n].TrimStart().StartsWith("return") || all[n].TrimStart().StartsWith("continue")));
                (asked ? guarded : bare).Add($"{file}:{i + 1}");
            }
        }
        Assert.True(bare.Count == 0, $"an engage, identify or investigate order given without its guard: {string.Join(", ", bare)}");
        Assert.True(sent.Count == 3 && sent.Count(s => s.StartsWith("BattleSession.Identify:")) == 1 && sent.Count(s => s.StartsWith("BattleSession.Convoys:")) == 2,
                    $"the identification and the convoy escort's re-assignment (its two lines), each after the friends are left out: {string.Join(", ", sent)}");
        Assert.True(guarded.Count == 5 && new[] { "BattleSession.Salvo", "BattleSession.Sead", "BattleSession.Submarines", "BattleSession.CarrierAir", "BattleSession.AirOps" }
                        .All(f => guarded.Count(g => g.StartsWith(f + ":")) == 1),
                    $"the five engage orders, each behind the guard: {string.Join(", ", guarded)}");
        // The guard itself: nothing refused without an allied side (its first test), a datum never, else the game's relation.
        string sides = File.ReadAllText(Path.Combine(GameSource, "Battle", "BattleSession.Sides.cs"));
        int guard = sides.IndexOf("private static bool MayEngage(ObjectBase shooter, ObjectBase target, string what)", StringComparison.Ordinal);
        string body = guard < 0 ? "" : sides.Substring(guard, 420);
        Assert.True(guard >= 0 && body.IndexOf("if (!_alliedWritten || (object)target == null)", StringComparison.Ordinal) is int first && first > 0
                    && body.IndexOf("return true;", first, StringComparison.Ordinal) < body.IndexOf("HostileSides(shooter._taskforce, target._taskforce)", StringComparison.Ordinal),
                    "the guard: with no allied side, or no target object, the order passes before anything is asked; else by the game's relation");
    }

    // The allies' fire kept clear of the player's units, in the adapter: every release of a weapon that could take
    // a friend, at a target or at a point, and every jam order, is given in a method that asked Core's keep-clear rule first, on where
    // the player's units are at that moment (BattleSession.Sides: HeldClearAntiShip, HeldClearAsw, HeldClearTorpedo; Salvo's
    // SalvoHeldClear; Ew's JamHeldClear). The stale-track re-issue of a salvo's rest at its datum goes through the same Issue as every
    // salvo shot. Left out on purpose, each listed: SEAD's anti-radiation shot, a campaign raid's datum shot (the enemy's raids alone),
    // a sonobuoy.
    public static void TheAlliesReleasesAskTheKeepClearRule()
    {
        var method = new System.Text.RegularExpressions.Regex(@"^        (private|public|internal) static ");
        var asked = new List<string>();
        var bare = new List<string>();
        foreach (string path in Directory.GetFiles(Path.Combine(GameSource, "Battle"), "*.cs").Concat(Directory.GetFiles(Path.Combine(GameSource, "Patches"), "*.cs")))
        {
            string file = Path.GetFileNameWithoutExtension(path);
            string[] all = File.ReadAllLines(path);
            bool Code(int i) => !all[i].TrimStart().StartsWith("//");
            for (int i = 0; i < all.Length; i++)
            {
                string line = all[i];
                if (!Code(i) || method.IsMatch(line)
                    || !(line.Contains("InsertEngageTask(") || line.Contains("SetAttackAtWaypointTask(") || line.Contains("setOrder(Order.Type.Jam") || line.Contains("_initialTargets.Add(")))
                    continue;
                // (Not covered by the rule, on purpose.)
                if (file == "BattleSession.Sead"                                            // an anti-radiation shot: homes on a radar that radiates, guarded by MayEngage
                    || file == "BattleSession.Raids"                                        // a campaign raid's datum shot: the enemy's raids alone (BattleFuel.Raids)
                    || line.Contains("SetAttackAtWaypointTask(buoy,"))                      // a sonobuoy: no weapon
                    continue;
                int start = i;
                while (start > 0 && !method.IsMatch(all[start]))
                    start--;
                bool clear = Enumerable.Range(start, i - start).Any(k => Code(k) && all[k].Contains("HeldClear"));
                (clear ? asked : bare).Add($"{file}:{i + 1}");
            }
        }
        Assert.True(bare.Count == 0, $"a weapon released, or a jam ordered, without the keep-clear rule asked: {string.Join(", ", bare)}");
        Assert.True(asked.Count == 9 && asked.Count(a => a.StartsWith("BattleSession.Salvo:")) == 2 && asked.Count(a => a.StartsWith("BattleSession.AirOps:")) == 3
                    && asked.Count(a => a.StartsWith("BattleSession.Asw:")) == 1 && asked.Count(a => a.StartsWith("BattleSession.Submarines:")) == 1
                    && asked.Count(a => a.StartsWith("BattleSession.Ew:")) == 2,
                    "a salvo's shot at its target and at its datum, a strike's target, datum shot and jammers, an ASW attack, a torpedo, a jam and a jam "
                    + $"asked again: {string.Join(", ", asked)}");
        string Partial(string name) => File.ReadAllText(Path.Combine(GameSource, "Battle", $"BattleSession.{name}.cs"));
        string salvo = Partial("Salvo");
        int issue = salvo.IndexOf("private static string Issue(string side, SalvoOrder order, ObjectBase shooter, ObjectBase target, string ammo, int rounds)", StringComparison.Ordinal);
        Assert.True(issue > 0 && salvo.IndexOf("if (SalvoHeldClear(side, order, shooter, target, ammo) is KeepClear.Held clear)", issue, StringComparison.Ordinal) is int first && first > issue
                    && first < salvo.IndexOf("InsertEngageTask(", issue, StringComparison.Ordinal), "every salvo shot, at its target or at its datum: the rule first");
        Assert.True(salvo.Contains("string refused = datum > 0 ? Issue(issued.Side, issued.Order, issued.Shooter, null, issued.Ammo, datum) : null;")
                    && asked.Where(a => a.StartsWith("BattleSession.Salvo:")).All(a => int.Parse(a.Substring(a.IndexOf(':') + 1)) > salvo.Substring(0, issue).Count(c => c == '\n')),
                    "the rest of a salvo re-issued at its datum once its track is stale: through Issue, as every shot (no engage task of a salvo's is made anywhere else)");
        // (The radius the round's own, at a target or at a point.)
        Assert.True(salvo.Contains("double radiusNm = AntiShipClearNm(shooter, ammo, atPoint: (object)target == null);")
                    && salvo.Contains("KeepClear.Held held = HeldClearAntiShip(side, order.Aim, radiusNm);")
                    && salvo.Contains("held = HeldClearAntiShip(side, GameGeo.FromGame(at._latitude, at._longitude), radiusNm);"),
                    "at the salvo's aim, and, a shot at the target, where its side holds the target, by the radius of the round fired (at a point: its seeker's range too)");
        // ((The third fix round) The single shots kept clear: a set for every allied ship and boat KeepClear.KeptClear names (not tied to
        // the salvo shooters), made for the allied key alone, asked by the hold before its salvo-shooter gates, let through the patch.)
        int keep = salvo.IndexOf("private static void KeepShotsClear(string side, BattlePicture picture, Dictionary<string, ObjectBase> alive)", StringComparison.Ordinal);
        string Body(string source, string signature)
        {
            int at = source.IndexOf(signature, StringComparison.Ordinal);
            return at < 0 ? "" : source.Substring(at, source.IndexOf("\n        }", at, StringComparison.Ordinal) - at);
        }
        string keepBody = Body(salvo, "private static void KeepShotsClear(string side, BattlePicture picture, Dictionary<string, ObjectBase> alive)");
        // ((The fourth fix round) A sweep: Core's ships and boats (KeepClear.ShotRadii) and every other object of the allied taskforce
        // with an anti-ship missile aboard (aircraft and helicopters, aloft or not, coastal batteries), each by its own rounds; the set
        // refreshed every half second (ShotsClearLook, first in the salvo look) by Core's rule (KeptClearOf); kept through the surface
        // part's release.)
        string sweep = Body(salvo, "private static void ShotsClearSweep()"), refresh = Body(salvo, "private static void RefreshShotsClear()");
        Assert.True(keepBody.IndexOf("if (!Core.Sim.BattleSides.IsAlliedKey(side))", StringComparison.Ordinal) is int gate && gate > 0
                    && keepBody.IndexOf("foreach (KeyValuePair<string, double> radius in KeepClear.ShotRadii(picture))", StringComparison.Ordinal) > gate
                    && keepBody.IndexOf("ShotsClearSweep();", StringComparison.Ordinal) > gate && keepBody.IndexOf("RefreshShotsClear();", StringComparison.Ordinal) > gate
                    && !keepBody.Contains("SalvoShooters") && !keepBody.Contains("_surfaceReleased") && !salvo.Contains("SalvoClear[shooter]"),
                    "a kept-clear set for every allied unit, the allied key's alone, never tied to the salvo shooters nor to the surface part");
        Assert.True(sweep.Contains("foreach (ObjectBase unit in objects._listOfAllUnits.Concat(objects._listOfAllAircraftObjects))") && sweep.Contains("!Allies(unit)")
                    && sweep.Contains("ap._type == Ammunition.Type.Missile && ap._targetType == Ammunition.Target.ASuW")
                    && sweep.Contains("radius = Math.Max(radius, AntiShipClearNm(unit, aboard.Key, atPoint: false));")
                    && !sweep.Contains("Vessel") && !sweep.Contains("_isInFlight") && !sweep.Contains("_campaignTag"),
                    "the sweep: every allied unit and aircraft the game has, by the patch's own test of an anti-ship missile, by its own rounds' radius");
        Assert.True(refresh.Contains("List<KeepClear.Friend> friends = FriendsNow(allied);") && refresh.Contains("SalvoClear = KeepClear.KeptClearOf(ShotRadii, targets, friends,")
                    && Body(salvo, "private static void SalvoLook()").IndexOf("ShotsClearLook();", StringComparison.Ordinal) is int refreshed && refreshed > 0
                    && refreshed < Body(salvo, "private static void SalvoLook()").IndexOf("if (!SalvosOn", StringComparison.Ordinal)
                    && !Partial("Commander").Contains("SalvoClear.Remove"),
                    "refreshed every half second by Core's rule on the player's units as they are, before the salvos' own gate; kept through the surface release");
        string patch = File.ReadAllText(Path.Combine(GameSource, "Patches", "SalvoHoldPatch.cs"));
        Assert.True(patch.Contains("ap != null && ap._type == Ammunition.Type.Missile && ap._targetType == Ammunition.Target.ASuW && BattleSession.HoldsAntiShipFire(shooter, target);")
                    && !patch.Contains("shooter is Vessel") && !patch.Contains("____baseObject is Vessel") && !patch.Contains("is Aircraft"),
                    "the patch asks the hold of any shooter: a ship, a boat, an aircraft, a helicopter, a land unit");
        int hold = salvo.IndexOf("public static bool HoldsAntiShipFire(ObjectBase shooter, ObjectBase target)", StringComparison.Ordinal);
        int asks = hold < 0 ? -1 : salvo.IndexOf("SalvoClear.TryGetValue(shooter, out List<ObjectBase> clear) && clear.Contains(target)", hold, StringComparison.Ordinal);
        int gates = hold < 0 ? -1 : salvo.IndexOf("if (!SalvoHoldsAny || !SalvoShooters.TryGetValue(shooter, out string side))", hold, StringComparison.Ordinal);
        Assert.True(hold > 0 && asks > hold && gates > asks && salvo.IndexOf("SalvoHoldsAny", hold, StringComparison.Ordinal) == gates + 5,
                    "the hold asks the kept-clear set first, before the salvo hold's gates");
        // (A target taken after the look: decided on the spot, before the gates, by Core's rule on the
        // player's units as they are (held when it cannot be worked out); the patch lets any weighed shooter through.)
        int spot = hold < 0 ? -1 : salvo.IndexOf("if (ShotRadii.TryGetValue(shooter, out double radius) && !ShotKnown.Contains(target) && HeldOnTheSpot(shooter, target, radius))", hold, StringComparison.Ordinal);
        string spotBody = Body(salvo, "private static bool HeldOnTheSpot(ObjectBase shooter, ObjectBase target, double radiusNm)");
        Assert.True(spot > hold && spot < gates && spotBody.Contains("if (KeepClear.AntiShip(friends, at, radiusNm) == null)")
                    && spotBody.IndexOf("return true;", spotBody.IndexOf("catch (Exception e)", StringComparison.Ordinal), StringComparison.Ordinal) > 0
                    && keepBody.Contains("ShotKnown.Add(target);") && salvo.Contains("public static bool KeepsShotsClear => SalvoClear.Count > 0 || ShotRadii.Count > 0;"),
                    "a target the look has not weighed is decided on the spot, never left free until the next look");
        // ((Self-defence allowed) The exception on every path of the adapter: the
        // single shots' set (Core's KeptClearOf with FireBackNm), the on-the-spot check, a salvo's shot Core let go in self-defence;
        // "under attack" read from the unit's _incomingWeapons while it sees a weapon coming, the attacker the missile's launcher,
        // hostile, no aircraft, on the allied table, within SelfDefenceMinutes; a shot at a live track only; allied units alone.)
        // ((1.0.1) The rule itself in the pure check AttackedBy calls after the read, IsAttacker: SelfDefenceAttackers' walk uses it alone.)
        string attackers = Body(salvo, "private static void NoteAttackers(ObjectBase unit)"), attacked = Body(salvo, "private static bool IsAttacker(ObjectBase unit, ObjectBase attacker)");
        string attackedBy = Body(salvo, "private static bool AttackedBy(ObjectBase unit, ObjectBase attacker)");
        Assert.True(attackedBy.IndexOf("NoteAttackers(unit);", StringComparison.Ordinal) is int read && read > 0
                    && attackedBy.IndexOf("return IsAttacker(unit, attacker);", StringComparison.Ordinal) > read, "read now, then the rule");
        string heldClear = Body(salvo, "private static KeepClear.Held SalvoHeldClear(string side, SalvoOrder order, ObjectBase shooter, ObjectBase target, string ammo)");
        Assert.True(refresh.Contains("SalvoClear = KeepClear.KeptClearOf(ShotRadii, targets, friends, FireBackNm,")
                    && spotBody.IndexOf("FiresBackAt(shooter, target, at, on, friends)", StringComparison.Ordinal) > spotBody.IndexOf("if (KeepClear.AntiShip(friends, at, radiusNm) == null)", StringComparison.Ordinal)
                    && heldClear.Contains("if (held != null && order.SelfDefence && (object)target != null)") && heldClear.Contains("FiresBackAt(shooter, target, TargetAt(side, target), on, friends)")
                    && heldClear.IndexOf("if (side == null || side != AlliedKeyNow)", StringComparison.Ordinal) is int allyFirst && allyFirst > 0 && allyFirst < heldClear.IndexOf("order.SelfDefence", StringComparison.Ordinal),
                    "the exception on the single shots' set, the on-the-spot check and a salvo's shots, for the allied key alone");
        Assert.True(attackers.Contains("unit._incomingWeapons") && attackers.Contains("!unit.HasObservedIdentifiedInboundWeapon()")
                    && attackers.Contains("missile._ap._targetType == Ammunition.Target.ASuW") && attackers.Contains("missile._launchPlatform is ObjectBase launcher")
                    && attackers.Contains("HostileSides(allies, launcher._taskforce)")
                    && attacked.Contains("MissionTime - at <= KeepClear.SelfDefenceMinutes * 60") && attacked.Contains("!attacker.IsAirUnit && !attacker.isSubmerged()")
                    && attacked.Contains("TablePosition(allied, attacker) != null")
                    && salvo.Contains("&& TrackOf(allied, target, 0).Live && !HeldByEsmAlone(allied, target) ? on : -1;")
                    && Partial("Commander").Contains("AttackedBy = Allies(ship) ? SelfDefenceAttackers(ship) : null,"),
                    "under attack and its attacker read as the plan says; a live track only; read for allied units alone");
        // (The game's own strikes from an allied deck stay held off once the allied air, or the allies, are given
        // back (AirStrike's MissileAttack gives engage tasks of its own); the enemy's decks let go as before.)
        string sidesNow = Partial("Sides");
        int decks = sidesNow.IndexOf("foreach (ObjectBase deck in DeckObjects.Values.Where(Allies).ToList())", StringComparison.Ordinal);
        Assert.True(Partial("AirOps").Contains("deck._ai._airstrikeAllowedTime = GameTime.missionElapsedTime + (Allies(deck) ? GameStrikesHeldSeconds : GameStrikeCheckSeconds);")
                    && decks > 0 && sidesNow.IndexOf("deck._ai._airstrikeAllowedTime = GameTime.missionElapsedTime + GameStrikesHeldSeconds;", decks, StringComparison.Ordinal) - decks < 200
                    && !sidesNow.Contains("GameStrikeCheckSeconds"),
                    "the allied decks' own strikes held off after an air release and after the allies' release");
        Assert.True(File.ReadAllText(Path.Combine(GameSource, "Patches", "SalvoHoldPatch.cs")).Contains("if (__result || _failed || !(BattleSession.SalvoHoldsAny || BattleSession.KeepsShotsClear))")
                    && salvo.Contains("public static bool KeepsShotsClear => SalvoClear.Count > 0 || ShotRadii.Count > 0;"),
                    "the patch lets a kept-clear unit through (never in a battle without allies: the set is empty there)");
        string commander = Partial("Commander");
        Assert.True(commander.Contains("if (BattleSides.IsAlliedKey(side))\r\n                        Timed(run, \"kept clear\",") | commander.Contains("if (BattleSides.IsAlliedKey(side))\n                        Timed(run, \"kept clear\","),
                    "set at each allied look, its salvos planned or not");
        // ((The third fix round) The catalogue's seeker figures read from every key the game's rule needs (WeaponSpec.SeekerOf, pinned on
        // the game's files by AlliedCommandTests.TheSeekerFiguresAreTheGameFiles), with the game's defaults.)
        string catalog = File.ReadAllText(Path.Combine(GameSource, "Units", "UnitCatalog.cs"));
        int seeker = catalog.IndexOf("(weapon.SeekerOnNm, weapon.SeekerNm) = Core.Data.WeaponSpec.SeekerOf(", StringComparison.Ordinal);
        string call = seeker < 0 ? "" : catalog.Substring(seeker, catalog.IndexOf(");", seeker, StringComparison.Ordinal) - seeker);
        Assert.True(seeker > 0 && new[] { "ini.readValue(\"Guidance\", \"TerminalApproachDist\", float.MaxValue,", "ini.readValue(\"Guidance\", \"SeekerActiveRange\", 0f,",
                                           "ini.readValue(\"Guidance\", \"SeekerPassiveRange\", 0f,", "ini.readValue(\"Guidance\", \"MidCourseCorrection\", 0,",
                                           "ini.readValue(\"Guidance\", \"GuidanceType\", 0,", "ini.readValue(\"Guidance\", \"MaxLaunchRange\", 40f," }
                                    .Select(k => call.IndexOf(k, StringComparison.Ordinal)).Aggregate((at: 0, ok: true), (s, i) => (i, s.ok && i > s.at)).ok,
                    "the catalogue reads the seeker's figures from the game's keys, in SeekerOf's order");
        // (The rounds already handed to the launchers: taken back, for the allied key alone, once the rule holds
        // at the half-second look, before anything else of that look is done with them.)
        int watch = salvo.IndexOf("private static void WatchSalvos()", StringComparison.Ordinal);
        int back = salvo.IndexOf("if (AlliedKeyNow is string allied)", watch, StringComparison.Ordinal);
        int stale = salvo.IndexOf("foreach (IssuedShot issued in IssuedShots.Where(i => !i.AtDatum).ToList())", watch, StringComparison.Ordinal);
        string withdraw = back < 0 || stale < back ? "" : salvo.Substring(back, stale - back);
        Assert.True(watch > 0 && back > watch && withdraw.Contains("foreach (IssuedShot issued in IssuedShots.Where(i => i.Side == allied).ToList())")
                    && withdraw.IndexOf("SalvoHeldClear(issued.Side, issued.Order, issued.Shooter, issued.AtDatum ? null : issued.Target, issued.Ammo)", StringComparison.Ordinal) is int ask && ask > 0
                    && withdraw.IndexOf("IssuedShots.Remove(issued);", StringComparison.Ordinal) > ask && withdraw.IndexOf("int rest = Withdraw(issued);", StringComparison.Ordinal) > ask,
                    "an allied salvo's rounds not yet fired withdrawn once the rule holds at its aim");
        string sides = Partial("Sides");
        Assert.True(sides.Contains("private static KeepClear.Held HeldClearAntiShip(string key, GeoPoint aim, double radiusNm) => BattleSides.IsAlliedKey(key) ? KeepClear.AntiShip(FriendsNow(key), aim, radiusNm) : null;")
                    && sides.Contains("private static KeepClear.Held HeldClearAsw(string key, GeoPoint aim) => BattleSides.IsAlliedKey(key) ? KeepClear.Asw(FriendsNow(key), aim) : null;")
                    && sides.Contains("BattleSides.IsAlliedKey(key) ? KeepClear.Torpedo(FriendsNow(key), aim, takesShips) : null;"),
                    "Core's rule on the player's units as they are now, for the allied key alone (null at once for an enemy's)");
        Assert.True(sides.Contains("return KeepClear.AntiShipRadiusNm(SeekerOnNm(ap), SeekerRangeNm(ap), ap._maxLaunchRangeInMiles, atPoint);")
                    && sides.Contains("double on = Math.Min(10000, ap._terminalApproachDistMiles);") && sides.Contains("ap._midCourseCorrection.AllowsLauncherGuidance")
                    && sides.Contains("return double.PositiveInfinity;"),
                    "the round's own figures (its raw switch-on distance, a launcher-guided round's seeker range, its seeker's range, its reach); not read: held");
        string air = Partial("AirOps");
        Assert.True(air.Contains("HeldClearAntiShip(side, datum.Aim, KeepClear.AntiShipRadiusNm(made.Weapon, atPoint: true))")
                    && air.Contains("HeldClearAntiShip(side, order.Datum, KeepClear.AntiShipRadiusNm(StrikeMissile(picture, order), atPoint: false))")
                    && air.Contains("SeekerOnto(made.Weapon, ap);") && air.Contains("SeekerOnNm = missile.SeekerOnNm, SeekerNm = missile.SeekerNm,"),
                    "a strike: its datum shot by its missile's radius at a point, its making by its loadout's missile at its target, the round's own figures once up");
        Assert.True(Partial("Submarines").Contains("takesShips: !(aimed is Submarine) || TorpedoTakesShips(shot.Ammo)"),
                    "a torpedo takes ships when its target is one or the torpedo itself does, as Core counts it");
        string ew = Partial("Ew");
        int jam = ew.IndexOf("private static bool JamHeldClear(ObjectBase unit, GeoPoint aim, bool restart = false)", StringComparison.Ordinal);
        Assert.True(jam > 0 && ew.IndexOf("if (!Allies(unit))", jam, StringComparison.Ordinal) is int allied && allied > jam && allied - jam < 200
                    && ew.Contains("return KeepClear.Jam(FriendsNow(AlliedKeyNow, aircraft: true),"), "a jam: an allied unit's alone, by Core's rule on its jammers' reach and cone");
        // (Asked again every half second: the allies' jam orders kept (a ship's, a stand-off jammer's, a
        // strike's self-jammers'), on or held, from the half-second look, before its own gates.)
        int look = ew.IndexOf("private static void EwLook()", StringComparison.Ordinal);
        Assert.True(look > 0 && ew.IndexOf("AlliedJamLook();", look, StringComparison.Ordinal) is int again && again > look
                    && again < ew.IndexOf("if (_startTime < 0 || EwUnits.Count == 0 || !EwOn)", look, StringComparison.Ordinal)
                    && ew.Contains("if (Allies(unit))\r\n                AlliedJams[unit] = asked = new AlliedJam { Aim = aim };") | ew.Contains("if (Allies(unit))\n                AlliedJams[unit] = asked = new AlliedJam { Aim = aim };")
                    && air.Contains("NoteStrikeJam(jammer, strike, at, held);"),
                    "every allied jam order kept and asked again each half second");
        Assert.True(ew.Contains("bool held = JamHeldClear(unit, jam.Aim, restart: jam.Held);") && ew.Contains("if (JamHeldClear(unit, aim, restart: wasHeld))")
                    && ew.Contains("(reachNm, coneDeg) = (reachNm + KeepClear.JamRestartNm, coneDeg + 2 * KeepClear.JamRestartDeg);"),
                    "(the third fix round) a jammer held started again only once clear by the restart margin");
        // And where the shots are planned, in Core: the planners ask the same rule of the look's picture.
        string core = Path.Combine(GameSource, "..", "Core", "BattleAI");
        string planner = File.ReadAllText(Path.Combine(core, "SalvoPlanner.cs"));
        Assert.True(planner.Contains("List<WeaponPicture> rounds = inReach.Select(a => a.Weapon).Concat(closing.SelectMany(s => s.Weapons)).ToList();")
                    && planner.Contains("if (firesBack == null && HeldClear(target.Position, \"target\", rounds, quality < 1))")
                    && planner.Contains("if (friends && !defends && HeldClear(salvo.Aim, \"aim\", aims.Select(a => a.Weapon), salvo.Datum))")
                    && System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(core, "AirCommander.cs")), @"KeepClear\.AntiShip\(picture,").Count == 3
                    && File.ReadAllText(Path.Combine(core, "AswCommander.cs")).Contains("KeepClear.Asw(picture, held.Position)")
                    && File.ReadAllText(Path.Combine(core, "SubCommander.cs")).Contains("KeepClear.Torpedo(picture, SalvoPlanner.Predict(target, 0),"),
                    "the salvo planner (target and aim, by its rounds), the air commander (a new strike, one on its way, its datum shot), the ASW commander, the submarine commander");
    }

    // The groups the battle AI drives are taken AFTER the plan is settled (an allied group has its battle orders, and its place among
    // them, only from the settling), whether it has an allied side is settled with the Battle AI's on/off alone, and the mission is
    // written after both. (Before: the set was taken first and held no allied group.)
    public static void TheCommandedSetIsTakenAfterTheSettle()
    {
        string session = File.ReadAllText(Path.Combine(GameSource, "Battle", "BattleSession.cs"));
        int on = session.IndexOf("bool battleAi = BattleAiFor();", StringComparison.Ordinal), settle = session.IndexOf("SettleAllies(plan, battleAi, stores);", StringComparison.Ordinal),
            taken = session.IndexOf("_commanded = CommandedAfterSettle(plan, battleAi);", StringComparison.Ordinal),
            written = session.IndexOf("MissionWriter.Write(plan, title,", StringComparison.Ordinal);
        Assert.True(on > 0 && on < settle && settle < taken && taken < written, $"on or off ({on}), settled ({settle}), the set taken ({taken}), the mission written ({written})");
        Assert.True(System.Text.RegularExpressions.Regex.Matches(session, @"_commanded = (?!null)").Count == 1, "the set taken there and nowhere else");
        string commander = File.ReadAllText(Path.Combine(GameSource, "Battle", "BattleSession.Commander.cs"));
        Assert.True(commander.Contains("private static HashSet<int> CommandedAfterSettle(BattlePlan plan, bool battleAi) => battleAi ? BattlePictures.Commanded(plan) : null;")
                    && !commander.Contains("CommandedFor(") && !session.Contains("CommandedFor("), "from the settled plan (Core's BattlePictures.Commanded), the old way gone");
        // The sides it looks at: by command key, the allied key only while the mission has an allied side still commanded, the enemy's first.
        Assert.True(commander.Contains("bool Commanded(BattleUnit u) => AiRun(u) && (AlliesCommanded || !BattleSides.IsAlliedKey(CommandKey(u)));")
                    // ((Allied battle AI, package 3) An allied look asked by a request taken: the allied key alone, BattleSession.Requests.)
                    && commander.Contains(".Distinct().Where(s => !alliedOnly || BattleSides.IsAlliedKey(s)).OrderBy(BattleSides.IsAlliedKey).ToList(),")
                    && File.ReadAllText(Path.Combine(GameSource, "Battle", "BattleSession.Sides.cs")).Contains("private static bool AlliesCommanded => _alliedWritten && !_alliesReleased;"),
                    "the allied key looked at when, and only when, the mission has an allied side; after the enemy's sides");
    }

    // What the exit reads as the enemy's groups sent at us, and the landings turned home, come from the ENEMY's commanders' memories
    // alone: the allied commander's never gets in. And every line written for a side carries that side's prefix: the only lines left
    // with the literal "Battle AI: " are the whole battle's (hand-backs, a lever's failure, the looks' timing, the helm's grid and trace).
    public static void SentAtUsTakesTheEnemysMemoryOnly()
    {
        string commander = File.ReadAllText(Path.Combine(GameSource, "Battle", "BattleSession.Commander.cs"));
        Assert.True(commander.Contains("_commanded == null ? null : new HashSet<int>(EnemyMemories().SelectMany(m => m.Engaged));")
                    && commander.Contains(": EnemyMemories().SelectMany(m => m.Groups.Where(g => g.Value.TurnedHome != null))")
                    && commander.Contains("private static IEnumerable<CommanderMemory> EnemyMemories() => Commanders.Where(c => !BattleSides.IsAlliedKey(c.Key)).Select(c => c.Value);")
                    && !commander.Contains("Commanders.Values.SelectMany(m => m.Engaged)") && !commander.Contains("Commanders.Values.SelectMany(m => m.Groups"),
                    "SentAtUs and TurnedBack: the enemy's memories alone");
        string[] wholeBattle =
        {
            "handed back to the game's own AI (see the log)", "the air is the game's own from here", "the ASW is the game's own from here", "the new commander drives",
            "perf: ", "the classic battle from here", "its surface groups are the classic battle's from here", "the decks are the game's own again", "ship jammer(s) it had on switched off",
            "its electronic warfare is the game's own from here", "the helm lets go", "the helm's grid", "helm trace", "the raids' {what} failed", "of its salvos not yet fired withdrawn",
            "single anti-ship shots can't be held", "the submarines are the game's own from here",
        };
        var literal = new List<string>();
        foreach (string partial in CommanderPartials.Concat(new[] { "AiNotices", "Perf" }))
            foreach (var (number, text) in CodeLines(Path.Combine(GameSource, "Battle", $"BattleSession.{partial}.cs")))
                if (text.Contains("\"Battle AI: ") && !wholeBattle.Any(text.Contains))
                    literal.Add($"{partial}:{number}");
        Assert.True(literal.Count == 0, $"a side's line written with the enemy's prefix whatever its side: {string.Join(", ", literal)}");
        string sides = File.ReadAllText(Path.Combine(GameSource, "Battle", "BattleSession.Sides.cs"));
        Assert.True(sides.Contains("private static string Ai(string key) => BattleSides.LogPrefix(key);")
                    && sides.Contains("private static string Ai(ObjectBase unit) => Allies(unit) ? BattleSides.AlliedLogPrefix : BattleSides.EnemyLogPrefix;"),
                    "the prefix by the side's key, or by a unit of that side");
        Assert.True(BattleSides.LogPrefix("red") == "Battle AI: " && BattleSides.LogPrefix(null) == "Battle AI: " && BattleSides.LogPrefix(BattleSides.AlliedKey("blue")) == "Allied battle AI: ",
                    "the enemy's lines as ever, the allied commander's its own");
        // The enemy's intentions (the battle report) and the AI test report take the enemy's lines alone.
        var intentions = new DynamicCampaignMod.Core.BattleAI.EnemyIntentions();
        // ((1.0.1 intentions) A line it tells: a withdrawal (a commander's "gives up massing" is never told since: nothing seen).)
        intentions.Add("Battle AI: 3 min: SAG 2: withdraws at telegraph 4 away from 2 contacts (its missiles spent).");
        Assert.True(intentions.Count == 1, $"(an enemy commander's line is kept: {intentions.Count})");
        intentions.Add("Allied battle AI: 3 min: SAG 3: withdraws at telegraph 4 away from 2 contacts (its missiles spent).");
        Assert.True(intentions.Count == 1, "an allied commander's line is no enemy intention");
    }

    // --- Allied battle AI, package 3: the player's requests -----------------------------------------

    // A source of the Game layer, its line ends made one.
    private static string Src(params string[] path) => File.ReadAllText(Path.Combine(new[] { GameSource }.Concat(path).ToArray())).Replace("\r\n", "\n");

    // A method's body in a source (from its signature to the next member at its indent), comment lines left out.
    private static string Body(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"(found: {signature})");
        int next = new[] { "\n        private static ", "\n        internal static ", "\n        public static ", "\n        // " }
            .Select(s => source.IndexOf(s, at + signature.Length, StringComparison.Ordinal)).Where(i => i > 0).DefaultIfEmpty(source.Length).Min();
        return string.Join("\n", source.Substring(at, next - at).Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
    }

    // The menu's rows (Patches/AllyRequestsPatch, BattleSession.Requests.AllyMenuRows): added after the game's own on the battle map's
    // unit menu, only with an allied side in the mission; the group rows only on a ship of an allied group the commander drives (its
    // unit of the allied taskforce, its plan's unit Allied, its group commanded: none on a submarine, a field, an aircraft, a unit with
    // no campaign tag, a unit of the player's own or a neutral); ((the fix round: the fog of war) the attack row only on a track his own
    // table holds hostile and the game draws as a surface ship, decided before, and without, any read of the unit behind the track: the
    // test reads the track alone, and the unit's tag is taken only as the click's identity); nothing else returns a row.
    // (The greyed, ticked "Attacking track N" row only for a group under Attack this, above the four.) Nothing per
    // frame: made as the menu opens. A failure leaves the game's rows, logged once: every item made before any is added.
    public static void TheRequestRowsAreOnlyOnAlliedGroupsAndEnemyShips()
    {
        string patch = Src("Patches", "AllyRequestsPatch.cs");
        Assert.True(patch.Contains("[HarmonyPatch(typeof(MapUnitViewModel), nameof(MapUnitViewModel.GetContextMenuItems))]")
                    && patch.Contains("private static void Postfix(MapUnitViewModel __instance, TrulyObservableCollection<ContextMenuItem> __result)")
                    && patch.Contains("if (__result == null || !BattleSession.AllyMenuOn)") && patch.Contains("BattleSession.AllyMenuRows(__instance?.Unit)")
                    && patch.Contains("catch (Exception e)") && !patch.Contains("Prefix("), "a postfix on the map unit's menu, gated, its own catch, the game's rows untouched");
        string postfix = Body(patch, "private static void Postfix(MapUnitViewModel __instance, TrulyObservableCollection<ContextMenuItem> __result)");
        int made = postfix.IndexOf("items.Add(row.Header ? Header(row.Text) : Item(row));", StringComparison.Ordinal), added = postfix.IndexOf("__result.Add(item);", StringComparison.Ordinal);
        Assert.True(made > 0 && added > made && System.Text.RegularExpressions.Regex.Matches(postfix, @"__result\.Add\(").Count == 1, "every item made before any is added to the game's menu");
        string requests = Src("Battle", "BattleSession.Requests.cs");
        Assert.True(requests.Contains("internal static bool AllyMenuOn => _alliedWritten && Plan != null && GameFacts.Has(GameFacts.AllyRequests);"), "only with an allied side in the mission");
        string rows = Body(requests, "internal static List<AllyRow> AllyMenuRows(Vehicle vehicle)");
        // The attack row: first, by the track alone.
        Assert.True(requests.Contains("private static bool AttackRowOffered(Vehicle track) => track.CurrentRelationship() == RelationsState.Hostile && track.GetMapType() == SeapowerUI.MapVisualType.Surface;")
                    && requests.Contains("private static string TrackTag(Vehicle track) => track.BaseObject?._campaignTag;"), "the attack row by his table's relation and the symbol drawn");
        int offered = rows.IndexOf("if (AttackRowOffered(vehicle))", StringComparison.Ordinal), real = rows.IndexOf("BaseObject", StringComparison.Ordinal);
        string attackPart = offered < 0 ? "" : rows.Substring(offered, rows.IndexOf("ObjectBase unit = vehicle.BaseObject;", StringComparison.Ordinal) - offered);
        Assert.True(offered > 0 && real > offered && attackPart.Contains("string target = TrackTag(vehicle);") && attackPart.Contains("\"Ask the allies to attack this\"")
                    && !new[] { "EnemyUnit(", "HostileSides(", "planned", "Submarine", "_taskforce", "Plan.Units", "SideId" }.Any(attackPart.Contains),
                    "the attack row decided before any read of the unit behind the track, with none of its side, kind or class");
        Assert.True(!new[] { "EnemyUnit(", "HostileSides(" }.Any(rows.Contains), "(the old test by the real unit gone)");
        // The group rows: an allied ship of a commanded group.
        Assert.True(rows.Contains("if ((object)unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag) || unit is Submarine)")
                    && rows.Contains("if (planned == null || planned.Kind != BattleUnitKind.Ship)"), "no submarine, field, aircraft or untagged unit: ships of the plan alone");
        Assert.True(rows.Contains("if (Allies(unit) && planned.Allied && planned.TaskForce != null && _commanded != null && _commanded.Contains(planned.GroupId))"),
                    "the group rows: a ship of an allied group the commander drives");
        Assert.True(System.Text.RegularExpressions.Regex.Matches(rows, @"return new List<AllyRow>|return rows;").Count == 2
                    && System.Text.RegularExpressions.Regex.Matches(rows, @"return null;").Count == 4, "no other row");
        // The attacking row: a group under Attack this, greyed and ticked, above the four; the patch makes a greyed row without a command.
        int attacking = rows.IndexOf("if (AllyRequests.AttackingRow(memory, group) is string attacking)", StringComparison.Ordinal), four = rows.IndexOf("foreach (var (kind, text) in GroupRows)", StringComparison.Ordinal);
        Assert.True(attacking > 0 && four > attacking && rows.Contains("rows.Add(new AllyRow { Text = attacking, Ticked = true, Disabled = true });")
                    && System.Text.RegularExpressions.Regex.Matches(rows, @"Disabled = true").Count == 1, "\"Attacking track N\": only under Attack this, greyed, ticked, above the four");
        Assert.True(Body(patch, "private static ContextMenuItem Item(BattleSession.AllyRow row)").Contains("? new ContextMenuItem(label: row.Text, enabled: Flag(false), isChecked: Flag(row.Ticked))"),
                    "a greyed row: disabled, its tick, no command");
        Assert.True(requests.Contains("(AllyRequestKind.JoinMe, \"Ask to join me\"), (AllyRequestKind.HoldBack, \"Ask to hold back\"), (AllyRequestKind.Withdraw, \"Ask to withdraw\"),")
                    && requests.Contains("(AllyRequestKind.OwnJudgement, \"Own judgement\"),") && rows.Contains("\"Ask the allies to attack this\""), "the rows' words");
        Assert.True(!requests.Contains("void Update(") && !patch.Contains("void Update("), "nothing per frame");
    }

    // A request's own guard: the click's work (AskAlly, AskAttack: each group's answer in its own try) and the weapons tight's never
    // mark a part of either commander failed nor give a side back; a failure is logged once and answered "No answer from ...". A
    // request taken asks for an allied look at once, the allied side's alone (WatchCommander: alliedOnly).
    public static void ARequestHasItsOwnGuard()
    {
        string requests = Src("Battle", "BattleSession.Requests.cs");
        string ally = Body(requests, "private static void AskAlly(int groupId, AllyRequestKind kind)"), attack = Body(requests, "private static void AskAttack(string targetTag, int track)");
        Assert.True(ally.Contains("try") && ally.Contains("catch (Exception e)") && ally.Contains("RequestFailed(e, first);"), "a group's request: its own try");
        Assert.True(attack.Contains("foreach (BattleUnit first in groups)\n                try") && System.Text.RegularExpressions.Regex.Matches(attack, @"RequestFailed\(e, ").Count == 2,
                    "Attack this: each group's answer in its own try");
        string failed = Body(requests, "private static void RequestFailed(Exception e, BattleUnit first)");
        Assert.True(failed.Contains("if (!_requestFailedTold)") && failed.Contains("AllyReply.NoAnswer"), "logged once, answered \"no answer\"");
        var forbidden = new System.Text.RegularExpressions.Regex(@"(?<![A-Za-z])(Failed|FallBack|ReleaseAllies|ReleaseSurface|ReleaseAirOps|ReleaseAsw|ReleaseSubs|HandedBack)\(");
        List<string> found = CodeLines(Path.Combine(GameSource, "Battle", "BattleSession.Requests.cs")).Where(l => forbidden.IsMatch(l.Text)).Select(l => $"{l.Number}: {l.Text.Trim()}").ToList();
        Assert.True(found.Count == 0, $"no part of a commander marked failed, no side given back: {string.Join(" | ", found)}");
        string answer = Body(requests, "private static void Answer(BattleUnit first, AllyRequest request)");
        Assert.True(answer.Contains("if (key == null || !AlliesCommanded || _fellBack ||") && answer.Contains("AllyReply.NoAnswer"), "no allied commander: no answer");
        Assert.True(answer.Contains("AllyRequests.Answer(request, _alliedPicture, group, rank, FriendsNow(key), memory, memory.PlayerFlagship, memory.PlayerFlagshipGroup);")
                    && answer.Contains("AllyRequests.Ask(memory, first.GroupId, request);") && answer.Contains("_alliedLookAsked = true;") && answer.Contains("TellInBattle(leader, words);"),
                    "Core's answer on where his ships are now; a request taken stored and an allied look asked; told as the game's alert");
        string commander = Src("Battle", "BattleSession.Commander.cs");
        Assert.True(commander.Contains("bool due = MissionTime >= _commanderNext, alliedOnly = !due && _alliedLookAsked && AlliesCommanded;")
                    && commander.Contains(".Where(s => !alliedOnly || BattleSides.IsAlliedKey(s))") && commander.Contains("if (due)\n                _commanderNext = "),
                    "the allied look at once, its side alone, the enemy's looks at their minute");
        Assert.True(commander.Contains("try { RefreshTight(memory); } catch (Exception e) { _tightFailed = true;"), "the weapons tight's refresh in the look: its own try");
        Assert.True(Src("Battle", "BattleSession.cs").Contains("WeaponsTightLook();")
                    && Body(requests, "private static void WeaponsTightLook()").Contains("if (!AlliesCommanded || _fellBack || !CommanderOn)\n                    TightWanted.Clear();"),
                    "weapons tight held every half second, given back once the allies are no longer commanded or the surface commander has stopped");
        string sides = Src("Battle", "BattleSession.Sides.cs");
        Assert.True(Body(sides, "private static void ReleaseAllies(string why, Exception error)").Contains("TightWanted.Clear();") && sides.Contains("ResetRequests();"),
                    "given back on the allies' release; reset with the battle");
    }

    // Wherever the surface commander stops planning (GiveBackSurface: the surface part released,
    // its helm failing, the whole battle falling back; CommanderOn false), the allies' requests are dropped and their ships' weapon
    // status given back at once; no weapons tight is wanted without the surface commander; a ship's status is kept as it was, Tight
    // included, and given back as it was.
    public static void TheRequestsAreDroppedWithTheSurfaceCommander()
    {
        string commander = Src("Battle", "BattleSession.Commander.cs"), requests = Src("Battle", "BattleSession.Requests.cs");
        // ((The second fix round) First in GiveBackSurface, guarded on its own: a part after it failing cannot leave the requests standing.)
        string giveBack = Body(commander, "private static void GiveBackSurface(string why)");
        string firstStatement = giveBack.Split('\n').Skip(2).Select(l => l.Trim()).First(l => l.Length > 0);
        Assert.True(firstStatement == "try { DropAlliedRequests(why); } catch (Exception) { }" && System.Text.RegularExpressions.Regex.Matches(giveBack, @"DropAlliedRequests\(").Count == 1,
                    $"dropped first in GiveBackSurface, in its own guard (its first statement: {firstStatement})");
        Assert.True(Body(commander, "private static void FallBack(string why)").Contains("GiveBackSurface(why);")
                    && Body(commander, "private static void ReleaseSurface(string why)").Contains("GiveBackSurface(why);"), "dropped with the surface part, by every path that gives it back");
        string drop = Body(requests, "private static void DropAlliedRequests(string why)");
        Assert.True(drop.Contains("TightWanted.Clear();") && drop.Contains("memory.Requests.Clear();") && drop.Contains("HoldTight();") && drop.Contains("catch (Exception e)"),
                    "the requests cleared (the menu ticks Own judgement, the salvos plan again), the ships given back at once, its own try");
        Assert.True(Body(requests, "private static void RefreshTight(CommanderMemory memory)").Contains("if (_tightFailed || !AlliesCommanded || !CommanderOn || memory == null"),
                    "no weapons tight wanted without the surface commander");
        string hold = Body(requests, "private static void HoldTight()");
        Assert.True(hold.Contains("TightShips[ship] = ship._weaponStatus;") && hold.Contains("was.Key._weaponStatus != was.Value)\n                    was.Key.SetWeaponStatus(was.Value);"),
                    "a ship's status kept as it was and given back as it was");
    }

    // ((Allied battle AI, package 4) Whose kills: the game's own credit read in the battle (Patches/AlliedKillPatch,
    // BattleSession.Credit) only with an allied side in the mission, its gate the first test in every patch body (in any other battle each
    // body is that test alone), a unit's damage by side as it is first flagged destroyed, an aircraft only on the hit that brought it down,
    // each in its own catch; at the exit the list read only with an allied side, into the readback the awards read; any failure: none read.
    public static void TheKillsBySideAreReadOnlyWithAnAlliedSide()
    {
        string patch = Src("Patches", "AlliedKillPatch.cs");
        Assert.True(patch.Contains("[HarmonyPatch(typeof(ObjectBase), nameof(ObjectBase.setDestroyedFlag))]") && patch.Contains("[HarmonyPatch(typeof(Blastzone), \"OnHitUnit\")]"),
                    "the game's kill flag and the hit on an aircraft");
        // (And the gun's round and the CIWS mount: their kill scores to the projectile's taskforce and the mount's
        // ship's (the game's Projectile.ProcessCollision and WeaponSystemCIWS), by the same rule.)
        Assert.True(patch.Contains("[HarmonyPatch(typeof(Projectile), \"ProcessCollision\")]") && patch.Contains("[HarmonyPatch(typeof(WeaponSystemCIWS), nameof(WeaponSystemCIWS.InterceptAirTarget))]")
                    && patch.Contains("AlliedAirKillPatch.Downed(unit, round._taskforce)") && patch.Contains("AlliedAirKillPatch.Downed(target, mount._baseObject?._taskforce)")
                    && patch.Contains("return AlliedAirKillPatch.Flying(unit) ? unit : null;") && patch.Contains("__state = AlliedAirKillPatch.Flying(target);"),
                    "a gun's round and a CIWS mount: the same rule, the side the game scores");
        foreach (string body in new[] { "private static void Prefix(ObjectBase __instance)", "private static void Prefix(ObjectBase hitObject, ref bool __state)",
                                        "private static void Postfix(ObjectBase hitObject, Taskforce ____taskforce, bool __state)",
                                        "private static void Prefix(RaycastHit actualHit, ref ObjectBase __state)", "private static void Postfix(Projectile __instance, ObjectBase __state)",
                                        "private static void Prefix(ObjectBase target, ref bool __state)", "private static void Postfix(WeaponSystemCIWS __instance, ObjectBase target, bool __state)" })
        {
            string code = Body(patch, body);
            int gate = code.IndexOf("BattleSession.CreditOn", StringComparison.Ordinal), call = code.IndexOf("try {", StringComparison.Ordinal);
            Assert.True(gate > 0 && call > gate && code.Contains("catch (Exception e) { BattleSession.CreditFailed(e); }"), $"gated first, its own catch: {body}");
        }
        Assert.True(Body(patch, "private static void Destroyed(ObjectBase unit)").Contains("!unit.IsDestroyed") && Body(patch, "internal static bool Flying(ObjectBase unit)").Contains("!unit._externalDestructionNotified")
                    && Body(patch, "internal static void Downed(ObjectBase unit, Taskforce shooter)").Contains("unit.IsDestroyed || unit._externalDestructionNotified"),
                    "a unit read as it is first flagged destroyed; an aircraft flying before the hit and falling after it");
        string credit = Src("Battle", "BattleSession.Credit.cs");
        Assert.True(credit.Contains("public static bool CreditOn => Active && _alliedWritten && !HasFailed(CreditPart) && GameFacts.Has(GameFacts.AlliedKills);"), "only with an allied side");
        string note = Body(credit, "private static void Note(string tag, Taskforce by)");
        Assert.True(note.Contains("by == Globals._playerTaskforce)\n                KillsNoted[tag] = false;") && note.Contains("by == AlliedSide())\n                KillsNoted[tag] = true;")
                    && note.Contains("KillsNoted.Remove(tag);"), "the player's taskforce false, the allied one true, any other side not listed");
        Assert.True(Body(credit, "private static Dictionary<string, bool> KilledByAllies(ICollection<string> destroyed)").Contains("if (!_alliedWritten || !GameFacts.Has(GameFacts.AlliedKills) || HasFailed(CreditPart) || AlliedSide() == null)\n                return null;"),
                    "none read without an allied side, the game's members or once failed");
        string session = Src("Battle", "BattleSession.cs");
        Assert.True(session.Contains("Dictionary<string, bool> killedByAllies = _alliedWritten ? Read(\"kills by side\", GameFacts.AlliedKills, () => KilledByAllies(destroyed), null, readback) : null;")
                    && session.Contains("KilledByAllies = killedByAllies,") && System.Text.RegularExpressions.Regex.Matches(session, @"ResetCredit\(\);").Count == 2,
                    "read at the exit only with an allied side, into the readback; cleared at a battle's start and at a restart");
        // (An aircraft with no campaign tag: counted by its home deck and type, the
        // wings' watch's own record first, only a kill of his taskforce or the allies'; cleared with the rest; read at the exit only with the
        // list above, into the readback.)
        string wing = Body(credit, "private static void NoteWing(ObjectBase unit, Taskforce by)");
        Assert.True(wing.Contains("if (!his && !allies)\n                return;") && wing.Contains("WingAircraft.TryGetValue(unit.GetInstanceID(), out var seen)")
                    && wing.Contains("(unit._homeBase?._campaignTag, unit._obp?._objectIniName)") && wing.Contains("if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(ini))\n                return;"),
                    "by host deck and type, the watch's record first, his or the allies' kills alone");
        Assert.True(Body(credit, "public static void AircraftDowned(ObjectBase unit, Taskforce shooter)").Contains("else\n                    NoteWing(unit, shooter);")
                    && Body(credit, "private static void ResetCredit()").Contains("WingKillsNoted.Clear();")
                    && Body(credit, "private static Dictionary<(string HostTag, string UnitIni), (int Allies, int His)> WingKilledBy()").Contains("if (!_alliedWritten || !GameFacts.Has(GameFacts.AlliedKills) || HasFailed(CreditPart) || AlliedSide() == null)\n                return null;"),
                    "an untagged one routed there, cleared, none read without an allied side");
        Assert.True(session.Contains("? Read(\"aircraft off decks by side\", GameFacts.AlliedKills, WingKilledBy, null, readback) : null;") && session.Contains("WingKilledBy = wingKilledBy,")
                    && session.Contains("wingKilledBy = killedByAllies != null"), "read at the exit only with the list of the tagged units, into the readback");
    }
}

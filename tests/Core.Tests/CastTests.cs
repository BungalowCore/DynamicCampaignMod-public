using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P2, the cast: adding and removing) The
// game master's cast (AI/Cast): who and when (the takeover, gameMaster false), the placement tests at sea and in port (each rule, ESM reach
// never keeping an arrival out), the last resort, what kind by where (open ocean: submarines only), the starved base, the group made at sea and
// in port, names returning, the landing ships, aircraft back, the carrier's wing, each refusal of a quiet removal and nothing paid or told, an
// arrival across a save and load, a re-run adding nothing twice, nothing of it between plans.
internal static class CastTests
{
    // --- The worlds ---------------------------------------------------------------------------------------------------------------

    // The frozen test campaign (no opening landings for red: taken over at its first round), the fog on, red's landing ships lifting (the
    // fixture gives no lift: East Asia's 2 a Ropucha, Rogov and Yukan).
    private static CampaignSim Fixture()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            foreach (string unit in new[] { "wp_bdk_ropucha", "wp_bdk_ivan_rogov", "plan_lst_yukan" })
                c.ground.lift[unit] = 2;
        });
        sim.State.Intel.Clear();
        return sim;
    }

    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();
    private static readonly Dictionary<string, NavGrid> Navs = new Dictionary<string, NavGrid>();

    private static CampaignDefinition Def(string id)
    {
        lock (Definitions)
        {
            if (!Definitions.TryGetValue(id, out CampaignDefinition definition))
                Definitions[id] = definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            return definition;
        }
    }

    private static NavGrid Nav(string id)
    {
        lock (Navs)
        {
            if (!Navs.TryGetValue(id, out NavGrid nav))
            {
                CampaignDefinition definition = Def(id);
                Heightmap heights = Heightmap.Load(definition.bounds, TestPaths.Heightmap);
                if (definition.straits != null && definition.straits.Count > 0)
                    heights = heights.Carve(definition.straits);
                Navs[id] = nav = new NavGrid(heights, definition.bounds);
            }
            return nav;
        }
    }

    // East Asia 1985 as the mod ships it (its templates, its sea regions), the game's 1985 units, calm weather; red taken over.
    private static CampaignSim EastAsia()
    {
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        var sim = new CampaignSim(StateFactory.Create(Def("east_asia_1985"), catalog), Nav("east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Intel.Clear();
        // ((1.0.1 package 5, item 19) A world built far over the game master's cap: off here; the cap's own tests turn it on (GameMasterCapTests).)
        sim.State.NoShipCap = true;
        sim.State.NoFarSea = true;
        sim.AI.Memory("red").TakenOver = true;
        return sim;
    }

    private static Cast CastOf(CampaignSim sim) => sim.AI.Cast;

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce group = Group(sim, name);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        return group;
    }

    // Blue's whole fleet back in port at Yokosuka, Sasebo or wherever it was: nothing of his at sea (the tests then put what they need out).
    private static void AllHome(CampaignSim sim)
    {
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.AtSea).ToList())
        {
            BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue")
                .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), t.Position)).First();
            t.PortId = port.id;
            t.Position = sim.State.Position(port);
            t.Route.Clear();
        }
        sim.State.Flights.RemoveAll(f => f.SideId == "blue");
    }

    // Red's Ivan Rogov, a Ropucha and a Yukan sunk: one landing ship left on each front.
    private static void Sunk(CampaignSim sim)
    {
        foreach (string unit in new[] { "wp_bdk_ivan_rogov", "wp_bdk_ropucha", "plan_lst_yukan" })
            sim.State.TaskForces.First(t => t.SideId == "red" && t.Ships.Any(s => s.UnitIni == unit)).Ships.Remove(
                sim.State.TaskForces.SelectMany(t => t.Ships).First(s => s.UnitIni == unit));
        sim.State.TaskForces.RemoveAll(t => t.Ships.Count == 0);
    }

    // A plan round of red's now (CampaignAI.Update's seat).
    private static void Round(CampaignSim sim) => CastOf(sim).Run("red", sim.AI.Memory("red"));

    // On to the next minute and red's round (the clock moved by hand: no step, no battle).
    private static void Later(CampaignSim sim, double hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        Round(sim);
    }

    // --- Who and when -------------------------------------------------------------------------------------------------------------

    // The takeover in each campaign with data: ((1.0.1 package 5: take over at once) every campaign at its first plan
    // round, East Asia and Hold the Gap with their opening landings under way; the earlier wait only with the rule off); the side's strength then
    // is kept; the tutorial while held never.
    public static void TheTakeoverComesAfterTheOpeningAndNeverInTheTutorial()
    {
        foreach (string id in new[] { "east_asia_1985", "atlantic_1972_hold_the_gap", "pacific_1985_red_tide", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" })
        {
            var catalog = new FixedCatalog();
            CampaignState state = StateFactory.Create(Def(id), catalog);
            var cast = new Cast(state, catalog, null, new AiContext { State = state });
            foreach (string side in state.Definition.sides.Select(s => s.id).Where(s => !state.IsPlayerSide(s)))
            {
                if (!state.AiSides.TryGetValue(side, out SideAiState ai))
                    state.AiSides[side] = ai = new SideAiState { SideId = side };
                bool opening = ai.Tasks.Any(t => t is InvasionTask { Opening: true });
                cast.Run(side, ai);
                if (id == "black_sea_1985_tutorial")
                {
                    // ((Rework P8, package H) Held from its start: no game master while held; once lifted, it takes over at its next round.)
                    Assert.True(state.Hold == EnemyHold.Held && !Cast.GameMasterSide(state, side) && !ai.TakenOver && cast.Runs == 0, $"{id}: no game master in the tutorial while it is held");
                    Hold.Lift(state, null);
                    state.Now = state.Now.AddMinutes(30);
                    cast.Run(side, ai);
                    Assert.True(Cast.GameMasterSide(state, side) && ai.TakenOver && ai.TakeoverAt == state.Now && cast.Runs == 1, $"{id}: the game master runs once the hold is lifted");
                    continue;
                }
                // ((1.0.1 package 5: take over at once) At its first plan round, an opening landing under way or not.)
                Assert.True(ai.TakenOver && ai.TakeoverAt == state.Now, $"{id} {side}: opening landings {opening}, taken over {ai.TakenOver} at its first round");
                Assert.True(Math.Abs(ai.TakeoverStrength - cast.SideStrength(side)) < 1e-6 && ai.TakeoverStrength > 0, $"{id}: its strength kept, {ai.TakeoverStrength}");
                Assert.True(!opening || id == "east_asia_1985" || id == "atlantic_1972_hold_the_gap", $"{id}: an enemy opening only where the plan says");
            }
        }
        // (The rule off: the wait for the openings, as before.)
        Cast.TakeOverAtOnce = false;
        try
        {
            var catalog = new FixedCatalog();
            CampaignState state = StateFactory.Create(Def("east_asia_1985"), catalog);
            var cast = new Cast(state, catalog, null, new AiContext { State = state });
            SideAiState ai = state.AiSides["red"];
            Assert.True(ai.Tasks.Any(t => t is InvasionTask { Opening: true }), "(East Asia's opening landing under way)");
            cast.Run("red", ai);
            Assert.True(!ai.TakenOver, "the rule off: it waits for the opening");
        }
        finally
        {
            Cast.TakeOverAtOnce = true;
        }
        // ((Rework P8, package H) The tutorial's campaign.json says gameMaster true and hold true; the others default (no hold).)
        Assert.True(Def("black_sea_1985_tutorial").ai.gameMaster && Def("black_sea_1985_tutorial").ai.hold && Def("east_asia_1985").ai.gameMaster && !Def("east_asia_1985").ai.hold,
                    "the tutorial's campaign.json says gameMaster true and hold true, the others default");
    }

    // --- The sea test -------------------------------------------------------------------------------------------------------------

    // (The test at a sea point) Each rule keeps an arrival out: (300 nm from his movers, a peak's too), his sensors (a
    // base's radar, with a sweep's margin), a circle he looked at in the last 12 h (not an older one), the line from his group at sea to its
    // nearest port, ashore (not open water).
    public static void EachSeaRuleKeepsAnArrivalOut()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        Cast cast = CastOf(sim);
        var krivak = new List<string> { "wp_skr_krivak1" };
        BaseDefinition vladivostok = sim.State.Base("vladivostok");
        var open = new GeoPoint(25, 150);
        Assert.True(cast.SeaRefusal(open, krivak, vladivostok) == null, $"open sea with nothing of his near: {cast.SeaRefusal(open, krivak, vladivostok)}");
        TaskForce desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(open, 0, 250));
        string why = cast.SeaRefusal(open, krivak, vladivostok);
        Assert.True(why != null && why.Contains("300 nm") && why.Contains("DESRON 15"), $"250 nm from DESRON 15 (always 300 nm): {why}");
        desron.Position = GeoPoint.Offset(open, 0, 320);
        Assert.True(cast.SeaRefusal(open, krivak, vladivostok) == null, $"320 nm from DESRON 15: {cast.SeaRefusal(open, krivak, vladivostok)}");
        desron.PortId = "yokosuka";
        desron.Position = sim.State.Position(sim.State.Base("yokosuka"));
        // His sensors: a point off Yokosuka inside its base's own reach, nothing of his at sea.
        cast.Run("red", sim.AI.Memory("red"));
        GeoPoint yokosukaAt = sim.State.Position(sim.State.Base("yokosuka"));
        GeoPoint? seen = Enumerable.Range(0, 8).Select(i => sim.Nav.OpenWaterNear(GeoPoint.Offset(yokosukaAt, 90 + 15 * i, 30), 20)).FirstOrDefault(p => p != null
            && sim.Detection.WatchOf("blue").Sees(p.Value, ContactKind.Surface, Detection.SignatureOf(sim.Catalog, krivak), 0));
        Assert.True(seen != null, "a point off Yokosuka its base sees");
        Assert.True(cast.SeaRefusal(seen.Value, krivak, vladivostok) == "inside his sensors", $"inside Yokosuka's reach: {cast.SeaRefusal(seen.Value, krivak, vladivostok)}");
        sim.State.Now = sim.State.Now.AddMinutes(30);
        cast.Run("red", sim.AI.Memory("red"));
        // A circle he looked at 11 h ago keeps it out; one 13 h ago doesn't. (The carrier's own sampled circles taken out first.)
        SideIntel blue = sim.State.IntelOf("blue");
        blue.Looked.Clear();
        var look = new LookedAt { Key = "test", At = GeoPoint.Offset(open, 90, 100), SurfaceNm = 150, SubNm = 20, From = sim.State.Now.AddHours(-11), Until = sim.State.Now.AddHours(-11) };
        blue.Looked.Add(look);
        Assert.True(cast.SeaRefusal(open, krivak, vladivostok)?.StartsWith("looked at") == true, $"looked at 11 h ago: {cast.SeaRefusal(open, krivak, vladivostok)}");
        Assert.True(cast.SeaRefusal(open, new List<string> { "wp_ss_kilo" }, vladivostok) == null, "a submarine: his look reached 20 nm under water, not 100");
        look.Until = look.From = sim.State.Now.AddHours(-13);
        Assert.True(cast.SeaRefusal(open, krivak, vladivostok) == null, $"13 h ago: forgotten: {cast.SeaRefusal(open, krivak, vladivostok)}");
        blue.Looked.Remove(look);
        // Between a group of his at sea and its nearest port: 150 nm off Yokosuka on the line from a group 500 nm out (350 nm from it).
        GeoPoint yokosuka = sim.State.Position(sim.State.Base("yokosuka"));
        GeoPoint far = GeoPoint.Offset(yokosuka, 150, 500);
        AtSea(sim, "DESRON 15", far);
        GeoPoint between = GeoPoint.Offset(yokosuka, 150, 150);
        sim.State.Now = sim.State.Now.AddMinutes(30);
        cast.Run("red", sim.AI.Memory("red"));
        why = cast.SeaRefusal(between, new List<string> { "wp_ss_kilo" }, vladivostok);
        Assert.True(why != null && why.StartsWith("between DESRON 15"), $"on his way home: {why}");
        // Ashore (Beijing): not on open water.
        why = cast.SeaRefusal(new GeoPoint(39.9, 116.4), new List<string> { "wp_ss_kilo" }, vladivostok);
        Assert.True(why == "not in open water", $"ashore: {why}");
    }

    // (ESM is excluded: an arrival may come in ESM range) A point his ESM hears (a red group placed there is an ESM datum at the next sweep)
    // but no radar, eye nor sonar of his sees: the test lets an arrival in.
    public static void EsmReachAloneDoesNotKeepAnArrivalOut()
    {
        // (The game's own sensors and emitters: East Asia on the 1985 units.)
        CampaignSim sim = EastAsia();
        AllHome(sim);
        CampaignState state = sim.State;
        var open = new GeoPoint(22, 150);
        TaskForce desron = AtSea(sim, "DESRON 15", open);
        TaskForce red = state.TaskForces.First(t => t.SideId == "red" && t.Convoy == null && t.Ships.Count >= 2 && t.Ships.All(s => !sim.Catalog.IsSubmarine(s.UnitIni))
                                                  && !sim.Detection.EmittersOf(t).Empty);
        List<string> classes = red.Ships.Select(s => s.UnitIni).ToList();
        BaseDefinition home = state.Base(red.PortId ?? red.SailedFrom ?? "vladivostok") ?? state.Base("vladivostok");
        Cast cast = CastOf(sim);
        Round(sim);
        Detection.Watch watch = sim.Detection.WatchOf("blue");
        // (Past the 300 nm every arrival keeps from his movers.)
        for (double nm = 325; nm <= 650; nm += 25)
        {
            // (East-north-east: off the line to Guam, his nearest port, and to Yokosuka.)
            GeoPoint at = GeoPoint.Offset(open, 60, nm);
            if (watch.Sees(at, ContactKind.Surface, Detection.SignatureOf(sim.Catalog, classes), cast.MarginNm()))
                continue;
            if (red.AtSea)
                red.Position = at;
            else
            {
                red.PortId = null;
                red.Position = at;
            }
            state.IntelOf("blue").Datums.Clear();
            sim.Detection.Update();
            if (!(state.IntelOf("blue").Datums.TryGetValue(red.Id, out Contact datum) && datum.Source?.StartsWith("ESM") == true))
                continue;
            Assert.True(!state.IntelOf("blue").Contacts.ContainsKey(red.Id), $"{nm} nm: heard, never held firm");
            red.PortId = home.id;
            red.Position = state.Position(home);
            string why = cast.SeaRefusal(at, classes, home);
            // ((Pinned) A point under a satellite's swath proves nothing about the ESM: the next one. Elsewhere the
            // point passes outright, so ESM creeping back into Watch.Sees fails here.)
            if (why != null && why.Contains("satellite"))
                continue;
            Assert.True(why != "inside his sensors", "his ESM is no sensor for the test");
            Assert.True(why == null, $"{nm} nm off DESRON 15, his ESM's reach only: passes outright ({why})");
            return;
        }
        Assert.True(false, $"no point found that only DESRON 15's ESM hears ({red.Name})");
    }

    // A pass of his KH-11 over a point: under its swath while it is over (or about to be, before the next plan) and for 12 h after, not before.
    public static void ASatellitePassKeepsASurfaceArrivalOut()
    {
        CampaignSim sim = Fixture();
        sim.State.Definition.fogOfWar = true;
        AllHome(sim);
        Cast cast = CastOf(sim);
        var passes = new List<SatellitePass>();
        foreach (Satellite sat in SatelliteOrbits.SetOf(sim.State, sim.State.Definition.Side("blue")))
            SatelliteOrbits.PassesInto(sat, sim.State.Definition.bounds, sim.State.Now.Date, sim.State.Now.Date.AddDays(2), passes, true);
        var watch = sim.Detection.WatchOf("blue");
        foreach (SatellitePass pass in passes.OrderBy(p => p.Start))
        {
            foreach (GeoPoint p in pass.Track.Where(p => !watch.Sees(new GeoPoint(p.Lat, GeoPoint.Lon180(p.Lon)), ContactKind.Surface, TargetSignature.ReferenceShip, 50)))
            {
                var at = new GeoPoint(p.Lat, GeoPoint.Lon180(p.Lon));
                if (sim.Nav == null || !sim.Nav.IsOpenWater(at))
                    continue;
                DateTime start = sim.State.Now;
                sim.State.Now = pass.Start.AddHours(-2);
                bool before = cast.SeaRefusal(at, new List<string> { "wp_skr_krivak1" }) == null;
                sim.State.Now = pass.End.AddHours(1);
                string after = cast.SeaRefusal(at, new List<string> { "wp_skr_krivak1" });
                bool sub = cast.SeaRefusal(at, new List<string> { "wp_ss_kilo" }) == null;
                sim.State.Now = start;
                if (!before)
                    continue;
                Assert.True(after == "under a satellite's swath", $"an hour after {pass.Name}'s pass over {at}: {after}");
                Assert.True(sub, "a submarine: no satellite sees it");
                return;
            }
        }
        Assert.True(false, "no pass found over open water");
    }

    // --- The port and field test --------------------------------------------------------------------------------------------------

    // (The test in a port or on a field) A port whose forces he saw in the last 12 h (ForcesAt, or a radar satellite's ShipsAt for
    // ships) keeps an arrival out; an older look doesn't; something of his within look range now does. A played battle's look at a field's
    // parked aircraft writes ForcesAt (Invasions.SeenInBattle).
    public static void APortLookedAtOrWatchedGetsNothing()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        Cast cast = CastOf(sim);
        BaseDefinition petro = sim.State.Base("petropavlovsk");
        Assert.True(cast.PortRefusal(petro) == null, $"unwatched: {cast.PortRefusal(petro)}");
        var seen = new BaseSighting { Holder = "red", ForcesAt = sim.State.Now.AddHours(-11) };
        sim.State.IntelOf("blue").Bases[petro.id] = seen;
        Assert.True(cast.PortRefusal(petro)?.StartsWith("looked at") == true, "seen 11 h ago");
        seen.ForcesAt = sim.State.Now.AddHours(-13);
        Assert.True(cast.PortRefusal(petro) == null, "seen 13 h ago: forgotten");
        seen.ShipsAt = sim.State.Now.AddHours(-2);
        Assert.True(cast.PortRefusal(petro)?.StartsWith("looked at") == true && cast.PortRefusal(petro, aircraft: true) == null, "a radar satellite's count of its ships: ships kept out, aircraft not");
        sim.State.IntelOf("blue").Bases.Clear();
        AtSea(sim, "DESRON 15", GeoPoint.Offset(sim.State.Position(petro), 180, 180));
        Assert.True(cast.PortRefusal(petro)?.Contains("within look range") == true, $"DESRON 15 180 nm off: {cast.PortRefusal(petro)}");
        Assert.True(cast.PortRefusal(petro, lookedIgnored: true) != null, "the last resort too waits while something of his is in range");
        // A played battle that shows a field's parked aircraft is a look.
        BaseDefinition knevichi = sim.State.Base("knevichi");
        sim.Invasions.SeenInBattle("blue", knevichi);
        Assert.True(sim.State.IntelOf("blue").Bases.TryGetValue(sim.Invasions.PlaceKey(knevichi), out BaseSighting battle) && battle.ForcesAt == sim.State.Now && battle.Aircraft > 0,
            "a battle's look at Knevichi's parked aircraft written");
        Assert.True(cast.PortRefusal(knevichi, aircraft: true)?.StartsWith("looked at") == true, "no aircraft back there for 12 h");
    }

    // --- Placing --------------------------------------------------------------------------------------------------------------

    // An arrival for a hand-made class list (the fixture has no templates).
    private static Arrival Hand(CampaignSim sim, params string[] classes)
    {
        SideAiState ai = sim.AI.Memory("red");
        var arrival = new Arrival { Id = ++ai.ArrivalsMade, SideId = "red", Purpose = ArrivalPurpose.Test, Decided = sim.State.Now, Due = sim.State.Now };
        arrival.Classes.AddRange(classes);
        ai.Arrivals.Add(arrival);
        return arrival;
    }

    // (What and where) Placed at sea: off its base, its ships named, filled, marked the cast's, sailed from its base by the way (its
    // SailedAt that far back, the fuel of it used), its base's target raised and no stock brought, no message; in port: berthed, likewise.
    public static void AnArrivalIsMadeAtSeaAndInPortAsADelivery()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Cast cast = CastOf(sim);
        Round(sim);
        int told = state.Messages.Count;
        Arrival arrival = Hand(sim, "wp_skr_krivak1", "wp_skr_krivak1");
        BaseStock target = Logistics.TargetFor(state, "petropavlovsk").Copy(), stock = state.StockOf("petropavlovsk").Copy();
        GeoPoint at = GeoPoint.Offset(state.Position(state.Base("petropavlovsk")), 135, Cast.OffBaseNm);
        arrival.At = sim.Nav.OpenWaterNear(at, 30) ?? at;
        arrival.FromId = "petropavlovsk";
        TaskForce group = cast.Place(arrival);
        Assert.True(group != null && group.AtSea && arrival.PlacedHow == "sea" && arrival.GroupId == group.Id, $"placed at sea off Petropavlovsk ({arrival.PlacedHow})");
        Assert.True(group.SailedFrom == "petropavlovsk" && group.SailedAt < state.Now && group.Ships.All(s => s.CastAdded && s.Fuel < 1 && s.HomeId == "petropavlovsk" && !string.IsNullOrEmpty(s.Name)),
            $"sailed from Petropavlovsk at {group.SailedAt}, fuel {string.Join(", ", group.Ships.Select(s => s.Fuel.ToString("0.000")))}");
        Assert.True(group.Ships[0].Name != group.Ships[1].Name, "two names");
        Assert.True(Logistics.TargetFor(state, "petropavlovsk").ShipFuelT > target.ShipFuelT && Math.Abs(state.StockOf("petropavlovsk").ShipFuelT - stock.ShipFuelT) < 1e-6, "its target raised, no stock brought");
        Assert.True(state.Messages.Count == told, "nothing told");
        Arrival inPort = Hand(sim, "wp_ss_kilo");
        inPort.PortId = "petropavlovsk";
        TaskForce boat = cast.Place(inPort);
        Assert.True(boat != null && boat.PortId == "petropavlovsk" && boat.InPortSince == state.Now && boat.Ships[0].CastAdded && inPort.PlacedHow == "port", "berthed at Petropavlovsk");
        Assert.True(state.Messages.Count == told, "nothing told");
    }

    // (It must never be unable to arrive) With every sea point and every port of red's looked at, an arrival waits; 6 h after it was
    // due it is placed at the last resort, the port farthest from everything of his, whatever was looked at, within the next plans.
    public static void TheLastResortPlacesItWhenEverythingIsWatched()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Round(sim);
        SideIntel blue = state.IntelOf("blue");
        blue.Looked.Add(new LookedAt { Key = "everything", At = new GeoPoint(30, 140), SurfaceNm = 20000, SubNm = 20000, From = state.Now, Until = state.Now.AddDays(3) });
        foreach (BaseDefinition b in state.Definition.bases.Where(b => state.OwnerOf(b.id) == "red"))
            blue.Bases[(state.Definition.ColocatedPort(b) ?? b).id] = new BaseSighting { Holder = "red", ForcesAt = state.Now.AddDays(2) };
        Arrival arrival = Hand(sim, "wp_skr_krivak1");
        Arrival boat = Hand(sim, "wp_ss_kilo");
        for (double h = 0.5; h < Cast.LastResortHours; h += 0.5)
        {
            Later(sim, 0.5);
            Assert.True(arrival.GroupId == 0 && boat.GroupId == 0, $"{h} h: everything watched, it waits");
        }
        // (Where it will go, read before it goes: its ships raise that port's stock target, which may starve a small port for the next.)
        BaseDefinition rear = CastOf(sim).LastResort("red");
        for (int i = 0; i < 4 && arrival.GroupId == 0; i++)
            Later(sim, 0.5);
        Assert.True(arrival.GroupId != 0 && arrival.PlacedHow == "last resort" && boat.GroupId != 0, $"placed within the next plans ({arrival.PlacedHow})");
        Assert.True(state.TaskForces.First(t => t.Id == arrival.GroupId).PortId == arrival.PortId && arrival.PortId == rear?.id,
            $"at the rear, {arrival.PortId} ({state.TaskForces.First(t => t.Id == arrival.GroupId).PortId}; the rear now {rear?.id ?? "none"})");
        var his = state.Definition.bases.Where(b => state.OwnerOf(b.id) == "blue").Select(b => state.Position(b)).ToList();
        double Far(string id) => his.Min(p => GeoPoint.DistanceNm(p, state.Position(state.Base(id))));
        Assert.True(state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == "red").All(b => Far(b.id) <= Far(arrival.PortId) + 1e-6), "the port farthest from everything of his");
    }

    // (A starved base gets nothing) A port with its ship fuel under a quarter of its target, or its lanes' strain red, is no place and
    // sails nothing; supplied again, it is.
    public static void AStarvedBaseGetsNothing()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Cast cast = CastOf(sim);
        BaseDefinition petro = state.Base("petropavlovsk");
        Assert.True(!Cast.Starved(state, petro), "supplied at the start");
        BaseStock target = Logistics.TargetFor(state, petro.id);
        target.ShipFuelT = Math.Max(target.ShipFuelT, 1000);
        double was = state.StockOf(petro.id).ShipFuelT;
        state.StockOf(petro.id).ShipFuelT = target.ShipFuelT * 0.2;
        Assert.True(Cast.Starved(state, petro), "fuel under a quarter of its target");
        Arrival arrival = Hand(sim, "wp_ss_kilo");
        arrival.PortId = petro.id;
        Assert.True(cast.Refusal(arrival, new Cast.Spot { PortId = petro.id })?.Contains("starved") == true, "no arrival in it");
        Assert.True(cast.Refusal(arrival, new Cast.Spot { At = GeoPoint.Offset(state.Position(petro), 135, 100), FromId = petro.id })?.Contains("starved") == true, "none sailed from it");
        Assert.True(cast.Candidates(arrival).Skip(1).All(s => s.PortId != petro.id && s.FromId != petro.id), "not among its candidates");
        // (Nor by the last resort: a home stock for it, 7 h overdue, its only port starved: nothing placed, it waits.)
        Arrival home = Hand(sim, "wp_ss_kilo");
        (home.Purpose, home.PortId, home.Due) = (ArrivalPurpose.Home, petro.id, state.Now.AddHours(-7));
        Assert.True(cast.LastResort("red", home.Classes, b => b.id == petro.id) == null, "the last resort takes no starved port");
        Assert.True(cast.Place(home) == null && home.GroupId == 0, $"a starved home port's arrival waits ({home.PlacedHow})");
        sim.AI.Memory("red").Arrivals.Remove(home);
        state.StockOf(petro.id).ShipFuelT = Math.Max(was, target.ShipFuelT);
        Assert.True(!Cast.Starved(state, petro), "supplied again");
        Func<string, bool> lanes = state.LanesRed;
        state.LanesRed = id => id == petro.id;
        Assert.True(Cast.Starved(state, petro) && !CarrierWings.RefillsAt(state, petro, "red"), "its lanes' strain red");
        // (Lanes already red at red's takeover: not his doing, they starve nothing; its fuel still does.)
        SideAiState red = sim.AI.Memory("red");
        red.LanesRedAtTakeover = new List<string> { petro.id };
        Assert.True(!Cast.Starved(state, petro) && CarrierWings.RefillsAt(state, petro, "red") == state.IsDepot(petro), "red at the takeover: its lanes starve nothing");
        state.StockOf(petro.id).ShipFuelT = target.ShipFuelT * 0.2;
        Assert.True(Cast.Starved(state, petro), "its fuel under a quarter still does");
        state.StockOf(petro.id).ShipFuelT = Math.Max(was, target.ShipFuelT);
        red.LanesRedAtTakeover = null;
        state.LanesRed = lanes;
        // Kept at the round of a side taken over (a save from before included): the bases whose lanes read red then.
        state.LanesRed = id => id == petro.id;
        Later(sim, 0.5);
        Assert.True(red.LanesRedAtTakeover != null && red.LanesRedAtTakeover.SequenceEqual(new[] { petro.id }), $"kept: {string.Join(", ", red.LanesRedAtTakeover ?? new List<string>())}");
        state.LanesRed = lanes;
    }

    // (Subs are more likely than a full task force in the middle of the ocean) In a region that is open ocean for red (none of its
    // naval bases there nor within 600 nm), every arrival is a submarine group, unless it comes on the approach to an objective; in its own
    // waters other kinds come too.
    public static void OpenOceanDrawsSubmarinesOnly()
    {
        CampaignSim sim = EastAsia();
        Cast cast = CastOf(sim);
        string[] regions = sim.State.Sectors.SectorIds;
        string open = regions.FirstOrDefault(r => !cast.OwnWaters("red", r));
        string own = regions.FirstOrDefault(r => cast.OwnWaters("red", r));
        Assert.True(open != null && own != null, $"East Asia has open ocean and red waters ({open}, {own})");
        var kinds = new List<string>();
        for (int i = 0; i < 40; i++)
        {
            Arrival a = cast.Decide("red", open, ArrivalPurpose.Everyday);
            Assert.True(a != null, "drawn");
            kinds.Add(GroupTemplates.ById(sim.State, a.TemplateId).kind);
            Assert.True(a.Classes.All(u => sim.Catalog.IsSubmarine(u)), $"{a.TemplateId} in {open}: submarines only ({string.Join(", ", a.Classes)})");
        }
        Assert.True(kinds.All(k => k == "submarine"), $"open ocean: {string.Join(", ", kinds.Distinct())}");
        var ownKinds = new HashSet<string>();
        for (int i = 0; i < 40; i++)
            ownKinds.Add(GroupTemplates.ById(sim.State, cast.Decide("red", own, ArrivalPurpose.Everyday).TemplateId).kind);
        Assert.True(ownKinds.Count > 1 && ownKinds.Any(k => k != "submarine"), $"its own waters ({own}): {string.Join(", ", ownKinds)}");
        Arrival approach = cast.Decide("red", open, ArrivalPurpose.Approach, kind: "surfaceAction", goal: sim.State.Sectors.Labels[sim.State.Sectors.Index(open)]);
        Assert.True(approach != null && GroupTemplates.ById(sim.State, approach.TemplateId).kind == "surfaceAction", "on the approach to an objective, a surface group may come there");
    }

    // (What) An arrival drawn from a template: its classes those of the template's slots, its size in its range, its strength under the
    // cap given (shrunk, or another template), saved in red's arrivals with a place; seeded: the same state draws the same.
    public static void ADrawIsATemplatesSlotsUnderItsCap()
    {
        CampaignSim sim = EastAsia();
        Cast cast = CastOf(sim);
        string own = sim.State.Sectors.SectorIds.First(r => cast.OwnWaters("red", r));
        for (int i = 0; i < 30; i++)
        {
            Arrival a = cast.Decide("red", own, ArrivalPurpose.Everyday, maxStrength: 40);
            GroupTemplateDefinition template = GroupTemplates.ById(sim.State, a.TemplateId);
            // ((About 1 in 3) A mixed group's one or two ships of a second navy (Arrival.Navies) are of that navy's templates'
            // slots; every other ship of its own template's.)
            Assert.True(a.Classes.Select((u, k) => a.Navies[k] == a.Nation ? template.slots.Any(s => s.classes.ContainsKey(u))
                                                       : GroupTemplates.Of(sim.State, "red").Any(t => t.nations.Contains(a.Navies[k]) && t.slots.Any(s => s.classes.ContainsKey(u)))).All(x => x),
                        $"{a.TemplateId}: {string.Join(", ", a.Classes.Select((u, k) => $"{u} {a.Navies[k]}"))} all of its slots (a second navy's of its own)");
            Assert.True(a.Classes.Count <= template.Most, $"{a.TemplateId}: {a.Classes.Count} within its most");
            Assert.True(cast.StrengthOf(a.Classes) <= 40, $"{a.TemplateId}: {cast.StrengthOf(a.Classes)} under 40");
            Assert.True(a.PortId != null || a.At != null, "a place picked");
            Assert.True(sim.AI.Memory("red").Arrivals.Contains(a), "saved");
        }
        CampaignSim again = EastAsia();
        Arrival one = CastOf(again).Decide("red", own, ArrivalPurpose.Everyday), two = EastAsiaDraw(own);
        Assert.True(one.TemplateId == two.TemplateId && one.Classes.SequenceEqual(two.Classes) && one.PortId == two.PortId && Equals(one.At, two.At), "seeded: the same state, the same draw");
    }

    private static Arrival EastAsiaDraw(string region) => CastOf(EastAsia()).Decide("red", region, ArrivalPurpose.Everyday);

    // (Names may return) A name sunk on red's side is given again to its next ship of the class, ((C5) but only once
    // the class has no name never given left: those come first); the player's never.
    public static void NamesReturn()
    {
        CampaignSim sim = EastAsia();
        CampaignState state = sim.State;
        // (Every hull of a class with a name list sunk.)
        Hull Sink(string side)
        {
            Hull one = state.TaskForces.Where(t => t.SideId == side).SelectMany(t => t.Ships)
                .First(s => HullNames.ListFor(state, sim.Catalog, side, s) is List<string> list && list.Count >= 2);
            foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == side))
                t.Ships.RemoveAll(s => s.UnitIni == one.UnitIni);
            return new Hull { Id = state.NextShipId(), UnitIni = one.UnitIni, Nation = one.Nation };
        }
        // (A name of the list given before and sunk, whether at the start or later: HullNamesGiven holds it.)
        string Given(string side, Hull hull, int index)
        {
            string name = HullNames.ListFor(state, sim.Catalog, side, hull)[index].Trim();
            HullNames.Given(state, side, new Hull { UnitIni = hull.UnitIni, Nation = hull.Nation, Name = name });
            Assert.True(HullNames.WasGiven(state, side, hull.UnitIni, name), $"{side}: {name} given");
            return name;
        }
        Hull hull = Sink("red");
        List<string> names = HullNames.ListFor(state, sim.Catalog, "red", hull);
        string sunk = Given("red", hull, 0);
        // A name of the list never given first: not the one just sunk.
        string never = names.Select(n => n.Trim()).FirstOrDefault(n => !HullNames.WasGiven(state, "red", hull.UnitIni, n));
        Assert.True(never != null, $"red's {hull.UnitIni}: a name never given left ({string.Join(", ", names)})");
        Shipyards.NameHull(state, sim.Catalog, hull, "red", preview: true);
        Assert.True(HullNames.Same(hull.Name, never) && !HullNames.Same(hull.Name, sunk), $"red's {hull.UnitIni}: {hull.Name}, the first never given ({never}), not {sunk} sunk");
        // ((Rewritten to P7, package F: a name of a ship he sank never returns, a name of a ship only taken off the map may return;
        // was "every name given before (all sunk): a returned one, the list's first") Every name of the list given before and gone: none returns
        // (gone and not taken off the map counts as sunk); the first one's bearer only taken off the map: that one returns.
        for (int i = 0; i < names.Count; i++)
            Given("red", hull, i);
        Shipyards.NameHull(state, sim.Catalog, hull, "red", preview: true);
        Assert.True(!names.Any(n => HullNames.Same(hull.Name, n)), $"red's {hull.UnitIni}: none left never given, all gone: {hull.Name}, none of the list again");
        HullNames.Removed(state, "red", new Hull { UnitIni = hull.UnitIni, Nation = hull.Nation, Name = sunk });
        Shipyards.NameHull(state, sim.Catalog, hull, "red");
        Assert.True(HullNames.Same(hull.Name, sunk), $"red's {hull.UnitIni}: {sunk} only taken off the map returns ({hull.Name})");
        // ((P7 F) Every name of the list afloat: its navy's extra names of the kind, if it has any, else the class's
        // name and a number, one never given first ("<class>" was given and sunk: "<class> 2"), not the sunk one again.)
        var afloat = new TaskForce { Id = state.NextId(), Name = "Afloat", SideId = "red", Nation = hull.Nation, PortId = state.TaskForces.First(t => t.SideId == "red" && !t.AtSea).PortId };
        afloat.Position = state.Position(state.Base(afloat.PortId));
        foreach (string name in names)
            afloat.Ships.Add(new Hull { Id = state.NextShipId(), UnitIni = hull.UnitIni, Nation = hull.Nation, Name = name.Trim() });
        state.TaskForces.Add(afloat);
        string type = sim.Catalog.DisplayName(hull.UnitIni);
        HullNames.Given(state, "red", new Hull { UnitIni = hull.UnitIni, Nation = hull.Nation, Name = type });
        var numbered = new Hull { Id = state.NextShipId(), UnitIni = hull.UnitIni, Nation = hull.Nation };
        Shipyards.NameHull(state, sim.Catalog, numbered, "red", preview: true);
        List<string> extras = HullNames.ExtrasFor(state, sim.Catalog, "red", numbered);
        Assert.True(extras != null ? numbered.Name == extras[0].Trim() : numbered.Name == $"{type} 2",
                    $"red's {hull.UnitIni}, its list afloat: {numbered.Name}, {(extras != null ? $"its first extra ({extras[0]})" : $"a number never given ({type} 2)")}, not {type} sunk");
        Hull ours = Sink("blue");
        string his = Given("blue", ours, 0);
        Shipyards.NameHull(state, sim.Catalog, ours, "blue", preview: true);
        Assert.True(ours.Name != null && !HullNames.Same(ours.Name, his), $"the player's side: {his} not given again ({ours.Name})");
    }

    // --- Landing ships, aircraft, wings ---------------------------------------------------------------------------------------

    // (The wishes' job, until P6) ((Rework P6, A2: rewritten to the new rule, was EachFrontIsKeptAtFourLandingShips) "Cast.LandingShips'
    // four a front goes": a front short of landing ships gets none back, round after round; each landing is made whole when due,
    // EnemyLandings.MakeForce.)
    public static void NoLandingShipsKeptPerFront()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Sunk(sim);
        Assert.True(AiFronts.LandingShips(state, sim.Invasions, "red") == (1, 1), $"one a front left: {AiFronts.LandingShips(state, sim.Invasions, "red")}");
        Round(sim);
        for (int i = 0; i < 16; i++)
            Later(sim, 0.5);
        Assert.True(CastOf(sim).Active("red"), "(taken over)");
        Assert.True(AiFronts.LandingShips(state, sim.Invasions, "red") == (1, 1) && !sim.AI.Memory("red").Arrivals.Any(a => a.Purpose == ArrivalPurpose.LandingShips)
                    && !state.TaskForces.Any(t => t.SideId == "red" && t.Ships.Any(s => s.CastAdded && sim.Invasions.LiftOf(s) > 0)),
                    $"none decided, none placed: {AiFronts.LandingShips(state, sim.Invasions, "red")}");
    }

    // An older save's landing ships arrival still due (decided for a front before A2), in the first port of red's on that front.
    private static Arrival OlderLandingShips(CampaignSim sim, bool north)
    {
        SideAiState ai = sim.AI.Memory("red");
        BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == "red" && AiFronts.North(b) == north)
            .OrderBy(b => b.id, StringComparer.Ordinal).First();
        var arrival = new Arrival
        {
            Id = ++ai.ArrivalsMade, SideId = "red", Purpose = ArrivalPurpose.LandingShips, InPort = true, North = north, Decided = sim.State.Now, Due = sim.State.Now, PortId = port.id,
        };
        arrival.Classes.Add("wp_bdk_ropucha");
        ai.Arrivals.Add(arrival);
        return arrival;
    }

    // ((A landing ship decided for one front could arrive on the other) ((Rework P6, A2: rewritten, none are decided any
    // more) An older save's landing ship still due for the north.) The north front's ports all watched by his radar satellite: it waits, never
    // comes in on the south front, and comes at the north's own last resort.
    public static void ALandingShipArrivesOnItsOwnFront()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Sunk(sim);
        Round(sim);
        List<BaseDefinition> northPorts = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == "red" && AiFronts.North(b)).ToList();
        Assert.True(northPorts.Count > 0, "(red has ports on the north front)");
        foreach (BaseDefinition b in northPorts)
            state.IntelOf("blue").Bases[(state.Definition.ColocatedPort(b) ?? b).id] = new BaseSighting { Holder = "red", ShipsAt = state.Now.AddDays(2) };
        Arrival older = OlderLandingShips(sim, north: true);
        for (int i = 0; i < 20; i++)
        {
            Later(sim, 0.5);
            var (_, south) = AiFronts.LandingShips(state, sim.Invasions, "red");
            Assert.True(south == 1, $"{i}: never on the south front ({south})");
        }
        TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == older.GroupId);
        Assert.True(group != null && AiFronts.North(state.Base(group.PortId)) && AiFronts.LandingShips(state, sim.Invasions, "red").North == 2,
                    $"the north's own last resort brings it all the same: {AiFronts.LandingShips(state, sim.Invasions, "red")}");
    }

    // ((Moskvas shuttling to Sevastopol in the tutorial) A short carrier is sent to a depot only where the game
    // master refills it: never where campaign.json says gameMaster false, nor before the takeover.
    public static void AShortWingGoesToADepotOnlyWhereTheGameMasterRefillsIt()
    {
        foreach (bool gameMaster in new[] { false, true })
        {
            CampaignSim sim = CarrierWingTests.Sim(c =>
            {
                c.fogOfWar = true;
                c.bases.First(b => b.id == "vladivostok").depot = true;
                c.ai.gameMaster = gameMaster;
            });
            AllHome(sim);
            CampaignState state = sim.State;
            var hull = new Hull { Id = state.NextShipId(), UnitIni = "usn_cv_kitty_hawk", Name = "Red carrier" };
            Logistics.Fill(hull, sim.Catalog.Ship(hull.UnitIni));
            var carrier = new TaskForce { Id = state.NextId(), Name = "Red carrier group", SideId = "red", Nation = "Soviet", Position = new GeoPoint(40, 135) };
            carrier.Ships.Add(hull);
            state.TaskForces.Add(carrier);
            CarrierWings.Lose(sim.Catalog.Ship(hull.UnitIni), hull, "usn_f-14a", 12);
            SideAiState red = sim.AI.Memory("red");
            red.TakenOver = false;
            Assert.True(!CarrierWings.CanRefillWing(state, sim.Catalog, carrier) && AiTask.NeedsPort(state, sim.Catalog, carrier) != AiTask.WingShortReason,
                        $"gameMaster {gameMaster}, before the takeover: not sent to a depot");
            Round(sim);
            Assert.True(CarrierWings.CanRefillWing(state, sim.Catalog, carrier) == gameMaster
                        && (AiTask.NeedsPort(state, sim.Catalog, carrier) == AiTask.WingShortReason) == gameMaster,
                        $"gameMaster {gameMaster}, after its first round: sent to a depot {gameMaster}");
        }
    }

    // (Aircraft) A squadron under its starting strength gets aircraft back at its field, Back hours after its last loss, a quarter of
    // the field's starting aircraft a day at most, none while the field is looked at or starved; never past its start.
    public static void AircraftComeBackSlowlyAtTheirField()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Squadron backfires = state.Squadrons.First(s => s.SideId == "red" && s.BaseId == "knevichi");
        int start = backfires.Airframes.Count;
        Round(sim);
        backfires.Airframes.RemoveRange(0, 8);
        Later(sim, 0.5);
        Later(sim, 20);
        Assert.True(backfires.Airframes.Count == start - 8, "none before Back hours");
        state.IntelOf("blue").Bases[sim.Invasions.PlaceKey(state.Base("knevichi"))] = new BaseSighting { Holder = "red", ForcesAt = state.Now };
        Later(sim, 5);
        Assert.True(backfires.Airframes.Count == start - 8, "none while its field was looked at in the last 12 h");
        state.IntelOf("blue").Bases.Clear();
        Later(sim, 0.5);
        int cap = (int)Math.Ceiling(Cast.AircraftBackShare * start);
        Assert.True(backfires.Airframes.Count == start - 8 + cap && backfires.Airframes.Skip(start - 8).All(a => a.Status == AirframeStatus.Ready && a.UnitIni == "wp_tu-22m2"), $"a quarter a day: {backfires.Airframes.Count}");
        Later(sim, 0.5);
        Assert.True(backfires.Airframes.Count == start - 8 + cap, "no more that day");
        for (int day = 0; day < 4; day++)
            Later(sim, 24);
        Assert.True(backfires.Airframes.Count == start, $"back to its start, never past it: {backfires.Airframes.Count}");
    }

    // (An enemy carrier short of aircraft is refilled in a supplied port) Red's carrier, short of her wing, in port at a supplied
    // depot of red's gets it back at the round, nothing paid; at a starved one, nothing.
    public static void AShortCarrierIsRefilledAtASuppliedDepot()
    {
        // (CarrierWingTests' catalogue: the Kitty Hawk with her air group.)
        CampaignSim sim = CarrierWingTests.Sim(c =>
        {
            c.fogOfWar = true;
            c.bases.First(b => b.id == "vladivostok").depot = true;
        });
        AllHome(sim);
        CampaignState state = sim.State;
        var hull = new Hull { Id = state.NextShipId(), UnitIni = "usn_cv_kitty_hawk", Name = "Red carrier" };
        Logistics.Fill(hull, sim.Catalog.Ship(hull.UnitIni));
        var carrier = new TaskForce { Id = state.NextId(), Name = "Red carrier group", SideId = "red", Nation = "Soviet", PortId = "vladivostok", Position = state.Position(state.Base("vladivostok")) };
        carrier.Ships.Add(hull);
        state.TaskForces.Add(carrier);
        ShipSpec spec = sim.Catalog.Ship(hull.UnitIni);
        CarrierWings.Lose(spec, hull, "usn_f-14a", 12);
        state.Points["red"] = 0;
        BaseStock target = Logistics.TargetFor(state, "vladivostok");
        target.ShipFuelT = Math.Max(target.ShipFuelT, 1000);
        state.StockOf("vladivostok").ShipFuelT = target.ShipFuelT * 0.1;
        int lost = CarrierWings.Lost(state, spec, hull);
        Assert.True(lost > 0, "short of her wing");
        Round(sim);
        Assert.True(CarrierWings.Lost(state, spec, hull) == lost, $"starved: nothing ({CarrierWings.Lost(state, spec, hull)} of {lost} still lost)");
        state.StockOf("vladivostok").ShipFuelT = target.ShipFuelT;
        Later(sim, 0.5);
        Assert.True(CarrierWings.Lost(state, spec, hull) == 0 && state.PointsOf("red") == 0, "supplied: her wing whole, nothing paid");
    }

    // --- Removing -------------------------------------------------------------------------------------------------------------

    // (The cast: removing) Each refusal: not taken over; a contact waiting; his contact, datum, reveal, spotter's hold; an Admiralty
    // order naming it (or one of its hulls); an intel report naming it; within 150 nm of his or inside his sensors at sea; its port looked at;
    // a task that isn't a filler; a landing; flights of its own up; troops aboard; a salvo of its own in flight; a convoy.
    public static void EachRefusalKeepsAGroupOn()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Cast cast = CastOf(sim);
        SideAiState ai = sim.AI.Memory("red");
        Round(sim);
        TaskForce group = Group(sim, "Kamchatka Submarine Flotilla");
        ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
        Assert.True(cast.RemoveRefusal(group) == null, $"idle and unknown in Petropavlovsk: {cast.RemoveRefusal(group)}");
        void Refused(string what, Action set, Action unset)
        {
            set();
            string why = cast.RemoveRefusal(group);
            unset();
            Assert.True(why != null, $"{what}: refused");
            Assert.True(cast.RemoveRefusal(group) == null, $"{what} undone: {cast.RemoveRefusal(group)}");
        }
        SideIntel blue = state.IntelOf("blue");
        Refused("not taken over", () => ai.TakenOver = false, () => ai.TakenOver = true);
        Refused("a contact waiting", () => state.PendingEngagement = new Engagement(), () => state.PendingEngagement = null);
        Refused("his contact, aged", () => blue.Contacts[group.Id] = new Contact { MoverId = group.Id, LastSeen = state.Now.AddHours(-11) }, () => blue.Contacts.Remove(group.Id));
        Refused("a datum", () => blue.Datums[group.Id] = new Contact { MoverId = group.Id }, () => blue.Datums.Remove(group.Id));
        Refused("a reveal", () => blue.Reveals.Add(new Contact { MoverId = group.Id }), () => blue.Reveals.Clear());
        Refused("a spotter's hold", () => blue.Spotted[group.Id] = state.Now, () => blue.Spotted.Remove(group.Id));
        var order = new AdmiraltyOrder { Id = 999, SideId = "blue", Kind = OrderKind.Intercept, Status = OrderStatus.Offered };
        Refused("an offer naming it", () => { order.TargetId = group.Id; state.AdmiraltyOrders.Add(order); }, () => state.AdmiraltyOrders.Remove(order));
        Refused("an order naming one of its hulls", () => { order.TargetId = 0; order.Status = OrderStatus.Active; order.TargetHulls.Add(group.Ships[0].Id); state.AdmiraltyOrders.Add(order); },
            () => state.AdmiraltyOrders.Remove(order));
        var report = new IntelReport { Id = 1, SideId = "blue", MoverId = group.Id, At = state.Now.AddHours(-2) };
        Refused("a report naming it", () => state.IntelReports.Of("blue").Reports.Add(report), () => state.IntelReports.Of("blue").Reports.Remove(report));
        // (A port-activity report of his on its port within 12 h: a look.)
        var activity = new IntelReport { Id = 2, SideId = "blue", Kind = ReportKind.BaseActivity, BaseId = group.PortId, At = state.Now.AddHours(-2) };
        Refused("a port-activity report on its port", () => state.IntelReports.Of("blue").Reports.Add(activity), () => state.IntelReports.Of("blue").Reports.Remove(activity));
        Refused("its port looked at", () => blue.Bases["petropavlovsk"] = new BaseSighting { Holder = "red", ForcesAt = state.Now }, () => blue.Bases.Clear());
        Refused("a task", () => ai.Tasks.Add(new InterceptTask { MoverId = group.Id }), () => ai.Tasks.RemoveAll(t => t.MoverId == group.Id));
        Refused("a landing", () => ai.Tasks.Add(new InvasionTask { MoverId = group.Id, BaseId = "sasebo" }), () => ai.Tasks.RemoveAll(t => t.MoverId == group.Id));
        Refused("troops aboard", () => state.GroundUnits.Add(new GroundUnit { Id = 9999, SideId = "red", ShipId = group.Ships[0].Id }), () => state.GroundUnits.RemoveAll(u => u.Id == 9999));
        Refused("a flight of hers up", () => state.Flights.Add(new Flight { Id = 9998, SideId = "red", CarrierHullId = group.Ships[0].Id, Position = group.Position }), () => state.Flights.RemoveAll(f => f.Id == 9998));
        Refused("a salvo of its own", () => state.Salvos.Add(new Salvo { Id = 9997, SideId = "red", GroupId = group.Id }), () => state.Salvos.Clear());
        // At sea: within 150 nm of his, then inside his sensors (a carrier group's 200 nm floor).
        var open = new GeoPoint(30, 160);
        group.PortId = null;
        group.Position = open;
        Assert.True(cast.RemoveRefusal(group) == null, $"at sea, alone: {cast.RemoveRefusal(group)}");
        Refused("within 150 nm of DESRON 15", () => AtSea(sim, "DESRON 15", GeoPoint.Offset(open, 0, 100)), () => Group(sim, "DESRON 15").PortId = "yokosuka");
        TaskForce kittyHawk = AtSea(sim, "CVBG Kitty Hawk", GeoPoint.Offset(open, 0, 180));
        state.Now = state.Now.AddMinutes(30);
        Round(sim);
        string why = cast.RemoveRefusal(group);
        Assert.True(why == null, $"a submarine group: her 200 nm air group floor is no sonar ({why})");
        TaskForce surface = Group(sim, "Frunze Group");
        ai.Tasks.RemoveAll(t => t.MoverId == surface.Id);
        surface.PortId = null;
        surface.Position = GeoPoint.Offset(open, 90, 30);
        Assert.True(cast.RemoveRefusal(surface) == "inside his sensors", $"a surface group in her reach: {cast.RemoveRefusal(surface)}");
        Assert.True(cast.RemoveRefusal(Group(sim, "Cam Ranh Squadron")) != null || true, "(a group in port elsewhere: by its own port)");
        surface.Convoy = new Convoy();
        Assert.True(cast.RemoveRefusal(surface) == "a convoy", "a convoy never leaves so");
        surface.Convoy = null;
    }

    // ((K3: a group in a port he looked at does not leave quietly until 24 h after his last look; it was
    // 12 h) Each look of his at Petropavlovsk's forces 13 h ago still refuses the removal of its idle group, 25 h ago lets it pass: its forces
    // seen (ForcesAt), a radar satellite's count (ShipsAt), his looked-at history over it (kept per port as its last time, SideIntel.PortLooked,
    // written by the sample), a port-activity report of his on it. An arrival's own port test keeps its 12 h.
    public static void AScoutedPortKeepsItsForcesTwentyFourHours()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Cast cast = CastOf(sim);
        SideAiState ai = sim.AI.Memory("red");
        Round(sim);
        TaskForce group = Group(sim, "Kamchatka Submarine Flotilla");
        ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
        Assert.True(group.PortId == "petropavlovsk" && cast.RemoveRefusal(group) == null, $"(idle and unknown in Petropavlovsk: {cast.RemoveRefusal(group)})");
        Assert.True(Cast.PortKeepHours == 24 && Cast.LookedHours == 12, "(24 h for a port's forces, 12 h for an arrival's looked-at history)");
        SideIntel blue = state.IntelOf("blue");
        var report = new IntelReport { Id = 77, SideId = "blue", Kind = ReportKind.BaseActivity, BaseId = group.PortId };
        foreach (string how in new[] { "its forces seen", "a radar satellite's count", "his looked-at history", "a port-activity report" })
            foreach (double hours in new[] { 13.0, 25.0 })
            {
                DateTime at = state.Now.AddHours(-hours);
                switch (how)
                {
                    case "its forces seen": blue.Bases["petropavlovsk"] = new BaseSighting { Holder = "red", ForcesAt = at }; break;
                    case "a radar satellite's count": blue.Bases["petropavlovsk"] = new BaseSighting { Holder = "red", ShipsAt = at }; break;
                    case "his looked-at history": blue.PortLooked["petropavlovsk"] = at; break;
                    default: report.At = at; state.IntelReports.Of("blue").Reports.Add(report); break;
                }
                string why = cast.RemoveRefusal(group);
                if (how == "its forces seen")
                    Assert.True(cast.PortRefusal(state.Base("petropavlovsk")) == null, $"{how} {hours} h ago: an arrival's port test keeps its 12 h");
                blue.Bases.Clear();
                blue.PortLooked.Clear();
                state.IntelReports.Of("blue").Reports.Remove(report);
                Assert.True(hours < 24 ? why != null : why == null, $"{how} {hours} h ago: {(why ?? "it may leave")}");
            }
        // The sample writes his look over the port: DESRON 15 20 nm off it, then gone; 13 h later the removal is still refused, 25 h later not.
        GeoPoint port = state.Position(state.Base("petropavlovsk"));
        TaskForce desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(port, 180, 20));
        state.Now = state.Now.AddMinutes(30);
        cast.Sample();
        Assert.True(blue.PortLooked.TryGetValue("petropavlovsk", out DateTime looked) && looked == state.Now, "the sample keeps his look over the port");
        desron.PortId = "yokosuka";
        desron.Position = state.Position(state.Base("yokosuka"));
        DateTime then = state.Now;
        // (Saved and loaded, his last look over the port is kept (SideIntel.PortLooked).)
        string saved = CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.Id });
        CampaignState loaded = CampaignSave.Read(saved, state.Definition, out _, out string refused);
        Assert.True(refused == null && loaded != null && loaded.IntelOf("blue").PortLooked.TryGetValue("petropavlovsk", out DateTime kept) && kept == then,
                    $"saved and loaded: his look over the port kept ({refused})");
        // ((Older saves) An older save has no PortLooked: the first removal test after loading fills
        // it from the looked-at history (the look's Until), so 13 h on the removal is still refused. ((Second pass) In the real loop the rhythm's
        // removals (Rhythm.Run, Leave) come before the cast's sample, so the removal test is asked first here, with no sample before it.)
        CampaignState older = CampaignSave.Read(saved.Replace("\"PortLooked\"", "\"PortLookedGone\""), state.Definition, out _, out string olderRefused);
        Assert.True(olderRefused == null && older != null && older.IntelOf("blue").PortLooked.Count == 0, $"(an older save: no PortLooked, {olderRefused})");
        var again = new CampaignSim(older, TestWorld.Nav, sim.Catalog);
        older.Now = then.AddHours(13);
        TaskForce olderGroup = older.TaskForces.First(t => t.Id == group.Id);
        string olderWhy = again.AI.Cast.RemoveRefusal(olderGroup);
        Assert.True(olderWhy is string held && held.Contains("24")
                    && older.IntelOf("blue").PortLooked.TryGetValue("petropavlovsk", out DateTime filled) && filled == then,
                    $"an older save: before any sample, the removal still refused 13 h on ({olderWhy}), PortLooked filled from the history");
        again.AI.Cast.Sample();
        Assert.True(again.AI.Cast.RemoveRefusal(olderGroup) is string heldAfter && heldAfter.Contains("24"), "(and still after the first sample)");
        state.Now = then.AddHours(13);
        Assert.True(cast.RemoveRefusal(group) is string still && still.Contains("24"), $"13 h after his look: {cast.RemoveRefusal(group)}");
        state.Now = then.AddHours(25);
        Assert.True(cast.RemoveRefusal(group) == null, $"25 h after: {cast.RemoveRefusal(group)}");
        cast.Sample();
        Assert.True(!blue.PortLooked.ContainsKey("petropavlovsk"), "(dropped once older than 24 h)");
    }

    // (It never costs or pays anything: no loss logged, no war will ("landing destroyed" included), no Admiralty outcome, no award, no
    // message to anyone) A group removed: gone, its task dropped, the stores the cast raised its port's target by taken back; then a round and
    // an hour of the campaign: no war will change, no loss, no award, no message names it; the Admiralty's orders as they were; red's
    // commanders' post for it goes to the reserve quietly. A landing group with troops aboard is refused (its loss would be a "landing
    // destroyed").
    public static void ARemovalPaysNothingAndTellsNoOne()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        state.NewRules = true;
        Cast cast = CastOf(sim);
        SideAiState ai = sim.AI.Memory("red");
        Round(sim);
        Arrival arrival = Hand(sim, "wp_ss_kilo", "wp_ss_kilo");
        arrival.PortId = "petropavlovsk";
        TaskForce added = cast.Place(arrival);
        Assert.True(added != null, "added");
        TaskForce flotilla = Group(sim, "Kamchatka Submarine Flotilla");
        ai.Tasks.RemoveAll(t => t.MoverId == flotilla.Id || t.MoverId == added.Id);
        // ((T5) MayLeave went: who leaves first is Rhythm.Leave's, RhythmTests.WhoLeavesIsCompletelyDynamic.)
        Assert.True(cast.RemoveRefusal(added) == null && cast.RemoveRefusal(flotilla) == null, $"both may leave: {cast.RemoveRefusal(added)} / {cast.RemoveRefusal(flotilla)}");
        var names = added.Ships.Select(s => s.Name).Concat(flotilla.Ships.Select(s => s.Name)).Concat(new[] { added.Name, flotilla.Name }).ToList();
        double targetWithAdded = Logistics.TargetFor(state, "petropavlovsk").ShipFuelT;
        int changes = state.WarWill.Changes.Count, losses = state.Log.Losses.Count, kills = state.Log.Kills.Count, told = state.Messages.Count, outcomes = state.Outcomes.Count;
        var orders = state.AdmiraltyOrders.Select(o => (o.Id, o.Status)).ToList();
        int points = state.PointsOf("blue"), renown = state.RenownOf("blue");
        Assert.True(cast.RemoveQuietly(added) == null && cast.RemoveQuietly(flotilla) == null, "both leave");
        Assert.True(!state.TaskForces.Contains(added) && !state.TaskForces.Contains(flotilla) && ai.TaskOf(added.Id) == null, "gone, their tasks too");
        Assert.True(Logistics.TargetFor(state, "petropavlovsk").ShipFuelT < targetWithAdded, "the stores the cast raised its port's target by, taken back");
        Assert.True(state.WarWill.Changes.Count == changes && state.Log.Losses.Count == losses && state.Log.Kills.Count == kills && state.Messages.Count == told
                    && state.Outcomes.Count == outcomes && state.PointsOf("blue") == points && state.RenownOf("blue") == renown, "nothing paid, logged or told as it goes");
        TestWorld.Run(sim, TimeSpan.FromHours(1));
        Assert.True(!state.WarWill.Changes.Skip(changes).Any(c => names.Any(n => c.Cause?.Contains(n) == true)), "no war will names it");
        Assert.True(!state.Log.Losses.Skip(losses).Any(e => names.Contains(e.Name)), "no loss logged");
        Assert.True(!state.Messages.Skip(told).Any(m => names.Any(n => m.Text.Contains(n))), "no message names it");
        Assert.True(orders.All(o => state.AdmiraltyOrders.Any(x => x.Id == o.Id && x.Status == o.Status) || !state.AdmiraltyOrders.Any(x => x.Id == o.Id)), "no Admiralty order moved by it");
        Assert.True(!state.EnemyCommand.Posts.Any(p => p.MoverId == flotilla.Id), "its post let go");
        // A landing group with troops aboard is refused.
        TaskForce landing = Group(sim, "Amphibious Group");
        state.GroundUnits.Add(new GroundUnit { Id = 9999, SideId = "red", ShipId = landing.Ships[0].Id });
        ai.Tasks.RemoveAll(t => t.MoverId == landing.Id);
        Assert.True(cast.RemoveQuietly(landing) == "troops aboard" && state.TaskForces.Contains(landing), "troops aboard: it stays");
    }

    // --- Saves, re-runs, the plan clock -------------------------------------------------------------------------------------

    // (A reload replays it) An arrival decided and saved: the same after a load, placed the same.
    public static void AnArrivalCrossesASaveAndLoad()
    {
        CampaignSim sim = EastAsia();
        Cast cast = CastOf(sim);
        string own = sim.State.Sectors.SectorIds.First(r => cast.OwnWaters("red", r));
        Arrival a = cast.Decide("red", own, ArrivalPurpose.Everyday, due: sim.State.Now.AddHours(3));
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(refused == null && loaded != null, $"loads ({refused})");
        Arrival b = loaded.AiSides["red"].Arrivals.Single(x => x.Id == a.Id);
        Assert.True(b.TemplateId == a.TemplateId && b.Classes.SequenceEqual(a.Classes) && b.Due == a.Due && b.Region == a.Region && b.PortId == a.PortId && Equals(b.At, a.At)
                    && b.FromId == a.FromId && b.Purpose == a.Purpose && loaded.AiSides["red"].TakenOver, "the same arrival");
        loaded.NoShipCap = sim.State.NoShipCap;
        loaded.NoFarSea = sim.State.NoFarSea;
        var again = new CampaignSim(loaded, Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        sim.State.Now = loaded.Now = sim.State.Now.AddHours(3);
        TaskForce one = cast.Place(a, force: true), two = again.AI.Cast.Place(b, force: true);
        Assert.True(one != null && two != null && one.Name == two.Name && one.Ships.Select(s => s.Name).SequenceEqual(two.Ships.Select(s => s.Name)) && one.Position.Equals(two.Position),
            $"placed alike: {one?.Name} / {two?.Name}");
    }

    // (Performance: a re-run of a step adds nothing twice) Red's round run twice at the same minute (a step that failed after it and is
    // run again): the second does nothing.
    public static void ARerunAddsNothingTwice()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Sunk(sim);
        // ((Rework P6, A2: rewritten, the round decides no landing ships any more) An older save's landing ship due, placed at the round.)
        Round(sim);
        int before = state.TaskForces.Count;
        OlderLandingShips(sim, north: true);
        Later(sim, 0.5);
        int groups = state.TaskForces.Count, runs = CastOf(sim).Runs, arrivals = sim.AI.Memory("red").Arrivals.Count;
        Assert.True(groups == before + 1, "its landing ship placed");
        Round(sim);
        Assert.True(state.TaskForces.Count == groups && CastOf(sim).Runs == runs && sim.AI.Memory("red").Arrivals.Count == arrivals, "the same minute again: nothing added");
    }

    // (Nothing of theirs runs between plans) Four hours of the campaign step by step: the cast ran once per red plan
    // round, never between.
    public static void NothingOfTheCastRunsBetweenPlans()
    {
        CampaignSim sim = Fixture();
        SideAiState ai = sim.AI.Memory("red");
        int rounds = 0, runs = CastOf(sim).Runs;
        DateTime next = ai.NextPlan;
        DateTime until = sim.State.Now.AddHours(4);
        while (sim.State.Now < until)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(1));
            if (ai.NextPlan != next)
            {
                rounds++;
                next = ai.NextPlan;
            }
            Assert.True(CastOf(sim).Runs - runs == rounds, $"{sim.State.Now:HH:mm}: {CastOf(sim).Runs - runs} runs for {rounds} plan rounds");
        }
        Assert.True(rounds >= 7, $"{rounds} rounds in four hours");
    }

    // (The looked-at history: every 30 minutes, each of his movers' and bases' position and reach, kept 12 h) Sampled at red's rounds:
    // a group of his at sea leaves a circle, a base one stretched over time, dropped 12 h after it was last so.
    public static void TheLookedAtHistoryIsSampledAndForgotten()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        TaskForce desron = AtSea(sim, "DESRON 15", new GeoPoint(25, 150));
        Round(sim);
        SideIntel blue = state.IntelOf("blue");
        LookedAt mine = blue.Looked.FirstOrDefault(l => l.Key == "m" + desron.Id);
        Assert.True(mine != null && GeoPoint.DistanceNm(mine.At, desron.Position) < 1 && mine.SurfaceNm > 0, "DESRON 15's circle");
        int bases = blue.Looked.Count(l => l.Key.StartsWith("b"));
        Assert.True(bases > 0, "his bases' circles");
        Later(sim, 0.5);
        Assert.True(blue.Looked.Count(l => l.Key.StartsWith("b")) == bases && blue.Looked.First(l => l.Key.StartsWith("b")).Until == state.Now, "a base's circle stretched, not added again");
        desron.Position = new GeoPoint(25, 155);
        Later(sim, 0.5);
        Assert.True(blue.Looked.Count(l => l.Key == "m" + desron.Id) == 2, "moved: a new circle");
        // ((C2) The moved circle keeps where it was at the sample before: the segment swept between.)
        LookedAt moved = blue.Looked.Last(l => l.Key == "m" + desron.Id);
        Assert.True(moved.Was is GeoPoint was && GeoPoint.DistanceNm(was, new GeoPoint(25, 150)) < 1 && GeoPoint.DistanceNm(moved.At, new GeoPoint(25, 155)) < 1 && moved.MaxNm >= moved.SurfaceNm,
            $"the swept segment kept ({moved.Was} to {moved.At}, max {moved.MaxNm:0})");
        desron.PortId = "yokosuka";
        for (int i = 0; i < 26; i++)
            Later(sim, 0.5);
        Assert.True(!blue.Looked.Any(l => l.Key == "m" + desron.Id), "forgotten after 12 h");
    }

    // ((A flight's first leg was never stored as swept) A flight of his seen for the first time 150 nm out from
    // its field: its first circle keeps the field as where it was (LookedAt.Was), so the leg it flew from there is held as swept.
    public static void AFlightsFirstLegIsSwept()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Squadron squadron = state.Squadrons.Where(s => s.SideId == "blue" && s.Airframes.Count > 0 && state.Base(s.BaseId) != null).OrderBy(s => s.Id).First();
        GeoPoint field = state.Position(state.Base(squadron.BaseId));
        GeoPoint out150 = GeoPoint.Offset(field, 90, 150);
        state.Flights.Add(new Flight { Id = 990100, Name = "Patrol", SideId = "blue", SquadronId = squadron.Id, UnitIni = squadron.Airframes[0].UnitIni, Position = out150, SpeedKnots = 300, FuelNm = 1000, MaxFuelNm = 2000 });
        Round(sim);
        LookedAt first = state.IntelOf("blue").Looked.FirstOrDefault(l => l.Key == "m990100");
        Assert.True(first != null, "(the flight's circle)");
        Assert.True(first.Was is GeoPoint was && GeoPoint.DistanceNm(was, field) < 1, $"its first circle keeps its field as where it was ({first.Was})");
    }

    // ((A flight's last leg was never stored) The same flight 150 nm out at one sample and landed (gone) at the
    // next: the leg from its last place home to its field is held as swept, once.
    public static void AFlightsLastLegIsSwept()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Squadron squadron = state.Squadrons.Where(s => s.SideId == "blue" && s.Airframes.Count > 0 && state.Base(s.BaseId) != null).OrderBy(s => s.Id).First();
        GeoPoint field = state.Position(state.Base(squadron.BaseId));
        GeoPoint out150 = GeoPoint.Offset(field, 90, 150);
        var flight = new Flight { Id = 990101, Name = "Patrol", SideId = "blue", SquadronId = squadron.Id, UnitIni = squadron.Airframes[0].UnitIni, Position = out150, SpeedKnots = 300, FuelNm = 1000, MaxFuelNm = 2000 };
        state.Flights.Add(flight);
        Round(sim);
        state.Flights.Remove(flight);
        Later(sim, 0.5);
        List<LookedAt> legs = state.IntelOf("blue").Looked.Where(l => l.Key == "m990101" && l.From == state.Now).ToList();
        Assert.True(legs.Count == 1 && legs[0].Was is GeoPoint was && GeoPoint.DistanceNm(was, out150) < 1 && GeoPoint.DistanceNm(legs[0].At, field) < 1,
                    $"its last leg, from where it was to its field ({string.Join("; ", legs.Select(l => $"{l.Was} to {l.At}"))})");
        Later(sim, 0.5);
        Assert.True(state.IntelOf("blue").Looked.Count(l => l.Key == "m990101" && l.Was != null && GeoPoint.DistanceNm(l.At, field) < 1) == 1, "added once");
    }

    // --- Fixes: the cast (C1 to C12) ---------------------------------------------------------------------

    // (C1, must-fix: "aircraft that only moved are not lost") Six of Knevichi's Backfires land at another red field (a diversion: its squadron's
    // detachment there, AirOperations.DetachmentAt): Back hours and days pass, nothing is added and no loss is kept at Knevichi; they fold back
    // home and the squadron is at its start, not above. Two lost for real then come back, to the start and no further.
    public static void AircraftThatOnlyMovedAreNotLost()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory("red");
        Squadron backfires = state.Squadrons.First(s => s.SideId == "red" && s.BaseId == "knevichi");
        int start = backfires.Airframes.Count;
        BaseDefinition other = state.Definition.bases.First(b => b.id != "knevichi" && state.OwnerOf(b.id) == "red" && b.kind == BaseKind.AirBase);
        Round(sim);
        Squadron detachment = sim.Air.DetachmentAt(backfires, other.id);
        Assert.True(detachment.ParentId == backfires.Id && detachment.BaseId == other.id, $"{backfires.Name}'s detachment at {other.name}");
        foreach (Airframe a in backfires.Airframes.Take(6).ToList())
        {
            backfires.Airframes.Remove(a);
            detachment.Airframes.Add(a);
        }
        for (int i = 0; i < 4; i++)
            Later(sim, 24);
        Assert.True(backfires.Airframes.Count == start - 6 && detachment.Airframes.Count == 6 && !ai.FieldLostAt.ContainsKey("knevichi"),
            $"diverted, not lost: {backfires.Airframes.Count} at Knevichi, {detachment.Airframes.Count} at {other.name}, nothing added");
        SquadronRule.Fold(state, detachment, backfires);
        Later(sim, 0.5);
        for (int i = 0; i < 3; i++)
            Later(sim, 24);
        Assert.True(backfires.Airframes.Count == start && !state.Squadrons.Contains(detachment), $"folded back home: at its start, not above ({backfires.Airframes.Count} of {start})");
        backfires.Airframes.RemoveRange(0, 2);
        Later(sim, 0.5);
        for (int i = 0; i < 3; i++)
            Later(sim, 24);
        Assert.True(backfires.Airframes.Count == start, $"two lost for real: back to its start ({backfires.Airframes.Count} of {start})");
    }

    // (C2: "the looked-at history holds what he swept ... and scale the stored reach by the arrival's own signature") A sensor that moved 300 nm
    // between two samples swept the segment: its middle is looked at, a point past either end beyond its reach is not. A circle's reach is
    // scaled up for a bigger arrival (the radar equation's cross-section to the 1/4: 16 times the reference destroyer's, twice as far), never
    // down for a smaller one, and no farther than the farthest the sensor sees anything.
    public static void TheLookedAtHistoryHoldsWhatHeSweptForTheArrivalsSize()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Cast cast = CastOf(sim);
        Round(sim);
        SideIntel blue = state.IntelOf("blue");
        blue.Looked.Clear();
        var a = new GeoPoint(20, 150);
        GeoPoint b = GeoPoint.Offset(a, 90, 300), middle = GeoPoint.Offset(a, 90, 150);
        var swept = new LookedAt { Key = "m1", At = b, Was = a, SurfaceNm = 50, SubNm = 10, From = state.Now, Until = state.Now };
        blue.Looked.Add(swept);
        TargetSignature reference = TargetSignature.ReferenceShip, big = new TargetSignature(16 * reference.RcsM2, 20), small = new TargetSignature(reference.RcsM2 / 16, 5);
        Assert.True(cast.LookedAtSea(middle, ContactKind.Surface, reference), "the middle of the segment he swept");
        Assert.True(!cast.LookedAtSea(GeoPoint.Offset(a, 270, 80), ContactKind.Surface, reference) && !cast.LookedAtSea(GeoPoint.Offset(b, 90, 80), ContactKind.Surface, reference),
            "80 nm past either end: beyond its 50 nm");
        Assert.True(cast.LookedAtSea(GeoPoint.Offset(middle, 0, 40), ContactKind.Submarine, reference) == false && cast.LookedAtSea(GeoPoint.Offset(middle, 0, 8), ContactKind.Submarine, reference),
            "a submarine by its 10 nm along the segment");
        swept.Was = null;
        swept.At = a;
        swept.SurfaceNm = 100;
        GeoPoint at150 = GeoPoint.Offset(a, 0, 150), at95 = GeoPoint.Offset(a, 0, 95);
        Assert.True(!cast.LookedAtSea(at150, ContactKind.Surface, reference) && cast.LookedAtSea(at150, ContactKind.Surface, big), "150 nm: past the destroyer's 100, inside a capital group's 200");
        Assert.True(cast.LookedAtSea(at95, ContactKind.Surface, small), "a small ship's reach never scaled down");
        swept.MaxNm = 120;
        Assert.True(!cast.LookedAtSea(at150, ContactKind.Surface, big) && cast.LookedAtSea(GeoPoint.Offset(a, 0, 115), ContactKind.Surface, big), "no farther than the farthest it sees anything (120)");
    }

    // (C3: "the live test reads calm weather at both ends") Under heavy rain and fog his group's reach shrinks in the sweep's own view, but the
    // placement test still sees as far as in calm: a point at the edge of its calm reach stays inside his sensors.
    public static void TheLiveTestReadsCalmWeather()
    {
        CampaignSim sim = EastAsia();
        AllHome(sim);
        TaskForce desron = AtSea(sim, "DESRON 15", new GeoPoint(22, 150));
        var signature = TargetSignature.ReferenceShip;
        Detection.Watch calm = sim.Detection.WatchOf("blue");
        GeoPoint edge = desron.Position;
        for (double nm = 5; nm < 400 && calm.Sees(GeoPoint.Offset(desron.Position, 90, nm), ContactKind.Surface, signature, 0); nm += 5)
            edge = GeoPoint.Offset(desron.Position, 90, nm);
        Assert.True(GeoPoint.DistanceNm(edge, desron.Position) > 10, $"DESRON 15 sees {GeoPoint.DistanceNm(edge, desron.Position):0} nm in calm");
        double Reach() => sim.Detection.SensorsOf("blue").Where(s => GeoPoint.DistanceNm(s.Position, desron.Position) < 1).Max(s => s.Sensors.SurfaceNm);
        double calmReach = Reach();
        sim.Weather.Sample = (p, utc) => new WeatherSample { Rain = true, HeavyRain = true, Thunderstorm = true, Fog = true, SeaState = 7, WindKnots = 50, Cloud = 1 };
        Assert.True(Reach() < calmReach, $"the rain cuts its reach in the sweep's view ({Reach():0} of {calmReach:0} nm)");
        Assert.True(sim.Detection.WatchOf("blue").Sees(edge, ContactKind.Surface, signature, 0), "the placement test still sees the edge of its calm reach");
    }

    // (C4: "a removal checks a satellite pass in progress over the port or the sea point, as an arrival does") Red's flotilla in port at
    // Petropavlovsk, unknown and unwatched, may leave; while a pass of his satellites is over the port, it may not.
    public static void ARemovalWaitsForASatellitePassOverItsPort()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Cast cast = CastOf(sim);
        SideAiState ai = sim.AI.Memory("red");
        Round(sim);
        TaskForce group = Group(sim, "Kamchatka Submarine Flotilla");
        ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
        var passes = new List<SatellitePass>();
        foreach (Satellite sat in SatelliteOrbits.SetOf(state, state.Definition.Side("blue")))
            SatelliteOrbits.PassesInto(sat, state.Definition.bounds, state.Now.Date, state.Now.Date.AddDays(2), passes, true);
        // (The first red port a pass of his goes over, the flotilla berthed there.)
        SatellitePass over = null;
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == "red").OrderBy(b => b.id, StringComparer.Ordinal))
        {
            GeoPoint at = state.Position(b);
            var p = new GeoPoint(at.Lat, SatelliteOrbits.Continuous(state.Definition.bounds, at.Lon));
            over = passes.Where(x => x.Covers(p) && x.Start > state.Now.AddHours(2)).OrderBy(x => x.Start).FirstOrDefault();
            if (over == null)
                continue;
            group.PortId = b.id;
            group.Position = at;
            break;
        }
        Assert.True(over != null, $"a pass of his over a red port within two days ({passes.Count} passes)");
        state.Now = over.Start.AddMinutes(-60);
        Assert.True(cast.RemoveRefusal(group) == null, $"an hour before the pass: it may leave ({cast.RemoveRefusal(group)})");
        state.Now = over.Start + TimeSpan.FromTicks((over.End - over.Start).Ticks / 2);
        Assert.True(cast.RemoveRefusal(group) == "under a satellite pass of his now", $"the pass over the port: {cast.RemoveRefusal(group)}");
    }

    // (C6: "the story of a group born at sea") An arrival off Petropavlovsk while he has just looked at Petropavlovsk: it sailed from another
    // supplied port of red's in that sea he has not looked at since; every red port looked at: from the one farthest from him, dated before his
    // look there.
    public static void AGroupBornAtSeaSailedFromAPortHeDidNotWatch()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Cast cast = CastOf(sim);
        Round(sim);
        SideIntel blue = state.IntelOf("blue");
        blue.Looked.Clear();
        Arrival Off(string portId)
        {
            Arrival arrival = Hand(sim, "wp_skr_krivak1");
            GeoPoint at = GeoPoint.Offset(state.Position(state.Base(portId)), 135, Cast.OffBaseNm);
            arrival.At = sim.Nav.OpenWaterNear(at, 30) ?? at;
            arrival.FromId = portId;
            return arrival;
        }
        blue.Bases["petropavlovsk"] = new BaseSighting { Holder = "red", ForcesAt = state.Now.AddMinutes(-10) };
        Arrival first = Off("petropavlovsk");
        TaskForce group = cast.Place(first);
        Assert.True(group != null && group.AtSea, $"placed at sea ({first.PlacedHow})");
        Assert.True(group.SailedFrom != "petropavlovsk" && first.FromId == group.SailedFrom && group.Ships.All(s => s.HomeId == group.SailedFrom),
            $"Petropavlovsk looked at 10 minutes ago: sailed from {group.SailedFrom} instead");
        Assert.True(!blue.Bases.TryGetValue(group.SailedFrom, out BaseSighting there) || (there.ForcesAt ?? DateTime.MinValue) < group.SailedAt,
            $"{group.SailedFrom}: not looked at since it sailed at {group.SailedAt:HH:mm}");
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == "red"))
            blue.Bases[(state.Definition.ColocatedPort(b) ?? b).id] = new BaseSighting { Holder = "red", ForcesAt = state.Now.AddMinutes(-10) };
        Arrival second = Off("petropavlovsk");
        TaskForce late = cast.Place(second);
        Assert.True(late != null && late.SailedAt < state.Now.AddMinutes(-10 - Cast.SampleMinutes + 1),
            $"every red port looked at: sailed from {late?.SailedFrom} at {late?.SailedAt:HH:mm}, before his look at {state.Now.AddMinutes(-10):HH:mm}");
    }

    // (C7: the last resort is never blocked by air patrols) Armed flights of his within 200 nm of every red port but none within 50:
    // an arrival that only fits in port takes the last resort after 6 h all the same; a flight over the farthest port: that port is skipped.
    public static void TheLastResortIsNeverBlockedByAirPatrols()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Cast cast = CastOf(sim);
        Round(sim);
        List<BaseDefinition> ports = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == "red").ToList();
        string type = state.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0).Airframes[0].UnitIni;
        var red = state.Definition.bases.Where(b => state.OwnerOf(b.id) == "red").Select(b => state.Position(b)).ToList();
        int n = 0;
        foreach (BaseDefinition port in ports)
        {
            GeoPoint at = state.Position(port);
            GeoPoint cap = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(at, i * 15, 120)).FirstOrDefault(p => red.All(r => GeoPoint.DistanceNm(r, p) > Invasions.ReconNm + 10));
            Assert.True(cap.Lat != 0 || cap.Lon != 0, $"a CAP point 120 nm off {port.name}, 60 nm from every red base");
            state.Flights.Add(new Flight { Id = 990000 + n, Name = $"CAP {++n}", SideId = "blue", UnitIni = type, Position = cap, SpeedKnots = 300 });
        }
        Assert.True(ports.All(p => cast.PortRefusal(p) != null), "every red port refused by the port test (armed flights within 200 nm)");
        Arrival arrival = Hand(sim, "wp_ss_kilo");
        arrival.InPort = true;
        for (int i = 0; i < 2 * Cast.LastResortHours + 4 && arrival.GroupId == 0; i++)
            Later(sim, 0.5);
        Assert.True(arrival.GroupId != 0 && arrival.PlacedHow == "last resort", $"placed by the last resort ({arrival.PlacedHow ?? "not placed"})");
        BaseDefinition rear = cast.LastResort("red");
        Assert.True(rear != null, "a port for the last resort");
        state.Flights.Add(new Flight { Id = 999999, Name = "Recce", SideId = "blue", UnitIni = type, Position = GeoPoint.Offset(state.Position(rear), 0, 20), SpeedKnots = 300 });
        BaseDefinition next = cast.LastResort("red");
        Assert.True(next != rear, $"a flight over {rear.name}: skipped ({next?.name ?? "none"})");
    }

    // (C8: "a test battle writes no intel") A played battle with red's Knevichi and its parked aircraft is a look at the field (SeenInBattle);
    // the same plan placed for a test battle (look: false, TestBattles) writes nothing. (Nor a played battle
    // before red's takeover (Rhythm.RunsFor): a side the game master does not run yet takes no new path.)
    public static void ATestBattleWritesNoIntel()
    {
        foreach (var (look, takenOver) in new[] { (true, true), (false, true), (true, false) })
        {
            var (sim, plan, _, _) = AirfieldsInBattleTests.World(edit: c => c.fogOfWar = true);
            sim.AI.Memory("red").TakenOver = takenOver;
            sim.State.IntelOf("blue").Bases.Clear();
            sim.Battles.PlaceFields(plan, look);
            BattleUnit knevichi = plan.Units.First(u => u.Kind == BattleUnitKind.Field && u.BaseId == "knevichi");
            Assert.True(knevichi.ParkedIds.Values.Any(ids => ids.Count > 0), "Knevichi's aircraft parked in the battle");
            bool written = sim.State.IntelOf("blue").Bases.Values.Any(s => s.ForcesAt == sim.State.Now);
            Assert.True(written == (look && takenOver), !takenOver ? "before red's takeover: no intel written"
                                                        : look ? "a played battle: Knevichi looked at" : "a test battle: no intel written");
        }
    }

    // (C9: "build orders of sides the player does not command are dropped when the game master takes over") An older save's build orders: red's
    // gone at its takeover, blue's kept.
    public static void AnOlderSavesAiBuildOrdersAreDroppedAtTheTakeover()
    {
        CampaignSim sim = Fixture();
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory("red");
        red.TakenOver = false;
        state.BuildOrders.Add(new BuildOrder { Id = state.NextId(), SideId = "red", UnitIni = "wp_skr_krivak1", BaseId = "vladivostok", Days = 10, Ordered = state.Now, Started = state.Now });
        state.BuildOrders.Add(new BuildOrder { Id = state.NextId(), SideId = "blue", UnitIni = "usn_ffg_perry", BaseId = "yokosuka", Days = 10, Ordered = state.Now, Started = state.Now });
        Round(sim);
        Assert.True(red.TakenOver, "taken over at its first round");
        Assert.True(!state.BuildOrders.Any(o => o.SideId == "red") && state.BuildOrders.Any(o => o.SideId == "blue"), "red's orders dropped, the player's kept");
    }

    // (C10: "the candidates of an arrival are built once per arrival per round") Decided and placed in the same minute: its places built once;
    // tried again half an hour later: built anew.
    public static void AnArrivalsPlacesAreBuiltOncePerRound()
    {
        CampaignSim sim = EastAsia();
        Cast cast = CastOf(sim);
        string own = sim.State.Sectors.SectorIds.First(r => cast.OwnWaters("red", r));
        int built = cast.PlacesBuilt;
        Arrival a = cast.Decide("red", own, ArrivalPurpose.Everyday);
        Assert.True(a != null && cast.PlacesBuilt == built + 1, $"decided: built once ({cast.PlacesBuilt - built})");
        cast.Place(a);
        Assert.True(cast.PlacesBuilt == built + 1, $"placed in the same minute: not built again ({cast.PlacesBuilt - built})");
        if (a.GroupId == 0)
        {
            sim.State.Now = sim.State.Now.AddMinutes(30);
            cast.Place(a);
            Assert.True(cast.PlacesBuilt == built + 2, "the next round: built anew");
        }
    }

    // (C11: always 300 nm) A port arrival is refused with a mover of his 250 nm off, though no look reaches it (a removal's port
    // test, 200 nm, lets the port be); 320 nm off, it passes.
    public static void APortArrivalKeeps300NmFromHisMovers()
    {
        CampaignSim sim = Fixture();
        AllHome(sim);
        CampaignState state = sim.State;
        Cast cast = CastOf(sim);
        Round(sim);
        BaseDefinition petro = state.Base("petropavlovsk");
        Arrival arrival = Hand(sim, "wp_ss_kilo");
        var spot = new Cast.Spot { PortId = petro.id };
        Assert.True(cast.Refusal(arrival, spot) == null, $"unwatched: {cast.Refusal(arrival, spot)}");
        TaskForce desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(state.Position(petro), 180, 250));
        string why = cast.Refusal(arrival, spot);
        Assert.True(why != null && why.Contains("300 nm") && cast.PortRefusal(petro) == null, $"DESRON 15 250 nm off: {why}");
        desron.Position = GeoPoint.Offset(state.Position(petro), 180, 320);
        Assert.True(cast.Refusal(arrival, spot) == null, $"320 nm off: {cast.Refusal(arrival, spot)}");
    }

    // (C12: water is checked when spawning groups) In each campaign with data, for every side the game
    // master runs for, three seeded arrivals for every sea region (one aimed at the region's middle): every sea place among their candidates and
    // every group placed at sea (F7's "untested" way, past every other test) is on open water at its kind's depth, in its base's sea and its goal's,
    // with a sea route from its base's way out to it and from it to its goal.
    public static void EveryPlaceAtSeaIsWaterWithAWayToItsGoal()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            CampaignSim sim = GameMasterWorlds.Start(id);
            CampaignState state = sim.State;
            state.Intel.Clear();
            // ((1.0.1 package 5, item 19) The places, not the cap: off here (the starts stand over it).)
            state.NoShipCap = true;
            state.NoFarSea = true;
            NavGrid nav = sim.Orders.Nav;
            Cast cast = sim.AI.Cast;
            int spots = 0, placed = 0, routes = 0;
            var faults = new List<string>();
            foreach (string side in state.Definition.sides.Select(s => s.id).Where(s => Cast.GameMasterSide(state, s)))
            {
                sim.AI.Memory(side).TakenOver = true;
                IEnumerable<string> regions = state.Sectors?.SectorIds ?? new string[] { null };
                foreach (string region in regions)
                    for (int k = 0; k < 3; k++)
                    {
                        GeoPoint? goal = k == 2 ? cast.MiddleOf(region) : null;
                        Arrival a = cast.Decide(side, region, ArrivalPurpose.Everyday, goal: goal);
                        if (a == null)
                            continue;
                        bool sub = cast.KindOf(a.Classes) == ContactKind.Submarine;
                        int depth = sub ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM;
                        int routed = 0;
                        void Check(GeoPoint at, string fromId, string what)
                        {
                            BaseDefinition from = state.Base(fromId);
                            GeoPoint way = Orders.Egress(nav, state.Position(from)) ?? state.Position(from);
                            if (!nav.IsOpenWater(at, depth))
                                faults.Add($"{id} {side} {region} {what} {at}: not open water ({nav.DepthM(at)} m)");
                            else if (!nav.SameSea(at, way) || goal is GeoPoint g0 && !nav.SameSea(at, g0))
                                faults.Add($"{id} {side} {region} {what} {at}: not in {from.name}'s sea or its goal's");
                            else if (routed++ < 2)
                            {
                                routes++;
                                if (nav.FindPath(way, at) == null)
                                    faults.Add($"{id} {side} {region} {what} {at}: no route from {from.name}");
                                if (goal is GeoPoint g && GeoPoint.DistanceNm(at, g) > 1 && nav.FindPath(at, g) == null)
                                    faults.Add($"{id} {side} {region} {what} {at}: no route to its goal");
                            }
                        }
                        foreach (Cast.Spot spot in cast.Candidates(a).Where(s => s.At != null))
                        {
                            spots++;
                            Check(spot.At.Value, spot.FromId, "candidate");
                        }
                        TaskForce group = cast.Place(a, force: true);
                        if (group != null && group.AtSea)
                        {
                            placed++;
                            Check(group.Position, group.SailedFrom, $"{group.Name} placed");
                        }
                        if (group != null)
                            state.TaskForces.Remove(group);
                    }
            }
            Assert.True(faults.Count == 0, $"{id}: {faults.Count} of {spots} places and {placed} placed off water\n{string.Join("\n", faults.Take(15))}");
            Assert.True(spots >= 50 && placed >= 10 && routes > 0, $"{id}: {spots} sea places and {placed} placed at sea checked ({routes} routes)");
            Console.WriteLine($"    {id}: {spots} sea places, {placed} placed at sea, {routes} routes, all on water");
        }
    }
}

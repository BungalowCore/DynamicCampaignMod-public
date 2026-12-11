using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 6: aircraft managed the same way as ships, removed and spawned like ships, at airfields only, whatever the game master
// needs for the mission, spawned in the air like ships in a realistic manner, with the ship rhythm) The game master's aircraft held to an air cap as its ships are (AI/RhythmAirCap, AI/CastAir): only aircraft at
// fields count, both sides; refills stop at the cap; over it, it trims quietly, never at a field he looked at nor a squadron with a flight up;
// for a raid nothing of its own can fly it brings aircraft that fit, born in the air out of his sight on the way from a field (landing there
// after), or ready at that field when no such place exists; the rhythm's limits hold; an older save loads and plays.
internal static class GameMasterAirTests
{
    private const string Red = "red", Blue = "blue";

    // East Asia (RhythmTests' world: red taken over, blue's fleet in port and none of its flights up, the intel cleared) with the caps ON.
    private static CampaignSim World()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        sim.State.NoShipCap = false;
        return sim;
    }

    // ((1.0.1, the squadron rule for every side) An air task flown by the game master's own aircraft: its squadron's aircraft of
    // the task's type carry the flag (Airframe.CastAdded), never the squadron.)
    private static bool Brought(CampaignState state, AirMissionTask t) =>
        state.Squadron(t.SquadronId) is Squadron s && s.Airframes.Any(a => a.CastAdded && a.UnitIni == t.UnitIni);

    // Blue's land aircraft cut until red is far over its air cap.
    private static CampaignSim OverTheAirCap()
    {
        CampaignSim sim = World();
        foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == Blue && Rhythm.LandSquadron(s)).Skip(1).ToList())
            sim.State.Squadrons.Remove(s);
        // ((1.0.1, the new starting air forces: red 37 land aircraft, blue's first squadron 2) Far over: by 20 and more.)
        Assert.True(Rhythm.AirRoom(sim.State, Red) < -20, $"(red {Rhythm.LandAircraft(sim.State, Red)} over the air cap {Rhythm.AirCapOf(sim.State)})");
        return sim;
    }

    private static void Round(CampaignSim sim) => sim.AI.Rhythm.Run(Red, sim.AI.Memory(Red));

    private static void Later(CampaignSim sim, double hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        Round(sim);
    }

    // The cast's minute (a plan round): what Rhythm.AirArrival asks of its caller.
    private static SideAiState PlanRound(CampaignSim sim)
    {
        SideAiState ai = sim.AI.Memory(Red);
        ai.CastThrough = sim.State.Now;
        return ai;
    }

    // A warship group of blue's at sea at `at`.
    private static TaskForce BlueAt(CampaignSim sim, GeoPoint at)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && Rhythm.WarshipsOf(sim.State, t) > 2);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        return group;
    }

    // Blue given land aircraft enough that red has `room` of air cap at least.
    private static void Room(CampaignSim sim, int room)
    {
        Squadron blue = sim.State.Squadrons.First(s => s.SideId == Blue && Rhythm.LandSquadron(s) && s.Airframes.Count > 0);
        while (Rhythm.AirRoom(sim.State, Red) < room)
            blue.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = blue.Airframes[0].UnitIni, Status = AirframeStatus.Ready });
    }

    // ("2. Airfields only", both sides) The land aircraft: every squadron at a field, its detachments at other fields too; never an airlift fleet
    // nor a carrier's wing ashore, nor anything aboard a ship. The cap: the difficulty's factor times his side's, rounded down; off where the
    // ships' cap is off.
    public static void TheAirCapCountsAirfieldsOnly()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        int red = state.Squadrons.Where(s => s.SideId == Red).Sum(s => s.Airframes.Count), blue = state.Squadrons.Where(s => s.SideId == Blue && s.AirliftOf == null && s.DetachedFromHullId == 0).Sum(s => s.Airframes.Count);
        Assert.True(Rhythm.LandAircraft(state, Red) == red && Rhythm.HisLandAircraft(state) == blue && red > 0 && blue > 0, $"red {Rhythm.LandAircraft(state, Red)} of {red}, blue {Rhythm.HisLandAircraft(state)} of {blue}");
        foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            CampaignSim at = RhythmTests.EastAsia(d);
            at.State.NoShipCap = false;
            Assert.True(Rhythm.AirCapOf(at.State) == (int)Math.Floor(Rhythm.Of(d).Cap * Rhythm.HisLandAircraft(at.State) + 1e-9)
                        && Rhythm.AirRoom(at.State, Red) == Rhythm.AirCapOf(at.State) - Rhythm.LandAircraft(at.State, Red), $"{d}: cap {Rhythm.AirCapOf(at.State)}");
        }
        // (A detachment at another field counts; an airlift fleet and a carrier's wing ashore do not; a carrier's own wing is no squadron.)
        Squadron root = state.Squadrons.First(s => s.SideId == Red && s.BaseId == "knevichi");
        state.Squadrons.Add(new Squadron { Id = state.NextId(), Name = "det.", SideId = Red, BaseId = "sokol", ParentId = root.Id, Airframes = { new Airframe { Id = state.NextId(), UnitIni = root.Airframes[0].UnitIni } } });
        state.Squadrons.Add(new Squadron { Id = state.NextId(), Name = "Airlift", SideId = Red, BaseId = "knevichi", AirliftOf = "vladivostok", Airframes = { new Airframe { Id = state.NextId(), UnitIni = root.Airframes[0].UnitIni } } });
        state.Squadrons.Add(new Squadron { Id = state.NextId(), Name = "Wing ashore", SideId = Red, BaseId = "knevichi", DetachedFromHullId = 99, Airframes = { new Airframe { Id = state.NextId(), UnitIni = root.Airframes[0].UnitIni } } });
        Assert.True(Rhythm.LandAircraft(state, Red) == red + 1, $"a detachment counts, an airlift fleet and a wing ashore don't: {Rhythm.LandAircraft(state, Red)}");
        state.NoShipCap = true;
        Assert.True(Rhythm.AirRoom(state, Red) == null && !Rhythm.OverAirCap(state, Red), "the caps off: no air cap");
    }

    // Aircraft come back at their fields within the air cap only: no more than the room, none over the cap, as before with the cap off.
    public static void RefillsStopAtTheAirCap()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory(Red);
        sim.AI.Cast.Run(Red, ai);
        // ((1.0.1, the new starting air forces: Knevichi's largest squadron 4) Its largest squadron, three of its aircraft lost (a field's
        // day gives back a quarter of its start at most, AircraftBackShare: 3 of Knevichi's 10).
        Squadron backfires = state.Squadrons.Where(s => s.SideId == Red && s.BaseId == "knevichi").OrderByDescending(s => s.Airframes.Count).ThenBy(s => s.Id).First();
        int start = backfires.Airframes.Count, lost = 3;
        Assert.True(start > lost, $"(Knevichi's largest squadron: {start})");
        backfires.Airframes.RemoveRange(0, lost);
        // (Blue's aircraft cut until red has little room left.)
        void CutBlue() => state.Squadrons.First(s => s.SideId == Blue && Rhythm.LandSquadron(s) && s.Airframes.Count > 0).Airframes.RemoveAt(0);
        while (Rhythm.AirRoom(state, Red) > 3)
            CutBlue();
        int room = Rhythm.AirRoom(state, Red).Value;
        Assert.True(room >= 1 && room <= 3, $"(room {room})");
        sim.AI.Cast.AircraftBack(Red, ai, 0);
        Assert.True(backfires.Airframes.Count == start - lost + room && Rhythm.AirRoom(state, Red) == 0, $"no more than the room: {backfires.Airframes.Count - (start - lost)} back, room {room}");
        CutBlue();
        CutBlue();
        Assert.True(Rhythm.OverAirCap(state, Red), "(over the cap now)");
        int over = backfires.Airframes.Count;
        state.Now = state.Now.AddDays(1);
        sim.AI.Cast.AircraftBack(Red, ai, 0);
        Assert.True(backfires.Airframes.Count == over, "none over the cap");
        state.NoShipCap = true;
        sim.AI.Cast.AircraftBack(Red, ai, 0);
        Assert.True(backfires.Airframes.Count == start, $"the cap off: back to its start as before ({backfires.Airframes.Count} of {start})");
    }

    // Over the air cap the game master trims: MostAirTrimsPerPlan squadrons a plan at most, the cast's own first (the newest of them first), a
    // squadron bigger than what is over giving only that many; plan after plan down to the cap exactly. The cap off: nothing. ((1.0.1 package 7,
    // the same diversity kept) After the cast's own (whole, the newest first), the side's own squadrons each give in proportion, every one
    // keeping an aircraft of each type it has: no squadron and no type leaves the map.)
    public static void OverTheAirCapTheGameMasterTrims()
    {
        CampaignSim off = OverTheAirCap();
        off.State.NoShipCap = true;
        int before = Rhythm.LandAircraft(off.State, Red);
        Round(off);
        Assert.True(off.AI.Rhythm.AirTrims == 0 && Rhythm.LandAircraft(off.State, Red) == before, "the cap off: nothing trimmed");

        CampaignSim sim = OverTheAirCap();
        CampaignState state = sim.State;
        List<Squadron> own = state.Squadrons.Where(s => s.SideId == Red && s.BaseId == "yelizovo").OrderBy(s => s.Id).Take(2).ToList();
        // ((1.0.1, the squadron rule for every side) The cast's own by each aircraft too (Airframe.CastAdded), as Cast.MakeAir makes them.)
        foreach (Squadron s in own)
        {
            s.CastAdded = true;
            foreach (Airframe a in s.Airframes)
                a.CastAdded = true;
        }
        // ((1.0.1, the new starting air forces) Every squadron keeps an aircraft of each of its types (the trim never takes a whole
        // squadron or type): red's 37 land the floor at about 15, above a cap of 3. His land aircraft raised so that the cap stands just above
        // that floor, red still far over it: the trim can then bring it down to the cap exactly.)
        int floor = state.Squadrons.Where(s => s.SideId == Red && Rhythm.LandSquadron(s)).Sum(s => s.Airframes.Where(a => !a.CastAdded).Select(a => a.UnitIni).Distinct().Count());
        Squadron his = state.Squadrons.First(s => s.SideId == Blue && Rhythm.LandSquadron(s) && s.Airframes.Count > 0);
        while (Rhythm.AirCapOf(state) < floor + 2)
            his.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = his.Airframes[0].UnitIni, Status = AirframeStatus.Ready });
        Assert.True(Rhythm.AirRoom(state, Red) < -10, $"(far over still: red {Rhythm.LandAircraft(state, Red)}, cap {Rhythm.AirCapOf(state)}, floor {floor})");
        var left = new List<(Squadron Squadron, int Count)>();
        sim.AI.Cast.AirLeaving = (s, n) => left.Add((s, n));
        before = Rhythm.LandAircraft(state, Red);
        Round(sim);
        var types = state.Squadrons.Where(s => s.SideId == Red && !s.CastAdded && Rhythm.LandSquadron(s)).ToDictionary(s => s, s => s.Airframes.Select(a => a.UnitIni).Distinct().ToList());
        Assert.True(left.Count >= 2 && sim.AI.Rhythm.AirTrims == left.Select(l => l.Squadron).Distinct().Count(), $"{left.Count} shares trimmed in one plan ({sim.AI.Rhythm.AirTrims} squadrons)");
        Assert.True(left[0].Squadron == own[1] && left[1].Squadron == own[0], $"the cast's own first, the newest first: {string.Join(", ", left.Select(l => l.Squadron.Name))}");
        Assert.True(Rhythm.LandAircraft(state, Red) == before - left.Sum(l => l.Count) && !state.Squadrons.Contains(own[0]) && !state.Squadrons.Contains(own[1]),
                    "its land aircraft fall by theirs, the squadrons gone");
        Assert.True(sim.AI.Memory(Red).Rhythm.AirLeftField.ContainsKey("yelizovo"), "the field kept as left today");
        for (int i = 0; i < 40 && Rhythm.OverAirCap(state, Red); i++)
            Later(sim, 0.5);
        Assert.True(Rhythm.AirRoom(state, Red) == 0, $"down to the cap exactly: red {Rhythm.LandAircraft(state, Red)}, cap {Rhythm.AirCapOf(state)}, floor {floor}");
        Assert.True(types.All(t => state.Squadrons.Contains(t.Key) && t.Value.All(u => t.Key.Airframes.Any(a => a.UnitIni == u))),
                    "every squadron of its own still there, an aircraft of each of its types");
    }

    // Never at a field he looked at in the last 12 h (or has a unit of his near), never a squadron with a flight up or a mission planned, however
    // far over the cap.
    public static void TheTrimNeverTouchesALookedAtFieldOrAFlightAloft()
    {
        CampaignSim sim = OverTheAirCap();
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory(Red);
        // (Every red field but Yelizovo looked at just now.)
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == Red && b.id != "yelizovo"))
            state.IntelOf(Blue).Bases[sim.Invasions.PlaceKey(b)] = new BaseSighting { Holder = Red, ForcesAt = state.Now };
        List<Squadron> yelizovo = state.Squadrons.Where(s => s.SideId == Red && s.BaseId == "yelizovo").ToList();
        Assert.True(yelizovo.Count >= 3, "(three squadrons at Yelizovo)");
        // (One with a flight up, one with a mission planned, one free.)
        Squadron aloft = yelizovo[0], tasked = yelizovo[1], free = yelizovo[2];
        // ((1.0.1, the new starting air forces: Yelizovo's squadrons 1 or 2 aircraft) The free one brought to four of its type, so that it
        // has some to give and still keeps one.)
        while (free.Airframes.Count < 4)
            free.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = free.Airframes[0].UnitIni, Status = AirframeStatus.Ready });
        Assert.True(Rhythm.AirRoom(state, Red) < -20, "(still far over)");
        Airframe up = aloft.Airframes[0];
        up.Status = AirframeStatus.Airborne;
        var flight = new Flight { Id = state.NextId(), Name = "Up", SideId = Red, SquadronId = aloft.Id, UnitIni = up.UnitIni, Position = state.Position(state.Base("yelizovo")), FuelNm = 1000, MaxFuelNm = 1000 };
        flight.Airframes.Add(up);
        state.Flights.Add(flight);
        ai.Tasks.Add(new AirMissionTask { Id = state.NextId(), Mission = AirMission.Search, SquadronId = tasked.Id, UnitIni = tasked.Airframes[0].UnitIni, Count = 1, Callsign = "Planned" });
        var counts = state.Squadrons.Where(s => s.SideId == Red).ToDictionary(s => s, s => s.Airframes.Count);
        for (int i = 0; i < 6; i++)
            Later(sim, 0.5);
        foreach (Squadron s in counts.Keys.Where(s => s.BaseId != "yelizovo"))
            Assert.True(state.Squadrons.Contains(s) && s.Airframes.Count == counts[s], $"{s.Name} at a field he looked at: untouched");
        Assert.True(state.Squadrons.Contains(aloft) && aloft.Airframes.Count == counts[aloft], "the squadron with a flight up: untouched");
        Assert.True(state.Squadrons.Contains(tasked) && tasked.Airframes.Count == counts[tasked], "the squadron with a mission planned: untouched");
        // ((1.0.1 package 7, "keep the same diversity") Trimmed in proportion, never whole: it keeps an aircraft of each type it had.)
        Assert.True(state.Squadrons.Contains(free) && free.Airframes.Count < counts[free] && free.Airframes.Count >= 1, $"the free one at the unwatched field: trimmed, kept ({free.Airframes.Count} of {counts[free]})");
        Assert.True(sim.AI.Cast.SquadronRefusal(aloft) != null && sim.AI.Cast.SquadronRefusal(tasked) != null
                    && sim.AI.Cast.SquadronRefusal(counts.Keys.First(s => s.BaseId == "knevichi")) is string looked && looked.StartsWith("looked at"), "each refused for its reason");
        // (A unit of his within look range of the field: refused too.)
        TaskForce near = BlueAt(sim, GeoPoint.Offset(state.Position(state.Base("yelizovo")), 180, 100));
        Assert.True(sim.AI.Cast.SquadronRefusal(aloft) != null && sim.AI.Cast.PortRefusal(state.Base("yelizovo"), aircraft: true) != null, $"{near.Name} near the field: refused");
    }

    // A raid that nothing of its own can fly: aircraft that fit (an anti-ship loadout, the target within a third of the type's range of their
    // field), born in the air on the line from that field out of his sight (outside his sensors all the way out, 300 nm from his units), as a
    // squadron of the game master's own at that field that counts in the cap; the flight lands there after, its aircraft its squadron's.
    public static void ARaidWithNoAircraftInReachIsBornInTheAirOutOfSight()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        Room(sim, 30);
        var target = new GeoPoint(45, 150);
        // ((1.0.1) Sokol, 330 nm off, too near for a birth 300 nm from his units, out of its jet fuel (Cast.Starved): the raid comes from farther.
        // It was starved before by Korsakov's lane, which no longer starves an airfield.)
        state.StockOf("sokol").JetFuelT = 0;
        TaskForce blue = BlueAt(sim, target);
        SideAiState ai = PlanRound(sim);
        int before = Rhythm.LandAircraft(state, Red), room = Rhythm.AirRoom(state, Red).Value;
        Rhythm.AirArrivalMade made = sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 4, 2, null, null, true, false, () => "Test 1");
        Assert.True(made?.Flight != null, $"born in the air ({made?.Unit} at {made?.Squadron?.BaseId}, flight {made?.Flight != null})");
        Squadron squadron = made.Squadron;
        BaseDefinition field = state.Base(squadron.BaseId);
        AircraftSpec spec = sim.Catalog.Aircraft(made.Unit);
        LoadoutSpec loadout = spec.Loadout(made.Loadout);
        Assert.True(AirRoles.For(loadout, AirRole.AntiShip, sim.Catalog) && GeoPoint.DistanceNm(state.Position(field), target) <= spec.RangeNm(loadout) / 3,
                    $"{made.Unit} ({made.Loadout}) from {field.id}: an anti-ship loadout, the target in reach");
        Assert.True(state.OwnerOf(field.id) == Red && squadron.Airframes.All(a => a.CastAdded) && made.Count == 4 && squadron.Airframes.Count == 4 && state.Squadrons.Contains(squadron), "a squadron of its own at its field");
        Assert.True(Rhythm.LandAircraft(state, Red) == before + 4 && Rhythm.AirRoom(state, Red) == room - 4, "counted in the cap");
        Flight flight = made.Flight;
        GeoPoint home = state.Position(field);
        double outNm = GeoPoint.DistanceNm(home, flight.Position);
        Assert.True(outNm >= Cast.AirLeastOutNm && outNm < GeoPoint.DistanceNm(home, target) && Math.Abs(GeoPoint.BearingDeg(home, flight.Position) - GeoPoint.BearingDeg(home, target)) < 0.5,
                    $"on its way out from {field.id} toward the target: {outNm:0} nm out");
        Assert.True(GeoPoint.DistanceNm(flight.Position, blue.Position) >= Cast.ArriveClearNm, $"{GeoPoint.DistanceNm(flight.Position, blue.Position):0} nm from his group");
        Detection.Watch watch = sim.Detection.WatchOf(Blue);
        for (double nm = 0; nm <= outNm; nm += 10)
            Assert.True(!watch.Sees(GeoPoint.Offset(home, GeoPoint.BearingDeg(home, target), nm), ContactKind.Air, new TargetSignature(spec.RcsM2, spec.Sight?.VidNm ?? 6), 0),
                        $"outside his sensors all the way out ({nm:0} nm)");
        Assert.True(flight.SquadronId == squadron.Id && flight.Airframes.All(a => a.Status == AirframeStatus.Airborne && squadron.Airframes.Contains(a))
                    && flight.FuelNm < flight.MaxFuelNm && flight.Weapons.Values.Sum() > 0 && state.Flights.Contains(flight), "up, armed, the way out's fuel used");
        // (After the mission: it lands at its field, its aircraft on the ground in its squadron there.)
        Assert.True(sim.Air.HomeOf(flight)?.BaseId == field.id, "it goes home to that field");
        flight.Position = home;
        sim.Air.LandAt(flight, field.id);
        Assert.True(!state.Flights.Contains(flight) && squadron.Airframes.Count == 4 && squadron.Airframes.All(a => a.Status != AirframeStatus.Airborne) && squadron.BaseId == field.id
                    && Rhythm.LandAircraft(state, Red) == before + 4, "landed, a squadron at that field, still counted");
    }

    // Near his units no place in the air passes (300 nm from them): the aircraft come ready at the field instead, and fly from there as any.
    public static void NearHimTheyComeReadyAtTheField()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        Room(sim, 30);
        GeoPoint knevichi = state.Position(state.Base("knevichi"));
        var target = GeoPoint.Offset(knevichi, 150, 250);
        BlueAt(sim, target);
        SideAiState ai = PlanRound(sim);
        Rhythm.AirArrivalMade made = sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 4, 2, null, null, true, false, () => "Test 2");
        // ((1.0.1, the squadron rule for every side) Its aircraft its own (Airframe.CastAdded), in red's squadron of the type at the field where it
        // has one.)
        Assert.True(made != null && made.Flight == null && made.Squadron.Airframes.Count(a => a.CastAdded && a.Status == AirframeStatus.Ready) == made.Count
                    && made.Squadron.Airframes.All(a => !a.CastAdded || a.Status == AirframeStatus.Ready), $"ready at {made?.Squadron.BaseId}");
        Assert.True(sim.AI.Cast.AirSpot(state.Base(made.Squadron.BaseId), target, made.Unit, out _) == null, "no place in the air");
    }

    // The rhythm's limits: a probe makes nothing; only on the plan round; never past the air cap; MostAirArrivalsPerPlan a plan; none at a target
    // in Back's quiet; a type not yet in service never comes.
    public static void AnAirArrivalKeepsTheRhythmsLimits()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        Room(sim, 60);
        var target = new GeoPoint(45, 150);
        BlueAt(sim, target);
        SideAiState ai = PlanRound(sim);
        int squadrons = state.Squadrons.Count;
        Assert.True(sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 4, 2, null, null, true, true, null) != null && state.Squadrons.Count == squadrons, "a probe: could, nothing made");
        ai.CastThrough = state.Now.AddHours(-0.5);
        Assert.True(sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 4, 2, null, null, true, false, () => "X") == null, "not the plan round: none");
        // (Every anti-ship type that reaches made too new for 1985, at the next plan (the side's types are read once a plan): none comes.)
        state.Now = state.Now.AddHours(0.5);
        ai.CastThrough = state.Now;
        var dated = new List<AircraftSpec>();
        try
        {
            foreach (string unit in state.Squadrons.SelectMany(s => s.Airframes).Select(a => a.UnitIni).Concat(state.Definition.catalogue.Where(c => c.aircraft).Select(c => c.unit)).Distinct())
                if (sim.Catalog.Aircraft(unit) is AircraftSpec spec && spec.Year == 0 && spec.Loadouts.Any(l => AirRoles.For(l, AirRole.AntiShip, sim.Catalog)))
                {
                    spec.Year = 1990;
                    dated.Add(spec);
                }
            Rhythm.AirArrivalMade made = sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 2, 2, null, null, true, false, () => "New");
            Assert.True(made == null, $"a type not yet in service never comes: {made?.Unit} ({string.Join(", ", dated.Select(d => d.IniName))})");
        }
        finally
        {
            foreach (AircraftSpec spec in dated)
                spec.Year = 0;
        }
        ai.Rhythm.QuietUntil[Rhythm.RegionKey(state, target)] = state.Now.AddHours(10);
        Assert.True(sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 2, 2, null, null, true, false, () => "Quiet") == null, "none in Back's quiet");
        ai.Rhythm.QuietUntil.Clear();
        // (Room for one only: a pair is refused.)
        Squadron extra = state.Squadrons.First(s => s.SideId == Red && s.BaseId == "sokol");
        int added = 0;
        for (; Rhythm.AirRoom(state, Red) > 1; added++)
            extra.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = extra.Airframes[0].UnitIni, Status = AirframeStatus.Maintenance, Until = state.Now.AddDays(9) });
        Assert.True(Rhythm.AirRoom(state, Red) == 1 && sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 2, 2, null, null, true, false, () => "Room") == null, "never past the air cap");
        extra.Airframes.RemoveRange(extra.Airframes.Count - added, added);
        state.Now = state.Now.AddHours(0.5);
        ai.CastThrough = state.Now;
        for (int i = 0; i < Rhythm.MostAirArrivalsPerPlan; i++)
            Assert.True(sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 2, 2, null, null, true, false, () => $"P{i}") != null, $"arrival {i + 1} of the plan");
        Assert.True(sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 2, 2, null, null, true, false, () => "Over") == null, "no more that plan");
    }

    // A peak in his group's region, the day's own raid flown (so the next is the peak's second, one of the rhythm's paced raids), his group
    // spotted: what a plan round of red's brings (CampaignAI.Update), red's squadrons all gone (none of its own in reach at all, M3).
    private static (CampaignSim Sim, TaskForce Blue, SideAiState Ai) PacedRaid()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        Room(sim, 80);
        state.Squadrons.RemoveAll(s => s.SideId == Red);
        TaskForce blue = BlueAt(sim, new GeoPoint(45, 150));
        return (sim, blue, sim.AI.Memory(Red));
    }

    private static void PacedPlan(CampaignSim sim, TaskForce blue, SideAiState ai, bool peak = true)
    {
        CampaignState state = sim.State;
        if (peak)
        {
            ai.Rhythm.Peak = new Peak { Due = state.Now, PlannedAt = state.Now.AddDays(-1), Region = Rhythm.RegionKey(state, blue.Position), Factor = Rhythm.Of(state).PeakFactor };
            ai.StrikesToday[Commander.FleetStrike] = new DayStrikes { Day = state.Now.Date, Earliest = state.Now.Date, Flown = 1 };
        }
        state.IntelOf(Red).Spotted[blue.Id] = state.Now;
        ai.NextPlan = state.Now;
        sim.AI.Update();
        state.Now = state.Now.AddHours(0.5);
    }

    // The plan round itself: the peak's second raid on his group, which nothing of red's own can fly, is brought by the game master, a squadron
    // of its own flying it; ((M1) its escort comes ready at a field, never born in the air ahead of its bombers.
    public static void ThePlanRoundBringsWhatTheRaidNeeds()
    {
        var (sim, blue, ai) = PacedRaid();
        CampaignState state = sim.State;
        AirMissionTask strike = null;
        for (int i = 0; i < 24 && strike == null; i++)
        {
            // ((1.0.1, game master takeover, package 1) Red's ships kept busy, as RhythmTests.Busy: the game master's own sends come before its air
            // in its round, and its share's chases at him would fill his region's top before the raid's escort asks the gate.)
            foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == Red && t.Convoy == null))
            {
                ai.Tasks.RemoveAll(x => x.MoverId == t.Id);
                ai.Tasks.Add(new ReturnTask { Id = state.NextId(), MoverId = t.Id, Since = state.Now });
            }
            PacedPlan(sim, blue, ai);
            strike = ai.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.Strike && t.TargetId == blue.Id && Brought(state, t));
        }
        Assert.True(strike != null && sim.AI.Rhythm.AirArrived > 0, "the peak's second raid brought by the game master");
        Squadron own = state.Squadron(strike.SquadronId);
        Assert.True(own.Airframes.All(a => a.UnitIni == strike.UnitIni) && strike.Count <= own.Airframes.Count && (strike.MoverId == 0 || state.Flights.Any(f => f.Id == strike.MoverId && f.SquadronId == own.Id)),
                    "its own squadron's aircraft fly it");
        // (Its escort comes with it (fighters reach his group from Sokol), ready at a field, never up ahead.)
        List<AirMissionTask> escorts = ai.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Escort && t.TargetId == blue.Id && Brought(state, t)).ToList();
        Assert.True(escorts.Count > 0, $"its escort brought too ({string.Join("; ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(state)))}; gate refused {sim.AI.Rhythm.AirGateRefused}, "
                                       + $"room {Rhythm.AirRoom(state, Red)}, region {(ai.Rhythm.Pace.TryGetValue(Rhythm.RegionKey(state, blue.Position), out RegionPace p) ? $"{p.Committed:0.0}/{p.Top:0.0}" : "none")}; "
                                       + $"chases {string.Join(", ", ai.Tasks.OfType<InterceptTask>().Select(t => t.Describe(state)))})");
        foreach (AirMissionTask escort in escorts)
            Assert.True(escort.MoverId == 0 && !state.Flights.Any(f => f.SquadronId == escort.SquadronId), $"(M1) its escort {escort.Describe(state)}: ready at a field, never up ahead of its strike");
        Console.WriteLine($"    {strike.Describe(state)} from {own.BaseId} ({own.Name}){(strike.MoverId != 0 ? ", born in the air" : ", at the field")}; escort {escorts[0].Describe(state)}");
    }

    // (M1) An escort the game master brings comes ready at its field and waits there for its strike (AirMissionTask.EscortWaits): not armed
    // while its strike still arms for longer than its own ready-up, armed once the strike is about ready.
    public static void AnEscortIsNeverBornInTheAir()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        Room(sim, 60);
        // (His group 330 nm from Sokol, where MiG-25PDs reach it.)
        var target = new GeoPoint(45, 150);
        TaskForce blue = BlueAt(sim, target);
        SideAiState ai = PlanRound(sim);
        Rhythm.AirArrivalMade made = sim.AI.Rhythm.AirArrival(ai, AirRole.AirSuperiority, AirMission.Escort, target, 2, 2, null, null, inAir: false, probe: false, () => "Escort");
        Assert.True(made != null && made.Flight == null && made.Squadron.Airframes.All(a => a.Status == AirframeStatus.Ready),
                    $"not born in the air: ready at the field ({made?.Unit} at {made?.Squadron?.BaseId}, gate refused {sim.AI.Rhythm.AirGateRefused}, room {Rhythm.AirRoom(state, Red)}, "
                    + $"Sokol starved {Cast.Starved(state, state.Base("sokol"))}, refused {sim.AI.Cast.FieldRefusal(state.Base("sokol"))})");
        // (Its strike arming two hours yet at another squadron of red's.)
        Squadron striker = state.Squadrons.First(s => s.SideId == Red && s.BaseId == "knevichi");
        var pending = new PendingFlight { Id = state.NextId(), Callsign = "Strike", SquadronId = striker.Id, UnitIni = striker.Airframes[0].UnitIni, LoadoutName = "AntiShip", ReadyAt = state.Now.AddHours(2) };
        state.PendingFlights.Add(pending);
        ai.Tasks.Add(new AirMissionTask { Id = state.NextId(), Mission = AirMission.Strike, SquadronId = striker.Id, UnitIni = pending.UnitIni, Callsign = "Strike", Count = 2, TargetId = blue.Id, Launched = true, PendingId = pending.Id });
        var escort = new AirMissionTask { Id = state.NextId(), Mission = AirMission.Escort, SquadronId = made.Squadron.Id, UnitIni = made.Unit, LoadoutName = made.Loadout, Callsign = "Escort", Count = made.Count, TargetId = blue.Id, Point = target };
        ai.Tasks.Add(escort);
        var context = new AiContext { State = state, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog, Ai = ai };
        Assert.True(escort.Execute(context) && !escort.Launched && !state.PendingFlights.Any(p => p.SquadronId == made.Squadron.Id), "held at the field while its strike arms");
        pending.ReadyAt = state.Now;
        Assert.True(escort.Execute(context) && escort.Launched, "armed once its strike is ready");
        // (And the commander's own rule: Commander.AirArrival passes inAir false for an escort, read in its source.)
        string source = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Fixture), "..", "..", "..", "src", "Core", "AI", "CommanderAirArrivals.cs"));
        Assert.True(source.Contains("inAir: mission != AirMission.Escort"), "an escort never born in the air");
    }

    // ((1.0.1: Sokol starved from day 0) An airfield is starved by its own jet fuel, a port by its lanes and ship fuel (Cast.Starved):
    // at the real start of both 1985 Pacific campaigns Sokol, supplied through Korsakov's lane (red: Korsakov starts short of ship fuel), is not
    // starved; Korsakov is judged as before; Sokol with its jet fuel under a quarter of its target is.
    public static void SokolIsNotStarvedAtTheStart()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignSim sim = GameMasterWorlds.Start(id);
            CampaignState state = sim.State;
            BaseDefinition sokol = state.Base("sokol"), korsakov = state.Base("korsakov");
            string Fuel(BaseDefinition b) => $"{b.id}: ship {state.StockOf(b.id).ShipFuelT:0.#} of {Logistics.TargetFor(state, b.id).ShipFuelT:0.#} t, "
                                             + $"jet {state.StockOf(b.id).JetFuelT:0.#} of {Logistics.TargetFor(state, b.id).JetFuelT:0.#} t, lanes red {state.LanesRed?.Invoke(b.id)}";
            Assert.True(!Cast.Starved(state, sokol), $"{id}: Sokol supplied at the start ({Fuel(sokol)})");
            bool korsakovShort = Logistics.TargetFor(state, "korsakov").ShipFuelT > 0
                                 && state.StockOf("korsakov").ShipFuelT < CarrierWings.StarvedFuelShare * Logistics.TargetFor(state, "korsakov").ShipFuelT;
            Assert.True(Cast.Starved(state, korsakov) == (korsakovShort || state.LanesRed?.Invoke("korsakov") == true), $"{id}: Korsakov by its lanes and ship fuel ({Fuel(korsakov)})");
            double jet = state.StockOf("sokol").JetFuelT;
            state.StockOf("sokol").JetFuelT = 0.2 * Logistics.TargetFor(state, "sokol").JetFuelT;
            Assert.True(Logistics.TargetFor(state, "sokol").JetFuelT > 0 && Cast.Starved(state, sokol), $"{id}: Sokol starved under a quarter of its jet fuel ({Fuel(sokol)})");
            state.StockOf("sokol").JetFuelT = jet;
        }
    }

    // (M2) The rhythm's gate: a region whose committed already stands at its top brings nothing (counted), one with room brings and counts what
    // it brought in the region's committed; Back's quiet brings nothing.
    public static void TheRhythmLimitsAirArrivals()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        Room(sim, 80);
        var target = new GeoPoint(45, 150);
        TaskForce blue = BlueAt(sim, target);
        SideAiState ai = PlanRound(sim);
        string region = Rhythm.RegionKey(state, target);
        sim.AI.Rhythm.Measure(Red, ai);
        RegionPace pace = ai.Rhythm.Pace[region];
        Assert.True(pace.Ours > 0 && pace.Top > 0, $"(his group counted in {region}: ours {pace.Ours:0.0}, top {pace.Top:0.0})");
        pace.Committed = pace.Top;
        int refused = sim.AI.Rhythm.AirGateRefused;
        Assert.True(sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 4, 2, null, null, true, false, () => "Full") == null && sim.AI.Rhythm.AirGateRefused > refused,
                    "its top reached: nothing brought");
        state.Now = state.Now.AddHours(0.5);
        ai.CastThrough = state.Now;
        sim.AI.Rhythm.Measure(Red, ai);
        pace = ai.Rhythm.Pace[region];
        double before = pace.Committed;
        Rhythm.AirArrivalMade made = sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 4, 2, null, null, true, false, () => "Room");
        Assert.True(made != null && pace.Committed >= before + made.Count * Battles.SortieAntiShipRating - 1e-6, $"room: brought and counted ({before:0.0} -> {pace.Committed:0.0})");
        Assert.True(pace.Committed <= pace.Top + 1e-6, "never past its top");
        state.Now = state.Now.AddHours(0.5);
        ai.CastThrough = state.Now;
        ai.Rhythm.QuietUntil[region] = state.Now.AddHours(10);
        Assert.True(sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 2, 2, null, null, true, false, () => "Quiet") == null, "Back's quiet: nothing");
    }

    // Red's ships kept busy (RhythmTests.Busy's way): the game master's own sends come before its air in its round, and its share's chases at
    // him would fill his region's top before an arrival asks the gate.
    private static void Busy(CampaignSim sim, SideAiState ai)
    {
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null))
        {
            ai.Tasks.RemoveAll(x => x.MoverId == t.Id);
            ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = t.Id, Since = sim.State.Now });
        }
    }

    // A plan round of red's with the day's own fleet raid open (none flown today, its earliest time passed), his group spotted or not.
    private static void DayPlan(CampaignSim sim, TaskForce blue, SideAiState ai, bool spotted = true)
    {
        CampaignState state = sim.State;
        if (!ai.StrikesToday.TryGetValue(Commander.FleetStrike, out DayStrikes today) || today.Day != state.Now.Date)
            ai.StrikesToday[Commander.FleetStrike] = new DayStrikes { Day = state.Now.Date, Earliest = state.Now.Date };
        Busy(sim, ai);
        if (spotted)
            state.IntelOf(Red).Spotted[blue.Id] = state.Now;
        ai.NextPlan = state.Now;
        sim.AI.Update();
        state.Now = state.Now.AddHours(0.5);
    }

    // ((1.0.3: the game master spawns what it needs)
    // The earlier rule "the day's own raid flies with what exists" no longer holds on a side the game master owns: with no peak, the
    // day's own raid on his group (nothing of red's own in reach) is brought, as the day's one fleet raid. (This test said the opposite before,
    // TheDaysOwnRaidBringsNothing.)
    public static void TheDaysOwnRaidBringsWhatItNeeds()
    {
        var (sim, blue, ai) = PacedRaid();
        CampaignState state = sim.State;
        AirMissionTask strike = null;
        for (int i = 0; i < 24 && strike == null; i++)
        {
            DayPlan(sim, blue, ai);
            strike = ai.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.Strike && t.TargetId == blue.Id && Brought(state, t));
        }
        Assert.True(strike != null, $"the day's own raid brought (gate refused {sim.AI.Rhythm.AirGateRefused}, room {Rhythm.AirRoom(state, Red)}, arrivals {sim.AI.Rhythm.AirArrived})");
        Assert.True(ai.Rhythm.Peak == null || ai.Rhythm.Peak.Region != Rhythm.RegionKey(state, blue.Position), "(no peak in his region: the day's own raid)");
        Assert.True(ai.StrikesToday[Commander.FleetStrike].Flown == 1, "counted as the day's one fleet raid");
    }

    // ((1.0.3) Kept: on a day that is not one of AirPace's air days for the fleet raid, nothing is brought for it
    // (DayAllows comes first); the spotter-at-sea rule: unspotted, no raid goes, only its spotter may.
    public static void TheDaysOwnRaidKeepsAirPaceAndTheSpotter()
    {
        var (sim, blue, ai) = PacedRaid();
        CampaignState state = sim.State;
        bool was = AirPace.Enabled;
        AirPace.Enabled = true;
        try
        {
            DateTime day = Enumerable.Range(1, 60).Select(i => state.Now.Date.AddDays(i)).First(d => !AirPace.Day(state, Red, Commander.FleetStrike, d));
            state.Now = day.AddHours(1);
            for (int i = 0; i < 12; i++)
                DayPlan(sim, blue, ai);
            Assert.True(!ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission is AirMission.Strike or AirMission.Spot && t.TargetId == blue.Id),
                        "not an air day: no raid nor spotter, brought or not");
        }
        finally
        {
            AirPace.Enabled = was;
        }
        var (sim2, blue2, ai2) = PacedRaid();
        for (int i = 0; i < 6; i++)
            DayPlan(sim2, blue2, ai2, spotted: false);
        Assert.True(!ai2.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && t.TargetId == blue2.Id),
                    "unspotted at sea: no raid (its spotter first)");
        Assert.True(ai2.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Spot && t.TargetId == blue2.Id && Brought(sim2.State, t)),
                    $"its spotter brought ({string.Join("; ", ai2.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim2.State)))})");
    }

    // ((1.0.3: "in reach" means "could do it") A squadron of red's with one aircraft of a
    // fitting type in reach can never fly a raid of two: it no longer stops the game master bringing the raid (AnyInReach's `fewest`).
    public static void ALoneAircraftDoesNotStopTheRaid()
    {
        var (sim, blue, ai) = PacedRaid();
        CampaignState state = sim.State;
        var lone = new Squadron { Id = state.NextId(), Name = "Lone Backfire", SideId = Red, BaseId = "knevichi" };
        lone.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = "wp_tu-22m2", Status = AirframeStatus.Maintenance, Until = state.Now.AddDays(30) });
        state.Squadrons.Add(lone);
        AirMissionTask strike = null;
        for (int i = 0; i < 24 && strike == null; i++)
        {
            PacedPlan(sim, blue, ai);
            Busy(sim, ai);
            strike = ai.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.Strike && t.TargetId == blue.Id && Brought(state, t));
        }
        Assert.True(strike != null, "one Backfire in reach (a raid needs two): the raid brought");
    }

    // ((1.0.3) A spotter is sent only from where it holds its target before it is called home
    // (Commander.SpotterInTime: SpotterOffNm off within SpotLeastHours at its cruise speed). Red's only recon a Tu-95RT at Yelizovo, in reach of
    // his carrier group 300 nm off Kadena by a third of its range but not in time: it is not sent, and the game master brings one that is.
    public static void ASpotterThatCannotArriveInTimeIsNotSent()
    {
        AircraftSpec bear = RatingsTests.CatalogOf(1985).Aircraft("wp_tu-95rt");
        Assert.True(Commander.SpotterInTime(bear, Commander.SpotterOffNm + bear.CruiseKnots * Commander.SpotLeastHours - 1)
                    && !Commander.SpotterInTime(bear, Commander.SpotterOffNm + bear.CruiseKnots * Commander.SpotLeastHours + 1), "in time: off within SpotLeastHours");
        var (sim, blue, ai) = PacedRaid();
        CampaignState state = sim.State;
        GeoPoint yelizovo = state.Position(state.Base("yelizovo")), kadena = state.Position(state.Base("kadena"));
        var target = GeoPoint.Offset(kadena, GeoPoint.BearingDeg(kadena, yelizovo), 300);
        blue.Position = target;
        double nm = GeoPoint.DistanceNm(yelizovo, target);
        Assert.True(state.OwnerOf("kadena") == Red && state.OwnerOf("yelizovo") == Red && !Commander.SpotterInTime(bear, nm)
                    && bear.LoadoutsIn(state.Now.Year).Any(l => nm <= bear.RangeNm(l) / 3), $"(Yelizovo {nm:0} nm off: in reach, not in time)");
        var bears = new Squadron { Id = state.NextId(), Name = "Bears", SideId = Red, BaseId = "yelizovo" };
        bears.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = "wp_tu-95rt", Status = AirframeStatus.Ready });
        state.Squadrons.Add(bears);
        AirMissionTask spot = null;
        for (int i = 0; i < 12 && spot == null; i++)
        {
            DayPlan(sim, blue, ai, spotted: false);
            Assert.True(!ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Spot && t.SquadronId == bears.Id), "the Bear never sent");
            spot = ai.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.Spot && t.TargetId == blue.Id && Brought(state, t));
        }
        Assert.True(spot != null, $"a spotter brought instead ({string.Join("; ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(state)))}; room {Rhythm.AirRoom(state, Red)})");
        Squadron from = state.Squadron(spot.SquadronId);
        Assert.True(spot.MoverId != 0 || Commander.SpotterInTime(sim.Catalog.Aircraft(spot.UnitIni), GeoPoint.DistanceNm(state.Position(state.Base(from.BaseId)), target)),
                    $"the one brought holds it in time ({spot.Describe(state)} from {from.BaseId})");
    }

    // ((1.0.3) The game master's own aircraft leave as its ships do, at or under the cap: a
    // Back period after they came, unused, quietly (Rhythm.AirLeave); one seen aloft since keeps its clock from then; a field he looked at keeps
    // them (the trim's refusal); an older save's (no clock) start theirs at the first look. The cap itself unchanged.
    public static void TheCastsUnusedAircraftLeaveAsItsShipsDo()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        Room(sim, 30);
        int cap = Rhythm.AirCapOf(state);
        string unit = "wp_su-15";
        string loadout = sim.Catalog.Aircraft(unit).Loadouts[0].Name;
        double back = Rhythm.Of(state).BackHours;
        var (idle, _) = sim.AI.Cast.MakeAir(Red, state.Base("sokol"), unit, loadout, 2);
        var (flew, _) = sim.AI.Cast.MakeAir(Red, state.Base("knevichi"), unit, loadout, 2);
        Airframe old = new Airframe { Id = state.NextId(), UnitIni = unit, Status = AirframeStatus.Ready, CastAdded = true };
        Squadron yelizovo = state.Squadrons.First(s => s.SideId == Red && s.BaseId == "yelizovo");
        yelizovo.Airframes.Add(old);
        int Cast(Squadron s) => s.Airframes.Count(a => a.CastAdded);
        Assert.True(Cast(idle) == 2 && Cast(flew) == 2 && idle.Airframes.All(a => !a.CastAdded || a.CastSince == state.Now), "(made with their clock)");
        Round(sim);
        Assert.True(old.CastSince == state.Now, "an older save's: its clock starts at the first look");
        for (double h = 0.5; h < back - 4; h += 0.5)
            Later(sim, 0.5);
        // (One of Knevichi's seen up four hours before the Back period ends, down again since; Yelizovo looked at by him then.)
        Airframe up = flew.Airframes.First(a => a.CastAdded);
        up.Status = AirframeStatus.Arming;
        state.IntelOf(Blue).Bases[sim.Invasions.PlaceKey(state.Base("yelizovo"))] = new BaseSighting { Holder = Red, ForcesAt = state.Now };
        Later(sim, 0.5);
        up.Status = AirframeStatus.Ready;
        Assert.True(Cast(idle) == 2 && Cast(flew) == 2, "none gone before a Back period");
        for (int i = 0; i < 12; i++)
            Later(sim, 0.5);
        Assert.True(!state.Squadrons.Contains(idle) || Cast(idle) == 0, $"Sokol's, unused a Back period: gone ({Cast(idle)} left)");
        Assert.True(Cast(flew) == 1 && flew.Airframes.Contains(up), $"Knevichi's: the idle one gone, the one seen arming kept ({Cast(flew)} left)");
        Assert.True(sim.AI.Memory(Red).Rhythm.AirLeftField.ContainsKey("sokol"), "the field kept as left, as after the trim");
        Assert.True(Rhythm.AirCapOf(state) == cap, "the cap unchanged");
        Assert.True(yelizovo.Airframes.Contains(old), "at a field he looked at: kept");
        Assert.True(sim.AI.Rhythm.AirLeft == 3, $"three left in all ({sim.AI.Rhythm.AirLeft})");
    }

    // (M3) A squadron of red's with a fitting type in reach, all its aircraft resting: nothing brought for the raid (it flies in its turn).
    public static void NothingComesWhileAFittingSquadronIsInReach()
    {
        var (sim, blue, ai) = PacedRaid();
        CampaignState state = sim.State;
        var resting = new Squadron { Id = state.NextId(), Name = "Resting Backfires", SideId = Red, BaseId = "knevichi" };
        for (int i = 0; i < 8; i++)
            resting.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = "wp_tu-22m2", Status = AirframeStatus.Maintenance, Until = state.Now.AddDays(30) });
        state.Squadrons.Add(resting);
        for (int i = 0; i < 12; i++)
            PacedPlan(sim, blue, ai);
        Assert.True(!ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && Brought(state, t)),
                    "a fitting squadron in reach, resting: no raid brought");
    }

    // (S7) The looked-at history along the way out: a circle he swept since the flight's take-off on its way out, the intel not cleared,
    // keeps its birth short of it.
    public static void TheWayOutKeepsOutOfHisLookedAtHistory()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        BaseDefinition field = state.Base("knevichi");
        GeoPoint home = state.Position(field), aim = GeoPoint.Offset(home, 80, 600);
        GeoPoint? clear = sim.AI.Cast.AirSpot(field, aim, "wp_tu-22m2", out double clearNm);
        Assert.True(clear != null && clearNm >= 200, $"(a place {clearNm:0} nm out with nothing looked at)");
        GeoPoint swept = GeoPoint.Offset(home, 80, clearNm / 2);
        state.IntelOf(Blue).Looked.Add(new LookedAt { Key = "test", At = swept, SurfaceNm = 20, MaxNm = 40, From = state.Now, Until = state.Now });
        GeoPoint? kept = sim.AI.Cast.AirSpot(field, aim, "wp_tu-22m2", out double keptNm);
        Assert.True(kept == null || keptNm < clearNm / 2 - 40 + 1e-6, $"short of his look: {keptNm:0} nm out (the look at {clearNm / 2:0} nm, 40 nm reach)");
    }

    // (S7) No air arrival at a field he looked at, a starved one or one he holds: another field, or none.
    public static void NoArrivalAtALookedAtStarvedOrLostField()
    {
        foreach (string how in new[] { "looked", "starved", "his" })
        {
            CampaignSim sim = World();
            CampaignState state = sim.State;
            Room(sim, 60);
            GeoPoint knevichi = state.Position(state.Base("knevichi"));
            var target = GeoPoint.Offset(knevichi, 150, 250);
            BlueAt(sim, target);
            SideAiState ai = PlanRound(sim);
            if (how == "looked")
                state.IntelOf(Blue).Bases[sim.Invasions.PlaceKey(state.Base("knevichi"))] = new BaseSighting { Holder = Red, ForcesAt = state.Now };
            else if (how == "starved")
            {
                // (An airfield is starved by its jet fuel: Cast.Starved.)
                Logistics.TargetFor(state, "knevichi").JetFuelT = 1000;
                state.StockOf("knevichi").JetFuelT = 0;
            }
            else
                state.SetOwner("knevichi", Blue);
            Rhythm.AirArrivalMade made = sim.AI.Rhythm.AirArrival(ai, AirRole.AntiShip, AirMission.Strike, target, 4, 2, null, null, true, false, () => "X");
            Assert.True(made == null || made.Squadron.BaseId != "knevichi", $"{how}: not at Knevichi ({made?.Squadron.BaseId})");
        }
    }

    // (S2, S3, S7) The field test both ways (an intel report on the field refuses an arrival and a trim alike); a land front holding a squadron
    // refuses its trim; a detachment trimmed lowers its parent's record; a parent with detachments never leaves whole.
    public static void TheTrimsOtherRefusals()
    {
        CampaignSim sim = OverTheAirCap();
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory(Red);
        sim.AI.Cast.Run(Red, ai);
        // ((1.0.1, the new starting air forces) Knevichi's largest squadron (4 now; 8 or more before).)
        Squadron root = state.Squadrons.Where(s => s.SideId == Red && s.BaseId == "knevichi" && s.ParentId == 0).OrderByDescending(s => s.Airframes.Count).ThenBy(s => s.Id).First();
        int start = ai.Squadrons[root.Id].Start;
        var det = new Squadron { Id = state.NextId(), Name = $"{root.Name} det.", SideId = Red, BaseId = "sokol", ParentId = root.Id };
        for (int i = 0; i < 3; i++)
            det.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = root.Airframes[0].UnitIni, Status = AirframeStatus.Ready });
        state.Squadrons.Add(det);
        Assert.True(sim.AI.Cast.SquadronRefusal(root, whole: true) == "detachments of it at other fields" && sim.AI.Cast.SquadronRefusal(root) == null, "the parent: never whole, a share may go");
        Assert.True(sim.AI.Cast.RemoveSquadronQuietly(det, 3) == null && !state.Squadrons.Contains(det) && ai.Squadrons[root.Id].Start == start - 3, "the detachment gone, its parent's record lowered");
        // (An intel report of his on Sokol: no trim there, no arrival there.)
        Squadron sokol = state.Squadrons.First(s => s.SideId == Red && s.BaseId == "sokol");
        state.IntelReports.Of(Blue).Reports.Add(new IntelReport { Id = state.NextId(), SideId = Blue, AboutSideId = Red, Kind = ReportKind.BaseActivity, BaseId = "sokol", At = state.Now });
        Assert.True(sim.AI.Cast.SquadronRefusal(sokol) == "an intelligence report on its field" && sim.AI.Cast.FieldRefusal(state.Base("sokol")) != null, "an intel report: trim and arrival refused alike");
        // (A land front holding a squadron.)
        Squadron front = state.Squadrons.First(s => s.SideId == Red && s.BaseId == "yelizovo");
        state.FrontSupports.Add(new FrontSupport { Id = state.NextId(), SquadronId = front.Id, BaseId = "yelizovo", UnitIni = front.Airframes[0].UnitIni, Count = 1 });
        Assert.True(sim.AI.Cast.SquadronRefusal(front) == "on a land front", "on a land front: refused");
    }

    // (S7) In Career his side counts whole: every squadron of his side at a field, the allies under the other commanders included.
    public static void InCareerHisWholeSideCounts()
    {
        CampaignSim sim = RhythmTests.EastAsia(Difficulty.Normal, CampaignMode.Career);
        CampaignState state = sim.State;
        state.NoShipCap = false;
        int all = state.Squadrons.Where(s => s.SideId == Blue && s.AirliftOf == null && s.DetachedFromHullId == 0).Sum(s => s.Airframes.Count);
        Assert.True(Rhythm.HisLandAircraft(state) == all && all > 0, $"his whole side: {Rhythm.HisLandAircraft(state)} of {all}");
    }

    // An older save (no Squadron.CastAdded, no RhythmState.AirLeftField) loads and plays: its squadrons all count, a round trims and brings as
    // the rules say, nothing breaks.
    public static void AnOlderSaveLoadsAndPlays()
    {
        CampaignSim sim = OverTheAirCap();
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "p6" };
        string json = CampaignSave.Write(sim.State, header);
        string old = System.Text.RegularExpressions.Regex.Replace(json, ",\\s*\"CastAdded\"\\s*:\\s*(true|false)", "");
        old = System.Text.RegularExpressions.Regex.Replace(old, ",\\s*\"AirLeftField\"\\s*:\\s*\\{[^}]*\\}", "");
        Assert.True(old != json && !old.Contains("\"CastAdded\"") && !old.Contains("\"AirLeftField\""), "(the fields taken out of the save)");
        CampaignState loaded = CampaignSave.Read(old, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"(loaded: {refused})");
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        Assert.True(Rhythm.LandAircraft(loaded, Red) == Rhythm.LandAircraft(sim.State, Red) && loaded.Squadrons.All(s => !s.CastAdded)
                    && loaded.AiSides[Red].Rhythm.AirLeftField.Count == 0, "its squadrons all count, none the cast's");
        int before = Rhythm.LandAircraft(loaded, Red);
        for (int i = 0; i < 3; i++)
        {
            loaded.Now = loaded.Now.AddHours(0.5);
            SideAiState ai = again.AI.Memory(Red);
            ai.NextPlan = loaded.Now;
            again.AI.Update();
        }
        Assert.True(Rhythm.LandAircraft(loaded, Red) < before && again.AI.Rhythm.AirTrims > 0, $"it plays: trimmed to {Rhythm.LandAircraft(loaded, Red)} of {before}");
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework P4, package A, counters) What the game master's counter is, on East
// Asia 1985 as the mod ships it: the table by the kind of his task force (Rhythm.CounterOf), each arrival reading its own group with its own
// roll (Rhythm.Lean), the group of the counter's kind among the nearest few (Commander.SendToShare), his last move answered once (Rhythm.
// Answer), his exposed group one plan in four (Rhythm.ExposedFirst, InOrder), and the return strike after his strike on one of its bases, by air
// or a salvo from his ships (Rhythm.OnStrikeLanded, Commander.ReturnStrikes), a counter raid on top of the everyday raids, at most two a day.
internal static class CounterTests
{
    private const string Red = "red", Blue = "blue";

    private static CampaignSim EastAsia(Difficulty difficulty = Difficulty.Normal, CampaignMode mode = CampaignMode.TheatreCommander) => RhythmTests.EastAsia(difficulty, mode);

    // East Asia with its campaign.json changed (a fresh copy, not the shared one), red taken over as RhythmTests.EastAsia.
    private static CampaignSim EastAsiaWith(Action<CampaignDefinition> change)
    {
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        change(definition);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, Difficulty = Difficulty.Normal }), RhythmTests.Nav("east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Intel.Clear();
        // ((1.0.1 package 5, item 19) A world built far over the game master's cap: off here; the cap's own tests turn it on (GameMasterCapTests).)
        sim.State.NoShipCap = true;
        sim.State.NoFarSea = true;
        SideAiState red = sim.AI.Memory(Red);
        red.TakenOver = true;
        red.TakeoverAt = sim.State.Now;
        RhythmTests.AllHome(sim);
        return sim;
    }

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static Rhythm RhythmOf(CampaignSim sim) => sim.AI.Rhythm;

    private static TaskForce Group(CampaignSim sim, string name) => RhythmTests.Group(sim, name);

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at) => RhythmTests.AtSea(sim, name, at);

    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Base(baseId));

    // Red's plan round at `when` (CampaignAI.Update: the rhythm, the cast, the commander), nothing moving meanwhile.
    private static void PlanAt(CampaignSim sim, DateTime when)
    {
        sim.State.Now = when;
        Ai(sim).NextPlan = when;
        sim.AI.Update();
    }

    // A point on open water `nm` from `from`, the first bearing from `first` on (in 15-degree steps) that is, and `also` holds.
    private static GeoPoint OpenFrom(CampaignSim sim, GeoPoint from, double nm, int first = 0, Func<GeoPoint, bool> also = null)
    {
        for (int i = 0; i < 24; i++)
        {
            GeoPoint p = GeoPoint.Offset(from, first + 15 * i, nm);
            if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && (also == null || also(p)))
                return p;
        }
        throw new InvalidOperationException($"no open water {nm} nm from {from}");
    }

    // Red's strikes at `target` now (its anti-ship raids' tasks).
    private static List<AirMissionTask> RaidsAt(CampaignSim sim, TaskForce target) =>
        Ai(sim).Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Strike && t.TargetId == target.Id).ToList();

    private static List<AirMissionTask> StrikesOn(CampaignSim sim, string baseId) =>
        Ai(sim).Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.StrikeBase && t.BaseId == baseId).ToList();

    // Every blue squadron at `field` moved to Andersen: red knows no aircraft there (the truth's KnownAircraft), so no everyday strike picks it.
    private static void EmptyField(CampaignSim sim, string field)
    {
        foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == Blue && s.BaseId == field))
            s.BaseId = "andersen";
    }

    // ((1.0.1, new starting air forces, about a third) Red's squadrons at `field` brought to `each` aircraft of their type, ready,
    // with the stores for them (a scene written on the old numbers).
    internal static void Bring(CampaignSim sim, string field, int each)
    {
        foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == Red && s.BaseId == field && s.Airframes.Count > 0).ToList())
        {
            string unit = s.Airframes[0].UnitIni;
            int add = each - s.Airframes.Count;
            if (add <= 0)
                continue;
            for (int i = 0; i < add; i++)
                s.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = unit, Status = AirframeStatus.Ready });
            if (sim.Catalog.Aircraft(unit) is AircraftSpec spec)
            {
                Logistics.AddAircraftStores(Logistics.TargetFor(sim.State, field), sim.Catalog, spec, add);
                Logistics.AddAircraftStores(sim.State.StockOf(field), sim.Catalog, spec, add);
            }
        }
    }

    // His air strike from Misawa landed on Knevichi now (BaseStrikes.Landed as it tells it).
    private static void StruckFromMisawa(CampaignSim sim)
    {
        // ((1.0.1, new starting air forces: the 432nd TFW removed) The JASDF 3rd Air Wing's F-1s from Misawa.)
        Squadron phantoms = sim.State.Squadrons.First(s => s.Name == "3rd Air Wing");
        Assert.True(phantoms.BaseId == "misawa", "(the 3rd Air Wing at Misawa)");
        sim.AI.Rhythm.OnStrikeLanded(new StrikeLanded { Base = sim.State.Base("knevichi"), AttackerSideId = Blue, SquadronId = phantoms.Id, Weight = 1000, LaunchedAt = sim.State.Now });
    }

    // A surface group of his the table reads as one (not a carrier's, a landing force, nor submarines): its name; failing one, a group of his
    // made, in port at Yokosuka, of two new ships of the first class of the campaign's that makes one.
    internal static string SurfaceGroup(CampaignSim sim)
    {
        TaskForce his = sim.State.TaskForces.FirstOrDefault(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count >= 2 && sim.AI.Rhythm.CounterOf(Red, t, "").Why.StartsWith("a surface group"));
        if (his != null)
            return his.Name;
        foreach (string unit in sim.State.TaskForces.SelectMany(t => t.Ships).Select(h => h.UnitIni).Distinct().ToList())
        {
            var group = new TaskForce { Id = sim.State.NextId(), Name = "Surface Group", SideId = Blue, Nation = "US", PortId = "yokosuka", Position = At(sim, "yokosuka") };
            for (int i = 0; i < 2; i++)
            {
                var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"Surface {i + 1}" };
                Logistics.Fill(hull, sim.Catalog.Ship(unit));
                group.Ships.Add(hull);
            }
            if (sim.Catalog.IsSubmarine(unit) || CarrierAir.IsCarrier(sim.Catalog, sim.Catalog.Ship(unit), group.Ships[0]) || !sim.AI.Rhythm.CounterOf(Red, group, "").Why.StartsWith("a surface group"))
                continue;
            sim.State.TaskForces.Add(group);
            return group.Name;
        }
        throw new InvalidOperationException("no class makes a surface group");
    }

    // A missile submarine's template drawn for `arrival` (an everyday draw, no capital group); where none of red's missile submarine
    // templates may be drawn so (sov_ssgn lists the Oscar, over Commander.CapitalTonnes: a capital template, Rhythm.CapitalTemplate), any
    // submarine template in its place.
    internal static bool MissileSubmarineDrawn(CampaignSim sim, Arrival arrival)
    {
        GroupTemplateDefinition template = arrival == null ? null : GroupTemplates.ById(sim.State, arrival.TemplateId);
        bool drawable = GroupTemplates.Of(sim.State, Red).Any(t => Rhythm.MissileSubmarine(t) && !sim.AI.Rhythm.CapitalTemplate(t)
                                                                   && t.slots.SelectMany(s => s.classes.Keys).Any(u => sim.Catalog.Ship(u) != null));
        return template != null && template.kind == "submarine" && (Rhythm.MissileSubmarine(template) || !drawable);
    }

    // A point of open water `nm` from Knevichi more than Commander.ThreatNm from every base of red's: no threat to its bases (Commander.Defend's
    // raids, exempt from the 4 h gap at a depot's threat, stay out of the counter raids' tests).
    private static GeoPoint OffRed(CampaignSim sim, double nm, GeoPoint? from = null)
    {
        bool Clear(GeoPoint p) => sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Red)
            .All(b => GeoPoint.DistanceNm(sim.State.Position(b), p) > (sim.State.IsDepot(b) ? Commander.DepotThreatNm : Commander.ThreatNm) + 20);
        for (double d = nm; d <= nm + 300; d += 30)
            for (int i = 0; i < 24; i++)
            {
                GeoPoint p = GeoPoint.Offset(from ?? At(sim, "knevichi"), 15 * i, d);
                if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && Clear(p))
                    return p;
            }
        throw new InvalidOperationException("no open water clear of red's bases");
    }

    // His group `group` held by a spotter of red's now (SideIntel.Spotted: a raid at it may go).
    private static void Spot(CampaignSim sim, TaskForce group) => sim.State.IntelOf(Red).Spotted[group.Id] = sim.State.Now;

    // --- A1: the table ---------------------------------------------------------------------------------------------------------------

    // (A1: the table plus what he just did, both always) The table by the kind of his task force: a carrier group a
    // missile submarine and the extra raid; every other group of his without a carrier (an escort group, an ASW group, any pair of warships
    // whatever its weak arm) the extra raid AND a surface action group, in open ocean a missile submarine and the raid; a landing force the raid;
    // his submarines nothing (never a raid).
    public static void TheTableAnswersEachKindOfHisTaskForce()
    {
        CampaignSim sim = EastAsia();
        Rhythm rhythm = RhythmOf(sim);
        var (region, _) = RhythmTests.RedWaters(sim);
        var (ocean, _) = RhythmTests.OpenOcean(sim);
        Assert.True(rhythm.HasMissileSubmarines(Red) && GroupTemplates.Of(sim.State, Red).Any(t => t.id == "sov_ssgn" && Rhythm.MissileSubmarine(t)), "(red's sov_ssgn: a missile submarine)");

        // ((1.0.1: so a carrier can get something else than a sub engagement) A carrier group as any surface group: a
        // surface action group and the raid, in open ocean the missile submarine; the answer still knows she is a carrier.)
        Rhythm.CounterAnswer carrier = rhythm.CounterOf(Red, Group(sim, "CVBG Midway"), region);
        Assert.True(carrier.Kind == "surfaceAction" && !carrier.MissileSubmarine && carrier.Raid && carrier.Carrier, $"a carrier group: a surface action group and the raid ({carrier.Kind}, {carrier.Why})");
        Rhythm.CounterAnswer carrierFar = rhythm.CounterOf(Red, Group(sim, "CVBG Midway"), ocean);
        Assert.True(carrierFar.Kind == "submarine" && carrierFar.MissileSubmarine && carrierFar.Raid && carrierFar.Carrier, $"a carrier group in open ocean: a missile submarine and the raid ({carrierFar.Why})");

        TaskForce escorts = Group(sim, "Escort Flotilla 3");
        escorts.Mission = new GroupMission { Kind = MissionKind.Escort };
        Rhythm.CounterAnswer escort = rhythm.CounterOf(Red, escorts, region);
        Assert.True(escort.Kind == "surfaceAction" && !escort.MissileSubmarine && escort.Raid, $"an escort group: a surface action group and the raid ({escort.Why})");
        Rhythm.CounterAnswer far = rhythm.CounterOf(Red, escorts, ocean);
        Assert.True(far.Kind == "submarine" && far.MissileSubmarine && far.Raid, $"in open ocean: a missile submarine and the raid ({far.Why})");
        escorts.Mission = null;
        TaskForce asw = sim.State.TaskForces.FirstOrDefault(t => t.SideId == Blue && t.Convoy == null && Commander.KindOf(sim.State, sim.Catalog, t) == Commander.GroupKind.Asw);
        Assert.True(asw != null, "(an ASW group of his)");
        Rhythm.CounterAnswer aswAnswer = rhythm.CounterOf(Red, asw, region);
        Assert.True(aswAnswer.Kind == "surfaceAction" && aswAnswer.Raid, $"an ASW group ({asw.Name}): a surface action group and the raid ({aswAnswer.Why})");

        // (Every pair of his warships without a carrier, whatever its weak arm: both. The classes are taken from both sides' groups: the table
        // reads the ships, not their flag.)
        List<Hull> hulls = sim.State.TaskForces.Where(t => t.Convoy == null).SelectMany(t => t.Ships)
            .Where(h => Commander.RoleOf(sim.State, sim.Catalog, h) is Commander.ShipRole.Escort or Commander.ShipRole.Capital
                        && !CarrierAir.IsCarrier(sim.Catalog, sim.Catalog.Ship(h.UnitIni), h))
            .GroupBy(h => h.UnitIni).Select(g => g.First()).ToList();
        Assert.True(hulls.Count >= 4, "(warship classes to pair)");
        for (int i = 0; i + 1 < hulls.Count; i += 2)
        {
            var pair = new TaskForce { Id = 990000 + i, Name = "Pair", SideId = Blue, Nation = "US" };
            pair.Ships.Add(hulls[i]);
            pair.Ships.Add(hulls[i + 1]);
            Rhythm.CounterAnswer both = rhythm.CounterOf(Red, pair, region);
            Assert.True(both.Kind == "surfaceAction" && both.Raid, $"{hulls[i].UnitIni} + {hulls[i + 1].UnitIni}: a surface action group and the raid ({both.Kind}, {both.Why})");
        }

        TaskForce landing = Group(sim, "ARG Alpha");
        Assert.True(sim.Invasions.Battalions(landing) > 0, "(ARG Alpha: battalions aboard)");
        Rhythm.CounterAnswer landingAnswer = rhythm.CounterOf(Red, landing, region);
        Assert.True(landingAnswer.Kind == null && landingAnswer.Raid && landingAnswer.Why == "a landing force", $"a landing force: the raid ({landingAnswer.Why})");

        Rhythm.CounterAnswer boats = rhythm.CounterOf(Red, Group(sim, "SUBRON 1"), region);
        Assert.True(boats.Kind == null && !boats.Raid, "his submarines: nothing from the table, never a raid");
    }

    // --- A2: each arrival its own group and roll -------------------------------------------------------------------------------------

    // (A2: each new group reads the kind of the task force it is sent at, with its own roll) Midway, an escort group and DESRON 15 in
    // one region: three arrivals at one plan, each on its own roll forced on, read each its own group's answer (and, for Midway,
    // 1.0.1: a surface action group and the raid at each, Midway's marked a carrier's), Midway's drawn a surface action group; over 300 seeded plans the three rolls
    // differ at least a quarter of the time.
    public static void EachArrivalReadsItsOwnGroupWithItsOwnRoll()
    {
        CampaignSim sim = EastAsia();
        Rhythm rhythm = RhythmOf(sim);
        SideAiState ai = Ai(sim);
        var (region, at) = RhythmTests.RedWaters(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", at);
        TaskForce escorts = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(at, 90, 25));
        escorts.Mission = new GroupMission { Kind = MissionKind.Escort };
        TaskForce desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(at, 270, 25));
        rhythm.Measure(Red, ai);
        RegionPace pace = RhythmTests.Pace(sim, region);
        Assert.True(pace.Group(midway.Id) != null && pace.Group(escorts.Id) != null && pace.Group(desron.Id) != null, "(all three in one region)");
        double counter = Rhythm.Of(sim.State).Counter;
        DateTime start = sim.State.Now;
        TaskForce[] his = { midway, escorts, desron };
        bool AllRoll() => his.Select((t, n) => Rhythm.LeanRoll(sim.State, Red, region, t.Id, n, counter)).All(x => x);
        int minute = 0;
        while (!AllRoll())
            sim.State.Now = start.AddMinutes(++minute);
        Rhythm.CounterAnswer[] answers = his.Select((t, n) => rhythm.Lean(Red, ai, pace, pace.Group(t.Id), n)).ToArray();
        Assert.True(answers.All(a => a != null) && answers.Select((a, n) => a.Why == rhythm.CounterOf(Red, his[n], region).Why).All(x => x)
                    && answers[0].Carrier && answers.All(a => a.Kind == "surfaceAction") && answers.All(a => a.Raid),
                    "three answers, each its own group's: " + string.Join("; ", answers.Select(a => $"{a?.Kind} ({a?.Why})")));
        // ((1.0.1: so a carrier can get something else than a sub engagement) Midway's too a surface action group in
        // red's waters. Most of her floor already sent at her: a group brings her to the band, so the counter's kind is drawn; RhythmTests.
        // AnArrivalFitsTheGap holds the draw by weight when none of the kind could.)
        HisGroup her = pace.Group(midway.Id);
        her.Committed = Math.Max(0, her.Least - 5);
        Arrival drawn = rhythm.Draw(Red, ai, pace, ArrivalPurpose.Everyday, 1e6, capital: false, her, 0);
        Assert.True(drawn != null && GroupTemplates.ById(sim.State, drawn.TemplateId)?.kind == "surfaceAction", $"at Midway: a surface action group drawn ({drawn?.TemplateId})");

        int differ = 0;
        for (int i = 0; i < 300; i++)
        {
            sim.State.Now = start.AddMinutes(30 * i);
            if (his.Select((t, n) => Rhythm.LeanRoll(sim.State, Red, region, t.Id, n, counter)).Distinct().Count() > 1)
                differ++;
        }
        Assert.True(differ >= 75, $"the three rolls differ at {differ} of 300 plans");
    }

    // (Subs are never capital) Midway at sea with next to nothing sent at her, an everyday draw on each lean roll of
    // hers (no attack roll): the missile submarine comes although it is less than the band's floor (builder A's floor went), and a second
    // arrival is drawn at her in the same plan, never taking what is sent at her past her top; sov_ssgn with an Oscar comes on such an
    // ordinary day (a submarine is never a capital class). At a surface group of his (DESRON 15) a lean draws one arrival, no second.
    // ((1.0.1: so a carrier can get something else than a sub engagement) In open ocean, where her answer is still
    // the missile submarine: in red's waters she draws a surface action group as any surface group, TheTableAnswersEachKindOfHisTaskForce.)
    public static void TheCarriersMissileSubmarineComesUnderTheFloorWithASecondArrival()
    {
        CampaignSim sim = EastAsia();
        Rhythm rhythm = RhythmOf(sim);
        SideAiState ai = Ai(sim);
        var (region, at) = RhythmTests.OpenOcean(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", at);
        double counter = Rhythm.Of(sim.State).Counter;
        DateTime start = sim.State.Now;
        int under = 0, seconds = 0, oscars = 0, draws = 0, regionSeconds = 0;
        for (int minute = 0; minute < 6000 && (under < 3 || oscars == 0); minute++)
        {
            sim.State.Now = start.AddMinutes(minute);
            if (!Rhythm.LeanRoll(sim.State, Red, region, midway.Id, 0, counter) || Rhythm.AttackRoll(sim.State, Red, midway.Id, counter))
                continue;
            ai.Arrivals.Clear();
            rhythm.Measure(Red, ai);
            RegionPace pace = RhythmTests.Pace(sim, region);
            HisGroup her = pace.Group(midway.Id);
            Arrival first = rhythm.Draw(Red, ai, pace, ArrivalPurpose.Everyday, 1e6, capital: false, her, 0);
            if (first == null)
                continue;
            draws++;
            GroupTemplateDefinition template = GroupTemplates.ById(sim.State, first.TemplateId);
            Assert.True(template.kind == "submarine", $"at Midway on the lean: the counter's kind ({first.TemplateId})");
            double strength = sim.AI.Cast.StrengthOf(first.Classes);
            List<Arrival> atHer = ai.Arrivals.Where(a => a.TargetId == midway.Id && a.Decided == sim.State.Now).ToList();
            Assert.True(ai.Arrivals.All(a => a.TargetId == midway.Id), "no arrival at any other group");
            double sent = atHer.Sum(a => sim.AI.Cast.StrengthOf(a.Classes));
            Assert.True(sent <= her.Top + 1e-6 && atHer.Count <= 2, $"never past her top: {sent:0.0} of {her.Top:0.0}, {atHer.Count} arrivals");
            if (strength < her.Least - 1e-6)
            {
                under++;
                Assert.True(atHer.Count == 2, $"under the floor ({strength:0.0} < {her.Least:0.0}): a second arrival at her in the same plan ({atHer.Count})");
            }
            if (atHer.Count == 2)
            {
                seconds++;
                // (The second due a seeded EverydayGapHours after the first, never with it.)
                double gap = (atHer[1].Due - atHer[0].Due).TotalHours;
                Assert.True(atHer[0] == first && gap >= Rhythm.EverydayGapHours.Least - 1e-9 && gap <= Rhythm.EverydayGapHours.Most + 1e-9,
                            $"the second due {gap:0.00} h after the first");
                // (Within the region's top too: drawn again with the region's room just under what the two came to, the two stay under it.)
                double room = sent - 1;
                ai.Arrivals.Clear();
                rhythm.Measure(Red, ai);
                RegionPace again = RhythmTests.Pace(sim, region);
                if (rhythm.Draw(Red, ai, again, ArrivalPurpose.Everyday, room, capital: false, again.Group(midway.Id), 0) != null)
                {
                    double both = ai.Arrivals.Where(a => a.TargetId == midway.Id).Sum(a => sim.AI.Cast.StrengthOf(a.Classes));
                    Assert.True(both <= room + 1e-6, $"within the region's room: {both:0.0} of {room:0.0} ({ai.Arrivals.Count} arrivals)");
                    if (ai.Arrivals.Count == 2)
                        regionSeconds++;
                }
            }
            if (first.TemplateId == "sov_ssgn" && first.Classes.Contains("wp_ssgn_oscar1"))
                oscars++;
        }
        Assert.True(under >= 3 && seconds >= 3 && regionSeconds >= 1, $"the missile submarine under the floor {under} times, a second arrival {seconds} times (of {draws} draws; {regionSeconds} under a tight region room)");
        Assert.True(oscars > 0, $"sov_ssgn with an Oscar drawn on an ordinary day ({oscars} of {draws})");

        // (A surface group of his: one arrival on its lean, no second.)
        CampaignSim other = EastAsia();
        SideAiState red = Ai(other);
        TaskForce desron = AtSea(other, "DESRON 15", RhythmTests.RedWaters(other).At);
        string there = Rhythm.RegionKey(other.State, desron.Position);
        DateTime t0 = other.State.Now;
        int leaned = 0;
        for (int minute = 0; minute < 3000 && leaned < 5; minute++)
        {
            other.State.Now = t0.AddMinutes(minute);
            if (!Rhythm.LeanRoll(other.State, Red, there, desron.Id, 0, counter) || Rhythm.AttackRoll(other.State, Red, desron.Id, counter))
                continue;
            red.Arrivals.Clear();
            other.AI.Rhythm.Measure(Red, red);
            RegionPace pace = RhythmTests.Pace(other, there);
            if (other.AI.Rhythm.Draw(Red, red, pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(desron.Id), 0) == null)
                continue;
            leaned++;
            Assert.True(red.Arrivals.Count == 1, $"at DESRON 15: one arrival ({red.Arrivals.Count})");
        }
        Assert.True(leaned >= 5, $"(DESRON 15's leans drawn: {leaned})");
    }

    // --- A3: the group of the counter's kind ------------------------------------------------------------------------------------------

    // Red's free groups by the kind of their template: a surface action group and one of another kind, both fit to be sent by the share.
    private static (TaskForce Sag, TaskForce Other) TwoKinds(CampaignSim sim)
    {
        string KindOf(TaskForce t) => GroupTemplates.TemplateOf(sim.State, sim.Catalog, t)?.kind;
        List<TaskForce> sendable = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && Commander.ShareSends(sim.State, sim.Catalog, Ai(sim), t)
                                                                   && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni)).ToList();
        TaskForce sag = sendable.FirstOrDefault(t => KindOf(t) == "surfaceAction");
        TaskForce other = sendable.FirstOrDefault(t => KindOf(t) != null && KindOf(t) != "surfaceAction" && KindOf(t) != "capital");
        Assert.True(sag != null && other != null, "(red has a surface action group and another kind fit to be sent)");
        return (sag, other);
    }

    // His escort group (a big one: the four escort flotillas, an Escort mission) in red's waters 300 nm and more from every base, the two red
    // groups free at `sagNm` and `otherNm` from it, everything else of red's busy; red's plan at the first minute whose counter roll at him is
    // `roll`. Whether the surface action group was sent first (its chase of him given first: its task's id), null for neither sent; and who.
    private static (bool? Sag, string Who) SentFirst(double sagNm, double otherNm, bool roll)
    {
        CampaignSim sim = EastAsia();
        var (region, at) = RhythmTests.RedWaters(sim, clearNm: 310);
        TaskForce his = AtSea(sim, "Escort Flotilla 1", at);
        foreach (string name in new[] { "Escort Flotilla 2", "Escort Flotilla 3", "Escort Flotilla 4" })
        {
            TaskForce more = Group(sim, name);
            his.Ships.AddRange(more.Ships);
            more.Ships.Clear();
        }
        sim.State.TaskForces.RemoveAll(t => t.SideId == Blue && t.Ships.Count == 0);
        his.Mission = new GroupMission { Kind = MissionKind.Escort };
        RhythmTests.Busy(sim);
        var (sag, other) = TwoKinds(sim);
        SideAiState ai = Ai(sim);
        foreach (TaskForce red in new[] { sag, other })
        {
            ai.Tasks.RemoveAll(t => t.MoverId == red.Id);
            if (!red.AtSea)
                sim.Orders.Sortie(red);
            red.Route.Clear();
            red.LeavingPortUntil = default;
        }
        sag.Position = OpenFrom(sim, at, sagNm, 0);
        other.Position = OpenFrom(sim, at, otherNm, 180);
        Assert.True(sim.AI.Rhythm.CounterOf(Red, his, region).Kind == "surfaceAction", "(the answer at his escort group: a surface action group)");
        DateTime start = sim.State.Now;
        int minute = 0;
        while (Rhythm.CounterRoll(sim.State, Red, his.Id, Rhythm.Of(sim.State).Counter) != roll)
            sim.State.Now = start.AddMinutes(minute += 30);
        PlanAt(sim, start.AddMinutes(minute));
        List<InterceptTask> chases = ai.Tasks.OfType<InterceptTask>().Where(c => c.TargetId == his.Id && (c.MoverId == sag.Id || c.MoverId == other.Id)).OrderBy(c => c.Id).ToList();
        string who = string.Join("; ", chases.Select(c => $"{sim.State.Mover(c.MoverId).Name} (task {c.Id})")) + $" | SAG {sag.Name} {sagNm} nm, other {other.Name} {otherNm} nm";
        return (chases.Count == 0 ? (bool?)null : chases[0].MoverId == sag.Id, who);
    }

    // (A3: among the nearest few of its groups already at sea, the one of the counter's kind is sent) Free red groups 300 and 320 nm
    // off his escort group, the farther a surface action group: on a counter roll the farther is sent first, off it the nearer; one 40 % farther
    // (420 nm, outside the 25 % and 30 nm of the nearest) never.
    public static void TheShareSendsTheGroupOfTheCountersKind()
    {
        var on = SentFirst(320, 300, roll: true);
        Assert.True(on.Sag == true, $"on a counter roll: the surface action group 320 nm off first ({on.Who})");
        var off = SentFirst(320, 300, roll: false);
        Assert.True(off.Sag == false, $"off it: the nearer first ({off.Who})");
        var farther = SentFirst(420, 300, roll: true);
        Assert.True(farther.Sag == false, $"one 40 % farther: never first ({farther.Who})");
    }

    // --- A4: his last move ------------------------------------------------------------------------------------------------------------

    // (A last move is not struck off unless its answer was actually sent) He sank a red
    // surface group, no field of red's reaches him (the answer: a submarine): an arrival drawn at Midway on its lean that is no submarine leaves
    // the record for the next roll; one that is a submarine strikes it off. Nor is anything written by the answer alone.
    public static void HisLastMoveIsStruckOffOnlyByItsAnswer()
    {
        CampaignSim sim = EastAsia();
        Rhythm rhythm = RhythmOf(sim);
        SideAiState ai = Ai(sim);
        var (region, at) = RhythmTests.RedWaters(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", at);
        sim.State.Squadrons.RemoveAll(s => s.SideId == Red);
        DateTime start = sim.State.Now;
        int other = 0, boats = 0;
        for (int minute = 0; minute < 3000 && (other == 0 || boats == 0); minute++)
        {
            sim.State.Now = start.AddMinutes(minute);
            if (!Rhythm.LeanRoll(sim.State, Red, region, midway.Id, 0, Rhythm.Of(sim.State).Counter))
                continue;
            ai.Arrivals.Clear();
            ai.Rhythm.LastMove.Clear();
            SankRedShip(sim, midway, at);
            rhythm.Measure(Red, ai);
            RegionPace pace = RhythmTests.Pace(sim, region);
            Rhythm.CounterAnswer answer = rhythm.Answer(Red, ai, region, midway, commit: false);
            Assert.True(answer.Kind == "submarine" && answer.Why.StartsWith("he sank") && ai.Rhythm.LastMove.ContainsKey(midway.Id), $"the answer: a submarine, nothing written yet ({answer.Why})");
            HisGroup her = pace.Group(midway.Id);
            // (The submarine comes under the band's floor, so a draw of another kind is had only where no submarine can be: the first
            // draws with red's submarine templates emptied (none buildable), the answer still a submarine.)
            Arrival drawn;
            if (other == 0)
            {
                var kept = new List<(GroupTemplateDefinition Template, List<GroupSlotDefinition> Slots)>();
                foreach (GroupTemplateDefinition t in GroupTemplates.Of(sim.State, Red).Where(t => t.kind == "submarine"))
                {
                    kept.Add((t, t.slots));
                    t.slots = new List<GroupSlotDefinition>();
                }
                try
                {
                    drawn = rhythm.Draw(Red, ai, pace, ArrivalPurpose.Everyday, 1e6, capital: false, her, 0);
                }
                finally
                {
                    foreach (var k in kept)
                        k.Template.slots = k.Slots;
                }
            }
            else
                drawn = rhythm.Draw(Red, ai, pace, ArrivalPurpose.Everyday, 1e6, capital: false, her, 0);
            if (drawn == null)
                continue;
            bool boat = GroupTemplates.ById(sim.State, drawn.TemplateId)?.kind == "submarine";
            Assert.True(ai.Rhythm.LastMove.ContainsKey(midway.Id) != boat, $"{(boat ? "a submarine drawn: struck off" : "no submarine drawn: the record kept")} ({drawn.TemplateId})");
            if (boat)
                boats++;
            else
                other++;
        }
        Assert.True(other > 0 && boats > 0, $"(draws of both: {other} other, {boats} submarines)");
    }

    // A battle red lost in which one of its surface warships was sunk, Midway in it.
    private static void SankRedShip(CampaignSim sim, TaskForce midway, GeoPoint at)
    {
        TaskForce red = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni));
        var plan = new BattlePlan();
        plan.Units.Add(new BattleUnit { Tag = "red-1", SideId = Red, Kind = BattleUnitKind.Ship, Hull = red.Ships[0], TaskForce = red, UnitIni = red.Ships[0].UnitIni });
        plan.Units.Add(new BattleUnit { Tag = "blue-1", SideId = Blue, Kind = BattleUnitKind.Ship, Hull = midway.Ships[0], TaskForce = midway, UnitIni = midway.Ships[0].UnitIni });
        Rhythm.AfterBattle(sim.State, sim.Catalog, Red, at, plan, new List<string> { "red-1" }, enemyLost: true);
    }

    // (A4, what he just did: he sank its surface group, so bombers or submarines come next) After he sank a red surface group in
    // a battle Midway fought: the next counter at her is a raid or a submarine, the one after reads the table (a missile submarine and the
    // raid); written again and 48 h on, the table at once.
    public static void HisLastMoveIsAnsweredOnce()
    {
        CampaignSim sim = EastAsia();
        Rhythm rhythm = RhythmOf(sim);
        SideAiState ai = Ai(sim);
        var (region, at) = RhythmTests.RedWaters(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", at);
        SankRedShip(sim, midway, at);
        Assert.True(ai.Rhythm.LastMove.TryGetValue(midway.Id, out HisMove move) && move.Kind == HisMoveKind.SankSurface, "his last move: he sank its surface group");
        Rhythm.CounterAnswer first = rhythm.Answer(Red, ai, region, midway);
        Assert.True(first.Why.StartsWith("he sank") && (first.Raid && first.Kind == null || first.Kind == "submarine" && !first.Raid),
                    $"the next counter: a raid or a submarine ({first.Kind}, {first.Why})");
        Assert.True(!ai.Rhythm.LastMove.ContainsKey(midway.Id), "answered once: struck off");
        Rhythm.CounterAnswer second = rhythm.Answer(Red, ai, region, midway);
        Assert.True(second.Why == "a carrier group", $"the one after: the table ({second.Why})");

        SankRedShip(sim, midway, at);
        sim.State.Now = sim.State.Now.AddHours(Rhythm.LastMoveHours + 1);
        rhythm.Measure(Red, ai);
        Rhythm.CounterAnswer late = rhythm.Answer(Red, ai, region, midway);
        Assert.True(late.Why == "a carrier group" && !ai.Rhythm.LastMove.ContainsKey(midway.Id), $"after 48 h: the table ({late.Why})");

        // (Saved by his lead hull: a split leaves the record with the part holding it.)
        SankRedShip(sim, midway, at);
        var rest = new TaskForce { Id = sim.State.NextId(), Name = "Midway's lead", SideId = Blue, Nation = midway.Nation, Position = midway.Position };
        rest.Ships.Add(midway.Ships[0]);
        midway.Ships.RemoveAt(0);
        sim.State.TaskForces.Add(rest);
        sim.State.TaskForces.Remove(midway);
        Assert.True(Rhythm.LastMoveOf(sim.State, ai.Rhythm, rest) == midway.Id, "the part holding the lead hull keeps the record");
    }

    // --- A5: the exposed group --------------------------------------------------------------------------------------------------------

    // (A5: sometimes the exposed one, 1 time in 4) His lone frigate 250 nm from his main body (DESRON 15) in one region: over 400
    // seeded plans it comes first 0.2 to 0.3 of the time (else DESRON 15, the strongest); never past its own top; never at a peak. With the main
    // body 150 nm off, inside the join range of its waters though outside 100 nm, it is not exposed.
    public static void TheExposedGroupComesFirstOneTimeInFour()
    {
        CampaignSim sim = EastAsia();
        Rhythm rhythm = RhythmOf(sim);
        SideAiState ai = Ai(sim);
        SectorMap map = sim.State.Sectors;
        // (A region of red's waters with room for both 250 nm apart on open water.)
        string region = null;
        GeoPoint body = default, lone = default, near = default;
        foreach (string r in map.SectorIds.Where(r => sim.AI.Cast.OwnWaters(Red, r)))
        {
            GeoPoint middle = map.Labels[map.Index(r)];
            for (int b = 0; b < 360 && region == null; b += 15)
            {
                GeoPoint a = GeoPoint.Offset(middle, b, 125), c = GeoPoint.Offset(middle, b + 180, 125), m = GeoPoint.Offset(a, b + 180, 150);
                if (new[] { a, c, m }.All(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && Rhythm.RegionKey(sim.State, p) == r))
                    (region, body, lone, near) = (r, a, c, m);
            }
            if (region != null)
                break;
        }
        Assert.True(region != null, "(a region with room for both)");
        TaskForce desron = AtSea(sim, "DESRON 15", body);
        TaskForce pearl = Group(sim, "Pearl Harbor Surface Action Group");
        Hull knox = pearl.Ships.First(h => h.UnitIni == "usn_ff_knox_84");
        pearl.Ships.Remove(knox);
        var frigate = new TaskForce { Id = sim.State.NextId(), Name = "Lone Knox", SideId = Blue, Nation = pearl.Nation, Position = lone };
        frigate.Ships.Add(knox);
        sim.State.TaskForces.Add(frigate);
        rhythm.Measure(Red, ai);
        RegionPace pace = RhythmTests.Pace(sim, region);
        Assert.True(pace.Group(frigate.Id) is HisGroup g && g.Exposed && pace.Group(desron.Id).Counted > g.Counted, "(the frigate exposed, DESRON 15 the stronger)");
        DateTime start = sim.State.Now;
        int first = 0, plans = 400;
        for (int i = 0; i < plans; i++)
        {
            sim.State.Now = start.AddMinutes(30 * i);
            if (Rhythm.InOrder(pace, false, true, Rhythm.ExposedFirst(sim.State, ai, Red, region)).First().Id == frigate.Id)
                first++;
        }
        double share = (double)first / plans;
        Assert.True(share >= 0.2 && share <= 0.3, $"the frigate first at {share:0.000} of the plans");
        Assert.True(Rhythm.InOrder(pace, false, true).First().Id == desron.Id, "off the roll: the strongest first");
        // (Never past its own top: its room used up, the everyday arrival goes at the next.)
        HisGroup it = pace.Group(frigate.Id);
        it.Committed = it.Top;
        Assert.True(Rhythm.TargetFor(pace, true, null, exposedFirst: true)?.Id != frigate.Id, "its own top met: not first");
        it.Committed = 0;
        // (Never at a peak.)
        for (int i = 0; i < plans; i++)
        {
            sim.State.Now = start.AddMinutes(30 * i);
            ai.Rhythm.Peak = new Peak { Due = sim.State.Now, Region = region, Factor = 2, PlannedAt = sim.State.Now };
            Assert.True(!Rhythm.ExposedFirst(sim.State, ai, Red, region), "never at a peak");
        }
        ai.Rhythm.Peak = null;
        frigate.Position = near;
        Assert.True(GeoPoint.DistanceNm(near, body) > Battles.AlwaysJoinNm && GeoPoint.DistanceNm(near, body) < 200, "(150 nm off: outside 100 nm, inside the join range)");
        rhythm.Measure(Red, ai);
        Assert.True(!RhythmTests.Pace(sim, region).Group(frigate.Id).Exposed, "the main body 150 nm off: not exposed");
    }

    // --- A6: the return strike --------------------------------------------------------------------------------------------------------

    // (A6: a return strike; counter raids on top) His F-4s from Misawa struck Knevichi at 21:00, after the day's
    // base strike had flown; Misawa now with no aircraft known there: the return strike goes at Misawa that evening all the same, and the day's
    // base strike stays as it was (one flown); a counter raid. His carrier's strike: no raid until a spotter holds her, then one. Nothing after
    // 24 h.
    public static void AReturnStrikeGoesWhereHisStrikeCameFrom()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        Assert.True(Knowledge.SensorsSweep(sim.State), "(the sweep runs: spotters count)");
        DateTime evening = sim.State.Now.Date.AddHours(21);
        sim.State.Now = evening;
        DailyStrikeTests.AnyTimeToday(sim, Red);
        ai.StrikesToday[Commander.BaseStrike].Flown = Commander.StrikesADay;
        StruckFromMisawa(sim);
        EmptyField(sim, "misawa");
        Assert.True(ai.Rhythm.StruckFrom.Count == 1 && ai.Rhythm.StruckFrom[0].FieldId == "misawa", "his strike recorded, from Misawa");
        PlanAt(sim, evening.AddMinutes(30));
        Assert.True(StrikesOn(sim, "misawa").Count == 1, "the return strike goes at Misawa: " + string.Join(" | ", ai.Tasks.Select(t => t.Describe(sim.State))));
        Assert.True(ai.StrikesToday[Commander.BaseStrike].Flown == Commander.StrikesADay && ai.Rhythm.CounterRaids.Count == 1, "the day's base strike as it was; one counter raid");

        // His carrier: her strike off the deck, a raid at her once a spotter holds her.
        CampaignSim deck = EastAsia();
        SideAiState red = Ai(deck);
        TaskForce midway = AtSea(deck, "CVBG Midway", OffRed(deck, 350));
        deck.AI.Rhythm.OnStrikeLanded(new StrikeLanded { Base = deck.State.Base("knevichi"), AttackerSideId = Blue, CarrierHullId = midway.Ships[0].Id, Weight = 500, LaunchedAt = deck.State.Now });
        Assert.True(red.Rhythm.StruckFrom.Count == 1 && red.Rhythm.StruckFrom[0].TaskForceId == midway.Id && red.Rhythm.LastMove[midway.Id].Kind == HisMoveKind.CarrierStruck,
                    "off her deck: recorded at her group, her last move");
        DateTime t0 = deck.State.Now;
        PlanAt(deck, t0.AddMinutes(30));
        Assert.True(RaidsAt(deck, midway).Count == 0 && !red.Rhythm.StruckFrom[0].Answered, "no spotter on her: no raid yet");
        deck.State.Now = t0.AddMinutes(60);
        Spot(deck, midway);
        PlanAt(deck, t0.AddMinutes(60));
        Assert.True(RaidsAt(deck, midway).Count == 1 && red.Rhythm.CounterRaids.Count == 1, $"a spotter on her: the return strike at her group, a counter raid ({RaidsAt(deck, midway).Count} raids, "
                    + $"{red.Rhythm.CounterRaids.Count} counter, answered {red.Rhythm.StruckFrom.FirstOrDefault()?.Answered}, struck {red.Struck.ContainsKey(midway.Id)}: "
                    + string.Join(" | ", red.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(deck.State))) + ")");

        // Nothing after 24 h.
        CampaignSim late = EastAsia();
        StruckFromMisawa(late);
        EmptyField(late, "misawa");
        PlanAt(late, late.State.Now.AddHours(Rhythm.ReturnStrikeHours + 0.5));
        Assert.True(StrikesOn(late, "misawa").Count == 0 && Ai(late).Rhythm.StruckFrom.Count == 0, "24 h on: none, the record dropped");
    }

    // (A combined attack does not count as a raid; return strikes stay counter raids) His strike from Misawa answered while a
    // timed attack's raid at DESRON 15 is to take off within the hour: the return strike is not held for it and goes at once. Another: a raid of
    // the side flew an hour ago: the return strike waits (the 4 h gap holds for it), and goes once the 4 h are up.
    public static void AReturnStrikeIsNotHeldForATimedAttackButKeepsTheGap()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        DateTime evening = sim.State.Now.Date.AddHours(20);
        sim.State.Now = evening;
        DailyStrikeTests.AnyTimeToday(sim, Red);
        TaskForce desron = AtSea(sim, "DESRON 15", OffRed(sim, 350));
        StruckFromMisawa(sim);
        EmptyField(sim, "misawa");
        // (A released attack whose bombers go within the hour: its contact 2 h on.)
        var attack = new TimedAttack { Id = ++ai.Rhythm.AttacksMade, TaskForceId = desron.Id, LeadHullId = desron.Ships[0].Id, Raid = true, FormedAt = evening.AddHours(-3),
                                       ReleasedAt = evening, ContactDue = evening.AddHours(2), RaidDue = evening.AddHours(1) };
        attack.HullIds.AddRange(desron.Ships.Select(h => h.Id));
        ai.Rhythm.Attacks.Add(attack);
        PlanAt(sim, evening.AddMinutes(30));
        Assert.True(StrikesOn(sim, "misawa").Count == 1 && ai.Rhythm.StruckFrom.All(s => s.Answered), "not held for the attack's raid: the return strike goes at Misawa");

        CampaignSim gap = EastAsia();
        SideAiState red = Ai(gap);
        gap.State.Now = evening;
        DailyStrikeTests.AnyTimeToday(gap, Red);
        StruckFromMisawa(gap);
        EmptyField(gap, "misawa");
        red.LastStrike = evening.AddHours(-1);
        PlanAt(gap, evening.AddMinutes(30));
        Assert.True(StrikesOn(gap, "misawa").Count == 0 && red.Rhythm.StruckFrom.Count == 1 && !red.Rhythm.StruckFrom[0].Answered, "a raid an hour ago: the return strike waits");
        PlanAt(gap, evening.AddHours(Commander.StrikeEveryHours - 1));
        Assert.True(StrikesOn(gap, "misawa").Count == 1, "the 4 h up: it goes");
    }

    // (A6: a missile salvo from his ships at one of its bases is answered like an air raid) DESRON 15's salvo on Knevichi: a raid at the
    // group that fired within 24 h, only once a scout holds it.
    public static void AMissileSalvoAtABaseIsAnsweredLikeARaid()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        TaskForce desron = AtSea(sim, "DESRON 15", OffRed(sim, 350));
        sim.AI.Rhythm.OnStrikeLanded(new StrikeLanded { Base = sim.State.Base("knevichi"), AttackerSideId = Blue, GroupId = desron.Id, Weight = 300, LaunchedAt = sim.State.Now });
        Assert.True(ai.Rhythm.StruckFrom.Count == 1 && ai.Rhythm.StruckFrom[0].Salvo && ai.Rhythm.StruckFrom[0].TaskForceId == desron.Id, "his salvo recorded at the group that fired");
        DateTime t0 = sim.State.Now;
        PlanAt(sim, t0.AddMinutes(30));
        Assert.True(RaidsAt(sim, desron).Count == 0, "no scout holding it: no raid");
        sim.State.Now = t0.AddHours(2);
        Spot(sim, desron);
        PlanAt(sim, t0.AddHours(2));
        Assert.True(RaidsAt(sim, desron).Count == 1 && ai.Rhythm.StruckFrom.All(s => s.Answered || s.TaskForceId != desron.Id) && ai.Rhythm.CounterRaids.Count == 1,
                    $"a scout on it: a raid at the group that fired, a counter raid ({RaidsAt(sim, desron).Count} raids, {ai.Rhythm.CounterRaids.Count} counter: "
                    + string.Join(" | ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State))) + ")");
        // (A strike on the rail or a land site is no base strike: nothing recorded.)
        sim.AI.Rhythm.OnStrikeLanded(new StrikeLanded { RailNodeId = "x", AttackerSideId = Blue, SquadronId = 1 });
        Assert.True(ai.Rhythm.StruckFrom.Count <= 1, "a rail strike: nothing");
    }

    // (Every counter takes his own command's groups first) In Career, an ally's salvo on Knevichi
    // recorded first and his own command's (DESRON 15) second, both held by a scout: the 4 h gap lets one return strike fly at this plan, and it
    // goes at his command's group.
    public static void InCareerHisOwnCommandsReturnStrikeFirst()
    {
        CampaignSim sim = EastAsia(mode: CampaignMode.Career);
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(desron.Id), tell: false) == null, "(his post: DESRON 15)");
        SideAiState ai = Ai(sim);
        desron = AtSea(sim, "DESRON 15", OffRed(sim, 350));
        TaskForce ally = AtSea(sim, "Pearl Harbor Surface Action Group", OffRed(sim, 60, desron.Position));
        Assert.True(!(tree.NodeOf(ally.Id) is CommandNode n && tree.Inside(n)), "(Pearl Harbor's group an ally's)");
        foreach (TaskForce his in new[] { ally, desron })
            sim.AI.Rhythm.OnStrikeLanded(new StrikeLanded { Base = sim.State.Base("knevichi"), AttackerSideId = Blue, GroupId = his.Id, Weight = 300, LaunchedAt = sim.State.Now });
        Assert.True(ai.Rhythm.StruckFrom.Count == 2 && ai.Rhythm.StruckFrom[0].TaskForceId == ally.Id, "(the ally's recorded first)");
        DateTime t0 = sim.State.Now.AddMinutes(30);
        sim.State.Now = t0;
        Spot(sim, desron);
        Spot(sim, ally);
        PlanAt(sim, t0);
        Assert.True(RaidsAt(sim, desron).Count == 1 && RaidsAt(sim, ally).Count == 0 && ai.Rhythm.CounterRaids.Count == 1,
                    $"his command's group first ({RaidsAt(sim, desron).Count} at DESRON 15, {RaidsAt(sim, ally).Count} at the ally's; "
                    + string.Join(" | ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State))) + ")");
    }

    // (Counter raids on top: P4's raids do not count against them; at most 2 of those a day. The 4 h gap between raids
    // stays) Three of his strikes on red's bases in a morning (from Misawa, off Midway's deck, a salvo from DESRON 15): the first return strike at
    // once, the second not within 4 h of it, at 4 h; a third that day not; the day's everyday raids unspent by them.
    public static void CounterRaidsFlyOnTopAtMostTwoADay()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        Commander commander = sim.AI.Commander;
        DateTime t0 = sim.State.Now.Date.AddHours(6);
        sim.State.Now = t0;
        DailyStrikeTests.AnyTimeToday(sim, Red);
        TaskForce midway = AtSea(sim, "CVBG Midway", OffRed(sim, 350));
        TaskForce desron = AtSea(sim, "DESRON 15", OffRed(sim, 60, midway.Position));
        // ((1.0.1, new starting air forces: the H-6Ds 2 at Dachang and 1 at Kadena, not 4 each) Both brought back to four, as the
        // scene was written: the day's base strike flies Kadena's, the second return strike (at Midway) Dachang's.)
        Bring(sim, "dachang", 4);
        Bring(sim, "kadena", 4);
        StruckFromMisawa(sim);
        sim.AI.Rhythm.OnStrikeLanded(new StrikeLanded { Base = sim.State.Base("vladivostok"), AttackerSideId = Blue, CarrierHullId = midway.Ships[0].Id, Weight = 500, LaunchedAt = t0 });
        sim.AI.Rhythm.OnStrikeLanded(new StrikeLanded { Base = sim.State.Base("knevichi"), AttackerSideId = Blue, GroupId = desron.Id, Weight = 300, LaunchedAt = t0 });
        Assert.True(ai.Rhythm.StruckFrom.Count == 3, "(three strikes of his recorded)");
        void Plan(DateTime when)
        {
            sim.State.Now = when;
            Spot(sim, midway);
            Spot(sim, desron);
            PlanAt(sim, when);
        }
        Plan(t0);
        string State() => $"records {string.Join(", ", ai.Rhythm.StruckFrom.Select(s => $"{s.FieldId ?? s.TaskForceId.ToString()} {s.Answered}"))}; counter {string.Join(",", ai.Rhythm.CounterRaids.Select(t => t.ToString("HHmm")))}; "
                         + $"last {ai.LastStrike:HHmm}; flown {string.Join(",", ai.StrikesToday.Select(k => k.Key + " " + k.Value.Flown))}; "
                         + string.Join(" | ", ai.Tasks.OfType<AirMissionTask>().Where(t => t.Mission is AirMission.Strike or AirMission.StrikeBase).Select(t => t.Describe(sim.State) + " " + t.BaseId + " " + t.TargetId));
        Assert.True(StrikesOn(sim, "misawa").Count == 1 && ai.Rhythm.CounterRaids.Count == 1, "the first return strike at once: " + State());
        Plan(t0.AddHours(2));
        Assert.True(RaidsAt(sim, midway).Count == 0 && ai.Rhythm.CounterRaids.Count == 1, $"none within 4 h of it ({RaidsAt(sim, midway).Count} raids, {ai.Rhythm.CounterRaids.Count} counter: "
                    + State() + ")");
        Plan(t0.AddHours(Commander.StrikeEveryHours));
        Assert.True(RaidsAt(sim, midway).Count == 1 && ai.Rhythm.CounterRaids.Count == 2, "the second at 4 h: at Midway: " + State());
        Plan(t0.AddHours(2 * Commander.StrikeEveryHours + 0.5));
        Assert.True(ai.Rhythm.CounterRaids.Count == 2 && ai.Rhythm.StruckFrom.Any(s => s.Salvo && !s.Answered), "no third counter raid that day");
        // (The everyday raids by their own counts, flown or still to be had, never a counter raid's: the return strike on Misawa did not stop the
        // day's own base strike, flown at a field it knows aircraft at.)
        Assert.True(ai.StrikesToday[Commander.BaseStrike].Flown == Commander.StrikesADay && Ai(sim).StruckBases.Keys.Count(k => k != "misawa") >= 1,
                    "the day's base strike flown as well, by its own count: " + State());
        Assert.True(ai.StrikesToday[Commander.FleetStrike].Flown <= Commander.StrikesADay && commander.DayAllows(ai, Commander.ConvoyStrike), "the everyday raids by their own counts");
    }

    // (Pitfall "the raid's stacked limits": the table's raid is the lean's ONE extra raid) Two counter rolls in a region, at Midway and at
    // DESRON 15, each answered with the raid: one extra fleet raid there today.
    public static void TwoCounterRollsInARegionStillGiveOneExtraRaid()
    {
        CampaignSim sim = EastAsia();
        Rhythm rhythm = RhythmOf(sim);
        SideAiState ai = Ai(sim);
        var (region, at) = RhythmTests.RedWaters(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", at);
        TaskForce desron = AtSea(sim, SurfaceGroup(sim), GeoPoint.Offset(at, 90, 30));
        Assert.True(rhythm.FieldReaches(Red, at), "(red's fields reach them)");
        Assert.True(rhythm.Answer(Red, ai, region, midway).Raid && rhythm.Answer(Red, ai, region, desron).Raid, "(both answered with the raid)");
        Assert.True(Rhythm.ExtraStrikes(sim.State, ai, Commander.FleetStrike, at) == 1, $"one extra raid: {Rhythm.ExtraStrikes(sim.State, ai, Commander.FleetStrike, at)}");
    }

    // (FieldReaches read any loadout of any aircraft) The table's raid at his surface group is answered
    // only where a raid can fly (Rhythm.RaidHours: ready aircraft): red's aircraft all arming, the answer gives no extra raid.
    public static void TheTablesRaidNeedsAircraftReadyToFly()
    {
        CampaignSim sim = EastAsia();
        Rhythm rhythm = RhythmOf(sim);
        SideAiState ai = Ai(sim);
        var (region, at) = RhythmTests.RedWaters(sim);
        TaskForce surface = AtSea(sim, SurfaceGroup(sim), at);
        rhythm.Measure(Red, ai);
        Assert.True(rhythm.Answer(Red, ai, region, surface).Raid && Rhythm.ExtraStrikes(sim.State, ai, Commander.FleetStrike, at) == 1, "(ready: the extra raid)");
        ai.Rhythm.LeanRaids.Clear();
        foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == Red))
            foreach (var frame in s.Airframes)
                frame.Status = AirframeStatus.Arming;
        // (The rhythm reads the side's fields ready to fly once a minute of the game: Rhythm.RaidFields.)
        sim.State.Now = sim.State.Now.AddMinutes(1);
        Assert.True(!rhythm.FieldReaches(Red, at), "(none ready)");
        rhythm.Answer(Red, ai, region, surface);
        Assert.True(Rhythm.ExtraStrikes(sim.State, ai, Commander.FleetStrike, at) == 0, "none ready to fly: no extra raid");
    }

    // (Pitfall "the raid's stacked limits": "the fleet raid, the table's extra raid, the return strike ... all aimed at her group in one day: one
    // flies, through StrikeAt's 24 h per target") Midway at sea and held, the day's fleet raid to be had, the table's extra raid written, the
    // return strike for her deck's strike due: over a day of plans 4 h apart, one raid at her.
    public static void HisCarrierMeetsOneRaidIn24Hours()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        DateTime t0 = sim.State.Now.Date.AddHours(1);
        sim.State.Now = t0;
        DailyStrikeTests.AnyTimeToday(sim, Red);
        TaskForce midway = AtSea(sim, "CVBG Midway", OffRed(sim, 350));
        ai.Rhythm.LeanRaids[Rhythm.RegionKey(sim.State, midway.Position)] = t0.Date;
        sim.AI.Rhythm.OnStrikeLanded(new StrikeLanded { Base = sim.State.Base("knevichi"), AttackerSideId = Blue, CarrierHullId = midway.Ships[0].Id, Weight = 500, LaunchedAt = t0 });
        var raids = new HashSet<int>();
        for (double h = 0; h <= 20; h += Commander.StrikeEveryHours)
        {
            sim.State.Now = t0.AddHours(h);
            Spot(sim, midway);
            PlanAt(sim, t0.AddHours(h));
            foreach (AirMissionTask raid in RaidsAt(sim, midway))
                raids.Add(raid.Id);
        }
        Assert.True(raids.Count == 1, $"one raid at her in 24 h: {raids.Count}");
    }

    // --- Who, the quiet, the save -----------------------------------------------------------------------------------------------------

    // (Common: "Each package has a test that its rules do nothing for the player's commanders, the tutorial's enemy and a side before its
    // takeover") Before red's takeover, and where campaign.json says gameMaster false (the tutorial's): his strike on Knevichi and his sinking
    // of a red surface group record nothing, and a strike record put there by hand is never flown; the player's own commanders never fly one.
    public static void NoCounterRuleForThePlayersSideOrBeforeTheTakeover()
    {
        foreach (bool takenOver in new[] { false, true })
        {
            CampaignSim sim = takenOver ? EastAsiaWith(c => c.ai.gameMaster = false) : EastAsia();
            SideAiState ai = Ai(sim);
            ai.TakenOver = takenOver;
            string who = takenOver ? "gameMaster false" : "before the takeover";
            var (_, at) = RhythmTests.RedWaters(sim);
            TaskForce midway = AtSea(sim, "CVBG Midway", at);
            StruckFromMisawa(sim);
            SankRedShip(sim, midway, at);
            Assert.True(ai.Rhythm.StruckFrom.Count == 0 && ai.Rhythm.LastMove.Count == 0, $"{who}: nothing recorded");
            EmptyField(sim, "misawa");
            ai.Rhythm.StruckFrom.Add(new StruckFrom { At = sim.State.Now, BaseId = "knevichi", FieldId = "misawa" });
            DailyStrikeTests.AnyTimeToday(sim, Red);
            // ((1.0.1 package 5, "1. Take over at once") Before the takeover exists only with the rule off now: it would take over at this plan.)
            Cast.TakeOverAtOnce = takenOver;
            try
            {
                PlanAt(sim, sim.State.Now.AddMinutes(30));
            }
            finally
            {
                Cast.TakeOverAtOnce = true;
            }
            Assert.True(StrikesOn(sim, "misawa").Count == 0 && ai.Rhythm.CounterRaids.Count == 0, $"{who}: no return strike");
        }
        // The player's commanders (Career): a record in his command's memory is never flown.
        CampaignSim career = EastAsia(mode: CampaignMode.Career);
        CommandTree tree = career.State.Command;
        SideAiState mine = tree.Memory ??= new SideAiState { SideId = Blue };
        var record = new StruckFrom { At = career.State.Now, BaseId = "misawa", FieldId = "knevichi" };
        mine.Rhythm.StruckFrom.Add(record);
        career.AI.CommandNow();
        Assert.True(!record.Answered && !mine.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase && t.BaseId == "knevichi"), "his commanders: never");
    }

    // (The rescue is the one thing that may break Back's quiet) Misawa's region in Back's quiet: the return strike waits; the quiet
    // over within its 24 h, it goes. Nor does a counter roll in a quiet region write the extra raid: the rhythm's Everyday and the share skip it.
    public static void NoCounterInTheQuiet()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        StruckFromMisawa(sim);
        EmptyField(sim, "misawa");
        string region = Rhythm.RegionKey(sim.State, At(sim, "misawa"));
        DateTime t0 = sim.State.Now;
        ai.Rhythm.QuietUntil[region] = t0.AddHours(6);
        PlanAt(sim, t0.AddMinutes(30));
        Assert.True(StrikesOn(sim, "misawa").Count == 0 && ai.Rhythm.CounterRaids.Count == 0, "in the quiet: no return strike");
        PlanAt(sim, t0.AddHours(6.5));
        Assert.True(StrikesOn(sim, "misawa").Count == 1, "the quiet over within 24 h: it goes");

        // A region in its quiet: his groups there at sea, every plan of a day, never the extra raid written.
        CampaignSim quiet = EastAsia();
        var (sea, at) = RhythmTests.RedWaters(quiet);
        AtSea(quiet, "CVBG Midway", at);
        AtSea(quiet, "DESRON 15", GeoPoint.Offset(at, 90, 30));
        Ai(quiet).Rhythm.QuietUntil[sea] = quiet.State.Now.AddDays(2);
        for (int i = 0; i < 12; i++)
            PlanAt(quiet, quiet.State.Now.AddMinutes(30));
        Assert.True(!Ai(quiet).Rhythm.LeanRaids.ContainsKey(sea), "no counter in a quiet region");
    }

    // (Common: "Each reads as 'nothing' in an older format-6 save ... each package has a test that a save without its fields loads and plays
    // on") Package A's saved state (his last moves, his strikes waiting for their answer, today's counter raids) crosses a save and load; a save
    // without them loads empty and red plans on.
    public static void ACounterSaveFromBeforeLoadsAndPlaysOn()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (_, at) = RhythmTests.RedWaters(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", at);
        SankRedShip(sim, midway, at);
        StruckFromMisawa(sim);
        ai.Rhythm.CounterRaids.Add(sim.State.Now);
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"(loaded: {refused})");
        RhythmState r = loaded.AiSides[Red].Rhythm;
        Assert.True(r.LastMove.TryGetValue(midway.Id, out HisMove move) && move.Kind == HisMoveKind.SankSurface && r.StruckFrom.Count == 1 && r.StruckFrom[0].FieldId == "misawa"
                    && r.CounterRaids.Count == 1, "his last move, his strike and today's counter raid kept");

        JObject json = JObject.Parse(saved);
        foreach (string field in new[] { "LastMove", "StruckFrom", "CounterRaids", "Exposed" })
            foreach (JProperty p in json.Descendants().OfType<JProperty>().Where(p => p.Name == field).ToList())
                p.Remove();
        CampaignState older = CampaignSave.Read(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out string olderRefused);
        Assert.True(older != null && olderRefused == null, $"(the older save loaded: {olderRefused})");
        RhythmState o = older.AiSides[Red].Rhythm;
        Assert.True(o.LastMove != null && o.LastMove.Count == 0 && o.StruckFrom != null && o.StruckFrom.Count == 0 && o.CounterRaids != null && o.CounterRaids.Count == 0,
                    "a save from before: empty");
        older.NoShipCap = sim.State.NoShipCap;
        older.NoFarSea = sim.State.NoFarSea;
        var again = new CampaignSim(older, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.AI.Memory(Red).NextPlan = older.Now;
        again.AI.Update();
        Assert.True(again.AI.Memory(Red).Rhythm.Through == older.Now, "and red plans on");
    }
}

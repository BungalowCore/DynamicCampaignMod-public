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

// (Rework P4, package B-b, counters: his operation reinforced and the peak; he stays in port: both;
// each 0.9x) The game master answers his plans in port on East Asia 1985 as the mod ships it: his accepted operation reinforced in
// the port at or nearest its target (Rhythm.Reinforce), the peak his operation brings forward aimed at the region of the phase he is on, and
// the doorstep peak after two days with nothing of his at sea (Rhythm.Peaks, Commander.Doorstep, Commander.StrikeBases).
internal static class HisOperationTests
{
    private const string Red = "red", Blue = "blue";

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static Rhythm RhythmOf(CampaignSim sim) => sim.AI.Rhythm;

    private static void Round(CampaignSim sim) => RhythmOf(sim).Run(Red, Ai(sim));

    private static void PlanAt(CampaignSim sim, DateTime when)
    {
        sim.State.Now = when;
        Ai(sim).NextPlan = when;
        sim.AI.Update();
    }

    // A red naval base, supplied, with no base of his within 300 nm (the port test passes there now) and another red port within 300 nm of it.
    private static BaseDefinition RedPort(CampaignSim sim)
    {
        List<BaseDefinition> his = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Blue).ToList();
        return sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red && !Cast.Starved(sim.State, b))
            .OrderByDescending(b => his.Min(h => GeoPoint.DistanceNm(sim.State.Position(h), sim.State.Position(b)))).ThenBy(b => b.id, StringComparer.Ordinal).First();
    }

    // An operation of his, accepted now (Active, Issued now; `status` else), of one phase under way whose place is `place`.
    private static AdmiraltyOperation Operation(CampaignSim sim, GeoPoint place, OrderStatus status = OrderStatus.Active, int handedTo = 0)
    {
        var op = new AdmiraltyOperation { Id = sim.State.NextId(), SideId = Blue, Name = "Test", Status = status, Issued = status == OrderStatus.Active ? sim.State.Now : default,
                                          HandedTo = handedTo };
        var phase = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = Blue, Kind = OrderKind.Blockade, Status = status == OrderStatus.Active ? OrderStatus.Active : OrderStatus.Offered,
                                         Area = place, AreaNm = 50, OperationId = op.Id, Phase = 1, Issued = op.Issued };
        sim.State.AdmiraltyOrders.Add(phase);
        op.Phases.Add(phase.Id);
        sim.State.Operations.Add(op);
        return op;
    }

    // East Asia with red's game master off (campaign.json's "gameMaster": false, the tutorial's; a fresh copy of the definition), red marked
    // taken over as RhythmTests.EastAsia does (AmbushTests' own).
    private static CampaignSim NoGameMaster()
    {
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.ai.gameMaster = false;
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, Difficulty = Difficulty.Normal }), RhythmTests.Nav("east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Intel.Clear();
        SideAiState red = sim.AI.Memory(Red);
        red.TakenOver = true;
        red.TakeoverAt = sim.State.Now;
        RhythmTests.AllHome(sim);
        return sim;
    }

    private static List<Arrival> Reinforcements(CampaignSim sim) => Ai(sim).Arrivals.Where(a => a.Purpose == ArrivalPurpose.Reinforce).ToList();

    private static double Committed(CampaignSim sim)
    {
        RhythmOf(sim).Measure(Red, Ai(sim));
        return Ai(sim).Rhythm.Pace.Values.Sum(p => p.Committed);
    }

    // --- B6: his accepted operation reinforced ---------------------------------------------------------------------------------------

    // (B6: reinforced and the peak; each 0.9x) He accepts an operation whose phase lies off a red port: two groups
    // are decided in port there (that port, else another within 300 nm), each no stronger than the band's top times his strongest group, the
    // two up to twice it, apart from the share; the first due 6 to 18 h after he accepted, the second half an hour to two hours after it; both
    // placed within the 24 h. None for an offered one or one handed to a commander; none in the quiet of its port's region (it comes once the
    // quiet is over); not placed by 24 h, dropped; another accepted at the same port within the Back hours brings none.
    public static void AnAcceptedOperationIsReinforcedWithin24Hours()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState ai = Ai(sim);
        BaseDefinition port = RedPort(sim);
        GeoPoint place = sim.State.Position(port);
        double before = Committed(sim);
        AdmiraltyOperation op = Operation(sim, place);
        Round(sim);
        List<Arrival> got = Reinforcements(sim);
        double strongest = sim.State.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0).Max(t => Commander.StrengthOf(sim.Catalog, t));
        double top = Rhythm.Of(sim.State).High * strongest;
        string Got() => string.Join(", ", got.Select(a => $"{a.TemplateId} {sim.AI.Cast.StrengthOf(a.Classes):0} in {a.PortId} due {(a.Due - op.Issued).TotalHours:0.0} h"));
        Assert.True(got.Count == Rhythm.ReinforceGroups && got.All(a => a.InPort && a.PortId != null), $"two groups in port ({Got()})");
        Assert.True(got.All(a => GeoPoint.DistanceNm(sim.State.Position(sim.State.Base(a.PortId)), place) <= Rhythm.ReinforceNm) && got[0].PortId == port.id,
                    $"at the port at its target first, else within 300 nm ({Got()})");
        Assert.True(got.All(a => sim.AI.Cast.StrengthOf(a.Classes) <= top + 1e-6) && got.Sum(a => sim.AI.Cast.StrengthOf(a.Classes)) <= 2 * top + 1e-6,
                    $"each under the band's top on its own ({top:0}), the two under twice it ({Got()})");
        Assert.True(got.All(a => !RhythmOf(sim).CapitalTemplate(GroupTemplates.ById(sim.State, a.TemplateId)) && !Rhythm.PatrolTemplate(GroupTemplates.ById(sim.State, a.TemplateId))),
                    $"never capital, never patrol craft ({Got()})");
        double first = (got[0].Due - op.Issued).TotalHours, gap = (got[1].Due - got[0].Due).TotalHours;
        Assert.True(first >= 6 - 1e-6 && first <= 18 + 1e-6 && gap >= 0.5 - 1e-6 && gap <= 2 + 1e-6, $"the first 6-18 h after he accepted, the second 0.5-2 h after ({Got()})");
        Assert.True(Math.Abs(Committed(sim) - before) < 1e-6, "apart from the share: nothing committed for them");
        // (Placed: the commander's rounds through the 24 h.)
        for (DateTime t = sim.State.Now.AddMinutes(30); t <= op.Issued.AddHours(Rhythm.ReinforceHours) && got.Any(a => a.GroupId == 0); t = t.AddMinutes(30))
            PlanAt(sim, t);
        Assert.True(got.All(a => a.GroupId != 0 && sim.State.TaskForces.FirstOrDefault(g => g.Id == a.GroupId) is TaskForce g && !g.AtSea
                                 && GeoPoint.DistanceNm(sim.State.Position(sim.State.Base(g.PortId)), place) <= Rhythm.ReinforceNm),
                    $"both placed in port within the 24 h ({string.Join(", ", got.Select(a => $"{a.GroupId} {a.PlacedHow} {a.PortId}"))})");
        // (Their use while the operation is Active: dropped, it ends.)
        Assert.True(RhythmOf(sim).UsesNow(Red, ai)[got[0].GroupId] == "arrived lately", $"its use while the operation is Active ({RhythmOf(sim).UsesNow(Red, ai)[got[0].GroupId]})");
        op.Status = OrderStatus.Cancelled;
        Assert.True(RhythmOf(sim).UsesNow(Red, ai)[got[0].GroupId] != "arrived lately", "cancelled: that use ends");

        // Another accepted at the same port within the Back hours: none.
        op.Status = OrderStatus.Active;
        int had = Reinforcements(sim).Count;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        AdmiraltyOperation again = Operation(sim, GeoPoint.Offset(place, 90, 20));
        Round(sim);
        Assert.True(Reinforcements(sim).Count == had && ai.Rhythm.Reinforced.Single(x => x.OperationId == again.Id).ArrivalIds.Count == 0,
                    "another accepted at the same port within the Back hours: none");

        // Offered, handed to a commander: none.
        foreach (var (status, handed, who) in new[] { (OrderStatus.Offered, 0, "offered"), (OrderStatus.Active, 4242, "handed to a commander") })
        {
            CampaignSim other = RhythmTests.EastAsia();
            Operation(other, place, status, handed);
            Round(other);
            Assert.True(Reinforcements(other).Count == 0, $"{who}: none");
        }

        // In the quiet of its port's region: none until it is over, then it comes.
        CampaignSim quiet = RhythmTests.EastAsia();
        string region = Rhythm.RegionKey(quiet.State, place);
        Ai(quiet).Rhythm.QuietUntil[region] = quiet.State.Now.AddHours(3);
        AdmiraltyOperation calm = Operation(quiet, place);
        Round(quiet);
        Assert.True(Reinforcements(quiet).Count == 0 && Ai(quiet).Rhythm.Reinforced.Count == 0, "in the quiet: none");
        quiet.State.Now = quiet.State.Now.AddHours(3.5);
        Round(quiet);
        Assert.True(Reinforcements(quiet).Count == Rhythm.ReinforceGroups, "the quiet over: it comes");

        // Not placed by 24 h: dropped.
        CampaignSim late = RhythmTests.EastAsia();
        AdmiraltyOperation lapsing = Operation(late, place);
        Round(late);
        Assert.True(Reinforcements(late).Count == Rhythm.ReinforceGroups, "(decided)");
        late.State.Now = lapsing.Issued.AddHours(Rhythm.ReinforceHours).AddMinutes(1);
        Round(late);
        Assert.True(Reinforcements(late).Count == 0, "not placed by 24 h: dropped");
    }

    // --- B7: the peak at his phase ----------------------------------------------------------------------------------------------------

    // (B7: the peak his operation brings forward lands in the area of the phase he is on, not where his strongest force is) Midway
    // in one region, DESRON 15 in another where his operation's phase lies: a peak planned for his offensive keeps the operation, and at its due
    // time it is aimed at DESRON 15's region. Nothing of his at sea there: put off a day, twice, then it follows him as built (Midway's region).
    // ((P7 fix) Unwarned: aimed at its due time, as before P7. Warned (rework P7, B1): aimed 12 hours before it.)
    public static void HisOperationsPeakLandsAtThePhase()
    {
        foreach (bool warned in new[] { false, true })
        foreach (bool there in new[] { true, false })
        {
            CampaignSim sim = RhythmTests.EastAsia();
            SideAiState ai = Ai(sim);
            var (strongRegion, strongAt) = RhythmTests.RedWaters(sim);
            SectorMap map = sim.State.Sectors;
            string phaseRegion = map.SectorIds.First(r => r != strongRegion && sim.AI.Cast.OwnWaters(Red, r) && sim.Orders.Nav.IsOpenWater(map.Labels[map.Index(r)], NavGrid.OpenWaterDepthM));
            GeoPoint phaseAt = map.Labels[map.Index(phaseRegion)];
            RhythmTests.AtSea(sim, "CVBG Midway", strongAt);
            if (there)
                RhythmTests.AtSea(sim, "DESRON 15", phaseAt);
            RhythmTests.Busy(sim);
            sim.State.Now = sim.State.Definition.start.AddDays(5);
            ai.TakeoverAt = sim.State.Now;
            ai.Rhythm.LastBattle = sim.State.Now;
            AdmiraltyOperation op = Operation(sim, phaseAt);
            RhythmTests.RollPeakWarned(sim, warned);
            // (Planned about a day ahead for his offensive: its operation kept.)
            for (int i = 0; i < 60 && ai.Rhythm.Peak == null; i++)
            {
                sim.State.Now = sim.State.Now.AddMinutes(30);
                Round(sim);
            }
            Peak peak = ai.Rhythm.Peak;
            Assert.True(peak != null && peak.Warned == warned && peak.Why == "his offensive" && peak.OperationId == op.Id && peak.AimAtDue, $"(planned for his offensive: {peak?.Why}, operation {peak?.OperationId})");
            if (!warned)
            {
                // (As before P7: at its due time.)
                sim.State.Now = peak.Due;
                Round(sim);
                if (there)
                {
                    Assert.True(peak.Region == phaseRegion && !peak.AimAtDue && Rhythm.PeakOn(sim.State, ai, phaseRegion),
                                $"at its due time aimed at his phase's region ({peak.Region}; phase {phaseRegion}, his strongest {strongRegion})");
                    continue;
                }
                Assert.True(peak.AimAtDue && peak.PutOff == 1 && peak.PhasePutOff == 1 && peak.Due == sim.State.Now.AddDays(1), $"nothing of his there: put off a day ({peak.PhasePutOff})");
                sim.State.Now = peak.Due;
                Round(sim);
                Assert.True(peak.AimAtDue && peak.PhasePutOff == 2, "and a second day");
                sim.State.Now = peak.Due;
                Round(sim);
                Assert.True(!peak.AimAtDue && peak.Region == strongRegion && peak.PhasePutOff == 2, $"then it follows him as built ({peak.Region})");
                continue;
            }
            // ((Rework P7, B1) Warned: aimed 12 hours before its due time, not at it; it begins at its due time.)
            DateTime due = peak.Due;
            sim.State.Now = due.AddHours(-Rhythm.WarnAheadHours);
            Round(sim);
            if (there)
            {
                Assert.True(peak.Region == phaseRegion && !peak.AimAtDue && peak.Due == due,
                            $"12 h before its due time aimed at his phase's region ({peak.Region}; phase {phaseRegion}, his strongest {strongRegion})");
                sim.State.Now = due;
                Round(sim);
                Assert.True(Rhythm.PeakOn(sim.State, ai, phaseRegion), "under way there at its due time");
                continue;
            }
            Assert.True(peak.AimAtDue && peak.PutOff == 1 && peak.PhasePutOff == 1 && peak.Due == due.AddDays(1), $"nothing of his there: put off a day ({peak.PhasePutOff})");
            sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
            Round(sim);
            Assert.True(peak.AimAtDue && peak.PhasePutOff == 2, "and a second day");
            sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
            Round(sim);
            Assert.True(!peak.AimAtDue && peak.Region == strongRegion && peak.PhasePutOff == 2, $"then it follows him as built ({peak.Region})");
        }
        // (A peak not for his offensive keeps none: as built.)
        CampaignSim beat = RhythmTests.EastAsia();
        var (region, at) = RhythmTests.RedWaters(beat);
        RhythmTests.AtSea(beat, "CVBG Midway", at);
        beat.State.Now = beat.State.Definition.start.AddDays(5);
        Ai(beat).Rhythm.LastBattle = beat.State.Now.AddHours(-71);
        Round(beat);
        Assert.True(Ai(beat).Rhythm.Peak is Peak lull && lull.Why == "a lull" && lull.OperationId == 0 && lull.LandingId == 0, "a lull's peak: no operation kept");
    }

    // (P4, the player's side: his own command first) In Career, with no operation of his, two landings of
    // his side at sea: an ally's (the lower id) and his own command's. The peak for "his offensive" keeps his own command's landing.
    public static void InCareerHisOwnLandingIsHisOffensive()
    {
        CampaignSim sim = RhythmTests.EastAsia(mode: CampaignMode.Career);
        CommandTree tree = sim.State.Command;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(desron.Id), tell: false) == null, "(his post: DESRON 15)");
        TaskForce ally = sim.State.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0 && t.Id < desron.Id
                                                         && !(tree.NodeOf(t.Id) is CommandNode n && tree.Inside(n))).OrderBy(t => t.Id).FirstOrDefault();
        Assert.True(ally != null, "(an ally's group with a lower id)");
        var (_, at) = RhythmTests.RedWaters(sim);
        RhythmTests.AtSea(sim, ally.Name, at);
        RhythmTests.AtSea(sim, desron.Name, GeoPoint.Offset(at, 90, 60));
        ally.Mission = new GroupMission { Kind = MissionKind.Invade, Point = at };
        desron.Mission = new GroupMission { Kind = MissionKind.Invade, Point = at };
        Assert.True(!sim.State.Operations.Any(o => o.Status == OrderStatus.Active && sim.State.IsPlayerSide(o.SideId) && o.HandedTo == 0), "(no operation of his)");
        Assert.True(RhythmOf(sim).HisOffensive() == (0, desron.Id), $"his own command's landing ({RhythmOf(sim).HisOffensive()}; his {desron.Id}, the ally's {ally.Id})");
    }

    // --- B8: the doorstep peak --------------------------------------------------------------------------------------------------------

    // His whole fleet in port from before any peak was planned, every blue warship group moved to the blue naval base nearest red's fields:
    // red's takeover a day before, so that the lull's peak falls due on the third day.
    private static (CampaignSim Sim, BaseDefinition Port, DateTime Start) InPort(CampaignMode mode = CampaignMode.TheatreCommander, CampaignSim given = null)
    {
        CampaignSim sim = given ?? RhythmTests.EastAsia(mode: mode);
        SideAiState ai = Ai(sim);
        List<GeoPoint> redFields = sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == Red).Select(b => sim.State.Position(b)).ToList();
        BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Blue)
            .OrderBy(b => redFields.Min(f => GeoPoint.DistanceNm(f, sim.State.Position(b)))).ThenBy(b => b.id, StringComparer.Ordinal).First();
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0))
        {
            t.PortId = port.id;
            t.Position = sim.State.Position(port);
        }
        DateTime start = sim.State.Definition.start.AddDays(1);
        sim.State.Now = start;
        ai.TakeoverAt = start.AddDays(-1);
        ai.Rhythm.LastBattle = default;
        return (sim, port, start);
    }

    // (B8: he stays in port: both; the doorstep peak) His fleet in port from before any peak was planned: no
    // peak on days 1 and 2; on the third the peak comes to his doorstep, the port holding his fleet: a submarine box off it, a raider on his
    // busiest trunk near it, each a group in reach or an arrival of the peak, counted in his port's region, under half the peak's factor times
    // the strength in that port; and the port struck first with the peak's two base strikes of the day, 4 h apart at least.
    // ((P7 fix) Unwarned: under way at once, as before P7; warned (rework P7, B2): due 12 hours after it is planned.)
    public static void AfterTwoDaysInPortThePeakComesToHisDoorstep()
    {
        foreach (bool warned in new[] { false, true })
            DoorstepPeak(warned);
        // ((1.0.4: subs are never part of a peak) The rule off: the harbour's submarine box comes as before.
        Rhythm.NoPeakSubmarines = false;
        try
        {
            DoorstepPeak(false);
        }
        finally
        {
            Rhythm.NoPeakSubmarines = true;
        }
    }

    private static void DoorstepPeak(bool warned)
    {
        var (sim, port, start) = InPort();
        SideAiState ai = Ai(sim);
        // ((1.0.1, the new starting air forces, about a third) Red's squadrons brought back to eight aircraft each, as the scene was
        // written: the peak's two base strikes on his port that day need bombers rested for the second.)
        foreach (string field in sim.State.Squadrons.Where(q => q.SideId == Red && Rhythm.LandSquadron(q)).Select(q => q.BaseId).Distinct().ToList())
            CounterTests.Bring(sim, field, 8);
        RhythmTests.RollPeakWarned(sim, warned);
        for (DateTime t = start; t < start.AddHours(Rhythm.DoorstepHours); t = t.AddMinutes(30))
        {
            sim.State.Now = t;
            Round(sim);
            Assert.True(ai.Rhythm.Peak == null, $"no peak on days 1 and 2 ({(t - start).TotalHours:0.0} h in port)");
        }
        Assert.True(ai.Rhythm.NoneAtSeaSince == start, $"(nothing of his at sea since {ai.Rhythm.NoneAtSeaSince})");
        PlanAt(sim, start.AddHours(Rhythm.DoorstepHours));
        Peak peak = ai.Rhythm.Peak;
        string region = Rhythm.RegionKey(sim.State, sim.State.Position(port));
        Assert.True(peak != null && peak.Warned == warned, "(its roll)");
        if (!warned)
            Assert.True(peak.Doorstep == port.id && peak.Region == region && Rhythm.PeakUnderWay(sim.State, ai) == peak,
                        $"on day 3 at his doorstep ({peak?.Doorstep} in {peak?.Region}; his fleet in {port.id}, {region})");
        else
        {
            // ((Rework P7, B2) Warned: planned on day 3 at his doorstep and aimed at once, due 12 hours later (its lead); under way from then.
            // Never put off for want of him at sea: it is aimed at him in port.)
            Assert.True(peak.Doorstep == port.id && peak.Region == region && peak.AimedAt == sim.State.Now
                        && peak.Due == sim.State.Now.AddHours(Rhythm.WarnAheadHours) && Rhythm.PeakUnderWay(sim.State, ai) == null,
                        $"on day 3 at his doorstep, due 12 h on ({peak?.Doorstep} in {peak?.Region}; his fleet in {port.id}, {region})");
            for (DateTime t = sim.State.Now.AddMinutes(30); t <= peak.Due; t = t.AddMinutes(30))
                PlanAt(sim, t);
            Assert.True(Rhythm.PeakUnderWay(sim.State, ai) == peak && peak.Doorstep == port.id, "under way at its due time, still at his doorstep");
        }
        // ((1.0.4) No submarine for a peak (Rhythm.NoPeakSubmarines): its raider only, no harbour box; with the rule off, both.)
        bool boats = !Rhythm.NoPeakSubmarines;
        Assert.True(peak.DoorstepSub == boats && peak.DoorstepRaider, $"its raider given, its harbour box {(boats ? "too" : "not")} (sub {peak.DoorstepSub}, raider {peak.DoorstepRaider})");
        double cap = 0.5 * peak.Factor * RhythmOf(sim).PortStrength(port.id);
        string harbour = LaneTask.SubBlockade + ":" + port.id;
        bool Boxed(string prefix) => ai.Tasks.OfType<LaneTask>().Any(l => l.Lane != null && l.Lane.StartsWith(prefix) && ai.Rhythm.DoorstepCounted.TryGetValue(l.MoverId, out string r) && r == region)
                                     || ai.Arrivals.Any(a => a.Box != null && a.Box.StartsWith(prefix) && a.Purpose == ArrivalPurpose.Peak && a.Region == (region == "" ? null : region));
        Assert.True(Boxed(harbour) == boats, boats ? "a submarine box off his port, counted there" : "no submarine box off his port");
        Assert.True(Boxed(Commander.LaneRaid + ":"), "a raider on his trunk near it, counted there");
        if (!boats)
            Assert.True(ai.Arrivals.Where(a => a.Box != null && a.Purpose == ArrivalPurpose.Peak).All(a => sim.AI.Cast.KindOf(a.Classes) != ContactKind.Submarine)
                        && ai.Rhythm.DoorstepCounted.Keys.All(id => sim.AI.Cast.KindOf(sim.State.TaskForces.First(t => t.Id == id).Ships.Select(s => s.UnitIni)) != ContactKind.Submarine),
                        "no submarine comes for the doorstep peak, its raider a surface group");
        foreach (Arrival a in ai.Arrivals.Where(a => a.Box != null))
            Assert.True(sim.AI.Cast.StrengthOf(a.Classes) <= cap + 1e-6 && (a.Box == harbour ? sim.AI.Cast.KindOf(a.Classes) == ContactKind.Submarine : a.Classes.Count <= Commander.LightRaidShips),
                        $"{a.Box}: {a.TemplateId} of {sim.AI.Cast.StrengthOf(a.Classes):0}, under half the peak's factor times the port's strength ({cap:0})");
        foreach (LaneTask box in ai.Tasks.OfType<LaneTask>().Where(l => ai.Rhythm.DoorstepCounted.ContainsKey(l.MoverId)))
            Assert.True(RhythmTests.Strength(sim, sim.State.TaskForces.First(t => t.Id == box.MoverId)) <= cap + 1e-6 && box.Hours == Rhythm.RaiderStayHours, $"{box.Lane}: under the cap, held 48 h");
        // (Through its 24 h: the boxes' arrivals given their boxes once placed; the port struck first, twice that day.)
        var strikes = new List<DateTime>();
        var log = new List<string>();
        DateTime last = ai.StruckBases.TryGetValue(port.id, out DateTime s0) ? s0 : default;
        for (DateTime t = peak.Due.AddMinutes(30); t < peak.Due.AddHours(Rhythm.PeakHours); t = t.AddMinutes(30))
        {
            PlanAt(sim, t);
            log.Add($"{t:dd HH:mm} flown {(ai.StrikesToday.TryGetValue(Commander.BaseStrike, out var d) ? $"{d.Flown}@{d.Earliest:HH:mm}" : "-")}");
            // (The tests fly no aircraft: a strike launched is taken as flown and home by the next plan.)
            ai.Tasks.RemoveAll(m => m is AirMissionTask { Mission: AirMission.StrikeBase or AirMission.Escort });
            if (ai.StruckBases.TryGetValue(port.id, out DateTime s) && s != last)
            {
                strikes.Add(s);
                last = s;
            }
        }
        if (last != default && !strikes.Contains(last) && last >= peak.Due)
            strikes.Insert(0, last);
        int sameDay = strikes.GroupBy(s => s.Date).Select(g => g.Count()).DefaultIfEmpty(0).Max();
        Assert.True(sameDay >= 2, $"his port struck twice in a day of the peak, no scout first ({string.Join(", ", strikes.Select(s => s.ToString("dd HH:mm")))}){string.Join(" | ", log)}");
        // (The two at least Commander.StrikeEveryHours apart, never one doubled raid.)
        for (int i = 1; i < strikes.Count; i++)
            Assert.True((strikes[i] - strikes[i - 1]).TotalHours >= Commander.StrikeEveryHours - 1e-6,
                        $"the doorstep's strikes 4 h apart at least ({string.Join(", ", strikes.Select(s => s.ToString("dd HH:mm")))})");
        Assert.True(ai.Arrivals.Where(a => a.Box != null && a.GroupId != 0).All(a => a.Sent), "its placed arrivals given their boxes: not "
                    + string.Join("; ", ai.Arrivals.Where(a => a.Box != null && a.GroupId != 0 && !a.Sent)
                        .Select(a => $"{a.Purpose} {a.Box} {a.PlacedHow} at {a.PortId ?? a.At?.ToString()} ({ai.TaskOf(a.GroupId)?.Describe(sim.State) ?? "no task"})")));
        Assert.True(RhythmTests.Pace(sim, region) is RegionPace p && p.Committed > 0, "counted in his port's region");
    }

    // (B8: "where a due peak would be put off a day for want of him at sea, it is not put off") A peak planned while he was at sea falls due
    // when he has been in port less than two days: put off a day as built; at two days, at his doorstep.
    public static void APeakDueAfterTwoDaysInPortIsNotPutOff()
    {
        var (sim, port, start) = InPort();
        SideAiState ai = Ai(sim);
        var (region, _) = RhythmTests.RedWaters(sim);
        Round(sim);
        ai.Rhythm.Peak = new Peak { Due = start.AddHours(30), Region = region, Factor = 2, PlannedAt = start, AimAtDue = true };
        sim.State.Now = start.AddHours(30);
        Round(sim);
        Assert.True(ai.Rhythm.Peak.AimAtDue && ai.Rhythm.Peak.Due == start.AddHours(54) && ai.Rhythm.Peak.Doorstep == null, "in port 30 h: put off a day as built");
        sim.State.Now = start.AddHours(54);
        Round(sim);
        Assert.True(!ai.Rhythm.Peak.AimAtDue && ai.Rhythm.Peak.Doorstep == port.id && ai.Rhythm.Peak.PutOff == 1, $"in port 54 h: at his doorstep ({ai.Rhythm.Peak.Doorstep})");
    }

    // --- Who, the save ----------------------------------------------------------------------------------------------------------------

    // (Common: "Each package has a test that its rules do nothing for the player's commanders, the tutorial's enemy and a side before its
    // takeover") With gameMaster false and before red's takeover: an operation he accepts brings no reinforcement, three days in port no
    // doorstep peak. His commanders keep none of it.
    public static void NoOperationRuleForThePlayersSideOrBeforeTheTakeover()
    {
        foreach (bool gameMaster in new[] { true, false })
        {
            var (sim, port, start) = InPort(given: gameMaster ? null : NoGameMaster());
            SideAiState ai = Ai(sim);
            if (gameMaster)
            {
                ai.TakenOver = false;
                ai.CastThrough = start.AddDays(10);
            }
            Operation(sim, sim.State.Position(RedPort(sim)));
            for (DateTime t = start; t <= start.AddHours(Rhythm.DoorstepHours + 24); t = t.AddHours(3))
                PlanAt(sim, t);
            string who = gameMaster ? "before the takeover" : "gameMaster false";
            Assert.True(Reinforcements(sim).Count == 0 && ai.Rhythm.Reinforced.Count == 0, $"{who}: no reinforcement");
            Assert.True(ai.Rhythm.Peak == null && !ai.Arrivals.Any(a => a.Box != null) && ai.Rhythm.DoorstepCounted.Count == 0, $"{who}: no doorstep");
        }
        var (career, _, _) = InPort(CampaignMode.Career);
        CommandTree tree = career.State.Command;
        SideAiState mine = tree.Memory ??= new SideAiState { SideId = Blue };
        career.AI.CommandNow();
        Assert.True(mine.Rhythm.Reinforced.Count == 0 && mine.Rhythm.DoorstepCounted.Count == 0 && mine.Rhythm.NoneAtSeaSince == default && !mine.Arrivals.Any(a => a.Box != null),
                    "his commanders: never");
    }

    // (Common: "Each reads as 'nothing' in an older format-6 save") Package B-b's saved state crosses a save; a save without it loads empty and
    // red plans on.
    public static void AnOperationSaveFromBeforeLoadsAndPlaysOn()
    {
        var (sim, port, start) = InPort();
        SideAiState ai = Ai(sim);
        for (DateTime t = start; t < start.AddHours(Rhythm.DoorstepHours); t = t.AddMinutes(30))
        {
            sim.State.Now = t;
            Round(sim);
        }
        sim.State.Now = start.AddHours(Rhythm.DoorstepHours);
        Operation(sim, sim.State.Position(RedPort(sim)));
        PlanAt(sim, sim.State.Now);
        Assert.True(ai.Rhythm.Peak?.Doorstep != null && ai.Rhythm.Reinforced.Count > 0, "(a doorstep peak and a reinforcement to save)");
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState kept = CampaignSave.Read(saved, sim.State.Definition, out _, out string refusedKept);
        Assert.True(kept != null && refusedKept == null && kept.AiSides[Red].Rhythm.Peak.Doorstep == port.id && kept.AiSides[Red].Rhythm.NoneAtSeaSince == ai.Rhythm.NoneAtSeaSince
                    && kept.AiSides[Red].Rhythm.Reinforced.Count == ai.Rhythm.Reinforced.Count
                    && kept.AiSides[Red].Arrivals.Count(a => a.Box != null) == ai.Arrivals.Count(a => a.Box != null)
                    && kept.AiSides[Red].Arrivals.Count(a => a.Purpose == ArrivalPurpose.Reinforce) == Reinforcements(sim).Count, $"kept across a save ({refusedKept})");
        JObject json = JObject.Parse(saved);
        foreach (JProperty rhythm in json.Descendants().OfType<JProperty>().Where(p => p.Name == "Rhythm").ToList())
            foreach (JProperty p in rhythm.Descendants().OfType<JProperty>()
                         .Where(p => p.Name is "Reinforced" or "NoneAtSeaSince" or "DoorstepCounted" or "OperationId" or "LandingId" or "PhasePutOff" or "Doorstep" or "DoorstepSub" or "DoorstepRaider").ToList())
                p.Remove();
        foreach (JProperty p in json.Descendants().OfType<JProperty>().Where(p => p.Name == "Box").ToList())
            p.Remove();
        // (An older save has no reinforcements: they are taken out with their purpose.)
        foreach (JObject a in json.Descendants().OfType<JObject>().Where(o => o["Purpose"]?.ToString() == "Reinforce").ToList())
            a.Remove();
        CampaignState older = CampaignSave.Read(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out string refused);
        Assert.True(older != null && refused == null, $"(the older save loaded: {refused})");
        RhythmState o = older.AiSides[Red].Rhythm;
        Assert.True(o.Reinforced.Count == 0 && o.NoneAtSeaSince == default && o.DoorstepCounted.Count == 0 && o.Peak != null && o.Peak.Doorstep == null
                    && o.Peak.OperationId == 0 && o.Peak.PhasePutOff == 0 && !o.Peak.DoorstepSub && older.AiSides[Red].Arrivals.All(a => a.Box == null), "a save from before: empty");
        var again = new CampaignSim(older, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        older.Now = older.Now.AddMinutes(30);
        again.AI.Memory(Red).NextPlan = older.Now;
        again.AI.Update();
        Assert.True(again.AI.Memory(Red).Rhythm.Through == older.Now && again.AI.Memory(Red).Rhythm.NoneAtSeaSince == older.Now, "and red plans on, nothing of his at sea counted from now");
    }
}

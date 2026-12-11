using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G10, stage C) The Front support operation and the trait Ground pounder, on the real East Asia campaign under the new rules: drafted, issued in Theatre Commander
// and proposed in Career; each target picked as its phase begins, a phase with none left or out of reach dropped and the operation never failing for it; the air-alone variant; the board only when a front
// is being pushed back and never a fleet action in its place; the time steppers; the papers; the commander's daily strike only under its conditions, and what it costs.
internal static class FrontSupportOperationTests
{
    private const string Blue = "blue", Red = "red", Bomber = "usaf_b-52g", Korea = "korea", Tsuiki = "tsuiki", FarOff = "andersen";

    private static LoadoutSpec[] Loads(string unitIni) => unitIni.Contains("b-52")
        ? new[]
        {
            new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1.25, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 },
            new LoadoutSpec { Name = "CAS", ReadyUpMinutes = 15, CoolDownMinutes = 120, RangeFactor = 1.25, Weapons = { ["bomb"] = 6 }, FuelKg = 20000 },
        }
        : new LoadoutSpec[0];

    private static NavGrid _nav;

    private static void InWar(Action<CampaignSim> test)
    {
        FixedCatalog.ExtraLoadouts = Loads;
        try
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
            definition.warPlan = new List<WarPlanEntry>();
            definition.ground.airDefence.Clear();
            _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
            var catalog = new FixedCatalog();
            var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), _nav, catalog);
            sim.Weather.Sample = (p, utc) => default;
            sim.AI.Memory(Red).NextPlan = sim.AI.Memory(Red).NextReact = DateTime.MaxValue;
            sim.State.NextAdmiraltyOrder = sim.State.NextOperation = sim.State.NextSiteLook = DateTime.MaxValue;
            test(sim);
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // The bombers at Tsuiki, `n` ready, fuel and bombs for many days: Korea and its rail in reach.
    private static Squadron Based(CampaignSim sim, int n = 4, string baseId = Tsuiki)
    {
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
        wing.BaseId = baseId;
        while (wing.Airframes.Count > n)
            wing.Airframes.RemoveAt(wing.Airframes.Count - 1);
        while (wing.Airframes.Count < n)
            wing.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Bomber, Status = AirframeStatus.Ready });
        foreach (Airframe a in wing.Airframes)
            a.Status = AirframeStatus.Ready;
        BaseStock stock = sim.State.StockOf(baseId);
        stock.JetFuelT = 5000;
        foreach (var supply in SupplyClasses.ByClass(sim.Catalog, new Dictionary<string, int> { ["bomb"] = 1 }))
            stock.Add(supply.Key, 500);
        return wing;
    }

    private static PlanTarget KoreaTarget(CampaignSim sim) => sim.Admiralty.PlanTargets(OperationTemplate.FrontSupport).Single(t => t.FrontId == Korea);

    private static PlanDraft Drafted(CampaignSim sim) => sim.Admiralty.Draft(OperationTemplate.FrontSupport, KoreaTarget(sim));

    private static AdmiraltyOperation Issued(CampaignSim sim, PlanDraft draft = null)
    {
        PlanResult result = sim.Admiralty.Issue(draft ?? Drafted(sim));
        Assert.True(result.Done && result.Operation != null, $"(issued: {result.Text})");
        return result.Operation;
    }

    private static List<AdmiraltyOrder> Phases(CampaignSim sim, AdmiraltyOperation op) => sim.Admiralty.PhasesOf(op).ToList();

    private static bool Told(CampaignSim sim, string text) => sim.State.Messages.Any(m => m.Text.Contains(text));

    // The enemy has taken more of the front than we have on each of the last `days` days.
    private static void PushedBack(CampaignSim sim, int days = 2, int theirs = 4, int ours = 1, string front = Korea)
    {
        for (int day = days - 1; day >= 0; day--)
        {
            DateTime at = sim.State.Now.AddHours(-12 - 24 * day);
            for (int i = 0; i < theirs; i++)
                sim.State.Fronts.Tally(at, front, Red);
            for (int i = 0; i < ours; i++)
                sim.State.Fronts.Tally(at, front, Blue);
        }
    }

    // Every junction feeding Korea cut, so that none would starve anything more.
    private static void NoRailLeft(CampaignSim sim)
    {
        for (int guard = 0; guard < 80; guard++)
        {
            List<LandSitePlace> sites = sim.Admiralty.SitesFor(Blue, LandTargetKind.RailJunction).Where(s => s.FrontId == Korea).ToList();
            if (sites.Count == 0)
                return;
            foreach (LandSitePlace site in sites)
                sim.Fronts.Rail.Cut(site.RailId);
        }
        Assert.True(false, "(junctions left to cut)");
    }

    private static Flight Over(CampaignSim sim, GeoPoint at, int bombs)
    {
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
        Airframe airframe = new Airframe { Id = sim.State.NextId(), UnitIni = Bomber, Status = AirframeStatus.Airborne };
        wing.Airframes.Add(airframe);
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"Buff {sim.State.Flights.Count + 1}", SideId = Blue, Nation = "US", SquadronId = wing.Id, UnitIni = Bomber,
            LoadoutName = "StrikeHeavy", Position = GeoPoint.Offset(at, 90, 3), SpeedKnots = 450, FuelNm = 9000, MaxFuelNm = 9000,
        };
        flight.Airframes.Add(airframe);
        flight.Weapons["bomb"] = bombs;
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static void Cut(CampaignSim sim, AdmiraltyOrder railPhase) => sim.Strikes.StrikeRail(Over(sim, railPhase.Area, 12), railPhase.SiteRailId);

    // A Career game at the fleet post over Tsuiki, its wing in his command.
    private static void FleetPost(CampaignSim sim)
    {
        sim.State.Sectors = SectorMap.For(sim.State.Definition);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        CommandTree tree = sim.State.Command;
        CommandNode fleet = tree.FleetOf(tree.NodeOfBase(Tsuiki));
        Assert.True(fleet != null, "(Tsuiki's fleet)");
        sim.State.CareerProgress.Rank = 3;
        Assert.True(Career.SetPlayerNode(sim.State, fleet, tell: false) == null, "(his post)");
        Promotions.Tick(sim.State, sim.Catalog);
    }

    // --- The draft -----------------------------------------------------------------------------------------------------------------------------------------

    // A live type of the planner, on the fronts being fought, nearest first, in reach counted in aircraft.
    public static void TheFrontsBeingFoughtAreItsTargets() => InWar(sim =>
    {
        Based(sim);
        Assert.True(Admiralty.PlanTypes.Contains(OperationTemplate.FrontSupport), "a live type");
        List<PlanTarget> targets = sim.Admiralty.PlanTargets(OperationTemplate.FrontSupport);
        Assert.True(targets.Count > 0 && targets.Any(t => t.FrontId == Korea), $"Korea on the list: {string.Join(", ", targets.Select(t => t.Name))}");
        Assert.True(targets.All(t => sim.Admiralty.FoughtFronts().Contains(t.FrontId)), "only fronts being fought");
        Assert.True(targets.Select(t => t.Nm).SequenceEqual(targets.Select(t => t.Nm).OrderBy(n => n)), "nearest first");
        PlanTarget korea = targets.Single(t => t.FrontId == Korea);
        Assert.True(korea.Name == "Korea" && korea.Reach.Aircraft == 4 && korea.Reach.Counted == "4 aircraft", $"in reach: {korea.Reach.Counted}");
        Assert.InRange(korea.Nm, korea.Reach.Forces.Min(f => f.Nm) - 0.01, korea.Reach.Forces.Min(f => f.Nm) + 0.01, "the distance is from what reaches it");
        // (Under another air support order: not on the list.)
        Assert.True(sim.Admiralty.OfferAirSupportOn(Blue, Korea) != null, "(an order on it)");
        Assert.True(sim.Admiralty.PlanTargets(OperationTemplate.FrontSupport).All(t => t.FrontId != Korea), "another order's");
    });

    // Two phases, each picked as it begins: the draft has no junction, and is priced; the estimate is the front's, in aircraft.
    public static void DraftedInTwoPhases() => InWar(sim =>
    {
        Based(sim);
        PlanDraft draft = Drafted(sim);
        Assert.True(draft != null && draft.Phases.Count == 2, "two phases");
        AdmiraltyOrder rail = draft.Phases[0], air = draft.Phases[1];
        Assert.True(rail.Kind == OrderKind.LandStrike && rail.IsRailSite && rail.PickedAsItBegins && rail.SiteRailId == null && rail.Title == "cut the rail that feeds the Korea front", rail.Title);
        Assert.True(air.IsAirSupport && air.PickedAsItBegins && air.Title == "air support on the Korea front", air.Title);
        Assert.True(draft.InReach == 4 && draft.Needed == 1 && draft.Warning == null && draft.Strike.Aircraft == 4, $"the estimate: {draft.InReach} of {draft.Needed}, {draft.Warning}");
        Assert.True(draft.Operation.Summary == "cut the rail that feeds the Korea front, then fly air support over it: 8 strike aircraft take 30 % off the enemy there.", draft.Operation.Summary);
        Assert.True(draft.Operation.PenaltyRenown == 30 && (draft.Operation.BonusRenown + rail.RewardRenown + air.RewardRenown) * Admiralty.RewardMultiplier == 260
                    && (draft.Operation.BonusPoints + rail.RewardPoints + air.RewardPoints) * Admiralty.RewardMultiplier == 360, "its pay");
    });

    // ((The critic) Its rail phase's stepper works with no base to say; air support's time can't be set, nor brought under what its 3 days take.)
    public static void TheStepperBoundsNeverLeaveTooLittle() => InWar(sim =>
    {
        Based(sim);
        PlanDraft draft = Drafted(sim);
        var (least, most) = sim.Admiralty.HoursBounds(draft, 0);
        Assert.True(least == 60 && most == 240 && draft.Timeable(0), $"the rail's: {least}..{most}");
        Assert.True(sim.Admiralty.SetHours(draft, 0, 72) == 72 && draft.Phases[0].Briefing.Contains($"within {TimeText.Span(72)}:"), draft.Phases[0].Briefing);
        Assert.True(!draft.Timeable(1), "air support's stands");
        Assert.True(sim.Admiralty.SetHours(draft, 1, 1) == 0 && draft.Phases[1].DurationHours == 120 && sim.Admiralty.HoursBounds(draft, 1) == (0, 0), $"{draft.Phases[1].DurationHours}");
        Assert.True(draft.Phases[1].DurationHours >= 3 * 24, "three days reached fit");
    });

    // --- Issuing -------------------------------------------------------------------------------------------------------------------------------------------

    // Theatre Commander: issued, under way at once, the junction picked now; one at a time, one a day; it stands apart from the board.
    public static void IssuedInTheatreCommander() => InWar(sim =>
    {
        Based(sim);
        AdmiraltyOperation op = Issued(sim);
        Assert.True(op.Planned && op.Status == OrderStatus.Active && op.Template == OperationTemplate.FrontSupport, $"{op.Status}");
        List<AdmiraltyOrder> phases = Phases(sim, op);
        AdmiraltyOrder rail = phases[0];
        Assert.True(rail.Status == OrderStatus.Active && rail.SiteRailId != null && rail.SiteHolder == Red && rail.Title == $"{op.Name} phase 1: cut the rail at {rail.SiteName}" && rail.SiteType == "rail junction", rail.Title);
        Assert.True(rail.AreaNm == LandSites.AreaNm && sim.Fronts.Rail.Node(rail.SiteRailId) != null && rail.DurationHours == 120 && rail.Deadline == sim.State.Now.AddDays(5), $"its place: {rail.AreaNm}");
        Assert.True(phases[1].Status == OrderStatus.Pending, "air support to come");
        Assert.True(sim.Admiralty.PlanRefused(Blue).Contains("One planned operation at a time"), "one at a time");
        Assert.True(Told(sim, "planned by you, is under way"), "said");
        Assert.True(sim.State.Now < sim.State.NextPlanned, "one a day");
    });

    // (With G9-5's hand-down) Its air phase is a squadron he puts on the front himself, which no commander can do for him: never handed down, any other type can be. The rail phase's briefing keeps its days.
    public static void NeverHandedDownAndItsBriefingSaysDays() => InWar(sim =>
    {
        Based(sim);
        sim.State.Sectors = SectorMap.For(sim.State.Definition);
        sim.State.Command.Sync(sim.State);
        AdmiraltyOperation op = Issued(sim);
        Assert.True(!sim.Admiralty.CanHandDown(op), "never handed down");
        op.Template = OperationTemplate.SeaControl;
        Assert.True(sim.Admiralty.CanHandDown(op), "(any other type can be)");
        op.Template = OperationTemplate.FrontSupport;
        Assert.True(Phases(sim, op)[0].Briefing.Contains("within 5 days") && !Phases(sim, op)[0].Briefing.Contains("120 h"), Phases(sim, op)[0].Briefing);
    });

    // A junction fitted a day late is the one that starves it then, never the one at the draft: the offer on the board doesn't go stale, and Accept doesn't cancel it.
    public static void AnOfferAcceptedLateIsPickedThenNotCancelled() => InWar(sim =>
    {
        Based(sim);
        PushedBack(sim);
        AdmiraltyOperation op = sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport);
        Assert.True(op != null && op.Status == OrderStatus.Offered, "offered");
        Assert.True(Phases(sim, op)[0].SiteRailId == null, "no junction written at the offer");
        sim.Admiralty.Update(0);
        Assert.True(op.Status == OrderStatus.Offered, $"no phase Gone: {op.Status}");
        Assert.True(sim.Admiralty.Accept(op) == null && op.Status == OrderStatus.Active, $"{op.Status}");
        Assert.True(Phases(sim, op)[0].Status == OrderStatus.Active && Phases(sim, op)[0].SiteRailId != null, "picked as it begins");
    });

    // The rail cut, the next phase begins by itself; three days flown, the operation is done and paid, each phase in the paper's lines.
    public static void ThePhasesRunInTurnAndThePaperSaysEach() => InWar(sim =>
    {
        Based(sim);
        AdmiraltyOperation op = Issued(sim);
        int renown = sim.State.RenownOf(Blue), points = sim.State.PointsOf(Blue);
        List<AdmiraltyOrder> phases = Phases(sim, op);
        Cut(sim, phases[0]);
        Assert.True(phases[0].Status == OrderStatus.Completed && Told(sim, $"Strike landed at {phases[0].SiteName}"), $"phase 1: {phases[0].Status}");
        AdmiraltyOrder air = phases[1];
        Assert.True(air.Status == OrderStatus.Active && air.SiteFrontId == Korea && air.Deadline == sim.State.Now.AddDays(5) && sim.Supports.OrderOn(Blue, Korea) == air, $"phase 2: {air.Status}");
        Assert.True(sim.Supports.Assign(sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing"), Bomber, "StrikeHeavy", 4, "Buff 1", Korea) == null, "a squadron can be put on it");
        air.AirDays.AddRange(new[] { new DateTime(1985, 6, 9), new DateTime(1985, 6, 10), new DateTime(1985, 6, 11) });
        air.Progress = 3;
        air.AirMost = 8;
        sim.Admiralty.Update(0);
        Assert.True(air.Status == OrderStatus.Completed && op.Status == OrderStatus.Completed, $"{air.Status} {op.Status}");
        Assert.True(sim.State.RenownOf(Blue) - renown == 260 && sim.State.PointsOf(Blue) - points == 360, $"paid: {sim.State.RenownOf(Blue) - renown}, {sim.State.PointsOf(Blue) - points}");
        OrderOutcome paper = sim.State.Outcomes.Single(o => o.OperationId == op.Id);
        Assert.True(paper.Why == "" && paper.Template == OperationTemplate.FrontSupport && paper.Status == OrderStatus.Completed, $"why: [{paper.Why}]");
        Assert.True(paper.Phases.Count == 2 && paper.Phases[0] == $"Phase 1, cut the rail at {phases[0].SiteName}: done (+100 points, +80 renown)." && paper.Phases[1] == "Phase 2, air support on the Korea front: done (+100 points, +80 renown).", string.Join(" | ", paper.Phases));
        Briefing written = OutcomePaper.Of(sim.State, paper);
        string text = string.Join(" / ", written.Sections.SelectMany(s => s.Lines));
        Assert.True(text.Contains("Operation " + op.Name + " (front support).") && text.Contains("Accomplished. /") && text.Contains("Its bonus: +160 points, +100 renown."), text);
    });

    // Saved with the junction still to be picked: read back it is still to be picked, and the next phase is.
    public static void SavedBeforeAPhaseBeginsItsPickedAfterTheLoad() => InWar(sim =>
    {
        Based(sim);
        PushedBack(sim);
        AdmiraltyOperation op = sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport);
        CampaignDefinition definition = sim.State.Definition;
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "front support operation" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState back = CampaignSave.Read(json, definition, out _, out string refused);
        Assert.True(back != null && CampaignSave.Write(back, header) == json, $"round trip ({refused})");
        var again = new CampaignSim(back, sim.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        AdmiraltyOperation loaded = again.State.Operations.Single(o => o.Id == op.Id);
        List<AdmiraltyOrder> phases = again.Admiralty.PhasesOf(loaded).ToList();
        Assert.True(loaded.Template == OperationTemplate.FrontSupport && phases.All(p => p.PickedAsItBegins) && phases[0].SiteRailId == null, $"{loaded.Template}");
        Assert.True(again.Admiralty.Accept(loaded) == null && phases[0].Status == OrderStatus.Active && phases[0].SiteRailId != null, "picked after the load");
    });

    // --- A phase with nothing to aim at --------------------------------------------------------------------------------------------------------------------

    // No junction left by the time it begins: the rail phase is dropped, said, and air support begins in its place; the operation neither fails nor ends.
    public static void ARailPhaseWithNoJunctionLeftIsDropped() => InWar(sim =>
    {
        Based(sim);
        PlanDraft draft = Drafted(sim);
        Assert.True(draft.Phases.Count == 2, "(two phases drafted)");
        NoRailLeft(sim);
        AdmiraltyOperation op = Issued(sim, draft);
        List<AdmiraltyOrder> phases = Phases(sim, op);
        Assert.True(phases[0].Status == OrderStatus.Cancelled && phases[1].Status == OrderStatus.Active && op.Status == OrderStatus.Active, $"{phases[0].Status} {phases[1].Status} {op.Status}");
        Assert.True(Told(sim, "cut the rail that feeds the Korea front: dropped, no junction feeding the Korea front is left to cut or in reach"), "said");
        Assert.True(!sim.State.Outcomes.Any(o => o.OperationId == op.Id), "no paper yet: it goes on");
    });

    // Phase 2's reach is known only as it begins: out of reach by then (the wing sent to Guam, the front beyond its radius) it is dropped, and the operation that did its first phase is done, not failed.
    public static void AirSupportOutOfReachAsItBeginsIsDropped() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        AdmiraltyOperation op = Issued(sim);
        List<AdmiraltyOrder> phases = Phases(sim, op);
        int renown = sim.State.RenownOf(Blue);
        wing.BaseId = FarOff;
        Cut(sim, phases[0]);
        Assert.True(phases[0].Status == OrderStatus.Completed && phases[1].Status == OrderStatus.Cancelled && op.Status == OrderStatus.Completed, $"{phases[0].Status} {phases[1].Status} {op.Status}");
        Assert.True(sim.State.RenownOf(Blue) > renown && Told(sim, "air support on the Korea front: dropped, nothing of yours can reach the Korea front now"), "paid, never failing");
        OrderOutcome paper = sim.State.Outcomes.Single(o => o.OperationId == op.Id);
        Assert.True(paper.Why.StartsWith("Its object met with 1 of its 2 phases done"), paper.Why);
    });

    // The only wing in reach cuts the rail itself, for real: all four are still in the air as phase 1 ends and none is ready. That is no front out of reach: air support begins, with its days to put them
    // on the front, and they can go on it once home.
    public static void AirSupportBeginsWhileTheWingThatCutTheRailIsStillFlying() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        AdmiraltyOperation op = Issued(sim);
        List<AdmiraltyOrder> phases = Phases(sim, op);
        void Step()
        {
            sim.Advance(sim.State.Now.AddMinutes(5));
            sim.State.PendingEngagement = null;
        }
        Assert.True(sim.Air.Prepare(wing, Bomber, "StrikeHeavy", 4, "Buff 1", launchWhenReady: true, out string refused) != null, $"(armed: {refused})");
        Flight flight = null;
        for (int i = 0; i < 40 && flight == null; i++)
        {
            Step();
            flight = sim.State.Flights.FirstOrDefault(f => f.SquadronId == wing.Id);
        }
        Assert.True(flight != null && flight.Airframes.All(wing.Airframes.Contains) && flight.Airframes.Count == wing.Airframes.Count, "(the whole wing, its own airframes, off the ground)");
        Assert.True(sim.Missions.StrikeRail(flight, phases[0].SiteRailId) == null, "(sent at the junction)");
        for (int i = 0; i < 80 && phases[0].Status == OrderStatus.Active; i++)
            Step();
        Assert.True(phases[0].Status == OrderStatus.Completed, $"phase 1: {phases[0].Status}");
        Assert.True(wing.Airframes.All(a => a.Status == AirframeStatus.Airborne) && sim.Admiralty.StrikeReachOf(phases[1]).Aircraft == 0, "(none ready as phase 2 begins)");
        Assert.True(phases[1].Status == OrderStatus.Active && op.Status == OrderStatus.Active && phases[1].Deadline == sim.State.Now.AddDays(5), $"phase 2: {phases[1].Status}, the operation {op.Status}");
        Assert.True(!Told(sim, "dropped"), "nothing dropped");
        for (int i = 0; i < 80 && wing.Airframes.Any(a => a.Status == AirframeStatus.Airborne); i++)
            Step();
        Assert.True(wing.Airframes.All(a => a.Status != AirframeStatus.Airborne) && phases[1].Status == OrderStatus.Active, "(home)");
        Assert.True(sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 2", Korea) == null, "it can be put on the front");
    });

    // The same with every aircraft in its cooldown, or arming, or on another front's work: what it is doing now is no matter of reach.
    public static void AirSupportBeginsWhileItsAircraftAreInTheirCooldown() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        AdmiraltyOperation op = Issued(sim);
        List<AdmiraltyOrder> phases = Phases(sim, op);
        foreach (Airframe a in wing.Airframes)
            a.Status = AirframeStatus.Maintenance;
        Cut(sim, phases[0]);
        Assert.True(phases[0].Status == OrderStatus.Completed && phases[1].Status == OrderStatus.Active && op.Status == OrderStatus.Active && !Told(sim, "dropped"), $"{phases[0].Status} {phases[1].Status} {op.Status}");
    });

    // The rail phase the same: aircraft in their cooldown as the plan is issued can still reach the junction within its 5 days.
    public static void ARailPhaseBeginsWhileItsAircraftAreInTheirCooldown() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        PlanDraft draft = Drafted(sim);
        foreach (Airframe a in wing.Airframes)
            a.Status = AirframeStatus.Maintenance;
        AdmiraltyOperation op = Issued(sim, draft);
        List<AdmiraltyOrder> phases = Phases(sim, op);
        Assert.True(phases[0].Status == OrderStatus.Active && phases[0].SiteRailId != null && phases[1].Status == OrderStatus.Pending && !Told(sim, "dropped"), $"{phases[0].Status} {phases[1].Status}");
    });

    // (A watch said the front had gone quiet, and it is being fought again as air support begins: the stale word doesn't call the operation off.)
    public static void AStaleFrontOverDoesNotCallAirSupportOffAsItBegins() => InWar(sim =>
    {
        Based(sim);
        AdmiraltyOperation op = Issued(sim);
        List<AdmiraltyOrder> phases = Phases(sim, op);
        phases[1].SiteFrontOver = true;
        Cut(sim, phases[0]);
        Assert.True(phases[1].Status == OrderStatus.Active && !phases[1].SiteFrontOver, $"{phases[1].Status}");
        sim.Admiralty.Update(0);
        Assert.True(phases[1].Status == OrderStatus.Active && op.Status == OrderStatus.Active, $"{phases[1].Status} {op.Status}");
    });

    // A junction overrun while its phase runs: that phase withdrawn, air support next.
    public static void AJunctionOverrunMovesOnToAirSupport() => InWar(sim =>
    {
        Based(sim);
        AdmiraltyOperation op = Issued(sim);
        List<AdmiraltyOrder> phases = Phases(sim, op);
        LandRail rail = sim.Fronts.Rail;
        sim.Fronts.SetOwner(sim.Fronts.Map.Cells[rail.NodeCell[rail.IndexOf(phases[0].SiteRailId)]], Blue);
        sim.Admiralty.Update(0);
        Assert.True(phases[0].Status == OrderStatus.Cancelled && phases[1].Status == OrderStatus.Active && op.Status == OrderStatus.Active, $"{phases[0].Status} {phases[1].Status} {op.Status}");
    });

    // Nothing left to do at all: called off at no cost, never failed.
    public static void NoPhaseCanBeginCostsNothing() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        PlanDraft draft = Drafted(sim);
        NoRailLeft(sim);
        wing.BaseId = FarOff;
        int renown = sim.State.RenownOf(Blue);
        double will = sim.State.PointsOf(Blue);
        PlanResult result = sim.Admiralty.Issue(draft);
        Assert.True(!result.Done && result.Operation?.Status == OrderStatus.Cancelled && sim.State.RenownOf(Blue) == renown && sim.State.PointsOf(Blue) == will, $"{result.Text}");
        Assert.True(sim.Admiralty.PlanRefused(Blue) == null, "uses nothing");
    });

    // --- Air alone -----------------------------------------------------------------------------------------------------------------------------------------

    // Where no junction would starve anything: one phase, its own words and pay, its stepper fixed.
    public static void AirSupportAloneWhereNoJunctionWouldStarveAnything() => InWar(sim =>
    {
        Based(sim);
        NoRailLeft(sim);
        PlanTarget target = KoreaTarget(sim);
        Assert.True(!target.RailFeeds, "no junction");
        PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.FrontSupport, target);
        Assert.True(draft.Phases.Count == 1 && draft.Phases[0].IsAirSupport, "air support alone");
        Assert.True(draft.Operation.Summary == "fly air support over the Korea front: no rail junction there would starve anything, so it is air support alone.", draft.Operation.Summary);
        Assert.True(draft.Operation.BonusPoints == Admiralty.OnePhaseBonusPoints && draft.Operation.BonusRenown == Admiralty.OnePhaseBonusRenown && draft.Operation.PenaltyRenown == Admiralty.OnePhasePenaltyRenown, "paid as a one-phase");
        AdmiraltyOperation op = Issued(sim, draft);
        Assert.True(Phases(sim, op)[0].Status == OrderStatus.Active, "under way");
    });

    // --- In Career -----------------------------------------------------------------------------------------------------------------------------------------

    // Proposed at a fleet post: yes when his aircraft can be there, in the superior's voice, the phase's junction picked; no when none can, the draft unspent.
    public static void ProposedInCareerAndAnsweredAtOnce() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        FleetPost(sim);
        Assert.True(sim.Admiralty.PlanRefused(Blue) == null, sim.Admiralty.PlanRefused(Blue));
        foreach (Airframe a in wing.Airframes)
            a.Status = AirframeStatus.Maintenance;
        PlanDraft none = Drafted(sim);
        Assert.True(none.InReach == 0 && none.Needed == 1 && none.Warning != null, $"{none.InReach}");
        PlanResult refused = sim.Admiralty.Issue(none);
        Assert.True(!refused.Done && !refused.Approved && refused.Reply.Contains("the Korea front"), refused.Reply);
        Assert.True(!sim.State.Operations.Any(o => o.Template == OperationTemplate.FrontSupport), "nothing registered");
        foreach (Airframe a in wing.Airframes)
            a.Status = AirframeStatus.Ready;
        PlanDraft draft = Drafted(sim);
        Assert.True(draft.InReach == 4, $"his aircraft count: {draft.InReach}");
        string name = sim.Admiralty.NextName(Blue);
        PlanResult answer = sim.Admiralty.Issue(draft);
        Assert.True(answer.Done && answer.Approved && answer.Reply.Contains("Cut the rail that feeds the Korea front, then keep your squadron over it") && answer.Operation.Name == name, answer.Reply);
        Assert.True(answer.Operation.Planned && Phases(sim, answer.Operation)[0].SiteRailId != null, "under way, its junction picked");
    });

    // Lower posts have no planner.
    public static void BelowAFleetPostThereIsNoPlanner() => InWar(sim =>
    {
        sim.State.Sectors = SectorMap.For(sim.State.Definition);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        Assert.True(Career.SetPlayerNode(sim.State, sim.State.Command.NodeOfBase(Tsuiki), tell: false) == null, "(his post)");
        Promotions.Tick(sim.State, sim.Catalog);
        Assert.True(sim.Admiralty.PlanRefused(Blue)?.Contains("fleet's or the theatre's") == true, sim.Admiralty.PlanRefused(Blue));
    });

    // --- The board -----------------------------------------------------------------------------------------------------------------------------------------

    // On the board when a front is being pushed back two days running, ahead of the rest, and only then.
    public static void OnTheBoardOnlyWhenAFrontIsBeingPushedBack() => InWar(sim =>
    {
        Based(sim);
        Assert.True(sim.Admiralty.OfferBoard(Blue).All(o => o.Template != OperationTemplate.FrontSupport), "no front going back: not on the board");
        foreach (AdmiraltyOperation offered in sim.State.Operations.ToList())
            offered.Status = OrderStatus.Cancelled;
        PushedBack(sim);
        Assert.True(sim.Admiralty.BeingPushedBack(Korea, Blue) && !sim.Admiralty.BeingPushedBack(Korea, Red), "ours, not his");
        List<AdmiraltyOperation> board = sim.Admiralty.OfferBoard(Blue);
        // ((1.0.5, B6: "the next operations board offers 'Retake <base>' first") A lost base of his offered for retaking before it: first after the retake.)
        Console.WriteLine($"FRONTBOARD: {string.Join(" | ", board.Select(o => $"{o.Template} {sim.Admiralty.RetakeName(o)}"))}");
        List<AdmiraltyOperation> rest = board.Where(o => sim.Admiralty.RetakeName(o) == null).ToList();
        Assert.True(rest.Count >= 1 && rest[0].Template == OperationTemplate.FrontSupport && board.IndexOf(rest[0]) == board.Count(o => sim.Admiralty.RetakeName(o) != null), "first on the board (after a retake)");
        AdmiraltyOperation op = rest[0];
        Assert.True(op.Summary == "cut the rail that feeds the Korea front, then fly air support over it. Each target is picked as its phase begins.", op.Summary);
        Assert.True(Phases(sim, op)[1].StrikeWhy == "Our line on the Korea front has gone back two days running.", Phases(sim, op)[1].StrikeWhy);
        Assert.True(sim.Admiralty.FrontPhasesNote(op) == "Phase 1 is an order to strike the rail junction; phase 2 asks for a squadron on the front, put there in AIR OPS.", sim.Admiralty.FrontPhasesNote(op));
    });

    // One day of it is no trend; a day of holding is not going back; nor one where we took as much as he did.
    public static void OneDayOrAnEvenFightIsNotBeingPushedBack() => InWar(sim =>
    {
        Based(sim);
        PushedBack(sim, days: 1);
        Assert.True(!sim.Admiralty.BeingPushedBack(Korea, Blue) && sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport) == null, "one day");
        sim.State.Fronts.Tallies.Clear();
        PushedBack(sim, theirs: 3, ours: 3);
        Assert.True(!sim.Admiralty.BeingPushedBack(Korea, Blue) && sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport) == null, "even");
        sim.State.Fronts.Tallies.Clear();
        Assert.True(!sim.Admiralty.BeingPushedBack(Korea, Blue), "nothing at all");
    });

    // ((The critic) A fleet action is never offered in its place, however much of the enemy's fleet is at sea.
    public static void AFleetActionIsNeverOfferedInItsPlace() => InWar(sim =>
    {
        Based(sim);
        TaskForce fleet = sim.State.TaskForces.First(t => t.SideId == Red && t.Ships.Count >= Admiralty.MinSortieShips && t.Convoy == null);
        fleet.PortId = null;
        fleet.DestinationPortId = null;
        fleet.Position = new GeoPoint(38, 133);
        fleet.Route.Clear();
        int before = sim.State.Operations.Count;
        Assert.True(sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport) == null && sim.State.Operations.Count == before, "nothing offered for it");
        PushedBack(sim);
        AdmiraltyOperation op = sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport);
        Assert.True(op?.Template == OperationTemplate.FrontSupport && Phases(sim, op).All(p => p.Kind != OrderKind.FleetAction), $"{op?.Template}");
    });

    // Not a second: turned down, not offered again for a while; out of his reach, not offered at all; its aircraft still counting there, not offered.
    public static void NotOfferedTwiceNorOutOfReach() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        PushedBack(sim);
        AdmiraltyOperation op = sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport);
        Assert.True(op != null && sim.Admiralty.Decline(op) == null, "(declined)");
        Assert.True(sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport) == null, "not again at once");
        sim.State.Now = sim.State.Now.AddHours(Admiralty.DeclinedMemoryHours + 1);
        sim.State.Fronts.Tallies.Clear();
        PushedBack(sim);
        foreach (Airframe a in wing.Airframes)
            a.Status = AirframeStatus.Maintenance;
        Assert.True(sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport) == null, "nothing reaches it");
    });

    // ((The critic) A change of the board's offer keeps its front and its draft; the phases read as the first time.)
    public static void AnOfferCanBeChangedOnItsOwnFront() => InWar(sim =>
    {
        Based(sim);
        PushedBack(sim);
        AdmiraltyOperation op = sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport);
        Assert.True(sim.Admiralty.ChangeRefused(op) == null, "may be changed");
        PlanDraft draft = sim.Admiralty.ChangeDraft(op);
        Assert.True(draft != null && draft.Target.FrontId == Korea && draft.Target.Name == "Korea" && draft.Phases.Count == 2, "its own front");
        sim.Admiralty.SetHours(draft, 0, 96);
        PlanResult changed = sim.Admiralty.ChangeOffer(op, draft);
        Assert.True(changed.Done && changed.Operation.Status == OrderStatus.Offered && changed.Operation.Template == OperationTemplate.FrontSupport && op.Status == OrderStatus.Cancelled, changed.Text);
    });

    // --- Ground pounder ------------------------------------------------------------------------------------------------------------------------------------

    private static CommandNode Pounder(CampaignSim sim, Stance stance = Stance.Hold, string baseId = Tsuiki, string trait = "ground_pounder")
    {
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOfBase(baseId);
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = stance;
        tree.Sync(sim.State);
        CommanderPerson person = Commanders.PersonOf(sim.State, node);
        Assert.True(person != null, "(a named commander)");
        person.Personality.Clear();
        person.Flaws.Clear();
        person.Earned.Clear();
        person.Assigned = trait;
        return node;
    }

    private static void Round(CampaignSim sim)
    {
        SideAiState ai = sim.State.Command.Memory ??= new SideAiState { SideId = Blue };
        ai.NextPlan = sim.State.Now;
        sim.AI.UpdateCommand();
    }

    private static List<AirMissionTask> RailStrikes(CampaignSim sim) =>
        sim.State.Command.Memory?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.StrikeRail).ToList() ?? new List<AirMissionTask>();

    // The trait is in effect, its card says what it does.
    public static void GroundPounderIsInEffectAndSaysSo() => InWar(sim =>
    {
        TraitDefinition trait = sim.State.Definition.commanders.Trait("ground_pounder");
        Assert.True(trait.InEffect && trait.text == "A base or carrier commander with it, on Automatic and not on Defend, flies one strike a day of their own at the enemy rail junction that most starves a fought front in reach.", trait.text);
    });

    // On Automatic and not on Defend: a strike on the junction that most starves a fought front in reach, a rail strike of the AI's.
    // (Three aircraft, too few for a standing patrol of the test catalogue's bombers to hold the squadron.)
    public static void GroundPounderFliesItsDailyStrike() => InWar(sim =>
    {
        Based(sim, n: 3);
        CommandNode node = Pounder(sim);
        Round(sim);
        AirMissionTask task = RailStrikes(sim).SingleOrDefault();
        Assert.True(task != null && task.RailNodeId != null && task.Count >= Commander.StrikeBaseLeast && task.Count <= Commander.StrikeBaseFlight, $"its strike: {RailStrikes(sim).Count}");
        RailNodeDefinition rail = sim.Fronts.Rail.Node(task.RailNodeId);
        List<(RailNodeDefinition Node, int Index, string Front, int Starved)> best = sim.Fronts.Rail.TargetsFeeding(Blue, sim.Admiralty.FoughtFronts(), n => sim.Fronts.Rail.NodeCell[n] >= 0);
        Assert.True(best.Count > 0 && best.Any(b => b.Node == rail) && sim.State.Fronts.Effects.Count == 0, $"{rail?.id}");
        Assert.True(sim.Admiralty.FoughtFronts().Contains(best.First(b => b.Node == rail).Front), "a fought front");
        Assert.True(node.Doing == $"flying a strike of their own at the rail at {rail.name}", node.Doing);
        Assert.True(Told(sim, $"air strike on the rail at {rail.name}"), "told");
    });

    // One strike a day: a second round the same day flies nothing; a day on, another.
    public static void GroundPounderFliesOneADay() => InWar(sim =>
    {
        Based(sim, n: 3);
        Pounder(sim);
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 1, "(its strike)");
        SideAiState ai = sim.State.Command.Memory;
        sim.State.Now = sim.State.Now.AddHours(2);
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 1, "not a second that day");
        sim.State.Now = sim.State.Now.AddHours(23);
        // (Flown and home: its aircraft ready again.)
        ai.Tasks.RemoveAll(t => t is AirMissionTask a && a.Mission == AirMission.StrikeRail);
        sim.State.PendingFlights.Clear();
        foreach (Airframe a in sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").Airframes)
            a.Status = AirframeStatus.Ready;
        sim.State.Fronts.RailCuts.Clear();
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 1, "the next day, another");
    });

    // Only under its conditions: not on Defend, not on direct control, not without the trait, not a land strike of any other commander's.
    public static void GroundPounderOnlyUnderItsConditions() => InWar(sim =>
    {
        Based(sim, n: 3);
        Pounder(sim, Stance.Defend);
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 0, "not on Defend");
        Pounder(sim, Stance.Hold, trait: null);
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 0, "not without the trait");
        Pounder(sim, Stance.Hold, trait: "fighter_director");
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 0, "not with another");
        CommandNode node = Pounder(sim);
        sim.State.Command.Set(node, Automation.Manual);
        sim.State.Command.Sync(sim.State);
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 0, "not under the player's direct control");
    });

    // (The stance on the card is the one set: a cautious commander left on Hold still flies, an aggressive one set on Defend doesn't.)
    public static void GroundPounderReadsTheStanceSet() => InWar(sim =>
    {
        Based(sim, n: 3);
        CommandNode node = Pounder(sim, Stance.Hold);
        Commanders.PersonOf(sim.State, node).Personality.Add("cautious");
        Assert.True(CommanderTraits.StanceOf(sim.State, node) == Stance.Defend, "(fights as on Defend)");
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 1, "cautious, on Hold: it flies");
        sim.State.Command.Memory.Tasks.RemoveAll(t => t is AirMissionTask a && a.Mission == AirMission.StrikeRail);
        sim.State.Command.Memory.AirLooks.Clear();
        sim.State.Command.Memory.StruckBases.Clear();
        sim.State.Now = sim.State.Now.AddHours(2);
        node = Pounder(sim, Stance.Defend);
        Commanders.PersonOf(sim.State, node).Personality.Add("aggressive");
        Assert.True(CommanderTraits.StanceOf(sim.State, node) == Stance.Hold, "(fights as on Hold)");
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 0, "aggressive, on Defend: it doesn't");
    });

    // (One strike a day is the commander's: a group with two carriers flies one.)
    public static void GroundPounderWithTwoCarriersFliesOneStrike()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.warPlan = new List<WarPlanEntry>();
        definition.ground.airDefence.Clear();
        _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), _nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.AI.Memory(Red).NextPlan = sim.AI.Memory(Red).NextReact = DateTime.MaxValue;
        sim.State.NextAdmiraltyOrder = sim.State.NextOperation = sim.State.NextSiteLook = DateTime.MaxValue;
        bool HasDeck(TaskForce t) => t.SideId == Blue && t.Convoy == null && sim.Deck.Carriers(t).Count > 0;
        List<TaskForce> decks = sim.State.TaskForces.Where(HasDeck).OrderByDescending(t => sim.Deck.Carriers(t).Count).ToList();
        Assert.True(decks.Count >= 2, $"(carrier groups: {decks.Count})");
        TaskForce group = decks[0];
        Hull other = sim.Deck.Carriers(decks[1]).First();
        decks[1].Ships.Remove(other);
        group.Ships.Add(other);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.PortId = null;
        group.LeavingPortUntil = default;
        group.DestinationPortId = null;
        group.Route.Clear();
        group.Position = new GeoPoint(38.5, 130.5);
        Assert.True(sim.Deck.Carriers(group).Count >= 2, "(two carriers)");
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        CommandNode node = tree.NodeOf(group.Id);
        Assert.True(node != null, "(its commander's post)");
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = Stance.Hold;
        tree.Sync(sim.State);
        CommanderPerson person = Commanders.PersonOf(sim.State, node);
        Assert.True(person != null, "(a named commander)");
        person.Personality.Clear();
        person.Flaws.Clear();
        person.Earned.Clear();
        person.Assigned = "ground_pounder";
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 1, $"one strike: {RailStrikes(sim).Count}");
        // (That strike over and its junction open again the same day: the carrier that didn't fly has something to fly at, and the commander has flown today's.)
        SideAiState ai = sim.State.Command.Memory;
        ai.Tasks.RemoveAll(t => t is AirMissionTask a && a.Mission == AirMission.StrikeRail);
        ai.StruckBases.Clear();
        sim.State.Now = sim.State.Now.AddHours(2);
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 0, $"none more that day: {string.Join(", ", RailStrikes(sim).Select(t => $"{t.RailNodeId} off {t.CarrierHullId}"))}");
    }

    // (1.0.1, basesFront option A: every allied base may fly the existing rail strike in Career, one a day per fleet)
    // In Career, Tsuiki outside his post (he commands a task force of another fleet), its commander with no ground pounder trait, flies the
    // rail strike; the day counted for its whole fleet: two hours on, its aircraft ready and the junction open again, nothing more. Its own
    // post never (GroundPounderIsNeverThePlayersOwnPost); without the trait in Theatre Commander nothing (GroundPounderOnlyUnderItsConditions).
    public static void InCareerAnAlliedBaseFliesTheRailStrikeOnceADayForItsFleet() => InWar(sim =>
    {
        Based(sim, n: 3);
        CommandNode tsuiki = Pounder(sim, Stance.Hold, trait: null);
        sim.State.Sectors = SectorMap.For(sim.State.Definition);
        sim.State.Mode = CampaignMode.Career;
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        TaskForce his = sim.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && tree.NodeOf(t.Id) is CommandNode n && tree.FleetOf(n) != null && tree.FleetOf(n) != tree.FleetOf(tsuiki));
        Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(his.Id), tell: false) == null && !tree.Inside(tsuiki) && !CommanderTraits.PoundsTheRail(sim.State, tsuiki),
                    "(his post a task force of another fleet; Tsuiki allied, no ground pounder)");
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 1 && sim.State.Command.Memory.AirLooks.ContainsKey($"pounder:fleet:{tree.FleetOf(tsuiki).FleetId}"),
                    $"its strike, counted for its fleet: {RailStrikes(sim).Count}");
        SideAiState ai = sim.State.Command.Memory;
        ai.Tasks.RemoveAll(t => t is AirMissionTask a && a.Mission == AirMission.StrikeRail);
        ai.StruckBases.Clear();
        sim.State.PendingFlights.Clear();
        foreach (Airframe a in sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").Airframes)
            a.Status = AirframeStatus.Ready;
        sim.State.Fronts.RailCuts.Clear();
        sim.State.Now = sim.State.Now.AddHours(2);
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 0, "not a second that day for its fleet");
        Commander.AlliedRailStrikes = false;
        try
        {
            ai.AirLooks.Remove($"pounder:fleet:{tree.FleetOf(tsuiki).FleetId}");
            sim.State.Now = sim.State.Now.AddHours(1);
            Round(sim);
            Assert.True(RailStrikes(sim).Count == 0, "(the 1.0 rule: without the trait, none)");
        }
        finally
        {
            Commander.AlliedRailStrikes = true;
        }
        // (The next day: another, as GroundPounderFliesOneADay.)
        sim.State.Now = sim.State.Now.AddHours(21);
        ai.Tasks.RemoveAll(t => t is AirMissionTask a && a.Mission == AirMission.StrikeRail);
        sim.State.PendingFlights.Clear();
        foreach (Airframe a in sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").Airframes)
            a.Status = AirframeStatus.Ready;
        sim.State.Fronts.RailCuts.Clear();
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 1, "the next day, another");
    });

    // The player's own post has no named commander: it never flies for him.
    public static void GroundPounderIsNeverThePlayersOwnPost() => InWar(sim =>
    {
        Based(sim, n: 3);
        Pounder(sim);
        sim.State.Sectors = SectorMap.For(sim.State.Definition);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        CommandNode post = sim.State.Command.NodeOfBase(Tsuiki);
        Assert.True(Career.SetPlayerNode(sim.State, post, tell: false) == null, "(his post)");
        Promotions.Tick(sim.State, sim.Catalog);
        Assert.True(Commanders.PersonOf(sim.State, post) == null || !CommanderTraits.PoundsTheRail(sim.State, post), "no named commander of his post");
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 0, "none flown");
    });

    // Flying it costs what any strike does: its bombs out of the base's stocks, its jet fuel; and the flight's strike is the AI's own, cutting the line.
    public static void GroundPounderCostsWhatAStrikeCosts() => InWar(sim =>
    {
        Based(sim, n: 3);
        Pounder(sim);
        BaseStock stock = sim.State.StockOf(Tsuiki);
        string bombs = SupplyClasses.Key(SupplyClass.Bomb);
        int had = stock.AmmoOf(bombs);
        double fuel = stock.JetFuelT;
        Round(sim);
        Assert.True(RailStrikes(sim).Count == 1, "(its strike)");
        string node = RailStrikes(sim)[0].RailNodeId;
        for (int i = 0; i < 40 && !sim.State.Fronts.RailCuts.ContainsKey(node); i++)
        {
            sim.Advance(sim.State.Now.AddMinutes(5));
            sim.State.PendingEngagement = null;
        }
        Assert.True(stock.AmmoOf(bombs) < had && stock.JetFuelT < fuel, $"its bombs and fuel: {had} -> {stock.AmmoOf(bombs)}, {fuel} -> {stock.JetFuelT}");
    });

    // ((The critic) A commander's own strike counts for the order on that junction: flown by the pounder, from its task to the junction cut.)
    public static void GroundPounderCountsForAnOrderOnThatJunction() => InWar(sim =>
    {
        Based(sim, n: 3);
        Pounder(sim);
        Round(sim);
        string junction = RailStrikes(sim).Single().RailNodeId;
        LandSitePlace site = sim.Admiralty.SitesFor(Blue, LandTargetKind.RailJunction).Single(s => s.RailId == junction);
        AdmiraltyOrder order = sim.Admiralty.OfferSite(Blue, site, "chip", "why");
        Assert.True(sim.Admiralty.Accept(order) == null && order.SiteRailId == junction, "(under way, on its junction)");
        for (int i = 0; i < 40 && order.Status == OrderStatus.Active; i++)
        {
            sim.Advance(sim.State.Now.AddMinutes(5));
            sim.State.PendingEngagement = null;
        }
        Assert.True(order.Status == OrderStatus.Completed && sim.State.Fronts.RailCuts.ContainsKey(junction), $"{order.Status}");
    });

    // ((Performance) The rail recount: on Hold the Gap, once in an hour at most, and not at all with no commander due.)
    public static void GroundPoundersLookAtTheRailAtTheHoursPace()
    {
        var (sim, _) = LandOutcomeTests.Fresh("atlantic_1972_hold_the_gap", fixedCatalog: true);
        sim.Fronts.Battle.Prepare();
        HashSet<string> fought = sim.Fronts.Battle.FoughtFronts();
        LandRail rail = sim.Fronts.Rail;
        Assert.True(fought.Count > 0 && rail != null && rail.On, "(its rail, its fronts)");
        var times = new List<double>();
        for (int i = 0; i < 21; i++)
        {
            var one = Stopwatch.StartNew();
            rail.TargetsFeeding("blue", fought, n => rail.NodeCell[n] >= 0);
            times.Add(one.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Console.WriteLine($"    Hold the Gap: the junctions feeding its fought fronts over {rail.Nodes.Count} nodes, median {times[10]:0.000} ms, worst {times[^1]:0.000}");
        Assert.True(times[10] < 100, $"the recount: {times[10]:0.000} ms");
    }

    public static void GroundPounderLooksOnceAnHourAtMostAndOnlyWhenDue() => InWar(sim =>
    {
        Based(sim, n: 3);
        SideAiState ai = sim.State.Command.Memory ??= new SideAiState { SideId = Blue };
        Round(sim);
        Assert.True(ai.RailLooked == DateTime.MinValue, "no such commander: never looked");
        Pounder(sim);
        Round(sim);
        DateTime looked = ai.RailLooked;
        Assert.True(looked == sim.State.Now, "looked");
        ai.Tasks.RemoveAll(t => t is AirMissionTask a && a.Mission == AirMission.StrikeRail);
        ai.AirLooks.Clear();
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Round(sim);
        Assert.True(ai.RailLooked == looked, "within the hour: not again");
        sim.State.Now = sim.State.Now.AddMinutes(31);
        Round(sim);
        Assert.True(ai.RailLooked == sim.State.Now, "an hour on");
    });

    // --- The papers ----------------------------------------------------------------------------------------------------------------------------------------

    private static string Text(Briefing paper) => string.Join(" / ", paper.Sections.SelectMany(s => s.Lines));

    // Air support done, as frame 7a; its aircraft lost said; failed, how many days short, as 7b.
    public static void TheAirSupportPapersReadAsDesigned() => InWar(sim =>
    {
        Based(sim);
        AdmiraltyOrder done = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        Assert.True(sim.Admiralty.Accept(done) == null, "(under way)");
        done.AirDays.AddRange(new[] { new DateTime(1985, 6, 9), new DateTime(1985, 6, 10), new DateTime(1985, 6, 11) });
        done.Progress = 3;
        done.AirMost = 8;
        done.AirLost[Bomber] = 1;
        sim.Admiralty.Update(0);
        OrderOutcome paper = sim.State.Outcomes.Single(o => o.OrderId == done.Id);
        string text = Text(OutcomePaper.Of(sim.State, paper));
        Assert.True(text.Contains("Air support on the Korea front.") && text.Contains("Carried out. Aircraft reached the front on 3 days: 9, 10 and 11 Jun. While 8 flew, the enemy's attack and defence there were 30 % lower.")
                    && text.Contains($"Lost: 1 {sim.Catalog.DisplayName(Bomber)} to ground fire.") && text.Contains("Earned: +100 points, +80 renown."), text);
        sim.Admiralty.Read(paper);
        AdmiraltyOrder short_ = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        Assert.True(sim.Admiralty.Accept(short_) == null, "(under way)");
        short_.AirDays.AddRange(new[] { new DateTime(1985, 6, 9), new DateTime(1985, 6, 10) });
        short_.Progress = 2;
        sim.State.Now = short_.Deadline.AddMinutes(1);
        sim.Admiralty.Update(0);
        string failed = Text(OutcomePaper.Of(sim.State, sim.State.Outcomes.Single(o => o.OrderId == short_.Id)));
        Assert.True(short_.Status == OrderStatus.Failed && failed.Contains($"Failed. Time ran out at {TimeText.At(short_.Deadline)} with aircraft at the front on 2 days of 3.") && failed.Contains("Cost: -15 renown (the rank you hold is kept)."), failed);
    });

    // In Career the same paper carries promotion points only, as frame 7c.
    public static void InCareerThePaperIsInPromotionPoints() => InWar(sim =>
    {
        Based(sim);
        FleetPost(sim);
        AdmiraltyOrder order = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        Assert.True(order != null && (order.Status == OrderStatus.Active || sim.Admiralty.Accept(order) == null), "(under way)");
        order.AirDays.AddRange(new[] { new DateTime(1985, 6, 9), new DateTime(1985, 6, 10), new DateTime(1985, 6, 11) });
        order.Progress = 3;
        order.AirMost = 8;
        sim.Admiralty.Update(0);
        string text = Text(OutcomePaper.Of(sim.State, sim.State.Outcomes.Single(o => o.OrderId == order.Id)));
        Assert.True(text.Contains("Promotion points: +10.") && !text.Contains("renown"), text);
    });

    private static AdmiraltyOrder BlockadeHeld(CampaignSim sim, string portId)
    {
        BaseDefinition port = sim.State.Base(portId);
        var blockade = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = Blue, Kind = OrderKind.Blockade, BaseId = portId, Title = $"Blockade {port.name}", Status = OrderStatus.Active, Required = 24, Progress = 24, Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(4), RewardPoints = 120, RewardRenown = 90, Area = sim.State.Position(port), AreaNm = 50 };
        sim.State.AdmiraltyOrders.Add(blockade);
        sim.Admiralty.Update(0);
        Assert.True(blockade.Status == OrderStatus.Completed, $"{blockade.Status}");
        return blockade;
    }

    // (A blockade finished off a port on a fought front: what held it and what it did.)
    public static void TheBlockadesPaperSaysWhatItDid() => InWar(sim =>
    {
        AdmiraltyOrder blockade = BlockadeHeld(sim, "chinhae");
        Assert.True(blockade.CoastCut, "(a port on a fought front)");
        OrderOutcome paper = sim.State.Outcomes.Single(o => o.OrderId == blockade.Id);
        Assert.True(paper.Why == "3 warships held within 50 nm of Chinhae for 24 hours." && paper.ResultNote == Admiralty.CoastResultLine, $"{paper.Why} / {paper.ResultNote}");
        string text = Text(OutcomePaper.Of(sim.State, paper));
        Assert.True(text.Contains("Carried out. 3 warships held within 50 nm of Chinhae for 24 hours. / The enemy divisions on 150 nm of that coast are at half-supply strength for 3 days.") && text.Contains("Earned: +120 points, +90 renown."), text);
    });

    // Off any front being fought it says as ever, and nothing of a coast.
    public static void TheBlockadesPaperElsewhereIsAsEver() => InWar(sim =>
    {
        BaseDefinition port = sim.State.Definition.bases.First(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == Red);
        AdmiraltyOrder blockade = BlockadeHeld(sim, port.id);
        Assert.True(!blockade.CoastCut, $"(no fought front at {port.name})");
        OrderOutcome paper = sim.State.Outcomes.Single(o => o.OrderId == blockade.Id);
        Assert.True(paper.Why == $"{port.name} blockaded for 24 hours." && paper.ResultNote == null, $"{paper.Why} / {paper.ResultNote}");
        Assert.True(!Text(OutcomePaper.Of(sim.State, paper)).Contains("warships held"), "no such sentence");
    });
}

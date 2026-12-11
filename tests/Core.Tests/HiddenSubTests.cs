using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework P5, package A, the surprise submarine battle: a battle with nothing on the map,
// a surprise sub ambush) The battle from nowhere on East Asia 1985 as the mod ships it, the decision made by hand (HiddenSubs.Due:
// package B's seam): the boat made ahead of his group and the contact opened at the Contacts step (HiddenSubs.Place, Battles.Open), no Avoid,
// only the boat fights, gone after its battle or by the net at the next step, outside the rhythm, never named under the fog, saves.
internal static class HiddenSubTests
{
    private const string Red = "red", Blue = "blue";

    private sealed class Scene
    {
        public CampaignSim Sim;
        public TaskForce His;
        public SideAiState Ai;
        public HiddenSub Record;
        public string Unit;
        public CampaignState State => Sim.State;
    }

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    // A red attack boat's class from its templates (a diesel by its unit name first), known to the catalogue.
    private static string Boat(CampaignSim sim)
    {
        List<string> units = GroupTemplates.Of(sim.State, Red).Where(t => t.kind == "submarine").SelectMany(t => t.slots).SelectMany(s => s.classes.Keys)
            .Where(u => sim.Catalog.Ship(u) != null).ToList();
        return units.FirstOrDefault(u => u.Contains("_ss_")) ?? units.First();
    }

    // East Asia with the fog as campaign.json has it (on), or a fresh copy of its definition with the fog off; red taken over, blue home,
    // red's plans held (nothing of the AI moves in the steps a test runs).
    private static CampaignSim World(bool fog = true, CampaignMode mode = CampaignMode.TheatreCommander)
    {
        CampaignSim sim;
        if (fog)
            sim = RhythmTests.EastAsia(Difficulty.Normal, mode);
        else
        {
            IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
            definition.fogOfWar = false;
            sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, Difficulty = Difficulty.Normal }), RhythmTests.Nav("east_asia_1985"), catalog);
            sim.Weather.Sample = (p, utc) => default;
            SideAiState red = sim.AI.Memory(Red);
            red.TakenOver = true;
            red.TakeoverAt = sim.State.Now;
            RhythmTests.AllHome(sim);
        }
        if (sim.State.Now.TimeOfDay > TimeSpan.FromHours(22))
            sim.State.Now = sim.State.Now.Date.AddDays(1).AddHours(1);
        Ai(sim).NextPlan = DateTime.MaxValue;
        Ai(sim).NextReact = DateTime.MaxValue;
        return sim;
    }

    // DESRON 15 at sea in open water in red's submarine waters, 150 nm and more from every red group and flight, 120 nm from every base (`extra` too), on a 300 nm course
    // through open water, with water for the boat 20 nm ahead; the boat decided for it now (20 nm, `offset` deg, one diesel of red's).
    private static Scene Meet(bool fog = true, double offset = 10, Func<CampaignSim, GeoPoint, bool> extra = null, string name = "DESRON 15",
                              CampaignMode mode = CampaignMode.TheatreCommander)
    {
        CampaignSim sim = World(fog, mode);
        CampaignState state = sim.State;
        NavGrid nav = sim.Orders.Nav;
        List<GeoPoint> red = state.Movers.Where(m => m.SideId == Red).Select(m => m.Position).ToList();
        List<GeoPoint> bases = state.Definition.bases.Select(b => state.Position(b)).ToList();
        string unit = Boat(sim);
        for (int lat = 10; lat <= 50; lat++)
            for (int lon = 110; lon <= 175; lon++)
            {
                var at = new GeoPoint(lat, lon);
                // ((P5) In red's submarine waters, as the plan's B3 has it: Place looks at them again for a boat that waited a step.)
                if (!nav.IsOpenWater(at, NavGrid.OpenWaterDepthM) || red.Any(p => GeoPoint.DistanceNm(p, at) < 150) || bases.Any(b => GeoPoint.DistanceNm(b, at) < 120)
                    || sim.HiddenSubs.WatersAt(Red, Blue, at) == null || extra != null && !extra(sim, at))
                    continue;
                for (int bearing = 0; bearing < 360; bearing += 45)
                {
                    GeoPoint end = GeoPoint.Offset(at, bearing, 300);
                    if (!nav.IsOpenWater(end, NavGrid.OpenWaterDepthM))
                        continue;
                    TaskForce his = RhythmTests.AtSea(sim, name, at);
                    if (sim.Orders.SetCourse(his, end, append: false, enterPort: false) != null || his.Route.Count == 0)
                        continue;
                    HiddenSub record = HiddenSubs.RecordFor(state, his, 20, offset, new[] { unit }, NearestRedBase(state, at), null);
                    if (sim.HiddenSubs.Ahead(his, record) is GeoPoint ahead && GeoPoint.DistanceNm(ahead, at) > 19.9)
                    {
                        Assert.True(HiddenSubs.Due(state, Ai(sim), record), "(the boat decided)");
                        return new Scene { Sim = sim, His = his, Ai = Ai(sim), Record = record, Unit = unit };
                    }
                }
            }
        throw new InvalidOperationException("no scene");
    }

    private static string NearestRedBase(CampaignState state, GeoPoint at) =>
        state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Red).OrderBy(b => GeoPoint.DistanceNm(state.Position(b), at)).First().id;

    private static void Step(Scene s) => s.Sim.Advance(s.State.Now.AddMinutes(1));

    // One step: the contact with the boat, and the boat.
    private static (Engagement Contact, TaskForce Boat) Met(Scene s)
    {
        Step(s);
        Engagement contact = s.State.PendingEngagement;
        TaskForce boat = s.State.TaskForces.FirstOrDefault(t => t.HiddenSub);
        Assert.True(contact != null && boat != null && contact.Contacts.Contains(boat) && contact.Contacts.Contains(s.His),
                    $"(met: contact {contact?.Id}, boat {boat?.Id}, record {s.Record.Why})");
        return (contact, boat);
    }

    // Nothing of the boat left: no group, no task, no intel, no pair, no marker, its record's group cleared.
    private static void NothingLeft(Scene s, int boat, string when)
    {
        CampaignState state = s.State;
        Assert.True(state.TaskForces.All(t => t.Id != boat && !t.HiddenSub), $"{when}: no boat on the map");
        Assert.True(state.AiSides.Values.All(ai => ai.Tasks.All(t => t.MoverId != boat) && !ai.Retreated.ContainsKey(boat) && !ai.Rhythm.BeatenAt.ContainsKey(boat)
                                                   && !ai.Rhythm.NoUseSince.ContainsKey(boat) && !ai.Rhythm.JobDone.ContainsKey(boat)
                                                   && ai.Rhythm.FoughtAt.Keys.All(k => !k.StartsWith(boat + ":") && !k.EndsWith(":" + boat))
                                                   && ai.GaveUpChase.Keys.All(k => !k.StartsWith(boat + ":") && !k.EndsWith(":" + boat))),
                    $"{when}: no task nor mark of it in any memory");
        Assert.True(state.Intel.Values.All(i => !i.Contacts.ContainsKey(boat) && !i.Datums.ContainsKey(boat) && !i.Spotted.ContainsKey(boat)
                                                && !i.SpottedBy.ContainsKey(boat) && !i.SpottedBy.ContainsValue(boat)), $"{when}: no contact, datum or sighting");
        Assert.True(state.AiSides.Values.Append(state.Command?.Memory).Where(ai => ai != null)
                        .All(ai => ai.Tasks.All(t => t.MoverId != boat && !(t is InterceptTask c && c.TargetId == boat)) && ai.SubLeads.All(l => l.MoverId != boat)),
                    $"{when}: no task of it, chase of it or lead of it in any memory, his commanders' too");
        Assert.True(state.Disengaged.All(d => d.A != boat && d.B != boat) && state.Fought.All(f => f.A != boat && f.B != boat) && state.BrokeAway.All(b => b.MoverId != boat),
                    $"{when}: no pair with it");
        Assert.True(state.Command == null || state.Command.Nodes.All(n => !n.KnownSince.ContainsKey(boat)), $"{when}: no commander of his remembers when he first knew it");
        Assert.True(s.Ai.Rhythm.HiddenSubGroup == 0 && s.Ai.Rhythm.HiddenSubs.All(h => h.GroupId == 0) && s.Record.MetAt != default, $"{when}: the marker cleared, the met record kept");
    }

    // The contact auto-resolved as the screen settles it (`sunk`: the boat destroyed, else nothing lost).
    private static BattlePlan Resolve(Scene s, Engagement contact, bool sunk = false)
    {
        Deployment deployment = ContactDefaults.Preset(s.Sim, contact);
        BattlePlan plan = ContactDefaults.Plan(s.Sim, contact, deployment);
        var destroyed = new HashSet<string>(sunk ? plan.Units.Where(u => u.TaskForce?.HiddenSub == true).Select(u => u.Tag) : Enumerable.Empty<string>());
        s.Sim.Battles.Apply(plan, destroyed, 1, autoResolved: true);
        return plan;
    }

    // --- Rework P6, D6: one surprise per task force a day ---------------------------------------------------------------------------------

    // The boat met: his task force's surprise of the day, so no ambush of P4's ahead of him nor a second surprise that day.
    public static void ASurpriseSubmarineIsHisDaysSurprise()
    {
        Scene s = Meet();
        Met(s);
        Assert.True(Rhythm.Surprised(s.State, s.Ai, s.His) && !s.Sim.AI.Rhythm.SlotFree(s.Ai, s.His), "met: his day's surprise");
    }

    // (A second one that day waits for the next day or lapses by its own rules) The boat decided, then an ambush of P4's set
    // ahead of him the same day: at the next step the boat lapses, no contact.
    public static void ADecidedBoatLapsesAfterAnotherSurpriseThatDay()
    {
        Scene s = Meet();
        Rhythm.Surprise(s.State, s.Ai, s.His);
        Step(s);
        Assert.True(s.State.PendingEngagement == null && s.State.TaskForces.All(t => !t.HiddenSub) && s.Record.Why == "his day's surprise met" && s.Ai.Rhythm.HiddenSubDue == null,
                    $"lapsed, no contact ({s.Record.Why})");
    }

    // --- A4: met from nowhere --------------------------------------------------------------------------------------------------------------

    // (Rules 1-3: "only in the battle", "only ahead and on water", "the boat always starts 15-25 nm ahead, unannounced") Under the fog, one step
    // after the boat is due: the contact pending holds his group and a one-boat group 15-25 nm off within 20 deg of his heading, flagged, with no
    // route and no task; the alert is the "attacked by enemy forces we had not seen" line; the boat was never in his side's contacts; the
    // marker is cleared and the record met.
    public static void AHiddenSubmarineIsMetFromNowhere()
    {
        Scene s = Meet();
        double heading = GeoPoint.BearingDeg(s.His.Position, s.His.Route[0].Point);
        GeoPoint from = s.His.Position;
        var (contact, boat) = Met(s);
        double nm = GeoPoint.DistanceNm(from, boat.Position), off = Math.Abs(((GeoPoint.BearingDeg(from, boat.Position) - heading) % 360 + 540) % 360 - 180);
        Assert.True(boat.Ships.Count == 1 && boat.Ships[0].UnitIni == s.Unit && boat.SideId == Red && boat.Route.Count == 0 && s.Ai.TaskOf(boat.Id) == null,
                    $"one boat of the record's class, no route, no task ({boat.Ships.Count} ships, route {boat.Route.Count})");
        Assert.True(nm >= 14.9 && nm <= 25.1 && off <= 20.1, $"15-25 nm ahead, within 20 deg of his heading ({nm:0.0} nm, {off:0.0} deg)");
        Assert.True(contact.Announcement.StartsWith($"{s.His.Name} is attacked by enemy forces we had not seen"), $"the unseen line: {contact.Announcement}");
        Assert.True(s.State.Feed.Any(m => m.Level == MessageLevel.Alert && m.Kind == MessageKind.Contact && m.Text == contact.Announcement), "told as an alert");
        Assert.True(!s.State.IntelOf(Blue).Contacts.ContainsKey(boat.Id), "never in his side's contacts");
        Assert.True(s.Ai.Rhythm.HiddenSubDue == null && s.Ai.Rhythm.HiddenSubGroup == boat.Id && s.Record.MetAt == s.State.Now && s.Record.GroupId == boat.Id,
                    "the marker cleared, the record met, the boat's group kept");
        Assert.True(s.Sim.Battles.InReach(contact, Red).Single() == boat, "the boat alone for the enemy");
    }

    // (The contact on his group, never a nearer one) A group of his 10 nm off his beam: the contact is opened on his group and the
    // alert names it (Detect would have named the nearer pair).
    public static void TheHiddenContactNamesHisGroup()
    {
        Scene s = Meet();
        TaskForce beside = s.State.TaskForces.First(t => t.SideId == Blue && t != s.His && t.Convoy == null && t.Ships.Count > 0 && !t.Ships.All(h => s.Sim.Catalog.IsSubmarine(h.UnitIni)));
        double heading = GeoPoint.BearingDeg(s.His.Position, s.His.Route[0].Point);
        RhythmTests.AtSea(s.Sim, beside.Name, GeoPoint.Offset(GeoPoint.Offset(s.His.Position, heading, 12), (heading + 90) % 360, 10));
        var (contact, _) = Met(s);
        Assert.True(contact.Contacts[0] == s.His && contact.Announcement.Contains(s.His.Name) && !contact.Announcement.Contains(beside.Name),
                    $"opened on his group: {contact.Announcement}");
    }

    // (Rule 4: "his Avoid contact or Convoys only orders do not keep him clear of it") His group under Avoid contact: the contact opens and
    // waits for him; it never breaks away by itself. ((1.0.4) Convoys only is gone: State.Rules.)
    public static void AHiddenSubmarineMeetsAnAvoidContactGroup()
    {
        foreach (Rules rules in new[] { Rules.AvoidContact })
        {
            Scene s = Meet();
            s.His.Rules = rules;
            var (contact, boat) = Met(s);
            Assert.True(s.State.PendingEngagement == contact && !contact.AvoidFailed && !s.Sim.Battles.AvoidsByItself(contact), $"{rules}: the contact waits for him");
            Assert.True(!s.State.Feed.Any(m => m.Text.Contains("broke away")), $"{rules}: no break-away");
        }
    }

    // (Rule 1, with the fog off) The contact line, "Contact: X and enemy forces N nm apart".
    public static void WithoutFogTheHiddenContactUsesTheContactLine()
    {
        Scene s = Meet(fog: false);
        var (contact, _) = Met(s);
        Assert.True(contact.Announcement.StartsWith($"Contact: {s.His.Name} and enemy forces "), contact.Announcement);
    }

    // (A4: "Pre-empted ... the marker stays for the next free Contacts step") A step whose Contacts are taken (here: the campaign decided in it,
    // the end panel first): no boat, the marker kept; the next free step: the boat.
    public static void APreEmptedHiddenSubmarineWaits()
    {
        Scene s = Meet();
        CampaignState state = s.State;
        string victor = state.Victor;
        state.Victor = Blue;
        state.VictoryShown = false;
        state.VictoryAt = state.Now.AddMinutes(1);
        Step(s);
        Assert.True(state.PendingEngagement == null && state.TaskForces.All(t => !t.HiddenSub) && s.Ai.Rhythm.HiddenSubDue == s.Record.KeyOf(), "pre-empted: no boat, the marker kept");
        state.Victor = victor;
        state.VictoryAt = default;
        var (contact, boat) = Met(s);
        Assert.True(contact != null && boat != null, "the next free step: the boat");
    }

    // (A4: "his group by then stopped, in port, in a fight or the day over: the record lapses") Stopped (no route): no boat, the marker cleared,
    // the record's reason kept; the day over likewise.
    public static void ADueBoatLapsesWhenHeStopsOrTheDayEnds()
    {
        Scene s = Meet();
        s.His.Route.Clear();
        Step(s);
        Assert.True(s.State.PendingEngagement == null && s.State.TaskForces.All(t => !t.HiddenSub) && s.Ai.Rhythm.HiddenSubDue == null && s.Record.Why == "stopped",
                    $"stopped: lapsed ({s.Record.Why})");
        Scene d = Meet();
        d.Record.Day = d.State.Now.Date.AddDays(-1);
        d.Ai.Rhythm.HiddenSubDue = d.Record.KeyOf();
        Step(d);
        Assert.True(d.State.PendingEngagement == null && d.State.TaskForces.All(t => !t.HiddenSub) && d.Record.Why == "the day is over", $"the day over: lapsed ({d.Record.Why})");
    }

    // (A decided boat that waited for a free step meets the plan's cheap gates again (HiddenSubs.Gates), not only stopped, in
    // port and in a fight) His group on its way out of port by then: no boat, lapsed "leaving port"; his region in Back's quiet: "quiet".
    public static void AWaitingBoatLapsesOnThePlansGates()
    {
        Scene s = Meet();
        s.His.LeavingPortAt = s.His.Position;
        s.His.LeavingPortUntil = s.State.Now.AddMinutes(30);
        Step(s);
        Assert.True(s.State.PendingEngagement == null && s.State.TaskForces.All(t => !t.HiddenSub) && s.Ai.Rhythm.HiddenSubDue == null && s.Record.Why == "leaving port",
                    $"leaving port: lapsed ({s.Record.Why})");
        Scene q = Meet();
        q.Ai.Rhythm.QuietUntil[Rhythm.RegionKey(q.State, q.His.Position)] = q.State.Now.AddHours(2);
        Step(q);
        Assert.True(q.State.PendingEngagement == null && q.State.TaskForces.All(t => !t.HiddenSub) && q.Record.Why == "quiet", $"Back's quiet: lapsed ({q.Record.Why})");
    }

    // ((P5) A decided boat that waited a step meets the waters again, as the plan's B3 did) His group by then in open water
    // out of red's submarine waters (far from red's naval bases, the straits and his lanes), on a course: no boat, lapsed "out of waters".
    public static void AWaitingBoatLapsesOutOfTheWaters()
    {
        Scene s = Meet();
        NavGrid nav = s.Sim.Orders.Nav;
        bool moved = false;
        for (int lat = 10; lat <= 50 && !moved; lat++)
            for (int lon = 110; lon <= 175 && !moved; lon++)
            {
                var at = new GeoPoint(lat, lon);
                if (!nav.IsOpenWater(at, NavGrid.OpenWaterDepthM) || s.Sim.HiddenSubs.WatersAt(Red, Blue, at) != null
                    || s.State.Movers.Any(m => m.SideId == Red && GeoPoint.DistanceNm(m.Position, at) < 150))
                    continue;
                for (int bearing = 0; bearing < 360 && !moved; bearing += 45)
                {
                    GeoPoint end = GeoPoint.Offset(at, bearing, 300);
                    if (!nav.IsOpenWater(end, NavGrid.OpenWaterDepthM))
                        continue;
                    RhythmTests.AtSea(s.Sim, s.His.Name, at);
                    if (s.Sim.Orders.SetCourse(s.His, end, append: false, enterPort: false) != null || s.His.Route.Count == 0 || !(s.Sim.HiddenSubs.Ahead(s.His, s.Record) is GeoPoint))
                        continue;
                    moved = true;
                }
            }
        Assert.True(moved, "(open water out of red's submarine waters, water ahead)");
        Step(s);
        Assert.True(s.State.PendingEngagement == null && s.State.TaskForces.All(t => !t.HiddenSub) && s.Ai.Rhythm.HiddenSubDue == null && s.Record.Why == "out of waters",
                    $"out of the waters: lapsed ({s.Record.Why})");
    }

    // (P5: never beyond where he stops) His route ending 8 nm ahead in open water (he stops at his last waypoint): no boat,
    // lapsed "no room ahead"; ending 18 nm ahead: the boat (drawn 20 nm) met no farther than 18 nm from where he was.
    public static void TheBoatNeverSitsBeyondTheEndOfHisRoute()
    {
        foreach (double endNm in new[] { 8.0, 18.0 })
        {
            Scene s = Meet();
            GeoPoint from = s.His.Position;
            double heading = GeoPoint.BearingDeg(from, s.His.Route[0].Point);
            GeoPoint end = GeoPoint.Offset(from, heading, endNm);
            Assert.True(s.Sim.Orders.Nav.IsOpenWater(end, NavGrid.OpenWaterDepthM), "(his route's end in open water)");
            s.His.Route.Clear();
            s.His.Route.Add(new RoutePoint { Point = end, IsWaypoint = true });
            Step(s);
            TaskForce boat = s.State.TaskForces.FirstOrDefault(t => t.HiddenSub);
            if (endNm < HiddenSubs.MinStartNm)
                Assert.True(s.State.PendingEngagement == null && boat == null && s.Ai.Rhythm.HiddenSubDue == null && s.Record.Why == "no room ahead",
                            $"{endNm} nm of route left: lapsed ({s.Record.Why}, boat {(boat == null ? "none" : $"{GeoPoint.DistanceNm(from, boat.Position):0.0} nm")})");
            else
                Assert.True(boat != null && s.State.PendingEngagement != null && GeoPoint.DistanceNm(from, boat.Position) <= endNm + 0.05,
                            $"{endNm} nm of route left: the boat within it ({s.Record.Why}, {(boat == null ? "none" : $"{GeoPoint.DistanceNm(from, boat.Position):0.0} nm")})");
        }
    }

    // (The design: "no task and no route, so Intent gives Hold ... the auto-resolve starts it silent ... The boat must never get a route") In the
    // battle's plan the boat holds (not withdrawing) and starts silent.
    public static void AHiddenBoatHoldsAndAmbushes()
    {
        Scene s = Meet();
        var (contact, boat) = Met(s);
        Assert.True(boat.Route.Count == 0 && BattleOrders.Why(boat, null) == null && BattleOrders.Intent(boat, null) == BattleIntent.Hold, "no route: it holds, never withdraws");
        BattlePlan plan = ContactDefaults.Plan(s.Sim, contact, ContactDefaults.Preset(s.Sim, contact));
        List<BattleUnit> units = plan.Units.Where(u => u.TaskForce == boat).ToList();
        Assert.True(units.Count == 1 && units.All(u => u.Intent == BattleIntent.Hold && u.Silent == true), $"in the plan: holds, silent ({units.FirstOrDefault()?.Intent})");
    }

    // --- A3: no Avoid ------------------------------------------------------------------------------------------------------------------------

    // (Rule 4: "Avoid: not possible") The contact can't be avoided: Avoid is false, nothing rolled, nothing told, the contact stays; not by
    // itself either. The same contact without the flag rolls as any (it breaks away or fails).
    public static void AHiddenSubmarineContactOffersNoAvoid()
    {
        Scene s = Meet();
        var (contact, boat) = Met(s);
        int told = s.State.Messages.Count;
        Assert.True(!s.Sim.Battles.AvoidsByItself(contact) && !s.Sim.Battles.Avoid(contact) && !contact.AvoidFailed && s.State.PendingEngagement == contact
                    && s.State.Messages.Count == told, "no Avoid: nothing rolled or told, the contact stays");
        boat.HiddenSub = false;
        bool avoided = s.Sim.Battles.Avoid(contact);
        Assert.True(avoided || contact.AvoidFailed, "without the flag: Avoid rolls as for any contact");
    }

    // --- A5: only the boat fights ------------------------------------------------------------------------------------------------------------

    // (Rule 9: only the boat fights) His group 200 nm off a red airfield with ready aircraft, a red surface group 80 nm off the
    // contact: in its plan the enemy's units are the boat's alone, no sortie, no field, no defences, no airfields line; the same contact with a
    // real boat brings the surface group in and the field's aircraft.
    public static void OnlyTheHiddenBoatFights()
    {
        bool NearAField(CampaignSim sim, GeoPoint at) => sim.State.Squadrons.Any(q => q.SideId == Red && sim.State.OwnerOf(q.BaseId) == Red && sim.State.Base(q.BaseId) is BaseDefinition b
                                                                                  && b.kind == BaseKind.AirBase && GeoPoint.DistanceNm(sim.State.Position(b), at) is double nm && nm > 170 && nm < 230
                                                                                  && q.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 4);
        Scene s = Meet(extra: NearAField);
        var (contact, boat) = Met(s);
        TaskForce sag = s.State.TaskForces.Where(t => t.SideId == Red && !t.HiddenSub && t.Convoy == null && t.Ships.Count > 0 && !t.Ships.All(h => s.Sim.Catalog.IsSubmarine(h.UnitIni)))
            .OrderBy(t => t.Id).First();
        sag.PortId = null;
        sag.Position = GeoPoint.Offset(contact.Point, 200, 80);
        // (A red lane group in the battle's waters: here the surface group again, as the lanes' traffic would bring it.)
        TaskForce lane = s.State.TaskForces.Where(t => t.SideId == Red && !t.HiddenSub && t != sag && t.Convoy == null && t.Ships.Count > 0).OrderBy(t => t.Id).First();
        var traffic = s.Sim.Battles.Traffic;
        s.Sim.Battles.Traffic = (e, units) =>
        {
            List<(TaskForce, Placement)> found = traffic?.Invoke(e, units) ?? new List<(TaskForce, Placement)>();
            found.Add((lane, new Placement { Position = GeoPoint.Offset(e.Point, 90, 30), Waypoint = GeoPoint.Offset(e.Point, 90, 60) }));
            return found;
        };
        // (A red base with defences ashore, the contact's point moved beside it for the defences' look.)
        BaseDefinition defended = null;
        GeoPoint point = contact.Point;
        foreach (BaseDefinition b in s.State.Definition.bases.Where(b => s.State.OwnerOf(b.id) == Red))
        {
            contact.Point = GeoPoint.Offset(s.State.Position(b), 90, 5);
            boat.HiddenSub = false;
            bool any = s.Sim.Battles.DefencesAshore(contact, Blue).Item1 != null;
            boat.HiddenSub = true;
            if (any)
            {
                defended = b;
                break;
            }
        }
        string ashore = s.Sim.Battles.DefencesAshore(contact, Blue).Item1;
        contact.Point = point;
        Assert.True(defended != null, "(a red base with defences ashore)");

        var failed = new List<string>();
        BattlePlan plan = ContactDefaults.Plan(s.Sim, contact, ContactDefaults.Preset(s.Sim, contact));
        List<BattleUnit> theirs = plan.Units.Where(u => u.SideId == Red).ToList();
        if (!(theirs.Count > 0 && theirs.All(u => u.TaskForce == boat)))
            failed.Add($"the plan's enemy units: {string.Join(", ", theirs.Select(u => u.TaskForce?.Name ?? u.UnitIni).Distinct())}");
        if (s.Sim.Battles.InReach(contact, Red).Contains(sag))
            failed.Add("the surface group 80 nm off in reach");
        if (s.Sim.Battles.EnemySorties(contact, 4, 4).Count > 0)
            failed.Add("the field's aircraft sortie");
        if (s.Sim.Battles.EnemyAirfields(contact, Blue) != null)
            failed.Add("the airfields line");
        if (ashore != null)
            failed.Add($"defences ashore: {ashore}");
        s.Sim.Battles.PlaceFields(plan, look: false);
        if (plan.Units.Any(u => u.SideId == Red && u.TaskForce != boat))
            failed.Add("an enemy field in the played battle");
        Assert.True(failed.Count == 0, $"only the boat fights: {string.Join("; ", failed)}");
        boat.HiddenSub = false;
        BattlePlan real = ContactDefaults.Plan(s.Sim, contact, ContactDefaults.Preset(s.Sim, contact));
        Assert.True(s.Sim.Battles.InReach(contact, Red).Contains(sag) && s.Sim.Battles.EnemySorties(contact, 4, 4).Count > 0
                    && real.Units.Any(u => u.TaskForce == sag) && real.Units.Any(u => u.TaskForce == lane),
                    "a real boat's contact: the surface group in reach, the field's aircraft come, the lane's group joins");
    }

    // --- A6: it is gone ----------------------------------------------------------------------------------------------------------------------

    // ((Every cleanup with a test that fails without it) One entry of each kind Gone clears, written for the boat before its
    // battle: his side's contact, datum, sighting and spotter of it, its own spotting; a chase of his given up by it and a retreat of its; a
    // chase of it and a lead of it in his commanders' memory.)
    private static void Litter(Scene s, TaskForce boat)
    {
        CampaignState state = s.State;
        SideIntel his = state.IntelOf(Blue);
        Contact Seen() => new Contact { MoverId = boat.Id, Kind = ContactKind.Submarine, Position = boat.Position, LastSeen = state.Now, Count = 1 };
        his.Contacts[boat.Id] = Seen();
        his.Datums[boat.Id] = Seen();
        his.Spotted[boat.Id] = state.Now;
        his.SpottedBy[boat.Id] = s.His.Id;
        state.IntelOf(Red).SpottedBy[s.His.Id] = boat.Id;
        s.Ai.GaveUpChase[InterceptTask.ChaseKey(boat.Id, s.His.Id)] = state.Now;
        s.Ai.Retreated[boat.Id] = state.Now;
        SideAiState mine = state.Command.Memory ??= new SideAiState { SideId = Blue };
        mine.Tasks.Add(new InterceptTask { Id = state.NextId(), MoverId = s.His.Id, TargetId = boat.Id, Since = state.Now, Why = "test" });
        mine.SubLeads.Add(new SubLead { MoverId = boat.Id, At = boat.Position, RadiusNm = 10, Learnt = state.Now, Source = "test" });
        // ((P5) His automatic commanders' memory of when they first knew it: his group's node and the top one.)
        state.Command.NodeOf(s.His.Id).KnownSince[boat.Id] = state.Now;
        state.Command.Nodes[0].KnownSince[boat.Id] = state.Now;
    }

    // (Rule 10: "1. It is gone") Auto-resolved, the boat surviving: right after it is applied nothing of it is left (each kind of trace written
    // before it: Litter); the record keeps its meeting; the battle reported as any.
    public static void AHiddenSubmarineLeavesNothingAfterItsBattle()
    {
        Scene s = Meet();
        var (contact, boat) = Met(s);
        Litter(s, boat);
        int reports = s.State.Reports.Count;
        Resolve(s, contact);
        Assert.True(s.State.PendingEngagement == null && s.State.Reports.Count == reports + 1, "applied and reported");
        NothingLeft(s, boat.Id, "after its battle");
        Assert.True(s.Record.Why == "after its battle", s.Record.Why);
    }

    // (A6, the net) A contact parted (fast-forward, call-off: Battles.Part, no Fought): the boat is there until the next step, then gone.
    public static void APartedHiddenContactLeavesNothing()
    {
        Scene s = Meet();
        var (contact, boat) = Met(s);
        s.Sim.Battles.Part(contact);
        s.State.PendingEngagement = null;
        Step(s);
        NothingLeft(s, boat.Id, "parted, a step on");
    }

    // (A6, the net) A battle that could not be brought into the campaign (Battles.Abandon): gone at the next step.
    public static void AnAbandonedHiddenContactLeavesNothing()
    {
        Scene s = Meet();
        var (contact, boat) = Met(s);
        BattlePlan plan = ContactDefaults.Plan(s.Sim, contact, ContactDefaults.Preset(s.Sim, contact));
        s.Sim.Battles.Abandon(plan);
        Assert.True(s.State.PendingEngagement == null, "(abandoned)");
        Step(s);
        NothingLeft(s, boat.Id, "abandoned, a step on");
    }

    private sealed class UnreadableRounds : IReadOnlyDictionary<string, Dictionary<string, int>>
    {
        public Dictionary<string, int> this[string key] => throw new InvalidOperationException("unreadable");
        public IEnumerable<string> Keys => throw new InvalidOperationException("unreadable");
        public IEnumerable<Dictionary<string, int>> Values => throw new InvalidOperationException("unreadable");
        public int Count => throw new InvalidOperationException("unreadable");
        public bool ContainsKey(string key) => throw new InvalidOperationException("unreadable");
        public bool TryGetValue(string key, out Dictionary<string, int> value) => throw new InvalidOperationException("unreadable");
        public IEnumerator<KeyValuePair<string, Dictionary<string, int>>> GetEnumerator() => throw new InvalidOperationException("unreadable");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // (A6, the net) An apply that threw (its finally clears the contact, Fought never raised): the boat is still there, then gone at the next step.
    public static void AFailedApplyLeavesNoHiddenSubmarine()
    {
        Scene s = Meet();
        var (contact, boat) = Met(s);
        BattlePlan plan = ContactDefaults.Plan(s.Sim, contact, ContactDefaults.Preset(s.Sim, contact));
        bool threw = false;
        try
        {
            s.Sim.Battles.Apply(plan, new HashSet<string>(), 1, new UnreadableRounds());
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        Assert.True(threw && s.State.PendingEngagement == null && s.State.TaskForces.Contains(boat), "(the apply threw, the contact cleared, no Fought)");
        Step(s);
        NothingLeft(s, boat.Id, "a failed apply, a step on");
    }

    // ((Only groups the player runs, rewritten from the earlier "an automatic one's contact settled by its commander") His group
    // automatic, its commander not calling, when the decided boat comes: no boat, no contact, the record lapsed "an automatic commander's".
    public static void AnAutomaticGroupsHiddenContactLeavesNothing()
    {
        Scene s = Meet();
        CommandTree tree = s.State.Command;
        CommandNode node = tree.NodeOf(s.His.Id);
        tree.Set(node, Automation.Automatic);
        node.Steering.CallMe = CallMe.None;
        Step(s);
        Assert.True(s.State.PendingEngagement == null && s.State.TaskForces.All(t => !t.HiddenSub) && s.Ai.Rhythm.HiddenSubDue == null && s.Ai.Rhythm.HiddenSubGroup == 0
                    && s.Record.Why == "an automatic commander's" && s.Record.MetAt == default, $"no boat for an automatic commander's group ({s.Record.Why})");
    }

    // ((Only groups the player runs, rewritten from the earlier Career test) His post the command above DESRON 15, DESRON 15 automatic
    // under it, its commander not calling: no boat, the record lapsed "an automatic commander's"; DESRON 15 his to run (Manual): the boat comes.
    public static void ACareerAutomaticGroupsHiddenContactLeavesNothing()
    {
        Scene s = Meet(mode: CampaignMode.Career);
        CommandTree tree = s.State.Command;
        CommandNode node = tree.NodeOf(s.His.Id);
        CommandNode post = tree.Superior(node);
        Assert.True(post != null && Career.SetPlayerNode(s.State, post, tell: false) == null && tree.Inside(tree.NodeOf(s.His.Id)), "(his post: the command above DESRON 15)");
        node = tree.NodeOf(s.His.Id);
        tree.Set(node, Automation.Automatic);
        node.Steering.CallMe = CallMe.None;
        Step(s);
        Assert.True(s.State.PendingEngagement == null && s.State.TaskForces.All(t => !t.HiddenSub) && s.Record.Why == "an automatic commander's",
                    $"Career, an automatic commander's group: no boat ({s.Record.Why})");
        Scene m = Meet(mode: CampaignMode.Career);
        CommandTree mine = m.State.Command;
        Assert.True(Career.SetPlayerNode(m.State, mine.Superior(mine.NodeOf(m.His.Id)), tell: false) == null, "(his post again)");
        mine.Set(mine.NodeOf(m.His.Id), Automation.Manual);
        var (contact, _) = Met(m);
        Assert.True(CommandBattles.PlayersBattle(m.State, contact) && !CommandBattles.Commanders(m.State, contact), "a group he runs: the boat comes, his to fight");
    }

    // ((Not the usual 200 nm join: only what is within 50 nm of the target) In the boat's
    // contact, of his: a surface group 40 nm off the struck group and an F/A-18 flight 30 nm off join; a group and a flight 70 nm off do not; a
    // carrier group 120 nm off is not brought in by her flight within 30 nm (nor by Link); no aircraft at his fields are offered (idle or armed),
    // none placed for a played battle; a group of his chained in only within 50 nm of the struck group; the briefing says 50 nm for both. The same
    // contact with a real boat: the 70 nm ones and the carrier join, his field's aircraft are offered.
    public static void OnlyWhatIsWithin50NmJoinsOnHisSide()
    {
        bool NearOurField(CampaignSim sim, GeoPoint at) => sim.State.Squadrons.Any(q => q.SideId == Blue && sim.State.OwnerOf(q.BaseId) == Blue && sim.State.Base(q.BaseId) is BaseDefinition b
                                                                                    && b.kind == BaseKind.AirBase && GeoPoint.DistanceNm(BattleFields.PlaceOf(b), at) < 230
                                                                                    && q.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 2);
        Scene s = Meet(extra: NearOurField);
        var (contact, boat) = Met(s);
        CampaignSim sim = s.Sim;
        NavGrid nav = sim.Orders.Nav;
        GeoPoint struck = s.His.Position;
        double away = (GeoPoint.BearingDeg(struck, boat.Position) + 180) % 360;
        GeoPoint Water(double nm, double from = 0) => Enumerable.Range(0, 12).Select(i => GeoPoint.Offset(struck, (away + from + (i % 2 == 0 ? 1 : -1) * (i / 2) * 15 + 360) % 360, nm))
            .First(p => nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        List<TaskForce> ours = s.State.TaskForces.Where(t => t.SideId == Blue && t != s.His && t.Convoy == null && t.Ships.Count > 0 && t.Name != "CVBG Midway"
                                                             && !t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni)) && !sim.Battles.HasCarrier(t)).Take(2).ToList();
        TaskForce near = RhythmTests.AtSea(sim, ours[0].Name, Water(40, -60)), far = RhythmTests.AtSea(sim, ours[1].Name, Water(70, 60));
        Flight close = AiInBattleTests.Hornets(sim, Water(30, -30)), distant = AiInBattleTests.Hornets(sim, Water(70, 30));
        // (Homed on his field near the scene, not far-off Atsugi, so neither is at bingo.)
        Squadron field = s.State.Squadrons.Where(q => q.SideId == Blue && s.State.OwnerOf(q.BaseId) == Blue && s.State.Base(q.BaseId)?.kind == BaseKind.AirBase)
            .OrderBy(q => GeoPoint.DistanceNm(s.State.Position(s.State.Base(q.BaseId)), struck)).First();
        close.SquadronId = distant.SquadronId = field.Id;
        TaskForce midway = RhythmTests.AtSea(sim, "CVBG Midway", Water(120));
        Hull deck = midway.Ships.First(h => sim.Catalog.Ship(h.UnitIni)?.HasRole("Carrier") == true);
        Flight hers = AiInBattleTests.Hornets(sim, Water(30, 30));
        hers.CarrierHullId = deck.Id;

        var failed = new List<string>();
        List<Mover> reach = sim.Battles.InReach(contact, Blue);
        foreach (var (m, want, what) in new (Mover, bool, string)[] { (near, true, "the group 40 nm off"), (close, true, "the flight 30 nm off"), (hers, true, "the carrier's flight 30 nm off"),
                                                                    (far, false, "the group 70 nm off"), (distant, false, "the flight 70 nm off"), (midway, false, "the carrier 120 nm off") })
            if (reach.Contains(m) != want)
                failed.Add($"{what}: {(want ? "out" : "in")} ({GeoPoint.DistanceNm(struck, m.Position):0} nm{(m is Flight f ? $", bingo {BattleFuel.Of(s.State, sim.Air, f).AtBingo}, unarmed {f.Unarmed}" : "")})");
        contact.Contacts.Add(hers);
        sim.Battles.Link(contact);
        if (contact.Contacts.Contains(midway))
            failed.Add("the carrier 120 nm off linked in by her flight");
        contact.Contacts.Remove(hers);
        if (sim.Battles.AirfieldsInReach(contact, Blue).Count > 0 || sim.Battles.ArmedInReach(contact, Blue).Count > 0)
            failed.Add("aircraft at his fields offered");
        BattlePlan plan = ContactDefaults.Plan(sim, contact, ContactDefaults.Preset(sim, contact));
        sim.Battles.PlaceFields(plan, look: false);
        if (plan.Units.Any(u => u.Kind == BattleUnitKind.Field || u.FieldSortie))
            failed.Add("a field or a sortie in the battle");
        string text = ContactBriefing.Of(sim, contact).Text();
        if (!text.Contains("our task forces within 50 nm and aircraft within 50 nm can join the action"))
            failed.Add("the briefing's join line");
        // (The map's one join ring, 50 nm, centred on the struck group (Battles.JoinCentre), not the contact's point.)
        GeoPoint centre = Battles.JoinCentre(contact);
        if (GeoPoint.DistanceNm(centre, struck) > 0.01 || Battles.JoinRanges(contact) != (HiddenSubs.JoinNm, HiddenSubs.JoinNm))
            failed.Add($"the map's join ring: centred {GeoPoint.DistanceNm(centre, struck):0.0} nm off the struck group ({GeoPoint.DistanceNm(contact.Point, struck):0.0} nm to the contact's point)");
        // (A group of his 6 nm past a boat 47 nm ahead, 53 nm off the struck group: not chained into the boat's contact.)
        double ahead = GeoPoint.BearingDeg(struck, boat.Position);
        GeoPoint was = boat.Position;
        boat.Position = GeoPoint.Offset(struck, ahead, 47);
        near.Position = GeoPoint.Offset(struck, ahead, 53);
        var movers = new List<Mover>();
        s.State.MoversInto(movers);
        Engagement chained = sim.Battles.Open(s.His, boat, 47, movers);
        if (chained.Contacts.Contains(near))
            failed.Add("a group 53 nm off the struck group chained in");
        boat.HiddenSub = false;
        bool chainsReal = sim.Battles.Open(s.His, boat, 47, movers).Contacts.Contains(near);
        boat.HiddenSub = true;
        boat.Position = was;
        near.Position = Water(40, -60);
        Assert.True(failed.Count == 0, $"only what is within 50 nm: {string.Join("; ", failed)}");

        // ((Plus his aircraft already in the air within 50 nm) Midway now 40 nm off the struck group: she joins
        // with her flight 30 nm off, not with her flight 70 nm off (in InReach nor by Link); a flight off the struck group's own deck 150 nm off
        // joins, as always. With the limit off her flight 70 nm off joins.)
        midway.Position = Water(40, 120);
        Flight wide = AiInBattleTests.Hornets(sim, Water(70, 120)), own = AiInBattleTests.Hornets(sim, Water(150, 180));
        wide.CarrierHullId = deck.Id;
        own.CarrierHullId = s.His.Ships[0].Id;
        List<Mover> second = sim.Battles.InReach(contact, Blue);
        foreach (var (m, want, what) in new (Mover, bool, string)[] { (midway, true, "the carrier 40 nm off"), (hers, true, "her flight 30 nm off"), (wide, false, "her flight 70 nm off"),
                                                                    (own, true, "the struck group's own flight 150 nm off") })
            if (second.Contains(m) != want)
                failed.Add($"{what}: {(want ? "out" : "in")} ({GeoPoint.DistanceNm(struck, m.Position):0} nm)");
        var before = contact.Contacts.ToList();
        contact.Contacts.Add(midway);
        sim.Battles.Link(contact);
        if (contact.Contacts.Contains(wide) || !contact.Contacts.Contains(hers))
            failed.Add($"Link with the carrier 40 nm off: her flight 70 nm off {(contact.Contacts.Contains(wide) ? "in" : "out")}, 30 nm off {(contact.Contacts.Contains(hers) ? "in" : "out")}");
        contact.Contacts.RemoveAll(m => !before.Contains(m));
        contact.Linked.RemoveAll(id => before.All(m => m.Id != id));
        Assert.True(failed.Count == 0, $"another carrier's aircraft only within 50 nm: {string.Join("; ", failed)}");
        Battles.OthersFlightsWithin50Nm = false;
        try
        {
            Assert.True(sim.Battles.InReach(contact, Blue).Contains(wide), "(the limit off: her flight 70 nm off joins, so the check above bites)");
        }
        finally
        {
            Battles.OthersFlightsWithin50Nm = true;
        }

        boat.HiddenSub = false;
        List<Mover> real = sim.Battles.InReach(contact, Blue);
        Assert.True(chainsReal && real.Contains(far) && real.Contains(distant) && real.Contains(midway) && sim.Battles.AirfieldsInReach(contact, Blue).Count > 0,
                    "a real boat's contact: the 70 nm ones, the carrier and the field's aircraft join, the far group chained");
    }

    // (Cap the start at the straight line to the route's end when the route turns) His route 20 nm on, then 18 nm
    // straight back (its end 2 nm off him): no boat, lapsed "no room ahead"; the same first leg, then 18 nm at a right angle (its end 27 nm off):
    // the boat, no farther than the end's straight line.
    public static void TheBoatIsNotPlacedOutWhereHisRouteTurnsBack()
    {
        foreach (double turn in new[] { 180.0, 90.0 })
        {
            Scene s = Meet();
            NavGrid nav = s.Sim.Orders.Nav;
            GeoPoint from = s.His.Position;
            double heading = GeoPoint.BearingDeg(from, s.His.Route[0].Point);
            GeoPoint corner = GeoPoint.Offset(from, heading, 20);
            GeoPoint end = new[] { turn, -turn }.Select(t => GeoPoint.Offset(corner, (heading + t + 360) % 360, 18)).First(p => nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
            s.His.Route.Clear();
            s.His.Route.Add(new RoutePoint { Point = corner, IsWaypoint = true });
            s.His.Route.Add(new RoutePoint { Point = end, IsWaypoint = true });
            double straight = GeoPoint.DistanceNm(from, end);
            Step(s);
            TaskForce boat = s.State.TaskForces.FirstOrDefault(t => t.HiddenSub);
            if (straight < HiddenSubs.MinStartNm)
                Assert.True(boat == null && s.State.PendingEngagement == null && s.Record.Why == "no room ahead",
                            $"turned back ({straight:0.0} nm to its end): lapsed ({s.Record.Why}, boat {(boat == null ? "none" : $"{GeoPoint.DistanceNm(from, boat.Position):0.0} nm")})");
            else
                Assert.True(boat != null && GeoPoint.DistanceNm(from, boat.Position) <= straight + 0.05,
                            $"a right angle ({straight:0.0} nm to its end): the boat within it ({s.Record.Why}, {(boat == null ? "none" : $"{GeoPoint.DistanceNm(from, boat.Position):0.0} nm")})");
        }
    }

    // A red surface group of the scene's world, out of port, at the first open water `nm` off `from` (null: none).
    private static TaskForce RedSag(Scene s, GeoPoint from, double nm)
    {
        TaskForce sag = s.State.TaskForces.Where(t => t.SideId == Red && !t.HiddenSub && t.Convoy == null && t.Ships.Count > 0 && !t.Ships.All(h => s.Sim.Catalog.IsSubmarine(h.UnitIni)))
            .OrderBy(t => t.Id).First();
        GeoPoint? at = Enumerable.Range(0, 36).Select(i => GeoPoint.Offset(from, i * 10, nm)).Where(p => s.Sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM))
            .Select(p => (GeoPoint?)p).FirstOrDefault();
        Assert.True(at != null, "(water for the red group)");
        sag.PortId = null;
        sag.LeavingPortUntil = default;
        sag.Position = at.Value;
        return sag;
    }

    // ((Only the boat fights) The boat due while a real red surface group is 20 nm off his group: the step's contact
    // is the ordinary one with that group (Detect first), no boat in it, Avoid offered (it rolls); the boat waits and, the real contact over and
    // the group gone, comes at the next free step with no other enemy in its contact. Placed before Detect, the real group was chained into the
    // boat's contact and Avoid refused against it.
    public static void ARealContactComesBeforeTheHiddenBoat()
    {
        Scene s = Meet();
        TaskForce sag = RedSag(s, s.His.Position, 20);
        // ((1.0.4 contact rings, S3: no Avoid in a contact they opened) The red group on Close, so that his ring is the larger and he may avoid.)
        sag.Ring = ContactRing.Close;
        Step(s);
        Engagement first = s.State.PendingEngagement;
        Assert.True(first != null && first.Contacts.Contains(sag) && first.Contacts.Contains(s.His) && !Battles.HiddenSub(first) && s.State.TaskForces.All(t => !t.HiddenSub),
                    $"the real contact first, no boat in it ({first?.Announcement})");
        Assert.True(s.Ai.Rhythm.HiddenSubDue == s.Record.KeyOf(), $"the boat waits ({s.Record.Why})");
        bool avoided = s.Sim.Battles.Avoid(first);
        Assert.True(avoided || first.AvoidFailed, "Avoid offered against the real group: it rolls");
        s.Sim.Battles.Part(first);
        s.State.PendingEngagement = null;
        s.State.TaskForces.Remove(sag);
        var (contact, boat) = Met(s);
        Assert.True(contact.Contacts.Where(m => m.SideId == Red).All(m => m == boat), "the boat's contact: the boat alone for the enemy");
    }

    // ((Only the boat fights, Battles.Chain) A red surface group 10 nm off his group when the boat's contact is opened: not chained
    // into it (his groups are); the same contact opened with a real boat chains it in.
    public static void TheHiddenBoatsContactChainsNoOtherEnemy()
    {
        Scene s = Meet();
        var (_, boat) = Met(s);
        TaskForce sag = RedSag(s, s.His.Position, 10);
        var movers = new List<Mover>();
        s.State.MoversInto(movers);
        double nm = GeoPoint.DistanceNm(s.His.Position, boat.Position);
        Engagement hidden = s.Sim.Battles.Open(s.His, boat, nm, movers);
        Assert.True(!hidden.Contacts.Contains(sag) && hidden.Contacts.Where(m => m.SideId == Red).All(m => m == boat), "the boat's contact: no other enemy chained in");
        boat.HiddenSub = false;
        Engagement real = s.Sim.Battles.Open(s.His, boat, nm, movers);
        Assert.True(real.Contacts.Contains(sag), "a real boat's contact chains the group in");
    }

    // ((Rule 2: never astern) His route turning 150 deg at a point 0.5 nm ahead: the boat is ahead of the new leg (within the
    // drawn turn of the bearing to the next point), never on the old one.
    public static void TheBoatIsAheadOfASharpTurn()
    {
        Scene s = Meet();
        NavGrid nav = s.Sim.Orders.Nav;
        GeoPoint from = s.His.Position;
        int tried = 0;
        for (int h = 0; h < 360; h += 15)
            foreach (int turn in new[] { 150, -150 })
            {
                GeoPoint corner = GeoPoint.Offset(from, h, 0.5), next = GeoPoint.Offset(corner, (h + turn + 360) % 360, 60);
                if (!nav.IsOpenWater(next, NavGrid.OpenWaterDepthM) || !nav.IsOpenWater(GeoPoint.Offset(from, (h + turn + 360) % 360, 30), NavGrid.OpenWaterDepthM))
                    continue;
                s.His.Route.Clear();
                s.His.Route.Add(new RoutePoint { Point = corner, IsWaypoint = true });
                s.His.Route.Add(new RoutePoint { Point = next, IsWaypoint = true });
                if (!(s.Sim.HiddenSubs.Ahead(s.His, s.Record) is GeoPoint at))
                    continue;
                tried++;
                double leg = GeoPoint.BearingDeg(from, next), old = h, b = GeoPoint.BearingDeg(from, at);
                double Off(double x, double y) => Math.Abs(((x - y) % 360 + 540) % 360 - 180);
                Assert.True(Off(b, leg) <= HiddenSubs.MostOffsetDeg + 0.1 && Off(b, old) > 90, $"ahead of the new leg (bearing {b:0}, new leg {leg:0}, old {old})");
            }
        Assert.True(tried > 0, "(a sharp turn on water)");
    }

    // --- A7: outside the rhythm --------------------------------------------------------------------------------------------------------------

    // (My calls: "not in strength, no Back's quiet when sunk") The boat sunk: red's region gets no Back's quiet, its last battle stays; the same
    // battle with a real boat sets both.
    public static void AHiddenSubmarineSunkGivesNoBacksQuiet()
    {
        foreach (bool hidden in new[] { true, false })
        {
            Scene s = Meet();
            var (contact, boat) = Met(s);
            string region = Rhythm.RegionKey(s.State, contact.Point);
            DateTime lastBattle = s.Ai.Rhythm.LastBattle;
            bool quietBefore = s.Ai.Rhythm.QuietUntil.ContainsKey(region);
            boat.HiddenSub = hidden;
            BattlePlan plan = Resolve(s, contact, sunk: true);
            // (One boat sunk in an hour scores a draw; the side's loss told as a lost battle, as Battles.Apply tells one it lost.)
            Rhythm.AfterBattle(s.State, s.Sim.Catalog, Red, contact.Point, plan, new HashSet<string>(plan.Units.Where(u => u.TaskForce == boat).Select(u => u.Tag)), enemyLost: true);
            bool quiet = s.Ai.Rhythm.QuietUntil.TryGetValue(region, out DateTime until) && until > s.State.Now;
            if (hidden)
                Assert.True(!quietBefore && !quiet && s.Ai.Rhythm.LastBattle == lastBattle, "the surprise boat sunk: no Back's quiet, no last battle");
            else
                Assert.True(quiet && s.Ai.Rhythm.LastBattle == s.State.Now, "a real boat sunk: Back's quiet and its last battle");
        }
    }

    // ((Outside the region's share and the rhythm) The boat wins (two of DESRON 15's three ships sunk, it unharmed): a red surface
    // group 100 nm off on an ordinary chase of DESRON 15 keeps its chase and its course, its job not marked done (Battles.Retreat no longer
    // runs Rhythm.AfterBattleOrders' won branch for it). The same battle won by a real boat ends that chase.
    public static void AHiddenSubmarineWinEndsNoChase()
    {
        foreach (bool hidden in new[] { true, false })
        {
            Scene s = Meet();
            var (contact, boat) = Met(s);
            boat.HiddenSub = hidden;
            TaskForce chaser = s.State.TaskForces.Where(t => t.SideId == Red && !t.HiddenSub && t.Convoy == null && t.Ships.Count > 0 && !t.Ships.All(h => s.Sim.Catalog.IsSubmarine(h.UnitIni)))
                .OrderBy(t => t.Id).First();
            chaser.PortId = null;
            chaser.Position = Enumerable.Range(0, 36).Select(i => GeoPoint.Offset(s.His.Position, i * 10, 100)).First(p => s.Sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
            chaser.LeavingPortUntil = default;
            Assert.True(s.Sim.Orders.SetCourse(chaser, s.His.Position, append: false, enterPort: false) == null && chaser.Route.Count > 0, "(the chaser on its course)");
            s.Ai.Tasks.RemoveAll(t => t.MoverId == chaser.Id);
            var chase = new InterceptTask { Id = s.State.NextId(), MoverId = chaser.Id, TargetId = s.His.Id, Since = s.State.Now, Why = "test" };
            s.Ai.Tasks.Add(chase);
            BattlePlan plan = ContactDefaults.Plan(s.Sim, contact, ContactDefaults.Preset(s.Sim, contact));
            Assert.True(!hidden || plan.Units.All(u => u.TaskForce != chaser), "(the chaser not in the surprise boat's battle)");
            var destroyed = new HashSet<string>(plan.Units.Where(u => u.TaskForce == s.His).Skip(1).Select(u => u.Tag));
            s.Sim.Battles.Apply(plan, destroyed, 1, autoResolved: true);
            BattleReport report = s.State.Reports.Last();
            Assert.True(report.Enemy.Victory && s.State.TaskForces.Contains(s.His) && s.His.Ships.Count > 0, $"(red won, DESRON 15 afloat: {report.Enemy.Victory}, {s.His.Ships.Count})");
            bool kept = s.Ai.Tasks.Contains(chase) && chaser.Route.Count > 0 && !s.Ai.Rhythm.JobDone.ContainsKey(chaser.Id);
            if (hidden)
                Assert.True(kept, $"the surprise boat won: the chase goes on (task {s.Ai.Tasks.Contains(chase)}, route {chaser.Route.Count}, job done {s.Ai.Rhythm.JobDone.ContainsKey(chaser.Id)})");
            else
                Assert.True(!s.Ai.Tasks.Contains(chase), "a real boat won: the chase ends");
        }
    }

    // --- A8: what he could not know ----------------------------------------------------------------------------------------------------------

    // (Under the fog, the boat never seen) The contact's briefing names no class nor group of it: "No enemy group is held by our sensors", no
    // airfields line.
    public static void TheHiddenBoatIsNeverNamed()
    {
        Scene s = Meet();
        var (contact, boat) = Met(s);
        string text = ContactBriefing.Of(s.Sim, contact).Text();
        string shown = s.Sim.Catalog.DisplayName(s.Unit);
        Assert.True(text.Contains("No enemy group is held by our sensors") && !text.Contains(shown) && !text.Contains(boat.Name) && !text.Contains("may join (enemy airfield"),
                    $"never named: {text}");
    }

    // --- A9: saves -----------------------------------------------------------------------------------------------------------------------

    // (Common: "new state reads as empty from an older save") A save from before P5 (no records, no marker, no boat's group, no flag) loads
    // empty and red plans on.
    public static void AHiddenSubmarineSaveFromBeforeLoadsAndPlaysOn()
    {
        Scene s = Meet();
        CampaignSim sim = s.Sim;
        JObject json = JObject.Parse(CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id }));
        foreach (string field in new[] { "HiddenSubs", "HiddenSubDue", "HiddenSubGroup", "HiddenSub" })
            foreach (JProperty p in json.Descendants().OfType<JProperty>().Where(p => p.Name == field).ToList())
                p.Remove();
        CampaignState older = CampaignSave.Read(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out string refused);
        Assert.True(older != null && refused == null, $"(the older save loaded: {refused})");
        RhythmState r = older.AiSides[Red].Rhythm;
        Assert.True(r.HiddenSubs.Count == 0 && r.HiddenSubDue == null && r.HiddenSubGroup == 0 && older.TaskForces.All(t => !t.HiddenSub), "a save from before: empty");
        var again = new CampaignSim(older, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        older.Now = older.Now.AddMinutes(30);
        again.AI.Memory(Red).NextPlan = older.Now;
        again.AI.Update();
        Assert.True(again.AI.Memory(Red).Rhythm.Through == older.Now, "and red plans on");
    }

    // (A9) Saved with the boat due, loaded: the same boat met at the same step. Saved with its contact pending, loaded: the contact and the
    // boat there, no Avoid; applied, nothing of it left.
    public static void AHiddenSubmarineContactCrossesASave()
    {
        Scene s = Meet();
        CampaignSim sim = s.Sim;
        CampaignState Load(CampaignState state)
        {
            CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.id }), state.Definition, out _, out string refused);
            Assert.True(loaded != null && refused == null, $"(loaded: {refused})");
            return loaded;
        }
        CampaignState due = Load(sim.State);
        Assert.True(due.AiSides[Red].Rhythm.HiddenSubDue == s.Record.KeyOf() && due.AiSides[Red].Rhythm.HiddenSubs.Single().Classes.SequenceEqual(s.Record.Classes), "the decision crosses the save");
        var (contact, boat) = Met(s);
        var dueSim = new CampaignSim(due, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        dueSim.Weather.Sample = (p, utc) => default;
        dueSim.Advance(due.Now.AddMinutes(1));
        TaskForce twin = due.TaskForces.FirstOrDefault(t => t.HiddenSub);
        Assert.True(due.PendingEngagement != null && twin != null && twin.Ships[0].UnitIni == boat.Ships[0].UnitIni
                    && GeoPoint.DistanceNm(twin.Position, boat.Position) < 0.01, "loaded before it was due: the same boat at the same place");

        CampaignState pending = Load(sim.State);
        Engagement loaded = pending.PendingEngagement;
        TaskForce kept = pending.TaskForces.FirstOrDefault(t => t.HiddenSub);
        Assert.True(loaded != null && kept != null && loaded.Contacts.Contains(kept) && pending.AiSides[Red].Rhythm.HiddenSubGroup == kept.Id, "the contact and the boat cross the save");
        var after = new CampaignSim(pending, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        after.Weather.Sample = (p, utc) => default;
        Assert.True(Battles.HiddenSub(loaded) && !after.Battles.Avoid(loaded), "no Avoid after the load");
        BattlePlan plan = ContactDefaults.Plan(after, loaded, ContactDefaults.Preset(after, loaded));
        after.Battles.Apply(plan, new HashSet<string>(), 1, autoResolved: true);
        Assert.True(pending.TaskForces.All(t => !t.HiddenSub) && pending.AiSides[Red].Rhythm.HiddenSubGroup == 0, "applied: nothing of it left");
    }
}

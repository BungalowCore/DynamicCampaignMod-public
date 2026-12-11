using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P7, packages A0 and A, warnings and intelligence, rule 4: by difficulty, but always when
// close) The game master's landings by P6's saved roll: WARNED, one "landing warning" when its force is made ready
// (4 h before it sails), graded by the existing tables, and the Admiralty's offer with it and following it; UNWARNED, nothing at all until it is
// within 12 hours of its target, when "landing imminent" always comes, naming the right place; a feint reads exactly as a landing; no
// intentions report while a landing is hidden; the cable tap obeys the roll; the openings' and older saves' landings keep their three stages.
internal static class LandingWarningTests
{
    private const string Blue = "blue", Red = "red";
    private const double Far = 900, Close = 200, Knots = 15;
    private static readonly GeoPoint Hakata = new GeoPoint(33.65, 130.33);

    private sealed class W
    {
        public CampaignSim Sim;
        public SideAiState Red;
        public TaskForce Force;
        public EnemyLanding Record;
        public InvasionTask Task;
        public BaseDefinition Target, Port;
        public CampaignState State => Sim.State;
    }

    // Red's flotilla made ready now in its naval base nearest Sasebo as a game master landing (a big one, or a distraction of `kind`) on Sasebo
    // (`beach`: on Hakata Bay, listed in the campaign's enemyLandings), sailing in 4 h, its roll `warned`; under the fog, the Admiralty free to
    // offer at once (AdmiraltyTests.Threatened). `key`: its record's key given.
    private static W Made(bool warned, string kind = EnemyLanding.Big, bool beach = false, string key = null)
    {
        var (sim, force) = AdmiraltyTests.Threatened(edit: c => c.enemyLandings.Add(new EnemyLandingDefinition
        {
            side = Red, name = "Hakata Bay", beach = new EnemyBeachDefinition { name = "Hakata Bay", region = "kyushu", lat = Hakata.Lat, lon = Hakata.Lon }, from = new List<string> { "vladivostok" },
        }));
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory(Red);
        BaseDefinition target = state.Definition.Base("sasebo");
        BaseDefinition port = state.Definition.bases.Where(b => state.OwnerOf(b.id) == Red && b.kind == BaseKind.NavalBase)
            .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), state.Position(target))).First();
        EnemyLanding record;
        if (kind == EnemyLanding.Big)
            record = EnemyLandings.Decide(state, red, target, warned);
        else
        {
            record = new EnemyLanding { Key = $"{Red}:distraction:{red.Distractions.Count + 1}", Kind = kind, TargetId = target.id, Warned = warned, DecidedAt = state.Now };
            red.Distractions.Add(record);
        }
        if (key != null)
            record.Key = key;
        if (beach)
        {
            record.TargetId = null;
            record.CellId = "test-cell";
            record.BeachPoint = Hakata;
        }
        record.GroupId = force.Id;
        record.PortId = port.id;
        record.CreateAt = state.Now;
        record.SailAt = state.Now.AddHours(4);
        force.PortId = port.id;
        force.Position = state.Position(port);
        force.Route.Clear();
        var task = new InvasionTask
        {
            Id = state.NextId(), MoverId = force.Id, Since = state.Now, NotBefore = record.SailAt, EnemyLandingKey = record.Key, Feint = kind == EnemyLanding.Feint,
            BaseId = beach ? null : target.id, Beach = beach ? Hakata : (GeoPoint?)null, CellId = beach ? "test-cell" : null,
        };
        red.Tasks.Add(task);
        state.IntelReports ??= new ReportBook();
        return new W { Sim = sim, Red = red, Force = force, Record = record, Task = task, Target = target, Port = port };
    }

    // The next report hour's look (the clock as it stands).
    private static void Look(W w)
    {
        w.State.IntelReports.NextTick = default;
        w.Sim.GradedReports.Update();
    }

    // The force at sea `nm` from its target (west of it, at 15 kn: 45 nm an hour on the map), past its sailing time.
    private static void Sail(W w, double nm)
    {
        w.Force.PortId = null;
        w.Force.Position = GeoPoint.Offset(w.Task.Beach ?? w.State.Position(w.Target), 250, nm);
        w.Force.Route.Clear();
        w.Force.SpeedKnots = Knots;
        if (w.State.Now < w.Task.NotBefore)
            w.State.Now = w.Task.NotBefore;
    }

    // The Admiralty's watch now (its 10-minute pace let go).
    private static void Watch(W w)
    {
        w.State.NextIntelWatch = default;
        w.Sim.Admiralty.Update(0);
    }

    private static List<IntelReport> Reports(W w) => w.State.IntelReports.Of(Blue).Reports.ToList();

    private static List<IntelReport> Warnings(W w) => Reports(w).Where(r => r.Warning == WarningKind.Landing).ToList();

    private static string All(W w) => string.Join(" | ", Reports(w).Select(r => $"{r.Grade} {r.Kind} {r.Warning} s{r.LandingStage}: {r.Text}"));

    private static List<AdmiraltyOrder> Defends(W w) => w.State.AdmiraltyOrders.Where(o => o.SideId == Blue && o.Kind == OrderKind.DefendBase).ToList();

    // Another game: its own draws, the book and the Admiralty's memory fresh.
    private static void Reseed(W w, int seed)
    {
        w.State.GroupSeed = seed;
        w.State.IntelReports = new ReportBook();
        w.State.Feed.Clear();
    }

    // --- A0, the short voyages ---------------------------------------------------------------------------------------------------------------

    // (A0) Over every enemy landing entry (and each landing or feint distraction) of the four campaigns and each of its starting ports: the
    // voyage at a landing's map speed (15 kn x MapScale.ShipFactor 3, 45 nm an hour; the straight line, the least it can be), the hours from its
    // sailing to the 12-hour line, and what a warned and an unwarned landing get: warned, the warning 4 h before it sails (its voyage + 4 h ahead),
    // unwarned, "landing imminent" when it is 12 h out or, on a shorter voyage, as it sails. A warned one is always at least 4 h ahead; the short
    // ones (voyage under 12 h: the unwarned get less than 12 h) are printed for the main session.
    public static void TheShortVoyagesAreListed()
    {
        double speed = IntelReports.LandingKnots * Movement.ShipMapFactor;
        int rows = 0;
        var shorts = new List<string>();
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            CampaignDefinition def = CampaignDefinition.Load(TestPaths.Campaign(id));
            var entries = def.enemyLandings.Select(e => (Kind: e.opening ? "opening retry" : "landing", e.side, e.name, e.target, e.beach, e.from))
                .Concat(def.enemyDistractions.Where(e => e.kind == EnemyDistractionDefinition.Landing || e.kind == EnemyDistractionDefinition.Feint)
                    .Select(e => (Kind: e.kind, e.side, e.name, e.target, e.beach, e.from))).ToList();
            Assert.True(entries.Count > 0, $"{id}: landing entries");
            Console.WriteLine($"    {id}:");
            foreach (var e in entries)
            {
                GeoPoint? goal = e.beach != null ? new GeoPoint(e.beach.lat, e.beach.lon) : def.Base(e.target) is BaseDefinition t ? new GeoPoint(t.lat, t.lon) : (GeoPoint?)null;
                Assert.True(goal != null, $"{id} {e.name}: a target or a beach");
                foreach (string from in e.from)
                {
                    BaseDefinition port = def.Base(from);
                    Assert.True(port != null, $"{id} {e.name}: its port {from} exists");
                    double nm = GeoPoint.DistanceNm(new GeoPoint(port.lat, port.lon), goal.Value), voyage = nm / speed;
                    double toLine = Math.Max(0, voyage - IntelReports.ImminentHours), warnedLead = voyage + 4, unwarnedLead = Math.Min(IntelReports.ImminentHours, voyage);
                    Assert.True(warnedLead - unwarnedLead >= 4 - 1e-9, $"{id} {e.name} from {from}: a warned landing at least 4 h ahead");
                    string line = $"{e.Kind,-13} {e.name,-22} from {port.name,-18} {nm,6:0} nm  voyage {voyage,5:0.0} h  to the 12 h line {toLine,5:0.0} h  warned {warnedLead,5:0.0} h ahead  unwarned {unwarnedLead,4:0.0} h";
                    Console.WriteLine($"      {line}{(voyage < IntelReports.ImminentHours ? "  SHORT" : "")}");
                    if (voyage < IntelReports.ImminentHours)
                        shorts.Add($"{id}: {e.name} from {port.name} ({voyage:0.0} h)");
                    rows++;
                }
            }
        }
        Console.WriteLine($"    {rows} voyages, {shorts.Count} short (under 12 h: unwarned get less than 12 h): {string.Join("; ", shorts)}");
        Assert.True(rows > 0, "voyages measured");
    }

    // --- A, warned --------------------------------------------------------------------------------------------------------------------------

    // (A warned landing is reported when its force is made ready, 4 hours before it sails) Warned: one landing warning at
    // the first report hour the force exists, in port, marked a warning, an alert; nothing more while it sails and is far out; then "landing
    // imminent" within 12 h, naming the right port.
    public static void AWarnedLandingIsReportedWhenItIsMadeReady()
    {
        W w = Made(warned: true);
        Look(w);
        List<IntelReport> warned = Warnings(w);
        Assert.True(warned.Count == 1 && warned[0].LandingStage == 2 && warned[0].LandingKey == w.Record.Key && warned[0].At == w.State.Now, All(w));
        Assert.True(warned[0].Text.Contains("landing warning"), warned[0].Text);
        SideMessage told = w.State.Feed.Single(m => m.IntelReport == warned[0].Id);
        Assert.True(told.Level == MessageLevel.Alert && told.IntelWarning && told.Kind == MessageKind.Landing, $"an alert: {told.Text} ({told.Level})");
        Look(w);
        Sail(w, Far);
        Look(w);
        Assert.True(Warnings(w).Count == 1, $"once, nothing more while far out: {All(w)}");
        Sail(w, Close);
        Look(w);
        IntelReport imminent = Warnings(w).SingleOrDefault(r => r.LandingStage == 3);
        Assert.True(imminent != null && imminent.BaseId == w.Target.id && !imminent.Wrong && imminent.Text.Contains("landing imminent"), All(w));
    }

    // --- A, unwarned --------------------------------------------------------------------------------------------------------------------------

    // (Unwarned: nothing until it is within 12 hours of his port) Nothing at all, in port and far out at sea, for two days of report
    // hours: no warning, no landing stage, no intentions report, no line of "landing", no Admiralty offer; within 12 h "landing imminent", the right
    // port, an alert, and the Admiralty's offer for that port with it.
    public static void AnUnwarnedLandingIsSilentUntilTwelveHoursOut()
    {
        W w = Made(warned: false);
        Assert.True(w.Sim.GradedReports.HiddenLanding(Blue, Red), "hidden");
        for (int hour = 0; hour < 48; hour++)
        {
            if (hour == 6)
                Sail(w, Far);
            Look(w);
            Watch(w);
            w.State.Now = w.State.Now.AddHours(1);
        }
        Assert.True(Reports(w).All(r => r.Warning == WarningKind.None && r.LandingStage == 0 && r.Kind != ReportKind.Intention), All(w));
        Assert.True(!w.State.Feed.Any(m => m.SideId == Blue && m.Text.IndexOf("landing", StringComparison.OrdinalIgnoreCase) >= 0),
                    string.Join(" | ", w.State.Feed.Where(m => m.Text.IndexOf("landing", StringComparison.OrdinalIgnoreCase) >= 0).Select(m => m.Text)));
        Assert.True(Defends(w).Count == 0 && !w.State.Operations.Any(o => o.Template == OperationTemplate.CounterLanding), "no offer before the warning");
        Sail(w, Close);
        Look(w);
        IntelReport imminent = Warnings(w).SingleOrDefault();
        Assert.True(imminent != null && imminent.LandingStage == 3 && imminent.BaseId == w.Target.id, All(w));
        Assert.True(w.State.Feed.Single(m => m.IntelReport == imminent.Id).Level == MessageLevel.Alert, "an alert");
        Assert.True(!w.Sim.GradedReports.HiddenLanding(Blue, Red), "no longer hidden");
        Watch(w);
        Assert.True(Defends(w).Any(o => o.BaseId == w.Target.id), $"the offer with it: {string.Join(", ", Defends(w).Select(o => o.Title))}");
    }

    // (My call: "landing imminent" always names the right port) Over 200 games, warned or not, the imminent report always comes, never wrong,
    // always on the right port, always an alert; some vague by the existing table.
    public static void TheImminentReportAlwaysComes()
    {
        W w = Made(warned: false);
        Sail(w, Close);
        int vague = 0;
        for (int seed = 1; seed <= 200; seed++)
        {
            Reseed(w, seed);
            w.Record.Warned = seed % 2 == 0;
            Look(w);
            List<IntelReport> warned = Warnings(w);
            Assert.True(warned.Count == 1 && warned[0].LandingStage == 3 && !warned[0].Wrong && warned[0].BaseId == w.Target.id, $"seed {seed}: {All(w)}");
            Assert.True(w.State.Feed.Single(m => m.IntelReport == warned[0].Id) is SideMessage m && m.Level == MessageLevel.Alert && m.IntelWarning, $"seed {seed}: an alert");
            vague += warned[0].Vague ? 1 : 0;
        }
        Console.WriteLine($"    200 imminent reports, {vague} vague");
        Assert.True(vague > 0, "vague by the existing table");
    }

    // --- A, feints, distractions, beaches ----------------------------------------------------------------------------------------------------

    // (A feint reads exactly like a real landing) The same record key as a big landing, as a feint (its task marked a feint) and as
    // a distraction's small landing: over 60 games, warned and unwarned, the same reports at the same hours, word for word and grade for grade.
    public static void AFeintIsWarnedExactlyAsALanding()
    {
        string Run(string kind, int seed, bool warned)
        {
            W w = Made(warned, kind, key: "red:any:1");
            w.State.GroupSeed = seed;
            Look(w);
            Sail(w, Far);
            Look(w);
            Sail(w, Close);
            Look(w);
            return string.Join(" | ", Warnings(w).Select(r => $"{r.At:HHmm} {r.Grade} s{r.LandingStage} {r.BaseId} {r.Notice} {r.AreaNm} {r.Text}"));
        }
        int compared = 0;
        for (int seed = 1; seed <= 12; seed++)
            foreach (bool warned in new[] { true, false })
            {
                string landing = Run(EnemyLanding.Big, seed, warned), feint = Run(EnemyLanding.Feint, seed, warned), small = Run(EnemyLanding.SmallLanding, seed, warned);
                Assert.True(landing.Length > 0 && landing == feint && landing == small, $"seed {seed}, warned {warned}:\n landing {landing}\n feint {feint}\n small {small}");
                compared++;
            }
        Console.WriteLine($"    {compared} games compared");
    }

    // (My call: "a lane or depot offensive and a fleet demonstration are not warned") Their groups at sea near his port, warned rolled: no warning,
    // no landing report, never hidden (intentions reports go on).
    public static void ADemonstrationAndAnOffensiveAreNeverWarned()
    {
        W w = Made(warned: true);
        w.Red.Tasks.Remove(w.Task);
        w.Red.Distractions.Add(new EnemyLanding { Key = "red:distraction:8", Kind = EnemyLanding.Demonstration, Warned = true, GroupId = w.Force.Id, CreateAt = w.State.Now, Point = w.State.Position(w.Target) });
        w.Red.Distractions.Add(new EnemyLanding { Key = "red:distraction:9", Kind = EnemyLanding.Offensive, Warned = true, GroupId = w.Force.Id, CreateAt = w.State.Now, Point = w.State.Position(w.Target) });
        w.Red.Landings.Clear();
        Sail(w, Close);
        for (int hour = 0; hour < 12; hour++)
        {
            Look(w);
            w.State.Now = w.State.Now.AddHours(1);
        }
        Assert.True(Warnings(w).Count == 0 && Reports(w).All(r => r.LandingStage == 0 || r.Kind == ReportKind.Intention && r.Warning == WarningKind.None), All(w));
        Assert.True(!w.Sim.GradedReports.HiddenLanding(Blue, Red), "nothing hidden");
        Assert.True(w.Sim.GradedReports.Make(Blue, Red, new Random(5), "SIGINT", kind: ReportKind.Intention) != null, "intentions reports go on");
    }

    // (A2) A beach landing: warned by the beach's listed name ("Hakata Bay"), its circle at the beach, no base; "landing imminent" too, always
    // naming it.
    public static void ABeachLandingIsWarnedByTheBeachsName()
    {
        W w = Made(warned: true, beach: true);
        int right = 0;
        for (int seed = 1; seed <= 40; seed++)
        {
            Reseed(w, seed);
            if (w.Force.PortId == null)
            {
                w.Force.PortId = w.Port.id;
                w.Force.Position = w.State.Position(w.Port);
            }
            Look(w);
            IntelReport ready = Warnings(w).Single();
            if (!ready.Wrong)
            {
                right++;
                Assert.True(ready.Place == "Hakata Bay" && ready.BaseId == null && ready.Area is GeoPoint at && GeoPoint.DistanceNm(at, Hakata) < 1 && ready.AreaNm > 0
                            && ready.Text.Contains("Hakata Bay"), $"seed {seed}: {ready.Place}, {ready.Text}");
                // (("a landing on the coast south of Den Helder") A beach: "on", never "against".)
                Assert.True(ready.Vague || ready.Text.Contains("a landing on Hakata Bay") && !ready.Text.Contains("against"), ready.Text);
                SideMessage told = w.State.Feed.Single(m => m.IntelReport == ready.Id);
                Assert.True(told.Text.StartsWith($"Landing warning, {ready.Grade}: ") && told.Text.Contains("Hakata Bay"), told.Text);
            }
            Sail(w, 20);
            Look(w);
            IntelReport imminent = Warnings(w).Single(r => r.LandingStage == 3);
            Assert.True(imminent.Place == "Hakata Bay" && imminent.BaseId == null && imminent.Text.Contains("Hakata Bay"), $"seed {seed}: {imminent.Text}");
        }
        Assert.True(right > 20, $"{right} of 40 named it");
    }

    // (A2: "a beach is named wrongly as often as a port") The same landing on Sasebo and on Hakata Bay over 300 games: wrong exactly as often (the
    // same grade draws); a wrong one never names the true place; wrong places may be bases or listed beaches.
    public static void ABeachIsNamedWronglyAsOftenAsAPort()
    {
        W port = Made(warned: true), beach = Made(warned: true, beach: true);
        int wrongPort = 0, wrongBeach = 0;
        for (int seed = 1; seed <= 300; seed++)
        {
            foreach (W w in new[] { port, beach })
            {
                Reseed(w, seed);
                Look(w);
            }
            IntelReport p = Warnings(port).Single(), b = Warnings(beach).Single();
            Assert.True(p.Wrong == b.Wrong && p.Grade == b.Grade, $"seed {seed}: the same draws ({p.Grade} {p.Wrong}, {b.Grade} {b.Wrong})");
            if (p.Wrong)
            {
                wrongPort++;
                Assert.True(p.BaseId != port.Target.id, $"a wrong port report names another place: {p.Text}");
            }
            if (b.Wrong)
            {
                wrongBeach++;
                Assert.True(b.Place != "Hakata Bay", $"a wrong beach report names another place: {b.Text}");
            }
        }
        Console.WriteLine($"    300 warnings: port wrong {wrongPort}, beach wrong {wrongBeach}");
        Assert.True(wrongPort == wrongBeach && wrongPort > 10 && wrongPort < 150, $"{wrongPort}, {wrongBeach}");
    }

    // (P7: unwarned, nothing until it is within 12 hours) A wrong warning of a landing never names the target of a
    // hidden distraction (a small landing made in port, unwarned, unreported) over 300 games; once that distraction is reported, a wrong warning
    // may name it (the existing feint share).
    public static void AWrongWarningNeverNamesAHiddenDistraction()
    {
        W w = Made(warned: true);
        // (A base of his within FarNm of Sasebo: the ordinary wrong pick takes far places only, so only the feint share could name it.)
        BaseDefinition other = w.State.Definition.bases.Where(b => w.State.OwnerOf(b.id) == Blue && b.id != w.Target.id && Invasions.Landable(b))
            .OrderBy(b => GeoPoint.DistanceNm(w.State.Position(b), w.State.Position(w.Target))).First();
        Assert.True(GeoPoint.DistanceNm(w.State.Position(other), w.State.Position(w.Target)) < IntelReports.FarNm, $"({other.name} near Sasebo)");
        var hidden = new EnemyLanding
        {
            Key = $"{Red}:distraction:{w.Red.Distractions.Count + 1}", Kind = EnemyLanding.SmallLanding, TargetId = other.id, Warned = false, DecidedAt = w.State.Now,
            GroupId = w.Force.Id + 1000, PortId = w.Port.id, CreateAt = w.State.Now, SailAt = w.State.Now.AddHours(4),
        };
        w.Red.Distractions.Add(hidden);
        int Named(bool reported)
        {
            int named = 0, wrong = 0;
            for (int seed = 1; seed <= 300; seed++)
            {
                Reseed(w, seed);
                if (reported)
                    w.State.IntelReports.Of(Blue).LandingsWeighed[$"landing/{hidden.Key}/imminent"] = w.State.Now;
                Look(w);
                IntelReport ready = Warnings(w).Single(r => r.LandingKey == w.Record.Key);
                wrong += ready.Wrong ? 1 : 0;
                named += ready.Wrong && ready.BaseId == other.id ? 1 : 0;
            }
            Console.WriteLine($"    {(reported ? "reported" : "hidden")} distraction on {other.name}: {wrong} wrong warnings, {named} name it");
            Assert.True(wrong > 10, $"{wrong} wrong warnings");
            return named;
        }
        Assert.True(Named(reported: false) == 0, "a hidden distraction's target named");
        Assert.True(Named(reported: true) > 0, "a reported distraction's target may be named");
    }

    // --- A3, intentions -------------------------------------------------------------------------------------------------------------------

    // (A3 (b), my call "while a landing is hidden no intentions report is drawn about it at all") Hidden: 3,000 hourly reports and the cable tap's
    // daily report for two days: no intentions report (another kind instead, never "no signs"); asked for one, none. Once imminent, they come again.
    public static void NoIntentionReportWhileALandingIsHidden()
    {
        W w = Made(warned: false);
        var kinds = new int[4];
        for (int i = 0; i < 3000; i++)
            if (w.Sim.GradedReports.Make(Blue, Red, new Random(i), "SIGINT") is IntelReport r)
                kinds[(int)r.Kind]++;
        Assert.True(kinds[(int)ReportKind.Intention] == 0 && kinds.Sum() > 2500, $"no intentions report ({string.Join(", ", kinds)})");
        Assert.True(w.Sim.GradedReports.Make(Blue, Red, new Random(1), "HUMINT", kind: ReportKind.Intention) == null, "none when asked");
        w.State.CableTap.LiveUntil = w.State.Now.AddDays(7);
        w.State.CableTap.NextReport = default;
        w.State.IntelReports = new ReportBook();
        for (int hour = 0; hour < 48; hour++)
        {
            Look(w);
            w.State.Now = w.State.Now.AddHours(1);
        }
        Assert.True(Reports(w).Count(r => r.Source == IntelReports.TapSource) >= 2, $"the tap's daily reports: {All(w)}");
        Assert.True(Reports(w).All(r => r.Kind != ReportKind.Intention && r.Warning == WarningKind.None), All(w));
        Sail(w, Close);
        Look(w);
        Assert.True(Warnings(w).Count == 1, All(w));
        Assert.True(w.Sim.GradedReports.Make(Blue, Red, new Random(1), "HUMINT", kind: ReportKind.Intention) != null, "intentions again once it is told");
    }

    // (P7) A landing on a port he no longer holds is never reported to him, so it hides nothing: intentions reports go on.
    public static void ALandingOnAPortNotHisHidesNothing()
    {
        W w = Made(warned: false);
        Assert.True(w.Sim.GradedReports.HiddenLanding(Blue, Red), "(hidden while Sasebo is his)");
        w.State.SetOwner(w.Target.id, Red);
        Assert.True(!w.Sim.GradedReports.HiddenLanding(Blue, Red), "not hidden once the port is not his");
        Assert.True(w.Sim.GradedReports.Make(Blue, Red, new Random(5), "SIGINT", kind: ReportKind.Intention) != null, "intentions reports go on");
    }

    // (P7: warned → the report when it sails) A warned landing whose report rolls wrong with no wrong place to
    // name (no other landable place of his, no listed beach, no feint) gets a right report instead, never none: over 100 games, always one
    // warning, on Sasebo, none wrong.
    public static void AWarnedLandingIsWarnedWhenNoWrongPlaceExists()
    {
        W w = Made(warned: true);
        foreach (BaseDefinition b in w.State.Definition.bases.Where(b => w.State.OwnerOf(b.id) == Blue && b.id != w.Target.id && Invasions.Landable(b)).ToList())
            w.State.SetOwner(b.id, Red);
        w.State.Definition.enemyLandings.RemoveAll(e => e.beach != null);
        w.State.Definition.enemyDistractions?.RemoveAll(e => e.beach != null);
        for (int seed = 1; seed <= 100; seed++)
        {
            Reseed(w, seed);
            Look(w);
            List<IntelReport> warned = Warnings(w);
            Assert.True(warned.Count == 1 && !warned[0].Wrong && (warned[0].BaseId == w.Target.id), $"seed {seed}: one right warning: {All(w)}");
        }
    }

    // (P7, a TEST save from between P6 and P7) A keyed landing P6 already weighed through the old stages (task/{id}/sailed) is
    // not warned again under the new keys and is not hidden again; its imminent report still comes when it is close.
    public static void AnOldStageKeyCountsAsWeighed()
    {
        foreach (bool warned in new[] { true, false })
        {
            W w = Made(warned);
            w.State.IntelReports.Of(Blue).LandingsWeighed[$"task/{w.Task.Id}/sailed"] = w.State.Now.AddHours(-1);
            Assert.True(!w.Sim.GradedReports.HiddenLanding(Blue, Red), $"warned {warned}: not hidden again");
            Look(w);
            Sail(w, Far);
            Look(w);
            Assert.True(Warnings(w).Count == 0, $"warned {warned}: not warned twice: {All(w)}");
            Sail(w, Close);
            Look(w);
            Assert.True(Warnings(w).Count == 1 && Warnings(w)[0].LandingStage == 3, $"warned {warned}: the imminent report still: {All(w)}");
        }
    }

    // (A3 (c)) No intentions report, a D-F guess or a real plan's, warned landing reported or an old landing under way, ever uses the warnings'
    // stage words: only the graded warning system says "landing watch", "landing warning" or "landing imminent".
    public static void NoGuessUsesTheWarningWords()
    {
        string[] words = { "landing watch", "landing warning", "landing imminent" };
        void Check(CampaignSim sim, string what, bool plan = true)
        {
            int landings = 0;
            for (int i = 0; i < 2000; i++)
                if (sim.GradedReports.Make(Blue, Red, new Random(77000 + i), "HUMINT", kind: ReportKind.Intention, grade: (3 + i % 3, 4 + i % 3)) is IntelReport r)
                {
                    Assert.True(!words.Any(r.Text.Contains), $"{what}: {r.Text}");
                    landings += r.Text.Contains("landing") ? 1 : 0;
                }
            Assert.True(!plan || landings > 0, $"{what}: some intentions reports of a landing");
        }
        W none = Made(warned: true);
        none.Red.Tasks.Clear();
        Check(none.Sim, "no plan (guesses)", plan: false);
        W reported = Made(warned: true);
        Look(reported);
        Assert.True(Warnings(reported).Count == 1, "the warning made");
        Check(reported.Sim, "a warned landing reported");
        W old = Made(warned: true);
        old.Task.EnemyLandingKey = null;
        old.Red.Landings.Clear();
        Sail(old, Far);
        Check(old.Sim, "an old landing under way");
    }

    // (A6) Ordinary reports may see the force as ships, never as a landing: its group-at-sea and port reports while hidden never say "landing".
    public static void OrdinaryReportsNeverSayLanding()
    {
        W w = Made(warned: false);
        w.Force.InPortSince = w.State.Now;
        int seen = 0;
        foreach (bool atSea in new[] { false, true })
        {
            if (atSea)
            {
                Sail(w, Far);
                w.Force.SailedFrom = w.Port.id;
                w.Force.SailedAt = w.State.Now;
            }
            for (int i = 0; i < 1500; i++)
                foreach (ReportKind kind in new[] { ReportKind.GroupAtSea, ReportKind.BaseActivity })
                    if (w.Sim.GradedReports.Make(Blue, Red, new Random(5000 + i), "SIGINT", kind: kind) is IntelReport r)
                    {
                        Assert.True(r.Text.IndexOf("landing", StringComparison.OrdinalIgnoreCase) < 0 && r.Warning == WarningKind.None, r.Text);
                        seen += r.MoverId == w.Force.Id || r.BaseId == w.Port.id ? 1 : 0;
                    }
        }
        Assert.True(seen > 0, "the force seen as ships");
    }

    // --- A4, the Admiralty --------------------------------------------------------------------------------------------------------------------

    // (A4: the Admiralty's order follows the report, a wrong port included, and never comes before the warning) Watched
    // before the report hour: no offer; with the warning: the offer for the port the report names, every game, a wrong one included.
    public static void TheAdmiraltysLandingOfferFollowsTheWarning()
    {
        int wrongs = 0;
        for (int seed = 1; seed <= 60 && wrongs < 3; seed++)
        {
            W w = Made(warned: true);
            w.State.GroupSeed = seed;
            Watch(w);
            Assert.True(Defends(w).Count == 0 && w.State.Operations.All(o => o.Template != OperationTemplate.CounterLanding), $"seed {seed}: nothing before the warning");
            Look(w);
            IntelReport ready = Warnings(w).Single();
            Watch(w);
            string named = ready.BaseId ?? IntelWarnings.NearestPortOfHis(w.State, ready.Area.Value).id;
            List<AdmiraltyOrder> defends = Defends(w);
            Assert.True(defends.Count >= 1 && defends.All(o => o.BaseId == named) && defends.Any(o => o.IntelReport == ready.Text),
                        $"seed {seed}: the offer follows the report ({ready.Wrong}, {ready.Text}): {string.Join(", ", defends.Select(o => $"{o.Title} [{o.IntelReport}]"))}");
            wrongs += ready.Wrong ? 1 : 0;
        }
        Assert.True(wrongs > 0, "a wrong report's offer seen");
    }

    // (A4) Unwarned and hidden: his own fresh contact on the force brings the offer for its true port (our sensors alone).
    // ((P7) A contact on the force still lying in its port brings nothing: ships in port never tell where a hidden landing goes.)
    public static void TheAdmiraltyOffersOnHisOwnContact()
    {
        W w = Made(warned: false);
        Contact InPort() => new Contact
        {
            MoverId = w.Force.Id, SideId = Red, Kind = ContactKind.Surface, Position = w.Force.Position, LastSeen = w.State.Now, FixTime = w.State.Now, Count = w.Force.Ships.Count,
        };
        w.State.IntelOf(Blue).Contacts[w.Force.Id] = InPort();
        Watch(w);
        Assert.True(Defends(w).Count == 0, $"seen in port: nothing ({string.Join(", ", Defends(w).Select(o => o.Title))})");
        w.State.IntelOf(Blue).Contacts.Remove(w.Force.Id);
        Sail(w, Far);
        Watch(w);
        Assert.True(Defends(w).Count == 0, "unseen: nothing");
        w.State.IntelOf(Blue).Contacts[w.Force.Id] = new Contact
        {
            MoverId = w.Force.Id, SideId = Red, Kind = ContactKind.Surface, Position = w.Force.Position, LastSeen = w.State.Now, FixTime = w.State.Now, Count = w.Force.Ships.Count,
        };
        Watch(w);
        AdmiraltyOrder order = Defends(w).FirstOrDefault();
        Assert.True(order != null && order.BaseId == w.Target.id && order.IntelSource == "our sensors", $"{order?.Title} ({order?.IntelSource})");
        Assert.True(Warnings(w).Count == 0, "no warning for it");
    }

    // (A4: "a beach gets 'Defend <nearest port>'") A warned beach landing's offer is for his port nearest the beach the report names.
    public static void ABeachLandingGetsADefendOffer()
    {
        for (int seed = 1; seed <= 20; seed++)
        {
            W w = Made(warned: true, beach: true);
            w.State.GroupSeed = seed;
            Look(w);
            IntelReport ready = Warnings(w).Single();
            if (ready.Wrong)
                continue;
            Watch(w);
            BaseDefinition nearest = IntelWarnings.NearestPortOfHis(w.State, Hakata);
            // (Offered as the counter-landing operation, its first phase "stop the landing at <port>", or the lone "Defend <port>".)
            Assert.True(Defends(w).Count > 0 && Defends(w).All(o => o.BaseId == nearest.id) && Defends(w).Any(o => o.Title.EndsWith(nearest.name)),
                        $"{nearest.name}: {string.Join(", ", Defends(w).Select(o => $"{o.Title} ({o.BaseId})"))}");
            return;
        }
        Assert.True(false, "a right beach report in 20 games");
    }

    // --- A5, the cable tap ----------------------------------------------------------------------------------------------------------------------

    // (A5) The tap obeys the roll: an unwarned landing stays unheard of until 12 h out, then A1 "imminent"; a warned one's warning is A1; a warning
    // made before the tap went live is told again at A1 once it is.
    public static void TheTapObeysTheRoll()
    {
        W unwarned = Made(warned: false);
        unwarned.State.CableTap.LiveUntil = unwarned.State.Now.AddDays(7);
        Look(unwarned);
        Sail(unwarned, Far);
        Look(unwarned);
        Assert.True(Warnings(unwarned).Count == 0 && Reports(unwarned).All(r => r.Kind != ReportKind.Intention), $"unheard of: {All(unwarned)}");
        Sail(unwarned, Close);
        Look(unwarned);
        Assert.True(Warnings(unwarned).Count == 1 && Warnings(unwarned)[0].Grade == "A1" && Warnings(unwarned)[0].LandingStage == 3, All(unwarned));
        W warned = Made(warned: true);
        warned.State.CableTap.LiveUntil = warned.State.Now.AddDays(7);
        Look(warned);
        Assert.True(Warnings(warned).Count == 1 && Warnings(warned)[0].Grade == "A1" && Warnings(warned)[0].Source == IntelReports.TapSource, All(warned));
        W before = Made(warned: true);
        before.State.GroupSeed = 3;
        Look(before);
        Assert.True(Warnings(before).Count == 1, All(before));
        before.State.CableTap.LiveUntil = before.State.Now.AddDays(7);
        Look(before);
        Assert.True(Warnings(before).Count == 2 && Warnings(before)[1].Grade == "A1" && Warnings(before)[1].LandingStage == 2, $"told again at A1: {All(before)}");
        Assert.True(Admiralty.TapTellsFor(before.State, Blue).StartsWith(Admiralty.TapTellsWarnings) == Rhythm.RunsFor(before.State, Red), Admiralty.TapTellsFor(before.State, Blue));
    }

    // --- Old landings, one voice, saves ----------------------------------------------------------------------------------------------------------

    // (The openings and older saves) An unkeyed landing keeps today's stage rolls (LandingChances: none learnt at 0, learnt at 1) and its reports are
    // no warnings; a keyed one never reads them.
    public static void OldLandingsKeepTheirStageRolls()
    {
        double[] chances = IntelReports.LandingChances.ToArray();
        try
        {
            foreach (double chance in new[] { 0.0, 1.0 })
            {
                for (int i = 0; i < chances.Length; i++)
                    IntelReports.LandingChances[i] = chance;
                W old = Made(warned: true);
                old.Task.EnemyLandingKey = null;
                Sail(old, Far);
                Look(old);
                List<IntelReport> stages = Reports(old).Where(r => r.LandingStage == 2 && r.Text.Contains("landing warning")).ToList();
                Assert.True(stages.Count == (chance > 0 ? 1 : 0) && stages.All(r => r.Warning == WarningKind.None && r.LandingKey == null), $"chance {chance}: {All(old)}");
                W keyed = Made(warned: true);
                Look(keyed);
                Assert.True(Warnings(keyed).Count == 1, $"chance {chance}, keyed: {All(keyed)}");
            }
        }
        finally
        {
            chances.CopyTo(IntelReports.LandingChances, 0);
        }
    }

    // (The plan's pitfall: "two systems never warn of one landing") A warned landing over a day and a half with the Admiralty watching and the tap
    // live: one warning and one imminent report, no other report in the warnings' words, one offer at a time.
    public static void TwoSystemsNeverWarnOfOneLanding()
    {
        W w = Made(warned: true);
        w.State.CableTap.LiveUntil = w.State.Now.AddDays(7);
        for (int hour = 0; hour < 36; hour++)
        {
            if (hour == 5)
                Sail(w, Far);
            if (hour == 20)
                Sail(w, Close);
            Look(w);
            Watch(w);
            w.State.Now = w.State.Now.AddHours(1);
        }
        Assert.True(Warnings(w).Count(r => r.LandingStage == 2) == 1 && Warnings(w).Count(r => r.LandingStage == 3) == 1, All(w));
        Assert.True(Reports(w).Where(r => r.Warning == WarningKind.None).All(r => !r.Text.Contains("landing warning") && !r.Text.Contains("landing imminent")), All(w));
        Assert.True(Defends(w).Count(o => o.Status == OrderStatus.Offered || o.Status == OrderStatus.Active) <= 2, string.Join(", ", Defends(w).Select(o => $"{o.Title} {o.Status}")));
    }

    // (Save and reload) The warning's key and the report's landing key cross a save: no second warning after the reload; a save from before
    // (no LandingKey) loads.
    public static void AWarningIsMadeOnceAcrossASave()
    {
        W w = Made(warned: true);
        Look(w);
        var header = new CampaignSave.Header
        {
            CampaignId = w.State.Definition.Id, CampaignName = w.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 13, 12, 0, 0),
            CampaignTime = w.State.Now, PlayerSideId = w.State.PlayerSideId,
        };
        string text = CampaignSave.Write(w.State, header);
        Assert.True(text.Contains("\"LandingKey\""), "the landing key saved");
        CampaignState loaded = CampaignSave.Read(text, w.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        Assert.True(loaded.IntelReports.Of(Blue).Reports.Single(r => r.Warning == WarningKind.Landing).LandingKey == w.Record.Key, "kept");
        Assert.True(loaded.IntelReports.Of(Blue).LandingsWeighed.ContainsKey($"landing/{w.Record.Key}/ready"), "weighed kept");
        CampaignState older = CampaignSave.Read(text.Replace("\"LandingKey\"", "\"LandingKeyGone\""), w.State.Definition, out _, out refused);
        Assert.True(older != null && older.IntelReports.Of(Blue).Reports.All(r => r.LandingKey == null), $"an older save loads ({refused})");
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q1.5, the rule for every Q item) The real Fronts window's view model over the real East Asia 1985 campaign under the
// new rules (the land war on: Korea fighting from the start), with a base of ours threatened, one of our rail junctions cut by a strike, one of
// our corps cut off and a beachhead of ours near Hamhung forced into the state. Opened and refreshed tick after tick while the campaign runs;
// every row selected, every button pressed through its command (Show on each row and on the detail, each corps of the detail, Open corps card),
// the fog toggled; inputs changed with the clock held (a cell changing hands, a base threatened and fallen, a corps cut off, a rail cut and its
// repair, a beachhead unloading, established and linked) and the texts follow, exactly; the countdowns on a new clock minute only; idle ticks
// rebuild and allocate nothing; closed while the campaign runs on, reopened; no exception and nothing logged (Noesis's own log too). The window
// parsed and laid out by the game's Noesis at its real bounds (1100 x 560 and 1824 x 900), a front and a beachhead selected, and with no land
// war; every binding of its XAML a public member of its model.
internal static class FrontsViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public readonly List<string> Flags = new List<string>();
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);
        public ImageSource Profile(string unitIni) => null;

        public ImageSource Flag(string nation)
        {
            Flags.Add(nation);
            return nation == null ? null : _image;
        }

        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static CampaignSim NewSim(bool newRules)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = newRules }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        return sim;
    }

    // The campaign run on `minutes`, the window refreshed between its steps (the clock running under it).
    private static void Run(CampaignSim sim, int minutes, FrontsViewModel model = null)
    {
        DateTime until = sim.State.Now.AddMinutes(minutes);
        for (int guard = 0; sim.State.Now < until && guard < 4000; guard++)
        {
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            DateTime next = sim.State.Now.AddMinutes(4);
            sim.Advance(next < until ? next : until);
            model?.Refresh();
        }
        Assert.True(sim.State.Now >= until, $"(the campaign ran on to {until:HH:mm}: {sim.State.Now:HH:mm})");
    }

    private static void Ticks(FrontsViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static void Idle(FrontsViewModel model, string when)
    {
        Ticks(model, 2);
        int builds = model.Builds;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Ticks(model, 8);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(model.Builds == builds, $"{when}: idle ticks rebuilt {model.Builds - builds} times");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
    }

    private static string Enemy(CampaignState state) => WarEnding.EnemyOf(state, state.PlayerSideId);

    private static FrontRowView Row(FrontsViewModel model, string key) => model.Rows.FirstOrDefault(r => r.Key == key);

    private static Kpi Box(FrontsViewModel model, string key) => model.Header.Kpis.FirstOrDefault(k => k.Key == key);

    // What the test forces into the campaign, apart from the window's code.
    private sealed class Forced
    {
        public BaseDefinition Threatened;
        public BaseThreat Threat;
        public int RailNode = -1;
        public string CutCorps;
        public Beachhead Head;
        public LandCell Beach;
        public DivisionState Ashore;
    }

    private static LandCell CellOf(LandFronts fronts, string baseId) => fronts.Map.Cells.FirstOrDefault(c => c.BaseIds.Contains(baseId));

    private static LandCell Under(CampaignState state, LandFronts fronts, BaseDefinition b) => CellOf(fronts, b.id) ?? fronts.Map.CellAt(b.lat, b.lon) ?? fronts.Map.NearestCell(b.lat, b.lon, 15);

    // A base of ours on the Korean front threatened (the line 15 km away, 11 h to sail).
    private static void Threaten(CampaignSim sim, Forced f)
    {
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        // (No base of ours stands in Korea in East Asia 1985: the nearest one, Sasebo, told as the Korean front's.)
        f.Threatened = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == us && Under(state, sim.Fronts, b) != null && state.Fronts.Threat(b.id) == null)
            .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), new GeoPoint(35.1, 129.0))).First();
        f.Threat = new BaseThreat
        {
            BaseId = f.Threatened.id, FrontId = "korea", CellId = Under(state, sim.Fronts, f.Threatened).Id, SideId = us, Since = state.Now, Deadline = state.Now.AddHours(11), DistanceKm = 15,
        };
        state.Fronts.Threats.Add(f.Threat);
    }

    // One of our rail nodes on the Korean front (a strike target) cut by a strike.
    private static DateTime CutRail(CampaignSim sim, Forced f)
    {
        LandFronts fronts = sim.Fronts;
        LandRail rail = fronts.Rail;
        int me = fronts.SideIndex(sim.State.PlayerSideId);
        int korea = fronts.Key("korea").Index;
        f.RailNode = Enumerable.Range(0, rail.Nodes.Count).First(n => rail.IsTarget(n) && rail.NodeCell[n] >= 0 && fronts.Owner[rail.NodeCell[n]] == me && fronts.KeyOf[rail.NodeCell[n]] == korea);
        return rail.Cut(rail.Nodes[f.RailNode].id).Value;
    }

    // Every division of one of our corps on the Korean front cut off 14 h ago.
    private static void CutOff(CampaignSim sim, FrontsViewModel model, Forced f)
    {
        FrontsCorpsLine line = Row(model, "f:korea").Entry.Corps.Last(c => !c.Counter.CutOff);
        f.CutCorps = line.Counter.Key;
        foreach (CounterUnit u in line.Counter.Units)
            sim.State.Fronts.Corps.CutOffSince[u.Division.Id] = sim.State.Now.AddHours(-14);
    }

    // A beachhead of ours near Hamhung: an enemy coastal cell of the Korean front with no base, ours now, a US division of ours put ashore
    // there; landed 30 h ago, still unloading.
    private static void Land(CampaignSim sim, Forced f)
    {
        CampaignState state = sim.State;
        LandFronts fronts = sim.Fronts;
        string us = state.PlayerSideId;
        f.Beach = fronts.Map.Cells.Where(c => c.Coast && c.BaseIds.Length == 0 && fronts.OwnerOf(c) != us && fronts.FrontOf(c) == "korea" && fronts.Next[c.Index].All(x => fronts.Owner[x] != fronts.SideIndex(us)))
            .OrderBy(c => GeoPoint.DistanceNm(c.Centre, new GeoPoint(39.92, 127.54))).First();
        fronts.HandOver(f.Beach, us);
        f.Ashore = state.Fronts.Divisions.First(d => d.SideId == us && d.Nation == "US" && !d.Brigade);
        f.Ashore.CellId = f.Beach.Id;
        f.Ashore.MovingTo = f.Ashore.Attacking = f.Ashore.MarchTo = f.Ashore.ExploitTo = null;
        BaseDefinition aim = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) != null && state.OwnerOf(b.id) != us && CellOf(fronts, b.id) is LandCell c
                                                              && fronts.PieceOf[c.Index] == fronts.PieceOf[f.Beach.Index])
            .OrderBy(b => GeoPoint.DistanceNm(f.Beach.Centre, state.Position(b))).First();
        f.Head = new Beachhead { CellId = f.Beach.Id, SideId = us, Name = "near Hamhung", LandedAt = state.Now.AddHours(-30), Aim = aim.id };
        f.Head.Divisions.Add(f.Ashore.Id);
        state.Fronts.Beachheads.Add(f.Head);
        Assert.True(!fronts.BeachheadSupply(f.Head).Linked, "(the beachhead not linked: a row of its own)");
    }

    // ((Rework P7, package U)An enemy beachhead on a coastal cell of ours among our cells (the band behind the
    // line shows it), landed 2 h ago, unloading, pushing for our nearest port; one of his divisions ashore.)
    private static (Beachhead Head, LandCell Cell, BaseDefinition Aim) LandEnemy(CampaignSim sim)
    {
        CampaignState state = sim.State;
        LandFronts fronts = sim.Fronts;
        string us = state.PlayerSideId, them = Enemy(state);
        int me = fronts.SideIndex(us);
        LandCell cell = fronts.Map.Cells.Where(c => c.Coast && c.BaseIds.Length == 0 && fronts.Owner[c.Index] == me && fronts.Next[c.Index].Length >= 3 && fronts.Next[c.Index].All(x => fronts.Owner[x] == me))
            .OrderBy(c => c.Index).First();
        fronts.HandOver(cell, them);
        DivisionState division = state.Fronts.Divisions.First(d => d.SideId == them && !d.Brigade);
        division.CellId = cell.Id;
        division.MovingTo = division.Attacking = division.MarchTo = division.ExploitTo = null;
        BaseDefinition aim = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == us).OrderBy(b => GeoPoint.DistanceNm(cell.Centre, state.Position(b))).First();
        var head = new Beachhead { CellId = cell.Id, SideId = them, Name = "near Testcove", LandedAt = state.Now.AddHours(-2), Aim = aim.id };
        head.Divisions.Add(division.Id);
        state.Fronts.Beachheads.Add(head);
        return (head, cell, aim);
    }

    // ((Rework P7, package U)The real window with an enemy beachhead: its row at the top (its flag alone, THE
    // ENEMY first, his port threatened, the cut line), the header's warning figure, its detail (ASHORE, WHAT WE HAVE NEAR IT, no corps of ours);
    // established, its row follows; idle ticks rebuild and make nothing; a row picked from the map's marker (SelectRow) selected.)
    public static void TheEnemyBeachheadIsListedInTheWindow()
    {
        CampaignSim sim = NewSim(newRules: true);
        Run(sim, 60);
        var model = new FrontsViewModel(sim, new Pictures(), _ => { }, (_, _) => { });
        Ticks(model, 1);
        var (head, cell, aim) = LandEnemy(sim);
        Ticks(model, 1);
        FrontRowView row = model.Rows[0];
        Assert.True(row.Key == "e:" + cell.Id && row.Name == "Enemy beachhead near Testcove" && row.EnemyFirstVisibility == Visibility.Visible && row.EnemyLastVisibility == Visibility.Collapsed
                    && row.VsVisibility == Visibility.Collapsed && row.OurFlagVisibility == Visibility.Collapsed, $"its row at the top: {row.Key} {row.Name}");
        Assert.True(row.EnemyThreat == $"{aim.name} threatened once it is established" && row.EnemyThreatVisibility == Visibility.Visible
                    && row.CutLine == "Cut that lane at sea and it starves" && row.CutLineVisibility == Visibility.Visible, $"{row.EnemyThreat} / {row.CutLine}");
        Assert.True(row.Sub.StartsWith("landed day ") && row.Sub.Contains("unloading until ") && row.OurSupply == "The enemy's: no supply yet, unloading over the beach", $"{row.Sub} / {row.OurSupply}");
        Kpi box = Box(model, "ENEMY BEACHHEADS");
        Assert.True(box != null && box.Value == "1" && box.Warn && box.Sub == "unloading · near Testcove", $"the header's figure: {box?.Value} {box?.Sub}");
        model.SelectRow(row.Key);
        Ticks(model, 1);
        FrontDetailView d = model.Detail;
        Assert.True(d.Name == row.Name && d.EnemyVisibility == Visibility.Visible && d.OursVisibility == Visibility.Collapsed && d.BeachVisibility == Visibility.Visible
                    && d.BasesVisibility == Visibility.Collapsed && d.Ashore.Count >= 1 && d.Near.Any(l => l.State == "in the port"), $"its detail ({d.Ashore.Count} ashore, {d.Near.Count} near)");
        Assert.True(d.Figures.Select(f => f.Key).SequenceEqual(new[] { "LANDED", "SUPPLY", "PUSHES FOR" }) && d.Figures[1].Value == "none yet", string.Join(", ", d.Figures.Select(f => $"{f.Key} {f.Value}")));
        Idle(model, "an enemy beachhead listed");
        head.Established = true;
        Ticks(model, 1);
        Assert.True(model.Rows[0].Sub.EndsWith("established") && model.Rows[0].EnemyThreat == $"{aim.name} threatened" && Box(model, "ENEMY BEACHHEADS").Sub.StartsWith("established"),
                    $"established: {model.Rows[0].Sub}");
        // (Our own fronts' rows keep their look.)
        FrontRowView korea = Row(model, "f:korea");
        Assert.True(korea == null || korea.EnemyFirstVisibility == Visibility.Collapsed && korea.EnemyLastVisibility == Visibility.Visible, "a front's row as before");
        NothingLogged("an enemy beachhead");
    }

    public static void TheRealWindowRunsOverALiveCampaign()
    {
        CampaignSim sim = NewSim(newRules: true);
        CampaignState state = sim.State;
        LandFronts fronts = sim.Fronts;
        string us = state.PlayerSideId, them = Enemy(state);
        Assert.True(fronts?.On == true && fronts.Rail?.On == true, "(the land war and its rail run)");
        Run(sim, 60);
        var pictures = new Pictures();
        var centred = new List<GeoPoint>();
        var opened = new List<(string Corps, string Front)>();
        var model = new FrontsViewModel(sim, pictures, centred.Add, (c, fr) => opened.Add((c, fr)));

        // --- Opened: the header, the Korean front's row, the detail -----------------------------------------------------------------------
        Ticks(model, 3);
        PanelHeader header = model.Header;
        int day = WarPapers.DayOfWar(state, state.Now);
        Assert.True(header.Title == "Fronts" && header.Context == $"The land war · day {day} · the most pressing first", $"the header: {header.Context}");
        Assert.True(model.Rows.Count >= 1 && Row(model, "f:korea") != null, $"the Korean front listed ({string.Join(", ", model.Rows.Select(r => r.Key))})");
        Assert.True(header[0].Key == "OUR DIVISIONS" && header[1].Key == "LINE, 24 H" && header[2].Key == "LOWEST SUPPLY" && header[3].Key == "RAIL" && header[4].Key == "",
                    $"the boxes: {string.Join(", ", header.Kpis.Select(k => k.Key))}");
        int ours = state.Fronts.Divisions.Count(d => d.SideId == us && fronts.Map.Cell(d.CellId) != null);
        Assert.True(header[0].Value == ours.ToString(), $"OUR DIVISIONS: {header[0].Value} of {ours}");
        FrontRowView korea = Row(model, "f:korea");
        FrontReadout.FrontRow readout = FrontReadout.Fronts(sim, us, sim.Detection.RecceOf(us)).Fighting.First(r => r.Id == "korea");
        int pct = (int)Math.Round(100 * readout.Share);
        Assert.True(korea.Name == readout.Name && korea.Holds == $"ours {pct} % · {readout.Ours} cells · {readout.Contact} on the line", $"its holdings: {korea.Holds}");
        Assert.True(korea.OurFlag != null && korea.TheirFlag != null && korea.Corps.Count > 0 && korea.Corps.All(c => c.Counter.Mark.StartsWith("XX") && c.Posture.Length > 0),
                    $"both flags, our corps as counters with posture ({korea.Corps.Count})");
        Assert.True(korea.OurSupply == $"Ours: supply {readout.OurSupply}" && korea.TheirSupply == $"The enemy's: supply {readout.TheirSupply}", $"the supply lines: {korea.OurSupply} / {korea.TheirSupply}");
        Assert.True(model.Rows[0].Selected && model.Detail.Name == model.Rows[0].Name && model.Detail.BodyVisibility == Visibility.Visible, "the first row selected, its detail on the right");
        Assert.True(model.Quiet.StartsWith("Quiet: ") && model.FootVisibility == Visibility.Visible && model.Help.Length > 100, $"the foot: {model.Quiet}");
        // ((The fog) The enemy only as a band of what the map's fog shows, his formations named only once identified.)
        List<CounterUnit> seen = FrontCounters.Visible(state, fronts, us, sim.Detection.RecceOf(us));
        List<CounterUnit> theirs = seen.Where(u => !u.Ours && fronts.FrontOf(fronts.Map.Cell(u.CellId)) == "korea").ToList();
        Assert.True(theirs.Count > 0 && korea.Enemy != null && korea.Enemy.Mark == "XX+" && korea.Enemy.Count == FrontCorps.Band(theirs.Sum(u => LandBattle.Size(u.Division))),
                    $"the enemy a band of what is seen: {korea.Enemy?.Count}");
        Assert.True(!korea.EnemyText.Contains("%") && !korea.EnemyText.Contains("strength") && !korea.TheirSupply.Contains("%"), $"no figure of his: {korea.EnemyText}");
        Assert.True(korea.Identified == null || korea.Identified.Substring("Identified: ".Length).Split(new[] { ", " }, StringSplitOptions.None)
                        .All(n => n.Contains(" more") || sim.Corps.All.Any(k => k.name == n && sim.Corps.KnownTo(us, k.id, k.side))), $"named once identified: {korea.Identified}");
        Idle(model, "opened");

        // --- Held clock: a cell changing hands --------------------------------------------------------------------------------------------
        LandCell taken = fronts.Map.Cells.First(c => fronts.FrontOf(c) == "korea" && fronts.OwnerOf(c) == them && fronts.Contact[c.Index] && c.BaseIds.Length == 0);
        fronts.HandOver(taken, us);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Ticks(model, 1);
        Console.WriteLine($"    the window worked out whole in {timer.Elapsed.TotalMilliseconds:0.0} ms ({model.Rows.Count} rows)");
        int held = fronts.HeldIn("korea", us), theirsHeld = fronts.HeldIn("korea", them), contact = fronts.ContactCells().Count(i => fronts.KeyOf[i] == fronts.Key("korea").Index);
        Assert.True(korea.Holds == $"ours {(int)Math.Round(100.0 * held / (held + theirsHeld))} % · {held} cells · {contact} on the line", $"a cell taken: {korea.Holds} ({held}, {contact})");
        Idle(model, "a cell taken");

        // --- The recce sampled each RecceMinutes: a new bucket with nothing new seen rebuilds nothing; an enemy division come into sight shows
        // only at the next bucket, then in the row's enemy counter -------------------------------------------------------------------------
        DateTime NextBucket() => new DateTime((state.Now.Ticks / (TimeSpan.TicksPerMinute * FrontsViewModel.RecceMinutes) + 1) * TimeSpan.TicksPerMinute * FrontsViewModel.RecceMinutes, state.Now.Kind);
        state.Now = NextBucket();
        int builds = model.Builds;
        Ticks(model, 1);
        Assert.True(model.Builds == builds, $"a new bucket, nothing new seen: no rebuild ({model.Builds - builds})");
        Idle(model, "a quiet bucket");
        var visible = new HashSet<DivisionState>(FrontCounters.Visible(state, fronts, us, sim.Detection.RecceOf(us)).Select(u => u.Division));
        int seenBefore = korea.Entry.EnemySeen;
        DivisionState unseen = state.Fronts.Divisions.First(d => d.SideId == them && !visible.Contains(d) && fronts.Map.Cell(d.CellId) is LandCell c && fronts.FrontOf(c) != "korea");
        LandCell line = fronts.Map.Cells.First(c => fronts.FrontOf(c) == "korea" && fronts.OwnerOf(c) == them && FrontCounters.InContact(fronts, c, fronts.SideIndex(us)));
        unseen.CellId = line.Id;
        unseen.MovingTo = unseen.Attacking = unseen.MarchTo = unseen.ExploitTo = null;
        Ticks(model, 1);
        Assert.True(korea.Entry.EnemySeen == seenBefore, "the same bucket: not looked at yet");
        state.Now = NextBucket();
        Ticks(model, 1);
        Assert.True(korea.Entry.EnemySeen == seenBefore + 1 && model.Builds > builds, $"the next bucket: seen in contact ({korea.Entry.EnemySeen} of {seenBefore} + 1)");
        Idle(model, "come into sight");

        // --- A base threatened, its countdown each minute, then fallen --------------------------------------------------------------------
        var f = new Forced();
        Threaten(sim, f);
        Ticks(model, 1);
        Assert.True(model.Rows[0].Key == "f:korea", "a threatened base's front first");
        string name = f.Threatened.name;
        Assert.True(korea.Threats.Count == 1 && korea.Threats[0].Text == $"{name}: the front is 15 km away; ships should sail by {TimeText.Countdown(state.Now, 11)}",
                    $"the threat: {korea.Threats.FirstOrDefault()?.Text}");
        model.Rows.First(r => r.Key == "f:korea").SelectCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(model.Detail.Threats.Count == 1 && model.Detail.Threats[0].Name == name && model.Detail.Threats[0].Rest == $"the front is 15 km away; ships should sail by {TimeText.Countdown(state.Now, 11)}",
                    $"the detail's bases: {model.Detail.Threats.FirstOrDefault()?.Rest}");
        Idle(model, "threatened");
        state.Now = state.Now.AddMinutes(1);
        builds = model.Builds;
        Ticks(model, 1);
        Assert.True(korea.Threats[0].Text.EndsWith($"({TimeText.Span((f.Threat.Deadline - state.Now).TotalHours)})") && korea.Threats[0].Text.Contains("10 h 59 min")
                    && model.Detail.Threats[0].Rest.Contains("10 h 59 min"), $"a minute on: {korea.Threats[0].Text}");
        Assert.True(model.Builds == builds + 1, $"a minute on: the countdowns told ({model.Builds - builds})");
        Idle(model, "a minute on");
        // (Its ground lost, its deadline moved: the same threat changed in place.)
        f.Threat.CellLost = true;
        f.Threat.Deadline = f.Threat.Deadline.AddHours(2);
        Ticks(model, 1);
        Assert.True(korea.Threats.Count == 1 && korea.Threats[0].Text == $"{name}: its ground lost; falls {TimeText.Countdown(state.Now, (f.Threat.Deadline - state.Now).TotalHours)}"
                    && model.Detail.Threats[0].Rest == $"its ground lost; falls {TimeText.Countdown(state.Now, (f.Threat.Deadline - state.Now).TotalHours)}", $"its ground lost: {korea.Threats[0].Text}");
        Idle(model, "its ground lost");
        state.Fronts.Add(new FrontEvent { When = state.Now, FrontId = "korea", SideId = them, Name = name, CellId = f.Threat.CellId, Kind = FrontEventKind.BaseFallen, Audience = FrontEventAudience.Both });
        state.Fronts.Threats.Remove(f.Threat);
        Ticks(model, 1);
        Assert.True(korea.Threats.Count == 0 && korea.Events.Count > 0 && korea.Events[0].Text == $"{name} fallen to the enemy" && korea.Events[0].TheirsVisibility == Visibility.Visible
                    && korea.Events[0].Time == state.Now.ToString("HH:mm") && model.Detail.Threats.Count == 0 && model.Detail.NoThreatsVisibility == Visibility.Visible,
                    $"fallen: {korea.Events.FirstOrDefault()?.Text}");
        Idle(model, "fallen");

        // --- The audience rule: an event only the enemy sees never shown; one only we see shown --------------------------------------------
        state.Fronts.Add(new FrontEvent { When = state.Now, FrontId = "korea", SideId = them, Name = "Taegu", CellId = taken.Id, Kind = FrontEventKind.BaseThreatened, Audience = FrontEventAudience.OwnSide });
        state.Fronts.Add(new FrontEvent { When = state.Now, FrontId = "korea", SideId = us, Name = "Wonju", CellId = taken.Id, Kind = FrontEventKind.BaseThreatened, Audience = FrontEventAudience.OwnSide });
        Ticks(model, 1);
        Assert.True(korea.Events[0].Text == "Wonju threatened by the front" && korea.Events[1].Text == $"{name} fallen to the enemy"
                    && model.Rows.All(r => r.Events.All(e => !e.Text.StartsWith("Taegu"))), $"the audience: {string.Join(" | ", korea.Events.Select(e => e.Text))}");
        Idle(model, "the audience");

        // --- The 24 h window to the minute: an event 24 h old gone, one a minute younger shown until its minute comes -----------------------
        state.Fronts.Add(new FrontEvent { When = state.Now.AddHours(-24), FrontId = "korea", SideId = them, Name = "Kaesong", CellId = taken.Id, Kind = FrontEventKind.CityTaken, Audience = FrontEventAudience.Both });
        Ticks(model, 1);
        Assert.True(korea.Events.All(e => !e.Text.StartsWith("Kaesong")), "24 h old: out of the window");
        state.Fronts.Add(new FrontEvent { When = state.Now.AddHours(-24).AddMinutes(1), FrontId = "korea", SideId = them, Name = "Munsan", CellId = taken.Id, Kind = FrontEventKind.CityTaken, Audience = FrontEventAudience.Both });
        Ticks(model, 1);
        Assert.True(korea.Events[0].Text == "Munsan taken by the enemy", $"a minute younger: shown ({korea.Events[0].Text})");
        state.Now = state.Now.AddMinutes(1);
        Ticks(model, 1);
        Assert.True(korea.Events.All(e => !e.Text.StartsWith("Munsan")), $"its minute come: gone ({string.Join(" | ", korea.Events.Select(e => e.Text))})");
        Idle(model, "the 24 h window");

        // --- One of our corps cut off -----------------------------------------------------------------------------------------------------
        CutOff(sim, model, f);
        Ticks(model, 1);
        FrontsCorpsLine cut = korea.Entry.Corps.First(c => c.Counter.Key == f.CutCorps);
        CorpsChip chip = korea.Corps.Count > korea.Entry.Corps.IndexOf(cut) && korea.Entry.Corps.IndexOf(cut) < FrontsList.MostCounters ? korea.Corps[korea.Entry.Corps.IndexOf(cut)] : null;
        Assert.True(cut.Posture == CorpsPosture.CutOff && cut.Counter.CutOffHours == 14 && (chip == null || chip.Posture == "CUT OFF" && chip.Counter.RectDashVisibility == Visibility.Visible),
                    $"cut off: {cut.Posture} {cut.Counter.CutOffHours} h");
        CorpsLineView cutLine = model.Detail.Corps.First(c => c.Key == f.CutCorps);
        Assert.True(cutLine.Posture == "CUT OFF" && cutLine.Line == $"{FrontRowView.Divisions(cut.Counter.Divisions)} · cut off 14 h", $"the detail's corps: {cutLine.Line}");
        int cutCount = state.Fronts.Divisions.Count(d => d.SideId == us && state.Fronts.Corps.CutOffSince.ContainsKey(d.Id));
        Assert.True(header[0].Sub.StartsWith($"{cutCount} cut off ") && header[0].Warn, $"OUR DIVISIONS: {header[0].Sub}");
        Idle(model, "cut off");
        // (Its strength raised outside the land war's hour, as a landing's reinforcement does: the detail follows at once.)
        foreach (CounterUnit u in cut.Counter.Units)
            u.Division.Strength = Math.Max(1, u.Division.Strength - 30);
        Ticks(model, 1);
        CorpsLineView weaker = model.Detail.Corps.First(c => c.Key == f.CutCorps);
        double size = cut.Counter.Units.Sum(u => LandBattle.Size(u.Division));
        Assert.True(weaker.StrengthText == $"{Math.Max(0, Math.Min(100, cut.Counter.Units.Sum(u => u.Division.Strength * LandBattle.Size(u.Division)) / size)):0}",
                    $"its strength: {weaker.StrengthText} (was {cutLine.StrengthText})");
        Idle(model, "strength changed");

        // --- A rail junction cut by a strike, its repair hour by hour ---------------------------------------------------------------------
        DateTime until = CutRail(sim, f);
        Ticks(model, 1);
        string node = fronts.Rail.Nodes[f.RailNode].name;
        int hours = (int)Math.Max(1, Math.Ceiling((until - state.Now).TotalHours));
        Assert.True(Box(model, "RAIL").Value == "1 cut" && Box(model, "RAIL").Sub == $"{node}, repaired in {hours} h", $"RAIL: {Box(model, "RAIL").Value} / {Box(model, "RAIL").Sub}");
        RailLineView railLine = model.Detail.Rail.FirstOrDefault(r => r.Name == node);
        Assert.True(railLine != null && railLine.Bad && railLine.State == $"cut by a strike · repaired in {hours} h", $"the detail's rail: {railLine?.State}");
        Idle(model, "rail cut");
        state.Now = state.Now.AddHours(1);
        Ticks(model, 1);
        Assert.True(Box(model, "RAIL").Sub == $"{node}, repaired in {hours - 1} h" && model.Detail.Rail.First(r => r.Name == node).State == $"cut by a strike · repaired in {hours - 1} h",
                    $"an hour on: {Box(model, "RAIL").Sub}");
        Idle(model, "an hour on");
        fronts.Rail.Uncut(fronts.Rail.Nodes[f.RailNode].id);
        Ticks(model, 1);
        Assert.True(Box(model, "RAIL").Value == "no cut" && model.Detail.Rail.All(r => r.Name != node || !r.Bad), $"repaired: {Box(model, "RAIL").Value}");
        Idle(model, "repaired");

        // --- A beachhead: unloading, established, linked ----------------------------------------------------------------------------------
        Land(sim, f);
        Ticks(model, 1);
        FrontRowView beach = Row(model, "b:" + f.Beach.Id);
        BaseDefinition aim = state.Base(f.Head.Aim);
        int landed = WarPapers.DayOfWar(state, f.Head.LandedAt);
        Assert.True(beach != null && model.Rows.IndexOf(beach) == model.Rows.IndexOf(Row(model, "f:korea")) + 1, "the beachhead a row of its own after its front");
        Assert.True(beach.Name == "Beachhead near Hamhung" && beach.Sub == $"landed day {landed} · unloading" && beach.Feed == $"no supply until landing ships have unloaded there {Invasions.BeachUnloadHours:0} h"
                    && beach.FeedWarn && beach.Corps.Count == 1 && beach.OurSupply == "Ours: no supply yet, unloading over the beach", $"unloading: {beach.Sub} / {beach.Feed}");
        Assert.True(Box(model, "BEACHHEADS").Value == "1" && Box(model, "BEACHHEADS").Sub == $"unloading · {aim.name}", $"BEACHHEADS: {Box(model, "BEACHHEADS").Sub}");
        Assert.True(Box(model, "LOWEST SUPPLY").Value == "0 %" && Box(model, "LOWEST SUPPLY").Sub == "beachhead near Hamhung" && Box(model, "LOWEST SUPPLY").Warn,
                    $"LOWEST SUPPLY: {Box(model, "LOWEST SUPPLY").Value} {Box(model, "LOWEST SUPPLY").Sub}");
        beach.SelectCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(model.Detail.Name == beach.Name && model.Detail.BeachVisibility == Visibility.Visible && model.Detail.FrontVisibility == Visibility.Collapsed
                    && model.Detail.CorpsHead == "ASHORE" && model.Detail.Corps.Count == 1 && model.Detail.Figures.Select(x => x.Key).SequenceEqual(new[] { "LANDED", "SUPPLY", "PUSHES FOR" })
                    && model.Detail.Figures[0].Value == $"day {landed}" && model.Detail.Figures[2].Value == aim.name
                    && model.Detail.LinkLine == $"Once it links up by land with our ground, it becomes part of the {fronts.FrontName("korea")} front.",
                    $"the beachhead's detail: {model.Detail.Name} {string.Join(" ", model.Detail.Figures.Select(x => x.Value))} / {model.Detail.LinkLine}");
        Idle(model, "beachhead unloading");
        f.Head.Established = true;
        Ticks(model, 1);
        var (port, value) = fronts.BeachLine(f.Head);
        Assert.True(beach.Sub == $"landed day {landed} · established" && Box(model, "BEACHHEADS").Sub == $"established · {aim.name}", $"established: {beach.Sub}");
        Assert.True(port == null ? beach.Feed.StartsWith("no line over the beach")
                    : value > 0 ? beach.Feed == $"from {port.name}, 75 % of its lane's quality" && model.Detail.Figures[1].Sub == $"75 % of its lane ({(int)Math.Round(100 * Math.Min(1, value / 0.75))} %)"
                    : beach.Feed == $"its line over the beach from {port.name} cut (its lane delivers nothing)", $"its line over the beach: {beach.Feed} ({port?.name}, {value:0.00})");
        Idle(model, "beachhead established");
        state.Fronts.Beachheads.Remove(f.Head);
        Ticks(model, 1);
        Assert.True(Row(model, "b:" + f.Beach.Id) == null && Box(model, "BEACHHEADS") == null && model.Detail.Entry != null && !model.Detail.Entry.Beach, "linked: its row gone, the selection back on a front");
        Idle(model, "linked");

        // --- The enemy's flag under the fog: the country of the ground he holds there until one of his corps there is named,
        // then the largest named one's nation; never read off the seen divisions --------------------------------------------------------------
        List<string> named = state.Fronts.Corps.Identified.Where(s => s.StartsWith(us + "/", StringComparison.Ordinal)).ToList();
        foreach (string s in named)
            state.Fronts.Corps.Identified.Remove(s);
        Ticks(model, 1);
        List<CounterUnit> seenKorea = FrontCounters.Visible(state, fronts, us, sim.Detection.RecceOf(us)).Where(u => !u.Ours && fronts.FrontOf(fronts.Map.Cell(u.CellId)) == "korea").ToList();
        Assert.True(seenKorea.Count > 0 && korea.Entry.TheirNation == "North_Korea" && korea.Identified == null, $"nothing named: North Korea's ground, its flag ({korea.Entry.TheirNation})");
        Idle(model, "nothing named");
        // (One corps named, a Chinese one if one is seen there: its nation.)
        CounterUnit pick = seenKorea.Where(u => sim.Corps.CorpsIdOf(u.Division) != null).OrderBy(u => u.Division.Nation == "North_Korea" ? 1 : 0).ThenBy(u => u.Division.Id, StringComparer.Ordinal).First();
        CorpsDefinition picked = sim.Corps.Definition(sim.Corps.CorpsIdOf(pick.Division));
        state.Fronts.Corps.Identified.Add(us + "/" + picked.id);
        Ticks(model, 1);
        Assert.True(korea.Entry.TheirNation == picked.nation, $"{picked.name} named: its nation {picked.nation} ({korea.Entry.TheirNation})");
        // (Every name back: the largest named corps' nation.)
        foreach (string s in named)
            state.Fronts.Corps.Identified.Add(s);
        Ticks(model, 1);
        string largest = seenKorea.Select(u => (Unit: u, Corps: sim.Corps.CorpsIdOf(u.Division))).Where(x => x.Corps != null && sim.Corps.KnownTo(us, x.Corps, them))
            .GroupBy(x => x.Corps).OrderByDescending(g => g.Sum(x => LandBattle.Size(x.Unit.Division))).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => sim.Corps.Definition(g.Key).nation).First();
        Assert.True(korea.Entry.TheirNation == largest, $"every name back: the largest named corps' nation {largest} ({korea.Entry.TheirNation})");
        Idle(model, "names back");
        // ((The new start) Taiwan's east coast is held by the RoC at the start: its divisions name it.)
        Assert.True(FrontsList.NationOfCountry(state, "North Korea") == "North_Korea" && FrontsList.NationOfCountry(state, "Taiwan") == "RoC"
                    && FrontsList.NationOfCountry(state, "USSR") == "Soviet" && FrontsList.NationOfCountry(state, "Atlantis") == null, "the countries' nations");
        List<string> seenNations = seenKorea.Select(u => u.Division.Nation).Distinct().ToList();

        // --- The fog toggled --------------------------------------------------------------------------------------------------------------
        state.Definition.fogOfWar = false;
        try
        {
            Ticks(model, 1);
            Assert.True(seenNations.Contains(korea.Entry.TheirNation), $"the fog off: the flag of his divisions there ({korea.Entry.TheirNation})");
            Assert.True(korea.EnemyText.EndsWith("(the fog of war is off)") && korea.Enemy.Count == seenOff(sim, us).ToString() && korea.TheirSupply.Contains("%"), $"the fog off: {korea.EnemyText}");
            Idle(model, "fog off");
        }
        finally
        {
            state.Definition.fogOfWar = true;
        }
        Ticks(model, 1);
        Assert.True(!korea.EnemyText.Contains("fog of war") && korea.Enemy.Mark == "XX+", $"the fog back on: {korea.EnemyText}");

        // --- Every row selected, every button pressed -------------------------------------------------------------------------------------
        Threaten(sim, f);
        CutRail(sim, f);
        Land(sim, f);
        Ticks(model, 1);
        foreach (FrontRowView row in model.Rows.ToList())
        {
            row.SelectCommand.Execute(null);
            Ticks(model, 1);
            Assert.True(row.Selected && model.Rows.Count(r => r.Selected) == 1 && model.Detail.Name == row.Name, $"{row.Name} selected");
            row.ShowCommand.Execute(null);
            Assert.True(centred.Count > 0 && centred[centred.Count - 1].Lat == row.Entry.Centre.Lat, $"{row.Name}: Show");
            model.Detail.ShowCommand.Execute(null);
            Assert.True(centred[centred.Count - 1].Lon == row.Entry.Centre.Lon, $"{row.Name}: the detail's Show");
            foreach (CorpsLineView c in model.Detail.Corps.ToList())
            {
                c.SelectCommand.Execute(null);
                Assert.True(c.Selected && model.Detail.Corps.Count(x => x.Selected) == 1, $"{c.Name} selected");
                int before = opened.Count;
                model.Detail.OpenCorpsCommand.Execute(null);
                Assert.True(model.Detail.OpenEnabled ? opened.Count == before + 1 && opened[opened.Count - 1] == (c.CorpsId, c.FrontId) : opened.Count == before, $"{c.Name}: Open corps card");
            }
            Ticks(model, 2);
        }
        Assert.True(opened.Count > 0 && opened.All(o => sim.Corps.Definition(o.Corps) != null), $"corps cards opened ({opened.Count})");
        NothingLogged("every row and button");

        // --- The clock running; closed and reopened ---------------------------------------------------------------------------------------
        Run(sim, 120, model);
        Assert.True(model.Rows.Count >= 1 && model.Rows.Count(r => r.Selected) == 1, "the clock running");
        model.Refresh(false);
        builds = model.Builds;
        Run(sim, 60);
        Assert.True(model.Builds == builds, "shut: nothing worked out");
        Ticks(model, 1);
        Assert.True(model.Builds == builds + 1 && header.Context == $"The land war · day {WarPapers.DayOfWar(state, state.Now)} · the most pressing first", "reopened: worked out at once");
        Idle(model, "reopened");
        NothingLogged("the live window's run");
    }

    private static int seenOff(CampaignSim sim, string us) =>
        FrontCounters.Visible(sim.State, sim.Fronts, us, null).Count(u => !u.Ours && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(u.CellId)) == "korea");

    // No land war (the classic rules): the honest one line, no KPI, no row; idle ticks rebuild nothing.
    public static void WithoutALandWarTheWindowSaysSo()
    {
        CampaignSim sim = NewSim(newRules: false);
        var model = new FrontsViewModel(sim, new Pictures(), _ => { }, (_, _) => { });
        Ticks(model, 2);
        Assert.True(model.Header.Context.StartsWith("No land war in this campaign") && model.Rows.Count == 0 && model.Header.Kpis.All(k => k.Key == "")
                    && model.NoneVisibility == Visibility.Visible && model.HeadsVisibility == Visibility.Collapsed && model.FootVisibility == Visibility.Collapsed
                    && model.Detail.BodyVisibility == Visibility.Collapsed, $"no land war: {model.Header.Context} / {model.None}");
        Idle(model, "no land war");
        model.Detail.ShowCommand.Execute(null);
        model.Detail.OpenCorpsCommand.Execute(null);
        NothingLogged("no land war");
    }

    // ((As Q1.6's) The window parsed by the game's own Noesis as the game parses it (its includes put in), bound to the real view model over a live
    // campaign (a base threatened, a rail cut, a corps cut off, a beachhead), laid out at the narrowest window and the widest (Layout.WindowSizes),
    // the Korean front and the beachhead selected in turn, and with no land war; every scroll the theme's (Layout.Settle): the shared checks
    // (Layout.Check), two scrolls side by side (BodyScroll, DetailScroll), never one in another, each inside the window; the counters drawn.
    public static void TheWindowParsesAndLaysOutAtEveryWidth()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("FrontsWindow.xaml"), Read);
        CampaignSim sim = NewSim(newRules: true);
        Run(sim, 60);
        var model = new FrontsViewModel(sim, new Pictures(), _ => { }, (_, _) => { });
        Ticks(model, 1);
        var f = new Forced();
        Threaten(sim, f);
        CutRail(sim, f);
        CutOff(sim, model, f);
        Land(sim, f);
        f.Head.Established = true;
        // ((Rework P7, package U, view 6) And an enemy beachhead, its row laid out too.)
        var (_, enemyCell, _) = LandEnemy(sim);
        Ticks(model, 1);
        CampaignSim classic = NewSim(newRules: false);
        var none = new FrontsViewModel(classic, new Pictures(), _ => { }, (_, _) => { });
        Ticks(none, 1);
        foreach (var (width, height) in Layout.WindowSizes)
        {
            foreach (string key in new[] { "f:korea", "b:" + f.Beach.Id, "e:" + enemyCell.Id, null })
            {
                FrontsViewModel shown = key == null ? none : model;
                var root = (FrameworkElement)GUI.ParseXaml(xaml);
                Assert.True(root != null, "parsed");
                root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = shown, Header = shown.Header };
                View view = GUI.CreateView(root);
                view.SetSize((int)width, (int)height);
                double time = 0;
                if (key != null)
                {
                    Row(model, key).SelectCommand.Execute(null);
                    Ticks(model, 1);
                }
                Layout.Settle(view, root, ref time);
                string at = $"{key ?? "no land war"} at {width} x {height}";
                Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{at}: the window {root.ActualWidth} x {root.ActualHeight}");
                // (No land war: its one line, fewer texts than the shared check counts on.)
                if (key != null)
                    Layout.Check(root, at);
                else
                    Assert.True(Layout.Clipped(root).Count == 0 && Layout.Descendants(root).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == none.None && t.ActualWidth > 100),
                                $"{at}: its one line ({none.None})");
                List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
                Assert.True(scrolls.Select(s => s.Name).OrderBy(n => n).SequenceEqual(new[] { "BodyScroll", "DetailScroll" })
                            && scrolls.All(s => !Layout.Descendants(s).OfType<ScrollViewer>().Any(Layout.Shown)), $"{at}: one scroll a column ({string.Join(", ", scrolls.Select(s => s.Name))})");
                foreach (ScrollViewer scroll in scrolls)
                {
                    Point corner = scroll.TranslatePoint(new Point(0, 0), root);                    Assert.True(corner.X >= 0 && corner.X + scroll.ActualWidth <= width + 1 && scroll.ActualWidth > 300 && scroll.ActualHeight > 150,
                                $"{at}: {scroll.Name} at {corner.X:0}, {scroll.ActualWidth:0} x {scroll.ActualHeight:0}");
                }
                if (key == null)
                    continue;
                var texts = Layout.Descendants(root).OfType<TextBlock>().Where(t => Layout.Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();
                Assert.True(texts.Count > 40 && texts.Any(t => t.Text == "OUR CORPS") && texts.Any(t => t.Text == model.Detail.Name), $"{at}: texts measured ({texts.Count})");
                Assert.True(Layout.Descendants(root).OfType<Image>().Any(Layout.Shown), $"{at}: the flags");
                List<Noesis.Path> frames = Layout.Descendants(root).OfType<Noesis.Path>().Where(p => Layout.Shown(p) && p.Data is Geometry g && p.ActualWidth > 20).ToList();
                Assert.True(Layout.Descendants(root).OfType<Rectangle>().Count(r => Layout.Shown(r) && r.ActualWidth >= 28) >= 2 && frames.Count >= 1, $"{at}: the counters drawn");
                Assert.True(texts.Any(t => t.Text == "Open corps card" || t.Text == model.Detail.CorpsHead), $"{at}: the detail's corps");
            }
        }
        NothingLogged("the window laid out");
    }

    // Every {Binding a.b} of the Fronts window's XAML is a public property of the model it binds to, each element read against its own data
    // context: the window's model at the root, the Fronts view model under DataContext="{Binding Body}", the detail under "{Binding Detail}",
    // each item template against its items' type, the counter's template against CounterView; the shared header against the view model.
    public static void EveryBindingOfTheFrontsWindowExists()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        XElement view = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Strategy", "Panels", "FrontsWindow.xaml"))).Root;
        XElement styles = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripStyles.xaml"))).Root;
        string window = File.ReadAllText(Path.Combine(ui, "Strategy", "StripWindowViewModel.cs"));
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        var templates = view.Descendants().Concat(styles.Descendants()).Where(e => e.Name.LocalName == "DataTemplate" && Key(e) != null).ToDictionary(Key);
        var missing = new List<string>();
        var checkedTemplates = new HashSet<string>();
        var seen = new HashSet<string>();
        Type Window = typeof(UiTestRunner);

        Type Resolve(Type at, string path, string where)
        {
            if (at == Window)
            {
                if (path == "Body")
                    return typeof(FrontsViewModel);
                if (!Regex.IsMatch(window, $@"public [\w<>.]+ {path}\b"))
                    missing.Add($"{where}: {path} (StripWindowViewModel)");
                return null;
            }
            Type type = at;
            foreach (string part in path.Split('.'))
            {
                type = type?.GetProperty(part, BindingFlags.Public | BindingFlags.Instance)?.PropertyType;
                if (type == null)
                {
                    missing.Add($"{where}: {path} ({at.Name})");
                    return null;
                }
            }
            seen.Add($"{at.Name}.{path}");
            return type;
        }
        Type ItemOf(Type list) => list?.IsGenericType == true ? list.GetGenericArguments()[0] : null;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=");
        string StaticKey(string value) => Regex.Match(value ?? "", @"^\{StaticResource ([\w.]+)\}").Groups[1].Value;

        void Template(XElement template, Type type, string where)
        {
            if (template == null || type == null)
                return;
            checkedTemplates.Add(Key(template) ?? where);
            foreach (XElement child in template.Elements())
                Walk(child, type, where);
        }

        void Walk(XElement e, Type at, string where)
        {
            string local = e.Name.LocalName;
            if (local.EndsWith(".Resources"))
                return;
            if (local == "DataTemplate")
            {
                Template(e, at, where);
                return;
            }
            Type context = at;
            XAttribute dataContext = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataContext");
            if (Bound(dataContext?.Value))
                context = Resolve(at, PathOf(dataContext.Value), where) ?? at;
            foreach (XAttribute attribute in e.Attributes())
            {
                if (attribute == dataContext || !Bound(attribute.Value))
                    continue;
                string path = PathOf(attribute.Value);
                if (path.Length == 0)
                    continue;
                Type type = Resolve(context, path, $"{where}/{local}.{attribute.Name.LocalName}");
                if (attribute.Name.LocalName == "ItemsSource")
                {
                    string key = StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ItemTemplate")?.Value);
                    XElement inline = e.Elements().FirstOrDefault(c => c.Name.LocalName == "ItemsControl.ItemTemplate")?.Elements().FirstOrDefault();
                    Template(key.Length > 0 ? templates.GetValueOrDefault(key) : inline, ItemOf(type), $"{where}/{path}[]");
                }
                if (attribute.Name.LocalName == "Content" && local == "ContentControl")
                    Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), type, $"{where}/{path}");
            }
            foreach (XElement child in e.Elements())
                if (child.Name.LocalName != "ItemsControl.ItemTemplate")
                    Walk(child, context, where);
        }

        Walk(view, Window, "FrontsWindow");
        Walk(XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripHeader.xaml"))).Root, typeof(FrontsViewModel), "StripHeader");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string key in new[] { "Counter", "KpiBox" })
            Assert.True(checkedTemplates.Contains(key), $"(the {key} template read against its type)");
        foreach (string bound in new[] { "CounterView.Symbol", "CorpsChip.PostureBack", "FrontRowView.FeedWarn", "FrontRowView.OursShare", "EventLine.TheirsVisibility", "ThreatLine.Rest",
                     "CorpsLineView.StrengthWidth", "RailLineView.Bad", "FrontFigure.WarnVisibility", "FrontDetailView.OpenEnabled", "FrontsViewModel.Help" })
            Assert.True(seen.Contains(bound), $"(read against its type: {bound})");
        Assert.True(checkedTemplates.Count >= 9, $"(the item templates read: {checkedTemplates.Count})");
    }
}

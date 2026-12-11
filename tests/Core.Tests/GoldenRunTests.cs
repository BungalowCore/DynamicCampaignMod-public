using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Campaign editor 1.1, P0, the guard harness) Each shipped playable campaign started and run three campaign days, so
// that moving data, texts and rule numbers out of the code is proved to change nothing the game does with them. The start is the real-map tests'
// (AlliedSuccessTests.AlliedSuccessesOnTheRealMaps): StateFactory and CampaignSim on the campaign as shipped, its default seed (no seed given:
// the campaign's own), Normal, Theatre Commander with the player's fleets, sectors and task forces on Automatic, the enemy's game master
// awake, the fog on, calm weather; here the new rules too (the start screen's default), so that war will and the land war run; and the rules
// TestRunner switches off for the older tests (the air pace, the area rule, time in grade, drawn commanders' traits) on, as in the game. A contact that
// stops the clock is left to the commanders when it is theirs (CommandBattles.Settle), else passed (TestWorld.Pass). Every 6 hours it records
// the messages told in those hours, each side's war will, every base's stocks, every group's place and state (each hull's fuel, damage, rounds
// and wing, each flight's weapons), the losses and kills logged and
// the battle reports made, and the land war's cells by holder: a hash a section a block (fixtures/golden/<campaign>.run.txt), the full text
// with DUMP_GOLDEN=<folder> (<campaign>.run.txt there), recorded again with RECORD_GOLDEN=1 (only for a change that is meant).
// The tutorial is not run: it is played through its lessons (LessonsDefinition), which hold the clock and the enemy (it has no Theatre
// Commander start of its own).
internal static class GoldenRunTests
{
    public const double Days = 3, BlockHours = 6;

    public static readonly (string Id, string Side)[] Campaigns =
    {
        ("atlantic_1972_hold_the_gap", "blue"), ("atlantic_1972_red_storm_rising", "red"), ("east_asia_1985", "blue"), ("pacific_1985_red_tide", "red"),
    };

    public static void EveryShippedCampaignRunsThreeDaysAsRecorded()
    {
        string dump = Environment.GetEnvironmentVariable(GoldenDefinitionTests.DumpVariable);
        var failures = new List<string>();
        foreach (var (id, side) in Campaigns)
        {
            var clock = Stopwatch.StartNew();
            var record = new TextRecord($"golden/{id}.run", GoldenDefinitionTests.RecordVariable);
            List<string> full = Run(id, side, record);
            Console.WriteLine($"    {id}: {Days} days in {clock.Elapsed.TotalSeconds:0.0} s");
            if (!string.IsNullOrEmpty(dump))
                GoldenDump.WriteDump(dump, $"{id}.run.txt", full);
            List<string> differences = record.Differences();
            if (differences.Count > 0)
                failures.Add($"{id}: {differences.Count} section(s) differ from fixtures/golden/{id}.run.txt, the first at {differences[0]}"
                             + $"{(differences.Count > 1 ? $"; then {string.Join("; ", differences.Skip(1).Take(5))}" : "")}{(differences.Count > 6 ? $"; and {differences.Count - 6} more" : "")}");
        }
        Assert.True(failures.Count == 0, string.Join(" | ", failures) + $" ({GoldenDefinitionTests.HowToSee("GoldenRun")})");
    }

    public static CampaignSim Start(string id, string side)
    {
        CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
        d.fogOfWar = true;
        IUnitCatalog catalog = RatingsTests.CatalogOf(d.start.Year < 1980 ? 1972 : 1985);
        var sim = new CampaignSim(StateFactory.Create(d, catalog, new StartOptions { PlayerSideId = side, NewRules = true }), RhythmTests.Nav(id), catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        state.Sectors ??= SectorMap.For(d);
        CommandTree tree = state.Command;
        tree.Sync(state);
        foreach (CommandNode n in tree.Nodes.Where(n => n.Level is CommandLevel.Fleet or CommandLevel.Sector or CommandLevel.TaskForce).ToList())
            tree.Set(n, Automation.Automatic);
        tree.Sync(state);
        return sim;
    }

    // The run, its sections added to `record` a block at a time; every line, for the dump.
    private static List<string> Run(string id, string side, TextRecord record)
    {
        // ((Campaign editor 1.1, P0) The game's run, not the old tests': TestRunner switches off the air pace, the
        // Career's area rule and time in grade, and drawn commanders' traits, all on in the game; on here, as StatisticsRunTests does, and
        // put back after.)
        bool area = Admiralty.AreaRule, pace = DynamicCampaignMod.Core.AI.AirPace.Enabled, grade = Promotions.TimeInGrade, traits = Commanders.DrawTraits;
        Admiralty.AreaRule = DynamicCampaignMod.Core.AI.AirPace.Enabled = Promotions.TimeInGrade = Commanders.DrawTraits = true;
        try
        {
            return RunAsTheGame(id, side, record);
        }
        finally
        {
            Admiralty.AreaRule = area;
            DynamicCampaignMod.Core.AI.AirPace.Enabled = pace;
            Promotions.TimeInGrade = grade;
            Commanders.DrawTraits = traits;
        }
    }

    private static List<string> RunAsTheGame(string id, string side, TextRecord record)
    {
        CampaignSim sim = Start(id, side);
        CampaignState state = sim.State;
        var full = new List<string>();
        var told = new HashSet<SideMessage>(ReferenceEqualityComparer.Instance);
        var logged = new HashSet<LogEntry>(ReferenceEqualityComparer.Instance);
        var reported = new HashSet<BattleReport>(ReferenceEqualityComparer.Instance);
        DateTime start = state.Now;
        for (int block = 1; block <= Days * 24 / BlockHours; block++)
        {
            DateTime until = start.AddHours(block * BlockHours);
            for (int guard = 0; state.Now < until && guard < 10000; guard++)
            {
                sim.Advance(state.Now.AddMinutes(30) < until ? state.Now.AddMinutes(30) : until);
                if (state.PendingEngagement is Engagement met && !(CommandBattles.Commanders(state, met) && CommandBattles.Settle(sim, met) != null))
                    TestWorld.Pass(sim);
                // (A merge waits on the player's panel, which no one opens here: let go, as the long runs do.)
                state.PendingMerge = null;
            }
            Assert.True(state.Now == until, $"{id}: the clock stopped at {state.Now:o} short of {until:o}");
            string at = $"h{block * BlockHours:00}";
            Section(record, full, $"{at} messages", Messages(state, told));
            Section(record, full, $"{at} war will", WarWill(state));
            Section(record, full, $"{at} stocks", Stocks(state));
            Section(record, full, $"{at} groups", Groups(state));
            Section(record, full, $"{at} losses", Losses(state, logged, reported));
            Section(record, full, $"{at} land", Land(state));
        }
        return full;
    }

    private static void Section(TextRecord record, List<string> full, string name, List<string> lines)
    {
        full.Add($"## {name}");
        full.AddRange(lines);
        record.Add(name, $"{lines.Count} lines, {GoldenDump.Hash(lines)}");
    }

    private static string N(double x) => x.ToString("R", CultureInfo.InvariantCulture);

    private static string At(GeoPoint p) => $"{N(p.Lat)},{N(p.Lon)}";

    private static string Q(string s) => GoldenDump.Scalar(s);

    private static string Counts(IEnumerable<KeyValuePair<string, int>> counts) =>
        "{" + string.Join(" ", counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}={c.Value}")) + "}";

    // What was told since the last block, in the order told.
    private static List<string> Messages(CampaignState state, HashSet<SideMessage> told)
    {
        var lines = new List<string>();
        foreach (SideMessage m in state.Messages)
            if (told.Add(m))
                lines.Add($"{m.At:o} {m.SideId} {m.Kind} {m.Level}{(m.Where is GeoPoint w ? " at " + At(w) : "")} mover {m.MoverId} base {m.BaseId} from {Q(m.From)}: {Q(m.Text)}");
        return lines;
    }

    private static List<string> WarWill(CampaignState state)
    {
        var lines = state.WarWill.Will.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => $"{w.Key} {N(w.Value)}").ToList();
        lines.Add($"changes {state.WarWill.Changes.Count} dropped {state.WarWill.Dropped}; victor {state.Victor ?? "none"} ended by {state.EndedBy}");
        return lines;
    }

    // Every base of the campaign, in its order: holder, ship and jet fuel, weapons by name.
    private static List<string> Stocks(CampaignState state)
    {
        var lines = new List<string>();
        foreach (BaseDefinition b in state.Definition.bases)
        {
            BaseStock s = state.Stocks.TryGetValue(b.id, out BaseStock stock) ? stock : null;
            lines.Add($"{b.id} held by {state.OwnerOf(b.id)}: "
                      + (s == null ? "no stock" : $"ship fuel {N(s.ShipFuelT)} jet fuel {N(s.JetFuelT)} "
                                                  + string.Join(" ", s.Ammo.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={a.Value}"))));
        }
        return lines;
    }

    // Every task force and flight by id: where, in port or at sea, its orders, route and ships or aircraft.
    private static List<string> Groups(CampaignState state)
    {
        var lines = new List<string>();
        string Mission(Mover m) => m.Mission == null ? "none" : string.Join("; ", GoldenDump.Lines(m.Mission, "mission"));
        string Route(Mover m) => string.Join(" ", m.Route.Select(r => At(r.Point)));
        foreach (TaskForce t in state.TaskForces.OrderBy(t => t.Id))
            lines.Add($"group {t.Id} {t.SideId} {Q(t.Name)} at {At(t.Position)} port {t.PortId ?? "at sea"} to {t.DestinationPortId} speed {N(t.SpeedKnots)} "
                      + $"convoy {t.Convoy != null} emcon {t.Emcon} rules {t.Rules} mission [{Mission(t)}] route [{Route(t)}] ships [{string.Join(" ", t.Ships.Select(h => $"{h.Id}:{h.UnitIni}"))}]");
        // (Each hull's fuel, damage, rounds aboard and carrier wing: a moved burn, damage or salvo number shows here
        // before any message, stock or sinking does.)
        foreach (TaskForce t in state.TaskForces.OrderBy(t => t.Id))
            foreach (Hull h in t.Ships)
                lines.Add($"hull {t.Id}/{h.Id} fuel {N(h.Fuel)} damage {N(h.Damage)} ammo {Counts(h.Ammo)}"
                          + (h.Wing == null ? "" : $" wing {Counts(h.Wing.Aircraft)} points {N(h.Wing.Points)} stores {Counts(h.Wing.Stores)}"));
        foreach (Flight f in state.Flights.OrderBy(f => f.Id))
            lines.Add($"flight {f.Id} {f.SideId} {Q(f.Name)} {f.UnitIni} x{f.Airframes.Count} squadron {f.SquadronId} at {At(f.Position)} fuel {N(f.FuelNm)} "
                      + $"returning {f.Returning} to {f.LandingBaseId} weapons {Counts(f.Weapons)} mission [{Mission(f)}] route [{Route(f)}]");
        return lines;
    }

    // The losses and kills logged, and the battle reports made, since the last block (the reports' losses of both sides).
    private static List<string> Losses(CampaignState state, HashSet<LogEntry> logged, HashSet<BattleReport> reported)
    {
        var lines = new List<string>();
        foreach (var (kind, log) in new[] { ("lost", state.Log.Losses), ("killed", state.Log.Kills) })
            foreach (LogEntry e in log)
                if (logged.Add(e))
                    lines.Add($"{kind} {e.When:o} {e.Kind} {e.Count} x {Q(e.Class)} {Q(e.Name)} {e.UnitIni} {e.Nation} at {Q(e.Place)} in {Q(e.Event)} by {Q(e.Credit)}");
        foreach (BattleReport r in state.Reports)
            if (reported.Add(r))
                lines.Add($"report {r.At:o} {Q(r.Where)} auto {r.AutoResolved} settled {Q(r.Settled)}: "
                          + string.Join(" | ", r.Sides.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => $"{s.Key} lost {string.Join(", ", s.Value.Lost)}")));
        lines.Add($"named hulls sunk {state.HullNamesSunk.Count}");
        return lines;
    }

    // The land war's cells held by another side than at the start, counted by holder.
    private static List<string> Land(CampaignState state)
    {
        var lines = new List<string> { $"started {state.Fronts.Started}" };
        lines.AddRange(state.Fronts.Owners.GroupBy(o => o.Value).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()} cells"));
        return lines;
    }
}

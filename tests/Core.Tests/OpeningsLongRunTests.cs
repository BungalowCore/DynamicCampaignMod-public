using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1) The opening weeks measured before a balance retune: one campaign from its start as a new game
// starts it (the new rules, Theatre Commander, every commander released: CommandPresets.ReleaseEverything, so the player's side is run by the
// same staff AI as the allies'; commanders drawn with their traits; the campaign's own weather), stepped as the long runs step it (10 minutes a
// step), every contact auto-resolved (ContactDefaults), every peace offer declined (WarEnding.FightOn) so the war runs the whole span. Nothing
// is asserted: what happened is written day by day to CSV files for the findings, per front, per side.
// DCM_OPENINGS=1 only. DCM_OPENINGS_CAMPAIGN the campaign id, DCM_OPENINGS_SEED the game's seed (StartOptions.GroupSeed: the group draws and the
// land war's dice), DCM_OPENINGS_DAYS the span (30), DCM_OPENINGS_OUT the folder, DCM_OPENINGS_LEVER a retune lever tried on a copy (Levers:
// the definition or a static changed in this process only, never the rules' files), its tag in the file names.
internal static class OpeningsLongRunTests
{
    // A retune lever: a name, what it changes on the run's copy of the campaign (the definition, before the state is made) or in the process.
    private static readonly Dictionary<string, Action<CampaignDefinition, double>> Levers = new Dictionary<string, Action<CampaignDefinition, double>>(StringComparer.OrdinalIgnoreCase);

    internal static void AddLever(string name, Action<CampaignDefinition, double> apply) => Levers[name] = apply;

    public static void OpeningWeeks()
    {
        if (Environment.GetEnvironmentVariable("DCM_OPENINGS") != "1")
            return;
        OpeningsLevers.Register();
        string id = Environment.GetEnvironmentVariable("DCM_OPENINGS_CAMPAIGN") ?? "atlantic_1972_hold_the_gap";
        int seed = int.TryParse(Environment.GetEnvironmentVariable("DCM_OPENINGS_SEED"), out int s) ? s : 101;
        double days = double.TryParse(Environment.GetEnvironmentVariable("DCM_OPENINGS_DAYS"), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 30;
        string outDir = Environment.GetEnvironmentVariable("DCM_OPENINGS_OUT") ?? Path.GetTempPath();
        string lever = Environment.GetEnvironmentVariable("DCM_OPENINGS_LEVER");
        string mode = (Environment.GetEnvironmentVariable("DCM_OPENINGS_MODE") ?? "tc").ToLowerInvariant();
        Assert.True(mode is "tc" or "career" or "buy", $"no mode {mode}");
        Run(id, seed, days, outDir, lever, mode);
    }

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Q(string v) => v == null ? "" : "\"" + v.Replace("\"", "'") + "\"";

    // (1.0.1: whether ships are removed) DCM_OPENINGS_MODE: "tc" (default) the run above; "career" the campaign started as a
    // new player starts a Career (the first start offered to the player's side's first nation with starts, its default pick: CareerStarts.
    // DefaultPick; his own command's groups kept sailing as the Career long run keeps them, GameMasterLongRunTests.Career; every contact of his
    // auto-resolved, another command's join refused (STAY OUT); a promotion that comes taken at its default post, a theatre post declined so
    // the allied fleets' replacements (AlliedWar, 1.0.1's "at once") stay on); "buy" Theatre Commander as "tc" with the player's side spending
    // its points on replacements each day (OpeningsBuyer), what is delivered released to its commanders as the preset released the rest. Each
    // mode also writes the game master's tally (OpeningsGameMasterTally: _gm.csv, _gmwhy.csv) and the player's points (_points.csv).
    // ((The statistics study) `stats`: the run as a statistics run (StatsOptions: the difficulty, the battles' forced winner, stopped once the
    // war is decided, its own file stem) with a StatsRecorder's files beside these; null: the openings run as it was.)
    internal static void Run(string id, int seed, double days, string outDir, string lever, string mode = "tc", StatsOptions stats = null)
    {
        StatsRecorder recorder = stats != null ? new StatsRecorder(stats) : null;
        var clock = Stopwatch.StartNew();
        string tag = string.IsNullOrEmpty(lever) ? "base" : lever.Replace('=', '_').Replace(':', '_').Replace(',', '+');
        if (mode != "tc")
            tag = string.IsNullOrEmpty(lever) ? mode : mode + "+" + tag;
        Directory.CreateDirectory(outDir);
        string stem = stats?.Stem ?? Path.Combine(outDir, $"{id}_s{seed}_{tag}");
        var dayRows = new List<string>();
        var frontRows = new List<string>();
        var events = new List<string>();
        var willRows = new List<string>();

        // The lever(s), "name=value[,name=value]": the definition's copy changed before the state is made; a static set here, put back after.
        var undo = new List<Action>();
        CampaignDefinition definition = GameMasterWorlds.Def(id);
        definition.fogOfWar = true;
        if (!string.IsNullOrEmpty(lever))
            foreach (string part in lever.Split(','))
            {
                string[] kv = part.Split('=');
                double value = kv.Length > 1 ? double.Parse(kv[1], CultureInfo.InvariantCulture) : 1;
                Assert.True(Levers.TryGetValue(kv[0], out var apply), $"no lever {kv[0]}");
                apply(definition, value);
            }
        undo.AddRange(OpeningsLevers.Undo);
        OpeningsLevers.Undo.Clear();

        Commanders.DrawTraits = true;
        IUnitCatalog catalog = new GameLikeCatalog(RatingsTests.CatalogOf(definition.start.Year < 1980 ? 1972 : 1985));
        var options = new StartOptions { NewRules = true, Mode = CampaignMode.TheatreCommander, GroupSeed = seed, Preset = stats != null ? CommandPreset.ReleaseBases : CommandPreset.ReleaseEverything,
                                         Difficulty = stats?.Difficulty ?? Difficulty.Normal };
        string careerLine = null;
        if (mode == "career")
        {
            // (The player's side as the start screen offers it by default; its first nation with a start, that nation's first start.)
            string side = definition.PlayerSide(null).id;
            string nation = CareerStarts.Nations(definition).FirstOrDefault(n => CareerStarts.SideOf(definition, n)?.id == side);
            Assert.True(nation != null, $"no Career start for {side}");
            // (A typical start: the first task force start offered (a submarine start is free and starts with no points), else the first.)
            CareerStartDefinition first = CareerStarts.For(definition, nation).FirstOrDefault(c => c.kind == CareerStartKind.Tf) ?? CareerStarts.For(definition, nation)[0];
            options = new StartOptions { NewRules = true, Mode = CampaignMode.Career, GroupSeed = seed, PlayerSideId = side, CareerStartId = first.id, CareerNation = nation,
                                         Difficulty = stats?.Difficulty ?? Difficulty.Normal };
            careerLine = $"career start {first.id} ({first.kind}, {nation}, side {side}): {first.name}";
        }
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, options), GameMasterWorlds.Nav(id), catalog);
        try
        {
            // ((Career) The default pick made against the new state, as the setup screen makes it (CareerStarts.DefaultPick with the state).)
            if (mode == "career")
            {
                CareerStartDefinition first = definition.careerStarts.Start(options.CareerStartId);
                sim.State.Command?.Sync(sim.State);
                CareerStarts.Pick pick = CareerStarts.DefaultPick(definition, catalog, first, options.CareerNation, sim.State);
                // (No default (its cheapest surface class three times refused): the first surface class of the start's catalogue that passes,
                // three, two or one of it, as a player would settle for.)
                var refusals = new List<string>();
                if (pick == null && first.kind == CareerStartKind.Tf)
                    foreach (CareerStarts.StartClass c in CareerStarts.Catalogue(definition, catalog, options.CareerNation).Where(c => !c.Submarine))
                    {
                        for (int n = Career.PostLeastShips; n >= 1 && pick == null; n--)
                        {
                            var tryPick = new CareerStarts.Pick();
                            tryPick.Units.AddRange(Enumerable.Repeat(c.Unit, n));
                            string no = CareerStarts.Refused(definition, catalog, first, options.CareerNation, tryPick, sim.State);
                            if (no == null)
                                pick = tryPick;
                            else if (refusals.Count < 6)
                                refusals.Add($"{n} x {c.Unit}: {no}");
                        }
                        if (pick != null)
                            break;
                    }
                Assert.True(pick != null, $"no pick for {first.id}: {string.Join(" | ", refusals)}");
                options.CareerPick = pick;
                careerLine += $"; pick {string.Join(" + ", pick.Units.Concat(pick.Squadrons))}";
            }
            string started = GameStart.Apply(sim, options);
            Assert.True(started == null, $"the start applied: {started}");
            CampaignState state = sim.State;
            state.Command?.Sync(state);
            var gm = new OpeningsGameMasterTally(sim);
            recorder?.Attach(sim);
            // ((The statistics study) The player who answers the Admiralty and follows his orders and operations, in both modes (StatsPlayer).)
            StatsPlayer script = stats != null ? new StatsPlayer(sim, stats.Force) : null;
            if (recorder != null)
                recorder.Player = script;
            var ownerAtStart = state.Definition.bases.ToDictionary(b => b.id, b => state.OwnerOf(b.id));
            OpeningsBuyer buyer = mode == "buy" ? new OpeningsBuyer(sim) : null;
            var pointRows = new List<string>();
            int pointsWas = state.PointsOf(state.PlayerSideId), battlePointsDay = 0, battlePointsAll = 0, earnedAll = 0, joins = 0, promotionsTaken = 0, promotionsDeclined = 0;
            var promotionLog = new List<string>();
            var reportsPaid = new HashSet<BattleReport>(state.Reports);
            if (careerLine != null)
                promotionLog.Add($"start post: {(state.Command?.PlayerNode is CommandNode startPost ? $"{startPost.Level} {Career.PostName(state, startPost)}" : "?")}, points {pointsWas}");
            string player = state.PlayerSideId;
            string[] sides = state.Definition.sides.Select(x => x.id).ToArray();
            LandFronts fronts = sim.Fronts;
            DateTime start = state.Now, end = start.AddDays(days);
            double Day(DateTime t) => (t - start).TotalDays;
            string Now() => F(Math.Round(Day(state.Now), 3));

            // The land war's events, tallied per front and side until the day's row.
            var taken = new Dictionary<(string Front, string Side), int>();
            var destroyed = new Dictionary<(string Front, string Side), int>();
            var arrived = new Dictionary<(string Front, string Side), int>();
            var destroyedWhy = new Dictionary<string, int>();
            void Add<TK>(Dictionary<TK, int> dd, TK k) => dd[k] = dd.TryGetValue(k, out int n) ? n + 1 : 1;
            if (fronts?.On == true)
            {
                fronts.CellTaken += (front, cell, side) => Add(taken, (front ?? "?", side));
                fronts.DivisionDestroyed += (front, div, why) =>
                {
                    Add(destroyed, (front ?? "?", div.SideId));
                    Add(destroyedWhy, $"{div.SideId}: {why}");
                    events.Add($"{id},{seed},{tag},{Now()},division_destroyed,{div.SideId},{Q(front)},{Q(div.Name + " / " + why)}");
                };
                fronts.DivisionArrived += (front, div) => Add(arrived, (front ?? "?", div.SideId));
            }

            // ((1.0.1 package 5) The game master's own troop convoys (R2; since d1f3b1a8 every one a "lift": its division ashore at its port, then
            // travelling on), watched each hour: each sailed, each gone with no division of its name ashore (sunk), each division of one brought
            // ashore; written as events and in the summary. The divisions' own travels: Travels, below.)
            var troopUnderway = new Dictionary<(string Entry, int Group), (TroopConvoyRecord Record, string Side)>();
            var troopUnits = new Dictionary<string, bool>(StringComparer.Ordinal);
            var troopTally = new Dictionary<(string Side, string What), int>();
            var troopSailed = new Dictionary<string, int>(StringComparer.Ordinal);
            void Troops()
            {
                if (state.Fronts == null)
                    return;
                foreach (FrontReinforcementDefinition entry in state.Definition.Reinforcements)
                {
                    if (!state.Fronts.Reinforcements.TryGetValue(entry.name, out FrontReinforcementState record))
                        continue;
                    // (One turned home (SupplyTroops: dispersed, or no port of its left) gives its count back: Sailed down by one, its division
                    // sails again under the same name; so the gone ones beyond the count given back were sunk.)
                    int sailedBefore = troopSailed.TryGetValue(entry.name, out int sb) ? sb : 0, newOnes = 0;
                    foreach (TroopConvoyRecord u in record.Underway)
                        if (!troopUnderway.ContainsKey((entry.name, u.GroupId)))
                        {
                            newOnes++;
                            troopUnderway[(entry.name, u.GroupId)] = (u, entry.side);
                            troopUnits[u.Unit ?? ""] = u.Lift;
                            Add(troopTally, (entry.side, u.Lift ? "lift_sailed" : "convoy_sailed"));
                            events.Add($"{id},{seed},{tag},{Now()},troop_sailed,{entry.side},{Q(entry.name)},{Q($"{u.Unit} {(u.Lift ? "sea lift" : "convoy")} {entry.from} to {u.ToBaseId}")}");
                        }
                    int givenBack = Math.Max(0, sailedBefore + newOnes - record.Sailed);
                    foreach (var k in troopUnderway.Keys.Where(k => k.Entry == entry.name && !record.Underway.Any(u => u.GroupId == k.Group)).ToList())
                    {
                        (TroopConvoyRecord u, string side) = troopUnderway[k];
                        troopUnderway.Remove(k);
                        bool came = record.Credits.Any(c => c.Unit == u.Unit) || state.Fronts.Divisions.Any(v => v.Name == u.Unit);
                        string how = came ? "arrived" : givenBack-- > 0 ? "home" : "sunk";
                        Add(troopTally, (side, (u.Lift ? "lift_" : "convoy_") + how));
                        events.Add($"{id},{seed},{tag},{Now()},troop_{how},{side},{Q(entry.name)},{Q($"{u.Unit} {(u.Lift ? "sea lift" : "convoy")} to {u.ToBaseId}")}");
                    }
                    troopSailed[entry.name] = record.Sailed;
                }
            }
            if (fronts?.On == true)
                fronts.DivisionArrived += (front, div) =>
                {
                    if (div.Name != null && troopUnits.TryGetValue(div.Name, out bool lift))
                    {
                        Add(troopTally, (div.SideId, lift ? "lift_ashore" : "convoy_ashore"));
                        events.Add($"{id},{seed},{tag},{Now()},{(lift ? "lift_ashore" : "convoy_ashore")},{div.SideId},{Q(front)},{Q(div.Name)}");
                    }
                };

            // ((1.0.1 package 5: divisions spawned and moved around as in HoI4) The divisions' travels (Sim/Fronts/LandBattle.Travel.cs),
            // watched each hour against FrontState.Voyages, per side and day: spawned on home ground or at a port (straight aboard), embarked
            // (any going to sea), at sea (at the day's row), landed, lost at sea, and the transfers by sea (an embarked division of no
            // reinforcement schedule's: the commanders moving it between fronts). The game master's own convoys stay in the tally above.)
            var travel = new Dictionary<(string Side, string What), int>();
            var travelAll = new Dictionary<(string Side, string What), int>();
            string[] travelKinds = { "spawned_home", "spawned_port", "embarked", "at_sea", "landed", "lost_at_sea", "sea_transfers" };
            var atSeaWas = new Dictionary<string, DivisionVoyage>(StringComparer.Ordinal);
            var onMapWas = new HashSet<string>(state.Fronts?.Divisions.Select(v => v.Id) ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var arrivedSince = new HashSet<string>(StringComparer.Ordinal);
            List<string> schedules = state.Definition.Regions.SelectMany(r => r.reinforcements ?? new List<FrontReinforcementDefinition>()).Select(e => e.name + " ").ToList();
            bool Scheduled(string name) => name != null && schedules.Any(p => name.StartsWith(p, StringComparison.Ordinal));
            void Travelled(string side, string what, string detail)
            {
                Add(travel, (side, what));
                Add(travelAll, (side, what));
                events.Add($"{id},{seed},{tag},{Now()},{what},{side},travel,{Q(detail)}");
            }
            if (fronts?.On == true)
                fronts.DivisionArrived += (front, div) => arrivedSince.Add(div.Id);

            // ((1.0.1 package 5: escorts lost; warships and transports lost per side) Every convoy's ships looked at around each step:
            // a ship gone from a convoy that is still there was lost (its frigate an escort; a troop convoy's other ships transports, a supply
            // convoy's merchants); a convoy gone whole while at sea and outbound, with its side losing ships in a battle of that step, was sunk
            // whole ("gone in battle"; one gone otherwise: dispersed or home, not counted). Warships lost: the side's ships lost in the battles'
            // reports less the transports and merchants among them.)
            var convoyLoss = new Dictionary<(string Side, string What), int>();
            var convoyWas = new List<(int Id, string Side, bool Troops, int Escort, List<int> Hulls, bool Outbound, bool AtSea)>();
            var lossReportsSeen = new HashSet<BattleReport>(state.Reports);
            void ConvoysBefore()
            {
                convoyWas.Clear();
                foreach (TaskForce t in state.TaskForces)
                    if (t.Convoy != null && t.Ships.Count > 0)
                        convoyWas.Add((t.Id, t.SideId, t.Convoy.Troops, t.Convoy.EscortId, t.Ships.Select(h => h.Id).ToList(), t.Convoy.Phase == ConvoyPhase.Outbound, t.AtSea));
            }
            void ConvoysAfter()
            {
                var losing = new HashSet<string>(StringComparer.Ordinal);
                foreach (BattleReport r in state.Reports)
                    if (lossReportsSeen.Add(r))
                        foreach (SideResult sr in r.Sides.Values)
                            if (sr.ShipsLost > 0)
                                losing.Add(sr.SideId);
                foreach (var c in convoyWas)
                {
                    TaskForce now = state.TaskForces.FirstOrDefault(t => t.Id == c.Id);
                    IEnumerable<int> gone;
                    if (now != null)
                        gone = c.Hulls.Where(h => !now.Ships.Any(s => s.Id == h));
                    else if (c.AtSea && c.Outbound && losing.Contains(c.Side))
                        gone = c.Hulls;
                    else
                    {
                        Add(convoyLoss, (c.Side, c.Troops ? "troop_convoys_gone_otherwise" : "supply_convoys_gone_otherwise"));
                        continue;
                    }
                    foreach (int h in gone)
                        Add(convoyLoss, (c.Side, h == c.Escort ? (c.Troops ? "troop_escorts" : "supply_escorts") : c.Troops ? "transports" : "merchants"));
                }
            }
            void Travels()
            {
                if (state.Fronts == null)
                    return;
                var atSea = state.Fronts.Voyages.GroupBy(v => v.Division.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                var onMap = new HashSet<string>(state.Fronts.Divisions.Select(v => v.Id), StringComparer.Ordinal);
                // (Spawned on home ground: new on the map this hour, not come ashore from a voyage, a schedule's and no game master's convoy's.)
                foreach (DivisionState div in state.Fronts.Divisions.Where(v => arrivedSince.Contains(v.Id) && !onMapWas.Contains(v.Id) && !atSeaWas.ContainsKey(v.Id)
                                                                          && Scheduled(v.Name) && !troopUnits.ContainsKey(v.Name)))
                    Travelled(div.SideId, "spawned_home", $"{div.Name} at {div.CellId} ({fronts.FrontOf(fronts.Map.Cell(div.CellId))})");
                foreach (DivisionVoyage v in atSea.Values.Where(v => !atSeaWas.ContainsKey(v.Division.Id)))
                {
                    DivisionState div = v.Division;
                    bool wasAshore = onMapWas.Contains(div.Id), spawnedThisHour = arrivedSince.Contains(div.Id) && !wasAshore;
                    if (!wasAshore && !spawnedThisHour)
                        Travelled(div.SideId, "spawned_port", $"{div.Name} at {v.FromBaseId}");
                    else if (spawnedThisHour && Scheduled(div.Name))
                        Travelled(div.SideId, "spawned_home", $"{div.Name} (embarked the same hour)");
                    Travelled(div.SideId, "embarked", $"{div.Name} {v.FromBaseId} to {v.ToBaseId}");
                    if (wasAshore && !Scheduled(div.Name))
                        Travelled(div.SideId, "sea_transfers", $"{div.Name} {v.FromBaseId} to {v.ToBaseId}");
                }
                foreach (var gone in atSeaWas.Where(kv => !atSea.ContainsKey(kv.Key)))
                    Travelled(gone.Value.Division.SideId, onMap.Contains(gone.Key) ? "landed" : "lost_at_sea", $"{gone.Value.Division.Name} for {gone.Value.ToBaseId}");
                atSeaWas.Clear();
                foreach (var kv in atSea)
                    atSeaWas[kv.Key] = kv.Value;
                // ((Package 5: spawned_home stood at 8-12 a side every day, spawned_port at 0) The hour's sets moved on: what is
                // on the map now, and the arrivals seen (before, every division ever arrived counted as spawned again).)
                onMapWas.Clear();
                onMapWas.UnionWith(onMap);
                arrivedSince.Clear();
                onMapWas.Clear();
                onMapWas.UnionWith(onMap);
                arrivedSince.Clear();
            }

            // Key cities (the land map's cell under each) and bases: their holders, watched each hour.
            var cities = new List<(string Name, LandCell Cell)>();
            if (fronts?.On == true)
                foreach (KeyCityDefinition c in state.Definition.AllKeyCities())
                    if (fronts.Map.CellAt(c.lat, c.lon) is LandCell cell)
                        cities.Add((c.name, cell));
            var cityOwner = cities.ToDictionary(c => c.Name, c => fronts.OwnerOf(c.Cell));
            var baseOwner = state.Definition.bases.ToDictionary(b => b.id, b => state.OwnerOf(b.id));
            var frontWon = new Dictionary<string, string>();
            var seenReports = new HashSet<BattleReport>(state.Reports);
            var railCutsSeen = new HashSet<string>(StringComparer.Ordinal);
            var shipsLost = sides.ToDictionary(x => x, x => 0);
            var airLost = sides.ToDictionary(x => x, x => 0);
            var landingsOk = sides.ToDictionary(x => x, x => 0);
            var landingsFailed = sides.ToDictionary(x => x, x => 0);
            int battles = 0, willChangesSeen = state.WarWill.Dropped + state.WarWill.Changes.Count;
            var willByKind = new Dictionary<(string Side, WarWillCause Kind), double>();
            bool pressureLogged = false, talksLogged = false, decidedLogged = false;
            var pressureSeen = new HashSet<string>();
            int offers = 0;
            // The fronts written each day: every front key both sides held cells of at the start, or have held since.
            var frontIds = new SortedSet<string>(StringComparer.Ordinal);
            void NoteFronts()
            {
                if (fronts?.On != true)
                    return;
                foreach (LandFronts.FrontKey k in fronts.Keys)
                    if (sides.All(x => fronts.HeldIn(k.Id, x) > 0))
                        frontIds.Add(k.Id);
            }
            NoteFronts();
            var startHeld = frontIds.ToDictionary(f => f, f => sides.ToDictionary(x => x, x => fronts.HeldIn(f, x)));

            void Watch()
            {
                Troops();
                Travels();
                foreach (var c in cities)
                {
                    string now = fronts.OwnerOf(c.Cell);
                    if (now != cityOwner[c.Name])
                    {
                        events.Add($"{id},{seed},{tag},{Now()},city,{now},{Q(fronts.FrontOf(c.Cell))},{Q($"{c.Name} from {cityOwner[c.Name]}")}");
                        cityOwner[c.Name] = now;
                    }
                }
                foreach (BaseDefinition b in state.Definition.bases)
                {
                    string now = state.OwnerOf(b.id);
                    if (now != baseOwner[b.id])
                    {
                        events.Add($"{id},{seed},{tag},{Now()},base,{now},{Q(b.kind.ToString())},{Q($"{b.name} ({b.id}) from {baseOwner[b.id]}")}");
                        baseOwner[b.id] = now;
                    }
                }
                foreach (LandFrontState f in state.Fronts.Fronts)
                    if (f.WonBy != null && !frontWon.ContainsKey(f.Id))
                    {
                        frontWon[f.Id] = f.WonBy;
                        events.Add($"{id},{seed},{tag},{Now()},front_won,{f.WonBy},{Q(f.Id)},{Q(fronts?.FrontName(f.Id))}");
                    }
                // (Each rail cut as it comes: the node and the side holding it, struck.)
                foreach (var cut in state.Fronts.RailCuts)
                    if (railCutsSeen.Add($"{cut.Key}@{cut.Value.Ticks}"))
                    {
                        RailNodeDefinition node = state.Definition.landWar?.rail?.nodes.FirstOrDefault(n => n.id == cut.Key);
                        string holder = node != null && fronts?.On == true ? fronts.OwnerOf(fronts.Map.CellAt(node.lat, node.lon)) : null;
                        events.Add($"{id},{seed},{tag},{Now()},rail_cut,{holder},{Q(cut.Key)},{Q($"until {F(Math.Round(Day(cut.Value), 2))}")}");
                    }
                foreach (BattleReport r in state.Reports)
                    if (seenReports.Add(r))
                    {
                        foreach (SideResult sr in r.Sides.Values)
                        {
                            if (shipsLost.ContainsKey(sr.SideId))
                            {
                                shipsLost[sr.SideId] += sr.ShipsLost;
                                airLost[sr.SideId] += sr.AircraftLost;
                            }
                        }
                        if (r.Landing != null)
                        {
                            // The side that landed: the report's words say "taken" for a landing that took its place.
                            bool ok = r.Landing.IndexOf("taken", StringComparison.OrdinalIgnoreCase) >= 0 && r.Landing.IndexOf("thrown back", StringComparison.OrdinalIgnoreCase) < 0;
                            events.Add($"{id},{seed},{tag},{Now()},landing,{(ok ? "ok" : "failed")},{Q(r.Where)},{Q(r.Landing)}");
                        }
                    }
                List<WarWillChange> changes = state.WarWill.Changes;
                int total = state.WarWill.Dropped + changes.Count;
                for (int i = Math.Max(0, changes.Count - (total - willChangesSeen)); i < changes.Count; i++)
                {
                    WarWillChange c = changes[i];
                    var k = (c.SideId, c.Kind);
                    willByKind[k] = willByKind.TryGetValue(k, out double v) ? v + c.Amount : c.Amount;
                    if (Math.Abs(c.Amount) >= 15)
                        events.Add($"{id},{seed},{tag},{F(Math.Round(Day(c.When), 3))},will,{c.SideId},{c.Kind},{Q($"{F(c.Amount)} -> {F(c.After)}: {c.Cause}")}");
                }
                willChangesSeen = total;
                foreach (string side in state.WarWill.PressureReached)
                    if (pressureSeen.Add(side))
                        events.Add($"{id},{seed},{tag},{Now()},pressure,{side},,");
                if (state.WarWill.TalksOpen && !talksLogged)
                {
                    talksLogged = true;
                    events.Add($"{id},{seed},{tag},{Now()},talks,,,");
                }
                if (state.WarWill.Offer != null)
                {
                    offers++;
                    events.Add($"{id},{seed},{tag},{Now()},offer,{state.WarWill.Offer.SideId},{state.WarWill.Offer.Kind},");
                    WarEnding.FightOn(state);
                }
                if (state.Decided && !decidedLogged)
                {
                    decidedLogged = true;
                    events.Add($"{id},{seed},{tag},{Now()},war_decided,{state.Victor},{state.EndedBy},{Q(state.OverrunWhat)}");
                }
                _ = pressureLogged;
            }

            void DayRow()
            {
                NoteFronts();
                int dayNo = (int)Math.Round(Day(state.Now));
                var cells = sides.ToDictionary(x => x, x => fronts?.On == true ? fronts.Owner.Count(o => o == fronts.SideIndex(x)) : 0);
                var divs = sides.ToDictionary(x => x, x => state.Fronts.Divisions.Where(v => v.SideId == x).ToList());
                var bases = sides.ToDictionary(x => x, x => state.Definition.bases.Count(b => state.OwnerOf(b.id) == x));
                string row = $"{id},{seed},{tag},{dayNo},{player}";
                foreach (string x in sides.OrderBy(v => v, StringComparer.Ordinal))
                    row += $",{F(WarWill.Of(state, x))},{cells[x]},{divs[x].Count},{F(divs[x].Sum(v => LandBattle.Size(v) * v.Strength / 100))},{bases[x]},{shipsLost[x]},{airLost[x]},"
                           + $"{state.TaskForces.Count(t => t.SideId == x && t.Convoy == null && t.Ships.Count > 0)},{state.TaskForces.Where(t => t.SideId == x && t.Convoy?.Troops != true).Sum(t => t.Ships.Count)},"
                           + $"{state.Squadrons.Where(q => q.SideId == x).Sum(q => q.Airframes.Count)},"
                           // ((Package 5) The troop convoys' ships (transports and their frigates) in a column of their own: the ships stay comparable.)
                           + $"{state.TaskForces.Where(t => t.SideId == x && t.Convoy?.Troops == true).Sum(t => t.Ships.Count)}";
                row += $",{battles},{state.WarWill.TalksOpen},{state.Decided},{(state.Decided ? state.EndedBy.ToString() : "")},{state.Victor}";
                // ((1.0.1 package 5) The day's travels, per side (Travels; at_sea the count at the row), after the old columns.)
                foreach (string x in sides.OrderBy(v => v, StringComparer.Ordinal))
                    foreach (string what in travelKinds)
                        row += "," + (what == "at_sea" ? state.Fronts?.Voyages.Count(v => v.Division.SideId == x) ?? 0 : travel.TryGetValue((x, what), out int n) ? n : 0);
                travel.Clear();
                dayRows.Add(row);
                foreach (string f in frontIds)
                {
                    string fr = $"{id},{seed},{tag},{dayNo},{f},{Q(fronts.FrontName(f))},{fronts.Key(f).Cells.Count}";
                    foreach (string x in sides.OrderBy(v => v, StringComparer.Ordinal))
                    {
                        List<DivisionState> on = state.Fronts.Divisions.Where(v => v.SideId == x && fronts.Map.Cell(v.CellId) is LandCell c && fronts.FrontOf(c) == f).ToList();
                        // (The air over the front against this side now, its aircraft summed (FrontEffects.Air), the other effects' lowest factor;
                        // its divisions' mean organisation as a share of full; its territorials there.)
                        List<FrontEffect> against = state.Fronts.Effects.Where(e => e.SideId == x && e.FrontId == f && e.Until > state.Now).ToList();
                        int air = against.Where(e => e.Kind == FrontEffects.Air).Sum(e => e.Aircraft);
                        double other = against.Where(e => e.Kind != FrontEffects.Air).Select(e => e.Factor).DefaultIfEmpty(1).Min();
                        double org = on.Count == 0 ? 0 : on.Average(v => fronts.Battle != null && fronts.Battle.FullOrganisation(v) > 0 ? v.Organisation / fronts.Battle.FullOrganisation(v) : 0);
                        fr += $",{fronts.HeldIn(f, x)},{on.Count},{F(on.Sum(v => LandBattle.Size(v) * v.Strength / 100))},{F(fronts.Battle?.SupplyOf(f, x) ?? 0)},{fronts.Battle?.PostureOf(f, x)},"
                              + $"{(taken.TryGetValue((f, x), out int t1) ? t1 : 0)},{(destroyed.TryGetValue((f, x), out int t2) ? t2 : 0)},{(arrived.TryGetValue((f, x), out int t3) ? t3 : 0)},"
                              + $"{air},{F(other)},{F(org)},{on.Count(v => v.Territorial)}";
                    }
                    frontRows.Add(fr);
                }
                taken.Clear();
                destroyed.Clear();
                arrived.Clear();
                foreach (var kv in willByKind)
                    willRows.Add($"{id},{seed},{tag},{dayNo},{kv.Key.Side},{kv.Key.Kind},{F(kv.Value)}");
                willByKind.Clear();
            }

            // (The player's points each day: in hand, earned (the change plus what was spent), what battles paid him (the reports' points, after
            // Career.Earns), spent, ordered, delivered; his renown, rank and post.)
            void PointsRow()
            {
                int dayNo = (int)Math.Round(Day(state.Now));
                foreach (BattleReport r in state.Reports)
                    if (reportsPaid.Add(r) && r.Sides.TryGetValue(player, out SideResult mine))
                        battlePointsDay += mine.Points;
                int now = state.PointsOf(player), spent = buyer?.SpentToday ?? 0, earned = now - pointsWas + spent;
                earnedAll += dayNo == 0 ? 0 : earned;
                battlePointsAll += battlePointsDay;
                CommandNode post = state.Command?.PlayerNode;
                pointRows.Add($"{id},{seed},{tag},{dayNo},{player},{now},{(dayNo == 0 ? 0 : earned)},{battlePointsDay},{spent},{buyer?.ShipsOrderedToday ?? 0},{buyer?.AircraftOrderedToday ?? 0},"
                              + $"{buyer?.ShipsDeliveredToday ?? 0},{buyer?.AircraftDeliveredToday ?? 0},{buyer?.Owed ?? 0},{state.RenownOf(player)},{PlayerCommander.RankIndex(state)},"
                              + $"{Q(post == null ? "theatre (TC)" : $"{post.Level} {Career.PostName(state, post)}")}");
                pointsWas = now;
                battlePointsDay = 0;
            }

            // ((Career) Promotions that came by themselves: taken at the default post, a theatre post declined (the allied fleets' replacements
            // run below the theatre only, AlliedWar.On); any other paper read.)
            void Papers()
            {
                if (state.CareerProgress == null)
                    return;
                foreach (CareerPaper paper in state.CareerProgress.Papers.ToList())
                {
                    if (paper.Kind == CareerPaperKind.Promotion)
                    {
                        PostOffer offer = paper.Offers.Count > paper.Default && paper.Default >= 0 ? paper.Offers[paper.Default] : paper.Offers.FirstOrDefault();
                        if (offer == null || offer.Level == CommandLevel.Theatre && script == null)
                        {
                            Promotions.Decline(state, paper);
                            promotionsDeclined++;
                            promotionLog.Add($"day {F(Math.Round(Day(state.Now), 2))} declined rank {paper.Rank} ({offer?.Level})");
                            continue;
                        }
                        string refused = Promotions.Choose(state, catalog, paper, paper.Default);
                        state.Command.Sync(state);
                        // (Inside his new post, its commanders run what is under them, as Release everything would.)
                        CommandPresets.Apply(state, script != null ? CommandPreset.ReleaseBases : CommandPreset.ReleaseEverything);
                        state.Command.Sync(state);
                        promotionsTaken++;
                        promotionLog.Add($"day {F(Math.Round(Day(state.Now), 2))} rank {paper.Rank}: {(refused ?? (state.Command.PlayerNode is CommandNode n ? $"{n.Level} {Career.PostName(state, n)}" : "?"))}");
                    }
                    else
                    {
                        promotionLog.Add($"day {F(Math.Round(Day(state.Now), 2))} {paper.Kind}: {paper.Why}");
                        Promotions.Read(state, paper);
                    }
                }
            }

            // ((Career) His own command's groups under his direct control kept sailing (GameMasterLongRunTests.Career's script): out of port, a
            // new 250 nm course when none.)
            void KeepSailing()
            {
                CommandTree tree = state.Command;
                foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == player && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(state, t) && !tree.Automatic(t.Id)).OrderBy(t => t.Id).ToList())
                {
                    if (!t.AtSea && sim.Orders.Sortie(t) != null)
                        continue;
                    if (t.Route.Count > 0)
                        continue;
                    GeoPoint from = t.Position;
                    GeoPoint? next = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(from, (t.Id * 37 + i * 15) % 360, 250))
                        .Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Cast<GeoPoint?>().FirstOrDefault();
                    if (next != null)
                        sim.Orders.SetCourse(t, next.Value, append: false, enterPort: false);
                }
            }

            DayRow();
            recorder?.DayRow(0);
            gm.Day($"{id},{seed},{tag}", 0);
            PointsRow();
            if (script != null)
                script.Hour();
            else if (mode == "career")
                KeepSailing();
            DateTime nextDay = start.AddDays(1), nextWatch = start.AddHours(1);
            while (state.Now < end && !(stats?.StopWhenDecided == true && state.Decided))
            {
                if (mode == "career")
                    Papers();
                ConvoysBefore();
                sim.Advance(state.Now.AddMinutes(10));
                // ((Career) Another command's battle with his units in reach: STAY OUT, settled by its commanders without his units.)
                // ((The statistics study) The active captain joins it: fought below with his units in it.)
                if (mode == "career" && script == null && state.PendingEngagement is Engagement other && !CommandBattles.PlayersBattle(state, other) && CommandBattles.JoinAsked(sim, other))
                {
                    joins++;
                    if (CommandBattles.Settle(sim, other) is string how)
                        sim.OnCommanderSettled(other, how);
                    state.PendingEngagement = null;
                }
                if (state.PendingEngagement is Engagement contact)
                {
                    if (contact.Landing is Landing landing && !landing.Approach)
                        events.Add($"{id},{seed},{tag},{Now()},landing_contact,{landing.AttackerSideId},{Q(landing.BaseId ?? "beach")},{Q(landing.Ashore ? "ashore" : landing.Beach ? "beach" : "assault")}");
                    Deployment deployment = ContactDefaults.Preset(sim, contact);
                    if (!ContactDefaults.Empty(deployment))
                    {
                        BattlePlan plan = ContactDefaults.Plan(sim, contact, deployment);
                        AutoResolve.Outcome outcome = ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(contact) ^ seed);
                        ContactDefaults.Apply(sim, plan, outcome);
                        battles++;
                    }
                    else if (contact.Landing != null && !state.IsPlayerSide(contact.Landing.AttackerSideId))
                    {
                        sim.Invasions.LeaveToGarrison(contact);
                        battles++;
                    }
                    state.PendingEngagement = null;
                }
                ConvoysAfter();
                state.PendingMerge = null;
                sim.Held = false;
                gm.Step();
                buyer?.Step();
                recorder?.Step();
                if (state.Now >= nextWatch || state.WarWill.Offer != null)
                {
                    Watch();
                    if (script != null)
                        script.Hour();
                    else if (mode == "career")
                        KeepSailing();
                    nextWatch = state.Now.AddHours(1);
                }
                if (state.Now >= nextDay)
                {
                    Watch();
                    DayRow();
                    recorder?.DayRow((int)Math.Round(Day(state.Now)));
                    gm.Day($"{id},{seed},{tag}", (int)Math.Round(Day(state.Now)));
                    PointsRow();
                    if (buyer != null)
                    {
                        buyer.NewDay();
                        buyer.Buy();
                        // (What was delivered released to its commanders, as the preset released the rest.)
                        state.Command.Sync(state);
                        CommandPresets.Apply(state, script != null ? CommandPreset.ReleaseBases : CommandPreset.ReleaseEverything);
                        state.Command.Sync(state);
                    }
                    nextDay = nextDay.AddDays(1);
                    if (stats == null)
                        Console.WriteLine($"    {id} s{seed} {tag} day {(int)Math.Round(Day(state.Now))}: {fronts?.Summary()} ({clock.Elapsed.TotalMinutes:0.0} min)");
                }
            }
            string head = "campaign,seed,lever,day,player";
            foreach (string x in sides.OrderBy(v => v, StringComparer.Ordinal))
                head += $",{x}_will,{x}_cells,{x}_divs,{x}_divstr,{x}_bases,{x}_ships_lost,{x}_air_lost,{x}_groups,{x}_ships,{x}_airframes,{x}_transports";
            head += ",battles,talks,decided,ended_by,victor";
            foreach (string x in sides.OrderBy(v => v, StringComparer.Ordinal))
                foreach (string what in travelKinds)
                    head += $",{x}_{what}";
            File.WriteAllLines(stem + "_days.csv", new[] { head }.Concat(dayRows));
            string fhead = "campaign,seed,lever,day,front,name,front_cells";
            foreach (string x in sides.OrderBy(v => v, StringComparer.Ordinal))
                fhead += $",{x}_cells,{x}_divs,{x}_divstr,{x}_supply,{x}_posture,{x}_cells_taken,{x}_divs_destroyed,{x}_divs_arrived,{x}_air_against,{x}_other_effect,{x}_org,{x}_territorials";
            File.WriteAllLines(stem + "_fronts.csv", new[] { fhead }.Concat(frontRows));
            File.WriteAllLines(stem + "_events.csv", new[] { "campaign,seed,lever,day,kind,side,what,detail" }.Concat(events));
            File.WriteAllLines(stem + "_will.csv", new[] { "campaign,seed,lever,day,side,kind,amount" }.Concat(willRows));
            File.WriteAllLines(stem + "_gm.csv", new[] { OpeningsGameMasterTally.DayHead }.Concat(gm.DayRows));
            File.WriteAllLines(stem + "_gmwhy.csv", new[] { OpeningsGameMasterTally.WhyHead }.Concat(gm.WhyRows));
            File.WriteAllLines(stem + "_points.csv", new[] { "campaign,seed,lever,day,player,points,earned,battle_points,spent,ships_ordered,aircraft_ordered,ships_delivered,aircraft_delivered,owed,renown,rank,post" }.Concat(pointRows));
            var extra = new List<string>
            {
                $"game master: " + string.Join("; ", gm.PlacedShips.Keys.Union(gm.LeftShips.Keys).Union(gm.OtherShips.Keys).Distinct().Select(x =>
                    $"{x} placed {(gm.PlacedShips.TryGetValue(x, out int a) ? a : 0)} ships, other added {(gm.OtherShips.TryGetValue(x, out int b) ? b : 0)}, left {(gm.LeftShips.TryGetValue(x, out int c) ? c : 0)}")),
                $"points: earned {earnedAll}, of it battles {battlePointsAll}, in hand at the end {state.PointsOf(player)}",
            };
            extra.AddRange(gm.EndLines(ownerAtStart));
            extra.Add("troop convoys: " + string.Join("; ", sides.Select(x => $"{x} " + string.Join(", ",
                new[] { "convoy_sailed", "convoy_arrived", "convoy_home", "convoy_sunk", "convoy_ashore", "lift_sailed", "lift_arrived", "lift_home", "lift_sunk", "lift_ashore" }
                    .Select(w => $"{w} {(troopTally.TryGetValue((x, w), out int n) ? n : 0)}")))));
            extra.Add("ships lost: " + string.Join("; ", sides.Select(x =>
            {
                int Of(string w) => convoyLoss.TryGetValue((x, w), out int n) ? n : 0;
                return $"{x} warships {shipsLost[x] - Of("transports") - Of("merchants")}, transports {Of("transports")}, troop_escorts {Of("troop_escorts")}, "
                       + $"merchants {Of("merchants")}, supply_escorts {Of("supply_escorts")}, troop_convoys_gone_otherwise {Of("troop_convoys_gone_otherwise")}, "
                       + $"supply_convoys_gone_otherwise {Of("supply_convoys_gone_otherwise")}";
            })));
            extra.Add("divisions' travels: " + string.Join("; ", sides.Select(x => $"{x} " + string.Join(", ",
                travelKinds.Select(w => w == "at_sea" ? $"at sea at the end {state.Fronts?.Voyages.Count(v => v.Division.SideId == x) ?? 0}"
                                                      : $"{w} {(travelAll.TryGetValue((x, w), out int n) ? n : 0)}")))));
            if (careerLine != null)
                extra.Add($"{careerLine}; joins refused {joins}; promotions taken {promotionsTaken}, declined {promotionsDeclined}; allied deliveries {state.Command?.Allied?.Delivered.Count ?? 0}: {string.Join(" | ", promotionLog)}");
            if (buyer != null)
                extra.Add($"bought: lost {buyer.ShipsLost} ships / {buyer.AircraftLost} aircraft; ordered {buyer.ShipsOrdered} ships ({buyer.Substitutes} substitutes) / {buyer.AircraftOrdered} aircraft for {buyer.Spent}; "
                          + $"delivered {buyer.ShipsDelivered} ships / {buyer.AircraftDelivered} aircraft; unorderable {buyer.Unorderable}; still owed {buyer.Owed}\n  " + string.Join("\n  ", buyer.Log));
            File.WriteAllLines(stem + "_summary.txt", new[]
            {
                $"{id} seed {seed} lever {tag}: {days} days in {clock.Elapsed.TotalMinutes:0.0} min, {battles} battles, offers {offers}, player {player}",
            }.Concat(extra).Concat(new[]
            {
                $"start fronts: {string.Join("; ", startHeld.Select(kv => $"{kv.Key} {string.Join("/", kv.Value.Select(v => $"{v.Key} {v.Value}"))}"))}",
                $"divisions destroyed by why: {string.Join("; ", destroyedWhy.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"))}",
            }).Concat(sides.SelectMany(x => sim.AI.Memory(x).Landings.Concat(sim.AI.Memory(x).Distractions)
                .Select(l => $"game master landing {x}: {l.Kind} {l.Place()} {l.Battalions} bn, {l.Escorts} escorts, decided d{F(Math.Round(Day(l.DecidedAt), 2))}, "
                             + $"sail d{(l.SailAt == default ? "-" : F(Math.Round(Day(l.SailAt), 2)))}, settled d{(l.SettledAt == default ? "-" : F(Math.Round(Day(l.SettledAt), 2)))}: {l.Outcome ?? "open"} {l.Why}"))));
            if (recorder != null)
            {
                recorder.Write(stem);
                recorder.WriteStatics(Path.GetDirectoryName(stem), id);
                string J(string v) => v == null ? "null" : "\"" + v.Replace("\\", "\\\\").Replace("\"", "'") + "\"";
                File.WriteAllText(stem + "_meta.json", "{"
                    + $"\"campaign\":{J(id)},\"seed\":{seed},\"mode\":{J(mode)},\"difficulty\":{J(stats.Difficulty.ToString())},\"force\":{J(stats.Force)},\"player\":{J(player)},"
                    + $"\"sides\":[{string.Join(",", sides.OrderBy(v => v, StringComparer.Ordinal).Select(J))}],\"start\":{J(start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))},"
                    + $"\"days_cap\":{F(days)},\"days_run\":{F(Math.Round(Day(state.Now), 2))},\"decided\":{(state.Decided ? "true" : "false")},\"victor\":{J(state.Victor)},"
                    + $"\"ended_by\":{J(state.Decided ? state.EndedBy.ToString() : null)},\"decided_day\":{(state.Decided ? F(Math.Round(Day(state.VictoryAt), 2)) : "null")},"
                    + $"\"overrun\":{J(state.OverrunWhat)},\"tier\":{J(state.Decided ? WarEnding.TierOf(state, player).ToString() : null)},"
                    + $"\"first_offer\":{J(recorder.FirstOffer)},\"first_offer_day\":{(recorder.FirstOfferDay < 0 ? "null" : F(Math.Round(recorder.FirstOfferDay, 2)))},"
                    + $"\"talks_day\":{(recorder.TalksDay < 0 ? "null" : F(Math.Round(recorder.TalksDay, 2)))},\"offers\":{offers},"
                    + $"\"pressure_day\":{{{string.Join(",", recorder.PressureDay.Select(kv => $"{J(kv.Key)}:{F(Math.Round(kv.Value, 2))}"))}}},"
                    + $"\"will_end\":{{{string.Join(",", sides.Select(x => $"{J(x)}:{F(WarWill.Of(state, x))}"))}}},"
                    + $"\"battles\":{battles},\"fights\":{recorder.Fights},\"forced\":{recorder.Forced},\"joins_refused\":{joins},\"promotions\":{promotionsTaken},"
                    + $"\"rank_end\":{PlayerCommander.RankIndex(state)},\"wall_min\":{F(Math.Round(clock.Elapsed.TotalMinutes, 2))}"
                    + "}");
            }
            Console.WriteLine($"    {id} s{seed} {tag}: done in {clock.Elapsed.TotalMinutes:0.0} min");
        }
        finally
        {
            foreach (Action u in undo)
                u();
            Commanders.DrawTraits = false;
            recorder?.Detach();
        }
    }
}

// The retune levers tried on a copy (OpeningsLongRunTests.Levers), filled in as the findings name them. Each puts back what it changed in a
// static (Undo); a definition change needs no undo (the run's own copy).
internal static class OpeningsLevers
{
    public static readonly List<Action> Undo = new List<Action>();

    public static void Register()
    {
        // Every land front's tempo (regions' and countries' "tempo", days) times v: the land war's pace (LandBattle.CellHoursOf: a cell's hours are
        // Pace x tempo x 24 / depth, so this is LandBattle.Pace times v on every front, the code untouched).
        OpeningsLongRunTests.AddLever("tempo", (d, v) =>
        {
            foreach (LandRegionDefinition r in d.Regions)
                r.tempo *= v;
            foreach (LandCountryDefinition c in d.landWar.countries.Values)
                c.tempo *= v;
        });
        // One region's tempo times v ("tempo_<region id>").
        foreach (string region in new[] { "central_front", "korea", "north_norway", "kyushu", "hokkaido", "taiwan" })
            OpeningsLongRunTests.AddLever("tempo_" + region, (d, v) =>
            {
                foreach (LandRegionDefinition r in d.Regions.Where(r => r.id == region))
                    r.tempo *= v;
            });
        // Blue's start divisions at their strength times v (at most 100 %), everywhere.
        OpeningsLongRunTests.AddLever("bluestr", (d, v) =>
        {
            foreach (DivisionDefinition x in d.Regions.SelectMany(r => r.divisions).Concat(d.landWar.divisions).Where(x => x.side == "blue"))
                x.strength = Math.Min(100, x.strength * v);
        });
        // Blue's division templates' attack and defence times v (every nation of blue's).
        OpeningsLongRunTests.AddLever("bluecombat", (d, v) =>
        {
            var nations = new HashSet<string>(d.sides.First(s => s.id == "blue").nations);
            foreach (DivisionTemplateDefinition t in d.divisionTemplates.Where(t => nations.Contains(t.nation)))
            {
                t.attack *= v;
                t.defence *= v;
            }
        });
        // Red's reinforcements every everyDays times v (slower with v > 1); blue's every everyDays / v (faster), count times v.
        OpeningsLongRunTests.AddLever("redreinf", (d, v) =>
        {
            foreach (FrontReinforcementDefinition e in d.Regions.SelectMany(r => r.reinforcements).Concat(d.landWar.pools).Where(e => e.side == "red"))
                e.everyDays *= v;
        });
        OpeningsLongRunTests.AddLever("bluereinf", (d, v) =>
        {
            foreach (FrontReinforcementDefinition e in d.Regions.SelectMany(r => r.reinforcements).Concat(d.landWar.pools).Where(e => e.side == "blue"))
            {
                e.everyDays /= v;
                e.count = (int)Math.Round(e.count * v);
            }
        });
        // Blue's own land supply everywhere ("landSupply" "blue": the share every blue group has whatever it holds, as red's 1).
        // (A country's own "landSupply" wins over the side's (LandWarDefinition.LandSupplyOf): each blue country's raised to v at least.)
        OpeningsLongRunTests.AddLever("bluesupply", (d, v) =>
        {
            d.landWar.landSupply["blue"] = Math.Max(v, d.landWar.landSupply.TryGetValue("blue", out double was) ? was : 0);
            foreach (var c in d.landWar.countries.Where(c => d.LandSideOf(c.Key) == "blue"))
                c.Value.landSupply = Math.Max(v, c.Value.landSupply ?? 0);
        });
        // Every rail node of blue's countries (bends aside) a source of its country's land supply: a lost capital no longer starves the
        // country's rail beyond it.
        OpeningsLongRunTests.AddLever("bluesources", (d, v) =>
        {
            foreach (RailNodeDefinition n in d.landWar.rail?.nodes ?? new List<RailNodeDefinition>())
                if (!n.bend && d.LandSideOf(n.country) == "blue")
                    n.source = true;
        });
    }
}

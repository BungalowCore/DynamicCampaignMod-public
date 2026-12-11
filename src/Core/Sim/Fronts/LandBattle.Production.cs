using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Fix: all sides in all campaigns continuously spawn divisions, made at a standard rate and sent to the front as in HoI4, with no
    // pool; REFORGER is one exception built on top as a feature of that campaign; the rate is slower for red sides across
    // all campaigns so that blue slowly gets the advantage) One rule for every campaign, no schedule in the data:
    // - PRODUCTION (ProductionOn): every side with land divisions makes one every ProductionDaysBlue (blue, and any side not "red") or
    //   ProductionDaysRed ("red") days, all war. Each is of one of the side's nations in turn, in proportion to its share of the side's divisions
    //   in the campaign's order of battle, its type in turn from that nation's own (ProductionMix: worked out from campaign.json alone, the same
    //   after a save and load). It spawns and travels as the pools' divisions did (LandBattle.Travel.cs): in its nation's supplied ground in
    //   the side's most important theatre (BestTheatre) when it has some there, else its nation's held supplied ground nearest that theatre and
    //   on by land or sea, else at its nation's home port aboard a troop convoy (sunk, it is lost), else among the side's supplied cells there.
    //   Nowhere to come in: it waits, saving up no more than one. Not while the enemy's hold is on (the tutorial).
    // - SOFT CAP (ProductionCapOn: a soft cap so that performance doesn't become a problem; the sides must not start at a slower speed,
    //   nor red always have more
    //   divisions): one ceiling for every side, from N, the larger of the sides' living divisions when first counted (the land war's start;
    //   ProductionState.StartCount, kept in the save): full rate while a side's living divisions (on the map and at sea, territorials and guards
    //   left out) are at most ProductionFullShare x N, less above it, none at ProductionCapShare x N. The smaller side may grow to the same ceiling.
    // - WAVES (WavesOn; no REFORGER after week 1): a region's "reinforcements" entry marked "wave" (the Atlantic campaigns' US
    //   REFORGER only) brings its "count" divisions evenly over the first "days" from its front's opening, straight into that front's theatre
    //   among its side's supplied cells, one an hour at most; while the front is not open or has none, it waits; then it is over. Exempt from
    //   the cap. Every other entry, and "landWar" "pools", is no schedule any more.
    // Nothing per frame: an hour of the land war counts each side's living divisions once.
    internal sealed partial class LandBattle
    {
        public const double ProductionDaysBlue = 2, ProductionDaysRed = 3, ProductionFullShare = 1.5, ProductionCapShare = 2.0;
        internal static bool ProductionOn = true, ProductionCapOn = true, WavesOn = true;

        // (By side, its production's turn of nations and types, made once from the campaign's order of battle.)
        private readonly Dictionary<string, List<(string Nation, string Type)>> _mix = new Dictionary<string, List<(string, string)>>(StringComparer.Ordinal);

        internal static double ProductionDays(string side) => side == "red" ? ProductionDaysRed : ProductionDaysBlue;

        // A side's turn of nations and types: its divisions in campaign.json (the regions' and "landWar"'s orders of battle; brigades only if it
        // has nothing else), each nation in proportion to its count (a smooth weighted turn, ties by name), its types in its own order in turn.
        internal List<(string Nation, string Type)> ProductionMix(string side)
        {
            if (_mix.TryGetValue(side, out List<(string, string)> made))
                return made;
            IEnumerable<DivisionDefinition> all = (_state.Definition.Regions ?? new List<LandRegionDefinition>()).SelectMany(r => r.divisions ?? new List<DivisionDefinition>())
                .Concat(_state.Definition.landWar?.divisions ?? new List<DivisionDefinition>())
                .Where(d => d != null && d.side == side && d.nation != null && d.type != null && _state.Definition.DivisionTemplate(d.nation, d.type) != null);
            List<DivisionDefinition> own = all.Where(d => !d.brigade).ToList();
            if (own.Count == 0)
                own = all.ToList();
            var types = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (DivisionDefinition d in own)
                (types.TryGetValue(d.nation, out List<string> list) ? list : types[d.nation] = new List<string>()).Add(d.type);
            made = new List<(string, string)>();
            var current = types.Keys.ToDictionary(n => n, n => 0, StringComparer.Ordinal);
            var next = types.Keys.ToDictionary(n => n, n => 0, StringComparer.Ordinal);
            for (int k = 0; k < own.Count; k++)
            {
                string pick = null;
                foreach (string n in types.Keys)
                {
                    current[n] += types[n].Count;
                    if (pick == null || current[n] > current[pick])
                        pick = n;
                }
                current[pick] -= own.Count;
                made.Add((pick, types[pick][next[pick]++ % types[pick].Count]));
            }
            _mix[side] = made;
            return made;
        }

        // A side's living divisions as the soft cap counts them: on the map and at sea, territorials and guards left out.
        private static bool Counted(DivisionState d) => !d.Territorial && d.GuardOf == null;

        // The soft cap's factor on a side's rate: 1 up to ProductionFullShare x `ceiling` (N, the larger side's start count) living divisions,
        // 0 at ProductionCapShare x, linear between.
        internal static double CapFactor(int living, int ceiling)
        {
            if (!ProductionCapOn || ceiling <= 0 || living <= ProductionFullShare * ceiling)
                return 1;
            return Math.Max(0, 1 - (living - ProductionFullShare * ceiling) / ((ProductionCapShare - ProductionFullShare) * ceiling));
        }

        // (Tests, the log) N: the larger of the sides' start counts (0: none counted yet).
        internal int ProductionCeiling() => _state.Fronts.Production.Values.Select(p => p.StartCount).DefaultIfEmpty(0).Max();

        // Every hour (Reinforce): each side's production, then the waves.
        private void Produce()
        {
            if (ProductionOn && !AI.Hold.On(_state))
            {
                var living = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (DivisionState d in _state.Fronts.Divisions)
                    if (Counted(d))
                        living[d.SideId] = (living.TryGetValue(d.SideId, out int n) ? n : 0) + 1;
                foreach (DivisionVoyage v in _state.Fronts.Voyages)
                    if (Counted(v.Division))
                        living[v.Division.SideId] = (living.TryGetValue(v.Division.SideId, out int n) ? n : 0) + 1;
                // (Each side's start count taken as first needed, every side's at once: the ceiling is the larger.)
                foreach (string side in _sides)
                {
                    if (ProductionMix(side).Count == 0)
                        continue;
                    if (!_state.Fronts.Production.TryGetValue(side, out ProductionState p))
                        _state.Fronts.Production[side] = p = new ProductionState();
                    if (p.StartCount <= 0)
                        p.StartCount = Math.Max(living.TryGetValue(side, out int had) ? had : 0, 1);
                }
                int ceiling = ProductionCeiling();
                foreach (string side in _sides)
                    ProduceFor(side, living.TryGetValue(side, out int count) ? count : 0, ceiling);
            }
            if (WavesOn)
                foreach (LandRegionDefinition region in _state.Definition.Regions)
                    foreach (FrontReinforcementDefinition entry in region.reinforcements ?? new List<FrontReinforcementDefinition>())
                        if (entry.wave)
                            Wave(region, entry);
        }

        private void ProduceFor(string side, int living, int ceiling)
        {
            List<(string Nation, string Type)> mix = ProductionMix(side);
            if (mix.Count == 0 || _f.SideIndex(side) == LandFronts.None || !_state.Fronts.Production.TryGetValue(side, out ProductionState p))
                return;
            p.Progress += CapFactor(living, ceiling) / (ProductionDays(side) * 24);
            if (p.Progress < 1)
                return;
            p.Progress = Math.Min(p.Progress, 1);
            // ((Fix, the 240-war rerun: a side whose most pressing front was a pocket cut off across the sea (34 unsupplied cells
            // in the USSR, Red Tide) made no division all war and tried its whole mix again every hour) Its most
            // pressing open front first; one no nation of its can be sent to passed over for the next in rank (Transfers' ranking, as
            // BestTheatre). Whether a nation can be sent to a front doesn't hang on the division's type: each nation asked once a front.)
            var fronts = new List<Theatre>();
            foreach (FrontNeed need in RankedNeeds(side))
                if (!fronts.Contains(need.Theatre) && !Held(need.Theatre))
                    fronts.Add(need.Theatre);
            foreach (Theatre target in NextFrontOn ? fronts : fronts.Take(1))
            {
                var refused = new HashSet<string>(StringComparer.Ordinal);
                // (Its turn's nation first; one with nowhere to come in passed over for the next that has.)
                for (int k = 0; k < mix.Count; k++)
                {
                    var (nation, type) = mix[(p.Made + k) % mix.Count];
                    if (refused.Contains(nation))
                        continue;
                    if (!Produced(side, nation, type, target, NationMade(mix, p.Made + k, nation) + 1))
                    {
                        refused.Add(nation);
                        continue;
                    }
                    ProductionTrace?.Invoke($"{_hour:MM-dd HH} {side}: {nation} {type} for {target.Key.Id} after {k} passed over");
                    p.Made += k + 1;
                    p.Progress -= 1;
                    return;
                }
                ProductionTrace?.Invoke($"{_hour:MM-dd HH} {side}: none of its nations for {target.Key.Id}");
            }
        }

        // (Tests) The fix's switch: off, only its most pressing front is asked, as before.
        internal static bool NextFrontOn = true;

        // (Statistics worktree only: the diagnosis of the production stall.)
        internal static Action<string> ProductionTrace;

        // How many of `nation`'s the mix gave before its `made`th: its next division's number.
        private static int NationMade(List<(string Nation, string Type)> mix, int made, string nation)
        {
            int whole = made / mix.Count, of = mix.Count(m => m.Nation == nation), part = 0;
            for (int i = 0; i < made % mix.Count; i++)
                if (mix[i].Nation == nation)
                    part++;
            return whole * of + part;
        }

        // A new division of `nation`'s, `type`, for theatre `target`, brought in as the pools' were (see the class). False: nowhere to.
        private bool Produced(string side, string nation, string type, Theatre target, int nth)
        {
            int me = _f.SideIndex(side);
            var entry = new FrontReinforcementDefinition { name = "production " + side, side = side, nation = nation, types = new List<string> { type } };
            DivisionState New()
            {
                var d = new DivisionState { Id = _state.Fronts.NewDivisionId(), SideId = side, Nation = nation, Type = type, Name = ProducedName(nation, type, nth), Strength = 100 };
                d.Organisation = FullOrganisation(d);
                return d;
            }
            List<int> entries = ArrivalEntries(target, side, out double supply) is List<int> e && supply > 0 ? e : null;
            if (entries != null)
            {
                var home = new HashSet<int>(HomeCells(nation));
                List<int> inFront = entries.Where(home.Contains).ToList();
                if (inFront.Count > 0)
                {
                    Place(New(), ArrivalCell(target, side, inFront), target);
                    return true;
                }
            }
            // (Its home ground only when it can go on from there: by land, or by sea from a port on that ground; else its home port, below.
            // The US in Pacific 1985: its own cells hold no port of the map, so it sails from its naval base.)
            if (HomeCell(nation, me, Aim(target, target.Key, me)) is int at && at >= 0 && CanReach(at, side, target))
            {
                DivisionState d = New();
                Place(d, at, TheatreAt(at));
                Travel(d, target, entry);
                return true;
            }
            if (_f.SeaMoves && HomePort(entry) is BaseDefinition port && SeaLanding(target, null, side, -1) is var (landing, beach) && landing != null)
            {
                DivisionState d = New();
                d.CellId = _f.PortCellOf(port.id) is int portCell && portCell >= 0 ? _map.Cells[portCell].Id : null;
                if (beach >= 0)
                    BeachVoyage(d, port.id, landing.id, beach);
                else
                    _state.Fronts.Voyages.Add(new DivisionVoyage { Division = d, FromBaseId = port.id, ToBaseId = landing.id });
                return true;
            }
            if (entries != null)
            {
                Place(New(), ArrivalCell(target, side, entries), target);
                return true;
            }
            return false;
        }

        // Whether a division of `side`'s at cell `at` can go on to theatre `target` (as Travel would): there already, by its own ground joined to
        // it, or by sea from a good port on its ground to a landing there.
        private bool CanReach(int at, string side, Theatre target)
        {
            int me = _f.SideIndex(side), comp = _f.Comp[at];
            if (TheatreAt(at) == target || target.Cells.Any(i => _f.Owner[i] == me && _f.Comp[i] == comp))
                return true;
            return _f.SeaMoves && EmbarkPort(at, side) != null && SeaLanding(target, null, side, -1, comp).Port != null;
        }

        private void Place(DivisionState d, int at, Theatre t)
        {
            d.CellId = _map.Cells[at].Id;
            Ashore(d, at, t);
        }

        // "<nation> 3rd Armour Division" (the nation's id, "South_Korea" read "South Korea"), the first such name not in use from its `nth` on.
        private string ProducedName(string nation, string type, int nth)
        {
            string label = nation.Replace('_', ' ');
            string Name(int k) => $"{label} {Ordinal(k)} {char.ToUpperInvariant(type[0])}{type.Substring(1)} Division";
            var used = new HashSet<string>(_state.Fronts.Divisions.Select(d => d.Name).Concat(_state.Fronts.Voyages.Select(v => v.Division.Name)), StringComparer.Ordinal);
            int n = Math.Max(1, nth);
            while (used.Contains(Name(n)))
                n++;
            return Name(n);
        }

        // A wave (see the class): due evenly over its "days" from its front's opening, one an hour at most, into that front's theatre.
        private void Wave(LandRegionDefinition region, FrontReinforcementDefinition entry)
        {
            if (!_state.Fronts.Reinforcements.TryGetValue(entry.name, out FrontReinforcementState record))
                _state.Fronts.Reinforcements[entry.name] = record = new FrontReinforcementState();
            if (record.Arrived >= entry.count || !(_f.Key(region.id) is LandFronts.FrontKey key))
                return;
            Theatre t = Theatres.FirstOrDefault(x => x.Key == key);
            if (t == null || key.Held.Count(h => h > 0) < 2 || Held(t))
                return;
            if (record.WaveFrom == default)
                record.WaveFrom = _state.Fronts.Front(region.id) is LandFrontState front && front.OpenedAt != default && front.OpenedAt <= _hour ? front.OpenedAt : _hour;
            int due = Math.Min(entry.count, (int)Math.Floor(entry.count * (_hour - record.WaveFrom).TotalHours / (entry.days * 24) + 1e-9) + 1);
            if (record.Arrived >= due || !(ArrivalEntries(t, entry.side, out double supply) is List<int> entries) || supply <= 0)
                return;
            Bring(entry, record, null, ArrivalCell(t, entry.side, entries), t);
        }
    }
}

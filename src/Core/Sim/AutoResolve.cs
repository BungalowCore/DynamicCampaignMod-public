using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // A battle settled without fighting it. Since 0.17 it is a weapon exchange (WeaponExchange: Rounds bands of
    // RoundHours, each unit firing what it carries at what it can hit); Estimate runs it EstimateRuns times for the odds.
    // (0.26, own ratings) The mod's own ratings (Data/Ratings, UnitRatings) are what the auto-resolve window shows of each side
    // (EstimateOf), what landings weigh (Invasions) and what the battle AI weighs (BattleAI, through RatingOf): each unit's anti-air,
    // anti-surface and anti-submarine rating (0-9) from its weapons and sensors in the game's files, every term counted while the unit
    // has a round of its ammunition left (what it fired in a battle fought in part, `spent`, taken off); a ship with its air group aloft
    // (a carrier's of the aircraft it has aboard, CarrierWings); aircraft by their loadout (Ratings.Aircraft), each weapon counted while
    // the flight has one left. Battle damage changes no rating. Before 0.26: the game's [AI] capabilities, times
    // the share of missiles left (ArmedShare, now only the AI's return to port) and the damage, aircraft from a table by role.
    internal static class AutoResolve
    {
        // ((0.26, auto-resolve step 6) The standard bands, five since the 25 nm band (WeaponExchange.BandNm); a battle with real positions
        // may add the opening stand-off band in front: WeaponExchange.Schedule.)
        // ((0.26, auto-resolve step 10: 200 runs) EstimateRuns 40 → 200: the odds window shows a range of outcomes,
        // its 10th and 90th percentiles need the runs (40 gave the 4th and 36th run, a coin's worth); the first 40 seeds are the old ones.)
        public const int Rounds = 5, EstimateRuns = 200;
        public const double RoundHours = 0.5;
        public const double GunsOnly = 0.25;

        // A unit's strength: anti-air, anti-surface and anti-submarine rating (0-9), its value (points).
        public readonly struct Rating
        {
            public readonly int Aaw, Asuw, Asw;
            public readonly double Value;

            public Rating(int aaw, int asuw, int asw, double value)
            {
                Aaw = aaw;
                Asuw = asuw;
                Asw = asw;
                Value = value;
            }
        }

        // `spent`: rounds the unit already fired (a battle fought, then left: BattleExit), not yet taken off what it carries.
        // (0.26, own ratings) `wing` false: a ship's air group left out, reserved for the auto-resolve's exchange (where its aircraft fight for
        // themselves).
        public static Rating RatingOf(IUnitCatalog catalog, BattleUnit unit, IReadOnlyDictionary<string, int> spent = null, bool wing = true)
        {
            // (0.23: a battle that failed to launch was auto-resolved on its plan, fields placed, and each rated as a ship)
            // A field fights nothing (BattleExit.Fights) and is no campaign unit: nothing.
            if (unit.Kind == BattleUnitKind.Field)
                return new Rating(0, 0, 0, 0);
            if (unit.Kind == BattleUnitKind.Land)
            {
                var (landAaw, landAsuw) = Invasions.LandRating(unit.UnitIni);
                return new Rating(unit.SamsSilent ? 0 : landAaw, landAsuw, 0, Scoring.LandValue);
            }
            if (unit.Kind != BattleUnitKind.Aircraft)
            {
                ShipSpec spec = catalog.Ship(unit.UnitIni);
                // (0.22, an air wing rating in the auto-resolve: a carrier's from the aircraft it has aboard, CarrierWings.)
                // ((0.25, the same for carriers) Her flights ready on deck counted aboard: the odds before they stand down.)
                var (aaw, asuw, asw) = unit.Hull != null ? UnitRatings.Hull(catalog, unit.Hull, unit.ParkedReady, spent, wing)
                    : Ratings.Ship(catalog, spec, spec.DefaultLoadout, wing: wing ? spec.AirGroupOf(unit.Variant) : null);
                return new Rating(aaw, asuw, asw, Scoring.ShipValue(spec));
            }
            AircraftSpec aircraft = catalog.Aircraft(unit.UnitIni);
            var (airAaw, airAsuw, airAsw) = AircraftRating(catalog, aircraft, unit.LoadoutName, AircraftHas(catalog, unit, spent));
            return new Rating(airAaw, airAsuw, airAsw, Scoring.AircraftValue(aircraft));
        }

        // (0.26, own ratings) Whether an aircraft still has a round of a weapon: its flight has some left (a flight that fired everything
        // before has none) and it hasn't fired its loadout's all in the battle (`spent`).
        private static Func<string, bool> AircraftHas(IUnitCatalog catalog, BattleUnit unit, IReadOnlyDictionary<string, int> spent)
        {
            Dictionary<string, int> left = LoadoutLeft(catalog, unit, spent);
            return ammo => (unit.Flight == null || unit.Flight.Weapons.TryGetValue(ammo, out int n) && n > 0)
                           && (!left.TryGetValue(ammo, out int l) || l > 0);
        }

        // What an aircraft's loadout has left once `spent` is fired.
        private static Dictionary<string, int> LoadoutLeft(IUnitCatalog catalog, BattleUnit unit, IReadOnlyDictionary<string, int> spent) =>
            catalog.Aircraft(unit.UnitIni).Loadout(unit.LoadoutName).Weapons
                .ToDictionary(w => w.Key, w => Math.Max(0, w.Value - (spent != null && spent.TryGetValue(w.Key, out int n) ? n : 0)));

        // What a ship has left to fight with: the mean share of each of its missiles, torpedoes and anti-submarine
        // weapons still aboard (less `spent`); a ship with guns only (or none of those left) fights at GunsOnly. (0.26, own ratings: no
        // longer a rating's; the AI's return to port, AiTask.PortWeapons.)
        // ((Audit M04) A plain loop, the same sum in the same order: AiTask.NeedsPort's, for each armed ship of a group.)
        public static double ArmedShare(IUnitCatalog catalog, ShipSpec spec, Hull hull, IReadOnlyDictionary<string, int> spent = null)
        {
            Dictionary<string, int> full = Logistics.FullLoad(spec, hull);
            double sum = 0;
            int weapons = 0;
            foreach (KeyValuePair<string, int> e in full)
                if (e.Value > 0 && Heavy(catalog.AmmoCategory(e.Key)))
                {
                    sum += Math.Min(1.0, Math.Max(0, Aboard(hull, e.Key) - Spent(spent, e.Key)) / (double)e.Value);
                    weapons++;
                }
            if (weapons == 0)
                return full.Count > 0 ? 1 : 0;
            return Math.Max(GunsOnly, sum / weapons);
        }

        private static int Aboard(Hull hull, string ammo) => hull.Ammo.TryGetValue(ammo, out int n) ? n : 0;

        private static int Spent(IReadOnlyDictionary<string, int> spent, string ammo) => spent != null && spent.TryGetValue(ammo, out int n) ? n : 0;

        private static bool Heavy(AmmoCategory category) =>
            category == AmmoCategory.Missile || category == AmmoCategory.Torpedo || category == AmmoCategory.AntiSubmarine;

        // (0.26, own ratings) An aircraft in a loadout (by name; none of that name: its first), by the mod's own formula (Ratings.Aircraft:
        // its weapons and sensors, the aircraft's own 0-9 scale), each weapon counted while `has` it (null: full). A loadout without
        // weapons rates nothing. (Before 0.26 a table by the loadout's role: air superiority 6, anti-ship 7, ASW 6 ...)
        public static (int Aaw, int Asuw, int Asw) AircraftRating(IUnitCatalog catalog, AircraftSpec aircraft, string loadout, Func<string, bool> has = null) =>
            aircraft.Loadouts.Count == 0 ? (0, 0, 0)
            : Ratings.Aircraft(catalog, aircraft, aircraft.Loadouts.FirstOrDefault(l => string.Equals(l.Name, loadout, StringComparison.OrdinalIgnoreCase)) ?? aircraft.Loadouts[0], has);

        public sealed class Outcome
        {
            public readonly HashSet<string> Destroyed = new HashSet<string>();
            public readonly Dictionary<string, Dictionary<string, int>> Fired = new Dictionary<string, Dictionary<string, int>>();
            // Ships hit but afloat: the share of what they could take that they took (0-1), by tag.
            public readonly Dictionary<string, double> Damage = new Dictionary<string, double>();
            public double Hours;
            // A carrier's aircraft shot down (0.22: carrier air-wing losses count): its side, its carrier's tag and its
            // type; passed to Battles.Apply, which takes them off the carrier's wing (Sim/CarrierWings) and scores them.
            public readonly List<(string SideId, string CarrierTag, string UnitIni)> AirWingLost = new List<(string, string, string)>();
            // (0.22: ordnance drawn from the carrier's magazine) What each carrier's magazine gave its aircraft aloft (by
            // the carrier's tag): what they fired, and the whole load of those shot down.
            public readonly Dictionary<string, WingDraw> WingUsed = new Dictionary<string, WingDraw>();
            // (The bands (0 the first fought) after which it fought on to a decision (A: a band added, WeaponExchange.BreakOff.cs),
            // and the pursuit bands (a submarine's, rule 3c, or aircraft's, C): what the tests look at.)
            public readonly List<int> FoughtOnAfter = new List<int>(), PursuitBands = new List<int>();
            // (0.23) Aircraft that aren't campaign units shot down, both sides': a wing's, and in a battle left the
            // enemy's in flight, of a carrier or none (not in AirWingLost: nothing to keep). (0.23) A leave's message counts only those
            // the report does (BattleExit.Result.OursLost).
            public int AircraftLost;
            // (0.26, auto-resolve step 4) What happened, salvo by salvo (ExchangeLog): adds up to the rest (ExchangeLog.Check).
            public ExchangeLog Log;
        }

        // The battle of the plan (both sides' units, neutrals aside), settled with this seed as a weapon exchange
        // (WeaponExchange). `alreadyFired`: when the rest of a battle fought in part is settled (BattleExit), what each unit
        // fired in that part (by tag), and `damageNow` the damage its ships had taken by then (by tag; else their hulls', from
        // battles before); (0.22) `wingLost` and `wingUsed` the carriers' aircraft lost and magazines drawn on in that part, not
        // yet taken off their wings. Outcome.Fired holds only what is fired here; Outcome.Damage is what ships have taken in all.
        // (0.23) `firstBand` and `bands`: fought from that range band for that many (WeaponExchange.Resolve); by default all Rounds.
        // (B2b) `airborne`: the enemy's aircraft in flight that aren't campaign units, in a battle left, each with its carrier (or null).
        // (0.23) Aircraft far from the enemy come in late, from where the plan starts them or `positions` has them (by tag: a
        // battle left, BattleExit.Settle). (0.23: only on an early leave) `launch` false: no ship flies its air wing, only
        // aircraft in flight fight (a leave after the first half hour). (0.26, auto-resolve step 7, rule 5) `fightToEnd`: the player's side
        // breaks off by none of the exchange's rules (the auto-resolve window's "Fight to the end"; EstimateOf takes it too).
        public static Outcome Resolve(BattlePlan plan, IUnitCatalog catalog, int seed, IReadOnlyDictionary<string, Dictionary<string, int>> alreadyFired = null,
                                      IReadOnlyDictionary<string, double> damageNow = null,
                                      IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> wingLost = null,
                                      IReadOnlyDictionary<string, WingDraw> wingUsed = null,
                                      int firstBand = 0, int bands = Rounds,
                                      IReadOnlyList<(BattleExit.Airborne Aircraft, BattleUnit Carrier)> airborne = null,
                                      IReadOnlyDictionary<string, GeoPoint> positions = null, bool launch = true, bool continued = false,
                                      bool fightToEnd = false) =>
            WeaponExchange.Resolve(plan, catalog, seed, alreadyFired, damageNow, wingLost, wingUsed, firstBand, bands, airborne, positions, launch, continued, fightToEnd);

        // (0.26, auto-resolve step 3, D6) What a ship's air group aboard is worth (Scoring.AircraftValue each): a carrier's wing as it has it
        // aboard (CarrierWings.CameIn, its flights ready on deck with it), any other ship's its class's (a destroyer's helicopter); 0 for
        // anything else. Counted in its side's force (EstimateOf), as its aircraft lost are in the expected loss.
        public static double WingValue(IUnitCatalog catalog, BattleUnit unit)
        {
            if (unit.Kind != BattleUnitKind.Ship)
                return 0;
            ShipSpec spec = catalog.Ship(unit.UnitIni);
            IEnumerable<(string Aircraft, int Count)> group = CarrierWings.Tracked(spec, unit.Hull)
                ? CarrierWings.CameIn(spec, unit.Hull, unit.ParkedReady)
                : spec.AirGroupOf(unit.Hull?.Variant ?? unit.Variant, unit.Hull?.Name);
            return group.Where(g => g.Count > 0).Sum(g => g.Count * Scoring.AircraftValue(catalog.Aircraft(g.Aircraft)));
        }

        // What the player weighs before resolving: each side's order of battle and summed ratings (as the prototype
        // shows them), and the value each side can expect to lose (average of EstimateRuns resolutions; (0.26, auto-resolve step 10) and
        // the spread of its losses over them, SideEstimate).
        public sealed class Estimate
        {
            public readonly Dictionary<string, SideEstimate> Sides = new Dictionary<string, SideEstimate>();
        }

        // (0.26, auto-resolve step 10: a range of outcomes, best / typical / worst case of the losses per side) What
        // each side loses in each of the EstimateRuns runs (RunLoss: value, by run) and its spread (Loss: the BestCase, typical (median)
        // and WorstCase percentiles). "Best" and "worst" are of the side's own losses (its fewest, its most); the window turns the
        // enemy's round (AutoResolveOdds). ExpectedLoss stays the mean (the verdict, the tests before step 10). (Each cell
        // the value share only, so no ship or aircraft counts are kept.)
        public sealed class SideEstimate
        {
            public string SideId;
            public readonly List<string> OrderOfBattle = new List<string>();
            public int Aaw, Asuw, Asw;
            public double Value, ExpectedLoss;
            public readonly List<double> RunLoss = new List<double>();
            public Spread Loss;
        }

        // (0.26, auto-resolve step 10) A side's losses at the low end, typical and at the high end of its runs (Percentile at BestCase,
        // 0.5, WorstCase).
        public readonly struct Spread
        {
            public readonly double Low, Typical, High;

            public Spread(double low, double typical, double high)
            {
                Low = low;
                Typical = typical;
                High = high;
            }

            public static Spread Of(IReadOnlyList<double> runs) => new Spread(Percentile(runs, BestCase), Percentile(runs, 0.5), Percentile(runs, WorstCase));

            public override string ToString() => $"{Low:0.##} / {Typical:0.##} / {High:0.##}";
        }

        // (0.26, auto-resolve step 10: the 10th/50th/90th percentiles) 1 battle in 10 goes better than the best case, 1 in 10 worse than the worst.
        public const double BestCase = 0.1, WorstCase = 0.9;

        // (0.26, auto-resolve step 10) The p-th percentile (0-1) of a set of values by nearest rank: the ceil(p × n)-th smallest (at least
        // the first), always one of the values; 0 with none. 200 runs: the 20th, 100th and 180th.
        public static double Percentile(IReadOnlyList<double> values, double p)
        {
            if (values == null || values.Count == 0)
                return 0;
            List<double> sorted = values.OrderBy(v => v).ToList();
            int rank = (int)Math.Ceiling(Math.Max(0, Math.Min(1, p)) * sorted.Count - 1e-9);
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, rank - 1))];
        }

        // (0.26, auto-resolve step 10) The odds over the plan given: EstimateRuns resolutions of it by the full engine (WeaponExchange:
        // detection, positions, breaking off, doctrine, countermeasures), seeds seed × 31 + run + 1. Fog: the caller gives the plan the
        // player can weigh (Assumed, WithOthers); nothing here looks at the true enemy. All at once here (tests, other callers); the
        // window works it out a few runs a frame (EstimateWork through AutoResolveOdds.Work), to the very same result.
        public static Estimate EstimateOf(BattlePlan plan, IUnitCatalog catalog, int seed, bool fightToEnd = false)
        {
            var work = new EstimateWork(plan, catalog, seed, fightToEnd);
            work.Step(EstimateRuns);
            if (work.Failed != null)
                throw new InvalidOperationException($"The estimate failed in run {work.Estimate.Sides.Values.First().RunLoss.Count + 1}: {work.Failed.Message}", work.Failed);
            return work.Estimate;
        }

        // (0.26, auto-resolve step 10: the runs spread over frames; the window opens at once with 'Working out the
        // odds...' and fills in when done) An estimate worked out a few runs at a time: the sides' orders of battle, ratings and values at
        // once (Estimate, from the start), each Step the next runs in seed order, the spread (SideEstimate.Loss) once the last is done
        // (Done). Stepped in any slices, the result is EstimateOf's exactly.
        public sealed class EstimateWork
        {
            private readonly BattlePlan _plan;
            private readonly IUnitCatalog _catalog;
            private readonly int _seed;
            private readonly bool _fightToEnd;
            private readonly Dictionary<string, double> _values;

            public readonly Estimate Estimate = new Estimate();
            public int RunsDone { get; private set; }
            public bool Done => RunsDone >= EstimateRuns;

            public EstimateWork(BattlePlan plan, IUnitCatalog catalog, int seed, bool fightToEnd = false)
            {
                _plan = plan;
                _catalog = catalog;
                _seed = seed;
                _fightToEnd = fightToEnd;
                foreach (string sideId in new[] { plan.Engagement.PlayerSideId, plan.Engagement.EnemySideId })
                {
                    // (0.23: an auto-resolved battle has no fields) Not a field placed for a battle that then
                    // failed to launch: Resolve fights none (WeaponExchange.Units).
                    List<BattleUnit> units = plan.Units.Where(u => u.SideId == sideId && BattleExit.Fights(u)).ToList();
                    var side = new SideEstimate { SideId = sideId };
                    side.OrderOfBattle.AddRange(units.GroupBy(u => catalog.DisplayName(u.UnitIni)).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} × {g.Key}"));
                    foreach (BattleUnit unit in units)
                    {
                        Rating rating = RatingOf(catalog, unit);
                        side.Aaw += rating.Aaw;
                        side.Asuw += rating.Asuw;
                        side.Asw += rating.Asw;
                        side.Value += rating.Value;
                        // (0.26, auto-resolve step 3, D6) A ship's aircraft aboard are part of the force the share is of (WingValue).
                        side.Value += WingValue(catalog, unit);
                    }
                    Estimate.Sides[sideId] = side;
                }
                _values = plan.Units.ToDictionary(u => u.Tag, u => RatingOf(catalog, u).Value);
            }

            // A run that threw: the work stops there (Done, its spread of the runs it has), the error kept for the
            // caller (the window shows the odds as unavailable and logs it once; EstimateOf throws it).
            public Exception Failed { get; private set; }

            // Up to `runs` more runs (at least one while not done); true once all are done (or one failed). The spread is filled in as
            // the work ends, however it ends (not only after the last run, so a failed run leaves no zero spread
            // behind it reading "none").
            // (Live hulls) The plan's units carry the campaign's own Hull objects (damage, ammunition); Resolve only
            // reads them, but spread over frames they are read on each frame the work runs, so a hull the campaign changes in between
            // (the window isn't modal) is read as it is then: the later runs see it changed. The odds are an estimate of the deployment
            // as shown; RESOLVE re-checks the deployment itself (CampaignUI.AutoResolveBattle's DeploymentKey).
            public bool Step(int runs)
            {
                try
                {
                    for (int i = 0; i < Math.Max(1, runs) && !Done; i++)
                    {
                        // (A run under way band by band, StepBand: finished first.)
                        if (_running != null)
                            Account(_running.Finish());
                        else
                            Run(RunsDone);
                        _running = null;
                        RunsDone++;
                    }
                }
                catch (Exception e)
                {
                    Failed = e;
                    RunsDone = EstimateRuns;
                }
                if (Done)
                    foreach (SideEstimate side in Estimate.Sides.Values)
                        side.Loss = Spread.Of(side.RunLoss);
                return Done;
            }

            // ((A battle fought on to a decision, up to WeaponExchange.MaxBands, made one run too long for a
            // frame) The run under way, a band at a time (StepBand): the window's frames never hold more than a band of it.
            private ExchangeSteps _running;

            // One band more of the run under way (a new run begun when none is); true once all are done (or one failed). The same runs, the
            // same seeds, the same result as Step's.
            public bool StepBand()
            {
                if (Done)
                    return true;
                try
                {
                    _running ??= WeaponExchange.Resolving(_plan, _catalog, unchecked(_seed * 31 + RunsDone + 1), _fightToEnd);
                    _running.Next();
                    if (_running.Done)
                    {
                        Account(_running.Outcome);
                        _running = null;
                        RunsDone++;
                    }
                }
                catch (Exception e)
                {
                    Failed = e;
                    _running = null;
                    RunsDone = EstimateRuns;
                }
                if (Done)
                    foreach (SideEstimate side in Estimate.Sides.Values)
                        side.Loss = Spread.Of(side.RunLoss);
                return Done;
            }

            private void Run(int run) => Account(Resolve(_plan, _catalog, unchecked(_seed * 31 + run + 1), fightToEnd: _fightToEnd));

            private void Account(Outcome outcome)
            {
                // ((0.26, auto-resolve step 10) Each run's losses kept by side, for the spread; the mean as before.)
                var lost = Estimate.Sides.Keys.ToDictionary(s => s, _ => 0.0);
                foreach (BattleUnit unit in _plan.Units.Where(u => outcome.Destroyed.Contains(u.Tag) && lost.ContainsKey(u.SideId)))
                    lost[unit.SideId] += _values[unit.Tag];
                // (0.26, auto-resolve step 3, D6: the odds left out a carrier's aircraft shot down, so a strike that loses about 9 of
                // them looked cheap) Each aircraft of a ship's air group lost (Outcome.AirWingLost), at its value.
                foreach (var (sideId, _, unitIni) in outcome.AirWingLost)
                    if (lost.ContainsKey(sideId))
                        lost[sideId] += Scoring.AircraftValue(_catalog.Aircraft(unitIni));
                // A ship damaged, not sunk: the share of it the battle took.
                foreach (BattleUnit unit in _plan.Units.Where(u => outcome.Damage.ContainsKey(u.Tag) && lost.ContainsKey(u.SideId)))
                    lost[unit.SideId] += _values[unit.Tag] * Math.Max(0, outcome.Damage[unit.Tag] - (unit.Hull?.Damage ?? 0));
                foreach (SideEstimate side in Estimate.Sides.Values)
                {
                    side.ExpectedLoss += lost[side.SideId] / EstimateRuns;
                    side.RunLoss.Add(lost[side.SideId]);
                }
            }
        }

        // The battle as the player can weigh it before resolving (0.22: unidentified enemies estimated against an
        // assumed composition, count × median class of that side; the odds had shown the true strength of
        // what the fog hid): under the fog of war, each enemy unit of a group not identified (Known) stands as the median
        // class of the enemy's catalogue of its kind, by value (MedianClass: a surface warship, a submarine, an aircraft),
        // full; the defences ashore and identified groups as they are. The plan itself when all is known. Only for the
        // estimate (EstimateOf): Resolve settles the true plan.
        // (0.22: the unseen ones shown only as "possible others") An enemy group the player has
        // no contact on at all (one in reach, unseen: Battles.InReach takes them all) is left out of it (Unseen counts them).
        // ((Audit M20) Each group seen as its contact last showed it (AsSeen), not as it is now: what it took on or lost out of sight isn't known.)
        public static BattlePlan Assumed(BattlePlan plan, CampaignState state, IUnitCatalog catalog)
        {
            string enemy = plan.Engagement.EnemySideId;
            if (!state.Definition.fogOfWar)
                return plan;
            List<BattleUnit> theirs = AsSeen(plan, state, catalog, neutral: false);
            // ((Rework Q3.3) All seen too: an identified group held as a datum is Known and not Seen; the plan itself would keep it in, and
            // WithOthers would add its stand-in under the same tag.) ((Audit M20) The plan itself when every enemy unit in it is seen as it is.)
            var fighting = new HashSet<BattleUnit>(plan.Units.Where(u => u.SideId == enemy && BattleExit.Fights(u)));
            if (theirs.Count == fighting.Count && theirs.All(fighting.Contains))
                return plan;
            var assumed = new BattlePlan { Engagement = plan.Engagement, Dispersed = plan.Dispersed, Weather = plan.Weather };
            bool placed = false;
            foreach (BattleUnit unit in plan.Units)
            {
                // ((0.23) Not a field: no stand-in warship for it.)
                if (!BattleExit.Fights(unit))
                    continue;
                if (unit.SideId != enemy)
                    assumed.Units.Add(unit);
                else if (!placed)
                {
                    // (The enemy's as seen where his first unit stood in the plan: the order stays the plan's, side by side.)
                    placed = true;
                    assumed.Units.AddRange(theirs);
                }
            }
            return assumed;
        }

        // ((Rework Q3.3) The enemy's ratings as the odds window shows them: what Assumed holds, but each stand-in aircraft on a neutral
        // loadout (Stand's `neutral`), so the figures shown can't tell a flight's true role. Assumed keeps the true role for the odds' run itself.
        public static (int Aaw, int Asuw, int Asw) ShownRatings(BattlePlan plan, CampaignState state, IUnitCatalog catalog)
        {
            int aaw = 0, asuw = 0, asw = 0;
            IEnumerable<BattleUnit> theirs = state.Definition.fogOfWar ? AsSeen(plan, state, catalog, neutral: true)
                : plan.Units.Where(u => u.SideId == plan.Engagement.EnemySideId && BattleExit.Fights(u));
            foreach (BattleUnit unit in theirs)
            {
                Rating rating = RatingOf(catalog, unit);
                aaw += rating.Aaw;
                asuw += rating.Asuw;
                asw += rating.Asw;
            }
            return (aaw, asuw, asw);
        }

        // ((Audit M20) The enemy's fighting units the player can weigh under the fog, in the plan's order: those seen (Seen), each group as its
        // contact last showed it: identified, the classes its contact holds (an older save's contact holds none: the group as it is), each a unit
        // of the group of that class if one is left, else a stand-in of that class; not identified, its contact's count (at least 1) of stand-ins
        // of the median class of its kind (Stand). A defence ashore as it is; a field's sortie seen as a stand-in. Units the picture lacks are
        // left out; units it has beyond the group's take the group's first unit's place, under tags of their own.)
        private static List<BattleUnit> AsSeen(BattlePlan plan, CampaignState state, IUnitCatalog catalog, bool neutral)
        {
            string enemy = plan.Engagement.EnemySideId;
            SideIntel intel = state.IntelOf(plan.Engagement.PlayerSideId);
            var theirs = new List<BattleUnit>();
            var done = new HashSet<int>();
            foreach (BattleUnit unit in plan.Units)
            {
                if (unit.SideId != enemy || !BattleExit.Fights(unit) || !Seen(state, plan, unit))
                    continue;
                Mover group = (Mover)unit.TaskForce ?? unit.Flight;
                if (unit.Kind == BattleUnitKind.Land || group == null || !intel.Contacts.TryGetValue(group.Id, out Contact contact))
                {
                    theirs.Add(Known(state, plan, unit) ? unit : Stand(state, catalog, unit, neutral) ?? unit);
                    continue;
                }
                if (!done.Add(group.Id))
                    continue;
                List<BattleUnit> real = plan.Units.Where(u => u.SideId == enemy && BattleExit.Fights(u) && ((Mover)u.TaskForce ?? u.Flight) == group).ToList();
                theirs.AddRange(GroupAsSeen(state, catalog, real, contact, neutral));
            }
            return theirs;
        }

        private static List<BattleUnit> GroupAsSeen(CampaignState state, IUnitCatalog catalog, List<BattleUnit> real, Contact contact, bool neutral)
        {
            var seen = new List<BattleUnit>();
            int extra = 0;
            // A stand-in of `ini` (null: the median of its kind) in `like`'s place: under its tag while that unit isn't shown itself, else its own.
            void Add(BattleUnit like, string ini, bool ownTag, bool hideRole)
            {
                BattleUnit stand = Stand(state, catalog, like, hideRole, ini);
                if (stand == null)
                {
                    if (!ownTag)
                        seen.Add(like);
                    return;
                }
                if (ownTag)
                    stand.Tag = $"{like.Tag}~seen{++extra}";
                seen.Add(stand);
            }
            if (contact.Identified)
            {
                if (contact.Units.Count == 0)
                    return real;
                var left = new List<BattleUnit>(real);
                var missing = new List<string>();
                foreach (string ini in contact.Units)
                {
                    int i = left.FindIndex(u => u.UnitIni == ini);
                    if (i < 0)
                    {
                        missing.Add(ini);
                        continue;
                    }
                    seen.Add(left[i]);
                    left.RemoveAt(i);
                }
                foreach (string ini in missing)
                {
                    bool spare = left.Count > 0;
                    BattleUnit like = spare ? left[0] : real[0];
                    if (spare)
                        left.RemoveAt(0);
                    // (Identified: its role is known, the true loadout's.)
                    Add(like, ini, !spare, false);
                }
                return seen;
            }
            int count = Math.Max(1, contact.Count);
            for (int i = 0; i < count; i++)
                Add(real[Math.Min(i, real.Count - 1)], null, i >= real.Count, neutral);
            return seen;
        }

        // (0.23: the auto-resolve window adds a 'with possible others' expected loss; the
        // odds had left out an enemy field's unseen fighters, which the battle then fought) The battle as Assumed has it, with
        // the enemy units in reach the player has no contact on in it too (Unseen's), each as the median class of its kind (Stand),
        // where it is: what the possible others would cost were they there, without telling what they are. Null with none.
        public static BattlePlan WithOthers(BattlePlan plan, CampaignState state, IUnitCatalog catalog)
        {
            if (Unseen(plan, state) == 0)
                return null;
            var others = new BattlePlan { Engagement = plan.Engagement, Dispersed = plan.Dispersed, Weather = plan.Weather };
            others.Units.AddRange(Assumed(plan, state, catalog).Units);
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId == plan.Engagement.EnemySideId && !Seen(state, plan, u)))
                others.Units.Add(Stand(state, catalog, unit) ?? unit);
            return others;
        }

        // An enemy unit the player has a contact on (its group's, identified or not), or one not of a group at sea (a defence
        // ashore, a base's aircraft taking off): those it can weigh. (0.22 R4) The AI's sorties from its fields within reach
        // (BattleUnit.FieldSortie, Battles.EnemySorties) only once their field's aircraft were seen (FieldSeen): else they come
        // as a surprise, "possible others".
        public static bool Seen(CampaignState state, BattlePlan plan, BattleUnit unit)
        {
            if (!state.Definition.fogOfWar)
                return true;
            if (unit.FieldSortie)
                return unit.Squadron != null && FieldSeen(state, plan.Engagement.PlayerSideId, state.Base(unit.Squadron.BaseId));
            if (unit.FromField)
                return FieldDefenceSighted(state, plan, unit);
            Mover group = (Mover)unit.TaskForce ?? unit.Flight;
            // ((Rework O3) Not one held as a datum now: dropped for the player, Intel/ContactMarkers.HeldAsDatum.)
            SideIntel intel = state.IntelOf(plan.Engagement.PlayerSideId);
            return group == null || intel.Contacts.ContainsKey(group.Id) && !Intel.ContactMarkers.HeldAsDatum(intel, group.Id);
        }

        // (0.22 R4) An enemy field whose aircraft on the ground a flight of ours saw within FieldSeenHours (SideIntel.Bases, its
        // place's sighting: Invasions.LookAtBases), some there.
        public const double FieldSeenHours = 24;

        public static bool FieldSeen(CampaignState state, string sideId, BaseDefinition field) =>
            field != null && state.IntelOf(sideId).Bases.TryGetValue((state.Definition.ColocatedPort(field) ?? field).id, out BaseSighting seen)
            && seen.Holder == state.OwnerOf(field.id) && seen.ForcesAt is DateTime at && (state.Now - at).TotalHours <= FieldSeenHours && seen.Aircraft > 0;

        // The enemy groups in the battle the player has no contact on: "possible others" (Assumed leaves them out). (0.22 R4: by
        // their battle groups, so the sorties of a field's squadrons count one each.)
        public static int Unseen(BattlePlan plan, CampaignState state) =>
            plan.Units.Where(u => u.SideId == plan.Engagement.EnemySideId && !Seen(state, plan, u))
                .Select(u => u.GroupId).Distinct().Count();

        // (A field's defences stood from up to 300 nm off (Battles.PlaceFields) are what the contact line hides of an enemy field: known only from a
        // sighting of its place (SideIntel.Bases), as that line names them.)
        private static bool FieldDefenceSighted(CampaignState state, BattlePlan plan, BattleUnit unit)
        {
            string player = plan.Engagement.PlayerSideId;
            if (unit.SideId == player || !state.Definition.fogOfWar)
                return true;
            return state.Base(unit.BaseId) is BaseDefinition b && state.IntelOf(player).Bases.TryGetValue((state.Definition.ColocatedPort(b) ?? b).id, out BaseSighting seen)
                   && seen.Holder == state.OwnerOf(b.id) && (seen.LandSeen || seen.SitesNewer);
        }

        // An enemy unit the player knows: a defence ashore, or one of a group identified (its contact).
        public static bool Known(CampaignState state, BattlePlan plan, BattleUnit unit)
        {
            if (unit.FromField)
                return FieldDefenceSighted(state, plan, unit);
            Mover group = (Mover)unit.TaskForce ?? unit.Flight;
            return unit.Kind == BattleUnitKind.Land
                   || group != null && state.IntelOf(plan.Engagement.PlayerSideId).Contacts.TryGetValue(group.Id, out Contact c) && c.Identified;
        }

        // The median class of a side's catalogue (by value, the higher of two) of a kind: surface warships (not landing ships
        // nor merchants), submarines (not ballistic-missile ones), aircraft (not transports); null with none. ((0.26, own ratings) `sideId`
        // null: every side's catalogue, the campaign's.)
        public static string MedianClass(CampaignState state, IUnitCatalog catalog, string sideId, BattleUnitKind kind)
        {
            IEnumerable<CatalogueEntry> entries = state.Definition.catalogue.Where(e => (sideId == null || e.side == sideId) && !e.ground);
            List<(string Unit, double Value)> classes = (kind == BattleUnitKind.Aircraft
                    ? entries.Where(e => e.aircraft && !Airlift.IsTransport(state.Definition, e.unit) && !Tankers.IsTanker(state.Definition, e.unit)).Select(e => (e.unit, Scoring.AircraftValue(catalog.Aircraft(e.unit))))
                    : entries.Where(e => !e.aircraft && catalog.IsSubmarine(e.unit) == (kind == BattleUnitKind.Submarine) && !e.unit.Contains("_ssbn")
                                         && !(state.Definition.ground.lift.TryGetValue(e.unit, out int lift) && lift > 0) && !catalog.Ship(e.unit).Merchant
                                         && !Replenishment.Carrier(state.Definition, e.unit))
                        .Select(e => (e.unit, Scoring.ShipValue(catalog.Ship(e.unit)))))
                .OrderBy(c => c.Item2).ThenBy(c => c.Item1, StringComparer.Ordinal).ToList();
            return classes.Count == 0 ? null : classes[classes.Count / 2].Unit;
        }

        // An unidentified enemy unit as the median class of its kind (a ship full, an aircraft in a loadout of the same role
        // as its own, else its type's first armed one), where it is; null if the enemy's catalogue has none of that kind.
        // ((Audit M20) `ini`: the class to stand as (an identified group's, as its contact last showed it), not the median of its kind.)
        private static BattleUnit Stand(CampaignState state, IUnitCatalog catalog, BattleUnit unit, bool neutral = false, string ini = null)
        {
            BattleUnitKind kind = unit.Kind == BattleUnitKind.Aircraft ? BattleUnitKind.Aircraft
                : ini != null ? (catalog.IsSubmarine(ini) ? BattleUnitKind.Submarine : BattleUnitKind.Ship)
                : unit.Kind == BattleUnitKind.Submarine || catalog.IsSubmarine(unit.UnitIni) ? BattleUnitKind.Submarine : BattleUnitKind.Ship;
            string median = ini ?? MedianClass(state, catalog, unit.SideId, kind);
            if (median == null)
                return null;
            var stand = new BattleUnit
            {
                Tag = unit.Tag, SideId = unit.SideId, Nation = unit.Nation, UnitIni = median, Kind = kind, Position = unit.Position,
                HeadingDeg = unit.HeadingDeg, MissionType = unit.MissionType, AltitudeFt = unit.AltitudeFt, GroupName = unit.GroupName, GroupId = unit.GroupId,
            };
            if (kind == BattleUnitKind.Aircraft)
            {
                AircraftSpec aircraft = catalog.Aircraft(median);
                AirRole role = AirRoles.Of(unit.Flight?.LoadoutName ?? unit.LoadoutName);
                List<LoadoutSpec> armed = aircraft.Loadouts.Where(l => l.Weapons.Values.Sum() > 0).ToList();
                // ((Rework Q3.3) `neutral`: its first armed loadout, whatever the true flight flies (ShownRatings).)
                stand.LoadoutName = ((neutral ? null : armed.FirstOrDefault(l => AirRoles.Of(l.Name) == role)) ?? armed.FirstOrDefault() ?? aircraft.Loadouts.FirstOrDefault())?.Name;
            }
            else
            {
                stand.Hull = new Hull { Id = -1, UnitIni = median, Name = catalog.DisplayName(median) };
                Logistics.Fill(stand.Hull, catalog.Ship(median));
            }
            return stand;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (The statistics study: full statistics over many runs with several parameters (blue always winning or red,
// balanced, Career or Theatre), every number, charts, heatmaps, progression, the fronts, maps showing
// the evolution) What a statistics run adds to the openings harness (OpeningsLongRunTests.Run): the difficulty, the battles' forced winner, the
// war stopped once decided, and the extra files a StatsRecorder writes beside the harness's own (battles with their place and result, every
// group the game master placed or took off by navy and kind, the groups' places each day, the land cells that changed hands, the merchant
// sinkings, a few more daily figures). A test tool only: nothing here is read by the mod.
internal sealed class StatsOptions
{
    public Difficulty Difficulty = Difficulty.Normal;
    // "balanced": every battle as the contact screen's auto-resolve fights it, seeded. "player_best" / "enemy_best": the battle fought BestOf
    // times with other seeds and the result kept that is best for that side (its enemy's combat value destroyed less its own lost): a side that
    // fights every battle as well as the dice allow. "player_total" / "enemy_total": the other side's ships, submarines and aircraft in the battle
    // all destroyed, its own untouched: the bound.
    public string Force = "balanced";
    public int BestOf = 9;
    public bool StopWhenDecided = true;
    // The run's file stem (folder and name, no extension), in place of the openings harness's own.
    public string Stem;
}

internal sealed class StatsRecorder
{
    private readonly StatsOptions _options;
    private CampaignSim _sim;
    private CampaignState _state;
    private DateTime _start;
    private string[] _sides;
    private readonly List<string> _battles = new List<string>(), _placed = new List<string>(), _left = new List<string>(), _groups = new List<string>(),
        _cells = new List<string>(), _series = new List<string>(), _navy = new List<string>(), _sinkings = new List<string>(), _regions = new List<string>();
    private readonly HashSet<BattleReport> _reportsSeen = new HashSet<BattleReport>();
    private readonly HashSet<LaneSinking> _sinkingsSeen = new HashSet<LaneSinking>();
    private readonly Dictionary<int, EngagementNote> _engagements = new Dictionary<int, EngagementNote>();
    private readonly Dictionary<string, int> _merchantsSunk = new Dictionary<string, int>();
    private string _forcedLast = "";
    public int Forced, Fights;
    public string FirstOffer;
    public double FirstOfferDay = -1, TalksDay = -1;
    public readonly Dictionary<string, double> PressureDay = new Dictionary<string, double>();

    private sealed class EngagementNote
    {
        public GeoPoint Point;
        public string Forced;
        public bool Mine;
        public readonly Dictionary<string, int[]> Units = new Dictionary<string, int[]>();
        public readonly Dictionary<string, SortedDictionary<string, int>> Navies = new Dictionary<string, SortedDictionary<string, int>>();
    }

    public StatsRecorder(StatsOptions options) => _options = options;

    // ((Operations are part of everything: points, progression, war will; everything is recorded) Every order
    // and operation of the player's side from the step it is first seen (the campaign drops ended ones after two days, Admiralty.Prune): its
    // status as it changes, its end, its outcome paper's points.
    public StatsPlayer Player;
    private readonly SortedDictionary<int, OrderTrack> _orders = new SortedDictionary<int, OrderTrack>();
    private readonly SortedDictionary<int, OperationTrack> _operations = new SortedDictionary<int, OperationTrack>();
    private readonly HashSet<OrderOutcome> _outcomesSeen = new HashSet<OrderOutcome>();
    private readonly List<string> _opsDaily = new List<string>();

    private sealed class OrderTrack
    {
        public AdmiraltyOrder Order;
        public double Seen, Active = -1, End = -1;
        public OrderStatus Status;
        public bool Handed;
        public int Points, CareerPoints, Direct;
        public string Why;
        public bool Paper;
    }

    private sealed class OperationTrack
    {
        public AdmiraltyOperation Operation;
        public double Seen, Active = -1, End = -1, HandedDay = -1;
        public OrderStatus Status;
        public string HandedLevel;
        public int Points, CareerPoints;
        public string Why;
        public bool Paper;
    }

    private static bool Ended(OrderStatus s) => s is OrderStatus.Completed or OrderStatus.Failed or OrderStatus.Declined or OrderStatus.Lapsed or OrderStatus.Cancelled;

    private void TrackOrders()
    {
        double now = Day(_state.Now);
        foreach (AdmiraltyOrder o in _state.AdmiraltyOrders)
        {
            if (!_state.IsPlayerSide(o.SideId))
                continue;
            if (!_orders.TryGetValue(o.Id, out OrderTrack t))
                _orders[o.Id] = t = new OrderTrack { Order = o, Seen = now, Status = o.Status };
            t.Order = o;
            t.Status = o.Status;
            if (o.Status == OrderStatus.Active && t.Active < 0)
                t.Active = now;
            if (Ended(o.Status) && t.End < 0)
                t.End = now;
            if (o.OperationId != 0 && _state.Operations.FirstOrDefault(p => p.Id == o.OperationId) is AdmiraltyOperation op && op.HandedTo != 0 && o.Status == OrderStatus.Active)
                t.Handed = true;
        }
        foreach (AdmiraltyOperation op in _state.Operations)
        {
            if (!_state.IsPlayerSide(op.SideId))
                continue;
            if (!_operations.TryGetValue(op.Id, out OperationTrack t))
                _operations[op.Id] = t = new OperationTrack { Operation = op, Seen = now, Status = op.Status };
            t.Operation = op;
            t.Status = op.Status;
            if (op.Status == OrderStatus.Active && t.Active < 0)
                t.Active = now;
            if (Ended(op.Status) && t.End < 0)
                t.End = now;
            if (op.HandedTo != 0 && t.HandedDay < 0)
            {
                t.HandedDay = now;
                t.HandedLevel = _state.Command?.Node(op.HandedTo)?.Level.ToString();
            }
        }
        foreach (OrderOutcome oc in _state.Outcomes)
        {
            if (!_outcomesSeen.Add(oc) || !_state.IsPlayerSide(oc.SideId))
                continue;
            if (oc.OperationId != 0 && oc.OrderId == 0 && _operations.TryGetValue(oc.OperationId, out OperationTrack ot))
                (ot.Points, ot.CareerPoints, ot.Why, ot.Paper) = (ot.Points + oc.Points, ot.CareerPoints + oc.CareerPoints, oc.Why, true);
            else if (oc.OrderId != 0 && _orders.TryGetValue(oc.OrderId, out OrderTrack rt))
                (rt.Points, rt.CareerPoints, rt.Why, rt.Paper) = (rt.Points + oc.Points, rt.CareerPoints + oc.CareerPoints, oc.Why, true);
            else if (oc.OperationId != 0 && _operations.TryGetValue(oc.OperationId, out OperationTrack ot2))
                (ot2.Points, ot2.CareerPoints, ot2.Why, ot2.Paper) = (ot2.Points + oc.Points, ot2.CareerPoints + oc.CareerPoints, oc.Why, true);
        }
        if (_outcomesSeen.Count > 2000)
            _outcomesSeen.IntersectWith(_state.Outcomes);
    }

    private void OpsDayRow(int dayNo)
    {
        int Count(Func<OrderTrack, bool> f) => _orders.Values.Count(t => t.Order.OperationId == 0 && f(t));
        int Ops(Func<OperationTrack, bool> f) => _operations.Values.Count(f);
        int promo = 0;
        try
        {
            promo = _state.Mode == CampaignMode.Career ? Promotions.Points(_state) : 0;
        }
        catch (Exception)
        {
        }
        _opsDaily.Add($"{dayNo},{Count(t => t.Status == OrderStatus.Active)},{Ops(t => t.Status == OrderStatus.Active)},{Count(t => t.Status == OrderStatus.Completed)},"
                      + $"{Count(t => t.Status == OrderStatus.Failed)},{Count(t => t.Status == OrderStatus.Declined)},{Count(t => t.Status == OrderStatus.Lapsed)},"
                      + $"{Count(t => t.Status == OrderStatus.Cancelled)},{Ops(t => t.Status == OrderStatus.Completed)},{Ops(t => t.Status == OrderStatus.Failed)},"
                      + $"{_orders.Values.Sum(t => t.Points) + _operations.Values.Sum(t => t.Points)},{promo},{Player?.DirectGroups ?? 0},{Player?.Chases ?? 0},{Player?.SentHome ?? 0},"
                      + $"{Player?.Detailed ?? 0},{Player?.HandedDown ?? 0},{Player?.StrikesFlown ?? 0},{Player?.FrontsSupported ?? 0},{Player?.AirRefused ?? 0},{Player?.Landings ?? 0},{Player?.ForcedDone ?? 0},{Player?.ForcedFailed ?? 0},{Ops(t => t.Status == OrderStatus.Active && t.Operation.HandedTo != 0)}");
    }

    private void WriteOrders(string stem)
    {
        string At(GeoPoint? p) => p is GeoPoint g && !(g.Lat == 0 && g.Lon == 0) ? $"{F(Math.Round(g.Lat, 2))},{F(Math.Round(g.Lon, 2))},{Q(Region(g))}" : ",,";
        string D(double d) => d < 0 ? "" : F(Math.Round(d, 3));
        File.WriteAllLines(stem + "_orders.csv", new[]
        {
            "id,operation,phase,kind,category,title,seen_day,offered_day,active_day,end_day,deadline_day,status,accepted,reward_points,reward_renown,penalty_renown,required,progress,"
            + "took_part,optional,sails,lat,lon,region,base,handed,points,career_points,paper,why",
        }.Concat(_orders.Values.Select(t =>
        {
            AdmiraltyOrder o = t.Order;
            return $"{o.Id},{o.OperationId},{o.Phase},{o.Kind},{Admiralty.CategoryOf(o.Kind)},{Q(o.Title)},{D(t.Seen)},{(o.Offered == default ? "" : D(Day(o.Offered)))},{D(t.Active)},{D(t.End)},"
                   + $"{(o.Deadline == default ? "" : D(Day(o.Deadline)))},{t.Status},{(t.Active >= 0 ? 1 : 0)},{o.RewardPoints},{o.RewardRenown},{o.PenaltyRenown},{o.Required},{F(o.Progress)},"
                   + $"{(o.TookPart ? 1 : 0)},{(o.Optional ? 1 : 0)},{(StatsPlayer.Sails(o) ? 1 : StatsPlayer.Flies(o) ? 2 : 0)},{At(Admiralty.PlaceOf(_state, o))},{Q(o.BaseId)},{(t.Handed ? 1 : 0)},{t.Points},{t.CareerPoints},"
                   + $"{(t.Paper ? 1 : 0)},{Q(t.Why)}";
        })));
        File.WriteAllLines(stem + "_operations.csv", new[]
        {
            "id,template,name,seen_day,offered_day,active_day,end_day,status,accepted,phases,phases_done,phases_failed,bonus_points,planned,handed,handed_day,handed_level,points,career_points,paper,why",
        }.Concat(_operations.Values.Select(t =>
        {
            AdmiraltyOperation op = t.Operation;
            List<OrderTrack> phases = _orders.Values.Where(o => o.Order.OperationId == op.Id).ToList();
            return $"{op.Id},{op.Template},{Q(op.Name)},{D(t.Seen)},{(op.Offered == default ? "" : D(Day(op.Offered)))},{D(t.Active)},{D(t.End)},{t.Status},{(t.Active >= 0 ? 1 : 0)},{op.Phases.Count},"
                   + $"{phases.Count(p => p.Status == OrderStatus.Completed)},{phases.Count(p => p.Status == OrderStatus.Failed)},{op.BonusPoints},{(op.Planned ? 1 : 0)},{(t.HandedDay >= 0 ? 1 : 0)},"
                   + $"{D(t.HandedDay)},{t.HandedLevel},{t.Points + phases.Sum(p => p.Points)},{t.CareerPoints + phases.Sum(p => p.CareerPoints)},{(t.Paper ? 1 : 0)},{Q(t.Why)}";
        })));
        File.WriteAllLines(stem + "_opsdaily.csv", new[]
        {
            "day,orders_active,operations_active,orders_done,orders_failed,orders_declined,orders_lapsed,orders_cancelled,operations_done,operations_failed,order_points,promotion_points,"
            + "direct_groups,chases,sent_home,detailed,handed_down,strikes_flown,fronts_supported,air_refused,landings_ordered,forced_done,forced_failed,operations_handed_now",
        }.Concat(_opsDaily));
    }

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Q(string v) => v == null ? "" : "\"" + v.Replace("\"", "'").Replace("\r", " ").Replace("\n", " ") + "\"";
    private double Day(DateTime t) => (t - _start).TotalDays;
    private string Now() => F(Math.Round(Day(_state.Now), 3));
    private string Region(GeoPoint at) => Rhythm.RegionKey(_state, at);

    private GeoPoint PlaceOf(TaskForce t) => t.AtSea || !(_state.Base(t.PortId) is BaseDefinition berth) ? t.Position : _state.Position(berth);

    // After the openings harness has made its own tally (its hooks kept, ours called after them).
    public void Attach(CampaignSim sim)
    {
        _sim = sim;
        _state = sim.State;
        _start = _state.Now;
        _sides = _state.Definition.sides.Select(s => s.id).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        ContactDefaults.Override = Fight;
        Cast cast = sim.AI.Cast;
        var placing = cast.Placing;
        cast.Placing = (arrival, place, way) =>
        {
            placing?.Invoke(arrival, place, way);
            if (arrival?.SideId == null)
                return;
            GeoPoint? at = place.At ?? (_state.Base(place.PortId) is BaseDefinition port ? _state.Position(port) : (GeoPoint?)null);
            int subs = arrival.Classes.Count(u => sim.Catalog.IsSubmarine(u));
            string kind = GroupTemplates.ById(_state, arrival.TemplateId)?.kind;
            _placed.Add($"{Now()},{arrival.SideId},{arrival.Purpose},{Q(arrival.TemplateId)},{Q(kind)},{Q(arrival.Nation)},{Q(string.Join("+", arrival.Navies.Distinct().OrderBy(n => n, StringComparer.Ordinal)))},"
                        + $"{arrival.Classes.Count},{subs},{(place.At != null ? 1 : 0)},{Q(place.PortId)},{(at is GeoPoint p ? F(Math.Round(p.Lat, 2)) + "," + F(Math.Round(p.Lon, 2)) + "," + Q(Region(p)) : ",,")},"
                        + $"{Q(way)},{arrival.TargetId},{(arrival.WaitAt != null ? "ambush" : arrival.AttackId != 0 ? "attack arm" : arrival.Box != null ? "doorstep" : "")}");
        };
        var leaving = cast.Leaving;
        cast.Leaving = group =>
        {
            leaving?.Invoke(group);
            GeoPoint at = PlaceOf(group);
            bool beaten = sim.AI.Memory(group.SideId)?.Rhythm.BeatenAt.ContainsKey(group.Id) == true;
            _left.Add($"{Now()},{group.SideId},{Q(Commander.KindOf(_state, sim.Catalog, group).ToString())},{Q(Flags.OfTaskForce(_state, sim.Catalog, group, group.Nation))},{group.Ships.Count},"
                      + $"{group.Ships.Count(h => sim.Catalog.IsSubmarine(h.UnitIni))},{(group.AtSea ? 1 : 0)},{(group.Ships.Any(h => h.CastAdded) ? 1 : 0)},{(beaten ? 1 : 0)},"
                      + $"{F(Math.Round(at.Lat, 2))},{F(Math.Round(at.Lon, 2))},{Q(Region(at))}");
        };
        sim.Battles.Fought += (plan, destroyed) =>
        {
            if (plan?.Engagement == null)
                return;
            var note = new EngagementNote { Point = plan.Engagement.Point, Forced = _forcedLast };
            _forcedLast = "";
            foreach (BattleUnit u in plan.Units)
            {
                if (u.SideId == null || u.Kind == BattleUnitKind.Field)
                    continue;
                if (!note.Units.TryGetValue(u.SideId, out int[] n))
                    note.Units[u.SideId] = n = new int[4];
                n[u.Kind == BattleUnitKind.Ship ? 0 : u.Kind == BattleUnitKind.Submarine ? 1 : u.Kind == BattleUnitKind.Aircraft ? 2 : 3]++;
                if (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)
                {
                    if (!note.Navies.TryGetValue(u.SideId, out var navies))
                        note.Navies[u.SideId] = navies = new SortedDictionary<string, int>(StringComparer.Ordinal);
                    string navy = u.Nation ?? (u.Hull != null ? Flags.OfShip(_state, sim.Catalog, u.SideId, u.Hull, null) : null) ?? "?";
                    navies[navy] = navies.TryGetValue(navy, out int k) ? k + 1 : 1;
                }
                if (_state.Mode == CampaignMode.Career && u.TaskForce != null && _state.IsPlayerSide(u.SideId) && Career.Commands(_state, u.TaskForce))
                    note.Mine = true;
            }
            _engagements[plan.Engagement.Id] = note;
        };
        LandFronts fronts = sim.Fronts;
        if (fronts?.On == true)
        {
            fronts.CellTaken += (front, cell, side) => _cells.Add($"{Now()},{cell.Index},{side},taken");
            fronts.CellHandedOver += (front, cell, side) => _cells.Add($"{Now()},{cell.Index},{side},handed");
        }
    }

    public void Detach() => ContactDefaults.Override = null;

    // The battle fought as the options say (every battle the campaign settles: ContactDefaults.Override).
    public AutoResolve.Outcome Fight(CampaignSim sim, BattlePlan plan, int seed, bool fightToEnd = false)
    {
        Fights++;
        AutoResolve.Outcome first = ContactDefaults.FightAsIs(sim, plan, seed, fightToEnd);
        string force = _options.Force ?? "balanced";
        if (force == "balanced")
            return first;
        string player = sim.State.PlayerSideId;
        // ("benchmark": Theatre mode always wins, with some tweaks) The
        // player's best of BestOf, every second try with the auto-resolve window's "Fight to the end": the played Theatre wars he sent won 90 %
        // of their battles with next to none broken off.
        bool bench = force == "benchmark";
        // ((The Career benchmark: always winning for the player's part) In Career only the battles his own command is in:
        // every other battle of his side is its commanders', settled by the same auto-resolve the game runs for them, as it comes.
        if (bench && sim.State.Mode == CampaignMode.Career
            && !plan.Units.Any(u => u.TaskForce != null && sim.State.IsPlayerSide(u.SideId) && Career.Commands(sim.State, u.TaskForce)))
            return first;
        bool forPlayer = bench || force.StartsWith("player", StringComparison.Ordinal);
        bool Fighting(BattleUnit u) => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine || u.Kind == BattleUnitKind.Aircraft;
        bool Winners(BattleUnit u) => sim.State.IsPlayerSide(u.SideId) == forPlayer;
        if (!plan.Units.Any(u => Fighting(u) && Winners(u)) || !plan.Units.Any(u => Fighting(u) && !Winners(u)))
            return first;
        if (force.EndsWith("_total", StringComparison.Ordinal))
        {
            // The loser's fighting units all destroyed, the winner's untouched (its weapons fired as in the fight, the log dropped: it would no
            // longer add up).
            foreach (BattleUnit u in plan.Units.Where(Fighting))
                if (Winners(u))
                {
                    first.Destroyed.Remove(u.Tag);
                    first.Damage.Remove(u.Tag);
                }
                else
                    first.Destroyed.Add(u.Tag);
            first.AirWingLost.RemoveAll(l => sim.State.IsPlayerSide(l.SideId) == forPlayer);
            first.Log = null;
            Forced++;
            _forcedLast = force;
            return first;
        }
        // The best of BestOf fights for that side: the other's combat value destroyed less its own lost.
        double Margin(AutoResolve.Outcome o)
        {
            double m = 0;
            foreach (BattleUnit u in plan.Units.Where(Fighting))
                if (o.Destroyed.Contains(u.Tag))
                    m += (Winners(u) ? -1 : 1) * Value(sim, u);
                else if (o.Damage.TryGetValue(u.Tag, out double d))
                    m += (Winners(u) ? -1 : 1) * Value(sim, u) * d * 0.5;
            m -= o.AirWingLost.Count(l => sim.State.IsPlayerSide(l.SideId) == forPlayer) * 30.0;
            m += o.AirWingLost.Count(l => sim.State.IsPlayerSide(l.SideId) != forPlayer) * 30.0;
            return m;
        }
        AutoResolve.Outcome best = first;
        double bestMargin = Margin(first);
        for (int i = 1; i < _options.BestOf; i++)
        {
            AutoResolve.Outcome o = ContactDefaults.FightAsIs(sim, plan, unchecked(seed + i * 1000003), fightToEnd || bench && i % 2 == 1);
            double m = Margin(o);
            if (m > bestMargin)
            {
                best = o;
                bestMargin = m;
            }
        }
        if (!ReferenceEquals(best, first))
            Forced++;
        _forcedLast = force;
        return best;
    }

    private static double Value(CampaignSim sim, BattleUnit u)
    {
        try
        {
            return Scoring.ValueOf(sim.Catalog, u);
        }
        catch (Exception)
        {
            return u.Kind == BattleUnitKind.Aircraft ? 30 : 100;
        }
    }

    // Each step: the battle reports kept since (the campaign keeps the last hundred only), the merchant sinkings, the war will's marks.
    public void Step()
    {
        TrackOrders();
        foreach (BattleReport r in _state.Reports)
        {
            if (!_reportsSeen.Add(r))
                continue;
            _engagements.TryGetValue(r.EngagementId, out EngagementNote note);
            GeoPoint? at = note?.Point;
            if (at == null && r.StrikeOn != null)
            {
                BaseDefinition struck = _state.Definition.bases.FirstOrDefault(b => b.id == r.StrikeOn || b.name == r.StrikeOn);
                if (struck != null)
                    at = _state.Position(struck);
            }
            string kind = r.IsStrike ? (r.SiteStrike ? "site_strike" : r.MissileStrike ? "missile_strike" : "air_strike") : r.Landing != null ? "landing" : "battle";
            string row = $"{F(Math.Round(Day(r.At == default ? _state.Now : r.At), 3))},{r.EngagementId},{kind},{Q(r.Where)},"
                         + $"{(at is GeoPoint p ? F(Math.Round(p.Lat, 2)) + "," + F(Math.Round(p.Lon, 2)) + "," + Q(Region(p)) : ",,")},"
                         + $"{(r.AutoResolved ? 1 : 0)},{(r.OtherCommanders ? 1 : 0)},{(note?.Mine == true ? 1 : 0)},{note?.Forced},{r.Outcome},{F(r.Hours)},{Q(r.Striker)},{Q(r.Landing)}";
            foreach (string side in _sides)
            {
                r.Sides.TryGetValue(side, out SideResult s);
                int[] units = note != null && note.Units.TryGetValue(side, out int[] n) ? n : new int[4];
                string navies = note != null && note.Navies.TryGetValue(side, out var v) ? string.Join("|", v.Select(kv => $"{kv.Key}:{kv.Value}")) : "";
                row += $",{s?.Present.Count ?? 0},{s?.ShipsLost ?? 0},{s?.AircraftLost ?? 0},{s?.OthersLost ?? 0},{F(s?.ValueLost ?? 0)},{F(s?.CombatLost ?? 0)},{s?.Points ?? 0},{s?.Renown ?? 0},"
                       + $"{(s?.Victory == true ? 1 : 0)},{units[0]},{units[1]},{units[2]},{units[3]},{Q(navies)}";
            }
            _battles.Add(row);
        }
        if (_engagements.Count > 400)
            foreach (int id in _engagements.Keys.OrderBy(k => k).Take(200).ToList())
                _engagements.Remove(id);
        foreach (LaneSinking s in _state.SeaLanes.Sinkings)
            if (_sinkingsSeen.Add(s))
            {
                _merchantsSunk[s.SideId ?? "?"] = (_merchantsSunk.TryGetValue(s.SideId ?? "?", out int n) ? n : 0) + s.Merchants;
                _sinkings.Add($"{F(Math.Round(Day(s.When), 3))},{s.SideId},{F(Math.Round(s.At.Lat, 2))},{F(Math.Round(s.At.Lon, 2))},{Q(Region(s.At))},{s.Merchants},{F(s.Tonnes)},{F(s.Attack)}");
            }
        if (_sinkingsSeen.Count > 4000)
            _sinkingsSeen.IntersectWith(_state.SeaLanes.Sinkings);
        WarWillState will = _state.WarWill;
        if (will != null)
        {
            foreach (string side in will.PressureReached)
                if (!PressureDay.ContainsKey(side))
                    PressureDay[side] = Day(_state.Now);
            if (will.TalksOpen && TalksDay < 0)
                TalksDay = Day(_state.Now);
            if (will.Offer != null && FirstOffer == null)
            {
                FirstOffer = $"{will.Offer.Kind}";
                FirstOfferDay = Day(_state.Now);
            }
        }
    }

    // Each day's row: the groups where they are, the navies afloat, a few figures a side.
    public void DayRow(int dayNo)
    {
        TrackOrders();
        OpsDayRow(dayNo);
        IUnitCatalog catalog = _sim.Catalog;
        bool career = _state.Mode == CampaignMode.Career;
        var regionShips = new SortedDictionary<(string Region, string Side), int[]>();
        foreach (TaskForce t in _state.TaskForces.Where(t => t.Ships.Count > 0))
        {
            GeoPoint at = PlaceOf(t);
            string kind = t.Convoy != null ? (t.Convoy.Troops ? "troop convoy" : "convoy") : Commander.KindOf(_state, catalog, t).ToString();
            int subs = t.Ships.Count(h => catalog.IsSubmarine(h.UnitIni));
            string task = "";
            if (!_state.IsPlayerSide(t.SideId) && _sim.AI.Memory(t.SideId)?.TaskOf(t.Id) is AiTask ai)
                task = ai is LaneTask l ? "Lane " + l.Kind : ai.GetType().Name.Replace("Task", "");
            string region = Region(at);
            _groups.Add($"{dayNo},{t.SideId},{t.Id},{Q(kind)},{Q(Flags.OfTaskForce(_state, catalog, t, t.Nation))},{t.Ships.Count},{subs},{(t.AtSea ? 1 : 0)},"
                        + $"{(t.Ships.Any(h => h.CastAdded) ? 1 : 0)},{F(Math.Round(at.Lat, 2))},{F(Math.Round(at.Lon, 2))},{Q(region)},"
                        + $"{(career && _state.IsPlayerSide(t.SideId) && Career.Commands(_state, t) ? 1 : 0)},{Q(task)}");
            if (t.Convoy == null)
            {
                var key = (region ?? "", t.SideId);
                if (!regionShips.TryGetValue(key, out int[] n))
                    regionShips[key] = n = new int[3];
                n[0]++;
                n[1] += t.Ships.Count;
                n[2] += t.AtSea ? t.Ships.Count : 0;
            }
        }
        foreach (var kv in regionShips)
            _regions.Add($"{dayNo},{Q(kv.Key.Region)},{kv.Key.Side},{kv.Value[0]},{kv.Value[1]},{kv.Value[2]}");
        foreach (string side in _sides)
        {
            List<Hull> hulls = _state.TaskForces.Where(t => t.SideId == side && t.Convoy == null).SelectMany(t => t.Ships).ToList();
            foreach (var g in hulls.GroupBy(h => Flags.OfShip(_state, catalog, side, h, h.Nation) ?? "?").OrderBy(g => g.Key, StringComparer.Ordinal))
                _navy.Add($"{dayNo},{side},{Q(g.Key)},{g.Count()},{g.Count(h => catalog.IsSubmarine(h.UnitIni))},{g.Count(h => h.CastAdded)}");
            int capitals = 0;
            foreach (Hull h in hulls)
                try
                {
                    if (BattleImportance.IsCapital(catalog, h))
                        capitals++;
                }
                catch (Exception)
                {
                }
            List<LaneSegmentState> lanes = _state.SeaLanes.Segments.Where(s => s.SideId == side).ToList();
            _series.Add($"{dayNo},{side},{hulls.Count},{hulls.Count(h => catalog.IsSubmarine(h.UnitIni))},{capitals},"
                        + $"{_state.TaskForces.Where(t => t.SideId == side && t.Convoy == null && t.AtSea).Sum(t => t.Ships.Count)},"
                        + $"{_state.Flights.Count(f => f.SideId == side)},{_state.PointsOf(side)},{_state.RenownOf(side)},"
                        + $"{lanes.Count},{F(lanes.Count == 0 ? 100 : lanes.Average(s => s.Quality))},{F(lanes.Count == 0 ? 100 : lanes.Min(s => s.Quality))},"
                        + $"{lanes.Count(s => s.Quality < 50)},{F(_state.SeaLanes.TonnageOf(side))},{(_merchantsSunk.TryGetValue(side, out int ms) ? ms : 0)},"
                        + $"{(_state.IsPlayerSide(side) ? _state.War.Battles : 0)},{(_state.IsPlayerSide(side) ? _state.War.Won : 0)},{(_state.IsPlayerSide(side) ? _state.War.Lost : 0)},"
                        + $"{(_state.IsPlayerSide(side) ? _state.War.Strikes : 0)},{Try(() => Rhythm.CapOf(_state))},{Try(() => Rhythm.HisAfloat(_state))},{Try(() => Rhythm.AirCapOf(_state))},"
                        + $"{Try(() => Rhythm.HisLandAircraft(_state))}");
        }
    }

    private static string Try(Func<int> read)
    {
        try
        {
            return read().ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return "";
        }
    }

    // The campaign's own fixed things, once a campaign (the first run writes them): its land cells, bases, sea regions' labels and a land mask.
    public void WriteStatics(string folder, string id)
    {
        string cellsFile = Path.Combine(folder, $"static_{id}_cells.csv");
        LandFronts fronts = _sim.Fronts;
        if (!File.Exists(cellsFile) && fronts?.On == true)
            File.WriteAllLines(cellsFile, new[] { "index,lat,lon,start_side,front,country" }.Concat(fronts.Map.Cells.Select(c =>
                $"{c.Index},{F(Math.Round(c.Centre.Lat, 3))},{F(Math.Round(c.Centre.Lon, 3))},{fronts.SideOf(fronts.StartOwner[c.Index])},{Q(fronts.FrontOf(c))},{Q(c.Country)}")));
        string basesFile = Path.Combine(folder, $"static_{id}_bases.csv");
        if (!File.Exists(basesFile))
            File.WriteAllLines(basesFile, new[] { "id,name,kind,lat,lon,region" }.Concat(_state.Definition.bases.Select(b =>
            {
                GeoPoint p = _state.Position(b);
                return $"{b.id},{Q(b.name)},{b.kind},{F(Math.Round(p.Lat, 3))},{F(Math.Round(p.Lon, 3))},{Q(Region(p))}";
            })));
        string regionsFile = Path.Combine(folder, $"static_{id}_regions.csv");
        if (!File.Exists(regionsFile) && _state.Sectors != null)
            File.WriteAllLines(regionsFile, new[] { "id,lat,lon" }.Concat(_state.Sectors.SectorIds.Select((s, i) =>
                $"{Q(s)},{(i < _state.Sectors.Labels.Length ? F(Math.Round(_state.Sectors.Labels[i].Lat, 2)) + "," + F(Math.Round(_state.Sectors.Labels[i].Lon, 2)) : ",")}")));
        string landFile = Path.Combine(folder, $"static_{id}_land.txt");
        if (!File.Exists(landFile))
        {
            // The land mask at a quarter degree, a row a line from the north, run lengths ("water land water ..."), from the nav grid.
            GeoBounds b = _state.Definition.bounds;
            const double step = 0.25;
            int cols = (int)Math.Round((b.lonMax - b.lonMin) / step), rows = (int)Math.Round((b.latMax - b.latMin) / step);
            var lines = new List<string> { $"{F(b.latMax)},{F(b.lonMin)},{F(step)},{cols},{rows}" };
            NavGrid nav = _sim.Orders.Nav;
            for (int r = 0; r < rows; r++)
            {
                var runs = new List<int>();
                bool land = false;
                int run = 0;
                for (int c = 0; c < cols; c++)
                {
                    bool here = !nav.IsOpenWater(new GeoPoint(b.latMax - (r + 0.5) * step, b.lonMin + (c + 0.5) * step), 1);
                    if (here != land)
                    {
                        runs.Add(run);
                        run = 0;
                        land = here;
                    }
                    run++;
                }
                runs.Add(run);
                lines.Add(string.Join(" ", runs));
            }
            File.WriteAllLines(landFile, lines);
        }
    }

    public void Write(string stem)
    {
        string sideCols = string.Join(",", _sides.Select(x => $"{x}_present,{x}_ships_lost,{x}_air_lost,{x}_others_lost,{x}_value_lost,{x}_combat_lost,{x}_points,{x}_renown,{x}_victory,"
                                                                + $"{x}_ships,{x}_subs,{x}_aircraft,{x}_land,{x}_navies"));
        TrackOrders();
        WriteOrders(stem);
        File.WriteAllLines(stem + "_battles.csv", new[] { "day,engagement,kind,where,lat,lon,region,auto,other_commanders,mine,forced,outcome,hours,striker,landing," + sideCols }.Concat(_battles));
        File.WriteAllLines(stem + "_placed.csv", new[] { "day,side,purpose,template,kind,nation,navies,ships,subs,at_sea,port,lat,lon,region,way,target,p4" }.Concat(_placed));
        File.WriteAllLines(stem + "_left.csv", new[] { "day,side,kind,navy,ships,subs,at_sea,cast,beaten,lat,lon,region" }.Concat(_left));
        File.WriteAllLines(stem + "_groups.csv", new[] { "day,side,id,kind,navy,ships,subs,at_sea,cast,lat,lon,region,mine,task" }.Concat(_groups));
        File.WriteAllLines(stem + "_regions.csv", new[] { "day,region,side,groups,ships,ships_at_sea" }.Concat(_regions));
        File.WriteAllLines(stem + "_cells.csv", new[] { "day,cell,side,how" }.Concat(_cells));
        File.WriteAllLines(stem + "_navy.csv", new[] { "day,side,nation,ships,subs,cast" }.Concat(_navy));
        File.WriteAllLines(stem + "_sinkings.csv", new[] { "day,side,lat,lon,region,merchants,tonnes,attack" }.Concat(_sinkings));
        File.WriteAllLines(stem + "_series.csv", new[]
        {
            "day,side,ships,subs,capitals,ships_at_sea,flights,points,renown,lane_segments,lane_quality_mean,lane_quality_min,lanes_under_50,tonnage,merchants_sunk,"
            + "war_battles,war_won,war_lost,war_strikes,gm_ship_cap,his_afloat,gm_air_cap,his_land_aircraft",
        }.Concat(_series));
    }
}

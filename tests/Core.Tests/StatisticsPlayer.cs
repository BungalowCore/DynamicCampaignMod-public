using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (The statistics study: the Career is actively fought and follows operations, which are part of the statistics, no passive Career;
// operations are part of everything: points, progression, war will; in Theatre Commander the player's groups carry
// operations out, the player controlling most units; the forced
// settings apply to them too) The player a statistics run plays, each hour, in both modes. His ships are under his direct control (the start's
// and each promotion's preset is Release bases: the airfields and their squadrons to their commanders, every task force his).
// - He answers the Admiralty: every order his ships or aircraft can carry out accepted (a SEAL insertion declined where his post may: its
//   battle is never auto-resolved), the first operation of the staff's board taken.
// - He carries them out: for each order under way (an operation's phase too) the nearest fit group of his goes: its target chased where his
//   side knows it, else its area hunted or held; a convoy escorted, a lane covered, a port invaded or a beach landed on by a group with the
//   battalions, a cable tapped by a submarine group; strike orders flown from his nearest field in reach, front air support put on the front.
// - The rest of his groups close with the nearest enemy group his side knows of within ChaseNm that is not far stronger, else hunt the
//   waters where they are (Career: around his post's standing point); a group that needs port (the side AI's own test) goes home first; a
//   landing force without orders stays in port.
// - The forced settings: when his side always wins, every order and phase under way is completed once half its time has
//   run; when the enemy always wins, no ship is sent for them and each fails at the same point (a few may be completed before it by what the battles sink). Through the Admiralty's own ending
//   (Admiralty.End: its points, promotion points, war will and the operation's next phase follow).
// - The benchmark (force "benchmark", Theatre Commander, set after four played saves were set beside the runs: Theatre mode always wins,
//   with some tweaks; no always-lose and no normal benchmark): the always-win player
//   with what the two played Theatre wars did differently. Battles: every second of the 9 tries fought to the end (StatsRecorder.Fight). Of
//   each staff board a fleet action, a land strike or an amphibious operation before the others (Liking). A carrier group closes to
//   StrikeStandOffNm of each strike order and flies it off her deck when no field is in reach (Fly, Follow); the order is done six hours
//   after a strike that was accepted, the next offered sooner. One order in forty fails (Fails).
// - The Career benchmark (adapted the same way: always winning for the player's part, losing for
//   the AI, and faster promotion): the same player for his own command only. The battles his command is in
//   are the best of 9 (StatsRecorder.Fight); the rest of his side's are left as the auto-resolve gives them, not lost: they are its
//   commanders' battles, settled by the code the game runs for them, and in the played wars that part won 15 to 25 % of its battles
//   (natural 16 to 41 %, always losing 5 to 16 %). His promotion points count 1.5 times (Promote, DCM_STATS_PROMO): first promotion on
//   days 9 to 23 in the pilot against days 17 to 28 without, the played captains' on day 3 and day 11.
// A test tool only: nothing here is read by the mod.
internal sealed class StatsPlayer
{
    public const double ChaseNm = 350, StrikeStandOffNm = 250;
    private readonly CampaignSim _sim;
    private readonly CampaignState _state;
    private readonly string _player;
    private readonly bool _forceDone, _forceFail, _bench;
    private readonly Dictionary<int, string> _doing = new Dictionary<int, string>();
    private readonly Dictionary<int, DateTime> _activeSince = new Dictionary<int, DateTime>();
    public int Accepted, Declined, OperationsTaken, HandedDown, Detailed, Chases, SentHome, OrdersGiven, ForcedDone, ForcedFailed, Landings;

    public StatsPlayer(CampaignSim sim, string force = null)
    {
        _sim = sim;
        _state = sim.State;
        _player = sim.State.PlayerSideId;
        _bench = force == "benchmark";
        _forceDone = _bench || force != null && force.StartsWith("player", StringComparison.Ordinal);
        _forceFail = force != null && force.StartsWith("enemy", StringComparison.Ordinal);
    }

    private bool InCareer => _state.Mode == CampaignMode.Career;

    // The orders ships carry out by sailing somewhere.
    public static bool Sails(AdmiraltyOrder o) =>
        o.Kind is OrderKind.Intercept or OrderKind.CoverConvoy or OrderKind.HuntSubmarine or OrderKind.Interdict or OrderKind.Blockade or OrderKind.DefendBase
            or OrderKind.Barrier or OrderKind.ClearRoute or OrderKind.FleetAction or OrderKind.CoverLane or OrderKind.PrepareBeach or OrderKind.Rescue
            or OrderKind.CapturePort or OrderKind.LandBeach or OrderKind.CableTap;

    // The orders flown: front air support (a strike squadron put on the front, FrontSupports.Assign, "once, and it flies by itself"), a strike
    // on a base, a land site or a rail junction (a flight armed with a strike loadout at the nearest field of his in reach, sent at it once airborne).
    public static bool Flies(AdmiraltyOrder o) => o.Kind == OrderKind.AirSupport || o.Kind == OrderKind.LandStrike;

    public static bool Takes(AdmiraltyOrder o) => Sails(o) || Flies(o);

    public int DirectGroups { get; private set; }
    public int StrikesFlown, FrontsSupported, AirRefused, DeckStrikes;
    private readonly Dictionary<int, (string Callsign, DateTime At, bool Sent)> _strikes = new Dictionary<int, (string, DateTime, bool)>();
    private readonly HashSet<int> _supported = new HashSet<int>(), _struck = new HashSet<int>();
    private int _callsigns;

    private static readonly MethodInfo EndOrder = typeof(Admiralty).GetMethod("End", BindingFlags.Instance | BindingFlags.NonPublic, null,
        new[] { typeof(AdmiraltyOrder), typeof(OrderStatus), typeof(bool), typeof(string), typeof(bool) }, null);

    public void Hour()
    {
        Admiralty adm = _sim.Admiralty;
        // The offers answered.
        foreach (AdmiraltyOrder o in _state.AdmiraltyOrders.Where(o => _state.IsPlayerSide(o.SideId) && o.OperationId == 0 && o.Status == OrderStatus.Offered).ToList())
        {
            if (Takes(o))
            {
                if (adm.Accept(o) == null)
                    Accepted++;
            }
            else if (adm.Decline(o) == null)
                Declined++;
        }
        foreach (AdmiraltyOperation op in _state.Operations.Where(o => _state.IsPlayerSide(o.SideId) && o.Status == OrderStatus.Offered)
                     .OrderBy(o => _bench ? Liking(o) : 0).ThenBy(o => o.Id).ToList())
            if (op.Status == OrderStatus.Offered && adm.Accept(op) == null)
                OperationsTaken++;
        if (_forceDone || _forceFail)
            Force(adm);
        Promote();
        if (!_forceFail)
            Fly(adm);
        Drive(adm);
    }

    // (The benchmark) Which operation of the staff's board he takes: as the played Theatre wars took them (Island by Island, 1.0.2: a fleet
    // action, a land strike or an amphibious operation taken from each board, sea control and the convoy run left).
    private static int Liking(AdmiraltyOperation op)
    {
        string template = op.Template.ToString();
        return template == "FleetAction" ? 0 : template == "LandStrike" ? 1 : template == "Amphibious" ? 2 : 3;
    }

    // ((The Career benchmark: faster promotion) His promotion points count PromotionFactor times: each point
    // the game's own rules give him (awards, orders) is topped up through a service event of its own kind, so the rule stays the game's and
    // the pace is the played captains'. 1 (DCM_STATS_PROMO unset): nothing added.
    public static readonly double PromotionFactor =
        double.TryParse(Environment.GetEnvironmentVariable("DCM_STATS_PROMO"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double f) && f > 1 ? f : 1;
    private int _pointsSeen, _pointsAdded;
    private double _pointsCarry;
    public int PromotionPointsAdded => _pointsAdded;

    private void Promote()
    {
        if (!_bench || !InCareer || PromotionFactor <= 1 || _state.Service == null)
            return;
        int own = _state.Service.Points - _pointsAdded;
        if (own > _pointsSeen)
        {
            _pointsCarry += (own - _pointsSeen) * (PromotionFactor - 1);
            int add = (int)Math.Floor(_pointsCarry);
            if (add > 0)
            {
                _pointsCarry -= add;
                _pointsAdded += add;
                _state.Service.Events.Add(new ServiceEvent { At = _state.Now, Kind = "benchmark", Text = "The statistics run's benchmark: promotion points topped up.", Points = add });
            }
        }
        _pointsSeen = own;
    }

    // (The benchmark) One order in forty fails (the played war's 2 of 78), which one by its id and the run's seed.
    private bool Fails(AdmiraltyOrder o) => _bench && unchecked((uint)(o.Id * 2654435761u) ^ (uint)_state.GroupSeed) % 40 == 0;

    // The forced settings: each order and phase under way ended through the Admiralty's own ending.
    private void Force(Admiralty adm)
    {
        foreach (AdmiraltyOrder o in adm.Active.Where(o => o.Kind != OrderKind.SealInsertion).OrderBy(o => o.Id).ToList())
        {
            if (!_activeSince.TryGetValue(o.Id, out DateTime since))
                _activeSince[o.Id] = since = _state.Now;
            if (o.Deadline == default || o.Status != OrderStatus.Active)
                continue;
            try
            {
                bool halfTime = _state.Now >= since.AddHours((o.Deadline - since).TotalHours * 0.5);
                // (The benchmark) A strike order is done once its strike has gone in: six hours after the flight was sent, as the played
                // wars carried out each within half a day, the next one offered after it.
                bool flown = _bench && o.Kind == OrderKind.LandStrike && _struck.Contains(o.Id) && _strikes.TryGetValue(o.Id, out var strike) && (_state.Now - strike.At).TotalHours >= 6;
                if (_forceDone && halfTime && Fails(o))
                {
                    EndOrder.Invoke(adm, new object[] { o, OrderStatus.Failed, true, "Not carried out (the statistics run's benchmark: one order in forty fails).", false });
                    ForcedFailed++;
                }
                else if (_forceDone && (halfTime || flown))
                {
                    o.TookPart = true;
                    EndOrder.Invoke(adm, new object[] { o, OrderStatus.Completed, true, "Carried out (the statistics run's forced setting: every order done).", false });
                    ForcedDone++;
                }
                else if (_forceFail && _state.Now >= since.AddHours((o.Deadline - since).TotalHours * 0.5))
                {
                    EndOrder.Invoke(adm, new object[] { o, OrderStatus.Failed, true, "Not carried out (the statistics run's forced setting: every order failed).", false });
                    ForcedFailed++;
                }
            }
            catch (Exception)
            {
                AirRefused++;
            }
        }
    }

    private IEnumerable<Squadron> HisSquadrons(GeoPoint to) =>
        _state.Squadrons.Where(s => s.SideId == _player && s.BaseId != null && _state.Base(s.BaseId) != null && (!InCareer || Career.CommandsBase(_state, s.BaseId)))
            .OrderBy(s => GeoPoint.DistanceNm(_state.Position(_state.Base(s.BaseId)), to)).ThenBy(s => s.Id);

    private void Fly(Admiralty adm)
    {
        foreach (AdmiraltyOrder o in adm.Active.Where(o => Flies(o) && (adm.OperationOf(o)?.HandedTo ?? 0) == 0).OrderBy(o => o.Id).ToList())
        {
            try
            {
                if (o.Kind == OrderKind.AirSupport)
                {
                    if (_supported.Contains(o.Id) || o.SiteFrontId == null)
                        continue;
                    foreach (Squadron sq in HisSquadrons(o.Area))
                    {
                        bool put = false;
                        foreach (string type in sq.Airframes.Where(a => a.Status == AirframeStatus.Ready).Select(a => a.UnitIni).Distinct().OrderBy(u => u, StringComparer.Ordinal).ToList())
                        {
                            AircraftSpec spec = _sim.Catalog.Aircraft(type);
                            int free = _sim.Supports.Free(sq, type);
                            if (spec == null || free < 2)
                                continue;
                            foreach (LoadoutSpec l in spec.Loadouts.Where(l => _sim.Supports.Usable(l)))
                                if (_sim.Supports.Assign(sq, type, l.Name, Math.Min(free, 8), $"Stat {++_callsigns}", o.SiteFrontId) == null)
                                {
                                    put = true;
                                    break;
                                }
                            if (put)
                                break;
                        }
                        if (put)
                        {
                            _supported.Add(o.Id);
                            FrontsSupported++;
                            break;
                        }
                    }
                    continue;
                }
                // A strike: on its base, its land site or its rail junction.
                BaseDefinition target = o.IsSite ? null : _state.Base(o.BaseId);
                GeoPoint? at = o.IsSite ? Admiralty.PlaceOf(_state, o) : target != null ? _state.Position(target) : (GeoPoint?)null;
                if (at == null || o.IsRailSite && o.SiteRailId == null)
                    continue;
                if (_strikes.TryGetValue(o.Id, out var flown))
                {
                    if (!flown.Sent && _state.Flights.FirstOrDefault(f => f.SideId == _player && f.Name == flown.Callsign) is Flight flight)
                    {
                        string refused = o.IsRailSite ? _sim.Missions.StrikeRail(flight, o.SiteRailId) : o.IsSite ? _sim.Missions.StrikeSite(flight, o.Id) : _sim.Missions.StrikeBase(flight, target);
                        if (refused != null)
                            AirRefused++;
                        else
                        {
                            StrikesFlown++;
                            _struck.Add(o.Id);
                        }
                        _strikes[o.Id] = (flown.Callsign, flown.At, true);
                    }
                    // Another strike half a day later while the order stands.
                    if ((_state.Now - flown.At).TotalHours < 12)
                        continue;
                }
                foreach (Squadron sq in HisSquadrons(at.Value))
                {
                    GeoPoint home = _state.Position(_state.Base(sq.BaseId));
                    PendingFlight pending = null;
                    foreach (var g in sq.Airframes.Where(a => a.Status == AirframeStatus.Ready).GroupBy(a => a.UnitIni).Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
                    {
                        AircraftSpec spec = _sim.Catalog.Aircraft(g.Key);
                        if (spec == null)
                            continue;
                        foreach (LoadoutSpec l in spec.Loadouts.Where(l => BaseStrikes.StrikeLoadout(l.Name) && l.Weapons.Any(w => w.Value > 0 && _sim.Catalog.Weapon(w.Key)?.Land == true)
                                                                           && GeoPoint.DistanceNm(home, at.Value) <= AirOpsList.Radius(spec.RangeNm(l))))
                        {
                            string callsign = $"Stat {++_callsigns}";
                            pending = _sim.Air.Prepare(sq, g.Key, l.Name, Math.Min(g.Count(), 8), callsign, launchWhenReady: true, out _);
                            if (pending != null)
                            {
                                _strikes[o.Id] = (callsign, _state.Now, false);
                                break;
                            }
                        }
                        if (pending != null)
                            break;
                    }
                    if (pending != null)
                        break;
                }
                // (The benchmark) No field of his in reach: off the deck of his nearest carrier at sea within her aircraft's radius, as the
                // played Theatre wars flew them (a carrier group is sent towards each strike order: Drive).
                CarrierAir deckAir = _sim.Air.Deck;
                if (_bench && deckAir != null && (!_strikes.TryGetValue(o.Id, out var last) || (_state.Now - last.At).TotalHours >= 12))
                {
                    bool armed = false;
                    foreach (TaskForce t in _state.TaskForces.Where(t => t.SideId == _player && t.Convoy == null && t.AtSea && (!InCareer || CommandBattles.RunsHimself(_state, t)))
                                 .OrderBy(t => GeoPoint.DistanceNm(t.Position, at.Value)).ThenBy(t => t.Id))
                    {
                        double nm = GeoPoint.DistanceNm(t.Position, at.Value);
                        foreach (Hull hull in deckAir.Carriers(t))
                        {
                            ShipSpec deck = _sim.Catalog.Ship(hull.UnitIni);
                            foreach (CarrierAir.DeckType type in deckAir.Wing(hull).Where(w => w.Flies && w.Launchable >= 2).OrderByDescending(w => w.Launchable).ThenBy(w => w.Type, StringComparer.Ordinal))
                            {
                                AircraftSpec spec = _sim.Catalog.Aircraft(type.Type);
                                if (spec == null)
                                    continue;
                                foreach (LoadoutSpec l in CarrierAir.Loadouts(_sim.Catalog, type.Type, deck, _state.Now.Year)
                                             .Where(l => BaseStrikes.StrikeLoadout(l.Name) && l.Weapons.Any(w => w.Value > 0 && _sim.Catalog.Weapon(w.Key)?.Land == true)
                                                         && nm <= AirOpsList.Radius(spec.RangeNm(l))))
                                {
                                    string callsign = $"Stat {++_callsigns}";
                                    if (deckAir.Prepare(hull, type.Type, l.Name, Math.Min(type.Launchable, 8), callsign, launchWhenReady: true, out _) != null)
                                    {
                                        _strikes[o.Id] = (callsign, _state.Now, false);
                                        DeckStrikes++;
                                        armed = true;
                                        break;
                                    }
                                }
                                if (armed)
                                    break;
                            }
                            if (armed)
                                break;
                        }
                        if (armed)
                            break;
                    }
                }
            }
            catch (Exception)
            {
                AirRefused++;
            }
        }
    }

    private static T Get<T>(Dictionary<int, T> d, int k) => d.TryGetValue(k, out T v) ? v : default;

    private int Warships(TaskForce t) => t.Ships.Count(h => Admiralty.HoldingWarship(_state.Definition, _sim.Catalog, h));

    private bool Boats(TaskForce t) => t.Ships.Count > 0 && t.Ships.All(h => _sim.Catalog.IsSubmarine(h.UnitIni));

    private int Battalions(TaskForce t)
    {
        try
        {
            return _sim.Invasions.Battalions(t);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    // Whether a group suits an order: the warships a hold asks, the battalions a landing asks, a submarine group for a cable; no landing force
    // for anything but a landing.
    private bool Fit(TaskForce t, AdmiraltyOrder o)
    {
        int troops = Battalions(t);
        switch (o.Kind)
        {
            case OrderKind.CapturePort:
                return troops > 0 && _state.Base(o.BaseId) is BaseDefinition port && troops >= _sim.Invasions.Required(t, port);
            case OrderKind.LandBeach:
                return troops > 0;
            case OrderKind.CableTap:
                return Boats(t);
            case OrderKind.LandStrike:
                return troops == 0 && _sim.Air.Deck != null && _sim.Air.Deck.Carriers(t).Count > 0;
            case OrderKind.Rescue:
            case OrderKind.CoverConvoy:
            case OrderKind.CoverLane:
                return troops == 0 && t.Ships.Count > 0 && (Warships(t) >= 1 || Boats(t) && o.Kind == OrderKind.Rescue);
            case OrderKind.Blockade:
            case OrderKind.Barrier:
            case OrderKind.ClearRoute:
            case OrderKind.PrepareBeach:
            case OrderKind.DefendBase:
                return troops == 0 && Warships(t) >= Math.Max(1, o.HoldShips == 0 ? Admiralty.HoldWarships : o.HoldShips);
            default:
                return troops == 0 && (Warships(t) >= 2 || Boats(t));
        }
    }

    private void Drive(Admiralty adm)
    {
        CommandTree tree = _state.Command;
        // ((The benchmark) A strike order too: a carrier group of his closes to within her aircraft's reach of it.)
        List<AdmiraltyOrder> work = _forceFail ? new List<AdmiraltyOrder>()
            : adm.Active.Where(o => (Sails(o) || _bench && o.Kind == OrderKind.LandStrike) && (adm.OperationOf(o)?.HandedTo ?? 0) == 0).OrderBy(o => o.Deadline).ThenBy(o => o.Id).ToList();
        List<TaskForce> mine = _state.TaskForces.Where(t => t.SideId == _player && t.Convoy == null && t.Ships.Count > 0
                                                          && (InCareer ? CommandBattles.RunsHimself(_state, t) : tree == null || !tree.Automatic(t.Id))).OrderBy(t => t.Id).ToList();
        DirectGroups = mine.Count;
        var worn = new HashSet<int>(mine.Where(t => AiTask.NeedsPort(_state, _sim.Catalog, t) != null).Select(t => t.Id));
        // Each order under way: the nearest fit group of his not worn out, one an order (a landing with a covering group besides).
        var job = new Dictionary<int, AdmiraltyOrder>();
        var covers = new Dictionary<int, TaskForce>();
        foreach (AdmiraltyOrder o in work)
        {
            if (!(Admiralty.PlaceOf(_state, o) is GeoPoint place))
                continue;
            TaskForce pick = mine.Where(t => !job.ContainsKey(t.Id) && !covers.ContainsKey(t.Id) && !worn.Contains(t.Id) && Fit(t, o))
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, place)).ThenBy(t => t.Id).FirstOrDefault();
            if (pick == null)
                continue;
            job[pick.Id] = o;
            if (o.Kind is OrderKind.CapturePort or OrderKind.LandBeach
                && mine.Where(t => !job.ContainsKey(t.Id) && !covers.ContainsKey(t.Id) && !worn.Contains(t.Id) && Battalions(t) == 0 && Warships(t) >= 2)
                    .OrderBy(t => GeoPoint.DistanceNm(t.Position, pick.Position)).ThenBy(t => t.Id).FirstOrDefault() is TaskForce cover)
                covers[cover.Id] = pick;
        }
        Detailed = Math.Max(Detailed, job.Count);
        foreach (TaskForce t in mine)
        {
            // Worn out: home first.
            if (worn.Contains(t.Id))
            {
                if (t.AtSea && Get(_doing, t.Id) != "home" && _sim.Missions.ReturnToPort(t) == null)
                {
                    _doing[t.Id] = "home";
                    SentHome++;
                }
                continue;
            }
            bool ordered = job.ContainsKey(t.Id) || covers.ContainsKey(t.Id);
            // A landing force with no orders, a group with nothing to fight with: in port.
            if (!ordered && (Battalions(t) > 0 || Warships(t) == 0 && !Boats(t)))
                continue;
            if (!t.AtSea)
            {
                // Sent home worn out: half a day in port before it sails again.
                if (Get(_doing, t.Id) == "home" && (_state.Now - t.InPortSince).TotalHours < 12)
                    continue;
                _doing.Remove(t.Id);
                if (_sim.Orders.Sortie(t) != null)
                    continue;
            }
            if (job.TryGetValue(t.Id, out AdmiraltyOrder order))
                Follow(t, order);
            else if (covers.TryGetValue(t.Id, out TaskForce landing))
            {
                if (Get(_doing, t.Id) != $"cover:{landing.Id}")
                    Told(t, $"cover:{landing.Id}", _sim.Missions.CoverLanding(t, landing));
            }
            else
                Roam(t, tree);
        }
    }

    private void Told(TaskForce t, string what, string refused)
    {
        if (refused != null)
            return;
        if (Get(_doing, t.Id) != what)
            OrdersGiven++;
        _doing[t.Id] = what;
    }

    private void Follow(TaskForce t, AdmiraltyOrder o)
    {
        string was = Get(_doing, t.Id);
        GeoPoint? place = Admiralty.PlaceOf(_state, o);
        switch (o.Kind)
        {
            case OrderKind.CoverConvoy:
                if (_state.Mover(o.TargetId) is TaskForce convoy && was != $"o{o.Id}:escort")
                    Told(t, $"o{o.Id}:escort", _sim.Missions.Escort(t, convoy));
                return;
            case OrderKind.CoverLane:
                if (o.SegmentId != null && was != $"o{o.Id}:lane")
                    Told(t, $"o{o.Id}:lane", _sim.Missions.CoverLane(t, o.SegmentId));
                return;
            case OrderKind.CapturePort:
                if (_state.Base(o.BaseId) is BaseDefinition port && was != $"o{o.Id}:invade")
                {
                    string refused = _sim.Missions.Invade(t, port);
                    if (refused == null)
                        Landings++;
                    Told(t, $"o{o.Id}:invade", refused);
                }
                return;
            case OrderKind.LandBeach:
                if (o.CellId != null && place is GeoPoint beach && was != $"o{o.Id}:beach")
                {
                    string refused = _sim.Missions.LandBeach(t, o.CellId, beach);
                    if (refused == null)
                        Landings++;
                    Told(t, $"o{o.Id}:beach", refused);
                }
                return;
            case OrderKind.LandStrike:
                // (The benchmark) Her deck within reach: a point StrikeStandOffNm from the target on her side of it, held once there.
                if (place is GeoPoint target && GeoPoint.DistanceNm(t.Position, target) > StrikeStandOffNm + 50 && was != $"o{o.Id}:close")
                    Told(t, $"o{o.Id}:close", _sim.Orders.SetCourse(t, GeoPoint.Offset(target, GeoPoint.BearingDeg(target, t.Position), StrikeStandOffNm), append: false, enterPort: false));
                return;
            case OrderKind.Intercept:
            case OrderKind.FleetAction:
            case OrderKind.HuntSubmarine:
            case OrderKind.Interdict when !o.OnLanes:
            case OrderKind.DefendBase when o.TargetId != 0:
                // Its target where his side knows it: closed with, the course set anew each hour.
                if (o.TargetId != 0 && _state.IntelOf(_player).Contacts.TryGetValue(o.TargetId, out Contact seen))
                {
                    Told(t, $"o{o.Id}:chase", _sim.Orders.SetCourse(t, seen.Position, append: false, enterPort: false));
                    return;
                }
                if (place is GeoPoint hunt && was != $"o{o.Id}:hunt")
                    Told(t, $"o{o.Id}:hunt", _sim.Missions.Hunt(t, hunt, Math.Max(20, Math.Min(o.AreaNm > 0 ? o.AreaNm : 40, 60))));
                return;
            default:
                // An area to hold (a blockade, a barrier, a route, a beach, a base, a rescue, a cable, the enemy's lanes): patrolled well inside its ring.
                if (place is GeoPoint hold && was != $"o{o.Id}:hold")
                    Told(t, $"o{o.Id}:hold", _sim.Missions.Patrol(t, hold, Math.Max(8, Math.Min((o.AreaNm > 0 ? o.AreaNm : 40) * 0.5, 40))));
                return;
        }
    }

    // No order: the nearest enemy group his side knows of, not far stronger, closed with; else (Career) his post's standing point hunted, else
    // the waters where it is.
    private void Roam(TaskForce t, CommandTree tree)
    {
        (Mover Group, Contact Contact) target = ContactMarkers.Enemies(_state)
            .Where(e => e.Contact != null && e.Contact.Kind != ContactKind.Air && GeoPoint.DistanceNm(e.Contact.Position, t.Position) <= ChaseNm
                        && e.Contact.Count <= 2 * t.Ships.Count + 2)
            .OrderBy(e => GeoPoint.DistanceNm(e.Contact.Position, t.Position)).ThenBy(e => e.Contact.MoverId).FirstOrDefault();
        if (target.Contact != null)
        {
            string what = $"chase:{target.Contact.MoverId}";
            if (Get(_doing, t.Id) != what)
                Chases++;
            Told(t, what, _sim.Orders.SetCourse(t, target.Contact.Position, append: false, enterPort: false));
            return;
        }
        GeoPoint? standing = InCareer ? tree?.PlayerNode?.StandingPoint : null;
        string hunt = standing is GeoPoint s ? $"standing:{s.Lat:0.0},{s.Lon:0.0}" : "hunt";
        if (Get(_doing, t.Id) == hunt)
            return;
        GeoPoint at = standing ?? Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(t.Position, (t.Id * 37 + i * 15) % 360, 120))
            .Where(p => _sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Cast<GeoPoint?>().FirstOrDefault() ?? t.Position;
        Told(t, hunt, _sim.Missions.Hunt(t, at, 80));
    }
}

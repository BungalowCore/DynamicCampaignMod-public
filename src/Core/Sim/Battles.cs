using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Contact between opposing forces and the battles that follow:
    // - contact: a player task force or flight and an enemy one within contact range of each other stop the
    //   clock with a pending engagement (only units at sea or in the air, not forces in port or on the ground).
    //   The ranges of a contact depend on how close to land it is (RangesAt, ContactRanges): shorter in
    //   coastal waters than in open sea, and shorter still with a submarine group in it (25 nm; the enemy starts
    //   8-25 nm off: ContactRanges.WithSubmarine);
    // - deployment: the player's units within reach of the contact may join (task forces at sea within the
    //   surface join range; flights and ready aircraft at airfields within the air one); all of the enemy's units at
    //   sea or in the air within reach do. Each group starts where the player places it inside its deployment
    //   zone (round its campaign position, as far as it would move in DeployZoneHours; ships only on water),
    //   heading for the first waypoint the player gave it;
    // - the enemy: the deployment screen shows only an area each enemy group is in (EstimateOf); in the battle
    //   it starts where the campaign map has it (EnemyStart, 0.23), the group in contact on its real bearing from our
    //   nearest group, at its real distance held between the contact's close ranges (40-120 nm in open sea);
    //   (0.23) a stand-off raid beyond its missiles' minimum range of our ships (StandOffStart);
    // - the weather of the place and season (Weather);
    // - (0.23) in a played battle, the air bases of both sides within 300 nm as fields (PlaceFields, Sim/BattleFields);
    // - neutral shipping and whales as busy as the place is (SeaTraffic), and airliners along the airways (AirTraffic);
    // - one contact for all who are in it: other groups within contact range of the other side's groups in it join
    //   it (Detect), rather than making a chain of contacts;
    // - avoiding: it can fail (AvoidChance: speed, night, weather, enemy aircraft, an enemy intercepting), and then the battle must be
    //   fought; if it works, our groups near the enemy withdraw out of contact range, and none of ours in reach
    //   meets those enemy groups again for WithdrawHours unless it closes in (heads for them, or comes within the
    //   close range); the enemy gives up the chase. Nobody sails through the enemy: closing in is a new contact;
    // - convoys: two convoys make no contact, a convoy only joins a battle it is in (within contact range), and in
    //   the battle its merchants run from the enemy once their side detects an enemy ship ((0.24.3) not a submarine) within ScatterNm of one of
    //   them (Scatter); (0.24.3) switched off (ConvoysScatter): they keep together with their escort, which hunts submarines
    //   (Game/Battle/MissionWriter: StationRole=ASW);
    // - result: destroyed units leave the campaign, the others carry on, (0.23) a played battle's groups from where they
    //   ended it (KeepPositions); those who fought make no new contact for AfterBattleHours (or until they have separated, or
    //   either closes on the other); (0.26, 10d F) the side that lost, and any group that broke off, retreats at once on the map
    //   (Battles.Retreat.cs); (those who fought make no contact at all for the quiet's hours, Disengagement.Firm;
    //   the jump, switched off for a day (Battles.InstantRetreat), is back and capped at 30 nm, a rout sailing on into port).
    internal sealed partial class Battles
    {
        // ((P6) Where a land unit the catalogue doesn't know goes (Plugin: the game's log), once a unit: LandVariants.)
        public static Action<string> Missing;
        private static readonly HashSet<string> MissingTold = new HashSet<string>();

        public const double SeparationNm = 110;
        // Avoiding: how long a withdrawal holds at most, and how far beyond contact range it goes.
        public const double WithdrawHours = 6, WithdrawBeyondNm = 25;
        // No new contact between those who just fought, for this long; (0.23: 1 h, and only while they part) nor once two
        // of their task forces are more than CloseInNm nearer each other than they were as it began.
        public const double AfterBattleHours = 1, CloseInNm = 1;
        // How far a convoy's merchants run from the enemy in a battle.
        public const double FleeNm = 40;
        // (0.24.1, B2) A convoy's merchant scatters once an enemy ship or submarine its side detects is this near it (aircraft don't
        // count): BattleOrders.ScatterThreats, Game/Battle/MissionWriter.WriteScatter.
        public const double ScatterNm = 20;
        // (0.24.3: the scatter feature disabled, it still had problems) Whether a convoy's merchants scatter in a battle at all:
        // off, they keep to the convoy's course with its escort (no FleeWay, so no trigger: MissionWriter.WriteScatter). The scatter's
        // code stays, tested with it on, for when it comes back.
        internal bool ConvoysScatter { get; set; }
        // Renown lost for shooting down an airliner.
        public const int AirlinerRenown = 50;
        // A contact within CoastalNm of land is in coastal waters, one beyond OpenSeaNm in open sea.
        public const double CoastalNm = 30, OpenSeaNm = 90;
        // Size of the area an enemy group is shown in (it starts somewhere inside).
        public const double SurfaceEstimateNm = 25, SubmarineEstimateNm = 30, AirEstimateNm = 40;
        // Deployment zones: how far a group may start from its campaign position.
        public const double DeployZoneHours = 1;
        public const double MinSurfaceZoneNm = 10;
        public const double AirZoneNm = 50;
        // Default first waypoint, ahead on the group's course (or towards the contact).
        private const double SurfaceWaypointNm = 20;
        private const double AirWaypointNm = 60;

        private const double DispersedSpacingNm = 4;
        // Ships never start closer than this to each other.
        public const double ShipSeparationNm = 0.5;
        internal const double AircraftSpacingNm = 0.3;
        private const double FlightAltitudeFt = 20000;
        private const double SortieAltitudeFt = 10000;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly NavGrid _nav;
        private readonly AirOperations _air;
        private readonly Logistics _logistics;
        private readonly Orders _orders;
        private readonly SeaTraffic _traffic;
        private readonly AirTraffic _airTraffic;

        // After each battle's result is applied: the plan and the tags of the units destroyed (Admiralty).
        public event Action<BattlePlan, ICollection<string>> Fought;
        // ((Rework M1e) Before a battle's result is applied (its losses not yet taken): the player's awards look at his command as it was.)
        public event Action<BattlePlan, IReadOnlyDictionary<string, Dictionary<string, int>>> Applying;
        // ((Rework G7) A field hit in a battle played (ApplyFields): told as a strike landed, at the weight BattleFields gave it (Admiralty).)
        public event Action<StrikeLanded> FieldHit;

        // The bases' defences ashore (set by CampaignSim; none without it).
        public Invasions Invasions;

        // ((Rework G10; set by CampaignSim, none without it) The squadrons on the land fronts: what is held there is offered to no battle.)
        public FrontSupports Support;

        // (Rework N3) The supply lanes' traffic a battle draws in (set by CampaignSim: Sim/Lanes/LaneTraffic.For; none without it): its groups,
        // no campaign units, and where each starts, given the engagement and the units already planned.
        public Func<Engagement, IReadOnlyList<BattleUnit>, List<(TaskForce Group, Placement Placement)>> Traffic;

        // (0.23: ships went aground on islands the campaign's heightmap misses) The game's own seabed round each battle
        // (set by the game's session; none: the AI's ways on the campaign's heightmap alone): BattleOrders.Plot checks them on it.
        public SeabedFiles Seabed;

        // ((Rework O3: a correctness divergence) The fog's own sweep (set by CampaignSim: its Detection, with the weather and
        // the land check, Detection.Weather/Nav, and its warm caches), which the raid's spotters (Spotters, RaidHolders) and a battle's
        // sightings (BattleSightings) go through, as the map's sweep sees. Each call made a new Detection before, with no weather and no land.
        // In play the raids are the AI's (RaidHolders asks for the enemy side), whose flat tables have no land check (the land
        // check is the player's side's only): what is new for them is the weather, an AI spotter no longer "holding" a target
        // through a storm its range is cut by; the land check counts only for a raid of the player's side. Without it (a test's Battles alone)
        // one plain Detection of its own, made once, as before.)
        public Detection Detection;
        private Detection _ownDetection;

        private Detection Sight => Detection ?? (_ownDetection ??= new Detection(_state, _catalog));

        public Battles(CampaignState state, IUnitCatalog catalog, NavGrid nav, AirOperations air, Logistics logistics, Orders orders)
        {
            _state = state;
            _catalog = catalog;
            _nav = nav;
            _air = air;
            _logistics = logistics;
            _orders = orders;
            _traffic = new SeaTraffic(state.Definition, nav);
            _airTraffic = new AirTraffic(state.Definition, AirTraffic.FrontOf(state));
        }

        // Randomness of a contact (estimates, enemy starts, traffic): the same every time for one contact, so
        // the screen and the battle agree.
        private static Random Rng(Engagement engagement, int salt) => new Random(unchecked(engagement.Id * 7919 + salt * 104729));

        // Weapon classes that hunt submarines (AswLoadout).
        private static readonly HashSet<SupplyClass> AswClasses = new HashSet<SupplyClass> { SupplyClass.Torpedo, SupplyClass.AntiSubmarine, SupplyClass.Sonobuoy };

        private string PlayerSideId => _state.PlayerSideId;

        // --- Contact --------------------------------------------------------------------------------

        // The closest pair of opposing units within contact range of each other, if any, as a new engagement.
        // The range is that of the waters halfway between them (where the battle would be).
        public Engagement Detect()
        {
            // ((Audit M25) The movers, the index and the lists kept and filled again each step in plain loops, the predicates made
            // once: a new dictionary, three lists and two delegates a step before.)
            List<Mover> movers = _movers;
            _state.MoversInto(movers);
            if (_state.Disengaged.Count > 0)
            {
                _moverIndex.Clear();
                foreach (Mover m in movers)
                    _moverIndex[m.Id] = m;
                _byId = _moverIndex;
                _state.Disengaged.RemoveAll(_over ??= Over);
                _byId = null;
                _moverIndex.Clear();
            }
            if (_state.BrokeAway.Count > 0)
                _state.BrokeAway.RemoveAll(_brokeAwayOver ??= x => _state.Now >= x.Until || _state.Mover(x.MoverId) == null);
            if (_state.Fought.Count > 0)
                _state.Fought.RemoveAll(_foughtOver ??= x => _state.Now >= x.Until);

            List<Mover> ours = _ours, theirs = _theirs;
            ours.Clear();
            theirs.Clear();
            foreach (Mover m in movers)
                (m.SideId == PlayerSideId ? ours : theirs).Add(m);
            // Each of ours against the enemies that were within its reach at the last full look (Lookout), else against all.
            bool full = !Lookout || !Watching(movers, ours, theirs);
            if (full)
            {
                _watched.Clear();
                foreach (Mover m in movers)
                    _watched[m] = m.Position;
                _near.Clear();
            }
            Mover player = null, enemy = null;
            // ((1.0.4 contact rings, S3) The longest ring any group can have (ContactRings.LongestNm, a carrier on Far with an aircraft up),
            // each group's ring worked out once this step (_rings, AircraftUp's _flightsUp), kept between steps and filled again.)
            double closest = double.MaxValue, longest = Math.Max(ContactRings.LongestNm, ContactRanges.OpenSea.ContactNm);
            bool openTheirs = false;
            double openRing = 0;
            _rings.Clear();
            _flightsUpRead = false;
            // ((1.0.4, the thin side's faked hold) Each of his movers looked at afresh this step, the side's sensors where they are now.)
            _theyHold.Clear();
            (Detection ?? _ownDetection)?.BeginHolds();
            _detecting = true;
            try
            {
            foreach (Mover p in ours)
            {
                List<Mover> near = full ? new List<Mover>() : _near[p].Near;
                double clear = double.MaxValue;
                foreach (Mover e in full ? theirs : near)
                {
                    // (Further apart in latitude alone than any contact range and the look-out's margin: that far at least.)
                    double apart = Math.Abs(p.Position.Lat - e.Position.Lat) * LatitudeNm;
                    double d = apart > longest + LookoutNm ? apart : GeoPoint.DistanceNm(p.Position, e.Position);
                    if (full)
                    {
                        if (d > longest + LookoutNm)
                        {
                            clear = Math.Min(clear, d - longest);
                            continue;
                        }
                        near.Add(e);
                    }
                    if (d > longest || d >= closest || !MayMeet(p, e))
                        continue;
                    // ((1.0.4 contact rings, S3) Only at a ring of a side that holds the other group: his ring when he holds it, theirs when
                    // they hold his, the larger when both (Opens); none when neither.)
                    if (!Opens(p, e, d, out bool theirRing, out double ring))
                        continue;
                    // ((No contact if nothing to fight) Two groups neither of which can hurt the other's ships make none.)
                    if (NothingToFight(p, e, d))
                        continue;
                    // ((With search flights too) Nor a patrol flight of ours with nothing aboard for the group.)
                    if (UnarmedPatrol(p, e))
                        continue;
                    closest = d;
                    player = p;
                    enemy = e;
                    openTheirs = theirRing;
                    openRing = ring;
                }
                if (full)
                    _near[p] = (near, clear);
            }
            }
            finally
            {
                _detecting = false;
            }
            // (0.24.3: a raid at stand-off range needs its spotter to initiate the contact) No contact of the usual
            // kind: a stand-off raid holding at its stand-off point, its target held by a spotter of its side, makes one (StandOffContact).
            bool byRaid = false;
            if (player == null && StandOffContact() is (Mover target, Mover raid))
            {
                player = target;
                enemy = raid;
                closest = GeoPoint.DistanceNm(target.Position, raid.Position);
                byRaid = true;
            }
            if (player == null)
                return null;

            Engagement engagement = byRaid ? Open(player, enemy, closest, movers) : Open(player, enemy, closest, movers, openTheirs, openRing);
            // (0.24.3: the spotter initiates the contact) Told as what it is: the raid at its stand-off point, and who holds its target.
            if (byRaid)
            {
                engagement.Announcement = $"Stand-off raid: {(_state.Definition.fogOfWar ? $"an enemy spotter holds {player.Name} and the raid" : $"the raid on {player.Name}")} waits {closest:0} nm off, {Where(engagement.Point)}.";
            }
            return engagement;
        }

        // ((Rework P5, A4: Detect's tail split out, nothing changed in what Detect does) The contact between `player` and `enemy`, `nm` apart, opened:
        // its ranges, the other groups chained into it (`movers`: the state's movers this step), the links, the alert's line. It does not ask
        // CanMeet nor NothingToFight: Detect has, and the game master's surprise submarine (AI/HiddenSubs.Place) needs neither. No other caller.
        // ((1.0.4 contact rings, S3-S4) `ringNm` > 0: opened at a ring (Detect, Opens), `theirs` the enemy's: who opened it, whose ring, its
        // setting and distance, the must-fight and can-join areas round the stretch between the two (Engagement.Ringed), its ranges from that
        // ring (ContactRanges.Ringed). 0: as before (the surprise submarine, a stand-off raid).
        internal Engagement Open(Mover player, Mover enemy, double nm, List<Mover> movers, bool theirs = false, double ringNm = 0)
        {
            double closest = nm;
            var engagement = new Engagement
            {
                Id = _state.NextId(),
                Point = GeoPoint.Midpoint(player.Position, enemy.Position),
                At = _state.Now,
                PlayerSideId = player.SideId,
                EnemySideId = enemy.SideId,
            };
            engagement.Ranges = RangesOf(player, enemy);
            if (ringNm > 0)
            {
                Mover opener = theirs ? enemy : player;
                engagement.TheyOpened = theirs;
                engagement.RingMoverId = opener.Id;
                engagement.RingSetting = opener is TaskForce ringGroup ? SettingOf(ringGroup) : (ContactRing?)null;
                engagement.RingNm = ringNm;
                engagement.RingCentre = opener.Position;
                engagement.HisId = player.Id;
                engagement.TheirId = enemy.Id;
                engagement.HisAt = player.Position;
                engagement.TheirAt = enemy.Position;
                engagement.TheirShownAt = ShownAt(engagement, enemy);
                engagement.ApartNm = nm;
                engagement.ShipJoinNm = ContactRings.ShipJoinNm(ringNm);
                engagement.AirJoinNm = ContactRings.AirJoinNm;
                engagement.Ranges = engagement.Ranges.Ringed(ringNm, engagement.ShipJoinNm, engagement.AirJoinNm);
            }
            engagement.Contacts.Add(player);
            engagement.Contacts.Add(enemy);
            // One contact, not a chain of them: every other group within contact range of a group of the other side in
            // it (that could meet it) is in it too; not a convoy of ours (0.18: the player decides whether ours join:
            // InReach offers them), nor an enemy one when the enemy is attacking (it doesn't bring its convoys into a
            // battle it makes). Whether it is, is settled on the contact without the enemy's convoys; they are chained in after,
            // when it isn't.
            Chain(engagement, movers, enemyConvoys: false);
            engagement.EnemyAttacks = EnemyAttacking(engagement);
            if (!engagement.EnemyAttacks)
                Chain(engagement, movers, enemyConvoys: true);
            Link(engagement);
            // ((1.0.4 contact rings, S3: "They hold him, he doesn't hold them: ... he is surprised (the game's existing surprise announcement)")
            // A ringed contact: surprised when his side does not hold the enemy group (HisHolds); else as before.)
            bool surprised = _state.Definition.fogOfWar && (engagement.Ringed ? !HisHolds(player.SideId, enemy) : !_state.IntelOf(player.SideId).Sees(enemy.Id, _state.Now));
            // Told once it is known whether it waits for the player (TellContact), not here: a group under Avoid contact
            // may break away by itself.
            engagement.Announcement = surprised
                ? $"{player.Name} is attacked by enemy forces we had not seen, {Where(engagement.Point)}."
                : $"Contact: {player.Name} and enemy forces {closest:0} nm apart in {engagement.Ranges.Waters}, {Where(engagement.Point)}.";
            return engagement;
        }

        // ((Rework P5, A3) A contact holding the game master's surprise submarine (TaskForce.HiddenSub; chained into another pair's contact
        // too): no Avoid, and only the boat fights for the enemy (A5).)
        public static bool HiddenSub(Engagement engagement)
        {
            if (engagement == null)
                return false;
            foreach (Mover m in engagement.Contacts)
                if (m is TaskForce { HiddenSub: true })
                    return true;
            return false;
        }

        // ((Not the usual 200 nm join: only what is within 50 nm of the target) The task force
        // the surprise submarine struck: the first of his task forces in its contact (Open puts it first). Null: none.
        internal static TaskForce Struck(Engagement engagement) =>
            engagement?.Contacts.OfType<TaskForce>().FirstOrDefault(t => t.SideId == engagement.PlayerSideId);

        // (In the surprise submarine's contact, whether `at` lies within HiddenSubs.JoinNm of the struck task force: what of his comes into
        // its battle (his groups and flights in the air, his fields and defences ashore). True for any other contact.)
        internal static bool HiddenReach(Engagement engagement, GeoPoint at) =>
            !HiddenSub(engagement) || Struck(engagement) is TaskForce struck && GeoPoint.DistanceNm(struck.Position, at) <= AI.HiddenSubs.JoinNm;

        // ((Plus his aircraft already in the air within 50 nm; only the struck group's own aircraft come as always) In the surprise
        // submarine's contact, whether his flight `flight` aloft off a carrier comes in with her: one off a carrier of the struck task force from
        // anywhere, one off any other carrier only within HiddenSubs.JoinNm of the struck task force. True for any other contact and the enemy's.
        internal static bool HiddenFlightReach(Engagement engagement, Flight flight) =>
            !OthersFlightsWithin50Nm || !HiddenSub(engagement) || flight.SideId != engagement.PlayerSideId
            || Struck(engagement) is TaskForce struck && (struck.Ships.Any(s => s.Id == flight.CarrierHullId) || GeoPoint.DistanceNm(struck.Position, flight.Position) <= AI.HiddenSubs.JoinNm);

        // (Off for the tests' "fails with the rule off" only.)
        internal static bool OthersFlightsWithin50Nm = true;

        // (The join ranges the player is told (the briefing, the deploy screen, the map's rings): HiddenSubs.JoinNm for both in the
        // surprise submarine's contact, else its waters' own.)
        // ((1.0.4 contact rings, S4) A ringed contact's: its ships' and its aircraft's can-join distances, measured from the stretch between the two
        // groups in it (CanJoinAt, JoinArea), not from its point.)
        public static (double Surface, double Air) JoinRanges(Engagement engagement) =>
            HiddenSub(engagement) ? (AI.HiddenSubs.JoinNm, AI.HiddenSubs.JoinNm)
            : engagement.Ringed ? (engagement.ShipJoinNm, engagement.AirJoinNm)
            : (engagement.Ranges.SurfaceJoinNm, engagement.Ranges.AirJoinNm);

        // (Where the map's join rings are centred: on the struck task force in the surprise submarine's contact (what joins is
        // measured from it, HiddenReach), else on the contact's point. The map draws there one ring, "Ships and aircraft can join · 50 nm".)
        public static GeoPoint JoinCentre(Engagement engagement) =>
            HiddenSub(engagement) && Struck(engagement) is TaskForce struck ? struck.Position : engagement.Point;

        // (0.24.3: a raid at stand-off range needs its spotter to initiate the contact) A stand-off raid (StandOffNm: an AI
        // strike that can't fire inside a distance) flies only to its stand-off point (AI.AirMissionTask) and holds there, where it is
        // within StandOffMarginNm and StandOffArriveNm of its minimum range off its target, a group of ours. Held by a spotter of its side
        // (Detection.Holders; no spotters are needed with the fog off, as the AI's strike needs none), that makes the contact: the target
        // and the raid, the spotter coming in with it (RaidHolders). With no spotter holding the target the raid waits (its fuel and
        // time limits as ever). Only when no contact of the usual kind is made (Detect): a raid passing another group of ours within
        // contact range still meets it, as before. The first raid found, in the order of the AI's tasks.
        public const double StandOffArriveNm = 10;

        private (Mover Target, Mover Raid)? StandOffContact()
        {
            foreach (KeyValuePair<string, AI.SideAiState> side in _state.AiSides)
                foreach (AI.AirMissionTask task in side.Value.Tasks.OfType<AI.AirMissionTask>().Where(t => t.Mission == AI.AirMission.Strike && t.MoverId != 0 && t.TargetId != 0))
                {
                    Flight raid = _state.Flights.FirstOrDefault(f => f.Id == task.MoverId);
                    Mover target = raid == null ? null : MoverOf(task.TargetId);
                    if (target == null || target.SideId != PlayerSideId || raid.SideId == PlayerSideId || raid.Route.Count > 0 || Homebound(raid))
                        continue;
                    double standOff = StandOffNm(raid);
                    if (standOff <= 0 || GeoPoint.DistanceNm(raid.Position, target.Position) > standOff + StandOffMarginNm + StandOffArriveNm || !CanMeet(target, raid))
                        continue;
                    if (_state.Definition.fogOfWar && Spotters(raid, target).Count == 0)
                        continue;
                    return (target, raid);
                }
            return null;
        }

        // The units of the raid's side holding `target` on their own sensors now, going home or not a convoy (RaidHolders).
        // ((Rework O3) Through the sim's own sweep, Sight: the weather as the map for every side, the land for the player's side
        // only (an AI raid's spotters see by the flat tables, no land check). Internal for the tests.)
        internal List<Mover> Spotters(Mover raid, Mover target) =>
            Sight.Holders(raid.SideId, target).Where(h => !Homebound(h) && !IsConvoy(h)).ToList();

        // The look-out (0.22, performance: Detect ran every frame, every group of ours against every enemy's, the
        // largest part of a step at x1). A full look notes where every group is, and for each of ours the enemies then within
        // LookoutNm of the longest contact range (OpenSea's, a carrier's since 0.22.1), and how far beyond that range the nearest of the others was
        // (its clearance). The looks after it see only how far each group has gone since (from where it was then: any move,
        // on a course or not, counts) and look at each of ours against those near enemies alone, while it and the enemy that
        // went furthest haven't closed its clearance between them: until then none of the others can be within contact
        // range of it (a pair is at least as far apart as it was, less what both went). Else, or with a group not there at
        // the full look (a sortie, a launch) or one gone, another full look. Only distance is assumed: what else can stop a contact
        // (sightings, rules, disengagements) is looked at every time, as before. Off (Lookout false), every look is a full
        // one (the tests compare the two).
        public bool Lookout = true;
        public const double LookoutNm = 25;
        // Nautical miles in a degree of latitude, at least (the great circle is never shorter than the latitude between).
        private const double LatitudeNm = 60;
        private readonly Dictionary<Mover, GeoPoint> _watched = new Dictionary<Mover, GeoPoint>();
        private readonly Dictionary<Mover, (List<Mover> Near, double ClearNm)> _near = new Dictionary<Mover, (List<Mover>, double)>();

        // Whether the last full look still holds for every one of ours (see Lookout).
        private bool Watching(List<Mover> movers, List<Mover> ours, List<Mover> theirs)
        {
            // (The same groups as then: one gone, sunk or in port, isn't met any more.)
            if (_watched.Count == 0 || _watched.Count != movers.Count)
                return false;
            foreach (Mover m in movers)
                if (!_watched.ContainsKey(m))
                    return false;
            double theirsGone = 0;
            foreach (Mover e in theirs)
                theirsGone = Math.Max(theirsGone, Gone(_watched[e], e.Position));
            foreach (Mover p in ours)
                if (!_near.TryGetValue(p, out var near) || Gone(_watched[p], p.Position) + theirsGone >= near.ClearNm)
                    return false;
            return true;
        }

        // How far a group has gone, at most: up the meridian and along the parallel (a way between the two points, which the
        // great circle is never longer than), each degree at most LongestDegreeNm. Cheaper than the great circle itself.
        private const double LongestDegreeNm = 60.05;

        private static double Gone(GeoPoint was, GeoPoint now) => (Math.Abs(now.Lat - was.Lat) + Math.Abs(now.Lon - was.Lon)) * LongestDegreeNm;

        // The movers by id while disengagements are looked at (Over), so each isn't a search of them all.
        private Dictionary<int, Mover> _byId;
        // ((M25) Detect's own, kept between steps.)
        private readonly Dictionary<int, Mover> _moverIndex = new Dictionary<int, Mover>();
        private readonly List<Mover> _movers = new List<Mover>(), _ours = new List<Mover>(), _theirs = new List<Mover>();
        private Predicate<Disengagement> _over;
        private Predicate<BrokeAway> _brokeAwayOver;
        private Predicate<FoughtPair> _foughtOver;

        private Mover MoverOf(int id) => _byId != null ? (_byId.TryGetValue(id, out Mover m) ? m : null) : _state.Mover(id);

        // Every other group within contact range of a group of the other side in the contact (that could meet it) into it,
        // until none is left to add; never a convoy of ours, the enemy's only with `enemyConvoys`.
        // ((Rework P5: only the boat fights, no other enemy force comes into the battle) A contact holding the game
        // master's surprise submarine chains in no other enemy mover: only his groups near it come in.) ((Only what is within 50 nm)
        // And of his, only those within HiddenSubs.JoinNm of the struck task force (HiddenReach).)
        private void Chain(Engagement engagement, List<Mover> movers, bool enemyConvoys)
        {
            bool boatOnly = HiddenSub(engagement);
            for (bool added = true; added;)
            {
                added = false;
                foreach (Mover m in movers.Where(m => !engagement.Contacts.Contains(m) && !(IsConvoy(m) && (m.SideId == engagement.PlayerSideId || !enemyConvoys))
                                                      && !(boatOnly && (m.SideId != engagement.PlayerSideId || !HiddenReach(engagement, m.Position)))).ToList())
                {
                    // ((1.0.4 contact rings, S4) A ringed contact: those inside its must-fight area (MustFight) that could meet a group of the other
                    // side in it; every mover in that area fights all the same (InReach).)
                    if (engagement.Ringed
                            ? !MustFight(engagement, m.Position) || !engagement.Contacts.Any(c => c.SideId != m.SideId && CanMeet(c.SideId == PlayerSideId ? c : m, c.SideId == PlayerSideId ? m : c))
                            : !engagement.Contacts.Any(c => c.SideId != m.SideId && GeoPoint.DistanceNm(c.Position, m.Position) <= ChainNm(engagement, c, m)
                                                            && CanMeet(c.SideId == PlayerSideId ? c : m, c.SideId == PlayerSideId ? m : c)))
                        continue;
                    engagement.Contacts.Add(m);
                    added = true;
                }
            }
        }

        // (0.24, carrier flights on the map) A carrier and her flights fight together, wherever they are: a contact with a carrier of
        // ours brings all her flights aloft into it, a contact with any of them brings her group (and so all her other flights), even
        // far off. They are in the contact itself (no untick on the deployment screen), each at its real place, and count in
        // auto-resolve. Linked: the ones brought in so, beyond the join range (InReach takes them all the same). The player's only.
        // (0.25, audit F27) In auto-resolve they come in by where they are (WeaponExchange.Arrival): a linked flight by its flying
        // time, a linked group's ships beyond its join range not at all (its wing flies from it), not from the first band as if
        // they were in the contact.
        public void Link(Engagement engagement)
        {
            CarrierAir deck = _air.Deck;
            if (deck == null)
                return;
            for (bool added = true; added;)
            {
                added = false;
                foreach (Mover m in engagement.Contacts.Where(c => c.SideId == engagement.PlayerSideId).ToList())
                {
                    var brought = new List<Mover>();
                    if (m is TaskForce group)
                        brought.AddRange(deck.Carriers(group).SelectMany(h => deck.FlightsAloft(h)).Where(f => HiddenFlightReach(engagement, f)));
                    // ((Nothing comes from a carrier farther off) In the surprise submarine's contact a carrier beyond HiddenSubs.JoinNm of
                    // the struck task force is not brought in by her flight; the struck group's carriers bring their flights aloft as always,
                    // another carrier within it only those within HiddenSubs.JoinNm of the struck group (HiddenFlightReach).)
                    else if (m is Flight flight && flight.CarrierHullId != 0 && deck.HullOf(flight.CarrierHullId, out TaskForce carrier) != null && HiddenReach(engagement, carrier.Position))
                        brought.Add(carrier);
                    foreach (Mover other in brought.Where(b => !engagement.Contacts.Contains(b)))
                    {
                        engagement.Contacts.Add(other);
                        engagement.Linked.Add(other.Id);
                        added = true;
                    }
                }
            }
        }

        // How near `m` must be to `c` of the contact to be drawn into it: the contact's range, but a carrier's 120 nm (0.22.1)
        // only for a pair with a carrier in it, never between a submarine group and another.
        private double ChainNm(Engagement engagement, Mover c, Mover m)
        {
            if (!engagement.Ranges.Carrier)
                return engagement.Ranges.ContactNm;
            ContactRanges pair = RangesOf(c, m);
            return pair.Carrier ? engagement.Ranges.ContactNm : Math.Min(engagement.Ranges.ContactNm, pair.ContactNm);
        }

        // A contact that waits for the player: an alert (it pauses the game), where it is. ((Rework M1g-3b) `important` (BattleImportance, as
        // the fast-forward judges it): marked an important battle, the Options' Last stops filing it under that row.)
        public void TellContact(Engagement engagement, bool important = false)
        {
            Mover ours = engagement.Contacts.FirstOrDefault(m => m.SideId == engagement.PlayerSideId);
            SideMessage told = _state.Tell(engagement.PlayerSideId, engagement.Announcement ?? $"Contact {Where(engagement.Point)}.",
                MessageKind.Contact, MessageLevel.Alert, engagement.Point, ours?.Id ?? 0);
            if (important)
                told?.Stops(FastForwardStop.ImportantBattle);
        }

        // A contact our groups in it break away from by themselves, without asking (their rules: Avoid contact): all of
        // them task forces under those rules (not a landing, not aircraft). ((1.0.4) Convoys only, which was that rule in a contact with no
        // enemy convoy, is gone: State.Rules.)
        // ((Rework P5, A3: Avoid not possible) Never one holding the surprise submarine.)
        // ((1.0.4 contact rings, S6.3) Also one they opened: the one exception to "no Avoid when they opened it"
        // (BreakAwayAllowed, AvoidContactBreaksAwayWhenCaught).)
        public bool AvoidsByItself(Engagement engagement) =>
            engagement.Landing == null && !engagement.AvoidFailed && BreakAwayAllowed(engagement)
            && engagement.Contacts.Where(m => m.SideId == engagement.PlayerSideId).All(m => m is TaskForce t && t.Rules == Rules.AvoidContact);

        // Whether one of our groups and an enemy one can make contact at all (their distance aside).
        private bool CanMeet(Mover ours, Mover enemy) => CanMeet(ours, enemy, fog: true);

        // ((1.0.4 contact rings) CanMeet without its fog half: whether the pair could make contact at all, whoever holds whom (Detect, then
        // Opens). The fog half stays for the groups chained into a contact and the stand-off raid's.)
        private bool MayMeet(Mover ours, Mover enemy) => CanMeet(ours, enemy, fog: false);

        private bool CanMeet(Mover ours, Mover enemy, bool fog)
        {
            // Merchants keep clear of each other: two convoys make no contact.
            if (IsConvoy(ours) && IsConvoy(enemy))
                return false;
            // ((1.0.4) Warships only, under which a group of ours let enemy convoys pass, is gone: State.Rules.)
            // Only an aircraft armed to hunt submarines meets a submarine group (0.18.1: a fighter wouldn't make contact with one),
            // and (0.25: enemy aircraft create no contact with a sub) never the enemy's with ours (AirMeetsSubmarines).
            if (!MayMeetSubmarines(ours, enemy) || !MayMeetSubmarines(enemy, ours))
                return false;
            // Aircraft on their way home (returning, or on the last leg onto a friendly field) make no contact.
            if (Homebound(ours) || Homebound(enemy))
                return false;
            // (0.22.1: a convoy met 4 Backfires on their way to strike Ominato, a Su-24M scout and 2 Su-15s, none
            // there for it) An enemy flight passing by, on a strike at a base, a scouting run or a ferry, makes no contact with
            // our ships: only our aircraft can stop it. ((0.25) A scout no longer meets our submarines either: no enemy aircraft does,
            // MayMeetSubmarines.)
            if (ours is TaskForce && PassingBy(enemy))
                return false;
            if (PassesUnarmed(enemy, ours) || PassesUnarmed(ours, enemy))
                return false;
            // ((Rework G7: the player's strike flights make no contacts with enemy ships on their way; only enemy aircraft can stop
            // them, as already for the enemy's strikes; all strikes, ordered or not) The other way round: `ours` is always the player's.)
            if (enemy is TaskForce && ours is Flight flight && !flight.Returning && flight.Mission?.Kind is MissionKind.StrikeBase or MissionKind.StrikeRail or MissionKind.StrikeSite or MissionKind.FrontSupport)
                return false;
            foreach (Disengagement x in _state.Disengaged)
                if (x.Holds(ours, enemy))
                    return false;
            if (!fog)
                return true;
            // In the fog of war one side must have seen the other (a submarine can pass unheard).
            // ((Rework P1: the enemy may start a fight with any unit of the player's it has not detected, except submarines: a
            // submarine of the player's must be found by sensors first) The enemy's half: true for any of ours but a submarine group while its
            // plan reads the truth (Knowledge.Truth); a group of our submarines still needs a real detection, its units' (the sweep's Sees);
            // a pair that fought within the hour, our side's own (EnemySees, FoughtLately).)
            return !Knowledge.SensorsSweep(_state) || _state.IntelOf(ours.SideId).Sees(enemy.Id, _state.Now) || EnemySees(enemy, ours);
        }

        // (For the loop that was left after A and C: no contact if nothing to fight)
        // Two task forces, either side's (the rule is symmetric, the AI's groups as ours), neither of which can hurt the other's ships, make no
        // contact: they pass each other, no battle asked of the player, nothing to auto-resolve (an exchange between them could only shoot at
        // the other's helicopters). Chosen over a contact told and settled with no battle: nothing to read, nothing to pause the game for, as
        // two convoys pass each other. A group can hurt the other's ships (Hurts) when it isn't leaving (a Withdraw intent: an AI group heading
        // home, a lone ship in transit, a scout; ours under Avoid contact: in the exchange it only defends), with:
        // - a weapon aboard one of its ships (Hull.Ammo, rounds left) for them (anti-ship for a surface ship, anti-submarine for a submarine:
        //   missiles, guns, torpedoes, rockets), reaching them from where they are, or at any range when the battle could close (`closes`: the
        //   other doesn't break away, or this one can catch it, faster and not holding at range (a submarine group only, as the
        //   exchange pursues); two groups both holding never close;
        //   (a carrier group holds only while her wing can hurt the other's ships, HoldsAtRange; never a weapon whose minimum
        //   range is beyond the distance, as the exchange fires: a closing battle only gets nearer);
        // - or aircraft aboard its ships (a carrier's wing as kept, CarrierWings.Aboard; another ship's air group) whose loadout against
        //   them (the one the exchange flies, WeaponExchange.AirWingLoadout) her magazine can still arm (CarrierWings.Armable) and carries
        //   such a weapon (a helicopter only missiles at a ship, as WeaponExchange.May; ((0.26, 10d C) at ships as the exchange flies it:
        //   WeaponExchange.HurtsShips), the other within its strike radius (WeaponExchange.StrikeRadiusNm).
        // Fighters against the other's helicopters don't count. A flight in the pair: the rule doesn't apply (a raid, a patrol, a spotter
        // make their contacts as before). Groups pulled into a contact made by others (Chain) join it as before.
        internal bool NothingToFight(Mover a, Mover b, double nm)
        {
            if (!(a is TaskForce ta) || !(b is TaskForce tb) || ta.Ships.Count == 0 || tb.Ships.Count == 0)
                return false;
            return Hurts(ta, tb, nm) == null && Hurts(tb, ta, nm) == null;
        }

        // ((Fighter patrols stopped the clock again and again for ships they could do nothing against; with
        // search flights too) A flight of the player's on Combat air patrol, Cover or Search with nothing aboard for an enemy task force makes no
        // contact of its own with it: no anti-ship weapon (as SortieNeeds counts an anti-ship aircraft: PrimaryAsuw, Asuw, not a gun) left aboard,
        // nor an anti-submarine one when the group has submarines (a group of submarines only is MayMeetSubmarines' already). In Detect only, as
        // NothingToFight: a contact made by other units still chains it in (Chain asks CanMeet), and a battle near it still takes it. The enemy's
        // flights are unchanged. Asked each step while such a pair stays in range: plain loops, nothing allocated.
        internal bool UnarmedPatrol(Mover ours, Mover enemy)
        {
            if (!(ours is Flight flight) || flight.SideId != PlayerSideId || !(enemy is TaskForce group) || group.Ships.Count == 0)
                return false;
            MissionKind? kind = flight.Mission?.Kind;
            if (kind != MissionKind.Cap && kind != MissionKind.Cover && kind != MissionKind.Search)
                return false;
            bool subs = false;
            foreach (var ship in group.Ships)
                if (_catalog.IsSubmarine(ship.UnitIni))
                {
                    subs = true;
                    break;
                }
            if (!(_catalog.Aircraft(flight.UnitIni) is AircraftSpec spec) || spec.Loadouts.Count == 0)
                return true;
            LoadoutSpec loadout = null;
            foreach (LoadoutSpec l in spec.Loadouts)
                if (l.Name == flight.LoadoutName)
                {
                    loadout = l;
                    break;
                }
            loadout ??= spec.Loadouts[0];
            foreach (KeyValuePair<string, int> carried in loadout.Weapons)
            {
                if (carried.Value <= 0 || flight.Weapons.TryGetValue(carried.Key, out int left) && left <= 0)
                    continue;
                WeaponSpec weapon = _catalog.Weapon(carried.Key);
                if (weapon == null)
                    continue;
                if (weapon.PrimaryAsuw && weapon.Asuw && weapon.Category != AmmoCategory.Gun)
                    return false;
                if (subs)
                {
                    SupplyClass of = SupplyClasses.Of(weapon);
                    if (of == SupplyClass.Torpedo || of == SupplyClass.AntiSubmarine || of == SupplyClass.Sonobuoy)
                        return false;
                }
            }
            return true;
        }

        // What `a` can hurt `b`'s ships with from `nm` off (see NothingToFight): its ship and weapon, or its aircraft and loadout; null: nothing.
        internal string Hurts(TaskForce a, TaskForce b, double nm)
        {
            if (Leaves(a))
                return null;
            bool subs = b.Ships.Any(s => _catalog.IsSubmarine(s.UnitIni)), surface = b.Ships.Any(s => !_catalog.IsSubmarine(s.UnitIni));
            bool aHolds = HoldsAtRange(a, b, nm), bHolds = HoldsAtRange(b, a, nm);
            // (Catching one that breaks away: a submarine group only, as the exchange pursues.)
            // (One that broke off from `a` in their last battle isn't closed on while that quiet runs, BrokeAwayFrom: only
            // weapons in reach count against it.)
            bool closes = !Leaves(b) && !BrokeAwayFrom(b, a) && !(aHolds && bHolds) || !aHolds && IsSubmarineGroup(a) && a.SpeedKnots > b.SpeedKnots + 1e-9;
            bool For(WeaponSpec w) => w != null && (surface && w.Asuw || subs && w.AswWeapon);
            BattleWeather deckWeather = null;
            foreach (Hull hull in a.Ships)
            {
                ShipSpec spec = _catalog.Ship(hull.UnitIni);
                IReadOnlyDictionary<string, int> aboard = hull.Ammo.Count > 0 ? hull.Ammo : (IReadOnlyDictionary<string, int>)Logistics.FullLoad(spec, hull);
                foreach (var ammo in aboard)
                    if (ammo.Value > 0 && _catalog.Weapon(ammo.Key) is WeaponSpec w && For(w) && w.MinRangeNm <= nm + 1e-9 && (closes || w.RangeNm >= nm - 1e-9))
                        return $"{hull.UnitIni}: {ammo.Key}{(closes ? " (closing)" : "")}";
                if (AirHurts(hull, spec, b, nm, subs, surface, deckWeather ??= DeckWeather(a)) is string air)
                    return air;
            }
            return null;
        }

        // (Rework C3) The weather's rules (set by CampaignSim; null: none). The weather where `a` is, for its decks (as the
        // map's: WeatherEffects.At, the hour's); calm without the rules.
        public WeatherEffects WeatherFx;

        private BattleWeather DeckWeather(TaskForce a) => WeatherFx == null ? null : WeatherFx.At(a.Position) is var s ? new BattleWeather { SeaState = s.SeaState, Typhoon = s.Typhoon } : null;

        // What a ship's aircraft (a carrier's wing as kept, CarrierWings.Aboard; another ship's air group) can hurt `b`'s ships (`subs`, `surface`:
        // which of them) with from `nm` off: the type and loadout, or null (see NothingToFight). (Rework C3) None the weather
        // keeps aboard where her group is (`weather`): the auto-resolve's one rule, WeaponExchange.Grounded (every deck's aircraft at sea
        // state 8+ or in a typhoon, helicopters at 7+), so a carrier whose deck is closed on the map makes no contact by her wing alone.
        private string AirHurts(Hull hull, ShipSpec spec, TaskForce b, double nm, bool subs, bool surface, BattleWeather weather = null)
        {
            List<(string Aircraft, int Count)> air = CarrierWings.Tracked(spec, hull) ? CarrierWings.Aboard(spec, hull) : spec.AirGroupOf(hull.Variant, hull.Name);
            Func<LoadoutSpec, bool> armable = CarrierWings.Armable(_catalog, spec, hull);
            foreach (var (type, count) in air.Where(g => g.Count > 0))
            {
                AircraftSpec aircraft = _catalog.Aircraft(type);
                if (aircraft == null || WeaponExchange.Grounded(weather, aircraft.Helicopter, launched: true))
                    continue;
                // (The loadout the exchange would fly it in against them, WeaponExchange.AirWingLoadout, as AirWing arms it.)
                LoadoutSpec loadout = WeaponExchange.AirWingLoadout(aircraft, false, surface, subs, false, _catalog);
                // ((0.26, auto-resolve 10d C) At ships as the exchange flies it now: WeaponExchange.HurtsShips (a stand-off weapon, or bombs
                // only at a ship that can't fight back; an ASW type never; anti-radiation missiles alone sink nothing).)
                if (loadout != null && (armable == null || armable(loadout))
                    && (subs && loadout.Weapons.Any(e => e.Value > 0 && _catalog.Weapon(e.Key) is WeaponSpec w && w.AswWeapon)
                        || surface && WeaponExchange.HurtsShips(aircraft, loadout, b.Ships.Where(s => !_catalog.IsSubmarine(s.UnitIni))
                                                                    .Select(s => (_catalog.Ship(s.UnitIni), s.Ammo.Count > 0 ? s.Ammo : (IReadOnlyDictionary<string, int>)Logistics.FullLoad(_catalog.Ship(s.UnitIni), s)))
                                                                    .ToList(), _catalog, armable))
                    && WeaponExchange.StrikeRadiusNm(aircraft, loadout) >= nm - 1e-9)
                    return $"{hull.UnitIni}: {type} {loadout.Name}";
            }
            return null;
        }

        // A group that breaks away from a battle (WeaponExchange.PrepareBreakOff's Withdraws): an AI group with a Withdraw intent
        // (BattleOrders.Intent), ours under Avoid contact; never a convoy (it scatters only once attacked).
        private bool Leaves(TaskForce t)
        {
            if (t.Convoy != null)
                return false;
            if (_state.IsPlayerSide(t.SideId))
                return t.Rules == Rules.AvoidContact;
            AI.AiTask task = _state.AiSides.TryGetValue(t.SideId, out AI.SideAiState ai) ? ai.TaskOf(t.Id) : null;
            return BattleOrders.Intent(t, task) == BattleIntent.Withdraw;
        }

        // ((A group that broke off counts as leaving for the contact rule until its quiet runs out) Whether `t` broke off
        // or retreated from `enemy` in their last battle and that quiet still runs (CampaignState.BrokeAway). The contact rule's only: the
        // exchange doesn't read it (a contact made fights as ever, erring towards more fighting).
        private bool BrokeAwayFrom(TaskForce t, TaskForce enemy) =>
            _state.BrokeAway.Any(x => x.MoverId == t.Id && x.EnemyId == enemy.Id && _state.Now < x.Until);

        // A group that holds at range in the exchange (WeaponExchange.CanHold): a carrier with aircraft of her wing aboard, no landing ship with it.
        // ((A carrier using its air wing stays at range) Against `other`'s surface ships `nm` off, only while
        // her wing can hurt them (AirHurts), as WeaponExchange.WingHurts.)
        internal bool HoldsAtRange(TaskForce t, TaskForce other, double nm)
        {
            if (t.Ships.Any(s => _catalog.Ship(s.UnitIni).HasRole("Landing")))
                return false;
            bool surface = other.Ships.Any(s => !_catalog.IsSubmarine(s.UnitIni));
            return t.Ships.Any(s => _catalog.Ship(s.UnitIni) is ShipSpec spec && (spec.HasRole("Carrier") || spec.HasRole("CVS")) && CarrierWings.Aboard(spec, s).Any(g => g.Count > 0)
                                    && (!surface || AirHurts(s, spec, other, nm, false, true, DeckWeather(t)) != null));
        }

        // The enemy AI's air mission a flight flies (Core/AI: its side's AirMissionTask for it), or null.
        private AI.AirMissionTask AiMissionOf(Mover mover) =>
            mover is Flight flight && !_state.IsPlayerSide(flight.SideId) && _state.AiSides.TryGetValue(flight.SideId, out AI.SideAiState ai)
                ? ai.Tasks.OfType<AI.AirMissionTask>().FirstOrDefault(t => t.MoverId == flight.Id)
                : null;

        // ((Rework F2) The memory whose tasks fly a side's flights: an AI side's, or the player's commanders' (CommandTree.Memory: his base and
        // carrier commanders' air missions). Only where their raids go home after a battle (RaidsHome), are tracked (MarkTracks) and their
        // standing patrols' losses are remembered (Rewards); AiMissionOf stays the enemy's alone.)
        private AI.SideAiState TaskMemory(string sideId) =>
            _state.IsPlayerSide(sideId) ? _state.Command?.Memory : _state.AiSides.TryGetValue(sideId, out AI.SideAiState ai) ? ai : null;

        private AI.AirMissionTask CommandedMissionOf(Mover mover) =>
            mover is Flight flight && _state.IsPlayerSide(flight.SideId) ? _state.Command?.Memory?.Tasks.OfType<AI.AirMissionTask>().FirstOrDefault(t => t.MoverId == flight.Id) : null;

        // An enemy flight about other business (0.22.1): a strike at a base, a scouting run or a ferry.
        // ((Any player aircraft, even a P-3, had held up a Tu-22 raid; armed ones only) A raid on a base passes an aircraft that can't
        // shoot it (no air-to-air missile aboard; a gun alone is none, as everywhere the AI counts fighters), as it passes ships. Either side's raid.)
        internal bool PassesUnarmed(Mover raid, Mover other) =>
            other is Flight meets && raid is Flight flight && !flight.Returning
            && (AiMissionOf(flight)?.Mission == AI.AirMission.StrikeBase || flight.Mission?.Kind is MissionKind.StrikeBase or MissionKind.StrikeRail or MissionKind.StrikeSite or MissionKind.FrontSupport)
            && !Carries(meets.UnitIni, meets.LoadoutName, meets).Any(w => w.Aaw && w.Missile);

        private bool PassingBy(Mover mover) =>
            AiMissionOf(mover)?.Mission is AI.AirMission.StrikeBase or AI.AirMission.Search or AI.AirMission.Ferry or AI.AirMission.Spot;

        // (0.22.1: every enemy flight within 300 nm joined a convoy's battle) Whether an enemy flight not in the
        // contact joins it: fighters (CAP, cover, escort, interception) and flights at a group in it, or at one that may join
        // it (InReach: a convoy of ours, a group within its join range), do; one passing by, or a strike at another group,
        // doesn't. Flights flying none of the AI's missions (the player's, or one the AI has no task
        // for any more) as before.
        private bool JoinsTheFight(Mover mover, Engagement engagement)
        {
            AI.AirMissionTask task = AiMissionOf(mover);
            if (task == null)
                return true;
            switch (task.Mission)
            {
                case AI.AirMission.StrikeBase:
                case AI.AirMission.Search:
                case AI.AirMission.Ferry:
                    return false;
                // (0.24.3: spotter required) A spotter shadowing a group makes no contact of its own (PassingBy), but joins the fight
                // its raid goes to, to hold the group on the raid's plot (Spotter, MissionOf).
                case AI.AirMission.Spot:
                case AI.AirMission.Strike:
                    return engagement.Contacts.Any(c => c.Id == task.TargetId)
                           || (MoverOf(task.TargetId) is Mover target && target.SideId == engagement.PlayerSideId && InReach(engagement, target.SideId).Contains(target));
                default:
                    return true;
            }
        }

        // ((Rework P1) The enemy's half of CanMeet's test: its plan knows `ours` (Knowledge.Truth) and it is no group of submarines, or its
        // units hold it now (SideIntel.Sees).)
        // ((Rework P1: the video's loop, DecisiveBattleTests.TheVideosLoopIsGone, came back: Midway sailing on at the landing
        // closed on the Minsk Group, which ended their hour, and the enemy's knowledge met them again 15 min later, four times in half an hour)
        // Nothing of the knowing enemy's for `enemy` and `ours` that fought within AfterBattleHours (CampaignState.Fought), closing or not:
        // neither its knowledge nor its units' detection, which its knowledge steers now (the spotters and searches it sends after what it
        // knows: with the knowledge alone barred, red's units held Midway and met her again 25 min after). Only our side's own detection
        // re-opens that pair's contact within the hour. Blind (F7's override) as before P1.)
        // ((Rework P4, D2: just outside contact) Never for a game master's shadow and the group of his it shadows (AI.Rhythm.
        // Shadowing, the pairs of its side's last plan): it never opens the fight itself; he may, by his own detection (OurSees).)
        private bool EnemySees(Mover enemy, Mover ours)
        {
            if (AI.Rhythm.Shadowing(_state, enemy.SideId, enemy.Id, ours.Id))
                return false;
            if (!Knowledge.Truth(_state, enemy.SideId))
                return _state.IntelOf(enemy.SideId).Sees(ours.Id, _state.Now);
            if (FoughtLately(ours, enemy))
                return false;
            return !IsSubmarineGroup(ours) || _state.IntelOf(enemy.SideId).Sees(ours.Id, _state.Now);
        }

        private bool FoughtLately(Mover ours, Mover enemy)
        {
            foreach (FoughtPair x in _state.Fought)
                if ((x.A == ours.Id && x.B == enemy.Id || x.A == enemy.Id && x.B == ours.Id) && _state.Now < x.Until)
                    return true;
            return false;
        }

        // Whether `a` can make contact with `b` as far as submarines go: always, unless `a` is a flight and `b` a submarine group;
        // then only with an ASW loadout (AswLoadout), and only the player's flight with the enemy's boats (AirMeetsSubmarines).
        private bool MayMeetSubmarines(Mover a, Mover b) =>
            !(a is Flight flight && IsSubmarineGroup(b)) || AswLoadout(flight) && AirMeetsSubmarines(_state, a.SideId, b.SideId);

        // (0.25: enemy aircraft create no contact with a sub; only enemy aircraft barred)
        // Whether aircraft of `airSideId` may make contact with a submarine group of `boatSideId`: the enemy's aircraft (the side that
        // isn't the player's: red in East Asia, blue in Red Tide), of any type and an ASW loadout too, never make one with the player's
        // submarines; the player's ASW aircraft meet the enemy's as before (MayMeetSubmarines). A group of submarines only
        // (IsSubmarineGroup): a submarine in a group with surface ships is in the contact those ships make, as ever. One already in a
        // battle (made by ships; ours chained in by a surface contact, or offered on the deployment screen) fights in it whoever is
        // there, auto-resolve included (WeaponExchange unchanged): the rule is about making contacts. The enemy still sees our boats
        // from the air (Detection: an ASW aircraft's 50 nm), and its ships hunt what it sees; its aircraft are no longer sent after
        // them (Commander.Hunt, HuntLeads: they could never meet them).
        public static bool AirMeetsSubmarines(CampaignState state, string airSideId, string boatSideId) =>
            state.IsPlayerSide(airSideId) || !state.IsPlayerSide(boatSideId);

        // The same for a boat by id, as the AI knows it (a contact, a lead): by its side while it is at sea; (0.25)
        // one no longer there (sunk, merged, in port: a stale contact the AI keeps until it forgets it) by the sides alone. In these
        // campaigns the AI's enemy is the player, so its aircraft meet such a boat only when they are the player's (or no side plays).
        public static bool AirMeetsSubmarines(CampaignState state, string airSideId, int boatId) =>
            state.Mover(boatId) is Mover boat
                ? AirMeetsSubmarines(state, airSideId, boat.SideId)
                : state.IsPlayerSide(airSideId) || string.IsNullOrEmpty(state.PlayerSideId);

        // A loadout for submarines: torpedoes, ASW weapons (depth charges, ASW rockets) or sonobuoys. The loadout the flight
        // took off with, not what it has left (a P-3C that dropped its torpedoes still hunts with its sonobuoys).
        public bool AswLoadout(Flight flight)
        {
            LoadoutSpec loadout = _catalog.Aircraft(flight.UnitIni)?.Loadout(flight.LoadoutName);
            return loadout != null && loadout.Weapons.Any(w => w.Value > 0 && AswClasses.Contains(SupplyClasses.Of(_catalog.Weapon(w.Key))));
        }

        // The ranges of a contact here: coastal within CoastalNm of land, open sea beyond OpenSeaNm, graded
        // in between.
        public ContactRanges RangesAt(GeoPoint point) => RangesAt(_nav, point);

        // ((Rework P4, A5) The same from a nav grid alone, for the game master's measure (Rhythm.Measure's exposed groups); open sea without one.)
        public static ContactRanges RangesAt(NavGrid nav, GeoPoint point) => nav == null ? ContactRanges.OpenSea
            : ContactRanges.Between(ContactRanges.Coastal, ContactRanges.OpenSea, (nav.CoastDistanceNm(point) - CoastalNm) / (OpenSeaNm - CoastalNm));

        // The ranges of a contact between two groups: those of the waters halfway between them, closer when either is a
        // submarine group, farther between two task forces with a carrier in either (the rule is for groups: a flight
        // keeps the waters' range).
        private ContactRanges RangesOf(Mover a, Mover b)
        {
            ContactRanges waters = RangesAt(GeoPoint.Midpoint(a.Position, b.Position));
            if (IsSubmarineGroup(a) || IsSubmarineGroup(b))
                return waters.WithSubmarine();
            return a is TaskForce && b is TaskForce && (HasCarrier(a) || HasCarrier(b)) ? waters.WithCarrier() : waters;
        }

        // A task force with a carrier (a fleet carrier or a CVS: Kiev, Minsk, Moskva), whose aircraft see and strike farther
        // (ContactRanges.WithCarrier).
        public bool HasCarrier(Mover mover) =>
            mover is TaskForce t && t.Ships.Any(s => _catalog.Ship(s.UnitIni) is ShipSpec spec && (spec.HasRole("Carrier") || spec.HasRole("CVS")));

        // A task force of submarines only.
        public bool IsSubmarineGroup(Mover mover) => mover is TaskForce t && t.Ships.Count > 0 && t.Ships.All(s => _catalog.IsSubmarine(s.UnitIni));

        // The weather where and when the contact is (the same on the deployment screen and in the battle; rework C1: the game's weather
        // model there and then, the same as the map's).
        public BattleWeather WeatherOf(Engagement engagement) => Weather.At(_state, engagement.Point, engagement.At);

        internal static bool IsConvoy(Mover mover) => mover is TaskForce t && t.Convoy != null;

        private bool Homebound(Mover mover) => mover is Flight f && _air.Homebound(f);

        // (0.22 R5: and tankers, Sim/Tankers: in a battle only when in its contact, never sortied into one off their field.)
        private bool IsTransport(Mover mover) => mover is Flight f && NoSortie(f.UnitIni);

        private bool NoSortie(string unitIni) => Airlift.IsTransport(_state.Definition, unitIni) || Tankers.IsTanker(_state.Definition, unitIni);

        // A side's task forces at sea and flights within reach of the engagement, nearest first. Convoys don't sail
        // to a battle: only those in it (in contact, or within contact range of it) are, ours as the player chooses (the
        // deployment screen), the enemy's not when it is attacking unless in the contact itself (0.18); nor do
        // flights on their way home, nor transports (Airlift) not in contact; nor (0.22.1) an enemy flight about other business
        // (JoinsTheFight); nor (0.23) an enemy task force far from a contact of aircraft (JoinsAnAirContact). (0.25) Within AlwaysJoinNm,
        // all of them.
        public const double AlwaysJoinNm = 100;

        public List<Mover> InReach(Engagement engagement, string sideId) => InReach(engagement, sideId, ignoreTicks: false);

        // ((1.0.4 contact rings) `ignoreTicks`: as if he had ticked none (CanJoin: what is in the fight without his ticks).)
        internal List<Mover> InReach(Engagement engagement, string sideId, bool ignoreTicks)
        {
            // ((Rework P5, A5: only the boat fights) The surprise submarine's contact: for the enemy only its movers in the contact
            // (the boat, and a group chained in as in any contact), nothing within join range, no raid's holders, no carrier pulled in.)
            if (sideId == engagement.EnemySideId && HiddenSub(engagement))
                return engagement.Contacts.Where(m => m.SideId == sideId && _state.Mover(m.Id) != null)
                    .OrderBy(m => GeoPoint.DistanceNm(m.Position, engagement.Point)).ToList();
            // ((Rework G8) A SEAL insertion: our side is the boat's group alone (Admiralty.SealContact), nothing else of ours within reach; the enemy's as in any battle.)
            if (sideId == engagement.PlayerSideId && engagement.Insertion != null)
                return engagement.Contacts.Where(m => m.SideId == sideId && _state.Mover(m.Id) != null).ToList();
            bool airOnly = sideId == engagement.EnemySideId && AirOnly(engagement);
            // ((Only what is within 50 nm) His side in the surprise submarine's contact: his movers in it, and his task forces and
            // flights in the air within HiddenSubs.JoinNm of the struck task force (not at bingo); nothing within the join ranges beyond that, and
            // no carrier pulled in by a flight of hers from farther off (below).)
            bool hiddenOurs = sideId == engagement.PlayerSideId && HiddenSub(engagement);
            // (0.24.3) And the AI's units holding a raid's target, wherever they are (RaidHolders).
            HashSet<int> holders = sideId == engagement.EnemySideId ? RaidHolders(engagement) : new HashSet<int>();
            // ((Tutorial lessons:nothing joins a contact from the air) None of a side the lessons ground (one aloft
            // from before they began: an older save's).
            bool grounded = Lessons.Grounds(_state, sideId);
            // (A ringed contact's far AI groups decided once, nearest first, each joiner counted before the next.)
            Dictionary<int, ContactRings.FarChoice> far = engagement.Ringed ? FarChoices(engagement) : null;
            List<Mover> found = _state.Movers
                // ((Sim/Rebases) Never a flight that took off to rebase: never met; a played battle would hand it its loadout's weapons.)
                .Where(m => !(m is Flight { Unarmed: true }) && !(grounded && m is Flight))
                .Where(m => !hiddenOurs || m.SideId == sideId && (engagement.Contacts.Contains(m)
                                                                  || HiddenReach(engagement, m.Position) && !(m is Flight low && BattleFuel.Of(_state, _air, low).AtBingo)))
                // (0.25: everything within 100 nm of a contact joins) Every group and flight of the
                // side within AlwaysJoinNm of the contact, whatever it is about: a convoy, a transport, a flight on its way home, an enemy
                // flight on other business, an enemy group far from an air contact.
                // (Not a flight at or below bingo: it has the fuel only to get home, and a played battle would
                // start it with none, its field perhaps off the battle map.)
                // ((1.0.4 contact rings, S4) A ringed contact: every group and flight of the side inside its must-fight area (MustFight: within the
                // ring that opened it of the stretch between the two groups in it), which replaces AlwaysJoinNm; beyond it, in the can-join area,
                // those the far rules bring (FarJoins: his by his tick, the AI's by their own order or the useful rule, an AI flight by its mission).)
                .Where(m => m.SideId == sideId && MustFight(engagement, m.Position) && !AtBingo(m)
                            // (0.24: a carrier and her flights linked into the contact come from wherever they are: Link.)
                            || m.SideId == sideId && holders.Contains(m.Id)
                            || m.SideId == sideId && engagement.Linked.Contains(m.Id) && engagement.Contacts.Contains(m)
                            || m.SideId == sideId && engagement.Ringed && (engagement.Contacts.Contains(m) || FarJoins(engagement, m, ignoreTicks, far))
                            || m.SideId == sideId && !engagement.Ringed && (engagement.Contacts.Contains(m)
                                                   || !Homebound(m) && !IsTransport(m) && !(IsConvoy(m) && sideId != engagement.PlayerSideId && engagement.EnemyAttacks)
                                                   && JoinsTheFight(m, engagement) && (!airOnly || JoinsAnAirContact(m, engagement)))
                            && GeoPoint.DistanceNm(m.Position, engagement.Point) <= (IsConvoy(m) && !engagement.Contacts.Contains(m) ? engagement.Ranges.ContactNm : engagement.Ranges.JoinNm(m)))
                .OrderBy(m => GeoPoint.DistanceNm(m.Position, engagement.Point))
                .ToList();
            // (For aircraft, their source carrier or airfield is part of the battle whatever the distance; the only
            // exception, aircraft in a rebase transit never join; both sides) The carrier each flight in it flies from joins too,
            // wherever she is (a field: SourceFields). A rebasing flight is never in it (above), so it brings nothing.
            // (Aircraft from the carrier join: aircraft A joins and pulls the carrier in, and aircraft B from the same
            // carrier but out of reach is pulled in too) And every flight aloft off a carrier in the battle (one pulled in so, or one in it
            // on her own), wherever it is; not a rebasing one.
            if (_air.Deck is CarrierAir deck)
            {
                int before = found.Count;
                for (int i = 0; i < before; i++)
                    if (found[i] is Flight { CarrierHullId: not 0 } flight && deck.HomeOf(flight)?.Group is TaskForce carrier && carrier.SideId == sideId && !found.Contains(carrier)
                        && (!hiddenOurs || HiddenReach(engagement, carrier.Position)))
                        found.Add(carrier);
                var decks = new HashSet<int>(found.OfType<TaskForce>().SelectMany(t => t.Ships).Select(s => s.Id));
                foreach (Flight flight in _state.Flights)
                    if (flight.SideId == sideId && flight.CarrierHullId != 0 && !flight.Unarmed && flight.Rebase == null && decks.Contains(flight.CarrierHullId) && !found.Contains(flight)
                        && !FarErrand(flight, engagement) && HiddenFlightReach(engagement, flight))
                        found.Add(flight);
                // (Those brought in so are linked, both sides, as Link marks the player's carriers: the far-group
                // rules (FarLinked, RemoteLinked: no retreat, no quiet hours, no crew battle for a fight they never saw) cover the enemy's too.)
                for (int i = before; i < found.Count; i++)
                    if (!engagement.Linked.Contains(found[i].Id))
                        engagement.Linked.Add(found[i].Id);
                if (found.Count > before)
                    found = found.OrderBy(m => GeoPoint.DistanceNm(m.Position, engagement.Point)).ToList();
            }
            return found;
        }

        // (A carrier's flight aloft on a strike (a base, a rail node, a land site, an AI's anti-ship raid) or a search
        // more than the air join range (300 nm) from the contact: about its own business, never pulled in by her.)
        private bool FarErrand(Flight flight, Engagement engagement)
        {
            // ((1.0.4 contact rings) In the can-join area of a ringed contact.)
            if (CanJoinAt(engagement, flight.Position, air: true))
                return false;
            if (flight.Mission?.Kind is MissionKind.StrikeBase or MissionKind.StrikeRail or MissionKind.StrikeSite or MissionKind.Search)
                return true;
            return _state.AiSides.TryGetValue(flight.SideId, out AI.SideAiState ai) && ai.TaskOf(flight.Id) is AI.AirMissionTask task
                   && task.Mission is AI.AirMission.Strike or AI.AirMission.StrikeBase or AI.AirMission.StrikeRail or AI.AirMission.Search;
        }

        // (Source bases) The fields the flights in the battle fly from, both sides': in it whatever the distance, as one
        // within the air join range is (BattleFields.InReach, FieldInReach, the AI's sorties). A flight's own field (a port's airfield beside
        // it, BattleFields.FieldOf), still its side's.
        public HashSet<string> SourceFields(Engagement engagement)
        {
            var fields = new HashSet<string>();
            foreach (string side in new[] { engagement.PlayerSideId, engagement.EnemySideId })
            {
                if (side == null)
                    continue;
                // ((1.0.4 contact rings, S4: "A flight's home field beyond 250 nm is placed only when its side has no other field in the battle.
                // Carriers are not touched by this rule.") One beyond the air reach (CanJoinAt) only for a side with no field of its own within it.)
                // (A ringed contact's rule only; a contact opened otherwise places every flight's field, as before.)
                bool fieldNear = engagement.Ringed
                                 && _state.Definition.bases.Any(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == side && CanJoinAt(engagement, BattleFields.PlaceOf(b), air: true));
                foreach (Flight flight in InReach(engagement, side).OfType<Flight>())
                    if (flight.CarrierHullId == 0 && BattleFields.FieldOf(_state.Definition, _air.HomeOf(flight)?.BaseId) is BaseDefinition field && _state.OwnerOf(field.id) == flight.SideId
                        && (!fieldNear || CanJoinAt(engagement, BattleFields.PlaceOf(field), air: true)))
                        fields.Add(field.id);
            }
            return fields;
        }

        // (0.24.3: any AI unit holding the raid's target is put into the raid's battle) The enemy's units that
        // hold the target of a raid in this battle on their own sensors: the raid (an AI strike, up and on its way) is in it, at one of
        // our groups that is too, and the units holding that group are the side's spotters in reach of it (Detection.Holders): the
        // flight shadowing it, an AI ship group or a submarine. They join wherever they are, as they see the group; not those going
        // home nor a convoy. A raid whose target is not in the battle brings those holding the groups of ours it met (it attacks them: MissionOf).
        private HashSet<int> RaidHolders(Engagement engagement)
        {
            var found = new HashSet<int>();
            if (!_state.AiSides.TryGetValue(engagement.EnemySideId, out AI.SideAiState ai))
                return found;
            Detection detection = null;
            foreach (AI.AirMissionTask raid in ai.Tasks.OfType<AI.AirMissionTask>().Where(t => t.Mission == AI.AirMission.Strike && t.MoverId != 0 && t.TargetId != 0))
            {
                Mover target = MoverOf(raid.TargetId);
                if (target != null && target.SideId != engagement.PlayerSideId
                    || !(_state.Flights.FirstOrDefault(f => f.Id == raid.MoverId) is Flight flight) || Homebound(flight))
                    continue;
                // ((1.0.4 contact rings) In a ringed contact's can-join area: CanJoinAt.)
                bool raidIn = engagement.Contacts.Contains(flight) || CanJoinAt(engagement, flight.Position, air: true);
                if (!raidIn)
                    continue;
                // (0.24.3: the scout hadn't joined the battle; a raid bound for Convoy 7 met Convoy 5, and the
                // Su-24M holding Convoy 5 stayed out) Its target when that is in the battle; else the groups of ours it met there, which it
                // attacks (MissionOf), their holders brought in alike.
                List<Mover> held = target != null && (engagement.Contacts.Contains(target) || InReach(engagement, target.SideId).Contains(target))
                    ? new List<Mover> { target }
                    : engagement.Contacts.Where(m => m is TaskForce && m.SideId == engagement.PlayerSideId).ToList();
                detection ??= Sight;
                foreach (Mover group in held)
                    foreach (Mover holder in detection.Holders(engagement.EnemySideId, group).Where(h => !Homebound(h) && !IsConvoy(h)))
                        found.Add(holder.Id);
            }
            return found;
        }

        // (0.23, mirror the map: an unseen group 150-200 nm off sat at the edge of an air battle it took no part in) A
        // contact of aircraft: aircraft in it, and no task forces of both sides (aircraft against aircraft, or against ships); a
        // landing's aside.
        private static bool AirOnly(Engagement engagement) =>
            engagement.Landing == null && engagement.Contacts.Any(m => m is Flight)
            && !(engagement.Contacts.Any(m => m is TaskForce && m.SideId == engagement.PlayerSideId) && engagement.Contacts.Any(m => m is TaskForce && m.SideId == engagement.EnemySideId));

        // An enemy task force joins such a contact only within its contact range of one of our groups in it, or sent after one
        // of them (an interception) or escorting a convoy in it ((rework B2) or covering a landing in it: AI.CoverLandingTask). Flights and
        // convoys keep their own rules.
        private bool JoinsAnAirContact(Mover mover, Engagement engagement)
        {
            if (!(mover is TaskForce) || IsConvoy(mover))
                return true;
            if (engagement.Contacts.Any(c => c.SideId != mover.SideId && GeoPoint.DistanceNm(c.Position, mover.Position) <= engagement.Ranges.ContactNm))
                return true;
            AI.AiTask task = _state.AiSides.TryGetValue(mover.SideId, out AI.SideAiState ai) ? ai.TaskOf(mover.Id) : null;
            return task is AI.InterceptTask intercept && !intercept.Homeward && engagement.Contacts.Any(c => c.Id == intercept.TargetId)
                   || AI.CoverLandingTask.Guarded(task) is int guarded && engagement.Contacts.Any(c => c.Id == guarded);
        }

        // A side's ready aircraft, by squadron and type, at its airfields within reach of the engagement (not transports:
        // Airlift).
        // (0.24: the idle ones only; the armed, held flights are ArmedInReach.)
        public List<(Squadron Squadron, string UnitIni, int Ready)> AirfieldsInReach(Engagement engagement, string sideId)
        {
            HashSet<string> sources = SourceFields(engagement);
            return _state.Squadrons
                .Where(s => FieldInReach(s, engagement, sideId, sources))
                .SelectMany(s => s.Airframes
                    .Where(a => a.Status == AirframeStatus.Ready && !NoSortie(a.UnitIni) && !OnFront(s, a.UnitIni))
                    .GroupBy(a => a.UnitIni)
                    // (A type that can't fly there and back in any loadout from a field beyond 300 nm: not offered.)
                    .Where(g => _catalog.Aircraft(g.Key) is not AircraftSpec spec || spec.Loadouts.Count == 0 || spec.Loadouts.Any(l => SortieReaches(s, g.Key, l, engagement)))
                    .Select(g => (s, g.Key, g.Count())))
                .ToList();
        }

        // (A source field beyond the air join range (300 nm; any distance since the source-bases rule) sends
        // only aircraft that reach the battle and come home in that loadout, as the AI's sorties: twice the way and SortieCombatNm within
        // what it flies above the reserve. Within the air join range, any (as before). Aircraft no longer run dry on the map, so without
        // this a P-3 in a far contact let its field's fighters fight 1,200 nm off and come home.)
        public bool SortieReaches(Squadron squadron, string unitIni, LoadoutSpec loadout, Engagement engagement)
        {
            GeoPoint field = _state.Position(_state.Base(squadron.BaseId));
            double nm = GeoPoint.DistanceNm(field, engagement.Point);
            if (CanJoinAt(engagement, field, air: true) || loadout == null || !(_catalog.Aircraft(unitIni) is AircraftSpec spec))
                return true;
            return 2 * nm + SortieCombatNm <= spec.RangeNm(loadout) * (1 - AirOperations.ReserveFraction);
        }

        // ((Rework G10: can't be used for anything else while assigned) A squadron's aircraft of a type on a land front (Sim/FrontSupports): sent into a battle they would not be
        // ready for their next launch, the day missed. Its other types stay free. Asked as a contact comes up, never each step.)
        // ((1.0.1 frontSupport) On the map only the aircraft it flies are held (FrontSupports.Reserved); in a battle the whole type stays out,
        // in its smallest version: the battle's sortie rows and the field's parked aircraft are not split by the reserve.)
        private bool OnFront(Squadron squadron, string type) => Support?.Holding(squadron, type) != null;

        // (0.24.1, B1) Not a field whose runway is out: nothing is offered from it (the contact screen, the briefing, the sorties).
        // ((Source bases) A field a flight in the battle flies from as well, whatever the distance: SourceFields.)
        // ((Nothing takes off from his airfields: none offered on the deploy screen, none in the auto-resolve) None into the surprise
        // submarine's battle, either side's.)
        // ((Tutorial lessons:grounded until Free play) Nor a field of a side the lessons ground: Lessons.Grounds.)
        // ((Rework G8) Nor ours into a SEAL insertion: only the boat that carries the team takes part, no air, as InReach has it.)
        private bool FieldInReach(Squadron s, Engagement engagement, string sideId, HashSet<string> sources) =>
            !HiddenSub(engagement) && !(engagement.Insertion != null && sideId == engagement.PlayerSideId) && s.SideId == sideId && !Lessons.Grounds(_state, sideId)
            && _state.OwnerOf(s.BaseId) == sideId && !BaseStrikes.Grounded(_state, s.BaseId)
            && (CanJoinAt(engagement, _state.Position(_state.Base(s.BaseId)), air: true) || IsSource(s.BaseId, sources));

        // (Source bases) Whether a base's aircraft fly from one of `sources` (its own field, or the port's airfield beside it).
        private bool IsSource(string baseId, HashSet<string> sources) =>
            sources.Count > 0 && (sources.Contains(baseId) || BattleFields.FieldOf(_state.Definition, baseId) is BaseDefinition field && sources.Contains(field.id));

        // (0.24: armed aircraft can simply be used in battle) A side's armed aircraft held at its airfields within reach, by
        // flight: AIR OPS READY's pending flights (armed, held, not a LAUNCH nor an airlift's), each with the aircraft that can be
        // sent (Armed, not transports or tankers). Their loadout is the flight's own; their weapons and fuel are already drawn. The
        // one source of "armed aircraft at a field", where the alert lines (0.24) add theirs: IsHeldArmed.
        public List<(PendingFlight Pending, Squadron Squadron, int Count)> ArmedInReach(Engagement engagement, string sideId)
        {
            var found = new List<(PendingFlight, Squadron, int)>();
            HashSet<string> sources = SourceFields(engagement);
            foreach (PendingFlight pending in _state.PendingFlights)
                if (IsHeldArmed(pending) && _state.Squadron(pending.SquadronId) is Squadron squadron && FieldInReach(squadron, engagement, sideId, sources)
                    // (From a field beyond 300 nm, only if its loadout flies there and back.)
                    && SortieReaches(squadron, pending.UnitIni, _catalog.Aircraft(pending.UnitIni) is AircraftSpec armed && armed.Loadouts.Count > 0 ? armed.Loadout(pending.LoadoutName) : null, engagement)
                    && ArmedAirframes(pending).Count() is int count && count > 0)
                    found.Add((pending, squadron, count));
            return found;
        }

        // Armed and held on the ground: ready (its arming done), to be launched by the player, not a transport flight's.
        // (0.24: not a relief armed for a patrol, Sim/Reliefs: the station launches it when it is time.)
        public bool IsHeldArmed(PendingFlight pending) => !pending.LaunchWhenReady && pending.Airlift == null && pending.StationId == 0 && pending.ReadyAt <= _state.Now;

        // The aircraft of an armed, held flight that may join a battle.
        public IEnumerable<Airframe> ArmedAirframes(PendingFlight pending) =>
            pending.Airframes.Where(a => a.Status == AirframeStatus.Armed && !NoSortie(a.UnitIni));

        // (0.22: the base's ready squadrons join, sortied) A hold's contact (Landing.Approach): the ready aircraft of a
        // side's squadrons at the base held off (its place: the base and the airfield or port next to it), each type in the
        // first of its loadouts for ships (anti-ship, then strike), else air-to-air, that its field can arm, as many as it can
        // arm (transports aside). The AI's take off in the battle by themselves (Plan); the player's are preset on the
        // deployment screen, and fly when the defence is left to the garrison (Invasions.LeaveToGarrison).
        public List<AirfieldSortie> DefenceSorties(Engagement engagement, string sideId)
        {
            var sorties = new List<AirfieldSortie>();
            // ((Tutorial lessons:grounded until Free play) None from a side the lessons ground: Lessons.Grounds.)
            if (engagement.Landing?.Approach != true || Invasions == null || _state.Base(engagement.Landing.BaseId) is not BaseDefinition b || Lessons.Grounds(_state, sideId))
                return sorties;
            var place = new HashSet<string>(Invasions.Place(b).Select(x => x.id));
            var left = new Dictionary<string, BaseStock>();
            // (0.24.1, B1) Nor from a field whose runway is out.
            foreach (Squadron squadron in _state.Squadrons.Where(s => s.SideId == sideId && place.Contains(s.BaseId) && _state.OwnerOf(s.BaseId) == sideId && !BaseStrikes.Grounded(_state, s.BaseId)))
                foreach (var type in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready && !NoSortie(a.UnitIni) && !OnFront(squadron, a.UnitIni)).GroupBy(a => a.UnitIni))
                {
                    if (!left.TryGetValue(squadron.BaseId, out BaseStock stock))
                        left[squadron.BaseId] = stock = _state.StockOf(squadron.BaseId).Copy();
                    AircraftSpec spec = _catalog.Aircraft(type.Key);
                    // ((1.0.1 d2-loadouts) An anti-ship one the longest-reaching: AirRoles.Pick.)
                    LoadoutSpec loadout = new[] { AI.AirRole.AntiShip, AI.AirRole.Strike, AI.AirRole.AirSuperiority }
                        .Select(role => AI.AirRoles.Pick(spec.LoadoutsIn(_state.Now.Year), role, _catalog, l => Logistics.CanArm(stock, _catalog, l, 1) > 0))
                        .FirstOrDefault(l => l != null);
                    if (loadout == null)
                        continue;
                    int count = Math.Min(type.Count(), Logistics.CanArm(stock, _catalog, loadout, type.Count()));
                    Logistics.Reserve(stock, _catalog, loadout, count);
                    sorties.Add(new AirfieldSortie { Squadron = squadron, UnitIni = type.Key, LoadoutName = loadout.Name, Count = count });
                }
            // (0.24) The player's armed, held flights at the place go too, in the loadout they are armed in (the AI's never wait armed).
            if (_state.IsPlayerSide(sideId))
                foreach (PendingFlight pending in _state.PendingFlights.Where(IsHeldArmed))
                    if (_state.Squadron(pending.SquadronId) is Squadron held && held.SideId == sideId && place.Contains(held.BaseId) && _state.OwnerOf(held.BaseId) == sideId && !BaseStrikes.Grounded(_state, held.BaseId)
                        && ArmedAirframes(pending).Count() is int armed && armed > 0)
                        sorties.Add(new AirfieldSortie { Squadron = held, UnitIni = pending.UnitIni, LoadoutName = pending.LoadoutName, Count = armed, Armed = pending });
            return sorties;
        }

        // (0.22 R4: the AI deploys aircraft from bases within 300 nm of a contact at sea, to match the
        // player, who may add sorties from any field within reach) The AI's airfields within the contact's air join range (AirJoinNm,
        // 300 nm, as the player's) send ready aircraft into the battle, played or auto-resolved alike, as many as the threat calls for
        // (SortieNeeds; before, two thirds of every field went at a lone frigate): against our surface ships
        // (`antiShip` aircraft) each type in its first anti-ship loadout the field can arm, else a strike loadout that can hit ships;
        // against our aircraft (`fighters`) in its first air-to-air one; the nearest fields first, SortieMostPerField from each at
        // most. Each field keeps a share back for its own defence (SortieKeepShare of its ready aircraft, and SortieFightersKept
        // fighters at least, the fighters first), sends none whose way there and back (and SortieCombatNm over the battle) is beyond
        // what its loadout flies above the reserve, nor transports, nor from a field whose runway is out (BaseStrikes), nor from one
        // that sent aircraft into another contact within SortieRespiteHours (SideAiState.FieldSorties, 0.22 R4b: once that battle
        // was applied, RestFields; the same contact planned again, the same sorties); as many as its stock arms (`fieldStocks`, shared with every sortie before it from that field).
        // Not a landing's own base (DefenceSorties sends all of that). Afterwards as the player's sorties: their losses, the rounds
        // from the field's stock (Apply), maintenance on return, battle fuel with HomeField.
        public const double SortieKeepShare = 1.0 / 3, SortieCombatNm = 50, SortieRespiteHours = 2;
        public const int SortieFightersKept = 4, SortieMostPerField = 8, SortieLeast = 2;
        // An anti-ship aircraft's worth against ships (AutoResolve.AircraftRating's anti-ship rating, as the Commander weighs them).
        // ((0.26, own ratings: re-anchored to the new scale) 7 points of the game's ratings, so many of the mod's: 7 x
        // UnitRatings.AnchorSum (746/752), 6.94; the same aircraft against the same fleet.)
        public const double SortieAntiShipRating = 7 * UnitRatings.AnchorSum;

        // What the AI's fields should send at what we brought into a contact (`plan`: ours placed): anti-ship aircraft enough to
        // match Commander.InterceptShare of our surface ships' strength as its side knows them (each ship's AAW, ASuW and ASW
        // ratings once it has identified its group, else the Commander's stand-in a ship), SortieAntiShipRating each; fighters as many as
        // our aircraft (armed or not: what a flight really carries must not show through the fog); none of a kind against
        // none. (0.23: SortieNeeds counts the AI aircraft already there) Less the AI's aircraft already in it, one sortie each: its flights and the
        // defence sorties of a base held against a landing (not the fields' sorties, so a finished plan gives the same; a
        // carrier's deck is no plan unit), anti-ship those still carrying a weapon made for ships, fighters those in an air-to-air
        // loadout with an air-to-air missile left. SortieLeast at least, unless some of that kind are already there (a 4-Backfire
        // raid at a lone frigate: none more).
        public (int AntiShip, int Fighters) SortieNeeds(BattlePlan plan)
        {
            Engagement engagement = plan.Engagement;
            SideIntel intel = _state.IntelOf(engagement.EnemySideId);
            // ((1.0.1, game master takeover, package 4, row 58) A side whose units sweep thin (Knowledge.Thin) knows every surface ship of his by
            // its class (his submarines are no Ship units here).)
            bool thin = Knowledge.Thin(_state, engagement.EnemySideId);
            bool Known(TaskForce t) => !_state.Definition.fogOfWar || thin && !IsSubmarineGroup(t) || intel.Contacts.TryGetValue(t.Id, out Contact c) && c.Identified;
            List<BattleUnit> ships = plan.Units.Where(u => u.SideId == engagement.PlayerSideId && u.Kind == BattleUnitKind.Ship).ToList();
            // ((0.26, own ratings) The mod's own: a class known by its rating, full, with its air group (UnitRatings.Class); one not
            // identified as the median warship of our catalogue (UnitRatings.UnknownShip; 9 before).)
            int unknown = UnitRatings.UnknownShip(_state, _catalog, engagement.PlayerSideId);
            double strength = ships.Sum(u => u.TaskForce != null && Known(u.TaskForce) ? UnitRatings.Sum(UnitRatings.Class(_catalog, u.UnitIni)) : unknown);
            int aircraft = plan.Units.Count(u => u.SideId == engagement.PlayerSideId && u.Kind == BattleUnitKind.Aircraft);
            List<BattleUnit> there = plan.Units.Where(u => u.SideId == engagement.EnemySideId && u.Kind == BattleUnitKind.Aircraft && !u.FieldSortie).ToList();
            int raid = there.Count(u => Carries(u).Any(w => w.PrimaryAsuw && w.Asuw && w.Category != AmmoCategory.Gun));
            int cap = there.Count(u => AI.AirRoles.Of(u.LoadoutName) == AI.AirRole.AirSuperiority && Carries(u).Any(w => w.Aaw && w.Missile));
            int antiShip = ships.Count == 0 ? 0
                : Math.Max(raid > 0 ? 0 : SortieLeast, (int)Math.Ceiling(AI.Commander.InterceptShare * strength / SortieAntiShipRating) - raid);
            // ((1.0.1, game master takeover, package 5: field sorties into every battle) A side the game master owns
            // (AI.Rhythm.OwnsSide): its anti-ship sortie sized by its own measure, the band's top (the peak's factor when a peak is on the battle's
            // region) times his surface strength here, less what its own ships and submarines here bring (by their classes), SortieAntiShipRating
            // each, today's floors kept; none into a battle one of its timed attacks' arms is in (the attack brings its own raid). Its fighters as
            // before. Every other side as before.
            if (ships.Count > 0 && AI.Rhythm.OwnsSide(_state, engagement.EnemySideId))
            {
                AI.SideAiState ai = TaskMemory(engagement.EnemySideId);
                bool attack = ai != null && plan.Units.Any(u => u.SideId == engagement.EnemySideId && u.TaskForce != null
                                                                && (ai.TaskOf(u.TaskForce.Id) is AI.InterceptTask { AttackId: not 0 } || AI.Rhythm.AttackArm(ai, u.TaskForce.Id)));
                AI.Rhythm.Pace pace = AI.Rhythm.Of(_state);
                double factor = ai != null && AI.Rhythm.PeakOn(_state, ai, AI.Rhythm.RegionKey(_state, engagement.Point)) ? pace.PeakFactor : pace.High;
                double own = plan.Units.Where(u => u.SideId == engagement.EnemySideId && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))
                    .Sum(u => UnitRatings.Sum(UnitRatings.Class(_catalog, u.UnitIni)));
                antiShip = attack ? 0 : Math.Max(raid > 0 ? 0 : SortieLeast, (int)Math.Ceiling(Math.Max(0, factor * strength - own) / SortieAntiShipRating) - raid);
            }
            return (antiShip, aircraft == 0 ? 0 : Math.Max(cap > 0 ? 0 : SortieLeast, aircraft - cap));
        }

        // The weapons one aircraft of the plan has aboard, as the auto-resolve arms it (WeaponExchange): its loadout's, a campaign
        // flight's down to what the flight has left of each.
        private IEnumerable<WeaponSpec> Carries(BattleUnit unit) => Carries(unit.UnitIni, unit.LoadoutName, unit.Flight);

        private IEnumerable<WeaponSpec> Carries(string unitIni, string loadoutName, Flight flight) =>
            (_catalog.Aircraft(unitIni) is AircraftSpec spec && spec.Loadouts.Count > 0 ? spec.Loadout(loadoutName).Weapons : new Dictionary<string, int>())
            .Where(w => w.Value > 0 && (flight == null || !flight.Weapons.TryGetValue(w.Key, out int left) || left > 0))
            .Select(w => _catalog.Weapon(w.Key))
            .Where(w => w != null);

        public List<AirfieldSortie> EnemySorties(Engagement engagement, int antiShip, int fighters, Dictionary<string, BaseStock> fieldStocks = null)
        {
            var sorties = new List<AirfieldSortie>();
            string sideId = engagement.EnemySideId;
            // ((Rework P5, A5) No aircraft from fields into the surprise submarine's battle.)
            // ((Rework P8, package H) None from a held side's fields (the tutorial before its lift, AI/Hold): it flies no sorties into his battles.)
            if (sideId == null || _state.IsPlayerSide(sideId) || antiShip <= 0 && fighters <= 0 || HiddenSub(engagement) || AI.Hold.Holds(_state, sideId))
                return sorties;
            fieldStocks = fieldStocks ?? new Dictionary<string, BaseStock>();
            bool Resting(string fieldId) => FieldResting(engagement, sideId, fieldId);
            // (A landing's approach: the base held off sends all it has, DefenceSorties; its place isn't counted twice.)
            var held = new HashSet<string>(engagement.Landing?.Approach == true && Invasions != null && _state.Base(engagement.Landing.BaseId) is BaseDefinition goal
                ? Invasions.Place(goal).Select(x => x.id) : Enumerable.Empty<string>());
            // ((Source bases) And a field its flights in the battle fly from, whatever the distance (the reach rule below still
            // holds: none sent that can't fly there and back).)
            HashSet<string> sources = SourceFields(engagement);
            double ringedSent = 0;
            foreach (IGrouping<string, Squadron> field in _state.Squadrons
                         .Where(s => s.SideId == sideId && !held.Contains(s.BaseId) && _state.OwnerOf(s.BaseId) == sideId
                                     && (CanJoinAt(engagement, _state.Position(_state.Base(s.BaseId)), air: true) || IsSource(s.BaseId, sources))
                                     && BaseStrikes.RunwayOutUntil(_state, _state.Base(s.BaseId)) == null
                                     // ((1.0.4 contact rings, S4) A field inside a ringed contact's must-fight area is in the fight, resting or not.)
                                     && (!Resting(s.BaseId) || engagement.Ringed && MustFight(engagement, _state.Position(_state.Base(s.BaseId)))))
                         .OrderBy(s => GeoPoint.DistanceNm(_state.Position(_state.Base(s.BaseId)), engagement.Point)).ThenBy(s => s.Id)
                         .GroupBy(s => s.BaseId))
            {
                if (engagement.Ringed)
                {
                    RingedSortie(engagement, field, antiShip > 0, fighters > 0, fieldStocks, sorties, ref ringedSent);
                    continue;
                }
                if (antiShip <= 0 && fighters <= 0)
                    break;
                double nm = GeoPoint.DistanceNm(_state.Position(_state.Base(field.Key)), engagement.Point);
                if (!fieldStocks.TryGetValue(field.Key, out BaseStock stock))
                    fieldStocks[field.Key] = stock = _state.StockOf(field.Key).Copy();
                // Each type's ready aircraft and the loadout it would fly (null: none for this battle).
                var types = new List<(Squadron Squadron, string UnitIni, int Ready, bool Fighter, LoadoutSpec Loadout, bool AntiShip)>();
                foreach (Squadron squadron in field)
                    foreach (var type in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready && !NoSortie(a.UnitIni)).GroupBy(a => a.UnitIni))
                    {
                        AircraftSpec spec = _catalog.Aircraft(type.Key);
                        bool Reaches(LoadoutSpec l) => 2 * nm + SortieCombatNm <= spec.RangeNm(l) * (1 - AirOperations.ReserveFraction);
                        // ((1.0.1 loadouts) In service by the campaign's date.)
                        bool Armed(LoadoutSpec l) => l.InService(_state.Now.Year) && Reaches(l) && Logistics.CanArm(stock, _catalog, l, 1) > 0;
                        // (0.22.1) Armed for its role (AirRoles.For), as the AI's own missions: no gun-only "fighters". ((1.0.1 d2-loadouts) An
                        // anti-ship one the longest-reaching: AirRoles.Pick.)
                        LoadoutSpec Of(AI.AirRole role, bool hitsShips = false) => AI.AirRoles.Pick(spec.Loadouts, role, _catalog, l => Armed(l)
                            && (!hitsShips || l.Weapons.Any(w => w.Value > 0 && _catalog.Weapon(w.Key) is WeaponSpec weapon && weapon.Asuw && weapon.Category != AmmoCategory.Gun)));
                        LoadoutSpec ship = antiShip > 0 ? Of(AI.AirRole.AntiShip) ?? Of(AI.AirRole.Strike, hitsShips: true) : null;
                        LoadoutSpec air = fighters > 0 ? Of(AI.AirRole.AirSuperiority) : null;
                        bool fighter = spec.Loadouts.Any(l => AI.AirRoles.For(l, AI.AirRole.AirSuperiority, _catalog));
                        types.Add((squadron, type.Key, type.Count(), fighter && ship == null, ship ?? air, ship != null));
                    }
                int ready = types.Sum(t => t.Ready), fighterCount = types.Where(t => t.Fighter).Sum(t => t.Ready);
                int keep = Math.Max((int)Math.Ceiling(ready * SortieKeepShare), Math.Min(SortieFightersKept, fighterCount));
                // (The fighters kept first, then the others, the nearest squadrons' last.)
                int keepFighters = Math.Min(fighterCount, keep), keepOthers = keep - keepFighters, room = SortieMostPerField;
                foreach (var t in types.OrderBy(t => t.Fighter ? 0 : 1))
                {
                    int kept = Math.Min(t.Ready, t.Fighter ? keepFighters : keepOthers);
                    if (t.Fighter)
                        keepFighters -= kept;
                    else
                        keepOthers -= kept;
                    int wanted = Math.Min(room, t.AntiShip ? antiShip : fighters);
                    int count = t.Loadout == null || wanted <= 0 ? 0 : Math.Min(Math.Min(t.Ready - kept, wanted), Logistics.CanArm(stock, _catalog, t.Loadout, t.Ready - kept));
                    if (count <= 0)
                        continue;
                    Logistics.Reserve(stock, _catalog, t.Loadout, count);
                    sorties.Add(new AirfieldSortie { Squadron = t.Squadron, UnitIni = t.UnitIni, LoadoutName = t.Loadout.Name, Count = count, Ai = true });
                    room -= count;
                    if (t.AntiShip)
                        antiShip -= count;
                    else
                        fighters -= count;
                }
            }
            return sorties;
        }

        // (0.22 R4b) An AI side's field resting after it sent aircraft into another contact within SortieRespiteHours
        // (SideAiState.FieldSorties): it sends none into this one (EnemySorties), and (0.25, audit F61) without the fog of war the
        // briefing doesn't list it (EnemyAirfields).
        // ((Rework P8, package H) A held side's fields rest for as long as the hold lasts (AI/Hold): no line for them without the fog either.)
        private bool FieldResting(Engagement engagement, string sideId, string fieldId) =>
            AI.Hold.Holds(_state, sideId) || _state.AiSides.TryGetValue(sideId, out AI.SideAiState ai) && ai.FieldSorties.TryGetValue(fieldId, out AI.FieldSortie last)
            && last.EngagementId != engagement.Id && (_state.Now - last.When).TotalHours < SortieRespiteHours;

        // (0.22 R4b: the deployment screen's estimate plans the battle too, so a contact the player then avoided
        // rested the fields) The AI's fields whose sorties fought a battle rest SortieRespiteHours from now (SideAiState.FieldSorties,
        // EnemySorties' Resting): recorded as the battle is applied, not as it is planned.
        private void RestFields(BattlePlan plan)
        {
            Engagement engagement = plan.Engagement;
            if (engagement.EnemySideId == null || !_state.AiSides.TryGetValue(engagement.EnemySideId, out AI.SideAiState ai))
                return;
            foreach (string field in plan.Units.Where(u => u.FieldSortie && u.Squadron != null && u.SideId == engagement.EnemySideId).Select(u => u.Squadron.BaseId).Distinct())
                ai.FieldSorties[field] = new AI.FieldSortie { When = _state.Now, EngagementId = engagement.Id };
        }

        // (0.22 R4) Where an AI sortie off its field heads first: the nearest of our aircraft (`air`) or ships, else of
        // ours, else the contact's point (as MissionOf aims the AI's flights). ((1.0.1 d2-loadouts: F-5s had flown with AA loads at a task force)
        // An air-to-air sortie with none of our aircraft to go for never goes at our ships, into their SAMs: over its own field here, then
        // an escort or a patrol station, PlaceFighters.)
        internal static GeoPoint SortieWaypoint(List<BattleUnit> ours, GeoPoint from, bool air, GeoPoint contact) => SortieTarget(ours, from, air)?.Position ?? (air ? from : contact);

        // ((1.0.1 d2-loadouts: F-5s with air-to-air loadouts sent at a task force; a fighter sortie must not just sit over its own base) The
        // enemy's air-to-air field sorties (`fighters`: a sortie's aircraft each), placed once every sortie is in, on what its side knows of
        // ours (`known`, KnownOf), against our aircraft in the battle (`ourAircraft`):
        // - the nearest of our aircraft whose straight line from its field stays clear of our known SAM rings (+ AirCommander.
        //   CapSamMarginNm, sampled every CapStepNm): at it, as before (an Orion on the far side of a task force
        //   is no such aircraft: the way to it crosses the ships' SAMs);
        // - our aircraft there, none of them so: a patrol station outside our SAMs on the axis to the nearest of them (CapStation),
        //   engaging what comes near it, never into the SAMs;
        // - none of ours in the air (only a base's defence sorties at a landing: the fields' own sorties send fighters only when we
        //   have aircraft there, SortieNeeds): as an escort flying with a strike of its side (`side`: an aircraft on an anti-ship or
        //   anti-ground mission with a way, a raid's or a field's sortie) that starts within EscortJoinNm of its field and within a third
        //   of its full fuel (FullFuelNm / 3), the nearest first, then the one with fewer such escorts: in that strike's own formation
        //   (EscortOf: MissionWriter writes it there after the strike's aircraft, its leader the strike's, and the game sets it on its
        //   station round that leader as the battle starts, OverrideSpawnPositions; the strike's waypoint its own too should it lead);
        //   else a patrol station on the threat axis, toward the nearest of our units its side knows (else the contact's point).
        // A station is a CapLegNm box (CapStation) flown round and round (BattleUnit.Loop, the game's "Loop": its last waypoint gives
        // the box again on arrival, GoToWaypointTask.OnFinished) till its bingo fuel takes it home (the game's code, 0.9.3: past its last point
        // an aircraft loiters, Aircraft's Loitering state, never home before bingo); the k-th of them turned CapSpreadDeg the one way,
        // then the other (0, +30, -30, +60, ...).
        public const double CapStationNm = 40, CapStationShare = 0.6, CapSpreadDeg = 30, CapLegNm = 6, CapFallbackNm = 35, EscortJoinNm = 40, CapStepNm = 2, CapFarthestNm = 100;

        // What its side knows of ours for its fighters: where our units are (its threats: our ships its side holds, our fields and
        // defences ashore) and our SAM rings (a ship's class's reach when identified, else the stand-in's; a defence's own).
        internal sealed class KnownOurs
        {
            public readonly List<GeoPoint> Threats = new List<GeoPoint>();
            public readonly List<(GeoPoint At, double Nm)> Sams = new List<(GeoPoint, double)>();

            public bool InsideSams(GeoPoint p) => Sams.Any(s => GeoPoint.DistanceNm(p, s.At) < s.Nm + BattleAI.AirCommander.CapSamMarginNm - 1e-9);

            // (The straight line from `from` to `to` clear of every ring (+ margin), sampled every CapStepNm, `to` too.)
            public bool LineClear(GeoPoint from, GeoPoint to)
            {
                double nm = GeoPoint.DistanceNm(from, to), bearing = nm < 0.1 ? 0 : GeoPoint.BearingDeg(from, to);
                for (double s = 0; s < nm; s += CapStepNm)
                    if (InsideSams(GeoPoint.Offset(from, bearing, s)))
                        return false;
                return !InsideSams(to);
            }
        }

        // ((1.0.1 d2-loadouts) Never the truth under the fog of war: our ships only of a group its side holds as a contact (a
        // submerged boat never), where its contact has them, their SAMs by their class once identified, else the median
        // warship's (BattlePictures.Unknown); our fields, and our defences ashore with their SAMs unless silent (Invasions.LandReachNm).)
        internal KnownOurs KnownOf(BattlePlan plan)
        {
            Engagement engagement = plan.Engagement;
            SideIntel intel = _state.IntelOf(engagement.EnemySideId);
            bool fog = _state.Definition.fogOfWar;
            // ((1.0.1, game master takeover, package 4, row 58) A side whose units sweep thin (Knowledge.Thin) knows his surface ships as they are,
            // their SAMs by their class.)
            bool thin = Knowledge.Thin(_state, engagement.EnemySideId);
            double standIn = BattleAI.BattlePictures.Unknown(_state, _catalog, engagement.PlayerSideId).AawReachNm;
            var known = new KnownOurs();
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId == engagement.PlayerSideId))
            {
                if (unit.Kind == BattleUnitKind.Ship)
                {
                    Contact contact = null;
                    bool truly = !fog || thin && unit.TaskForce != null && !IsSubmarineGroup(unit.TaskForce);
                    if (!truly && (unit.TaskForce == null || !intel.Contacts.TryGetValue(unit.TaskForce.Id, out contact)))
                        continue;
                    GeoPoint at = contact?.Position ?? unit.Position;
                    known.Threats.Add(at);
                    double reach = truly || contact?.Identified == true ? BattleAI.BattlePictures.AawReachOf(_catalog, unit.UnitIni) : standIn;
                    if (reach > 0)
                        known.Sams.Add((at, reach));
                }
                else if (unit.Kind == BattleUnitKind.Field || unit.Kind == BattleUnitKind.Land)
                {
                    known.Threats.Add(unit.Position);
                    if (unit.Kind == BattleUnitKind.Land && Invasions.LandReachNm(unit).AawNm is double aaw && aaw > 0)
                        known.Sams.Add((unit.Position, aaw));
                }
            }
            return known;
        }

        internal static void PlaceFighters(List<List<BattleUnit>> fighters, List<BattleUnit> ourAircraft, List<BattleUnit> side, KnownOurs known, GeoPoint contact, List<string> notes)
        {
            List<List<BattleUnit>> strikes = side.Where(u => u.Kind == BattleUnitKind.Aircraft && u.Waypoint != null && u.EscortOf == null && (u.MissionType == "AntiShip" || u.MissionType == "AntiGround"))
                .GroupBy(u => u.GroupId).Select(g => g.ToList()).ToList();
            var escorts = new Dictionary<List<BattleUnit>, int>();
            int stations = 0;
            void Station(List<BattleUnit> sortie, GeoPoint toward, string why)
            {
                GeoPoint field = sortie[0].Position;
                List<GeoPoint> box = CapStation(field, toward, known.Sams, stations++, sortie[0].FullFuelNm > 0 ? sortie[0].FullFuelNm / 3 : CapFarthestNm);
                foreach (BattleUnit unit in sortie)
                {
                    unit.Waypoint = box[0];
                    unit.Path = new List<GeoPoint>();
                    unit.Loop = box;
                }
                GeoPoint centre = CentreOf(box);
                notes.Add($"{sortie[0].GroupName ?? sortie[0].Tag} (fighters, {why}) patrols {GeoPoint.DistanceNm(field, centre):0} nm out on bearing {GeoPoint.BearingDeg(field, centre):000}, "
                          + (known.InsideSams(centre) ? "as far from our known SAMs as it can reach" : "outside our known SAMs"));
            }
            foreach (List<BattleUnit> sortie in fighters.Where(f => f.Count > 0))
            {
                GeoPoint field = sortie[0].Position;
                if (ourAircraft.Count > 0)
                {
                    List<BattleUnit> nearest = ourAircraft.OrderBy(u => GeoPoint.DistanceNm(u.Position, field)).ToList();
                    if (nearest.FirstOrDefault(u => known.LineClear(field, u.Position)) is BattleUnit clear)
                        foreach (BattleUnit unit in sortie)
                            unit.Waypoint = clear.Position;
                    else
                        Station(sortie, nearest[0].Position, "every aircraft of ours behind our ships' SAMs");
                    continue;
                }
                double reach = Math.Min(EscortJoinNm, sortie[0].FullFuelNm > 0 ? sortie[0].FullFuelNm / 3 : EscortJoinNm);
                List<BattleUnit> strike = strikes.Where(s => GeoPoint.DistanceNm(s[0].Position, field) <= reach + 1e-9)
                    .OrderBy(s => GeoPoint.DistanceNm(s[0].Position, field)).ThenBy(s => escorts.TryGetValue(s, out int n) ? n : 0).FirstOrDefault();
                if (strike != null)
                {
                    escorts[strike] = (escorts.TryGetValue(strike, out int had) ? had : 0) + 1;
                    foreach (BattleUnit unit in sortie)
                    {
                        unit.EscortOf = strike[0].GroupId;
                        unit.Waypoint = strike[0].Waypoint;
                        unit.Path = null;
                        unit.Loop = null;
                    }
                    notes.Add($"{sortie[0].GroupName ?? sortie[0].Tag} (fighters, none of ours in the air) escorts {strike[0].GroupName ?? strike[0].Tag}, flying in its formation");
                    continue;
                }
                GeoPoint threat = known.Threats.OrderBy(p => GeoPoint.DistanceNm(p, field)).Select(p => (GeoPoint?)p).FirstOrDefault() ?? contact;
                Station(sortie, threat, "none of ours in the air");
            }
        }

        // ((1.0.1 d2-loadouts) The `k`-th patrol station's box (CapLegNm each way round its centre, its nearest
        // corner first) out from `field` toward `threat`, the axis turned as PlaceFighters says: on that axis, its edge toward the threat no
        // farther out than CapStationShare of the way (its centre CapLegNm short of that, CapStationNm at most), the farthest such point
        // whose centre lies outside every SAM ring of `sams` by AirCommander.CapSamMarginNm (CapStepNm by CapStepNm in, 2 x CapLegNm from
        // the field at the nearest: the box never over it); with no room on the axis (a threat 15-50 nm off, its SAMs reaching over the
        // way), abeam of the field CapFallbackNm out (either side); then behind it, CapFallbackNm out and on, CapStepNm at a time, to
        // `farthestNm` (its sortie's third of its fuel): the first clear; with none clear, the point tried farthest outside the rings
        // (PlaceFighters says so). Never past the threat.
        internal static List<GeoPoint> CapStation(GeoPoint field, GeoPoint threat, IReadOnlyList<(GeoPoint At, double Nm)> sams, int k, double farthestNm = CapFarthestNm)
        {
            double nm = GeoPoint.DistanceNm(field, threat);
            double axis = (nm < 0.1 ? 0 : GeoPoint.BearingDeg(field, threat)) + (k == 0 ? 0 : ((k + 1) / 2) * CapSpreadDeg * (k % 2 == 1 ? 1 : -1));
            double Clearance(GeoPoint c) => sams.Select(s => GeoPoint.DistanceNm(c, s.At) - s.Nm - BattleAI.AirCommander.CapSamMarginNm).DefaultIfEmpty(double.MaxValue).Min();
            List<GeoPoint> Box(GeoPoint centre, double bearing) => Enumerable.Range(0, 4).Select(i => GeoPoint.Offset(centre, bearing + 180 + 45 + 90 * i, CapLegNm * Math.Sqrt(2))).ToList();
            var tried = new List<(GeoPoint Centre, double Bearing)>();
            for (double d = Math.Min(CapStationNm, nm * CapStationShare - CapLegNm); d >= 2 * CapLegNm - 1e-9; d -= CapStepNm)
                tried.Add((GeoPoint.Offset(field, axis, d), axis));
            foreach (double turn in new double[] { 90, -90 })
                tried.Add((GeoPoint.Offset(field, axis + turn, CapFallbackNm), axis + turn));
            for (double d = CapFallbackNm; d <= Math.Max(CapFallbackNm, farthestNm) + 1e-9; d += CapStepNm)
                tried.Add((GeoPoint.Offset(field, axis + 180, d), axis + 180));
            foreach (var (centre, bearing) in tried)
                if (Clearance(centre) >= -1e-9)
                    return Box(centre, bearing);
            var best = tried.OrderByDescending(t => Clearance(t.Centre)).First();
            return Box(best.Centre, best.Bearing);
        }

        private static GeoPoint CentreOf(List<GeoPoint> box) => GeoPoint.Offset(box[0], GeoPoint.BearingDeg(box[0], box[2]), GeoPoint.DistanceNm(box[0], box[2]) / 2);

        // (0.26, auto-resolve step 5) The unit of ours a sortie heads for (SortieWaypoint): its group is the one the sortie was aimed at
        // (BattleUnit.RaidTargetId, MarkTracks).
        private static int GroupOf(BattleUnit unit) => unit == null ? 0 : ((Mover)unit.TaskForce ?? unit.Flight)?.Id ?? unit.GroupId;

        private static BattleUnit SortieTarget(List<BattleUnit> ours, GeoPoint from, bool air) =>
            ours.Where(u => air ? u.Kind == BattleUnitKind.Aircraft : u.Kind == BattleUnitKind.Ship).OrderBy(u => GeoPoint.DistanceNm(u.Position, from)).FirstOrDefault()
            ?? (air ? null : ours.Where(u => u.Kind != BattleUnitKind.Land).OrderBy(u => GeoPoint.DistanceNm(u.Position, from)).FirstOrDefault());

        // (0.22 R4) The enemy's airfields within the contact's air join range from which aircraft may join it, for `sideId`'s
        // briefing: under the fog of war every field the enemy holds there (which have aircraft ready isn't known); without it,
        // those with ready aircraft (not transports). "Aircraft from Knevichi AB and Sokol AB may join (enemy airfields within 300 nm)."
        // (0.25, audit F61) Never a field whose runway is out (nothing takes off there, as EnemySorties and FieldInReach have it; the
        // strike that put it out was reported to us, so the fog hides nothing); without the fog, nor one resting after another
        // contact's sorties (FieldResting), which sends none either.
        public string EnemyAirfields(Engagement engagement, string sideId)
        {
            string enemy = sideId == engagement.PlayerSideId ? engagement.EnemySideId : engagement.PlayerSideId;
            // ((Rework P5, A5) None join the surprise submarine's battle: no line.)
            if (enemy == engagement.EnemySideId && HiddenSub(engagement))
                return null;
            List<BaseDefinition> fields = _state.Definition.bases
                .Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == enemy && CanJoinAt(engagement, _state.Position(b), air: true)
                            && !BaseStrikes.Grounded(_state, b.id)
                            && (_state.Definition.fogOfWar || !FieldResting(engagement, enemy, b.id) && _state.Squadrons.Any(s => s.BaseId == b.id && s.SideId == enemy
                                && s.Airframes.Any(a => a.Status == AirframeStatus.Ready && !NoSortie(a.UnitIni)))))
                .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), engagement.Point)).ToList();
            if (fields.Count == 0)
                return null;
            string names = fields.Count == 1 ? fields[0].name : $"{string.Join(", ", fields.Take(fields.Count - 1).Select(b => b.name))} and {fields[fields.Count - 1].name}";
            return $"Aircraft from {names} may join (enemy airfield{(fields.Count == 1 ? "" : "s")} within {AirJoinOf(engagement):0} nm).";
        }

        // A disengagement that no longer holds: a group gone or time up; after a battle, far apart; a quiet one (after
        // an avoided contact), closing in: within its CloseNm of the enemy, our group heading for it on a course
        // other than its withdrawal (the player turned it back), or the enemy sent at ours after all and heading for
        // it. Arriving where it withdrew to, or sailing on as it was, doesn't end it: the same enemy doesn't come
        // straight back. (Known limit: a group of ours passing the avoided enemy on a course not at it, beyond the
        // close range, passes unchallenged for the quiet period.) (0.23: a submarine 5-10 nm from the landing group
        // it had fought, and no new contact; 1 h, and only while they part) After a battle, two task forces nearer each
        // other by more than CloseInNm than they were as it began (ApartNm): one of them closes on the other.
        private bool Over(Disengagement x)
        {
            Mover a = MoverOf(x.A), b = MoverOf(x.B);
            if (a == null || b == null || _state.Now >= x.Until)
                return true;
            // ((The firm quiet) Those that fought: neither distance nor courses end it, only the player sending his group
            // at the other since (Reordered): a course of his heading for it, or a mission of his on it.)
            if (x.Firm)
                return x.Reordered && (HeadingFor(a, b.Position) || a.Mission != null && a.Mission.TargetId == b.Id);
            double apart = GeoPoint.DistanceNm(a.Position, b.Position);
            if (x.ApartNm > 0 && apart < x.ApartNm - CloseInNm)
                return true;
            if (!x.Quiet)
                return apart > SeparationNm;
            if (apart < x.CloseNm)
                return true;
            bool withdrawing = x.WithdrawingId != 0 && a.Route.Count > 0 && GeoPoint.DistanceNm(a.Route[a.Route.Count - 1].Point, x.WithdrawTo) <= 0.5;
            // (A mission's course isn't aimed at it: a hunt passes over an enemy it avoided, a patrol's legs go where
            // they go. Only the close range ends it for them.)
            bool onMission = a is TaskForce t && t.Mission != null;
            if (!withdrawing && !onMission && HeadingFor(a, b.Position))
                return true;
            // The enemy group coming for ours after all (a task to attack it, on a course at it).
            return Attacking(b, a) && HeadingFor(b, a.Position);
        }

        // Whether the enemy is attacking in this contact: one of its groups in it closing with or striking one of ours in it or
        // within contact range of it (a convoy it was sent at, which isn't pulled into the contact: the player's choice), or
        // on its way to land at a base of ours.
        private bool EnemyAttacking(Engagement engagement) =>
            engagement.Contacts.Where(m => m.SideId != engagement.PlayerSideId).Any(e =>
                _state.Movers.Any(o => o.SideId == engagement.PlayerSideId && Attacking(e, o)
                                       && (engagement.Contacts.Contains(o) || GeoPoint.DistanceNm(o.Position, e.Position) <= engagement.Ranges.ContactNm))
                || _state.AiSides.TryGetValue(e.SideId, out AI.SideAiState ai) && ai.TaskOf(e.Id) is AI.InvasionTask invasion && !invasion.Homeward);

        // Whether the AI has `enemy` attacking `target`: closing with it (an intercept, not on its way home) or striking it.
        private bool Attacking(Mover enemy, Mover target)
        {
            AI.AiTask task = _state.AiSides.TryGetValue(enemy.SideId, out AI.SideAiState ai) ? ai.TaskOf(enemy.Id) : null;
            return (task is AI.InterceptTask intercept && intercept.TargetId == target.Id && !intercept.Homeward)
                   || (task is AI.AirMissionTask air && air.Mission == AI.AirMission.Strike && air.TargetId == target.Id);
        }

        // ((The firm quiet, unless the player orders one of his groups to attack, intercept or follow one of them) The
        // player gave `mover` an order (Missions.Course, a mission of his): each firm quiet of its (it is A, ours) ends once that order sends
        // it at the other (Over: heading for it, or a mission on it).
        internal static void Reordered(CampaignState state, Mover mover)
        {
            if (mover == null)
                return;
            foreach (Disengagement x in state.Disengaged)
                if (x.Firm && x.A == mover.Id)
                    x.Reordered = true;
        }

        // HeadingForDeg: a group's course leads within this of the bearing to a point.
        public const double HeadingForDeg = 60;

        // Whether a group is on a course towards `point`: its next leg within HeadingForDeg of the bearing to it.
        private static bool HeadingFor(Mover mover, GeoPoint point)
        {
            if (mover.Route.Count == 0)
                return false;
            GeoPoint next = mover.Route.FirstOrDefault(p => GeoPoint.DistanceNm(p.Point, mover.Position) > 1)?.Point ?? mover.Route[mover.Route.Count - 1].Point;
            if (GeoPoint.DistanceNm(next, mover.Position) < 0.1)
                return false;
            double off = Math.Abs(GeoPoint.BearingDeg(mover.Position, next) - GeoPoint.BearingDeg(mover.Position, point)) % 360;
            return Math.Min(off, 360 - off) <= HeadingForDeg;
        }

        // The chance of breaking away from a contact: 55 %, 3 % more (or less) for each knot our slowest group in
        // contact is faster (or slower) than the enemy's fastest (at most 30 %), 10 % more at night and in fog,
        // rain, snow or heavy seas, 10 % less when the enemy has aircraft within reach, UnseenSubmarineAvoid more when
        // ours in contact are submarines the enemy has no contact on, InterceptedAvoid less (0.22: Avoid chance −20 %
        // when the enemy is actively intercepting) when an enemy group in contact is closing with one of ours (the AI's
        // InterceptTask on it); between 15 and 95 %.
        public const double UnseenSubmarineAvoid = 0.15, InterceptedAvoid = 0.2;
        public double AvoidChance(Engagement engagement)
        {
            List<Mover> ours = engagement.Contacts.Where(m => m.SideId == engagement.PlayerSideId).ToList();
            List<Mover> theirs = engagement.Contacts.Where(m => m.SideId == engagement.EnemySideId).ToList();
            double ourSpeed = ours.Count > 0 ? ours.Min(m => m.SpeedKnots) : 0, theirSpeed = theirs.Count > 0 ? theirs.Max(m => m.SpeedKnots) : 0;
            double chance = 0.55 + Math.Max(-0.3, Math.Min(0.3, 0.03 * (ourSpeed - theirSpeed)));
            BattleWeather weather = WeatherOf(engagement);
            if (Weather.IsNight(engagement.Point, engagement.At))
                chance += 0.1;
            if (weather.Fog || weather.Rain || weather.Snow || weather.SeaState >= 6)
                chance += 0.1;
            // (0.24: the enemy is the AI's, whose aircraft are never armed and held, so ArmedInReach adds nothing here; written so a
            // side that holds armed aircraft counts them all the same.)
            if (InReach(engagement, engagement.EnemySideId).OfType<Flight>().Any() || AirfieldsInReach(engagement, engagement.EnemySideId).Count > 0
                || ArmedInReach(engagement, engagement.EnemySideId).Count > 0)
                chance -= 0.1;
            // Submarines the enemy hasn't found slip away more easily.
            // (Without the fog of war everyone sees everything: no such bonus.) ((Rework P1) Found by its units, the sweep's Sees, not known to its
            // plan: its plan knows every boat, Intel/Knowledge.)
            if (_state.Definition.fogOfWar && ours.Count > 0 && ours.All(IsSubmarineGroup)
                && !ours.Any(m => _state.IntelOf(engagement.EnemySideId).Sees(m.Id, _state.Now)))
                chance += UnseenSubmarineAvoid;
            if (theirs.Any(e => ours.Any(o => _state.AiSides.TryGetValue(e.SideId, out AI.SideAiState ai)
                                              && ai.TaskOf(e.Id) is AI.InterceptTask { Homeward: false } chase && chase.TargetId == o.Id)))
                chance -= InterceptedAvoid;
            return Math.Max(0.15, Math.Min(0.95, chance));
        }

        // Try to avoid the battle (once: the roll is the same every time for a contact). If it works, our groups
        // near the enemy withdraw (Withdraw), and none of our groups within reach makes contact with the enemy groups
        // within reach for WithdrawHours unless it closes in (a quiet Disengagement: Over); the enemy's groups give
        // up the chase (AI InterceptTask). If not, the contact stays and must be fought. Returns whether it worked.
        // `byItself`: the group's rules (Avoid contact) did it, not the player: told as such.
        // ((Rework P5, A3) None from the surprise submarine: false, nothing rolled, nothing told.)
        public bool Avoid(Engagement engagement, bool byItself = false)
        {
            // ((1.0.4 contact rings, S3) None from a contact they opened: false, nothing rolled, nothing told (AvoidAllowed); (S6.3) but the groups'
            // own break-away under Avoid contact rolls there too (BreakAwayAllowed).)
            if (engagement.AvoidFailed || !(byItself ? BreakAwayAllowed(engagement) : AvoidAllowed(engagement)))
                return false;
            string player = engagement.PlayerSideId;
            // (0.25, audit F29) Broken off by the groups' own rules (Avoid contact), only those groups turn away and keep quiet: our
            // other groups near, never in the contact and under other rules (a submarine closing in unseen, a hunter group on its way),
            // were turned away and held up to WithdrawHours, by no order of the player's. The player's own Avoid still takes every
            // group of ours within reach that is near the enemy (the deployment screen shows them all), each named.
            List<Mover> ours = (byItself ? Enumerable.Empty<Mover>() : InReach(engagement, player)).Union(engagement.Contacts.Where(m => m.SideId == player)).ToList();
            List<Mover> enemies = InReach(engagement, engagement.EnemySideId).Union(engagement.Contacts.Where(m => m.SideId == engagement.EnemySideId)).ToList();
            if (Rng(engagement, 3).NextDouble() >= AvoidChance(engagement))
            {
                engagement.AvoidFailed = true;
                string names = string.Join(", ", engagement.Contacts.Where(m => m.SideId == player).Select(m => m.Name));
                _state.Tell(player, $"{names} could not break away: the enemy closes in. Fight the battle or auto-resolve it.", MessageKind.Contact, MessageLevel.Notice, engagement.Point);
                return false;
            }
            DateTime until = _state.Now.AddHours(WithdrawHours);
            var turned = new List<string>();
            foreach (Mover our in ours)
            {
                GeoPoint? to = Withdraw(our, enemies, engagement.Ranges);
                if (to != null)
                    turned.Add(our.Name);
                foreach (Mover enemy in enemies.Where(e => Engaged(engagement, our, e)))
                    _state.Disengaged.Add(Quiet(our, enemy, until, to));
            }
            _state.PendingEngagement = null;
            string withdrawn = string.Join(", ", engagement.Contacts.Where(m => m.SideId == player).Select(m => m.Name));
            _state.Tell(player, byItself
                    ? $"{withdrawn} broke away from enemy forces {Where(engagement.Point)}, under orders to avoid contact."
                    : $"Contact {Where(engagement.Point)} avoided: {(turned.Count > 0 ? $"{string.Join(", ", turned)} withdraw" : "our forces withdraw")}.",
                MessageKind.Contact, MessageLevel.Notice, engagement.Point);
            return true;
        }

        // A contact over without a battle (0.22: a landing's approach broken off, Invasions.CallOff;
        // or its defence left to the garrison failing first): the forces in it part as an avoided contact's do, without
        // withdrawing: quiet disengagements for WithdrawHours between our groups in it and every enemy mover in it or in reach,
        // the groups that sortied for it (Landing.Sortied) too, of either side.
        public void Part(Engagement engagement)
        {
            string player = engagement.PlayerSideId;
            IEnumerable<Mover> sortied = (engagement.Landing?.Sortied ?? new List<int>()).Select(id => _state.Mover(id)).Where(m => m != null);
            List<Mover> all = engagement.Contacts.Concat(sortied).Where(m => _state.Mover(m.Id) != null).Distinct().ToList();
            List<Mover> ours = all.Where(m => m.SideId == player).ToList();
            List<Mover> enemies = all.Where(m => m.SideId != player).Union(InReach(engagement, engagement.EnemySideId)).ToList();
            DateTime until = _state.Now.AddHours(WithdrawHours);
            foreach (Mover our in ours)
                foreach (Mover enemy in enemies)
                    _state.Disengaged.Add(Quiet(our, enemy, until));
        }

        // A pair really in the contact, which a quiet disengagement is for: our group in the contact, or near that enemy
        // group (within its contact range and WithdrawBeyondNm); an enemy flight only if it is in the contact itself
        // (enemy aircraft in reach still find us).
        private bool Engaged(Engagement engagement, Mover our, Mover enemy)
        {
            if (enemy is Flight && !engagement.Contacts.Contains(enemy))
                return false;
            return engagement.Contacts.Contains(our)
                   || GeoPoint.DistanceNm(our.Position, enemy.Position) <= NearNm(engagement, our, enemy) + WithdrawBeyondNm;
        }

        // (How near a pair is "near the contact" for its quiets: a ringed contact's the larger of the pair's ring now
        // (RingAgainst, the distance at which it would open again) and the contact's own (RingNm); else their contact range, as before.
        private double NearNm(Engagement engagement, Mover our, Mover enemy) =>
            engagement.Ringed ? Math.Max(RingAgainst(our, enemy), engagement.RingNm) : RangesOf(our, enemy).ContactNm;

        // A quiet disengagement between our group and an enemy one, with the close range of their own waters and kinds.
        private Disengagement Quiet(Mover our, Mover enemy, DateTime until, GeoPoint? withdrawTo = null) => new Disengagement
        {
            A = our.Id,
            B = enemy.Id,
            Until = until,
            Quiet = true,
            CloseNm = QuietCloseNm(our, enemy),
            WithdrawingId = withdrawTo != null ? our.Id : 0,
            WithdrawTo = withdrawTo ?? default,
        };

        // (0.23) A carrier pair's quiet keeps the waters' close range: its 60 nm minimum is where a battle starts, room for the
        // aircraft, and as the end of a quiet it brought a landing broken off 35 nm from the boats it sortied
        // straight back into contact.
        private double QuietCloseNm(Mover our, Mover enemy)
        {
            ContactRanges ranges = RangesOf(our, enemy);
            return ranges.Carrier ? RangesAt(GeoPoint.Midpoint(our.Position, enemy.Position)).CloseMinNm : ranges.CloseMinNm;
        }

        // (0.23) How far apart two task forces are as the quiet after a battle begins (Disengagement.ApartNm: either closing on the
        // other ends it); 0 with a flight in the pair, whose patrol's legs come and go (a P-3 circling near the group it fought would
        // meet it again at once).
        private static double ApartNm(Mover a, Mover b) => a is TaskForce && b is TaskForce ? GeoPoint.DistanceNm(a.Position, b.Position) : 0;

        // One of our groups breaking away from the enemy near it (within contact range and a margin): a course
        // straight away from them to WithdrawBeyondNm past contact range (ships round land, turning up to 90°
        // for sea room). Returns where it ends, or null if the group had no enemy near or no way out.
        private GeoPoint? Withdraw(Mover mover, List<Mover> enemies, ContactRanges ranges)
        {
            List<Mover> near = enemies.Where(e => GeoPoint.DistanceNm(e.Position, mover.Position) <= ranges.ContactNm + WithdrawBeyondNm).ToList();
            if (near.Count == 0)
                return null;
            // (Already withdrawing, or waiting at the end of it: what it was doing before that first withdrawal is kept, only
            // where this one ends changes. 0.22: a second Avoid took the first withdrawal's leg for its course, and lost
            // the port.)
            Withdrawal earlier = _state.Withdrawals.FirstOrDefault(w => w.MoverId == mover.Id);
            Withdrawal before = earlier != null && mover.Mission == null && (mover.Route.Count == 0 || OnWithdrawal(mover, earlier)) ? earlier : Intent(mover);
            var centre = new GeoPoint(near.Average(e => e.Position.Lat), near.Average(e => e.Position.Lon));
            double away = GeoPoint.DistanceNm(centre, mover.Position) < 0.1 ? 0 : GeoPoint.BearingDeg(centre, mover.Position);
            double distance = Math.Max(20, ranges.ContactNm + WithdrawBeyondNm - GeoPoint.DistanceNm(centre, mover.Position));
            // (0.25, audit F28) At sea even near a port of ours (Orders.SetCourse enterPort): a withdrawal point within Orders.PortSnapNm of
            // one sent the group into it, its course or port to take up again lost once in (Resume), a carrier's flights recalled and a
            // convoy unloading there.
            foreach (double turn in new double[] { 0, 30, -30, 60, -60, 90, -90 })
            {
                if (_orders.SetCourse(mover, GeoPoint.Offset(mover.Position, away + turn, distance), append: false, enterPort: false) == null && mover.Route.Count > 0)
                {
                    GeoPoint to = mover.Route[mover.Route.Count - 1].Point;
                    _state.Withdrawals.RemoveAll(w => w.MoverId == mover.Id);
                    if (before != null)
                    {
                        before.WithdrawTo = to;
                        _state.Withdrawals.Add(before);
                    }
                    return to;
                }
            }
            return null;
        }

        // What a group or flight of ours was doing that its withdrawal wipes out, to take up again after (0.22: a group
        // sailing for port stopped at the end of its withdrawal for good, and an airlift never flew on to its field): a
        // course of the player's, a port, a transport's field, a flight's way home. Null when there is none to keep: a
        // mission carries itself on (Missions), a convoy sails on by itself (Supply.SailOn).
        private static Withdrawal Intent(Mover mover)
        {
            var intent = new Withdrawal { MoverId = mover.Id };
            if (mover is TaskForce taskForce)
            {
                if (taskForce.Mission != null || taskForce.Convoy != null)
                    return null;
                intent.PortId = taskForce.DestinationPortId;
            }
            else if (mover is Flight flight)
            {
                if (flight.Mission != null)
                    return null;
                intent.AirliftFieldId = flight.Airlift?.FieldId;
                intent.Returning = flight.Returning;
                if (intent.AirliftFieldId != null || intent.Returning)
                    return intent;
            }
            intent.Course.AddRange(mover.Route.Where(p => p.IsWaypoint).Select(p => p.Point));
            return intent.PortId != null || intent.Course.Count > 0 ? intent : null;
        }

        // Each step: our groups and flights whose withdrawal is over take up what they were doing before it (Intent). A flight
        // as soon as it has flown its withdrawal (its fuel won't wait); a group once there, and no longer kept from it by the
        // enemy it broke away from (its way on leading within HeadingForDeg of an enemy it has a quiet disengagement with, it
        // waits until that is over, as convoys do). Given other orders meanwhile (another course, a mission), it is let go.
        public void Resume()
        {
            foreach (Withdrawal w in _state.Withdrawals.ToList())
            {
                Mover mover = _state.Mover(w.MoverId);
                bool withdrawing = mover != null && OnWithdrawal(mover, w);
                if (mover == null || mover.Mission != null || mover.Route.Count > 0 && !withdrawing)
                {
                    _state.Withdrawals.Remove(w);
                    continue;
                }
                if (withdrawing)
                    continue;
                GeoPoint? next = w.Course.Count > 0 ? w.Course[0] : w.PortId != null ? _state.Position(_state.Base(w.PortId)) : (GeoPoint?)null;
                if (mover is TaskForce && next != null && _state.Disengaged.Any(d => d.Quiet && d.A == mover.Id && _state.Mover(d.B) is Mover enemy
                                                                                     && Toward(mover.Position, next.Value, enemy.Position)))
                    continue;
                _state.Withdrawals.Remove(w);
                TakeUp(mover, w);
            }
        }

        // Whether the mover is still on its way to where its withdrawal ends (its route ends there).
        private static bool OnWithdrawal(Mover mover, Withdrawal w) =>
            mover.Route.Count > 0 && GeoPoint.DistanceNm(mover.Route[mover.Route.Count - 1].Point, w.WithdrawTo) <= 0.5;

        // Whether the way from `from` to `to` leads within HeadingForDeg of the bearing to `point`.
        private static bool Toward(GeoPoint from, GeoPoint to, GeoPoint point)
        {
            if (GeoPoint.DistanceNm(from, to) < 0.1)
                return false;
            double off = Math.Abs(GeoPoint.BearingDeg(from, to) - GeoPoint.BearingDeg(from, point)) % 360;
            return Math.Min(off, 360 - off) <= HeadingForDeg;
        }

        private void TakeUp(Mover mover, Withdrawal w)
        {
            MessageKind kind = mover is Flight ? MessageKind.Air : MessageKind.Fleet;
            if (mover is Flight flight && (w.AirliftFieldId != null || w.Returning))
            {
                // (A field lost meanwhile: Airlift sends the transport home.)
                if (w.AirliftFieldId != null && flight.Airlift != null && _state.OwnerOf(w.AirliftFieldId) == flight.SideId
                    && _orders.SetCourse(flight, _state.Position(_state.Base(w.AirliftFieldId)), append: false) == null)
                    _state.Tell(flight.SideId, $"{flight.Name} flies on for {_state.Base(w.AirliftFieldId).name}.", kind, MessageLevel.Routine, flight.Position, flight.Id);
                else if (w.Returning || flight.Airlift == null)
                    _air.ReturnToBase(flight, "after breaking away");
                return;
            }
            if (w.PortId != null && _state.OwnerOf(w.PortId) != mover.SideId && mover is TaskForce lostPort)
            {
                Invasions?.Reroute(lostPort, _state.Base(w.PortId));
                return;
            }
            List<GeoPoint> course = w.Course.Count > 0 ? w.Course : new List<GeoPoint> { _state.Position(_state.Base(w.PortId)) };
            for (int i = 0; i < course.Count; i++)
            {
                // (0.25, audit F22: only its last point may be the port it was sailing for.)
                if (_orders.SetCourse(mover, course[i], append: i > 0, enterPort: i == course.Count - 1) != null)
                    break;
            }
            if (mover.Route.Count > 0)
                _state.Tell(mover.SideId, $"{mover.Name} takes up its course again after breaking away.", kind, MessageLevel.Routine, mover.Position, mover.Id);
        }

        // --- Deployment -------------------------------------------------------------------------------

        // How far from its campaign position a group may start the battle: a ship as far as it sails in
        // DeployZoneHours (at least MinSurfaceZoneNm), aircraft AirZoneNm.
        public static double DeployZoneNm(Mover mover) =>
            mover is Flight ? AirZoneNm : Math.Max(MinSurfaceZoneNm, mover.SpeedKnots * DeployZoneHours);

        // ((1.0.1) A SEAL insertion's boat starts where it is, never dragged nearer the ring (the battle opens SealStartNm off it, the
        // patrol between): no deployment zone, only its first course.)
        public static bool DeployLocked(Engagement engagement) => engagement?.Insertion != null;

        // The nearest point to `wanted` inside the group's deployment zone.
        public static GeoPoint InZone(Mover mover, GeoPoint wanted)
        {
            double radius = DeployZoneNm(mover), d = GeoPoint.DistanceNm(mover.Position, wanted);
            return d <= radius ? wanted : GeoPoint.Offset(mover.Position, GeoPoint.BearingDeg(mover.Position, wanted), radius);
        }

        // A group (or, dispersed, one of its ships) dragged on the deployment screen: inside its own deployment zone,
        // and ships only onto water (else it stays at `current`). (A bug that a group could be moved
        // across into another of our groups' zones where they overlap: each keeps to its own.)
        public GeoPoint PlaceInZone(Mover mover, GeoPoint wanted, GeoPoint current)
        {
            GeoPoint p = InZone(mover, wanted);
            return mover is TaskForce && !_nav.IsNavigable(p) ? current : p;
        }

        // A task force's course from its leader to its first waypoint (`otherwise` if they are on top of each other).
        public static double Course(GeoPoint leader, GeoPoint waypoint, double otherwise = 0) =>
            GeoPoint.DistanceNm(leader, waypoint) > 0.1 ? GeoPoint.BearingDeg(leader, waypoint) : otherwise;

        // A task force in formation dragged on the deployment screen: the whole formation moves. Its leader goes
        // where PlaceInZone puts it, then is held back as little as it takes for every station (turned to the
        // course for the waypoint) to be inside the area (FitInZone) and at sea (FitNear, when land is in the
        // way). A formation that fits nowhere (wider than its zone, or cut by land all over it) keeps its leader
        // where PlaceInZone put it; its escorts that don't fit start as near their stations as they can
        // (FormationStarts).
        public GeoPoint PlaceFormation(TaskForce taskForce, GeoPoint wanted, GeoPoint current, GeoPoint waypoint)
        {
            GeoPoint leader = PlaceInZone(taskForce, wanted, current);
            List<Mover> zones = ZonesOf(taskForce);
            if (taskForce.Ships.Count < 2 || Fits(taskForce, leader, waypoint, zones))
                return leader;
            GeoPoint? p = FitInZone(taskForce, wanted, waypoint, taskForce);
            if (p.HasValue && !Fits(taskForce, p.Value, waypoint, zones))
                p = FitNear(taskForce, p.Value, wanted, waypoint, zones, 2 * DeployZoneNm(taskForce));
            return p ?? leader;
        }

        // Where the formation fits round `from` (land in the way): in rings 1 nm apart out to `reachNm`, the
        // point nearest to `wanted` in the first ring that has one.
        private GeoPoint? FitNear(TaskForce taskForce, GeoPoint from, GeoPoint wanted, GeoPoint waypoint, List<Mover> zones, double reachNm)
        {
            for (double r = 1; r <= reachNm; r += 1)
            {
                GeoPoint? best = null;
                for (int k = 0; k < 36; k++)
                {
                    GeoPoint p = GeoPoint.Offset(from, 10 * k, r);
                    if (Fits(taskForce, p, waypoint, zones) && (best == null || GeoPoint.DistanceNm(p, wanted) < GeoPoint.DistanceNm(best.Value, wanted)))
                        best = p;
                }
                if (best.HasValue)
                    return best;
            }
            return null;
        }

        // Every ship of the formation, the leader at `leader`, inside the area and at sea.
        private bool Fits(TaskForce taskForce, GeoPoint leader, GeoPoint waypoint, List<Mover> zones)
        {
            double heading = Course(leader, waypoint);
            for (int i = 0; i < taskForce.Ships.Count; i++)
            {
                GeoPoint p = i == 0 ? leader : Formations.Place(leader, heading, Formations.StationOf(taskForce, i));
                if (!_nav.IsNavigable(p) || !InArea(zones, p))
                    return false;
            }
            return true;
        }

        // The nearest point to `wanted` for the leader with every station inside `zone`, or null if the formation
        // is wider than the zone. On a flat map round the zone's centre (nm east and north), each station shifts
        // the zone the leader must be in; Dykstra's projection gives the nearest point inside all of them. The
        // course to the waypoint turns with the leader, so it is worked out again from the point found.
        private static GeoPoint? FitInZone(TaskForce taskForce, GeoPoint wanted, GeoPoint waypoint, Mover zone)
        {
            GeoPoint centre = zone.Position;
            double radius = DeployZoneNm(zone) - 0.3;   // a margin for the flat map
            double cos = Math.Cos(centre.Lat * Math.PI / 180);
            GeoPoint leader = wanted;
            for (int pass = 0; pass < 3; pass++)
            {
                double heading = Course(leader, waypoint) * Math.PI / 180;
                var centres = new List<(double X, double Y)> { (0, 0) };
                for (int i = 1; i < taskForce.Ships.Count; i++)
                {
                    Station station = Formations.StationOf(taskForce, i);
                    double bearing = heading + Math.Atan2(station.Right, station.Ahead);
                    double distance = Math.Sqrt(station.Right * station.Right + station.Ahead * station.Ahead);
                    centres.Add((-distance * Math.Sin(bearing), -distance * Math.Cos(bearing)));
                }
                double x = (wanted.Lon - centre.Lon) * 60 * cos, y = (wanted.Lat - centre.Lat) * 60;
                var px = new double[centres.Count];
                var py = new double[centres.Count];
                for (int iteration = 0; iteration < 300; iteration++)
                {
                    for (int k = 0; k < centres.Count; k++)
                    {
                        double ux = x + px[k], uy = y + py[k];
                        double dx = ux - centres[k].X, dy = uy - centres[k].Y, d = Math.Sqrt(dx * dx + dy * dy);
                        double nx = d > radius ? centres[k].X + dx * radius / d : ux;
                        double ny = d > radius ? centres[k].Y + dy * radius / d : uy;
                        px[k] = ux - nx;
                        py[k] = uy - ny;
                        x = nx;
                        y = ny;
                    }
                }
                if (centres.Any(c => Math.Sqrt((x - c.X) * (x - c.X) + (y - c.Y) * (y - c.Y)) > radius + 0.05))
                    return null;
                leader = new GeoPoint(centre.Lat + y / 60, centre.Lon + x / (60 * cos));
            }
            return leader;
        }

        // Where each ship of our task force in formation starts, its leader (index 0) at `leader` on `heading`: on
        // its station when that is inside the area and at sea, else as near to it as it can (OnStation false: it
        // takes its station once the battle has started).
        public List<(GeoPoint Position, bool OnStation)> FormationStarts(TaskForce taskForce, GeoPoint leader, double heading) =>
            StartsInFormation(taskForce, leader, heading, ZonesOf(taskForce));

        // As above; `zones` null: anywhere at sea (the enemy's).
        private List<(GeoPoint Position, bool OnStation)> StartsInFormation(TaskForce taskForce, GeoPoint leader, double heading, List<Mover> zones) =>
            StartsInFormation(taskForce.Ships.Count, i => Formations.StationOf(taskForce, i), leader, heading, zones);

        // As above, for `count` ships on the stations `stationOf` gives.
        private List<(GeoPoint Position, bool OnStation)> StartsInFormation(int count, Func<int, Station> stationOf, GeoPoint leader, double heading, List<Mover> zones)
        {
            var starts = new (GeoPoint Position, bool OnStation)[count];
            if (starts.Length == 0)
                return starts.ToList();
            starts[0] = (leader, true);
            var placed = new List<GeoPoint> { leader };
            var off = new List<int>();
            for (int i = 1; i < starts.Length; i++)
            {
                GeoPoint station = Formations.Place(leader, heading, stationOf(i));
                if (CanStart(station, zones, placed))
                {
                    starts[i] = (station, true);
                    placed.Add(station);
                }
                else
                {
                    off.Add(i);
                }
            }
            foreach (int i in off)
            {
                GeoPoint p = NearestStart(leader, Formations.Place(leader, heading, stationOf(i)), zones, placed);
                starts[i] = (p, false);
                placed.Add(p);
            }
            return starts.ToList();
        }

        // Where dispersed ships start unless the player moves them (index 0: the leader): round the leader at
        // DispersedSpacingNm, inside the area and at sea, else as near as they can.
        public List<GeoPoint> DispersedStarts(TaskForce taskForce, GeoPoint leader, double heading)
        {
            List<Mover> zones = ZonesOf(taskForce);
            var starts = new List<GeoPoint> { leader };
            for (int i = 1; i < taskForce.Ships.Count; i++)
            {
                GeoPoint wanted = GeoPoint.Offset(leader, heading + 360.0 * (i - 1) / Math.Max(1, taskForce.Ships.Count - 1), DispersedSpacingNm);
                starts.Add(CanStart(wanted, zones, starts) ? wanted : NearestStart(leader, wanted, zones, starts));
            }
            return starts;
        }

        // The zone a task force may start in: its own only (a list for InArea and CanStart, where null is anywhere at sea).
        private static List<Mover> ZonesOf(TaskForce taskForce) => new List<Mover> { taskForce };

        private static bool InArea(List<Mover> zones, GeoPoint p) => zones.Any(m => GeoPoint.DistanceNm(m.Position, p) <= DeployZoneNm(m) + 0.01);

        // A ship can start here: at sea, inside the area (`zones`; null: anywhere) and clear of the ships placed.
        private bool CanStart(GeoPoint p, List<Mover> zones, List<GeoPoint> placed) =>
            _nav.IsNavigable(p) && (zones == null || InArea(zones, p)) && placed.All(q => GeoPoint.DistanceNm(p, q) >= ShipSeparationNm);

        // A ship that can't start at `wanted`: the nearest point of the area to it, then back towards the leader
        // until it can; else round the leader.
        private GeoPoint NearestStart(GeoPoint leader, GeoPoint wanted, List<Mover> zones, List<GeoPoint> placed)
        {
            GeoPoint target = zones == null ? wanted : zones.Select(m => InZone(m, wanted)).OrderBy(p => GeoPoint.DistanceNm(p, wanted)).First();
            double bearing = GeoPoint.BearingDeg(leader, target);
            for (double r = GeoPoint.DistanceNm(leader, target); r >= ShipSeparationNm; r -= 0.25)
            {
                GeoPoint p = GeoPoint.Offset(leader, bearing, r);
                if (CanStart(p, zones, placed))
                    return p;
            }
            for (int k = 0; k < 48; k++)
            {
                GeoPoint p = GeoPoint.Offset(leader, bearing + 45 * k, ShipSeparationNm * (1 + k / 8));
                if (CanStart(p, zones, placed))
                    return p;
            }
            return GeoPoint.Offset(leader, bearing + 180, ShipSeparationNm);
        }

        // A first waypoint dragged on the deployment screen: anywhere for aircraft, on water for ships.
        public GeoPoint PlaceWaypoint(Mover mover, GeoPoint wanted, GeoPoint current) =>
            mover is TaskForce && !_nav.IsNavigable(wanted) ? current : wanted;

        // Where a group heads first unless the player moves it: ahead on its course, else towards the contact
        // (for ships, the first such point at sea).
        public GeoPoint DefaultWaypoint(Mover mover, Engagement engagement)
        {
            double heading = Heading(mover, engagement.Point), distance = mover is Flight ? AirWaypointNm : SurfaceWaypointNm;
            if (mover is Flight)
                return GeoPoint.Offset(mover.Position, heading, distance);
            foreach (double turn in new double[] { 0, 30, -30, 60, -60, 90, -90, 135, -135, 180 })
            {
                GeoPoint p = GeoPoint.Offset(mover.Position, heading + turn, distance);
                if (_nav.IsNavigable(p))
                    return p;
            }
            return mover.Position;
        }

        // The area an enemy group is shown in: round a point near its position (not on it), sized by kind.
        public EnemyEstimate EstimateOf(Engagement engagement, Mover enemy)
        {
            if (engagement.Estimates.TryGetValue(enemy.Id, out EnemyEstimate estimate))
                return estimate;
            Random rng = Rng(engagement, enemy.Id);
            double radius = enemy is Flight ? AirEstimateNm : IsSubmarineGroup(enemy) ? SubmarineEstimateNm : SurfaceEstimateNm;
            GeoPoint center = GeoPoint.Offset(enemy.Position, rng.NextDouble() * 360, radius * 0.6 * Math.Sqrt(rng.NextDouble()));
            if (enemy is TaskForce && !_nav.IsNavigable(center))
                center = enemy.Position;
            estimate = new EnemyEstimate { MoverId = enemy.Id, Center = center, RadiusNm = radius };
            engagement.Estimates[enemy.Id] = estimate;
            return estimate;
        }

        // --- Battle -----------------------------------------------------------------------------------

        // The units of the battle: the player's deployment (placed and headed as chosen), every enemy unit at
        // sea or in the air within reach (where it is: EnemyStart), (0.22 R4) the AI's airfields' sorties within reach
        // (EnemySorties), and neutral shipping; the AI's groups with no business fighting breaking away, (0.23) and each AI group
        // given its orders from its campaign task (BattleOrders).
        // (0.25, the same for carriers) `autoResolved`: a battle settled at once, with no choice left to the player (a
        // landing left to its garrison, Invasions.LeaveToGarrison): her armed flights stand down with the arming ones.
        // ((Audit L32) `standDown` false: the auto-resolve window's odds (the contact screen's Auto-resolve, UI's PlanOfDeployment): her arming
        // flights are not stood down yet, the player may still go Back; they are counted aboard as if they were (ReadyDeck, as her armed ones,
        // CarrierWings.CameIn) and stand down only once RESOLVE is pressed (StandDownReady). Before, pressing Auto-resolve and going Back lost
        // their arming for good.) (The audit's second case: Play plans with `standDown` true before its mission is written, UI's PlayBattle; what it
        // stood down is in plan.StoodDown, and PutBackStoodDown puts it back if the mission can't be written or launched.)
        public BattlePlan Plan(Engagement engagement, Deployment deployment, bool autoResolved = false, bool standDown = true)
        {
            var plan = new BattlePlan { Engagement = engagement, Dispersed = deployment.Dispersed, Weather = WeatherOf(engagement) };
            plan.DispersedIds.UnionWith(deployment.DispersedIds);
            int next = 1;
            string Tag() => $"dcm{engagement.Id}-{next++}";

            // (0.24, carrier flights on the map) A carrier entering the battle has her arming flights stood down first, their
            // aircraft back on her deck and their weapons in her magazine, so that the deck she fights with (Lines, DeckKeys) is whole.
            // (0.25, the same for carriers) Not her armed, held ones (ReadiesOnDeck): they wait ready on her deck in the battle,
            // in their loadout, for the player to launch (ReadyDeck, in AddTaskForce), nothing changed for them until it is fought:
            // the auto-resolve window's odds count them aboard (CarrierWings.CameIn) and its Resolve stands them down (StandDownReady);
            // `autoResolved`, they stand down here.
            if (standDown)
                foreach (TaskForce taskForce in deployment.TaskForces)
                    _air.Deck?.StandDown(taskForce, ReadiesOnDeck, autoResolved, plan.StoodDown);
            foreach (TaskForce taskForce in deployment.TaskForces)
                AddTaskForce(plan, taskForce, deployment, Tag, arming: !standDown);
            foreach (Flight flight in deployment.Flights)
                AddFlight(plan, flight, deployment.PlacementOf(flight), inZone: true, Tag);
            // Sorties from one field share its stock: each is armed from what the ones before it left.
            var fieldStocks = new Dictionary<string, BaseStock>();
            foreach (AirfieldSortie sortie in deployment.Sorties)
                AddSortie(plan, sortie, Tag, fieldStocks);

            // Our groups at sea or in the air as they start (not aircraft over their airfields).
            List<GeoPoint> ours = plan.Units.Where(u => (u.TaskForce != null && u.ShipIndex == 0) || u.Flight != null)
                .Select(u => u.Position).ToList();
            // (0.23) And every ship of ours, which a stand-off raid starts beyond its minimum range from (StandOffStart).
            List<GeoPoint> ourShips = plan.Units.Where(u => u.SideId == engagement.PlayerSideId && u.Kind == BattleUnitKind.Ship).Select(u => u.Position).ToList();
            HashSet<int> holders = RaidHolders(engagement);
            // (0.23) Fighters covering one of its groups placed after that group, to fly over where it starts (MissionOf).
            foreach (Mover mover in InReach(engagement, engagement.EnemySideId).OrderBy(m => AiMissionOf(m)?.Mission == AI.AirMission.Cover ? 1 : 0))
            {
                // (0.22: a landing's approach: the landing group where it is, the base's groups sortied
                // where they are, at the port; started 30-55 nm off ours, the landing was out of the batteries' reach.)
                bool asItIs = engagement.Landing?.Approach == true && (mover.Id == engagement.Landing.TaskForceId || engagement.Landing.Sortied.Contains(mover.Id));
                var placement = new Placement { Position = asItIs ? mover.Position : StandOffStart(engagement, mover, EnemyStart(engagement, mover, ours), ours, ourShips) };
                var (waypoint, mission) = MissionOf(plan, mover, placement.Position);
                placement.Waypoint = waypoint;
                int first = plan.Units.Count;
                if (mover is TaskForce taskForce)
                    AddEnemyTaskForce(plan, taskForce, placement, Tag);
                else if (mover is Flight flight)
                    AddFlight(plan, flight, placement, inZone: false, Tag);
                // (0.24.3: spotter required) A spotter holds its orbit round its group (SpotterOrbit), no path before it.
                List<GeoPoint> orbit = SpotterOrbitOf(plan, mover, placement.Position);
                if (orbit != null && AiMissionOf(mover) is AI.AirMissionTask spot)
                    plan.AiNotes.Add($"{mover.Name} (spotter) orbits {MoverOf(spot.TargetId)?.Name} in a box of {SpotterLegNm * 2:0} nm, {AI.Commander.SpotterOffNm:0} nm out from it");
                if (holders.Contains(mover.Id))
                    plan.AiNotes.Add($"{mover.Name} holds a raid's target on its own sensors and is put into the battle");
                foreach (BattleUnit unit in plan.Units.Skip(first).Where(u => u.Kind == BattleUnitKind.Aircraft))
                {
                    unit.MissionType = mission;
                    if (AiMissionOf(mover) is AI.AirMissionTask { Mission: AI.AirMission.StrikeBase } onBase && _state.Base(onBase.BaseId) is BaseDefinition struck)
                        unit.RaidBase = _state.Position(struck);
                    if (orbit != null)
                    {
                        unit.Path = new List<GeoPoint>();
                        unit.Loop = orbit;
                    }
                }
            }

            // ((1.0.1 d2-loadouts) Its air-to-air sorties: placed once every sortie and our lane traffic is in
            // (PlaceFighters).
            var fighters = new List<List<BattleUnit>>();
            // (0.22: bases fight) The enemy's base our landing holds off: its ready aircraft there take off against it.
            if (engagement.Landing?.Approach == true && _state.OwnerOf(engagement.Landing.BaseId) == engagement.EnemySideId)
                foreach (AirfieldSortie sortie in DefenceSorties(engagement, engagement.EnemySideId))
                {
                    int first = plan.Units.Count;
                    AddSortie(plan, sortie, Tag, fieldStocks);
                    bool air = AI.AirRoles.Of(sortie.LoadoutName) == AI.AirRole.AirSuperiority;
                    foreach (BattleUnit unit in plan.Units.Skip(first))
                    {
                        unit.MissionType = air ? "AntiAir" : "AntiShip";
                        unit.Waypoint = SortieWaypoint(plan.Units.Where(u => u.SideId == engagement.PlayerSideId).ToList(), unit.Position, air, engagement.Point);
                        unit.RaidTargetId = air ? 0 : GroupOf(SortieTarget(plan.Units.Where(u => u.SideId == engagement.PlayerSideId).ToList(), unit.Position, air));
                    }
                    if (air)
                        fighters.Add(plan.Units.Skip(first).ToList());
                }

            // (0.22 R4: the AI to match the player) The AI's fields within reach send their ready aircraft at what we brought
            // into it, as many as it calls for: anti-ship at our surface ships, fighters at our aircraft (SortieNeeds, EnemySorties;
            // worked out on copies of what the fields have left, then armed from them as every sortie is); (R4: a
            // sortie up to 300 nm out held over its field) each heading for what it goes after, the nearest of our ships or aircraft
            // as they start (SortieWaypoint).
            // ((1.0.4 contact rings, S4: "What it sends is no longer sized to what he brought") A ringed contact: the kinds it needs (KindsNeeded),
            // each field's flight as RingedSortie decides.)
            var (antiShipNeeded, fightersNeeded) = engagement.Ringed ? KindsNeeded(plan) : SortieNeeds(plan);
            // ((Rework G8, G8a: what opposes her is the local patrol, what is at sea within 100 nm, the base's defences and the helicopter) No field sortie at a lone boat.)
            if (engagement.Insertion != null)
                antiShipNeeded = fightersNeeded = 0;
            List<BattleUnit> oursAtStart = plan.Units.Where(u => u.SideId == engagement.PlayerSideId).ToList();
            foreach (AirfieldSortie sortie in EnemySorties(engagement, antiShipNeeded, fightersNeeded, fieldStocks.ToDictionary(e => e.Key, e => e.Value.Copy())))
            {
                int first = plan.Units.Count;
                AddSortie(plan, sortie, Tag, fieldStocks);
                bool air = AI.AirRoles.Of(sortie.LoadoutName) == AI.AirRole.AirSuperiority;
                foreach (BattleUnit unit in plan.Units.Skip(first))
                {
                    unit.MissionType = air ? "AntiAir" : "AntiShip";
                    unit.Waypoint = SortieWaypoint(oursAtStart, unit.Position, air, engagement.Point);
                    // ((0.26, auto-resolve step 5: a field sortie tracks only the group it was aimed at) The group of what it heads for.)
                    unit.RaidTargetId = air ? 0 : GroupOf(SortieTarget(oursAtStart, unit.Position, air));
                }
                // ((1.0.1 d2-loadouts) Sent only when we have aircraft in the battle (SortieNeeds): kept out of our SAMs, PlaceFighters.)
                if (air)
                    fighters.Add(plan.Units.Skip(first).ToList());
            }

            // ((Rework N3) A lane's traffic where the battle is (Traffic: LaneTraffic), either side's, placed by the campaign as an enemy group
            // is (its formation, its start as given, heading on along its lane); after the sorties, which weigh what the player brought.)
            // ((Rework P5, A5) In the surprise submarine's battle the enemy's lane traffic stays out; (his own only where it starts within
            // HiddenSubs.JoinNm of the struck task force (HiddenReach).)
            bool hidden = HiddenSub(engagement);
            foreach (var (group, placement) in Traffic?.Invoke(engagement, plan.Units) ?? new List<(TaskForce, Placement)>())
                if (!hidden || group.SideId != engagement.EnemySideId && HiddenReach(engagement, placement.Position))
                    AddEnemyTaskForce(plan, group, placement, Tag);
            // ((1.0.1 d2-loadouts) Its fighters placed after our lane traffic, whose SAMs count too.)
            if (fighters.Count > 0)
                PlaceFighters(fighters, oursAtStart.Where(u => u.Kind == BattleUnitKind.Aircraft).ToList(), plan.Units.Where(u => u.SideId == engagement.EnemySideId).ToList(),
                              KnownOf(plan), engagement.Point, plan.AiNotes);

            Afloat(plan);
            AddDefences(plan, Tag);
            Scatter(plan);
            // (0.23) Each AI group's orders from its campaign task, its way from where it starts, once every unit is placed; then the
            // AI's groups with no business fighting break away (0.20), on their way out (0.23).
            Func<GeoPoint, double> depth = Seabed?.Around(engagement.Point) is Seabed seabed ? seabed.DepthM : (Func<GeoPoint, double>)null;
            // ((Rework G8) A SEAL insertion's boats, patrol and helicopter, none of them campaign units but the boats.)
            SealInsertions.Fill(plan, _state, Seabed?.Around(engagement.Point));
            BattleOrders.Plot(plan, _state, _nav, depth);
            BattleOrders.Give(plan, _state, _nav);
            AddCarrierSearches(plan);
            // (0.26, auto-resolve step 5) The raids' fresh tracks on what they were sent at (MarkTracks).
            MarkTracks(plan);
            // (0.23: neutrals had been placed on islands and across Goto) The shipping on deep water of the game's seabed
            // too, its vessels tagged for the battle to watch.
            plan.Neutrals.AddRange(_traffic.Populate(engagement.Point, Rng(engagement, 1), depth));
            int vessel = 0;
            foreach (NeutralUnit neutral in plan.Neutrals.Where(n => n.Kind == NeutralKind.Merchant || n.Kind == NeutralKind.Fishing))
                neutral.Tag = SeaTraffic.TagOf(engagement, ++vessel);
            // Civil air traffic overhead (groups numbered after the shipping's).
            plan.Neutrals.AddRange(_airTraffic.Populate(engagement.Point, Rng(engagement, 5), plan.Neutrals.Count + 1000));
            // (0.22 R4: a spy ship, just a possible spawn for immersion) Perhaps a spy ship shadowing it (SpyShips: no
            // campaign unit, a neutral of the plan for all that counts the units).
            if (SpyShips.Spawn(_state, _traffic, _nav, engagement, plan.Units.Where(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)
                    .Select(u => u.Position).ToList(), Rng(engagement, 7), depth) is NeutralUnit spy)
                plan.Neutrals.Add(spy);
            OneFlagAClass(plan);
            // ((Rework M1d) The player's background: his crews in its domain one step better, played or auto-resolved.)
            PlayerCrew.Mark(_state, _catalog, plan);
            // (Allied battle AI, package 1) In Career, the units of his side outside his command fight a played battle as his allies, not
            // under his orders (BattleSides.Mark: who, and the home-pair rule); nothing here nor in the auto-resolve reads it.
            BattleSides.Mark(_state, plan);
            MarkOwnCount(plan);
            return plan;
        }

        // ((1.0.5, A5: each group for itself) The ships and submarines of the player's side's task forces run by an AI
        // commander (BattleUnit.OwnCount): in the auto-resolve each such group breaks off on its own losses (WeaponExchange.GroupBreaks).
        private void MarkOwnCount(BattlePlan plan)
        {
            if (!(_state.Command is CommandTree tree))
                return;
            string player = plan.Engagement.PlayerSideId;
            foreach (BattleUnit unit in plan.Units)
                unit.OwnCount = unit.SideId == player && (unit.Kind == BattleUnitKind.Ship || unit.Kind == BattleUnitKind.Submarine)
                                && unit.TaskForce is TaskForce group && group.Convoy == null && tree.Automatic(group.Id);
        }

        // (Atlantic 1972: the allies' stand-in hulls) A ship flying a flag of its own (Hull.Nation) whose variant sailed isn't of that flag
        // (BattleUnit.VariantWritten: a stand-in hull's Default) flies it by the mission's Nation key (FlagOverride: MissionWriter). The game
        // sets that flag on the class's shared material, so every ship of the class in the battle would fly it: a class's ships all flying
        // one nation's flag take it; a class with ships of two flags in the battle (Peder Skram and HMCS Restigouche, both Yamagumo hulls;
        // Little Rock and Colbert, both Galvestons) keeps the flags of its variants.
        internal void OneFlagAClass(BattlePlan plan)
        {
            List<BattleUnit> ships = plan.Units.Where(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine).ToList();
            foreach (var cls in ships.GroupBy(u => u.UnitIni))
            {
                bool own = cls.Select(u => u.Nation).Distinct().Count() == 1;
                foreach (BattleUnit unit in cls)
                    unit.FlagOverride = own && unit.Hull?.Nation != null && _catalog.Ship(unit.UnitIni)?.Flags is List<(string Variant, string Nation)> flags
                                        && flags.FirstOrDefault(f => f.Variant == unit.VariantWritten).Nation != unit.Nation;
            }
        }

        // (0.23: airbases in the battle, every field within 300 nm) A played battle's fields (Sim/BattleFields),
        // once, into its plan before its mission is written (UI's PlayBattle; auto-resolve has none): every air base held by either side
        // whose field is within the contact's air join range, a field unit each (BattleFields.ModelOf: the game's airbase of its
        // nation, flagged as its holder's, on its runway's heading, under its name); the aircraft of its side homed on it (HomeTag,
        // HomeField its place): the sorties off it (a port's off the airfield beside it) and the flights bound for it
        // (AirOperations.DestinationField); its magazine (BattleFields.Magazine) from its stock less what the battle's sorties off it
        // take, for its squadrons' types and those homed on it; (0.23: allied aircraft rearm during the battle
        // as in the normal game) before that, its holder's Ready aircraft parked on it (BattleFields.Parked, ParkedIds: as many as its
        // airbase takes less those homed on it). All of it worked out before the plan changes: one that fails leaves the plan as it
        // was (the battle then has no fields; the caller logs it). ((C8) `look`: whether the battle is a look at the enemy's
        // fields (Invasions.SeenInBattle); false for a test battle (Sim/TestBattles' F-key battles), which writes no intel.)
        // The fields a battle stands (BattleFields.InReach). ((Rework P5, A5: no aircraft from fields, no base defences) The surprise
        // submarine's stands no enemy field (its parked aircraft and stored defences with it); ((only what is within 50 nm) and of
        // his only those within HiddenSubs.JoinNm of the struck task force (HiddenReach).)
        private List<BaseDefinition> FieldsInReach(Engagement engagement, ICollection<string> sources)
        {
            List<BaseDefinition> inReach = BattleFields.InReach(_state, engagement, sources);
            if (HiddenSub(engagement))
                inReach = inReach.Where(b => _state.OwnerOf(b.id) != engagement.EnemySideId && HiddenReach(engagement, BattleFields.PlaceOf(b))).ToList();
            return inReach;
        }

        // ((1.0.1 package 7, item 7) The fields a played battle of `engagement` stands, as PlaceFields finds them before its
        // plan exists: its sources and the fields its flights in contact strike (their AI's StrikeBase), in reach. For the Deploy tab's tags
        // (CommandBattles.AlliedIn: an aircraft bound for one of these is of its side, BattleSides.Mark's rule 2b).
        internal List<BaseDefinition> FieldsStood(Engagement engagement)
        {
            HashSet<string> sources = SourceFields(engagement);
            foreach (Flight raid in engagement.Contacts.OfType<Flight>())
                if (AiMissionOf(raid) is AI.AirMissionTask { Mission: AI.AirMission.StrikeBase } task && BattleFields.FieldOf(_state.Definition, task.BaseId) is BaseDefinition raided)
                    sources.Add(raided.id);
            return FieldsInReach(engagement, sources);
        }

        // ((1.0.1 d2-portdef: only the ground installations within 100 nm spawn) A port's stored ground defences (its SAM
        // sites, radars, guns and batteries; never its troops) stand in a played battle within this of it, as an airfield's do within its reach:
        // they stood only within Invasions.BattleDefencesNm (25 nm; 50 for a landing), which still brings the troops.
        public const double PortDefencesNm = 100;

        // The places whose stores a played battle stands (FieldDefences): its fields (FieldsInReach) and each port either side holds with a
        // store within PortDefencesNm, (together nearest first, so the nearest places fill the battle's cap first); a port
        // whose place has one of those fields comes with that field (FieldDefences' split of a port and its field apart). The surprise submarine's
        // battle takes none of the enemy's and of his only those in HiddenReach, as for fields. Asked as a battle is set up or its contact line
        // drawn, never each step.
        internal List<BaseDefinition> DefenceSources(Engagement engagement, List<BaseDefinition> fields)
        {
            if (Invasions == null)
                return fields;
            bool hidden = HiddenSub(engagement);
            var withFields = new HashSet<string>(fields.Select(f => Invasions.PlaceKey(f)));
            List<BaseDefinition> ports = _state.Definition.bases
                .Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) is string owner && (owner == engagement.PlayerSideId || owner == engagement.EnemySideId)
                            && GeoPoint.DistanceNm(_state.Position(b), engagement.Point) <= PortDefencesNm
                            && (!hidden || owner != engagement.EnemySideId && HiddenReach(engagement, _state.Position(b)))
                            && !withFields.Contains(Invasions.PlaceKey(b)) && Invasions.StoredAt(b).Count > 0)
                .ToList();
            if (ports.Count == 0)
                return fields;
            return fields.Select(f => (Base: f, Nm: GeoPoint.DistanceNm(BattleFields.PlaceOf(f), engagement.Point)))
                .Concat(ports.Select(p => (Base: p, Nm: GeoPoint.DistanceNm(_state.Position(p), engagement.Point))))
                .OrderBy(x => x.Nm).ThenBy(x => x.Base.id, StringComparer.Ordinal).Select(x => x.Base).ToList();
        }

        public void PlaceFields(BattlePlan plan, bool look = true)
        {
            if (plan == null || plan.Units.Any(u => u.Kind == BattleUnitKind.Field))
                return;
            Engagement engagement = plan.Engagement;
            CampaignDefinition definition = _state.Definition;
            var fields = new Dictionary<string, BattleUnit>();
            var placed = new List<BattleUnit>();
            // (The field a raid in this battle is sent at, however far off: with it not here the raid had nothing to fire at.)
            HashSet<string> sources = SourceFields(engagement);
            foreach (Flight raid in plan.Units.Where(u => u.RaidBase != null && u.Flight != null).Select(u => u.Flight).Distinct())
                if (AiMissionOf(raid) is AI.AirMissionTask raidTask && BattleFields.FieldOf(definition, raidTask.BaseId) is BaseDefinition raided)
                    sources.Add(raided.id);
            List<BaseDefinition> inReach = FieldsInReach(engagement, sources);
            // (The aircraft of its side homed on each, first: a Tu-16 bound for Sokol's fighter field found no deck there.)
            var homedOn = new List<(BattleUnit Aircraft, string BaseId)>();
            foreach (BattleUnit aircraft in plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && u.Airframe != null))
            {
                string bound = aircraft.Flight != null ? _air.DestinationOf(aircraft.Flight)?.BaseId : aircraft.Squadron?.BaseId;
                if (BattleFields.FieldOf(definition, bound) is BaseDefinition home && inReach.Contains(home) && _state.OwnerOf(home.id) == aircraft.SideId)
                    homedOn.Add((aircraft, home.id));
            }
            // ((1.0.3, B10: an enemy airbase the player had destroyed stood whole again in his landing battle, and his troops made
            // for it) In a landing's battle a field whose runway is out is not placed: a wreck to the campaign, not a base to the game (its
            // stored SAM sites and guns still stand, DefenceSources; aircraft homed on it find another home in the battle, BattleFields).)
            bool Wrecked(BaseDefinition b) => engagement.Landing != null && BaseStrikes.RunwayOut(_state, b.id);
            homedOn.RemoveAll(h => inReach.Any(b => b.id == h.BaseId && Wrecked(b)));
            foreach (BaseDefinition b in inReach.Where(b => !Wrecked(b)))
            {
                string owner = _state.OwnerOf(b.id);
                var (unit, variant) = BattleFields.ModelOf(_state, _catalog, b, homedOn.Where(h => h.BaseId == b.id).Select(h => h.Aircraft.UnitIni));
                var field = new BattleUnit
                {
                    Tag = $"dcm{engagement.Id}-field{fields.Count + 1}",
                    SideId = owner,
                    Nation = _state.NationOf(owner, b.nation),
                    UnitIni = unit,
                    Variant = variant,
                    Kind = BattleUnitKind.Field,
                    Position = BattleFields.PlaceOf(b),
                    HeadingDeg = BattleFields.HeadingOf(b, unit),
                    GroupName = b.name,
                    GroupId = -200000 - definition.bases.IndexOf(b),
                    BaseId = b.id,
                    RunwayOut = BaseStrikes.RunwayOut(_state, b.id),
                };
                fields[b.id] = field;
                placed.Add(field);
            }
            List<(BattleUnit Aircraft, BattleUnit Field)> homes = homedOn.Select(h => (h.Aircraft, fields[h.BaseId])).ToList();
            // ((If the base is in the battle, its units are as well) Each placed field's stored SAM sites, radars, guns and batteries, nearest
            // place first, all worked out here and into the plan at the end. Troops only within today's 25 nm (AddDefences), and none of this in an auto-resolved battle.)
            var fieldDefences = new List<BattleUnit>();
            var fieldLeftOut = new List<string>();
            int landTag = 0;
            string LandTag() => $"dcm{engagement.Id}-fieldland{++landTag}";
            // ((1.0.1 d2-portdef) And the ports' within PortDefencesNm: DefenceSources.)
            foreach (FieldDefence entry in FieldDefences(engagement, DefenceSources(engagement, inReach), plan.Units.Count(u => u.Kind == BattleUnitKind.Land)))
            {
                List<Dictionary<string, int>> spent = Invasions.BatterySpent(entry.Field, Invasions.StoredAt(entry.Field).Select(d => d.UnitIni).ToList());
                foreach (var (defender, index, spot) in entry.Stands)
                    fieldDefences.AddRange(DefenderUnits(entry.Field, defender, index, spent[index], spot, engagement.Point, false, LandTag));
                fieldLeftOut.AddRange(entry.LeftOut.Select(d => $"{entry.Field.name}: {d.UnitIni}"));
            }
            foreach (BattleUnit unit in fieldDefences)
                unit.FromField = true;
            foreach (BattleUnit field in placed)
            {
                // (0.25, audit F10: parked on the field, ready, with their loadout) The player's armed, held flights based there
                // (AIR OPS READY, alert lines: IsHeldArmed), their armed aircraft not sent off as sorties, parked first, ready to launch.
                BaseDefinition fieldBase = _state.Base(field.BaseId);
                List<(PendingFlight, List<Airframe>)> held = !_state.IsPlayerSide(field.SideId) ? null
                    : _state.PendingFlights.Where(p => IsHeldArmed(p) && _state.Squadron(p.SquadronId) is Squadron s && s.SideId == field.SideId
                                                       && BattleFields.FieldOf(definition, s.BaseId) == fieldBase)
                        .Select(p => (p, ArmedAirframes(p).ToList())).Where(x => x.Item2.Count > 0).ToList();
                foreach (var parked in BattleFields.Parked(_state, plan, fieldBase, field.SideId, FieldLimits.InBattle(_state, _catalog, fieldBase, field.SideId, field.UnitIni),
                                                           homes.Count(h => h.Field == field), held, field.ParkedReady))
                    field.ParkedIds[parked.Key] = parked.Value;
                // (0.25) Each parked airframe of an allied squadron in that nation's livery, as its sorties fly.
                foreach (var parked in field.ParkedIds)
                    foreach (int id in parked.Value)
                        if (_state.Squadrons.FirstOrDefault(s => s.Airframes.Any(a => a.Id == id)) is Squadron owner
                            && _catalog.Aircraft(parked.Key)?.SquadronOf(Flags.OfAircraft(_state, owner, parked.Key)) is string squadron)
                            field.ParkedSquadrons[id] = squadron;
                // (0.23: a port's squadron's sorties are armed from the port's stock, AddSortie; reserved against the
                // airfield's, its magazine came up short) Only the sorties armed from this field's own stock (0.24: not an armed
                // flight's, drawn already).
                BaseStock left = _state.StockOf(field.BaseId).Copy();
                foreach (BattleUnit sortie in plan.Units.Where(u => u.Flight == null && u.Squadron != null && u.Airframe != null && u.Armed == null && u.Squadron.BaseId == field.BaseId))
                    Logistics.Reserve(left, _catalog, _catalog.Aircraft(sortie.UnitIni).Loadout(sortie.LoadoutName), 1);
                IEnumerable<string> types = _state.Squadrons.Where(s => s.SideId == field.SideId && BattleFields.FieldOf(definition, s.BaseId)?.id == field.BaseId)
                    .SelectMany(s => s.Airframes.Select(a => a.UnitIni))
                    .Concat(homes.Where(h => h.Field == field).Select(h => h.Aircraft.UnitIni));
                field.Magazine = BattleFields.Magazine(_catalog, left, _catalog.Ship(field.UnitIni)?.DeckOf(field.Variant), types, _state.Now.Year);
                // (0.25, audit F10) Its armed flights parked ready: under their squadron's name in the game (an allied one's own), their
                // loads in its magazine on top of the stock's, for their ready-up tasks to take as the mission loads.
                foreach (ParkedReady ready in field.ParkedReady)
                {
                    ready.Squadron = ready.Airframes.Select(a => field.ParkedSquadrons.TryGetValue(a.Id, out string squadron) ? squadron : null)
                        .FirstOrDefault(s => s != null) ?? "Default";
                    BattleFields.AddReady(field.Magazine, _catalog, ready);
                }
            }
            // (0.23: defences move off the runway) The battle's land units standing on a field (BattleFields.OnField: a
            // base's defences round it, LandSpots, or an atoll's on the base itself) move to the nearest spot off every field
            // (OffFields), one after the other; with none, left where they are (logged either way, BattlePlan.LandUnitsOffFields).
            // (With a Hawk battery's parts as one: it needs its radar beside it.)
            List<BattleUnit> land = plan.Units.Where(u => u.Kind == BattleUnitKind.Land).Concat(fieldDefences).ToList();
            var spots = land.ToDictionary(u => u, u => u.Position);
            var moved = new List<string>();
            var teams = new HashSet<int>();
            foreach (BattleUnit unit in land.Where(u => placed.Any(f => BattleFields.OnField(f, u.Position))).ToList())
            {
                List<BattleUnit> team = unit.DefenderId == 0 ? new List<BattleUnit> { unit } : land.Where(u => u.DefenderId == unit.DefenderId).ToList();
                if (team.Count > 1 && !teams.Add(unit.DefenderId))
                    continue;
                BattleUnit anchor = team[0], on = placed.First(f => BattleFields.OnField(f, unit.Position));
                List<(double, double)> parts = team.Skip(1).Select(u => (GeoPoint.BearingDeg(anchor.Position, u.Position), GeoPoint.DistanceNm(anchor.Position, u.Position))).ToList();
                if (BattleFields.OffFields(_nav, anchor.Position, placed, land.Except(team).Select(u => spots[u]).ToList(), parts) is GeoPoint to)
                {
                    moved.Add($"{anchor.GroupName}: {anchor.UnitIni} {GeoPoint.DistanceNm(anchor.Position, to):0.00} nm off {on.GroupName}");
                    spots[anchor] = to;
                    for (int i = 1; i < team.Count; i++)
                        spots[team[i]] = GeoPoint.Offset(to, parts[i - 1].Item1, parts[i - 1].Item2);
                }
                else
                    moved.Add($"{anchor.GroupName}: {anchor.UnitIni} left on {on.GroupName} (no spot off it)");
            }
            plan.Units.AddRange(placed);
            // ((Rework P2) An enemy field shown in the battle with aircraft parked on it: looked at, its
            // forces' sighting written now (Invasions.SeenInBattle), so the game master brings none back there for the 12 h after. ((The player's
            // side) Only for a field of a side the game master runs, after its takeover (Rhythm.RunsFor): the tutorial's enemy and
            // a side before its takeover take no new path.))
            foreach (BattleUnit field in placed)
                if (look && field.ParkedIds.Values.Any(ids => ids.Count > 0) && field.SideId != engagement.PlayerSideId && AI.Rhythm.RunsFor(_state, field.SideId)
                    && _state.Base(field.BaseId) is BaseDefinition parkedOn)
                    Invasions?.SeenInBattle(engagement.PlayerSideId, parkedOn);
            plan.Units.AddRange(fieldDefences);
            plan.LandUnitsLeftOut.AddRange(fieldLeftOut);
            foreach (var spot in spots)
                spot.Key.Position = spot.Value;
            plan.LandUnitsOffFields.AddRange(moved);
            foreach (var (aircraft, field) in homes)
            {
                aircraft.HomeTag = field.Tag;
                aircraft.HomeField = field.Position;
            }
            // (Allied battle AI, package 1) Again, with the fields, their defences and the aircraft's homes in the plan: a field and the
            // aircraft homed on it end on one side of the game (BattleSides.Mark, rule 2).
            BattleSides.Mark(_state, plan);
        }

        // ((If the base is in the battle, its units are as well) At most this many land units stand in one battle, troops and landings counted.)
        public const int MostLandUnits = 60;

        // How many land units a place finds spots for (up to its limit; Invasions.DefenceRefused): the land there doesn't change, so worked out once a place.
        private readonly Dictionary<string, int> _landRoom = new Dictionary<string, int>();

        public int LandRoom(BaseDefinition b)
        {
            string key = Invasions.PlaceKey(b);
            if (!_landRoom.TryGetValue(key, out int room))
                _landRoom[key] = room = LandSpots(_nav, _state.Position(_state.Definition.Base(key)), Invasions.MostDefenders(_state.Definition, b)).Count;
            return room;
        }

        // What one field placed in a played battle brings of its place's store: nearest place first, those with no land spot or past the cap left out.
        internal sealed class FieldDefence
        {
            public BaseDefinition Field;
            public double Nm;
            // (See FieldDefences) The place's port where its batteries and coastal guns stand apart from the field, and how far off it is; null: all round the field.
            public BaseDefinition Port;
            public double PortNm;
            public readonly List<(BaseDefender Defender, int Index, GeoPoint Spot)> Stands = new List<(BaseDefender, int, GeoPoint)>();
            public readonly List<BaseDefender> LeftOut = new List<BaseDefender>();
        }

        // ((Anti-ship batteries stood at Sokol, 37 nm inland of Korsakov; in the far battle only) A port and its airfield further apart than
        // this are two grounds in a battle that brings the field: the rings of LandSpots round each (LandSpotNm) can't meet.
        public const double DefenceSplitNm = 2 * LandSpotNm;

        // Each field's stored units for a played battle (PlaceFields, and the contact line, DefencesAshore, before there is a plan): `fields` nearest first, `already` the land units
        // standing without them. A place AddDefences stands (within 25 nm, 50 for a landing) or a battle ashore's isn't stood again.
        // ((See DefenceSplitNm) Where the field's place has a port its side holds more than DefenceSplitNm from the field, each unit stands by its kind: the
        // anti-ship batteries and coastal guns round the port, the SAM sites, AA guns and radars round the field. Each keeps its place in the store (`Index`: the spent missiles and
        // the silenced batteries go by it). The near battle (AddDefences) is as it was.)
        private List<FieldDefence> FieldDefences(Engagement engagement, List<BaseDefinition> fields, int already)
        {
            var result = new List<FieldDefence>();
            if (Invasions == null)
                return result;
            var done = new HashSet<string>(DefendingBases(engagement).Select(b => Invasions.PlaceKey(b)));
            if (engagement.Landing?.Ashore == true && _state.Base(engagement.Landing.BaseId) is BaseDefinition goal)
                done.Add(Invasions.PlaceKey(goal));
            int room = MostLandUnits - already;
            foreach (BaseDefinition field in fields)
            {
                IReadOnlyList<BaseDefender> stored = Invasions.StoredAt(field);
                if (!done.Add(Invasions.PlaceKey(field)) || stored.Count == 0)
                    continue;
                var entry = new FieldDefence { Field = field, Nm = GeoPoint.DistanceNm(BattleFields.PlaceOf(field), engagement.Point) };
                BaseDefinition port = _state.Definition.ColocatedPort(field);
                bool apart = port != null && _state.OwnerOf(port.id) == _state.OwnerOf(field.id)
                             && GeoPoint.DistanceNm(_state.Position(port), BattleFields.PlaceOf(field)) > DefenceSplitNm;
                int batteries = 0;
                if (apart)
                {
                    for (int i = 0; i < stored.Count; i++)
                        if (stored[i].IsBattery)
                            batteries++;
                    entry.Port = port;
                    entry.PortNm = GeoPoint.DistanceNm(_state.Position(port), engagement.Point);
                }
                List<GeoPoint> spots = LandSpots(_nav, BattleFields.PlaceOf(field), stored.Count - batteries);
                List<GeoPoint> portSpots = batteries > 0 ? LandSpots(_nav, _state.Position(port), batteries) : null;
                int atField = 0, atPort = 0;
                for (int i = 0; i < stored.Count; i++)
                {
                    int size = Invasions.LandUnitsOf(stored[i].UnitIni);
                    bool byPort = apart && stored[i].IsBattery;
                    List<GeoPoint> ground = byPort ? portSpots : spots;
                    int k = byPort ? atPort++ : atField++;
                    if (k >= ground.Count || size > room)
                    {
                        entry.LeftOut.Add(stored[i]);
                        continue;
                    }
                    entry.Stands.Add((stored[i], i, ground[k]));
                    room -= size;
                }
                result.Add(entry);
            }
            return result;
        }

        // (What stands within 25 nm, 50 for a landing (AddDefences, the contact line), the battle's cap taken across all of it nearest place first: each
        // entry of DefendingBases with the units that stand, in its own order (stored, then troops; `Index` its place among them), and those the cap leaves out.)
        private sealed class NearDefence
        {
            public BaseDefinition Base;
            public readonly List<(string Unit, BaseDefender Defender, int Index)> Stands = new List<(string, BaseDefender, int)>();
            public readonly List<string> LeftOutStored = new List<string>(), LeftOutTroops = new List<string>();
        }

        // `ashore`: with the place a battle ashore stands by itself (AddAshore), for the contact line: all of it, the cap's room already held for it (LandUnitsAshore).
        private List<NearDefence> NearDefences(Engagement engagement, bool ashore = false)
        {
            var result = new List<NearDefence>();
            BaseDefinition goal = engagement.Landing?.Ashore == true ? _state.Base(engagement.Landing.BaseId) : null;
            var apart = goal != null ? new HashSet<string>(Invasions.Place(goal).Select(x => x.id)) : new HashSet<string>();
            var stood = new HashSet<string>();
            var all = new List<(NearDefence Entry, List<(string Unit, BaseDefender Defender, int Index)> Units, bool Free)>();
            // ((Rework P5, A5) No enemy defences ashore in the surprise submarine's battle (AddDefences, the briefing's line, the cap);
            // (ours only within HiddenSubs.JoinNm of the struck task force (HiddenReach).)
            bool hidden = HiddenSub(engagement);
            foreach (BaseDefinition b in DefendingBases(engagement))
            {
                if (hidden && (_state.OwnerOf(b.id) == engagement.EnemySideId || !HiddenReach(engagement, _state.Position(b))))
                    continue;
                bool itsOwn = Invasions.Place(b).Any(x => apart.Contains(x.id));
                if (itsOwn && !ashore)
                    continue;
                IReadOnlyList<BaseDefender> stored = StoredOnce(b, stood);
                // (Past the batteries of the store for a second entry's troops: DefenceUnit's silenced batteries go by position.)
                int offset = Invasions.StoredAt(b).Count - stored.Count;
                var units = new List<(string Unit, BaseDefender Defender, int Index)>();
                for (int i = 0; i < stored.Count; i++)
                    units.Add((stored[i].UnitIni, stored[i], i));
                foreach (string troop in Invasions.TroopsAt(b))
                    units.Add((troop, null, units.Count + offset));
                var entry = new NearDefence { Base = b };
                result.Add(entry);
                all.Add((entry, units, itsOwn));
            }
            int room = MostLandUnits - LandUnitsAshore(engagement);
            foreach (var (entry, units, free) in all.OrderBy(x => GeoPoint.DistanceNm(_state.Position(x.Entry.Base), engagement.Point)))
                foreach (var unit in units)
                {
                    int size = Invasions.LandUnitsOf(unit.Unit);
                    if (free)
                        entry.Stands.Add(unit);
                    else if (size <= room)
                    {
                        entry.Stands.Add(unit);
                        room -= size;
                    }
                    else
                        (unit.Defender != null ? entry.LeftOutStored : entry.LeftOutTroops).Add(unit.Unit);
                }
            return result;
        }

        // The land units a battle ashore or at a beach stands by itself: the defenders of its target and the landing's vehicles.
        private int LandUnitsAshore(Engagement engagement)
        {
            Landing landing = engagement.Landing;
            int n = 0;
            if (landing?.Ashore == true && _state.Base(landing.BaseId) is BaseDefinition goal)
                n += Invasions.AssaultDefenders(goal).Sum(Invasions.LandUnitsOf);
            if (landing?.BeachCellId != null && Invasions.Fronts?.Map?.Cell(landing.BeachCellId) is LandCell cell)
                n += Invasions.BeachDefenders(cell).Count;
            if ((landing?.Ashore == true || landing?.BeachCellId != null) && _state.TaskForces.FirstOrDefault(t => t.Id == landing.TaskForceId) is TaskForce group)
                n += Invasions.LandingForce(group).Sum(f => f.Units.Count);
            return n;
        }

        // The land units a battle has before its fields are placed, for the cap, as AddDefences will stand them.
        private int LandUnitsNear(Engagement engagement) =>
            NearDefences(engagement).Sum(e => e.Stands.Sum(s => Invasions.LandUnitsOf(s.Unit))) + LandUnitsAshore(engagement);

        // (A place with two airfields beside its port (Reykjavik's until its empty airport was dropped; none in the campaigns now) is two entries of DefendingBases, one store: it stands at the first that holds it, the
        // other bringing its own troops.)
        private IReadOnlyList<BaseDefender> StoredOnce(BaseDefinition b, HashSet<string> stood)
        {
            IReadOnlyList<BaseDefender> stored = Invasions.StoredAt(b);
            return stored.Count > 0 && stood.Add(Invasions.PlaceKey(b)) ? stored : Array.Empty<BaseDefender>();
        }

        // A stored defender in a battle, at `spot`: one unit, or a Hawk battery's launcher there and its parts CompanionNm round it, all under its id.
        private List<BattleUnit> DefenderUnits(BaseDefinition b, BaseDefender defender, int index, Dictionary<string, int> spent, GeoPoint spot, GeoPoint facing, bool objective, Func<string> tag)
        {
            BattleUnit anchor = DefenceUnit(b, defender.UnitIni, index, spent, spot, facing, objective, tag);
            anchor.DefenderId = defender.Id;
            var units = new List<BattleUnit> { anchor };
            IReadOnlyList<string> parts = Invasions.Companions(defender.UnitIni);
            for (int k = 0; k < parts.Count; k++)
            {
                BattleUnit part = DefenceUnit(b, parts[k], index, null, GeoPoint.Offset(spot, k * 360.0 / parts.Count, Invasions.CompanionNm), facing, objective, tag);
                part.DefenderId = defender.Id;
                part.Part = true;
                units.Add(part);
            }
            return units;
        }

        // (0.22) The bases whose land units stand in an engagement's battle (AddDefences' rule below), one
        // for each place (a base and the airfield or port beside it).
        public List<BaseDefinition> DefendingBases(Engagement engagement)
        {
            var bases = new List<BaseDefinition>();
            if (Invasions == null || engagement == null)
                return bases;
            BaseDefinition goal = engagement.Landing != null ? _state.Base(engagement.Landing.BaseId) : null;
            var placed = new HashSet<string>();
            foreach (BaseDefinition b in _state.Definition.bases.Where(b => _state.OwnerOf(b.id) != null))
            {
                if (placed.Contains(b.id))
                    continue;
                List<BaseDefinition> place = Invasions.Place(b);
                bool joins = goal != null
                    ? place.Any(x => x.id == goal.id || x.port == goal.id || GeoPoint.DistanceNm(_state.Position(x), _state.Position(goal)) <= Invasions.DefencesNm)
                      && _state.OwnerOf(b.id) == _state.OwnerOf(goal.id)
                    : place.Any(x => GeoPoint.DistanceNm(_state.Position(x), engagement.Point) <= Invasions.BattleDefencesNm);
                if (!joins)
                    continue;
                // (A place split between the sides is an entry each: the one of its bases listed first no longer speaks for the other's store.)
                string holder = _state.OwnerOf(b.id);
                placed.UnionWith(place.Where(x => _state.OwnerOf(x.id) == holder).Select(x => x.id));
                bases.Add(b);
            }
            return bases;
        }

        // (0.22: shore batteries and SAM sites joined a battle near a base unannounced) What
        // stands ashore in an engagement's battle, for `sideId`'s deployment screen and briefing: "Ashore within 25 nm: Fuzhou's
        // defences (2 anti-ship batteries (HY-2), 2 SAM sites (SA-2) and 3 ground units) fight in this battle." for the enemy's;
        // "Ours ashore within 25 nm: Sasebo's defences (...) support us." (50 nm for a landing's). Places with none standing left out.
        public (string Theirs, string Ours) DefencesAshore(Engagement engagement, string sideId)
        {
            if (Invasions == null)
                return (null, null);
            // (Each with how far off it is, nearest first; the fields placed in a battle the player fights too (FieldDefences), by
            // what stands. An enemy field beyond 25 nm named only where we have a sighting, by that sighting: the near ones are those NoteDefences marks as seen.)
            var theirs = new List<(double Nm, string Text)>();
            var ours = new List<(double Nm, string Text)>();
            var leftOut = new List<(bool Ours, string Text)>();
            foreach (NearDefence near in NearDefences(engagement, ashore: true))
            {
                BaseDefinition b = near.Base;
                bool own = _state.OwnerOf(b.id) == sideId;
                List<string> stored = near.Stands.Where(s => s.Defender != null).Select(s => s.Unit).ToList();
                int troops = near.Stands.Count(s => s.Defender == null);
                if (stored.Count + troops > 0)
                    (own ? ours : theirs).Add((GeoPoint.DistanceNm(_state.Position(b), engagement.Point), $"{b.name}|{Invasions.DescribeUnits(stored, troops)}"));
                if (near.LeftOutStored.Count + near.LeftOutTroops.Count > 0)
                    leftOut.Add((own, $"{b.name}'s {Invasions.DescribeUnits(near.LeftOutStored, near.LeftOutTroops.Count)}"));
            }
            bool farOurs = false, farTheirs = false;
            HashSet<string> sources = SourceFields(engagement);
            // ((FieldDefences) A field whose port stands the batteries and coastal guns apart from it: a line each, the port named with its own distance.)
            void Far(List<(double Nm, string Text)> list, FieldDefence entry, IEnumerable<string> units)
            {
                bool Battery(string unit) => Invasions.KindOf(unit) is DefenderKind kind && (kind == DefenderKind.AntiShip || kind == DefenderKind.CoastalGun);
                List<string> all = units.ToList(), byPort = entry.Port == null ? new List<string>() : all.Where(Battery).ToList();
                List<string> byField = entry.Port == null ? all : all.Where(u => !Battery(u)).ToList();
                if (byField.Count > 0)
                    list.Add((entry.Nm, $"{entry.Field.name}|{Invasions.DescribeUnits(byField, 0)}"));
                if (byPort.Count > 0)
                    list.Add((entry.PortNm, $"{entry.Port.name}|{Invasions.DescribeUnits(byPort, 0)}"));
            }
            foreach (FieldDefence entry in FieldDefences(engagement, DefenceSources(engagement, FieldsInReach(engagement, sources)), LandUnitsNear(engagement)))
            {
                bool own = _state.OwnerOf(entry.Field.id) == sideId;
                if (own || !_state.Definition.fogOfWar)
                {
                    if (entry.Stands.Count > 0)
                    {
                        Far(own ? ours : theirs, entry, entry.Stands.Select(s => s.Defender.UnitIni));
                        farOurs |= own;
                        farTheirs |= !own;
                    }
                    if (entry.LeftOut.Count > 0)
                        leftOut.Add((own, $"{entry.Field.name}'s {Invasions.DescribeUnits(entry.LeftOut.Select(d => d.UnitIni), 0)}"));
                    continue;
                }
                if (!(Invasions.Known(sideId, entry.Field) is BaseSighting seen) || seen.StoredSeen.Count == 0 && seen.Batteries + seen.SamSites + seen.Radars == 0)
                    continue;
                if (seen.StoredSeen.Count > 0)
                    Far(theirs, entry, seen.StoredSeen);
                else
                    theirs.Add((entry.Nm, $"{entry.Field.name}|{seen.DescribeSites()}"));
                farTheirs = true;
                if (entry.LeftOut.Count > 0)
                    leftOut.Add((false, $"some of {entry.Field.name}'s"));
            }
            string Line(List<(double Nm, string Text)> list)
            {
                var parts = new List<string>();
                foreach (var (nm, text) in list.OrderBy(x => x.Nm))
                {
                    string[] split = text.Split('|');
                    parts.Add(parts.Count == 0 ? $"{split[0]}'s defences, {nm:0} nm off ({split[1]})" : $"{split[0]}'s, {nm:0} nm off ({split[1]})");
                }
                return parts.Count <= 1 ? parts.FirstOrDefault() : $"{string.Join(", ", parts.Take(parts.Count - 1))}, and {parts.Last()}";
            }
            string Tail(bool own, bool far)
            {
                List<string> out_ = leftOut.Where(l => l.Ours == own).Select(l => l.Text).ToList();
                return (out_.Count > 0 ? $" Left out, no room for them: {string.Join("; ", out_)}." : "")
                       + (far ? $" Those beyond {Invasions.BattleDefencesNm:0} nm stand only in a battle you fight yourself." : "");
            }
            return (theirs.Count == 0 ? null : $"Ashore in this battle: {Line(theirs)}.{Tail(false, farTheirs)}",
                    ours.Count == 0 ? null : $"Ours ashore in this battle: {Line(ours)} support us.{Tail(true, farOurs)}");
        }

        // The bases' defences ashore (Invasions; 0.22: coastal units in the battle, ground troops and anti-air missile
        // defence systems, the ground troops joining at 50 as well): the land units (Invasions.DefendersOf) of a landing's target
        // and, with it, of every place within Invasions.DefencesNm of the target and every airfield the target supplies (its
        // `port`) whose own garrison stands with it; in any other battle, of every place within BattleDefencesNm of the battle.
        // A base and the airfield or port next to it are one place (Invasions.Place, once); each unit on land round its own base
        // (LandSpots), facing the battle, of its nation's variant.
        private void AddDefences(BattlePlan plan, Func<string> tag)
        {
            if (Invasions == null)
                return;
            Engagement engagement = plan.Engagement;
            BaseDefinition goal = engagement.Landing != null ? _state.Base(engagement.Landing.BaseId) : null;
            // (A beach battle's target's capture place: its land units are the battle's objective, BattleUnit.Objective.)
            // ((Rework I4) A battle ashore: its port's place stands apart (AddAshore), every one of its defenders the objective; (Tsoying had been
            // "taken" in the game, not in the campaign) nothing else, not the airfields its port supplies: the game's objective,
            // its trigger and the campaign's rule (Invasions.AshoreFought) on the same units.)
            var objective = engagement.Landing?.Beach == true && engagement.Landing.Ashore != true && goal != null
                ? new HashSet<string>(Invasions.CapturePlace(goal).Select(x => x.id)) : new HashSet<string>();
            var ashore = engagement.Landing?.Ashore == true && goal != null ? new HashSet<string>(Invasions.Place(goal).Select(x => x.id)) : new HashSet<string>();
            foreach (NearDefence near in NearDefences(engagement))
            {
                BaseDefinition b = near.Base;
                List<BaseDefinition> place = Invasions.Place(b);
                // (Its stored units first, each under its id, once a store; then its troops; within the battle's cap.)
                List<string> units = near.Stands.Select(s => s.Unit).ToList();
                // ((0.26, auto-resolve step 3) Its coastal batteries short of the missiles they fired before and haven't reloaded.)
                List<Dictionary<string, int>> spent = Invasions.BatterySpent(b, units);
                GeoPoint at = _state.Position(b);
                List<GeoPoint> spots = LandSpots(_nav, at, units.Count);
                // (No land for them: left out, never on water.)
                plan.LandUnitsLeftOut.AddRange(units.Skip(spots.Count).Concat(near.LeftOutStored).Concat(near.LeftOutTroops).Select(u => $"{b.name}: {u}"));
                bool target = place.Any(x => objective.Contains(x.id));
                for (int i = 0; i < spots.Count; i++)
                {
                    var (unit, defender, index) = near.Stands[i];
                    if (defender != null)
                        plan.Units.AddRange(DefenderUnits(b, defender, index, spent[i], spots[i], engagement.Point, target, tag));
                    else
                        plan.Units.Add(DefenceUnit(b, unit, index, spent[i], spots[i], engagement.Point, target, tag));
                }
            }
            if (ashore.Count > 0)
                AddAshore(plan, goal, tag);
            // ((Rework I5) A battle for a beach: its own defenders ashore, AddBeach; the bases near it as any battle's, above.)
            if (engagement.Landing?.BeachCellId != null)
                AddBeach(plan, tag);
        }

        // (Rework I5, round I-19; Sim/Invasions.Beach.cs) A battle for a beach: its defenders (Invasions.BeachDefenders: its coastal garrison by
        // terrain and the land war's division there, capped) on land round its defence point (Landing.BeachPoint), every one the battle's
        // objective (TakeBeach, its message once all are destroyed), and the landing's battalions on the beach on the sea side, where the group
        // comes from (PortAssault.Place on the game's DEM, as at a port), facing the defence point, their waypoints there where the drive is dry.
        private void AddBeach(BattlePlan plan, Func<string> tag)
        {
            Engagement engagement = plan.Engagement;
            LandCell cell = Invasions.Fronts?.Map?.Cell(engagement.Landing.BeachCellId);
            if (cell == null)
                return;
            TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == engagement.Landing.TaskForceId);
            List<(string Unit, string Nation, string DivisionId, int Battalion)> defenders = Invasions.BeachDefenders(cell);
            List<(Invasions.Battalion Battalion, List<string> Units)> force = group != null ? Invasions.LandingForce(group) : new List<(Invasions.Battalion, List<string>)>();
            GeoPoint centre = engagement.Landing.BeachPoint;
            PortAssault.Placed placed = PortAssault.Place(HeightAround(engagement.Point), centre, group?.Position ?? engagement.Point, defenders.Count, force.Sum(f => f.Units.Count));
            GeoPoint facing = placed.BeachFound ? placed.Beach : engagement.Point;
            string holder = Invasions.Fronts.OwnerOf(cell), place = Invasions.BeachName(cell);
            int first = plan.Units.Count;
            for (int i = 0; i < placed.Garrison.Count; i++)
            {
                var (unit, nation, division, battalion) = defenders[i];
                GeoPoint at = placed.Garrison[i];
                List<string> variants = LandVariants(unit, nation, holder);
                plan.Units.Add(new BattleUnit
                {
                    Tag = tag(),
                    SideId = holder,
                    Nation = nation,
                    UnitIni = unit,
                    Kind = BattleUnitKind.Land,
                    Position = at,
                    HeadingDeg = GeoPoint.DistanceNm(at, facing) < 0.1 ? 0 : GeoPoint.BearingDeg(at, facing),
                    GroupName = $"{place} beach defences",
                    GroupId = -300000 - cell.Index,
                    Objective = true,
                    Ashore = true,
                    AshoreDivisionId = division,
                    AshoreBattalion = battalion,
                    Variant = variants.Count > 0 ? variants[i % variants.Count] : null,
                });
            }
            plan.LandUnitsLeftOut.AddRange(defenders.Skip(placed.Garrison.Count).Select(u => $"{place} beach: {u.Unit}"));
            var take = new BattleObjective
            {
                Key = "TakeBeach", Text = $"Take the beach {Invasions.At(place)}: destroy every defender ashore", Score = 100,
                Message = $"BEACHHEAD WON|Every defender ashore is destroyed: the beach {Invasions.At(place)} is ours as the battle ends.|Continue",
            };
            take.UnitTags.AddRange(plan.Units.Skip(first).Select(u => u.Tag));
            if (engagement.PlayerSideId == engagement.Landing.AttackerSideId && take.UnitTags.Count > 0)
                plan.Objectives.Add(take);
            AddLandingForce(plan, group, force, placed, centre, tag);
        }

        // A base's land unit in a battle (AddDefences): of its defender's nation's variant (LandVariant), facing `facing`, its coastal
        // battery's missiles aboard.
        private BattleUnit DefenceUnit(BaseDefinition b, string unit, int i, Dictionary<string, int> spent, GeoPoint spot, GeoPoint facing, bool objective, Func<string> tag)
        {
            string nation = Invasions.DefenderNation(b);
            // ((0.26, auto-resolve step 3) A coastal missile battery's missiles aboard, its file's less those it fired before; null
            // for any other land unit.)
            // ((Rework G7) Its coastal missile site struck: there, silent, Sim/LandSites. (A base's batteries come first among its land units.))
            bool silent = LandSites.BatteriesSilent(_state, b) && i < Invasions.BatteriesOf(b).Count;
            // ((Rework G10) Its SAM site struck: the same, for the place's SAMs. There to be destroyed, nothing to fire.)
            bool samsSilent = Invasions.SamSite(unit) && LandSites.SamsSilent(_state, b);
            Dictionary<string, int> aboard = silent || samsSilent ? Invasions.SilentAboard(unit) : Invasions.BatteryAboard(unit, spent);
            List<string> variants = LandVariants(unit, nation, _state.OwnerOf(b.id));
            return new BattleUnit
            {
                Tag = tag(),
                SideId = _state.OwnerOf(b.id),
                Nation = nation,
                UnitIni = unit,
                Kind = BattleUnitKind.Land,
                Position = spot,
                HeadingDeg = GeoPoint.DistanceNm(spot, facing) < 0.1 ? 0 : GeoPoint.BearingDeg(spot, facing),
                GroupName = $"{b.name} defences",
                GroupId = -100000 - _state.Definition.bases.IndexOf(b),
                BaseId = b.id,
                RadarOut = LandSites.AirSightOut(_state, b),
                LandSpent = spent,
                LandAboard = aboard,
                LandMissileNm = Invasions.BatteryReachNm(unit, aboard),
                LandDry = silent || aboard != null && aboard.Count > 0 && aboard.Values.All(n => n <= 0),
                SamsSilent = samsSilent,
                Objective = objective,
                Variant = variants.Count > 0 ? variants[i % variants.Count] : null,
            };
        }

        // A land unit's variants of `nation` (its flag's). (0.25, Red Tide's allies: a unit the game has none of that nation's, an RoC base's
        // M113, stands as its holder's first nation's, the US's; with none of that either, a Rapier, as its Default; before, a random variant
        // of any nation. In Pacific 1985 too: Australia's and Japan's M109s, M113s, M42s and M60s stand as the US's, China's SA-2s as the
        // Soviets'.) ((Rework I4) A landing's vehicles the same way, by the landing group's nation and side.)
        private List<string> LandVariants(string unit, string nation, string sideId)
        {
            // ((Rework P6, F: the long run's 1985 unit snapshot has no HMMWV TOW, which the game's files have) A unit the catalogue doesn't
            // know: no variant, never a null reference that would end the battle's plan; (package F) told in the game's log, once a
            // unit, so that a real catalogue miss in the game is never hidden.)
            if (_catalog.Ship(unit)?.Flags is not { } flags)
            {
                lock (MissingTold)
                    if (MissingTold.Add(unit))
                        Missing?.Invoke($"MISSING land unit {unit} in the unit catalogue: placed in the battle with no paint scheme.");
                return new List<string>();
            }
            List<string> variants = flags.Where(f => f.Nation == nation).Select(f => f.Variant).ToList();
            if (variants.Count == 0 && _state.Definition.Side(sideId)?.nations.FirstOrDefault() is string first && first != nation)
                variants = flags.Where(f => f.Nation == first).Select(f => f.Variant).ToList();
            if (variants.Count == 0 && flags.Any(f => f.Variant == "Default"))
                variants.Add("Default");
            return variants;
        }

        // (Rework I4, rounds I-4 and I-18; Sim/Invasions.Ashore.cs) A battle ashore at a port: the port's defenders (Invasions.AssaultDefenders:
        // its batteries, SAM sites and garrison) on land round it, every one the battle's objective, and the landing's battalions
        // (Invasions.LandingForce) on the beach on the port's sea side, where the landing group comes from (PortAssault.Place, on the game's
        // DEM round the battle, Seabed; the campaign's heightmap where it has none), each facing the port, its waypoint at the port where
        // the drive there is dry. Ashore: both sides fight land units by themselves (MissionWriter). Those with no room left out (logged).
        private void AddAshore(BattlePlan plan, BaseDefinition b, Func<string> tag)
        {
            Engagement engagement = plan.Engagement;
            TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == engagement.Landing.TaskForceId);
            List<string> defenders = Invasions.AssaultDefenders(b);
            List<(Invasions.Battalion Battalion, List<string> Units)> force = group != null ? Invasions.LandingForce(group) : new List<(Invasions.Battalion, List<string>)>();
            GeoPoint port = _state.Position(b);
            // ((Istanbul: only for the ports in the chunks the game stamps) There the beach's dry drive is
            // judged to the garrison's ground when the port's own point is water, PortAssault.Place.)
            PortAssault.Placed placed = PortAssault.Place(HeightAround(engagement.Point), port, group?.Position ?? engagement.Point, defenders.Count, force.Sum(f => f.Units.Count),
                                                          dryToGarrison: Seabed?.Around(engagement.Point)?.Stamped(port) == true);
            GeoPoint facing = placed.BeachFound ? placed.Beach : engagement.Point;
            List<Dictionary<string, int>> spent = Invasions.BatterySpent(b, defenders);
            // (Its stored units come first among them, each under its id, a Hawk battery with its parts.)
            IReadOnlyList<BaseDefender> stored = Invasions.StoredAt(b);
            int firstDefender = plan.Units.Count;
            for (int i = 0; i < placed.Garrison.Count; i++)
            {
                List<BattleUnit> units = i < stored.Count ? DefenderUnits(b, stored[i], i, spent[i], placed.Garrison[i], facing, true, tag)
                    : new List<BattleUnit> { DefenceUnit(b, defenders[i], i, spent[i], placed.Garrison[i], facing, objective: true, tag) };
                foreach (BattleUnit unit in units)
                {
                    unit.Ashore = true;
                    plan.Units.Add(unit);
                }
            }
            plan.LandUnitsLeftOut.AddRange(defenders.Skip(placed.Garrison.Count).Select(u => $"{b.name}: {u}"));
            // (The game shows it: complete, and the player told, once every defender is destroyed; the campaign takes the port as the battle
            // is applied, Invasions.AshoreFought.)
            var take = new BattleObjective
            {
                Key = "TakePort", Text = $"Take {b.name}: destroy every defender ashore", Score = 100,
                Message = $"{b.name.ToUpperInvariant()} TAKEN|Every defender ashore is destroyed: {b.name} is ours as the battle ends.|Continue",
                // ((Reveal the last three defenders) The hunt for the last tank behind a rise: the last
                // three's positions are given to the attacker in the played battle.)
                RevealLast = Invasions.LastDefendersKnown,
            };
            take.UnitTags.AddRange(plan.Units.Skip(firstDefender).Select(u => u.Tag));
            if (engagement.PlayerSideId == engagement.Landing.AttackerSideId && take.UnitTags.Count > 0)
                plan.Objectives.Add(take);
            int firstLanded = plan.Units.Count;
            AddLandingForce(plan, group, force, placed, port, tag);
            // ((Rework P7, package U) The player defending his port against a game master's landing: the game's
            // main objective "Hold <port>: destroy the enemy's troops ashore" on the landing's troops ashore, mirrored from TakePort: "<PORT> HELD"
            // when they are all destroyed; failed with "<PORT> LOST" when every defender ashore is (BattleObjective.FailTags, MissionWriter's
            // second trigger). The port itself still falls only as the battle is applied (Invasions.AshoreFought).)
            if (engagement.PlayerSideId != engagement.Landing.AttackerSideId && HoldPort(b, plan.Units.Skip(firstLanded), plan.Units.Skip(firstDefender).Take(firstLanded - firstDefender))
                    is BattleObjective hold)
                plan.Objectives.Add(hold);
        }

        // ((Rework P7, package U, D2) The defender's objective at his port, on the landing's troops ashore; null with none ashore.)
        internal static BattleObjective HoldPort(BaseDefinition b, IEnumerable<BattleUnit> landed, IEnumerable<BattleUnit> defenders)
        {
            var hold = new BattleObjective
            {
                Key = "HoldPort", Text = $"Hold {b.name}: destroy the enemy's troops ashore", Score = 100,
                Message = $"{b.name.ToUpperInvariant()} HELD|The enemy's troops ashore are destroyed: {b.name} stays ours as the battle ends.|Continue",
                FailMessage = $"{b.name.ToUpperInvariant()} LOST|Every defender ashore is destroyed: {b.name} falls to the enemy as the battle ends.|Continue",
            };
            hold.UnitTags.AddRange(landed.Where(u => u.AshoreShipId != 0).Select(u => u.Tag));
            hold.FailTags.AddRange(defenders.Select(u => u.Tag));
            return hold.UnitTags.Count > 0 ? hold : null;
        }

        // The ground's height round a battle (metres, below 0 the sea), for its land units ashore: the game's DEM (Seabed), else the campaign's
        // heightmap. ((Istanbul) The DEM's own ground in the chunks the game stamps too, Seabed.LandHeightM: before, the
        // heightmap's there, every land point 0 m, no ground at all for the garrison of a port in one.)
        private Func<GeoPoint, double> HeightAround(GeoPoint point) =>
            Seabed?.Around(point) is Seabed seabed
                ? p => seabed.LandHeightM(p)
                : p => _nav.IsWater(p) ? -Math.Max(1, _nav.DepthM(p)) : _nav.IsSolidLand(p, LandSpotMinM, around: false) ? 10 : 1;

        // (Rework I4; (rework I5) a beach's too) A landing's battalions ashore where PortAssault.Place stood them (`placed.Landing`), each facing
        // `target`, its waypoint `placed.Aims`'; those with no room left out (logged).
        private void AddLandingForce(BattlePlan plan, TaskForce group, List<(Invasions.Battalion Battalion, List<string> Units)> force, PortAssault.Placed placed, GeoPoint port,
                                     Func<string> tag)
        {
            if (group == null)
                return;
            string nation = group.Nation ?? _state.Definition.Side(group.SideId)?.nations.FirstOrDefault();
            int k = 0;
            foreach (var (battalion, units) in force)
                foreach (string unit in units)
                {
                    if (k >= placed.Landing.Count)
                    {
                        plan.LandUnitsLeftOut.Add($"{group.Name} landing force: {unit}");
                        continue;
                    }
                    List<string> variants = LandVariants(unit, nation, group.SideId);
                    GeoPoint at = placed.Landing[k];
                    plan.Units.Add(new BattleUnit
                    {
                        Tag = tag(),
                        SideId = group.SideId,
                        Nation = nation,
                        UnitIni = unit,
                        Kind = BattleUnitKind.Land,
                        Position = at,
                        HeadingDeg = GeoPoint.DistanceNm(at, port) < 0.1 ? 0 : GeoPoint.BearingDeg(at, port),
                        Waypoint = placed.Aims[k],
                        GroupName = $"{group.Name} landing force",
                        GroupId = -200000 - group.Id,
                        Ashore = true,
                        AshoreShipId = battalion.ShipId,
                        AshoreBattalion = battalion.Index,
                        AshoreStrength = battalion.Strength,
                        Variant = variants.Count > 0 ? variants[k % variants.Count] : null,
                    });
                    k++;
                }
        }

        // Places on land round a point for its land units (0.22: a land unit spawns on land and
        // is certain to be on land when the battle starts), LandSpotApartNm apart at least, in rings out to LandSpotNm: on
        // solid land first (NavGrid.IsSolidLand: the heightmap's cell and its eight neighbours at LandSpotMinM or more), then,
        // for a small island with none, on a land cell; never on water (before 0.22 the rest went 0.2 nm off the base, often
        // in its harbour). At most `count`: a unit with no spot is left out of the battle (AddDefences). In the battle the game's
        // finer terrain is checked again (Game/Battle/BattleSession.CheckAshore).
        // An atoll the heightmap has no land cell for at all within LandSpotNm (Wake, Midway, Kwajalein: smaller than a cell):
        // its units stand on the base itself, IslandSpotNm round its point, IslandApartNm apart (`onBase`; the game's terrain has
        // the island, and CheckAshore certifies it in the battle).
        public const double LandSpotNm = 8, LandSpotApartNm = 0.4, IslandSpotNm = 0.45, IslandApartNm = 0.12;
        public const int LandSpotMinM = 2;

        public static List<GeoPoint> LandSpots(NavGrid nav, GeoPoint around, int count) => LandSpots(nav, around, count, out _);

        public static List<GeoPoint> LandSpots(NavGrid nav, GeoPoint around, int count, out bool onBase)
        {
            var spots = new List<GeoPoint>();
            onBase = false;
            foreach (bool solid in new[] { true, false })
                for (double r = 0.5; r <= LandSpotNm && spots.Count < count; r += 0.5)
                {
                    int bearings = Math.Max(16, (int)(r * 8));
                    for (int k = 0; k < bearings && spots.Count < count; k++)
                    {
                        GeoPoint p = GeoPoint.Offset(around, k * 360.0 / bearings + r * 7, r);
                        if (nav.IsSolidLand(p, LandSpotMinM, around: solid) && spots.All(q => GeoPoint.DistanceNm(p, q) >= LandSpotApartNm))
                            spots.Add(p);
                    }
                }
            if (spots.Count > 0 || count <= 0)
                return spots;
            onBase = true;
            spots.Add(around);
            for (double r = IslandApartNm; r <= IslandSpotNm + 1e-9 && spots.Count < count; r += IslandApartNm)
            {
                int bearings = Math.Max(6, (int)(2 * Math.PI * r / IslandApartNm));
                for (int k = 0; k < bearings && spots.Count < count; k++)
                {
                    GeoPoint p = GeoPoint.Offset(around, k * 360.0 / bearings, r);
                    if (spots.All(q => GeoPoint.DistanceNm(p, q) >= IslandApartNm * 0.99))
                        spots.Add(p);
                }
            }
            return spots;
        }

        // Every ship's start afloat (0.22: at the start of a port battle, the ships in port must not spawn on
        // land): ours as deployed, the enemy's where EnemyStart puts it or where it is (a landing's approach: the base's groups sortied at its
        // port), convoys, escorts on their stations. Each start is at sea at the heightmap's 0.05°, which near a coast may be land
        // or a shoal in the game's finer terrain. Open water is NavGrid.IsOpenWater (its cell and the eight round it OpenWaterDepthM
        // deep, SubmarineDepthM for a submarine). A group whose leader isn't in it, or (0.23.1) any of whose ships is within
        // ShipSeparationNm of another group's (the groups sortied from a port all at its egress), moves as a whole, by the leader's offset to the
        // nearest open water by sea within AfloatSearchNm (NavGrid.OpenWaterNear) where every ship of it lands in open water,
        // ShipSeparationNm clear of the other groups' ships: its formation kept (R3). Then any ship still not in
        // open water (none fits, or an escort's station alone on a shoal) is moved on its own to the nearest that is, clear of the
        // others, within DeepSearchNm by sea (0.23: landing ships aground as the battle began, their stations among
        // islands; 6 nm before, then shallow water: a landing group among the islands off Mokpo started three of its four ships in
        // 5-20 m); else to the nearest at ShallowWaterDepthM within it (still no land in or beside its cell; an enclosed sound with
        // no deep water near); else it stays (BattlePlan.ShipsNotAfloat). A ship moved on its own starts off its station
        // (OffStation: the game then places its formation where written, not on stations round its leader). Headings and
        // waypoints kept. Logged (Game/Battle/BattleSession.WriteMission); the game's own terrain is checked again at the start
        // (BattleSession.CheckAfloat).
        public const double AfloatSearchNm = 6, DeepSearchNm = 20;

        private void Afloat(BattlePlan plan)
        {
            List<BattleUnit> ships = plan.Units.Where(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine).ToList();
            int DepthOf(BattleUnit u) => u.Kind == BattleUnitKind.Submarine ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM;
            foreach (IGrouping<int, BattleUnit> group in ships.GroupBy(u => u.GroupId))
            {
                List<BattleUnit> members = group.OrderBy(u => u.ShipIndex).ToList();
                BattleUnit leader = members[0];
                // (0.23.1: ships had spawned on top of each other, in port battles first: every group in port
                // sorties to the port's egress, Orders.Egress, and started the battle there, leader on leader) A group, even of one
                // ship, within ShipSeparationNm of another group's ship moves as a whole too, clear of them.
                bool crowded = members.Any(u => ships.Any(o => o.GroupId != u.GroupId && GeoPoint.DistanceNm(o.Position, u.Position) < ShipSeparationNm - 1e-6));
                if (!crowded && (members.Count < 2 || _nav.IsOpenWater(leader.Position, DepthOf(leader))))
                    continue;
                GeoPoint from = leader.Position;
                GeoPoint Shifted(BattleUnit u, GeoPoint to) => new GeoPoint(u.Position.Lat + to.Lat - from.Lat, u.Position.Lon + to.Lon - from.Lon);
                bool Fits(GeoPoint to) => members.All(u => _nav.IsOpenWater(Shifted(u, to), DepthOf(u))
                                                           && ships.All(o => members.Contains(o) || GeoPoint.DistanceNm(o.Position, Shifted(u, to)) >= ShipSeparationNm));
                // (A crowded group, a carrier group off a port, may find room only farther: DeepSearchNm.)
                GeoPoint? found = _nav.OpenWaterNear(from, AfloatSearchNm, DepthOf(leader), Fits);
                if (found == null && crowded)
                    found = _nav.OpenWaterNear(from, DeepSearchNm, DepthOf(leader), Fits);
                if (!(found is GeoPoint to))
                    continue;
                foreach (BattleUnit u in members)
                    u.Position = Shifted(u, to);
                plan.ShipsMovedAfloat.Add($"{leader.GroupName}: the group, {members.Count} ships ({GeoPoint.DistanceNm(from, to):0.0} nm)");
            }
            foreach (BattleUnit ship in ships)
            {
                int depth = DepthOf(ship);
                // (0.23.1) A ship still on another's (its group found no room as a whole) is moved on its own too.
                bool onAnother = ships.Any(o => o.GroupId != ship.GroupId && GeoPoint.DistanceNm(o.Position, ship.Position) < ShipSeparationNm - 1e-6);
                if (_nav.IsOpenWater(ship.Position, depth) && !onAnother)
                    continue;
                bool Free(GeoPoint p) => ships.All(o => o == ship || GeoPoint.DistanceNm(o.Position, p) >= ShipSeparationNm);
                GeoPoint? to = _nav.OpenWaterNear(ship.Position, DeepSearchNm, depth, Free);
                if (to == null && !_nav.IsOpenWater(ship.Position, NavGrid.ShallowWaterDepthM))
                    to = _nav.OpenWaterNear(ship.Position, DeepSearchNm, NavGrid.ShallowWaterDepthM, Free);
                string name = $"{ship.GroupName}: {ship.Hull?.Name ?? ship.UnitIni}";
                if (to == null)
                {
                    if (!_nav.IsOpenWater(ship.Position, NavGrid.ShallowWaterDepthM))
                        plan.ShipsNotAfloat.Add(name);
                    continue;
                }
                plan.ShipsMovedAfloat.Add($"{name} ({GeoPoint.DistanceNm(ship.Position, to.Value):0.0} nm)");
                ship.Position = to.Value;
                ship.OffStation = true;
            }
        }

        // Convoys run from the enemy: in the battle, (0.24.1, B2) once their side detects an enemy ship or submarine within ScatterNm
        // of a merchant (a mission trigger; not an aircraft, not a contact far off), each merchant breaks away
        // at flank speed, FleeNm out away from where the enemy starts, (0.23: ships must not
        // run aground in the first place) each on its own way on deep water, round islands and off coasts
        // (BattleOrders.FleeWay; none: it doesn't scatter). (0.24.1, B2) A merchant has its way from the start whatever the enemy is:
        // with no enemy ship or submarine in the battle no trigger is written (MissionWriter.WriteScatter) and the merchants keep to
        // the convoy's course. An AI convoy's escort keeps its station and fights (BattleOrders.Runs); the player's is the player's.
        private void Scatter(BattlePlan plan)
        {
            if (!ConvoysScatter)
                return;
            foreach (IGrouping<TaskForce, BattleUnit> convoy in plan.Units.Where(u => u.TaskForce?.Convoy != null).GroupBy(u => u.TaskForce))
            {
                List<BattleUnit> enemies = plan.Units.Where(u => u.SideId != convoy.Key.SideId).ToList();
                List<BattleUnit> merchants = convoy.Where(u => u.Hull == null || u.Hull.Id != convoy.Key.Convoy.EscortId).ToList();
                if (enemies.Count == 0 || merchants.Count == 0)
                    continue;
                // (0.24.1, B2) Away from the enemy's ships and submarines, which scatter it; with only aircraft, from them.
                List<BattleUnit> afloat = enemies.Where(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine).ToList();
                if (afloat.Count > 0)
                    enemies = afloat;
                var threat = new GeoPoint(enemies.Average(u => u.Position.Lat), enemies.Average(u => u.Position.Lon));
                foreach (BattleUnit merchant in merchants)
                    merchant.FleeWay = BattleOrders.FleeWay(_nav, merchant.Position, threat);
            }
        }

        // (0.23, mirror the map: unseen groups started at random points of their areas, up to 40-80 nm from where
        // they were, and the group in contact anywhere in the band whatever the way it came) An enemy group's start, where the
        // campaign map has it, measured from our nearest group as it starts: one not in the contact where it is, pushed out along
        // its bearing from that group to the contact's close minimum if nearer; the group in contact on its real bearing, at its
        // real distance held between the close ranges (40-120 nm in open sea, 60-120 for a carrier pair). A ship's start on water
        // and every start the close minimum from all of ours: else the nearest such point along that bearing (farther first),
        // then turning StartTurnDeg at a time up to StartTurnMostDeg; Afloat sees to shoals. Not random: the deployment screen's
        // area (EstimateOf) is drawn round where it is, a stale contact's round where we believe it is (ContactBriefing.Believed),
        // which the start may be far from (ContactBriefing.AreaStatus says so).
        private const double StartStepNm = 2, StartTurnDeg = 5, StartTurnMostDeg = 45, StartPushMostNm = 80;

        private GeoPoint EnemyStart(Engagement engagement, Mover enemy, List<GeoPoint> ours)
        {
            if (ours.Count == 0)
                return enemy.Position;
            bool ship = enemy is TaskForce, inContact = engagement.Contacts.Contains(enemy);
            // A submarine contact's short minimum is for the groups in it (and submarines): other enemy groups joining
            // it keep the waters' own.
            double min = engagement.Ranges.Submarine && !inContact && !IsSubmarineGroup(enemy)
                ? RangesAt(engagement.Point).CloseMinNm
                : engagement.Ranges.CloseMinNm;
            double max = inContact ? Math.Max(min, engagement.Ranges.CloseMaxNm) : min + StartPushMostNm;
            GeoPoint anchor = ours.OrderBy(o => GeoPoint.DistanceNm(o, enemy.Position)).First();
            double real = GeoPoint.DistanceNm(anchor, enemy.Position);
            // (Our nearest group: none of ours nearer.)
            if (real >= min && (!inContact || real <= max))
                return enemy.Position;
            double at = Math.Max(min, Math.Min(max, real));
            // (On top of ours: away from the contact's point.)
            double bearing = real >= 0.1 ? GeoPoint.BearingDeg(anchor, enemy.Position)
                : GeoPoint.DistanceNm(engagement.Point, anchor) >= 0.1 ? GeoPoint.BearingDeg(engagement.Point, anchor) : 0;
            bool Allowed(GeoPoint p) => (!ship || _nav.IsNavigable(p)) && ours.All(o => GeoPoint.DistanceNm(o, p) >= min - 0.01);
            var distances = new List<double> { at };
            for (double d = at + StartStepNm; d <= max; d += StartStepNm)
                distances.Add(d);
            for (double d = at - StartStepNm; d >= min; d -= StartStepNm)
                distances.Add(d);
            for (double turn = 0; turn <= StartTurnMostDeg; turn += StartTurnDeg)
                foreach (double side in turn == 0 ? new double[] { 0 } : new double[] { turn, -turn })
                    foreach (double d in distances)
                    {
                        GeoPoint p = GeoPoint.Offset(anchor, bearing + side, d);
                        if (Allowed(p))
                            return p;
                    }
            GeoPoint along = GeoPoint.Offset(anchor, bearing, at);
            return ship && !_nav.IsNavigable(along) ? enemy.Position : along;
        }

        // (0.23: stand-off raiders start beyond their minimum range in played battles; a Backfire raid met on the
        // coast started 30-55 nm off, inside its AS-4s' 100 nm, where the game's aircraft hold their fire) An AI raid whose
        // anti-ship weapons can't be fired inside a distance (StandOffNm) starts StandOffMarginNm beyond it from every ship of
        // ours: pushed out from where EnemyStart puts it along the bearing from our nearest ship (2 nm steps), then turning as
        // EnemyStart does, never nearer to any of our groups than it was, nor farther from that ship than the contact's air join
        // range.
        // Our aircraft alone don't move it: a raid our fighters meet far from our ships starts where they meet it.
        public const double StandOffMarginNm = 10;

        private GeoPoint StandOffStart(Engagement engagement, Mover enemy, GeoPoint start, List<GeoPoint> ours, List<GeoPoint> ourShips)
        {
            double least = StandOffNm(enemy);
            if (least <= 0 || ourShips.Count == 0)
                return start;
            // (The air join distance in force: a ringed contact's (a landing's too), AirJoinOf.)
            double airJoin = AirJoinOf(engagement);
            double beyond = Math.Min(least + StandOffMarginNm, airJoin);
            double farthest = Math.Min(beyond + StartPushMostNm, airJoin);
            double kept = ours.Count == 0 ? 0 : ours.Min(o => GeoPoint.DistanceNm(o, start));
            bool Allowed(GeoPoint p) => ourShips.All(s => GeoPoint.DistanceNm(s, p) >= beyond - 0.01) && ours.All(o => GeoPoint.DistanceNm(o, p) >= kept - 0.01);
            if (Allowed(start))
                return start;
            GeoPoint anchor = ourShips.OrderBy(s => GeoPoint.DistanceNm(s, start)).First();
            double bearing = GeoPoint.DistanceNm(anchor, start) >= 0.1 ? GeoPoint.BearingDeg(anchor, start) : GeoPoint.BearingDeg(engagement.Point, anchor);
            for (double turn = 0; turn <= StartTurnMostDeg; turn += StartTurnDeg)
                foreach (double side in turn == 0 ? new double[] { 0 } : new double[] { turn, -turn })
                    for (double d = beyond; d <= farthest; d += StartStepNm)
                    {
                        GeoPoint p = GeoPoint.Offset(anchor, bearing + side, d);
                        if (Allowed(p))
                            return p;
                    }
            return GeoPoint.Offset(anchor, bearing, beyond);
        }

        // The nearest an AI raid (a flight on a strike at ships: AirMission.Strike) can fire at ships from: the least minimum
        // range (WeaponSpec.MinRangeNm) of the anti-ship weapons it still carries (Carries; as SortieNeeds counts a raid's). 0 for
        // any other flight or group, or with none aboard: a raid with something that fires closer isn't held off.
        private double StandOffNm(Mover mover) =>
            mover is Flight flight && AiMissionOf(flight)?.Mission == AI.AirMission.Strike ? StandOffOf(Carries(flight.UnitIni, flight.LoadoutName, flight)) : 0;

        // (0.24.3: aircraft too close fall back to launch their weapons) In a battle (BattleSession.WatchStandOff)
        // an AI aircraft still carrying anti-ship weapons with a minimum range (StandOffOf, `minimumNm`) that is inside it of the nearest of our ships
        // is sent to StandOffOutPoint: StandOffMarginNm beyond that range from the ship, on the bearing away from it (`fallbackDeg`, its own heading,
        // when it is right over the ship); it is let go once within StandOffHoldReachedNm of the point. Inside: strictly nearer than the range.
        public const double StandOffHoldReachedNm = 3;

        public static bool StandOffInside(double nmFromNearestShip, double minimumNm) => minimumNm > 0 && nmFromNearestShip < minimumNm;

        public static GeoPoint StandOffOutPoint(GeoPoint aircraft, GeoPoint ship, double minimumNm, double fallbackDeg)
        {
            double away = GeoPoint.DistanceNm(ship, aircraft) < 0.5 ? fallbackDeg : GeoPoint.BearingDeg(ship, aircraft);
            return GeoPoint.Offset(ship, away, minimumNm + StandOffMarginNm);
        }

        // (0.24.3) The same for any weapons aboard (the AI's strike task asks it of what its flight has left: AirMissionTask).
        internal static double StandOffOf(IEnumerable<WeaponSpec> weapons)
        {
            List<WeaponSpec> antiShip = weapons.Where(w => w.PrimaryAsuw && w.Asuw && w.Category != AmmoCategory.Gun).ToList();
            return antiShip.Count == 0 ? 0 : antiShip.Min(w => w.MinRangeNm);
        }

        // Start point, first waypoint and heading of a group. Our groups are kept inside their deployment areas
        // (and ships on water); an enemy's start is used as given.
        private (GeoPoint Start, GeoPoint? Waypoint, double Heading) Start(Mover mover, Placement placement, bool inZone, GeoPoint contact)
        {
            if (placement == null)
                return (mover.Position, null, Heading(mover, contact));
            GeoPoint start = inZone ? PlaceInZone(mover, placement.Position, mover.Position) : placement.Position;
            GeoPoint? waypoint = placement.Waypoint;
            double heading = waypoint.HasValue && GeoPoint.DistanceNm(start, waypoint.Value) > 0.1
                ? GeoPoint.BearingDeg(start, waypoint.Value)
                : Heading(mover, contact);
            return (start, waypoint, heading);
        }

        // Our task force: the leader where the player placed the group, heading for its first waypoint. In
        // formation the whole formation is kept inside the area (PlaceFormation); escorts start on their stations
        // (Formations) and keep them in the battle, those whose station is outside the area or on land start as
        // near as they can and take it once the battle starts. Dispersed, each ship starts where the player
        // placed it (inside the area, on water) and heads for the waypoint.
        // (`arming`: Plan's standDown false, ReadyDeck.)
        private void AddTaskForce(BattlePlan plan, TaskForce taskForce, Deployment deployment, Func<string> tag, bool arming = false)
        {
            // ((1.0.1: the boat had been dragged inside the ring on the Deploy tab, skipping the run-in past the patrol) In a SEAL insertion
            // the boat starts where it is (DeployLocked): its first course his, its place not.
            Placement placement = deployment.PlacementOf(taskForce);
            bool locked = DeployLocked(plan.Engagement);
            if (locked && placement != null)
                placement = new Placement { Position = taskForce.Position, Waypoint = placement.Waypoint };
            var (start, waypoint, heading) = Start(taskForce, placement, inZone: true, plan.Engagement.Point);
            // (This group's own choice: Deployment.IsDispersed.)
            bool dispersed = deployment.IsDispersed(taskForce);
            if (!dispersed && waypoint.HasValue && !locked)
            {
                start = PlaceFormation(taskForce, start, start, waypoint.Value);
                heading = Course(start, waypoint.Value, heading);
            }
            List<(GeoPoint Position, bool OnStation)> formation = dispersed ? null : FormationStarts(taskForce, start, heading);
            List<GeoPoint> spread = dispersed ? DispersedStarts(taskForce, start, heading) : null;
            for (int i = 0; i < taskForce.Ships.Count; i++)
            {
                Hull ship = taskForce.Ships[i];
                GeoPoint position = start;
                Station? station = null;
                if (i > 0 && dispersed)
                {
                    position = !locked && deployment.ShipPlacements.TryGetValue(ship.Id, out GeoPoint placed)
                        ? PlaceInZone(taskForce, placed, spread[i])
                        : spread[i];
                }
                else if (i > 0)
                {
                    station = Formations.StationOf(taskForce, i);
                    position = formation[i].Position;
                }
                // (0.25, audit F09: a fleet's second sub sat at 0 kn) A submarine sails alone, no formation member
                // (MissionWriter writes surface ships' formations only), so in formation it is given the leader's waypoint as well,
                // moved by where it starts from the leader so that it keeps its place (the leader's own when that would be on land):
                // with none it sat at its start for the whole battle.
                GeoPoint? own = i == 0 || dispersed ? waypoint : null;
                if (own == null && waypoint.HasValue && _catalog.IsSubmarine(ship.UnitIni))
                {
                    GeoPoint moved = GeoPoint.DistanceNm(start, position) < 0.01 ? waypoint.Value
                        : GeoPoint.Offset(waypoint.Value, GeoPoint.BearingDeg(start, position), GeoPoint.DistanceNm(start, position));
                    own = _nav.IsNavigable(moved) ? moved : waypoint;
                }
                BattleUnit unit = Ship(taskForce, i, position, heading, own, station, tag);
                unit.OffStation = formation != null && !formation[i].OnStation;
                ReadyDeck(unit, arming);
                plan.Units.Add(unit);
            }
        }

        // --- A carrier's armed flights ready on her deck (0.25, the same for carriers) -------------------------------------
        // As a field's (audit F10: BattleFields.Parked, SettleReady), the player's carrier entering a battle he plays keeps her armed,
        // held flights (AIR OPS READY; not a LAUNCH, nor a relief: IsHeldArmed, ArmedAirframes) on her deck, armed in their loadout,
        // for him to launch: her section in the mission (Game/Battle/MissionWriter) has her wing lines with them aboard (CarrierWings.
        // Lines, CameIn), a ready-up task each under a squadron of those lines (ReadySquadrons; FlightDeck_ReadyUpTask, ready at once,
        // its launch held) and their load on top of her magazine (ReadyLoad, DeckKeys) for the tasks to take. Her flights still arming
        // stand down as before (CarrierAir.StandDown); the AI's carriers keep their wing as they had it. In the campaign they stay what
        // they were, aloft from her deck (Aboard + Aloft + Lost == Full) until the battle is applied (SettleDecks).

        // Whether a carrier's pending flight waits ready on her deck in a battle (the others stand down): the player's, armed and held,
        // all of its aircraft armed (a carrier flight is of one type and arms at once), off a carrier whose wing lines are known (no
        // lines, the game flies its own wing, which can't be told apart: stood down as before).
        public bool ReadiesOnDeck(PendingFlight pending)
        {
            if (pending == null || pending.CarrierHullId == 0 || _air.Deck == null || !IsHeldArmed(pending) || pending.Airframes.Count == 0
                || ArmedAirframes(pending).Count() != pending.Airframes.Count)
                return false;
            Hull hull = _air.Deck.HullOf(pending.CarrierHullId, out TaskForce group);
            return hull != null && _state.IsPlayerSide(group.SideId) && _catalog.Ship(hull.UnitIni) is ShipSpec spec
                   && CarrierWings.Tracked(spec, hull) && spec.WingLinesOf(hull.Variant, hull.Name) != null;
        }

        // A carrier's flights that wait ready on her deck in a battle (ReadiesOnDeck), in the order they were armed. (The contact
        // screen's briefing names them: ContactBriefing.)
        public List<PendingFlight> ReadyOnDeck(Hull hull) =>
            hull == null ? new List<PendingFlight>() : _state.PendingFlights.Where(p => p.CarrierHullId == hull.Id && ReadiesOnDeck(p)).ToList();

        // Her flights ready on her deck into her battle unit (BattleUnit.ParkedReady), each under a squadron of the wing lines she is
        // written with (ReadySquadrons). The player's carriers only.
        // ((Audit L32) `arming`: the odds' plan (Plan's standDown false): her flights still arming too, all their aircraft, as if stood down
        // (their weapons were drawn from her magazine as they began arming, ReadyLoad puts them back on top); a kept wing's only (another's
        // whole wing is flown as it is). StandDownReady stands them down with the rest once RESOLVE is pressed.)
        private void ReadyDeck(BattleUnit unit, bool arming = false)
        {
            if (unit.Hull == null || unit.Kind != BattleUnitKind.Ship || !_state.IsPlayerSide(unit.SideId) || !(_catalog.Ship(unit.UnitIni) is ShipSpec spec))
                return;
            var ready = new List<ParkedReady>();
            bool kept = arming && CarrierWings.Tracked(spec, unit.Hull);
            foreach (PendingFlight pending in _state.PendingFlights.Where(p => p.CarrierHullId == unit.Hull.Id && (ReadiesOnDeck(p) || kept && p.Airframes.Count > 0)).ToList())
            {
                var those = new ParkedReady { Pending = pending, UnitIni = pending.UnitIni, LoadoutName = pending.LoadoutName };
                those.Airframes.AddRange(ReadiesOnDeck(pending) ? ArmedAirframes(pending) : pending.Airframes);
                ready.Add(those);
            }
            if (ready.Count > 0)
                unit.ParkedReady.AddRange(CarrierWings.ReadySquadrons(CarrierWings.Lines(spec, unit.Hull, ready: ready), ready));
        }

        // A battle the player has the auto-resolve window settle, once he confirms it (UI's AutoResolveBattle, right before
        // AutoResolve.Resolve; looking at the odds changes nothing, they count them aboard: CarrierWings.CameIn): its carriers'
        // flights ready on deck stand down after all, their aircraft back aboard and their weapons in the magazine, so that they fight
        // with her wing as the rest of it does, told. (A landing left to its garrison stands them down in Plan, `autoResolved`.)
        public void StandDownReady(BattlePlan plan)
        {
            if (plan == null || _air.Deck == null)
                return;
            foreach (BattleUnit carrier in plan.Units.Where(u => u.ParkedReady.Count > 0 && u.Hull != null && u.Kind == BattleUnitKind.Ship).ToList())
            {
                var told = new List<string>();
                foreach (PendingFlight pending in carrier.ParkedReady.Select(r => r.Pending).Distinct().Where(p => _state.PendingFlights.Contains(p)).ToList())
                {
                    told.Add(pending.Callsign);
                    _air.Deck.Cancel(pending);
                }
                carrier.ParkedReady.Clear();
                if (told.Count > 0)
                    _state.Tell(carrier.SideId, $"{carrier.GroupName}'s battle is auto-resolved: {Story.Join(told)} stood down on {carrier.Hull.Name}, aircraft and weapons back aboard to fight with her wing.",
                        MessageKind.Air, MessageLevel.Notice, carrier.TaskForce?.Position ?? carrier.Position, carrier.GroupId);
            }
            // ((Audit L32) The odds' plan stood nothing down (Plan's standDown false): any flight of her still pending that ReadyDeck didn't
            // take (a wing not kept) stands down now, as Plan would have. Nothing is left after a plan that stood them down.)
            foreach (TaskForce group in plan.Units.Where(u => u.TaskForce != null && u.Hull != null && u.Kind == BattleUnitKind.Ship && _state.IsPlayerSide(u.SideId))
                         .Select(u => u.TaskForce).Distinct().ToList())
                _air.Deck.StandDown(group, null, autoResolved: true);
        }

        // ((Audit L32, second case) A battle whose mission couldn't be written or launched (UI's PlayBattle: the player stays on the contact screen): the
        // carrier flights its plan stood down go back as they were, arming as far on as they had got, told. Once: the next try makes a new plan.)
        public void PutBackStoodDown(BattlePlan plan)
        {
            if (plan == null || _air.Deck == null || plan.StoodDown.Count == 0)
                return;
            var told = new Dictionary<TaskForce, List<string>>();
            foreach (PendingFlight pending in plan.StoodDown)
                if (_air.Deck.PutBack(pending, out TaskForce group))
                {
                    if (!told.TryGetValue(group, out List<string> names))
                        told[group] = names = new List<string>();
                    names.Add(pending.Callsign);
                }
            plan.StoodDown.Clear();
            foreach (var back in told)
                _state.Tell(back.Key.SideId, $"{back.Key.Name}'s battle could not be started: {Story.Join(back.Value)} back as before.", MessageKind.Air, MessageLevel.Notice, back.Key.Position, back.Key.Id);
        }

        // A battle launched to be played (UI's PlayBattle, its mission written): each group of ours told once of its carriers' flights
        // ready on deck, "CVBG Kitty Hawk: Tomcat 1 (4 F-14A, AirToAir) armed on Kitty Hawk's deck, ready to launch." (Not as it is
        // planned: a plan is made again at each click of the contact screen, and an auto-resolved one stands them down.)
        public void TellReady(BattlePlan plan)
        {
            if (plan == null)
                return;
            // ((Allied battle AI, package 1) Not an allied carrier's: her flights are aboard for her own commander, no launch of the player's.)
            foreach (IGrouping<int, BattleUnit> group in plan.Units.Where(u => u.ParkedReady.Count > 0 && u.Hull != null && u.Kind == BattleUnitKind.Ship && !u.Allied).GroupBy(u => u.GroupId))
            {
                List<string> ready = group.SelectMany(c => c.ParkedReady.Where(r => r.Pending != null).GroupBy(r => r.Pending)
                        .Select(f => $"{f.Key.Callsign} ({f.Sum(r => r.Airframes.Count)} {_catalog.DisplayName(f.Key.UnitIni)}, {f.Key.LoadoutName}) armed on {c.Hull.Name}'s deck")).ToList();
                BattleUnit first = group.First();
                if (ready.Count > 0)
                    _state.Tell(first.SideId, $"{first.GroupName}: {Story.Join(ready)}, ready to launch.", MessageKind.Air, MessageLevel.Notice,
                        first.TaskForce?.Position ?? first.Position, first.GroupId);
            }
        }

        // After a played battle, before her wing's losses and draw (ApplyWings), each carrier of ours still afloat with flights ready on
        // her deck: of each (BattleUnit.ParkedReady) as many as still waited on her deck as it ended (`Waiting`, read by the game side:
        // ready-up tasks not launched, counts by type and loadout, not identity; none read: all) stay in their flight, armed and held, as
        // they were; the others (launched, or their task aborted) leave it (LeaveFlight) and are back aboard, as if stood down
        // (CarrierAir.Cancel's way), the battle then taking from her deck those it read lost (ApplyWings: the read counts her ready
        // aircraft as hers, BattleSession.Wings). Their load is netted against what the battle read she gave (`used`, against her
        // magazine and the ready load on top, BattleSession.Wings): the battle's draw less their load, or their load less the draw
        // back into her magazine when they used less than they brought (given back first, capped at full, then
        // drawn whole, a magazine refilled while they were held paid twice). Returns `used` netted so (her draw left for ApplyWings).
        // So nothing is counted twice: what is aloft stays aloft, the rest is aboard or lost, and her magazine ends where the game's
        // did (full at most). (Unlike a field's, no cool-down: a carrier's wing comes out of a battle ready, as before.) A carrier
        // sunk has lost them with her (CarriersLost, CarrierAir.LoseFlights).
        private Dictionary<string, WingDraw> SettleDecks(BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, WingDraw> used)
        {
            var netted = used == null ? new Dictionary<string, WingDraw>() : used.ToDictionary(u => u.Key, u => u.Value);
            foreach (BattleUnit carrier in plan.Units.Where(u => u.ParkedReady.Count > 0 && u.Hull != null && u.Kind == BattleUnitKind.Ship && !destroyed.Contains(u.Tag)))
            {
                ShipSpec spec = _catalog.Ship(carrier.UnitIni);
                var back = new WingDraw();
                foreach (ParkedReady ready in carrier.ParkedReady)
                {
                    if (!_state.PendingFlights.Contains(ready.Pending) || !(_catalog.Aircraft(ready.UnitIni) is AircraftSpec aircraft) || aircraft.Loadouts.Count == 0)
                        continue;
                    LoadoutSpec loadout = aircraft.Loadout(ready.LoadoutName);
                    List<Airframe> still = ready.Airframes.Where(a => ready.Pending.Airframes.Contains(a) && a.Status == AirframeStatus.Armed).ToList();
                    foreach (Airframe airframe in still.Skip(Math.Max(0, ready.Waiting ?? still.Count)).ToList())
                        if (LeaveFlight(_state, ready.Pending, airframe, loadout))
                        {
                            CarrierWings.Give(spec, carrier.Hull, ready.UnitIni, 1);
                            back.Add(CarrierWings.Cost(_catalog, loadout.Weapons));
                        }
                }
                if (back.Points <= 0 && back.Stores.Values.All(n => n <= 0))
                    continue;
                WingDraw drawn = netted.TryGetValue(carrier.Tag, out WingDraw d) && d != null ? d : new WingDraw();
                var give = new WingDraw { Points = Math.Max(0, back.Points - drawn.Points) };
                var take = new WingDraw { Points = Math.Max(0, drawn.Points - back.Points) };
                foreach (string category in back.Stores.Keys.Concat(drawn.Stores.Keys).Distinct())
                {
                    int net = (back.Stores.TryGetValue(category, out int b) ? b : 0) - (drawn.Stores.TryGetValue(category, out int t) ? t : 0);
                    give.Stores[category] = Math.Max(0, net);
                    take.Stores[category] = Math.Max(0, -net);
                }
                CarrierWings.Return(spec, carrier.Hull, give);
                netted[carrier.Tag] = take;
            }
            return netted;
        }

        // An enemy task force in its formation (the default screen unless it has one), at its start; escorts whose
        // station is on land start as near to it as they can. The leader (and each submarine, which sails alone)
        // heads for the waypoint of its mission (MissionOf), (0.23) then its own way (BattleOrders.Plot).
        private void AddEnemyTaskForce(BattlePlan plan, TaskForce taskForce, Placement placement, Func<string> tag)
        {
            var (start, waypoint, heading) = Start(taskForce, placement, inZone: false, plan.Engagement.Point);
            List<Hull> order = BattleOrder(taskForce);
            bool carrierLeads = order[0] != taskForce.Ships[0];
            // (The screen round the carrier is its surface ships'; a submarine, which sails alone, starts on its own station.)
            List<Hull> surface = order.Where(h => !_catalog.IsSubmarine(h.UnitIni)).ToList();
            Station StationOf(int i) => !carrierLeads ? Formations.StationOf(taskForce, i)
                : _catalog.IsSubmarine(order[i].UnitIni) ? Formations.StationOf(taskForce, taskForce.Ships.IndexOf(order[i]))
                : Formations.Default(surface.IndexOf(order[i]), surface.Count);
            List<(GeoPoint Position, bool OnStation)> formation = StartsInFormation(order.Count, StationOf, start, heading, zones: null);
            for (int i = 0; i < order.Count; i++)
            {
                Station? station = i == 0 ? (Station?)null : StationOf(i);
                bool alone = i == 0 || _catalog.IsSubmarine(order[i].UnitIni);
                BattleUnit unit = Ship(taskForce, order[i], i, formation[i].Position, heading, alone ? waypoint : null, station, tag);
                unit.OffStation = !formation[i].OnStation;
                plan.Units.Add(unit);
            }
        }

        // The order an enemy group sails in the battle (0.22.1: no planes had come off the Kiev): the game runs a CVS's
        // air operations only when it leads its formation (the game's AI code, the Kiev and Minsk are CVS), and the Minsk sails
        // behind the landing ships it escorts. So its first CVS leads (a fleet carrier, role Carrier, flies anyway),
        // for the battle only: the campaign's order and stations are untouched, saves in progress are fixed as they are.
        // Its escorts then take the default screen round it (AddEnemyTaskForce): their stations re-based on it would put
        // a landing ring's far escorts 6 nm off, past the deep-water routes' clearance. (0.23: the carrier groups had only
        // launched helicopters, with the Moskva leading) The CVS whose air group has fixed-wing aircraft leads (a Kiev before a Moskva,
        // which carries helicopters only: with the Moskva leading, the Kiev's Yak-38s stayed aboard; CarrierWings.FliesJets), else
        // the first CVS.
        public List<Hull> BattleOrder(TaskForce taskForce)
        {
            var order = new List<Hull>(taskForce.Ships);
            List<Hull> cvs = order.Where(s => !_catalog.IsSubmarine(s.UnitIni) && _catalog.Ship(s.UnitIni) is ShipSpec spec && spec.HasRole("CVS")).ToList();
            Hull carrier = cvs.FirstOrDefault(s => CarrierWings.FliesJets(_catalog, _catalog.Ship(s.UnitIni), s)) ?? cvs.FirstOrDefault();
            if (carrier != null && carrier != order[0])
            {
                order.Remove(carrier);
                order.Insert(0, carrier);
            }
            return order;
        }

        private BattleUnit Ship(TaskForce taskForce, int index, GeoPoint position, double heading, GeoPoint? waypoint, Station? station, Func<string> tag) =>
            Ship(taskForce, taskForce.Ships[index], index, position, heading, waypoint, station, tag);

        private BattleUnit Ship(TaskForce taskForce, Hull ship, int index, GeoPoint position, double heading, GeoPoint? waypoint, Station? station, Func<string> tag)
        {
            // (Each warship under its own flag, 0.21: a Japanese escort in a US group; a convoy's merchants under the convoy's.)
            string nation = Flags.InBattle(_state, _catalog, taskForce, ship);
            return new BattleUnit
            {
                Tag = tag(),
                SideId = taskForce.SideId,
                Nation = nation,
                Variant = FlagVariant(ship, index, nation),
                UnitIni = ship.UnitIni,
                Kind = _catalog.IsSubmarine(ship.UnitIni) ? BattleUnitKind.Submarine : BattleUnitKind.Ship,
                Position = position,
                HeadingDeg = heading,
                Waypoint = waypoint,
                GroupName = taskForce.Name,
                GroupId = taskForce.Id,
                TaskForce = taskForce,
                ShipIndex = index,
                Hull = ship,
                Station = station,
                // ((Rework O2: the AI chooses when to emit and can also start emitting) A group's EMCON (Intel/Emcon) is the
                // campaign map's only: a battle, played or auto-resolved, chooses its own emissions (Silent left to the auto-resolve's rule).)
            };
        }

        // (0.25, after the carrier air test: the Midway had a Japanese voice in battle; every ship speaks with its own
        // nation's voice) The variant a ship with no hull of its own sails as (none of its class's named hulls left, or none named; not one
        // renamed in campaign.json, which sails its class's Default): one of its class's under its own flag, as the game's voice and flag are
        // its variant's (ObjectBaseParameters.LoadFromSimpleParameters: Nation from the variant; VesselLoader: setNation). The mission's
        // "Random" picks any of the class's but the Default, of any nation (ObjectBaseParameters.PickNonDefaultEntryIfExists): a Soviet
        // Kilo came out Indian or Algerian, a Tarantul Vietnamese, a US convoy's freighter Soviet, each under that flag and with that voice
        // (the English fallback for a nation with none, VoiceMessage.GetVoiceClip). Null (the mission's Default for a leader, Random
        // else, as before) when that is already of its flag: a leader's class Default flying it, an escort's class variants all flying
        // it; and when none of them does. A leader whose class Default flies another flag sails one of the others
        // under its own (it sailed the Default, under that other flag). An escort with no other of its flag sails the Default if that
        // one is. Picked among those no ship of the campaign sails as (Hull.Variant: a hull-less escort not sharing a named sister's
        // name), else among all of its flag; by the hull's id: the same in every battle.
        private string FlagVariant(Hull ship, int index, string nation)
        {
            // (Atlantic 1972) A ship flying a flag of its own (Hull.Nation: the Egyptian and East German Osas, the Turkish
            // Gearings, the Danish Type 205s, renamed or not): the variant it would sail if that is of its flag; else one of its class's of its
            // flag (the game's own hull and name: BattleUnit.VariantWritten); a class with none of it (a stand-in hull: the S-boats on Sa'ar
            // hulls, HMS Ashanti on an Alvand) its Default, no navy's hull number on it, OneFlagAClass flying its flag over it.
            if (ship.Nation != null && !string.IsNullOrEmpty(nation) && _catalog.Ship(ship.UnitIni)?.Flags is List<(string Variant, string Nation)> classFlags && classFlags.Count > 0)
            {
                string sails = ship.Renamed ? "Default" : ship.Variant;
                if (sails != null && classFlags.Any(f => f.Variant == sails && f.Nation == nation))
                    return sails;
                List<string> mine = classFlags.Where(f => f.Nation == nation).Select(f => f.Variant).ToList();
                if (mine.Count == 0)
                    return "Default";
                List<string> hulls = mine.Where(v => v != "Default").DefaultIfEmpty("Default").ToList();
                var taken = new HashSet<string>(_state.TaskForces.SelectMany(t => t.Ships).Where(s => s.UnitIni == ship.UnitIni && s.Variant != null).Select(s => s.Variant));
                List<string> open = hulls.Where(v => !taken.Contains(v)).ToList();
                List<string> choice = open.Count > 0 ? open : hulls;
                return choice[(ship.Id & int.MaxValue) % choice.Count];
            }
            if (ship.Variant != null || ship.Renamed || string.IsNullOrEmpty(nation) || !(_catalog.Ship(ship.UnitIni)?.Flags is List<(string Variant, string Nation)> flags))
                return null;
            List<(string Variant, string Nation)> others = flags.Where(f => f.Variant != "Default").ToList();
            bool main = flags.Any(f => f.Variant == "Default" && f.Nation == nation);
            if (index == 0 && main || index > 0 && others.All(f => f.Nation == nation))
                return null;
            List<string> own = others.Where(f => f.Nation == nation).Select(f => f.Variant).ToList();
            if (own.Count == 0)
                return index > 0 && main ? "Default" : null;
            var sailed = new HashSet<string>(_state.TaskForces.SelectMany(t => t.Ships).Where(s => s.UnitIni == ship.UnitIni && s.Variant != null).Select(s => s.Variant));
            List<string> free = own.Where(v => !sailed.Contains(v)).ToList();
            List<string> pick = free.Count > 0 ? free : own;
            return pick[(ship.Id & int.MaxValue) % pick.Count];
        }

        private void AddFlight(BattlePlan plan, Flight flight, Placement placement, bool inZone, Func<string> tag)
        {
            var (start, waypoint, heading) = Start(flight, placement, inZone, plan.Engagement.Point);
            Squadron squadron = _state.Squadron(flight.SquadronId);
            // (0.22: the fuel synced, aircraft sent home at bingo) Its fuel as the campaign has it, and its way home.
            Home home = _air.DestinationOf(flight);
            // (0.25, battle fixes item 3: a ship's deck a home only for her own flights) A carrier's flight has her as its home in
            // the battle (HomeTag: her ship's tag, added before her flights; MissionWriter writes it as their HomeBase), so that the game
            // lands it aboard her only, never on another deck of her group (BattleFields.OwnDeck). HomeField stays her campaign place.
            BattleUnit carrier = flight.CarrierHullId == 0 ? null
                : plan.Units.FirstOrDefault(u => u.Kind != BattleUnitKind.Field && u.Hull != null && u.Hull.Id == flight.CarrierHullId);
            for (int i = 0; i < flight.Airframes.Count; i++)
            {
                BattleUnit aircraft = Aircraft(tag(), flight.SideId, flight.Nation, flight.UnitIni, flight.LoadoutName, flight.Name, flight.Id,
                    GeoPoint.Offset(start, heading + 135, AircraftSpacingNm * i), heading, FlightAltitudeFt, squadron, flight.Airframes[i], flight);
                aircraft.Waypoint = waypoint;
                aircraft.FullFuelNm = flight.MaxFuelNm;
                aircraft.FuelShare = flight.MaxFuelNm > 0 ? Math.Max(0, Math.Min(1, flight.FuelNm / flight.MaxFuelNm)) : 1;
                aircraft.ReserveNm = AirOperations.ReserveNm(flight);
                aircraft.HomeField = home?.Point;
                aircraft.HomeTag = carrier?.Tag;
                aircraft.JokerNm = BattleFuel.JokerNmOf(_catalog.Aircraft(flight.UnitIni));
                aircraft.Tanker = Tankers.IsTanker(_state.Definition, flight.UnitIni);
                plan.Units.Add(aircraft);
            }
        }

        // Ready aircraft taking off from their airfield, already airborne over it when the battle starts; only as
        // many as the field has weapons and fuel for, after the sorties before it from the same field (`fieldStocks`: what
        // each field has left for the next; they are taken when the battle is over, Apply).
        private void AddSortie(BattlePlan plan, AirfieldSortie sortie, Func<string> tag, Dictionary<string, BaseStock> fieldStocks)
        {
            BaseDefinition field = _state.Base(sortie.Squadron.BaseId);
            GeoPoint position = _state.Position(field);
            double heading = GeoPoint.BearingDeg(position, plan.Engagement.Point);
            LoadoutSpec loadout = _catalog.Aircraft(sortie.UnitIni).Loadout(sortie.LoadoutName);
            List<Airframe> airframes;
            if (sortie.Armed != null)
            {
                // (0.24) An armed, held flight's aircraft: their weapons and fuel are out of the stock already, so none is counted or
                // reserved here (nor taken in Apply). One no longer held (stood down meanwhile) sends nothing; a flight's aircraft in
                // two sorties are not sent twice.
                if (!_state.PendingFlights.Contains(sortie.Armed))
                    return;
                airframes = ArmedAirframes(sortie.Armed).Where(a => !plan.Units.Any(u => u.Airframe == a)).Take(sortie.Count).ToList();
            }
            else
            {
                if (!fieldStocks.TryGetValue(field.id, out BaseStock left))
                    fieldStocks[field.id] = left = _state.StockOf(field.id).Copy();
                int armed = Logistics.CanArm(left, _catalog, loadout, sortie.Count);
                if (armed < sortie.Count)
                    _state.Tell(sortie.Squadron.SideId, $"{field.name} has weapons and fuel for {armed} of {sortie.Count} {_catalog.Aircraft(sortie.UnitIni).DisplayName} ({loadout.Name}).", MessageKind.Air, MessageLevel.Notice, _state.Position(field));
                airframes = sortie.Squadron.Airframes
                    .Where(a => a.UnitIni == sortie.UnitIni && a.Status == AirframeStatus.Ready)
                    .Take(armed).ToList();
                Logistics.Reserve(left, _catalog, loadout, airframes.Count);
            }
            // (0.25, audit F60) Each sortie its own group (the game's formation, MissionWriter; the report's line): two sorties from
            // one squadron (an armed, held flight and idle aircraft, two types, a landing's defence and a field's sortie) shared
            // -Squadron.Id and flew as one vic on one leader. An armed flight's sortie is the flight (-PendingFlight.Id: ids come from
            // one counter, CampaignState.NextId, so none is another squadron's) under its callsign; the squadron's first idle sortie
            // keeps -Squadron.Id; another of it takes one of its own past the bases' and fields' (-300000 less the plan's units so
            // far, which grow with every sortie that adds any). Its aircraft start beside the sorties before it, not on them.
            int groupId = sortie.Armed != null ? -sortie.Armed.Id : -sortie.Squadron.Id;
            if (plan.Units.Any(u => u.GroupId == groupId))
                groupId = -300000 - plan.Units.Count;
            string name = sortie.Armed != null && !string.IsNullOrEmpty(sortie.Armed.Callsign) ? $"{sortie.Armed.Callsign} ({field.name})" : $"{sortie.Squadron.Name} ({field.name})";
            int before = plan.Units.Count(u => u.Kind == BattleUnitKind.Aircraft && u.Flight == null && u.Squadron?.BaseId == field.id);
            // (0.22) Off its field full, home to it at bingo.
            double full = _catalog.Aircraft(sortie.UnitIni).RangeNm(loadout);
            for (int i = 0; i < airframes.Count; i++)
            {
                // (0.25: its squadron's flag, Flags.OfAircraft; the field's before, which only the game's default livery followed.)
                // ((Rework Q2.2) Each aircraft's own where a type's squadron holds two nations': SquadronRule.)
                BattleUnit aircraft = Aircraft(tag(), sortie.Squadron.SideId, airframes[i] != null ? SquadronRule.NationOf(_state, sortie.Squadron, airframes[i]) : Flags.OfAircraft(_state, sortie.Squadron, sortie.UnitIni), sortie.UnitIni, sortie.LoadoutName, name, groupId,
                    GeoPoint.Offset(position, heading + 135, AircraftSpacingNm * (before + i)), heading, SortieAltitudeFt, sortie.Squadron, airframes[i], null);
                aircraft.FullFuelNm = full;
                aircraft.ReserveNm = AirOperations.ReserveFraction * full;
                aircraft.HomeField = position;
                aircraft.JokerNm = BattleFuel.JokerNmOf(_catalog.Aircraft(sortie.UnitIni));
                aircraft.FieldSortie = sortie.Ai;
                aircraft.Armed = sortie.Armed;
                // (0.22.1: the aircraft stationed there could not be used) The player's sortie heads for the contact, up to
                // AirWaypointNm on the way (as a flight in the air, DefaultWaypoint): with none, it held over its field, up to 300 nm
                // off, as the AI's did before 0.22 R4. (The AI's are given theirs after, SortieWaypoint.)
                if (!sortie.Ai)
                    aircraft.Waypoint = GeoPoint.Offset(position, heading, Math.Min(AirWaypointNm, GeoPoint.DistanceNm(position, plan.Engagement.Point)));
                plan.Units.Add(aircraft);
            }
        }

        // (0.24) One aircraft of an armed, held flight that went into the battle leaves the flight, with its share of the weapons and
        // fuel the flight holds (already out of the stock: no new draw); the flight stays armed and held with the rest, gone with
        // its last. False when the unit is no such aircraft, or its flight was stood down since (Cancel gave its load back).
        private bool SpendArmed(BattleUnit aircraft, LoadoutSpec loadout) => LeaveFlight(_state, aircraft.Armed, aircraft.Airframe, loadout);

        // (0.24; 0.25, audit F10: also for one parked ready on its field and launched there, BattleFields.SettleReady) An airframe of
        // an armed, held flight leaves it with its share of the flight's weapons and fuel (`loadout`'s); the flight gone with its last.
        internal static bool LeaveFlight(CampaignState state, PendingFlight pending, Airframe airframe, LoadoutSpec loadout)
        {
            if (pending == null || !state.PendingFlights.Contains(pending) || !pending.Airframes.Remove(airframe))
                return false;
            foreach (var weapon in loadout.Weapons)
                if (pending.Weapons.TryGetValue(weapon.Key, out int held))
                    pending.Weapons[weapon.Key] = Math.Max(0, held - weapon.Value);
            pending.FuelT = Math.Max(0, pending.FuelT - loadout.FuelKg / 1000);
            if (pending.Airframes.Count == 0)
                state.PendingFlights.Remove(pending);
            return true;
        }

        // (0.26, auto-resolve step 5: the campaign contact a raid was launched on counts as a track from the first
        // band if it is fresh, under about 1 hour old; an older one gives only an area to search) Each unit of a group a raid of the
        // battle was sent at, whose side holds a contact on that group seen within FreshTrackHours (none with the fog off: all known), is
        // BattleUnit.Tracked: WeaponExchange's detection step has the raid's side see it in the first band fought. A raid: an AI flight
        // on a strike (AirMissionTask Strike at the group), a flight of the player's whose mission is at a group (GroupMission.TargetId),
        // an AI field sortie against ships (the group of the ship it heads for, BattleUnit.RaidTargetId; that group only).
        // ((Rework A) 10 min, an hour before: the raids' targets are ships, which sail 6x on the map, Movement.ShipMapFactor.)
        public const double FreshTrackHours = 1 / Movement.ShipMapFactor;

        // ((Rework P1: the auto-resolve, which has no battle AI, must not hand the enemy the truth) Its side's units' contacts, the sweep's,
        // never its plan's truth (Intel/Knowledge).
        private void MarkTracks(BattlePlan plan)
        {
            // ((1.0.1, game master takeover, package 4, row 58) A raid of a side whose units sweep thin (Knowledge.Thin) tracks a surface target of
            // his as it is; a submarine group only while its units hold it.)
            bool Fresh(string sideId, int groupId) => !_state.Definition.fogOfWar
                || Knowledge.Thin(_state, sideId) && !IsSubmarineGroup(_state.Mover(groupId))
                || _state.IntelOf(sideId).Contacts.TryGetValue(groupId, out Contact c) && (_state.Now - c.LastSeen).TotalHours < FreshTrackHours;
            IEnumerable<int> Targets(BattleUnit raider)
            {
                // ((Rework F2) The player's commanders' raids too: CommandTree.Memory.)
                if (raider.Flight != null && TaskMemory(raider.SideId) is AI.SideAiState ai)
                    foreach (AI.AirMissionTask task in ai.Tasks.OfType<AI.AirMissionTask>().Where(t => t.Mission == AI.AirMission.Strike && t.MoverId == raider.Flight.Id && t.TargetId != 0))
                        yield return task.TargetId;
                if (raider.Flight?.Mission is GroupMission mission && mission.TargetId != 0)
                    yield return mission.TargetId;
                if (raider.FieldSortie && raider.RaidTargetId != 0)
                    yield return raider.RaidTargetId;
            }
            foreach (BattleUnit raider in plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft).ToList())
                foreach (int target in Targets(raider).Distinct().Where(t => Fresh(raider.SideId, t)).ToList())
                    foreach (BattleUnit unit in plan.Units.Where(u => u.SideId != raider.SideId && GroupOf(u) == target))
                        unit.Tracked = true;
        }

        // (0.24.3: enemy carriers search only) An enemy carrier searches for us when its side holds no contact on our groups
        // in the battle (fog of war, none of them seen within SideIntel.FreshHours): a pair from its air wing (CarrierSearch.Pick;
        // none when its wing has no fixed-wing aircraft able, or no lines to cut it from) written airborne at the carrier, flying to
        // where its side believes we are, the freshest contact it holds on one of our groups, else the nearest one's start off by
        // the usual estimate (EstimateOf), and back. With a contact held, or the fog off, nothing is handed over and nothing sent:
        // its deck AI works from what its side has found.
        private void AddCarrierSearches(BattlePlan plan)
        {
            Engagement engagement = plan.Engagement;
            List<BattleUnit> carriers = plan.Units.Where(u => u.SideId == engagement.EnemySideId && u.Kind == BattleUnitKind.Ship && u.Hull != null
                                                              && _catalog.Ship(u.UnitIni) is ShipSpec spec && CarrierWings.Tracked(spec, u.Hull)).ToList();
            if (carriers.Count == 0 || !_state.Definition.fogOfWar)
                return;
            var ours = plan.Units.Where(u => u.SideId == engagement.PlayerSideId && (u.TaskForce != null || u.Flight != null))
                .GroupBy(u => u.TaskForce?.Id ?? u.Flight.Id).Select(g => (Id: g.Key, Start: g.OrderBy(u => u.ShipIndex).First().Position)).ToList();
            SideIntel intel = _state.IntelOf(engagement.EnemySideId);
            if (ours.Count == 0)
                return;
            // (0.24.3: a carrier whose side held us at the start never searched once it lost us) Held: no pair
            // written, the plan kept (WingSearch.Written false) for the battle to send one once the contact is lost.
            // ((1.0.1, game master takeover, package 4, row 58) A side whose units sweep thin (Knowledge.Thin) holds us unless every group of ours
            // there is a submarine group it does not hold (a flight or a surface group is known as it is).)
            bool thin = Knowledge.Thin(_state, engagement.EnemySideId);
            bool held = ours.Any(o => intel.Sees(o.Id, _state.Now) || thin && !IsSubmarineGroup(_state.Mover(o.Id)));
            Contact freshest = ours.Select(o => intel.Contacts.TryGetValue(o.Id, out Contact c) ? c : null).Where(c => c != null).OrderByDescending(c => c.LastSeen).FirstOrDefault();
            for (int i = 0; i < carriers.Count; i++)
            {
                BattleUnit carrier = carriers[i];
                ShipSpec ship = _catalog.Ship(carrier.UnitIni);
                if (!(CarrierSearch.Pick(_catalog, ship, carrier.Hull) is var (type, loadout, count)) || CarrierWings.Lines(ship, carrier.Hull, whole: true) == null)
                    continue;
                AircraftSpec aircraft = _catalog.Aircraft(type);
                double range = aircraft.RangeNm(aircraft.Loadout(loadout));
                // ((Package L2, the second test: a mild cheat) With no contact ever held on us, toward the enemy's bases and sea lanes (campaign
                // data: CarrierSearch.BelievedWithoutIntel), never our true start with noise round it.)
                GeoPoint believed = freshest != null ? freshest.Position
                    : CarrierSearch.BelievedWithoutIntel(_state, engagement.PlayerSideId, carrier.Position, range * CarrierSearch.OutFraction, engagement.Point).At;
                List<GeoPoint> way = CarrierSearch.Way(carrier.Position, believed, range);
                // ((Package L2) Its best searchers radar helicopters (a Kiev's Ka-25Ts rather than its radarless Yak-38s): none written airborne
                // (a mission's helicopters are sections of their own), they launch from its deck as the battle begins (the air commander's
                // search, AirCommander.Scout; the classic battle's next pair, BattleSession.CarrierAir).)
                bool deckFirst = aircraft.Helicopter && !held;
                plan.Searches.Add(new WingSearch
                {
                    CarrierTag = carrier.Tag, SideId = carrier.SideId, Nation = carrier.Nation, UnitIni = type, Loadout = loadout, Count = held || deckFirst ? 0 : count,
                    GroupName = $"{carrier.Hull.Name} search", Position = carrier.Position, HeadingDeg = GeoPoint.BearingDeg(carrier.Position, way[0]),
                    AltitudeFt = aircraft.Helicopter ? CarrierSearch.HeloAltitudeFt : CarrierSearch.AltitudeFt, Way = way,
                    Believed = believed,
                    Written = !held && !deckFirst,
                });
                plan.AiNotes.Add(deckFirst
                    ? $"{carrier.Hull.Name} (carrier, no contact on us) searches with its {type} radar helicopters from its deck once the battle begins, towards {GeoPoint.BearingDeg(carrier.Position, way[0]):0} deg"
                    : held
                    ? $"{carrier.Hull.Name} (carrier, its side holds us) writes no search pair; one goes out once it loses us, more every {CarrierSearch.EveryMinutes:0} min while it holds none"
                    : $"{carrier.Hull.Name} (carrier, no contact on us) sends a search pair of {count} {type} ({loadout}) towards {GeoPoint.BearingDeg(carrier.Position, way[0]):0} deg, {GeoPoint.DistanceNm(carrier.Position, way[0]):0} nm out; more every {CarrierSearch.EveryMinutes:0} min while it holds none");
            }
        }

        // (0.25) Its squadron (Variant) its nation's when the type's Default is another nation's: an RoC F-5E flies the RoC's livery
        // (AircraftSpec.SquadronOf; MissionWriter's SquadronReference); null, the Default, for any other (Pacific 1985's, as before).
        private BattleUnit Aircraft(string tag, string sideId, string nation, string unit, string loadout, string group, int groupId,
            GeoPoint position, double heading, double altitude, Squadron squadron, Airframe airframe, Flight flight) => new BattleUnit
        {
            Tag = tag,
            SideId = sideId,
            Nation = nation,
            UnitIni = unit,
            Variant = _catalog.Aircraft(unit)?.SquadronOf(nation),
            Kind = BattleUnitKind.Aircraft,
            Position = position,
            HeadingDeg = heading,
            AltitudeFt = altitude,
            LoadoutName = loadout,
            GroupName = group,
            GroupId = groupId,
            Squadron = squadron,
            Airframe = airframe,
            Flight = flight,
        };

        // Along its course, else towards the contact.
        private static double Heading(Mover mover, GeoPoint contact)
        {
            GeoPoint toward = mover.Route.Count > 0 ? mover.Route[0].Point : contact;
            return GeoPoint.DistanceNm(mover.Position, toward) < 0.1 ? 0 : GeoPoint.BearingDeg(mover.Position, toward);
        }

        // (0.24.3: spotter required; the spotter keeps contact, orbiting outside the target's SAM reach, never loitering over
        // it) The racetrack a spotter flies round its group in a battle: a SpotterLegNm box centred SpotterOffNm out from where the
        // group starts, towards where the spotter starts, round and round (BattleUnit.Loop, written with the game's "Loop"). Its
        // nearest corner is still SpotterOffNm - SpotterLegNm from the group, beyond most ships' SAMs.
        public const double SpotterLegNm = 8;

        // A spotter's orbit in this plan (round where the group it shadows starts); null for any other flight or group, or when its group
        // isn't in the battle.
        private List<GeoPoint> SpotterOrbitOf(BattlePlan plan, Mover mover, GeoPoint start)
        {
            if (!(mover is Flight) || !(AiMissionOf(mover) is AI.AirMissionTask { Mission: AI.AirMission.Spot } task))
                return null;
            GeoPoint? held = plan.Units.Where(u => u.SideId != mover.SideId && u.Kind != BattleUnitKind.Land && (u.TaskForce?.Id ?? u.Flight?.Id ?? 0) == task.TargetId)
                .Select(u => (GeoPoint?)u.Position).FirstOrDefault();
            return held == null ? null : SpotterOrbit(held.Value, start);
        }

        internal static List<GeoPoint> SpotterOrbit(GeoPoint group, GeoPoint from)
        {
            double bearing = GeoPoint.DistanceNm(group, from) < 1 ? 0 : GeoPoint.BearingDeg(group, from);
            GeoPoint centre = GeoPoint.Offset(group, bearing, AI.Commander.SpotterOffNm);
            // A corner on the spotter's side first: it flies in to it and goes round.
            return Enumerable.Range(0, 4).Select(i => GeoPoint.Offset(centre, bearing + 45 + 90 * i, SpotterLegNm * Math.Sqrt(2))).ToList();
        }

        // An enemy group carries on with its campaign mission in the battle (the AI's task for it), from `start`:
        // - sent after one of our groups (an interception, a raid, an air strike): at where that group starts, the
        //   aircraft on an anti-ship mission (the game's battle AI goes after ships first);
        // - a combat air patrol: over its patrol point, on an anti-air mission (at our nearest aircraft if any are in
        //   the battle);
        // - (0.23, the AI package: aircraft MissionType follows the mission, AntiAir, AntiShip, AntiGround)
        //   other fighters on an anti-air mission too (the game's battle AI then goes after aircraft only: AI.GetPossibleTargetsList):
        //   an interception at where the flight it chases starts (our nearest aircraft if that one isn't in the battle), an escort
        //   at where its strike's target starts (a base strike's at its Point: the base, or a stand-off strike's launch point), a
        //   cover over where its own group starts (where the group is, if it isn't in the battle: Plan places covers last); a
        //   strike on a base at that base, on an anti-ground one (land units only: its field, its defences), (0.23: aircraft
        //   striking a base strike from a distance at which they can release their weapons) one with only stand-off
        //   missiles at its launch point from where it starts (BaseStrikes.LaunchPoint, as Missions.CarryFlight flies it on the
        //   map); a search with none (the game's AntiSub picks aircraft, not submarines), along its course;
        // - a landing: at the base it is landing at;
        // - else along its campaign course; a flight with none closes on our nearest group (aircraft hold no station), (0.23)
        //   one on an anti-air mission on the contact's point instead: never at a ship it won't fire at.
        // Ships' waypoints are on water (else as far along the line as there is water). Null: none (it holds). (0.23) A group of
        // ships gets its way on deep water instead once every unit is placed (BattleOrders.Plot): this only heads it as it starts.
        private (GeoPoint? Waypoint, string Mission) MissionOf(BattlePlan plan, Mover enemy, GeoPoint start)
        {
            AI.AiTask task = _state.AiSides.TryGetValue(enemy.SideId, out AI.SideAiState ai) ? ai.TaskOf(enemy.Id) : null;
            bool flight = enemy is Flight;
            List<BattleUnit> ours = plan.Units.Where(u => u.SideId != enemy.SideId && u.Kind != BattleUnitKind.Land).ToList();
            GeoPoint? StartOf(int moverId) => ours.Where(u => (u.TaskForce?.Id ?? u.Flight?.Id ?? 0) == moverId)
                .Select(u => (GeoPoint?)u.Position).FirstOrDefault();
            GeoPoint? Nearest(Func<BattleUnit, bool> which) => ours.Where(which).OrderBy(u => GeoPoint.DistanceNm(u.Position, start))
                .Select(u => (GeoPoint?)u.Position).FirstOrDefault();

            GeoPoint? at = null;
            string mission = null;
            switch (task)
            {
                case AI.InterceptTask intercept:
                    at = StartOf(intercept.TargetId);
                    break;
                case AI.AirMissionTask air when air.Mission == AI.AirMission.Strike:
                    at = StartOf(air.TargetId);
                    // ((Allied battle AI, package 2) Each air mission's type by the one mapping, the allies' flights' too: BattleOrders.MissionTypeOf.)
                    mission = BattleOrders.MissionTypeOf(air.Mission);
                    // (0.24.3: a raid for Convoy 7 passed Convoy 5 and, with its target not here, flew its
                    // absent target's way and circled) Its target not in the battle, it heads for the group of ours it met, where that
                    // group starts, as an anti-ship mission: it attacks what its own sensors find there (and a spotter's, if one holds it).
                    if (at == null && ours.Where(u => u.TaskForce != null && u.ShipIndex == 0).OrderBy(u => GeoPoint.DistanceNm(u.Position, start)).FirstOrDefault() is BattleUnit met)
                    {
                        at = met.Position;
                        plan.AiNotes.Add($"{enemy.Name} (raid for {MoverOf(air.TargetId)?.Name ?? "a group that is not here"}) heads for {met.GroupName}, the group it met, as an anti-ship mission");
                    }
                    // (0.24.3: the bombers were again too close to launch their weapons; flying at the
                    // group itself, they were inside their AS-4s' 100 nm before the game's AI held it on their plot) A stand-off raid stops
                    // StandOffMarginNm beyond its weapons' minimum range of the group, on the side it comes from, and waits there (the
                    // game's aircraft loiter at their last waypoint) for a track to fire on.
                    double standOff = StandOffNm(enemy);
                    if (at is GeoPoint aim && standOff > 0)
                    {
                        double bearingOut = GeoPoint.DistanceNm(aim, start) >= 0.1 ? GeoPoint.BearingDeg(aim, start) : 0;
                        at = GeoPoint.Offset(aim, bearingOut, standOff + StandOffMarginNm);
                        plan.AiNotes.Add($"{enemy.Name} (stand-off raid) waits {standOff + StandOffMarginNm:0} nm off its target, beyond its weapons' {standOff:0} nm minimum range");
                    }
                    break;
                // (0.24.3: spotter required; the spotter keeps contact, orbiting outside the target's SAM reach) A spotter
                // flies to its orbit round where its group starts (SpotterOrbit), with no mission of the game's (nothing to fire).
                case AI.AirMissionTask air when air.Mission == AI.AirMission.Spot:
                    at = SpotterOrbitOf(plan, enemy, start)?[0];
                    break;
                case AI.AirMissionTask air when air.Mission == AI.AirMission.Cap:
                    at = Nearest(u => u.Kind == BattleUnitKind.Aircraft) ?? air.Point;
                    mission = BattleOrders.MissionTypeOf(air.Mission);
                    break;
                case AI.AirMissionTask air when air.Mission == AI.AirMission.Intercept:
                    at = StartOf(air.TargetId) ?? Nearest(u => u.Kind == BattleUnitKind.Aircraft);
                    mission = BattleOrders.MissionTypeOf(air.Mission);
                    break;
                case AI.AirMissionTask air when air.Mission == AI.AirMission.Escort:
                    at = air.TargetId == 0 ? air.Point : StartOf(air.TargetId);
                    mission = BattleOrders.MissionTypeOf(air.Mission);
                    break;
                case AI.AirMissionTask air when air.Mission == AI.AirMission.Cover:
                    at = plan.Units.Where(u => u.SideId == enemy.SideId && u.TaskForce?.Id == air.TargetId && u.ShipIndex == 0).Select(u => (GeoPoint?)u.Position).FirstOrDefault()
                         ?? _state.TaskForces.FirstOrDefault(t => t.Id == air.TargetId && t.AtSea)?.Position;
                    mission = BattleOrders.MissionTypeOf(air.Mission);
                    break;
                case AI.AirMissionTask air when air.Mission == AI.AirMission.StrikeBase:
                    at = _state.Base(air.BaseId) is BaseDefinition struck ? _state.Position(struck) : air.Point;
                    if (enemy is Flight striker)
                    {
                        var (release, nearest) = BaseStrikes.ReleaseOf(striker.Weapons, _catalog);
                        at = BaseStrikes.LaunchPoint(at.Value, start, release, nearest);
                    }
                    mission = BattleOrders.MissionTypeOf(air.Mission);
                    break;
                // ((P6, C2) Its port, or a keyed landing's beach.)
                case AI.InvasionTask landing:
                    at = landing.Goal(_state);
                    break;
            }
            if (at == null && enemy.Route.Count > 0)
            {
                double along = Math.Min(flight ? AirWaypointNm * 2 : SurfaceWaypointNm * 2, GeoPoint.DistanceNm(enemy.Position, enemy.Route[enemy.Route.Count - 1].Point));
                if (along > 1)
                    at = GeoPoint.Offset(start, GeoPoint.BearingDeg(enemy.Position, enemy.Route[0].Point), along);
            }
            if (at == null && flight)
                at = mission == "AntiAir" ? plan.Engagement.Point : Nearest(u => true);
            if (at == null || flight)
                return (at, mission);
            // Ships: on water, as far along the line as it goes.
            double nm = GeoPoint.DistanceNm(start, at.Value), bearing = nm < 0.1 ? 0 : GeoPoint.BearingDeg(start, at.Value);
            for (double d = nm; d > 1; d -= Math.Max(1, nm / 20))
            {
                GeoPoint p = GeoPoint.Offset(start, bearing, d);
                if (_nav.IsNavigable(p))
                    return (p, mission);
            }
            return (null, mission);
        }

        // --- Result -----------------------------------------------------------------------------------

        // After the battle (`hours` long): the destroyed units (by tag) leave the campaign, aircraft from
        // airfields land back into maintenance, flights have burnt fuel. The campaign clock stays where it was when the
        // battle began (0.22: time doesn't change on the campaign map during or after a battle; it had jumped by the
        // battle's hours before, the rest of the world frozen, so landings' holds and orders' deadlines ran out at once):
        // `hours` is kept on the report, as information. `fired` holds
        // the rounds each surviving unit fired (by tag, by ammunition), as read from the battle: ships and
        // flights have that much less aboard, airfields have spent what their aircraft fired, and aircraft lost
        // take their weapons down with them. Both sides score the battle (Scoring); `autoResolved` marks a battle
        // settled by AutoResolve rather than fought.
        // Ships hit but afloat keep their damage (`damage`: what they have taken in all, by tag, 0-1; a ship not in it is as
        // it was): slower from now on (Logistics.SpeedOf), until repaired in port. Each side is told of its damaged ships.
        // (0.25, Battle AI overhaul, package I: ships that survive battles gain experience, kept in the campaign) Each
        // hull of either side the battle deployed (its ships and submarines; played or auto-resolved alike) and that came out of it afloat
        // has fought one more (Hull.Battles; CrewSkills: a step up at 3, another at 8). "Fought" is "was in the deployment": a battle's
        // ships are those within its reach of the contact (Plan), so every one of them was in the fight's waters; a hull counted once a
        // battle whatever its tags.
        // ((Audit M16) Not a ship of a linked carrier group out of an auto-resolved exchange, far off, ship by ship as the exchange leaves them
        // out: FarLinked.)
        private static void Veterans(BattlePlan plan, ICollection<string> destroyed, bool autoResolved)
        {
            Engagement linked = autoResolved && plan.Engagement?.Linked.Count > 0 ? plan.Engagement : null;
            foreach (Hull hull in plan.Units.Where(u => u.Hull != null && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine) && !destroyed.Contains(u.Tag)
                                                        && !(linked != null && FarLinked(linked, u)))
                         .Select(u => u.Hull).Distinct())
                hull.Battles++;
        }

        private void ApplyDamage(BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, double> damage)
        {
            if (damage == null)
                return;
            var told = new Dictionary<string, List<string>>();
            foreach (BattleUnit unit in plan.Units.Where(u => u.Hull != null && !destroyed.Contains(u.Tag) && damage.ContainsKey(u.Tag)))
            {
                double now = Math.Max(0, Math.Min(0.99, damage[unit.Tag]));
                if (now > unit.Hull.Damage + 0.005)
                {
                    if (!told.TryGetValue(unit.SideId, out List<string> names))
                        told[unit.SideId] = names = new List<string>();
                    names.Add($"{unit.Hull.Name} ({now:P0})");
                }
                unit.Hull.Damage = now;
            }
            foreach (TaskForce taskForce in plan.Units.Where(u => u.TaskForce != null).Select(u => u.TaskForce).Distinct())
                taskForce.SpeedKnots = Logistics.SpeedOf(taskForce, _catalog);
            foreach (var side in told)
                _state.Tell(side.Key, $"Damaged in the battle: {string.Join(", ", side.Value)}. Slower until repaired in port (faster at a naval base).",
                    MessageKind.Battle, MessageLevel.Notice, plan.Engagement.Point);
        }

        // (0.22: aircraft lost from carriers stay lost, ordnance drawn from the carrier's magazine) `airWingLost`: carriers'
        // aircraft lost (auto-resolve's, AutoResolve.Outcome.AirWingLost; a played battle's, BattleSession), taken off the
        // surviving carriers' wings (CarrierWings.Lose) and scored (Scoring.CountAirWingLosses: those of a kept wing, not a
        // destroyer's helicopter, which comes back whole); `wingUsed`: what their magazines gave, by carrier tag (CarrierWings.Draw).
        // (The fuel synced, aircraft sent home at bingo) `flights`: what a played battle read of each campaign
        // aircraft (by tag; 0.23, the audit's B1b: one record each, FlightExit, in place of 0.22's fuel shares and bingo set): its
        // flight carries the least of its aircraft's fuel shares on; one going home (Reason: at bingo, B1a ordered home) isn't
        // lost, its flight sent home for that reason, the way it already flew home in the battle counted (FlownHome); one that ran
        // dry is named so on the report (FuelOut). (0.23: battle positions kept) `ended`: where each unit ended a played
        // battle, as read (in the campaign's longitudes; null: none read, an auto-resolved one): the groups go on from there
        // (KeepPositions). (0.23, airbases in battles) A played battle's fields (PlaceFields): aircraft aboard one or a ship
        // as it ended (FlightExit.LandedOn) land there in the campaign, those aboard one destroyed lost with it (LostAboard,
        // ApplyLosses); `damage` holds a field's share of its damage points taken too, and `fieldUsed` what each field gave the
        // aircraft it launched (ApplyFields); (0.23: the maintenance done on leaving the battle) `airWingLost` holds a field's
        // parked aircraft lost too, by its tag (ApplyFields, BattleFields.SettleParked; ApplyWings finds no carrier of that tag).
        // (0.23) `sighted`: the enemy units our side held a live track on in a
        // battle played (BattleExit.Readback.Sighted): the report names them as seen, and they become contacts after it
        // (Detection.BattleSightings).
        // (0.25, Batch 10) Our losses the battle brings about outside it (aircraft run dry after it, flights aloft
        // with a carrier sunk in it) go in the campaign's log named after it, after its own lines (CampaignLogs.Begin, End), whatever
        // becomes of the rest.
        // (0.26, auto-resolve step 4) `log`: an auto-resolved battle's event log (AutoResolve.Outcome.Log; a battle left early, its weapons in
        // flight and the rest fought on, BattleExit.Result.Log), kept with its report (BattleReport.Log, BattleLogs.Store: salvo by salvo,
        // under the fog as the report's columns are) and told at the end of the battle's line in the feed (BattleLogs.FeedLine); `played`: a battle left early,
        // the part played before it (its hours and losses as the debrief read them), told first.
        public void Apply(BattlePlan plan, ICollection<string> destroyed, double hours, IReadOnlyDictionary<string, Dictionary<string, int>> fired = null, bool autoResolved = false,
                          IReadOnlyDictionary<string, double> damage = null, IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> airWingLost = null,
                          IReadOnlyDictionary<string, WingDraw> wingUsed = null, IReadOnlyDictionary<string, FlightExit> flights = null,
                          IReadOnlyDictionary<string, GeoPoint> ended = null, IReadOnlyDictionary<string, FieldUse> fieldUsed = null,
                          IReadOnlyDictionary<string, bool> sighted = null, ICollection<string> sentHome = null, IReadOnlyDictionary<int, string> turnedBack = null,
                          ExchangeLog log = null, BattleExit.Played played = null)
        {
            CampaignLogs.Begin(_state, LogName(plan.Engagement, autoResolved), plan.Engagement?.Id ?? 0);
            try
            {
                Applying?.Invoke(plan, fired);
                ApplyResult(plan, destroyed, hours, fired, autoResolved, damage, airWingLost, wingUsed, flights, ended, fieldUsed, sighted, sentHome, log, played, turnedBack);
                TurnBack(plan, turnedBack);
            }
            finally
            {
                CampaignLogs.End(_state);
            }
        }

        // ((0.25, Battle AI package L2) The landings the battle AI turned home for good in the battle (by group id, why:
        // BattleExit.Readback.TurnedBack): their InvasionTask told (TurnedBackInBattle), which gives the beach up at its next step as a landing
        // does at the beach.)
        internal void TurnBack(BattlePlan plan, IReadOnlyDictionary<int, string> turnedBack)
        {
            // ((Rework P6, B3) Not a game master's keyed landing in its battle ashore: the fight ashore decides it, Invasions.AshoreFought.)
            int ashoreLanding = AshoreLandingId(plan.Engagement);
            foreach (var (groupId, why) in turnedBack ?? new Dictionary<int, string>())
                if (plan.Units.FirstOrDefault(u => u.GroupId == groupId && u.TaskForce != null)?.TaskForce is TaskForce landing && landing.Id != ashoreLanding
                    && _state.AiSides.TryGetValue(landing.SideId, out AI.SideAiState ai) && ai.TaskOf(landing.Id) is AI.InvasionTask invasion)
                    invasion.TurnedBackInBattle = why;
        }

        private void ApplyResult(BattlePlan plan, ICollection<string> destroyed, double hours, IReadOnlyDictionary<string, Dictionary<string, int>> fired, bool autoResolved,
                                 IReadOnlyDictionary<string, double> damage, IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> airWingLost,
                                 IReadOnlyDictionary<string, WingDraw> wingUsed, IReadOnlyDictionary<string, FlightExit> flights,
                                 IReadOnlyDictionary<string, GeoPoint> ended, IReadOnlyDictionary<string, FieldUse> fieldUsed,
                                 IReadOnlyDictionary<string, bool> sighted, ICollection<string> sentHome, ExchangeLog log = null, BattleExit.Played played = null,
                                 IReadOnlyDictionary<int, string> turnedBack = null)
        {
            Engagement engagement = plan.Engagement;
            fired = fired ?? new Dictionary<string, Dictionary<string, int>>();
            hours = Math.Max(0, hours);
            destroyed = LostAboard(plan, destroyed, flights, damage);
            // (A Hawk battery whole or not at all, before anything counts it.)
            if (Invasions != null)
                destroyed = Invasions.WholeBatteries(plan, destroyed);
            // ((Rework I4, round I-4: "auto-resolve plays the same rules: the naval exchange, then a ground exchange of the same units") A battle
            // ashore at a port: the land units both sides still have ashore fight it out (Invasions.FightAshore), auto-resolved or played and left
            // with both still standing, before anything is applied, so that the report, the scores and the losses count it. Never fails the
            // battle: logged, its result as it came.)
            if (Invasions != null && engagement.Landing?.Ashore == true)
            {
                try
                {
                    destroyed = Invasions.FightAshore(plan, destroyed, fired, ended);
                }
                catch (Exception e)
                {
                    CampaignLogs.Failed?.Invoke($"The ground exchange ashore not fought: {e}");
                }
            }
            List<BattleUnit> lost = plan.Units.Where(u => destroyed.Contains(u.Tag)).ToList();
            List<Mover> ourFought = Movers(plan, engagement.PlayerSideId).ToList(), theirFought = Movers(plan, engagement.EnemySideId).ToList();
            var ourShipsFired = new Dictionary<string, int>();
            // What can fail is looked up before anything changes (0.22: a result that failed half way was left half applied).
            Dictionary<BattleUnit, LoadoutSpec> loadouts = plan.Units.Where(u => u.Airframe != null)
                .ToDictionary(u => u, u => _catalog.Aircraft(u.UnitIni).Loadout(u.Flight?.LoadoutName ?? u.LoadoutName));
            bool applied = false;
            // (The carriers' aircraft lost that came off a kept wing: those are scored.)
            var wingLost = new List<(string SideId, string CarrierTag, string UnitIni)>();
            // ((0.23) And the fields' parked aircraft lost: ApplyFields.)
            var parkedLost = new List<(string SideId, string UnitIni, string Field)>();
            var fuelLost = new Dictionary<string, int>();
            var afterBattle = new List<string>();
            var shipboard = new List<(Flight Flight, BattleUnit Ship)>();
            try
            {
                ApplyLosses(plan, destroyed, hours, fired, damage, loadouts, ourShipsFired, fuelLost, flights, afterBattle, shipboard);
                Veterans(plan, destroyed, autoResolved);
                KeepPositions(plan, destroyed, ended, sentHome);
                // (0.23) A flight all aboard ships of its side as the battle ended: refuelled there, it flies home from where the ship is now.
                foreach (var (flight, ship) in shipboard.Where(s => _state.Flights.Contains(s.Flight)))
                {
                    flight.Position = ship.TaskForce?.Position ?? flight.Position;
                    flight.FuelNm = flight.MaxFuelNm;
                    _air.ReturnToBase(flight, BattleFields.AboardReason(ship.Hull.Name));
                }
                RaidsHome(plan, destroyed, fired);
                ApplyFields(plan, destroyed, damage, fieldUsed, flights, afterBattle, airWingLost, parkedLost);
                // (0.25, the same for carriers) Her flights ready on her deck first: those launched back aboard, so that her
                // losses come off a deck that has them, their load netted against her magazine's draw.
                ApplyWings(plan, destroyed, airWingLost, SettleDecks(plan, destroyed, wingUsed), wingLost);
                RestFields(plan);
                applied = true;
            }
            finally
            {
                // Even when that failed part way: those who fought don't meet again at once, and the contact is over; the
                // player is told (0.22: no report, no word, the contact just gone). The error goes on to the caller, which
                // logs it (the battle's exit, the simulation's guard, the auto-resolve window).
                if (!applied)
                {
                    // (The groups that sortied for a landing's approach go back in all the same: Invasions.SendBack.)
                    Invasions?.SendBack(engagement.Landing);
                    _state.Tell(engagement.PlayerSideId, $"The results of the battle {Where(engagement.Point)} could not be fully applied; see the log.",
                        MessageKind.Battle, MessageLevel.Alert, engagement.Point);
                }
                Disengage(ourFought, theirFought);
                // ((Audit M04) And their tasks look at port at their next step, not up to AiTask.PortCheckMinutes later: hit, fired
                // out or burnt dry in it.)
                PortCheckNow(ourFought);
                PortCheckNow(theirFought);
                // Our groups near it that stayed out of it (within contact range, a ringed contact's ring: NearNm, and WithdrawBeyondNm of a survivor) don't run
                // into the survivors straight after (a chain of contacts), unless they close in; (0.23) for AfterBattleHours, and
                // either closing on the other ends it, as for those who fought.
                DateTime quietUntil = _state.Now.AddHours(AfterBattleHours);
                foreach (Mover our in InReach(engagement, engagement.PlayerSideId).Where(m => !ourFought.Contains(m)))
                    foreach (Mover enemy in theirFought.Where(e => _state.Mover(e.Id) != null && !(e is Flight)
                                                                  && GeoPoint.DistanceNm(our.Position, e.Position) <= NearNm(engagement, our, e) + WithdrawBeyondNm))
                    {
                        Disengagement quiet = Quiet(our, enemy, quietUntil);
                        quiet.ApartNm = ApartNm(our, enemy);
                        _state.Disengaged.Add(quiet);
                    }
                _state.PendingEngagement = null;
            }

            // (0.23: "ours no losses" had been told right after the player's jets ran out of fuel after the battle) Those lost to fuel after it
            // counted, and said so: "0 ships and 8 aircraft lost (out of fuel after the battle)". (0.25, audit F62) Land units ashore
            // (batteries, SAM sites, troops) counted apart, as the report and BattleExit.Losses do: "0 ships, 6 land units and 0
            // aircraft lost"; they read as ships before.
            string Losses(string sideId)
            {
                int ships = lost.Count(u => u.SideId == sideId && u.Kind != BattleUnitKind.Aircraft && u.Kind != BattleUnitKind.Field && u.Kind != BattleUnitKind.Land);
                int land = lost.Count(u => u.SideId == sideId && u.Kind == BattleUnitKind.Land && !u.Part);
                int dry = fuelLost.TryGetValue(sideId, out int n) ? n : 0;
                int aircraft = lost.Count(u => u.SideId == sideId && u.Kind == BattleUnitKind.Aircraft) + wingLost.Count(l => l.SideId == sideId)
                               + parkedLost.Count(l => l.SideId == sideId) + dry;
                string fuel = dry == 0 ? "" : dry == aircraft ? " (out of fuel after the battle)" : $" ({dry} of them out of fuel after the battle)";
                string ashore = land == 0 ? " and" : $", {land} land unit{(land == 1 ? "" : "s")} and";
                return ships + land + aircraft == 0 ? "no losses" : $"{ships} ship{(ships == 1 ? "" : "s")}{ashore} {aircraft} aircraft lost{fuel}";
            }
            // (0.26, auto-resolve step 4: one line per battle) An auto-resolved battle's line ends with
            // how its exchange went (BattleLogs.FeedLine: counts only, nothing named, so the fog needs no say in it).
            string salvos = null;
            if (log != null)
            {
                try
                {
                    salvos = BattleLogs.FeedLine(BattleLogs.Store(log, plan, _catalog, null), engagement.PlayerSideId);
                }
                catch (Exception e)
                {
                    CampaignLogs.Failed?.Invoke($"The battle's salvo line not told: {e}");
                }
            }
            _state.Tell(engagement.PlayerSideId, $"Battle {Where(engagement.Point)}: ours {Losses(engagement.PlayerSideId)}, enemy {Losses(engagement.EnemySideId)}."
                                                 + (salvos != null ? $" {salvos}" : ""), MessageKind.Battle, MessageLevel.Notice, engagement.Point).Reports(engagement.Id);
            CarriersLost(engagement, lost);
            List<string> weapons = ourShipsFired
                .Where(f => _catalog.AmmoCategory(f.Key) != AmmoCategory.Gun)
                .OrderByDescending(f => f.Value).Take(5)
                .Select(f => $"{f.Value} {_catalog.AmmoName(f.Key)}").ToList();
            if (weapons.Count > 0)
                _state.Tell(engagement.PlayerSideId, $"Our ships fired {string.Join(", ", weapons)}.", MessageKind.Battle, MessageLevel.Routine, engagement.Point);

            // Points and renown for both sides (Scoring); the report waits for the player on the campaign map.
            var (valueShare, renownShare) = Rewards(plan, destroyed);
            // (0.23, the audit's B1b) Aircraft that ran dry in it named so ("out of fuel, ditched"), not as if shot down.
            var fuelOut = new HashSet<string>(flights?.Where(f => f.Value?.FuelOut == true && destroyed.Contains(f.Key)).Select(f => f.Key) ?? Enumerable.Empty<string>());
            // (0.23) Under the fog of war, the enemy as we saw it; in the battle too.
            // ((0.23) A group held as a contact listed as it reads: a submarine group seen surfaced, a surface one.)
            SideIntel intel = _state.IntelOf(engagement.PlayerSideId);
            Func<BattleUnit, Scoring.Sight> sight = Scoring.SightOf(_state, plan, destroyed, sighted);
            BattleReport report = Scoring.Report(plan, destroyed, hours, _catalog, Where(engagement.Point), autoResolved, valueShare, renownShare,
                                                 Scoring.CountAirWingLosses ? wingLost.Select(l => (l.SideId, l.UnitIni)).ToList() : null, fuelOut, sight,
                                                 id => intel.Contacts.TryGetValue(id, out Contact held) ? held.Kind : (ContactKind?)null, parkedLost,
                                                 // ((Rework Q3.2) A wing's aircraft lost under their carrier's flag, a field's under its base's.)
                                                 wingLost.Select(l => plan.Units.FirstOrDefault(u => u.Tag == l.CarrierTag)?.Nation).ToList(),
                                                 (side, field) => _state.Definition.bases.FirstOrDefault(b => b.name == field) is BaseDefinition b ? _state.NationOf(side, b.nation) : null);
            // (0.23: diverted flights "nowhere to be found", aircraft lost with no reason given) What became of our flights,
            // and the enemy's aircraft lost to fuel after it, as the battle's line counts them.
            report.AfterBattle.AddRange(afterBattle);
            if (fuelLost.TryGetValue(engagement.EnemySideId, out int theirsDry) && theirsDry > 0)
                report.AfterBattle.Add($"The enemy lost {theirsDry} aircraft to fuel after the battle.");
            // (0.26, auto-resolve step 4) The battle salvo by salvo, with the same fog as the report's columns (`sight`); a battle left
            // early, the part played first. A report must never fail for it: without, "No report for this battle".
            if (log != null)
            {
                try
                {
                    report.Log = BattleLogs.Store(log, plan, _catalog, sight, played != null, played?.Hours ?? 0, played?.Lost, played?.WingLost);
                }
                catch (Exception e)
                {
                    CampaignLogs.Failed?.Invoke($"The battle's salvo report not kept: {e}");
                }
            }
            foreach (SideResult side in report.Sides.Values)
            {
                // ((Career's points are his command's) Another commander's battle pays him nothing, and its report says so.
                // ((1.0.1, game master takeover, package 6, row 49) Nor a side the game master owns: Economy.Pays.)
                if (!Career.Earns(_state, side.SideId, plan) || !Economy.Pays(_state, side.SideId))
                    side.Points = 0;
                _state.Points[side.SideId] = _state.PointsOf(side.SideId) + side.Points;
                _state.Renown[side.SideId] = _state.RenownOf(side.SideId) + side.Renown;
            }
            Keep(_state, report);
            // (0.24.1, F4) The campaign recap: what it destroyed and cost, the weapons our units fired, who gets the kills (Sim/Recaps).
            // (0.25, Batch 10) And the campaign's log unit by unit (Sim/CampaignLogs), the battle named as its kind is.
            Recaps.Count(_state, _catalog, plan, destroyed, Scoring.CountAirWingLosses ? wingLost : null, parkedLost, sight, fired,
                         happened: LogName(engagement, autoResolved), place: Where(engagement.Point), fuelOut: fuelOut);
            // ((Rework G) In Career renown is kept but never told.)
            _state.Tell(engagement.PlayerSideId, Career.On(_state) ? $"{report.Outcome}: +{report.Player.Points} points." : $"{report.Outcome}: +{report.Player.Points} points, +{report.Player.Renown} renown.",
                        MessageKind.Battle, MessageLevel.Notice, engagement.Point)
                  .Reports(engagement.Id);
            // (0.23) What our side saw in it, on the map: after the report (which names what was seen unit by unit),
            // where the groups are now. ((0.26, 10d F) Where they ended the battle, before any retreat: a group put up to
            // RetreatMostNm off was never seen there.)
            Sight.BattleSightings(plan, destroyed, sighted);
            // ((Rework P3) The game master's side's record of it: its last battle, Back's quiet where it lost, its losses, his
            // heavy losses (AI/Rhythm).)
            if (applied)
                AI.Rhythm.AfterBattle(_state, _catalog, engagement.EnemySideId, engagement.Point, plan, destroyed, report.Player?.Victory == true);
            // ((Rework P9, B3) Where his side fought, for the allied deliveries: no port where a battle was just fought (AI/AlliedWar).)
            if (applied)
                AI.AlliedWar.Fought(_state, engagement.Point);
            // ((0.26, 10d F: a defeated unit retreats on the map, a bit like a Total War campaign map) After any
            // battle, played or auto-resolved: the side that lost and any group that broke off retreat at once (Retreat); before, only an
            // auto-resolved battle's loser or groups broken off sailed away (BreakOff, 0.23.1 to step 7).) (The jump
            // capped at 30 nm (a rout then sails into port, SailAway), the quiet firm; with InstantRetreat off, all sail away instead.)
            if (applied)
                Retreat(engagement, report, ourFought, theirFought, plan, log, destroyed, turnedBack, autoResolved);
            // ((Rework G11, CSAR) A carrier's aircraft lost, not units of the plan: for the crews an auto-resolved battle leaves in the water.)
            plan.WingLost.AddRange(wingLost);
            Fought?.Invoke(plan, destroyed);
        }

        // A carrier of ours lost: an alert, its air wing with it (0.22: the SITREP said "Preserve the
        // carriers", and only the battle report told it). In a battle, and (the same carrier-lost
        // alert) sunk in port by an air strike (BaseStrikes).
        public void CarriersLost(Engagement engagement, IEnumerable<BattleUnit> lost)
        {
            foreach (BattleUnit carrier in lost.Where(u => u.SideId == engagement.PlayerSideId && u.Hull != null && u.Kind != BattleUnitKind.Aircraft
                                                         && CarrierWings.Tracked(_catalog.Ship(u.UnitIni), u.Hull)))
            {
                // (0.24, carrier flights on the map) Her flights aloft are lost with her at once, in the same line.
                string aloft = _air.Deck?.LoseFlights(carrier.Hull);
                _state.Tell(engagement.PlayerSideId, $"{(carrier.TaskForce != null ? carrier.TaskForce.Name : "We")} {(carrier.TaskForce != null ? "has" : "have")} lost {carrier.Hull.Name}: her air wing is gone with her"
                                                     + (aloft != null ? $"; {aloft}." : "."),
                    MessageKind.Battle, MessageLevel.Alert, engagement.Point);
            }
        }

        // (0.22) An air strike on a base, settled without a battle (BaseStrikes): its losses through the same
        // bookkeeping as a battle's (Fought: the Admiralty's orders, troops lost at sea), once applied.
        public void Struck(BattlePlan plan, ICollection<string> destroyed) => Fought?.Invoke(plan, destroyed);

        // Battle reports kept in the state, the newest (the player sees each once, on the campaign map).
        public const int ReportsKept = 100;

        // A battle's or an air strike's report kept: the newest ReportsKept (0.22, a long campaign's save grew with every battle),
        // and counted in the war's figures (CampaignState.War), which keep them all.
        public static void Keep(CampaignState state, BattleReport report)
        {
            state.Reports.Add(report);
            state.War.Add(report);
            if (state.Reports.Count > ReportsKept)
                state.Reports.RemoveRange(0, state.Reports.Count - ReportsKept);
        }

        // What a battle's losses are worth (0.22, Scoring), and what the sides learn from them:
        // - each enemy convoy that lost merchants (diminished rewards for sinking hostile merchants): its merchants
        //   count Scoring.MerchantShare of their value, halved again for each convoy the same side hit within
        //   Scoring.ConvoyRewardHours before (CampaignState.ConvoysStruck); an AI side remembers the loss on that lane (AI
        //   warships start to escort convoys if losses mount: SideAiState.ConvoyLosses, Commander.EscortConvoys);
        // - aircraft of an AI standing fighter patrol shot down (renown halved for repeated kills at the same CAP station
        //   within 24 h): Scoring.CapRewardShare of the renown where it lost some within Scoring.CapRewardHours; the AI
        //   remembers the losses at that station (SideAiState.CapLosses: it keeps off it for a while, Commander.StandingPatrols).
        // - (the escort frigate counts at half value, as merchants do) an AI convoy's escort
        //   counts as its merchants do.
        // Also for an air strike's losses in port (BaseStrikes: convoys in port count as at sea).
        internal (Func<BattleUnit, double> Value, Func<BattleUnit, double> Renown) Rewards(BattlePlan plan, ICollection<string> destroyed)
        {
            var value = new Dictionary<string, double>();
            var renown = new Dictionary<string, double>();
            Engagement engagement = plan.Engagement;
            string Other(string side) => side == engagement.PlayerSideId ? engagement.EnemySideId : engagement.PlayerSideId;
            AI.SideAiState AiOf(string side) => _state.AiSides.TryGetValue(side, out AI.SideAiState ai) ? ai : null;
            bool Shared(BattleUnit u) => _catalog.Ship(u.UnitIni).Merchant || !_state.IsPlayerSide(u.SideId) && u.Hull != null && u.Hull.Id == u.TaskForce.Convoy.EscortId;
            // ((Rework N3: lane traffic costs the pool only, not the result) Not a lane's traffic drawn into the battle, Convoy.LaneKey: no
            // reward share, no ConvoysStruck, nothing in the AI's ConvoyLosses; its merchants are worth nothing to the result, Scoring.Report.)
            foreach (IGrouping<TaskForce, BattleUnit> convoy in plan.Units.Where(u => destroyed.Contains(u.Tag) && u.TaskForce?.Convoy != null && u.TaskForce.Convoy.LaneKey == null && Shared(u))
                         .GroupBy(u => u.TaskForce).OrderBy(g => g.Key.Id))
            {
                string by = Other(convoy.Key.SideId);
                if (!_state.ConvoysStruck.TryGetValue(by, out List<DateTime> struck))
                    _state.ConvoysStruck[by] = struck = new List<DateTime>();
                struck.RemoveAll(t => (_state.Now - t).TotalHours >= Scoring.ConvoyRewardHours);
                double share = Scoring.MerchantShare * Math.Pow(0.5, struck.Count);
                foreach (BattleUnit merchant in convoy)
                    value[merchant.Tag] = share;
                struck.Add(_state.Now);
                AiOf(convoy.Key.SideId)?.ConvoyLosses.Add(new AI.ConvoyLoss { Lane = AI.ConvoyLoss.LaneOf(convoy.Key.Convoy), When = _state.Now, At = engagement.Point });
            }
            foreach (var station in plan.Units.Where(u => destroyed.Contains(u.Tag) && u.Flight != null)
                         .Select(u => (Unit: u, Ai: AiOf(u.SideId)))
                         .Where(x => x.Ai?.TaskOf(x.Unit.Flight.Id) is AI.AirMissionTask { Mission: AI.AirMission.Cap, Standing: true })
                         .GroupBy(x => ((AI.AirMissionTask)x.Ai.TaskOf(x.Unit.Flight.Id)).Point))
            {
                AI.SideAiState ai = station.First().Ai;
                bool again = ai.CapLosses.Any(l => (_state.Now - l.When).TotalHours < Scoring.CapRewardHours && GeoPoint.DistanceNm(l.At, station.Key) <= AI.CapLoss.SameStationNm);
                foreach (var x in station)
                    renown[x.Unit.Tag] = again ? Scoring.CapRewardShare : 1;
                ai.CapLosses.Add(new AI.CapLoss { At = station.Key, When = _state.Now, Aircraft = station.Count() });
            }
            // (0.22) Its strikes on bases lost aircraft on the way, or to the SAM sites over it: it
            // keeps off that field a while (Commander.StrikeCostly; BaseStrikes.Strike puts its raiders shot down in the plan).
            foreach (var strike in plan.Units.Where(u => destroyed.Contains(u.Tag) && u.Flight != null)
                         .Select(u => (Unit: u, Ai: AiOf(u.SideId)))
                         .Where(x => x.Ai?.TaskOf(x.Unit.Flight.Id) is AI.AirMissionTask { Mission: AI.AirMission.StrikeBase } t && _state.Base(t.BaseId) != null)
                         .GroupBy(x => ((AI.AirMissionTask)x.Ai.TaskOf(x.Unit.Flight.Id)).BaseId))
                strike.First().Ai.StrikeLosses.Add(new AI.CapLoss { At = _state.Position(_state.Base(strike.Key)), When = _state.Now, Aircraft = strike.Count() });
            // ((Rework F2: stations pulled back 24-48 h after a loss, the AI rule) The player's base commanders' standing patrols and base
            // strikes lost aircraft: remembered in their memory alike (CommandTree.Memory: AI/BaseCommand keeps off that station or field a
            // while). Nothing else of the rewards changes for them.)
            if (_state.Command?.Memory is AI.SideAiState command)
            {
                var flown = plan.Units.Where(u => destroyed.Contains(u.Tag) && u.Flight != null && _state.IsPlayerSide(u.SideId))
                    .Select(u => (Unit: u, Task: command.TaskOf(u.Flight.Id) as AI.AirMissionTask)).Where(x => x.Task != null).ToList();
                foreach (var station in flown.Where(x => x.Task.Mission == AI.AirMission.Cap && x.Task.Standing).GroupBy(x => x.Task.Point))
                    command.CapLosses.Add(new AI.CapLoss { At = station.Key, When = _state.Now, Aircraft = station.Count() });
                foreach (var strike in flown.Where(x => x.Task.Mission == AI.AirMission.StrikeBase && _state.Base(x.Task.BaseId) != null).GroupBy(x => x.Task.BaseId))
                    command.StrikeLosses.Add(new AI.CapLoss { At = _state.Position(_state.Base(strike.Key)), When = _state.Now, Aircraft = strike.Count() });
            }
            return (u => value.TryGetValue(u.Tag, out double v) ? v : 1, u => renown.TryGetValue(u.Tag, out double r) ? r : 1);
        }

        // (0.22) The carriers' aircraft lost and what their magazines gave, on the wings of those still afloat (CarrierWings); the
        // losses that came off a kept wing into `scored`.
        private void ApplyWings(BattlePlan plan, ICollection<string> destroyed, IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> lost,
                                IReadOnlyDictionary<string, WingDraw> used, List<(string SideId, string CarrierTag, string UnitIni)> scored)
        {
            var carriers = plan.Units.Where(u => u.Hull != null && !destroyed.Contains(u.Tag)).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            var told = new Dictionary<string, List<string>>();
            foreach (var loss in lost ?? new List<(string, string, string)>())
            {
                if (!carriers.TryGetValue(loss.CarrierTag ?? "", out BattleUnit carrier) || CarrierWings.Lose(_catalog.Ship(carrier.UnitIni), carrier.Hull, loss.UnitIni) == 0)
                    continue;
                scored.Add((loss.SideId, loss.CarrierTag, loss.UnitIni));
            }
            foreach (var draw in used ?? new Dictionary<string, WingDraw>())
                if (carriers.TryGetValue(draw.Key, out BattleUnit carrier))
                    CarrierWings.Draw(_catalog.Ship(carrier.UnitIni), carrier.Hull, draw.Value);
            // ((1.0.1: helicopters always come back on every ship) Her helicopters lost here back aboard
            // (still scored as losses), as a destroyer's: only her fixed-wing losses stay, and only those are told below.)
            foreach (BattleUnit carrier in carriers.Values)
                CarrierWings.HelicoptersBack(_state, _catalog, _catalog.Ship(carrier.UnitIni), carrier.Hull);
            // Each side told of its carriers' wings now short (what they have of their whole wing).
            foreach (BattleUnit carrier in carriers.Values.Where(c => lost?.Any(l => l.CarrierTag == c.Tag) == true))
            {
                ShipSpec spec = _catalog.Ship(carrier.UnitIni);
                // (0.24: what it has lost, not the aircraft only aloft from it, CarrierWings.Lost.)
                if (!CarrierWings.Tracked(spec, carrier.Hull) || CarrierWings.Lost(_state, spec, carrier.Hull) == 0)
                    continue;
                if (!told.TryGetValue(carrier.SideId, out List<string> names))
                    told[carrier.SideId] = names = new List<string>();
                names.Add($"{carrier.Hull.Name} {CarrierWings.Aboard(spec, carrier.Hull).Sum(g => g.Count) + CarrierWings.AloftOf(_state, carrier.Hull)} of {CarrierWings.Full(spec, carrier.Hull).Sum(g => g.Count)}");
            }
            // (The player's carriers refill only from fields: CarrierWings.JoinShort.)
            foreach (var side in told)
                _state.Tell(side.Key, $"Air wings after the battle: {string.Join(", ", side.Value)} aircraft. "
                                      + (_state.IsPlayerSide(side.Key) ? "Rebase or fly aircraft of those types aboard from one of our fields to fill the open slots."
                                                                       : "Replace the lost aircraft in port at a depot."),
                    MessageKind.Air, MessageLevel.Notice, plan.Engagement.Point);
        }

        // A flight's fuel (nm) after a battle, from `left`: what the battle read of its aircraft still flying (shares of a full
        // load; empty when none was read, e.g. all aboard a deck or the battle auto-resolved).
        // (0.22.1: F-18s "not lost, no message, nowhere to be found", lost after a strike) The reading is what it has:
        // 0.22 also capped it at what it came in with less the whole battle's burn on station, so a flight that left at bingo
        // after 10 minutes of a 2-hour battle was charged the 2 hours, told "left the battle for home: not lost" and then lost
        // short of its field. Only a flight with no reading pays the hours' burn. A reading is never above the share it came in
        // with (no free refuel; a reading high after dropped tanks), unless a tanker of its side gave it fuel in the battle
        // (`taken`, TankerDraws).
        private double AfterBattleFuel(Flight flight, List<double> left, double hours, IReadOnlyDictionary<Flight, double> taken)
        {
            if (left.Count == 0)
                return Math.Max(0, flight.FuelNm - hours * _catalog.Aircraft(flight.UnitIni).LoiterBurnNmPerHour);
            double read = Math.Max(0, Math.Min(1, left.Min())) * flight.MaxFuelNm;
            return read <= flight.FuelNm ? read : flight.FuelNm + (taken.TryGetValue(flight, out double nm) ? nm : 0);
        }

        // (0.22.1) What each flight of the battle took from its side's tankers there (nm; the game's tankers give fuel in battle,
        // Aircraft.ReceiveFuel): what its aircraft still flying read above what it came in with, as far as those tankers' loads
        // go, taken from them (Sim/Tankers). Settled before any loss is applied (a tanker shot down later had given that fuel),
        // so it doesn't hang on the order of the flights.
        private Dictionary<Flight, double> TankerDraws(BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, FlightExit> flights)
        {
            var taken = new Dictionary<Flight, double>();
            if (flights == null)
                return taken;
            foreach (IGrouping<Flight, BattleUnit> units in plan.Units.Where(u => u.Flight != null && !u.Tanker).GroupBy(u => u.Flight))
            {
                Flight flight = units.Key;
                // ((0.23) Not one launched again from a deck in the battle: filled there.)
                List<double> left = FuelRead(units.Where(u => ExitOf(flights, u.Tag)?.Loadout == null), destroyed, flights);
                double perNm = Tankers.TonnesPerNm(_catalog, flight);
                if (left.Count == 0 || perNm <= 0)
                    continue;
                double gain = Math.Max(0, Math.Min(1, left.Min())) * flight.MaxFuelNm - flight.FuelNm;
                if (gain <= 0)
                    continue;
                double wantedT = gain * perNm, givenT = 0;
                foreach (Flight tanker in plan.Units.Where(u => u.Tanker && u.Flight != null && u.SideId == flight.SideId).Select(u => u.Flight).Distinct())
                {
                    double t = Math.Min(wantedT - givenT, tanker.TankerFuelT);
                    tanker.TankerFuelT -= t;
                    givenT += t;
                    if (givenT >= wantedT)
                        break;
                }
                if (givenT > 0)
                    taken[flight] = givenT / perNm;
            }
            return taken;
        }

        // (0.23, the audit's B1b) What the battle read of an aircraft (Apply's `flights`), null when nothing; the fuel shares read of
        // `units` still flying or gone home (none for one shot down).
        private static FlightExit ExitOf(IReadOnlyDictionary<string, FlightExit> flights, string tag) =>
            flights != null && flights.TryGetValue(tag, out FlightExit exit) ? exit : null;

        private static List<double> FuelRead(IEnumerable<BattleUnit> units, ICollection<string> destroyed, IReadOnlyDictionary<string, FlightExit> flights) =>
            units.Where(u => !destroyed.Contains(u.Tag)).Select(u => ExitOf(flights, u.Tag)?.FuelShare).Where(s => s.HasValue).Select(s => s.Value).ToList();

        // (0.23, the audit's B1b: flights "not lost, nowhere to be found") The way a flight going home already flew
        // home in the battle (`read`: its aircraft still flying or gone, what the battle read of each): the campaign keeps it where
        // it was as the battle began (the game map is a view: a battle moves no ship either), so the fuel the battle read, measured
        // there, was short of its way home from here by that much, and it was diverted or lost after the battle it had left "not
        // lost". `after` (AfterBattleFuel) gets that way back: from its aircraft with the least fuel read, the way home from the
        // campaign's position less the way from where that one was last (`home`: its field, or the one it landed at), never more
        // than it came in with (FuelNm: no free fuel), never less than read (one that flew away from home first isn't charged
        // for it: the battle's reading is what it has). (B1b) That aircraft's, turned for home or not: its reading is
        // the flight's fuel, measured where it was (one that turned for home shot down, the one still flying gives the way). The
        // least reading of all, as AfterBattleFuel's (of equal ones, one placed): read with no position (the positions readback
        // failed), nothing counted, not another aircraft's way home on its reading.
        private static double FlownHome(Flight flight, double after, IEnumerable<(BattleUnit Unit, FlightExit Exit)> read, GeoPoint? home)
        {
            var least = read.Where(r => r.Exit.FuelShare.HasValue).OrderBy(r => r.Exit.FuelShare.Value).ThenBy(r => r.Exit.LastPosition.HasValue ? 0 : 1).FirstOrDefault();
            home = home ?? least.Unit?.HomeField;
            if (least.Exit?.LastPosition == null || home == null || after >= flight.FuelNm)
                return after;
            double flown = GeoPoint.DistanceNm(flight.Position, home.Value) - GeoPoint.DistanceNm(least.Exit.LastPosition.Value, home.Value);
            return flown > 0 ? Math.Min(after + flown, flight.FuelNm) : after;
        }

        // "Ripper 1 was wiped out in the battle: 4 F/A-18A lost (1 out of fuel, ditched)." (`dry` of them run dry; "all" when every one.)
        public static string WipedOutText(string flight, int lost, string type, int dry) =>
            $"{flight} was wiped out in the battle: {lost} {type} lost" + (dry > 0 ? $" ({(dry >= lost ? "all" : $"{dry}")} out of fuel, ditched)" : "") + ".";

        // (0.23, airbases in battles) What an aircraft is aboard as the battle ended (FlightExit.LandedOn: a field or a ship of
        // the plan), null when none.
        private static BattleUnit HostOf(BattlePlan plan, FlightExit exit) => exit?.LandedOn == null ? null : plan.Units.FirstOrDefault(u => u.Tag == exit.LandedOn);

        // (0.23: a destroyed field also destroys every aircraft on it) `destroyed` and the campaign aircraft aboard a field or
        // ship destroyed in the battle (FlightExit.LandedOn): lost with it. ((1.0.1: never all, landed aircraft too) Aboard a
        // field destroyed, only the share its parked aircraft lose (BattleFields.ParkedWindowShare, as a strike of the window's whole weight, about
        // 12 %), rounded over the whole field with them: the field's tally kept for ApplyFields (_fieldHits), these counted first; the rest land
        // there as at a field hit. Aboard a ship sunk, every one, as before.)
        private ICollection<string> LostAboard(BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, FlightExit> flights, IReadOnlyDictionary<string, double> damage)
        {
            _fieldHits.Clear();
            List<KeyValuePair<string, FlightExit>> aboard = flights?.Where(f => f.Value?.LandedOn != null && destroyed.Contains(f.Value.LandedOn) && !destroyed.Contains(f.Key)).ToList();
            if (aboard == null || aboard.Count == 0)
                return destroyed;
            var all = new HashSet<string>(destroyed);
            foreach (IGrouping<string, KeyValuePair<string, FlightExit>> host in aboard.GroupBy(f => f.Value.LandedOn))
            {
                BattleUnit unit = plan?.Units.FirstOrDefault(u => u.Tag == host.Key);
                BaseDefinition field = unit?.Kind == BattleUnitKind.Field ? _state.Base(unit.BaseId) : null;
                List<string> tags = host.Select(f => f.Key).OrderBy(t => t, StringComparer.Ordinal).ToList();
                if (field == null)
                {
                    all.UnionWith(tags);
                    continue;
                }
                double share = BattleFields.ParkedWindowShare(_state, field, true, damage != null && damage.TryGetValue(unit.Tag, out double hit) ? hit : 0);
                var tally = new BattleFields.ParkedHitTally(share);
                _fieldHits[unit.Tag] = tally;
                int lose = tally.Take(tags.Count);
                // (Spread along them, not the first flight's alone.)
                for (int i = 0; i < lose; i++)
                    all.Add(tags[i * tags.Count / lose]);
            }
            return all;
        }

        // ((1.0.1) A destroyed field's hit, taken for the aircraft landed on it (LostAboard), its parked ones then settled on the same tally
        // (ApplyFields): one window's share counted once, rounded over the whole field.)
        private readonly Dictionary<string, BattleFields.ParkedHitTally> _fieldHits = new Dictionary<string, BattleFields.ParkedHitTally>();

        // A battle's losses, rounds fired and damage, into the campaign; `fuelLost`: each side's aircraft lost to fuel after it;
        // `afterBattle`: what became of the player's flights, for the report (BattleReport.AfterBattle); (0.23) `shipboard`: the
        // flights all aboard ships of their side as it ended, refuelled there (Apply sends them home from there).
        private void ApplyLosses(BattlePlan plan, ICollection<string> destroyed, double hours, IReadOnlyDictionary<string, Dictionary<string, int>> fired,
                                 IReadOnlyDictionary<string, double> damage, Dictionary<BattleUnit, LoadoutSpec> loadouts, Dictionary<string, int> ourShipsFired,
                                 Dictionary<string, int> fuelLost, IReadOnlyDictionary<string, FlightExit> flights = null, List<string> afterBattle = null,
                                 List<(Flight Flight, BattleUnit Ship)> shipboard = null)
        {
            Engagement engagement = plan.Engagement;
            ApplyDamage(plan, destroyed, damage);
            int Fired(BattleUnit unit, string ammo) =>
                !destroyed.Contains(unit.Tag) && fired.TryGetValue(unit.Tag, out Dictionary<string, int> rounds) && rounds.TryGetValue(ammo, out int n) ? n : 0;

            // Ships: what the survivors fired is gone. (0.23: a Coontz fired Harpoons the campaign didn't count aboard, the
            // rest dropped without a word) Only what they had is charged; rounds fired beyond it, countermeasures aside, are noted
            // for the log (BattlePlan.FiredBeyondStock).
            foreach (BattleUnit unit in plan.Units.Where(u => u.Hull != null && !destroyed.Contains(u.Tag)))
            {
                if (fired.TryGetValue(unit.Tag, out Dictionary<string, int> shots))
                    foreach (var shot in shots.Where(s => s.Value > Logistics.Aboard(unit.Hull, s.Key) && _catalog.AmmoCategory(s.Key) != AmmoCategory.Countermeasure)
                                 .OrderBy(s => s.Key, StringComparer.Ordinal))
                        plan.FiredBeyondStock.Add($"{unit.Hull.Name} ({unit.UnitIni}): {shot.Value} {shot.Key} fired, {Logistics.Aboard(unit.Hull, shot.Key)} in stock "
                                                  + $"({shot.Value - Logistics.Aboard(unit.Hull, shot.Key)} not charged)");
                foreach (string ammo in unit.Hull.Ammo.Keys.ToList())
                {
                    int spent = Math.Min(Logistics.Aboard(unit.Hull, ammo), Fired(unit, ammo));
                    if (spent <= 0)
                        continue;
                    unit.Hull.Ammo[ammo] -= spent;
                    if (unit.SideId == engagement.PlayerSideId)
                        ourShipsFired[ammo] = (ourShipsFired.TryGetValue(ammo, out int n) ? n : 0) + spent;
                }
            }
            // (0.26, auto-resolve step 3, D5) Our ships sunk fired too (auto-resolve's Outcome.Fired has their rounds now; a played battle's
            // readback none): the message "Our ships fired ..." counts them, charging nothing (their magazine went down with them).
            foreach (BattleUnit unit in plan.Units.Where(u => u.Hull != null && destroyed.Contains(u.Tag) && u.SideId == engagement.PlayerSideId))
                if (fired.TryGetValue(unit.Tag, out Dictionary<string, int> shots))
                    foreach (var shot in shots.Where(s => s.Value > 0))
                        ourShipsFired[shot.Key] = (ourShipsFired.TryGetValue(shot.Key, out int n) ? n : 0) + shot.Value;
            // (0.26, auto-resolve step 3) The coastal batteries' missiles fired stay fired until they reload (Invasions.SpendBatteries).
            Invasions?.SpendBatteries(plan, destroyed, fired);
            foreach (IGrouping<TaskForce, BattleUnit> sunk in plan.Units.Where(u => destroyed.Contains(u.Tag) && u.TaskForce != null).GroupBy(u => u.TaskForce))
            {
                TaskForce taskForce = sunk.Key;
                foreach (BattleUnit ship in sunk)
                    taskForce.Ships.Remove(ship.Hull);
                if (taskForce.Ships.Count == 0)
                    _state.TaskForces.Remove(taskForce);
                else
                    taskForce.SpeedKnots = Logistics.SpeedOf(taskForce, _catalog);
            }

            // Flights: aircraft lost take their weapons down; the others carry what they didn't fire.
            // (0.22 R5: the battle's flights, none a tanker to save another short of fuel, AirOperations.AfterBattle.)
            var inBattle = new HashSet<Flight>(plan.Units.Where(u => u.Flight != null).Select(u => u.Flight));
            Dictionary<Flight, double> taken = TankerDraws(plan, destroyed, flights);
            foreach (IGrouping<Flight, BattleUnit> units in plan.Units.Where(u => u.Flight != null).GroupBy(u => u.Flight))
            {
                Flight flight = units.Key;
                LoadoutSpec loadout = loadouts[units.First()];
                int carried = flight.Weapons.Values.Sum();
                int down = units.Count(u => destroyed.Contains(u.Tag));
                // (0.22 R5) A tanker's load goes down with the share of its aircraft shot down (Sim/Tankers).
                if (down > 0 && flight.Airframes.Count > 0)
                    flight.TankerFuelT *= Math.Max(0, flight.Airframes.Count - down) / (double)flight.Airframes.Count;
                // (0.23: one relaunched from a field in another loadout read as having fired its whole first one) Its
                // aircraft launched again from a deck in the battle (FlightExit.Loadout) carry on what they have (Carries): their whole
                // share of its loadout is gone, fired or taken into the deck's magazine as they landed (BattleFields.FieldUse.Returned).
                List<BattleUnit> rearmed = units.Where(u => !destroyed.Contains(u.Tag) && ExitOf(flights, u.Tag)?.Loadout != null).ToList();
                // ((Audit L29) An aircraft lost takes down its share of what the flight had, as the exchange dealt it (WeaponExchange.FlightShare),
                // not a full loadout: 4 with 8 of 16 missiles lost 4 with one. Each round charged once: what a lost one fired is in its share,
                // so only the survivors' rounds fired are taken besides (Fired reads none for a lost one either).)
                foreach (string ammo in flight.Weapons.Keys.ToList())
                {
                    int each = loadout.Weapons.TryGetValue(ammo, out int n) ? n : 0, had = flight.Weapons[ammo];
                    int lostWith = units.Where(u => destroyed.Contains(u.Tag))
                        .Sum(u => Math.Min(each, WeaponExchange.FlightShare(had, flight.Airframes.Count, flight.Airframes.IndexOf(u.Airframe))));
                    int survivorsFired = units.Where(u => !destroyed.Contains(u.Tag) && !rearmed.Contains(u)).Sum(u => Fired(u, ammo));
                    flight.Weapons[ammo] = Math.Max(0, had - lostWith - survivorsFired - rearmed.Count * each);
                }
                foreach (var weapon in rearmed.SelectMany(u => ExitOf(flights, u.Tag).Carries ?? new Dictionary<string, int>()).Where(w => w.Value > 0))
                    flight.Weapons[weapon.Key] = (flight.Weapons.TryGetValue(weapon.Key, out int had) ? had : 0) + weapon.Value;
                Dictionary<string, int> Unfired(BattleUnit u) => rearmed.Contains(u) ? ExitOf(flights, u.Tag).Carries ?? new Dictionary<string, int>()
                    : loadout.Weapons.ToDictionary(w => w.Key, w => Math.Max(0, w.Value - Fired(u, w.Key)));
                foreach (BattleUnit aircraft in units.Where(u => destroyed.Contains(u.Tag)))
                {
                    aircraft.Squadron?.Airframes.Remove(aircraft.Airframe);
                    flight.Airframes.Remove(aircraft.Airframe);
                    if (aircraft.Squadron != null)
                        Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(aircraft.UnitIni), 1, aircraft.Squadron.BaseId);
                }
                // (0.23: a flight gone from the map with no word of why) The player's flights wiped out, or with aircraft run
                // dry in it (FlightExit.FuelOut), on the report; the rest below (AfterBattle).
                List<string> told = flight.SideId == engagement.PlayerSideId ? afterBattle : null;
                int dry = units.Count(u => destroyed.Contains(u.Tag) && ExitOf(flights, u.Tag)?.FuelOut == true);
                if (flight.Airframes.Count == 0)
                    told?.Add(WipedOutText(flight.Name, down, _catalog.DisplayName(flight.UnitIni), dry));
                else if (dry > 0)
                    told?.Add($"{flight.Name}: {dry} {_catalog.DisplayName(flight.UnitIni)} ran out of fuel in the battle and ditched.");
                if (flight.Airframes.Count == 0)
                {
                    _state.Flights.Remove(flight);
                    continue;
                }
                // (0.23, airbases in battles; no after-battle fuel charge) Its aircraft aboard a field of its side as the battle
                // ended (FlightExit.LandedOn) land at that base, as a flight arriving over it does (AirOperations.LandAt: maintenance,
                // based there if it isn't their own, told, on the report too), with what they didn't fire; all of it aboard ships of its
                // side, it is refuelled there and flies home from the ship once the groups are where the battle left them (Apply). The
                // rest fly on as the flight (those aboard a ship not counted for its fuel).
                List<BattleUnit> flying = units.ToList();
                // (0.23: a flight that came in short of its loadout gave the aircraft that landed all it had left, the
                // rest flew on with nothing and went home "weapons expended") Each of those not launched again lands with what its
                // loadout less what it fired leaves (Unfired); the flight holding less of a weapon than that comes to for them all,
                // those landing take their part of what it holds, in proportion, the rest flying on with what is left.
                var pool = flight.Weapons.ToDictionary(w => w.Key,
                    w => Math.Max(0, w.Value - rearmed.Sum(u => ExitOf(flights, u.Tag).Carries?.TryGetValue(w.Key, out int carries) == true ? carries : 0)));
                var need = new Dictionary<string, int>();
                foreach (var weapon in units.Where(u => !destroyed.Contains(u.Tag) && !rearmed.Contains(u)).SelectMany(Unfired))
                    need[weapon.Key] = (need.TryGetValue(weapon.Key, out int n) ? n : 0) + weapon.Value;
                // (0.24, carrier flights on the map) A carrier's flight lands at no field, only aboard her own deck: the aircraft that
                // are aboard her in the battle as it ends land on her deck at once (AirOperations.LandAboard: back in her wing and
                // magazine, cooling down), as a field's do at their field.
                // ((Decks and fields) And a land-based flight's of the player's aboard a carrier of its side whose class
                // carries its type: as many as her room holds go into her wing (AirOperations.BoardFromBattle), the rest refuelled aboard
                // and flying home from her as before (aboardShips below).)
                bool boards = flight.CarrierHullId == 0 && _state.IsPlayerSide(flight.SideId) && _air.Deck != null;
                foreach (IGrouping<BattleUnit, BattleUnit> group in units
                             .Where(u => !destroyed.Contains(u.Tag) && HostOf(plan, ExitOf(flights, u.Tag)) is BattleUnit host
                                         && (host.Kind == BattleUnitKind.Field && flight.CarrierHullId == 0 && host.SideId == flight.SideId && _state.OwnerOf(host.BaseId) == flight.SideId
                                             || host.Kind != BattleUnitKind.Field && host.Hull != null && flight.CarrierHullId != 0 && host.Hull.Id == flight.CarrierHullId
                                             || boards && host.Kind != BattleUnitKind.Field && host.Hull != null && host.SideId == flight.SideId && _air.Deck.Carries(host.Hull, flight.UnitIni)))
                             .GroupBy(u => HostOf(plan, ExitOf(flights, u.Tag))).ToList())
                {
                    bool aboardHer = boards && group.Key.Hull != null;
                    List<BattleUnit> atField = aboardHer ? group.Take(_air.Deck.Room(group.Key.Hull, flight.UnitIni)).ToList() : group.ToList();
                    if (atField.Count == 0)
                        continue;
                    flying.RemoveAll(atField.Contains);
                    var unfired = new Dictionary<string, int>();
                    foreach (var weapon in atField.SelectMany(Unfired))
                        unfired[weapon.Key] = (unfired.TryGetValue(weapon.Key, out int n) ? n : 0) + weapon.Value;
                    foreach (string ammo in unfired.Keys.ToList())
                    {
                        int own = atField.Where(u => !rearmed.Contains(u)).Sum(u => Unfired(u).TryGetValue(ammo, out int k) ? k : 0);
                        int has = pool.TryGetValue(ammo, out int p) ? p : 0, owed = need.TryGetValue(ammo, out int o) ? o : 0;
                        if (own == 0 || has >= owed)
                            continue;
                        int share = (int)Math.Round(own * has / (double)owed);
                        unfired[ammo] -= own - share;
                        pool[ammo] = has - share;
                        need[ammo] = owed - own;
                    }
                    if (aboardHer)
                    {
                        int took = _air.BoardFromBattle(flight, group.Key.Hull, atField.Select(u => u.Airframe).ToList(), unfired);
                        string line = $"{flight.Name} landed aboard {group.Key.Hull.Name}: {took} {_catalog.DisplayName(flight.UnitIni)} join her wing.";
                        told?.Add(line);
                        _state.Tell(flight.SideId, line, MessageKind.Air, MessageLevel.Notice, group.Key.Position);
                        continue;
                    }
                    if (group.Key.Hull != null)
                    {
                        told?.Add($"{flight.Name} landed aboard {group.Key.Hull.Name}.");
                        _air.LandAboard(flight, atField.Select(u => u.Airframe).ToList(), unfired);
                        continue;
                    }
                    if (_air.RebasesAt(flight, group.Key.BaseId))
                        told?.Add(BattleFields.LandedText(flight.Name, group.Key.GroupName));
                    _air.LandAt(flight, group.Key.BaseId, atField.Select(u => u.Airframe).ToList(), unfired);
                }
                if (!_state.Flights.Contains(flight))
                    continue;
                // (0.23) All of it flying on launched again in one other loadout: it flies that loadout now (its range that loadout's,
                // its weapons what they carry); else it keeps its own, another loadout's weapons in its count until it lands.
                List<string> flown = units.Where(u => !destroyed.Contains(u.Tag) && flight.Airframes.Contains(u.Airframe)).Select(u => ExitOf(flights, u.Tag)?.Loadout).Distinct().ToList();
                if (flown.Count == 1 && flown[0] != null && flown[0] != flight.LoadoutName && _catalog.Aircraft(flight.UnitIni) is AircraftSpec type
                    && type.Loadouts.FirstOrDefault(l => l.Name == flown[0]) is LoadoutSpec now)
                {
                    flight.LoadoutName = now.Name;
                    flight.MaxFuelNm = type.RangeNm(now);
                    flight.FuelNm = Math.Min(flight.FuelNm, flight.MaxFuelNm);
                    foreach (string ammo in flight.Weapons.Keys.Where(k => flight.Weapons[k] == 0 && !now.Weapons.ContainsKey(k)).ToList())
                        flight.Weapons.Remove(ammo);
                }
                List<BattleUnit> aboardShips = flying.Where(u => !destroyed.Contains(u.Tag) && HostOf(plan, ExitOf(flights, u.Tag)) is BattleUnit host && host.Hull != null
                                                                && host.SideId == flight.SideId).ToList();
                if (aboardShips.Count > 0 && aboardShips.Count == flying.Count(u => !destroyed.Contains(u.Tag)))
                {
                    BattleUnit ship = HostOf(plan, ExitOf(flights, aboardShips[0].Tag));
                    flight.FuelNm = flight.MaxFuelNm;
                    shipboard?.Add((flight, ship));
                    told?.Add(BattleFields.AboardText(flight.Name, ship.Hull.Name));
                    continue;
                }
                flying.RemoveAll(aboardShips.Contains);
                // (0.22, the fuel sync) What it has left as read from the battle (the least of its aircraft still
                // flying), else the hours' burn on station (AfterBattleFuel). (0.22 R4b, the losing experiment: floored at its
                // reserve, a flight far from home ran dry on its way back) Not floored: short of its way home and its reserve, it
                // left the battle at bingo for the nearest field it could reach on what it came in with, lost only with none
                // (AirOperations.AfterBattle).
                List<double> left = FuelRead(flying, destroyed, flights);
                // ((0.23) Every one read launched again from a deck in the battle, filled there: its reading is what it has.)
                bool refilled = left.Count > 0 && flying.Where(u => !destroyed.Contains(u.Tag) && ExitOf(flights, u.Tag)?.FuelShare != null)
                    .All(u => ExitOf(flights, u.Tag).Loadout != null);
                double after = refilled ? Math.Max(0, Math.Min(1, left.Min())) * flight.MaxFuelNm : AfterBattleFuel(flight, left, hours, taken);
                // (Sent home at bingo) Aircraft that left the battle at bingo fuel, or turned for home still in it (shot
                // down since or not, as before): their flight goes home on what it has. (0.23, the audit's B1b) For the reason it went
                // (FlightExit.Reason: bingo; B1a ordered home), its aircraft with the least fuel read's, kept through a diversion
                // (AfterBattle: "ordered home, diverted: ..."); to the field one of them landed at in the battle, if one did
                // (FlightLeft.Landed: the field of its side nearest where it was last; AfterBattle's fuel check is against it, not its
                // own field); the way its aircraft still about already flew home counted (FlownHome). AfterBattle sends it (B1b:
                // one already on its way home to another field or for another reason too); below, only with no field of its
                // side left at all (told so).
                List<(BattleUnit Unit, FlightExit Exit)> read = flying.Where(u => !destroyed.Contains(u.Tag)).Select(u => (Unit: u, Exit: ExitOf(flights, u.Tag)))
                    .Where(r => r.Exit != null).ToList();
                List<FlightExit> going = flying.Select(u => ExitOf(flights, u.Tag)).Where(e => e?.Reason != null).OrderBy(e => e.FuelShare ?? 1).ToList();
                string field = null, reason = going.FirstOrDefault()?.Reason;
                if (going.Count > 0)
                {
                    GeoPoint? landedAt = going.FirstOrDefault(e => e.Left == FlightLeft.Landed)?.LastPosition;
                    field = landedAt is GeoPoint at && flight.CarrierHullId == 0 ? _air.FieldNear(flight.SideId, at) : null;
                    after = FlownHome(flight, after, read, field != null ? _state.Position(_state.Base(field)) : (GeoPoint?)null);
                }
                // (0.23: F/A-18s pulled back in the battle after firing, still above bingo as it ended, lost after it) Not
                // going home, its reading short of the way home from where the campaign has it: the way it flew home in the battle
                // counted all the same, but only to fly home on (at bingo), never for its mission.
                else if (left.Count > 0 && !_air.CoversWayHome(flight, after) && FlownHome(flight, after, read, null) is double home && home > after)
                {
                    after = home;
                    reason = BattleFuel.BingoReason;
                }
                // (0.23: the same aircraft "not lost" in the battle, then gone with a Notice before "ours no losses") Lost to fuel
                // after the battle: counted on the battle's line (Apply).
                int aboard = flight.Airframes.Count;
                if (!_air.AfterBattle(flight, flight.FuelNm, after, read: left.Count > 0, inBattle, reason, field, told))
                {
                    fuelLost[flight.SideId] = (fuelLost.TryGetValue(flight.SideId, out int before) ? before : 0) + aboard;
                    continue;
                }
                if (reason != null && !flight.Returning)
                    _air.ReturnToBase(flight, reason, field ?? _air.DestinationOf(flight)?.BaseId);
                else if (carried > 0 && flight.Weapons.Values.Sum() == 0 && !flight.Returning)
                    _air.ReturnToBase(flight, "weapons expended");
            }

            // Aircraft from airfields: armed from their field's stocks; what they didn't fire goes back in. (0.23, airbases in
            // battles) One aboard another field of its side as the battle ended (FlightExit.LandedOn) is based there now, what it
            // didn't fire into that field's stock (AirOperations.LandSortie, told; the player's on the report too).
            var rebased = new List<(BattleUnit Aircraft, string FieldId, Dictionary<string, int> Unfired)>();
            foreach (BattleUnit aircraft in plan.Units.Where(u => u.Airframe != null && u.Flight == null && u.Squadron != null))
            {
                LoadoutSpec loadout = loadouts[aircraft];
                BaseStock stock = _state.StockOf(aircraft.Squadron.BaseId);
                // (0.24) An armed flight's aircraft were taken from the stock when it was armed: spent from the flight, not taken again
                // (what they don't fire goes back below). A flight stood down since (Plan to Apply) took nothing: taken as an idle one.
                if (!SpendArmed(aircraft, loadout))
                    Logistics.Take(stock, _catalog, loadout.Weapons, loadout.FuelKg / 1000);
                if (destroyed.Contains(aircraft.Tag))
                {
                    aircraft.Squadron.Airframes.Remove(aircraft.Airframe);
                    Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(aircraft.UnitIni), 1, aircraft.Squadron.BaseId);
                    continue;
                }
                // ((0.23) One launched again from a deck in the battle: what it carries, FlightExit.Carries.)
                FlightExit exit = ExitOf(flights, aircraft.Tag);
                Dictionary<string, int> unfired = exit?.Loadout != null ? new Dictionary<string, int>(exit.Carries ?? new Dictionary<string, int>())
                    : loadout.Weapons.ToDictionary(w => w.Key, w => Math.Max(0, w.Value - Fired(aircraft, w.Key)));
                if (HostOf(plan, exit) is BattleUnit host && host.Kind == BattleUnitKind.Field && host.SideId == aircraft.SideId
                    && _state.OwnerOf(host.BaseId) == aircraft.SideId && host.BaseId != BattleFields.FieldOf(_state.Definition, aircraft.Squadron.BaseId)?.id)
                {
                    rebased.Add((aircraft, host.BaseId, unfired));
                    continue;
                }
                Logistics.Return(stock, _catalog, unfired, aircraft: true);
                aircraft.Airframe.Status = AirframeStatus.Maintenance;
                aircraft.Airframe.Until = _state.Now.AddMinutes(loadout.CoolDownMinutes * BaseStrikes.TurnaroundFactor(_state, aircraft.Squadron.BaseId));
            }
            foreach (var group in rebased.GroupBy(r => (r.Aircraft.Squadron, r.Aircraft.UnitIni, r.Aircraft.LoadoutName, r.FieldId)))
            {
                var weapons = new Dictionary<string, int>();
                foreach (var weapon in group.SelectMany(r => r.Unfired))
                    weapons[weapon.Key] = (weapons.TryGetValue(weapon.Key, out int n) ? n : 0) + weapon.Value;
                if (group.Key.Squadron.SideId == engagement.PlayerSideId)
                    afterBattle?.Add(BattleFields.LandedText(group.Key.Squadron.Name, _state.Base(group.Key.FieldId).name));
                _air.LandSortie(group.Key.Squadron, group.Key.UnitIni, group.Key.LoadoutName, group.Select(r => r.Aircraft.Airframe).ToList(), weapons, group.Key.FieldId);
            }
        }

        // (0.23: after any battle, an interception on the way included, it and its escorts go home; the audit:
        // a raid with air-to-air missiles left flew on and met the same group again some 3 h later) An AI raid (AirMission.Strike;
        // a base strike goes home once released, Missions.StrikeBase) that fought a battle goes home after it: its look for another
        // target before home (0.17, AirMissionTask.Retarget) is now only for one that met none. "attack made" when its aircraft
        // fired a strike weapon in it, else "after the battle"; one already going home (FlightExit.Reason: bingo, its strike done;
        // or its weapons spent, ApplyLosses) keeps its reason. The fighters sweeping ahead at its target (AirMission.Escort with its
        // TargetId) go home with it, in the battle or not, the raid wiped out too, unless another strike at that target is still on
        // its way (arming, or up and not going home). Not after a battle in which nothing was fired (decoys and sonobuoys aside) nor
        // lost: left at once, free (BattleExit), it was no fight, and a stand-off raid starting 110 nm off would be sent home by
        // one; it flies on as before.
        public const string AttackMadeReason = "attack made", AfterItsBattleReason = "after the battle", RaidHomeReason = "raid going home";

        private void RaidsHome(BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, Dictionary<string, int>> fired)
        {
            if (destroyed.Count == 0 && !fired.Values.Any(rounds => rounds.Any(r => r.Value > 0 && _catalog.AmmoCategory(r.Key) is not (AmmoCategory.Countermeasure or AmmoCategory.Sonobuoy))))
                return;
            var raids = plan.Units.Where(u => u.Flight != null).GroupBy(u => u.Flight)
                .Select(g => (Flight: g.Key, Units: g.ToList(), Task: AiMissionOf(g.Key) ?? CommandedMissionOf(g.Key)))
                .Where(r => r.Task?.Mission == AI.AirMission.Strike).ToList();
            foreach (var (flight, units, _) in raids.Where(r => _state.Flights.Contains(r.Flight) && !r.Flight.Returning))
            {
                bool struck = units.Any(u => fired.TryGetValue(u.Tag, out Dictionary<string, int> rounds) && BattleFuel.CarriesStrike(_catalog, rounds));
                _air.ReturnToBase(flight, struck ? AttackMadeReason : AfterItsBattleReason);
            }
            foreach (var (sideId, targetId) in raids.Select(r => (r.Flight.SideId, r.Task.TargetId)).Where(r => r.TargetId != 0).Distinct())
            {
                List<AI.AirMissionTask> atTarget = TaskMemory(sideId).Tasks.OfType<AI.AirMissionTask>().Where(t => t.TargetId == targetId).ToList();
                if (atTarget.Any(t => t.Mission == AI.AirMission.Strike && !raids.Any(r => r.Task == t)
                                      && (t.MoverId == 0 || _state.Flights.FirstOrDefault(f => f.Id == t.MoverId) is Flight other && !other.Returning)))
                    continue;
                foreach (AI.AirMissionTask escort in atTarget.Where(t => t.Mission == AI.AirMission.Escort))
                    if (_state.Flights.FirstOrDefault(f => f.Id == escort.MoverId) is Flight fighters && !fighters.Returning)
                        _air.ReturnToBase(fighters, RaidHomeReason);
            }
        }

        // (0.23, airbases in battles: battle damage becomes runway-out hours and counts as that window's raid, and a destroyed
        // field is out for 48 h) The battle's fields after it (Sim/BattleFields): what each gave the aircraft it launched comes off its
        // base's stocks (`used`, BattleFields.Draw); one hit (`damage`: the share of its damage points taken) or destroyed has its
        // runway out by BaseStrikes' rule, counting as that day's strike on its place (BattleFields.RunwayOut): both sides told, and
        // on the report's AFTER THE BATTLE lines (`afterBattle`), with the campaign aircraft lost aboard one destroyed (LostAboard).
        // (0.23: allied aircraft rearm during the battle as in the normal game, the maintenance done on leaving the
        // battle) And its parked aircraft (BattleFields.SettleParked): those read lost (`lost`, by its tag: DeckTally.Losses), those
        // that flew to maintenance; hit or destroyed ((1.0.1 d2-parked) it was destroyed alone, every one), a campaign strike's share of
        // those left and of its aircraft in maintenance lost (BattleFields.ParkedHit), told with the others aboard.
        // Each lost into `parkedLost` (scored, Scoring.Report).
        private void ApplyFields(BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, double> damage, IReadOnlyDictionary<string, FieldUse> used,
                                 IReadOnlyDictionary<string, FlightExit> flights, List<string> afterBattle,
                                 IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> lost = null, List<(string SideId, string UnitIni, string Field)> parkedLost = null)
        {
            Engagement engagement = plan.Engagement;
            var inBattle = new HashSet<Airframe>(plan.Units.Where(u => u.Airframe != null).Select(u => u.Airframe));
            foreach (BattleUnit field in plan.Units.Where(u => u.Kind == BattleUnitKind.Field))
            {
                BaseDefinition b = _state.Base(field.BaseId);
                if (b == null)
                    continue;
                // (0.25, audit F10) A copy: its armed aircraft parked ready are settled first (BattleFields.SettleReady), their launches
                // paid for already and off the draw, their share of the losses read off the others'.
                FieldUse use = used != null && used.TryGetValue(field.Tag, out FieldUse found) ? found?.Copy() : null;
                bool held = _state.OwnerOf(b.id) == field.SideId;
                bool gone = destroyed.Contains(field.Tag);
                var types = new List<string>();
                Dictionary<string, int> lostHere = (lost ?? new List<(string SideId, string CarrierTag, string UnitIni)>()).Where(l => l.CarrierTag == field.Tag)
                    .GroupBy(l => l.UnitIni).ToDictionary(g => g.Key, g => g.Count());
                // ((1.0.1 d2-parked) Hit, damaged or destroyed: the share of its parked aircraft a campaign-map
                // strike of that weight destroys (BattleFields.ParkedHit, about 12 % destroyed), never all of them; destroyed took them all.)
                double share = damage != null && damage.TryGetValue(field.Tag, out double hit) ? hit : 0;
                // ((S4) As a strike's, on the place's window (BaseStrikes' step 4): the window's share at its weight with this hit's,
                // less what its strikes destroyed already; taken over the whole field (BattleFields.ParkedHitTally).)
                // ((1.0.1) A destroyed field with aircraft landed on it: the tally LostAboard began, the window counted once.)
                BattleFields.ParkedHitTally tally;
                if (!_fieldHits.TryGetValue(field.Tag, out tally))
                {
                    double parkedHit = BattleFields.ParkedWindowShare(_state, b, gone, share);
                    tally = parkedHit > 0 ? new BattleFields.ParkedHitTally(parkedHit) : null;
                }
                else if (tally.Share <= 0)
                    tally = null;
                int parked = held ? BattleFields.SettleReady(_state, _catalog, field, tally, lostHere, use, types) : 0;
                if (use != null && held)
                    BattleFields.Draw(_state.StockOf(b.id), _catalog, use);
                parked += held ? BattleFields.SettleParked(_state, _catalog, field, tally, lostHere, use, inBattle, types) : 0;
                parkedLost?.AddRange(types.Select(t => (field.SideId, t, b.name)));
                double hours = BattleFields.RunwayOut(_state, b, gone, share);
                if (hours <= 0)
                    continue;
                // ((Rework G7) For a strike order on the field; its weight as RunwayOut counted it.)
                FieldHit?.Invoke(new StrikeLanded
                {
                    Base = b, Place = Invasions?.Place(b) ?? new List<BaseDefinition> { b }, AttackerSideId = field.SideId == engagement.PlayerSideId ? engagement.EnemySideId : engagement.PlayerSideId,
                    Weight = BattleFields.WeightOf(gone, share), LaunchedAt = _state.Now, Battle = plan,
                    Done = $"{b.name}'s runway out for {hours:0} h, by the battle there",
                });
                // ((1.0.1) Those landed on it that were lost with it (LostAboard's share), and its parked ones lost.)
                int aboard = gone ? (flights?.Count(f => f.Value?.LandedOn == field.Tag && destroyed.Contains(f.Key)) ?? 0) + parked : 0;
                afterBattle?.Add(BattleFields.RunwayText(b.name, field.SideId == engagement.PlayerSideId ? "ours" : "the enemy's", gone, hours, aboard));
                string told = BattleFields.RunwayText(b.name, null, gone, hours, aboard);
                foreach (string sideId in new[] { engagement.PlayerSideId, engagement.EnemySideId }.Where(s => s != null).Distinct())
                    _state.Tell(sideId, told, MessageKind.Air, MessageLevel.Notice, field.Position);
            }
        }

        // ((Rework P5, A7: internal for Rhythm.AfterBattle) The campaign groups and flights of `sideId` in the plan.)
        internal static IEnumerable<Mover> Movers(BattlePlan plan, string sideId) =>
            plan.Units.Where(u => u.SideId == sideId).Select(u => (Mover)u.TaskForce ?? u.Flight).Where(m => m != null).Distinct();

        // A battle whose result can't be brought into the campaign (0.22: reading it failed, or the battle was left some other
        // way): the contact is over, and those who were in it don't meet again at once (it was met again at the first step).
        public void Abandon(BattlePlan plan)
        {
            Engagement engagement = plan.Engagement;
            Disengage(Movers(plan, engagement.PlayerSideId).Where(m => _state.Mover(m.Id) != null).ToList(),
                      Movers(plan, engagement.EnemySideId).Where(m => _state.Mover(m.Id) != null).ToList());
            if (_state.PendingEngagement == engagement)
                _state.PendingEngagement = null;
            // (The groups that sortied for a landing's approach go back in: they had been left at sea.)
            Invasions?.SendBack(engagement.Landing);
            _state.Tell(engagement.PlayerSideId, $"The battle {Where(engagement.Point)} could not be brought into the campaign: nothing was lost, and the forces in it part.",
                        MessageKind.Battle, MessageLevel.Notice, engagement.Point);
        }

        // Those who fought: no new contact between them for AfterBattleHours; (0.23) two task forces only while neither closes on
        // the other (ApartNm, Over).
        private void Disengage(IEnumerable<Mover> side, IEnumerable<Mover> other)
        {
            List<Mover> others = other.ToList();
            DateTime until = _state.Now.AddHours(AfterBattleHours);
            foreach (Mover a in side)
                foreach (Mover b in others)
                {
                    // (Firm: no contact between them at all for the hour, unless the player sends his group at it.)
                    _state.Disengaged.Add(new Disengagement { A = a.Id, B = b.Id, Until = until, ApartNm = ApartNm(a, b), Firm = true });
                    // ((Rework P1) And the enemy's knowledge opens no contact between them for the hour, closing or not (FoughtLately).)
                    // ((Rework P3: the pair's bar of P1 lasts until that side's next plan, and no less than the loop
                    // test's 40 minutes) For a side the game master runs, until its first plan round at or after Rhythm.ReMeetHours: a new
                    // attack is that plan's (its gate, its strength); else the hour as before. ((P2/P3: nothing of the
                    // rhythm before a side's takeover) Only once that side has taken over: Rhythm.RunsFor.)
                    string knowing = _state.IsPlayerSide(a.SideId) ? b.SideId : a.SideId;
                    DateTime bar = AI.Rhythm.RunsFor(_state, knowing) ? AI.Rhythm.BarUntil(_state, knowing) : until;
                    _state.Fought.RemoveAll(x => x.A == a.Id && x.B == b.Id || x.A == b.Id && x.B == a.Id);
                    _state.Fought.Add(new FoughtPair { A = a.Id, B = b.Id, Until = bar });
                }
        }

        // ((Audit M04) The task forces that fought: their AI tasks (their side's, or the player's commanders', CommandTree.Memory)
        // look at their need of port at their next step (AiTask.NextPortCheck): auto-resolved or played, applied in full or not.)
        private void PortCheckNow(List<Mover> fought)
        {
            foreach (Mover mover in fought)
                if (mover is TaskForce group)
                {
                    if (_state.AiSides.TryGetValue(group.SideId, out AI.SideAiState ai))
                        PortCheckNow(ai, group.Id);
                    if (_state.Command?.Memory is AI.SideAiState own && own != ai)
                        PortCheckNow(own, group.Id);
                }
        }

        private static void PortCheckNow(AI.SideAiState ai, int groupId)
        {
            foreach (AI.AiTask task in ai.Tasks)
                if (task.MoverId == groupId)
                    task.NextPortCheck = default;
        }

        // (0.23: after a battle with a landing group, which had steamed off north in it, the player's submarine was back 5-10 nm
        // from it on the map, and never met it again; battle positions kept) After a battle played, each task force of
        // either side still at sea goes on the campaign map to where its lead ship ended it (`ended`, as read: the first of its
        // ships afloat in the battle's order, BattleOrder, with a position), kept at sea and clear of land: in open water there, else
        // the nearest within DeepSearchNm by sea (NavGrid.OpenWaterNear; SubmarineDepthM for a submarine group), else the nearest
        // shallow water, else water. Its route, mission and orders are kept: the next point of its route stays the next (an automatic
        // turn point it has run past aside, the next in plain sight over water), the way there round land if need be (the legs after
        // it were plotted on water already). None read (auto-resolved, or the read failed), it stays where the campaign had it.
        // Flights stay where the campaign has them (FlownHome counts the way they flew home).
        // ((0.25, Battle AI overhaul, package I) `sentHome`: the ships the battle AI sent home damaged and their escorts
        // (Detachments; by tag): the group goes on where its main body ended, a ship sent home its lead only when none other came out.)
        private void KeepPositions(BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, GeoPoint> ended, ICollection<string> sentHome = null)
        {
            if (ended == null)
                return;
            foreach (IGrouping<TaskForce, BattleUnit> group in plan.Units.Where(u => u.TaskForce != null && u.Hull != null).GroupBy(u => u.TaskForce))
            {
                TaskForce taskForce = group.Key;
                BattleUnit lead = group.OrderBy(u => sentHome?.Contains(u.Tag) == true ? 1 : 0).ThenBy(u => u.ShipIndex)
                    .FirstOrDefault(u => !destroyed.Contains(u.Tag) && ended.ContainsKey(u.Tag));
                if (lead == null || !taskForce.AtSea || !_state.TaskForces.Contains(taskForce))
                    continue;
                // (On the heightmap's land, the game's finer coast: from the nearest water, as a port's egress, Orders.Egress.)
                if (!_nav.TrySnapToSea(ended[lead.Tag], out GeoPoint sea))
                    continue;
                int depth = IsSubmarineGroup(taskForce) ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM;
                GeoPoint at = _nav.OpenWaterNear(sea, DeepSearchNm, depth) ?? _nav.OpenWaterNear(sea, DeepSearchNm, NavGrid.ShallowWaterDepthM) ?? sea;
                GeoPoint was = taskForce.Position;
                taskForce.Position = at;
                // ((0.23: a group that ran past a turn point round a cape sailed back to it) An automatic turn point it
                // has passed, nearer the point after it than that turn point is, with water all the way there, is dropped; a point
                // the player placed never.)
                while (taskForce.Route.Count > 1 && !taskForce.Route[0].IsWaypoint
                       && GeoPoint.DistanceNm(at, taskForce.Route[1].Point) <= GeoPoint.DistanceNm(taskForce.Route[0].Point, taskForce.Route[1].Point)
                       && _nav.LineOfSight(at, taskForce.Route[1].Point, c => !_nav.IsWater(c)))
                    taskForce.Route.RemoveAt(0);
                if (taskForce.Route.Count > 0 && _nav.FindPath(at, taskForce.Route[0].Point) is List<GeoPoint> way && way.Count > 2)
                    taskForce.Route.InsertRange(0, way.Skip(1).Take(way.Count - 2).Select(p => new RoutePoint { Point = p }));
                double nm = GeoPoint.DistanceNm(was, at);
                if (nm >= 0.1)
                    plan.GroupsKept.Add($"{taskForce.Name} {nm:0.0} nm {GeoPoint.BearingDeg(was, at):000}°");
            }
        }

        // Airliners shot down in the battle (`downed`: tag, the side that fired, null when not known, and its name in the
        // battle): whoever did it pays in renown (AirlinerRenown: an international outcry), and the player is told, an
        // alert when it was us. Also on the battle's report.
        public void AirlinersDown(BattlePlan plan, IEnumerable<(string Tag, string BySideId, string Name)> downed)
        {
            Engagement engagement = plan.Engagement;
            // (In Career the renown is taken all the same, never told.)
            bool career = Career.On(_state);
            foreach (var (tag, by, name) in downed)
            {
                NeutralUnit airliner = plan.Neutrals.FirstOrDefault(n => n.Kind == NeutralKind.Airliner && n.Tag == tag);
                if (airliner == null)
                    continue;
                string what = string.IsNullOrWhiteSpace(name) ? "An airliner" : $"{name.Trim()}, an airliner,";
                string who = by == engagement.PlayerSideId ? "by us" : by != null ? "by the enemy" : "(who fired, not known)";
                _state.Reports.LastOrDefault(r => r.EngagementId == engagement.Id)?.Airliners
                    .Add($"{(string.IsNullOrWhiteSpace(name) ? "An airliner" : name.Trim() + ", an airliner,")} shot down {who}{(by == engagement.PlayerSideId && !career ? $": -{AirlinerRenown} renown" : "")}");
                if (by != null)
                {
                    _state.Renown[by] = Math.Max(0, _state.RenownOf(by) - AirlinerRenown);
                    // ((Rework D1) And the shooter's war will, new rules: -8.)
                    WarWill.AirlinerDown(_state, by, $"{(string.IsNullOrWhiteSpace(name) ? "An airliner" : name.Trim() + ", an airliner,")} shot down {Where(engagement.Point)}");
                }
                if (by == engagement.PlayerSideId)
                    _state.Tell(by, $"{what} was shot down by our forces {Where(engagement.Point)}. An international outcry{(career ? "" : $": -{AirlinerRenown} renown")}.",
                                MessageKind.Battle, MessageLevel.Alert, engagement.Point);
                else if (by != null)
                    _state.Tell(engagement.PlayerSideId, $"{what} was shot down by the enemy {Where(engagement.Point)}. The world condemns it.",
                                MessageKind.Battle, MessageLevel.Notice, engagement.Point);
                else
                    _state.Tell(engagement.PlayerSideId, $"{what} was lost in the fighting {Where(engagement.Point)}.",
                                MessageKind.Battle, MessageLevel.Notice, engagement.Point);
            }
        }

        // ((1.0.1 package 5, item 14, promotion points too: sinking neutrals had cost nothing, and a player could sink civilian
        // merchants to rescue their crews for points and a medal) A neutral merchant costs whoever sank it NeutralMerchantShare of an airliner's
        // renown (AirlinerRenown) and war will (campaign.json "warWill" "airliner"), a fishing boat NeutralFishingShare; in Career the player's
        // own command (not the allies under other commanders: `byAllies`) also loses MerchantPromotionPoints or FishingPromotionPoints, a
        // "neutral" line in his service record. Only one sunk by a side the battle's watch could name (BattleSession: the kill of its score value
        // credited to a task force); one it couldn't, to no one. Each side's told at once: one alert to the player for his, a notice for the
        // enemy's; on the battle's report too.
        public const double NeutralMerchantShare = 0.4, NeutralFishingShare = 0.2;
        public const int MerchantPromotionPoints = 5, FishingPromotionPoints = 2;
        public const string NeutralRecordKind = "neutral";

        public void NeutralShipsSunk(BattlePlan plan, IEnumerable<(string Tag, string BySideId, string Name, bool ByAllies)> sunk)
        {
            Engagement engagement = plan.Engagement;
            bool career = Career.On(_state);
            BattleReport report = _state.Reports.LastOrDefault(r => r.EngagementId == engagement.Id);
            foreach (var group in sunk.Where(s => s.BySideId != null)
                         .Select(s => (s.BySideId, s.ByAllies, Unit: plan.Neutrals.FirstOrDefault(n => (n.Kind == NeutralKind.Merchant || n.Kind == NeutralKind.Fishing) && n.Tag == s.Tag)))
                         .Where(x => x.Unit != null).GroupBy(x => x.BySideId))
            {
                string by = group.Key;
                int merchants = group.Count(x => x.Unit.Kind == NeutralKind.Merchant), boats = group.Count(x => x.Unit.Kind == NeutralKind.Fishing);
                int renown = (int)Math.Round(AirlinerRenown * (merchants * NeutralMerchantShare + boats * NeutralFishingShare));
                double share = merchants * NeutralMerchantShare + boats * NeutralFishingShare;
                string what = NeutralsText(merchants, boats);
                _state.Renown[by] = Math.Max(0, _state.RenownOf(by) - renown);
                WarWill.NeutralSunk(_state, by, share, $"{char.ToUpperInvariant(what[0])}{what.Substring(1)} sunk {Where(engagement.Point)}");
                bool ours = by == engagement.PlayerSideId;
                int promotion = 0;
                if (ours && career && _state.Service != null)
                {
                    int hisMerchants = group.Count(x => x.Unit.Kind == NeutralKind.Merchant && !x.ByAllies), hisBoats = group.Count(x => x.Unit.Kind == NeutralKind.Fishing && !x.ByAllies);
                    promotion = hisMerchants * MerchantPromotionPoints + hisBoats * FishingPromotionPoints;
                    if (promotion > 0)
                        _state.Service.Events.Add(new ServiceEvent { At = _state.Now, Kind = NeutralRecordKind, Points = -promotion,
                                                                     Text = $"{char.ToUpperInvariant(what[0])}{what.Substring(1)} sunk by your command {Where(engagement.Point)}" });
                }
                string cost = ours ? (career ? promotion > 0 ? $": -{promotion} promotion points" : "" : $": -{renown} renown") : "";
                report?.Airliners.Add($"{char.ToUpperInvariant(what[0])}{what.Substring(1)} sunk {(ours ? "by us" : "by the enemy")}{cost}");
                if (ours)
                    _state.Tell(by, $"Our forces sank {what} {Where(engagement.Point)}. An international outcry{cost}.", MessageKind.Battle, MessageLevel.Alert, engagement.Point);
                else
                    _state.Tell(engagement.PlayerSideId, $"The enemy sank {what} {Where(engagement.Point)}. The world condemns it.", MessageKind.Battle, MessageLevel.Notice, engagement.Point);
            }
        }

        // "a neutral merchant", "2 neutral merchants and a fishing boat".
        internal static string NeutralsText(int merchants, int boats)
        {
            var parts = new List<string>();
            if (merchants > 0)
                parts.Add(merchants == 1 ? "a neutral merchant" : $"{merchants} neutral merchants");
            if (boats > 0)
                parts.Add(boats == 1 ? (merchants > 0 ? "a fishing boat" : "a neutral fishing boat") : $"{boats} {(merchants > 0 ? "" : "neutral ")}fishing boats");
            return string.Join(" and ", parts);
        }

        // (0.22 R4: sinking it gives a small reward) A battle's spy ship sunk (`sunk`: the tags found destroyed, BattleSession):
        // the side it sailed against earns a merchant's worth (SpyShips.PointsFor, Renown), on the battle's report too; its own side
        // loses nothing (no campaign unit). Told.
        public void SpiesSunk(BattlePlan plan, IEnumerable<string> sunk)
        {
            Engagement engagement = plan.Engagement;
            var tags = new HashSet<string>(sunk ?? Enumerable.Empty<string>());
            // (In Career its renown is paid all the same, never told.)
            string renownToo = Career.On(_state) ? "" : $", +{SpyShips.Renown} renown";
            foreach (NeutralUnit spy in plan.Neutrals.Where(n => n.Kind == NeutralKind.Spy && n.Tag != null && tags.Contains(n.Tag)))
            {
                string by = spy.SideId == engagement.PlayerSideId ? engagement.EnemySideId : engagement.PlayerSideId;
                // ((1.0.1, game master takeover, package 6, row 49) Nothing to a side the game master owns: Economy.Pays.)
                int points = Economy.Pays(_state, by) ? SpyShips.PointsFor(by == engagement.PlayerSideId) : 0;
                _state.Points[by] = _state.PointsOf(by) + points;
                _state.Renown[by] = _state.RenownOf(by) + SpyShips.Renown;
                // (By its nation, "A Soviet spy ship", not its side's name "Soviet Union / China".)
                string what = $"A {(string.IsNullOrEmpty(spy.Nation) ? _state.Definition.Side(spy.SideId)?.name ?? "enemy" : spy.Nation)} spy ship ({_catalog.DisplayName(spy.UnitIni)})";
                BattleReport report = _state.Reports.LastOrDefault(r => r.EngagementId == engagement.Id);
                if (report?.Sides.TryGetValue(by, out SideResult side) == true)
                {
                    side.Points += points;
                    side.Renown += SpyShips.Renown;
                }
                report?.Airliners.Add($"{what} sunk: +{points} points{renownToo}");
                _state.Tell(engagement.PlayerSideId, by == engagement.PlayerSideId
                        ? $"{what} shadowing the battle {Where(engagement.Point)} was sunk: +{points} points{renownToo}."
                        : $"Our spy ship shadowing the battle {Where(engagement.Point)} was sunk.",
                    MessageKind.Battle, MessageLevel.Notice, engagement.Point);
            }
        }

        // "85 nm from Sasebo"
        public string Where(GeoPoint point) => CampaignLogs.Place(_state, point);

        // (0.25, Batch 10) A battle as the campaign's log names it (CampaignLogs): "Battle", "Our landing at Chinhae", "Enemy landing:
        // battle on the approach to Sasebo", "(auto-resolved)" after it when it was.
        private string LogName(Engagement engagement, bool autoResolved)
        {
            Landing landing = engagement.Landing;
            string at = landing == null ? null : _state.Base(landing.BaseId)?.name ?? "a base";
            string whose = landing == null ? null : _state.IsPlayerSide(landing.AttackerSideId) ? "Our" : "Enemy";
            string name = landing == null ? "Battle"
                // ((Rework I5) The battle for a beach.)
                : landing.BeachCellId != null ? $"{whose} landing: battle for the beach {Invasions.At(Invasions?.BeachName(Invasions.Fronts?.Map?.Cell(landing.BeachCellId)) ?? "a beach")}"
                // ((Rework I4) The battle ashore at the port.)
                : landing.Ashore ? $"{whose} landing: battle ashore at {at}"
                : landing.Beach ? $"{whose} landing: battle off the beaches of {at}"
                : landing.Approach ? $"{whose} landing: battle on the approach to {at}"
                : $"{whose} landing at {at}";
            return autoResolved ? $"{name} (auto-resolved)" : name;
        }
    }
}

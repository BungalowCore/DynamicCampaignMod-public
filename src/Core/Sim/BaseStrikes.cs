using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Air strikes on bases (0.22: both sides, air bases and ports; a simple airfield strike that damages runways
    // (readiness penalty) and kills parked airframes by ratio, ships in port with a small chance of being hit; the aircraft need
    // an appropriate loadout, it is only auto-resolved, and no contact is created unless the AI intercepts it before it
    // reaches the port; the B-52s, F-111Cs and A-6Es had no land targets):
    // - a flight in the air with a strike loadout (StrikeLoadout: Strike, StrikeHeavy, StrikePrecision... and LandAttack: the
    //   B-52's and the Backfire's strike loads too) and weapons aboard that hit targets ashore is sent at an enemy airfield,
    //   port or naval base within its reach (there and home on its fuel, its reserve kept: Refused): the MISSION panel's Strike a
    //   base (Missions.StrikeBase), the AI's before its landings and now and then (Commander.StrikeBases); (0.25: base strikes
    //   from carriers are allowed) the player's carrier flights too, armed from her magazine, home to her (Refused);
    // - it flies there as any flight does: met on its way (fighters sent at it, a patrol; (rework G7) a group at sea no longer, the player's
    //   strikes no more than the enemy's: Battles.CanMeet) it makes an ordinary
    //   contact, fought or auto-resolved; over the base (OverNm) the strike is resolved here, at once, without a battle:
    //   1. (aircraft that reach the base without being intercepted strike it successfully and take no losses, except
    //      that the SAM sites now fire, within the same limits) each SAM site
    //      over it (SamSitesOver: the place's, and its holder's others whose reach covers it; listed in the report;
    //      the other land units never fire at a strike)
    //      fires at the raiders on their way in as its system does ((1.0.1 package 7) BaseStrikes.Defence; a flat 4 % before) (scored as a battle's
    //      loss; the AI's strikes learn of it, SideAiState.StrikeLosses);
    //   2. its weight: the warhead Power of all that the raiders through carry for targets ashore (more and heavier aircraft,
    //      more weight). A place's strikes add up over WindowHours
    //      (CampaignState.StrikesTaken, from the first: split flights had beaten one big strike, and a lone B-52
    //      killed a third of a field's aircraft), so splitting a strike gains nothing:
    //   3. the runway of each airfield of the place (Invasions.Place) is out for 0 to RunwayMaxHours by the
    //      window's weight against FullPower (no 12 h floor), extended, never beyond RunwayMaxHours from now: aircraft there take RunwayFactor
    //      times as long to arm and to turn round (TurnaroundFactor);
    //   4. of its parked aircraft (ready or in maintenance; 1985 fields had hardened shelters) the window destroys at most
    //      ParkedMost × weight / (weight + ParkedHalf): each strike the chance that brings it to the window's share, from what
    //      the window's strikes before destroyed;
    //   5. of its ships in port the window hits ShipHit × weight / FullPower (ShipHit at most; one roll a
    //      strike before, so splitting it multiplied the hits), each strike the chance that brings it to the window's share:
    //      ShipDamage more damage, sunk once it reaches its whole; convoys' merchants and an AI convoy's escort count as at sea
    //      (Battles.Rewards: Scoring.MerchantShare, halved again for each convoy hit within the day); a carrier of ours sunk is
    //      alerted as in a battle (Battles.CarriersLost);
    //   6. (rework N5) a strike of 200 or more destroys up to 10 % of its place's stock, and cuts a depot's output to its lanes 25 % for 2
    //      days, stacking to 75 % (Sim/Lanes/DepotStrikes);
    // - the flight's strike weapons are spent and it goes home. Points and renown as for a battle's losses (Scoring; the
    //   window's strikes after the first earn RepeatRenownShare of the renown, as an AI patrol station's), a battle report
    //   (BattleReport.Strike) and messages to both sides, and the battle's bookkeeping (Battles.Struck: the Admiralty's
    //   orders, troops lost at sea). The AI remembers its strikes' losses on the way (SideAiState.StrikeLosses, Battles.Rewards). Seeded by the flight, the
    //   base and the minute.
    // - (0.23: aircraft striking a base strike from where they can release their weapons, and the
    //   weapons are visible on the map travelling to the target; just inside weapon range, no cap) a flight whose weapons
    //   for targets ashore are all stand-off missiles (StandOff) lets them go from its release (ReleaseNm: ReleaseShare of their
    //   range, never inside their minimum; a B-52G's CALCMs some 610 nm out) instead of over the base; bombs still drop over it.
    //   Its missiles fly on as salvos (Release: CampaignState.Salvos, one a weapon, at its speed, on the map: the enemy's seen as
    //   its flights are, Intel/SalvoView) and the flight turns home (an AI strike's escorts with it, AirMissionTask). Over the
    //   base a salvo is resolved as a strike (Arrive; base defences on arrival): its SAM sites fire at the missiles only
    //   (as their systems do, BaseStrikes.Defence: one shot down taking its Power off the weight; the shooters too when they launch within reach), the rest hit as above (2 to 5); an AI side
    //   keeps off a field that shot down a raider's worth of them.
    // - (rework N5b) ships and submarines fire land-attack missiles at a base in their reach too, as salvos resolved the same way
    //   (BaseStrikes.Ships.cs: Fire).
    internal sealed partial class BaseStrikes
    {
        public const double OverNm = 5;
        // (0.23: just inside weapon range, with no cap) A stand-off missile's release: this share of its range, never
        // inside its minimum; within ReleaseSlackNm of it a flight lets go (a course flown by lat/lon steps ends a little off it). A
        // missile whose file gives no speed flies at UsualMissileKnots.
        public const double ReleaseShare = 0.9, ReleaseSlackNm = 1, UsualMissileKnots = 500;
        // ((Hours from 0 by weight) No 12 h floor any more: RunwayHours runs from 0 to RunwayMaxHours
        // by the window's weight against FullPower.)
        public const double FullPower = 1000, RunwayMaxHours = 48, RunwayFactor = 2;
        // ((Heavy strikes destroy more parked aircraft) Was 0.15 and 800 (3.2 % at 200, 8.3 % at
        // 1,000, 12.5 % at 4,000). The same form, the share now about 3.1 % at 200, 11.8 % at 1,000, 25 % at 4,000, never 40 %.)
        public const double ParkedMost = 0.4, ParkedHalf = 2400, ShipHit = 0.15, ShipDamage = 0.3;
        public const double WindowHours = 24, RepeatRenownShare = 0.5;
        // (0.22: 3-5 % per SAM site per aircraft, SamShotShare 0.04 each site at each raider. Gone with
        // 1.0.1 package 7's realistic SAMs: BaseStrikes.Defence.)

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly AirOperations _air;
        private readonly Invasions _invasions;
        private readonly Battles _battles;

        // (Rework N5) A strike that counted changed stocks and a depot's output: the lanes' flow worked out again (LaneFlow.Invalidate,
        // set by CampaignSim once the flow is made).
        public Action Struck;

        // ((Rework G7) A strike over its base, aircraft or salvo, after its Wreck, whatever got through (the Admiralty's land strike orders:
        // Battles.Fought gives neither the base nor the weight, and fires on a strike shot down to the last).)
        public event Action<StrikeLanded> Landed;

        public BaseStrikes(CampaignState state, IUnitCatalog catalog, AirOperations air, Invasions invasions, Battles battles)
        {
            _state = state;
            _catalog = catalog;
            _air = air;
            _invasions = invasions;
            _battles = battles;
        }

        // (0.22: a strike is stopped only by meeting it on its way, so the player must know it is
        // coming) An enemy strike flying at one of the player's bases (the AI's Strike a base, MissionKind.StrikeBase), once the
        // player's side sees it (under the fog, a fresh contact; without it, at once): an alert, once a flight ("Raid inbound"),
        // with where it is, what it is and when it gets there, so that fighters can be sent at it. It makes no contact by itself
        // (no contact unless intercepted). CampaignState.RaidsWarned keeps the flights told of.
        public void WarnRaids()
        {
            string player = _state.PlayerSideId;
            if (player == null)
                return;
            _state.RaidsWarned.RemoveWhere(id => !_state.Flights.Any(f => f.Id == id));
            foreach (Flight raid in _state.Flights.Where(f => f.SideId != player && f.Mission?.Kind == MissionKind.StrikeBase && !f.Returning))
            {
                BaseDefinition target = _state.Base(raid.Mission.BaseId);
                if (target == null || _state.OwnerOf(target.id) != player || _state.RaidsWarned.Contains(raid.Id))
                    continue;
                if (!RaidSeen(_state, player, raid.Id, out Contact seen))
                    continue;
                _state.RaidsWarned.Add(raid.Id);
                GeoPoint at = _state.Position(target);
                double nm = GeoPoint.DistanceNm(raid.Position, at);
                string what = seen == null || seen.Identified ? $"{raid.Airframes.Count} {_catalog.Aircraft(raid.UnitIni).DisplayName}" : $"{Math.Max(1, seen.Count)} aircraft";
                string eta = raid.SpeedKnots > 0 ? $", over it about {TimeText.At(_state.Now.AddHours(nm / raid.SpeedKnots), _state.Now)}" : "";
                // (A strike that arrives is no longer unopposed: its SAM sites now fire, SamsOver.)
                int sams = SamsOver(target);
                // ((1.0.1 package 7, SAMs "real") What the sites may do, by the defence model (ExpectedLosses), once the raid is identified.)
                bool known = seen == null || seen.Identified;
                string Sites() => $"its {sams} SAM site{(sams == 1 ? "" : "s")} fire{(sams == 1 ? "s" : "")}";
                string over = sams == 0 ? "no SAM site defends it"
                    : known ? $"over it only {Sites()} ({ExpectedText(ExpectedLosses(target, raid.Position, raid.UnitIni, raid.LoadoutName, raid.Airframes.Count), raid.Airframes.Count)})"
                    : $"over it only {Sites()}";
                string meet = "on the way";
                // (0.23) A stand-off raid: when and how far out it launches, and when its missiles are over the base.
                var (release, nearest) = ReleaseOf(raid);
                if (release > OverNm)
                {
                    GeoPoint launch = LaunchPoint(at, raid.Position, release, nearest);
                    double launchNm = GeoPoint.DistanceNm(launch, at), toLaunch = raid.SpeedKnots > 0 ? GeoPoint.DistanceNm(raid.Position, launch) / raid.SpeedKnots : 0;
                    double missileKnots = LandWeapons(raid.Weapons, _catalog).Min(w => SpeedOf(w));
                    eta = $": it launches its missiles about {TimeText.At(_state.Now.AddHours(toLaunch), _state.Now)}, {launchNm:N0} nm out, over it about "
                          + TimeText.At(_state.Now.AddHours(toLaunch + launchNm / missileKnots), _state.Now);
                    over = sams == 0 ? "no SAM site defends it"
                        : known ? $"{Sites()} at the shooters if they launch within reach ({ExpectedText(ExpectedLosses(target, raid.Position, raid.UnitIni, raid.LoadoutName, raid.Airframes.Count), raid.Airframes.Count)}), then at the missiles"
                        : $"{Sites()} at the missiles";
                    meet = "before they launch";
                }
                // (Its own pause box, ModOptions.PauseOnRaids: a separate raid pause option.)
                // ((Rework M1a) In Career, a raid on a base outside the player's command: a routine line in the log, no alert,
                // no stop. ((1.0.5, B1: met in strength) No longer "Outside your command: its commanders meet it.": who
                // went, or why nobody could, is its commanders' own line, Commander.MeetRaidOnBase.)
                string text = $"Raid inbound: {what} heading for {target.name}, {nm:N0} nm off{eta}.";
                // ((1.0.3, A6) Nor one where units of his command lie: Career.HisAt.)
                if (!Career.HisAt(_state, target.id))
                {
                    _state.Tell(player, text, MessageKind.Air, MessageLevel.Routine, raid.Position);
                    continue;
                }
                // ((1.0.5, B1) Already met (its commanders' interception, an alert line of his: AlertRaidsMet): no "Send
                // fighters", only what the SAM sites do; the alert and its stop as ever. ((B2 step 0) "Its 3 SAM sites fire over it (...).", not
                // "Over it its 3 SAM sites fire (...).")
                static string Upper(string s) => char.ToUpperInvariant(s[0]) + s.Substring(1);
                string told = _state.AlertRaidsMet.Contains(raid.Id)
                    ? $"{text} {(over.StartsWith("over it only ") ? Upper(Sites()) + " over it" + over.Substring("over it only ".Length + Sites().Length) : Upper(over))}."
                    : $"{text} Send fighters to meet them {meet}: {over}.";
                _state.Tell(player, told, MessageKind.Air, MessageLevel.Alert, raid.Position).Stops(FastForwardStop.RaidInbound).Raid = true;
            }

            // (0.23; seen as the enemy's flights are) An enemy salvo at one of the player's bases, once the player's side
            // knows of it (without the fog, as it is launched; under it, once its sensors see it: Salvo.Sighting): "Missiles inbound",
            // once a salvo (Salvo.Told), with what (its weapon once identified), how far off and when over the base, and its SAM sites.
            foreach (Salvo salvo in _state.Salvos.Where(s => s.SideId != player && !s.Told && SalvoView.Known(_state, s)))
            {
                BaseDefinition target = _state.Base(salvo.BaseId);
                if (target == null || _state.OwnerOf(target.id) != player)
                    continue;
                salvo.Told = true;
                GeoPoint at = _state.Position(target), from = salvo.Sighting?.Position ?? salvo.Position;
                string what = salvo.Sighting?.Identified == false ? $"{salvo.Sighting.Count} missiles" : $"{salvo.Count} {_catalog.AmmoName(salvo.Weapon)}";
                string over = TimeText.At(_state.Now.AddHours(salvo.SpeedKnots > 0 ? GeoPoint.DistanceNm(from, at) / salvo.SpeedKnots : 0), _state.Now);
                string where = salvo.LaunchedAt == _state.Now
                    ? $"{what} launched at {target.name} from {GeoPoint.DistanceNm(salvo.LaunchedFrom, at):N0} nm, over it about {over}"
                    : $"{what} {GeoPoint.DistanceNm(from, at):N0} nm from {target.name}, over it about {over}";
                int sams = SamsOver(target);
                // ((Rework M1a) In Career, at a base outside the player's command: a routine line, no stop. ((1.0.3, A6) Not where
                // units of his lie: Career.HisAt.)
                if (!Career.HisAt(_state, target.id))
                {
                    _state.Tell(player, $"Missiles inbound: {where}. Outside your command.", MessageKind.Air, MessageLevel.Routine, from);
                    continue;
                }
                _state.Tell(player, $"Missiles inbound: {where}. " + (sams == 0 ? "No SAM site defends it."
                                        : $"Its {sams} SAM site{(sams == 1 ? "" : "s")} fire{(sams == 1 ? "s" : "")} at them as they arrive"
                                          + (salvo.Sighting?.Identified == false ? "." : $" ({ExpectedText(ExpectedMissilesDown(target, salvo.LaunchedFrom, salvo.Weapon, salvo.Count), salvo.Count)}).")),
                    MessageKind.Air, MessageLevel.Notice, from).Stops(FastForwardStop.RaidInbound);
            }
        }

        // Whether `player`'s side sees an enemy flight as WarnRaids tells of it: the fog off, or a contact of his side seen now and not held as
        // a datum ((Rework O3) ContactMarkers.HeldAsDatum); `seen` that contact (null with the fog off). ((1.0.5, B1) Also
        // what the commanders' line on a raid on a base reads: Commander.MeetRaidOnBase.)
        internal static bool RaidSeen(CampaignState state, string player, int raidId, out Contact seen)
        {
            seen = null;
            if (!state.Definition.fogOfWar)
                return true;
            SideIntel intel = state.IntelOf(player);
            return intel.Contacts.TryGetValue(raidId, out seen) && intel.Sees(raidId, state.Now) && !ContactMarkers.HeldAsDatum(intel, raidId);
        }

        // The SAM sites defending a base against a strike (in range by their ranges): those of its place
        // standing (Invasions.DefendersOf, SAM sites only: not anti-aircraft guns), and those of its holder's other places whose
        // reach (Invasions.LandReachNm) covers it.
        public int SamsOver(BaseDefinition b) => SamSitesOver(b).Count;

        // Those SAM sites, each with the base it stands at (the strike's report lists them; the base's
        // other land units, which never fire at a strike, are no longer listed).
        public List<(string Unit, BaseDefinition At)> SamSitesOver(BaseDefinition b)
        {
            var sites = new List<(string Unit, BaseDefinition At)>();
            string holder = b == null ? null : _state.OwnerOf(b.id);
            if (holder == null)
                return sites;
            var place = new HashSet<string>(_invasions.Place(b).Select(x => x.id));
            sites.AddRange(SamsFiringAt(b).Select(u => (u, b)));
            AddSamsReaching(sites, _state.Position(b), holder, place);
            return sites;
        }

        // ((Rework G10) A place's SAM sites that can fire: none while a strike on its SAM site has them silent, LandSites.SamsSilent.)
        private IEnumerable<string> SamsFiringAt(BaseDefinition b) => LandSites.SamsSilent(_state, b) ? Enumerable.Empty<string>() : SamsStandingAt(b);

        private IEnumerable<string> SamsStandingAt(BaseDefinition b) => _invasions.DefendersOf(b).Where(Invasions.SamSite);

        // ((Rework G7: the bases' SAMs defend the site) The SAM sites of `holder`'s places whose reach covers a point: a land site's. (No free wins:
        // four Tomahawks had landed unopposed on a site beyond every SAM, and most key cities are) With none in reach, the SAMs of its nearest place that has any: never easier than any base.
        // ((Rework G10) Silent or not: a place silenced answers with nothing, as the order promised, and the next place's SAMs, however far off, don't stand in for it.)
        public List<(string Unit, BaseDefinition At)> SamSitesOver(GeoPoint at, string holder)
        {
            var sites = new List<(string Unit, BaseDefinition At)>();
            if (holder == null)
                return sites;
            AddSamsReaching(sites, at, holder, new HashSet<string>(), nearestOfPlace: true);
            if (sites.Count > 0)
                return sites;
            foreach (BaseDefinition place in _state.Definition.bases.Where(x => _state.OwnerOf(x.id) == holder).OrderBy(x => GeoPoint.DistanceNm(_state.Position(x), at)).ThenBy(x => x.id, StringComparer.Ordinal))
            {
                if (!SamsStandingAt(place).Any())
                    continue;
                sites.AddRange(SamsFiringAt(place).Select(u => (u, place)));
                break;
            }
            return sites;
        }

        // Those of each of `holder`'s places but `place`, one look a place, whose reach (Invasions.LandReachNm) covers `at`. (`nearestOfPlace`: measured from whichever base of the
        // place stands nearer, a place's port and field being up to some tens of nm apart: a land site beside the field is within its SAMs whichever is listed first.)
        private void AddSamsReaching(List<(string Unit, BaseDefinition At)> sites, GeoPoint at, string holder, HashSet<string> place, bool nearestOfPlace = false)
        {
            var counted = new HashSet<string>(place);
            foreach (BaseDefinition other in _state.Definition.bases.Where(x => !place.Contains(x.id) && _state.OwnerOf(x.id) == holder))
            {
                if (!counted.Add((_state.Definition.ColocatedPort(other) ?? other).id))
                    continue;
                double nm = GeoPoint.DistanceNm(_state.Position(other), at);
                if (nearestOfPlace && (_state.Definition.ColocatedAirfield(other) ?? _state.Definition.ColocatedPort(other)) is BaseDefinition partner)
                    nm = Math.Min(nm, GeoPoint.DistanceNm(_state.Position(partner), at));
                sites.AddRange(SamsFiringAt(other).Where(u => Invasions.LandReachNm(u).AawNm >= nm).Select(u => (u, other)));
            }
        }

        // A place's share of parked aircraft destroyed for a window's weight.
        public static double ParkedShare(double weight) => weight <= 0 ? 0 : ParkedMost * weight / (weight + ParkedHalf);

        // The runway's hours out for a window's weight.
        // (In proportion from 0: a token strike an hour or two, a full window's weight RunwayMaxHours.)
        public static double RunwayHours(double weight) => weight <= 0 ? 0 : RunwayMaxHours * Math.Min(1, weight / FullPower);

        // ((Rework G7) The window's weight that puts a runway out for `hours`: RunwayHours the other way round.)
        public static double WeightForRunway(double hours) => hours / RunwayMaxHours * FullPower;

        // ((Rework G7) The hours the runway of a base's place is still out; 0 when it isn't.)
        public static double RunwayHoursLeft(CampaignState state, BaseDefinition b) => RunwayOutUntil(state, b) is DateTime until ? (until - state.Now).TotalHours : 0;

        // A place's window (its strikes within WindowHours of the first, by its port's id, else its own: CampaignState.StrikesTaken):
        // the one open, else a new one from now; those closed forgotten. (0.23) A field hit in a battle counts in it too
        // (BattleFields.RunwayOut).
        public static BaseStrikeWindow Window(CampaignState state, BaseDefinition b)
        {
            string key = (state.Definition.ColocatedPort(b) ?? b).id;
            if (!state.StrikesTaken.TryGetValue(key, out BaseStrikeWindow window) || (state.Now - window.Since).TotalHours >= WindowHours)
                state.StrikesTaken[key] = window = new BaseStrikeWindow { Since = state.Now };
            foreach (string old in state.StrikesTaken.Where(w => (state.Now - w.Value.Since).TotalHours >= WindowHours).Select(w => w.Key).ToList())
                state.StrikesTaken.Remove(old);
            return window;
        }

        // A field's runway out for `hours` from now, extended (a later end it had kept): the hours it is out now.
        public static double RunwayOutFor(CampaignState state, BaseDefinition field, double hours)
        {
            DateTime until = state.Now.AddHours(hours);
            if (!state.RunwayDamagedUntil.TryGetValue(field.id, out DateTime was) || was < until)
            {
                state.RunwayDamagedUntil[field.id] = until;
                return hours;
            }
            return (was - state.Now).TotalHours;
        }

        // A loadout made to strike targets ashore (Strike/StrikeHeavy/StrikePrecision/LandAttack; any Strike...).
        public static bool StrikeLoadout(string loadout) =>
            !string.IsNullOrEmpty(loadout) && (loadout.StartsWith("Strike", StringComparison.OrdinalIgnoreCase) || loadout.StartsWith("LandAttack", StringComparison.OrdinalIgnoreCase));

        // ((Rework G10: CAS loadouts count as strike loadouts for front support) A loadout that can go on a front: a strike one, or a CAS one. Base strikes keep StrikeLoadout.)
        public static bool FrontLoadout(string loadout) => StrikeLoadout(loadout) || !string.IsNullOrEmpty(loadout) && loadout.StartsWith("CAS", StringComparison.OrdinalIgnoreCase);

        // How much longer aircraft at a field take to arm and to turn round: RunwayFactor while its runway is out, else 1.
        public static double TurnaroundFactor(CampaignState state, string baseId) =>
            baseId != null && state.RunwayDamagedUntil.TryGetValue(baseId, out DateTime until) && until > state.Now ? RunwayFactor : 1;

        // (0.22: the damage showed only in AIR OPS's subtitle) Until when the runway of a
        // base's place (it and the airfield or port beside it) is out, the latest; null when it isn't.
        public static DateTime? RunwayOutUntil(CampaignState state, BaseDefinition b)
        {
            if (b == null)
                return null;
            DateTime? until = null;
            foreach (BaseDefinition x in new[] { b, state.Definition.ColocatedAirfield(b) ?? state.Definition.ColocatedPort(b) })
                if (x != null && state.RunwayDamagedUntil.TryGetValue(x.id, out DateTime end) && end > state.Now && (until == null || end > until))
                    until = end;
            return until;
        }

        // (0.24.1, B1: while a runway is out nothing launches from it: manual launches, strikes, alert lines, reliefs, battle sorties,
        // the AI's strikes and intercepts; landing there, arming and maintenance go on) Whether the runway of the field a squadron is
        // based at is out now. The one test every launch path goes through (AirOperations.LaunchRefused, Battles.FieldInReach,
        // Commander.LoadoutFor, AlertLines.Send). A carrier's deck is no field runway: her flights carry a CarrierHullId, not a field's
        // squadron, and are never asked.
        public static bool RunwayOut(CampaignState state, string fieldId) => fieldId != null && RunwayOutUntil(state, state.Base(fieldId)) != null;

        // (Rework C3: land airfields close only in a typhoon, no launches there, the same rules for the AI) A field nothing takes off
        // from now: its runway out, or closed by a typhoon (CampaignState.WeatherClosesField: Sim/WeatherEffects). What the launch paths that
        // asked RunwayOut ask (Battles' sorties into a contact, the AI's planning and its launches, the alert lines), so a closed field is
        // treated as a runway out is, never planned from nor sending sorties; AirOperations.LaunchRefused says which, with its own text.
        public static bool Grounded(CampaignState state, string fieldId) => RunwayOut(state, fieldId) || fieldId != null && state.WeatherClosesField?.Invoke(fieldId) == true;

        // "Runway out until 5 Jun 02:00Z" (the tooltip of a greyed launch button, the reason a launch is refused), or null when it isn't out.
        public static string RunwayOutText(CampaignState state, string fieldId) =>
            fieldId != null && RunwayOutUntil(state, state.Base(fieldId)) is DateTime until ? $"Runway out until {TimeText.At(until, state.Now)}" : null;

        // "RUNWAY OUT until 5 Jun 02:00Z" (the chip in AIR OPS and on the base screen), or null.
        public static string RunwayChip(CampaignState state, BaseDefinition b) =>
            RunwayOutUntil(state, b) is DateTime until ? $"RUNWAY OUT until {TimeText.At(until, state.Now)}" : null;

        // Why the flight can't strike `b` now (null: it can): the base the enemy's, a strike loadout with weapons for targets
        // ashore aboard, there and home to its field (a carrier's flight: to her place now, 0.25) on its fuel with its reserve kept.
        // (0.23) "There" is where it
        // lets go: its launch point for stand-off missiles (LaunchPoint), the base for bombs.
        public string Refused(Flight flight, BaseDefinition b)
        {
            // ((1.0.4) Or the stand-in of one still on the ground: Missions.Ground.)
            if (!_state.LiveFlight(flight))
                return "That flight has landed.";
            string owner = b == null ? null : _state.OwnerOf(b.id);
            if (owner == null || owner == flight.SideId)
                return $"{b?.name ?? "That"} is not the enemy's.";
            // (0.25: base strikes from carriers are allowed, reversing 0.24's "no base strikes" from a deck) A carrier's flight
            // strikes as a field's: its weapons were drawn from her magazine as it armed (CarrierAir.Prepare), its home is her place now
            // (AirOperations.HomeOf: there and back to her, below; she may sail meanwhile and it homes on her, AimAtCarrier), and Strike
            // and Release send it back to land aboard her; raiders shot down are lost from her wing (Aboard + Aloft + Lost == Full). Her
            // gone (sunk: CarrierAir.LoseFlights takes it with her), it has no home: refused.
            if (flight.CarrierHullId != 0 && _air.HomeOf(flight) == null)
                return $"{flight.Name}'s carrier is gone.";
            if (!StrikeLoadout(flight.LoadoutName))
                return $"{flight.Name} flies {flight.LoadoutName}: a strike on a base needs a strike loadout (Strike, StrikeHeavy, StrikePrecision, LandAttack).";
            if (!flight.Weapons.Any(w => w.Value > 0 && Land(w.Key)))
                return $"{flight.Name} has nothing left to strike a base with.";
            Home home = _air.HomeOf(flight);
            var (release, nearest) = ReleaseOf(flight);
            GeoPoint at = LaunchPoint(_state.Position(b), flight.Position, release, nearest);
            double way = GeoPoint.DistanceNm(flight.Position, at) + (home == null ? 0 : home.DistanceNm(at));
            double fuel = flight.FuelNm - AirOperations.ReserveNm(flight);
            if (way > fuel)
                return release > OverNm
                    ? $"{b.name} is out of {flight.Name}'s reach: {way:N0} nm to where it launches its missiles ({release:N0} nm out) and home, fuel for {Math.Max(0, fuel):N0}."
                    : $"{b.name} is out of {flight.Name}'s reach: {way:N0} nm there and home, fuel for {Math.Max(0, fuel):N0}.";
            return null;
        }

        // (0.23) A missile for targets ashore let go short of the base: its ReleaseShare of range beyond OverNm. Bombs,
        // rockets, guns and short missiles are let go over it.
        public static bool StandOff(WeaponSpec weapon) => weapon != null && weapon.Missile && weapon.RangeNm * ReleaseShare > OverNm;

        // The weapons for targets ashore of a load (a flight's, a loadout's).
        public static List<WeaponSpec> LandWeapons(IEnumerable<KeyValuePair<string, int>> weapons, IUnitCatalog catalog) =>
            weapons.Where(w => w.Value > 0).Select(w => catalog.Weapon(w.Key)).Where(w => w?.Land == true).ToList();

        // How far from the base they are let go: over it (OverNm) with anything but stand-off missiles among them (bombs drop over
        // the target); else the nearest of the missiles' ReleaseShare of their range, never inside each one's minimum.
        public static double ReleaseNm(IEnumerable<WeaponSpec> land)
        {
            List<WeaponSpec> weapons = land.ToList();
            return weapons.Count == 0 || weapons.Any(w => !StandOff(w)) ? OverNm : Math.Max(OverNm, weapons.Min(w => Math.Max(w.MinRangeNm, ReleaseShare * w.RangeNm)));
        }

        // The nearest to the base stand-off missiles may be let go (the largest of their minimums, never beyond their release);
        // 0 over it.
        public static double NearestNm(IEnumerable<WeaponSpec> land)
        {
            List<WeaponSpec> weapons = land.ToList();
            double release = ReleaseNm(weapons);
            return release <= OverNm ? 0 : Math.Min(release, weapons.Max(w => w.MinRangeNm));
        }

        // A load's release and nearest (a flight's weapons, a loadout's).
        public static (double Release, double Nearest) ReleaseOf(IEnumerable<KeyValuePair<string, int>> weapons, IUnitCatalog catalog)
        {
            List<WeaponSpec> land = LandWeapons(weapons, catalog);
            return (ReleaseNm(land), NearestNm(land));
        }

        public (double Release, double Nearest) ReleaseOf(Flight flight) => ReleaseOf(flight.Weapons, _catalog);

        // Whether a flight at `at` lets its stand-off missiles go at `target` now: within its release (ReleaseSlackNm over), not
        // inside its nearest.
        public static bool Releases(GeoPoint target, GeoPoint at, double releaseNm, double nearestNm)
        {
            double nm = GeoPoint.DistanceNm(at, target);
            return nm <= releaseNm + ReleaseSlackNm && nm >= nearestNm;
        }

        // Where a flight at `from` lets go at `target`: over it for bombs; for stand-off missiles where it is when it releases there
        // (Releases), else on its line from the target: at its release coming in, just beyond its nearest going out (a flight left
        // inside it, after a battle).
        public static GeoPoint LaunchPoint(GeoPoint target, GeoPoint from, double releaseNm, double nearestNm)
        {
            if (releaseNm <= OverNm)
                return target;
            if (Releases(target, from, releaseNm, nearestNm))
                return from;
            double nm = GeoPoint.DistanceNm(from, target);
            return GeoPoint.Offset(target, GeoPoint.BearingDeg(target, from), nm > releaseNm ? releaseNm : Math.Min(releaseNm, nearestNm + 2 * ReleaseSlackNm));
        }

        // A missile's speed on the map: its file's, else UsualMissileKnots.
        private static double SpeedOf(WeaponSpec weapon) => weapon.SpeedKnots > 0 ? weapon.SpeedKnots : UsualMissileKnots;

        private sealed class Raider
        {
            public Airframe Airframe;
            public readonly List<double> Rounds = new List<double>();
        }

        private bool Land(string ammo) => _catalog.Weapon(ammo)?.Land == true;

        // ((Rework G7: a site's strike makes a report as a base strike does, NewPlan and Score generalised rather than copied) What a strike or a salvo is
        // aimed at: a base, or a land site (its order). Holder null: no longer the enemy's to strike; Seed: the base's index or the order's id, for the strike's draws.)
        private sealed class StrikeAim
        {
            public BaseDefinition Base;
            public AdmiraltyOrder Site;
            public GeoPoint At;
            public string Name, Holder;
            public int Seed;
        }

        private StrikeAim Aim(BaseDefinition b) => new StrikeAim
        {
            Base = b, At = b == null ? default : _state.Position(b), Name = b?.name ?? "the base", Holder = b == null ? null : _state.OwnerOf(b.id), Seed = _state.Definition.bases.IndexOf(b),
        };

        // The SAM sites over what it is aimed at.
        private List<(string Unit, BaseDefinition At)> SamSitesOver(StrikeAim aim) => aim.Base != null ? SamSitesOver(aim.Base) : SamSitesOver(aim.At, aim.Holder);

        // The strike of `flight` on `b`, over it now: resolved and applied (see the class comment); what it did, as told.
        public string Strike(Flight flight, BaseDefinition b) => StrikeAt(flight, Aim(b));

        private string StrikeAt(Flight flight, StrikeAim aim)
        {
            BaseDefinition b = aim.Base;
            string attacker = flight.SideId, defender = aim.Holder;
            var rng = new Random(unchecked(flight.Id * 7919 + aim.Seed * 104729 + (int)(_state.Now.Ticks / TimeSpan.TicksPerMinute)));

            // Its aircraft, each with its share of the weapons for targets ashore.
            int n = Math.Max(1, flight.Airframes.Count);
            var raiders = flight.Airframes.Select(a => new Raider { Airframe = a }).ToList();
            foreach (var weapon in flight.Weapons.Where(w => w.Value > 0).ToList())
            {
                WeaponSpec spec = _catalog.Weapon(weapon.Key);
                if (spec?.Land != true)
                    continue;
                int each = (int)Math.Ceiling(weapon.Value / (double)n), left = weapon.Value;
                foreach (Raider raider in raiders)
                    for (int i = 0; i < each && left > 0; i++, left--)
                        raider.Rounds.Add(Math.Max(1, spec.Power > 0 ? spec.Power : WeaponSpec.UsualPower(spec.Category)));
            }

            // 1. (Aircraft that reach the base without being intercepted strike it successfully and take no losses, except
            // 3-5 % per SAM site per aircraft) The SAM sites defending the place (SamSitesOver: its own and those of its side's other bases whose reach
            // covers it; the report lists them, not the batteries and ground units, which never fire at it)
            // each had SamShotShare to shoot down each raider before it lets go: lost, scored as a battle's loss (the AI's strikes
            // learn of it: StrikeLosses, Battles.Rewards).
            // ((1.0.1 package 7, realistic SAMs) Each site fires as its system does (BaseStrikes.Defence): engaged on the way in, over the
            // target (it lets go over it), at its height and speed; it was SamShotShare a site a raider.)
            List<(string Unit, BaseDefinition At)> samSites = SamSitesOver(aim);
            int sams = samSites.Count;
            AircraftSpec raiderSpec = _catalog.Aircraft(flight.UnitIni);
            LoadoutSpec raiderLoad = raiderSpec?.Loadouts.Count > 0 ? raiderSpec.Loadout(flight.LoadoutName) : null;
            double raiderFt = AttackAltitudeFt(raiderSpec, standOff: false);
            // (Its way in: over the target now, it came along the bearing it is on from the target (its field's with none), PathNm of it.)
            GeoPoint home = _state.Squadron(flight.SquadronId) is Squadron sq && _state.Base(sq.BaseId) is BaseDefinition field ? _state.Position(field) : flight.Position;
            double inBearing = GeoPoint.DistanceNm(aim.At, flight.Position) > 0.5 ? GeoPoint.BearingDeg(aim.At, flight.Position) : GeoPoint.BearingDeg(aim.At, home);
            GeoPoint inFrom = GeoPoint.Offset(aim.At, inBearing, PathNm);
            double inKnots = flight.SpeedKnots > 0 ? flight.SpeedKnots : raiderSpec?.CruiseKnots ?? 450;
            List<SiteFire> fires = SitesFire(samSites, aim.At, inFrom, OverNm, inKnots, raiderFt, p => PkAtAircraft(p, _catalog, raiderSpec, raiderLoad, raiderFt));
            bool[] shotDown = Resolve(fires, raiders.Count, rng, out _);
            // ((1.0.3, B1, "1. Log, then tune") The SAMs' fire at it, in the game's log.)
            LogSams($"air strike by {flight.Name} ({raiders.Count} × {flight.UnitIni}, {flight.LoadoutName ?? "?"}, over the target)", aim, attacker, raiders.Count, shotDown.Count(d => d),
                    samSites, fires, aim.At, inFrom, OverNm, inKnots, raiderFt, p => PkNoteAtAircraft(p, raiderSpec, raiderLoad, raiderFt));
            var downed = raiders.Where((r, i) => shotDown[i]).ToList();
            List<Raider> through = raiders.Where(r => !downed.Contains(r)).ToList();

            // 2. Its weight: all those through carry for targets ashore (the damage from the number of aircraft raiding
            // as well as their type); what it does to the place (Wreck: 2 to 5).
            double weight = through.Sum(r => r.Rounds.Sum());
            // ((Rework G7) A land site has nothing to wreck: what it does is its order's, told now so that the report can say it.)
            Damage damage = b != null ? Wreck(b, defender, weight, rng) : new Damage();
            StrikeLanded site = aim.Site == null ? null : LandedOnSite(aim.Site, attacker, weight, flight.SquadronId, flight.CarrierHullId, 0, _state.Now);

            // The report and the score, as a battle's (before the units go: Scoring reads them).
            StrikePlan plan = NewPlan(aim.At, attacker, defender);
            foreach (Raider raider in raiders)
                plan.Add(new BattleUnit { SideId = attacker, Nation = flight.Nation, UnitIni = raider.Airframe.UnitIni, Kind = BattleUnitKind.Aircraft,
                                          GroupName = flight.Name, GroupId = flight.Id, LoadoutName = flight.LoadoutName, Position = flight.Position, Flight = flight,
                                          Airframe = raider.Airframe }, downed.Contains(raider));
            AddDefenders(plan, defender, samSites, damage);

            // What it did. ("All 4 aircraft
            // through" read unclear; the SAM sites now fire, so what they did, and the raiders they shot down by type.)
            string sites = sams == 0 ? "no SAM site defends it" : $"{sams} SAM site{(sams == 1 ? "" : "s")} fired";
            string downedTypes = string.Join(", ", downed.GroupBy(r => r.Airframe.UnitIni).Select(g => $"{g.Count()} {_catalog.Aircraft(g.Key)?.DisplayName ?? g.Key}"));
            string stopped = downed.Count == 0
                ? raiders.Count == 1 ? $"its aircraft wasn't stopped ({sites})" : $"none of the {raiders.Count} aircraft was stopped ({sites})"
                : through.Count == 0 ? $"all {raiders.Count} aircraft shot down by its SAM sites before they bombed ({downedTypes})"
                : $"{downed.Count} of the {raiders.Count} aircraft shot down by its SAM sites ({downedTypes}), {through.Count} got through";
            string summary = $"Air strike on {aim.Name}: {(site != null ? site.Done : Done(damage, through.Count == 0))}; {stopped}.";
            string foot = site == null ? null : $"{flight.Name} · {raiders.Count} × {_catalog.Aircraft(flight.UnitIni)?.DisplayName ?? flight.UnitIni} · {weight:0} warhead weight on target · {(downed.Count == 0 ? "all home" : $"{downed.Count} lost")}";
            Score(plan, aim, attacker, defender, damage.Repeat, summary, creditTo: SquadronCredit(attacker, flight.SquadronId, flight.UnitIni, flight.CarrierHullId), site: site, foot: foot);

            // The units: aircraft lost, ships hit, the flight's weapons spent, and home.
            Apply(plan, damage);
            // (Raiders shot down take their weapons with them, as in a battle: Battles.ApplyLosses.)
            Squadron own = _state.Squadron(flight.SquadronId);
            LoadoutSpec loadout = _catalog.Aircraft(flight.UnitIni)?.Loadout(flight.LoadoutName);
            foreach (Raider raider in downed)
            {
                flight.Airframes.Remove(raider.Airframe);
                own?.Airframes.Remove(raider.Airframe);
                foreach (string ammo in flight.Weapons.Keys.ToList())
                    flight.Weapons[ammo] = Math.Max(0, flight.Weapons[ammo] - (loadout != null && loadout.Weapons.TryGetValue(ammo, out int each) ? each : 0));
                if (own != null)
                    Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(raider.Airframe.UnitIni), 1, own.BaseId);
            }
            foreach (string ammo in flight.Weapons.Keys.ToList())
            {
                // (0.24.1, F4) What its raiders let go over the base, for the campaign recap.
                if (Land(ammo))
                    Recaps.CountWeapons(_state, _catalog, attacker, ammo, flight.Weapons[ammo], Raiders(attacker, flight.SquadronId, flight.UnitIni, flight.CarrierHullId));
                flight.Weapons[ammo] = Land(ammo) ? 0 : flight.Weapons[ammo];
            }
            flight.Mission = null;
            _state.Tell(attacker, $"{flight.Name}: {summary}", MessageKind.Air, MessageLevel.Notice, aim.At, flight.Airframes.Count > 0 ? flight.Id : 0);
            // ((Rework E2) For the fast-forward's "our base attacked" stop.)
            if (defender != null)
                _state.Tell(defender, summary, MessageKind.Air, MessageLevel.Notice, aim.At).Stops(FastForwardStop.BaseAttacked);
            if (flight.Airframes.Count == 0)
                _state.Flights.Remove(flight);
            else
                _air.ReturnToBase(flight, "strike delivered");
            // The battle's bookkeeping (the Admiralty's orders, troops lost with their ships: Battles.Fought).
            _battles?.Struck(plan.Plan, plan.Destroyed);
            if (b != null)
                Told(b, attacker, weight, damage, through.Count == 0, flight.SquadronId, flight.CarrierHullId, 0, _state.Now);
            return summary;
        }

        // ((Rework G7) What landed on `b`, told (Landed): who delivered it, its weight, when it was let go, what it did.)
        private void Told(BaseDefinition b, string attacker, double weight, Damage damage, bool nothingThrough, int squadronId, int carrierHullId, int groupId, DateTime launchedAt, bool byHisCommand = false) =>
            Landed?.Invoke(new StrikeLanded
            {
                Base = b, Place = _invasions.Place(b), AttackerSideId = attacker, Weight = weight, StockT = damage.StockT, SquadronId = squadronId, CarrierHullId = carrierHullId, GroupId = groupId,
                ByHisCommand = byHisCommand, LaunchedAt = launchedAt, Done = Done(damage, nothingThrough),
            });

        // (0.23: aircraft striking a base strike from where they can release their weapons, and the
        // weapons are visible on the map travelling to the target) A stand-off strike let go at `b` from where the flight is:
        // each of its weapons for targets ashore a salvo flying straight at the base at its speed (CampaignState.Salvos; resolved
        // over it, Arrive), and the flight home ("missiles launched"; the raiders turn home after release). Told to its side;
        // the base's player is told once it knows of them (WarnRaids: at once without the fog, under it once seen as a flight is).
        // What was let go, as told.
        public string Release(Flight flight, BaseDefinition b) => ReleaseAt(flight, _state.Position(b), b.name, b.id, 0);

        // ((Rework G7) At a base, or a land site (`siteOrderId`: its salvos then name its order, and BaseId is null).)
        private string ReleaseAt(Flight flight, GeoPoint at, string targetName, string baseId, int siteOrderId)
        {
            double nm = GeoPoint.DistanceNm(flight.Position, at);
            // ((1.0.1 package 7: stand-off shooters inside its range are engaged) Its SAM sites fire at the shooters on their way in to a
            // release point inside their envelope (ShootersEngaged); those shot down take their missiles with them, all of them: nothing launched.)
            string lost = ShootersEngaged(flight, siteOrderId != 0 ? AimSite(siteOrderId) : baseId != null ? Aim(_state.Base(baseId)) : null, at);
            if (flight.Airframes.Count == 0 || !_state.Flights.Contains(flight))
                return lost;
            var salvos = new List<Salvo>();
            foreach (var weapon in flight.Weapons.Where(w => w.Value > 0).ToList())
            {
                WeaponSpec spec = _catalog.Weapon(weapon.Key);
                if (spec?.Land != true)
                    continue;
                var salvo = new Salvo
                {
                    Id = _state.NextId(), Name = flight.Name, SideId = flight.SideId, Nation = flight.Nation, Position = flight.Position, SpeedKnots = SpeedOf(spec),
                    Weapon = weapon.Key, Count = weapon.Value, BaseId = baseId, SiteOrderId = siteOrderId, LaunchedAt = _state.Now, LaunchedFrom = flight.Position, FlightId = flight.Id,
                    UnitIni = flight.UnitIni, Aircraft = Math.Max(1, flight.Airframes.Count), SquadronId = flight.SquadronId, CarrierHullId = flight.CarrierHullId,
                    ByHisCommand = Career.Commands(_state, flight),
                };
                // (0.24.1, F4) Let go: counted for the campaign recap whether or not the salvo gets through.
                Recaps.CountWeapons(_state, _catalog, flight.SideId, weapon.Key, weapon.Value, Raiders(flight.SideId, flight.SquadronId, flight.UnitIni, flight.CarrierHullId));
                salvo.Route.Add(new RoutePoint { Point = at });
                _state.Salvos.Add(salvo);
                salvos.Add(salvo);
                flight.Weapons[weapon.Key] = 0;
            }
            string what = Story.Join(salvos.Select(s => $"{s.Count} {_catalog.AmmoName(s.Weapon)}"));
            DateTime over = _state.Now.AddHours(salvos.Count > 0 ? nm / salvos.Min(s => s.SpeedKnots) : 0);
            string summary = $"{what} launched at {targetName} from {nm:N0} nm, over it about {TimeText.At(over, _state.Now)}";
            _state.Tell(flight.SideId, $"{flight.Name}: {summary}.", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
            // (0.23: with no field of its side left, ReturnToBase kept its mission, and it flew on over the base to
            // strike it with nothing) Its mission over, as Strike's.
            flight.Mission = null;
            _air.ReturnToBase(flight, "missiles launched");
            return summary;
        }

        // ((1.0.1 package 7) The SAM sites over `aim` at a stand-off strike's shooters as they come in to their release point (the flight's
        // place now, `at` the target), at StandOffAltitudeFt: none fire when the release point is outside every envelope. Those shot down are lost
        // with their missiles, in a report of their own ("2 of 4 aircraft shot down by its SAM sites before they launched"), scored and learnt as a
        // strike's losses; the flight gone when none is left. What it said, or null when nothing was shot down.)
        private string ShootersEngaged(Flight flight, StrikeAim aim, GeoPoint at)
        {
            string attacker = flight.SideId, defender = aim?.Holder;
            if (aim == null || defender == null || defender == attacker || flight.Airframes.Count == 0)
                return null;
            List<(string Unit, BaseDefinition At)> samSites = SamSitesOver(aim);
            if (samSites.Count == 0)
                return null;
            AircraftSpec spec = _catalog.Aircraft(flight.UnitIni);
            LoadoutSpec load = spec?.Loadouts.Count > 0 ? spec.Loadout(flight.LoadoutName) : null;
            double release = GeoPoint.DistanceNm(flight.Position, at);
            GeoPoint from = GeoPoint.Offset(at, GeoPoint.BearingDeg(at, flight.Position), Math.Max(PathNm, release + SampleNm));
            double knots = flight.SpeedKnots > 0 ? flight.SpeedKnots : spec?.CruiseKnots ?? 450;
            List<SiteFire> fires = SitesFire(samSites, at, from, release, knots, StandOffAltitudeFt, p => PkAtAircraft(p, _catalog, spec, load, StandOffAltitudeFt));
            string what = $"stand-off strike by {flight.Name} ({flight.Airframes.Count} × {flight.UnitIni}, {flight.LoadoutName ?? "?"}, at its release point)";
            if (fires.Count == 0)
            {
                // ((1.0.3, B1) None in reach of its release point: logged too, why each site stayed silent.)
                LogSams(what, aim, attacker, flight.Airframes.Count, 0, samSites, fires, at, from, release, knots, StandOffAltitudeFt, p => PkNoteAtAircraft(p, spec, load, StandOffAltitudeFt));
                return null;
            }
            var rng = new Random(unchecked(flight.Id * 7919 + aim.Seed * 104729 + (int)(_state.Now.Ticks / TimeSpan.TicksPerMinute) + 17));
            List<Airframe> aircraft = flight.Airframes.ToList();
            bool[] down = Resolve(fires, aircraft.Count, rng, out _);
            LogSams(what, aim, attacker, aircraft.Count, down.Count(d => d), samSites, fires, at, from, release, knots, StandOffAltitudeFt, p => PkNoteAtAircraft(p, spec, load, StandOffAltitudeFt));
            if (!down.Any(d => d))
                return null;
            StrikePlan plan = NewPlan(at, attacker, defender);
            for (int i = 0; i < aircraft.Count; i++)
                plan.Add(new BattleUnit { SideId = attacker, Nation = flight.Nation, UnitIni = aircraft[i].UnitIni, Kind = BattleUnitKind.Aircraft, GroupName = flight.Name, GroupId = flight.Id,
                                          LoadoutName = flight.LoadoutName, Position = flight.Position, Flight = flight, Airframe = aircraft[i] }, down[i]);
            AddDefenders(plan, defender, samSites, new Damage());
            int lostCount = down.Count(d => d);
            string types = string.Join(", ", aircraft.Where((a, i) => down[i]).GroupBy(a => a.UnitIni).Select(g => $"{g.Count()} {_catalog.Aircraft(g.Key)?.DisplayName ?? g.Key}"));
            string summary = lostCount == aircraft.Count
                ? $"Air strike on {aim.Name}: all {aircraft.Count} aircraft shot down by its SAM sites before they launched ({types}); nothing launched."
                : $"Air strike on {aim.Name}: {lostCount} of {aircraft.Count} aircraft shot down by its SAM sites before they launched ({types}).";
            Score(plan, aim, attacker, defender, false, summary, creditTo: SquadronCredit(attacker, flight.SquadronId, flight.UnitIni, flight.CarrierHullId));
            Apply(plan, new Damage());
            Squadron own = _state.Squadron(flight.SquadronId);
            for (int i = 0; i < aircraft.Count; i++)
            {
                if (!down[i])
                    continue;
                flight.Airframes.Remove(aircraft[i]);
                own?.Airframes.Remove(aircraft[i]);
                foreach (string ammo in flight.Weapons.Keys.ToList())
                    flight.Weapons[ammo] = Math.Max(0, flight.Weapons[ammo] - (load != null && load.Weapons.TryGetValue(ammo, out int each) ? each : 0));
                if (own != null)
                    Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(aircraft[i].UnitIni), 1, own.BaseId);
            }
            _state.Tell(attacker, $"{flight.Name}: {summary}", MessageKind.Air, MessageLevel.Notice, at, flight.Airframes.Count > 0 ? flight.Id : 0);
            _state.Tell(defender, summary, MessageKind.Air, MessageLevel.Notice, at).Stops(FastForwardStop.BaseAttacked);
            _battles?.Struck(plan.Plan, plan.Destroyed);
            if (flight.Airframes.Count == 0)
                _state.Flights.Remove(flight);
            return summary;
        }

        // (0.23) Each step: the salvos in flight on at their speed (Movement.Advance), each resolved over its base (Arrive).
        public void FlySalvos(double hours)
        {
            foreach (Salvo salvo in _state.Salvos.ToList())
            {
                Movement.Advance(salvo, hours);
                if (salvo.Route.Count == 0)
                    Arrive(salvo);
            }
        }

        // (0.23: base defences on arrival) A salvo over its base: each SAM site defending the place fires at each
        // missile (as its system does, BaseStrikes.Defence; the shooters were engaged at their release, ShootersEngaged), the warheads of the rest land (2 to 5 of the class comment),
        // a report and messages as a strike's ("AGM-86C launched from 608 nm, 5 of 48 missiles shot down"). Seeded by the salvo,
        // the base and the minute. What it did, as told; null when the base is no longer the enemy's (nothing struck, told).
        public string Arrive(Salvo salvo)
        {
            // ((Rework I3, round I-21) A salvo at a rail node: BaseStrikes.Rail.cs.)
            if (salvo.RailNodeId != null)
                return ArriveRail(salvo);
            _state.Salvos.Remove(salvo);
            // ((Rework G7) Or at a land site: its order's while it runs.)
            StrikeAim aim = salvo.SiteOrderId != 0 ? AimSite(salvo.SiteOrderId) : Aim(_state.Base(salvo.BaseId));
            BaseDefinition b = aim.Base;
            string attacker = salvo.SideId, defender = aim.Holder;
            string weaponName = _catalog.AmmoName(salvo.Weapon);
            int flightId = _state.Flights.Any(f => f.Id == salvo.FlightId) ? salvo.FlightId : 0;
            // ((Rework N5b) A group's salvo: told on the group, while it is afloat.)
            if (salvo.GroupId != 0)
                flightId = _state.TaskForces.Any(t => t.Id == salvo.GroupId) ? salvo.GroupId : 0;
            if (defender == null || defender == attacker)
            {
                // (A land site's order over, a first salvo having done it: the ground is still the enemy's, the site is gone with its order.)
                string gone = aim.Site != null && aim.Site.Status != OrderStatus.Active ? $"the order for {aim.Name} is over" : $"{aim.Name} is no longer the enemy's";
                _state.Tell(attacker, $"{salvo.Name}'s {salvo.Count} {weaponName}: {gone}, nothing struck.",
                    MessageKind.Air, MessageLevel.Notice, salvo.Position, flightId);
                return null;
            }
            // ((Rework O2: firing reveals the shooter to the player's side only for now) A group's missiles on a base of the
            // player's: a datum on where they came from (Intel/Reveals: a submarine's launch point, a surface group's or a flight's
            // bearing), under the fog.)
            Intel.Reveals.Shooter(_state, _catalog, salvo, aim.At, defender);
            var rng = new Random(unchecked(salvo.Id * 7919 + aim.Seed * 104729 + (int)(_state.Now.Ticks / TimeSpan.TicksPerMinute)));
            // (0.23: a salvo saved in flight whose weapon a game or mod update removed threw here every step) Unknown, a
            // missile's usual power.
            WeaponSpec spec = _catalog.Weapon(salvo.Weapon);
            double power = Math.Max(1, spec == null ? WeaponSpec.UsualPower(AmmoCategory.Missile) : spec.Power > 0 ? spec.Power : WeaponSpec.UsualPower(spec.Category));
            List<(string Unit, BaseDefinition At)> samSites = SamSitesOver(aim);
            // ((1.0.1 package 7, realistic SAMs) Each site fires at the missiles as its system does (BaseStrikes.Defence): engaged on their
            // way in from where they were launched, at their height and speed; it was SamShotShare a site a missile.)
            double salvoKnots = salvo.SpeedKnots > 0 ? salvo.SpeedKnots : UsualMissileKnots;
            List<SiteFire> fires = SitesFire(samSites, aim.At, salvo.LaunchedFrom, 0, salvoKnots, spec?.AltitudeFt ?? 0, p => PkAtMissile(p, spec));
            int shot = Resolve(fires, salvo.Count, rng, out _).Count(d => d);
            // ((1.0.3, B1) The SAMs' fire at the missiles, in the game's log.)
            LogSams($"{salvo.Count} {weaponName} from {salvo.Name}", aim, attacker, salvo.Count, shot, samSites, fires, aim.At, salvo.LaunchedFrom, 0, salvoKnots, spec?.AltitudeFt ?? 0,
                    p => $"vs a missile at {(spec?.AltitudeFt ?? 0):N0} ft, {salvoKnots:0} kn");
            double weight = (salvo.Count - shot) * power;
            Damage damage = b != null ? Wreck(b, defender, weight, rng) : new Damage();
            StrikeLanded site = aim.Site == null ? null : LandedOnSite(aim.Site, attacker, weight, salvo.SquadronId, salvo.CarrierHullId, salvo.GroupId, salvo.LaunchedAt, salvo.ByHisCommand);

            // (Its raiders in the report, none lost: they let go far off.)
            StrikePlan plan = NewPlan(aim.At, attacker, defender);
            for (int i = 0; i < salvo.Aircraft; i++)
                plan.Add(new BattleUnit { SideId = attacker, Nation = salvo.Nation, UnitIni = salvo.UnitIni, Kind = BattleUnitKind.Aircraft, GroupName = salvo.Name,
                                          GroupId = salvo.FlightId, Position = salvo.LaunchedFrom });
            // ((Rework N5b) A group's salvo: the ships that fired it still afloat, in its report, none lost; its kills the first's.)
            string creditTo = SquadronCredit(attacker, salvo.SquadronId, salvo.UnitIni, salvo.CarrierHullId);
            if (salvo.GroupId != 0)
            {
                creditTo = null;
                foreach (int id in salvo.Hulls.Distinct())
                    if (_state.TaskForces.FirstOrDefault(t => t.Ships.Any(s => s.Id == id)) is TaskForce group)
                    {
                        Hull ship = group.Ships.First(s => s.Id == id);
                        plan.Add(new BattleUnit { SideId = attacker, Nation = group.Nation, UnitIni = ship.UnitIni,
                                                  Kind = _catalog.IsSubmarine(ship.UnitIni) ? BattleUnitKind.Submarine : BattleUnitKind.Ship, GroupName = group.Name,
                                                  GroupId = group.Id, Hull = ship, TaskForce = group, Position = salvo.LaunchedFrom });
                        creditTo ??= _state.IsPlayerSide(attacker) ? CampaignLogs.ShipHonours(_state, _catalog, ship)?.Key : null;
                    }
            }
            // ((Rework N5b) Under the fog the player struck by an enemy group's missiles sees the missiles, never the group: its
            // ships unseen in the report and the log (Scoring's sight, as a battle's enemy never seen).)
            Func<BattleUnit, Scoring.Sight> sight = null;
            if (salvo.GroupId != 0 && _state.Definition.fogOfWar && _state.IsPlayerSide(defender))
                sight = u => u.SideId == attacker ? Scoring.Sight.Unseen : Scoring.Sight.Identified;
            AddDefenders(plan, defender, samSites, damage);
            string sites = samSites.Count == 0 ? "no SAM site defends it" : $"{samSites.Count} SAM site{(samSites.Count == 1 ? "" : "s")} fired";
            double nm = GeoPoint.DistanceNm(salvo.LaunchedFrom, aim.At);
            string head = $"{(salvo.GroupId != 0 ? "Missile" : "Air")} strike on {aim.Name}: {(site != null ? site.Done : Done(damage, shot == salvo.Count))}; ";
            string summary = $"{head}{weaponName} launched from {nm:N0} nm, {shot} of {salvo.Count} missiles shot down ({sites}).";
            // ((Audit L43) Under the fog the defender's copy drops how far off the shooter fired (the reveal's cone gives none, Intel/Reveals),
            // and names the weapon only once identified, as the raid warning does (WarnRaids).)
            // ((Rework P1) By the defender's knowledge, Intel/Knowledge.Truth: the player's side under the campaign's fog; the enemy's knows.)
            string struck = Knowledge.Truth(_state, defender) ? summary
                : $"{head}{(salvo.Sighting?.Identified == true ? weaponName + ": " : "")}{shot} of {salvo.Count} missiles shot down ({sites}).";
            string foot = site == null ? null : $"{salvo.Name} · {salvo.Count} × {weaponName} · {weight:0} warhead weight on target · {shot} of {salvo.Count} shot down";
            Score(plan, aim, attacker, defender, damage.Repeat, _state.IsPlayerSide(attacker) ? summary : struck, creditTo: creditTo, missile: salvo.GroupId != 0, sight: sight, site: site, foot: foot);
            Apply(plan, damage);
            _state.Tell(attacker, $"{salvo.Name}: {summary}", MessageKind.Air, MessageLevel.Notice, aim.At, flightId);
            _state.Tell(defender, struck, MessageKind.Air, MessageLevel.Notice, aim.At).Stops(FastForwardStop.BaseAttacked);
            // (0.23, the audit: stand-off raiders are never shot down, so the AI's strikes had no cost signal) A raider's worth of its
            // missiles shot down or more counts as that many raiders lost there (SideAiState.StrikeLosses: Commander.StrikeCostly).
            int worth = (int)Math.Round(shot * salvo.Aircraft / (double)Math.Max(1, salvo.Count));
            if (worth > 0 && _state.AiSides.TryGetValue(attacker, out AI.SideAiState ai))
                ai.StrikeLosses.Add(new AI.CapLoss { At = aim.At, When = _state.Now, Aircraft = worth });
            _battles?.Struck(plan.Plan, plan.Destroyed);
            if (b != null)
                Told(b, attacker, weight, damage, shot == salvo.Count, salvo.SquadronId, salvo.CarrierHullId, salvo.GroupId, salvo.LaunchedAt, salvo.ByHisCommand);
            return summary;
        }

        // What a strike's weight does to a place (2 to 5 of the class comment), rolled: its window's (a repeat earns
        // RepeatRenownShare of the renown), its airfields' runways out for Hours (set at once: RunwayOutFor), its parked aircraft
        // destroyed and its ships in port hit (Apply).
        private sealed class Damage
        {
            public bool Repeat;
            public double Hours;
            public List<BaseDefinition> Fields = new List<BaseDefinition>();
            public readonly List<(Squadron Squadron, Airframe Airframe)> Parked = new List<(Squadron, Airframe)>();
            public readonly List<(TaskForce Group, Hull Ship, bool Sunk)> Ships = new List<(TaskForce, Hull, bool)>();
            // (Rework N5) The tonnes of stock destroyed at its place, and each depot there cut: its cut now and when it is whole again.
            public double StockT;
            public readonly List<(BaseDefinition Depot, double Cut, DateTime Until)> Depots = new List<(BaseDefinition, double, DateTime)>();
            // (The stored defenders of the place struck its strike destroys: `Base`'s, taken off the store by Invasions.OnFought, by id.)
            public BaseDefinition Base;
            public readonly List<BaseDefender> Defenders = new List<BaseDefender>();
        }

        private Damage Wreck(BaseDefinition b, string defender, double weight, Random rng)
        {
            var damage = new Damage();
            List<BaseDefinition> place = _invasions.Place(b);
            var ids = new HashSet<string>(place.Select(x => x.id));
            foreach (string over in _state.RunwayDamagedUntil.Where(r => r.Value <= _state.Now).Select(r => r.Key).ToList())
                _state.RunwayDamagedUntil.Remove(over);
            // (The place's window: its strikes within WindowHours of the first, their weight and the share of aircraft destroyed.)
            BaseStrikeWindow window = Window(_state, b);
            damage.Repeat = window.Strikes > 0;
            window.Strikes++;
            window.Weight += weight;

            // 3. The runways of its airfields: out for the window's weight, extended, never beyond RunwayMaxHours from now.
            damage.Hours = weight > 0 ? RunwayHours(window.Weight) : 0;
            if (damage.Hours > 0)
                damage.Fields = place.Where(x => x.kind == BaseKind.AirBase).ToList();
            foreach (BaseDefinition field in damage.Fields)
                damage.Hours = RunwayOutFor(_state, field, damage.Hours);

            // 4. Parked aircraft: the window's share in all (ParkedShare of its weight), each strike what brings it there.
            double target = ParkedShare(window.Weight);
            double parkedShare = window.Killed >= target ? 0 : 1 - (1 - target) / (1 - window.Killed);
            window.Killed = Math.Max(window.Killed, target);
            foreach (Squadron squadron in _state.Squadrons.Where(s => s.SideId == defender && ids.Contains(s.BaseId)).ToList())
                foreach (Airframe airframe in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready || a.Status == AirframeStatus.Maintenance).ToList())
                    if (rng.NextDouble() < parkedShare)
                        damage.Parked.Add((squadron, airframe));

            // 5. Ships in port: (one roll a strike before, so splitting it multiplied them) the window's share in all
            // (ShipHit times its weight against FullPower), each strike the chance that brings it there, as the parked aircraft.
            double shipsTarget = ShipHit * Math.Min(1, window.Weight / FullPower);
            double shipShare = window.ShipsHit >= shipsTarget ? 0 : 1 - (1 - shipsTarget) / (1 - window.ShipsHit);
            window.ShipsHit = Math.Max(window.ShipsHit, shipsTarget);
            foreach (TaskForce group in _state.TaskForces.Where(t => t.SideId == defender && !t.AtSea && ids.Contains(t.PortId)).ToList())
                foreach (Hull ship in group.Ships.ToList())
                    if (rng.NextDouble() < shipShare)
                        damage.Ships.Add((group, ship, ship.Damage + ShipDamage >= 1));

            // 6. (Rework N5, "strikes on depots hit twice": Sim/Lanes/DepotStrikes) A strike of DepotStrikes.MinWeight or more: the stock of
            // each base of its place, a depot's or a lane's destination's alike, DepotStrikes.StockShare of it destroyed at once; and each
            // depot of its place its output to its lanes cut (DepotStrikes.Hit). (After the rolls above, so that they draw as before.)
            // (N5: the stock as the runway and the parked aircraft, at most StockShareMost a window: the window's share
            // in all, DepotStrikes.StockShare of its weight, each strike that counts destroying what brings it there.)
            if (DepotStrikes.Counts(weight))
            {
                double stockTarget = DepotStrikes.StockShare(window.Weight);
                double share = window.StockHit >= stockTarget ? 0 : 1 - (1 - stockTarget) / (1 - window.StockHit);
                window.StockHit = Math.Max(window.StockHit, stockTarget);
                foreach (BaseDefinition x in place.OrderBy(x => x.id, StringComparer.Ordinal))
                    damage.StockT += DepotStrikes.Destroy(_catalog, _state.StockOf(x.id), share, rng);
                foreach (BaseDefinition depot in place.Where(_state.IsDepot))
                    damage.Depots.Add((depot, DepotStrikes.Hit(_state, depot), DepotStrikes.RepairedAt(_state, depot.id) ?? _state.Now));
                // (The panels read the flow afresh, not a capacity worked out before the strike.)
                Struck?.Invoke();
            }
            else
                // (N5: any attack on a depot, one shot down to the last or under MinWeight too, starts the AI's
                // defence of it: DepotStrikes.StruckLately.)
                foreach (BaseDefinition depot in place.Where(_state.IsDepot))
                    DepotStrikes.Attacked(_state, depot);
            // 7. (After the rolls above, so that they draw as before.)
            KillDefenders(b, defender, window, weight, rng, damage);
            return damage;
        }

        // ((A strike that gets through destroys 1 per 1,000 warhead weight, the rest rolled as a chance, the enemy's raids too) The window's whole
        // weight says how many of the place's stored defenders go: floor(its weight / DefenderKillWeight + one roll made once a window), so that splitting a strike gains nothing;
        // each strike the ones that brings to. The aimed place's alone, never its troops, at random; taken off the store by Invasions.OnFought, once.
        public const double DefenderKillWeight = 1000;

        private void KillDefenders(BaseDefinition b, string defender, BaseStrikeWindow window, double weight, Random rng, Damage damage)
        {
            damage.Base = b;
            if (weight <= 0)
                return;
            if (window.DefenderRoll < 0)
                window.DefenderRoll = rng.NextDouble();
            window.DefenderWeight += weight;
            int called = (int)Math.Floor(window.DefenderWeight / DefenderKillWeight + window.DefenderRoll);
            int now = called - window.DefendersCalled;
            window.DefendersCalled = called;
            List<BaseDefender> pool = _invasions.StoredAt(b).Where(d => d.SideId == defender).ToList();
            for (int i = 0; i < now && pool.Count > 0; i++)
            {
                int pick = rng.Next(pool.Count);
                damage.Defenders.Add(pool[pick]);
                pool.RemoveAt(pick);
            }
        }

        // What it did: "Kadena AB's runway out for 30 h, 4 aircraft destroyed on the ground, 1 ship hit in port"; else no damage
        // (nothing got through) or little. (Rework N5) And its supplies: "about 1,200 t of stock destroyed, Yokosuka depot's output −25 % for
        // 2 days (−50 % in all until 5 Jun 02:00Z)".
        private string Done(Damage damage, bool nothingThrough)
        {
            var parts = new List<string>();
            if (damage.Fields.Count > 0)
                // (A token strike's runway can be out under an hour now: said so, not "0 h".)
                parts.Add($"{string.Join(" and ", damage.Fields.Select(f => f.name))}'s runway out for {(damage.Hours < 0.5 ? "under an hour" : $"{damage.Hours:0} h")}");
            if (damage.Parked.Count > 0)
                parts.Add($"{damage.Parked.Count} aircraft destroyed on the ground");
            // ("1 SAM site (Nike Hercules) and 1 radar (AN/TPS-43) destroyed": a kill is never "little damage".)
            if (damage.Defenders.Count > 0)
                parts.Add($"{_invasions.DescribeUnits(damage.Defenders.Select(d => d.UnitIni), 0)} destroyed");
            int sunk = damage.Ships.Count(s => s.Sunk);
            if (damage.Ships.Count > 0)
                parts.Add($"{damage.Ships.Count} ship{(damage.Ships.Count == 1 ? "" : "s")} hit in port{(sunk > 0 ? $" ({sunk} sunk)" : "")}");
            if (damage.StockT >= 0.5)
                parts.Add($"about {Lanes.AboutTonnes(damage.StockT)} of stock destroyed");
            foreach (var (depot, cut, until) in damage.Depots)
                parts.Add($"{depot.name} depot's output −{DepotStrikes.CutPerStrike * 100:0} % for {DepotStrikes.CutHours / 24:0} days"
                          + (cut > DepotStrikes.CutPerStrike + 1e-9 ? $" (−{cut * 100:0} % in all until {TimeText.At(until, _state.Now)})" : ""));
            return parts.Count > 0 ? string.Join(", ", parts) : nothingThrough ? "no damage done" : "little damage done";
        }

        // A strike's synthetic battle, for its report, its score and the battle's bookkeeping: its units, tagged as a battle's, and
        // those destroyed.
        private sealed class StrikePlan
        {
            public BattlePlan Plan;
            public readonly HashSet<string> Destroyed = new HashSet<string>();
            private int _next = 1;

            public void Add(BattleUnit unit, bool destroyed = false)
            {
                unit.Tag = $"dcm{Plan.Engagement.Id}-{_next++}";
                Plan.Units.Add(unit);
                if (destroyed)
                    Destroyed.Add(unit.Tag);
            }
        }

        // ((Rework M1d) No player background here (Sim/PlayerCrew): a raid's own maths (the SAM sites' defence model at
        // each raider, the parked aircraft and ships in port hit by the raid's weight) have no shooter's crew to take the step; left as they are.)
        // ((Rework G7) `at`: the place struck, a base's or a land site's.)
        private StrikePlan NewPlan(GeoPoint at, string attacker, string defender) => new StrikePlan
        {
            Plan = new BattlePlan
            {
                Engagement = new Engagement
                {
                    Id = _state.NextId(),
                    Point = at,
                    At = _state.Now,
                    PlayerSideId = _state.PlayerSideId,
                    EnemySideId = _state.IsPlayerSide(attacker) ? defender : attacker,
                },
            },
        };

        // The place's side of a strike's plan: its SAM sites (each with its base), its parked aircraft destroyed, its ships hit
        // (those sunk destroyed). ((Rework Q3.2) Each under its flag, for the report's rows and the logs.)
        private void AddDefenders(StrikePlan plan, string defender, List<(string Unit, BaseDefinition At)> samSites, Damage damage)
        {
            // (The stored defenders it destroys, by id: a SAM site that fired its own row (only the place aimed at's: the list holds its neighbours'
            // too), the others a row each; Invasions.OnFought takes them off the store.)
            var killed = new List<BaseDefender>(damage.Defenders);
            foreach (var (site, at) in samSites)
            {
                BaseDefender dead = at == damage.Base ? killed.FirstOrDefault(d => d.UnitIni == site) : null;
                if (dead != null)
                    killed.Remove(dead);
                plan.Add(new BattleUnit { SideId = defender, Nation = _state.NationOf(defender, at.nation), UnitIni = site, Kind = BattleUnitKind.Land, GroupName = $"{at.name} SAM sites", BaseId = at.id, DefenderId = dead?.Id ?? 0 },
                         destroyed: dead != null);
            }
            foreach (BaseDefender dead in killed)
                plan.Add(new BattleUnit { SideId = defender, Nation = _state.NationOf(defender, damage.Base.nation), UnitIni = dead.UnitIni, Kind = BattleUnitKind.Land, GroupName = $"{damage.Base.name} defences",
                                          BaseId = damage.Base.id, DefenderId = dead.Id }, destroyed: true);
            foreach (var (squadron, airframe) in damage.Parked)
                plan.Add(new BattleUnit { SideId = defender, Nation = airframe.Nation ?? Flags.OfAircraft(_state, squadron, airframe.UnitIni), UnitIni = airframe.UnitIni, Kind = BattleUnitKind.Aircraft,
                                          GroupName = $"{squadron.Name} ({_state.Base(squadron.BaseId)?.name})", GroupId = -squadron.Id }, destroyed: true);
            foreach (var (group, ship, sunk) in damage.Ships)
                plan.Add(new BattleUnit { SideId = defender, Nation = _catalog.Ship(ship.UnitIni) == null ? ship.Nation ?? group.Nation : Flags.InBattle(_state, _catalog, group, ship),
                                          UnitIni = ship.UnitIni, Kind = BattleUnitKind.Ship, GroupName = group.Name, GroupId = group.Id, Hull = ship, TaskForce = group },
                         sunk);
        }

        // The report and the score, as a battle's, of a strike by or on the player (before the units go: Scoring reads them).
        // (Merchants and convoy escorts in port count as at sea, Battles.Rewards; its strikes' losses learnt.)
        // ((Rework N5b) `missile`: a group's land-attack missiles, a missile strike in the report and the log; `sight`: under the fog, what the
        // player saw of the attacker, as a battle's (Arrive: a group's never).)
        // ((Rework G7: scored by the same rule a base strike of that weight gets) `aim`: a base or a land site, by the same rule (Scoring by what was destroyed: a
        // site is no unit, so only raiders lost move it). `site`: what it did there, the report's notice and its war will; `foot`: the report's foot line.)
        private void Score(StrikePlan plan, StrikeAim aim, string attacker, string defender, bool repeat, string summary, string creditTo = null,
                           bool missile = false, Func<BattleUnit, Scoring.Sight> sight = null, StrikeLanded site = null, string foot = null)
        {
            Func<BattleUnit, double> valueShare = u => 1, renownShare = u => 1;
            if (_battles != null)
                (valueShare, renownShare) = _battles.Rewards(plan.Plan, plan.Destroyed);
            if (!_state.IsPlayerSide(attacker) && !_state.IsPlayerSide(defender))
                return;
            string kind = missile ? "missile strike" : "air strike";
            // (A repeat strike on the place within its window: RepeatRenownShare of the renown for what it destroys.)
            BattleReport report = Scoring.Report(plan.Plan, plan.Destroyed, 0.5, _catalog, $"{aim.Name} ({kind})", autoResolved: true, valueShare,
                                                 renownShare: u => renownShare(u) * (repeat && u.SideId == defender ? RepeatRenownShare : 1), sight: sight);
            report.Strike = site != null ? site.Notice : summary;
            report.MissileStrike = missile;
            // (Its own header in the report: "AIR STRIKE ON KADENA".)
            report.StrikeOn = aim.Name;
            report.Striker = attacker;
            report.SiteStrike = site != null;
            report.StrikeFoot = foot;
            report.StrikeWarWill = site?.SiteFinished == true && aim.Site.StrikeTarget == LandTargetKind.Ministry ? -LandSites.MinistryWill : 0;
            foreach (SideResult side in report.Sides.Values)
            {
                // ((Career's points are his command's) A strike none of his command flew or met pays him nothing.
                // ((1.0.1, game master takeover, package 6, row 49) Nor a side the game master owns: Economy.Pays.)
                if (!Career.Earns(_state, side.SideId, plan.Plan) || !Economy.Pays(_state, side.SideId))
                    side.Points = 0;
                _state.Points[side.SideId] = _state.PointsOf(side.SideId) + side.Points;
                _state.Renown[side.SideId] = _state.RenownOf(side.SideId) + side.Renown;
            }
            // ((Rework M1a) In Career, a strike on a base of ours outside the player's command: kept in the history, not brought up.)
            // ((1.0.3, A6) Brought up where units of his lie: Career.HisAt.)
            if (_state.IsPlayerSide(defender) && aim.Base != null && !Career.HisAt(_state, aim.Base.id))
                report.Seen = report.OtherCommanders = true;
            // (Counted apart from battles in the war's figures.)
            Battles.Keep(_state, report);
            // (0.24.1, F4) And in the campaign recap: what the strike destroyed and cost; its kills are its squadron's when it is ours
            // (the weapons let go are counted where the flight releases them). (0.25, Batch 10) And in the campaign's log unit by unit,
            // as the report names it (all of it: a strike's report is not fogged).
            Recaps.Count(_state, _catalog, plan.Plan, plan.Destroyed, sight: sight, creditTo: creditTo,
                         happened: $"{(_state.IsPlayerSide(attacker) ? "Our" : "Enemy")} {kind} on {aim.Name}", place: aim.Name);
        }

        // (0.24.1, F4) The recap's credit for our raiders, when the striker is the player's side; null otherwise. (0.25, Batch 10) The
        // honours key of their squadron (by its id, CampaignLogs: by its name before), else of their carrier's air wing.
        private string SquadronCredit(string attacker, int squadronId, string unitIni, int carrierHullId = 0) =>
            Raiders(attacker, squadronId, unitIni, carrierHullId)?.Key;

        private UnitHonours Raiders(string attacker, int squadronId, string unitIni, int carrierHullId = 0) =>
            !_state.IsPlayerSide(attacker) ? null
            : _state.Squadron(squadronId) is Squadron squadron ? CampaignLogs.SquadronHonours(_state, _catalog, squadron, unitIni)
            : CampaignLogs.WingHonours(_state, _catalog, carrierHullId, unitIni);

        // The place's losses applied: its parked aircraft destroyed (their stores off its target), its ships damaged or sunk (a
        // carrier of ours sunk in port: the alert a battle gives, Battles.CarriersLost).
        private void Apply(StrikePlan plan, Damage damage)
        {
            foreach (var (squadron, airframe) in damage.Parked)
            {
                squadron.Airframes.Remove(airframe);
                Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(airframe.UnitIni), 1, squadron.BaseId);
            }
            _battles?.CarriersLost(plan.Plan.Engagement, plan.Plan.Units.Where(u => u.Kind == BattleUnitKind.Ship && plan.Destroyed.Contains(u.Tag)));
            foreach (var group in damage.Ships.GroupBy(s => s.Group))
            {
                foreach (var (_, ship, sunk) in group)
                {
                    if (sunk)
                        group.Key.Ships.Remove(ship);
                    else
                        ship.Damage = Math.Min(0.99, ship.Damage + ShipDamage);
                }
                if (group.Key.Ships.Count == 0)
                    _state.TaskForces.Remove(group.Key);
                else
                    group.Key.SpeedKnots = Logistics.SpeedOf(group.Key, _catalog);
            }
        }
    }
}

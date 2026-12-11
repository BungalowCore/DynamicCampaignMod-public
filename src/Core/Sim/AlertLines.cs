using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.24, automatic intercept sorties; the player's side only, the AI is unchanged) Alert lines: at one of the player's
    // airfields, "keep N aircraft of a type armed in a loadout at all times". Each line's aircraft are held armed flights
    // (PendingFlight.AlertLineId, a flight of its own as READY makes) that the field tops up as some leave, from its stocks and in the
    // loadout's ready-up time as any arming; short of aircraft or stock the line stays part filled and the player is told once until
    // it is full again. They are offered on the contact screen as any armed aircraft (Battles.ArmedInReach). Deleting a line stands them
    // down (AirOperations.Cancel: the weapons and fuel back in the stock).
    //
    // Auto intercept, a switch on a line with an air-to-air loadout (off when it is made): the line launches SendPerRaid of its armed
    // aircraft, never idle ones, at an enemy raid its side sees (SideView: contacts under the fog, never where it really is) that is
    // flying at that field (the "Raid inbound" detection, BaseStrikes.WarnRaids; or a base of ours within NeighbourNm of it), or within GroupNm of one of our task forces or convoys
    // at sea and closing on it (as the AI's Commander.React judges it) with that group in reach of the line's fighters there and back.
    // A raid is sent interceptors once (CampaignState.AlertRaidsMet), by every line it calls out. They fly as the AI's interceptions do
    // (AirMissionTask: the raid's last sighting for 30 minutes, another raid in reach, else home); meeting it is the normal contact.
    internal sealed class AlertLines
    {
        // A raid this close to a group of ours, closing on it, calls the lines out.
        public const double GroupNm = 150;
        // (A raid on a field of ours within this of the line's own field is answered too: the field next door.)
        public const double NeighbourNm = 150;
        // The lines look at the enemy's aircraft this often (campaign minutes; a contact moves no oftener than the sensors' sweep).
        public const double LookEveryMinutes = 2;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly AirOperations _air;
        private readonly Logistics _logistics;
        private readonly Battles _battles;
        private readonly AiContext _context;
        private readonly Func<string, SideView> _view;

        public AlertLines(CampaignState state, IUnitCatalog catalog, AirOperations air, Logistics logistics, Battles battles, Orders orders,
                          Func<string, int, double, GeoPoint?> locate, Func<string, SideView> view)
        {
            _state = state;
            _catalog = catalog;
            _air = air;
            _logistics = logistics;
            _battles = battles;
            _view = view;
            _context = new AiContext
            {
                State = state,
                Orders = orders,
                Air = air,
                Logistics = logistics,
                Catalog = catalog,
                Locate = (side, id) => locate(side, id, CampaignAI.LocateHours),
                LocateWithin = locate,
                Enemies = side => view(side).Enemies,
            };
        }

        // --- The lines -------------------------------------------------------------------------------

        // Whether a type may hold an alert line: not a transport nor a tanker, which no battle takes (Battles.NoSortie).
        public bool Allowed(string unitIni) => !Airlift.IsTransport(_state.Definition, unitIni) && !Tankers.IsTanker(_state.Definition, unitIni);

        // Whether the line's loadout is air-to-air, which auto intercept is offered for.
        public bool AirToAir(AlertLine line) => AirToAir(line.UnitIni, line.LoadoutName);

        public bool AirToAir(string unitIni, string loadoutName) =>
            AirRoles.For(_catalog.Aircraft(unitIni).Loadout(loadoutName), AirRole.AirSuperiority, _catalog);

        // A new line at one of the player's airfields, filled at once as far as the field can. Null, with why, when it can't be made.
        public AlertLine Add(string baseId, string unitIni, string loadoutName, int count, out string refused)
        {
            string player = _state.PlayerSideId;
            refused = null;
            if (_state.OwnerOf(baseId) != player || _state.Base(baseId)?.kind != BaseKind.AirBase)
                refused = "Not one of our airfields.";
            else if (count < 1)
                refused = "Nothing to keep armed.";
            // ((1.0.1 loadouts) Only one in service by the campaign's date.)
            else if (!Allowed(unitIni) || _catalog.Aircraft(unitIni).LoadoutsIn(_state.Now.Year).All(l => l.Name != loadoutName))
                refused = "That aircraft can't stand alert in that loadout.";
            else if (Owned(baseId, unitIni) == 0)
                refused = $"No {_catalog.DisplayName(unitIni)} at {_state.Base(baseId).name}.";
            if (refused != null)
                return null;
            var line = new AlertLine { Id = _state.NextId(), BaseId = baseId, UnitIni = unitIni, LoadoutName = loadoutName, Count = Math.Min(count, Owned(baseId, unitIni)) };
            _state.AlertLines.Add(line);
            TopUp(line);
            return line;
        }

        // The line's target changed (1 to the type's aircraft there); the field arms more at once, or the surplus is stood down.
        public void SetCount(AlertLine line, int count)
        {
            line.Count = Math.Max(1, Math.Min(count, Owned(line.BaseId, line.UnitIni)));
            TrimTo(line);
            TopUp(line);
        }

        // Deleted: its armed aircraft stand down, the weapons and fuel back in the stock (AirOperations.Cancel); flights already sent fly on.
        public void Remove(AlertLine line)
        {
            foreach (PendingFlight pending in Pending(line))
                _air.Cancel(pending);
            _state.AlertLines.Remove(line);
        }

        public List<PendingFlight> Pending(AlertLine line) => _state.PendingFlights.Where(p => p.AlertLineId == line.Id).OrderBy(p => p.Id).ToList();

        // Its aircraft armed or arming; those armed and held, ready to go.
        public int Held(AlertLine line) => Pending(line).Sum(p => p.Airframes.Count);

        public int Armed(AlertLine line) => Pending(line).Where(_battles.IsHeldArmed).Sum(p => _battles.ArmedAirframes(p).Count());

        // The type's aircraft at the field, whatever they are doing: the most a line can keep.
        public int Owned(string baseId, string unitIni) => Squadrons(baseId).Sum(s => s.Airframes.Count(a => a.UnitIni == unitIni));

        private List<Squadron> Squadrons(string baseId) =>
            _state.Squadrons.Where(s => s.BaseId == baseId && s.SideId == _state.PlayerSideId && s.AirliftOf == null).ToList();

        // --- Each step -------------------------------------------------------------------------------

        public void Update()
        {
            if (_state.PlayerSideId == null)
                return;
            if (_state.AlertLines.Count == 0 && _state.AlertSorties.Count == 0)
            {
                // ((Audit L60) The base commanders mark raids met too, BaseCommand.React: the marks of raids gone are dropped on the
                // look's clock with no line as well, or the saved set only grows.)
                if (_state.AlertRaidsMet.Count > 0 && _state.Now >= _state.NextAlertLook)
                {
                    _state.NextAlertLook = _state.Now.AddMinutes(LookEveryMinutes);
                    ForgetRaidsGone();
                }
                return;
            }
            foreach (AlertLine line in _state.AlertLines.ToList())
            {
                // (A field lost: its squadrons are gone, Invasions.Capture.)
                if (_state.OwnerOf(line.BaseId) != _state.PlayerSideId)
                {
                    Remove(line);
                    continue;
                }
                // ((Audit L35) In Career, a field no longer in the player's post (a promotion, a relief): he can't delete its lines there
                // (AIR OPS is his command's only), so they stand down, told.)
                if (!Career.CommandsBase(_state, line.BaseId))
                {
                    Remove(line);
                    _state.Tell(_state.PlayerSideId, $"{_state.Base(line.BaseId).name}: alert line of {line.Count} {_catalog.DisplayName(line.UnitIni)} stood down, the field no longer in your command.",
                        MessageKind.Air, MessageLevel.Routine, _state.Position(_state.Base(line.BaseId)));
                    continue;
                }
                Merge(line);
                TopUp(line);
            }
            if (_state.Now >= _state.NextAlertLook)
            {
                _state.NextAlertLook = _state.Now.AddMinutes(LookEveryMinutes);
                Look();
            }
            Fly();
        }

        // Aircraft armed since join the line's armed flight (one flight a squadron), so the contact screen has one row for a line.
        private void Merge(AlertLine line)
        {
            foreach (var group in Pending(line).Where(p => _battles.IsHeldArmed(p) && p.Airframes.All(a => a.Status == AirframeStatus.Armed)).GroupBy(p => p.SquadronId))
            {
                PendingFlight first = group.First();
                foreach (PendingFlight other in group.Skip(1))
                {
                    first.Airframes.AddRange(other.Airframes);
                    foreach (var weapon in other.Weapons)
                        first.Weapons[weapon.Key] = (first.Weapons.TryGetValue(weapon.Key, out int n) ? n : 0) + weapon.Value;
                    first.FuelT += other.FuelT;
                    _state.PendingFlights.Remove(other);
                }
            }
        }

        // A line set lower than it holds: the surplus stands down (the arming ones first, then armed).
        private void TrimTo(AlertLine line)
        {
            int surplus = Held(line) - line.Count;
            foreach (PendingFlight pending in Pending(line).OrderByDescending(p => p.ReadyAt).ThenByDescending(p => p.Id))
            {
                if (surplus <= 0)
                    break;
                if (pending.Airframes.Count <= surplus)
                {
                    surplus -= pending.Airframes.Count;
                    _air.Cancel(pending);
                    continue;
                }
                // Part of it: those airframes and their share of the weapons back.
                foreach (Airframe a in pending.Airframes.Skip(pending.Airframes.Count - surplus).ToList())
                {
                    LoadoutSpec loadout = _catalog.Aircraft(pending.UnitIni).Loadout(pending.LoadoutName);
                    pending.Airframes.Remove(a);
                    a.Status = AirframeStatus.Ready;
                    if (_state.Squadron(pending.SquadronId) is Squadron squadron)
                    {
                        var share = new Dictionary<string, int>();
                        foreach (var weapon in loadout.Weapons)
                            if (pending.Weapons.TryGetValue(weapon.Key, out int held))
                            {
                                int n = Math.Min(held, weapon.Value);
                                pending.Weapons[weapon.Key] = held - n;
                                share[weapon.Key] = n;
                            }
                        double fuel = Math.Min(pending.FuelT, loadout.FuelKg / 1000);
                        pending.FuelT -= fuel;
                        Logistics.Return(_state.StockOf(squadron.BaseId), _catalog, share, fuel, aircraft: true);
                    }
                }
                surplus = 0;
            }
        }

        // Arm more to keep the line at its count (the type's aircraft there at most), as many as the field's stock arms.
        private void TopUp(AlertLine line)
        {
            AircraftSpec spec = _catalog.Aircraft(line.UnitIni);
            LoadoutSpec loadout = spec.Loadouts.FirstOrDefault(l => l.Name == line.LoadoutName);
            if (loadout == null)
            {
                // ((1.0.3) One not in service yet (an older save's line the load found no period loadout for): told once, not
                // silently never refilled.)
                if (spec.LaterLoadouts.FirstOrDefault(l => l.Name == line.LoadoutName) is LoadoutSpec later && !line.ShortTold)
                {
                    line.ShortTold = true;
                    _state.Tell(_state.PlayerSideId, $"{_state.Base(line.BaseId).name}: alert line of {line.Count} {_catalog.DisplayName(line.UnitIni)} ({line.LoadoutName}): {CarrierAir.NotInService(later).TrimEnd('.')}.",
                        MessageKind.Air, MessageLevel.Notice, _state.Position(_state.Base(line.BaseId)));
                }
                return;
            }
            List<Squadron> squadrons = Squadrons(line.BaseId);
            int want = Math.Min(line.Count, squadrons.Sum(s => s.Airframes.Count(a => a.UnitIni == line.UnitIni)));
            int have = Held(line);
            if (have >= want)
            {
                line.ShortTold = false;
                return;
            }
            string refusal = null;
            foreach (Squadron squadron in squadrons)
            {
                int need = want - have;
                int ready = squadron.Airframes.Count(a => a.UnitIni == line.UnitIni && a.Status == AirframeStatus.Ready);
                if (need <= 0 || ready == 0)
                    continue;
                int arm = _logistics.CanArm(line.BaseId, loadout, Math.Min(need, ready));
                if (arm == 0)
                    continue;
                PendingFlight pending = _air.Prepare(squadron, line.UnitIni, line.LoadoutName, arm, Callsign(), launchWhenReady: false, out refusal);
                if (pending == null)
                    break;
                pending.AlertLineId = line.Id;
                have += arm;
            }
            if (have >= want)
                line.ShortTold = false;
            else if (!line.ShortTold)
            {
                // Why: no aircraft ready (in maintenance or away), the field's stock, or the field itself (Prepare's reason).
                int ready = squadrons.Sum(s => s.Airframes.Count(a => a.UnitIni == line.UnitIni && a.Status == AirframeStatus.Ready));
                string why = refusal != null ? refusal.TrimEnd('.')
                    : ready == 0 ? "no aircraft ready" : "short of " + (_logistics.Needs(line.BaseId, loadout, 1).Short ?? "stock");
                line.ShortTold = true;
                _state.Tell(_state.PlayerSideId, $"{_state.Base(line.BaseId).name}: alert line of {line.Count} {_catalog.DisplayName(line.UnitIni)} ({line.LoadoutName}) has {have}: {why}.",
                    MessageKind.Air, MessageLevel.Notice, _state.Position(_state.Base(line.BaseId))).FlightReady = true;
            }
        }

        private string Callsign() => Callsigns.Available(_state, _state.PlayerSideId, 1).FirstOrDefault() ?? $"Flight {_state.NextId()}";

        // --- Auto intercept --------------------------------------------------------------------------

        // A raid's mark dropped once its flight is gone (flight ids are never reused).
        private void ForgetRaidsGone() => _state.AlertRaidsMet.RemoveWhere(id => !_state.Flights.Any(f => f.Id == id));

        // The lines' look at the enemy's aircraft: every raid called out for the lines that have auto intercept on, once.
        private void Look()
        {
            string player = _state.PlayerSideId;
            ForgetRaidsGone();
            List<AlertLine> auto = _state.AlertLines.Where(l => l.AutoIntercept && AirToAir(l)).ToList();
            if (auto.Count == 0)
            {
                _state.AlertRaidSeen.Clear();
                _state.AlertRaidClosing.Clear();
                return;
            }
            SideView view = _view(player);
            List<KnownEnemy> raids = view.Enemies.Where(e => e.Kind == ContactKind.Air && (view.Now - e.Seen).TotalHours <= AirMissionTask.InterceptLostHours).ToList();
            foreach (int gone in _state.AlertRaidSeen.Keys.Where(id => raids.All(r => r.MoverId != id)).ToList())
            {
                _state.AlertRaidSeen.Remove(gone);
                _state.AlertRaidClosing.Remove(gone);
            }
            List<TaskForce> groups = _state.TaskForces.Where(t => t.SideId == player && t.AtSea).ToList();
            foreach (KnownEnemy raid in raids)
            {
                bool closing = groups.Count > 0 && Closing(raid, groups);
                Flight flight = _state.Flights.FirstOrDefault(f => f.Id == raid.MoverId && f.SideId != player);
                if (flight == null || _state.AlertRaidsMet.Contains(raid.MoverId))
                    continue;
                // At one of our fields: the strike's target, as the Raid inbound alert has it.
                BaseDefinition target = flight.Mission?.Kind == MissionKind.StrikeBase && !flight.Returning && _state.OwnerOf(flight.Mission.BaseId) == player
                    ? _state.Base(flight.Mission.BaseId) : null;
                // Closing on a group of ours within GroupNm.
                TaskForce near = closing ? groups.OrderBy(g => GeoPoint.DistanceNm(g.Position, raid.Position)).First() : null;
                if (near != null && (GeoPoint.DistanceNm(near.Position, raid.Position) > GroupNm || !MayBeRaid(raid, flight)))
                    near = null;
                if (target == null && near == null)
                    continue;
                bool sent = false;
                foreach (AlertLine line in auto)
                {
                    // (0.25, audit F20) Or at the port beside it (one place, one marker: CampaignDefinition.ColocatedPort): a strike there wrecks
                    // the field's runway and its aircraft on the ground too (BaseStrikes.Wreck, the whole place), and the line sat it out.
                    bool atField = target != null && (target.id == line.BaseId || _state.Definition.ColocatedAirfield(target)?.id == line.BaseId
                                                      // (Or one within NeighbourNm of the line's field.)
                                                      || _state.Base(line.BaseId) is BaseDefinition own && GeoPoint.DistanceNm(_state.Position(own), _state.Position(target)) <= NeighbourNm);
                    if (!(atField || near != null && InReach(line, near.Position)) || !InReach(line, raid.Position))
                        continue;
                    sent |= Send(line, raid, atField ? target.name : near.Name);
                }
                if (sent)
                    _state.AlertRaidsMet.Add(raid.MoverId);
            }
        }

        // The group trigger is for raids: a flight the side has identified as one that can't hit ships (a helicopter, a
        // transport or tanker, an AEW, recon or patrol aircraft with no anti-ship weapon in its loadout) is none. One not identified
        // might be, and counts.
        private bool MayBeRaid(KnownEnemy seen, Flight flight)
        {
            if (!seen.Identified)
                return true;
            AircraftSpec spec = _catalog.Aircraft(flight.UnitIni);
            return !spec.Helicopter && Allowed(flight.UnitIni) && AirRoles.Armed(spec.Loadouts.FirstOrDefault(l => l.Name == flight.LoadoutName), AirRole.AntiShip, _catalog);
        }

        // A raid closing on what we have at sea, from two sightings (Commander.Closing).
        private bool Closing(KnownEnemy raid, List<TaskForce> groups)
        {
            double Nearest(GeoPoint p) => groups.Min(g => GeoPoint.DistanceNm(g.Position, p));
            bool tracked = _state.AlertRaidSeen.TryGetValue(raid.MoverId, out var last);
            if (tracked && raid.Seen > last.Seen)
                _state.AlertRaidClosing[raid.MoverId] = Nearest(raid.Position) <= Nearest(last.At) + 1;
            if (!tracked || raid.Seen > last.Seen)
                _state.AlertRaidSeen[raid.MoverId] = (raid.Position, raid.Seen);
            return _state.AlertRaidClosing.TryGetValue(raid.MoverId, out bool closing) && closing;
        }

        // Whether the line's fighters reach a point and get back to the field on the fuel they have, as the AI's retargeting counts it.
        private bool InReach(AlertLine line, GeoPoint point)
        {
            AircraftSpec spec = _catalog.Aircraft(line.UnitIni);
            LoadoutSpec loadout = spec.Loadouts.FirstOrDefault(l => l.Name == line.LoadoutName);
            return loadout != null && 2 * GeoPoint.DistanceNm(_state.Position(_state.Base(line.BaseId)), point) <= spec.RangeNm(loadout) * AirMissionTask.RetargetFuelShare;
        }

        // The line launches SendPerRaid of its armed aircraft at the raid (fewer if fewer are armed). True if any went.
        private bool Send(AlertLine line, KnownEnemy raid, string what)
        {
            // (0.24.1, B1) A line at a field whose runway is out keeps arming but launches nothing; the raid isn't counted as met, so the
            // line sends again, at the next look, once the runway is back if the raid is still there.
            if (BaseStrikes.Grounded(_state, line.BaseId))
                return false;
            int left = line.SendPerRaid;
            bool sent = false;
            foreach (PendingFlight pending in Pending(line).Where(_battles.IsHeldArmed))
            {
                int n = Math.Min(left, _battles.ArmedAirframes(pending).Count());
                if (n <= 0)
                    continue;
                string callsign = Callsign();
                PendingFlight part = _air.Detach(pending, n, callsign);
                if (part == null)
                    continue;
                _air.Launch(part);
                Flight flight = _state.Flights.LastOrDefault(f => f.Name == callsign && f.SquadronId == part.SquadronId);
                if (flight == null)
                    continue;
                left -= n;
                sent = true;
                _state.AlertSorties.Add(new AlertSortie { LineId = line.Id, FlightId = flight.Id, TargetId = raid.MoverId });
                _state.Tell(_state.PlayerSideId, $"{_state.Base(line.BaseId).name}: {callsign} ({n} {_catalog.DisplayName(line.UnitIni)}) launched at a raid on {what}.",
                    MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id).FlightReady = true;
                if (left <= 0)
                    break;
            }
            return sent;
        }

        // The flights sent are flown as the AI flies an interception (AirMissionTask), each step: after the raid's last sighting for
        // AirMissionTask.InterceptLostHours, another raid within its reach, else home. A flight the player takes over (a mission, a course of
        // his own), turned home or gone is no longer ours to fly.
        private void Fly()
        {
            if (_state.AlertSorties.Count == 0)
                return;
            var ai = new SideAiState { SideId = _state.PlayerSideId };
            var flying = new List<(AlertSortie Sortie, AirMissionTask Task)>();
            foreach (AlertSortie sortie in _state.AlertSorties.ToList())
            {
                Flight flight = _state.Flights.FirstOrDefault(f => f.Id == sortie.FlightId);
                bool redirected = flight != null && sortie.AimedAt is GeoPoint aim && flight.Route.Count > 0
                                  && GeoPoint.DistanceNm(flight.Route[flight.Route.Count - 1].Point, aim) > AirOperations.SnapToFieldNm + 5;
                if (flight == null || flight.Returning || flight.Mission != null || redirected)
                {
                    _state.AlertSorties.Remove(sortie);
                    continue;
                }
                var task = new AirMissionTask
                {
                    Mission = AirMission.Intercept, MoverId = flight.Id, SquadronId = flight.SquadronId, UnitIni = flight.UnitIni, LoadoutName = flight.LoadoutName,
                    Callsign = flight.Name, TargetId = sortie.TargetId, AimedAt = sortie.AimedAt, Launched = true,
                };
                ai.Tasks.Add(task);
                flying.Add((sortie, task));
            }
            _context.Ai = ai;
            foreach (var (sortie, task) in flying)
            {
                bool on = task.Execute(_context);
                if (task.TargetId != sortie.TargetId)
                    _state.AlertRaidsMet.Add(task.TargetId);
                sortie.TargetId = task.TargetId;
                sortie.AimedAt = task.AimedAt;
                if (!on)
                    _state.AlertSorties.Remove(sortie);
            }
        }
    }
}

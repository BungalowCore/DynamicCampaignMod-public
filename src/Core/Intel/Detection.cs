using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // Fog of war: each side's sensors (its task forces, flights and bases) pick up enemy groups in range and
    // keep them as contacts:
    // - detected: the contact moves to the group's position, now; seen within half the range, it is identified;
    // - not detected: the last known position stays, growing uncertain; after ForgetAfterHours it is dropped
    //   (a sunk group is only forgotten that way: the side doesn't know it is gone; 0.25, audit F59: the player's map and
    //   Intelligence panel keep showing it as last seen till then, ContactMarkers, from what the contact remembers of it);
    // - (0.25, the audit's batch 1) the player's side drops a contact not seen at a sweep whose last position
    //   one of its sensors looks at closely (ClearEmptySpots: the spot found empty, whether the group sailed off or is gone), or one
    //   on a group a battle showed gone (BattleSightings). The AI's contacts are forgotten as before. (An air contact out of sight is
    //   shown only GoneAirHours, ContactMarkers; its data is kept until forgotten.)
    // (0.23) The player's side sees the enemy's missiles in flight the same way, as air contacts kept on them (SeeSalvos).
    // (Rework O1) The ranges are each unit's real sensors' (Intel/SensorSuite: a ship's, a convoy's, an aircraft's; bases
    // and every submarine range flat as before). A radar holds a contact firm (the above) only within its firm band, SensorSuite.FirmShare of
    // its reach; beyond it, out to the reach, the side gets a datum instead (Datum: a wedge from the sensor, unidentified, nothing exact, in
    // SideIntel.Datums apart from the contacts, so that the side AI, the raids' spotters and everything that plans ignore it until package P).
    // (Rework O2) The player's side also hears the enemy's radars by its ESM (Intel/Esm: 1.5x the radar's reach against the
    // listener, in the bands the set covers, x an OTH set's multiplier, at most 600 nm): a group not held firm but heard is a datum cone from the
    // listener (EsmDatum), unless a radar's datum on it is narrower. A group of the player's in EMCON Off (Intel/Emcon) sees without its radars
    // and no ESM hears it. The reveals enemy fire gave (Intel/Reveals) are dropped here once old.
    // Runs only while the campaign's fogOfWar is on (CampaignSim); SideView gives everyone the full picture
    // otherwise.
    internal sealed class Detection
    {
        public const double ForgetAfterHours = 12;
        // (0.25, the audit's batch 1) An air contact out of sight, its flight still up or landed (a flight
        // lands within the hour, and the player can't tell which): shown this long after it was last seen, fading over it, not
        // ForgetAfterHours (ContactMarkers: display only; the contact itself is kept until forgotten, for whatever plans on it).
        public const double GoneAirHours = 1;
        // A contact's track (Track): measured over TrackHours between fixes; stopped if it moved less than CourseMinNm in
        // that time; unknown again after TrackLostHours out of sight. ((Rework A) TrackHours is an aircraft's; a ship's or a
        // submarine's a sixth of it, 5 min, as they sail 6x on the map (Contact.MapFactor): a mile in it is still 2 kn of real speed.)
        public const double TrackHours = 0.5, CourseMinNm = 1, TrackLostHours = 2;
        // Seen within this share of the sensor's range: identified.
        public const double IdentifyShare = 0.5;
        // (0.25) A contact not seen at a sweep whose last position lies within this share of a sensor's reach
        // (close enough to identify what is there) is found empty and dropped, for the player's side (ClearEmptySpots).
        public const double ClearShare = IdentifyShare;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;

        public Detection(CampaignState state, IUnitCatalog catalog)
        {
            _state = state;
            _catalog = catalog;
        }

        // ((Rework O2: performance is very important) How long the last sweep took (ms), and a hook told of it (a Debug build's log:
        // the first sweep of a session and each slowest yet, Plugin).)
        public double LastSweepMs { get; private set; }
        public static System.Action<double, int> Swept;
        // (The perf test's switch: false, no ESM listening, as before O2.)
        internal bool Listening = true;
        private readonly System.Diagnostics.Stopwatch _sweepClock = new System.Diagnostics.Stopwatch();

        // ---- ((Perf: the campaign map must never chug) The sweep's working sets, kept between sweeps and cleared, not made
        // anew: the movers, the signatures, the movers by id, each side's sensors (pooled Sensor objects, one per group, flight or base: Sensors,
        // `pooled`) and its spotters and ears, the groups seen and held as datums, and the ids to drop. (They keep what
        // the last sweep put in them (references to its movers and sensors) until the next sweep clears them, but nothing reads them between
        // sweeps (Holders, HorizonNm, SensorsOf and RecceOf make their own); of their contents only the pooled sensors' cached Source strings
        // (Sensor.SourceFor) are used again, by the next sweep.) Pruned of the gone every PruneEvery sweeps (Prune). A pure refactor: the
        // same contacts, datums, identifications, sources and order as when each sweep made its own.) ----
        private readonly List<Mover> _movers = new List<Mover>();
        private readonly Dictionary<int, TargetSignature> _signatures = new Dictionary<int, TargetSignature>();
        private readonly Dictionary<int, Mover> _byId = new Dictionary<int, Mover>();
        private readonly List<Sensor> _sensors = new List<Sensor>(), _spotters = new List<Sensor>(), _airSpotters = new List<Sensor>(), _earSensors = new List<Sensor>();
        private readonly HashSet<int> _seen = new HashSet<int>(), _datumsSeen = new HashSet<int>();
        private readonly List<int> _drop = new List<int>();
        private readonly List<Contact> _lost = new List<Contact>();
        // (The sweep's number, and whether one is running: MakeUp trusts a group's stamp taken earlier in the same sweep, no hull changing within
        // one; outside a sweep (Holders, HorizonNm, the fog layer) it checks the hulls as before.)
        private int _sweep;
        private bool _sweeping;
        private const int PruneEvery = 64;

        public void Update()
        {
            _sweepClock.Restart();
            _sweep++;
            _sweeping = true;
            try
            {
                Sweep();
                if (_sweep % PruneEvery == 0)
                    Prune();
            }
            finally
            {
                _sweeping = false;
            }
            // ((Rework O2) The datums' drawing is redone only when a sweep has run: DatumLayer.)
            Revision++;
            LastSweepMs = _sweepClock.Elapsed.TotalMilliseconds;
            Swept?.Invoke(LastSweepMs, LandWalks);
        }

        private void Sweep()
        {
            List<Mover> movers = _movers;
            _state.MoversInto(movers);
            // ((Rework O2) The land check's mask (made once, NavGrid.Land) and this sweep's pairs looked at afresh.)
            _land = Nav?.Land;
            _landSeen.Clear();
            LandWalks = 0;
            // ((Rework O1) How each group looks to sensors, worked out once a sweep for both sides: its size, its height (SignatureOf).)
            Dictionary<int, TargetSignature> signatures = _signatures;
            signatures.Clear();
            // (The movers by id, for the ears' own sizes: made once a sweep when any side listens.)
            Dictionary<int, Mover> byId = _byId;
            // (Cleared at every sweep's start, whether any side listens or not: no mover of an older sweep kept in it.)
            byId.Clear();
            bool byIdMade = false;
            foreach (SideDefinition side in _state.Definition.sides)
            {
                SideIntel intel = _state.IntelOf(side.id);
                bool thin = Knowledge.UnitsSweep(_state, side.id) == Knowledge.Sweep.SubmarinesOnly;
                List<Sensor> sensors = Sensors(side.id, movers, _sensors);
                // ((Perf) The spotters, the aircraft among them (the raid's spotter: SpottedBy) and the ears, picked in one pass, in order.)
                List<Sensor> spotters = _spotters, airSpotters = _airSpotters;
                // ((Rework O2) The side's ears: the player's only (the AI keeps its flat tables until package P), its groups and
                // flights with an ESM set, each with its own size (what the emitter's radar reach is reckoned against: EsmSuite.Hear).)
                List<Sensor> ears = _earSensors;
                spotters.Clear();
                airSpotters.Clear();
                ears.Clear();
                foreach (Sensor s in sensors)
                {
                    if (s.Spotter)
                    {
                        spotters.Add(s);
                        if (s.What == "aircraft")
                            airSpotters.Add(s);
                    }
                    if (Listening && !s.Ears.Empty)
                        ears.Add(s);
                }
                if (ears.Count > 0 && !byIdMade)
                {
                    foreach (Mover m in movers)
                        byId[m.Id] = m;
                    byIdMade = true;
                }
                foreach (Sensor ear in ears)
                {
                    if (!signatures.TryGetValue(ear.MoverId, out TargetSignature size) && byId.TryGetValue(ear.MoverId, out Mover listener))
                        signatures[ear.MoverId] = size = SignatureOf(listener);
                    // (A size not read (0 m²): its kind's reference, so a radar still reaches it.)
                    ear.Rcs4 = size.Rcs4 > 0 ? size.Rcs4 : (ear.What == "aircraft" ? TargetSignature.ReferenceAircraft : TargetSignature.ReferenceShip).Rcs4;
                }
                // (0.25) The groups seen at this sweep (ClearEmptySpots leaves their contacts be).
                HashSet<int> seen = _seen;
                seen.Clear();
                // ((Rework O1) The groups held as datums at this sweep.)
                HashSet<int> datums = _datumsSeen;
                datums.Clear();
                foreach (Mover target in movers)
                {
                    if (target.SideId == side.id)
                        continue;
                    // (0.22 R4) A submarine group alongside a replenishment ship is surfaced: seen as a surface contact (Surfaced).
                    ContactKind kind = KindOf(target);
                    // ((1.0.1, game master takeover, package 4, row 58) A side whose units sweep thin (Knowledge.Thin): its submarine targets only
                    // (a surfaced boat among them); its plan's truth stands for the rest. Fewer targets looked at: never slower.)
                    if (thin && kind != ContactKind.Submarine)
                        continue;
                    bool surfaced = kind == ContactKind.Submarine && Surfaced((TaskForce)target, movers);
                    if (surfaced)
                        kind = ContactKind.Surface;
                    if (!signatures.TryGetValue(target.Id, out TargetSignature looks))
                        signatures[target.Id] = looks = SignatureOf(target);
                    // ((Rework C3) The weather where the target is: the sea state its sonar and a surfaced boat's radar sighting go by.)
                    Sim.WeatherSample there = WeatherAt(target.Position);
                    Sighting sighting = Best(sensors, target.Position, kind, looks, there, surfaced);
                    // ((Rework O1) Firm only within a sensor's firm band; beyond it, out to a radar's reach, a datum (Datum): kept
                    // apart (SideIntel.Datums), nothing plans on it. A firm look from any sensor beats a datum.)
                    // ((Rework O2) Not held firm: an ESM of the side may hear its radars (a group in Full, a flight with a
                    // search radar; Listen). A radar's datum and an ESM's on the same group: the narrower, the more informative, is drawn (the
                    // lesser area, half-angle x the band's span of squared ranges: a radar's wedge from its firm band out to its reach, an
                    // ESM's cone from the listener out to its range; RadarArea, EsmHearing.Area). A firm look beats both.)
                    if (sighting.Share > 1)
                    {
                        var (ear, heard) = ears.Count > 0 ? Listen(ears, target, looks) : (null, default(EsmHearing));
                        // ((Rework O4) A satellite pass's fix still fresh (SatelliteOrbits.HoldsFirm) is kept over a datum: no cone hides it.)
                        if ((heard.Heard || sighting.Datum != null) && intel.Contacts.TryGetValue(target.Id, out Contact fix) && SatelliteOrbits.HoldsFirm(fix, _state.Now))
                        {
                            seen.Add(target.Id);
                            continue;
                        }
                        if (heard.Heard && (sighting.Datum == null || heard.Area < RadarArea(sighting.DatumLook)))
                        {
                            EsmDatum(intel, target, kind, ear, heard);
                            datums.Add(target.Id);
                            seen.Add(target.Id);
                        }
                        else if (sighting.Datum != null)
                        {
                            Datum(intel, target, kind, sighting);
                            datums.Add(target.Id);
                            // (Its last firm contact, if any, is left as it was: no spot found empty.)
                            seen.Add(target.Id);
                        }
                        continue;
                    }
                    Sensor best = sighting.Best;
                    bool identified = sighting.Identified;
                    if (!intel.Contacts.TryGetValue(target.Id, out Contact contact))
                    {
                        intel.Contacts[target.Id] = contact = new Contact { MoverId = target.Id };
                        // ((Rework F4, traits.json "spotter") An enemy group (not a flight) found by one of the player's groups or flights: their
                        // commander's deed. (A contact lost and found again counts again: the conservative reading of "first found".)
                        if (_state.IsPlayerSide(side.id) && target is TaskForce)
                            Sim.Commanders.FirstDetection(_state, best?.MoverId ?? 0);
                    }
                    Track(contact, target.Position, kind, Sim.Movement.MapFactor(target));
                    contact.Kind = kind;
                    contact.Source = best.SourceFor(kind);
                    contact.Position = target.Position;
                    contact.LastSeen = _state.Now;
                    contact.Count = target is TaskForce t ? t.Ships.Count : ((Flight)target).Airframes.Count;
                    // ((Rework O1) Within a radar's firm band; by eye within half its reach and no farther than the target's
                    // VisualIdentificationRange; a flat range within half of it: SensorLook.Identify.)
                    contact.Identified |= identified;
                    // (0.25, audit F59) And what it is, kept for when it is gone from the sea unbeknown to the side.
                    contact.Remember(target);
                    seen.Add(target.Id);
                    // (0.24.3: a spotter is required) Held by a spotter of the side: one in reach of it (Best's share, for the spotters alone).
                    // (The aircraft whose sighting launches a raid stays on the target.) And which: an aircraft that holds it before a ship
                    // or submarine that does (SpottedBy), the one that sees it best of its kind. ((Rework O1) Held firm: a datum
                    // holds no raid's target.)
                    // ((Package 4) None on a thin side: its raids' spotters are its Spot flights near the target, Knowledge.SpotterHolds.)
                    if (!thin && spotters.Count > 0 && Best(spotters, target.Position, kind, looks, there, surfaced) is Sighting held && held.Share <= 1)
                    {
                        intel.Spotted[target.Id] = _state.Now;
                        Sensor aircraft = Best(airSpotters, target.Position, kind, looks, there, surfaced) is Sighting inAir && inAir.Share <= 1 ? inAir.Best : held.Best;
                        intel.SpottedBy[target.Id] = aircraft.MoverId;
                    }
                }
                // ((Rework O1) The datums of this sweep only: a group seen firm or not at all has none.)
                // ((Perf) Each drop below: the ids gathered into one list kept for it (_drop), then removed; no LINQ, no closure.)
                List<int> drop = _drop;
                drop.Clear();
                foreach (int id in intel.Datums.Keys)
                    if (!datums.Contains(id))
                        drop.Add(id);
                foreach (int gone in drop)
                    intel.Datums.Remove(gone);
                drop.Clear();
                foreach (Contact c in intel.Contacts.Values)
                    if ((_state.Now - c.LastSeen).TotalHours > ForgetAfterHours)
                        drop.Add(c.MoverId);
                foreach (int stale in drop)
                    intel.Contacts.Remove(stale);
                if (side.id == _state.PlayerSideId)
                    ClearEmptySpots(intel, sensors, seen);
                drop.Clear();
                foreach (KeyValuePair<int, System.DateTime> s in intel.Spotted)
                    if ((_state.Now - s.Value).TotalHours > ForgetAfterHours)
                        drop.Add(s.Key);
                foreach (int stale in drop)
                    intel.Spotted.Remove(stale);
                drop.Clear();
                foreach (int k in intel.SpottedBy.Keys)
                    if (!intel.Spotted.ContainsKey(k))
                        drop.Add(k);
                foreach (int stale in drop)
                    intel.SpottedBy.Remove(stale);
                if (side.id == _state.PlayerSideId)
                    SeeSalvos(side.id, sensors);
                // ((Rework O2) The reveals enemy fire gave (Intel/Reveals), dropped KeepHours after the strike.)
                Reveals.Forget(intel, _state.Now);
            }
        }

        // ((Perf) Every PruneEvery sweeps: the per-group caches let go of the groups no longer swept (sunk, merged, in port: a
        // group back at sea is worked out again, as on its first sweep), the per-make-up ones of the make-ups no group has now, and the sensor
        // pool of the groups, flights and bases not swept this time. Caches only: what they give is worked out the same again.)
        private readonly HashSet<string> _liveMakeUps = new HashSet<string>();

        private void Prune()
        {
            List<int> drop = _drop;
            drop.Clear();
            foreach (KeyValuePair<int, (long Stamp, string Key, int Sweep)> known in _makeUps)
                if (known.Value.Sweep != _sweep)
                    drop.Add(known.Key);
            foreach (int id in drop)
                _makeUps.Remove(id);
            _liveMakeUps.Clear();
            foreach ((long Stamp, string Key, int Sweep) known in _makeUps.Values)
                _liveMakeUps.Add(known.Key);
            List<string> stale = null;
            foreach (string key in _emitters.Keys)
                if (!_liveMakeUps.Contains(key))
                    (stale ??= new List<string>()).Add(key);
            foreach (string key in _ears.Keys)
                if (!_liveMakeUps.Contains(key))
                    (stale ??= new List<string>()).Add(key);
            if (stale != null)
                foreach (string key in stale)
                {
                    _emitters.Remove(key);
                    _ears.Remove(key);
                }
            List<(string, bool, bool)> staleGroups = null;
            foreach ((string MakeUp, bool Convoy, bool Silent) key in _groups.Keys)
                if (!_liveMakeUps.Contains(key.MakeUp))
                    (staleGroups ??= new List<(string, bool, bool)>()).Add(key);
            if (staleGroups != null)
                foreach ((string, bool, bool) key in staleGroups)
                    _groups.Remove(key);
            drop.Clear();
            foreach (KeyValuePair<int, Sensor> pooled in _pool)
                if (pooled.Value.Sweep != _sweep)
                    drop.Add(pooled.Key);
            foreach (int key in drop)
                _pool.Remove(key);
        }

        // ((Rework O2) Counted up at each sweep: what the map's datum layer redraws on, rather than comparing every datum each frame. ((Rework O3)
        // And at a battle's sightings, BattleSightings: the map's names, fades and arrows redraw on it too.))
        public int Revision { get; private set; }

        // (0.25, the audit's batch 1) The player's contacts not seen at this sweep whose last position one of
        // the side's sensors now looks at closely, for its kind (within ClearShare of its reach): the side sees nothing there, and the
        // contact is dropped, whatever became of its group (sailed off, sunk, in port, merged, landed). The same for a group alive and
        // one gone, so a marker vanishing tells nothing of which: a group sailing out of reach was last seen near the edge of it
        // (share near 1) and fades as ever, while a spot looked at closely and found empty is cleared either way. (The player's only:
        // the AI plans on its contacts, and is left as it was.)
        private void ClearEmptySpots(SideIntel intel, List<Sensor> sensors, HashSet<int> seen)
        {
            // ((Rework O1) Looked at for a target of the reference size of its kind (TargetSignature.Reference), and closely: within what the
            // sensor identifies (SensorLook.Identify: ClearShare of a flat range as before, a radar's firm band).)
            // ((Perf) The contacts not seen gathered into a list kept for it, then looked at: no LINQ.)
            _lost.Clear();
            foreach (Contact c in intel.Contacts.Values)
                if (!seen.Contains(c.MoverId))
                    _lost.Add(c);
            foreach (Contact lost in _lost)
                if (Best(sensors, lost.Position, lost.Kind, TargetSignature.Reference(lost.Kind), WeatherAt(lost.Position)).Close)
                    intel.Contacts.Remove(lost.MoverId);
            _lost.Clear();
        }

        // ((Rework P2, the cast: adding: outside the reach of every sensor of his side that would give a firm contact on that kind of
        // unit, radar, sight and sonar, not ESM (a new pure function beside the sweep), with one sweep of his fastest flight's motion as
        // margin) A side's sensors as they stand now (its groups at sea, its flights but the unarmed rebasing ones, its bases: the sweep's own
        // Sensors, by the real sensors for the player's side), made once and asked of as many points as the caller likes (Watch.Sees). Nothing in
        // the state changes and the sweep's pooled working sets are not touched: a list of its own, made at each call (the game master's, on the
        // plan clock). Its ESM is never asked (ESM excluded, an arrival may spawn in its range): an arrival may come inside his ears' reach.
        // ((C3: a placement made under rain is not inside the next clear sweep) Calm weather at both ends: each sensor's own
        // weather left calm here, the target's in Watch.Sees: only distance decides, the worst case for the arrival.)
        public Watch WatchOf(string sideId)
        {
            var movers = new List<Mover>();
            _state.MoversInto(movers);
            List<Sensor> sensors = Sensors(sideId, movers);
            foreach (Sensor sensor in sensors)
                sensor.Weather = default;
            return new Watch(sensors);
        }

        // A side's sensors held for the game master's tests (WatchOf).
        public sealed class Watch
        {
            private readonly List<Sensor> _sensors;

            internal Watch(List<Sensor> sensors)
            {
                _sensors = sensors;
            }

            public int Count => _sensors.Count;

            // Whether any of them would see a unit of `kind` that looks like `looks` at `at`, `marginNm` nearer than it is: within a sensor's reach
            // (its radar's Edge, a datum's band included: a wedge popping up from nothing would tell the same as a contact), or within what it
            // identifies by eye (Identify); a submarine by sonar alone (SensorLook for ContactKind.Submarine). Land is not looked at here (the
            // sweep's land check would only cut a radar's reach: counting it whole keeps an arrival further out, never nearer). ((C3)
            // Calm weather where the sensor is (WatchOf) and at `at`: the reach a clear sweep would have, never the rain's cut.) No ESM.
            public bool Sees(GeoPoint at, ContactKind kind, in TargetSignature looks, double marginNm)
            {
                Sim.WeatherSample there = default;
                foreach (Sensor sensor in _sensors)
                {
                    double nm = System.Math.Max(0, GeoPoint.DistanceNm(sensor.Position, at) - marginNm);
                    if (nm > sensor.MaxNm)
                        continue;
                    SensorLook look = sensor.Look(kind, looks, there, false);
                    if (look.Edge > 0 && nm <= look.Edge || look.Identify > 0 && nm <= look.Identify)
                        return true;
                }
                return false;
            }
        }

        // (Rework P2) What a group of these classes would look like to sensors, before it exists (the game master's placement test): as SignatureOf
        // reads a task force, its biggest ship's size and identification range; a class whose data wasn't read counts as the reference ship.
        public static TargetSignature SignatureOf(IUnitCatalog catalog, IEnumerable<string> classes)
        {
            double rcs = 0, vid = 0;
            foreach (string unit in classes)
            {
                SightFacts sight = catalog.Ship(unit)?.Sight;
                rcs = System.Math.Max(rcs, sight?.RcsM2 ?? TargetSignature.ReferenceShip.RcsM2);
                vid = System.Math.Max(vid, sight?.VidNm ?? TargetSignature.ReferenceShip.VidNm);
            }
            return rcs > 0 ? new TargetSignature(rcs, vid) : TargetSignature.ReferenceShip;
        }

        // ((1.0.4 contact rings: its own sensor picture) For opening a contact only (Sim/Battles.EnemyHolds): whether
        // a unit of `sideId` (a group, a flight, a base with its radar's state) has `target` within what its sweep would find, the sweep's own test
        // (Sensors, Best: the side's profiles, the weather at both ends; a firm look, Share 1 or less). For a side that sweeps thin
        // (Knowledge.Thin), whose sweep leaves his surface groups and flights to its plan's truth: the hold it would have had. Nothing is written
        // to its picture, and its sweep stays thin. The side's sensors are made once a step (BeginHolds, from Detect; or whenever the clock has
        // moved), into a pool of their own: nothing allocated once warm.
        public bool UnitsHold(string sideId, Mover target)
        {
            if (sideId == null || target == null)
                return false;
            // ((Review J) Kept per side: with two enemy sides each is made once a step, never in turn.)
            if (!_holds.TryGetValue(sideId, out HoldSet set))
                _holds[sideId] = set = new HoldSet();
            if (set.At != _state.Now || set.Generation != _holdGeneration)
            {
                _state.MoversInto(_holdMovers);
                Sensors(sideId, _holdMovers, set.Sensors, set.Pool);
                set.At = _state.Now;
                set.Generation = _holdGeneration;
                HoldBuilds++;
            }
            ContactKind kind = KindOf(target);
            TargetSignature looks = SignatureOf(target);
            return Best(set.Sensors, target.Position, kind, looks, WeatherAt(target.Position)).Share <= 1;
        }

        // ((1.0.4 contact rings, S6.1: a submarine a group holds is fought at the group's own ring, so she is met where its sensors find her) How
        // far `group`'s own sensors find a submarine now: the sweep's sensor for it (SensorOf: the player's side by its real sensors, an AI side
        // by its flat table) and its look at the reference submarine (Sensor.Look, the weather where it is), the firm reach. The game master's
        // timed attack times its boat by it (Rhythm.MeetNm).
        public double SubmarineReachNm(TaskForce group)
        {
            if (group == null)
                return 0;
            Sensor sensor = SensorOf(group, _state.IsPlayerSide(group.SideId));
            sensor.Weather = WeatherAt(group.Position);
            return sensor.Look(ContactKind.Submarine, TargetSignature.Reference(ContactKind.Submarine), sensor.Weather, false).Firm;
        }

        // ((1.0.4) A new step's look: the sensors UnitsHold reads made again at their next use, wherever the units are now.)
        public void BeginHolds() => _holdGeneration++;

        private readonly Dictionary<string, HoldSet> _holds = new Dictionary<string, HoldSet>();
        private readonly List<Mover> _holdMovers = new List<Mover>();
        private int _holdGeneration;

        // One side's sensors for UnitsHold, with their own pool, the step (clock and BeginHolds' generation) they were made for.
        private sealed class HoldSet
        {
            public readonly List<Sensor> Sensors = new List<Sensor>();
            public readonly Dictionary<int, Sensor> Pool = new Dictionary<int, Sensor>();
            public System.DateTime At;
            public int Generation = -1;
        }

        // (For the tests: how many times UnitsHold made the side's sensors, once a step at most however many pairs ask.)
        internal int HoldBuilds;

        // (0.24.3: any AI unit holding the raid's target is put into the raid's battle) The side's spotters, flights and groups
        // alike, that hold `target` on their own sensors right now: within reach of it (as Update's hold: Best's share, 1 or less).
        public List<Mover> Holders(string sideId, Mover target)
        {
            List<Mover> movers = _state.Movers.ToList();
            ContactKind kind = KindOf(target);
            bool surfaced = kind == ContactKind.Submarine && Surfaced((TaskForce)target, movers);
            if (surfaced)
                kind = ContactKind.Surface;
            Sim.WeatherSample there = WeatherAt(target.Position);
            TargetSignature looks = SignatureOf(target);
            // ((Rework O1) Firm: within its firm band, a datum holds nothing. ((Rework O2) Not through land: Best.)
            _land = Nav?.Land;
            _landSeen.Clear();
            var one = new List<Sensor>(1) { null };
            return Sensors(sideId, movers).Where(s =>
                {
                    if (!s.Spotter)
                        return false;
                    one[0] = s;
                    return Best(one, target.Position, kind, looks, there, surfaced).Share <= 1;
                })
                .Select(s => movers.FirstOrDefault(m => m.Id == s.MoverId)).Where(m => m != null).ToList();
        }

        // (Rework C3) The weather's rules (set by CampaignSim; null: none, a test's Detection alone) and the weather at a point now (calm with
        // none: every range as it is).
        public Sim.WeatherEffects Weather;

        private Sim.WeatherSample WeatherAt(GeoPoint p) => Weather?.At(p) ?? default;

        // Distance as a share of the sensor's range, for the sensor that sees it best (<= 1: seen). (Rework C3) Each range cut by the
        // weather (Sensor.Reach: WeatherRules.RangeFactor, the searcher's own weather and `atTarget`'s, `surfaced` a boat on the surface).
        // ((Rework O1) Each range its real sensors' against `looks` (SensorSuite: the target's size and height), in three
        // (SensorLook): Share is the distance over the sensor's firm band (<= 1: a firm contact, Best the sensor that holds it best); Identified
        // whether one tells what it is (within its Identify range); Close whether one looks at it closely (the same range: ClearEmptySpots);
        // Datum the nearest sensor that sees it only beyond its firm band, out to its reach (none when any holds it firm), with its look.)
        // (A struct: one a target a sweep, no allocation.)
        private struct Sighting
        {
            public double Share;
            public Sensor Best, Datum;
            public SensorLook DatumLook;
            public double DatumDistanceNm;
            public bool Identified;
            public bool Close => Identified;
        }

        // ((Rework O2) A ship's or a base's radar doesn't see past land (LandBlocks): where the sensor would see the target
        // farther, firmer or better identified by its radar than by its eyes and its air group alone (Sensor.Blocked), and so better the
        // sweep's sighting, the land is looked at once (cached for the sweep), and its eyes' look stands in if land is in the way.)
        private Sighting Best(List<Sensor> sensors, GeoPoint at, ContactKind kind, in TargetSignature looks, Sim.WeatherSample atTarget = default, bool surfaced = false)
        {
            var sighting = new Sighting { Share = double.MaxValue, DatumDistanceNm = double.MaxValue };
            foreach (Sensor sensor in sensors)
            {
                // ((Rework O2, performance) Culled by distance before any look is worked out: beyond the farthest the sensor sees
                // anything (SensorProfile.MaxNm), nothing to look at.)
                double nm = GeoPoint.DistanceNm(sensor.Position, at);
                if (nm > sensor.MaxNm)
                    continue;
                SensorLook look = sensor.Look(kind, looks, atTarget, surfaced);
                if (look.Edge <= 0)
                    continue;
                if (nm > look.Edge && nm > look.Identify)
                    continue;
                if (sensor.Grounded && _land != null && LandMatters(kind, looks))
                {
                    SensorLook eyes = sensor.BlockedLook(kind, looks, atTarget, surfaced);
                    bool radar = nm <= look.Firm && nm > eyes.Firm || nm <= look.Identify && nm > eyes.Identify || nm <= look.Edge && nm > eyes.Edge;
                    bool better = (look.Firm > 0 && nm / look.Firm < sighting.Share) || (!sighting.Identified && nm <= look.Identify)
                                  || (sighting.Share > 1 && nm < sighting.DatumDistanceNm);
                    if (radar && better && LandBlocks(sensor, at))
                    {
                        look = eyes;
                        if (look.Edge <= 0 || nm > look.Edge && nm > look.Identify)
                            continue;
                    }
                }
                double firm = look.Firm > 0 ? nm / look.Firm : double.MaxValue;
                if (firm < sighting.Share)
                {
                    sighting.Share = firm;
                    sighting.Best = sensor;
                }
                sighting.Identified |= nm <= look.Identify;
                // (The datum takes the nearest sensor that holds it so: every wedge has the same angle, so the nearest is the narrowest.)
                if (firm > 1 && nm <= look.Edge && nm < sighting.DatumDistanceNm)
                {
                    sighting.Datum = sensor;
                    sighting.DatumLook = look;
                    sighting.DatumDistanceNm = nm;
                }
            }
            if (sighting.Share <= 1)
                sighting.Datum = null;
            return sighting;
        }

        // ---- (Rework O2: land between a ship's or base's sensor and its target blocks its radar and ESM; airborne sensors
        // look over land) The land check ----
        // - who: the player's side's grounded sensors (its groups at sea and its bases: Sensor.Grounded with Sensor.LandChecks; never a flight,
        //   an E-2C or a carrier's air-group floor, which fly over it; never the AI's flat tables, untouched until package P);
        // - what it blocks: their radars (and a base's flat coastal radar) and a ship's ESM (Listen); not their eyes, nor sonar;
        // - on what: a ship, a surfaced boat and a low flyer (an aircraft high is above the land in between); the emitter heard likewise;
        // - how: the theatre's LandMask (Geo/LandMask: a pixel bitset, a coarse "near land" raster skipping open sea in a handful of look-ups,
        //   an integer pixel walk with an early exit; an end's own land skipped, a base's out to 30 nm so an airfield or a port doesn't block
        //   itself, a ship's at sea its own pixel or two; a group in port is no sensor at all, off the map: CampaignState.Movers),
        //   only for a pair within the sensor's reach whose radar would better the sweep's sighting (Best), each pair once a sweep
        //   (_landSeen, cleared at Update; no allocation in the walk).
        public Geo.NavGrid Nav;
        private Geo.LandMask _land;
        private readonly Dictionary<(int Sensor, double Lat, double Lon), bool> _landSeen = new Dictionary<(int, double, double), bool>();

        private static bool LandMatters(ContactKind kind, in TargetSignature looks) => kind == ContactKind.Surface || kind == ContactKind.Air && looks.Low;

        private bool LandBlocks(Sensor sensor, GeoPoint at)
        {
            var key = (sensor.Key, at.Lat, at.Lon);
            if (_landSeen.TryGetValue(key, out bool blocked))
                return blocked;
            // (A base skips its own coast out to LandMask.BaseLeadNm (an inland airfield, a port's quays), a ship at sea
            // only its own pixel or two (ShipLeadNm), the target's end likewise.)
            blocked = _land.Between(sensor.Position, at, sensor.MoverId == 0 ? Geo.LandMask.BaseLeadNm : Geo.LandMask.ShipLeadNm, Geo.LandMask.ShipLeadNm);
            _landSeen[key] = blocked;
            LandWalks++;
            return blocked;
        }

        // (The perf test's and the log's) The land walks of the last sweep.
        internal int LandWalks;

        // (Rework O1, the cone) A wedge's half-angle: the bearing a search radar gives beyond its firm band is known to a
        // few degrees, not its range. One figure for every radar (the data's BeamWidth isn't read: kept simple).
        public const double DatumHalfAngleDeg = 7.5;
        // The wedge's axis is off the true bearing by a seeded error of up to this share of the half-angle (±6°): the group
        // stays inside the wedge, but not on its axis. Stable for a target, a sensor and an hour of game time (DatumBearingError), so the wedge
        // doesn't jitter from sweep to sweep and a loaded game runs on as the original.
        public const double DatumErrorShare = 0.8;

        // The seeded error (degrees) for `targetId` seen by `sensorId` in the hour of `now`: a fixed integer hash (not string.GetHashCode,
        // which differs between runs), mapped to [-DatumErrorShare, +DatumErrorShare] x DatumHalfAngleDeg.
        // ((Rework O2) An ESM cone's within its own half-width (`halfAngleDeg`), as a radar wedge's within DatumHalfAngleDeg.)
        public static double DatumBearingError(int targetId, int sensorId, System.DateTime now, double halfAngleDeg = DatumHalfAngleDeg)
        {
            unchecked
            {
                ulong x = (ulong)(uint)targetId * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)sensorId * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(now.Ticks / System.TimeSpan.TicksPerHour) * 0x165667B19E3779F9UL;
                x ^= x >> 33;
                x *= 0xFF51AFD7ED558CCDUL;
                x ^= x >> 33;
                x *= 0xC4CEB9FE1A85EC53UL;
                x ^= x >> 33;
                double u = (x >> 11) * (1.0 / (1UL << 53));
                return (2 * u - 1) * DatumErrorShare * halfAngleDeg;
            }
        }

        // (Rework O1: beyond the firm band, out to the reach, a datum: a rough area, unidentified, no exact position; the
        // cone) A group seen only beyond a radar's firm band: the side's datum on it (SideIntel.Datums), set anew each sweep from the
        // nearest sensor that holds it so (Best: the narrowest wedge): a wedge anchored where that sensor is now (DatumFrom), along its bearing
        // to the group off by the seeded error (DatumBearingDeg: DatumBearingError, the group still inside),
        // from its firm-band edge (DatumInnerNm, "the horizon") out to its reach (DatumOuterNm, the fog's edge), DatumHalfAngleDeg each side;
        // the group is somewhere in it. Shown at the middle of the wedge (Position: on its axis, halfway between the two), unidentified, no
        // count, no names, no track: nothing exact. The wedge stays where it was taken until the next sweep, whatever the sensor does since.
        private void Datum(SideIntel intel, Mover target, ContactKind kind, Sighting sighting)
        {
            if (!intel.Datums.TryGetValue(target.Id, out Contact datum))
                intel.Datums[target.Id] = datum = new Contact { MoverId = target.Id };
            Sensor from = sighting.Datum;
            datum.Kind = kind;
            datum.DatumOf = DatumKind.Radar;
            datum.Source = from.SourceFor(kind);
            datum.LastSeen = _state.Now;
            datum.Identified = false;
            datum.Count = 0;
            datum.DatumFrom = from.Position;
            datum.DatumSensorId = from.MoverId;
            // (Its axis off the true bearing by the seeded error: the label sits on it, at the wedge's middle.)
            double axis = GeoPoint.BearingDeg(from.Position, target.Position) + DatumBearingError(target.Id, from.MoverId, _state.Now);
            datum.DatumBearingDeg = (axis % 360 + 360) % 360;
            datum.DatumInnerNm = sighting.DatumLook.Firm;
            datum.DatumOuterNm = sighting.DatumLook.Edge;
            datum.DatumHalfAngleDeg = DatumHalfAngleDeg;
            datum.Position = GeoPoint.Offset(from.Position, datum.DatumBearingDeg, (datum.DatumInnerNm + datum.DatumOuterNm) / 2);
        }

        // (Rework O2) A radar datum's wedge's size, to weigh against an ESM cone's (EsmHearing.Area): its half-angle x (reach² - firm band²).
        private static double RadarArea(SensorLook look) => DatumHalfAngleDeg * (look.Edge * look.Edge - look.Firm * look.Firm);

        // (Rework O2) Whether one of the side's ears (`ears`: its sensors with an ESM set) hears `target`'s radars: a group in
        // Full (Emcon.Radiates; the AI's always) or a flight, with search radars (EmittersOf; a submarine group none), within an ESM's range of
        // a radar of a band it covers (EsmSuite.Hear). The ear that gives the narrowest cone, and what it heard; none: (null, not Heard).
        // ((Performance) Culled by distance first: an ear beyond EsmSuite.MaxNm hears nothing, and the target's
        // emitters are looked up only once one is in reach. A ship's ears don't hear a ship or a low flyer behind land (LandBlocks,
        // only for an ear that would better what is heard), a flight's hear over it.)
        private (Sensor Ear, EsmHearing Heard) Listen(List<Sensor> ears, Mover target, in TargetSignature looks)
        {
            Sensor best = null;
            EsmHearing heard = default;
            EmitterSuite emitters = null;
            bool lowOrShip = target is TaskForce || looks.Low;
            foreach (Sensor ear in ears)
            {
                double nm = GeoPoint.DistanceNm(ear.Position, target.Position);
                if (!EsmSuite.InReach(nm))
                    continue;
                if (emitters == null)
                {
                    if (!Emcon.Radiates(_state, target))
                        return (null, default);
                    emitters = EmittersOf(target);
                    if (emitters.Empty)
                        return (null, default);
                }
                EsmHearing h = ear.Ears.Hear(emitters, ear.Rcs4, nm);
                if (h.Heard && (!heard.Heard || h.Area < heard.Area) && !(ear.Grounded && _land != null && lowOrShip && LandBlocks(ear, target.Position)))
                {
                    best = ear;
                    heard = h;
                }
            }
            return (best, heard);
        }

        // (Rework O2) A group's or a flight's search radars as an ESM hears them (Intel/EmitterSuite): a flight its type's; a task force all its
        // classes' (worked out once a make-up, as GroupSensors); a group of submarines none (they don't radiate submerged).
        private readonly Dictionary<string, EmitterSuite> _emitters = new Dictionary<string, EmitterSuite>();

        public EmitterSuite EmittersOf(Mover mover)
        {
            if (mover is Flight flight)
                return EmitterSuite.Of(_catalog.Aircraft(flight.UnitIni)?.Sight);
            if (!(mover is TaskForce group) || group.Ships.Count == 0)
                return EmitterSuite.None;
            // ((Performance) Its make-up's suite, shared by every group of the same classes; the key the group's own, kept while
            // its hulls are the same (MakeUp: no string made each sweep).)
            string key = MakeUp(group);
            if (!_emitters.TryGetValue(key, out EmitterSuite suite))
                _emitters[key] = suite = AllSubmarines(group) ? EmitterSuite.None
                    : group.Ships.Select(s => s.UnitIni).Distinct().Where(u => !_catalog.IsSubmarine(u))
                        .Select(u => EmitterSuite.Of(_catalog.Ship(u)?.Sight)).Aggregate(EmitterSuite.None, EmitterSuite.Merge);
            return suite;
        }

        // ((Perf) Whether every hull of `group` is a submarine (true for none, as LINQ's All): a plain loop, the sweep asks it
        // of every group as a target and as a sensor, and the All's closure on the catalog allocated each time.)
        private bool AllSubmarines(TaskForce group)
        {
            List<Hull> ships = group.Ships;
            for (int i = 0; i < ships.Count; i++)
                if (!_catalog.IsSubmarine(ships[i].UnitIni))
                    return false;
            return true;
        }

        // (A group's make-up key (ClassKey), worked out again only when its hulls changed: a stamp of their number and ids
        // (a hull moved in or out, merged or split, changes it), checked each sweep without allocating.)
        // ((Perf) And within a sweep the stamp taken once: a group is asked for its make-up three or four times a sweep
        // (its sensors, silent and not, its ears, its emitters), its hulls the same throughout (Sweep: the sweep that last checked it; outside a
        // sweep it is checked every time, as before). Pruned of the groups no longer swept (Prune).)
        private readonly Dictionary<int, (long Stamp, string Key, int Sweep)> _makeUps = new Dictionary<int, (long, string, int)>();

        private string MakeUp(TaskForce group)
        {
            bool known = _makeUps.TryGetValue(group.Id, out var made);
            if (known && _sweeping && made.Sweep == _sweep)
                return made.Key;
            long stamp = group.Ships.Count;
            foreach (Hull hull in group.Ships)
                stamp = unchecked(stamp * 1000003 + hull.Id);
            int sweep = _sweeping ? _sweep : made.Sweep;
            if (known && made.Stamp == stamp)
            {
                if (made.Sweep != sweep)
                    _makeUps[group.Id] = (stamp, made.Key, sweep);
                return made.Key;
            }
            string key = ClassKey(group);
            _makeUps[group.Id] = (stamp, key, sweep);
            return key;
        }

        // (Rework O2: ESM gives a datum cone along the bearing, its half-width from the ESM's AngularResolution, no range) A
        // group heard by one of the side's ESM sets (and not held firm, nor by a narrower radar datum): its datum (SideIntel.Datums, as a radar's)
        // a cone from where the listener is now (DatumFrom) along its bearing to the group off by the seeded error (DatumBearingError within
        // the cone's own half-width), from the listener (DatumInnerNm 0: no range known) out to the ESM's range on that radar (DatumOuterNm),
        // the ESM's half-width each side; shown at the middle of its axis; "Unknown emitter (ESM)", nothing identified (O5/O6 may later name
        // the radar heard).
        private void EsmDatum(SideIntel intel, Mover target, ContactKind kind, Sensor ear, EsmHearing heard)
        {
            if (!intel.Datums.TryGetValue(target.Id, out Contact datum))
                intel.Datums[target.Id] = datum = new Contact { MoverId = target.Id };
            datum.Kind = kind;
            datum.DatumOf = DatumKind.Esm;
            datum.Source = ear.EsmSource();
            datum.LastSeen = _state.Now;
            datum.Identified = false;
            datum.Count = 0;
            datum.DatumFrom = ear.Position;
            datum.DatumSensorId = ear.MoverId;
            double axis = GeoPoint.BearingDeg(ear.Position, target.Position) + DatumBearingError(target.Id, ear.MoverId, _state.Now, heard.HalfAngleDeg);
            datum.DatumBearingDeg = (axis % 360 + 360) % 360;
            datum.DatumInnerNm = 0;
            datum.DatumOuterNm = heard.OuterNm;
            datum.DatumHalfAngleDeg = heard.HalfAngleDeg;
            datum.Position = GeoPoint.Offset(ear.Position, datum.DatumBearingDeg, heard.OuterNm / 2);
        }

        // (Rework O1) How a group looks to sensors (SensorSuite): a flight its type's RCS (AircraftSpec.RcsM2) and VisualIdentificationRange,
        // low or high by its mission (LowLevel); a task force its biggest ship's RCS and VisualIdentificationRange ([SensorData]: a carrier's
        // VeryLarge 100,000 m² shows her group as far as she is seen). A unit whose data wasn't read counts as the reference of its kind.
        public TargetSignature SignatureOf(Mover mover)
        {
            if (mover is Flight flight)
            {
                AircraftSpec spec = _catalog.Aircraft(flight.UnitIni);
                return new TargetSignature(spec?.RcsM2 ?? TargetSignature.ReferenceAircraft.RcsM2, spec?.Sight?.VidNm ?? TargetSignature.ReferenceAircraft.VidNm,
                    LowLevel(flight, _state));
            }
            double rcs = 0, vid = 0;
            foreach (Hull hull in ((TaskForce)mover).Ships)
            {
                SightFacts sight = _catalog.Ship(hull.UnitIni)?.Sight;
                rcs = System.Math.Max(rcs, sight?.RcsM2 ?? TargetSignature.ReferenceShip.RcsM2);
                vid = System.Math.Max(vid, sight?.VidNm ?? TargetSignature.ReferenceShip.VidNm);
            }
            return rcs > 0 ? new TargetSignature(rcs, vid) : TargetSignature.ReferenceShip;
        }

        // (Rework O1: aircraft altitude by mission profile, no new control) A flight flying low: a strike or an anti-ship
        // raid (its loadout's role, AirRoles: Strike, AntiShip) not on its way home, within SensorSuite.LowLevelNm of its aim (the base it strikes,
        // StrikeBase; else the end of its route: where a raid is vectored onto its target). Everything else flies high: transit, CAP, AEW,
        // patrol, and a strike still far out or going home.
        // (Attack missions only: a strike-loaded flight ferried to a friendly field or carrier (its route's end within
        // FriendlyAimNm of one of its side's bases or groups), or on any standing mission but StrikeBase (CAP, cover, search, refuelling), flies
        // high as any transit.)
        public const double FriendlyAimNm = 10;

        public static bool LowLevel(Flight flight, CampaignState state)
        {
            if (flight == null || flight.Returning)
                return false;
            AirRole role = AirRoles.Of(flight.LoadoutName);
            if (role != AirRole.Strike && role != AirRole.AntiShip)
                return false;
            GeoPoint? aim = null;
            // ((Perf) The look-ups in plain loops: the sweep asks it of every strike-loaded flight each sweep, and the LINQ with
            // its closures allocated each time. The same first base, the same any.)
            if (flight.Mission?.Kind == MissionKind.StrikeBase)
            {
                if (state?.Definition?.bases is List<BaseDefinition> bases)
                    foreach (BaseDefinition b in bases)
                        if (b.id == flight.Mission.BaseId)
                        {
                            if (state.OwnerOf(b.id) != flight.SideId)
                                aim = state.Position(b);
                            break;
                        }
            }
            // ((Rework I3) A strike on the rail: low near its node too.)
            else if (flight.Mission?.Kind is MissionKind.StrikeRail or MissionKind.StrikeSite or MissionKind.FrontSupport)
                aim = flight.Mission.Point;
            else if (flight.Mission == null && flight.Route.Count > 0)
            {
                GeoPoint end = flight.Route[flight.Route.Count - 1].Point;
                bool friendly = false;
                if (state != null)
                {
                    foreach (BaseDefinition b in state.Definition.bases)
                        if (state.OwnerOf(b.id) == flight.SideId && GeoPoint.DistanceNm(state.Position(b), end) <= FriendlyAimNm)
                        {
                            friendly = true;
                            break;
                        }
                    if (!friendly)
                        foreach (TaskForce t in state.TaskForces)
                            if (t.SideId == flight.SideId && t.AtSea && GeoPoint.DistanceNm(t.Position, end) <= FriendlyAimNm)
                            {
                                friendly = true;
                                break;
                            }
                }
                if (!friendly)
                    aim = end;
            }
            return aim is GeoPoint p && GeoPoint.DistanceNm(flight.Position, p) <= SensorSuite.LowLevelNm;
        }

        // (0.23: the weapon is visible on the map travelling to the target, seen as the enemy's flights are) The
        // enemy's stand-off missiles in flight (CampaignState.Salvos), seen by the player's side as an air contact: within a
        // sensor's air range, where they are at the sweep, identified within IdentifyShare. Kept on the salvo (Salvo.Sighting), not
        // among the side's contacts: nothing plans on them, and they make no contact. What the map shows of them: SalvoView.
        private void SeeSalvos(string sideId, List<Sensor> sensors)
        {
            foreach (Salvo salvo in _state.Salvos)
            {
                if (salvo.SideId == sideId)
                    continue;
                // ((Rework O1) A missile's size and height: TargetSignature.Missile. Seen firm only, within a radar's firm band: the
                // salvo's marker has no datum of its own.)
                Sighting sighting = Best(sensors, salvo.Position, ContactKind.Air, TargetSignature.Missile);
                if (sighting.Share > 1)
                    continue;
                Sensor best = sighting.Best;
                bool identified = sighting.Identified;
                Contact contact = salvo.Sighting ??= new Contact { MoverId = salvo.Id, Kind = ContactKind.Air };
                Track(contact, salvo.Position, ContactKind.Air);
                contact.Source = best.SourceFor(ContactKind.Air);
                contact.Position = salvo.Position;
                contact.LastSeen = _state.Now;
                contact.Count = salvo.Count;
                contact.Identified |= identified;
            }
        }

        // Where a contact made from a battle played says it came from (Contact.Source).
        public const string BattleSource = "our units in the battle";

        // (Rework N3) An enemy group that attacked a side's lane traffic (Sim/Lanes/LaneAttrition): the side gets a datum, a contact where it
        // is now, as a sighting gives one (its kind, its track, seen now; `source` what told of it), identified only if it was before, as
        // many as it was known to be (1 when new). A known threat on the lane from the next weighing (Lanes). Under the fog only: without
        // it the side sees everything.
        public void Datum(string sideId, Mover mover, string source)
        {
            if (!_state.Definition.fogOfWar || mover == null || sideId == null || mover.SideId == sideId)
                return;
            SideIntel intel = _state.IntelOf(sideId);
            if (!intel.Contacts.TryGetValue(mover.Id, out Contact contact))
                intel.Contacts[mover.Id] = contact = new Contact { MoverId = mover.Id, Count = 1 };
            ContactKind kind = KindOf(mover);
            Track(contact, mover.Position, kind, Sim.Movement.MapFactor(mover));
            contact.Kind = kind;
            contact.Source = source;
            contact.Position = mover.Position;
            contact.LastSeen = _state.Now;
            if (contact.Identified)
                contact.Count = mover is TaskForce t ? t.Ships.Count : ((Flight)mover).Airframes.Count;
            contact.Remember(mover);
        }

        // (Rework O4: a pass of the player's satellite reveals everything under its swath at sea as firm, identified contacts at
        // the pass time) A satellite pass of `sideId`'s saw `mover` (Intel/SatelliteWatch.Reveal): a firm contact where it is now, seen now, its
        // track as a sighting's; identified by a camera or a radar (`identified`), an ELINT's located only (identified only if it was before);
        // its count all it has once identified (as a detection's), else as many as were known (1 when new). Its datum, if any, is dropped (the
        // firm fix is the better picture: the sweep keeps it over a new datum while fresh, SatelliteOrbits.HoldsFirm). Not a spotter's sighting:
        // no raid launches on a pass (SideIntel.Spotted untouched). Under the fog only. The map's drawings follow it at once (Revision).
        public void SatelliteFix(string sideId, Mover mover, string source, bool identified)
        {
            if (!_state.Definition.fogOfWar || mover == null || sideId == null || mover.SideId == sideId)
                return;
            SideIntel intel = _state.IntelOf(sideId);
            if (!intel.Contacts.TryGetValue(mover.Id, out Contact contact))
                intel.Contacts[mover.Id] = contact = new Contact { MoverId = mover.Id, Count = 1 };
            ContactKind kind = KindOf(mover);
            if (kind == ContactKind.Submarine && mover is TaskForce boats)
            {
                _state.MoversInto(_movers);
                if (Surfaced(boats, _movers))
                    kind = ContactKind.Surface;
            }
            Track(contact, mover.Position, kind, Sim.Movement.MapFactor(mover));
            contact.Kind = kind;
            contact.Source = source;
            contact.Position = mover.Position;
            contact.LastSeen = _state.Now;
            contact.Identified |= identified;
            if (contact.Identified)
                contact.Count = mover is TaskForce t ? t.Ships.Count : ((Flight)mover).Airframes.Count;
            contact.Remember(mover);
            intel.Datums.Remove(mover.Id);
            Revision++;
        }

        // (0.23: what our units see in a played battle becomes campaign contacts, at campaign positions, with the
        // battle's time, identified if identified in it; before, nothing seen in a battle reached the map) After a battle played
        // (Battles.Apply), each enemy group with a unit the player's side held a live track on in it (`sighted`: by tag, true once
        // identified; Game/Battle/BattleSession) still afloat or aloft is a contact of the player's side: where the group is on the
        // map now (where it ended the battle: Battles.KeepPositions), seen now (the campaign's clock stands still in a battle),
        // identified if any of it was identified there (and once identified, ever), its track as a detection's. How many: once
        // identified, all it has (as a detection's: it is known ship by ship); else as many as were seen of it still there, or as an
        // older contact on it had, the more. A group whose units seen were all lost isn't given away by those it has left. Under the
        // fog only, as Update; none read (an auto-resolved battle, or the read failed), nothing.
        // (0.25, the audit's batch 1) And first, played or auto-resolved, the player's contacts on the enemy groups
        // the battle showed gone (no longer at sea nor in the air after it): one with a unit our side held a track on in it, or one
        // wiped out (all its units in it lost) that the report names (Scoring.SightOf: held as a contact, identified, or killed by
        // us). The player knows they are gone: no contact lingers on them (ContactMarkers would show it as last seen).
        public void BattleSightings(BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, bool> sighted)
        {
            if (!_state.Definition.fogOfWar)
                return;
            // ((Rework O3) What the map redraws on is told a battle's sightings at once, as a sweep (Revision): the arrows
            // (UI/Map/ReckonLayer) follow them and vanish for a contact now in sight, even while paused; the datums redraw alike, harmlessly.)
            Revision++;
            string player = plan.Engagement.PlayerSideId;
            SideIntel intel = _state.IntelOf(player);
            System.Func<BattleUnit, Sim.Scoring.Sight> sight = Sim.Scoring.SightOf(_state, plan, destroyed, sighted);
            foreach (IGrouping<Mover, BattleUnit> gone in plan.Units.Where(u => u.SideId != player).GroupBy(u => (Mover)u.TaskForce ?? u.Flight)
                         .Where(g => g.Key != null && intel.Contacts.ContainsKey(g.Key.Id) && _state.Mover(g.Key.Id) != g.Key))
                if (sighted != null && gone.Any(u => sighted.ContainsKey(u.Tag))
                    || gone.All(u => destroyed.Contains(u.Tag)) && gone.Any(u => sight(u) != Sim.Scoring.Sight.Unseen))
                    intel.Contacts.Remove(gone.Key.Id);
            if (sighted == null)
                return;
            foreach (IGrouping<Mover, BattleUnit> group in plan.Units.Where(u => u.SideId != player && sighted.ContainsKey(u.Tag))
                         .GroupBy(u => (Mover)u.TaskForce ?? u.Flight).Where(g => g.Key != null))
            {
                Mover mover = group.Key;
                int seen = group.Where(u => !destroyed.Contains(u.Tag)).Select(u => u.Tag).Distinct().Count();
                // (Not one gone from the map: sunk or landed, or back in port.)
                if (seen == 0 || _state.Mover(mover.Id) != mover)
                    continue;
                if (!intel.Contacts.TryGetValue(mover.Id, out Contact contact))
                    intel.Contacts[mover.Id] = contact = new Contact { MoverId = mover.Id };
                Track(contact, mover.Position, KindOf(mover), Sim.Movement.MapFactor(mover));
                contact.Kind = KindOf(mover);
                contact.Source = BattleSource;
                contact.Position = mover.Position;
                contact.LastSeen = _state.Now;
                contact.Identified |= group.Any(u => sighted[u.Tag]);
                contact.Count = contact.Identified ? (mover is TaskForce t ? t.Ships.Count : ((Flight)mover).Airframes.Count) : System.Math.Max(seen, contact.Count);
                contact.Remember(mover);
            }
        }

        // A contact's track, from a fix held TrackHours (the sweeps come every few minutes, too close to tell a course):
        // then its course and speed from that fix to this one, or stopped if it moved under CourseMinNm, and this is the
        // next fix. Lost for more than TrackLostHours (or new), the track starts again, unknown.
        // (Rework A) A ship's or a submarine's (`kind`) held a sixth of TrackHours, and its speed kept in real knots: the map distance
        // over the hours, over Contact.MapFactor (it sails 6x on the map). What the briefing, the DEPLOY tab and the map's arrow show; the
        // dead reckoning multiplies it back (ContactBriefing.Believed). Lost a sixth as long too (TrackLostHours over the factor, 20 min).
        // The speed over the group's own factor when known (`speedFactor`: Sim.Movement.MapFactor, 1 for a carrier's group held to her real
        // speed for a slow flight coming home, TaskForce.AtRealSpeed), else its kind's.
        private void Track(Contact contact, GeoPoint position, ContactKind kind, double? speedFactor = null)
        {
            double factor = Contact.MapFactor(kind);
            if (contact.FixTime == default || (_state.Now - contact.LastSeen).TotalHours > TrackLostHours / factor)
            {
                contact.FixPosition = position;
                contact.FixTime = _state.Now;
                contact.CourseDeg = null;
                contact.SpeedKnots = 0;
                contact.Stopped = false;
                return;
            }
            double hours = (_state.Now - contact.FixTime).TotalHours;
            if (hours < TrackHours / factor)
                return;
            double moved = GeoPoint.DistanceNm(contact.FixPosition, position);
            contact.Stopped = moved < CourseMinNm;
            contact.CourseDeg = contact.Stopped ? (double?)null : GeoPoint.BearingDeg(contact.FixPosition, position);
            contact.SpeedKnots = contact.Stopped ? 0 : moved / hours / (speedFactor ?? factor);
            contact.FixPosition = position;
            contact.FixTime = _state.Now;
        }

        // (0.22 R4: they replenish from any replenishment ship at sea) A submarine group being replenished: a group of
        // its side on a Replenish mission for it within Missions.MeetNm of it (alongside, the loads passing). It is on the
        // surface meanwhile, and seen by any sensor's surface range (Update), not by sonar alone.
        public static bool Surfaced(TaskForce boats, IEnumerable<Mover> movers) =>
            movers.Any(m => Tends(m, boats));

        // ((Perf) The same over a list, in a plain loop: the sweep's, no closure.)
        public static bool Surfaced(TaskForce boats, List<Mover> movers)
        {
            for (int i = 0; i < movers.Count; i++)
                if (Tends(movers[i], boats))
                    return true;
            return false;
        }

        private static bool Tends(Mover m, TaskForce boats) =>
            m is TaskForce tender && tender != boats && tender.SideId == boats.SideId && tender.Mission?.Kind == MissionKind.Replenish
            && tender.Mission.TargetId == boats.Id && GeoPoint.DistanceNm(tender.Position, boats.Position) <= Sim.Missions.MeetNm;

        // What a group looks like to sensors: a flight is an air contact, a task force of submarines only a
        // submarine contact, any other task force a surface contact.
        public ContactKind KindOf(Mover mover)
        {
            if (mover is Flight)
                return ContactKind.Air;
            return AllSubmarines((TaskForce)mover) ? ContactKind.Submarine : ContactKind.Surface;
        }

        // Where a side's sensors are and how far each sees: its groups at sea and in the air, and its bases (also for
        // the map's fog, UI/Map/FogLayer).
        // (Rework C3) Each cut by what the weather where it is does to it (WeatherRules.SensorSideFactor: rain on radar, fog on an aircraft's
        // surface search), so the fog the map draws clears as far as the sensor sees; the target's sea state can't be drawn.
        // ((Rework O1) A sensor's real reach depends on the target's size and height: the fog clears as far as it sees the reference destroyer
        // and the reference fighter flying high, SensorProfile.SurfaceNm and AirNm.)
        public List<(GeoPoint Position, SensorProfile Sensors)> SensorsOf(string sideId) =>
            Sensors(sideId, _state.Movers.ToList()).Select(s => (s.Position, new SensorProfile(
                s.Profile.SurfaceNm * Sim.WeatherRules.SensorSideFactor(s.Searcher, ContactKind.Surface, s.Weather),
                s.Profile.AirNm * Sim.WeatherRules.SensorSideFactor(s.Searcher, ContactKind.Air, s.Weather),
                s.Profile.SubsurfaceNm))).ToList();

        // ((Rework P2) The same, each with whose it is ("m" and a group's or flight's id, "b" and a base's index), for the game master's looked-at
        // history (AI/Cast.Sample, SideIntel.Looked): how far each sees the reference destroyer (the weather's cut as above) and a submarine;
        // ((C2) and the farthest it sees anything (Sensor.MaxNm, uncut): the cap on its reach against a bigger target.)
        public List<(string Key, GeoPoint Position, double SurfaceNm, double SubNm, double MaxNm)> LooksOf(string sideId) =>
            Sensors(sideId, _state.Movers.ToList()).Select(s => (s.MoverId != 0 ? "m" + s.MoverId : "b" + (-1 - s.Key), s.Position,
                s.Profile.SurfaceNm * Sim.WeatherRules.SensorSideFactor(s.Searcher, ContactKind.Surface, s.Weather), s.Profile.SubsurfaceNm, s.MaxNm)).ToList();

        // (Rework H4: enemy divisions behind the line by recon, aircraft or ships whose sensors reach that land) A
        // side's aircraft in the air and its surface groups at sea with how far each sees the surface (nm, the weather's cut as SensorsOf):
        // bases and submarines left out.
        // ((Rework O1) Over land by the flat tables still (Sensor.Flat: a ship 70, an aircraft 50 to 200): O1 is the sea's and the air's real
        // sensors; a naval radar's reach against ships (an SPY-1's 250 nm) is no look at divisions ashore, the game's radars see land targets
        // only with CanDetectLandTargets. Left for the land war's own intelligence.)
        // ((Rework G8, G8a) And a SEAL team ashore's watch, 100 nm round its spot for 3 days (Sim/Admiralty.SealRecce): land only; ships at sea come from Sensors, never from this.)
        public List<(GeoPoint At, double Nm)> RecceOf(string sideId) =>
            Sensors(sideId, _state.Movers.Where(m => m is Flight || m is TaskForce t && t.AtSea).ToList())
                .Where(s => s.What == "aircraft" || s.What == "ship")
                .Select(s => (s.Position, s.Flat.SurfaceNm * Sim.WeatherRules.SensorSideFactor(s.Searcher, ContactKind.Surface, s.Weather)))
                .Concat(Sim.Admiralty.SealRecce(_state, sideId)).ToList();

        // (Rework O1: a selected unit's "horizon") How far one of the side's groups or flights holds a firm contact (its firm band,
        // SensorLook.Firm, cut by the weather where it is, as the sweep cuts it): against the reference warship (TargetSignature.ReferenceShip,
        // 1,000 m²); a flight with no radar that sees ships against the air reference (TargetSignature.HorizonAir, 100 m²). A base's is its flat
        // BaseHorizonNm. What UI/Map/HorizonLayer draws round the unit the player has selected (fog on or off). 0 for none.
        public static double BaseHorizonNm => SensorProfile.Base.SurfaceNm;

        public double HorizonNm(Mover mover)
        {
            if (mover == null || mover is Flight { Unarmed: true })
                return 0;
            // (Its own sensor alone, and the weather where it is: no bases, no other look-up.)
            Sensor sensor = SensorOf(mover, _state.IsPlayerSide(mover.SideId));
            if (Weather != null)
                sensor.Weather = Weather.At(sensor.Position);
            bool air = mover is Flight && sensor.Profile.Suite != null && !sensor.Profile.Suite.HasSurfaceRadar;
            return air ? sensor.Look(ContactKind.Air, TargetSignature.HorizonAir, default, false).Firm
                : sensor.Look(ContactKind.Surface, TargetSignature.ReferenceShip, default, false).Firm;
        }

        // A group or base as a sensor, and what it is called in a briefing when it saw a contact (Contact.Source). ((Rework P2) Internal, not
        // private: the game master's Watch holds a list of them.)
        internal sealed class Sensor
        {
            public GeoPoint Position;
            public SensorProfile Profile;
            // ((Rework O1) Its flat table's ranges, as before O1: the land recce's, RecceOf.)
            public SensorProfile Flat;
            public string Name;
            // "aircraft", "submarine", "ship", "airfield", "naval base", "port". ((Perf) Its weather searcher worked out once
            // when set (Searcher), not by a string switch at each look.)
            public string What
            {
                get => _what;
                set
                {
                    _what = value;
                    Searcher = value switch
                    {
                        "aircraft" => Sim.WeatherRules.Searcher.Aircraft,
                        "submarine" => Sim.WeatherRules.Searcher.Submarine,
                        "ship" => Sim.WeatherRules.Searcher.Ship,
                        _ => Sim.WeatherRules.Searcher.Base,
                    };
                }
            }

            private string _what;
            // (0.24.3: a spotter is required) A recon or patrol aircraft, a ship group or a submarine: what an anti-ship raid needs to
            // hold its target (not fighters, AEW nor bases).
            public bool Spotter;
            // The group or flight that is the sensor (Mover.Id); 0 for a base.
            public int MoverId;
            // (Rework C3) The weather where the sensor is (calm without the weather's rules).
            public Sim.WeatherSample Weather;
            // ((Rework O2) Its ESM sets (the player's side's groups and flights; none for a base or the AI's) and its own size (RCS^(1/4), set
            // each sweep: what an emitter's reach is reckoned against, EsmSuite.Hear).)
            public EsmSuite Ears = EsmSuite.None;
            public double Rcs4;
            // ((Rework O2: the land check) Whether land blocks its radar and ESM: the player's side's groups at sea and bases (never a
            // flight, nor the AI's flat tables); its look with land in the way (Blocked: a ship's eyes and her air group's floor, SensorSuite.Silent;
            // a base nothing, its flat range being its coastal radar's); and its key in the sweep's land cache (a group's id, a base's -1-index).
            public bool Grounded;
            public SensorProfile Blocked;
            public int Key;
            // ((Performance) The farthest it sees anything: Best's cull.)
            public double MaxNm => Profile.MaxNm;

            public SensorLook BlockedLook(ContactKind kind, in TargetSignature looks, in Sim.WeatherSample atTarget, bool surfaced) =>
                Blocked.Look(kind, looks).Times(Sim.WeatherRules.RangeFactor(Searcher, kind, Weather, atTarget, surfaced));

            public Sim.WeatherRules.Searcher Searcher { get; private set; } = Sim.WeatherRules.Searcher.Base;

            // ((Perf) The sweep that last used it from the pool (Detection.Sensors, `pooled`; Prune lets go of the rest).)
            public int Sweep;

            // ((Perf) Back to a fresh sensor's fields before the pool fills it again (Sensors): nothing of the last sweep's carried over but
            // the cached Source strings, which check their name and kind themselves.)
            public void Reset()
            {
                Position = default;
                Profile = default;
                Flat = default;
                Name = null;
                What = null;
                Spotter = false;
                MoverId = 0;
                Weather = default;
                Ears = EsmSuite.None;
                Rcs4 = 0;
                Grounded = false;
                Blocked = default;
                Key = 0;
            }

            // (Rework C3) Its range against `kind` cut by the weather (WeatherRules.RangeFactor: fog and rain where it is, the sea state at
            // the target, `atTarget`). ((Rework O1) Its real sensors' look at `looks`, the target's size and height
            // (SensorProfile.Look: its reach, firm band and identification range), all cut alike.)
            public SensorLook Look(ContactKind kind, in TargetSignature looks, in Sim.WeatherSample atTarget, bool surfaced) =>
                Profile.Look(kind, looks).Times(Sim.WeatherRules.RangeFactor(Searcher, kind, Weather, atTarget, surfaced));

            public string SourceFor(ContactKind kind)
            {
                // ((Perf) Each sweep set on every contact and datum it holds: made once for its name and what it is, and kept
                // (a submarine's source and any other kind's apart), made again only when either changes. The same text as before.)
                bool sub = kind == ContactKind.Submarine;
                if (!ReferenceEquals(_sourceName, Name) || !ReferenceEquals(_sourceWhat, What))
                {
                    _sourceName = Name;
                    _sourceWhat = What;
                    _source = _sourceSub = _esm = null;
                }
                if (sub ? _sourceSub != null : _source != null)
                    return sub ? _sourceSub : _source;
                string made = What switch
                {
                    "aircraft" => sub ? $"sonobuoys, {Name}" : $"aircraft, {Name}",
                    "submarine" => $"submarine sonar, {Name}",
                    "ship" => sub ? $"sonar, {Name}" : $"radar, {Name}",
                    "airfield" => $"airfield radar, {Name}",
                    _ => $"coastal radar, {Name}",
                };
                return sub ? _sourceSub = made : _source = made;
            }

            // ((Rework O2) An ESM datum's source, "ESM, <its name>": kept likewise (Detection.EsmDatum).)
            public string EsmSource()
            {
                if (!ReferenceEquals(_sourceName, Name) || !ReferenceEquals(_sourceWhat, What))
                {
                    _sourceName = Name;
                    _sourceWhat = What;
                    _source = _sourceSub = _esm = null;
                }
                return _esm ??= $"ESM, {Name}";
            }

            private string _sourceName, _sourceWhat, _source, _sourceSub, _esm;
        }

        // Where a side's sensors are (its groups and flights in `movers`, its bases), into a new list; ((Perf) or, for the
        // sweep (`pooled`, cleared first), its own Sensor objects kept between sweeps, one per group, flight or base (_pool, by the mover's id or
        // the base's -1-index), each Reset and filled afresh: the same sensors in the same order, nothing made a sweep. Holders, SensorsOf and
        // RecceOf get new ones, as before, so nothing they hand out is ever refilled under them.)
        private readonly Dictionary<int, Sensor> _pool = new Dictionary<int, Sensor>();
        private readonly HashSet<string> _radarsOut = new HashSet<string>();

        // ((1.0.4) `pool`: the pool the pooled sensors come from, the sweep's (_pool) by default; UnitsHold keeps its own.)
        private List<Sensor> Sensors(string sideId, List<Mover> movers, List<Sensor> pooled = null, Dictionary<int, Sensor> pool = null)
        {
            List<Sensor> sensors = pooled ?? new List<Sensor>();
            sensors.Clear();
            // ((Rework O1: the side AI keeps the flat tables until package P) Only the player's side sees by the real
            // sensors (and so gets datums); the AI's sides by the flat tables exactly as before O1 (firm all the way, no datum).)
            bool real = _state.IsPlayerSide(sideId);
            // ((Sim/Rebases) A flight that took off to rebase sees nothing until it lands: never met, so no safe shadow on a course of its own.)
            foreach (Mover mover in movers)
                if (mover.SideId == sideId && !(mover is Flight { Unarmed: true }))
                    sensors.Add(SensorOf(mover, real, pooled != null ? Pooled(mover.Id, pool) : null));
            List<BaseDefinition> bases = _state.Definition.bases;
            // ((Rework G7) A radar struck: the set made only while an effect runs, one read a base.)
            bool radarsOut = Sim.LandSites.RadarsOut(_state, sideId, _radarsOut);
            for (int i = 0; i < bases.Count; i++)
            {
                BaseDefinition b = bases[i];
                if (_state.OwnerOf(b.id) != sideId)
                    continue;
                Sensor sensor = pooled != null ? Pooled(-1 - i, pool) : new Sensor();
                sensor.Position = _state.Position(b);
                // (A radar standing there: 250 nm; its radar site struck still wins, 50 nm for 48 h.)
                sensor.Profile = radarsOut && _radarsOut.Contains(b.id) ? SensorProfile.BaseRadarOut : Sim.Invasions.RadarStands(_state, b) ? SensorProfile.BaseWithRadar : SensorProfile.Base;
                sensor.Flat = sensor.Profile;
                sensor.Name = b.name;
                sensor.What = b.kind == BaseKind.AirBase ? "airfield" : b.kind == BaseKind.NavalBase ? "naval base" : "port";
                sensor.Grounded = real;
                sensor.Blocked = NoSight;
                sensor.Key = -1 - i;
                sensors.Add(sensor);
            }
            // ((Rework C3) The weather where each looks from: Sensor.Reach.)
            if (Weather != null)
                foreach (Sensor sensor in sensors)
                    sensor.Weather = Weather.At(sensor.Position);
            return sensors;
        }

        // ((Perf) The pool's sensor for `key` (a mover's id, a base's -1-index), Reset, marked used this sweep.)
        private Sensor Pooled(int key, Dictionary<int, Sensor> pool = null)
        {
            pool ??= _pool;
            if (!pool.TryGetValue(key, out Sensor sensor))
                pool[key] = sensor = new Sensor();
            else
                sensor.Reset();
            sensor.Sweep = _sweep;
            return sensor;
        }

        // A base's look with land in the way: none.
        private static readonly SensorProfile NoSight = new SensorProfile(0, 0, 0);

        // One group or flight as a sensor (`real`: by its real sensors, the player's side; else by the flat tables), without the weather.
        // ((Perf) Into `into` (a pooled sensor, Reset) when given, else a new one: the same fields either way.)
        private Sensor SensorOf(Mover mover, bool real, Sensor into = null)
        {
            Sensor sensor = into ?? new Sensor();
            sensor.Position = mover.Position;
            sensor.Name = mover.Name;
            sensor.MoverId = mover.Id;
            if (mover is Flight flight)
            {
                AircraftSpec type = _catalog.Aircraft(flight.UnitIni);
                bool tanker = Sim.Tankers.IsTanker(_state.Definition, flight.UnitIni);
                SensorProfile flatEyes = FlatFlightSensors(type, flight.LoadoutName, tanker);
                // ((Perf) Its real sensors from the same type and tanker as its flat table, not looked up again: FlightSensors.)
                sensor.Profile = real ? FlightSensors(type, flight.LoadoutName, tanker) : flatEyes;
                sensor.Flat = flatEyes;
                sensor.What = "aircraft";
                sensor.Spotter = SpotsFor(flight, type, tanker);
                sensor.Ears = real ? EsmSuite.Of(type?.Sight) : EsmSuite.None;
                return sensor;
            }
            var taskForce = (TaskForce)mover;
            // ((Rework O2) A group of the player's in EMCON Off sees with its radars off (GroupSensors' `silent`: its eyes, ESM and
            // sonar; its horizon ring too, HorizonNm). The AI's sight is its flat tables whatever it stores, until package P.)
            var (profile, flat) = GroupSensors(taskForce, real && Emcon.Of(_state, taskForce) == EmconMode.Off);
            bool submarines = taskForce.Ships.Count > 0 && AllSubmarines(taskForce);
            // (Its look with land in the way: its radars off, as in Off (a submarine's flat ranges, periscope and sonar, as they are:
            // land blocks only her ESM).)
            SensorProfile blocked = !real || submarines ? profile : GroupSensors(taskForce, silent: true).Real;
            sensor.Profile = real ? profile : flat;
            sensor.Flat = flat;
            sensor.What = submarines ? "submarine" : "ship";
            sensor.Spotter = true;
            sensor.Ears = real ? GroupEars(taskForce) : EsmSuite.None;
            sensor.Grounded = real;
            sensor.Blocked = blocked;
            sensor.Key = taskForce.Id;
            return sensor;
        }

        // (Rework O2) A group's ESM sets, every class's (submarines' too: a boat at periscope depth listens), worked out once a make-up.
        private readonly Dictionary<string, EsmSuite> _ears = new Dictionary<string, EsmSuite>();

        private EsmSuite GroupEars(TaskForce taskForce)
        {
            string key = MakeUp(taskForce);
            if (_ears.TryGetValue(key, out EsmSuite known))
                return known;
            return _ears[key] = taskForce.Ships.Select(s => s.UnitIni).Distinct().Select(u => EsmSuite.Of(_catalog.Ship(u)?.Sight)).Aggregate(EsmSuite.None, EsmSuite.Merge);
        }

        // A group's make-up as the per-make-up caches key it: its classes, in order.
        private static string ClassKey(TaskForce taskForce) =>
            string.Join("|", taskForce.Ships.Select(s => s.UnitIni).Distinct().OrderBy(u => u, System.StringComparer.Ordinal));

        // A ship's sensors: a submarine's, a carrier's (0.20: as an AWACS, the Carrier role: not the amphibious
        // ships' CVS), an ASW-rated ship's (0.22: 50 nm by ASW ships only, AswRated), else any ship's alike; the group sees
        // with the best of them (Max).
        private SensorProfile ShipSensors(string unitIni) => ShipSensors(_catalog.Ship(unitIni), _catalog.IsSubmarine(unitIni));

        // ((Rework O1: no per-sweep merging of every hull) A group's sensors, its real ones and its flat table's, worked out
        // once for each make-up (its classes, a convoy or not) and kept: a group sees with the best of its classes, so each class counts once.
        // (A convoy, its escort too, hears no submarine: 0.22, SensorProfile.Convoy.) It sees ships and aircraft with its merchants' and its
        // escort's real sensors, a navigation radar and the bridge's eyes at the least; none read: the flat 70/150.
        // ((Rework O2) Keyed on the group's make-up key (MakeUp, kept per group), a convoy or not and silent or not: nothing
        // made each sweep for a group whose hulls haven't changed.)
        private readonly Dictionary<(string MakeUp, bool Convoy, bool Silent), (SensorProfile Real, SensorProfile Flat)> _groups =
            new Dictionary<(string, bool, bool), (SensorProfile, SensorProfile)>();

        // ((Rework O2) `silent`: its real sensors with its radars off (EMCON Off, and its look with land in the way:
        // SensorSuite.Silent, its eyes, a carrier's air-group floor and, for a class without data, a bridge's eyes left; its submarine range
        // as it was), kept apart.)
        private (SensorProfile Real, SensorProfile Flat) GroupSensors(TaskForce taskForce, bool silent = false)
        {
            var key = (MakeUp(taskForce), taskForce.Convoy != null, silent);
            if (_groups.TryGetValue(key, out var known))
                return known;
            List<string> classes = taskForce.Ships.Select(s => s.UnitIni).Distinct().OrderBy(u => u, System.StringComparer.Ordinal).ToList();
            if (silent)
            {
                var (full, flatToo) = GroupSensors(taskForce);
                // (A group whose classes give no data (its flat table, a radar's) falls back to a bridge's eyes, as a class
                // with data keeps its own; a group of submarines keeps its flat ranges, its periscope's and sonar's.)
                bool boats = classes.Count > 0 && classes.All(_catalog.IsSubmarine);
                SensorProfile off = boats ? full
                    : SensorProfile.Of((full.Suite ?? SensorSuite.Flat(full.SurfaceNm, full.AirNm)).Silent(), full.SubsurfaceNm);
                return _groups[key] = (off, flatToo);
            }
            SensorProfile profile = classes.Select(ShipSensors).DefaultIfEmpty(SensorProfile.Ship).Aggregate(SensorProfile.Max);
            SensorProfile flat = taskForce.Convoy != null ? SensorProfile.Convoy
                : classes.Select(u => FlatShipSensors(_catalog.Ship(u), _catalog.IsSubmarine(u))).DefaultIfEmpty(SensorProfile.Ship).Aggregate(SensorProfile.Max);
            if (taskForce.Convoy != null)
                profile = profile.Suite == null ? SensorProfile.Convoy : new SensorProfile(profile.SurfaceNm, profile.AirNm, 0, profile.Suite);
            return _groups[key] = (profile, flat);
        }

        // (0.26, auto-resolve step 5: "the ranges come from the campaign's own sensor rules, so the auto-resolve and the fog of war on the
        // map agree") The same choice as a pure function, for the map (above) and the auto-resolve's detection step (Sim/WeaponExchange):
        // the map's behaviour unchanged (tests/Core.Tests/AutoResolveStep5Tests: MapSensorsUnchanged).
        // (Rework O1) Its surface and air ranges from its own radars and eyes (SensorSuite, SightFacts: worked out once a
        // class); its submarine range the flat table's as before (FlatShipSensors: 50 for an ASW-rated ship or a carrier's group, else 20). A
        // carrier keeps her air group's eyes (SensorProfile.Carrier's 200/200, "as an AWACS", 0.20) as a floor under her own radars, unless
        // `airGroup` is false (the auto-resolve's closed decks: her radars alone, and an ASW-rated ship's or any ship's sonar). A submarine
        // sees as before (its ranges are its passive sonar's and periscope's, 50/20/20); a ship whose data gives no search radar
        // nor eyes (SensorSuite.Usable; the adapter logs it once a class) by its flat table (the fallback).
        public static SensorProfile ShipSensors(ShipSpec spec, bool submarine, bool airGroup = true)
        {
            SensorProfile flat = FlatShipSensors(spec, submarine, airGroup);
            if (submarine || SensorSuite.Of(spec?.Sight, airborne: false) is not SensorSuite suite)
                return flat;
            // (The air group's floor counts as a radar, her E-2C's: banded as any (firm 60, reach 200; SensorSuite.WithFloor).
            // Worked out once a class and kept on its facts, as its own suite.)
            if (airGroup && spec.HasRole("Carrier"))
                suite = spec.Sight.CarrierSuite as SensorSuite
                        ?? (SensorSuite)(spec.Sight.CarrierSuite = suite.WithFloor(SensorProfile.Carrier.SurfaceNm, SensorProfile.Carrier.AirNm));
            return SensorProfile.Of(suite, flat.SubsurfaceNm);
        }

        // (Rework O1) The flat tables as they were before O1 (0.19.1-0.26): a submarine's, a carrier's (with `airGroup`), an ASW-rated ship's,
        // any other ship's. ShipSensors' fallback and submarine ranges, and the land recce's (RecceOf).
        public static SensorProfile FlatShipSensors(ShipSpec spec, bool submarine, bool airGroup = true) =>
            submarine ? SensorProfile.Submarine
            : airGroup && spec != null && spec.HasRole("Carrier") ? SensorProfile.Carrier
            : spec != null && AswRated(spec) ? SensorProfile.AswShip
            : SensorProfile.Ship;

        // An ASW-rated ship (0.22): the game's ASW role, or its [AI] ASW_Capability of 5 or more (as the Admiralty counts
        // anti-submarine ships for a route cleared, Admiralty.Asw). (0.26, own ratings: no change on the
        // campaign map) The game's own capability, GameAsw: with Admiralty.Asw the one place the mod's own ratings (Data/Ratings) don't rate.
        public static bool AswRated(ShipSpec spec) => spec.HasRole("ASW") || spec.GameAsw >= 5;

        // (0.24.3: a spotter is required) A flight that can hold a group for a raid: a patrol aircraft (MPA), or one with a recon or
        // anti-submarine loadout, as FlightSensors rates them; not an AEW aircraft, a tanker, a fighter nor a bomber.
        // ((Perf) Its type and whether a tanker as SensorOf looked them up (`spec`, `tanker`), and the roles by a plain loop
        // (AircraftSpec.HasRole): no closure, no second look-up.)
        private static bool SpotsFor(Flight flight, AircraftSpec spec, bool tanker)
        {
            if (tanker)
                return false;
            AirRole loadout = AirRoles.Of(flight.LoadoutName);
            if (spec.HasRole("AEW") || loadout == AirRole.Support && (flight.LoadoutName ?? "").StartsWith("AEW", System.StringComparison.OrdinalIgnoreCase))
                return false;
            return loadout == AirRole.Asw || spec.HasRole("MPA") || loadout == AirRole.Recon;
        }

        // A flight's sensors: AWACS (an AEW type, or an AEW loadout) see far; an ASW loadout makes it an ASW aircraft (the
        // only aircraft that see submarines), a patrol aircraft (MPA) carrying anything else or a recon loadout a scout;
        // any other (fighters, bombers, strike aircraft, other helicopters) sees little. ((Perf) The map's own wrapper gone:
        // SensorOf passes the type and tanker it looked up already.)
        // (0.26, auto-resolve step 5) The same choice as a pure function, for the map (SensorOf) and the auto-resolve's detection step.
        // (0.22 R5: the tanker has the same 50 nm detection as fighters, Sim/Tankers) A tanker sees as any aircraft, whatever
        // its roles or loadout say.
        // (Rework O1) Its type's own radar (AircraftSpec.Sight: an E-2C's APS-138, an E-3A's APY-1, a Tu-95RT's Big
        // Bulge, at their true ranges) and eyes; without a radar its eyes (cockpit, optics, cameras) alone. Its submarine range the flat table's
        // (50 with an ASW loadout, else none). A tanker whose data has no radar (a CH-46 flown as one; the KC-10 has a
        // weather radar since game 0.9.2) sees as a fighter as before (the 0.22 R5 rule kept only for those); one with a radar (an A-6E or a Su-24 on a tanker loadout) by it. A type whose data gives no radar nor
        // eyes: its flat table (the fallback, logged once a type by the adapter).
        public static SensorProfile FlightSensors(AircraftSpec spec, string loadoutName, bool tanker)
        {
            SensorProfile flat = FlatFlightSensors(spec, loadoutName, tanker);
            if (SensorSuite.Of(spec?.Sight, airborne: true) is not SensorSuite suite || tanker && !suite.HasRadar)
                return flat;
            return SensorProfile.Of(suite, flat.SubsurfaceNm);
        }

        // (Rework O1) The flat tables as they were before O1: FlightSensors' fallback and submarine range, the land recce's (RecceOf).
        public static SensorProfile FlatFlightSensors(AircraftSpec spec, string loadoutName, bool tanker)
        {
            if (spec == null)
                return SensorProfile.Aircraft;
            if (tanker)
                return SensorProfile.Aircraft;
            if (Aew(spec, loadoutName))
                return SensorProfile.AewAircraft;
            AirRole loadout = AirRoles.Of(loadoutName);
            if (loadout == AirRole.Asw)
                return SensorProfile.AswAircraft;
            if (spec.HasRole("MPA") || loadout == AirRole.Recon)
                return SensorProfile.ReconAircraft;
            return SensorProfile.Aircraft;
        }

        // An AEW aircraft: an AEW type, or one flying an AEW loadout (FlightSensors' AWACS). ((Perf) Its roles by a plain loop.)
        public static bool Aew(AircraftSpec spec, string loadoutName) =>
            spec.HasRole("AEW")
            || AirRoles.Of(loadoutName) == AirRole.Support && (loadoutName ?? "").StartsWith("AEW", System.StringComparison.OrdinalIgnoreCase);
    }
}

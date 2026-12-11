using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Session;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- The battle AI's air operations (0.25, Battle AI overhaul, package C) -------------
        // With the battle AI on (_airOps: its option and the game's members, GameFacts.BattleAiAir), each look of the commander
        // (WatchCommander, every minute of the battle's clock) gives each computer side with decks in the battle (its carriers, aviation
        // cruisers and airfields: the game's own AI.HandleCarrierFunctions roles) its air orders (Core/BattleAI/AirCommander):
        // 1. the read (ReadAir), only its own decks and its own plotting table: each deck's aircraft aboard by type and loadout, how many
        //    could fly each now (VehicleTypeOnBoard.Numbers, Loadout.Available: the deck's magazine) and of those how many its deck lets fly
        //    a strike or a CAP (the game's own ObjectBase.FlightDeckGetUnitAndNumberForLoadout with PermittedUsage Airstrike or CAP, which
        //    AirStrikeStates.AssigningAircraft and the CAP launch go by), whether each sees at night (LoadoutSummary.HasNightCapableSensors,
        //    as ObjectBase.IsNightCapableFit), whether the game runs the deck's air ops (a CVS only while it leads its formation:
        //    AI.HandleCarrierFunctions); its aircraft in the air (Aircraft._isInFlight) with what they do (its own strikes' and escorts' and
        //    searches', the game's formation stations: StationRole CAP, Intercept, AEW, MPA), able to fight (Fighting), engaged by the game
        //    (AI._objectToDestroy, its engage tasks); its strikes (the AirStrike objects it made: their state, StateMachine.CurrentStateName,
        //    their attack aircraft and formation leader, the range their run starts at, AirStrike._maxRelevantWeaponRangeNM, the missiles
        //    aboard); the other side's aircraft its own table holds that aren't campaign units (PlottingTable.LocalVehicles: hostile or not
        //    by the table's own belief, Vehicle.CurrentRelationship; classified, identified, live or stale as package A's tracks; which unit a
        //    track is, an aircraft not of its own side and not a campaign unit, is the game's bookkeeping, as package A's tracks by tag);
        //    night (SensorUtils.IsTooDarkForVisualOnlySensors, the game's CAP rule);
        // 2. the game's own strikes stopped on its decks: AI._airstrikeAllowedTime (public; CheckAirstrikeLaunch returns before it, and the
        //    game's own LaunchAirstrike and Trigger.CreateAirStrike set it 2,400 s on) held far ahead at each look (StopGameStrikes). Its
        //    AEW, CAP, interceptor and patrol launches are kept (CheckAEWLaunch, CheckCAPLaunch, MaintainAirDefence, CheckMPALaunch):
        //    the commander aims the CAP and AEW stations instead of the game's cheating threat bearing (below);
        // 3. its orders through the game's levers (ApplyAir), each logged ("Battle AI: 14 min: air: strike 1 (Soviet) on the Kitty Hawk:
        //    ..."):
        //    - CAP: the deck's FlightDeck._recalculateThreatBearing off (the game's own AI.CalculateThreatBearing works from every hostile
        //      unit's true position; a mission's FlightDeck_ThreatBearing turns it off the same way, SceneCreator), its _threatBearing
        //      (1000, the game's "none": its rotating stations) and _currentCAPRadius set, AI.UpdateAirStations() moving its CAP stations
        //      there and its AEW to two thirds of it (FlightDeck.SetThreatBearingStationPosition); a CAP the
        //      game launches later is placed by Spawn's SetupCAPLaunch at _mpaRangeFractionOfCAP of the radius on that bearing, so
        //      UpdateAirStations is called again at every look for the decks it aims (HoldCaps), moving it out to the radius within a minute;
        //      one deck a formation does it (AimsFormation: the leader, else the first by tag), UpdateAirStations placing all
        //      the formation's stations by that deck's bearing and radius;
        //    - a search: ObjectBase.FlightDeckLaunchUnit(type, LaunchTaskParameters{_waypoints}, loadout, requireExactLoadout) for each
        //      aircraft, its way given as it leaves the deck (Spawn.onExit, as the game's MPA and the 0.24.3 pairs); its aircraft found on
        //      the deck's tasks (FlightDeckTask._ltp, Vehicle) and kept as searchers (SearchAircraft: the classic watchers take them so too);
        //      one with its way flown sent home (Order.Type.ReturnToBase to its home deck, as the game's own RTB);
        //    - a strike: an AirStrike made as a mission trigger makes one (Trigger.CreateAirStrike): _type Missile (an anti-ship loadout:
        //      MissileAttack fires every missile aboard at the target once its leader is within the weapon's range and its side's track
        //      live) or Bomb (BombingRun), _participatingAirBases its decks, _initialTargets the target alone and _airstrikeRadius 0 (the
        //      game's own count of the target group's ships by their true positions, AssigningAircraft, is skipped), _targetGeoPos the side's
        //      own track, _maxVehicles and _additionalAttackAircraft its strikers (AssigningAircraft: base + additional, capped at max: the
        //      commander's count), _allowPartial (it launches what is ready), _forceVehicles its types, _forceloadouts its loadout (the
        //      pool AssigningAircraft draws from), added to its decks' taskforce's _airStrikes and init(). The game's own state machine
        //      readies, launches, assembles, flies and attacks it; its own WaitForSupportStrike adds a jamming strike from any deck holding
        //      an EW loadout; its Retreat sends its aircraft home (to their own decks: carrier aircraft land on their carrier, the fields'
        //      on their field, as the game's own strikes). Its target's position is the side's track: the
        //      game's Transition.onEnter takes the target's TRUE position, put back to the side's track at once (Patches/StrikeAimPatch,
        //      AimStrike; with no position on its tables, the aim it had before onEnter, the Prefix's; its self-jamming strikers'
        //      Jam order, which onEnter gives at the true position, given again at the aim, setOrder(Jam, GeoPosition)), and at every half
        //      second after the strike is aimed at its side's track, live or stale (AimMadeStrikes: the game's own AirStrike.OnUpdate re-aims
        //      only at a live track known within 20 nm); both go on for its strikes after the air is given back. Left to the game's
        //      machinery: the standoff it computes from the SAM ranges of the enemy units truly near the target
        //      (GetMaxAirDefenseRangeCoveringTargetNM), and the missiles' own homing, as any shot's;
        //    - closed strikes: one called back or over, its jamming support, and any strike of the game's own
        //      (made before the first look: StopGameStrikes calls those back, logged) is swept every half second (SweepStrikes): its launch
        //      tasks still waiting on a deck aborted (FlightDeck.abortLaunchTask), any of its aircraft launched after it closed (Spawn.onExit
        //      adds it to the finished strike's _attackAircraft with unlimited fuel) sent home, its unlimited fuel taken off; an
        //      aircraft is sent home once whatever comes of it (SendAirHome: one whose home deck is gone is told once and comes down at its
        //      own bingo);
        //    - escorts: launched beside the strike as a search (FlightDeckLaunchUnit with a hold point 15 nm out towards the target, where
        //      the game's Loitering orbits them), led ahead of the strike once it is on its way, never nearer the target than its force's
        //      SAMs as the side knows them (AirCommander.EscortStandOffNm) (RemoveWaypoints, setWaypointTask), sent at a fighter
        //      threatening it (the attack order below), home with it (ReturnToBase);
        //    - a strike called back: AirStrike._retreating (its Retreat state, from any: AtAny);
        //    - intercepts: the attack order the 0.24.3 carrier fighters had (AttackOrder: Order.Type.Attack, the game's own pick of its
        //      ammunition), given again while it stands when the game has dropped its engage task; let go with CeaseFire when it is still
        //      the commander's;
        // 4. its strikes on their way with anti-ship missiles join package B's salvos (AirCommander.Shooters, the `extra` of
        //    SalvoPlanner.Plan): the ships' missiles timed to arrive with theirs, the arrival re-reckoned from the strike's leader at
        //    every half second until its run begins (AirArrival).
        // While it runs, the 0.24.3 carrier searches and carrier fighters (WatchCarrierSearches, WatchCarrierFighters) stand down: no
        // duplicated launches nor two orders on one fighter. Aircraft keep the bingo, return-to-base and home rules (CheckBingo,
        // FieldHomePatch, OwnDecks): the commander's launches are the deck's own aircraft, homed on it as the game's own launches.
        // A failure leaves its lever out for the battle (AirOpsLever) and gives the air back to the game (ReleaseAirOps: its own strikes
        // and threat bearing again, the commander's intercepts called off, its escorts home; those still on a deck then sent home
        // once up, HomeAfterRelease); so does the commander's fallback. Classic: none of it.
        private const string AirOpsLever = "the battle AI's air operations (strikes, searches, CAP, escorts, intercepts)";
        // The game's own strikes held off this far ahead at each look (s); given back as its own next check (60 s, CheckAirstrikeLaunch).
        private const double GameStrikesHeldSeconds = 1e6, GameStrikeCheckSeconds = 60;
        // The game's "no threat bearing" (FlightDeck._threatBearing above 360: its stations rotate round the deck).
        private const float NoThreatBearing = 1000f;
        private const string EscortWaypoint = "Escort";

        // Whether the air operations are the commander's in this battle (set as the mission is written: _airOpsWritten; a restart takes
        // them up again), not given back to the game since (ReleaseAirOps).
        private static bool _airOps, _airOpsWritten;

        public static bool AirOpsOn => _airOps && _commanded != null && !_fellBack && !HasFailed(AirOpsLever) && GameFacts.Has(GameFacts.BattleAiAir);

        // A strike the commander made: its side, number, the game's AirStrike, its target (key and unit), its anti-ship ammunition and
        // that weapon (its flight), its decks' nation.
        private sealed class MadeStrike
        {
            public string Side, TargetKey, Ammo, Nation;
            public int Number;
            public AirStrike Strike;
            public ObjectBase Target;
            public WeaponPicture Weapon;
            // ((Package L5) The mission time its leader came within its attack's start range with its run not begun (-1: not), and its
            // strikers that fired at its datum, each sent home once its missiles are away (DatumHome).)
            public float StalledSince = -1;
            public readonly List<ObjectBase> DatumShooters = new List<ObjectBase>();
            // (When its datum shot was given (mission time): DatumSeconds at most, then home.)
            public float DatumAt;
        }

        // ((Package L5) A datum shot's time to get its missiles away (s), its shooters then home whatever they hold.)
        private const float DatumSeconds = 180;

        // ((Package L5) A strike stalled at its launch range this long (s) is Stalled (StrikeOf).)
        private const float StallSeconds = 15;

        // ((Package L6) A strike's route read this many waypoints ahead (the game's transition has two).)
        private const int StrikeRouteMost = 8;

        private static readonly Dictionary<(string Side, int Number), MadeStrike> MadeStrikes = new Dictionary<(string, int), MadeStrike>();
        // Its launches waiting to be found on the deck's tasks (a search's or an escort's), and the aircraft found, by instance id.
        // (With the battle minute of its order: one not found after PendingLaunchMinutes, its launch task dropped by
        // the game, is forgotten, no longer counting as a search up.)
        private static readonly List<(LaunchTaskParameters Ltp, string Side, AirMission Mission, int Strike, double At)> AirLaunches =
            new List<(LaunchTaskParameters, string, AirMission, int, double)>();
        private const double PendingLaunchMinutes = 60;
        private static readonly Dictionary<int, (string Side, AirMission Mission, int Strike)> AirTasked = new Dictionary<int, (string, AirMission, int)>();
        // The game units behind the keys of the side's last read (its aircraft and the other side's air tracks;
        // one map a side, AirObjectsBySide, the one of the side being looked at in AirObjects), the decks by tag.
        private static Dictionary<string, ObjectBase> AirObjects = new Dictionary<string, ObjectBase>();
        private static readonly Dictionary<string, Dictionary<string, ObjectBase>> AirObjectsBySide = new Dictionary<string, Dictionary<string, ObjectBase>>();
        // (Strikes closed (the commander's called back or over, the game's own it called back), each looked at
        // every half second: its launch tasks still waiting on a deck aborted, its aircraft launched after it closed sent home.)
        private static readonly HashSet<AirStrike> ClosedStrikes = new HashSet<AirStrike>();
        private static readonly HashSet<AirStrike> GameStrikesStopped = new HashSet<AirStrike>();
        private static bool _sweepFailed;
        // (The battle minute the air was given back (HomeAfterRelease).)
        private static double _releasedAt;
        private static readonly Dictionary<string, ObjectBase> DeckObjects = new Dictionary<string, ObjectBase>();
        // Decks whose game strikes it held, whose threat bearing it took; fighters it ordered (to call off); aircraft it sent home.
        private static readonly HashSet<ObjectBase> StoppedDecks = new HashSet<ObjectBase>();
        private static readonly HashSet<ObjectBase> CapDecks = new HashSet<ObjectBase>();
        private static readonly Dictionary<int, (ObjectBase Fighter, ObjectBase Target)> AirOrdered = new Dictionary<int, (ObjectBase, ObjectBase)>();
        private static readonly HashSet<int> AirSentHome = new HashSet<int>();
        // A salvo whose arrival is a strike's (package B's time on target): its side, the strike's number.
        private static readonly Dictionary<SalvoOrder, (string Side, int Strike)> AirSalvos = new Dictionary<SalvoOrder, (string, int)>();
        // ((Package L5) Each such strike's missiles aboard and its leader's range to the aim at its last look on its way (for the line its run
        // logs: the report's count of missiles fired).)
        private static readonly Dictionary<SalvoOrder, (int Missiles, double Nm)> AirSalvoAboard = new Dictionary<SalvoOrder, (int, double)>();
        // Strikes whose escorts' lead was told (once).
        private static readonly HashSet<(string, int)> EscortsTold = new HashSet<(string, int)>();
        // ((Package E) The sides told of their air commander (once each, not once a battle).)
        private static readonly HashSet<string> AirTold = new HashSet<string>();
        // ((Package E) Closed strikes settled (no launch of theirs waiting, none of their aircraft up but going
        // home): out of ClosedStrikes, never swept again; each deck's CAP split axis (AirCommander.CapAxes), by deck.)
        private static readonly HashSet<AirStrike> SweptStrikes = new HashSet<AirStrike>();
        private static readonly Dictionary<ObjectBase, float> CapSplits = new Dictionary<ObjectBase, float>();

        private static void ResetAirOps()
        {
            RaidAircraft.Clear();
            _raidsFailed = false;
            AewSlots.Clear();
            MadeStrikes.Clear();
            AirLaunches.Clear();
            AirTasked.Clear();
            AirObjects = new Dictionary<string, ObjectBase>();
            AirObjectsBySide.Clear();
            ClosedStrikes.Clear();
            GameStrikesStopped.Clear();
            _sweepFailed = false;
            DeckObjects.Clear();
            StoppedDecks.Clear();
            CapDecks.Clear();
            AirOrdered.Clear();
            AirSentHome.Clear();
            AirSalvos.Clear();
            AirSalvoAboard.Clear();
            EscortsTold.Clear();
            AirTold.Clear();
            SweptStrikes.Clear();
            CapSplits.Clear();
            CapAxisOf.Clear();
            CapWaiting.Clear();
            RoleBearings.Clear();
            // ((Package L4) Its CAP rules' state; the look's station counts.)
            ResetCapRules();
            StationHealed.Clear();
            StationsDue.Clear();
            _stationsPlaced = _stationsKept = 0;
            ResetIdentify();
            // ((Package J) Its SEAD's shots queued and told.)
            ResetSead();
            _airOps = _airOpsWritten;
            // ((Package F) The carrier ops' state too.)
            ResetDecks();
        }

        // (WatchCommander, after its groups' orders, before its salvos) `side`'s air at this look: read, its orders given; its strikes on
        // their way as salvo shooters (package B's time on target).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<SalvoShooter> PlanAirOps(string side, BattlePicture picture, CommanderMemory memory, Dictionary<string, ObjectBase> alive, double minutes)
        {
            ReadAir(side, picture, alive, minutes);
            LookLap("air: its aircraft read");
            // ((Package F) Its decks planned, the carrier ops commander's launches on them, its aircraft's fuel and scouting: its own lever.)
            try
            {
                ReadDecks(side, picture, minutes);
            }
            catch (Exception e)
            {
                Failed(DeckLever, e);
                ReleaseDecks("reading its decks failed");
                picture.DeckOps = false;
                foreach (DeckPicture deck in picture.Decks)
                    deck.Planned = false;
            }
            LookLap("air: its decks read");
            // ((Package K) Its aircraft's radars and jammers, its strikes' jammers up: its own lever.)
            if (picture.EwOps && EwOn)
                try { ReadEw(side, picture); } catch (Exception e) { Failed(EwLever, e); ReleaseEw("reading its aircraft's radars and jammers failed"); picture.EwOps = false; }
            // ((Package F) A side with a campaign spotter alone has its scouts' survival.)
            // ((Reports #9 and #22) Nor one with a campaign raid: a raid alone in its battle is the very case reported.)
            if (picture.Decks.Count == 0 && picture.Strikes.Count == 0 && picture.Raids.Count == 0 && !(picture.DeckOps && picture.Aircraft.Any(a => a.Scout)))
                return new List<SalvoShooter>();
            if (AirTold.Add(side))
            {
                Plugin.Log.LogInfo($"{Ai(side)}the air commander runs {picture.Decks.Count} deck(s) of {side} ({AirCommander.SideDoctrine(picture).Name} doctrine): "
                                   + string.Join(", ", picture.Decks.Select(d => $"{d.Name} ({d.Kind}, {d.Aboard.Where(a => !a.Helicopter).Sum(a => a.Count)} aircraft aboard)"))
                                   + "; the game's own strikes stopped on them, its CAP aimed by the commander, its carrier search pairs and fighter orders stood down"
                                   + (picture.DeckOps ? $"; the carrier ops commander plans {picture.Decks.Count(d => d.Planned)} of them (the game's own AEW, CAP, interceptor and patrol launches stopped there) and its scouts' survival." : "."));
            }
            StopGameStrikes(side, minutes);
            LookLap("air: radars, jammers, the game's strikes");
            IReadOnlyList<CommandOrder> airOrders = AirCommander.Plan(picture, memory);
            LookLap("air: its plan");
            foreach (CommandOrder order in airOrders)
                ApplyAir(side, picture, order, alive, minutes);
            LookLap("air: its orders given");
            HoldCaps(side);
            LookLap("air: its CAP stations held");
            // ((Package L4) Its CAP and interceptors up, whose own engagements its doctrine polices (BattleSession.CapRules).)
            if (CapRulesOn)
                try { PoliceCap(side, AirCommander.SideDoctrine(picture).InterceptNm); } catch (Exception e) { FailCapRules(e); }
            // ((Package L2) The state each aircraft given a contact to identify a look ago is in, logged once.)
            CheckIdentify(minutes);
            // ((Package K) Its scouts' radars held as it set them.)
            if (ScoutRadarHeld.Count > 0 && EwOn)
                try { HoldScoutRadars(); } catch (Exception e) { Failed(EwLever, e); ReleaseEw("holding its scouts' radars failed"); }
            // ((Package F) Its scouts backing off held where they back off to, after UpdateAirStations.)
            if (FleeingStations.Count > 0 || FleeingWays.Count > 0)
                try
                {
                    HoldFleeing();
                }
                catch (Exception e)
                {
                    Failed(DeckLever, e);
                    ReleaseDecks("holding its scouts' stations failed");
                }
            return AirCommander.Shooters(picture);
        }

        // (Each look, the CAP stations of the decks whose CAP it aims moved to them again (AI.UpdateAirStations):
        // a CAP the game launched since was placed by Spawn's SetupCAPLaunch at _mpaRangeFractionOfCAP of the radius and would stay there.)
        // (One deck a formation: UpdateAirStations places every CAP, AEW and MPA station of the deck's formation
        // by that deck's threat bearing and radius, so two decks in one formation (a carrier and a Kiev, two carriers) would move each
        // other's stations back and forth; only the formation's aiming deck does it: AimsFormation.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HoldCaps(string side)
        {
            foreach (BattleUnit planned in Plan.Units.Where(u => Commands(side, u)))
                if (DeckObjects.TryGetValue(planned.Tag, out ObjectBase deck) && CapDecks.Contains(deck) && !deck.IsDestroyed && deck._ai != null && deck.Formation != null
                    && AimsFormation(deck))
                    PlaceAirStations(deck, assign: true);
        }

        // ((Package L2, per-role stations; the second test: AI.UpdateAirStations puts AEW at 0.67 of the CAP's radius, CAP and MPA stations on
        // ONE _threatBearing) A deck's AEW stations on their own bearing at the same radius (0.67 of the CAP's) and its patrol stations (MPA:
        // patrol aircraft, ASW helicopters on an MPA station) on theirs at its MPA radius (PlaceAirStations).
        private static readonly Dictionary<ObjectBase, (float? Aew, float? Mpa)> RoleBearings = new Dictionary<ObjectBase, (float?, float?)>();

        // ((Package L4; the fourth test: "air: its CAP stations held" 21 ms at 4 min, 410 at 12, 1050 at 28, one frame every game minute;
        // "its orders given" 440-846 ms on the looks with a CAP order) The freeze: each look moved every CAP, AEW and patrol station of the
        // aimed formations again, two or three times (AI.UpdateAirStations, then SplitCap's and RoleStations' own placing), unchanged or
        // not. Each placing is the game's FlightDeck.SetThreatBearingStationPosition -> UnitFormation.ChangeStationPosition (the game's code,
        // 0.8.6): Station.StationPosition set (its PropertyChanged raised), the aircraft's tasks cleared (UserRootNode.ClearTasks) and a new
        // GoToRelativePoint task made with its map view model; that task's OnCreate subscribes to its leader's per-frame UpdatePosition and
        // UpdateHeading and ties the subscription to the aircraft (AddTo(agent)), never to the task: clearing the task leaves it live until
        // the aircraft is gone. Every placing thus left listeners behind, and each later placing cost more: a cost growing with the battle's
        // minutes. Now each station is placed once a look at most, by its role's bearing and radius (the deck's CAP bearing, its split axis,
        // its AEW and patrol axes), and only when it is not already there (StationPlacing.Needs: its StationPosition and rotation as the game's
        // own placing would set them): a new aircraft, a station the game placed (Spawn's SetupCAPLaunch at a fraction of the radius), a
        // bearing or radius changed. Its scouts backing off are PlaceFleeing's. Counted for the look's perf line (StationsPlaced, StationsKept).
        private static int _stationsPlaced, _stationsKept;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PlaceAirStations(ObjectBase deck, bool assign = false)
        {
            FlightDeck fd = deck._obp?._flightDeck;
            if (deck.Formation == null || fd == null)
                return;
            List<SeaPower.Station> stations = deck.Formation.Stations.Where(s => s != null && (object)s.UnitObject != null && !s.UnitObject.IsDestroyed
                                                                                  && (s.Role == StationRole.CAP || s.Role == StationRole.AEW || s.Role == StationRole.MPA)
                                                                                  && !FleeingStations.ContainsKey(s.UnitObject)).ToList();
            float main = fd._threatBearing;
            Dictionary<string, bool> axis = SplitAxes(deck, stations, assign, out float? split);
            RoleBearings.TryGetValue(deck, out var role);
            // ((Several Hawkeyes flying as one) Each AEW aircraft up its own slot, kept while it is up; all the deck's counted, one backing off from fighters too.)
            List<SeaPower.Station> early = deck.Formation.Stations.Where(s => s != null && s.Role == StationRole.AEW && (object)s.UnitObject != null && !s.UnitObject.IsDestroyed).ToList();
            foreach (SeaPower.Station station in early.Where(s => !AewSlots.ContainsKey(s.UnitObject)))
                AewSlots[station.UnitObject] = StationPlacing.FreeSlot(early.Where(s => AewSlots.ContainsKey(s.UnitObject)).Select(s => AewSlots[s.UnitObject]));
            // (One left alone, the other landed, keeps the slot it has: moving it to the axis re-placed its station,
            // each placing leaving the game a per-frame listener until the aircraft is gone (see _stationsPlaced). The next one up takes the free slot.)
            string Key(ObjectBase unit) => unit.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (SeaPower.Station station in stations)
                switch (station.Role)
                {
                    case StationRole.CAP:
                        PlaceStation(deck, station, split is float s && axis != null && axis.TryGetValue(Key(station.UnitObject), out bool onSplit) && onSplit ? s : main, fd._currentCAPRadius);
                        break;
                    case StationRole.AEW:
                        PlaceStation(deck, station, (float)StationPlacing.AewSlotBearing(role.Aew ?? main, AewSlots[station.UnitObject]), fd._currentCAPRadius * (float)DeckCommander.AewShareOfCap);
                        break;
                    case StationRole.MPA:
                        PlaceStation(deck, station, role.Mpa ?? main, fd._currentMPARadius);
                        break;
                }
        }

        // One station put at `bearing` (the deck's "none", NoThreatBearing: its rotating stations) and `range` (game units) by the game's own
        // placing (the deck's threat bearing set for it and put back after), unless it is there already.
        // ((Package L5; the fifth test: "air: its orders given" 96-290 ms in one frame on the looks with a CAP order, 11 stations placed at
        // once) A placing is queued (StationsDue, one per station, the newest kept) and given by AirStationsFrame, PlacementQueue.PerFrame a
        // frame at most, from the Watcher's Update; `now`: at once (a scout backing off from fighters: PlaceFleeing).)
        private static readonly PlacementQueue<SeaPower.Station, (ObjectBase Deck, SeaPower.Station Station, float Bearing, float Range)> StationsDue =
            new PlacementQueue<SeaPower.Station, (ObjectBase, SeaPower.Station, float, float)>();

        // (The Watcher's Update, each frame) The air stations due, a few a frame: each given if its deck and aircraft are still there, the
        // station still its deck's formation's, and not now held by a scout backing off.
        private static void AirStationsFrame()
        {
            if (StationsDue.Count == 0)
                return;
            try
            {
                foreach (var (deck, station, bearing, range) in StationsDue.Take())
                    if ((object)deck != null && !deck.IsDestroyed && deck._obp?._flightDeck != null && deck.Formation != null && deck.Formation.Stations.Contains(station)
                        && (object)station.UnitObject != null && !station.UnitObject.IsDestroyed && !FleeingStations.ContainsKey(station.UnitObject))
                        GiveStation(deck, station, bearing, range);
            }
            catch (Exception e)
            {
                StationsDue.Clear();
                Failed(AirOpsLever, e);
                ReleaseAirOps("placing its air stations failed");
            }
        }

        private static void GiveStation(ObjectBase deck, SeaPower.Station station, float bearing, float range)
        {
            FlightDeck fd = deck._obp._flightDeck;
            float main = fd._threatBearing;
            try
            {
                // (Game 0.9) Less the turn the game is about to give a second or later CAP station (StationPlacing.GameBearing).
                fd._threatBearing = (float)StationPlacing.GameBearing(bearing, CapSpreadOf(deck, station));
                fd.SetThreatBearingStationPosition(station.UnitObject, range);
            }
            finally
            {
                fd._threatBearing = main;
            }
        }

        // (Game 0.9) The turn the game's placing gives this station: by its place among ALL its formation's CAP stations, as the game counts
        // them (FlightDeck.SetThreatBearingStationPosition: empty ones too); none for an AEW or patrol station.
        private static double CapSpreadOf(ObjectBase deck, SeaPower.Station station) =>
            station.Role == StationRole.CAP && deck.Formation != null
                ? StationPlacing.CapSpreadDeg(deck.Formation.Stations.Where(s => s != null && s.Role == StationRole.CAP).ToList().IndexOf(station))
                : 0;

        private static void PlaceStation(ObjectBase deck, SeaPower.Station station, float bearing, float range, bool now = false)
        {
            // (Game 0.9, BattleSession.Headings) The mod's bearing is true; the game turns the station by it in its grid. Made a grid angle
            // where the deck is, here once, for the test below and for the placing (GiveStation and the queue take the grid angle).
            if (bearing <= StationPlacing.NoBearingAbove)
                bearing = GridCourse(bearing, deck._geoPosition);
            Vector3 at = station.StationPosition;
            if (!StationPlacing.Needs(at.x, at.z, station.rotationOverride.enabled, station.rotationOverride.rotates,
                                      StationPlacing.Vector(bearing, range, deck is LandUnit, CapSpreadOf(deck, station))))
            {
                // (Self-healing: an idle aircraft no longer flying to its station (its tasks gone after an engagement, an
                // identification) placed once again; not again until it has been seen on its station since: StationHealed.)
                // ((Package L5) Kept where it is: a placing still waiting for it is dropped, stale now.)
                if (!OffStation(station.UnitObject))
                {
                    StationHealed.Remove(station.UnitObject);
                    StationsDue.Remove(station);
                    _stationsKept++;
                    return;
                }
                if (!StationHealed.Add(station.UnitObject))
                {
                    StationsDue.Remove(station);
                    _stationsKept++;
                    return;
                }
            }
            if (now)
            {
                StationsDue.Remove(station);
                GiveStation(deck, station, bearing, range);
            }
            else
                StationsDue.Put(station, (deck, station, bearing, range));
            _stationsPlaced++;
        }

        private static readonly HashSet<ObjectBase> StationHealed = new HashSet<ObjectBase>();
        private static readonly HashSet<string> IdleAirStates = new HashSet<string> { "Default", "MovingInFormation", "CAP", "AirborneEarlyWarningLine", "AirborneEarlyWarningOrbit", "MPA" };

        // Whether an aircraft on an air station is idle and flies to no station (no relative waypoint task of the game's: GoToRelativePoint,
        // GoToRelativeToStationPoint): not engaging, identifying, tasked by the commander, backing off, aligning, in a busy state.
        private static bool OffStation(ObjectBase unit)
        {
            if (unit._ai == null || (object)unit._ai._objectToDestroy != null || (object)unit._ai._objectToIdentify != null
                || unit._currentEngageTasks.Count > 0 || unit.Aligning || !IdleAirStates.Contains(unit.StateMachine?.CurrentStateName ?? ""))
                return false;
            int id = unit.GetInstanceID();
            if (AirOrdered.ContainsKey(id) || CapWingmen.ContainsKey(id) || AirTasked.ContainsKey(id) || IdentifyGiven.ContainsKey(unit) || IdentifyFreed.ContainsKey(unit)
                || FleeingStations.ContainsKey(unit) || FleeingWays.ContainsKey(unit))
                return false;
            // (The game's own test: its first waypoint task a relative one, to a leader or a station.)
            return !unit.IsCurrentActiveWaypointRelative();
        }

        // (The deck whose CAP places its formation's stations: its leader when it is one of the decks aimed,
        // else the first of them by campaign tag.)
        private static bool AimsFormation(ObjectBase deck)
        {
            if (deck.Formation == null || deck.IsFormationLeader)
                return true;
            List<ObjectBase> mates = CapDecks.Where(d => (object)d != null && !d.IsDestroyed && d.Formation == deck.Formation).ToList();
            if (mates.Any(d => d.IsFormationLeader))
                return false;
            return mates.OrderBy(d => d._campaignTag ?? "", StringComparer.Ordinal).FirstOrDefault() == deck;
        }

        // (1.) The side's air read into its picture.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadAir(string side, BattlePicture picture, Dictionary<string, ObjectBase> alive, double minutes)
        {
            Core.Data.IUnitCatalog catalog = CampaignSession.Sim.Catalog;
            picture.Night = SensorUtils.IsTooDarkForVisualOnlySensors();
            // ((Allied battle AI, package 2) Its own carriers' start pairs' belief (the enemy's alone have any: Battles.AddCarrierSearches),
            // else the engagement's point: where an allied side's searches go first.)
            picture.Believed = Plan.Searches.Where(s => Plan.Units.Any(u => u.Tag == s.CarrierTag && Commands(side, u))).Select(s => (GeoPoint?)s.Believed).FirstOrDefault()
                               ?? Plan.Engagement.Point;
            AirObjects = AirObjectsBySide[side] = new Dictionary<string, ObjectBase>();
            // Its decks. ((Allied battle AI, package 2) Those of its key: an allied carrier's and field's for the allied commander, never
            // the player's own decks, which he flies.)
            foreach (BattleUnit planned in Plan.Units.Where(u => Commands(side, u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Field)))
            {
                if (!alive.TryGetValue(planned.Tag, out ObjectBase unit) || unit._obp?._flightDeck == null || !IsDeck(unit))
                    continue;
                DeckObjects[planned.Tag] = unit;
                FlightDeck deck = unit._obp._flightDeck;
                // ((1.0.3) A deck not given the campaign's loadout years yet: given them first, guarded (LoadoutYears.DeckYears; S3).)
                DeckYears(unit);
                List<ObjectBaseParameters.UnitRoles> roles = unit._obp._unitRoles;
                bool cvs = roles.Contains(ObjectBaseParameters.UnitRoles.CVS);
                var read = new AirPictures.DeckRead
                {
                    Tag = planned.Tag, Nation = planned.Nation, Position = GameGeo.FromGame(unit._geoPosition._latitude, unit._geoPosition._longitude),
                    Name = planned.Kind == BattleUnitKind.Field ? planned.GroupName : planned.Hull?.Name ?? catalog.DisplayName(planned.UnitIni),
                    Kind = planned.Kind == BattleUnitKind.Field || roles.Contains(ObjectBaseParameters.UnitRoles.Airfield) ? DeckKind.Airfield
                        : roles.Contains(ObjectBaseParameters.UnitRoles.Carrier) ? DeckKind.Carrier : DeckKind.Cvs,
                    // (A field with its runway out launches nothing, for any of the commander's plans.
                    // (But its helicopters and vertical take-off types: only those are read aboard it then, below.)
                    Working = !deck.Inoperable.Value && (!planned.RunwayOut || deck._vehiclesOnBoard.Any(v => v != null && v.Numbers > 0 && VerticalType(v._fileName))),
                    // (The game's own air ops: its deck AI on, a CVS only while it leads its formation, AI.HandleCarrierFunctions.)
                    // (And an AI to aim: a CAP order is only given, and kept, where it is applied.)
                    RunsAirOps = !deck._aiDisabled && unit._ai != null && (!cvs || unit.Formation == null || unit.IsFormationLeader),
                    // ((Package L2) Sinking (its compartments' own flag, as DeckUnplanned reads it): no strike planned from it.)
                    Sinking = (unit as Vessel)?._compartments?._isSinking == true,
                };
                var names = new HashSet<string>(deck._vehiclesOnBoard.Where(v => v != null && v.Numbers > 0)
                                                    .SelectMany(v => v.Loadouts.Where(l => l != null && !string.IsNullOrEmpty(l.Name)).Select(l => l.Name)));
                Dictionary<string, List<(VehicleTypeOnBoard, int)>> strike = names.ToDictionary(n => n, n => unit.FlightDeckGetUnitAndNumberForLoadout(n, VehicleTypeOnBoard.PermittedUsage.Airstrike));
                Dictionary<string, List<(VehicleTypeOnBoard, int)>> cap = names.ToDictionary(n => n, n => unit.FlightDeckGetUnitAndNumberForLoadout(n, VehicleTypeOnBoard.PermittedUsage.CAP));
                foreach (VehicleTypeOnBoard vehicle in deck._vehiclesOnBoard.Where(v => v != null && v.Numbers > 0 && (v._objectType == ObjectBase.ObjectType.Aircraft || v._objectType == ObjectBase.ObjectType.Helicopter)
                                                                                        && (!planned.RunwayOut || VerticalType(v._fileName))))
                {
                    var aboard = new AirPictures.AboardRead { Type = vehicle._fileName, Count = vehicle.Numbers };
                    foreach (Loadout loadout in vehicle.Loadouts.Where(l => l != null && !string.IsNullOrEmpty(l.Name)))
                        aboard.Loadouts.Add(new AirPictures.LoadoutRead
                        {
                            Name = loadout.Name, Ready = Math.Min(vehicle.Numbers, loadout.Available.Value),
                            StrikeReady = strike[loadout.Name].Where(e => e.Item1 == vehicle).Select(e => e.Item2).DefaultIfEmpty(0).Sum(),
                            CapReady = cap[loadout.Name].Where(e => e.Item1 == vehicle).Select(e => e.Item2).DefaultIfEmpty(0).Sum(),
                            Night = !picture.Night || NightCapable(vehicle, loadout, airTargets: false),
                            NightAir = !picture.Night || NightCapable(vehicle, loadout, airTargets: true),
                        });
                    read.Aboard.Add(aboard);
                }
                picture.Decks.Add(AirPictures.Deck(catalog, read));
            }
            // Its launches found on its decks' tasks (as the 0.24.3 search pairs: NoteSearchAircraft).
            if (AirLaunches.Count > 0)
                foreach (ObjectBase unit in picture.Decks.Select(d => DeckObjects[d.Tag]))
                {
                    FlightDeck deck = unit._obp._flightDeck;
                    foreach (FlightDeckTask task in deck.FlightDeckTasks.Concat(deck._flightDeckTasksToAdd))
                    {
                        if (task?._ltp == null || task.Vehicle == null)
                            continue;
                        int at = AirLaunches.FindIndex(l => l.Ltp == task._ltp);
                        if (at < 0)
                            continue;
                        var (_, launchSide, mission, number, _) = AirLaunches[at];
                        AirLaunches.RemoveAt(at);
                        AirTasked[task.Vehicle.GetInstanceID()] = (launchSide, mission, number);
                        if (mission == AirMission.Search)
                            SearchAircraft.Add(task.Vehicle.GetInstanceID());
                        // ((Package K) A strike's jammer, or any EW aircraft of its launches (a SEAD EA-6B, an escort, a
                        // search), the commander's from its deck task on: the game's own jammer AI kept off it.)
                        if (EwOn && (mission == AirMission.Jammer || IsEwAircraft(task.Vehicle)))
                            JamOwned.Add(task.Vehicle);
                    }
                }
            // Its strikes.
            var inStrike = new Dictionary<int, int>();
            foreach (MadeStrike made in MadeStrikes.Values.Where(m => m.Side == side).OrderBy(m => m.Number))
            {
                StrikePicture strike = StrikeOf(made, catalog, minutes);
                foreach (ObjectBase aircraft in made.Strike._attackAircraft.Where(a => (object)a != null))
                    inStrike[aircraft.GetInstanceID()] = made.Number;
                picture.Strikes.Add(strike);
            }
            // Its aircraft in the air.
            List<Taskforce> tables = TablesOf(side).ToList();
            // ((No runaway searches) Its searches still on a deck count as up: those whose launch isn't found yet, and
            // those found not yet in the air.)
            AirLaunches.RemoveAll(l => minutes - l.At > PendingLaunchMinutes);
            picture.PendingSearches = AirLaunches.Count(l => l.Side == side && l.Mission == AirMission.Search);
            foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
            {
                // ((Package L4) One of its own shot down (not one despawned on landing: DeSpawn sets its spawn time to the end of time, as
                // WatchWings reads it): CapEngagement.NoteLosses.)
                if ((object)aircraft != null && aircraft.IsDestroyed && aircraft._spawnTime < double.MaxValue && tables.Contains(aircraft._taskforce))
                    picture.AirLost.Add(AirKey(aircraft));
                if (aircraft == null || aircraft.IsDestroyed || !tables.Contains(aircraft._taskforce))
                    continue;
                int id = aircraft.GetInstanceID();
                if (!(aircraft is Aircraft { _isInFlight: true }))
                {
                    if (AirTasked.TryGetValue(id, out var waiting) && waiting.Side == side && waiting.Mission == AirMission.Search)
                        picture.PendingSearches++;
                    continue;
                }
                string key = AirKey(aircraft);
                AirObjects[key] = aircraft;
                AirMission mission = AirMission.Other;
                int number = 0;
                if (inStrike.TryGetValue(id, out int striking))
                    (mission, number) = (AirMission.Strike, striking);
                else if (AirTasked.TryGetValue(id, out var tasked) && tasked.Side == side)
                    (mission, number) = (tasked.Mission, tasked.Strike);
                else if (SearchAircraft.Contains(id))
                    mission = AirMission.Search;
                else
                    switch (aircraft.Formation?.GetStationForUnit(aircraft)?.Role)
                    {
                        case StationRole.CAP: mission = AirMission.Cap; break;
                        case StationRole.Intercept: mission = AirMission.Intercept; break;
                        case StationRole.AEW: mission = AirMission.Aew; break;
                        case StationRole.MPA: mission = AirMission.Mpa; break;
                    }
                ObjectBase pair = FliesOn(aircraft);
                picture.Aircraft.Add(new AircraftPicture
                {
                    Key = key, Type = aircraft._obp?._objectIniName, HomeTag = aircraft._homeBase?._campaignTag, Mission = mission, Strike = number,
                    Position = GameGeo.FromGame(aircraft._geoPosition._latitude, aircraft._geoPosition._longitude),
                    CourseDeg = TrueCourseOf(aircraft), SpeedKn = aircraft._velocityInKnots,
                    Fighter = Fighting(aircraft), Busy = aircraft._ai?._objectToDestroy != null || aircraft._currentEngageTasks.Count > 0,
                    Campaign = !string.IsNullOrEmpty(aircraft._campaignTag),
                    // (A pair: its formation's leader when that is an aircraft; a CAP's formation is its deck's.)
                    PairKey = pair != aircraft && pair.IsAirUnit ? AirKey(pair) : key,
                    // ((Package L5) A SEAD aircraft's ARM reach from here by the game's kinematics.)
                    ArmKinematicNm = mission == AirMission.Sead ? ArmKinematicNm(aircraft) : 0,
                });
            }
            // The other side's aircraft its own tables hold that aren't campaign units: hostile as the table believes (never the truth).
            var tracks = new Dictionary<string, (ObjectBase Unit, BattlePictures.TrackRead Read)>();
            foreach (Taskforce table in tables)
                foreach (KeyValuePair<ObjectBase, Vehicle> entry in table.PlottingTable.LocalVehicles)
                {
                    ObjectBase unit = entry.Key;
                    Vehicle track = entry.Value;
                    if (unit == null || unit.IsDestroyed || track == null || !string.IsNullOrEmpty(unit._campaignTag) || tables.Contains(unit._taskforce)
                        || unit._type != ObjectBase.ObjectType.Aircraft && unit._type != ObjectBase.ObjectType.Helicopter)
                        continue;
                    // ((Allied battle AI, package 2) For the allied key only an aircraft of a taskforce hostile to the allies' by the
                    // game's own relation, before any belief of the track's is asked: the player's wing aloft is on the allied table
                    // too (shared) and must never be an air track, a raid to intercept or a CAP's target, "Unknown" or not.)
                    if (!Foe(side, unit))
                        continue;
                    RelationsState believed = track.CurrentRelationship();
                    if (believed != RelationsState.Hostile && believed != RelationsState.Unknown)
                        continue;
                    GeoPosition at = track.Position.Value;
                    if (at._latitude == 0 && at._longitude == 0)
                        continue;
                    string key = AirKey(unit);
                    bool live = !track.IsDormant.Value;
                    var read = new BattlePictures.TrackRead
                    {
                        Position = GameGeo.FromGame(at._latitude, at._longitude), Live = live, Classified = believed == RelationsState.Hostile, Identified = track.Identified.Value,
                    };
                    if (live)
                    {
                        Vector3 v = track.UnityVelocityVector;
                        double knots = new Vector2(v.x, v.z).magnitude / UnityPerKnot;
                        read.SpeedKn = knots;
                        read.CourseDeg = knots < 0.5 ? (double?)null : (Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg + 360) % 360;
                    }
                    if (!tracks.TryGetValue(key, out var had) || live && !had.Read.Live)
                        tracks[key] = (unit, read);
                }
            foreach (var (key, (unit, read)) in tracks)
            {
                if (read.Live)
                    TrackSeen[(side, key)] = minutes;
                if (!TrackSeen.TryGetValue((side, key), out double seen))
                    continue;
                read.SeenMinutes = seen;
                AirObjects[key] = unit;
                picture.AirTracks.Add(AirPictures.AirTrack(catalog, key, unit._obp?._objectIniName, read, minutes));
            }
            // ((Reports #9 and #22) Its campaign raids.)
            RaidPart(() => ReadRaids(side, picture), "read");
        }

        private static string AirKey(ObjectBase unit) => string.IsNullOrEmpty(unit._campaignTag) ? $"air:{unit.GetInstanceID()}" : unit._campaignTag;

        // A deck the game runs air ops on (AI.HandleCarrierFunctions' roles): a carrier, an airfield, a CVS, a CVL.
        private static bool IsDeck(ObjectBase unit)
        {
            List<ObjectBaseParameters.UnitRoles> roles = unit._obp._unitRoles;
            return roles.Contains(ObjectBaseParameters.UnitRoles.Carrier) || roles.Contains(ObjectBaseParameters.UnitRoles.Airfield)
                   || roles.Contains(ObjectBaseParameters.UnitRoles.CVS) || roles.Contains(ObjectBaseParameters.UnitRoles.CVL);
        }

        // (Game 0.9: through NightSight, the game's test less the plain eye's new night vision.)
        // A loadout's sight at night, as the game's own CAP launch tests it (ObjectBase.IsNightCapableFit: airTargets true;
        // a strike's or a search's at surface targets, airTargets false).
        private static bool NightCapable(VehicleTypeOnBoard vehicle, Loadout loadout, bool airTargets)
        {
            try
            {
                return NightSight.OfLoadout(loadout.OwnerIni ?? Utils.GetSOP("aircraft", vehicle._fileName)?._ini, loadout.Name, airTargets);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ((Package L5: the A-6 problem may have come from flying too low) In the game's code (0.8.6): an engage task's
        // reach is ObjectBase.GetMaxEngagementRanges' KinematicRange, GetKinematicRange from the shooter's own position, height and speed
        // (AmmunitionParameters.MaxRangeRough; a Shrike's ApplyKinematics: much shorter low down), the hardpoint closing in until it is in
        // reach (EngageSurfaceContact's ingress). Its anti-radiation missile's (the one it carries most of) for a target at its book range
        // (GetMaxEngagementRanges' own fire position with no target), in nm; 0: none aboard, or the game's read failed.
        private static double ArmKinematicNm(ObjectBase aircraft)
        {
            // (Its read in a method of its own: one the game's update took a member from fails at its call, inside this try.)
            try
            {
                return ArmKinematicRead(aircraft);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double ArmKinematicRead(ObjectBase aircraft)
        {
            {
                Ammunition arm = aircraft.AmmunitionAmountDictionary.Where(e => e.Value > 0).Select(e => (Ammo: aircraft.getAmmunitionByName(e.Key), e.Value))
                    .Where(e => e.Ammo?._ap != null && e.Ammo._ap._type == Ammunition.Type.Missile
                                && (e.Ammo._ap._guidanceType == AmmunitionParameters.GuidanceType.AntiRadiationHoming
                                    || e.Ammo._ap._vesselAttackGuidanceType == AmmunitionParameters.GuidanceType.AntiRadiationHoming))
                    .OrderByDescending(e => e.Value).Select(e => e.Ammo).FirstOrDefault();
                if (arm == null)
                    return 0;
                Vector3 at = aircraft.transform.position;
                var fire = new Vector3(at.x + arm._ap._launchRangesInUnity.y, arm._ap.TypicalTargetAlt, at.z);
                double nm = aircraft.GetKinematicRange(null, arm, fire, false, arm._ap.TypicalTargetVelocity).MaxRange / UnityPerNm;
                return double.IsNaN(nm) || double.IsInfinity(nm) || nm <= 0 ? 0 : nm;
            }
        }

        // ((Package L5) Its leader within its MissileAttack's start range of its current waypoint (its aim, WP_Attack).)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool InStartRange(AirStrike strike, ObjectBase leader) =>
            strike.StateMachine?.CurrentState is AirStrikeStates.MissileAttack attack && attack._attackStartRange > 0
            && leader.GetDistToCurrentActiveWaypoint() <= attack._attackStartRange;

        // One of its strikes as its AirStrike stands (AirStrikeStates; its run begun once its aircraft have the game's run waypoints or
        // engage tasks: MissileAttack and BombingRun's BeginAttack).
        private static StrikePicture StrikeOf(MadeStrike made, Core.Data.IUnitCatalog catalog, double minutes)
        {
            AirStrike strike = made.Strike;
            List<ObjectBase> attack = strike._attackAircraft.Where(a => (object)a != null && !a.IsDestroyed).ToList();
            string state = strike.StateMachine?.CurrentStateName ?? "";
            bool run = attack.Any(a => a._currentEngageTasks.Count > 0 || a.GetCurrentActiveWaypointName() is string wp && (wp == "WP_Retreat" || wp == "WP_Homebase"));
            StrikePhase phase = strike._isFinished ? StrikePhase.Finished
                : strike._retreating || state == "Retreat" ? StrikePhase.Retreating
                : state == "AssigningAircraft" || state == "WaitForSupportStrike" ? StrikePhase.Preparing
                : state == "Launch" ? StrikePhase.Launching
                : state == "AssembleAndDepart" ? StrikePhase.Assembling
                : state == "Transition" ? StrikePhase.Transit
                : (state == "MissileAttack" || state == "BombingRun") && !run ? StrikePhase.Transit
                : StrikePhase.Attacking;
            ObjectBase leader = strike._attackFormation?.LeaderStation?.UnitObject is ObjectBase l && !l.IsDestroyed ? l : attack.FirstOrDefault();
            var picture = new StrikePicture
            {
                Number = made.Number, TargetKey = made.TargetKey, Phase = phase, Aircraft = attack.Count, Nation = made.Nation,
                Missiles = made.Ammo == null ? 0 : attack.Sum(a => a.getAmmunitionAmountByName(made.Ammo)),
                LaunchNm = strike._maxRelevantWeaponRangeNM > 0 ? strike._maxRelevantWeaponRangeNM : made.Weapon?.RangeNm ?? 0,
                Weapon = made.Weapon,
            };
            // (Its launches still to come, for its launch progress (the form-up time-out).)
            picture.ToLaunch = strike._attackAircraftToLaunch;
            // ((Package L5) In the game's attack state, its run not begun; and stalled: a missile strike whose leader has been within
            // MissileAttack's _attackStartRange of its aim (WP_Attack) StallSeconds without its run beginning (MissileAttack looks every
            // 10 s and begins only on a track good to 20 nm).)
            picture.InAttack = (state == "MissileAttack" || state == "BombingRun") && !run && !strike._retreating;
            // (Its read in a method of its own, inside a try, gated by its game members (GameFacts.BattleAiAir):
            // a failure leaves it unstalled, the strike as before.)
            bool stalled = false;
            if (picture.InAttack && state == "MissileAttack" && (object)leader != null && GameFacts.Has(GameFacts.BattleAiAir))
                try
                {
                    stalled = InStartRange(strike, leader);
                }
                catch (Exception)
                {
                    stalled = false;
                }
            if (stalled)
            {
                if (made.StalledSince < 0)
                    made.StalledSince = MissionTime;
                picture.Stalled = MissionTime - made.StalledSince >= StallSeconds;
            }
            else
                made.StalledSince = -1;
            if ((object)leader != null)
            {
                picture.Leader = GameGeo.FromGame(leader._geoPosition._latitude, leader._geoPosition._longitude);
                picture.LeaderSpeedKn = leader._velocityInKnots;
                // ((Package L6) Its route still to fly (AirStrike.BuildTransitionRoute's flank dogleg): the way to its launch point. Its read
                // failing, none: straight in, as before.)
                try
                {
                    picture.Route = NextWaypoints(leader, StrikeRouteMost);
                }
                catch (Exception)
                {
                    picture.Route = null;
                }
                // (Its missile's flight as the game flies it, read off an aircraft carrying it: AmmunitionParameters, as LaunchersOf.)
                if (made.Ammo != null && made.Weapon != null && attack.Select(a => a.getAmmunitionByName(made.Ammo)?._ap).FirstOrDefault(ap => ap != null) is AmmunitionParameters ap)
                {
                    bool lofts = ap._maxLoftAltUnity > 0;
                    if (ap._maxVelocityInKnots > 0)
                        made.Weapon.SpeedKn = ap._maxVelocityInKnots;
                    made.Weapon.TerminalSpeedKn = ap._terminalVelocityInKnots;
                    made.Weapon.TerminalNm = ap._terminalLoft ? 0 : Math.Min(10000, ap._terminalApproachDistMiles);
                    // ((Allied battle AI, package 2) Its seeker, the round's own: where it switches on (the raw
                    // figure, a lofting round's too; a launcher-guided round's within its seeker's range) and what it sees (SeekerOnto,
                    // in its own try). The allied key's strikes alone: an enemy's never needs it, nor reads it.)
                    if (BattleSides.IsAlliedKey(made.Side))
                        SeekerOnto(made.Weapon, ap);
                    made.Weapon.LoftSpeedKn = lofts ? ap._maxLoftVelocityInKnots : 0;
                    made.Weapon.LoftBeyondNm = lofts ? Math.Max(ap._seaSkimmingStartDistToTargetUnity / UnityPerNm, ap._finalFlightPhaseDistToTarget) : 0;
                }
            }
            return picture;
        }

        // (1.0.1, Jake285's freeze) A strike called back. Before its launch (AssigningAircraft, WaitForSupportStrike, Launch or
        // AssembleAndDepart, no attack aircraft up): finished at once (AirStrike.Finish, the game's own end: its taskforce drops it before its
        // next step; its launches still waiting on a deck aborted by SweepStrikes), never sent to its Retreat state, whose way out of
        // AssembleAndDepart (onExit) leads its first attack aircraft and threw on an empty list every physics step, stopping every unit
        // (AssembleAndDepartPatch guards that too). Otherwise its Retreat state (_retreating, from any state: AtAny), as before.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CallBack(AirStrike strike)
        {
            string state = strike.StateMachine?.CurrentStateName ?? "";
            bool unlaunched = state == "AssigningAircraft" || state == "WaitForSupportStrike" || state == "Launch" || state == "AssembleAndDepart";
            if (unlaunched && !strike._attackAircraft.Any(a => (object)a != null && !a.IsDestroyed))
                strike.Finish();
            else
                strike._retreating = true;
        }

        // (2.) The game's own strikes held off on the side's decks; (and any it made before (the mission's
        // start, ahead of the first look: the player's fields are known places, SpottedBy) called back: every strike in the side's
        // taskforces' _airStrikes neither the commander's nor its jamming support (_parentAirStrike), its launches then swept as one of the
        // commander's called back, SweepStrikes).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StopGameStrikes(string side, double minutes)
        {
            foreach (BattleUnit planned in Plan.Units.Where(u => Commands(side, u)))
                if (DeckObjects.TryGetValue(planned.Tag, out ObjectBase deck) && (object)deck != null && !deck.IsDestroyed && deck._ai != null)
                {
                    deck._ai._airstrikeAllowedTime = GameTime.missionElapsedTime + GameStrikesHeldSeconds;
                    StoppedDecks.Add(deck);
                }
            var ours = new HashSet<AirStrike>(MadeStrikes.Values.Where(m => m.Side == side).Select(m => m.Strike));
            foreach (Taskforce table in TablesOf(side))
                foreach (AirStrike strike in table._airStrikes.ToList())
                {
                    if (strike == null || strike._isFinished || strike._retreating || ours.Contains(strike) || strike._parentAirStrike != null && ours.Contains(strike._parentAirStrike)
                        || !GameStrikesStopped.Add(strike))
                        continue;
                    CallBack(strike);
                    ClosedStrikes.Add(strike);
                    Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: air: a strike of the game's own ({strike._type}, at "
                                       + $"{string.Join(", ", strike._initialTargets.Where(t => (object)t != null).Select(t => NameOf(t)))}) called back: the commander's strikes only.");
                }
        }

        // (Every half second, each strike closed (called back, over: the commander's, their jamming support,
        // the game's own it called back): its launch tasks still waiting on a deck aborted (FlightDeck.abortLaunchTask(_uid): its aircraft
        // and their load back aboard, as the game's own abort), and any of its aircraft launched after it closed (Spawn.onExit adds one to a
        // finished strike's _attackAircraft and gives it unlimited fuel) sent home, its unlimited fuel taken off: no aircraft circling for ever
        // on a strike that is gone. A failure stops the sweep alone, logged.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SweepStrikes()
        {
            foreach (MadeStrike made in MadeStrikes.Values)
                if (made.Strike._isFinished || made.Strike._retreating)
                {
                    if (!SweptStrikes.Contains(made.Strike))
                        ClosedStrikes.Add(made.Strike);
                    foreach (AirStrike support in made.Strike._supportingAirstrikes.Where(s => s != null && !SweptStrikes.Contains(s)))
                        ClosedStrikes.Add(support);
                }
            var settled = new List<AirStrike>();
            foreach (AirStrike strike in ClosedStrikes)
            {
                bool waiting = false, flying = false;
                foreach (ObjectBase deck in strike._participatingAirBases.Where(d => (object)d != null && !d.IsDestroyed && d._obp?._flightDeck != null))
                {
                    FlightDeck flightDeck = deck._obp._flightDeck;
                    foreach (PendingLaunchTask task in flightDeck.FlightDeckTasks.OfType<PendingLaunchTask>().Where(t => t._ltp?._airStrike == strike).ToList())
                    {
                        flightDeck.abortLaunchTask(task._uid);
                        waiting = true;
                    }
                }
                foreach (ObjectBase aircraft in strike._attackAircraft.Concat(strike._escortFighters))
                {
                    if ((object)aircraft == null || aircraft.IsDestroyed || !(aircraft is Aircraft { _isInFlight: true }))
                        continue;
                    aircraft._unlimitedFuel = false;
                    if (aircraft.CurrentOrder.Value?.OrderType != Order.Type.ReturnToBase && !AirSentHome.Contains(aircraft.GetInstanceID()))
                    {
                        flying = true;
                        if (SendAirHome(aircraft))
                            Plugin.Log.LogInfo($"{Ai(aircraft)}air: {NameOf(aircraft)}, of a strike closed and not going home (launched after it closed), sent home.");
                    }
                }
                // ((Package E) Settled: nothing of it waiting on a deck, nothing of it up but going home: pruned, never
                // swept again (the sweep looked at every strike ever closed, every half second, for the whole battle).)
                if (!waiting && !flying)
                    settled.Add(strike);
            }
            foreach (AirStrike strike in settled)
            {
                ClosedStrikes.Remove(strike);
                SweptStrikes.Add(strike);
            }
        }

        // ((Package E: the US Navy's CAP split with no threat known) The deck's CAP fighters on its split axis
        // (CapOrder.SplitBearingDeg), at its CAP radius: the deck's threat bearing set to the split one for those stations alone
        // (FlightDeck.SetThreatBearingStationPosition, as AI.UpdateAirStations places each), then put back. After each UpdateAirStations.
        // (Which fighter flies which axis is sticky (CapAxisOf, by deck: AirCommander.AssignCapAxes): a
        // newcomer joins its flight's axis (its formation leader, FliesOn), else the newcomers of a look go by pairs to the axis with fewer
        // fighters; gone or recovered ones pruned. No reshuffle when the deck launches more. (The game's CAP has no flight
        // (FliesOn finds the ship): a lone newcomer waits a look on the main axis for its wingman (CapWaiting). Placed once a look, by
        // HoldCaps (`assign`); a CAP order's own UpdateAirStations only puts those already placed back on their axis.)
        private static readonly Dictionary<ObjectBase, Dictionary<string, bool>> CapAxisOf = new Dictionary<ObjectBase, Dictionary<string, bool>>();
        private static readonly Dictionary<ObjectBase, HashSet<string>> CapWaiting = new Dictionary<ObjectBase, HashSet<string>>();

        // ((Package L4) The split axis and which CAP fighter flies it (null: no split), for PlaceAirStations: its CAP stations among `stations`.)
        private static Dictionary<string, bool> SplitAxes(ObjectBase deck, List<SeaPower.Station> stations, bool assign, out float? split)
        {
            split = null;
            if (!CapSplits.TryGetValue(deck, out float bearing))
                return null;
            split = bearing;
            if (!CapAxisOf.TryGetValue(deck, out Dictionary<string, bool> axis))
                CapAxisOf[deck] = axis = new Dictionary<string, bool>();
            if (!CapWaiting.TryGetValue(deck, out HashSet<string> waiting))
                CapWaiting[deck] = waiting = new HashSet<string>();
            string Key(ObjectBase unit) => unit.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (assign)
                AirCommander.AssignCapAxes(axis, stations.Where(s => s.Role == StationRole.CAP)
                                               .Select(s => (Key(s.UnitObject), FliesOn(s.UnitObject) is ObjectBase lead && lead != s.UnitObject && lead.IsAirUnit ? Key(lead) : null)),
                                           waiting);
            return axis;
        }

        // (3.) One air order applied, logged.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyAir(string side, BattlePicture picture, CommandOrder order, Dictionary<string, ObjectBase> alive, double minutes)
        {
            string at = $"{Ai(side)}{minutes:0} min: air: ";
            switch (order)
            {
                case CapOrder cap:
                {
                    Plugin.Log.LogInfo(at + order.Describe() + ".");
                    if (!DeckObjects.TryGetValue(cap.DeckTag, out ObjectBase deck) || deck._ai == null)
                        return;
                    FlightDeck fd = deck._obp._flightDeck;
                    fd._recalculateThreatBearing = false;
                    fd._threatBearing = cap.BearingDeg is double b ? (float)((b % 360 + 360) % 360) : NoThreatBearing;
                    fd._currentCAPRadius = (float)(cap.RadiusNm * UnityPerNm);
                    // ((Package F) Its patrol aircraft's station kept under the CAP (a doctrine that keeps its scouts under it); the
                    // game's own radius kept for the release.)
                    if (cap.MpaRadiusNm is double mpa && DeckOpsOn)
                    {
                        if (!SavedMpaRadius.ContainsKey(deck))
                            SavedMpaRadius[deck] = fd._currentMPARadius;
                        fd._currentMPARadius = (float)(mpa * UnityPerNm);
                    }
                    CapDecks.Add(deck);
                    // ((Package E) Its split axis, if any: every other CAP station there (SplitCap).)
                    if (cap.SplitBearingDeg is double split && cap.BearingDeg != null)
                        CapSplits[deck] = (float)((split % 360 + 360) % 360);
                    else
                    {
                        CapSplits.Remove(deck);
                        CapAxisOf.Remove(deck);
                        CapWaiting.Remove(deck);
                    }
                    // ((Package L2) Its AEW and patrol stations on their own axes, if any (RoleStations).)
                    if (cap.AewBearingDeg != null || cap.MpaBearingDeg != null)
                        RoleBearings[deck] = (cap.AewBearingDeg is double aew ? (float)((aew % 360 + 360) % 360) : (float?)null,
                                              cap.MpaBearingDeg is double patrol ? (float)((patrol % 360 + 360) % 360) : (float?)null);
                    else
                        RoleBearings.Remove(deck);
                    // ((Package L4) Each station placed once, only where it changed: PlaceAirStations.)
                    if (deck.Formation != null && AimsFormation(deck))
                        PlaceAirStations(deck);
                    return;
                }
                case ScoutOrder scout:
                {
                    // ((Package L2) An over-the-horizon helicopter from a cruiser's or a destroyer's deck: the ship itself, afloat.)
                    if (!DeckObjects.TryGetValue(scout.DeckTag, out ObjectBase deck) && !(scout.Helicopter && alive.TryGetValue(scout.DeckTag, out deck) && deck._obp?._flightDeck != null))
                        return;
                    int launched = 0;
                    double height = (scout.Helicopter ? CarrierSearch.HeloAltitudeFt : CarrierSearch.AltitudeFt) * FeetToHeight;
                    for (int i = 0; i < scout.Count; i++)
                    {
                        var ltp = new LaunchTaskParameters();
                        foreach (GeoPoint p in scout.Way)
                            ltp._waypoints.Add(new GeoPosition(p.Lat, GeoPoint.Lon180(p.Lon), height));
                        if (!deck.FlightDeckLaunchUnit(scout.Type, ltp, scout.Loadout, requireExactLoadout: true))
                            break;
                        // ((Package F) A spotter's replacement: noted as such, its orbit kept for its aircraft once made.)
                        AirLaunches.Add((ltp, side, scout.Orbit != null ? AirMission.Spotter : AirMission.Search, 0, minutes));
                        if (scout.Orbit != null)
                            SpotterOrbits[ltp] = scout.Orbit;
                        launched++;
                    }
                    Plugin.Log.LogInfo(at + order.Describe() + (launched == scout.Count ? "." : $"; the game launched {launched} of them."));
                    return;
                }
                case StrikeOrder strike:
                    MakeStrike(side, picture, strike, alive, at, minutes);
                    return;
                case RaidDatumOrder raidShot:
                    RaidPart(() => FireRaidDatum(raidShot, at), "datum shot");
                    return;
                case RaidHomeOrder raidHome:
                    RaidPart(() => SendRaidHome(raidHome, at), "way home");
                    return;
                case StrikeDatumOrder datum:
                {
                    // ((Package L5) Every striker's missiles at the datum, a position engage task (the player's bearing-only attack:
                    // AttackTask's EngageTask(ammo, position, ...), as package B's datum shots; the hardpoint launches at _targetPosition with no
                    // target required), its seeker searching there; MissileAttack's own BeginAttack, should the track come good, counts the
                    // missiles already tasked (DistributeMissiles) and fires none twice. Each sent home once its missiles are away (DatumHome).)
                    if (!MadeStrikes.TryGetValue((side, datum.Number), out MadeStrike made) || made.Ammo == null || made.Strike._isFinished)
                    {
                        Plugin.Log.LogInfo(at + order.Describe() + ": the strike is gone.");
                        return;
                    }
                    // ((Allied battle AI, package 2) Its datum kept clear of the player's units as they are now (Core's
                    // rule, KeepClear.AntiShip; the air commander asked it of this look's picture already): held, it fires nothing and
                    // goes home. Never for an enemy side.
                    // (A shot at a point: the radius its missile's seeker range too (its weapon's figures,
                    // the round's own read off its aircraft: StrikeOf).))
                    if (side == AlliedKeyNow && HeldClearAntiShip(side, datum.Aim, KeepClear.AntiShipRadiusNm(made.Weapon, atPoint: true)) is KeepClear.Held clear)
                    {
                        CallBack(made.Strike);
                        Plugin.Log.LogInfo(at + $"strike {datum.Number} holds its fire at its datum: {clear.Text}: home.");
                        return;
                    }
                    Vector3 aim = Utils.longLatToLocalV3(GameGeo.Position(datum.Aim), Globals._currentCenterTile);
                    aim.y = 0;
                    int fired = 0, shooters = 0;
                    foreach (ObjectBase aircraft in made.Strike._attackAircraft.Where(a => (object)a != null && !a.IsDestroyed && a is Aircraft { _isInFlight: true }))
                    {
                        int aboard = aircraft.getAmmunitionAmountByName(made.Ammo);
                        if (aboard <= 0 || aircraft.InsertEngageTask(made.Ammo, null, aim, aboard) == null)
                            continue;
                        made.DatumShooters.Add(aircraft);
                        fired += aboard;
                        shooters++;
                    }
                    // (Its salvo's line is this one: no "run begun" line after it.)
                    foreach (SalvoOrder salvo in AirSalvos.Where(e => e.Value.Side == side && e.Value.Strike == datum.Number).Select(e => e.Key).ToList())
                    {
                        AirSalvos.Remove(salvo);
                        AirSalvoAboard.Remove(salvo);
                    }
                    // (None could fire (none in flight with its missiles, or the game took no task): home, not left
                    // stranded in its attack.)
                    if (shooters == 0)
                    {
                        CallBack(made.Strike);
                        Plugin.Log.LogInfo(at + $"strike {datum.Number} could fire none of its {made.Ammo} at its datum (no striker took the shot): home.");
                        return;
                    }
                    made.DatumAt = MissionTime;
                    Plugin.Log.LogInfo(at + $"strike {datum.Number} fires {fired} {made.Ammo} at its datum (track {datum.AgeMinutes:0} min old), {shooters} aircraft, "
                                       + $"{datum.RangeNm:0} nm from it ({datum.Reason}).");
                    return;
                }
                case StrikeAbortOrder abort:
                {
                    Plugin.Log.LogInfo(at + order.Describe() + ".");
                    if (MadeStrikes.TryGetValue((side, abort.Number), out MadeStrike made) && !made.Strike._isFinished)
                        CallBack(made.Strike);
                    return;
                }
                case EscortOrder escort:
                {
                    var those = escort.Keys.Where(AirObjects.ContainsKey).Select(k => AirObjects[k]).Where(a => (object)a != null && !a.IsDestroyed).ToList();
                    if (escort.Home)
                    {
                        Plugin.Log.LogInfo(at + order.Describe() + ".");
                        foreach (ObjectBase aircraft in those)
                            SendAirHome(aircraft);
                        return;
                    }
                    if (EscortsTold.Add((side, escort.Strike)))
                        Plugin.Log.LogInfo(at + order.Describe() + " (followed every look; not logged again).");
                    foreach (ObjectBase aircraft in those)
                    {
                        aircraft.RemoveWaypoints();
                        aircraft.setWaypointTask(new GeoPosition(escort.To.Lat, GeoPoint.Lon180(escort.To.Lon), aircraft._geoPosition._height), EscortWaypoint);
                    }
                    return;
                }
                // ((Package L4) What its CAP and interceptors leave alone: BattleSession.CapRules.)
                case CapRulesOrder rules:
                    if (CapRulesOn)
                        try { ApplyCapRules(side, rules, alive, at); } catch (Exception e) { FailCapRules(e); }
                    return;
                case InterceptOrder intercept:
                {
                    if (!AirObjects.TryGetValue(intercept.TargetKey, out ObjectBase target) && !alive.TryGetValue(intercept.TargetKey, out target))
                        return;
                    var ordered = new List<ObjectBase>();
                    foreach (string key in intercept.FighterKeys)
                    {
                        if (!AirObjects.TryGetValue(key, out ObjectBase fighter) || (object)fighter == null || fighter.IsDestroyed)
                            continue;
                        // (Already on it with its task standing, or aligning a weapon on it: left; else ordered, or again once the game dropped its
                        // engage task before it came in range: as the 0.24.3 carrier fighters.)
                        if (AttackOn(fighter, target) && (fighter._currentEngageTasks.Count > 0 || fighter.Aligning))
                            continue;
                        if (!AttackOrder(fighter, target))
                            continue;
                        AirOrdered[fighter.GetInstanceID()] = (fighter, target);
                        ordered.Add(fighter);
                    }
                    if (intercept.Fresh)
                        Plugin.Log.LogInfo(at + order.Describe() + $"{(ordered.Count == 0 ? "; none could take the order now (tried again each look)" : "")}.");
                    return;
                }
                case InterceptReleaseOrder release:
                {
                    Plugin.Log.LogInfo(at + order.Describe() + ".");
                    foreach (string key in release.FighterKeys)
                        if (AirObjects.TryGetValue(key, out ObjectBase fighter) && (object)fighter != null && !fighter.IsDestroyed
                            && AirOrdered.TryGetValue(fighter.GetInstanceID(), out var given))
                        {
                            AirOrdered.Remove(fighter.GetInstanceID());
                            if (AttackOn(fighter, given.Target))
                                fighter.CeaseFire(report: false, clearOrder: true, formationCheck: false);
                        }
                    return;
                }
                // ((Package L2) Identification and a search's shadow: their own part (a failure leaves them out, the rest of the air
                // operations on).)
                case IdentifyOrder _:
                case ShadowOrder _:
                    if (!HasFailed(IdentifyPart) && GameFacts.Has(GameFacts.BattleAiIdentify))
                        try { ApplyIdentify(order, alive, at, minutes); } catch (Exception e) { Failed(IdentifyPart, e); ReleaseIdentify(); }
                    return;
                // ((Package J) Its strikes' SEAD: held, their shots queued, home (BattleSession.Sead).)
                case SeadOrder sead:
                    ApplySead(side, sead, at, minutes);
                    return;
                // ((Package K) Its scouts' radars, its strikes' jammers: their own lever (BattleSession.Ew).)
                case ScoutRadarOrder _:
                case JamOrder _:
                    if (EwOn)
                        try { ApplyEw(side, order, at); } catch (Exception e) { Failed(EwLever, e); ReleaseEw("its electronic warfare's air orders failed"); }
                    return;
                // ((Package F) The carrier ops commander's: its own lever, BattleSession.Decks.)
                case DeckLaunchOrder _:
                case ScrambleOrder _:
                case DeckRecallOrder _:
                case ScoutEvadeOrder _:
                case ScoutReturnOrder _:
                case AlertStandDownOrder _:
                case DeckReadyOrder _:
                    if (DeckOpsOn)
                        ApplyDeck(side, order, minutes);
                    return;
                default:
                    Plugin.Log.LogInfo(at + order.Describe() + ".");
                    return;
            }
        }

        // A strike's missile: its loadout's anti-ship missile (on a field: its land-attack missile, when it flies one), the catalogue's;
        // null: none (bombs).
        private static WeaponPicture StrikeMissile(BattlePicture picture, StrikeOrder order)
        {
            LoadoutPicture loadout = picture.Decks.Where(d => order.Decks.Contains(d.Tag)).SelectMany(d => d.Aboard.Where(a => order.Types.Contains(a.Type)))
                .SelectMany(a => a.Loadouts).FirstOrDefault(l => string.Equals(l.Name, order.Loadout, StringComparison.OrdinalIgnoreCase) && (order.Field ? l.LandMissile != null : l.AntiShip != null));
            return order.Field ? (order.Missile ? loadout?.LandMissile : null) : loadout?.AntiShip;
        }

        // A strike made as a mission trigger makes one (Trigger.CreateAirStrike), at the target alone, its escorts launched beside it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void MakeStrike(string side, BattlePicture picture, StrikeOrder order, Dictionary<string, ObjectBase> alive, string at, double minutes)
        {
            List<ObjectBase> decks = order.Decks.Where(DeckObjects.ContainsKey).Select(t => DeckObjects[t]).Where(d => (object)d != null && !d.IsDestroyed).ToList();
            if (decks.Count == 0 || !alive.TryGetValue(order.TargetKey, out ObjectBase target))
            {
                Plugin.Log.LogInfo(at + order.Describe() + $"; not made: {(decks.Count == 0 ? "its decks gone" : "its target already destroyed (its side's track not yet dropped)")}.");
                return;
            }
            // ((Allied battle AI, package 2) The last guard, before the strike has a target (AirStrike._initialTargets): MayEngage.)
            if (!MayEngage(decks[0], target, $"strike {order.Number}"))
            {
                Plugin.Log.LogInfo(at + order.Describe() + "; not made: its target is not of a side hostile to its own.");
                return;
            }
            // ((Allied battle AI, package 2) A missile strike on a ship kept clear of the player's units as they are
            // now (Core's rule, KeepClear.AntiShip; the air commander asked it of this look's picture already, and calls a strike on its
            // way back when he closes: AirCommander.Settle). Never for an enemy side.
            // (The radius its missile's own (StrikeMissile: its loadout's anti-ship missile, the
            // catalogue's figures of its ammunition file; no aircraft carries it yet), a shot at a target.))
            if (order.Missile && !order.Field && side == AlliedKeyNow
                && HeldClearAntiShip(side, order.Datum, KeepClear.AntiShipRadiusNm(StrikeMissile(picture, order), atPoint: false)) is KeepClear.Held clear)
            {
                Plugin.Log.LogInfo(at + order.Describe() + $"; not made, holds its fire: {clear.Text}.");
                return;
            }
            // (The side's own track on the target, its belief: the strike flies there, the game's AirStrike.OnUpdate re-aims it as the track
            // is live.)
            GeoPosition datum = new GeoPosition(order.Datum.Lat, GeoPoint.Lon180(order.Datum.Lon), 0);
            foreach (Taskforce table in TablesOf(side))
                if (target.GetMapVehicle(table) is Vehicle track && !(track.Position.Value._latitude == 0 && track.Position.Value._longitude == 0))
                {
                    datum = track.Position.Value;
                    if (!track.IsDormant.Value)
                        break;
                }
            var strike = new AirStrike
            {
                _type = order.Missile ? AirStrike.Type.Missile : AirStrike.Type.Bomb,
                _airstrikeRadius = 0, _targetGeoPos = datum, _maxVehicles = order.Strikers, _additionalAttackAircraft = order.Strikers, _airstrikePower = 1,
                _allowPartial = true, _skipReadyUp = false, _allowLarge = true,
            };
            strike._participatingAirBases.AddRange(decks);
            strike._initialTargets.Add(target);
            strike._forceVehicles.AddRange(order.Types);
            strike._forceloadouts.Add(order.Loadout);
            decks[0]._taskforce._airStrikes.Add(strike);
            strike.init();
            // Its anti-ship missile (the loadout's, the catalogue's; its flight read off an aircraft once up: StrikeOf).
            // ((Package J) A strike on a field: its land-attack missile, when it flies one (bombs: none to count).)
            WeaponPicture missile = StrikeMissile(picture, order);
            MadeStrikes[(side, order.Number)] = new MadeStrike
            {
                Side = side, Number = order.Number, Strike = strike, Target = target, TargetKey = order.TargetKey,
                Ammo = missile?.Ammo, Nation = picture.Deck(order.Decks[0])?.Nation,
                Weapon = missile == null ? null : new WeaponPicture
                {
                    Ammo = missile.Ammo, Kind = WeaponKind.AntiShip, AtShips = !order.Field, RangeNm = missile.RangeNm, SpeedKn = missile.SpeedKn,
                    MinRangeNm = missile.MinRangeNm,
                    // ((Allied battle AI, package 2) Its seeker, for the keep-clear rule: the catalogue's,
                    // then the round's own once an aircraft carries it (StrikeOf).)
                    SeekerOnNm = missile.SeekerOnNm, SeekerNm = missile.SeekerNm,
                },
            };
            int escorts = 0;
            double height = CarrierSearch.AltitudeFt * FeetToHeight;
            foreach (EscortLaunch escort in order.Escorts)
            {
                if (!DeckObjects.TryGetValue(escort.DeckTag, out ObjectBase deck))
                    continue;
                for (int i = 0; i < escort.Count; i++)
                {
                    var ltp = new LaunchTaskParameters();
                    ltp._waypoints.Add(new GeoPosition(escort.HoldAt.Lat, GeoPoint.Lon180(escort.HoldAt.Lon), height));
                    if (!deck.FlightDeckLaunchUnit(escort.Type, ltp, escort.Loadout, requireExactLoadout: true))
                        break;
                    AirLaunches.Add((ltp, side, AirMission.Escort, order.Number, minutes));
                    escorts++;
                }
            }
            // ((Package J) Its anti-radiation shooters, launched as its escorts are (BattleSession.Sead).)
            int sead = order.Sead.Count > 0 ? LaunchSead(side, order, height, minutes) : 0;
            // ((Package K) Its stand-off jammers, launched as its escorts are, the strike held on deck for them (BattleSession.Ew).)
            int jammers = 0;
            if (order.Jammers.Count > 0 && EwOn)
                try { jammers = LaunchJammers(side, order, strike, height, minutes); } catch (Exception e) { Failed(EwLever, e); ReleaseEw("launching a strike's jammers failed"); }
            foreach (ObjectBase deck in decks)
                if (deck._ai != null)
                {
                    deck._ai._airstrikeAllowedTime = GameTime.missionElapsedTime + GameStrikesHeldSeconds;
                    StoppedDecks.Add(deck);
                }
            Plugin.Log.LogInfo(at + order.Describe() + (order.Escorts.Count > 0 ? $"; {escorts} of its {order.Escorts.Sum(e => e.Count)} escort(s) launched" : "")
                               + (order.Sead.Count > 0 ? $"; {sead} of its {order.Sead.Sum(s => s.Count)} SEAD aircraft launched" : "")
                               + (order.Jammers.Count > 0 ? $"; {jammers} of its {order.Jammers.Sum(j => j.Count)} jammer(s) launched" : "") + ".");
        }

        // An aircraft of the commander's sent home: the game's return to base to its home deck, once. (Noted
        // whatever comes of it (AirSentHome), so that it is never tried, nor told, again: one whose home deck is gone (sunk, its deck out)
        // can't be sent, is told once, and comes down at its own bingo as any (its unlimited fuel taken off by the sweep). True: sent now.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool SendAirHome(ObjectBase aircraft)
        {
            if (!AirSentHome.Add(aircraft.GetInstanceID()))
                return false;
            if ((object)aircraft._homeBase == null || aircraft._homeBase.IsDestroyed)
            {
                // ((Package F) Noted homeless, not going home: the carrier ops still count it where it flies.)
                AirHomeless.Add(aircraft.GetInstanceID());
                Plugin.Log.LogInfo($"{Ai(aircraft)}air: {NameOf(aircraft)} has no home deck left to be sent to; it flies on until its own bingo (not told again).");
                return false;
            }
            aircraft.setOrder(Order.Type.ReturnToBase, aircraft._homeBase, displayOrderText: false);
            return true;
        }

        // (The Watcher, every half second) Its strikes aimed at the side's own track, its searches home once their way is flown, the salvos
        // timed on its strikes re-timed to them; (and the closed strikes swept (SweepStrikes: in its own try,
        // after the air is given back too, so that no aircraft of a strike called back is left circling).
        private static void AirLook()
        {
            // ((Allied battle AI, package 2) The allied commander's own launches swept home after its release, as the
            // enemy's after theirs below: BattleSession.Sides, AlliesHomeLook (its own try; nothing while the allied side is commanded).)
            if (_alliesReleased)
                AlliesHomeLook();
            if (_startTime < 0 || _commanded == null || !_airOpsWritten)
                return;
            // (What goes on after the air is given back too, for what the commander launched: the sweep, its
            // strikes kept on the side's track (AimMadeStrikes), its escorts and searches still on a deck then sent home once up
            // (HomeAfterRelease, for PendingLaunchMinutes).)
            if (!_sweepFailed && (ClosedStrikes.Count > 0 || MadeStrikes.Count > 0 || AirTasked.Count > 0 || AirLaunches.Count > 0) && GameFacts.Has(GameFacts.BattleAiAir))
                try
                {
                    SweepStrikes();
                    AimMadeStrikes();
                    if (!AirOpsOn)
                        HomeAfterRelease();
                }
                catch (Exception e)
                {
                    _sweepFailed = true;
                    Failed("sweeping the strikes called back (their late launches), aiming its strikes, its aircraft home after the release", e);
                }
            // ((Package L4) Its CAP in pairs: BattleSession.CapRules.)
            // (And while a CeaseFire waits for an evasion's end: CapCeaseLater drained whenever it holds any.)
            if (CapRulesOn && (CapPoliced.Count > 0 || CapWingmen.Count > 0 || CapCeaseLater.Count > 0))
                try { PairCaps(); } catch (Exception e) { FailCapRules(e); }
            if (!AirOpsOn || MadeStrikes.Count == 0 && AirTasked.Count == 0)
                return;
            try
            {
                WatchAir();
            }
            catch (Exception e)
            {
                Failed(AirOpsLever, e);
                ReleaseAirOps("its air operations failed");
            }
        }

        // The position the side's own tables hold of `target` (null: none): its belief, where its strike flies.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static GeoPosition? TablePosition(string side, ObjectBase target)
        {
            GeoPosition? found = null;
            foreach (Taskforce table in TablesOf(side))
                if (target.GetMapVehicle(table) is Vehicle track && !(track.Position.Value._latitude == 0 && track.Position.Value._longitude == 0))
                {
                    found = track.Position.Value;
                    if (!track.IsDormant.Value)
                        break;
                }
            return found;
        }

        // ((Patches/StrikeAimPatch, a Postfix on AirStrikeStates.Transition.onEnter) One of the commander's
        // strikes beginning its transit: the game has just taken its target's TRUE position (Transition.onEnter: _targetGeoPos =
        // _initialTargets[0]._geoPosition); put back to the side's own track at once, before MissileAttack or BombingRun can set its attack
        // waypoint from it (a strike starting its transit already inside its attack range goes on in the same update), its heading with it.
        // Not one of the commander's: left as it is.)
        // (`before`: its aim as onEnter found it (the Prefix's), the side's own last one: kept when its tables hold
        // no position of the target now, never the truth onEnter took. Its strikes after the air is given back too (MadeStrikes stays). Its
        // self-jamming strikers, which onEnter has just ordered to jam at the true position (Order.Type.Jam), ordered again at the aim.)
        public static void AimStrike(AirStrike strike, ref float heading, GeoPosition before)
        {
            if (strike == null || !_airOpsWritten)
                return;
            MadeStrike made = MadeStrikes.Values.FirstOrDefault(m => m.Strike == strike);
            if (made == null)
                return;
            GeoPosition aim = ((object)made.Target != null ? TablePosition(made.Side, made.Target) : null) ?? before;
            strike._targetGeoPos = aim;
            if (strike._participatingAirBases.FirstOrDefault(b => (object)b != null && !b.IsDestroyed) is ObjectBase deck)
                heading = deck._geoPosition.HeadingToPosition(aim);
            foreach (ObjectBase jammer in strike._attackAircraft.Where(a => (object)a != null && !a.IsDestroyed && a._currentLoadoutCapabilities._hasJammer))
            {
                // ((Allied battle AI, package 2) An allied striker's jammer gets no jam order whose cone holds one of
                // the player's units (JamHeldClear, BattleSession.Ew: the game jams all in the cone but the jammer's own taskforce); the one
                // onEnter has just given it is taken off. An enemy's as before.
                // (Its order kept, held or not (NoteStrikeJam: BattleSession.Ew's AlliedJams): asked again
                // every half second on its way, at its strike's aim as it is then.))
                GeoPoint at = GameGeo.FromGame(aim._latitude, aim._longitude);
                bool held = JamHeldClear(jammer, at);
                NoteStrikeJam(jammer, strike, at, held);
                if (held)
                {
                    jammer.setOrder(Order.Type.None, (ObjectBase)null, displayOrderText: false);
                    continue;
                }
                jammer.setOrder(Order.Type.Jam, aim, displayOrderText: false);
            }
        }

        // (Its strikes, every half second, aimed at the side's own track, live or not (after the air is
        // given back too): the game's own AirStrike.OnUpdate re-aims only at a live track whose position is known within 20 nm (4 sigma),
        // which leaves a loose live track (ESM bearings, a datalinked one) at the true position Transition.onEnter took; with a tight live
        // track it sets the same position as this. No position on its tables: its aim kept.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AimMadeStrikes()
        {
            foreach (MadeStrike made in MadeStrikes.Values.Where(m => !m.Strike._isFinished && (object)m.Target != null && !m.Target.IsDestroyed))
                if (TablePosition(made.Side, made.Target) is GeoPosition believed)
                    made.Strike._targetGeoPos = believed;
        }

        // (After the air is given back, for PendingLaunchMinutes: its escorts and searches that were still on a
        // deck then (taxiing, launching: found on the decks' tasks as at a look) sent home once in the air, each once.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HomeAfterRelease()
        {
            double minutes = (MissionTime - _startTime) / 60.0;
            if (minutes - _releasedAt > PendingLaunchMinutes)
                return;
            if (AirLaunches.Count > 0)
                foreach (ObjectBase deck in DeckObjects.Values.Where(d => (object)d != null && !d.IsDestroyed && d._obp?._flightDeck != null))
                    foreach (FlightDeckTask task in deck._obp._flightDeck.FlightDeckTasks.Concat(deck._obp._flightDeck._flightDeckTasksToAdd).ToList())
                    {
                        int at = task?._ltp == null || task.Vehicle == null ? -1 : AirLaunches.FindIndex(l => l.Ltp == task._ltp);
                        if (at < 0)
                            continue;
                        AirTasked[task.Vehicle.GetInstanceID()] = (AirLaunches[at].Side, AirLaunches[at].Mission, AirLaunches[at].Strike);
                        AirLaunches.RemoveAt(at);
                    }
            foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                if (aircraft != null && !aircraft.IsDestroyed && aircraft is Aircraft { _isInFlight: true } && !AirSentHome.Contains(aircraft.GetInstanceID())
                    && AirTasked.TryGetValue(aircraft.GetInstanceID(), out var t) && SentHomeOnRelease(t.Mission)
                    && SendAirHome(aircraft))
                    Plugin.Log.LogInfo($"{Ai(aircraft)}{minutes:0.0} min: air: {NameOf(aircraft)}, launched as the air was given back to the game, sent home.");
        }

        // ((Package J) What the release sends home of the commander's own launches: escorts, searches, spotters and SEAD shooters.)
        private static bool SentHomeOnRelease(AirMission mission) =>
            mission == AirMission.Escort || mission == AirMission.Search || mission == AirMission.Spotter || mission == AirMission.Sead || mission == AirMission.Jammer;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchAir()
        {
            double minutes = (MissionTime - _startTime) / 60.0;
            // ((Package J) Its SEAD's shots due now.)
            if (SeadShots.Count > 0)
                FireSeadShots(minutes);
            // ((Package L5) Its SEAD shots given watched: none flown in at the radar past its hold.)
            if (SeadEngaged.Count > 0)
                GuardSeadShots(minutes);
            // ((Package L5) A strike's datum shooters home once their missiles are away; the strike retreating once all are.)
            // (DatumSeconds at most: then those still holding their shot cease fire and go home too.)
            foreach (MadeStrike made in MadeStrikes.Values.Where(m => m.DatumShooters.Count > 0))
            {
                bool late = MissionTime - made.DatumAt >= DatumSeconds;
                int left = 0;
                foreach (ObjectBase aircraft in made.DatumShooters.ToList())
                    if ((object)aircraft == null || aircraft.IsDestroyed || late || aircraft._currentEngageTasks.Count == 0 && !aircraft.Aligning)
                    {
                        made.DatumShooters.Remove(aircraft);
                        if ((object)aircraft == null || aircraft.IsDestroyed)
                            continue;
                        if (aircraft._currentEngageTasks.Count > 0 || aircraft.Aligning)
                        {
                            left++;
                            aircraft.CeaseFire(report: false, clearOrder: true, formationCheck: false);
                        }
                        SendAirHome(aircraft);
                    }
                if (made.DatumShooters.Count == 0 && !made.Strike._isFinished)
                {
                    CallBack(made.Strike);
                    Plugin.Log.LogInfo($"{Ai(made.Side)}{minutes:0} min: air: strike {made.Number}'s missiles away at its datum: home"
                                       + (left > 0 ? $" ({left} aircraft still holding theirs after {DatumSeconds / 60:0} min called off)." : "."));
                }
            }
            // (Its searches with their way flown: home, once; found among all the aircraft, of every side's, launched since a look or not.)
            foreach (ObjectBase scout in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                if (scout != null && !scout.IsDestroyed && scout is Aircraft { _isInFlight: true } && AirTasked.TryGetValue(scout.GetInstanceID(), out var tasked)
                    && (tasked.Mission == AirMission.Search || tasked.Mission == AirMission.Spotter) && !AirSentHome.Contains(scout.GetInstanceID())
                    // ((Package F) Not one backing off from fighters: its way is the point away until it goes back, ScoutReturnOrder.)
                    && !FleeingWays.ContainsKey(scout)
                    && scout.GetNumberOfWaypoints() == 0 && scout.CurrentOrder.Value?.OrderType != Order.Type.ReturnToBase && SendAirHome(scout))
                    Plugin.Log.LogInfo($"{Ai(tasked.Side)}{minutes:0.0} min: air: {NameOf(scout)} has flown its search: home.");
            // (Salvos timed on a strike: their arrival its own, re-reckoned until its run begins.)
            foreach (var (order, (side, number)) in AirSalvos.ToList())
            {
                StrikePicture strike = MadeStrikes.TryGetValue((side, number), out MadeStrike made) && made.Weapon != null ? StrikeOf(made, CampaignSession.Sim.Catalog, minutes) : null;
                if (strike == null || strike.Phase != StrikePhase.Transit || strike.Leader == null)
                {
                    AirSalvos.Remove(order);
                    // ((Package L5; the fifth test's report: "0 missiles fired in their shots", an air strike's never counted) Its run begun
                    // (the game's MissileAttack: every missile aboard at the target), or never.)
                    if (AirSalvoAboard.TryGetValue(order, out var last))
                    {
                        AirSalvoAboard.Remove(order);
                        string who = $"strike {number}";
                        Plugin.Log.LogInfo(strike?.Phase == StrikePhase.Attacking
                            ? $"{Ai(side)}{minutes:0} min: salvo {order.Number} on {order.TargetName}: {who} fires {last.Missiles} {made?.Ammo}, its run begun {last.Nm:0} nm from its aim (the game's MissileAttack)."
                            : $"{Ai(side)}{minutes:0} min: salvo {order.Number} on {order.TargetName}: {who}'s run never begun ({(strike == null ? "gone" : strike.Phase.ToString().ToLowerInvariant())}, its last look {last.Nm:0} nm from its aim): no missile of it fired.");
                    }
                    continue;
                }
                double nm = GeoPoint.DistanceNm(strike.Leader.Value, order.Aim);
                AirSalvoAboard[order] = (strike.Missiles, nm);
                // ((Package L6) Along its route, AirCommander.ToLaunch.)
                double arrival = minutes + (AirCommander.EtaSeconds(strike, order.Aim) + 2 + SalvoPlanner.Flight(made.Weapon, strike.LaunchNm)) / 60;
                if (Math.Abs(arrival - order.ArrivalMinutes) < 0.1)
                    continue;
                order.ArrivalMinutes = arrival;
                if (Commanders.TryGetValue(side, out CommanderMemory memory) && memory.Salvos.TryGetValue(order.TargetKey, out TargetSalvo salvo) && salvo.Phase == SalvoPhase.Committed)
                    salvo.ArrivalMinutes = arrival;
            }
        }

        // (Package B's PlanSalvos) A salvo's shot from one of the commander's strikes: nothing to give (its strike fires on its own when it
        // gets to its launch point: the game's MissileAttack), the salvo's arrival its own from here (WatchAir).
        private static void AirShot(string side, SalvoOrder salvo, SalvoShot shot, CommanderMemory memory, double minutes)
        {
            memory.Launched(salvo.TargetKey, shot.ShooterTag, fired: true);
            if (int.TryParse(shot.ShooterTag.Substring(shot.ShooterTag.IndexOf(':') + 1), out int number))
                AirSalvos[salvo] = (side, number);
            Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: salvo {salvo.Number} on {salvo.TargetName}: {shot.ShooterName}'s {shot.Rounds} {shot.Ammo} set its arrival "
                               + $"({salvo.ArrivalMinutes:0.0} min, re-reckoned as it flies); the others are timed to it.");
        }

        // The air given back to the game: its own strikes and threat bearing again, the commander's intercepts called off, its escorts and
        // searches home (those still on a deck not launched). Its strikes under way are the game's AirStrike's to finish (those it had closed
        // still swept: AirLook). Once; logged.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseAirOps(string why)
        {
            if (!_airOps)
                return;
            HandedBack(HandBackAirPart, why);
            // ((Package F) Its decks first: the game's own deck logic again, the carrier ops' launches on deck aborted, its scouts back
            // (not told apart: BattleSession.AiNotices).)
            Quietly(HandBackAirPart, () => ReleaseDecks(why));
            // ((Package K) Its strikes' holds let go, its jammers off, the game's own jammer AI back, its scouts' radars as they were.)
            ReleaseAirEw();
            // ((Package L2) The contacts its fighters and searches were given to identify let go.)
            Quietly(HandBackAirPart, ReleaseIdentify);
            _airOps = false;
            _releasedAt = _startTime < 0 ? 0 : (MissionTime - _startTime) / 60.0;
            try
            {
                // ((Allied battle AI, package 2) An allied deck's own strikes stay held off (GameStrikesHeldSeconds,
                // as while the commander runs it): the game's AirStrike fires its run through engage tasks of its own (the game's code, 0.9.3,
                // its MissileAttack air strike state), which no keep-clear rule sees. The enemy's decks: let go as before.)
                foreach (ObjectBase deck in StoppedDecks.Where(d => (object)d != null && !d.IsDestroyed && d._ai != null))
                    deck._ai._airstrikeAllowedTime = GameTime.missionElapsedTime + (Allies(deck) ? GameStrikesHeldSeconds : GameStrikeCheckSeconds);
                foreach (ObjectBase deck in CapDecks.Where(d => (object)d != null && !d.IsDestroyed && d._obp?._flightDeck != null))
                    deck._obp._flightDeck._recalculateThreatBearing = true;
                // ((Package L4) Its CAP's wingmen too; its CAP rules off with it.)
                foreach (var (fighter, target) in AirOrdered.Values)
                    if ((object)fighter != null && !fighter.IsDestroyed && AttackOn(fighter, target))
                        fighter.CeaseFire(report: false, clearOrder: true, formationCheck: false);
                // (Never a CeaseFire on one evading a missile: Evading.)
                foreach (var (fighter, target, _) in CapWingmen.Values)
                    if ((object)fighter != null && !fighter.IsDestroyed && AttackOn(fighter, target) && !Evading(fighter))
                        fighter.CeaseFire(report: false, clearOrder: true, formationCheck: false);
                ResetCapRules();
                // (Its escorts and searches still waiting on a deck: their launches aborted; those found on a
                // deck's tasks since the last look noted; then every one of them in the air, of every side, launched since a look or not, home.)
                foreach (ObjectBase deck in DeckObjects.Values.Where(d => (object)d != null && !d.IsDestroyed && d._obp?._flightDeck != null))
                {
                    FlightDeck flightDeck = deck._obp._flightDeck;
                    foreach (FlightDeckTask task in flightDeck.FlightDeckTasks.Concat(flightDeck._flightDeckTasksToAdd).ToList())
                    {
                        int at = task?._ltp == null ? -1 : AirLaunches.FindIndex(l => l.Ltp == task._ltp);
                        if (at < 0)
                            continue;
                        if (task is PendingLaunchTask pending && flightDeck.FlightDeckTasks.Contains(task))
                        {
                            flightDeck.abortLaunchTask(pending._uid);
                            AirLaunches.RemoveAt(at);
                        }
                        else if (task.Vehicle != null)
                        {
                            AirTasked[task.Vehicle.GetInstanceID()] = (AirLaunches[at].Side, AirLaunches[at].Mission, AirLaunches[at].Strike);
                            AirLaunches.RemoveAt(at);
                        }
                    }
                }
                foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                    if (aircraft != null && !aircraft.IsDestroyed && aircraft is Aircraft { _isInFlight: true } && AirTasked.TryGetValue(aircraft.GetInstanceID(), out var t)
                        && SentHomeOnRelease(t.Mission))
                        SendAirHome(aircraft);
            }
            catch (Exception e)
            {
                Failed("giving the air back to the game", e);
            }
            AirSalvos.Clear();
            // ((Package J) No SEAD shot after the release: its shooters are on their way home.)
            SeadShots.Clear();
            // ((Package L5) Nor its shots' watch, nor an air station still due.)
            SeadEngaged.Clear();
            StationsDue.Clear();
            Plugin.Log.LogWarning($"Battle AI: {why}; the air is the game's own from here (its strikes, threat bearing and CAP; the carrier searches and fighters of 0.24.3).");
        }
    }
}

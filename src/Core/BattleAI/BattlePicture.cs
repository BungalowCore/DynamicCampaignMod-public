using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package A: the game's default behaviour is limited and relies on a pre-scripted scenario) What ONE computer side knows of a played battle at one
    // look of its commander (BattleCommander.Plan), built by BattlePictures.Of from the plan and what the Game layer reads (its own units
    // as they are, the other side's only as its own plotting table holds them: the standing rule, the commander knows only what
    // its own side has detected). Plain data: the commander and the tests read nothing else.
    internal sealed class BattlePicture
    {
        public string SideId;
        // The battle's clock: game minutes since it started (time compression counted, as the game's mission time).
        public double Minutes;
        // Its surface groups in the battle, by group id order (the plan's GroupId: the task force's campaign id).
        public readonly List<GroupPicture> Groups = new List<GroupPicture>();
        // What its plotting table holds of the other side's ships, submarines and aircraft (campaign units), live or gone stale.
        public readonly List<ContactPicture> Contacts = new List<ContactPicture>();
        // What a surface contact it has classified but not identified is taken for (BattlePictures.Unknown: the median class of the
        // other side's catalogue, as the player's own auto-resolve estimate takes one; the doctrine's UnknownFactor on top).
        public ContactEstimate UnknownSurface = new ContactEstimate();
        // (Package B) Its submarines in the battle (BattleUnitKind.Submarine), afloat: those with anti-ship missiles (an SSGN: a Charlie,
        // an Echo II, an Oscar) join its salvos (SalvoPlanner); they sail as before (their manoeuvre is package D's) and are in no group.
        public readonly List<UnitPicture> Submarines = new List<UnitPicture>();
        // (Package C, the air operations commander: AirCommander; AirPicture) Its decks in the battle (its carriers and airfields), its
        // aircraft in the air, its strikes under way, and the other side's aircraft its own table holds that aren't campaign units (a
        // carrier's wing launched in the battle: kept apart from Contacts, which packages A and B weigh, so that they are unchanged).
        // Night: too dark for visual-only sensors (the game's SensorUtils.IsTooDarkForVisualOnlySensors, which its own CAP goes by).
        // Believed: where its side believed the other was as the battle began (the start search's datum, Battles.AddCarrierSearches;
        // else the engagement's point): a search's last resort when it has never held a track.
        public readonly List<DeckPicture> Decks = new List<DeckPicture>();
        public readonly List<AircraftPicture> Aircraft = new List<AircraftPicture>();
        public readonly List<StrikePicture> Strikes = new List<StrikePicture>();
        // ((Reports #9 and #22) The side's campaign raids in the air: RaidWatch.)
        public readonly List<RaidPicture> Raids = new List<RaidPicture>();
        public readonly List<ContactPicture> AirTracks = new List<ContactPicture>();
        // ((Package E, the US Navy's CAP split with no threat known) Where the other side's bases are (the campaign's map: no cheating).
        public readonly List<GeoPoint> EnemyBases = new List<GeoPoint>();
        // ((Package L2) Its campaign intelligence on the other side's groups in or near the battle's area as stale datums (IntelDatum: never
        // a live track, nor in Contacts, which its groups and salvos weigh), none a group its table holds a track of in the battle.)
        public readonly List<IntelDatum> Datums = new List<IntelDatum>();
        // (Allied battle AI, package 2) The units of its own campaign side that another commander leads in
        // this battle (for the allied side's commander: the player's own groups and submarines), as read (BattlePictures.Of's `friends`):
        // where they are and how strong. Never its own to order and never a contact: its odds count the surface groups of them in reach
        // on its side (BattleOdds.Ours), and a group it escorts or covers may be one of them (GroupPicture.GuardAt). Empty for an enemy
        // side, and when none was read.
        public readonly List<FriendPicture> Friends = new List<FriendPicture>();
        public bool Night;
        public GeoPoint? Believed;
        // (Its searches ordered and still on a deck (readying, launching): they count as up, no second sortie meanwhile.)
        public int PendingSearches;
        // (Package D, submarines and ASW: SubCommander, AswCommander) Torpedo datums: where its table first held a torpedo of the other side
        // with none of the other side's ships or aircraft it holds within a few miles (a submarine's launch: Kind Submarine, aged from then);
        // its decks with ASW helicopters or patrol aircraft aboard (every ship with a flight deck, and its fields: helicopters from a
        // destroyer too, which the air commander's Decks don't hold); its ASW aircraft up (those its hunts launched, and the air commander's
        // searches it may pull into one); its hunts' launches ordered and not yet found in the air.
        public readonly List<ContactPicture> SubDatums = new List<ContactPicture>();
        public readonly List<DeckPicture> AswDecks = new List<DeckPicture>();
        public readonly List<AswAircraftPicture> AswAir = new List<AswAircraftPicture>();
        public readonly List<(int Hunt, bool Helo)> AswPending = new List<(int, bool)>();
        // ((Package F) The decks' holds (DeckPicture.Holds) already taken off AswDecks (DeckCommander.ApplyHolds: once).)
        public bool HoldsApplied;
        // ((Package F) The carrier ops commander runs for this side (its lever and the game's deck logic stopped on its Planned decks): its
        // decks' plans and its scouts' survival (DeckCommander, from AirCommander.Plan).)
        public bool DeckOps;
        // ((Package F) The aircraft readied for the strikes given back to the decks' counts for them (once a look).)
        public bool StrikesReadied;
        // ((Package H) The water round the battle, metres deep (the keel watch's: the game's terrain, its seabed, the campaign's heightmap);
        // null: not read, every point taken for deep water. A rendezvous, a screen's post, a feint's point and an escort's station are
        // only on deep water (NavGrid.OpenWaterDepthM).)
        public Func<GeoPoint, double> Water;
        // ((Package I) Its ships sent home damaged and their escorts (Detachments.Exclude: out of their groups' Units, no order of their
        // group's reaching them), as read.
        public readonly List<UnitPicture> Detached = new List<UnitPicture>();
        // ((Package J) The other side's airfields in the battle (a port's own field beside it too: BattleFields.FieldOf) as its side knows
        // them: known places (the campaign's map), what is on them only as its campaign intel last saw it (SideIntel.Bases) and its own
        // table shows over them; its table's tracks on the other side's land units (a base's SAM sites, batteries: never in Contacts, which
        // packages A and B weigh); the battle's weather (fair by day when not read).)
        public readonly List<BasePicture> Bases = new List<BasePicture>();
        public readonly List<ContactPicture> LandTracks = new List<ContactPicture>();
        // ((Package L4) Its own aircraft shot down (destroyed, not landed nor despawned), by key: CapEngagement.NoteLosses.)
        public readonly HashSet<string> AirLost = new HashSet<string>();
        public WeatherPicture Weather = new WeatherPicture();
        // ((Package K) The jamming strobes its own ships and aircraft took in the last minutes (the game's ObjectBase._jamBearings: the
        // bearing of a jammer jamming it, which its ESM or search radar shows; never where the jammer is), and the bearing-only tracks
        // its commanders build from them (ElectronicWarfare.Tracks: null until built at this look).)
        public readonly List<JamStrobe> Strobes = new List<JamStrobe>();
        public List<JamTrack> JamTracks;
        // ((Package K) Its electronic warfare's levers on (the Game layer's: off, its commanders plan none of it, as before package K).)
        public bool EwOps = true;
        // ((Allied battle AI, package 3) The player's requests put on this picture (AllyRequests.Apply: once a look).)
        public bool RequestsApplied;

        // (Allied battle AI, package 2) SideId is the key of who commands (Sim/BattleSides.KeyOf): an enemy side's id, or the allied key.
        // Who its contacts are in the words of a decision's reason, which the log tells from the player's seat: "us" to an enemy
        // commander, as ever; "the enemy" to the allied one.
        public string TheOthers => BattleSides.IsAlliedKey(SideId) ? "the enemy" : "us";

        public bool Deep(GeoPoint p) => Water == null || Water(p) >= NavGrid.OpenWaterDepthM - 1e-9;

        public GroupPicture Group(int id) => Groups.FirstOrDefault(g => g.Id == id);
    }

    // (Package A) A stand-in's strength and reach (BattlePicture.UnknownSurface).
    internal sealed class ContactEstimate
    {
        public AutoResolve.Rating Rating = new AutoResolve.Rating(3, 4, 3, 0);
        public double ReachNm = 60;
        // ((Package C) Its SAMs' reach (a medium SAM's 25 nm when not read).)
        public double AawReachNm = 25;
        public string UnitIni;
        // ((Package I) What the stand-in is worth to the other side, campaign points (CampaignValue.Points of its class; 0: not known).)
        public double Value;
    }

    // What a ship is to the commander that targets it (Doctrine.Priority): a carrier (fixed-wing aircraft aboard, or the game's Carrier
    // role), an amphibious ship (the game's Landing role, or one the campaign lifts troops with), a merchant, any other warship; Unknown:
    // not identified.
    internal enum ContactRole
    {
        Unknown,
        Carrier,
        Amphibious,
        Combatant,
        Merchant,
    }

    // What a contact is as its plotting table shows its symbol: on the surface, under it, in the air.
    internal enum TrackKind
    {
        Surface,
        Submarine,
        Air,
        // ((Package J) Ashore: a field, a base's SAM site or battery (BattlePicture.Bases, LandTracks; never in Contacts).)
        Land,
    }

    // ((Package J, strikes on the other side's bases) One of the other side's airfields in the battle, as its side knows it: Track (a
    // contact at its known place, live: fields are known places, the mission's SpottedBy), its base, whether it is a port's own field;
    // AircraftSeen: the aircraft its campaign intel last saw on it (BaseSighting.Aircraft; -1: never looked), SeenHoursAgo then; AirOver
    // and StrikersOver: the other side's aircraft (and of those the strike aircraft) its own table holds identified and live within
    // FieldStrikes.OverNm of it; Sams: its own table's tracks on land SAM sites near it (within FieldStrikes.SamNm), their reach the
    // catalogue's.)
    internal sealed class BasePicture
    {
        public ContactPicture Track;
        public string BaseId, Name;
        public bool Port;
        public int AircraftSeen = -1;
        public double SeenHoursAgo;
        public int AirOver, StrikersOver;
        // (Held with aircraft over it earlier in this battle (AirMemory.FieldsInUse): known in use.)
        public bool UsedInBattle;
        public readonly List<ContactPicture> Sams = new List<ContactPicture>();

        public string Key => Track.Key;
        public GeoPoint Position => Track.Position;
    }

    // What a weapon is for, to the commander: an anti-ship missile, a gun, a ship's torpedo, a SAM, an anti-submarine weapon.
    internal enum WeaponKind
    {
        AntiShip,
        Gun,
        Torpedo,
        AntiAir,
        AntiSubmarine,
    }

    // One of its weapons (by ammunition): what it is, how far it reaches, how many rounds are left of how many it came in with. AntiShip
    // reach counts any weapon that can be fired at a ship (WeaponSpec.Asuw: a SAM's secondary anti-ship mode too), not a land-attack one.
    internal sealed class WeaponPicture
    {
        public string Ammo;
        public WeaponKind Kind;
        public bool AtShips;
        public double RangeNm;
        public int Rounds, Full;
        // (Package B, the salvo's timing: SalvoPlanner) How fast it flies (knots: its ammunition's [Guidance] MaxVelocity, the game's
        // AmmunitionParameters._maxVelocityInKnots; 0: the game's default) and the nearest it can be fired from (MinLaunchRange); its
        // launchers as the Game layer reads them (BattleSession.Salvo, LauncherRead): how many hold it, how many rounds are loaded in them
        // (-1: not known, all of them), the seconds between two rounds from one launcher and to reload one, and from an engage task given
        // to its first round leaving. Not read: one launcher, a round every DefaultCycleSeconds, the first after DefaultDelaySeconds.
        public double SpeedKn, MinRangeNm;
        public int Launchers = 1, Loaded = -1;
        public double CycleSeconds = DefaultCycleSeconds, ReloadSeconds, DelaySeconds = DefaultDelaySeconds;
        // (Package B) Its flight profile as the game flies it (Missile's flight waypoints, built from the target
        // outward): within TerminalNm ([Guidance] TerminalApproachDist; 0 with TerminalLoft) at TerminalSpeedKn (TerminalVelocity), then
        // at SpeedKn (MaxVelocity) through its final flight phase and sea-skimming legs, and beyond LoftBeyondNm (the farthest of
        // TerminalApproachDist, FinalFlightPhaseDistToTarget and SeaSkimmingStartDistToTarget) lofted at LoftSpeedKn (MaxLoftVelocity), when
        // it has a loft (MaxLoftAlt). 0: not read (TerminalSpeedKn: SpeedKn; LoftSpeedKn: no loft). An SS-N-19 lofts at 1,525 kn out
        // beyond 100 nm, then skims at 1,100 kn.
        public double TerminalSpeedKn, TerminalNm, LoftSpeedKn, LoftBeyondNm;
        // (Allied battle AI, package 2) Its seeker, for the keep-clear rule (KeepClear.AntiShipRadiusNm): how
        // far from its aim it switches its seeker on (the game's raw [Guidance] TerminalApproachDist: WeaponSpec.SeekerOnNm, not zeroed
        // for a lofting round as TerminalNm is: a lofting round's seeker switches on there all the same) and how far the seeker sees
        // (WeaponSpec.SeekerNm). -1: not read: the rule then holds.
        public double SeekerOnNm = -1, SeekerNm = -1;
        // The parts of DelaySeconds that change with time: the reload left before its first launcher is
        // ready (it runs down from the look it was read at) and a submarine's rise to the round's launch depth (read again from its depth
        // when the shot is re-timed). DelaySeconds = its fixed delay + the longer of the two.
        public double ReloadWaitSeconds, RiseSeconds;

        public const double DefaultCycleSeconds = 5, DefaultDelaySeconds = 10;
    }

    // One of its ships as it is now.
    internal sealed class UnitPicture
    {
        public string Tag, UnitIni, Name;
        public GeoPoint Position;
        public double CourseDeg, SpeedKn, MaxSpeedKn;
        // What it has taken in all (0-1), the campaign's damage it came in with and the battle's since; and of that what it has taken
        // in this battle (what sends a group home: not the damage it came in with, which its campaign task already weighed).
        public double Damage, BattleDamage;
        // Its auto-resolve rating (AutoResolve.RatingOf; (0.26, own ratings) the mod's own AAW/ASuW/ASW of its loadout, each weapon's term
        // while it has a round of it left, a carrier's air wing in the sum), and how much of it still works for the damage taken in this battle (1: none).
        public AutoResolve.Rating Rating;
        public double Working = 1;
        public ContactRole Role;
        public readonly List<WeaponPicture> Weapons = new List<WeaponPicture>();
        // How far its aircraft strike ships (0: none aboard able to): a carrier's air wing (BattlePictures.AirStrikeNm).
        public double AirStrikeNm;
        // Weapons of the other side its side sees on their way to it now (the game's own ObjectBase.HasObservedIdentifiedInboundWeapon:
        // one its own table holds, identified, hostile; 1 or 0).
        public int Inbound;
        // ((Allied battle AI, package 2: self-defence allowed) An allied unit's attackers: the contacts (keys)
        // that launched a hostile anti-ship missile at it now or within KeepClear.SelfDefenceMinutes, each on its side's table (the
        // Game layer's read, BattleSession.SelfDefenceAttackers). Null: none, and always for an enemy side's units and for friends.
        public List<string> AttackedBy;
        // ((Package E) Where the nearest missile coming at it is, as its side's table holds it (the defensive helm, its bearing taken from the
        // group's leader; null: none, or not read); a small missile boat by the catalogue's type (BattlePictures.IsSmallCraft: the
        // missile-boat dash).)
        public GeoPoint? InboundAt;
        public bool SmallCraft;
        // ((Package K) An offensive jammer aboard and working (the game's ECM of Offensive or Universal type: what JamTask jams with; a
        // ship's defensive ECM the game switches on itself against a missile homing on it).)
        public bool Jammer;
        // (Package B) Its nation (its doctrine's, Doctrine.Of); whether it may fire its anti-ship missiles now (a submarine: the game's own
        // AI.SafeToFireCruiseMissile, not while hunted, a torpedo on it or a threat within 15 nm). (A submarine's rise to its missiles'
        // launch depth, which the game's launcher orders as it takes the task, is in its weapon's DelaySeconds: BattleSession.Salvo.)
        public string Nation;
        public bool MayFire = true;
        // ((Package L6) Why it may not (the part of the game's test that failed), for the log; null: not read.)
        public string MayFireWhy;
        // (Package D) A submarine: its battery's share left (null: no battery to run down, a nuclear boat), its depth and the water under
        // it (metres; 0: not read), the other side's units its own table holds (OwnContacts: what it hears itself, submerged and off the
        // datalink), those its own AI has identified (OwnIdentified: the game's _allowedTargetsForSubmarineTorpedoes, the torpedo targets it
        // may fire at), those it has an engage task on now (Engaging), whether its leader way is set (HasWay), and its plan (Intent,
        // where it holds and its loop, where its way out ends, its telegraph). A ship: sonar aboard (Sonar).
        public double? Battery;
        public double DepthM, WaterM;
        public readonly List<ContactPicture> OwnContacts = new List<ContactPicture>();
        public readonly HashSet<string> OwnIdentified = new HashSet<string>(), Engaging = new HashSet<string>();
        // (Engaging also holds the targets of its own torpedoes still running (the game's own auto-attack fires between
        // two looks); Covered: targets another of its side's units has a torpedo running at (no shot of its own, no datum to clear).)
        public readonly HashSet<string> Covered = new HashSet<string>();
        public bool HasWay = true, Sonar;
        public BattleIntent Intent = BattleIntent.Hold;
        public GeoPoint? PlanHold, PlanExit;
        public readonly List<GeoPoint> PlanLoop = new List<GeoPoint>();
        public int PlanTelegraph = BattleOrders.AheadSlow;
        // ((Package I) What it is worth to its side's campaign: its price in points times its scarcity (CampaignValue; 0: not known).)
        public double Value;
    }

    // One of its groups (a task force's ships in the battle; its submarines are package D's), with what its campaign task makes of it
    // (BattleOrders.Intent, Why, Charges) and where its plan sends it (BattleOrders.Plot).
    internal sealed class GroupPicture
    {
        public int Id;
        public string Name, Nation;
        public BattleIntent Intent;
        public BreakAway? Why;
        // Commanded: the battle AI drives it (BattlePictures.Commanded: not a convoy, nor a landing). Charges: a blockade's, a hunt's, a
        // port's approaches' (it goes for what its side finds within BattleOrders.ChargeReachNm of where it holds).
        public bool Commanded, Convoy, Landing, Charges;
        // An escort group (EscortTask): the convoy group it guards (its GroupId), where that is now (null: not in the battle, or sunk).
        public int? Guards;
        public GeoPoint? GuardAt;
        // The convoy's course and speed now (its leader's), to meet it where it will be rather than where it was.
        public double GuardCourseDeg, GuardSpeedKn;
        // Where its plan holds (BattleOrders.HoldsAt) and the loop it holds on there (empty: none, it leaves the battle), where its way
        // out ends (BattleOrders.AnchorOf; null: it holds), the telegraph its plan sails at, its radars on from the start (an attacking
        // group's), the room a way keeps round its leader (BattleOrders.ClearOf).
        public GeoPoint HoldsAt;
        public readonly List<GeoPoint> HoldLoop = new List<GeoPoint>();
        public GeoPoint? ExitAt;
        public int PlanTelegraph = BattleOrders.AheadStandard;
        public bool PlanRadars;
        public double ClearNm = BattleOrders.LoneClearNm;
        // Its side's nearest port (null: none), where a doctrine that falls back home withdraws.
        public GeoPoint? Home;
        // Its ships afloat, its formation's leader first (the one the commander's orders go to; its escorts keep their stations).
        public readonly List<UnitPicture> Units = new List<UnitPicture>();
        // Its leader has waypoints left or holds a course (false: it loiters where its last one was).
        public bool HasWay = true;
        // ((Package I) How much its campaign task matters (CampaignValue.MissionOf: its risk weighed against it).)
        public MissionWeight Mission = MissionWeight.Routine;
        // ((Package I) Its ships sent home damaged in this battle (Detachments: out of Units), counted in its Damage as lost to it.)
        public int Detached;
        // ((Package L2) A landing's or a convoy's objective (its beach, its destination: GroupObjective; null: none), how long its doctrine
        // keeps it held off a strong enemy before it turns home (Doctrine.ObjectiveMinutes, counted from when it was first held off:
        // BattleCommander.Objective), and its charges (its landing ships, its merchants: ContactRole.Amphibious, Merchant) as it came into the
        // battle and afloat in it now.)
        public GroupObjective Objective;
        public double HoldOffMinutes = double.PositiveInfinity;
        public int ChargesAtStart, ChargesLeft;
        // ((Package L2) A convoy a merchant of which has scattered (its mission's scatter trigger fired: its formation
        // disbanded, each merchant on its own flee way): the commander gives it no more orders.)
        public bool Scattered;
        // ((Allied battle AI, package 3) An escort's charge (BattlePictures.Of): a convoy (GuardsConvoy) or a landing (GuardsLanding), which
        // it never leaves for a request of the player's (AllyRequests.Charge). The player's request it took, as put on this look's picture
        // (AllyRequests.Apply; null: its own judgement): JoinsFlagship, it escorts the player's ship JoinName on its station GuardAt;
        // FriendsApart, the player's groups are no support in its odds (BattleOdds.Friends).)
        public bool GuardsConvoy, GuardsLanding;
        public AllyRequest Request;
        public bool JoinsFlagship, FriendsApart;
        public string JoinName;
        // (Join me: his surface groups as circles it keeps out of (AllyRequests.KeepOut; null: none).)
        public List<(GeoPoint Centre, double RadiusNm)> KeepOut;

        public UnitPicture Leader => Units.FirstOrDefault();
        // Its ships sunk in this battle (those that came into it and are no longer afloat).
        public int Lost;

        public GeoPoint Position => Leader?.Position ?? HoldsAt;
        // Under attack: a weapon of the other side its side sees on its way to one of its ships.
        public bool UnderAttack => Units.Any(u => u.Inbound > 0);
        // What it has taken in this battle: its ships' mean, each sunk counting whole (a group of four down to one intact ship has taken
        // three quarters); the damage it came in with not counted.
        // ((Package I) Its cripples sent home count as their damage, not whole: Detachments.Exclude keeps it in DetachedDamage.)
        public double Damage => Units.Count + Lost + Detached == 0 ? 0 : (Units.Sum(u => u.BattleDamage) + Lost + DetachedDamage) / (Units.Count + Lost + Detached);
        public double DetachedDamage;
        // Hit in this battle: a ship damaged or sunk.
        public bool Hit => Lost > 0 || Detached > 0 || Units.Any(u => u.BattleDamage > 0.005);
        // The slowest of its ships' best speed (it sails as one).
        public double SpeedKn => Units.Count == 0 ? 0 : Units.Min(u => u.MaxSpeedKn);
    }

    // (Allied battle AI, package 2) A friend (BattlePicture.Friends): a surface group of its own campaign side under another commander
    // (its ships afloat, its leader first), or one of that commander's submarines alone (Submarine), each ship as its own are read
    // (BattlePictures.UnitOf: where, its rating at what it has left, how much of it still works).
    internal sealed class FriendPicture
    {
        public int Id;
        public string Name;
        public bool Submarine;
        public readonly List<UnitPicture> Units = new List<UnitPicture>();

        public GeoPoint Position => Units.Count > 0 ? Units[0].Position : default;
        // What it brings to a surface fight (BattleOdds.Strength of its ships afloat).
        public double Strength => Units.Sum(u => BattleOdds.Strength(u));
    }

    // ((Package L2) What a landing or a convoy sails for: its beach (the base it lands at) or its destination (the base its convoy is bound
    // for), as its campaign task has it: known places, the campaign's map.)
    internal enum ObjectiveKind
    {
        Landing,
        Convoy,
    }

    internal sealed class GroupObjective
    {
        public ObjectiveKind Kind;
        public GeoPoint Position;
        public string BaseId, Name;
    }

    // ((Package L2) What its side's campaign intelligence held on one of the other side's groups as the battle began (SideIntel.Contacts: where
    // it was last seen, when, what it looked like), in or near the battle's area: a stale datum, never a live track (BattlePictures.Datums).
    // AgeMinutes: since it was last seen, at this look; UncertaintyNm: how far it may have gone since (Contact.UncertaintyNm); Value: what
    // it is to the danger-weighted threat picture (ThreatAxes: a carrier group's, a surface group's, a submarine's); StrikeNm: how far its
    // known units strike ships (a carrier's air wing, its missiles: 0 unknown, the unknown stand-in's).)
    internal sealed class IntelDatum
    {
        public int MoverId;
        public TrackKind Kind;
        public GeoPoint Position;
        public double AgeMinutes, UncertaintyNm, Value = 1, StrikeNm;
        public int Ships;
        public bool Carrier, Identified;
        public string Name;
    }

    // What its plotting table holds of one unit of the other side (the Game layer reads only its own side's table: Vehicle.Position,
    // IsClassified, Identified, IsDormant). Classified: its side is known (hostile); identified: its class too, and then what it is
    // (UnitIni, Role, Rating, ReachNm; else BattlePicture.UnknownSurface stands for it).
    internal sealed class ContactPicture
    {
        public string Key;
        public TrackKind Kind;
        public GeoPoint Position;
        // Minutes since its track was last live (0: live now; a stale track keeps where it was last seen).
        public double AgeMinutes;
        public bool Classified, Identified;
        // Its track's course and speed (the plotting table's own estimate); null when not known.
        public double? CourseDeg, SpeedKn;
        public string UnitIni;
        public ContactRole Role;
        public AutoResolve.Rating? Rating;
        public double ReachNm;
        // ((Package B) Identified: its own weapons' reach at ships alone, not its aircraft's (0: not known):
        // what pulls a salvo shooter out of its massing, SalvoPlanner.PullsOut.)
        public double WeaponReachNm;
        // ((Package C) An air contact identified: a fighter (an air-to-air loadout, not a large aircraft) or a striker (a bomber or attack
        // aircraft: an anti-ship or strike loadout, and no fighter). A surface contact identified as a carrier: the fighters of its class's
        // air group (what its side knows of the class, its CAP's pool: AirCommander.EnemyFighters).)
        public bool AirFighter, AirStriker;
        // ((Package D) An air contact identified as an ASW aircraft (AirPictures.Identify): what hunts a submarine.)
        public bool AirAsw;
        // ((Package E, "kill the archer") A scout: a fixed-wing patrol or reconnaissance aircraft, not a fighter (a Bear-D, a May, a
        // Badger-F; an Orion): what targets its side's ships for the enemy's missiles.)
        public bool AirScout;
        public int CarrierFighters;
        // ((Package C) A surface contact identified: its class's longest SAM reach (0: not known), which its CAP keeps
        // outside: AirCommander.OutsideSams.)
        public double AawReachNm;
        // ((Package I) Identified: its class's price to the other side (CampaignValue.Points; 0: not known).)
        public double Value;
        // ((1.0.1 subharpoon) Identified: a capital ship (its class of Commander.CapitalTonnes or more: a Kirov, a battleship, a carrier).)
        public bool Capital;
        // ((Package J, SEAD) Its radars held by its side's ESM at this look (the track live and ESM among its detecting sensors, the game's
        // Vehicle.DetectingSensors): an emitter an anti-radiation missile can home on. A land track: its AAW rating (AutoResolve's).)
        public bool Emitting;
        public double Aaw;
        // ((Package K) Live and held by ESM alone (no radar, visual, sonar or other sensor of its side's among its detecting sensors): a
        // radiating ship heard, not seen; its position the table's ESM fix (a cross-fix of bearings), a datum for a salvo, not a firing
        // solution (SalvoPlanner.Quality: the doctrine's EsmSalvoShare).)
        public bool EsmOnly;
        // What the log calls it: its class when identified ("usn_cv_kitty_hawk"), else what it is known as ("surface contact").
        public string Name;
    }
}

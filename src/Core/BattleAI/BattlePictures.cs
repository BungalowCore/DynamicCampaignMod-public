using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package A) A side's BattlePicture built from the battle's plan, the campaign (its tasks, ports, the
    // other side's catalogue) and what the Game layer reads of the game at a look (Game/Battle/BattleSession.Commander): its own ships
    // as they are (UnitRead), the other side's campaign units only as its own plotting table holds them (TrackRead: no cheating).
    // Ratings are auto-resolve's (AutoResolve.RatingOf: reused, the window's own figures; 0.26, the mod's own), with what each ship has fired in the battle
    // taken off; reaches are the catalogue's weapons' (WeaponSpec.RangeNm) and a carrier's aircraft's.
    internal static class BattlePictures
    {
        // A carrier's aircraft strike ships out to half their range in an anti-ship loadout, MaxAirStrikeNm at most (the game's own AI
        // launches its strikes at contacts within 300 nm: AI.CheckAirstrikeLaunch).
        public const double MaxAirStrikeNm = 300;

        // One of the side's own ships as the game has it now: where, its course and speed, what it has taken in all (0-1), what it has
        // fired in the battle (by ammunition), whether it leads its formation, whether its formation leader has waypoints left, and
        // whether its side sees a weapon on its way to it (1; the game's HasObservedIdentifiedInboundWeapon, its own table's: no cheating).
        internal sealed class UnitRead
        {
            public GeoPoint Position;
            public double CourseDeg, SpeedKn, Damage;
            public IReadOnlyDictionary<string, int> Spent;
            public bool Leads, HasWay = true;
            public int Inbound;
            // ((Allied battle AI, package 2, self-defence) UnitPicture.AttackedBy, as read.)
            public List<string> AttackedBy;
            // ((Package E, the defensive helm) Where the nearest missile coming at it is, as its side's table holds it identified and hostile
            // (the track's position, not the missile's: no cheating); null: none.)
            public GeoPoint? InboundAt;
            // ((Package K) An offensive jammer aboard and working (its ECM of Offensive or Universal type).)
            public bool Jammer;
            // (Package B) Its launchers by ammunition (null: not read, WeaponPicture's defaults; a submarine's rise to its missiles'
            // launch depth in their delay), whether it may fire its anti-ship missiles now.
            public IReadOnlyDictionary<string, LauncherRead> Launchers;
            public bool MayFire = true;
            // ((Package L6) Why it may not, for the log.)
            public string MayFireWhy;
            // ((Package D) A submarine: its battery's share (null: none), depth and water under it, its own table's tracks on the other
            // side's campaign units (by tag), those its own AI has identified as torpedo targets and those it has an engage task on (by tag).
            // A ship: sonar aboard.)
            public double? Battery;
            public double DepthM, WaterM;
            public IReadOnlyDictionary<string, TrackRead> OwnTracks;
            public ICollection<string> OwnIdentified, Engaging, Covered;
            public bool Sonar;
        }

        // (Package B) One ammunition's launchers aboard as the game has them now (BattleSession.Salvo: its WeaponSystems for it): how many
        // can fire it, how many rounds are loaded in them, the seconds between two rounds of one, to reload one, and from an engage task to
        // its first round; how fast the round flies (its AmmunitionParameters._maxVelocityInKnots; 0: the catalogue's).
        internal sealed class LauncherRead
        {
            public int Launchers, Loaded;
            public double CycleSeconds, ReloadSeconds, DelaySeconds, SpeedKn;
            // Its flight profile: WeaponPicture's TerminalSpeedKn, TerminalNm, LoftSpeedKn, LoftBeyondNm.
            public double TerminalSpeedKn, TerminalNm, LoftSpeedKn, LoftBeyondNm;
            // The parts of DelaySeconds that change with time (WeaponPicture's ReloadWaitSeconds, RiseSeconds).
            public double ReloadWaitSeconds, RiseSeconds;
        }

        // A track the side's plotting table holds on one of the other side's campaign units: where it has it, live (not gone stale) and,
        // stale, the battle minute it was last live; its side known (classified), its class known (identified); its course and speed.
        // ((Package B) Destroyed: its unit is no longer afloat (the Game layer asks the table for it by its
        // last reference while the table keeps it). Live and destroyed, its side watched it go: no contact (Of). Stale and destroyed,
        // the side doesn't know: a contact as any stale one.)
        internal sealed class TrackRead
        {
            public GeoPoint Position;
            public bool Live, Classified, Identified, Destroyed;
            // ((Package J, SEAD) Live and held by ESM among its detecting sensors (the game's Vehicle.DetectingSensors): its radars heard.)
            public bool Esm;
            // ((Package K) Held by ESM alone: no other sensor of its side's among its detecting sensors.)
            public bool EsmOnly;
            public double SeenMinutes;
            public double? CourseDeg, SpeedKn;
        }

        // (Package A) The groups the battle AI drives: the computer's surface groups (a task force's ships with battle orders, Plot); their
        // submarines sail their own ways (package D). ((Package L2: landing groups and convoys are commanded) Its
        // landings and convoys too, with their own posture (BattleCommander.Objective): they never attack, a convoy's escort keeps its leash
        // (ConvoyHelm) and its ships turn together (BattleSession.Convoys).)
        public static bool Commands(BattleUnit unit) =>
            unit.Kind == BattleUnitKind.Ship && unit.TaskForce != null && unit.Intent != null;

        // ((Allied battle AI, package 2) The allied groups with battle orders too (BattleOrders.Allies, once their mission is settled):
        // every group that is not the player's own to command (BattleSides.KeyOf). The mission writer's disabled triggers stay the
        // enemy's groups' (an allied group has none written); the session's set is taken once the plan is settled
        // (Game/Battle/BattleSession.WriteMission: CommandedAfterSettle), so it holds the allied groups.)
        public static HashSet<int> Commanded(BattlePlan plan) =>
            new HashSet<int>(plan.Units.Where(u => BattleSides.KeyOf(u) != plan.Engagement.PlayerSideId && Commands(u)).Select(u => u.GroupId));

        // `sideId`'s picture at `minutes` into the battle: its groups with ships afloat (`units`, by tag: those read), the commanded ones
        // marked (`commanded`), its ships sunk in the battle (`sunk`, by tag: each counts whole in its group's damage), and the other
        // side's campaign units its table holds (`tracks`, by tag).
        // (Allied battle AI, package 2: friend and foe go by campaign side, command goes by the key)
        // `sideId` is a command key (BattleSides.KeyOf): an enemy side's id, or the allied key of the player's side. By it:
        // - its OWN units (its groups, its submarines) are those of that key: for the allied key, the units of the player's side under
        //   other commanders, never his own; for an enemy side, its units, as ever;
        // - its OTHERS (contacts, each submarine's own contacts, land tracks, fields, datums, the bases it knows as the enemy's, the
        //   stand-in for an unknown ship) are only of another CAMPAIGN side (BattleSides.CampaignSide of the key): a track handed in on a
        //   unit of its own campaign side, whoever commands it, is never a contact. Its campaign intelligence, home ports and prices are
        //   its campaign side's;
        // - the units of its own campaign side under another key are its FRIENDS (`friends`: their reads by tag, as `units`; null: none
        //   read): BattlePicture.Friends, where they are and how strong, for its odds (BattleOdds.Ours) and its guard (a group it
        //   escorts or covers may be one of theirs). Never commanded, never targets. An enemy side has none.
        // A group's campaign task: an enemy side's from its AI's memory, as ever; an allied group's from its campaign order
        // (BattleOrders.TaskOf).
        public static BattlePicture Of(BattlePlan plan, CampaignState state, IUnitCatalog catalog, string sideId, double minutes,
            IReadOnlyDictionary<string, UnitRead> units, IReadOnlyDictionary<string, TrackRead> tracks, ICollection<int> commanded,
            ICollection<string> sunk = null, IReadOnlyDictionary<string, UnitRead> friends = null)
        {
            var picture = new BattlePicture { SideId = sideId, Minutes = minutes };
            // (Its campaign side; whether a unit is its own to command, of another campaign side, or a friend.)
            string side = BattleSides.CampaignSide(sideId);
            bool allied = BattleSides.IsAlliedKey(sideId);
            bool Own(BattleUnit u) => BattleSides.KeyOf(u) == sideId;
            bool Other(BattleUnit u) => u.SideId != side;
            bool Friend(BattleUnit u) => u.SideId == side && !Own(u);
            string other = plan.Units.Where(Other).Select(u => u.SideId).FirstOrDefault()
                           ?? (plan.Engagement.PlayerSideId == side ? plan.Engagement.EnemySideId : plan.Engagement.PlayerSideId);
            picture.UnknownSurface = Unknown(state, catalog, other);
            // ((Package E, the US Navy's CAP split) The other sides' bases (campaign data: where they are, not what is in them).
            var others = new HashSet<string>(plan.Units.Where(Other).Select(u => u.SideId)) { other };
            picture.EnemyBases.AddRange(state.Definition.bases.Where(b => state.OwnerOf(b.id) is string owner && owner != side && others.Contains(owner))
                                            .Select(b => state.Position(b)));
            foreach (IGrouping<int, BattleUnit> planned in plan.Units.Where(u => Own(u) && u.Kind == BattleUnitKind.Ship && u.TaskForce != null)
                         .GroupBy(u => u.GroupId).OrderBy(g => g.Key))
            {
                BattleUnit leader = planned.OrderBy(u => u.ShipIndex).First();
                TaskForce taskForce = leader.TaskForce;
                AiTask task = allied ? BattleOrders.TaskOf(state, taskForce) : state.AiSides.TryGetValue(sideId, out SideAiState ai) ? ai.TaskOf(taskForce.Id) : null;
                var group = new GroupPicture
                {
                    Id = planned.Key, Name = leader.GroupName ?? taskForce.Name, Nation = leader.Nation,
                    Intent = leader.Intent ?? BattleOrders.Intent(taskForce, task), Why = BattleOrders.Why(taskForce, task),
                    Commanded = commanded?.Contains(planned.Key) == true, Convoy = taskForce.Convoy != null, Landing = leader.Intent == BattleIntent.Land,
                    Charges = leader.Charges, HoldsAt = BattleOrders.HoldsAt(leader), ExitAt = BattleOrders.AnchorOf(leader),
                    PlanTelegraph = leader.Telegraph ?? BattleOrders.AheadStandard, PlanRadars = leader.Radars,
                    ClearNm = BattleOrders.ClearOf(planned, leader), Home = HomeOf(state, side, leader.Position),
                    // ((Package I) How much its campaign task matters: its risk is weighed against it, CampaignValue.)
                    Mission = CampaignValue.MissionOf(taskForce, task),
                };
                if (leader.Loop != null)
                    group.HoldLoop.AddRange(leader.Loop);
                // ((Rework B2) A capital group covering a landing guards it as a convoy's escort its convoy: CoverLandingTask.Guarded.)
                if (CoverLandingTask.Guarded(task) is int guarded)
                {
                    group.Guards = guarded;
                    // (Its leader afloat: the first of its ships read that leads, else the first by its order.)
                    // ((Allied battle AI, package 2) Of its own campaign side: one of its own groups, or a friend's (an allied escort's
                    // convoy, a landing it covers, a group it was sent to help may be the player's: read among `friends`).)
                    UnitRead ReadOf(BattleUnit u) => Own(u) ? units.TryGetValue(u.Tag, out UnitRead mine) ? mine : null
                        : friends != null && friends.TryGetValue(u.Tag, out UnitRead theirs) ? theirs : null;
                    UnitRead convoy = plan.Units.Where(u => u.GroupId == guarded && u.SideId == side && ReadOf(u) != null)
                        .OrderBy(u => ReadOf(u).Leads ? 0 : 1).ThenBy(u => u.ShipIndex).Select(ReadOf).FirstOrDefault();
                    if (convoy != null)
                        (group.GuardAt, group.GuardCourseDeg, group.GuardSpeedKn) = (convoy.Position, convoy.CourseDeg, convoy.SpeedKn);
                    // ((Allied battle AI, package 3) What it guards, which it never leaves for a request of the player's
                    // (AllyRequests.Charge): a convoy, or a landing (its battle orders' Land, or its campaign mission an invasion or a
                    // beach landing); a group it was sent to sail with is neither.)
                    group.GuardsConvoy = plan.Units.Any(u => u.GroupId == guarded && u.SideId == side && u.TaskForce?.Convoy != null);
                    group.GuardsLanding = !group.GuardsConvoy && plan.Units.Any(u => u.GroupId == guarded && u.SideId == side
                                                                                    && (u.Intent == BattleIntent.Land || u.TaskForce?.Mission?.Kind is MissionKind.Invade or MissionKind.LandBeach));
                }
                foreach (BattleUnit ship in planned.Where(u => units.ContainsKey(u.Tag)).OrderBy(u => units[u.Tag].Leads ? 0 : 1).ThenBy(u => u.ShipIndex))
                    group.Units.Add(UnitOf(state, catalog, ship, units[ship.Tag]));
                // ((Package L2) A landing's beach, a convoy's destination; its charges then and now; its doctrine's deadline. A convoy's
                // intent its own (it has no business fighting) whichever of its ships is listed first, its escort or a merchant.)
                if (group.Convoy)
                    group.Intent = BattleIntent.Withdraw;
                group.Objective = ObjectiveOf(state, taskForce, task, group.Landing);
                if (group.Objective != null)
                {
                    ContactRole charge = group.Landing ? ContactRole.Amphibious : ContactRole.Merchant;
                    group.ChargesAtStart = planned.Count(u => !BattleOrders.IsEscort(u) && RoleOf(state, catalog, u.UnitIni, 0) == charge);
                    group.ChargesLeft = group.Units.Count(u => u.Role == charge);
                    group.HoldOffMinutes = Doctrine.Of(group.Nation).ObjectiveMinutes;
                }
                group.Lost = sunk == null ? 0 : planned.Count(u => sunk.Contains(u.Tag) && !units.ContainsKey(u.Tag));
                group.HasWay = group.Units.Count == 0 || units[group.Leader.Tag].HasWay;
                picture.Groups.Add(group);
            }
            // (Package B) Its submarines afloat (read: `units`), in no group: an SSGN joins its salvos.
            foreach (BattleUnit boat in plan.Units.Where(u => Own(u) && u.Kind == BattleUnitKind.Submarine && units.ContainsKey(u.Tag)).OrderBy(u => u.GroupId).ThenBy(u => u.ShipIndex))
            {
                UnitPicture sub = UnitOf(state, catalog, boat, units[boat.Tag]);
                // ((Package D) Its plan (where it holds, its loop, its way out, its telegraph and intent) and what it holds itself: its own
                // table's tracks (a submerged boat off the datalink hears what its side doesn't), never the truth.)
                UnitRead read = units[boat.Tag];
                sub.Intent = boat.Intent ?? BattleIntent.Hold;
                sub.PlanHold = BattleOrders.HoldsAt(boat);
                sub.PlanExit = BattleOrders.AnchorOf(boat);
                if (boat.Loop != null)
                    sub.PlanLoop.AddRange(boat.Loop);
                sub.PlanTelegraph = boat.LoopTelegraph ?? boat.Telegraph ?? BattleOrders.AheadSlow;
                // ((Allied battle AI, package 2) Only the other campaign side's: a friend's boat or ship it hears is no contact of its own.)
                if (read.OwnTracks != null)
                    foreach (BattleUnit unit in plan.Units.Where(u => Other(u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)))
                        if (read.OwnTracks.TryGetValue(unit.Tag, out TrackRead own) && !(own.Destroyed && own.Live))
                            sub.OwnContacts.Add(ContactOf(state, catalog, unit, own, minutes));
                picture.Submarines.Add(sub);
            }
            foreach (BattleUnit unit in plan.Units.Where(u => Other(u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine || u.Kind == BattleUnitKind.Aircraft)))
                // ((Package B) A ship its side watched go (destroyed, its track live) is no contact: no target for
                // the commander's groups nor its salvos. One destroyed while its track was stale is still the side's uncertainty.)
                if (tracks.TryGetValue(unit.Tag, out TrackRead track) && !(track.Destroyed && track.Live))
                    picture.Contacts.Add(ContactOf(state, catalog, unit, track, minutes));
            // ((Package J) The other side's land units its table holds (a base's SAM sites, batteries), and its fields (known places).)
            foreach (BattleUnit land in plan.Units.Where(u => Other(u) && u.Kind == BattleUnitKind.Land))
                if (tracks.TryGetValue(land.Tag, out TrackRead track) && !(track.Destroyed && track.Live))
                    picture.LandTracks.Add(LandOf(catalog, land, track, minutes));
            foreach (BattleUnit field in plan.Units.Where(u => Other(u) && u.Kind == BattleUnitKind.Field))
                if (!(tracks.TryGetValue(field.Tag, out TrackRead track) && track.Destroyed && track.Live))
                    picture.Bases.Add(FieldStrikes.BaseOf(state, picture, field, side));
            // ((Package L2) Its campaign intelligence seeded as stale datums.)
            picture.Datums.AddRange(Datums(plan, state, catalog, side, minutes, tracks, picture.UnknownSurface));
            // (Allied battle AI, package 2) Its friends afloat (the class comment of Of): each surface group of its campaign side under
            // another key with a ship read (`friends`), and each such submarine alone, as its own units are read (UnitOf), in group order.
            if (friends != null)
            {
                foreach (IGrouping<int, BattleUnit> theirs in plan.Units.Where(u => Friend(u) && u.Kind == BattleUnitKind.Ship && u.TaskForce != null && friends.ContainsKey(u.Tag))
                             .GroupBy(u => u.GroupId).OrderBy(g => g.Key))
                {
                    BattleUnit first = theirs.OrderBy(u => friends[u.Tag].Leads ? 0 : 1).ThenBy(u => u.ShipIndex).First();
                    var friend = new FriendPicture { Id = theirs.Key, Name = first.GroupName ?? first.TaskForce.Name };
                    foreach (BattleUnit ship in theirs.OrderBy(u => friends[u.Tag].Leads ? 0 : 1).ThenBy(u => u.ShipIndex))
                        friend.Units.Add(UnitOf(state, catalog, ship, friends[ship.Tag]));
                    picture.Friends.Add(friend);
                }
                foreach (BattleUnit boat in plan.Units.Where(u => Friend(u) && u.Kind == BattleUnitKind.Submarine && friends.ContainsKey(u.Tag)).OrderBy(u => u.GroupId).ThenBy(u => u.ShipIndex))
                {
                    var friend = new FriendPicture { Id = boat.GroupId, Name = boat.Hull?.Name ?? boat.GroupName, Submarine = true };
                    friend.Units.Add(UnitOf(state, catalog, boat, friends[boat.Tag]));
                    picture.Friends.Add(friend);
                }
            }
            return picture;
        }

        // ((Package L2; the second test: "it needs context about ... where the enemy is") Its side's campaign contacts (SideIntel.Contacts) on
        // the other side's ships and submarines within DatumAreaNm of the battle's point, seen within DatumMostHours of the battle's start, as
        // stale datums: where each was last seen, its age at this look and the uncertainty grown since (Contact.UncertaintyNm), what it
        // looked like (identified: its classes' strike reach, a carrier among them; else the unknown stand-in's reach, its ship count). Never
        // one on a group its table holds a track of in this battle (that track is the side's better knowledge), never an air contact (gone
        // in minutes), never a live track: the commanders weigh them only for their axes, searches and stations (ThreatAxes), not as targets.
        public const double DatumAreaNm = 400, DatumMostHours = 12;

        public static List<IntelDatum> Datums(BattlePlan plan, CampaignState state, IUnitCatalog catalog, string sideId, double minutes,
            IReadOnlyDictionary<string, TrackRead> tracks, ContactEstimate unknown)
        {
            var found = new List<IntelDatum>();
            // ((Allied battle AI, package 2) A command key's campaign side: its campaign's intelligence, on the other campaign side's groups.)
            sideId = BattleSides.CampaignSide(sideId);
            // (Read only: IntelOf would add an empty one.)
            if (state == null || sideId == null || !state.Intel.TryGetValue(sideId, out SideIntel intel) || plan?.Engagement == null)
                return found;
            DateTime start = plan.Engagement.At;
            var held = new HashSet<int>(plan.Units.Where(u => u.SideId != sideId && tracks != null && tracks.ContainsKey(u.Tag))
                                            .Select(u => u.TaskForce?.Id ?? u.Flight?.Id ?? -1));
            // ((1.0.1, game master takeover, package 4, row 58) A side whose units sweep thin (Knowledge.Thin): its contacts only on his submarine
            // groups; his surface groups as datums from its plan's truth (below).)
            bool thin = catalog != null && Intel.Knowledge.Thin(state, sideId);
            bool Boats(Mover m) => m is TaskForce g && g.Ships.Count > 0 && g.Ships.All(s => catalog.IsSubmarine(s.UnitIni));
            foreach (Contact c in intel.Contacts.Values)
            {
                if (c.Kind == ContactKind.Air || held.Contains(c.MoverId) || c.SideId == sideId || thin && !Boats(state.Mover(c.MoverId)))
                    continue;
                double hours = (start - c.LastSeen).TotalHours;
                // ((Rework A) A ship's or a submarine's datum a sixth as old at most, DatumMostHours over Contact.MapFactor (2 h): at 6x on the map
                // one 12 h old could be 1,800 nm off.)
                if (hours < -1e-9 || hours > DatumMostHours / Contact.MapFactor(c.Kind) || GeoPoint.DistanceNm(c.Position, plan.Engagement.Point) > DatumAreaNm)
                    continue;
                double age = hours * 60 + Math.Max(0, minutes);
                // ((Rework A) Its campaign hours at its map speed, 6x, Contact.MapKnots; the battle's minutes at its real one.)
                var datum = new IntelDatum
                {
                    MoverId = c.MoverId, Kind = c.Kind == ContactKind.Submarine ? TrackKind.Submarine : TrackKind.Surface, Position = c.Position, AgeMinutes = age,
                    UncertaintyNm = Math.Max(0, hours) * Contact.MapKnots(c.Kind) + Math.Max(0, minutes) / 60 * Contact.TypicalKnots(c.Kind), Ships = Math.Max(1, c.Count), Identified = c.Identified,
                    Name = c.Identified && !string.IsNullOrEmpty(c.Name) ? c.Name : c.Kind == ContactKind.Submarine ? "a submarine contact" : "a surface group",
                };
                if (c.Identified && c.Units.Count > 0 && datum.Kind == TrackKind.Surface)
                {
                    foreach (string ini in c.Units.Where(u => catalog?.Ship(u) != null))
                    {
                        ShipSpec spec = catalog.Ship(ini);
                        double air = AirStrikeNm(catalog, spec, null);
                        datum.Carrier |= RoleOf(state, catalog, ini, air) == ContactRole.Carrier;
                        datum.StrikeNm = Math.Max(datum.StrikeNm, ReachOf(catalog, ini));
                    }
                    datum.Ships = Math.Max(datum.Ships, c.Units.Count);
                }
                else if (datum.Kind == TrackKind.Surface)
                    datum.StrikeNm = unknown?.ReachNm ?? 0;
                datum.Value = datum.Kind == TrackKind.Submarine ? 1 : datum.Carrier ? CarrierDatumValue : Math.Min(3, 0.5 + 0.5 * datum.Ships);
                found.Add(datum);
            }
            // ((Package 4) A thin side: each surface group of the other side at sea within DatumAreaNm of the battle's point (no convoy's merchants
            // aside: a convoy is a surface group too), its table holding no track of it, as an identified datum where it is, aged since the side's
            // last plan (SideAiState.NextPlan less CampaignAI.PlanEveryHours) and the battle's minutes: the plan's truth, as the plan saw it.)
            if (thin)
            {
                double planAge = state.AiSides.TryGetValue(sideId, out AI.SideAiState ai) && ai != null && ai.NextPlan != DateTime.MinValue
                    ? Math.Max(0, (start - ai.NextPlan.AddHours(-AI.CampaignAI.PlanEveryHours)).TotalMinutes) : 0;
                foreach (TaskForce t in state.TaskForces.Where(t => t.SideId != sideId && t.AtSea && t.Ships.Count > 0 && !Boats(t) && !held.Contains(t.Id)
                                                                     && GeoPoint.DistanceNm(t.Position, plan.Engagement.Point) <= DatumAreaNm).OrderBy(t => t.Id))
                {
                    double age = planAge + Math.Max(0, minutes);
                    var datum = new IntelDatum
                    {
                        MoverId = t.Id, Kind = TrackKind.Surface, Position = t.Position, AgeMinutes = age,
                        UncertaintyNm = planAge / 60 * Contact.MapKnots(ContactKind.Surface) + Math.Max(0, minutes) / 60 * Contact.TypicalKnots(ContactKind.Surface),
                        Ships = t.Ships.Count, Identified = true, Name = t.Name,
                    };
                    foreach (string ini in t.Ships.Select(s => s.UnitIni).Where(u => catalog.Ship(u) != null))
                    {
                        ShipSpec spec = catalog.Ship(ini);
                        double air = AirStrikeNm(catalog, spec, null);
                        datum.Carrier |= RoleOf(state, catalog, ini, air) == ContactRole.Carrier;
                        datum.StrikeNm = Math.Max(datum.StrikeNm, ReachOf(catalog, ini));
                    }
                    datum.Value = datum.Carrier ? CarrierDatumValue : Math.Min(3, 0.5 + 0.5 * datum.Ships);
                    found.Add(datum);
                }
            }
            return found.OrderBy(x => x.AgeMinutes).ThenBy(x => x.MoverId).ToList();
        }

        // ((Package L2) A carrier group's weight in the threat picture against a surface group's (half a point a ship, a point and a half at
        // least, three at most): ThreatAxes.)
        public const double CarrierDatumValue = 5;

        // ((Package J) A land unit its table holds: where, live or since when stale, its radars heard (ESM), and, identified as a SAM site,
        // its reach and AAW (what its side knows of the class: Invasions' land ratings, as the campaign's strikes on bases weigh them); not
        // identified but radiating: taken for a medium SAM site (UnknownSamReachNm, the SAM threshold's AAW), as an unknown ship is taken
        // for the median class. Its class itself is never read unidentified.)
        public const double UnknownSamReachNm = 25;

        private static ContactPicture LandOf(IUnitCatalog catalog, BattleUnit unit, TrackRead track, double minutes)
        {
            bool sam = track.Identified && Invasions.SamSite(unit.UnitIni);
            bool emitting = track.Live && track.Esm;
            return new ContactPicture
            {
                Key = unit.Tag, Kind = TrackKind.Land, Position = track.Position, AgeMinutes = track.Live ? 0 : Math.Max(0, minutes - track.SeenMinutes),
                Classified = track.Classified, Identified = track.Identified, UnitIni = track.Identified ? unit.UnitIni : null, Role = ContactRole.Unknown,
                Name = track.Identified ? catalog?.DisplayName(unit.UnitIni) ?? unit.UnitIni : "land contact",
                Emitting = emitting,
                // ((0.26, own ratings; re-anchored) 4 stays: a SAM site on the land table (Invasions.LandRating, kept),
                // weighed only against other land sites' (FieldStrikes.Defence, its land BombersPerAaw), not against ships'.)
                Aaw = sam ? Invasions.LandRating(unit.UnitIni).Aaw : !track.Identified && emitting ? 4 : 0,
                AawReachNm = sam ? Invasions.LandReachNm(unit.UnitIni).AawNm : !track.Identified && emitting ? UnknownSamReachNm : 0,
            };
        }

        private static UnitPicture UnitOf(CampaignState state, IUnitCatalog catalog, BattleUnit ship, UnitRead read)
        {
            ShipSpec spec = catalog.Ship(ship.UnitIni);
            var unit = new UnitPicture
            {
                Tag = ship.Tag, UnitIni = ship.UnitIni, Name = ship.Hull?.Name ?? catalog.DisplayName(ship.UnitIni),
                Position = read.Position, CourseDeg = read.CourseDeg, SpeedKn = read.SpeedKn, Damage = read.Damage, Inbound = read.Inbound,
                AttackedBy = read.AttackedBy,
                BattleDamage = Math.Max(0, read.Damage - (ship.Hull?.Damage ?? 0)),
                MaxSpeedKn = catalog.ShipSpeedKnots(ship.UnitIni) * Logistics.DamagedSpeed(read.Damage),
                // (Its rating at what it has left: AutoResolve.RatingOf takes off what it fired; (0.26, own ratings) the mod's own, each
                // weapon's term while it has a round of it left, damage changing none: what damage costs it is Working's.)
                Rating = AutoResolve.RatingOf(catalog, ship, read.Spent),
                Working = Math.Min(1, Logistics.DamagedSpeed(read.Damage) / Logistics.DamagedSpeed(ship.Hull?.Damage ?? 0)),
                AirStrikeNm = AirStrikeNm(catalog, spec, ship.Variant, ship.Hull?.Name),
                Nation = ship.Nation, MayFire = read.MayFire, MayFireWhy = read.MayFireWhy,
                // ((Package D) A submarine's battery, depth and water, a ship's sonar; whether it has a way.)
                Battery = read.Battery, DepthM = read.DepthM, WaterM = read.WaterM, Sonar = read.Sonar, HasWay = read.HasWay,
                // ((Package E) The bearing of a missile seen coming; a small missile boat (the catalogue's type) for the dash.)
                InboundAt = read.InboundAt, SmallCraft = IsSmallCraft(spec),
                // ((Package K) Its offensive jammer.)
                Jammer = read.Jammer,
                // ((Package I) What it is worth to its side: its price times its scarcity, CampaignValue.)
                Value = CampaignValue.Points(state, catalog, ship.SideId, ship.UnitIni) * CampaignValue.Scarcity(state, ship.SideId, ship.UnitIni),
            };
            if (read.OwnIdentified != null)
                unit.OwnIdentified.UnionWith(read.OwnIdentified);
            if (read.Engaging != null)
                unit.Engaging.UnionWith(read.Engaging);
            if (read.Covered != null)
                unit.Covered.UnionWith(read.Covered);
            unit.Role = RoleOf(state, catalog, ship.UnitIni, unit.AirStrikeNm);
            IReadOnlyDictionary<string, int> aboard = ship.Hull?.Ammo ?? spec.Ammo;
            foreach (var entry in aboard.Where(e => e.Value > 0))
                if (WeaponOf(catalog, entry.Key) is WeaponPicture weapon)
                {
                    weapon.Full = entry.Value;
                    weapon.Rounds = Math.Max(0, entry.Value - (read.Spent != null && read.Spent.TryGetValue(entry.Key, out int spent) ? spent : 0));
                    // ((Package B) Its launchers as the game has them, for the salvo's timing.)
                    if (read.Launchers != null && read.Launchers.TryGetValue(entry.Key, out LauncherRead launchers) && launchers.Launchers > 0)
                    {
                        weapon.Launchers = launchers.Launchers;
                        weapon.Loaded = launchers.Loaded;
                        weapon.CycleSeconds = launchers.CycleSeconds;
                        weapon.ReloadSeconds = launchers.ReloadSeconds;
                        weapon.DelaySeconds = launchers.DelaySeconds;
                        weapon.ReloadWaitSeconds = launchers.ReloadWaitSeconds;
                        weapon.RiseSeconds = launchers.RiseSeconds;
                        if (launchers.SpeedKn > 0)
                            weapon.SpeedKn = launchers.SpeedKn;
                        weapon.TerminalSpeedKn = launchers.TerminalSpeedKn;
                        weapon.TerminalNm = launchers.TerminalNm;
                        weapon.LoftSpeedKn = launchers.LoftSpeedKn;
                        weapon.LoftBeyondNm = launchers.LoftBeyondNm;
                    }
                    unit.Weapons.Add(weapon);
                }
            return unit;
        }

        // A weapon as the commander sees it (null: none that fights a ship, an aircraft or a submarine: chaff, sonobuoys, a land-attack
        // missile, bombs and rockets aboard).
        public static WeaponPicture WeaponOf(IUnitCatalog catalog, string ammo)
        {
            WeaponSpec spec = catalog.Weapon(ammo);
            WeaponKind? kind = spec.Category switch
            {
                AmmoCategory.Missile when spec.Asuw && spec.PrimaryAsuw => WeaponKind.AntiShip,
                AmmoCategory.Missile when spec.Aaw => WeaponKind.AntiAir,
                AmmoCategory.Missile when spec.Asw => WeaponKind.AntiSubmarine,
                AmmoCategory.Missile when spec.Asuw => WeaponKind.AntiShip,
                AmmoCategory.Gun => WeaponKind.Gun,
                AmmoCategory.Torpedo => WeaponKind.Torpedo,
                AmmoCategory.AntiSubmarine => WeaponKind.AntiSubmarine,
                _ => (WeaponKind?)null,
            };
            // ((Allied battle AI, package 2) With its seeker's figures, for the keep-clear rule.)
            return kind == null ? null : new WeaponPicture
            {
                Ammo = ammo, Kind = kind.Value, AtShips = spec.Asuw, RangeNm = spec.RangeNm, SpeedKn = spec.SpeedKnots, MinRangeNm = spec.MinRangeNm,
                SeekerOnNm = spec.SeekerOnNm, SeekerNm = spec.SeekerNm,
            };
        }

        // How far a class reaches ships when full: its farthest weapon able to fire at one, its aircraft's strike.
        // ((Custom weapons, CS-rules R10) Left on the class: these are what a side knows of an identified enemy (ContactPicture, its rating a
        // stand-in of the class too), her class and not her magazines.)
        public static double ReachOf(IUnitCatalog catalog, string unitIni, string variant = null, string hullName = null) =>
            Math.Max(WeaponReachOf(catalog, unitIni), AirStrikeNm(catalog, catalog.Ship(unitIni), variant, hullName));

        // ((Package B) Its own weapons' reach alone, not its aircraft's: what a ship can fire at a ship from
        // where it is (ContactPicture.WeaponReachNm, SalvoPlanner.PullsOut).)
        public static double WeaponReachOf(IUnitCatalog catalog, string unitIni) =>
            catalog.Ship(unitIni).Ammo.Where(e => e.Value > 0).Select(e => WeaponOf(catalog, e.Key)).Where(w => w != null && w.AtShips).Select(w => w.RangeNm).DefaultIfEmpty(0).Max();

        // How far its aircraft strike ships: half the range of the farthest-flying type of its air group in its anti-ship (or strike)
        // loadout (WeaponExchange.AirWingLoadout, as auto-resolve arms a wing against ships), MaxAirStrikeNm at most; 0 with none.
        public static double AirStrikeNm(IUnitCatalog catalog, ShipSpec spec, string variant, string hullName = null) =>
            Math.Min(MaxAirStrikeNm, spec.AirGroupOf(variant, hullName).Where(g => g.Count > 0)
                .Select(g => catalog.Aircraft(g.Aircraft))
                .Select(a => WeaponExchange.AirWingLoadout(a, enemyAir: false, enemyShips: true, enemySubs: false) is LoadoutSpec l && l.Weapons.Values.Sum() > 0 ? a.RangeNm(l) / 2 : 0)
                .DefaultIfEmpty(0).Max());

        // What a ship is to a commander's targeting: a carrier (the game's Carrier role, or a CVS whose aircraft strike ships), an
        // amphibious ship (the game's Landing role, or one the campaign lifts troops with), a merchant, else a warship.
        public static ContactRole RoleOf(CampaignState state, IUnitCatalog catalog, string unitIni, double airStrikeNm)
        {
            ShipSpec spec = catalog.Ship(unitIni);
            if (spec.HasRole("Carrier") || spec.HasRole("CVS") && airStrikeNm > 0)
                return ContactRole.Carrier;
            if (spec.HasRole("Landing") || state?.Definition.ground.lift.TryGetValue(unitIni, out int lift) == true && lift > 0)
                return ContactRole.Amphibious;
            if (spec.Merchant || spec.HasRole("Merchant"))
                return ContactRole.Merchant;
            return ContactRole.Combatant;
        }

        private static ContactPicture ContactOf(CampaignState state, IUnitCatalog catalog, BattleUnit unit, TrackRead track, double minutes)
        {
            TrackKind kind = unit.Kind == BattleUnitKind.Aircraft ? TrackKind.Air
                : unit.Kind == BattleUnitKind.Submarine || catalog.IsSubmarine(unit.UnitIni) ? TrackKind.Submarine : TrackKind.Surface;
            var contact = new ContactPicture
            {
                Key = unit.Tag, Kind = kind, Position = track.Position, AgeMinutes = track.Live ? 0 : Math.Max(0, minutes - track.SeenMinutes),
                Classified = track.Classified, Identified = track.Identified, CourseDeg = track.CourseDeg, SpeedKn = track.SpeedKn,
                Role = ContactRole.Unknown, Name = kind == TrackKind.Surface ? "surface contact" : kind == TrackKind.Submarine ? "submarine contact" : "air contact",
                // ((Package J, SEAD) Its radars heard by its side's ESM now.)
                Emitting = track.Live && track.Esm,
                // ((Package K) Held by ESM alone: heard, not seen.)
                EsmOnly = track.Live && track.Esm && track.EsmOnly,
            };
            // (Identified: what its side knows of its class, full, not what it has left.)
            if (track.Identified && kind == TrackKind.Surface)
            {
                var standIn = new BattleUnit { Tag = unit.Tag, SideId = unit.SideId, UnitIni = unit.UnitIni, Kind = BattleUnitKind.Ship, Variant = unit.Variant };
                double air = AirStrikeNm(catalog, catalog.Ship(unit.UnitIni), unit.Variant, unit.Hull?.Name);
                contact.UnitIni = unit.UnitIni;
                contact.Name = catalog.DisplayName(unit.UnitIni);
                contact.Rating = AutoResolve.RatingOf(catalog, standIn);
                contact.Role = RoleOf(state, catalog, unit.UnitIni, air);
                contact.ReachNm = ReachOf(catalog, unit.UnitIni, unit.Variant, unit.Hull?.Name);
                contact.WeaponReachNm = WeaponReachOf(catalog, unit.UnitIni);
                // ((Package C) A carrier's fighters: its CAP's pool, as its class's air group has them.)
                if (contact.Role == ContactRole.Carrier)
                    contact.CarrierFighters = AirPictures.FightersOf(catalog, catalog.Ship(unit.UnitIni), unit.Variant, unit.Hull?.Name);
                // ((Package C) Its SAMs' reach, which its enemy's CAP keeps outside.)
                contact.AawReachNm = AawReachOf(catalog, unit.UnitIni);
                // ((Package I) Its class's price to its side: the catalogue is the campaign's, known to both.)
                contact.Value = CampaignValue.Points(state, catalog, unit.SideId, unit.UnitIni);
                // ((1.0.1 subharpoon) A capital ship, as the campaign's own groups weigh one.)
                contact.Capital = catalog.Ship(unit.UnitIni)?.DisplacementT >= Commander.CapitalTonnes;
            }
            // ((Package C) An aircraft identified: its type, a fighter or a striker, for the air commander's escorts and intercepts.)
            if (kind == TrackKind.Air)
                AirPictures.Identify(catalog, contact, unit.UnitIni);
            return contact;
        }

        // (Package A; as the player's own estimate: AutoResolve.Assumed, 0.22: estimate against an assumed composition (count ×
        // median class of that side)) What a surface contact not identified is taken for: the median warship class of `otherSide`'s
        // catalogue (AutoResolve.MedianClass), full; the default stand-in (3/4/3, 60 nm) when it has none.
        public static ContactEstimate Unknown(CampaignState state, IUnitCatalog catalog, string otherSide)
        {
            string median = state == null || otherSide == null ? null : AutoResolve.MedianClass(state, catalog, otherSide, BattleUnitKind.Ship);
            if (median == null)
                return new ContactEstimate();
            var standIn = new BattleUnit { Tag = "median", SideId = otherSide, UnitIni = median, Kind = BattleUnitKind.Ship };
            return new ContactEstimate { UnitIni = median, Rating = AutoResolve.RatingOf(catalog, standIn), ReachNm = ReachOf(catalog, median), AawReachNm = AawReachOf(catalog, median),
                                       Value = CampaignValue.Points(state, catalog, otherSide, median) };
        }

        // ((Package C) A class's longest anti-air missile reach when full (WeaponKind.AntiAir: its SAMs).)
        public static double AawReachOf(IUnitCatalog catalog, string unitIni) =>
            catalog.Ship(unitIni).Ammo.Where(e => e.Value > 0).Select(e => WeaponOf(catalog, e.Key)).Where(w => w != null && w.Kind == WeaponKind.AntiAir).Select(w => w.RangeNm).DefaultIfEmpty(0).Max();

        // Its side's nearest port or naval base to `from` (as BattleOrders' home bearing); null: none.
        // ((Package E, the missile-boat dash) A small missile boat or fast attack craft, by the game's type (its vessel_names Type: PTG, FAC,
        // the Soviet MRK, the PHM; a PT or PB torpedo or patrol boat sailing with them), up to a corvette: never a frigate or larger.
        public static readonly HashSet<string> SmallCraftTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PTG", "FAC", "FACM", "PGG", "PCFG", "PGM", "PHM", "MRK", "PT", "PB", "FAB",
        };

        public static bool IsSmallCraft(ShipSpec spec) => spec != null && SmallCraftTypes.Contains((spec.TypeAbbr ?? "").Trim());

        private static GeoPoint? HomeOf(CampaignState state, string sideId, GeoPoint from) =>
            state.Definition.bases.Where(b => (b.kind == BaseKind.Port || b.kind == BaseKind.NavalBase) && state.OwnerOf(b.id) == sideId)
                .Select(b => (GeoPoint?)state.Position(b)).OrderBy(p => GeoPoint.DistanceNm(from, p.Value)).FirstOrDefault();

        // ((Package L2) A landing's beach (its InvasionTask's base), a convoy's destination (its ToBaseId); null: neither, or its base unknown.)
        public static GroupObjective ObjectiveOf(CampaignState state, TaskForce taskForce, AiTask task, bool landing)
        {
            if (state == null || taskForce == null)
                return null;
            // ((Rework P6, C2) A keyed landing's beach: its point, no base.)
            if (landing && task is InvasionTask { BaseId: null, Beach: GeoPoint beach })
                return new GroupObjective { Kind = ObjectiveKind.Landing, Position = beach, Name = "the beach" };
            string baseId = landing && task is InvasionTask invasion ? invasion.BaseId : taskForce.Convoy?.ToBaseId;
            if (baseId == null || !(landing || taskForce.Convoy != null) || !(state.Base(baseId) is BaseDefinition b))
                return null;
            return new GroupObjective { Kind = landing ? ObjectiveKind.Landing : ObjectiveKind.Convoy, Position = state.Position(b), BaseId = baseId, Name = b.name };
        }
    }
}

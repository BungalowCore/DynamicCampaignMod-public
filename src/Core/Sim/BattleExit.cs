using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Leaving a battle before it is fought out (0.16). Leaving within EarlyHours of its start, or with
    // an enemy unit within ReachNm of one of ours, doesn't end it: the enemy is still at us, so the rest of the battle
    // is auto-resolved (AutoResolve) among the units still in it, and its losses, rounds and time are added to what was
    // fought. Later, with no enemy in reach, the enemy isn't fighting or the force can get away: it leaves as it is.
    // Nothing is settled when either side has nothing left in the battle, nor when the enemy is gone (EnemyGone: sunk,
    // shot down or drawn off; the battle then ends by itself, Game/Battle/BattleSession). (0.22) Weapons still in flight
    // as it is left, either side's, are resolved against their targets first (they no longer vanish), and the enemy's
    // aircraft that aren't campaign units (air wings; not helicopters, 0.22.1) count for the reach. (0.23: units were
    // lost on leaving with the enemy 130-150 nm off) In the first EarlyHours too it is left as it is with nothing of the enemy
    // within GoneNm, and only the units in reach of each other fight the rest (Engaged); the others leave as they are. (0.23, the
    // audit's B2a) They fight in groups, each from where it is: one round after the
    // first half hour, down to close range in it. What the battle reads back comes in one record (Readback). (B2b) The
    // enemy's carrier aircraft in flight in reach fight in them as themselves (Airborne). (B2c) A submarine the other
    // side can't find, either side's, sits it out and doesn't hold the leave (Hidden). (0.23,
    // airbases in battles) A field, either side's, neither fights nor holds anything (Fights). (0.23) After the first EarlyHours an enemy group holding where it is that has stayed off and holds its fire is out of the
    // fight, gone (InTheFight).
    internal static class BattleExit
    {
        public const double EarlyHours = 0.5, ReachNm = 40;

        // No enemy left in the battle (0.17): every enemy unit that came into it (`alive` or `destroyed`) is sunk or
        // shot down, or is out of the fight: farther from all of ours still in it than GoneNm and than it started from
        // those same units (+ DrawnOffMarginNm; an enemy starts up to 120 nm off, closing), so the range has opened
        // (the enemy drew off, or we broke away; GoneNm 110 nm since 0.20.1, 60 before). At least one
        // enemy unit came into it and some of ours are still in it (else the battle is simply over, or lost). (Enemy aircraft that landed aboard or ashore aren't in `alive`: gone.)
        // (0.23: a field's sortie starts at its field, 459 nm off, and held the battle until beyond
        // that) An aircraft's start counts at most as far as the contact's farthest (ContactRanges.CloseMaxNm); (0.23) only once
        // it has come that close (Readback.ClosestNm): a raid still inbound from a far field was gone beyond 130 nm, positions
        // alone not telling it from one that had come and drawn off.
        public const double GoneNm = 110, DrawnOffMarginNm = 10;
        // (0.23) A holding group that hasn't fired at us for FiredLatelyHours can be out of the fight
        // (InTheFight).
        public const double FiredLatelyHours = 10.0 / 60;

        // (0.22: a base's land units, which never move, kept every battle near it "not over", and
        // leaving within 40 nm of them auto-resolved the rest against them) An enemy land unit counts only while it can hurt what
        // we have left, within its own reach of it (Threat: troops and armour never; SAM sites and guns against our aircraft,
        // batteries against our ships, within Invasions.LandReachNm). Not in a battle at the beach (Landing.Beach): there the
        // land units are what it is for (the player destroys all land units to start the base capture), and
        // the prompt waits for them all.
        // (0.23, airbases in battles) Never a field (Fights): ours are no survivors, the enemy's no enemies.
        // With no more read than where each unit is and what was destroyed: none holding off, every aircraft's start capped.
        public static bool EnemyGone(BattlePlan plan, IReadOnlyDictionary<string, GeoPoint> alive, ICollection<string> destroyed) =>
            EnemyGone(plan, new Readback { Alive = alive, Destroyed = destroyed });

        // (0.26, auto-resolve step 3: an empty Redut held a played battle open out to 248 nm) A coastal missile battery
        // that has fired all it came in with (BattleUnit.LandAboard, against the readback's Fired) is dry: it reaches no ship any more
        // (Invasions.LandReachNm(BattleUnit), which Threat and the pairs' bands go by). Done first by each entry point that reads a battle.
        private static void Dry(BattlePlan plan, Readback readback)
        {
            if (readback?.Fired == null)
                return;
            foreach (BattleUnit land in plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.LandAboard != null && !u.LandDry))
                if (readback.Fired.TryGetValue(land.Tag, out Dictionary<string, int> fired)
                    && land.LandAboard.All(m => (fired.TryGetValue(m.Key, out int n) ? n : 0) >= m.Value))
                    land.LandDry = true;
        }

        // (0.23: only holding groups that haven't fired in 10 minutes count as gone after 30
        // minutes) From what the battle read: its hours, and each enemy group's closest approach and last fire, so that a group
        // holding off is gone wherever it is (InTheFight), and an aircraft's start is capped only once it came that close.
        public static bool EnemyGone(BattlePlan plan, Readback readback)
        {
            // ((Rework G8) A SEAL insertion ends at its way out, on the boat's loss, or when the player leaves: "no enemy left" would cut it short at a minute.)
            if (plan.Engagement.Insertion != null)
                return false;
            Dry(plan, readback);
            string player = plan.Engagement.PlayerSideId;
            IReadOnlyDictionary<string, GeoPoint> alive = readback.Alive;
            ICollection<string> destroyed = readback.Destroyed ?? new HashSet<string>();
            List<BattleUnit> survivors = Survivors(plan, alive);
            List<GeoPoint> ours = survivors.Select(u => alive[u.Tag]).ToList();
            List<GeoPoint> oursAtStart = survivors.Select(u => u.Position).ToList();
            List<BattleUnit> enemies = plan.Units.Where(u => u.SideId != player && Fights(u) && (alive.ContainsKey(u.Tag) || destroyed.Contains(u.Tag))).ToList();
            if (ours.Count == 0 || enemies.Count == 0)
                return false;
            // Not while a weapon of ours is on its way, and the enemy is measured from our carrier's own wing too:
            // its strike may be over a group far from every ship of ours. Where it started from is still measured from our units.
            if (readback.OurWeaponsAway)
                return false;
            if (readback.OurWing != null)
                ours.AddRange(readback.OurWing);
            bool beach = plan.Engagement.Landing?.Beach == true;
            Dictionary<int, double> ranges = GroupRanges(plan, alive, readback.OurWing);
            foreach (BattleUnit enemy in enemies.Where(e => alive.ContainsKey(e.Tag)))
            {
                // (At the beach only the target's own, BattleUnit.Objective: before R1, those of every place within
                // 50 nm counted; the others by their reach as anywhere.)
                if (enemy.Kind == BattleUnitKind.Land && !(beach && enemy.Objective))
                {
                    if (Threat(enemy, alive[enemy.Tag], survivors, alive))
                        return false;
                    continue;
                }
                if (!InTheFight(enemy, readback, ranges))
                    continue;
                double started = oursAtStart.Min(o => GeoPoint.DistanceNm(o, enemy.Position));
                if ((enemy.Kind == BattleUnitKind.Aircraft || enemy.FieldSortie) && CameWithin(enemy, readback, ranges, plan.Engagement.Ranges.CloseMaxNm))
                    started = Math.Min(started, plan.Engagement.Ranges.CloseMaxNm);
                double now = ours.Min(o => GeoPoint.DistanceNm(o, alive[enemy.Tag]));
                if (now <= Math.Max(GoneNm, started + DrawnOffMarginNm))
                    return false;
            }
            return true;
        }

        // Our units the enemy is measured from (EnemyGone, GroupRanges): those that fight, with a place in `alive`. (0.22 R5) Our
        // tankers (Sim/Tankers) are no combat units: an enemy near one, far from the fight, doesn't keep the battle going; with
        // nothing else of ours left, they count as ever. (Nor our fields' far defences (OursFar): an enemy near one, far from the fight, isn't at us.)
        private static List<BattleUnit> Survivors(BattlePlan plan, IReadOnlyDictionary<string, GeoPoint> alive)
        {
            List<BattleUnit> survivors = plan.Units.Where(u => u.SideId == plan.Engagement.PlayerSideId && Fights(u) && !OursFar(u, plan) && alive.ContainsKey(u.Tag)).ToList();
            if (survivors.Any(u => !u.Tanker))
                survivors.RemoveAll(u => u.Tanker);
            return survivors;
        }

        // (0.23) How near each enemy group (BattleUnit.GroupId) is to ours now (Survivors), by its
        // nearest unit in `alive`, in nm; none for a group with nothing there, all with nothing of ours. The battle
        // (Game/Battle/BattleSession) keeps the least of it as it goes: Readback.ClosestNm.
        public static Dictionary<int, double> GroupRanges(BattlePlan plan, IReadOnlyDictionary<string, GeoPoint> alive, IReadOnlyList<GeoPoint> ourWing = null)
        {
            var ranges = new Dictionary<int, double>();
            List<GeoPoint> ours = Survivors(plan, alive).Select(u => alive[u.Tag]).ToList();
            if (ours.Count == 0)
                return ranges;
            // A group our carrier's wing is over has come within reach of ours.
            if (ourWing != null)
                ours.AddRange(ourWing);
            foreach (BattleUnit enemy in plan.Units.Where(u => u.SideId != plan.Engagement.PlayerSideId && Fights(u) && alive.ContainsKey(u.Tag)))
            {
                double nm = ours.Min(o => GeoPoint.DistanceNm(o, alive[enemy.Tag]));
                if (!ranges.TryGetValue(enemy.GroupId, out double least) || nm < least)
                    ranges[enemy.GroupId] = nm;
            }
            return ranges;
        }

        // (0.23: only holding groups that haven't fired in 10 minutes count as gone after 30
        // minutes) Whether one of the enemy's units is in the fight by what its group has done: not, after the first EarlyHours,
        // one of a group holding where it is (BattleIntent.Hold: on station, on patrol, on a box; BattleOrders.Intent) that never
        // came within ReachNm of ours (CameWithin, `ranges` being GroupRanges now) and hasn't fired at us for FiredLatelyHours
        // (Readback.LastFiredHours). (0.23: blockade and hunt groups charge what they detect) A group that charges once its
        // side detects us (BattleUnit.Charges: a blockade, a hunt, a port's approaches) is in it once it has charged
        // (Readback.Charged), a holding group till then; with that not read, in it all the same (else one not yet within
        // 40 nm at 30 min would be gone, and the battle end in its charge). Either not read: in it. EnemyGone counts one out of it as
        // gone and Engaged leaves it out, so that the battle's end, the Exit and what fights on agree.
        // (0.25, Battle AI overhaul, package A) With the battle AI on, a holding group its commander has sent at us (Readback.SentAtUs:
        // to close, stand off, shadow, or search for what it lost) is in it as a charged one is.
        public static bool InTheFight(BattleUnit enemy, Readback readback, IReadOnlyDictionary<int, double> ranges) =>
            readback.Hours < EarlyHours || enemy.Intent != BattleIntent.Hold || enemy.Charges && (readback.Charged == null || readback.Charged.Contains(enemy.GroupId))
            || readback.SentAtUs?.Contains(enemy.GroupId) == true
            || readback.LastFiredHours == null || CameWithin(enemy, readback, ranges, ReachNm)
            || readback.LastFiredHours.TryGetValue(enemy.GroupId, out double fired) && readback.Hours - fired < FiredLatelyHours;

        // Whether an enemy unit's group came within `nm` of ours in the battle: as the battle read it (Readback.ClosestNm), or now
        // (`ranges`, GroupRanges); none read, as if it had.
        private static bool CameWithin(BattleUnit enemy, Readback readback, IReadOnlyDictionary<int, double> ranges, double nm) =>
            readback.ClosestNm == null || readback.ClosestNm.TryGetValue(enemy.GroupId, out double read) && read <= nm
            || ranges.TryGetValue(enemy.GroupId, out double now) && now <= nm;

        // (0.23) The enemy's groups out of the fight, holding off (InTheFight), by name in the plan's order, for the battle's log.
        public static List<string> HoldingOff(BattlePlan plan, Readback readback)
        {
            Dry(plan, readback);
            // (Measured from our carrier's wing aloft too, as the end of the battle is.)
            Dictionary<int, double> ranges = GroupRanges(plan, readback.Alive, readback.OurWing);
            return plan.Units.Where(u => u.SideId != plan.Engagement.PlayerSideId && Fights(u) && readback.Alive.ContainsKey(u.Tag) && !readback.Away(u.Tag)
                                         && !InTheFight(u, readback, ranges))
                .Select(u => u.GroupName ?? u.UnitIni).Distinct().ToList();
        }

        // (0.23, airbases in battles; otherwise our own fields would count as our survivors, and any enemy within 110
        // nm of one would keep the battle going) A unit that counts in the fight: not a field (Sim/BattleFields), which has no weapons,
        // never leaves, and holds nothing either side's.
        public static bool Fights(BattleUnit unit) => unit.Kind != BattleUnitKind.Field;

        // (The same of our defences stood by a field up to 300 nm off (BattleUnit.FromField): no part of what the battle's end measures from. The
        // enemy's stay in it, each by its capped reach, Threat.)
        private static bool OursFar(BattleUnit unit, BattlePlan plan) => unit.FromField && unit.SideId == plan.Engagement.PlayerSideId;

        // Whether a land unit can still hurt one of `ours` (each where `alive` has it): our aircraft within its anti-air reach,
        // our ships (not submarines) within its anti-ship reach (Invasions.LandReachNm, by its kind).
        public static bool Threat(BattleUnit land, GeoPoint at, IEnumerable<BattleUnit> ours, IReadOnlyDictionary<string, GeoPoint> alive)
        {
            var (aawNm, asuwNm) = Invasions.LandReachNm(land);
            if (aawNm <= 0 && asuwNm <= 0)
                return false;
            // (A field's defences stood from up to 300 nm off (Battles.PlaceFields) keep a battle going only within ReachNm: a Redut's 248 nm held
            // every battle near an airbase open with nothing else of the enemy left.)
            if (land.FromField)
            {
                aawNm = Math.Min(aawNm, ReachNm);
                asuwNm = Math.Min(asuwNm, ReachNm);
            }
            foreach (BattleUnit our in ours)
            {
                if (!alive.TryGetValue(our.Tag, out GeoPoint p))
                    continue;
                double reach = our.Kind == BattleUnitKind.Aircraft ? aawNm : our.Kind == BattleUnitKind.Ship ? asuwNm : 0;
                if (reach > 0 && GeoPoint.DistanceNm(p, at) <= reach)
                    return true;
            }
            return false;
        }

        // (0.23: Leave's and Settle's parameters were to change in six steps, B2a to B4b) What the
        // battle reads back as it is left (Game/Battle/BattleSession), in one record that Verdict, Engaged, Settle and Leave take;
        // the steps after add to it. `Hours` and `Alive` are needed; anything else left out is as if none was read.
        public sealed class Readback
        {
            // How long it was fought, in hours.
            public double Hours;
            // Where each unit still in it is, by tag; one with no position (never spawned, landed aboard) isn't in it.
            public IReadOnlyDictionary<string, GeoPoint> Alive = new Dictionary<string, GeoPoint>();
            // The units destroyed in it, by tag.
            public ICollection<string> Destroyed = new HashSet<string>();
            // The rounds each unit fired in it, by tag and ammunition.
            public IReadOnlyDictionary<string, Dictionary<string, int>> Fired = new Dictionary<string, Dictionary<string, int>>();
            // (0.17) What each ship afloat has taken in all (0-1), by tag; (0.23) and each field standing the share of its damage
            // points it took (its runway out for it: Battles.Apply).
            public IReadOnlyDictionary<string, double> Damage;
            // (0.22) Weapons still in flight: each one's ammunition and its target's tag.
            public IReadOnlyList<(string Ammo, string TargetTag)> InFlight;
            // (0.22) The enemy's aircraft that aren't campaign units (an air wing's; in flight, not helicopters: AircraftCounts): where
            // they are; (0.23, B2b) their type, carrier and load.
            public IReadOnlyList<Airborne> EnemyAircraft;
            // (Our carrier's own wing, our weapons in flight) For the no-enemy question only (EnemyGone):
            // where our aircraft that aren't campaign units are (a carrier's wing in flight, not helicopters, none going home; the
            // battle's OurWingAloft), and whether a weapon of ours is still in the air or the water.
            public IReadOnlyList<GeoPoint> OurWing;
            public bool OurWeaponsAway;
            // (0.22) Units taken out of it, neither lost nor in it (a land unit with no land under it).
            public ICollection<string> OutOfBattle;
            // (0.25, battle fixes item 2) Of those, the aircraft going home, still flying on the map to their way home
            // (BattleFuel.OutOfBattle): for the Exit's words only (LeaveVerdict.OursFlyingHome).
            public ICollection<string> GoingHome;
            // (0.22) The carriers' aircraft lost and what their magazines gave, in the battle played.
            public IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> WingLost;
            public IReadOnlyDictionary<string, WingDraw> WingUsed;
            // (0.22) The campaign aircraft's fuel left and those gone home at bingo; (0.23, the audit's B1b) one record each, by tag
            // (FlightExit: why it was going home, its fuel share, where it was last, how it left, ran dry), into Battles.Apply.
            public IReadOnlyDictionary<string, FlightExit> Flights;
            // (0.23) Units the other side can't find (B2c: a submarine it holds no live track on, no weapon at it; BattleExit.Hidden):
            // they sit out what is left and don't hold the leave. None read, none.
            public ICollection<string> Hidden = null;
            // (0.23) The enemy units the player's side holds a contact on, by tag: only their distances are told (Settled; the fog,
            // F6). None: no distance told.
            public ICollection<string> Contacts;
            // (From the same contacts read: our ships and aircraft the enemy holds a live track on
            // (TrackedByEnemy), and the enemy's ships the player's side holds identified, with their class's weapon reach at ships and at
            // aircraft when full (KnownReach: what our side knows of them). Either none read: no hold by them (Covered).)
            public ICollection<string> TrackedByEnemy;
            public IReadOnlyDictionary<string, (double AtShipsNm, double AtAirNm)> KnownReach;
            // (0.23: what our units see in a played battle becomes campaign contacts) The enemy units the player's
            // side held a live track on at any time in the battle, by tag: true once identified (NoteSightings). They name the
            // report's enemy (Scoring.SightOf) and become contacts after it (Intel/Detection.BattleSightings). None read: the report
            // from the campaign's intel alone, no contact made.
            public IReadOnlyDictionary<string, bool> Sighted;
            // (0.23: battle positions kept) Where each unit ended the battle, by tag, as read and in the campaign's longitudes
            // (Alive falls back on the starts when the read fails): the groups go on from there (Battles.Apply). None: they stay
            // where the campaign has them.
            public IReadOnlyDictionary<string, GeoPoint> Ended;
            // (0.23, airbases in battles) What each field gave the aircraft it launched, by its tag (Sim/FieldUse): drawn from its
            // base's stocks (Battles.Apply). None: nothing drawn.
            public IReadOnlyDictionary<string, FieldUse> FieldUsed = null;
            // (0.23) The closest each enemy group (BattleUnit.GroupId) came to ours in the battle, in nm
            // (the least of GroupRanges at each look; where it is now counts too). None read: each as if it had come close, none
            // holding off and every aircraft's start capped (EnemyGone).
            public IReadOnlyDictionary<int, double> ClosestNm = null;
            // (0.23) When each enemy group last fired at us, in hours into the battle (a weapon of its in flight); one not
            // in it hasn't. None read: none holds off (InTheFight).
            public IReadOnlyDictionary<int, double> LastFiredHours = null;
            // (0.23: blockade and hunt groups charge what they detect) The enemy groups (GroupId) that have charged (the
            // mission's trigger fired: its side found one of ours). None read: each that may charge as if it had (InTheFight).
            public ICollection<int> Charged = null;
            // (0.25, Battle AI overhaul, package A) The enemy groups (GroupId) the battle AI's commander has sent at us (Core/BattleAI:
            // CommanderMemory.Engaged), in the fight as a charged group (InTheFight). None (the classic AI, or not read): none.
            public ICollection<int> SentAtUs = null;
            // ((0.25, package I) The ships the battle AI sent home damaged and their escorts still with them, by tag
            // (Core/BattleAI/Detachments): their task force goes on from where its main body ended (Battles.KeepPositions). None: none.)
            public ICollection<string> SentHome = null;
            // ((0.25, Battle AI package L2) The landings the battle AI turned home for good (GroupId, why: Core/BattleAI
            // GroupMemory.TurnedHome): their campaign task gives the beach up (Battles.TurnBack). None: none.)
            public IReadOnlyDictionary<int, string> TurnedBack = null;
            // ((Rework SAR) The life rafts picked up in it, in the order the game made the pick-ups, and those still holding
            // people as it is left (Game/Battle/BattleSession.Rescue): into the plan (Leave) for Sim/Rescues. None read: no rescue credited.)
            public IReadOnlyList<RaftPickup> Rescues = null;
            public IReadOnlyList<RaftAdrift> Adrift = null;
            // ((Rework SAR) Each side's survivors picked up as the game counts them (its task forces' _survivorsResqued since the
            // battle began). None read: the pick-ups' own sum.)
            public int? GameRescuedOurs = null, GameRescuedTheirs = null;
            // ((1.0.1 package 5, item 14) Of those, the survivors of neutral rafts each side picked up: no
            // reward (Rescues.TotalOf takes them off).)
            public int NeutralRescuedOurs, NeutralRescuedTheirs;
            // ((Allied battle AI, package 4) In a battle with an allied side, who the game credits each unit destroyed in it to, by tag: true the
            // allies, false the player's own taskforce (BattlePlan.KilledByAllies, Leave). None read (no allied side): null.)
            public IReadOnlyDictionary<string, bool> KilledByAllies = null;
            // (The aircraft with no campaign tag brought down, by host deck and type:
            // BattlePlan.WingKilledBy.)
            public IReadOnlyDictionary<(string HostTag, string UnitIni), (int Allies, int His)> WingKilledBy = null;
            // ((1.0.3, B12) What the ships' own helicopters (no campaign tag) fired, by their ship's tag: BattlePlan.DeckFired, for the kill
            // credit only. Null: none read.)
            public IReadOnlyDictionary<string, Dictionary<string, int>> DeckFired = null;

            // Not in what is left of it: destroyed, taken out of it, or hidden.
            internal bool Away(string tag) => Destroyed?.Contains(tag) == true || OutOfBattle?.Contains(tag) == true || Hidden?.Contains(tag) == true;

            // The same with `destroyed` destroyed (Settle: some by the weapons in flight), those no longer anywhere.
            internal Readback After(ICollection<string> destroyed)
            {
                var after = (Readback)MemberwiseClone();
                after.Destroyed = destroyed;
                after.Alive = Alive.Where(a => !destroyed.Contains(a.Key)).ToDictionary(a => a.Key, a => a.Value);
                return after;
            }

            // The same with only `hidden` hidden (Verdict: what ours hidden would hold if they weren't).
            internal Readback Hiding(ICollection<string> hidden)
            {
                var seen = (Readback)MemberwiseClone();
                seen.Hidden = hidden;
                return seen;
            }
        }

        // (0.23, the audit's B2c: a submarine the other side holds no contact on, with no weapon
        // aimed at it, sits out, for both sides) What the other side's plotting table holds of one of the battle's units
        // (Game/Battle/BattleSession.Sightings, one read of both sides' tables, which the sightings watcher reuses: NoteSightings):
        // a track on it (Held), gone stale (Stale: the game's own "Track stale", which its AI no longer goes for nor its
        // UnitDetected condition counts), identified; and whether a weapon in flight goes for it (Targeted).
        public sealed class Sighting
        {
            public bool Held, Stale, Identified, Targeted;
            // A live track on it: what the other side can go for.
            public bool Tracked => Held && !Stale;
        }

        // (0.23, B2c) The units the other side can't find (Readback.Hidden): each submarine, ours or the enemy's (its kind, or a ship
        // the catalogue has as one, as AutoResolve takes them), it holds no live track on (Sighting.Tracked; a stale one is lost)
        // and no weapon in flight goes for. One not read (no sighting: not found in the battle) isn't hidden; none read
        // (`sightings` null: the game's members missing or the read failed), none, as before.
        public static HashSet<string> Hidden(BattlePlan plan, IUnitCatalog catalog, IReadOnlyDictionary<string, Sighting> sightings)
        {
            if (sightings == null)
                return null;
            bool Submarine(BattleUnit u) => u.Kind == BattleUnitKind.Submarine || u.Kind == BattleUnitKind.Ship && catalog?.IsSubmarine(u.UnitIni) == true;
            return new HashSet<string>(plan.Units.Where(u => Submarine(u) && sightings.TryGetValue(u.Tag, out Sighting seen) && !seen.Tracked && !seen.Targeted)
                                           .Select(u => u.Tag));
        }

        // (0.23) The battle's sightings watcher (Game/Battle/BattleSession, at each look, from the same contacts read):
        // into `sighted` (Readback.Sighted), each enemy unit the player's side holds a live track on now (Sighting.Tracked: one gone
        // stale was noted while it was live), identified once identified at any look. Not a field: the other side's are on its
        // plot from the start. None read, nothing.
        public static void NoteSightings(BattlePlan plan, IReadOnlyDictionary<string, Sighting> sightings, Dictionary<string, bool> sighted)
        {
            if (sightings == null)
                return;
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId != plan.Engagement.PlayerSideId && Fights(u)))
                if (sightings.TryGetValue(unit.Tag, out Sighting seen) && seen.Tracked)
                    sighted[unit.Tag] = seen.Identified || sighted.TryGetValue(unit.Tag, out bool was) && was;
        }

        // ((A salvo fired from 120 nm, settled at the exit, and the leave free before the reply) Our ships
        // and aircraft the enemy's plotting table holds a live track on (Readback.TrackedByEnemy), from the one contacts read; not our
        // submarines (no weapon reach below is told against them) nor land units. None read, none.
        public static HashSet<string> TrackedByEnemy(BattlePlan plan, IUnitCatalog catalog, IReadOnlyDictionary<string, Sighting> sightings)
        {
            if (sightings == null)
                return null;
            return new HashSet<string>(plan.Units.Where(u => u.SideId == plan.Engagement.PlayerSideId && Fights(u)
                                                             && (u.Kind == BattleUnitKind.Aircraft || u.Kind == BattleUnitKind.Ship && catalog?.IsSubmarine(u.UnitIni) != true)
                                                             && sightings.TryGetValue(u.Tag, out Sighting seen) && seen.Tracked)
                                                 .Select(u => u.Tag));
        }

        // (TACTICAL-1) The enemy's ships the player's side holds identified (a track, stale or live: their class is known to it), with
        // their class's own weapons' reach at ships and its SAMs' at aircraft, full, as the battle AI takes an identified contact's
        // (BattleAI.BattlePictures.WeaponReachOf, AawReachOf). Not submarines nor aircraft (these hold the leave within ReachNm as
        // ever). None read, none.
        public static Dictionary<string, (double AtShipsNm, double AtAirNm)> KnownReach(BattlePlan plan, IUnitCatalog catalog, IReadOnlyDictionary<string, Sighting> sightings)
        {
            if (sightings == null || catalog == null)
                return null;
            var known = new Dictionary<string, (double, double)>();
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId != plan.Engagement.PlayerSideId && u.Kind == BattleUnitKind.Ship && !catalog.IsSubmarine(u.UnitIni)))
                if (!known.ContainsKey(unit.Tag) && sightings.TryGetValue(unit.Tag, out Sighting seen) && seen.Held && seen.Identified)
                    known[unit.Tag] = (BattleAI.BattlePictures.WeaponReachOf(catalog, unit.UnitIni), BattleAI.BattlePictures.AawReachOf(catalog, unit.UnitIni));
            return known;
        }

        // (TACTICAL-1; the owner's pick: "hold the leave while a unit of yours is inside an enemy group's known weapon reach and its side
        // holds a track on it") Whether `enemy` holds the leave on `our`, `nm` apart, by its reach: our unit tracked by its side, it
        // identified by ours, and our unit within its weapons' reach at that kind (Readback.KnownReach). Added to the ReachNm rule
        // (Engaged), the first half hour and its GoneNm kept as they are.
        public static bool Covered(BattleUnit our, BattleUnit enemy, double nm, Readback readback)
        {
            if (readback.TrackedByEnemy?.Contains(our.Tag) != true || readback.KnownReach == null || enemy == null
                || !readback.KnownReach.TryGetValue(enemy.Tag, out var reach))
                return false;
            double r = our.Kind == BattleUnitKind.Aircraft ? reach.AtAirNm : reach.AtShipsNm;
            return r > 0 && nm <= r + 1e-9;
        }

        // (0.23, the audit's B2b: enemy carrier aircraft in reach fight as themselves) One of the
        // enemy's aircraft that aren't campaign units, in flight (Readback.EnemyAircraft): where it is, its type, its carrier's tag
        // (its home base's; null for none), and what it carries by ammunition (null when not read: armed as its carrier's wing
        // would be against this enemy, WeaponExchange.AirWingLoadout).
        public sealed class Airborne
        {
            public GeoPoint Position;
            public string UnitIni, CarrierTag;
            public IReadOnlyDictionary<string, int> Weapons;
        }

        // (0.23, the audit's B2a) Units in reach of each other as a battle is left
        // (Engaged): ours and the enemy's, chained through the other side. When leaving isn't free, each group fights on from where
        // it is: from the band of its nearest pair (FirstBand, WeaponExchange.BandNm's index: (0.26, step 6) of the five, 100/40/25/12/3), one band after the first half hour,
        // down to close range in it. (B2b) The enemy's aircraft that aren't campaign units in it (Aircraft) fight as themselves.
        public sealed class Group
        {
            public readonly List<string> Ours = new List<string>(), Theirs = new List<string>();
            public readonly List<Airborne> Aircraft = new List<Airborne>();
            // Its nearest pair that holds the leave (not the objective's troops at the beach), and how far apart; EnemyTag null for
            // one of the enemy's aircraft that isn't a campaign unit.
            public string OurTag, EnemyTag;
            public double Nm;
            public int FirstBand, Bands;
            public IEnumerable<string> Tags => Ours.Concat(Theirs);
        }

        public sealed class Result
        {
            public readonly HashSet<string> Destroyed = new HashSet<string>();
            public readonly Dictionary<string, Dictionary<string, int>> Fired = new Dictionary<string, Dictionary<string, int>>();
            public double Hours;
            // Left while the enemy was still at us, and what that came to (0.23: "withdrew under fire: 2 of ours fought one round at
            // 34 nm", SettledText); null when it was left as it was.
            public string Settled;
            // ((1.0.4) Settled as left to the allied commanders (LeftToAllies): not his withdrawal under fire.)
            public bool ToAllies;
            // (0.23: its "N more destroyed" counted every aircraft of a wing, a carrier sunk in it too; now like the report, per
            // side) What was fought on cost each side, as the battle report counts it (CountLosses).
            public readonly Losses OursLost = new Losses(), TheirsLost = new Losses();
            // Ships hit but afloat: what they have taken in all (0-1), by tag, as they left the battle (kept on them).
            public readonly Dictionary<string, double> Damage = new Dictionary<string, double>();
            // Carriers' aircraft lost (0.22: taken off their wings and scored), in the battle played and the part auto-resolved
            // (AutoResolve.Outcome.AirWingLost); and what their magazines gave (by carrier tag: Outcome.WingUsed).
            public readonly List<(string SideId, string CarrierTag, string UnitIni)> AirWingLost = new List<(string, string, string)>();
            public readonly Dictionary<string, WingDraw> WingUsed = new Dictionary<string, WingDraw>();
            // (0.22) Weapons still in flight as it was left, resolved against their targets: the enemy's at ours and ours at
            // the enemy's, how many of each hit, and the units they destroyed.
            public int EnemyInFlight, EnemyHits, OursInFlight, OurHits, OursLostInFlight, TheirsLostInFlight;
            // (0.26, auto-resolve step 4) What was settled after the part played, salvo by salvo: the weapons in flight (WeaponExchange.InFlight)
            // and each group fought on (WeaponExchange.Resolve), one log (ExchangeLog.Append); and the part played, its hours and losses as
            // read (Played), for the report (Battles.Apply, BattleLogs.Store). Null when nothing was settled: left as it was.
            public ExchangeLog Log;
            public Played Played;
        }

        // (0.26, auto-resolve step 4: the report of a battle left early lists what happened while the player played (losses from
        // the debrief) and then the salvo table for the auto-resolved remainder) The part played of a battle left: how long, and the units
        // and carriers' aircraft the debrief read lost in it (Readback.Destroyed, WingLost).
        public sealed class Played
        {
            public double Hours;
            public readonly HashSet<string> Lost = new HashSet<string>();
            public readonly List<(string SideId, string CarrierTag, string UnitIni)> WingLost = new List<(string, string, string)>();
        }

        // (0.23: like the report, per side) A side's losses by kind (Result.OursLost): "11 aircraft and 1 ship", "none".
        public sealed class Losses
        {
            public int Aircraft, Ships, Land;
            public int Count => Aircraft + Ships + Land;

            public override string ToString()
            {
                var parts = new List<string>();
                if (Aircraft > 0)
                    parts.Add($"{Aircraft} aircraft");
                if (Ships > 0)
                    parts.Add($"{Ships} ship{(Ships == 1 ? "" : "s")}");
                if (Land > 0)
                    parts.Add($"{Land} land unit{(Land == 1 ? "" : "s")}");
                return parts.Count == 0 ? "none" : parts.Count == 1 ? parts[0] : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[parts.Count - 1]}";
            }
        }

        // Leaving the battle: settle it (Settle), put the result into the campaign (Battles.Apply), and when the enemy was still at
        // us say what that came to, in the messages and on the battle report. (0.22) The aircraft's fuel left and those gone home at
        // bingo go to Battles.Apply; (0.23, B1b) one record each (Readback.Flights); (0.23) and where each unit was as it was left,
        // whatever was settled after (Readback.Ended), and what each field gave (Readback.FieldUsed); (0.23) and what our
        // side saw of the enemy in it (Readback.Sighted).
        public static Result Leave(CampaignSim sim, BattlePlan plan, Readback readback)
        {
            Result result = Settle(plan, readback, sim.Catalog);
            // ((Rework SAR) The battle's rafts into its plan, read once its losses are applied (Sim/Rescues; Awards' citation and points).)
            plan.Rescues.Clear();
            plan.Rescues.AddRange(readback.Rescues ?? new List<RaftPickup>());
            plan.Adrift.Clear();
            plan.Adrift.AddRange(readback.Adrift ?? new List<RaftAdrift>());
            plan.GameRescuedOurs = readback.GameRescuedOurs;
            plan.GameRescuedTheirs = readback.GameRescuedTheirs;
            plan.NeutralRescuedOurs = readback.NeutralRescuedOurs;
            plan.NeutralRescuedTheirs = readback.NeutralRescuedTheirs;
            // ((Allied battle AI, package 4) Whose kills the game says they were, for the player's awards (Sim/Awards).)
            plan.KilledByAllies = readback.KilledByAllies;
            plan.WingKilledBy = readback.WingKilledBy;
            // ((1.0.3, B12) The ships' own helicopters' rounds, for whose kills they were (Recaps.Count, Awards.Credit).)
            plan.DeckFired = readback.DeckFired;
            // (Left under fire, known before the result is applied (the report's Settled is written only after it).)
            // ((1.0.4) Not when it was left to the allied commanders: they fought it out, and the report's outcome says who holds the sea.)
            plan.LeftUnderFire = result.Settled != null && !result.ToAllies;
            // (0.25, audit F30) The report this battle wrote, found by its engagement as AirlinersDown and Invasions do: comparing
            // the count before and after missed it once Battles.Keep was trimming to ReportsKept (the count stayed the same), so
            // "withdrew under fire" and the weapons-in-flight line never reached the report in a long campaign. Only a report
            // that wasn't the newest before Apply, so nothing older is ever written to.
            BattleReport last = sim.State.Reports.LastOrDefault();
            sim.Battles.Apply(plan, result.Destroyed, result.Hours, result.Fired, damage: result.Damage, airWingLost: result.AirWingLost, wingUsed: result.WingUsed,
                              flights: readback.Flights, ended: readback.Ended, fieldUsed: readback.FieldUsed,
                              sighted: readback.Sighted, sentHome: readback.SentHome, turnedBack: readback.TurnedBack, log: result.Log, played: result.Played);
            BattleReport report = sim.State.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id);
            if (ReferenceEquals(report, last))
                report = null;
            if (result.EnemyInFlight + result.OursInFlight > 0)
            {
                string Of(int n, int hits, string whose) => $"{n} {whose} weapon{(n == 1 ? "" : "s")} in flight, {(hits == 0 ? "none" : $"{hits}")} hit";
                var parts = new List<string>();
                if (result.EnemyInFlight > 0)
                    parts.Add(Of(result.EnemyInFlight, result.EnemyHits, "enemy"));
                if (result.OursInFlight > 0)
                    parts.Add(Of(result.OursInFlight, result.OurHits, "of our"));
                string text = string.Join("; ", parts);
                if (report != null)
                    report.InFlight = text;
                // (Ours and the enemy's lost to them told apart.)
                string Lost(int n, string whose) => $"{n} {whose} unit{(n == 1 ? "" : "s")} lost to them";
                var lost = new List<string>();
                if (result.OursLostInFlight > 0)
                    lost.Add(Lost(result.OursLostInFlight, "of our"));
                if (result.TheirsLostInFlight > 0)
                    lost.Add(Lost(result.TheirsLostInFlight, "enemy"));
                sim.State.Tell(plan.Engagement.PlayerSideId,
                    $"As we left the battle: {text}{(lost.Count > 0 ? $" ({string.Join(", ", lost)})" : "")}.",
                    MessageKind.Battle, MessageLevel.Notice, plan.Engagement.Point);
            }
            if (result.Settled != null)
            {
                if (report != null)
                    report.Settled = result.Settled;
                sim.State.Tell(plan.Engagement.PlayerSideId, Told(result), MessageKind.Battle, MessageLevel.Notice, plan.Engagement.Point);
            }
            return result;
        }

        // (0.23) The message on leaving with the enemy still at us: "We withdrew under fire: 2 of ours fought one round at 34 nm;
        // we lost 1 ship, the enemy 7 aircraft." It said "the rest of the battle was auto-resolved" even when nothing was (held only
        // by an air wing's aircraft; B2b: those fight now, so something always does). (0.23: like the report, per side)
        // Each side's losses as the report counts them (Result.OursLost); it said "12 more units lost on both sides".
        public static string Told(Result result) =>
            $"We {result.Settled}" + (result.OursLost.Count + result.TheirsLost.Count == 0 ? ", with no further losses." : $"; {LossesText(result)}.");

        // "we lost 1 ship, the enemy 7 aircraft" (Told, and the battle's log).
        public static string LossesText(Result result) => $"we lost {result.OursLost}, the enemy {result.TheirsLost}";

        // (0.23) The battle report's line for a leave (BattleReport.Settled; Report/BattleReportViewModel): since 0.23 a sentence of
        // its own ("withdrew under fire: ..."); one saved before ("left after 12 min", with no colon) had the rest auto-resolved.
        public static string ReportLine(string settled) =>
            settled == null ? null : settled.Contains(":") ? settled : $"{settled}, the rest auto-resolved";

        // The closest an enemy unit still in the battle is to one of ours (`alive`: surviving units by tag, where they
        // are); null when a side has none there. (0.22) A land unit, either side's, only while it
        // can hurt what the other side has left (Threat); one of the enemy's that can is at us whatever the distance (LandAtUs).
        public static double? Closest(BattlePlan plan, IReadOnlyDictionary<string, GeoPoint> alive)
        {
            string player = plan.Engagement.PlayerSideId;
            var ours = new List<GeoPoint>();
            var theirs = new List<GeoPoint>();
            List<BattleUnit> living = plan.Units.Where(u => Fights(u) && !OursFar(u, plan) && alive.ContainsKey(u.Tag)).ToList();
            foreach (BattleUnit unit in living)
            {
                GeoPoint at = alive[unit.Tag];
                if (unit.Kind == BattleUnitKind.Land && !Threat(unit, at, living.Where(u => (u.SideId == player) != (unit.SideId == player)), alive))
                    continue;
                (unit.SideId == player ? ours : theirs).Add(at);
            }
            if (ours.Count == 0 || theirs.Count == 0)
                return null;
            return ours.Min(o => theirs.Min(t => GeoPoint.DistanceNm(o, t)));
        }

        // Whether leaving the battle now ends it as it is (0.22.1: disengaging without the auto-resolve; players had been left
        // with no way to tell when they could): the one rule both the exit (Settle) and the battle's own alerts and Exit
        // confirmation (Game/Battle/BattleSession) go by, so they never disagree.
        public sealed class LeaveVerdict
        {
            // Leaving now ends it as it is.
            public bool Free;
            // Every enemy sunk, shot down or drawn off (EnemyGone), none of its aircraft that aren't campaign units in reach.
            public bool EnemyGone;
            // Still in its first EarlyHours: the minutes of it left.
            public bool Early;
            public double EarlyMinutesLeft;
            // (0.23) How near the enemy holds the leave now: GoneNm in the first EarlyHours, ReachNm after.
            public double WithinNm;
            // The nearest enemy and our unit nearest it (as Closest counts them), and how far apart (null when a side has none
            // there); EnemyTag null for one of its aircraft that isn't a campaign unit.
            public double? Nm;
            public string EnemyTag, OurTag;
            // One of its land units can still hurt one of ours, however far (LandAtUs); (0.23) the one of ours nearest such a land
            // unit that can hurt it (the Exit names it).
            public bool Shore;
            public string ShoreTag;
            // Nothing of ours is left in the battle (destroyed or out of it): free, nothing to settle. (0.25, battle fixes item 2)
            // OursFlyingHome: some of ours are still on the map, aircraft going home (Readback.GoingHome), the Exit
            // saying so rather than "nothing of ours".
            public bool NothingOfOurs, OursFlyingHome;
            // (Held only by an enemy ship whose known weapon reach covers one of ours its side tracks
            // (Covered), nothing within WithinNm: that pair, the nearest such (the Exit names them).)
            public bool Covered;
            // ((1.0.1 package 5, item 18) Held by an enemy unit attacking ours from beyond WithinNm (Engaged's AttackingUs): that pair in the Cover fields.)
            public bool Attacking;
            public string CoverEnemyTag, CoverOurTag;
            public double CoverNm;
            // Within ReachNm, or a land unit at us: the enemy is still at us. (TACTICAL-1) Or its weapons' reach is, Covered.
            public bool InReach => Nm != null && Nm <= ReachNm || Shore || Covered || Attacking;
            // (0.23, the audit's B2a) What fights on if left now (Engaged; none when free), and how many of ours; (B2b) how many of the
            // enemy's aircraft that aren't campaign units (B2a held the leave by them without fighting them: "nothing more was fought").
            public List<Group> Groups = new List<Group>();
            public int OursFighting => Groups.Sum(g => g.Ours.Count);
            public int AircraftFighting => Groups.Sum(g => g.Aircraft.Count);
            // (0.23, the audit's B2c) Free, though units of ours the enemy can't find (Readback.Hidden) are in reach of it: they slip
            // away, the nearest first (the Exit names it).
            public List<string> SlippingAway = new List<string>();
            // ((1.0.4) The battle is the allied commanders' now: LeftToAllies. Its groups then fight on to close range, as an early leave's.)
            public bool ToAllies;
        }

        // ((1.0.4: in Career the player can exit a battle he has nothing left to do in, because the AI is fighting
        // it, also when he is out of it) The battle is the allied commanders' now:
        // units of his side under other commanders (BattleUnit.Allied) still fight (a group holds the leave), and no unit of his own command
        // is in any of those groups: sunk, gone from the battle, flying home, or out of reach of the enemy and not attacked. Engaged's own
        // rule, so that the battle's question, the Exit and the settling agree. Never with the leave free (nothing fights on) nor in a battle
        // with no allies.
        public static bool LeftToAllies(BattlePlan plan, LeaveVerdict verdict)
        {
            if (plan?.Engagement == null || verdict == null || verdict.Free || verdict.Groups.Count == 0)
                return false;
            string player = plan.Engagement.PlayerSideId;
            var own = new HashSet<string>(plan.Units.Where(u => u.SideId == player && !u.Allied).Select(u => u.Tag));
            return plan.Units.Any(u => u.SideId == player && u.Allied) && !verdict.Groups.Any(g => g.Ours.Any(own.Contains));
        }

        // ((1.0.4) Whether the battle asks him to leave it to the allies, and why: nothing of his command is left in it (at any time), or
        // what is left is out of the fight. The second only after the first EarlyHours, or once his command has been in the fight
        // (`wasInTheFight`: a group held one of his at an earlier look): the first half hour is his to close in.)
        public enum AlliedLeave
        {
            No,
            NothingLeft,
            OutOfTheFight,
        }

        public static AlliedLeave LeaveToAllies(BattlePlan plan, Readback readback, LeaveVerdict verdict, bool wasInTheFight)
        {
            if (verdict == null || !verdict.ToAllies)
                return AlliedLeave.No;
            string player = plan.Engagement.PlayerSideId;
            bool left = plan.Units.Any(u => u.SideId == player && !u.Allied && Fights(u) && !OursFar(u, plan) && readback.Alive.ContainsKey(u.Tag) && !readback.Away(u.Tag));
            return !left ? AlliedLeave.NothingLeft : readback.Hours >= EarlyHours || wasInTheFight ? AlliedLeave.OutOfTheFight : AlliedLeave.No;
        }

        // ((1.0.4) Whether a unit of his own command is in the fight now: in one of the groups that hold the leave.)
        public static bool OwnInTheFight(BattlePlan plan, LeaveVerdict verdict)
        {
            if (plan?.Engagement == null || verdict == null || verdict.Free)
                return false;
            string player = plan.Engagement.PlayerSideId;
            var own = new HashSet<string>(plan.Units.Where(u => u.SideId == player && !u.Allied).Select(u => u.Tag));
            return verdict.Groups.Any(g => g.Ours.Any(own.Contains));
        }

        private static readonly IReadOnlyList<Airborne> NoAircraft = new List<Airborne>();

        // (0.23, the audit's B2b) The enemy's aircraft that aren't campaign units (Readback.EnemyAircraft), each standing in as an
        // aircraft of the enemy's under a tag no unit has (AloftTag and its index), and where every unit and each of them is: Verdict
        // and Engaged pair them as its units.
        private const string AloftTag = "\u0001aloft ";

        private static (List<(BattleUnit Unit, Airborne Aircraft)> Aloft, Dictionary<string, GeoPoint> At) Aloft(BattlePlan plan, Readback readback)
        {
            var at = readback.Alive.ToDictionary(a => a.Key, a => a.Value);
            var aloft = new List<(BattleUnit, Airborne)>();
            IReadOnlyList<Airborne> aircraft = readback.EnemyAircraft ?? NoAircraft;
            for (int i = 0; i < aircraft.Count; i++)
            {
                var unit = new BattleUnit { Tag = AloftTag + i, SideId = plan.Engagement.EnemySideId, UnitIni = aircraft[i].UnitIni, Kind = BattleUnitKind.Aircraft };
                at[unit.Tag] = aircraft[i].Position;
                aloft.Add((unit, aircraft[i]));
            }
            return (aloft, at);
        }

        // A side with nothing left in the battle (every unit destroyed or taken out of it): free, as Settle has nothing to settle then.
        public static LeaveVerdict Verdict(BattlePlan plan, Readback readback)
        {
            Dry(plan, readback);
            string player = plan.Engagement.PlayerSideId;
            double hours = readback.Hours;
            bool early = hours < EarlyHours;
            // ((1.0.1 package 5, item 18) Within ReachNm at any time: only what is close, or attacking us, fights on (Engaged).)
            var verdict = new LeaveVerdict { Early = early, EarlyMinutesLeft = Math.Max(0, (EarlyHours - hours) * 60), WithinNm = ReachNm };
            // ((Rework G8) A SEAL insertion is left freely: nothing fights on without the player.)
            if (plan.Engagement.Insertion != null)
            {
                verdict.Free = true;
                return verdict;
            }
            ICollection<string> destroyed = readback.Destroyed ?? new HashSet<string>();
            IReadOnlyDictionary<string, GeoPoint> alive = readback.Alive;
            List<BattleUnit> remaining = plan.Units.Where(u => Fights(u) && !OursFar(u, plan) && !destroyed.Contains(u.Tag) && readback.OutOfBattle?.Contains(u.Tag) != true).ToList();
            if (!remaining.Any(u => u.SideId == player) || !remaining.Any(u => u.SideId != player))
            {
                verdict.Free = true;
                verdict.EnemyGone = remaining.Any(u => u.SideId == player);
                verdict.NothingOfOurs = !verdict.EnemyGone;
                verdict.OursFlyingHome = verdict.NothingOfOurs && readback.GoingHome != null
                    && plan.Units.Any(u => u.SideId == player && readback.GoingHome.Contains(u.Tag) && !destroyed.Contains(u.Tag));
                return verdict;
            }
            // The nearest pair, as Closest counts them: a land unit, either side's, only while it can hurt the other side; the
            // enemy's aircraft that aren't campaign units (an air wing's strike inbound) against ours, as before 0.22.1 (below).
            var (ours, theirs, oursCounting, theirsCounting) = Sides(plan, readback);
            foreach (BattleUnit our in oursCounting)
                foreach (BattleUnit enemy in theirsCounting)
                {
                    // (0.23) One of our land units only with an enemy it can reach, as Engaged pairs them.
                    if (our.Kind == BattleUnitKind.Land && !Threat(our, alive[our.Tag], new[] { enemy }, alive))
                        continue;
                    double nm = GeoPoint.DistanceNm(alive[our.Tag], alive[enemy.Tag]);
                    if (verdict.Nm == null || nm < verdict.Nm)
                        (verdict.Nm, verdict.EnemyTag, verdict.OurTag) = (nm, enemy.Tag, our.Tag);
                }
            // (0.23, B2b) As Engaged pairs them: with one of our land units only within its reach of them (before, with any of ours).
            var (aloft, at) = Aloft(plan, readback);
            foreach (BattleUnit our in ours)
                foreach (var (standIn, _) in aloft)
                {
                    if (our.Kind == BattleUnitKind.Land && !Threat(our, at[our.Tag], new[] { standIn }, at))
                        continue;
                    double nm = GeoPoint.DistanceNm(at[our.Tag], at[standIn.Tag]);
                    if (verdict.Nm == null || nm < verdict.Nm)
                        (verdict.Nm, verdict.EnemyTag, verdict.OurTag) = (nm, null, our.Tag);
                }
            verdict.ShoreTag = ShoreHeld(ours, theirs, alive);
            verdict.Shore = verdict.ShoreTag != null;
            // The enemy gone: nothing is at us any more, however early; (0.22.1) not while one of its aircraft that isn't a
            // campaign unit is in reach (a carrier's strike 20 nm out was escaped, its ships beyond 130 nm).
            // (0.23: and a holding group that stays off is gone, InTheFight.)
            verdict.EnemyGone = !ours.Any(o => aloft.Any(a => GeoPoint.DistanceNm(at[o.Tag], at[a.Unit.Tag]) <= ReachNm)) && EnemyGone(plan, readback);
            // (0.23: a P-3 left early in the battle was lost to fighters 130 nm off and flying away) Free too with nothing of the enemy within WithinNm: ReachNm after the first half hour, as before, and GoneNm
            // within it (before, only with the enemy gone). (B2a) That is: no group in reach of each other (Engaged; enemy shore
            // defences pair with what they can reach, however far), so that Settle fights exactly what holds the leave. (B2b)
            // Its aircraft that aren't campaign units within WithinNm are in the groups: B2a held the leave by them apart, and
            // fought nothing when nothing else was in reach.
            if (!verdict.EnemyGone)
                verdict.Groups = Engaged(plan, readback);
            verdict.Free = verdict.EnemyGone || verdict.Groups.Count == 0;
            // (Held with nothing within WithinNm and no shore defence at us: by an enemy ship's known
            // weapon reach (Covered in Engaged), its nearest group's pair named.)
            // ((1.0.1 package 5, item 18) Now: by an enemy unit attacking us from beyond it (AttackingUs in Engaged), named as Covered's was.)
            if (!verdict.Free && !verdict.Shore && !(verdict.Nm <= verdict.WithinNm))
            {
                Group nearest = verdict.Groups.OrderBy(g => g.Nm).First();
                (verdict.Attacking, verdict.CoverEnemyTag, verdict.CoverOurTag, verdict.CoverNm) = (true, nearest.EnemyTag, nearest.OurTag, nearest.Nm);
            }
            // (0.23, the audit's B2c) Hidden units sit out on both sides (Sides). Free only because
            // ours are (a submarine 25 nm from the enemy's escorts, which hold no track on it): those that would hold the leave
            // otherwise slip away, and the Exit says so ("No enemy within 40 nm" was untrue of them). EnemyGone still counts the
            // enemy's hidden ones: they are still there (the leave is free all the same, no group holding it).
            if (verdict.Free && !verdict.EnemyGone && readback.Hidden != null)
            {
                var oursHidden = new HashSet<string>(plan.Units.Where(u => u.SideId == player && readback.Hidden.Contains(u.Tag)).Select(u => u.Tag));
                if (oursHidden.Count > 0)
                    verdict.SlippingAway = Engaged(plan, readback.Hiding(readback.Hidden.Where(t => !oursHidden.Contains(t)).ToList()))
                        .OrderBy(g => g.Nm).SelectMany(g => new[] { g.OurTag }.Concat(g.Ours)).Where(oursHidden.Contains).Distinct().ToList();
            }
            // ((1.0.4) Left to the allied commanders: their groups fight it out to close range, as an early leave's do, not one round: he
            // leaves a fight that goes on, he does not break one off.)
            verdict.ToAllies = LeftToAllies(plan, verdict);
            if (verdict.ToAllies)
                foreach (Group group in verdict.Groups)
                    group.Bands = WeaponExchange.BandNm.Length - group.FirstBand;
            return verdict;
        }

        // Our units and the enemy's in the battle (a position in `alive`; not destroyed, taken out of it or hidden: Readback.Away),
        // and those of each that count for the reach (as Closest: a land unit, either side's, only while it can hurt the other side).
        private static (List<BattleUnit> Ours, List<BattleUnit> Theirs, List<BattleUnit> OursCounting, List<BattleUnit> TheirsCounting) Sides(
            BattlePlan plan, Readback readback)
        {
            string player = plan.Engagement.PlayerSideId;
            IReadOnlyDictionary<string, GeoPoint> alive = readback.Alive;
            List<BattleUnit> living = plan.Units.Where(u => Fights(u) && !OursFar(u, plan) && alive.ContainsKey(u.Tag) && !readback.Away(u.Tag)).ToList();
            List<BattleUnit> ours = living.Where(u => u.SideId == player).ToList(), theirs = living.Where(u => u.SideId != player).ToList();
            List<BattleUnit> Counting(List<BattleUnit> side, List<BattleUnit> other) =>
                side.Where(u => u.Kind != BattleUnitKind.Land || Threat(u, alive[u.Tag], other, alive)).ToList();
            return (ours, theirs, Counting(ours, theirs), Counting(theirs, ours));
        }

        // (0.23: units were lost on leaving when the enemy was out of range, a sub and four P-3s against ships 150 nm off,
        // held by a helicopter; the audit's B2a) Who fights on when leaving isn't free, in groups: pairs of ours and the enemy's within R of each other (GoneNm
        // in the first EarlyHours, ReachNm after: Verdict's WithinNm), chained through the other side. A land unit pairs only
        // with what it can reach (Threat): an enemy one however far (LandAtUs), one of ours within R. At the beach
        // (Landing.Beach) the target's own land units (Objective) join the group of ours within R of them whatever they can
        // reach: they are what that battle is for (as EnemyGone counts them); with nothing else there they don't hold the
        // leave, so no group of their own, nor set its band. Each group fights from the band of its nearest pair (BandOf; the
        // closest any of its pairs needs, one held by a land unit's reach being in none farther out than that reach): one band
        // after the first half hour (one round, 30 min), down to close range in it. Everything else leaves as it is:
        // units far off, units with no position in the battle (never spawned, landed aboard), those taken out of it and hidden
        // ones (Readback.Away). (B2b) The enemy's aircraft that aren't campaign units
        // (Readback.EnemyAircraft) pair, chain and set a band as its aircraft do (Group.Aircraft), and fight as themselves (Settle):
        // B2a held the leave by them without fighting them. Those whose carrier pairs too don't: its wing stands for them; (0.23,
        // only on an early leave) after the first EarlyHours no wing flies, and they do, without setting the band. In the
        // plan's order, so that each group's seed is the same every time. (0.23) Nor an enemy group
        // holding off (InTheFight), which EnemyGone counts as gone: it is out of the fight for both (it pairs with nothing but a
        // tanker of ours then, never within ReachNm of the rest).
        // ((Item 18) An enemy unit already attacking ours: its group fired at us within FiredLatelyHours (Readback.LastFiredHours, a missile or
        // torpedo still in flight at us among those). Not read: none.)
        public static bool AttackingUs(BattleUnit enemy, Readback readback) =>
            readback.LastFiredHours != null && readback.LastFiredHours.TryGetValue(enemy.GroupId, out double fired) && readback.Hours - fired < FiredLatelyHours;

        public static List<Group> Engaged(BattlePlan plan, Readback readback)
        {
            Dry(plan, readback);
            bool early = readback.Hours < EarlyHours;
            // ((1.0.1 package 5, item 18: only what's close fights on; a P-3C far out in the battle had sunk a whole
            // flotilla with Harpoons after the player left) Only the enemy within ReachNm of one of ours, or already attacking ours (AttackingUs: its
            // group fired at us within FiredLatelyHours, which a missile still in flight at us was), fights the rest; every other enemy unit,
            // however far its weapons reach, leaves with the battle (no more GoneNm in the first half hour, nor Covered's known weapon reach), and
            // ours far from every close enemy leave as they are. Why 40 nm: ReachNm, the range at which the leave was already held after the first
            // half hour and the auto-resolve's medium band (WeaponExchange.BandNm): what is within it is in a fight a commander can't simply break
            // off; beyond it he can turn away. A land unit still pairs only within its own reach, and within ReachNm.)
            double reach = ReachNm;
            var (ours, inBattle, oursCounting, _) = Sides(plan, readback);
            // (Measured from our carrier's wing aloft too, as EnemyGone and the
            // holding-off list do: the three agree on who is in the fight.)
            Dictionary<int, double> ranges = GroupRanges(plan, readback.Alive, readback.OurWing);
            List<BattleUnit> theirs = inBattle.Where(u => InTheFight(u, readback, ranges)).ToList();
            var (aloft, alive) = Aloft(plan, readback);
            var standIns = new HashSet<BattleUnit>(aloft.Select(a => a.Unit));
            var counting = new HashSet<BattleUnit>(oursCounting);
            bool beach = plan.Engagement.Landing?.Beach == true;
            var pairs = new List<(BattleUnit Our, BattleUnit Enemy, double Nm, bool Holds, int Band)>();
            List<BattleUnit> enemies = theirs.Concat(aloft.Select(a => a.Unit)).ToList();
            // ((Item 18) An enemy already attacking us pairs with the one of ours nearest it, whatever the range.)
            var nearestOf = new Dictionary<BattleUnit, BattleUnit>();
            foreach (BattleUnit enemy in enemies.Where(e => AttackingUs(e, readback)))
                if (ours.OrderBy(o => GeoPoint.DistanceNm(alive[o.Tag], alive[enemy.Tag])).FirstOrDefault() is BattleUnit near)
                    nearestOf[enemy] = near;
            foreach (BattleUnit our in ours)
                foreach (BattleUnit enemy in enemies)
                {
                    double nm = GeoPoint.DistanceNm(alive[our.Tag], alive[enemy.Tag]);
                    bool attacking = nearestOf.TryGetValue(enemy, out BattleUnit target) && target == our;
                    bool holds = enemy.Kind == BattleUnitKind.Land ? Threat(enemy, alive[enemy.Tag], new[] { our }, alive)
                        : our.Kind == BattleUnitKind.Land ? nm <= reach && Threat(our, alive[our.Tag], new[] { enemy }, alive)
                        : nm <= reach || attacking;
                    bool objective = beach && enemy.Kind == BattleUnitKind.Land && enemy.Objective && counting.Contains(our) && nm <= reach;
                    if (holds || objective)
                        pairs.Add((our, enemy, nm, holds, BandOf(nm, holds ? LandReach(our, enemy) : double.PositiveInfinity)));
                }
            // (B2b) Not one whose carrier pairs too, so fights in a group: its wing aloft there stands for it
            // (WeaponExchange.AirWing, flown from all it has aboard), wherever it is. It set the band of its carrier's group
            // (a Kiev 35 nm off fought at 3 nm, its Yak-38s 2 nm off not in it), or fought in another group as well.
            // (0.23, only on an early leave) In the first EarlyHours only: after it no wing flies (Settle), so they fight as
            // themselves, but still don't set the band of a group something else holds (below).
            var fighting = new HashSet<string>(pairs.Where(p => !standIns.Contains(p.Enemy)).Select(p => p.Enemy.Tag));
            var standing = new HashSet<BattleUnit>(aloft.Where(a => a.Aircraft.CarrierTag != null && fighting.Contains(a.Aircraft.CarrierTag)).Select(a => a.Unit));
            if (early)
                pairs.RemoveAll(p => standing.Contains(p.Enemy));
            var groups = new List<Group>();
            var placed = new HashSet<BattleUnit>();
            var paired = new HashSet<BattleUnit>(pairs.Select(p => p.Our).Concat(pairs.Select(p => p.Enemy)));
            foreach (BattleUnit first in plan.Units.Where(paired.Contains))
            {
                if (!placed.Add(first))
                    continue;
                var members = new List<BattleUnit> { first };
                for (int i = 0; i < members.Count; i++)
                    foreach (var pair in pairs.Where(p => p.Our == members[i] || p.Enemy == members[i]))
                    {
                        BattleUnit other = pair.Our == members[i] ? pair.Enemy : pair.Our;
                        if (placed.Add(other))
                            members.Add(other);
                    }
                var inIt = new HashSet<BattleUnit>(members);
                var holding = pairs.Where(p => inIt.Contains(p.Our) && p.Holds).ToList();
                if (holding.Count == 0)
                    continue;
                // (B2a-2) Of the pairs that hold: the objective's troops, holding nothing, set the band at 12 nm and
                // the frigate's guns reached a battery 45 nm off. (0.23) Nor, with others, those of aircraft whose carrier fights: a
                // Kiev 35 nm off fights at 40 nm, its Yak-38s 2 nm off in it.
                List<(BattleUnit Our, BattleUnit Enemy, double Nm, bool Holds, int Band)> setting = holding.Where(p => !standing.Contains(p.Enemy)).ToList();
                if (setting.Count == 0)
                    setting = holding;
                var nearest = setting.OrderBy(p => p.Nm).First();
                var group = new Group { OurTag = nearest.Our.Tag, EnemyTag = standIns.Contains(nearest.Enemy) ? null : nearest.Enemy.Tag, Nm = nearest.Nm,
                                        FirstBand = setting.Max(p => p.Band) };
                group.Bands = early ? WeaponExchange.BandNm.Length - group.FirstBand : 1;
                List<BattleUnit> inOrder = plan.Units.Where(inIt.Contains).ToList();
                group.Ours.AddRange(inOrder.Where(u => u.SideId == plan.Engagement.PlayerSideId).Select(u => u.Tag).Distinct());
                group.Theirs.AddRange(inOrder.Where(u => u.SideId != plan.Engagement.PlayerSideId).Select(u => u.Tag).Distinct());
                group.Aircraft.AddRange(aloft.Where(a => inIt.Contains(a.Unit)).Select(a => a.Aircraft));
                groups.Add(group);
            }
            return groups;
        }

        // (0.23, the audit's B2a) The auto-resolve's band (WeaponExchange.BandNm's index) two units `nm` apart are in: close
        // within 3 nm, short within 12, ((0.26, auto-resolve step 6) the 25 nm band within 25,) medium within 40, else long. (B2a-2: a missile battery 45 nm off held the
        // leave and fought its round at 100 nm, where its 50 nm missiles can't fire) A pair held by a land unit's reach
        // (`reachNm`, LandReach) is in no band farther out than it: the battery's at 40 nm, a gun battery's (14 nm) at 12.
        public static int BandOf(double nm, double reachNm = double.PositiveInfinity)
        {
            int last = WeaponExchange.BandNm.Length - 1, band = 0;
            for (int b = last; b > 0; b--)
                if (nm <= WeaponExchange.BandNm[b])
                {
                    band = b;
                    break;
                }
            while (band < last && WeaponExchange.BandNm[band] > reachNm)
                band++;
            return band;
        }

        // The reach of a pair's land unit at the other unit (Invasions.LandReachNm: at aircraft or at ships), what holds the pair;
        // none without one.
        private static double LandReach(BattleUnit our, BattleUnit enemy)
        {
            BattleUnit land = enemy.Kind == BattleUnitKind.Land ? enemy : our.Kind == BattleUnitKind.Land ? our : null;
            if (land == null)
                return double.PositiveInfinity;
            BattleUnit other = land == enemy ? our : enemy;
            var (aawNm, asuwNm) = Invasions.LandReachNm(land);
            return other.Kind == BattleUnitKind.Aircraft ? aawNm : asuwNm;
        }

        // An enemy land unit still able to hurt one of ours within its own reach (Threat): the enemy is still at us. (0.23,
        // H1) Neither one taken out of the battle (`outOfBattle`).
        public static bool LandAtUs(BattlePlan plan, IReadOnlyDictionary<string, GeoPoint> alive, ICollection<string> outOfBattle = null)
        {
            var (ours, theirs, _, _) = Sides(plan, new Readback { Alive = alive, OutOfBattle = outOfBattle });
            return ShoreHeld(ours, theirs, alive) != null;
        }

        // (0.23) Which of ours LandAtUs holds: the one nearest an enemy land unit that can hurt it, not merely the nearest (a
        // battery's reach is against ships, an aircraft nearer it is out of it); null with none. Of the units in the battle (Sides).
        private static string ShoreHeld(List<BattleUnit> ours, List<BattleUnit> theirs, IReadOnlyDictionary<string, GeoPoint> alive)
        {
            string held = null;
            double best = double.MaxValue;
            foreach (BattleUnit land in theirs.Where(u => u.Kind == BattleUnitKind.Land))
                foreach (BattleUnit our in ours)
                {
                    double nm = GeoPoint.DistanceNm(alive[our.Tag], alive[land.Tag]);
                    if (nm < best && Threat(land, alive[land.Tag], new[] { our }, alive))
                        (best, held) = (nm, our.Tag);
                }
            return held;
        }

        // Whether one of the enemy's aircraft that aren't campaign units counts, for leaving (Verdict, `enemyAircraft`) and for the
        // "No enemy forces remain" question (AircraftAbout): not a helicopter (0.22.1: helicopters don't count as a unit
        // for the check), and (0.23, the audit: since 0.22.1 an enemy CVS flies its Yak-38s; only flying ones, keep 110
        // nm) in flight. One parked or arming on a deck, or landed, is no threat in itself; its carrier counts as itself.
        public static bool AircraftCounts(bool inFlight, bool helicopter) => inFlight && !helicopter;

        // Whether the enemy's aircraft that aren't campaign units (`enemyAircraft`: those AircraftCounts keeps, where they are)
        // still keep the "No enemy forces remain" question away (Game/Battle/BattleSession.EnemyStillAbout): one within GoneNm of
        // one of ours. (0.23: only flying, keep 110 nm; not ReachNm as for leaving.)
        public static bool AircraftAbout(BattlePlan plan, IReadOnlyDictionary<string, GeoPoint> alive, IReadOnlyList<GeoPoint> enemyAircraft, IReadOnlyList<GeoPoint> ourWing = null)
        {
            string player = plan.Engagement.PlayerSideId;
            List<GeoPoint> ours = plan.Units.Where(u => u.SideId == player && Fights(u) && !OursFar(u, plan) && alive.ContainsKey(u.Tag)).Select(u => alive[u.Tag]).ToList();
            if (ours.Count > 0 && ourWing != null)
                ours.AddRange(ourWing);
            return ours.Count > 0 && enemyAircraft.Any(at => ours.Any(o => GeoPoint.DistanceNm(o, at) <= GoneNm));
        }

        // (0.23: the carrier groups seemed to launch only helicopters; logged at the exit by type, carrier and airborne
        // or on deck) The enemy's aircraft that aren't campaign units, every one the battle has (helicopters, and those spawned on
        // a deck waiting for a launch point, too: Game/Battle/BattleSession), for the log, by carrier and type in the order first
        // met: "Minsk: 2 wp_yak-38 airborne, 2 on deck; 3 wp_ka-27 airborne / Udaloy: 1 wp_ka-27 on deck". Null with none.
        public static string AircraftByCarrier(IEnumerable<(string Carrier, string UnitIni, bool Airborne)> aircraft)
        {
            List<(string Carrier, string UnitIni, bool Airborne)> all = aircraft?.ToList() ?? new List<(string, string, bool)>();
            if (all.Count == 0)
                return null;
            string Type(IGrouping<string, (string Carrier, string UnitIni, bool Airborne)> type)
            {
                int up = type.Count(a => a.Airborne), down = type.Count() - up;
                return up > 0 ? $"{up} {type.Key} airborne" + (down > 0 ? $", {down} on deck" : "") : $"{down} {type.Key} on deck";
            }
            return string.Join(" / ", all.GroupBy(a => a.Carrier ?? "no carrier")
                .Select(carrier => $"{carrier.Key}: {string.Join("; ", carrier.GroupBy(a => a.UnitIni ?? "?").Select(Type))}"));
        }

        // The battle's result as it is left: what was fought (`readback`: destroyed, hours, rounds fired), plus what the units in
        // reach of each other fight on when the rule says the enemy isn't done with us (Verdict; 0.23: each group from where it is,
        // Engaged; units with no position, `Alive` not having them, sit it out). (0.22: leaving a battle had voided
        // every enemy missile in flight) First the weapons still in flight (Readback.InFlight), the
        // enemy's and ours, resolved against their targets still in it (WeaponExchange.InFlight); and enemy aircraft that aren't
        // campaign units (Readback.EnemyAircraft: a carrier's air wing, where they are; not helicopters, 0.22.1) count for the
        // reach as the enemy's units do, and (0.23, B2b) fight as themselves. (0.23, only on an early leave) After the first
        // EarlyHours no carrier launches: only aircraft in flight fight (ours aren't read yet: they leave as they are).
        public static Result Settle(BattlePlan plan, Readback readback, IUnitCatalog catalog)
        {
            // (Allied battle AI, package 2) The battle played is over: the allies' battle orders come off the plan (BattleOrders.Release),
            // so that what fights on below (the auto-resolve, which takes an AI unit's Intent for its leaving) finds the units of the
            // player's side as it always did, whoever commanded them in the battle.
            BattleOrders.Release(plan);
            Dry(plan, readback);
            double hours = readback.Hours;
            ICollection<string> destroyed = readback.Destroyed ?? new HashSet<string>();
            var result = new Result { Hours = hours };
            result.Destroyed.UnionWith(destroyed);
            // (The carriers' losses and magazines in the battle played: the rest, if settled, flies what they have left.)
            if (readback.WingLost != null)
                result.AirWingLost.AddRange(readback.WingLost);
            foreach (var used in readback.WingUsed ?? new Dictionary<string, WingDraw>())
                AddUsed(result, used.Key, used.Value);
            if (readback.Damage != null)
                foreach (var entry in readback.Damage.Where(d => !destroyed.Contains(d.Key)))
                    result.Damage[entry.Key] = entry.Value;
            foreach (var entry in readback.Fired ?? new Dictionary<string, Dictionary<string, int>>())
                result.Fired[entry.Key] = new Dictionary<string, int>(entry.Value);

            string player = plan.Engagement.PlayerSideId;
            // (Not a unit taken out of the battle, neither lost nor in it: `OutOfBattle`, a land unit with no land under it.)
            // (0.23) Nor a field: it fights nothing (Fights).
            bool Out(BattleUnit u) => readback.OutOfBattle?.Contains(u.Tag) == true || !Fights(u);
            List<BattleUnit> remaining = plan.Units.Where(u => !destroyed.Contains(u.Tag) && !Out(u)).ToList();
            if (!remaining.Any(u => u.SideId == player) || !remaining.Any(u => u.SideId != player))
                return result;
            var sideOf = remaining.GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First().SideId);
            List<(string Ammo, string TargetTag)> flying = readback.InFlight?.Where(w => w.TargetTag != null && sideOf.ContainsKey(w.TargetTag)).ToList()
                                                           ?? new List<(string, string)>();
            if (flying.Count > 0)
            {
                var left = new BattlePlan { Engagement = plan.Engagement, Dispersed = plan.Dispersed, Weather = plan.Weather };
                left.Units.AddRange(remaining);
                AutoResolve.Outcome struck = WeaponExchange.InFlight(left, catalog, unchecked(plan.Engagement.Id * 7919 + 37), flying, result.Fired, result.Damage, out List<string> hit);
                Merge(result, struck);
                Logged(result, readback, struck.Log);
                result.EnemyInFlight = flying.Count(w => sideOf[w.TargetTag] == player);
                result.OursInFlight = flying.Count - result.EnemyInFlight;
                result.EnemyHits = hit.Count(t => sideOf[t] == player);
                result.OurHits = hit.Count - result.EnemyHits;
                result.OursLostInFlight = struck.Destroyed.Count(t => sideOf[t] == player);
                result.TheirsLostInFlight = struck.Destroyed.Count - result.OursLostInFlight;
                remaining = plan.Units.Where(u => !result.Destroyed.Contains(u.Tag) && !Out(u)).ToList();
                if (!remaining.Any(u => u.SideId == player) || !remaining.Any(u => u.SideId != player))
                    return result;
            }
            // (0.22.1) The rule the battle shows the player (Verdict): the enemy gone, or none of it within its range (0.23: 110 nm
            // in the first half hour, 40 nm after), it is left as it is.
            LeaveVerdict verdict = Verdict(plan, readback.After(result.Destroyed));
            if (verdict.Free)
                return result;

            // (0.23, the audit's B2a) Only the groups in reach of each other fight on, each from where it is (Engaged: its band, one
            // round after the first half hour, to close range in it), with a seed of its own; the battle lasts as long as the
            // longest. The others leave as they are.
            double longest = 0;
            var lostBefore = new HashSet<string>(result.Destroyed);
            int wingBefore = result.AirWingLost.Count;
            for (int i = 0; i < verdict.Groups.Count; i++)
            {
                Group group = verdict.Groups[i];
                var tags = new HashSet<string>(group.Tags);
                var fought = new BattlePlan { Engagement = plan.Engagement, Dispersed = plan.Dispersed, Weather = plan.Weather };
                fought.Units.AddRange(remaining.Where(u => tags.Contains(u.Tag)));
                // (0.23, the audit's B2b) Its enemy aircraft that aren't campaign units fight as
                // themselves, as aircraft of their carrier while it is afloat: those shot down come off its wing and what they fire
                // off its magazine (Battles.Apply; a carrier sunk keeps nothing), not its carrier 150 nm off fighting. With their
                // carrier in reach of ours, its wing aloft stands for them, as before (Engaged leaves them out).
                var aloft = group.Aircraft
                    .Select(a => (a, remaining.FirstOrDefault(u => u.Tag == a.CarrierTag && !result.Destroyed.Contains(u.Tag)))).ToList();
                // Fought on with what they have left: what they fired in the battle is spent. (0.23) Its aircraft come in from
                // where they are (`Alive`), not where they started: a field's sortie over the fight is in it at once. (0.23, only
                // on an early leave; a leave's one round launched a quarter of every carrier's aircraft aboard, armed for strike: 11 of
                // the Midway's lost) After the first EarlyHours no ship flies its wing: only aircraft in flight fight.
                // ((0.26, auto-resolve step 5) `continued`: the sides found each other in the part played: its contacts are
                // carried over, no EMCON default imposed, no free band; a submarine nobody holds sits out already, Hidden.)
                AutoResolve.Outcome outcome = AutoResolve.Resolve(fought, catalog, unchecked(plan.Engagement.Id * 7919 + 23 + 7907 * i), result.Fired, result.Damage,
                                                                  result.AirWingLost, result.WingUsed, group.FirstBand, group.Bands, aloft, readback.Alive,
                                                                  launch: verdict.Early || verdict.ToAllies, continued: true);
                Merge(result, outcome);
                Logged(result, readback, outcome.Log);
                longest = Math.Max(longest, outcome.Hours);
            }
            CountLosses(plan, catalog, result, lostBefore, wingBefore);
            result.Hours = hours + longest;
            result.Settled = SettledText(plan, verdict, hours, readback.Contacts);
            result.ToAllies = verdict.ToAllies;
            return result;
        }

        // (0.23, the audit's B2a; F6, the report's fog) What leaving with the enemy still at us came to, on the report and in the
        // message (Result.Settled): "withdrew under fire: 2 of ours fought one round at 34 nm" after the first half hour, "left
        // after 12 min: 3 of ours fought on from 80 nm" in it; the groups counted when more than one, the distance being the
        // nearest pair's. The distance only when the player's side holds a contact on that enemy (`contacts`; defences ashore
        // always, as AutoResolve.Known has them): it said "left with the enemy 25 nm off" of an enemy never seen; none for an
        // aircraft that isn't a campaign unit (no contact by tag). (B2b) A group always fights now: B2a's "held by enemy aircraft
        // in reach; nothing more was fought", held only by an air wing's aircraft, is gone.
        public static string SettledText(BattlePlan plan, LeaveVerdict verdict, double hours, ICollection<string> contacts)
        {
            int minutes = (int)Math.Round(hours * 60);
            // ((1.0.4) Left to the allied commanders (LeftToAllies): "left the battle to the allied commanders: 3 of theirs fought on from
            // 34 nm". No unit of his own was in it, and theirs fought it out.)
            if (verdict.ToAllies)
                return $"left the battle to the allied commanders: {verdict.OursFighting} of theirs fought on{ToAlliesAt(plan, verdict, contacts)}";
            string lead = !verdict.Early ? "withdrew under fire" : minutes < 1 ? "left at once" : $"left after {minutes} min";
            Group nearest = verdict.Groups.OrderBy(g => g.Nm).First();
            BattleUnit enemy = plan.Units.FirstOrDefault(u => u.Tag == nearest.EnemyTag);
            // (Not a far field's defence, unless a contact: the contact line hides those.)
            bool told = enemy != null && (enemy.Kind == BattleUnitKind.Land && !enemy.FromField || contacts?.Contains(enemy.Tag) == true);
            string how = verdict.Early ? "on" : "one round";
            string groups = verdict.Groups.Count > 1 ? $" in {verdict.Groups.Count} groups" : "";
            string at = !told ? ""
                : verdict.Groups.Count > 1 ? $", the nearest at {nearest.Nm:0} nm"
                : verdict.Early ? $" from {nearest.Nm:0} nm" : $" at {nearest.Nm:0} nm";
            return $"{lead}: {verdict.OursFighting} of ours fought {how}{groups}{at}";
        }

        // (SettledText, left to the allies) " in 2 groups, the nearest at 34 nm", " from 34 nm", or nothing with no contact on the enemy.
        private static string ToAlliesAt(BattlePlan plan, LeaveVerdict verdict, ICollection<string> contacts)
        {
            Group nearest = verdict.Groups.OrderBy(g => g.Nm).First();
            BattleUnit enemy = plan.Units.FirstOrDefault(u => u.Tag == nearest.EnemyTag);
            bool told = enemy != null && (enemy.Kind == BattleUnitKind.Land && !enemy.FromField || contacts?.Contains(enemy.Tag) == true);
            string groups = verdict.Groups.Count > 1 ? $" in {verdict.Groups.Count} groups" : "";
            return groups + (!told ? "" : verdict.Groups.Count > 1 ? $", the nearest at {nearest.Nm:0} nm" : $" from {nearest.Nm:0} nm");
        }

        // (0.23: the leave's "N more destroyed" counted every aircraft of a wing, a carrier sunk in it too; now like the
        // report, per side) What the groups fought on cost each side (Result.OursLost, TheirsLost), as the battle report counts its
        // losses (Battles.Apply, Scoring.Report): each unit destroyed in it (not in `lostBefore`) by its kind; and a carrier's
        // aircraft shot down in it (from `wingBefore` in AirWingLost) only off the wing of one still afloat that has one of that type
        // aboard (Battles.ApplyWings, in the same order). Those of a carrier sunk are told with her; those of none, not.
        private static void CountLosses(BattlePlan plan, IUnitCatalog catalog, Result result, ICollection<string> lostBefore, int wingBefore)
        {
            Losses Of(string sideId) => sideId == plan.Engagement.PlayerSideId ? result.OursLost : result.TheirsLost;
            // (A Hawk battery one loss, or none while it stands, as the report counts it.)
            ICollection<string> whole = Invasions.WholeBatteries(plan, result.Destroyed);
            foreach (BattleUnit unit in plan.Units.Where(u => Fights(u) && !u.Part && whole.Contains(u.Tag) && !lostBefore.Contains(u.Tag))
                         .GroupBy(u => u.Tag).Select(g => g.First()))
            {
                Losses lost = Of(unit.SideId);
                if (unit.Kind == BattleUnitKind.Aircraft)
                    lost.Aircraft++;
                else if (unit.Kind == BattleUnitKind.Land)
                    lost.Land++;
                else
                    lost.Ships++;
            }
            var afloat = plan.Units.Where(u => u.Hull != null && !result.Destroyed.Contains(u.Tag)).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            var aboard = new Dictionary<(string Carrier, string Type), int>();
            for (int i = 0; i < result.AirWingLost.Count; i++)
            {
                var (sideId, carrierTag, type) = result.AirWingLost[i];
                if (!afloat.TryGetValue(carrierTag ?? "", out BattleUnit carrier))
                    continue;
                if (!aboard.TryGetValue((carrierTag, type), out int left))
                {
                    ShipSpec spec = catalog.Ship(carrier.UnitIni);
                    // ((0.25, the same for carriers) And those of her flights ready on deck that launched, back aboard before
                    // her losses are taken, Battles.SettleDecks.)
                    left = CarrierWings.Tracked(spec, carrier.Hull) ? CarrierWings.Aboard(spec, carrier.Hull).Where(g => g.Aircraft == type).Select(g => g.Count).FirstOrDefault()
                                                                      + carrier.ParkedReady.Where(r => r.UnitIni == type).Sum(r => r.Airframes.Count - Math.Min(r.Airframes.Count, Math.Max(0, r.Waiting ?? r.Airframes.Count)))
                        : 0;
                }
                aboard[(carrierTag, type)] = Math.Max(0, left - 1);
                if (left > 0 && i >= wingBefore)
                    Of(sideId).Aircraft++;
            }
        }

        // (0.26, auto-resolve step 4) A settled part's event log after those before it (Result.Log), and the part played as read, once.
        private static void Logged(Result result, Readback readback, ExchangeLog log)
        {
            if (log == null)
                return;
            if (result.Log == null)
            {
                result.Log = new ExchangeLog();
                result.Played = new Played { Hours = readback.Hours };
                result.Played.Lost.UnionWith(readback.Destroyed ?? new HashSet<string>());
                result.Played.WingLost.AddRange(readback.WingLost ?? new List<(string, string, string)>());
            }
            result.Log.Append(log);
        }

        // What was settled after the battle fought (its losses, damage in all, rounds fired on top of the battle's) into the result.
        private static void Merge(Result result, AutoResolve.Outcome outcome)
        {
            foreach (var entry in outcome.Damage)
                result.Damage[entry.Key] = entry.Value;
            foreach (string tag in outcome.Destroyed)
                result.Damage.Remove(tag);
            result.Destroyed.UnionWith(outcome.Destroyed);
            result.AirWingLost.AddRange(outcome.AirWingLost);
            foreach (var used in outcome.WingUsed)
                AddUsed(result, used.Key, used.Value);
            foreach (var entry in outcome.Fired)
            {
                if (!result.Fired.TryGetValue(entry.Key, out Dictionary<string, int> rounds))
                    result.Fired[entry.Key] = rounds = new Dictionary<string, int>();
                foreach (var ammo in entry.Value)
                    rounds[ammo.Key] = (rounds.TryGetValue(ammo.Key, out int n) ? n : 0) + ammo.Value;
            }
            // ((0.26, auto-resolve step 3, D5) What the units lost fired is kept, for the report and the recaps: Battles.ApplyLosses
            // charges the survivors only. It was dropped here before.)
        }

        private static void AddUsed(Result result, string carrierTag, WingDraw used)
        {
            if (used == null)
                return;
            if (!result.WingUsed.TryGetValue(carrierTag, out WingDraw all))
                result.WingUsed[carrierTag] = all = new WingDraw();
            all.Add(used);
        }
    }
}

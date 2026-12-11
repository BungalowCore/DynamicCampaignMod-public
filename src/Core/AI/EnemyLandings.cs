using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P6) One landing of the game master's, decided once and saved
    // (SideAiState.Landings) so that a reload replays it: its key (the force's InvasionTask.EnemyLandingKey), what it is, its target, its
    // starting port, its size, its group once made, the warned roll (P6 rolls and saves it; P7 shows it), its first contact with the player
    // (the fast-forward's stop) and its outcome. Package B builds what the battle ashore needs (and F7's forced landing); the
    // list, the pacing and the peak (A1, A2), the beaches (C) and the distractions (D) fill in the rest of the fields. Every field empty in an
    // older save.
    internal sealed class EnemyLanding
    {
        // What it is (A1): a big landing (the list's, or the game master's own pick), a beaten one's retry, and the four
        // distractions: a small real landing, a feint, a lane or depot offensive, a fleet demonstration.
        public const string Big = "Big", Retry = "Retry", SmallLanding = "Landing", Feint = "Feint", Offensive = "Offensive", Demonstration = "Demonstration";
        // How it ended (Outcome): taken; beaten (thrown back, sunk, its sea battle lost); given up (its target, beaten twice);
        // turned back (a feint, at no cost); lapsed (no starting port passed the cast's test, or its moment went by: A2, D); called off.
        public const string Taken = "taken", Beaten = "beaten", GivenUp = "given up", TurnedBack = "turned back", Lapsed = "lapsed", CalledOff = "called off";
        // (ListIndex) the game master's own pick; an opening's retry.
        public const int OwnPick = -1, OpeningRetry = -2;

        public string Key, Kind = Big, TargetId, PortId;
        // (A1) Its place in its campaign's list (EnemyLandingPlaces.List; OwnPick, OpeningRetry); the ports tried in order (A2).
        public int ListIndex = OwnPick;
        public readonly List<string> PortsTried = new List<string>();
        // ((A1, package C) A beach instead of a port: its land cell and the land of its beach (Invasions.BeachOf); null on a port. With TargetId
        // too: the port it stands in for (a listed port's alternative, or the game master's pick: its place for the retries and the given up).)
        public string CellId;
        public GeoPoint? BeachPoint;
        // ((D) A distraction's visible moment (its approach, the demonstration on station, the first lane raid). Default: none.)
        public DateTime ShowAt;
        // ((Rework P6, package D, EnemyLandings.Distractions.cs) A distraction's own (SideAiState.Distractions; all empty, 0 or false in an older
        // save and on every big landing):
        // - ForKey: the big landing it comes before (null: the week's own); ShowBeforeHours: how long before that landing's approach it shows
        //   itself (seeded, 24-48 h), kept so that it moves with the landing until it is made; DistractionKey (on a big landing): its
        //   distraction's key, or NoDistraction when none could be had;
        // - Point: a demonstration's box (its listed point), an offensive's lane middle; LaneKey, LaneName and LanePoints: the offensive's trunk
        //   (Commander.EnemyTrunks) and its barrier; DepotId: the depot (or his farthest supplied naval base) its offensive strikes once;
        //   EndAt: when an offensive or a demonstration ends; ArrivalIds: the cast's arrivals made for it (the raiders and boats, the
        //   demonstration's capital group);
        // - a feint's turn: his warship groups in port when it sailed (HisInPort, Snapped once taken), since when he has held a contact on it
        //   (SeenSince), and whether his groups caused the turn (HisCause: the Admiralty's counter-landing order counts it stopped only then).)
        public const string Over = "over", NoDistraction = "none";
        public string ForKey, DistractionKey, LaneKey, LaneName, DepotId;
        public double ShowBeforeHours;
        public GeoPoint? Point;
        public readonly List<GeoPoint> LanePoints = new List<GeoPoint>();
        public DateTime EndAt, SeenSince;
        public readonly List<int> ArrivalIds = new List<int>();
        // ((Package E: on top of the usual strength, after its end too) An offensive's or a demonstration's groups once given
        // their box (Commander.Distractions), kept past the cast's 48 h on its arrivals: never the share's or the front's (Commander.Free, Idle,
        // ShareSends), home at its end, then the removal rules. Empty in an older save.)
        public readonly List<int> GroupIds = new List<int>();
        public readonly List<int> HisInPort = new List<int>();
        public bool Snapped, HisCause;
        // ((P6 D3, package D: a feint that turns back costs the enemy no war will, one met and beaten or sunk costs it like any
        // landing) A turned feint's way home watched no more: charged once (beaten or sunk on it: EnemyLandings.FeintCaught), or home (in port
        // at a plan). False in an older save: its watch starts at the next plan.)
        public bool CaughtOrHome;
        // Its battalions (twice his garrison: BigBattalions) and escorts (Commander.Wanted); its try (2: the retry).
        public int Battalions, Escorts, Attempt = 1;
        public DateTime DecidedAt, CreateAt, SailAt, SettledAt;
        // ((A1, A2) The peak it comes with: its due as forecast while the force doesn't exist, then the anchored peak's (Peak.FixedAt).)
        public DateTime PeakDue;
        // ((A2) Its sail from its first starting port to the approach, in hours on the map (Timing); the times no starting port passed the cast's
        // test when its force was due (Create: LapseTries lapses it) and the peak it was due for then (the next try comes at a later one); whether
        // its settling was booked in its side's list state (Book). 0, default, false in an older save.)
        public double SailHours;
        public int PortTries;
        public DateTime TriedPeakDue;
        public bool Booked;
        public int GroupId;
        // (The odds by the difficulty, Rhythm.Pace.Warned: rolled once at the decision, seeded, saved; shown by P7 only.)
        public bool Warned;
        // Its first contact with the player (the approach or the battle ashore, whichever came first): the fast-forward always
        // stops at it (FastForward.Contact), whatever his stops say; 0: none yet.
        public int FirstContactId;
        // Null while open; else Taken, Beaten, GivenUp, TurnedBack, Lapsed or CalledOff ((D) or Over: an offensive or a demonstration that ran
        // its time), and why.
        public string Outcome, Why;

        // ((A1) The place it goes for, as the side's list state keeps it (LandingListState.GivenUp, Retries): its base, else "cell:" its beach's cell.)
        public string Place() => TargetId ?? (CellId != null ? "cell:" + CellId : null);
    }

    // ((Rework P6, package A1, rules 1-3, 10) Where the side stands in its campaign's list of big landings (EnemyLandingPlaces.List), saved on
    // SideAiState.LandingList: the next entry to take (Next), the entries passed over because they weren't live when their turn came (taken at
    // the first plan they are: PassedOver, list indexes in order), the places given up after a second defeat (GivenUp: EnemyLanding.Place,
    // never again), and the retries owed (Retries: a beaten landing's place, tried once more after another big landing is settled and not
    // sooner than 7 days on). OpeningsChecked: the takeover looked for a failed opening to retry. Package A2 moves all of it.
    // Empty in an older save (the list starts from its first entry).
    internal sealed class LandingListState
    {
        public int Next;
        public readonly List<int> PassedOver = new List<int>();
        public readonly List<string> GivenUp = new List<string>();
        public readonly List<LandingRetry> Retries = new List<LandingRetry>();
        public bool OpeningsChecked;
        // ((P6, D) When a week's own distraction was last looked for and none could be had: not looked for again for
        // EnemyLandings.DistractionRetryHours (the routes are searched on a plan only, and not at every one). Default in an older save.)
        public DateTime WeeklyTriedAt;
    }

    // ((A1) A retry owed: the beaten landing's key and place, its list index (EnemyLanding.OpeningRetry for an
    // opening's), when it was beaten, and the big landings settled since (it is due once one is and 7 days have gone by).)
    // ((A2) Lapsed: a landing that lapsed for want of a starting port (or was called off), taken up again as it was, not as a retry: neither
    // stronger nor a second try, due once another big landing is settled, with no week's wait.)
    internal sealed class LandingRetry
    {
        public string FailedKey, TargetId, CellId;
        public int ListIndex = EnemyLanding.OwnPick;
        public DateTime FailedAt;
        public int SettledSince;
        public bool Lapsed;
    }

    // (Rework P6, package B) The game master's keyed landings: which group is one (TaskOf: an InvasionTask with an EnemyLandingKey), their records
    // (RecordOf, Settle), their size (BigBattalions: twice the garrison), the first contact (Contact, FirstBattle), and the
    // force made whole in its starting port (MakeForce: the cast's own making, ArrivalPurpose.Landing, unseen by the cast's port test, 300 nm
    // from his movers). F7's "Enemy landing on the selected base" (ExerciseControl.GameMaster) decides one at once through Decide and MakeForce;
    // package A2 calls the same two from the plan.
    // ((A2) The plan's own part, the list, the pacing and the force made when due: EnemyLandings.Plan.cs.)
    internal static partial class EnemyLandings
    {
        // A keyed landing's task for `group`; null: none (any other group, today's landings, the player's).
        public static InvasionTask TaskOf(CampaignState state, TaskForce group)
        {
            if (group == null || group.SideId == null || !state.AiSides.TryGetValue(group.SideId, out SideAiState ai) || ai == null)
                return null;
            return ai.TaskOf(group.Id) is InvasionTask { EnemyLandingKey: not null } task ? task : null;
        }

        // ((P6, D) A distraction's record too: SideAiState.Distractions.)
        public static EnemyLanding RecordOf(SideAiState ai, string key) =>
            ai == null || key == null ? null : ai.Landings.FirstOrDefault(l => l.Key == key) ?? ai.Distractions.FirstOrDefault(l => l.Key == key);

        // ((A1) A listed beach's land cell: the coastal cell of its region (the cell's centre in the region's area) nearest its point, within
        // Invasions.BeachSearchNm of it; null: none (inland, open sea, another region). A walk over the cells: at load only.)
        public static LandCell BeachCell(LandMap land, CampaignDefinition definition, EnemyBeachDefinition beach)
        {
            if (land == null || beach == null || definition.Region(beach.region) is not LandRegionDefinition region)
                return null;
            var at = new GeoPoint(beach.lat, beach.lon);
            return land.Cells.Where(c => c.Coast && GeoPoint.DistanceNm(c.Centre, at) <= Invasions.BeachSearchNm && region.Contains(c.Centre.Lat, c.Centre.Lon))
                .OrderBy(c => GeoPoint.DistanceNm(c.Centre, at)).ThenBy(c => c.Index).FirstOrDefault();
        }

        // ((A1, "checked at load") As the land cells load (CampaignSim): each listed beach with no cell to land on refused (its entry's
        // Refused said, so the plan never takes it) and told in `warnings`. Without the land cells nothing is refused here: no beach can be
        // landed on then anyway.)
        public static void CheckBeaches(CampaignDefinition definition, LandMap land, List<string> warnings)
        {
            if (land == null)
                return;
            // ((P6, C) Each found cell kept on its beach for the plan: EnemyBeachDefinition.CellId.)
            foreach (EnemyLandingDefinition e in definition.enemyLandings ?? new List<EnemyLandingDefinition>())
                if (e.beach != null && (e.beach.CellId = BeachCell(land, definition, e.beach)?.Id) == null)
                    warnings.Add(e.Refused = $"the enemy's landing beach \"{e.beach.name}\" finds no coastal cell of {e.beach.region} within {Invasions.BeachSearchNm:0} nm: never taken");
            foreach (EnemyDistractionDefinition e in definition.enemyDistractions ?? new List<EnemyDistractionDefinition>())
                if (e.beach != null && (e.beach.CellId = BeachCell(land, definition, e.beach)?.Id) == null)
                    warnings.Add(e.Refused = $"the enemy's distraction beach \"{e.beach.name}\" finds no coastal cell of {e.beach.region} within {Invasions.BeachSearchNm:0} nm: never taken");
        }

        // (Twice your garrison) A big landing's battalions at `b`: twice its garrison by the port's size (PortAssaultTables.
        // GarrisonBattalions: a minor port or an island's airfield 2, a naval base 3, a depot 5), so 4, 6 or 10.
        public const int GarrisonTimes = 2;

        public static int BigBattalions(CampaignState state, BaseDefinition b)
        {
            BaseDefinition main = state.Definition.ColocatedPort(b) ?? b;
            return GarrisonTimes * PortAssaultTables.GarrisonBattalions(main.kind, state.IsDepot(main));
        }

        // A keyed landing's record settled (once): its outcome, why, when.
        public static void Settle(CampaignState state, SideAiState ai, InvasionTask task, string outcome, string why)
        {
            EnemyLanding landing = RecordOf(ai, task?.EnemyLandingKey);
            if (landing == null || landing.Outcome != null)
                return;
            landing.Outcome = outcome;
            landing.Why = why;
            landing.SettledAt = state.Now;
        }

        // ((Package B: "next only after the last is settled" must never wait forever) At the end of each of the side's plans
        // (Commander.PlanRound): a landing whose force was made (GroupId) and is still open but whose keyed task no longer exists (taken away by
        // an order that should never have touched it, or its group gone some other way than the plan's dead-task sweep, which settles it
        // beaten) is settled called off, why said. A loop over the side's few open landings.
        public static void SettleOrphans(CampaignState state, SideAiState ai)
        {
            if (ai == null || ai.Landings.Count + ai.Distractions.Count == 0)
                return;
            // ((P6, D) A distraction's landing (a small landing, a feint) too; an offensive's or a demonstration's group has no landing task.)
            foreach (EnemyLanding landing in ai.Landings.Concat(ai.Distractions.Where(d => d.Kind == EnemyLanding.SmallLanding || d.Kind == EnemyLanding.Feint)))
            {
                if (landing.Outcome != null || landing.GroupId == 0 || ai.Tasks.Any(t => t is InvasionTask { EnemyLandingKey: string key } && key == landing.Key))
                    continue;
                landing.Outcome = EnemyLanding.CalledOff;
                landing.Why = state.TaskForces.Any(t => t.Id == landing.GroupId) ? "its landing order taken away" : "its group gone";
                landing.SettledAt = state.Now;
            }
        }

        // ((Package B) A contact its commanders settled in the step (CommandBattles: CampaignSim.OnCommanderSettled) never reached
        // him: not the first battle the fast-forward stops at, which stays the first that does.)
        public static void Unmet(CampaignState state, Engagement engagement)
        {
            // (By the contact's id, its task maybe already gone with the battle applied.)
            if (engagement == null || engagement.Landing == null)
                return;
            foreach (SideAiState ai in state.AiSides.Values)
                if (ai != null)
                    foreach (EnemyLanding landing in ai.Landings.Concat(ai.Distractions))
                        if (landing.FirstContactId == engagement.Id)
                            landing.FirstContactId = 0;
        }

        // The record of the keyed landing in a landing's contact; null: none.
        private static EnemyLanding OfContact(CampaignState state, Engagement engagement)
        {
            Landing landing = engagement?.Landing;
            if (landing == null || landing.AttackerSideId == null || state.IsPlayerSide(landing.AttackerSideId)
                || !state.AiSides.TryGetValue(landing.AttackerSideId, out SideAiState ai) || ai == null)
                return null;
            return ai.TaskOf(landing.TaskForceId) is InvasionTask { EnemyLandingKey: string key } ? RecordOf(ai, key) : null;
        }

        // As a keyed landing's contact with the player is made (Invasions.Assault, its id given): its first, kept.
        public static void Contact(CampaignState state, Engagement engagement)
        {
            if (OfContact(state, engagement) is EnemyLanding landing && landing.FirstContactId == 0)
                landing.FirstContactId = engagement.Id;
        }

        // (It always stops) Whether `engagement` is the first battle of a keyed landing at a base of the player's side: the
        // fast-forward stops at it whatever his stops say (FastForward.Contact). Later contacts of the same landing follow his stops.
        public static bool FirstBattle(CampaignState state, Engagement engagement) =>
            OfContact(state, engagement) is EnemyLanding landing && landing.FirstContactId == engagement.Id && state.Base(engagement.Landing.BaseId) is BaseDefinition b
            && state.IsPlayerSide(state.OwnerOf(b.id));

        // A new big landing of `ai`'s side on `target`, decided now: its key, size (BigBattalions), the warned roll at the difficulty's odds
        // (Rhythm.Pace.Warned, seeded by the side and the landing's number), kept on the side. `warned`: given (F7's row), not rolled.
        public static EnemyLanding Decide(CampaignState state, SideAiState ai, BaseDefinition target, bool? warned = null) =>
            Decide(state, ai, target.id, BigBattalions(state, target), warned);

        // ((P6, C) The same for any place: `targetId` the base it is for (null: a beach alone), its battalions given.)
        private static EnemyLanding Decide(CampaignState state, SideAiState ai, string targetId, int battalions, bool? warned)
        {
            int n = ai.Landings.Count + 1;
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{ai.SideId}:landing:{n}:warned"));
            bool rolled = rng.NextDouble() < Rhythm.Of(state).Warned;
            var landing = new EnemyLanding
            {
                Key = $"{ai.SideId}:landing:{n}", TargetId = targetId, Battalions = battalions, DecidedAt = state.Now, Warned = warned ?? rolled,
            };
            ai.Landings.Add(landing);
            return landing;
        }

        // (A2's order, built here for F7's row) The side's ports a landing on `target` may start from: its ports and naval bases on the target's
        // sea (NavGrid.SameSea), not starved, within Commander.MaxConquestSailDays of it by the straight line at `knots`, the nearest first.
        public static List<BaseDefinition> Ports(CampaignState state, NavGrid nav, string sideId, BaseDefinition target, double knots) =>
            Ports(state, nav, sideId, state.Position(target), knots);

        // ((P6, C) The same for any place `at`: a beach's.)
        public static List<BaseDefinition> Ports(CampaignState state, NavGrid nav, string sideId, GeoPoint at, double knots)
        {
            double most = Math.Max(1, knots) * 24 * Commander.MaxConquestSailDays;
            return state.Definition.bases
                .Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == sideId && !Cast.Starved(state, b) && GeoPoint.DistanceNm(state.Position(b), at) <= most
                            && (nav == null || nav.SameSea(state.Position(b), at)))
                .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), at)).ThenBy(b => b.id, StringComparer.Ordinal).ToList();
        }

        // The landing ships of one class `battalions` need (`lift` a ship).
        public static int ShipsFor(int battalions, int lift) => (battalions + lift - 1) / lift;

        // Of a navy's landing ship classes `classes` (one ship class for the whole force), the one that lifts `battalions` with the least to spare,
        // then the fewest ships. (Package B: the force must never carry more than twice his garrison; with every navy's classes
        // today none is to spare: EnemyLandingSizeTests.EveryNavyLiftsTwiceTheGarrisonExactly.)
        public static string LiftClass(IEnumerable<string> classes, int battalions, Func<string, int> lift) =>
            classes.OrderBy(u => ShipsFor(battalions, lift(u)) * lift(u) - battalions).ThenBy(u => ShipsFor(battalions, lift(u))).ThenBy(u => u, StringComparer.Ordinal).First();

        private static int Lift(CampaignState state, string unit) => state.Definition.ground?.lift != null && state.Definition.ground.lift.TryGetValue(unit, out int n) ? n : 0;

        // (B9, A2) `landing`'s force made whole in its starting port now, sailing at `sailAt` (P6 rule 4: "the GM can create the landing force at
        // the starting port directly"): landing ships of a navy with lift at home at the target (Cast.LandingClassesAt: the cast's draw; the class
        // that lifts its battalions with the least to spare), escorts of that navy by the defence the side knows there (Commander.Wanted: 5 and
        // one more per 36 of it, 9 at most; Commander.RoleOf's escorts, never patrol craft), one group (the escorts merged as EscortLanding
        // merges them), made by the cast as any arrival in port (Cast.Place: its hulls named, filled and stored, ArrivalPurpose.Landing); the
        // port the first of Ports passing the cast's port test (Cast.Refusal: 300 nm from his movers, not looked at, not starved), or with
        // `force` (F7's second row) the nearest whatever the test says (`refused` then what the test said of it, the group made all the same).
        // Its InvasionTask set at once, keyed, NotBefore `sailAt`. Null and `refused` said: no navy with lift, no escort class, no port in
        // reach, none passing the test.
        public static TaskForce MakeForce(CampaignState state, CampaignAI ai, EnemyLanding landing, DateTime sailAt, bool force, out string refused)
        {
            refused = null;
            BaseDefinition target = state.Base(landing.TargetId);
            string side = SideOf(state, landing);
            // ((P6, C) A beach landing: its beach, not its port (the one it stands in for, if any).)
            bool onBeach = landing.CellId != null && landing.BeachPoint != null;
            GeoPoint? goal = onBeach ? landing.BeachPoint : target != null ? state.Position(target) : (GeoPoint?)null;
            if (goal == null || side == null)
            {
                refused = "no such landing";
                return null;
            }
            string name = onBeach ? $"the beach {ai.Context.Invasions?.BeachPlace(landing.CellId) ?? "at a beach"}" : target.name;
            Cast cast = ai.Cast;
            NavGrid nav = ai.Context.Orders?.Nav;
            // ((A2) A landing the plan decided keeps its navy's waters strictly (a Chinese-led force only within China's) and the
            // starting ports it saved (PortsTried, in order: Prepare); F7's is made at once, its ports found now.)
            bool decided = landing.PortsTried.Count > 0;
            Force made = Compose(state, ai, landing, side, goal.Value, name, onBeach ? DefenceNear(state, ai, side, goal.Value) : target, strict: decided, out refused);
            if (made == null)
                return null;
            SideAiState memory = ai.Memory(side);
            List<BaseDefinition> ports;
            if (decided)
                ports = landing.PortsTried.Select(state.Base).Where(b => b != null && b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == side && !Cast.Starved(state, b)).ToList();
            else
            {
                ports = Ports(state, nav, side, goal.Value, made.Knots);
                landing.PortsTried.Clear();
                landing.PortsTried.AddRange(ports.Select(b => b.id));
            }
            if (ports.Count == 0)
            {
                refused = $"no port of {side}'s within {Commander.MaxConquestSailDays} days' sailing of {name}";
                return null;
            }
            var arrival = new Arrival
            {
                SideId = side, Purpose = ArrivalPurpose.Landing, InPort = true, Decided = state.Now, Due = state.Now, Nation = made.Navy,
            };
            arrival.Classes.AddRange(made.Classes);
            arrival.Navies.AddRange(Enumerable.Repeat(made.Navy, made.Classes.Count));
            string first = null;
            BaseDefinition port = null;
            // (Forced: the nearest whatever the test says, what it said of it kept in `refused` for the row to tell.)
            if (force)
            {
                port = ports[0];
                refused = cast.Refusal(arrival, new Cast.Spot { PortId = port.id }) is string said ? $"{port.name}: {said}" : null;
            }
            foreach (BaseDefinition b in force ? new List<BaseDefinition>() : ports)
            {
                string why = cast.Refusal(arrival, new Cast.Spot { PortId = b.id }) ?? StormOnTheWay(state, ai, side, b, goal.Value, made.Knots, sailAt);
                if (why == null)
                {
                    port = b;
                    break;
                }
                first ??= $"{b.name}: {why}";
            }
            if (port == null)
            {
                refused = $"no port of {side}'s passes the test ({first})";
                return null;
            }
            arrival.PortId = port.id;
            // ((A2) Its number only once it is made: a refused try takes none, so the side's later arrivals' numbers replay the same.)
            arrival.Id = ++memory.ArrivalsMade;
            memory.Arrivals.Add(arrival);
            TaskForce group = cast.Place(arrival, force: true);
            if (group == null)
            {
                memory.Arrivals.Remove(arrival);
                if (!decided)
                    landing.PortsTried.Clear();
                refused = "the force could not be made";
                return null;
            }
            landing.PortId = port.id;
            landing.GroupId = group.Id;
            landing.CreateAt = state.Now;
            landing.SailAt = sailAt;
            landing.Battalions = ai.Context.Invasions?.Battalions(group) ?? made.Battalions;
            memory.Tasks.RemoveAll(t => t.MoverId == group.Id);
            // ((P6, C2) A beach landing's task carries its beach, no base: it lands there by its LandBeach mission, InvasionTask.KeyedBeach.)
            memory.Tasks.Add(onBeach
                ? new InvasionTask { Id = state.NextId(), MoverId = group.Id, Since = state.Now, CellId = landing.CellId, Beach = landing.BeachPoint, NotBefore = sailAt, EnemyLandingKey = landing.Key }
                : new InvasionTask { Id = state.NextId(), MoverId = group.Id, Since = state.Now, BaseId = target.id, NotBefore = sailAt, EnemyLandingKey = landing.Key });
            return group;
        }

        // ((Rework P8, package W: enemy fleets wait in port or hold short of a typhoon) Why a game-master landing force
        // may not be made in `port` for the weather (null: it may): its straight leg from the port to its goal, sailing at `sailAt` at its own
        // speed, meets a typhoon within the forecast (StormRules.Leg, as the commander's sends). Read once, before the force is made: the port
        // is passed over like one the cast's test refuses, and with none left P6's own failed try follows (Create: a later peak, LapseTries;
        // a small landing or feint: lapsed). After it is made nothing moves it (P6 call 4). Never F7's forced row (it skips the loop).
        private static string StormOnTheWay(CampaignState state, CampaignAI ai, string side, BaseDefinition port, GeoPoint goal, double knots, DateTime sailAt)
        {
            if (!StormRules.Enabled || !Cast.GameMasterSide(state, side) || !(ai.Context.Orders?.Weather?.Sample is Func<GeoPoint, DateTime, WeatherSample> sample))
                return null;
            return StormRules.Leg(sample, state.Position(port), goal, knots * Movement.ShipMapFactor, sailAt, carrier: false, out _);
        }

        // ((P6, C) The base of the other side's whose defence a beach landing's escorts are counted by (Commander.Wanted): of its bases within
        // Invasions.DefencesNm of the beach, the one the side knows best defended; null: none (5 escorts, the least).)
        internal static BaseDefinition DefenceNear(CampaignState state, CampaignAI ai, string side, GeoPoint beach)
        {
            string defender = EnemyLandingPlaces.Defender(state.Definition, side);
            var view = ai.View(side);
            return state.Definition.bases.Where(b => state.OwnerOf(b.id) == defender && GeoPoint.DistanceNm(state.Position(b), beach) <= Invasions.DefencesNm)
                .OrderByDescending(b => ai.Commander.KnownDefence(view, b)).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
        }

        // ((A2) What a landing's force is made of: its navy, its classes (the landing ships first, then the escorts) and its speed (the slowest).)
        internal sealed class Force
        {
            public string Navy;
            public List<string> Classes;
            public double Knots;
            public int Battalions;
        }

        // `landing`'s force as it would be made: landing ships of a navy with lift at home at the target (Cast.LandingClassesAt: the cast's draw;
        // `strict`, the plan's: only a navy whose waters allow the target, none else, so that a Chinese-led force sails only within China's
        // waters (the hold never has to turn it), the class that lifts its battalions with the least to spare), escorts of that navy
        // (Commander.RoleOf's escorts, never patrol craft) as many as landing.Escorts, or with none decided yet as the defence the side knows
        // there calls for (Commander.Wanted: 5 and one more per 36 of it, 9 at most), drawn by a roll seeded by its key (the same at its decision
        // and at its making). Null and `refused` said: no navy with lift (allowed there), no escort class.
        internal static Force Compose(CampaignState state, CampaignAI ai, EnemyLanding landing, string side, BaseDefinition target, bool strict, out string refused) =>
            Compose(state, ai, landing, side, state.Position(target), target.name, target, strict, out refused);

        // ((P6, C) For any place `at` (a beach's), named `name`, its escorts by the defence the side knows at `defence` (null: none).)
        internal static Force Compose(CampaignState state, CampaignAI ai, EnemyLanding landing, string side, GeoPoint at, string name, BaseDefinition defence, bool strict,
                                      out string refused)
        {
            refused = null;
            Cast cast = ai.Cast;
            IUnitCatalog catalog = ai.Context.Catalog;
            List<string> lifts = state.Definition.catalogue.Where(e => e.side == side && !e.aircraft && !e.ground && Lift(state, e.unit) > 0 && Exists(catalog, e.unit))
                .Select(e => e.unit).Distinct().OrderBy(u => u, StringComparer.Ordinal).ToList();
            if (lifts.Count == 0)
                lifts = state.TaskForces.Where(t => t.SideId == side).SelectMany(t => t.Ships).Select(s => s.UnitIni).Where(u => Lift(state, u) > 0 && Exists(catalog, u))
                    .Distinct().OrderBy(u => u, StringComparer.Ordinal).ToList();
            if (lifts.Count == 0)
            {
                refused = $"{side} has no navy with lift (no landing ship class)";
                return null;
            }
            List<string> here = strict && cast.HomeWatersOn ? lifts.Where(u => cast.Home.Allows(side, cast.Home.NationOfClass(side, u), at)).ToList() : cast.LandingClassesAt(side, lifts, at);
            if (here.Count == 0)
            {
                refused = $"no navy of {side}'s with lift may sail to {name} (its home waters)";
                return null;
            }
            int battalions = Math.Max(1, landing.Battalions);
            string lift = LiftClass(here, battalions, u => Lift(state, u));
            string navy = cast.Home.NationOfClass(side, lift);
            List<string> escortsAll = state.Definition.catalogue.Where(e => e.side == side && !e.aircraft && !e.ground && Lift(state, e.unit) == 0 && Exists(catalog, e.unit)
                                                                        && Commander.RoleOf(state, catalog, e.unit) == Commander.ShipRole.Escort)
                .Select(e => e.unit).Distinct().OrderBy(u => u, StringComparer.Ordinal).ToList();
            List<string> escortClasses = escortsAll.Where(u => cast.Home.NationOfClass(side, u) == navy).ToList();
            if (escortClasses.Count == 0)
                escortClasses = escortsAll;
            if (escortClasses.Count == 0)
            {
                refused = $"{side} has no escort class to sail with it";
                return null;
            }
            if (landing.Escorts <= 0)
                landing.Escorts = Commander.Wanted(defence != null ? ai.Commander.KnownDefence(ai.View(side), defence) : 0);
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{side}:{landing.Key}:escorts"));
            var classes = Enumerable.Repeat(lift, ShipsFor(battalions, Lift(state, lift))).ToList();
            // ((1.0.1 package 5, item 19: the enemy's numbers adapt to the size of the player's force) Its escorts
            // within the game master's cap (Rhythm.Room), never below the landing's least (Commander.EscortLeast, or what it wanted if fewer); the
            // landing's own Escorts kept as decided, so that more room later gives it its full count.)
            int escorts = landing.Escorts;
            if (Rhythm.Room(state, side) is int room && room < escorts)
                escorts = Math.Max(Math.Min(Commander.EscortLeast, landing.Escorts), room);
            for (int i = 0; i < escorts; i++)
                classes.Add(escortClasses[rng.Next(escortClasses.Count)]);
            return new Force { Navy = navy, Classes = classes, Knots = classes.Min(u => catalog.ShipSpeedKnots(u)), Battalions = battalions };
        }

        // The side a landing belongs to: the one whose Landings hold it.
        private static string SideOf(CampaignState state, EnemyLanding landing) =>
            state.AiSides.FirstOrDefault(s => s.Value?.Landings.Contains(landing) == true || s.Value?.Distractions.Contains(landing) == true).Key;

        private static bool Exists(IUnitCatalog catalog, string unit)
        {
            try
            {
                return catalog.Ship(unit) != null;
            }
            catch (KeyNotFoundException)
            {
                return false;
            }
        }
    }
}

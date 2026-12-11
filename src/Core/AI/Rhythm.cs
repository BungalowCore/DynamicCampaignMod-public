using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P3: a game master, like a father playing
    // with their child, there for the enjoyment of the player and not to be an equal) The game master's rhythm: HOW MUCH is sent against the
    // player, WHERE and WHEN. The cast (AI/Cast) brings and takes away; the commander (AI/Commander) tasks, through the gate (Allows). Run for each
    // enemy side at its plan round, before the cast places and before the commander plans (CampaignAI.Update), from the takeover on, on the plan
    // clock only, with its own saved done-through time (RhythmState.Through: a step run again adds nothing twice).
    // - The measure (Measure, one walk of the task forces and one of the side's tasks): per sea region (the sectors of the Command tab,
    //   SectorMap.SectorAt; the whole map is one without them, key ""), `ours` = the player's side's groups at sea there, convoys left out, a
    //   submarine group counted SubmarineWeight times, ships in port not at all; `committed` = the side's groups sent against something
    //   of his there (a chase of one of his movers, a convoy raid, a lane raid or barrier, a blockade, a search for one of his boats: Attacking),
    //   with the arrivals due for it; the day's share drawn in the difficulty's band (seeded per side, region and day), the top (the band's top
    //   times ours). In Career, `ours` is the whole side's; his own command's apart (Mine) for the peaks. Kept on the side's AI state
    //   (RhythmState.Pace) for the commander's gate and F7's readout.
    // - The gate (Allows, from Commander): a new attacking task in a region is refused when its committed would pass the top, and counted only
    //   once its box or chase is really given (R10); the defence within Commander.DefendingNm of its bases passes before it
    //   (Commander), and (the defence against his landing force heading for its land at any distance, uncounted: InterceptTask.
    //   AgainstLanding); homeward orders and the filler patrols never come to it; where he has nothing at sea (ours 0) nothing is paced (his
    //   lanes and ports are raided: lane raids go on); a whole ASW group may go a little over against a submarine. Back's
    //   quiet refuses all but the peak's region. A group beaten in its respite gets no attacking task anywhere (Commander.Beaten, R7).
    // - Everyday arrivals (Everyday): the commander first sends its free groups in reach at a region short of the day's share (Commander.
    //   SendToShare: what Commander.ShareSends takes, its surface groups fit to sail and its attack submarine groups, at
    //   his surface groups), ((R1: no more than the band's top at ONE group) at his groups one by one, the strongest first
    //   ((K5) in Career his own command's first), each no more than the band's top times its own counted strength (RegionPace.Groups,
    //   HisGroup, InOrder); where that, at the next plan, still leaves the region short (ShortSince), arrivals are decided for it through the
    //   cast against his groups still short of their own share (TargetFor), ((R2) each drawn to FIT THE GAP (Draw, Cast.Decide's fit: the
    //   template and size nearest that group's gap without passing its own top), ((K4) up to MostEverydayArrivals a region each Back
    //   period, each at a different group of his, while the region is short; a single group of his draws one), never a capital group,
    //   against a region of submarines a whole ASW group or a hunter submarine group, never patrol or coastal craft
    //   (nor anywhere else, the share's or a peak's, PatrolTemplate: leashed to its coast it could never be sent), with the lean (Lean) the
    //   difficulty's share of the time. One drawn against a boat of his searches a box near it by chance (Commander.SearchNear, R3), and every
    //   arrival is sent only where it can go (Commander.SendArrivals: CanReach, FarFromHome, the leash, R9).
    // - Back (QuietUntil): a battle the enemy lost in a region keeps it quiet for the Back hours (AfterBattle, from Battles.Apply): nothing new is
    //   sent against him there, nothing arrives for it, peaks, the defence of its own bases and ((R5e) the defence against his
    //   landing force heading for its land, at any distance: InterceptTask.AgainstLanding) excepted; and after a peak's 24 h.
    // - Over the top (OverTheTop): a region whose committed passes its top (he lost ships, or left) has its groups sent home, those he holds
    //   anything on; the others leave quietly (Cast.RemoveQuietly) or go home. ((R8) Never a task given before the takeover, nor a
    //   chase begun in the last peak within the Back hours after its 24 h: InPeakGrace.)
    // - Raiders stay (RaiderHeld): a group on a lane task (a lane raid, a barrier, a blockade) holds it RaiderStayHours from reaching its
    //   station; over the top, Back and leaving never touch it, the commander gives it no other work (Commander.Free), only its need of port
    //   (fuel, weapons, damage) or a lost battle (AfterBattleOrders) takes it off. ((R6) Only once the side has taken over: RunsFor. (R11) A
    //   chase of a convoy has no station, so no hold.)
    // - (No starting total, anywhere; the reserve of the first build went, both ways: SideAiState.TakeoverStrength is no rule, only
    //   F7's readout.) Who leaves (Leave, completely dynamic): a group the side has no use for (Use: a task that is not a filler, a
    //   "hold" patrol, ((K1a, K1b) a group the share could send (Commander.ShareSends) that can reach a group of his at sea or a port
    //   of his with warships in it within ReachNm, its base's home stock (K1c: its last one, at a main naval base its last three), a part in a
    //   landing of its side, arrived within the Back hours) for a whole Back period (RhythmState.NoUseSince) leaves through Cast.RemoveQuietly,
    //   the cast's own first, MostLeavesPerPlan a round, none in a region an arrival was decided for that day, never one its base keeps
    //   (HomeStockGuard). A beaten group (RhythmState.BeatenAt, AfterBattleOrders) leaves once home, without the Back wait; refused, it stays in
    //   port RestDays untasked (Commander.Resting), then is a group like any other.
    // - Home ports stocked (HomeStock): a naval base of the side, supplied, with no warship group of its
    //   side in port or within HomeStockNm stood empty the Back hours (RhythmState.EmptySince) gets one small group in port (a patrol or coastal
    //   template, else its smallest surface template; never capital: ArrivalPurpose.Home), through the port test and the last resort at that
    //   port only; apart from the share (not committed). ((K1c) A main naval base (a yard or its side's depot, MainBase) keeps three:
    //   short of them for the Back hours it gets one more a Back period, the second and third from its surface templates, never patrol craft
    //   nor capital.) Nothing else comes back by itself.
    // - Peaks (Peaks): one planned at a time and saved (RhythmState.Peak), about a day ahead (PlanAheadHours), due at the first of his offensive (an
    //   Admiralty operation of his under way or a landing of his: one to two days on), a lull (no battle for LullHours: a day on) and the beat
    //   (the last peak plus the interval, give or take BeatSlackDays); never before the rest after the last (the interval less RestLessDays),
    //   before day FirstPeakDay, nor while talks are open; put off PutOffDays after he lost a capital ship or a third of a force. Its region: where
    //   his strongest force at sea is when it is planned, and again ((K2) "the peak follows you") at its due time (Peak.AimAtDue; nothing
    //   of his at sea then: put off a day, the week not used up) (in Career, his own command's, sized on its strength there: the peak's factor on his
    //   command, the everyday share and top for the rest of the side there). For PeakHours from its due time its region's share and top are the
    //   peak's factor, arrivals for it are not held to one (MostPeakArrivalsPerPlan a round), one capital
    //   group at most comes with it, each kind of strike flies twice a day there (ExtraStrikes); then its region is quiet for the Back
    //   hours. The warned flag is rolled and kept for P7.
    // - The lean (Lean): the difficulty's share of the draws (seeded), ((rework P4, package A: table + what you just did) each
    //   draw with its own roll against the group it is drawn at, its answer his last move (A4: he sank a surface group of the side, a raid or a
    //   submarine) else the table by the kind of that task force (CounterOf: a landing force the raid; (both, always) any other
    //   group of his, escorts and ((1.0.1: so a carrier can get something else than a sub engagement) carrier groups included, the
    //   raid and a surface action group, in open ocean a missile submarine); the raid one more that day from its fields in reach (none in reach: nothing). Within "what kind, by where".
    // - (Rework P4, package A) The commander's counter in its share (Commander.SendToShare: of the nearest few, the group of the answer's kind
    //   first), his most exposed group first one plan in four (ExposedFirst, InOrder), and the return strike after his strike on one of its bases
    //   (OnStrikeLanded, Commander.ReturnStrikes), a counter raid: CounterRaidsPerDay a day on top of the everyday raids (CounterRaidAllowed).
    // - (Rework P4, package B-a: AI/RhythmAhead) Getting ahead of him: his route read once it has stood a plan (Ahead), an ambush or a cut across
    //   his bow once per task force a Back period, in the Counter share of the sends at it (B1), the wait and its end (B2), the warning's roll
    //   (B3), the seam with P5's hidden submarine (B4), a submarine on his carrier's way out (B5).
    // - (Rework P4, package B-b: AI/RhythmOperation) His accepted operation reinforced in the port at or nearest its target (B6, Reinforce), the
    //   peak his operation brings forward aimed at the region of the phase he is on (B7), and the doorstep peak after two days with nothing of
    //   his at sea (B8: NoneAtSeaSince, Peak.Doorstep, Commander.Doorstep).
    // - (Rework P4, package C: AI/RhythmAttack, AI/CommanderAttack) The timed attack: two or three arms on one task force of his at every
    //   peak (PeakAttack) and in the Counter share on ordinary days (AttackRoll: Draw, Commander.SendToShare), holding outside his contact
    //   range on their own bearings, the submarine ahead on his route, released together with the bombers over him (Commander.TimedAttacks),
    //   called off when an arm is beaten (CallOff, from AfterBattleOrders), ended when he enters port.
    internal sealed partial class Rhythm
    {
        // (Subs need to face much larger threats than a PT boat.) A submarine group of his counts this many times its rating in `ours`;
        // a region is one of submarines when more than SubmarineShare of its `ours` is.
        public const double SubmarineWeight = 2.5, SubmarineShare = 0.5;
        // (A task force or subs raiding a supply line should stay for a bit.) Two days.
        public const double RaiderStayHours = 48;
        // Peaks: their length, the rest after one (the interval less this), the beat's slack, the lull, when one after his offensive is due, the
        // putting off after his heavy loss, the first day of war one may come, how far ahead it is decided.
        public const double PeakHours = 24, RestLessDays = 2, BeatSlackDays = 1.5, LullHours = 48, LullDueHours = 24, OffensiveLeastDays = 1, OffensiveMostDays = 2,
                            PutOffDays = 2, FirstPeakDay = 3, PlanAheadHours = 24;
        // ((Rework P7, package B: hours for attacks, a peak warned about 12 hours ahead) How far before its due time a peak
        // is aimed (its region fixed: the warning's moment), and the least time from that aim to its due time (a peak planned or aimed later is
        // due this long after: a warned peak always has its lead). Proposed. ((P7) A WARNED peak only:
        // an unwarned one is aimed at its due time and starts then, as before P7.)
        public const double WarnAheadHours = 12;
        // ((P7: can still be put off a day) How often an aimed peak is put off at its due time for want of
        // him at sea in its region before it is dropped and planned again (Peak.EmptyPutOff).
        public const int EmptyPutOffMost = 1;
        // How far a group of the side counts as in reach of his groups in a region (the commander's own intercept reach).
        public const double ReachNm = Commander.InterceptReachNm;
        // A force of his has taken heavy losses when this share of its ships in a battle were sunk (or a capital ship of it).
        public const double HeavyForceShare = 1.0 / 3;
        public const int MostPeakArrivalsPerPlan = 3, MostLeavesPerPlan = 2;
        // (No warship group of its side in port or within 100 nm.) How near its naval base a group keeps it stocked.
        public const double HomeStockNm = 100;
        // ((Rework P4, package A, counters) (Sometimes the exposed one, 1 time in 4, a fixed number, not by
        // difficulty) How often the everyday share goes first at his most exposed group, rolled once per region and plan; his group is exposed with
        // no other group of his at sea within the join range of its waters (ContactRanges.SurfaceJoinNm) plus ExposedSlackNm for his movement.
        // (Counter raids on top.) At most CounterRaidsPerDay of P4's raids (the return strike, the timed attack's bombers, a cripple's raid) a game day, side-wide, apart from
        // the everyday limits. (A4) His last move kept LastMoveHours; (A6) his strike on a base answered within ReturnStrikeHours.
        public const double ExposedShare = 1.0 / 4, ExposedSlackNm = 30, LastMoveHours = 48, ReturnStrikeHours = 24;
        public const int CounterRaidsPerDay = 2;

        // The difficulty's pace: the everyday band (the share of his strength in a region sent against
        // him), the peak's factor and how many days apart, how often a peak is warned (P7's), Back (how long a region stays quiet after he beat the
        // enemy's force there), Counter (how often a drawn group leans to the kind that beats his weak arm).
        // ((Rework P4, B3) An ambush's own warned share was here: (Rework P7: the Pace's
        // AmbushWarned share goes) gone with its roll; an ambush is never warned of.)
        // ((Rework P5, B4: Easy 1 in 6, Normal 1 in 4, Hard 1 in 3 a game day for each task force of his in submarine
        // waters) HiddenSub: the day's chance of the surprise submarine for each such task force (AI/HiddenSubs; the fleet's 7 days apart).)
        // ((1.0.1 package 5: the enemy's fleet adapts to the size of the player's, by
        // difficulty: 1.2 / 1.5 / 1.8) Cap: the game master's warships afloat at most this many times the player's side's (AI/RhythmCap).
        public readonly struct Pace
        {
            public readonly double Low, High, PeakFactor, PeakEveryDays, Warned, BackHours, Counter, HiddenSub, Cap;

            public Pace(double low, double high, double peakFactor, double peakEveryDays, double warned, double backHours, double counter, double hiddenSub, double cap = 1.5)
            {
                Cap = cap;
                HiddenSub = hiddenSub;
                Low = low;
                High = high;
                PeakFactor = peakFactor;
                PeakEveryDays = peakEveryDays;
                Warned = warned;
                BackHours = backHours;
                Counter = counter;
            }
        }

        // Easy, Normal, Hard (CampaignState.Difficulty's order).
        public static readonly Pace[] Table =
        {
            new Pace(0.5, 0.7, 1.5, 9, 0.9, 36, 1.0 / 4, 1.0 / 6, 1.2),
            new Pace(0.6, 0.9, 2.0, 7, 0.75, 24, 1.0 / 3, 1.0 / 4, 1.5),
            new Pace(0.8, 1.1, 2.5, 5, 0.5, 12, 1.0 / 2, 1.0 / 3, 1.8),
        };

        public static Pace Of(Difficulty difficulty) => Table[Math.Max(0, Math.Min(Table.Length - 1, (int)difficulty))];

        // ((Rework P8, package H: scripted, then a gentle game master) The tutorial's game master, once its hold is lifted, on Easy
        // whatever the start screen said (AI/Hold.Lifted).)
        public static Pace Of(CampaignState state) => Of(AI.Hold.Lifted(state) ? Difficulty.Easy : state.Difficulty);

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Cast _cast;
        private readonly AiContext _context;

        public Rhythm(CampaignState state, IUnitCatalog catalog, Cast cast, AiContext context)
        {
            _state = state;
            _catalog = catalog;
            _cast = cast;
            _context = context;
        }

        // (The tests' check that nothing of it runs between plans: Run's bodies run so far.)
        public int Runs { get; private set; }

        // The sea region under a place: its sector's id, "" without sectors (the whole map one region).
        public static string RegionKey(CampaignState state, GeoPoint at) => state.Sectors?.SectorAt(at) ?? "";

        // (The area is the sea region.) Whether the campaign has sea regions to pace by (SectorMap): every campaign of the mod; not the
        // tests' frozen campaign, where nothing is measured, gated nor sent by the rhythm.
        public static bool Paced(CampaignState state) => state?.Sectors != null;

        // --- The round --------------------------------------------------------------------------------------------------------------

        // The rhythm's round for `sideId` (CampaignAI.Update, before the cast's): once a plan round, from the takeover on.
        // (The round of the takeover itself too: the cast takes over right after ((1.0.1 package 5, "1. Take over at once") at its first plan
        // round: Cast.TakeOver); so the commander's first plan under the game master is already paced.) Not in a world without sea regions (no
        // sectors: only the tests' frozen campaign; every campaign of the mod has 12 to 17): there is no region to measure.
        public void Run(string sideId, SideAiState ai)
        {
            if (ai == null || !Cast.GameMasterSide(_state, sideId) || !(ai.TakenOver || Cast.TakeOverAtOnce || Cast.OpeningSettled(ai)) || !Paced(_state))
                return;
            RhythmState r = ai.Rhythm;
            if (r.Through != default && r.Through >= _state.Now)
                return;
            r.Through = _state.Now;
            Runs++;
            _styledAttacks.Clear();
            Measure(sideId, ai);
            // (The takeover's own round: measured for the gate only; its peaks, arrivals and leaving from the next, the takeover's time kept.)
            if (!ai.TakenOver)
                return;
            Peaks(sideId, ai);
            // ((Rework P9, F) The battle elsewhere, after the peaks (it reads them): AI/RhythmSurge.)
            Surges(sideId, ai);
            // ((Rework P8, package R1) Red Storm Rising's crossings, after the peaks (their lead reads the next).)
            Crossings(sideId, ai);
            OverTheTop(sideId, ai);
            Everyday(sideId, ai);
            // ((Rework P4, B6) His accepted operation's reinforcement, apart from the share.)
            Reinforce(sideId, ai);
            // (The arrivals of the round first, then who leaves: none where one was decided today.)
            HomeStock(sideId, ai);
            Leave(sideId, ai);
            // ((1.0.1 package 5, item 19) Then, over the cap, the trim: AI/RhythmCap.)
            Trim(sideId, ai);
            // ((1.0.1 package 6) And over the air cap, its aircraft's: AI/RhythmAirCap.)
            AirTrim(sideId, ai);
        }

        // --- The measure --------------------------------------------------------------------------------------------------------------

        // A group's strength as the rhythm measures it (Commander's: each ship's three ratings, a carrier's wing in hers), a submarine group of his
        // SubmarineWeight times (`his`).
        public double StrengthOf(TaskForce group, bool his = false) =>
            Commander.StrengthOf(_catalog, group) * (his && Submarines(group) ? SubmarineWeight : 1);

        private bool Submarines(TaskForce t) => t.Ships.Count > 0 && t.Ships.All(s => _catalog.IsSubmarine(s.UnitIni));

        // ((One walk of the task forces) The groups by id, made at each Measure and read by it and the round's OverTheTop.)
        private readonly Dictionary<int, TaskForce> _groups = new Dictionary<int, TaskForce>();

        private TaskForce GroupById(int id) => _groups.TryGetValue(id, out TaskForce t) ? t : null;

        // Each region's numbers now (see the class): RhythmState.Pace made anew, CommittedIn with it.
        public void Measure(string sideId, SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            r.Pace.Clear();
            r.CommittedIn.Clear();
            _groups.Clear();
            foreach (TaskForce t in _state.TaskForces)
                _groups[t.Id] = t;
            // (The routes read at an earlier minute let go (Ahead's cache keeps the minute only).)
            foreach (int stale in _ahead.Where(a => a.Value.At != _state.Now).Select(a => a.Key).ToList())
                _ahead.Remove(stale);
            Pace pace = Of(_state);
            foreach (string key in r.FoughtAt.Where(f => (_state.Now - f.Value).TotalHours >= pace.BackHours).Select(f => f.Key).ToList())
                r.FoughtAt.Remove(key);
            CommandTree tree = Career.On(_state) ? _state.Command : null;
            bool post = tree != null && tree.HasPost && tree.PlayerNode != null;
            var hisGroups = new Dictionary<int, HisGroup>();
            // ((Rework P6, E: the bait) The side's lures, once a plan.)
            List<GeoPoint> lures = Lures(ai);
            RegionPace At(string region)
            {
                if (!r.Pace.TryGetValue(region, out RegionPace p))
                    r.Pace[region] = p = new RegionPace { Region = region };
                return p;
            }
            // ((1.0.1 package 7, the far-sea rule) The side's supplied naval bases, once a plan: each group of his read against them once.)
            List<GeoPoint> homes = FarHomes(sideId);
            foreach (TaskForce t in _state.TaskForces)
            {
                if (!t.AtSea || t.Convoy != null || !_state.IsPlayerSide(t.SideId) || t.Ships.Count == 0)
                    continue;
                RegionPace p = At(RegionKey(_state, t.Position));
                // ((1.0.1 package 7: the game master's engagements tuned down the further away they are from port, sub spam in
                // the Atlantic significantly reduced without removing it, with a steep drop) His group counted at its far-sea
                // factor (FarFactor): so the everyday share at it and in its region, their tops, the arrivals drawn for them and a peak's
                // factor there all fall with its distance from the side's ports.)
                double far = _state.NoFarSea ? 1 : FarFactor(FarNm(t.Position, homes));
                double raw = Commander.StrengthOf(_catalog, t), counted = (Submarines(t) ? raw * SubmarineWeight : raw) * far;
                p.Ours += counted;
                if (Submarines(t))
                    p.Submarines += counted;
                if (raw > p.StrongestStrength || raw == p.StrongestStrength && t.Id < p.StrongestId)
                    (p.StrongestStrength, p.StrongestId, p.StrongestAt) = (raw, t.Id, t.Position);
                bool mine = post && tree.NodeOf(t.Id) is CommandNode node && tree.Inside(node);
                if (mine)
                {
                    p.Mine += counted;
                    if (raw > p.MineStrongestStrength || raw == p.MineStrongestStrength && t.Id < p.MineStrongestId)
                        (p.MineStrongestStrength, p.MineStrongestId, p.MineStrongestAt) = (raw, t.Id, t.Position);
                }
                var his = new HisGroup { Id = t.Id, Counted = counted, Submarine = Submarines(t), Mine = mine, At = t.Position, Far = far };
                // ((Rework P6, E) Heading for a distraction of the side, run by himself: P4's passes take it first (InOrder).)
                his.Baited = !his.Submarine && Baited(t, mine, post, lures);
                p.Groups.Add(his);
                hisGroups[t.Id] = his;
            }
            // ((Rework P4, A5) Each surface group of his with no other group of his at sea within the join range of its waters plus
            // ExposedSlackNm: exposed (InOrder's exposedFirst). Once a plan, over his groups at sea only.)
            NavGrid nav = _context?.Orders?.Nav;
            foreach (HisGroup g in hisGroups.Values)
            {
                if (g.Submarine)
                    continue;
                double nm = Battles.RangesAt(nav, g.At).SurfaceJoinNm + ExposedSlackNm;
                g.Exposed = hisGroups.Values.All(o => o == g || GeoPoint.DistanceNm(o.At, g.At) > nm);
            }
            // ((Rework P4, B8) Since when nothing of his has been at sea (convoys not counted; in Career none of his command's): set at the
            // first plan with none, cleared when one sails.)
            if (post ? hisGroups.Values.Any(g => g.Mine) : hisGroups.Count > 0)
                r.NoneAtSeaSince = default;
            else if (r.NoneAtSeaSince == default)
                r.NoneAtSeaSince = _state.Now;
            // ((B8: "counted and gated in his port's region (the lane raider too, whatever region LaneTask.Center lies in)") The doorstep's boxes
            // while their groups keep them.)
            foreach (int gone in r.DoorstepCounted.Keys.Where(id => !(ai.TaskOf(id) is LaneTask)).ToList())
                r.DoorstepCounted.Remove(gone);
            // ((Rework P4, A4) His last moves kept LastMoveHours.)
            foreach (int gone in r.LastMove.Where(m => (_state.Now - m.Value.At).TotalHours >= LastMoveHours).Select(m => m.Key).ToList())
                r.LastMove.Remove(gone);
            // ((Rework P4, B) His routes as they stand (SeeRoutes), the ambushes and the submarine records kept their hours.)
            SeeRoutes(r);
            Forget(sideId, r);
            // ((Rework P4, C) The timed attacks kept their hours after their end.)
            ForgetAttacks(r);
            // ((Rework P4, D) The jobs done, cripples, limping groups' gaps and known groups' moves their hours.)
            ForgetKnown(r);
            // ((Rework P6, D6) Yesterday's surprises.)
            ForgetSurprises(_state, r);
            foreach (AiTask task in ai.Tasks)
                if (Attacking(task) is GeoPoint aim && GroupById(task.MoverId) is TaskForce group)
                {
                    string region = task is LaneTask && r.DoorstepCounted.TryGetValue(group.Id, out string door) ? door : RegionKey(_state, aim);
                    RegionPace p = At(region);
                    double strength = StrengthOf(group);
                    p.Committed += strength;
                    // (In Career, what is sent at his own command apart: the peak's part is measured on it.)
                    if (post && task is InterceptTask chase && tree.NodeOf(chase.TargetId) is CommandNode target && tree.Inside(target))
                        p.CommittedMine += strength;
                    // ((R1) And at the group of his it is sent at: a chase's target, a search for one of his boats.)
                    if (TargetOf(task) is int targetId && hisGroups.TryGetValue(targetId, out HisGroup at))
                        at.Committed += strength;
                    r.CommittedIn[group.Id] = region;
                }
            foreach (Arrival due in ai.Arrivals)
            {
                // ((1.0.1, game master takeover, package 2: "Rhythm.cs:347-350 count Lane while due") A lane raider decided and not yet placed
                // counts in its region as an everyday arrival does, and placed until its box is given (as a placed everyday arrival not sent on,
                // so that the gate lets it take its box); then its box counts (Attacking), never its idle group after.)
                if (due.Purpose == ArrivalPurpose.Lane ? due.Sent : due.Purpose != ArrivalPurpose.Everyday && due.Purpose != ArrivalPurpose.Peak)
                    continue;
                double strength;
                if (due.GroupId == 0)
                    strength = _cast.StrengthOf(due.Classes);
                // (One placed and not sent on (its target gone into port, or a boat of his left to the hunt) still counts
                // for its region while its record is kept (Cast.PlacedKeepHours) and it is neither tasked elsewhere nor on its way home: what
                // the old count of the groups in reach did for it, so that its region doesn't draw another each plan.)
                else if (!r.CommittedIn.ContainsKey(due.GroupId) && GroupById(due.GroupId) is TaskForce placed
                         && ai.TaskOf(placed.Id) is null or StationTask { Homeward: false } or PatrolTask or LaneTask { Kind: LaneTask.Hunt })
                {
                    strength = StrengthOf(placed);
                    r.CommittedIn[placed.Id] = due.Region ?? "";
                }
                else
                    continue;
                RegionPace p = At(due.Region ?? "");
                p.Committed += strength;
                if (post && due.Purpose == ArrivalPurpose.Peak)
                    p.CommittedMine += strength;
                // ((R1) And at the group of his it was drawn against, while that is still at sea in the region.)
                if (due.TargetId != 0 && hisGroups.TryGetValue(due.TargetId, out HisGroup target) && p.Groups.Contains(target))
                    target.Committed += strength;
            }
            Peak peak = PeakUnderWay(ai);
            // ((Rework P9, E: a soft brake both ways) In Career below the theatre post, the allied part of each region (his side's
            // groups outside his command: Ours less Mine, and each group not Mine) at the brake's factor (AlliedWar.BrakeFactor: 1.15 when his
            // side is ahead, 0.85 when behind, proposed); his command's part (Mine, MineTop, his groups) never. At 1 the old sums, unchanged.)
            double braked = post ? AlliedWar.BrakeFactor(_state) : 1;
            // ((Rework P9, F3) The battle elsewhere under way: its region's allied part at the peak's factor (times the brake) for its 24 h.)
            Surge surge = post && SurgesOn ? SurgeUnderWay(_state, ai) : null;
            foreach (RegionPace p in r.Pace.Values)
            {
                bool peakHere = peak != null && peak.Region == p.Region;
                // ((P9) Where a group of his command is at sea, the whole region as before P9, its allied groups
                // too: what is sent at them there counts in the region's total that fills his groups (AlliedWar.BrakeSparesHisRegions).)
                bool spared = p.Mine > 0 && AlliedWar.BrakeSparesHisRegions;
                double brake = spared ? 1 : braked;
                bool surgeHere = surge != null && surge.Region == p.Region && !spared;
                double day = DayShare(_state, sideId, p.Region, pace);
                double aDay = surgeHere ? pace.PeakFactor : day, aHigh = surgeHere ? pace.PeakFactor : pace.High, aLow = surgeHere ? pace.PeakFactor : pace.Low;
                p.Factor = peakHere ? peak.Factor : 1;
                // ((A peak aimed at his command makes the region quieter for 24 h) In Career the peak is added on his
                // command (MineTop: the factor times Mine) and the rest of the side in the region keeps its everyday share and top; elsewhere the
                // whole region at the peak's factor. (The free groups are sent at that share, Commander.SendToShare; but Everyday
                // skips the peak's region for its 24 h, so the allies' groups there draw no everyday arrival meanwhile; whether they should is
                // an open question.))
                p.MineTop = peakHere && post ? peak.Factor * p.Mine : 0;
                if (brake == 1 && !surgeHere)
                {
                    p.Share = !peakHere ? day * p.Ours : post ? day * (p.Ours - p.Mine) + p.MineTop : peak.Factor * p.Ours;
                    p.Top = !peakHere ? pace.High * p.Ours : post ? pace.High * (p.Ours - p.Mine) + p.MineTop : peak.Factor * p.Ours;
                }
                else
                {
                    double allied = brake * (p.Ours - p.Mine);
                    p.Share = !peakHere ? day * p.Mine + aDay * allied : aDay * allied + p.MineTop;
                    p.Top = !peakHere ? pace.High * p.Mine + aHigh * allied : aHigh * allied + p.MineTop;
                }
                // ((R1) Each group's own share and top, the same factors on its own counted strength: their sums are
                // the region's.)
                foreach (HisGroup g in p.Groups)
                {
                    bool peakOnIt = peakHere && (!post || g.Mine);
                    bool ally = post && !g.Mine;
                    double f = ally ? brake : 1;
                    g.Share = (peakOnIt ? peak.Factor : (ally ? aDay : day) * f) * g.Counted;
                    g.Top = (peakOnIt ? peak.Factor : (ally ? aHigh : pace.High) * f) * g.Counted;
                    g.Least = (peakOnIt ? peak.Factor : (ally ? aLow : pace.Low) * f) * g.Counted;
                }
                // ((Rework P8, package R1: a crossing he sinks is NOT replaced) A peak under way in a crossing region: the
                // crossings he sank since the last such peak taken off its share and top, once (kept on the peak), each group's in proportion.)
                if (peakHere && CrossingsRun && Cast.CrossTo(_state, p.Region))
                {
                    if (!peak.CrossingCutTaken)
                    {
                        peak.CrossingCut = ai.Crossing.SunkStrength;
                        ai.Crossing.SunkStrength = 0;
                        peak.CrossingCutTaken = true;
                    }
                    if (peak.CrossingCut > 0)
                    {
                        double share = p.Share > 0 ? Math.Max(0, p.Share - peak.CrossingCut) / p.Share : 1;
                        double top = p.Top > 0 ? Math.Max(0, p.Top - peak.CrossingCut) / p.Top : 1;
                        p.Share *= share;
                        p.Top *= top;
                        p.MineTop *= top;
                        foreach (HisGroup g in p.Groups)
                        {
                            g.Share *= share;
                            g.Least *= share;
                            g.Top *= top;
                        }
                    }
                }
            }
        }

        // ((R1) The group of his a task of the side is sent at: a chase's target, or the boat a search is for (a
        // LaneTask.Hunt keyed "hunt:<its id>"); else null.)
        // ((1.0.1, game master takeover, package 1) Never the home defence of the game master's own round (InterceptTask.HomeDefence): uncounted.)
        public static int? TargetOf(AiTask task)
        {
            switch (task)
            {
                case InterceptTask { Homeward: false, AgainstLanding: false, HomeDefence: false } chase:
                    return chase.TargetId;
                case LaneTask { Kind: LaneTask.Hunt } hunt when hunt.Lane != null && hunt.Lane.StartsWith(LaneTask.Hunt + ":")
                                                              && int.TryParse(hunt.Lane.Substring(LaneTask.Hunt.Length + 1), System.Globalization.NumberStyles.Integer,
                                                                              System.Globalization.CultureInfo.InvariantCulture, out int boat):
                    return boat;
                default:
                    return null;
            }
        }

        // ((R1: what is left of the region's share goes at his next strongest group, and so on down) The groups of his
        // in a region in the order the side's share goes at them: in Career his own command's first (`mineFirst`; K5: the player's command
        // first, every day, not only at a peak); then by counted strength, the
        // strongest first (ties by id). `submarines`: his boats only (a region of submarines) or his surface groups only (a boat
        // in a region of surface groups is left to the hunt, as SendToShare leaves it).
        // ((Rework P4, A5: sometimes the exposed one) `exposedFirst` (ExposedFirst's roll): his weakest exposed surface group
        // (HisGroup.Exposed) first, then the rest as above; in Career, while his command has a group there, his command's exposed group only.
        // None exposed: as above. Never his boats' order.
        // ((Rework P6, E, the bait) His surface groups heading for a distraction of the side (HisGroup.Baited) before all the rest, in the order
        // above among themselves: "taken first"; the exposed one's turn after them.)
        public static IEnumerable<HisGroup> InOrder(RegionPace pace, bool submarines, bool mineFirst, bool exposedFirst = false)
        {
            IEnumerable<HisGroup> ordered = pace.Groups.Where(g => g.Submarine == submarines).OrderBy(g => mineFirst && !g.Mine ? 1 : 0).ThenByDescending(g => g.Counted).ThenBy(g => g.Id);
            bool baited = !submarines && pace.Groups.Any(g => g.Baited);
            if ((!exposedFirst || submarines) && !baited)
                return ordered;
            List<HisGroup> list = ordered.ToList();
            if (exposedFirst && !submarines)
            {
                bool mine = mineFirst && list.Any(g => g.Mine);
                HisGroup first = list.Where(g => g.Exposed && (!mine || g.Mine)).OrderBy(g => g.Counted).ThenBy(g => g.Id).FirstOrDefault();
                if (first != null)
                {
                    list.Remove(first);
                    list.Insert(0, first);
                }
            }
            return baited ? list.Where(g => g.Baited).Concat(list.Where(g => !g.Baited)).ToList() : list;
        }

        // ((Rework P4, A5) Whether the everyday share goes first at his most exposed group in `region` at this plan: ExposedShare of the plans,
        // seeded by the game, the side, the region and the minute (the same for Everyday and Commander.SendToShare at one plan); never at a peak.)
        public static bool ExposedFirst(CampaignState state, SideAiState ai, string sideId, string region) =>
            !PeakOn(state, ai, region)
            && new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{sideId}:exposed:{region ?? ""}:{state.Now:yyyyMMddHHmm}")).NextDouble() < ExposedShare;

        // Whether most of a region's `ours` is submarines.
        public static bool OfSubmarines(RegionPace pace) => pace.Submarines > SubmarineShare * pace.Ours;

        // The day's share in a region: drawn in the difficulty's band, the same all day (seeded by the game, the side, the region, the day).
        public static double DayShare(CampaignState state, string sideId, string region, Pace pace)
        {
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{sideId}:share:{region}:{state.Now:yyyyMMdd}"));
            return pace.Low + (pace.High - pace.Low) * rng.NextDouble();
        }

        // Where a task of the side aims at something of the player's (its target's place now, a lane task's middle), or null: a chase of one of his
        // movers (not homeward), a convoy raid among them; a lane raid, a barrier on his lanes, a blockade of his port, a search for one of his
        // boats. Not its homeward orders, filler patrols, stations, scouts, escorts, covers, landings; ((the defence against his landing
        // force passes at any distance and is not counted) nor a chase of a landing force of his heading for its land: InterceptTask.
        // AgainstLanding). ((1.0.1, game master takeover, package 1) Nor the home defence of the game master's own round within DefendingNm of
        // its bases (InterceptTask.HomeDefence: kept, uncounted).)
        public GeoPoint? Attacking(AiTask task)
        {
            switch (task)
            {
                case InterceptTask { Homeward: false, AgainstLanding: false, HomeDefence: false } chase when _state.Mover(chase.TargetId) is Mover target && _state.IsPlayerSide(target.SideId):
                    return target.Position;
                // ((Rework P6, D1: "distractions come on top of the usual enemy strength") Never a distraction's box: neither counted nor gated.)
                case LaneTask lane when !lane.Distraction && (lane.Kind is null or Commander.LaneRaid or LaneTask.Blockade or LaneTask.SubBlockade
                                                              || lane.Kind == LaneTask.Hunt && lane.Lane != null && lane.Lane.StartsWith(LaneTask.Hunt + ":")):
                    return lane.Center;
                default:
                    return null;
            }
        }

        // --- The gate ----------------------------------------------------------------------------------------------------------------

        // (The commander may not send more than the band's top times ours into a region.) Whether `groupId` of `strength` may
        // be sent against something of his in `region` now (the commander has let the defence of its own bases by before): not in Back's quiet
        // (but in the peak's region); not where its committed would pass the top (a group already counted there adds nothing again), unless he has
        // nothing at sea there; `asw` (a whole ASW group or hunter at one of his boats) while the region is under its top. `commit`: the
        // group counted there from now on (its old region's count taken back).
        // ((Rework P4, D3) `rescue`: a fresh group sent to meet the chaser of a beaten group of the side: the one
        // thing that passes Back's quiet; the top and the commit as any.)
        public static bool Allows(CampaignState state, SideAiState ai, string region, double strength, int groupId, bool asw, bool commit, bool rescue = false)
        {
            if (!Paced(state))
                return true;
            RhythmState r = ai.Rhythm;
            region ??= "";
            bool peak = PeakOn(state, ai, region);
            // ((Rework P9, F3) Nor in the battle elsewhere's region during it: a first lost fight does not end it.)
            if (!peak && !rescue && Quiet(state, ai, region) && !(SurgePassesQuiet && SurgeOn(state, ai, region)))
                return false;
            if (!r.Pace.TryGetValue(region, out RegionPace pace) || pace.Ours <= 0)
                return true;
            string was = r.CommittedIn.TryGetValue(groupId, out string counted) ? counted : null;
            if (was == region)
                return true;
            if (pace.Committed + strength > pace.Top + 1e-6 && !(asw && pace.Committed < pace.Top - 1e-6))
                return false;
            if (commit)
            {
                pace.Committed += strength;
                if (was != null && r.Pace.TryGetValue(was, out RegionPace old))
                    old.Committed = Math.Max(0, old.Committed - strength);
                r.CommittedIn[groupId] = region;
            }
            return true;
        }

        // A region in Back's quiet now.
        public static bool Quiet(CampaignState state, SideAiState ai, string region) =>
            ai.Rhythm.QuietUntil.TryGetValue(region ?? "", out DateTime until) && state.Now < until;

        // --- Peaks -------------------------------------------------------------------------------------------------------------------

        // The side's peak under way now (its 24 h, talks not open), or null.
        public Peak PeakUnderWay(SideAiState ai) => PeakUnderWay(_state, ai);

        // ((K2) Not one past its due time still to be aimed at him (Peak.AimAtDue: the rhythm's next round aims it or puts it off).)
        // ((Rework P7, B1) Nor an aimed one not yet begun (Peak.Begun: the round at its due time may still put it off a day).)
        public static Peak PeakUnderWay(CampaignState state, SideAiState ai) =>
            ai.Rhythm.Peak is Peak p && !p.AimAtDue && (p.AimedAt == default || p.Begun) && state.Now >= p.Due && state.Now < p.Due.AddHours(PeakHours) && !state.WarWill.TalksOpen ? p : null;

        public static bool PeakOn(CampaignState state, SideAiState ai, string region) => PeakUnderWay(state, ai) is Peak p && p.Region == (region ?? "");

        // The side's peak seen to: one under way, its arrivals; one over, the rest and the quiet after it; none planned, the next
        // planned once its due time is within PlanAheadHours (see the class).
        private void Peaks(string sideId, SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            Pace pace = Of(_state);
            if (_state.WarWill.TalksOpen)
            {
                // ("none while talks are open") A peak planned is dropped (one still to be aimed too: it never began); the next is
                // planned once they close.
                // ((Rework P7, B1) An aimed one not yet begun too: a warning may have come and nothing follows.)
                if (r.Peak != null && (_state.Now < r.Peak.Due || r.Peak.AimAtDue || r.Peak.AimedAt != default && !r.Peak.Begun))
                    r.Peak = null;
                // ((Rework P6, A2) And a landing's anchored peak waiting: its landing is called off with the talks, EnemyLandings.Plan.)
                r.Anchored = null;
                if (r.Peak == null)
                    return;
            }
            if (r.Peak is Peak over && !over.AimAtDue && (over.AimedAt == default || over.Begun) && _state.Now >= over.Due.AddHours(PeakHours))
            {
                r.LastPeakDue = over.Due;
                r.LastPeakRegion = over.Region;
                r.Peaks++;
                DateTime quiet = over.Due.AddHours(PeakHours + pace.BackHours);
                if (!r.QuietUntil.TryGetValue(over.Region, out DateTime was) || was < quiet)
                    r.QuietUntil[over.Region] = quiet;
                r.Peak = null;
                r.OffensiveAt = default;
            }
            if (r.Peak is Peak planned)
            {
                // (Put off: "two days when he has just lost a capital ship or a third of a force".) ((Rework P6, A2) Never a landing's anchored
                // peak (Peak.FixedAt): its landing has sailed for it.)
                if (planned.FixedAt == default && _state.Now < planned.Due && r.HisLossAt != default && planned.Due < r.HisLossAt.AddDays(PutOffDays))
                {
                    planned.Due = r.HisLossAt.AddDays(PutOffDays);
                    planned.PutOff++;
                }
                // ((K2: the peak follows you) At its due time it is aimed at the region where his strongest force at sea
                // is then (PeakRegion, as when planned; Career: his command's), not where it was when planned; with nothing of his at sea then it
                // is put off a day and does not use up the week (not counted in Peaks, no rest after it: both come only once it is over). The
                // measure is made again for the region it now aims at.)
                // ((Rework P7, B1: hours for attacks) Aimed no longer at its due time but WarnAheadHours before it (the moment a
                // warned peak is warned of), by the same rules; a put-off here moves its due a day on. Then (B2) it is due WarnAheadHours after
                // the aim at the soonest, and its region never moves again.)
                // ((P7, K2 kept: the peak follows you; only a WARNED push's sea area is fixed) An unwarned
                // peak is aimed at its due time as before P7 (AimAhead 0): it follows him to the last.)
                if (planned.AimAtDue && planned.FixedAt == default && _state.Now >= planned.Due.AddHours(-AimAhead(planned)))
                {
                    DateTime putOff = (planned.Due > _state.Now ? planned.Due : _state.Now).AddDays(1);
                    // ((Rework P4, B7: the peak his operation brings forward lands in the area of the phase he is on) A peak for his
                    // offensive, while that operation is Active or the landing at sea: the region of its phase's place; nothing of his at sea
                    // there, put off a day, PhasePutOffMost times at most, then it follows him as built.)
                    RegionPace now = null;
                    if (planned.PhasePutOff < PhasePutOffMost && PhasePlace(planned) is GeoPoint place)
                    {
                        now = HisAtSea(r, RegionKey(_state, place));
                        if (now == null)
                        {
                            planned.Due = putOff;
                            planned.PutOff++;
                            planned.PhasePutOff++;
                            return;
                        }
                    }
                    now ??= PeakRegion(ai);
                    planned.Doorstep = null;
                    if (now != null)
                        planned.Region = now.Region;
                    // ((Rework P4, B8: both) Nothing of his at sea for DoorstepHours: not put off, at his doorstep.)
                    else if (LongInPort(r) && DoorstepPort() is BaseDefinition door)
                        (planned.Doorstep, planned.Region) = (door.id, RegionKey(_state, _state.Position(door)));
                    else
                    {
                        planned.Due = putOff;
                        planned.PutOff++;
                        return;
                    }
                    // ((Rework P8, package W5) Its aim under a storm now: put off once to just after it clears (StormPutOff), aimed again then.)
                    if (StormPutOff(ai, planned))
                        return;
                    planned.AimAtDue = false;
                    if (planned.Warned)
                        Aimed(planned);
                    Measure(sideId, ai);
                }
                // ((Rework P7, B1: the peak can still be put off a day, with nothing at sea there) An aimed (warned) peak at
                // its due time: nothing of his at sea in its region, put off a day, its region kept (not counted, no rest, as the aim's put-off);
                // else it begins. Never a landing's anchored peak (not aimed) nor one at his doorstep (aimed at him in port).)
                // ((P7: a day, never for ever) Put off so EmptyPutOffMost times (once); still nothing of his there at its next
                // due time, it is dropped, not counted (no rest, no quiet: the week not used up), and planned again below by the existing rules:
                // at his strongest force at sea, or his doorstep after DoorstepHours in port, 12 hours ahead, warned again if its roll was.)
                if (planned.AimedAt != default && !planned.Begun && _state.Now >= planned.Due)
                {
                    if (planned.FixedAt == default && planned.Doorstep == null && HisAtSea(r, planned.Region) == null)
                    {
                        if (planned.EmptyPutOff < EmptyPutOffMost)
                        {
                            planned.Due = _state.Now.AddDays(1);
                            planned.PutOff++;
                            planned.EmptyPutOff++;
                            return;
                        }
                        r.Peak = null;
                    }
                    else
                    {
                        planned.Begun = true;
                        // (Measured again now it is under way: its region's share and top are the peak's from this round.)
                        Measure(sideId, ai);
                    }
                }
                if (r.Peak == planned)
                {
                    // ((B8) The doorstep has no RegionPace (pace.Top 0): its own path, the commander's (Commander.Doorstep).)
                    if (PeakUnderWay(ai) == planned && planned.Doorstep == null)
                        PeakArrivals(sideId, ai, planned);
                    return;
                }
            }
            if (_state.WarWill.TalksOpen)
                return;
            // ((Rework P6, A2) A big landing's peak anchored while the last was under way: the peak now, as it was fixed (no forecast, no aim).)
            if (r.Anchored is Peak anchored)
            {
                r.Peak = anchored;
                r.Anchored = null;
                if (PeakUnderWay(ai) == anchored)
                {
                    Measure(sideId, ai);
                    PeakArrivals(sideId, ai, anchored);
                }
                return;
            }
            var (due, why) = NextPeak(sideId, ai);
            if ((due - _state.Now).TotalHours > PlanAheadHours)
                return;
            // (Its region: where his strongest force at sea is, his own command's in Career; none at sea, none planned yet.)
            // ((Rework P4, B7) For his offensive: its operation or landing kept; one due now aimed at its phase's region where he is at sea there.
            // (B8) None at sea for DoorstepHours: planned at his doorstep, where none was planned before (a player in port from before the
            // planning would never get one).)
            var (operationId, landingId) = why == "his offensive" ? HisOffensive() : (0, 0);
            // (Its warned roll first: it decides when it is aimed.)
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:peak:{r.Peaks}:warned"));
            bool warned = rng.NextDouble() < pace.Warned;
            var aimed = new Peak { OperationId = operationId, LandingId = landingId, Warned = warned };
            // ((Rework P7, B1) "Due now" is due within WarnAheadHours for a warned peak: aimed now. An unwarned one: due now.)
            RegionPace target = due <= _state.Now.AddHours(AimAhead(aimed)) && PhasePlace(aimed) is GeoPoint phase ? HisAtSea(r, RegionKey(_state, phase)) : null;
            target ??= PeakRegion(ai);
            BaseDefinition doorstep = target == null && LongInPort(r) ? DoorstepPort() : null;
            if (target == null && doorstep == null)
                return;
            r.Peak = new Peak
            {
                Due = due < _state.Now ? _state.Now : due, Region = target?.Region ?? RegionKey(_state, _state.Position(doorstep)), Factor = pace.PeakFactor,
                Warned = warned, PlannedAt = _state.Now, Why = why, OperationId = operationId, LandingId = landingId, Doorstep = target == null ? doorstep.id : null,
                // ((K2) One due later is aimed again at its due time; one due now is aimed now.) ((Rework P7, B1, B2) A warned one
                // aimed again WarnAheadHours before its due time; one due sooner is aimed now and due WarnAheadHours from now (proposed): a
                // warned peak always has its lead. An unwarned one as before P7: aimed at its due time, no lead.)
                AimAtDue = due > _state.Now.AddHours(AimAhead(aimed)),
            };
            if (!r.Peak.AimAtDue && warned)
                Aimed(r.Peak);
            // ((Rework P8, package W5) One aimed now whose aim lies under a storm: put off once to just after it clears (never a warned one:
            // StormPutOff leaves it, so Aimed above runs first).)
            if (!r.Peak.AimAtDue && StormPutOff(ai, r.Peak))
                return;
            if (PeakUnderWay(ai) == r.Peak && r.Peak.Doorstep == null)
            {
                Measure(sideId, ai);
                PeakArrivals(sideId, ai, r.Peak);
            }
        }

        // ((P7) How long before its due time a peak is aimed: a warned one WarnAheadHours (its warning's lead, its sea area fixed
        // from then); an unwarned one at its due time, as before P7 (K2: "the peak follows you").)
        internal static double AimAhead(Peak peak) => peak.Warned ? WarnAheadHours : 0;

        // ((Rework P7, B1, B2) A warned peak aimed now: its region fixed from here on (Peak.AimedAt), due WarnAheadHours from now at the soonest.)
        private void Aimed(Peak peak)
        {
            peak.AimedAt = _state.Now;
            DateTime least = _state.Now.AddHours(WarnAheadHours);
            if (peak.Due < least)
                peak.Due = least;
        }

        // ((Rework P8, package W5: the enemy times peaks for just after a storm clears; a warned or
        // landing-anchored peak is never moved by the weather) Decided once a peak, when it is first aimed at its due time (Peak.StormChecked):
        // its aim (his strongest force at sea in its region, in Career his command's; at his doorstep his port) under sea state 7 or more or a
        // typhoon now (StormRules.Storm), it is put off to StormRules.AfterStormHours after the storm clears there, StormRules.PeakMostLateHours
        // late at most (StormRules.ClearsAt), counted as a put-off (not in the week) and aimed again at its new due (AimAtDue: it follows him, as
        // K2's put-offs). Never a warned peak (its warning stands), a landing's anchored one (Peak.FixedAt) nor F7's. True: put off.
        internal bool StormPutOff(SideAiState ai, Peak peak)
        {
            if (!StormRules.Enabled || peak == null || peak.StormChecked || peak.Warned || peak.FixedAt != default || peak.EnemyLandingKey != null || peak.Why == "F7")
                return false;
            peak.StormChecked = true;
            if (!(_context?.Air?.Weather?.Sample is Func<GeoPoint, DateTime, WeatherSample> sample) || !(AimOf(ai, peak) is GeoPoint at)
                || !(StormRules.ClearsAt(sample, at, _state.Now) is DateTime after))
                return false;
            peak.StormFrom = peak.Due;
            peak.Due = after;
            peak.PutOff++;
            peak.AimAtDue = true;
            return true;
        }

        // Where a peak aims (W5): his doorstep port, else his strongest force at sea in its region (Career: his command's where it has one);
        // null with none known.
        private GeoPoint? AimOf(SideAiState ai, Peak peak)
        {
            if (peak.Doorstep != null && _state.Base(peak.Doorstep) is BaseDefinition door)
                return _state.Position(door);
            if (peak.Region == null || !ai.Rhythm.Pace.TryGetValue(peak.Region, out RegionPace p))
                return null;
            bool post = Career.On(_state) && _state.Command is CommandTree tree && tree.HasPost && tree.PlayerNode != null;
            if (post && p.MineStrongestId != 0)
                return p.MineStrongestAt;
            return p.StrongestId != 0 ? p.StrongestAt : (GeoPoint?)null;
        }

        // A peak's region now: the one where his strongest force at sea is (the largest `ours`; in Career his own command's, the largest Mine),
        // ties by name; null with nothing of his at sea (of his command's, in Career).
        // ((1.0.1 package 7, S2: the peak follows you) Read from his groups' strength unscaled by the far-sea rule
        // (Counted over FarOf): the peak still goes where his strongest force is, however far; its share there stays scaled.)
        private RegionPace PeakRegion(SideAiState ai)
        {
            bool post = Career.On(_state) && _state.Command is CommandTree tree && tree.HasPost && tree.PlayerNode != null;
            double Whole(RegionPace p) => p.Groups.Where(g => !post || g.Mine).Sum(g => g.Counted / FarOf(g));
            return ai.Rhythm.Pace.Values.Where(p => (post ? p.Mine : p.Ours) > 0).OrderByDescending(Whole)
                .ThenBy(p => p.Region, StringComparer.Ordinal).FirstOrDefault();
        }

        // When the next peak is due and why: the first of his offensive, a lull and the beat, no sooner than the rest after the last, day
        // FirstPeakDay, PutOffDays after his heavy loss.
        public (DateTime Due, string Why) NextPeak(string sideId, SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            Pace pace = Of(_state);
            bool first = r.LastPeakDue == default;
            DateTime since = first ? ai.TakeoverAt : r.LastPeakDue;
            var beatRng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:peak:{r.Peaks}:beat"));
            DateTime due = since.AddDays(pace.PeakEveryDays + BeatSlackDays * (2 * beatRng.NextDouble() - 1));
            string why = "the beat";
            if (Offensive())
            {
                if (r.OffensiveAt == default || r.OffensiveAt < since)
                    r.OffensiveAt = _state.Now;
                var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:peak:{r.Peaks}:offensive"));
                DateTime after = r.OffensiveAt.AddDays(OffensiveLeastDays + (OffensiveMostDays - OffensiveLeastDays) * rng.NextDouble());
                if (after < due)
                    (due, why) = (after, "his offensive");
            }
            DateTime quietSince = new[] { r.LastBattle, ai.TakeoverAt, first ? default : r.LastPeakDue.AddHours(PeakHours) }.Max();
            DateTime lull = quietSince.AddHours(LullHours + LullDueHours);
            if (lull < due)
                (due, why) = (lull, "a lull");
            DateTime rest = first ? ai.TakeoverAt : r.LastPeakDue.AddDays(pace.PeakEveryDays - RestLessDays);
            // ((Rework P8, package H) In the tutorial lifted, counted from its takeover (the lift's next plan), not the campaign's start: no
            // peak in its first FirstPeakDay days under the game master.)
            DateTime day = (AI.Hold.Lifted(_state) && ai.TakeoverAt != default ? ai.TakeoverAt.Date : _state.Definition.start.Date).AddDays(FirstPeakDay - 1);
            foreach (DateTime floor in new[] { rest, day, r.HisLossAt == default ? default : r.HisLossAt.AddDays(PutOffDays) })
                if (due < floor)
                    due = floor;
            return (due, why);
        }

        // ((Rework P6, A2: list order, the game master picks the moment) The next peak as forecast now, for a big landing still to be made to
        // time itself by (EnemyLandings.Timing): the peak planned or under way, else NextPeak's.
        internal DateTime ForecastPeak(string sideId, SideAiState ai) => ai.Rhythm.Peak is Peak planned ? planned.Due : NextPeak(sideId, ai).Due;

        // ((Rework P6, A2: around the landing's target) As a big landing's force is made: its peak anchored, due half a peak
        // before the landing's approach `approach` (so the approach falls in its middle), around its target (its sea region), fixed (FixedAt: now,
        // never moved, never aimed again), its warned flag rolled as every peak's. It is the peak at once unless one is under way (or past its
        // due time, about to be aimed): then it waits (RhythmState.Anchored) and follows it. A peak planned and not yet begun gives way to it.
        // The landing's PeakDue is its due. The rhythm counts on from it (its rest, its quiet) as from any peak.
        // ((P6, a short sail) The week's own peak, not fixed, already past its due time (under way, or about to be
        // aimed) with the landing's approach inside its 24 h: that peak IS the landing's (EnemyLandings.Timing timed the landing to it). It is
        // taken over as it stands (its Due and warned flag kept, its arrivals so far left): re-aimed around the target, fixed, the landing named.
        // Otherwise a short sail (the force made after the forecast peak began) found that peak under way, aimed at his strongest force, and its
        // own peak waited until it was over, after the landing's approach.)
        internal Peak Anchor(string sideId, SideAiState ai, EnemyLanding landing, DateTime approach, GeoPoint target)
        {
            RhythmState r = ai.Rhythm;
            Pace pace = Of(_state);
            if (r.Peak is Peak running && running.FixedAt == default && _state.Now >= running.Due && approach >= running.Due
                && approach < running.Due.AddHours(PeakHours) && !_state.WarWill.TalksOpen)
            {
                // ((Rework P7, B1: after a peak warning the sea area stays as warned) A warned peak already aimed
                // keeps the sea area its warning named; the landing has its own warnings.)
                if (!(running.Warned && running.AimedAt != default))
                    running.Region = RegionKey(_state, target);
                running.AimAtDue = false;
                running.Doorstep = null;
                running.Why = "the landing";
                running.FixedAt = _state.Now;
                running.EnemyLandingKey = landing.Key;
                landing.PeakDue = running.Due;
                return running;
            }
            DateTime due = approach.AddHours(-PeakHours / 2);
            if (due < _state.Now)
                due = _state.Now;
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:peak:{r.Peaks}:warned"));
            var peak = new Peak
            {
                Due = due, Region = RegionKey(_state, target), Factor = pace.PeakFactor, Warned = rng.NextDouble() < pace.Warned, PlannedAt = _state.Now, Why = "the landing",
                FixedAt = _state.Now, EnemyLandingKey = landing.Key,
            };
            landing.PeakDue = due;
            if (r.Peak == null || r.Peak.FixedAt == default && _state.Now < r.Peak.Due)
            {
                // ((P7: after a peak warning the sea area stays as warned) A warned peak already aimed, its warning
                // made or about to be, and not yet due, gives way to the landing's peak, which keeps the sea area that warning named.)
                if (r.Peak is Peak warnedPeak && warnedPeak.Warned && warnedPeak.AimedAt != default)
                    peak.Region = warnedPeak.Region;
                r.Peak = peak;
            }
            else
                r.Anchored = peak;
            return peak;
        }

        // (He launched an operation or a landing.) An Admiralty operation of his under way, or a group of his on a landing.
        private bool Offensive()
        {
            foreach (AdmiraltyOperation op in _state.Operations)
                if (_state.IsPlayerSide(op.SideId) && op.Status == OrderStatus.Active)
                    return true;
            foreach (TaskForce t in _state.TaskForces)
                if (_state.IsPlayerSide(t.SideId) && t.Mission?.Kind is MissionKind.Invade or MissionKind.LandBeach)
                    return true;
            return false;
        }

        // The peak's arrivals this round (not held to one): while its region is short of its share, groups drawn to fit under its top, one capital
        // group at most for the peak, MostPeakArrivalsPerPlan a round.
        // (What it has in reach first: a region found short is left one plan to the commander, who sends its free groups
        // there (Commander.SendToShare); only one still short at a later plan gets arrivals. In Career, the peak's part on his command is what they
        // fill (MineTop, CommittedMine).)
        private void PeakArrivals(string sideId, SideAiState ai, Peak peak)
        {
            if (!ai.Rhythm.Pace.TryGetValue(peak.Region, out RegionPace pace) || pace.Top <= 0)
                return;
            // ((Rework P4, C1: peaks + some days) The peak's timed attack at its first target, formed first: its arms the
            // commander's sends at that group and the arrivals drawn at it (Draw).)
            PeakAttack(sideId, ai, peak, pace);
            // ((R4: at a peak, two such groups and a hunter submarine) A region of his submarines: that, once.)
            if (OfSubmarines(pace))
            {
                SubmarinePeak(sideId, ai, pace, peak);
                return;
            }
            bool mine = pace.MineTop > 0;
            PeakCapital(sideId, ai, peak, pace, mine);
            bool Short() => (mine ? pace.CommittedMine < pace.MineTop - 1e-6 : pace.Committed < pace.Share - 1e-6) && TargetFor(pace, mine) != null;
            if (!ShortLongEnough(ai.Rhythm, pace.Region, Short()))
                return;
            for (int n = 0; n < MostPeakArrivalsPerPlan && Short(); n++)
            {
                double room = pace.Top - pace.Committed;
                if (mine)
                    room = Math.Min(room, pace.MineTop - pace.CommittedMine);
                int before = ai.Arrivals.Count;
                // ((Rework P8, package R1) In a crossing region no new US or Canadian big group: Cast.Decide's CrossingBarred keeps
                // the crossing templates out (its big American group can only be one that has crossed); Europe's navies' as today.)
                // ((Rebalance trial) No capital group fitted to a group of his: the peak's one comes by PeakCapital.)
                Arrival arrival = Draw(sideId, ai, pace, ArrivalPurpose.Peak, room, capital: !PeakCapitalOn && !peak.CapitalSent,
                                       nth: n, second: n + 1 < MostPeakArrivalsPerPlan);
                if (arrival == null)
                    return;
                // (The carrier's second arrival counts among the round's.)
                if (ai.Arrivals.Count - before > 1)
                {
                    n++;
                    peak.Arrivals++;
                }
                // ((T) Charged as Draw says: the draw's without the style where a turn stood.)
                double strength = Charge(arrival);
                pace.Committed += strength;
                if (mine)
                    pace.CommittedMine += strength;
                if (pace.Group(arrival.TargetId) is HisGroup at)
                    at.Committed += strength;
                peak.Arrivals++;
                if (arrival.Classes.Any(CapitalClass) || CapitalTemplate(GroupTemplates.ById(_state, arrival.TemplateId)))
                    peak.CapitalSent = ++peak.Capitals >= MostPeakCapitals;
            }
        }

        // ((Rebalance trial) The peak's capital group brought in, once a peak: only after the commander has had its plan to send one from a
        // port (Peak.PortLooked) and sent none; drawn of the side's capital templates whatever its strength, in open ocean too (Cast.Decide),
        // aimed at his strongest surface group in the peak's region and counted there. None to be had (no hull left, the ship cap): asked
        // again at the next plan while the peak lasts.)
        private void PeakCapital(string sideId, SideAiState ai, Peak peak, RegionPace pace, bool mine)
        {
            if (!PeakCapitalOn || peak.CapitalSent || !peak.PortLooked)
                return;
            if (!(InOrder(pace, submarines: false, mineFirst: mine).FirstOrDefault() is HisGroup target) || !(_state.Mover(target.Id) is TaskForce his) || !his.AtSea)
                return;
            string region = pace.Region == "" ? null : pace.Region;
            // (Its size: the template's own range by the seeded draw, not his strength. One not fit to sail (Commander.SortieClasses: a capital
            // ship with fewer than MinCapitalEscorts escorts) is drawn again, a few times: Home's lone-ship rule would send it home unsent.)
            Arrival arrival = null;
            for (int tries = 0; tries < 6 && arrival == null; tries++)
            {
                arrival = _cast.Decide(sideId, region, ArrivalPurpose.Peak, "capital", target.At, allow: t => !PatrolTemplate(t), lastResort: false, his: target.Mine);
                if (arrival == null)
                    return;
                if (!Commander.SortieClasses(_state, _catalog, arrival.Classes))
                {
                    ai.Arrivals.Remove(arrival);
                    arrival = null;
                }
            }
            if (arrival == null)
                return;
            arrival.TargetId = target.Id;
            double strength = _cast.StrengthOf(arrival.Classes);
            pace.Committed += strength;
            target.Committed += strength;
            if (mine)
                pace.CommittedMine += strength;
            peak.Arrivals++;
            peak.Capitals++;
            peak.CapitalSent = true;
        }

        // ((R4: a peak against a region that is mostly submarines brings two ASW groups and one hunter submarine
        // group) Once a peak: against his strongest boat there, two whole ASW groups (kind asw) and one hunter submarine
        // group (a submarine template that hunts), each drawn to fit a third of the peak's share at that boat, whole groups whatever the top (never
        // less than one whole such group). A side with no ASW template draws any answer to a submarine in its place; with none at all,
        // nothing (the hunt of its own groups goes on).
        private void SubmarinePeak(string sideId, SideAiState ai, RegionPace pace, Peak peak)
        {
            if (peak.SubmarinesAnswered || !(InOrder(pace, submarines: true, mineFirst: pace.MineTop > 0).FirstOrDefault() is HisGroup boat))
                return;
            peak.SubmarinesAnswered = true;
            string region = pace.Region == "" ? null : pace.Region;
            double fit = Math.Max(1, boat.Share / 3);
            // ((Rebalance trial: "subs should never be part of a peak") The two ASW groups only, no hunter submarine group.)
            bool Allowed(GroupTemplateDefinition t) => !CapitalTemplate(t) && AnswersSubmarine(t) && !(NoPeakSubmarines && t.kind == "submarine");
            foreach (string kind in NoPeakSubmarines ? new[] { "asw", "asw" } : new[] { "asw", "asw", "submarine" })
            {
                Arrival arrival = _cast.Decide(sideId, region, ArrivalPurpose.Peak, kind, boat.At, allow: Allowed, fit: fit, lastResort: false, his: boat.Mine)
                                  ?? _cast.Decide(sideId, region, ArrivalPurpose.Peak, goal: boat.At, allow: Allowed, fit: fit, his: boat.Mine);
                if (arrival == null)
                    continue;
                arrival.TargetId = boat.Id;
                double strength = _cast.StrengthOf(arrival.Classes);
                pace.Committed += strength;
                boat.Committed += strength;
                if (boat.Mine)
                    pace.CommittedMine += strength;
                peak.Arrivals++;
            }
        }

        // Whether a region `isShort` now was already short at an earlier plan (RhythmState.ShortSince: the commander has had a plan to send what
        // it has in reach); one not short is struck off.
        private bool ShortLongEnough(RhythmState r, string region, bool isShort)
        {
            if (!isShort)
            {
                r.ShortSince.Remove(region);
                return false;
            }
            if (!r.ShortSince.TryGetValue(region, out DateTime since))
            {
                r.ShortSince[region] = _state.Now;
                return false;
            }
            return since < _state.Now;
        }

        // --- Everyday -----------------------------------------------------------------------------------------------------------------

        // ((K4: up to 3 arrivals) How many everyday arrivals a region gets in a Back period at most, each at a different
        // group of his. ((1.0.1, game master takeover: fewer arrivals per area) Two, not three.)
        // ((Rebalance trial) One, counted over EverydayClockHours (24) on
        // every difficulty, no longer over the Back hours (36 / 24 / 12): Hard brought them three times as often as Easy. And an everyday
        // arrival may be a capital group when it is drawn against a group of his with a carrier or capital ship in it (HisCapital); a peak
        // brings up to MostPeakCapitals.)
        // ((Rebalance trial: capitals and peaks should be the AI pushing back, not an equal fight with another capital;
        // subs are never part of a peak; 800 reduced to 500 nm) No capital group as an everyday arrival again; ONE at every peak whose
        // region is not one of his submarines, as long as its navy has one: a capital group of the side lying in a port within
        // PeakCapitalPortNm of his strongest surface group there sails at it (Commander.PeakCapitalFromPort, at the peak's first plan), else
        // one is brought in at the next (PeakCapital), in open ocean too. Not fitted to a group of his: counted in the peak's region and at
        // that group like any send. No submarine group comes for a peak nor is sent for its share (NoPeakSubmarines). A capital group that is
        // no landing's feint is kept (Use): it never leaves for want of a use.)
        public const int MostEverydayArrivals = 1, MostPeakCapitals = 1;
        public const double PeakCapitalPortNm = 500;
        // ((Rebalance trial: the game master can remove capital ships again; capitals for peaks only) KeepCapitals
        // off: a capital group leaves by the removal rules like any other group. CapitalsForPeaksOnly: the commander's share never sends a
        // capital group (Commander.ShareSends), so one sails at him only as its peak's capital group; its landings' covers and feints and the
        // defence of its own bases are untouched.)
        internal static bool NoPeakSubmarines = true, PeakCapitalOn = true, KeepCapitals = false, CapitalsForPeaksOnly = true;
        public const double EverydayClockHours = 24;

        private bool HisCapital(HisGroup g) => g != null && GroupById(g.Id) is TaskForce t && t.Ships.Any(s => CapitalClass(s.UnitIni));

        // (How long after the one before a region's second and third everyday arrival of a Back period are due, the
        // seeded range in hours.
        public static readonly (double Least, double Most) EverydayGapHours = (0.5, 2);

        // (When what it has in reach cannot reach the day's share, one group arrives for the region.) In each region where he
        // is at sea, not quiet and not the peak's: what the side has sent short of the day's share at two plans running (the commander sent what
        // it had in reach at the first: Commander.SendToShare: the free groups are sent, not only counted), arrivals for it,
        // under its top. ((K4: per region and Back period up to three arrivals for the share, each fitted to a different group of his,
        // until the region's share is met) Up to MostEverydayArrivals a Back period (its everyday arrivals decided within the Back hours, read from
        // SideAiState.Arrivals), each drawn against a group of his that none of them was drawn against yet (TargetFor's `skip`), his strongest first
        // ((K5) his own command's first in Career), each under that group's own top (R1) and fitted to its gap (R2), while the region is short; a
        // single group of his draws one a Back period. Several may be decided at one plan.)
        private void Everyday(string sideId, SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            Pace pace = Of(_state);
            foreach (string gone in r.ShortSince.Keys.Where(k => !r.Pace.ContainsKey(k)).ToList())
                r.ShortSince.Remove(gone);
            foreach (RegionPace p in r.Pace.Values.OrderBy(p => p.Region, StringComparer.Ordinal).ToList())
            {
                if (PeakOn(_state, ai, p.Region))
                    continue;
                if (p.Ours <= 0 || Quiet(_state, ai, p.Region) && !(SurgePassesQuiet && SurgeOn(_state, ai, p.Region)))
                {
                    r.ShortSince.Remove(p.Region);
                    continue;
                }
                bool submarines = OfSubmarines(p);
                // ((R1) Short: under the region's share, with a group of his there whose own share is not met yet.)
                bool Short(ISet<int> skip) => !(p.Top - p.Committed <= 0 && !submarines || p.Committed >= p.Share - 1e-6) && TargetFor(p, true, skip) != null;
                if (!ShortLongEnough(r, p.Region, Short(null)))
                    continue;
                // (The home stock is apart from these.)
                var (lately, drawnAt, lastDue) = EverydayLately(ai, p.Region);
                // (Rebalance trial: in open ocean one in four, rolled only where an arrival would be drawn.)
                if (lately < MostEverydayArrivals && Short(drawnAt) && !OpenOceanTurn(sideId, r, p.Region))
                    continue;
                // ((Rework P4, A5) His most exposed group first on ExposedFirst's roll; (A2) each draw its own lean roll, by its number here.)
                bool exposed = ExposedFirst(_state, ai, sideId, p.Region);
                int nth = 0;
                while (lately < MostEverydayArrivals && Short(drawnAt))
                {
                    HisGroup target = TargetFor(p, true, drawnAt, exposed);
                    drawnAt.Add(target.Id);
                    int had = ai.Arrivals.Count;
                    Arrival arrival = Draw(sideId, ai, p, ArrivalPurpose.Everyday, Math.Max(0, p.Top - p.Committed), capital: false, target, nth++,
                                           second: lately + 1 < MostEverydayArrivals);
                    if (arrival == null)
                        continue;
                    // (The carrier's second arrival counts among the Back period's three.)
                    lately += Math.Max(1, ai.Arrivals.Count - had);
                    // ((Otherwise they leave in step from one spot, which looks like a pattern) The second and third
                    // of a Back period are due a seeded EverydayGapHours after the one before (never before now), so that they arrive apart;
                    // their places differ as well (Cast.PickPlace). Saved with the arrival, so the same twice and across a save.)
                    DateTime drawnDue = arrival.Due;
                    if (lastDue is DateTime before)
                    {
                        var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:everyday-due:{p.Region}:{_state.Now:yyyyMMddHHmm}:{Cast.DrawNo(arrival)}"));
                        DateTime due = before.AddMinutes(Math.Round(60 * (EverydayGapHours.Least + (EverydayGapHours.Most - EverydayGapHours.Least) * rng.NextDouble())));
                        arrival.Due = due > _state.Now ? due : _state.Now;
                    }
                    lastDue = arrival.Due;
                    // (The carrier's second arrival moved with the first (its own gap after it kept, Draw),
                    // and counted in the latest due.)
                    foreach (Arrival extra in ai.Arrivals.Skip(had).Where(x => x != arrival))
                    {
                        extra.Due += arrival.Due - drawnDue;
                        if (extra.Due > lastDue)
                            lastDue = extra.Due;
                    }
                    // ((T) Charged as Draw says: the draw's without the style where a turn stood.)
                    double strength = Charge(arrival);
                    p.Committed += strength;
                    target.Committed += strength;
                }
            }
        }

        // ((Rebalance trial: the subs' arrivals in open ocean reduced again to 1/4) In open ocean (not
        // the side's own waters: only submarines arrive there, Cast.Decide's `open`) one everyday arrival in four comes: where the region would
        // draw its everyday arrival (short at two plans running, none this Back period), a seeded roll at OpenOceanEverydayShare; the roll
        // stands EverydayClockHours (RhythmState.OpenOceanRolls: no second roll in the period an arrival would have filled, whether it passed
        // or not). In its own waters every time, as before. Read by Everyday and by B5's way-out arrival (an everyday arrival too); a peak's
        // arrivals are not touched.)
        // ((1.0.4: lane raids and spawns far away reduced, a third: 1 day in 12) One in twelve, one in four before.)
        public const double OpenOceanEverydayShare = 1.0 / 12;
        internal static bool OpenOceanRuleOn = true;

        internal bool OpenOceanTurn(string sideId, RhythmState r, string region)
        {
            if (!OpenOceanRuleOn || _cast.OwnWaters(sideId, string.IsNullOrEmpty(region) ? null : region))
                return true;
            string key = region ?? "";
            if (r.OpenOceanRolls.TryGetValue(key, out OpenOceanRoll last) && (_state.Now - last.At).TotalHours < EverydayClockHours)
                return last.Passed;
            bool passed = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:open-ocean:{key}:{_state.Now:yyyyMMddHHmm}")).NextDouble() < OpenOceanEverydayShare;
            r.OpenOceanRolls[key] = new OpenOceanRoll { At = _state.Now, Passed = passed };
            return passed;
        }

        // ((K4) The region's everyday arrivals decided within the Back hours (SideAiState.Arrivals): how many, the groups of his they
        // were drawn at, the latest due time. Everyday's limits, and B5's way-out arrival's (WayOutArrival, which is an everyday arrival too).)
        internal (int Count, HashSet<int> DrawnAt, DateTime? LastDue) EverydayLately(SideAiState ai, string region)
        {
            double back = EverydayClockHours;
            var drawnAt = new HashSet<int>();
            int count = 0;
            DateTime? lastDue = null;
            foreach (Arrival a in ai.Arrivals)
                if (a.Purpose == ArrivalPurpose.Everyday && (a.Region ?? "") == (region ?? "") && (_state.Now - a.Decided).TotalHours < back)
                {
                    count++;
                    drawnAt.Add(a.TargetId);
                    if (lastDue == null || a.Due > lastDue)
                        lastDue = a.Due;
                }
            return (count, drawnAt, lastDue);
        }

        // ((R1: what is left of the region's share goes at his next strongest group, and so on down) The group of his
        // the region's next arrival is drawn against: in a region of submarines his strongest boat whose own share is not met; else his strongest
        // surface group whose own share is not met and whose own top has room (`mineFirst`: his command's first, in Career; (K4) none of
        // `skip`, the groups this Back period's arrivals were drawn against). Null: none.
        internal static HisGroup TargetFor(RegionPace pace, bool mineFirst, ISet<int> skip = null, bool exposedFirst = false)
        {
            bool submarines = OfSubmarines(pace);
            return InOrder(pace, submarines, mineFirst, exposedFirst).FirstOrDefault(g => g.Gap > 1e-6 && (submarines || g.Room > 1e-6) && (skip == null || !skip.Contains(g.Id)));
        }

        // One arrival for a region (`pace`), through the cast: against his strongest group there (its goal and target); a region of submarines a
        // whole ASW group or a hunter submarine group (never patrol or coastal craft), else the lean's kind (Lean) or by weight; no capital group
        // unless `capital` (a peak's first); under `room` of strength (a region of submarines: a whole group all the same).
        // ((R1 and R2) Against one group of his (TargetFor, or `target`), never above that group's own top (its Room) nor
        // the region's `room`; drawn to FIT THE GAP (that group's share less what is committed at it: Cast.Decide's `fit`, the template and size
        // nearest the gap without passing the cap, the weights choosing only among those about as near). A region of submarines: under the cap,
        // else a whole group nearest the gap all the same.
        // ((Rework P4, A1 and A2) The lean reads the group it is drawn against (Lean: its own roll, keyed by that group and `nth`, the draw's number
        // in the region at this plan), by the table (CounterOf): its kind, a missile submarine's template where the side has one.)
        // (`second`: room for the carrier's second arrival within the caller's own count (Everyday's MostEverydayArrivals, a peak's
        // MostPeakArrivalsPerPlan): only K4's "each at a different group" is excepted, not its number.)
        internal Arrival Draw(string sideId, SideAiState ai, RegionPace pace, ArrivalPurpose purpose, double room, bool capital, HisGroup target = null, int nth = 0,
                              bool second = true)
        {
            // ((K5) His own command's groups first in Career, every day as at a peak.)
            target ??= TargetFor(pace, mineFirst: true);
            if (target == null)
                return null;
            // ((T, the guard: EnemyStyle.Stands) Every style read in a draw is the area's admiral's (no group exists yet); none there, or
            // a region of his submarines (whose draw reads no style), the draw as it always was. Else the draw made with his style; where a style
            // turned something in it, the same draw made again without the styles from the records as they were before it (StyleMark), and the
            // styled draw kept only when both made the same counts (arrivals, special moves, arms brought to an attack already forming); else the
            // draw without the styles stands, exactly as with the styles off.)
            EnemyStyle.Kind style = OfSubmarines(pace) ? EnemyStyle.Kind.None : EnemyStyle.Of(_state, _catalog, sideId, pace.Region);
            if (style == EnemyStyle.Kind.None)
                return DrawOnce(sideId, ai, pace, purpose, room, capital, target, nth, second, out _);
            var mark = new StyleMark(ai, pace, target);
            int told = EnemyStyle.BeginTrial();
            bool ended = false;
            EnemyStyle.Move with, without;
            string withArrived, withoutArrived;
            Arrival plain;
            double ArrivalStrength(Arrival a) => _cast.StrengthOf(a.Classes);
            bool Boat(Arrival a) => _cast.KindOf(a.Classes) == ContactKind.Submarine;
            // (The trial ended whatever happens in the draws, so that no turn is held for the rest of the session.)
            try
            {
                Arrival styled = DrawOnce(sideId, ai, pace, purpose, room, capital, target, nth, second, out bool turned);
                if (!turned || !EnemyStyle.Guarded)
                {
                    ended = true;
                    EnemyStyle.EndTrial(told, keep: true);
                    KeepBoldFormed();
                    return styled;
                }
                with = mark.Made(ai, ArrivalStrength, Boat);
                withArrived = mark.Arrived(ai);
                mark.Restore(ai, pace, target);
                plain = EnemyStyle.Without(() => DrawOnce(sideId, ai, pace, purpose, room, capital, target, nth, second, out _));
                without = mark.Made(ai, ArrivalStrength, Boat);
                withoutArrived = mark.Arrived(ai);
            }
            finally
            {
                if (!ended)
                    EnemyStyle.EndTrial(told, keep: false);
            }
            // ((The trade, R1-R4) The styled draw stands where it trades one for one with the draw without the style (EnemyStyle.Move.Same: the
            // same arrivals, special moves, arms and records, about the same strength, a raid more or fewer only with the trade carrying it).
            // (R5) One that drew the same arrivals to the same ends, the same raids, changed nothing the player meets: told as order only.)
            bool nothing = withArrived == withoutArrived && with.Raids == without.Raids && with.Moves == without.Moves && with.Attacks == without.Attacks;
            if (!EnemyStyle.Stands(sideId, style, without, with, certain: true, "a draw's turn", $"draw:{pace.Region}:{target.Id}:{_state.Now:yyyyMMddHHmm}:{nth}", tell: false))
                return plain;
            // (The styled draw made again: the same seeds from the same records, so the same draw; its turns told now. "The share charged to the
            // area stays the plain move's": the region and his group are charged what the draw without the style charged (a boat is not the
            // surface group's strength), so that the rest of this plan (the next draws' room and gap, the share's sends) is decided as without it.)
            double committed = pace.Committed, committedMine = pace.CommittedMine, atHim = target.Committed;
            double plainStrength = plain == null ? 0 : _cast.StrengthOf(plain.Classes);
            mark.Restore(ai, pace, target);
            int again = EnemyStyle.BeginTrial();
            Arrival styled2;
            try
            {
                styled2 = DrawOnce(sideId, ai, pace, purpose, room, capital, target, nth, second, out _);
            }
            finally
            {
                EnemyStyle.EndTrial(again, keep: true, orderOnly: nothing);
            }
            KeepBoldFormed();
            // (The styled draw made again repeats the compared one (the same seeds from the same records): checked.)
            EnemyStyle.Move made = mark.Made(ai, ArrivalStrength, Boat);
            if (made.Arrivals != with.Arrivals || made.Attacks != with.Attacks || made.Ambushes != with.Ambushes || made.Arms != with.Arms || made.Raids != with.Raids
                || made.AttackRaids != with.AttackRaids || Math.Abs(made.Strength - with.Strength) > 1e-6)
                EnemyStyle.ReplayMismatches++;
            if (!EnemyStyle.ChargePlain)
                return styled2;
            pace.Committed = committed;
            pace.CommittedMine = committedMine;
            target.Committed = atHim;
            _charged = (styled2, plainStrength);
            return styled2;
        }

        // ((T) The strength a draw's caller charges for the arrival Draw returned: the draw's without the style where a turn stood
        // (Draw), else the arrival's own.)
        private (Arrival Arrival, double Strength) _charged;

        // ((R3 over the whole plan) The timed attacks a draw's bold turn formed in the draw that was kept, by id, for
        // Commander.SendToShare later in the same plan (StyledInDraw: formed at this minute). Not saved: a plan is never split by a save (the
        // rhythm and the commander run in one CampaignAI.Update), and it is emptied at each round. _boldFormed: the attack the last DrawOnce
        // formed on a bold turn (0: none).)
        private readonly HashSet<int> _styledAttacks = new HashSet<int>();
        private int _boldFormed;

        private void KeepBoldFormed()
        {
            if (_boldFormed != 0)
                _styledAttacks.Add(_boldFormed);
        }

        internal bool StyledInDraw(TimedAttack attack) => attack != null && attack.FormedAt == _state.Now && _styledAttacks.Contains(attack.Id);

        // (Cleared once read, so that no later caller reads a stale charge.)
        internal double Charge(Arrival arrival)
        {
            if (_charged.Arrival != null && _charged.Arrival == arrival)
            {
                double strength = _charged.Strength;
                _charged = default;
                return strength;
            }
            return _cast.StrengthOf(arrival.Classes);
        }

        private Arrival DrawOnce(string sideId, SideAiState ai, RegionPace pace, ArrivalPurpose purpose, double room, bool capital, HisGroup target, int nth,
                                 bool second, out bool turned)
        {
            turned = false;
            _boldFormed = 0;
            string region = pace.Region == "" ? null : pace.Region;
            GeoPoint goal = target.At;
            double cap = Math.Max(0, Math.Min(room, target.Room));
            double gap = Math.Max(1e-3, Math.Min(target.Gap, OfSubmarines(pace) ? target.Gap : cap));
            // (Among those that fit about as well, one that brings what is sent at it to the band's floor first.)
            double least = Math.Max(0, target.Least - target.Committed);
            // (Never patrol or coastal craft for the share or a peak: they are leashed to CoastalNm of their base
            // (Commander.FarFromHome) and the arrival is placed 300 nm from his movers (C11), so it could never be sent ("send
            // what it counts"; patrol craft are never sent to fill a share). They stay for the home stock (HomeStock).)
            bool Allowed(GroupTemplateDefinition t) => (capital || !CapitalTemplate(t)) && !PatrolTemplate(t)
                                                       && !(NoPeakSubmarines && purpose == ArrivalPurpose.Peak && t.kind == "submarine");
            Arrival arrival;
            if (OfSubmarines(pace))
            {
                bool Answer(GroupTemplateDefinition t) => Allowed(t) && AnswersSubmarine(t);
                arrival = _cast.Decide(sideId, region, purpose, goal: goal, allow: Answer, maxStrength: cap, fit: gap, fitLeast: least, his: target.Mine)
                          ?? _cast.Decide(sideId, region, purpose, goal: goal, allow: Answer, fit: gap, fitLeast: least, his: target.Mine);
            }
            else
            {
                CounterAnswer lean = Lean(sideId, ai, pace, target, nth, commit: false);
                string kind = lean?.Kind;
                // ((Rework P4, B1 and B5) Waiting ahead on his route: on B5's answer (no roll), else on the ambush's own roll at the Counter share
                // (keyed by his task force and this arrival's id to be), where his slot is free and his route has stood (WaitPoints: the points
                // that pass every test but the sea test of this arrival's own classes). The waters at the first point decide the kind: in open
                // ocean a submarine; none while a hidden submarine of P5's met him within SubmarineSeamDays (B4).)
                // ((Rework P4, C1 and C2: peaks + some days) A timed attack first: an attack forming at him with room takes this
                // arrival as an arm (a peak's or an ordinary day's); else, with nothing committed at him yet, the ordinary day's attack roll at the
                // Counter share, before the ambush's: on it, an attack where its raid can be had (two arms: this arrival and the raid), else a
                // plain arrival (no ambush: the roll was the attack's). An arm is never an ambush; in open ocean (submarines only) it is the
                // attack's submarine arm, waiting ahead by B1's rules on his slot, with no roll; none to be had there, no arm.
                TaskForce hisGroup = _state.Mover(target.Id) as TaskForce;
                TimedAttack attack = hisGroup != null && hisGroup.Convoy == null ? AttackOn(ai, hisGroup) : null;
                // ((Rework P6, D6) Not on a task force that met its day's surprise.)
                bool rolled = attack == null && hisGroup != null && hisGroup.Convoy == null && purpose == ArrivalPurpose.Everyday && target.Committed <= 1e-6
                              && !Quiet(_state, ai, pace.Region) && !Surprised(_state, ai, hisGroup) && AttackRoll(_state, sideId, hisGroup.Id, Of(_state).Counter);
                bool asArm = attack != null ? Room(ai, attack) : rolled && RaidToBeHad(sideId, ai, hisGroup);
                // (The long run's measure: the roll fired, no second arm (no raid to be had), no attack.)
                if (rolled && !asArm && EnemyStyle.Measured != null)
                    EnemyStyle.Measured(sideId, EnemyStyle.AttackRolledFewArms, $"draw:{target.Id}:{_state.Now:yyyyMMddHHmm}:{nth}");
                // (An attack under way at him with no room: no everyday arrival at him meanwhile, the attack is his group's share; a peak's
                // arrivals keep coming.)
                if (attack != null && !asArm && purpose == ArrivalPurpose.Everyday)
                    return null;
                // ((Rework P8, package T2 (c)) The area's admiral's style (no group exists yet: EnemyStyle's area) on the two rolls that fired, as
                // Commander.SendToShare: careful, a fired attack roll makes this arrival wait ahead on his slot instead of an arm (where a wait point
                // is to be had; else the arm, as today); bold, a fired ambush roll (not B5's way out) makes it the arm of a timed attack where one
                // could form on the attack roll's own terms (an everyday arrival, nothing at him yet, not in the quiet, not his day's surprise, the
                // raid to be had: the attack's second arm); else the ambush, as today. No roll is added, none moved: the ambush roll is the same key.)
                bool slot = hisGroup != null && !Quiet(_state, ai, pace.Region) && SlotFree(ai, hisGroup) && Ahead(ai, hisGroup).Any(p => p.Nm >= AmbushAheadNm);
                // ((T) Each turn falls back to today's move where it cannot be made (below), so a fired
                // roll never ends as a plain chase: a careful turn whose wait every point refuses (WaitArrival's own tests: home waters, a port in
                // that sea, the sea test) becomes the attack's arm again; a bold turn whose arrival can be no arm (a submarine in his own waters)
                // waits ahead as the ambush the roll gave.)
                bool waitInstead = false, carefulTurn = false, boldTurn = false;
                List<AheadPoint> carefulWaits = null;
                bool? ambushRolled = null;
                // ((Merge of P8 into P9) Keyed as P9 keys it (AmbushNo: his command's own count in Career), the same roll as without the styles.)
                bool AmbushRolled() => ambushRolled ??= AmbushRoll(_state, sideId, hisGroup.Id, AmbushNo(ai, target.Mine), Of(_state).Counter);
                if (slot && attack == null && (rolled ? asArm : lean?.WayOut != true && AmbushRolled()))
                {
                    EnemyStyle.Kind style = EnemyStyle.Of(_state, _catalog, sideId, pace.Region);
                    if (rolled && style == EnemyStyle.Kind.Careful && lean?.WayOut != true && (carefulWaits = WaitAheadFor(sideId, ai, hisGroup, region)) != null)
                    {
                        waitInstead = carefulTurn = true;
                        asArm = false;
                    }
                    else if (!rolled && style == EnemyStyle.Kind.Bold && purpose == ArrivalPurpose.Everyday && target.Committed <= 1e-6
                             && !Surprised(_state, ai, hisGroup) && RaidToBeHad(sideId, ai, hisGroup))
                        asArm = boldTurn = true;
                }
                bool armAtSea = asArm && !_cast.OwnWaters(sideId, region) && (attack == null || attack.SubArm == 0 && attack.SubArrivalId == 0);
                List<AheadPoint> waits = carefulWaits;
                if (waits == null && hisGroup is TaskForce his && slot
                    && (asArm ? armAtSea : waitInstead || !rolled && attack == null && (lean?.WayOut == true || AmbushRolled())))
                    waits = WaitPoints(sideId, ai, his, null);
                // ((The aim is one battle: every arm is inside the join distance when the
                // contact opens) The attack's submarine arm drawn as an arrival waits where he comes when its surface arms already at sea can
                // close to him (C3's point, as ArmsFor aims a free boat: their slowest closing time plus a plan), never nearer, where he would
                // meet the boat alone first; none so far on, the arrival is no arm (a plain everyday arrival).)
                if (asArm && armAtSea && waits != null && attack != null && hisGroup != null)
                {
                    double closing = ArmTasks(ai, attack).Where(t => t.WaitAt == null).Select(t => GroupById(t.MoverId)).Where(g => g != null && g.AtSea)
                        .Select(g => ClosingHours(g, hisGroup)).DefaultIfEmpty(0).Max();
                    if (closing > 0)
                        waits = waits.Where(w => w.Hours >= closing + CampaignAI.PlanEveryHours).ToList();
                }
                bool open = false;
                if (waits != null && waits.Count > 0)
                {
                    open = !_cast.OwnWaters(sideId, _state.Sectors?.SectorAt(waits[0].At));
                    if (open && SubmarineBarred(ai.Rhythm, hisGroup))
                        waits = null;
                }
                bool waiting = waits != null && waits.Count > 0;
                // ((A way-out arrival must be a submarine or nothing) Waiting on her way out (B5): a submarine only;
                // none to be had, a plain arrival by weight, her record kept for a later roll.)
                bool wayOut = waiting && lean?.WayOut == true && !asArm;
                bool Kinds(GroupTemplateDefinition t) => Allowed(t) && (!waiting || !open || t.kind == "submarine") && (!wayOut || t.kind == "submarine")
                                                         && (!waiting || !SubmarineBarred(ai.Rhythm, hisGroup) || t.kind != "submarine");
                // (A missile submarine's answer: of those templates first; none to be had, any submarine; then by weight. (
                // The counter's kind comes even where it is less than the band's floor (builder A's minStrength floor went); at his carrier group
                // a second arrival makes up the rest of her share (below).))
                bool missile = lean != null && lean.MissileSubmarine && HasMissileSubmarines(sideId);
                // (The kinds asked first take no last resort (Cast.Decide's `lastResort`): a navy at home there comes of any kind
                // before one from far away.)
                arrival = (kind != null && missile ? _cast.Decide(sideId, region, purpose, kind, goal, allow: t => Kinds(t) && MissileSubmarine(t), maxStrength: cap, fit: gap, fitLeast: least, lastResort: false, his: target.Mine) : null)
                          ?? (kind != null ? _cast.Decide(sideId, region, purpose, kind, goal, allow: Kinds, maxStrength: cap, fit: gap, fitLeast: least, lastResort: false, his: target.Mine) : null)
                          ?? _cast.Decide(sideId, region, purpose, goal: goal, allow: Kinds, maxStrength: cap, fit: gap, fitLeast: least, his: target.Mine);
                if (arrival == null && wayOut)
                {
                    waiting = wayOut = false;
                    arrival = _cast.Decide(sideId, region, purpose, goal: goal, allow: Kinds, maxStrength: cap, fit: gap, fitLeast: least, his: target.Mine);
                }
                bool waited = false;
                if (arrival != null && waiting)
                {
                    arrival.TargetId = target.Id;
                    // ((Rework P8, W4) An attack's submarine arm waits where its surface arms meet him, never moved for cover.)
                    waited = WaitArrival(sideId, ai, (TaskForce)_state.Mover(target.Id), arrival, waits, wayOut, cover: !asArm);
                }
                // (The careful turn's wait refused at every point: the attack's arm, as with no style. The arrival was drawn as the arm's would be
                // (WaitAheadFor: no kind of the wait's that the arm's would not take), and a submarine arm at sea would wait at the same points,
                // which have just refused it, so nothing is tried again.)
                if (FallBackFromStyles && carefulTurn && arrival != null && !waited)
                {
                    asArm = true;
                    waitInstead = false;
                }
                // (The bold turn's arrival no arm (neither a surface group fit to sail nor a submarine set ahead): the ambush the roll gave, at the
                // wait points by B1's rules, under cover first as any ambush.)
                if (FallBackFromStyles && boldTurn && arrival != null && !waited
                    && !(_cast.KindOf(arrival.Classes) != ContactKind.Submarine && Commander.SortieClasses(_state, _catalog, arrival.Classes)))
                {
                    asArm = false;
                    List<AheadPoint> ambush = waits ?? WaitPoints(sideId, ai, hisGroup, null);
                    if (ambush.Count > 0 && !(!_cast.OwnWaters(sideId, _state.Sectors?.SectorAt(ambush[0].At)) && SubmarineBarred(ai.Rhythm, hisGroup)))
                    {
                        arrival.TargetId = target.Id;
                        waited = WaitArrival(sideId, ai, hisGroup, arrival, ambush, wayOut: false, cover: true);
                    }
                }
                // (The lean written once an arrival is drawn on it; his last move struck off only by an arrival of
                // its kind.)
                if (arrival != null)
                    Settle(ai, lean, ofItsKind: lean?.Kind != null && GroupTemplates.ById(_state, arrival.TemplateId)?.kind == lean.Kind);
                // ((C2) The arm: a surface group, or the submarine arm waiting ahead; a submarine not set ahead is no arm. ((R8 g: Red
                // Storm Rising's "too few arms") A surface group only one fit to sail (Commander.SortieClasses): a lone ship is sent home by Home's
                // lone-ship rule before it is sent at him, and the attack would end at its next plan.))
                bool formsNow = attack == null;
                if (arrival != null && asArm && (_cast.KindOf(arrival.Classes) != ContactKind.Submarine && Commander.SortieClasses(_state, _catalog, arrival.Classes) || waited))
                {
                    attack ??= Form(sideId, ai, hisGroup, null, raid: true);
                    if (formsNow && boldTurn)
                        _boldFormed = attack.Id;
                    // (The long run's measure: an attack formed on the roll, and whether a point ahead was there for a
                    // careful wait (WaitAheadFor, asked only while the long run listens).)
                    if (formsNow && rolled && EnemyStyle.Measured != null)
                        EnemyStyle.Measured(sideId, slot && WaitAheadFor(sideId, ai, hisGroup, region) != null ? EnemyStyle.AttackFormedWaitAhead : EnemyStyle.AttackFormedNoWaitAhead,
                                            $"draw:{target.Id}:{_state.Now:yyyyMMddHHmm}:{nth}");
                    arrival.AttackId = attack.Id;
                    if (waited)
                        attack.SubArrivalId = arrival.Id;
                }
                // (The roll fired with the raid to be had, but this arrival could be no arm (none drawn, a lone ship, a boat not set ahead): no
                // attack either. A careful turn's wait is not this: its draw without the style tells the attack.)
                else if (formsNow && rolled && asArm && !carefulTurn && EnemyStyle.Measured != null)
                    EnemyStyle.Measured(sideId, EnemyStyle.AttackRolledNoArm,$"draw:{target.Id}:{_state.Now:yyyyMMddHHmm}:{nth}");
                // ((T) Whether a style turned anything in this draw (the guard then compares it with the draw made without: Draw).)
                turned = carefulTurn || boldTurn || lean != null && lean.Style != EnemyStyle.Kind.None;
                // ((Package L) The long run's count of the turns that held. ((T) The answer's turn told here too, held by Draw's trial
                // until the guard decides.))
                if (EnemyStyle.Turned != null && arrival != null)
                {
                    if (carefulTurn && !asArm && waited)
                        EnemyStyle.Told(sideId, EnemyStyle.Kind.Careful, "an everyday attack arm waits ahead", $"draw:{arrival.Id}");
                    else if (boldTurn && arrival.AttackId != 0)
                        EnemyStyle.Told(sideId, EnemyStyle.Kind.Bold, "an everyday ambush is an attack arm", $"draw:{arrival.Id}");
                    if (lean != null && lean.Style != EnemyStyle.Kind.None)
                        EnemyStyle.Told(sideId, lean.Style, lean.StyleWhat, lean.StyleKey);
                }
                // ((A second arrival makes up the rest of her share in the same plan: the one exception to K4's
                // 'each arrival at a different group of his') On a counter roll at his carrier group, the counter's kind drawn (not an attack's
                // arm): a second arrival at her in this plan, by weight, fitted to what is left of her share, within her top and the region's
                // (`cap` less the first), placed as any arrival (Cast.Decide). Committed here at her and in the region, so the caller's count
                // holds; none where nothing is left.)
                // (Not on a careful turn: without the style the arrival was the attack's arm, which
                // takes no second arrival, so a careful admiral never brings two where the attack brought one.)
                if (second && arrival != null && !asArm && !carefulTurn && lean != null && lean.Carrier && GroupTemplates.ById(_state, arrival.TemplateId)?.kind == lean.Kind)
                {
                    double first = _cast.StrengthOf(arrival.Classes);
                    double rest = target.Gap - first, room2 = cap - first;
                    if (rest > 1e-3 && room2 > 1e-3)
                    {
                        arrival.TargetId = target.Id;
                        // (Never a capital group: a peak's one capital group is counted on its first arrival only.)
                        Arrival secondArrival = _cast.Decide(sideId, region, purpose, goal: goal, allow: t => !CapitalTemplate(t) && !PatrolTemplate(t), maxStrength: room2, fit: Math.Min(rest, room2),
                                                             fitLeast: Math.Max(0, least - first), his: target.Mine);
                        if (secondArrival != null)
                        {
                            secondArrival.TargetId = target.Id;
                            // (Due a seeded EverydayGapHours after the
                            // first, at a peak too, so that the two never come from one spot at one minute (the same spacing); Everyday
                            // moves it with the first.)
                            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:second-due:{region}:{_state.Now:yyyyMMddHHmm}:{Cast.DrawNo(secondArrival)}"));
                            secondArrival.Due = arrival.Due.AddMinutes(Math.Round(60 * (EverydayGapHours.Least + (EverydayGapHours.Most - EverydayGapHours.Least) * rng.NextDouble())));
                            double strength = _cast.StrengthOf(secondArrival.Classes);
                            pace.Committed += strength;
                            target.Committed += strength;
                            if (target.Mine)
                                pace.CommittedMine += strength;
                        }
                    }
                }
            }
            if (arrival != null)
                arrival.TargetId = target.Id;
            return arrival;
        }

        // ((P9) The ambush roll's key for the arrival to be: its number to be in his command's own count when drawn at a group of
        // his command in Career, else the side-wide one as before.)
        private static string AmbushNo(SideAiState ai, bool his) =>
            his && Cast.HisOwnNumbering ? $"ah{ai.HisArrivalsMade + 1}" : $"a{ai.ArrivalsMade + 1}";

        // (The tests' switch for the turns' fallback to today's move (Draw).)
        internal static bool FallBackFromStyles = true;

        // ((Rework P8, package T2 (c)) The wait points where an arrival could wait ahead of `his` now (null: none): a wait point on his route
        // (WaitPoints) and, where the first lies in open ocean (a submarine's wait), no hidden boat of P5's met him lately (SubmarineBarred), as
        // Draw's own tests. (Nor where the first lies in open ocean while the arrival's `region` is the side's own
        // waters: the wait would draw a submarine only where the arm draws any kind, so the fallback to the arm could not be today's arm.)
        private List<AheadPoint> WaitAheadFor(string sideId, SideAiState ai, TaskForce his, string region)
        {
            List<AheadPoint> waits = WaitPoints(sideId, ai, his, null);
            if (waits.Count == 0)
                return null;
            bool open = !_cast.OwnWaters(sideId, _state.Sectors?.SectorAt(waits[0].At));
            return open && (SubmarineBarred(ai.Rhythm, his) || _cast.OwnWaters(sideId, region)) ? null : waits;
        }

        // The answer to his submarines: a whole ASW group, or a submarine group whose template hunts ("hunt" or "asw"); never patrol or
        // coastal craft.
        public static bool AnswersSubmarine(GroupTemplateDefinition t) =>
            !PatrolTemplate(t)
            && (t.kind == "asw" || t.kind == "submarine" && t.missions.Any(m => m == "hunt" || m == "asw"));

        // A template of patrol or coastal craft (kept near its base: never the share's or a peak's answer, only a port's home stock).
        public static bool PatrolTemplate(GroupTemplateDefinition t) => t.coastal || t.kind == "patrol";

        // (One new capital group per peak.) A capital template: of kind capital, or with a carrier or capital ship among its classes.
        public bool CapitalTemplate(GroupTemplateDefinition t) =>
            t != null && (t.kind == "capital" || t.slots.Any(s => s.classes.Keys.Any(CapitalClass)));

        // ((Subs are never capital) A submarine is never a capital class, whatever its tonnage (the Oscar's 24,000 t made sov_ssgn
        // capital): a missile submarine group may arrive on any day, and takes no peak's one capital group. Only the game master's draw reads
        // this; Commander.RoleOf already classes a submarine before its tonnage; the war will, awards, fast-forward and auto-resolve keep their
        // own tests.)
        private bool CapitalClass(string unit) =>
            _catalog.Ship(unit) is ShipSpec spec && !_catalog.IsSubmarine(unit)
            && (spec.HasRole("Carrier") || spec.HasRole("CVS") || spec.DisplacementT >= Commander.CapitalTonnes);

        // --- The lean ---------------------------------------------------------------------------------------------------------------

        // Whether this draw leans (the difficulty's Counter share of the time), seeded by the game, the side, the region and the minute.
        // ((Rework P4, A2, My calls: "Each new group reads the kind of the task force it is sent at, with its own roll") And by the group of his
        // it is drawn against (`targetId`) and its number among the region's draws at this plan (`nth`): three arrivals at one plan roll apart.)
        public static bool LeanRoll(CampaignState state, string sideId, string region, int targetId, int nth, double share) =>
            new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{sideId}:lean:{region}:{targetId}:{nth}:{state.Now:yyyyMMddHHmm}")).NextDouble() < share;

        // ((Rework P4, A3) The commander's counter roll for the share it sends at one group of his (Commander.SendToShare): the difficulty's Counter
        // share, seeded by the game, the side, his group and the minute; once a plan for that group.)
        public static bool CounterRoll(CampaignState state, string sideId, int hisId, double share) =>
            new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{sideId}:counter:{hisId}:{state.Now:yyyyMMddHHmm}")).NextDouble() < share;

        // (Rework P4, A1: table + what you just did) What a counter at one task force of his is (Lean, Commander.SendToShare): a
        // template kind (null: by weight), whether a missile submarine's (MissileSubmarine), whether the lean's extra raid comes with it (Raid,
        // where a field of the side reaches him), and why (the tests' and the long run's readout).
        // ((Rework P4, B5) WayOut: his carrier struck a base of the side (A4's CarrierStruck): a submarine waits ahead on her way out, no ambush
        // roll, her slot used.)
        // ((A last move must not be struck off unless its answer was actually sent) What the
        // answer writes once something is sent on it (Settle): the lean's extra raid there today (RaidRegion: null, none) and his last move
        // struck off (MoveKey: null, none).)
        internal sealed class CounterAnswer
        {
            public readonly string Kind, Why;
            public readonly bool MissileSubmarine, Raid, WayOut;
            public string RaidRegion;
            public int? MoveKey;
            // ((T, the guard) An answer a style turned: the style, what it turned and the choice's key, and the answer without it (Plain),
            // which the caller makes instead where the guard refuses the turn (Commander.SendToShare; Draw compares the two draws whole).)
            public CounterAnswer Plain;
            public EnemyStyle.Kind Style;
            public string StyleWhat, StyleKey;
            // (The table's carrier row: her answer may come under the band's floor, a second arrival making up the rest. ((1.0.1) Her
            // answer is now any surface group's (a surface action group, in open ocean a missile submarine); the flag is kept for that.)
            // (A flag of its own, set by the row, never read from the readout.))
            public readonly bool Carrier;

            public CounterAnswer(string kind, bool missileSubmarine, bool raid, string why, bool wayOut = false, bool carrier = false)
            {
                Kind = kind;
                MissileSubmarine = missileSubmarine;
                Raid = raid;
                Why = why;
                WayOut = wayOut;
                Carrier = carrier;
            }
        }

        // (P4, A1) A missile submarine's template: a submarine template whose missions hold "strike" (sov_ssgn where red is the AI).
        public static bool MissileSubmarine(GroupTemplateDefinition t) => t != null && t.kind == "submarine" && t.missions.Contains("strike");

        // Whether the side has one; with none, any submarine template answers in its place.
        public bool HasMissileSubmarines(string sideId) => GroupTemplates.Of(_state, sideId).Any(MissileSubmarine);

        // (Rework P4, A1: table + what you just did; replaces the three bars of the weak arm of his strongest group) The table, by
        // the kind of his task force `his` in `region`:
        // - a landing force (battalions aboard): the draw by weight and the extra raid (Commander.Defend's answer at any distance unchanged);
        // - any other group of his, escorts, ASW groups and ((1.0.1: so a carrier can get something else than a sub
        //   engagement) carrier groups included (both, always): the extra raid and a surface action group;
        // - his submarines: nothing here (their answer as built: OfSubmarines, AnswersSubmarine, SubmarinePeak; never a raid, P1's
        //   "enemy aircraft never meet his submarines").
        // In open ocean (not the side's own waters, Cast.OwnWaters: only submarines arrive there) a surface action answer becomes the
        // missile submarine's; a submariner admiral turns it into a boat. A carrier group's answer keeps `carrier` (CounterAnswer.Carrier: the
        // second arrival at her). (Before 1.0.1 a carrier group was answered by a missile submarine wherever she sailed.)
        internal CounterAnswer CounterOf(string sideId, TaskForce his, string region)
        {
            if (his == null || his.Ships.Count == 0 || Submarines(his))
                return new CounterAnswer(null, false, false, "his submarines");
            // (A landing force first: "a landing force everything in reach", whatever deck it carries, an LHA's Harriers too.)
            if (_context?.Invasions is Invasions invasions && invasions.Battalions(his) > 0)
                return new CounterAnswer(null, false, true, "a landing force");
            bool carrier = his.Ships.Any(h => CarrierAir.IsCarrier(_catalog, _catalog.Ship(h.UnitIni), h));
            string what = carrier ? "a carrier group" : "a surface group";
            // ((Both, always) Every other group of his, whatever its job (escort, ASW, cover lane, any surface group, ((1.0.1) a
            // carrier group)): the extra raid AND a surface action group; the escort/ASW row and the weak-arm condition went.)
            if (!_cast.OwnWaters(sideId, string.IsNullOrEmpty(region) ? null : region))
                return new CounterAnswer("submarine", true, true, $"{what} in open ocean", carrier: carrier);
            // ((Rework P8, package T2 (e): "the submariner's boat as the counter") The area's admiral a submariner: the row's surface action group
            // becomes a submarine (the extra raid kept) where a boat of the side can sail at his group (Cast.WaterRefusal) and it has a submarine
            // template; else the row as today.)
            // ((T) Not told here: the caller tells it where the guard lets the turn stand.)
            var plain = new CounterAnswer("surfaceAction", false, true, what, carrier: carrier);
            if (EnemyStyle.Of(_state, _catalog, sideId, region) == EnemyStyle.Kind.Submariner && GroupTemplates.Of(_state, sideId).Any(t => t.kind == "submarine")
                && _cast.WaterRefusal(his.Position, submarine: true) == null)
                return new CounterAnswer("submarine", false, true, $"{what}: a submariner's boat", carrier: carrier)
                {
                    Plain = plain, Style = EnemyStyle.Kind.Submariner, StyleWhat = "a counter's surface group is a boat", StyleKey = $"counter:{his.Id}:{_state.Now:yyyyMMddHHmm}",
                };
            return plain;
        }

        // (Rework P4, A1 and A4) A counter at his task force `his` in `region`, on a counter roll (Lean's, Commander.SendToShare's): his last move
        // first ((A4, "what you just did") he sank a surface group of the side within LastMoveHours: the extra raid where a field reaches him, else a
        // submarine, a seeded coin when both can be had; answered once, struck off), else the table (CounterOf). The extra raid, the table's or
        // the last move's, is the lean's one extra raid there today (LeanRaids, ExtraStrikes: two counter rolls in a region still one raid).
        // His carrier's strike on a base (CarrierStruck) is recorded only: B5 answers it.
        // (`commit` false: nothing written yet; the caller settles it once something was sent on it (Settle).)
        // ((R3/R4 over the whole plan) `slotHeld`: his slot counts as held whatever SlotFree says (no B5 way-out
        // answer), for Commander.SendToShare's answer in the plan where a draw's bold turn formed an attack at him: the ambush the turn traded
        // away would have held the slot, so the answer is the one the plain move's plan gives.)
        internal CounterAnswer Answer(string sideId, SideAiState ai, string region, TaskForce his, bool commit = true, bool slotHeld = false)
        {
            CounterAnswer answer = Answered(sideId, ai, region ?? "", his, slotHeld);
            if (commit)
                Settle(ai, answer, ofItsKind: true);
            return answer;
        }

        // (Rework P4, A3, A4) What an answer writes once something was sent on it: the lean's extra raid (any
        // send: the raid is the answer's own, granted for the day), his last move struck off (a raid's answer on any send; a submarine's only
        // when what was sent is of its kind, `ofItsKind`: else the record waits for the next counter roll, whose coin is the same).
        internal void Settle(SideAiState ai, CounterAnswer answer, bool ofItsKind)
        {
            if (answer == null)
                return;
            if (answer.RaidRegion != null)
                ai.Rhythm.LeanRaids[answer.RaidRegion] = _state.Now.Date;
            if (answer.MoveKey is int key && (answer.Kind == null || ofItsKind))
                ai.Rhythm.LastMove.Remove(key);
        }

        private CounterAnswer Answered(string sideId, SideAiState ai, string region, TaskForce his, bool slotHeld = false)
        {
            RhythmState r = ai.Rhythm;
            if (LastMoveOf(_state, r, his) is int key && r.LastMove[key] is HisMove move && move.Kind == HisMoveKind.SankSurface)
            {
                bool raid = FieldReaches(sideId, his.Position), sub = GroupTemplates.Of(_state, sideId).Any(t => t.kind == "submarine");
                CounterAnswer Of(bool byRaid) => byRaid
                    ? new CounterAnswer(null, false, true, "he sank its surface group: a raid") { RaidRegion = region, MoveKey = key }
                    : new CounterAnswer("submarine", false, false, "he sank its surface group: a submarine") { MoveKey = key };
                if (raid && sub)
                {
                    raid = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:lastmove:{key}:{move.At:yyyyMMddHHmm}")).NextDouble() < 0.5;
                    // ((Rework P8, package T2 (d): "the raid-or-boat coin") Leaned by the area's admiral: the raid for a bold one, the boat for a
                    // submariner, the coin for the rest. The coin is drawn all the same, so nothing after it moves.)
                    // ((T) The coin's own answer kept as Plain for the guard; told by the caller where the turn stands.)
                    EnemyStyle.Kind style = EnemyStyle.Of(_state, _catalog, sideId, region);
                    bool coin = raid;
                    if (style == EnemyStyle.Kind.Bold)
                        raid = true;
                    else if (style == EnemyStyle.Kind.Submariner)
                        raid = false;
                    if (raid != coin)
                    {
                        CounterAnswer turned = Of(raid);
                        turned.Plain = Of(coin);
                        turned.Style = style;
                        turned.StyleWhat = raid ? "the last move answered by a raid" : "the last move answered by a boat";
                        turned.StyleKey = $"lastmove:{key}";
                        return turned;
                    }
                }
                if (raid || sub)
                    return Of(raid);
                // (Neither to be had: struck off, the table answers.)
                r.LastMove.Remove(key);
            }
            // ((Rework P4, B5, A4's CarrierStruck: "his carrier struck its base, so submarines wait on her way out") A submarine ahead on her route,
            // where her slot is free and her route has stood (Ahead); struck off once one is set (SetAmbush). No route: the record waits out its
            // LastMoveHours, the table answering meanwhile.)
            if (LastMoveOf(_state, r, his) is int struck && r.LastMove[struck] is HisMove carrier && carrier.Kind == HisMoveKind.CarrierStruck
                && !Quiet(_state, ai, region) && !slotHeld && SlotFree(ai, his) && Ahead(ai, his).Any(p => p.Nm >= AmbushAheadNm))
                return new CounterAnswer("submarine", true, false, "his carrier struck its base: a submarine on her way out", wayOut: true);
            CounterAnswer answer = CounterOf(sideId, his, region);
            if (answer.Raid && FieldReaches(sideId, his.Position))
            {
                answer.RaidRegion = region;
                if (answer.Plain != null)
                    answer.Plain.RaidRegion = region;
            }
            return answer;
        }

        // ((Rework P4, common) The key of his last move recorded for `his` (RhythmState.LastMove): his task force's id, or failing it the record
        // whose lead hull he now holds (a split leaves it with the part holding that hull, a merge inherits it); null: none.)
        internal static int? LastMoveOf(CampaignState state, RhythmState r, TaskForce his)
        {
            if (his == null)
                return null;
            if (r.LastMove.ContainsKey(his.Id))
                return his.Id;
            foreach (var m in r.LastMove)
                if (m.Value.LeadHullId != 0 && Recorded(state, m.Key, m.Value.LeadHullId) == his)
                    return m.Key;
            return null;
        }

        // ((Rework P4, common: "a lookup matches the task force with that id or, failing it, the one now holding that hull") The task force of a
        // record of his: the one with `id`, else the one holding `leadHullId`; null.)
        internal static TaskForce Recorded(CampaignState state, int id, int leadHullId)
        {
            foreach (TaskForce t in state.TaskForces)
                if (t.Id == id)
                    return t;
            if (leadHullId == 0)
                return null;
            foreach (TaskForce t in state.TaskForces)
                foreach (Hull h in t.Ships)
                    if (h.Id == leadHullId)
                        return t;
            return null;
        }

        // The lean of a draw in a region (null: off its roll, by weight). ((Rework P4, A1 and A2) Against the group it is drawn at (`target`, its
        // own roll: LeanRoll by that group and `nth`), not his strongest group there: his last move, else the table (Answer, CounterOf).)
        // ((1.0.1 package 7, the far-sea rule) Its odds times the group's far-sea factor (FarOf): a quarter as often far out.)
        internal CounterAnswer Lean(string sideId, SideAiState ai, RegionPace pace, HisGroup target, int nth = 0, bool commit = true)
        {
            if (target == null || !(_state.Mover(target.Id) is TaskForce his) || !LeanRoll(_state, sideId, pace.Region, target.Id, nth, Of(_state).Counter * FarOf(target)))
                return null;
            return Answer(sideId, ai, pace.Region, his, commit);
        }

        // A field of the side with aircraft that can strike ships within a third of their range of `at` (as Commander.Launch reaches).
        // ((Not any loadout of any aircraft) By package C's test of a raid that can fly (RaidHours: ready
        // aircraft, their first anti-ship loadout, a field whose runway is up), so that an answer of a raid is one that can come.)
        public bool FieldReaches(string sideId, GeoPoint at) => RaidHours(sideId, at) != null;

        // (Each kind of strike may fly twice a day there; the lean's one more air raid that day.) How many more strikes of `kind` than
        // Commander.StrikesADay the side may fly today at `at` (null: anywhere it may).
        public static int ExtraStrikes(CampaignState state, SideAiState ai, string kind, GeoPoint? at)
        {
            if (ai == null || !ai.TakenOver)
                return 0;
            string region = at is GeoPoint p ? RegionKey(state, p) : null;
            int extra = 0;
            if (PeakUnderWay(state, ai) is Peak peak && (region == null || peak.Region == region))
                extra++;
            if (kind == Commander.FleetStrike && ai.Rhythm.LeanRaids.Any(l => l.Value == state.Now.Date && (region == null || l.Key == region)))
                extra++;
            return extra;
        }

        // --- Counter raids and the return strike (Rework P4, A6) ---------------------------------

        // (The everyday limits stay; P4's raids do not count against them; at most 2 of those a day. The 4 h gap between raids
        // and the 24 h per task force stay.) Whether a counter raid (Commander.CounterStrike) may launch now: fewer than CounterRaidsPerDay of them
        // today (RhythmState.CounterRaids, side-wide), and none of the side's spaced raids within Commander.StrikeEveryHours (SideAiState.
        // LastStrike, which a counter raid sets too). The 24 h per target is StrikeAt's own (SideAiState.Struck), a field's its respite.
        public static bool CounterRaidAllowed(CampaignState state, SideAiState ai) =>
            ai.Rhythm.CounterRaids.Count(t => t.Date == state.Now.Date) < CounterRaidsPerDay
            && (state.Now - ai.LastStrike).TotalHours >= Commander.StrikeEveryHours
            // ((1.0.1 package 7, "a third of the missions") Only on its air days: AirPace.)
            && AirPace.Day(state, ai.SideId, Commander.CounterStrike, state.Now);

        // A counter raid launched now: counted for the day (the older days' launch times dropped) and for the 4 h gap.
        public static void CountCounterRaid(CampaignState state, SideAiState ai)
        {
            ai.Rhythm.CounterRaids.RemoveAll(t => t.Date != state.Now.Date);
            ai.Rhythm.CounterRaids.Add(state.Now);
            ai.LastStrike = state.Now;
        }

        // (Rework P4, A6: a return strike; a missile salvo answered like an air raid) A strike of his landed on a base
        // held by a side the game master runs for (RunsFor; BaseStrikes.Landed, subscribed in CampaignSim): from aircraft (a squadron's: the field
        // it flew from, its base now; off a deck: her task force) or from his ships' missiles (the group that fired, StrikeLanded.GroupId),
        // recorded (RhythmState.StruckFrom) for the commander's return strike within ReturnStrikeHours (Commander.ReturnStrikes). A strike on
        // the rail or a land site, or a battle's (Battles.FieldHit), is not. Off a deck it is his last move too (A4's CarrierStruck, for B5).
        // One record a source at a time: a second strike from the same field or group before the first is answered adds nothing.
        public void OnStrikeLanded(StrikeLanded strike)
        {
            if (strike?.Base == null || strike.AttackerSideId == null || !_state.IsPlayerSide(strike.AttackerSideId))
                return;
            if (!After(_state, _state.OwnerOf(strike.Base.id), out SideAiState ai))
                return;
            var record = new StruckFrom { At = _state.Now, BaseId = strike.Base.id };
            if (strike.CarrierHullId != 0)
            {
                if (!(Recorded(_state, 0, strike.CarrierHullId) is TaskForce carrier))
                    return;
                (record.TaskForceId, record.HullId, record.LeadHullId) = (carrier.Id, strike.CarrierHullId, carrier.Ships[0].Id);
                ai.Rhythm.LastMove[carrier.Id] = new HisMove { Kind = HisMoveKind.CarrierStruck, At = _state.Now, BaseId = strike.Base.id, LeadHullId = carrier.Ships[0].Id };
            }
            else if (strike.SquadronId != 0)
            {
                if (!(_state.Squadron(strike.SquadronId) is Squadron squadron) || squadron.BaseId == null)
                    return;
                record.FieldId = squadron.BaseId;
            }
            else if (strike.GroupId != 0 && _state.TaskForces.FirstOrDefault(t => t.Id == strike.GroupId) is TaskForce fired && fired.Ships.Count > 0)
                (record.TaskForceId, record.HullId, record.LeadHullId, record.Salvo) = (fired.Id, fired.Ships[0].Id, fired.Ships[0].Id, true);
            else
                return;
            if (ai.Rhythm.StruckFrom.Any(s => !s.Answered && (record.FieldId != null ? s.FieldId == record.FieldId : s.FieldId == null && s.TaskForceId == record.TaskForceId)))
                return;
            ai.Rhythm.StruckFrom.Add(record);
        }

        // --- Over the top, raiders ---------------------------------------------------------------------------------------------------

        // A raider holding its lane: a lane raid, a barrier on his lanes or a blockade, within RaiderStayHours of reaching its station.
        public static bool RaiderHeld(CampaignState state, AiTask task) =>
            task is LaneTask { Kind: null or Commander.LaneRaid or LaneTask.Blockade or LaneTask.SubBlockade } lane
            && lane.OnStationSince != default && (state.Now - lane.OnStationSince).TotalHours < RaiderStayHours;

        // Whether the player's side holds anything on `group` (a contact, aged ones too, a datum, a reveal, a spotter's hold).
        public bool HeHolds(TaskForce group)
        {
            if (_state.PlayerSideId is not string player)
                return false;
            SideIntel intel = _state.IntelOf(player);
            return intel.Contacts.ContainsKey(group.Id) || intel.Datums.ContainsKey(group.Id) || intel.Spotted.ContainsKey(group.Id) || intel.Reveals.Any(x => x.MoverId == group.Id);
        }

        // (Over the top.) Each region whose committed passes its top: its attacking groups, the newest sent first, those he holds anything
        // on sent home, the others leaving quietly (else home), until under it. Never a raider holding its lane, never the defence of its own bases,
        // nor in the first Back period a task given before the takeover.
        private void OverTheTop(string sideId, SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            foreach (RegionPace p in r.Pace.Values.OrderBy(p => p.Region, StringComparer.Ordinal).ToList())
            {
                // (The peak's region too: the plan's rule has no exemption; at a peak its top is the peak's, so only his
                // losses there bring it over.)
                if (p.Ours <= 0 || p.Committed <= p.Top + 1e-6)
                    continue;
                foreach (AiTask task in ai.Tasks.Where(t => r.CommittedIn.TryGetValue(t.MoverId, out string at) && at == p.Region && Attacking(t) != null)
                             .OrderByDescending(t => t.Since).ThenByDescending(t => t.Id).ToList())
                {
                    if (p.Committed <= p.Top + 1e-6)
                        break;
                    // ((Not several enemy groups he can see turning for home at the same minute;
                    // R8: at the takeover, tasks already under way are not cut by 'over the top' (only new assignments are held)) A task given
                    // before the takeover runs its course: the top holds for what the game master sends.)
                    if (task.Since < ai.TakeoverAt)
                        continue;
                    // ((R8: when a peak's 24 h end, chases begun in the peak keep going for the Back hours before 'over
                    // the top' may cut them) A task begun in the last peak's 24 h, in its region, within the Back hours after its end.)
                    if (InPeakGrace(r, task, p.Region))
                        continue;
                    if (RaiderHeld(_state, task) || Attacking(task) is GeoPoint aim && NearOwnBase(sideId, aim, Commander.DefendingNm)
                        || !(GroupById(task.MoverId) is TaskForce group && _state.TaskForces.Contains(group)))
                        continue;
                    double strength = StrengthOf(group);
                    // (The one whole ASW group the gate let a little over the top against a boat of his stays.)
                    if (AtSubmarine(task) && p.Committed - strength < p.Top - 1e-6)
                        continue;
                    if (CapitalStays(ai, group))
                    {
                        // (Its chase ended where it is: on station at the commander's next look, Commander.Home.)
                        ai.Tasks.Remove(task);
                        group.Route.Clear();
                        group.DestinationPortId = null;
                    }
                    else if (HeHolds(group) || KeepsCapital(ai, group))
                        SendHome(ai, group);
                    else
                    {
                        ai.Tasks.Remove(task);
                        group.Route.Clear();
                        group.DestinationPortId = null;
                        if (_cast.RemoveQuietly(group) != null)
                            SendHome(ai, group);
                    }
                    p.Committed = Math.Max(0, p.Committed - strength);
                    if (TargetOf(task) is int targetId && p.Group(targetId) is HisGroup at)
                        at.Committed = Math.Max(0, at.Committed - strength);
                    r.CommittedIn.Remove(group.Id);
                }
            }
        }

        // ((R8) See OverTheTop.)
        private bool InPeakGrace(RhythmState r, AiTask task, string region)
        {
            if (r.LastPeakDue == default || r.LastPeakRegion != null && r.LastPeakRegion != region)
                return false;
            DateTime end = r.LastPeakDue.AddHours(PeakHours);
            return task.Since >= r.LastPeakDue && task.Since < end && _state.Now < end.AddHours(Of(_state).BackHours);
        }

        // A chase of one of his submarine groups, or a search for one.
        private bool AtSubmarine(AiTask task) =>
            task is InterceptTask chase && _state.Mover(chase.TargetId) is TaskForce boat && Submarines(boat)
            || task is LaneTask { Kind: LaneTask.Hunt };

        private bool NearOwnBase(string sideId, GeoPoint at, double nm)
        {
            foreach (BaseDefinition b in _state.Definition.bases)
                if (_state.OwnerOf(b.id) == sideId && GeoPoint.DistanceNm(_state.Position(b), at) <= nm)
                    return true;
            return false;
        }

        // A group of the side sent home now: its task replaced by a way home (ReturnTask), its old course dropped; one already sailing into a port
        // of its (a rout's) keeps that course.
        // `away` (after a battle: where the enemies it fought are): its port the nearest of its side's whose bearing is more than a right angle off
        // theirs, so that its way home doesn't run through them and into a new contact (none such: its way home as any group's).
        public static void SendHome(CampaignState state, SideAiState ai, TaskForce group, GeoPoint? away = null)
        {
            ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
            if (group.AtSea && group.DestinationPortId != null && group.Route.Count > 0 && state.OwnerOf(group.DestinationPortId) == group.SideId)
            {
                ai.Tasks.Add(new ReturnTask { MoverId = group.Id, Id = state.NextId(), Since = state.Now, PortId = group.DestinationPortId, Ordered = true, Away = away });
                return;
            }
            if (group.AtSea)
            {
                group.Route.Clear();
                group.DestinationPortId = null;
            }
            string port = null;
            if (group.AtSea && away is GeoPoint enemy && GeoPoint.DistanceNm(group.Position, enemy) > 0.1)
            {
                double towards = GeoPoint.BearingDeg(group.Position, enemy);
                port = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == group.SideId
                                                         && Math.Abs(((GeoPoint.BearingDeg(group.Position, state.Position(b)) - towards) % 360 + 540) % 360 - 180) > 90)
                    .OrderBy(b => GeoPoint.DistanceNm(group.Position, state.Position(b))).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault()?.id;
            }
            // ((Rework P) Where the enemies were kept with it: turned for its navy's own harbour by the home-waters hold, it still
            // heads away from them.)
            ai.Tasks.Add(new ReturnTask { MoverId = group.Id, Id = state.NextId(), Since = state.Now, PortId = port, Away = away });
        }

        private void SendHome(SideAiState ai, TaskForce group) => SendHome(_state, ai, group);

        // --- Who leaves, home ports stocked ----------------------------------------------------------------------------------

        // A warship group of the side: not a convoy, with a ship that is neither a replenishment ship nor a landing ship.
        private bool Warships(TaskForce t) => Warships(_state, _context?.Invasions, t);

        private static bool Warships(CampaignState state, Invasions invasions, TaskForce t) =>
            t.Convoy == null && t.Ships.Any(s => !Replenishment.Carrier(state.Definition, s.UnitIni) && !LandingShip(state, invasions, s));

        private static bool LandingShip(CampaignState state, Invasions invasions, Hull hull) => invasions != null ? invasions.LiftOf(hull) > 0
            : state.Definition.ground?.lift != null && state.Definition.ground.lift.ContainsKey(hull.UnitIni);

        // Its naval bases and the warship groups keeping each stocked (in port there, or at sea within HomeStockNm), by base id.
        private SortedDictionary<string, List<TaskForce>> Stocks(string sideId, List<TaskForce> groups) => Stocks(_state, _context?.Invasions, sideId, groups);

        private static SortedDictionary<string, List<TaskForce>> Stocks(CampaignState state, Invasions invasions, string sideId, List<TaskForce> groups)
        {
            var stocks = new SortedDictionary<string, List<TaskForce>>(StringComparer.Ordinal);
            foreach (BaseDefinition b in state.Definition.bases)
            {
                if (b.kind != BaseKind.NavalBase || state.OwnerOf(b.id) != sideId)
                    continue;
                GeoPoint at = state.Position(b);
                stocks[b.id] = groups.Where(t => Warships(state, invasions, t) && (t.AtSea ? GeoPoint.DistanceNm(t.Position, at) <= HomeStockNm : t.PortId == b.id)).ToList();
            }
            return stocks;
        }

        // ((K1c: as 1, big bases keep 3, so far-off bases stay worth scouting and raiding) How many warship groups a
        // naval base of the side keeps: a main naval base (MainBase) MainBaseKeeps, any other one.
        public const int MainBaseKeeps = 3;

        // A main naval base: a naval base with a yard (BaseDefinition.shipyard) or its side's own depot (CampaignState.IsDepot: a depot taken by
        // the other side is no depot of his).
        public static bool MainBase(CampaignState state, BaseDefinition b) => b != null && b.kind == BaseKind.NavalBase && (b.shipyard || state.IsDepot(b));

        public static int Keeps(CampaignState state, BaseDefinition b) => MainBase(state, b) ? MainBaseKeeps : 1;

        // ((S1: worked out once per CommanderFront.Sorties call, not once per candidate) A side's bases and the warship groups
        // keeping each stocked (Stocks), made once by its caller (HomeStockOf; Leave; UsesNow): whether a group is one its base keeps now (Keeps:
        // its last one, at a main naval base its last three; all of a base's while it has no more than it keeps, a group in two bases' lists kept
        // when either keeps it), and a group gone from its base (sailed on a box, left the map) taken off its lists, so that the next one of the
        // same base is read against what stays (a base of four gives one, then keeps three). (The one place the
        // kept rule is written: Use reads it too; each group's bases indexed once, so Keeps costs its own bases only.)
        // ((1.0.1 package 5: small groups only; a base keeps one small group) Only SMALL groups
        // (SmallStock: up to SmallStockShips warships) make the floor and are kept: a bigger group in port may leave as any idle group (the
        // other rules of who leaves still hold), a main naval base keeps up to three small ones, a base taken from the other side the same. A
        // port holding only big groups keeps none of them (emptied, it draws its one small group, HomeStock): the floor
        // in groups of any size held some 40 groups and 110 ships in Hold the Gap's 30-day runs.)
        public const int SmallStockShips = 3;

        private static bool SmallStock(CampaignState state, Invasions invasions, TaskForce t) =>
            t.Ships.Count(s => !Replenishment.Carrier(state.Definition, s.UnitIni) && !LandingShip(state, invasions, s)) <= SmallStockShips;

        internal sealed class HomeStockGuard
        {
            private readonly SortedDictionary<string, List<TaskForce>> _stocks = new SortedDictionary<string, List<TaskForce>>(StringComparer.Ordinal);
            private readonly Dictionary<string, int> _keeps = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Dictionary<int, List<string>> _basesOf = new Dictionary<int, List<string>>();

            // ((1.0.1 package 5, item 19) `overCap`: the side over its cap (RhythmCap.OverCap): the floor stops protecting, but for one small
            // group at each main naval base; any other base keeps none.)
            internal HomeStockGuard(CampaignState state, Invasions invasions, SortedDictionary<string, List<TaskForce>> stocks, bool overCap = false)
            {
                foreach (var s in stocks)
                {
                    _keeps[s.Key] = overCap ? (MainBase(state, state.Base(s.Key)) ? 1 : 0) : Rhythm.Keeps(state, state.Base(s.Key));
                    // ((1.0.1 package 5) Its small groups only: see SmallStockShips.)
                    _stocks[s.Key] = s.Value.Where(t => SmallStock(state, invasions, t)).ToList();
                    foreach (TaskForce t in _stocks[s.Key])
                    {
                        if (!_basesOf.TryGetValue(t.Id, out List<string> bases))
                            _basesOf[t.Id] = bases = new List<string>(1);
                        bases.Add(s.Key);
                    }
                }
            }

            public bool Keeps(TaskForce group) =>
                _basesOf.TryGetValue(group.Id, out List<string> bases) && bases.Any(b => _stocks[b].Count <= _keeps[b]);

            public void Gone(TaskForce group)
            {
                if (!_basesOf.TryGetValue(group.Id, out List<string> bases))
                    return;
                foreach (string b in bases)
                    _stocks[b].Remove(group);
                _basesOf.Remove(group.Id);
            }
        }

        // ((Sorties and home stock must not churn each other; S1: once a call) The side's home stock guard for
        // the commander's sorties (CommanderFront.Sorties): a group its base keeps ((K1c) its last one, at a main naval base its last
        // three) is left home, so that its base never reads short and draws a home stock while it sails a box 150 nm off. Null (no guard) unless
        // the rhythm runs for the side (RunsFor) where it keeps home stock at all (Paced: the tests' frozen campaign has no sea regions, no home
        // stock, and its sorties as before).
        internal static HomeStockGuard HomeStockOf(CampaignState state, Invasions invasions, string sideId)
        {
            if (!Paced(state) || !RunsFor(state, sideId))
                return null;
            List<TaskForce> ours = state.TaskForces.Where(t => t.SideId == sideId && t.Ships.Count > 0).ToList();
            return new HomeStockGuard(state, invasions, Stocks(state, invasions, sideId, ours), OverCap(state, invasions, sideId));
        }

        // Whether `group` is one of the warship groups its base keeps (HomeStockOf, for one group: the tests').
        public static bool OnlyHomeStock(CampaignState state, Invasions invasions, TaskForce group) =>
            Warships(state, invasions, group) && HomeStockOf(state, invasions, group.SideId)?.Keeps(group) == true;

        // (Keep home ports stocked: a naval base of the enemy that is supplied and has no warship group of its side in port or within
        // 100 nm gets one small group in port (a patrol or coastal template; the side's smallest surface template where it has none), the Back
        // hours after it stood empty, through the port test; nothing else comes back by itself.) Each naval base of the side, supplied
        // (Cast.Starved), with none keeping it stocked (Stocks) and none due for it: since when it stood empty (RhythmState.EmptySince); the
        // Back hours after, one arrival in that port (ArrivalPurpose.Home: the cast places it there only, through the port test and, after
        // Cast.LastResortHours, the last resort at that port). A patrol or coastal template by weight; none, the side's smallest surface
        // template (Decide drawn to fit the least strength); never capital. Not committed and apart from the share's arrivals; none for a region a
        // group left that day.
        // ((K1c: an enemy main naval base keeps at least three groups) A main naval base (MainBase) with fewer than MainBaseKeeps for
        // the Back hours (RhythmState.EmptySince: since when it has had fewer than it keeps) gets one more a Back period up to three, the same
        // way: the first (none there) a patrol or coastal group as above, the second and third from the side's surface templates by their
        // weights (the game's seed, Cast.Decide), never capital, never patrol or coastal craft. Any other naval base keeps one.
        private void HomeStock(string sideId, SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            double back = Of(_state).BackHours;
            List<TaskForce> ours = _state.TaskForces.Where(t => t.SideId == sideId && t.Ships.Count > 0).ToList();
            var stocks = Stocks(sideId, ours);
            foreach (string gone in r.EmptySince.Keys.Where(k => !stocks.ContainsKey(k)).ToList())
                r.EmptySince.Remove(gone);
            foreach (var stock in stocks)
            {
                BaseDefinition port = _state.Base(stock.Key);
                bool due = ai.Arrivals.Any(a => a.GroupId == 0 && a.Purpose == ArrivalPurpose.Home && a.PortId == port.id);
                // ((1.0.1 package 5: count them) For the refill only (not the guard): its own warship groups away
                // at sea beyond HomeStockNm (sailed from it, TaskForce.SailedFrom) count too. A port whose groups were only out at sea drew
                // more, which left again once those came home: ships brought in for nothing.)
                int away = ours.Count(t => t.AtSea && t.SailedFrom == port.id && !stock.Value.Contains(t) && Warships(t));
                if (stock.Value.Count + away >= Keeps(_state, port) || due || Cast.Starved(_state, port))
                {
                    r.EmptySince.Remove(port.id);
                    continue;
                }
                if (!r.EmptySince.TryGetValue(port.id, out DateTime since))
                {
                    r.EmptySince[port.id] = _state.Now;
                    continue;
                }
                string region = RegionKey(_state, _state.Position(port));
                // ("That day" is a rolling Cast.LeftPortHours (24 h) after the removal, as a port's (S3), not the
                // calendar date.)
                if ((_state.Now - since).TotalHours < back || r.RemovedFor.TryGetValue(region, out DateTime removed) && (_state.Now - removed).TotalHours < Cast.LeftPortHours)
                    continue;
                string key = region == "" ? null : region;
                bool Small(GroupTemplateDefinition t) => !CapitalTemplate(t) && (t.coastal || t.kind == "patrol");
                // ((1.0.1 package 5: small groups only) A surface group for the floor is a small one (HomeStockGuard keeps only
                // those): a template that comes at SmallStockShips or fewer, drawn at its least (fit 1e-3). A big one drawn here would leave
                // a Back period on and be drawn again: ships in and out for nothing.)
                bool Surface(GroupTemplateDefinition t) => !CapitalTemplate(t) && t.kind != "submarine" && t.kind != "landing" && t.Least <= SmallStockShips;
                Arrival arrival = stock.Value.Count == 0
                    ? _cast.Decide(sideId, key, ArrivalPurpose.Home, inPort: true, allow: Small, portId: port.id, lastResort: false)
                      ?? _cast.Decide(sideId, key, ArrivalPurpose.Home, inPort: true, allow: Surface, fit: 1e-3, portId: port.id)
                    : _cast.Decide(sideId, key, ArrivalPurpose.Home, inPort: true, allow: t => Surface(t) && !PatrolTemplate(t), fit: 1e-3, portId: port.id);
                if (arrival == null)
                    continue;
                (arrival.PortId, arrival.At, arrival.FromId) = (port.id, null, null);
                r.EmptySince.Remove(port.id);
            }
        }

        // (Who leaves: completely dynamic.) Why the side has a use for `group` now (null: none): a task from its commander that is not
        // a filler (Filler); a campaign.json "hold" patrol; a landing's defence off its port (Invasions.Defends; (rework P6, A2) landing ships
        // count only by a landing task of their own, a task above); a landing's escort (in or called in to a port where a landing waits for it: SideAiState.EscortWait); its base's home stock (the only group keeping a naval base stocked: `stock`); within ReachNm (the commander's
        // intercept reach, SendToShare's) of a group of his at sea (`his`); arrived within the Back hours (its arrival's record).
        // ((K1a: a group its commander could really send at him, not patrol craft, not lone ships) Within reach only for a group the
        // share sends by its kind (`sendable`: Commander.ShareSends, SendToShare's own test, worked out once a round) that needs no port and could
        // sail to that point of his and on to its side's nearest naval base on its fuel (Commander.Reaches, CanReach's sum); ((K1b: "His ports
        // with warships in them count like his groups at sea") his ports with warships of his in port among `his`, for this use only (the
        // share, the measure and what is sent go by his groups at sea alone). (K1c) `stock`: the groups its bases keep (HomeStockGuard.Keeps).)
        // ((The long run's diagnostics only) `apartFromP4`: as if P4's own tasks (P4Task) were fillers and its own
        // arrivals (the doorstep's, the reinforcements) no use: what the rules before P4 would have read.)
        private string Use(SideAiState ai, TaskForce group, HomeStockGuard stock, List<(GeoPoint At, GeoPoint? Home, bool Port)> his, HashSet<int> sendable, double back,
                           bool apartFromP4 = false)
        {
            if (HeldPatrol(group))
                return "a hold patrol";
            AiTask task = ai.TaskOf(group.Id);
            if (!Filler(task) && !(apartFromP4 && P4Task(ai, task) != null))
                return "a task";
            // ((Rework P6, A2) Landing ships with no landing of their own no longer: none are kept for a landing to come, each landing is made
            // whole when due (EnemyLandings.MakeForce); idle ones, an older save's, leave by these rules. A landing's defence off its port still.)
            if (_context?.Invasions?.Defends(group.Id) == true)
                return "a landing of its side";
            // ((A part in an operation of its own side (a landing and its escorts, landing ships)) A
            // warship group in a port where a landing waits for its escort (SideAiState.EscortWait: the commander keeps it there, per plan), or
            // called in to that port (Commander.CallEscort's ReturnTask with its PortId).)
            if (!group.AtSea && group.PortId != null && ai.EscortWait.ContainsKey(group.PortId)
                || ai.TaskOf(group.Id) is ReturnTask { PortId: string called } && ai.EscortWait.ContainsKey(called))
                return "a landing's escort";
            if (stock.Keeps(group))
                return "its base's home stock";
            // ((Rebalance trial) A capital group that is no landing's feint is kept for the peaks.)
            if (KeepsCapital(ai, group))
                return "a capital group";
            if (CapitalStays(ai, group))
                return "a capital group at sea";
            GeoPoint at = group.AtSea || !(_state.Base(group.PortId) is BaseDefinition port) ? group.Position : _state.Position(port);
            if (sendable.Contains(group.Id) && his.Count > 0 && AiTask.NeedsPort(_state, _catalog, group) == null)
            {
                double spare = Commander.SpareOf(_catalog, group);
                bool Reached((GeoPoint At, GeoPoint? Home, bool Port) p) => GeoPoint.DistanceNm(p.At, at) <= ReachNm && Commander.Reaches(spare, at, p.At, p.Home);
                if (his.Any(p => !p.Port && Reached(p)))
                    return "within reach of his";
                if (his.Any(p => p.Port && Reached(p)))
                    return "within reach of his port";
            }
            // ((Rework P4, B6) A reinforcement of his operation's port: while that operation is Active only.)
            if (ai.Arrivals.Any(a => a.GroupId == group.Id && (_state.Now - a.PlacedAt).TotalHours < back && ArrivedUseHolds(ai, a)
                                     && !(apartFromP4 && (a.Box != null || a.Purpose == ArrivalPurpose.Reinforce))))
                return "arrived lately";
            return null;
        }

        // ((Rebalance trial) A capital group of the side that is no landing's feint: never taken off the map for want of a use, over the ship
        // cap or over a region's top (Use, Trim, OverTheTop): it waits in port for the next peak.)
        internal bool KeepsCapital(SideAiState ai, TaskForce group) =>
            KeepCapitals && group.Ships.Any(s => CapitalClass(s.UnitIni)) && !EnemyLandings.DistractionGroup(ai, group.Id);

        // ((Rebalance trial: the capital group should be able to stay around and perform several tasks, it is a natural
        // priority target for the player and shouldn't just retire) A capital group of the side at sea that is no landing's feint stays out:
        // with nothing to do it holds a station instead of going home idle (Commander.KeepsStation), free for its next task (the share's
        // sends, the next peak's capital group); it is never taken off the map at sea (Use, Trim) and a chase cut over a region's top leaves
        // it on station (OverTheTop). It goes home as any group does: in need of port (fuel, weapons, damage, long at sea: AiTask.NeedsPort)
        // or beaten; in port the removal rules take it like any group.)
        internal static bool CapitalsStayOut = true;

        internal bool CapitalStays(SideAiState ai, TaskForce group) =>
            CapitalsStayOut && group.AtSea && group.Ships.Any(s => CapitalClass(s.UnitIni)) && !EnemyLandings.DistractionGroup(ai, group.Id);

        // ((The long run's diagnostics only: a breakdown of what kept or added groups) Which of P4's own tasks
        // `task` is; null: none of P4's.
        internal static string P4Task(SideAiState ai, AiTask task) => task switch
        {
            InterceptTask { Homeward: true } => null,
            InterceptTask { Shadow: true } => "shadow",
            InterceptTask { StopNearHisBaseNm: > 0 } => "cripple's chase",
            InterceptTask { Why: "meeting the enemy's chaser" } => "rescue",
            InterceptTask { AttackId: not 0 } => "attack arm",
            InterceptTask { WaitAt: not null } => "ambush wait",
            StationTask { FallBack: true, Homeward: false } => "fall-back",
            LaneTask l when ai.Rhythm.DoorstepCounted.ContainsKey(l.MoverId) => "doorstep box",
            LaneTask l when l.Kind == Commander.LaneRaid && ai.Rhythm.KnownMoves.Any(m => m.GroupId == l.MoverId && m.Step == KnownMove.LaneStep) => "known group's lane raid",
            _ => null,
        };

        // A filler (no use: a task or station from its commander that is not a filler): none; a station off its base (not a depot's
        // guard); a patrol; a sortie or coastal box (the commander's own fillers: CommanderFront.Sorties, CoastalPatrols); on its way home.
        // ((Rework P4, D1) A known group falling back under its fighters (StationTask.FallBack) is a use, not a filler.)
        public static bool Filler(AiTask task) =>
            task is null or PatrolTask or StationTask { Guard: false, FallBack: false } or StationTask { Homeward: true } or ReturnTask or InterceptTask { Homeward: true }
            || task is LaneTask { Kind: LaneTask.Sortie or LaneTask.Coastal };

        // ((K1a, K1b) Made once a round for Use: what the share could send of its groups (Commander.ShareSends), and his places a use
        // is in reach of, each with its side's nearest naval base for the way back (CanReach's): his groups at sea, and his ports with warships of
        // his in them.)
        private (HashSet<int> Sendable, List<(GeoPoint At, GeoPoint? Home, bool Port)> His) UseWorld(string sideId, SideAiState ai, List<TaskForce> ours)
        {
            var sendable = new HashSet<int>(ours.Where(t => Commander.ShareSends(_state, _catalog, ai, t)).Select(t => t.Id));
            List<GeoPoint> navalBases = _state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && _state.OwnerOf(b.id) == sideId).Select(b => _state.Position(b)).ToList();
            GeoPoint? HomeOf(GeoPoint p) => navalBases.Count == 0 ? (GeoPoint?)null : navalBases.OrderBy(b => GeoPoint.DistanceNm(b, p)).First();
            var hisPorts = new SortedSet<string>(StringComparer.Ordinal);
            var his = new List<(GeoPoint At, GeoPoint? Home, bool Port)>();
            foreach (TaskForce t in _state.TaskForces)
            {
                if (t.Ships.Count == 0 || !_state.IsPlayerSide(t.SideId))
                    continue;
                if (t.AtSea)
                    his.Add((t.Position, HomeOf(t.Position), false));
                else if (t.PortId != null && Warships(t))
                    hisPorts.Add(t.PortId);
            }
            foreach (string portId in hisPorts)
                if (_state.Base(portId) is BaseDefinition b)
                    his.Add((_state.Position(b), HomeOf(_state.Position(b)), true));
            return (sendable, his);
        }

        // (The long run's diagnostics only, GameMasterLongRunTests; nothing in the game calls it) Each group of the side and why it has a use now
        // ("no use": none), as Leave reads it.
        internal Dictionary<int, string> UsesNow(string sideId, SideAiState ai, bool apartFromP4 = false)
        {
            List<TaskForce> ours = _state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null && t.Ships.Count > 0).ToList();
            var stock = new HomeStockGuard(_state, _context?.Invasions, Stocks(sideId, ours), OverCap(_state, _context?.Invasions, sideId));
            var (sendable, his) = UseWorld(sideId, ai, ours);
            return ours.ToDictionary(t => t.Id, t => Use(ai, t, stock, his, sendable, Of(_state).BackHours, apartFromP4) ?? "no use");
        }

        // ((The long run's diagnostics only) Whether `group` is within ReachNm of one of the places Use reads (UseWorld:
        // his groups at sea, his ports with warships of his), and if so why "within reach" is no use for it, by Use's own tests in its order:
        // null, none of his places within ReachNm; "needs port: ..." (AiTask.NeedsPort); "not sendable" (Commander.ShareSends); "the fuel round
        // trip fails" (Commander.Reaches false for each place within ReachNm); "in reach" (Use would read it as within reach).
        internal string ReachOf(string sideId, SideAiState ai, TaskForce group)
        {
            var (sendable, his) = UseWorld(sideId, ai, new List<TaskForce> { group });
            GeoPoint at = group.AtSea || !(_state.Base(group.PortId) is BaseDefinition port) ? group.Position : _state.Position(port);
            List<(GeoPoint At, GeoPoint? Home, bool Port)> near = his.Where(p => GeoPoint.DistanceNm(p.At, at) <= ReachNm).ToList();
            if (near.Count == 0)
                return null;
            if (AiTask.NeedsPort(_state, _catalog, group) is string need)
                return "needs port: " + need;
            if (!sendable.Contains(group.Id))
                return "not sendable";
            double spare = Commander.SpareOf(_catalog, group);
            return near.Any(p => Commander.Reaches(spare, at, p.At, p.Home)) ? "in reach" : "the fuel round trip fails";
        }

        // (The long run's diagnostics only) Each naval base of the side and how many warship groups keep it stocked (in port there or at sea
        // within HomeStockNm: Stocks, what the floor of K1c counts).
        internal Dictionary<string, int> StockedNow(string sideId)
        {
            List<TaskForce> ours = _state.TaskForces.Where(t => t.SideId == sideId && t.Ships.Count > 0).ToList();
            return Stocks(sideId, ours).ToDictionary(s => s.Key, s => s.Value.Count);
        }

        // Who leaves now (see the class): a beaten group home (RhythmState.BeatenAt) at once; any other with no use (Use) for the
        // whole Back period (RhythmState.NoUseSince); the cast's own first, then in the order of the
        // state's list (CampaignState.TaskForces: saved, so deterministic; not sorted by id), MostLeavesPerPlan a round, through Cast.RemoveQuietly
        // (its refusals: he holds nothing on it, clear of him, idle, not busy). Never one its base keeps ((K1c) its last, at a main
        // naval base its last three: HomeStockGuard); none
        // from a region an arrival of the rhythm was decided for today ("no group leaves and comes back for the same region on the
        // same day"). A filler box is dropped for the try and given back when refused.
        // ((1.0.1, game master takeover, package 6: careful kept in port first in home stock and Leave; S2) The order its
        // groups are looked at for leaving: the cast's own first, then the rest, each in the state's order, as before; within each, a group whose
        // style is careful (EnemyStyle.OfGroup: its own commander's when big, else its area's admiral's) last, so that of a base's groups the
        // careful one is the one kept in port. Only which group, never how many: who may leave, the home stock's floor and MostLeavesPerPlan are
        // untouched. With no careful group (or the styles off) the old order.
        internal static IEnumerable<TaskForce> LeaveOrder(CampaignState state, IUnitCatalog catalog, List<TaskForce> ours)
        {
            int Careful(TaskForce t) => EnemyStyle.Enabled && EnemyStyle.OfGroup(state, catalog, t) == EnemyStyle.Kind.Careful ? 1 : 0;
            return ours.Where(t => t.Ships.Any(s => s.CastAdded)).OrderBy(Careful).Concat(ours.Where(t => !t.Ships.Any(s => s.CastAdded)).OrderBy(Careful));
        }

        private void Leave(string sideId, SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            double back = Of(_state).BackHours;
            DateTime today = _state.Now.Date;
            List<TaskForce> ours = _state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null && t.Ships.Count > 0).ToList();
            var present = new HashSet<int>(ours.Select(t => t.Id));
            foreach (int gone in r.NoUseSince.Keys.Where(id => !present.Contains(id)).ToList())
                r.NoUseSince.Remove(gone);
            foreach (int gone in r.BeatenAt.Keys.Where(id => !present.Contains(id)).ToList())
                r.BeatenAt.Remove(gone);
            // (The one guard for both the use and the removal: a group gone from a base lowers its list for both. ((1.0.1 package 5, item 19)
            // Over the cap, only one small group at each main naval base.))
            var guard = new HomeStockGuard(_state, _context?.Invasions, Stocks(sideId, ours), OverCap(_state, _context?.Invasions, sideId));
            var (sendable, his) = UseWorld(sideId, ai, ours);
            var leaving = new List<TaskForce>();
            foreach (TaskForce group in LeaveOrder(_state, _catalog, ours))
            {
                // (Beaten: home, it leaves at once; refused, it rests in port RestDays (Commander.Resting), then is a group like any other. At sea
                // on its way home it waits; at sea on other work it is a group like any other.)
                if (r.BeatenAt.TryGetValue(group.Id, out DateTime beaten))
                {
                    if (group.AtSea)
                    {
                        if (ai.TaskOf(group.Id) is ReturnTask or InterceptTask { Homeward: true } or StationTask { Homeward: true })
                            continue;
                        r.BeatenAt.Remove(group.Id);
                    }
                    else if (Resting(_state, ai, group))
                    {
                        leaving.Add(group);
                        continue;
                    }
                    else if ((_state.Now - Home(group, beaten)).TotalDays >= RestDays)
                        r.BeatenAt.Remove(group.Id);
                }
                if (Use(ai, group, guard, his, sendable, back) != null)
                {
                    r.NoUseSince.Remove(group.Id);
                    continue;
                }
                if (!r.NoUseSince.TryGetValue(group.Id, out DateTime since))
                {
                    r.NoUseSince[group.Id] = _state.Now;
                    continue;
                }
                if ((_state.Now - since).TotalHours >= back)
                    leaving.Add(group);
            }
            // (The beaten first: they leave without the wait.)
            leaving = leaving.OrderBy(t => r.BeatenAt.ContainsKey(t.Id) ? 0 : 1).ToList();
            int left = 0;
            foreach (TaskForce group in leaving)
            {
                if (left >= MostLeavesPerPlan)
                    return;
                GeoPoint at = group.AtSea || !(_state.Base(group.PortId) is BaseDefinition port) ? group.Position : _state.Position(port);
                string region = RegionKey(_state, at);
                if (ai.Arrivals.Any(a => (a.Region ?? "") == region && a.Decided.Date == today && a.Purpose is ArrivalPurpose.Everyday or ArrivalPurpose.Peak or ArrivalPurpose.Home))
                    continue;
                // ((R5b's other direction) Nor, the beaten aside, from a region short of its share now (ShortSince: he is
                // at sea there and an arrival may be decided for it later today), so that none leaves in the morning for a like one to arrive in
                // the afternoon.)
                if (!r.BeatenAt.ContainsKey(group.Id) && r.ShortSince.ContainsKey(region))
                    continue;
                // ((K1c) Never one of the groups its base keeps: its last one, at a main naval base its last three, a beaten one included.)
                if (guard.Keeps(group))
                    continue;
                AiTask task = ai.TaskOf(group.Id);
                string fromPort = group.AtSea ? null : group.PortId;
                // (Given back at its old place in the list, so that a refused try changes no order the tasks run in.)
                int index = task is LaneTask ? ai.Tasks.IndexOf(task) : -1;
                if (index >= 0)
                    ai.Tasks.RemoveAt(index);
                if (_cast.RemoveQuietly(group) != null)
                {
                    if (index >= 0)
                        ai.Tasks.Insert(Math.Min(index, ai.Tasks.Count), task);
                    continue;
                }
                guard.Gone(group);
                r.NoUseSince.Remove(group.Id);
                r.BeatenAt.Remove(group.Id);
                r.RemovedFor[region] = _state.Now;
                // ((R5b by place) And the port it left, so that no everyday or peak arrival comes into it that day
                // (Cast.LeftToday).)
                if (fromPort != null)
                    r.LeftPort[fromPort] = _state.Now;
                left++;
            }
        }

        // When a beaten group came home: its docking since the beating (TaskForce.InPortSince), or the beating itself when it was in port then.
        private static DateTime Home(TaskForce group, DateTime beaten) => group.InPortSince > beaten ? group.InPortSince : beaten;

        // ((If he keeps watching the port it stays there three days, given no task) A beaten group of the side (RhythmState.BeatenAt)
        // in port within RestDays of coming home: the commander gives it nothing (Commander.Free, Idle); Leave takes it when it can. Only for a
        // side the rhythm runs for (RunsFor).
        public static bool Resting(CampaignState state, SideAiState ai, TaskForce group) =>
            ai != null && !group.AtSea && ai.Rhythm.BeatenAt.TryGetValue(group.Id, out DateTime beaten)
            && (state.Now - Home(group, beaten)).TotalDays < RestDays && RunsFor(state, ai.SideId);

        // (It stays there three days, the commander's rest.) The same three days as the enemy commanders' rest (Sim/
        // EnemyCommanders' RestDays; the AI reads nothing of them, IntelReportTests).
        public const double RestDays = 3;

        // A group held to a standing patrol of campaign.json ("hold": an SSBN bastion and its escort): out of the commander's fleet (Commander.
        // Fleet), it does nothing else; it never leaves.
        private bool HeldPatrol(TaskForce group) => _state.Definition.patrols.Any(p => p.hold && p.force == group.Name);

        // --- After a battle (Battles) ---------------------------------------------------------------------------------------------------

        // ((P2/P3: nothing of the rhythm acts before a side's takeover) Whether a battle's aftermath is the
        // rhythm's for `sideId`: a side the game master runs that has taken over (SideAiState.TakenOver). Before it, AfterBattle and
        // AfterBattleOrders do nothing (no Back quiet, no loser sent home) and the pair's bar is P1's hour (Battles.Disengage).
        public static bool RunsFor(CampaignState state, string sideId) => After(state, sideId, out _);

        // ((1.0.1, game master takeover: the one switch; the game master takes over)
        // Whether the game master owns `sideId`'s round: a side it runs for that has taken over (RunsFor), in a world with sea regions (Paced). Then
        // the commander's plan is the game master's own (Commander.GameMasterRound); false (a campaign's "gameMaster": false, the tutorial's hold,
        // before the takeover, the tests' frozen campaign with no sea regions): the old plan round, as before.)
        public static bool OwnsSide(CampaignState state, string sideId) => RunsFor(state, sideId) && Paced(state);

        // ((Rework P7, package C, rule 6: neither) Whether `groupId` is a group the game master, running
        // `ai`'s side, sent against him: any chase of the side's (InterceptTask: a shadow, an ambush's wait, a timed attack's arm, a cripple's or a
        // convoy's chase), an ambush's group, a timed attack's submarine arm, a surprise submarine's boat, or a raider or boat of a lane offensive.
        // Nothing tells him of these (no Admiralty offer, no cable tap line). False for a side it does not run (the tutorial's hold, before the
        // takeover, the allied AI): the old AI's chases keep their tells.
        internal static bool SentAgainstHim(CampaignState state, SideAiState ai, int groupId)
        {
            if (groupId <= 0 || ai == null || !RunsFor(state, ai.SideId))
                return false;
            if (ai.Tasks.Any(t => t is InterceptTask && t.MoverId == groupId))
                return true;
            if (ai.Rhythm is RhythmState r
                && (r.Ambushes.Any(a => a.GroupId == groupId) || r.Attacks.Any(a => a.SubArm == groupId)
                    || r.HiddenSubGroup == groupId || r.HiddenSubs.Any(h => h.GroupId == groupId)))
                return true;
            return ai.Distractions.Any(d => d.Kind == EnemyLanding.Offensive && d.GroupIds.Contains(groupId));
        }

        private static bool After(CampaignState state, string sideId, out SideAiState ai)
        {
            ai = null;
            return sideId != null && Cast.GameMasterSide(state, sideId) && state.AiSides.TryGetValue(sideId, out ai) && ai != null && ai.TakenOver;
        }

        // (Battles.Apply, a battle's outcome applied) For the game master's side in it: its last battle (the lull), Back's quiet where it lost
        // (the battle's region), his heavy losses (a capital ship, or HeavyForceShare of a force's ships in it: the peak put off).
        public static void AfterBattle(CampaignState state, IUnitCatalog catalog, string enemySide, GeoPoint point, BattlePlan plan, ICollection<string> destroyed, bool enemyLost)
        {
            if (!After(state, enemySide, out SideAiState ai))
                return;
            // ((Rework P5, A7: outside the region's share and the rhythm) A battle whose every map group or flight of the side is the
            // surprise submarine counts for nothing here: no last battle, no Back's quiet, no loss of his, no last move, no cripple.)
            if (plan != null && SurpriseOnly(plan, enemySide))
                return;
            RhythmState r = ai.Rhythm;
            string region = RegionKey(state, point);
            // ((Rework P9, F4, F6) A battle of the battle elsewhere: counted for its line; it never moves his peak (no last battle for the lull, no
            // heavy loss of his for the allies' forces), unless a force of his own command fought in it.)
            bool surge = SurgeBattle(state, ai, enemySide, region, plan, destroyed) && SurgeKeepsHisPeak;
            bool hisIn = plan != null && plan.Units.Any(u => state.IsPlayerSide(u.SideId) && u.TaskForce != null && HisCommands(state, u.TaskForce));
            if (!surge || hisIn)
                r.LastBattle = state.Now;
            if (enemyLost)
            {
                DateTime quiet = state.Now.AddHours(Of(state).BackHours);
                if (!r.QuietUntil.TryGetValue(region, out DateTime was) || was < quiet)
                    r.QuietUntil[region] = quiet;
            }
            if (plan == null || destroyed == null)
                return;
            bool Ship(BattleUnit u) => u.Hull != null && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine);
            foreach (var force in plan.Units.Where(u => state.IsPlayerSide(u.SideId) && Ship(u) && u.TaskForce != null).GroupBy(u => u.TaskForce.Id))
            {
                int lost = force.Count(u => destroyed.Contains(u.Tag));
                if (surge && !HisCommands(state, force.First().TaskForce))
                    continue;
                if (lost > 0 && (lost >= HeavyForceShare * force.Count() - 1e-9 || force.Any(u => destroyed.Contains(u.Tag) && BattleImportance.IsCapital(catalog, u.Hull))))
                    r.HisLossAt = state.Now;
            }
            // ((Rework P4, A4: what you just did: he sank its surface group, so bombers or submarines come next) The side lost a
            // battle in which a surface warship of its was sunk (not a convoy's): his last move, for each task force of his in it (the latest
            // only, kept LastMoveHours, answered once: Answer).
            if (enemyLost && plan.Units.Any(u => u.SideId == enemySide && u.Kind == BattleUnitKind.Ship && u.Hull != null && u.TaskForce?.Convoy == null && destroyed.Contains(u.Tag)))
                foreach (TaskForce his in plan.Units.Where(u => state.IsPlayerSide(u.SideId) && u.TaskForce != null && u.TaskForce.Ships.Count > 0).Select(u => u.TaskForce).Distinct())
                    r.LastMove[his.Id] = new HisMove { Kind = HisMoveKind.SankSurface, At = state.Now, LeadHullId = his.Ships[0].Id };
            // ((Rework P4, D4: his own cripples, sometimes) Each surface task force of his that lost a ship in it and is still afloat
            // (not a convoy, not submarines: the search rule): a cripple, one record a battle (Commander.Cripples rolls for it once).
            foreach (TaskForce his in plan.Units.Where(u => state.IsPlayerSide(u.SideId) && Ship(u) && u.TaskForce != null && destroyed.Contains(u.Tag)).Select(u => u.TaskForce).Distinct())
                if (his.Convoy == null && his.Ships.Count > 0 && state.TaskForces.Contains(his) && !his.Ships.All(h => catalog.IsSubmarine(h.UnitIni))
                    && !r.Cripples.Any(c => c.TaskForceId == his.Id && c.BattleAt == state.Now))
                    r.Cripples.Add(new Cripple { TaskForceId = his.Id, LeadHullId = his.Ships[0].Id, BattleAt = state.Now });
        }

        // ((Rework P5, A7) Whether the side's map movers in the plan (Battles.Movers: sorties, defences and traffic aside) are all the surprise
        // submarine's group, and there is one.
        internal static bool SurpriseOnly(BattlePlan plan, string sideId)
        {
            bool any = false;
            foreach (Mover m in Battles.Movers(plan, sideId))
            {
                if (!(m is TaskForce { HiddenSub: true }))
                    return false;
                any = true;
            }
            return any;
        }

        // ((An enemy group that lost or drew is sent home with the 24 h respite a retreating group gets today;
        // a winner's tasks on that group of his end: Battles.Retreat) The game master's side's groups at sea in the battle (`theirs`): lost or
        // drawn, each sent home (SendHome) with a retreat's respite (SideAiState.Retreated) and its chases of `ours` given up (GaveUpChase); a
        // landing turned back when it lost (a draw leaves a landing and a raider holding its lane on). Won: its chases of `ours` end where they are
        // (a new attack needs its next plan, its strength and the region's top: Commander's gate).
        // ((Rework P6, B3) `ashoreLanding`: a keyed landing's group in its battle ashore (Battles.AshoreLandingId), never turned home here: the
        // fight ashore decides it (Invasions.AshoreFought); a keyed landing's lost approach (a sea battle) turns it home as any landing.)
        public static void AfterBattleOrders(CampaignState state, string enemySide, bool enemyLost, bool draw, List<TaskForce> ours, List<TaskForce> theirs, int ashoreLanding = 0)
        {
            if (!After(state, enemySide, out SideAiState ai))
                return;
            // ((May attack again only after its next plan and only if still strong enough) Each pair that fought,
            // kept a Back period: a group of the side sent at one of his again within it only if still strong enough (FoughtLately, Commander).)
            foreach (TaskForce group in theirs.Where(t => t.SideId == enemySide))
                foreach (TaskForce enemy in ours)
                    ai.Rhythm.FoughtAt[InterceptTask.ChaseKey(group.Id, enemy.Id)] = state.Now;
            // ((Rework P4, C6: they call it off) An arm of a timed attack in it: the attack's other arms turn away (lost) or press
            // on (won), its region quiet on a call-off; (only when beaten) a draw changes nothing for them.)
            List<GeoPoint> his = ours.Where(t => state.TaskForces.Contains(t) && t.AtSea).Select(t => t.Position).ToList();
            HashSet<int> pressing = CallOff(state, ai, enemyLost, draw, ours, theirs, his.Count == 0 ? (GeoPoint?)null : new GeoPoint(his.Average(p => p.Lat), his.Average(p => p.Lon)));
            if (enemyLost || draw)
            {
                List<GeoPoint> fought = ours.Where(t => state.TaskForces.Contains(t) && t.AtSea).Select(t => t.Position).ToList();
                GeoPoint? enemyAt = fought.Count == 0 ? (GeoPoint?)null : new GeoPoint(fought.Average(p => p.Lat), fought.Average(p => p.Lon));
                foreach (TaskForce group in theirs.Where(t => t.SideId == enemySide && t.Convoy == null && state.TaskForces.Contains(t) && t.AtSea && t.Id != ashoreLanding))
                {
                    AiTask task = ai.TaskOf(group.Id);
                    if (draw && (task is InvasionTask or CoverLandingTask || RaiderHeld(state, task)))
                        continue;
                    ai.Retreated[group.Id] = state.Now;
                    // ((A beaten group leaves once home) One that lost (not a draw's): Leave takes it once in port.)
                    if (enemyLost)
                    {
                        ai.Rhythm.BeatenAt[group.Id] = state.Now;
                        // ((P6 D3) A turned feint beaten on its way home: -5 once, EnemyLandings.FeintCaught.)
                        EnemyLandings.FeintCaught(state, ai, group.Id, "beaten off");
                    }
                    foreach (TaskForce enemy in ours)
                        ai.GaveUpChase[InterceptTask.ChaseKey(group.Id, enemy.Id)] = state.Now;
                    if (task is InvasionTask landing)
                    {
                        if (!landing.Landed && !landing.Homeward)
                        {
                            landing.TurnedBackInBattle ??= "beaten";
                            landing.Homeward = true;
                        }
                        continue;
                    }
                    SendHome(state, ai, group, enemyAt);
                }
                return;
            }
            var targets = new HashSet<int>(ours.Select(t => t.Id));
            // ((Rework P4, C6: "An arm that won: the others press on as chases") Not a timed attack's other arms.)
            foreach (InterceptTask chase in ai.Tasks.OfType<InterceptTask>().Where(c => !c.Homeward && targets.Contains(c.TargetId) && !pressing.Contains(c.MoverId)).ToList())
            {
                ai.Tasks.Remove(chase);
                if (state.TaskForces.FirstOrDefault(t => t.Id == chase.MoverId) is TaskForce group && group.AtSea)
                {
                    group.Route.Clear();
                    group.DestinationPortId = null;
                    // ((Rework P4, D1: "it won") Its job done: a known group's next mission at the next plan.)
                    if (!chase.AgainstLanding)
                        MarkJobDone(state, ai, group, chase.TargetId);
                }
            }
        }

        // (The pair's bar of P1 lasts until that side's next plan, and no less than the loop test's 40 minutes.) When the bar on a pair
        // that fought ends for the knowing side `sideId`: its first plan round at or after ReMeetHours from now.
        public const double ReMeetHours = 2 / Movement.ShipMapFactor;

        // (Whether the side's `groupId` fought his `targetId` lately: the pair's bar still on (CampaignState.Fought), or
        // their battle within a Back period (RhythmState.FoughtAt).)
        public static bool FoughtLately(CampaignState state, SideAiState ai, int groupId, int targetId) =>
            state.Fought.Any(f => f.A == groupId && f.B == targetId || f.A == targetId && f.B == groupId)
            || ai.Rhythm.FoughtAt.TryGetValue(InterceptTask.ChaseKey(groupId, targetId), out DateTime at) && (state.Now - at).TotalHours < Of(state).BackHours;

        public static DateTime BarUntil(CampaignState state, string sideId)
        {
            DateTime least = state.Now.AddHours(ReMeetHours);
            if (sideId == null || !state.AiSides.TryGetValue(sideId, out SideAiState ai) || ai.NextPlan == DateTime.MinValue)
                return least;
            DateTime plan = ai.NextPlan;
            while (plan < least)
                plan = plan.AddHours(CampaignAI.PlanEveryHours);
            return plan;
        }
    }

    // (Rework P3) What the rhythm keeps of an enemy side (SideAiState.Rhythm): when it last ran (Through), this plan's numbers by region (Pace) and
    // which region counts each group sent (CommittedIn, made with them: not saved), each region's quiet (QuietUntil: Back after a battle lost there or
    // after a peak), (ArrivedFor: no longer written or read, kept so older saves load), the peak planned or under way
    // and the last one's due time, how many it made, its last battle with the player (the lull), his last heavy loss (HisLossAt: a peak put off),
    // his offensive first seen since the last peak (OffensiveAt), the days of the lean's extra air raid by region (LeanRaids). Empty or default in a
    // save from before: it starts from what it finds.
    internal sealed class RhythmState
    {
        public DateTime Through;
        public readonly Dictionary<string, RegionPace> Pace = new Dictionary<string, RegionPace>();
        [NonSerialized] public Dictionary<int, string> CommittedIn = new Dictionary<int, string>();
        public readonly Dictionary<string, DateTime> QuietUntil = new Dictionary<string, DateTime>();
        // (Each region's last everyday arrival before K4: since K4 the count comes from SideAiState.Arrivals, so it is
        // neither written nor read; kept only so that an older save's entries load.)
        public readonly Dictionary<string, DateTime> ArrivedFor = new Dictionary<string, DateTime>();
        public Peak Peak;
        // ((Rework P6, A2) A big landing's anchored peak (Peak.FixedAt) made while another peak was under way: it becomes the peak once that one
        // is over (Peaks). Null: none; null in an older save.)
        public Peak Anchored;
        public DateTime LastPeakDue;
        public int Peaks;
        public DateTime LastBattle, HisLossAt, OffensiveAt;
        public readonly Dictionary<string, DateTime> LeanRaids = new Dictionary<string, DateTime>();
        // (Since when each region has been short of its share (Everyday, PeakArrivals: an arrival only once the commander
        // has had a plan to send what it has in reach). Empty in a save from before.)
        public readonly Dictionary<string, DateTime> ShortSince = new Dictionary<string, DateTime>();
        // ((Rebalance trial) Each open-ocean region's last everyday roll (Rhythm.OpenOceanTurn): when it was made and
        // whether it let the arrival come. Kept EverydayClockHours. Empty in a save from before.)
        public readonly Dictionary<string, OpenOceanRoll> OpenOceanRolls = new Dictionary<string, OpenOceanRoll>();
        // (When each of its groups last fought each of his (InterceptTask.ChaseKey; AfterBattleOrders), kept a Back period
        // (Measure drops the older): FoughtLately. Empty in a save from before.)
        public readonly Dictionary<string, DateTime> FoughtAt = new Dictionary<string, DateTime>();
        // ((R8) The last peak's region: its chases keep going the Back hours after its 24 h (OverTheTop). Null in a save
        // from before: any region's.)
        public string LastPeakRegion;
        // (When a group last left each region (Leave): no home stock comes for it that day. Empty in a save from before.)
        public readonly Dictionary<string, DateTime> RemovedFor = new Dictionary<string, DateTime>();
        // ((A group with no use for a whole Back period leaves; the saved state kept small) Since when each of its groups has had
        // no use (Leave; a group with a use has no entry).
        public readonly Dictionary<int, DateTime> NoUseSince = new Dictionary<int, DateTime>();
        // ((Home ports stocked) Since when each of its naval bases has stood empty ((K1c) short of the groups it keeps,
        // Rhythm.Keeps) (HomeStock; a stocked one has no entry).
        public readonly Dictionary<string, DateTime> EmptySince = new Dictionary<string, DateTime>();
        // ((A beaten group leaves once home) Its groups beaten in a battle, when (AfterBattleOrders; Leave, Resting).
        public readonly Dictionary<int, DateTime> BeatenAt = new Dictionary<int, DateTime>();
        // ((R5b: no group leaves and comes back on the same day, by place) When a group last left the map from each
        // of its ports (Leave): no everyday or peak arrival is placed in that port for Cast.LeftPortHours after ((S3) a rolling
        // day, Cast.LeftToday). Empty in a save from before.)
        public readonly Dictionary<string, DateTime> LeftPort = new Dictionary<string, DateTime>();
        // ((1.0.1 package 6) The same for its aircraft: when aircraft last left the map from each of its fields over the air cap (Rhythm.AirTrim):
        // no air arrival is made at that field for Cast.LeftPortHours after (Rhythm.AirArrival). Empty in a save from before.)
        public readonly Dictionary<string, DateTime> AirLeftField = new Dictionary<string, DateTime>();
        // ((Rework P4, A4) His last move by his task force's id (the latest only, kept Rhythm.LastMoveHours, struck off once answered: Rhythm.
        // Answer). (A6) His strikes on its bases waiting for their return strike (Rhythm.OnStrikeLanded, Commander.ReturnStrikes). The
        // launch times of today's counter raids (Rhythm.CounterRaidAllowed). Empty in a save from before.)
        public readonly Dictionary<int, HisMove> LastMove = new Dictionary<int, HisMove>();
        public readonly List<StruckFrom> StruckFrom = new List<StruckFrom>();
        public readonly List<DateTime> CounterRaids = new List<DateTime>();
        // ((Rework P4, B) His routes as they stood (Rhythm.SeeRoutes: his task force's id to what is left of his waypoints and the plan it was
        // first seen), the side's moves ahead of him (Ambushes, AmbushesMade their numbers), when a submarine of P4's was set ahead of each task
        // force of his (SubAheadAt, P5 reads it) and when a hidden submarine of P5's met one (HiddenSubAt, written by P5). Empty in a save from
        // before.)
        public readonly Dictionary<int, SeenRoute> RouteSeen = new Dictionary<int, SeenRoute>();
        public readonly List<Ambush> Ambushes = new List<Ambush>();
        public int AmbushesMade;
        // ((Rework P5, A1) Neither is written any more: P4's seam reads its own submarine ambushes (Ambushes, by his ships) and P5's met records
        // (HiddenSubs). An older save's SubAheadAt is still read until it runs out; both kept so that an older save loads.)
        public readonly Dictionary<int, DateTime> SubAheadAt = new Dictionary<int, DateTime>();
        public readonly Dictionary<int, DateTime> HiddenSubAt = new Dictionary<int, DateTime>();
        // ((Rework P5, A2) The surprise submarine's records (AI/HiddenSubs: one per task force of his and day rolled, a met one kept
        // HiddenSubs.FleetGapDays), the decided one waiting for the next free Contacts step (its key, null none) and the boat's group while its
        // contact lasts (0 none). Empty in a save from before.)
        public readonly List<HiddenSub> HiddenSubs = new List<HiddenSub>();
        public string HiddenSubDue;
        public int HiddenSubGroup;
        // ((Rework P5, B1) The minute its decision last ran (HiddenSubs.Run: once per plan minute). Default in a save from before.)
        public DateTime HiddenSubThrough;
        // ((Rework P4, B6) His operations seen accepted and their port's reinforcement (Rhythm.Reinforce: once per port per Back period). (B8) Since
        // when nothing of his has been at sea (Measure; default: something is), and the doorstep's boxes counted in his port's region while
        // their groups keep them (Commander.Doorstep: their group's id to that region). Empty or default in a save from before.)
        public readonly List<Reinforcement> Reinforced = new List<Reinforcement>();
        public DateTime NoneAtSeaSince;
        public readonly Dictionary<int, string> DoorstepCounted = new Dictionary<int, string>();
        // ((1.0.1, game master takeover, package 2: one a week per area) When each sea region last had its lane raider
        // (Commander.LaneRaids: a box given to a free boat or an arrival decided), by region ("" none). Empty in a save from before: each region's
        // first at the next plan its roll allows. ((Package 2, S1) And when each region's lane raid week opened (its far-sea roll made
        // once for it, on that day: Rhythm.FarRollOn). Empty in a save from before: its first week opens at the next plan.)
        public readonly Dictionary<string, DateTime> LaneRaidAt = new Dictionary<string, DateTime>();
        public readonly Dictionary<string, DateTime> LaneWeek = new Dictionary<string, DateTime>();
        // ((Rework P4, C) The side's timed attacks on his task forces (Rhythm, AI/RhythmAttack; AttacksMade their numbers), kept
        // Rhythm.AmbushKeepHours after their end (P7 reads them). Empty in a save from before.)
        public readonly List<TimedAttack> Attacks = new List<TimedAttack>();
        public int AttacksMade;
        // ((Rework P4, D: AI/RhythmKnown) Its groups whose attacking chase ended at sea, by group, when (Rhythm.MarkJobDone; Commander.KnownGroups
        // sees to them at the next plan); its known groups' moves (KnownMoves, kept Rhythm.AmbushKeepHours); the pairs its shadows shadow (ShadowPairs,
        // made at each plan: Rhythm.BuildShadows); its beaten groups' gaps to his groups near them and the rescues' rolls (LimpGap); his
        // cripples (Cripples). Empty in a save from before.)
        public readonly Dictionary<int, DateTime> JobDone = new Dictionary<int, DateTime>();
        public readonly List<KnownMove> KnownMoves = new List<KnownMove>();
        public readonly List<long> ShadowPairs = new List<long>();
        // ((A set rebuilt at the plan) ShadowPairs as a set for Battles.EnemySees' look-up at every step: made
        // from the list when first read after a plan or a load (Rhythm.Shadowing), not saved.)
        internal HashSet<long> ShadowSet;
        public readonly Dictionary<string, LimpGap> LimpGap = new Dictionary<string, LimpGap>();
        public readonly List<Cripple> Cripples = new List<Cripple>();
        // ((Rework P6, D6) Today's surprise of each task force of his (Rhythm.Surprised; (P6, E) by his ships: each ship's id to the
        // day, so a split or a merge keeps it). Empty in a save from before.)
        public readonly Dictionary<int, DateTime> Surprised = new Dictionary<int, DateTime>();
        // ((Rework P9, F: AI/RhythmSurge) The battle elsewhere: the one planned or under way (null: none), the last one's due time, since when
        // they are counted (the first plan P9 ran for the side), how many were planned (their seeds' number) and dropped after their put-offs.
        // Null, default or 0 in a save from before: the first a fortnight after its load.)
        public Surge Surge;
        public DateTime LastSurgeDue, SurgeFrom;
        public int Surges, SurgesSkipped;
    }

    // (Rework P4, A4) What he just did to the side: sank a surface group of its in a battle it lost (SankSurface), struck one of its bases off
    // a carrier (CarrierStruck, BaseId the base; B5 answers it). Saved by name.
    internal enum HisMoveKind
    {
        SankSurface,
        CarrierStruck,
    }

    internal sealed class HisMove
    {
        public HisMoveKind Kind;
        public DateTime At;
        public string BaseId;
        // (The first hull of his task force when written: a split leaves the record with the part holding it.)
        public int LeadHullId;
    }

    // (Rebalance trial) An open-ocean region's everyday roll (Rhythm.OpenOceanTurn).
    internal sealed class OpenOceanRoll
    {
        public DateTime At;
        public bool Passed;
    }

    // (Rework P4, A6) One strike of his on a base of the side, waiting for its return strike: when it landed and on which base; the field his
    // squadron flew from (FieldId), else the ship group it came from (TaskForceId, its lead hull, the carrier's or the firing group's first hull:
    // HullId), a missile salvo from ships (Salvo); answered once (Answered), dropped after Rhythm.ReturnStrikeHours.
    internal sealed class StruckFrom
    {
        public DateTime At;
        public string BaseId, FieldId;
        public int TaskForceId, LeadHullId, HullId;
        public bool Salvo, Answered;
    }

    // (Rework P3) One sea region's numbers at a plan (RhythmState.Pace; F7's readout): his strength at sea there (Ours; Mine: his command's in
    // Career; Submarines: his boats' share of it, weighted), what the side has sent against him there (Committed, with the arrivals due for it), the
    // day's share and the top (Share, Top; at a peak both the peak's factor, Factor), and his strongest group there (and his command's).
    internal sealed class RegionPace
    {
        public string Region;
        public double Ours, Mine, Submarines, Committed, Share, Top, Factor = 1;
        // (In Career: what is sent at his own command (chases of its groups, the peak's arrivals due), and at the peak in its
        // region the peak's part on his command (the factor times Mine; 0 otherwise).)
        public double CommittedMine, MineTop;
        public int StrongestId, MineStrongestId;
        public double StrongestStrength, MineStrongestStrength;
        public GeoPoint StrongestAt, MineStrongestAt;
        // ((R1: no more than the band's top at ONE group) Each of his groups at sea there, made with the rest at each
        // Measure: what may be sent at it and what is. Empty in a save from before (the next Measure makes it).
        public readonly List<HisGroup> Groups = new List<HisGroup>();

        public HisGroup Group(int id) => Groups.FirstOrDefault(g => g.Id == id);
    }

    // ((R1 and R2) One group of his at sea in a region (RegionPace.Groups): its counted strength (a submarine group
    // Rhythm.SubmarineWeight times), whether it is submarines, of his own command (Career), where it is; its own share and top (the region's day
    // share and the band's top, or the peak's factor, times its counted strength: Share, Top) and what the side has sent at it (Committed: its
    // chases, the searches for it, the arrivals drawn against it). What is sent at one group never passes its Top (Commander.SendToShare, the
    // arrivals: Rhythm.Draw); an arrival is drawn to fit its gap (Share less Committed).
    internal sealed class HisGroup
    {
        public int Id;
        public double Counted, Share, Top, Committed;
        // (The band's floor on it: the low end of the band, or the peak's factor, times its counted strength.)
        public double Least;
        public bool Submarine, Mine;
        public GeoPoint At;
        // ((Rework P4, A5) A surface group with no other group of his at sea within the join range of its waters plus Rhythm.ExposedSlackNm
        // (Rhythm.Measure): InOrder's exposedFirst takes the weakest such first.)
        public bool Exposed;
        // ((Rework P6, E) Heading for a distraction of the side and run by himself (Rhythm.Baited, at Measure): InOrder takes it first. Saved
        // with the pace like Exposed, marked afresh at each plan; false in an older save.)
        public bool Baited;
        // ((1.0.1 package 7, the far-sea rule) Its far-sea factor at the plan (Rhythm.FarFactor; its Counted already times it): 1 near the
        // side's ports, a quarter far out. 0 in an older save's pace (read as 1).
        public double Far;

        public double Gap => Share - Committed;
        public double Room => Top - Committed;
    }

    // (Rework P3: SideAiState.Peak: due time, region, factor, warned or not, rolled when planned) A peak of the side: when due, its
    // region, factor and warned flag (P7's to show), when and why planned, how often put off, its arrivals and whether its one capital group came.
    internal sealed class Peak
    {
        public DateTime Due, PlannedAt;
        public string Region, Why;
        public double Factor;
        public bool Warned, CapitalSent;
        // ((Rebalance trial) How many capital groups came with it, and whether the commander has had its plan to send one from a port
        // (Commander.PeakCapitalFromPort): only then is one brought in (Rhythm.PeakCapital). False in a save from before.)
        public int Capitals;
        public bool PortLooked;
        // ((R4) Its answer to a region of his submarines drawn: two ASW groups and a hunter submarine group.)
        public bool SubmarinesAnswered;
        public int PutOff, Arrivals;
        // ((K2: a missed peak follows him) Planned ahead, its Region is where his strongest force was then (shown and kept as such);
        // true until its due time, when the rhythm aims it again at where his strongest force is then, or puts it off a day with nothing of his
        // at sea. False in a save from before (its region as planned) and for F7's peak, set where it is.
        public bool AimAtDue;
        // ((Rework P4, B7) A peak for his offensive: its operation (OperationId) or, with none, his landing at sea (LandingId; 0: neither), and
        // how often it was put off for want of him at sea in its phase's region (PhasePutOff, Rhythm.PhasePutOffMost at most). (B8) At his
        // doorstep: the port it falls on (null: none), and whether its harbour box and its raider were given (a group in reach, else an arrival:
        // DoorstepSub, DoorstepRaider). 0, null, false in a save from before.)
        public int OperationId, LandingId, PhasePutOff;
        public string Doorstep;
        public bool DoorstepSub, DoorstepRaider;
        // ((Rework P6, A2: around the landing's target) The peak a game master's big landing comes with, anchored when its force
        // is made (Rhythm.Anchor): when (FixedAt; default for every other peak and in an older save) and which landing (EnemyLandingKey, its
        // record's key in SideAiState.Landings). While FixedAt is set nothing moves its Due or Region: not his heavy loss's put-off, not the
        // re-aim at its due time (AimAtDue false), not the phase's put-off. The one freeze flag; P7 reads it to time its warnings.
        public DateTime FixedAt;
        public string EnemyLandingKey;
        // ((Rework P7, package B: hours for attacks; after a peak warning the sea area stays as warned, but
        // the peak can still be put off a day) When it was aimed (Rhythm.Peaks, at the first plan at or after Due - Rhythm.WarnAheadHours, or
        // when planned that close): from then its Region never moves, its Due only later (his heavy loss; nothing of his at sea in its region at
        // its due time: a day). IntelReports.PeakWarnings warns of a warned one at the first report hour after it. Whether it has begun (Begun:
        // the first plan at or after its Due that did not put it off; until then an aimed peak is not under way). Default and false for an
        // anchored peak (FixedAt), F7's, and in an older save (a planned one with AimAtDue still set is aimed at its 12-hour mark).
        // ((P7) A WARNED peak only: an unwarned one is aimed at its due time as before P7 (AimedAt stays default). How often it
        // was put off at its due time for want of him in its region (EmptyPutOff, Rhythm.EmptyPutOffMost at most: then it is dropped and
        // planned again). 0 in an older save.)
        public DateTime AimedAt;
        public bool Begun;
        public int EmptyPutOff;
        // ((Rework P8, package W5) The weather looked at once, when it was first aimed at its due time (Rhythm.StormPutOff), and, put off for a
        // storm over its aim, the due it had then (default: not moved). False and default in an older save.)
        public bool StormChecked;
        public DateTime StormFrom;
        // ((Rework P8, package R1) Under way in a crossing region: the strength of the crossings he sank since the last such peak, taken off its
        // share and top (Rhythm.Measure; CrossingCutTaken once taken). 0 and false in an older save and everywhere else.)
        public double CrossingCut;
        public bool CrossingCutTaken;
    }
}

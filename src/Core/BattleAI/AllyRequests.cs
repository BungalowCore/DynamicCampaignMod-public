using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Grade = DynamicCampaignMod.Core.BattleAI.Seniority;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (Allied battle AI, package 3) The player's requests to the allied side in a played battle, and how its commanders answer them. Per allied surface
    // group: Join me, Hold back, Withdraw, Own judgement; on an enemy contact, Attack this, to every allied group, each answering for
    // itself. All five, but a group may refuse (for example a captain will not tell a carrier to follow him); obedience
    // by rank (Seniority): a commander junior to the player, or of his rank, does what he asks; a senior one never takes Join me,
    // refuses Attack this when the odds are clearly against it (ClearlyBadOdds) and Hold back or Withdraw when he is clearly winning
    // (ClearlyWinningOdds); Own judgement always. Whatever the ranks, a convoy (its escort with it), a convoy's escort group and a
    // landing (its covering group with it) keep their job (Charge): they take Attack this only for a contact that threatens their
    // charge, and refuse the rest.
    //
    // A request taken lives in the allied commander's memory (CommanderMemory.Requests, by group), never on a BattleUnit: nothing of
    // it reaches the plan, BattleExit or the auto-resolve. It stays until another replaces it; Own judgement clears it; a group lost,
    // or the allied side given back to the game (its memory dropped), drops it. At each look (Apply) the requests are put on the
    // look's picture and the planners read them there and in the memory:
    // - Join me: the group escorts the player's flagship (Flagship) on the convoy escort's machinery (Escort intent, its leash round
    //   its station), its station JoinStationNm astern of her (BattleCommander.Keep keeps it there);
    // - Hold back: the group keeps out of the enemy's reach (BattleCommander.Requested: the stand-off out of their reach), plans no
    //   salvo (SalvoPlanner.Shooters), its decks fly no strike, search nor ASW sortie (HeldBackDecks: CAP and AEW only); its ships'
    //   own fire is the game's weapons tight (the Game layer: only at what threatens them);
    // - Withdraw: the group leaves away from the enemy (Withdraw intent, the commander's own way out);
    // - Attack this: the contact is the group's first target (its posture, its salvos, its decks' strikes), within its doctrine and
    //   the keep-clear rule at every look; lost or destroyed, the request ends and the group is on its own judgement again;
    // - Hold back and Withdraw stop counting the player's groups as support in its odds (GroupPicture.FriendsApart);
    // - a group under a request is out of the side plan's roles and pairs and hunts no submarine for the side.
    internal enum AllyRequestKind
    {
        OwnJudgement,
        JoinMe,
        HoldBack,
        Withdraw,
        Attack,
    }

    // Its commander against the player: junior to him, of his rank, or senior.
    internal enum Seniority
    {
        Junior,
        Equal,
        Senior,
    }

    // What an answer says (Words).
    internal enum AllyReply
    {
        Joining,
        Engaging,
        HoldingBack,
        Withdrawing,
        OwnJudgement,
        KeepsStation,
        OddsAgainst,
        Winning,
        StaysWithConvoy,
        GoesOnWithLanding,
        NoTrack,
        TooClose,
        NoShipOfYours,
        NoAnswer,
    }

    // A request of the player's to one allied group: its kind, its target (Attack this: the contact's key and the track number the
    // player saw it under), where a group held back holds when nothing can reach it (null: where it is at the next look). Fresh until
    // the first look after it was taken: its decision is not held by the commander's dwell. (Join me's station: its
    // bearing off the flagship's course, the course it was placed for, since when she has held another (AllyRequests.Station).)
    internal sealed class AllyRequest
    {
        public AllyRequestKind Kind;
        public string TargetKey;
        public int? Track;
        public GeoPoint? HoldAt;
        public bool Fresh = true;
        public double? StationRelDeg, StationCourseDeg, TurnSince;
        // (Held short of a station that cannot be cleared of his ships (JoinLeg.Blocked): told once a spell.)
        public bool Blocked;
    }

    internal readonly struct AllyAnswer
    {
        public readonly bool Accepted;
        public readonly AllyReply Reply;

        public AllyAnswer(bool accepted, AllyReply reply)
        {
            Accepted = accepted;
            Reply = reply;
        }
    }

    // What a group's commander may never leave whatever the ranks (the enemy AI's rule).
    internal enum AllyCharge
    {
        None,
        Convoy,
        Landing,
    }

    internal static class AllyRequests
    {
        // (Join me) Its station on the player's flagship, clear of his formation:
        // - his ships kept out of (KeepOut): each surface group of his a circle round its leader (round the flagship for hers), its
        //   radius the group's spread (its ship farthest from that centre) and JoinClearNm;
        // - the station on the quarter of hers the group is on (JoinQuarterDeg off dead astern, to that side of her course), at least
        //   JoinStationNm from her and JoinPassNm outside her group's circle, pushed out a mile at a time from any other group's
        //   circle (JoinStationMostNm beyond JoinStationNm at most). Placed once, and placed again only when she has held a course
        //   JoinTurnDeg off the one it was placed for JoinTurnMinutes: a group on station does not jump across her when she turns;
        // - the way to it (AroundHim) in his frame (his ships where they are now, the station where it is now), round ALL of his
        //   formation (JoinWay: his groups in company one obstacle, the shorter way round over its hull's
        //   corners, every leg checked against every group, her course's side only as a tie-break; a group inside a circle out by the
        //   nearest clear point; a station that cannot be cleared held short of at the nearest clear point to it);
        // - the aim led along her course for the minutes the leg takes at its best speed (BattleCommander.Keep), at Ahead Full while it
        //   is going round him or more than JoinFullNm off its station, at the telegraph matching her speed within JoinSlackNm of it, and
        //   between the two at the telegraph it had (no flip between the two at each look near 1 nm).
        // (The margin as built: a circle is JoinClearNm beyond a group's spread, and every leg, the straight one too,
        // keeps JoinPassNm outside the circles (the hulls' sides): 2.5 nm planned from the farthest of a group's ships from its centre,
        // never under JoinClearNm from any ship; only a leg from or to a point between two of his groups is held to the circles alone.)
        public const double JoinStationNm = 4, JoinClearNm = 2, JoinPassNm = 0.5, JoinQuarterDeg = 30, JoinTurnDeg = 30, JoinTurnMinutes = 5, JoinStationMostNm = 20;
        // (On station within JoinSlackNm of it (her speed's telegraph); farther, Ahead Full to close it. ((Allied battle
        // AI, package 4) Ahead Full only beyond JoinFullNm; between the two, the telegraph it had.)
        public const double JoinSlackNm = 1, JoinFullNm = 1.5;

        // --- The rank rule ------------------------------------------------------------------------------------------------------------

        // The rule on two places on the ladder: the player's (`player`) and the group commander's (`commander`; null: not found, which
        // counts as of his rank).
        public static Seniority SeniorityOf(int player, int? commander) =>
            !(commander is int theirs) || theirs == player ? Grade.Equal : theirs > player ? Grade.Senior : Grade.Junior;

        // Whether `group`'s commander is junior to the player, of his rank or senior: the player's rank his career's
        // (PlayerCommander.RankIndex: CareerState.Rank in Career: 0 Captain, 1 the one-star, 2 Rear Admiral, 3 Vice Admiral, 4 Admiral),
        // the commander's the rank of the person at the group's node of the campaign's command tree on the same ladder, as the
        // Admiralty reads it (AdmiraltyList.RankIndex of CommanderPerson.RankKey: none or a key it does not know, Captain). A group with
        // no node or a vacant node: Equal (it obeys him as one of his rank would).
        public static Seniority Seniority(CampaignState state, TaskForce group) =>
            SeniorityOf(state == null ? 0 : PlayerCommander.RankIndex(state), CommanderOf(state, group) is CommanderPerson person ? AdmiraltyList.RankIndex(person.RankKey) : (int?)null);

        public static CommanderPerson CommanderOf(CampaignState state, TaskForce group) =>
            state?.Command == null || group == null ? null : Commanders.PersonOf(state, state.Command.NodeOf(group.Id));

        // Who speaks for a group: "Escort Flotilla 3 (Capt. Kenji Mori)", the group's name alone without a commander.
        public static string Speaker(CampaignState state, TaskForce group, string name) =>
            Commanders.Title(state, CommanderOf(state, group)) is string title ? $"{name} ({title})" : name;

        // The menu's header row: "Escort Flotilla 3 · Capt. Kenji Mori", the name alone without a commander.
        public static string Header(CampaignState state, TaskForce group, string name) =>
            Commanders.Title(state, CommanderOf(state, group)) is string title ? $"{name} · {title}" : name;

        // --- Odds -------------------------------------------------------------------------------------------------------------------

        // The two bands, from the odds the commander itself goes by (Doctrine, BattleOdds): clearly against it below the doctrine's
        // WithdrawOdds, where the commander would leave the fight by itself; clearly winning at its CloseOdds plus its Hysteresis,
        // where it would close and keep closing even as the odds dip. Between the two a senior commander takes the player's request:
        // it is the band where he would weigh standing off, and a request is advice he follows there.
        public static double ClearlyBadOdds(Doctrine d) => d.WithdrawOdds;

        public static double ClearlyWinningOdds(Doctrine d) => d.CloseOdds + d.Hysteresis;

        // Whether a group is clearly winning: its odds (BattleOdds.Odds, its friends counted as package 2 has it) against what can
        // reach it and the force round its current target, at ClearlyWinningOdds or better. Nothing of the enemy's held: not winning.
        public static bool Winning(BattlePicture picture, Doctrine d, GroupPicture group, CommanderMemory memory)
        {
            List<ContactPicture> against = BattleOdds.Threats(picture, d, group);
            string current = memory != null && memory.Groups.TryGetValue(group.Id, out GroupMemory m) ? m.TargetKey : null;
            if (current != null && BattleOdds.Targets(picture, d).FirstOrDefault(c => c.Key == current) is ContactPicture target)
                against.AddRange(BattleOdds.Cluster(picture, d, target));
            if (against.Count == 0)
                return false;
            return BattleOdds.Odds(picture, d, group, against, Leaving(memory)).Odds >= ClearlyWinningOdds(d) - 1e-9;
        }

        // Whether the odds of going for `target` are clearly against the group: the force round it and whatever can reach the group.
        public static bool OddsAgainst(BattlePicture picture, Doctrine d, GroupPicture group, ContactPicture target, CommanderMemory memory) =>
            BattleOdds.Odds(picture, d, group, BattleOdds.Cluster(picture, d, target).Concat(BattleOdds.Threats(picture, d, group)), Leaving(memory)).Odds < ClearlyBadOdds(d) - 1e-9;

        private static Func<GroupPicture, bool> Leaving(CommanderMemory memory) =>
            memory == null ? null : g => memory.Groups.TryGetValue(g.Id, out GroupMemory m) && m.Posture == Posture.Withdraw;

        // --- Who keeps his job --------------------------------------------------------------------------------------------------------

        // What a group may never leave: a convoy (the group of its merchants and their escort) and a convoy's escort group, their
        // convoy; a landing and the group covering it, their landing. A group sent to sail with another (Follow) keeps none.
        public static AllyCharge Charge(GroupPicture group) =>
            group.Convoy || group.GuardsConvoy ? AllyCharge.Convoy : group.Landing || group.GuardsLanding ? AllyCharge.Landing : AllyCharge.None;

        // Whether a contact threatens a group's charge: by the commander's own test of a threat (BattleOdds.Threats: within the
        // contact's reach and the doctrine's StandOffMarginNm), at the charge: a convoy or a landing itself, an escort's convoy or
        // landing where its side holds it (GroupPicture.GuardAt; not in the battle: nothing threatens it).
        public static bool ThreatensCharge(BattlePicture picture, Doctrine d, GroupPicture group, ContactPicture contact)
        {
            GeoPoint? at = group.Convoy || group.Landing ? group.Position : group.GuardAt;
            return at is GeoPoint charge && GeoPoint.DistanceNm(charge, contact.Position) <= BattleOdds.Reach(contact, picture) + d.StandOffMarginNm + 1e-9;
        }

        // --- The player's flagship ----------------------------------------------------------------------------------------------------

        // His Career flagship in this battle (CareerState.FlagshipHullId, a ship of his own in the plan): its tag and its group; null
        // when he has none in it (Theatre Commander, a test battle of no career, his flagship elsewhere).
        public static (string Tag, int GroupId)? FlagshipOf(CampaignState state, BattlePlan plan)
        {
            int hull = state?.CareerProgress?.FlagshipHullId ?? 0;
            if (hull == 0 || plan?.Engagement == null || !Career.On(state))
                return null;
            BattleUnit ship = plan.Units.FirstOrDefault(u => u.Hull != null && u.Hull.Id == hull && u.Kind == BattleUnitKind.Ship && u.SideId == plan.Engagement.PlayerSideId && !u.Allied);
            return ship == null ? ((string, int)?)null : (ship.Tag, ship.GroupId);
        }

        // The ship a group asked to join him closes on, among his units afloat in the picture (BattlePicture.Friends): his Career
        // flagship (`flagship`, CommanderMemory.PlayerFlagship); she gone, the leader of her group; else the leader of his largest
        // surface group (the lowest id among equals). Null: no ship of his afloat.
        public static (FriendPicture Group, UnitPicture Ship)? Flagship(BattlePicture picture, string flagship, int flagshipGroup = 0)
        {
            List<FriendPicture> surface = picture.Friends.Where(f => !f.Submarine && f.Units.Count > 0).ToList();
            if (flagship != null)
                foreach (FriendPicture friend in surface)
                    if (friend.Units.FirstOrDefault(u => u.Tag == flagship) is UnitPicture ship)
                        return (friend, ship);
            if (surface.FirstOrDefault(f => f.Id == flagshipGroup && flagshipGroup != 0) is FriendPicture hers)
                return (hers, hers.Units[0]);
            FriendPicture largest = surface.OrderByDescending(f => f.Units.Count).ThenBy(f => f.Id).FirstOrDefault();
            return largest == null ? ((FriendPicture, UnitPicture)?)null : (largest, largest.Units[0]);
        }

        // His surface groups as circles kept out of (the JoinStationNm comment): its centre, its radius; (hers
        // first: the centre the way round him takes her course's sides from, JoinWay).
        public static List<(GeoPoint Centre, double RadiusNm)> KeepOut(BattlePicture picture, FriendPicture flagGroup, UnitPicture flagship)
        {
            var circles = new List<(GeoPoint, double)>();
            foreach (FriendPicture friend in picture.Friends.Where(f => !f.Submarine && f.Units.Count > 0).OrderBy(f => f == flagGroup ? 0 : 1))
            {
                GeoPoint centre = friend == flagGroup && flagship != null ? flagship.Position : friend.Units[0].Position;
                circles.Add((centre, friend.Units.Max(u => GeoPoint.DistanceNm(centre, u.Position)) + JoinClearNm));
            }
            return circles;
        }

        // The side of a course line through `centre` (`headingDeg`) a point is on: +1 starboard (dead ahead and dead astern too), -1 port.
        public static double SideOf(GeoPoint centre, GeoPoint at, double headingDeg) =>
            GeoPoint.DistanceNm(centre, at) < 0.01 ? 1 : ((GeoPoint.BearingDeg(centre, at) - headingDeg) % 360 + 540) % 360 - 180 >= 0 ? 1 : -1;

        // Its station on `ship` (the JoinStationNm comment), the request keeping the quarter and the course it was placed for; `keepOut`
        // his circles, hers first (KeepOut), `groupAt` where the group is, `now` the battle minute.
        public static GeoPoint Station(AllyRequest request, UnitPicture ship, IReadOnlyList<(GeoPoint Centre, double RadiusNm)> keepOut, GeoPoint groupAt, double now)
        {
            double course = ship.CourseDeg;
            bool place = !(request.StationRelDeg is double) || !(request.StationCourseDeg is double placed);
            if (!place)
            {
                if (Off(course, request.StationCourseDeg.Value) > JoinTurnDeg + 1e-9)
                {
                    request.TurnSince ??= now;
                    place = now - request.TurnSince.Value >= JoinTurnMinutes - 1e-9;
                }
                else
                    request.TurnSince = null;
            }
            if (place)
            {
                request.StationRelDeg = 180 - SideOf(ship.Position, groupAt, course) * JoinQuarterDeg;
                request.StationCourseDeg = course;
                request.TurnSince = null;
            }
            double bearing = request.StationCourseDeg.Value + request.StationRelDeg.Value;
            double hers = keepOut.Where(k => GeoPoint.DistanceNm(k.Centre, ship.Position) < 0.01).Select(k => k.RadiusNm).DefaultIfEmpty(0).Max();
            double r = Math.Max(JoinStationNm, hers + JoinPassNm);
            GeoPoint at = GeoPoint.Offset(ship.Position, bearing, r);
            while (keepOut.Any(k => GeoPoint.DistanceNm(k.Centre, at) <= k.RadiusNm + 1e-9) && r < JoinStationNm + JoinStationMostNm)
                at = GeoPoint.Offset(ship.Position, bearing, ++r);
            return at;
        }

        private static double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

        // (Join me) The way from `from` to `goal` round all of his ships (JoinWay: his groups in company one obstacle, every leg checked
        // against all of them, the shorter way round, the group's own side of her course, `headingDeg`, only between two of near the
        // same length; a goal no push could clear held short of).
        public static JoinLeg AroundHim(GeoPoint from, GeoPoint goal, IReadOnlyList<(GeoPoint Centre, double RadiusNm)> keepOut, double headingDeg) =>
            JoinWay.Way(from, goal, keepOut, headingDeg);

        // --- The answer ---------------------------------------------------------------------------------------------------------------

        // How `group`'s commander answers `request` (pure): on the allied commander's picture (the last look's), its commander's
        // `seniority`, the player's units where they are now (`friends`; null: the picture's), its memory (`memory`; null: none: its
        // current target, its groups leaving) and the player's flagship (`flagship`, `flagshipGroup`). Attack this, in this order:
        // the charge (a convoy or a landing, or their escort: only a contact that threatens it), the contact held on the allied table
        // (a target of its doctrine: a surface ship its side has classified, seen within StaleMinutes), the keep-clear rule
        // (KeepClear.AntiShip at the contact with the group's own anti-ship rounds, as a shot at a target: the self-defence exception
        // does not make a request acceptable; a group with no anti-ship missile has none to keep clear), then the rank and the odds.
        // (On the group's own flags, not those its current request put on the picture (Apply): of what Apply changes,
        // the answer reads FriendsApart alone (in the odds: Winning, OddsAgainst), taken off for the answer and put back; the charge
        // (Convoy, Landing, GuardsConvoy, GuardsLanding) Apply never changes, and Join me's Escort intent and station only on a group
        // with none.)
        public static AllyAnswer Answer(AllyRequest request, BattlePicture picture, GroupPicture group, Seniority seniority, IList<KeepClear.Friend> friends = null,
            CommanderMemory memory = null, string flagship = null, int flagshipGroup = 0)
        {
            bool apart = group.FriendsApart;
            group.FriendsApart = false;
            try
            {
                return Answered(request, picture, group, seniority, friends, memory, flagship, flagshipGroup);
            }
            finally
            {
                group.FriendsApart = apart;
            }
        }

        private static AllyAnswer Answered(AllyRequest request, BattlePicture picture, GroupPicture group, Seniority seniority, IList<KeepClear.Friend> friends,
            CommanderMemory memory, string flagship, int flagshipGroup)
        {
            Doctrine d = Doctrine.Of(group.Nation);
            AllyCharge charge = Charge(group);
            AllyReply kept = charge == AllyCharge.Landing ? AllyReply.GoesOnWithLanding : AllyReply.StaysWithConvoy;
            switch (request.Kind)
            {
                case AllyRequestKind.OwnJudgement:
                    return new AllyAnswer(true, AllyReply.OwnJudgement);
                case AllyRequestKind.Attack:
                {
                    ContactPicture target = request.TargetKey == null ? null : BattleOdds.Targets(picture, d).FirstOrDefault(c => c.Key == request.TargetKey);
                    if (charge != AllyCharge.None && !(target != null && ThreatensCharge(picture, d, group, target)))
                        return new AllyAnswer(false, kept);
                    if (target == null)
                        return new AllyAnswer(false, AllyReply.NoTrack);
                    List<WeaponPicture> rounds = group.Units.SelectMany(u => u.Weapons.Where(w => w.Kind == WeaponKind.AntiShip && w.Rounds > 0)).ToList();
                    IList<KeepClear.Friend> theirs = friends ?? KeepClear.FriendsOf(picture);
                    if (rounds.Count > 0 && theirs.Count > 0 && KeepClear.AntiShip(theirs, target.Position, KeepClear.AntiShipRadiusNm(rounds, atPoint: false)) != null)
                        return new AllyAnswer(false, AllyReply.TooClose);
                    if (seniority == Grade.Senior && OddsAgainst(picture, d, group, target, memory))
                        return new AllyAnswer(false, AllyReply.OddsAgainst);
                    return new AllyAnswer(true, AllyReply.Engaging);
                }
            }
            if (charge != AllyCharge.None)
                return new AllyAnswer(false, kept);
            switch (request.Kind)
            {
                case AllyRequestKind.JoinMe:
                    if (seniority == Grade.Senior)
                        return new AllyAnswer(false, AllyReply.KeepsStation);
                    return Flagship(picture, flagship, flagshipGroup) == null ? new AllyAnswer(false, AllyReply.NoShipOfYours) : new AllyAnswer(true, AllyReply.Joining);
                case AllyRequestKind.HoldBack:
                case AllyRequestKind.Withdraw:
                    if (seniority == Grade.Senior && Winning(picture, d, group, memory))
                        return new AllyAnswer(false, AllyReply.Winning);
                    return new AllyAnswer(true, request.Kind == AllyRequestKind.HoldBack ? AllyReply.HoldingBack : AllyReply.Withdrawing);
                default:
                    return new AllyAnswer(false, AllyReply.NoAnswer);
            }
        }

        // The words of an answer: `speaker` (Speaker), `name` the group's alone (No answer), `track`
        // the contact's number as the player's map shows it.
        public static string Words(AllyReply reply, string speaker, string name, int? track = null)
        {
            switch (reply)
            {
                case AllyReply.Joining: return $"{speaker}: Closing on your flagship.";
                case AllyReply.Engaging: return track is int number && number >= 0 ? $"{speaker}: Engaging track {number}." : $"{speaker}: Engaging that contact.";
                case AllyReply.HoldingBack: return $"{speaker}: Holding back. Weapons tight.";
                case AllyReply.Withdrawing: return $"{speaker}: Withdrawing.";
                case AllyReply.OwnJudgement: return $"{speaker}: Acting on my own judgement.";
                case AllyReply.KeepsStation: return $"{speaker}: Negative. I keep my own station.";
                case AllyReply.OddsAgainst: return $"{speaker}: Negative. The odds are against us there.";
                case AllyReply.Winning: return $"{speaker}: Negative. We have the better of them.";
                case AllyReply.StaysWithConvoy: return $"{speaker}: Negative. I stay with the convoy.";
                case AllyReply.GoesOnWithLanding: return $"{speaker}: Negative. I go on with the landing.";
                case AllyReply.NoTrack: return $"{speaker}: No track on that contact yet.";
                case AllyReply.TooClose: return $"{speaker}: Negative. Your ships are too close to that target.";
                case AllyReply.NoShipOfYours: return $"{speaker}: Negative. No ship of yours to close on.";
                default: return $"No answer from {name}.";
            }
        }

        // --- The memory ---------------------------------------------------------------------------------------------------------------

        // A request taken: it replaces the group's last; Own judgement clears it (kept one look on the picture, so that the group is
        // put back on its campaign orders at once: Apply).
        public static void Ask(CommanderMemory memory, int groupId, AllyRequest request)
        {
            if (memory == null || request == null)
                return;
            request.Fresh = true;
            memory.Requests[groupId] = request;
        }

        // A group's request (null: its own judgement).
        public static AllyRequest Of(CommanderMemory memory, int groupId) =>
            memory != null && memory.Requests.TryGetValue(groupId, out AllyRequest request) && request.Kind != AllyRequestKind.OwnJudgement ? request : null;

        // What the menu ticks: the group's request, Own judgement with none.
        public static AllyRequestKind Current(CommanderMemory memory, int groupId) => Of(memory, groupId)?.Kind ?? AllyRequestKind.OwnJudgement;

        // (The menu's greyed, ticked row while the group carries out
        // his Attack this: "Attacking track 7016", the number its "Engaging track N." answer used; null under any other request or none.)
        public static string AttackingRow(CommanderMemory memory, int groupId) =>
            Of(memory, groupId) is AllyRequest r && r.Kind == AllyRequestKind.Attack
                ? r.Track is int number && number >= 0 ? $"Attacking track {number}" : "Attacking that contact" : null;

        // A group under a request: out of the side plan's roles and pairs (SidePlan), no submarine hunt (AswCommander.MayHunt).
        public static bool Takes(CommanderMemory memory, int groupId) => Of(memory, groupId) != null;

        // Held back: no salvo of its own (SalvoPlanner.Shooters).
        public static bool HoldsFire(CommanderMemory memory, int groupId) => Of(memory, groupId)?.Kind == AllyRequestKind.HoldBack;

        // The contact the player asked it to attack (null: none).
        public static string TargetOf(CommanderMemory memory, int groupId) => Of(memory, groupId) is AllyRequest r && r.Kind == AllyRequestKind.Attack ? r.TargetKey : null;

        // The tags of the decks of the groups held back (their ships'): no strike, search nor ASW sortie from them (AirCommander,
        // AswCommander). Empty with none.
        public static ISet<string> HeldBackDecks(BattlePicture picture)
        {
            if (!picture.Groups.Any(g => g.Request?.Kind == AllyRequestKind.HoldBack))
                return None;
            return new HashSet<string>(picture.Groups.Where(g => g.Request?.Kind == AllyRequestKind.HoldBack).SelectMany(g => g.Units.Select(u => u.Tag)));
        }

        // The contacts the player asked groups with a deck to attack, by the deck's tag (AirCommander.Strike puts them first).
        public static Dictionary<string, string> AskedOfDecks(BattlePicture picture)
        {
            var asked = new Dictionary<string, string>();
            foreach (GroupPicture group in picture.Groups.Where(g => g.Request?.Kind == AllyRequestKind.Attack && g.Request.TargetKey != null))
                foreach (UnitPicture unit in group.Units)
                    asked[unit.Tag] = group.Request.TargetKey;
            return asked;
        }

        private static readonly ISet<string> None = new HashSet<string>();

        // (At each look, before the commander plans: AswCommander.Hunts, the look's first planner, then BattleCommander.Plan and
        // AswCommander.Air, which find it done; once a picture: RequestsApplied) The requests put on the
        // look's picture (GroupPicture.Request) and what they change of their groups there; a group no longer afloat or commanded drops
        // its request; an Attack this whose contact its side no longer holds as a target (lost, or watched sunk) ends, the group on its
        // own judgement again (no word to the player; the log has it); a Join me with no ship of his afloat likewise. Own judgement is
        // on the picture this look only. Nothing with no request (every enemy side: never asked).
        public static List<CommandOrder> Apply(BattlePicture picture, CommanderMemory memory)
        {
            var ended = new List<CommandOrder>();
            if (memory == null || memory.Requests.Count == 0 || picture.RequestsApplied)
                return ended;
            picture.RequestsApplied = true;
            foreach (KeyValuePair<int, AllyRequest> entry in memory.Requests.OrderBy(e => e.Key).ToList())
            {
                AllyRequest request = entry.Value;
                GroupPicture group = picture.Groups.FirstOrDefault(g => g.Id == entry.Key && g.Commanded && g.Units.Count > 0);
                if (group == null)
                {
                    memory.Requests.Remove(entry.Key);
                    continue;
                }
                Doctrine d = Doctrine.Of(group.Nation);
                switch (request.Kind)
                {
                    case AllyRequestKind.OwnJudgement:
                        memory.Requests.Remove(entry.Key);
                        break;
                    case AllyRequestKind.Attack:
                        if (!BattleOdds.Targets(picture, d).Any(c => c.Key == request.TargetKey))
                        {
                            memory.Requests.Remove(entry.Key);
                            ended.Add(new GroupNote { GroupId = group.Id, GroupName = group.Name, Reason = $"the attack the player asked on {request.TargetKey} over (no longer held as a target): on its own judgement again" });
                            continue;
                        }
                        // (Its charge kept: a convoy, a landing or their escort goes for it within its own rules.)
                        if (Charge(group) == AllyCharge.None)
                        {
                            group.Intent = BattleIntent.Attack;
                            group.Charges = false;
                        }
                        break;
                    case AllyRequestKind.JoinMe:
                        (FriendPicture Group, UnitPicture Ship)? his = Flagship(picture, memory.PlayerFlagship, memory.PlayerFlagshipGroup);
                        if (his == null)
                        {
                            memory.Requests.Remove(entry.Key);
                            ended.Add(new GroupNote { GroupId = group.Id, GroupName = group.Name, Reason = "no ship of the player's afloat to join: on its own judgement again" });
                            continue;
                        }
                        var (friend, ship) = his.Value;
                        group.Intent = BattleIntent.Escort;
                        group.Charges = false;
                        group.Guards = friend.Id;
                        group.KeepOut = KeepOut(picture, friend, ship);
                        group.GuardAt = Station(request, ship, group.KeepOut, group.Position, picture.Minutes);
                        (group.GuardCourseDeg, group.GuardSpeedKn) = (ship.CourseDeg, ship.SpeedKn);
                        group.JoinsFlagship = true;
                        group.JoinName = ship.Name;
                        break;
                    case AllyRequestKind.HoldBack:
                        group.FriendsApart = true;
                        break;
                    case AllyRequestKind.Withdraw:
                        group.Intent = BattleIntent.Withdraw;
                        group.FriendsApart = true;
                        break;
                }
                group.Request = request;
            }
            return ended;
        }
    }
}

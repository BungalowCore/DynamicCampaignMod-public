using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package H: the side plan: an operations layer
    // giving groups roles (main effort, support, screen, decoy) and concentrating weak groups before engaging) Once a look, before the
    // per-group commander (BattleCommander.Plan), a computer side's fighting surface groups (Fighting: commanded, attacking, holding or in
    // transit, not leaving, not hunting a submarine, no carrier or landing ship of their own) are given a role from what its side knows:
    // - its priority target (PriorityTarget): of the surface contacts its side has classified, the one its doctrine puts first, nearer
    //   its groups first among equals, one a group may go for before any other (with none, the threat its screens stand against), kept
    //   unless another scores StickFactor times as much;
    // - the main effort (MainEffort): of the groups that may go for it (BattleCommander.MayGoFor: their campaign task allows it), the
    //   strongest best placed (strength, its pair's partner's too, over 1 + its distance / DistanceScaleNm), one that can close (CloseOdds
    //   with its partner) before one that can't, kept unless another scores the doctrine's RoleStick times as much after its
    //   RoleDwellMinutes, or one that can close when it can't, or a support that closed on its own (TakeOver);
    // - a screen (Screen) for each high-value group of its side (a carrier's, a landing, a convoy without an escort group) with a threat
    //   known within ScreenThreatNm: the nearest group within the doctrine's ScreenReachNm (one holding or in transit first), posted
    //   ScreenNm out toward the threat (half its distance at most) on deep water; before the main effort for a doctrine that ScreensFirst;
    // - a decoy (Decoy, a doctrine that Feints: the Soviets', the US Navy's) when the side has a spare group (two others still to support
    //   the main effort, or the main effort strong enough alone): the weakest cheap one (FeintShare of the main effort at most), sent to
    //   show itself FeintNm from the target, FeintOffsetDeg off the main effort's axis, radiating; once spent (it withdrew early, its side's
    //   salvo is away, its main effort left), never again;
    // - support (Support) for the others that may go for the target: it adds to the main effort's odds and they to its (SupportRoleNm:
    //   BattleOdds.Ours' partners; a support closing at any distance, Coming), closes behind or abreast of it till the main effort is in its
    //   firing range, then in to its own (BattleCommander.SupportFloor), never before it closes unless strong enough without it (then it
    //   takes the main effort over), and its ships mass with its salvo (SalvoPlanner: a group closing on the same target);
    // - reserve (Reserve) for those that may not: their task, as before (a target of opportunity in reach still allowed).
    // Concentration (Concentrate): two groups that can't win alone against the priority target's force (their strength under CloseOdds
    // of it) but can together, within the doctrine's ConcentrateNm, nations allowed (Doctrine.MayJoin), become a pair: both sail to a
    // rendezvous between them on deep water (not nearer the enemy than the nearer of them, unless out of its reach), and once within
    // PairJoinNm sail in company, the stronger leading, its partner keeping station on it and taking its decisions (BattleCommander.Follow).
    // A pair, not one formation: the game merges two formations only by disbanding one (UnitFormation.AddUnit on another formation's
    // leader calls its Disband: _isDisbanded, out of its taskforce's Formations), and no lever gives it back on a release; and each
    // campaign group stays one of the commander's (its triggers, its battle exit, its readback). A pair parts when one leaves, is gone or
    // hunts, when they drift ConcentrateNm apart, when they couldn't join in time, or when no target is known while they are joining.
    // Hysteresis: a role is kept RoleDwellMinutes but for one it can't hold any more (its main effort changed, its high-value group gone,
    // no post on deep water, its feint spent); the main effort has its own stickiness above; a pair's partner follows its pair at once.
    // Each change once in the log (RoleOrder, PairOrder).
    internal enum GroupRole
    {
        None,
        MainEffort,
        Support,
        Screen,
        Decoy,
        Reserve,
    }

    // (Package H) What a side's plan keeps from one look to the next (CommanderMemory.Side).
    internal sealed class SideMemory
    {
        public string TargetKey;
        public int? MainEffort;
        public double MainSince = double.NegativeInfinity;
        public readonly Dictionary<int, RoleMemory> Roles = new Dictionary<int, RoleMemory>();
        public readonly List<PairMemory> Pairs = new List<PairMemory>();
        // (A support that closed on its own odds while its main effort didn't: the main effort from the next look; the
        // battle minute two groups last parted (no pair of them again for PairCooldownMinutes).)
        public int? TakeOver;
        public readonly Dictionary<(int, int), double> Parted = new Dictionary<(int, int), double>();
        // (The battle minute a group lost the main effort to a TakeOver.)
        public readonly Dictionary<int, double> LostByTakeOver = new Dictionary<int, double>();

        public RoleMemory Of(int groupId)
        {
            if (!Roles.TryGetValue(groupId, out RoleMemory role))
                Roles[groupId] = role = new RoleMemory();
            return role;
        }

        public PairMemory PairOf(int groupId) => Pairs.FirstOrDefault(p => p.Lead == groupId || p.Follower == groupId);
    }

    // A group's role, since when, whom it serves (a support's or a decoy's main effort, a screen's high-value group, a pair's partner's
    // lead), its post this look (a screen's, a decoy's feint point), its feint spent.
    internal sealed class RoleMemory
    {
        public GroupRole Role;
        public double Since = double.NegativeInfinity;
        public int? Of;
        public GeoPoint? Post;
        public bool FeintSpent;
        // (Why its feint ended, for its role change's line.)
        public string SpentWhy;
        // (The salvos on the target when it took the role: its feint ends at the next one.)
        public int SalvosAtStart;
    }

    // Two groups concentrating: the lead (the stronger), its partner, their rendezvous, joined or not, by when they must have.
    internal sealed class PairMemory
    {
        public int Lead, Follower;
        public string LeadName, FollowerName;
        public GeoPoint Rendezvous;
        public bool Joined;
        public double Since, JoinBy;
    }

    // (Package H) A group's role changed (the decision log's line).
    internal sealed class RoleOrder : CommandOrder
    {
        public GroupRole From, To;

        public override string Describe() => $"side plan: {GroupName}: {SidePlan.Text(To)} (was {SidePlan.Text(From)}): {Reason}";
    }

    // (Package H) A pair formed (to its rendezvous), joined (in company) or parted.
    internal sealed class PairOrder : CommandOrder
    {
        public string LeadName, FollowerName;
        public GeoPoint Rendezvous;
        public double ApartNm;
        public bool Joined, Parted;

        public override string Describe() =>
            Parted ? $"side plan: {LeadName} and {FollowerName} part ({Reason})"
            : Joined ? $"side plan: {LeadName} and {FollowerName} joined: they sail in company, {LeadName} leading ({Reason})"
            : $"side plan: {LeadName} and {FollowerName} concentrate at {Rendezvous}, {ApartNm:0} nm apart ({Reason})";
    }

    internal static class SidePlan
    {
        // A pair is joined within PairJoinNm; its partner keeps PairStationNm off its lead, aiming FollowLeadMinutes ahead of it on its way;
        // a support closes no nearer than SupportAbreastNm inside its main effort's range of the target and at flank once SupportLagNm
        // behind it; a screen's post is led ScreenLeadMinutes along its high-value group's course; a pair has its distance at its
        // slowest speed and JoinSlackMinutes to join; a rendezvous, a post or a feint point keeps RoomNm of deep water round it.
        // (Two groups that parted are not paired again for PairCooldownMinutes.)
        public const double PairJoinNm = 3, PairStationNm = 2, FollowLeadMinutes = 10, SupportAbreastNm = 5, SupportLagNm = 10,
                            ScreenThreatNm = 250, ScreenLeadMinutes = 15, JoinSlackMinutes = 20, RoomNm = 2, PairCooldownMinutes = 20;

        public static string Text(GroupRole role) =>
            role switch
            {
                GroupRole.MainEffort => "main effort",
                GroupRole.Support => "support",
                GroupRole.Screen => "screen",
                GroupRole.Decoy => "decoy",
                GroupRole.Reserve => "reserve",
                _ => "no role",
            };

        // The side's roles and pairs for this look (memory.Side), and their changes for the log. `doctrine` null: the doctrine of its
        // strongest fighting group's nation.
        public static IReadOnlyList<CommandOrder> Assign(BattlePicture picture, Doctrine doctrine, CommanderMemory memory)
        {
            var orders = new List<CommandOrder>();
            SideMemory side = memory.Side;
            double now = picture.Minutes;
            List<GroupPicture> fighting = Fighting(picture, memory);
            Doctrine d = doctrine ?? SideDoctrine(picture, fighting);
            ContactPicture target = fighting.Count == 0 ? null : PriorityTarget(picture, d, side, fighting);
            side.TargetKey = target?.Key;
            Prune(picture, d, memory, fighting, target, orders);
            if (target != null)
                Concentrate(picture, d, memory, fighting, target, orders);
            Dictionary<int, Wish> wanted = Wanted(picture, d, memory, fighting, target, now);
            foreach (GroupPicture group in picture.Groups.Where(g => g.Commanded && g.Units.Count > 0).OrderBy(g => g.Id))
            {
                RoleMemory role = side.Of(group.Id);
                Wish wish = wanted.TryGetValue(group.Id, out Wish w) ? w
                    : new Wish(GroupRole.None, null, null, target == null ? "no target known" : "not one of its side's fighting groups now");
                if (wish.Role == role.Role)
                {
                    (role.Of, role.Post) = (wish.Of, wish.Post);
                    continue;
                }
                // (The dwell, but for a role it can no longer hold; the main effort's own stickiness is PickMain's, a pair's partner follows
                // its pair at once.)
                // ((Allied battle AI, package 3) A group under a request of the player's leaves its role at once: AllyRequests.Takes.)
                bool forced = wish.Role == GroupRole.MainEffort || role.Role == GroupRole.MainEffort || side.Pairs.Any(p => p.Follower == group.Id) || role.Role == GroupRole.None
                              || AllyRequests.Takes(memory, group.Id);
                if (!forced && now - role.Since < d.RoleDwellMinutes - 1e-9 && Holds(picture, d, memory, fighting, target, group, role) is Wish kept)
                {
                    (role.Of, role.Post) = (kept.Of, kept.Post);
                    continue;
                }
                orders.Add(new RoleOrder
                {
                    GroupId = group.Id, GroupName = group.Name, From = role.Role, To = wish.Role,
                    Reason = role.Role == GroupRole.Decoy && role.SpentWhy != null ? $"{role.SpentWhy}; {wish.Why}" : wish.Why,
                });
                (role.Role, role.Of, role.Post, role.Since) = (wish.Role, wish.Of, wish.Post, now);
                if (wish.Role == GroupRole.Decoy)
                    role.SalvosAtStart = target != null && memory.SalvoCount.TryGetValue(target.Key, out int salvos) ? salvos : 0;
            }
            return orders;
        }

        // What a look wants of a group: its role, whom it serves, its post, why.
        internal sealed class Wish
        {
            public readonly GroupRole Role;
            public readonly int? Of;
            public readonly GeoPoint? Post;
            public readonly string Why;

            public Wish(GroupRole role, int? of, GeoPoint? post, string why) => (Role, Of, Post, Why) = (role, of, post, why);
        }

        // Its fighting groups: commanded, afloat, attacking, holding or in transit (not escorting a convoy, not on their way out), not
        // leaving (for good or for the odds), not hunting a submarine, not a high-value group itself.
        // ((Allied battle AI, package 3) Nor one under a request of the player's (AllyRequests.Takes): it does what he asked, in no role.)
        public static List<GroupPicture> Fighting(BattlePicture picture, CommanderMemory memory) =>
            picture.Groups.Where(g => g.Commanded && g.Units.Count > 0
                                      && (g.Intent == BattleIntent.Attack || g.Intent == BattleIntent.Hold || g.Intent == BattleIntent.Transit)
                                      && !(memory.Groups.TryGetValue(g.Id, out GroupMemory m) && (m.Final || m.Posture == Posture.Withdraw))
                                      && memory.Asw.HuntOf(g.Id) == null && !HighValue(g) && !AllyRequests.Takes(memory, g.Id))
                .OrderBy(g => g.Id).ToList();

        // A group with a carrier or a landing ship of its own.
        public static bool HighValue(GroupPicture group) => group.Units.Any(u => u.Role == ContactRole.Carrier || u.Role == ContactRole.Amphibious);

        // Its high-value groups to screen: a commanded one with a carrier or a landing ship, a landing, a convoy no escort group guards.
        public static IEnumerable<GroupPicture> HighValueGroups(BattlePicture picture) =>
            picture.Groups.Where(g => g.Units.Count > 0 && (g.Landing || g.Commanded && HighValue(g)
                                                            || g.Convoy && !picture.Groups.Any(e => e.Guards == g.Id && e.Units.Count > 0)))
                .OrderBy(g => g.Id);

        private static Doctrine SideDoctrine(BattlePicture picture, List<GroupPicture> fighting)
        {
            GroupPicture strongest = fighting.OrderByDescending(BattleOdds.Strength).ThenBy(g => g.Id).FirstOrDefault()
                                     ?? picture.Groups.FirstOrDefault(g => g.Commanded);
            return Doctrine.Of(strongest?.Nation);
        }

        // Its priority target: the contact its doctrine puts first that one of its fighting groups may go for, weighed by its distance from
        // their middle, the current one kept unless another scores StickFactor times as much.
        private static ContactPicture PriorityTarget(BattlePicture picture, Doctrine d, SideMemory side, List<GroupPicture> fighting)
        {
            var middle = new GeoPoint(fighting.Average(g => g.Position.Lat), fighting.Average(g => g.Position.Lon));
            ContactPicture best = null;
            double bestScore = 0;
            bool bestAble = false;
            foreach (ContactPicture contact in BattleOdds.Targets(picture, d).OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                // (One a group may go for before any other; with none, the first of all the same: the threat its screens stand against.)
                bool able = fighting.Any(g => BattleCommander.MayGoFor(d, g, contact, BattleOdds.Reach(g)));
                double score = d.PriorityOf(picture, contact) / (1 + GeoPoint.DistanceNm(middle, contact.Position) / BattleCommander.DistanceScaleNm)
                               * (contact.Key == side.TargetKey ? BattleCommander.StickFactor : 1);
                if (best == null || able && !bestAble || able == bestAble && score > bestScore + 1e-9)
                    (best, bestScore, bestAble) = (contact, score, able);
            }
            return best;
        }

        // Pairs parted (one gone, leaving or hunting; drifted apart; not joined in time; no target while joining) and joined.
        private static void Prune(BattlePicture picture, Doctrine d, CommanderMemory memory, List<GroupPicture> fighting, ContactPicture target, List<CommandOrder> orders)
        {
            SideMemory side = memory.Side;
            foreach (PairMemory pair in side.Pairs.ToList())
            {
                GroupPicture lead = picture.Group(pair.Lead), partner = picture.Group(pair.Follower);
                string why = null;
                double apart = lead?.Leader == null || partner?.Leader == null ? double.PositiveInfinity : GeoPoint.DistanceNm(lead.Position, partner.Position);
                if (lead?.Leader == null || partner?.Leader == null)
                    why = $"{(lead?.Leader == null ? pair.LeadName : pair.FollowerName)} is gone";
                else if (!fighting.Contains(lead) || !fighting.Contains(partner))
                    why = $"{(!fighting.Contains(lead) ? lead.Name : partner.Name)} fights with it no longer (leaving, hunting or on its way out)";
                else if (pair.Joined && apart > d.ConcentrateNm + 1e-9)
                    why = $"they drifted {apart:0} nm apart";
                else if (!pair.Joined && picture.Minutes > pair.JoinBy + 1e-9)
                    why = $"they couldn't join in time ({apart:0} nm apart after {picture.Minutes - pair.Since:0} min)";
                else if (!pair.Joined && target == null)
                    why = "no target known any more";
                if (why != null)
                {
                    side.Pairs.Remove(pair);
                    side.Parted[PairKey(pair.Lead, pair.Follower)] = picture.Minutes;
                    orders.Add(new PairOrder { GroupId = pair.Lead, GroupName = pair.LeadName, LeadName = pair.LeadName, FollowerName = pair.FollowerName, Parted = true, Reason = why });
                    continue;
                }
                if (!pair.Joined && apart <= PairJoinNm + 1e-9)
                {
                    pair.Joined = true;
                    orders.Add(new PairOrder { GroupId = pair.Lead, GroupName = pair.LeadName, LeadName = pair.LeadName, FollowerName = pair.FollowerName, Joined = true, Reason = $"{apart:0.0} nm apart" });
                }
            }
        }

        // New pairs: two groups that can't win alone and can together (2. of the header).
        private static void Concentrate(BattlePicture picture, Doctrine d, CommanderMemory memory, List<GroupPicture> fighting, ContactPicture target, List<CommandOrder> orders)
        {
            SideMemory side = memory.Side;
            if (d.ConcentrateNm <= 0)
                return;
            double theirs = Math.Max(BattleOdds.LeastStrength, BattleOdds.Cluster(picture, d, target).Sum(c => BattleOdds.Strength(c, picture, d)));
            List<GroupPicture> free = fighting.Where(g => side.PairOf(g.Id) == null && side.Of(g.Id).Role != GroupRole.Screen && side.Of(g.Id).Role != GroupRole.Decoy
                                                          && BattleCommander.MayGoFor(d, g, target, BattleOdds.Reach(g))).ToList();
            foreach (GroupPicture weak in free.OrderBy(BattleOdds.Strength).ThenBy(g => g.Id).ToList())
            {
                if (side.PairOf(weak.Id) != null || BattleOdds.Strength(weak) / theirs >= d.CloseOdds - 1e-9)
                    continue;
                // (Its partner as weak alone: a group strong enough alone is the main effort or one it supports, which adds to its odds.)
                // (Not two that parted within PairCooldownMinutes: no forming and parting again at each look.)
                GroupPicture other = free.Where(g => g != weak && side.PairOf(g.Id) == null && Doctrine.MayJoin(weak.Nation, g.Nation)
                                                     && !(side.Parted.TryGetValue(PairKey(weak.Id, g.Id), out double parted) && picture.Minutes - parted < PairCooldownMinutes - 1e-9)
                                                     && BattleOdds.Strength(g) / theirs < d.CloseOdds - 1e-9
                                                     && GeoPoint.DistanceNm(weak.Position, g.Position) <= d.ConcentrateNm + 1e-9
                                                     && (BattleOdds.Strength(weak) + BattleOdds.Strength(g)) / theirs >= d.CloseOdds - 1e-9)
                    .OrderBy(g => GeoPoint.DistanceNm(weak.Position, g.Position)).ThenBy(g => g.Id).FirstOrDefault();
                if (other == null)
                    continue;
                bool otherLeads = other.Id == side.MainEffort || weak.Id != side.MainEffort && (BattleOdds.Strength(other) > BattleOdds.Strength(weak) + 1e-9
                                                                                                 || Math.Abs(BattleOdds.Strength(other) - BattleOdds.Strength(weak)) <= 1e-9 && other.Id < weak.Id);
                GroupPicture lead = otherLeads ? other : weak, partner = otherLeads ? weak : other;
                double apart = GeoPoint.DistanceNm(lead.Position, partner.Position);
                GeoPoint? at = apart <= PairJoinNm + 1e-9 ? lead.Position : Rendezvous(picture, d, lead.Position, partner.Position, target);
                if (!(at is GeoPoint rendezvous))
                    continue;
                double together = (BattleOdds.Strength(weak) + BattleOdds.Strength(other)) / theirs;
                var pair = new PairMemory
                {
                    Lead = lead.Id, Follower = partner.Id, LeadName = lead.Name, FollowerName = partner.Name, Rendezvous = rendezvous, Joined = apart <= PairJoinNm + 1e-9,
                    Since = picture.Minutes, JoinBy = picture.Minutes + apart / Math.Max(5, Math.Min(lead.SpeedKn, partner.SpeedKn)) * 60 + JoinSlackMinutes,
                };
                side.Pairs.Add(pair);
                string why = $"against {(target.Identified ? $"the {target.Name}" : "a surface contact")}: odds {BattleOdds.Strength(weak) / theirs:0.00} alone for {weak.Name}, "
                             + $"{together:0.00} together (they close at {d.CloseOdds:0.00})";
                orders.Add(new PairOrder
                {
                    GroupId = lead.Id, GroupName = lead.Name, LeadName = lead.Name, FollowerName = partner.Name, Rendezvous = rendezvous, ApartNm = apart, Joined = pair.Joined,
                    Reason = why,
                });
            }
        }

        private static (int, int) PairKey(int a, int b) => a < b ? (a, b) : (b, a);

        // Where two groups meet: between them (the middle first, then along the line and off it), on deep water with RoomNm round it, not
        // nearer the enemy than the nearer of them unless outside its reach. Null: nowhere.
        public static GeoPoint? Rendezvous(BattlePicture picture, Doctrine d, GeoPoint a, GeoPoint b, ContactPicture target)
        {
            double apart = GeoPoint.DistanceNm(a, b), along = apart < 0.01 ? 0 : GeoPoint.BearingDeg(a, b);
            double nearer = Math.Min(GeoPoint.DistanceNm(a, target.Position), GeoPoint.DistanceNm(b, target.Position));
            double reach = BattleOdds.Reach(target, picture) + d.StandOffMarginNm;
            foreach (double share in new[] { 0.5, 0.4, 0.6, 0.3, 0.7, 0.2, 0.8 })
                foreach (double off in new[] { 0.0, 5, -5, 10, -10 })
                {
                    GeoPoint p = GeoPoint.Offset(GeoPoint.Offset(a, along, share * apart), along + 90, off);
                    double toThem = GeoPoint.DistanceNm(p, target.Position);
                    if (toThem < Math.Min(nearer, reach) - 1e-9 || !Room(picture, p))
                        continue;
                    return p;
                }
            return null;
        }

        // Deep water at `p` and RoomNm round it.
        public static bool Room(BattlePicture picture, GeoPoint p) =>
            picture.Deep(p) && Enumerable.Range(0, 8).All(i => picture.Deep(GeoPoint.Offset(p, i * 45, RoomNm)));

        // The roles this look wants (1. of the header), before the dwell.
        private static Dictionary<int, Wish> Wanted(BattlePicture picture, Doctrine d, CommanderMemory memory, List<GroupPicture> fighting, ContactPicture target, double now)
        {
            SideMemory side = memory.Side;
            var wanted = new Dictionary<int, Wish>();
            if (target == null)
            {
                side.MainEffort = null;
                return wanted;
            }
            var followers = new HashSet<int>(side.Pairs.Select(p => p.Follower));
            foreach (PairMemory pair in side.Pairs)
                wanted[pair.Follower] = new Wish(GroupRole.Support, pair.Lead, null,
                                                 pair.Joined ? $"in company with {pair.LeadName}, which leads their pair" : $"joining {pair.LeadName} at their rendezvous");
            List<GroupPicture> pool = fighting.Where(g => !followers.Contains(g.Id)).ToList();
            List<GroupPicture> able = pool.Where(g => BattleCommander.MayGoFor(d, g, target, BattleOdds.Reach(g))).ToList();
            var screens = new Dictionary<int, Wish>();
            int? main = null;
            double theirs = Math.Max(BattleOdds.LeastStrength, BattleOdds.Cluster(picture, d, target).Sum(c => BattleOdds.Strength(c, picture, d)));
            void Screens()
            {
                foreach (GroupPicture hvu in HighValueGroups(picture))
                {
                    if (!(ScreenFor(picture, d, hvu) is (GeoPoint post, ContactPicture threat)))
                        continue;
                    GroupPicture pick = pool.Where(g => !screens.ContainsKey(g.Id) && g.Id != main && g.Id != hvu.Id && GeoPoint.DistanceNm(g.Position, hvu.Position) <= d.ScreenReachNm + 1e-9)
                        .OrderBy(g => side.Of(g.Id).Role == GroupRole.Screen && side.Of(g.Id).Of == hvu.Id ? 0 : 1)
                        .ThenBy(g => g.Intent == BattleIntent.Attack ? 1 : 0).ThenBy(g => GeoPoint.DistanceNm(g.Position, post)).ThenBy(g => g.Id).FirstOrDefault();
                    if (pick != null)
                        screens[pick.Id] = new Wish(GroupRole.Screen, hvu.Id, post, ScreenWhy(d, hvu, threat));
                }
            }
            void Main()
            {
                List<GroupPicture> candidates = able.Where(g => !screens.ContainsKey(g.Id)).ToList();
                if (candidates.Count == 0)
                    return;
                // ((Package I) A group weighed by its campaign value against the target's force and by its task (CampaignValue.Risk: a
                // valuable group into a cheap target's defences scores less, needs more to close).)
                List<ContactPicture> targetForce = BattleOdds.Cluster(picture, d, target);
                var risks = candidates.ToDictionary(g => g.Id, g => CampaignValue.Risk(picture, d, g, targetForce.Concat(BattleOdds.Threats(picture, d, g))).Factor);
                double Score(GroupPicture g) => Strength(side, picture, g) / (1 + GeoPoint.DistanceNm(g.Position, target.Position) / BattleCommander.DistanceScaleNm) / risks[g.Id];
                // ((No deadlock) One that can close (CloseOdds with its pair's partner) before one that can't; a main effort
                // that can't gives way at once to one that can; a support that closed on its own odds while its main effort didn't
                // (TakeOver, BattleCommander.Weigh) takes it, whatever RoleStick and the dwell.)
                // ("Can close" by the odds the group itself weighs (BattleCommander.Weigh): against the target's
                // cluster and what can reach it, its groups within SupportNm and its pair's partner counted, at CloseOdds for business, its
                // OpportunityOdds otherwise.)
                bool CanClose(GroupPicture g)
                {
                    List<ContactPicture> against = BattleOdds.Cluster(picture, d, target).Concat(BattleOdds.Threats(picture, d, g)).ToList();
                    double odds = BattleOdds.Odds(picture, d, g, against, x => memory.Groups.TryGetValue(x.Id, out GroupMemory m) && m.Posture == Posture.Withdraw,
                                                  x => side.Pairs.Any(p => p.Lead == g.Id && p.Follower == x.Id || p.Follower == g.Id && p.Lead == x.Id)).Odds;
                    return odds >= (g.Intent == BattleIntent.Attack || g.Charges ? d.CloseOdds : d.OpportunityOdds) * CampaignValue.Risk(picture, d, g, against).Factor - 1e-9;
                }
                GroupPicture current = candidates.FirstOrDefault(g => g.Id == side.MainEffort);
                // (A group that lost the main effort to a TakeOver doesn't take it back within twice the dwell while
                // the one that took it is closing: no churn at each dwell.)
                bool currentCloses = current != null && memory.Groups.TryGetValue(current.Id, out GroupMemory cm) && cm.Posture == Posture.Close;
                bool Barred(GroupPicture g) => g != current && currentCloses && side.LostByTakeOver.TryGetValue(g.Id, out double lost) && now - lost < 2 * d.RoleDwellMinutes - 1e-9;
                var closes = candidates.ToDictionary(g => g.Id, CanClose);
                GroupPicture best = candidates.Where(g => !Barred(g)).OrderByDescending(g => closes[g.Id]).ThenByDescending(Score).ThenBy(g => g.Id).FirstOrDefault() ?? current;
                GroupPicture taker = side.TakeOver is int t ? candidates.FirstOrDefault(g => g.Id == t && !Barred(g)) : null;
                side.TakeOver = null;
                if (taker != null)
                {
                    main = taker.Id;
                    if (current != null && current != taker)
                        side.LostByTakeOver[current.Id] = now;
                }
                else if (current == null || best != current && closes[best.Id] && !closes[current.Id]
                         || best != current && closes[best.Id] == closes[current.Id] && Score(best) >= d.RoleStick * Score(current) - 1e-9 && now - side.MainSince >= d.RoleDwellMinutes - 1e-9)
                    main = best.Id;
                else
                    main = current.Id;
                if (main != side.MainEffort)
                    side.MainSince = now;
            }
            if (d.ScreensFirst)
            {
                Screens();
                Main();
            }
            else
            {
                Main();
                Screens();
            }
            side.MainEffort = main;
            foreach (var screen in screens)
                wanted[screen.Key] = screen.Value;
            if (!(main is int me))
            {
                foreach (GroupPicture g in pool.Where(g => !wanted.ContainsKey(g.Id)))
                    wanted[g.Id] = new Wish(GroupRole.Reserve, null, null, "no group of its side may go for the target");
                return wanted;
            }
            GroupPicture effort = picture.Group(me);
            wanted[me] = new Wish(GroupRole.MainEffort, null, null,
                                  $"the best placed to attack {Name(target)} ({GeoPoint.DistanceNm(effort.Position, target.Position):0} nm off, strength {Strength(side, picture, effort):0.0} against {theirs:0.0})");
            // The decoy: a spare cheap group.
            if (d.Feints)
            {
                double mainStrength = Strength(side, picture, effort);
                List<GroupPicture> others = able.Where(g => g.Id != me && !screens.ContainsKey(g.Id)).ToList();
                // (No new decoy once a salvo on the target is away: the feint would end at once.)
                bool salvoed = memory.SalvoCount.TryGetValue(target.Key, out int salvos) && salvos > 0;
                bool spare = (others.Count >= 2 || mainStrength / theirs >= d.CloseOdds - 1e-9)
                             && (!salvoed || others.Any(g => side.Of(g.Id).Role == GroupRole.Decoy && !side.Of(g.Id).FeintSpent));
                GroupPicture decoy = !spare ? null
                    // (A decoy under attack stays one: its commander has it leave early, its feint spent.)
                    // ((Package I) Never a carrier's or a landing's group; the cheapest to the campaign first (CampaignValue.Ours).)
                    : others.Where(g => side.PairOf(g.Id) == null && !side.Of(g.Id).FeintSpent && (!g.UnderAttack || side.Of(g.Id).Role == GroupRole.Decoy)
                                        && BattleOdds.Strength(g) <= d.FeintShare * mainStrength + 1e-9 && !HighValue(g))
                        .OrderBy(g => side.Of(g.Id).Role == GroupRole.Decoy ? 0 : 1).ThenBy(CampaignValue.Ours).ThenBy(BattleOdds.Strength).ThenBy(g => g.Id).FirstOrDefault();
                if (decoy != null && FeintPoint(picture, d, target, effort, decoy) is GeoPoint feint)
                    wanted[decoy.Id] = new Wish(GroupRole.Decoy, me, feint,
                                                $"a spare cheap group (strength {BattleOdds.Strength(decoy):0.0}, the main effort's {mainStrength:0.0}): it shows itself {d.FeintOffsetDeg:0} deg off "
                                                + $"{effort.Name}'s axis to draw the enemy's CAP and strikes");
            }
            foreach (GroupPicture g in able.Where(g => !wanted.ContainsKey(g.Id)))
                wanted[g.Id] = new Wish(GroupRole.Support, me, null, $"supports {effort.Name} against {Name(target)}: closes with it, adds to its odds and its salvo");
            foreach (GroupPicture g in pool.Where(g => !wanted.ContainsKey(g.Id)))
                wanted[g.Id] = new Wish(GroupRole.Reserve, null, null, $"its task keeps it from {Name(target)}: on its task");
            return wanted;
        }

        // The role it has, if it can still hold it (the dwell): its post again for a screen or a decoy. Null: it can't.
        private static Wish Holds(BattlePicture picture, Doctrine d, CommanderMemory memory, List<GroupPicture> fighting, ContactPicture target, GroupPicture group, RoleMemory role)
        {
            SideMemory side = memory.Side;
            if (target == null || !fighting.Contains(group))
                return null;
            bool able = BattleCommander.MayGoFor(d, group, target, BattleOdds.Reach(group));
            switch (role.Role)
            {
                case GroupRole.Support when able && side.MainEffort is int me && me != group.Id:
                    return new Wish(GroupRole.Support, me, null, null);
                case GroupRole.Screen when role.Of is int hvuId && picture.Group(hvuId) is GroupPicture hvu && HighValueGroups(picture).Contains(hvu)
                                           && ScreenFor(picture, d, hvu) is (GeoPoint post, ContactPicture _):
                    return new Wish(GroupRole.Screen, hvuId, post, null);
                case GroupRole.Decoy when able && d.Feints && !role.FeintSpent && side.MainEffort is int me && me != group.Id && side.PairOf(group.Id) == null
                                          && FeintPoint(picture, d, target, picture.Group(me), group) is GeoPoint feint:
                    return new Wish(GroupRole.Decoy, me, feint, null);
                case GroupRole.Reserve:
                    return new Wish(GroupRole.Reserve, null, null, null);
                default:
                    return null;
            }
        }

        // A group's strength with its pair's partner's (it leads it).
        private static double Strength(SideMemory side, BattlePicture picture, GroupPicture group) =>
            BattleOdds.Strength(group) + side.Pairs.Where(p => p.Lead == group.Id).Select(p => picture.Group(p.Follower)).Where(g => g != null).Sum(BattleOdds.Strength);

        // A screen's post for a high-value group and the threat it screens it from: the nearest target within ScreenThreatNm, the post
        // ScreenNm out toward it (half its distance at most) from where the group will be in ScreenLeadMinutes, on deep water (pulled in
        // to three quarters and half of that). Null: no threat, or no deep post.
        private static (GeoPoint Post, ContactPicture Threat)? ScreenFor(BattlePicture picture, Doctrine d, GroupPicture hvu)
        {
            ContactPicture threat = BattleOdds.Targets(picture, d).Where(c => GeoPoint.DistanceNm(hvu.Position, c.Position) <= ScreenThreatNm + 1e-9)
                .OrderBy(c => GeoPoint.DistanceNm(hvu.Position, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            if (threat == null || d.ScreenNm <= 0)
                return null;
            UnitPicture leader = hvu.Leader;
            GeoPoint at = leader.SpeedKn > 0.5 ? GeoPoint.Offset(hvu.Position, leader.CourseDeg, leader.SpeedKn * ScreenLeadMinutes / 60) : hvu.Position;
            double off = GeoPoint.DistanceNm(at, threat.Position);
            if (off < 0.5)
                return null;
            double bearing = GeoPoint.BearingDeg(at, threat.Position), nm = Math.Min(d.ScreenNm, 0.5 * off);
            foreach (double share in new[] { 1, 0.75, 0.5 })
            {
                GeoPoint post = GeoPoint.Offset(at, bearing, nm * share);
                if (Room(picture, post))
                    return (post, threat);
            }
            return null;
        }

        private static string ScreenWhy(Doctrine d, GroupPicture hvu, ContactPicture threat) =>
            $"between {hvu.Name} and {Name(threat)}{(d.ScreensFirst ? " (its doctrine screens first)" : "")}";

        // A decoy's feint point: FeintNm from the target (outside its reach and the margin at least), FeintOffsetDeg off the main effort's
        // bearing from it, on the decoy's side of that axis (the other side when that has no deep water), on deep water. Null: none.
        public static GeoPoint? FeintPoint(BattlePicture picture, Doctrine d, ContactPicture target, GroupPicture main, GroupPicture decoy)
        {
            if (main?.Leader == null)
                return null;
            double axis = GeoPoint.DistanceNm(target.Position, main.Position) < 0.1 ? 0 : GeoPoint.BearingDeg(target.Position, main.Position);
            double own = GeoPoint.DistanceNm(target.Position, decoy.Position) < 0.1 ? axis : GeoPoint.BearingDeg(target.Position, decoy.Position);
            double side = ((own - axis) % 360 + 540) % 360 - 180 >= 0 ? 1 : -1;
            double reach = BattleOdds.Cluster(picture, d, target).Select(c => BattleOdds.Reach(c, picture)).DefaultIfEmpty(0).Max();
            double nm = Math.Max(d.FeintNm, reach + d.StandOffMarginNm);
            foreach (double sign in new[] { side, -side })
                foreach (double step in new[] { 0.0, 10, 20, -10 })
                {
                    GeoPoint p = GeoPoint.Offset(target.Position, axis + sign * d.FeintOffsetDeg, nm + step);
                    if (nm + step > reach + d.StandOffMarginNm - 1e-9 && Room(picture, p))
                        return p;
                }
            return null;
        }

        // Whether two of its groups fight together in its plan: a pair; or the main effort and a group supporting it (a pair's partner by its
        // lead's role).
        public static bool Together(CommanderMemory memory, int a, int b)
        {
            SideMemory side = memory.Side;
            if (side.Pairs.Any(p => p.Lead == a && p.Follower == b || p.Lead == b && p.Follower == a))
                return true;
            int? x = Head(side, a), y = Head(side, b);
            return x != null && x == y;
        }

        // (Whether `other` is one of the main effort `groupId`'s supports (or its pair's partner) closing on the side's
        // target now (last look's posture): counted in the main effort's odds beyond SupportRoleNm, it is coming in; (within
        // twice SupportRoleNm of it only: one far behind isn't there for the fight.)
        public static bool Coming(CommanderMemory memory, Doctrine d, GroupPicture main, GroupPicture other)
        {
            SideMemory side = memory.Side;
            int groupId = main.Id;
            return side.MainEffort == groupId && other.Id != groupId && GeoPoint.DistanceNm(main.Position, other.Position) <= 2 * d.SupportRoleNm + 1e-9
                   && Together(memory, groupId, other.Id) && side.TargetKey != null
                   && memory.Groups.TryGetValue(other.Id, out GroupMemory m) && m.Posture == Posture.Close && m.TargetKey == side.TargetKey;
        }

        private static int? Head(SideMemory side, int id)
        {
            if (side.Pairs.FirstOrDefault(p => p.Follower == id) is PairMemory pair)
                id = pair.Lead;
            if (side.MainEffort == id)
                return id;
            return side.Roles.TryGetValue(id, out RoleMemory role) && role.Role == GroupRole.Support && role.Of == side.MainEffort ? side.MainEffort : null;
        }

        // The order the commander decides its groups in: its main effort first (its supports go by its decision), a pair's partner after its
        // lead (it takes its lead's), the others between.
        public static int Rank(CommanderMemory memory, int groupId) =>
            memory.Side.MainEffort == groupId ? 0 : memory.Side.Pairs.Any(p => p.Follower == groupId) ? 2 : 1;

        // The side's priority target as its picture has it now (null: none).
        public static ContactPicture Target(BattlePicture picture, CommanderMemory memory) =>
            memory.Side.TargetKey == null ? null : picture.Contacts.FirstOrDefault(c => c.Key == memory.Side.TargetKey);

        private static string Name(ContactPicture c) => c.Identified ? $"the {c.Name}" : "a surface contact (unidentified)";
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework F4) The player's named commanders, kept in the command tree
    // (CommandTree.Staff, State/CommanderStaff): the truth; the panels only show them (UI, package F4b).
    // - Every node (fleet, sector, base, task force) has one; the Theatre is the player. Drawn from the campaign's seed (so
    //   every start differs; StartOptions' GroupSeed, the campaign's own seed in an older game), one draw after another in the tree's
    //   order, so a game replays the same; an older save's drawn at load from its own seed. Their navy from the node's own: a task force's flag
    //   (Flags), a base's nation, a fleet's or sector's its fleet base's; one no navy lists takes its side's first that one does.
    // - Ranks (navy ranks everywhere): a task force Captain, a carrier group the one-star (the US Commodore of 1982-85, Rear Admiral
    //   (lower half) in 1972; the RN's Commodore), a base Captain, a sector Rear Admiral, a fleet Vice Admiral; each navy's names
    //   (Data/navies.json), the Soviet and PLA equivalents.
    // - Traits: 1 personality, sometimes 2 (TwoPersonalityChance), sometimes a flaw (FlawChance), never two that exclude each other;
    //   earned by deeds (traits.json thresholds), 2 at most; one assigned by the player at Veteran, only for a commander under him, never
    //   changed. Their effects are on decisions only (AI/CommanderTraits).
    // - Experience by points: +1 a battle won or an objective held 24 h, +1 per 10,000 t of the enemy sunk, -1 a capital ship of ours
    //   lost; sector and fleet commanders share their units' at half rate; Seasoned at 5, Veteran at 12.
    // - Relief to the reserve pool; a vacant post's three seeded candidates (Green or Seasoned, one at most from the reserve), the
    //   first taking over if the player doesn't pick within the hour (a notice with the choice); lost with their flagship (a notice; the task
    //   force carries on meanwhile, its automation as it was); a merge sends the merged group's commander to the reserve (the receiving one
    //   stays); a split's (any new group's) commander from the reserve, else drawn. Relief suggested (F-15) after 3 defeats in 48 h or a capital
    //   ship lost.
    internal static class Commanders
    {
        public const double SeasonedAt = 5, VeteranAt = 12, TonnesPerPoint = 10000, ShareAbove = 0.5, ObjectiveHours = 24, ReplaceHours = 1;
        public const double TwoPersonalityChance = 0.3, FlawChance = 0.35, SeasonedCandidateChance = 0.5;
        public const int CandidateCount = 3, MaxEarned = 2, MaxPersonality = 2, MaxFlaws = 1, DefeatsForRelief = 3, FromReserve = 1;
        public const double DefeatsHours = 48, SuggestReliefHours = 48;
        // (The earned traits' places, traits.json: cold water north of ColdLat, inshore within Battles.CoastalNm of land, blue water beyond
        // Battles.OpenSeaNm.)
        public const double ColdLat = 55;
        // (Seasoned commanders start or are offered with SeasonedAt plus up to SeasonedSpread points.)
        public const int SeasonedSpread = 4;
        // ((F4a) Whether drawn commanders get traits: always in the game; the tests of the rules from before F4 switch it
        // off (TestWorld.NewSim), so they see the rules as set rather than a drawn personality's take on them.)
        internal static bool DrawTraits = true;

        public static CommanderBook Book(CampaignState state) => state?.Definition?.commanders ?? CommanderBook.Builtin;

        public static CommanderStaff StaffOf(CampaignState state) => state?.Command == null ? null : state.Command.Staff ??= new CommanderStaff();

        public static int Year(CampaignState state) => state?.Definition != null && state.Definition.start != default ? state.Definition.start.Year : state?.Now.Year ?? 1985;

        // --- Seeded draws -----------------------------------------------------------------------------------------------

        // (Drawn from the campaign seed so every start differs.) The game's own seed (StartOptions' GroupSeed), else the campaign's.
        private static string SeedText(CampaignState state) =>
            state.GroupSeed != 0 ? "commanders/" + state.GroupSeed.ToString(CultureInfo.InvariantCulture) : "commanders/" + (state.Definition?.Seed ?? "");

        // A roll in [0, 1) for a key: the same key, the same roll (FNV-1a, then mixed).
        internal static double Roll(string key)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char c in key)
                    h = (h ^ c) * 16777619;
                h ^= h >> 16;
                h *= 0x7feb352d;
                h ^= h >> 15;
                h *= 0x846ca68b;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (double)0x1000000;
            }
        }

        private static int Index(string key, int count) => count <= 0 ? 0 : Math.Min(count - 1, (int)(Roll(key) * count));

        // One commander drawn (the staff's next draw: its seed is the game's and the draw's number): a navy's name not given yet, traits within
        // the traits' limits, Green or (`seasoned`) Seasoned. Added to the staff as `status`.
        internal static CommanderPerson Draw(CampaignState state, NavyDefinition navy, string rankKey, bool seasoned, CommanderStatus status) =>
            Draw(state, StaffOf(state), SeedText(state), navy, rankKey, seasoned, status);

        // ((Rework O5: enemy named commanders like the player's F4, reusing the player's lists and infrastructure) The same draw
        // into another staff from its own seed text: the AI sides' (Sim/EnemyCommanders, "enemycommanders/<seed>"), so the player's draws are
        // the same as before.)
        internal static CommanderPerson Draw(CampaignState state, CommanderStaff staff, string seedText, NavyDefinition navy, string rankKey, bool seasoned, CommanderStatus status)
        {
            CommanderBook book = Book(state);
            string key = $"{seedText}:{staff.Draws++}";
            var person = new CommanderPerson { Id = staff.NextId++, Navy = navy.id, Status = status, RankKey = rankKey, Since = state.Now, FamilyFirst = navy.familyFirst };
            var taken = new HashSet<string>(staff.People.Where(p => p.Navy == navy.id).Select(p => p.First + " " + p.Last));
            // ((F4a) Never a pair the navy's "avoid" list names (famous real people), nor one given already.)
            var avoid = new HashSet<string>(navy.avoid ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            // (Every pair given already: a name twice rather than an avoided one.)
            (string First, string Last)? allowed = null;
            for (int attempt = 0; attempt < 48; attempt++)
            {
                string first = navy.first[Index($"{key}:first:{attempt}", navy.first.Count)], last = navy.last[Index($"{key}:last:{attempt}", navy.last.Count)];
                string pair = first + " " + last;
                if (avoid.Contains(pair))
                    continue;
                allowed ??= (first, last);
                if (!taken.Contains(pair))
                {
                    allowed = (first, last);
                    break;
                }
            }
            (person.First, person.Last) = allowed ?? (navy.first[0], navy.last[0]);
            // ((F4a) The tests' switch: the rules' tests from before F4 draw commanders without traits.)
            int personalities = !DrawTraits ? 0 : Roll($"{key}:two") < TwoPersonalityChance ? MaxPersonality : 1;
            for (int i = 0; i < personalities; i++)
                if (PickTrait(book, person, CommanderBook.Personality, $"{key}:p{i}") is string trait)
                    person.Personality.Add(trait);
            if (DrawTraits && Roll($"{key}:flaw") < FlawChance && PickTrait(book, person, CommanderBook.Flaw, $"{key}:f") is string flaw)
                person.Flaws.Add(flaw);
            if (seasoned)
                person.Xp = SeasonedAt + Index($"{key}:xp", SeasonedSpread);
            staff.Add(person);
            return person;
        }

        // A trait of `kind` they don't have and that excludes none of theirs (nor is excluded by one), by weight; null when none is left.
        private static string PickTrait(CommanderBook book, CommanderPerson person, string kind, string key)
        {
            // ((Rework P8, package T6) Never an enemy-only trait (Submariner): drawn for enemy admirals apart (EnemyCommanders.Fill), so that
            // every draw here, the player's and the enemy's, is the same as before it was listed.)
            List<TraitDefinition> open = book.OfKind(kind).Where(t => !t.enemyOnly && !person.Has(t.id) && !Excluded(book, person, t)).ToList();
            double total = open.Sum(t => Math.Max(0, t.weight));
            if (open.Count == 0 || total <= 0)
                return null;
            double at = Roll(key) * total;
            foreach (TraitDefinition t in open)
            {
                at -= Math.Max(0, t.weight);
                if (at < 0)
                    return t.id;
            }
            return open[open.Count - 1].id;
        }

        public static bool Excluded(CommanderBook book, CommanderPerson person, TraitDefinition trait) =>
            person.Traits.Any(id => trait.excludes.Contains(id) || book.Trait(id)?.excludes.Contains(trait.id) == true);

        // --- Navy, rank, grade, names ----------------------------------------------------------------------------------

        // (The navy from the node's units or base nation.) See the class's comment.
        public static NavyDefinition NavyFor(CampaignState state, CommandNode node)
        {
            CommanderBook book = Book(state);
            string side = state.PlayerSideId, nation = null;
            switch (node?.Level)
            {
                case CommandLevel.TaskForce:
                    nation = state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId)?.Nation;
                    break;
                case CommandLevel.Base:
                    if (state.Base(node.BaseId) is BaseDefinition b)
                        nation = state.NationOf(side, b.nation);
                    break;
                // ((Rework M1a) A task group: its first task force's.)
                case CommandLevel.TaskGroup:
                    nation = state.Command?.Children(node).Where(n => n.Level == CommandLevel.TaskForce)
                        .Select(n => state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId)?.Nation).FirstOrDefault(n => n != null);
                    break;
                case CommandLevel.Fleet:
                case CommandLevel.Sector:
                    // ((Each fleet's navy is set explicitly in campaign.json; sectors follow their fleet unless set.) Its fleet's
                    // "navy" (a sector's own in "sectorNavies"), else its fleet base's nation's.)
                    string fleetId = node.FleetId ?? (node.Level == CommandLevel.Sector ? state.Command?.FleetOf(node)?.FleetId : null);
                    FleetDefinition fleet = state.Definition?.Fleet(fleetId);
                    string named = node.Level == CommandLevel.Sector && node.SectorId != null && fleet?.sectorNavies != null
                                   && fleet.sectorNavies.TryGetValue(node.SectorId, out string own) ? own : fleet?.navy;
                    if (book.Navy(named) is NavyDefinition set)
                        return set;
                    if (fleet?.@base is string home && state.Base(home) is BaseDefinition fleetBase)
                        nation = state.NationOf(side, fleetBase.nation);
                    break;
            }
            return book.NavyOfNation(nation)
                   ?? (state.Definition?.Side(side)?.nations ?? new List<string>()).Select(book.NavyOfNation).FirstOrDefault(n => n != null)
                   ?? book.navies[0];
        }

        // The rank key of a node's post: see the class's comment.
        public static string RankKeyOf(CampaignState state, CommandNode node)
        {
            switch (node?.Level)
            {
                case CommandLevel.Fleet:
                    return CommanderBook.ViceAdmiral;
                case CommandLevel.Sector:
                    return CommanderBook.RearAdmiral;
                // ((Rework M1a, section 5's table: "RADM (lower half): a task group") The navy's one-star.)
                case CommandLevel.TaskGroup:
                    return CommanderBook.Flag1;
                case CommandLevel.TaskForce:
                    return state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId) is TaskForce group && CarrierGroup(state, group) ? CommanderBook.Flag1 : CommanderBook.Captain;
                default:
                    return CommanderBook.Captain;
            }
        }

        // A carrier group: a ship with a carrier's role or an air wing of her own (without a catalogue, her wing).
        public static bool CarrierGroup(CampaignState state, TaskForce group)
        {
            IUnitCatalog catalog = state.Command?.Catalog;
            return group.Ships.Any(s => s.Wing != null || catalog?.Ship(s.UnitIni)?.HasRole("Carrier") == true);
        }

        public static NavyDefinition NavyOf(CampaignState state, CommanderPerson person) => Book(state).Navy(person?.Navy) ?? Book(state).navies[0];

        public static string RankName(CampaignState state, CommanderPerson person, bool shortForm = false) =>
            NavyOf(state, person).Rank(person.RankKey ?? CommanderBook.Captain, Year(state), shortForm);

        // "Capt. James Harlan".
        public static string Title(CampaignState state, CommanderPerson person) => person == null ? null : $"{RankName(state, person, true)} {person.Name}";

        // (Sitreps and While-you-were-away lines use names.) Who commands a node: their title, else the post's own name
        // (the Theatre, a vacant post).
        public static string Who(CampaignState state, CommandNode node) => Title(state, PersonOf(state, node)) ?? node?.Commander;

        // ((F4a) Its commander's title, else `fallback` ("commander"): for a line that names the post already, so a
        // vacant post's doesn't read "DESRON 15 (DESRON 15)".)
        public static string TitleOr(CampaignState state, CommandNode node, string fallback = "commander") => Title(state, PersonOf(state, node)) ?? fallback;

        // Green / Seasoned / Veteran.
        public static string Grade(double xp) => xp >= VeteranAt ? "Veteran" : xp >= SeasonedAt ? "Seasoned" : "Green";

        // ((1.0.1 package 5: the AI launched from a player's base even in the short window of it being vacant) A post nobody holds
        // now: its commander lost or relieved and the replacement not yet picked (ReplaceHours). Never the Theatre nor the player's own post,
        // and only once the staff is drawn (a tree never synced, an older save before its load's draw: none vacant). The player's side's tree
        // only: the enemy's posts are EnemyCommanders'.
        public static bool Vacant(CampaignState state, CommandNode node) =>
            node != null && node.Level != CommandLevel.Theatre && node.Id != state.Command?.PlayerNodeId && StaffOf(state)?.Drawn == true && PersonOf(state, node) == null;

        public static CommanderPerson PersonOf(CampaignState state, CommandNode node) =>
            node == null || node.PersonId == 0 ? null : StaffOf(state)?.Person(node.PersonId) is CommanderPerson p && p.Status == CommanderStatus.Active ? p : null;

        public static CommandNode NodeOf(CampaignState state, CommanderPerson person) =>
            person == null || person.Status != CommanderStatus.Active ? null : state.Command?.Node(person.NodeId);

        // A task force's flagship (the group's largest or command ship): the largest by displacement, the first of the largest; the
        // first ship without a catalogue (Flags: "its first ship's (its flagship's)"). ((Rework G6) A ship lent for one order, Hull.LoanedFor, only
        // when the group has nothing else.)
        public static Hull Flagship(IUnitCatalog catalog, TaskForce group)
        {
            if (group == null || group.Ships.Count == 0)
                return null;
            if (catalog == null)
                return group.Ships[0];
            Hull best = group.Ships[0];
            double most = catalog.Ship(best.UnitIni)?.DisplacementT ?? 0;
            foreach (Hull hull in group.Ships.Skip(1))
            {
                double t = catalog.Ship(hull.UnitIni)?.DisplacementT ?? 0;
                if (best.LoanedFor != 0 && hull.LoanedFor == 0 || t > most && (hull.LoanedFor == 0 || best.LoanedFor != 0))
                {
                    best = hull;
                    most = t;
                }
            }
            return best;
        }

        // --- Each step --------------------------------------------------------------------------------------------------

        // (CommandTree.Sync: at load, after a change made elsewhere (a post given, a Career step, a replan), and from the AI's turn only when the
        // tree, the side's groups, bases or commanders have changed or every CommandTree.FullSyncMinutes as a backstop (SyncIfChanged, audit
        // M05); the other steps run Tick, its parts that go by the clock) See the class's comment: flagships kept, commanders of nodes gone to the reserve, posts left
        // waiting past the hour filled with their first candidate, empty posts filled (the first time, a new game's or an older save's, all
        // drawn; after, a new task force from the reserve first), posts and ranks followed, objectives held counted.
        public static void Sync(CampaignState state)
        {
            CommandTree tree = state.Command;
            CommanderStaff staff = StaffOf(state);
            if (tree == null || staff == null || state.PlayerSideId == null || tree.Root == null)
                return;
            bool initial = !staff.Drawn;
            Dictionary<int, CommandNode> nodes = tree.Nodes.ToDictionary(n => n.Id);
            var groups = state.TaskForces.Where(t => t.SideId == state.PlayerSideId).ToDictionary(t => t.Id);
            foreach (CommandNode node in tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce))
                if (groups.TryGetValue(node.MoverId, out TaskForce group) && group.Ships.All(h => h.Id != node.FlagshipHullId))
                    node.FlagshipHullId = Flagship(tree.Catalog, group)?.Id ?? 0;
            // (A node whose person isn't at its post any more (lost, relieved by an older version): vacant.)
            foreach (CommandNode node in tree.Nodes)
                if (node.PersonId != 0 && !(staff.Person(node.PersonId) is CommanderPerson held && held.Status == CommanderStatus.Active && held.NodeId == node.Id))
                    node.PersonId = 0;
            // ((Rework M1a) The player's post in Career is his own: its commander hands it over and goes to the reserve; none drawn
            // for it (below).)
            if (tree.PlayerNode is CommandNode own && own.Level != CommandLevel.Theatre && PersonOf(state, own) is CommanderPerson handing)
            {
                own.PersonId = 0;
                ToReserve(state, handing, $"{Title(state, handing)} hands {own.Commander} over to you and joins the reserve pool.", own.MoverId);
            }
            // (In a merge the receiving group's commander stays, the other goes to the reserve.) A post gone (its group merged away or
            // disbanded): its commander to the reserve.
            foreach (CommanderPerson person in staff.People.Where(p => p.Status == CommanderStatus.Active).ToList())
                if (!nodes.TryGetValue(person.NodeId, out CommandNode post) || post.PersonId != person.Id)
                    ToReserve(state, person, $"{Title(state, person)} is in the reserve pool: {person.Post ?? "their command"} is no more.", 0);
            Replacements(state, tree, staff, nodes);
            foreach (CommandNode node in tree.Nodes.Where(n => n.Level != CommandLevel.Theatre && n.Id != tree.PlayerNodeId).OrderBy(n => n.Id))
                if (node.PersonId == 0 && staff.ReplacementFor(node.Id) == null)
                    Fill(state, node, initial);
            staff.Drawn = true;
            foreach (CommandNode node in tree.Nodes)
                if (PersonOf(state, node) is CommanderPerson p)
                {
                    p.Post = node.Commander;
                    p.RankKey = RankKeyOf(state, node);
                    // ((Rework F5) The post held now in their career, renamed with it; an older save's opened from Since.)
                    if (!(p.Career.LastOrDefault() is CommanderPost held && held.Open))
                        p.Career.Add(held = new CommanderPost { From = p.Since });
                    held.Post = p.Post;
                    held.RankKey = p.RankKey;
                }
            Objectives(state, tree, groups);
        }

        // (A post's choice: dropped with its post; past the hour, the first candidate.)
        // ((Rework M1a) The player's post's too.)
        // ((Audit M05) `nodes`: Sync's, by id; null from Tick, which looks the posts up in the tree's own index (CommandTree.Node)
        // and copies the list only once one of them is to be closed or is past the hour.)
        private static void Replacements(CampaignState state, CommandTree tree, CommanderStaff staff, Dictionary<int, CommandNode> nodes)
        {
            if (staff.Replacements.Count == 0)
                return;
            bool due = nodes != null;
            for (int i = 0; i < staff.Replacements.Count && !due; i++)
            {
                Replacement waiting = staff.Replacements[i];
                due = !(tree.Node(waiting.NodeId) is CommandNode at) || at.PersonId != 0 || waiting.Candidates.Count == 0 || at.Id == tree.PlayerNodeId
                      || (state.Now - waiting.Opened).TotalHours >= ReplaceHours;
            }
            if (!due)
                return;
            foreach (Replacement open in staff.Replacements.ToList())
            {
                CommandNode post = nodes != null ? (nodes.TryGetValue(open.NodeId, out CommandNode found) ? found : null) : tree.Node(open.NodeId);
                if (post == null || post.PersonId != 0 || open.Candidates.Count == 0 || post.Id == tree.PlayerNodeId)
                    Close(staff, open, null);
                // ((F4a) A candidate no longer free (posted elsewhere meanwhile): the next one; none left, the player told,
                // the choice closed and the post filled below as any vacant one (told then too).)
                else if ((state.Now - open.Opened).TotalHours >= ReplaceHours && open.Candidates.ToList().All(id => Pick(state, post, id, auto: true) != null))
                {
                    Close(staff, open, null);
                    Record(state, $"None of the candidates for {post.Commander} is free any more: a new commander is appointed.", post.MoverId);
                    Fill(state, post, initial: false, tell: true);
                }
            }
        }

        // ((Audit M05) A step whose tree and staff are as at the last Sync: CommandTree.SyncIfChanged) Only what Sync does by the
        // clock: a post's choice past the hour, the objectives held. The rest of Sync would change nothing.
        public static void Tick(CampaignState state)
        {
            CommandTree tree = state.Command;
            CommanderStaff staff = StaffOf(state);
            if (tree == null || staff == null || state.PlayerSideId == null || tree.Root == null)
                return;
            Replacements(state, tree, staff, null);
            _groups.Clear();
            foreach (TaskForce group in state.TaskForces)
                if (group.SideId == state.PlayerSideId)
                    _groups[group.Id] = group;
            Objectives(state, tree, _groups);
            _groups.Clear();
        }

        // (Tick's task forces by id, filled and emptied there: the main thread's only.)
        private static readonly Dictionary<int, TaskForce> _groups = new Dictionary<int, TaskForce>();

        // A post filled: from the reserve for a task force after the first draw (a split's new group's commander comes from the
        // reserve, else a new one is drawn; any new group alike: not settled, the conservative reading), of its navy, the most experienced,
        // not one offered for another post (never booked twice); else drawn, Green (everyone starts
        // Green).
        private static void Fill(CampaignState state, CommandNode node, bool initial, bool tell = false)
        {
            CommanderStaff staff = StaffOf(state);
            NavyDefinition navy = NavyFor(state, node);
            string rank = RankKeyOf(state, node);
            CommanderPerson person = null;
            if (!initial && node.Level == CommandLevel.TaskForce)
                person = FreeReserve(staff, navy.id, 0).FirstOrDefault();
            person ??= Draw(state, navy, rank, false, CommanderStatus.Active);
            Post(state, person, node);
            if (!initial)
                Record(state, $"{Title(state, person)} takes command of {node.Commander}.", node.MoverId, tell: tell);
        }

        // ((F4a) Those in the reserve of a navy free to take a post: not offered for one now (an open choice's), the most
        // experienced first.)
        private static IEnumerable<CommanderPerson> FreeReserve(CommanderStaff staff, string navy, int excluded)
        {
            var offered = new HashSet<int>(staff.Replacements.SelectMany(r => r.Candidates));
            return staff.Reserve.Where(p => p.Navy == navy && p.Id != excluded && !offered.Contains(p.Id)).OrderByDescending(p => p.Xp).ThenBy(p => p.Id);
        }

        private static void Post(CampaignState state, CommanderPerson person, CommandNode node)
        {
            person.Status = CommanderStatus.Active;
            person.NodeId = node.Id;
            person.Post = node.Commander;
            person.RankKey = RankKeyOf(state, node);
            person.Since = state.Now;
            node.PersonId = person.Id;
            // ((Rework F5: the career, posts held) A post opened in their career (one still open closed first).)
            EndPost(state, person, "posted elsewhere");
            person.Career.Add(new CommanderPost { Post = person.Post, RankKey = person.RankKey, From = state.Now });
            person.AssignPending = person.Assigned == null && person.Xp >= VeteranAt && Assignable(state, person).Any();
        }

        // (+1 per objective held 24 h.) A task force at sea holding a base, a lane or a convoy (its mission now: Guard a base, Cover a
        // lane, Escort): every ObjectiveHours on it, +1. (Not settled what counts as an objective: these three, the conservative reading; a
        // patrol or hunt isn't one.)
        private static void Objectives(CampaignState state, CommandTree tree, Dictionary<int, TaskForce> groups)
        {
            foreach (CommandNode node in tree.Nodes)
            {
                if (node.Level != CommandLevel.TaskForce)
                    continue;
                bool holding = groups.TryGetValue(node.MoverId, out TaskForce group) && group.AtSea
                               && group.Mission?.Kind is MissionKind.GuardBase or MissionKind.CoverLane or MissionKind.Escort;
                if (!holding)
                {
                    node.ObjectiveSince = default;
                    continue;
                }
                if (node.ObjectiveSince == default)
                    node.ObjectiveSince = state.Now;
                else if ((state.Now - node.ObjectiveSince).TotalHours >= ObjectiveHours)
                {
                    node.ObjectiveSince = state.Now;
                    Gain(state, node, 1);
                }
            }
        }

        // --- Experience, grades, traits -----------------------------------------------------------------------------------

        // A node's commander gains (or loses) `amount` points, their sector's and fleet's commanders half of it.
        public static void Gain(CampaignState state, CommandNode node, double amount)
        {
            if (node == null || amount == 0)
                return;
            Add(state, PersonOf(state, node), amount);
            if (node.Level is CommandLevel.TaskForce or CommandLevel.Base)
                for (CommandNode up = state.Command.Superior(node); up != null && up.Level != CommandLevel.Theatre; up = state.Command.Superior(up))
                    if (up.Level is CommandLevel.Sector or CommandLevel.Fleet)
                        Add(state, PersonOf(state, up), amount * ShareAbove);
        }

        // Points to one commander: a gain 25 % more for a Career officer, 25 % less for the Old guard (traits.json), never under 0; a grade
        // reached told (Veteran: a notice, and the assigned trait to pick when they are under the player).
        public static void Add(CampaignState state, CommanderPerson person, double amount)
        {
            if (person == null || amount == 0)
                return;
            if (amount > 0)
                amount *= person.Has("career_officer") ? 1.25 : person.Has("old_guard") ? 0.75 : 1;
            string before = Grade(person.Xp);
            person.Xp = Math.Max(0, person.Xp + amount);
            string after = Grade(person.Xp);
            if (after == before || person.Xp < (after == "Veteran" ? VeteranAt : SeasonedAt) || amount < 0)
                return;
            CommandNode node = NodeOf(state, person);
            if (after == "Veteran")
            {
                person.AssignPending = person.Assigned == null && UnderPlayer(state, person) && Assignable(state, person).Any();
                Record(state, $"{Title(state, person)} ({person.Post}) is a Veteran now" + (person.AssignPending ? ": pick their assigned trait in their commander block." : "."),
                    node?.MoverId ?? 0, MessageLevel.Notice, baseId: node?.BaseId);
            }
            else
                Record(state, $"{Title(state, person)} ({person.Post}) is Seasoned now.", node?.MoverId ?? 0);
        }

        // Their earned traits (2 earned at most): each whose deed has reached its threshold, in traits.json's order, until two.
        public static void CheckEarned(CampaignState state, CommanderPerson person)
        {
            if (person == null)
                return;
            foreach (TraitDefinition trait in Book(state).OfKind(CommanderBook.Earned))
            {
                if (person.Earned.Count >= MaxEarned)
                    return;
                if (person.Has(trait.id) || person.Deeds.Get(trait.deed) < trait.threshold)
                    continue;
                person.Earned.Add(trait.id);
                Record(state, $"{Title(state, person)} ({person.Post}) has earned the {trait.name} trait.", NodeOf(state, person)?.MoverId ?? 0);
                if (person.Assigned == null && person.Xp >= VeteranAt && UnderPlayer(state, person) && Assignable(state, person).Any())
                    person.AssignPending = true;
            }
        }

        // (A trait can be assigned only to a commander below the player; Career prep.) At a post under the player: in the Theatre
        // Commander game every post of his tree is; Career mode will narrow it to his own command's.
        // ((Rework M1a: a trait can be assigned only to a commander below the player) In Career, under his post only.)
        public static bool UnderPlayer(CampaignState state, CommanderPerson person) =>
            NodeOf(state, person) is CommandNode node && node.Level != CommandLevel.Theatre && Career.CommandsNode(state, node) && node.Id != state.Command?.PlayerNodeId;

        // The assignable traits open to them: those no earned trait gates, and those one of their earned traits opens.
        public static IEnumerable<TraitDefinition> Assignable(CampaignState state, CommanderPerson person) =>
            Book(state).OfKind(CommanderBook.Assignable).Where(t => t.unlockedBy.Count == 0 || t.unlockedBy.Any(person.Earned.Contains));

        // (The assigned trait is picked at Veteran, once, and can't be changed.) The player picks it: null, or why not.
        public static string AssignTrait(CampaignState state, CommanderPerson person, string traitId)
        {
            if (person == null)
                return "No commander.";
            if (!UnderPlayer(state, person))
                return "Only a commander at a post under you can be given a trait.";
            if (person.Assigned != null)
                return $"{Title(state, person)} has their assigned trait already ({Book(state).Trait(person.Assigned)?.name}): it can't be changed.";
            if (person.Xp < VeteranAt)
                return "Only a Veteran can be given a trait.";
            if (!(Assignable(state, person).FirstOrDefault(t => t.id == traitId) is TraitDefinition trait))
                return "That trait isn't open to them.";
            person.Assigned = trait.id;
            person.AssignPending = false;
            Record(state, $"{Title(state, person)} ({person.Post}) is assigned the {trait.name} trait.", NodeOf(state, person)?.MoverId ?? 0, tell: false);
            return null;
        }

        // --- Relief, replacement, losses ----------------------------------------------------------------------------------

        // (A commander can be relieved of command; relieved commanders go to a reserve pool.) The player relieves a node's
        // commander: to the reserve, the post's three candidates offered. Null, or why not.
        public static string Relieve(CampaignState state, CommandNode node)
        {
            // ((Rework M1a) In Career below the theatre it is its commanders', not his.)
            if (node == null || node.Level == CommandLevel.Theatre)
                return Career.CommandsNode(state, node ?? state.Command?.Root) ? "The theatre is yours." : "The theatre is outside your command.";
            // ((Rework M1a: no orders outside the command) In Career, only a commander under the player's post.)
            if (!Career.CommandsNode(state, node))
                return $"{node.Commander} is outside your command.";
            if (!(PersonOf(state, node) is CommanderPerson person))
                return StaffOf(state)?.ReplacementFor(node.Id) != null ? "Its new commander is still to be picked." : "No commander to relieve.";
            string who = Title(state, person);
            ToReserve(state, person, null, node.MoverId, "relieved");
            node.PersonId = 0;
            OpenReplacement(state, node, $"{who} relieved", excluded: person.Id);
            return null;
        }

        private static void ToReserve(CampaignState state, CommanderPerson person, string text, int moverId, string ended = "the command was no more")
        {
            EndPost(state, person, ended);
            person.Status = CommanderStatus.Reserve;
            person.NodeId = 0;
            person.AssignPending = false;
            if (text != null)
                Record(state, text, moverId, tell: false);
        }

        // ((Rework F5) Their post held now closed in their career, with how it ended.)
        private static void EndPost(CampaignState state, CommanderPerson person, string ended)
        {
            if (person.Career.LastOrDefault() is CommanderPost held && held.Open)
            {
                held.To = state.Now;
                held.Ended = ended;
            }
        }

        // (Commanders can be lost with their flagship: a notice; the task force carries on under its sector until the replacement.)
        // ((F4a) `groupGone`: the whole group sunk (taken off before the battle's listeners run): lost with it, told so, no
        // post left to fill (its node goes at the next step).)
        public static void Lose(CampaignState state, CommandNode node, string ship, bool groupGone = false, GeoPoint? lastAt = null)
        {
            if (!(PersonOf(state, node) is CommanderPerson person))
                return;
            string who = Title(state, person);
            EndPost(state, person, $"lost with {(groupGone ? node.Commander : ship)}");
            person.Status = CommanderStatus.Lost;
            person.NodeId = 0;
            person.AssignPending = false;
            node.PersonId = 0;
            if (groupGone)
            {
                // ((F4a) Shown where the group was last.)
                Record(state, $"{who} was lost with {node.Commander}.", 0, MessageLevel.Alert, kind: MessageKind.Battle, at: lastAt);
                return;
            }
            Record(state, $"{who} ({node.Commander}) was lost with {ship}. The task force carries on meanwhile.", node.MoverId, MessageLevel.Alert, kind: MessageKind.Battle);
            OpenReplacement(state, node, $"{who} lost with {ship}");
        }

        // A vacant post's choice: one from the reserve at most (of its navy, the most experienced, not `excluded`), the rest drawn
        // (Green or Seasoned, by the seed), three in all; the player told (a notice that stops the fast-forward: the Needs orders switch), the
        // first taking over after ReplaceHours.
        public static Replacement OpenReplacement(CampaignState state, CommandNode node, string why, int excluded = 0)
        {
            CommanderStaff staff = StaffOf(state);
            NavyDefinition navy = NavyFor(state, node);
            string rank = RankKeyOf(state, node);
            var open = new Replacement { NodeId = node.Id, Opened = state.Now, Why = why };
            // ((F4a) Not one offered for another post already.)
            foreach (CommanderPerson reserve in FreeReserve(staff, navy.id, excluded).Take(FromReserve))
                open.Candidates.Add(reserve.Id);
            while (open.Candidates.Count < CandidateCount)
            {
                int draw = staff.Draws;
                bool seasoned = Roll($"{SeedText(state)}:candidate:{draw}") < SeasonedCandidateChance;
                open.Candidates.Add(Draw(state, navy, rank, seasoned, CommanderStatus.Candidate).Id);
            }
            staff.Replacements.Add(open);
            CommanderPerson first = staff.Person(open.Candidates[0]);
            // ((Rework M1a: everything outside the player's node is run by AI commanders) In Career, a post outside the player's
            // command is filled by its superiors at once (the first candidate), a routine line: not his to pick.)
            if (Career.On(state) && state.Command?.Inside(node) == false && Pick(state, node, first.Id) == null)
                return open;
            // ((F4b) A fleet's or sector's post has no commander block of its own: picked under Posts to fill.)
            string where = node.Level is CommandLevel.Fleet or CommandLevel.Sector ? "under Posts to fill in the Admiralty's Commanders tab" : "in its commander block";
            Record(state, $"{node.Commander} needs a new commander ({why}): pick one of three {where} within the hour, else {Title(state, first)} takes over.",
                node.MoverId, MessageLevel.Notice, stop: FastForwardStop.CommanderNeedsOrders, at: PlaceOf(state, node), baseId: node.BaseId);
            return open;
        }

        // The player's pick (or the first candidate's after the hour): at the post, the other drawn candidates gone (those from the reserve stay
        // there). Null, or why not.
        public static string Pick(CampaignState state, CommandNode node, int personId, bool auto = false)
        {
            CommanderStaff staff = StaffOf(state);
            Replacement open = node == null ? null : staff?.ReplacementFor(node.Id);
            if (open == null)
                return "No post to fill.";
            if (!open.Candidates.Contains(personId) || !(staff.Person(personId) is CommanderPerson person))
                return "Not one of its candidates.";
            // ((F4a) Never one at a post already, nor one lost meanwhile.)
            if (person.Status is CommanderStatus.Active or CommanderStatus.Lost)
                return $"{Title(state, person)} is no longer free.";
            Close(staff, open, person);
            Post(state, person, node);
            Record(state, auto ? $"{Title(state, person)} takes command of {node.Commander} (no other pick within the hour)." : $"{Title(state, person)} takes command of {node.Commander}.",
                node.MoverId);
            return null;
        }

        private static void Close(CommanderStaff staff, Replacement open, CommanderPerson kept)
        {
            staff.Replacements.Remove(open);
            foreach (int id in open.Candidates)
                if (staff.Person(id) is CommanderPerson candidate && candidate != kept && candidate.Status == CommanderStatus.Candidate)
                    staff.Remove(candidate);
        }

        // --- What they did --------------------------------------------------------------------------------------------------

        // ((Rework F4) A battle or an air strike applied (Battles.Fought): each node of ours in it (its task forces; its flights' bases or
        // carriers' task forces) credited: battles fought, won, lost, the enemy's tonnage sunk shared among them, their deeds, experience; then
        // our losses (-1 a capital ship), flagships lost (their commanders with them), relief suggested. `coastNm`: how far a place is from land
        // (the earned traits' places); null: unknown.)
        public static void AfterBattle(CampaignState state, IUnitCatalog catalog, BattlePlan plan, ICollection<string> destroyed, Func<GeoPoint, double> coastNm = null)
        {
            CommandTree tree = state.Command;
            string player = state.PlayerSideId;
            if (tree == null || plan == null || destroyed == null || player == null)
                return;
            var ours = new List<CommandNode>();
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId == player))
                if ((unit.TaskForce != null ? tree.NodeOf(unit.TaskForce.Id) : unit.Flight != null ? FlightNode(state, unit.Flight) : null) is CommandNode node && !ours.Contains(node))
                    ours.Add(node);
            List<BattleUnit> lost = plan.Units.Where(u => destroyed.Contains(u.Tag)).ToList();
            bool Ship(BattleUnit u) => u.Hull != null && u.Kind != BattleUnitKind.Aircraft && u.Kind != BattleUnitKind.Land && u.Kind != BattleUnitKind.Field;
            double Tonnes(BattleUnit u) => catalog?.Ship(u.UnitIni)?.DisplacementT ?? 0;
            double sunk = lost.Where(u => u.SideId != player && Ship(u)).Sum(Tonnes);
            int subs = lost.Count(u => u.SideId != player && u.Kind == BattleUnitKind.Submarine);
            int aircraft = lost.Count(u => u.SideId != player && u.Kind == BattleUnitKind.Aircraft);
            double ourT = plan.Units.Where(u => u.SideId == player && Ship(u)).Sum(Tonnes), theirT = plan.Units.Where(u => u.SideId != player && Ship(u)).Sum(Tonnes);
            BattleReport report = plan.Engagement == null ? null : state.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id);
            bool strike = report?.IsStrike == true, won = report?.Outcome == "Victory", beaten = report?.Outcome == "Defeat";
            GeoPoint where = plan.Engagement?.Point ?? default;
            double coast = coastNm != null && plan.Engagement != null ? coastNm(where) : double.NaN;
            bool screenLost = lost.Any(u => u.SideId == player && Ship(u) && (u.TaskForce?.Convoy != null || u.Hull?.Wing != null || catalog?.Ship(u.UnitIni)?.HasRole("Carrier") == true));
            double share = ours.Count == 0 ? 0 : sunk / ours.Count;
            foreach (CommandNode node in ours)
            {
                if (!(PersonOf(state, node) is CommanderPerson person))
                    continue;
                TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId)
                                  ?? plan.Units.FirstOrDefault(u => u.TaskForce != null && u.TaskForce.Id == node.MoverId)?.TaskForce;
                if (!strike && report != null)
                {
                    person.Battles++;
                    if (won)
                        person.Won++;
                    if (beaten)
                    {
                        person.Lost++;
                        person.Defeats.Add(state.Now);
                    }
                }
                double before = person.TonnageSunk;
                person.TonnageSunk += share;
                if (won && !strike)
                    Gain(state, node, 1);
                int points = (int)Math.Floor(person.TonnageSunk / TonnesPerPoint) - (int)Math.Floor(before / TonnesPerPoint);
                if (points > 0)
                    Gain(state, node, points);
                CommanderDeeds deeds = person.Deeds;
                if (group != null && group.Ships.Count > 0 && group.Ships.All(s => catalog?.IsSubmarine(s.UnitIni) == true))
                    deeds.SubTonnage += share;
                deeds.SubsSunk += subs;
                deeds.ShotDown += aircraft;
                if (won && !strike && theirT > ourT)
                    deeds.ToughWins++;
                if (!strike && plan.Engagement != null)
                {
                    if (where.Lat > ColdLat)
                        deeds.ColdBattles++;
                    if (!double.IsNaN(coast) && coast <= Battles.CoastalNm)
                        deeds.InshoreBattles++;
                    if (!double.IsNaN(coast) && coast >= Battles.OpenSeaNm)
                        deeds.BlueWaterBattles++;
                    bool screening = group != null && (CarrierGroup(state, group) || group.Mission?.Kind is MissionKind.Escort or MissionKind.CoverLane);
                    if (screening && !screenLost)
                        deeds.Screened++;
                }
                CheckEarned(state, person);
                // (traits.json "media_personality") A battle won by its group with a capital ship in it.
                if (won && !strike && person.Has("media_personality") && group != null && group.Ships.Any(s => Capital(catalog, s)))
                    WarWill.Press(state, player, 1, $"{Title(state, person)} in the press after the battle {report?.Where}");
            }
            // Our ships lost: -1 a capital ship to their group's commander (and half above); flagships lost, their commanders with them.
            foreach (BattleUnit unit in lost.Where(u => u.SideId == player && Ship(u) && u.TaskForce != null))
            {
                CommandNode node = tree.NodeOf(unit.TaskForce.Id);
                if (!(PersonOf(state, node) is CommanderPerson person))
                    continue;
                person.ShipsLost++;
                if (Capital(catalog, unit.Hull))
                {
                    person.CapitalsLost++;
                    Gain(state, node, -1);
                    SuggestRelief(state, node, person, $"{unit.Hull.Name} lost");
                }
            }
            foreach (BattleUnit unit in lost.Where(u => u.SideId == player && Ship(u) && u.TaskForce != null))
                if (tree.NodeOf(unit.TaskForce.Id) is CommandNode node && node.FlagshipHullId == unit.Hull.Id)
                    Lose(state, node, unit.Hull.Name, groupGone: !state.TaskForces.Contains(unit.TaskForce), lastAt: unit.TaskForce.Position);
            foreach (CommandNode node in ours)
                if (PersonOf(state, node) is CommanderPerson person)
                {
                    person.Defeats.RemoveAll(d => (state.Now - d).TotalHours > DefeatsHours);
                    if (person.Defeats.Count >= DefeatsForRelief)
                        SuggestRelief(state, node, person, $"{person.Defeats.Count} defeats in {DefeatsHours:0} h");
                }
        }

        // A capital ship (the AI's own measure: Commander.CapitalTonnes, or a carrier).
        public static bool Capital(IUnitCatalog catalog, Hull hull) =>
            hull != null && catalog?.Ship(hull.UnitIni) is ShipSpec spec && (spec.DisplacementT >= AI.Commander.CapitalTonnes || spec.HasRole("Carrier"));

        // (F-15) A notice suggesting relief, once a SuggestReliefHours a commander.
        private static void SuggestRelief(CampaignState state, CommandNode node, CommanderPerson person, string why)
        {
            if (person.SuggestedAt != default && (state.Now - person.SuggestedAt).TotalHours < SuggestReliefHours)
                return;
            // ((Rework M1a) In Career, never for a commander outside the player's post: not his to relieve.)
            if (!Career.CommandsNode(state, node))
                return;
            person.SuggestedAt = state.Now;
            Record(state, $"Consider relieving {Title(state, person)} of {node.Commander} ({why}): Relieve, in their commander block.", node.MoverId, MessageLevel.Notice);
        }

        // The node whose commander flew a flight: a carrier's task force, else its squadron's base.
        public static CommandNode FlightNode(CampaignState state, Flight flight)
        {
            CommandTree tree = state.Command;
            if (flight == null || tree == null)
                return null;
            if (flight.CarrierHullId != 0)
                return state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.Id == flight.CarrierHullId)) is TaskForce group ? tree.NodeOf(group.Id) : null;
            return state.Squadron(flight.SquadronId) is Squadron squadron ? tree.NodeOfBase(squadron.BaseId) : null;
        }

        // ((traits.json "spotter": "10 enemy groups first found by its units") An enemy group first found by one of ours (Intel/Detection): a task
        // force of ours, or a flight (its base's or carrier's commander).
        public static void FirstDetection(CampaignState state, int sensorMoverId)
        {
            CommandTree tree = state.Command;
            if (tree == null || sensorMoverId == 0)
                return;
            CommandNode node = tree.NodeOf(sensorMoverId) ?? FlightNode(state, state.Flights.FirstOrDefault(f => f.Id == sensorMoverId));
            if (PersonOf(state, node) is CommanderPerson person)
            {
                person.Deeds.FirstDetections++;
                CheckEarned(state, person);
            }
        }

        // ((traits.json "air_controller") An air strike its commander flew (AI/BaseCommand).
        public static void StrikeFlown(CampaignState state, CommandNode node)
        {
            if (PersonOf(state, node) is CommanderPerson person)
            {
                person.Deeds.Strikes++;
                CheckEarned(state, person);
            }
        }

        // ((traits.json "blockade_runner": "3 clean break-offs from a stronger enemy") A chase broken off as outmatched, or the range opened from
        // a stronger enemy, no ship of the group lost in it (AI/PlayerCommand).
        public static void BrokeOff(CampaignState state, CommandNode node)
        {
            if (PersonOf(state, node) is CommanderPerson person)
            {
                person.Deeds.BreakOffs++;
                CheckEarned(state, person);
            }
        }

        // --- The record ------------------------------------------------------------------------------------------------------

        // An event kept for the "While you were away" report and the roster (the last CommanderStaff.EventsKept), and told (`tell`) as a line
        // of the feed at `level`; `stop`: the fast-forward stop it makes.
        private static void Record(CampaignState state, string text, int moverId, MessageLevel level = MessageLevel.Routine, bool tell = true,
                                   FastForwardStop stop = FastForwardStop.None, MessageKind kind = MessageKind.Fleet, GeoPoint? at = null, string baseId = null)
        {
            CommanderStaff staff = StaffOf(state);
            staff.Events.Add(new CommanderEvent { When = state.Now, Text = text, MoverId = moverId });
            if (staff.Events.Count > CommanderStaff.EventsKept)
                staff.Events.RemoveRange(0, staff.Events.Count - CommanderStaff.EventsKept);
            if (!tell)
                return;
            at ??= state.TaskForces.FirstOrDefault(t => t.Id == moverId)?.Position;
            SideMessage message = state.Tell(state.PlayerSideId, text, kind, level, at, moverId);
            if (stop != FastForwardStop.None)
                message.Stops(stop);
            // ((Rework F4b) A base's post: its Show opens the base's Command tab, where its commander block is (UI/CampaignUI.ShowMessage).)
            message.BaseId = baseId;
        }

        // ((Rework F4b) Where a post is on the map, for its notices: its group, its base, else none.)
        private static GeoPoint? PlaceOf(CampaignState state, CommandNode node) =>
            state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId)?.Position ?? (state.Base(node.BaseId) is BaseDefinition b ? state.Position(b) : (GeoPoint?)null);

        // --- (Rework F5: an F7 test-menu group for commanders) The test menu's Commanders group (UI/Cheats), here to be tested. ---

        // "Sink the selected group's flagship": she goes down (off the group; the group with her, when she was its last ship), her commander
        // lost with her as after a battle (Lose: a notice, the post's three candidates). What was done, for the menu. ((F5b) A test
        // shortcut: the hull is simply taken off, skipping a battle's loss path (AfterBattle's record and experience, the war will's capital
        // ship sunk, the campaign logs); only the commander's side of a loss is what it tests.)
        public static string TestSinkFlagship(CampaignState state, TaskForce group)
        {
            CommandNode node = group == null ? null : state.Command?.NodeOf(group.Id);
            if (node == null)
                return "Select one of our task forces on the map first.";
            Hull flagship = group.Ships.FirstOrDefault(h => h.Id == node.FlagshipHullId) ?? Flagship(state.Command.Catalog, group);
            if (flagship == null)
                return $"{group.Name} has no ship.";
            group.Ships.Remove(flagship);
            bool gone = group.Ships.Count == 0;
            if (gone)
                state.TaskForces.Remove(group);
            Lose(state, node, flagship.Name, groupGone: gone, lastAt: group.Position);
            return $"{flagship.Name} sunk" + (gone ? $": {group.Name} is no more." : $"; {group.Name}'s post is open.");
        }

        // "Fill the reserve with 3": three drawn (Green or Seasoned, by the seed) into the reserve pool, of the side's first navy with a post.
        public static string TestFillReserve(CampaignState state, int count = 3)
        {
            CommandNode post = state.Command?.Nodes.FirstOrDefault(n => n.Level != CommandLevel.Theatre);
            if (post == null || StaffOf(state) == null)
                return "No command tree.";
            NavyDefinition navy = NavyFor(state, post);
            var drawn = new List<string>();
            for (int i = 0; i < count; i++)
            {
                bool seasoned = Roll($"{SeedText(state)}:reserve:{StaffOf(state).Draws}") < SeasonedCandidateChance;
                CommanderPerson person = Draw(state, navy, CommanderBook.Captain, seasoned, CommanderStatus.Reserve);
                drawn.Add(Title(state, person));
            }
            return $"In the reserve pool now: {string.Join(", ", drawn)}.";
        }

        // ((While-you-were-away lines use names.) The events between two times, oldest first.)
        public static List<string> EventsBetween(CampaignState state, DateTime from, DateTime to) =>
            StaffOf(state)?.Events.Where(e => e.When >= from && e.When <= to).Select(e => $"{TimeText.At(e.When)}: {e.Text}").ToList() ?? new List<string>();
    }
}

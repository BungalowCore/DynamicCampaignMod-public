using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework O5: enemy named commanders like the player's F4: the enemy side's fleets, sectors and big task forces get named
    // commanders (national name lists, traits from traits.json), no effect on the AI until P; a capture removes and replaces one) The AI sides'
    // commanders, kept in State/EnemyCommand (saved), drawn with the player's own machinery (Commanders.Draw into the enemy's staff from its own
    // seed text, "enemycommanders/<seed>", so the player's draws are unchanged), the same lists (Data/navies.json, traits.json):
    // - POSTS: every fleet of an AI side in campaign.json (Vice Admiral, the fleet's navy), every sector that fleet holds (Rear Admiral, the
    //   sector's navy, else its fleet's), and every BIG task force of the side at sea or in port (BigShips or more ships, a carrier group or one
    //   holding a capital ship: Commanders.CarrierGroup, Commanders.Capital; not a convoy). A task force's post is kept while the group exists
    //   (one that lost ships below BigShips keeps its commander); a group gone (merged, disbanded, sunk) sends its commander to the reserve,
    //   unless lost with it. Its navy: its flag's (TaskForce.Nation), else its side's first nation's with a navy, else the book's first. Its rank:
    //   the navy's one-star for a carrier group, Captain otherwise (as Commanders.RankKeyOf). Its flagship: Commanders.Flagship, kept while aboard.
    // - DRAWS: all posts at once the first time (a new game's or an older save's, Green, as the player's "everyone starts Green"); a post left
    //   vacant by a loss or a capture filled after Commanders.ReplaceHours (the player's hour: the enemy's staff picks without the player), a new
    //   post at once ((Rework P) a group the game master's cast adds has its commander from the first minute: Aboard); for a task
    //   force, from the reserve (FromReserve, known faces come back: of its navy and kind of command, rested RestDays, one the player
    //   has met first, then the most experienced), else a new draw, Seasoned at Commanders.SeasonedCandidateChance (the player's candidates'
    //   odds). A rank never goes down (Higher).
    // - LOSSES (AfterBattle, after each battle applied): a post's flagship destroyed loses her commander with her (Status Lost; the post vacant);
    //   a capture by the player's side (Rescues) makes him Captured and vacates his post (Capture). And the battle's evidence for both sides'
    //   dossiers (IntelReports.BattleEvidence).
    // - COST: Sync once a game hour (and at load, after a battle), plain loops over the task forces; nothing per frame.
    // ((Rework P8, package T) The game master reads one thing of it: a man's style from his traits (AI/EnemyStyle), which shapes its choices,
    // never its strength or chances; AI/CommanderTraits' effects stay the player's commanders' only.)
    internal static class EnemyCommanders
    {
        public const int BigShips = 4;
        public const double SyncHours = 1;

        public static EnemyCommand Of(CampaignState state) => state.EnemyCommand ??= new EnemyCommand();

        // (Commanders' convention: the game's seed, else the campaign's own.)
        internal static string SeedText(CampaignState state) =>
            "enemycommanders/" + (state.GroupSeed != 0 ? state.GroupSeed.ToString(CultureInfo.InvariantCulture) : state.Definition?.Seed ?? "");

        // A big task force (see the class's comment).
        public static bool Big(CampaignState state, IUnitCatalog catalog, TaskForce group)
        {
            if (group == null || group.Convoy != null || group.Ships.Count == 0)
                return false;
            if (group.Ships.Count >= BigShips)
                return true;
            foreach (Hull hull in group.Ships)
                if (hull.Wing != null || catalog != null && (Commanders.Capital(catalog, hull) || catalog.Ship(hull.UnitIni)?.HasRole("Carrier") == true))
                    return true;
            return false;
        }

        // The person at a post, while active there.
        public static CommanderPerson PersonOf(CampaignState state, EnemyPost post) =>
            post == null || post.PersonId == 0 ? null : Of(state).Staff.Person(post.PersonId) is CommanderPerson p && p.Status == CommanderStatus.Active ? p : null;

        // The commander of an AI group's post (its own, a big group's), or null.
        public static CommanderPerson OfGroup(CampaignState state, int moverId) => PersonOf(state, Of(state).PostOfGroup(moverId));

        // ((Rework O5) Hourly from IntelReports.Update, at load and after a battle.) See the class's comment.
        public static void Sync(CampaignState state, IUnitCatalog catalog)
        {
            if (state?.Definition == null || state.PlayerSideId == null)
                return;
            EnemyCommand command = Of(state);
            command.NextSync = state.Now.AddHours(SyncHours);
            string player = state.PlayerSideId;
            bool initial = !command.Drawn;
            var wanted = new HashSet<string>();
            foreach (SideDefinition side in state.Definition.sides)
            {
                if (side.id == player)
                    continue;
                foreach (FleetDefinition fleet in state.Definition.fleets ?? new List<FleetDefinition>())
                    if (fleet.side == side.id)
                        Ensure(command, wanted, $"{EnemyPost.FleetKind}:{fleet.id}", side.id, EnemyPost.FleetKind, fleet.name, fleet.id, null, 0);
                foreach (SectorDefinition sector in state.Definition.sectors ?? new List<SectorDefinition>())
                    if (sector.FleetOf(side.id) is string fleetId)
                        Ensure(command, wanted, $"{EnemyPost.SectorKind}:{side.id}:{sector.id}", side.id, EnemyPost.SectorKind, $"{sector.name} sector", fleetId, sector.id, 0);
            }
            // (The groups: a post kept for each that has one; a new one for a big group without.)
            var groups = new Dictionary<int, TaskForce>();
            foreach (TaskForce group in state.TaskForces)
                if (group.SideId != player && group.Ships.Count > 0)
                {
                    groups[group.Id] = group;
                    string key = $"{EnemyPost.TaskForceKind}:{group.Id}";
                    if (command.Post(key) != null || Big(state, catalog, group))
                        Ensure(command, wanted, key, group.SideId, EnemyPost.TaskForceKind, group.Name, null, null, group.Id);
                }
            // (A post gone (its group merged, disbanded or sunk; a fleet or sector no longer in campaign.json): its commander to the reserve,
            // unless lost or captured already.)
            for (int i = command.Posts.Count - 1; i >= 0; i--)
            {
                EnemyPost post = command.Posts[i];
                if (wanted.Contains(post.Key))
                    continue;
                if (PersonOf(state, post) is CommanderPerson person)
                {
                    EndPost(state, person, CommanderStatus.Reserve, "the command was no more");
                    // ((Rework P) Ashore from now: his rest starts. Quiet: his own career line only, which the player never reads.)
                    person.AshoreSince = state.Now;
                }
                command.Posts.RemoveAt(i);
            }
            foreach (EnemyPost post in command.Posts)
            {
                groups.TryGetValue(post.MoverId, out TaskForce group);
                Seat(state, catalog, command, post, group, initial);
            }
            command.Drawn = true;
        }

        // A post brought up to date: its title and flagship from its group; vacant when its person is no longer Active there; filled when vacant
        // ((Rework P) at once, unless a loss or a capture vacated it: then after Commanders.ReplaceHours); its person's post, rank (never
        // lower than he holds) and open career line.
        private static void Seat(CampaignState state, IUnitCatalog catalog, EnemyCommand command, EnemyPost post, TaskForce group, bool initial)
        {
            if (group != null)
            {
                post.Title = group.Name;
                if (post.FlagshipHullId == 0 || group.Ships.All(h => h.Id != post.FlagshipHullId))
                    post.FlagshipHullId = Commanders.Flagship(catalog, group)?.Id ?? 0;
            }
            // ((Rework P: the three days in port are his rest) A group beaten home keeps its commander: it leaves the map once home
            // (AI/Rhythm.Leave), and he goes to the reserve with it (his rest from then, AshoreSince); held in port three days, he rests aboard.)
            // (One whose person isn't Active there any more: vacant.)
            if (post.PersonId != 0 && PersonOf(state, post) == null)
                post.PersonId = 0;
            if (post.PersonId == 0)
            {
                if (post.VacantSince == default)
                    post.VacantSince = state.Now;
                if (initial || !post.Vacated || (state.Now - post.VacantSince).TotalHours >= Commanders.ReplaceHours)
                    Fill(state, catalog, command, post, group, initial);
            }
            if (PersonOf(state, post) is CommanderPerson p)
            {
                p.Post = post.Title;
                p.RankKey = Higher(p.RankKey, RankKeyOf(state, catalog, post, group));
                if (!(p.Career.LastOrDefault() is CommanderPost held && held.Open))
                    p.Career.Add(held = new CommanderPost { From = p.Since });
                held.Post = p.Post;
                held.RankKey = p.RankKey;
            }
        }

        // ((Rework P: aboard on arrival, a group the cast adds has its commander from the first minute) AI/Cast.Make, a group just
        // placed: its post made and filled now when it earns one (Big), as the next hourly Sync would; nothing for the player's side, before the
        // first draw (Sync draws every post then) or for a small group. No message, no log: a group the player has not met has no name for him.
        public static void Aboard(CampaignState state, IUnitCatalog catalog, TaskForce group)
        {
            if (state?.Definition == null || state.PlayerSideId == null || group == null || state.IsPlayerSide(group.SideId) || !Big(state, catalog, group))
                return;
            EnemyCommand command = Of(state);
            if (!command.Drawn)
                return;
            string key = $"{EnemyPost.TaskForceKind}:{group.Id}";
            Ensure(command, new HashSet<string>(), key, group.SideId, EnemyPost.TaskForceKind, group.Name, null, null, group.Id);
            Seat(state, catalog, command, command.Post(key), group, initial: false);
        }

        // ((Rework P: his rank never goes down) The higher of two rank keys on CommanderBook.RankKeys' ladder (an unknown key lowest).
        public static string Higher(string a, string b) =>
            a == null ? b : b == null ? a : Array.IndexOf(CommanderBook.RankKeys, a) >= Array.IndexOf(CommanderBook.RankKeys, b) ? a : b;

        // ((Rework P: a commander returns only to the kind he held, capital group, other surface group, submarines) A task force's
        // kind of command: submarines when every ship is one; capital when its template is of kind capital or it holds a carrier (a wing, the
        // Carrier or CVS role) or a capital ship (Commanders.Capital), as a capital group is counted; any other surface group else.
        public const string CapitalCommand = "capital", SurfaceCommand = "surface", SubmarineCommand = "submarine";

        public static string CommandKindOf(CampaignState state, IUnitCatalog catalog, TaskForce group)
        {
            if (group == null || group.Ships.Count == 0)
                return null;
            if (catalog != null && group.Ships.All(h => catalog.IsSubmarine(h.UnitIni)))
                return SubmarineCommand;
            if (group.TemplateId != null && GroupTemplates.ById(state, group.TemplateId)?.kind == "capital")
                return CapitalCommand;
            foreach (Hull hull in group.Ships)
                if (hull.Wing != null || Commanders.Capital(catalog, hull) || catalog?.Ship(hull.UnitIni) is ShipSpec spec && (spec.HasRole("Carrier") || spec.HasRole("CVS")))
                    return CapitalCommand;
            return SurfaceCommand;
        }

        // ((Rework P: rested, not back at sea within three days of his last group leaving the map or being beaten home; a
        // beaten group leaves once home, and if the player keeps watching the port it stays there three days, untasked) A commander comes back from the
        // reserve only RestDays after he came ashore (CommanderPerson.AshoreSince: his post gone with his group, Sync). A beaten group's three
        // days in port (AI/Rhythm.Leave, the same RestDays) are his rest aboard.
        public const double RestDays = 3;

        // ((Rework P: known faces come back) Who of the reserve takes a task force's post of `navy` and `kind` now: Reserve, of that
        // navy, of that kind (one of an older save's or a fleet's or sector's, kind unknown: any), rested; one the player's side has met first
        // (a dossier with Met: "over a war he faces the same named adversaries again, their record against him growing, until he kills or
        // captures them"), then the most experienced, then the lowest id. Null: none, a new draw. A Lost or Captured man is never in the reserve.
        // ((Rework P8, package T3) `rank`: only a man of that rank (a fleet's or sector's post); null any.)
        public static CommanderPerson FromReserve(CampaignState state, EnemyCommand command, string navy, string kind, string rank = null)
        {
            SideReports ours = state.PlayerSideId != null ? state.IntelReports?.Of(state.PlayerSideId) : null;
            bool Met(CommanderPerson p) => ours != null && ours.Dossiers.TryGetValue(p.Id, out Dossier d) && d.Met;
            return command.Staff.People
                .Where(p => p.Status == CommanderStatus.Reserve && p.Navy == navy && (p.CommandKind == null || kind == null || p.CommandKind == kind)
                            && (rank == null || p.RankKey == rank)
                            && (p.AshoreSince == default || (state.Now - p.AshoreSince).TotalDays >= RestDays))
                .OrderByDescending(Met).ThenByDescending(p => p.Xp).ThenBy(p => p.Id).FirstOrDefault();
        }

        private static void Ensure(EnemyCommand command, HashSet<string> wanted, string key, string sideId, string kind, string title, string fleetId, string sectorId, int moverId)
        {
            wanted.Add(key);
            if (command.Post(key) != null)
                return;
            command.Posts.Add(new EnemyPost { Key = key, SideId = sideId, Kind = kind, Title = title, FleetId = fleetId, SectorId = sectorId, MoverId = moverId });
        }

        // (Commanders.RankKeyOf's ladder) A fleet Vice Admiral, a sector Rear Admiral, a carrier group the one-star, any other group Captain.
        public static string RankKeyOf(CampaignState state, IUnitCatalog catalog, EnemyPost post, TaskForce group)
        {
            switch (post.Kind)
            {
                case EnemyPost.FleetKind:
                    return CommanderBook.ViceAdmiral;
                case EnemyPost.SectorKind:
                    return CommanderBook.RearAdmiral;
                default:
                    return group != null && group.Ships.Any(s => s.Wing != null || catalog?.Ship(s.UnitIni)?.HasRole("Carrier") == true) ? CommanderBook.Flag1 : CommanderBook.Captain;
            }
        }

        // A post's navy: a fleet's "navy" (a sector's own in "sectorNavies"), else its group's flag's, else its side's first nation's with one,
        // else the book's first (Commanders.NavyFor's rules on the enemy's posts).
        public static NavyDefinition NavyFor(CampaignState state, EnemyPost post, TaskForce group)
        {
            CommanderBook book = Commanders.Book(state);
            FleetDefinition fleet = state.Definition?.Fleet(post.FleetId);
            string named = post.Kind == EnemyPost.SectorKind && post.SectorId != null && fleet?.sectorNavies != null
                           && fleet.sectorNavies.TryGetValue(post.SectorId, out string own) ? own : fleet?.navy;
            if (book.Navy(named) is NavyDefinition set)
                return set;
            string nation = group?.Nation;
            if (nation == null && fleet?.@base is string home && state.Base(home) is BaseDefinition fleetBase)
                nation = state.NationOf(post.SideId, fleetBase.nation);
            return book.NavyOfNation(nation)
                   ?? (state.Definition?.Side(post.SideId)?.nations ?? new List<string>()).Select(book.NavyOfNation).FirstOrDefault(n => n != null)
                   ?? book.navies[0];
        }

        private static void Fill(CampaignState state, IUnitCatalog catalog, EnemyCommand command, EnemyPost post, TaskForce group, bool initial)
        {
            NavyDefinition navy = NavyFor(state, post, group);
            string rank = RankKeyOf(state, catalog, post, group);
            // ((Rework P) A task force's kind of command: who may take it from the reserve, kept on whoever takes it.)
            string kind = post.Kind == EnemyPost.TaskForceKind ? CommandKindOf(state, catalog, group) : null;
            CommanderPerson person = null;
            if (!initial && post.Kind == EnemyPost.TaskForceKind)
                person = FromReserve(state, command, navy.id, kind);
            // ((Rework P8, package T3: "fleet and sector posts take known faces too (met men first)") A fleet's or sector's post filled later from
            // the reserve as a task force's is, met men first, but only by a man of the post's own rank (no Captain made a Vice Admiral). Guard
            // only: these posts have no flagship and no group, so no battle loses or captures their man; they fall vacant only if a later rule
            // makes them.)
            else if (KnownFacesAtFlagPosts && !initial && (post.Kind == EnemyPost.FleetKind || post.Kind == EnemyPost.SectorKind))
                person = FromReserve(state, command, navy.id, null, rank);
            if (person == null)
            {
                bool seasoned = !initial && Commanders.Roll($"{SeedText(state)}:seasoned:{command.Staff.Draws}") < Commanders.SeasonedCandidateChance;
                person = Commanders.Draw(state, command.Staff, SeedText(state), navy, rank, seasoned, CommanderStatus.Active);
                DrawSubmariner(state, person);
            }
            person.Status = CommanderStatus.Active;
            person.NodeId = 0;
            person.Post = post.Title;
            // ((His rank never goes down.) A returning man keeps the higher of his own rank and the post's.)
            rank = Higher(person.RankKey, rank);
            person.RankKey = rank;
            if (kind != null)
                person.CommandKind = kind;
            person.Since = state.Now;
            if (person.Career.LastOrDefault() is CommanderPost open && open.Open)
            {
                open.To = state.Now;
                open.Ended = "posted elsewhere";
            }
            person.Career.Add(new CommanderPost { Post = post.Title, RankKey = rank, From = state.Now });
            post.PersonId = person.Id;
            post.VacantSince = default;
            post.Vacated = false;
            state.IntelReports.Revision++;
        }

        // ((Rework P8, package T6: Submariner is a new trait only enemy admirals can have, and his dossier can learn it) The enemy-only
        // trait, drawn for a man just drawn (never one drawn before, so an older save's faces stay as they were) after his usual traits, by its own
        // seed key (so no other draw moves), at SubmarinerShare (proposed) when he has room for one more personality trait (MaxPersonality) and the
        // book lists it. Off with the rest of the traits in the tests written before them (Commanders.DrawTraits).
        public const double SubmarinerShare = 0.2;
        // ((T3) The tests' switch: fleet and sector posts take known faces from the reserve.)
        internal static bool KnownFacesAtFlagPosts = true;
        public const string SubmarinerTrait = "submariner";

        internal static void DrawSubmariner(CampaignState state, CommanderPerson person)
        {
            if (!Commanders.DrawTraits || person == null || person.Personality.Count >= Commanders.MaxPersonality || person.Has(SubmarinerTrait)
                || Commanders.Book(state).Trait(SubmarinerTrait) is not TraitDefinition trait || !trait.enemyOnly || Commanders.Excluded(Commanders.Book(state), person, trait))
                return;
            if (Commanders.Roll($"{SeedText(state)}:{SubmarinerTrait}:{person.Id}") < SubmarinerShare)
                person.Personality.Add(SubmarinerTrait);
        }

        private static void EndPost(CampaignState state, CommanderPerson person, CommanderStatus status, string ended)
        {
            if (person.Career.LastOrDefault() is CommanderPost held && held.Open)
            {
                held.To = state.Now;
                held.Ended = ended;
            }
            person.Status = status;
            state.IntelReports.Revision++;
        }

        // ((Replacement on loss or capture as the player's.) An AI post's commander lost (his flagship sunk): Lost, his post vacant
        // (filled after the hour at the next Sync). ((Rework P8, package U) `sunkBy` and `sunkWhere`: our groups in the battle and its place, kept
        // with the post for his dossier's last career line; null when not known.)
        public static void Lose(CampaignState state, EnemyPost post, string ship, string sunkBy = null, string sunkWhere = null)
        {
            if (!(PersonOf(state, post) is CommanderPerson person))
                return;
            if (person.Career.LastOrDefault() is CommanderPost held && held.Open)
            {
                held.SunkBy = sunkBy;
                held.SunkWhere = sunkWhere;
            }
            EndPost(state, person, CommanderStatus.Lost, $"lost with {ship}");
            post.PersonId = 0;
            post.VacantSince = state.Now;
            post.Vacated = true;
        }

        // ((A capture removes and replaces one; Sim/Rescues) An enemy commander taken prisoner by `captor` (the player's side), lost with
        // his flagship already or still at his post: Captured, his post vacant (replaced after the hour), and his captors' dossier of him met
        // with several of his traits learnt (IntelReports.Captured: "a strong source").
        public static void Capture(CampaignState state, CommanderPerson person, string captor, string flagship)
        {
            if (person == null)
                return;
            EnemyCommand command = Of(state);
            if (command.PostOf(person) is EnemyPost post && post.PersonId == person.Id)
            {
                post.PersonId = 0;
                post.VacantSince = state.Now;
                post.Vacated = true;
            }
            if (person.Career.LastOrDefault() is CommanderPost held)
            {
                held.To = held.To == default ? state.Now : held.To;
                held.Ended = $"captured when {flagship} was lost";
            }
            person.Status = CommanderStatus.Captured;
            IntelReports.Captured(state, captor, person);
            state.IntelReports.Revision++;
        }

        // (Battles.Fought, after Commanders.AfterBattle and before Rescues.AfterBattle) A battle applied: first the battle's evidence for both
        // sides' dossiers (while every commander in it is still at his post: one going down with his flagship is met too), then each
        // AI post whose flagship was destroyed loses her commander.
        public static void AfterBattle(CampaignState state, IUnitCatalog catalog, BattlePlan plan, ICollection<string> destroyed)
        {
            if (state?.PlayerSideId == null || plan == null)
                return;
            IntelReports.BattleEvidence(state, plan);
            EnemyCommand command = Of(state);
            RecordAgainstUs(state, plan, destroyed);
            string by = null, where = null;
            foreach (BattleUnit unit in plan.Units)
                if (unit.SideId != state.PlayerSideId && unit.TaskForce != null && unit.Hull != null && destroyed != null && destroyed.Contains(unit.Tag)
                    && command.PostOfGroup(unit.TaskForce.Id) is EnemyPost post && post.FlagshipHullId == unit.Hull.Id)
                {
                    // ((Rework P8, package U) Who sank her and where, for his dossier: worked out once per battle, only when a flagship went down.)
                    by ??= SunkBy(state, plan);
                    where ??= plan.Engagement != null && state.Definition?.bases != null ? CampaignLogs.Place(state, plan.Engagement.Point) : null;
                    Lose(state, post, unit.Hull.Name ?? catalog?.DisplayName(unit.UnitIni) ?? unit.UnitIni, by, where);
                }
        }

        // ((Rework P8, package U: "sunk by <our group>") Our side's groups in a battle, in the plan's order: its task forces by name, else (a raid
        // of ours alone) its flights' groups; "Task Force 21", "Task Force 21 and DESRON 15", "Task Force 21, DESRON 15 and 2 more"; null for none.
        public static string SunkBy(CampaignState state, BattlePlan plan)
        {
            var names = new List<string>();
            foreach (BattleUnit unit in plan.Units)
                if (state.IsPlayerSide(unit.SideId) && unit.TaskForce?.Name is string name && !names.Contains(name))
                    names.Add(name);
            if (names.Count == 0)
                foreach (BattleUnit unit in plan.Units)
                    if (state.IsPlayerSide(unit.SideId) && !string.IsNullOrEmpty(unit.GroupName) && !names.Contains(unit.GroupName))
                        names.Add(unit.GroupName);
            return names.Count switch
            {
                0 => null,
                1 => names[0],
                2 => $"{names[0]} and {names[1]}",
                _ => $"{names[0]}, {names[1]} and {names.Count - 2} more",
            };
        }

        // ((Rework O6: the dossier's "record against us") For each AI group's commander in the battle (met by BattleEvidence just
        // before): one battle more, his group's ships destroyed in it, and the player side's ships destroyed in it, in our dossier on him.
        public static void RecordAgainstUs(CampaignState state, BattlePlan plan, ICollection<string> destroyed)
        {
            if (state?.PlayerSideId == null || plan == null || state.IntelReports == null)
                return;
            SideReports ours = state.IntelReports.Of(state.PlayerSideId);
            int ourLosses = 0;
            var theirs = new Dictionary<int, int>();
            foreach (BattleUnit unit in plan.Units)
            {
                bool lost = unit.Hull != null && destroyed != null && destroyed.Contains(unit.Tag);
                if (state.IsPlayerSide(unit.SideId))
                {
                    if (lost)
                        ourLosses++;
                }
                else if (unit.TaskForce != null)
                    theirs[unit.TaskForce.Id] = (theirs.TryGetValue(unit.TaskForce.Id, out int n) ? n : 0) + (lost ? 1 : 0);
            }
            var counted = new HashSet<int>();
            foreach (KeyValuePair<int, int> group in theirs)
                if (OfGroup(state, group.Key) is CommanderPerson person && counted.Add(person.Id) && ours.Dossiers.TryGetValue(person.Id, out Dossier dossier) && dossier.Met)
                {
                    dossier.Battles++;
                    dossier.HisLosses += group.Value;
                    dossier.OurLosses += ourLosses;
                    state.IntelReports.Revision++;
                }
        }

        // ((Rework O5) Rescues.Before: the AI groups' commanders in a battle as it began to be applied (group id -> person id), read before
        // AfterBattle loses them with their flagships; (and their posts' flagships, group id -> hull id, for Rescues' flagship rule).)
        public static void Snapshot(CampaignState state, BattlePlan plan, Dictionary<int, int> into, Dictionary<int, int> flagships = null)
        {
            EnemyCommand command = Of(state);
            foreach (BattleUnit unit in plan.Units)
                if (unit.SideId != state.PlayerSideId && unit.TaskForce != null && !into.ContainsKey(unit.TaskForce.Id)
                    && command.PostOfGroup(unit.TaskForce.Id) is EnemyPost post && PersonOf(state, post) is CommanderPerson person)
                {
                    into[unit.TaskForce.Id] = person.Id;
                    if (flagships != null)
                        flagships[unit.TaskForce.Id] = post.FlagshipHullId;
                }
        }
    }
}

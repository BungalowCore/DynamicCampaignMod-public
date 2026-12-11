using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework SAR: SAR rewards in battle) What a played battle's search and rescue brings the campaign, pure. The
    // game runs the rescue itself: an ejected pilot floats in a single life raft (ammunition/all_pilot.ini spawns all_life_raft_single), a
    // sinking ship leaves rafts (all_life_raft, all_life_raft_open), and any slow, close helicopter, ship or surfaced submarine picks them up
    // (ObjectBase.CheckForRaftPickUp), counting them on its task force (_survivorsResqued). The battle reads, as it is left (Game/Battle/
    // BattleSession.Rescue, into the plan by BattleExit.Leave): each side's total as the game counts it (BattlePlan.GameRescuedOurs,
    // GameRescuedTheirs: totals come from the game's own count; the game counts every raft its units pick up, a neutral's or a
    // civilian's too, which our watch leaves out of its crews), and from its own watch what the game doesn't know: each pick-up's
    // crew and origin, whether it was under fire, its rescuer's tag (State/RaftPickup), and the rafts still adrift (RaftAdrift). After the
    // battle's losses are applied this credits them (the campaign-map rescue is the missions package J's):
    // - a CREW is one unit's crew: an aircraft's or a ship's, however many rafts it filled (an F-14's two rafts one crew; a
    //   destroyer's 3-6 one crew), grouped by the unit it came from (RaftPickup.CrewId); its people summed over every lift;
    // - PROCUREMENT POINTS (the side's points, CampaignState.Points, the pool the shipyard buys from in every mode: in Career the side's
    //   commanders buy with it below Vice Admiral, the player above), the player's side only (the AI side gets war will, prisoners
    //   and commanders, no points): one per PerPoint (5) survivors it picked up in the battle (the game's total, counted afresh each battle,
    //   rounded down), uncapped; the report calls them "points to spend", as its tooltip does, never promotion points;
    // - PROMOTION POINTS (Awards.AfterBattle, the player's commander only, his command's rescues only, as Awards credits only his kills: ByHim):
    //   one per PerPoint his command picked up in the battle, at most PromotionCap (2) a battle (Credit: a "rescue" line in his service record
    //   with its points);
    // - a CITATION (Awards.Judge's lowest rung, the Navy Achievement Medal in his navy's name and the game's art, as every award): CitationRescued
    //   (40) or more picked up by his command in one battle, only when no other deed of it earned a medal (one medal a battle, the
    //   highest); "under fire" (an enemy unit afloat or in the air, or an enemy weapon in flight, within UnderFireNm (10 nm) of the rescuer as it
    //   picks up) is only named in its words;
    // - WAR WILL (WarWill.Rescue, the whole side, both sides alike): +0.2 a crew of its own saved, +0.3 an enemy crew captured, -0.2 a crew of
    //   its own adrift as the battle ended, none of whose people its side picked up, where the enemy holds the area (EnemyHolds: the side lost
    //   the battle, or the player left it under fire without a victory); one change a side a battle;
    // - PRISONERS (State/SarState, both sides): a record each enemy crew captured; ONE intelligence roll a side a battle, IntelPerCrew (2 %) a crew
    //   captured, at most IntelCap (25 %), one pending record at most, turned into a graded report at the next hour (O5: Intel/IntelReports);
    // - a COMMANDER captured: ONE CommanderChance (30 %) roll a flagship whose survivors the other side picked up (not a convoy's nor a
    //   merchant's). (Rework O5) A big enemy group's named commander (Sim/EnemyCommanders) is recorded by name and person (PersonId), made
    //   Captured and replaced, his captors' dossier learning several of his traits; a smaller group's, unnamed, by his post as before ("the
    //   commander of the East Sea Fleet Destroyer Flotilla", its task force's id, PersonId 0 as an older save's), the player told on a paper of the Admiralty outcome's
    //   kind (OutcomePaper: "PRISONER OF WAR"), +1 war will to his captors; the player's own named commander (package F4), lost with his
    //   flagship (Commanders.Lose: his post already handed to a replacement), is recorded captured instead of lost at sea: his career's last post
    //   ends "captured", the player told, +1 war will to the enemy;
    // - the battle report's "Search and rescue" line (Line, BattleReport.Rescue).
    // Every roll is the campaign's seeded one (Roll: the game's seed, the battle, the side and, for a commander, the flagship's campaign tag):
    // the same game replays the same. Older saves load with none of it (CampaignState.Sar empty); an auto-resolved battle has no rescue.
    internal static class Rescues
    {
        public const int PerPoint = 5, PromotionCap = 2, CitationRescued = 40;
        public const double UnderFireNm = 10;
        public const double OwnCrewWill = 0.2, CapturedCrewWill = 0.3, LeftCrewWill = 0.2, CommanderWill = 1;
        public const double IntelPerCrew = 0.02, IntelCap = 0.25, CommanderChance = 0.30;
        // The game's aircrew raft (an ejected pilot's): the fallback when a raft's origin wasn't seen (Game: BattleSession.Rescue).
        public const string AircrewRaft = "all_life_raft_single";
        // The service record's line for a rescue (ServiceEvent.Kind).
        public const string RecordKind = "rescue";

        public static bool IsAircrewRaft(string ini) => string.Equals(ini, AircrewRaft, StringComparison.OrdinalIgnoreCase);

        public static string Survivors(int n) => n == 1 ? "1 survivor" : $"{n} survivors";

        // --- Counting -----------------------------------------------------------------------------------------------------------

        // One crew a side picked up: its first pick-up (whose raft, origin, aircrew) and its people over every lift.
        internal sealed class Crew
        {
            public RaftPickup First;
            public int People;
        }

        // What one side's rescue came to in a battle, by the crew rule: its own aircrew and ship survivors saved (people and crews), the enemy's
        // crews captured (each a Crew: a prisoner's record), and its own crews adrift as it ended none of whose people it picked up (left behind
        // if the enemy holds the area: EnemyHolds), with all its people still adrift (LeftPeople).
        internal sealed class Tally
        {
            public int AircrewPeople, AircrewCrews, ShipPeople, ShipCrews, CapturedPeople, LeftPeople, LeftCrews;
            public readonly List<Crew> Captured = new List<Crew>();
            public int CapturedCrews => Captured.Count;
            public int OwnCrews => AircrewCrews + ShipCrews;
            public int Picked => AircrewPeople + ShipPeople + CapturedPeople;
        }

        // The player's side's tally (`player` true) or the enemy's, from the battle's pick-ups (in the order made) and the rafts adrift.
        public static Tally Count(BattlePlan plan, bool player)
        {
            var tally = new Tally();
            var saved = new HashSet<int>();
            foreach (IGrouping<int, RaftPickup> lifts in plan.Rescues.Where(p => p.RescuerOurs == player && p.People > 0).GroupBy(p => p.CrewId))
            {
                RaftPickup first = lifts.First();
                int people = lifts.Sum(p => p.People);
                if (first.RaftOurs != player)
                {
                    tally.CapturedPeople += people;
                    tally.Captured.Add(new Crew { First = first, People = people });
                }
                else
                {
                    saved.Add(lifts.Key);
                    if (first.Aircrew)
                    {
                        tally.AircrewPeople += people;
                        tally.AircrewCrews++;
                    }
                    else
                    {
                        tally.ShipPeople += people;
                        tally.ShipCrews++;
                    }
                }
            }
            foreach (IGrouping<int, RaftAdrift> crew in plan.Adrift.Where(r => r.Ours == player && r.People > 0).GroupBy(r => r.CrewId))
            {
                tally.LeftPeople += crew.Sum(r => r.People);
                if (!saved.Contains(crew.Key))
                    tally.LeftCrews++;
            }
            return tally;
        }

        // A side's survivors picked up in the battle: the game's own count when read, else the pick-ups' sum.
        // ((1.0.1 package 5, item 14: neutrals left out of the points and the promotion points too) The game's count less the neutral survivors in it
        // (BattlePlan.NeutralRescuedOurs/Theirs): a neutral merchant's crew earns no points, promotion or citation. The pick-ups' sum never had them.)
        public static int TotalOf(BattlePlan plan, bool player, Tally tally = null) =>
            (player ? plan.GameRescuedOurs : plan.GameRescuedTheirs) is int game
                ? Math.Max(0, game - (player ? plan.NeutralRescuedOurs : plan.NeutralRescuedTheirs))
                : (tally ?? Count(plan, player)).Picked;

        // ("Enemy holds the area" defined simply from the battle's result or exit) Whether the enemy holds the sea a side's rafts float
        // in as the battle ends: the side lost it (the report's outcome), or (the player's side) it was left under fire (BattlePlan.LeftUnderFire,
        // set by BattleExit.Leave before the result is applied) without a victory. A draw fought to its end leaves the area contested.
        public static bool EnemyHolds(BattleReport report, bool player, bool leftUnderFire = false)
        {
            if (report == null)
                return false;
            string outcome = report.Outcome;
            return player ? outcome == "Defeat" || (leftUnderFire || report.Settled != null) && outcome != "Victory" : outcome == "Victory";
        }

        // A side's war will from its tally: +OwnCrewWill a crew saved, +CapturedCrewWill an enemy crew captured, -LeftCrewWill a crew left
        // behind (only where the enemy holds the area).
        public static double WillOf(Tally tally, bool enemyHolds) =>
            OwnCrewWill * tally.OwnCrews + CapturedCrewWill * tally.CapturedCrews - (enemyHolds ? LeftCrewWill * tally.LeftCrews : 0);

        // The procurement points a side's rescue brings: one each PerPoint picked up, uncapped.
        public static int ProcurementPoints(int rescued) => Math.Max(0, rescued) / PerPoint;

        // The promotion points his command's rescue brings: one each PerPoint, at most PromotionCap.
        public static int PromotionPoints(int rescued) => Math.Min(PromotionCap, Math.Max(0, rescued) / PerPoint);

        // The battle's intelligence chance for a side: IntelPerCrew a crew captured, at most IntelCap.
        public static double IntelChanceOf(int crews) => Math.Min(IntelCap, IntelPerCrew * Math.Max(0, crews));

        // (Career mode: only the player's own command's rescues give the player award points) The survivors the player's command
        // picked up (by rescuers whose tag is his: a carrier's helicopter goes by its ship's tag), and whether one of those pick-ups was under
        // fire. When every unit of his side in the battle is his (Awards.Credit's rule), the side's whole total (the game's count, TotalOf).
        public static (int Rescued, bool UnderFire) ByHim(BattlePlan plan, string player, ICollection<string> his)
        {
            if (plan == null || his == null || his.Count == 0)
                return (0, false);
            bool all = plan.Units.Where(u => u.SideId == player && u.Kind != BattleUnitKind.Field).All(u => his.Contains(u.Tag));
            List<RaftPickup> mine = plan.Rescues.Where(p => p.RescuerOurs && p.People > 0 && (all || p.RescuerTag != null && his.Contains(p.RescuerTag))).ToList();
            return (all ? TotalOf(plan, true) : mine.Sum(p => p.People), mine.Any(p => p.UnderFire));
        }

        // --- The player's commander ---------------------------------------------------------------------------------------------

        // (Awards.AfterBattle) `rescued` survivors picked up by his command in the battle `where`: kept in his record; PromotionPoints, counted
        // afresh each battle, on a "rescue" line in his service record. Returns those points.
        public static int Credit(CampaignState state, int rescued, string where)
        {
            ServiceRecord record = state?.Service;
            if (record == null || rescued <= 0)
                return 0;
            record.Rescued += rescued;
            int points = PromotionPoints(rescued);
            record.Events.Add(new ServiceEvent
            {
                At = state.Now, Kind = RecordKind, Points = points,
                Text = $"Search and rescue{(where != null ? $" {where}" : "")}: {Survivors(rescued)} picked up",
            });
            return points;
        }

        // --- After the battle ---------------------------------------------------------------------------------------------------

        // Taken before a battle's losses are applied (Battles.Applying): the player's flagships and their named commanders (tag -> staff id),
        // read before Commanders.AfterBattle loses them with their ships.
        internal sealed class Snapshot
        {
            public BattlePlan Plan;
            public readonly Dictionary<string, int> Flagships = new Dictionary<string, int>();
            // ((Rework O5: a CapturedCommander records the real enemy person) The AI groups' named commanders (group id ->
            // the person in State/EnemyCommand), read before EnemyCommanders.AfterBattle loses them with their flagships.)
            public readonly Dictionary<int, int> EnemyCommanders = new Dictionary<int, int>();
            // (Their posts' flagships (group id -> hull id): a named commander's flagship is his post's, not the largest ship's.)
            public readonly Dictionary<int, int> EnemyFlagships = new Dictionary<int, int>();
        }

        public static Snapshot Before(CampaignState state, BattlePlan plan)
        {
            var snapshot = new Snapshot { Plan = plan };
            if (state == null || plan == null || plan.Rescues.Count == 0)
                return snapshot;
            Sim.EnemyCommanders.Snapshot(state, plan, snapshot.EnemyCommanders, snapshot.EnemyFlagships);
            if (state.Command == null)
                return snapshot;
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId == state.PlayerSideId && u.TaskForce != null && u.Hull != null))
                if (state.Command.NodeOf(unit.TaskForce.Id) is CommandNode node && node.FlagshipHullId == unit.Hull.Id
                    && Commanders.PersonOf(state, node) is CommanderPerson person)
                    snapshot.Flagships[unit.Tag] = person.Id;
            return snapshot;
        }

        // A played battle applied (Battles.Fought, after Commanders.AfterBattle): each side's procurement points and war will, the prisoners and
        // their intelligence, a commander captured, the report's line. Nothing for a battle with nothing picked up nor adrift (an auto-resolved
        // one), nor an air strike.
        public static void AfterBattle(CampaignState state, IUnitCatalog catalog, BattlePlan plan, Snapshot before)
        {
            if (state == null || plan?.Engagement == null
                || plan.Rescues.Count + plan.Adrift.Count == 0 && (plan.GameRescuedOurs ?? 0) + (plan.GameRescuedTheirs ?? 0) == 0)
                return;
            BattleReport report = state.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id);
            if (report == null || report.IsStrike)
                return;
            string player = plan.Engagement.PlayerSideId ?? state.PlayerSideId;
            string enemy = plan.Engagement.EnemySideId ?? plan.Units.FirstOrDefault(u => u.SideId != player)?.SideId
                           ?? state.Definition.sides.FirstOrDefault(s => s.id != player)?.id;
            string where = report.Where != null ? $"the battle {report.Where}" : "the battle";
            Tally ours = Count(plan, true), theirs = Count(plan, false);
            bool oursHeld = EnemyHolds(report, true, plan.LeftUnderFire), theirsHeld = EnemyHolds(report, false);
            // (Procurement points to the player's side only.)
            int oursTotal = TotalOf(plan, true, ours);
            int oursPoints = Pay(state, player, oursTotal);
            Will(state, player, ours, oursHeld, where);
            Will(state, enemy, theirs, theirsHeld, where);
            Imprison(state, catalog, plan, player, enemy, ours.Captured);
            Imprison(state, catalog, plan, enemy, player, theirs.Captured);
            List<string> taken = CaptureCommanders(state, catalog, plan, player, enemy, ours.Captured, theirs.Captured, before?.Plan == plan ? before : null);
            report.Rescue = Line(ours, theirs, oursHeld, taken, oursTotal, oursPoints);
        }

        // A side's procurement points for its rescue, paid into its points. Returns them.
        private static int Pay(CampaignState state, string sideId, int rescued)
        {
            // ((1.0.1, game master takeover, package 6, row 49) Nothing to a side the game master owns: Economy.Pays.)
            int points = Economy.Pays(state, sideId) ? ProcurementPoints(rescued) : 0;
            if (sideId != null && points > 0)
                state.Points[sideId] = state.PointsOf(sideId) + points;
            return points;
        }

        // One side's war will for the battle's rescue, with why ("Search and rescue in the battle off Okinawa: 2 crews saved, 1 enemy crew
        // captured, 1 crew left behind").
        private static void Will(CampaignState state, string sideId, Tally tally, bool enemyHolds, string where)
        {
            double amount = WillOf(tally, enemyHolds);
            if (sideId == null || Math.Abs(amount) < 1e-9)
                return;
            var parts = new List<string>();
            if (tally.OwnCrews > 0)
                parts.Add($"{Crews(tally.OwnCrews)} saved");
            if (tally.CapturedCrews > 0)
                parts.Add($"{Crews(tally.CapturedCrews, "enemy ")} captured");
            if (enemyHolds && tally.LeftCrews > 0)
                parts.Add($"{Crews(tally.LeftCrews)} left behind");
            WarWill.Rescue(state, sideId, amount, $"Search and rescue in {where}: {string.Join(", ", parts)}");
        }

        private static string Crews(int n, string whose = "") => n == 1 ? $"1 {whose}crew" : $"{n} {whose}crews";

        // Each crew `captor` took from `from`: a prisoner (its people summed over its lifts); then ONE intelligence roll for the
        // battle, IntelChanceOf its crews captured: on success one pending record, from its first crew.
        private static void Imprison(CampaignState state, IUnitCatalog catalog, BattlePlan plan, string captor, string from, List<Crew> captured)
        {
            if (captor == null || captured.Count == 0)
                return;
            SarState sar = state.Sar ??= new SarState();
            int engagement = plan.Engagement.Id;
            var prisoners = new List<Prisoner>();
            foreach (Crew crew in captured)
            {
                var prisoner = new Prisoner
                {
                    Id = sar.NextPrisonerId++, CaptorSideId = captor, FromSideId = from, SourceIni = crew.First.OriginIni, SourceName = SourceName(catalog, plan, crew.First),
                    Aircrew = crew.First.Aircrew, People = Math.Max(1, crew.People), Battle = engagement, At = state.Now, IntelRolled = true,
                };
                prisoners.Add(prisoner);
                sar.Prisoners.Add(prisoner);
            }
            double roll = Roll(state, $"intel/{engagement}/{captor}");
            if (roll >= IntelChanceOf(captured.Count))
                return;
            Prisoner source = prisoners[0];
            source.Intel = true;
            sar.PendingIntel.Add(new PendingIntel
            {
                SideId = captor, AboutSideId = from, SourceClass = source.SourceName ?? (source.Aircrew ? "aircrew" : "ship's crew"), Battle = engagement, At = state.Now,
                Roll = roll, PrisonerId = source.Id,
            });
        }

        // What a crew came from, as the record names it: its unit's class (the catalogue's name for its ini), else null.
        private static string SourceName(IUnitCatalog catalog, BattlePlan plan, RaftPickup crew)
        {
            string ini = crew.OriginIni ?? plan.Units.FirstOrDefault(u => u.Tag == crew.OriginTag)?.UnitIni;
            if (ini == null)
                return null;
            try
            {
                return catalog?.DisplayName(ini) ?? ini;
            }
            catch (Exception)
            {
                return ini;
            }
        }

        // A roll in [0, 1) for `key`, from the game's seed (StartOptions' GroupSeed, else the campaign's own: Commanders' convention).
        internal static double Roll(CampaignState state, string key)
        {
            string seed = state.GroupSeed != 0 ? state.GroupSeed.ToString(CultureInfo.InvariantCulture) : state.Definition?.Seed ?? "";
            return Commanders.Roll($"sar/{seed}/{key}");
        }

        // The flagship of a group in the battle, as it came in (before its losses: the largest ship of its group by displacement, the first of the
        // largest; Commanders.Flagship's rule on the battle's own units, since a flagship sunk is gone from the group once the losses are applied).
        public static BattleUnit FlagshipOf(IUnitCatalog catalog, BattlePlan plan, TaskForce group)
        {
            BattleUnit best = null;
            double most = -1;
            foreach (BattleUnit unit in plan.Units.Where(u => u.TaskForce == group && u.Hull != null && u.Kind is BattleUnitKind.Ship or BattleUnitKind.Submarine))
            {
                double t = SpecOf(catalog, unit)?.DisplacementT ?? 0;
                if (t > most)
                {
                    best = unit;
                    most = t;
                }
            }
            return best;
        }

        private static ShipSpec SpecOf(IUnitCatalog catalog, BattleUnit unit)
        {
            try
            {
                return catalog?.Ship(unit.UnitIni);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // (One 30 % roll per flagship whose survivors were picked up) For each flagship whose crew the other side picked up,
        // one CommanderChance roll (keyed on the battle, the captor and the flagship's tag). The player's side taking an enemy group's commander
        // (not a convoy's nor a merchant's): recorded, a paper, +CommanderWill war will. The enemy taking the player's named commander (lost with
        // his flagship: `before`): his career's post ends captured, the player told, +CommanderWill to the enemy. Returns the report's words.
        private static List<string> CaptureCommanders(CampaignState state, IUnitCatalog catalog, BattlePlan plan, string player, string enemy,
                                                      List<Crew> ours, List<Crew> theirs, Snapshot before)
        {
            var told = new List<string>();
            var units = plan.Units.GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            int engagement = plan.Engagement.Id;
            // Ours of theirs.
            foreach (string tag in ours.Where(c => !c.First.Aircrew && c.First.OriginTag != null).Select(c => c.First.OriginTag).Distinct())
            {
                if (!units.TryGetValue(tag, out BattleUnit unit) || unit.SideId == player || unit.TaskForce == null || unit.TaskForce.Convoy != null
                    || SpecOf(catalog, unit)?.Merchant == true)
                    continue;
                // ((Rework O5) A named commander's flagship is his post's (EnemyPost.FlagshipHullId); any other group's, the largest ship.)
                bool flagshipOf = before != null && before.EnemyFlagships.TryGetValue(unit.TaskForce.Id, out int postFlagship) && postFlagship != 0
                    ? unit.Hull?.Id == postFlagship
                    : FlagshipOf(catalog, plan, unit.TaskForce)?.Tag == unit.Tag;
                if (!flagshipOf)
                    continue;
                if (Roll(state, $"commander/{engagement}/{player}/{tag}") >= CommanderChance)
                    continue;
                string flagship = unit.Hull?.Name ?? catalog?.DisplayName(unit.UnitIni) ?? unit.UnitIni;
                // ((Rework O5) A group with a named commander (a big group's post, State/EnemyCommand, as the battle began):
                // recorded by name and person, made Captured and his post replaced, his captors' dossier of him filled (EnemyCommanders.Capture);
                // a smaller group's commander, unnamed, by his post as before (PersonId 0, as an older save's records).)
                CommanderPerson named = before != null && before.EnemyCommanders.TryGetValue(unit.TaskForce.Id, out int enemyId)
                    ? Sim.EnemyCommanders.Of(state).Staff.Person(enemyId) : null;
                if (named != null && named.Status == CommanderStatus.Captured)
                    named = null;
                string title = named != null ? $"{Commanders.Title(state, named)} (the commander of {unit.TaskForce.Name})" : $"the commander of {unit.TaskForce.Name}";
                (state.Sar ??= new SarState()).Commanders.Add(new CapturedCommander
                {
                    CaptorSideId = player, FromSideId = unit.SideId, Title = title, Group = unit.TaskForce.Name, TaskForceId = unit.TaskForce.Id, Flagship = flagship,
                    PersonId = named?.Id ?? 0, Battle = engagement, At = state.Now,
                });
                if (named != null)
                    Sim.EnemyCommanders.Capture(state, named, player, flagship);
                WarWill.Rescue(state, player, CommanderWill, $"{Capital(title)} captured from the survivors of {flagship}");
                state.Tell(state.PlayerSideId, $"{Capital(title)} has been taken prisoner, picked up with the survivors of {flagship}.", MessageKind.Battle, MessageLevel.Notice,
                    plan.Engagement.Point);
                Paper(state, plan, title, flagship, unit.TaskForce.Name);
                told.Add($"{title} captured");
            }
            // Theirs of ours: the player's named commander, lost with his flagship.
            foreach (string tag in theirs.Where(c => !c.First.Aircrew && c.First.OriginTag != null).Select(c => c.First.OriginTag).Distinct())
            {
                if (before == null || !before.Flagships.TryGetValue(tag, out int personId)
                    || !(Commanders.StaffOf(state)?.Person(personId) is CommanderPerson person) || person.Status == CommanderStatus.Active)
                    continue;
                if (Roll(state, $"commander/{engagement}/{enemy}/{tag}") >= CommanderChance)
                    continue;
                units.TryGetValue(tag, out BattleUnit unit);
                string flagship = unit?.Hull?.Name ?? unit?.UnitIni ?? "his flagship";
                string who = Commanders.Title(state, person);
                if (person.Career.LastOrDefault() is CommanderPost post)
                    post.Ended = $"captured when {flagship} was lost";
                (state.Sar ??= new SarState()).Commanders.Add(new CapturedCommander
                {
                    CaptorSideId = enemy, FromSideId = player, Title = who, Group = unit?.TaskForce?.Name, TaskForceId = unit?.TaskForce?.Id ?? 0, Flagship = flagship,
                    PersonId = person.Id, Battle = engagement, At = state.Now,
                });
                if (enemy != null)
                    WarWill.Rescue(state, enemy, CommanderWill, $"{who} captured from the survivors of {flagship}");
                // ((Rework O5) The enemy's dossier of him: met, several traits learnt (data now: unused by the AI until package P).)
                Intel.IntelReports.Captured(state, enemy, person);
                state.Tell(state.PlayerSideId, $"{who} was not lost with {flagship}: the enemy picked him up with her survivors. He is a prisoner of war.",
                    MessageKind.Battle, MessageLevel.Alert, plan.Engagement.Point);
                told.Add($"{who} taken prisoner by the enemy");
            }
            return told;
        }

        // The player's paper for an enemy commander taken (the Admiralty outcome's queue and look: OutcomePaper, OrderOutcome.Captured).
        private static void Paper(CampaignState state, BattlePlan plan, string title, string flagship, string group)
        {
            state.Outcomes.Add(new OrderOutcome
            {
                Id = state.NextId(),
                SideId = state.PlayerSideId,
                Status = OrderStatus.Completed,
                At = state.Now,
                Title = $"{Capital(title)} taken prisoner",
                Captured = title,
                CapturedFlagship = flagship,
                CapturedGroup = group,
                Why = state.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id)?.Where,
                Where = plan.Engagement.Point,
            });
        }

        // (A short "Search and rescue" line: own aircrew rescued N, ship survivors N, enemy captured N, left behind N, commander
        // captured if any) The report's line for the player's side: its total as the game counts it and the points it brought, then the
        // pick-ups' breakdown (people); left behind only where the enemy holds the area; ours the enemy took, and the commanders taken; null
        // when there is nothing to say.
        public static string Line(Tally ours, Tally theirs, bool enemyHolds, IEnumerable<string> commanders = null, int? total = null, int points = 0)
        {
            var parts = new List<string>();
            if (ours.AircrewPeople > 0)
                parts.Add($"own aircrew rescued {ours.AircrewPeople}");
            if (ours.ShipPeople > 0)
                parts.Add($"ship survivors {ours.ShipPeople}");
            if (ours.CapturedPeople > 0)
                parts.Add($"enemy captured {ours.CapturedPeople}");
            if (enemyHolds && ours.LeftPeople > 0)
                parts.Add($"left behind {ours.LeftPeople}");
            if (theirs != null && theirs.CapturedPeople > 0)
                parts.Add($"{theirs.CapturedPeople} of ours taken prisoner");
            parts.AddRange(commanders ?? Enumerable.Empty<string>());
            int all = total ?? ours.Picked;
            string head = all > 0 ? $"{Survivors(all)} picked up{(points > 0 ? $" (+{points} point{(points == 1 ? "" : "s")} to spend)" : "")}" : null;
            if (head == null && parts.Count == 0)
                return null;
            string body = Capital(string.Join(" · ", parts));
            return head == null ? body : parts.Count == 0 ? Capital(head) : $"{Capital(head)}: {string.Join(" · ", parts)}";
        }

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        // --- The rescue order (Rework G11, CSAR): Sim/AdmiraltyRescues --------------------------------------------------

        // The order: crews last RescueHours from the battle's end, any ship or submarine of ours in a ring of RescueRingNm for RescueStayHours; at least RescueMinCrews
        // left, an order at most every RescueGapDays. Pay: half the lost aircraft's price a crew, RescueShipCrewPoints a ship's crew, RescueMostPoints a rescue at most;
        // OwnCrewWill war will a crew. Renown: the usual 80 to 100 of an order's.
        public const double RescueHours = 12, RescueStayHours = 2, RescueRingNm = 20, RescueGapDays = 3, RescueEnemyNm = 200, RescueSnapNm = 60;
        public const int RescueMinCrews = 2, RescueShipCrewPoints = 25, RescueMostPoints = 100, RescueNamed = 4;

        public static int RescuePay(IEnumerable<RescueCrew> crews) => Math.Min(RescueMostPoints, crews.Sum(c => c.Points));

        public static int RescueRenown(int points) => points * 4 / 5;

        public static double RescueWill(int crews) => OwnCrewWill * crews;

        // The crews a battle at sea left in the water for a rescue. Played: its rafts still holding people as it ended, crew by crew (Count's rule: none of a crew's people
        // picked up by its side). Auto-resolved, with no rafts to read: half the aircraft lost (a carrier's among them: BattlePlan.WingLost) and half the ships sunk, each rounded
        // up; a submarine leaves none.
        public static List<RescueCrew> LeftBehind(CampaignState state, IUnitCatalog catalog, BattlePlan plan, ICollection<string> destroyed, bool autoResolved, string player)
        {
            var crews = new List<RescueCrew>();
            if (autoResolved)
            {
                List<BattleUnit> lost = plan.Units.Where(u => u.SideId == player && destroyed.Contains(u.Tag)).ToList();
                List<RescueCrew> aircraft = lost.Where(u => u.Kind == BattleUnitKind.Aircraft).Select(u => CrewOf(state, catalog, player, true, u.UnitIni, u))
                    .Concat(plan.WingLost.Where(w => w.SideId == player).Select(w => WingCrew(state, catalog, plan, player, w.CarrierTag, w.UnitIni))).ToList();
                List<RescueCrew> ships = lost.Where(u => u.Kind == BattleUnitKind.Ship).Select(u => CrewOf(state, catalog, player, false, u.UnitIni, u)).ToList();
                crews.AddRange(aircraft.Take((aircraft.Count + 1) / 2));
                crews.AddRange(ships.Take((ships.Count + 1) / 2));
                return crews;
            }
            var saved = new HashSet<int>(plan.Rescues.Where(p => p.RescuerOurs && p.RaftOurs && p.People > 0).Select(p => p.CrewId));
            foreach (IGrouping<int, RaftAdrift> crew in plan.Adrift.Where(r => r.Ours && r.People > 0).GroupBy(r => r.CrewId))
            {
                if (saved.Contains(crew.Key))
                    continue;
                RaftAdrift first = crew.First();
                crews.Add(CrewOf(state, catalog, player, first.Aircrew, first.OriginIni, plan.Units.FirstOrDefault(u => u.Tag == first.OriginTag)));
            }
            return crews;
        }

        // One crew as its order names and pays it (a raft whose origin wasn't seen: a plain crew at the ship's rate).
        private static RescueCrew CrewOf(CampaignState state, IUnitCatalog catalog, string player, bool aircrew, string ini, BattleUnit unit)
        {
            ini ??= unit?.UnitIni;
            if (!aircrew)
                return new RescueCrew { Name = unit?.Hull?.Name ?? (ini != null ? Display(catalog, ini) : "A ship's crew"), Whose = "ship's survivors", Points = RescueShipCrewPoints };
            int price = ini != null ? AircraftPrice(state, catalog, player, ini) : 0;
            return new RescueCrew
            {
                Aircrew = true,
                Name = ini != null ? $"{Display(catalog, ini)} crew" : "An aircrew",
                Whose = unit?.GroupName ?? "",
                Points = price > 0 ? Math.Max(1, price / 2) : RescueShipCrewPoints,
            };
        }

        // A carrier's aircraft lost, known by its type and its carrier alone.
        private static RescueCrew WingCrew(CampaignState state, IUnitCatalog catalog, BattlePlan plan, string player, string carrierTag, string ini)
        {
            RescueCrew crew = CrewOf(state, catalog, player, true, ini, null);
            if (plan.Units.FirstOrDefault(u => u.Tag == carrierTag)?.Hull?.Name is string carrier)
                crew.Whose = $"{carrier}'s air wing";
            return crew;
        }

        // What the side's catalogue asks for the aircraft (0: not known).
        private static int AircraftPrice(CampaignState state, IUnitCatalog catalog, string sideId, string ini)
        {
            CatalogueEntry entry = state.Definition.catalogue.FirstOrDefault(e => e.side == sideId && e.aircraft && e.unit == ini);
            if (entry != null && entry.cost > 0)
                return entry.cost;
            try
            {
                return (int)Math.Round(Scoring.AircraftValue(catalog.Aircraft(ini)));
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static string Display(IUnitCatalog catalog, string ini)
        {
            try
            {
                return catalog?.DisplayName(ini) ?? ini;
            }
            catch (Exception)
            {
                return ini;
            }
        }

        // The crews in words, those of one kind together and only the first RescueNamed named: "3 A-6E crews, the A-7E crew, the survivors of Knox FF-1052 and 2 more crews".
        public static string CrewsText(IEnumerable<RescueCrew> crews)
        {
            var parts = new List<(string Text, int Crews)>();
            foreach (IGrouping<string, RescueCrew> same in crews.GroupBy(c => c.Name))
            {
                int n = same.Count();
                RescueCrew one = same.First();
                string text = one.Aircrew
                    ? one.Name.StartsWith("An ") ? n == 1 ? "an aircrew" : $"{n} aircrews" : n == 1 ? $"the {one.Name}" : $"{n} {one.Name}s"
                    : one.Name.StartsWith("A ") ? n == 1 ? "a ship's crew" : $"{n} ships' crews" : $"the survivors of {one.Name}";
                parts.Add((text, n));
            }
            List<string> named = parts.Take(RescueNamed).Select(p => p.Text).ToList();
            int more = parts.Skip(RescueNamed).Sum(p => p.Crews);
            if (more > 0)
                named.Add($"{more} more crew{(more == 1 ? "" : "s")}");
            return And(named);
        }

        private static string And(IList<string> parts) =>
            parts.Count <= 1 ? parts.FirstOrDefault() ?? "" : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[parts.Count - 1]}";

        private static readonly string[] Numbers = { "No", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten" };

        // "Three crews" (a sentence's opening).
        public static string CrewsWord(int n) => n < Numbers.Length ? $"{Numbers[n]} crew{(n == 1 ? "" : "s")}" : $"{n} crews";

        // The name of the campaign's sea region a point is in ("the East China Sea", the part before " and the "), or null.
        public static string SeaAt(CampaignDefinition definition, GeoPoint at)
        {
            foreach (SeaRegionDefinition region in definition?.SeaRegionSet?.regions ?? new List<SeaRegionDefinition>())
                if (region.name != null && region.areas.Any(area => Inside(area, at.Lat, at.Lon)))
                {
                    int cut = region.name.IndexOf(" and the ", StringComparison.Ordinal);
                    return $"the {(cut > 0 ? region.name.Substring(0, cut) : region.name)}";
                }
            return null;
        }

        // A point in a [lat, lon] polygon, ray cast.
        private static bool Inside(List<double[]> polygon, double lat, double lon)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                double[] a = polygon[i], b = polygon[j];
                if (a[0] > lat != b[0] > lat && lon < (b[1] - a[1]) * (lat - a[0]) / (b[0] - a[0]) + a[1])
                    inside = !inside;
            }
            return inside;
        }

        // The compass word from the crews to `there`: "north-east".
        public static string CompassWord(double bearing) => BattleViewer.CompassNames[(int)Math.Round(((bearing % 360) + 360) % 360 / 45.0) % 8];
    }
}

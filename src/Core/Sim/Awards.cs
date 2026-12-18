using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework M1e, Career mode) Deeds earn the player's commander awards, pure. The
    // ladder and its names are data (Data/AwardBook: mod/career/awards.json); the deeds are these rules, each judged against the size of his
    // command (Scale: a Captain's task force 1 ... the Theatre 6):
    // - a battle of his command (played or auto-resolved, his units in it: Career.Commands; air strikes on bases are not battles) gives at most
    //   ONE personal decoration, the highest it earns (Judge): Navy Cross (a carrier or capital ship sunk, or a battle won against twice his
    //   side's strength), Distinguished Service Medal (a base of his command held against a landing), Silver Star (won against 1.25 times his
    //   side's strength, or, at task force and task group level, a ship of his crippled in it and brought through), Bronze Star (Scale enemy
    //   warships of 2,500 t or more, or submarines, sunk), Commendation (won with losses under a fifth of the enemy's, 2 x Scale of the enemy's
    //   units destroyed), Achievement Medal (4 x Scale aircraft shot down without a loss, or 2 x Scale merchants sunk); plus the Combat Action
    //   Ribbon for his first battle, a unit award to his task forces in it with a Navy Cross (Presidential Unit Citation), Distinguished Service
    //   Medal or Silver Star (Navy Unit Commendation) or Bronze Star (Meritorious Unit Commendation), and each ally's award for a battle won
    //   alongside its forces (once a week an ally; its higher award with a Silver Star deed or more);
    // - a base taken by his side with his command there (a task force of his within CaptureNm, or the base in his sector or above; from Fleet
    //   level only a port): the Distinguished Service Medal, and the Navy Unit Commendation to his task forces there;
    // - the enemy's lane shipping his command sinks (LaneAttrition's attacks): an Achievement Medal each RaidTonnes x Scale;
    // - time (Tick): the service ribbon every ServiceDays in the theatre (at sea, for a task force post); the Meritorious Service Medal for
    //   MeritDays engaged (MeritBattles battles of his at least) without a ship of his command lost.
    // (Allied battle AI, package 4) The kills a deed counts are his units' alone (Credit); in a played battle with an allied side, a kill the
    // game credits to the allies is never his (Weights). Who won, and the side's renown and points, are the battle's, shared with them.
    // Each award is kept (State/ServiceRecord), told as a fast-forward stop (always: FastForwardStop.Award) and comes up as its citation (UI).
    // Its points are his promotion points (Points); M1b turns them into promotion (PromotionPoints, a provisional table). In Theatre Commander
    // awards are given all the same (role-play and record) and change nothing: renown and the catalogue's tiers stay as they were.
    internal static class Awards
    {
        public const double DestroyerTonnes = 2500, CaptureNm = 60, RaidTonnes = 20000;
        public const double NavyCrossOdds = 2.0, SilverStarOdds = 1.25, CommendationShare = 0.2, CrippledDamage = 0.5;
        public const int ServiceDays = 7, MeritDays = 4, MeritBattles = 2, AllyDays = 7, HeldDays = 3;

        // ((The brief: "a provisional threshold table paced to about one promotion per 5 game days, documented, which M1b will tune") The
        // promotion points (the sum of his awards') each rank of campaign.json "ranks" needs, from Captain (0) to Fleet Admiral: about 50 points
        // a rank at first (a Captain's task force fighting a battle a day or so: a Combat Action Ribbon, a Bronze Star and a Meritorious Unit
        // Commendation or two, a Commendation, a service ribbon in 5 days), rising as the higher posts' deeds are scaled up.
        // ((Rework M1b: about one promotion per 5 game days, Sim/Promotions) Re-tuned to 60 / 80 / 100 / 120 / 140 a rank.
        // An active player earns about 12 points a day as a Captain (a battle a day or so: half of them a Bronze Star with its Meritorious Unit
        // Commendation, 17, or a Commendation, 8; the Meritorious Service Medal, 15, every 4 days without a loss; the Combat Action Ribbon, a
        // service ribbon a week, an ally's award now and then), and about 4 more a day at each step up: a bigger command fights more battles,
        // each still giving one personal medal at most, its deeds scaled up (Scale) so a smaller share of them earn one. 5 days a rank (M1b's
        // 60, 80, 100, 120, 140), the Theatre (Admiral) in about 20 days and Fleet Admiral in 25, inside a 25-30 day war. Tuned in testing.
        // ((Rework G4: the old steps, 30 points added to each) With orders paying +10/+25 now, each step 30 longer:
        // 90 / 110 / 130 / 150 / 170.)
        // ((1.0.1: x2 from 150, x2.5 from fleet to theatre, the last x1.2; multipliers only, no step added) The first step,
        // to the one-star, FirstPromotionStep (150); each after it the one before times its growth (PromotionGrowth by the rank it reaches): x2
        // to Rear Admiral (300), x2 to Vice Admiral (600), x2.5 from Vice Admiral (a fleet) to Admiral (the theatre: 1500), x1.2 to Fleet Admiral
        // (1800), and past the ladder x1.2 a step (LastGrowth). The thresholds 0, 150, 450, 1050, 2550, 4350 (Step). A save in progress keeps
        // its points: it simply needs the new threshold.)
        // ((1.0.4: the player reaches fleet command relatively fast and then the theatre more slowly; 120 simulated Career wars
        // had the first star about day 24, the second day 42, Vice Admiral day 68 in half the wars, Admiral day 91
        // in 7 of 120, Fleet Admiral never; fleet command now comes around day 30, the top thresholds lowered to 1,800 and 3,200) The steps are fixed figures now, no
        // longer a first step and its growths: 75, 100 and 125 to the one-star, the two-star and Vice Admiral (the thresholds 75, 175,
        // 300), then 1,500 to Admiral (1,800) and 1,400 to Fleet Admiral (3,200); past the ladder x LastGrowth a step. The thresholds 0,
        // 75, 175, 300, 1800, 3200. A save in progress keeps its points: it simply needs the new threshold (a promotion its points
        // already cover is offered once its days in the rank are served). The requests' tiers open at the same points (AdmiraltyRequests).)
        private static readonly int[] PromotionSteps = { 75, 100, 125, 1500, 1400 };
        public const double LastGrowth = 1.2;

        // The points from rank `rank - 1` to `rank` (1 up; past the table x LastGrowth a step).
        public static int Step(int rank)
        {
            if (rank <= 0)
                return 0;
            if (rank <= PromotionSteps.Length)
                return PromotionSteps[rank - 1];
            double step = PromotionSteps[PromotionSteps.Length - 1];
            for (int r = PromotionSteps.Length + 1; r <= rank; r++)
                step *= LastGrowth;
            return (int)Math.Round(step, MidpointRounding.AwayFromZero);
        }

        public static readonly int[] PromotionPoints = Enumerable.Range(0, 6).Select(r => Enumerable.Range(1, r).Sum(Step)).ToArray();

        // Whether awards are given: in Career, and in Theatre Commander for a commander made on the setup screen; not in an older
        // save (its commander a default, no background: it plays as before).
        public static bool On(CampaignState state) =>
            state?.Service != null && (Career.On(state) || state.Player != null && state.Player.Background != PlayerCommander.NoBackground);

        // --- The size of his command ------------------------------------------------------------------------------------------

        // His post's level: Career's node, the Theatre in Theatre Commander, a task force before a post is given.
        public static CommandLevel LevelOf(CampaignState state)
        {
            if (!Career.On(state))
                return CommandLevel.Theatre;
            return Career.PlayerNode(state)?.Level ?? CommandLevel.TaskForce;
        }

        // (The brief: "define the scale: e.g. a Captain's TF vs a sector") What a deed must weigh: a task force or an air base 1, a task group 2,
        // a sector 3, a fleet 4, the Theatre 6.
        public static int Scale(CommandLevel level) => level switch
        {
            CommandLevel.TaskGroup => 2,
            CommandLevel.Sector => 3,
            CommandLevel.Fleet => 4,
            CommandLevel.Theatre => 6,
            _ => 1,
        };

        // The capital ships a Navy Cross needs sunk in one battle: one up to a sector, two above.
        public static int CapitalsFor(int scale) => scale >= 4 ? 2 : 1;

        // --- A battle ---------------------------------------------------------------------------------------------------------

        // What a battle came to, for the rules (Facts), from the plan as it was before its losses were applied (Before) and after.
        internal sealed class Snapshot
        {
            public BattlePlan Plan;
            public readonly HashSet<string> His = new HashSet<string>();
            public readonly Dictionary<string, double> Damage = new Dictionary<string, double>();
            public string HeldBase;
            // ((Credit only kills by his units) What each unit fired (by tag), for whose the kills were (Credit).
            public IReadOnlyDictionary<string, Dictionary<string, int>> Fired;
            // ((1.0.1, medals) His command's fields in it (their tags), when each one's runway was
            // out until before it, and its strike window and that window's strikes then: a field of his destroyed, or hit in it (its runway out
            // longer after, or a strike more in its window, a hit on a runway out longer already too), is his command hit.)
            public readonly List<(string Tag, string BaseId, DateTime RunwayOut, BaseStrikeWindow Window, int Strikes)> Fields = new List<(string, string, DateTime, BaseStrikeWindow, int)>();
            // ((1.0.1 package 5: points to buy, not promotion points; his service record stays his whole command's) The
            // part of His he runs himself (HisOwn), its fields and its held base: what his awards read (Own()). His (all of his post's) keeps his
            // record: battles, won and lost, ships sunk and lost, the no-loss run.
            public readonly HashSet<string> Mine = new HashSet<string>();
            public readonly HashSet<string> MineFields = new HashSet<string>();
            public bool MineHeld;

            // The snapshot of his own units alone (the same when they are all his own).
            public Snapshot Own()
            {
                if (Mine.Count == His.Count && MineFields.Count == Fields.Count && (MineHeld || HeldBase == null))
                    return this;
                var own = new Snapshot { Plan = Plan, Fired = Fired, HeldBase = MineHeld ? HeldBase : null, MineHeld = MineHeld };
                foreach (string tag in Mine)
                {
                    own.His.Add(tag);
                    own.Mine.Add(tag);
                    if (Damage.TryGetValue(tag, out double damage))
                        own.Damage[tag] = damage;
                }
                foreach (var field in Fields.Where(f => MineFields.Contains(f.Tag)))
                {
                    own.Fields.Add(field);
                    own.MineFields.Add(field.Tag);
                }
                return own;
            }
        }

        // Before a battle's losses are applied (Battles.Applying): his units in it, his ships' damage, a base of his command under a landing, what
        // each unit fired. ((1.0.1 package 5) And which of them he runs himself: Snapshot.Mine.)
        public static Snapshot Before(CampaignState state, BattlePlan plan, IReadOnlyDictionary<string, Dictionary<string, int>> fired = null)
        {
            var snapshot = new Snapshot { Plan = plan, Fired = fired };
            if (!On(state) || plan == null)
                return snapshot;
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId == state.PlayerSideId && His(state, u)))
            {
                snapshot.His.Add(unit.Tag);
                if (HisOwn(state, unit))
                    snapshot.Mine.Add(unit.Tag);
                if (unit.Hull != null && unit.Kind is BattleUnitKind.Ship or BattleUnitKind.Submarine)
                    snapshot.Damage[unit.Tag] = unit.Hull.Damage;
            }
            foreach (BattleUnit field in plan.Units.Where(u => u.Kind == BattleUnitKind.Field && u.SideId == state.PlayerSideId && u.BaseId != null && Career.CommandsBase(state, u.BaseId)))
            {
                // (And its strike window (BattleFields.RunwayOut counts a hit there even when the runway is out
                // longer already: its end then unchanged).)
                state.StrikesTaken.TryGetValue(StrikeKey(state, field.BaseId), out BaseStrikeWindow window);
                snapshot.Fields.Add((field.Tag, field.BaseId, state.RunwayDamagedUntil.TryGetValue(field.BaseId, out DateTime until) ? until : default, window, window?.Strikes ?? 0));
                if (OwnBase(state, field.BaseId))
                    snapshot.MineFields.Add(field.Tag);
            }
            Landing landing = plan.Engagement?.Landing;
            if (landing != null && !state.IsPlayerSide(landing.AttackerSideId) && Career.CommandsBase(state, landing.BaseId))
            {
                snapshot.HeldBase = landing.BaseId;
                snapshot.MineHeld = OwnBase(state, landing.BaseId);
            }
            return snapshot;
        }

        // ((1.0.1 package 5, HisOwn's rule) A base of his command he runs himself (not on Automatic); a task force of his command not left to
        // its commander. Theatre Commander, a Career before its post: every one of his side's.)
        internal static bool OwnBase(CampaignState state, string baseId) =>
            Career.CommandsBase(state, baseId) && (state.Command == null || !state.Command.HasPost || !state.Command.Automatic(state.Command.NodeOfBase(baseId)));

        internal static bool OwnGroup(CampaignState state, TaskForce group) =>
            Career.Commands(state, group) && (state.Command == null || !state.Command.HasPost || !state.Command.Automatic(group.Id));

        // ((1.0.1, medals, as BattleSession.IsShot) Fired at someone: a missile, torpedo, anti-submarine weapon, bomb, rocket or
        // gun round; never a sonobuoy, a countermeasure (decoys, noisemakers, chaff, flares) nor the rest (a drop tank). A key the catalogue
        // doesn't know (or none to ask): a shot, as the readback lists weapons.)
        internal static bool Shot(IUnitCatalog catalog, string key)
        {
            WeaponSpec spec;
            try
            {
                spec = catalog?.Weapon(key);
            }
            catch (Exception)
            {
                spec = null;
            }
            return spec == null || spec.Category is AmmoCategory.Missile or AmmoCategory.Torpedo or AmmoCategory.AntiSubmarine or AmmoCategory.Bomb or AmmoCategory.Rocket or AmmoCategory.Gun;
        }

        // A base's strike window's key (BaseStrikes.Window's: its port's for a field colocated with one).
        private static string StrikeKey(CampaignState state, string baseId) => state.Base(baseId) is BaseDefinition b ? (state.Definition.ColocatedPort(b) ?? b).id : baseId;

        // A unit of the player's side in his command: its task force, its flight, its squadron's base, its base (units ashore).
        // ((1.0.1 package 5: in Career the rewards of the AI under him count as well, as points to buy, not promotion
        // points) Of those, the ones he runs himself: not a task force left to its commander (Automatic), a flight a commander flies, nor a base's
        // aircraft on Automatic. The others' battles pay him their points (Career.Earns reads His) and count in his service record (the record
        // is neither), but bring him no award, so no promotion points.
        internal static bool HisOwn(CampaignState state, BattleUnit unit)
        {
            if (!His(state, unit))
                return false;
            CommandTree tree = state.Command;
            if (tree == null || !tree.HasPost)
                return true;
            if (unit.TaskForce != null)
                return !tree.Automatic(unit.TaskForce.Id);
            if (unit.Flight != null)
                return !tree.Flies(unit.Flight.Id);
            string baseId = unit.Squadron?.BaseId ?? unit.BaseId;
            return baseId == null || !tree.Automatic(tree.NodeOfBase(baseId));
        }

        internal static bool His(CampaignState state, BattleUnit unit) =>
            unit.Kind != BattleUnitKind.Field
            && (unit.TaskForce != null ? Career.Commands(state, unit.TaskForce)
                : unit.Flight != null ? Career.Commands(state, unit.Flight)
                : unit.Squadron != null ? Career.CommandsSquadron(state, unit.Squadron)
                : unit.BaseId != null && Career.CommandsBase(state, unit.BaseId));

        // The figures the rules read.
        internal sealed class Facts
        {
            public bool Won, Survived = true;
            // (The battle lost: its report's outcome a defeat.)
            public bool Lost;
            public int CapitalsSunk, WarshipsSunk, MerchantsSunk, AircraftDowned, EnemyLost, OurShipsLost, OurAircraftLost;
            public double OurStrength, TheirStrength, OurValueLost, TheirValueLost;
            public string CapitalName, CrippledName, HeldBase;
            public bool FirstBattle;
            // ((1.0.1, medals: fired, hit or lost) His command was in action in it: a unit of his fired, was hit or was
            // lost. The Combat Action Ribbon, the base held and the allied awards need it.)
            public bool InAction;
            // ((Rework SAR) The survivors his command picked up in it (own aircrew, own ship survivors and the enemy's alike), and
            // whether one pick-up of his was under fire (Rescues.UnderFireNm).)
            public int Rescued;
            public bool RescuedUnderFire;
        }

        // A deed: the award earned and what for (the citation's last words: "the enemy carrier Minsk sunk").
        internal sealed class Deed
        {
            public string AwardId, What;
        }

        // (The personal decoration a battle earns, the highest only (null: none), against `scale`.
        public static Deed Judge(Facts f, int scale)
        {
            int capitals = CapitalsFor(scale);
            if (f.CapitalsSunk >= capitals)
                return new Deed { AwardId = AwardBook.Ids.NavyCross, What = f.CapitalsSunk == 1 && f.CapitalName != null ? $"the enemy's {f.CapitalName} sunk" : $"{f.CapitalsSunk} enemy capital ships sunk" };
            bool odds = f.Won && f.EnemyLost >= scale && f.OurStrength > 0;
            if (odds && f.TheirStrength >= NavyCrossOdds * f.OurStrength)
                return new Deed { AwardId = AwardBook.Ids.NavyCross, What = $"victory against a force {f.TheirStrength / f.OurStrength:0.#} times as strong" };
            if (f.HeldBase != null && f.Won && f.InAction)
                return new Deed { AwardId = AwardBook.Ids.DistinguishedService, What = $"{f.HeldBase} held against an enemy landing" };
            if (odds && f.TheirStrength >= SilverStarOdds * f.OurStrength)
                return new Deed { AwardId = AwardBook.Ids.SilverStar, What = $"victory against a force {f.TheirStrength / f.OurStrength:0.#} times as strong" };
            // (Only in a victory or a draw: a ship crippled in a defeat earns nothing by itself.)
            if (f.CrippledName != null && scale <= 2 && !f.Lost)
                return new Deed { AwardId = AwardBook.Ids.SilverStar, What = $"{f.CrippledName}, crippled in action, brought through" };
            if (f.WarshipsSunk >= scale)
                return new Deed { AwardId = AwardBook.Ids.BronzeStar, What = f.WarshipsSunk == 1 ? "an enemy warship sunk" : $"{f.WarshipsSunk} enemy warships sunk" };
            if (f.Won && f.TheirValueLost > 0 && f.OurValueLost < CommendationShare * f.TheirValueLost && f.EnemyLost >= 2 * scale)
                return new Deed { AwardId = AwardBook.Ids.Commendation, What = $"victory at small cost: {f.EnemyLost} enemy units destroyed" };
            if (f.AircraftDowned >= 4 * scale && f.OurAircraftLost == 0)
                return new Deed { AwardId = AwardBook.Ids.Achievement, What = $"{f.AircraftDowned} enemy aircraft shot down without loss" };
            if (f.MerchantsSunk >= 2 * scale)
                return new Deed { AwardId = AwardBook.Ids.Achievement, What = $"{f.MerchantsSunk} enemy merchant ships sunk" };
            // ((Rework SAR: a citation at Air Medal / Navy Achievement Medal level, only for 40 or more rescued, or
            // the player would have hundreds; the one medal per battle rule holds) The lowest rung: the Achievement Medal for
            // Rescues.CitationRescued (40) or more picked up by his command in the battle, only when no other deed of it earned a medal (any other
            // is higher, or the Achievement Medal already). A pick-up under fire earns nothing by itself: it is only named in the wording. Not
            // scaled by the command's size: a rescue is the same deed for a task force and a fleet.
            if (f.Rescued >= Rescues.CitationRescued)
                return new Deed
                {
                    AwardId = AwardBook.Ids.Achievement,
                    What = f.RescuedUnderFire ? $"{Rescues.Survivors(f.Rescued)} rescued under fire" : $"{Rescues.Survivors(f.Rescued)} rescued from the sea",
                };
            return null;
        }

        // (An air strike of his: a capital ship sunk, the Navy Cross; Scale warships (submarines too), the Bronze Star; else none.)
        public static Deed JudgeStrike(Facts f, int scale)
        {
            if (f.CapitalsSunk >= CapitalsFor(scale))
                return new Deed { AwardId = AwardBook.Ids.NavyCross, What = f.CapitalsSunk == 1 && f.CapitalName != null ? $"the enemy's {f.CapitalName} sunk" : $"{f.CapitalsSunk} enemy capital ships sunk" };
            if (f.WarshipsSunk >= scale)
                return new Deed { AwardId = AwardBook.Ids.BronzeStar, What = f.WarshipsSunk == 1 ? "an enemy warship sunk" : $"{f.WarshipsSunk} enemy warships sunk" };
            return null;
        }

        // ((Credit only kills by his units; a kill whose shooter is unknown is not credited) The share of the enemy's
        // losses of each kind credited to his units: all of them when every unit of his side in it was his; else as the campaign recap shares
        // kills out (Recaps.CreditByKind: by the rounds each fired that fit the kind), his units against the others; none without what was fired.
        // ((Allied battle AI, package 4) `among`: the units of his side that may have made these kills (null: every one), both for "every one
        // was his" and for the shooters: Weights asks it of the player's own taskforce's kills alone, the allies left out.)
        internal static Dictionary<RecapKind, double> Credit(IUnitCatalog catalog, BattlePlan plan, string player, Snapshot before, IEnumerable<BattleUnit> enemyLost,
                                                             Func<BattleUnit, bool> among = null)
        {
            var share = Enum.GetValues(typeof(RecapKind)).Cast<RecapKind>().ToDictionary(k => k, k => 0.0);
            if (plan.Units.Where(u => u.SideId == player && u.Kind != BattleUnitKind.Field && (among == null || among(u))).All(u => before.His.Contains(u.Tag)))
            {
                foreach (RecapKind kind in share.Keys.ToList())
                    share[kind] = 1;
                return share;
            }
            if (before.Fired == null || catalog == null)
                return share;
            var kills = enemyLost.GroupBy(Recaps.KindOf).ToDictionary(g => g.Key, g => g.Count());
            var units = plan.Units.GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            var shooters = new Dictionary<string, Dictionary<string, int>>();
            var byBoat = new HashSet<(string, string)>();
            // ((1.0.3, B12) A ship's own helicopters' rounds as hers, never twice: Recaps.WithDeck.)
            foreach (var entry in Recaps.WithDeck(before.Fired, plan))
            {
                if (!units.TryGetValue(entry.Key, out BattleUnit unit) || unit.SideId != player || among != null && !among(unit))
                    continue;
                string who = before.His.Contains(unit.Tag) ? "his" : "other";
                if (!shooters.TryGetValue(who, out Dictionary<string, int> rounds))
                    shooters[who] = rounds = new Dictionary<string, int>();
                foreach (var shot in entry.Value.Where(s => s.Value > 0))
                {
                    rounds[shot.Key] = (rounds.TryGetValue(shot.Key, out int had) ? had : 0) + shot.Value;
                    if (unit.Kind == BattleUnitKind.Submarine)
                        byBoat.Add((who, shot.Key));
                }
            }
            foreach (var (kind, of) in Recaps.CreditByKind(catalog, kills, shooters, byBoat))
                share[kind] = kills.TryGetValue(kind, out int n) && n > 0 && of.TryGetValue("his", out int his) ? (double)his / n : 0;
            return share;
        }

        // ((Allied battle AI, package 4: the allies' kills do not count for the player's medals and service
        // record; the battle is won or lost together) The share of each enemy unit destroyed credited to him, in a played battle with an allied
        // side, by whom the game credits its kill to (BattlePlan.KilledByAllies, read in the battle: Game/Battle/BattleSession.Credit):
        // - the allied side's kill: none of it, whatever his units fired;
        // - the player's own taskforce's: shared as Credit shares, among the units of that taskforce alone (not allied: his own, and the few of
        //   another command that are his for the battle, BattleSides.Mark's rules 2 and 3), so all of it when they are all his;
        // - no one known (an aircraft that fell without a hit, a unit lost after the battle was left, as the rest was fought on): by the rounds
        //   fired as before, every unit of his side counted, the allies' rounds as another's, but (shared over those
        //   losses alone: the kills the game credited to a side are not shared out a second time, so an ally's kill beside one no one knows of
        //   never makes a whole ship of his by rounding).
        // Null without one (BattleSides.KillSides: no list read, or no allied unit in the plan): the caller's Credit over every loss, exactly as
        // before. Who won, the side's renown and points are the report's (Scoring), never this.
        internal static Func<BattleUnit, double> Weights(IUnitCatalog catalog, BattlePlan plan, string player, Snapshot before, IReadOnlyCollection<BattleUnit> enemyLost)
        {
            IReadOnlyDictionary<string, bool> by = BattleSides.KillSides(plan);
            if (by == null)
                return null;
            Dictionary<RecapKind, double> own = Credit(catalog, plan, player, before, enemyLost.Where(u => by.TryGetValue(u.Tag, out bool allies) && !allies), u => !u.Allied);
            Dictionary<RecapKind, double> unknown = Credit(catalog, plan, player, before, enemyLost.Where(u => !by.ContainsKey(u.Tag)));
            return u => !by.TryGetValue(u.Tag, out bool allies) ? unknown[Recaps.KindOf(u)] : allies ? 0 : own[Recaps.KindOf(u)];
        }

        // The unit award that goes with a personal one (null: none).
        public static string UnitAwardFor(string personal) => personal switch
        {
            AwardBook.Ids.NavyCross => AwardBook.Ids.PresidentialUnit,
            AwardBook.Ids.DistinguishedService or AwardBook.Ids.SilverStar => AwardBook.Ids.NavyUnit,
            AwardBook.Ids.BronzeStar => AwardBook.Ids.MeritoriousUnit,
            _ => null,
        };

        // A battle or an air strike applied (Battles.Fought): his command's record, and its awards (none for a battle outside his command, nor for
        // an air strike). `before`: the snapshot taken before its losses (null: taken now, an air strike's). Returns the awards given.
        public static List<Award> AfterBattle(CampaignState state, IUnitCatalog catalog, BattlePlan plan, ICollection<string> destroyed, Snapshot before)
        {
            var given = new List<Award>();
            if (!On(state) || plan == null || destroyed == null)
                return given;
            before ??= Before(state, plan);
            if (before.His.Count == 0)
                return given;
            ServiceRecord record = state.Service;
            string player = state.PlayerSideId;
            BattleReport report = plan.Engagement == null ? null : state.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id);
            bool strike = report == null || report.IsStrike;
            List<BattleUnit> lost = plan.Units.Where(u => destroyed.Contains(u.Tag)).ToList();
            List<BattleUnit> enemyLost = lost.Where(u => u.SideId != player && u.Kind != BattleUnitKind.Field).ToList();
            bool IsShip(BattleUnit u) => u.Kind is BattleUnitKind.Ship or BattleUnitKind.Submarine;
            ShipSpec Spec(BattleUnit u)
            {
                try
                {
                    return catalog?.Ship(u.UnitIni);
                }
                catch (Exception)
                {
                    return null;
                }
            }

            // ((1.0.1 package 5: points to buy, not promotion points; the record is neither) The figures read over a
            // snapshot: his whole command's for his service record, his own units' (Snapshot.Own) for his awards.
            (Facts Facts, Func<IReadOnlyCollection<BattleUnit>, RecapKind, int> Credited) Measure(Snapshot before)
            {
            List<BattleUnit> hisLost = lost.Where(u => before.His.Contains(u.Tag)).ToList();
            var facts = new Facts
            {
                Won = report?.Outcome == "Victory",
                Lost = report?.Outcome == "Defeat",
                // (Not for a record begun in a war already under way: an older save's, Open.)
                // ((1.0.1, medals) His command's first action: the first battle it was in action in (InAction, below), no ribbon yet; a battle
                // before it where it did nothing doesn't use it up.)
                FirstBattle = !record.Inherited && !strike && !record.Awards.Any(a => a.AwardId == AwardBook.Ids.CombatAction),
                OurShipsLost = hisLost.Count(IsShip),
                OurAircraftLost = hisLost.Count(u => u.Kind == BattleUnitKind.Aircraft),
                OurValueLost = report?.Player?.ValueLost ?? 0,
                TheirValueLost = report?.Enemy?.ValueLost ?? 0,
            };
            // ((Credit only kills by his units) The enemy's losses counted by kind, then his units' share of each (Credit).
            var capitals = new List<BattleUnit>();
            var shipWarships = new List<BattleUnit>();
            var subs = new List<BattleUnit>();
            var merchants = new List<BattleUnit>();
            foreach (BattleUnit unit in enemyLost.Where(IsShip))
            {
                ShipSpec spec = Spec(unit);
                if (spec != null && spec.Merchant)
                {
                    merchants.Add(unit);
                    continue;
                }
                if (spec != null && !Scoring.Combatant(catalog, unit))
                    continue;
                bool capital = spec != null && (spec.HasRole("Carrier") || spec.HasRole("CVS") || spec.DisplacementT >= AI.Commander.CapitalTonnes);
                if (capital)
                    capitals.Add(unit);
                if (unit.Kind == BattleUnitKind.Submarine)
                    subs.Add(unit);
                else if (capital || spec == null || spec.DisplacementT >= DestroyerTonnes)
                    shipWarships.Add(unit);
            }
            Dictionary<RecapKind, double> credit = Credit(catalog, plan, player, before, enemyLost);
            // ((Allied battle AI, package 4) With an allied side, each unit by whom the game credits its kill to (Weights: an ally's kill none of
            // it); without one (null) the count of a kind by its share, as before.)
            Func<BattleUnit, double> weight = Weights(catalog, plan, player, before, enemyLost);
            int Credited(IReadOnlyCollection<BattleUnit> units, RecapKind kind) =>
                (int)Math.Round(weight == null ? units.Count * credit[kind] : units.Sum(weight), MidpointRounding.AwayFromZero);
            facts.CapitalsSunk = Credited(capitals, RecapKind.Ship);
            // (The first capital ship credited to him at all: with an allied side, not one the allies sank.)
            BattleUnit named = capitals.FirstOrDefault(u => weight == null || weight(u) > 0);
            facts.CapitalName = facts.CapitalsSunk > 0 && named != null ? named.Hull?.Name ?? catalog.DisplayName(named.UnitIni) : null;
            facts.WarshipsSunk = Credited(shipWarships, RecapKind.Ship) + Credited(subs, RecapKind.Submarine);
            facts.MerchantsSunk = Credited(merchants, RecapKind.Ship);
            facts.AircraftDowned = Credited(enemyLost.Where(u => u.Kind == BattleUnitKind.Aircraft).ToList(), RecapKind.Aircraft);
            facts.EnemyLost = enemyLost.GroupBy(Recaps.KindOf).Sum(g => Credited(g.ToList(), g.Key));
            // ((1.0.1, medals: fired, hit or lost) A unit of his fired (Snapshot.Fired, played and auto-resolved alike; a kill
            // credited to him is fire too), a ship or submarine of his was damaged more than before, or a unit of his was lost.)
            // (A shot only: never a sonobuoy, a decoy, chaff or flares, a drop tank (Shot). A field of his hit or
            // destroyed in it is his command hit; his units ashore lost count as lost.)
            facts.InAction = hisLost.Count > 0 || facts.EnemyLost > 0
                             || before.Fired != null && before.His.Any(tag => before.Fired.TryGetValue(tag, out Dictionary<string, int> rounds) && rounds.Any(r => r.Value > 0 && Shot(catalog, r.Key)))
                             || plan.Units.Any(u => before.His.Contains(u.Tag) && u.Hull != null && before.Damage.TryGetValue(u.Tag, out double was) && u.Hull.Damage > was + 1e-9)
                             || before.Fields.Any(f => destroyed.Contains(f.Tag) || state.RunwayDamagedUntil.TryGetValue(f.BaseId, out DateTime until) && until > f.RunwayOut
                                                       || state.StrikesTaken.TryGetValue(StrikeKey(state, f.BaseId), out BaseStrikeWindow w) && (ReferenceEquals(w, f.Window) ? w.Strikes > f.Strikes : w.Strikes > 0));
            double Strength(IEnumerable<BattleUnit> units) => units.Where(u => u.Kind != BattleUnitKind.Field).Sum(u =>
            {
                try
                {
                    return Scoring.ValueOf(catalog, u);
                }
                catch (Exception)
                {
                    return 0;
                }
            });
            facts.OurStrength = Strength(plan.Units.Where(u => u.SideId == player));
            facts.TheirStrength = Strength(plan.Units.Where(u => u.SideId != player));
            foreach (BattleUnit unit in plan.Units.Where(u => before.His.Contains(u.Tag) && !destroyed.Contains(u.Tag) && u.Hull != null && before.Damage.ContainsKey(u.Tag)))
                if (before.Damage[unit.Tag] < CrippledDamage && unit.Hull.Damage >= CrippledDamage)
                {
                    facts.CrippledName = unit.Hull.Name;
                    break;
                }
            if (before.HeldBase != null && state.OwnerOf(before.HeldBase) == player && Due(record, "held:" + before.HeldBase, HeldDays, state.Now))
                facts.HeldBase = state.Base(before.HeldBase)?.name ?? before.HeldBase;
            return (facts, Credited);
            }

            var (facts, Credited) = Measure(before);
            // His record (a battle: counted; an air strike: its kills and losses only).
            if (!strike)
            {
                record.Battles++;
                if (facts.Won)
                    record.Won++;
                else if (report.Outcome == "Defeat")
                    record.Lost++;
                record.StreakBattles++;
            }
            record.ShipsSunk += Credited(enemyLost.Where(u => u.Kind == BattleUnitKind.Ship).ToList(), RecapKind.Ship)
                                + Credited(enemyLost.Where(u => u.Kind == BattleUnitKind.Submarine).ToList(), RecapKind.Submarine);
            record.AircraftDowned += facts.AircraftDowned;
            record.ShipsLost += facts.OurShipsLost;
            record.AircraftLost += facts.OurAircraftLost;
            if (facts.OurShipsLost > 0)
            {
                record.StreakFrom = state.Now;
                record.StreakBattles = 0;
            }
            // ((1.0.1 package 5) His awards from his own units alone: none of them in it (all left to their commanders), none; the record above
            // counted it all the same.)
            Snapshot own = before.Own();
            if (own.His.Count == 0 && own.HeldBase == null && own.Fields.Count == 0)
                return given;
            if (!ReferenceEquals(own, before))
                facts = Measure(own).Facts;
            before = own;
            // ((Rework SAR: only the player's own command's rescues give him award points, as Awards credits only
            // own kills) The survivors his command picked up in a played battle (Rescues.ByHim): a promotion point each Rescues.PerPoint, at most
            // Rescues.PromotionCap a battle (Credit), and the citation's facts for Judge. Not for an air strike (no rescue in it).)
            if (!strike)
            {
                var (rescued, underFire) = Rescues.ByHim(plan, player, before.His);
                facts.Rescued = rescued;
                facts.RescuedUnderFire = underFire;
                Rescues.Credit(state, rescued, report.Where);
            }
            int scale = Scale(LevelOf(state));
            // ((Sinkings judged on his own strikes) An air strike of his: a carrier or capital ship sunk, the Navy Cross; Scale
            // warships, the Bronze Star; no battle counted, no Combat Action Ribbon, no unit award.)
            if (strike)
            {
                if (JudgeStrike(facts, scale) is Deed struck)
                {
                    string place = report?.StrikeOn ?? report?.Where;
                    given.Add(Give(state, struck.AwardId, $"{struck.What} by an air strike{(place != null ? $" on {place}" : "")}", place, plan.Engagement?.Id ?? 0));
                }
                return given;
            }
            string where = report.Where != null ? $"in the battle {report.Where}" : "in battle";
            List<TaskForce> groups = plan.Units.Where(u => before.His.Contains(u.Tag) && u.TaskForce != null).Select(u => u.TaskForce).Distinct().ToList();
            Deed deed = Judge(facts, scale);
            if (deed != null)
            {
                given.Add(Give(state, deed.AwardId, $"{deed.What} {where}", report.Where, plan.Engagement.Id));
                if (deed.AwardId == AwardBook.Ids.DistinguishedService && before.HeldBase != null)
                    record.LastGiven["held:" + before.HeldBase] = state.Now;
                if (UnitAwardFor(deed.AwardId) is string unit && (groups.Count > 0 || LevelOf(state) == CommandLevel.Base))
                    given.Add(Give(state, unit, $"{deed.What} {where}", report.Where, plan.Engagement.Id, groups));
            }
            if (facts.FirstBattle && facts.InAction)
                given.Add(Give(state, AwardBook.Ids.CombatAction, $"his command's first action {where}", report.Where, plan.Engagement.Id));
            if (facts.Won && facts.InAction)
                given.AddRange(AlliedAwards(state, plan, deed, where, plan.Engagement.Id));
            return given;
        }

        // ((Allied awards: JMSDF cordon, Australian DSC, Mentioned in Dispatches, KMT order, for helping an ally's forces, 3-10) Each ally
        // nation whose forces fought on his side (its units, of a nation other than his own), once AllyDays an ally: its award (AwardBook
        // "allied"), its higher one with a Silver Star deed or more; a nation with none, the generic one in its navy's name.
        private static IEnumerable<Award> AlliedAwards(CampaignState state, BattlePlan plan, Deed deed, string where, int battle)
        {
            string own = PlayerCommander.Of(state)?.Nation;
            AwardBook book = Book(state);
            var nations = plan.Units.Where(u => u.SideId == state.PlayerSideId && u.Kind != BattleUnitKind.Field && u.Nation != null && own != null
                                                && !string.Equals(u.Nation, own, StringComparison.OrdinalIgnoreCase))
                .Select(u => u.Nation).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.Ordinal).ToList();
            bool high = deed != null && Book(state).Award(deed.AwardId)?.points >= Book(state).Award(AwardBook.Ids.SilverStar)?.points;
            foreach (string nation in nations)
            {
                if (!Due(state.Service, "ally:" + nation, AllyDays, state.Now))
                    continue;
                AlliedAward ally = book.AllyOf(nation);
                string id = ally == null ? AwardBook.AlliedGeneric : high && ally.higher != null ? ally.higher : ally.award;
                NavyDefinition navy = ally?.navy != null ? Commanders.Book(state).Navy(ally.navy) : Commanders.Book(state).NavyOfNation(nation);
                state.Service.LastGiven["ally:" + nation] = state.Now;
                yield return Give(state, id, $"distinguished service alongside {navy?.name ?? nation} forces {where}", null, battle, null, ally?.navy ?? navy?.id,
                    ally == null ? $"Commendation of the {navy?.name ?? nation}" : null);
            }
        }

        private static bool Due(ServiceRecord record, string key, int days, DateTime now) =>
            !record.LastGiven.TryGetValue(key, out DateTime last) || (now - last).TotalDays >= days;

        // --- Bases and lanes --------------------------------------------------------------------------------------------------

        // (Invasions.TakenFromTheSea: a landing's capture, never a land front's) A base his side's landing (`landing`) took with his command there:
        // the Distinguished Service Medal, the Navy Unit Commendation to his task forces within CaptureNm. His command is there when the landing
        // is his, a task force of his is within CaptureNm, or (a sector and above) the base is in his post. From Fleet level only a port counts.
        // (Never in Theatre Commander.)
        public static List<Award> Captured(CampaignState state, BaseDefinition target, string sideId, TaskForce landing)
        {
            var given = new List<Award>();
            if (!On(state) || !Career.On(state) || target == null || landing == null || !state.IsPlayerSide(sideId) || !state.IsPlayerSide(landing.SideId))
                return given;
            CommandLevel level = LevelOf(state);
            if (Scale(level) >= 4 && target.kind == BaseKind.AirBase)
                return given;
            GeoPoint at = state.Position(target);
            // ((1.0.1 package 5, HisOwn's rule) His own: task forces and bases he runs himself, not those left to their commanders.)
            List<TaskForce> near = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && OwnGroup(state, t)
                                                             && GeoPoint.DistanceNm(t.Position, at) <= CaptureNm).ToList();
            bool area = level is CommandLevel.Sector or CommandLevel.Fleet or CommandLevel.Theatre && OwnBase(state, target.id);
            if (near.Count == 0 && !area && !OwnGroup(state, landing))
                return given;
            string what = $"{target.name} taken";
            given.Add(Give(state, AwardBook.Ids.DistinguishedService, what, target.name, 0));
            if (near.Count > 0)
                given.Add(Give(state, AwardBook.Ids.NavyUnit, what, target.name, 0, near));
            return given;
        }

        // (LaneAttrition.Attacked) The enemy's lane shipping a group of his command sank: an Achievement Medal each RaidTonnes x Scale. (A raider
        // of his sunk in it: a ship lost in his record, the no-loss run begun again.)
        public static Award LaneAttack(CampaignState state, LaneAttack attack)
        {
            TaskForce attacker = attack?.Attacker;
            if (!On(state) || attacker == null || !state.IsPlayerSide(attacker.SideId) || !Career.Commands(state, attacker))
                return null;
            ServiceRecord record = state.Service;
            int sunk = attack.Destroyed == null || attack.Plan == null ? 0
                : attack.Plan.Units.Count(u => u.TaskForce == attacker && u.Kind is BattleUnitKind.Ship or BattleUnitKind.Submarine && attack.Destroyed.Contains(u.Tag));
            if (sunk > 0)
            {
                record.ShipsLost += sunk;
                record.StreakFrom = state.Now;
                record.StreakBattles = 0;
            }
            double tonnes = attack.Tonnes;
            if (!(tonnes > 0))
                return null;
            // ((1.0.1 package 5, HisOwn's rule) His record counts every raider of his command (above); the award only his own raids.)
            if (!OwnGroup(state, attacker))
                return null;
            record.RaidTonnes += tonnes;
            double need = RaidTonnes * Scale(LevelOf(state));
            if (record.RaidTonnes < need)
                return null;
            record.RaidTonnes -= need;
            return Give(state, AwardBook.Ids.Achievement, $"raids on the enemy's shipping, {need:N0} t sunk", null, 0);
        }

        // --- Time -------------------------------------------------------------------------------------------------------------

        // ((No Combat Action Ribbon for the first battle after loading an older save) The record opened (CampaignSim's
        // constructor): once, when it is first seen; begun in a war already under way (an older save, battles in its war record) it is Inherited.
        public static void Open(CampaignState state)
        {
            ServiceRecord record = state?.Service;
            if (record == null || record.Opened)
                return;
            record.Opened = true;
            record.Inherited = state.War.Battles > 0 || state.Reports.Count > 0;
        }

        // Each step (CampaignSim): his post's record (a new post opens a line in the service record), the service ribbon, the Meritorious Service
        // Medal.
        public static void Tick(CampaignState state)
        {
            if (!On(state))
                return;
            ServiceRecord record = state.Service;
            NotePost(state);
            if (record.Counted == default || record.Counted > state.Now)
            {
                record.Counted = state.Now;
                if (record.StreakFrom == default)
                    record.StreakFrom = state.Now;
                return;
            }
            double hours = (state.Now - record.Counted).TotalHours;
            record.Counted = state.Now;
            CommandNode post = Career.PlayerNode(state);
            bool counts = post?.Level != CommandLevel.TaskForce || state.TaskForces.FirstOrDefault(t => t.Id == post.MoverId) is TaskForce group && group.AtSea;
            if (counts)
                record.ServiceHours += hours;
            if (record.ServiceHours >= ServiceDays * 24)
            {
                record.ServiceHours -= ServiceDays * 24;
                int weeks = record.Awards.Count(a => a.AwardId == AwardBook.Ids.SeaService) + 1;
                Give(state, AwardBook.Ids.SeaService, post?.Level == CommandLevel.TaskForce ? $"{weeks * ServiceDays} days at sea in the theatre" : $"{weeks * ServiceDays} days of service in the theatre", null, 0);
            }
            if (record.StreakFrom == default)
                record.StreakFrom = state.Now;
            if ((state.Now - record.StreakFrom).TotalDays >= MeritDays && record.StreakBattles >= MeritBattles)
            {
                int battles = record.StreakBattles;
                double days = Math.Floor((state.Now - record.StreakFrom).TotalDays);
                record.StreakFrom = state.Now;
                record.StreakBattles = 0;
                Give(state, AwardBook.Ids.MeritoriousService, $"{days:0} days engaged, {battles} battles fought, without the loss of a ship", null, 0);
            }
        }

        // His post as it is now in the record: a line opened for a new one (its rank then), the last one closed.
        public static void NotePost(CampaignState state)
        {
            ServiceRecord record = state.Service;
            CommandNode node = Career.PlayerNode(state);
            int id = Career.On(state) ? node?.Id ?? 0 : -1;
            if (Career.On(state) && node == null)
                return;
            PostHeld open = record.Posts.LastOrDefault(p => p.To == null);
            if (open != null && open.NodeId == id)
                return;
            if (open != null)
                open.To = state.Now;
            record.Posts.Add(new PostHeld
            {
                NodeId = id,
                Name = node == null ? "The theatre" : Capital(Career.PostName(state, node)),
                Level = node?.Level ?? CommandLevel.Theatre,
                Rank = PlayerCommander.RankName(state),
                From = state.Now,
            });
        }

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        // --- M1b's hooks (promotion by medal points; relief: Sim/Promotions) -----------------------------------------------

        // A promotion (M1b): in the service record, its date and line ("Promoted Rear Admiral (lower half): a task group").
        public static void Promoted(CampaignState state, string text) =>
            state?.Service?.Events.Add(new ServiceEvent { At = state.Now, Kind = "promotion", Text = text });

        // A relief of command (M1b).
        public static void Relieved(CampaignState state, string text) =>
            state?.Service?.Events.Add(new ServiceEvent { At = state.Now, Kind = "relief", Text = text });

        // --- Giving -----------------------------------------------------------------------------------------------------------

        public static AwardBook Book(CampaignState state) => state?.Definition?.awards ?? AwardBook.Builtin;

        // ((Medals and ribbons carry a signature, the superior's) Who signs a citation: his
        // direct superior for the ribbons and lesser medals of his own navy (with his name under the pen); the office (the navy's signatory, a
        // pen alone, no name) for the top ones, the Navy Cross, the Distinguished Service Medal, the Silver Star and the Presidential Unit
        // Citation, and for an ally's award, which its own service signs.
        public static bool SuperiorSigns(AwardDefinition definition) =>
            definition != null && definition.kind != AwardBook.Allied
            && definition.id != AwardBook.Ids.NavyCross && definition.id != AwardBook.Ids.DistinguishedService && definition.id != AwardBook.Ids.SilverStar
            && definition.id != AwardBook.Ids.PresidentialUnit;

        // An award given now: its name in his navy, its points, the citation's wording, his title; kept, and told as a fast-forward stop (always).
        // `units`: the task forces a unit award goes to (none: his post's name). `navyId`/`name`: an ally's award's navy and (the generic one) name.
        public static Award Give(CampaignState state, string awardId, string what, string where, int battle, List<TaskForce> units = null, string navyId = null, string name = null)
        {
            AwardBook book = Book(state);
            AwardDefinition definition = book.Award(awardId) ?? throw new ArgumentException($"no award \"{awardId}\"");
            PlayerCharacter player = PlayerCommander.Of(state);
            string navy = navyId ?? player?.Navy;
            NavyAwards wording = book.NavyOrGeneric(navy);
            CommandNode post = Career.PlayerNode(state);
            string command = post == null ? "the theatre" : post.Level == CommandLevel.Theatre ? "the theatre" : post.Commander;
            var award = new Award
            {
                Id = state.Service.NextAwardId++,
                AwardId = definition.id,
                Kind = definition.kind,
                Name = name ?? book.NameIn(navy, definition),
                Points = definition.points,
                At = state.Now,
                Where = where,
                Battle = battle,
                Recipient = $"{PlayerCommander.RankName(state)} {player?.Name ?? PlayerCommander.Unnamed}",
                NavyId = navy,
                Issuer = wording.issuer,
                Issuance = wording.issuance,
                Signatory = wording.signatory,
            };
            // (The lesser ones signed by his direct superior, as he is now (SuperiorSigns).)
            if (SuperiorSigns(definition) && Career.SuperiorNode(state) is CommandNode over && Commanders.PersonOf(state, over) is CommanderPerson signer)
            {
                award.SignedBy = Commanders.Title(state, signer);
                award.SignedAs = $"Commander {over.Commander}{(over.Level == CommandLevel.Sector ? " sector" : "")}";
            }
            if (definition.kind == AwardBook.Unit)
            {
                foreach (TaskForce group in units ?? new List<TaskForce>())
                    award.UnitIds.Add(group.Id);
                award.UnitNames = units != null && units.Count > 0 ? string.Join(", ", units.Select(t => t.Name)) : command;
                award.Deed = $"{Opening(definition)}, {award.UnitNames}, {Date(state.Now)}: {what}.";
            }
            else
                award.Deed = $"{Opening(definition)} as commander of {command}, {Date(state.Now)}: {what}.";
            state.Service.Awards.Add(award);
            string to = definition.kind == AwardBook.Unit ? $" to {award.UnitNames}" : "";
            // ((1.0.1 package 7, item 4) Award windows off: the one line the player sees of it, its points and where it went,
            // and no fast-forward stop (the UI reads it at once and holds no clock: UI/CampaignUI.Career).)
            if (Quiet)
                state.Tell(state.PlayerSideId, $"Decorated: the {award.Name}{to}, +{award.Points} promotion points{PointsNow(state)}. It is in your Service Record.", MessageKind.Other, MessageLevel.Notice);
            else
                state.Tell(state.PlayerSideId, $"Decorated: the {award.Name}{to} ({what}).", MessageKind.Other, MessageLevel.Notice).Stops(FastForwardStop.Award, gain: true);
            return award;
        }

        // ((1.0.1 package 7, item 4) The Options' "Show award windows" unticked (Game/Session/ModOptions;
        // Plugin sets the reader): an award is told in one line, read at once, holds no clock and stops no fast-forward. Null (the tests): on.)
        public static Func<bool> WindowsOff;

        public static bool Quiet => WindowsOff?.Invoke() == true;

        // " (now 41 / 60)": his promotion points against the next offer's, as the citation's points line has them; "" outside Career or past the last.
        public static string PointsNow(CampaignState state) =>
            Career.On(state) && Next(state) is var (_, need) ? $" (now {Promotions.Figure(Promotions.Points(state))} / {Promotions.Figure(Promotions.NeedNow(state, need))})" : "";

        // The citation's opening words, by the award's tier (the US Navy's citations' formulas).
        private static string Opening(AwardDefinition definition) => definition.id switch
        {
            AwardBook.Ids.NavyCross => "For extraordinary heroism",
            AwardBook.Ids.DistinguishedService => "For exceptionally meritorious service",
            AwardBook.Ids.SilverStar => "For conspicuous gallantry and intrepidity in action",
            AwardBook.Ids.MeritoriousService => "For outstanding meritorious service",
            AwardBook.Ids.BronzeStar => "For heroic achievement",
            AwardBook.Ids.Commendation => "For meritorious achievement",
            AwardBook.Ids.Achievement => "For professional achievement",
            AwardBook.Ids.CombatAction => "For active participation in combat",
            AwardBook.Ids.SeaService => "For service in the theatre of operations",
            _ when definition.kind == AwardBook.Unit => "For outstanding heroism in action",
            _ => "For distinguished service",
        };

        public static string Date(DateTime at) => at.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

        // ((Rework M1g-2: the citation in the game's layout) The date in the service log's narrow column, with its year (a war may
        // cross New Year): "22 May 72".
        public static string ShortDate(DateTime at) => at.ToString("d MMM yy", CultureInfo.InvariantCulture);

        // ((Rework M1g-2) The citation's text under the game's "FOR": the deed without its opening "For", in capitals as the game types
        // its citations ("CONSPICUOUS GALLANTRY AND INTREPIDITY IN ACTION AS COMMANDER OF ...").
        public static string CitationBody(string deed)
        {
            string text = (deed ?? "").Trim();
            if (text.StartsWith("For ", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(4).TrimStart();
            return text.ToUpperInvariant();
        }

        // ((Rework M1g-2: the Career panel's "Service record" log) His record as one log, newest first: each award (its name, the task
        // forces a unit award went to, its points), each promotion or relief, each post taken up. At the same time the later entry first.
        public static List<ServiceLogEntry> Log(ServiceRecord record)
        {
            var entries = new List<ServiceLogEntry>();
            if (record == null)
                return entries;
            entries.AddRange(record.Posts.Select(p => new ServiceLogEntry { At = p.From, Kind = ServiceLogEntry.Post, Text = $"Took command: {p.Name}" }));
            entries.AddRange(record.Events.Select(e => new ServiceLogEntry { At = e.At, Kind = e.Kind ?? ServiceLogEntry.Event, Text = e.Text, Points = e.Points }));
            entries.AddRange(record.Awards.Select(a => new ServiceLogEntry
            {
                At = a.At, Kind = ServiceLogEntry.AwardKind, Text = a.Name + (a.Kind == AwardBook.Unit && !string.IsNullOrEmpty(a.UnitNames) ? $" (to {a.UnitNames})" : ""),
                Points = a.Points, Award = a,
            }));
            return entries.Select((e, i) => (e, i)).OrderByDescending(x => x.e.At).ThenByDescending(x => x.i).Select(x => x.e).ToList();
        }

        // ((Rework M1g-2: the service record's "Days in command") The whole days of his posts, the one he holds counted to now.
        public static int DaysInCommand(ServiceRecord record, DateTime now) =>
            (int)Math.Floor(record?.Posts.Sum(p => Math.Max(0, ((p.To ?? now) - p.From).TotalDays)) ?? 0);

        // ((Rework M1g-2: "next: <rank> x/y (+N today)") The promotion points his awards brought today (the game day he is in).
        // ((Rework SAR) And his rescues' points, ServiceEvent.Points.)
        public static int PointsToday(CampaignState state) =>
            (state?.Service?.Awards.Where(a => a.At.Date == state.Now.Date).Sum(a => a.Points) ?? 0)
            + (state?.Service?.Events.Where(e => e.At.Date == state.Now.Date).Sum(e => e.Points) ?? 0);

        // --- Reading ----------------------------------------------------------------------------------------------------------

        // ((Promotion points per medal) His promotion points: the sum of his awards'.
        public static int Points(CampaignState state) => state?.Service?.Points ?? 0;

        // The points the next rank needs (PromotionPoints), and its index; null at the top of the ladder.
        public static (int Rank, int Points)? Next(CampaignState state)
        {
            int rank = PlayerCommander.RankIndex(state), last = Math.Min(PromotionPoints.Length, Shipyards.RanksOf(state, state.PlayerSideId).Count) - 1;
            return rank >= last ? ((int, int)?)null : (rank + 1, Promotions.Threshold(state, rank + 1));
        }

        // ((Section 5's table) The post a rank brings: "a task group (2-3 task forces)".
        public static string PostOf(int rank) => Career.LevelOf(rank) switch
        {
            CommandLevel.TaskForce => "a task force",
            CommandLevel.TaskGroup => "a task group (2-3 task forces)",
            CommandLevel.Sector => "a sector: its task forces, bases and convoys",
            // (The shipyard is the theatre's alone.)
            CommandLevel.Fleet => "a fleet: several sectors, and the operations board",
            _ => rank >= 5 ? "the theatre and the shipyard, with its political choices" : "the theatre and the shipyard",
        };

        // The awards a task force received (its DETAILS panel): unit awards by its id, newest first.
        public static List<Award> UnitAwardsOf(CampaignState state, int moverId) =>
            state?.Service?.Awards.Where(a => a.Kind == AwardBook.Unit && a.UnitIds.Contains(moverId)).OrderByDescending(a => a.At).ToList() ?? new List<Award>();

        // The ribbon rack: one ribbon an award id (its count), in order of precedence.
        public static List<(AwardDefinition Definition, Award Latest, int Count)> Rack(CampaignState state)
        {
            AwardBook book = Book(state);
            return state.Service.Awards.GroupBy(a => a.AwardId)
                .Select(g => (Definition: book.Award(g.Key), Latest: g.OrderByDescending(a => a.At).First(), Count: g.Count()))
                .Where(x => x.Definition != null).OrderBy(x => x.Definition.precedence).ThenBy(x => x.Definition.id, StringComparer.Ordinal).ToList();
        }

        // The citation read (the pop-up closed).
        public static void Read(CampaignState state, Award award)
        {
            if (award != null)
                award.Shown = true;
        }
    }
}

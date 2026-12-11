using System;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((Rework P8, package T: the commander shapes the style; the group's commander, else
    // the area's admiral) The game master's style at a choice point: same strength and same chances, different choices. A bold admiral opens with
    // combined attacks and air raids, a careful one shadows the player and waits ahead on his route, a submariner sends boats.
    // - WHOSE: a big group (EnemyCommanders.Big) with a commander of its own acts in his style; anything else (submarines, small groups, a move
    //   made before any group exists) follows the admiral of the sea area: the sector's Rear Admiral (post "sector:<side>:<sector id>"), with that
    //   post vacant or his traits giving no style the fleet's Vice Admiral ("fleet:<fleet id>", SectorDefinition.FleetOf), with neither None:
    //   today's seeded choice. Only for a side the game master runs (Cast.GameMasterSide); the player's side and the classic AI have none.
    // - FROM HIS TRAITS (data: traits.json's "style", a proposed map): Submariner (enemy-only) first; else his personality traits in their
    //   saved order, the first that gives a style
    //   decides; a flaw counts only when no personality trait gives one (CommanderPerson's own lists, never CommanderTraits, which reads the
    //   player's command tree).
    // - WHAT IT CHANGES: only what a roll that ALREADY fired does (Commander.SendToShare, Rhythm.Draw, Rhythm.Answered, Rhythm.CounterOf,
    //   Commander.KnownGroups, EnemyLandings.DecideDistraction): no new roll, no number moves, the order and count of rolls untouched, no timing.
    // - COST: a few lookups, only when a roll has fired; nothing per step, nothing cached, all from saved state (a reload replays the same).
    internal static class EnemyStyle
    {
        internal enum Kind
        {
            None,
            Bold,
            Careful,
            Submariner,
        }

        // (traits.json's "style" values.)
        public const string BoldKey = "bold", CarefulKey = "careful", SubmarinerKey = "submariner";

        // (The tests' switch: their rule-off demonstrations and the long run's comparison with styles off. Always on in the game.)
        internal static bool Enabled = true;

        // ((Rework P8, package L, the long run's tally: "choices turned by a style, by style") Told each time a style turned a choice that a roll
        // had already made (side, style, what was turned, a key for the choice so one asked twice counts once). Null in the game: nothing runs.
        // ((The guard) Told only for a turn that stood (Stands); a turn the guard refused is told to Refused instead.)
        internal static Action<string, Kind, string, string> Turned = null;

        internal static Action<string, Kind, string, string> Refused = null;

        internal static void Told(string sideId, Kind style, string what, string key)
        {
            if (Turned == null)
                return;
            if (_trials > 0)
                _told.Add((sideId, style, what, key));
            else
                Turned(sideId, style, what, key);
        }

        // --- The guard: a style's turn is a TRADE (one move for another of about the same
        // size: Careful waits ahead instead of attacking, Bold attacks instead of an ambush. An air raid more or fewer can come with it.) ------
        // A style's turn stands only where the move WITHOUT the style would really be made in this plan and the move WITH it is really made
        // (`certain`), one for one:
        // - the same number of arrivals (new groups made), of special moves (a timed attack formed and a plain ambush or wait ahead set count as
        //   the same thing: one special move traded for one), of arms an arrival brings to an attack already forming, and of distractions;
        // - about the same size: the strength of the enemy groups the styled move sends at the player within TradeTolerance of what the plain
        //   move sends (0.75 to 1.25 times, by the share's own measure; the groups need not be the same, nor their number); the share charged to
        //   the area stays the plain move's (Rhythm.Charge, Commander.SendToShare's ChargePlain);
        // - air raids: at most ONE more or ONE fewer, and only with a trade that carries it: a raid more with an attack more that carries its
        //   raid (bold's attack for an ambush) or exactly one boat fewer (bold's raid for the coin's boat, where that boat really goes in the
        //   plain move); a raid fewer with an attack fewer that carried one (careful's wait for an attack) or exactly one boat more (the
        //   submariner's boat for the coin's raid, where the boat really goes) (Move.RaidsTraded);
        // - the same records left for the next plan (his last move struck off or not: Struck).
        // A turn that only changes the ORDER in which the same groups go stands too, tallied apart ("order only": OrderOnly). Anything else falls
        // back: today's move is made exactly as with the styles off. Where the turn is applied:
        // - Rhythm.Draw (careful, bold, the counter's and the last move's answer on an everyday or a peak arrival): the draw made both ways on
        //   the side's records and the two outcomes compared (Rhythm.StyleMark); the styled one kept only when they trade;
        // - Commander.SendToShare (careful, bold, the answer's choice of the group sent first): both moves worked out before anything is sent (the
        //   send loop's own gates and Commander.AssignAllowed), never on B5's way-out answer, a styled answer never where an attack forms or rolls;
        // - Commander.KnownGroups (a bold known group joining a forming attack instead of shadowing): one job for another for the same group,
        //   only where the join really happens now (the attack's own limits); otherwise the shadow, as with no style (KnownGuarded);
        // - EnemyLandings.DecideDistraction (the kind's order): one distraction for one from the same places (the groups and ships each kind puts
        //   to sea are measured by the forced-style week, not compared: a distraction is not sent at his task force).
        // Nothing is rolled for it and nothing moves; it costs a second (rarely a third) run of one draw, and only where a style turned one.
        internal struct Move
        {
            public int Arrivals, Attacks, Ambushes, Arms, Distractions, Raids;
            // ((R4) Of Raids, those carried by the timed attacks the move forms (an attack's own raid); the rest are
            // the answer's or the lean's raid of the day.)
            public int AttackRaids;
            // ((The after-effects) His last moves struck off by the move: a record left standing is answered
            // again at a later plan (or later in this one), so it must be the same either way.)
            public int Struck;
            // ((The trade, R3 and R4) The strength of the enemy groups the move sends at him (an arrival's own, a group's by Commander.Strength),
            // and how many of them are submarines (a boat really sent).)
            public double Strength;
            public int Boats;

            public int Moves => Attacks + Ambushes;

            public static Move Attack(bool raid) => new Move { Attacks = 1, Raids = raid ? 1 : 0, AttackRaids = raid ? 1 : 0 };

            public static Move Ambush => new Move { Ambushes = 1 };

            public static Move Distraction => new Move { Distractions = 1 };

            // Whether `styled` is a one-for-one trade of `plain` (the class's comment).
            public static bool Same(Move plain, Move styled) =>
                plain.Arrivals == styled.Arrivals && plain.Moves == styled.Moves && plain.Arms == styled.Arms && plain.Distractions == styled.Distractions
                && (!SendsGuarded || plain.Struck == styled.Struck)
                && (!SizeGuarded || AboutTheSameSize(plain.Strength, styled.Strength))
                && (!RaidsGuarded || RaidsTraded(plain, styled))
                && (!Strict || plain.Attacks == styled.Attacks && plain.Ambushes == styled.Ambushes && plain.Raids == styled.Raids);

            // (R3) Within TradeTolerance of the plain move's strength (both nothing: the same).
            public static bool AboutTheSameSize(double plain, double styled) =>
                plain <= 1e-9 ? styled <= 1e-9 : styled >= (1 - TradeTolerance) * plain - 1e-9 && styled <= (1 + TradeTolerance) * plain + 1e-9;

            // (R4) The raids: equal, or one more or fewer carried by the trade itself. ((A raid never comes or goes
            // where nothing is traded) Tied to the traded move's own raid: the raids attacks carry and the others (the answer's, the lean's)
            // apart. An attack's raid more only with that attack more (the added attack carries it), fewer only with that attack fewer (the
            // dropped attack carried it), the other raids the same; another raid more only where exactly one boat fewer goes (the raid takes
            // that boat's place), fewer only where exactly one boat more goes (the boat takes the raid's place), the attacks' raids the same.)
            public static bool RaidsTraded(Move plain, Move styled)
            {
                int ofAttacks = styled.AttackRaids - plain.AttackRaids;
                int others = styled.Raids - styled.AttackRaids - (plain.Raids - plain.AttackRaids);
                if (ofAttacks == 0 && others == 0)
                    return true;
                if (others == 0 && Math.Abs(ofAttacks) == 1)
                    return styled.Attacks - plain.Attacks == ofAttacks;
                if (ofAttacks == 0 && Math.Abs(others) == 1)
                    return plain.Boats - styled.Boats == others;
                return false;
            }

            public override string ToString() =>
                $"{Arrivals} arrivals, {Attacks} attacks, {Ambushes} ambushes, {Arms} arms, {Distractions} distractions, {Raids} raids ({AttackRaids} of attacks), strength {Strength:0.0}, {Boats} boats, {Struck} struck";
        }

        // ((The trade, R3) "About the same size": the styled move's strength at the player within this share of the plain move's. PROPOSED.)
        public const double TradeTolerance = 0.25;

        // (The tests' switches: the guard off (every turn stands, as before the guard), and the strict count.)
        internal static bool Guarded = true;

        internal static bool Strict = false;

        // (The tests' switches for each rule of the trade: the raids carried by a trade (R4), the records left (Struck, and the sends worked
        // out both ways), the size (R3), the share charged as the plain move's in the share's sends (ChargePlain).)
        internal static bool RaidsGuarded = true, SendsGuarded = true, SizeGuarded = true, ChargePlain = true;

        // (The tests' switches: a bold known group trades its shadow for a join only where the join really
        // happens now, else it shadows (KnownGuarded; off: it skips the shadow whatever comes of the join); a styled answer in the share's sends
        // is refused whenever a timed attack is forming at him or its roll fires in that send, whatever the order (AnswerAttackGuarded).)
        internal static bool KnownGuarded = true, AnswerAttackGuarded = true;

        // ((R5: "order only") Told instead of Turned for a turn that stood while the move sends the same groups at him and makes the same
        // arrivals (only the order they go in differs, or nothing at all): the long run's count only; null in the game.)
        internal static Action<string, Kind, string, string> OrderOnly = null;

        // ((The trade, R4) Told for a turn that stood with an air raid more (+1) or fewer (-1) than the plain move: the long run's count only.)
        internal static Action<string, Kind, string, int> RaidTraded = null;

        // ((The long run should explain itself) Why a careful or a bold admiral rarely shows, told where the timed
        // attack's roll fires (side, what, a key for the choice so one asked twice counts once): AttackRolledFewArms (the roll fired, too few
        // arms: no attack formed), AttackFormedWaitAhead or AttackFormedNoWaitAhead (the attack formed, or a careful wait made in its place,
        // with or without a point ahead where a group could wait instead). The same either way a style turns the choice (each is read before
        // any turn), so a draw made twice tells it twice under one key. Null in the game: nothing is asked.
        internal static Action<string, string, string> Measured = null;

        // (AttackRolledNoArm apart from it: in a draw, the roll fired with the raid to be had, but the arrival
        // drawn could be no arm (none drawn, a lone ship, a boat not set ahead), so no attack.)
        internal const string AttackRolledFewArms = "an attack roll fired with too few arms (no attack)",
                              AttackRolledNoArm = "an attack roll fired, the raid to be had, the arrival no arm (no attack)",
                              AttackFormedWaitAhead = "an attack formed with a point ahead to wait at",
                              AttackFormedNoWaitAhead = "an attack formed with no point ahead to wait at";

        // ((R3 over the whole plan) The tests' switch: in the plan where a draw's bold turn formed a timed attack, the
        // share's sends at him are the plain move's (the chases the ambush would have been followed by), not the attack's arms (Commander.
        // SendToShare); off: the arms, as before.)
        internal static bool DrawnAttackSends = true;

        // (Draw's styled run made again must repeat the compared one; a mismatch counted here (the long run asserts 0).)
        internal static int ReplayMismatches;

        // Whether `style`'s turn of a move stands: the guard on, only when `certain` (both moves really made) and `styled` is a one-for-one trade
        // of `plain`. Told (`tell`; `orderOnly`: to OrderOnly) or Refused accordingly.
        internal static bool Stands(string sideId, Kind style, Move plain, Move styled, bool certain, string what, string key, bool tell = true, bool orderOnly = false)
        {
            if (style == Kind.None)
                return false;
            bool stands = !Guarded || certain && Move.Same(plain, styled);
            if (!stands)
                Refused?.Invoke(sideId, style, what, key);
            else
            {
                if (styled.Raids != plain.Raids)
                    RaidTraded?.Invoke(sideId, style, key, styled.Raids - plain.Raids);
                if (tell && orderOnly)
                    OrderOnly?.Invoke(sideId, style, what, key);
                else if (tell)
                    Told(sideId, style, what, key);
            }
            return stands;
        }

        // (No style read inside `run`: the move made as with the styles off, for the guard's comparison.)
        private static int _without;

        internal static T Without<T>(Func<T> run)
        {
            _without++;
            try
            {
                return run();
            }
            finally
            {
                _without--;
            }
        }

        // (A trial's turns held back until it is known which run is kept: Begin, then End keeping them or not.)
        private static int _trials;
        private static readonly System.Collections.Generic.List<(string Side, Kind Style, string What, string Key)> _told = new System.Collections.Generic.List<(string, Kind, string, string)>();

        internal static int BeginTrial()
        {
            _trials++;
            return _told.Count;
        }

        // (`orderOnly`: the kept turns changed nothing the player meets, told to OrderOnly instead.)
        internal static void EndTrial(int from, bool keep, bool orderOnly = false)
        {
            if (_trials == 0)
                return;
            _trials--;
            from = Math.Min(from, _told.Count);
            var held = _told.GetRange(from, _told.Count - from);
            _told.RemoveRange(from, _told.Count - from);
            if (keep)
                foreach (var t in held)
                {
                    if (orderOnly && _trials == 0)
                        OrderOnly?.Invoke(t.Side, t.Style, t.What, t.Key);
                    else
                        Told(t.Side, t.Style, t.What, t.Key);
                }
        }

        public static Kind Parse(string style) => style switch
        {
            BoldKey => Kind.Bold,
            CarefulKey => Kind.Careful,
            SubmarinerKey => Kind.Submariner,
            _ => Kind.None,
        };

        // A man's style: Submariner first (the enemy-only trait whose whole purpose is its style; EnemyCommanders.DrawSubmariner adds it last, so
        // read in order it would never steer a man who also has a styled trait), else his first personality trait that
        // gives one, else his first flaw that does; None for none (and for no man).
        public static Kind OfPerson(CampaignState state, CommanderPerson person)
        {
            if (person == null)
                return Kind.None;
            CommanderBook book = Commanders.Book(state);
            foreach (string trait in person.Personality)
                if (Parse(book.Trait(trait)?.style) == Kind.Submariner)
                    return Kind.Submariner;
            foreach (string trait in person.Personality)
                if (Parse(book.Trait(trait)?.style) is Kind k && k != Kind.None)
                    return k;
            foreach (string trait in person.Flaws)
                if (Parse(book.Trait(trait)?.style) is Kind k && k != Kind.None)
                    return k;
            return Kind.None;
        }

        // The style at a choice point of `sideId`'s in the sea sector `regionKey` (Rhythm.RegionKey: a sector id; "" none), for `actor` (the group
        // that acts; null when none exists yet). See the class's comment.
        public static Kind Of(CampaignState state, IUnitCatalog catalog, string sideId, string regionKey, TaskForce actor = null)
        {
            if (!Enabled || _without > 0 || state?.Definition == null || state.EnemyCommand == null || !Cast.GameMasterSide(state, sideId))
                return Kind.None;
            if (actor != null && actor.SideId == sideId && EnemyCommanders.Big(state, catalog, actor) && EnemyCommanders.OfGroup(state, actor.Id) is CommanderPerson own)
                return OfPerson(state, own);
            return OfArea(state, sideId, regionKey);
        }

        // The admiral of the sea area: the sector's, else (vacant, or no style) its fleet's; None.
        public static Kind OfArea(CampaignState state, string sideId, string regionKey)
        {
            if (string.IsNullOrEmpty(regionKey))
                return Kind.None;
            EnemyCommand command = EnemyCommanders.Of(state);
            Kind sector = OfPerson(state, EnemyCommanders.PersonOf(state, command.Post($"{EnemyPost.SectorKind}:{sideId}:{regionKey}")));
            if (sector != Kind.None)
                return sector;
            if (state.Definition.sectors == null)
                return Kind.None;
            foreach (SectorDefinition s in state.Definition.sectors)
                if (s.id == regionKey)
                    return s.FleetOf(sideId) is string fleet ? OfPerson(state, EnemyCommanders.PersonOf(state, command.Post($"{EnemyPost.FleetKind}:{fleet}"))) : Kind.None;
            return Kind.None;
        }

        // The style for `group` where it is (its own commander's when big, else its area's).
        public static Kind OfGroup(CampaignState state, IUnitCatalog catalog, TaskForce group) =>
            group == null ? Kind.None : Of(state, catalog, group.SideId, Rhythm.RegionKey(state, group.Position), group);
    }
}

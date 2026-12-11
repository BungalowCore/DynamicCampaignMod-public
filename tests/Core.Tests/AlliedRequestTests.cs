using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Allied battle AI, package 3)
// The player's requests to the allied side: obeyed by rank (a commander junior to him or of his rank does what he asks; a senior one
// never takes Join me, refuses Attack this at clearly bad odds and Hold back or Withdraw when clearly winning), a convoy's escort and a
// landing keep their job, no track, the keep-clear rule; the words of every answer; what each request taken does to the allied
// commander's orders for its group, and nothing to its other groups nor to the enemy's; the requests in the commander's memory alone;
// an Attack this ended when its contact is lost.
internal static class AlliedRequestTests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;
    private const string Blue = "blue", Red = "red";
    private static readonly string Key = BattleSides.AlliedKey(Blue);
    private static readonly Doctrine Generic = Doctrine.Of("Generic");
    private static readonly Seniority[] Ranks = { Seniority.Junior, Seniority.Equal, Seniority.Senior };

    // A ship: its rating (its strength in a surface fight Asuw + Aaw / 2), eight Harpoons as game 0.9.3's files give them (switched on
    // 8 nm from the aim, its seeker 20 nm: a keep-clear radius of 10 nm), unless `missiles` is false (guns only).
    private static UnitPicture Ship(string tag, int aaw, int asuw, GeoPoint at, bool missiles = true, double course = 90, double speed = 15)
    {
        var unit = new UnitPicture
        {
            Tag = tag, UnitIni = "x", Name = tag, Position = at, CourseDeg = course, SpeedKn = speed, MaxSpeedKn = 30, Rating = new AutoResolve.Rating(aaw, asuw, 3, 0),
            Role = ContactRole.Combatant,
        };
        if (missiles)
            unit.Weapons.Add(new WeaponPicture { Ammo = "ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = 8, Full = 8, SeekerOnNm = 8, SeekerNm = 20 });
        return unit;
    }

    // An enemy ship its side holds: its rating, reaching ships 65 nm.
    private static ContactPicture Enemy(string key, GeoPoint at, int aaw = 2, int asuw = 6, double age = 0, bool classified = true, ContactRole role = ContactRole.Combatant) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = at, Classified = classified, Identified = classified, Rating = new AutoResolve.Rating(aaw, asuw, 3, 0), Role = role, Name = key,
            ReachNm = 65, AgeMinutes = age, SpeedKn = 0,
        };

    // Escort Flotilla 3 (group 1: two frigates, strength 8) holding at Here; a second allied group (2) 200 nm south, beyond any support;
    // the player's DESRON 15 (friend 50: his flagship dd0 leading, steaming north at 15 kn, and dd1) `hisNm` west of the flotilla.
    private static BattlePicture Scene(double minutes = 10, double hisNm = 200, params ContactPicture[] enemy)
    {
        var picture = new BattlePicture { SideId = Key, Minutes = minutes };
        GroupPicture Group(int id, string name, GeoPoint at, params UnitPicture[] ships)
        {
            var group = new GroupPicture { Id = id, Name = name, Nation = "Generic", Intent = BattleIntent.Hold, Commanded = true, HoldsAt = at, PlanTelegraph = BattleOrders.AheadStandard };
            group.HoldLoop.AddRange(new[] { GeoPoint.Offset(at, 0, 6), GeoPoint.Offset(at, 180, 6) });
            group.Units.AddRange(ships);
            return group;
        }
        picture.Groups.Add(Group(1, "Escort Flotilla 3", Here, Ship("ff1", 2, 3, Here), Ship("ff2", 2, 3, GeoPoint.Offset(Here, 180, 1))));
        GeoPoint south = GeoPoint.Offset(Here, 180, 200);
        picture.Groups.Add(Group(2, "Second Flotilla", south, Ship("dd2", 2, 3, south)));
        var desron = new FriendPicture { Id = 50, Name = "DESRON 15" };
        GeoPoint his = GeoPoint.Offset(Here, 270, hisNm);
        desron.Units.Add(Ship("dd0", 3, 6, his, course: 0, speed: 15));
        desron.Units.Add(Ship("dd1", 3, 6, GeoPoint.Offset(his, 180, 1.5), course: 0, speed: 15));
        picture.Friends.Add(desron);
        picture.Contacts.AddRange(enemy);
        return picture;
    }

    private static GroupPicture Flotilla(BattlePicture picture) => picture.Group(1);

    private static AllyRequest Asked(AllyRequestKind kind, string target = null) => new AllyRequest { Kind = kind, TargetKey = target, Track = 7016 };

    private static AllyAnswer Answer(BattlePicture picture, AllyRequestKind kind, Seniority rank, string target = null, IList<KeepClear.Friend> friends = null, GroupPicture group = null) =>
        AllyRequests.Answer(Asked(kind, target), picture, group ?? Flotilla(picture), rank, friends, null, "dd0", 50);

    private static string Told(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    // The cruiser 50 nm east, within its reach of the flotilla: odds 8 against 7, neither clearly bad (under the generic doctrine's 0.6)
    // nor clearly winning (1.55: its CloseOdds 1.4 and its hysteresis); three cruisers there, 8 against 31.5; a gunboat, 8 against 1.
    private static ContactPicture[] Even => new[] { Enemy("cg", GeoPoint.Offset(Here, 90, 50)) };

    private static ContactPicture[] Bad => new[]
    {
        Enemy("cg", GeoPoint.Offset(Here, 90, 50), 5, 8), Enemy("cg2", GeoPoint.Offset(Here, 90, 53), 5, 8), Enemy("cg3", GeoPoint.Offset(Here, 88, 51), 5, 8),
    };

    private static ContactPicture[] Gunboat => new[] { Enemy("cg", GeoPoint.Offset(Here, 90, 50), 0, 1) };

    // --- 1. The table, by rank ---------------------------------------------------------------------------------------------------------

    // Every cell of the approved table, for a commander junior to the player, of his rank and senior to him, at even odds, clearly bad
    // odds and clearly winning: Join me done but by a senior ("I keep my own station"); Attack this done but by a senior at clearly bad
    // odds; Hold back and Withdraw done but by a senior clearly winning; Own judgement always. The two bands are the doctrine's own.
    public static void TheTableIsObeyedByRank()
    {
        Assert.True(Math.Abs(AllyRequests.ClearlyBadOdds(Generic) - Generic.WithdrawOdds) < 1e-9 && Math.Abs(AllyRequests.ClearlyWinningOdds(Generic) - (Generic.CloseOdds + Generic.Hysteresis)) < 1e-9,
                    "the bands: below its WithdrawOdds clearly bad; at its CloseOdds and hysteresis clearly winning");
        var odds = new Dictionary<string, double>();
        foreach (var (name, enemy) in new[] { ("even", Even), ("bad", Bad), ("winning", Gunboat) })
        {
            BattlePicture picture = Scene(enemy: enemy);
            odds[name] = BattleOdds.Odds(picture, Generic, Flotilla(picture), BattleOdds.Threats(picture, Generic, Flotilla(picture))).Odds;
        }
        Assert.True(odds["even"] > 0.6 && odds["even"] < 1.55 && odds["bad"] < 0.6 && odds["winning"] >= 1.55,
                    $"(the scenes: even {odds["even"]:0.00}, bad {odds["bad"]:0.00}, winning {odds["winning"]:0.00})");
        foreach (Seniority rank in Ranks)
        {
            bool senior = rank == Seniority.Senior;
            foreach (var (name, enemy) in new[] { ("even", Even), ("bad", Bad), ("winning", Gunboat) })
            {
                BattlePicture picture = Scene(enemy: enemy);
                void Is(AllyRequestKind kind, bool accepted, AllyReply reply, string target = null)
                {
                    AllyAnswer answer = Answer(picture, kind, rank, target);
                    Assert.True(answer.Accepted == accepted && answer.Reply == reply, $"{rank}, {name}: {kind} {(accepted ? "done" : "refused")} ({reply}); got {answer.Accepted} {answer.Reply}");
                }
                Is(AllyRequestKind.JoinMe, !senior, senior ? AllyReply.KeepsStation : AllyReply.Joining);
                bool clearlyBad = name == "bad", winning = name == "winning";
                Is(AllyRequestKind.Attack, !(senior && clearlyBad), senior && clearlyBad ? AllyReply.OddsAgainst : AllyReply.Engaging, "cg");
                Is(AllyRequestKind.HoldBack, !(senior && winning), senior && winning ? AllyReply.Winning : AllyReply.HoldingBack);
                Is(AllyRequestKind.Withdraw, !(senior && winning), senior && winning ? AllyReply.Winning : AllyReply.Withdrawing);
                Is(AllyRequestKind.OwnJudgement, true, AllyReply.OwnJudgement);
            }
        }
        // Clearly winning only against what it holds: with no contact at all, a senior holds back and withdraws as asked.
        BattlePicture empty = Scene();
        Assert.True(Answer(empty, AllyRequestKind.HoldBack, Seniority.Senior).Accepted && Answer(empty, AllyRequestKind.Withdraw, Seniority.Senior).Accepted,
                    "nothing of the enemy's held: not winning, a senior takes Hold back and Withdraw");
        // His group in support counts in the odds, as package 2 has it: three cruisers against the flotilla and DESRON 15 15 nm off it
        // are no longer clearly bad odds for a senior (8 + 15 against 31.5).
        BattlePicture beside = Scene(hisNm: 15, enemy: Bad);
        Assert.True(Answer(beside, AllyRequestKind.Attack, Seniority.Senior, "cg").Accepted, "with his group in support: a senior attacks");
    }

    // The words, exactly as approved (and three lines more, and the one of this package).
    public static void EveryAnswerHasItsApprovedWords()
    {
        const string flotilla = "Escort Flotilla 3 (Capt. Mori)";
        (AllyReply Reply, string Speaker, string Words)[] lines =
        {
            (AllyReply.Joining, flotilla, "Escort Flotilla 3 (Capt. Mori): Closing on your flagship."),
            (AllyReply.Engaging, flotilla, "Escort Flotilla 3 (Capt. Mori): Engaging track 7016."),
            (AllyReply.HoldingBack, flotilla, "Escort Flotilla 3 (Capt. Mori): Holding back. Weapons tight."),
            (AllyReply.Withdrawing, flotilla, "Escort Flotilla 3 (Capt. Mori): Withdrawing."),
            (AllyReply.OwnJudgement, flotilla, "Escort Flotilla 3 (Capt. Mori): Acting on my own judgement."),
            (AllyReply.KeepsStation, "CVBG Kitty Hawk (Rear Adm. Hayes)", "CVBG Kitty Hawk (Rear Adm. Hayes): Negative. I keep my own station."),
            (AllyReply.OddsAgainst, flotilla, "Escort Flotilla 3 (Capt. Mori): Negative. The odds are against us there."),
            (AllyReply.Winning, flotilla, "Escort Flotilla 3 (Capt. Mori): Negative. We have the better of them."),
            (AllyReply.StaysWithConvoy, "Convoy 5 escort (Cdr. Abe)", "Convoy 5 escort (Cdr. Abe): Negative. I stay with the convoy."),
            (AllyReply.GoesOnWithLanding, flotilla, "Escort Flotilla 3 (Capt. Mori): Negative. I go on with the landing."),
            (AllyReply.NoTrack, flotilla, "Escort Flotilla 3 (Capt. Mori): No track on that contact yet."),
            (AllyReply.TooClose, flotilla, "Escort Flotilla 3 (Capt. Mori): Negative. Your ships are too close to that target."),
            (AllyReply.NoShipOfYours, flotilla, "Escort Flotilla 3 (Capt. Mori): Negative. No ship of yours to close on."),
            (AllyReply.NoAnswer, flotilla, "No answer from Escort Flotilla 3."),
        };
        foreach (var (reply, speaker, words) in lines)
        {
            string said = AllyRequests.Words(reply, speaker, "Escort Flotilla 3", 7016);
            Assert.True(said == words, $"{reply}: \"{said}\", approved \"{words}\"");
        }
        Assert.True(Enum.GetValues(typeof(AllyReply)).Length == lines.Length, "(every reply has its words here)");
        Assert.True(AllyRequests.Words(AllyReply.Engaging, flotilla, "Escort Flotilla 3", null) == "Escort Flotilla 3 (Capt. Mori): Engaging that contact.", "(no track number read: the contact)");
    }

    // --- 2. The rank rule, from the campaign ------------------------------------------------------------------------------------------

    // The player's rank his career's (CareerState.Rank), the group's commander's the person at its node of the command tree, as the
    // Admiralty reads it (AdmiraltyList.RankIndex): a Captain is of a Captain's rank, junior to a Commodore and senior to none; a Rear
    // Admiral senior to a Captain; a group with no commander of his rank; a rank key the Admiralty does not know read as Captain. The
    // speaker and the menu's header name him by his title.
    public static void TheRankRuleReadsTheCommandTree()
    {
        Assert.True(AllyRequests.SeniorityOf(0, 0) == Seniority.Equal && AllyRequests.SeniorityOf(1, 0) == Seniority.Junior && AllyRequests.SeniorityOf(0, 2) == Seniority.Senior
                    && AllyRequests.SeniorityOf(2, null) == Seniority.Equal, "the rule on the ladder; not found: of his rank");
        CampaignSim sim = AlliedSideTests.World();
        CampaignState state = sim.State;
        // (A ladder of six ranks for his side, as campaign.json gives one: his career's rank is capped by it.)
        state.Definition.ranks[Blue] = Enumerable.Range(0, 6).Select(i => new RankDefinition { name = $"Rank {i}", renown = i * 100 }).ToList();
        TaskForce flotilla = AiInBattleTests.AtSea(sim, "Escort Flotilla 3", Here), desron = AiInBattleTests.AtSea(sim, "DESRON 15", GeoPoint.Offset(Here, 250, 30));
        AlliedSideTests.Post(sim, state.Command.NodeOf(desron.Id));
        CommandNode node = state.Command.NodeOf(flotilla.Id);
        Assert.True(node != null, "(the flotilla's node)");
        CommanderStaff staff = Commanders.StaffOf(state);
        foreach (CommanderPerson other in staff.People.Where(p => p.NodeId == node.Id).ToList())
            other.Status = CommanderStatus.Reserve;
        node.PersonId = 0;
        Assert.True(AllyRequests.Seniority(state, flotilla) == Seniority.Equal && AllyRequests.Speaker(state, flotilla, "Escort Flotilla 3") == "Escort Flotilla 3"
                    && AllyRequests.Header(state, flotilla, "Escort Flotilla 3") == "Escort Flotilla 3", "no commander at its node: of his rank, the group's name alone");
        var mori = new CommanderPerson { Id = staff.NextId++, First = "Kenji", Last = "Mori", Status = CommanderStatus.Active, NodeId = node.Id, RankKey = CommanderBook.Captain, Navy = state.Player?.Navy };
        staff.People.Add(mori);
        node.PersonId = mori.Id;
        Seniority Against(int playerRank, string theirs)
        {
            state.CareerProgress.Rank = playerRank;
            mori.RankKey = theirs;
            return AllyRequests.Seniority(state, flotilla);
        }
        Assert.True(Against(0, CommanderBook.Captain) == Seniority.Equal && PlayerCommander.RankIndex(state) == 0, "a Captain to a Captain: of his rank");
        Assert.True(Against(1, CommanderBook.Captain) == Seniority.Junior && PlayerCommander.RankIndex(state) == 1, "a Captain to a Commodore: junior");
        Assert.True(Against(0, CommanderBook.RearAdmiral) == Seniority.Senior, "a Rear Admiral to a Captain: senior");
        Assert.True(Against(2, CommanderBook.RearAdmiral) == Seniority.Equal, "a Rear Admiral to a Rear Admiral: of his rank");
        Assert.True(Against(0, "no_such_rank") == Seniority.Equal && Against(1, "no_such_rank") == Seniority.Junior, "a rank the Admiralty does not know: a Captain");
        Assert.True(Against(3, CommanderBook.ViceAdmiral) == Seniority.Equal && Against(4, CommanderBook.ViceAdmiral) == Seniority.Junior, "the ladder's top: a Vice Admiral to an Admiral, junior");
        mori.RankKey = CommanderBook.Captain;
        string title = Commanders.Title(state, mori);
        Assert.True(title.Contains("Kenji Mori") && AllyRequests.Speaker(state, flotilla, "Escort Flotilla 3") == $"Escort Flotilla 3 ({title})"
                    && AllyRequests.Header(state, flotilla, "Escort Flotilla 3") == $"Escort Flotilla 3 · {title}", $"named by his title ({title})");
    }

    // --- 3. Who keeps his job ---------------------------------------------------------------------------------------------------------

    // Whatever the ranks: a convoy's escort group, the convoy itself, a landing and the group covering one refuse Join me, Hold back
    // and Withdraw with their own words; they take Attack this only for a contact able to reach their charge (the commander's own test
    // of a threat: its reach and the doctrine's margin), refuse it for one that is not, or not held. Own judgement always. A group sent
    // to sail with another (Follow, an escort of nothing it may not leave) takes requests as any group.
    public static void AConvoysEscortAndALandingKeepTheirJob()
    {
        GeoPoint convoy = GeoPoint.Offset(Here, 0, 5);
        ContactPicture near = Enemy("near", GeoPoint.Offset(convoy, 90, 60)), far = Enemy("far", GeoPoint.Offset(convoy, 90, 150));
        foreach (Seniority rank in Ranks)
            foreach (var (what, edit, reply) in new (string, Action<GroupPicture>, AllyReply)[]
                     {
                         ("a convoy's escort", g => { g.Intent = BattleIntent.Escort; g.Guards = 7; g.GuardAt = convoy; g.GuardsConvoy = true; }, AllyReply.StaysWithConvoy),
                         ("a convoy", g => { g.Convoy = true; g.Intent = BattleIntent.Withdraw; g.Units[0].Position = convoy; }, AllyReply.StaysWithConvoy),
                         ("a landing", g => { g.Landing = true; g.Intent = BattleIntent.Land; g.Units[0].Position = convoy; }, AllyReply.GoesOnWithLanding),
                         ("a landing's cover", g => { g.Intent = BattleIntent.Escort; g.Guards = 7; g.GuardAt = convoy; g.GuardsLanding = true; }, AllyReply.GoesOnWithLanding),
                     })
            {
                BattlePicture picture = Scene(enemy: new[] { near, far });
                edit(Flotilla(picture));
                Assert.True(AllyRequests.Charge(Flotilla(picture)) != AllyCharge.None, $"({what}: a charge)");
                foreach (AllyRequestKind kind in new[] { AllyRequestKind.JoinMe, AllyRequestKind.HoldBack, AllyRequestKind.Withdraw })
                {
                    AllyAnswer answer = Answer(picture, kind, rank);
                    Assert.True(!answer.Accepted && answer.Reply == reply, $"{what}, {rank}: {kind} refused ({reply}); got {answer.Accepted} {answer.Reply}");
                }
                AllyAnswer threat = Answer(picture, AllyRequestKind.Attack, rank, "near"), away = Answer(picture, AllyRequestKind.Attack, rank, "far"),
                           none = Answer(picture, AllyRequestKind.Attack, rank, "nothing");
                Assert.True(threat.Accepted && threat.Reply == AllyReply.Engaging, $"{what}, {rank}: a contact that threatens its charge, attacked ({threat.Reply})");
                Assert.True(!away.Accepted && away.Reply == reply && !none.Accepted && none.Reply == reply, $"{what}, {rank}: one beyond its reach of the charge, or none held: refused ({away.Reply}, {none.Reply})");
                Assert.True(Answer(picture, AllyRequestKind.OwnJudgement, rank).Accepted, $"{what}: Own judgement");
            }
        // An escort whose charge is not in the battle: nothing threatens it.
        BattlePicture lost = Scene(enemy: new[] { near });
        Flotilla(lost).Intent = BattleIntent.Escort;
        Flotilla(lost).GuardsConvoy = true;
        Assert.True(Answer(lost, AllyRequestKind.Attack, Seniority.Junior, "near").Reply == AllyReply.StaysWithConvoy, "its convoy not in the battle: it stays with it");
        // A group sent to sail with another: no charge, a request as any group's.
        BattlePicture follows = Scene(enemy: new[] { near });
        Flotilla(follows).Intent = BattleIntent.Escort;
        Flotilla(follows).Guards = 50;
        Flotilla(follows).GuardAt = GeoPoint.Offset(Here, 270, 200);
        Assert.True(AllyRequests.Charge(Flotilla(follows)) == AllyCharge.None && Answer(follows, AllyRequestKind.JoinMe, Seniority.Equal).Reply == AllyReply.Joining
                    && Answer(follows, AllyRequestKind.HoldBack, Seniority.Equal).Accepted, "a group sent to sail with his: no charge");
    }

    // --- 4. No track; the keep-clear rule ---------------------------------------------------------------------------------------------

    // A contact the allied table does not hold as a target (not held at all, held but not classified, or stale past the doctrine's
    // StaleMinutes): "No track on that contact yet", whatever the rank.
    public static void NoTrackOnTheContactNoAttack()
    {
        BattlePicture picture = Scene(enemy: new[] { Enemy("unknown", GeoPoint.Offset(Here, 90, 40), classified: false), Enemy("stale", GeoPoint.Offset(Here, 90, 45), age: Generic.StaleMinutes + 1) });
        foreach (Seniority rank in Ranks)
            foreach (string key in new[] { "nothing", "unknown", "stale" })
            {
                AllyAnswer answer = Answer(picture, AllyRequestKind.Attack, rank, key);
                Assert.True(!answer.Accepted && answer.Reply == AllyReply.NoTrack, $"{rank}, {key}: no track ({answer.Reply})");
            }
    }

    // The allies' fire kept clear of the player's units (KeepClear, package 2): a ship of his within the group's own rounds' radius of
    // the contact (a Harpoon's 10 nm) and it refuses, "your ships are too close"; 12 nm off, it attacks. Where his ships are now (the
    // Game layer's fresh read, `friends`) rules over the look's picture. The self-defence exception does not make a request acceptable:
    // the contact firing at the flotilla, his ship 9 nm from it (beyond a Harpoon's switch-on distance), still refused. A group with no
    // anti-ship missile has none to keep clear: it takes it.
    public static void AnAttackIsRefusedWhenHisShipsAreTooClose()
    {
        GeoPoint cruiser = GeoPoint.Offset(Here, 90, 50);
        BattlePicture Near(double nm)
        {
            BattlePicture picture = Scene(enemy: new[] { Enemy("cg", cruiser) });
            picture.Friends[0].Units[1].Position = GeoPoint.Offset(cruiser, 0, nm);
            return picture;
        }
        foreach (Seniority rank in Ranks)
        {
            Assert.True(Answer(Near(8), AllyRequestKind.Attack, rank, "cg").Reply == AllyReply.TooClose, $"{rank}: his ship 8 nm from the contact: too close");
            Assert.True(Answer(Near(12), AllyRequestKind.Attack, rank, "cg").Reply == AllyReply.Engaging, $"{rank}: 12 nm: attacked");
        }
        var now = new List<KeepClear.Friend> { new KeepClear.Friend("dd1", GeoPoint.Offset(cruiser, 180, 5), false, true) };
        Assert.True(Answer(Near(30), AllyRequestKind.Attack, Seniority.Junior, "cg", now).Reply == AllyReply.TooClose
                    && Answer(Near(8), AllyRequestKind.Attack, Seniority.Junior, "cg", new List<KeepClear.Friend>()).Reply == AllyReply.Engaging,
                    "where his ships are now rules over the look's picture");
        BattlePicture attacked = Near(9);
        Flotilla(attacked).Units[0].AttackedBy = new List<string> { "cg" };
        Assert.True(Answer(attacked, AllyRequestKind.Attack, Seniority.Junior, "cg").Reply == AllyReply.TooClose, "under attack by it, his ship 9 nm from it: still refused");
        BattlePicture guns = Near(5);
        foreach (UnitPicture ship in Flotilla(guns).Units)
            ship.Weapons.Clear();
        Assert.True(Answer(guns, AllyRequestKind.Attack, Seniority.Junior, "cg").Reply == AllyReply.Engaging, "no anti-ship missile aboard: none to keep clear");
    }

    // --- 5. What a request taken does --------------------------------------------------------------------------------------------------

    // One look of every planner on a picture (the session's order), with the requests of `memory`.
    private static List<CommandOrder> Look(BattlePicture picture, CommanderMemory memory)
    {
        var orders = new List<CommandOrder>();
        orders.AddRange(AswCommander.Hunts(picture, memory));
        orders.AddRange(BattleCommander.Plan(picture, null, memory));
        orders.AddRange(SalvoPlanner.Plan(picture, memory));
        orders.AddRange(AirCommander.Plan(picture, memory));
        return orders;
    }

    // A group's orders at a look, but for its side plan role's line: a group under a request leaves the side's fighting groups, so the
    // reason the side plan gives another for its role may change (its target weighed without that group); its orders may not.
    private static string Of(IEnumerable<CommandOrder> orders, int group) => string.Join(" | ", orders.Where(o => o.GroupId == group && !(o is RoleOrder)).Select(o => o.Describe()));

    private static Posture? PostureOf(IEnumerable<CommandOrder> orders, int group) => orders.OfType<PostureOrder>().Where(o => o.GroupId == group).Select(o => (Posture?)o.To).LastOrDefault();

    // Join me: the flotilla escorts his flagship (the escort's machinery: Escort intent, its leash round its station), its station on
    // her starboard quarter (the flotilla lies east of her as she steams north: 30 degrees off dead astern, 4 nm out: her group's spread
    // of 1.5 nm, 2 nm clear and 0.5 to pass), aimed where that will be as she steams north at 15 kn, at Ahead Full while it is far off
    // it; the second group and the enemy's commander as without the request. Her sunk, the leader of her group; none of his ships
    // afloat, the request ends.
    public static void JoinMeTakesStationOnHisFlagshipsQuarter()
    {
        BattlePicture Picture(double minutes) => Scene(minutes, 30, Enemy("cg", GeoPoint.Offset(Here, 90, 150)));
        var memory = new CommanderMemory { PlayerFlagship = "dd0", PlayerFlagshipGroup = 50 };
        List<CommandOrder> before = Look(Picture(10), new CommanderMemory { PlayerFlagship = "dd0", PlayerFlagshipGroup = 50 });
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.JoinMe));
        BattlePicture picture = Picture(10);
        List<CommandOrder> orders = Look(picture, memory);
        GroupPicture group = Flotilla(picture);
        UnitPicture dd0 = picture.Friends[0].Units[0];
        GeoPoint station = GeoPoint.Offset(dd0.Position, 180 - AllyRequests.JoinQuarterDeg, 1.5 + AllyRequests.JoinClearNm + AllyRequests.JoinPassNm);
        Assert.True(group.Intent == BattleIntent.Escort && group.JoinsFlagship && group.Guards == 50 && group.GuardAt is GeoPoint at && GeoPoint.DistanceNm(at, station) < 0.01,
                    $"an escort of his flagship, its station on her starboard quarter 4 nm out ({GeoPoint.DistanceNm(group.GuardAt ?? default, station):0.00} nm off it)");
        MoveOrder move = orders.OfType<MoveOrder>().SingleOrDefault(o => o.GroupId == 1);
        double off = GeoPoint.DistanceNm(group.Position, station), minutes = Math.Min(BattleCommander.LeadMinutes, off / 30 * 60);
        Assert.True(move != null && move.Telegraph == BattleOrders.AheadFull && GeoPoint.DistanceNm(move.To, GeoPoint.Offset(station, 0, 15 * minutes / 60)) < 0.1
                    && PostureOf(orders, 1) == Posture.Hold, $"to where its station will be, at Ahead Full ({Told(orders.Where(o => o.GroupId == 1))})");
        Assert.True(Of(orders, 2) == Of(before, 2), $"the second group as without it:\n{Of(orders, 2)}\n{Of(before, 2)}");
        // On station: at the telegraph matching her speed (15 of its 30 kn: Ahead Standard).
        BattlePicture there = Picture(11);
        Flotilla(there).Units[0].Position = GeoPoint.Offset(station, 150, 0.5);
        List<CommandOrder> kept = Look(there, memory);
        Assert.True(kept.OfType<MoveOrder>().Any(o => o.GroupId == 1 && o.Telegraph == BattleOrders.AheadStandard) || kept.OfType<TelegraphOrder>().Any(o => o.GroupId == 1 && o.Telegraph == BattleOrders.AheadStandard),
                    $"on station: her speed ({Told(kept.Where(o => o.GroupId == 1))})");
        // Her sunk: the leader of her group, dd1; none of his ships afloat: the request ends.
        BattlePicture sunk = Picture(12);
        sunk.Friends[0].Units.RemoveAt(0);
        Look(sunk, memory);
        Assert.True(Flotilla(sunk).JoinName == "dd1" && AllyRequests.Current(memory, 1) == AllyRequestKind.JoinMe, "her sunk: the leader of her group");
        BattlePicture gone = Picture(13);
        gone.Friends.Clear();
        List<CommandOrder> alone = Look(gone, memory);
        Assert.True(AllyRequests.Current(memory, 1) == AllyRequestKind.OwnJudgement && alone.OfType<GroupNote>().Any(n => n.GroupId == 1 && n.Reason.Contains("no ship of the player's")),
                    $"none of his ships afloat: the request ends ({Told(alone)})");
        Assert.True(AllyRequests.Flagship(Picture(1), "nobody", 0)?.Ship.Tag == "dd0", "(no Career flagship: the leader of his largest group)");
    }

    // ((Allied battle AI, package 4) Join me's telegraph is a band, not a line: Ahead Full beyond JoinFullNm (1.5 nm)
    // off its station, her speed's (Ahead Standard: 15 of its 30 kn) within JoinSlackNm (1 nm), between the two the one it had. A group
    // hovering between 1 and 1.5 nm keeps one telegraph across looks: on station, then 1.2 nm off, still her speed; 2 nm off, Ahead Full;
    // back to 1.2, still Ahead Full; 0.8, her speed again.
    public static void JoinMeKeepsOneTelegraphNearItsStation()
    {
        var memory = new CommanderMemory { PlayerFlagship = "dd0", PlayerFlagshipGroup = 50 };
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.JoinMe));
        int? At(double minutes, double off)
        {
            BattlePicture picture = Scene(minutes, 30, Enemy("cg", GeoPoint.Offset(Here, 90, 150)));
            GeoPoint station = GeoPoint.Offset(picture.Friends[0].Units[0].Position, 180 - AllyRequests.JoinQuarterDeg, 1.5 + AllyRequests.JoinClearNm + AllyRequests.JoinPassNm);
            Flotilla(picture).Units[0].Position = GeoPoint.Offset(station, 150, off);
            Look(picture, memory);
            return memory.Of(1).Telegraph;
        }
        var seen = new List<int?> { At(10, 0.5), At(11, 1.2), At(12, 2.0), At(13, 1.2), At(14, 0.8) };
        int std = BattleOrders.AheadStandard, full = BattleOrders.AheadFull;
        Assert.True(seen.SequenceEqual(new int?[] { std, std, full, full, std }),
                    $"one telegraph in the band, Ahead Full only beyond it: {string.Join(", ", seen)} (Standard {std}, Full {full})");
    }

    // A Join me sailed a minute at a time: the flotilla (one ship, `flotillaKn` at most) sails for the aim the commander gave it at its
    // telegraph's speed (Ahead Slow 5, Half 10, Standard 15, Full 25 kn, never above its own best), his formation (`ships`: each ship's
    // group, tag and place in the formation's own frame, nm to starboard and ahead of its reference point; dd0, his flagship, of group
    // 50; by default dd0 and dd1 1.5 nm astern of her) on `course` and `speed` at each minute, a ship gone once `sunk` says so. What is
    // checked at every minute: how near the flotilla came to any of his ships afloat, on which side of her course it was while within
    // 8 nm of her, when it first came within 1 nm of the point it sails for (its station, or the point held short of it), and whether
    // it was held short.
    private sealed class JoinRun
    {
        public CommanderMemory Memory;
        public double Least = double.MaxValue;
        public int Arrived = -1;
        public bool Blocked;
        public readonly List<(double Minute, double Side, double Nm)> Near = new List<(double, double, double)>();
        public readonly List<(double Minute, double? Course)> Placed = new List<(double, double?)>();
        // (The station of the last look, and where she was at that look; the point it sailed for at that look.)
        public GeoPoint Flotilla, Flagship, Station, StationOf, Goal;
    }

    private static readonly (int Group, string Tag, double Right, double Ahead)[] Pair = { (50, "dd0", 0, 0), (50, "dd1", 0, -1.5) };

    private static JoinRun Sail(GeoPoint flotilla, int minutes, Func<int, double> course, (int Group, string Tag, double Right, double Ahead)[] ships = null,
        Func<int, double> speed = null, double flotillaKn = 30, Func<int, string, bool> sunk = null, double readKn = 15, double fullKn = 25)
    {
        ships ??= Pair;
        speed ??= t => 15;
        var run = new JoinRun { Memory = new CommanderMemory { PlayerFlagship = "dd0", PlayerFlagshipGroup = 50 }, Flotilla = flotilla, Flagship = Here };
        AllyRequests.Ask(run.Memory, 1, Asked(AllyRequestKind.JoinMe));
        GeoPoint reference = Here;
        GeoPoint At(GeoPoint origin, double heading, double right, double ahead) =>
            right * right + ahead * ahead < 1e-9 ? origin : GeoPoint.Offset(origin, heading + Math.Atan2(right, ahead) * 180 / Math.PI, Math.Sqrt(right * right + ahead * ahead));
        for (int t = 0; t < minutes; t++)
        {
            double heading = course(t), kn = speed(t);
            var picture = new BattlePicture { SideId = Key, Minutes = 10 + t };
            var group = new GroupPicture { Id = 1, Name = "Escort Flotilla 3", Nation = "Generic", Intent = BattleIntent.Hold, Commanded = true, HoldsAt = Here, PlanTelegraph = BattleOrders.AheadStandard };
            UnitPicture ff1 = Ship("ff1", 2, 3, run.Flotilla, speed: readKn);
            ff1.MaxSpeedKn = flotillaKn;
            group.Units.Add(ff1);
            picture.Groups.Add(group);
            var afloat = new List<GeoPoint>();
            foreach (IGrouping<int, (int Group, string Tag, double Right, double Ahead)> his in ships.Where(s => sunk == null || !sunk(t, s.Tag)).GroupBy(s => s.Group))
            {
                var friend = new FriendPicture { Id = his.Key, Name = $"Group {his.Key}" };
                foreach (var s in his)
                {
                    GeoPoint at = At(reference, heading, s.Right, s.Ahead);
                    friend.Units.Add(Ship(s.Tag, 3, 6, at, course: heading, speed: kn));
                }
                picture.Friends.Add(friend);
            }
            BattleCommander.Plan(picture, null, run.Memory);
            if (!run.Memory.Requests.ContainsKey(1))
                break;
            UnitPicture flagship = picture.Friends.SelectMany(f => f.Units).FirstOrDefault(u => u.Tag == "dd0") ?? picture.Friends.First(f => f.Id == 50).Units[0];
            run.Flagship = flagship.Position;
            run.Station = group.GuardAt ?? run.Flotilla;
            run.StationOf = run.Flagship;
            run.Placed.Add((t, run.Memory.Requests[1].StationCourseDeg));
            run.Goal = AllyRequests.AroundHim(run.Flotilla, run.Station, group.KeepOut, heading).Goal;
            run.Blocked |= run.Memory.Requests[1].Blocked;
            if (run.Arrived < 0 && GeoPoint.DistanceNm(run.Flotilla, run.Goal) < 1)
                run.Arrived = t;
            GroupMemory own = run.Memory.Of(1);
            GeoPoint aim = own.Aim ?? run.Flotilla;
            double sails = Math.Min(flotillaKn, own.Telegraph switch { BattleOrders.AheadFull => fullKn, BattleOrders.AheadStandard => 15, BattleOrders.AheadHalf => 10, BattleOrders.AheadSlow => 5, _ => 15 });
            double step = Math.Min(sails / 60, GeoPoint.DistanceNm(run.Flotilla, aim));
            if (step > 1e-6)
                run.Flotilla = GeoPoint.Offset(run.Flotilla, GeoPoint.BearingDeg(run.Flotilla, aim), step);
            if (kn > 1e-6)
                reference = GeoPoint.Offset(reference, heading, kn / 60);
            foreach (var s in ships.Where(s => sunk == null || !sunk(t, s.Tag)))
            {
                GeoPoint ship = At(reference, heading, s.Right, s.Ahead);
                double nm = GeoPoint.DistanceNm(run.Flotilla, ship);
                run.Least = Math.Min(run.Least, nm);
            }
            GeoPoint her = At(reference, heading, 0, 0);
            if (GeoPoint.DistanceNm(run.Flotilla, her) < 8)
                run.Near.Add((t, AllyRequests.SideOf(her, run.Flotilla, heading), GeoPoint.DistanceNm(run.Flotilla, her)));
        }
        return run;
    }

    private static string Ran(JoinRun run) =>
        $"nearest {run.Least:0.00} nm, {(run.Arrived < 0 ? "never there" : $"there at {run.Arrived} min")}{(run.Blocked ? ", held short" : "")}, {GeoPoint.DistanceNm(run.Flotilla, run.Goal):0.0} nm off at the end";

    // Two of his groups in company, their circles overlapping (his A round her at 0,0 and B at 5 east 3
    // south, each 2 nm of spread: 4 nm circles), the station pushed out of B to about 4.25 east 7.4 south, the flotilla 20 nm dead
    // ahead: it goes round the two as one, never within 2 nm of any of their ships, and is on its station within 3 hours.
    public static void JoinMeGoesRoundTwoGroupsInCompany()
    {
        (int, string, double, double)[] two = { (50, "dd0", 0, 0), (50, "dd1", 2, 0), (50, "dd2", -2, 0), (60, "b0", 5, -3), (60, "b1", 7, -3), (60, "b2", 3, -3) };
        JoinRun run = Sail(GeoPoint.Offset(Here, 0, 20), 180, t => 0, two);
        Assert.True(run.Least >= AllyRequests.JoinClearNm - 1e-6 && run.Arrived >= 0 && !run.Blocked, $"round both, clear, and there: {Ran(run)}");
        Assert.True(GeoPoint.DistanceNm(run.StationOf, run.Station) > 7.5, $"(the station pushed out of B: {GeoPoint.DistanceNm(run.StationOf, run.Station):0.0} nm from her)");
        // A group inside both circles (between A and B): out by the nearest point clear of every circle, not straight out of one
        // circle into the other.
        GeoPoint Local(double right, double ahead) => GeoPoint.Offset(Here, Math.Atan2(right, ahead) * 180 / Math.PI, Math.Sqrt(right * right + ahead * ahead));
        var circles = new List<(GeoPoint Centre, double RadiusNm)> { (Here, 4), (Local(5, -3), 4) };
        JoinLeg leg = AllyRequests.AroundHim(Local(2.5, -1.5), Local(4.25, -7.4), circles, 0);
        Assert.True(leg.Round && circles.All(c => GeoPoint.DistanceNm(c.Centre, leg.Next) >= c.RadiusNm + AllyRequests.JoinPassNm - 0.01),
                    $"inside both: out to a point clear of both ({string.Join(", ", circles.Select(c => $"{GeoPoint.DistanceNm(c.Centre, leg.Next):0.0}"))} nm from their centres)");
    }

    // Three of his groups in a line 7.2 nm apart (circles overlapping) running out along her starboard quarter, so that the station is
    // pushed out beyond the second and the third: the flotilla, dead ahead, goes round all three as one, clear, and is there.
    // (Made so that the old way, one circle at a time, fails it.)
    public static void JoinMeGoesRoundThreeGroupsInALine()
    {
        var three = new List<(int, string, double, double)>();
        foreach (var (id, right, ahead) in new[] { (50, 0.0, 0.0), (60, 3.0, -7.0), (70, 9.0, -7.0) })
            three.AddRange(new[] { (id, id == 50 ? "dd0" : $"g{id}a", right, ahead), (id, $"g{id}b", right + 2, ahead), (id, $"g{id}c", right - 2, ahead) });
        JoinRun run = Sail(GeoPoint.Offset(Here, 0, 20), 180, t => 0, three.ToArray());
        Assert.True(run.Least >= AllyRequests.JoinClearNm - 1e-6 && run.Arrived >= 0 && !run.Blocked, $"round all three, clear, and there: {Ran(run)}");
        Assert.True(GeoPoint.DistanceNm(run.StationOf, run.Station) > 10, $"(the station beyond the second group: {GeoPoint.DistanceNm(run.StationOf, run.Station):0.0} nm from her)");
    }

    // (The 2 nm held whatever the group's speed is read at: led by the speed of the telegraph it is given, its legs
    // JoinPassNm outside his circles. A group read at 5 kn and run at 30 at Ahead Full, from dead ahead and round two groups in company:
    // never within 2 nm of his ships. And a straight leg through the gap of two of his groups merged into one (0.6 nm apart, under the
    // passing margin, though clear of both circles) is no way: round.)
    public static void JoinMeKeepsClearWhateverItsSpeed()
    {
        JoinRun ahead = Sail(GeoPoint.Offset(Here, 0, 20), 180, t => 0, readKn: 5, fullKn: 30);
        Assert.True(ahead.Least >= AllyRequests.JoinClearNm - 1e-6 && ahead.Arrived >= 0, $"from dead ahead, read at 5 kn, run at 30: {Ran(ahead)}");
        (int, string, double, double)[] two = { (50, "dd0", 0, 0), (50, "dd1", 2, 0), (50, "dd2", -2, 0), (60, "b0", 5, -3), (60, "b1", 7, -3), (60, "b2", 3, -3) };
        JoinRun round = Sail(GeoPoint.Offset(Here, 0, 20), 180, t => 0, two, readKn: 5, fullKn: 30);
        Assert.True(round.Least >= AllyRequests.JoinClearNm - 1e-6 && round.Arrived >= 0, $"round two groups, read at 5 kn, run at 30: {Ran(round)}");
        GeoPoint Local(double right, double north) => GeoPoint.Offset(Here, Math.Atan2(right, north) * 180 / Math.PI, Math.Sqrt(right * right + north * north));
        var gap = new List<(GeoPoint Centre, double RadiusNm)> { (Here, 4), (Local(8.6, 0), 4) };
        JoinLeg through = AllyRequests.AroundHim(Local(4.3, 10), Local(4.3, -10), gap, 0);
        Assert.True(through.Round && !through.Blocked, "the gap between two merged groups: no straight way through it");
    }

    // (No way at all (the flotilla ringed by his ships, their circles closing every gap): it holds where it is, and
    // the log says so in words of its own, not those of a station that cannot be cleared.)
    public static void JoinMeWithNoWayRoundHoldsAndSaysSo()
    {
        var memory = new CommanderMemory { PlayerFlagship = "dd0", PlayerFlagshipGroup = 50 };
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.JoinMe));
        var picture = new BattlePicture { SideId = Key, Minutes = 10 };
        var group = new GroupPicture { Id = 1, Name = "Escort Flotilla 3", Nation = "Generic", Intent = BattleIntent.Hold, Commanded = true, HoldsAt = Here };
        group.Units.Add(Ship("ff1", 2, 3, Here));
        picture.Groups.Add(group);
        for (int k = 0; k < 8; k++)
        {
            var ring = new FriendPicture { Id = 50 + k, Name = $"Group {50 + k}" };
            ring.Units.Add(Ship(k == 0 ? "dd0" : $"r{k}", 3, 6, GeoPoint.Offset(Here, 45 * k, 3.5), course: 0, speed: 15));
            picture.Friends.Add(ring);
        }
        IReadOnlyList<CommandOrder> told = BattleCommander.Plan(picture, null, memory);
        JoinLeg way = AllyRequests.AroundHim(Here, group.GuardAt ?? Here, group.KeepOut, 0);
        Assert.True(way.NoWay && way.Blocked && GeoPoint.DistanceNm(way.Next, Here) < 0.01, "ringed: no way, it holds where it is");
        Assert.True(told.OfType<GroupNote>().Any(n => n.GroupId == 1 && n.Reason.Contains("no way round his formation")) && !told.OfType<GroupNote>().Any(n => n.Reason.Contains("cannot be cleared")),
                    $"told in words of its own ({Told(told)})");
    }

    // A station no push can clear (a big group of his, 12 nm of spread, across her quarter 15 nm out: the station pushed 20 nm is still
    // inside it): the flotilla holds at the nearest point clear of his ships to it (held short, told in the log), never circling, never
    // within 2 nm of his ships, there within 3 hours.
    public static void JoinMeHoldsShortOfAStationThatCannotBeCleared()
    {
        double right = 15 * Math.Sin(150 * Math.PI / 180), ahead = 15 * Math.Cos(150 * Math.PI / 180);
        (int, string, double, double)[] wall =
        {
            (50, "dd0", 0, 0), (50, "dd1", 0, -1.5), (60, "w0", right, ahead), (60, "w1", right + 12, ahead), (60, "w2", right - 12, ahead), (60, "w3", right, ahead + 12),
            (60, "w4", right, ahead - 12),
        };
        JoinRun run = Sail(GeoPoint.Offset(Here, 0, 20), 180, t => 0, wall);
        Assert.True(run.Blocked && run.Least >= AllyRequests.JoinClearNm - 1e-6 && run.Arrived >= 0, $"held short, clear, and there: {Ran(run)}");
        var memory = new CommanderMemory { PlayerFlagship = "dd0", PlayerFlagshipGroup = 50 };
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.JoinMe));
        var picture = new BattlePicture { SideId = Key, Minutes = 10 };
        var group = new GroupPicture { Id = 1, Name = "Escort Flotilla 3", Nation = "Generic", Intent = BattleIntent.Hold, Commanded = true, HoldsAt = Here };
        group.Units.Add(Ship("ff1", 2, 3, GeoPoint.Offset(Here, 0, 20)));
        picture.Groups.Add(group);
        foreach (IGrouping<int, (int Group, string Tag, double Right, double Ahead)> his in wall.GroupBy(s => s.Item1))
        {
            var friend = new FriendPicture { Id = his.Key, Name = $"Group {his.Key}" };
            foreach (var s in his)
                friend.Units.Add(Ship(s.Tag, 3, 6, s.Right * s.Right + s.Ahead * s.Ahead < 1e-9 ? Here : GeoPoint.Offset(Here, Math.Atan2(s.Right, s.Ahead) * 180 / Math.PI, Math.Sqrt(s.Right * s.Right + s.Ahead * s.Ahead)), course: 0, speed: 15));
            picture.Friends.Add(friend);
        }
        IReadOnlyList<CommandOrder> told = BattleCommander.Plan(picture, null, memory);
        Assert.True(told.OfType<GroupNote>().Any(n => n.GroupId == 1 && n.Reason.Contains("cannot be cleared")), $"told in the log ({Told(told)})");
    }

    // (Robustness.) His flagship stopped; a flotilla slower than her; a wide screen (6 nm of spread round
    // her); his flagship sunk part way through (the station moves to the leader of her group): never within 2 nm of his ships; there
    // within 3 hours, but for the slower flotilla, which trails her clear of her formation and never gets ahead of her beam.
    public static void JoinMeHoldsUpWhenHeStopsIsFasterHasAWideScreenOrLosesHisFlagship()
    {
        JoinRun stopped = Sail(GeoPoint.Offset(Here, 0, 20), 180, t => 0, speed: t => 0);
        Assert.True(stopped.Least >= AllyRequests.JoinClearNm - 1e-6 && stopped.Arrived >= 0, $"her stopped: {Ran(stopped)}");
        JoinRun slower = Sail(GeoPoint.Offset(Here, 90, 10), 180, t => 0, flotillaKn: 12);
        Assert.True(slower.Least >= AllyRequests.JoinClearNm - 1e-6 && slower.Near.All(n => n.Side > 0), $"a slower flotilla: clear, on its own side ({Ran(slower)})");
        double bearing = ((GeoPoint.BearingDeg(slower.Flagship, slower.Flotilla) % 360) + 360) % 360;
        Assert.True(bearing > 90 && bearing < 270, $"(trailing her, abaft her beam: bearing {bearing:0} from her)");
        (int, string, double, double)[] wide = { (50, "dd0", 0, 0), (50, "s1", 6, 0), (50, "s2", -6, 0), (50, "s3", 0, 6), (50, "s4", 0, -6) };
        JoinRun screened = Sail(GeoPoint.Offset(Here, 0, 25), 180, t => 0, wide);
        Assert.True(screened.Least >= AllyRequests.JoinClearNm - 1e-6 && screened.Arrived >= 0 && GeoPoint.DistanceNm(screened.StationOf, screened.Station) >= 8.5 - 0.01,
                    $"a wide screen: clear, there, its station outside it ({Ran(screened)}; station {GeoPoint.DistanceNm(screened.StationOf, screened.Station):0.0} nm from her)");
        JoinRun lost = Sail(GeoPoint.Offset(Here, 0, 20), 180, t => 0, sunk: (t, tag) => tag == "dd0" && t >= 60);
        GeoPoint dd1 = lost.StationOf;
        Assert.True(lost.Least >= AllyRequests.JoinClearNm - 1e-6 && lost.Arrived >= 0 && GeoPoint.DistanceNm(lost.Flotilla, lost.Station) < 2,
                    $"her sunk at 60 min: clear, on the new leader's station ({Ran(lost)})");
    }

    // (A group ahead of him must not run head-on through his formation.) The flotilla 20 nm dead ahead of his flagship as
    // she steams north at 15 kn, asked to join him: it never comes within JoinClearNm of either of his ships, passes down her starboard
    // side (its own: dead ahead counts as starboard) and ends on her starboard quarter.
    public static void JoinMeFromDeadAheadPassesClearOfHisFormation()
    {
        JoinRun run = Sail(GeoPoint.Offset(Here, 0, 20), 90, t => 0);
        Assert.True(run.Least >= AllyRequests.JoinClearNm - 1e-6, $"never within {AllyRequests.JoinClearNm} nm of his ships ({run.Least:0.00} nm at the nearest)");
        Assert.True(run.Near.Count > 0 && run.Near.All(n => n.Side > 0), $"down her starboard side ({string.Join(", ", run.Near.Where(n => n.Side < 0).Take(5).Select(n => $"{n.Minute} min port {n.Nm:0.0} nm"))})");
        double quarter = ((GeoPoint.BearingDeg(run.StationOf, run.Station) % 360) + 360) % 360;
        Assert.True(Math.Abs(quarter - (180 - AllyRequests.JoinQuarterDeg)) < 1 && GeoPoint.DistanceNm(run.Flotilla, run.Station) < 4,
                    $"on her starboard quarter at the end (station on {quarter:0}, the flotilla {GeoPoint.DistanceNm(run.Flotilla, run.Station):0.0} nm off it)");
        // Mutated, the old straight leg: it would have run through her (checked here, so that the test is known to see it).
        JoinLeg leg = AllyRequests.AroundHim(GeoPoint.Offset(Here, 0, 20), GeoPoint.Offset(Here, 180 - AllyRequests.JoinQuarterDeg, 4), new List<(GeoPoint, double)> { (Here, 3.5) }, 0);
        Assert.True(leg.Round && !leg.Blocked && AllyRequests.SideOf(Here, leg.Next, 0) > 0, "(the straight leg from dead ahead crosses her: a way round, to starboard)");
    }

    // (A group on station must not see its station jump 8 nm when he reverses course, and run through his flagship.) The
    // flotilla on her starboard quarter; at 30 min she turns to 180. For JoinTurnMinutes it keeps the station placed for her old
    // course (no jump); then the station is placed again on the quarter of her new course the flotilla is on (its port side now, the
    // east), and it goes round her on that side: never within JoinClearNm of her ships, never on her west (starboard now) within 8 nm.
    public static void JoinMeKeepsItsQuarterWhenHeTurns()
    {
        JoinRun run = Sail(GeoPoint.Offset(Here, 150, 4.5), 90, t => t < 30 ? 0 : 180);
        Assert.True(run.Least >= AllyRequests.JoinClearNm - 1e-6, $"never within {AllyRequests.JoinClearNm} nm of his ships ({run.Least:0.00} nm at the nearest)");
        Assert.True(run.Placed.Where(p => p.Minute < 30 + AllyRequests.JoinTurnMinutes).All(p => p.Course == 0)
                    && run.Placed.Where(p => p.Minute >= 30 + AllyRequests.JoinTurnMinutes).All(p => p.Course == 180),
                    $"the station placed again only once she has held her new course {AllyRequests.JoinTurnMinutes:0} min ({string.Join(", ", run.Placed.Where(p => p.Minute >= 28 && p.Minute <= 37).Select(p => $"{p.Minute}:{p.Course}"))})");
        Assert.True(run.Near.Where(n => n.Minute >= 30).All(n => n.Side < 0), $"on her port side (the east) after the turn ({string.Join(", ", run.Near.Where(n => n.Minute >= 30 && n.Side > 0).Take(5).Select(n => $"{n.Minute} min {n.Nm:0.0} nm"))})");
        double quarter = ((GeoPoint.BearingDeg(run.StationOf, run.Station) % 360) + 360) % 360;
        Assert.True(Math.Abs(quarter - (180 + 180 + AllyRequests.JoinQuarterDeg) % 360) < 1 && GeoPoint.DistanceNm(run.Flotilla, run.Station) < 4,
                    $"on her port quarter at the end (station on {quarter:0}, the flotilla {GeoPoint.DistanceNm(run.Flotilla, run.Station):0.0} nm off it)");
    }

    // Hold back: out of the cruiser's reach (its 65 nm and the doctrine's 10), standing off it; no salvo of its own (its ships no
    // shooters), the player's group no support in its odds; with nothing able to reach it, where it was. A deck of its group flies no
    // strike nor search; it does again on its own judgement.
    public static void HoldBackKeepsOutOfReachWeaponsTight()
    {
        GeoPoint cruiser = GeoPoint.Offset(Here, 90, 50);
        BattlePicture Picture(double minutes) => Scene(minutes, 15, Enemy("cg", cruiser));
        List<CommandOrder> before = Look(Picture(10), new CommanderMemory());
        var memory = new CommanderMemory();
        BattlePicture free = Picture(10);
        Assert.True(SalvoPlanner.Shooters(free, memory).Any(s => s.Tag == "ff1") && BattleOdds.Friends(free, Generic, Flotilla(free)) > 0, "(on its own judgement: shooters, his group its support)");
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.HoldBack));
        BattlePicture picture = Picture(10);
        List<CommandOrder> orders = Look(picture, memory);
        MoveOrder move = orders.OfType<MoveOrder>().SingleOrDefault(o => o.GroupId == 1);
        Assert.True(PostureOf(orders, 1) == Posture.StandOff && move != null && GeoPoint.DistanceNm(move.To, cruiser) >= 65 + Generic.StandOffMarginNm - 0.1,
                    $"out of its reach ({Told(orders.Where(o => o.GroupId == 1))})");
        Assert.True(!SalvoPlanner.Shooters(picture, memory).Any(s => s.Tag == "ff1" || s.Tag == "ff2") && !orders.OfType<SalvoOrder>().Any(), $"no salvo of its own ({Told(orders)})");
        Assert.True(BattleOdds.Friends(picture, Generic, Flotilla(picture)) == 0, "the player no support in its odds");
        Assert.True(Of(orders, 2) == Of(before, 2), $"the second group as without it:\n{Of(orders, 2)}\n{Of(before, 2)}");
        // Nothing able to reach it: where it was, at Ahead Slow.
        BattlePicture clear = Scene(11, 15, Enemy("cg", GeoPoint.Offset(Here, 90, 200)));
        Flotilla(clear).Units[0].Position = GeoPoint.Offset(Here, 270, 3);
        memory.Requests[1].HoldAt = null;
        List<CommandOrder> holds = Look(clear, memory);
        Assert.True(memory.Requests[1].HoldAt is GeoPoint at && GeoPoint.DistanceNm(at, Flotilla(clear).Position) < 0.01
                    && holds.OfType<MoveOrder>().Any(o => o.GroupId == 1 && GeoPoint.DistanceNm(o.To, at) < 0.01) && PostureOf(holds, 1) == Posture.Hold,
                    $"nothing able to reach it: holds where it is ({Told(holds.Where(o => o.GroupId == 1))})");

        // Its deck: no strike, no search; on its own judgement, a strike.
        BattlePicture Decked(double minutes)
        {
            BattlePicture p = Scene(minutes, 200, Enemy("cg", GeoPoint.Offset(Here, 90, 150)));
            UnitPicture carrier = Ship("cv", 3, 2, GeoPoint.Offset(Here, 0, 1));
            carrier.Role = ContactRole.Carrier;
            Flotilla(p).Units.Add(carrier);
            p.Decks.Add(Deck("cv", Here, ("wp_tu-22m", 20)));
            return p;
        }
        var air = new CommanderMemory();
        AllyRequests.Ask(air, 1, Asked(AllyRequestKind.HoldBack));
        BattlePicture held = Decked(10);
        AllyRequests.Apply(held, air);
        IReadOnlyList<CommandOrder> none = AirCommander.Plan(held, air);
        Assert.True(!none.OfType<StrikeOrder>().Any() && !none.OfType<ScoutOrder>().Any() && AllyRequests.HeldBackDecks(held).Contains("cv"), $"held back: no strike, no search from its deck ({Told(none)})");
        IReadOnlyList<CommandOrder> struck = AirCommander.Plan(Decked(10), new CommanderMemory());
        Assert.True(struck.OfType<StrikeOrder>().Any(), $"(on its own judgement: a strike from it: {Told(struck)})");
    }

    // A deck held back flies no ASW sortie either: a hunt on a submarine 20 nm off, a helicopter
    // deck in the flotilla (its frigate's), the side's ASW commander's whole look (its hunts, then its aircraft): no helicopter from it
    // under Hold back; one on its own judgement.
    public static void AHeldBackDeckFliesNoAswSortie()
    {
        IReadOnlyList<CommandOrder> Hunt(AllyRequestKind? asked)
        {
            BattlePicture picture = Scene(10, 200);
            picture.Contacts.Add(new ContactPicture { Key = "ss", Kind = TrackKind.Submarine, Position = GeoPoint.Offset(Here, 45, 20), Classified = true, Name = "submarine contact" });
            var deck = new DeckPicture { Tag = "ff1", Name = "ff1", Nation = "Generic", Kind = DeckKind.Cvs, Position = Here };
            var helos = new AboardPicture { Type = "sh-60", Count = 3, Helicopter = true };
            helos.Loadouts.Add(new LoadoutPicture { Name = "ASW", Ready = 3, Role = DynamicCampaignMod.Core.AI.AirRole.Asw, RadiusNm = 100 });
            deck.Aboard.Add(helos);
            picture.AswDecks.Add(deck);
            var memory = new CommanderMemory();
            if (asked is AllyRequestKind kind)
                AllyRequests.Ask(memory, 1, Asked(kind));
            var orders = new List<CommandOrder>(AswCommander.Hunts(picture, memory));
            orders.AddRange(AswCommander.Air(picture, memory));
            return orders;
        }
        IReadOnlyList<CommandOrder> free = Hunt(null), held = Hunt(AllyRequestKind.HoldBack);
        Assert.True(free.OfType<AswLaunchOrder>().Any(l => l.DeckTag == "ff1"), $"(on its own judgement: a helicopter from it: {Told(free)})");
        Assert.True(!held.OfType<AswLaunchOrder>().Any(l => l.DeckTag == "ff1") && held.OfType<HuntNote>().Any(), $"held back: none from it, the hunt still made ({Told(held)})");
    }

    // A request is answered on the group's own flags, not those its current request put on the
    // picture: a senior commander held back (the player no support in its odds while it holds back) asked to withdraw weighs the fight
    // with his group in support, as when not held back: clearly winning, refused; its flag put back after the answer.
    public static void AnAnswerIsWeighedOnTheGroupsOwnFlags()
    {
        BattlePicture picture = Scene(10, 15, Even);
        var memory = new CommanderMemory();
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.HoldBack));
        AllyRequests.Apply(picture, memory);
        Assert.True(Flotilla(picture).FriendsApart, "(held back: his group no support in its odds)");
        AllyAnswer answer = AllyRequests.Answer(Asked(AllyRequestKind.Withdraw), picture, Flotilla(picture), Seniority.Senior, null, memory);
        Assert.True(!answer.Accepted && answer.Reply == AllyReply.Winning && Flotilla(picture).FriendsApart, $"weighed with his group in support: winning, refused ({answer.Reply}); the flag put back");
    }

    // A deck of the allies' for the air commander (AlliedCommandTests' deck): its types aboard, every loadout ready for a strike and a CAP.
    private static readonly FixedCatalog Catalog = new FixedCatalog();

    private static DeckPicture Deck(string tag, GeoPoint at, params (string Type, int Count)[] aboard)
    {
        var read = new AirPictures.DeckRead { Tag = tag, Name = tag, Nation = "Generic", Kind = DeckKind.Carrier, Position = at };
        foreach (var (type, count) in aboard)
        {
            var a = new AirPictures.AboardRead { Type = type, Count = count };
            foreach (LoadoutSpec loadout in Catalog.Aircraft(type).Loadouts)
                a.Loadouts.Add(new AirPictures.LoadoutRead { Name = loadout.Name, Ready = count, StrikeReady = count, CapReady = count });
            read.Aboard.Add(a);
        }
        return AirPictures.Deck(Catalog, read);
    }

    // Withdraw: it leaves away from the enemy at once (not held by its dwell), and not for good: on its own judgement again, it is
    // weighed afresh on its campaign orders and comes back. Own judgement on a group under no request: as if never asked.
    public static void WithdrawLeavesAndOwnJudgementBringsItBack()
    {
        BattlePicture Picture(double minutes) => Scene(minutes, 15, Enemy("cg", GeoPoint.Offset(Here, 90, 50)));
        var memory = new CommanderMemory();
        List<CommandOrder> first = Look(Picture(10), memory);
        Posture? own = PostureOf(first, 1);
        Assert.True(own != null && own != Posture.Withdraw, $"(on its own: it fights, {own})");
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.Withdraw));
        List<CommandOrder> leaves = Look(Picture(11), memory);
        Assert.True(PostureOf(leaves, 1) == Posture.Withdraw && leaves.OfType<WithdrawOrder>().Any(o => o.GroupId == 1) && !memory.Of(1).Final,
                    $"asked to withdraw within its dwell: it leaves at once, not for good ({Told(leaves.Where(o => o.GroupId == 1))})");
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.OwnJudgement));
        List<CommandOrder> back = Look(Picture(12), memory);
        Assert.True(PostureOf(back, 1) is Posture p && p != Posture.Withdraw && !memory.Requests.ContainsKey(1),
                    $"on its own judgement: back in the fight, the request gone ({Told(back.Where(o => o.GroupId == 1))})");
        // With nothing of the enemy's known, it would have kept leaving for want of something to turn back for: back to its task.
        var quiet = new CommanderMemory();
        Look(Scene(10), quiet);
        AllyRequests.Ask(quiet, 1, Asked(AllyRequestKind.Withdraw));
        Assert.True(PostureOf(Look(Scene(11), quiet), 1) == Posture.Withdraw, "(nothing known: it leaves as asked)");
        AllyRequests.Ask(quiet, 1, Asked(AllyRequestKind.OwnJudgement));
        List<CommandOrder> task = Look(Scene(12), quiet);
        Assert.True(PostureOf(task, 1) == Posture.Hold && task.OfType<ReturnOrder>().Any(o => o.GroupId == 1),
                    $"nothing known, on its own judgement: back to its task, not leaving on ({Told(task.Where(o => o.GroupId == 1))})");
        // Own judgement on a group never asked anything: nothing changes.
        var asked = new CommanderMemory();
        AllyRequests.Ask(asked, 1, Asked(AllyRequestKind.OwnJudgement));
        Assert.True(Told(Look(Picture(10), asked)) == Told(Look(Picture(10), new CommanderMemory())), "Own judgement unasked: as before");
    }

    // Attack this: the contact the player named is its target, though its doctrine puts a carrier 10 nm farther first; its ships' salvo
    // target; its deck's strike first on it; the second group and the enemy commander's plan as without it.
    public static void AttackThisMakesTheContactItsFirstTarget()
    {
        BattlePicture Picture(double minutes) => Scene(minutes, 200, Enemy("cg", GeoPoint.Offset(Here, 90, 40), 0, 2), Enemy("cv", GeoPoint.Offset(Here, 80, 50), 0, 2, role: ContactRole.Carrier));
        var own = new CommanderMemory();
        List<CommandOrder> before = Look(Picture(10), own);
        Assert.True(own.Of(1).TargetKey == "cv", $"(on its own: the carrier first, {own.Of(1).TargetKey})");
        var memory = new CommanderMemory();
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.Attack, "cg"));
        BattlePicture picture = Picture(10);
        List<CommandOrder> orders = Look(picture, memory);
        Assert.True(memory.Of(1).TargetKey == "cg" && PostureOf(orders, 1) == Posture.Close && orders.OfType<PostureOrder>().Last(o => o.GroupId == 1).Reason.Contains("as the player asked"),
                    $"asked: the cg its target, closing ({Told(orders.Where(o => o.GroupId == 1))})");
        Assert.True(SalvoPlanner.Shooters(picture, memory).Where(s => s.GroupId == 1).All(s => s.Target == "cg"), "its ships' salvo target");
        Assert.True(Of(orders, 2) == Of(before, 2), "the second group as without it");

        // Its deck's strike: on the cg first, though the carrier is its doctrine's first.
        BattlePicture Decked()
        {
            BattlePicture p = Scene(10, 200, Enemy("cg", GeoPoint.Offset(Here, 90, 150), 0, 2), Enemy("cv", GeoPoint.Offset(Here, 80, 150), 0, 2, role: ContactRole.Carrier));
            Flotilla(p).Units.Add(Ship("deck", 3, 2, GeoPoint.Offset(Here, 0, 1)));
            p.Decks.Add(Deck("deck", Here, ("wp_tu-22m", 20)));
            return p;
        }
        StrikeOrder strike = AirCommander.Plan(Decked(), new CommanderMemory()).OfType<StrikeOrder>().FirstOrDefault();
        Assert.True(strike?.TargetKey == "cv", $"(on its own: the carrier struck first, {strike?.TargetKey})");
        var air = new CommanderMemory();
        AllyRequests.Ask(air, 1, Asked(AllyRequestKind.Attack, "cg"));
        BattlePicture decked = Decked();
        AllyRequests.Apply(decked, air);
        StrikeOrder asked = AirCommander.Plan(decked, air).OfType<StrikeOrder>().FirstOrDefault();
        Assert.True(asked?.TargetKey == "cg", $"asked: its deck's strike on the cg ({asked?.TargetKey})");

        // The enemy's commander: its picture and plan the same whatever the allies were asked (its own memory, which no request reaches).
        string EnemyPlan()
        {
            var red = new BattlePicture { SideId = Red, Minutes = 10 };
            var kirov = new GroupPicture { Id = 9, Name = "Kirov Group", Nation = "Soviet", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = GeoPoint.Offset(Here, 90, 40) };
            kirov.Units.Add(Ship("kirov", 6, 9, GeoPoint.Offset(Here, 90, 40)));
            red.Groups.Add(kirov);
            red.Contacts.Add(Enemy("ff1", Here));
            var mine = new CommanderMemory();
            string said = Told(Look(red, mine));
            Assert.True(mine.Requests.Count == 0, "(the enemy's memory: no request)");
            return said;
        }
        // ((An 'Attacking track N' row) Its menu's greyed row while it attacks: the track number of
        // its "Engaging track N." answer; none of the four request rows ticked (Current: the attack); gone under any other request.)
        Assert.True(AllyRequests.AttackingRow(memory, 1) == "Attacking track 7016" && AllyRequests.Current(memory, 1) == AllyRequestKind.Attack
                    && AllyRequests.Words(AllyReply.Engaging, "Escort Flotilla 3", "Escort Flotilla 3", memory.Requests[1].Track) == "Escort Flotilla 3: Engaging track 7016.",
                    "while it attacks: \"Attacking track 7016\", the number of its answer");
        Assert.True(AllyRequests.AttackingRow(memory, 2) == null && AllyRequests.AttackingRow(null, 1) == null, "(no row for a group not attacking)");
        string quiet = EnemyPlan();
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.HoldBack));
        Assert.True(AllyRequests.AttackingRow(memory, 1) == null, "another request: the row gone");
        Assert.True(EnemyPlan() == quiet, "the enemy's plan as without the allies' requests");
    }

    // --- 6. Where requests live; their end ----------------------------------------------------------------------------------------------

    // A request is the allied commander's memory alone: no member of a BattleUnit, the plan or its engagement holds one (nothing reaches
    // BattleExit, the readback or the auto-resolve), and BattleExit reads no commander's memory.
    public static void RequestsLiveInTheCommandersMemoryAlone()
    {
        bool Holds(Type type) => type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Any(f => f.FieldType == typeof(AllyRequest) || f.FieldType.IsGenericType && f.FieldType.GetGenericArguments().Contains(typeof(AllyRequest)) || f.Name.Contains("Request"));
        Assert.True(!Holds(typeof(BattleUnit)) && !Holds(typeof(BattlePlan)) && !Holds(typeof(Engagement)), "no request on a battle unit, the plan or its engagement");
        Assert.True(typeof(CommanderMemory).GetField("Requests")?.FieldType == typeof(Dictionary<int, AllyRequest>), "(in the commander's memory)");
        string exit = string.Join("\n", File.ReadAllLines(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Core", "Sim", "BattleExit.cs"))
                                             .Where(l => !l.TrimStart().StartsWith("//")));
        Assert.True(!exit.Contains("CommanderMemory") && !exit.Contains("AllyRequest"), "BattleExit reads no commander's memory");
    }

    // An Attack this ends when its contact is no longer held as a target (lost, stale or watched sunk): the group on its own
    // judgement again, a line in the log, none to the player. A group gone (sunk, or no longer commanded) drops its request.
    public static void AnAttackEndsWithItsContact()
    {
        var memory = new CommanderMemory();
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.Attack, "cg"));
        List<CommandOrder> on = Look(Scene(10, 200, Enemy("cg", GeoPoint.Offset(Here, 90, 40))), memory);
        Assert.True(memory.Of(1).TargetKey == "cg" && AllyRequests.TargetOf(memory, 1) == "cg", "(on it)");
        List<CommandOrder> lost = Look(Scene(11, 200, Enemy("cg", GeoPoint.Offset(Here, 90, 40), age: Generic.StaleMinutes + 1)), memory);
        Assert.True(!memory.Requests.ContainsKey(1) && AllyRequests.Current(memory, 1) == AllyRequestKind.OwnJudgement
                    && lost.OfType<GroupNote>().Any(n => n.GroupId == 1 && n.Reason.Contains("over")), $"its track stale: the request over ({Told(lost.OfType<GroupNote>())})");
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.Attack, "cg"));
        Look(Scene(12, 200), memory);
        Assert.True(!memory.Requests.ContainsKey(1) && AllyRequests.AttackingRow(memory, 1) == null, "watched sunk (no longer a contact): over, the menu's attacking row gone");
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.HoldBack));
        BattlePicture sunk = Scene(13, 200);
        Flotilla(sunk).Units.Clear();
        Look(sunk, memory);
        Assert.True(!memory.Requests.ContainsKey(1), "its group sunk: dropped");
        AllyRequests.Ask(memory, 2, Asked(AllyRequestKind.HoldBack));
        BattlePicture released = Scene(14, 200);
        released.Group(2).Commanded = false;
        Look(released, memory);
        Assert.True(!memory.Requests.ContainsKey(2), "no longer commanded: dropped");
    }

    // A group under a request is out of the side plan's roles and hunts no submarine for the side.
    public static void AGroupUnderARequestIsInNoRoleAndNoHunt()
    {
        BattlePicture picture = Scene(10, 200, Enemy("cg", GeoPoint.Offset(Here, 90, 40)));
        var memory = new CommanderMemory();
        Assert.True(SidePlan.Fighting(picture, memory).Any(g => g.Id == 1), "(on its own: one of its side's fighting groups)");
        foreach (UnitPicture ship in Flotilla(picture).Units)
            ship.Weapons.Add(new WeaponPicture { Ammo = "asroc", Kind = WeaponKind.AntiSubmarine, Rounds = 8, Full = 8, RangeNm = 5 });
        Flotilla(picture).Units[0].Sonar = true;
        Assert.True(AswCommander.MayHunt(Flotilla(picture), memory), "(on its own: it may hunt)");
        AllyRequests.Ask(memory, 1, Asked(AllyRequestKind.Attack, "cg"));
        Assert.True(!SidePlan.Fighting(picture, memory).Any(g => g.Id == 1) && !AswCommander.MayHunt(Flotilla(picture), memory), "under a request: no role, no hunt");
    }
}

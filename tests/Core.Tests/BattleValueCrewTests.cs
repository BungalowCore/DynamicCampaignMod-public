using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// (0.25, Battle AI overhaul, package I: campaign value, damaged ships, crew skill) On
// built pictures: the thresholds weighed by value and task (a Kirov against a lone frigate, a cheap group on a vital task), logged once a
// change; the side plan's main effort and decoy by value; a damaged ship sent home with one escort on deep water, out of its group's
// picture once formed, its escort back when clear, never the last escort of a carrier, a damaged carrier covered home, a cripple that
// leads handing its lead and its way over. On the campaign: crews by nation, veterans at 3 and 8 battles and their caps, battles counted
// by the result, an older save's hulls at 0, the mission's CrewSkill lines. (The formation levers: in-game checks.)
internal static class BattleValueCrewTests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    private static UnitPicture Ship(string tag, int aaw, int asuw, int asw = 3, double value = 0, ContactRole role = ContactRole.Combatant, double damage = 0,
        GeoPoint? at = null, double speed = 15)
    {
        var unit = new UnitPicture
        {
            Tag = tag, UnitIni = "x_" + tag, Name = tag, Position = at ?? Here, SpeedKn = speed, MaxSpeedKn = 30, Rating = new AutoResolve.Rating(aaw, asuw, asw, 0), Role = role,
            Value = value, BattleDamage = damage, Damage = damage,
        };
        unit.Weapons.Add(new WeaponPicture { Ammo = "ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = 8, Full = 8 });
        return unit;
    }

    private static GroupPicture Group(int id, string nation, BattleIntent intent, params UnitPicture[] ships)
    {
        var group = new GroupPicture { Id = id, Name = $"Group {id}", Nation = nation, Intent = intent, Commanded = true, HoldsAt = ships[0].Position, PlanTelegraph = BattleOrders.AheadStandard };
        group.Units.AddRange(ships);
        return group;
    }

    private static ContactPicture Enemy(string key, GeoPoint at, int aaw, int asuw, double value = 0) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = at, Classified = true, Identified = true, Rating = new AutoResolve.Rating(aaw, asuw, 3, 0),
            ReachNm = 65, WeaponReachNm = 65, Role = ContactRole.Combatant, Name = key, Value = value,
        };

    private static BattlePicture Picture(double minutes, IEnumerable<GroupPicture> groups, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes };
        picture.Groups.AddRange(groups);
        picture.Contacts.AddRange(contacts);
        return picture;
    }

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    private static Posture? PostureOf(CommanderMemory memory, int id) => memory.Of(id).Posture;

    // (1.) A Soviet Kirov (12 ASuW, 6 AAW: strength 15) attacking a lone frigate 40 nm off (strength 11): odds 1.36, over its doctrine's
    // CloseOdds (1.2). Worth nothing known, it closes; worth ten times the frigate to the campaign, its thresholds are 10^0.15 = 1.41 times
    // its doctrine's (1.70 to close): it doesn't, and says why once (not again at the next look with the same picture).
    public static void AValuableGroupNeedsBetterOddsAgainstACheapTarget()
    {
        GroupPicture Kirov(double value) => Group(1, "Soviet", BattleIntent.Attack, Ship("kirov", 6, 12, value: value));
        ContactPicture Frigate(double value) => Enemy("frigate", GeoPoint.Offset(Here, 0, 40), 6, 8, value);
        BattlePicture plain = Picture(10, new[] { Kirov(0) }, Frigate(0));
        double odds = BattleOdds.Odds(plain, Doctrine.Soviet, plain.Groups[0], plain.Contacts).Odds;
        Assert.True(odds >= Doctrine.Soviet.CloseOdds && odds < Doctrine.Soviet.CloseOdds * Math.Pow(10, 0.15), $"(odds {odds:0.00} between its CloseOdds and 1.41 times them)");
        var unvalued = new CommanderMemory();
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(plain, null, unvalued);
        Assert.True(PostureOf(unvalued, 1) == Posture.Close && !look.OfType<GroupNote>().Any(), $"no value known: it closes, nothing weighed ({Said(look)})");

        var valued = new CommanderMemory();
        look = BattleCommander.Plan(Picture(10, new[] { Kirov(1000) }, Frigate(100)), null, valued);
        var (factor, why) = CampaignValue.Risk(Picture(10, new[] { Kirov(1000) }, Frigate(100)), Doctrine.Soviet, Kirov(1000), new[] { Frigate(100) });
        Assert.True(Math.Abs(factor - Math.Pow(10, 0.15)) < 1e-9 && why.Contains("1000") && why.Contains("100"), $"its factor 1.41 ({factor:0.000}: {why})");
        Assert.True(PostureOf(valued, 1) != Posture.Close && look.OfType<GroupNote>().Count(n => n.Reason.Contains("x1.41")) == 1,
                    $"worth ten times its target: it doesn't close, and says why ({Said(look)})");
        IReadOnlyList<CommandOrder> again = BattleCommander.Plan(Picture(11, new[] { Kirov(1000) }, Frigate(100)), null, valued);
        Assert.True(!again.OfType<GroupNote>().Any(), $"told once a change ({Said(again)})");
        // (Overwhelming odds still close: three frigates' worth of strength more.)
        var strong = new CommanderMemory();
        BattleCommander.Plan(Picture(10, new[] { Group(1, "Soviet", BattleIntent.Attack, Ship("kirov", 6, 12, value: 1000), Ship("slava", 6, 12, value: 600)) }, Frigate(100)), null, strong);
        Assert.True(PostureOf(strong, 1) == Posture.Close, "overwhelming odds (2.7): it closes all the same");
    }

    // (1.) A cheap US frigate group (strength 11) on a vital task (a convoy's escort, a landing) against a destroyer worth three times it
    // (strength 11): odds 1.0, short of its doctrine's 1.3 on a routine task; on a vital one its thresholds are 0.7 times its doctrine's
    // (0.91 to close): it closes. A minor task makes it more careful (1.15).
    public static void ACheapGroupOnAVitalTaskAcceptsWorseOdds() => CheapGroup();

    // (A costly JMSDF group on a minor task against cheap boats (its factor 1.75) at odds 1.18: its withdraw threshold
    // weighed would be 1.23, above even odds; capped at 1.0 it doesn't leave odds in its favour.)
    public static void ValueNeverMakesAGroupLeaveOddsInItsFavour()
    {
        GroupPicture Dd()
        {
            GroupPicture g = Group(1, "Japan", BattleIntent.Attack, Ship("dd", 6, 10, value: 2000));
            g.Mission = MissionWeight.Minor;
            return g;
        }
        ContactPicture boats = Enemy("boats", GeoPoint.Offset(Here, 0, 40), 6, 8, 100);
        BattlePicture picture = Picture(10, new[] { Dd() }, boats);
        double odds = BattleOdds.Odds(picture, Doctrine.Japanese, picture.Groups[0], picture.Contacts).Odds;
        double factor = CampaignValue.Risk(picture, Doctrine.Japanese, Dd(), new[] { boats }).Factor;
        Assert.True(Math.Abs(factor - CampaignValue.MaxRisk) < 1e-9 && odds > 1 && odds < Doctrine.Japanese.WithdrawOdds * factor,
                    $"(factor {factor:0.00}, odds {odds:0.00} above 1 and below {Doctrine.Japanese.WithdrawOdds * factor:0.00})");
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(picture, null, memory);
        Assert.True(PostureOf(memory, 1) != Posture.Withdraw && CampaignValue.Leave(Doctrine.Japanese.WithdrawOdds, factor) == 1.0
                    && Math.Abs(CampaignValue.Leave(Doctrine.Japanese.WithdrawOdds, 0.8) - Doctrine.Japanese.WithdrawOdds * 0.8) < 1e-12, $"it doesn't withdraw ({Said(look)})");
    }

    // (After a battle, a task force goes on where its main body ended, not where the ship it sent home did (its first
    // ship by order).
    public static void AGroupGoesOnWhereItsMainBodyEnded()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 60));
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze), AiInBattleTests.Deploy(desron));
        List<BattleUnit> ships = plan.Units.Where(u => u.TaskForce == frunze).OrderBy(u => u.ShipIndex).ToList();
        GeoPoint home = GeoPoint.Offset(frunze.Position, 0, 80), main = GeoPoint.Offset(frunze.Position, 180, 15);
        var ended = plan.Units.ToDictionary(u => u.Tag, u => u.Position);
        ended[ships[0].Tag] = home;
        foreach (BattleUnit ship in ships.Skip(1))
            ended[ship.Tag] = main;
        sim.Battles.Apply(plan, new HashSet<string>(), 1, ended: ended, sentHome: new HashSet<string> { ships[0].Tag });
        Assert.True(ships.Count >= 2 && GeoPoint.DistanceNm(frunze.Position, main) < 5, $"where its main body ended ({GeoPoint.DistanceNm(frunze.Position, main):0.0} nm off it)");
    }

    // ((Wings at their ship's crew) A destroyer's helicopters fly at its crew too: its lines as
    // the game's flight deck loads them for the variant written (the variant's own, else the class's [AirGroup], never the Default
    // variant's), none for a Random variant of a class whose variants carry their own (unknown: the game's own), none for a carrier with
    // a kept wing (Lines' own) or with nothing aboard; in the mission, its squadrons at its crew.
    public static void ADestroyersHelicoptersFlyAtItsCrew()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 60));
        Hull dd = desron.Ships[0];
        ShipSpec Helos(bool variants)
        {
            ShipSpec spec = sim.Catalog.Ship(dd.UnitIni);
            spec.WingLines[""] = new Dictionary<string, string> { ["usn_sh-2f"] = "Squadron1,1" };
            if (variants)
                spec.WingLines["Variant2"] = new Dictionary<string, string> { ["usn_sh-2f"] = "Squadron2,2" };
            return spec;
        }
        Assert.True(CarrierWings.ShipLines(Helos(false), dd, "Default")?["usn_sh-2f"] == "Squadron1,1" && CarrierWings.ShipLines(Helos(false), dd, "Random")?["usn_sh-2f"] == "Squadron1,1"
                    && CarrierWings.ShipLines(Helos(true), dd, "Variant2")?["usn_sh-2f"] == "Squadron2,2" && CarrierWings.ShipLines(Helos(true), dd, "Variant1")?["usn_sh-2f"] == "Squadron1,1"
                    && CarrierWings.ShipLines(Helos(true), dd, "Random") == null && CarrierWings.ShipLines(sim.Catalog.Ship(dd.UnitIni), dd, "Default") == null
                    && CarrierWings.ShipLines(Helos(false), null, "Default") == null,
                    "its lines as the game loads them for the variant written; none unknown, none aboard, none without a hull");
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze), AiInBattleTests.Deploy(desron));
        BattleUnit unit = plan.Units.First(u => u.Hull == dd);
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "helos");
        try
        {
            var stores = new MissionWriterTests.Stores { Catalog = sim.Catalog, Specs = ini => ini == dd.UnitIni ? Helos(false) : null };
            Dictionary<string, string> keys = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Helos", folder, stores))
                .Values.First(s => s.TryGetValue("CampaignTag", out string t) && t == unit.Tag);
            Assert.True(keys.TryGetValue("CustomAirGroup", out string custom) && custom == "True" && keys["usn_sh-2f"] == "Squadron1,1,Seasoned" && keys["CrewSkill"] == "Seasoned",
                        $"its helicopter at its crew ({string.Join(", ", keys.Select(k => $"{k.Key}={k.Value}"))})");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    private static void CheapGroup()
    {
        GroupPicture Frigates(MissionWeight weight)
        {
            GroupPicture g = Group(1, "US", BattleIntent.Attack, Ship("ffg", 6, 8, value: 100));
            g.Mission = weight;
            return g;
        }
        ContactPicture destroyer = Enemy("dd", GeoPoint.Offset(Here, 0, 40), 4, 9, 300);
        BattlePicture routine = Picture(10, new[] { Frigates(MissionWeight.Routine) }, destroyer);
        double odds = BattleOdds.Odds(routine, Doctrine.UsNavy, routine.Groups[0], routine.Contacts).Odds;
        Assert.True(odds < Doctrine.UsNavy.CloseOdds * 0.9 && odds >= Doctrine.UsNavy.CloseOdds * 0.7, $"(odds {odds:0.00})");
        var m1 = new CommanderMemory();
        BattleCommander.Plan(routine, null, m1);
        Assert.True(PostureOf(m1, 1) != Posture.Close, "on a routine task: short of its odds, it doesn't close");
        var m2 = new CommanderMemory();
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, new[] { Frigates(MissionWeight.Vital) }, destroyer), null, m2);
        Assert.True(PostureOf(m2, 1) == Posture.Close && look.OfType<GroupNote>().Any(n => n.Reason.Contains("x0.70") && n.Reason.Contains("a vital task")),
                    $"on a vital task: it closes at 0.7 times its doctrine's odds ({Said(look)})");
        Assert.True(CampaignValue.Risk(routine, Doctrine.UsNavy, Frigates(MissionWeight.Minor), new[] { destroyer }).Factor > 1, "a minor task: more careful");
        Assert.True(CampaignValue.MissionOf(null, new EscortTask()) == MissionWeight.Vital && CampaignValue.MissionOf(null, new InvasionTask()) == MissionWeight.Vital
                    && CampaignValue.MissionOf(null, new LaneTask { Kind = LaneTask.Approach }) == MissionWeight.Important
                    && CampaignValue.MissionOf(null, new InterceptTask()) == MissionWeight.Important
                    && CampaignValue.MissionOf(null, new LaneTask { Kind = LaneTask.Scout }) == MissionWeight.Minor
                    && CampaignValue.MissionOf(null, new ReturnTask()) == MissionWeight.Minor && CampaignValue.MissionOf(null, null) == MissionWeight.Routine,
                    "tasks weighed: escorts and landings vital, the approaches and intercepts important, scouting and going home minor");
    }

    // (1.) The side plan: of two like groups as near the target, the cheaper to the campaign is its main effort (a valuable group into a
    // cheap target's defences scores less); worth nothing known, the first.
    public static void TheSidePlanSparesItsValuableGroups()
    {
        ContactPicture sag = Enemy("sag", GeoPoint.Offset(Here, 0, 100), 6, 8, 200);
        GroupPicture[] Side(double first, double second) => new[]
        {
            Group(1, "Generic", BattleIntent.Attack, Ship("a1", 0, 10, value: first, at: GeoPoint.Offset(Here, 90, 20)), Ship("a2", 0, 10, value: first, at: GeoPoint.Offset(Here, 90, 20))),
            Group(2, "Generic", BattleIntent.Attack, Ship("b1", 0, 10, value: second, at: GeoPoint.Offset(Here, 270, 20)), Ship("b2", 0, 10, value: second, at: GeoPoint.Offset(Here, 270, 20))),
        };
        var plain = new CommanderMemory();
        BattleCommander.Plan(Picture(10, Side(0, 0), sag), null, plain);
        Assert.True(plain.Side.MainEffort == 1, $"no value known: the first ({plain.Side.MainEffort})");
        var valued = new CommanderMemory();
        BattleCommander.Plan(Picture(10, Side(1500, 100), sag), null, valued);
        Assert.True(valued.Side.MainEffort == 2, $"the cheaper group leads ({valued.Side.MainEffort})");
    }

    // (2.) A Soviet group of four, its frigate 60 % damaged in this battle (its doctrine sends a ship home at 50 %; the group's damage 15 %):
    // the frigate is sent home with the least valuable of its escorts able to fight aircraft or submarines (not the cruiser leading, not the
    // costlier escort), on deep water to its home; once formed, both are out of their group's picture (its damage kept), no second order;
    // clear of the enemy (80 nm, its doctrine's) the escort is sent back; a US group's escort stays.
    public static void ADamagedShipGoesHomeWithOneEscort()
    {
        GroupPicture Four(string nation) => Group(1, nation, BattleIntent.Hold, Ship("cruiser", 8, 12, value: 1000), Ship("frigate", 4, 4, value: 150, damage: 0.6),
                                                 Ship("cheap", 4, 2, value: 100), Ship("dear", 6, 6, value: 400));
        GroupPicture group = Four("Soviet");
        group.Home = GeoPoint.Offset(Here, 270, 150);
        ContactPicture near = Enemy("us", GeoPoint.Offset(Here, 0, 60), 6, 8);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, new[] { group }, near), null, memory);
        DetachOrder detach = look.OfType<DetachOrder>().SingleOrDefault();
        Assert.True(detach != null && detach.CrippleTag == "frigate" && detach.EscortTag == "cheap" && detach.NewLeaderTag == null && detach.Telegraph == BattleCommander.Flank
                    && look.Last() == detach, $"the frigate home with the cheapest escort, at flank, after its group's orders ({Said(look)})");
        var dropped = new List<string>();
        List<CommandOrder> routed = BattleRoutes.Route(TestWorld.Nav, Picture(10, new[] { group }, near), new[] { detach }, null, dropped);
        Assert.True(routed.Contains(detach) && detach.Way?.Count > 0 && GeoPoint.DistanceNm(detach.Way.Last(), group.Home.Value) < 15, $"routed home ({string.Join("; ", dropped)})");
        AiInBattleTests.DeepAllAlong(new[] { detach.From }.Concat(detach.Way).ToList(), "its way home");
        // (Not carried out yet: given again after RetryMinutes, not before.)
        Assert.True(!BattleCommander.Plan(Picture(12, new[] { Four("Soviet") }, near), null, memory).OfType<DetachOrder>().Any()
                    && BattleCommander.Plan(Picture(10 + Detachments.RetryMinutes, new[] { Four("Soviet") }, near), null, memory).OfType<DetachOrder>().Count() == 1,
                    "an order not carried out given again every 5 min");
        // (Never carried out (no deep way home, its helm busy): given up after 3 orders, the frigate kept with its group,
        // told once, blocking nothing.)
        var stuck = new CommanderMemory();
        var notes = new List<CommandOrder>();
        foreach (double minute in new[] { 10.0, 15, 20, 25, 30 })
            notes.AddRange(BattleCommander.Plan(Picture(minute, new[] { Four("Soviet") }, near), null, stuck));
        Assert.True(notes.OfType<DetachOrder>().Count() == 3 && notes.OfType<GroupNote>().Count(n => n.Reason.Contains("not sent home after 3 orders")) == 1
                    && stuck.Detached.Count == 0 && stuck.DetachTold.Contains("frigate"), $"given up after 3 orders ({Said(notes.Where(n => n is GroupNote || n is DetachOrder))})");
        // (Formed: out of the picture.)
        memory.Detached["frigate"].Confirmed = memory.Detached["cheap"].Confirmed = true;
        BattlePicture formed = Picture(20, new[] { Four("Soviet") }, near);
        look = BattleCommander.Plan(formed, null, memory);
        GroupPicture left = formed.Groups[0];
        Assert.True(left.Units.Select(u => u.Tag).SequenceEqual(new[] { "cruiser", "dear" }) && formed.Detached.Count == 2 && Math.Abs(left.Damage - 0.15) < 1e-9
                    && !look.OfType<DetachOrder>().Any() && !look.OfType<RejoinOrder>().Any(),
                    $"formed: the pair out of its group's picture, its damage kept ({left.Damage:P0}), its escort with it while the enemy is near ({Said(look)})");
        // (Clear of the enemy: the escort back.)
        BattlePicture far = Picture(30, new[] { Four("Soviet") }, Enemy("us", GeoPoint.Offset(Here, 0, 120), 6, 8));
        look = BattleCommander.Plan(far, null, memory);
        RejoinOrder back = look.OfType<RejoinOrder>().SingleOrDefault();
        Assert.True(back != null && back.EscortTag == "cheap" && back.LeaderTag == "cruiser", $"120 nm clear: its escort back to its group ({Said(look)})");
        // (A US group's escort stays.)
        var us = new CommanderMemory();
        GroupPicture usGroup = Four("US");
        usGroup.Units[1].BattleDamage = 0.4;
        BattleCommander.Plan(Picture(10, new[] { usGroup }, near), null, us);
        us.Detached.Values.ToList().ForEach(s => s.Confirmed = true);
        Assert.True(!BattleCommander.Plan(Picture(30, new[] { Four("US") }, Enemy("us", GeoPoint.Offset(Here, 0, 300), 6, 8)), null, us).OfType<RejoinOrder>().Any()
                    && us.Detached.Count == 2, "a US escort stays with its damaged ship");
    }

    // (2.) A US carrier group: its escort damaged, its other escort the carrier's last: none to spare, and its doctrine never sends a damaged
    // ship home alone: it stays (told once); a Soviet one goes alone. Its carrier damaged: the whole group covers it home. A cripple that
    // leads hands its lead (and its way) to the most valuable ship left, the group back on its plan under it once formed. One dead in the
    // water stays with its group.
    public static void NeverTheLastEscortOfACarrier()
    {
        GroupPicture Carrier(string nation, double escortDamage, double carrierDamage = 0) =>
            Group(1, nation, BattleIntent.Hold, Ship("cv", 4, 2, value: 2000, role: ContactRole.Carrier, damage: carrierDamage), Ship("ddg", 6, 4, value: 300, damage: escortDamage),
                  Ship("ff", 4, 2, value: 120));
        ContactPicture near = Enemy("red", GeoPoint.Offset(Here, 0, 60), 6, 8);
        var us = new CommanderMemory();
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, new[] { Carrier("US", 0.5) }, near), null, us);
        Assert.True(!look.OfType<DetachOrder>().Any() && look.OfType<GroupNote>().Count(n => n.Reason.Contains("stays with its group")) == 1 && us.Detached.Count == 0,
                    $"US: the carrier's last escort not taken, the damaged one stays ({Said(look)})");
        Assert.True(!BattleCommander.Plan(Picture(11, new[] { Carrier("US", 0.5) }, near), null, us).OfType<GroupNote>().Any(n => n.Reason.Contains("stays")), "told once");
        var red = new CommanderMemory();
        look = BattleCommander.Plan(Picture(10, new[] { Carrier("Soviet", 0.55) }, near), null, red);
        Assert.True(look.OfType<DetachOrder>().SingleOrDefault() is DetachOrder alone && alone.CrippleTag == "ddg" && alone.EscortTag == null,
                    $"Soviet: it goes home alone ({Said(look)})");
        Assert.True(Detachments.EscortFor(Doctrine.Soviet.Copy(d => d.DetachLastHvuEscort = true), Carrier("Soviet", 0.55), Carrier("Soviet", 0.55).Units[1], null, new CommanderMemory()) != null,
                    "(a doctrine that may: the last escort taken)");
        var covered = new CommanderMemory();
        look = BattleCommander.Plan(Picture(10, new[] { Carrier("US", 0, carrierDamage: 0.4) }, near), null, covered);
        Assert.True(PostureOf(covered, 1) == Posture.Withdraw && covered.Of(1).Final && look.OfType<PostureOrder>().Any(p => p.Reason.Contains("covers cv")) && !look.OfType<DetachOrder>().Any(),
                    $"its carrier damaged: the whole group covers it home ({Said(look)})");
        // (A cripple that leads.)
        // (Its leader first as read; the enemy far off, so that it holds.)
        UnitPicture Lead() => Ship("lead", 6, 6, value: 300, damage: 0.6);
        UnitPicture Big() => Ship("big", 8, 10, value: 900);
        UnitPicture Small() => Ship("small", 4, 2, value: 100);
        GroupPicture Led(params UnitPicture[] ships)
        {
            GroupPicture g = Group(2, "Soviet", BattleIntent.Hold, ships);
            g.HoldLoop.Add(GeoPoint.Offset(Here, 90, 10));
            return g;
        }
        ContactPicture far = Enemy("red", GeoPoint.Offset(Here, 0, 250), 6, 8);
        var led = new CommanderMemory();
        look = BattleCommander.Plan(Picture(10, new[] { Led(Lead(), Big(), Small()) }, far), null, led);
        Assert.True(look.OfType<DetachOrder>().SingleOrDefault() is DetachOrder handed && handed.CrippleTag == "lead" && handed.NewLeaderTag == "big" && handed.EscortTag == "small"
                    && led.Of(2).HandedTo == "big", $"its leader home: the most valuable ship leads, not its escort ({Said(look)})");
        // (Given again, its lead handed over again.)
        var again = new CommanderMemory();
        BattleCommander.Plan(Picture(10, new[] { Led(Lead(), Big(), Small()) }, far), null, again);
        again.Of(2).HandedTo = null;
        BattleCommander.Plan(Picture(15, new[] { Led(Lead(), Big(), Small()) }, far), null, again);
        Assert.True(again.Of(2).HandedTo == "big", "its order given again: its lead handed to the next again");
        led.Detached.Values.ToList().ForEach(s => s.Confirmed = true);
        look = BattleCommander.Plan(Picture(20, new[] { Led(Big(), Lead(), Small()) }, far), null, led);
        Assert.True(look.OfType<ReturnOrder>().Any(r => r.GroupId == 2 && r.Reason.Contains("leads it from now")) && led.Of(2).HandedTo == null,
                    $"formed: its group back on its plan under its new leader ({Said(look)})");
        // (Dead in the water.)
        var dead = new CommanderMemory();
        GroupPicture stopped = Group(3, "Soviet", BattleIntent.Hold, Ship("a", 6, 6, value: 300), Ship("b", 6, 6, value: 200, damage: 0.7, speed: 1), Ship("c", 4, 2, value: 100));
        look = BattleCommander.Plan(Picture(10, new[] { stopped }, near), null, dead);
        Assert.True(!look.OfType<DetachOrder>().Any() && look.OfType<GroupNote>().Any(n => n.Reason.Contains("dead in the water")), $"dead in the water: it stays ({Said(look)})");
    }

    // (3.) Crews by nation (a set table, the Atlantic's navies by the same) and veterans: a step at 3 battles, another at 8, two at most,
    // so that only a Seasoned navy reaches Ultra; the panel's line.
    public static void CrewsByNationAndVeterans()
    {
        Assert.True(CrewSkills.Baseline("US") == CrewSkill.Seasoned && CrewSkills.Baseline("Japan") == CrewSkill.Seasoned && CrewSkills.Baseline("Soviet") == CrewSkill.Trained
                    && CrewSkills.Baseline("Australia") == CrewSkill.Trained && CrewSkills.Baseline("UK") == CrewSkill.Trained && CrewSkills.Baseline("Canada") == CrewSkill.Trained
                    && CrewSkills.Baseline("China") == CrewSkill.Green && CrewSkills.Baseline("Norway") == CrewSkill.Green && CrewSkills.Baseline("RoC") == CrewSkill.Green
                    && CrewSkills.Baseline("Iceland") == CrewSkill.Trained && CrewSkills.Baseline(null) == CrewSkill.Trained,
                    "baselines: USN and JMSDF Seasoned, Soviet, RAN and NATO Trained, PLAN and the coastal navies Green, any other Trained");
        Assert.True(CrewSkills.Of("Soviet", 0) == CrewSkill.Trained && CrewSkills.Of("Soviet", 2) == CrewSkill.Trained && CrewSkills.Of("Soviet", 3) == CrewSkill.Seasoned
                    && CrewSkills.Of("Soviet", 7) == CrewSkill.Seasoned && CrewSkills.Of("Soviet", 8) == CrewSkill.Veterans && CrewSkills.Of("Soviet", 40) == CrewSkill.Veterans,
                    "a step at 3, another at 8, no more");
        Assert.True(CrewSkills.Of("US", 8) == CrewSkill.Ultra && CrewSkills.Of("China", 8) == CrewSkill.Seasoned && CrewSkills.Of("China", 3) == CrewSkill.Trained,
                    "two steps above the baseline at most");
        string[] nations = { "US", "Japan", "Soviet", "Australia", "UK", "France", "China", "Norway", "Poland", "Iceland" };
        Assert.True(nations.All(n => (CrewSkills.Of(n, 100) == CrewSkill.Ultra) == (CrewSkills.Baseline(n) == CrewSkill.Seasoned)), "only a Seasoned navy reaches Ultra");
        Assert.True(CrewSkills.Of("US", (Hull)null) == CrewSkill.Seasoned && CrewSkills.Of("US", new Hull()) == CrewSkill.Seasoned, "a new hull at its navy's baseline");
        Assert.True(CrewSkills.Describe("Soviet", new Hull { Battles = 5 }) == "Crew: Seasoned (5 battles) · Veteran at 8 battles"
                    && CrewSkills.Describe("US", new Hull { Battles = 1 }) == "Crew: Seasoned (1 battle) · Veteran at 3 battles"
                    && CrewSkills.Describe("China", new Hull()) == "Crew: Green (no battle yet) · Trained at 3 battles"
                    && CrewSkills.Describe("US", new Hull { Battles = 9 }) == "Crew: Ultra (9 battles)", CrewSkills.Describe("Soviet", new Hull { Battles = 5 }));
        Assert.True(Doctrine.All.All(d => Enum.IsDefined(typeof(CrewSkill), d.CrewBaseline)) && Doctrine.Nato.CrewBaseline == CrewSkill.Trained && Doctrine.Coastal.CrewBaseline == CrewSkill.Green,
                    "each doctrine its crews");
    }

    // (3.) A battle's result counts a battle for each hull deployed in it that came out afloat, auto-resolved too; the mission writes each
    // ship's crew from it (a Soviet destroyer with 3 battles: Seasoned); an older save, written without the field, reads 0.
    public static void BattlesFoughtMakeVeteransAndSavesKeepThem()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 60));
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze), AiInBattleTests.Deploy(desron));
        List<Hull> hulls = plan.Units.Where(u => u.Hull != null && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)).Select(u => u.Hull).Distinct().ToList();
        Hull sunk = frunze.Ships.Last();
        Assert.True(hulls.Count >= 4 && hulls.All(h => h.Battles == 0) && hulls.Contains(sunk), "(the battle's hulls, none fought yet)");
        Hull veteran = frunze.Ships[0];
        veteran.Battles = 2;
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "crews");
        try
        {
            Dictionary<string, Dictionary<string, string>> before = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Crews", folder));
            string Skill(Dictionary<string, Dictionary<string, string>> ini, Hull h) =>
                ini.Values.First(s => s.TryGetValue("CampaignTag", out string t) && plan.Units.Any(u => u.Tag == t && u.Hull == h))["CrewSkill"];
            Assert.True(Skill(before, veteran) == "Trained" && Skill(before, desron.Ships[0]) == "Seasoned", "a Soviet ship of 2 battles Trained, a US one Seasoned");
            sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Where(u => u.Hull == sunk).Select(u => u.Tag)), 1, autoResolved: true);
            Assert.True(hulls.Where(h => h != sunk).All(h => h.Battles == (h == veteran ? 3 : 1)) && sunk.Battles == 0, "each survivor one battle more, the sunk none");
            Dictionary<string, Dictionary<string, string>> after = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Crews", folder));
            Assert.True(Skill(after, veteran) == "Seasoned", "3 battles: one step up in its next mission");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId };
        string saved = CampaignSave.Write(sim.State, header);
        Hull Read(string json) => CampaignSave.Read(json, sim.State.Definition, out _, out _).TaskForces.SelectMany(t => t.Ships).First(h => h.Id == veteran.Id);
        Assert.True(Read(saved).Battles == 3, "saved and read: its battles kept");
        string old = System.Text.RegularExpressions.Regex.Replace(saved, ",\"Battles\":\\d+", "");
        Assert.True(!old.Contains("\"Battles\"") && Read(old).Battles == 0, "an older save (no such field): 0 battles, its navy's baseline");
    }
}

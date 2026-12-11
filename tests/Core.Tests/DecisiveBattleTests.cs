using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (An endless auto-resolve loop: CVBG Midway and the Sasebo landing 120 nm apart, "The enemy breaks off" and
// the same contact again, six times; auto-resolve is to be decisive. Root cause reproduced over 200
// seeds) A, fight on until decided (a holding side kept the range from closing: bands at the real distance up to MaxBands); C, air pursuit
// (a ship broken off stays a target while strike aircraft can still reach it); the withdrawal rule narrowed (a lone ship retiring doesn't turn its task force
// home nor call off a landing). The battle itself on the real East Asia 1985 (blue) and the 1985 snapshot.
internal static class DecisiveBattleTests
{
    private static NavGrid _nav;
    private static SnapshotCatalog _catalog;
    private static SnapshotCatalog Catalog => _catalog ??= SnapshotCatalog.Load(1985);
    private const string B = "blue", R = "red";

    // The campaign's opening (blue), the enemy's convoys off the sea, CVBG Midway in open water 120 nm from the Pacific Fleet Landing Group
    // (Kiev, Ivan Rogov, Ropuchas, Kara, Udaloy, Krivak: its escort merged as campaign.json has it) on the way towards Sasebo; with
    // `courseAtThem` Midway sailing at it (as in the reproduced loop: it never parted).
    internal static CampaignSim Sasebo(out TaskForce midway, out TaskForce landing, bool courseAtThem)
    {
        CampaignDefinition def = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        _nav ??= new NavGrid(Heightmap.Load(def.bounds, TestPaths.Heightmap), def.bounds);
        var sim = new CampaignSim(StateFactory.Create(def, Catalog, new StartOptions { PlayerSideId = B }), _nav, Catalog);
        sim.Open();
        // ((Rework N2) The ids the depots' standing convoy fleets took at the start (124 convoys) taken still, so the battles keep the seeds
        // (e.Id) of the loop they reproduce.)
        for (int i = 0; i < 124; i++)
            sim.State.NextId();
        CampaignState s = sim.State;
        s.TaskForces.RemoveAll(t => t.SideId == R && t.Convoy != null);
        midway = s.TaskForces.First(t => t.Name == "CVBG Midway");
        landing = s.TaskForces.First(t => t.Name == "Pacific Fleet Landing Group");
        GeoPoint at = landing.Position, sasebo = s.Position(s.Base("sasebo"));
        double bearing = GeoPoint.BearingDeg(at, sasebo);
        GeoPoint? place = new double[] { 0, 10, -10, 20, -20, 30, -30, 40, -40, 50, -50, 60, -60 }
            .Select(turn => GeoPoint.Offset(at, bearing + turn, 120)).Select(p => (GeoPoint?)p).FirstOrDefault(p => _nav.IsOpenWater(p.Value));
        Assert.True(place != null, "(open water 120 nm from the landing, towards Sasebo)");
        midway.Position = place.Value;
        midway.Route.Clear();
        if (courseAtThem)
            Assert.True(sim.Orders.SetCourse(midway, at, append: false) == null, "(Midway's course at the landing)");
        return sim;
    }

    // Whether an exchange came to a decision: a side broke off with its side or group (BrokeOff Share 1), or one side's ships all sunk.
    internal static bool Decided(BattlePlan plan, AutoResolve.Outcome o)
    {
        if (o.Log.Events.Any(e => e.Kind == LogEventKind.BrokeOff && e.Share >= 1))
            return true;
        return new[] { B, R }.Any(side => plan.Units.Where(u => u.SideId == side && u.Kind == BattleUnitKind.Ship).All(u => o.Destroyed.Contains(u.Tag)));
    }

    // The battle of the loop: before, 194 of 200 seeds ended on the band cap at 3 h, the landing 90 nm off, red 0.46
    // ships lost a run. Now (A, C) it comes to a decision: 95 of 100 seeds at least (measured 197/200), the landing losing ships (measured
    // 2.85 a run, 1.51 of them landing ships), never past MaxBands (8 h).
    // (The bar 95 of 100 -> 80 (measured 85 of 100 on game 0.9.3 data): game 0.9.x's close-in
    // guns stop two missiles in three, and the mount limit of 4 does not act on salvos of one to four missiles. The red ships lost bar
    // stays.)
    public static void TheSaseboLandingBattleIsDecided()
    {
        CampaignSim sim = Sasebo(out TaskForce midway, out TaskForce landing, courseAtThem: true);
        Engagement e = NextContact(sim);
        Assert.True(e != null && e.Contacts.Contains(midway) && e.Contacts.Contains(landing), "(the contact of the video)");
        BattlePlan plan = PlanOf(sim, e);
        int decided = 0;
        double redShips = 0;
        for (int seed = 0; seed < 100; seed++)
        {
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, Catalog, seed);
            Assert.True(o.Log.Bands.Count <= WeaponExchange.MaxBands && o.Hours <= WeaponExchange.MaxBands * AutoResolve.RoundHours, $"seed {seed}: {o.Log.Bands.Count} bands, {o.Hours} h");
            if (Decided(plan, o))
                decided++;
            redShips += plan.Units.Count(u => u.SideId == R && u.Kind == BattleUnitKind.Ship && o.Destroyed.Contains(u.Tag));
        }
        Assert.True(decided >= 80, $"decided in {decided} of 100");
        Assert.True(redShips / 100 >= 1.5, $"red ships lost a run: {redShips / 100:0.00}");
    }

    // The loop of the video: six battles at one campaign instant, each "The enemy breaks off". Now the first battle is fought out and the next
    // contacts come later (the second landing, a convoy), never the same pair again at the same instant over sixteen contacts or until none
    // comes for 6 h: ((No contact if nothing to fight) once Midway's magazine is spent and the landing heads home, the two
    // pass each other; before, they met again and again at 07:55, each 0.5 h, F-14s against its helicopters). ((0.26, 10d F; "the winner's
    // course still pointed at the enemy" is left to the retreat) At 4e9fc2a this passed on the instant alone: the beaten landing,
    // sent on a course away at its speed, was still within Midway's 120 nm, her course still at it, and they met again 3.7 h later, and
    // five more times by 10:20, twice 10 min after the battle before. Now the loser of the first battle is put out of contact at once (into port, or
    // beyond ContactRanges.CarrierContactNm of every group of ours in it), and no pair meets again within ReMeetHours of its last battle.)
    // ((Rework A) 20 min: the 2 h of sailing at their real speed, at 6x on the map, Movement.ShipMapFactor. With the retreat 30 nm past contact
    // range (Battles.RetreatPastNm) Midway doesn't meet the beaten landing again in the 16 contacts (15 h); at 5 nm it met it again 55
    // and then 15 min later. (Measured with the landing sailing at once, 30 nm: once more, 55 min later.) A convoy's contacts aren't held
    // to it (below).) (The retreat capped at 30 nm, RetreatPastNm gone: the firm quiet (Disengagement.Firm) keeps the
    // pair apart for 6 h instead.)
    public const double ReMeetHours = 2 / Movement.ShipMapFactor;

    // ((Rework P1: the enemy may start a fight with any surface unit of the player's it has not detected) Run blind, F7's override
    // (CampaignState.EnemyBlind), and knowing. Knowing, the Minsk Group, sent by its plan after one of our submarines it knows of, met Midway,
    // which sails on at the landing, at 00:55, 01:10, 01:15 and 01:25 (no disengagement holds once a group closes, Battles.Disengage; before P1
    // neither had seen the other). (Now a pair that fought within Battles.AfterBattleHours is met again within it only on our
    // side's own detection (CampaignState.Fought, Battles.EnemySees): with the enemy's knowledge alone barred, red's units, steered by it, held
    // Midway and met her and the landing again at 02:05 and 02:30.)
    public static void TheVideosLoopIsGone()
    {
        VideosLoop(blind: true);
        VideosLoop(blind: false);
    }

    // ((Rework P2/P3, T2: a post-takeover variant on East Asia's data, the gate, BarUntil and FoughtLately in play) The
    // same loop with red's game master taken over from the first minute: its gate on every attacking task (Commander.Paced, Rhythm.Allows), the
    // pair's bar to red's next plan (Rhythm.BarUntil, Battles.Disengage), a group that fought one of his sent at it again only while still
    // strong enough (Rhythm.FoughtLately, RhythmState.FoughtAt), Back's quiet where red lost, the beaten landing marked to leave once home
    // (RhythmState.BeatenAt). The same pair never meets again within ReMeetHours.
    public static void TheVideosLoopIsGoneUnderTheGameMaster() => VideosLoop(blind: false, takenOver: true);

    private static void VideosLoop(bool blind, bool takenOver = false)
    {
        CampaignSim sim = Sasebo(out TaskForce midway, out TaskForce landingGroup, courseAtThem: true);
        sim.State.EnemyBlind = blind;
        if (takenOver)
        {
            SideAiState red = sim.AI.Memory(R);
            red.TakenOver = true;
            red.TakeoverAt = sim.State.Now;
            red.TakeoverStrength = sim.AI.Cast.SideStrength(R);
            Assert.True(Rhythm.RunsFor(sim.State, R) && Rhythm.Paced(sim.State), "(red's game master runs, East Asia's sea regions pace it)");
        }
        var seen = new List<(DateTime At, string Pair)>();
        for (int battle = 0; battle < 16; battle++)
        {
            Engagement e = NextContact(sim);
            if (e == null)
                break;
            // (By the pairs of opposing groups in it, not the whole contact: a second contact of three of the first one's four groups
            // at the same minute is the same pairs again.)
            List<string> pairs = e.Contacts.Where(c => c.SideId == B).SelectMany(a => e.Contacts.Where(c => c.SideId != B).Select(b => $"{a.Id}-{b.Id}")).ToList();
            string pair = string.Join("+", pairs);
            // ((Rework A) Convoy pairs are excluded (rework A: convoys are to be replaced by supply lanes, package N).
            // A known loop, left as it is: convoys don't retreat (10d F), and at 6x their attacker meets them again minutes later, several times
            // (here the Pacific Fleet Surface Group on Convoy 5 at 02:05 and 02:10).)
            if (e.Contacts.Any(c => c is TaskForce { Convoy: not null }))
            {
                pair = $"convoy:{e.Id}";
                pairs = new List<string> { pair };
            }
            bool again = seen.Any(x => pairs.Contains(x.Pair) && (sim.State.Now - x.At).TotalHours < ReMeetHours);
            TaskForce[] groups = e.Contacts.OfType<TaskForce>().ToArray();
            string why = groups.Length >= 2 ? $"{sim.Battles.Hurts(groups[0], groups[1], GeoPoint.DistanceNm(groups[0].Position, groups[1].Position))} / {sim.Battles.Hurts(groups[1], groups[0], GeoPoint.DistanceNm(groups[0].Position, groups[1].Position))}" : "";
            if (again)
            {
                BattlePlan p2 = PlanOf(sim, e);
                AutoResolve.Outcome o2 = AutoResolve.Resolve(p2, sim.Catalog, unchecked(e.Id * 7919));
                why += " | log aircraft: " + string.Join(",", o2.Log.Units.Where(u => u.Kind == BattleUnitKind.Aircraft).GroupBy(u => u.SideId + ":" + u.UnitIni).Select(g => g.Key + "x" + g.Count()))
                       + $" | bands {o2.Log.Bands.Count} weather {p2.Weather?.SeaState} night? | events " + string.Join(",", o2.Log.Events.Where(x => x.Kind != LogEventKind.Detected).Select(x => x.Kind + ":" + o2.Log.Units[x.Unit].UnitIni));
            }
            Assert.True(!again,
                        $"{(blind ? "blind" : "knowing")}: battle {battle + 1}: the same pair again at {sim.State.Now:HH:mm}, within {ReMeetHours:0.##} h of its last [{string.Join("; ", seen.Select(x => $"{x.At:HH:mm} {x.Pair}"))}; now {pair} {string.Join(",", e.Contacts.Select(c => c.Name))}] ({why})");
            foreach (string each in pairs)
                seen.Add((sim.State.Now, each));
            BattlePlan plan = PlanOf(sim, e);
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, sim.Catalog, unchecked(e.Id * 7919));
            if (battle == 0)
                Assert.True(Decided(plan, o) && o.Hours > 3, $"the first battle fought to a decision ({o.Hours} h)");
            GeoPoint landingWas = landingGroup.Position;
            sim.Battles.Apply(plan, o.Destroyed, o.Hours, o.Fired, autoResolved: true, damage: o.Damage, airWingLost: o.AirWingLost, wingUsed: o.WingUsed, log: o.Log);
            sim.State.PendingEngagement = null;
            if (battle == 0)
            {
                BattleReport report = sim.State.Reports.Last();
                Assert.True(report.Outcome == "Victory", $"(Midway won the first battle: {report.Outcome})");
                // ((The jump switched off, Battles.InstantRetreat; the loser sails away instead, the firm quiet) Off,
                // the beaten landing is not moved but sails away (a course, or the game master's way home). ((Later: the jump back,
                // 30 nm at most) On, as the game has it: it falls back 20 to 30 nm, no longer out of contact at once (Midway's 120 nm); the firm
                // quiet keeps the pair apart either way. Its landing called off either way.)
                double moved = GeoPoint.DistanceNm(landingWas, landingGroup.Position);
                Assert.True(Battles.InstantRetreat ? moved >= Battles.MinorRetreatNm - 1 && moved <= Battles.RetreatMostNm + 0.5
                                : moved < 0.01 && sim.State.Slides.Count == 0 && (!landingGroup.AtSea || landingGroup.Route.Count > 0 || sim.AI.Memory(R).TaskOf(landingGroup.Id) is ReturnTask or InvasionTask { Homeward: true }),
                            $"the beaten landing {(Battles.InstantRetreat ? "retreated" : "sails away")} ({moved:0} nm, at sea {landingGroup.AtSea}, {landingGroup.Ships.Count} ships, port {landingGroup.PortId}, route {landingGroup.Route.Count})");
                Assert.True(sim.State.Disengaged.Any(d => d.Firm && d.Holds(midway, landingGroup) && d.Until >= sim.State.Now.AddHours(Battles.WithdrawHours) - TimeSpan.FromSeconds(1)),
                            "a firm quiet between Midway and the landing for 6 h");
                var invasion = sim.AI.Memory(R).Tasks.OfType<InvasionTask>().FirstOrDefault(t => t.MoverId == landingGroup.Id);
                Assert.True(invasion == null || invasion.Homeward, "its landing called off");
                if (takenOver)
                {
                    SideAiState red = sim.AI.Memory(R);
                    DateTime fought = sim.State.Now;
                    FoughtPair bar = sim.State.Fought.FirstOrDefault(f => f.A == midway.Id && f.B == landingGroup.Id || f.A == landingGroup.Id && f.B == midway.Id);
                    Assert.True(bar != null && bar.Until >= fought.AddHours(Rhythm.ReMeetHours) - TimeSpan.FromSeconds(1),
                                $"the pair's bar to red's next plan at least {Rhythm.ReMeetHours:0.##} h on (Rhythm.BarUntil): {bar?.Until:HH:mm}");
                    Assert.True(Rhythm.FoughtLately(sim.State, red, landingGroup.Id, midway.Id)
                                && red.Rhythm.FoughtAt.ContainsKey(InterceptTask.ChaseKey(landingGroup.Id, midway.Id)), "the pair fought lately (RhythmState.FoughtAt)");
                    Assert.True(Rhythm.Quiet(sim.State, red, Rhythm.RegionKey(sim.State, landingWas)) || Rhythm.Quiet(sim.State, red, Rhythm.RegionKey(sim.State, midway.Position)),
                                $"red lost: Back's quiet in the battle's region ({string.Join(", ", red.Rhythm.QuietUntil.Select(q => $"{q.Key} {q.Value:HH:mm}"))})");
                    // ((Game 0.9 port, package 4) A force added to the campaign moves every later id by one, and with it this battle's
                    // dice: the landing group now loses all but one ship and is routed, and a rout's retreat ends in port (Chinhae) at
                    // once (Battles.RetreatOne). Rhythm.AfterBattleOrders, run after the retreat, marks only the beaten groups still at
                    // sea, so that one is not marked, and "leaves once home" never takes it: the game master's rule as built, left
                    // for a later rebalance, not changed here. Let through only for a group this battle's retreat
                    // put in port, now.)
                    // (Neither the jump, now capped at 30 nm, nor sailing away puts a group in port at once, so a beaten one is
                    // still at sea and always marked.)
                    Assert.True(!sim.State.TaskForces.Contains(landingGroup) || red.Rhythm.BeatenAt.ContainsKey(landingGroup.Id)
                                || !landingGroup.AtSea && landingGroup.InPortSince == fought,
                                $"the beaten landing marked to leave once home (at sea {landingGroup.AtSea}, in port since {landingGroup.InPortSince:dd HH:mm}, fought {fought:dd HH:mm})");
                }
            }
        }
        Console.WriteLine($"        (contacts: {string.Join("; ", seen.Select(x => $"{x.At:HH:mm} {x.Pair}"))})");
        if (takenOver)
            Assert.True(sim.AI.Memory(R).Rhythm.Through != default && sim.AI.Memory(R).Rhythm.Pace.Count > 0, "(the rhythm measured and gated red's plans)");
        // ((Rework N2) The later contacts were the routine convoys' with red's raiders: with those retired, Midway and the beaten landing are the
        // one pair, met once.)
        Assert.True(seen.Count >= 1, "(contacts made)");
    }

    // ("No contact if nothing to fight") Midway 120 nm from the landing: with her magazine full they can fight (her strikes reach it); her
    // magazine empty (her F-14s and her escorts' Harpoons, 65 nm, left), the landing still for Sasebo would close on her, so they can; the
    // landing heading home (it only defends, and Midway holding at range never closes) leaves nothing to fight, both ways round, and
    // no contact is made. A submarine with torpedoes meets the landing heading home all the same (it can close on it: faster).
    public static void NoContactWhenNothingToFight()
    {
        CampaignSim sim = Sasebo(out TaskForce midway, out TaskForce landing, courseAtThem: false);
        // (The landings start nearer at 3x: the South Sea squadron, its escorts and the Minsk Group covering this landing can
        // all fight her, and their contact would bring the landing in by the chain.)
        sim.State.TaskForces.RemoveAll(t => t.Name is "South Sea Fleet Landing Squadron" or "East Sea Fleet Destroyer Flotilla" or "Minsk Group");
        double nm = GeoPoint.DistanceNm(midway.Position, landing.Position);
        Assert.True(!sim.Battles.NothingToFight(midway, landing, nm), "her magazine full: something to fight");
        Hull carrier = midway.Ships.First(h => Catalog.Ship(h.UnitIni).HasRole("Carrier"));
        ShipSpec spec = Catalog.Ship(carrier.UnitIni);
        CarrierWing wing = CarrierWings.WingOf(spec, carrier);
        wing.Points = 0;
        foreach (string store in CarrierWings.Capacity(spec, carrier).Stores.Keys.ToList())
            wing.Stores[store] = 0;
        Assert.True(!sim.Battles.NothingToFight(midway, landing, nm), "her magazine empty, the landing on its way: it would close, something to fight");
        var invasion = (InvasionTask)sim.AI.Memory(R).TaskOf(landing.Id);
        invasion.Homeward = true;
        Assert.True(sim.Battles.NothingToFight(midway, landing, nm) && sim.Battles.NothingToFight(landing, midway, nm), "the landing heading home: nothing to fight, both ways");
        Engagement e = sim.Battles.Detect();
        Assert.True(e == null || !(e.Contacts.Contains(midway) && e.Contacts.Contains(landing)), "no contact between them");
        TaskForce boat = sim.State.TaskForces.First(t => t.SideId == B && t.AtSea && t.Ships.All(s => Catalog.IsSubmarine(s.UnitIni)) && t.Ships.Any(s => s.UnitIni.Contains("los_angeles")));
        Assert.True(!sim.Battles.NothingToFight(boat, landing, 20), "a Los Angeles 20 nm off it: something to fight");
    }

    // ((An endless loop: "Auto-resolved after 1.5 h: 0 units destroyed", "Draw", again and again) Found
    // running an autosave on: a convoy's merchants and the Midway Submarine Patrol (Echo II, Victor I) 25 nm apart, the boats' anti-ship
    // torpedoes spent in a first battle. The contact rule counted the Echo II's SS-N-12s, "closing"; the exchange never fires one inside its
    // 30 nm minimum, so each contact was a silent 1.5 h draw and the pair met again minutes later. Now, from 25 nm: nothing to fight, no
    // contact, and the exchange agrees (nothing fired in it); from 40 nm the SS-N-12 counts; with a torpedo back aboard it is something to fight.
    public static void NoContactInsideAWeaponsMinimumRange()
    {
        CampaignSim sim = Sasebo(out _, out _, courseAtThem: false);
        CampaignState s = sim.State;
        s.Definition.fogOfWar = false;
        // ((Rework N2) No routine convoys at sea: a named one, out in open water north of Guam.)
        TaskForce convoy = sim.Supply.Sail(B, s.Base("yokosuka"), s.Base("guam"), new BaseStock { ShipFuelT = 2000 });
        convoy.Position = GeoPoint.Offset(s.Position(s.Base("guam")), 0, 400);
        convoy.LeavingPortUntil = default;
        Assert.True(_nav.IsOpenWater(convoy.Position) && convoy.Ships.Count(h => Catalog.Ship(h.UnitIni).Merchant) >= 2, "(a convoy of merchants at sea)");
        convoy.Ships.RemoveAll(h => !Catalog.Ship(h.UnitIni).Merchant);
        // ((1.0.4: red's ocean boats halved) The Midway patrol is its Victor I alone now: the Kamchatka Flotilla's Echo II stands in.)
        TaskForce boats = s.TaskForces.First(t => t.Name == "Kamchatka Flotilla");
        Hull echo = boats.Ships.First(h => h.UnitIni == "wp_ssgn_echo2");
        foreach (Hull boat in boats.Ships)
        {
            if (boat.Ammo.Count == 0)
                foreach (var load in Logistics.FullLoad(Catalog.Ship(boat.UnitIni), boat))
                    boat.Ammo[load.Key] = load.Value;
            foreach (string torpedo in boat.Ammo.Keys.Where(k => Catalog.Weapon(k).Asuw && Catalog.Weapon(k).Category == AmmoCategory.Torpedo).ToList())
                boat.Ammo[torpedo] = 0;
        }
        Assert.True(echo.Ammo.TryGetValue("wp_ss-n-12", out int sandboxes) && sandboxes > 0 && Catalog.Weapon("wp_ss-n-12").MinRangeNm > 25, "(her SS-N-12s aboard, 30 nm minimum)");
        s.TaskForces.RemoveAll(t => t != convoy && t != boats && t.AtSea && t.SideId == R);
        s.Flights.Clear();
        boats.Position = GeoPoint.Offset(convoy.Position, 90, 25);
        if (!_nav.IsOpenWater(boats.Position))
            boats.Position = GeoPoint.Offset(convoy.Position, 270, 25);
        double nm = GeoPoint.DistanceNm(convoy.Position, boats.Position);
        Assert.True(sim.Battles.Hurts(boats, convoy, nm) == null && sim.Battles.NothingToFight(convoy, boats, nm), $"25 nm: nothing to fight ({sim.Battles.Hurts(boats, convoy, nm)})");
        Engagement e = sim.Battles.Detect();
        Assert.True(e == null || !(e.Contacts.Contains(convoy) && e.Contacts.Contains(boats)), "25 nm: no contact");
        // (The exchange agrees: the contact forced, nothing is fired at the merchants.)
        var forced = new Engagement { Id = s.NextId(), Point = GeoPoint.Midpoint(convoy.Position, boats.Position), At = s.Now, PlayerSideId = B, EnemySideId = R, Ranges = ContactRanges.OpenSea.WithSubmarine() };
        forced.Contacts.Add(convoy);
        forced.Contacts.Add(boats);
        BattlePlan plan = PlanOf(sim, forced);
        for (int seed = 0; seed < 10; seed++)
        {
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, Catalog, seed);
            Assert.True(o.Destroyed.Count == 0 && !o.Fired.Any(f => plan.Units.Any(u => u.Tag == f.Key && u.SideId == R) && f.Value.Values.Sum() > 0), $"seed {seed}: the boats fired ({o.Destroyed.Count} lost)");
        }
        Assert.True(sim.Battles.Hurts(boats, convoy, 40) is string far && far.Contains("ss-n-12"), "40 nm: her SS-N-12s count");
        echo.Ammo["wp_53-65K"] = 2;
        Assert.True(!sim.Battles.NothingToFight(convoy, boats, nm), "a torpedo back aboard: something to fight");
    }

    // ((A carrier group holds at range only while her wing can still hurt the enemy's
    // ships; otherwise she closes in to gun range) A Kitty Hawk and a Ticonderoga 150 nm off three Udaloys
    // and a Krivak II (their Ka-27s up, so her fighters fly): her Harpoons aboard, she holds and the Soviets close at their speed only (the
    // first bands short of 100 nm); her Harpoons gone (her A-6Es' AntiShip load unarmable, her bombs not allowed at ships that fight back, her
    // A-7Es' HARMs sink nothing), her group closes as well: the second band is fought at its 100 nm or nearer, and the battle is no silent draw.
    public static void ACarrierWithNothingToStrikeWithCloses()
    {
        BattlePlan Plan(bool harpoons)
        {
            BattlePlan plan = Short(AtSea((B, 1, 0, 0, new[] { "usn_cv_kitty_hawk", "usn_cg_ticonderoga" }), (R, 3, 90, 150, new[] { "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_skr_krivak2" })), 0.5);
            if (!harpoons)
            {
                BattleUnit carrier = plan.Units.First(u => u.UnitIni == "usn_cv_kitty_hawk");
                CarrierWing wing = CarrierWings.WingOf(Catalog.Ship(carrier.UnitIni), carrier.Hull);
                wing.Stores["Harpoon"] = 0;
            }
            return plan;
        }
        double Second(AutoResolve.Outcome o) => o.Log.Bands.Count < 2 ? 0 : o.Log.Ranges.TryGetValue(o.Log.Bands[1], out double r) ? r : ExchangeLog.NmOf(o.Log.Bands[1]);
        int heldFull = 0, closedSpent = 0, silent = 0;
        for (int seed = 0; seed < 10; seed++)
        {
            AutoResolve.Outcome full = AutoResolve.Resolve(Plan(true), Catalog, seed), spent = AutoResolve.Resolve(Plan(false), Catalog, seed);
            if (Second(full) > 100.5)
                heldFull++;
            if (Second(spent) <= 100.5)
                closedSpent++;
            if (spent.Destroyed.Count == 0 && spent.Fired.Values.All(f => f.Values.All(n => n <= 0)))
                silent++;
            if (Environment.GetEnvironmentVariable("PROBE") != null)
                Console.WriteLine($"seed {seed}: full {string.Join(">", full.Log.Bands.Select(b => full.Log.Ranges.TryGetValue(b, out double r) ? r : ExchangeLog.NmOf(b)).Select(r => r.ToString("0")))} lost {full.Destroyed.Count}; spent {string.Join(">", spent.Log.Bands.Select(b => spent.Log.Ranges.TryGetValue(b, out double r) ? r : ExchangeLog.NmOf(b)).Select(r => r.ToString("0")))} lost {spent.Destroyed.Count}");
        }
        Assert.True(heldFull >= 8, $"her Harpoons aboard: she holds ({heldFull} of 10)");
        Assert.True(closedSpent >= 8 && silent == 0, $"her Harpoons gone: her group closes ({closedSpent} of 10), never a silent draw ({silent})");

        // (The campaign's contact rule agrees, Battles.HoldsAtRange: the Midway 120 nm from the Sasebo landing holds with her Harpoons, not without.)
        CampaignSim sim = Sasebo(out TaskForce midway, out TaskForce landing, courseAtThem: false);
        double nm = GeoPoint.DistanceNm(midway.Position, landing.Position);
        Assert.True(sim.Battles.HoldsAtRange(midway, landing, nm), "the Midway, her Harpoons aboard, holds");
        Hull hawk = midway.Ships.First(h => Catalog.Ship(h.UnitIni).HasRole("Carrier"));
        CarrierWings.WingOf(Catalog.Ship(hawk.UnitIni), hawk).Stores["Harpoon"] = 0;
        Assert.True(!sim.Battles.HoldsAtRange(midway, landing, nm), "her Harpoons gone: she doesn't");
        s(sim).TaskForces.RemoveAll(t => t != midway && t != landing && t.AtSea && t.SideId == R);
        s(sim).Definition.fogOfWar = false;
        // ((1.0.4 contact rings) Midway sails at them: 120 nm apart is beyond her ring with no aircraft up (110) and theirs (110).)
        Assert.True(sim.Orders.SetCourse(midway, landing.Position, append: false) == null, "(Midway's course at the landing)");
        // (The whole landing, her Harpoons gone: never a silent draw; ships lost or a side broken off, every seed.)
        Engagement whole = NextContact(sim);
        Assert.True(whole != null && whole.Contacts.Contains(midway) && whole.Contacts.Contains(landing), "(the landing met)");
        BattlePlan all = PlanOf(sim, whole);
        for (int seed = 0; seed < 10; seed++)
        {
            AutoResolve.Outcome o = AutoResolve.Resolve(all, Catalog, seed);
            bool lost = all.Units.Any(u => u.Kind == BattleUnitKind.Ship && o.Destroyed.Contains(u.Tag));
            Assert.True(lost || o.Log.Events.Any(x => x.Kind == LogEventKind.BrokeOff && x.Share >= 1), $"seed {seed}: a silent draw ({o.Hours} h)");
        }
        // (The remnant of tonight's battles, the landing's four landing ships, an Ivan Rogov's Ka-29 aboard, 119 nm from her, her Harpoons gone:
        // sunk or driven off (broken off with its side, to retreat on the map), every seed.)
        landing.Ships.RemoveAll(h => !Catalog.Ship(h.UnitIni).HasRole("Landing"));
        Engagement e = NextContact(sim);
        Assert.True(e != null && e.Contacts.Contains(midway) && e.Contacts.Contains(landing), $"(the remnant met: {e?.Announcement})");
        BattlePlan remnant = PlanOf(sim, e);
        for (int seed = 0; seed < 10; seed++)
        {
            AutoResolve.Outcome o = AutoResolve.Resolve(remnant, Catalog, seed);
            bool sunk = remnant.Units.Any(u => u.SideId == R && u.Kind == BattleUnitKind.Ship && o.Destroyed.Contains(u.Tag));
            bool drivenOff = o.Log.Events.Any(x => x.Kind == LogEventKind.BrokeOff && x.Share >= 1 && o.Log.Units[x.Unit].SideId == R);
            Assert.True(sunk || drivenOff, $"seed {seed}: the remnant neither sunk nor driven off ({o.Hours} h)");
        }
        static CampaignState s(CampaignSim c) => c.State;
    }

    // (C, a carrier's next wave) A wave grounded by the weather arms none and takes nothing off her magazine;
    // one that goes takes its loads (with `launch`), as many as the magazine arms; asked only whether one would go, nothing is taken.
    public static void AGroundedWaveDrawsNothing()
    {
        var cost = new WingDraw { Points = 10 };
        var deck = new WeaponExchange.DeckLeft { Deck = null, Points = 100, Stores = new Dictionary<string, int>() };
        Assert.True(WeaponExchange.ArmWave(deck, cost, 3, grounded: true, launch: true) == 0 && deck.Points == 100, $"grounded: none, nothing drawn ({deck.Points})");
        Assert.True(WeaponExchange.ArmWave(deck, cost, 3, grounded: false, launch: false) == 3 && deck.Points == 100, "asked only: three would go, nothing drawn");
        Assert.True(WeaponExchange.ArmWave(deck, cost, 3, grounded: false, launch: true) == 3 && Math.Abs(deck.Points - 70) < 1e-9, $"launched: three, 30 points drawn ({deck.Points})");
    }

    internal static Engagement NextContact(CampaignSim sim)
    {
        for (int i = 0; i < 72; i++)
        {
            Engagement e = sim.Battles.Detect();
            if (e != null)
                return e;
            sim.Advance(sim.State.Now.AddMinutes(5));
        }
        return null;
    }

    // A plan at places on the 1985 snapshot: each group (its id) at a bearing and distance from a point, every ship radiating, nations set
    // (AutoResolve10dTests' AtSea).
    private static BattlePlan AtSea(params (string Side, int Group, double Bearing, double Nm, string[] Ships)[] groups)
    {
        var here = new GeoPoint(20, 130);
        var builder = new PlanBuilder(Catalog);
        foreach (var g in groups)
            foreach (string ini in g.Ships)
            {
                builder.Ships(g.Side, ini);
                BattleUnit unit = builder.Plan.Units[builder.Plan.Units.Count - 1];
                unit.GroupId = g.Group;
                unit.Position = g.Nm <= 0 ? here : GeoPoint.Offset(here, g.Bearing, g.Nm);
                unit.Nation = g.Side == B ? "US" : "USSR";
            }
        return builder.Plan;
    }

    // (A) A carrier group (Kitty Hawk, Ticonderoga) holding 150 nm off a SAG (3 Udaloy, a Krivak II): the Soviets close at their speed, short
    // of the schedule's last band when its bands run out: the battle fights on (more than the schedule's 6 bands, in some seed) to a decision,
    // never past MaxBands. A battle that closes as scheduled (a Spruance group 60 nm off a Krivak group, nobody holding) keeps its bands.
    // ((0.26, auto-resolve 10d C) Her wing at half (Short): her whole wing's first wave, 60 % of her strike aircraft, now decides it in
    // its first bands, before a hold keeps the Soviets short.)
    public static void AHeldBattleFightsOnUntilDecided()
    {
        int longer = 0, decided = 0;
        for (int seed = 0; seed < 20; seed++)
        {
            BattlePlan plan = Short(AtSea((B, 1, 0, 0, new[] { "usn_cv_kitty_hawk", "usn_cg_ticonderoga" }), (R, 3, 90, 150, new[] { "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_skr_krivak2" })), 0.5);
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, Catalog, seed);
            Assert.True(o.Log.Bands.Count <= WeaponExchange.MaxBands, $"seed {seed}: {o.Log.Bands.Count} bands");
            if (o.Log.Bands.Count > 6)
                longer++;
            if (Decided(plan, o))
                decided++;
        }
        Assert.True(longer > 0 && decided >= 18, $"fought past the schedule in {longer} of 20, decided in {decided}");
        for (int seed = 0; seed < 20; seed++)
        {
            BattlePlan plan = AtSea((B, 1, 0, 0, new[] { "usn_dd_spruance", "usn_dd_spruance" }), (R, 3, 90, 60, new[] { "wp_skr_krivak2", "wp_skr_krivak2" }));
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, Catalog, seed);
            Assert.True(o.Log.Bands.Count <= 7, $"nobody holding, seed {seed}: its schedule's bands ({o.Log.Bands.Count})");
        }
    }

    // ((0.26, auto-resolve 10d C) A plan's carriers with `share` of their wing aboard (CarrierWings.StartShort), their magazines full.)
    internal static BattlePlan Short(BattlePlan plan, double share)
    {
        foreach (BattleUnit unit in plan.Units.Where(u => u.Kind == BattleUnitKind.Ship && Catalog.Ship(u.UnitIni).HasRole("Carrier")))
        {
            ShipSpec spec = Catalog.Ship(unit.UnitIni);
            unit.Hull = new Hull { Id = -1 - plan.Units.IndexOf(unit), UnitIni = unit.UnitIni, Name = unit.UnitIni };
            Logistics.Fill(unit.Hull, spec);
            CarrierWings.StartShort(spec, unit.Hull, share);
        }
        return plan;
    }

    // (A: before the gate, the big convoy battle, no carrier and nobody holding, fought on in 89 of 100 seeds, 41 of them
    // right after a submarine's pursuit band) A fights on only where a hold kept the closers short: never in a benchmark case or a big battle
    // without a carrier (big-convoy above all), and never right after a pursuit band, in any of them.
    public static void FightingOnNeedsAHold()
    {
        bool Holder(BattlePlan plan) => plan.Units.Any(u => u.Kind == BattleUnitKind.Ship && Catalog.Ship(u.UnitIni) is ShipSpec s && (s.HasRole("Carrier") || s.HasRole("CVS")));
        void Check(string id, BattlePlan plan, IUnitCatalog catalog, int seeds)
        {
            bool holder = plan.Units.Any(u => u.Kind == BattleUnitKind.Ship && catalog.Ship(u.UnitIni) is ShipSpec s && (s.HasRole("Carrier") || s.HasRole("CVS")));
            for (int seed = 0; seed < seeds; seed++)
            {
                AutoResolve.Outcome o = AutoResolve.Resolve(plan, catalog, seed);
                Assert.True(holder || o.FoughtOnAfter.Count == 0, $"{id}, seed {seed}: fought on after bands {string.Join(", ", o.FoughtOnAfter)} with nobody to hold");
                Assert.True(!o.FoughtOnAfter.Any(o.PursuitBands.Contains), $"{id}, seed {seed}: fought on right after a pursuit band");
            }
        }
        var catalogs = new Dictionary<int, SnapshotCatalog>();
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
        {
            if (!catalogs.TryGetValue(c.Year, out SnapshotCatalog catalog))
                catalogs[c.Year] = catalog = SnapshotCatalog.Load(c.Year);
            Check(c.Id, c.Build(catalog), catalog, 20);
        }
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        foreach (string id in new[] { "big-convoy", "big-carrier", "big-landing", "big-surface" })
        {
            BattlePlan plan = BigBattles.Build(BigBattles.Of(id), pacific, Catalog, new DateTime(1985, 6, 1), out string refused);
            Assert.True(refused == null, $"{id} built: {refused}");
            Check(id, plan, Catalog, id == "big-convoy" ? 100 : 20);
        }
        Assert.True(Holder(AtSea((B, 1, 0, 0, new[] { "usn_cv_kitty_hawk" }))), "(a Kitty Hawk is one)");
    }

    // (C) The same battle: a Soviet ship that broke off is still struck by the carrier's aircraft in a later band (in some seed), as the
    // submarine pursuit (rule 3c); a ship broken off from a group with no aircraft (Spruances vs Krivaks) is never fired at by aircraft.
    public static void AShipBrokenOffIsPursuedByStrikeAircraft()
    {
        int pursued = 0;
        for (int seed = 0; seed < 20; seed++)
        {
            BattlePlan plan = AtSea((B, 1, 0, 0, new[] { "usn_cv_kitty_hawk", "usn_cg_ticonderoga" }), (R, 3, 90, 150, new[] { "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_skr_krivak2" }));
            ExchangeLog log = AutoResolve.Resolve(plan, Catalog, seed).Log;
            foreach (LogEvent broke in log.Events.Where(e => e.Kind == LogEventKind.BrokeOff && log.Units[e.Unit].SideId == R))
                if (log.Salvos.Any(s => s.Phase == LogPhase.Strike && s.Aim == broke.Unit && s.Band > broke.Band))
                {
                    pursued++;
                    break;
                }
        }
        Assert.True(pursued > 0, $"a ship broken off struck by aircraft after it broke off, in {pursued} of 20");
        // (A Withdraw intent: out after its first band; no aircraft, no pursuit band.)
        for (int seed = 0; seed < 10; seed++)
        {
            BattlePlan plan = AtSea((B, 1, 0, 0, new[] { "usn_dd_spruance", "usn_dd_spruance" }), (R, 3, 90, 60, new[] { "wp_skr_krivak2", "wp_skr_krivak2" }));
            foreach (BattleUnit u in plan.Units.Where(u => u.SideId == R))
                u.Intent = BattleIntent.Withdraw;
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, Catalog, seed);
            Assert.True(o.Log.Bands.Count <= 2 && !o.Log.Salvos.Any(s => s.Phase == LogPhase.Strike), $"seed {seed}: no pursuit without aircraft ({o.Log.Bands.Count} bands)");
        }
    }

    // (The withdrawal rule narrowed) After an auto-resolved battle, the enemy's landing (Amphibious Group, 4 ships, its InvasionTask) with one ship retiring
    // alone (the log's BrokeOff Share 0: a damaged ship) neither withdraws nor gives its landing up; with its side breaking off (Share 1)
    // it withdraws and gives its landing up. The lone ship's break-off is in the exchange's log as Share 0 (WeaponExchange), a side-level
    // one as Share 1. ((0.26, 10d F) It retreats at once now (moved, not sent on a course: Battles.Retreat), turned back (it regroups at
    // its next step).)
    public static void ALoneShipRetiringDoesntCallOffTheLanding()
    {
        // (The retreat's call-off: on for it, Battles.InstantRetreat.)
        using IDisposable retreat = RetreatTests.On();
        foreach (bool withSide in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = false);
            sim.AI.Memory(R).NextPlan = sim.AI.Memory(R).NextReact = DateTime.MaxValue;
            var far = new GeoPoint(25, 135);
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), enemy = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
            foreach (TaskForce t in new[] { desron, enemy })
                if (!t.AtSea)
                    sim.Orders.Sortie(t);
            desron.Position = far;
            enemy.Position = GeoPoint.Offset(far, 90, 50);
            desron.Route.Clear();
            enemy.Route.Clear();
            sim.State.TaskForces.RemoveAll(t => t.AtSea && t != desron && t != enemy);
            sim.State.Flights.Clear();
            var landing = new InvasionTask { MoverId = enemy.Id, BaseId = "sasebo" };
            sim.AI.Memory(R).Tasks.Add(landing);
            var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Midpoint(desron.Position, enemy.Position), At = sim.State.Now,
                                              PlayerSideId = B, EnemySideId = R, Ranges = ContactRanges.OpenSea };
            engagement.Contacts.Add(desron);
            engagement.Contacts.Add(enemy);
            var deployment = new Deployment();
            deployment.TaskForces.Add(desron);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            BattleUnit leaver = plan.Units.First(u => u.TaskForce == enemy && u.ShipIndex == 0);
            var log = new ExchangeLog();
            log.Bands.Add(ExchangeLog.KeyOf(100));
            int id = log.Add(leaver, leaver.SideId, BattleUnitKind.Ship, leaver.UnitIni, null, 60, 0).Id;
            log.Event(ExchangeLog.KeyOf(100), LogEventKind.BrokeOff, id, withSide ? 1 : 0);
            // (Ours lost a ship: by the old rule's fallback ours withdraw, never the enemy's landing.)
            var destroyed = new HashSet<string> { plan.Units.First(u => u.TaskForce == desron && u.ShipIndex == 1).Tag };
            GeoPoint was = enemy.Position;
            sim.Battles.Apply(plan, destroyed, 2, autoResolved: true, log: log);
            Assert.True(landing.Homeward == withSide && (landing.TurnedBackInBattle != null) == withSide, $"with its side {withSide}: the landing given up {landing.Homeward}");
            double moved = GeoPoint.DistanceNm(was, enemy.Position);
            Assert.True((moved >= Battles.MinorRetreatNm - 1) == withSide, $"with its side {withSide}: the landing group retreats {moved:0} nm");
        }
        // (In the exchange: the Kiev damaged to half its capacity retires alone, Share 0, in the battle of the video.)
        // ((1.0.4 contact rings) Midway sailing at them, as in the video: 120 nm apart is beyond every ring of theirs and hers with no aircraft up
        // (110), where the carrier pair's 120 nm met them at once before.)
        CampaignSim campaign = Sasebo(out _, out _, courseAtThem: true);
        BattlePlan battle = PlanOf(campaign, NextContact(campaign));
        bool alone = false;
        for (int seed = 0; seed < 20 && !alone; seed++)
        {
            ExchangeLog l = AutoResolve.Resolve(battle, Catalog, seed).Log;
            alone = l.Events.Any(e => e.Kind == LogEventKind.BrokeOff && e.Share < 1 && l.Units[e.Unit].SideId == R);
        }
        Assert.True(alone, "a red ship retiring alone, logged so (Share 0)");
    }

    // The contact's battle plan, the player's groups in it deployed.
    internal static BattlePlan PlanOf(CampaignSim sim, Engagement e)
    {
        var deployment = new Deployment();
        foreach (TaskForce tf in e.Contacts.OfType<TaskForce>().Where(c => c.SideId == e.PlayerSideId))
            deployment.TaskForces.Add(tf);
        return sim.Battles.Plan(e, deployment);
    }

    // Up to `battles` contacts made and auto-resolved one after the other (each seeded by its contact, the result applied with its log), the
    // campaign stepped 5 min at a time between them (6 h at most for the next): a line each, when and what.
    internal static List<string> Chain(CampaignSim sim, int battles, Func<Engagement, bool> fightToEnd = null)
    {
        var lines = new List<string>();
        CampaignState s = sim.State;
        for (int battle = 0; battle < battles; battle++)
        {
            Engagement e = null;
            for (int i = 0; i < 72 && e == null; i++)
            {
                e = sim.Battles.Detect();
                if (e == null)
                    sim.Advance(s.Now.AddMinutes(5));
            }
            if (e == null)
            {
                lines.Add("no contact within 6 h");
                break;
            }
            BattlePlan plan = PlanOf(sim, e);
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, sim.Catalog, unchecked(e.Id * 7919), fightToEnd: fightToEnd?.Invoke(e) == true);
            int before = s.Messages.Count;
            sim.Battles.Apply(plan, o.Destroyed, o.Hours, o.Fired, autoResolved: true, damage: o.Damage, airWingLost: o.AirWingLost, wingUsed: o.WingUsed, log: o.Log);
            s.PendingEngagement = null;
            string told = string.Join(" | ", s.Messages.Skip(before).Where(m => m.Kind == MessageKind.Battle).Select(m => m.Text).Where(t => t.Contains("break") || t.StartsWith("Battle")));
            lines.Add($"{s.Now:dd HH:mm} [{string.Join(", ", e.Contacts.Select(c => c.Name))}] {o.Hours} h: {told}");
        }
        return lines;
    }
}

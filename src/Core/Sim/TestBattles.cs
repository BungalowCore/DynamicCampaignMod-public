using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.25, Battle AI overhaul, package G: a test menu launching canned battles, and a summary of the Battle AI
    // log afterwards) Battle AI test battles: canned fights that put the battle AI (packages A-F) to work in minutes instead of waiting
    // for the campaign to bring the right contact. A scenario is data (TestScenario: groups by the campaign's catalogue names, placed by
    // bearing and distance from a sea point of the campaign's theatre); Build stages it on a COPY of the campaign (the state written as a
    // save and read back: nothing shared with the campaign's own state) with the sea round it cleared, and plans it through the very path
    // a contact takes (Battles.Plan, PlaceFields; Game/Battle/BattleSession writes and plays it as any battle). Whichever side the player
    // plays is the player's in the test too; the other side is the computer's, its groups given the campaign tasks that put each of its
    // commanders to work. The copy is thrown away after the battle (Game/Battle/AiTestBattles): nothing of it reaches the campaign.
    internal enum TestOrders
    {
        // Holds where it starts (an ambush, a picket).
        Hold,
        // Sent after the group named Target (the campaign's InterceptTask: its battle orders attack).
        Attack,
        // Sails on its course (a route ahead).
        Transit,
        // Escorts the convoy named Target (an EscortTask).
        Escort,
        // A spotter shadowing the group named Target (an AirMissionTask Spot: its orbit round it).
        Spot,
        // ((Package L2) A landing (an InvasionTask) at the other side's port nearest the sea point within LandingPortNm (its battle orders
        // land: its hold off the beach).)
        Land,
    }

    internal enum TestGroupKind
    {
        Ships,
        // Merchants of the group's Nation (campaign.json convoys.merchants), Merchants of them.
        Convoy,
        // Aircraft in the air: Aircraft of the first type of Units[0] the campaign has.
        Flight,
    }

    // One group of a scenario. Units: one slot per ship, each the classes it may be in order of preference (the first the campaign's
    // catalogue has for that side). Bearings and courses are from north, or from the scenario's axis when it has one.
    internal sealed class TestGroup
    {
        public string Side, Name;
        public TestGroupKind Kind = TestGroupKind.Ships;
        public string[][] Units = new string[0][];
        public string Nation;
        public int Merchants, Aircraft = 1;
        public double BearingDeg, Nm, CourseDeg, Knots = 15;
        public TestOrders Orders;
        public string Target;
        // (Allied battle AI, package 2) A group of the tester's side that fights under another commander in this test: an ally, led by
        // the allied battle AI (the test's own switch, BattlePlan.TestAllies; nothing of Career's command tree). Its Orders are read as
        // its campaign mission (TestBattles.GiveMission): Hold a patrol, Attack a hunt, Escort the group named Target. Read only when
        // its side is the tester's: played from the other side, it is the computer's, as any group.
        public bool Allied;
    }

    // Aircraft of a scenario at an airfield in the battle: Count of the first of Units the campaign has, Ready, at the nearest airfield of
    // Side within the battle's air reach of its sea point.
    internal sealed class TestField
    {
        public string Side, Name;
        public string[] Units;
        public int Count;
    }

    internal sealed class TestScenario
    {
        // What it puts to work and what to watch with ComputerSide the computer's; Other...: with the other side the computer's (the player
        // on ComputerSide, as in Red Tide), null: the same (TestBattles.TextsFor).
        public string Id, Title, Exercises, Watch, OtherExercises, OtherWatch;
        public string ComputerSide = "red";
        // ((Package L2: "Your Soviet SAG vs a US carrier group", sides swapped for that test only) The side the player plays
        // in this test whatever the campaign's (null: the campaign's own): the copy's player side set to it (TestBattles.Swap), the other
        // side the computer's; the live campaign never touched.
        public string PlayerSide;
        // Candidate sea points (lat, lon), the first in the campaign's theatre where every ship group starts in open water of MinDepthM.
        public double[][] Anchors;
        public int MinDepthM = 200;
        // Coastal waters' contact ranges (Core/State/ContactRanges.Coastal) instead of the open sea's.
        public bool Coastal;
        // Bearings and courses taken from the bearing to the nearest port of this side (null: from north).
        public string AxisToPortOf;
        // ((Rework G8) A SEAL insertion off this base (its id), the player's first group its boat: no computer's group needed, the base's patrol comes with it.)
        public string InsertionAt;
        public TestGroup[] Groups;
        public TestField[] Fields = new TestField[0];

        // ((0.26, auto-resolve test menu: the AI dev battles' existing side swap) The same scenario played from `side` (its
        // PlayerSide set on a copy: the list's own is never changed).
        public TestScenario WithPlayer(string side)
        {
            var copy = (TestScenario)MemberwiseClone();
            copy.PlayerSide = side;
            return copy;
        }
    }

    // A scenario resolved against a campaign: its sea point, each group's classes, each field's base and type; Refused says why not.
    internal sealed class TestSetup
    {
        public TestScenario Scenario;
        public GeoPoint Anchor;
        public double AxisDeg;
        public readonly Dictionary<TestGroup, List<string>> Units = new Dictionary<TestGroup, List<string>>();
        public readonly Dictionary<TestField, (BaseDefinition Field, string UnitIni)> Fields = new Dictionary<TestField, (BaseDefinition, string)>();
        public string Refused;

        public GeoPoint StartOf(TestGroup group) => group.Nm <= 0 ? Anchor : GeoPoint.Offset(Anchor, AxisDeg + group.BearingDeg, group.Nm);
        public double CourseOf(TestGroup group) => Norm(AxisDeg + group.CourseDeg);

        internal static double Norm(double deg) => (deg % 360 + 360) % 360;
    }

    // A test battle built: the campaign's copy it is fought on (Sim), its plan, title and what it was set up with (Notes, for the log and
    // the report); Refused: why it couldn't be (nothing else set).
    internal sealed class TestBattle
    {
        public TestScenario Scenario;
        public CampaignSim Sim;
        public BattlePlan Plan;
        public string Title, Refused;
        public bool Night;
        public readonly List<string> Notes = new List<string>();
    }

    internal static class TestBattles
    {
        // Local solar hours a test is fought at: day, night.
        public const int DayHour = 13, NightHour = 1;
        // Submarines start in at least this much water, whatever the scenario's MinDepthM.
        public const int SubmarineDepthM = 100;
        // The campaign's aircraft at fields within this of the sea point are stood down in the copy (the battle's fields reach 300 nm,
        // ContactRanges.AirJoinNm): only the scenario's fly.
        public const double ClearAirNm = 330;
        // A group sailing on (Transit, Attack, Escort, a convoy) has a route this far ahead on its course.
        public const double RouteNm = 80;

        // The canned battles. The Pacific theatre's sea points (East Asia 1985, Red Tide); a campaign whose theatre
        // or catalogue has none of them lists the scenario with why (TestBattles.Resolve).
        // ((Rework G8) Not a Battle AI test: played from the same menu, one side's and one coast's, so kept out of the list above that every campaign must stage.)
        public static readonly List<TestScenario> Specials = new List<TestScenario>
        {
            new TestScenario
            {
                Id = "seal-insertion", Title = "SEAL insertion at Aniva Bay",
                Exercises = "G8: the ring about 5 nm off the beach, the hold of 5 game minutes in it at any speed, the local patrol, the helicopter once detected, the raft when the team goes, the way out.",
                Watch = "Reach the TEAM GOES HERE ring. Leave it during the hold: the clock stops, and carries on when you come back. If anything detects you before the team goes, COMPROMISED, and the helicopter comes. No \"no enemy left\" prompt, and you can leave freely.",
                Anchors = new[] { new[] { 46.48, 142.70 } }, MinDepthM = 30, Coastal = true, InsertionAt = "korsakov", PlayerSide = "blue",
                Groups = new[]
                {
                    new TestGroup { Side = "blue", Name = "Boat", CourseDeg = 0, Knots = 5, Orders = TestOrders.Transit, Units = new[] { new[] { "usn_ssn_los_angeles", "usn_ssn_sturgeon", "usn_ssn_permit" } } },
                },
            },
        };

        public static readonly List<TestScenario> Scenarios = new List<TestScenario>
        {
            new TestScenario
            {
                Id = "carrier-strike", Title = "Carrier group vs a Soviet combined strike",
                Exercises = "A: the Soviet groups' postures; B: massed salvos (Kirov, Slava, the Oscar); C: the Backfires' strikes from the nearest field and the Bear-D's shadowing; "
                            + "H: the two Soviet surface groups' roles (main effort, support or a feint), their concentration and their escorts' stations on the threat axis.",
                Watch = "The Soviet salvos arrive together (a narrow arrival spread); the Backfires strike as one once the Bear-D holds you; the Kirov group withdraws when beaten; "
                        + "the Sovremenny group closes with the Kirov group, not ahead of it (or joins it first), or feints on another axis.",
                OtherExercises = "F: the US carrier's decks (AEW, barrier CAP, deck alert and scrambles, reliefs before bingo, the E-2C backing off from fighters); C: its strikes, CAP and intercepts; A and B: its escorts' postures and salvos.",
                OtherWatch = "An E-2C and a CAP stay up toward the threat and are relieved before they leave; alert Tomcats scramble at your raid; its fighters go for your Bear-D.",
                Anchors = new[] { new[] { 40.5, 134.5 }, new[] { 41.0, 135.5 }, new[] { 39.5, 134.0 } },
                MinDepthM = 200,
                Groups = new[]
                {
                    new TestGroup
                    {
                        Side = "blue", Name = "Carrier group", CourseDeg = 315, Knots = 16, Orders = TestOrders.Transit,
                        Units = new[]
                        {
                            new[] { "usn_cvn_nimitz", "usn_cv_kitty_hawk", "usn_cvn_enterprise", "usn_cv_america_79", "usn_cv_forrestal_75" },
                            new[] { "usn_cg_ticonderoga", "usn_cgn_virginia", "usn_cgn_california", "usn_cg_belknap" },
                            new[] { "usn_cg_ticonderoga", "usn_cg_leahy", "usn_cg_belknap" },
                            new[] { "usn_ddg_kidd", "usn_ddg_adams_late", "usn_ddg_coontz" },
                            new[] { "usn_dd_spruance" },
                            new[] { "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "red", Name = "Kirov group", BearingDeg = 320, Nm = 140, CourseDeg = 140, Knots = 18, Orders = TestOrders.Attack, Target = "Carrier group",
                        Units = new[]
                        {
                            new[] { "wp_rkr_kirov", "wp_rkr_kresta1", "wp_rkr_kynda" },
                            new[] { "wp_rkr_slava", "wp_bpk_kara", "wp_rkr_kresta1" },
                            new[] { "wp_em_sovremenny", "wp_bpk_udaloy" },
                            new[] { "wp_bpk_udaloy", "wp_skr_krivak2", "wp_skr_krivak1" },
                        },
                    },
                    // ((Package H) A second, lighter surface group 70 nm from the first: the side plan's roles and concentration.)
                    new TestGroup
                    {
                        Side = "red", Name = "Sovremenny group", BearingDeg = 295, Nm = 140, CourseDeg = 115, Knots = 18, Orders = TestOrders.Attack, Target = "Carrier group",
                        Units = new[]
                        {
                            new[] { "wp_em_sovremenny", "wp_bpk_udaloy", "wp_rkr_kresta1" },
                            new[] { "wp_skr_krivak2", "wp_skr_krivak1" },
                            new[] { "wp_skr_krivak1", "wp_skr_krivak2" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "red", Name = "Oscar", BearingDeg = 290, Nm = 80, CourseDeg = 110, Knots = 10, Orders = TestOrders.Attack, Target = "Carrier group",
                        Units = new[] { new[] { "wp_ssgn_oscar1", "wp_ssgn_charlie2", "wp_ssgn_echo2" } },
                    },
                    new TestGroup
                    {
                        Side = "red", Name = "Bear-D", Kind = TestGroupKind.Flight, Aircraft = 1, BearingDeg = 10, Nm = 170, CourseDeg = 190, Orders = TestOrders.Spot, Target = "Carrier group",
                        Units = new[] { new[] { "wp_tu-95rt", "wp_tu-142m" } },
                    },
                },
                Fields = new[] { new TestField { Side = "red", Name = "Backfire regiment", Units = new[] { "wp_tu-22m2", "wp_tu-16k" }, Count = 10 } },
            },
            new TestScenario
            {
                Id = "convoy-kilos", Title = "Convoy vs Kilos",
                Exercises = "D: the submarines in ambush (postures, approach, torpedo shots on their own sonar, evasion after firing).",
                Watch = "The Kilos hold quiet until the convoy is close, then fire and evade.",
                OtherExercises = "D: the escorts' ASW (hunts on contacts and torpedo datums, helicopters, attacks, hunts given up); E: the convoy turning together and its escort's leash.",
                OtherWatch = "A contact or a torpedo starts a hunt; helicopters dip round the datum; a hunt gone cold is given up; the convoy keeps together.",
                Anchors = new[] { new[] { 28.0, 137.0 }, new[] { 30.0, 145.0 }, new[] { 20.0, 130.0 } },
                MinDepthM = 500,
                Groups = new[]
                {
                    new TestGroup { Side = "blue", Name = "Convoy", Kind = TestGroupKind.Convoy, Nation = "US", Merchants = 5, CourseDeg = 270, Knots = 12, Orders = TestOrders.Transit },
                    new TestGroup
                    {
                        Side = "blue", Name = "Escort group", BearingDeg = 270, Nm = 3, CourseDeg = 270, Knots = 12, Orders = TestOrders.Escort, Target = "Convoy",
                        Units = new[]
                        {
                            new[] { "usn_dd_spruance", "usn_ddg_adams_late" },
                            new[] { "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84" },
                            new[] { "usn_ff_knox_84", "usn_ff_garcia" },
                        },
                    },
                    new TestGroup { Side = "red", Name = "Kilo 1", BearingDeg = 255, Nm = 22, CourseDeg = 90, Knots = 3, Orders = TestOrders.Hold, Units = new[] { new[] { "wp_ss_kilo", "wp_ss_tango", "wp_ss_foxtrot" } } },
                    new TestGroup { Side = "red", Name = "Kilo 2", BearingDeg = 270, Nm = 30, CourseDeg = 90, Knots = 3, Orders = TestOrders.Hold, Units = new[] { new[] { "wp_ss_kilo", "wp_ss_tango", "wp_ss_foxtrot" } } },
                    new TestGroup { Side = "red", Name = "Kilo 3", BearingDeg = 285, Nm = 22, CourseDeg = 90, Knots = 3, Orders = TestOrders.Hold, Units = new[] { new[] { "wp_ss_kilo", "wp_ss_tango", "wp_ss_foxtrot" } } },
                },
            },
            new TestScenario
            {
                Id = "landing-boats", Title = "Landing vs PLAN missile boats",
                Exercises = "A: small groups' postures by their odds (the missile boats, the Luda); B and E: the boats' dash and massed salvos.",
                Watch = "The boats close at speed and fire together rather than one by one; an outmatched group withdraws.",
                OtherExercises = "A: the landing group's posture by its odds; E: its escorts' defensive helm and decoy picket; B: their salvos at your boats.",
                OtherWatch = "The escorts turn to meet incoming missiles; the group presses on for its port or withdraws by its odds.",
                Anchors = new[] { new[] { 17.3, 109.6 }, new[] { 29.75, 123.4 } },
                MinDepthM = 30, Coastal = true, AxisToPortOf = "red",
                Groups = new[]
                {
                    new TestGroup
                    {
                        Side = "blue", Name = "Landing group", CourseDeg = 0, Knots = 14, Orders = TestOrders.Transit,
                        Units = new[]
                        {
                            new[] { "usn_lpd_austin", "usn_lka_charleston", "usn_lst_newport" },
                            new[] { "usn_lst_newport" },
                            new[] { "usn_lst_newport", "usn_lka_charleston" },
                            new[] { "usn_dd_spruance", "usn_ddg_adams_late" },
                            new[] { "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "red", Name = "Houku boats", BearingDeg = -35, Nm = 22, CourseDeg = 180, Knots = 30, Orders = TestOrders.Attack, Target = "Landing group",
                        Units = Enumerable.Repeat(new[] { "plan_ptg_type_024", "plan_ptg_type_021" }, 4).ToArray(),
                    },
                    new TestGroup
                    {
                        Side = "red", Name = "Huangfeng boats", BearingDeg = 35, Nm = 22, CourseDeg = 180, Knots = 30, Orders = TestOrders.Attack, Target = "Landing group",
                        Units = Enumerable.Repeat(new[] { "plan_ptg_type_021", "plan_ptg_type_024" }, 4).ToArray(),
                    },
                    new TestGroup
                    {
                        Side = "red", Name = "Luda", BearingDeg = 0, Nm = 30, CourseDeg = 180, Knots = 20, Orders = TestOrders.Attack, Target = "Landing group",
                        Units = new[] { new[] { "plan_dd_luda1" } },
                    },
                },
            },
            new TestScenario
            {
                Id = "sub-hunt", Title = "A submarine vs a JMSDF hunt",
                Exercises = "D: the submarine commander's boat (posture, approach with sprint and drift, torpedo shots on its own sonar, evasion when hunted).",
                Watch = "The Victor III closes with sprint and drift, fires within torpedo range and goes quiet and evades when hunted.",
                OtherExercises = "D: the ASW commander's hunts (the ships' helicopters, the P-3Cs off the nearest field, datums, patterns, attacks).",
                OtherWatch = "A contact or a torpedo starts a hunt; helicopters dip and P-3Cs lay buoys round the datum; a hunt gone cold is given up.",
                Anchors = new[] { new[] { 38.0, 143.5 }, new[] { 36.5, 142.5 }, new[] { 39.0, 134.0 } },
                MinDepthM = 500,
                Groups = new[]
                {
                    new TestGroup
                    {
                        Side = "blue", Name = "JMSDF ASW group", CourseDeg = 0, Knots = 14, Orders = TestOrders.Transit,
                        Units = new[]
                        {
                            new[] { "jmsdf_ddh_haruna" },
                            new[] { "jmsdf_dd_hatsuyuki" },
                            new[] { "jmsdf_dd_hatsuyuki", "jmsdf_dd_yamagumo" },
                            new[] { "jmsdf_dd_takatsuki_84", "jmsdf_dd_minegumo" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "red", Name = "Victor III", BearingDeg = 20, Nm = 20, CourseDeg = 200, Knots = 6, Orders = TestOrders.Attack, Target = "JMSDF ASW group",
                        Units = new[] { new[] { "wp_ssn_victor3", "wp_ssn_victor2", "wp_ssn_victor1" } },
                    },
                },
                Fields = new[] { new TestField { Side = "blue", Name = "Patrol squadron", Units = new[] { "usn_p-3c" }, Count = 4 } },
            },
            new TestScenario
            {
                Id = "surface-action", Title = "Surface action",
                Exercises = "A: the computer's group's postures by the odds of two groups of like strength (close, stand off, shadow, withdraw), its emissions and a decoy picket; B: its massed salvos.",
                Watch = "The computer's group closes or stands off by its odds rather than charging blindly; its salvos are massed and timed to arrive together; a beaten group withdraws.",
                Anchors = new[] { new[] { 25.0, 135.0 }, new[] { 22.0, 140.0 } },
                MinDepthM = 200,
                Groups = new[]
                {
                    new TestGroup
                    {
                        Side = "blue", Name = "Surface group", CourseDeg = 0, Knots = 18, Orders = TestOrders.Transit,
                        Units = new[]
                        {
                            new[] { "usn_cg_ticonderoga", "usn_cgn_virginia" },
                            new[] { "usn_ddg_kidd", "usn_cgn_california" },
                            new[] { "usn_dd_spruance" },
                            new[] { "usn_dd_spruance", "usn_ddg_adams_late" },
                            new[] { "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "red", Name = "Soviet surface group", BearingDeg = 0, Nm = 120, CourseDeg = 180, Knots = 18, Orders = TestOrders.Attack, Target = "Surface group",
                        Units = new[]
                        {
                            new[] { "wp_rkr_slava", "wp_rkr_kresta1" },
                            new[] { "wp_em_sovremenny" },
                            new[] { "wp_em_sovremenny", "wp_bpk_udaloy" },
                            new[] { "wp_bpk_udaloy", "wp_bpk_kara" },
                            new[] { "wp_skr_krivak2", "wp_skr_krivak1" },
                        },
                    },
                },
            },
            // ((Package L2) The second in-game test's battle: a Soviet landing group led by a Kiev bound for
            // the port nearest it, your carrier group south of it.)
            new TestScenario
            {
                Id = "landing-kiev", Title = "Landing group with a Kiev vs your carrier group",
                Exercises = "L2: the landing's posture (presses on for its beach, holds out of reach of a strong enemy, turns home at its deadline or after heavy losses); "
                            + "H: its escorts' stations (landing ships in the centre, a picket toward the most dangerous axis); C/F: the Kiev's CAP and its AEW and patrol "
                            + "stations on their own axes, its radar helicopters searching and identifying; L1: its way round the islands.",
                Watch = "The landing keeps away from your carrier group while it is strong and near, then presses on or turns home; its Ka-25s search toward you, "
                        + "not all in one direction; its fighters go to identify your aircraft; no strike from a sinking or no longer leading Kiev.",
                OtherExercises = "C/F: the US carrier's decks against a landing (its CAP on the most dangerous axis, its AEW, its strikes on the landing); A: its escorts' postures.",
                OtherWatch = "The carrier's strikes go for the landing ships' escort first; its CAP stays toward the Kiev's Yak-38s.",
                Anchors = new[] { new[] { 34.3, 129.3 }, new[] { 34.6, 129.6 }, new[] { 34.0, 128.9 } },
                MinDepthM = 60, Coastal = true,
                Groups = new[]
                {
                    new TestGroup
                    {
                        Side = "red", Name = "Pacific Fleet Landing Group", CourseDeg = 160, Knots = 14, Orders = TestOrders.Land,
                        Units = new[]
                        {
                            new[] { "wp_takr_kiev" },
                            new[] { "wp_bdk_ivan_rogov", "wp_bdk_ropucha", "wp_bdk_alligator" },
                            new[] { "wp_bdk_ropucha", "wp_bdk_alligator" },
                            new[] { "wp_bdk_ropucha", "wp_bdk_alligator" },
                            new[] { "wp_bpk_kara", "wp_rkr_kresta1" },
                            new[] { "wp_bpk_udaloy", "wp_skr_krivak2" },
                            new[] { "wp_skr_krivak2", "wp_skr_krivak1" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "blue", Name = "Carrier group", BearingDeg = 195, Nm = 150, CourseDeg = 0, Knots = 16, Orders = TestOrders.Transit,
                        Units = new[]
                        {
                            new[] { "usn_cv_kitty_hawk", "usn_cvn_nimitz", "usn_cv_america_79", "usn_cv_forrestal_75" },
                            new[] { "usn_cg_ticonderoga", "usn_cg_belknap", "usn_cg_leahy" },
                            new[] { "usn_dd_spruance", "usn_ddg_adams_late" },
                            new[] { "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84" },
                        },
                    },
                },
            },
            // ((Package L2: sides swapped for this test only, in East Asia 1985 as in Red Tide) Your Soviet SAG against the
            // computer's US carrier group with its whole air wing and an SSN.)
            new TestScenario
            {
                Id = "sag-vs-cvbg", Title = "Your Soviet SAG vs a US carrier group", ComputerSide = "blue", PlayerSide = "red",
                Exercises = "The US Navy's doctrine: F (E-2C up, F-14 CAP on two axes, Alert 5 and scrambles, reliefs before bingo); C/J/K (escorted Alpha strikes with "
                            + "EA-6B jammers and SEAD); B (Harpoon and Tomahawk salvos); L2 (LAMPS over-the-horizon targeting, identification, per-role stations); "
                            + "A/H (its escorts' postures and stations); D (its SSN).",
                Watch = "An E-2C and two CAP barriers toward you; alert Tomcats launch at your missiles' carriers; a strike arrives with its jammers and HARMs ahead; "
                        + "an SH-60/SH-2 goes out ahead when its Harpoons have only a stale track; its fighters identify what they don't know.",
                Anchors = new[] { new[] { 25.0, 135.0 }, new[] { 22.0, 140.0 }, new[] { 28.0, 137.0 } },
                MinDepthM = 200,
                Groups = new[]
                {
                    new TestGroup
                    {
                        Side = "red", Name = "Soviet SAG", CourseDeg = 180, Knots = 18, Orders = TestOrders.Transit,
                        Units = new[]
                        {
                            new[] { "wp_rkr_kirov", "wp_rkr_slava", "wp_rkr_kresta1" },
                            new[] { "wp_em_sovremenny", "wp_bpk_udaloy" },
                            new[] { "wp_bpk_udaloy", "wp_bpk_kara" },
                            new[] { "wp_skr_krivak2", "wp_skr_krivak1" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "blue", Name = "Carrier group", BearingDeg = 180, Nm = 200, CourseDeg = 0, Knots = 16, Orders = TestOrders.Attack, Target = "Soviet SAG",
                        Units = new[]
                        {
                            new[] { "usn_cvn_nimitz", "usn_cv_kitty_hawk", "usn_cvn_enterprise", "usn_cv_america_79" },
                            new[] { "usn_cg_ticonderoga", "usn_cgn_virginia", "usn_cg_belknap" },
                            new[] { "usn_dd_spruance", "usn_ddg_kidd" },
                            new[] { "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "blue", Name = "SSN", BearingDeg = 190, Nm = 60, CourseDeg = 10, Knots = 8, Orders = TestOrders.Attack, Target = "Soviet SAG",
                        Units = new[] { new[] { "usn_ssn_los_angeles", "usn_ssn_sturgeon", "usn_ssn_permit" } },
                    },
                },
            },
            // ((Allied battle AI, package 2) The one test battle with allies: your destroyers beside a cruiser
            // group and a carrier group of your own side under other commanders (TestGroup.Allied: the scenario's own switch, no Career
            // needed), against a Soviet surface group. Always played as blue, as the swapped test above is always red.)
            new TestScenario
            {
                Id = "allied-action", Title = "Your destroyers beside an allied cruiser group and an allied carrier", PlayerSide = "blue",
                Exercises = "The allied battle AI (the third side of the game, \"Allied forces\"): the allied cruiser group's postures and salvos and the allied carrier's decks "
                            + "(AEW, CAP, strikes, alerts), led by the same commander as the enemy's groups; A/B/C: the Soviet group against three groups under two commands.",
                Watch = "The two allied groups are friends of another side: they take no order of yours, manoeuvre by themselves and fire on the Soviet group, never on you; "
                        + "the allied carrier flies its own CAP and strike. In the mod's log their commander's lines start with \"Allied battle AI:\"; "
                        + "this report counts the enemy commander's lines alone.",
                Anchors = new[] { new[] { 25.0, 135.0 }, new[] { 22.0, 140.0 }, new[] { 28.0, 137.0 } },
                MinDepthM = 200,
                Groups = new[]
                {
                    new TestGroup
                    {
                        Side = "blue", Name = "Destroyer division", CourseDeg = 0, Knots = 18, Orders = TestOrders.Transit,
                        Units = new[]
                        {
                            new[] { "usn_dd_spruance", "usn_ddg_kidd" },
                            new[] { "usn_dd_spruance", "usn_ddg_adams_late" },
                            new[] { "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "blue", Name = "Allied cruiser group", Allied = true, BearingDeg = 90, Nm = 25, CourseDeg = 0, Knots = 18, Orders = TestOrders.Attack,
                        Units = new[]
                        {
                            new[] { "usn_cg_ticonderoga", "usn_cgn_virginia", "usn_cg_belknap" },
                            new[] { "usn_ddg_kidd", "usn_cgn_california", "usn_ddg_adams_late" },
                            new[] { "usn_dd_spruance" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "blue", Name = "Allied carrier group", Allied = true, BearingDeg = 180, Nm = 40, CourseDeg = 0, Knots = 16, Orders = TestOrders.Hold,
                        Units = new[]
                        {
                            new[] { "usn_cv_kitty_hawk", "usn_cvn_nimitz", "usn_cv_america_79", "usn_cv_forrestal_75" },
                            new[] { "usn_cg_belknap", "usn_cg_leahy", "usn_cg_ticonderoga" },
                            new[] { "usn_dd_spruance", "usn_ddg_adams_late" },
                            new[] { "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84" },
                        },
                    },
                    new TestGroup
                    {
                        Side = "red", Name = "Soviet surface group", BearingDeg = 0, Nm = 120, CourseDeg = 180, Knots = 18, Orders = TestOrders.Attack, Target = "Destroyer division",
                        Units = new[]
                        {
                            new[] { "wp_rkr_slava", "wp_rkr_kresta1" },
                            new[] { "wp_em_sovremenny" },
                            new[] { "wp_em_sovremenny", "wp_bpk_udaloy" },
                            new[] { "wp_bpk_udaloy", "wp_bpk_kara" },
                            new[] { "wp_skr_krivak2", "wp_skr_krivak1" },
                        },
                    },
                },
            },
        };

        public static TestScenario Scenario(string id) => Scenarios.Concat(Specials).FirstOrDefault(s => s.Id == id);

        // What the scenario puts to work and what to watch, for the side the computer has in this campaign (the
        // carrier's decks are tested only when the carrier is the computer's).
        public static (string Exercises, string Watch) TextsFor(CampaignState state, TestScenario scenario)
        {
            string computer = scenario.Groups.Select(g => g.Side).FirstOrDefault(side => !PlayerOf(state, scenario, side));
            return computer == scenario.ComputerSide || scenario.OtherExercises == null
                ? (scenario.Exercises, scenario.Watch)
                : (scenario.OtherExercises, scenario.OtherWatch ?? scenario.Watch);
        }

        // ((Package L2) Whether `side` is the player's in this scenario: its own PlayerSide when it has one, else the campaign's.)
        public static bool PlayerOf(CampaignState state, TestScenario scenario, string side) =>
            scenario.PlayerSide != null ? side == scenario.PlayerSide : state.IsPlayerSide(side);

        // ((Package L2) A landing group's beach: the port nearest the sea point of a side other than its own, within LandingPortNm.)
        public const double LandingPortNm = 200;

        private static BaseDefinition LandingPort(CampaignState state, string side, GeoPoint anchor) =>
            state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) is string owner && owner != side
                                              && GeoPoint.DistanceNm(state.Position(b), anchor) <= LandingPortNm)
                .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), anchor)).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();

        // ((Package L2) The copy's sides swapped for a scenario played from the other side: its player side the scenario's, the computer's
        // campaign AI given to the side the player had (its tasks are the test's own, GiveTask) and taken from the side the player plays now.
        // Only ever on the copy (Build): the live campaign is never touched.)
        internal static void Swap(CampaignState copy, string player)
        {
            string was = copy.PlayerSideId;
            if (was == player)
                return;
            copy.PlayerSideId = player;
            copy.AiSides.Remove(player);
            if (was != null && !copy.AiSides.ContainsKey(was))
                copy.AiSides[was] = new SideAiState { SideId = was };
        }

        // Who commands what in a scenario: "yours" for the player's side.
        public static string SideText(CampaignState state, string sideId) => state.IsPlayerSide(sideId) ? "yours" : "the computer's";

        // The scenario against a campaign as it stands (its catalogue, its theatre's seas, who holds which airfield): what it would be
        // fought with and where, or why it can't be (Refused). Reads only.
        public static TestSetup Resolve(CampaignState state, NavGrid nav, TestScenario scenario)
        {
            CampaignDefinition definition = state.Definition;
            var setup = new TestSetup { Scenario = scenario };
            var sides = new HashSet<string>(definition.sides.Select(s => s.id));
            foreach (string side in scenario.Groups.Select(g => g.Side).Concat(scenario.Fields.Select(f => f.Side)).Distinct())
                if (!sides.Contains(side))
                    return Refuse(setup, $"this campaign has no side \"{side}\"");
            if (!scenario.Groups.Any(g => PlayerOf(state, scenario, g.Side)) || scenario.InsertionAt == null && scenario.Groups.All(g => PlayerOf(state, scenario, g.Side)))
                return Refuse(setup, "it needs a group of yours and one of the computer's, and this campaign's sides don't give both");
            string Pick(string side, IEnumerable<string> units) =>
                units.FirstOrDefault(u => definition.catalogue.Any(e => e.unit == u && e.side == side && !e.ground));
            var missing = new List<string>();
            foreach (TestGroup group in scenario.Groups)
            {
                var units = new List<string>();
                if (group.Kind == TestGroupKind.Convoy)
                {
                    List<string> merchants = group.Nation != null && definition.convoys.merchants.TryGetValue(group.Nation, out List<string> m) ? m : null;
                    if (merchants == null || merchants.Count == 0)
                        missing.Add($"{group.Nation ?? "?"} merchants (campaign.json convoys)");
                    else
                        units.AddRange(Enumerable.Range(0, group.Merchants).Select(i => merchants[i % merchants.Count]));
                }
                else
                    foreach (string[] slot in group.Units)
                    {
                        string unit = Pick(group.Side, slot);
                        if (unit == null)
                            missing.Add($"{string.Join(" or ", slot)} ({group.Side})");
                        else
                            units.Add(unit);
                    }
                setup.Units[group] = units;
            }
            foreach (TestField field in scenario.Fields)
                if (Pick(field.Side, field.Units) == null)
                    missing.Add($"{string.Join(" or ", field.Units)} ({field.Side})");
            if (missing.Count > 0)
                return Refuse(setup, $"this campaign's catalogue has no {string.Join(", ", missing.Distinct().Take(4))}{(missing.Count > 4 ? $" and {missing.Count - 4} more" : "")}");

            // The first sea point in the theatre where every ship group starts in open water and every field and flight finds its base.
            var tried = new List<string>();
            foreach (double[] candidate in scenario.Anchors)
            {
                var anchor = new GeoPoint(candidate[0], candidate[1]);
                string why = Fits(state, nav, setup, anchor);
                if (why == null)
                    return setup;
                tried.Add($"{Where(anchor)}: {why}");
            }
            setup.Fields.Clear();
            return Refuse(setup, $"no sea point of it fits this campaign ({string.Join("; ", tried)})");
        }

        private static TestSetup Refuse(TestSetup setup, string why)
        {
            setup.Refused = why;
            return setup;
        }

        // Whether the scenario fits round `anchor` (null) or why not; on success the setup's anchor, axis and fields are set.
        private static string Fits(CampaignState state, NavGrid nav, TestSetup setup, GeoPoint anchor)
        {
            CampaignDefinition definition = state.Definition;
            TestScenario scenario = setup.Scenario;
            if (!definition.bounds.Contains(anchor.Lat, anchor.Lon))
                return "outside the theatre";
            setup.Anchor = anchor;
            setup.AxisDeg = 0;
            if (scenario.AxisToPortOf != null)
            {
                BaseDefinition port = definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == scenario.AxisToPortOf)
                    .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), anchor)).FirstOrDefault();
                if (port == null || GeoPoint.DistanceNm(state.Position(port), anchor) > 150)
                    return $"no port of {scenario.AxisToPortOf}'s within 150 nm";
                setup.AxisDeg = GeoPoint.BearingDeg(anchor, state.Position(port));
            }
            foreach (TestGroup group in scenario.Groups.Where(g => g.Kind != TestGroupKind.Flight))
            {
                GeoPoint start = setup.StartOf(group);
                bool submarines = setup.Units[group].Any(u => IsSubmarineIni(u));
                int depth = submarines && scenario.InsertionAt == null ? Math.Max(scenario.MinDepthM, SubmarineDepthM) : scenario.MinDepthM;
                if (!nav.IsNavigable(start) || nav.DepthM(start) < depth)
                    return $"{group.Name} would start in {nav.DepthM(start)} m of water at {Where(start)} (needs {depth} m)";
            }
            ContactRanges ranges = scenario.Coastal ? ContactRanges.Coastal : ContactRanges.OpenSea;
            setup.Fields.Clear();
            foreach (TestField field in scenario.Fields)
            {
                BaseDefinition b = definition.bases
                    .Where(x => x.kind == BaseKind.AirBase && state.OwnerOf(x.id) == field.Side
                                && GeoPoint.DistanceNm(BattleFields.PlaceOf(x), anchor) <= ranges.AirJoinNm - 10)
                    .OrderBy(x => GeoPoint.DistanceNm(BattleFields.PlaceOf(x), anchor)).FirstOrDefault();
                if (b == null)
                    return $"no airfield of {field.Side}'s within {ranges.AirJoinNm - 10:0} nm for the {field.Name}";
                string unit = field.Units.First(u => definition.catalogue.Any(e => e.unit == u && e.side == field.Side && !e.ground));
                setup.Fields[field] = (b, unit);
            }
            foreach (TestGroup flight in scenario.Groups.Where(g => g.Kind == TestGroupKind.Flight))
                if (HomeField(state, flight.Side, anchor) == null)
                    return $"no airfield of {flight.Side}'s for the {flight.Name} to come from";
            foreach (TestGroup landing in scenario.Groups.Where(g => g.Orders == TestOrders.Land))
                if (LandingPort(state, landing.Side, anchor) == null)
                    return $"no port of another side's within {LandingPortNm:0} nm for the {landing.Name} to land at";
            return null;
        }

        // (By the campaign's naming of submarine classes: Resolve reads no catalogue.)
        private static bool IsSubmarineIni(string unitIni) => unitIni.Contains("_ss_") || unitIni.Contains("_ssn_") || unitIni.Contains("_ssgn_") || unitIni.Contains("_ssg_") || unitIni.Contains("_ssbn_");

        private static BaseDefinition HomeField(CampaignState state, string side, GeoPoint near) =>
            state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == side)
                .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), near)).FirstOrDefault();

        private static BaseDefinition HomePort(CampaignState state, string side, GeoPoint near) =>
            state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == side)
                .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), near)).FirstOrDefault();

        public static string Where(GeoPoint p) =>
            string.Format(CultureInfo.InvariantCulture, "{0:0.0}{1} {2:0.0}{3}", Math.Abs(p.Lat), p.Lat >= 0 ? "N" : "S",
                          Math.Abs(p.Lon > 180 ? p.Lon - 360 : p.Lon), (p.Lon > 180 ? p.Lon - 360 : p.Lon) >= 0 ? "E" : "W");

        // The test battle of `scenario` at day or night, built on a copy of `live`'s campaign (live itself is only read). Refused: why
        // not (its setup, or the copy unreadable). Anything unexpected throws (the caller logs it and tells the player).
        public static TestBattle Build(CampaignSim live, TestScenario scenario, bool night)
        {
            var battle = new TestBattle { Scenario = scenario, Night = night, Title = $"BATTLE AI TEST: {scenario.Title}" };
            TestSetup setup = Resolve(live.State, live.Nav, scenario);
            if (setup.Refused != null)
            {
                battle.Refused = $"{scenario.Title}: {setup.Refused}.";
                return battle;
            }
            CampaignSim sim = Copy(live, out string refused);
            if (sim == null)
            {
                battle.Refused = $"The campaign could not be copied for the test ({refused}).";
                return battle;
            }
            battle.Sim = sim;
            CampaignState state = sim.State;
            IUnitCatalog catalog = sim.Catalog;
            // ((Package L2) A scenario played from the other side: the copy's sides swapped (never the live campaign's).)
            string ownSide = state.PlayerSideId;
            if (scenario.PlayerSide != null && scenario.PlayerSide != state.PlayerSideId)
            {
                Swap(state, scenario.PlayerSide);
                battle.Notes.Add($"sides swapped for this test only: you play {scenario.PlayerSide} (your campaign's side is {ownSide}), the computer the other");
            }
            ClearTheSea(state, setup.Anchor);

            // The battle's hour: the next day or night hour, local solar time at the sea point.
            int hour = night ? NightHour : DayHour;
            double utc = SetupHourUtc(hour, setup.Anchor.Lon);
            DateTime at = state.Now.Date.AddHours(utc);
            while (at <= state.Now)
                at = at.AddDays(1);
            state.Now = at;

            // The groups, then the fields, then the computer's tasks.
            var movers = new Dictionary<string, Mover>();
            foreach (TestGroup group in scenario.Groups)
                movers[group.Name] = group.Kind == TestGroupKind.Flight ? (Mover)AddFlight(state, catalog, setup, group, at) : AddGroup(state, catalog, sim.Nav, setup, group, at);
            foreach (TestField field in scenario.Fields)
                AddField(state, catalog, setup, field, battle.Notes);
            foreach (TestGroup group in scenario.Groups.Where(g => !state.IsPlayerSide(g.Side)))
                GiveTask(state, group, movers, at, setup.Anchor);
            // ((Allied battle AI, package 2) The test's allies: the scenario's groups of the tester's side marked so, each with the
            // campaign mission its battle orders are read from (GiveMission; BattleOrders.TaskOf).)
            List<TestGroup> allies = scenario.Groups.Where(g => g.Allied && state.IsPlayerSide(g.Side)).ToList();
            foreach (TestGroup group in allies)
                GiveMission(group, movers);

            string player = state.PlayerSideId;
            BaseDefinition insertionAt = scenario.InsertionAt == null ? null : state.Base(scenario.InsertionAt);
            string enemy = insertionAt != null ? state.OwnerOf(insertionAt.id) : scenario.Groups.Select(g => g.Side).First(s => !state.IsPlayerSide(s));
            if (scenario.InsertionAt != null && (insertionAt == null || state.IsPlayerSide(enemy)))
            {
                battle.Refused = $"{scenario.Title}: {scenario.InsertionAt} isn't an enemy base in this campaign.";
                return battle;
            }
            var engagement = new Engagement
            {
                Id = state.NextId(), Point = setup.Anchor, At = at, PlayerSideId = player, EnemySideId = enemy,
                Ranges = scenario.Coastal ? ContactRanges.Coastal : ContactRanges.OpenSea,
            };
            // ((Rework G8) Its ring the battle's centre, as a played one's.)
            if (insertionAt != null)
            {
                Insertion job = sim.Battles.Seabed?.Around(state.Position(insertionAt)) is Seabed bed
                    ? SealInsertions.Make(state, bed, insertionAt, (TaskForce)movers[scenario.Groups[0].Name], 0) : null;
                if (job == null)
                {
                    battle.Refused = $"{scenario.Title}: no ring off {insertionAt.name}.";
                    return battle;
                }
                engagement.Insertion = job;
                engagement.Point = job.Ring;
            }
            engagement.Contacts.AddRange(movers.Values);
            var deployment = new Deployment();
            foreach (Mover mover in movers.Values.Where(m => m.SideId == player))
            {
                if (mover is TaskForce taskForce)
                    deployment.TaskForces.Add(taskForce);
                else if (mover is Flight flight)
                    deployment.Flights.Add(flight);
            }
            // ((Rework N3) The scenario's units only: no lane traffic drawn into a test battle.)
            sim.Battles.Traffic = null;
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            // ((Allied battle AI, package 1) Run from a Career save, the copy keeps the mode and the post, and the
            // scenario's groups, in no command tree, would be another commander's: the tester's own ships an allied side's. A test
            // battle's plan is never marked (BattlePlan.TestBattle: read by BattleSides.Mark wherever the plan is marked again, as its
            // fields are placed and as its mission is written); the markers its planning just set come off.)
            // ((Allied battle AI, package 2) But for the allies the scenario itself names: marked from the plan's own switch, here and
            // wherever the plan is marked again (BattleSides.Mark: as its fields are placed, as its mission is settled).)
            plan.TestBattle = true;
            plan.TestAllies = allies.Count > 0 ? new HashSet<int>(allies.Select(g => movers[g.Name].Id)) : null;
            BattleSides.Mark(state, plan);
            if (allies.Count > 0)
                battle.Notes.Add($"allies for this test only: {string.Join(", ", allies.Select(g => g.Name))} fight under another commander, led by the allied battle AI "
                                 + "(with the Battle AI on and a game version with named sides; else they are yours to order)");
            state.PendingEngagement = engagement;
            // Fair weather whatever the season's (the same test alike each time; the hour still day or night): a few clouds, a light wind,
            // sea state 2, no rain, fog or storm.
            if (plan.Weather != null)
            {
                plan.Weather.Clouds = "Scattered";
                plan.Weather.SeaState = 2;
                plan.Weather.WindKnots = Math.Min(plan.Weather.WindKnots, 8);
                plan.Weather.Rain = plan.Weather.Snow = plan.Weather.Fog = plan.Weather.Thunderstorm = plan.Weather.Typhoon = false;
            }
            try
            {
                // ((C8) A test battle is no look at the enemy's fields: no intel written.)
                sim.Battles.PlaceFields(plan, look: false);
            }
            catch (Exception e)
            {
                battle.Notes.Add($"the airfields were not placed ({e.Message}): fought without them");
            }
            plan.Briefing = BriefingOf(state, scenario, setup, at, night, movers);
            battle.Plan = plan;

            // What it was set up with, and anything of it the plan left out.
            battle.Notes.Insert(0, $"{scenario.Title}, {(night ? "night" : "day")}, {TimeText.Dated(at)}, at {Where(setup.Anchor)} ({sim.Nav.DepthM(setup.Anchor):N0} m of water), "
                                   + $"you {player}, the computer {enemy}, weather {plan.Weather?.Describe() ?? "as the season gives it"}");
            foreach (TestGroup group in scenario.Groups)
            {
                Mover mover = movers[group.Name];
                int planned = plan.Units.Count(u => (u.TaskForce != null && u.TaskForce == mover) || (u.Flight != null && u.Flight == mover));
                battle.Notes.Add($"{group.Name} ({(allies.Contains(group) ? "an ally's" : SideText(state, group.Side))}, {group.Orders.ToString().ToLowerInvariant()}{(group.Target != null ? $" {group.Target}" : "")}): "
                                 + $"{string.Join(", ", setup.Units.TryGetValue(group, out List<string> units) && units.Count > 0 ? units : new List<string> { $"{group.Aircraft} {mover.Name}" })}"
                                 + (planned == 0 ? "; LEFT OUT of the battle's plan" : $"; {planned} in the battle"));
            }
            return battle;
        }

        // UTC hour (0-24) of the local solar `hour` at longitude `lon`.
        internal static double SetupHourUtc(int hour, double lon) => SetupNorm24(hour - (lon > 180 ? lon - 360 : lon) / 15);

        private static double SetupNorm24(double h) => (h % 24 + 24) % 24;

        // The campaign's state written as a save and read back: a state sharing nothing with `live`'s but its definition (read-only), on a
        // simulation of its own over the same sea grid, catalogue and seabed files (read-only caches).
        internal static CampaignSim Copy(CampaignSim live, out string refused)
        {
            CampaignDefinition definition = live.State.Definition;
            var header = new CampaignSave.Header
            {
                CampaignId = definition.Id, CampaignName = definition.name, Name = "Battle AI test copy", PlayerSideId = live.State.PlayerSideId,
                SavedAt = DateTime.Now, CampaignTime = live.State.Now,
            };
            CampaignState copy = CampaignSave.Read(CampaignSave.Write(live.State, header), definition, out _, out refused);
            if (copy == null)
                return null;
            var sim = new CampaignSim(copy, live.Nav, live.Catalog) { WallClock = live.WallClock };
            sim.Battles.Seabed = live.Battles.Seabed;
            return sim;
        }

        // The copy's sea cleared for the test: no group at sea, no flight, no armed flight waiting, no contact or merge pending, no AI task,
        // and the aircraft at fields within ClearAirNm of the sea point stood down (only the scenario's come into the battle).
        private static void ClearTheSea(CampaignState state, GeoPoint anchor)
        {
            state.PendingEngagement = null;
            state.PendingMerge = null;
            state.Disengaged.Clear();
            state.TaskForces.RemoveAll(t => t.AtSea);
            state.Flights.Clear();
            state.PendingFlights.Clear();
            foreach (SideAiState ai in state.AiSides.Values)
                ai.Tasks.Clear();
            foreach (Squadron squadron in state.Squadrons)
                if (state.Base(squadron.BaseId) is BaseDefinition b && GeoPoint.DistanceNm(state.Position(b), anchor) <= ClearAirNm)
                    foreach (Airframe airframe in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready))
                        airframe.Status = AirframeStatus.Maintenance;
            // ((Package L2) The sides' intelligence on the groups cleared off the sea forgotten: the battle AI seeds its picture with its side's
            // campaign contacts (BattlePictures.Datums), and a test's are its own groups alone.)
            foreach (SideIntel intel in state.Intel.Values)
                foreach (int gone in intel.Contacts.Keys.Where(id => state.Mover(id) == null).ToList())
                    intel.Contacts.Remove(gone);
        }

        private static string NationOf(CampaignState state, string side, string unitIni) =>
            state.Definition.catalogue.FirstOrDefault(e => e.unit == unitIni && e.side == side)?.nation
            ?? state.Definition.sides.FirstOrDefault(s => s.id == side)?.nations?.FirstOrDefault() ?? "US";

        private static TaskForce AddGroup(CampaignState state, IUnitCatalog catalog, NavGrid nav, TestSetup setup, TestGroup group, DateTime at)
        {
            GeoPoint start = setup.StartOf(group);
            List<string> units = setup.Units[group];
            BaseDefinition home = HomePort(state, group.Side, start);
            string nation = group.Kind == TestGroupKind.Convoy ? group.Nation : NationOf(state, group.Side, units[0]);
            var taskForce = new TaskForce
            {
                Id = state.NextId(), Name = group.Name, SideId = group.Side, Nation = nation, Position = start,
                SailedAt = at.AddDays(-1), SailedFrom = home?.id,
            };
            if (group.Kind == TestGroupKind.Convoy)
                taskForce.Convoy = new Convoy { FromBaseId = home?.id, ToBaseId = home?.id, Ships = units.Count, Phase = ConvoyPhase.Outbound, Number = 900 + taskForce.Id % 100 };
            foreach (string unit in units)
            {
                var hull = new Hull { Id = state.NextShipId(), UnitIni = unit, HomeId = home?.id };
                if (group.Kind == TestGroupKind.Convoy)
                {
                    hull.Name = $"{catalog.DisplayName(unit)} (convoy {taskForce.Convoy.Number})";
                    hull.Fuel = 1;
                }
                else
                {
                    Shipyards.NameHull(state, catalog, hull, group.Side);
                    Shipyards.HullLoadout(catalog, hull, at.Year);
                    Logistics.Fill(hull, catalog.Ship(unit));
                }
                taskForce.Ships.Add(hull);
            }
            taskForce.SpeedKnots = Math.Min(group.Knots, Logistics.SpeedOf(taskForce, catalog));
            if (group.Orders != TestOrders.Hold)
            {
                // A route ahead on its course, as far as the sea goes that way.
                for (double nm = RouteNm; nm >= 10; nm -= 10)
                {
                    GeoPoint ahead = GeoPoint.Offset(start, setup.CourseOf(group), nm);
                    if (nav.IsNavigable(ahead))
                    {
                        taskForce.Route.Add(new RoutePoint { Point = ahead, IsWaypoint = true });
                        break;
                    }
                }
            }
            state.TaskForces.Add(taskForce);
            return taskForce;
        }

        private static Flight AddFlight(CampaignState state, IUnitCatalog catalog, TestSetup setup, TestGroup group, DateTime at)
        {
            CampaignDefinition definition = state.Definition;
            string unit = group.Units[0].First(u => definition.catalogue.Any(e => e.unit == u && e.side == group.Side && !e.ground));
            setup.Units[group] = Enumerable.Repeat(unit, group.Aircraft).ToList();
            GeoPoint start = setup.StartOf(group);
            BaseDefinition field = HomeField(state, group.Side, start);
            AircraftSpec spec = catalog.Aircraft(unit);
            LoadoutSpec loadout = spec.Loadouts.FirstOrDefault();
            var squadron = new Squadron { Id = state.NextId(), Name = $"{group.Name} (test)", SideId = group.Side, BaseId = field.id, Nation = NationOf(state, group.Side, unit) };
            state.Squadrons.Add(squadron);
            var flight = new Flight
            {
                Id = state.NextId(), Name = group.Name, SideId = group.Side, Nation = squadron.Nation, SquadronId = squadron.Id, UnitIni = unit,
                LoadoutName = loadout?.Name, Position = start, SpeedKnots = spec.CruiseKnots,
                FuelNm = spec.CruiseRangeNm * (loadout?.RangeFactor ?? 1), MaxFuelNm = spec.CruiseRangeNm * (loadout?.RangeFactor ?? 1),
            };
            flight.Route.Add(new RoutePoint { Point = GeoPoint.Offset(start, setup.CourseOf(group), RouteNm), IsWaypoint = true });
            for (int i = 0; i < group.Aircraft; i++)
            {
                var airframe = new Airframe { Id = state.NextId(), UnitIni = unit, Status = AirframeStatus.Airborne };
                squadron.Airframes.Add(airframe);
                flight.Airframes.Add(airframe);
            }
            flight.AircraftAtTakeOff = flight.Airframes.Count;
            if (loadout != null)
                foreach (var weapon in loadout.Weapons)
                    flight.Weapons[weapon.Key] = weapon.Value * group.Aircraft;
            state.Flights.Add(flight);
            return flight;
        }

        // A squadron of the field's aircraft, Ready, at its airfield, with the weapons and fuel for two sorties of every loadout of theirs
        // in the field's stock (whatever the field held).
        private static void AddField(CampaignState state, IUnitCatalog catalog, TestSetup setup, TestField field, List<string> notes)
        {
            var (b, unit) = setup.Fields[field];
            var squadron = new Squadron { Id = state.NextId(), Name = $"{field.Name} (test)", SideId = field.Side, BaseId = b.id, Nation = NationOf(state, field.Side, unit) };
            for (int i = 0; i < field.Count; i++)
                squadron.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = unit, Status = AirframeStatus.Ready });
            state.Squadrons.Add(squadron);
            BaseStock stock = state.StockOf(b.id);
            foreach (LoadoutSpec loadout in catalog.Aircraft(unit).Loadouts)
                foreach (var supply in SupplyClasses.ByClass(catalog, loadout.Weapons, aircraft: true))
                    stock.Add(supply.Key, supply.Value * field.Count * 2);
            stock.JetFuelT += 50.0 * field.Count;
            notes.Add($"{field.Name} ({SideText(state, field.Side)}): {field.Count} {unit} ready at {b.name}, {GeoPoint.DistanceNm(BattleFields.PlaceOf(b), setup.Anchor):0} nm off");
        }

        // The computer's group's campaign task, which its battle orders follow (BattleOrders.Intent; a spotter's orbit, Battles.SpotterOrbitOf).
        private static void GiveTask(CampaignState state, TestGroup group, Dictionary<string, Mover> movers, DateTime at, GeoPoint anchor)
        {
            if (group.Orders == TestOrders.Land && state.AiSides.TryGetValue(group.Side, out SideAiState lander) && LandingPort(state, group.Side, anchor) is BaseDefinition beach)
            {
                lander.Tasks.Add(new InvasionTask { Id = state.NextId(), MoverId = movers[group.Name].Id, BaseId = beach.id, Since = at });
                return;
            }
            if (!state.AiSides.TryGetValue(group.Side, out SideAiState ai))
                return;
            Mover mover = movers[group.Name];
            Mover target = group.Target != null && movers.TryGetValue(group.Target, out Mover t) ? t : null;
            switch (group.Orders)
            {
                case TestOrders.Attack when target != null:
                    ai.Tasks.Add(new InterceptTask { Id = state.NextId(), MoverId = mover.Id, TargetId = target.Id, Why = "a Battle AI test", Since = at });
                    break;
                case TestOrders.Escort when target != null:
                    ai.Tasks.Add(new EscortTask { Id = state.NextId(), MoverId = mover.Id, ConvoyId = target.Id, Escorting = true, Since = at });
                    break;
                case TestOrders.Spot when target != null && mover is Flight flight:
                    ai.Tasks.Add(new AirMissionTask
                    {
                        Id = state.NextId(), MoverId = flight.Id, Mission = AirMission.Spot, SquadronId = flight.SquadronId, UnitIni = flight.UnitIni,
                        LoadoutName = flight.LoadoutName, Count = flight.Airframes.Count, TargetId = target.Id, Launched = true, Since = at,
                    });
                    break;
            }
        }

        // (Allied battle AI, package 2) An allied group's campaign mission for the test, which its battle orders are read from as any
        // group's of the player's side under another commander (BattleOrders.TaskOf, Allies): Hold a patrol where it starts (it holds),
        // Attack a hunt there (it holds, and goes for the enemy ship its side finds near: the nearest thing a mission has to a chase,
        // which only a commander's own order gives), Escort the group named Target (Follow: it escorts it); Transit none (it sails on).
        private static void GiveMission(TestGroup group, Dictionary<string, Mover> movers)
        {
            if (!(movers[group.Name] is TaskForce taskForce))
                return;
            Mover target = group.Target != null && movers.TryGetValue(group.Target, out Mover t) ? t : null;
            switch (group.Orders)
            {
                case TestOrders.Hold:
                    taskForce.Mission = new GroupMission { Kind = MissionKind.Patrol, Point = taskForce.Position, AreaNm = 20 };
                    break;
                case TestOrders.Attack:
                    taskForce.Mission = new GroupMission { Kind = MissionKind.Hunt, Point = taskForce.Position, AreaNm = 20 };
                    break;
                case TestOrders.Escort when target != null:
                    taskForce.Mission = new GroupMission { Kind = MissionKind.Follow, TargetId = target.Id };
                    break;
            }
        }

        // The battle's briefing (its paper in the game's pause menu, and the mission's description): marked as a test, what it is for and
        // what to watch.
        private static Briefing BriefingOf(CampaignState state, TestScenario scenario, TestSetup setup, DateTime at, bool night, Dictionary<string, Mover> movers)
        {
            var briefing = new Briefing
            {
                From = "DCM BATTLE AI TEST", To = "TEST COMMANDER", Subject = $"BATTLE AI TEST: {scenario.Title.ToUpperInvariant()}",
                DateTimeGroup = at.ToString("ddHHmm'Z' MMM yy", CultureInfo.InvariantCulture).ToUpperInvariant(),
                Closing = "A test: its result is thrown away.",
            };
            var allied = new HashSet<string>(scenario.Groups.Where(g => g.Allied && state.IsPlayerSide(g.Side)).Select(g => g.Name));
            briefing.Add("SITUATION", new[]
            {
                "THIS IS A TEST BATTLE. Nothing of it reaches the campaign: no losses, no renown, no stocks; the campaign map comes back exactly as it was.",
                $"At {Where(setup.Anchor)}, {(night ? "at night" : "by day")}. Yours: {string.Join(", ", movers.Values.Where(m => state.IsPlayerSide(m.SideId) && !allied.Contains(m.Name)).Select(m => m.Name))}. "
                // ((Allied battle AI, package 2) The test's allies in the contact screen's own words.)
                + (allied.Count > 0 ? $"Under other commanders, fighting beside you in this battle: {string.Join(", ", allied)}. " : "")
                + $"The computer's: {string.Join(", ", movers.Values.Where(m => !state.IsPlayerSide(m.SideId)).Select(m => m.Name))}"
                + (scenario.Fields.Length > 0 ? $"; aircraft at {string.Join(", ", setup.Fields.Select(f => $"{f.Value.Field.name} ({f.Key.Name}, {SideText(state, f.Key.Side)})"))}." : "."),
            });
            var (exercises, watch) = TextsFor(state, scenario);
            briefing.Add("MISSION", new[] { $"Exercises the computer's battle AI: {exercises}", $"Watch: {watch}", "After the debrief's Exit the Battle AI report opens on the campaign map." });
            return briefing;
        }
    }
}

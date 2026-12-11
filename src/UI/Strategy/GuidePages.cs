using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // A card of a page: a picture, a few sentences, the Encyclopedia entry with the figures.
    public sealed class GuideCard
    {
        public string Title { get; internal set; }
        public string Text { get; internal set; }
        public GuidePicture Picture { get; internal set; }
        public string LinkText { get; internal set; }
        public System.Windows.Input.ICommand LinkCommand { get; internal set; }
        internal string Entry;
    }

    // A numbered step of a page, with the real buttons it talks of.
    public sealed class GuideStep
    {
        public string Number { get; internal set; }
        public string Title { get; internal set; }
        public string Text { get; internal set; }
        public List<GuideLink> Keys { get; internal set; }
    }

    // A note beside the steps.
    public sealed class GuideNote
    {
        public string Title { get; internal set; }
        public string Text { get; internal set; }
    }

    // A topic's page: a title, a line, then cards or steps.
    public sealed class GuidePage
    {
        internal static readonly GuidePage Empty = new GuidePage();

        public string Title { get; internal set; } = "";
        public string Intro { get; internal set; } = "";
        public List<GuideCard> Cards { get; internal set; } = new List<GuideCard>();
        public List<GuideStep> Steps { get; internal set; } = new List<GuideStep>();
        public List<GuideNote> Notes { get; internal set; } = new List<GuideNote>();
        public Visibility CardsVisibility => Cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StepsVisibility => Steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // (The new Guide) The nine topics: each one short page, one text for every mode and campaign. The figures live in the Encyclopedia, each card
    // linking to its entry. Gone over for 1.0 against the code as it stands (the start screen, the contact's
    // DEPLOY ›, the enemy's share and peaks, its landings, the surprise submarine, FRONT SUPPORT, field limits, refits, the special orders).
    // Figures are read from their constants wherever the text gives one.
    public sealed partial class GuideViewModel
    {
        private static readonly (string Name, string Line)[] TopicNames =
        {
            ("First hour", "your first orders"),
            ("Your command", "ranks, orders from above"),
            ("Ships at sea", "moving, missions, fuel"),
            ("Aircraft", "air ops, strikes, carriers"),
            ("Battles", "contact to report"),
            ("The land war", "fronts, divisions, landings"),
            ("Supply", "lanes, depots, stocks"),
            ("Intelligence", "what you know of the enemy"),
            ("Winning the war", "war will and victory"),
        };

        private GuidePage MakePage(int topic)
        {
            switch (topic)
            {
                case 0: return FirstHour();
                case 1: return YourCommand();
                case 2: return ShipsAtSea();
                case 3: return AircraftPage();
                case 4: return BattlesPage();
                case 5: return LandWarPage();
                case 6: return SupplyPage();
                case 7: return IntelligencePage();
                default: return WinningPage();
            }
        }

        // Every page, for the test that each card's entry exists.
        internal IEnumerable<GuidePage> AllPages() => Enumerable.Range(0, TopicCount).Select(MakePage);

        private GuideCard Card(string title, GuidePicture picture, string text, string entry) => new GuideCard
        {
            Title = title, Picture = picture, Text = text, Entry = entry, LinkText = $"{entry} ›", LinkCommand = Command($"Guide entry {entry}", () => OpenEntry(entry)),
        };

        private static GuidePage Cards(string title, string intro, params GuideCard[] cards) => new GuidePage { Title = title, Intro = intro, Cards = cards.ToList() };

        private static GuideStep Step(int number, string title, string text, params GuideLink[] keys) =>
            new GuideStep { Number = $"{number}", Title = title, Text = text, Keys = keys.ToList() };

        // A button as the screen shows it, drawn only.
        private static GuideLink Key(string text) => new GuideLink { Text = text, Live = false };

        // --- 1 First hour ------------------------------------------------------------------------------------

        private GuidePage FirstHour() => new GuidePage
        {
            Title = "First hour",
            Intro = "Your first hours in command, one step at a time.",
            Steps = new List<GuideStep>
            {
                Step(1, "Choose your war", "Pick a campaign, Theatre Commander or Career and, where offered, a Difficulty for the whole war. NEXT: YOUR COMMANDER: name him, pick his Branch, "
                    + "then START CAMPAIGN (TAKE COMMAND in Career). New? Play Black Sea 1985 Tutorial: First Command.", Key("NEXT: YOUR COMMANDER")),
                Step(2, "Read the situation", "A new campaign opens paused with SITREP 001: where the war stands and what you command.", new GuideLink { Text = "Read SITREP 001", Command = _readSitrep }),
                Step(3, "Send out a task force", "Open Fleet on the left strip: Show centres the map on a task force. Double-click one of your bases to see what lies in port, and press Sortie to send a task force out.", Key("Fleet"), Key("Sortie")),
                Step(4, "Give an order", "Select a task force and right-click the sea to set its course. Right-click the group itself, or press MISSION in the bottom bar, for a patrol or a hunt.", Key("MISSION")),
                Step(5, "Start the clock", "Press Space. The clock stops by itself at a contact and for the news you chose in Options; the PAUSED line under the top bar says why.", Key("Space")),
                Step(6, "Meet the enemy", "A contact opens on its Briefing. Press DEPLOY › and place your groups on the Deploy tab, then PLAY BATTLE in Sea Power, or Auto-resolve to settle it. Avoid tries to break away.",
                    Key("DEPLOY ›"), Key("PLAY BATTLE"), Key("Auto-resolve")),
            },
            Notes = new List<GuideNote>
            {
                new GuideNote { Title = "In Career", Text = "You hold one post and take its orders from the admirals above you. Forces outside your post are read only, and below the theatre post you ask for ships instead of buying them." },
                new GuideNote { Title = "Stuck?", Text = "Point at any button: its tooltip says what it does, and a greyed choice says why it is greyed." },
                new GuideNote { Title = "Next", Text = "Open Logistics once a day: ships refuel and rearm in a friendly port, and a base has only what the sea lanes bring it. Then read Ships at sea and Battles." },
            },
        };

        // --- 2 Your command ----------------------------------------------------------------------------------

        private GuidePage YourCommand() => Cards("Your command", "Who you are in this war, who answers to you, and who you answer to.",
            Card("Two ways to play", GuidePicture.Choices("Theatre|every force yours", "Career|one post, then more"),
                "As Theatre Commander everything on your side is yours to order. In Career you hold one post, take the orders that come with it, and earn the next one. "
                + "The Difficulty chosen at the start sets your points and how hard the enemy pushes.", "Theatre Commander and Career"),
            Card("The chain of command", ChainPicture(),
                "Every task force, sector and fleet has a commander. In Admiralty, Command, you choose what you keep and what you hand down.", "Commanders"),
            Card("Orders from above", GuidePicture.Flow("Offered|read the briefing", "Accepted|on the map", "Done|the reward"),
                $"The Admiralty offers orders, and up to {Core.Sim.Admiralty.BoardSize} operations of which you take one. A rescue, a cable tap or a SEAL insertion has rules of its own. "
                + $"Declining is free as Theatre Commander; in Career most cost promotion points, and a {RankName(0)} can't refuse.", "Orders from above"),
            Card("Rank", RankPicture(),
                "As Theatre Commander, renown from battles and orders opens bigger ships in the Shipyard. In Career, promotion points from awards and orders raise your rank "
                + "once you have served a few days in it (the top bar says when); rank decides your post.", "Ranks and renown"),
            Card("New ships and aircraft", GuidePicture.Unit("usn_ffg_oliver_hazard_perry"),
                $"Spend points in the Shipyard, choosing each ship's weapons as you order her. Ships arrive in {Num(Core.Sim.Shipyards.MinShipDays)} to {Num(Core.Sim.Shipyards.MaxShipDays)} days "
                + "at a port away from the front, aircraft at an airfield. In Career, below the theatre post, you ask for them.", "New ships and aircraft"),
            Card("Medals and your record", MedalPicture(),
                "Click your portrait in the top bar for the Service Record: ribbons, service record, posts held and promotions. Citations come up as they are earned.", "Medals and service record"));

        private static GuidePicture ChainPicture()
        {
            GuidePicture p = GuidePicture.Plain();
            p.Line("M 260,52 L 260,74 M 110,74 L 410,74 M 110,74 L 110,96 M 260,74 L 260,96 M 410,74 L 410,96 M 110,132 L 110,146 M 60,146 L 160,146 M 60,146 L 60,154 M 160,146 L 160,154", GuidePicture.Soft, 1.5);
            foreach ((double x, double y, double w, string name) in new[] { (195.0, 18.0, 130.0, "Theatre"), (50.0, 96.0, 120.0, "Fleet"), (200.0, 96.0, 120.0, "Fleet"), (350.0, 96.0, 120.0, "Fleet"), (20.0, 154.0, 80.0, "Sector"), (120.0, 154.0, 80.0, "Sector") })
            {
                p.Area($"M {x},{y} L {x + w},{y} L {x + w},{y + 34} L {x},{y + 34} Z", GuidePicture.Box, GuidePicture.Edge, 1);
                p.Say(name, x, y + 8, GuidePicture.Ink, 14, w, TextAlignment.Center);
            }
            return p;
        }

        private static GuidePicture RankPicture()
        {
            GuidePicture p = GuidePicture.Plain();
            for (int rank = 0; rank < 6; rank++)
            {
                double x = 42 + rank * 74, high = 26 + rank * 21;
                p.Area($"M {x},{170 - high} L {x + 54},{170 - high} L {x + 54},170 L {x},170 Z", rank == 2 ? GuidePicture.Sand : GuidePicture.Box, GuidePicture.Edge, 1);
            }
            return p.Say("your rank", 174, 56, GuidePicture.Sand, 13, 100, TextAlignment.Center);
        }

        private static GuidePicture MedalPicture()
        {
            GuidePicture p = GuidePicture.Plain();
            var colours = new[] { GuidePicture.Ours, GuidePicture.Theirs, GuidePicture.Amber, GuidePicture.Green, GuidePicture.Sand, GuidePicture.White };
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 4 - (row == 0 ? 1 : 0); column++)
                {
                    double x = (row == 0 ? 158 : 118) + column * 80, y = 42 + row * 38;
                    p.Area($"M {x},{y} L {x + 72},{y} L {x + 72},{y + 28} L {x},{y + 28} Z", GuidePicture.Box, GuidePicture.Edge, 1);
                    p.Area($"M {x + 28},{y} L {x + 44},{y} L {x + 44},{y + 28} L {x + 28},{y + 28} Z", colours[(row * 3 + column) % colours.Length]);
                }
            return p;
        }

        // --- 3 Ships at sea ----------------------------------------------------------------------------------

        private const string CoastNorth = "M 0,0 L 240,0 C 210,44 120,60 0,48 Z", CoastSouth = "M 300,190 C 330,130 430,120 520,136 L 520,190 Z";

        private GuidePage ShipsAtSea() => Cards("Ships at sea", "Moving your task forces, and keeping them fed.",
            Card("Set a course", GuidePicture.Chart(CoastNorth, CoastSouth)
                    .Line("M 66,132 L 210,110 L 390,76", GuidePicture.Ours, 2, "6,5").Mark(66, 132, GuidePicture.Ours).Dot(210, 110, GuidePicture.White, 4).Dot(390, 76, GuidePicture.White, 4),
                "Select a group and right-click the sea. Shift + right-click adds a waypoint. Right-click one of your ports to bring it home, or the group itself for its orders.", "Moving a group"),
            Card("Missions", GuidePicture.Chart(CoastSouth)
                    .Area("M 110,34 L 340,34 L 340,134 L 110,134 Z", GuidePicture.OursTint, GuidePicture.Ours, 1.5).Line("M 136,58 L 314,58 L 314,110 L 136,110 Z", GuidePicture.White, 1.2, "5,5").Mark(314, 84, GuidePicture.Ours),
                "MISSION in the bottom bar: patrol or hunt in a box or a shape you draw, escort, cover or strike, or split the task force.", "The MISSION panel"),
            Card("Rules of engagement", GuidePicture.Key(("Engage all", "fight what comes", GuidePicture.Green, null), ("Avoid contact", "break away by itself", GuidePicture.Theirs, "3,8")),
                "Each group has its rules. Set Avoid contact on a damaged group sailing home, so a chance meeting doesn't become a battle.", "Rules of engagement"),
            Card("Merge and split", MergePicture(),
                "Right-click another of your groups for Merge with, Follow, Rendezvous, Escort or Replenish. When two groups merge, you sort their ships on a panel.", "Merging and splitting"),
            Card("Fuel at sea", GuidePicture.Unit("usn_aoe_sacramento"),
                "Replenishment ships load in port and refill a group at sea: right-click the group, Replenish. A ship out of fuel slows its whole group to 5 kn.", "Replenishment ships"),
            Card("Ports and refits", GuidePicture.Flow($"Berth|{Num(Core.Sim.Logistics.BerthHours)} hours", $"Refuel|{Num(Core.Sim.Logistics.RefuelHours)} h from empty", "Repair|days, by damage"),
                $"A group in port refuels and rearms from the base's stocks. A naval base repairs {Num(100 * Core.Sim.Logistics.RepairPerDayNavalBase)} % of full damage a day, "
                + $"a minor port {Num(100 * Core.Sim.Logistics.RepairPerDayPort)} %. At a fleet base, the base's Refits tab gives a ship in port other weapons.", "Ship refits"));

        private static GuidePicture MergePicture() => GuidePicture.Chart()
            .Line("M 86,60 L 240,96 M 86,132 L 240,96", GuidePicture.Ours, 2, "6,5").Line("M 280,96 L 440,44 M 280,96 L 440,148", GuidePicture.Amber, 2, "6,5")
            .Mark(70, 56, GuidePicture.Ours).Mark(70, 136, GuidePicture.Ours).Mark(260, 96, GuidePicture.White).Mark(456, 40, GuidePicture.Amber).Mark(456, 150, GuidePicture.Amber)
            .Say("merge", 130, 34, GuidePicture.Ink).Say("split", 340, 34, GuidePicture.Ink);

        // --- 4 Aircraft --------------------------------------------------------------------------------------

        private GuidePage AircraftPage() => Cards("Aircraft", "Squadrons fly from airfields and carriers. AIR OPS is where every flight starts.",
            Card("AIR OPS", GuidePicture.Unit("usn_f-14a"),
                // ((1.0.4) Shortened to the cards' 260 characters (TheGuideStaysShort): 325 with the Mission sentence.)
                "Open AIR OPS on an airfield or a carrier's group: pick the type, how many and the loadout, then READY or LAUNCH. Mission on a flight still on the ground "
                + "orders it now: it takes off once armed. Aircraft past a field's Based limit sit out a battle you play.", "Aircraft"),
            Card("Alert lines", GuidePicture.Chart(CoastNorth).Ring(200, 60, 44, GuidePicture.Ours, 1.5, "5,5", GuidePicture.OursTint).Mark(200, 60, GuidePicture.Ours).Say("always armed", 256, 56),
                $"ALERT keeps a number of aircraft armed at all times. With Auto intercept on, they launch by themselves at a raid seen heading for their field, a base of yours within "
                + $"{Num(Core.Sim.AlertLines.NeighbourNm)} nm of it, or your groups at sea.", "Alert lines"),
            Card("Relieved patrols", ReliefPicture(),
                "Keep relieved holds a patrol on station: the field sends an exact copy in time, and the flight on station goes home at bingo fuel.", "Relieved patrols"),
            Card("Carrier air", GuidePicture.Unit("usn_cvn_nimitz"),
                // ((1.0.3, B6) Helicopters come back aboard, the 1.0.1 rule.)
                "Her deck launches so many an hour, armed from her magazine. Aircraft lost stay lost until you fly others aboard from a field; her helicopters come back aboard.", "Carrier air wings"),
            Card("Striking a base", StrikePicture(),
                $"Arm a strike loadout and give the flight Strike a base. A hit puts the runway out for up to {Num(Core.Sim.BaseStrikes.RunwayMaxHours)} hours. "
                + "SAM sites fire as their systems do: radar channels, rounds, reach and the height you come in at. Fighters met on the way make a battle.", "Striking a base"),
            Card("Moving aircraft", GuidePicture.Flow("Field|ready aircraft", $"Stop|{Num(Core.Sim.Rebases.StopHours)} h, refuel", "New home|field or carrier"),
                "REBASE in AIR OPS flies aircraft unarmed to another field or a carrier, stopping for fuel. Land at… in a flight's panel (DETAILS) sends it to any field or carrier in reach.", "Moving aircraft"));

        private static GuidePicture ReliefPicture() => GuidePicture.Chart(CoastSouth)
            .Ring(150, 74, 44, GuidePicture.White, 1.5, "5,5").Mark(150, 30, GuidePicture.Ours).Line("M 190,88 L 360,130", GuidePicture.Amber, 2, "6,5").Line("M 360,146 L 176,110", GuidePicture.Ours, 2, "6,5")
            .Mark(380, 140, GuidePicture.Ours).Say("bingo: home", 262, 76, GuidePicture.Amber).Say("relief on its way", 196, 138, GuidePicture.Ours);

        private static GuidePicture StrikePicture() => GuidePicture.Chart("M 300,0 L 520,0 L 520,190 L 360,190 C 330,130 340,70 300,0 Z")
            .Line("M 60,150 L 410,70", GuidePicture.Orange, 2, "6,5").Mark(60, 150, GuidePicture.Ours).Ring(420, 68, 34, GuidePicture.Theirs, 1.5, "4,4", GuidePicture.TheirsTint).Dot(420, 68, GuidePicture.Theirs, 6).Say("SAM reach", 386, 110, GuidePicture.Ink);

        // --- 5 Battles ---------------------------------------------------------------------------------------

        private GuidePage BattlesPage() => Cards("Battles", "From the first radar contact to the report. What you lose is lost for good.",
            Card("A contact", ContactPicture(),
                $"Within range the clock stops and the contact screen opens: about {Num(Core.State.ContactRanges.OpenSea.ContactNm)} nm at sea, {Num(Core.State.ContactRanges.Coastal.ContactNm)} near a coast. "
                + $"Near enemy bases, straits and lanes a submarine lying in wait may strike a task force from {Num(Core.AI.HiddenSubs.MinStartNm)}-{Num(Core.AI.HiddenSubs.MaxStartNm)} nm, unseen.", "A contact"),
            Card("Your three choices", GuidePicture.Choices("Play it|in Sea Power", "Avoid|by chance", "Auto-resolve|without playing"),
                "A contact opens on its Briefing; DEPLOY › leads to the Deploy tab: place each group, then PLAY BATTLE or Auto-resolve. Avoid shows its chance. "
                + "A surprise submarine can't be avoided, and a SEAL insertion is never auto-resolved.", "The contact screen"),
            Card("Auto-resolve", AutoResolvePicture(),
                "Auto-resolve shows the odds first: best, typical and worst. RESOLVE fights it in half-hour steps from long range to close: detection first, then real launchers and fire rates.", "Auto-resolve"),
            Card("What carries over", GuidePicture.Unit("usn_dd_spruance"),
                "Each ship fights with its real fuel, weapons and damage, and each aircraft with the fuel it has. Damaged ships sail slower until repaired in port.", "In the battle"),
            Card("Leaving a battle", LeavingPicture(),
                "Leave by the pause menu. With no enemy close you leave as you are; otherwise only the enemy within 40 nm of yours, or already attacking them, fights on, auto-resolved.", "Leaving a battle"),
            Card("The report", ReportPicture(),
                "Losses, value, points and renown (in Career, promotion points). Under the fog it lists only what your side saw. The loser falls back 20 to 30 nm, a routed group then sails to port, and the two sides make no new contact for a few hours.", "The battle report"));

        private static GuidePicture ContactPicture() => GuidePicture.Chart()
            .Ring(170, 96, 80, GuidePicture.Ours, 1.5, "5,5", GuidePicture.OursTint).Mark(170, 96, GuidePicture.Ours).Mark(330, 76, GuidePicture.Theirs).Line("M 186,94 L 314,78", GuidePicture.Amber, 1.5)
            .Say($"{Num(Core.State.ContactRanges.OpenSea.ContactNm)} nm", 256, 40, GuidePicture.Ink).Say("the clock stops", 296, 104, GuidePicture.Amber);

        private static GuidePicture AutoResolvePicture()
        {
            GuidePicture p = GuidePicture.Plain();
            var bands = new[] { (100, 460.0), (40, 370.0), (25, 280.0), (12, 190.0), (3, 100.0) };
            foreach ((int nm, double x) in bands)
            {
                p.Line($"M {x},48 L {x},134", GuidePicture.Edge, 1.5);
                p.Say($"{nm} nm", x - 40, 140, GuidePicture.Soft, 12, 80, TextAlignment.Center);
            }
            return p.Line("M 460,92 L 110,92 M 124,84 L 110,92 L 124,100", GuidePicture.Sand, 2).Say("half an hour a step", 180, 58, GuidePicture.Ink);
        }

        private static GuidePicture LeavingPicture() => GuidePicture.Chart()
            .Ring(240, 96, 80, GuidePicture.Amber, 1.5, "5,5", GuidePicture.AmberTint).Ring(240, 96, 30, GuidePicture.Theirs, 1.5, "4,4", GuidePicture.TheirsTint).Mark(240, 96, GuidePicture.Ours)
            .Say("110 nm, first half hour", 330, 40, GuidePicture.Amber).Say("40 nm after it", 330, 62, GuidePicture.Theirs);

        private static GuidePicture ReportPicture()
        {
            GuidePicture p = GuidePicture.Plain();
            p.Area("M 40,70 L 330,70 L 330,96 L 40,96 Z", GuidePicture.Ours).Area("M 330,70 L 480,70 L 480,96 L 330,96 Z", GuidePicture.Orange);
            return p.Say("ours", 40, 44, GuidePicture.Ours, 14).Say("theirs", 400, 44, GuidePicture.Orange, 14, 80, TextAlignment.Right).Say("value destroyed", 40, 112, GuidePicture.Soft, 13, 440, TextAlignment.Center);
        }

        // --- 6 The land war ----------------------------------------------------------------------------------

        private GuidePage LandWarPage() => Cards("The land war", "Armies fight by themselves across the whole map. You shape it from the sea and the air.",
            Card("Fronts", FrontPicture(),
                $"Land is cut into cells of about {Num(Core.Sim.FrontMap.CellKm)} km; a front stands where two sides' cells touch and moves every hour (the Fronts window). Hills, mountains and cities "
                + $"help the defender. Out of supply a division is worth {Num(100 * Core.Sim.LandBattle.SupplyFloor)} %; a pocket wears down in about {Num(Core.Sim.LandBattle.CutOffHours / 24)} days.", "The land war"),
            Card("Air support", AirSupportPicture(),
                "When an Air support order runs on a front, FRONT SUPPORT in AIR OPS puts a squadron with a strike loadout on it. It flies there each day by itself: "
                + $"{Num(Core.Sim.FrontEffects.AirFull)} aircraft take {Num(100 * Core.Sim.FrontEffects.AirMost)} % off the enemy's attack and defence.", "Supporting a front"),
            Card("Rail", RailPicture(),
                "Rail feeds the armies from the ports. Strike a rail target by air, or Strike rail from the sea: a heavy enough hit cuts the line for one to two days.", "Rail and land supply"),
            Card("Your landings", BeachPicture(),
                $"Landing ships carry battalions. Right-click an enemy port: Invade it, and within {Num(Core.Sim.Invasions.InvadeNm)} nm a battle ashore decides it. Or Land on this beach: "
                + $"within {Num(Core.Sim.Invasions.BeachNm)} nm, then {Num(Core.Sim.Invasions.BeachUnloadHours)} h unloading. Each {Num(Core.Sim.Invasions.PortBattalions)} battalions ashore make a division.", "Taking a port"),
            Card("Enemy landings", EnemyLandingPicture(),
                "The enemy lands on your ports and beaches too, often after a feint elsewhere. "
                + $"Landing imminent comes {Num(Core.Intel.IntelReports.ImminentHours)} h before any landing it plans in the war; its opening landings may come unwarned. "
                + "Meet it at sea, or hold out: a port stands while one defender does.", "Enemy landings"),
            Card("When a port falls by land", GuidePicture.Flow($"{Num(Core.Sim.FrontOutcomes.WarningHours)} h warning", "Cell taken", "Ships lost"),
                $"An army reaching a port gives {Num(Core.Sim.FrontOutcomes.WarningHours)} hours' warning. Get your ships out in time: those still in port are lost, and aircraft fly out or are lost too.", "When a port falls"));

        private static GuidePicture FrontPicture()
        {
            GuidePicture p = GuidePicture.Chart();
            p.Area("M 0,0 L 280,0 C 250,50 300,90 240,130 C 220,150 250,170 230,190 L 0,190 Z", GuidePicture.OursTint);
            p.Area("M 280,0 L 520,0 L 520,190 L 230,190 C 250,170 220,150 240,130 C 300,90 250,50 280,0 Z", GuidePicture.TheirsTint);
            p.Line("M 280,2 C 250,50 300,90 240,130 C 220,150 250,170 231,187", GuidePicture.White, 2.5);
            return p.Mark(170, 66, GuidePicture.Ours).Mark(150, 136, GuidePicture.Ours).Mark(350, 56, GuidePicture.Theirs).Mark(340, 130, GuidePicture.Theirs);
        }

        // A squadron from a field behind our line over the front's fought stretch.
        private static GuidePicture AirSupportPicture() => FrontPicture()
            .Line("M 66,34 L 252,102", GuidePicture.Orange, 2, "6,5").Dot(60, 30, GuidePicture.White, 5).Ring(262, 108, 22, GuidePicture.Amber, 1.5, "4,4", GuidePicture.AmberTint)
            .Say("over the front", 300, 160, GuidePicture.Amber);

        // An enemy landing force making for a port of ours, warned of.
        private static GuidePicture EnemyLandingPicture() => GuidePicture.Chart("M 0,0 L 200,0 C 230,60 196,130 240,190 L 0,190 Z")
            .Line("M 430,70 L 236,98 M 248,90 L 236,98 L 249,105", GuidePicture.Theirs, 2, "6,5").Mark(446, 66, GuidePicture.Theirs).Dot(214, 98, GuidePicture.Ours, 7)
            .Say("landing warning", 300, 120, GuidePicture.Amber);

        private static GuidePicture RailPicture()
        {
            GuidePicture p = new GuidePicture().WithBack(GuidePicture.Land);
            p.Area("M 0,0 L 520,0 L 520,36 Q 300,20 0,56 Z", GuidePicture.Sea);
            p.Line("M 40,140 L 180,96 L 320,120 L 480,70", GuidePicture.Rail, 2.5);
            foreach ((double x, double y) in new[] { (110.0, 118.0), (250.0, 108.0), (400.0, 95.0) })
                p.Line($"M {x - 6},{y - 6} L {x + 6},{y + 6}", GuidePicture.Rail, 1.5);
            return p.Dot(180, 96, GuidePicture.White).Dot(320, 120, GuidePicture.Theirs).Say("cut by a strike", 334, 130, GuidePicture.Ink);
        }

        private static GuidePicture BeachPicture()
        {
            GuidePicture p = GuidePicture.Chart("M 300,0 L 520,0 L 520,190 L 240,190 C 280,140 270,60 300,0 Z");
            p.Ring(278, 96, 56, GuidePicture.Amber, 1.5, "5,5", GuidePicture.AmberTint);
            return p.Line("M 80,120 L 240,100 M 228,94 L 242,100 L 230,108", GuidePicture.Ours, 2).Mark(66, 122, GuidePicture.Ours).Dot(286, 96, GuidePicture.Theirs, 5).Say($"{Num(Core.Sim.Invasions.BeachNm)} nm", 190, 40, GuidePicture.Amber);
        }

        // --- 7 Supply ----------------------------------------------------------------------------------------

        private GuidePage SupplyPage() => Cards("Supply", "Ships and aircraft fight with what the bases hold, and the bases live on the sea lanes.",
            Card("How stocks reach a base", GuidePicture.Flow("Depot|makes stocks", "Sea lane|carries them", "Base|arms your ships"),
                "Depots make fuel and weapons every day. The lanes carry them to your bases, and your ships and aircraft draw on the base they use.", "Depots"),
            Card("Sea lanes", LanePicture(),
                "Hover a lane for its quality and what is hurting it. Forces within 50 nm of the line count: that is the shaded band.", "Sea lanes"),
            Card("Reading a lane", GuidePicture.Key(("Secure", "70 % and over", GuidePicture.Ours, "3,6"), ("Contested", "30 to 70 %", GuidePicture.Amber, "3,12"), ("Interdicted", "under 30 %", GuidePicture.Orange, "3,20")),
                "A lane is as good as its weakest stretch. What it delivers is scaled by its quality, and a lane under 30 % costs your side war will each day.", "Lane quality"),
            Card("Protect the lanes", GuidePicture.Unit("usn_dd_spruance"),
                "Raiders in a lane's corridor attack it every 6 hours. Set escorts in Logistics, send warships to Cover it, and hunt what is sinking your shipping.", "Escorts on lanes"),
            Card("Merchant tonnage", TonnagePicture(),
                "Your merchants are a pool shared by every lane. Ships sunk shrink it and it regrows slowly. When the lanes ask more than it can carry, deliveries carry less. Buy tonnage in Logistics.", "Merchant tonnage"),
            Card("Airlifts", GuidePicture.Plain().Say("Airlift", 0, 62, GuidePicture.Ink, 22, 520, TextAlignment.Center).Say("depot's transports fly stocks to a base", 0, 98, GuidePicture.Soft, 14, 520, TextAlignment.Center),
                "Transports at a depot's airfield can fly urgent stocks to a base in reach. You order every airlift yourself, one at a time per base.", "Airlifts"));

        private static GuidePicture LanePicture()
        {
            GuidePicture p = GuidePicture.Chart("M 0,130 Q 120,90 200,150 L 200,190 L 0,190 Z", "M 380,0 Q 430,50 520,40 L 520,0 Z");
            p.Area("M 20,108 C 150,50 300,100 500,30 L 500,102 C 300,170 150,120 20,178 Z", GuidePicture.OursTint, GuidePicture.Ours, 1);
            p.Line("M 20,143 C 150,85 300,135 500,66", GuidePicture.Ours, 2.5, "3,7").Line("M 300,62 L 300,110", GuidePicture.Ink, 1);
            return p.Say("50 nm", 307, 78, GuidePicture.Ink, 12);
        }

        private static GuidePicture TonnagePicture()
        {
            GuidePicture p = GuidePicture.Plain();
            p.Area("M 40,84 L 480,84 L 480,108 L 40,108 Z", GuidePicture.Box, GuidePicture.Edge, 1).Area("M 40,84 L 330,84 L 330,108 L 40,108 Z", GuidePicture.Green);
            p.Line("M 400,76 L 400,116", GuidePicture.Amber, 2);
            return p.Say("what the lanes ask of the pool", 40, 56, GuidePicture.Ink).Say("strained at 80 %", 340, 124, GuidePicture.Amber, 12, 120, TextAlignment.Center);
        }

        // --- 8 Intelligence ----------------------------------------------------------------------------------

        private GuidePage IntelligencePage() => Cards("Intelligence", "You see only what your sensors and sources find. The enemy plans knowing where your groups at sea are; its units in a battle still have to find you.",
            Card("What you see", FogPicture(),
                $"Lost, a contact stays where last seen, fading; after {Num(Core.Intel.ContactAge.UnconfirmedHours)} h it is unconfirmed. You see by real radars and sonars: "
                + $"a radar holds a firm track within {Num(100 * Core.Intel.SensorSuite.FirmShare)} % of its reach, beyond it only a datum, an area where something was.", "The fog of war"),
            Card("The enemy", GuidePicture.Flow("Every day|a share", "About weekly|a peak", "Beaten|a quiet spell"),
                $"It sends against you a share of what you have at sea, region by region: on Normal {Num(100 * NormalPace.Low)} to {Num(100 * NormalPace.High)} %, more on Hard. "
                + $"About every {Num(NormalPace.PeakEveryDays)} days it peaks where your strongest force is, or raids its port twice if none is at sea. Beat it and that region is quiet for {Num(NormalPace.BackHours)} h.", "The enemy"),
            Card("Reports", ReportAreaPicture(),
                $"Agents, SOSUS and signals send graded reports: the lowest grade is wrong {Num(100 * Core.Intel.IntelReports.WrongByBand[Core.Intel.IntelReports.WrongByBand.Length - 1])} % of the time. "
                + "A circle on the map is where the enemy is believed to be. A WARNING report tells of a push or a landing to come, and can be wrong too.", "Reports"),
            Card("Satellites", SatellitePicture(),
                "Satellites pass about twice a day. Cameras need daylight and clear skies, radar satellites don't, and ELINT ones hear only groups that radiate.", "Satellites"),
            Card("ESM and EMCON", EmconPicture(),
                $"Your ESM hears a radar at {Num(Core.Intel.EsmSuite.HearFactor)} times its reach. EMCON in MISSION: Off silences a group's radars on the map, so it sees less far; "
                + "it does not hide it from the enemy. Battles choose their own emissions.", "ESM and EMCON"),
            Card("The Intelligence window", GuidePicture.Plain().Say("Intelligence", 0, 58, GuidePicture.Ink, 22, 520, TextAlignment.Center).Say("CONTACTS · REPORTS · SATELLITES · ORDER OF BATTLE", 0, 96, GuidePicture.Soft, 14, 520, TextAlignment.Center),
                "Everything you know of the enemy in four tabs, with Show on each line; ORDER OF BATTLE keeps a dossier on each enemy admiral you meet. The map tools' INTEL row draws the same on the map.", "The Intelligence window"));

        // (The figures of "The enemy" card: the Normal difficulty's pace, as the start screen's default.)
        private static Core.AI.Rhythm.Pace NormalPace => Core.AI.Rhythm.Of(Core.State.Difficulty.Normal);

        private static GuidePicture FogPicture() => GuidePicture.Chart()
            .Mark(110, 96, GuidePicture.Theirs).Say("in sight", 76, 120, GuidePicture.Ink)
            .Ring(260, 96, 12, GuidePicture.Theirs, 1.5, "3,3").Say("lost", 246, 120, GuidePicture.Amber)
            .Ring(410, 96, 12, GuidePicture.Soft, 1, "2,6").Say("forgotten", 376, 120, GuidePicture.Soft);

        private static GuidePicture ReportAreaPicture() => GuidePicture.Chart(CoastNorth)
            .Ring(300, 110, 56, GuidePicture.Theirs, 1.5, "5,5", GuidePicture.TheirsTint).Line("M 300,110 L 390,82 M 378,80 L 390,82 L 382,92", GuidePicture.Theirs, 2).Say("believed here", 248, 172, GuidePicture.Ink);

        private static GuidePicture SatellitePicture()
        {
            GuidePicture p = GuidePicture.Chart(CoastSouth);
            p.Area("M 150,0 L 300,0 L 410,190 L 260,190 Z", GuidePicture.AmberTint);
            return p.Line("M 226,2 L 334,187", GuidePicture.Amber, 1.5, "6,6").Say("swath", 318, 58, GuidePicture.Amber);
        }

        private static GuidePicture EmconPicture() => GuidePicture.Chart()
            .Ring(150, 96, 40, GuidePicture.Ours, 1.5, null, GuidePicture.OursTint).Ring(150, 96, 84, GuidePicture.Amber, 1.5, "5,5").Mark(150, 96, GuidePicture.Ours).Mark(330, 96, GuidePicture.Theirs)
            .Say("heard far beyond its reach", 258, 124, GuidePicture.Amber);

        // --- 9 Winning the war -------------------------------------------------------------------------------

        private GuidePage WinningPage() => Cards("Winning the war", "Wars end when a nation stops wanting to fight. Take its bases, sink its ships, starve its lanes.",
            Card("War will", WillPicture(),
                $"Each side has a war will from 0 to {Num(WillTop)}: the rope at the top of the screen, ours blue, theirs red. Bases lost, ships sunk, starved lanes and the days of war all wear it down.", "War will"),
            Card("What hurts most", GuidePicture.Key(("Carrier sunk", $"{Num(_campaign.warWill.carrier)} war will", GuidePicture.Theirs, null), ("Key base lost", $"{Num(_campaign.warWill.keyBase)} war will", GuidePicture.Orange, null),
                    ("A front lost", $"{Num(Core.Sim.FrontOutcomes.BlowLeast)} to {Num(Core.Sim.FrontOutcomes.BlowMost)} war will", GuidePicture.Amber, null)),
                "Key bases and cities, carriers and whole fronts move it most. Retaking your own gives some back.", "War will"),
            Card("Peace talks", TalksPicture(),
                $"Under {Num(WillPressure)} a side feels the pressure. Under {Num(WillTalks)} it talks: with a lead of {Num(_campaign.warWill.termsLead)} you can dictate terms, otherwise an armistice. Use OFFER TERMS on the top bar.", "Peace talks"),
            // ((1.0.1 package 5: the conquest ending removed, as it is out of the player's hands) No conquest ending.)
            Card("How it can end", GuidePicture.Choices("Decisive|collapse, land war", "Marginal|terms", "Draw|armistice"),
                "War will at 0 or the land war's end is decisive; terms are marginal. After the end you may play on, the meters frozen.", "How the war ends"),
            Card("Following the war", GuidePicture.Plain().Say("Victory", 0, 58, GuidePicture.Ink, 22, 520, TextAlignment.Center).Say("Objectives · Losses · Kills · Honours · Battles", 0, 96, GuidePicture.Soft, 14, 520, TextAlignment.Center),
                "The Victory window keeps the score: war will, what you lost, what you sank, and who sank it.", "The Victory window"),
            Card("Fast-forward", GuidePicture.Flow("Run on", "Needs you", "Report"),
                "FAST-FORWARD on the top bar lets the days pass until a date, an operation or something that needs you. Space or Esc stops it, and the report tells what happened.", "Fast-forward"));

        // (The marks where the campaign's warWill has them: the tutorial's pressure and talks come far lower. (1.0.1) The loaded campaign's own top and marks: WillTop.)
        private GuidePicture WillPicture()
        {
            double top = WillTop, pressure = WillPressure, talks = WillTalks;
            double X(double will) => 30 + 460 * System.Math.Max(0, System.Math.Min(1, will / top));
            GuidePicture p = GuidePicture.Plain();
            p.Area("M 30,84 L 490,84 L 490,108 L 30,108 Z", GuidePicture.Box, GuidePicture.Edge, 1).Area("M 30,84 L 290,84 L 290,108 L 30,108 Z", GuidePicture.Ours);
            p.Line($"M {X(pressure):0},74 L {X(pressure):0},118 M {X(talks):0},74 L {X(talks):0},118", GuidePicture.Amber, 2);
            return p.Say($"talks at {Num(talks)}", 8, 124, GuidePicture.Amber, 12, 100, TextAlignment.Left).Say($"pressure at {Num(pressure)}", System.Math.Max(X(pressure) - 20, 116), 124, GuidePicture.Amber, 12, 160, TextAlignment.Left)
                .Say("0", 22, 56, GuidePicture.Soft).Say($"{Num(top)}", 468, 56, GuidePicture.Soft);
        }

        private GuidePicture TalksPicture()
        {
            GuidePicture p = GuidePicture.Plain();
            p.Area("M 30,50 L 490,50 L 490,76 L 30,76 Z", GuidePicture.Box, GuidePicture.Edge, 1).Area("M 30,50 L 180,50 L 180,76 L 30,76 Z", GuidePicture.Ours);
            p.Area("M 30,108 L 490,108 L 490,134 L 30,134 Z", GuidePicture.Box, GuidePicture.Edge, 1).Area("M 30,108 L 120,108 L 120,134 L 30,134 Z", GuidePicture.Theirs);
            return p.Line("M 120,92 L 180,92", GuidePicture.Amber, 2).Say($"a lead of {Num(_campaign.warWill.termsLead)} or more: terms", 196, 83, GuidePicture.Amber);
        }
    }
}

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.UI.Strategy
{
    // (The new Guide) The Encyclopedia's table of entries: each an entry's subject and title, what to read next, and the sections of text that make
    // it (GuideViewModel.cs and below); a section after the first keeps its title as a heading. (Rewritten from nine rules
    // sheets: every entry from the rules as the code has them, the long ones cut, one rule said once with See also. To be gone over again when
    // a rule changes.) (Gone over for 1.0 against the code as it stands: the enemy as one opponent with
    // its share, peaks, landings, beachheads, distractions and warnings, the difficulty, the surprise submarine, Stay out and Break off on the
    // contact screen, the land plates, the eleven land sites and the front targets; figures read from their constants.)
    public sealed partial class GuideViewModel
    {
        private const string BasicsSubject = "Basics", CommandSubject = "Command", ShipsSubject = "Ships", AirSubject = "Air", BattleSubject = "Battle", LandSubject = "Land",
            SupplySubject = "Supply", IntelSubject = "Intel", WarSubject = "War";

        private List<GuideEntry> Entries()
        {
            Dictionary<string, GuideSection> sections = new[]
                {
                    Basics(_readSitrep), ClockSections(), CommandSections(), ShipSections(), AirSections(), BattleSections(), LandSections(), SupplySections(),
                    IntelSections(), WarSections(),
                }
                .SelectMany(list => list).ToDictionary(section => section.Title);

            GuideEntry Make(string subject, string title, string[] see, params string[] parts)
            {
                var entry = new GuideEntry { Subject = subject, Title = title, SeeAlsoTitles = see };
                foreach (GuideSection part in parts.Select(p => sections[p]).Where(p => p.Blocks.Count > 0))
                {
                    if (entry.Blocks.Count > 0)
                        entry.Blocks.Add(new GuideBlock { Kind = GuideBlock.Kinds.Sub, Text = part.Title });
                    entry.Blocks.AddRange(part.Blocks);
                }
                return entry;
            }

            // An entry of one section of the same title.
            GuideEntry One(string subject, string title, params string[] see) => Make(subject, title, see, title);

            return new List<GuideEntry>
            {
                One(BasicsSubject, "This war", "The clock", "War will", "How the war ends"),
                One(BasicsSubject, "The clock", "Fast-forward", "Options and saves", "Keys and mouse"),
                One(BasicsSubject, "Fast-forward", "The clock", "Commanders"),
                One(BasicsSubject, "The left strip", "The top bar", "The bottom bar"),
                One(BasicsSubject, "The top bar", "The left strip", "Fast-forward"),
                One(BasicsSubject, "The bottom bar", "The left strip", "The MISSION panel", "The flight panel"),
                One(BasicsSubject, "On the map", "Keys and mouse", "The fog of war", "Land unit plates"),
                One(BasicsSubject, "Keys and mouse", "Right-click orders", "Options and saves"),
                One(BasicsSubject, "Weather", "Satellites", "Movement and fuel"),
                One(BasicsSubject, "Words used here", "Glossary"),
                One(BasicsSubject, "Glossary", "Words used here"),
                One(BasicsSubject, "Options and saves", "Keys and mouse", "The clock"),
                One(BasicsSubject, "Limitations", "The enemy", "Airfields in a battle", "Allied forces in battle"),
                One(BasicsSubject, "The tutorial", "The top bar", "Difficulty"),

                One(CommandSubject, "Theatre Commander and Career", "Career orders", "Career requests", "Promotion and relief"),
                One(CommandSubject, "Your commander", "Theatre Commander and Career", "Crews", "New ships and aircraft"),
                One(CommandSubject, "Commanders", "Handing to a commander", "Other commands' operations"),
                One(CommandSubject, "Orders from above", "Operations", "Career orders", "SEAL insertion"),
                One(CommandSubject, "Operations", "Orders from above", "Planning an operation", "Handing to a commander"),
                One(CommandSubject, "The war plan", "Operations", "War will"),
                One(CommandSubject, "Planning an operation", "Operations", "Handing to a commander", "SEAL insertion"),
                One(CommandSubject, "Handing to a commander", "Planning an operation", "Commanders"),
                One(CommandSubject, "Other commands' operations", "Commanders", "Career orders"),
                One(CommandSubject, "Career orders", "Theatre Commander and Career", "Promotion and relief"),
                One(CommandSubject, "Career requests", "Theatre Commander and Career", "New ships and aircraft"),
                One(CommandSubject, "Promotion and relief", "Theatre Commander and Career", "Medals and service record"),
                One(CommandSubject, "Ranks and renown", "New ships and aircraft", "Scoring"),
                One(CommandSubject, "Medals and service record", "Promotion and relief"),
                One(CommandSubject, "Rescues and the cable tap", "Orders from above", "SEAL insertion", "Landing warnings"),
                One(CommandSubject, "SEAL insertion", "Orders from above", "Land strikes", "The contact screen"),
                One(CommandSubject, "Points", "Scoring", "New ships and aircraft"),
                One(CommandSubject, "New ships and aircraft", "Points", "Ranks and renown", "Carrier air wings"),
                One(CommandSubject, "Scoring", "Points", "The battle report"),

                One(ShipsSubject, "Moving a group", "The MISSION panel", "Movement and fuel"),
                One(ShipsSubject, "Right-click orders", "Merging and splitting", "Replenishment ships"),
                One(ShipsSubject, "The MISSION panel", "Rules of engagement", "ESM and EMCON"),
                One(ShipsSubject, "Rules of engagement", "The MISSION panel", "Avoid"),
                One(ShipsSubject, "Merging and splitting", "Right-click orders"),
                One(ShipsSubject, "Replenishment ships", "Movement and fuel", "Depots"),
                One(ShipsSubject, "Ship refits", "New ships and aircraft", "What a base holds", "Ranks and renown"),
                One(ShipsSubject, "Movement and fuel", "Moving a group", "Replenishment ships", "Weather"),

                One(AirSubject, "Aircraft", "The flight panel", "Moving aircraft", "Alert lines", "Supporting a front"),
                One(AirSubject, "The flight panel", "Aircraft", "Flights home"),
                One(AirSubject, "Moving aircraft", "Carrier air wings", "The flight panel"),
                One(AirSubject, "Alert lines", "Raids on your bases", "Relieved patrols"),
                One(AirSubject, "Relieved patrols", "Alert lines", "Tankers"),
                One(AirSubject, "Carrier air wings", "Moving aircraft", "Striking a base"),
                One(AirSubject, "Striking a base", "Raids on your bases", "Land units"),
                One(AirSubject, "Raids on your bases", "Alert lines", "Striking a base"),
                One(AirSubject, "Tankers", "Flights home", "Relieved patrols"),
                One(AirSubject, "Flights home", "Tankers", "Leaving a battle"),

                One(BattleSubject, "A contact", "Who joins a battle", "The contact screen", "The surprise submarine"),
                One(BattleSubject, "Who joins a battle", "A contact", "The contact screen", "Allied forces in battle", "The surprise submarine"),
                One(BattleSubject, "The contact screen", "Avoid", "Auto-resolve", "Who joins a battle"),
                One(BattleSubject, "Avoid", "The contact screen", "Rules of engagement"),
                One(BattleSubject, "The surprise submarine", "A contact", "Who joins a battle", "Difficulty"),
                One(BattleSubject, "Auto-resolve", "The contact screen", "The battle report"),
                One(BattleSubject, "In the battle", "Crews", "Leaving a battle"),
                One(BattleSubject, "Airfields in a battle", "In the battle", "Striking a base"),
                One(BattleSubject, "Enemy forces in a battle", "The enemy commander", "In the battle"),
                One(BattleSubject, "The enemy commander", "Enemy forces in a battle", "Crews"),
                One(BattleSubject, "Allied forces in battle", "Who joins a battle", "The enemy commander", "Medals and service record"),
                One(BattleSubject, "Crews", "In the battle", "The enemy commander"),
                One(BattleSubject, "Leaving a battle", "In the battle", "After a battle"),
                One(BattleSubject, "The battle report", "After a battle", "Scoring"),
                One(BattleSubject, "After a battle", "The battle report", "Flights home"),
                One(BattleSubject, "Bases fight", "Land units", "Taking a port", "Enemy landings"),
                One(BattleSubject, "Land units", "Bases fight", "Striking a base"),

                One(LandSubject, "The land war", "The Fronts window", "Corps and divisions", "How the armies fight", "Rail and land supply"),
                One(LandSubject, "The Fronts window", "The land war", "Corps and divisions", "Supporting a front"),
                One(LandSubject, "Corps and divisions", "The land war", "Land unit plates", "Pockets"),
                One(LandSubject, "Land unit plates", "Corps and divisions", "The land war"),
                One(LandSubject, "How the armies fight", "The land war", "Pockets"),
                One(LandSubject, "Pockets", "How the armies fight", "Rail and land supply"),
                One(LandSubject, "Rail and land supply", "The land war", "Named convoys"),
                One(LandSubject, "Taking a port", "Bases fight", "Beach landings", "When a port falls"),
                One(LandSubject, "Beach landings", "Taking a port", "Rail and land supply", "Enemy beachheads"),
                One(LandSubject, "When a port falls", "The land war", "Taking a port"),
                One(LandSubject, "Enemy landings", "Bases fight", "Enemy beachheads", "Feints and distractions", "Landing warnings"),
                One(LandSubject, "Enemy beachheads", "Enemy landings", "Rail and land supply", "When a port falls"),
                One(LandSubject, "Feints and distractions", "Enemy landings", "Landing warnings", "The enemy"),
                One(LandSubject, "Land strikes", "Supporting a front", "Rail and land supply", "Striking a base"),
                One(LandSubject, "Supporting a front", "Land strikes", "Planning an operation", "The land war"),

                One(SupplySubject, "Depots", "Sea lanes", "What a base holds"),
                One(SupplySubject, "What a base holds", "Depots", "Supply priority"),
                One(SupplySubject, "Sea lanes", "Lane quality", "Escorts on lanes", "Merchant tonnage"),
                One(SupplySubject, "Lane quality", "Sea lanes", "Escorts on lanes"),
                One(SupplySubject, "Escorts on lanes", "Lane quality", "Named convoys"),
                One(SupplySubject, "Merchant tonnage", "Sea lanes", "Points"),
                One(SupplySubject, "Supply priority", "The Logistics window", "What a base holds"),
                One(SupplySubject, "The Logistics window", "Sea lanes", "Supply priority", "Airlifts"),
                One(SupplySubject, "Named convoys", "Sea lanes", "Rail and land supply"),
                One(SupplySubject, "Airlifts", "The Logistics window"),

                One(IntelSubject, "The fog of war", "Who sees how far", "Contacts and their age"),
                One(IntelSubject, "Contacts and their age", "The fog of war", "The Intelligence window"),
                One(IntelSubject, "Who sees how far", "The fog of war", "ESM and EMCON", "The enemy"),
                One(IntelSubject, "Reports", "Landing warnings", "Satellites"),
                One(IntelSubject, "Landing warnings", "Reports", "Enemy landings", "Feints and distractions", "Rescues and the cable tap"),
                One(IntelSubject, "Satellites", "Reports", "Weather"),
                One(IntelSubject, "ESM and EMCON", "Who sees how far", "The MISSION panel"),
                One(IntelSubject, "The Intelligence window", "Reports", "Satellites"),

                One(WarSubject, "War will", "Peace talks", "How the war ends", "Lane quality"),
                One(WarSubject, "Peace talks", "War will", "How the war ends"),
                One(WarSubject, "How the war ends", "War will", "The Victory window"),
                One(WarSubject, "The Victory window", "How the war ends", "War will"),
                One(WarSubject, "The enemy", "Difficulty", "Enemy landings", "The surprise submarine", "The enemy commander"),
                One(WarSubject, "Difficulty", "The enemy", "Landing warnings", "Points"),
            };
        }

        // --- Figures kept alive ------------------------------------------------------------------------------

        private static string Num(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        // Show the active campaign's requirements, or the standard ones before a campaign starts.
        private string PromotionSteps() => Core.Sim.Story.Join(Enumerable.Range(0, Core.Sim.Awards.PromotionPoints.Length)
            .Select(rank => Core.Sim.Promotions.Figure(Core.Sim.Promotions.Threshold(_state, rank))));

        private string PromotionWait()
        {
            int Days(int rank) => Core.Sim.Promotions.DaysInRank(_state, rank);
            if (Days(Core.Sim.Awards.PromotionPoints.Length - 1) == 1)
                return "Serve at least 1 day in each rank.";
            return $"Minimum time in rank, starting as {RankName(0)}: "
                 + Core.Sim.Story.Join(Enumerable.Range(1, Core.Sim.Awards.PromotionPoints.Length - 1)
                     .Select(rank => Core.Sim.Promotions.Duration(Days(rank)))) + ".";
        }

        // The days a planned type waits before it can be planned again (Sim/Admiralty.PlanTypeWaitHours): "3".
        private static string PlanWait(Core.State.OperationTemplate type) => Num(Core.Sim.Admiralty.PlanTypeWaitHours(type) / 24);

        // The side that isn't the player's.
        private SideDefinition EnemySide() => _campaign.sides.FirstOrDefault(s => s.id != _player);

        // A rank's name in the player's navy, by its place in campaign.json "ranks" (the red side's differ from the US ones).
        private string RankName(int index)
        {
            List<RankDefinition> ranks = Ranks();
            return ranks.Count == 0 ? "the fleet's rank" : ranks[System.Math.Min(index, ranks.Count - 1)].name;
        }

        // Each rank and the post it holds in Career (Core/Sim/Career.LevelOf).
        private List<GuideBlock> CareerPosts()
        {
            string[] posts = { "A task force, or an air base", "A task group of 2 or 3 task forces", "A sector", "A fleet", "The theatre", "The theatre" };
            var rows = new List<GuideBlock> { TH("Rank in Career", "Your post", "", "") };
            rows.AddRange(Ranks().Take(posts.Length).Select((rank, i) => T(rank.name, posts[i])));
            return rows;
        }

        // The land war's decisive ends (campaign.json "landWar" "ends"), a bullet each; a side with none cannot lose on land.
        private List<GuideBlock> LandEnds()
        {
            List<LandEndDefinition> ends = _campaign.landWar?.ends ?? new List<LandEndDefinition>();
            string Name(string side) => _campaign.sides.FirstOrDefault(s => s.id == side)?.name ?? side;
            var rows = ends.Select(end => B(end.rule == LandEndDefinition.NoLand ? $"Lost on land for {Name(end.loser)} with no land left in {end.name} (small islands don't count)."
                    : end.rule == LandEndDefinition.Capital ? $"Lost on land for {Name(end.loser)} with {end.city} taken and {Num(end.share * 100)} % of {end.country}'s cells."
                    : $"Lost on land for {Name(end.loser)} when every cell and base of {end.name} is the enemy's.")).ToList();
            if (ends.Count > 0)
                rows.AddRange(_campaign.sides.Where(s => ends.All(e => e.loser != s.id)).Select(s => B($"The war can't be lost on land for {s.name}.")));
            return rows;
        }

        // A depot's larger garrison (campaign.json "ground" "garrisonSize", "Depot" or "Depot:<side>"), a row each; none where the campaign has none.
        private List<GuideBlock> DepotGarrisons() =>
            (_campaign.ground?.garrisonSize ?? new Dictionary<string, GarrisonSize>()).Where(g => g.Key.StartsWith("Depot", System.StringComparison.Ordinal))
                .Select(g => T(g.Key == "Depot" ? "A depot" : g.Key.EndsWith(":" + _player, System.StringComparison.Ordinal) ? "A depot of yours" : "An enemy depot",
                               Num(g.Value.airDefence), Num(g.Value.troops))).ToList();

        // A base kind's starting land units (campaign.json "ground" "garrisonSize"), a row; none where the campaign has none.
        private GuideBlock Garrison(string key, string label) =>
            _campaign.ground?.garrisonSize != null && _campaign.ground.garrisonSize.TryGetValue(key, out GarrisonSize g) ? T(label, Num(g.airDefence), Num(g.troops)) : null;

        // A place's most land units and SAM sites (Sim/Invasions.LimitsOf), and a land unit's price and days by its tier (Invasions.PriceOf).
        private static (int Places, int Sams) Limits(BaseKind kind, bool depot) => Core.Sim.Invasions.LimitsOf(kind, depot);

        private static GuideBlock Price(string tier, string label) =>
            T(label, Core.Sim.Invasions.PriceOf(tier).Points.ToString(CultureInfo.InvariantCulture), Num(Core.Sim.Invasions.PriceOf(tier).Days));

        // A land site's row (Sim/LandSites.Words): its type and what a hit does, in the report's words with the place left general.
        private static GuideBlock Site(Core.State.LandTargetKind kind)
        {
            var (type, _, did) = Core.Sim.LandSites.Words(kind, place: kind == Core.State.LandTargetKind.RailJunction ? "the junction" : "its base", front: "site's",
                                                                          depot: "the nearest", corps: "corps", type: "ministry or broadcaster");
            string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
            return T(Cap(type), Cap(did));
        }

        // The share of the enemy's landings and pushes warned of at a difficulty (AI/Rhythm.Pace.Warned): "75 %".
        private static string Warned(Core.State.Difficulty difficulty) => $"{Num(100 * Core.AI.Rhythm.Of(difficulty).Warned)} %";

        // The enemy's daily share of the player's strength at sea at a difficulty (AI/Rhythm.Pace Low, High): "60 to 90 %".
        private static string Band(Core.State.Difficulty difficulty) =>
            $"{Num(100 * Core.AI.Rhythm.Of(difficulty).Low)} to {Num(100 * Core.AI.Rhythm.Of(difficulty).High)} %";

        // A row of the difficulty table: a figure of each difficulty's pace (AI/Rhythm.Table), Easy, Normal, Hard.
        private static GuideBlock PaceRow(string what, System.Func<Core.AI.Rhythm.Pace, string> figure) =>
            T(what, figure(Core.AI.Rhythm.Of(Core.State.Difficulty.Easy)), figure(Core.AI.Rhythm.Of(Core.State.Difficulty.Normal)), figure(Core.AI.Rhythm.Of(Core.State.Difficulty.Hard)));

        // The player's war plan (campaign.json "warPlan"): a row an objective, its pay as offered (Admiralty.RewardMultiplier).
        private GuideSection WarPlanSection()
        {
            List<WarPlanEntry> plan = (_campaign.warPlan ?? new List<WarPlanEntry>()).Where(e => e.side == _player).ToList();
            int pay = Core.Sim.Admiralty.RewardMultiplier;
            var rows = new List<GuideBlock> { TH("Objective", "From", "Days", "Points, renown") };
            // ("Taiwan: Tsoying": the region the staff names, then the base to take.)
            string Objective(WarPlanEntry e)
            {
                string region = (e.name ?? "").Trim(), port = _campaign.Base(e.target)?.name ?? e.target;
                string text = region.Length == 0 || region == port ? port : $"{region}: {port}";
                return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
            }
            rows.AddRange(plan.Select(e => T(Objective(e), $"{Num(e.hours)} h", Num(e.days), $"{e.points * pay}, {e.renown * pay}")));
            return S("The war plan",
                P(plan.Count == 0 ? "In Red Tide and Red Storm Rising the side that strikes first has a war plan: its staff's objectives, one after another. This campaign gives your side none."
                    : "Your staff's war plan: each objective comes as an Admiralty order at its hour from the start, or as soon as the one before it falls."),
                plan.Count == 0 ? null : rows,
                plan.Count == 0 ? null : B($"Done: points, renown and +{Num(_campaign.warWill.operation)} war will. Failed: renown lost and -{Num(_campaign.warWill.operation)} war will. Each comes once."),
                plan.Count == 0 ? null : B("A target you take before its order arrives, or while it is still on offer, is paid as done."),
                plan.Count == 0 ? null : B("In Career below the theatre post, the theatre's commander takes the objectives himself, and a fleet post is given an amphibious operation on each."));
        }

        // --- Fast-forward ------------------------------------------------------------------------------------

        private List<GuideSection> ClockSections() => new List<GuideSection>
        {
            S("Fast-forward",
                P("FAST-FORWARD on the top bar lets the days pass. Choose when to stop: Something needs me, A date and hour, or An operation under way. A STOP banner stands on the screen; Space and Esc stop it too."),
                B("It can't start with a contact or a merge waiting, a peace offer unanswered, or the war decided."),
                B("A contact that needn't stop it is settled for you: groups under Avoid contact try to break away, the rest is auto-resolved. Every group and flight in reach fights, as on the contact screen (see Who joins a battle)."),
                B("It stops by default for an important battle (your flagship, a landing, a carrier or capital ship, or 10 or more of your ships and aircraft), the Admiralty, a base threatened and a commander who needs orders."),
                B("Off by default, ticked in Options: a base attacked, raids, any contact, convoys and lanes, groups idle or low, deliveries and fronts."),
                B("It always stops for a war-will threshold, a peace offer, a base lost, a landing ashore or beaten, a group out of fuel, an award (unless award windows are off), your career, the date and the operation you chose."),
                B("Always too: every enemy warning (in Career, those about your command), the first battle of an enemy landing at your port, a SEAL insertion's run in, and in Career every offer and another command's battle with units of yours in reach."),
                B("It ends in the While you were away report.")),
        };

        // --- Battle ------------------------------------------------------------------------------------------

        private List<GuideSection> BattleSections() => new List<GuideSection>
        {
            S("A contact",
                F(("Enemy in range", Amber), ("Clock stops", Grey), ("Contact screen", Amber)),
                // ((1.0.4 contact rings) A ring per group; who holds whom; who decides.)
                P("Every task force has a contact ring: Far, Medium or Close, set in its MISSION panel (yours start on your navy's setting). A contact opens only at the ring of a side that holds the other group, counted from the group's centre outward."),
                TH("Group", "Far", "Medium", "Close"),
                T("Surface group, open sea", "110 nm", "80 nm", "50 nm"),
                T("Surface group, by a coast", "65 nm", "50 nm", "40 nm"),
                T("Carrier group with an aircraft up", "130 nm", "100 nm", "70 nm"),
                T("Submarine group", "30 nm", "15 nm", "8 nm"),
                B("Between coast and open sea it is graded in 5 nm steps. A carrier with none of her aircraft up uses the surface rows. A flight has no setting: 100 nm in open sea, 55 by a coast."),
                B("What shrinks a ring: heavy rain or a thunderstorm x0.85, fog x0.6, night x0.8 (not submarines), radars off x0.5, sea state 6+ x0.7 on a submarine's ring and any ring against one. A submarine above 12 kn halves her own. Never below Close."),
                B("You hold them, they don't hold you: your ring counts and you decide. They hold you, you don't hold them: their ring, you are surprised and get no Avoid. Both: the larger ring opens it; if it is theirs, no Avoid."),
                B("Your side holds a group it has a fresh contact, bearing, radar look or report on. The enemy holds yours when one of its units has it on its sensors; your radars on or off change nothing in that. A submarine nobody holds is never caught."),
                B("No order opens a fight from outside a ring: sail closer, or set a larger ring. A group on Avoid contact opens none with its own ring. The map layer Contact ring (LAYERS, off by default) draws the selected group's ring."),
                B("No contact: units in port or on the ground, two convoys, aircraft going home or rebasing, groups that can't hurt each other's ships, a group leaving."),
                B("Enemy aircraft striking a base, scouting or ferrying make none with your ships; your strike flights make none with enemy ships. No enemy aircraft makes contact with a group of your submarines."),
                // (Battles.UnarmedPatrol.)
                B("A flight of yours on Combat air patrol, Cover or Search with nothing aboard for ships (no anti-ship weapon left; against submarines, no anti-submarine one) makes none of its own with an enemy group. It still fights in a contact others make near it."),
                B($"The enemy starts where the campaign map has it, on its bearing from your nearest group, at the distance the contact opened at. A stand-off raid starts at least {Core.Sim.Battles.StandOffMarginNm:0} nm beyond its missiles' minimum range."),
                B($"A surprise submarine strikes {Num(Core.AI.HiddenSubs.MinStartNm)}-{Num(Core.AI.HiddenSubs.MaxStartNm)} nm ahead of a task force with no warning: see The surprise submarine.")),
            S("Who joins a battle",
                // ((1.0.4 contact rings) The must-fight and can-join racetracks round the two groups of the contact; his far groups by tick.)
                P("Everything of both sides within the contact distance of the line between the two groups that made the contact fights (In the fight). Farther out, a group comes only from the Can join area, the same for both sides; yours only if you tick it."),
                TH("Who", "Joins from the line between the two groups", "", ""),
                T("Anything at all, either side", "Within the contact distance, whatever it is doing"),
                T("Your task forces", "Twice the contact distance, 100 to 200 nm, ticked"),
                T("Your flights in the air", "250 nm, ticked"),
                T("A flight's carrier", "Any distance, with her flights aloft; strikes and searches within 250 nm"),
                T("A land flight's own field", "Any distance; beyond 250 nm, aircraft that reach and return"),
                T("Aircraft at your fields", "250 nm, offered"),
                B("A landing's two ends are the landing group and the base it lands on; its contact distance is the landing group's ring."),
                B("An enemy or allied task force in the Can join area joins when the fight is its own order, or when it can hurt what is in it and its side's odds call for it. An enemy flight joins when the fight is its own mission."),
                B("In the fight that includes convoys, transports, tankers and flights going home, unless at bingo. Farther out, not those. Lane escorts and merchants come only when the lane is what the fight is about. A rebasing flight never joins."),
                B("Aircraft at your fields: idle ones in a loadout you pick, armed ones (READY, alert lines) as they are. Not those arming or in maintenance, nor any from a field whose runway is out. "
                  + "In Career, those from a field outside your command fight under its commander, unless an aircraft of yours in the battle is based there."),
                B("An enemy field in the fight sends all its ready aircraft. One within 250 nm sends, when its commander finds it useful, a flight of 4 of each kind the fight needs (2 if fewer are ready): anti-ship against ships, fighters against aircraft. A third is kept back; a field then rests 2 hours."),
                B("Fast-forward and Leave to commander fight with the same groups the contact screen sends."),
                B($"Against a surprise submarine only your ships and your aircraft aloft within {Num(Core.AI.HiddenSubs.JoinNm)} nm of the group struck join (see The surprise submarine). A SEAL insertion is fought by the boat's group alone."),
                B("In Career, friendly groups outside your command in your battle fight beside you under their own commanders. They share what they see with you and take no orders: right-click one of their ships on the battle map "
                  + "to ask it to join you, hold back, withdraw or use its own judgement, or a surface contact you hold hostile to ask them to attack it. Each answers by rank. See Allied forces in battle."),
                B("Tick Disable friendly AI in battle (Options, Battles) to command them all yourself."),
                B("They hold their missiles and torpedoes while one of your ships or submarines could be hit near the aim. A ship of theirs under missile attack may still fire back once your nearest ship is farther from the attacker than where its own missile's seeker switches on."),
                B("In Career, another command's battle with units of yours in reach comes to you: PLAY BATTLE or Auto-resolve joins it with your units (you command yours, the others stay with their commanders); Stay out leaves it to its commanders without your units, nothing earned or lost."),
                // ((1.0.1 package 5, item 15: the player is asked) CommandBattles.HisInReach.)
                B("Your own commanders' battle (every unit of yours in it on Automatic) with a group or flight you run yourself in reach comes to you too, in Theatre Commander and in Career: PLAY BATTLE or Auto-resolve joins it with them; Stay out leaves it to your commanders without them."),
                // ((1.0.1 package 7, item 7: Career only, when he joins) CommandBattles.JoinsOwnOnly.)
                B("In Career you then command only the groups and flights you run yourself: your commanders' groups on Automatic and the flights your base and carrier commanders fly fight beside you under their own commanders. "
                  + "A flight bound for a field of yours in the battle is yours. The Deploy tab tags each group YOURS or BESIDE YOU. In Theatre Commander you command them all.")),
            S("The contact screen",
                P("Two tabs: Briefing, then Deploy (DEPLOY ›). The briefing tells what is known of the enemy, your orders, the weather and the rules."),
                B("On Deploy, drag each group into its zone (as far as it sails in an hour, 10 nm at least; a flight's 50 nm) and drag its square for its first course. A task force of more than one ship is In formation or Dispersed; Stations sets its escorts."),
                // ((1.0.4 contact rings) The two sections and the greyed Avoid.)
                B("A contact opened at a ring lists In the fight, then Can join: tick a group or flight there to bring it, and it is placed as the others are. The heading says whose ring opened it, or that they opened it: then Avoid is greyed."),
                L("PLAY BATTLE", Red, "Fight it in Sea Power."),
                L("Auto-resolve", Grey, "The odds, then RESOLVE settles it on a chart."),
                L("Avoid · n %", Amber, "Break away, with the chance shown."),
                // ((When Leave to commander is offered) The rule in full (Core/Sim/CommandBattles.Commanders), what
                // "in the contact" means (Battles: the pair, Chain, Link) and why the button is rarely seen (the default CALL ME FOR).
                L("Leave to commander", Sky, "Shown only when every group and flight of yours in the contact is run by a commander: task forces not under Direct control, flights a base's or carrier's commander sent. One unit under your own orders in it, a flight you launched yourself included, and it is not offered. The commanders fight it with the Deploy tab as it stands, settled at once (Enter). In Career it pays points only."),
                B("In the contact: the units that met, those within contact range of them, and a carrier with her flights aloft from any distance. Units that only join from the wider join ranges (see Who joins a battle) don't decide it."),
                B("A contact of your commanders' units alone comes to you only as their CALL ME FOR says: by default an important battle (your flagship, a landing, a carrier or capital ship, 10 or more of your ships and aircraft). The rest they settle without the screen."),
                B("Auto-resolve, on the Deploy tab, is there for every contact but a SEAL insertion; Leave to commander is one more answer beside it."),
                L("Stay out", Sky, "Another command's battle with units of yours in reach (Career), or your commanders' battle with units you run yourself in reach: its commanders fight it without them (Enter). No Avoid there."),
                L("A landing", Orange, "Break off or Call off your landing; Leave to the garrison against the enemy's."),
                L("A SEAL insertion", Orange, $"Only PLAY BATTLE and Break off: never auto-resolved. Break off keeps the order open; take her out beyond {Num(Core.Sim.Admiralty.SealStartNm)} nm and back to go in again."),
                E("Example", "Two unidentified aircraft 48 nm from a convoy: resolve it, or play it and see what they are.")),
            S("Avoid",
                P("Avoid's chance starts at 55 % and is held between 15 and 95 %. It is rolled once a contact: once it fails, the button is gone."),
                TH("What", "Chance", "", ""),
                T("Each knot your slowest group is faster than their fastest", "+3 %, +30 % at most"),
                T("Each knot slower", "-3 %, -30 % at most"),
                T("Night", "+10 %"),
                T("Fog, rain, snow or sea state 6+", "+10 %"),
                T("Enemy aircraft, or fields with ready aircraft, in reach", "-10 %"),
                T("All your groups in it are submarines the enemy hasn't found", "+15 %"),
                T("An enemy group out to intercept one of yours", "-20 %"),
                B("Success: your groups near the enemy withdraw to 25 nm beyond contact range, 20 nm at least. For 6 hours none of your groups meets those enemy groups unless it closes in or heads for them."),
                B("Failure: the battle must be fought or auto-resolved. Avoid costs nothing beyond the withdrawal."),
                B("Avoid contact, a group's rule, tries the same chance by itself: see Rules of engagement."),
                B("No Avoid against a surprise submarine, nor on another command's battle (Stay out instead). A landing's contact has its own button, and a SEAL insertion's is Break off."),
                // ((1.0.4 contact rings, S3, S6.3) Only the side that opens a contact decides.)
                B("Only the side that opens a contact decides: when they opened it, Avoid is greyed. A group of yours on Avoid contact they caught still tries to break away by itself.")),
            S("The surprise submarine",
                P($"Now and then a task force of yours under way in enemy submarine waters is struck by a submarine, sometimes two, waiting unseen {Num(Core.AI.HiddenSubs.MinStartNm)}-{Num(Core.AI.HiddenSubs.MaxStartNm)} nm ahead. "
                  + $"{Num(100 * Core.AI.HiddenSubs.TwoBoatsShare)} % of the time a second boat of the same navy lies with the first. The contact comes with no warning, and the boats are on the map neither before nor after."),
                B($"Submarine waters: within {Num(Core.AI.HiddenSubs.BaseWatersNm)} nm of the enemy's naval bases, {Num(Core.AI.HiddenSubs.StraitWatersNm)} nm of a named strait, and along your supply lanes."),
                B("There is no Avoid: play it or auto-resolve it. Only those submarines fight for the enemy; losses count as in any battle."),
                B($"Only your ships and aircraft aloft within {Num(Core.AI.HiddenSubs.JoinNm)} nm of the group struck join (its own carrier's flights from anywhere), and no field sends aircraft. A ring round that group on the map shows how far."),
                B($"It comes at most once in {Core.AI.HiddenSubs.FleetGapDays} days across your fleet. Each day a task force in those waters runs a chance set by the difficulty: "
                  + $"1 in {Num(1 / Core.AI.Rhythm.Of(Core.State.Difficulty.Easy).HiddenSub)} on Easy, {Num(1 / Core.AI.Rhythm.Of(Core.State.Difficulty.Normal).HiddenSub)} on Normal, "
                  + $"{Num(1 / Core.AI.Rhythm.Of(Core.State.Difficulty.Hard).HiddenSub)} on Hard. A landing force is picked first."),
                B("Never a group stopped or in port, a convoy, your submarines, a group one of your commanders runs, or in Career a group outside your command.")),
            S("Auto-resolve",
                P("RESOLVE fights the battle on a chart without playing it, in half-hour bands from long range to close: 100, 40, 25, 12 and 3 nm, from the contact's real distance. Beyond 100 nm a stand-off band is fought at up to 200 nm when a side sees and reaches that far."),
                B("Detection first; then real positions, launchers and fire rates, by each navy's doctrine. A battle not decided fights on, 16 bands at most."),
                B("A side breaks off below half the strength it sees of the enemy, or with 40 % of its warships' value lost. A lone ship retires at 50 % damage. A landing and a base's defenders never break off."),
                B("The odds are 200 runs: the best, typical and worst case of each side's losses, damage counted as a share of value. Unidentified groups count as typical enemy ships; a second line adds forces in reach you have no contact on."),
                B("One result per contact: opening the odds again doesn't change the battle."),
                B($"Aircraft launch anti-ship missiles from 80 % of the missile's range, 100 nm at most. Only SAMs that reach that far fire at the aircraft; every SAM fires at the missiles. A close-in gun meets at most {Num(Core.Sim.WeaponExchange.CiwsEngagementsPerMount)} of the missiles reaching its ship in a band."),
                B("Airfields are not in it. A carrier's flights armed on deck stand down and fight with her wing."),
                B("The viewer: Pause, x1, x2, x4, SKIP, BREAK OFF, radars, and Fight to the end, which holds your side in.")),
            S("In the battle",
                B("Your units start where you placed them, with the fuel, weapons and damage they have in the campaign; carriers with their wing and magazine as they are."),
                B("Your submarines start quiet: at periscope depth, at Ahead Slow. Your other ships start at Ahead Standard."),
                B("A damaged ship comes in damaged: her systems worn by her damage, three quarters at most, and her hull weakened, 45 % at most (a submarine's 27 %). From 5 % damage she has no Flank speed. Only a port mends her."),
                B("The game's own debrief counts the damage she came in with; the campaign's report, points and renown don't."),
                B("The formation panel's Relative Positions box re-stations your escorts at once."),
                B("A battle with no enemy left ends by itself 2 minutes on, unless you untick it in Options, Battles.")),
            S("Airfields in a battle",
                P("Airfields stand only in a played battle: every field of either side within 250 nm of the contact, a land flight's own field farther off when its side has no other there, and a field an enemy raid in it is sent at. They have no weapons; their base's defences stand round them. Where the field's port lies more than 16 nm from it, the anti-ship batteries and coastal guns stand round the port instead."),
                B("Their side's ready aircraft are parked on them, 48 to 96 by size. Yours wait on the field's panel: launch, land, rearm and launch again from it, armed from the base's stocks."),
                B("A field whose runway is out launches only helicopters and VTOL types, either side; other aircraft stay parked. Landing goes on."),
                B("The enemy's fields launch their parked aircraft by themselves. In Career so does a field outside your command, unless an aircraft of yours in the battle is based there; its base's guns and SAM sites stay its commander's either way."),
                B($"A field hit has its runway out for up to 48 hours by its damage; destroyed, for 48 hours. Hit or destroyed, it loses the share of its parked aircraft a strike of that weight would, about {Num(System.Math.Round(100 * Core.Sim.BattleFields.ParkedHit(true, 1)))} % destroyed, never all of them; destroyed, the aircraft that landed on it in the battle lose that share too, and the rest stay there. Aircraft aboard a ship sunk are lost with her."),
                B("Fields never keep a battle going. The game caps time compression at 30x while one launches or lands aircraft.")),
            S("Enemy forces in a battle",
                P("Enemy groups do what their campaign task calls for, on deep water: one sent after your group closes at Ahead Full; a convoy's escort or a landing holds by its charge; a group on patrol, a blockade or a hunt holds, then charges once your ships are found within 110 nm."),
                B("Groups with no business fighting (convoys, ships in transit, groups going home, scouts) head out of the battle at once, away from what their side knows of you, at flank speed once found."),
                B("Convoys keep together with their escort and turn away together. An enemy convoy's escort hunts a submarine its side finds within 12 nm of the convoy, then goes back. Your own convoys are yours to command; in Career one outside your command does as the enemy's do, under its own commander."),
                B("Enemy fighters go after aircraft only. A strike on your ships goes after ships, one on a base only after targets ashore. A strike that has fired all its strike weapons goes home, its escort with it."),
                B("A raid at its point turns its radars on; 5 minutes later it fires a salvo sized as its ships would at a ship its side tracks, its target first, and turns home 3 minutes after. With nothing to fire at in 15 minutes, it goes home armed."),
                B("An enemy Kiev flies no patrol until it knows of you, then 2 Yak-38s 25 nm out, meeting raids 60 nm off; none at night. An enemy carrier that knows nothing of you starts with a search pair aloft."),
                B("Enemy ships are steered off shallows, dodging torpedoes too. Yours are yours to steer."),
                SpyShipLine()),
            S("The enemy commander",
                P("In every battle an enemy commander plans again each minute from what its side has detected, never where you really are, by its navy's doctrine."),
                TH("Doctrine", "Closes at odds", "Withdraws at", "Ships home at damage"),
                T("Soviet", "1.2", "0.5", "50 %"),
                T("Chinese, coastal navies", "1.25", "0.6", "40 %"),
                T("US Navy", "1.3", "0.6", "35 %"),
                T("JMSDF", "1.6", "0.7", "35 %"),
                T("RAN, NATO", "1.6", "0.75", "35 %"),
                T("Others", "1.4", "0.6", "40 %"),
                B("Its missiles come in massed salvos timed to arrive together; its carriers and fields strike, scout and fly CAP; its submarines stalk and its ASW hunts yours. The battle log says why it did each thing."),
                B("It weighs what its ships are worth: a costly cruiser needs better odds. A badly damaged ship goes home with one escort, a damaged carrier with her whole group."),
                B("It strikes your fields in the battle when they threaten it, sends anti-radiation missiles at radars that radiate, and may wait for darkness."),
                B("North Korea, Vietnam, Belgium and Iceland use the Others row. The same tables serve 1972 and 1985.")),
            // ((Allied battle AI, package 4) The allied side as built, by its rules.)
            S("Allied forces in battle",
                P("In Career, the units of your side outside your command that are in your battle fight beside you as a side of their own, Allied forces, led by the same battle commander as the enemy's, each group as its own orders call for: "
                  + "an escort stays with its convoy, a group on patrol holds, one in transit sails on. You share what each side sees. So do your commanders' units when you join their battle (Who joins a battle)."),
                B("You still place them on the Deploy tab, where each of our groups is tagged YOURS or BESIDE YOU. Their groups then sail by their own orders, in formation; their flights take the first course you gave them."),
                B("On the battle map their formations' names end in \"· allied AI\"; the game's Formation Manager lists only your own. On the campaign map the Formation Manager lists your command first, ringed orange as on the map, then the allied groups under ALLIED."),
                B("Yours all the same: a field an aircraft of yours in the battle is based on (not its base's guns and SAM sites), a flight of theirs bound for your field, and every unit when none of your own is in the battle. "
                  + "Where the Options say every battle uses the classic AI, or Disable friendly AI in battle is ticked (Options, Battles), there are no allies: you order them all."),
                P("Right-click a ship of an allied group on the battle map: under the game's own rows, the group, its commander and four requests, the one it is on ticked. Right-click a surface contact you hold hostile (Ctrl+right-click with a ship of yours selected) to ask them all to attack it."),
                L("Ask to join me", Sky, "It takes station about 4 nm off your flagship's quarter, clear of your groups, and sails round your formation to get there."),
                L("Ask to hold back", Sky, "It stays out of the enemy's reach, weapons tight: its ships fire only at what threatens them, its decks fly patrols only."),
                L("Ask to withdraw", Sky, "It leaves, away from the enemy. Own judgement puts it back on its own orders."),
                L("Attack this", Sky, "Ask the allies to attack this, on a surface contact you hold hostile: each group answers for itself; one that takes it makes that ship its first target, its menu reading Attacking track N until the attack ends."),
                B("A commander junior to you or of your rank does what you ask, but at any rank none attacks a contact it holds no track on, or one too close to your ships. A senior one never joins you, won't attack at clearly bad odds, and won't hold back or withdraw while clearly winning. "
                  + "A convoy's escort and a landing keep to their job; submarines, aircraft and fields take no requests. They answer in the alert line."),
                B("Their anti-ship missiles are held while a ship of yours could be hit near the aim: at least 10 nm, 20 to 35 nm for the big Soviet missiles (52 for an SS-N-3b), farther for a shot at a bare position. "
                  + "Their torpedoes and depth charges are held within 3 nm of a submarine of yours, a torpedo that can take ships within 3 nm of your ships too. The jammers their commander uses stay off while your units are in the beam."),
                B("Self-defence: a unit of theirs under missile attack may fire back at the attacker once your nearest ship is farther from the attacker than where its own missile's seeker switches on, about 8 nm for a Harpoon, 24 to 32 nm for the big Soviet missiles. Some risk to your ships remains."),
                B("Not held clear of you: their guns, SAMs, bombs and rockets, torpedoes or depth charges their units fire by themselves, a missile strike already on its attack run, and anything once their commander has failed and the game's own AI has them."),
                B("You hear nothing of their flights' fuel or their runways. When you leave, their units in reach of the enemy fight on with yours, auto-resolved. "
                  // ((1.0.4) BattleExit.LeaveToAllies, BattleSession.LeftToAllies.)
                  + "Once nothing of your own command is in the fight, you are asked whether to leave the battle to them: see Leaving a battle."),
                B("The battle is won or lost together: the points and renown are your side's. A kill the game gives them never counts for your medals or service record; the battle report's Kills credited and the kill log name their units \"(allied)\"."),
                B("The game gives a ship to the side that did it most damage, an aircraft (a carrier's or a field's own too) to the side whose missile, bomb, gun or close-in gun brought it down. "
                  + "What the campaign can't tell apart is shared by the rounds fired, as in other battles: an aircraft that fell unhit or went down with its deck or field, a unit lost after you left.")),
            S("Crews",
                TH("Navy", "Crews", "", ""),
                T("US Navy, JMSDF", "Seasoned"),
                T("Soviet, RAN, NATO, others", "Trained"),
                T("Chinese, coastal navies", "Green"),
                B("In every battle. A ship gets one step better after 3 battles it came through afloat, another after 8. A better crew aims, reacts and repairs faster."),
                B("A carrier's air wing and a ship's helicopters fly with their ship's crew; other aircraft with their nation's."),
                B("Your Branch, chosen when you made your commander, makes your units of that kind one step better: surface ships, aircraft, submarines or ASW. In auto-resolve that is 10 % more on their hits."),
                B("The task force panel shows each of your ships' crew.")),
            S("Leaving a battle",
                // ((1.0.1 package 5, item 18) The free leave as Verdict has it now: nothing close or attacking, no shore defence.)
                P("Leave by the pause menu. You leave as you are with no enemy within 40 nm of yours or attacking them, and no shore defence in reach; with every enemy gone, at any time."),
                // ((1.0.1 package 5, item 18: only what's close fights on) BattleExit.Engaged.)
                B("Otherwise only the enemy units within 40 nm of yours, or already attacking them (they fired in the last 10 minutes), fight on, with the units of yours they face, auto-resolved from their nearest band: after the first half hour one round of 30 minutes with no new launches, inside it down to close range. Every other enemy unit leaves, however far its weapons reach, and the rest of yours leave as they are."),
                B("Weapons in flight, theirs and yours, are settled against their targets first. An undetected submarine, either side's, slips away."),
                B("The debrief's Exit says which applies before you confirm, and names your unit the enemy holds there and the enemy's weapons in flight at your units, which are played out."),
                B("The enemy is gone beyond 110 nm of all your units and 10 nm farther than it started. After 30 minutes a holding group that never came within 40 nm and hasn't fired for 10 minutes is gone too."),
                B("With every enemy gone you are asked whether to end it, but not while a weapon of yours is in the air or the water. Your carrier's aircraft aloft count as your units for these distances."),
                // ((1.0.4: the player may leave the battle when he has nothing left to do in it, the AI fighting it; also when out of it)
                // BattleExit.LeaveToAllies, BattleSession.LeftToAllies.)
                B("In Career, once nothing of your command is in the fight while the allied commanders still are, you are asked whether to leave the battle to them: your units sunk, gone or flying home, "
                  + "or, after the first half hour or once they have fought, out of reach of the enemy and not attacked. Their fight is then auto-resolved to its end, and it is no withdrawal of yours."),
                B("Land units count only while they can hurt what you have there; at the beach every one counts.")),
            S("The battle report",
                P("Victory, defeat or draw; each side's losses and the value lost, with a balance bar, ours in blue, theirs in orange; the points and renown you earned. In Career the RENOWN tile reads PROMOTION."),
                B($"Under the fog the enemy's column lists only what your side saw, under the line \"{Core.Sim.Scoring.FogLine}\": groups by name once identified, a unit never identified as \"Unidentified ship\" or \"Unidentified submarine\", and \"None seen\" when nothing was."),
                B("Losses, value, points and renown count everything destroyed, seen or not."),
                B("Damage counts in the odds window's losses, but not in victory, points or renown."),
                B("Ships lost are gone for good. A lost aircraft takes its share of its flight's weapons with it."),
                B("The After the battle tab: what became of your flights (diverted, based elsewhere, met by a tanker), the search and rescue of crews adrift, and after a battle you played, Enemy movements: what you saw the enemy do (salvos fired, air strikes that made their attack, torpedo attacks, groups withdrawing and their losses), its numbers as \"about\".")),
            S("After a battle",
                P("After a battle you played, each task force carries on from where its lead ship ended it, with its course and orders; flights are where the battle began. After an auto-resolved one every group is where it was."),
                B("The losing side falls back at once: every task force of it at sea, and any group that broke off, is moved a short way by sea, away from the enemy, towards a friendly port if one lies that way. Convoys don't fall back."),
                B($"A minor defeat or a break-off: {Num(Core.Sim.Battles.MinorRetreatNm)} nm. A clear defeat: {Num(Core.Sim.Battles.ClearRetreatNm)} nm. Never more than {Num(Core.Sim.Battles.RetreatMostNm)} nm."),
                B($"A rout (40 % of its warships' value sunk) is moved {Num(Core.Sim.Battles.ClearRetreatNm)} nm too, then sails into the nearest friendly port at its own speed. Its mission ends; you may give it another order at once."),
                B("A beaten landing is called off with its troops aboard. With no way out by sea, a group stays where it is."),
                TH("After", "The groups that fought make no contact", "", ""),
                T("An auto-resolved battle, or one a side fell back from", "6 hours"),
                T("A played battle nobody fell back from", "1 hour"),
                B("Unless you order one of your groups at one of them: a course at it, or a mission on it."),
                B("Rounds fired are charged. Damaged ships sail slower until repaired. Ships that came through afloat count one battle more for their crews.")),
            S("Bases fight",
                F(("Landing within 50 nm", Amber), ("Contact", Amber), ("Within 20 nm", Grey), ("Ashore", Red)),
                P("Bases make no contact, but a landing group within 50 nm of the base it makes for does. The base's land units, its ready ships in port (they sortie) and its field's ready aircraft defend it."),
                B($"That approach battle takes nothing. For your landing, within 20 nm comes the battle ashore, {Num(Core.Sim.Invasions.InvadeHours)} hours after the approach at the earliest: see Taking a port. For the enemy's, see Enemy landings."),
                B("Against an enemy landing, Leave to the garrison lets the land units fight alone. Ships that sortied stay at sea off the port until the landing is gone."),
                B($"Land units fight in any battle within 25 nm of their base; within 50 nm of a base under attack they join its defence, each within its own reach. A battle you play also brings the SAM sites, radars, guns and batteries of every port within {Num(Core.Sim.Battles.PortDefencesNm)} nm and of every airfield in its reach (not their troops).")),
            S("Land units",
                P("Every base has land units ashore: anti-ship batteries, SAM sites, radars and guns, set when the war starts, and troops by its kind. The Defences tab of the base screen shows what stands there."),
                TH("At the start", "SAM sites", "Troops", ""),
                Garrison("NavalBase", "Naval base"),
                Garrison("Port", "Port"),
                Garrison("AirBase", "Airfield"),
                DepotGarrisons(),
                B("Reach: gun batteries 14 nm, missile batteries by their missiles, SAM sites by type" + Opt("guideSamReach", " (", ")") + ". A battery's missiles are used up across battles and reload a day after its last firing."),
                _campaign.Text("guideBatteries", "").Length > 0 ? B("Batteries" + _campaign.Text("guideBatteries", "") + ".") : null,
                _campaign.Text("guideSams", "").Length > 0 ? B("SAM sites" + _campaign.Text("guideSams", "") + ".") : null,
                B("A battery, SAM site, radar or gun destroyed stays gone until another is bought. Troops are free, and back 48 hours after a loss."),
                B($"Buy more on the Defences tab, for a base you command, with your side's points. A place holds at most {Limits(BaseKind.Port, false).Places} (a port or an airfield), "
                  + $"{Limits(BaseKind.NavalBase, false).Places} (a naval base) or {Limits(BaseKind.NavalBase, true).Places} (a depot), its starting set counted; of them "
                  + $"{Limits(BaseKind.Port, false).Sams}, {Limits(BaseKind.AirBase, false).Sams}, {Limits(BaseKind.NavalBase, false).Sams} or {Limits(BaseKind.NavalBase, true).Sams} SAM sites. Troops aren't counted."),
                TH("To buy", "Points", "Days", ""),
                Price("hawk", "A Hawk battery"),
                Price("long", "A long-range SAM site, an anti-ship battery"),
                Price("short", "A short-range SAM site"),
                Price("radar", "A radar"),
                Price("coastal", "A coastal gun battery"),
                Price("aa", "An anti-aircraft gun"),
                B($"A radar standing gives the base {Num(Core.Intel.SensorProfile.BaseWithRadar.AirNm)} nm of air sight instead of {Num(Core.Intel.SensorProfile.Base.AirNm)}. A base that falls loses everything there and on order: the taker has only troops until it buys. The enemy doesn't buy them."),
                B("The Deploy tab and the briefing name those in a battle. What you see of an enemy base's: see The Intelligence window.")),
        };

        // --- Land --------------------------------------------------------------------------------------------

        private List<GuideSection> LandSections() => new List<GuideSection>
        {
            S("The land war",
                P("Land is cut into cells of about 25 km over the whole map, each held by a side. A front is wherever two sides' cells touch, and the war there steps once a game hour. You give land units no orders: Fronts (FRONTS on the top bar) is there to read."),
                B("Your part: keep the lanes and ports open, cut the enemy's rail, land behind its lines and take its ports. Your ships and aircraft fight in beach and port battles; aircraft also work a front (see Supporting a front and Land strikes)."),
                B($"A Blockade order that finishes off an enemy port on a front being fought puts the enemy divisions on 150 nm of that coast at half-supply strength for {Num(Core.Sim.Admiralty.CoastDays)} days."),
                // ((1.0.1 package 5: the fronts at half speed, attackers resting a day) Measured: Korea 12-15 days, the Central Front 15-27; (the
                // unopposed walk-ins, "no brakes", cfbbce26) Korea 23-37 days, the ROK slipping into the North's emptied rear; the Central Front 12-15.)
                B("A 3 to 1 advantage, supplied, overruns Korea in about 3 to 5 weeks (the defender slips into the attacker's emptied rear), the Central Front in about 12 to 15 days."),
                B("The side that opens a front attacks 30 % harder for 7 days, and the defenders there drop to 70 % organisation. Outside the named regions a front is a whole country."),
                B("Away from the fronts each cell has a small garrison: it must be attacked, not walked into."),
                // ((1.0.1 package 5: a land unit with nothing facing it on a front advances, no brakes)
                // LandBattle.Unopposed: no garrison, no enemy division in it or within FrontFog.BandCells.)
                B($"An enemy cell with no garrison and no enemy division in it or within {Num(Core.Sim.FrontFog.BandCells)} cells of it is walked into at marching pace by any division next to it that can go (supplied, with 30 % of its organisation, not needed where it stands), even by a side that is only counter-attacking. Cities and bases still fall only after their day's warning."),
                TH("War will", "Figure", "", ""),
                // ((1.0.1: the key cities' war will halved, rounded up) From FrontOutcomes, no longer written out.)
                T("A capital, major or minor city lost", $"-{Num(Core.Sim.FrontOutcomes.CapitalLoss)}, -{Num(Core.Sim.FrontOutcomes.MajorLoss)}, -{Num(Core.Sim.FrontOutcomes.MinorLoss)}"),
                T("An enemy city taken", $"+{Num(Core.Sim.FrontOutcomes.CapitalGain)}, +{Num(Core.Sim.FrontOutcomes.MajorGain)}, +{Num(Core.Sim.FrontOutcomes.MinorGain)}"),
                T("Your own city retaken", $"+{Num(Core.Sim.FrontOutcomes.CapitalLoss)}, +{Num(Core.Sim.FrontOutcomes.MajorLoss)}, +{Num(Core.Sim.FrontOutcomes.MinorLoss)}; "
                                           + $"the enemy -{Num(Core.Sim.FrontOutcomes.CapitalGain)}, -{Num(Core.Sim.FrontOutcomes.MajorGain)}, -{Num(Core.Sim.FrontOutcomes.MinorGain)}"),
                // ((1.0.1: the fronts' blows halved) From FrontOutcomes.)
                T("A front won", $"-{Num(Core.Sim.FrontOutcomes.BlowLeast)} to -{Num(Core.Sim.FrontOutcomes.BlowMost)} to the loser: Korea {Num(Core.Sim.FrontOutcomes.BlowMost)}"),
                B($"A base lost to the front costs its own war will too, on top of any city in its cell. Your own landing thrown back costs nothing; an enemy landing beaten costs the enemy {Num(_campaign.warWill.aiLanding)}.")),
            // ((1.0 pass) The Fronts window's own entry, in the form of The Logistics window's: its headings as on the screen.)
            S("The Fronts window",
                P("Fronts on the left strip, FRONTS on the top bar. A row for each front being fought and each beachhead not yet joined to its side's ground, the most pressing first; the quiet fronts in one line at the foot."),
                L("FRONT · HOLDINGS", Grey, "Both flags, who holds how much, and the bases of yours it threatens."),
                L("FORCES", Grey, "Your corps as the map shows them, with what each is doing, and the enemy as one counter."),
                L("SUPPLY · WHAT FEEDS IT", Grey, "Your supply and what feeds it; the enemy's as a word."),
                L("LAST 24 HOURS", Grey, "What happened there. Show centres the map on its line."),
                B("Across the top: Our divisions and those cut off, Line, 24 h, Lowest supply, Rail and Beachheads."),
                B("Click a row for its detail on the right: AIR SUPPORT, STRIKE EFFECTS, OUR CORPS ON IT (ASHORE on a beachhead) with their strength, organisation and supply, RAIL THAT FEEDS IT and BASES IT THREATENS.")),
            S("Corps and divisions",
                TH("What", "Figure", "", ""),
                T("Divisions fighting for a cell", "3 a side; a brigade counts a third"),
                // ((1.0.4, the statistics study's tuning) LandBattle.MaxRatio, 4 before.)
                T("Odds", $"Square root of attack over defence, 1:{Num(Core.Sim.LandBattle.MaxRatio)} to {Num(Core.Sim.LandBattle.MaxRatio)}:1"),
                T("Hills, mountains", "Defence x1.3, x1.6"),
                T("Cities", "Defence x1.5 more"),
                T("Armour in hills, mountains, cities", "Attack -20 %, -40 %, -30 %"),
                T("Out of supply", "40 % attack and defence"),
                T("A defender out of organisation", "Falls back up to 3 cells, -3 strength"),
                T("Armour or mechanised taking a cell", "Drives on up to 3 cells"),
                T("Under 5 % strength", "Destroyed"),
                // ((1.0.1 package 5) Pace 0.4 and RecoverShare 2: two of a cell's hours at the front, a cell's twice H2's; ReplaceShare 0.6; a day's
                // rest after an attack (LandBattle.AttackRestHours); (divisions spawned and moved around as in HoI4) spawned at home,
                // by land or by sea to where they are needed: LandBattle.Travel.cs.)
                B("A division at rest gets its organisation back in two cells' hours at the front (about 30 in Korea), in 48 hours in the rear. One that attacked gets none back until a day after its last attack. Replacements take about 15 days from empty in Korea."),
                // ((1.0.4, the statistics study's tuning: no pool, divisions made at a standard rate and sent; the rate slower for red sides
                // across all campaigns) LandBattle.Production.cs.)
                B($"Every side makes new divisions all war, whatever happens to its fronts: the blue side one every {Num(Core.Sim.LandBattle.ProductionDaysBlue)} days, the red side one every {Num(Core.Sim.LandBattle.ProductionDaysRed)}. "
                  + "They are of the side's own countries in turn, in the proportions it started the war with. Each appears on its own country's ground: at the side's most important front if its country holds ground there, otherwise as near to it as it can."),
                B($"Both sides share one ceiling, taken from the larger army at the start: full rate up to {Num(Core.Sim.LandBattle.ProductionFullShare)} times that many living divisions, slower above it, none at {Num(Core.Sim.LandBattle.ProductionCapShare)} times. "
                  + "In the Atlantic campaigns the US REFORGER divisions come on top of it: all of them in the Central Front's first week, straight to that front, and none after."),
                B("A nation with no ground of its own nearby (the Americans in Europe or Korea) starts at its home port and sails from there."),
                // ((1.0.4: both AIs send troops, an empty or new front a priority) LandBattle.Transfers.cs.)
                B($"Divisions then travel to where they are needed: the side's most important front, and before any other a front opened in the last {Num(Core.Sim.LandBattle.NewFrontDays)} days (a landing's too) or one where the enemy stands with none of theirs to face him. "
                  + "The commanders move divisions already at a front to another over land only: only new divisions go by sea."),
                B("Over land they march along their side's ground. Where the sea is in the way they march to the nearest port they hold and sail as a troop convoy to a port near that front, or come ashore over a beachhead of their side's once it is established."),
                B("Troop convoys sail the real sea routes. The enemy sees them as he sees other convoys and can find and sink them, and a sunk convoy's divisions are lost. One whose port falls on the way sails for another port of its side's, or home, where its divisions come ashore."),
                // ((1.0.1 package 5: with an escort, like the old convoy system) Supply.SailTroops, Commander.EscortConvoys.)
                B($"A troop convoy is escorted as the supply convoys used to be: {Num(Core.Sim.Supply.TroopMerchants)} merchants with a frigate of their own at {Num(Core.Sim.Supply.ConvoyKnots)} knots, the frigate sailing home with them. Once {Num(Core.AI.Commander.ConvoyEscortLosses)} of a side's convoys on the same route are hit within {Num(Core.AI.Commander.ConvoyEscortDays)} days, the AI gives each of its convoys sailing that route a warship group of its own as escort, {Num(Core.AI.Commander.MaxConvoyEscorts)} at a time. Your own you escort yourself: right-click the convoy with a group selected."),
                P("A corps is holding, attacking, in reserve, withdrawing or cut off. The plates on the map show it: see Land unit plates.")),
            S("Land unit plates",
                P("Every division, corps and army of the land war stands on the map as a plate. Zoom out and plates merge into corps, armies and fronts where they would overlap; zoom in and they split down to divisions."),
                L("Ours", Sky, "The NATO symbol of its type, a count box for two units or more, and two bars under it: organisation in green over strength."),
                L("The enemy's", Red, "A red NATO diamond with its size in a box beside it, no bars; dashed when only reconnaissance saw it. It shows cut off, nothing else."),
                TH("On our plate", "It means", "", ""),
                T("A white chevron at its end", "Moving"),
                T("A solid triangle on its side", "Attacking, the way it points"),
                T("A hollow triangle at its rear", "Withdrawing"),
                T("An amber strip along the top", "Under attack"),
                T("The count in amber, an amber dot", $"Low supply, under {Num(Core.Sim.FrontCorps.LowSupplyBelow)} %"),
                T("A darker frame", "In reserve"),
                T("Grey and dashed, with the hours", "Cut off, every unit in it"),
                B("A merged plate shows moving, withdrawing and reserve when half its units do, attacking, under attack and low supply when any does."),
                B("Hover a plate for its tooltip and its corps' dashed outline. Click one of ours for its corps' card; an army or front plate zooms the map one step in."),
                // ((1.0.1 package 5, item 11: plates ride on the convoy) UI/Map/ConvoyLayer, Core/Sim/Fronts/SeaPlates.)
                B("Divisions at sea ride on their troop convoy: their plates move along its route with the moving chevron, one plate with the count when zoomed out, side by side when zoomed in, and a thin line ties them to the group escorting them. Hover for its divisions, escort, transports and arrival; click for the convoy. An enemy troop convoy, once identified, shows a red diamond with the size of what it carries over its dot.")),
            S("How the armies fight",
                P("Both sides' armies are run by the computer, by the same rules."),
                B("Stance by strength on the front: careful under 0.6, rush over 1.5, balanced between. A careful side attacks with fresh divisions at odds of 1.5, a rushing one at 0.7."),
                B("A side goes over to holding under 50 % supply, and attacks again from 60 %."),
                B("A quarter of each army stays in reserve. Every 12 hours a pushing front picks an objective within about 8 cells: a capital, a rail hub, a port, an airfield or a city. With no gain in 72 hours it gives it up."),
                B("A bulge with a narrow neck draws a pincer of 4 reserve divisions."),
                B("Divisions move between fronts every 12 hours, and any march takes 12 hours at most, however far: a landing meets the enemy's rear within half a day. Where no division can come, territorials rise at 60 % strength."),
                B("Each capital away from the fronts is guarded by 3 divisions, each big port by 1. A guard within 8 cells of an enemy beachhead, or of a port taken from the sea in the last 2 days, goes for it.")),
            S("Pockets",
                // ((1.0.4, the statistics study's tuning) LandBattle.CutOffHours, 72 before.)
                P($"Cells with no land source and no port of their side are cut off. Their divisions lose a {Num(Core.Sim.LandBattle.CutOffHours)}th of full organisation an hour and surrender at none: "
                  + $"{Num(Core.Sim.LandBattle.CutOffHours)} hours from full, about {Num(0.3 * Core.Sim.LandBattle.CutOffHours)} hours from 30 %."),
                B("Every pocketed division with 30 % organisation or more attacks toward its side's ground within 8 cells, at 40 %. A pocket of 4 or more tries two ways out."),
                B("A way out is given up after 24 hours with no gain. The front outside sends its reserve to meet it."),
                B("Islands and new beachheads never surrender this way."),
                // ((1.0.3, C4) The supply harbour: Core/Sim/Invasions.Harbour.cs.)
                B("A pocket on the coast can be fed from the sea. Right-click a group with landing ships or any replenishment ship (an oiler too): Logistics, Set up a supply harbour."),
                B($"It sails off the nearest such coast and unloads there for {Num(Core.Sim.Invasions.HarbourUnloadHours)} hours; then the pocket lives on "
                  + $"{Num(100 * Core.Sim.LandFronts.BeachShare)} % of the nearest friendly port's lane, as a beachhead does, until the land is lost or a port links up."),
                B($"It costs {Num(Core.Sim.Invasions.HarbourPoints)} points at the order, refunded if the unloading is broken off. One every {Num(Core.Sim.Invasions.HarbourWaitHours)} hours: "
                  + "a harbour broken off and refunded frees the next at once. On the map it has a beachhead's marker, line and box, named SUPPLY HARBOUR. "
                  + "Once it is set up, landing groups can bring troops ashore through it, 8 hours unloading as at a beachhead.")),
            S("Rail and land supply",
                P("A side's cells draw supply from its land sources and its best port, along the rail. A port is worth its lane's quality times its deliveries; a depot of its own side is full supply."),
                B("Land sources differ by campaign and country. Red's own mainland can't be struck: only its rail can be cut. In the Pacific blue has none on the mainland, and Korea lives on its sea lanes."),
                B("One enemy cell on a track cuts it. A strike of weight 200 or more on a junction or depot cuts it for 24 to 48 hours, then it is no target for 72 more; nothing defends a rail node."),
                // ((1.0.1, basesFront option A) The allied bases' own strikes.)
                B("Strike it with a flight's Strike a rail target, or a group's Strike rail. The enemy strikes rail once a day at most; you have no limit. "
                  + "In Career the allied air bases strike it on their own too, once a day for each fleet."),
                B("A named convoy reaching a front's port adds 25 % supply for 72 hours, less for merchants lost."),
                B("A beachhead not yet joined to its side's land lives on 75 % of the nearest friendly port's lane, once its landing ships have unloaded for 8 hours.")),
            S("Taking a port",
                N(1, Tx("guideLift", "Battalions ride in landing ships, each class carrying so many (the Shipyard says).")),
                N(2, Tx("guideLiftIslands", "Select the group and right-click an enemy port, or an island airfield with no port.")),
                N(3, "Invade: any group with a battalion aboard may go; it is greyed only with none."),
                N(4, "50 nm out the base fights: its land units, its ships in port and its field's ready aircraft. Fight it, or Break off."),
                N(5, $"Within 20 nm comes the battle ashore, no sooner than {Num(Core.Sim.Invasions.InvadeHours)} hours after the approach's battle (or after the approach was found undefended): the group waits off the port, and its status says when. "
                     + "Your battalions stand ashore as their nation's vehicles, against the port's batteries, SAM sites and garrison. You command them like your ships."),
                N(6, "The port is yours once every defender is destroyed and some of your landing still stands, with every airfield it supplies on ground you hold. "
                     + $"Defenders ashore are seen only from close by with a clear line of sight, or from the air; in a battle you play, once {Core.Sim.Invasions.LastDefendersKnown} or fewer still stand, their positions are given to you and stay known."),
                TH("Garrison", "Battalions", "", ""),
                T("A port, an island airfield", Num(Core.Data.PortAssaultTables.MinorBattalions)),
                T("A naval base", Num(Core.Data.PortAssaultTables.MajorBattalions)),
                T("A depot", Num(Core.Data.PortAssaultTables.DepotBattalions)),
                B("Gunfire from the landing group and its escorts adds up to 50 %; defenders fight dug in. Auto-resolved, up to 10 ground rounds; if both still stand, the attack stalls. A landing beaten goes in again 2 hours later while battalions are left."),
                B("Divisions of the land war in the port's cell don't fight; when it falls they move to the next cell. With no defender standing it falls with no battle. A captured port keeps 5 % of its stocks."),
                B("Every 5 battalions that survive make a division of the land war, the rest a brigade."),
                Ex("guideExampleInvade")),
            S("Beach landings",
                N(1, "Select a landing group with battalions aboard and right-click an enemy coast, not a cell with an enemy port: Land on this beach. It says the terrain and what you know of the defenders."),
                N(2, "Within 12 nm the contact comes: batteries and SAM sites in reach, enemy ships and aircraft, and the fight ashore."),
                N(3, "Fight it or auto-resolve it, by the rules of a port battle."),
                N(4, "Won, the landing ships unload for 8 hours. Only then is the beachhead set up and supplied: sail away first and it stays unsupplied."),
                TH("Defenders", "Battalions", "", ""),
                T("Plains, hills, mountains", "1, 2, 3"),
                T("On a front line; near a city", "1 more each"),
                T("A division in the cell", "5; a brigade 2"),
                T("At most", "6"),
                B("Every 5 surviving battalions make a division, the rest a brigade. Battalions under 20 % strength are lost."),
                // ((1.0.1 package 7, item 8) Map/OurBeachLayer.)
                B("On the map your beachhead has a blue marker and its box. Once set up, a dashed line runs from the port that feeds it: blue while that port's lane is secure, amber when contested, orange and crossed when it delivers nothing. Joined to your lines by land, the line goes."),
                B("Reinforce the beachhead lands more on your own beachhead with no battle: 8 hours unloading. Every 5 battalions make a division; others top up the weakest by 20 % each."),
                B("Landing ships refill their battalions after 24 hours at a friendly naval base or depot, 48 hours at another port. "
                  + "The selection bar and DETAILS say how many are aboard and when the rest come back (\"0 of 7 · back in 18 h\")."),
                B("The enemy lands on beaches too: see Enemy beachheads.")),
            S("When a port falls",
                P("A base's holder is warned once enemy divisions next to it have odds of 1 or better. It falls 24 hours after the warning at the soonest, once its cell is taken."),
                B("Ships still in port are lost."),
                B("Aircraft fly to a field within ferry range, or are lost."),
                B("The base costs its war will, and any city in its cell counts too."),
                B("A port taken brings its airfield only if the field stands on ground the captor holds.")),
            S("Enemy landings",
                P("The enemy lands on your ports and beaches from a list of its own, then on targets it picks: one big landing at a time, each with its push of the week. "
                  + $"The whole force, landing ships and escorts, is made in one of its ports {Num(Core.AI.EnemyLandings.CreateAheadHours)} hours before it sails, out of your sight: catch it in port or at sea."),
                B($"It brings twice your garrison: {Core.AI.EnemyLandings.GarrisonTimes * Core.Data.PortAssaultTables.MinorBattalions}, {Core.AI.EnemyLandings.GarrisonTimes * Core.Data.PortAssaultTables.MajorBattalions} "
                  + $"or {Core.AI.EnemyLandings.GarrisonTimes * Core.Data.PortAssaultTables.DepotBattalions} battalions against a port or island airfield, a naval base, a depot."),
                B($"Within {Num(Core.Sim.Invasions.InvadeNm)} nm its battalions are ashore and the battle for your port begins: Hold <port>. Unlike yours, it does not wait after the approach's battle. Play it or auto-resolve it. The port falls only when every defender ashore is destroyed; Leave to the garrison lets your land units fight alone."),
                B($"It gives up when thrown back ashore or at sea, after {Core.Sim.Invasions.FruitlessBeachesMost} battles that destroy none of your defenders, or {Num(Core.Sim.Invasions.BeachMostHours)} hours off the port with them standing. "
                  + $"It sails home, and the enemy loses {Num(_campaign.warWill.aiLanding)} war will."),
                B($"A beaten landing comes back once, at least {Num(Core.AI.EnemyLandings.RetryWaitDays)} days later and after another landing, with half again its battalions and {Core.AI.EnemyLandings.RetryEscorts} more escorts. "
                  + $"Beaten again, the enemy gives that place up. A port you have just taken is safe from it for {Num(Core.AI.EnemyLandings.CounterLandingDays)} days."),
                B($"Taken: the base, its airfields and {Num(100 * Core.Sim.Invasions.CaptureStockShare)} % of their stocks. Your ships there put to sea and your squadrons fly to your nearest field."),
                B("It may come ashore on a beach instead (see Enemy beachheads), and a feint or a raid elsewhere often comes first (see Feints and distractions). When peace talks open, its landing turns home."),
                B($"The war's opening landings keep the older rule: once your defences ashore are down, a hold within {Num(Core.Sim.Invasions.InvadeNm)} nm for {Num(Core.Sim.Invasions.InvadeHours)} hours in a row, stopped while your warships are within {Num(Core.Sim.Invasions.InvadeNm)} nm, with a countdown under the base.")),
            S("Enemy beachheads",
                P($"An enemy landing may come ashore on a beach of yours, often where the beach is held at most half as strongly as the port beside it. It brings twice the beach's defenders and, within {Num(Core.Sim.Invasions.BeachNm)} nm, "
                  + "fights the battle for the beach: your coastal garrison and divisions there, batteries, ships and aircraft in reach."),
                B($"Won, its landing ships unload for {Num(Core.Sim.Invasions.BeachUnloadHours)} hours; then it is a beachhead. A big landing's marches on your nearest port on that land, which is warned it is threatened {Num(Core.Sim.FrontOutcomes.WarningHours)} hours before it can fall."),
                L("ENEMY BEACHHEAD", Red, "Its marker on the map once seen: Unloading until..., Pushes for <port> (a dashed line), Holds the beach, or No supply: starving in amber. Click it for its row in Fronts."),
                B($"It lives on {Num(100 * Core.Sim.LandFronts.BeachShare)} % of the lane of the enemy's nearest port. Cut that lane and it starves: its row in Fronts names the port."),
                B($"A small landing's beachhead only holds its ground. Thrown back, a landing goes home and the enemy loses {Num(_campaign.warWill.aiLanding)} war will.")),
            S("Feints and distractions",
                P($"Before each big landing the enemy makes one distraction at least {Num(Core.AI.EnemyLandings.DistractionAwayNm)} nm away, showing itself {Num(Core.AI.EnemyLandings.DistractionLeastHours / 24)} to "
                  + $"{Num(Core.AI.EnemyLandings.DistractionMostHours / 24)} days before the landing comes; in a week with none, one of its own. One at a time, on top of what it already sends at you."),
                L("Small landing", Orange, $"{Core.AI.EnemyLandings.SmallBattalions} battalions on a beach, small port or island airfield, never where your ships lie. Beaten, the enemy loses {Num(_campaign.warWill.aiLanding)} war will."),
                L("Feint", Orange, $"A real landing force that turns home once your fleet comes out within {Num(Core.AI.EnemyLandings.FeintFleetNm)} nm, you have watched it {Num(Core.AI.EnemyLandings.FeintSeenHours)} hours, or {Num(Core.AI.EnemyLandings.FeintTurnNm)} nm out. "
                  + $"Turning costs it nothing; beat it or sink it first, or on its way home, and it costs {Num(_campaign.warWill.aiLanding)}."),
                L("Lane offensive", Orange, $"{Core.AI.EnemyLandings.OffensiveRaiders} raiders and {(Core.AI.EnemyLandings.OffensiveBoats == 1 ? "1 submarine" : Core.AI.EnemyLandings.OffensiveBoats + " submarines")} on one of your lanes for {Num(Core.AI.EnemyLandings.OffensiveLeastDays)} to "
                  + $"{Num(Core.AI.EnemyLandings.OffensiveMostDays)} days, and one raid on a far depot. Never on a peak's day."),
                L("Fleet show", Orange, $"A capital group off your coast for {Num(Core.AI.EnemyLandings.DemonstrationHours)} hours. It fires only in its own defence and sails home once your warships come within {Num(Core.AI.EnemyLandings.DemonstrationChallengeNm)} nm or it is hit."),
                B("A feint reads exactly like a real landing in the warnings. Sail a task force at a distraction and the enemy's ambushes and combined attacks go for that group first.")),
            S("Land strikes",
                P($"Some Admiralty orders strike a site ashore: a named marker on enemy land while its order runs. One strike of weight {Num(Core.Sim.DepotStrikes.MinWeight)} or more finishes it; "
                  + "the SAM sites in reach defend it. The MISSION panel says whether your load would do."),
                TH("Site", "A hit", "", ""),
                Core.Sim.LandSites.Kinds.Select(Site).ToList(),
                TH("Front target", "A hit", "", ""),
                Core.Sim.LandSites.FrontKinds.Select(Site).ToList(),
                B("Front targets come while a land front is being fought, one open at a time, and are withdrawn if the front is won or goes quiet. Rail: see Rail and land supply."),
                B($"An order may also name an enemy airfield, port or depot: fly Strike a base. It is done with the runway out {Num(Core.Sim.Admiralty.RunwayHoursWanted)} hours or more, or one strike of {Num(Core.Sim.DepotStrikes.MinWeight)} or more on a port or depot."),
                B("A SEAL team put ashore knocks out the site its order names.")),
            S("Supporting a front",
                P("Your aircraft can fly over a land front being fought and weaken the enemy there. Air support comes as an Admiralty order or as a phase of Front support."),
                F(("Air support order", Amber), ("AIR OPS: FRONT SUPPORT", Sky), ("Flies each day", Blue), ("Enemy weakened", Green)),
                L("Air support", Sky, $"With the order running, in AIR OPS pick a squadron with a strike loadout, press FRONT SUPPORT and choose the front, once. Done after {Core.Sim.Admiralty.AirDaysNeeded} days on which aircraft reached the front, within 5 days."),
                B($"{Core.Sim.FrontEffects.AirFull} strike aircraft take {Num(100 * Core.Sim.FrontEffects.AirMost)} % off the enemy's attack and defence there; fewer count pro rata, so 4 take {Num(100 * Core.Sim.FrontEffects.AirShare(4))} %. Squadrons add up to {Core.Sim.FrontEffects.AirFull}, and a day's flight counts for 24 hours."),
                B("Each day the squadron takes off by itself, bombs for 20 minutes and comes home to re-arm. It costs jet fuel and any aircraft lost, no bombs from the stocks."),
                B("Enemy fighters can meet it on the way, and ground fire takes about 1 aircraft in 25 a sortie. The enemy's own air doesn't support its fronts."),
                B("Only the aircraft it flies are held for the front: the rest of that type fly anything else, from AIR OPS or for the base commander. The type is offered no battle. Recall in AIR OPS ends it; RTB on one flight brings only that flight home."),
                B("It also ends when the order does, when the front is won or quiet, or when its field or carrier is lost or out of reach. A day missed costs only the day."),
                L("Front support", Amber, "An operation: cut the rail feeding the front, then air support; air support alone where no junction would starve anything. Plan it from PLAN OPERATION; the staff offers it when your line has gone back two days running."),
                B("Each target is picked as its phase begins. None left, or out of reach: that phase is dropped at no cost and the operation goes on."),
                B("A Front support operation can't be handed to a commander: the squadron is yours to put on.")),
        };

        // --- Supply ------------------------------------------------------------------------------------------

        private List<GuideSection> SupplySections() => new List<GuideSection>
        {
            S("Depots",
                F(("Depot makes", Green), ("Sea lane carries", Blue), ("Base stocks", Green), ("Ships rearm in port", Blue)),
                Sym(Depot, Blue, "Depots", DepotsText()),
                B("Each depot makes 2 % a day of everything its side's bases should hold, its own fixed share, and keeps up to 10 days of it. Lose one and your side makes that much less."),
                B("At the start a depot is full; other bases hold 30 to 60 % of their full stock."),
                B("A strike of weight 200 or more on a depot cuts what its lanes carry by 25 % for 48 hours, 75 % at most."),
                B("Airfields with a port draw from it every hour, up to 10 % of their full stock of each item.")),
            S("What a base holds",
                P("What a base should hold is its full stock; Logistics, Bases shows how full each one is."),
                TH("Base", "Should hold", "", ""),
                T("Naval base", "20,000 t of ship fuel; a load of each ship type its side sails, 3 for each ship based there"),
                T("Port", "5,000 t; a load of each type of its nation and its allies within 1,000 nm"),
                T("Airfield", "500 t of jet fuel; 5 sorties of each loadout of its aircraft"),
                B("Naval bases and ports keep half those weapons: a few hard fights empty one, and only the lanes fill it again. A naval base keeps a whole magazine of each of its side's carrier types."),
                B("Ships refuel and rearm from the stocks of the port they lie in, aircraft from their field's.")),
            S("Sea lanes",
                // (The chain as it works: ports and airfields from their fleet's base, the fleet base from its depot.)
                P("Each side's sea lanes carry fuel, weapons and troops in a chain: each fleet's base draws from its depot, and the ports and airfields in the fleet's sectors draw from the fleet's base. No ships sail them on the map: a lane's quality measures what gets through. Both sides' lanes are shown."),
                B("A port or airfield always draws from its fleet's base, never straight from a depot. To feed it from another place, move the fleet's base: Admiralty, Command, select the fleet, FLEET BASE (in Career, a fleet in your command)."),
                B("A fleet base that is not a depot itself can be fed from another depot of yours: Logistics, Bases, its Source row."),
                TH("What", "Figure", "", ""),
                T("A segment", "About 100 nm"),
                T("Lanes sharing water", "Within 25 nm, they share a trunk"),
                T("The corridor", "50 nm either side"),
                T("A delivery", "Every 5 to 7 hours, times the lane's quality"),
                T("A fleet base's depot changed", "First delivery 48 hours later"),
                // ((1.0.1, game master takeover, package 6, row 52) The enemy's a quarter: LaneTraffic.EnemyTrafficShare.)
                T("Traffic in a battle near a lane", "25 to 50 % chance of 2 to 4 merchants (the enemy's: 6 to 12 %)"),
                B("A delivery brings what the base lacks, as far as the depot can spare and the merchants can carry. What quality holds back stays at the depot."),
                B("Lane traffic sunk in a battle costs 2 % of the need a merchant, and no war will."),
                E("Example", "Enemy submarines work a lane to one of your ports. Its quality falls 4 points an hour, so the port receives less; each sinking keeps the lane down for a week.")),
            S("Lane quality",
                P("A lane is as good as its weakest segment. Each segment moves 4 points an hour towards its target: 100, less its threats as its side knows them, plus its protection."),
                TH("Threat", "Points", "Protection", "Points"),
                T("A known submarine", "30", "A warship group in the corridor", "10"),
                T("A known surface group", "40", "Cover a lane", "up to 50"),
                T("An enemy airfield within 200 nm", "20", "Escorts", "cut the rest 30 or 60 %"),
                T("Each sinking, for 7 days", "5", "", ""),
                L("Secure", Blue, "70 % and over."),
                L("Contested", Amber, "30 to 70 %."),
                L("Interdicted", Orange, $"Under 30 %. Each such lane costs its side {Num(_campaign.warWill.lanePerDay)} war will a day: a choke point on shared water counts once, however many lanes run through it.")),
            S("Escorts on lanes",
                P("Every 6 hours (00, 06, 12 and 18Z) each enemy submarine or warship group in a lane's corridor attacks its nearest segment, seen or not. It fires nothing, takes no harm, and becomes a datum."),
                TH("Escorts", "Points a day", "A full attack sinks", ""),
                // ((1.0.3, d23-laneinterdict: a quarter) LaneFlow.AttackShareOf.)
                T("None", "0", "0.125 % of the need"),
                T("Light", "2", "0.0625 %"),
                T("Strong", "5", "0.025 %"),
                // ((1.0.3, B13) A level picked is previewed; the lane's Set applies and pays it.)
                B("Set them in Logistics, Sea lanes: pick a level, then Set. They are paid at midnight; raising them pays today's difference when you Set. Short of points, the dearest drop a step."),
                B("On shared water the best level of the lanes through it counts."),
                B("Cover a lane, a task force's or a flight's mission, cancels up to 50 of a segment's threat. Warships near a lane count for it even without a mission."),
                B("In Career, lanes into sectors outside your post are escorted by their commanders at no cost."),
                // ((1.0.1, game master takeover, package 6, row 47) Commander.FreeEscorts.)
                B("The enemy's escorts cost it nothing: Light on a lane you have cut for 12 hours, none again once it has been secure for 48 hours, never Strong."),
                // ((1.0.1 rq-lanes, players: "how do I hurt the enemy's lanes?") The same rules from the attacker's side: LaneAttrition, Lanes.)
                B($"The enemy's lanes suffer the same way: keep a submarine or a warship group within 50 nm of one and every 6 hours it attacks the nearest stretch, sinking his tonnage and lowering that stretch's quality for 7 days, at no risk but that he then knows where it is. Your airfields within 200 nm lower it too, and a lane of his under 30 % costs him {Num(_campaign.warWill.lanePerDay)} war will a day.")),
            S("Merchant tonnage",
                P("Your merchants are one pool shared by every lane. Its need is what carries a day's production over each lane's round trip. You start with the campaign's share of the need, the enemy with all of it."),
                _campaign.sides.FirstOrDefault(s => s.id == _player) is SideDefinition mine && mine.merchantPool > 0 ? B($"Here your side starts at {Num(mine.merchantPool * 100)} %.") : null,
                B("Ships sunk shrink it. It regrows 1 % of the need a day, up to the need."),
                B("Strain is what the lanes ask over what the pool can carry: amber from 80 %, red over 100 %. Past it each delivery carries less."),
                // ((1.0.4: the allied campaign buys tonnage back often, +5 % every 6 h to 100 %) AI/AlliedWar.CharterTonnage.)
                B("Buy tonnage, in Logistics, Depots, adds 5 % of the need for 60 points. In Career only the theatre post buys it: "
                  + $"below it your theatre commander charters 5 % of the need every {Num(Core.AI.AlliedWar.TonnageEveryHours)} hours, free, while the fleet is under the need."),
                // ((1.0.1, game master takeover, package 6, row 48) LaneFlow.TopUp.)
                B("When the enemy's strain stays red for 48 hours, its merchant fleet gains 5 % of its need, free, and again each day it stays red.")),
            S("Supply priority",
                L("High", Red, "Three shares of what the lanes bring."),
                L("Medium", Amber, "Two shares."),
                L("Low", Grey, "One share."),
                P("A base's Weapons and Fuel limits, 0 to 100 %, say how full it is kept."),
                Ex("guideExampleSupply")),
            S("The Logistics window",
                P("Logistics on the left strip, SUPPLY on the top bar."),
                L("Sea lanes", Grey, "Every lane: its quality, what threatens it, its escorts."),
                L("Bases", Grey, "Every base of yours: how full it is, fuel and weapons, when its next delivery comes, ships and aircraft there, its priority and where it draws from. "
                                 + "Deliveries: the next one, the last three, what raids and threats held back (it stays at the depot) and what sinkings cost the merchant fleet."),
                L("Depots", Grey, "What each depot makes, and the merchant pool: its tonnage, its strain, Buy tonnage."),
                L("Airlifts", Grey, "Each depot's transports, and the bases they can fly to."),
                L("Fleet needs", Grey, "Fuel and rounds your ships need to be full again.")),
            S("Named convoys",
                B("Routine supply needs no ships on the map. Only named convoys sail, from the Admiralty's orders, and troop convoys carrying divisions (see Corps and divisions). Named convoys show as dots; your troop convoys as the plates of the divisions aboard (see Land unit plates)."),
                B("In battle the merchants keep together with their escort, which takes the anti-submarine station: escort them through dangerous waters."),
                B("A convoy and its escort hear no submarines: only warships, submarines and ASW aircraft find them."),
                B($"A named convoy that loses half its merchants costs its side {Num(_campaign.warWill.convoy)} war will. One reaching a front's port adds 25 % to its supply for 72 hours."),
                B("Enemy merchants are worth half their value, less again for each further convoy hit within a day."),
                B("In Career, convoys from a sector post up.")),
            S("Airlifts",
                F(("Order it", Blue), ("Transports load", Grey), ("Fly in", Sky), ("Stocks", Green)),
                P("Each depot keeps a flight of four transports. On your order (Logistics, Airlifts) it flies munitions and jet fuel, free, to a base of yours with an airfield in reach that lacks them."),
                B("In reach: a round trip, or one way to a field that can refuel them. The load is what the depot and its airfield can spare, half an aircraft's payload at least. One airlift at a time per base."),
                // ((Airlifts hop between bases as rebasing does) Sim/Airlift.WayTo, Rebases.HopsFrom.)
                // ((Airlifts supply the port attached to the airbase as well) Airlift.Share.)
                B("An airfield and its port are served together: the load is what both lack, shared out on arrival by what each is short of."),
                B("Farther, they hop as a rebase does: through fields of yours with jet fuel for them, an hour refuelling at each, and home the same way; a last stop close enough to fly back from on their own fuel comes first. The Airlifts list shows the way (\"via Greenwood, Keflavik\")."),
                B("Lost transports aren't replaced: a flight of four more costs 80 points. In Career only the theatre post buys one.")),
        };

        // --- Intelligence ------------------------------------------------------------------------------------

        private List<GuideSection> IntelSections() => new List<GuideSection>
        {
            S("The fog of war",
                P("You see only what your sensors find. Groups at sea, flights in the air and bases sweep every 4 minutes; groups in port see nothing and aren't seen."),
                L("In sight", Green, "Seen in the last 5 minutes: shown where it is."),
                L("Lost", Amber, "Shown where last seen, fading as it ages."),
                L("Forgotten", Grey, "Not seen for 12 hours (aircraft: 1 hour), or its last spot looked at closely and found empty: gone from the map."),
                P("A contact is identified, its name and ships, inside its sensor's firm band. Once identified it stays identified."),
                B("A missile salvo shows you its shooter: a circle round a submarine's launch point, or a bearing from where a surface group's missiles struck, kept 6 hours."),
                B("After a battle you played, each enemy group your side tracked there and still afloat is a contact where it is, identified if it was in the battle."),
                B($"A team you put ashore (a SEAL insertion) watches every port, airfield and division within {Num(Core.Sim.Admiralty.SealReconNm)} nm for {Num(Core.Sim.Admiralty.SealReconDays)} days; ships at sea stay unseen.")),
            S("Contacts and their age",
                TH("Age", "Ship or submarine", "Aircraft", ""),
                T("Fresh", "Under 30 min", "Under 5 min"),
                T("Stale", "30 min to 2 h", "5 to 20 min"),
                T("Old", "From 2 h", "20 to 60 min"),
                B("CONTACTS calls a contact UNCONFIRMED after 2 hours unseen."),
                B("A track, course and speed, takes 10 minutes for a ship and 30 for an aircraft, and is lost after 2 hours. The Reckoning arrows layer runs the last track on."),
                B("Your side's commanders act only on firm contacts: they ignore datums, ESM cones and report areas.")),
            S("Who sees how far",
                P("Your ships and aircraft see by their real radars and eyes. A radar's reach is the edge of the fog, but a contact is firm only within 30 % of it; beyond, it is a datum: a wedge 7.5° each side, no identity, no count."),
                B("Eyes are firm all their range and identify within half of it. A low flyer gives a ship's or base's radar no datum: it is seen only inside the firm band, cut to half by sea clutter."),
                B("Land between a ship's or base's radar and its target blocks it, and the ship's ESM. Eyes, sonar and aircraft are not blocked."),
                TH("Fixed ranges", "Surface", "Air", "Submarines"),
                T("A base", "100 nm", "200 nm; 250 with a radar standing", "—"),
                T("A base, radar site struck (48 h)", "100 nm", "50 nm", "—"),
                T("A carrier's air group", "200, firm 60", "200, firm 60", ""),
                T("ASW ships, carrier groups, ASW aircraft", "", "", "50 nm"),
                T("Other warships, submarines", "", "", "20 nm"),
                B("Bases see firm all the way. Submarines are found only by sonar; convoys never find them. A submarine replenishing is surfaced and seen as a ship.")),
            S("Reports",
                P("Intelligence sends graded reports, A1 to F6: a group at sea, a port or airfield, the enemy's intentions, or a commander's dossier. About 2.5 a day, more when enemy groups sail, 6 at most. Their areas stay 12 hours."),
                TH("Grade", "Wrong", "Area radius", ""),
                T("A1, B2", "2 %, 5 %", "25, 40 nm"),
                T("C3, D4", "25 %, 45 %", "60, 90 nm"),
                T("E5, F6", "55 %, 65 %", "120, 150 nm"),
                B("The worse of the letter and the number counts: an A3 report is read as C3. Low grades are shown as unverified."),
                B("The Admiralty's own intelligence orders come from your sensors, agents, satellites, SOSUS and signals; about one in seven is wrong, never one from your sensors."),
                B($"Battles may reveal an enemy admiral's traits for his dossier: some shape his choices, none his strength (see The enemy). About {Num(100 * Core.Intel.IntelReports.NamedShare)} % of true reports on a group whose admiral you have met name him; a wrong one never names anyone."),
                B("Warnings of the enemy's pushes and landings carry a red WARNING tag: see Landing warnings."),
                E("Example", Tx("guideExampleIntel", "\"A satellite pass at 0456Z shows about 9 surface ships 127 nm from the coast\": the red circle on the map is that area, not a firm position."))),
            S("Landing warnings",
                P($"Each enemy landing, a feint or a small one too, is warned of or not, decided once by the difficulty: {Warned(Core.State.Difficulty.Easy)} on Easy, {Warned(Core.State.Difficulty.Normal)} on Normal, "
                  + $"{Warned(Core.State.Difficulty.Hard)} on Hard. A feint reads exactly like a real landing."),
                L("Landing warning", Amber, $"A warned landing: one graded report when its force is made ready in port, {Num(Core.AI.EnemyLandings.CreateAheadHours)} hours before it sails. "
                  + "It may be vague or name the wrong port or beach. The Admiralty's offer to defend the place it names comes with it."),
                L("Landing imminent", Red, $"For a landing the enemy plans during the war, warned or not, this report always comes {Num(Core.Intel.IntelReports.ImminentHours)} hours before, "
                  + "and names the right port or beach. An unwarned landing brings nothing before it."),
                L("Warning", Amber, $"The enemy's push of the week, when warned (the same odds): about {Num(Core.AI.Rhythm.WarnAheadHours)} hours ahead, naming only a sea area, maybe the wrong one; no circle, no group."),
                B("Every warning stops a fast-forward and has a red WARNING tag in Intelligence, REPORTS. In Career a warning about a place outside your command is a plain line in Messages."),
                B("While a cable tap is live a warned landing's reports are top grade; the tap doesn't reveal an unwarned one early: see Rescues and the cable tap."),
                B($"The war's opening landings are warned by stages instead: gathering in port {Num(100 * Core.Intel.IntelReports.LandingChances[0])} %, sailed {Num(100 * Core.Intel.IntelReports.LandingChances[1])} %, "
                  + $"within {Num(Core.Intel.IntelReports.ImminentHours)} hours {Num(100 * Core.Intel.IntelReports.LandingChances[2])} %. Each is graded and may name the wrong port.")),
            S("Satellites",
                TH("Satellite", "Sees", "Swath", ""),
                T("KH-11", "A camera: daylight, no heavy cloud", "200 nm"),
                T("RORSAT", "Radar", "150 nm"),
                T("EORSAT", "ELINT: radiating groups only", "400 nm"),
                P("Each side has about 2 useful passes a day over the theatre. Intelligence, SATELLITES lists yours and warns of the enemy's; the Satellite passes layer draws them."),
                B("SATELLITES draws the chosen passes on a small globe centred on the theatre, each along its orbit from rim to rim: strong over the theatre, the part that reports, faint beyond it. Click a pass in the list to draw it in orange."),
                B("Your pass makes every enemy group under its swath a firm contact, identified but not by ELINT. Bases under it are brought up to date: radar counts ships in port, ELINT radar sites."),
                B("The enemy's passes are shown to you as a warning; the enemy needs no satellite to know where your groups are.")),
            S("ESM and EMCON",
                P("ESM hears a radar at 1.5 times that radar's reach, 600 nm at most: a group with its radars on is heard long before it sees. A heard group not held firm is a cone from the listener. Only your side listens."),
                L("Full", Amber, "Everything on: your side's standing order unless you change it in Options, Battles."),
                L("Off", Green, "The group's radars are off on the map. Eyes, ESM, sonar and a carrier's air group still see. Its contact ring is halved."),
                B("The enemy knows where your groups are whatever their radars do: EMCON Off on the map hides nothing from it, and only costs you your radars."),
                P("Set it in MISSION for a group. It works on the campaign map only: in a battle you run your own radars.")),
            S("The Intelligence window",
                L("CONTACTS", Sky, "Every enemy group you know of, where and how fresh."),
                L("REPORTS", Sky, "What the sources sent, and how far to trust it. Warnings carry a red WARNING tag; tick Warnings under Show for them alone."),
                L("SATELLITES", Sky, "The passes to come, yours and the enemy's."),
                L("ORDER OF BATTLE", Sky, "What you know of the enemy's forces, its bases as last seen, and a dossier on each commander you have met; one lost with his flagship is marked LOST."),
                P($"Of an enemy base you see its land units while a group or flight of yours is within {Num(Core.Sim.Invasions.LookNm)} nm, its ships in port and aircraft only while a flight is within {Num(Core.Sim.Invasions.ReconNm)} nm, "
                  + "or while a team you put ashore watches it. Each part is kept as last seen, with its time; a runway you put out shows too."),
                B("Show centres the map on a line.")),
        };

        // --- Winning the war ---------------------------------------------------------------------------------

        private List<GuideSection> WarSections()
        {
            WarWillDefinition w = _campaign.warWill;
            string mine = Num(WillStart(_player)), theirs = EnemySide() is SideDefinition enemy ? Num(WillStart(enemy.id)) : mine;
            return new List<GuideSection>
            {
                S("War will",
                    P($"Each side has a war will from 0 to {Num(WillTop)}, the rope on the top bar, ours blue, theirs red. Here your side starts at {mine}, the enemy at {theirs}. Victory shows what moved it."),
                    TH("What happens", "Your side", "", ""),
                    T("Base lost: key, major, minor", $"-{Num(w.keyBase)}, -{Num(w.majorBase)}, -{Num(w.minorBase)}"),
                    T("Your own base retaken", $"+{Num(w.keyRetaken)}, +{Num(w.majorRetaken)}, +{Num(w.minorRetaken)}"),
                    T("Carrier sunk", $"-{Num(w.carrier)}"),
                    T("Capital ship (20,000 t or more) sunk", $"-{Num(w.capitalShip)}"),
                    T("Nuclear submarine sunk", $"-{Num(w.nuclearSubmarine)}"),
                    T("Other warship, submarine sunk", $"-{Num(w.warship)}, -{Num(w.submarine)}"),
                    T($"Every {w.aircraftPerPoint} aircraft lost", "-1"),
                    T("Named convoy losing half its merchants", $"-{Num(w.convoy)}; merchants alone nothing"),
                    // ((1.0.4: the war will penalty for a failed operation removed or lessened when the AI ran it)
                    // WarWill.Operation's `handed`.)
                    T("Operation or war-plan objective done, failed", $"+{Num(w.operation)}, -{Num(w.operation)}; an operation failed in a commander's hands -{Num(w.operationHandedFailed)}"),
                    T("Enemy landing beaten, or a feint caught", $"the enemy -{Num(w.aiLanding)}"),
                    T("A ministry or broadcaster struck", $"the enemy -{Num(Core.Sim.LandSites.MinistryWill)}"),
                    T("Airliner shot down", $"-{Num(w.airliner)} to the side that fired"),
                    // ((1.0.1 package 5, item 14) Battles.NeutralShipsSunk: shares of an airliner's.)
                    T("Neutral merchant, fishing boat sunk", $"-{Num(w.airliner * Core.Sim.Battles.NeutralMerchantShare)}, -{Num(w.airliner * Core.Sim.Battles.NeutralFishingShare)} to the side that sank it"),
                    T("Each lane under 30 %", $"-{Num(w.lanePerDay)} a day; a stretch lanes share counts once"),
                    T("Crews adrift after a battle", $"+{Num(Core.Sim.Rescues.OwnCrewWill)} rescued, +{Num(Core.Sim.Rescues.CapturedCrewWill)} an enemy crew captured, -{Num(Core.Sim.Rescues.LeftCrewWill)} left where the enemy holds the sea"),
                    T("An enemy commander captured", $"+{Num(Core.Sim.Rescues.CommanderWill)}"),
                    T("A Media personality of yours wins with a capital ship", "+1"),
                    T("Weariness", $"-{Num(w.wearinessPerDay)} a day; -{Num(w.wearinessPerDay * w.behindFactor)} when {Num(w.behindBy)} behind, a gap at the start not counted"),
                    // ((1.0.4, the statistics study's tuning) WarWill.LossFactor, WarWill.OwnCommandLosses.)
                    B($"Ships and aircraft lost cost a side more or less by the difficulty (see Difficulty). In Career the losses of a battle your own command fights count {Num(Core.Sim.WarWill.OwnCommandLosses)} times, both sides'."),
                    B("Cities and fronts: see The land war. Bases the enemy held at the start cost nothing."),
                    B("A change of 3 or more is told at once; smaller ones are gathered until they reach 3.")),
                S("Peace talks",
                    L(Num(WillPressure), Amber, "Pressure: you are told once, and the clock stops."),
                    L(Num(WillTalks), Orange, $"Talks. The side {Num(w.termsLead)} or more ahead may end the war on terms; otherwise an armistice is offered. Offers come again every {Num(w.offerEveryDays)} days."),
                    L("0", Red, "Collapse: the other side's decisive victory."),
                    P("OFFER TERMS on the top bar makes your offer. The enemy's terms, or an armistice, come as a paper to answer."),
                    B("Terms give a marginal result, collapse a decisive one. Another kind of offer comes 12 hours after the last at the soonest; one whose situation changed is withdrawn."),
                    B($"A side {Num(w.behindBy)} behind (a gap it started with not counted) wearies at {Num(w.wearinessPerDay * w.behindFactor)} a day, the other at {Num(w.wearinessPerDay)}: a lead held long enough brings the talks by itself.")),
                S("How the war ends",
                    // ((1.0.1 package 5: the conquest ending removed, as it is out of the player's hands) No conquest ending.
                    // The campaigns' "guideVictory" text line is back in campaign.json (1.0.1 package 7, "restore") but read nowhere:
                    // it describes the old conquest ending and is kept for the record.)
                    L("Decisive", Green, "Collapse, or the land war's end."),
                    L("Marginal", Amber, "Terms."),
                    L("Draw", Grey, "Armistice."),
                    B("Taking every enemy base does not end the war by itself: each costs him war will. A port taken brings every airfield it supplies on ground you hold."),
                    LandEnds().Count > 0 ? P("The land war ends it too, checked every hour:") : null,
                    LandEnds(),
                    E("A road to victory", Tx("guideRoad", "Hold your own bases, then take the enemy's one by one, the nearest first.")),
                    P("The meters then freeze, and you may play on.")),
                S("The Victory window",
                    I(Cup, White, "Victory", "Objectives, Losses, Kills, Honours and Battles (the war-will card on the top bar)."),
                    // ((1.0.1 package 5: no conquest ending) The tab as the new rules show it (VictoryPanelViewModel.WarWillHeader).)
                    B("Objectives: both sides' war will, what moved it in the last 24 hours, and how near the talks are."),
                    B("Losses, Kills and Honours keep the war unit by unit: what you lost, when and where; each enemy unit destroyed as your reports knew it, and who got the credit; your ships, squadrons and wings ranked by kills."),
                    B("A ship built under the name of one sunk starts afresh; the sunk one stays in the record."),
                    P("When the war is decided, a Victory or Defeat panel comes up with the war in figures. The campaign may go on after it.")),
                S("The enemy",
                    PT("guideEnemy"),
                    // ((1.0.1, game master takeover, packages 4 and 6) The thin sweep (Intel/Knowledge.Thin) and no pay (Sim/Economy.Pays).)
                    P("The enemy is run as one opponent there for your game, not as an equal. When it plans it knows where all your groups are, submarines included. "
                      + "In a battle it knows where your ships and aircraft are; your submarines its sensors still have to find. "
                      + "It buys and builds nothing and earns no points: what it sends follows what you do."),
                    B($"In each sea region it sends against you a share of your strength at sea there, drawn each day: {Band(Core.State.Difficulty.Normal)} on Normal (see Difficulty), never more than the top of it at one group. "
                      + $"A submarine group of yours counts {Num(Core.AI.Rhythm.SubmarineWeight)} times, ships in port nothing. "
                      // ((1.0.4, the statistics study's tuning: the submarines' arrivals in open ocean cut again, to 1/4)
                      // Rhythm.MostEverydayArrivals over EverydayClockHours, Rhythm.OpenOceanTurn.)
                      + $"At most {Num(Core.AI.Rhythm.MostEverydayArrivals)} new group a region comes for it in {Num(Core.AI.Rhythm.EverydayClockHours)} hours; "
                      + $"in open ocean, where it has no port, only submarines, on one call in {Num(System.Math.Round(1 / Core.AI.Rhythm.OpenOceanEverydayShare))}."),
                    // ((1.0.1 package 7: the game master's engagements fewer the further they are from port, on a steep drop) AI/RhythmFar.)
                    B($"Far from its ports it sends less: a group of yours more than {Num(Core.AI.Rhythm.FarFullNm)} nm from its nearest supplied naval base counts for less, down to a quarter at {Num(Core.AI.Rhythm.FarLeastNm)} nm and beyond, "
                      + "for its share, its counter-moves and its peaks. It still defends its bases and meets your landings in full."),
                    // ((1.0.1, game master takeover, package 3) Idle groups home, patrol craft only near you.)
                    B($"New groups come at least {Num(Core.AI.Cast.ArriveClearNm)} nm from your units, where you are not looking, or in a port you can't see into. Groups it has no use for leave quietly. Its lost aircraft come back to its fields after a while. "
                      + $"Its groups with nothing to do at sea go home; its patrol craft put out only while a group of yours is within {Num(Core.AI.Commander.ThreatNm)} nm of their base."),
                    // ((1.0.1 package 5, items 19 and 21: by difficulty 1.2 / 1.5 / 1.8; take over at once) AI/RhythmCap, Cast.TakeOver.)
                    B($"Its fleet follows the size of yours: its warships afloat stay at or below {Num(NormalPace.Cap)} times your side's on Normal (see Difficulty), in port or at sea, convoys left out. "
                      // ((1.0.1 package 6: submarines held to their own share, at most a quarter of its warships) AI/RhythmCap.)
                      + $"Over that it brings nothing new and takes up to {Core.AI.Rhythm.MostTrimsPerPlan} groups each half hour off the map where you can't see them, submarines first past a quarter of its warships. It runs its side from the first half hour of the war."),
                    // ((1.0.1 package 6: aircraft managed the same way, removed and spawned like ships; airfields only) AI/RhythmAirCap.)
                    B($"Its air force the same: its aircraft at airfields stay at or below {Num(NormalPace.Cap)} times your side's, carrier air wings and depot airlift fleets left out. Lost ones come back only within that; "
                      + $"over it, up to {Core.AI.Rhythm.MostAirTrimsPerPlan} squadrons each half hour leave from airfields you haven't looked at in the last {Num(Core.AI.Cast.LookedHours)} hours. "
                      // ((1.0.3: all three) Rhythm.AirLeave.)
                      + $"Aircraft it brought that sit unused for {Num(NormalPace.BackHours)} hours on Normal leave the same way."),
                    // ((1.0.3: the game master spawns what it needs; all three) The day's own raid too.)
                    B($"A raid on your ships (its spotter and escort with it), fighters over its own ships or fields, or a patrol search, that none of its own aircraft can fly may bring aircraft that can, within its share: "
                      + $"ready at an airfield you haven't looked at, or in the air on their way from it, unseen since take-off and {Num(Core.AI.Cast.ArriveClearNm)} nm from your units. Escorts come from the airfield."),
                    B($"About every {Num(NormalPace.PeakEveryDays)} days on Normal it peaks: {Num(NormalPace.PeakFactor)} times the share for {Num(Core.AI.Rhythm.PeakHours)} hours where your strongest force at sea is "
                      + $"(after {Num(Core.AI.Rhythm.DoorstepHours / 24)} days with nothing of yours at sea, at the port where most of your warships lie: see Raids on your bases), sooner after an offensive of yours or two days without a battle. Beat it in a region and nothing new comes at you there for a while."),
                    // ((1.0.4: capitals and peaks are the AI pushing back; submarines never part of a peak, 800 cut to 500 nm; capitals for peaks
                    // only; a capital is a natural priority target for the player and doesn't just retire)
                    // Rhythm.PeakCapital, Commander.PeakCapitalFromPort, Rhythm.NoPeakSubmarines, Rhythm.CapitalStays.)
                    B($"A peak is its push-back in that one sea region: it brings one capital group (a carrier, battleship or large cruiser with at least two escorts) for your strongest surface group there, "
                      + $"from a port within {Num(Core.AI.Rhythm.PeakCapitalPortNm)} nm or new, and no submarines. "
                      + "Its capital groups sail for peaks only (landings and base defence aside); once out, one stays at sea for further tasks until it is beaten or needs a port."),
                    B("It answers your kind of force and your last move, may wait ahead on a course you hold, attacks one task force from several sides at once, and strikes back at what struck its bases."),
                    // ((1.0.1, game master takeover, package 5) StrikeOrder, the shared land strike, the defence raid a day a base, the field sorties.)
                    B("It raids your groups at sea with 2 to 8 anti-ship aircraft, fighters escorting where they reach, and only with a spotter holding the target (an aircraft or a shadowing group); your bases need none. A group worth less than 3 middling ships isn't worth a raid. "
                      + "Its raids go first at your landing force, then where it peaks, then where its share at you is shortest, never into a region gone quiet after you beat it there."),
                    B($"One raid a day at warship groups, one at convoys and one at your bases or rail, each at its own time of day and a target once in 24 hours; two of each in a peak's region, and up to {Core.AI.Rhythm.CounterRaidsPerDay} more a day to strike back. "
                      + "Raids at a group of yours within 100 nm of one of its bases don't count, but fly once a day for each base. A raid that has fought a battle goes home after it."),
                    B("Its carriers fly raids from the deck where its airfields don't reach, sending their own search aircraft first; a Kiev raids only a group something else holds. It flies no tankers. "
                      + "Its airfields near a battle send anti-ship aircraft for what its own ships there can't match, none into a battle of its attack from several sides."),
                    B("It lands on your ports and beaches, with feints and small landings elsewhere: see Enemy landings. A surprise submarine may strike a task force: see The surprise submarine. Its aircraft never make contact with your submarines."),
                    B("Its admirals' traits shape its choices, never its strength: a bold one flies more air raids, a careful one waits ahead of you instead of attacking at once, a submariner sends submarines. His dossier says which. "
                      // ((1.0.1, game master takeover, package 6, row 57) Commander.StyleRank.)
                      + "They also pick which group goes: a bold commander's first, a careful one's last and only under its fighters while another can go.")),
                S("Difficulty",
                    P("Easy, Normal or Hard is chosen on the start screen and holds for the whole campaign. It sets your starting points, how hard the enemy pushes and what losses cost in war will; the enemy's ships and their chances in a battle are the same on all three."),
                    TH("", "Easy", "Normal", "Hard"),
                    T("Your starting points (Theatre Commander)", "x1.5", "x1", "x0.75"),
                    // ((1.0.4, the statistics study's tuning) WarWill.LossFactor.)
                    T("War will your side loses for ships and aircraft lost", "x0.75", "x1", "x1.25"),
                    T("War will the enemy loses for its own", "x1.25", "x1", "x0.75"),
                    PaceRow("The enemy's daily share of your strength at sea", p => $"{Num(100 * p.Low)}-{Num(100 * p.High)} %"),
                    PaceRow("Its warships afloat, and its aircraft at airfields, at most, times your side's", p => $"x{Num(p.Cap)}"),
                    PaceRow("A peak: the share times, every", p => $"x{Num(p.PeakFactor)}, {Num(p.PeakEveryDays)} days"),
                    PaceRow("Landings and pushes warned of", p => $"{Num(100 * p.Warned)} %"),
                    PaceRow("Quiet after you beat it in a region", p => $"{Num(p.BackHours)} h"),
                    PaceRow("Its counter-moves: the right kind, an ambush, an attack from several sides",p => $"1 in {Num(1 / p.Counter)}"),
                    PaceRow("A surprise submarine, a day for each task force in its waters", p => $"1 in {Num(1 / p.HiddenSub)}"),
                    T("In Career, help sent to you unasked when outmatched", $"1 in {Num(1 / Core.AI.AlliedWar.HelpShare(Core.State.Difficulty.Easy))}",
                      $"1 in {Num(1 / Core.AI.AlliedWar.HelpShare(Core.State.Difficulty.Normal))}", $"1 in {Num(1 / Core.AI.AlliedWar.HelpShare(Core.State.Difficulty.Hard))}"),
                    B("A Career start has the points its setup left. The tutorial has no choice: once its enemy stirs, it plays on Easy.")),
            };
        }
    }
}

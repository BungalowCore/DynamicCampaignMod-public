using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // A briefing as the game writes its own (its campaign missions' BriefingText: a message header, then numbered
    // sections): From, To, Info, SUBJ and a date-time group, then sections of numbered lines. Laid out on paper by
    // BriefingPaper, on the deployment screen and as the battle's own briefing. A closing line may follow the sections, as
    // signals end ("Good hunting. CINCPACFLT sends."): none, none shown.
    internal sealed class Briefing
    {
        public string From, To, Info, Subject, DateTimeGroup, Closing;
        // ((Rework M1g-2: the game's naval message) On paper (BriefingPaper.Paper): the department printed under "NAVAL MESSAGE" (Rework Q3.1)
        // (NavalMessage.Department; none: left empty), the precedence and classification (none: PRIORITY, SECRET), and when it was sent (the
        // routing line's day and time; none: no routing line). The plain text (Text) and the battle's own briefing (BriefingPaper.Body) don't
        // carry them.)
        public string Department, Precedence, Classification;
        public DateTime? At;
        public readonly List<(string Title, List<string> Lines)> Sections = new List<(string, List<string>)>();

        public void Add(string title, IEnumerable<string> lines)
        {
            List<string> numbered = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
            if (numbered.Count > 0)
                Sections.Add((title, numbered));
        }

        // As plain text: the header, then "1. (S) SITUATION:" and its lines "1.1 ...", one to a line; the closing last.
        public string Text()
        {
            var lines = new List<string> { $"From: {From}", $"To: {To}", $"Info: {Info}", $"SUBJ: {Subject}  {DateTimeGroup}", "" };
            for (int s = 0; s < Sections.Count; s++)
            {
                lines.Add($"{s + 1}. (S) {Sections[s].Title}:");
                lines.AddRange(Sections[s].Lines.Select((l, i) => $"{s + 1}.{i + 1} {l}"));
                lines.Add("");
            }
            if (!string.IsNullOrWhiteSpace(Closing))
                lines.Add(Closing);
            return string.Join("\n", lines).TrimEnd();
        }

        // A briefing back from its Text() (0.22: the opening SITREP read again from its message, as it was told; a Read button on
        // that row reopens the paper); null when the text isn't one.
        public static Briefing Parse(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.StartsWith("From: ", StringComparison.Ordinal))
                return null;
            List<string> lines = text.Replace("\r", "").Split('\n').ToList();
            int i = 0;
            string Header(string key) => i < lines.Count && lines[i].StartsWith(key, StringComparison.Ordinal) ? lines[i++].Substring(key.Length) : null;
            var briefing = new Briefing { From = Header("From: "), To = Header("To: "), Info = Header("Info: ") };
            string subject = Header("SUBJ: ");
            if (briefing.To == null || briefing.Info == null || subject == null)
                return null;
            int gap = subject.LastIndexOf("  ", StringComparison.Ordinal);
            briefing.Subject = gap >= 0 ? subject.Substring(0, gap) : subject;
            briefing.DateTimeGroup = gap >= 0 ? subject.Substring(gap + 2) : "";
            List<string> section = null;
            var closing = new List<string>();
            for (; i < lines.Count; i++)
            {
                string line = lines[i];
                Match head = Regex.Match(line, @"^\d+\. \(S\) (.*):$"), item = Regex.Match(line, @"^\d+\.\d+ (.*)$");
                if (head.Success)
                    briefing.Sections.Add((head.Groups[1].Value, section = new List<string>()));
                else if (item.Success && section != null)
                    section.Add(item.Groups[1].Value);
                else if (line.Length > 0)
                {
                    // (Past the sections: the closing.)
                    section = null;
                    closing.Add(line);
                }
            }
            briefing.Closing = closing.Count > 0 ? string.Join(" ", closing) : null;
            return briefing;
        }
    }

    // The briefing for a contact (0.17: a briefing generated for the contacts based on the live parameters), from
    // what the player's side knows now, never more (under the fog of war only its contacts, and of those only what it has
    // identified: no enemy name, make-up, troops or orders it hasn't seen):
    // 1. situation: who met what, where, when; the waters and who can join;
    // 2. mission: the Admiralty's orders it bears on (Admiralty.BearingOn, on what we know there), else what the contact
    //    calls for (a landing, a convoy, a fight);
    // 3. execution: our groups in contact and within reach (or, once deployed, those that fight), aircraft ready within
    //    reach (or sent), where the enemy is believed;
    // 4. enemy: each group known, as identified or as a contact, its bearing and range from our lead group, how sure the
    //    position is (dead-reckoned from its last fix, the area growing with its age), its course and speed, or stopped,
    //    what saw it and at what time (Contact.Source), and the confidence in it all; under the fog, that others may be
    //    about, always;
    // 5. friendly: our groups, their ships by class, damage, fuel;
    // 6. environment: weather, sea and light;
    // 7. command and signal: the lead group's rules of engagement (TaskForce.Rules) and the emissions control called for.
    // Told as a story (0.19.1: more story telling in the briefing for immersion; Story): the enemy's
    // intentions as assessed from what we see of him, what is at stake at a base he lands at, our bases lost nearby and
    // our last action; the commander's intent; how sure each enemy position is; what the weather and the light mean for
    // the fight; how to report, and a closing. Its words vary with the contact (Voice, seeded from its id).
    // Numbers are written the game's way (invariant culture, as the game runs).
    internal static class ContactBriefing
    {
        // A contact older than this is placed from its last fix, dead-reckoned; fresher, where the map shows it. An aircraft's; (rework A)
        // a ship's or a submarine's a third of it, 5 min, as they sail 3x on the map (6x before): FreshHoursOf.
        public const double FreshHours = 0.25;

        public static double FreshHoursOf(Contact contact) => FreshHours / Contact.MapFactor(contact.Kind);

        // `deployment`: once the player has chosen what fights, the briefing names those (the battle's own briefing).
        public static Briefing Of(CampaignSim sim, Engagement engagement, Deployment deployment = null)
        {
            CultureInfo culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            try
            {
                return Build(sim, engagement, deployment);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = culture;
            }
        }

        private static Briefing Build(CampaignSim sim, Engagement engagement, Deployment deployment)
        {
            CampaignState state = sim.State;
            string player = engagement.PlayerSideId;
            SideDefinition side = state.Definition.Side(player);
            List<Mover> inReach = sim.Battles.InReach(engagement, player);
            List<Mover> ours = deployment == null ? inReach
                : inReach.Where(m => deployment.TaskForces.Contains(m as TaskForce) || deployment.Flights.Contains(m as Flight)).ToList();
            List<Mover> enemies = sim.Battles.InReach(engagement, engagement.EnemySideId);
            Mover lead = engagement.Contacts.FirstOrDefault(m => m.SideId == player) ?? ours.FirstOrDefault();
            string where = sim.Battles.Where(engagement.Point);
            Landing landing = engagement.Landing;
            BaseDefinition landingBase = landing != null ? state.Base(landing.BaseId) : null;
            // ((Rework I5) A landing's target by name: its port, or its beach.)
            string targetName = landingBase?.name ?? (landing?.BeachCellId != null ? $"the beach {Invasions.At(sim.Invasions.BeachName(sim.Fronts?.Map?.Cell(landing.BeachCellId)))}" : null);
            bool oursLand = landing != null && state.IsPlayerSide(landing.AttackerSideId);
            // ((Rework P7, package U, D2) The battle ashore for his port (HoldPortLine), and what the enemy has there (its 1.3).)
            bool holdPort = HoldsPort(state, engagement);
            string holdEnemy = null;
            bool fog = state.Definition.fogOfWar;
            SideIntel intel = state.IntelOf(player);
            // ((Rework O3) Not one held as a datum now: its old firm contact is dropped for the player, Intel/ContactMarkers.HeldAsDatum.)
            Contact ContactOf(Mover m) => fog && intel.Contacts.TryGetValue(m.Id, out Contact c) && !Intel.ContactMarkers.HeldAsDatum(intel, m.Id) ? c : null;
            bool Identified(Mover m) => !fog || (ContactOf(m)?.Identified ?? false);
            // What we know of the enemy in reach: under the fog of war only the groups we have a contact on.
            List<Mover> known = enemies.Where(m => !fog || ContactOf(m) != null).ToList();
            var voice = new Voice("contact", engagement.Id);
            string ourName = lead?.Name ?? "our forces";

            var briefing = new Briefing
            {
                From = !string.IsNullOrWhiteSpace(side?.hq) ? side.hq.ToUpperInvariant() : $"COMMANDER, {(side?.name ?? player).ToUpperInvariant()}",
                To = $"COMMANDER, {(lead?.Name ?? "TASK FORCE").ToUpperInvariant()}",
                Info = "ALL UNITS IN AREA",
                // ((Rework G8) A SEAL insertion's: "OPORDER - SEAL INSERTION OFF KORSAKOV".)
                Subject = engagement.Insertion is Insertion run
                    ? $"OPORDER - {SealInsertions.InsertionName(SealInsertions.TeamWord(state, run)).ToUpperInvariant()} OFF {(state.Base(run.BaseId)?.name ?? "THE COAST").ToUpperInvariant()}"
                    : landing == null ? $"CONTACT REPORT - {where.ToUpperInvariant()}"
                    // ((Rework I5) A beach's: its place.)
                    : landing.BeachCellId != null && oursLand ? $"OPORDER - LANDING ON {targetName.ToUpperInvariant()}"
                    // ((Rework P6, C2) A game master's landing on a beach of his: the enemy landing's heading, at the beach.)
                    : landing.BeachCellId != null ? $"FLASH - ENEMY LANDING AT {targetName.ToUpperInvariant()}"
                    : oursLand ? $"OPORDER - LANDING AT {landingBase?.name.ToUpperInvariant()}"
                    : $"FLASH - ENEMY LANDING AT {landingBase?.name.ToUpperInvariant()}",
                DateTimeGroup = Dtg(engagement.At),
                // ((Rework M1g-2) The naval message's heading: the side's navy, sent at contact, a contact IMMEDIATE.)
                Department = OrderBriefing.SideNavy(state, player),
                Precedence = NavalMessage.Immediate,
                At = engagement.At,
            };

            // 4. Enemy forces, as known (an insertion's paper has them too).
            var (theirsAshore, oursAshore) = sim.Battles.DefencesAshore(engagement, player);
            List<string> EnemyForces()
            {
                var enemyLines = known.Select(enemy => EnemyLine(sim, engagement, enemy, lead, ContactOf(enemy))).ToList();
                if (known.Count == 0)
                    enemyLines.Add("No enemy group is held by our sensors.");
                // (0.22 R4) The enemy's fields within reach: their aircraft join the battle by themselves (Battles.EnemySorties).
                if (sim.Battles.EnemyAirfields(engagement, player) is string fields)
                    enemyLines.Add(fields);
                if (known.Count > 0 && fog)
                    enemyLines.Add("Other enemy forces may be in the area, unseen.");
                // (0.22, N6: shore batteries and SAM sites joined unannounced.) The bases' defences ashore in it.
                if (theirsAshore != null)
                    enemyLines.Add(theirsAshore);
                return enemyLines;
            }

            // ((Rework G8, G8a) A SEAL insertion's run in: where the team is, what to expect, the two rings by their names on the battle's
            // map, what finding her or leaving early does to the order; then the enemy as any contact's paper has him. No aircraft of ours, no joining ranges: she goes in alone.)
            if (engagement.Insertion is Insertion job)
            {
                TaskForce boatGroup = state.TaskForces.FirstOrDefault(t => t.Id == job.TaskForceId);
                string team = SealInsertions.TeamWord(state, job);
                BaseDefinition off = state.Base(job.BaseId);
                string place = off?.name ?? "the coast";
                string boat = boatGroup?.Ships.FirstOrDefault()?.Name ?? boatGroup?.Name ?? "the boat";
                double fromSpot = boatGroup != null ? Math.Max(1, Math.Round(GeoPoint.DistanceNm(boatGroup.Position, job.Ring))) : Admiralty.SealStartNm;
                string holder = off == null ? null : state.NationOf(state.OwnerOf(off.id), off.nation);
                bool helicopter = off != null && SealInsertions.HelicopterOf(holder, engagement.At.Year) != null;
                briefing.Add("SITUATION", new[]
                {
                    $"The {team} is aboard {boat}, {fromSpot:0} nm from the spot off {place}.",
                    $"Expect the local patrol craft on the way in, anything of theirs at sea within {Battles.AlwaysJoinNm:0} nm, and {place}'s radars and batteries."
                    + (helicopter ? " Once she is found, a helicopter comes." : ""),
                });
                briefing.Add("MISSION", new[]
                {
                    $"Hold in the ring marked {SealInsertions.RingLabel} for {SealInsertions.HoldMinutes} minutes until the team is away, then get out to the ring marked "
                    + $"{SealInsertions.WayOutLabel}, {Math.Max(1, Math.Round(GeoPoint.DistanceNm(job.Ring, job.WayOut))):0} nm to seaward.",
                });
                AdmiraltyOrder order = job.OrderId == 0 ? null : state.AdmiraltyOrders.FirstOrDefault(o => o.Id == job.OrderId);
                briefing.Add("EXECUTION", new[]
                {
                    "Found before the team goes: the order fails.",
                    order != null && order.Deadline != default ? $"Leave before the team goes: nothing lost, the order stays open until {TimeText.At(order.Deadline)}." : "Leave before the team goes: nothing lost.",
                });
                briefing.Add("ENEMY FORCES", EnemyForces());
                briefing.Closing = voice.Pick("closing", "Good hunting.", "Good luck.", "Good hunting and good luck.") + $" {briefing.From} sends.";
                return briefing;
            }

            // 1. Situation.
            ContactRanges ranges = engagement.Ranges;
            var situation = new List<string>();
            if (landing != null)
            {
                TaskForce assault = state.TaskForces.FirstOrDefault(t => t.Id == landing.TaskForceId);
                // (0.22: bases fight, the contact made with the base 50 nm away with the landing force) A landing group
                // making for the base, within 50 nm of it: the base's defence against it; it takes nothing, the landing must still hold.
                string defence = sim.Invasions.DescribeDefence(landingBase);
                double off = assault != null && landingBase != null ? GeoPoint.DistanceNm(assault.Position, state.Position(landingBase)) : 0;
                // (0.22: the player needs to destroy all land units to start the base capture.)
                string hold = $"to take it, every land unit there must be destroyed, then it must hold within {Invasions.InvadeNm:0} nm of it for {Invasions.InvadeHours:0} hours, "
                              + $"the clock stopping while the defender's warships are within {Invasions.InvadeNm:0} nm";
                // ((Rework I4) The player's landings: no hold, the battle ashore within InvadeNm takes it. ((Rework P6, B4) By the
                // attacker's group alone (Invasions.AshoreRules(TaskForce)): a game master's keyed landing the same, so its defender reads "must destroy
                // every defender ashore", never the hold; today's enemy landings keep the hold.)
                if (assault != null ? sim.Invasions.AshoreRules(assault) : oursLand && sim.Invasions.AshoreRules(landing.AttackerSideId))
                    // (Our approach's contact says when the battle ashore comes: InvadeHours on at the earliest. Only the player
                    // waits: an enemy keyed landing's defender reads no wait.)
                    hold = $"to take it, the battle ashore within {Invasions.InvadeNm:0} nm of it{(landing.Beach || !oursLand ? "" : $", {Invasions.InvadeHours:0} hours after this battle at the earliest,")} must destroy every defender ashore";
                // ((Rework I5) Our battle for a beach: the battalions ashore from the start, the beach's coastal garrison and the
                // land war's division there; then 8 h unloading.)
                LandCell beachCell = landing.BeachCellId != null ? sim.Fronts?.Map?.Cell(landing.BeachCellId) : null;
                if (beachCell != null && oursLand)
                {
                    int battalions = assault != null ? sim.Invasions.Battalions(assault) : 0;
                    int vehicles = assault != null ? sim.Invasions.LandingForce(assault).Sum(f => f.Units.Count) : 0;
                    string mix = assault != null ? sim.Invasions.LandingMix(assault).Name : "battalion";
                    Invasions.BeachDefence beach = sim.Invasions.DefenceOf(beachCell);
                    string place = sim.Invasions.BeachName(beachCell);
                    situation.Add($"{assault?.Name} is off the beach {Invasions.At(place)} ({beachCell.Terrain.ToString().ToLowerInvariant()}): its {battalions} {mix}{(battalions == 1 ? "" : "s")} "
                                  + $"({vehicles} vehicles) are ashore from the start, against {beach.Battalions} defending battalion{(beach.Battalions == 1 ? "" : "s")} "
                                  + $"({sim.Invasions.BeachDefenders(beachCell).Count} vehicles). Command them like ships; they fight by themselves when not ordered. "
                                  + "The beach is ours once every defender ashore is destroyed; auto-resolved, the fight ashore follows the battle at sea. Won, the landing ships "
                                  + $"unload over the beach {Invasions.BeachUnloadHours:0} h before the beachhead is established.");
                }
                // ((Rework P6, C2) A game master's landing on a beach of his: the existing enemy line at the beach, with the beach's defence; never
                // the attacker's "is ours once", never a hold.)
                else if (beachCell != null)
                {
                    Invasions.BeachDefence beach = sim.Invasions.DefenceOf(beachCell);
                    double fromBeach = assault != null ? GeoPoint.DistanceNm(assault.Position, landing.BeachPoint) : 0;
                    situation.Add($"The enemy landing group {fromBeach:0} nm off {targetName} goes for our defences ashore ({beach.Battalions} defending battalion"
                                  + $"{(beach.Battalions == 1 ? "" : "s")}, {sim.Invasions.BeachDefenders(beachCell).Count} vehicles): it can't fall while they stand.");
                }
                // ((Rework I4) Our battle ashore at the port: the battalions ashore from the start, the port's defenders.)
                else if (landing.Ashore && oursLand)
                {
                    int battalions = assault != null ? sim.Invasions.Battalions(assault) : 0;
                    int vehicles = assault != null ? sim.Invasions.LandingForce(assault).Sum(f => f.Units.Count) : 0;
                    string mix = assault != null ? sim.Invasions.LandingMix(assault).Name : "battalion";
                    situation.Add($"{assault?.Name} is {off:0} nm off {landingBase?.name}: its {battalions} {mix}{(battalions == 1 ? "" : "s")} ({vehicles} vehicles) are ashore on the "
                                  + $"beach, against {sim.Invasions.DescribeAshore(landingBase)}. Command them like ships; they fight by themselves when not ordered. "
                                  + $"{landingBase?.name} is ours once every defender ashore is destroyed; auto-resolved, the fight ashore follows the battle at sea. "
                                  // (The last three defenders are revealed: Battles.AddAshore's RevealLast.)
                                  + $"In a battle you play, once {Invasions.LastDefendersKnown} or fewer defenders still stand, their positions are given to you. "
                                  + "The troops can't be taken off again: leaving the battle with both sides still ashore, the fight there is settled as an auto-resolve's.");
                }
                // ((Rework P7, package U) The battle for his port against a game master's landing: his garrison and
                // battery against the enemy's battalions ashore, "<port> holds while one defender ashore stands"; then what the enemy has there.)
                else if (holdPort)
                {
                    int battalions = assault != null ? sim.Invasions.Battalions(assault) : 0;
                    int vehicles = assault != null ? sim.Invasions.LandingForce(assault).Sum(f => f.Units.Count) : 0;
                    string mix = assault != null ? sim.Invasions.LandingMix(assault).Name : "battalion";
                    situation.Add($"An enemy landing group is {off:0} nm off {landingBase.name}: its {battalions} {mix}{(battalions == 1 ? "" : "s")} ({vehicles} vehicles) are ashore on the "
                                  + $"beach, against our {sim.Invasions.DescribeAshore(landingBase)}. Command our troops like ships; they fight by themselves when not ordered. "
                                  + $"{landingBase.name} holds while one defender ashore stands; auto-resolved, the fight ashore follows the battle at sea.");
                    holdEnemy = HoldEnemyLine(sim, assault, assault != null && Identified(assault));
                }
                else if (landing.Beach && oursLand)
                    situation.Add($"{assault?.Name} is {off:0} nm off {landingBase?.name}, but its defences ashore still stand ({defence}): the battle for the beach. "
                                  + $"Its hold can't begin while they do; {hold}.");
                else if (landing.Beach)
                    situation.Add($"The enemy landing group {off:0} nm off {landingBase?.name} goes for our defences ashore ({defence}): {landingBase?.name} can't fall while "
                                  + $"they stand. The ships that sortied and the field's aircraft are with them.");
                else if (landing.Approach && oursLand)
                    situation.Add($"{assault?.Name} is {off:0} nm off {landingBase?.name} and meets its defence: {defence} ashore, its ships in port and its "
                                  + $"field's aircraft; {hold}.");
                else if (landing.Approach)
                    situation.Add($"An enemy landing group is {off:0} nm off {landingBase?.name}, making for it. Our defence stands to: {defence} ashore, "
                                  + $"the ships in port (sortied) and the field's aircraft; {hold}.");
                else if (oursLand)
                {
                    List<GroundUnit> troops = assault != null ? sim.Invasions.Aboard(assault) : new List<GroundUnit>();
                    situation.Add($"{assault?.Name} stands off {landingBase?.name} with {troops.Count} battalion{(troops.Count == 1 ? "" : "s")} embarked "
                                  + $"(strength {troops.Sum(g => g.Strength):0}). The enemy's defence ashore is estimated at strength {sim.Invasions.DefenceOf(landingBase):0}.");
                }
                else
                    situation.Add($"An enemy assault group is closing {landingBase?.name} to land troops. Our garrison stands to.");
            }
            else
                situation.Add(voice.Pick("contact",
                    $"At {engagement.At:HHmm}Z {ourName} made contact with enemy forces {where}.",
                    $"At {engagement.At:HHmm}Z {ourName} gained contact on enemy forces {where}.",
                    $"{Capital(ourName)} reports enemy forces {where}, first held at {engagement.At:HHmm}Z."));
            // ((Rework P7, package U) For his port's battle ashore, the enemy's ships ("The enemy: 2 landing ships and 6 escorts,
            // identified.") after the joining ranges; its assessment the plain one.)
            if (!holdPort)
                situation.Add("Assessment: " + Intentions(engagement, landing, targetName, oursLand, known.Any(m => Identified(m) && m is TaskForce t && t.Convoy != null), known.Count, voice));
            // What an enemy landing would take from us.
            // ((P6, C2) None at a beach: no base to lose there.)
            // ((P7 package U) Not in the battle for his port: that view's paper has no such line.)
            if (landing != null && !oursLand && landingBase != null && !holdPort)
                situation.Add(Story.Stakes(state, landingBase, player, voice));
            // (The surprise submarine's contact: 50 nm for both, Battles.JoinRanges.)
            var (surfaceJoin, airJoin) = Battles.JoinRanges(engagement);
            situation.Add($"{Capital(ranges.Waters)}: our task forces within {surfaceJoin:0} nm and aircraft within {airJoin:0} nm can join the action.");
            if (holdPort)
            {
                if (holdEnemy != null)
                    situation.Add(holdEnemy);
                situation.Add($"Assessment: the enemy's aim is plainly to seize {landingBase.name} and its harbour.");
            }
            if (engagement.AvoidFailed)
                situation.Add("An attempt to break contact has failed. The action must be fought.");
            // The war around it: our bases lost near here, our last action.
            situation.AddRange(Story.SoFar(state, player, voice, engagement.Point, landing?.BaseId));
            briefing.Add("SITUATION", situation);

            // 2. Mission.
            List<Mover> bearing = inReach.Concat(known.Where(Identified)).ToList();
            var mission = sim.Admiralty.BearingOn(engagement, bearing).Select(o => $"Admiralty order: {o.Title}, due {TimeText.At(o.Deadline)}.").ToList();
            Rules rules = lead is TaskForce leadGroup ? leadGroup.Rules : Rules.EngageAll;
            string intent;
            if (landing != null)
            {
                mission.Add(oursLand ? $"Put the landing force ashore at {targetName}: win the action and keep the assault ships afloat."
                                     // ((Rework P7, package U, D2) "HOLD TORSHAVN: DESTROY THE ENEMY'S TROOPS ASHORE OR SINK THE ASSAULT SHIPS.")
                                     : holdPort ? HoldPortMission(landingBase)
                                     : $"Defeat the enemy landing at {targetName}: sink the assault ships before the troops get ashore.");
                intent = oursLand
                    ? voice.Pick("intent", "the troops ashore intact. The escort is there to be spent; the assault ships are not.",
                                 "a landing that holds. Every assault ship lost is a battalion that never reaches the beach.")
                    : voice.Pick("intent", "the assault ships first. Every one sunk is troops that never get ashore.",
                                 "the landing broken up at sea. The escort matters only as far as it stands in the way.");
            }
            else if (engagement.Contacts.Any(m => m.SideId == player && m is TaskForce t && t.Convoy != null))
            {
                mission.Add("Bring the convoy through: keep the merchant ships afloat.");
                intent = voice.Pick("intent", "the merchant ships first. Do not be drawn off them by the escort.",
                                    "the convoy arriving. That is the victory, whatever else happens.");
            }
            else if (known.Any(m => Identified(m) && m is TaskForce t && t.Convoy != null))
            {
                mission.Add("Find and sink the enemy convoy and its escort.");
                intent = voice.Pick("intent", "the merchant ships, not the escort. Every hull sunk is fuel and ammunition the enemy's forward bases go without.",
                                    "the enemy's supply cut. Sink the merchants first; the escort after, if it stays.");
            }
            else
            {
                mission.Add("Engage the enemy force and destroy it or drive it off.");
                intent = rules == Rules.AvoidContact
                    ? voice.Pick("intent", "to get clear. Fight only as long as it takes to break away.", "our force kept in being. Break contact as soon as it can be done.")
                    : voice.Pick("intent", "to hurt the enemy and keep our force in being. No ship is to be risked for no return.",
                                 "to strike first and hard, then reassess.",
                                 "the enemy force destroyed or turned back, at a cost we can bear.");
            }
            mission.Add($"Commander's intent: {intent}");
            Hull precious = ours.OfType<TaskForce>().SelectMany(t => t.Ships).OrderByDescending(s => Scoring.ShipValue(sim.Catalog.Ship(s.UnitIni))).FirstOrDefault();
            if (precious != null && sim.Catalog.Ship(precious.UnitIni).HasRole("Carrier"))
                mission.Add($"Preserve {precious.Name}.");
            briefing.Add("MISSION", mission);

            // 3. Execution.
            var execution = new List<string>();
            List<Mover> inContact = ours.Where(m => engagement.Contacts.Contains(m)).ToList();
            if (inContact.Count > 0)
                execution.Add($"In contact: {string.Join(", ", inContact.Select(m => m.Name))}.");
            List<Mover> joining = ours.Where(m => !engagement.Contacts.Contains(m)).ToList();
            if (joining.Count > 0)
                execution.Add($"{(deployment == null ? "Within reach to join" : "Joining")}: {string.Join(", ", joining.Select(m => $"{m.Name} ({GeoPoint.DistanceNm(m.Position, engagement.Point):0} nm)"))}.");
            List<string> aircraft = deployment == null
                ? sim.Battles.AirfieldsInReach(engagement, player).Select(f => $"{f.Ready} {sim.Catalog.Aircraft(f.UnitIni).DisplayName} at {state.Base(f.Squadron.BaseId)?.name}")
                    // (0.24) And the armed ones held there, in the loadout they carry.
                    .Concat(sim.Battles.ArmedInReach(engagement, player).Select(f => $"{f.Count} {sim.Catalog.Aircraft(f.Pending.UnitIni).DisplayName} armed ({f.Pending.LoadoutName}) at {state.Base(f.Squadron.BaseId)?.name}")).ToList()
                : deployment.Sorties.Select(s => $"{s.Count} {sim.Catalog.Aircraft(s.UnitIni).DisplayName} from {state.Base(s.Squadron.BaseId)?.name}").ToList();
            if (aircraft.Count > 0)
                execution.Add($"{(deployment == null ? "Aircraft ready within reach" : "Aircraft sent")}: {string.Join(", ", aircraft)}.");
            execution.Add($"The enemy is believed {ranges.CloseMinNm:0}-{ranges.CloseMaxNm:0} nm off. "
                          + voice.Pick("discretion", "Deploy at the commander's discretion.", "What to commit is the commander's decision.", "The commander on scene decides what to commit."));
            briefing.Add("EXECUTION", execution);

            // 4. Enemy forces, as known.
            briefing.Add("ENEMY FORCES", EnemyForces());

            // 5. Friendly forces.
            var friendly = ours.Select(m => FriendlyLine(sim, m)).ToList();
            if (oursAshore != null)
                friendly.Add(oursAshore);
            briefing.Add("FRIENDLY FORCES", friendly);

            // 6. Environment: the weather and the light, and what they mean for the fight.
            BattleWeather weather = sim.Battles.WeatherOf(engagement);
            briefing.Add("ENVIRONMENT", new[]
            {
                $"{Capital(weather.Describe())}.",
                $"{Capital(Weather.Light(engagement.Point, engagement.At))}.",
                Story.WeatherNote(weather, Weather.IsNight(engagement.Point, engagement.At), voice),
            });

            // 7. Command and signal: the lead group's rules (the contact is its); how to report.
            briefing.Add("COMMAND AND SIGNAL", new[]
            {
                "ROE: " + (rules switch
                {
                    Rules.AvoidContact => "avoid contact; fire only in self-defence.",
                    _ => "weapons free against all enemy forces, merchant shipping included.",
                }),
                "EMCON: " + Emcon(sim, engagement, ours, known, ContactOf, Identified),
                "Reports: " + voice.Pick("reports", "contact and results by FLASH precedence; losses by IMMEDIATE.",
                                         "keep this headquarters informed; enemy losses and our own as soon as known.",
                                         "results and battle damage by FLASH once the action is decided."),
                // (0.22.1, players: "how to leave the battle without it auto killing my sub") The leave rule, BattleExit.Verdict;
                // its Exit says when it holds. (0.23: within GoneNm in the first half hour; only the units in reach fight on, from
                // where they are: one round after it, down to close range in it, BattleExit.Engaged; worded as the Guide. B2c: an
                // undetected submarine slips away, BattleExit.Hidden.)
                $"Breaking off: you may leave freely with no enemy within {BattleExit.ReachNm:0} nm ({BattleExit.GoneNm:0} nm in the "
                + $"first {BattleExit.EarlyHours * 60:0} minutes) and no shore defences in reach, or at any time once the enemy is gone; "
                + $"otherwise the units still in reach of each other fight on from where they are, auto-resolved (after the first {BattleExit.EarlyHours * 60:0} minutes "
                + $"one round of {AutoResolve.RoundHours * 60:0} minutes; before, down to close range), and the rest leave as they are; "
                + "a submarine the enemy holds no contact on, with no weapon heading for it, slips away (the debrief's Exit says which applies).",
            });
            briefing.Closing = voice.Pick("closing", "Good hunting.", "Good luck.", "Good hunting and good luck.") + $" {briefing.From} sends.";
            return briefing;
        }

        // What the enemy is assessed to intend, from what we see of him: a landing's aim, an attack under way, a convoy's
        // run, or not known; never more than the briefing knows (no name of a group not identified).
        // ((Rework I5) `at`: the landing's target's name, a port's or a beach's.)
        // ((Rework P7, package U) The battle ashore for one of his ports against an enemy landing (a game master's
        // keyed landing: only it fights ashore at a port of his, Invasions.AshoreRules): his garrison holds while one defender ashore stands. The
        // openings' landings keep their hold.)
        public static bool HoldsPort(CampaignState state, Engagement engagement)
        {
            Landing landing = engagement?.Landing;
            return landing != null && landing.Ashore && landing.BeachCellId == null && landing.BaseId != null && !state.IsPlayerSide(landing.AttackerSideId)
                   && state.IsPlayerSide(state.OwnerOf(landing.BaseId)) && state.Base(landing.BaseId) != null;
        }

        // (View 4) The MISSION line: "Hold Tórshavn: destroy the enemy's troops ashore or sink the assault ships."
        public static string HoldPortMission(BaseDefinition b) => $"Hold {b.name}: destroy the enemy's troops ashore or sink the assault ships.";

        // (View 4) The deploy panel's foot line: "Tórshavn can't fall while one defender ashore stands."; null for any other contact.
        public static string HoldPortLine(CampaignState state, Engagement engagement) =>
            HoldsPort(state, engagement) ? $"{state.Base(engagement.Landing.BaseId).name} can't fall while one defender ashore stands." : null;

        // (View 4, 1.3) "The enemy: 2 landing ships and 6 escorts, identified."; not identified: its ships counted only.
        private static string HoldEnemyLine(CampaignSim sim, TaskForce assault, bool identified)
        {
            if (assault == null || assault.Ships.Count == 0)
                return null;
            int lift = assault.Ships.Count(s => sim.Invasions.LiftOf(s) > 0), escorts = assault.Ships.Count - lift;
            if (!identified)
                return $"The enemy: a landing group of {assault.Ships.Count} ship{(assault.Ships.Count == 1 ? "" : "s")}, not identified.";
            string ships = $"{lift} landing ship{(lift == 1 ? "" : "s")}" + (escorts > 0 ? $" and {escorts} escort{(escorts == 1 ? "" : "s")}" : "");
            return $"The enemy: {ships}, identified.";
        }

        private static string Intentions(Engagement engagement, Landing landing, string at, bool oursLand, bool enemyConvoy, int known, Voice voice)
        {
            if (landing != null)
                return oursLand
                    ? voice.Pick("intentions", $"the enemy will fight for {at}. Expect enemy aircraft and whatever ships the enemy has within reach.",
                                 $"the enemy will hold {at} as long as possible, and reinforce it from the air if able.")
                    : voice.Pick("intentions", $"the enemy's aim is plainly to seize {at} and its harbour.",
                                 $"the enemy means to take {at}. The assault ships are the target that matters.");
            if (engagement.EnemyAttacks)
                return voice.Pick("intentions", "the enemy is closing to attack and has the initiative.", "the enemy's movements are those of an attack on our forces.",
                                  "the enemy is pressing towards us. Expect a strike first if the chance comes.");
            if (known == 0)
                return voice.Pick("intentions", "the enemy's strength and intentions are unknown.", "nothing is known of the enemy's intentions.");
            if (enemyConvoy)
                return voice.Pick("intentions", "the convoy is running supplies to the enemy's forward bases.", "a supply run. Its escort will try to draw us off the merchant ships.");
            return voice.Pick("intentions", "intentions unclear. The force may be on passage, or hunting our shipping.",
                              "intentions unknown. Assume we have been seen.", "probably on patrol. The enemy may not yet know we are here.");
        }

        // An enemy group as we know it: identified ("Soviet surface group: 1 Kirov, 2 Sovremenny") or as a contact
        // ("Unidentified surface group, 4 ships"); bearing and range from our lead group to where it is believed now, and
        // how sure that is; its course and speed, or stopped, or unknown; what saw it and when.
        // Where the side believes an enemy group is now, and within what (the briefing's line and the deployment map's area
        // and arrow alike): a fresh contact (or, without the fog, the group in sight) where Battles.EstimateOf puts it; an
        // older one from its last fix, dead-reckoned along its track, the area widened by 30 % of the run since, or by how
        // far it may have gone when its track is unknown.
        public static (GeoPoint Centre, double RadiusNm) Believed(CampaignSim sim, Engagement engagement, Mover enemy, Contact contact) =>
            Believed(sim.Battles, sim.State, sim.Nav, engagement, enemy, contact);

        // ((1.0.4 contact rings) The same from the battles, the state and the map alone: Battles.ShownAt fixes a ringed contact's enemy
        // end where the contact screen draws the enemy.)
        internal static (GeoPoint Centre, double RadiusNm) Believed(Battles battles, CampaignState state, NavGrid nav, Engagement engagement, Mover enemy, Contact contact)
        {
            var sim = (Battles: battles, State: state, Nav: nav);
            EnemyEstimate area = sim.Battles.EstimateOf(engagement, enemy);
            double hours = contact == null ? 0 : Math.Max(0, (sim.State.Now - contact.LastSeen).TotalHours);
            if (contact == null || hours <= FreshHoursOf(contact))
                return (area.Center, area.RadiusNm);
            // (0.24.2, missions in the middle of land: a group last fixed off Chinhae on course 325 was believed 50 nm into
            // Korea) Run on no further than the coast (NavGrid.Reckon), and never centred ashore.
            // ((Rework A) The track's speed is real knots, Detection.Track: run on at its map speed, Contact.MapFactor times it.)
            double run = contact.SpeedKnots * Contact.MapFactor(contact.Kind) * hours;
            GeoPoint centre = contact.CourseDeg is double heading
                ? sim.Nav?.Reckon(contact.Position, heading, run) ?? GeoPoint.Offset(contact.Position, heading, run)
                : contact.Position;
            if (enemy is TaskForce && sim.Nav != null)
                centre = sim.Nav.AtSea(centre);
            double wider = contact.CourseDeg != null ? run * 0.3 : contact.Stopped ? 0 : contact.UncertaintyNm(sim.State.Now);
            return (centre, area.RadiusNm + wider);
        }

        // (0.23, mirror the map: the enemy starts where it really is, Battles.EnemyStart) What the DEPLOY tab says of
        // an enemy group's area (Believed): "somewhere within 25 nm" on a fresh contact, whose area is drawn round where it is; on
        // an older one, whose area is only its last fix dead-reckoned and may miss it, "believed within 43 nm, last fix 4 h ago".
        // The area itself stays what we believe: the truth would tell more than our sensors do.
        public static string AreaStatus(DateTime now, Contact contact, double radiusNm)
        {
            double hours = contact == null ? 0 : Math.Max(0, (now - contact.LastSeen).TotalHours);
            if (contact == null || hours <= FreshHoursOf(contact))
                return $"somewhere within {radiusNm:0} nm";
            return $"believed within {radiusNm:0} nm, last fix {(hours < 1 ? $"{hours * 60:0} min" : $"{hours:0} h")} ago";
        }

        private static string EnemyLine(CampaignSim sim, Engagement engagement, Mover enemy, Mover lead, Contact contact)
        {
            var (centre, radius) = Believed(sim, engagement, enemy, contact);
            bool identified = contact == null || contact.Identified;
            string what = identified
                ? $"{enemy.Nation} {(enemy is Flight ? "aircraft" : sim.Battles.IsSubmarineGroup(enemy) ? "submarines" : "surface group")}: {Composition(sim, enemy, contact)}"
                : Unidentified(contact.Kind, contact.Count);
            GeoPoint from = lead?.Position ?? engagement.Point;
            string line = $"{what}. Bearing {Bearing(GeoPoint.BearingDeg(from, centre))}, {GeoPoint.DistanceNm(from, centre):0} nm from {lead?.Name ?? "the contact"}";
            if (contact == null)
            {
                // Without the fog of war: in sight, its course from its orders.
                line += ", in sight.";
                line += enemy.Route.Count > 0 && enemy.SpeedKnots > 0
                    ? $" Course {Bearing(GeoPoint.BearingDeg(enemy.Position, enemy.Route[0].Point))}, {enemy.SpeedKnots:0} kn."
                    : " Stopped.";
                return line;
            }
            line += $", within {radius:0} nm.";
            line += contact.CourseDeg is double course ? $" Course {Bearing(course)}, {contact.SpeedKnots:0} kn." : contact.Stopped ? " Stopped." : " Course unknown.";
            line += $" Source: {contact.Source ?? "our sensors"}, last fix {contact.LastSeen:HHmm}Z.";
            line += $" Confidence: {Confidence(contact, radius, sim.State.Now)}.";
            return line;
        }

        // (0.23) An enemy group seen but not identified, by what it looks like: the briefing's, the DEPLOY tab's and
        // the battle report's words alike ("Submarine contact", "Unidentified aircraft, 4", "Unidentified surface group, 4 ships").
        public static string Unidentified(ContactKind kind, int count) =>
            kind == ContactKind.Submarine ? "Submarine contact"
            : kind == ContactKind.Air ? $"Unidentified aircraft, {count}"
            : $"Unidentified surface group, {count} ship{(count == 1 ? "" : "s")}";

        // The deployment screen's word on a contact at a submarine's close range (ContactRanges.Submarine), after its red areas: an
        // enemy submarine in it that we know of; else one of ours that made it; else, neutrally, that the enemy may be very close.
        // (0.25, audit F58) Under the fog of war only an enemy submarine we hold a contact on, heard as one (a submarine contact)
        // or identified: one never detected, whose own sighting made the contact, was told outright ("heard, not seen"). Empty
        // when the ranges aren't a submarine's.
        public static string SubmarineHint(CampaignSim sim, Engagement engagement)
        {
            if (!engagement.Ranges.Submarine)
                return "";
            bool fog = sim.State.Definition.fogOfWar;
            SideIntel intel = sim.State.IntelOf(engagement.PlayerSideId);
            bool Known(Mover enemy) => !fog || intel.Contacts.TryGetValue(enemy.Id, out Contact c) && !Intel.ContactMarkers.HeldAsDatum(intel, enemy.Id)
                                                && (c.Kind == ContactKind.Submarine || c.Identified);
            if (engagement.Contacts.Any(m => m.SideId != engagement.PlayerSideId && sim.Battles.IsSubmarineGroup(m) && Known(m)))
                return " An enemy submarine: heard, not seen, so it starts close.";
            if (engagement.Contacts.Any(m => m.SideId == engagement.PlayerSideId && sim.Battles.IsSubmarineGroup(m)))
                return " A contact by our submarine, at close range: the enemy starts close.";
            return " The contact came at close range: the enemy may be very close.";
        }

        // How sure the picture of an enemy group is: high, a fresh fix on a group identified; moderate, a fresh fix on one
        // not, or one a couple of hours old still held within 30 nm; low, older or wider. ((Rework A) A ship's ages a sixth: Contact.MapFactor.)
        private static string Confidence(Contact contact, double radiusNm, DateTime now)
        {
            double hours = Math.Max(0, (now - contact.LastSeen).TotalHours);
            return hours <= FreshHoursOf(contact) ? contact.Identified ? "high" : "moderate"
                : hours <= 2 / Contact.MapFactor(contact.Kind) && radiusNm <= 30 ? "moderate" : "low";
        }

        private static string FriendlyLine(CampaignSim sim, Mover mover)
        {
            string line = $"{mover.Name} - {Composition(sim, mover)}.";
            if (mover is TaskForce taskForce)
            {
                List<Hull> damaged = taskForce.Ships.Where(s => s.Damage >= 0.05).ToList();
                if (damaged.Count > 0)
                    line += $" Damaged: {string.Join(", ", damaged.Select(s => $"{s.Name} {s.Damage * 100:0} %"))}.";
                if (taskForce.Convoy == null)
                    line += $" Fuel {Logistics.FuelLevel(taskForce) * 100:0} %.";
                // (0.25: the same for carriers) Her armed, held flights, which wait ready on her deck in a battle played
                // (Battles.ReadyOnDeck): "Armed on deck: 4 F-14A (AirToAir) on Kitty Hawk, ready to launch." They go with her, nothing
                // to pick on the contact screen (a field's armed aircraft are offered there as sorties instead, ArmedInReach).
                List<string> ready = taskForce.Ships.SelectMany(h => sim.Battles.ReadyOnDeck(h)
                        .Select(p => $"{p.Airframes.Count} {sim.Catalog.DisplayName(p.UnitIni)} ({p.LoadoutName}) on {h.Name}")).ToList();
                if (ready.Count > 0)
                    line += $" Armed on deck: {string.Join(", ", ready)}, ready to launch.";
            }
            return line;
        }

        // "1 Kirov, 2 Sovremenny" / "4 Tu-22M", largest share first: our own group's, or with no fog the enemy's, as it is. With a `contact`, as last
        // seen (Contact.Units, Remember at each sighting): a group identified that took on ships since doesn't show them. A contact holding no units
        // (an older save's, until seen again): its own count and kind ("3 ships", "size unknown"), never the group's.
        public static string Composition(CampaignSim sim, Mover mover, Contact contact = null)
        {
            if (contact != null && contact.Units.Count == 0)
            {
                string kind = contact.Kind == ContactKind.Air ? "aircraft" : contact.Kind == ContactKind.Submarine ? "boat" : "ship";
                return contact.Count <= 0 ? "size unknown" : $"{contact.Count} {kind}{(contact.Count == 1 || contact.Kind == ContactKind.Air ? "" : "s")}";
            }
            IEnumerable<string> units = contact != null ? contact.Units : mover is TaskForce t ? t.Ships.Select(s => s.UnitIni) : ((Flight)mover).Airframes.Select(a => a.UnitIni);
            return string.Join(", ", units.GroupBy(u => sim.Catalog.DisplayName(u)).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key}"));
        }

        // Emissions: submarines of ours run silent; against submarines only, active sonar; once the enemy is identified
        // within close range (where we believe it is), all emitters free; else search radars silent until it is fixed.
        private static string Emcon(CampaignSim sim, Engagement engagement, List<Mover> ours, List<Mover> known, Func<Mover, Contact> contactOf, Func<Mover, bool> identified)
        {
            if (ours.Count > 0 && ours.All(m => sim.Battles.IsSubmarineGroup(m)))
                return "silent running, periscope depth for targeting only.";
            if (known.Count > 0 && known.All(m => (contactOf(m)?.Kind ?? (sim.Battles.IsSubmarineGroup(m) ? ContactKind.Submarine : ContactKind.Surface)) == ContactKind.Submarine))
                return "active sonar and ASW aircraft at the commander's discretion; search radars as required.";
            bool fixedAndClose = known.Any(m => identified(m) && GeoPoint.DistanceNm(contactOf(m)?.Position ?? m.Position, engagement.Point) <= engagement.Ranges.CloseMaxNm);
            return fixedAndClose ? "condition A, all emitters free." : "condition B, search radars silent until the enemy is fixed; ESM and passive sensors only.";
        }

        // A naval date-time group: 281430ZSEP85.
        public static string Dtg(DateTime utc) => $"{utc:ddHHmm}Z{utc.ToString("MMMyy", CultureInfo.InvariantCulture).ToUpperInvariant()}";

        // A bearing as three figures, 000 to 359.
        private static string Bearing(double degrees) => (((int)Math.Round(degrees) % 360 + 360) % 360).ToString("000");

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}

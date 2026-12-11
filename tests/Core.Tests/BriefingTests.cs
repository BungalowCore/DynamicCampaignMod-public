using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The contact briefing (0.17): the game's message layout, filled from what the player's side knows, never more.
internal static class BriefingTests
{
    private static readonly GeoPoint Sea = new GeoPoint(30.0, 135.0);

    // `ours` (DESRON 15 by default) meets the Frunze Group, 20 nm east; the sensors sweep every 5 minutes for 35 minutes
    // while Frunze sails north-east at `knots`. ((Rework A) The same miles at 6x on the map, Movement.ShipMapFactor: a sweep every 50 s for
    // 6 minutes, over a ship's track time, a sixth of Detection.TrackHours; its track is still `knots`.)
    private static (CampaignSim Sim, Engagement Contact, TaskForce Ours, TaskForce Enemy) Contact(bool fog, double knots = 20, string ours = "DESRON 15")
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = fog);
        TaskForce us = sim.State.TaskForces.First(t => t.Name == ours), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        foreach (TaskForce t in new[] { us, frunze })
        {
            sim.Orders.Sortie(t);
            t.Route.Clear();
        }
        us.Position = Sea;
        frunze.Position = GeoPoint.Offset(Sea, 90, 20);
        for (int sweep = 0; sweep <= 7; sweep++)
        {
            if (sweep > 0)
            {
                sim.State.Now = sim.State.Now.AddMinutes(5 / Movement.ShipMapFactor);
                frunze.Position = GeoPoint.Offset(frunze.Position, 45, knots * 5 / 60);
            }
            sim.Detection.Update();
        }
        var contact = new Engagement { Id = 7, Point = GeoPoint.Offset(Sea, 90, 10), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.OpenSea };
        contact.Contacts.Add(us);
        contact.Contacts.Add(frunze);
        return (sim, contact, us, frunze);
    }

    private static List<string> Section(Briefing b, string title) => b.Sections.FirstOrDefault(s => s.Title == title).Lines ?? new List<string>();

    public static void ContactBriefingReadsAsTheGamesOwn()
    {
        var (sim, contact, _, _) = Contact(fog: true);
        Briefing b = ContactBriefing.Of(sim, contact);
        Assert.True(b.To == "COMMANDER, DESRON 15" && b.Info == "ALL UNITS IN AREA" && b.From.Length > 0, $"{b.From} / {b.To} / {b.Info}");
        Assert.True(b.Subject.StartsWith("CONTACT REPORT - ") && Regex.IsMatch(b.DateTimeGroup, @"^\d{6}Z[A-Z]{3}\d{2}$"), $"{b.Subject} {b.DateTimeGroup}");
        Assert.True(b.Sections.Select(s => s.Title).SequenceEqual(new[] { "SITUATION", "MISSION", "EXECUTION", "ENEMY FORCES", "FRIENDLY FORCES", "ENVIRONMENT", "COMMAND AND SIGNAL" }),
            string.Join(", ", b.Sections.Select(s => s.Title)));
        string enemy = Section(b, "ENEMY FORCES")[0];
        Assert.True(Regex.IsMatch(enemy, @"Course 04[45], (19|20|21) kn\.") && enemy.Contains("Source: radar, DESRON 15, last fix ") && Regex.IsMatch(enemy, @"Bearing \d{3}, "), enemy);
        Assert.True(Section(b, "ENEMY FORCES").Last() == "Other enemy forces may be in the area, unseen.", "under the fog, always the caveat");
        Assert.True(Section(b, "FRIENDLY FORCES").Any(l => l.StartsWith("DESRON 15 - ")), "our group listed");
        Assert.True(Section(b, "COMMAND AND SIGNAL").Any(l => l.StartsWith("ROE: ")), "ROE");
        // (0.23) The leave rule as BattleExit.Verdict has it: 110 nm in the first half hour, 40 nm after; those in reach fight on
        // from where they are, one round after it, down to close range in it (BattleExit.Engaged), worded as the Guide.
        Assert.True(Section(b, "COMMAND AND SIGNAL").Any(l => l.StartsWith("Breaking off: ") && l.Contains("no enemy within 40 nm (110 nm in the first 30 minutes)")
                                                              && l.Contains("fight on from where they are, auto-resolved (after the first 30 minutes one round of 30 minutes; "
                                                                            + "before, down to close range)")),
                    "the leave rule");
        string text = b.Text();
        Assert.True(text.Contains("1. (S) SITUATION:") && text.Contains("4.1 ") && text.Contains("SUBJ: CONTACT REPORT"), text);
    }

    // Swept every 5 minutes: a group that stops is reported stopped; a slow one (5 kn) still has its course.
    public static void TracksFromSweeps()
    {
        var (sim, contact, _, _) = Contact(fog: true, knots: 0);
        Assert.True(Section(ContactBriefing.Of(sim, contact), "ENEMY FORCES")[0].Contains(" Stopped."), "stopped");
        (sim, contact, _, _) = Contact(fog: true, knots: 5);
        string slow = Section(ContactBriefing.Of(sim, contact), "ENEMY FORCES")[0];
        Assert.True(Regex.IsMatch(slow, @"Course 04[45], 5 kn\."), slow);
    }

    // Orders the contact bears on: only on what the side knows. An Admiralty order on an enemy group seen but not
    // identified isn't named; once identified, it is; an order to cover our convoy in the action is.
    public static void OrdersOnlyOnWhatIsKnown()
    {
        var (sim, contact, _, frunze) = Contact(fog: true);
        sim.State.IntelOf("blue").Contacts[frunze.Id].Identified = false;
        sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = 900, SideId = "blue", Kind = OrderKind.Intercept, Status = OrderStatus.Active, Title = "Intercept the Frunze Group", TargetId = frunze.Id, Deadline = sim.State.Now.AddDays(2) });
        Assert.True(!Section(ContactBriefing.Of(sim, contact), "MISSION").Any(l => l.Contains("Frunze")), "not named while unidentified");
        sim.State.IntelOf("blue").Contacts[frunze.Id].Identified = true;
        Assert.True(Section(ContactBriefing.Of(sim, contact), "MISSION").Any(l => l.StartsWith("Admiralty order: Intercept the Frunze Group, due ")), "named once identified");

        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Base("yokosuka"), sim.State.Base("guam"), new BaseStock { ShipFuelT = 5000 });
        convoy.Position = GeoPoint.Offset(Sea, 180, 5);
        contact.Contacts.Add(convoy);
        sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = 901, SideId = "blue", Kind = OrderKind.CoverConvoy, Status = OrderStatus.Active, Title = "Cover the convoy", TargetId = convoy.Id, Deadline = sim.State.Now.AddDays(2) });
        List<string> mission = Section(ContactBriefing.Of(sim, contact), "MISSION");
        Assert.True(mission.Any(l => l.StartsWith("Admiralty order: Cover the convoy")) && mission.Any(l => l.StartsWith("Bring the convoy through")), string.Join(" | ", mission));
    }

    // An enemy landing: flashed as such, without the enemy's troops or its assault group named.
    public static void EnemyLandingTellsNoMoreThanKnown()
    {
        var (sim, contact, _, frunze) = Contact(fog: true);
        sim.State.IntelOf("blue").Contacts[frunze.Id].Identified = false;
        contact.Landing = new Landing { BaseId = "sasebo", TaskForceId = frunze.Id, AttackerSideId = "red" };
        Briefing b = ContactBriefing.Of(sim, contact);
        Assert.True(b.Subject.StartsWith("FLASH - ENEMY LANDING AT "), b.Subject);
        string text = b.Text();
        Assert.True(!text.Contains("battalion") && !text.Contains("Frunze"), text);
    }

    // Nothing held by our sensors: said so, with where the enemy is believed; our submarines run silent.
    public static void NothingKnownAndSubmarines()
    {
        var (sim, contact, _, frunze) = Contact(fog: true, ours: "SUBRON 15");
        sim.State.IntelOf("blue").Contacts.Remove(frunze.Id);
        Briefing b = ContactBriefing.Of(sim, contact);
        List<string> enemy = Section(b, "ENEMY FORCES");
        Assert.True(enemy.Count == 1 && enemy[0] == "No enemy group is held by our sensors.", string.Join(" | ", enemy));
        Assert.True(Section(b, "COMMAND AND SIGNAL").Any(l => l == "EMCON: silent running, periscope depth for targeting only."), "silent running");
    }

    // Once deployed, the battle's briefing names only the groups that fight.
    public static void DeployedBriefingNamesWhatFights()
    {
        var (sim, contact, desron, _) = Contact(fog: false);
        TaskForce other = sim.State.TaskForces.First(t => t.SideId == "blue" && t != desron && t.Convoy == null && t.Ships.Count > 0 && !t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)));
        sim.Orders.Sortie(other);
        other.Position = GeoPoint.Offset(Sea, 270, 30);
        Assert.True(Section(ContactBriefing.Of(sim, contact), "FRIENDLY FORCES").Any(l => l.StartsWith(other.Name + " - ")), "in reach: listed on the deployment screen");
        var deployment = new Deployment();
        deployment.TaskForces.Add(desron);
        List<string> fighting = Section(ContactBriefing.Of(sim, contact, deployment), "FRIENDLY FORCES");
        Assert.True(fighting.Count == 1 && fighting[0].StartsWith("DESRON 15 - "), string.Join(" | ", fighting));
    }

    // The paper is well-formed XAML (names with "&", "<" or quotes escaped), with the header and every numbered line.
    public static void BriefingPaperIsWellFormed()
    {
        var (sim, contact, desron, _) = Contact(fog: true);
        desron.Name = "Task Group \"A\" & <B>";
        Briefing b = ContactBriefing.Of(sim, contact);
        foreach (string xaml in new[] { BriefingPaper.Body(b), BriefingPaper.Paper(b), BriefingPaper.Body(b, BriefingPaper.MissionFontSize) })
        {
            var doc = System.Xml.Linq.XDocument.Parse(xaml);
            var runs = doc.Descendants().Where(e => e.Name.LocalName == "Run").Select(e => (string)e.Attribute("Text")).ToList();
            Assert.True(runs.Contains("1. (S) SITUATION:") && runs.Count == b.Sections.Sum(s => s.Lines.Count + 1), $"{runs.Count} runs");
            Assert.True(doc.Descendants().Any(e => (string)e.Attribute("Text") == "COMMANDER, TASK GROUP \"A\" & <B>"), "the name, escaped and back");
        }
    }

    // Without the fog of war the enemy is in sight: no area, no source, no caveat.
    public static void BriefingWithoutFogShowsTheEnemyInSight()
    {
        var (sim, contact, _, _) = Contact(fog: false);
        List<string> enemy = Section(ContactBriefing.Of(sim, contact), "ENEMY FORCES");
        Assert.True(enemy.Count == 1 && enemy[0].Contains(", in sight.") && !enemy[0].Contains("within") && enemy[0].Contains("Soviet surface group: "), string.Join(" | ", enemy));
    }
}

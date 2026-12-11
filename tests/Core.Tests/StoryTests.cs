using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The briefings' story (0.19.1: more storytelling in the briefings, for immersion): the opening SITREP,
// the contact briefing's and the Admiralty order's colour, told from what the side knows, worded by a seeded voice.
internal static class StoryTests
{
    private static readonly GeoPoint Sea = new GeoPoint(30.0, 135.0);

    private static List<string> Section(Briefing b, string title) => b.Sections.FirstOrDefault(s => s.Title == title).Lines ?? new List<string>();

    // DESRON 15 meets the Frunze Group 20 nm east, swept for 35 minutes (as BriefingTests).
    private static (CampaignSim Sim, Engagement Contact) Contact()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        TaskForce us = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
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
                sim.State.Now = sim.State.Now.AddMinutes(5);
                frunze.Position = GeoPoint.Offset(frunze.Position, 45, 20 * 5 / 60.0);
            }
            sim.Detection.Update();
        }
        var contact = new Engagement { Id = 7, Point = GeoPoint.Offset(Sea, 90, 10), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.OpenSea };
        contact.Contacts.Add(us);
        contact.Contacts.Add(frunze);
        return (sim, contact);
    }

    // The voice: the same id and slot always pick the same words; different ids don't all pick alike.
    public static void VoiceIsSeededAndVaried()
    {
        string[] options = { "a", "b", "c", "d" };
        Assert.True(Enumerable.Range(1, 20).All(i => new Voice("contact", i).Pick("slot", options) == new Voice("contact", i).Pick("slot", options)), "reproducible");
        Assert.True(Enumerable.Range(1, 40).Select(i => new Voice("contact", i).Pick("slot", options)).Distinct().Count() >= 3, "varied across ids");
        Assert.True(Enumerable.Range(1, 40).Select(i => new Voice("order", 5).Pick($"slot {i}", options)).Distinct().Count() >= 3, "varied across slots");
    }

    // The East Asia campaign opens with CINCPACFLT's SITREP, kept in the Messages panel: the story's war, the bases held by
    // China and by the Soviets, the landings at sea (not yet where they go: the Admiralty learns that 4 h in, 0.19.1), our
    // carriers and the ARG where they are, our submarines out; the outbreak's notice points to it.
    public static void OpeningSitrepTellsTheWar()
    {
        CampaignState state = StateFactory.Create(CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")), new FixedCatalog());
        SideMessage sitrep = state.Feed.SingleOrDefault(m => m.Text.Contains("SUBJ: SITREP 001"));
        Assert.True(sitrep != null && sitrep.Kind == MessageKind.Admiralty && sitrep.Level == MessageLevel.Routine, "the SITREP, in the panel only");
        string text = sitrep.Text;
        foreach (string told in new[]
                 {
                     "From: CINCPACFLT", "To: ALL COMMANDS", "Info: CNO WASHINGTON DC", "1. (S) SITUATION:", "Taiwan", "In Chinese hands: ", "In Soviet hands: ",
                     "Subic Bay", "Pacific Fleet Landing Group (Soviet), ", "South Sea Fleet Landing Squadron (Chinese), ", "CVBG Constellation at Darwin",
                     "CVBG Midway at sea", "ARG Alpha at Apra Harbor", "SSN Patrol Kamchatka", "COMMANDER'S INTENT:", "Hold Kyushu", "CINCPACFLT sends.",
                 })
            Assert.True(text.Contains(told), $"\"{told}\" in:\n{text}");
        Assert.True(text.Split('\n').Any(l => l.Contains("Landing forces at sea") && l.Contains("not yet known")) && !text.Contains("assessed to be Sasebo"),
            "the landings, their aim not yet known");
        Assert.True(state.Feed.Any(m => m.Level == MessageLevel.Notice && m.Text.StartsWith("Intelligence at the outbreak") && m.Text.Contains("SITREP 001 from CINCPACFLT")), "the notice points to it");
        Assert.True(Story.Opening(state, new FixedCatalog()).Text() == text, "the same each time");
    }

    // Without a story (the test campaign has none) the SITREP is built from the state alone, every section there.
    public static void OpeningWithoutAStory()
    {
        CampaignSim sim = TestWorld.NewSim();
        Briefing b = Story.Opening(sim.State, sim.Catalog);
        Assert.True(b.Sections.Select(s => s.Title).SequenceEqual(new[] { "SITUATION", "ENEMY FORCES", "FRIENDLY FORCES", "COMMANDER'S INTENT", "COMMAND AND SIGNAL" }),
            string.Join(", ", b.Sections.Select(s => s.Title)));
        Assert.True(Section(b, "SITUATION")[0].Contains("Soviet Union / China") && b.From == "COMMANDER, US / JAPAN", b.Text());
        System.Xml.Linq.XDocument.Parse(BriefingPaper.Paper(b));
        // ((Rework M1g-2) The naval message's heading: the side's navy beside NAVAL MESSAGE, the routing line; read back from its
        // message (the Messages panel's Read) the same.)
        string department = OrderBriefing.SideNavy(sim.State, sim.State.PlayerSideId);
        Assert.True(department == "NAVY DEPARTMENT" && b.Department == department && b.At == sim.State.Now, $"{b.Department} {b.At}");
        string paper = BriefingPaper.Paper(b);
        Assert.True(paper.Contains($"Text=\"{department}\"") && paper.Contains("Text=\"ZYUW R"), "the department and the routing on the paper");
        if (!sim.State.Feed.Any(Story.IsOpening))
            Story.TellOpening(sim.State, sim.Catalog);
        Briefing back = Story.OpeningAsTold(sim.State);
        Assert.True(back != null && back.Department == department && back.At == sim.State.Feed.First(Story.IsOpening).At
                    && BriefingPaper.Paper(back).Contains($"Text=\"{department}\""), "read back: the same heading");
    }

    // The contact briefing's story: an assessment of the enemy, the commander's intent, how sure each position is, what the
    // weather means, how to report and a closing (on the paper too); the same words each time it is opened.
    public static void ContactBriefingTellsAStory()
    {
        var (sim, contact) = Contact();
        Briefing b = ContactBriefing.Of(sim, contact);
        Assert.True(Section(b, "SITUATION").Any(l => l.StartsWith("Assessment: ")), "assessment");
        Assert.True(Section(b, "MISSION").Any(l => l.StartsWith("Commander's intent: ")), "intent");
        Assert.True(Section(b, "ENEMY FORCES")[0].Contains(" Confidence: "), Section(b, "ENEMY FORCES")[0]);
        Assert.True(Section(b, "ENVIRONMENT").Count == 3 && Section(b, "COMMAND AND SIGNAL").Any(l => l.StartsWith("Reports: ")), b.Text());
        Assert.True(b.Closing != null && b.Closing.EndsWith(" sends.") && b.Text().EndsWith(b.Closing), b.Text());
        Assert.True(BriefingPaper.Body(b).Contains(System.Security.SecurityElement.Escape(b.Closing)), "the closing on the paper");
        Assert.True(ContactBriefing.Of(sim, contact).Text() == b.Text(), "reproducible");

        // Our last action and a base lost nearby join the situation.
        sim.State.Reports.Add(new BattleReport { EngagementId = 3, Where = "40 nm from Kure", At = sim.State.Now.AddHours(-5), PlayerSideId = "blue" });
        sim.State.BaseOwner["kure"] = "red";
        List<string> situation = Section(ContactBriefing.Of(sim, contact), "SITUATION");
        Assert.True(situation.Any(l => l.Contains("40 nm from Kure")) && situation.Any(l => l.Contains("Kure") && (l.Contains("in enemy hands") || l.Contains("fallen to the enemy"))), string.Join(" | ", situation));
    }

    // An Admiralty warning order's story: the report, its source and the Admiralty's assessment, what losing the base
    // would mean, the commander's intent, the weather in the area, where to replenish, a closing.
    public static void OrderBriefingTellsAStory()
    {
        CampaignSim sim = TestWorld.NewSim();
        BaseDefinition sasebo = sim.State.Base("sasebo");
        string report = "SOSUS reports surface ships 120 nm from Sasebo, position approximate.";
        var order = new AdmiraltyOrder
        {
            Id = 41, SideId = "blue", Kind = OrderKind.DefendBase, Status = OrderStatus.Offered, Title = "Defend Sasebo", BaseId = "sasebo",
            IntelReport = report, IntelSource = "SOSUS", Briefing = report + " An assault on Sasebo is expected. Stop it within 3 days.",
            Area = sim.State.Position(sasebo), AreaNm = 60, Offered = sim.State.Now, OfferLapses = sim.State.Now.AddHours(6), DurationHours = 72,
            RewardPoints = 80, RewardRenown = 60, PenaltyRenown = 30,
        };
        Briefing b = OrderBriefing.Of(sim, order);
        List<string> situation = Section(b, "SITUATION");
        Assert.True(situation[0] == report && situation[1].StartsWith("Source: SOSUS") && situation[2].StartsWith("Assessment: ")
                    && situation.Any(l => l.Contains(" nm ") && l.Contains("enemy") && !l.StartsWith("Assessment")), string.Join(" | ", situation));
        Assert.True(Section(b, "MISSION").Any(l => l.StartsWith("Commander's intent: ")), "intent");
        Assert.True(Section(b, "EXECUTION").Any(l => l.StartsWith("Weather in the area at ")), "weather");
        Assert.True(Section(b, "ADMINISTRATION").Any(l => l == "Replenishment: Sasebo, in the area."), string.Join(" | ", Section(b, "ADMINISTRATION")));
        Assert.True(!string.IsNullOrEmpty(b.Closing) && OrderBriefing.Of(sim, order).Text() == b.Text(), "a closing; reproducible");
    }
}

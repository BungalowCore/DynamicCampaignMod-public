using System;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Tutorial lessons, the lock in the UI) Career's two refusals carry the lessons' clause: while they run a
// unit or base of ours they have not opened gives the lesson's line (the narrower key a site stands for, the never-locked "contact" passing),
// MayOrder and MayOrderBase follow, the AIR OPS lists keep only a loadout a lesson names; the enemy's units, another campaign, a game with no
// lesson state and one after Free play read exactly as before (Career.Commands itself untouched).
internal static class LessonLockTests
{
    private const string Tutorial = "black_sea_1985_tutorial", Blue = "blue";

    private static CampaignSim Start()
    {
        CampaignDefinition definition = GameMasterWorlds.Def(Tutorial);
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, NewRules = true }), GameMasterWorlds.Nav(Tutorial), catalog);
        sim.Weather.Sample = (p, utc) => default;
        return sim;
    }

    private static void Starts(string actual, string expected, string what) =>
        Assert.True(actual != null && actual.StartsWith(expected, StringComparison.Ordinal), $"{what}: \"{actual}\"");

    // Lesson by lesson: Alpha's orders refused with lesson 4's line until lesson 4, her Sortie (the base window's narrower key) from lesson 3;
    // another group of ours, Istanbul's orders and Sinop's AIR OPS until their lessons (none of 1-6 for the first two); the contact screen's key
    // never refused; MayOrder and MayOrderBase as the lines say. The line is "<what> opens in lesson n, <title>. Now: <the task>.".
    public static void CareerRefusesWhatTheLessonsHaveNotOpened()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        TaskForce alpha = state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "alpha"));
        TaskForce charlie = state.TaskForces.First(t => t.Name == "Landing Group Charlie");
        Assert.True(Career.Commands(state, alpha) && Career.Commands(state, charlie), "(Theatre Commander: Commands says ours, untouched)");
        Starts(Career.OutsideText(state, alpha), "Orders to Surface Group Alpha open in lesson 4, Orders at sea. Now: ", "Alpha in lesson 1");
        Starts(Career.OutsideText(state, alpha, $"sortie:{alpha.Id}"), "Sortie for Surface Group Alpha opens in lesson 3, Your ships. Now: ", "Alpha's Sortie in lesson 1");
        Assert.True(Career.OutsideText(state, alpha, "contact") == null, "the contact screen's Stations never refused");
        Starts(Career.OutsideBaseText(state, "istanbul"), "Orders at Istanbul open when the lessons end. Now: ", "Istanbul's orders");
        Starts(Career.OutsideBaseText(state, "sinop_field", "airops:sinop_field"), "AIR OPS at Sinop Airfield opens in lesson 5, Search.", "Sinop's AIR OPS in lesson 1");
        Assert.True(!Career.MayOrder(state, alpha) && !Career.MayOrderBase(state, "istanbul"), "lesson 1: neither may be ordered");
        state.Lesson.Step = 3;
        Assert.True(Career.OutsideText(state, alpha, $"sortie:{alpha.Id}") == null && Career.OutsideText(state, alpha) != null && !Career.MayOrder(state, alpha),
                    "lesson 3: her Sortie open, her orders not yet");
        Starts(Career.OutsideText(state, charlie, $"sortie:{charlie.Id}"), "Sortie for Landing Group Charlie opens in lesson 10, The landing.", "Charlie's Sortie in lesson 3");
        state.Lesson.Step = 4;
        Assert.True(Career.OutsideText(state, alpha) == null && Career.MayOrder(state, alpha) && Career.OutsideText(state, charlie) != null && !Career.MayOrder(state, charlie),
                    "lesson 4: Alpha open, Charlie not");
        Assert.True(Career.OutsideBaseText(state, "sinop_field", "airops:sinop_field") != null && !Lessons.NamesLoadouts(state), "lesson 4: no AIR OPS, no loadout named");
        state.Lesson.Step = 5;
        Assert.True(Career.OutsideBaseText(state, "sinop_field", "airops:sinop_field") == null && Career.OutsideBaseText(state, "sinop_field") != null
                    && Lessons.NamesLoadouts(state), "lesson 5: Sinop's AIR OPS open (its other orders not), a loadout named");
        state.Lesson.Step = 6;
        Assert.True(Career.OutsideText(state, alpha) == null && Career.OutsideBaseText(state, "sinop_field", "airops:sinop_field") == null, "lesson 6 keeps what 4 and 5 opened");
    }

    // (Options, Guide, Encyclopedia and Messages open in all 14 lessons) The four windows pass in every lesson and on the
    // last page; the EMCON default in the Options, an order to his groups, stays refused (no lesson opens EMCON); Fleet and Economy stay locked.
    public static void TheFourWindowsStayOpenTheirOrdersDoNot()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        for (int step = 1; step <= Lessons.Count(state) + 1; step++)
        {
            state.Lesson.Step = step;
            foreach (string key in new[] { "panel.options", "panel.guide", "panel.encyclopedia", "panel.messages" })
                Assert.True(Lessons.Refused(state, key) == null, $"lesson {step}: {key} open");
            Starts(Lessons.Refused(state, "order:emcon:Silent", "Changing the EMCON default"), "Changing the EMCON default opens when the lessons end.", $"lesson {step}: the EMCON default");
            Assert.True(!Lessons.Allows(state, "panel.fleet") && !Lessons.Allows(state, "panel.economy"), $"lesson {step}: Fleet and Economy locked");
        }
        Lessons.Finish(state, sim.Fronts);
        Assert.True(Lessons.Allows(state, "order:emcon:Silent") && Lessons.Allows(state, "panel.fleet"), "after Free play: open");
    }

    // The enemy's units read as before (null); another campaign, a tutorial game with no lesson state, and one after Free play: every group and
    // base of ours as Career alone says (Theatre Commander: null, MayOrder == Commands), the narrower keys changing nothing.
    public static void NoLessonsMeansCareerAsBefore()
    {
        CampaignSim sim = Start();
        TaskForce red = sim.State.TaskForces.First(t => t.SideId == "red");
        Assert.True(Career.OutsideText(sim.State, red) == null && Career.OutsideBaseText(sim.State, "sevastopol") == null, "the enemy's: null, as before");
        CampaignSim east = GameMasterWorlds.Start("east_asia_1985", Blue);
        CampaignSim older = Start();
        older.State.Lesson = null;
        CampaignSim done = Start();
        Lessons.Finish(done.State, done.Fronts);
        foreach ((string where, CampaignState state) in new[] { ("East Asia", east.State), ("no lesson state", older.State), ("after Free play", done.State) })
        {
            foreach (TaskForce t in state.TaskForces.Where(t => state.IsPlayerSide(t.SideId)))
                Assert.True(Career.OutsideText(state, t) == null && Career.OutsideText(state, t, $"sortie:{t.Id}") == null && Career.MayOrder(state, t) == Career.Commands(state, t),
                            $"{where}: {t.Name} as before");
            foreach (BaseDefinition b in state.Definition.bases.Where(b => state.IsPlayerSide(state.OwnerOf(b.id))))
                Assert.True(Career.OutsideBaseText(state, b.id) == null && Career.OutsideBaseText(state, b.id, $"airops:{b.id}") == null
                            && Career.MayOrderBase(state, b.id) == Career.CommandsBase(state, b.id), $"{where}: {b.name} as before");
            Assert.True(!Lessons.NamesLoadouts(state), $"{where}: every loadout listed");
        }
    }
}

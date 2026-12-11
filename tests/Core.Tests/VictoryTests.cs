using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Victory conditions (0.21: blue wins by capturing everything outside mainland Russia and China, islands
// included; red by the mirror, every base outside mainland Australia): Sim/Victory.
internal static class VictoryTests
{
    private static CampaignDefinition Real => CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The real campaign's home soil: mainland Russia and China for red (not Sakhalin, Hainan, Zhoushan nor the conquests),
    // mainland Australia for blue (not Papua).
    public static void HomeSoilIsTheMainland()
    {
        CampaignDefinition real = Real;
        string[] Home(string side) => real.bases.Where(b => b.homeland && b.side == side).Select(b => b.id).OrderBy(id => id).ToArray();
        Assert.True(Home("red").SequenceEqual(new[] { "dachang", "fuzhou", "huangpu", "knevichi", "liuting", "longtian", "magadan", "petropavlovsk", "qingdao",
                                                      "shanghai", "sovetskaya_gavan", "vladivostok", "yelizovo", "zhanjiang" }), string.Join(", ", Home("red")));
        Assert.True(Home("blue").SequenceEqual(new[] { "amberley", "cairns", "darwin", "stirling", "sydney", "tindal", "williamtown" }), string.Join(", ", Home("blue")));
        foreach (string island in new[] { "korsakov", "sokol", "yulin", "lingshui", "zhoushan", "tsoying", "white_beach", "port_moresby", "pearl_harbor", "guam" })
            Assert.True(!real.Base(island).homeland, $"{island} is a target");
    }

    // Nobody has won at the start; a side holding every base but the enemy's homeland has, once (told as a victory to the
    // player who did, a defeat to the other); its own homeland must still be held.
    public static void HoldingEverythingButTheEnemysHomeWins()
    {
        CampaignState state = StateFactory.Create(Real, new FixedCatalog());
        Victory.Check(state);
        var (held, needed) = Victory.Progress(state, "blue");
        Assert.True(state.Victor == null && held > 0 && held < needed && Victory.ToTake(state, "blue").Count == needed - held, $"blue {held} of {needed}");
        foreach (BaseDefinition b in Victory.Objectives(state, "blue"))
            state.BaseOwner[b.id] = "blue";
        state.BaseOwner["darwin"] = "red";
        Victory.Check(state);
        Assert.True(state.Victor == null, "not while the enemy holds a base of our home soil");
        state.BaseOwner["darwin"] = "blue";
        Assert.True(state.BaseOwner["vladivostok"] == "red", "(Vladivostok still red's)");
        Victory.Check(state);
        Assert.True(state.Victor == "blue" && state.VictoryAt == state.Now && state.Messages.Any(m => m.Level == MessageLevel.Alert && m.Text.StartsWith("Victory.")),
            "won, told");
        state.BaseOwner["darwin"] = "red";
        Victory.Check(state);
        Assert.True(state.Victor == "blue", "once won, won");
    }

    // Red wins by the mirror: every base but mainland Australia's; the player (blue) told of the defeat.
    public static void RedWinsByTheMirror()
    {
        CampaignState state = StateFactory.Create(Real, new FixedCatalog());
        foreach (BaseDefinition b in state.Definition.bases.Where(b => !(b.homeland && b.side == "blue")))
            state.BaseOwner[b.id] = "red";
        // ((Audit L38) An offer standing as the war is decided by conquest goes with it: nothing answers it any more.)
        state.WarWill.Offer = new PeaceOffer { Id = 1, Kind = PeaceKind.TheirTerms, At = state.Now, SideId = "red" };
        Victory.Check(state);
        Assert.True(state.Victor == "red" && state.Messages.Any(m => m.Level == MessageLevel.Alert && m.Text.StartsWith("Defeat.")), "lost, told");
        Assert.True(state.WarWill.Offer == null, "the offer gone");
    }

    // Victory can be reached: every base a side must hold can be taken from the other by its own means, an invasion of a
    // port or an island airfield with no port (Invasions.Invadable), the airfields a port supplies falling with it
    // (Invasions.Capture; Ching Chuan Kang with Tsoying, Kuantan with Singapore, Wake on its own).
    public static void EveryObjectiveCanBeTaken()
    {
        CampaignDefinition real = Real;
        var nav = new DynamicCampaignMod.Core.Geo.NavGrid(DynamicCampaignMod.Core.Geo.Heightmap.Load(real.bounds, TestPaths.Heightmap), real.bounds);
        foreach (string side in new[] { "blue", "red" })
        {
            string enemy = side == "blue" ? "red" : "blue";
            var sim = new CampaignSim(StateFactory.Create(real, new FixedCatalog()), nav, new FixedCatalog());
            foreach (BaseDefinition b in sim.State.Definition.bases)
                sim.State.BaseOwner[b.id] = enemy;
            foreach (BaseDefinition b in Victory.Objectives(sim.State, side).Where(b => sim.State.OwnerOf(b.id) != side).ToList())
            {
                if (sim.State.OwnerOf(b.id) == side)
                    continue;
                if (b.kind == BaseKind.AirBase && b.port != null)
                {
                    BaseDefinition port = real.Base(b.port);
                    Assert.True(sim.Invasions.Invadable(port, side), $"{side}: {port.name}, {b.name}'s port, can be invaded");
                    sim.Invasions.Capture(port, side, new System.Collections.Generic.List<GroundUnit>());
                    Assert.True(sim.State.OwnerOf(b.id) == side, $"{side}: {b.name} falls with {port.name}");
                }
                else
                {
                    Assert.True(sim.Invasions.Invadable(b, side), $"{side}: {b.name} can be invaded");
                    sim.Invasions.Capture(b, side, new System.Collections.Generic.List<GroundUnit>());
                }
            }
            Victory.Check(sim.State);
            Assert.True(sim.State.Victor == side, $"{side} wins once it has taken them all");
        }
    }
}

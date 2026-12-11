using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.4, Red Storm Rising's Career starts: six removed, Varna and
// Kaliningrad added as base starts) The campaign's starts: the six gone (Kola, Severomorsk-3, Ämari, north of the Faroes, south of Crete, east of
// Varna), two base starts in: Kaliningrad's airfield (Chkalovsk) and Varna's (Varna Airport), each taken as written and given its own
// first order, the lane it covers found.
internal static class RsrBaseStartsTests
{
    private const string Id = "atlantic_1972_red_storm_rising";

    public static void TheStartsAreTheEightHeKept()
    {
        CampaignDefinition d = GameMasterWorlds.Def(Id);
        string[] ids = d.careerStarts.starts.Select(s => s.id).ToArray();
        Assert.True(ids.SequenceEqual(new[] { "rsr_nf_tromso", "rsr_nf_lofoten", "rsr_nf_ireland", "rsr_bf_bornholm", "rsr_bf_kaliningrad", "rsr_bs_bosporus", "rsr_bs_varna_field", "rsr_5e_narrows" }),
                    string.Join(", ", ids));
        CareerStartDefinition kaliningrad = d.careerStarts.Start("rsr_bf_kaliningrad"), varna = d.careerStarts.Start("rsr_bs_varna_field");
        Assert.True(kaliningrad.kind == CareerStartKind.Air && kaliningrad.@base == "chkalovsk" && d.Base("chkalovsk").port == "kaliningrad" && kaliningrad.name == "Kaliningrad (Chkalovsk)",
                    "Kaliningrad: its airfield, Chkalovsk");
        Assert.True(varna.kind == CareerStartKind.Air && varna.@base == "varna_field" && d.Base("varna_field").port == "varna" && varna.name == "Varna (Varna Airport)", "Varna: its airfield");
        Assert.True(d.careerStarts.starts.Count(s => s.kind == CareerStartKind.Air) == 2 && d.careerStarts.starts.Count(s => s.kind == CareerStartKind.Sub) == 3
                    && d.careerStarts.starts.Count(s => s.kind == CareerStartKind.Tf) == 3, "two base starts, three boats, three surface groups");
    }

    public static void EachBaseStartIsTakenAndGetsItsLaneToCover()
    {
        foreach (var (start, title) in new[] { ("rsr_bf_kaliningrad", "Cover the Leningrad lane"), ("rsr_bs_varna_field", "Cover the Varna lane") })
        {
            CampaignDefinition d = GameMasterWorlds.Def(Id);
            var catalog = new CareerStartsTests.StartsCatalog(d);
            var sim = new CampaignSim(StateFactory.Create(d, catalog, new StartOptions { Mode = CampaignMode.Career }), GameMasterWorlds.Nav(Id), catalog);
            CampaignState state = sim.State;
            state.Command.Sync(state);
            CareerStartDefinition s = d.careerStarts.Start(start);
            string nation = s.nations[0];
            // (Its briefing sends Il-38s: "fighters cannot cover a lane". The start must offer them, and with them the order stands.)
            string[] offered = CareerStarts.AirTypes(d, catalog, s, nation).Select(c => c.Unit).ToArray();
            Assert.True(offered.Contains("wp_il-38"), $"{start} offers the Il-38: {string.Join(", ", offered)}");
            var pick = new CareerStarts.Pick();
            pick.Squadrons.Add("wp_il-38");
            string refused = CareerStarts.Apply(sim, s, nation, pick);
            Assert.True(refused == null, $"{start} taken: {refused}");
            Assert.True(state.OwnerOf(s.@base) == state.PlayerSideId && state.Squadrons.Any(q => q.BaseId == s.@base), $"{start}: aircraft of his at {s.@base}");
            AdmiraltyOrder order = sim.Admiralty.FirstOrder(s);
            Assert.True(order != null && order.Title == title, $"{start}: its first order as written ({order?.Title ?? "none"})");
        }
    }
}

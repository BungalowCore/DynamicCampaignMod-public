using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 7) The rules round's pieces the earlier tests left unchecked: the AI's SAM estimate by what its side knows.
internal static class Package7RulesTests
{
    // The AI reckons a base's SAM sites by what its side knows: none seen, none (whatever stands there); those its last look saw, each by its
    // profile. The base strike plan then flies as before with nothing known.
    public static void TheSamEstimateIsByWhatItKnows()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true); // (its own copy: the shared fixture left fogged broke later tests)
        CampaignState state = sim.State;
        BaseDefinition field = state.Definition.bases.First(b => state.OwnerOf(b.id) == "blue" && b.kind == BaseKind.AirBase);
        state.EnemyBlind = true; // (else the enemy plans from the truth: Knowledge.Truth)
        SideView view = SideView.For(state, "red", m => ContactKind.Surface);
        state.IntelOf("red").Bases.Remove(sim.Invasions.PlaceKey(field));
        Assert.True(sim.AI.Commander.KnownSamSites(view, field).Count == 0, "nothing seen: none known");
        Assert.True(sim.AI.Commander.StrikePlanAgainst(view, field) is (false, Commander.StrikeBaseFlight), "nothing known: a base strike as before");
        var seen = new BaseSighting { Holder = state.OwnerOf(field.id), At = state.Now, SamSites = 3 };
        seen.StoredSeen.AddRange(new[] { "usa_sam_site_nike_hercules", "usa_sam_site_nike_hercules", "usa_sam_site_nike_hercules" });
        state.IntelOf("red").Bases[sim.Invasions.PlaceKey(field)] = seen;
        List<(string Unit, BaseDefinition At)> known = sim.AI.Commander.KnownSamSites(view, field);
        Assert.True(known.Count == 3 && known.All(k => k.At == field), $"the three Nikes its look saw ({known.Count})");
        double withNone = sim.Strikes.ExpectedLosses(field, GeoPoint.Offset(state.Position(field), 0, 300), "usaf_b-52g", "StrikeHeavy", 4, new List<(string, BaseDefinition)>());
        Assert.True(withNone == 0, "reckoned with none: none lost");
    }
}

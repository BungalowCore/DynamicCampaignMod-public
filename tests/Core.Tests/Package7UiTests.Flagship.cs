using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 7, item 5, "Make flagship": anytime, kept) He makes any ship of the group his flag
// flies in his flagship, at sea or in port; his choice is kept through a new post while she stays in that group and his command, ends when she
// leaves it (the largest ship again); saved, an older save without it reading none. The AI commanders' flagships (the largest) are untouched.
internal static partial class Package7UiTests
{
    public static void HisChosenFlagshipIsKeptAndSaved()
    {
        CampaignSim sim = AwardsTests.World();
        CampaignState state = sim.State;
        Promotions.Tick(state, sim.Catalog);
        sim.FlagshipId = Promotions.FlagshipGroupId(state);
        TaskForce desron = state.TaskForces.First(t => t.Name == "DESRON 15");
        Assert.True(sim.FlagshipId == desron.Id && desron.Ships.Count >= 2, "(his flag in DESRON 15)");
        Hull largest = Commanders.Flagship(sim.Catalog, desron);
        Assert.True(state.CareerProgress.FlagshipHullId == largest.Id && state.CareerProgress.FlagshipChosenIn == 0, "worked out: the largest");
        Hull other = desron.Ships.First(s => s.Id != largest.Id);
        int nodeFlag = state.Command.NodeOf(desron.Id).FlagshipHullId;

        Assert.True(Promotions.MakeFlagship(state, other) == null && Promotions.IsHisFlagship(state, other) && state.CareerProgress.FlagshipChosenIn == desron.Id
                    && state.CareerProgress.FlagshipName == other.Name, "made his flagship");
        Assert.True(state.Command.NodeOf(desron.Id).FlagshipHullId == nodeFlag, "the command node's (AI commanders') flagship untouched");
        Assert.True(Promotions.FlagShiftedLine(state, other).EndsWith($" shifted his flag to {other.Name}. If his flagship is sunk, he goes down with her."), Promotions.FlagShiftedLine(state, other));
        TaskForce elsewhere = state.TaskForces.First(t => t.SideId == "blue" && t != desron && t.Ships.Count > 0);
        Assert.True(Promotions.MakeFlagship(state, elsewhere.Ships[0]) != null, "not a ship of another group");
        Promotions.Tick(state, sim.Catalog);
        Assert.True(Promotions.IsHisFlagship(state, other), "kept at the next step (not the largest)");

        // Saved and read back; an older save without the field reads none.
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "P7", PlayerSideId = "blue", CampaignTime = state.Now };
        string saved = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(saved, state.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        Assert.True(loaded.CareerProgress.FlagshipHullId == other.Id && loaded.CareerProgress.FlagshipChosenIn == desron.Id, "saved");
        string older = saved.Replace($"\"FlagshipChosenIn\":{desron.Id},", "").Replace($"\"FlagshipChosenIn\": {desron.Id},", "");
        Assert.True(older != saved, "(the field written)");
        CampaignState old = CampaignSave.Read(older, state.Definition, out _, out refused);
        Assert.True(old != null && old.CareerProgress.FlagshipChosenIn == 0 && old.CareerProgress.FlagshipHullId == other.Id, refused ?? "an older save: none chosen");

        // A new post with DESRON 15 in it (its sector): kept.
        CommandNode sector = state.Command.SectorOf(state.Command.NodeOf(desron.Id));
        Assert.True(Career.SetPlayerNode(state, sector, tell: false) == null, "(his post the sector)");
        Promotions.Tick(state, sim.Catalog);
        Assert.True(Promotions.IsHisFlagship(state, other) && state.CareerProgress.FlagshipChosenIn == desron.Id, "kept through the new post");

        // She leaves the group: his choice ends, the flagship worked out again.
        desron.Ships.Remove(other);
        elsewhere.Ships.Add(other);
        Promotions.Tick(state, sim.Catalog);
        Assert.True(state.CareerProgress.FlagshipChosenIn == 0, $"his choice ended (flagship {state.CareerProgress.FlagshipName})");
    }
}

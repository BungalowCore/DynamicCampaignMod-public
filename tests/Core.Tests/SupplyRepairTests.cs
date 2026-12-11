using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.4: current saves get the supply issues caused by excessive submarine numbers and an AI that
// didn't cover its lanes nor buy tonnage resolved: the merchant fleet back to 100 %, the bases at least half, the enemy's
// submarines far out all of them) A save from before 1.0.4 is repaired once as it loads (Sim/SupplyRepair); a campaign begun on 1.0.4 never.
internal static class SupplyRepairTests
{
    private const string Blue = "blue", Red = "red", Folder = "east_asia_1985";

    private static CampaignSim Loaded(CampaignSim sim)
    {
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "repair" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"(loaded: {refused})");
        var again = new CampaignSim(loaded, RhythmTests.Nav(Folder), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        return again;
    }

    private static int Told(CampaignSim sim) => sim.State.Messages.Count(m => m.Text.StartsWith("Supply put right"));

    private static List<int> Submarines(CampaignSim sim, bool far)
    {
        var farIds = new HashSet<int>(SupplyRepair.FarSubmarines(sim.State, sim.Catalog, Blue).Select(t => t.Id));
        return sim.State.TaskForces.Where(t => t.SideId == Red && t.Ships.Count > 0 && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)) && farIds.Contains(t.Id) == far)
            .Select(t => t.Id).OrderBy(id => id).ToList();
    }

    public static void AnOlderSaveIsRepairedOnceAsItLoads()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        CampaignState state = sim.State;
        Assert.True(state.SeaLanes.SupplyRepaired && Told(sim) == 0, "a campaign begun now has nothing to repair");
        // The hurt save: the merchant fleet low, three bases run down (one with his own low weapons limit), one left full, red's boats out.
        double need = sim.Flow.NeedOf(Blue), redTonnage = sim.Flow.TonnageOf(Red);
        sim.Flow.SinkTonnage(Blue, sim.Flow.TonnageOf(Blue) - 0.2 * need);
        Assert.True(Math.Abs(sim.Flow.PoolShareOf(Blue) - 0.2) < 1e-6, "(blue's merchant fleet at 20 %)");
        List<BaseDefinition> ours = state.Definition.bases.Where(b => state.OwnerOf(b.id) == Blue && state.TargetOf(b.id).Ammo.Count(e => e.Value >= 4) >= 2
                                                                      && state.TargetOf(b.id).ShipFuelT + state.TargetOf(b.id).JetFuelT > 10).OrderBy(b => b.id).ToList();
        Assert.True(ours.Count >= 4, $"(blue bases with stocks: {ours.Count})");
        BaseDefinition empty = ours[0], limited = ours[1], full = ours[2], partly = ours[3];
        state.StockOf(empty.id).Clear();
        state.StockOf(limited.id).Clear();
        Assert.True(sim.Flow.SetLimits(limited.id, 0.2, 0.3) == null, "(his limits at a base: weapons 20 %, fuel 30 %)");
        // (A forward base of this campaign starts under half of its full stock: this one is filled, to stand for a well stocked base.)
        state.StockOf(full.id).Clear();
        state.StockOf(full.id).Add(state.TargetOf(full.id));
        BaseStock fullBefore = state.StockOf(full.id).Copy();
        // (A base short of one weapon only, everything else above half: only that weapon rises.)
        BaseStock target = state.TargetOf(partly.id);
        state.StockOf(partly.id).Clear();
        state.StockOf(partly.id).Add(target, 0.8);
        string shortOf = target.Ammo.Where(e => e.Value >= 4).OrderBy(e => e.Key, StringComparer.Ordinal).First().Key;
        state.StockOf(partly.id).Ammo[shortOf] = 0;
        BaseStock partlyBefore = state.StockOf(partly.id).Copy();
        List<int> far = Submarines(sim, far: true), near = Submarines(sim, far: false);
        Assert.True(far.Count >= 3 && near.Count >= 3, $"(red's submarine groups: {far.Count} far out in the ocean, {near.Count} in his own waters or in port)");
        // (One of the far boats is a surprise submarine's group: it lives in its contact, never withdrawn.)
        TaskForce kept = state.TaskForces.First(t => t.Id == far[0]);
        kept.HiddenSub = true;
        int redShips = state.TaskForces.Where(t => t.SideId == Red && !far.Contains(t.Id)).Sum(t => t.Ships.Count);
        state.SeaLanes.Sinkings.Add(new LaneSinking { SideId = Blue, At = new GeoPoint(30, 150), When = state.Now, Attack = 1, Tonnes = 100 });
        state.SeaLanes.Sinkings.Add(new LaneSinking { SideId = Red, At = new GeoPoint(40, 135), When = state.Now, Attack = 1, Tonnes = 100 });
        int points = state.PointsOf(Blue), redPoints = state.PointsOf(Red);
        state.SeaLanes.SupplyRepaired = false;

        // The rule off (as the other tests' older saves load): nothing changes, and the save stays one to repair... never: the flag is set.
        SupplyRepair.On = false;
        CampaignSim off;
        try
        {
            off = Loaded(sim);
        }
        finally
        {
            SupplyRepair.On = true;
        }
        Assert.True(Math.Abs(off.Flow.PoolShareOf(Blue) - 0.2) < 1e-6 && off.State.StockOf(empty.id).IsEmpty && Submarines(off, far: true).Count == far.Count && Told(off) == 0,
            "the rule off: the save loads as it was");

        CampaignSim loaded = Loaded(sim);
        CampaignState s = loaded.State;
        Assert.True(s.SeaLanes.SupplyRepaired && Told(loaded) == 1, $"repaired, told in one line ({Told(loaded)})");
        string text = s.Messages.First(m => m.Text.StartsWith("Supply put right")).Text;
        Console.WriteLine("(" + text + ")");
        // The merchant fleet: all the lanes need, free; red's untouched.
        Assert.True(Math.Abs(loaded.Flow.PoolShareOf(Blue) - 1) < 1e-6 && s.PointsOf(Blue) == points, $"blue's merchant fleet at 100 %, free ({loaded.Flow.PoolShareOf(Blue):P1})");
        Assert.True(Math.Abs(loaded.Flow.TonnageOf(Red) - redTonnage) < 1e-6 && s.PointsOf(Red) == redPoints, "red's merchant fleet and points untouched");
        // The bases: at least half of everything, his own lower limits kept, nothing above half touched.
        void Holds(BaseDefinition b, double weapons, double fuel)
        {
            BaseStock t = s.TargetOf(b.id), have = s.StockOf(b.id);
            foreach (var entry in t.Ammo)
                Assert.True(have.AmmoOf(entry.Key) == (int)Math.Ceiling(entry.Value * weapons - 1e-9), $"{b.name}: {entry.Key} at {weapons:P0} ({have.AmmoOf(entry.Key)} of {entry.Value})");
            Assert.True(Math.Abs(have.ShipFuelT - t.ShipFuelT * fuel) < 1e-6 && Math.Abs(have.JetFuelT - t.JetFuelT * fuel) < 1e-6, $"{b.name}: fuel at {fuel:P0}");
        }
        Holds(empty, SupplyRepair.StockShare, SupplyRepair.StockShare);
        Holds(limited, 0.2, 0.3);
        BaseStock fullNow = s.StockOf(full.id), partlyNow = s.StockOf(partly.id);
        Assert.True(fullBefore.Ammo.All(e => fullNow.AmmoOf(e.Key) == e.Value) && Math.Abs(fullNow.ShipFuelT - fullBefore.ShipFuelT) < 1e-6 && Math.Abs(fullNow.JetFuelT - fullBefore.JetFuelT) < 1e-6,
            $"{full.name}, well stocked: untouched");
        Assert.True(partlyNow.AmmoOf(shortOf) == (int)Math.Ceiling(target.AmmoOf(shortOf) * SupplyRepair.StockShare - 1e-9)
                    && partlyBefore.Ammo.Where(e => e.Key != shortOf).All(e => partlyNow.AmmoOf(e.Key) == e.Value) && Math.Abs(partlyNow.ShipFuelT - partlyBefore.ShipFuelT) < 1e-6,
            $"{partly.name}, short of {shortOf} only: that one to half, the rest as it was");
        Assert.True(text.Contains("merchant fleet is back at 100 %") && text.Contains("restocked to 50 %") && text.Contains($"{far.Count - 1} enemy submarine groups"), text);
        // Red's submarines: every group far out gone, without a trace in the war's books; those in his own waters, his other ships and the
        // surprise submarine's group stay.
        Assert.True(Submarines(loaded, far: true).SequenceEqual(new[] { kept.Id }), $"every far group withdrawn but the surprise submarine's ({Submarines(loaded, far: true).Count} left)");
        Assert.True(Submarines(loaded, far: false).SequenceEqual(near), "those in his own waters or in port stay");
        Assert.True(s.TaskForces.Where(t => t.SideId == Red && t.Id != kept.Id).Sum(t => t.Ships.Count) == redShips, "no other ship of his touched");
        Assert.True(s.Reports.Count == state.Reports.Count && s.TaskForces.Count(t => t.SideId == Blue) == state.TaskForces.Count(t => t.SideId == Blue), "no battle, no loss, nothing of blue's moved");
        // The lanes: blue's sinkings forgotten, red's kept.
        Assert.True(s.SeaLanes.Sinkings.All(x => x.SideId != Blue) && s.SeaLanes.Sinkings.Count(x => x.SideId == Red) == 1, "blue's sinkings on the lanes forgotten, red's kept");

        // Once: run down again and saved, it loads as saved.
        loaded.Flow.SinkTonnage(Blue, 0.5 * loaded.Flow.NeedOf(Blue));
        s.StockOf(empty.id).Clear();
        double share = loaded.Flow.PoolShareOf(Blue);
        CampaignSim again = Loaded(loaded);
        Assert.True(Math.Abs(again.Flow.PoolShareOf(Blue) - share) < 1e-6 && again.State.StockOf(empty.id).IsEmpty && Told(again) == 1, "never a second time");
        // It plays on.
        for (int i = 0; i < 48; i++)
            again.Advance(again.State.Now.AddMinutes(30));
        Assert.True(StateInvariants.Check(again.State).Count == 0, string.Join("; ", StateInvariants.Check(again.State)));
    }

    // No player's side (a war the AI plays alone), the tutorial's lessons: nothing done.
    public static void NothingWithoutAPlayerNorInTheLessons()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        double need = sim.Flow.NeedOf(Blue);
        sim.Flow.SinkTonnage(Blue, sim.Flow.TonnageOf(Blue) - 0.2 * need);
        int far = Submarines(sim, far: true).Count;
        sim.State.Lesson = new LessonState();
        sim.State.SeaLanes.SupplyRepaired = false;
        Assert.True(SupplyRepair.Run(sim.State, sim.Catalog, sim.Flow, sim.AI.Cast) == null && sim.State.SeaLanes.SupplyRepaired, "(run)");
        Assert.True(Math.Abs(sim.Flow.PoolShareOf(Blue) - 0.2) < 1e-6 && Submarines(sim, far: true).Count == far && Told(sim) == 0, "the lessons: nothing");
        sim.State.Lesson = null;
        Assert.True(SupplyRepair.Run(sim.State, sim.Catalog, sim.Flow, sim.AI.Cast) == null && Math.Abs(sim.Flow.PoolShareOf(Blue) - 0.2) < 1e-6, "and never later: the flag is set");
    }
}

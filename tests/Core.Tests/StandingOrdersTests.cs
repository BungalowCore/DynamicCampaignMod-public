using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Sim;

// (Rework M1f-3b) The Options as "Standing orders" and F7 as "Exercise control", pure: the Clock and alerts table holds every
// PauseOn* and StopOn* switch once, in its three groups, the always-on stops locked; the presets map to the switches (Standard = today's
// defaults) and back (anything else is Custom); F7's search, pinned favourites and log (Sim/StandingOrders, Sim/ExerciseControl).
internal static class StandingOrdersTests
{
    public static void TheTableHoldsEverySwitchOnce()
    {
        var used = StandingOrders.Events.SelectMany(e => new[] { e.Pause.Switch, e.Stop.Switch }).Where(s => s != null).Select(s => s.Value).ToList();
        Assert.True(used.Count == StandingOrders.All.Length && used.Distinct().Count() == used.Count && StandingOrders.All.All(used.Contains),
                    $"every switch once: {used.Count} of {StandingOrders.All.Length}");
        Assert.True(StandingOrders.Events.Where(e => e.Pause.Switch != null).All(e => e.Pause.Switch.ToString().StartsWith("PauseOn"))
                    && StandingOrders.Events.Where(e => e.Stop.Switch != null).All(e => e.Stop.Switch.ToString().StartsWith("StopOn")), "pauses under Pause, stops under Stop");
        Assert.True(StandingOrders.Events.Select(e => e.Group).Distinct().SequenceEqual(new[] { StandingOrders.Battle, StandingOrders.Command, StandingOrders.BasesSupplyFronts }),
                    "the three groups in order");
        Assert.True(StandingOrders.Events.Any(e => e.Pause.Always && e.Name.Contains("contact")) && StandingOrders.Events.Any(e => e.Stop.Always && e.Name.Contains("bases lost")),
                    "contacts always pause; a base lost always stops");
        Assert.True(StandingOrders.Events.All(e => !(e.Pause.Always && e.Pause.Switch != null) && !(e.Stop.Always && e.Stop.Switch != null)), "a locked cell has no switch");
        Assert.True(StandingOrders.Events.All(e => !e.Name.Contains("region") && !e.Detail.Contains("region")), "sector, never region");
    }

    public static void ThePresetsMapToTheSwitches()
    {
        StandingOrders.Switches standard = StandingOrders.Of(StandingOrders.Preset.Standard);
        var defaults = new[]
        {
            StandingOrders.Switch.PauseOnAlerts, StandingOrders.Switch.PauseOnRaids, StandingOrders.Switch.PauseOnAdmiralty, StandingOrders.Switch.StopOnImportantBattle,
            StandingOrders.Switch.StopOnAdmiralty, StandingOrders.Switch.StopOnBaseThreatened, StandingOrders.Switch.StopOnCommanderNeedsOrders,
        };
        Assert.True(StandingOrders.All.All(s => standard[s] == defaults.Contains(s)), "Standard: the options' defaults (ModOptions)");
        StandingOrders.Switches few = StandingOrders.Of(StandingOrders.Preset.FewInterruptions), hands = StandingOrders.Of(StandingOrders.Preset.HandsOn);
        Assert.True(StandingOrders.All.Count(s => few[s]) < StandingOrders.All.Count(s => standard[s]) && StandingOrders.All.Count(s => standard[s]) < StandingOrders.All.Count(s => hands[s]),
                    "fewer, standard, more");
        Assert.True(StandingOrders.All.Where(s => few[s]).All(s => standard[s]) && StandingOrders.All.Where(s => standard[s]).All(s => hands[s]), "each within the next");
        Assert.True(!hands[StandingOrders.Switch.StopOnAnyContact] && few[StandingOrders.Switch.PauseOnAlerts], "Hands-on still lets a small contact run; alerts always pause");
        foreach (StandingOrders.Preset preset in new[] { StandingOrders.Preset.FewInterruptions, StandingOrders.Preset.Standard, StandingOrders.Preset.HandsOn })
            Assert.True(StandingOrders.Match(StandingOrders.Of(preset)) == preset, $"{preset} matched");
        StandingOrders.Switches mixed = StandingOrders.Of(StandingOrders.Preset.Standard);
        mixed[StandingOrders.Switch.StopOnFronts] = true;
        Assert.True(StandingOrders.Match(mixed) == StandingOrders.Preset.Custom && StandingOrders.Of(StandingOrders.Preset.Custom) == null, "any other mix: Custom");
        Assert.True(StandingOrders.Name(StandingOrders.Preset.FewInterruptions) == "Few interruptions" && StandingOrders.Name(StandingOrders.Preset.HandsOn) == "Hands-on", "the names");
    }

    // F7: every word typed in a test's texts, any case; pins toggled as a row (a folded row's choices together), kept to the most, dropped when
    // the menu no longer has them; the log newest first, kept short.
    public static void ExerciseControlSearchesPinsAndLogs()
    {
        Assert.True(ExerciseControl.Matches("", new[] { "x" }) && ExerciseControl.Matches("  ", null), "nothing typed: everything");
        Assert.True(ExerciseControl.Matches("PROMOTE", new[] { "Promote me now", "Career: the points" }) && ExerciseControl.Matches("war will", new[] { "Our war will -10" })
                    && ExerciseControl.Matches("sink flag", new[] { "Sink my flagship" }) && !ExerciseControl.Matches("sink tanker", new[] { "Sink my flagship" }),
                    "every word, any case");
        Assert.True(ExerciseControl.Matches("career", new[] { "Give 50 promotion points", null, "CAREER" }), "the group's name counts");
        var pins = new List<string> { "a" };
        Assert.True(ExerciseControl.TogglePins(pins, new[] { "b", "c" }) && pins.SequenceEqual(new[] { "a", "b", "c" }), "a folded row pins its choices");
        Assert.True(ExerciseControl.TogglePins(pins, new[] { "c", "d" }) && pins.SequenceEqual(new[] { "a", "b", "c", "d" }), "pinned while any is not");
        Assert.True(!ExerciseControl.TogglePins(pins, new[] { "b", "c" }) && pins.SequenceEqual(new[] { "a", "d" }), "all pinned: unpinned together");
        for (int i = 0; i < ExerciseControl.PinsMost + 3; i++)
            ExerciseControl.TogglePins(pins, new[] { $"p{i}" });
        Assert.True(pins.Count == ExerciseControl.PinsMost && pins.Last() == $"p{ExerciseControl.PinsMost + 2}" && !pins.Contains("a"), "the oldest go past the most");
        Assert.True(ExerciseControl.Known(new[] { "x", "gone", "y", "x" }, new HashSet<string> { "x", "y" }).SequenceEqual(new[] { "x", "y" }), "unknown pins not shown");
        // ((M1f-3b) A folded row of 20 choices pinned as one entry: the others stay, and it unpins.)
        var mine = new List<string> { "one", "two", "three" };
        Assert.True(ExerciseControl.TogglePins(mine, new[] { ExerciseControl.Id("CAREER", "row: Start") }) && mine.Count == 4 && mine.Take(3).SequenceEqual(new[] { "one", "two", "three" }),
                    "a folded row: one pin");
        Assert.True(!ExerciseControl.TogglePins(mine, new[] { ExerciseControl.Id("CAREER", "row: Start") }) && mine.SequenceEqual(new[] { "one", "two", "three" }), "and unpinned");
        var log = new List<ExerciseControl.LogLine>();
        for (int i = 0; i < ExerciseControl.LogMost + 5; i++)
            ExerciseControl.Log(log, new ExerciseControl.LogLine { What = $"t{i}", At = DateTime.MinValue.AddMinutes(i) });
        Assert.True(log.Count == ExerciseControl.LogMost && log[0].What == $"t{ExerciseControl.LogMost + 4}", "newest first, kept short");
        Assert.True(ExerciseControl.Groups.SequenceEqual(new[] { "CAREER", "WAR WILL", "TIME AND EVENTS", "FORCES AND BASES", "COMMANDERS", "MAP AND PERFORMANCE" }), "the six groups");
    }
}

using System.Linq;
using DynamicCampaignMod.Core.Sim;

// (Rework F6b) The task force panel's own logic (Core/Sim/DetailsView): its
// sections (Air wing only with a carrier, Commander only for ours), the one shown falling back to Overview, the unit header's line, the days
// at sea its fuel leaves, the bars, a carrier's aircraft type as a line.
internal static class DetailsViewTests
{
    public static void TheSections()
    {
        var all = DetailsView.Sections(6, carrier: true, ours: true);
        Assert.True(string.Join(",", all.Select(s => s.Key)) == "overview,ships,air,supply,commander" && all[1].Title == "Ships · 6" && all[2].Title == "Air wing",
                    "Overview, Ships · N, Air wing, Supply and damage, Commander");
        var plain = DetailsView.Sections(1, carrier: false, ours: false);
        Assert.True(string.Join(",", plain.Select(s => s.Key)) == "overview,ships,supply", "no carrier: no Air wing; not ours: no Commander");
        Assert.True(DetailsView.Shown("air", plain) == DetailsView.Overview && DetailsView.Shown("supply", plain) == "supply" && DetailsView.Shown(null, plain) == DetailsView.Overview,
                    "a section gone: back to Overview");
    }

    public static void TheHeaderLine()
    {
        Assert.True(DetailsView.HeaderLine("At sea, holding · 161 nm from Sasebo", "No mission", 0.85, 1) == "At sea, holding · 161 nm from Sasebo · No mission · fuel 85 % · weapons 100 %",
                    "the header line");
        Assert.True(DetailsView.HeaderLine("In port, Sasebo", "Mission: guarding Sasebo", null, null) == "In port, Sasebo · Mission: guarding Sasebo · fuel nuclear", "nuclear, unarmed");
        Assert.True(DetailsView.Percent(1.4) == "100 %" && DetailsView.Percent(-1) == "0 %" && DetailsView.Bar(0.5, 200) == 100 && DetailsView.Bar(double.NaN, 200) == 0, "clamped");
    }

    public static void TheDaysAtSea()
    {
        // 50 % of 4,000 nm at 20 kn: 2,000 nm / 480 nm a day; the other ship lasts longer; a nuclear one doesn't count.
        double? days = DetailsView.DaysAtSea(new[] { (0.5, 4000.0, false), (1.0, 6000.0, false), (0.1, 0.0, true) }, 20);
        Assert.True(days != null && System.Math.Abs(days.Value - 2000.0 / 480) < 1e-9, $"the ship that runs dry first ({days})");
        Assert.True(DetailsView.DaysAtSea(new[] { (0.3, 0.0, true) }, 20) == null && DetailsView.DaysAtSea(new[] { (0.5, 4000.0, false) }, 0) == null, "nuclear, or not moving");
        Assert.True(DetailsView.DaysText(4.17, 20) == "about 4.2 days at sea at 20 kn" && DetailsView.DaysText(0.5, 30) == "under a day at sea at 30 kn"
                    && DetailsView.DaysText(null, 20).Contains("nuclear"), "said");
        // ((F6b) In port or holding: at its own cruise, its slowest ship's Ahead Standard, said so.)
        Assert.True(DetailsView.CruiseKnots(new[] { 33.0, 24.0, 0.0 }) == 16 && DetailsView.CruiseKnots(new double[0]) == 0, "the slowest ship's cruise");
        Assert.True(DetailsView.DaysText(4.04, 16, cruise: true) == "about 4 days at sea at 16 kn cruise", "the cruise wording");
    }

    public static void TheWingLine()
    {
        Assert.True(DetailsView.WingLine("F-14A", 8, 2, 4, 24, 0) == "F-14A: 8 ready · 2 arming · 4 airborne · 24 full", "the wing line");
        Assert.True(DetailsView.WingLine("SH-3H", 6, 0, 0, 6, 0) == "SH-3H: 6 ready · 6 full" && DetailsView.WingLine("A-7E", 10, 0, 0, 24, 3).EndsWith("24 full · 3 lost"), "zeros left out, losses said");
    }

    // ((F6b) What the panel's clicks do: a section clicked is shown, one the panel hasn't is refused, and one gone (no
    // carrier any more) falls back to Overview. (M1f: the rules of engagement left DETAILS for the MISSION panel.))
    public static void TheSectionsSwitch()
    {

        var picker = new DetailsView.SectionPicker();
        var withCarrier = DetailsView.Sections(5, carrier: true, ours: true);
        Assert.True(picker.IsShown(DetailsView.Overview), "Overview first");
        Assert.True(picker.Choose(DetailsView.Air, withCarrier) && picker.IsShown(DetailsView.Air) && !picker.IsShown(DetailsView.Overview), "Air wing shown");
        Assert.True(!picker.Choose(DetailsView.Air, withCarrier) && !picker.Choose("nowhere", withCarrier) && picker.IsShown(DetailsView.Air), "the same or an unknown one: no change");
        Assert.True(!picker.Keep(withCarrier) && picker.IsShown(DetailsView.Air), "kept while there");
        Assert.True(picker.Keep(DetailsView.Sections(5, carrier: false, ours: true)) && picker.IsShown(DetailsView.Overview), "the carrier gone: back to Overview");
        Assert.True(!picker.Choose(DetailsView.Commander, DetailsView.Sections(5, false, ours: false)) && picker.Choose(DetailsView.Supply, DetailsView.Sections(5, false, false)),
                    "not ours: no Commander section to switch to");
    }
}

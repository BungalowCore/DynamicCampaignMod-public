using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

// A ship class's air wing changed by the campaign (0.19.1: the Nimitz's F-14s and A-7s become F/A-18s; Data/AirWings).
internal static class AirWingTests
{
    // The Nimitz's wing as the game writes it (CVN-68, 1983), changed as East Asia 1985's campaign.json says: the F-14s and
    // A-7s off, 42 F/A-18s on, the rest as it was; counted for the campaign map; an invalid line refused.
    public static void TheNimitzFliesHornets()
    {
        var nimitz = new Dictionary<string, string>
        {
            ["usn_f-14a"] = "Squadron5,10|Squadron7,10",
            ["usn_a-7e"] = "Squadron7,11|Squadron8,11",
            ["usn_a-6e"] = "Squadron2,11",
            ["usn_e-2c"] = "Squadron6,4",
            ["usn_s-3a"] = "Squadron1,10",
        };
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        Dictionary<string, string> changes = real.airWings["usn_cvn_nimitz"];
        Dictionary<string, string> wing = AirWings.Apply(nimitz, changes);
        Assert.True(!wing.ContainsKey("usn_f-14a") && !wing.ContainsKey("usn_a-7e") && wing["usn_a-6e"] == "Squadron2,11", "F-14s and A-7s off, the rest kept");
        List<(string Aircraft, int Count)> counts = AirWings.Counts(wing);
        Assert.True(counts.Single(c => c.Aircraft == "usn_fa-18a").Count == 42 && counts.Sum(c => c.Count) == 42 + 11 + 4 + 10, string.Join(", ", counts));
        var spec = new ShipSpec { AirWingLines = new Dictionary<string, Dictionary<string, string>> { [""] = wing } };
        Assert.True(spec.AirWingLinesOf("Variant1") == wing && new ShipSpec().AirWingLinesOf(null) == null, "the class's for any hull; none unchanged");
        Assert.True(AirWings.Valid("Squadron1,12|Default,10,Trained") && AirWings.Valid("") && !AirWings.Valid("Squadron1") && !AirWings.Valid("Squadron1,0"), "lines checked");
    }
}

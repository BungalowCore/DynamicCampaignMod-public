using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

// 1.0.1 package 7, the data fixes: guideVictory restored, the Orel's aircraft in the
// Pacific red lists, the Churchill out of 1972, the B-52G's CALCM in 1985, the Delta IIIs gone.
internal static class Package7DataTests
{
    private static readonly string[] Orel = { "wp_taifun", "wp_taifun_ew", "wp_p-42", "wp_p-42_rldn", "wp_mig-23a" };

    // "restore": the unused text line back in the four campaigns (never in the tutorial).
    public static void GuideVictoryIsBackAsAnUnusedLine()
    {
        foreach (string id in new[] { "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            Assert.True(d.texts != null && d.texts.TryGetValue("guideVictory", out string text) && text.StartsWith("The first side to hold every base"), $"{id}: guideVictory");
        }
    }

    // "add", "not the helicopters": the Orel's five fixed-wing types on red's lists of Red Tide and East Asia, priced by the rule.
    public static void TheOrelsAircraftAreOnRedsPacificLists()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            foreach (string unit in Orel)
            {
                Assert.True(d.catalogue.Any(e => e.unit == unit && e.side == "red" && e.aircraft && e.nation == "Soviet"), $"{id}: {unit} on red's list");
                Assert.True(d.values.TryGetValue(unit, out double price) && price > 0, $"{id}: {unit} priced");
            }
        }
    }

    // "remove": no Churchill anywhere in 1972; "Remove, keep the escort": no Delta III in the Pacific, the Victor III bastion escort kept.
    public static void TheChurchillAndTheDeltasAreGone()
    {
        foreach (string id in new[] { "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            Assert.True(d.catalogue.All(e => e.unit != "rn_ssn_churchill") && !d.values.ContainsKey("rn_ssn_churchill")
                        && d.forces.All(f => f.units.All(u => !u.Contains("rn_ssn_churchill"))), $"{id}: no Churchill");
        }
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            Assert.True(d.catalogue.All(e => e.unit != "wp_ssbn_delta3") && !d.values.ContainsKey("wp_ssbn_delta3")
                        && d.forces.All(f => f.name != "Okhotsk SSBN Patrol" && f.units.All(u => !u.Contains("wp_ssbn_delta3"))), $"{id}: no Delta III");
            Assert.True(d.forces.Any(f => f.name == "Okhotsk Bastion Escort"), $"{id}: the Victor III escort kept");
        }
    }

    // "allow": the B-52G's LandAttack (CALCM, the game's LoadoutDate 1986) flown in the 1985 campaigns by "loadoutDates"; the rule changes
    // only the named loadout and only where a campaign names it.
    public static void TheB52sCalcmFliesIn1985()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            var loadouts = new List<LoadoutSpec> { new LoadoutSpec { Name = "StrikeHeavy" }, new LoadoutSpec { Name = "AntiShipHeavy", Year = 1983 }, new LoadoutSpec { Name = "LandAttack", Year = 1986 } };
            LoadoutDates.Apply(d.loadoutDates, "usaf_b-52g", loadouts);
            var spec = new AircraftSpec { IniName = "usaf_b-52g", Loadouts = loadouts };
            Assert.True(spec.LoadoutsIn(1985).Select(l => l.Name).SequenceEqual(new[] { "StrikeHeavy", "AntiShipHeavy", "LandAttack" }), $"{id}: CALCM in 1985");
            Assert.True(LoadoutDates.YearOf(d.loadoutDates, "usaf_b-1b", "LandAttack", 1986) == 1986, "another type untouched");
        }
        CampaignDefinition gap = CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap"));
        Assert.True(LoadoutDates.YearOf(gap.loadoutDates, "usaf_b-52g", "LandAttack", 1986) == 1986, "none named: the game's year");
    }
}

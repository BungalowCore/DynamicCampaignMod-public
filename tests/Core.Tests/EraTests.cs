using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using Newtonsoft.Json.Linq;

// ((1.0.3, d23-era; teimo: "a lot of innacuracies", Testsubject: the F-15A at 39 points in 1972) No type before its year of service in any
// campaign: a campaign's lists (catalogue), its starting forces, its carriers' wings (a line not "" taken off) and its group templates' classes
// name none that came into service after the campaign's start year. The game's own dates (its squadron files' ServiceDate) are not enough:
// the F-15A's is 1972, its first flight, and the A-6E's 1979, the P-3C's 1977 (both flying in 1971 and 1969). So a reviewed table of the
// real first operational year of the types the game dates too early or that a campaign of an earlier year could take for one of its own.
// Stand-ins the game has no period type for stay, named here so a reader knows they were looked at: the E-2C (for the E-2B), the SH-3H
// (for the SH-3D/G), the MiG-27 and Su-24A (the Soviet frontal strike types; no Su-7 or Su-17), the Victor K2 (the K1A tanker), the
// Type 209/1200 (Greece's 209/1100, in service 1971), the Grisha III (the Grisha I), the SH-2F on the Knoxes, Garcias, Brookes and Belknaps
// (the game's wing for the SH-2D of 1972). (The wings the ships really carry are checked too, the game's own for a
// class the campaign doesn't change: in 1972 they hold only the carrier wing, SH-2F, QH-50D, Ka-25, Wasp and Wessex; no FRS.1.)
internal static class EraTests
{
    private static readonly Dictionary<string, int> FirstYear = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["usaf_f-15a"] = 1976,
        ["usaf_f-15c"] = 1979,
        ["usn_f-14a"] = 1974,
        ["usn_s-3a"] = 1974,
        ["usn_fa-18a"] = 1983,
        ["rn_frs1"] = 1980,
        ["raf_gr3"] = 1976,
        ["wp_yak-38"] = 1976,
        ["wp_tu-22m2"] = 1976,
        ["wp_ka-27"] = 1982,
        ["wp_su-24m"] = 1983,
        ["wp_tu-142m"] = 1980,
    };

    // Allowed on purpose, by campaign: the F-15A at Fleet Admiral in both 1972 campaigns (kept at an
    // increased price, 160 an aircraft like the F-14A: a top-rank reward, not a 1972 type).
    private static readonly HashSet<(string Campaign, string Unit)> Allowed = new HashSet<(string, string)>
    {
        ("atlantic_1972_hold_the_gap", "usaf_f-15a"),
        ("atlantic_1972_red_storm_rising", "usaf_f-15a"),
    };

    private static string CampaignsFolder => Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")));

    private static SnapshotCatalog _catalog1972, _catalog1985;
    private static SnapshotCatalog Catalog1972 => _catalog1972 ??= SnapshotCatalog.Load(1972);
    private static SnapshotCatalog Catalog1985 => _catalog1985 ??= SnapshotCatalog.Load(1985);

    public static void NoTypeBeforeItsYearOfService()
    {
        var problems = new List<string>();
        int checkedTypes = 0;
        foreach (string folder in Directory.GetDirectories(CampaignsFolder).Where(d => File.Exists(Path.Combine(d, "campaign.json"))).OrderBy(d => d, StringComparer.Ordinal))
        {
            string name = Path.GetFileName(folder);
            CampaignDefinition d = CampaignDefinition.Load(Path.Combine(folder, "campaign.json"));
            if (d.comingSoon)
                continue;
            int year = d.start.Year;
            var named = new List<(string Unit, string Where)>();
            named.AddRange(d.catalogue.Select(e => (e.unit, "catalogue")));
            foreach (ForceDefinition force in d.forces)
                named.AddRange(force.units.Select(spec => (ForceDefinition.ParseNamed(spec).Unit, $"force {force.name}")));
            foreach (var wing in d.airWings)
                named.AddRange(wing.Value.Where(line => !string.IsNullOrEmpty(line.Value)).Select(line => (line.Key, $"{wing.Key}'s wing")));
            JObject raw = JObject.Parse(File.ReadAllText(Path.Combine(folder, "campaign.json")));
            foreach (JProperty classes in raw.Descendants().OfType<JProperty>().Where(p => p.Name == "classes" && p.Value is JObject))
                named.AddRange(((JObject)classes.Value).Properties().Select(p => (p.Name, "a group template")));
            // (And what the ships named carry into battle: each class's wings as the game gives them (every variant's,
            // the unit snapshot's WingLines), with the campaign's "airWings" changes made (Data/AirWings.Apply: a line "" takes a type off),
            // named ships' own too; a class the campaign never changes flies the game's own wing.)
            SnapshotCatalog catalog = year < 1980 ? Catalog1972 : Catalog1985;
            foreach (string unit in named.Select(n => n.Unit).Where(u => u != null && catalog.Data.Ships.ContainsKey(u)).Distinct().ToList())
            {
                ShipSpec ship = catalog.Data.Ships[unit];
                Dictionary<string, string> changes = d.airWings.TryGetValue(unit, out var change) ? change : new Dictionary<string, string>();
                var wings = ship.WingLines.Select(w => (Where: $"{unit}'s wing{(w.Key.Length > 0 ? $" ({w.Key})" : "")}", Lines: AirWings.Apply(w.Value, changes))).ToList();
                foreach (var hull in AirWings.Named(unit, ship.WingLines, d.airWings))
                    wings.Add(($"{unit} named {hull.Key}'s wing", hull.Value));
                foreach (var (where, lines) in wings)
                    named.AddRange(AirWings.Counts(lines).Select(c => (c.Aircraft, where)));            }
            foreach (var (unit, where) in named)
            {
                checkedTypes++;
                if (unit != null && FirstYear.TryGetValue(unit, out int first) && first > year && !Allowed.Contains((name, unit)))
                    problems.Add($"{name} ({year}): {unit} in {where}, in service from {first}");
            }
        }
        Assert.True(checkedTypes > 500, $"({checkedTypes} names checked)");
        Assert.True(problems.Count == 0, string.Join("; ", problems.Distinct()));
    }
}

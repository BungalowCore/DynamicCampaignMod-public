using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, own ratings) The mod's own AAW / ASuW / ASW ratings (Core/Data/Ratings) against the reference table
// (docs/ratings/ratings-table.csv, made by the proposal's generator from the same snapshot): every row recomputed from the game unit
// snapshot (fixtures/game_units_<year>.json, whose facts UnitCatalog reads in game) gives the table's figures, ships with their air
// group and hull alone, aircraft by loadout.
internal static class RatingsTests
{
    public static string TablePath => Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", "..", "docs", "ratings", "ratings-table.csv");

    // A CSV line's fields (quoted ones with commas and doubled quotes).
    public static List<string> Fields(string line)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                    quoted = false;
                else
                    field.Append(c);
            }
            else if (c == '"')
                quoted = true;
            else if (c == ',')
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
                field.Append(c);
        }
        fields.Add(field.ToString());
        return fields;
    }

    // The table's rows, by column name.
    public static List<Dictionary<string, string>> Table()
    {
        string[] lines = File.ReadAllLines(TablePath);
        List<string> header = Fields(lines[0]);
        return lines.Skip(1).Where(l => l.Length > 0).Select(Fields)
            .Select(f => header.Select((h, i) => (h, v: i < f.Count ? f[i] : "")).ToDictionary(x => x.h, x => x.v)).ToList();
    }

    private static readonly Dictionary<int, SnapshotCatalog> Catalogs = new Dictionary<int, SnapshotCatalog>();

    public static SnapshotCatalog CatalogOf(int year)
    {
        lock (Catalogs)
        {
            if (!Catalogs.TryGetValue(year, out SnapshotCatalog catalog))
                Catalogs[year] = catalog = SnapshotCatalog.Load(year);
            return catalog;
        }
    }

    // Every row of the reference table, recomputed: equal in each of its figures.
    public static void EveryRowOfTheApprovedTable()
    {
        var wrong = new List<string>();
        int rows = 0;
        foreach (Dictionary<string, string> row in Table())
        {
            rows++;
            SnapshotCatalog catalog = CatalogOf(int.Parse(row["year"]));
            string unit = row["unit"], loadout = row["loadout"];
            (int, int, int) ours, expected = (int.Parse(row["our_aaw"]), int.Parse(row["our_asuw"]), int.Parse(row["our_asw"]));
            string what = $"{row["kind"]} {unit} {row["year"]} {loadout}";
            if (row["kind"] == "Ship" || row["kind"] == "Sub")
            {
                ShipSpec spec = catalog.Ship(unit);
                ours = Ratings.Ship(catalog, spec, loadout, wing: spec.AirGroup);
                var hull = Ratings.Ship(catalog, spec, loadout);
                var hullExpected = (int.Parse(row["hull_aaw"]), int.Parse(row["hull_asuw"]), int.Parse(row["hull_asw"]));
                if (hull != hullExpected)
                    wrong.Add($"{what} hull {hull} vs the table's {hullExpected}");
            }
            else
            {
                AircraftSpec aircraft = catalog.Aircraft(unit);
                ours = Ratings.Aircraft(catalog, aircraft, aircraft.Loadouts.First(l => l.Name == loadout));
            }
            if (ours != expected)
                wrong.Add($"{what} {ours} vs the table's {expected}");
        }
        Assert.True(rows == 637, $"the approved table has {rows} rows, 637 expected");
        Assert.True(wrong.Count == 0, $"{wrong.Count} figures differ from the approved table: " + string.Join("; ", wrong.Take(25)));
    }

    // A hull of the 1985 snapshot, full.
    private static Hull Full(SnapshotCatalog catalog, string unitIni)
    {
        var hull = new Hull { Id = 1, UnitIni = unitIni, Name = unitIni };
        Logistics.Fill(hull, catalog.Ship(unitIni));
        return hull;
    }

    // The ammunition rule: a weapon's whole term counts while one round of it is left, none once it is empty; battle damage
    // changes nothing. A Kara (5/4/6, the table; 4/4/6 before step 7b, its chaff of SpoofChance 0.5 now 1.25, not 1, raw 28.2 -> 28.5) with
    // one SA-N-3 left rates as full; out of them, its SA-N-4, guns, ECM and radar stay (AAW 4; the proposal's example said about 2) and its
    // SAMs' anti-ship mode goes; out of SS-N-14 too, its ASW stands on its torpedoes. (Game 0.9.2: AAW 4 out of SA-N-3, where
    // it was 3: her four AK-630s' MissileInterceptChance 20 -> 40 in the game's file, each mount MissileInterceptChance / 100 x 6 raw AAW
    // in the ratings, 4.8 raw where it was 2.4; full she stays 5/4/6.)
    public static void ARatingCountsAWeaponWhileOneRoundIsLeft()
    {
        SnapshotCatalog catalog = CatalogOf(1985);
        Hull kara = Full(catalog, "wp_bpk_kara");
        var full = UnitRatings.Hull(catalog, kara);
        Assert.True(full == (5, 4, 6), $"a full Kara {full} (the table's 5/4/6)");
        kara.Ammo["wp_sa-n-3"] = 1;
        Assert.True(UnitRatings.Hull(catalog, kara) == full, "one SA-N-3 left: the same");
        kara.Damage = 0.6;
        Assert.True(UnitRatings.Hull(catalog, kara) == full, "damaged 60 %: the same");
        kara.Ammo["wp_sa-n-3"] = 0;
        var dry = UnitRatings.Hull(catalog, kara);
        Assert.True(dry.Aaw == 4 && dry.Asuw < full.Asuw && dry.Asw == full.Asw, $"out of SA-N-3: {dry} (AAW 4, less ASuW, ASW as before)");
        kara.Ammo["wp_ss-n-14b"] = 0;
        Assert.True(UnitRatings.Hull(catalog, kara).Asw < full.Asw && UnitRatings.Hull(catalog, kara).Asw > 0, "out of SS-N-14 too: its torpedoes still hunt");
        // (What it fired in a battle fought in part counts as gone: AutoResolve.RatingOf's `spent`.)
        Hull other = Full(catalog, "wp_bpk_kara");
        var unit = new BattleUnit { Tag = "k", SideId = "red", UnitIni = other.UnitIni, Kind = BattleUnitKind.Ship, Hull = other };
        var spent = new Dictionary<string, int> { ["wp_sa-n-3"] = other.Ammo["wp_sa-n-3"] };
        Assert.True(AutoResolve.RatingOf(catalog, unit, spent).Aaw == 4 && AutoResolve.RatingOf(catalog, unit).Aaw == 5, "all its SA-N-3 fired in the battle: AAW 4");
        // An aircraft: a weapon counts while its flight has one left.
        AircraftSpec f14 = catalog.Aircraft("usn_f-14a");
        var fighter = new BattleUnit { Tag = "f", SideId = "blue", UnitIni = "usn_f-14a", Kind = BattleUnitKind.Aircraft, LoadoutName = "AirToAirIntercept" };
        var load = f14.Loadout("AirToAirIntercept").Weapons;
        string phoenix = load.Keys.First(k => catalog.Weapon(k).RangeNm > 60);
        Assert.True(AutoResolve.RatingOf(catalog, fighter).Aaw == 9, "an F-14A with its Phoenix: AAW 9");
        var fired = new Dictionary<string, int> { [phoenix] = load[phoenix] - 1 };
        Assert.True(AutoResolve.RatingOf(catalog, fighter, fired).Aaw == 9, "one Phoenix left: still 9");
        fired[phoenix] = load[phoenix];
        Assert.True(AutoResolve.RatingOf(catalog, fighter, fired).Aaw < 9, "none left: its Phoenix term gone");
    }

    // A carrier's air wing counts in its rating everywhere but inside the auto-resolve's exchange (`wing` false: its aircraft fight there
    // for themselves): Nimitz 8/6/7 with her wing aloft, 6/1/0 her hull alone. (Game 0.9.2: her hull 6/1/0, where the reference
    // table had 5/1/0 until it followed the game: her Phalanx mounts' MissileInterceptChance 40 -> 65 in the game's file, each mount MissileInterceptChance / 100 x 6
    // raw AAW in the ratings, 1.5 raw more a mount; with her wing she stays 8, the scale's top end flattening the same raw gain.)
    public static void ACarriersWingIsLeftOutInsideTheExchange()
    {
        SnapshotCatalog catalog = CatalogOf(1985);
        Hull nimitz = Full(catalog, "usn_cvn_nimitz");
        var unit = new BattleUnit { Tag = "n", SideId = "blue", UnitIni = nimitz.UnitIni, Kind = BattleUnitKind.Ship, Hull = nimitz };
        AutoResolve.Rating with = AutoResolve.RatingOf(catalog, unit), hull = AutoResolve.RatingOf(catalog, unit, wing: false);
        Assert.True((with.Aaw, with.Asuw, with.Asw) == (8, 6, 7) && (hull.Aaw, hull.Asuw, hull.Asw) == (6, 1, 0),
            $"Nimitz with her wing {with.Aaw}/{with.Asuw}/{with.Asw} (8/6/7), her hull {hull.Aaw}/{hull.Asuw}/{hull.Asw} (6/1/0)");
        Assert.True(UnitRatings.Hull(catalog, nimitz, wing: false) == (6, 1, 0) && UnitRatings.Class(catalog, nimitz.UnitIni) == (8, 6, 7), "the same by hull and class");
        // (Her F-14s lost: her AAW falls, her hull's doesn't.)
        CarrierWings.Lose(catalog.Ship(nimitz.UnitIni), nimitz, "usn_f-14a", 24);
        Assert.True(AutoResolve.RatingOf(catalog, unit).Aaw < 8 && AutoResolve.RatingOf(catalog, unit, wing: false).Aaw == 6, "her F-14s lost: lower with her wing only");
    }

    // The auto-resolve's SAM channels are the fire-control channels of the game's data, raw: Ticonderoga 12, Nimitz 24, Kirov
    // 16 (SA-N-6 12 and SA-N-4 4); a ship out of a SAM type no longer has its channels; none without SAMs.
    public static void SamChannelsAreTheGamesFireControlChannels()
    {
        SnapshotCatalog catalog = CatalogOf(1985);
        int Channels(string unit) => WeaponExchange.SamChannelsOf(catalog.Ship(unit), catalog);
        Assert.True(Channels("usn_cg_ticonderoga") == 12 && Channels("usn_cvn_nimitz") == 24 && Channels("wp_rkr_kirov") == 16,
            $"Ticonderoga {Channels("usn_cg_ticonderoga")} (12), Nimitz {Channels("usn_cvn_nimitz")} (24), Kirov {Channels("wp_rkr_kirov")} (16)");
        Assert.True(Channels("usn_dd_gearing") == 0, "a Gearing carries no SAM: none");
        ShipSpec kirov = catalog.Ship("wp_rkr_kirov");
        Assert.True(Ratings.SamChannels(catalog, kirov, has: a => a != "wp_sa-n-6") == 4, "a Kirov out of SA-N-6: its SA-N-4's 4");
        // (A hand-rated test catalogue's ship: half its hand-set AAW, as before 0.26.)
        Assert.True(WeaponExchange.SamChannelsOf(new FixedCatalog().Ship("usn_cg_x"), new FixedCatalog()) == 2, "a hand-rated AAW 3: 2");
    }

    // The role rule: a ship's escort role is its best category when that is 3 or more, so 1972's escorts have roles (a Kashin
    // ASW 4, below the game's 5); a tie gives both (a Sovremenny 5/5/4 an AAW and an anti-surface ship); under 3, none.
    // ((0.26, auto-resolve step 7b) The Sovremenny's SS-N-22 rate on their penetration now (Countermeasures.Penetration: evasiveness 45,
    // ECCM 0.35/0.3, defence bonus 0.15): 5/6/4, an anti-surface ship only; the tie checked on 5/5/4 itself.)
    public static void AnEscortsRoleIsItsBestCategoryFromThree()
    {
        Assert.True(Ratings.RoleIs((2, 1, 4), 2) && !Ratings.RoleIs((2, 1, 4), 0), "2/1/4: an ASW ship");
        Assert.True(Ratings.RoleIs((5, 5, 4), 0) && Ratings.RoleIs((5, 5, 4), 1) && !Ratings.RoleIs((5, 5, 4), 2), "5/5/4: AAW and anti-surface both, not ASW");
        SnapshotCatalog c85 = CatalogOf(1985);
        var sovremenny = Ratings.Ship(c85, c85.Ship("wp_em_sovremenny"), wing: c85.Ship("wp_em_sovremenny").AirGroup);
        Assert.True(sovremenny == (5, 6, 4) && !Ratings.RoleIs(sovremenny, 0) && Ratings.RoleIs(sovremenny, 1) && !Ratings.RoleIs(sovremenny, 2),
            $"Sovremenny {sovremenny}: anti-surface, not AAW nor ASW");
        Assert.True(!Ratings.RoleIs((1, 1, 2), 2), "1/1/2 (a Blackwood): none");
        SnapshotCatalog catalog = CatalogOf(1972);
        Hull kashin = Full(catalog, "wp_bpk_kashin"), coontz = Full(catalog, "usn_ddg_coontz"), knox = Full(catalog, "usn_ff_knox_72");
        Assert.True(UnitRatings.Hull(catalog, kashin).Asw == 4 && catalog.Ship(kashin.UnitIni).GameAsw == 2 && Commander.AswShip(catalog, kashin) && !Commander.AawShip(catalog, kashin),
            "a 1972 Kashin, ASW 4 (the game's 2): an ASW ship, no AAW one");
        Assert.True(Commander.AawShip(catalog, coontz) && !Commander.AawShip(catalog, knox), "a Coontz an AAW ship, a Knox not");
        // (Roles go by the class as built, UnitRatings.Built, so groups stay stable.) Its magazines
        // empty, the Coontz is still an AAW ship and the Kashin still ASW 4 as built, while their live ratings fall.
        foreach (string key in coontz.Ammo.Keys.ToList())
            coontz.Ammo[key] = 0;
        foreach (string key in kashin.Ammo.Keys.ToList())
            kashin.Ammo[key] = 0;
        Assert.True(Commander.AawShip(catalog, coontz) && UnitRatings.Hull(catalog, coontz).Aaw < UnitRatings.Built(catalog, coontz).Aaw,
            "an empty Coontz: still an AAW ship, its live AAW lower");
        Assert.True(UnitRatings.Built(catalog, kashin).Asw == 4 && UnitRatings.Hull(catalog, kashin).Asw == 0 && Commander.AswShip(catalog, kashin)
                    && Commander.StrongEscort(catalog, coontz, 0), "an empty Kashin: ASW 4 as built (0 live), still an ASW ship; the Coontz still strong");
    }

    // The campaign map keeps the game's own ratings (the mod's ratings do not change the campaign map): Detection.AswRated is
    // the game's ASW role or its ASW_Capability 5 or more, whatever the mod's own say (a Long Beach, ASW 5 ours and 0 the game's, is no
    // ASW ship on the map; a Slava, 5 ours and 8 the game's, is).
    public static void TheMapsAswRatingIsTheGames()
    {
        foreach (int year in new[] { 1972, 1985 })
        {
            SnapshotCatalog catalog = CatalogOf(year);
            foreach (ShipSpec spec in catalog.Data.Ships.Values)
                Assert.True(DynamicCampaignMod.Core.Intel.Detection.AswRated(spec) == (spec.HasRole("ASW") || spec.GameAsw >= 5), $"{spec.IniName}: the map's ASW rating the game's");
        }
        SnapshotCatalog c = CatalogOf(1985);
        ShipSpec beach = c.Ship("usn_cgn_long_beach_83"), slava = c.Ship("wp_rkr_slava");
        Assert.True(UnitRatings.Class(c, beach.IniName).Asw == 5 && !DynamicCampaignMod.Core.Intel.Detection.AswRated(beach), "Long Beach: ours 5, the map's no");
        Assert.True(UnitRatings.Class(c, slava.IniName).Asw == 5 && DynamicCampaignMod.Core.Intel.Detection.AswRated(slava), "Slava: ours 5, the map's yes (the game's 8)");
    }

    // (Aegis bonus) A SAM guided by SPY-1 counts x(1 + AegisFactor), by SYR-1 half that bonus: the 1985 Ticonderoga
    // (Default, RIM-66C) AAW 9 (7 without), the Belknap 8 (7), the Kirov, with none, 8; in the exchange the same SAMs carry their share.
    public static void AegisShipsRateAndDefendHigher()
    {
        SnapshotCatalog catalog = CatalogOf(1985);
        ShipSpec tico = catalog.Ship("usn_cg_ticonderoga"), belknap = catalog.Ship("usn_cg_belknap"), kirov = catalog.Ship("wp_rkr_kirov");
        Assert.True(Ratings.Ship(catalog, tico).Aaw == 9 && Ratings.Ship(catalog, belknap).Aaw == 8 && Ratings.Ship(catalog, kirov).Aaw == 8,
            $"Ticonderoga {Ratings.Ship(catalog, tico).Aaw} (9), Belknap {Ratings.Ship(catalog, belknap).Aaw} (8), Kirov {Ratings.Ship(catalog, kirov).Aaw} (8)");
        var t = Ratings.AegisBySam(catalog, tico);
        var b = Ratings.AegisBySam(catalog, belknap);
        Assert.True(t.Count == 1 && t["usn_rim-66c"] == 1 && b.Count > 0 && b.Values.All(v => v == 0.5) && Ratings.AegisBySam(catalog, kirov).Count == 0,
            "SPY-1 the full share, SYR-1 half, the Kirov none");
        // (Out of its SM-2, the bonus goes with them: the ammunition rule.)
        Assert.True(Ratings.Ship(catalog, tico, has: a => a != "usn_rim-66c").Aaw < 7, "out of SM-2: below the bonus-less 7");
    }

    // Merchants (the game's civ_ units) rate nothing, as the reference table leaves them out.
    public static void MerchantsRateNothing()
    {
        SnapshotCatalog catalog = CatalogOf(1985);
        foreach (ShipSpec spec in catalog.Data.Ships.Values.Where(s => s.IniName.StartsWith("civ_")))
            Assert.True(Ratings.Ship(catalog, spec, wing: spec.AirGroup) == (0, 0, 0), $"{spec.IniName} rates nothing");
    }
}

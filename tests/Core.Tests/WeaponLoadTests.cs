using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;

// 0.23, the log's ammunition reads: an Udaloy's SA-N-9
// read 0 rounds (its launchers are only in its "Default" loadout's sections), and in battle the 30 mm of its AK-630s read
// twice the campaign's 8000. The reads are the Game layer's (ShipStores, BattleSession's count); here their rules (WeaponLoad).
internal static class WeaponLoadTests
{
    // A unit ini as the game reads it: sections of keys, each line up to its first comment mark.
    private static Dictionary<string, Dictionary<string, string>> Ini(IEnumerable<string> lines)
    {
        var ini = new Dictionary<string, Dictionary<string, string>>();
        Dictionary<string, string> current = null;
        foreach (string raw in lines)
        {
            string line = IniText.AsGameReads(raw.TrimStart('﻿')).Trim();
            if (line.StartsWith("[") && line.EndsWith("]"))
                ini[line.Substring(1, line.Length - 2)] = current = new Dictionary<string, string>();
            else if (current != null && line.IndexOf('=') > 0)
                current[line.Substring(0, line.IndexOf('=')).Trim()] = line.Substring(line.IndexOf('=') + 1).Trim();
        }
        return ini;
    }

    private static string Section(Dictionary<string, Dictionary<string, string>> ini, int n, string loadout) =>
        WeaponLoad.Section(n, loadout, ini.ContainsKey, (s, k) => ini.TryGetValue(s, out var keys) && keys.ContainsKey(k),
                           (s, k) => ini.TryGetValue(s, out var keys) && keys.TryGetValue(k, out string v) ? v : "");

    // The game's Udaloy: its SA-N-9 in [WeaponSystem1Default] and [WeaponSystem2Default], none in [WeaponSystem1]; the
    // default loadout (null) is read as "Default", as the game names it. Its other systems have no loadout sections.
    public static void AnUdaloysSamsAreInItsDefaultLoadout()
    {
        string path = Path.Combine(TestPaths.Units, "vessels", "wp_bpk_udaloy.ini");
        Assert.True(File.Exists(path), $"the game's Udaloy: {path}");
        var ini = Ini(File.ReadLines(path));
        foreach (int n in new[] { 1, 2 })
        {
            string section = Section(ini, n, null);
            Assert.True(section == $"WeaponSystem{n}Default" && ini[section]["SystemName"] == "SA-N-9", $"system {n} in the default loadout: {section}");
            Assert.True(Section(ini, n, "Default") == section, "the default loadout named");
            Assert.True(Section(ini, n, "Early") == $"WeaponSystem{n}Early" && ini[$"WeaponSystem{n}Early"]["SystemName"] == "SA-N-10",
                $"the Early loadout's MANPADS: {Section(ini, n, "Early")}");
        }
        Assert.True(Section(ini, 3, null) == "WeaponSystem3" && ini["WeaponSystem3"]["SystemName"] == "SS-N-14", $"SS-N-14 in no loadout: {Section(ini, 3, null)}");
        Assert.True(Section(ini, 10, "Late") == "WeaponSystem10", "the AK-630s in every loadout");
    }

    // The game's rule for a loadout's section without a SystemName: the system is dropped, unless it is a hardpoint.
    public static void ALoadoutSectionWithoutASystemDropsIt()
    {
        var ini = Ini(new[]
        {
            "[WeaponSystem1]", "Type=Missile", "SystemName=SA-N-4",
            "[WeaponSystem1Late]", "SubModelsToHide=Osa_Launcher",
            "[WeaponSystem2]", "Type=Hardpoint", "SystemName=Pylon",
            "[WeaponSystem2Late]", "Ammunition=wp_fab-250",
        });
        Assert.True(Section(ini, 1, "Late") == null, $"dropped in Late: {Section(ini, 1, "Late")}");
        Assert.True(Section(ini, 1, null) == "WeaponSystem1", "kept in Default (no section of its own)");
        Assert.True(Section(ini, 2, "Late") == "WeaponSystem2", "a hardpoint keeps its own section");
    }

    // ((Game 0.9 port) A class's loadout named by the campaign (campaign.json "loadouts"): the named
    // one when the class has it, "Default" always (the game's default one); none named, or one the class hasn't got: null, the year's.
    public static void ACampaignNamesTheLoadoutAClassSailsWith()
    {
        var named = new Dictionary<string, string> { ["rn_ssn_valiant"] = "Early", ["rn_ss_oberon"] = "Default", ["rn_ff_leander"] = "Exocet", ["rn_ff_rothesay"] = " " };
        string[] valiant = { "Default", "Early", "Late" };
        Assert.True(WeaponLoad.StartLoadout(named, "rn_ssn_valiant", valiant) == "Early", "the named loadout of a class that has it");
        Assert.True(WeaponLoad.StartLoadout(named, "rn_ss_oberon", new string[0]) == "Default", "the game's default one, named (a class that lists none has it)");
        Assert.True(WeaponLoad.StartLoadout(named, "rn_ff_leander", new[] { "Default", "Late" }) == null, "one the class hasn't got: the year's");
        Assert.True(WeaponLoad.StartLoadout(named, "rn_ff_rothesay", valiant) == null, "none said: the year's");
        Assert.True(WeaponLoad.StartLoadout(named, "rn_ssn_swiftsure", valiant) == null, "a class the campaign doesn't name: the year's");
        Assert.True(WeaponLoad.StartLoadout(null, "rn_ssn_valiant", valiant) == null && WeaponLoad.StartLoadout(named, "rn_ssn_valiant", null) == null,
                    "no campaign names, no loadouts read: the year's");

        string bad = Path.Combine(Path.GetTempPath(), "dcm_loadouts_draft", "bad_loadout.json");
        Directory.CreateDirectory(Path.GetDirectoryName(bad));
        File.WriteAllText(bad, "{ \"name\": \"T\", \"bounds\": { \"latMin\": 30, \"latMax\": 40, \"lonMin\": 20, \"lonMax\": 30 },"
                               + " \"sides\": [ { \"id\": \"blue\", \"name\": \"B\" }, { \"id\": \"red\", \"name\": \"R\" } ],"
                               + " \"loadouts\": { \"rn_ssn_valiant\": \"\" } }");
        try
        {
            CampaignDefinition.Load(bad);
            Assert.True(false, "a class named with no loadout loaded");
        }
        catch (InvalidDataException e)
        {
            Assert.True(e.Message.Contains("\"loadouts\" \"rn_ssn_valiant\""), e.Message);
        }
    }

    // The campaigns' own: every class a campaign names a loadout for is one of its ships (in a force or its Shipyard list), has that
    // loadout in the game's files, and would not sail with it by the year alone (a needless entry hides a change of the game's dates).
    // And the one asked for: both Atlantic 1972 campaigns name the Valiant's Early loadout, which is the Mk 23 and Mk 8 of the time,
    // not the Tigerfish of 1980 that the game's default one carries; her loadouts have no dates in the game's file, which is why the
    // campaign must say. (That she then sails with it is the unit catalogue's read of the game's files, which no test here makes:
    // tools/UnitSnapshot -- --loadouts shows it.)
    public static void TheCampaignsLoadoutsAreTheirClassesOwn()
    {
        foreach (string id in new[] { "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignDefinition c = CampaignDefinition.Load(TestPaths.Campaign(id));
            SnapshotCatalog catalog = SnapshotCatalog.Load(c.start.Year);
            foreach (KeyValuePair<string, string> named in c.loadouts)
            {
                ShipSpec spec = catalog.Ship(named.Key);
                Assert.True(c.forces.Any(f => f.units.Any(u => u == named.Key || u.StartsWith(named.Key + " "))) || c.catalogue.Any(e => e.unit == named.Key),
                            $"{id}: {named.Key} is a class the campaign has, in a force or its Shipyard list");
                Assert.True(WeaponLoad.StartLoadout(c.loadouts, named.Key, spec.Loadouts.Select(l => l.Name)) == named.Value,
                            $"{id}: {named.Key} has the loadout {named.Value} (it has: {string.Join(", ", spec.Loadouts.Select(l => l.Name))})");
                Assert.True(spec.DefaultLoadout != named.Value, $"{id}: {named.Key} sails with {named.Value} by the year {c.start.Year} already");
            }
            if (!id.StartsWith("atlantic_1972"))
                continue;
            Assert.True(c.loadouts.TryGetValue("rn_ssn_valiant", out string fit) && fit == "Early", $"{id}: the Valiant's loadout: {fit}");
            Dictionary<string, int> early = catalog.Ship("rn_ssn_valiant").AmmoFor("Early");
            Assert.True(early.TryGetValue("rn_mark23", out int mk23) && mk23 == 20 && early.TryGetValue("rn_mark8_mod4", out int mk8) && mk8 == 12
                        && !early.Keys.Any(a => a.StartsWith("rn_mark24")),
                        $"{id}: her Early load: {string.Join(", ", early.Select(e => $"{e.Key} {e.Value}"))}");
        }
        string path = Path.Combine(TestPaths.Units, "vessels", "rn_ssn_valiant.ini");
        Assert.True(File.Exists(path), $"the game's Valiant: {path}");
        var ini = Ini(File.ReadLines(path));
        string[] has = ini["WeaponSystems"]["AvailableLoadouts"].Split(',').Select(s => s.Trim()).ToArray();
        Assert.True(has.Contains("Early") && Section(ini, 1, "Early") == "WeaponSystem1Early", $"the game's Valiant has an Early loadout: {string.Join(", ", has)}");
        Assert.True(!ini["WeaponSystems"].Keys.Any(k => k.StartsWith("LoadoutDate_")),
                    "the game dates the Valiant's loadouts now: the year may choose, and the campaigns' \"loadouts\" entry may go");
    }

    // A mount without a magazine copies its own rounds into its loaded ones as it is set up: counted once. The Udaloy's four
    // AK-630s are its 8000 rounds; what it fires comes off the loaded ones.
    public static void AMountsOwnRoundsCountOnce()
    {
        var count = new Dictionary<string, int>();
        for (int i = 0; i < 4; i++)
            WeaponLoad.AddWeapon(count, "wp_cal_30mm", 2000, new Dictionary<string, int> { ["wp_cal_30mm"] = i == 0 ? 1500 : 2000 });
        Assert.True(count["wp_cal_30mm"] == 7500, $"four mounts, one fired 500: {count["wp_cal_30mm"]}");
        // Rounds of its own the loaded ones don't hold (none loaded yet), a launcher's loaded rounds, nothing of its own.
        count.Clear();
        WeaponLoad.AddWeapon(count, "wp_cal_30mm", 2000, new Dictionary<string, int>());
        WeaponLoad.AddWeapon(count, null, 0, new Dictionary<string, int> { ["wp_ss-n-14b"] = 4 });
        Assert.True(count["wp_cal_30mm"] == 2000 && count["wp_ss-n-14b"] == 4 && count.Count == 2, string.Join(", ", count.Select(c => $"{c.Value} {c.Key}")));
    }

    // A depleted mount without a magazine comes into the battle depleted. The game sets its mounts up before it reads the
    // mission's stores (its loaded rounds full then), and reads InternalAmmoCount below its maximum and LoadedAmmunitions
    // (WeaponSystem.LoadAmmoCountFromFile): both written, it counts what the campaign has. One fed from a magazine: its count only.
    public static void ADepletedMountWithoutAMagazineStaysDepleted()
    {
        var keys = WeaponLoad.MountKeys("wp_cal_30mm", 1200, fromMagazine: false).ToDictionary(k => k.Key, k => k.Value);
        int max = 2000, own = max;
        var loaded = new Dictionary<string, int> { ["wp_cal_30mm"] = own };
        if (keys.TryGetValue("InternalAmmoCount", out string internalCount) && int.Parse(internalCount) < max)
            own = int.Parse(internalCount);
        if (keys.TryGetValue("LoadedAmmunitions", out string text))
            foreach (string[] entry in text.Split('|').Select(e => e.Split(',')))
                loaded[entry[0]] = int.Parse(entry[1]);
        Assert.True(own == 1200 && loaded["wp_cal_30mm"] == 1200, $"its own {own}, loaded {loaded["wp_cal_30mm"]}: not refilled to {max}");
        var count = new Dictionary<string, int>();
        WeaponLoad.AddWeapon(count, "wp_cal_30mm", own, loaded);
        Assert.True(count["wp_cal_30mm"] == 1200, $"counted in the battle: {count["wp_cal_30mm"]}");

        var fed = WeaponLoad.MountKeys("wp_100mm_of-58", 40, fromMagazine: true).ToList();
        Assert.True(fed.Count == 1 && fed[0] == ("InternalAmmoCount", "40"), string.Join(", ", fed));
        Assert.True(WeaponLoad.MountKeys("wp_cal_30mm", 0, false).Contains(("LoadedAmmunitions", "wp_cal_30mm,0")), "an empty mount too");
    }
}

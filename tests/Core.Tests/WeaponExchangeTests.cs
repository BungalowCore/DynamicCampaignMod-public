using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.23, the audit's B2a) The auto-resolve fought from a range band for a set number of bands (WeaponExchange.Resolve's
// firstBand and bands), as a battle left fights on from where its units are; by default all bands, as before.
internal static class WeaponExchangeTests
{
    // The fixed catalogue with a Kitty Hawk air group of eight F-14As (its aircraft aloft fight, and are lost by carrier).
    private sealed class WingCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();

        public AircraftSpec Aircraft(string unitIni) => _fixed.Aircraft(unitIni);

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _fixed.Ship(unitIni);
            if (unitIni == "usn_cv_kitty_hawk")
                spec.AirGroup.Add(("usn_f-14a", 8));
            return spec;
        }

        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
        public WeaponSpec Weapon(string ammo) => _fixed.Weapon(ammo);
    }

    // A battle of units made by hand (no campaign: what it gives depends on the exchange alone), tagged "<side>-<ini>-<i>".
    private static BattlePlan Plan(params (string Side, string Ini, int Count, BattleUnitKind Kind, string Loadout)[] units)
    {
        var plan = new BattlePlan { Engagement = new Engagement { Id = 1, PlayerSideId = "blue", EnemySideId = "red" } };
        foreach (var (side, ini, count, kind, loadout) in units)
            for (int i = 0; i < count; i++)
                plan.Units.Add(new BattleUnit { Tag = $"{side}-{ini}-{i}", SideId = side, UnitIni = ini, Kind = kind, LoadoutName = loadout });
        return plan;
    }

    // Two Knoxes with Mk 46 Mod 5s aboard (8 nm), and `more` of ours, against `subs` Kilos.
    private static BattlePlan Hunt(int subs, params (string Side, string Ini, int Count, BattleUnitKind Kind, string Loadout)[] more)
    {
        BattlePlan plan = Plan(new[] { ("blue", "usn_ff_knox", 2, BattleUnitKind.Ship, (string)null) }.Concat(more)
                                   .Append(("red", "wp_ss_kilo", subs, BattleUnitKind.Submarine, null)).ToArray());
        foreach (BattleUnit knox in plan.Units.Where(u => u.UnitIni == "usn_ff_knox"))
        {
            knox.Hull = new Hull { UnitIni = knox.UnitIni };
            foreach (var (ammo, n) in new[] { ("mk46s", 6), ("sam", 20), ("ssm", 4), ("shell", 300) })
                knox.Hull.Ammo[ammo] = n;
        }
        return plan;
    }

    // Three battles that go through every part of the exchange: a carrier group and fighters against destroyers, Backfires
    // and MiGs (strikes, air combat, the carrier's aircraft, missiles and their defence, guns); frigates and P-3s against
    // Kilos (anti-submarine weapons, a submarine's missiles); frigates against a coastal battery and a SAM site.
    private static List<BattlePlan> Battles() => new List<BattlePlan>
    {
        Plan(("blue", "usn_cv_kitty_hawk", 1, BattleUnitKind.Ship, null), ("blue", "usn_ff_knox", 2, BattleUnitKind.Ship, null),
             ("blue", "usn_f-14a", 2, BattleUnitKind.Aircraft, "AirToAir"),
             ("red", "wp_ddg_sovremenny", 2, BattleUnitKind.Ship, null), ("red", "wp_tu-22m2", 4, BattleUnitKind.Aircraft, "AntiShip"),
             ("red", "wp_mig-23mld", 2, BattleUnitKind.Aircraft, "AirToAir")),
        Hunt(2, ("blue", "usn_p-3c", 2, BattleUnitKind.Aircraft, "ASW")),
        Plan(("blue", "usn_ff_knox", 2, BattleUnitKind.Ship, null),
             ("red", "wp_ssm_redut", 1, BattleUnitKind.Land, null), ("red", "wp_sam_sa-2", 1, BattleUnitKind.Land, null)),
    };

    // An outcome in full, as text: hours, losses, rounds fired, damage, carrier aircraft lost and what their magazines gave.
    private static string Canonical(AutoResolve.Outcome o)
    {
        string N(double d) => d.ToString("0.######", CultureInfo.InvariantCulture);
        IEnumerable<KeyValuePair<string, T>> Sorted<T>(IEnumerable<KeyValuePair<string, T>> e) => e.OrderBy(p => p.Key, StringComparer.Ordinal);
        return $"H{N(o.Hours)}|D{string.Join(",", o.Destroyed.OrderBy(t => t, StringComparer.Ordinal))}"
               + $"|F{string.Join(",", Sorted(o.Fired).SelectMany(f => Sorted(f.Value).Select(a => $"{f.Key}:{a.Key}={a.Value}")))}"
               + $"|G{string.Join(",", Sorted(o.Damage).Select(d => $"{d.Key}={N(d.Value)}"))}"
               + $"|W{string.Join(",", o.AirWingLost.Select(l => $"{l.SideId}/{l.CarrierTag}/{l.UnitIni}").OrderBy(s => s, StringComparer.Ordinal))}"
               + $"|U{string.Join(",", Sorted(o.WingUsed).Select(w => $"{w.Key}={N(w.Value.Points)}:{string.Join(";", Sorted(w.Value.Stores).Select(s => $"{s.Key}={s.Value}"))}"))}";
    }

    // (FNV-1a, 64 bits: the same in every run, unlike string.GetHashCode.)
    private static string Digest(IEnumerable<string> lines)
    {
        ulong hash = 14695981039346656037;
        foreach (char c in string.Join("\n", lines))
        {
            hash ^= c;
            hash *= 1099511628211;
        }
        return hash.ToString("X16", CultureInfo.InvariantCulture);
    }

    // The default is the auto-resolve as it was: the three battles, 25 seeds each, give what they gave before firstBand and
    // bands were added (the digest pinned on that code; a change meant to alter the exchange pins it again), and the same as
    // all Rounds bands from the first, asked for.
    // ((0.26, auto-resolve step 3) Over LongAamCatalog: D7 has air-to-air missiles fire only in the bands they reach, the fixture's 20 nm
    // "aam" in the 12 and 3 nm bands alone, after the raid has struck and the fighters gone home, so no carrier aircraft would be lost.)
    public static void DefaultOverloadEqualsOldPath()
    {
        var catalog = new LongAamCatalog(new WingCatalog());
        List<BattlePlan> battles = Battles();
        var lines = new List<string>();
        for (int i = 0; i < battles.Count; i++)
            for (int seed = 0; seed < 25; seed++)
            {
                string byDefault = Canonical(AutoResolve.Resolve(battles[i], catalog, seed));
                string asked = Canonical(AutoResolve.Resolve(battles[i], catalog, seed, firstBand: WeaponExchange.Band(100), bands: AutoResolve.Rounds));
                Assert.True(asked == byDefault, $"battle {i}, seed {seed}: all bands asked for {asked}, by default {byDefault}");
                lines.Add($"{i}/{seed}:{byDefault}");
            }
        Assert.True(lines.Any(l => l.Contains(":H2.5|")) && lines.Any(l => l.Contains("|W") && !l.Contains("|W|")), "(the battles go the distance, carrier aircraft are lost)");
        // (0.23: pinned again for aircraft going home when done and fighters' self-defence. It still holds with the
        // stand-off release, WeaponExchange.ReleaseNm, and with stand-off raids in at once, Arrival: these plans have no places.)
        // ((0.26, auto-resolve step 3) Pinned again for the clear bugs fixed (the battery's file's
        // missiles, ASW and air-to-air missiles in the bands they reach, one SAM budget a band, the lost's fire in Outcome.Fired, ...).)
        // ((0.26, auto-resolve step 5) Pinned again for the detection step: fire only at what each side
        // sees, the player's ships starting in EMCON, the free band, spotters staying on station; and again for: the free
        // band only when fired unseen, the held side's fighters still meeting strikers, LongAamCatalog's narrower sight.)
        // ((0.26, auto-resolve step 6) Pinned again for step 6: five bands (2.5 h the distance), fire rates from
        // launchers or the flat rates of a catalogue without them, the commander's targets and the doctrines' salvos, pairs of air-to-air
        // missiles, SAMs by formation and doctrine and at any aircraft in reach, damage by chance.)
        // ((0.26, auto-resolve step 7) Pinned again for breaking off: sides and ships breaking off, the
        // parting band, convoys scattering, bingo, a submarine's pursuit, the salvo reserve released by rule 7; outmatched only once in the fight,
        // numerous from two ships beyond the salvos; a submarine pursues only a quarry its side
        // holds, a parting band's pursuer needs something that can hurt the leaver.)
        // ((0.26, auto-resolve step 8) Re-pinned: the tuned constants, MissileHit, the guns' and a submarine's spread, the sonobuoy search.)
        // ((0.26, auto-resolve 10c) Re-pinned: ASW aircraft drop only on a submarine they are over or hold with their
        // own sensors, carrier flights rearm and strike again, a carrier group holds at range: WeaponExchange.CarrierOps.cs; and again for:
        // rearming by ReadyUp alone, ASW aircraft searching where they are, on a barrier ahead.)
        // ((1.0, unit data of game 0.9.x; the close-in mount limit) Re-pinned: a CIWS mount engages at most
        // CiwsEngagementsPerMount of a band's missiles reaching its ship, WeaponExchange.Countermeasures.cs.)
        Assert.True(Digest(lines) == "646B6C72154B8B3D", $"the default path changed: digest {Digest(lines)}");
    }

    // One band at 40 nm, as a battle left after its first half hour with the enemy that far: frigates fire nothing at a
    // submarine there (their ASW weapons in the bands they reach: 0.26), as the bands' rules say, and do at 3 nm; a raid strikes in the band it
    // starts in; a band fought lasts RoundHours, and bands past close range aren't fought.
    public static void OneBandFromWhereTheyAre()
    {
        var catalog = new FixedCatalog();
        BattlePlan hunt = Hunt(1);
        bool ShipAsw(AutoResolve.Outcome o) => hunt.Units.Any(u => u.SideId == "blue" && o.Fired.TryGetValue(u.Tag, out var f) && f.ContainsKey("mk46s"));
        for (int seed = 0; seed < 20; seed++)
        {
            AutoResolve.Outcome at40 = AutoResolve.Resolve(hunt, catalog, seed, firstBand: WeaponExchange.Band(40), bands: 1);
            Assert.True(!ShipAsw(at40), $"seed {seed}: frigates fired Mod 5s at a submarine 40 nm off");
            Assert.True(at40.Hours == AutoResolve.RoundHours, $"seed {seed}: one band lasts {at40.Hours} h");
        }
        // ((0.26, auto-resolve step 3, report 4a) Their 8 nm Mod 5s don't reach the 12 nm band: they held their fire only at 40 nm before,
        // "reaches 3 nm" being the check in every band; now they go after it at 3 nm.)
        Assert.True(Enumerable.Range(0, 20).All(seed => !ShipAsw(AutoResolve.Resolve(hunt, catalog, seed, firstBand: WeaponExchange.Band(12), bands: 1))),
            "at 12 nm the frigates' 8 nm Mod 5s don't reach");
        Assert.True(Enumerable.Range(0, 20).Any(seed => ShipAsw(AutoResolve.Resolve(hunt, catalog, seed, firstBand: WeaponExchange.Band(3), bands: 1))),
            "from 3 nm the frigates go after it");

        // Four Backfires with stand-off missiles against a Knox, from 40 nm: each lets go its two, in that band (the Knox's
        // 25 nm SAMs don't reach where they release, 48 nm: 0.23, 80 % of the missiles' 60 nm; 30 before), whether the battle
        // goes on to close range or not.
        BattlePlan raid = Plan(("blue", "usn_ff_knox", 1, BattleUnitKind.Ship, null), ("red", "wp_tu-22m2", 4, BattleUnitKind.Aircraft, "AntiShip"));
        List<BattleUnit> raiders = raid.Units.Where(u => u.SideId == "red").ToList();
        for (int seed = 0; seed < 20; seed++)
            foreach (int bands in new[] { 1, 3 })
            {
                AutoResolve.Outcome outcome = AutoResolve.Resolve(raid, catalog, seed, firstBand: WeaponExchange.Band(40), bands: bands);
                Assert.True(raiders.All(r => outcome.Fired.TryGetValue(r.Tag, out var f) && f.TryGetValue("asm", out int n) && n == 2),
                    $"seed {seed}, {bands} band(s) from 40 nm: the raid struck ({string.Join(", ", raiders.Select(r => outcome.Fired.TryGetValue(r.Tag, out var f) ? string.Join("+", f.Select(a => $"{a.Key} {a.Value}")) : "nothing"))})");
                Assert.True(outcome.Hours > 0 && outcome.Hours <= bands * AutoResolve.RoundHours, $"seed {seed}: {bands} band(s) last {outcome.Hours} h");
            }

        // From 12 nm, four bands asked for: 12 and 3 nm are fought, no more.
        List<double> hours = Enumerable.Range(0, 20).Select(seed => AutoResolve.Resolve(Battles()[2], catalog, seed, firstBand: WeaponExchange.Band(12), bands: AutoResolve.Rounds).Hours).ToList();
        Assert.True(hours.All(h => h > 0 && h <= 2 * AutoResolve.RoundHours) && hours.Contains(2 * AutoResolve.RoundHours),
            $"from 12 nm to close range: {string.Join(", ", hours)} h");
    }
}

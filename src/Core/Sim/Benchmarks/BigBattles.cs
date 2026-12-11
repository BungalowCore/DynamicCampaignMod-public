using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim.Benchmarking;

// (0.26, auto-resolve test menu: four new big mixed battles of real catalogue units of the campaign in use; the
// big battles have no approved ranges) The menu's big mixed battles, built as the benchmarks are (a BattlePlan of units at places, sides
// "blue" and "red", every ship radiating) but of the running campaign: each slot the first of its classes the campaign's catalogue has for
// that side (as the AI dev battles pick theirs, TestBattles.Resolve), a convoy's merchants its side's campaign.json convoys, a beach's
// defences its side's ground garrisons (coastal batteries, SAM sites, troops), each aircraft the first of its loadouts it flies that year.
// A campaign without one of them gets the battle refused with what it lacks. Fought on the campaign's own catalogue (its prices and air
// wings: TestMenu.Prepare), from places (the player's main group at Origin, each other group at its bearing and distance from it):
// - carrier: Kitty Hawk with her wing (the ship flies it: AutoResolve's launch) and four escorts vs a Backfire regiment (10 Tu-22M2) from 300 nm,
//   launched on a fresh contact of the group (BattleUnit.Tracked, as benchmark S1c), and two SSGNs (an Oscar, an Echo II) 80 nm off;
// - convoy: 12 merchants with 4 escorts and a P-3C over them vs 3 submarines on the route ahead (a Victor III, a Kilo, a Tango) at 20-40 nm;
// - landing: an amphibious group (Austin, 3 Newport, Spruance, 2 Perry) 20 nm off a defended beach (2 coastal batteries, 2 SAM sites,
//   3 troops), struck by 6 Tu-16K Badgers from 200 nm and 6 Su-24s from 150 nm (the group tracked, as the raid's target);
// - surface: a Kirov group and a Slava group (120 nm off, 40° apart) vs an Iowa SAG with a Ticonderoga (Iowa, Ticonderoga, 2 Spruance, Perry).
internal sealed class BigBattle
{
    public string Id, Title, Detail;
    public Action<BigBattles.Builder> Build;
}

internal static class BigBattles
{
    public static readonly GeoPoint Origin = new GeoPoint(20, 130);
    private const string B = "blue", R = "red";

    public static readonly List<BigBattle> All = new List<BigBattle>
    {
        new BigBattle
        {
            Id = "big-carrier", Title = "Carrier group vs a Backfire regiment and two SSGNs",
            Detail = "Kitty Hawk with her air wing, a Ticonderoga, 2 Spruance and a Perry against 10 Tu-22M2 from 300 nm and an Oscar and an Echo II 80 nm off.",
            Build = b => b
                .Group(B, "Carrier group", 0, 0)
                .Ships(1, "usn_cv_kitty_hawk", "usn_cvn_nimitz", "usn_cv_america_79", "usn_cv_forrestal_75", "usn_cvn_enterprise")
                .Ships(1, "usn_cg_ticonderoga", "usn_cgn_virginia", "usn_cg_belknap", "usn_cg_leahy")
                .Ships(2, "usn_dd_spruance", "usn_dd_spruance_abl", "usn_ddg_adams_late", "usn_ddg_adams_late_68")
                .Ships(1, "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84", "usn_ff_knox_72")
                .Tracked()
                .Group(R, "Backfire regiment", 90, 300).Aircraft(10, new[] { "AntiShip", "Strike", "StrikeLongRange" }, "wp_tu-22m2", "wp_tu-16k")
                .Group(R, "SSGN 1", 80, 80).Ships(1, "wp_ssgn_oscar1", "wp_ssgn_charlie2", "wp_ssgn_echo2", "wp_ssgn_charlie1")
                .Group(R, "SSGN 2", 100, 80).Ships(1, "wp_ssgn_echo2", "wp_ssgn_charlie1", "wp_ssgn_charlie2"),
        },
        new BigBattle
        {
            Id = "big-convoy", Title = "Convoy through a submarine line",
            Detail = "12 merchants with 4 escorts and a P-3C over them against 3 submarines (a Victor III, a Kilo, a Tango) on the route ahead, 20 to 40 nm.",
            Build = b => b
                .Group(B, "Convoy", 0, 0).Merchants(12)
                .Ships(1, "usn_dd_spruance", "usn_ddg_adams_late", "usn_ddg_adams_late_68", "usn_ff_garcia")
                .Ships(1, "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84", "usn_ff_knox_72")
                .Ships(1, "usn_ff_knox_84", "usn_ff_knox_72", "usn_ff_garcia")
                .Ships(1, "usn_ff_garcia", "usn_ff_knox_84", "usn_ff_knox_72")
                .Group(B, "P-3C", 0, 0).Aircraft(1, new[] { "ASW" }, "usn_p-3c")
                .Group(R, "Submarine 1", 0, 20).Ships(1, "wp_ssn_victor3", "wp_ssn_victor2", "wp_ssn_victor1")
                .Group(R, "Submarine 2", 340, 30).Ships(1, "wp_ss_kilo", "wp_ss_tango", "wp_ss_foxtrot")
                .Group(R, "Submarine 3", 20, 40).Ships(1, "wp_ss_tango", "wp_ss_foxtrot", "wp_ss_kilo"),
        },
        new BigBattle
        {
            Id = "big-landing", Title = "Landing on a defended beach under air attack",
            Detail = "An Austin, 3 Newport, a Spruance and 2 Perry 20 nm off a beach held by 2 coastal batteries, 2 SAM sites and 3 troops, struck by 6 Badgers and 6 Su-24s.",
            Build = b => b
                .Group(B, "Landing group", 0, 0)
                .Ships(1, "usn_lpd_austin", "usn_lka_charleston", "usn_lst_newport")
                .Ships(3, "usn_lst_newport")
                .Ships(1, "usn_dd_spruance", "usn_ddg_adams_late", "usn_ddg_adams_late_68")
                .Ships(2, "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84", "usn_ff_knox_72")
                .Tracked()
                .Group(R, "Beach defences", 0, 20).Beach(batteries: 2, sams: 2, troops: 3)
                .Group(R, "Badger raid", 30, 200).Aircraft(6, new[] { "Strike", "StrikeLongRange", "StrikeHeavy" }, "wp_tu-16k")
                .Group(R, "Su-24 strike", 330, 150).Aircraft(6, new[] { "AntiShip", "Strike", "StrikeLongRange" }, "wp_su-24m", "wp_su-24a", "wp_mig-27"),
        },
        new BigBattle
        {
            Id = "big-surface", Title = "Kirov and Slava groups vs an Iowa SAG",
            Detail = "A Kirov group (Kirov, Sovremenny, Udaloy) and a Slava group (Slava, Sovremenny, Krivak) 120 nm off against an Iowa, a Ticonderoga, 2 Spruance and a Perry.",
            Build = b => b
                .Group(B, "Iowa SAG", 0, 0)
                .Ships(1, "usn_bb_iowa")
                .Ships(1, "usn_cg_ticonderoga", "usn_cgn_virginia", "usn_cg_belknap")
                .Ships(2, "usn_dd_spruance", "usn_dd_spruance_abl", "usn_ddg_adams_late")
                .Ships(1, "usn_ffg_oliver_hazard_perry", "usn_ff_knox_84")
                .Group(R, "Kirov group", 340, 120)
                .Ships(1, "wp_rkr_kirov")
                .Ships(1, "wp_em_sovremenny", "wp_bpk_udaloy")
                .Ships(1, "wp_bpk_udaloy", "wp_skr_krivak2")
                .Group(R, "Slava group", 20, 120)
                .Ships(1, "wp_rkr_slava")
                .Ships(1, "wp_em_sovremenny", "wp_bpk_udaloy")
                .Ships(1, "wp_skr_krivak2", "wp_skr_krivak1"),
        },
    };

    public static BigBattle Of(string id) => All.FirstOrDefault(b => b.Id == id);

    // The battle in this campaign (its plan, blue the player's, fought on `catalog`), or why not (`refused`: what the campaign lacks).
    public static BattlePlan Build(BigBattle battle, CampaignDefinition definition, IUnitCatalog catalog, DateTime at, out string refused)
    {
        var sides = new HashSet<string>(definition.sides.Select(s => s.id));
        if (!sides.Contains(B) || !sides.Contains(R))
        {
            refused = "this campaign has no sides \"blue\" and \"red\"";
            return null;
        }
        var builder = new Builder(definition, catalog, at);
        battle.Build(builder);
        if (builder.Missing.Count > 0)
        {
            List<string> missing = builder.Missing.Distinct().ToList();
            refused = $"this campaign has no {string.Join(", ", missing.Take(4))}{(missing.Count > 4 ? $" and {missing.Count - 4} more" : "")}";
            return null;
        }
        refused = null;
        return builder.Plan;
    }

    // The plan made slot by slot: a group (its side, name, place), then its units, each the first of its candidates the campaign has.
    internal sealed class Builder
    {
        private readonly CampaignDefinition _definition;
        private readonly IUnitCatalog _catalog;
        public readonly BattlePlan Plan;
        public readonly List<string> Missing = new List<string>();
        private string _side, _group;
        private int _groupId;
        private GeoPoint _at;

        public Builder(CampaignDefinition definition, IUnitCatalog catalog, DateTime at)
        {
            _definition = definition;
            _catalog = catalog;
            Plan = new BattlePlan { Engagement = new Engagement { Id = 1, PlayerSideId = B, EnemySideId = R, At = at, Point = Origin } };
        }

        public Builder Group(string side, string name, double bearingDeg, double nm)
        {
            _side = side;
            _group = name;
            _groupId++;
            _at = nm <= 0 ? Origin : GeoPoint.Offset(Origin, bearingDeg, nm);
            return this;
        }

        private CatalogueEntry Pick(IEnumerable<string> candidates) =>
            candidates.Select(u => _definition.catalogue.FirstOrDefault(e => e.unit == u && e.side == _side && !e.ground)).FirstOrDefault(e => e != null);

        private string NationOf(string unitIni) =>
            _definition.catalogue.FirstOrDefault(e => e.unit == unitIni && e.side == _side)?.nation ?? _definition.Side(_side)?.nations?.FirstOrDefault();

        private BattleUnit Add(string unitIni, BattleUnitKind kind, string nation)
        {
            var unit = new BattleUnit
            {
                Tag = $"{_side}-{unitIni}-{Plan.Units.Count(u => u.SideId == _side && u.UnitIni == unitIni)}", SideId = _side, UnitIni = unitIni, Kind = kind,
                Nation = nation, GroupId = _groupId, GroupName = _group, Position = _at,
            };
            Plan.Units.Add(unit);
            return unit;
        }

        // Ships or submarines: `count` of the first of `candidates` the campaign's catalogue has for the side; radiating (Silent false, as
        // the benchmarks' "detected" start), a submarine always quiet.
        public Builder Ships(int count, params string[] candidates)
        {
            CatalogueEntry entry = Pick(candidates);
            if (entry == null)
            {
                Missing.Add($"{string.Join(" or ", candidates)} ({_side})");
                return this;
            }
            for (int i = 0; i < count; i++)
            {
                BattleUnit unit = Add(entry.unit, _catalog.IsSubmarine(entry.unit) ? BattleUnitKind.Submarine : BattleUnitKind.Ship, entry.nation);
                unit.Silent = false;
            }
            return this;
        }

        // A convoy's merchants: the side's campaign convoys (convoys.merchants of its first nation that has some), in turn.
        public Builder Merchants(int count)
        {
            List<string> merchants = (_definition.Side(_side)?.nations ?? new List<string>())
                .Select(n => _definition.convoys?.merchants != null && _definition.convoys.merchants.TryGetValue(n, out List<string> m) ? (Nation: n, Units: m) : (n, null))
                .Where(m => m.Units != null && m.Units.Count > 0).Select(m => m.Units).FirstOrDefault();
            if (merchants == null)
            {
                Missing.Add($"{_side} merchants (campaign.json convoys)");
                return this;
            }
            string nation = (_definition.Side(_side)?.nations ?? new List<string>()).FirstOrDefault(n => _definition.convoys.merchants.TryGetValue(n, out List<string> m) && m.Count > 0);
            for (int i = 0; i < count; i++)
                Add(merchants[i % merchants.Count], BattleUnitKind.Ship, nation).Silent = false;
            return this;
        }

        // `count` aircraft of the first of `candidates` the campaign has, in the first of `loadouts` its type flies this year (else its first).
        public Builder Aircraft(int count, string[] loadouts, params string[] candidates)
        {
            CatalogueEntry entry = Pick(candidates);
            if (entry == null)
            {
                Missing.Add($"{string.Join(" or ", candidates)} ({_side})");
                return this;
            }
            AircraftSpec spec = _catalog.Aircraft(entry.unit);
            string loadout = loadouts.FirstOrDefault(l => spec.Loadouts.Any(x => x.Name == l)) ?? spec.Loadouts.FirstOrDefault()?.Name;
            if (loadout == null)
            {
                Missing.Add($"a loadout for the {entry.unit} ({_side})");
                return this;
            }
            for (int i = 0; i < count; i++)
                Add(entry.unit, BattleUnitKind.Aircraft, entry.nation).LoadoutName = loadout;
            return this;
        }

        // The side's units of the group tracked by the other side (a raid launched on a fresh contact of them: Battles.MarkTracks).
        public Builder Tracked()
        {
            foreach (BattleUnit unit in Plan.Units.Where(u => u.GroupId == _groupId && u.Kind == BattleUnitKind.Ship))
                unit.Tracked = true;
            return this;
        }

        // A defended beach: the side's ground garrisons (campaign.json ground) of its first nation that has coastal batteries, each list
        // taken in turn: `batteries` of "garrisons", `sams` of "airDefence", `troops` of "troops" (the units ashore, armed from their files
        // and ratings as a base's defences are).
        public Builder Beach(int batteries, int sams, int troops)
        {
            GroundDefinition ground = _definition.ground;
            string nation = (_definition.Side(_side)?.nations ?? new List<string>())
                .FirstOrDefault(n => ground?.garrisons != null && ground.garrisons.TryGetValue(n, out List<string> g) && g.Count > 0);
            if (nation == null)
            {
                Missing.Add($"{_side} coastal defences (campaign.json ground.garrisons)");
                return this;
            }
            void Take(Dictionary<string, List<string>> lists, int count)
            {
                if (lists == null || !lists.TryGetValue(nation, out List<string> units) || units.Count == 0)
                    return;
                for (int i = 0; i < count; i++)
                    Add(units[i % units.Count], BattleUnitKind.Land, nation).BaseId = "test-beach";
            }
            Take(ground.garrisons, batteries);
            Take(ground.airDefence, sams);
            Take(ground.troops, troops);
            return this;
        }
    }
}

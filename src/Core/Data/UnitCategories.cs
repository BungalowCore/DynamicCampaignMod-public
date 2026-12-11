using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Data
{
    // The kinds the Shipyard panel groups the catalogue by, in the order it shows them: ships by the game's type code
    // (its hull classification: CVN, DDG, FFG, SSK...), aircraft by their [AI] Role.
    internal static class UnitCategories
    {
        public static readonly string[] ShipOrder =
            { "Carriers", "Battleships", "Cruisers", "Destroyers", "Frigates and corvettes", "Submarines", "Fast attack craft", "Amphibious", Replenishment, "Other ships" };

        // (0.22, N8: the AOE, AO and AE were under Other ships, hard to find) The ships the
        // campaign makes replenishment ships (campaign.json "replenishment": Sim/Replenishment), whatever their hull code.
        public const string Replenishment = "Replenishment";

        public static string OfShip(string typeAbbr, bool replenishment) => replenishment ? Replenishment : OfShip(typeAbbr);

        // (Kara and Kresta were listed as destroyers) The game's BPK code is two kinds of ship: its long name (language_en/
        // vessel_names Type=BPK,...) is "Missile Cruiser" for the Kara and the Kresta II, "Destroyer" for the Kashin and the Udaloy. The long
        // name is a localised text, so the two cruisers go by their unit. What the build menu, the career start and a request's role show.
        private static readonly HashSet<string> BpkCruisers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "wp_bpk_kara", "wp_bpk_kresta2" };

        public static string OfShip(string unit, string typeAbbr, bool replenishment) =>
            !replenishment && unit != null && BpkCruisers.Contains(unit) ? "Cruisers" : OfShip(typeAbbr, replenishment);

        public static readonly string[] AircraftOrder =
            { "Fighters", "Strike and attack", "Heavy bombers", "Maritime patrol and ASW", "Support", "Other aircraft" };

        // The game's codes (language_en/vessel_names Type), Western and Soviet: CV…, TAVKR carriers; BB… battleships;
        // CG, CL…, DLG, RKR, TARKR, PKR (other C…) cruisers; DD…, BPK, EM destroyers; FF…, FS…, PF, DE, SKR, MPK
        // frigates and corvettes; SS… submarines; PT…, PB, PG…, PC…, FAC, FAB, MRK fast attack craft; L…, APA, BDK
        // amphibious; the rest (auxiliaries, minesweepers, merchants) other ships.
        public static string OfShip(string typeAbbr)
        {
            string t = (typeAbbr ?? "").Trim().ToUpperInvariant();
            if (t.StartsWith("CV") || t == "TAVKR")
                return "Carriers";
            if (t.StartsWith("BB"))
                return "Battleships";
            if (t == "RKR" || t == "TARKR" || t == "PKR" || t == "DLG" || t.StartsWith("C"))
                return "Cruisers";
            if (t.StartsWith("DD") || t == "BPK" || t == "EM")
                return "Destroyers";
            if (t.StartsWith("FF") || t.StartsWith("FS") || t == "PF" || t == "DE" || t == "SKR" || t == "MPK")
                return "Frigates and corvettes";
            if (t.StartsWith("SS"))
                return "Submarines";
            if (t.StartsWith("PT") || t == "PB" || t.StartsWith("PG") || t.StartsWith("PC") || t == "PHM" || t == "FAC" || t == "FAB" || t == "MRK")
                return "Fast attack craft";
            if (t.StartsWith("L") || t == "APA" || t == "AKA" || t == "BDK")
                return "Amphibious";
            return "Other ships";
        }

        // By the role that says most what it is (the game lists several: a P-3C is "MPA,ASW,Bomber,ESM"): fighter first
        // (a fighter-bomber is a fighter), heavy bomber, maritime patrol or ASW (an Orion, an ASW helicopter that can
        // also attack), electronic warfare or early warning (an EA-6B with SEAD), then strike (bomber, attack, SEAD,
        // anti-ship), then the other support roles (reconnaissance, transport, rescue).
        public static string OfAircraft(IEnumerable<string> roles)
        {
            var r = new HashSet<string>(roles ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (r.Contains("Fighter"))
                return "Fighters";
            if (r.Contains("HeavyBomber"))
                return "Heavy bombers";
            if (r.Contains("MPA") || r.Contains("ASW") || r.Contains("MaritimePatrol"))
                return "Maritime patrol and ASW";
            if (r.Contains("EW") || r.Contains("AEW"))
                return "Support";
            if (r.Contains("Bomber") || r.Contains("Attack") || r.Contains("SEAD") || r.Contains("ASuW"))
                return "Strike and attack";
            if (r.Overlaps(new[] { "ESM", "Recon", "Transport", "SAR", "Targeting" }))
                return "Support";
            return "Other aircraft";
        }

        // Where a category comes in its list.
        public static int OrderOf(string category)
        {
            int i = Array.IndexOf(ShipOrder, category);
            if (i >= 0)
                return i;
            i = Array.IndexOf(AircraftOrder, category);
            return i >= 0 ? i : 99;
        }
    }
}

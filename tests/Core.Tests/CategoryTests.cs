using DynamicCampaignMod.Core.Data;

internal static class CategoryTests
{
    // Ships by the game's type codes, Western and Soviet.
    public static void ShipsByTheirTypeCode()
    {
        void Is(string code, string category) => Assert.True(UnitCategories.OfShip(code) == category, $"{code}: {UnitCategories.OfShip(code)}, not {category}");
        Is("CVN", "Carriers"); Is("CVL", "Carriers"); Is("TAVKR", "Carriers");
        Is("BB", "Battleships");
        Is("CGN", "Cruisers"); Is("CLG", "Cruisers"); Is("RKR", "Cruisers"); Is("TARKR", "Cruisers"); Is("DLG", "Cruisers"); Is("PKR", "Cruisers");
        Is("DDG", "Destroyers"); Is("DDH", "Destroyers"); Is("BPK", "Destroyers"); Is("EM", "Destroyers");
        Is("FFG", "Frigates and corvettes"); Is("FS", "Frigates and corvettes"); Is("PF", "Frigates and corvettes"); Is("DE", "Frigates and corvettes");
        Is("SKR", "Frigates and corvettes"); Is("MPK", "Frigates and corvettes");
        Is("SSBN", "Submarines"); Is("SSK", "Submarines"); Is("SS", "Submarines");
        Is("PTG", "Fast attack craft"); Is("PB", "Fast attack craft"); Is("FAC", "Fast attack craft"); Is("MRK", "Fast attack craft");
        Is("LHA", "Amphibious"); Is("LST", "Amphibious"); Is("BDK", "Amphibious"); Is("APA", "Amphibious");
        Is("AOE", "Other ships"); Is("MSO", "Other ships"); Is("MV", "Other ships"); Is("", "Other ships");
        Assert.True(UnitCategories.OrderOf("Carriers") < UnitCategories.OrderOf("Submarines") && UnitCategories.OrderOf("Other ships") < 99, "in their order");
    }

    // (Kara and Kresta were listed as destroyers) The game's BPK code is both: its long name for the Kara and the Kresta II is
    // "Missile Cruiser", for the Kashin and the Udaloy "Destroyer", so the class decides, not the code. A replenishment ship stays one.
    public static void TheKaraAndKrestaIIAreCruisers()
    {
        void Is(string unit, string category) => Assert.True(UnitCategories.OfShip(unit, "BPK", false) == category, $"{unit}: {UnitCategories.OfShip(unit, "BPK", false)}, not {category}");
        Is("wp_bpk_kara", "Cruisers");
        Is("wp_bpk_kresta2", "Cruisers");
        Is("wp_bpk_kashin", "Destroyers");
        Is("wp_bpk_kashin_mod", "Destroyers");
        Is("wp_bpk_udaloy", "Destroyers");
        Assert.True(UnitCategories.OfShip("wp_bpk_kara", "BPK", true) == UnitCategories.Replenishment, "the campaign's own replenishment list first");
    }

    // Aircraft by their roles: a fighter-bomber is a fighter.
    public static void AircraftByTheirRoles()
    {
        void Is(string roles, string category) => Assert.True(UnitCategories.OfAircraft(roles.Split(',')) == category, $"{roles}: {UnitCategories.OfAircraft(roles.Split(','))}");
        Is("Fighter,Bomber", "Fighters");
        Is("HeavyBomber", "Heavy bombers");
        Is("Bomber", "Strike and attack"); Is("Attack", "Strike and attack"); Is("SEAD", "Strike and attack");
        Is("MPA,ASW", "Maritime patrol and ASW"); Is("ASW", "Maritime patrol and ASW");
        Is("AEW", "Support"); Is("SAR", "Support"); Is("Transport", "Support");
        Is("", "Other aircraft");
        // The game's own role lists.
        Is("MPA,ASW,Bomber,ESM", "Maritime patrol and ASW");   // P-3C
        Is("ASW,Bomber", "Maritime patrol and ASW");           // V-19A
        Is("ASW,Attack", "Maritime patrol and ASW");           // Z-8
        Is("ASW,Attack,SAR", "Maritime patrol and ASW");       // SA 321
        Is("EW,ESM,SEAD", "Support");                          // EA-6B
        Is("Recon,Bomber", "Strike and attack");
        Is("Fighter,Bomber,SEAD", "Fighters");
    }
}

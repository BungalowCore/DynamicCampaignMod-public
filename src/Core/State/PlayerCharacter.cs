namespace DynamicCampaignMod.Core.State
{
    // ((Rework M1d) The player's own commander, made on the Career setup screen (or its
    // commander part in Theatre Commander) and saved with the campaign (CampaignState.Player): his name, nationality and navy (the
    // rank titles and the cap), background (surface officer, naval aviator, submariner, ASW specialist, each one F4 personality
    // trait), and portrait (a mod portrait or one of his own pictures). An older save has none: a default
    // is made when it loads (Sim/PlayerCommander.Default). What it shows: Sim/PlayerCommander.)
    internal sealed class PlayerCharacter
    {
        // As he wrote it ("Commander" when left empty).
        public string Name;
        // The nation within his side (campaign.json's nation id, "US") and its navy (navies.json id, "usn").
        public string Nation, Navy;
        // The background (Sim/PlayerCommander.Backgrounds' id: "surface", "aviator", "submariner", "asw") and the personality trait it
        // gives (traits.json id).
        public string Background, Trait;
        // ((Rework M1g-1: one strength and one optional flaw) Trait holds his strength (a personality trait), Flaw his flaw
        // (traits.json id, null for none). An older character's one trait is read as his strength, or as his flaw when it is one
        // (Sim/PlayerCommander.Strength, Flaw).
        public string Flaw;
        // His picture: "mod:<file>" (mod/portraits) or "mine:<file>" (the "My portraits" folder beside the saves); null, or a picture
        // no longer there: no photo.
        public string Portrait;
        // ((Theatre Commander starts as Admiral; renown and medals still unlock the catalogue tiers as before) The lowest rank his
        // title shows (an index into campaign.json "ranks", the Career ladder: 0 Captain, 4 Admiral): Sim/PlayerCommander.RankIndex shows the
        // higher of it and the rank renown gives, which alone unlocks the catalogue's tiers (Shipyards.RankOf). 0 in Career.)
        public int RankFloor;
        // ((1.0.1 package 7, item 6: stored in the save) The setup's tick "Use my pictures for the other
        // commanders": his side's commanders show one of his own pictures each (Sim/CommanderView.PortraitOf). False in an older save.
        public bool PicturesForCommanders;
    }
}

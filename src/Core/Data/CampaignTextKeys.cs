using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Data
{
    // (Campaign editor, the Texts window) Every key the game reads from a campaign.json's "texts"
    // through CampaignDefinition.Text (the Guide's, the victory messages, the end of the war's page, the shipyard's landing line), with the
    // names in braces each fills in. Kept here, in one place, so that the editor offers only keys the game reads ("don't have features the
    // mod doesn't have"): CampaignTextsTests ties the list to the code's call sites, so a key added to the code and not here, or the other way
    // round, fails a test. The intelligence reports' keys ("intel.<name>") are listed apart, by Intel/IntelTexts.
    public static class CampaignTextKeys
    {
        public const string GuidePages = "Guide pages", Messages = "Messages", Other = "Other";

        public sealed class Key
        {
            public string Name, Group;
            public string[] Names;
        }

        private static Key K(string name, string group, params string[] names) => new Key { Name = name, Group = group, Names = names };

        public static readonly IReadOnlyList<Key> All = new List<Key>
        {
            // ((Campaign editor 1.1, P1) No "guideVictory": nothing reads it since 1.0.1 package 7 (CampaignDefinition.KeptUnreadTexts, GuideEntries).)
            K("guideWar", GuidePages), K("guideWarTask", GuidePages), K("guideEnemy", GuidePages),
            K("guideRoad", GuidePages), K("guideCarrierPrices", GuidePages), K("guideLift", GuidePages), K("guideLiftIslands", GuidePages),
            K("guideReplen", GuidePages), K("guideReplenStart", GuidePages), K("guideDeckRates", GuidePages), K("guideTanker", GuidePages),
            K("guideSamReach", GuidePages), K("guideBatteries", GuidePages), K("guideSams", GuidePages),
            K("guideExampleMove", GuidePages), K("guideExampleSplit", GuidePages), K("guideExampleInvade", GuidePages),
            K("guideExampleCarrier", GuidePages), K("guideExampleStrike", GuidePages), K("guideExampleSupply", GuidePages),
            K("guideExampleIntel", GuidePages),
            K("messageVictory", Messages, "enemy", "besides"), K("messageDefeat", Messages, "winner", "besides"),
            K("endingWon", Other), K("endingLost", Other), K("procurementLift", Other),
            // (Merge of test, 1.0.x: the opening situation report's note and its tip, SitrepViewModel.)
            K("sitrepNote", Other), K("sitrepNoteTip", Other),
        };

        public static Key Of(string name) => All.FirstOrDefault(k => k.Name == name);
    }
}

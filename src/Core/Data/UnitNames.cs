namespace DynamicCampaignMod.Core.Data
{
    internal static class UnitNames
    {
        // A weapon or unit with no name anywhere (none in the game's files either): its file key without the nation
        // prefix (up to 5 letters before the first underscore), in capitals: "wp_upk_23-250" -> "UPK 23-250",
        // "usn_mk46_air" -> "MK46 AIR"; a key without such a prefix is kept whole ("dummy" -> "DUMMY").
        public static string Readable(string key)
        {
            if (string.IsNullOrEmpty(key))
                return "";
            int underscore = key.IndexOf('_');
            string rest = underscore > 0 && underscore <= 5 && underscore < key.Length - 1 ? key.Substring(underscore + 1) : key;
            return rest.Replace('_', ' ').Trim().ToUpperInvariant();
        }
    }
}

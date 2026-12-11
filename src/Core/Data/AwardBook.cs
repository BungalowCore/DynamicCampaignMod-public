using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace DynamicCampaignMod.Core.Data
{
    // (Rework M1e, Career mode) The awards the player's commander can earn, read from
    // the mod's own folder (career/awards.json: one ladder for every campaign, tuned without code, as commanders/navies.json):
    // - "awards": each award of the ladder (Navy Cross 40 ... Combat Action Ribbon 2, the unit awards 20/10/5, the service ribbon 3, the
    //   allied awards 3-10): its kind, precedence (the ribbon rack's order, lowest first), promotion points, the game's art (its Pacific Strike
    //   Task Force campaign's medals and ribbons, relative to "artRoot" under the game's StreamingAssets: loaded at run time, never copied), the
    //   stripes a ribbon is drawn with when the art isn't there, and its US Navy name;
    // - "navies": per navies.json id the navy's own name for each award (a Soviet player's Navy Cross is the Order of the Red
    //   Banner) and its citation's wording (who issues it, the line above the award's name, who signs); a navy not listed takes "generic";
    // - "allied": per campaign.json nation, the award its navy gives the player for helping its forces (the JMSDF cordon, the
    //   Australian DSC, Mentioned in Dispatches, the KMT order); a nation not listed gives "allied_generic".
    // Not saved: an award given keeps its name, points and wording (State/ServiceRecord.Award), so a later change of the file never rewrites it.
    public sealed class AwardBook
    {
        public const string Folder = "career", File = "awards.json", Generic = "generic", AlliedGeneric = "allied_generic";
        // The kinds: a personal decoration (one per battle, the highest earned), a unit award to the task force, the service ribbon, an ally's.
        public const string Personal = "personal", Unit = "unit", Service = "service", Allied = "allied";
        public static readonly string[] Kinds = { Personal, Unit, Service, Allied };

        // The game's art folder, under StreamingAssets ("original/..." or a mod's "user/..." override, read in that order by the UI).
        public string artRoot = "campaigns/pacific-strike-task-force/art";
        public List<AwardDefinition> awards = new List<AwardDefinition>();
        public List<NavyAwards> navies = new List<NavyAwards>();
        public List<AlliedAward> allied = new List<AlliedAward>();

        private static readonly Dictionary<string, AwardBook> Loaded = new Dictionary<string, AwardBook>(StringComparer.OrdinalIgnoreCase);

        // The ladder for a campaign: the mod's folder (as CommanderBook.ForCampaign: two up from its campaign.json), else CommanderBook.Fallback's
        // (the tests'); else Builtin.
        // ((The Texts window) With the campaign's own "wording" laid over a copy of it: the mod's book, cached by folder, is never
        // changed, so one campaign's wording never reaches another's.)
        public static AwardBook ForCampaign(string campaignFile, CampaignWording wording = null)
        {
            AwardBook mod = ModBook(campaignFile);
            return wording == null || wording.Empty ? mod : wording.Apply(mod);
        }

        private static AwardBook ModBook(string campaignFile)
        {
            string folder = null;
            if (!string.IsNullOrWhiteSpace(campaignFile))
                folder = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(campaignFile)) ?? "") ?? "");
            foreach (string mod in new[] { folder, CommanderBook.Fallback })
                if (!string.IsNullOrEmpty(mod) && System.IO.File.Exists(Path.Combine(mod, Folder, File)))
                    return Load(mod);
            return Builtin;
        }

        public static AwardBook Load(string modFolder)
        {
            modFolder = Path.GetFullPath(modFolder);
            lock (Loaded)
            {
                if (Loaded.TryGetValue(modFolder, out AwardBook book))
                    return book;
                string file = Path.Combine(modFolder, Folder, File);
                book = JsonConvert.DeserializeObject<AwardBook>(System.IO.File.ReadAllText(file)) ?? new AwardBook();
                book.Validate(file);
                Loaded[modFolder] = book;
                return book;
            }
        }

        // (No file: the ladder with its US Navy names, no art, every navy generic.)
        public static readonly AwardBook Builtin = MakeBuiltin();

        private static AwardBook MakeBuiltin()
        {
            AwardDefinition A(string id, string kind, int precedence, int points, string name) =>
                new AwardDefinition { id = id, kind = kind, precedence = precedence, points = points, name = name, stripes = new List<string> { "#1C3F7A", "#F2C230", "#1C3F7A" } };
            var book = new AwardBook
            {
                awards = new List<AwardDefinition>
                {
                    A(Ids.NavyCross, Personal, 10, 40, "Navy Cross"), A(Ids.DistinguishedService, Personal, 15, 35, "Navy Distinguished Service Medal"),
                    A(Ids.SilverStar, Personal, 20, 25, "Silver Star"), A(Ids.MeritoriousService, Personal, 25, 15, "Meritorious Service Medal"),
                    A(Ids.BronzeStar, Personal, 30, 12, "Bronze Star Medal"), A(Ids.Commendation, Personal, 40, 8, "Navy Commendation Medal"),
                    A(Ids.Achievement, Personal, 50, 4, "Navy Achievement Medal"), A(Ids.CombatAction, Personal, 60, 2, "Combat Action Ribbon"),
                    // (The unit awards that come with a personal medal at half: 10, 5, 3 (20, 10, 5 before).)
                    A(Ids.PresidentialUnit, Unit, 70, 10, "Presidential Unit Citation"), A(Ids.NavyUnit, Unit, 75, 5, "Navy Unit Commendation"),
                    A(Ids.MeritoriousUnit, Unit, 80, 3, "Meritorious Unit Commendation"), A(Ids.SeaService, Service, 90, 3, "Navy Expeditionary Medal"),
                    A(AlliedGeneric, Allied, 100, 3, "Allied Commendation"),
                },
                navies = new List<NavyAwards> { new NavyAwards { id = Generic, issuer = "The Navy", issuance = "has awarded the", signatory = "Chief of the Naval Staff" } },
            };
            book.Validate("(built in)");
            return book;
        }

        // The award ids the rules give (Sim/Awards).
        public static class Ids
        {
            public const string NavyCross = "navy_cross", DistinguishedService = "distinguished_service", SilverStar = "silver_star",
                MeritoriousService = "meritorious_service", BronzeStar = "bronze_star", Commendation = "commendation", Achievement = "achievement",
                CombatAction = "combat_action", PresidentialUnit = "unit_presidential", NavyUnit = "unit_navy", MeritoriousUnit = "unit_meritorious",
                SeaService = "sea_service";

            // Those the rules give by name (every one must be in the file).
            public static readonly string[] Ruled =
            {
                NavyCross, DistinguishedService, SilverStar, MeritoriousService, BronzeStar, Commendation, Achievement, CombatAction,
                PresidentialUnit, NavyUnit, MeritoriousUnit, SeaService, AlliedGeneric,
            };
        }

        // Fail at load naming the problem.
        public void Validate(string file)
        {
            awards ??= new List<AwardDefinition>();
            navies ??= new List<NavyAwards>();
            allied ??= new List<AlliedAward>();
            foreach (AwardDefinition award in awards)
            {
                if (string.IsNullOrWhiteSpace(award?.id) || awards.Count(a => a.id == award.id) > 1)
                    throw new InvalidDataException($"{file}: an award without an \"id\", or one listed twice.");
                if (!Kinds.Contains(award.kind))
                    throw new InvalidDataException($"{file}: award \"{award.id}\" has kind \"{award.kind}\"; one of {string.Join(", ", Kinds)}.");
                if (award.points < 0 || string.IsNullOrWhiteSpace(award.name))
                    throw new InvalidDataException($"{file}: award \"{award.id}\" needs a \"name\" and \"points\" of 0 or more.");
                award.stripes ??= new List<string>();
                if (award.stripes.Count == 0 || award.stripes.Any(s => MapNamesDefinition.ColourOf(s) == null))
                    throw new InvalidDataException($"{file}: award \"{award.id}\" needs \"stripes\", each #RRGGBB (its ribbon drawn without the game's art).");
                award.widths ??= new List<double>();
                if (award.widths.Count != 0 && award.widths.Count != award.stripes.Count)
                    throw new InvalidDataException($"{file}: award \"{award.id}\" has {award.widths.Count} \"widths\" for {award.stripes.Count} stripes.");
            }
            foreach (string id in Ids.Ruled)
                if (Award(id) == null)
                    throw new InvalidDataException($"{file}: the award \"{id}\" is missing.");
            foreach (NavyAwards navy in navies)
            {
                if (string.IsNullOrWhiteSpace(navy?.id) || navies.Count(n => n.id == navy.id) > 1)
                    throw new InvalidDataException($"{file}: a navy without an \"id\", or one listed twice.");
                navy.names ??= new Dictionary<string, string>();
                foreach (string id in navy.names.Keys)
                    if (Award(id) == null)
                        throw new InvalidDataException($"{file}: navy \"{navy.id}\" names the award \"{id}\", which isn't listed.");
            }
            if (Navy(Generic) == null)
                throw new InvalidDataException($"{file}: the navy \"{Generic}\" (any navy not listed) is missing.");
            foreach (AlliedAward ally in allied)
                if (string.IsNullOrWhiteSpace(ally?.nation) || Award(ally.award)?.kind != Allied || (ally.higher != null && Award(ally.higher)?.kind != Allied))
                    throw new InvalidDataException($"{file}: an \"allied\" entry needs a \"nation\" and an \"award\" (and \"higher\") of kind \"{Allied}\".");
        }

        public AwardDefinition Award(string id) => id == null ? null : awards.FirstOrDefault(a => a.id == id);

        public NavyAwards Navy(string id) => id == null ? null : navies.FirstOrDefault(n => n.id == id);

        // A navy's wording, "generic" for one not listed.
        public NavyAwards NavyOrGeneric(string id) => Navy(id) ?? Navy(Generic);

        // An award's name in a navy: its own, else the generic navy's, else the award's (US Navy) name.
        public string NameIn(string navyId, AwardDefinition award)
        {
            if (award == null)
                return null;
            if (Navy(navyId)?.names.TryGetValue(award.id, out string own) == true && !string.IsNullOrWhiteSpace(own))
                return own;
            if (navyId != "usn" && Navy(Generic)?.names.TryGetValue(award.id, out string generic) == true && !string.IsNullOrWhiteSpace(generic))
                return generic;
            return award.name;
        }

        // The award an ally's navy gives (null: the generic one).
        public AlliedAward AllyOf(string nation) => nation == null ? null : allied.FirstOrDefault(a => string.Equals(a.nation, nation, StringComparison.OrdinalIgnoreCase));
    }

    public sealed class AwardDefinition
    {
        public string id, kind, name;
        public int precedence, points;
        // The game's art, relative to AwardBook.artRoot ("medals/navy_cross_medal.png", "ribbons/navy_cross_ribbon.png"); null: none.
        public string medal, ribbon;
        // The ribbon drawn without the art: its stripes left to right (#RRGGBB) and their widths (relative; empty: equal).
        public List<string> stripes = new List<string>();
        public List<double> widths = new List<double>();
        // What earns it ("A carrier or capital ship sunk, or a battle won against clearly superior odds"): reference text for whoever edits the
        // file only, nothing in the game shows it (a citation's words are built from the act, Awards.Give), so a campaign can't reword it.
        public string deed;
    }

    public sealed class NavyAwards
    {
        public string id;
        // The citation: who issues it ("The United States of America"), the line before the award's name ("The President of the United States
        // takes pleasure in presenting the"), who signs ("Secretary of the Navy"); the game's seal under the signature (art path; null: none).
        public string issuer, issuance, signatory, seal;
        public Dictionary<string, string> names = new Dictionary<string, string>();
    }

    public sealed class AlliedAward
    {
        // The ally's campaign.json nation, its award, and (optional) a higher one for a deed of the Silver Star or above (the Australian DSC over
        // a Mention in Despatches); the navy (navies.json id) whose citation wording it takes.
        public string nation, award, higher, navy;
    }
}

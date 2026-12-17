using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace DynamicCampaignMod.Core.Data
{
    // ((Rework F4) The data the player's named commanders are made from, read
    // from the mod's own folder (not a campaign's: every campaign's commanders come from the same lists), so it can be tuned without code:
    // - commanders/navies.json: each navy's campaign.json nations, its colour, its ranks by post (navy
    //   ranks everywhere: a task force or base Captain, a carrier group the one-star, a sector Rear Admiral, a fleet Vice Admiral;
    //   Soviet and PLA equivalents) with their short forms, rank names changed for some years (the US Commodore of 1982-85), and plausible
    //   fictional first and last names (no famous real officers);
    // - commanders/traits.json: the traits (Hearts of Iron 4's kinds, personality, flaw, earned and assignable; decisions only),
    //   each with what it does (its tooltip), the deed and threshold that earns an earned one, the earned traits that open an assignable one,
    //   the traits never drawn with it, and "pending" for those whose effect waits for a later package;
    // - portraits/manifest.json: images dropped in that folder by navy, rank and era, so a
    //   portrait shows without code; none fits, an empty dark frame, NO PHOTO.
    // Not saved (the state keeps the commanders themselves: State/CommanderStaff); read with the campaign (CampaignDefinition.Load).
    public sealed class CommanderBook
    {
        public const string Folder = "commanders", NaviesFile = "navies.json", TraitsFile = "traits.json";
        public const string PortraitsFolder = "portraits", ManifestFile = "manifest.json";
        // The trait kinds and the rank keys by post.
        public const string Personality = "personality", Flaw = "flaw", Earned = "earned", Assignable = "assignable";
        public static readonly string[] Kinds = { Personality, Flaw, Earned, Assignable };
        public const string Captain = "captain", Flag1 = "flag1", RearAdmiral = "rear_admiral", ViceAdmiral = "vice_admiral";
        public static readonly string[] RankKeys = { Captain, Flag1, RearAdmiral, ViceAdmiral };
        // ((Campaign editor 1.1, P2a) A trait's "style", the enemy's way of fighting it gives (AI/EnemyStyle.Parse): the list the load checks and
        // the editor's host serves (GET /api/vocab).)
        public static readonly string[] Styles = { "bold", "careful", "submariner" };

        public List<NavyDefinition> navies = new List<NavyDefinition>();
        public List<TraitDefinition> traits = new List<TraitDefinition>();
        public List<PortraitEntry> portraits = new List<PortraitEntry>();
        // The portraits' folder (null without one): an entry's file is in it.
        [JsonIgnore] public string PortraitsPath;

        // (The tests' campaign isn't in the mod's folder: the folder of the mod they read the lists from instead. ((Campaign editor on the
        // globe) Nor is a player's own (Data/MyCampaigns): the game sets it to the mod's own folder once the main menu is up,
        // Game/Session/GameFiles.UseModFolderFallback.))
        public static string Fallback;

        private static readonly Dictionary<string, CommanderBook> Loaded = new Dictionary<string, CommanderBook>(StringComparer.OrdinalIgnoreCase);

        // The lists for a campaign: the mod's folder (<mod>/dynamic_campaigns/<campaign>/campaign.json: two up), else Fallback's; else the
        // built-in minimum (one plain navy, no traits), so a campaign without them still names its commanders.
        // ((The Texts window) With the campaign's own "wording" laid over a copy of them: the mod's lists, cached by folder, are never
        // changed, so one campaign's wording never reaches another's.)
        public static CommanderBook ForCampaign(string campaignFile, CampaignWording wording = null)
        {
            CommanderBook mod = ModBook(campaignFile);
            return wording == null || wording.Empty ? mod : wording.Apply(mod);
        }

        private static CommanderBook ModBook(string campaignFile)
        {
            string folder = null;
            if (!string.IsNullOrWhiteSpace(campaignFile))
                folder = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(campaignFile)) ?? "") ?? "");
            foreach (string mod in new[] { folder, Fallback })
                if (!string.IsNullOrEmpty(mod) && File.Exists(Path.Combine(mod, Folder, NaviesFile)))
                    return Load(mod);
            return Builtin;
        }

        // The lists in a mod's folder, read once a folder.
        public static CommanderBook Load(string modFolder)
        {
            modFolder = Path.GetFullPath(modFolder);
            lock (Loaded)
            {
                if (Loaded.TryGetValue(modFolder, out CommanderBook book))
                    return book;
                string navies = Path.Combine(modFolder, Folder, NaviesFile), traits = Path.Combine(modFolder, Folder, TraitsFile);
                string manifest = Path.Combine(modFolder, PortraitsFolder, ManifestFile);
                book = new CommanderBook
                {
                    navies = JsonConvert.DeserializeObject<CommanderBook>(File.ReadAllText(navies))?.navies ?? new List<NavyDefinition>(),
                    traits = File.Exists(traits) ? JsonConvert.DeserializeObject<CommanderBook>(File.ReadAllText(traits))?.traits ?? new List<TraitDefinition>() : new List<TraitDefinition>(),
                    portraits = File.Exists(manifest) ? JsonConvert.DeserializeObject<CommanderBook>(File.ReadAllText(manifest))?.portraits ?? new List<PortraitEntry>() : new List<PortraitEntry>(),
                    PortraitsPath = Path.Combine(modFolder, PortraitsFolder),
                };
                book.Validate(navies);
                Loaded[modFolder] = book;
                return book;
            }
        }

        // (No lists found: one plain navy with English ranks and a few names, no traits.)
        public static readonly CommanderBook Builtin = new CommanderBook
        {
            navies = new List<NavyDefinition>
            {
                new NavyDefinition
                {
                    id = "navy", name = "Navy", colour = "#2A3A5A",
                    ranks = new Dictionary<string, string>
                    {
                        [Captain] = "Captain", [Captain + "Short"] = "Capt.", [Flag1] = "Commodore", [Flag1 + "Short"] = "Cdre",
                        [RearAdmiral] = "Rear Admiral", [RearAdmiral + "Short"] = "RAdm", [ViceAdmiral] = "Vice Admiral", [ViceAdmiral + "Short"] = "VAdm",
                    },
                    first = new List<string> { "John", "Peter", "Paul", "Mark", "Henry", "Arthur", "George", "Edward" },
                    last = new List<string> { "Ashford", "Barlow", "Carver", "Denholm", "Ellison", "Forbes", "Garnet", "Hale", "Ingram", "Jarvis" },
                },
            },
        };

        // Fail at load naming the problem, rather than somewhere in a commander's draw.
        public void Validate(string file)
        {
            navies ??= new List<NavyDefinition>();
            traits ??= new List<TraitDefinition>();
            portraits ??= new List<PortraitEntry>();
            if (navies.Count == 0)
                throw new InvalidDataException($"{file}: no \"navies\".");
            foreach (NavyDefinition navy in navies)
            {
                if (string.IsNullOrWhiteSpace(navy?.id) || navies.Count(n => n.id == navy.id) > 1)
                    throw new InvalidDataException($"{file}: a navy without an \"id\", or one listed twice.");
                if (navy.first == null || navy.last == null || navy.first.Count == 0 || navy.last.Count == 0)
                    throw new InvalidDataException($"{file}: navy \"{navy.id}\" needs \"first\" and \"last\" names.");
                foreach (string key in RankKeys)
                    if (navy.ranks == null || !navy.ranks.ContainsKey(key) || !navy.ranks.ContainsKey(key + "Short"))
                        throw new InvalidDataException($"{file}: navy \"{navy.id}\" needs the rank \"{key}\" and \"{key}Short\".");
                if (MapNamesDefinition.ColourOf(navy.colour) == null)
                    throw new InvalidDataException($"{file}: navy \"{navy.id}\"'s \"colour\" is #RRGGBB.");
                navy.nations ??= new List<string>();
                navy.eraRanks ??= new List<EraRanksDefinition>();
            }
            foreach (TraitDefinition trait in traits)
            {
                if (string.IsNullOrWhiteSpace(trait?.id) || traits.Count(t => t.id == trait.id) > 1)
                    throw new InvalidDataException($"traits.json: a trait without an \"id\", or one listed twice.");
                if (!Kinds.Contains(trait.kind))
                    throw new InvalidDataException($"traits.json: \"{trait.id}\" has kind \"{trait.kind}\"; one of {string.Join(", ", Kinds)}.");
                if (trait.kind == Earned && (string.IsNullOrWhiteSpace(trait.deed) || trait.threshold <= 0))
                    throw new InvalidDataException($"traits.json: the earned trait \"{trait.id}\" needs a \"deed\" and a \"threshold\" above 0.");
                trait.excludes ??= new List<string>();
                trait.unlockedBy ??= new List<string>();
                if (trait.excludes.Concat(trait.unlockedBy).Any(id => traits.All(t => t.id != id)))
                    throw new InvalidDataException($"traits.json: \"{trait.id}\" names a trait that isn't listed.");
                if (trait.style != null && !Styles.Contains(trait.style))
                    throw new InvalidDataException($"traits.json: \"{trait.id}\" has style \"{trait.style}\"; one of {string.Join(", ", Styles)}.");
            }
        }

        public NavyDefinition Navy(string id) => navies.FirstOrDefault(n => n.id == id);

        // The navy of a campaign.json nation; null when none lists it.
        public NavyDefinition NavyOfNation(string nation) => nation == null ? null : navies.FirstOrDefault(n => n.nations != null && n.nations.Contains(nation));

        public TraitDefinition Trait(string id) => id == null ? null : traits.FirstOrDefault(t => t.id == id);

        public IEnumerable<TraitDefinition> OfKind(string kind) => traits.Where(t => t.kind == kind);

        // A commander's portrait: the entries fitting the navy, rank and era (the campaign's start year), the one picked by the
        // commander's number among them; null when none fits (no photo). ((Duplicates are fine; the only rule is that the
        // portrait the player chooses does not appear as a duplicate) `except`, the file the player chose, is never picked for anyone else.)
        public PortraitEntry Portrait(string navy, string rank, int year, int personId, string except = null)
        {
            List<PortraitEntry> fit = (portraits ?? new List<PortraitEntry>())
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.file) && (p.navy == null || p.navy == navy) && (p.rank == null || p.rank == rank)
                            && (p.from == null || year >= p.from) && (p.to == null || year <= p.to)
                            && !string.Equals(p.file, except, StringComparison.OrdinalIgnoreCase)).ToList();
            return fit.Count == 0 ? null : fit[(int)((uint)personId % (uint)fit.Count)];
        }

        // An image's full path, or null.
        public string PortraitFile(PortraitEntry entry) => entry == null || PortraitsPath == null ? null : Path.Combine(PortraitsPath, entry.file);
    }

    // (Rework F4) A navy (navies.json).
    public sealed class NavyDefinition
    {
        public string id, name, colour;
        public List<string> nations = new List<string>();
        // By rank key (CommanderBook.RankKeys), and key + "Short" for its short form ("Capt.", "RADM").
        public Dictionary<string, string> ranks = new Dictionary<string, string>();
        public List<EraRanksDefinition> eraRanks = new List<EraRanksDefinition>();
        public List<string> first = new List<string>(), last = new List<string>();
        // ((F4a) Its names printed family name first (Chinese, Japanese, Korean); and the first + last pairs never drawn
        // (famous real people: "Shigeru Yoshida"), written first name first whatever the order printed.)
        public bool familyFirst;
        public List<string> avoid = new List<string>();

        // (Carrier group Commodore in 1985 (the US one-star of 1982-85) / Rear Admiral (lower half) in 1972) A rank's name in a year:
        // the era's own when one covers the year and names it, else the navy's.
        public string Rank(string key, int year, bool shortForm = false)
        {
            string k = shortForm ? key + "Short" : key;
            foreach (EraRanksDefinition era in eraRanks ?? new List<EraRanksDefinition>())
                if (year >= era.from && year <= era.to && era.ranks != null && era.ranks.TryGetValue(k, out string named))
                    return named;
            return ranks != null && ranks.TryGetValue(k, out string own) ? own : key;
        }
    }

    public sealed class EraRanksDefinition
    {
        public int from, to;
        public Dictionary<string, string> ranks = new Dictionary<string, string>();
    }

    // (Rework F4) A trait (traits.json).
    public sealed class TraitDefinition
    {
        public string id, name, kind, text;
        // Optional role-play line for the player's own officer. The effect stays in text.
        public string personalText;
        // An earned trait's deed (State/CommanderDeeds' key) and how many of it earn it.
        public string deed;
        public double threshold;
        // An assignable trait's earned traits, any of which opens it (none: always open).
        public List<string> unlockedBy = new List<string>();
        // Never drawn together with these.
        public List<string> excludes = new List<string>();
        // Its effect waits for this package (those depending on packages not built (mining, naval gunfire) are data with no
        // effect yet); null: in effect.
        public string pending;
        public double weight = 1;
        // ((Rework P8, package T) The game master's style it gives an enemy admiral (AI/EnemyStyle: "bold", "careful", "submariner"; null none);
        // the one line an ENEMY admiral's dossier shows for it when known (Intel/IntelBoard.DossierOf: what it makes him do against the player,
        // in place of `text`, which is written for the player's own commanders); a trait only enemy admirals have (never drawn for the player's
        // commanders nor offered at the Career setup: Commanders.PickTrait, PlayerCommander.Traits).)
        public string style, enemyText;
        public bool enemyOnly;

        [JsonIgnore] public bool InEffect => string.IsNullOrWhiteSpace(pending);
    }

    // (Rework F4) A portrait in the portraits folder (manifest.json): its navy, rank key and years (each left out: any).
    public sealed class PortraitEntry
    {
        public string navy, rank, file;
        public int? from, to;
    }
}

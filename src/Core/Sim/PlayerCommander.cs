using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework M1d, Career mode) The player's own commander (State/
    // PlayerCharacter), pure: the backgrounds and the trait each gives, a name drawn from his navy's list, the default for an older
    // save, his rank as his title shows it (Career: the rank renown gives, as today; Theatre Commander: Admiral at least, the tiers
    // still unlocked by renown alone), "Capt. James Harlan", "Captain, US Navy · Green" and where his picture is.
    internal static class PlayerCommander
    {
        // (Theatre Commander's title: the fifth rank of campaign.json "ranks" (Admiral / Admiral Flota), the one Career.LevelOf gives
        // the Theatre.)
        public const int AdmiralRank = 4;
        public const string Unnamed = "Commander";
        // Where a picture comes from: mod/portraits, or the player's own folder beside the saves.
        public const string ModPrefix = "mod:", MinePrefix = "mine:";
        public const string MyPortraitsFolder = "My portraits";
        // (The navies' rank keys above vice_admiral, read when a navy names them; else the side's campaign.json rank: AdmiralKey.)
        public const string AdmiralKey = "admiral", FleetAdmiralKey = "fleet_admiral";
        // (The longest name the setup screen takes.)
        public const int NameMost = 40;

        // ((The background is a free choice and gives player-only modifiers) Its name and the line that says what it suits;
        // its modifier is Sim/PlayerCrew's (his crews in its domain one step better). No trait of its own any more (the trait is a
        // free choice).
        public sealed class Background
        {
            public string Id, Name, Suits;
            // ((Rework M1f-2: the branch cards) The service record's branch, the card's crew bonus and what it suits, short.)
            public string Branch, Effect, SuitsShort;
        }

        public static readonly IReadOnlyList<Background> Backgrounds = new[]
        {
            new Background { Id = "surface", Name = "Surface officer", Suits = "Suits a task force start: a surface action group of cruisers, destroyers and frigates.",
                             Branch = "Surface Warfare", Effect = "+1 crew step · your surface ships", SuitsShort = "Suits a task force start" },
            new Background { Id = "aviator", Name = "Naval aviator", Suits = "Suits an air base start, and a carrier group later in the war.",
                             Branch = "Naval Aviator", Effect = "+1 crew step · your aircraft", SuitsShort = "Suits an air base start" },
            new Background { Id = "submariner", Name = "Submariner", Suits = "Suits a submarine start, or a task force with a submarine in it.",
                             Branch = "Submariner", Effect = "+1 crew step · your submarines", SuitsShort = "Suits a submarine start" },
            new Background { Id = "asw", Name = "ASW specialist", Suits = "Suits a task force start hunting submarines: frigates and destroyers with helicopters.",
                             Branch = "ASW Specialist", Effect = "+1 crew step · sonar, ASW helicopters and patrol aircraft", SuitsShort = "Suits an ASW group" },
        };

        // A background by id; null for none (an older save's default: no modifier).
        public static Background BackgroundOf(string id) => id == null ? null : Backgrounds.FirstOrDefault(b => b.Id == id);

        // ((Older games play exactly as before) The background of a commander not made on the setup screen (an older
        // save's default): none, no modifier (Sim/PlayerCrew); shown as "No background".
        public const string NoBackground = "none";

        public static string BackgroundName(string id) => BackgroundOf(id)?.Name ?? "No background";

        // ((The trait is a free choice of one trait from F4's personality traits and flaws; role-play only for the player) The traits he
        // may take, personality first, then flaws, in traits.json's order. ((Rework P8, package T6) Never an enemy-only one: Submariner.)
        public static List<TraitDefinition> Traits(CommanderBook book) =>
            (book ?? CommanderBook.Builtin).OfKind(CommanderBook.Personality).Concat((book ?? CommanderBook.Builtin).OfKind(CommanderBook.Flaw)).Where(t => !t.enemyOnly).ToList();

        // His trait as shown: "Cautious (personality)", "Reckless (flaw)"; null for none.
        public static string TraitText(CommanderBook book, string trait) =>
            (book ?? CommanderBook.Builtin).Trait(trait) is TraitDefinition t ? $"{t.name} ({t.kind})" : null;

        // ((Rework M1g-1: one strength and one optional flaw) His strength (PlayerCharacter.Trait when a personality trait) and his
        // flaw (PlayerCharacter.Flaw; an older character's one trait when it is a flaw), or null.
        public static TraitDefinition Strength(CommanderBook book, PlayerCharacter player) =>
            (book ?? CommanderBook.Builtin).Trait(player?.Trait) is TraitDefinition t && t.kind != CommanderBook.Flaw ? t : null;

        public static TraitDefinition Flaw(CommanderBook book, PlayerCharacter player) =>
            (book ?? CommanderBook.Builtin).Trait(player?.Flaw) is TraitDefinition f && f.kind == CommanderBook.Flaw ? f
            : (book ?? CommanderBook.Builtin).Trait(player?.Trait) is TraitDefinition t && t.kind == CommanderBook.Flaw ? t : null;

        // "Aggressive · Poor planner", "Aggressive", "" for none.
        public static string CharacterText(CommanderBook book, PlayerCharacter player) =>
            string.Join(" · ", new[] { Strength(book, player)?.name, Flaw(book, player)?.name }.Where(s => !string.IsNullOrEmpty(s)));

        // --- The navy and the name ---------------------------------------------------------------------------------------------

        // A nation's navy (navies.json), else its side's first nation's, else the book's first (as Commanders.NavyFor).
        public static NavyDefinition NavyOf(CampaignDefinition definition, string nation)
        {
            CommanderBook book = definition?.commanders ?? CommanderBook.Builtin;
            SideDefinition side = definition == null || nation == null ? null : definition.sides.FirstOrDefault(s => s.nations.Contains(nation));
            return book.NavyOfNation(nation)
                   ?? (side?.nations ?? new List<string>()).Select(book.NavyOfNation).FirstOrDefault(n => n != null)
                   ?? book.navies[0];
        }

        // ((The default from a seeded navy name list) A name of `navy`'s lists, drawn by `key` (the same key, the same name), written in
        // the navy's order (family name first for the JMSDF, the PLA Navy); never a pair its "avoid" list names; Unnamed when it has no lists.
        public static string DrawName(NavyDefinition navy, string key)
        {
            if (navy?.first == null || navy.last == null || navy.first.Count == 0 || navy.last.Count == 0)
                return Unnamed;
            var avoid = new HashSet<string>(navy.avoid ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            for (int attempt = 0; attempt < 48; attempt++)
            {
                string first = navy.first[Index($"{key}:first:{attempt}", navy.first.Count)], last = navy.last[Index($"{key}:last:{attempt}", navy.last.Count)];
                if (!avoid.Contains(first + " " + last))
                    return navy.familyFirst ? $"{last} {first}" : $"{first} {last}";
            }
            return navy.familyFirst ? $"{navy.last[0]} {navy.first[0]}" : $"{navy.first[0]} {navy.last[0]}";
        }

        private static int Index(string key, int count) => count <= 0 ? 0 : Math.Min(count - 1, (int)(Commanders.Roll(key) * count));

        // The name as kept: trimmed, at most NameMost characters, Unnamed when empty.
        public static string CleanName(string name)
        {
            string trimmed = (name ?? "").Trim();
            if (trimmed.Length > NameMost)
                trimmed = trimmed.Substring(0, NameMost).TrimEnd();
            return trimmed.Length == 0 ? Unnamed : trimmed;
        }

        // --- The character -----------------------------------------------------------------------------------------------------

        // The commander made on the setup screen: `nation`'s navy, his background (its modifier, PlayerCrew), his trait (one of Traits;
        // anything else: none) and picture, each chosen freely; Admiral at least in Theatre Commander.
        // ((Rework M1g-1: one strength and one optional flaw) `trait` his strength, kept only when a personality trait; `flaw` his
        // flaw, kept only when a flaw; a flaw given as `trait` (the one trait of before) taken as his flaw.
        public static PlayerCharacter Make(CampaignDefinition definition, CampaignMode mode, string nation, string name, string background, string trait = null,
                                           string portrait = null, string flaw = null)
        {
            CommanderBook book = definition?.commanders ?? CommanderBook.Builtin;
            List<TraitDefinition> traits = Traits(book);
            string strength = traits.Any(t => t.id == trait && t.kind != CommanderBook.Flaw) ? trait : null;
            string keptFlaw = traits.Any(t => t.id == flaw && t.kind == CommanderBook.Flaw) ? flaw
                : flaw == null && traits.Any(t => t.id == trait && t.kind == CommanderBook.Flaw) ? trait : null;
            return new PlayerCharacter
            {
                Name = CleanName(name),
                Nation = nation,
                Navy = NavyOf(definition, nation).id,
                Background = BackgroundOf(background)?.Id,
                Trait = strength,
                Flaw = keptFlaw,
                Portrait = string.IsNullOrWhiteSpace(portrait) ? null : portrait,
                RankFloor = mode == CampaignMode.Career ? 0 : AdmiralRank,
            };
        }

        // (An older save with no player character gets a default.) A commander of his Career nation, else his side's first nation that has a
        // navy, named from its list by the game's seed; no background (an older game's crews as they were), no trait;
        // Admiral at least in Theatre Commander.
        public static PlayerCharacter Default(CampaignState state)
        {
            CampaignDefinition definition = state.Definition;
            CommanderBook book = definition?.commanders ?? CommanderBook.Builtin;
            List<string> nations = definition?.Side(state.PlayerSideId)?.nations ?? new List<string>();
            string nation = state.CareerNation ?? nations.FirstOrDefault(n => book.NavyOfNation(n) != null) ?? nations.FirstOrDefault();
            string seed = state.GroupSeed != 0 ? state.GroupSeed.ToString(CultureInfo.InvariantCulture) : definition?.Seed ?? "";
            PlayerCharacter made = Make(definition, state.Mode, nation, DrawName(NavyOf(definition, nation), "player/" + seed), null);
            made.Background = NoBackground;
            return made;
        }

        // His commander: the saved one, else the default (not kept: Ensure keeps it).
        public static PlayerCharacter Of(CampaignState state) => state?.Player ?? (state == null ? null : Default(state));

        // (CampaignSim's constructor: an older save's made now and saved with it from then on.)
        public static void Ensure(CampaignState state)
        {
            if (state != null && state.Player == null)
                state.Player = Default(state);
        }

        public static NavyDefinition NavyOf(CampaignState state, PlayerCharacter player)
        {
            CommanderBook book = Commanders.Book(state);
            return book.Navy(player?.Navy) ?? NavyOf(state?.Definition, player?.Nation);
        }

        // --- His rank ----------------------------------------------------------------------------------------------------------

        // (The rank his title shows, an index into campaign.json "ranks": the rank renown gives (Shipyards.RankOf: the one that unlocks
        // the catalogue's tiers, as today), raised to his RankFloor (Theatre Commander's Admiral), never past the side's last. ((Rework M1b)
        // In Career his rank is his career's alone (promotion by award points, relief: Sim/Promotions), which Shipyards.RankOf returns there;
        // no floor, even for a commander made for Theatre Commander.)
        public static int RankIndex(CampaignState state)
        {
            int renown = Shipyards.RankOf(state, state.PlayerSideId), last = Shipyards.RanksOf(state, state.PlayerSideId).Count - 1;
            int floor = Career.On(state) ? 0 : Of(state)?.RankFloor ?? 0;
            return Math.Max(0, Math.Min(last, Math.Max(renown, floor)));
        }

        // A rank index's navies.json key: Captain, the one-star, Rear Admiral, Vice Admiral, then Admiral and Fleet Admiral (section 5's ladder).
        public static string RankKey(int index) => index switch
        {
            <= 0 => CommanderBook.Captain,
            1 => CommanderBook.Flag1,
            2 => CommanderBook.RearAdmiral,
            3 => CommanderBook.ViceAdmiral,
            4 => AdmiralKey,
            _ => FleetAdmiralKey,
        };

        // The rank's name in his navy ("Captain", "Kapitan 1-go ranga"; "Capt." short); above Vice Admiral the navy's own when navies.json names
        // it, else the side's rank of campaign.json ("Admiral", "Admiral Flota"), shortened by ShortOf.
        public static string RankName(CampaignDefinition definition, NavyDefinition navy, string sideId, int index, int year, bool shortForm = false)
        {
            string key = RankKey(index);
            if (navy != null && Names(navy, key, year))
                return navy.Rank(key, year, shortForm);
            List<RankDefinition> ranks = definition != null && sideId != null && definition.ranks.TryGetValue(sideId, out List<RankDefinition> r) && r.Count > 0 ? r : null;
            string name = ranks?[Math.Max(0, Math.Min(ranks.Count - 1, index))].name ?? (index >= 5 ? "Fleet Admiral" : "Admiral");
            return shortForm ? ShortOf(name) : name;
        }

        // Whether the navy names a rank (its own list or an era's).
        private static bool Names(NavyDefinition navy, string key, int year) =>
            navy.ranks != null && navy.ranks.ContainsKey(key) || (navy.eraRanks ?? new List<EraRanksDefinition>()).Any(e => year >= e.from && year <= e.to && e.ranks != null && e.ranks.ContainsKey(key));

        // The short form of a campaign.json rank above Vice Admiral.
        public static string ShortOf(string rank) => rank switch
        {
            "Admiral" => "Adm.",
            "Fleet Admiral" => "FADM",
            "Admiral Flota" => "Adm. Flota",
            "Admiral Flota Sovetskogo Soyuza" => "Adm. Flota SS",
            _ => rank,
        };

        public static string RankName(CampaignState state, bool shortForm = false) =>
            RankName(state.Definition, NavyOf(state, Of(state)), state.PlayerSideId, RankIndex(state), Commanders.Year(state), shortForm);

        // "Capt. James Harlan", "Adm. Hayashida Hiroshi".
        public static string Title(CampaignState state) => $"{RankName(state, true)} {Of(state).Name}";

        // ((M1f: the Career panel's header lacked the rank) His full rank before his name: "Captain James Harlan", "Rear Admiral
        // (lower half) Hayashida Hiroshi"; his navy's own rank names.)
        public static string FullTitle(CampaignState state) => $"{RankName(state)} {Of(state)?.Name ?? Unnamed}";

        // ((His trait shown wherever the player's commander is shown) "Adm. John Harlan · Cautious".
        // ((Rework M1g-1) Both: "Adm. John Harlan · Cautious · Caustic".)
        public static string TitleAndTrait(CampaignState state) =>
            Title(state) + (CharacterText(Commanders.Book(state), Of(state)) is string c && c.Length > 0 ? $" · {c}" : "");

        // "Captain, US Navy · Green".
        public static string RankLine(string rank, NavyDefinition navy) => $"{rank}, {navy?.name ?? "the navy"} · Green";

        // The mod portrait he chose (its file in mod/portraits), or null: one of his own pictures, or none. No other commander shows it.
        public static string ModFile(PlayerCharacter player) =>
            player?.Portrait != null && player.Portrait.StartsWith(ModPrefix, StringComparison.Ordinal) ? player.Portrait.Substring(ModPrefix.Length) : null;

        // (Where his picture is, or null (no photo): "mod:" in the mod's portraits folder, "mine:" in his own folder; only the
        // file's name is kept, so a save moved to another computer finds the picture by name or shows no photo.
        public static string PortraitPath(string portrait, string modFolder, string mineFolder)
        {
            if (string.IsNullOrWhiteSpace(portrait))
                return null;
            string folder = portrait.StartsWith(ModPrefix, StringComparison.Ordinal) ? modFolder : portrait.StartsWith(MinePrefix, StringComparison.Ordinal) ? mineFolder : null;
            string file = folder == null ? null : System.IO.Path.GetFileName(portrait.Substring(portrait.IndexOf(':') + 1));
            return string.IsNullOrEmpty(file) ? null : System.IO.Path.Combine(folder, file);
        }

        // (Any PNG or JPG put in a "My portraits" folder) Whether a file is one: by its extension.
        public static bool IsPicture(string file)
        {
            string ext = System.IO.Path.GetExtension(file ?? "").ToLowerInvariant();
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg";
        }
    }
}

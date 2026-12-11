using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json;

namespace DynamicCampaignMod.Core.Data
{
    // (Campaign editor, the Texts window) A campaign's own wording of the mod's
    // awards (career/awards.json) and commanders (commanders/traits.json, navies.json): campaign.json "wording", only what the campaign
    // changed. A field left out (or blank) is the mod's. An award or trait the mod hasn't got is an error (what it does is the game's, so a
    // campaign can only reword it); a navy the mod hasn't got is a new navy (name, nations, ranks and names all given); an "awardNavies" navy
    // the mod hasn't got is that navy's own citation wording; an allied award is added by an id of its own. Laid over copies of the mod's
    // books when the campaign loads (CampaignDefinition.FromText), so one campaign's wording never reaches another's, and nothing but the
    // words, points and names changes.
    public sealed class CampaignWording
    {
        public Dictionary<string, AwardWording> awards = new Dictionary<string, AwardWording>();
        public Dictionary<string, AwardNavyWording> awardNavies = new Dictionary<string, AwardNavyWording>();
        public List<AlliedAwardWording> alliedAwards = new List<AlliedAwardWording>();
        public Dictionary<string, TraitWording> traits = new Dictionary<string, TraitWording>();
        public Dictionary<string, NavyWording> navies = new Dictionary<string, NavyWording>();

        // (A new navy's badge colour: navies.json's needs one, which the Texts window doesn't offer; the built-in navy's.)
        public const string NewNavyColour = "#2A3A5A";

        [JsonIgnore]
        public bool Empty => (awards?.Count ?? 0) == 0 && (awardNavies?.Count ?? 0) == 0 && (alliedAwards?.Count ?? 0) == 0
                             && (traits?.Count ?? 0) == 0 && (navies?.Count ?? 0) == 0;

        private static bool Given(string text) => !string.IsNullOrWhiteSpace(text);

        // The rank keys a campaign may word: the four every navy has and the two above them that a navy may name.
        public static readonly string[] WordedRankKeys = CommanderBook.RankKeys.Concat(new[] { PlayerCommander.AdmiralKey, PlayerCommander.FleetAdmiralKey }).ToArray();

        // (Points are a whole number of 0 or more: read as a number so that 2.5 is refused by name, not by the JSON reader's own words.)
        private static bool WholePoints(double? points) => points == null || points >= 0 && points <= int.MaxValue && Math.Floor(points.Value) == points.Value;

        // Refuse, naming the entry, what the game would misread, against the mod's books (`file` the campaign's, for the message).
        public void Validate(string file, AwardBook modAwards, CommanderBook modCommanders)
        {
            awards ??= new Dictionary<string, AwardWording>();
            awardNavies ??= new Dictionary<string, AwardNavyWording>();
            alliedAwards ??= new List<AlliedAwardWording>();
            traits ??= new Dictionary<string, TraitWording>();
            navies ??= new Dictionary<string, NavyWording>();
            string W(string part) => $"{file}: \"wording\" \"{part}\"";
            foreach (var award in awards)
            {
                if (modAwards.Award(award.Key) == null)
                    throw new InvalidDataException($"{W("awards")} has \"{award.Key}\", an award the mod hasn't got (one of {string.Join(", ", modAwards.awards.Select(a => a.id))}).");
                if (award.Value != null && !WholePoints(award.Value.points))
                    throw new InvalidDataException($"{W("awards")} \"{award.Key}\" has \"points\": {award.Value.points}; a whole number of 0 or more.");
            }
            var allied = new HashSet<string>(StringComparer.Ordinal);
            foreach (AlliedAwardWording ally in alliedAwards)
            {
                string id = ally?.id;
                if (!Given(id))
                    throw new InvalidDataException($"{W("alliedAwards")} has an award without an \"id\".");
                if (modAwards.Award(id) != null)
                    throw new InvalidDataException($"{W("alliedAwards")} has \"{id}\", an award of the mod's: reword it under \"awards\" instead.");
                if (!allied.Add(id))
                    throw new InvalidDataException($"{W("alliedAwards")} has \"{id}\" twice.");
                // (No "deed": nothing in the game reads an award's; a citation's words are built from the act itself, Awards.Give.)
                if (!Given(ally.name) || !Given(ally.nation))
                    throw new InvalidDataException($"{W("alliedAwards")} \"{id}\" needs a \"name\" and a \"nation\".");
                if (!WholePoints(ally.points))
                    throw new InvalidDataException($"{W("alliedAwards")} \"{id}\" has \"points\": {ally.points}; a whole number of 0 or more.");
                if ((ally.stripes ?? new List<string>()).Any(s => MapNamesDefinition.ColourOf(s) == null))
                    throw new InvalidDataException($"{W("alliedAwards")} \"{id}\" has \"stripes\" that aren't each #RRGGBB.");
            }
            foreach (var navy in awardNavies)
                foreach (string award in (navy.Value?.names ?? new Dictionary<string, string>()).Keys)
                    if (modAwards.Award(award) == null && !allied.Contains(award))
                        throw new InvalidDataException($"{W("awardNavies")} \"{navy.Key}\" names the award \"{award}\", which neither the mod nor \"alliedAwards\" has.");
            foreach (var trait in traits)
                if (modCommanders.Trait(trait.Key) == null)
                    throw new InvalidDataException($"{W("traits")} has \"{trait.Key}\", a trait the mod hasn't got (what a trait does is the game's: only its words can change).");
            foreach (var navy in navies)
            {
                NavyWording n = navy.Value ?? new NavyWording();
                if (!Given(navy.Key))
                    throw new InvalidDataException($"{W("navies")} has a navy without an id.");
                bool known = modCommanders.Navy(navy.Key) != null;
                if (!known)
                {
                    var missing = new List<string>();
                    if (!Given(n.name)) missing.Add("\"name\"");
                    if (n.nations == null || n.nations.Count(Given) == 0) missing.Add("\"nations\"");
                    if (CommanderBook.RankKeys.Any(k => n.ranks == null || !n.ranks.TryGetValue(k, out string r) || !Given(r)
                                                        || !n.ranks.TryGetValue(k + "Short", out string s) || !Given(s)))
                        missing.Add($"\"ranks\" ({string.Join(", ", CommanderBook.RankKeys.SelectMany(k => new[] { k, k + "Short" }))})");
                    if (n.first == null || n.first.Count(Given) == 0) missing.Add("\"first\" names");
                    if (n.last == null || n.last.Count(Given) == 0) missing.Add("\"last\" names");
                    if (missing.Count > 0)
                        throw new InvalidDataException($"{W("navies")} \"{navy.Key}\" is a new navy (the mod hasn't got it) and needs {string.Join(", ", missing)}.");
                }
                // (The admiral and fleet admiral too: the game reads them when a navy names them (PlayerCommander.RankKey), but they stay
                // optional, so a new navy isn't asked for them above.)
                foreach (var rank in n.ranks ?? new Dictionary<string, string>())
                    if (!WordedRankKeys.Any(k => rank.Key == k || rank.Key == k + "Short"))
                        throw new InvalidDataException($"{W("navies")} \"{navy.Key}\" has the rank \"{rank.Key}\"; one of {string.Join(", ", WordedRankKeys.SelectMany(k => new[] { k, k + "Short" }))}.");
            }
        }

        // The mod's awards with this wording laid over: a copy, the mod's own book untouched.
        public AwardBook Apply(AwardBook mod)
        {
            AwardBook book = JsonConvert.DeserializeObject<AwardBook>(JsonConvert.SerializeObject(mod));
            foreach (var pair in awards ?? new Dictionary<string, AwardWording>())
            {
                AwardDefinition award = book.Award(pair.Key);
                if (award == null || pair.Value == null)
                    continue;
                if (Given(pair.Value.name)) award.name = pair.Value.name;
                if (pair.Value.points != null) award.points = (int)pair.Value.points.Value;
            }
            AwardDefinition generic = book.Award(AwardBook.AlliedGeneric);
            var added = new List<AlliedAward>();
            int precedence = book.awards.Max(a => a.precedence);
            foreach (AlliedAwardWording ally in alliedAwards ?? new List<AlliedAwardWording>())
            {
                book.awards.Add(new AwardDefinition
                {
                    id = ally.id, kind = AwardBook.Allied, name = ally.name, precedence = ++precedence,
                    points = ally.points != null ? (int)ally.points.Value : generic?.points ?? 0,
                    stripes = ally.stripes != null && ally.stripes.Count > 0 ? ally.stripes.ToList() : (generic?.stripes ?? new List<string> { NewNavyColour }).ToList(),
                });
                added.Add(new AlliedAward { nation = ally.nation, award = ally.id, navy = Given(ally.navy) ? ally.navy : null });
            }
            // (The campaign's first: AllyOf takes the first entry of a nation, so a campaign's award for a nation the mod has wins.)
            book.allied = added.Concat(book.allied).ToList();
            foreach (var pair in awardNavies ?? new Dictionary<string, AwardNavyWording>())
            {
                AwardNavyWording w = pair.Value ?? new AwardNavyWording();
                NavyAwards navy = book.Navy(pair.Key);
                if (navy == null)
                {
                    // (A navy's own citation: what it leaves out is the generic navy's.)
                    NavyAwards g = book.Navy(AwardBook.Generic);
                    navy = new NavyAwards { id = pair.Key, issuer = g?.issuer, issuance = g?.issuance, signatory = g?.signatory, seal = g?.seal };
                    book.navies.Add(navy);
                }
                if (Given(w.issuer)) navy.issuer = w.issuer;
                if (Given(w.issuance)) navy.issuance = w.issuance;
                if (Given(w.signatory)) navy.signatory = w.signatory;
                navy.names ??= new Dictionary<string, string>();
                foreach (var name in w.names ?? new Dictionary<string, string>())
                    if (Given(name.Value))
                        navy.names[name.Key] = name.Value;
            }
            book.Validate("(the campaign's wording)");
            return book;
        }

        // The mod's commanders' lists with this wording laid over: a copy (the portraits shared, they aren't changed).
        public CommanderBook Apply(CommanderBook mod)
        {
            var book = new CommanderBook
            {
                navies = JsonConvert.DeserializeObject<List<NavyDefinition>>(JsonConvert.SerializeObject(mod.navies)),
                traits = JsonConvert.DeserializeObject<List<TraitDefinition>>(JsonConvert.SerializeObject(mod.traits)),
                portraits = mod.portraits,
                PortraitsPath = mod.PortraitsPath,
            };
            foreach (var pair in traits ?? new Dictionary<string, TraitWording>())
            {
                TraitDefinition trait = book.Trait(pair.Key);
                if (trait == null || pair.Value == null)
                    continue;
                if (Given(pair.Value.name)) trait.name = pair.Value.name;
                if (Given(pair.Value.text)) trait.text = pair.Value.text;
                if (Given(pair.Value.enemyText)) trait.enemyText = pair.Value.enemyText;
            }
            var added = new List<NavyDefinition>();
            foreach (var pair in navies ?? new Dictionary<string, NavyWording>())
            {
                NavyWording w = pair.Value ?? new NavyWording();
                NavyDefinition navy = book.Navy(pair.Key);
                if (navy == null)
                {
                    navy = new NavyDefinition { id = pair.Key, colour = NewNavyColour };
                    added.Add(navy);
                }
                if (Given(w.name)) navy.name = w.name;
                if (w.nations != null && w.nations.Count(Given) > 0) navy.nations = w.nations.Where(Given).ToList();
                navy.ranks ??= new Dictionary<string, string>();
                foreach (var rank in w.ranks ?? new Dictionary<string, string>())
                    if (Given(rank.Value))
                    {
                        navy.ranks[rank.Key] = rank.Value;
                        // (NavyDefinition.Rank reads an era's word before the navy's (the US Commodore of 1982-85), so the campaign's word
                        // is taken out of every era: it wins in every year, as written.)
                        foreach (EraRanksDefinition era in navy.eraRanks ?? new List<EraRanksDefinition>())
                            era.ranks?.Remove(rank.Key);
                    }
                if (w.first != null && w.first.Count(Given) > 0) navy.first = w.first.Where(Given).ToList();
                if (w.last != null && w.last.Count(Given) > 0) navy.last = w.last.Where(Given).ToList();
            }
            // (The campaign's new navies first: NavyOfNation takes the first navy listing a nation, so a navy the campaign adds for its
            // nations is theirs.)
            book.navies = added.Concat(book.navies).ToList();
            book.Validate("(the campaign's wording)");
            return book;
        }
    }

    public sealed class AwardWording
    {
        public string name;
        public double? points;
    }

    public sealed class AwardNavyWording
    {
        public string issuer, issuance, signatory;
        public Dictionary<string, string> names = new Dictionary<string, string>();
    }

    public sealed class AlliedAwardWording
    {
        public string id, name, nation, navy;
        public double? points;
        public List<string> stripes;
    }

    public sealed class TraitWording
    {
        public string name, text, enemyText;
    }

    public sealed class NavyWording
    {
        public string name;
        public List<string> nations, first, last;
        public Dictionary<string, string> ranks;
    }
}

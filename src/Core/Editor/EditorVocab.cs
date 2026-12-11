using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // ((Campaign editor 1.1, P2a, inventory N14, N2, N3, K6) GET /api/vocab: every closed list the game's loader accepts (or Sim reads by name),
    // taken from the very arrays, constants and enums the loader checks against, at run time: the page offers and checks only these, and keeps
    // no copy of its own (the page suite holds that). Each entry names the rule it mirrors. Made once a host: nothing in it changes while the
    // host runs.
    internal sealed partial class EditorApi
    {
        private static readonly Lazy<JObject> VocabAnswer = new Lazy<JObject>(Vocab);

        // (The lists as campaign.json writes them. An enum the loader reads by its name ("NavalBase", "Surface") as named; the two Career start
        // enums (CareerStartKind, CareerDifficulty: StringEnumConverter, no case) and a base's weight (BaseWeight) as the shipped files write
        // them, the name's first letter small ("tf", "easy", "key").)
        private static JArray Names<T>(bool firstSmall = false) where T : struct, Enum =>
            List(Enum.GetNames(typeof(T)).Select(n => firstSmall ? char.ToLowerInvariant(n[0]) + n.Substring(1) : n));

        private static JArray List(IEnumerable<string> items) => new JArray(items.Cast<object>().ToArray());

        // ((P2d part 2) The tier words Invasions.PriceOf names in its cases (Invasions.Defences.cs:256-268), in the order DefenceOffer's comment
        // lists them (CampaignDefinition.cs:2047-2048): PriceOf is a switch, so its words are written here once and the tests hold each to its
        // case. The loader's two limits written as numbers in Validate (CampaignDefinition.cs:1110 "pocketKm" 0-300, :1121 a country's "tempo"
        // 1-365), likewise held by the tests against the loader itself.)
        internal static readonly string[] DefenceTiers = { "long", "hawk", "short", "antiship", "radar", "aa", "coastal" };
        internal const double PocketKmMost = 300, TempoLeast = 1, TempoMost = 365;

        public static JObject Vocab()
        {
            return new JObject
            {
                // groupTemplates "kind" and "missions" (CampaignDefinition.ValidateTemplates: GroupTemplateDefinition.Kinds, MissionTags).
                ["templateKinds"] = List(GroupTemplateDefinition.Kinds),
                ["missionTags"] = List(GroupTemplateDefinition.MissionTags),
                // divisionTemplates "type" and every land unit's (DivisionTemplateDefinition.Types), and the five a new nation starts with
                // (EditorNew.StarterKinds: the new campaign's draft and Setup's nation added).
                ["divisionTypes"] = List(DivisionTemplateDefinition.Types),
                ["divisionStarters"] = new JArray(EditorApi.StarterKinds.Select(k => new JObject
                {
                    ["type"] = k.Type, ["attack"] = k.Attack, ["defence"] = k.Defence, ["armour"] = k.Armour, ["organisation"] = k.Organisation,
                })),
                // hull_names.json "extras" kinds (ValidateHullNames: HullNamesDefinition.Kinds).
                ["hullNameKinds"] = List(HullNamesDefinition.Kinds),
                // landWar rail nodes' "kind" and crossings' "kind" (RailNodeDefinition.Kinds, RailCrossingDefinition.Kinds).
                ["railNodeKinds"] = List(RailNodeDefinition.Kinds),
                ["crossingKinds"] = List(RailCrossingDefinition.Kinds),
                // enemyDistractions "kind" (EnemyLandingPlaces: EnemyDistractionDefinition.Kinds).
                ["distractionKinds"] = List(EnemyDistractionDefinition.Kinds),
                // careerStarts "firstOrder" "kind" (FirstOrderDefinition.Kinds, read by Sim/CareerStarts; the loader does not check it).
                ["firstOrderKinds"] = List(FirstOrderDefinition.Kinds),
                // landWar "ends" "rule" (LandEndDefinition), key cities' "tier" (KeyCityDefinition), corps' "echelon" (CorpsDefinition).
                ["landEndRules"] = List(new[] { LandEndDefinition.NoLand, LandEndDefinition.AllLand, LandEndDefinition.Capital }),
                ["cityTiers"] = List(new[] { KeyCityDefinition.Capital, KeyCityDefinition.Major, KeyCityDefinition.Minor }),
                ["echelons"] = List(new[] { CorpsDefinition.Corps, CorpsDefinition.Army }),
                // map_names.json "kind" (MapNamesDefinition.Kinds).
                ["mapNameKinds"] = List(MapNamesDefinition.Kinds),
                // a base's "stores" keys (Enum.TryParse of SupplyClass), its "kind" (BaseKind), its "weight" (BaseWeight), a field's "unit"
                // (FieldDefinition.Airbases, with whether the model takes large aircraft).
                // ((Campaign editor 1.1, leftovers) The stores keys are the mod's own class list, SupplyClasses.All written by SupplyClasses.Key:
                // "None" is not a supply (SupplyClasses.OfKey reads it as no class), so the page must not offer it.)
                ["supplyClasses"] = List(SupplyClasses.All.Select(SupplyClasses.Key)),
                ["baseKinds"] = Names<BaseKind>(),
                ["baseWeights"] = Names<BaseWeight>(firstSmall: true),
                ["airbaseModels"] = new JArray(FieldDefinition.Airbases.Select(a => new JObject { ["unit"] = a.Key, ["takesLarge"] = a.Value.TakesLarge })),
                // a force's "type" (ForceType) and "cargo" (ForceDefinition.FullCargo, its one value); "landNations"' neutral (NeutralLand).
                ["forceTypes"] = Names<ForceType>(),
                ["forceCargo"] = List(new[] { ForceDefinition.FullCargo }),
                ["landNeutral"] = CampaignDefinition.NeutralLand,
                // careerStarts "kind" and "difficulty" (CareerStartKind, CareerDifficulty).
                ["careerStartKinds"] = Names<CareerStartKind>(firstSmall: true),
                ["careerDifficulties"] = Names<CareerDifficulty>(firstSmall: true),
                // ((Campaign editor 1.1, P2b) The Tables window's two limits the loader checks against: careerStarts "subsMost" 1 to
                // CareerStartsDefinition.SubsCap (ValidateCareerStarts), a division template's "organisation" at most
                // DivisionTemplateDefinition.MostOrganisation (ValidateFronts).)
                ["careerSubsCap"] = CareerStartsDefinition.SubsCap,
                ["divisionMostOrganisation"] = DivisionTemplateDefinition.MostOrganisation,
                // ((Campaign editor 1.1, P2c) The defaults and limits the places' and the bases' new controls say in words or check against, read
                // where the game keeps them: a base's stocks at the start with no "startShare" (Supply.StartShareOf: a draw of StartMin to StartMax,
                // CapturedStartShare for one taken before the start); how far a field's runway may stand from its base (FieldDefinition.MostOffNm,
                // ValidateField) and the Earth radius that distance is measured with (GeoPoint.DistanceNm); a field's room with no model of its own
                // (FieldLimits.NoUnitCapacity, two thirds of it the limit); the AI's front line with no "ai" "frontLat" (AiDefinition.DefaultFrontLat);
                // a war plan entry's days and a map label's size when left out (WarPlanEntry.days, MapLabelDefinition.fontSize).)
                ["startShare"] = new JObject { ["min"] = Supply.StartMin, ["max"] = Supply.StartMax, ["taken"] = Supply.CapturedStartShare },
                ["fieldMostOffNm"] = FieldDefinition.MostOffNm,
                ["earthRadiusNm"] = Geo.GeoPoint.EarthRadiusNm,
                ["fieldNoModelRoom"] = FieldLimits.NoUnitCapacity,
                ["frontLatDefault"] = AiDefinition.DefaultFrontLat,
                ["warPlanDays"] = new WarPlanEntry().days,
                ["labelFontSize"] = new MapLabelDefinition().fontSize,
                // ((P2c review) How near the cable tap a boat must be at sea to lay it (Admiralty.CableRingNm: TapReach, TapGroupThere): Setup warns
                // of a tap on land with no sea that near.)
                ["cableRingNm"] = Admiralty.CableRingNm,
                // ((P2c part 2) A Career start's first order with its numbers left out (FirstOrderDefinition: radiusNm, hours, days, read by
                // Sim/AdmiraltyFirstOrder), and a shipping lane's or airway's weight left out (ShippingLane.weight): the Tables window's order row
                // and the Traffic tool say them.)
                ["firstOrderDefaults"] = new JObject { ["radiusNm"] = new FirstOrderDefinition().radiusNm, ["hours"] = new FirstOrderDefinition().hours, ["days"] = new FirstOrderDefinition().days },
                ["laneWeight"] = new ShippingLane().weight,
                // ((P2c part 2) How far a Career start found ashore is moved to open water, and the depth that water needs (a submarine
                // start's, any other's): Sim/CareerStarts.Apply :560, SnapNm with NavGrid.SubmarineDepthM or OpenWaterDepthM. Farther, it stays.
                ["careerStartSnap"] = new JObject { ["nm"] = CareerStarts.SnapNm, ["subDepthM"] = Geo.NavGrid.SubmarineDepthM, ["depthM"] = Geo.NavGrid.OpenWaterDepthM },
                // (A raid's area: the point on an enemy lane into the port nearest the player's group, this wide: AdmiraltyCareer.LaneRaidOn, Lanes.CorridorNm.)
                ["laneCorridorNm"] = Lanes.CorridorNm,
                // ((P2d part 1) The enemy's groups and the stations say these: a group template's "weight" left out
                // (GroupTemplateDefinition.weight), the AAW rating from which an "aaw" slot also takes a side's escorts (AI/GroupTemplates.AawLeast,
                // WeightIn) and a rail node's "kind" left out (RailNodeDefinition.kind).)
                ["groupWeight"] = new GroupTemplateDefinition().weight,
                ["groupAawLeast"] = AI.GroupTemplates.AawLeast,
                ["railNodeKindDefault"] = new RailNodeDefinition().kind,
                // ((P2d part 2) The bases' defences and the land war's settings, as the Tables window says and checks them:
                // - a defence offer's "tier" (DefenceOffer.tier): the seven words Invasions.PriceOf prices, each with its points and build days
                //   read from PriceOf itself, and what PriceOf gives any other word (its default case);
                // - "garrisonSize" left out: GroundDefinition's own three kinds (CampaignDefinition.cs:2037-2042), over which a campaign's
                //   entries are read key by key;
                // - "landWar" "pocketKm" and "garrison" left out (LandWarDefinition.DefaultPocketKm, DefaultGarrison) and pocketKm's most; a
                //   country's "tempo" left out (LandCountryDefinition.tempo) and its limits, and its most territorials (MostTerritorials).)
                // ((P2d part 3) The Fronts tool: a land region's "tempo" left out (LandRegionDefinition.DefaultTempoDays; its limits are the
                // country's, CD:1229) and a front city's "weight" left out (KeyCityDefinition.weight).)
                ["defenceTiers"] = new JArray(DefenceTiers.Select(t => new JObject { ["id"] = t, ["points"] = Invasions.PriceOf(t).Points, ["days"] = Invasions.PriceOf(t).Days })),
                ["defenceTierElse"] = new JObject { ["points"] = Invasions.PriceOf(null).Points, ["days"] = Invasions.PriceOf(null).Days },
                ["garrisonSizes"] = new JObject(new GroundDefinition().garrisonSize.Select(k => new JProperty(k.Key, new JObject { ["airDefence"] = k.Value.airDefence, ["troops"] = k.Value.troops }))),
                ["landWarSettings"] = new JObject
                {
                    ["pocketKm"] = LandWarDefinition.DefaultPocketKm, ["pocketKmMost"] = PocketKmMost, ["garrison"] = LandWarDefinition.DefaultGarrison,
                    ["tempo"] = new LandCountryDefinition().tempo, ["tempoLeast"] = TempoLeast, ["tempoMost"] = TempoMost, ["territorialsMost"] = LandCountryDefinition.MostTerritorials,
                    ["regionTempo"] = LandRegionDefinition.DefaultTempoDays, ["cityWeight"] = new KeyCityDefinition().weight,
                },
                // "weather" (WeatherTheatre.ById over WeatherTheatre.Ids), each with its name.
                ["weather"] = new JArray(WeatherTheatre.Ids.Select(id => new JObject { ["id"] = id, ["name"] = WeatherTheatre.ById(id)?.Name ?? id })),
                // lessons: the ticks' done tests (LessonsDefinition.KnownDone), the asides and the endings (Sim/Lessons), the lock's keys a step's
                // "opens" may name (Core/Sim/LessonGateKeys: by name, or a prefix and what it is for), and the ones never locked (Lessons.NeverLocked).
                ["lessonDoneKinds"] = List(LessonsDefinition.DoneKinds),
                ["lessonDoneKindsWithArgument"] = List(LessonsDefinition.DoneKindsWithArgument),
                ["lessonAsides"] = List(LessonsDefinition.AsideKeys),
                ["lessonEndings"] = List(LessonsDefinition.EndingKeys),
                ["lessonGateKeys"] = List(LessonGateKeys.Fixed()),
                ["lessonGatePrefixes"] = List(LessonGateKeys.Prefixes),
                ["lessonNeverLocked"] = List(Lessons.NeverLocked.OrderBy(k => k, StringComparer.Ordinal)),
                // The mod's award and trait kinds and trait styles (AwardBook.Load, CommanderBook.Load), and the rank keys a navy's wording may
                // give (CampaignWording: WordedRankKeys, each also with "Short"), those every navy needs first (CommanderBook.RankKeys).
                ["awardKinds"] = List(AwardBook.Kinds),
                ["traitKinds"] = List(CommanderBook.Kinds),
                ["traitStyles"] = List(CommanderBook.Styles),
                ["rankKeys"] = List(CampaignWording.WordedRankKeys),
                ["neededRankKeys"] = List(CommanderBook.RankKeys),
            };
        }
    }
}

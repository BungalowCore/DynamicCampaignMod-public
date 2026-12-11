using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework G7, stage B: additional land targets as orders, such as headquarters, training facilities,
    // early-warning radars, factories and more) The eleven land sites: each a named marker on enemy land only
    // while its order runs (the order is the only place one exists: AdmiraltyOrder.SiteName and the rest; no campaign data), finished by one strike of 200 or more
    // (DepotStrikes.MinWeight), each doing one thing, applied once by the strike that finishes the order (Apply):
    // - corps headquarters: every division of that corps at 60 % of the organisation it had, at once;
    // - early-warning radar: that place's air sight 200 nm down to 50 nm for 48 h, surface unchanged (Detection.Sensors, an auto-resolved battle's land units too);
    // - training facility: that front's replacements for the enemy halved for 7 days (LandBattle.Recover);
    // - factory: the order's reward only (nothing but the order's reward);
    // - coastal missile site: that base's coastal batteries silent 48 h: they stand and can be destroyed, and a capture still has to do so, but come into a battle with nothing to fire (Battles.DefenceUnit: a
    //   played battle's mission and an auto-resolved one's weapons alike);
    // - fuel farm, ammunition store: 30 % of the place's fuel, or of its bombs and missiles, gone at once;
    // - dry dock: repairs at that port stop 4 days (Logistics.Repair, HoursToRepair);
    // - oil refinery: the nearest enemy depot's output -25 % for 4 days, through DepotStrikes' own cut;
    // - ministry or broadcaster: enemy war will -3;
    // - submarine radio station: enemy submarines take no new orders for 48 h (Commander.Free, Assign); the orders they hold stand.
    // What runs afterwards is one saved list (CampaignState.LandSiteEffects), read by one-line hooks, tidied at the watch's pace (Tidy). Every reader asks only while the list
    // holds anything. AI strikes on these sites wait for package P: none is built here.
    // The words are here too, for the screens to bind (the design's SITES table): a strike's report and its order's paper always say what it did, and a factory says
    // plainly that it pays and nothing more (the critic's first hazard: "I hit their HQ and nothing happened").
    internal static class LandSites
    {
        // (The site's ring, small; what each does.)
        public const double AreaNm = 22, OrganisationLeft = 0.6, RadarAirNm = 50, RadarHours = 48, HeadquartersLineHours = 24, ReplacementDays = 7, ReplacementsSlower = 2;
        public const double BatteryHours = 48, BurnShare = 0.3, DryDockDays = 4, RefineryDays = 4, MinistryWill = 3, RadioHours = 48;
        // ((Not asked; the builder's, within the map's "a few to 15 nm") How far inland beside its base a site stands.)
        public const double BesideLeastNm = 2, BesideMostNm = 15;
        // ((Rework G10) What the front targets do: a base's SAMs silent 48 h; a reserve 20 strength down, its own recovery bringing it back in about 2 days, while no second hit is offered.)
        public const double SamHours = 48, ReserveLoss = 20, ReserveBackDays = 2;

        // The eleven, in their order.
        public static readonly LandTargetKind[] Kinds =
        {
            LandTargetKind.CorpsHeadquarters, LandTargetKind.EarlyWarningRadar, LandTargetKind.TrainingFacility, LandTargetKind.Factory, LandTargetKind.CoastalMissileSite, LandTargetKind.FuelFarm,
            LandTargetKind.DryDock, LandTargetKind.AmmunitionStore, LandTargetKind.OilRefinery, LandTargetKind.Ministry, LandTargetKind.SubmarineRadio,
        };

        // ((Rework G10) The front targets, in a turn of their own: Admiralty.OfferFrontTarget.)
        public static readonly LandTargetKind[] FrontKinds = { LandTargetKind.RailJunction, LandTargetKind.SamSite, LandTargetKind.Reserves };

        // A place's key: its port's id for an airfield beside one, else its own (a port and the field beside it are one place).
        public static string PlaceKey(CampaignState state, BaseDefinition b) => (state.Definition.ColocatedPort(b) ?? b).id;

        // --- What a site is called ---------------------------------------------------------------------------------------------------

        // "Ching Chuan Kang" for "Ching Chuan Kang AB", "Keflavik" for "NAS Keflavik": a base's name as a site's is made from it.
        public static string Stem(string baseName)
        {
            string name = baseName ?? "";
            foreach (string prefix in new[] { "NAS ", "NAF ", "RAF ", "RAAF ", "RNAS ", "JASDF ", "HMAS ", "MCAS ", "CFB " })
                if (name.StartsWith(prefix, StringComparison.Ordinal))
                    name = name.Substring(prefix.Length);
            foreach (string suffix in new[] { " AB", " AFB", " Airfield", " Field", " Air Base" })
                if (name.EndsWith(suffix, StringComparison.Ordinal))
                    name = name.Substring(0, name.Length - suffix.Length);
            return name.Trim();
        }

        private static readonly string[] FactoryNames = { "Steel Works", "Engine Works", "Munitions Works", "Armour Plant", "Electronics Plant" };

        // A factory on a city or a base: its noun the same for the same place.
        public static string FactoryName(string place) => $"{place} {FactoryNames[(Story.Hash(place) & int.MaxValue) % FactoryNames.Length]}";

        // The two forms of the top-tier city's target ("Taipei Broadcasting Centre", a broadcaster; "Taipei Ministry of Defence", a ministry), the same for the same place.
        public static (string Name, string Type) MinistryName(string city) => (Story.Hash(city) & int.MaxValue) % 2 == 0 ? ($"{city} Broadcasting Centre", "broadcaster") : ($"{city} Ministry of Defence", "ministry");

        private static readonly Dictionary<string, string> CorpsTags = new Dictionary<string, string>
        {
            ["PLA"] = "PLA", ["KPA"] = "KPA", ["US"] = "US", ["ROC"] = "ROC", ["PAVN"] = "PAVN", ["JGSDF"] = "JGSDF", ["ROK/US"] = "ROK/US", ["AUS"] = "Australian", ["CA"] = "Canadian",
            ["TU"] = "Turkish", ["GR"] = "Greek", ["IT"] = "Italian", ["FR"] = "French", ["BR"] = "British", ["GE"] = "German", ["BE"] = "Belgian", ["NL"] = "Dutch", ["EG"] = "Egyptian",
        };

        private static readonly HashSet<string> CorpsLetters = new HashSet<string> { "ROK", "ROC", "US", "UK", "MD", "MAF", "NVA", "PLA", "KPA", "PAVN", "JGSDF" };

        private static string CorpsWord(string word)
        {
            if (word.Any(char.IsDigit) || word.All(c => c == 'I' || c == 'V' || c == 'X') || CorpsLetters.Contains(word))
                return word;
            if (word == "CMD" || word == "CMDS")
                return word == "CMD" ? "Command" : "Commands";
            return string.Join("-", word.Split('-').Select(p => p.Length == 0 ? p : p.Substring(0, 1) + p.Substring(1).ToLowerInvariant()));
        }

        // A corps' name as the map's capitals have it, in words: "29th ARMY (PLA)" as ("PLA 29th Army", "29th Army"), "8th GUARDS ARMY" as ("8th Guards Army", the same),
        // "III CORPS (TU)" as ("Turkish III Corps", "III Corps").
        public static (string Full, string Short) CorpsWords(CorpsDefinition corps)
        {
            string name = corps?.name ?? "";
            Match tagged = Regex.Match(name, @"\(([^)]*)\)");
            string tag = tagged.Success && CorpsTags.TryGetValue(tagged.Groups[1].Value, out string word) ? word : null;
            if (tagged.Success)
                name = name.Remove(tagged.Index, tagged.Length);
            string body = string.Join(" ", name.Split(' ').Where(w => w.Length > 0).Select(CorpsWord));
            return (tag != null ? $"{tag} {body}" : body, body);
        }

        // "Korea front", but "Central Front": a region already called a front isn't called one twice.
        public static string FrontPhrase(string name) => name != null && name.EndsWith(" front", StringComparison.OrdinalIgnoreCase) ? name : $"{name} front";

        // ((The SITES table, field by field) The type word, the briefing's sentence and the report's, of a site of `kind` acting on these.)
        public static (string Type, string Effect, string Did) Words(LandTargetKind kind, string place = null, string front = null, string depot = null, string corps = null, string type = null)
        {
            switch (kind)
            {
                case LandTargetKind.CorpsHeadquarters:
                    return ("corps headquarters", $"A hit costs the {corps} {100 * (1 - OrganisationLeft):0} % of its organisation at once.", $"the {corps} loses {100 * (1 - OrganisationLeft):0} % of its organisation");
                case LandTargetKind.EarlyWarningRadar:
                    return ("early-warning radar", $"A hit cuts {place}'s air sight from {SensorProfile.Base.AirNm:0} nm to {RadarAirNm:0} nm for {RadarHours:0} hours.", $"{place}'s air sight down to {RadarAirNm:0} nm for {RadarHours:0} h");
                case LandTargetKind.TrainingFacility:
                    return ("training facility", $"A hit halves the {FrontPhrase(front)}'s land replacements for {ReplacementDays:0} days.", $"land replacements on the {FrontPhrase(front)} halved for {ReplacementDays:0} days");
                case LandTargetKind.Factory:
                    return ("factory", "A hit pays the order's reward and does nothing more.", "the order's reward is paid; a factory has no other effect");
                case LandTargetKind.CoastalMissileSite:
                    return ("coastal missile site", $"A hit silences {place}'s coastal batteries for {BatteryHours:0} hours.", $"{place}'s coastal batteries silent for {BatteryHours:0} h");
                case LandTargetKind.FuelFarm:
                    return ("fuel farm", $"A hit burns {100 * BurnShare:0} % of {place}'s ship and jet fuel at once.", $"{100 * BurnShare:0} % of {place}'s ship and jet fuel burnt");
                case LandTargetKind.DryDock:
                    return ("dry dock", $"A hit stops ship repairs at {place} for {DryDockDays:0} days.", $"ship repairs at {place} stopped for {DryDockDays:0} days");
                case LandTargetKind.AmmunitionStore:
                    return ("ammunition store", $"A hit destroys {100 * BurnShare:0} % of {place}'s bombs and missiles at once.", $"{100 * BurnShare:0} % of {place}'s bombs and missiles destroyed");
                case LandTargetKind.OilRefinery:
                    return ("oil refinery", $"A hit cuts the output of the nearest enemy depot, {depot}, by {100 * DepotStrikes.CutPerStrike:0} % for {RefineryDays:0} days, and the lanes behind it show the lower flow.",
                            $"{depot} depot's output −{100 * DepotStrikes.CutPerStrike:0} % for {RefineryDays:0} days");
                case LandTargetKind.Ministry:
                    return (type ?? "ministry", $"A hit takes {MinistryWill:0} off the enemy's war will at once.", $"enemy war will −{MinistryWill:0}");
                case LandTargetKind.SubmarineRadio:
                    return ("submarine radio station", $"A hit stops new orders to enemy submarines for {RadioHours:0} hours.", $"enemy submarines take no new orders for {RadioHours:0} h");
                // ((Rework G10) The rail's promises the cut, never a count of what it starves.)
                case LandTargetKind.RailJunction:
                    return ("rail junction", $"A hit cuts the rail there for {RailCutWords} hours: what it feeds on the {FrontPhrase(front)} goes short until it is mended.", $"the rail at {place} cut for {RailCutWords} hours");
                case LandTargetKind.SamSite:
                    return ("SAM site", $"A hit silences {place}'s SAMs for {SamHours:0} hours.", $"{place}'s SAMs silent for {SamHours:0} h");
                case LandTargetKind.Reserves:
                    return ("reserves", $"A hit takes {ReserveLoss:0} strength off the enemy's reserve on the {FrontPhrase(front)}; it is back in about {ReserveBackDays:0} days.",
                            $"the enemy's reserve on the {FrontPhrase(front)} loses {ReserveLoss:0} strength, back in about {ReserveBackDays:0} days");
                default:
                    return (null, null, null);
            }
        }

        // ((Rework G8: a dagger) A SEAL insertion's spot: the usual sign for special forces, in the same 24 box, drawn in the
        // cable tap's disc (UI/Map/AdmiraltyLayer).)
        public const string SealDaggerGlyph = "M12 3 L14.6 13 H9.4 Z M7.5 13.6 H16.5 M12 14 V21";

        // ((Rework G7) The type's symbol on the map, a 24 x 24 stroked path; here so a test can parse all eleven, the map holding no game-free part.)
        public static string Glyph(LandTargetKind kind)
        {
            switch (kind)
            {
                case LandTargetKind.CorpsHeadquarters:
                    return "M7 21 V3 M7 4 H18 L15.5 7.5 L18 11 H7";
                case LandTargetKind.EarlyWarningRadar:
                    return "M5 19 L12 12 M5 11 A9 9 0 0 1 13 19 M5 6 A14 14 0 0 1 18 19";
                case LandTargetKind.TrainingFacility:
                    return "M3 9 L12 5 L21 9 L12 13 Z M7 11 V16 C7 18.5 17 18.5 17 16 V11";
                case LandTargetKind.Factory:
                    return "M3 20 V11 L9 14 V11 L15 14 V6 H20 V20 Z";
                case LandTargetKind.CoastalMissileSite:
                    return "M6 18 L18 6 M18 6 H13.5 M18 6 V10.5 M4 21 H20";
                case LandTargetKind.FuelFarm:
                    return "M4 8 C4 5 11 5 11 8 V18 C11 21 4 21 4 18 Z M13 8 C13 5 20 5 20 8 V18 C20 21 13 21 13 18 Z";
                case LandTargetKind.DryDock:
                    return "M3 7 V19 H21 V7 M7 11 H17 L15 15 H9 Z";
                case LandTargetKind.AmmunitionStore:
                    return "M8 20 H16 M9 20 V9 C9 5.5 12 3 12 3 C12 3 15 5.5 15 9 V20";
                case LandTargetKind.OilRefinery:
                    return "M6 21 V9 H10 V21 M14 21 V5 H18 V21 M4 21 H20 M8 6 V3";
                case LandTargetKind.Ministry:
                    return "M3 9 L12 4 L21 9 Z M5 20 H19 M7 10 V18 M12 10 V18 M17 10 V18";
                case LandTargetKind.SubmarineRadio:
                    return "M12 21 V9 M8 21 L12 9 L16 21 M9 8 A4 4 0 0 1 15 8 M6.5 6 A8 8 0 0 1 17.5 6";
                // ((Rework G10) The front targets.)
                case LandTargetKind.RailJunction:
                    return "M8.5 3 L5.5 21 M15.5 3 L18.5 21 M8 6.5 H16 M7.3 11 H16.7 M6.5 15.5 H17.5";
                case LandTargetKind.SamSite:
                    return "M5 19 L14 10 M14 10 L19 5 M13.2 6.8 L17.2 10.8 M3.5 21 H12.5 M7 21 L9.2 16.8";
                case LandTargetKind.Reserves:
                    return "M3 11 H15 V20 H3 Z M3 11 L15 20 M15 11 L3 20 M7 11 V6 H21 V15 H15";
                // ((Stage B, the design's GLYPH.air) Air support's mark on the line.)
                case LandTargetKind.AirSupport:
                    return "M12 2.5 C13 2.5 13.3 4 13.3 6 V9.2 L21.5 13.8 V16 L13.3 13.2 V18 L15.8 19.8 V21.5 L12 20.4 L8.2 21.5 V19.8 L10.7 18 V13.2 L2.5 16 V13.8 L10.7 9.2 V6 C10.7 4 11 2.5 12 2.5 Z";
                default:
                    return null;
            }
        }

        // --- The screens' lines ----------------------------------------------------------------------------------------------------------

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        public static string Title(string name) => $"Strike {name}";

        // ((Rework G10) "Cut the rail at Pyongyang", "Strike the enemy reserves near Wonsan"; any other as Title.)
        public static string TitleOf(LandTargetKind kind, string name, string by) => kind == LandTargetKind.RailJunction ? $"Cut the rail at {name}" : kind == LandTargetKind.Reserves ? $"Strike the enemy reserves {by}" : Title(name);

        // The card's Situation line: "Corps headquarters · up to 5 days".
        public static string Situation(AdmiraltyOrder order) => $"{Capital(order.SiteType)} · up to {order.DurationHours / 24:0.#} days";

        // The order's text: what to do, what is enough (`enough`, the side's own weapons: Admiralty.StrikeEnough), where it stands and for how long.
        public static string Briefing(string name, string within, string enough, string by) =>
            $"Land one strike of {DepotStrikes.MinWeight:0} or more on {name} within {within}: {enough}. It stands on the map, {by}, only while this order runs.";

        // ((Rework G10) A rail junction's text says no more than the cut asks for; a reserve's says its mark is not where it stands (`mark`: "city" or "base").)
        public static string FrontBriefing(LandTargetKind kind, string name, string within, string enough, string by, string mark) => kind switch
        {
            LandTargetKind.RailJunction => $"Land one strike of {DepotStrikes.MinWeight:0} or more on the rail junction at {name} within {within}: {enough}.",
            LandTargetKind.Reserves => $"Land one strike of {DepotStrikes.MinWeight:0} or more on the enemy's reserves {by} within {within}: {enough}. The mark is the {mark} nearest them, not their position, and stands on the map only while this order runs.",
            _ => Briefing(name, within, enough, by),
        };

        // The outcome paper's RESULT line, and the strike report's notice ("30 % of Fuzhou's ship and jet fuel burnt."): always what it did.
        public static string Notice(AdmiraltyOrder order) => $"{Capital(order.SiteDid)}.";

        public static string ResultLine(AdmiraltyOrder order) => $"Carried out. {Notice(order)}";

        // The report's THEIRS column, with no unit lost on a site that is none.
        public const string TheirsLine = "No units lost. The line above is what the strike did.";

        // The MISSION panel's preview: its Where row ("PLA 29th Army HQ (corps headquarters)"), its verdict and its line, for a load of this weight.
        public static string PreviewWhere(AdmiraltyOrder order) => $"{order.SiteName} ({order.SiteType})";

        public static string PreviewVerdict(double weight, bool salvo) => $"This {(salvo ? "salvo" : "load")} would {(DepotStrikes.Counts(weight) ? "finish it" : "be too light")}";

        public static string PreviewLine(AdmiraltyOrder order, double weight) => order.IsRailSite
            ? $"{order.Title}: {weight:0} warhead weight, if all get through; it needs one strike of {DepotStrikes.MinWeight:0} or more. The cut is {RailCutWords} hours."
            : $"{order.Title}: {weight:0} warhead weight if all get through; it needs one strike of {DepotStrikes.MinWeight:0} or more. {order.SiteEffect}";

        // ((Rework G10) "24 to 48": the cut, as LandRail.Cut seeds it; never a count of cells.)
        public static string RailCutWords => $"{LandRail.CutMinHours:0} to {LandRail.CutMaxHours:0}";

        // The Fronts window: per front, the lines of the headquarters and training hits running there against the enemy of `viewer`, oldest first.
        public static List<string> FrontLines(CampaignState state, string frontId, string viewer) =>
            state.LandSiteEffects.Where(e => OnAFront(e, state.Now) && e.FrontId == frontId && e.SideId != viewer).OrderBy(e => e.Until).ThenBy(e => e.Line, StringComparer.Ordinal).Select(e => e.Line).ToList();

        // How many run, and the window's subtitle ("2 strike effects running"; null with none).
        public static int FrontLinesRunning(CampaignState state, string viewer) => state.LandSiteEffects.Count(e => OnAFront(e, state.Now) && e.SideId != viewer);

        public static string RunningText(CampaignState state, string viewer)
        {
            int n = FrontLinesRunning(state, viewer);
            return n == 0 ? null : $"{n} strike effect{(n == 1 ? "" : "s")} running";
        }

        private static bool OnAFront(LandSiteEffect e, DateTime now) => e.Line != null && e.FrontId != null && e.Until > now;

        // --- Who reads them ----------------------------------------------------------------------------------------------------------------

        private static bool Running(CampaignState state, LandTargetKind kind, string sideId, string baseId = null, string frontId = null, string corpsId = null)
        {
            if (state.LandSiteEffects.Count == 0)
                return false;
            foreach (LandSiteEffect e in state.LandSiteEffects)
                if (e.Kind == kind && e.Until > state.Now && (sideId == null || e.SideId == sideId) && (baseId == null || e.BaseId == baseId) && (frontId == null || e.FrontId == frontId) && (corpsId == null || e.CorpsId == corpsId))
                    return true;
            return false;
        }

        // A site of `kind` hit on this place, front or corps is running: nothing more to gain (the offers).
        public static bool RunningThere(CampaignState state, LandTargetKind kind, string sideId, string baseId = null, string frontId = null, string corpsId = null) =>
            Running(state, kind, sideId, baseId, frontId, corpsId);

        // ((LandBattle.Recover) How many times slower this side's replacements are on this front: 2 while a training facility's hit runs, else 1.)
        public static double ReplacementsFactor(CampaignState state, string frontId, string sideId) =>
            Running(state, LandTargetKind.TrainingFacility, sideId, frontId: frontId) ? ReplacementsSlower : 1;

        // ((Battles.DefenceUnit) A base's coastal batteries silenced: in every battle at that place, played or auto-resolved.)
        public static bool BatteriesSilent(CampaignState state, BaseDefinition b) =>
            state.LandSiteEffects.Count > 0 && Running(state, LandTargetKind.CoastalMissileSite, state.OwnerOf(b.id), PlaceKey(state, b));

        // ((Rework G10; BaseStrikes.SamSitesOver, Battles.DefenceUnit) A base's SAM sites silenced: they stand and can be destroyed, but fire at nothing.)
        public static bool SamsSilent(CampaignState state, BaseDefinition b) =>
            state.LandSiteEffects.Count > 0 && Running(state, LandTargetKind.SamSite, state.OwnerOf(b.id), PlaceKey(state, b));

        // ((Logistics.Repair, HoursToRepair) Until when repairs at a port are stopped; null while they aren't.)
        public static DateTime? RepairsStoppedUntil(CampaignState state, string portId)
        {
            if (state.LandSiteEffects.Count == 0 || !(state.Base(portId) is BaseDefinition port))
                return null;
            string key = PlaceKey(state, port), holder = state.OwnerOf(port.id);
            DateTime? until = null;
            foreach (LandSiteEffect e in state.LandSiteEffects)
                if (e.Kind == LandTargetKind.DryDock && e.BaseId == key && e.SideId == holder && e.Until > state.Now && (until == null || e.Until > until))
                    until = e.Until;
            return until;
        }

        // ((Commander.Free, Assign) A side's submarines take no new orders.)
        public static bool SubmarinesDeaf(CampaignState state, string sideId) => state.LandSiteEffects.Count > 0 && Running(state, LandTargetKind.SubmarineRadio, sideId);

        // ((A battle's land units: Battles.DefenceUnit) A base's air sight is down now.)
        public static bool AirSightOut(CampaignState state, BaseDefinition b) =>
            state.LandSiteEffects.Count > 0 && Running(state, LandTargetKind.EarlyWarningRadar, state.OwnerOf(b.id), PlaceKey(state, b));

        // ((Detection.Sensors: one read a base a sweep) The bases of `sideId` whose air sight is down, into `into` (cleared); false, and untouched, while the list is empty.)
        public static bool RadarsOut(CampaignState state, string sideId, HashSet<string> into)
        {
            if (state.LandSiteEffects.Count == 0)
                return false;
            into.Clear();
            foreach (LandSiteEffect e in state.LandSiteEffects)
                if (e.Kind == LandTargetKind.EarlyWarningRadar && e.SideId == sideId && e.Until > state.Now)
                {
                    into.Add(e.BaseId);
                    if (state.Definition.ColocatedAirfield(state.Base(e.BaseId)) is BaseDefinition field)
                        into.Add(field.id);
                }
            return into.Count > 0;
        }

        // Effects over or at a place changed hands forgotten: the save keeps only what still matters (at the watch's pace, Admiralty.Update).
        public static void Tidy(CampaignState state)
        {
            if (state.LandSiteEffects.Count > 0)
                state.LandSiteEffects.RemoveAll(e => e.Until <= state.Now || e.BaseId != null && state.OwnerOf(e.BaseId) != e.SideId);
        }

        // Whether a corps still has a division of `holder`'s on the map: at the watch's pace (Admiralty.TidySites), the list being hundreds long.
        public static bool CorpsStands(CampaignState state, FrontCorps corps, string corpsId, string holder)
        {
            if (corps == null || corpsId == null)
                return true;
            foreach (DivisionState d in state.Fronts.Divisions)
                if (d.SideId == holder && corps.CorpsIdOf(d) == corpsId)
                    return true;
            return false;
        }

        // --- What a stock holds --------------------------------------------------------------------------------------------------------------

        private static BaseDefinition[] PlaceOf(CampaignState state, BaseDefinition b)
        {
            BaseDefinition other = state.Definition.ColocatedAirfield(b) ?? state.Definition.ColocatedPort(b);
            return other != null ? new[] { b, other } : new[] { b };
        }

        // Bombs and missiles: what the ammunition store's sentence says, not shells, torpedoes, sonobuoys or decoys.
        private static bool BombOrMissile(IUnitCatalog catalog, string key)
        {
            SupplyClass c = SupplyClasses.OfKey(SupplyClasses.KeyFor(catalog, key) ?? "");
            return c == SupplyClass.Bomb || c == SupplyClass.AirToGround || c == SupplyClass.AirToAir || c == SupplyClass.SurfaceToAir || c == SupplyClass.AntiShip || c == SupplyClass.LandAttack;
        }

        // Whether burning or blowing up a share of this place's stocks would do anything (the offers: read, never told).
        public static bool HasFuel(CampaignState state, BaseDefinition b) => PlaceOf(state, b).Any(x => state.StockOf(x.id).ShipFuelT + state.StockOf(x.id).JetFuelT >= 1);

        public static bool HasBombsOrMissiles(CampaignState state, IUnitCatalog catalog, BaseDefinition b) =>
            PlaceOf(state, b).Any(x => state.StockOf(x.id).Ammo.Any(e => e.Value * BurnShare >= 0.5 && BombOrMissile(catalog, e.Key)));

        private static void BurnFuel(CampaignState state, BaseDefinition b)
        {
            foreach (BaseDefinition x in PlaceOf(state, b))
            {
                BaseStock stock = state.StockOf(x.id);
                stock.ShipFuelT *= 1 - BurnShare;
                stock.JetFuelT *= 1 - BurnShare;
            }
        }

        private static void BlowUpAmmunition(CampaignState state, IUnitCatalog catalog, BaseDefinition b)
        {
            foreach (BaseDefinition x in PlaceOf(state, b))
            {
                BaseStock stock = state.StockOf(x.id);
                foreach (string key in stock.Ammo.Keys.Where(k => BombOrMissile(catalog, k)).OrderBy(k => k, StringComparer.Ordinal).ToList())
                    stock.Add(key, -(int)Math.Round(stock.AmmoOf(key) * BurnShare, MidpointRounding.AwayFromZero));
            }
        }

        // --- What a hit does ------------------------------------------------------------------------------------------------------------------

        private static void Add(CampaignState state, AdmiraltyOrder order, double hours, string baseId = null, string frontId = null, string corpsId = null, string line = null) =>
            state.LandSiteEffects.Add(new LandSiteEffect { Kind = order.StrikeTarget, SideId = order.SiteHolder, BaseId = baseId, FrontId = frontId, CorpsId = corpsId, Until = state.Now.AddHours(hours), Line = line });

        // The effect of a site struck, once, by the strike that finishes its order: what it did, the report's words. `struck`: the lanes' flow worked out again.
        public static string Apply(CampaignState state, IUnitCatalog catalog, AdmiraltyOrder order, LandFronts fronts, FrontCorps corps, Action struck)
        {
            BaseDefinition beside = state.Base(order.SiteBaseId);
            string key = beside != null ? PlaceKey(state, beside) : null;
            switch (order.StrikeTarget)
            {
                case LandTargetKind.CorpsHeadquarters:
                    Headquarters(state, order, fronts, corps);
                    break;
                case LandTargetKind.EarlyWarningRadar:
                    Add(state, order, RadarHours, key);
                    break;
                case LandTargetKind.TrainingFacility:
                    DateTime until = state.Now.AddDays(ReplacementDays);
                    Add(state, order, ReplacementDays * 24, frontId: order.SiteFrontId, line: $"{order.SiteName} hit: land replacements here halved until {TimeText.Day(until)}.");
                    break;
                case LandTargetKind.CoastalMissileSite:
                    Add(state, order, BatteryHours, key);
                    break;
                case LandTargetKind.FuelFarm:
                    if (beside != null)
                    {
                        BurnFuel(state, beside);
                        struck?.Invoke();
                    }
                    break;
                case LandTargetKind.DryDock:
                    Add(state, order, DryDockDays * 24, key);
                    break;
                case LandTargetKind.AmmunitionStore:
                    if (beside != null)
                    {
                        BlowUpAmmunition(state, catalog, beside);
                        struck?.Invoke();
                    }
                    break;
                case LandTargetKind.OilRefinery:
                    if (state.Base(order.SiteDepotId) is BaseDefinition depot)
                    {
                        // ((The task: "through DepotStrikes' existing cut so the lanes show the lower flow") One cut more, its own length.)
                        DepotStrikes.Hit(state, depot, RefineryDays * 24);
                        Add(state, order, RefineryDays * 24, depot.id);
                        struck?.Invoke();
                    }
                    break;
                case LandTargetKind.Ministry:
                    WarWill.Press(state, order.SiteHolder, -MinistryWill, $"{order.SiteName} struck", known: true);
                    break;
                case LandTargetKind.SubmarineRadio:
                    Add(state, order, RadioHours);
                    break;
                case LandTargetKind.SamSite:
                    Add(state, order, SamHours, key);
                    break;
                case LandTargetKind.Reserves:
                    HitReserves(state, order, fronts);
                    break;
                // (A rail junction: LandRail.Cut, by the strike itself: BaseStrikes.RailHit.)
            }
            return order.SiteDid;
        }

        // ((Rework G10) The reserve on the front, each ReserveLoss strength down (never to where LandBattle.Recover would destroy it); back by its own recovery. An effect so that no second hit
        // is offered while it is getting over this one, and ((the design's 5c) the Fronts window's line for as long: the fact and how long, never his live figures.)
        private static void HitReserves(CampaignState state, AdmiraltyOrder order, LandFronts fronts)
        {
            if (fronts?.Battle == null)
                return;
            foreach (DivisionState d in fronts.Battle.ReserveToStrike(order.SiteFrontId, order.SiteHolder))
                d.Strength = Math.Max(LandBattle.DestroyedBelow, d.Strength - ReserveLoss);
            Add(state, order, ReserveBackDays * 24, frontId: order.SiteFrontId, line: $"Reserves hit {order.SiteBy}: −{ReserveLoss:0} strength, back in about {ReserveBackDays:0} days.");
        }

        // Every division of the corps at OrganisationLeft of what it had; the line quotes the organisation measured now, so it never tells the live state of an enemy corps.
        private static void Headquarters(CampaignState state, AdmiraltyOrder order, LandFronts fronts, FrontCorps corps)
        {
            if (corps == null || !(corps.Definition(order.SiteCorpsId) is CorpsDefinition definition))
                return;
            double organisation = 0, full = 0;
            foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == order.SiteHolder && corps.CorpsIdOf(d) == order.SiteCorpsId))
            {
                d.Organisation *= OrganisationLeft;
                double size = LandBattle.Size(d);
                organisation += d.Organisation * size;
                full += (fronts?.Battle?.FullOrganisation(d) ?? 0) * size;
            }
            double percent = full > 0 ? 100 * organisation / full : 100 * OrganisationLeft;
            Add(state, order, HeadquartersLineHours, frontId: order.SiteFrontId, corpsId: order.SiteCorpsId, line: $"{order.SiteName} hit: the {CorpsWords(definition).Short} at {percent:0} % organisation.");
        }
    }
}

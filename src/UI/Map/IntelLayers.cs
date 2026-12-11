using System;
using System.Collections.Generic;
using System.Windows.Input;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Map
{
    // ((Rework O6: separate map toggles in the left strip's MAP flyout, all on by default; the INTEL toggles as a second
    // row in the drawing-tools flyout) One switch of the flyout's INTEL row: its glyph (drawn in the game's thin-stroke tool family), its name,
    // what it hides, and the player's option it sets (ModOptions, saved as it changes). On: the glyph in the mod's orange with an orange line
    // under the button (the game's checked look); off: grey; the game's red under the mouse (StrategyBar.xaml's IntelToggle style).
    public sealed class IntelToggle : Observable
    {
        private static readonly Brush Lit = new SolidColorBrush(GameTheme.Orange);
        private static readonly Brush Unlit = new SolidColorBrush(GameTheme.IconGrey);
        private static readonly Brush Line = new SolidColorBrush(GameTheme.Orange);
        private static readonly Brush NoLine = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        internal Func<bool> Get;
        internal Action<bool> Put;
        internal Action Changed;
        private Visibility _visibility = Visibility.Visible;

        // ((Rework G9-7) Only where what it switches exists: Other commands (at every post since 1.0.5; before that from the fleet post up).)
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public string Name { get; internal set; }
        public string Tip { get; internal set; }
        public Geometry Glyph { get; internal set; }
        public ICommand Command { get; internal set; }

        public bool On => Get();
        public Brush GlyphBrush => On ? Lit : Unlit;
        public Brush LineBrush => On ? Line : NoLine;
        public string State => On ? "on" : "off";

        internal void Flip()
        {
            Put(!Get());
            ModOptions.Current.Save();
            Update();
            Changed?.Invoke();
        }

        internal void Update()
        {
            OnChanged(nameof(On));
            OnChanged(nameof(GlyphBrush));
            OnChanged(nameof(LineBrush));
            OnChanged(nameof(State));
        }
    }

    // The seven INTEL toggles, in their order. Each hides only its own drawings (UI/Map/DatumLayer's kinds, SatelliteLayer, ReckonLayer,
    // HorizonLayer, LandPlanLayer: CampaignUI and FrontLayer read the options each frame, as the other layers' switches).
    // (The map layers moved from the Options to the side tool, with weather added.)
    // And the flyout's LAYERS row (MakeLayers): the Options' old map layers, and Weather, which opens the weather panel with its overlay.
    internal static class IntelLayers
    {
        internal const string OtherCommands = "Other commands";
        internal const string DayNight = "Day and night";
        internal const string ContactRing = "Contact ring";

        // `weatherOn`, `weather`: the weather panel wanted, and asking for it (CampaignUI: the bottom bar's WEATHER too).
        public static List<IntelToggle> MakeLayers(Func<bool> weatherOn, Action<bool> weather) => new List<IntelToggle>
        {
            Toggle("Fog of war", "the shading over what your side hasn't seen (your sensors see no more for it). On by default.",
                "M 2,7 L 20,7 M 5,11 L 17,11 M 2,15 L 20,15", () => ModOptions.Current.ShowFog, v => ModOptions.Current.ShowFog = v),
            Toggle("Sectors", "the borders of our fleets' sectors at sea and their names. Off by default.",
                "M 2,6 L 11,3 L 20,7 L 19,18 L 9,20 L 3,16 Z M 11,3 L 10,11 L 19,12 M 10,11 L 9,20", () => ModOptions.Current.ShowSectors, v => ModOptions.Current.ShowSectors = v),
            // (After Sectors, off by default.)
            Toggle("Fleet areas", "each of our fleets' sea in its own colour, and the fleets' names when zoomed out; the sector lines between a fleet's own sectors fainter. Off by default.",
                "M 2,6 C 5,3 8,8 11,5 L 11,19 C 8,21 5,16 2,18 Z M 13,6 C 15,3 18,8 20,5 L 20,18 C 18,21 15,16 13,19 Z", () => ModOptions.Current.ShowFleetAreas, v => ModOptions.Current.ShowFleetAreas = v),
            Toggle("Command flags", "the flag of each commander's rank over our units; in Career your command ringed orange. On by default.",
                "M 5,21 L 5,2 L 18,6 L 5,11", () => ModOptions.Current.ShowCommandMarkers, v => ModOptions.Current.ShowCommandMarkers = v),
            Toggle("Land tint", "the land war's land washed light blue for ours, light red for the enemy's. On by default.",
                "M 2,14 C 6,7 10,15 14,9 C 16,6 18,8 20,7 L 20,20 L 2,20 Z", () => ModOptions.Current.ShowLandTint, v => ModOptions.Current.ShowLandTint = v),
            Toggle("Rail", "the land war's railways its supply runs along, from a zoom step in; a node cut by a strike shows red until repaired. On by default.",
                "M 8,2 L 8,20 M 14,2 L 14,20 M 5,5 L 17,5 M 5,9 L 17,9 M 5,13 L 17,13 M 5,17 L 17,17", () => ModOptions.Current.ShowRail, v => ModOptions.Current.ShowRail = v),
            Toggle("Order areas", "the circles of the Admiralty's orders and operations. On by default.",
                "M 11,3 A 8,8 0 1 1 10.9,3 M 11,10 A 1,1 0 1 1 10.9,10", () => ModOptions.Current.ShowOrderAreas, v => ModOptions.Current.ShowOrderAreas = v),
            // ((Rework G9-7) After Order areas, on by default; only from the fleet post up: CampaignUI sets its Visibility.)
            Toggle(OtherCommands, "the operations other commands are running on their own account: each phase's area in a dashed green ring. On by default.",
                "M 11,3 A 8,8 0 0 1 16.7,5.3 M 19,11 A 8,8 0 0 1 16.7,16.7 M 11,19 A 8,8 0 0 1 5.3,16.7 M 3,11 A 8,8 0 0 1 5.3,5.3 M 7.5,11 L 14.5,11", () => ModOptions.Current.ShowOtherCommands, v => ModOptions.Current.ShowOtherCommands = v),
            Toggle("Convoys", "the convoys at sea as dots: ours, and the enemy's we know of. On by default.",
                "M 2,17 Q 11,1 20,13 M 6,10 A 1,1 0 1 1 5.9,10 M 11,7 A 1,1 0 1 1 10.9,7 M 16,8 A 1,1 0 1 1 15.9,8", () => ModOptions.Current.ShowConvoys, v => ModOptions.Current.ShowConvoys = v),
            // ((1.0.4 contact rings, S5) After Convoys, off by default: the selected group's ring, ContactRingLayer.)
            Toggle(ContactRing, "round the selected group of ours: how far off it opens a fight. Off by default.",
                "M 9,4 A 7,7 0 1 1 8.9,4 M 9,10 A 1,1 0 1 1 8.9,10 M 16,8 L 19,11 L 16,14 L 13,11 Z", () => ModOptions.Current.ShowContactRing, v => ModOptions.Current.ShowContactRing = v),
            // ((Globe map: the day and night cycle as a layer that can be switched) Before Weather. Set at once (GlobeSun.Show),
            // not at the next tick: the clock may be stopped.
            Toggle(DayNight, "the sun's day and night across the globe, by the campaign's clock; off, the whole map is lit. Off by default.",
                "M 11,3 A 8,8 0 1 1 10.9,3 M 11,3 L 11,19 M 14,4.6 L 14,17.4 M 17,6.8 L 17,15.2", () => ModOptions.Current.ShowDayNight, v =>
                {
                    ModOptions.Current.ShowDayNight = v;
                    GlobeSun.Show(v);
                }),
            Toggle("Weather", "the weather panel and its overlay on the map (also the bottom bar's WEATHER).",
                "M 6,18 C 1,18 1,11 6,11 C 6,5 14,4 16,9 C 21,8 22,18 16,18 Z", weatherOn, weather),
        };

        public static List<IntelToggle> Make(Action changed)
        {
            var toggles = new List<IntelToggle>
            {
                Toggle("Datums & cones", "radar datums from each sensor: dotted to its horizon, then the wedge out to its reach; and the bearings enemy fire gave away. On by default.",
                    "M 1,11 L 2.5,11 M 4,11 L 5.5,11 M 7,11 L 8.5,11 M 9,11 L 21,4 M 9,11 L 21,18 M 21,4 C 22.5,8 22.5,14 21,18", () => ModOptions.Current.ShowDatums, v => ModOptions.Current.ShowDatums = v),
                Toggle("ESM", "ESM bearings: a cone from the ear along the bearing it heard a radar on, no range. On by default.",
                    "M 4,20 L 8,10 L 12,20 M 6,15 L 10,15 M 8,10 L 8,7 M 12,5 C 15,7 15,13 12,15 M 15,2 C 20,6 20,14 15,18", () => ModOptions.Current.ShowEsm, v => ModOptions.Current.ShowEsm = v),
                Toggle("Report areas", "the graded reports' areas, in their grade's colour, for 12 hours: the group may be anywhere in one, or not there at all. On by default.",
                    "M 11,2 A 9,9 0 1 1 10.9,2 M 7,8 L 15,8 M 7,11 L 15,11 M 7,14 L 12,14", () => ModOptions.Current.ShowReportAreas, v => ModOptions.Current.ShowReportAreas = v),
                Toggle("Satellite passes", "the coming passes of our satellites and the enemy's: their swaths and times. Off by default.",
                    "M 9,9 L 13,13 M 8,10 L 3,5 L 5,3 L 10,8 M 14,12 L 19,17 L 17,19 L 12,14 M 11,11 L 7,15 M 5,17 C 6,19 8,19 9,18 M 3,15 C 3,19 7,21 10,20", () => ModOptions.Current.ShowSatellites, v => ModOptions.Current.ShowSatellites = v),
                Toggle("Reckoning arrows", "from a lost contact along its last track to where it would be now, if it held its course. On by default.",
                    "M 2,18 L 4,16 M 6,14 L 8,12 M 10,10 L 12,8 M 14,6 L 19,3 M 19,3 L 13,4 M 19,3 L 18,9", () => ModOptions.Current.ShowReckoning, v => ModOptions.Current.ShowReckoning = v),
                Toggle("Horizon ring", "round the selected unit of ours: how far it holds a firm contact. On by default.",
                    "M 11,10 A 1,1 0 1 1 10.9,10 M 11,2 L 11,3.5 M 11,18.5 L 11,20 M 2,11 L 3.5,11 M 18.5,11 L 20,11 M 4.6,4.6 L 5.7,5.7 M 16.3,16.3 L 17.4,17.4 M 4.6,17.4 L 5.7,16.3 M 16.3,5.7 L 17.4,4.6",
                    () => ModOptions.Current.ShowHorizon, v => ModOptions.Current.ShowHorizon = v),
                // ((Front AI FA7) Last of the row.)
                Toggle("Land plans", "the fronts' plans: our own in our colour; the enemy's as the reports have them, with grade and age, fading over 48 hours unless confirmed. On by default.",
                    "M 1,9 C 4,6 7,11 11,8 C 14,6 17,10 21,7 M 5,21 C 7,16 11,13 13,3 M 8.8,6.4 L 13,3 L 15.8,7.7", () => ModOptions.Current.ShowLandPlans, v => ModOptions.Current.ShowLandPlans = v),
            };
            foreach (IntelToggle t in toggles)
                t.Changed = changed;
            return toggles;
        }

        private static IntelToggle Toggle(string name, string line, string glyph, Func<bool> get, Action<bool> put)
        {
            var toggle = new IntelToggle { Name = name, Tip = line, Glyph = Geometry.Parse(glyph), Get = get, Put = put };
            toggle.Command = new SeaPower.DelegateCommand(_ =>
            {
                try
                {
                    toggle.Flip();
                    // ((Globe map, package 5) A path's visibility, read by the game's line sync with no event: a still globe rendered again.)
                    GlobeIdle.Wake(GlobeIdle.Switch);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"INTEL toggle {name}: {e}");
                }
            });
            return toggle;
        }
    }
}

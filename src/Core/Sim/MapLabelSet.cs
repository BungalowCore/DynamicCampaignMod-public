using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q4.5) What the map's labels are: pure, shared by the map's layers and the tests. The look:
    // names #9cc4ee, the enemy's #f2b0a8, a 3 px #141a20 halo; a group's command flag small, inline before its name; a group in port (no name in
    // the game) and a base: their flags alone beside the port's icon. Every label at the Options' label size. Only labels: the symbols' sizes are
    // read here, never changed. Each stands at its home beside its symbol (MapLabelPlacer), none moved apart.
    internal static class MapLabelSet
    {
        public const byte OursR = 0x9C, OursG = 0xC4, OursB = 0xEE, EnemyR = 0xF2, EnemyG = 0xB0, EnemyB = 0xA8, HaloR = 0x14, HaloG = 0x1A, HaloB = 0x20;
        public const double HaloPx = 3;
        // The group names' size at Normal, and the name's space from its flag.
        public const double GroupSize = 12, FlagGap = 3;
        // The game's selection square (22.5) round a unit's symbol; its name's foot 15 px over the point, as the game's template (its home).
        public const double GroupSymbolHalf = 11.25, GroupGapAbove = 3.75;
        // (The base's marker as BaseLayer draws it: Full / Minor, a port with its airfield wider; 6 px for its brackets.)
        public const double BaseFull = 21, BaseMinor = 16, BaseBracket = 6;
        public const double BaseNameSize = 12, BaseMinorNameSize = 11, BaseFieldSize = 10;
        public const double BaseNameSpacing = 60, BaseFieldSpacing = 40;
        // (Pixels a degree: the sectors' names as SectorLayer fades them: one zoom step further in, 14 and 8 before.)
        public const double SectorNameFullPpd = 28, SectorNameGonePpd = 16;
        public const double SectorSize = 11;
        // Flags per line beside a port, and the space between them.
        public const int FlagColumns = 4;
        public const double FlagSpace = 2;

        // A text's size at a font size (spacing in 1/1000 em, as Noesis' CharacterSpacing): an estimate of the game's Roboto, for a text not
        // measured yet (the map measures the real one).
        public static (double W, double H) TextSize(string text, double size, double spacing = 0)
        {
            double width = 0;
            foreach (char c in text ?? "")
                width += (c == ' ' ? 0.27 : char.IsUpper(c) ? 0.65 : char.IsDigit(c) ? 0.56 : "iljt.,:;'()".IndexOf(c) >= 0 ? 0.3 : 0.54) * size + spacing / 1000 * size;
            return (width, Math.Ceiling(size * 1.2));
        }

        // A command flag at text height (the page's sizes): its width and height, the scale of CommandFlags' 26 x 15 drawing and how far up to
        // shift it (a pennant's outline starts 2 units down its box).
        public static (double W, double H, double Scale, double Shift) FlagSize(CommandFlags.Kind kind, double fontSize)
        {
            double scale = (kind == CommandFlags.Kind.Pennant ? 0.74 : 0.624) * fontSize / 12;
            return kind == CommandFlags.Kind.Pennant ? (26 * scale, 8 * scale, scale, 2 * scale) : (26 * scale, 15 * scale, scale, 0);
        }

        // --- The labels ---------------------------------------------------------------------------------------------------------------

        // A group's name, its flag before it (flag 0 x 0: none), over its symbol as the game writes it.
        public static MapLabelPlacer.Label Group(double textW, double textH, double flagW, double flagH)
        {
            var label = new MapLabelPlacer.Label { Home = MapLabelPlacer.Side.Above, SymW = GroupSymbolHalf, SymH = GroupSymbolHalf, GapY = GroupGapAbove, GapX = 2 };
            (label.W, label.H) = GroupBox(textW, textH, flagW, flagH);
            return label;
        }

        public static (double W, double H) GroupBox(double textW, double textH, double flagW, double flagH) =>
            (textW + flagW + (flagW > 0 && textW > 0 ? FlagGap : 0), Math.Max(textH, flagH));

        // The base's markers, as BaseLayer draws them: an airfield drawn with its port isn't one.
        public static IEnumerable<BaseDefinition> BaseMarkers(CampaignDefinition definition) =>
            definition.bases.Where(b => !(b.kind == BaseKind.AirBase && definition.ColocatedPort(b) != null));

        // The marker's width and height.
        public static (double W, double H) BaseMarkerSize(BaseDefinition b, BaseDefinition airfield)
        {
            double size = b.kind == BaseKind.Port ? BaseMinor : BaseFull;
            int icons = b.kind != BaseKind.AirBase && airfield != null ? 2 : 1;
            return (size * icons - (icons - 1) * 3, size);
        }

        // A key city's dot, by tier (FrontLayer draws it).
        public static float TownDot(string tier) => tier == KeyCityDefinition.Capital ? 7 : tier == KeyCityDefinition.Major ? 5.5f : 4.5f;

        // The flags beside a port (or a group of ours with no symbol): left of its icon, in lines of FlagColumns.
        public static MapLabelPlacer.Label FlagRow(double symW, double symH, double w, double h) => new MapLabelPlacer.Label
        {
            Home = MapLabelPlacer.Side.Left, SymW = symW, SymH = symH, GapX = 3, GapY = 2, W = w, H = h,
        };

        public static (double W, double H) RowSize(int flags, double cellW, double cellH)
        {
            int columns = Math.Min(flags, FlagColumns), lines = (flags + FlagColumns - 1) / FlagColumns;
            return (columns * cellW + (columns - 1) * FlagSpace, lines * cellH + (lines - 1) * FlagSpace);
        }

        // Where the flags of a marker gather: its port (the port of an airfield drawn with one), or null: on its own, where it is.
        public static BaseDefinition RowBase(CampaignState state, CommandMarkers.Marker marker)
        {
            BaseDefinition b = marker.PortId == null ? null : state.Base(marker.PortId);
            return b == null ? null : state.Definition.ColocatedPort(b) ?? b;
        }

        // An airfield near a port's marker puts its name on the left (BaseLayer: as it was).
        public const double NeighbourNm = 60;

        public static bool BaseNameLeft(CampaignDefinition definition, BaseDefinition b) =>
            b.kind == BaseKind.AirBase && definition.bases.Any(p => p != b && p.kind != BaseKind.AirBase && GeoPoint.DistanceNm(new GeoPoint(p.lat, p.lon), new GeoPoint(b.lat, b.lon)) <= NeighbourNm);
    }
}

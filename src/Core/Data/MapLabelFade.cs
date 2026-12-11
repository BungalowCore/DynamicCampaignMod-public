using System;

namespace DynamicCampaignMod.Core.Data
{
    // (0.25.1 G5: when zoomed far out, unit and port names fade out, for a clean global view) How opaque the campaign map's
    // base names and group names are at a zoom, in pixels per degree of longitude (as MapNameStyle's bands): whole from FullPpd up, faded
    // out to none at GonePpd. (Things appear one zoom step further in: 12 and 8 before.)
    // The opening view is about 22, so they are just short of whole there. The groups' symbols stay; the bases' markers fade on their own
    // (BaseMarkerFade). In steps of Step, so a zoom in progress sets them again only when the step changes (UI/Map/LabelFade). Pure: tested
    // in MapNamesTests.
    public static class MapLabelFade
    {
        public const double FullPpd = 24, GonePpd = 16, Step = 0.05;

        public static double Opacity(double ppd)
        {
            if (double.IsNaN(ppd) || ppd >= FullPpd)
                return 1;
            if (ppd <= GonePpd)
                return 0;
            double ramp = (ppd - GonePpd) / (FullPpd - GonePpd);
            return Math.Round(ramp / Step) * Step;
        }
    }

    // (Ports and airbases disappear with the zoom, small ones first) A base's marker on the campaign map: an
    // airfield's or a minor port's whole down to where the names are gone (MapLabelFade.GonePpd), none half a zoom step further out; a naval
    // base's, a landmark, a whole zoom step after those. In MapLabelFade's steps (UI/Map/BaseLayer.FadeMarkers).
    public static class BaseMarkerFade
    {
        public const double MinorFullPpd = MapLabelFade.GonePpd, MinorGonePpd = MinorFullPpd / 1.4142135623730951;
        public const double NavalFullPpd = MinorFullPpd / 2, NavalGonePpd = MinorGonePpd / 2;

        public static double Opacity(double ppd, bool naval)
        {
            double full = naval ? NavalFullPpd : MinorFullPpd, gone = naval ? NavalGonePpd : MinorGonePpd;
            if (double.IsNaN(ppd) || ppd >= full)
                return 1;
            if (ppd <= gone)
                return 0;
            return Math.Round((ppd - gone) / (full - gone) / MapLabelFade.Step) * MapLabelFade.Step;
        }
    }
}

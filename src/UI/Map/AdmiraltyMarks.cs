using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Noesis;

namespace DynamicCampaignMod.UI.Map
{
    // One order's circle on the campaign map: where, its colour, its title, the progress line under it (a strike under way; null: none), drawn stronger when it is the briefing's.
    internal sealed class AreaMark
    {
        internal Admiralty Admiralty;
        public AdmiraltyOrder Order;
        public Color Colour;
        public string Title;
        public bool Strong;
        // (Read as it is drawn, not at each look.)
        // ((Rework G10) Air support's: the days, the aircraft, what they do.)
        // ((Rework G8) A SEAL insertion's: no boat near yet, her miles off, or the team has not gone (Admiralty.SealLine).)
        public string Progress => Order.Kind == OrderKind.Rescue ? Admiralty.RescueLine(Order) : Order.Kind == OrderKind.CableTap ? Admiralty.TapLine(Order) : Order.IsAirSupport && Order.Status == OrderStatus.Active ? Admiralty.Support?.OrderLine(Order)
            : Order.Kind == OrderKind.LandStrike && Order.Status == OrderStatus.Active ? Admiralty.ProgressOf(Order) : Order.Kind == OrderKind.SealInsertion ? Admiralty.SealLine(Order) : null;
    }

    // ((Rework G8) The SEAL team's watch: 100 nm round its spot while it watches, its plate's two lines (Admiralty.SealWatchWords); the order that
    // put it ashore and the end of the watch, for the layer's signature (made once as it starts, taken off as it ends).)
    internal sealed class WatchMark
    {
        public GeoPoint At;
        public double Nm;
        public string Title, Line;
        public int OrderId;
        public DateTime Until;
    }

    // ((Rework G7) What the Admiralty's layer draws, worked out apart from the map so it can be tested with no map:
    // - each order offered or under way about an area, in its category's colour (AreaMark), a strike's progress line under its title once it runs;
    // - a land site only while its order runs (the site exists nowhere else: Sim/LandSites): its ring and title as any order's, and its symbol and name (Sites);
    // - with the Options' order areas off the rings and titles go, but a running site's symbol and name stay: nothing else on the map says it is there.
    // AdmiraltyLayer makes its elements from this only when its signature changes (a short string of each mark's id, place and progress, built at the UI's throttled tick as before: the map is never redrawn for nothing).)
    internal sealed class AdmiraltyMarks
    {
        public static readonly Color Defensive = Color.FromArgb(255, 0x8C, 0xD8, 0xFF), Offensive = Color.FromArgb(255, 0xE0, 0x70, 0x50), Operation = Color.FromArgb(255, 0xF0, 0xA0, 0x30);

        public readonly List<AreaMark> Areas = new List<AreaMark>();
        public readonly List<AdmiraltyOrder> Sites = new List<AdmiraltyOrder>();
        // ((Rework G11, CSAR) A rescue's lifebuoy, from its offer on: like a site's symbol it stays with the order areas off.)
        public readonly List<AdmiraltyOrder> Rescues = new List<AdmiraltyOrder>();
        // ((Rework G11, Ivy Bells) A cable tap's symbol, the same way.)
        public readonly List<AdmiraltyOrder> Cables = new List<AdmiraltyOrder>();
        // ((Rework G8) A SEAL insertion offered or under way: the dagger's disc at its spot and the staff's target as a land site's symbol and name,
        // the same way (they stay with the order areas off); gone when it ends.)
        public readonly List<AdmiraltyOrder> Seals = new List<AdmiraltyOrder>();
        // ((View 6) The team's watch, null while none watches; its dagger disc at the spot with it.)
        public WatchMark Watch;

        public static AdmiraltyMarks Of(Admiralty admiralty, int highlight, bool areasOn)
        {
            var marks = new AdmiraltyMarks();
            foreach (AdmiraltyOperation operation in admiralty.OpenOperations)
            {
                AdmiraltyOrder phase = admiralty.PhasesOf(operation).FirstOrDefault(p => p.Status == OrderStatus.Active) ?? admiralty.PhasesOf(operation).FirstOrDefault();
                if (phase != null)
                    marks.Areas.Add(Mark(admiralty, phase, Operation, operation.Id == highlight));
            }
            foreach (AdmiraltyOrder order in admiralty.Standing)
                marks.Areas.Add(Mark(admiralty, order, Admiralty.CategoryOf(order.Kind) == OrderCategory.Defensive ? Defensive : Offensive, order.Id == highlight));
            foreach (AdmiraltyOrder order in admiralty.RescuesOpen)
                marks.Areas.Add(Mark(admiralty, order, Defensive, order.Id == highlight));
            // (A planned tap is an operation's phase, drawn above.)
            foreach (AdmiraltyOrder order in admiralty.TapsOpen.Where(o => o.OperationId == 0))
                marks.Areas.Add(Mark(admiralty, order, Offensive, order.Id == highlight));
            marks.Areas.RemoveAll(m => m.Order.AreaNm <= 0 || (m.Order.IsSite || m.Order.IsAirSupport) && m.Order.Status != OrderStatus.Active);
            // ((Rework G10) Air support: its symbol on the line, as a site's.)
            marks.Sites.AddRange(marks.Areas.Where(m => m.Order.IsSite || m.Order.IsAirSupport).Select(m => m.Order));
            marks.Rescues.AddRange(marks.Areas.Where(m => m.Order.Kind == OrderKind.Rescue).Select(m => m.Order));
            marks.Cables.AddRange(marks.Areas.Where(m => m.Order.Kind == OrderKind.CableTap).Select(m => m.Order));
            marks.Seals.AddRange(marks.Areas.Where(m => m.Order.Kind == OrderKind.SealInsertion).Select(m => m.Order));
            if (admiralty.SealWatch() is { } watch)
                marks.Watch = new WatchMark { At = watch.At, Nm = Admiralty.SealReconNm, Title = watch.Title, Line = watch.Line, OrderId = watch.OrderId, Until = watch.Until };
            if (!areasOn)
                marks.Areas.Clear();
            return marks;
        }

        private static AreaMark Mark(Admiralty admiralty, AdmiraltyOrder order, Color colour, bool strong) =>
            new AreaMark { Admiralty = admiralty, Order = order, Colour = colour, Title = order.Title, Strong = strong };
    }
}

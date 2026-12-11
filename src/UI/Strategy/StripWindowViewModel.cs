using System;
using DynamicCampaignMod.UI.Kit;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework Q1.0) A strip panel shown as a full game window like INTEL (Messages, Admiralty, Victory, Fronts, Logistics,
    // Shipyard, Economy; the Fleet stays docked beside the strip): the window's model (CampaignUI.SyncStripWindow, WindowService's "strip"
    // window). Its view is the panel's own file (Strategy/Panels/<View>), the shared frame put in by include: the styles (Kit/StripStyles.xaml),
    // the header (Kit/StripHeader.xaml, {Binding Header}) and the body bound to {Binding Body}, the panel's view model as it was. Sized to the
    // host as INTEL is (IntelWindowViewModel: at most 1824 x 900 in the content's units, about 1840 x 930 with its frame at 1080p, at least
    // 1100 x 560 unless the host is smaller), but beside the strip: the width the strip leaves; smaller screens and larger UI scales (75-150 %)
    // shrink it, each column of the body scrolling by itself. Refresh only sizes it (WindowService ticks it): the body is refreshed by
    // StrategyViewModel.Refresh as before, only while its panel is shown, on change only.
    public sealed class StripWindowViewModel : ViewModel
    {
        // (INTEL's sizes.)
        public const double MostWidth = UI.Intel.IntelWindowViewModel.MostWidth, MostHeight = UI.Intel.IntelWindowViewModel.MostHeight,
            LeastWidth = UI.Intel.IntelWindowViewModel.LeastWidth, LeastHeight = UI.Intel.IntelWindowViewModel.LeastHeight;
        // (The window's own frame and a little room each side, in the host's units.)
        private const double SideRoom = 12;

        internal StripWindowViewModel(string panel, string title, string view, IStripPanel body)
        {
            Panel = panel;
            Title = title;
            View = view;
            Body = body;
            Header = body.Header;
        }

        internal string Panel { get; }
        internal string Title { get; }
        // The embedded view's file name (Strategy/Panels/*Window.xaml).
        internal string View { get; }
        // (Typed object: bound by its own type's members.)
        public object Body { get; }
        public PanelHeader Header { get; }

        private double _viewWidth = MostWidth, _viewHeight = MostHeight;
        public double ViewWidth { get => _viewWidth; private set => Set(ref _viewWidth, value); }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }

        public override void Refresh()
        {
            var (width, height) = Sizes(WindowService.HostSize().Width, WindowService.ContentMaxHeight(), UiScale.Factor);
            ViewWidth = width;
            ViewHeight = height;
        }

        // The view's size in the content's units: the host's width less the strip (both at the interface scale) and the room each side, its
        // height as WindowService lets a window's content be (`contentHeight`, already in the content's units); never past MostWidth x
        // MostHeight, never under the least unless the host is smaller.
        internal static (double Width, double Height) Sizes(double hostWidth, double contentHeight, double factor)
        {
            factor = factor > 0 ? factor : 1;
            double width = Math.Max(400, (hostWidth - Core.Sim.TopBarView.StripWidth * factor - 2 * SideRoom) / factor), height = Math.Max(320, contentHeight);
            return (Math.Round(Math.Min(width, Math.Max(LeastWidth, Math.Min(MostWidth, width)))),
                    Math.Round(Math.Min(height, Math.Max(LeastHeight, Math.Min(MostHeight, height)))));
        }
    }
}

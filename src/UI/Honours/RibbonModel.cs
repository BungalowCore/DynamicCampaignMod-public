using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Noesis;

namespace DynamicCampaignMod.UI.Honours
{
    // ((Rework M1e) An award's ribbon: the game's picture (given: CitationViewModel.cs reads it from Kit/MedalArt), else drawn from its stripes
    // (AwardDefinition.stripes and widths), `width` x `height`; its count beside it when he holds it more than once ("x3"); its tooltip the name
    // and the latest deed.)
    public sealed partial class RibbonModel
    {
        internal RibbonModel(CampaignState state, string awardId, ImageSource picture, double width, double height, int count = 1, string tip = null, ICommand open = null)
        {
            AwardDefinition definition = Awards.Book(state).Award(awardId);
            Width = width;
            Height = height;
            Picture = picture;
            List<string> colours = definition?.stripes ?? new List<string> { "#5A6A7A" };
            List<double> widths = definition?.widths != null && definition.widths.Count == colours.Count ? definition.widths : colours.Select(_ => 1.0).ToList();
            double total = Math.Max(1e-6, widths.Sum());
            Stripes = colours.Select((c, i) => new Stripe(c, width * widths[i] / total)).ToList();
            Count = count > 1 ? $"x{count}" : "";
            ToolTip = tip;
            OpenCommand = open;
        }

        public double Width { get; }
        public double Height { get; }
        // (Its slot in the Service Record's rack: the game's 2 px each side and 4 above and below.)
        public double SlotWidth => Width + 4;
        public double SlotHeight => Height + 8;
        public ImageSource Picture { get; }
        public Visibility PictureVisibility => Picture != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StripesVisibility => Picture == null ? Visibility.Visible : Visibility.Collapsed;
        public List<Stripe> Stripes { get; }
        public string Count { get; }
        public Visibility CountVisibility => Count.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string ToolTip { get; }
        public ICommand OpenCommand { get; }
        // Under it in the Service Record's rack: the award's name, its date (a unit award's task forces).
        public string Name { get; internal set; }
        public string Line { get; internal set; }
        // (Shown while the rack's ribbons fit one row with them: RecordSizes.Captions; a fuller rack has the small ribbons alone.)
        public Visibility CaptionVisibility { get; internal set; } = Visibility.Visible;
    }

    // ((The Service Record made larger) The Service Record's sizes by its
    // window's: the full design's at the strip windows' full width (1824), shrinking evenly to the game's own (the panel's before) at their least
    // (1100), where the full design's would leave the commander's name no room. Its columns as high as the view inside its margin, never under what
    // the header, the rack and a few lines of record need (a shorter window scrolls them). Pure; the view binds them as Sizes.
    public sealed class RecordSizes
    {
        // (The columns' least height: the header, the rack and a record of six lines. 820 at the full width; 1000 at the least, where a long
        // name takes three lines beside the portrait and a dozen small ribbons four rows. A window shorter than that scrolls the columns.)
        public const double FullWidth = 1824, LeastWidth = 1100, ViewMargin = 16;

        public RecordSizes(double viewWidth, double viewHeight, double portraitFactor = 1)
        {
            Fit = Math.Max(0, Math.Min(1, (viewWidth - LeastWidth) / (FullWidth - LeastWidth)));
            // (The rack's row: the view less its margins, the left column and its gap, the rack's own margins and its note on the right.)
            RibbonsARow = (int)Math.Max(1, Math.Floor((viewWidth - 2 * ViewMargin - Between(240, 300) - 14 - 36 - RackNoteRoom) / CaptionedSlot));
            ColumnHeight = Math.Max(Between(1000, 820), viewHeight - 2 * ViewMargin);
            // (At the Options' portrait size, but never past PortraitShare of the column: the largest portrait (x1.5) at the
            // full width took most of it and squeezed the record under the header.
            double tall = Between(240, 340) * portraitFactor, cap = Math.Min(1, ColumnHeight * PortraitShare / Math.Max(1, tall));
            PortraitWidth = Math.Round(Between(180, 255) * portraitFactor * cap);
            PortraitHeight = Math.Round(tall * cap);
        }

        private double Between(double least, double full) => Math.Round(least + (full - least) * Fit);

        // 0 at the least width, 1 at the full one.
        public double Fit { get; }
        public double ColumnHeight { get; }
        public double LeftWidth => Between(240, 300);
        public double FlagWidth => Between(82, 118);
        public double FlagHeight => Between(52, 77);
        public double EmblemSide => Between(52, 78);
        public double PortraitWidth { get; }
        public double PortraitHeight { get; }
        public double NameSize => Between(34, 46);
        public double RankWidth => Between(280, 430);
        public double RankSize => Between(24, 34);
        public double InsigniaWidth => Between(88, 132);
        public double InsigniaHeight => Between(44, 70);
        public double BoardHeight => Between(28, 42);
        public double RibbonWidth => Between(112, 166);
        public double RibbonHeight => Between(28, 46);
        // The latest citation: its medal's place and its name's size.
        public const double PortraitShare = 0.45;
        public double MedalWidth => Between(120, 238);
        public double MedalHeight => Between(150, 190);
        public double CitationSize => Between(16, 22);

        // The rack: each ribbon with its name and date under it while they all fit one row (a caption up to CaptionWidth wide); more than
        // that (a long career), the game's small ribbons without captions, their names in their tooltips, so the rack stays a few rows
        // and the record under it keeps its room.
        public const double CaptionWidth = 200, CaptionedSlot = CaptionWidth + 26, RackNoteRoom = 290, SmallRibbonWidth = 112, SmallRibbonHeight = 28;
        public int RibbonsARow { get; }
        public bool Captions(int ribbons) => ribbons <= RibbonsARow;
        public double RibbonWidthFor(int ribbons) => Captions(ribbons) ? RibbonWidth : SmallRibbonWidth;
        public double RibbonHeightFor(int ribbons) => Captions(ribbons) ? RibbonHeight : SmallRibbonHeight;
    }

    // A label and its value in the Service Record: a figure of the campaign record, a post held, a promotion or a relief.
    public sealed class RecordLine
    {
        internal RecordLine(string label, string value)
        {
            Label = label;
            Value = value;
        }

        public string Label { get; }
        public string Value { get; }
    }

    // ((Rework M1g-2) A line of the service log: its date, what, the points it brought (an award's), its tooltip, its citation's command.)
    public sealed class LogRow
    {
        internal LogRow(string date, string text, string mark, string tip, ICommand open)
        {
            Date = date;
            Text = text;
            Mark = mark;
            Tip = tip;
            OpenCommand = open;
        }

        // (Only a line with a citation behaves as a button.)
        public bool HasCitation => OpenCommand != null;
        public string Date { get; }
        public string Text { get; }
        public string Mark { get; }
        public string Tip { get; }
        public ICommand OpenCommand { get; }
    }

    public sealed class Stripe
    {
        internal Stripe(string colour, double width)
        {
            Width = width;
            Color c = Color.FromArgb(255, 90, 106, 122);
            if (colour != null && colour.Length == 7 && colour[0] == '#'
                && int.TryParse(colour.Substring(1), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int rgb))
                c = Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8 & 0xFF), (byte)(rgb & 0xFF));
            Brush = new SolidColorBrush(c);
        }

        public double Width { get; }
        public Brush Brush { get; }
    }
}

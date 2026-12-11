using System.Linq;
using System.Security;
using System.Text;

namespace DynamicCampaignMod.Core.Sim
{
    // A briefing (ContactBriefing, OrderBriefing, OutcomePaper, WarPapers, Story's SITREP) laid out as XAML text (no Noesis here: the UI
    // parses it), two ways:
    // - Body: as the game lays out its own mission briefings (their BriefingText_<language>.xml: a grid of From / To / Info, SUBJ and the
    //   date-time group on the right, then the numbered sections in one wrapped text of line breaks): the battle's own briefing
    //   (Game/Battle/MissionWriter writes it as the mission's MissionBriefingLeftPane, shown by the game on its paper, in its own header
    //   font size: MissionFontSize);
    // - Paper: ((Rework M1g-2) for our own screens, as the game's campaign events print their message traffic (NavalMessage):
    //   the naval message on paper (its colour #D8D0BE here, the game's paper picture laid over it by the UI), see Paper below.
    // The briefing's closing ("Good hunting. CINCPACFLT sends.") under the sections, on its own line.
    internal static class BriefingPaper
    {
        public const string PaperColour = "#FFD8D0BE";
        // The font size the game's own briefing files use (a resource of its briefing pane).
        public const string MissionFontSize = "{StaticResource Font.Size.Header}";
        private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

        public static string Body(Briefing briefing, string fontSize = "13")
        {
            var x = new StringBuilder();
            x.Append($"<Grid {Ns}>");
            x.Append("<Grid.RowDefinitions><RowDefinition Height=\"Auto\"/><RowDefinition Height=\"Auto\"/><RowDefinition Height=\"Auto\"/>"
                     + "<RowDefinition Height=\"10\"/><RowDefinition Height=\"Auto\"/><RowDefinition Height=\"14\"/><RowDefinition Height=\"Auto\"/>"
                     + "<RowDefinition Height=\"Auto\"/></Grid.RowDefinitions>");
            x.Append("<Grid.ColumnDefinitions><ColumnDefinition Width=\"Auto\"/><ColumnDefinition Width=\"10\"/><ColumnDefinition Width=\"*\"/>"
                     + "<ColumnDefinition Width=\"Auto\"/></Grid.ColumnDefinitions>");
            void Cell(int row, int column, string text, bool wrap = false) =>
                x.Append($"<TextBlock Grid.Row=\"{row}\" Grid.Column=\"{column}\" FontSize=\"{fontSize}\"{(wrap ? " TextWrapping=\"Wrap\"" : "")} Text=\"{Escape(text)}\"/>");
            Cell(0, 0, "From:");
            Cell(0, 2, briefing.From, wrap: true);
            Cell(1, 0, "To:");
            Cell(1, 2, briefing.To, wrap: true);
            Cell(2, 0, "Info:");
            Cell(2, 2, briefing.Info, wrap: true);
            Cell(4, 0, "SUBJ:");
            Cell(4, 2, briefing.Subject, wrap: true);
            x.Append($"<TextBlock Grid.Row=\"4\" Grid.Column=\"3\" Margin=\"10,0,0,0\" FontSize=\"{fontSize}\" Text=\"{Escape(briefing.DateTimeGroup)}\"/>");
            x.Append($"<TextBlock Grid.Row=\"6\" Grid.ColumnSpan=\"4\" FontSize=\"{fontSize}\" TextWrapping=\"Wrap\">");
            for (int s = 0; s < briefing.Sections.Count; s++)
            {
                if (s > 0)
                    x.Append("<LineBreak/><LineBreak/>");
                x.Append($"<Run Text=\"{Escape($"{s + 1}. (S) {briefing.Sections[s].Title}:")}\"/>");
                foreach (var (line, i) in briefing.Sections[s].Lines.Select((l, i) => (l, i)))
                    x.Append($"<LineBreak/><Run Text=\"{Escape($"{s + 1}.{i + 1} {line}")}\"/>");
            }
            x.Append("</TextBlock>");
            if (!string.IsNullOrWhiteSpace(briefing.Closing))
                x.Append($"<TextBlock Grid.Row=\"7\" Grid.ColumnSpan=\"4\" Margin=\"0,14,0,0\" FontSize=\"{fontSize}\" TextWrapping=\"Wrap\" Text=\"{Escape(briefing.Closing)}\"/>");
            x.Append("</Grid>");
            return x.ToString();
        }

        // ((Rework M1g-2: the relief, promotion and outcome papers as the game's naval message) The paper for our own screens (the
        // Admiralty's orders and outcome papers, the opening SITREP, the peace offer and the end-of-war paper, the deployment screen's BRIEFING
        // tab) laid out as the game's campaign events print their message traffic (NavalMessage): "NAVAL MESSAGE", the classification between
        // stars and the department over a double rule; the precedence and date-time group, the routing line; the FM / TO / INFO / SUBJ grid;
        // the classification and BT; the numbered sections and the closing; BT and the message's number. Courier New, black, on the paper's
        // colour (the UI lays the game's own paper picture over it: UI/Report/PaperViewModel.OnPaper; the colour stays where the picture can't be read),
        // its shadow as the game's papers have. Sized by its window (the docked papers are narrower than the game's 900): PaperFontSize,
        // PaperPadding.
        public const int PaperFontSize = 14, PaperPadding = 36;
        // ((Rework Q3.1) The places on a paper the UI fills (UI/Report/PaperViewModel): the crest at its head (CrestSide square), the aside
        // beside its text.)
        public const string CrestName = "PaperCrest", AsideName = "PaperAside";
        public const int CrestSide = 56;

        public static string Paper(Briefing briefing)
        {
            var x = new StringBuilder();
            string classification = briefing.Classification ?? NavalMessage.Secret;
            string precedence = briefing.Precedence ?? NavalMessage.Priority;
            string key = $"{briefing.From}|{briefing.Subject}|{briefing.DateTimeGroup}";
            x.Append($"<Border {Ns} Background=\"{PaperColour}\" Padding=\"{PaperPadding}\" TextElement.Foreground=\"#FF000000\" TextElement.FontFamily=\"Courier New\""
                     + $" TextElement.FontSize=\"{PaperFontSize}\">");
            x.Append("<Border.Effect><DropShadowEffect/></Border.Effect>");
            x.Append("<Border.Resources><Style TargetType=\"{x:Type TextBlock}\"><Setter Property=\"Foreground\" Value=\"#FF000000\"/>"
                     + "<Setter Property=\"FontFamily\" Value=\"Courier New\"/></Style></Border.Resources>");
            x.Append("<StackPanel>");
            // The title row: ((Rework Q3.1, c5) the issuing navy's crest where the UI has its picture (CrestName:
            // collapsed until it is put in), NAVAL MESSAGE over the department, the classification between stars on the right.)
            x.Append("<Grid><Grid.ColumnDefinitions><ColumnDefinition Width=\"Auto\"/><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"Auto\"/></Grid.ColumnDefinitions>");
            x.Append($"<Image x:Name=\"{CrestName}\" Width=\"{CrestSide}\" Height=\"{CrestSide}\" Margin=\"0,0,14,0\" Stretch=\"Uniform\" VerticalAlignment=\"Center\" Visibility=\"Collapsed\"/>");
            x.Append("<StackPanel Grid.Column=\"1\" VerticalAlignment=\"Center\">");
            x.Append($"<TextBlock Text=\"{NavalMessage.Title}\" FontFamily=\"Arial Narrow Bold\" FontSize=\"20\" FontWeight=\"Bold\"/>");
            if (!string.IsNullOrWhiteSpace(briefing.Department))
                x.Append($"<TextBlock Text=\"{Escape(briefing.Department)}\" TextWrapping=\"Wrap\"/>");
            x.Append("</StackPanel>");
            x.Append($"<TextBlock Grid.Column=\"2\" Text=\"{Escape(NavalMessage.Banner(classification, 3))}\" FontWeight=\"Bold\" VerticalAlignment=\"Center\" Margin=\"12,0,0,0\"/>");
            x.Append("</Grid>");
            x.Append("<Rectangle Height=\"1\" Fill=\"#FF000000\" Margin=\"0,0,0,1\"/><Rectangle Height=\"1\" Fill=\"#FF000000\" Margin=\"0,0,0,10\"/>");
            // The precedence and its date-time group; the routing line.
            x.Append("<Grid><Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"Auto\"/></Grid.ColumnDefinitions>");
            x.Append($"<StackPanel><TextBlock Text=\"{Escape(precedence)}\"/><TextBlock Text=\"{Escape(NavalMessage.PrecedenceLine(precedence, briefing.DateTimeGroup))}\"/></StackPanel>");
            x.Append($"<TextBlock Grid.Column=\"1\" Text=\"{Escape(NavalMessage.Routing(briefing.From, key, briefing.At))}\" VerticalAlignment=\"Bottom\"/>");
            x.Append("</Grid>");
            // FM / TO / INFO / SUBJ.
            x.Append("<Grid Margin=\"0,14,0,0\"><Grid.ColumnDefinitions><ColumnDefinition Width=\"Auto\"/><ColumnDefinition Width=\"10\"/><ColumnDefinition Width=\"*\"/></Grid.ColumnDefinitions>"
                     + "<Grid.RowDefinitions><RowDefinition Height=\"Auto\"/><RowDefinition Height=\"Auto\"/><RowDefinition Height=\"Auto\"/><RowDefinition Height=\"Auto\"/></Grid.RowDefinitions>");
            void Field(int row, string label, string text)
            {
                x.Append($"<TextBlock Grid.Row=\"{row}\" Text=\"{label}\"/>");
                x.Append($"<TextBlock Grid.Row=\"{row}\" Grid.Column=\"2\" TextWrapping=\"Wrap\" Text=\"{Escape(text)}\"/>");
            }
            Field(0, "FM", briefing.From);
            Field(1, "TO", briefing.To);
            Field(2, "INFO", briefing.Info);
            Field(3, "SUBJ", briefing.Subject);
            x.Append("</Grid>");
            // The classification and the break, the text, the break and the number.
            x.Append($"<TextBlock Margin=\"0,18,0,0\" Text=\"{Escape(classification)}\"/><TextBlock Text=\"{NavalMessage.Break}\"/>");
            // ((Rework Q3.1, c5) The text, with room on its right for what the UI pins beside it (AsideName: the order's area as a chart; collapsed
            // until it is put in).)
            x.Append("<Grid Margin=\"0,12,0,0\"><Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"Auto\"/></Grid.ColumnDefinitions>");
            x.Append("<TextBlock TextWrapping=\"Wrap\">");
            for (int s = 0; s < briefing.Sections.Count; s++)
            {
                if (s > 0)
                    x.Append("<LineBreak/><LineBreak/>");
                // (Each heading marked with the paper's own classification.)
                x.Append($"<Run Text=\"{Escape($"{s + 1}. ({NavalMessage.Letter(classification)}) {briefing.Sections[s].Title}:")}\"/>");
                foreach (var (line, i) in briefing.Sections[s].Lines.Select((l, i) => (l, i)))
                    x.Append($"<LineBreak/><Run Text=\"{Escape($"{s + 1}.{i + 1} {line}")}\"/>");
            }
            x.Append("</TextBlock>");
            x.Append($"<Border x:Name=\"{AsideName}\" Grid.Column=\"1\" Margin=\"18,0,0,0\" VerticalAlignment=\"Top\" Visibility=\"Collapsed\"/>");
            x.Append("</Grid>");
            if (!string.IsNullOrWhiteSpace(briefing.Closing))
                x.Append($"<TextBlock Margin=\"0,14,0,0\" TextWrapping=\"Wrap\" Text=\"{Escape(briefing.Closing)}\"/>");
            x.Append($"<TextBlock Margin=\"0,14,0,0\" Text=\"{NavalMessage.Break}\"/><TextBlock Text=\"#{NavalMessage.Serial(key)}\"/>");
            x.Append("</StackPanel></Border>");
            return x.ToString();
        }

        private static string Escape(string text) => SecurityElement.Escape(text ?? "");
    }
}

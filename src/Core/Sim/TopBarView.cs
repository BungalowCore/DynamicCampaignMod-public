using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework M1f-3: the top bar, the time compression kept on the right) What
    // the campaign screen's top bar shows, worked out here (pure, tested) so that UI/TopBar only binds it:
    // - the war will as a tug-of-war: each side's share of the rope (ours / (ours + theirs)), the 24 h trend of each meter from its hourly
    //   history (WarWillState.Hourly), and where the rope's middle would stand once a side's meter fell to the talks' threshold (the marks);
    // - ((Rework M1g-3) the war's day, "DAY 28" (the clock is the game's own); the bar's fit as it narrows and the war will's labels
    //   chosen to fit, never cut (Fit, SideNames, Header, Footer);
    // - the shoulder boards of a rank, drawn: a captain's four stripes, a flag officer's stars (one to five);
    // - the raids and missiles inbound in the player's command now (fog-safe: only those the player was told of, BaseStrikes.WarnRaids), the
    //   sector card's figure;
    // - the FLASH line: the one most urgent current alert (a raid or missiles inbound, then a base lost, attacked or threatened, a landing),
    //   folded away when there is none;
    // - the supply card's figure: the mean quality of the player's side's sea lanes.
    internal static class TopBarView
    {
        // (A told alert stays on the FLASH line this long, game hours; raids and missiles for as long as they fly.)
        public const double FlashHours = 6;
        // (The trend's span.)
        public const int TrendHours = 24;
        // The bar's height at a 1080-high screen (before the mod's interface scale); the FLASH line under it overlays the map.
        // ((Rework M1g-3) A flat strip as high as the game's own time block beside it, 58.)
        public const double BarHeight = 58, FlashHeight = 26;
        // ((Rework M1g-3) The map's left strip, the game's 48 x 40 icon toggles in it: 56 wide.)
        public const double StripWidth = 56;
        // ((Rework Q4.1) The campaign screen's bottom bar over the foot of the map, at the game's scale (UI/Kit/BottomBarOverlay):
        // the strip stands above it.)
        public const double BottomBarHeight = 52;

        // ((Packages 3 to 5) The layer panel draws down from the tool button, not up. The map tools'
        // flyout's VerticalOffset, in the strip's own units: 0 (its top level with its button's: Placement Right) whenever it fits above the
        // bottom bar, else up by just what it would run past it, never above the strip's top; worked out as it opens, from its button's top in
        // the strip, its height and the strip's height (CampaignUI measures them). As the game does for its own unit inspector
        // (LinearCampaignView: VerticalOffset = -Max(0, top + height - bottom)).
        public static double FlyoutOffset(double buttonTop, double flyoutHeight, double stripHeight) =>
            -Math.Min(Math.Max(0, buttonTop + flyoutHeight - stripHeight), Math.Max(0, buttonTop));

        // The flyout's height before it has ever been measured (its first opening), added up from StrategyBar.xaml's
        // styles as XamlTests adds it (which checks these figures against the XAML): borders and padding 12, the DRAW row (ToolButton 30), the
        // rule 9, a list's label (FlyoutRowLabel 9 at 1.34 a line, its margins 6), then the longer list's switches (IntelToggle 30, 2 under).
        public const double FlyoutChrome = 12 + 30 + 9 + 9 * 1.34 + 6, FlyoutSwitch = 30 + 2;

        public static double FlyoutHeight(int longerList) => FlyoutChrome + Math.Max(0, longerList) * FlyoutSwitch;

        // The strip's height in its own units on a screen `screenHeight` high (the game's units at its UI scale 1: a 1080 screen is 1080) at the
        // mod's interface scale `factor`: under the top bar (BarHeight at the factor), above the bottom bar (at the game's scale).
        public static double StripHeight(double screenHeight, double factor) => (screenHeight - BottomBarHeight) / factor - BarHeight;

        // ---- The war will ----

        // A side's change over the last TrendHours (from its start before then): now's value less the one TrendHours whole hours back, read
        // straight from the hours the steps wrote (WarWillState.Hourly); an older save's not written yet from its change list (WarWillView).
        public static double Trend(CampaignState state, string sideId)
        {
            double now = WarWill.Of(state, sideId);
            int hours = Math.Max(0, (int)Math.Floor((state.Now - state.Definition.start).TotalHours));
            int back = hours - TrendHours;
            if (back < 0)
                return now - WarWill.StartOf(state, sideId);
            if (state.WarWill.Hourly.TryGetValue(sideId, out List<double> kept) && back < kept.Count)
                return now - kept[back];
            List<double> values = WarWillView.Hourly(state, sideId);
            return now - values[Math.Min(back, values.Count - 1)];
        }

        // "+3", "-5", "0" (a whole number: the bar's figures are whole).
        public static string TrendText(double change)
        {
            double r = Math.Round(change, MidpointRounding.AwayFromZero);
            return r > 0 ? "+" + r.ToString("0", CultureInfo.InvariantCulture) : r < 0 ? "-" + (-r).ToString("0", CultureInfo.InvariantCulture) : "0";
        }

        // The rope: our share of it (0..1), a half when both meters are empty.
        public static double Share(double ours, double theirs)
        {
            ours = Math.Max(0, ours);
            theirs = Math.Max(0, theirs);
            return ours + theirs <= 0 ? 0.5 : ours / (ours + theirs);
        }

        // The talks' marks on the rope: where its middle would stand were our meter at the talks' threshold (theirs as now), and were theirs.
        public static (double Ours, double Theirs) TalksMarks(double ours, double theirs, double talksAt) =>
            (Share(talksAt, theirs), Share(ours, talksAt));

        // ((1.0.1, the war will's scale) The same at the save's own talks threshold (WarWill.TalksAt: a save begun on 400 its 25).)
        public static (double Ours, double Theirs) TalksMarks(CampaignState state, double ours, double theirs) => TalksMarks(ours, theirs, WarWill.TalksAt(state));

        // ---- The bar's fit (Rework M1g-3: "VAR WIL", "WARSA...": nothing clipped, at 1920 and narrower) ----

        // (The rope: the longest (a 500 block less its 14 px sides), the shortest before the bar folds a part away, the least; the
        // war will block's sides.)
        public const double TugFull = 472, TugCompact = 300, TugTight = 200, WillPadding = 28;
        // (What each fold frees, in the bar's units: the plate's climb block (132 and its gap), the four status cards' narrower form (112 to 88
        // each), FAST-FORWARD's word (its icon kept).)
        public const double ProgressBlockRoom = 144, CardsCompactRoom = 96, FastForwardWordRoom = 96;
        // (The gap kept between the war will's three labels; between a side's name and its figures.)
        public const double LabelGap = 10, NameGap = 6;
        // ((M1g-3a) The parts' 1 px right edges: the plate's, the war will's, the four cards' and the bell's.)
        public const double BordersRoom = 7;
        // ((M1g-3a: no fold oscillation) A fold made comes undone only with this much more room than it was made at.)
        public const double UnfoldMargin = 48;

        // How the bar is laid out at a width: what is folded, and the rope's length.
        internal sealed class BarFit
        {
            public bool ProgressFolded, CardsCompact, FastForwardIconOnly;
            public double TugWidth;
        }

        // The plate's width without its climb block (the block a fixed ProgressBlockRoom, collapsed when folded; its text column the same width
        // folded or not, its two forms in one cell, the hidden one keeping its room): what the fit is measured from, the same in both states.
        public static double PlateCore(double measured, bool folded) => measured - (folded ? 0 : ProgressBlockRoom);

        // From the parts' widths unfolded (the bar, the commander plate, the status cards with the bell, FAST-FORWARD, the game's time block): the
        // room left for the war will, the parts' 1 px edges off. Under TugCompact the plate's climb folds into its thin form first, then the cards
        // narrow, then FAST-FORWARD keeps only its icon, until the rope has TugCompact; a fold already made (`was`) stays until the room is
        // UnfoldMargin over that. The rope as long as fits (TugFull at most), never under TugTight.
        // ((Rework I1c, round I-12) `count` status cards: five with the land war's FRONTS card, each narrowing by a quarter of CardsCompactRoom,
        // each its 1 px edge.)
        public static BarFit Fit(double bar, double plate, double cards, double fastForward, double timeRoom, BarFit was = null, int count = 4)
        {
            var fit = new BarFit();
            double room = bar - plate - cards - fastForward - timeRoom - WillPadding - BordersRoom - (count - 4);
            bool Fold(bool before) => room < TugCompact + (before ? UnfoldMargin : 0);
            if (Fold(was?.ProgressFolded == true))
            {
                fit.ProgressFolded = true;
                room += ProgressBlockRoom;
            }
            if (Fold(was?.CardsCompact == true))
            {
                fit.CardsCompact = true;
                room += CardsCompactRoom / 4 * count;
            }
            if (Fold(was?.FastForwardIconOnly == true))
            {
                fit.FastForwardIconOnly = true;
                room += FastForwardWordRoom;
            }
            fit.TugWidth = Math.Max(TugTight, Math.Min(TugFull, Math.Floor(room)));
            return fit;
        }

        // ((M1g-3a) A line in a box of `width` at `size` px: the first of its forms that fits (the longest first), else the last.)
        public static string Longest(IEnumerable<string> forms, double width, double size, bool bold = false)
        {
            string last = "";
            foreach (string form in forms)
            {
                if (string.IsNullOrEmpty(form))
                    continue;
                last = form;
                if (TextWidth(form, size, bold) <= width)
                    return form;
            }
            return last;
        }

        // The climb block's head beside its figure, in its ProgressBlockWidth: "next: Rear Admiral" -> "next: RADM" -> "next" (Theatre
        // Commander "next tier 3" ...), the figure ("41 / 60", "1,200 / 12,000") keeping its own width.
        public const double ProgressBlockWidth = 132;

        public static string ClimbHead(IEnumerable<string> forms, string figure) =>
            Longest(forms, ProgressBlockWidth - TextWidth(figure, 11) - NameGap, 11);

        // A text's width in the game's font (Roboto), estimated on the generous side: capitals and digits wider than lower case, spaces and the
        // middle dot narrow, M and W wide; bold a twentieth wider. What the bar's labels are chosen by, so that none is ever cut.
        public static double TextWidth(string text, double size, bool bold = false)
        {
            if (string.IsNullOrEmpty(text))
                return 0;
            double ems = 0;
            foreach (char c in text)
                ems += c == ' ' ? 0.27
                    : c == '·' || c == '.' || c == ',' || c == ':' || c == '\'' || c == 'I' || c == 'i' || c == 'l' || c == 'j' ? 0.3
                    : c == 'M' || c == 'W' ? 0.9 : c == 'm' || c == 'w' ? 0.85
                    : char.IsDigit(c) ? 0.58 : char.IsUpper(c) ? 0.7 : char.IsLower(c) ? 0.56 : 0.5;
            return ems * size * (bold ? 1.05 : 1);
        }

        // A side's name for the war will, the longest first: "US · JAPAN · AUSTRALIA AND ALLIES", "US · JAPAN · AUSTRALIA", "US"; "NATO: US · UK
        // · NORWAY AND ALLIES", ..., "NATO"; "SOVIET UNION · WARSAW PACT", "SOVIET UNION". Each a whole name, never cut.
        public static List<string> SideNames(string name)
        {
            var names = new List<string>();
            void Add(string s)
            {
                s = (s ?? "").Trim().ToUpperInvariant();
                if (s.Length > 0 && !names.Contains(s))
                    names.Add(s);
            }
            string Join(string s) => string.Join(" · ", (s ?? "").Split('/').Select(p => p.Trim()).Where(p => p.Length > 0));
            string Allies(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+and( its)? allies\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            Add(Join(name));
            Add(Join(Allies(name)));
            string first = name ?? "";
            int colon = first.IndexOf(':');
            if (colon > 0)
                first = first.Substring(0, colon);
            Add(Allies(first.Split('/')[0]));
            return names;
        }

        // The war will's top line at a rope's width: our side's name, the centre ("WAR WILL · DAY 28", else "DAY 28"), the enemy's name; each the
        // longest of its candidates that fits beside the figures (the value and the 24 h trend, NumbersWidth); "" when none does.
        public static (string Ours, string Centre, string Theirs) Header(double width, IList<string> ours, IList<string> theirs, IList<string> centre,
                                                                        double ourNumbers, double theirNumbers)
        {
            // (The centre stands in the middle: each side has half of what it leaves, the gap off; the wider figures must fit in their half.)
            double Half(string c) => (width - TextWidth(c, 11)) / 2 - LabelGap;
            string mid = centre.LastOrDefault() ?? "";
            foreach (string c in centre)
                if (Half(c) >= Math.Max(ourNumbers, theirNumbers) + NameGap)
                {
                    mid = c;
                    break;
                }
            double side = Half(mid);
            string Pick(IList<string> names, double numbers) => names.FirstOrDefault(n => TextWidth(n, 11) + NameGap + numbers <= side) ?? "";
            return (Pick(ours, ourNumbers), mid, Pick(theirs, theirNumbers));
        }

        // A side's figures on that line: its value (15 bold), its arrow and its trend (11).
        public static double NumbersWidth(string value, string trend) => TextWidth(value, 15, true) + 6 + 9 + 2 + TextWidth(trend, 11);

        // The line under the rope at its width (10.5 px): "talks at 25" at both ends, the weariness between (the first of its forms that fits);
        // when even the shortest doesn't, the talks' words go (their marks stay on the rope; the hover says them). ((M1g-3a) With
        // OFFER TERMS standing in the weariness' place (OfferTermsWidth), the talks' words only where they fit beside it.)
        public const double OfferTermsWidth = 94;

        public static (string Talks, string Weary) Footer(double width, string talks, IList<string> weary, bool offerTerms = false)
        {
            double ends = 2 * TextWidth(talks, 10.5);
            if (offerTerms)
                return (ends + OfferTermsWidth + 2 * LabelGap <= width ? talks : "", "");
            foreach (string w in weary)
                if (ends + TextWidth(w, 10.5) + 2 * LabelGap <= width)
                    return (talks, w);
            return ("", weary.FirstOrDefault(w => TextWidth(w, 10.5) <= width) ?? "");
        }

        // ---- The clock ----

        // ((Rework M1g-3: the time not shown twice) One clock, the game's: the bar keeps only the war's day, "DAY 28".)
        public static string DayTitle(CampaignState state) => $"DAY {WarPapers.DayOfWar(state, state.Now)}";

        // ---- The shoulder boards ----

        // (A board 60 x 18: the button end on the left.) A captain's (rank 0) four stripes across it; a flag officer's stars, one for the one-star
        // (Commodore, Rear Admiral lower half), two to five above; as path data, drawn in gold.
        public const double BoardWidth = 60, BoardHeight = 18;

        public static int BoardStars(int rankIndex) => Math.Max(0, Math.Min(5, rankIndex));

        public static string BoardMarks(int rankIndex)
        {
            int stars = BoardStars(rankIndex);
            var parts = new List<string>();
            if (stars == 0)
            {
                // Four stripes, 3 wide, 3 apart, from the outer end inwards.
                for (int i = 0; i < 4; i++)
                {
                    double x = BoardWidth - 8 - i * 6;
                    parts.Add($"M {F(x)},3 L {F(x + 3)},3 L {F(x + 3)},15 L {F(x)},15 Z");
                }
            }
            else
            {
                // The stars in a row from the outer end, each 9 wide.
                double r = stars >= 4 ? 4 : 4.6, step = stars >= 4 ? 9.5 : 11;
                for (int i = 0; i < stars; i++)
                    parts.Add(Star(BoardWidth - 8 - i * step, BoardHeight / 2, r));
            }
            return string.Join(" ", parts);
        }

        // A five-pointed star of outer radius `r` round (cx, cy), point up, as a closed path.
        public static string Star(double cx, double cy, double r)
        {
            var points = new List<string>();
            for (int i = 0; i < 10; i++)
            {
                double a = -Math.PI / 2 + i * Math.PI / 5, rr = i % 2 == 0 ? r : r * 0.4;
                points.Add($"{F(cx + rr * Math.Cos(a))},{F(cy + rr * Math.Sin(a))}");
            }
            return "M " + string.Join(" L ", points) + " Z";
        }

        // ---- What comes at the player's command now ----

        public sealed class Inbound
        {
            public string Text;
            public GeoPoint Where;
            public double Hours;
        }

        // The enemy raids flying at a base of the player's command (in Career, his post's; else his side's) that he was told of (BaseStrikes.
        // WarnRaids marks them in RaidsWarned), soonest first; then the enemy missiles told of on their way to one. ((M1f-3: no fog
        // leak) Under the fog only what his side sees: a raid whose contact is gone drops off (as WarnRaids needs a fresh one), its count, place
        // and speed are the contact's, its type only once identified ("n aircraft" before), no time without a speed seen; the missiles where
        // they were sighted.)
        public static List<Inbound> InboundNow(CampaignState state, IUnitCatalog catalog)
        {
            var list = new List<Inbound>();
            string player = state?.PlayerSideId;
            if (player == null)
                return list;
            bool fog = state.Definition.fogOfWar;
            SideIntel intel = state.IntelOf(player);
            foreach (Flight raid in state.Flights.Where(f => f.SideId != player && f.Mission?.Kind == MissionKind.StrikeBase && !f.Returning && state.RaidsWarned.Contains(f.Id)))
            {
                BaseDefinition target = state.Base(raid.Mission.BaseId);
                if (target == null || state.OwnerOf(target.id) != player || !Career.CommandsBase(state, target.id))
                    continue;
                intel.Contacts.TryGetValue(raid.Id, out Contact seen);
                // ((Rework O3) Nor one held as a datum now: Intel/ContactMarkers.HeldAsDatum.)
                if (fog && (seen == null || !intel.Sees(raid.Id, state.Now) || Intel.ContactMarkers.HeldAsDatum(intel, raid.Id)))
                    continue;
                bool named = !fog || seen.Identified;
                string type = named ? catalog?.Aircraft(raid.UnitIni)?.DisplayName : null;
                int count = fog ? Math.Max(1, seen.Count) : raid.Airframes.Count;
                GeoPoint at = fog ? seen.Position : raid.Position;
                double knots = fog ? seen.SpeedKnots : raid.SpeedKnots;
                double nm = GeoPoint.DistanceNm(at, state.Position(target));
                double? hours = knots > 0 ? nm / knots : (double?)null;
                list.Add(new Inbound
                {
                    Text = $"Raid inbound: {count} {type ?? "aircraft"} heading for {target.name}, " + (hours is double h ? Eta(h) : $"{nm:N0} nm off"),
                    Where = at, Hours = hours ?? double.MaxValue,
                });
            }
            foreach (Salvo salvo in state.Salvos.Where(s => s.SideId != player && s.Told && Core.Intel.SalvoView.Known(state, s)))
            {
                BaseDefinition target = state.Base(salvo.BaseId);
                if (target == null || state.OwnerOf(target.id) != player || !Career.CommandsBase(state, target.id))
                    continue;
                GeoPoint at = fog ? salvo.Sighting?.Position ?? salvo.Position : salvo.Position;
                double nm = GeoPoint.DistanceNm(at, state.Position(target));
                double hours = salvo.SpeedKnots > 0 ? nm / salvo.SpeedKnots : 0;
                list.Add(new Inbound { Text = $"Missiles inbound at {target.name}, {Eta(hours)}", Where = at, Hours = hours });
            }
            return list.OrderBy(i => i.Hours).ToList();
        }

        // "over it in 40 min", "over it in 2 h 10".
        public static string Eta(double hours)
        {
            int minutes = (int)Math.Max(1, Math.Round(hours * 60));
            return minutes < 60 ? $"over it in {minutes} min" : $"over it in {minutes / 60} h {minutes % 60:00}";
        }

        // ---- The FLASH line ----

        public sealed class Flash
        {
            public string Text;
            public GeoPoint? Where;
            // The other urgent alerts (said as "+n more").
            public int More;
            // Its message, to show where it happened (null: a raid or missiles, shown at Where).
            public SideMessage Message;
        }

        // The told alerts that go on the FLASH line, by urgency (lower first).
        private static int Urgency(FastForwardStop stop) => stop switch
        {
            FastForwardStop.BaseLost => 0,
            FastForwardStop.BaseAttacked => 1,
            FastForwardStop.LandingAshore => 2,
            FastForwardStop.LandingBeaten => 2,
            FastForwardStop.BaseThreatened => 3,
            _ => -1,
        };

        // ((Rework P7, package D) An enemy warning beside the base lines, behind raids and missiles inbound (proposed order);
        // by its saved flag, so it stays up across a reload for its FlashHours.)
        public const int WarningUrgency = 3;

        private static int Urgency(SideMessage message) => message.IntelWarning ? WarningUrgency : Urgency(message.Stop);

        // The one most urgent alert now: a raid or missiles inbound (the soonest), else the most urgent and newest of the alerts told in the last
        // FlashHours (a base lost, attacked or threatened, a landing ashore or beaten); null when nothing is urgent.
        public static Flash Of(CampaignState state, IUnitCatalog catalog, List<Inbound> inbound = null)
        {
            inbound = inbound ?? InboundNow(state, catalog);
            var told = (state?.Feed ?? new List<SideMessage>())
                .Where(m => m.Level != MessageLevel.Routine && Urgency(m) >= 0 && (state.Now - m.At).TotalHours <= FlashHours && m.At <= state.Now)
                .OrderBy(m => Urgency(m)).ThenByDescending(m => m.At).ToList();
            if (inbound.Count > 0)
                return new Flash { Text = inbound[0].Text, Where = inbound[0].Where, More = inbound.Count - 1 + told.Count };
            if (told.Count == 0)
                return null;
            // ((Rework P7, package D) A warning: "C3 · Signals intercept: enemy forces are massing ...", from its report.)
            string text = told[0].IntelWarning ? Intel.IntelWarnings.Flash(state, told[0]) : FirstSentence(told[0].Text);
            return new Flash { Text = text, Where = told[0].Where, More = told.Count - 1, Message = told[0] };
        }

        // A message's first sentence, without its full stop ("Raid inbound: ... 120 nm off").
        public static string FirstSentence(string text)
        {
            text = (text ?? "").Trim();
            int stop = text.IndexOf(". ", StringComparison.Ordinal);
            string first = stop > 0 ? text.Substring(0, stop) : text;
            return first.TrimEnd('.');
        }

        // ---- The status cards ----

        // The mean quality (0..100) of the player's side's sea lanes, null without any.
        public static double? SupplyQuality(CampaignState state, Lanes lanes)
        {
            List<SupplyLane> ours = lanes?.Network?.LanesOf(state.PlayerSideId).ToList();
            if (ours == null || ours.Count == 0)
                return null;
            return ours.Average(l => lanes.QualityOf(l).Quality);
        }

        private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework M1f-3) The v5 top bar, the interface scale and the command flags, pure: the war will's tug-of-war (shares, the talks'
// marks, the 24 h trends from the hourly history), the day-of-war clock, the shoulder boards, what comes at the player's command (raids and
// missiles told of, fog-safe) and the FLASH line's one urgent alert, the interface scale's percentage and factor, and each rank's flag in each
// navy's pattern (Sim/TopBarView, Sim/UiScaling, Sim/CommandFlags, Sim/CommandMarkers in Career).
internal static class TopBarTests
{
    private static CampaignSim Sim(bool newRules = true)
    {
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog, new StartOptions { NewRules = newRules }), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.NextAdmiraltyOrder = sim.State.NextOperation = sim.State.NextIntelWatch = DateTime.MaxValue;
        return sim;
    }

    // The rope: our share of both meters; the talks' marks where the middle would stand with a side at the threshold; the trend over the last
    // 24 h of the hourly history (from the start before then), whole numbers with their sign.
    public static void TheWarWillIsATugOfWar()
    {
        Assert.True(Math.Abs(TopBarView.Share(112, 180) - 112.0 / 292) < 1e-9 && TopBarView.Share(0, 0) == 0.5 && TopBarView.Share(-5, 10) == 0, "the shares");
        var (ours, theirs) = TopBarView.TalksMarks(112, 180, 25);
        Assert.True(Math.Abs(ours - 25.0 / 205) < 1e-9 && Math.Abs(theirs - 112.0 / 137) < 1e-9 && ours < TopBarView.Share(112, 180) && theirs > TopBarView.Share(112, 180),
                    $"the marks either side of the middle: {ours:0.000} {theirs:0.000}");
        Assert.True(TopBarView.TrendText(3.4) == "+3" && TopBarView.TrendText(-5.2) == "-5" && TopBarView.TrendText(0.3) == "0", "the trends' words");

        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        DateTime start = state.Now;
        WarWill.Update(state);
        for (int h = 1; h <= 10; h++)
        {
            state.Now = start.AddHours(h);
            WarWill.Update(state);
        }
        Assert.True(Math.Abs(TopBarView.Trend(state, "blue") - (WarWill.Of(state, "blue") - WarWill.StartOf(state, "blue"))) < 1e-9, "before a day: from the start");
        for (int h = 11; h <= 50; h++)
        {
            state.Now = start.AddHours(h);
            WarWill.Update(state);
            if (h == 40)
                WarWill.TestShift(state, "blue", -10);
        }
        List<double> blue = WarWillView.Hourly(state, "blue");
        double trend = TopBarView.Trend(state, "blue");
        Assert.True(Math.Abs(trend - (blue[blue.Count - 1] - blue[blue.Count - 1 - TopBarView.TrendHours])) < 1e-9 && trend < -10 && trend > -12,
                    $"the last day's change: {trend:0.00}");
        Assert.True(Math.Abs(TopBarView.Trend(state, "red") + 2 * (TopBarView.TrendHours - 1) / 24.0) < 0.2, $"the enemy's: weariness alone ({TopBarView.Trend(state, "red"):0.00})");
    }

    // (1.0.1, the war will's scale) A campaign begun on 400 (a 1.0 save: its starts kept, no top): the rope's
    // talks marks at its own 25, not the campaign's 62.5; a new one at the campaign's; the top bar reads the save's threshold, not the rules'.
    public static void TheTalksMarksAreTheSavesOwn()
    {
        CampaignState state = StateFactory.Create(CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")), new FixedCatalog(), new StartOptions { NewRules = true, PlayerSideId = "blue" });
        Assert.True(WarWill.TalksAt(state) == 25 && TopBarView.TalksMarks(state, 560, 900) == TopBarView.TalksMarks(560, 900, 25), "a new campaign: 62.5");
        state.WarWill.Top = 0;
        state.WarWill.Starts["blue"] = state.WarWill.Will["blue"] = 224;
        state.WarWill.Starts["red"] = state.WarWill.Will["red"] = 360;
        Assert.True(WarWill.Scale(state) == 400 && WarWill.TalksAt(state) == 25 && WarWill.PressureAt(state) == 100
                    && TopBarView.TalksMarks(state, 224, 360) == TopBarView.TalksMarks(224, 360, 25), "a 1.0 save: its 25");
        string model = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI", "TopBar", "TopBarViewModel.cs"));
        Assert.True(!model.Contains("Rules(state).talksAt") && model.Contains("TopBarView.TalksMarks(state, ours, theirs)"), "the top bar reads the save's");
    }

    // ((Rework M1g-3: the time was shown twice) One clock, the game's: the bar keeps only the war's day, "DAY 28".
    public static void TheDayOfWarClock()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        state.Now = state.Definition.start.AddDays(27).Date.AddHours(13).AddMinutes(5);
        Assert.True(TopBarView.DayTitle(state) == "DAY 28", TopBarView.DayTitle(state));
    }

    // A captain's four stripes, then one to five stars; the bar's height for the windows below it ((Rework M1g-3) the game's time block's, 58)
    // and the left strip's width.
    public static void TheShoulderBoards()
    {
        Assert.True(TopBarView.BoardStars(0) == 0 && TopBarView.BoardStars(1) == 1 && TopBarView.BoardStars(4) == 4 && TopBarView.BoardStars(9) == 5, "the stars by rank");
        Assert.True(Regex.Matches(TopBarView.BoardMarks(0), "Z").Count == 4, "four stripes");
        for (int rank = 1; rank <= 5; rank++)
            Assert.True(Regex.Matches(TopBarView.BoardMarks(rank), "Z").Count == rank, $"rank {rank}: {rank} stars");
        Assert.True(TopBarView.BarHeight == 58 && TopBarView.StripWidth == 56, "the flat strip's height, the left strip's width");
    }

    // ((Rework M1g-3: labels cut to "VAR WIL", "WARSA...") The bar at 1920 has everything unfolded and the longest rope; narrower (1600, 1280, and
    // 1920 at 150 %: 1280 units with the game's block at two thirds) it folds the plate's climb, then the cards, then FAST-FORWARD's word, and
    // the rope never goes under its least.
    public static void TheBarFitsItsWidth()
    {
        const double plate = 478, cards = 4 * 112 + 44, ff = 176;
        TopBarView.BarFit wide = TopBarView.Fit(1920, plate, cards, ff, 222);
        Assert.True(!wide.ProgressFolded && !wide.CardsCompact && !wide.FastForwardIconOnly && wide.TugWidth >= TopBarView.TugCompact, $"1920: unfolded, rope {wide.TugWidth}");
        TopBarView.BarFit mid = TopBarView.Fit(1600, plate, cards, ff, 222);
        Assert.True(mid.ProgressFolded && !mid.FastForwardIconOnly && mid.TugWidth >= TopBarView.TugCompact, $"1600: the climb folded, rope {mid.TugWidth}");
        TopBarView.BarFit narrow = TopBarView.Fit(1280, plate, cards, ff, 222);
        Assert.True(narrow.ProgressFolded && narrow.CardsCompact && narrow.TugWidth >= TopBarView.TugTight, $"1280: folded, rope {narrow.TugWidth}");
        TopBarView.BarFit scaled = TopBarView.Fit(1280, plate, cards, ff, 222 / 1.5);
        Assert.True(scaled.TugWidth >= TopBarView.TugTight && scaled.TugWidth <= TopBarView.TugFull, $"150 %: rope {scaled.TugWidth}");
        // Each fold frees its room in order: the plate's first.
        double before = 1920 - plate - cards - ff - 222 - TopBarView.WillPadding - TopBarView.BordersRoom;
        Assert.True(wide.TugWidth == Math.Min(TopBarView.TugFull, Math.Floor(before)), "the rope as long as the room");
        // ((M1g-3a) The parts as laid out, their 1 px edges too, never past the bar while the rope is above its least.)
        double Sum(TopBarView.BarFit f, double time) => plate - (f.ProgressFolded ? TopBarView.ProgressBlockRoom : 0) + f.TugWidth + TopBarView.WillPadding
            + cards - (f.CardsCompact ? TopBarView.CardsCompactRoom : 0) + ff - (f.FastForwardIconOnly ? TopBarView.FastForwardWordRoom : 0) + time + TopBarView.BordersRoom;
        foreach (double bar in new[] { 1920.0, 1600, 1440, 1366, 1280, 1100 })
            foreach (double time in new[] { 222, 222 / 1.25, 222 / 1.5 })
            {
                TopBarView.BarFit f = TopBarView.Fit(bar, plate, cards, ff, time);
                Assert.True(f.TugWidth <= TopBarView.TugTight || Sum(f, time) <= bar + 0.01, $"{bar} ({time:0}): the parts {Sum(f, time):0} within the bar");
            }
        // ((M1g-3a: the fold oscillated) The plate measured either way gives one core; a fit given its last self never flips; a fold made
        // comes undone only with UnfoldMargin more room.
        Assert.True(TopBarView.PlateCore(plate, false) == TopBarView.PlateCore(plate - TopBarView.ProgressBlockRoom, true), "one core, folded or not");
        for (double bar = 1100; bar <= 1920; bar += 1)
        {
            TopBarView.BarFit first = TopBarView.Fit(bar, plate, cards, ff, 222), again = TopBarView.Fit(bar, plate, cards, ff, 222, first);
            Assert.True(first.ProgressFolded == again.ProgressFolded && first.CardsCompact == again.CardsCompact && first.FastForwardIconOnly == again.FastForwardIconOnly
                        && first.TugWidth == again.TugWidth, $"{bar}: stable");
        }
        double edge = plate + cards + ff + 222 + TopBarView.WillPadding + TopBarView.BordersRoom + TopBarView.TugCompact;
        TopBarView.BarFit folded = TopBarView.Fit(edge - 1, plate, cards, ff, 222);
        Assert.True(folded.ProgressFolded && TopBarView.Fit(edge + 10, plate, cards, ff, 222, folded).ProgressFolded
                    && !TopBarView.Fit(edge + TopBarView.UnfoldMargin, plate, cards, ff, 222, folded).ProgressFolded, "unfolded only with the margin");
    }

    // ((Rework I1c) Five cards with the land war's FRONTS card: each narrows by its share, each its 1 px
    // edge; the parts as laid out never past the bar while the rope is above its least; the rope a card shorter than with four.
    public static void TheBarFitsFiveCards()
    {
        const double plate = 478, ff = 176, cards = 5 * 112 + 44;
        double Sum(TopBarView.BarFit f, double time) => plate - (f.ProgressFolded ? TopBarView.ProgressBlockRoom : 0) + f.TugWidth + TopBarView.WillPadding
            + cards - (f.CardsCompact ? TopBarView.CardsCompactRoom / 4 * 5 : 0) + ff - (f.FastForwardIconOnly ? TopBarView.FastForwardWordRoom : 0) + time + TopBarView.BordersRoom + 1;
        foreach (double bar in new[] { 1920.0, 1600, 1440, 1366, 1280, 1100 })
            foreach (double time in new[] { 222, 222 / 1.25, 222 / 1.5 })
            {
                TopBarView.BarFit f = TopBarView.Fit(bar, plate, cards, ff, time, null, 5);
                Assert.True(f.TugWidth <= TopBarView.TugTight || Sum(f, time) <= bar + 0.01, $"{bar} ({time:0}): five cards, the parts {Sum(f, time):0} within the bar");
                TopBarView.BarFit again = TopBarView.Fit(bar, plate, cards, ff, time, f, 5);
                Assert.True(again.CardsCompact == f.CardsCompact && again.TugWidth == f.TugWidth, $"{bar}: stable with five");
            }
        TopBarView.BarFit four = TopBarView.Fit(1920, plate, 4 * 112 + 44, ff, 222), five = TopBarView.Fit(1920, plate, cards, ff, 222, null, 5);
        double room = 1920 - plate - cards - ff - 222 - TopBarView.WillPadding - TopBarView.BordersRoom - 1;
        Assert.True(five.TugWidth <= four.TugWidth && five.TugWidth == Math.Max(TopBarView.TugTight, Math.Min(TopBarView.TugFull, Math.Floor(room))) || five.ProgressFolded,
                    $"1920: the rope {five.TugWidth} with five, {four.TugWidth} with four");
        Assert.True(TopBarView.Fit(1280, plate, cards, ff, 222, null, 5).CardsCompact, "1280: five cards compact");
    }

    // ((M1g-3a) The climb's head and its figure never meet: the next rank in full, its short form, or "next"; Soviet ranks and a
    // Theatre Commander's tier with a long figure too.
    public static void TheClimbHeadFitsBesideItsFigure()
    {
        foreach (var (forms, figure) in new[]
                 {
                     (new[] { "next: Commodore", "next: CDRE", "next" }, "41/60"),
                     (new[] { "next: Kontr-Admiral", "next: KADM", "next" }, "141/360"),
                     (new[] { "next: Vitse-Admiral", "next: VADM", "next" }, "1200/2400"),
                     (new[] { "next tier: Rear Admiral", "next tier", "next" }, "1,200/12,000"),
                     (new[] { "next: Rear Admiral (lower half)", "next: RDML", "next" }, "41/60"),
                     // (1.0.1: the new promotion curve's four-figure thresholds, with their separators: Promotions.Figure.)
                     (new[] { "next: Admiral", "next: ADM", "next" }, $"{Promotions.Figure(1049)}/{Promotions.Figure(2550)}"),
                     (new[] { "next: Fleet Admiral", "next: FADM", "next" }, $"{Promotions.Figure(4349)}/{Promotions.Figure(4350)}"),
                 })
        {
            string head = TopBarView.ClimbHead(forms, figure);
            Assert.True(forms.Contains(head) && TopBarView.TextWidth(head, 11) + TopBarView.NameGap + TopBarView.TextWidth(figure, 11) <= TopBarView.ProgressBlockWidth,
                        $"{head} | {figure}");
        }
        Assert.True(TopBarView.ClimbHead(new[] { "next: Commodore", "next: CDRE", "next" }, "41/60") == "next: Commodore", "the full name where it fits");
        Assert.True(TopBarView.ClimbHead(new[] { "next tier: Rear Admiral", "next tier", "next" }, "1,200/12,000") != "next tier: Rear Admiral", "shortened beside a long figure");
        Assert.True(TopBarView.Longest(new[] { "DESRON 12 · GIUK Gap sector · flag in USS Kidd", "DESRON 12 · GIUK Gap sector", "DESRON 12" }, 230, 11) == "DESRON 12 · GIUK Gap sector",
                    "the post line: the flag left out where it would not fit");
        // OFFER TERMS in the weariness' place keeps its room: the talks' words only beside it.
        Assert.True(TopBarView.Footer(TopBarView.TugFull, "talks at 25", new[] { "weariness -2 a day each" }, true) == ("talks at 25", "")
                    && TopBarView.Footer(TopBarView.TugTight, "talks at 25", new[] { "weariness -2 a day each" }, true).Talks == "", "Offer terms' room");
    }

    // The war will's names: whole names only, the longest that fits, never a cut word; at the bar's least the centre keeps "DAY n" and every
    // label fits beside the figures; the line under the rope drops the weariness' words before the talks'.
    public static void TheWarWillLabelsAreNeverCut()
    {
        Assert.True(TopBarView.SideNames("US / Japan / Australia and allies").SequenceEqual(new[] { "US · JAPAN · AUSTRALIA AND ALLIES", "US · JAPAN · AUSTRALIA", "US" }),
                    string.Join(" | ", TopBarView.SideNames("US / Japan / Australia and allies")));
        Assert.True(TopBarView.SideNames("Soviet Union / Warsaw Pact").SequenceEqual(new[] { "SOVIET UNION · WARSAW PACT", "SOVIET UNION" }), "the Warsaw Pact's");
        Assert.True(TopBarView.SideNames("NATO: US / UK / Norway and allies").Last() == "NATO" && TopBarView.SideNames("NATO and its allies").SequenceEqual(new[] { "NATO AND ITS ALLIES", "NATO" }),
                    "NATO's");
        foreach (string campaign in new[] { "east_asia_1985", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "pacific_1985_red_tide" })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(campaign));
            List<string> ours = TopBarView.SideNames(definition.sides[0].name), theirs = TopBarView.SideNames(definition.sides[1].name);
            foreach (double width in new[] { TopBarView.TugFull, 400, TopBarView.TugCompact, 240, TopBarView.TugTight })
            {
                double ourNumbers = TopBarView.NumbersWidth("112", "3"), theirNumbers = TopBarView.NumbersWidth("180", "12");
                var (o, mid, t) = TopBarView.Header(width, ours, theirs, new[] { "WAR WILL · DAY 128", "DAY 128" }, ourNumbers, theirNumbers);
                Assert.True((o == "" || ours.Contains(o)) && (t == "" || theirs.Contains(t)), $"{campaign} at {width}: whole names ({o} / {t})");
                // (The title centred: each side within its half, the gap kept.)
                double half = (width - TopBarView.TextWidth(mid, 11)) / 2 - TopBarView.LabelGap;
                double left = TopBarView.TextWidth(o, 11) + TopBarView.NameGap + ourNumbers, right = TopBarView.TextWidth(t, 11) + TopBarView.NameGap + theirNumbers;
                Assert.True(left <= half + 0.01 && right <= half + 0.01, $"{campaign} at {width}: the line fits ({left:0} / {right:0} > {half:0})");
                if (width == TopBarView.TugFull)
                    Assert.True(mid.StartsWith("WAR WILL") && o.Length > 0 && t.Length > 0, $"{campaign} at the full rope: the title and both names ({o} | {mid} | {t})");
                if (width == TopBarView.TugTight)
                    Assert.True(mid == "DAY 128", $"{campaign} at the least: the day kept ({mid})");
            }
        }
        var (talks, weary) = TopBarView.Footer(TopBarView.TugFull, "talks at 25", new[] { "weariness -2 a day each", "-2 a day each", "-2/day" });
        Assert.True(talks == "talks at 25" && weary == "weariness -2 a day each", "the full line at the full rope");
        var (talks2, weary2) = TopBarView.Footer(TopBarView.TugTight, "talks at 25", new[] { "weariness -2 a day each", "-2 a day each", "-2/day" });
        Assert.True(talks2 == "talks at 25" && weary2 != "weariness -2 a day each"
                    && 2 * TopBarView.TextWidth(talks2, 10.5) + TopBarView.TextWidth(weary2, 10.5) + 2 * TopBarView.LabelGap <= TopBarView.TugTight, $"the least rope: shorter ({weary2})");
        Assert.True(TopBarView.TextWidth("WARSAW PACT", 11) > TopBarView.TextWidth("WARSAW", 11) && TopBarView.TextWidth("MW", 10) > TopBarView.TextWidth("il", 10), "the estimate's widths");
    }

    // ((Rework M1g-3: the command flags were drawn over the groups' name labels; Rework Q4.5: no staff any more) A flag can't
    // meet its name: it stands before it, in the same label (MapLabelTests has the rest).
    public static void TheFlagsClearTheNames()
    {
        var label = MapLabelSet.Group(60, 14, 16, 9);
        Assert.True(label.W == 16 + MapLabelSet.FlagGap + 60 && label.H == 14, $"the flag before the name: {label.W} x {label.H}");
    }

    // An enemy raid at one of our bases, told of (RaidsWarned): on the sector card and the FLASH line; not told of, nothing; a base threatened
    // in the last hours on the line when no raid flies; an old one gone.
    public static void TheFlashLineAndTheRaidsInbound()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        BaseDefinition kadena = state.Base("kadena");
        Assert.True(state.OwnerOf(kadena.id) == "blue", "Kadena ours");
        Assert.True(TopBarView.Of(state, sim.Catalog) == null && TopBarView.InboundNow(state, sim.Catalog).Count == 0, "nothing urgent: folded");
        var raid = new Flight
        {
            Id = state.NextId(), Name = "Raid 1", SideId = "red", UnitIni = "wp_tu-22m2", SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
            Position = GeoPoint.Offset(state.Position(kadena), 90, 300), Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = kadena.id, Point = state.Position(kadena) },
        };
        state.Flights.Add(raid);
        Assert.True(TopBarView.InboundNow(state, sim.Catalog).Count == 0, "not told of: not shown (the fog)");
        state.RaidsWarned.Add(raid.Id);
        List<TopBarView.Inbound> inbound = TopBarView.InboundNow(state, sim.Catalog);
        Assert.True(inbound.Count == 1 && inbound[0].Text.StartsWith("Raid inbound: ") && inbound[0].Text.Contains($"heading for {kadena.name}")
                    && inbound[0].Text.EndsWith("over it in 40 min") && Math.Abs(inbound[0].Hours - 300.0 / 450) < 1e-6, inbound.FirstOrDefault()?.Text);
        TopBarView.Flash flash = TopBarView.Of(state, sim.Catalog);
        Assert.True(flash != null && flash.Text == inbound[0].Text && flash.More == 0 && flash.Message == null, flash?.Text);
        raid.Returning = true;
        Assert.True(TopBarView.Of(state, sim.Catalog) == null, "turned home: gone");
        state.Tell("blue", "Okinawa is threatened by the line. The front is 20 nm off.", MessageKind.Landing, MessageLevel.Notice).Stops(FastForwardStop.BaseThreatened);
        flash = TopBarView.Of(state, sim.Catalog);
        Assert.True(flash != null && flash.Text == "Okinawa is threatened by the line" && flash.Message != null, flash?.Text);
        state.Now = state.Now.AddHours(TopBarView.FlashHours + 1);
        Assert.True(TopBarView.Of(state, sim.Catalog) == null, "an old alert gone");
        Assert.True(TopBarView.Eta(2 + 10 / 60.0) == "over it in 2 h 10" && TopBarView.Eta(0) == "over it in 1 min", TopBarView.Eta(2 + 10 / 60.0));
    }

    // ((M1f-3: no fog leak) Under the fog the raid is what our side sees: none without a fresh contact; its count, place and speed the
    // contact's, its type only once identified; no time without a speed seen.)
    public static void TheRaidsInboundKeepTheFog()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        bool was = state.Definition.fogOfWar;
        try
        {
            state.Definition.fogOfWar = true;
            BaseDefinition kadena = state.Base("kadena");
            var raid = new Flight
            {
                Id = state.NextId(), Name = "Raid 1", SideId = "red", UnitIni = "wp_tu-22m2", SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
                Position = GeoPoint.Offset(state.Position(kadena), 90, 300), Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = kadena.id, Point = state.Position(kadena) },
            };
            for (int i = 0; i < 6; i++)
                raid.Airframes.Add(new Airframe());
            state.Flights.Add(raid);
            state.RaidsWarned.Add(raid.Id);
            Assert.True(TopBarView.InboundNow(state, sim.Catalog).Count == 0, "no contact: not shown");
            GeoPoint seenAt = GeoPoint.Offset(state.Position(kadena), 90, 200);
            var contact = new Contact { MoverId = raid.Id, Kind = ContactKind.Air, Position = seenAt, LastSeen = state.Now, Count = 4, Identified = false };
            state.IntelOf("blue").Contacts[raid.Id] = contact;
            List<TopBarView.Inbound> inbound = TopBarView.InboundNow(state, sim.Catalog);
            Assert.True(inbound.Count == 1 && inbound[0].Text.StartsWith("Raid inbound: 4 aircraft heading for") && inbound[0].Text.EndsWith("200 nm off")
                        && GeoPoint.DistanceNm(inbound[0].Where, seenAt) < 0.01, inbound.FirstOrDefault()?.Text);
            contact.SpeedKnots = 400;
            Assert.True(TopBarView.InboundNow(state, sim.Catalog)[0].Text.EndsWith("over it in 30 min"), TopBarView.InboundNow(state, sim.Catalog)[0].Text);
            state.Now = state.Now.AddDays(2);
            Assert.True(TopBarView.InboundNow(state, sim.Catalog).Count == 0, "the contact gone: dropped");
        }
        finally
        {
            state.Definition.fogOfWar = was;
        }
    }

    // 75-150 % in steps of 5; following the game's own scale until moved (factor 1, its percentage shown, held to the range); a chosen one
    // drawn at its share of the game's.
    public static void TheInterfaceScale()
    {
        Assert.True(UiScaling.Clamp(77) == 75 && UiScaling.Clamp(200) == 150 && UiScaling.Clamp(50) == 75 && UiScaling.Clamp(113) == 115 && UiScaling.Clamp(double.NaN) == 100, "the range and steps");
        Assert.True(UiScaling.Percent(0, 1.25) == 125 && UiScaling.Percent(0, 2) == 150 && UiScaling.Percent(0, 0) == 100 && UiScaling.Percent(90, 1.25) == 90, "the percentage shown");
        Assert.True(UiScaling.Factor(0, 1.5) == 1 && Math.Abs(UiScaling.Factor(120, 1.5) - 0.8) < 1e-9 && Math.Abs(UiScaling.Factor(150, 1) - 1.5) < 1e-9, "the factor on top of the game's");
        Assert.True(UiScaling.PortraitFactor(UiScaling.PortraitSize.Normal) == 1 && UiScaling.PortraitFactor(UiScaling.PortraitSize.Large) > 1.3
                    && UiScaling.LabelFactor(UiScaling.LabelSize.Small) < 1 && UiScaling.LabelFactor(UiScaling.LabelSize.Normal) == 1 && UiScaling.LabelFactor(UiScaling.LabelSize.Large) > 1,
                    "portraits and labels");
    }

    // Each rank's flag (a captain's pennant, the one-star's broad pennant, two to five stars), each navy's pattern (the rest NATO
    // blue), drawn edge first; the player's orange; the Royal Navy's balls by rank.
    public static void TheFlagsByRankAndNavy()
    {
        Assert.True(CommandFlags.OfRank(CommanderBook.Captain) == (CommandFlags.Kind.Pennant, 0) && CommandFlags.OfRank(null) == (CommandFlags.Kind.Pennant, 0)
                    && CommandFlags.OfRank(CommanderBook.Flag1) == (CommandFlags.Kind.BroadPennant, 1) && CommandFlags.OfRank(CommanderBook.RearAdmiral) == (CommandFlags.Kind.StarFlag, 2)
                    && CommandFlags.OfRank(CommanderBook.ViceAdmiral) == (CommandFlags.Kind.StarFlag, 3) && CommandFlags.OfRank(PlayerCommander.AdmiralKey) == (CommandFlags.Kind.StarFlag, 4)
                    && CommandFlags.OfRank(PlayerCommander.FleetAdmiralKey) == (CommandFlags.Kind.StarFlag, 5), "the flags by rank");
        Assert.True(Enumerable.Range(0, 6).Select(CommandFlags.OfRankIndex).Select(f => f.Stars).SequenceEqual(new[] { 0, 1, 2, 3, 4, 5 }), "the player's by his rank's index");
        Assert.True(CommandFlags.PatternOf("usn") == CommandFlags.Pattern.Us && CommandFlags.PatternOf("rn") == CommandFlags.Pattern.Rn && CommandFlags.PatternOf("ran") == CommandFlags.Pattern.Rn
                    && CommandFlags.PatternOf("soviet") == CommandFlags.Pattern.Soviet && CommandFlags.PatternOf("plan") == CommandFlags.Pattern.Plan
                    && CommandFlags.PatternOf("jmsdf") == CommandFlags.Pattern.Jmsdf && CommandFlags.PatternOf("bundesmarine") == CommandFlags.Pattern.Nato
                    && CommandFlags.PatternOf(null) == CommandFlags.Pattern.Nato, "the navies' patterns");
        foreach (CommandFlags.Pattern pattern in Enum.GetValues(typeof(CommandFlags.Pattern)))
            foreach (var (kind, stars) in new[] { (CommandFlags.Kind.Pennant, 0), (CommandFlags.Kind.BroadPennant, 1), (CommandFlags.Kind.StarFlag, 2), (CommandFlags.Kind.StarFlag, 5) })
            {
                List<CommandFlags.Layer> layers = CommandFlags.Draw(kind, stars, pattern);
                Assert.True(layers.Count >= 3 && layers[0].Fill == "#B3000000" && layers.All(l => Regex.IsMatch(l.Fill, "^#[0-9A-F]{8}$") && l.Data.StartsWith("M ")),
                            $"{pattern} {kind}: drawn, edge first");
            }
        Assert.True(Regex.Matches(CommandFlags.Draw(CommandFlags.Kind.StarFlag, 4, CommandFlags.Pattern.Us)[2].Data, "Z").Count == 4, "four stars");
        int Balls(int stars) => CommandFlags.Draw(CommandFlags.Kind.StarFlag, stars, CommandFlags.Pattern.Rn).Skip(3).Sum(l => Regex.Matches(l.Data, "Z").Count);
        Assert.True(Balls(2) == 2 && Balls(3) == 1 && Balls(4) == 0, $"the Royal Navy's balls: {Balls(2)} {Balls(3)} {Balls(4)}");
        List<CommandFlags.Layer> mine = CommandFlags.Draw(CommandFlags.Kind.Pennant, 0, CommandFlags.Pattern.Us, player: true);
        Assert.True(mine.Count == 2 && mine[1].Fill == "#FFF0A030", "the player's pennant orange");
        Assert.True(CommandFlags.Name(CommandFlags.Kind.Pennant, 0) == "commissioning pennant" && CommandFlags.Name(CommandFlags.Kind.StarFlag, 2) == "two-star flag", "the names");
    }

    // In Career the units of his command are ringed orange and the one with his flag flies his rank's in orange; outside his command no ring.
    public static void TheCommandIsRingedInCareer()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        CampaignState state = sim.State;
        state.Command.Sync(state);
        state.Mode = CampaignMode.Career;
        TaskForce desron = state.TaskForces.First(t => t.Name == "DESRON 15");
        string refused = Career.SetPlayerNode(state, state.Command.NodeOf(desron.Id));
        Assert.True(refused == null, refused);
        List<CommandMarkers.Marker> markers = CommandMarkers.Of(state);
        CommandMarkers.Marker own = markers.Single(m => m.Key == "tf:" + desron.Id);
        Assert.True(own.Flag && own.Player && own.Ringed && own.Kind == CommandFlags.Kind.Pennant, "his own: ringed, his pennant");
        Assert.True(markers.Where(m => m.Key != own.Key).All(m => !m.Player && !m.Ringed), "the rest: outside his command");
        // ((Rework M1g-3) The ships under his post, what the Career panel's Command line says and its refresh watches; a ship lost, one fewer.)
        CommandNode post = state.Command.PlayerNode;
        int ships = Career.PostShips(state, post);
        Assert.True(ships == desron.Ships.Count && Career.PostSummary(state, post).Contains($"{ships} ship"), $"{ships} ships: {Career.PostSummary(state, post)}");
        // (P9: a re-save once turned the middle dot into "Â·". The separator is " · " (U+00B7, written escaped here so this file's own
        // encoding cannot hide it), right after the post's name, and nothing else.)
        string summary = Career.PostSummary(state, post);
        Assert.True(summary.StartsWith(Career.PostName(state, post) + " · " + ships + " ship") && !summary.Contains("Â"), $"the separator: {summary}");
        desron.Ships.RemoveAt(desron.Ships.Count - 1);
        Assert.True(Career.PostShips(state, post) == ships - 1 && Career.PostShips(state, null) == 0, "one fewer; none without a post");
    }
}

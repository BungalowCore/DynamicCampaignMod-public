using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework C2, Windy-like) What the weather panel and the map's
    // weather overlay show, worked out from the weather model (WeatherModel) with nothing of the game in it, so it is tested here and drawn by
    // UI/Weather (the panel) and UI/Map/WeatherLayer (the map): the layers and their colour ramps (Windy's: wind blue → teal → green → yellow →
    // orange → red → purple, sea state blues → purples → pinks, clouds greys, rain blues → magenta, fog white), the effect zones C3's rules will
    // use (drawn from the samples' thresholds only: decks closed at sea state 8+ or in a typhoon, patrol craft in port at sea state 7+, fog
    // cutting air search ×0.6), the day timeline (now to +72 h, the model's true future), the hover readout, and the storm cards.

    // The overlay's main colour layer: one at a time, as on Windy.
    internal enum WeatherLayer
    {
        Wind,
        SeaState,
        Rain,
        Clouds,
        Fog,
        Storms,
    }

    // A colour (straight alpha; the image builder premultiplies it, as the game's textures are).
    internal readonly struct Rgba : IEquatable<Rgba>
    {
        public readonly byte R, G, B, A;

        public Rgba(byte r, byte g, byte b, byte a = 255)
        {
            R = r;
            G = g;
            B = b;
            A = a;
        }

        public static readonly Rgba None = new Rgba(0, 0, 0, 0);

        // Between two colours (t 0..1), alpha included: a ramp fading in from nothing keeps its hue (a transparent end takes the other's).
        public static Rgba Lerp(Rgba a, Rgba b, double t)
        {
            t = t < 0 ? 0 : t > 1 ? 1 : t;
            if (a.A == 0)
                a = new Rgba(b.R, b.G, b.B, 0);
            if (b.A == 0)
                b = new Rgba(a.R, a.G, a.B, 0);
            return new Rgba(Mix(a.R, b.R, t), Mix(a.G, b.G, t), Mix(a.B, b.B, t), Mix(a.A, b.A, t));
        }

        private static byte Mix(byte x, byte y, double t) => (byte)Math.Round(x + (y - x) * t);

        public Rgba Faded(double factor) => new Rgba(R, G, B, (byte)Math.Round(A * Math.Max(0, Math.Min(1, factor))));

        // "#AARRGGBB", as XAML reads a colour.
        public string Hex => $"#{A:X2}{R:X2}{G:X2}{B:X2}";

        public bool Equals(Rgba o) => R == o.R && G == o.G && B == o.B && A == o.A;
        public override bool Equals(object obj) => obj is Rgba o && Equals(o);
        public override int GetHashCode() => (R << 24) | (G << 16) | (B << 8) | A;
        public override string ToString() => Hex;
    }

    // A layer's colour scale: its ramp (stops by value; Stepped: blocks, a category each), the range its scale bar shows (Min..Max), the
    // ticks written under the bar, and how strongly it is laid over the map (Opacity, times each stop's own alpha).
    internal sealed class WeatherScale
    {
        public WeatherLayer Layer;
        // Name: the scale bar's; ShortName: its layer tile's ("Storm tracking" in bold did not fit a tile).
        public string Name, ShortName, Unit, Tip;
        public double Min, Max, Opacity;
        public (double Value, Rgba Colour)[] Stops;
        public bool Stepped;
        public (double Value, string Label)[] Ticks;

        // Where a value sits on the scale bar (0 left, 1 right).
        public double Offset(double v) => Math.Max(0, Math.Min(1, (v - Min) / (Max - Min)));

        // The colour of a value: between the stops (the ends held), or the nearest stop's block when Stepped.
        public Rgba At(double v)
        {
            if (double.IsNaN(v))
                return Rgba.None;
            if (Stepped)
            {
                Rgba nearest = Stops[0].Colour;
                double best = double.MaxValue;
                foreach (var (value, colour) in Stops)
                {
                    if (Math.Abs(value - v) < best)
                    {
                        best = Math.Abs(value - v);
                        nearest = colour;
                    }
                }
                return nearest;
            }
            if (v <= Stops[0].Value)
                return Stops[0].Colour;
            for (int i = 1; i < Stops.Length; i++)
                if (v <= Stops[i].Value)
                    return Rgba.Lerp(Stops[i - 1].Colour, Stops[i].Colour, (v - Stops[i - 1].Value) / (Stops[i].Value - Stops[i - 1].Value));
            return Stops[Stops.Length - 1].Colour;
        }

        // The scale bar's gradient (offsets 0..1 along the bar, opaque: the bar shows the hues, not the map's transparency; a block per
        // category when Stepped, its edges halfway between the categories).
        public List<(double Offset, Rgba Colour)> Gradient()
        {
            var list = new List<(double, Rgba)>();
            Rgba Solid(Rgba c) => new Rgba(c.R, c.G, c.B, (byte)Math.Max(c.A, (byte)110));
            if (Stepped)
            {
                var shown = Stops.Where(s => s.Value >= Min && s.Value <= Max).ToList();
                for (int i = 0; i < shown.Count; i++)
                {
                    double from = i == 0 ? Min : (shown[i - 1].Value + shown[i].Value) / 2, to = i == shown.Count - 1 ? Max : (shown[i].Value + shown[i + 1].Value) / 2;
                    list.Add((Offset(from), Solid(shown[i].Colour)));
                    list.Add((Offset(to), Solid(shown[i].Colour)));
                }
                return list;
            }
            list.Add((0, Solid(At(Min))));
            foreach (var (value, colour) in Stops)
                if (value > Min && value < Max)
                    list.Add((Offset(value), Solid(colour)));
            list.Add((1, Solid(At(Max))));
            return list;
        }
    }

    internal static class WeatherRamps
    {
        public static readonly IReadOnlyList<WeatherLayer> Layers = new[]
        {
            WeatherLayer.Wind, WeatherLayer.SeaState, WeatherLayer.Rain, WeatherLayer.Clouds, WeatherLayer.Fog, WeatherLayer.Storms,
        };

        // Windy's wind ramp (kn), with its turns at the thresholds that matter here: a gale (34, orange), sea state 8 (41, red: decks close),
        // a storm (48) and typhoon force (64, purple).
        private static readonly WeatherScale WindScale = new WeatherScale
        {
            Layer = WeatherLayer.Wind, Name = "Wind", ShortName = "Wind", Unit = "kn", Min = 0, Max = 80, Opacity = 0.55,
            Tip = "Wind speed (kn); with wind particles drifting the way it blows",
            Stops = new[]
            {
                (0.0, new Rgba(70, 90, 175)), (8.0, new Rgba(50, 130, 200)), (14.0, new Rgba(35, 165, 170)), (20.0, new Rgba(70, 180, 85)),
                (27.0, new Rgba(215, 205, 60)), (34.0, new Rgba(240, 145, 40)), (41.0, new Rgba(225, 60, 45)), (48.0, new Rgba(185, 35, 95)),
                (64.0, new Rgba(130, 40, 165)), (90.0, new Rgba(70, 25, 100)),
            },
            Ticks = new[] { (0.0, "0"), (10.0, "10"), (20.0, "20"), (34.0, "34"), (48.0, "48"), (64.0, "64"), (80.0, "80 kn") },
        };

        // Sea state on a continuous scale (SeaStateValue: sea state n spans n - 0.5 .. n + 0.5 over its winds), blues → purples → pinks.
        private static readonly WeatherScale SeaScale = new WeatherScale
        {
            Layer = WeatherLayer.SeaState, Name = "Sea state", ShortName = "Sea state", Unit = "", Min = 0.5, Max = 9.5, Opacity = 0.6,
            Tip = "Sea state (Douglas) from the wind; 7+ keeps patrol craft in port, 8+ closes carrier decks",
            Stops = new[]
            {
                (1.0, new Rgba(25, 55, 115)), (3.0, new Rgba(35, 95, 170)), (4.0, new Rgba(55, 130, 200)), (5.0, new Rgba(90, 115, 205)),
                (6.0, new Rgba(125, 85, 195)), (7.0, new Rgba(170, 70, 175)), (8.0, new Rgba(220, 75, 150)), (9.0, new Rgba(250, 145, 195)),
            },
            Ticks = Enumerable.Range(1, 9).Select(n => ((double)n, n.ToString(CultureInfo.InvariantCulture))).ToArray(),
        };

        // Rain and thunder: a category each (dry draws nothing), blues → magenta, snow pale.
        private static readonly WeatherScale RainScale = new WeatherScale
        {
            Layer = WeatherLayer.Rain, Name = "Rain and thunder", ShortName = "Rain", Unit = "", Min = 0.5, Max = 4.5, Opacity = 0.85, Stepped = true,
            Tip = "Rain, heavy rain, thunderstorms and snow; heavy rain cuts radar ranges (C3)",
            Stops = new[]
            {
                (0.0, Rgba.None), (1.0, new Rgba(80, 150, 235, 170)), (2.0, new Rgba(35, 75, 225, 205)), (3.0, new Rgba(205, 45, 205, 220)),
                (4.0, new Rgba(225, 240, 255, 190)),
            },
            Ticks = new[] { (1.0, "Rain"), (2.0, "Heavy"), (3.0, "Thunder"), (4.0, "Snow") },
        };

        // Cloud cover (0 clear .. 1 overcast), greys whitening and thickening.
        private static readonly WeatherScale CloudScale = new WeatherScale
        {
            Layer = WeatherLayer.Clouds, Name = "Clouds", ShortName = "Clouds", Unit = "", Min = 0, Max = 1, Opacity = 0.85,
            Tip = "Cloud cover, from clear to overcast",
            Stops = new[]
            {
                (0.1, Rgba.None), (0.3, new Rgba(105, 108, 115, 70)), (0.55, new Rgba(155, 158, 165, 140)), (0.8, new Rgba(200, 202, 208, 185)),
                (1.0, new Rgba(238, 240, 244, 215)),
            },
            Ticks = new[] { (0.06, "Clear"), (0.3, "Scattered"), (0.62, "Broken"), (0.93, "Overcast") },
        };

        // Fog: white where there is fog, faint where it is likely (its chance there and then: light winds, no rain).
        private static readonly WeatherScale FogScale = new WeatherScale
        {
            Layer = WeatherLayer.Fog, Name = "Fog", ShortName = "Fog", Unit = "", Min = 0, Max = 1, Opacity = 0.9,
            Tip = "Fog (air search against ships ×0.6, C3); faint where fog is likely",
            Stops = new[] { (0.15, Rgba.None), (0.6, new Rgba(205, 212, 222, 80)), (0.85, new Rgba(235, 238, 244, 175)), (1.0, new Rgba(248, 249, 252, 215)) },
            Ticks = new[] { (0.35, "Fog likely"), (1.0, "Fog") },
        };

        // Storm tracking: only the gale-force winds and stronger (the rest of the map left clear for the tracks), the storm categories' colours.
        private static readonly WeatherScale StormScale = new WeatherScale
        {
            Layer = WeatherLayer.Storms, Name = "Storm tracking", ShortName = "Storms", Unit = "kn", Min = 30, Max = 140, Opacity = 0.6,
            Tip = "Tracked storms: gale-force winds and stronger; click a storm card for its track and forecast",
            Stops = new[]
            {
                (29.0, Rgba.None), (34.0, new Rgba(240, 145, 40, 200)), (48.0, new Rgba(225, 60, 45)), (64.0, new Rgba(185, 35, 120)),
                (96.0, new Rgba(130, 40, 175)), (130.0, new Rgba(70, 25, 110)),
            },
            Ticks = new[] { (34.0, "Gale"), (48.0, "Storm"), (64.0, "Typhoon"), (96.0, "Cat 3"), (130.0, "Super") },
        };

        public static WeatherScale Of(WeatherLayer layer) => layer switch
        {
            WeatherLayer.Wind => WindScale,
            WeatherLayer.SeaState => SeaScale,
            WeatherLayer.Rain => RainScale,
            WeatherLayer.Clouds => CloudScale,
            WeatherLayer.Fog => FogScale,
            _ => StormScale,
        };

        // Sea state on a continuous scale: within sea state n's winds (Weather.SeaState) from n - 0.5 to n + 0.5, so the colour runs smoothly
        // and rounds back to the sea state (above 48 kn: 8.5, to 9.5 at 64 kn and held).
        private static readonly double[] SeaStateKnots = { 0, 4, 11, 17, 22, 28, 34, 41, 48, 64 };

        public static double SeaStateValue(double knots)
        {
            if (knots <= 0)
                return 0.5;
            for (int i = 1; i < SeaStateKnots.Length; i++)
                if (knots < SeaStateKnots[i])
                    return i - 0.5 + (knots - SeaStateKnots[i - 1]) / (SeaStateKnots[i] - SeaStateKnots[i - 1]);
            return 9.5;
        }

        // A sample's value on a layer's scale.
        public static double ValueOf(WeatherLayer layer, in WeatherSample s)
        {
            switch (layer)
            {
                case WeatherLayer.Wind:
                case WeatherLayer.Storms:
                    return s.WindKnots;
                case WeatherLayer.SeaState:
                    return SeaStateValue(s.WindKnots);
                case WeatherLayer.Rain:
                    return s.Snow ? 4 : s.Thunderstorm ? 3 : s.HeavyRain && s.Rain ? 2 : s.Rain ? 1 : 0;
                case WeatherLayer.Clouds:
                    // (Rain, thunder and fog raise the sky's cover to broken or overcast, CloudIndex: shown as that at least.)
                    return Math.Max(s.Cloud, (s.CloudIndex + 0.5) / 8);
                default:
                    return s.Fog ? 1 : Math.Min(0.7, s.FogChance);
            }
        }

        public static Rgba ColourOf(WeatherLayer layer, in WeatherSample s) => Of(layer).At(ValueOf(layer, s));
    }

    // (Rework C2: effect zones (decks closed SS8+ or typhoon; patrol craft stay in port SS7+) ... fog: air search ×0.6) Where the
    // weather's effects apply, as the overlay draws them. C3 owns the rules (what each closes or slows); these are only the thresholds the
    // map shows, from the samples, kept here so the overlay and C3 read one place.
    internal static class WeatherZones
    {
        public const int DecksClosedSeaState = 8, PatrolInPortSeaState = 7;
        public const double FogAirSearch = 0.6;

        public static bool DecksClosed(in WeatherSample s) => s.Typhoon || s.SeaState >= DecksClosedSeaState;
        public static bool PatrolInPort(in WeatherSample s) => s.SeaState >= PatrolInPortSeaState;
        public static bool FogCutsSearch(in WeatherSample s) => s.Fog;

        // The zones' legend (the panel) and the map's colours: decks closed red, patrol craft in port amber, fog white.
        public static readonly Rgba DecksColour = new Rgba(240, 70, 60), PatrolColour = new Rgba(245, 170, 50), FogColour = new Rgba(235, 240, 250);

        public static readonly IReadOnlyList<(string Text, Rgba Colour, string Tip)> Legend = new[]
        {
            ("Decks closed: sea state 8+ or a typhoon", DecksColour, "Carriers can neither launch nor recover there (C3's rules)"),
            ("Patrol craft stay in port: sea state 7+", PatrolColour, "Patrol and fast attack craft don't sail there (C3's rules)"),
            ("Fog: air search ×0.6", FogColour, "Aircraft searching for ships see them at 0.6 of the range (C3's rules)"),
        };

        // "Decks closed (typhoon) · patrol craft stay in port · fog: air search ×0.6", or null when none applies.
        public static string Effects(in WeatherSample s)
        {
            var parts = new List<string>();
            if (DecksClosed(s))
                parts.Add(s.Typhoon ? "decks closed (typhoon)" : $"decks closed (sea state {s.SeaState})");
            if (PatrolInPort(s))
                parts.Add("patrol craft stay in port");
            if (FogCutsSearch(s))
                parts.Add($"fog: air search ×{FogAirSearch.ToString("0.0", CultureInfo.InvariantCulture)}");
            if (parts.Count == 0)
                return null;
            string text = string.Join(" · ", parts);
            return char.ToUpperInvariant(text[0]) + text.Substring(1);
        }
    }

    // (Rework C2: hover anywhere on the sea: a readout like '33.2°N 129.7°E · 998 hPa / Broken cloud, rain / Wind NE 22 kn · sea
    // state 5 / Decks closed' and the climate name) The readout under the cursor.
    internal static class WeatherReadout
    {
        private static readonly CultureInfo En = CultureInfo.InvariantCulture;

        // "33.2°N 129.7°E" (the game's longitudes, -180..180: 158.0°W for Pearl Harbor).
        public static string Position(GeoPoint p)
        {
            double lon = GeoPoint.Lon180(p.Lon);
            return $"{Math.Abs(p.Lat).ToString("0.0", En)}°{(p.Lat >= 0 ? "N" : "S")} {Math.Abs(lon).ToString("0.0", En)}°{(lon >= 0 ? "E" : "W")}";
        }

        // "Broken cloud, rain", "Overcast, thunderstorms", "Clear", "Overcast, fog".
        public static string Sky(in WeatherSample s)
        {
            string sky = s.CloudIndex == 0 ? "Clear" : s.CloudIndex <= 3 ? "Scattered cloud" : s.CloudIndex <= 6 ? "Broken cloud" : "Overcast";
            string wet = s.Thunderstorm ? "thunderstorms" : s.Snow ? "snow" : s.Rain ? (s.HeavyRain ? "heavy rain" : "rain") : s.Fog ? "fog" : null;
            return wet == null ? sky : $"{sky}, {wet}";
        }

        // "Wind NE 22 kn · sea state 5".
        public static string Wind(in WeatherSample s) =>
            $"Wind {WeatherSample.PointOf(s.WindFromDeg)} {Math.Round(s.WindKnots).ToString("0", En)} kn · sea state {s.SeaState}";

        // "Wind NE 22 kn" (over land: no sea state).
        public static string LandWind(in WeatherSample s) =>
            $"Wind {WeatherSample.PointOf(s.WindFromDeg)} {Math.Round(s.WindKnots).ToString("0", En)} kn";

        // The lines: position and pressure, the sky, the wind and sea, the storm it is in (if any), the effects (if any), the climate there.
        // ((F2) Over `land`: "land" after the position, the wind without the sea state, none of the effects (all at sea: decks,
        // patrol craft, the air search for ships).)
        public static IReadOnlyList<string> Lines(in WeatherSample s, string climate, bool land = false)
        {
            var lines = new List<string>
            {
                $"{Position(s.Point)}{(land ? " · land" : "")} · {Math.Round(s.PressureHpa).ToString("0", En)} hPa",
                Sky(s),
                land ? LandWind(s) : Wind(s),
            };
            if (s.StormLabel != null)
                lines.Add($"{s.StormLabel}, its centre {Math.Round(s.StormDistanceNm / 5) * 5:0} nm away");
            string effects = land ? null : WeatherZones.Effects(s);
            if (effects != null)
                lines.Add(effects);
            if (!string.IsNullOrEmpty(climate))
                lines.Add(climate);
            return lines;
        }

        public static string Text(in WeatherSample s, string climate) => string.Join("\n", Lines(s, climate));
    }

    // (Rework C2: a day timeline with play (animates forward) ... from now to +72 h max (the forecast is the model's true future);
    // when the timeline is not at 'now', say so clearly ('Forecast +36 h') and a click on 'Now' returns. The map's units are not moved by the
    // timeline) The moment the overlay shows: now (the game's hour: the grid is kept per moment, so the overlay changes once a game hour) or
    // a forecast up to WeatherModel.ForecastHours ahead of it, in steps of StepHours. The offset is kept as the clock runs (a forecast +36 h
    // stays 36 h ahead of now). Play steps it forward every PlaySeconds of real time and stops at the end.
    internal sealed class WeatherTimeline
    {
        public const int StepHours = 3, MaxHours = WeatherModel.ForecastHours;
        public const double PlaySeconds = 0.35;

        private double _played;

        public int OffsetHours { get; private set; }
        public bool Playing { get; private set; }
        public bool AtNow => OffsetHours == 0;

        // The game's hour (the overlay changes once a game hour: the model's grid is kept per moment).
        public static DateTime HourOf(DateTime now) => new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Kind);

        public DateTime Shown(DateTime now) => HourOf(now).AddHours(OffsetHours);

        // To an offset (hours ahead of now): held to 0..MaxHours. True if it changed.
        public bool Set(int hours)
        {
            int clamped = Math.Max(0, Math.Min(MaxHours, hours));
            if (clamped == OffsetHours)
                return false;
            OffsetHours = clamped;
            return true;
        }

        public void Now()
        {
            Playing = false;
            Set(0);
        }

        // Play from here (from now again when at the end); a second press pauses.
        public void TogglePlay()
        {
            if (Playing)
            {
                Playing = false;
                return;
            }
            if (OffsetHours >= MaxHours)
                Set(0);
            Playing = true;
            _played = 0;
        }

        // A frame's real seconds while playing: a step every PlaySeconds, stopping at the end. True if the offset changed.
        public bool Advance(double realSeconds)
        {
            if (!Playing)
                return false;
            _played += Math.Max(0, realSeconds);
            bool changed = false;
            while (_played >= PlaySeconds && Playing)
            {
                _played -= PlaySeconds;
                changed |= Set(OffsetHours + StepHours);
                if (OffsetHours >= MaxHours)
                    Playing = false;
            }
            return changed;
        }

        // "Now · 4 Jun 13:00Z", or "Forecast +36 h · 6 Jun 01:00Z".
        public string Label(DateTime now) =>
            AtNow ? $"Now · {TimeText.At(HourOf(now))}" : $"Forecast +{OffsetHours} h · {TimeText.At(Shown(now))}";

        // The timeline's cells: one per StepHours from now to +MaxHours (25 with 3 h steps), each with its offset and its moment.
        public static IReadOnlyList<(int Hours, DateTime Utc)> Cells(DateTime now)
        {
            var cells = new List<(int, DateTime)>();
            for (int h = 0; h <= MaxHours; h += StepHours)
                cells.Add((h, HourOf(now).AddHours(h)));
            return cells;
        }
    }

    // (Rework C2: a strip of storm cards (category badge, name, wind kn, pressure hPa); clicking one draws its track: past positions
    // solid, forecast dashed to +72 h with labelled points every 24 h (time, wind, category) and a forecast cone) A storm as its card shows it.
    internal sealed class StormCard
    {
        private static readonly CultureInfo En = CultureInfo.InvariantCulture;

        public string Id, Badge, Title, Category, Figures, Moving;
        public Rgba Colour;
        public GeoPoint Position;
        public bool Tropical;

        public static StormCard Of(StormReport r)
        {
            StormPoint now = r.Now;
            int paren = now.Category.IndexOf(" (", StringComparison.Ordinal);
            string head = paren > 0 ? now.Category.Substring(0, paren) : now.Category;
            return new StormCard
            {
                Id = r.Id,
                Badge = BadgeOf(now.Category),
                Title = r.Name ?? head,
                Category = r.Name != null ? now.Category : $"{now.Category} · {WeatherReadout.Position(now.Point)}",
                Figures = $"{now.WindKn.ToString("0", En)} kn · {now.PressureHpa.ToString("0", En)} hPa",
                Moving = MovingOf(r),
                Colour = ColourOf(now.WindKn, r.Kind == StormKind.Tropical),
                Position = now.Point,
                Tropical = r.Kind == StormKind.Tropical,
            };
        }

        // The card's badge from the category's words: "TD", "TS", "TY3", "STY", "HU2", "TC4" (a southern cyclone), "PT" (post-tropical); a
        // gale low "L", "G", "S", "HF" (hurricane-force).
        public static string BadgeOf(string category)
        {
            string c = category ?? "";
            string n = c.Contains("(category ") ? c.Substring(c.IndexOf("(category ", StringComparison.Ordinal) + 10, 1) : "";
            if (c.StartsWith("Tropical depression"))
                return "TD";
            if (c.StartsWith("Tropical storm"))
                return "TS";
            if (c.StartsWith("Super typhoon"))
                return "STY";
            if (c.StartsWith("Typhoon"))
                return "TY" + n;
            if (c.StartsWith("Hurricane-force"))
                return "HF";
            if (c.StartsWith("Hurricane"))
                return "HU" + n;
            if (c.StartsWith("Cyclone"))
                return "TC" + n;
            if (c.StartsWith("Post-tropical"))
                return "PT";
            if (c.StartsWith("Gale"))
                return "G";
            if (c.StartsWith("Storm"))
                return "S";
            return "L";
        }

        // The badge's colour by the storm's wind, the usual category colours (depression blue, storm teal, then yellow to purple); a gale
        // low a slate blue whatever its strength until hurricane force.
        public static Rgba ColourOf(double windKn, bool tropical)
        {
            if (!tropical)
                return windKn >= 64 ? new Rgba(200, 60, 120) : windKn >= 48 ? new Rgba(150, 110, 190) : new Rgba(110, 135, 175);
            return windKn < 34 ? new Rgba(80, 140, 220) : windKn < 64 ? new Rgba(40, 175, 165) : windKn < 83 ? new Rgba(225, 200, 60)
                : windKn < 96 ? new Rgba(240, 145, 40) : windKn < 113 ? new Rgba(225, 60, 45) : windKn < 137 ? new Rgba(200, 50, 150) : new Rgba(140, 60, 200);
        }

        // "moving NW 12 kn" from its last 6 hours, or "nearly stationary"; null on its first hours.
        public static string MovingOf(StormReport r)
        {
            if (r.Past.Count == 0)
                return null;
            StormPoint last = r.Past[r.Past.Count - 1];
            double hours = (r.Now.Utc - last.Utc).TotalHours;
            if (hours <= 0.01)
                return null;
            double kn = GeoPoint.DistanceNm(last.Point, r.Now.Point) / hours;
            if (kn < 3)
                return "nearly stationary";
            return $"moving {Compass16(GeoPoint.BearingDeg(last.Point, r.Now.Point))} {Math.Round(kn).ToString("0", En)} kn";
        }

        private static readonly string[] Points16 = { "N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW" };

        public static string Compass16(double bearing) => Points16[(int)Math.Round(((bearing % 360) + 360) % 360 / 22.5) % 16];

        // A forecast point's label on the map: "+24 h · 5 Jun 12:00Z · 85 kn TY1".
        public static string PointLabel(StormPoint p, DateTime now) =>
            $"+{Math.Round((p.Utc - now).TotalHours).ToString("0", En)} h · {TimeText.At(p.Utc)} · {p.WindKn.ToString("0", En)} kn {BadgeOf(p.Category)}";

        // The forecast cone's outline: the union of circles along the track from now through the forecast points (each point's radius, now
        // ConeStartNm, the radius growing linearly between them, a circle every half of the smallest radius). (C2:
        // sides offset square to the track folded back on themselves where a typhoon recurves sharply.) Worked out on a small flat grid
        // round the track (nm east and north of its first point), the field being how far inside the nearest circle a point is, traced at
        // 0 (Contours.Trace) and the longest ring kept. An outline of GeoPoints, closed (the first point not repeated).
        public static List<GeoPoint> ConeOutline(IReadOnlyList<(GeoPoint Centre, double RadiusNm)> track, int cells = 140)
        {
            var outline = new List<GeoPoint>();
            if (track.Count == 0)
                return outline;
            GeoPoint origin = track[0].Centre;
            // (Azimuthal equidistant round the first point, nm: a recurving storm spans 10 degrees of latitude and more, where a flat
            // lat/lon grid would stretch the circles by the change of the latitude's cosine.)
            (double X, double Y) Flat(GeoPoint p)
            {
                double d = GeoPoint.DistanceNm(origin, p), b = GeoPoint.BearingDeg(origin, p) * Math.PI / 180;
                return (d * Math.Sin(b), d * Math.Cos(b));
            }
            GeoPoint Back(double x, double y) => GeoPoint.Offset(origin, Math.Atan2(x, y) * 180 / Math.PI, Math.Sqrt(x * x + y * y));
            // The circles along the track.
            var circles = new List<(double X, double Y, double R)>();
            double smallest = Math.Max(5, track.Min(t => t.RadiusNm));
            for (int i = 0; i < track.Count; i++)
            {
                var (ax, ay) = Flat(track[i].Centre);
                double ar = Math.Max(1, track[i].RadiusNm);
                circles.Add((ax, ay, ar));
                if (i + 1 == track.Count)
                    break;
                var (bx, by) = Flat(track[i + 1].Centre);
                double br = Math.Max(1, track[i + 1].RadiusNm), leg = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
                int steps = (int)Math.Ceiling(leg / (smallest / 2));
                for (int k = 1; k < steps; k++)
                {
                    double t = (double)k / steps;
                    circles.Add((ax + (bx - ax) * t, ay + (by - ay) * t, ar + (br - ar) * t));
                }
            }
            double x0 = circles.Min(c => c.X - c.R), x1 = circles.Max(c => c.X + c.R), y0 = circles.Min(c => c.Y - c.R), y1 = circles.Max(c => c.Y + c.R);
            double step = Math.Max(x1 - x0, y1 - y0) / (cells - 4);
            x0 -= 2 * step;
            y0 -= 2 * step;
            int cols = (int)Math.Ceiling((x1 - x0) / step) + 3, rows = (int)Math.Ceiling((y1 - y0) / step) + 3;
            // (Each circle sets only the cells of its own square and two cells round it; the rest stay far outside.)
            var field = new double[rows * cols];
            for (int i = 0; i < field.Length; i++)
                field[i] = -1e9;
            foreach (var (cx, cy, cr) in circles)
            {
                int r0 = Math.Max(0, (int)((cy - cr - y0) / step) - 2), r1 = Math.Min(rows - 1, (int)((cy + cr - y0) / step) + 2);
                int c0 = Math.Max(0, (int)((cx - cr - x0) / step) - 2), c1 = Math.Min(cols - 1, (int)((cx + cr - x0) / step) + 2);
                for (int r = r0; r <= r1; r++)
                {
                    double dy = y0 + r * step - cy;
                    for (int c = c0; c <= c1; c++)
                    {
                        double dx = x0 + c * step - cx, inside = cr - Math.Sqrt(dx * dx + dy * dy);
                        if (inside > field[r * cols + c])
                            field[r * cols + c] = inside;
                    }
                }
            }
            Contours.Line ring = Contours.Trace(field, rows, cols, 0).OrderByDescending(l => l.Points.Count).FirstOrDefault();
            if (ring == null)
                return outline;
            foreach (var (row, col) in ring.Points)
                outline.Add(Back(x0 + col * step, y0 + row * step));
            return outline;
        }

        // The cone of a storm: now (radius ConeStartNm) and its forecast points (their ConeNm).
        public static List<GeoPoint> ConeOf(StormReport r)
        {
            var track = new List<(GeoPoint, double)> { (r.Now.Point, WeatherModel.ConeStartNm) };
            track.AddRange(r.Forecast.Select(f => (f.Point, f.ConeNm)));
            return ConeOutline(track);
        }
    }
}

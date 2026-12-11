using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Noesis;
using DynamicCampaignMod.UI.Kit;
using SeaPower;
using SeapowerUI.ViewModels;
using MapEllipse = MapControl.MapEllipse;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // While a contact waits for the player: the contact ring (enemy colour) and the reach rings round the
    // contact (friendly colour): task forces, and fainter, aircraft. In open sea 100, 200 and 300 nm; closer
    // to land the contact and task force rings shrink (ContactRanges). Each ring is labelled at its top, in its
    // colour, with what it means and its radius ("Ships can join · 200 nm").
    // ((1.0.4 contact rings) A ringed contact (Engagement.Ringed: one opened at a ring, or a
    // landing) has racetracks instead: "Contact · 80 nm" at its contact distance (the hostile colour), "Ships can join · 160 nm" and "Aircraft can
    // join · 250 nm" (the two friendly colours), each every point at its distance from the stretch between the contact's two ends (Battles.JoinArea:
    // his group, the enemy where the screen shows it; Map/ContactOutline), labelled once at its northernmost point; and a dashed light line between
    // the two ends with their distance beside its middle ("80 nm", Engagement.ApartNm). Drawn when they opened it too. Made once, as the contact
    // is first shown (its clock is held): the game's lines in their own group (GlobeLines.Contact), nothing worked out again on a frame. A
    // contact that is not ringed (a SEAL insertion, the surprise submarine, a stand-off raid, an older save's) keeps the circles as before.
    internal sealed class EngagementLayer
    {
        private Grid _root;
        private Canvas _lines;
        private MapPanel _layer;
        private MapEllipse _contact, _surfaceReach, _airReach;
        private Border _contactLabel, _surfaceLabel, _airLabel, _apartLabel;
        private BakedLine _contactTrack, _surfaceTrack, _airTrack, _apartLine;
        // The contact the racetracks were made for (made again only for another).
        private Engagement _tracked;
        // ((1.0.4: not even one small array per frame) Show's lists, made once at Attach: nothing allocated a frame.)
        private MapEllipse[] _rings;
        private BakedLine[] _tracks;
        private Border[] _ringLabels;

        public void Attach()
        {
            _root = new Grid { IsHitTestVisible = false };
            _lines = new Canvas { IsHitTestVisible = false };
            _layer = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            Color friendly = GameMapColors.Friendly.A > 0 ? GameMapColors.Friendly : Color.FromArgb(255, 0, 0, 255);
            Color hostile = GameMapColors.Hostile.A > 0 ? GameMapColors.Hostile : Color.FromArgb(255, 255, 0, 0);
            Color air = Color.FromArgb(110, friendly.R, friendly.G, friendly.B), surface = Color.FromArgb(200, friendly.R, friendly.G, friendly.B), contact = Color.FromArgb(220, hostile.R, hostile.G, hostile.B);
            _airReach = Ring(air, null);
            _surfaceReach = Ring(surface, null);
            _contact = Ring(contact, null);
            foreach (MapEllipse ring in new[] { _airReach, _surfaceReach, _contact })
                _layer.Children.Add(MapBinding.Bind(ring));
            _airLabel = Label(Color.FromArgb(200, friendly.R, friendly.G, friendly.B));
            _surfaceLabel = Label(Color.FromArgb(255, friendly.R, friendly.G, friendly.B));
            _contactLabel = Label(Color.FromArgb(255, hostile.R, hostile.G, hostile.B));
            // ((1.0.4) The distance between the two ends: the line's light grey, not lightened.)
            _apartLabel = Label(ApartColour, lighten: false);
            // (Centred on the line's middle, then shifted to its side: MakeTracks.)
            _apartLabel.VerticalAlignment = VerticalAlignment.Center;
            _apartLabel.Margin = new Thickness(0);
            foreach (Border label in new[] { _airLabel, _surfaceLabel, _contactLabel, _apartLabel })
                _layer.Children.Add(label);
            _airTrack = Track(air, null);
            _surfaceTrack = Track(surface, null);
            _contactTrack = Track(contact, null);
            _apartLine = Track(ApartColour, "6,4");
            _rings = new[] { _airReach, _surfaceReach, _contact };
            _tracks = new[] { _airTrack, _surfaceTrack, _contactTrack, _apartLine };
            _ringLabels = new[] { _airLabel, _surfaceLabel, _contactLabel };
            foreach (BakedLine line in _tracks)
                _lines.Children.Add(line);
            _root.Children.Add(_lines);
            _root.Children.Add(_layer);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            GlobeLines.LetGo(_lines);
            _root = null;
            _lines = null;
            _layer = null;
            _tracked = null;
        }

        // ((1.0.4) The dashed line between a ringed contact's two ends and its distance: a light grey close to the map's own #EBEBEB, at 90 %.)
        private static readonly Color ApartColour = Color.FromArgb(230, 235, 235, 235);

        // Every frame (CampaignUI.ShowContact): the pending contact, or none.
        public void Show(Engagement engagement, CampaignSim sim)
        {
            if (_layer == null)
                return;
            bool ringed = engagement != null && engagement.Ringed && sim != null;
            Visibility circles = engagement != null && !ringed ? Visibility.Visible : Visibility.Collapsed;
            foreach (MapEllipse ring in _rings)
            {
                if (ring.ParentMap == null && _layer.ParentMap != null)
                    ring.ParentMap = _layer.ParentMap;
                ring.Visibility = circles;
            }
            Visibility tracks = ringed ? Visibility.Visible : Visibility.Collapsed;
            foreach (BakedLine line in _tracks)
            {
                if (line.ParentMap == null && _layer.ParentMap != null)
                    line.ParentMap = _layer.ParentMap;
                line.Visibility = tracks;
            }
            foreach (Border label in _ringLabels)
                label.Visibility = engagement != null ? Visibility.Visible : Visibility.Collapsed;
            _apartLabel.Visibility = tracks;
            if (engagement == null)
            {
                _tracked = null;
                return;
            }
            if (ringed)
            {
                if (!ReferenceEquals(engagement, _tracked))
                {
                    _tracked = engagement;
                    MakeTracks(engagement, sim);
                }
                return;
            }
            _tracked = null;
            // ((Rework P5) The surprise submarine's contact: 50 nm for both (Battles.JoinRanges), measured from the struck group. So
            // one ring there, "Ships and aircraft can join · 50 nm", centred on the struck group (Battles.JoinCentre); the aircraft ring hidden.)
            var (surfaceJoin, airJoin) = Core.Sim.Battles.JoinRanges(engagement);
            GeoPoint joinCentre = Core.Sim.Battles.JoinCentre(engagement);
            if (Core.Sim.Battles.HiddenSub(engagement))
            {
                _airReach.Visibility = Visibility.Collapsed;
                _airLabel.Visibility = Visibility.Collapsed;
                Place(_surfaceReach, _surfaceLabel, "Ships and aircraft can join", joinCentre, surfaceJoin);
            }
            else
            {
                Place(_airReach, _airLabel, "Aircraft can join", joinCentre, airJoin);
                Place(_surfaceReach, _surfaceLabel, "Ships can join", joinCentre, surfaceJoin);
            }
            Place(_contact, _contactLabel, "Contact", engagement.Point, engagement.Ranges.ContactNm);
        }

        // ((1.0.4) A ringed contact's three racetracks round its two ends, their labels at their northern tops, the dashed line between the ends
        // and its distance beside its middle. Once a contact.)
        private void MakeTracks(Engagement engagement, CampaignSim sim)
        {
            var (his, theirs, shipsNm, aircraftNm) = sim.Battles.JoinArea(engagement);
            Outline(_airTrack, _airLabel, "Aircraft can join", his, theirs, aircraftNm);
            Outline(_surfaceTrack, _surfaceLabel, "Ships can join", his, theirs, shipsNm);
            Outline(_contactTrack, _contactLabel, "Contact", his, theirs, engagement.RingNm);
            // (Short of each end's symbol; the distance beside the middle, on the line's upper side.)
            var (from, to) = ContactOutline.ApartLine(his, theirs);
            _apartLine.Locations = new[] { GameGeo.PositionAlong(his, from), GameGeo.PositionAlong(his, to) };
            ((TextBlock)_apartLabel.Child).Text = ContactOutline.Apart(engagement.ApartNm);
            var (x, y) = ContactOutline.ApartLabelShift(his, theirs);
            _apartLabel.RenderTransform = new TranslateTransform { X = (float)x, Y = (float)y };
            MapPanel.SetLocation(_apartLabel, GameGeo.Location(GeoPoint.Midpoint(his, theirs)));
        }

        private static void Outline(BakedLine line, Border label, string what, GeoPoint his, GeoPoint theirs, double nm)
        {
            List<GeoPoint> points = ContactOutline.Racetrack(his, theirs, nm);
            line.Locations = points.Select(p => GameGeo.PositionAlong(his, p)).ToArray();
            ((TextBlock)label.Child).Text = ContactOutline.Label(what, nm);
            MapPanel.SetLocation(label, GameGeo.Location(ContactOutline.Top(points)));
        }

        // A ring and its label, at the ring's northern point, just above the line.
        private static void Place(MapEllipse ring, Border label, string what, GeoPoint centre, double radiusNm)
        {
            Place(ring, centre, radiusNm);
            ((TextBlock)label.Child).Text = $"{what} · {radiusNm:0} nm";
            MapPanel.SetLocation(label, GameGeo.Location(new GeoPoint(centre.Lat + radiusNm / 60, centre.Lon)));
        }

        private static Color Lighten(Color c, float share) => Color.FromArgb(c.A, (byte)(c.R + (255 - c.R) * share), (byte)(c.G + (255 - c.G) * share), (byte)(c.B + (255 - c.B) * share));

        // A ring's label, in its colour lightened (readable on the dark label), on a dark box, above the point it is placed at. ((1.0.4) Also the
        // contact ring layer's, ContactRingLayer.)
        internal static Border Label(Color colour, bool lighten = true) => new Border
        {
            // The side colour lightened, readable on the dark label.
            Child = MapLabels.Sized(new TextBlock { Foreground = new SolidColorBrush(lighten ? Lighten(colour, 0.45f) : colour) }, 12),
            Background = new SolidColorBrush(Color.FromArgb(170, 20, 20, 20)),
            Padding = new Thickness(4, 0, 4, 1),
            Margin = new Thickness(0, 0, 0, 3),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        // A circle: both semi-axes radii of arc on the globe (GlobeMap.EastAxis; see WaypointLayer).
        private static void Place(MapEllipse ring, GeoPoint centre, double radiusNm)
        {
            double lat = centre.Lat;
            ring.Center = GameGeo.Position(centre);
            ring.SemiMajorAxis = (float)(radiusNm / 60);
            ring.SemiMinorAxis = GlobeMap.EastAxis(radiusNm, lat);
        }

        private static MapEllipse Ring(Color stroke, Color? fill) => new MapEllipse
        {
            Stroke = new SolidColorBrush(stroke),
            Fill = fill.HasValue ? new SolidColorBrush(fill.Value) : null,
            StrokeThickness = 1.5f,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        // ((1.0.4) A racetrack, or the dashed line between the ends: the game's line (GlobeLines.Contact), 1.5 thick as the rings.)
        private static BakedLine Track(Color stroke, string dashes) => MapBinding.Bind(new BakedLine
        {
            Stroke = new SolidColorBrush(stroke),
            StrokeThickness = dashes == null ? 1.5f : 1.3f,
            StrokeDashArray = dashes,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            GlobeGroup = GlobeLines.Contact,
        });
    }
}

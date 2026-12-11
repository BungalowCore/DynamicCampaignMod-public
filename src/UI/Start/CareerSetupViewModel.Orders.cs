using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Command;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using DelegateCommand = SeaPower.DelegateCommand;

namespace DynamicCampaignMod.UI.Start
{
    // ((Rework M1g-1) The Career setup screen's orders on the game's menu page: the navy flags as
    // compact nation tiles, the nation's starts as the game's campaign-list rows (its difficulty stars, the name, the situation line and the
    // fleet) grouped by kind under the game's tree chevrons, with the post's command, budget, superior and branch fit under them; the chart
    // from the game's heightmap with every start's pin, his side's bases and the enemy as hatched areas only (no marks, no names, the
    // kind only), and under it the briefing card in the campaign's own briefing-window style. The starts carry no situation text in
    // campaign.json: the lines, the paragraph and the intel are derived from the campaign's own starting forces and sectors (Core/Sim/CareerBrief).
    public sealed partial class CareerSetupViewModel
    {
        public List<FoldGroup<PickRow>> StartGroups { get; private set; } = new List<FoldGroup<PickRow>>();
        private readonly List<PickRow> _startRows = new List<PickRow>();
        public ObservableCollection<StartPin> Pins { get; } = new ObservableCollection<StartPin>();
        public ObservableCollection<EnemyArea> EnemyAreas { get; } = new ObservableCollection<EnemyArea>();
        public ObservableCollection<ChartBase> ChartBases { get; } = new ObservableCollection<ChartBase>();
        public ObservableCollection<FactCell> Intel { get; } = new ObservableCollection<FactCell>();
        private string _chartNote = "";
        public string ChartNote { get => _chartNote; private set { if (Set(ref _chartNote, value)) OnChanged(nameof(ChartNoteVisibility)); } }
        public Visibility ChartNoteVisibility => string.IsNullOrEmpty(_chartNote) ? Visibility.Collapsed : Visibility.Visible;
        private TextureSource _mapImage;
        public TextureSource MapImage { get => _mapImage; private set => Set(ref _mapImage, value); }
        public double MapWidth => StartMap.ChartWidth;
        public double MapHeight => StartMap.ChartHeight;
        private string _mapNote = "";
        public string MapNote { get => _mapNote; private set { if (Set(ref _mapNote, value)) OnChanged(nameof(MapNoteVisibility)); } }
        public Visibility MapNoteVisibility => string.IsNullOrEmpty(_mapNote) ? Visibility.Collapsed : Visibility.Visible;
        public string StartsLine { get; private set; } = "";
        private CareerStartDefinition _startDef;
        private StartMap.Frame _frame;
        private readonly Dictionary<string, CareerBrief.Brief> _briefs = new Dictionary<string, CareerBrief.Brief>();

        // The briefing card and the rail's orders.
        public string StartName => _startDef?.name ?? "";
        public string BriefText => _startDef == null ? "" : BriefOf(_startDef).Text;
        public string StartKind => KindName(_startDef?.kind);
        public List<Brush> StartStars => PickRow.StarBrushes(_startDef == null ? 0 : CareerRecord.Stars(_startDef.difficulty), false);
        public string StartDifficulty => _startDef?.difficulty?.ToString().ToLowerInvariant() ?? "";
        public string OrdersLine => _startDef == null ? "step 02" : $"{_startDef.name} · {StartKind.ToLowerInvariant()}";
        public string OrdersSituation => _startDef == null ? "" : BriefOf(_startDef).Situation;
        public Visibility OrdersChosenVisibility => _startDef != null ? Visibility.Visible : Visibility.Collapsed;
        public Brush OrdersInk => _startDef != null ? SetupInk.Text : SetupInk.Dim;

        // ((The starts panel's foot) The post: its command, the budget, who it reports to, whether the branch fits it.
        public string CommandLine { get; private set; } = "";
        public string BudgetLineText { get; private set; } = "";
        public string ReportsTo { get; private set; } = "";
        public string BranchFitText { get; private set; } = "";
        public Brush BranchFitInk { get; private set; } = SetupInk.Muted;

        // (The pins' shapes, in a 16 x 16 box.)
        private const string Circle = "M 2,8 A 6,6 0 1 1 14,8 A 6,6 0 1 1 2,8 Z", Triangle = "M 8,1.5 L 14.8,14 L 1.2,14 Z", Square = "M 2.5,2.5 L 13.5,2.5 L 13.5,13.5 L 2.5,13.5 Z";
        private const double PinBox = 24;
        // (His side's bases on the chart: the nearest few, named.)
        private const int ChartBasesMost = 8;

        private string KindName(CareerStartKind? kind) => kind switch
        {
            CareerStartKind.Sub => CareerStarts.SubsMost(_campaign) == 1 ? "Submarine" : "Submarines",
            CareerStartKind.Air => "Air base",
            CareerStartKind.Tf => "Task force",
            _ => "",
        };

        // ((M1d) The sector map read once; none when the campaign has none baked.)
        private SectorMap _sectors;
        private bool _sectorsRead;

        private Func<double, double, string> SectorAt
        {
            get
            {
                if (!_sectorsRead)
                {
                    _sectorsRead = true;
                    try
                    {
                        _sectors = SectorMap.For(_campaign);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogWarning($"Career setup: the sectors can't be read: {e.Message}");
                    }
                }
                SectorMap map = _sectors;
                return map == null ? (Func<double, double, string>)null : (lat, lon) => map.SectorAt(lat, lon);
            }
        }

        // A start's briefing (CareerBrief), made once.
        private CareerBrief.Brief BriefOf(CareerStartDefinition start)
        {
            string key = $"{start.id}|{_nation}";
            if (!_briefs.TryGetValue(key, out CareerBrief.Brief brief))
            {
                try
                {
                    brief = CareerBrief.Of(_campaign, Catalog, start, _nation, SectorAt);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Career setup: the briefing of {start.id} can't be made: {e.Message}");
                    brief = new CareerBrief.Brief();
                }
                _briefs[key] = brief;
            }
            return brief;
        }

        // The nation's starts as rows grouped by kind (a task force, a submarine, an air base) and pins on the chart; the first chosen.
        private void ShowStarts()
        {
            List<CareerStartDefinition> starts = CareerStarts.For(_campaign, _nation);
            var points = starts.Select(s => (Start: s, At: StartMap.PointOf(_campaign, s))).Where(x => x.At != null).ToList();
            _frame = StartMap.ChartFrame(points.Select(x => x.At.Value), _campaign.bounds);
            StartMap.Frame frame = _frame;
            // (The heightmap read the first time (a moment): said, then drawn on the next frame.)
            if (_heightsReady())
                DrawMap(frame);
            else
            {
                MapNote = "Drawing the chart...";
                string nation = _nation;
                _later(() =>
                {
                    if (_nation == nation)
                        DrawMap(frame);
                });
            }
            _startRows.Clear();
            var groups = new List<FoldGroup<PickRow>>();
            foreach (var kind in starts.GroupBy(s => s.kind).OrderBy(g => g.Key == CareerStartKind.Tf ? 0 : g.Key == CareerStartKind.Sub ? 1 : 2))
            {
                var rows = new List<PickRow>();
                foreach (CareerStartDefinition start in kind)
                {
                    CareerStartDefinition s = start;
                    CareerBrief.Brief brief = BriefOf(s);
                    string fleet = brief.Fleet ?? brief.Sector;
                    rows.Add(new PickRow
                    {
                        Id = s.id, Name = s.name, Sub = string.IsNullOrEmpty(fleet) ? brief.Situation : $"{brief.Situation} · {fleet}", StarCount = CareerRecord.Stars(s.difficulty),
                        Tip = $"{s.name}: {s.difficulty?.ToString().ToLowerInvariant()}. {brief.Text}", Command = new DelegateCommand(_ => ChooseStart(s.id)),
                    });
                }
                _startRows.AddRange(rows);
                groups.Add(new FoldGroup<PickRow> { Name = KindName(kind.Key), Count = $"{rows.Count}", Items = rows });
            }
            StartGroups = groups;
            OnChanged(nameof(StartGroups));
            Pins.Clear();
            foreach (var (start, at) in points)
            {
                CareerStartDefinition s = start;
                (double x, double y) = StartMap.Place(frame, at.Value.Lat, at.Value.Lon, StartMap.ChartWidth, StartMap.ChartHeight);
                Pins.Add(new StartPin
                {
                    Id = s.id, Left = x - PinBox / 2, Top = y - PinBox / 2, Name = s.name,
                    Shape = CommanderCardViewModel.Parsed(s.kind == CareerStartKind.Sub ? Triangle : s.kind == CareerStartKind.Air ? Square : Circle),
                    Tip = $"{s.name} · {KindName(s.kind).ToLowerInvariant()} · {s.difficulty?.ToString().ToLowerInvariant()}",
                    Command = new DelegateCommand(_ => ChooseStart(s.id)),
                });
            }
            int count = starts.Count;
            StartsLine = $"{count} {(count == 1 ? "post" : "posts")} open to the {Navy?.name ?? StartScreenViewModel.NationName(_nation)}";
            OnChanged(nameof(StartsLine));
            ChooseStart(starts.FirstOrDefault()?.id);
        }

        // ((The brief of M1d: "the campaign map's own rendering if a small embedded view is feasible; otherwise draw the coastline from the mod's
        // land data") The game's menu has no map scene to embed: the heightmap's land and sea (Core/Sim/StartMap) painted into a texture, in the
        // chart's colours: the sea the game's dark navy, the land a dark green, its coast lighter.
        private void DrawMap(StartMap.Frame frame)
        {
            try
            {
                Heightmap heights = _heights();
                int w = StartMap.ChartWidth, h = StartMap.ChartHeight;
                byte[] mask = StartMap.Mask(frame, heights.At, w, h);
                var pixels = new UnityEngine.Color32[mask.Length];
                var sea = new UnityEngine.Color32(16, 32, 45, 255);
                var land = new UnityEngine.Color32(44, 58, 51, 255);
                var coast = new UnityEngine.Color32(86, 105, 92, 255);
                // (Past the campaign's bounds: no heightmap, a plain dark slate rather than land that isn't there.)
                var beyond = new UnityEngine.Color32(10, 20, 28, 255);
                // (A texture's first row is its bottom one.)
                for (int x = 0; x < w; x++)
                {
                    bool outside = StartMap.BeyondTheatre(frame, _campaign.bounds, x, w);
                    for (int y = 0; y < h; y++)
                    {
                        byte kind = mask[y * w + x];
                        pixels[(h - 1 - y) * w + x] = outside ? beyond : kind == StartMap.Land ? land : kind == StartMap.Coast ? coast : sea;
                    }
                }
                // (One texture for every setup screen, painted again (none left behind however the screen is left); made
                // anew only when the chart's size changed (Rework M1g-1).)
                if (MapTexture == null || MapTexture.width != w || MapTexture.height != h)
                {
                    if (MapTexture != null)
                        UnityEngine.Object.Destroy(MapTexture);
                    MapTexture = new UnityEngine.Texture2D(w, h, UnityEngine.TextureFormat.RGBA32, false) { wrapMode = UnityEngine.TextureWrapMode.Clamp };
                    MapSource = new TextureSource(MapTexture);
                }
                MapTexture.SetPixels32(pixels);
                MapTexture.Apply(false, false);
                MapImage = null;
                MapImage = MapSource;
                MapNote = "";
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Career setup: the starts' chart can't be drawn: {e}");
                MapNote = "The chart can't be drawn: the pins are still where the starts are.";
            }
        }

        private static UnityEngine.Texture2D MapTexture;
        private static TextureSource MapSource;

        // The screen left: its image let go (the texture stays, for the next setup screen).
        internal void FreeMap() => MapImage = null;

        private void ChooseStart(string id)
        {
            CareerStartDefinition before = _startDef;
            _startDef = id == null ? null : _campaign.careerStarts?.Start(id);
            foreach (StartPin pin in Pins)
                pin.Selected = pin.Id == id;
            foreach (PickRow row in _startRows)
                row.Selected = row.Id == id;
            // (Another kind: a new pick. The same kind keeps what may still be picked.)
            if (before?.kind != _startDef?.kind)
            {
                Weapons.Clear();
                _squadrons.Clear();
            }
            ShowBrief();
            PostLines();
            BranchFit();
            foreach (string p in new[] { nameof(StartName), nameof(BriefText), nameof(StartKind), nameof(StartStars), nameof(StartDifficulty), nameof(OrdersLine),
                                         nameof(OrdersSituation), nameof(OrdersChosenVisibility), nameof(OrdersInk) })
                OnChanged(p);
            FillCatalogue();
            SuggestForceName(before?.kind != _startDef?.kind);
        }

        // (The post's command, budget and superior: the name his group will sail under (or the field), what the start takes, the
        // budget in his navy's classes, the fleet or sector it serves under.)
        private void PostLines()
        {
            int budget = Budget, subs = CareerStarts.SubsMost(_campaign);
            CareerBrief.Brief brief = _startDef == null ? null : BriefOf(_startDef);
            CommandLine = _startDef?.kind switch
            {
                CareerStartKind.Air => $"{_campaign.Base(_startDef.@base ?? "")?.name ?? _startDef.name} · squadrons of {CareerStarts.SquadronSize} aircraft",
                CareerStartKind.Sub => subs == 1 ? "one submarine" : $"1 to {subs} submarines",
                CareerStartKind.Tf => $"a task force within {budget} pts",
                _ => "",
            };
            // (A submarine start: no budget; the player chooses without points.)
            BudgetLineText = $"{(FreeStart ? "none" : $"{budget} pts")} · {Navy?.name ?? StartScreenViewModel.NationName(_nation)} classes";
            ReportsTo = brief?.Fleet ?? (brief?.Sector != null ? $"{brief.Sector} sector" : "the theatre's command");
            foreach (string p in new[] { nameof(CommandLine), nameof(BudgetLineText), nameof(ReportsTo) })
                OnChanged(p);
        }

        // ((Branch fit) Whether his branch's crew step serves this start's forces: surface warfare and ASW a task force, an aviator an
        // air base, a submariner a submarine start.
        private void BranchFit()
        {
            PlayerCommander.Background b = PlayerCommander.BackgroundOf(_background);
            bool fits = _startDef != null && b != null && (_startDef.kind switch
            {
                CareerStartKind.Air => b.Id == "aviator",
                CareerStartKind.Sub => b.Id == "submariner",
                _ => b.Id == "surface" || b.Id == "asw",
            });
            BranchFitText = b == null ? "" : fits ? $"{b.Branch}: +1 crew step" : $"{b.Branch}: {b.SuitsShort.ToLowerInvariant()}";
            BranchFitInk = fits ? SetupInk.Green : SetupInk.Muted;
            OnChanged(nameof(BranchFitText));
            OnChanged(nameof(BranchFitInk));
        }

        // ((The briefing's intel; a cell the campaign can't fill honestly left out) ((The fog rule: areas only)
        // The enemy at sea near the chosen start as rough hatched areas on the chart (CareerBrief.Areas: moved off the groups, sized by a seeded
        // roll, no names, no lines), labelled by kind only: the surface groups' first, then the one zone of the submarines; an area off the
        // chart said in the card. His side's nearest bases named.
        private void ShowBrief()
        {
            Intel.Clear();
            EnemyAreas.Clear();
            ChartBases.Clear();
            ChartNote = "";
            if (_startDef == null)
                return;
            CareerBrief.Brief brief = BriefOf(_startDef);
            foreach ((string label, string value) in new[] { ("Enemy at sea", brief.EnemyCell), ("Air threat", brief.AirCell), ("Friendly cover", brief.CoverCell), ("Sector", brief.SectorCell) })
                if (!string.IsNullOrEmpty(value))
                    Intel.Add(new FactCell { Label = label, Value = value });
            if (_frame == null)
                return;
            // (Pixels a nautical mile: the chart's height over its latitudes.)
            double perNm = StartMap.ChartHeight / ((_frame.LatMax - _frame.LatMin) * 60);
            int beyond = 0;
            for (int i = 0; i < brief.Areas.Count; i++)
            {
                CareerBrief.Area area = brief.Areas[i];
                (double x, double y) = StartMap.Place(_frame, area.Lat, area.Lon, StartMap.ChartWidth, StartMap.ChartHeight);
                if (x < 0 || x > StartMap.ChartWidth || y < 0 || y > StartMap.ChartHeight)
                {
                    beyond++;
                    continue;
                }
                double size = Math.Max(24, 2 * area.RadiusNm * perNm);
                EnemyAreas.Add(new EnemyArea { Left = x - size / 2, Top = y - size / 2, Size = size, Kind = i < brief.SurfaceGroups ? "surface group" : "submarines" });
            }
            if (beyond > 0)
                ChartNote = EnemyAreas.Count == 0 ? "The reports lie beyond the chart." : "More reported beyond the chart.";
            (double Lat, double Lon)? at = StartMap.PointOf(_campaign, _startDef);
            if (at == null)
                return;
            string side = SideId;
            foreach (BaseDefinition b in _campaign.bases.Where(b => b.side == side)
                         .OrderBy(b => GeoPoint.DistanceNm(new GeoPoint(b.lat, b.lon), new GeoPoint(at.Value.Lat, at.Value.Lon))))
            {
                (double x, double y) = StartMap.Place(_frame, b.lat, b.lon, StartMap.ChartWidth, StartMap.ChartHeight);
                if (x < 10 || x > StartMap.ChartWidth - 10 || y < 10 || y > StartMap.ChartHeight - 10)
                    continue;
                ChartBases.Add(new ChartBase { Left = x - 6, Top = y - 6, Name = b.name });
                if (ChartBases.Count >= ChartBasesMost)
                    break;
            }
        }
    }
}

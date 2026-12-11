using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Viewer;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Report
{
    // ((Rework Q3.1) The docked papers' pictures from the game: its paper (Kit/PaperArt, freed with the other pictures when the windows all go),
    // a navy's emblem (ui/campaign/navy_emblems through the game's own loader, which keeps it: Kit/GamePictures; looked up once a navy), the
    // order's chart painted into the papers' own texture (Kit/ChartTexture: never the ADMIRALTY window's), and the map's symbol of a loss's kind
    // as the battle report draws it (the sides' posture and colour as the game gives them).)
    internal sealed class PaperPictures : IPaperPictures
    {
        public static readonly PaperPictures Game = new PaperPictures();

        private static readonly ChartTexture ChartPicture = new ChartTexture("Paper");
        private readonly Dictionary<string, ImageSource> _emblems = new Dictionary<string, ImageSource>();

        private PaperPictures() { }

        public ImageSource Paper() => PaperArt.Picture();

        public ImageSource Emblem(string navyId)
        {
            if (navyId == null)
                return null;
            if (!_emblems.TryGetValue(navyId, out ImageSource emblem))
                _emblems[navyId] = emblem = GamePictures.Load(CareerRecord.EmblemPath(navyId));
            return emblem;
        }

        public ImageSource Chart(byte[] mask, int width, int height) => ChartPicture.Paint(mask, width, height);

        public object KindIcon(char kind, bool ours)
        {
            MapVisualPosture posture = ours ? MapVisualPosture.Allied : MapVisualPosture.Enemy;
            Brush colour = null;
            try
            {
                (posture, colour) = CampaignMain.GetVisualPostureAndColour(ours ? MissionEditorViewModel.Side.Blue : MissionEditorViewModel.Side.Red);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Paper: the sides' symbol colours not read ({e.Message}).");
            }
            return new PlotIcon
            {
                VisualType = kind == 'A' ? MapVisualType.Air : kind == 'U' ? MapVisualType.Submarine : kind == 'L' ? MapVisualType.Installation : MapVisualType.Surface,
                VisualPosture = posture, UnitColorBrush = colour ?? new SolidColorBrush(ours ? GameTheme.Ours : GameTheme.Theirs),
            };
        }
    }
}

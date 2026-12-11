using System;
using System.Threading.Tasks;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.UI.Saves;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework Q4.3: a cheap thumbnail) One campaign's theatre as a picture (Core/Sim/SaveChart), for the start screen's Theatre
    // Commander card and the save list: the heightmap's window read and the chart worked out on another thread (the campaign's grid taken when it
    // is read already), painted on the game's thread the first time a screen asks after that. One 800 x 450 texture for the whole mod,
    // painted again for another campaign (Kit/ChartTexture); nothing while it is being made, and nothing, logged, if it fails.
    internal sealed class TheatreChart : ITheatreChart
    {
        private static TheatreChart _current;
        private static readonly ChartTexture Texture = new ChartTexture("The theatre's chart");

        private readonly string _id;
        private readonly Task<byte[]> _mask;
        private ImageSource _picture;
        private bool _done;

        private TheatreChart(CampaignDefinition definition)
        {
            _id = definition.Id;
            GeoBounds bounds = definition.bounds;
            // (A campaign coming soon may have no theatre yet: no picture.)
            if (bounds == null)
            {
                _done = true;
                return;
            }
            Heightmap heights = CampaignSession.HeightsReady(definition) ? CampaignSession.HeightsFor(definition) : null;
            string file = GameFiles.HeightmapPath();
            _mask = Task.Run(() => SaveChart.Mask(bounds, (heights ?? Heightmap.Load(bounds, file)).At));
        }

        public static TheatreChart For(CampaignDefinition definition) =>
            _current != null && _current._id == definition.Id ? _current : _current = new TheatreChart(definition);

        public ImageSource Picture
        {
            get
            {
                if (!_done && _mask.IsCompleted)
                {
                    _done = true;
                    if (_mask.IsCompletedSuccessfully)
                        _picture = Texture.Paint(_mask.Result, SaveChart.Width, SaveChart.Height);
                    else
                        Plugin.Log.LogWarning($"The theatre's chart can't be drawn: {_mask.Exception?.GetBaseException().Message}");
                }
                return _picture;
            }
        }
    }
}

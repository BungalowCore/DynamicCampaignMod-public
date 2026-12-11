using System;

namespace DynamicCampaignMod.Core.Geo
{
    // ((Globe map, package 3: the fades' rule in Core, tested) The zoom the globe's fading layers fade by
    // (UI/Map/GlobeLines.FadePpd; they fade in a few steps, adjusting just
    // after each zoom ends): the first zoom read at once; after that a new zoom only once it has stood still `settleSeconds`, rounded to
    // `step` zoom levels (0: as it is). Read every frame by the callers: a compare, nothing more, while the zoom moves or stands.
    public sealed class ZoomSettle
    {
        private readonly float _step, _settleSeconds;
        private float _seen = float.NaN, _since, _settled = float.NaN;

        public ZoomSettle(float step, float settleSeconds)
        {
            _step = step;
            _settleSeconds = settleSeconds;
        }

        // The settled, stepped zoom; `changed` when this read moved it.
        public float Read(float zoom, float now, out bool changed)
        {
            changed = false;
            if (zoom != _seen)
                (_seen, _since) = (zoom, now);
            if (float.IsNaN(_settled) || now - _since >= _settleSeconds)
            {
                float stepped = _step > 0 ? (float)Math.Round(zoom / _step) * _step : zoom;
                if (stepped != _settled)
                {
                    _settled = stepped;
                    changed = true;
                }
            }
            return _settled;
        }

        public void Reset() => (_seen, _settled) = (float.NaN, float.NaN);
    }
}

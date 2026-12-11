using System;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework F4b: Relieve needs a confirmation) A button that acts on its second click: the first arms it ("Relieve?
    // Click again"), a second within ConfirmSeconds (real time) acts; later, it is armed again instead. Pure, for the tests.
    internal sealed class TwoClick
    {
        public const double ConfirmSeconds = 4;
        private DateTime? _armedAt;

        // Whether it is armed now (its button says "click again").
        public bool Armed(DateTime now) => _armedAt is DateTime at && (now - at).TotalSeconds <= ConfirmSeconds;

        // A click at `now`: true when it acts (the second within ConfirmSeconds), false when it only arms.
        public bool Click(DateTime now)
        {
            if (Armed(now))
            {
                _armedAt = null;
                return true;
            }
            _armedAt = now;
            return false;
        }

        public void Disarm() => _armedAt = null;
    }
}

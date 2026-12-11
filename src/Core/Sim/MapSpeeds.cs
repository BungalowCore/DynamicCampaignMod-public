using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework E1: no 2x on the campaign map) The campaign map's time compression steps:
    // the time controls' + and - step through these on the map only (Game/Patches/TimeStepPatch); battles keep the game's own
    // list (x0.1 .. x5000, its config.ini cap). Every step is one of the game's, so GameTime.SetTimeCompression keeps its
    // index in line with it.
    internal static class MapSpeeds
    {
        // (Read-only: the Options panel's choices and the patch read it, nothing may change it.)
        private static readonly float[] StepList = { 1, 5, 10, 30, 100, 300, 1000, 3000 };
        public static readonly IReadOnlyList<float> Steps = Array.AsReadOnly(StepList);

        public static float Min => Steps[0];
        public static float Max => Steps[Steps.Count - 1];

        public static bool IsStep(float speed) => Array.Exists(StepList, s => Math.Abs(s - speed) < 0.001f);

        // The step after `speed` going up (+) or down (-). From a speed between two steps (the game's x2 or x20, kept from
        // before), the next one in that direction, never a jump past it; at either end it stays there.
        public static float Next(float speed, bool up)
        {
            if (up)
            {
                foreach (float s in Steps)
                    if (s > speed + 0.001f)
                        return s;
                return Max;
            }
            for (int i = Steps.Count - 1; i >= 0; i--)
                if (Steps[i] < speed - 0.001f)
                    return Steps[i];
            return Min;
        }

        // The step nearest `speed`, by ratio (the steps go up by about x3, so x20 is nearer x30 than x10, and x2 nearer x1
        // than x5): an option saved with a speed no longer in the list (Options' resume speed, 0.22.1's x2 .. x2000) maps to
        // the nearest kept one. Ties go to the faster step. Below x1 is x1, above x3000 is x3000.
        public static float Nearest(float speed)
        {
            if (speed <= Min)
                return Min;
            if (speed >= Max)
                return Max;
            float best = Min;
            double bestGap = double.MaxValue;
            foreach (float s in Steps)
            {
                double gap = Math.Abs(Math.Log(s / speed));
                // (A tie within a float's precision, √5 between x1 and x5 as a float: the faster step.)
                if (gap <= bestGap + 1e-6)
                {
                    best = s;
                    bestGap = gap;
                }
            }
            return best;
        }
    }
}

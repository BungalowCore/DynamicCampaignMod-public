using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Data
{
    // (Game 0.9) The main guns' chance to kill an aircraft or a missile with a round.
    //
    // The game's shells had `[WarheadData] KillProbability` ("chance to intercept missile, relevant for guns"), which the mod reads as a
    // weapon's GunKill: the auto-resolve fires a ship's guns at aircraft and missiles only when it is above nothing (Core/Sim/WeaponExchange),
    // and the ratings take it for the gun's kill chance, 0.1 for a gun that has none (Core/Data/Ratings). Game 0.9 took the key out of
    // eleven main-gun shells, which now go by their fuze and its ballistics in a played battle (FuzeMode, FuzeGate, ArmorPen). Read as
    // nothing, those guns dropped out of the auto-resolve's air and missile defence (most escorts' gun layer), while their rating rose
    // five to twenty times on the 0.1.
    //
    // A shell the game no longer gives the figure for keeps the one it had in 0.8.7 (the game's own, from its files of that version).
    // Whether a played battle's new gun ballistics still match these is a question for the rebalance, not for
    // the port: the port keeps the auto-resolve as it was.
    public static class GunKills
    {
        private static readonly Dictionary<string, double> Before09 = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["usn_cal_127mm"] = 0.015, ["usn_cal_5in38"] = 0.005, ["usn_cal_76mm"] = 0.0065, ["usn_cal_3in50"] = 0.005, ["usn_cal_203mm_rap"] = 0.02,
            ["wp_cal_130mm"] = 0.01, ["wp_cal_100mm"] = 0.01, ["wp_cal_76mm"] = 0.005, ["plan_cal_130mm"] = 0.01,
            ["rn_cal_114mm"] = 0.02, ["rn_cal_113mm"] = 0.004,
            // (Game 0.9.3) The GDF's twin 35 mm (nato_aaa_gdf) lost its KillProbability too (now a timed airburst): it keeps
            // the 0.001 it had through 0.9.2, so the site stays in the auto-resolve's gun air defence and its rating doesn't rise on the 0.1.
            ["usn_cal_35mm"] = 0.001,
        };

        // The shell's kill chance: the game's own when its file gives one (`fromGame` above nothing), else the one it had before 0.9; 0 for a
        // shell that never had one (the small calibres, the plain high explosive).
        public static double Of(string ammo, double fromGame) =>
            fromGame > 0 ? fromGame : ammo != null && Before09.TryGetValue(ammo, out double before) ? before : 0;
    }
}

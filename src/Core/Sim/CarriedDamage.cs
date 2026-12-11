using System;

namespace DynamicCampaignMod.Core.Sim
{
    // The damage a ship brings into a played battle (Hull.Damage, its share of what it could take), as the game side gives it to
    // her once she is in (Game/Battle/BattleSession.ApplyCarriedDamage):
    // - (0.17) her systems, each at that much less integrity, never more than MaxSystemDamage (past it the game may count her out
    //   before she fights);
    // - (0.25, audit F35: hull and flooding damage had reset between battles; now carried) her hull: every flooding
    //   compartment at Hull's integrity, with the water her pumps can't clear at that integrity (the game's own floor,
    //   FloodingCompartment.MinimumFlooding: (100 - integrity %) / 2, a submarine's / 3), no leak; the damage control can't build
    //   her back above it in the battle (only a yard does). Capped lower than her systems, by the game's damage rules
    //   (Compartments.OnFixedUpdate, Blastzone, Submarine): a ship sinks at once past 40 % flooding overall, or with a compartment
    //   past 33 % ("moderate") while pitching 8°; a hit on a hull under 50 % integrity rolls for a critical kill on far less
    //   damage; a submarine with 10 % flooding or more never stops an emergency surfacing once one has begun. MaxHullDamage
    //   (55 % integrity, 22.5 % flooding, "minor") keeps a ship clear of all three; MaxSubmarineHullDamage (73 %, 9 %) a
    //   submarine. Below LeastHullDamage the hull is left whole (the game's repair ceiling, 95 % once damaged, would take more).
    internal static class CarriedDamage
    {
        public const double MaxSystemDamage = 0.75, LeastSystemDamage = 0.005;
        public const double MaxHullDamage = 0.45, MaxSubmarineHullDamage = 0.27, LeastHullDamage = 0.05;
        // The game's damage control builds a compartment back to its lowest integrity plus this share of its full integrity
        // (FloodingCompartment.MaxAllowedIntegrity): her lowest is set this far below what she comes in with.
        public const double RepairHeadroom = 0.2;

        // Her systems' share of integrity lost, 0 when too little to apply.
        public static double Systems(double damage) => damage < LeastSystemDamage ? 0 : Math.Min(MaxSystemDamage, damage);

        // Her hull's compartments as she comes in, or null (whole): the share of their integrity they keep, and their flooding in
        // percent of what they can take.
        public static (double Integrity, double FloodingPercent)? Hull(double damage, bool submarine)
        {
            double hull = Math.Min(submarine ? MaxSubmarineHullDamage : MaxHullDamage, damage);
            if (hull < LeastHullDamage)
                return null;
            double integrity = 1 - hull;
            return (integrity, (100 - 100 * integrity) / (submarine ? 3 : 2));
        }
    }
}

using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Rework O2: EMCON is Off / Full only (Off: all radars off, sees by eyes, ESM and sonar, heard by no ESM); a group's
    // EMCON default Full, a side default in Options' standing orders and a per-group setting; the AI side's
    // groups stay Full until P) A group's emissions:
    // - the player's group: its own setting (TaskForce.Emcon, its MISSION panel) when Off or Full, else its side's default
    //   (CampaignState.EmconDefault, the Options' Battles tab; Full unless changed);
    // - an AI group: Full, whatever it stores (its setting is kept for package P, when its commanders choose);
    // - a flight: Full (EMCON is a group's order; the campaign map's flights fly with their radars as they are).
    // What it does: Off takes the group's radars off its campaign-map sight (Detection: SensorSuite.Silent, its eyes, ESM and sonar left, a
    // carrier's air-group floor kept; its horizon ring too) and no ESM hears it (Radiates). (The AI chooses
    // when to emit and can also start emitting.) EMCON works on the campaign map only: a battle, played (Game/Battle/MissionWriter, the
    // player's radars off at the start as ever) or auto-resolved (its own emission rules, BattleUnit.Silent untouched), chooses its own
    // emissions. The player's EMCON
    // changes nothing of what the AI sees yet: the AI keeps its flat tables until package P (Detection.Sensors).
    internal static class Emcon
    {
        public static EmconMode Of(CampaignState state, TaskForce group)
        {
            if (group == null || state == null || !state.IsPlayerSide(group.SideId))
                return EmconMode.Full;
            return group.Emcon switch
            {
                EmconSetting.Off => EmconMode.Off,
                EmconSetting.Full => EmconMode.Full,
                _ => state.EmconDefault,
            };
        }

        // Whether `mover` radiates for an ESM to hear: a group in Full, any flight.
        public static bool Radiates(CampaignState state, Mover mover) => !(mover is TaskForce group) || Of(state, group) == EmconMode.Full;

        public static string Name(EmconMode mode) => mode == EmconMode.Off ? "Off" : "Full";

        // A group's setting as its panel names it: "Off", "Full", "Default (Full)".
        public static string Name(EmconSetting setting, EmconMode sideDefault) => setting switch
        {
            EmconSetting.Off => "Off",
            EmconSetting.Full => "Full",
            _ => $"Default ({Name(sideDefault)})",
        };
    }
}

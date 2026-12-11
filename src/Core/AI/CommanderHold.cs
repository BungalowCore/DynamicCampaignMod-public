using System;
using System.Linq;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((Rework P8, package H: the hold stays at its bases, flies no sorties and attacks nothing, but still
    // defends; it stops attacks, not defence, and held groups at sea go home) A held side's commander
    // (AI/Hold: the tutorial before its lift). Its round (HeldRound, in place of the whole plan once its memory is tidied):
    // - every order but a way home and its fighters' defence dropped (HeldKeeps: a ReturnTask, an interception, a fighter patrol, a ferry);
    // - its groups at sea sent home on the game master's own homeward path (Rhythm.SendHome) and kept there: nothing gives them another task
    //   (SendHeldHome; Home sends them there too between plans); a way home that failed is tried again after StationTask.HomeRetryHours;
    // - its ships out of a port a land front threatens (Evacuate), its fighters at enemy aircraft near its bases or groups (React), over its
    //   struck depots (DefendDepots) and its standing patrols of two over its bases nearest his (StandingPatrols): the defence, as ever.
    //   ((Tutorial lessons: grounded until Free play) Not while the lessons run: then none of its aircraft flies,
    //   every launch refused (Launch, Sim/Lessons.Grounds), so these three passes find nothing to send.)
    // No strike, raid, search, scout, hunt, blockade, landing, chase, escort, cover or patrol at sea: none of those passes runs (so its gate,
    // Paced, is never asked and has no held clause). Its batteries, SAM sites and ships in port fight as they always do.
    internal sealed partial class Commander
    {
        // A side the hold keeps (never the player's commanders).
        private bool Held(SideAiState ai) => !ForPlayer && ai != null && Hold.Holds(_state, ai.SideId);

        // What a held side keeps of its orders: its ways home and its fighters' defence.
        internal static bool HeldKeeps(AiTask task) =>
            task is ReturnTask || task is AirMissionTask { Mission: AirMission.Intercept or AirMission.Cap or AirMission.Ferry };

        private void HeldRound(SideView view, SideAiState ai)
        {
            ai.Tasks.RemoveAll(t => !HeldKeeps(t));
            SendHeldHome(view, ai);
            Evacuate(view, ai);
            React(view, ai);
            DefendDepots(view, ai);
            StandingPatrols(view, ai);
        }

        // Its groups at sea not on their way home sent home (Rhythm.SendHome: on to the port they were sailing for, else their nearest).
        // ((Tutorial lessons: the scripted pair is left alone by the held enemy's "go home" round) Not the
        // lessons' scripted pair until lesson 6 lets it go: Sim/Lessons.Scripted.)
        private void SendHeldHome(SideView view, SideAiState ai)
        {
            foreach (TaskForce group in Fleet(view).Where(t => t.AtSea && t.Ships.Count > 0 && !Sim.Lessons.Scripted(_state, t.Id)).OrderBy(t => t.Id).ToList())
            {
                if (ai.TaskOf(group.Id) is ReturnTask
                    || ai.HomeFailed.TryGetValue(group.Id, out DateTime failed) && (_state.Now - failed).TotalHours < StationTask.HomeRetryHours)
                    continue;
                Rhythm.SendHome(_state, ai, group);
            }
        }
    }
}

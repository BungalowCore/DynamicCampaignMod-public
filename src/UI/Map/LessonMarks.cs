using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.UI.Map
{
    // ((Tutorial lessons; its function ring; pointers are static)
    // What the lesson now marks on the globe, worked out apart from the map so it can be tested with no map (as AdmiraltyMarks):
    // - its ring (campaign.json's "mark": where, how many nm, its title "SAIL HERE"), none for a lesson without one;
    // - the bases it brackets ("bases": Istanbul and Sinop in lesson 1, Sinop Airfield in lesson 5), in orange on their markers (BaseLayer.Pointed).
    // Nothing while no lessons run (none in the campaign, or after Free play). LessonLayer draws it only when the signature changes: the lesson's
    // number, one int compared at the UI's tick (about 4 a second), never per frame and never a list scanned.
    internal sealed class LessonMarks
    {
        public static readonly LessonMarks None = new LessonMarks();

        public LessonMarkDefinition Ring;
        public readonly HashSet<string> Bases = new HashSet<string>();

        // What the marks are drawn from: the lesson now (1 up; one past the last on the last page, which marks nothing), 0 while no lessons run.
        public static int Signature(CampaignState state) => Lessons.Running(state) ? state.Lesson.Step : 0;

        public static LessonMarks Of(CampaignState state)
        {
            if (!(Lessons.Current(state) is LessonDefinition lesson))
                return None;
            var marks = new LessonMarks { Ring = lesson.mark != null && lesson.mark.nm > 0 ? lesson.mark : null };
            foreach (string id in lesson.bases ?? new List<string>())
                marks.Bases.Add(id);
            return marks;
        }
    }
}

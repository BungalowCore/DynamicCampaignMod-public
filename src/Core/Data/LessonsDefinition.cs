using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DynamicCampaignMod.Core.Data
{
    // ((Tutorial lessons: card "A", locked by default,
    // no skip, the lessons counted from the data so "LESSON 4 OF 6" becomes "OF 14" with no code change) campaign.json's "lessons" block, read
    // the way "story" is (Sim/Lessons runs it):
    // - "title": the card's name at the right of its header ("First Command");
    // - "groups" and "squadrons": the units the lessons name, a short key each for campaign.json's force name ("alpha": "Surface Group Alpha"),
    //   turned into ids once when the lessons start (a group renamed later stays the one named); "{alpha}" in a key or a tick stands for its id;
    // - "lost": the sentence when a named unit is gone ("{name}" for its name): that part of the lesson is skipped;
    // - "contact": the scripted enemy pair (Lessons.PlaceContact): placed when the lesson "placedAt" starts, sent home when "homeAfter" ends;
    //   "searcher": the squadron whose loss reports the pair instead (lesson 5's fallback);
    // - "steps": the lessons in order, each its card (title, two or three sentences, "short": the task in a few words for the refused line and
    //   the folded card), its ticks ("tasks": a line and its done test, Sim/Lessons.Kinds), what it opens (kept open after it), a map mark,
    //   the bases bracketed, the units it names, the texts of its endings, and lesson 6's four lines on the battle's own controls;
    // - "lastPage": the page after the last lesson, its button ending the lessons ("Free play": Lessons.Finish).
    public class LessonsDefinition
    {
        public string title = "First Command";
        // (What the start screen says for a campaign with lessons.)
        public LessonStartDefinition start = new LessonStartDefinition();
        public Dictionary<string, string> groups = new Dictionary<string, string>();
        public Dictionary<string, string> squadrons = new Dictionary<string, string>();
        public string lost = "{name} has been lost, so this part of the lesson is skipped.";
        public LessonContactDefinition contact;
        public List<LessonDefinition> steps = new List<LessonDefinition>();
        public LessonPageDefinition lastPage = new LessonPageDefinition();

        private static readonly Regex Placeholder = new Regex(@"\{([a-z0-9_]+)\}");

        // The lesson `id`, or null.
        public LessonDefinition Step(string id) => steps.FirstOrDefault(s => s.id == id);

        // The names "{key}" stands for in keys and ticks.
        public IEnumerable<string> Names => groups.Keys.Concat(squadrons.Keys);

        // Why the block can't be used, or null (CampaignDefinition.Validate).
        public string Problem(CampaignDefinition campaign)
        {
            if (steps == null || steps.Count == 0)
                return "no \"steps\"";
            if (steps.Any(s => string.IsNullOrWhiteSpace(s.id) || string.IsNullOrWhiteSpace(s.title)))
                return "every step needs an \"id\" and a \"title\"";
            if (steps.Select(s => s.id).Distinct().Count() != steps.Count)
                return "two steps share an id";
            foreach (var named in groups.Concat(squadrons))
                if (campaign.forces.All(f => f.name != named.Value))
                    return $"\"{named.Key}\" names \"{named.Value}\", which is no force of the campaign";
            if (groups.Keys.Intersect(squadrons.Keys).Any())
                return "a key is both a group and a squadron";
            var names = new HashSet<string>(Names);
            foreach (LessonDefinition step in steps)
            {
                if (step.tasks == null || step.tasks.Count == 0)
                    return $"step \"{step.id}\" has no tasks";
                foreach (LessonTaskDefinition task in step.tasks)
                    if (string.IsNullOrWhiteSpace(task.text) || !KnownDone(task.done))
                        return $"step \"{step.id}\": the task \"{task.text}\" has no known done test (\"{task.done}\")";
                foreach (string text in step.tasks.Select(t => t.done).Concat(step.opens ?? new List<string>()).Concat(step.names ?? new List<string>()))
                    foreach (Match m in Placeholder.Matches(text ?? ""))
                        if (!names.Contains(m.Groups[1].Value))
                            return $"step \"{step.id}\" names \"{{{m.Groups[1].Value}}}\", which is no group or squadron of the block";
                foreach (string b in step.bases ?? new List<string>())
                    if (campaign.Base(b) == null)
                        return $"step \"{step.id}\" brackets \"{b}\", which is no base";
                if (step.tasks.Any(t => t.done.StartsWith("course:") || t.done.StartsWith("inMark:") || t.done.StartsWith("search:")) && step.mark == null)
                    return $"step \"{step.id}\" has a task about its mark but no \"mark\"";
                if (step.mark != null && !(step.mark.nm > 0))
                    return $"step \"{step.id}\": its mark needs \"nm\" above 0";
                if (step.insertion != null && (step.insertion.group == null || !groups.ContainsKey(step.insertion.group) || campaign.Base(step.insertion.@base) == null))
                    return $"step \"{step.id}\": its insertion needs a \"group\" of the block and a known \"base\"";
                if (step.tasks.Any(t => t.done.StartsWith("insertion")) && step.insertion == null)
                    return $"step \"{step.id}\" has a task about its insertion but no \"insertion\"";
                foreach (string aside in (step.asides ?? new Dictionary<string, string>()).Keys)
                    if (!AsideKeys.Contains(aside))
                        return $"step \"{step.id}\": the aside \"{aside}\" is no known case ({string.Join(", ", AsideKeys)})";
                // ((Lessons 11 to 14) Lesson 12's air support order on a front of the land war; a Cover a lane tick names its lane by two bases.)
                if (step.airSupport != null && campaign.Regions.All(r => r.id != step.airSupport))
                    return $"step \"{step.id}\": its air support names \"{step.airSupport}\", which is no region of the land war";
                foreach (LessonTaskDefinition task in step.tasks.Where(t => t.done.StartsWith("coverLane:")))
                {
                    string[] parts = task.done.Split(':');
                    if (parts.Length != 5 || campaign.Base(parts[3]) == null || campaign.Base(parts[4]) == null)
                        return $"step \"{step.id}\": \"{task.done}\" needs coverLane:{{group}}:{{squadron}}:<from base>:<to base>";
                }
            }
            if (contact != null)
            {
                if (campaign.Base(contact.home) == null || campaign.Side(contact.side) == null)
                    return "the contact needs a known \"home\" base and \"side\"";
                if (contact.units == null || contact.units.Count == 0)
                    return "the contact has no units";
                if (Step(contact.placedAt) == null || Step(contact.homeAfter) == null || steps.IndexOf(Step(contact.homeAfter)) < steps.IndexOf(Step(contact.placedAt)))
                    return "the contact's \"placedAt\" and \"homeAfter\" must be steps, in that order";
                if (contact.searcher != null && !squadrons.ContainsKey(contact.searcher))
                    return "the contact's \"searcher\" is no squadron of the block";
            }
            return null;
        }

        // A tick's done test of a kind Sim/Lessons knows ("{key}" placeholders in place of ids).
        public static bool KnownDone(string done)
        {
            if (string.IsNullOrWhiteSpace(done))
                return false;
            int colon = done.IndexOf(':');
            string kind = colon < 0 ? done : done.Substring(0, colon);
            return colon < 0 ? DoneKinds.Contains(kind) : DoneKindsWithArgument.Contains(kind);
        }

        // ((Campaign editor 1.1, P2a) The lists the editor's host serves (GET /api/vocab), so that the page offers only what this loader and
        // Sim/Lessons know and keeps no copy: the done tests that stand alone and those that take ids after a colon (KnownDone, which reads
        // these very lists), the asides a step may give (Problem; Sim/Lessons.AsideHolds switches over the same constants) and the endings
        // Sim/Lessons.EndingOf can give (its returns are these constants), whose texts a step's "endings" holds.)
        public static readonly string[] DoneKinds =
            { "sitrep", "speed", "paused", "clockRan", "found", "contact", "settled", "insertionAccepted", "insertionCourse", "insertionOver", "ordered" };
        public static readonly string[] DoneKindsWithArgument =
            { "note", "atSea", "course", "inMark", "launched", "search", "strikeOrdered", "struck", "invading", "covering", "landed", "coverLane", "frontSupport" };

        public const string AsideStoodOff = "stoodOff", AsideWatching = "watching", AsidePatrol = "patrol", AsideLanded = "landed", AsideAirSupport = "airSupport";
        public static readonly string[] AsideKeys = { AsideStoodOff, AsideWatching, AsidePatrol, AsideLanded, AsideAirSupport };

        public const string EndPlaneLost = "planeLost", EndFought = "fought", EndGone = "gone", EndAvoided = "avoided",
            EndDone = "done", EndPart = "part", EndFailed = "failed", EndLate = "late", EndDeclined = "declined", EndLapsed = "lapsed", EndWithdrawn = "withdrawn",
            EndRefused = "refused", EndStruck = "struck", EndLost = "lost", EndBack = "back", EndTaken = "taken", EndEmpty = "empty", EndCalled = "called",
            EndNoOrder = "noOrder", EndNone = "none";
        public static readonly string[] EndingKeys =
        {
            EndPlaneLost, EndFought, EndGone, EndAvoided, EndDone, EndPart, EndFailed, EndLate, EndDeclined, EndLapsed, EndWithdrawn, EndRefused,
            EndStruck, EndLost, EndBack, EndTaken, EndEmpty, EndCalled, EndNoOrder, EndNone,
        };
    }

    // One lesson.
    public class LessonDefinition
    {
        public string id, title, text;
        // The task in a few words, after "Now:" in a refused line and on the folded card.
        public string @short;
        public List<LessonTaskDefinition> tasks = new List<LessonTaskDefinition>();
        // The lock's keys it opens (Sim/Lessons.Allows), kept open in the lessons after it.
        public List<string> opens = new List<string>();
        public LessonMarkDefinition mark;
        // Bases bracketed on the map while it runs, and the groups or squadrons it names ("{alpha}").
        public List<string> bases = new List<string>();
        public List<string> names = new List<string>();
        // The texts of its endings, by key (Sim/Lessons.EndingOf: "planeLost", "fought", "avoided", "gone"; lesson 7's "done", "part", "failed",
        // "late", "declined", "lapsed", "withdrawn", "refused"; lesson 9's "struck", "lost", "back"; lesson 10's "taken", "gone", "empty", "called";
        // lesson 12's "noOrder"; lesson 13's "none"), shown on the next card.
        public Dictionary<string, string> endings = new Dictionary<string, string>();
        // (Lesson 6) Four lines on the battle's own controls in Sea Power.
        public List<string> battleControls = new List<string>();
        // ((Lessons 7 to 10) Lesson 7: the one Admiralty order it raises as it starts (Sim/Lessons.Raise).
        public LessonInsertionDefinition insertion;
        // A sentence added to the card's text while its case holds (Sim/Lessons.AsideOf: "stoodOff", lesson 7's boat broken off or out of the
        // battle with the team still aboard; "watching", the team ashore still watching; ((lessons 11 to 14) "patrol", lesson 11's group lost and
        // the squadron named after it in its Cover a lane tick to cover the lane instead; "landed", the port an earlier lesson landed at ours (its
        // front in Bulgaria); "airSupport", the air support order this lesson raised under way). Every one that holds, in the data's order.
        public Dictionary<string, string> asides = new Dictionary<string, string>();
        // ((Lessons 11 to 14) Lesson 12: the region of the land war whose air support order it puts under way as it starts
        // (Sim/Lessons.RaiseAirSupport; FRONT SUPPORT needs one: Sim/FrontSupports.Begin).
        public string airSupport;
        // ((The player must always be able to order) Lesson 13: the sentence when it tops his points up to the price of the cheapest ship the
        // Shipyard offers him ("{n}": the points released; Sim/Lessons.TopUp). A lesson's texts and ticks may name "{cheapest}" and "{price}" (that
        // ship and its price, read as the lesson begins), "{reembark}" and "{reembarkPort}" (Sim/Invasions' hours to take battalions aboard again).
        public string released;
    }

    // ((Lessons 7 to 10: a special-forces insertion by submarine near Novorossiysk) The SEAL insertion a lesson raises:
    // by the group "group" (a key of the block's "groups"), off the enemy base "base" (Sim/Admiralty.RaiseInsertion, offered with its paper).
    public class LessonInsertionDefinition
    {
        public string group, @base;
    }

    // One tick: its line, and its done test (Sim/Lessons.Kinds).
    public class LessonTaskDefinition
    {
        public string text, done;
    }

    // A ring on the globe with its title.
    public class LessonMarkDefinition
    {
        public double lat, lon, nm;
        public string label;
    }

    // The scripted enemy pair: its name, side, home port, units ("wp_ptg_tarantul x2"), where it is placed, the lessons it lives between,
    // and the squadron whose loss reports it.
    public class LessonContactDefinition
    {
        public string name, side, home;
        public List<string> units = new List<string>();
        public double lat, lon;
        public string placedAt, homeAfter, searcher;
    }

    // (The start screen of a campaign with lessons: the heading over the cards, the Theatre Commander card's sub line
    // and its lines in place of its usual ones, and THE LESSONS' sub line ("{n}": the count in a word up to twenty, else in figures).
    public class LessonStartDefinition
    {
        public string heading = "Your first command", sub = "Command everything from the first day";
        // (Null when the data gives none: a list made here would have the data's lines added to it by the reader, not put in its place.)
        public List<string> lines;
        public string count = "{n} short tasks, about an hour. Each opens only what it needs.";

        public IReadOnlyList<string> Lines => lines is { Count: > 0 } ? lines
            : new[] { "Every ship, base and squadron of your side is yours.", "The lessons open them to you one at a time.", "After the last lesson the enemy wakes and the war is yours." };
    }

    // The page after the last lesson.
    public class LessonPageDefinition
    {
        public string title = "The lessons are over", text = "", button = "Free play";
    }
}

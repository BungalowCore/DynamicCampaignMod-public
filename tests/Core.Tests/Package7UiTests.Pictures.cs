using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 7, item 6, "My pictures for commanders", stored in the save) With the setup's tick, his
// side's commanders show one of his own pictures, never the one he chose for himself; each keeps the picture first drawn (saved), adding pictures
// reshuffles nobody, a picture removed gives the navy portrait back; the tick off, or an older save, as before.
internal static partial class Package7UiTests
{
    public static void HisPicturesForTheCommandersAreDrawnOnceAndKept()
    {
        CampaignSim sim = AwardsTests.World();
        CampaignState state = sim.State;
        var files = new List<string> { "admiral_k.png", "grandad.jpg", "me_1985.png" };
        try
        {
            CommanderView.MinePictures = () => files;
            CommanderView.MineFolder = () => "C:\\pics";
            List<CommanderPerson> people = Commanders.StaffOf(state).People.Where(p => p.Status == CommanderStatus.Active).ToList();
            Assert.True(people.Count >= 3, $"(commanders drawn: {people.Count})");
            string navy = CommanderView.PortraitOf(state, people[0]);
            Assert.True(navy == null || !navy.StartsWith("C:\\pics"), "the tick off: the navy's portrait");

            state.Player.PicturesForCommanders = true;
            state.Player.Portrait = PlayerCommander.MinePrefix + "me_1985.png";
            var drawn = people.ToDictionary(p => p.Id, p => CommanderView.PortraitOf(state, p));
            Assert.True(drawn.Values.All(f => f != null && f.StartsWith("C:\\pics\\") && !f.EndsWith("me_1985.png")), $"one of his, never his own: {string.Join(", ", drawn.Values.Distinct())}");
            Assert.True(people.All(p => p.Picture != null && files.Contains(p.Picture)), "each kept on the commander");

            files.Insert(0, "aaa_new.png");
            Assert.True(people.All(p => CommanderView.PortraitOf(state, p) == drawn[p.Id]), "a picture added: nobody reshuffled");

            CommanderPerson first = people[0];
            string kept = first.Picture;
            files.Remove(kept);
            var told = new List<string>();
            CommanderView.MinePictureMissing = told.Add;
            string back = CommanderView.PortraitOf(state, first);
            Assert.True((back == null || !back.StartsWith("C:\\pics")) && first.Picture == kept, $"its picture removed: the navy's portrait, no new draw ({back})");
            Assert.True(told.Count == 1 && told[0] == kept, "the missing picture told (the folder read again for it)");
            // (Put back in the folder, as the reread finds it: shown again.)
            files.Add(kept);
            Assert.True(CommanderView.PortraitOf(state, first) == drawn[first.Id] && told.Count == 1, "back in the folder: its picture again");

            // Saved: the tick and each commander's picture; an older save reads none.
            var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "P7", PlayerSideId = "blue", CampaignTime = state.Now };
            string saved = CampaignSave.Write(state, header);
            CampaignState loaded = CampaignSave.Read(saved, state.Definition, out _, out string refused);
            Assert.True(loaded != null, refused);
            Assert.True(loaded.Player.PicturesForCommanders && Commanders.StaffOf(loaded).People.Where(p => p.Status == CommanderStatus.Active).All(p => p.Picture == people.First(q => q.Id == p.Id).Picture),
                        "saved");
            string older = System.Text.RegularExpressions.Regex.Replace(saved, ",?\"Picture\":\"[^\"]*\"", "").Replace(",\"PicturesForCommanders\":true", "").Replace("\"PicturesForCommanders\":true,", "");
            Assert.True(!older.Contains("\"Picture\":\"") && !older.Contains("PicturesForCommanders\":true"), "(the fields taken out)");
            CampaignState old = CampaignSave.Read(older, state.Definition, out _, out refused);
            Assert.True(old != null && !old.Player.PicturesForCommanders && Commanders.StaffOf(old).People.All(p => p.Picture == null), refused ?? "an older save: none");
        }
        finally
        {
            CommanderView.MinePictures = null;
            CommanderView.MineFolder = null;
            CommanderView.MinePictureMissing = null;
        }
    }
}

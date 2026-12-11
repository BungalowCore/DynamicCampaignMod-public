using System;
using System.Collections;
using System.Linq;
using HarmonyLib;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Kit
{
    // The game's own unit reference (its encyclopedia window: description, dimensions, speed, weapons, sensors and
    // loadouts), opened on a unit type over the campaign map as the task force mode opens it
    // (LinearCampaignMapViewModel.OpenReferenceEntry: an ObjectInformationViewModel on the unit's MuseumObjectEntry).
    // The entries come from the game's EncyclopedicDataManager (internal, so reached by reflection), loaded at start-up.
    internal static class UnitReference
    {
        // False when the reference isn't there (not loaded, no entry for the unit, no campaign view).
        public static bool Open(string iniRef)
        {
            try
            {
                if (string.IsNullOrEmpty(iniRef) || CampaignView.Instance == null)
                    return false;
                MuseumObjectEntry entry = Entry(iniRef);
                // ((1.0.1 rq-encyc) A weapon's (the Stores editor's (i)): the game's weapon page, as its own weapon reports open it.)
                MuseumWeaponEntry weapon = entry == null ? WeaponEntry(iniRef) : null;
                if (entry == null && weapon == null)
                {
                    Plugin.Log.LogWarning($"Unit reference: no entry for {iniRef}.");
                    return false;
                }
                WindowHostCommands.OpenWindowCommand.Execute(entry != null ? new ObjectInformationViewModel(CampaignView.Instance, entry) : new ObjectWeaponInformationViewModel(CampaignView.Instance, weapon),
                                                             CampaignView.Instance);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Unit reference for {iniRef}: {e.Message}");
                return false;
            }
        }

        // (A button on the left side-panel brings up the base game's Sea Power Encyclopedia) The game's window with
        // its whole tree, on no unit yet; one at a time: a second click leaves the open one.
        public static bool OpenEncyclopedia()
        {
            try
            {
                if (CampaignView.Instance == null)
                    return false;
                // (The tree's own window, not a single unit's card.)
                if (Singleton<WindowHostManager>.Instance.CurrentHost?.Windows.OfType<ObjectInformationViewModel>().Any(w => w.ToggleTreeCommandVisible) == true)
                    return true;
                WindowHostCommands.OpenWindowCommand.Execute(new ObjectInformationViewModel(CampaignView.Instance, (string)null, 0, true), CampaignView.Instance);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Encyclopedia: {e.Message}");
                return false;
            }
        }

        // ((Rework M1g-1: the game's reference window, from the Career setup's task force builder, in the game's menu) The menu's
        // pages have no window host the game's reference opens in, so the setup screen makes its own (Host): the game's WindowHost behaviour on
        // its root, its windows shown by `presenter` (a Canvas ItemsControl over the screen) and the game's ObjectInformationViewTemplates
        // merged into the root (a main-menu asset, the mission editor's: in memory in the menu). The host, kept by the screen to close its
        // windows as it is left (CloseAll); null when any of that failed: the button is then greyed (HostProblem, the player's words; the log
        // says why).
        public static string HostProblem { get; private set; }

        public static WindowHost Host(Noesis.FrameworkElement root, Noesis.ItemsControl presenter)
        {
            HostProblem = null;
            try
            {
                if (root == null || presenter == null)
                    return Fail("the screen has no place for its windows");
                if (root.TryFindResource(typeof(ObjectInformationViewModel)) == null)
                {
                    NoesisXaml xaml = GameTemplates.Find("ObjectInformationViewTemplates.xaml");
                    if (xaml == null || !(xaml.Load() is Noesis.ResourceDictionary templates))
                        return Fail("the game's reference templates aren't loaded in the menu");
                    root.Resources.MergedDictionaries.Add(templates);
                }
                // (The game's WindowHost makes itself the current host when made: the one before is put back, ours only serves this screen.)
                WindowHostManager manager = Singleton<WindowHostManager>.Instance;
                WindowHost before = manager.CurrentHost;
                var host = new WindowHost();
                AccessTools.Property(typeof(WindowHostManager), nameof(WindowHostManager.CurrentHost))?.SetValue(manager, before);
                Noesis.Interactivity.Interaction.GetBehaviors(root).Add(host);
                presenter.ItemsSource = host.Windows;
                return host;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Unit reference in the menu: {e.Message}");
                return Fail("the game's reference can't open here");
            }
        }

        private static WindowHost Fail(string why)
        {
            HostProblem = "The unit reference isn't available here.";
            Plugin.Log.LogWarning($"Unit reference in the menu: {why}.");
            return null;
        }

        // ((M1g-1) The screen's reference windows closed as it is left, each disposed when the game's window asks for it
        // (IDisposeOnClose), as the game's own host does on its close command.)
        public static void CloseAll(WindowHost host)
        {
            if (host == null)
                return;
            try
            {
                foreach (object window in host.Windows.ToList())
                {
                    host.Windows.Remove(window);
                    (window as IDisposeOnClose)?.Dispose();
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Unit reference: closing its windows: {e.Message}");
            }
        }

        // ((Rework M1g-1, inventory 1.1) The game's reference on a unit as its task force builder opens it: the public constructor on the unit,
        // its variant and loadout, with the tree; sent up from `from` (an element under the host) as the game's OpenWindowCommand.
        public static bool OpenFrom(Noesis.UIElement from, string iniRef, string loadout = null)
        {
            try
            {
                // ((1.0.1 rq-encyc) A weapon's: the game's weapon page (the Career builder's Stores editor).)
                MuseumWeaponEntry weapon = from == null || string.IsNullOrEmpty(iniRef) || Entry(iniRef) != null ? null : WeaponEntry(iniRef);
                if (from == null || string.IsNullOrEmpty(iniRef) || Entry(iniRef) == null && weapon == null)
                {
                    Plugin.Log.LogWarning($"Unit reference: no entry for {iniRef}.");
                    return false;
                }
                ObjectInformationViewModel model = weapon != null ? new ObjectWeaponInformationViewModel(from, weapon) : new ObjectInformationViewModel(from, iniRef, 0, true, loadout);
                if (!WindowHostCommands.OpenWindowCommand.CanExecute(model, from))
                {
                    Plugin.Log.LogWarning($"Unit reference for {iniRef}: no window host above the screen.");
                    return false;
                }
                WindowHostCommands.OpenWindowCommand.Execute(model, from);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Unit reference for {iniRef}: {e.Message}");
                return false;
            }
        }

        public static bool Available(string iniRef)
        {
            try
            {
                return Entry(iniRef) != null || WeaponEntry(iniRef) != null;
            }
            catch
            {
                return false;
            }
        }

        // The unit's entry (its default variant first).
        private static MuseumObjectEntry Entry(string iniRef)
        {
            if (!(Entries("MuseumObjectEntries") is IEnumerable entries))
                return null;
            var matches = entries.OfType<MuseumObjectEntry>().Where(e => string.Equals(e.IniRef, iniRef, StringComparison.OrdinalIgnoreCase)).ToList();
            return matches.FirstOrDefault(e => e.VariantIndex == 0) ?? matches.FirstOrDefault();
        }

        // ((1.0.1 rq-encyc) A weapon's entry by its ammunition file: the game keeps weapons in a list of their own
        // (EncyclopedicDataManager.WeaponMuseumEntries) and opens them with ObjectWeaponInformationViewModel (its WeaponReportAmmoRow, LinearCampaignMapViewModel).)
        private static MuseumWeaponEntry WeaponEntry(string ammo) =>
            string.IsNullOrEmpty(ammo) || !(Entries("WeaponMuseumEntries") is IEnumerable entries) ? null
                : entries.OfType<MuseumWeaponEntry>().FirstOrDefault(e => string.Equals(e.IniRef, ammo, StringComparison.OrdinalIgnoreCase));

        // One of the game's EncyclopedicDataManager lists (internal, so reached by reflection); null before it is loaded.
        private static object Entries(string list)
        {
            Type manager = DynamicCampaignMod.Game.GameTypes.ByName("SeaPower.EncyclopedicDataManager");
            if (manager == null)
                return null;
            Type singleton = typeof(Singleton<>).MakeGenericType(manager);
            if (!(bool)singleton.GetMethod("InstanceExists").Invoke(null, new object[] { false }))
                return null;
            object instance = singleton.GetProperty("Instance").GetValue(null);
            return manager.GetProperty(list)?.GetValue(instance);
        }
    }
}

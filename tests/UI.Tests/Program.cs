using System;
using System.Linq;
using System.Reflection;

// ((Rework Q1.2) The UI tests' runner, as tests/Core.Tests' TestRunner: every public static void method of a class ending in "Tests" is a test;
// part of a name as the first argument runs only those; non-zero exit on a failure. Noesis is initialised once first (the game's own native
// library: without it a Geometry or a binding crashes the process), in the invariant culture as the game runs.)
internal static class UiTestRunner
{
    private static int Main(string[] args)
    {
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;
        // ((The Career rules) Off here, as in Core.Tests: the screens' tests from before them (Core.Tests' CareerRulesTests has the rules).
        DynamicCampaignMod.Core.Sim.Admiralty.AreaRule = false;
        // ((1.0.1 package 7, "a third of the missions") Off here too: the older tests' scenes fly on every day; AirPaceTests turn it on.)
        DynamicCampaignMod.Core.AI.AirPace.Enabled = false;
        DynamicCampaignMod.Core.Sim.Promotions.TimeInGrade = false;
        // ((Q1.3) Noesis's own warnings and errors (a binding to no property, a resource not found, a XAML error) kept as the mod's
        // log's are: a test that leaves one fails (NothingLogged).)
        Noesis.Log.SetLogCallback((level, channel, message) =>
        {
            if (level == Noesis.LogLevel.Warning || level == Noesis.LogLevel.Error)
                lock (DynamicCampaignMod.Plugin.Problems)
                    DynamicCampaignMod.Plugin.Problems.Add($"Noesis {level} [{channel}]: {message}");
        });
        Noesis.GUI.Init();
        // (Noesis's native View creation crashed the process as the first View made once the view models had one more collection type: AIR OPS's rebase
        // list. One View first, as the game always has by then.)
        GC.KeepAlive(Noesis.GUI.CreateView(new Noesis.Grid()));
        string filter = args.FirstOrDefault();
        var tests = typeof(UiTestRunner).Assembly.GetTypes()
            .Where(t => t.Name.EndsWith("Tests"))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.ReturnType == typeof(void) && m.GetParameters().Length == 0)
                .Select(m => (Name: $"{t.Name}.{m.Name}", Method: m)))
            .Where(t => filter == null || t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Name)
            .ToList();
        int failed = 0;
        foreach (var (name, method) in tests)
        {
            try
            {
                DynamicCampaignMod.Core.Sim.Commanders.DrawTraits = false;
                lock (DynamicCampaignMod.Plugin.Problems)
                    DynamicCampaignMod.Plugin.Problems.Clear();
                method.Invoke(null, null);
                Console.WriteLine($"  pass  {name}");
            }
            catch (TargetInvocationException e)
            {
                failed++;
                Console.WriteLine($"  FAIL  {name}: {e.InnerException?.Message}"
                                  + (Environment.GetEnvironmentVariable("TRACE") != null ? Environment.NewLine + e.InnerException?.StackTrace : ""));
            }
        }
        Console.WriteLine($"{tests.Count - failed}/{tests.Count} passed");
        return failed == 0 ? 0 : 1;
    }
}

using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Flight callsigns: western-style names for a western side (US, Japan, Australia, UK, Canada), numbers for the
    // others (Soviet, Chinese), whoever commands them.
    internal static class Callsigns
    {
        private static readonly string[] Names =
        {
            "Eagle", "Viper", "Hawk", "Falcon", "Cobra", "Raven", "Tiger", "Wolf", "Lancer", "Ghost", "Jester", "Bulldog",
        };

        private static readonly string[] Western = { "US", "Japan", "Australia", "UK", "Canada" };

        // The first few free callsigns, for the flight panel's picker.
        public static List<string> Available(CampaignState state, string sideId, int count)
        {
            var used = new HashSet<string>(state.PendingFlights.Select(p => p.Callsign).Concat(state.Flights.Select(f => f.Name)));
            bool western = state.Definition.Side(sideId)?.nations.Any(n => Western.Contains(n)) == true;
            IEnumerable<string> all = western
                ? Enumerable.Range(1, 9).SelectMany(n => Names.Select(name => $"{name} {n}"))
                : Enumerable.Range(101, 800).Select(n => $"Flight {n}");
            return all.Where(c => !used.Contains(c)).Take(count).ToList();
        }

        // ((Rework G10) A callsign without its flight's number: "Viper 1" is "Viper"; a name with no number stays.)
        public static string Stem(string callsign)
        {
            int space = callsign.LastIndexOf(' ');
            return space > 0 && space < callsign.Length - 1 && callsign.Skip(space + 1).All(char.IsDigit) ? callsign.Substring(0, space) : callsign;
        }

        // A transport flight's callsign (Airlift): "Reach n" for a US side (the Military Airlift Command's), "Aeroflot n" for a
        // Soviet one, else the next free of the side's.
        public static string Transport(CampaignState state, string sideId)
        {
            var used = new HashSet<string>(state.PendingFlights.Select(p => p.Callsign).Concat(state.Flights.Select(f => f.Name)));
            List<string> nations = state.Definition.Side(sideId)?.nations ?? new List<string>();
            IEnumerable<string> all = nations.Contains("US") ? Enumerable.Range(1, 99).Select(n => $"Reach {n}")
                : nations.Contains("Soviet") ? Enumerable.Range(101, 899).Select(n => $"Aeroflot {n}")
                : Available(state, sideId, 1);
            return all.FirstOrDefault(c => !used.Contains(c)) ?? $"Flight {state.NextId()}";
        }
    }
}

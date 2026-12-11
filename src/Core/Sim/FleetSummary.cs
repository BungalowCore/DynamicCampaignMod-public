namespace DynamicCampaignMod.Core.Sim
{
    // (0.25, audit F42) The Fleet panel's Aircraft summary (UI/Strategy/FleetViewModel): "34 aircraft in 6 squadrons at 4 airfields:
    // 20 ready, 2 armed; 6 airborne in 3 flights". The airborne are counted from the flights themselves, all of ours (a carrier's
    // and an airlift's too, as the panel's rows list them), not from the fields' squadrons: "2 airborne in 3 flights" no more, nor
    // a carrier's CAP listed above "No aircraft.".
    internal static class FleetSummary
    {
        // `aircraft` in `squadrons` at `fields` (the fields' own, airborne ones included), `onGround` what they are doing ("20 ready, 2
        // armed", or empty); `airborne` the aircraft of our `flights` in the air.
        public static string Air(int aircraft, int squadrons, int fields, string onGround, int airborne, int flights)
        {
            string up = $"{airborne} airborne in {flights} flight{(flights == 1 ? "" : "s")}";
            if (aircraft == 0)
                return flights == 0 ? "No aircraft." : $"No aircraft at the airfields; {up}";
            return $"{aircraft} aircraft in {squadrons} squadron{(squadrons == 1 ? "" : "s")} at {fields} airfield{(fields == 1 ? "" : "s")}"
                   + (string.IsNullOrEmpty(onGround) ? "" : $": {onGround}") + (flights > 0 ? $"; {up}" : "");
        }
    }
}

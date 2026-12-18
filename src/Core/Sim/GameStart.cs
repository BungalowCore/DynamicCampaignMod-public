using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework M1d) What the start and setup screens chose, put into a new
    // campaign right after its state and simulation are made (Game/Session/CampaignSession.Start): in Career the start taken (Sim/CareerStarts.
    // Apply: the task force or air base, the player's post, its one "You take command"); in Theatre Commander the delegation preset (F5's
    // CommandPresets). Pure, tested (StartScreensTests).
    internal static class GameStart
    {
        // Null when done, else why not (the start screen shows it; the campaign doesn't start).
        public static string Apply(CampaignSim sim, StartOptions options)
        {
            CampaignState state = sim.State;
            options ??= new StartOptions();
            if (Career.On(state))
            {
                state.CareerProgress.PromotionDays = options.PromotionDays;
                state.CareerProgress.PromotionPoints = options.PromotionPoints;
                if (options.CareerStartId == null)
                {
                    // (No start chosen (a test, a tool): the default post, as M1a gave it.)
                    state.CareerStartPending = false;
                    state.Command?.Sync(state);
                    return null;
                }
                CareerStartDefinition start = state.Definition.careerStarts?.Start(options.CareerStartId);
                if (start == null)
                    return $"No Career start '{options.CareerStartId}' in {state.Definition.name}.";
                string refused = CareerStarts.Apply(sim, start, options.CareerNation, options.CareerPick);
                if (refused != null)
                    return refused;
                state.CareerStartPending = false;
                // ((Career's setup points are not given twice.) His points at the
                // start: what the setup screen's budget had left once his force was paid, not the side's starting points on top of it.
                // ((A start chosen without points begins the campaign with 0 points.) A free
                // start, a submarine's, has no budget to have a rest of: the 0 CareerStarts.Apply gave him stands.)
                if (options.CareerPick != null && !CareerStarts.Free(start))
                    state.Points[state.PlayerSideId] = System.Math.Max(0, CareerStarts.Budget(state.Definition)
                                                                   - CareerStarts.CostOf(state.Definition, sim.Catalog, start, options.CareerNation, options.CareerPick));
                // (No commander made on the screen (a test): the default one takes the start's nation.)
                if (options.Commander == null && state.Player != null && state.Player.Nation != options.CareerNation)
                {
                    state.Player.Nation = options.CareerNation;
                    state.Player.Navy = PlayerCommander.NavyOf(state.Definition, options.CareerNation).id;
                }
                return null;
            }
            if (options.Preset is CommandPreset preset && state.Command != null)
            {
                string done = CommandPresets.Apply(state, preset);
                state.Command.Sync(state);
                if (done != null && preset != CommandPreset.AllDirect)
                    state.Tell(state.PlayerSideId, done, MessageKind.Fleet, MessageLevel.Routine);
            }
            return null;
        }
    }
}

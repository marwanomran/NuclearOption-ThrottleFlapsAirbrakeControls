using System;

namespace ThrottleFlapsAirbrakeControls
{
    /// <summary>
    /// Pure, testable logic for the deploy-control additions (flaps toggle, airbrake hold).
    /// The Unity-facing Harmony patches in Plugin.cs apply these decisions to game objects.
    /// </summary>
    public static class DeployControlLogic
    {
        // Flaps are an independent toggle. The first press latches the toggle into control of the
        // flaps; afterwards the toggle drives deployed (on) or retracted (off) regardless of the
        // landing gear state, by overriding the gear state the Burst job reads for flap surfaces.
        public static bool ToggleFlaps(bool current)
        {
            return !current;
        }

        // Override a control surface's gear state only when the flap toggle has been latched into
        // control and the surface is actually a flap. Non-flap surfaces keep vanilla behavior.
        public static bool ShouldOverrideFlapGearState(bool flapToggleLatched, bool isFlapSurface)
        {
            return flapToggleLatched && isFlapSurface;
        }

        // The toggle position decides deployed (true) versus retracted (false).
        public static bool FlapsDeployed(bool flapToggleOn)
        {
            return flapToggleOn;
        }

        // Match the game's system-report wording used for assist/radar changes.
        public static string FlapToastMessage(bool flapsDeployed)
        {
            return flapsDeployed ? "Flaps Enabled" : "Flaps Disabled";
        }

        // HighLiftDevice uses a speed/angle-of-attack target instead of ControlSurface.gearState.
        // Replace only that target when the independent flap toggle is active; otherwise preserve
        // the vanilla value exactly.
        public static float ResolveHighLiftTarget(float vanillaTarget, bool overrideActive, bool flapsDeployed)
        {
            return overrideActive ? (flapsDeployed ? 1f : 0f) : vanillaTarget;
        }

        // Airbrake deploys only while the hold input is active; releasing resumes the vanilla
        // throttle/idle logic and eases it back in.
        public static bool ShouldForceAirbrakeDeploy(bool airbrakeHeld)
        {
            return airbrakeHeld;
        }
    }
}
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.Jobs;
using UnityEngine;

namespace ThrottleFlapsAirbrakeControls
{
    [BepInPlugin("com.opencode.throttleflapsairbrakecontrols", "Throttle, Flaps & Airbrake Controls", "0.5.0")]
    public class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource log;
        private static Harmony harmony;

        private static ConfigEntry<bool> cfgEnabled;
        private static ConfigEntry<KeyCode> cfgLatchKey;
        private static ConfigEntry<bool> cfgSplitEnabled;
        private static ConfigEntry<KeyCode> cfgLeftUp;
        private static ConfigEntry<KeyCode> cfgLeftDown;
        private static ConfigEntry<KeyCode> cfgRightUp;
        private static ConfigEntry<KeyCode> cfgRightDown;
        private static ConfigEntry<float> cfgAdjustRate;
        private static ConfigEntry<bool> cfgDiagnostics;
        private static ConfigEntry<KeyCode> cfgFlapsKey;
        private static ConfigEntry<KeyCode> cfgAirbrakeKey;

        private static readonly ThrottleLatch latch = new ThrottleLatch();
        private static Aircraft latchAircraft;
        private static Aircraft splitAircraft;
        private static float leftThrottle = 0.5f;
        private static float rightThrottle = 0.5f;
        private static readonly HashSet<Aircraft> splitWarnings = new HashSet<Aircraft>();
        private static float nextDiagTime;
        private static bool flapsToggleOn;
        private static bool flapsToggleLatched;
        private static int flapOverrideCount;
        private static int highLiftOverrideCount;
        private static bool airbrakeHeld;
        private static ControlInputs airbrakeForcedInputs;
        private static float airbrakeSavedThrottle;
        private static bool airbrakeThrottleForced;

        private static FieldInfo fTurbojetAircraft;
        private static FieldInfo fTurbofanAircraft;
        private static FieldInfo fControlSurfaceAircraft;
        private static FieldInfo fControlSurfaceJobFields;
        private static FieldInfo fControlSurfaceFlap;
        private static FieldInfo fHighLiftAircraft;
        private static FieldInfo fAircraftControlSurfaces;
        private static FieldInfo fAirbrakeAircraft;
        private static FieldInfo fAirbrakeControlInputs;

        private sealed class EngineOverrideState
        {
            public ControlInputs Inputs;
            public float Original;
            public bool Applied;
        }

        private void Awake()
        {
            log = base.Logger;

            cfgEnabled = Config.Bind("Preview", "Enabled", false,
                "Master switch for this preview. Leave false for a completely inert plugin.");
            cfgLatchKey = Config.Bind("Preview", "LatchToggleKey", KeyCode.None,
                "Keyboard key that toggles holding the current throttle. None disables the latch.");
            cfgSplitEnabled = Config.Bind("Preview", "TwoEngineJetSplit", false,
                "Preview split mode. Only local aircraft with exactly two Turbojet/Turbofan engine states are affected.");
            cfgLeftUp = Config.Bind("Split Keys", "LeftUp", KeyCode.None,
                "Keyboard key that increases left-engine preview throttle while held.");
            cfgLeftDown = Config.Bind("Split Keys", "LeftDown", KeyCode.None,
                "Keyboard key that decreases left-engine preview throttle while held.");
            cfgRightUp = Config.Bind("Split Keys", "RightUp", KeyCode.None,
                "Keyboard key that increases right-engine preview throttle while held.");
            cfgRightDown = Config.Bind("Split Keys", "RightDown", KeyCode.None,
                "Keyboard key that decreases right-engine preview throttle while held.");
            cfgAdjustRate = Config.Bind("Split Keys", "AdjustRatePerSecond", ThrottleLogic.DefaultAdjustmentRate,
                "Preview throttle adjustment rate in normalized throttle units per second.");
            cfgDiagnostics = Config.Bind("Preview", "Diagnostics", false,
                "Log the live throttle, split values, and raw preview axis readings once per second. Enable only while diagnosing.");
            cfgFlapsKey = Config.Bind("Deploy Keys", "FlapsToggle", KeyCode.None,
                "Keyboard key that toggles flaps deployed/retracted on the local aircraft. None disables the keyboard fallback.");
            cfgAirbrakeKey = Config.Bind("Deploy Keys", "AirbrakeHold", KeyCode.None,
                "Keyboard key that deploys the airbrake while held on the local aircraft. None disables the keyboard fallback.");

            fTurbojetAircraft = AccessTools.Field(typeof(Turbojet), "aircraft");
            fTurbofanAircraft = AccessTools.Field(typeof(Turbofan), "aircraft");
            fControlSurfaceAircraft = AccessTools.Field(typeof(ControlSurface), "aircraft");
            fControlSurfaceJobFields = AccessTools.Field(typeof(ControlSurface), "JobFields");
            fControlSurfaceFlap = AccessTools.Field(typeof(ControlSurface), "flap");
            fHighLiftAircraft = AccessTools.Field(typeof(HighLiftDevice), "aircraft");
            fAircraftControlSurfaces = AccessTools.Field(typeof(Aircraft), "controlSurfaces");
            fAirbrakeAircraft = AccessTools.Field(typeof(Airbrake), "aircraft");
            fAirbrakeControlInputs = AccessTools.Field(typeof(Airbrake), "controlInputs");

            harmony = new Harmony("com.opencode.throttleflapsairbrakecontrols");
            try
            {
                NativeControls.Install(harmony, log, Config, cfgEnabled, cfgSplitEnabled, cfgAdjustRate);
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native controls setup failed; keyboard fallback remains available: " + ex.Message);
            }
            int patched = 0;
            try
            {
                PatchPlayerState(harmony, "UpdateState", ref patched);
                PatchPlayerState(harmony, "FixedUpdateState", ref patched);
                PatchJet(harmony, typeof(Turbojet), "TurbojetPrefix", "Turbojet", ref patched);
                PatchJet(harmony, typeof(Turbofan), "TurbofanPrefix", "Turbofan", ref patched);
                PatchDeployControls(harmony, ref patched);
            }
            catch (Exception ex)
            {
                log.LogError("Throttle, Flaps & Airbrake Controls: patch setup failed: " + ex);
            }

            log.LogInfo("Throttle, Flaps & Airbrake Controls 0.5.0: " + patched +
                " patch(es) installed. Preview is inert until Enabled=true. Use Controls options for preview switches/rate and Controls > Edit Bindings for native actions, or use the BepInEx config fallback. " +
                "Split mode is limited to local aircraft with exactly two Turbojet/Turbofan engine states; it does not handle propellers, rotors, or ducted thrust. " +
                "Deploy controls: the flaps toggle latches on first press, shows the same kind of HUD toast as vanilla system toggles, and drives flaps deployed/retracted independent of the gear; the airbrake deploys while held.");
        }

        private static void PatchPlayerState(Harmony harmony, string methodName, ref int patched)
        {
            MethodInfo target = AccessTools.Method(typeof(PilotPlayerState), methodName);
            if (target == null)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls: PilotPlayerState." + methodName + " not found.");
                return;
            }
            harmony.Patch(target,
                postfix: new HarmonyMethod(typeof(Plugin).GetMethod("PlayerStatePostfix", BindingFlags.Static | BindingFlags.NonPublic)));
            patched++;
        }

        private static void PatchJet(Harmony harmony, Type type, string prefixName, string typeName, ref int patched)
        {
            MethodInfo target = AccessTools.Method(type, "FixedUpdate");
            if (target == null)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls: " + typeName + ".FixedUpdate not found.");
                return;
            }
            harmony.Patch(target,
                prefix: new HarmonyMethod(typeof(Plugin).GetMethod(prefixName, BindingFlags.Static | BindingFlags.NonPublic)),
                postfix: new HarmonyMethod(typeof(Plugin).GetMethod("EnginePostfix", BindingFlags.Static | BindingFlags.NonPublic)),
                finalizer: new HarmonyMethod(typeof(Plugin).GetMethod("EngineFinalizer", BindingFlags.Static | BindingFlags.NonPublic)));
            patched++;
        }

        private void Update()
        {
            try
            {
                if (!cfgEnabled.Value)
                {
                    if (latch.Active)
                    {
                        latch.Reset();
                    }
                    flapsToggleOn = false;
                    flapsToggleLatched = false;
                    airbrakeHeld = false;
                    return;
                }

                Aircraft aircraft;
                if (!GameManager.GetLocalAircraft(out aircraft) || aircraft == null)
                {
                    return;
                }

                ControlInputs inputs = aircraft.GetInputs();
                if (inputs == null)
                {
                    return;
                }

                EnsureAircraftState(aircraft, inputs);

                if (NativeControls.Pressed(NativeControls.FlapsToggleAction, cfgFlapsKey.Value))
                {
                    flapsToggleOn = DeployControlLogic.ToggleFlaps(flapsToggleOn);
                    flapsToggleLatched = true;
                    ReportFlapsToast(flapsToggleOn);
                    log.LogInfo("Throttle preview flaps " + (flapsToggleOn ? "deployed (toggle on)" : "retracted (toggle off)") +
                        "; " + DescribeFlapSurfaces(aircraft));
                }
                airbrakeHeld = NativeControls.Held(NativeControls.AirbrakeAction, cfgAirbrakeKey.Value);

                if (NativeControls.Pressed(NativeControls.LatchAction, cfgLatchKey.Value))
                {
                    float value = latch.Toggle(inputs.throttle);
                    inputs.throttle = value;
                    if (cfgSplitEnabled.Value && latch.Active)
                    {
                        leftThrottle = value;
                        rightThrottle = value;
                    }
                    log.LogInfo("Throttle preview latch " + (latch.Active ? "ON at " : "OFF; raw input resumed at ") + value.ToString("0.000"));
                }

                if (cfgSplitEnabled.Value)
                {
                    AdjustSplitInputs(inputs.throttle);
                }

                inputs.throttle = latch.Apply(inputs.throttle);
                if (cfgSplitEnabled.Value && latch.Active)
                {
                    leftThrottle = latch.Value;
                    rightThrottle = latch.Value;
                }

                if (cfgDiagnostics.Value && Time.time >= nextDiagTime)
                {
                    nextDiagTime = Time.time + 1f;
                    LogDiagnostics(aircraft, inputs);
                }
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls update failed: " + ex.Message);
            }
        }

        private static void EnsureAircraftState(Aircraft aircraft, ControlInputs inputs)
        {
            if (latchAircraft != aircraft)
            {
                latch.Reset();
                latchAircraft = aircraft;
                leftThrottle = ThrottleLogic.Clamp01(inputs.throttle);
                rightThrottle = leftThrottle;
                splitAircraft = null;
            }

            if (cfgSplitEnabled.Value && splitAircraft != aircraft)
            {
                splitAircraft = aircraft;
                leftThrottle = ThrottleLogic.Clamp01(inputs.throttle);
                rightThrottle = leftThrottle;
            }
        }

        private static void AdjustSplitInputs(float sharedThrottle)
        {
            float directionLeft = NativeDirection(
                NativeControls.LeftUpAction, cfgLeftUp.Value,
                NativeControls.LeftDownAction, cfgLeftDown.Value);
            float directionRight = NativeDirection(
                NativeControls.RightUpAction, cfgRightUp.Value,
                NativeControls.RightDownAction, cfgRightDown.Value);
            bool leftAxisMapped = NativeControls.TryGetAxis(NativeControls.LeftAxisAction, out float leftAxis);
            bool rightAxisMapped = NativeControls.TryGetAxis(NativeControls.RightAxisAction, out float rightAxis);

            float rate = ThrottleLogic.ClampAdjustmentRate(cfgAdjustRate.Value);
            float amount = rate * Time.deltaTime;
            leftThrottle = ThrottleLogic.ResolveSplitValue(
                leftThrottle, directionLeft, amount, leftAxisMapped, leftAxis, sharedThrottle);
            rightThrottle = ThrottleLogic.ResolveSplitValue(
                rightThrottle, directionRight, amount, rightAxisMapped, rightAxis, sharedThrottle);
        }

        private static void LogDiagnostics(Aircraft aircraft, ControlInputs inputs)
        {
            try
            {
                int overrides = flapOverrideCount;
                int highLiftOverrides = highLiftOverrideCount;
                flapOverrideCount = 0;
                highLiftOverrideCount = 0;
                log.LogInfo("Throttle preview diagnostics: aircraft=" + aircraft.name +
                    ", latch=" + (latch.Active ? latch.Value.ToString("0.000") : "off") +
                    ", split=" + cfgSplitEnabled.Value +
                    ", flaps=" + (flapsToggleOn ? "on" : "off") +
                    (flapsToggleLatched ? ", flapOverride=" + overrides + "/s, highLiftOverride=" + highLiftOverrides + "/s" : ", flaps=latched:no") +
                    ", airbrake=" + (airbrakeHeld ? "held" : "off") +
                    ", autoHover=" + aircraft.IsAutoHoverEnabled() +
                    ", speed=" + aircraft.speed.ToString("0.0") +
                    ", yaw=" + inputs.yaw.ToString("0.000") +
                    ", shared=" + inputs.throttle.ToString("0.000") +
                    ", left=" + leftThrottle.ToString("0.000") +
                    ", right=" + rightThrottle.ToString("0.000") +
                    ", " + NativeControls.DescribeAxisState());
                LogEngineStates(aircraft);
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle preview diagnostics failed: " + ex.Message);
            }
        }

        // Use the same HUD report singleton as vanilla radar/assist toggles. The short display
        // time matches the game's action reports; a missing scene singleton is harmless between
        // loads and must not break the flap toggle.
        private static void ReportFlapsToast(bool flapsDeployed)
        {
            try
            {
                AircraftActionsReport report = SceneSingleton<AircraftActionsReport>.i;
                if (report == null)
                {
                    return;
                }
                report.ReportText(DeployControlLogic.FlapToastMessage(flapsDeployed), 5f);
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls flap toast failed: " + ex.Message);
            }
        }

        // Reports how many of the local aircraft's control surfaces are flagged as flaps. A count of
        // zero means the Burst-job gearState override has nothing to act on, which would explain
        // flaps ignoring the toggle.
        private static string DescribeFlapSurfaces(Aircraft aircraft)
        {
            try
            {
                if (aircraft == null || fAircraftControlSurfaces == null || fControlSurfaceFlap == null)
                {
                    return "flap surfaces=unknown";
                }
                List<ControlSurface> surfaces = fAircraftControlSurfaces.GetValue(aircraft) as List<ControlSurface>;
                if (surfaces == null)
                {
                    return "flap surfaces=list unavailable";
                }
                int flapCount = 0;
                foreach (ControlSurface surface in surfaces)
                {
                    if (surface != null && (bool)fControlSurfaceFlap.GetValue(surface))
                    {
                        flapCount++;
                    }
                }
                return "flap surfaces=" + flapCount + " of " + surfaces.Count + " control surfaces";
            }
            catch (Exception ex)
            {
                return "flap surfaces=error: " + ex.Message;
            }
        }

        private static float ReadFloatField(object obj, params string[] names)
        {
            foreach (string name in names)
            {
                try
                {
                    FieldInfo field = obj.GetType().GetField(name,
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (field != null && field.FieldType == typeof(float))
                    {
                        return (float)field.GetValue(obj);
                    }
                }
                catch (Exception ex)
                {
                    log.LogWarning("Throttle preview engine diagnostic read failed (" + name + "): " + ex.Message);
                }
            }
            return float.NaN;
        }

        private static string ReadRemap(object obj)
        {
            try
            {
                FieldInfo field = obj.GetType().GetField("throttleRemap",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field != null)
                {
                    Vector2 remap = (Vector2)field.GetValue(obj);
                    return remap.x.ToString("0.000") + ".." + remap.y.ToString("0.000");
                }
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle preview remap read failed: " + ex.Message);
            }
            return "?";
        }

        private static void LogEngineStates(Aircraft aircraft)
        {
            if (aircraft.engineStates == null)
            {
                return;
            }
            foreach (IEngine state in aircraft.engineStates)
            {
                if (state == null)
                {
                    continue;
                }
                float rpm = ReadFloatField(state, "rpm", "currentRPM");
                float thrust = ReadFloatField(state, "thrust", "currentThrust");
                float ratio = ReadFloatField(state, "thrustRatio", "spoolRatio");
                float splitFactor = ReadFloatField(state, "splitThrustFactor");
                float minRpm = ReadFloatField(state, "minRPM");
                float maxRpm = ReadFloatField(state, "maxRPM");
                float maxThrust = ReadFloatField(state, "maxThrust", "staticThrust");
                log.LogInfo("Throttle preview engine state: type=" + state.GetType().Name +
                    ", rpm=" + rpm.ToString("0.0") + "/" + maxRpm.ToString("0.0") +
                    ", ratio=" + ratio.ToString("0.000") +
                    ", thrust=" + thrust.ToString("0.0") + "/" + maxThrust.ToString("0.0") +
                    ", splitThrustFactor=" + splitFactor.ToString("0.000") +
                    ", remap=" + ReadRemap(state) +
                    ", minRPM=" + minRpm.ToString("0.0"));
            }
        }

        private static float NativeDirection(
            int positiveAction, KeyCode positiveKey,
            int negativeAction, KeyCode negativeKey)
        {
            bool positiveHeld = NativeControls.Held(positiveAction, positiveKey);
            bool negativeHeld = NativeControls.Held(negativeAction, negativeKey);
            if (positiveHeld == negativeHeld)
            {
                return 0f;
            }
            return positiveHeld ? 1f : -1f;
        }

        private static void PlayerStatePostfix(PilotPlayerState __instance, Pilot pilot)
        {
            try
            {
                if (!cfgEnabled.Value || pilot == null || pilot.aircraft == null ||
                    !GameManager.IsLocalAircraft(pilot.aircraft))
                {
                    return;
                }

                ControlInputs inputs = pilot.aircraft.GetInputs();
                if (inputs == null)
                {
                    return;
                }

                EnsureAircraftState(pilot.aircraft, inputs);
                inputs.throttle = latch.Apply(inputs.throttle);
                if (cfgSplitEnabled.Value && latch.Active)
                {
                    leftThrottle = latch.Value;
                    rightThrottle = latch.Value;
                }
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls player-state patch failed: " + ex.Message);
            }
        }

        private static void TurbojetPrefix(Turbojet __instance, ref EngineOverrideState __state)
        {
            __state = EnginePrefix(__instance, fTurbojetAircraft);
        }

        private static void TurbofanPrefix(Turbofan __instance, ref EngineOverrideState __state)
        {
            __state = EnginePrefix(__instance, fTurbofanAircraft);
        }

        private static EngineOverrideState EnginePrefix(MonoBehaviour engine, FieldInfo aircraftField)
        {
            try
            {
                if (!cfgEnabled.Value || !cfgSplitEnabled.Value || engine == null)
                {
                    return null;
                }

                Aircraft aircraft = aircraftField == null ? null : aircraftField.GetValue(engine) as Aircraft;
                if (aircraft == null || !GameManager.IsLocalAircraft(aircraft))
                {
                    return null;
                }

                bool isLeft;
                float value;
                if (!TryGetSplitValue(aircraft, engine, out isLeft, out value))
                {
                    return null;
                }

                ControlInputs inputs = aircraft.GetInputs();
                if (inputs == null)
                {
                    return null;
                }

                EngineOverrideState state = new EngineOverrideState
                {
                    Inputs = inputs,
                    Original = inputs.throttle,
                    Applied = true
                };
                inputs.throttle = value;
                return state;
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls engine prefix failed: " + ex.Message);
                return null;
            }
        }

        private static bool TryGetSplitValue(Aircraft aircraft, MonoBehaviour engine, out bool isLeft, out float value)
        {
            isLeft = false;
            value = 0f;

            if (aircraft.engineStates == null || aircraft.engineStates.Count != 2)
            {
                WarnUnsupported(aircraft, "expected exactly two engine states");
                return false;
            }

            List<MonoBehaviour> jets = new List<MonoBehaviour>(2);
            foreach (IEngine engineState in aircraft.engineStates)
            {
                Turbojet jet = engineState as Turbojet;
                Turbofan fan = engineState as Turbofan;
                if (jet == null && fan == null)
                {
                    WarnUnsupported(aircraft, "contains a non-jet engine state");
                    return false;
                }
                jets.Add(jet != null ? (MonoBehaviour)jet : fan);
            }

            if (jets.Count != 2)
            {
                WarnUnsupported(aircraft, "does not contain exactly two jets");
                return false;
            }

            MonoBehaviour first = jets[0];
            MonoBehaviour second = jets[1];
            if (first == null || second == null || (first != engine && second != engine))
            {
                WarnUnsupported(aircraft, "current engine is not registered");
                return false;
            }

            float firstX = aircraft.transform.InverseTransformPoint(first.transform.position).x;
            float secondX = aircraft.transform.InverseTransformPoint(second.transform.position).x;
            if (Mathf.Abs(firstX - secondX) < 0.01f)
            {
                WarnUnsupported(aircraft, "engines do not have a left/right separation");
                return false;
            }

            isLeft = engine == first ? firstX < secondX : secondX < firstX;
            value = isLeft ? leftThrottle : rightThrottle;
            return true;
        }

        private static void WarnUnsupported(Aircraft aircraft, string reason)
        {
            if (aircraft == null || splitWarnings.Contains(aircraft))
            {
                return;
            }
            splitWarnings.Add(aircraft);
            log.LogWarning("Throttle, Flaps & Airbrake Controls split mode not applied to " + aircraft.name + ": " + reason + ".");
        }

        private static void EnginePostfix(EngineOverrideState __state)
        {
            RestoreEngineOverride(__state);
        }

        private static Exception EngineFinalizer(Exception __exception, EngineOverrideState __state)
        {
            RestoreEngineOverride(__state);
            return __exception;
        }

        private static void RestoreEngineOverride(EngineOverrideState state)
        {
            if (state == null || !state.Applied || state.Inputs == null)
            {
                return;
            }
            state.Inputs.throttle = state.Original;
            state.Applied = false;
        }

        private static void PatchDeployControls(Harmony harmony, ref int patched)
        {
            PatchDeploy(harmony, typeof(ControlSurface), "UpdateJobFields", "FlapsJobFieldsPostfix", false, ref patched);
            PatchHighLift(harmony, ref patched);
            PatchDeploy(harmony, typeof(Airbrake), "Update", "AirbrakeUpdatePrefix", true, ref patched);
            PatchDeploy(harmony, typeof(Airbrake), "Update", "AirbrakeUpdatePostfix", false, ref patched);
        }

        private static void PatchDeploy(
            Harmony harmony,
            Type type,
            string methodName,
            string patchName,
            bool prefix,
            ref int patched)
        {
            try
            {
                MethodInfo target = AccessTools.Method(type, methodName);
                if (target == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls deploy controls: " + type.Name + "." + methodName + " not found.");
                    return;
                }
                MethodInfo patch = typeof(Plugin).GetMethod(patchName, BindingFlags.Static | BindingFlags.NonPublic);
                if (patch == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls deploy controls: patch method " + patchName + " not found.");
                    return;
                }
                if (prefix)
                {
                    harmony.Patch(target, prefix: new HarmonyMethod(patch));
                }
                else
                {
                    harmony.Patch(target, postfix: new HarmonyMethod(patch));
                }
                patched++;
                log.LogInfo("Throttle, Flaps & Airbrake Controls deploy controls: installed " +
                    (prefix ? "prefix" : "postfix") + " " + type.Name + "." + methodName + " -> " + patchName + ".");
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls deploy controls: " + type.Name + "." + methodName + " patch failed: " + ex.Message);
            }
        }

        private static void PatchHighLift(Harmony harmony, ref int patched)
        {
            try
            {
                MethodInfo target = AccessTools.Method(typeof(HighLiftDevice), "FixedUpdate");
                MethodInfo patch = typeof(Plugin).GetMethod("HighLiftTargetTranspiler", BindingFlags.Static | BindingFlags.NonPublic);
                if (target == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls deploy controls: HighLiftDevice.FixedUpdate not found.");
                    return;
                }
                if (patch == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls deploy controls: high-lift transpiler not found.");
                    return;
                }
                harmony.Patch(target, transpiler: new HarmonyMethod(patch));
                patched++;
                log.LogInfo("Throttle, Flaps & Airbrake Controls deploy controls: installed transpiler HighLiftDevice.FixedUpdate -> HighLiftTargetTranspiler.");
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls deploy controls: high-lift patch failed: " + ex.Message);
            }
        }

        // HighLiftDevice.FixedUpdate calculates its target from speed, angle of attack, throttle,
        // and swing-wing state. At the first use of that target in the position-easing comparison,
        // replace only the target with the independent toggle value. The original easing, wing-area
        // update, and moving-part animation then run unchanged.
        private static IEnumerable<CodeInstruction> HighLiftTargetTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo overrideMethod = typeof(Plugin).GetMethod("OverrideHighLiftTarget", BindingFlags.Static | BindingFlags.NonPublic);
            if (overrideMethod == null)
            {
                throw new InvalidOperationException("High-lift target override method not found.");
            }
            return HighLiftTranspiler.RewriteTarget(instructions, overrideMethod);
        }

        private static float OverrideHighLiftTarget(float vanillaTarget, HighLiftDevice __instance)
        {
            try
            {
                if (!cfgEnabled.Value || !flapsToggleLatched || __instance == null)
                {
                    return vanillaTarget;
                }
                Aircraft aircraft = fHighLiftAircraft == null ? null : fHighLiftAircraft.GetValue(__instance) as Aircraft;
                if (aircraft == null || !GameManager.IsLocalAircraft(aircraft))
                {
                    return vanillaTarget;
                }
                // The serialized preview parts have move/rotate disabled. Enable rotation only for
                // the latched local-aircraft override so Animate can apply the eased angle without
                // snapping zero-position endpoints over the real hinge offsets. deployedArea and the
                // wing-area model remain untouched.
                HighLiftMovingParts.ForceAnimated(__instance);
                highLiftOverrideCount++;
                return DeployControlLogic.ResolveHighLiftTarget(vanillaTarget, true, flapsToggleOn);
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls high-lift override failed: " + ex.Message);
                return vanillaTarget;
            }
        }

        // Flaps deploy through the Burst control-surface job, which only deploys a flap when its
        // gearState reads as extended. Once the toggle is latched we feed a synthetic gear state to
        // flap-flagged surfaces of the local aircraft: extended when the toggle is on (deploy) and
        // retracted when off (retract), independent of the real landing gear. This edits the
        // per-surface job-field copy only, so the real gear (indicator, physics, AoA logic) is
        // untouched. flapOverrideCount feeds the once-per-second diagnostic so we can confirm the
        // override is actually reaching flap surfaces.
        private static unsafe void FlapsJobFieldsPostfix(ControlSurface __instance)
        {
            try
            {
                if (!cfgEnabled.Value || !flapsToggleLatched || __instance == null)
                {
                    return;
                }
                Aircraft aircraft = fControlSurfaceAircraft == null ? null : fControlSurfaceAircraft.GetValue(__instance) as Aircraft;
                if (aircraft == null || !GameManager.IsLocalAircraft(aircraft))
                {
                    return;
                }
                if (fControlSurfaceJobFields == null)
                {
                    return;
                }
                object boxed = fControlSurfaceJobFields.GetValue(__instance);
                if (boxed == null)
                {
                    return;
                }
                PtrAllocation<ControlSurfaceFields> jobFields = (PtrAllocation<ControlSurfaceFields>)boxed;
                if (!jobFields.IsCreated)
                {
                    return;
                }
                ref ControlSurfaceFields fields = ref jobFields.Ref();
                if (DeployControlLogic.ShouldOverrideFlapGearState(flapsToggleLatched, fields.flap))
                {
                    fields.gearState = DeployControlLogic.FlapsDeployed(flapsToggleOn)
                        ? LandingGear.GearState.LockedExtended
                        : LandingGear.GearState.LockedRetracted;
                    flapOverrideCount++;
                }
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls flap override failed: " + ex.Message);
            }
        }

        // Vanilla deploys the airbrake only at idle throttle (controlInputs.throttle == 0) and then
        // eases openAmount toward that target at openSpeed per second. While the hold input is
        // active we temporarily read the throttle as 0 so vanilla's deploy target is 1 and
        // openAmount eases upward (the deploy animation plays); the postfix restores the real
        // throttle, and on release vanilla eases openAmount back down (retract). Prefix/original/
        // postfix run synchronously in one Update call, so nothing else observes the temporary zero.
        private static void AirbrakeUpdatePrefix(Airbrake __instance)
        {
            try
            {
                if (!cfgEnabled.Value || !DeployControlLogic.ShouldForceAirbrakeDeploy(airbrakeHeld) || __instance == null)
                {
                    return;
                }
                Aircraft aircraft = fAirbrakeAircraft == null ? null : fAirbrakeAircraft.GetValue(__instance) as Aircraft;
                if (aircraft == null || !GameManager.IsLocalAircraft(aircraft))
                {
                    return;
                }
                ControlInputs inputs = fAirbrakeControlInputs == null ? null : fAirbrakeControlInputs.GetValue(__instance) as ControlInputs;
                if (inputs == null)
                {
                    return;
                }
                airbrakeForcedInputs = inputs;
                airbrakeSavedThrottle = inputs.throttle;
                airbrakeThrottleForced = true;
                inputs.throttle = 0f;
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls airbrake override failed: " + ex.Message);
            }
        }

        private static void AirbrakeUpdatePostfix(Airbrake __instance)
        {
            try
            {
                if (!airbrakeThrottleForced || airbrakeForcedInputs == null)
                {
                    return;
                }
                airbrakeForcedInputs.throttle = airbrakeSavedThrottle;
                airbrakeForcedInputs = null;
                airbrakeThrottleForced = false;
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls airbrake restore failed: " + ex.Message);
            }
        }

        private void OnDestroy()
        {
            if (harmony != null)
            {
                harmony.UnpatchSelf();
            }
        }
    }
}

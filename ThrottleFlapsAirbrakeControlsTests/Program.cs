using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using HarmonyLib;
using ThrottleFlapsAirbrakeControls;

internal static class Program
{
    private static int Main()
    {
        try
        {
            LatchCapturesAndReappliesThrottle();
            LatchClampsCapturedValue();
            AdjustmentIsIndependentAndClamped();
            DirectAxisValuesNormalize();
            MappedAxesOverrideButtonsAndUnmappedAxesUseFallback();
            NativeCategoryModeVisibility();
            NativeRegistrationPlansExactIdsAndCollisions();
            EnginePrefixesUseVoidState();
            FlapToggleAndGearOverride();
            FlapToastMessagesMatchVanillaStyle();
            HighLiftTargetOverridesVanillaSpeed();
            HighLiftTargetIsStoredForEasing();
            HighLiftMovingPartsForceAnimated();
            AirbrakeHoldSemantics();
            DeployPatchSignatures();
            FlapToastReportsUseVanillaSingleton();
            Console.WriteLine("PASS: 15 Throttle, Flaps & Airbrake Controls logic and signature tests");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL: " + ex.Message);
            return 1;
        }
    }

    private static void LatchCapturesAndReappliesThrottle()
    {
        var latch = new ThrottleLatch();
        latch.Toggle(0.65f);
        Assert(latch.Active, "latch should be active");
        Assert(Nearly(latch.Value, 0.65f), "latch should capture 0.65");
        Assert(Nearly(latch.Apply(0.10f), 0.65f), "latched value should override raw input");
        latch.Toggle(0.10f);
        Assert(!latch.Active, "second toggle should release latch");
        Assert(Nearly(latch.Apply(0.10f), 0.10f), "released latch should pass raw input");
    }

    private static void LatchClampsCapturedValue()
    {
        var latch = new ThrottleLatch();
        latch.Toggle(1.40f);
        Assert(Nearly(latch.Value, 1.0f), "high capture should clamp to 1");
        latch.Toggle(0.5f);
        latch.Toggle(-0.20f);
        Assert(latch.Active, "low capture should activate latch");
        Assert(Nearly(latch.Value, 0.0f), "low capture should clamp to 0");
        latch.Toggle(-0.20f);
        Assert(!latch.Active, "low capture should release on second toggle");
    }

    private static void AdjustmentIsIndependentAndClamped()
    {
        float left = 0.25f;
        float right = 0.75f;
        left = ThrottleLogic.Adjust(left, 1f, 0.10f);
        Assert(Nearly(left, 0.35f), "left adjustment should not change right");
        Assert(Nearly(right, 0.75f), "right value should remain independent");
        Assert(Nearly(ThrottleLogic.Adjust(0.98f, 1f, 0.10f), 1.0f), "adjustment should clamp high");
        Assert(Nearly(ThrottleLogic.Adjust(0.02f, -1f, 0.10f), 0.0f), "adjustment should clamp low");
        Assert(Nearly(ThrottleLogic.ClampAdjustmentRate(0f), 0.01f), "rate should have a positive minimum");
        Assert(Nearly(ThrottleLogic.ClampAdjustmentRate(3f), 2.0f), "rate should have a maximum");
        Assert(Nearly(ThrottleLogic.ClampAdjustmentRate(float.NaN), 0.5f), "invalid rate should use the default");
    }

    private static void DirectAxisValuesNormalize()
    {
        MethodInfo method = typeof(ThrottleLogic).GetMethod("AxisToThrottle", BindingFlags.Public | BindingFlags.Static);
        if (method == null)
        {
            throw new InvalidOperationException("AxisToThrottle is missing");
        }

        Assert(Nearly((float)method.Invoke(null, new object[] { -1f }), 0.0f), "full negative axis should be zero throttle");
        Assert(Nearly((float)method.Invoke(null, new object[] { 0f }), 0.5f), "centered axis should be half throttle");
        Assert(Nearly((float)method.Invoke(null, new object[] { 1f }), 1.0f), "full positive axis should be full throttle");
        Assert(Nearly((float)method.Invoke(null, new object[] { -2f }), 0.0f), "axis below minimum should clamp to zero");
        Assert(Nearly((float)method.Invoke(null, new object[] { 2f }), 1.0f), "axis above maximum should clamp to full");
    }

    private static void MappedAxesOverrideButtonsAndUnmappedAxesUseFallback()
    {
        MethodInfo method = typeof(ThrottleLogic).GetMethod("ResolveSplitValue", BindingFlags.Public | BindingFlags.Static);
        if (method == null)
        {
            throw new InvalidOperationException("ResolveSplitValue is missing");
        }

        float fallback = (float)method.Invoke(null, new object[] { 0.25f, 1f, 0.10f, false, 0f, 0.7f });
        Assert(Nearly(fallback, 0.35f), "unmapped axis should retain button adjustment");

        float idle = (float)method.Invoke(null, new object[] { 0.25f, 0f, 0.10f, false, 0f, 0.7f });
        Assert(Nearly(idle, 0.7f), "unmapped idle engine should follow the shared throttle instead of freezing");

        float centered = (float)method.Invoke(null, new object[] { 0.25f, 1f, 0.10f, true, 0f, 0.7f });
        Assert(Nearly(centered, 0.5f), "mapped centered axis should override button adjustment");
        float left = (float)method.Invoke(null, new object[] { 0.25f, 0f, 0.10f, true, -0.5f, 0.7f });
        float right = (float)method.Invoke(null, new object[] { 0.75f, 0f, 0.10f, true, 0.5f, 0.7f });
        Assert(Nearly(left, 0.25f) && Nearly(right, 0.75f), "left and right axes should resolve independently");

        // Regression: the raw axis is normalized exactly once. Idle must reach 0,
        // not 0.5 (double normalization pinned idle engines to half throttle).
        float idleAxis = (float)method.Invoke(null, new object[] { 0.5f, 0f, 0.10f, true, -1f, 0.7f });
        Assert(Nearly(idleAxis, 0.0f), "mapped idle raw axis should resolve to zero throttle");
        float maxAxis = (float)method.Invoke(null, new object[] { 0.5f, 0f, 0.10f, true, 1f, 0.7f });
        Assert(Nearly(maxAxis, 1.0f), "mapped full raw axis should resolve to full throttle");
    }

    private static void NativeCategoryModeVisibility()
    {
        Assert(NativeRegistrationLogic.CategoryModeShowsAction(0, true, true, true),
            "category mode should show a user-assignable action in its category");
        Assert(!NativeRegistrationLogic.CategoryModeShowsAction(1, true, true, true),
            "individual mode should not use category visibility");
        Assert(!NativeRegistrationLogic.CategoryModeShowsAction(0, false, true, true),
            "non-user-assignable action should remain hidden");
        Assert(!NativeRegistrationLogic.CategoryModeShowsAction(0, true, false, true),
            "non-user-assignable category should remain hidden");
        Assert(!NativeRegistrationLogic.CategoryModeShowsAction(0, true, true, false),
            "action missing from the category map should remain hidden");
    }

    private static void NativeRegistrationPlansExactIdsAndCollisions()
    {
        int[] desired = { 9400, 9401, 9402, 9403, 9404 };
        string[] names =
        {
            "ThrottlePreview_Latch", "ThrottlePreview_LeftUp", "ThrottlePreview_LeftDown",
            "ThrottlePreview_RightUp", "ThrottlePreview_RightDown"
        };

        int[] planned = NativeRegistrationLogic.PlanActionIds(
            desired, names, new[] { 4 }, new[] { "Throttle" });
        for (int i = 0; i < desired.Length; i++)
        {
            Assert(planned[i] == desired[i], "planned action should use exact desired ID " + desired[i]);
        }

        int[] collision = NativeRegistrationLogic.PlanActionIds(
            desired, names, new[] { 4, 9401 }, new[] { "Throttle", "AnotherMod_Action" });
        Assert(collision[0] == 9400, "unrelated collision should not block latch");
        Assert(collision[1] == -1, "occupied desired ID should disable only that action");
        Assert(collision[2] == 9402 && collision[3] == 9403 && collision[4] == 9404,
            "later actions should remain available after a collision");

        int[] existing = NativeRegistrationLogic.PlanActionIds(
            desired, names, new[] { 4, 9400 }, new[] { "Throttle", "ThrottlePreview_Latch" });
        Assert(existing[0] == 9400, "existing named action should be reused idempotently");
        Assert(existing[1] == 9401, "existing action should not reserve another desired ID");
        Assert(NativeRegistrationLogic.CanRegisterBeforeInit(false), "pre-init registration should be allowed");
        Assert(!NativeRegistrationLogic.CanRegisterBeforeInit(true), "post-init registration should be blocked");
    }

    private static void EnginePrefixesUseVoidState()
    {
        string pluginPath = Environment.GetEnvironmentVariable("THROTTLE_PREVIEW_DLL");
        if (string.IsNullOrEmpty(pluginPath))
        {
            pluginPath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                @"..\..\..\..\ThrottleFlapsAirbrakeControls\bin\Debug\netstandard2.1\ThrottleFlapsAirbrakeControls.dll"));
        }
        Assert(File.Exists(pluginPath), "plugin DLL not found: " + pluginPath);

        bool turbojetChecked = false;
        bool turbofanChecked = false;
        using (var stream = File.OpenRead(pluginPath))
        using (var pe = new PEReader(stream))
        {
            MetadataReader metadata = pe.GetMetadataReader();
            foreach (TypeDefinitionHandle typeHandle in metadata.TypeDefinitions)
            {
                TypeDefinition type = metadata.GetTypeDefinition(typeHandle);
                if (metadata.GetString(type.Name) != "Plugin")
                {
                    continue;
                }
                foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
                {
                    MethodDefinition method = metadata.GetMethodDefinition(methodHandle);
                    string name = metadata.GetString(method.Name);
                    if (name != "TurbojetPrefix" && name != "TurbofanPrefix")
                    {
                        continue;
                    }

                    BlobReader signature = metadata.GetBlobReader(method.Signature);
                    signature.ReadByte(); // calling convention
                    signature.ReadCompressedInteger(); // parameter count
                    byte returnType = signature.ReadByte();
                    Assert(returnType == 0x01, name + " must return void (element type 0x01)");
                    turbojetChecked |= name == "TurbojetPrefix";
                    turbofanChecked |= name == "TurbofanPrefix";
                }
            }
        }
        Assert(turbojetChecked && turbofanChecked, "both engine prefix methods should be present");
    }

    private static void FlapToggleAndGearOverride()
    {
        Assert(DeployControlLogic.ToggleFlaps(false), "retracted flaps should toggle to deployed");
        Assert(!DeployControlLogic.ToggleFlaps(true), "deployed flaps should toggle to retracted");
        Assert(DeployControlLogic.ShouldOverrideFlapGearState(true, true),
            "latched toggle with a flap surface should override the gear state");
        Assert(!DeployControlLogic.ShouldOverrideFlapGearState(false, true),
            "unlatched toggle should leave the gear state alone");
        Assert(!DeployControlLogic.ShouldOverrideFlapGearState(true, false),
            "non-flap control surfaces should not be overridden");
        Assert(DeployControlLogic.FlapsDeployed(true), "toggle on should mean deployed");
        Assert(!DeployControlLogic.FlapsDeployed(false), "toggle off should mean retracted");
    }

    private static void FlapToastMessagesMatchVanillaStyle()
    {
        MethodInfo method = typeof(DeployControlLogic).GetMethod("FlapToastMessage", BindingFlags.Public | BindingFlags.Static);
        Assert(method != null, "flap toast message resolver should be present");

        Assert((string)method.Invoke(null, new object[] { true }) == "Flaps Enabled",
            "enabled flaps should report with the game's Enabled wording");
        Assert((string)method.Invoke(null, new object[] { false }) == "Flaps Disabled",
            "retracted flaps should report with the game's Disabled wording");
    }

    private static void HighLiftTargetOverridesVanillaSpeed()
    {
        MethodInfo method = typeof(DeployControlLogic).GetMethod("ResolveHighLiftTarget", BindingFlags.Public | BindingFlags.Static);
        Assert(method != null, "high-lift target resolver should be present");

        Assert(Nearly((float)method.Invoke(null, new object[] { 0.25f, false, true }), 0.25f),
            "unlatched high-lift devices should retain vanilla speed-dependent deployment");
        Assert(Nearly((float)method.Invoke(null, new object[] { 0.25f, true, true }), 1.0f),
            "latched deployed toggle should force full high-lift deployment");
        Assert(Nearly((float)method.Invoke(null, new object[] { 0.75f, true, false }), 0.0f),
            "latched retracted toggle should force full high-lift retraction");
    }

    private static void HighLiftTargetIsStoredForEasing()
    {
        Type transpilerType = typeof(Program).Assembly.GetType("ThrottleFlapsAirbrakeControls.HighLiftTranspiler");
        Assert(transpilerType != null, "HighLiftTranspiler should be present");
        MethodInfo rewrite = transpilerType.GetMethod("RewriteTarget", BindingFlags.Public | BindingFlags.Static);
        Assert(rewrite != null, "HighLiftTranspiler.RewriteTarget should be present");

        FieldInfo position = typeof(IlFixture).GetField("position");
        MethodInfo abs = typeof(IlFixture).GetMethod("Abs");
        MethodInfo overrideMethod = typeof(Program).GetMethod("OverrideForIlTest", BindingFlags.NonPublic | BindingFlags.Static);
        var instructions = new List<CodeInstruction>
        {
            new CodeInstruction(OpCodes.Ldloc_0),
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldfld, position),
            new CodeInstruction(OpCodes.Sub),
            new CodeInstruction(OpCodes.Call, abs),
            // The easing later reloads local 0; it must observe the overridden target too.
            new CodeInstruction(OpCodes.Ldloc_0),
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldfld, position),
            new CodeInstruction(OpCodes.Sub)
        };

        var rewritten = (List<CodeInstruction>)rewrite.Invoke(null, new object[] { instructions, overrideMethod });
        int callIndex = rewritten.FindIndex(instruction => instruction.opcode == OpCodes.Call && object.ReferenceEquals(instruction.operand, overrideMethod));
        Assert(callIndex >= 0, "the override call should be inserted");
        Assert(callIndex + 2 < rewritten.Count && rewritten[callIndex + 1].opcode == OpCodes.Dup &&
            rewritten[callIndex + 2].opcode == OpCodes.Stloc_0,
            "the override must be duplicated and stored so the comparison retains its value");
        int easingIndex = rewritten.FindIndex(callIndex + 3, instruction => instruction.opcode == OpCodes.Ldloc_0);
        Assert(easingIndex > callIndex + 2, "the easing must reload the stored local after the override");
    }

    private static float OverrideForIlTest(float value, object instance)
    {
        return 1f;
    }

    private sealed class IlFixture
    {
        public float position = 1f;

        public static float Abs(float value)
        {
            return value;
        }
    }

    private static void HighLiftMovingPartsForceAnimated()
    {
        Type movingPartsType = typeof(Program).Assembly.GetType("ThrottleFlapsAirbrakeControls.HighLiftMovingParts");
        Assert(movingPartsType != null, "HighLiftMovingParts should be present");
        MethodInfo force = movingPartsType.GetMethod("ForceAnimated", BindingFlags.Public | BindingFlags.Static);
        Assert(force != null, "HighLiftMovingParts.ForceAnimated should be present");

        var fixture = new MovingPartsFixture();
        int count = (int)force.Invoke(null, new object[] { fixture });
        Assert(count == 2, "both serialized moving parts should be processed");
        Assert(!fixture.PartMove(0) && fixture.PartRotate(0) && !fixture.PartMove(1) && fixture.PartRotate(1),
            "rotation should be enabled without forcing position animation over zero serialized endpoints");
    }

    private sealed class MovingPartsFixture
    {
        private readonly MovingPart[] movingParts = { new MovingPart(), new MovingPart() };

        public bool PartMove(int index)
        {
            return movingParts[index].MoveEnabled;
        }

        public bool PartRotate(int index)
        {
            return movingParts[index].RotateEnabled;
        }

        private sealed class MovingPart
        {
            private bool move = false;
            private bool rotate = false;

            public bool MoveEnabled
            {
                get { return move; }
            }

            public bool RotateEnabled
            {
                get { return rotate; }
            }
        }
    }

    private static void AirbrakeHoldSemantics()
    {
        Assert(DeployControlLogic.ShouldForceAirbrakeDeploy(true), "held airbrake input should deploy");
        Assert(!DeployControlLogic.ShouldForceAirbrakeDeploy(false), "released airbrake input should not deploy");
    }

    private static void FlapToastReportsUseVanillaSingleton()
    {
        string pluginPath = Environment.GetEnvironmentVariable("THROTTLE_PREVIEW_DLL");
        if (string.IsNullOrEmpty(pluginPath))
        {
            pluginPath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                @"..\..\..\..\ThrottleFlapsAirbrakeControls\bin\Debug\netstandard2.1\ThrottleFlapsAirbrakeControls.dll"));
        }
        Assert(File.Exists(pluginPath), "plugin DLL not found: " + pluginPath);

        bool reportMethodFound = false;
        using (var stream = File.OpenRead(pluginPath))
        using (var pe = new PEReader(stream))
        {
            MetadataReader metadata = pe.GetMetadataReader();
            foreach (TypeDefinitionHandle typeHandle in metadata.TypeDefinitions)
            {
                TypeDefinition type = metadata.GetTypeDefinition(typeHandle);
                if (metadata.GetString(type.Name) != "Plugin")
                {
                    continue;
                }
                foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
                {
                    MethodDefinition method = metadata.GetMethodDefinition(methodHandle);
                    if (metadata.GetString(method.Name) != "ReportFlapsToast")
                    {
                        continue;
                    }
                    BlobReader signature = metadata.GetBlobReader(method.Signature);
                    signature.ReadByte(); // calling convention
                    signature.ReadCompressedInteger(); // parameter count
                    Assert(signature.ReadByte() == 0x01, "ReportFlapsToast must return void");
                    reportMethodFound = true;
                }
            }
        }
        Assert(reportMethodFound, "flap toggle should route its report through the vanilla toast reporter");
    }

    private static void DeployPatchSignatures()
    {
        string pluginPath = Environment.GetEnvironmentVariable("THROTTLE_PREVIEW_DLL");
        if (string.IsNullOrEmpty(pluginPath))
        {
            pluginPath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                @"..\..\..\..\ThrottleFlapsAirbrakeControls\bin\Debug\netstandard2.1\ThrottleFlapsAirbrakeControls.dll"));
        }
        Assert(File.Exists(pluginPath), "plugin DLL not found: " + pluginPath);

        var returns = new System.Collections.Generic.Dictionary<string, int>();
        using (var stream = File.OpenRead(pluginPath))
        using (var pe = new PEReader(stream))
        {
            MetadataReader metadata = pe.GetMetadataReader();
            foreach (TypeDefinitionHandle typeHandle in metadata.TypeDefinitions)
            {
                TypeDefinition type = metadata.GetTypeDefinition(typeHandle);
                if (metadata.GetString(type.Name) != "Plugin")
                {
                    continue;
                }
                foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
                {
                    MethodDefinition method = metadata.GetMethodDefinition(methodHandle);
                    string name = metadata.GetString(method.Name);
                    if (name != "FlapsJobFieldsPostfix" && name != "AirbrakeUpdatePrefix" && name != "AirbrakeUpdatePostfix" &&
                        name != "HighLiftTargetTranspiler" && name != "OverrideHighLiftTarget")
                    {
                        continue;
                    }
                    BlobReader signature = metadata.GetBlobReader(method.Signature);
                    signature.ReadByte(); // calling convention
                    signature.ReadCompressedInteger(); // parameter count
                    returns[name] = signature.ReadByte(); // return element type
                }
            }
        }
        Assert(returns.ContainsKey("FlapsJobFieldsPostfix"), "flaps gearState postfix should be present");
        Assert(returns.ContainsKey("AirbrakeUpdatePrefix"), "airbrake deploy prefix should be present");
        Assert(returns.ContainsKey("AirbrakeUpdatePostfix"), "airbrake throttle-restore postfix should be present");
        Assert(returns.ContainsKey("HighLiftTargetTranspiler"), "high-lift target transpiler should be present");
        Assert(returns.ContainsKey("OverrideHighLiftTarget"), "high-lift target override should be present");
        Assert(returns["OverrideHighLiftTarget"] == 0x0c, "high-lift target override should return float (element type 0x0c)");
        foreach (var pair in returns)
        {
            if (pair.Key != "HighLiftTargetTranspiler" && pair.Key != "OverrideHighLiftTarget")
            {
                Assert(pair.Value == 0x01, pair.Key + " must return void (element type 0x01)");
            }
        }
    }

    private static bool Nearly(float actual, float expected)
    {
        return Math.Abs(actual - expected) < 0.0001f;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace ThrottleFlapsAirbrakeControls
{
    /// <summary>
    /// Rewrites the high-lift target easing sequence without depending on Unity types.
    /// </summary>
    public static class HighLiftTranspiler
    {
        public static List<CodeInstruction> RewriteTarget(
            IEnumerable<CodeInstruction> instructions,
            MethodInfo overrideMethod)
        {
            if (instructions == null)
            {
                throw new ArgumentNullException("instructions");
            }
            if (overrideMethod == null)
            {
                throw new ArgumentNullException("overrideMethod");
            }

            List<CodeInstruction> codes = new List<CodeInstruction>(instructions);
            for (int i = 0; i + 4 < codes.Count; i++)
            {
                FieldInfo positionField = codes[i + 2].operand as FieldInfo;
                MethodInfo absMethod = codes[i + 4].operand as MethodInfo;
                if (codes[i].opcode != OpCodes.Ldloc_0 ||
                    codes[i + 1].opcode != OpCodes.Ldarg_0 ||
                    codes[i + 2].opcode != OpCodes.Ldfld ||
                    positionField == null || positionField.Name != "position" ||
                    codes[i + 3].opcode != OpCodes.Sub ||
                    codes[i + 4].opcode != OpCodes.Call ||
                    absMethod == null || absMethod.Name != "Abs")
                {
                    continue;
                }

                // The original ldloc.0 remains in place. The helper consumes that vanilla
                // target and the instance, then returns the replacement target. Duplicate the
                // replacement before storing it: the comparison still needs a value on the
                // stack, while the later easing ldloc.0 reads the stored replacement.
                codes.Insert(i + 1, new CodeInstruction(OpCodes.Ldarg_0));
                codes.Insert(i + 2, new CodeInstruction(OpCodes.Call, overrideMethod));
                codes.Insert(i + 3, new CodeInstruction(OpCodes.Dup));
                codes.Insert(i + 4, new CodeInstruction(OpCodes.Stloc_0));
                return codes;
            }

            throw new InvalidOperationException("Could not find HighLiftDevice target-easing instruction sequence.");
        }
    }
}

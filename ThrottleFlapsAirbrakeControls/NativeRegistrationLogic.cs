using System;
using System.Collections.Generic;

namespace ThrottleFlapsAirbrakeControls
{
    public static class NativeRegistrationLogic
    {
        public const int ActionCategoryMode = 0;

        public static bool UsesAxis(int actionIndex)
        {
            // Action order: latch, four up/down buttons, left axis, right axis, flaps toggle, airbrake.
            // Only the two throttle axes (indices 5 and 6) are axis-type; the rest are buttons.
            return actionIndex == 5 || actionIndex == 6;
        }

        public static bool CategoryModeShowsAction(
            int actionListMode,
            bool actionUserAssignable,
            bool categoryUserAssignable,
            bool actionInCategoryMap)
        {
            return actionListMode == ActionCategoryMode &&
                actionUserAssignable && categoryUserAssignable && actionInCategoryMap;
        }

        public static bool CanRegisterBeforeInit(bool isReady)
        {
            return !isReady;
        }

        public static int[] PlanActionIds(
            int[] desiredIds,
            string[] actionNames,
            int[] existingIds,
            string[] existingNames)
        {
            if (desiredIds == null)
            {
                throw new ArgumentNullException("desiredIds");
            }
            if (actionNames == null || actionNames.Length != desiredIds.Length)
            {
                throw new ArgumentException("actionNames must match desiredIds.", "actionNames");
            }

            int existingCount = existingIds == null ? 0 : existingIds.Length;
            var usedIds = new List<int>(existingCount);
            var usedNames = new List<string>(existingCount);
            for (int i = 0; i < existingCount; i++)
            {
                usedIds.Add(existingIds[i]);
                usedNames.Add(existingNames != null && i < existingNames.Length ? existingNames[i] : null);
            }

            var result = new int[desiredIds.Length];
            for (int i = 0; i < desiredIds.Length; i++)
            {
                int existingIndex = usedNames.FindIndex(
                    delegate(string name)
                    {
                        return string.Equals(name, actionNames[i], StringComparison.OrdinalIgnoreCase);
                    });
                if (existingIndex >= 0)
                {
                    result[i] = usedIds[existingIndex];
                    continue;
                }

                int desiredId = desiredIds[i];
                if (usedIds.Contains(desiredId))
                {
                    result[i] = -1;
                    continue;
                }

                result[i] = desiredId;
                usedIds.Add(desiredId);
                usedNames.Add(actionNames[i]);
            }
            return result;
        }
    }
}

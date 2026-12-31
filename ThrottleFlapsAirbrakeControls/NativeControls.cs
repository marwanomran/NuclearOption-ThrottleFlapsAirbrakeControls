using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Rewired;
using Rewired.Data;
using Rewired.Data.Mapping;
using Rewired.UI.ControlMapper;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using NuclearOption.MissionEditorScripts;

namespace ThrottleFlapsAirbrakeControls
{
    internal static class NativeControls
    {
        internal const int LatchAction = 0;
        internal const int LeftUpAction = 1;
        internal const int LeftDownAction = 2;
        internal const int RightUpAction = 3;
        internal const int RightDownAction = 4;
        internal const int LeftAxisAction = 5;
        internal const int RightAxisAction = 6;
        internal const int FlapsToggleAction = 7;
        internal const int AirbrakeAction = 8;

        private static readonly string[] ActionNames =
        {
            "ThrottlePreview_Latch",
            "ThrottlePreview_LeftUp",
            "ThrottlePreview_LeftDown",
            "ThrottlePreview_RightUp",
            "ThrottlePreview_RightDown",
            "ThrottlePreview_LeftAxis",
            "ThrottlePreview_RightAxis",
            "ThrottlePreview_FlapsToggle",
            "ThrottlePreview_Airbrake"
        };

        private static readonly string[] ActionLabels =
        {
            "Throttle Preview: Toggle Latch",
            "Throttle Preview: Left Engine Up",
            "Throttle Preview: Left Engine Down",
            "Throttle Preview: Right Engine Up",
            "Throttle Preview: Right Engine Down",
            "Throttle Preview: Left Engine Axis",
            "Throttle Preview: Right Engine Axis",
            "Flaps: Toggle Deploy/Retract",
            "Airbrake: Hold to Deploy"
        };

        // Deliberately separate from the Huntsmen 9241-9253 block.
        private static readonly int[] DesiredIds = { 9400, 9401, 9402, 9403, 9404, 9405, 9406, 9407, 9408 };
        private static readonly int[] ResolvedIds = { -1, -1, -1, -1, -1, -1, -1, -1, -1 };
        private static bool nativeReadFailed;
        private static bool nativeAxisReadFailed;

        private static ManualLogSource log;
        private static ConfigFile config;
        private static ConfigEntry<bool> enabledSetting;
        private static ConfigEntry<bool> splitSetting;
        private static ConfigEntry<float> adjustRateSetting;
        private static Toggle enabledRow;
        private static Toggle splitRow;
        private static Slider adjustRateRow;

        internal static void Install(
            Harmony harmony,
            ManualLogSource logger,
            ConfigFile configFile,
            ConfigEntry<bool> enabled,
            ConfigEntry<bool> split,
            ConfigEntry<float> adjustRate)
        {
            log = logger;
            config = configFile;
            enabledSetting = enabled;
            splitSetting = split;
            adjustRateSetting = adjustRate;

            // Rewired must be modified before its Awake method copies the serialized data.
            Patch(harmony, typeof(InputManager_Base), "Awake", "RegisterActions", true, null);
            // These hooks only report what ControlMapper will enumerate; they do not alter mappings.
            Patch(harmony, typeof(ControlMapper), "Initialize", "DiagnoseMappingSets", false, null);
            Patch(harmony, typeof(ControlMapper), "Open", "DiagnoseMappingSets", false, new[] { typeof(bool) });
            Patch(harmony, typeof(ControlsMenu), "Start", "ControlsMenuStart", false, null);
            Patch(harmony, typeof(ControlsMenu), "InitializeStates", "ControlsMenuInitializeStates", false, null);
            Patch(harmony, typeof(ControlsMenu), "SavePlayerSettings", "ControlsMenuSave", false, null);
            Patch(harmony, typeof(ControlsMenu), "ResetSlidersToggles", "ControlsMenuReset", false, null);
        }

        private static void Patch(
            Harmony harmony,
            Type type,
            string methodName,
            string patchName,
            bool prefix,
            Type[] parameters)
        {
            try
            {
                MethodInfo target = parameters == null
                    ? AccessTools.Method(type, methodName)
                    : AccessTools.Method(type, methodName, parameters);
                if (target == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls native controls: " + type.Name + "." + methodName + " not found.");
                    return;
                }

                MethodInfo patch = typeof(NativeControls).GetMethod(patchName, BindingFlags.Static | BindingFlags.NonPublic);
                if (patch == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls native controls: patch method " + patchName + " not found.");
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
                log.LogInfo("Throttle, Flaps & Airbrake Controls native controls: installed " +
                    (prefix ? "prefix" : "postfix") + " " + type.Name + "." + methodName +
                    " -> " + patchName + ".");
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native controls: " + type.Name + "." + methodName + " patch failed: " + ex.Message);
            }
        }

        private static void RegisterActions(InputManager_Base __instance)
        {
            try
            {
                if (__instance == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls native registration: InputManager_Base instance was null.");
                    return;
                }
                if (!NativeRegistrationLogic.CanRegisterBeforeInit(ReInput.isReady))
                {
                    log.LogInfo("Throttle, Flaps & Airbrake Controls native registration: skipped because Rewired is already initialized.");
                    return;
                }

                for (int i = 0; i < ResolvedIds.Length; i++)
                {
                    ResolvedIds[i] = -1;
                }

                UserData data = __instance.userData;
                if (data == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls native registration: userData was null; keyboard fallback remains available.");
                    return;
                }

                // These are the serialized pre-initialization lists, not Rewired's post-init copies.
                FieldInfo actionsField = AccessTools.Field(typeof(UserData), "actions");
                FieldInfo categoriesField = AccessTools.Field(typeof(UserData), "actionCategories");
                FieldInfo categoryMapField = AccessTools.Field(typeof(UserData), "actionCategoryMap");
                List<InputAction> actions = actionsField == null ? null : actionsField.GetValue(data) as List<InputAction>;
                List<InputActionCategory> categories = categoriesField == null ? null : categoriesField.GetValue(data) as List<InputActionCategory>;
                ActionCategoryMap categoryMap = categoryMapField == null ? null : categoryMapField.GetValue(data) as ActionCategoryMap;
                if (actions == null || categories == null || categoryMap == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls native registration: serialized Rewired data is unavailable (actions=" +
                        (actions != null) + ", categories=" + (categories != null) + ", categoryMap=" + (categoryMap != null) + ").");
                    return;
                }

                InputAction anchor = FindAction(actions, "Throttle") ?? FindAction(actions, "Night Vis");
                if (anchor == null)
                {
                    foreach (InputAction action in actions)
                    {
                        if (action != null)
                        {
                            anchor = action;
                            break;
                        }
                    }
                }
                if (anchor == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls native registration: no action anchor was found.");
                    return;
                }

                // NoWingmen uses Gameplay. Fall back to the anchor's category if necessary.
                InputCategory category = FindCategory(categories, "Gameplay");
                if (!IsUsableCategory(category, categoryMap))
                {
                    category = FindCategoryById(categories, anchor.categoryId);
                }
                if (!IsUsableCategory(category, categoryMap))
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls native registration: no user-assignable category with a category-map entry was found; keyboard fallback remains available.");
                    return;
                }

                log.LogInfo("Throttle, Flaps & Airbrake Controls native registration: pre-init raw actions=" + actions.Count +
                    ", categories=" + categories.Count + ", anchor=" + anchor.name + "(" + anchor.id +
                    "), selected category=" + category.name + "(" + category.id + ") userAssignable=" + category.userAssignable +
                    ", categoryMapEntry=" + (categoryMap.IndexOfCategory(category.id) >= 0));
                log.LogInfo("Throttle, Flaps & Airbrake Controls native registration: category map before=" +
                    string.Join(",", categoryMap.ActionIdsInCategory(category.id)));

                var existingIds = new List<int>(actions.Count);
                var existingNames = new List<string>(actions.Count);
                foreach (InputAction action in actions)
                {
                    if (action != null)
                    {
                        existingIds.Add(action.id);
                        existingNames.Add(action.name);
                    }
                }
                int[] plannedIds = NativeRegistrationLogic.PlanActionIds(
                    DesiredIds, ActionNames, existingIds.ToArray(), existingNames.ToArray());

                for (int i = 0; i < ActionNames.Length; i++)
                {
                    InputAction existing = FindAction(actions, ActionNames[i]);
                    if (existing != null)
                    {
                        ResolvedIds[i] = existing.id;
                        log.LogInfo("Throttle, Flaps & Airbrake Controls native registration: reusing " + ActionNames[i] +
                            " with existing id=" + existing.id + " category=" + existing.categoryId);
                        if (existing.categoryId == category.id && categoryMap.IndexOfAction(category.id, existing.id) < 0)
                        {
                            bool added = categoryMap.AddAction(category.id, existing.id);
                            log.LogInfo("Throttle, Flaps & Airbrake Controls native registration: category-map repair for " +
                                ActionNames[i] + " added=" + added);
                        }
                        continue;
                    }

                    int actionId = plannedIds[i];
                    if (actionId < 0)
                    {
                        log.LogWarning("Throttle, Flaps & Airbrake Controls native action ID collision at " + DesiredIds[i] +
                            "; only " + ActionNames[i] + " is disabled and its keyboard fallback remains available.");
                        continue;
                    }

                    InputAction created = new InputAction();
                    InputActionType actionType = NativeRegistrationLogic.UsesAxis(i)
                        ? InputActionType.Axis
                        : InputActionType.Button;
                    try
                    {
                        SetField(created, "_id", actionId);
                        SetField(created, "_name", ActionNames[i]);
                        SetField(created, "_descriptiveName", ActionLabels[i]);
                        SetField(created, "_positiveDescriptiveName", ActionLabels[i]);
                        SetField(created, "_negativeDescriptiveName", ActionLabels[i]);
                        SetField(created, "_type", actionType);
                        SetField(created, "_userAssignable", true);
                        SetField(created, "_behaviorId", anchor.behaviorId);
                        SetField(created, "_categoryId", category.id);

                        actions.Add(created);
                        if (!categoryMap.AddAction(category.id, actionId))
                        {
                            actions.Remove(created);
                            log.LogWarning("Throttle, Flaps & Airbrake Controls native registration: category-map insertion failed for " +
                                ActionNames[i] + "; keyboard fallback remains available.");
                            continue;
                        }
                        ResolvedIds[i] = actionId;
                        log.LogInfo("Throttle, Flaps & Airbrake Controls native registration: created " + ActionNames[i] +
                            " id=" + actionId + " type=" + actionType + " userAssignable=True category=" + category.id);
                    }
                    catch (Exception ex)
                    {
                        if (actions.Contains(created))
                        {
                            actions.Remove(created);
                        }
                        log.LogWarning("Throttle, Flaps & Airbrake Controls native registration: could not create " + ActionNames[i] +
                            "; keyboard fallback remains available: " + ex.Message);
                    }
                }

                log.LogInfo("Throttle, Flaps & Airbrake Controls native registration: complete ids=" +
                    string.Join(",", ResolvedIds) + ", rawActions=" + actions.Count +
                    ", categoryMapAfter=" + string.Join(",", categoryMap.ActionIdsInCategory(category.id)));
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native action registration failed; keyboard fallback remains available: " + ex);
            }
        }

        private static InputAction FindAction(List<InputAction> actions, string name)
        {
            foreach (InputAction action in actions)
            {
                if (action != null && string.Equals(action.name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return action;
                }
            }
            return null;
        }

        private static InputCategory FindCategory(List<InputActionCategory> categories, string name)
        {
            foreach (InputActionCategory category in categories)
            {
                if (category != null && string.Equals(category.name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return category;
                }
            }
            return null;
        }

        private static InputCategory FindCategoryById(List<InputActionCategory> categories, int id)
        {
            foreach (InputActionCategory category in categories)
            {
                if (category != null && category.id == id)
                {
                    return category;
                }
            }
            return null;
        }

        private static bool IsUsableCategory(InputCategory category, ActionCategoryMap categoryMap)
        {
            return category != null && category.userAssignable && categoryMap.IndexOfCategory(category.id) >= 0;
        }

        private static void SetField(InputAction action, string fieldName, object value)
        {
            FieldInfo field = AccessTools.Field(action.GetType(), fieldName);
            if (field == null)
            {
                throw new MissingFieldException(action.GetType().FullName, fieldName);
            }
            field.SetValue(action, value);
        }

        private static void DiagnoseMappingSets(ControlMapper __instance)
        {
            try
            {
                if (__instance == null)
                {
                    return;
                }
                FieldInfo mappingSetsField = AccessTools.Field(typeof(ControlMapper), "_mappingSets");
                Array mappingSets = mappingSetsField == null ? null : mappingSetsField.GetValue(__instance) as Array;
                if (mappingSets == null)
                {
                    log.LogInfo("Throttle, Flaps & Airbrake Controls native mapping diagnostic: _mappingSets is unavailable.");
                    return;
                }

                log.LogInfo("Throttle, Flaps & Airbrake Controls native mapping diagnostic: mappingSets=" + mappingSets.Length);
                for (int i = 0; i < mappingSets.Length; i++)
                {
                    object mappingSet = mappingSets.GetValue(i);
                    if (mappingSet == null)
                    {
                        continue;
                    }
                    Type setType = mappingSet.GetType();
                    int mapCategoryId = ReadInt(AccessTools.Field(setType, "_mapCategoryId"), mappingSet, -1);
                    int mode = ReadInt(AccessTools.Field(setType, "_actionListMode"), mappingSet, -1);
                    int[] categoryIds = ReadIntArray(AccessTools.Field(setType, "_actionCategoryIds"), mappingSet);
                    int[] actionIds = ReadIntArray(AccessTools.Field(setType, "_actionIds"), mappingSet);
                    log.LogInfo("Throttle, Flaps & Airbrake Controls native mapping diagnostic: set=" + i +
                        " mapCategory=" + mapCategoryId + " mode=" + mode +
                        " categories=[" + string.Join(",", categoryIds) + "] actions=[" + string.Join(",", actionIds) + "]");

                    if (mode != NativeRegistrationLogic.ActionCategoryMode || !ReInput.isReady || ReInput.mapping == null)
                    {
                        continue;
                    }
                    foreach (int categoryId in categoryIds)
                    {
                        InputCategory actionCategory = ReInput.mapping.GetActionCategory(categoryId);
                        bool categoryUserAssignable = actionCategory != null && actionCategory.userAssignable;
                        int visibleCount = 0;
                        if (categoryUserAssignable)
                        {
                            foreach (InputAction action in ReInput.mapping.UserAssignableActionsInCategory(categoryId))
                            {
                                visibleCount++;
                                if (Array.IndexOf(ResolvedIds, action.id) >= 0)
                                {
                                    log.LogInfo("Throttle, Flaps & Airbrake Controls native mapping diagnostic: visible preview action=" +
                                        action.name + " id=" + action.id + " category=" + categoryId);
                                }
                            }
                        }
                        log.LogInfo("Throttle, Flaps & Airbrake Controls native mapping diagnostic: category=" + categoryId +
                            " userAssignable=" + categoryUserAssignable + " visibleActions=" + visibleCount);
                    }
                }
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native mapping diagnostic failed: " + ex.Message);
            }
        }

        private static int ReadInt(FieldInfo field, object target, int fallback)
        {
            if (field == null)
            {
                return fallback;
            }
            object value = field.GetValue(target);
            return value == null ? fallback : Convert.ToInt32(value);
        }

        private static int[] ReadIntArray(FieldInfo field, object target)
        {
            if (field == null)
            {
                return new int[0];
            }
            return field.GetValue(target) as int[] ?? new int[0];
        }

        internal static bool Pressed(int action, KeyCode fallbackKey)
        {
            return Read(action, true, fallbackKey);
        }

        internal static bool Held(int action, KeyCode fallbackKey)
        {
            return Read(action, false, fallbackKey);
        }

        internal static bool TryGetAxis(int action, out float value)
        {
            value = 0f;
            if (MappingOpen())
            {
                return false;
            }

            int actionId = action >= 0 && action < ResolvedIds.Length ? ResolvedIds[action] : -1;
            if (nativeAxisReadFailed || actionId < 0 || !ReInput.isReady || GameManager.playerInput == null)
            {
                return false;
            }

            try
            {
                ActionElementMap axisMap = GameManager.playerInput.controllers.maps.GetFirstAxisMapWithAction(actionId, true);
                if (axisMap == null)
                {
                    return false;
                }

                // Return the raw axis value (-1..1). ThrottleLogic.ResolveSplitValue
                // applies AxisToThrottle exactly once; normalizing here as well would
                // double-normalize and pin idle to 0.5.
                value = GameManager.playerInput.GetAxisRaw(actionId);
                return true;
            }
            catch (Exception ex)
            {
                nativeAxisReadFailed = true;
                log.LogWarning("Throttle, Flaps & Airbrake Controls native axis read failed; button fallback remains available: " + ex.Message);
                return false;
            }
        }

        internal static string DescribeAxisState()
        {
            if (!ReInput.isReady || GameManager.playerInput == null)
            {
                return "axes=unavailable";
            }

            try
            {
                float throttleRaw = GameManager.playerInput.GetAxisRaw("Throttle");
                float leftRaw = GetRawAxis(LeftAxisAction);
                float rightRaw = GetRawAxis(RightAxisAction);
                return "throttleRaw=" + throttleRaw.ToString("0.000") +
                    ", leftAxisRaw=" + leftRaw.ToString("0.000") + "(mapped=" + HasAxisMap(LeftAxisAction) + ")" +
                    ", rightAxisRaw=" + rightRaw.ToString("0.000") + "(mapped=" + HasAxisMap(RightAxisAction) + ")";
            }
            catch (Exception ex)
            {
                return "axes=error:" + ex.Message;
            }
        }

        private static float GetRawAxis(int action)
        {
            int actionId = action >= 0 && action < ResolvedIds.Length ? ResolvedIds[action] : -1;
            if (actionId < 0 || !ReInput.isReady || GameManager.playerInput == null)
            {
                return float.NaN;
            }
            return GameManager.playerInput.GetAxisRaw(actionId);
        }

        private static bool HasAxisMap(int action)
        {
            int actionId = action >= 0 && action < ResolvedIds.Length ? ResolvedIds[action] : -1;
            if (actionId < 0 || !ReInput.isReady || GameManager.playerInput == null)
            {
                return false;
            }
            return GameManager.playerInput.controllers.maps.GetFirstAxisMapWithAction(actionId, true) != null;
        }

        private static bool Read(int action, bool down, KeyCode fallbackKey)
        {
            if (MappingOpen())
            {
                return false;
            }

            bool result = false;
            int actionId = action >= 0 && action < ResolvedIds.Length ? ResolvedIds[action] : -1;
            if (!nativeReadFailed && actionId >= 0 && ReInput.isReady && GameManager.playerInput != null)
            {
                try
                {
                    result = down
                        ? GameManager.playerInput.GetButtonDown(actionId)
                        : GameManager.playerInput.GetButton(actionId);
                }
                catch (Exception)
                {
                    nativeReadFailed = true;
                }
            }

            if (fallbackKey != KeyCode.None)
            {
                try
                {
                    result |= down ? Input.GetKeyDown(fallbackKey) : Input.GetKey(fallbackKey);
                }
                catch (Exception)
                {
                    // Keyboard fallback is best-effort only.
                }
            }
            return result;
        }

        private static bool MappingOpen()
        {
            try
            {
                return GameManager.controlMapper != null && GameManager.controlMapper.isOpen;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void ControlsMenuStart(ControlsMenu __instance)
        {
            try
            {
                if (__instance == null)
                {
                    return;
                }
                log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: ControlsMenu.Start postfix received.");

                FieldInfo templateField = AccessTools.Field(typeof(ControlsMenu), "throttleUseRelative");
                Toggle template = templateField == null ? null : templateField.GetValue(__instance) as Toggle;
                if (template == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls native settings: throttleUseRelative template was not found.");
                    return;
                }
                log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: toggle template=" + template.name +
                    ", parent=" + (template.transform.parent == null ? "<null>" : template.transform.parent.name));

                enabledRow = CloneRow(
                    template,
                    "ThrottleFlapsAirbrakeControls_EnabledRow",
                    "Throttle, Flaps & Airbrake Controls (experimental)",
                    enabledSetting.Value,
                    delegate(bool value) { enabledSetting.Value = value; SaveConfig(); });
                splitRow = CloneRow(
                    template,
                    "ThrottleFlapsAirbrakeControls_SplitRow",
                    "Throttle Preview: Two-Jet Split",
                    splitSetting.Value,
                    delegate(bool value) { splitSetting.Value = value; SaveConfig(); });
                log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: enabledRow=" + (enabledRow != null) +
                    ", splitRow=" + (splitRow != null));

                FieldInfo rateTemplateField = AccessTools.Field(typeof(ControlsMenu), "sensitivitySlider");
                Slider rateTemplate = rateTemplateField == null ? null : rateTemplateField.GetValue(__instance) as Slider;
                if (rateTemplate == null)
                {
                    log.LogWarning("Throttle, Flaps & Airbrake Controls native settings: sensitivitySlider template was not found.");
                }
                else
                {
                    log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: rate template=" + rateTemplate.name +
                        ", parent=" + (rateTemplate.transform.parent == null ? "<null>" : rateTemplate.transform.parent.name));
                    adjustRateRow = CloneRateRow(
                        rateTemplate,
                        "ThrottleFlapsAirbrakeControls_AdjustRateRow",
                        "Throttle Preview: Split Adjustment Rate",
                        ThrottleLogic.ClampAdjustmentRate(adjustRateSetting.Value),
                        delegate(float value)
                        {
                            adjustRateSetting.Value = ThrottleLogic.ClampAdjustmentRate(value);
                            SaveConfig();
                        });
                    log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: adjustRateRow=" + (adjustRateRow != null));
                }
                SyncRows();
                log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: rows synchronized; enabled=" + enabledSetting.Value +
                    ", split=" + splitSetting.Value + ", rate=" + adjustRateSetting.Value);
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native settings rows failed: " + ex.Message);
            }
        }

        private static Toggle CloneRow(Toggle template, string rowName, string label, bool value, Action<bool> setter)
        {
            Transform parent = template.transform.parent;
            if (parent == null)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native settings: row parent is null for " + rowName);
                return null;
            }

            Transform existing = parent.Find(rowName);
            log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: row=" + rowName +
                (existing == null ? " will be cloned" : " already exists"));
            GameObject rowObject;
            if (existing != null)
            {
                rowObject = existing.gameObject;
            }
            else
            {
                rowObject = UnityEngine.Object.Instantiate(template.gameObject, parent);
                rowObject.name = rowName;
            }

            Toggle[] toggles = rowObject.GetComponentsInChildren<Toggle>(true);
            if (toggles.Length == 0)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native settings: cloned toggle row has no Toggle for " + rowName);
                if (existing == null)
                {
                    UnityEngine.Object.Destroy(rowObject);
                }
                return null;
            }

            foreach (Toggle toggle in toggles)
            {
                // Do not copy inspector-wired vanilla callbacks into the preview row.
                toggle.onValueChanged = new Toggle.ToggleEvent();
            }

            Toggle rowToggle = toggles[0];
            rowToggle.SetIsOnWithoutNotify(value);
            rowToggle.onValueChanged.AddListener(delegate(bool newValue) { setter(newValue); });
            SetRowLabel(rowObject, label);

            RectTransform rect = parent as RectTransform;
            if (rect != null)
            {
                FixLayout.ForceRebuildRecursive(rect);
            }
            log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: toggle row ready name=" + rowObject.name +
                ", label=" + label + ", toggles=" + toggles.Length + ", value=" + rowToggle.isOn);
            return rowToggle;
        }

        private static Slider CloneRateRow(
            Slider template,
            string rowName,
            string label,
            float value,
            Action<float> setter)
        {
            Transform parent = template.transform.parent;
            if (parent == null)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native settings: row parent is null for " + rowName);
                return null;
            }

            Transform existing = parent.Find(rowName);
            log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: row=" + rowName +
                (existing == null ? " will be cloned" : " already exists"));
            GameObject rowObject;
            if (existing != null)
            {
                rowObject = existing.gameObject;
            }
            else
            {
                rowObject = UnityEngine.Object.Instantiate(template.gameObject, parent);
                rowObject.name = rowName;
            }

            Slider[] sliders = rowObject.GetComponentsInChildren<Slider>(true);
            if (sliders.Length == 0)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native settings: cloned slider row has no Slider for " + rowName);
                if (existing == null)
                {
                    UnityEngine.Object.Destroy(rowObject);
                }
                return null;
            }

            foreach (Slider slider in sliders)
            {
                // Do not copy inspector-wired vanilla callbacks into the preview row.
                slider.onValueChanged = new Slider.SliderEvent();
            }

            Slider rowSlider = sliders[0];
            rowSlider.minValue = ThrottleLogic.MinAdjustmentRate;
            rowSlider.maxValue = ThrottleLogic.MaxAdjustmentRate;
            rowSlider.wholeNumbers = false;
            rowSlider.SetValueWithoutNotify(ThrottleLogic.ClampAdjustmentRate(value));
            rowSlider.onValueChanged.AddListener(delegate(float newValue) { setter(newValue); });
            SetRowLabel(rowObject, label);

            RectTransform rect = parent as RectTransform;
            if (rect != null)
            {
                FixLayout.ForceRebuildRecursive(rect);
            }
            log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: slider row ready name=" + rowObject.name +
                ", label=" + label + ", sliders=" + sliders.Length + ", value=" + rowSlider.value);
            return rowSlider;
        }

        private static void SetRowLabel(GameObject rowObject, string label)
        {
            TMP_Text[] tmpLabels = rowObject.GetComponentsInChildren<TMP_Text>(true);
            if (tmpLabels.Length > 0)
            {
                tmpLabels[0].text = label;
                return;
            }

            Text[] labels = rowObject.GetComponentsInChildren<Text>(true);
            if (labels.Length > 0)
            {
                labels[0].text = label;
                return;
            }
            log.LogWarning("Throttle, Flaps & Airbrake Controls native settings: row has no text label: " + rowObject.name);
        }

        private static void ControlsMenuInitializeStates(ControlsMenu __instance)
        {
            try
            {
                SyncRows();
                log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: InitializeStates sync complete; rows=" +
                    (enabledRow != null) + "/" + (splitRow != null) + "/" + (adjustRateRow != null));
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native settings sync failed: " + ex.Message);
            }
        }

        private static void ControlsMenuSave(ControlsMenu __instance)
        {
            try
            {
                if (enabledRow != null)
                {
                    enabledSetting.Value = enabledRow.isOn;
                }
                if (splitRow != null)
                {
                    splitSetting.Value = splitRow.isOn;
                }
                if (adjustRateRow != null)
                {
                    adjustRateSetting.Value = ThrottleLogic.ClampAdjustmentRate(adjustRateRow.value);
                }
                SaveConfig();
                log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: save complete; enabled=" + enabledSetting.Value +
                    ", split=" + splitSetting.Value + ", rate=" + adjustRateSetting.Value);
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native settings save failed: " + ex.Message);
            }
        }

        private static void ControlsMenuReset(ControlsMenu __instance)
        {
            try
            {
                enabledSetting.Value = false;
                splitSetting.Value = false;
                adjustRateSetting.Value = ThrottleLogic.DefaultAdjustmentRate;
                SaveConfig();
                SyncRows();
                log.LogInfo("Throttle, Flaps & Airbrake Controls native settings: reset complete; enabled=false, split=false, rate=" +
                    adjustRateSetting.Value);
            }
            catch (Exception ex)
            {
                log.LogWarning("Throttle, Flaps & Airbrake Controls native settings reset failed: " + ex.Message);
            }
        }

        private static void SyncRows()
        {
            if (enabledRow != null && enabledSetting != null)
            {
                enabledRow.SetIsOnWithoutNotify(enabledSetting.Value);
            }
            if (splitRow != null && splitSetting != null)
            {
                splitRow.SetIsOnWithoutNotify(splitSetting.Value);
            }
            if (adjustRateRow != null && adjustRateSetting != null)
            {
                adjustRateRow.SetValueWithoutNotify(
                    ThrottleLogic.ClampAdjustmentRate(adjustRateSetting.Value));
            }
        }

        private static void SaveConfig()
        {
            if (config != null)
            {
                config.Save();
            }
        }
    }
}

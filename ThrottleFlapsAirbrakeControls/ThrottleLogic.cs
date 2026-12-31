using System;

namespace ThrottleFlapsAirbrakeControls
{
    public static class ThrottleLogic
    {
        public const float MinAdjustmentRate = 0.01f;
        public const float MaxAdjustmentRate = 2.0f;
        public const float DefaultAdjustmentRate = 0.5f;

        public static float ClampAdjustmentRate(float value)
        {
            if (float.IsNaN(value))
            {
                return DefaultAdjustmentRate;
            }
            if (value < MinAdjustmentRate)
            {
                return MinAdjustmentRate;
            }
            return value > MaxAdjustmentRate ? MaxAdjustmentRate : value;
        }

        public static float Clamp01(float value)
        {
            if (float.IsNaN(value) || value < 0f)
            {
                return 0f;
            }
            return value > 1f ? 1f : value;
        }

        public static float Adjust(float current, float direction, float step)
        {
            return Clamp01(current + direction * step);
        }

        public static float AxisToThrottle(float axis)
        {
            return Clamp01(0.5f * (axis + 1f));
        }

        public static float ResolveSplitValue(
            float current,
            float direction,
            float step,
            bool axisMapped,
            float axis,
            float sharedThrottle)
        {
            // A mapped axis directly controls this engine.
            if (axisMapped)
            {
                return AxisToThrottle(axis);
            }
            // A held key adjusts incrementally from the current split value.
            if (direction != 0f)
            {
                return Adjust(current, direction, step);
            }
            // No axis and no key: stay anchored to the shared throttle so the
            // engine cannot freeze at a stale value while split mode is enabled.
            return Clamp01(sharedThrottle);
        }
    }

    public sealed class ThrottleLatch
    {
        public bool Active { get; private set; }
        public float Value { get; private set; }

        public float Toggle(float current)
        {
            if (Active)
            {
                Active = false;
                Value = 0f;
                return current;
            }

            Value = ThrottleLogic.Clamp01(current);
            Active = true;
            return Value;
        }

        public float Apply(float raw)
        {
            return Active ? Value : raw;
        }

        public void Reset()
        {
            Active = false;
            Value = 0f;
        }
    }
}

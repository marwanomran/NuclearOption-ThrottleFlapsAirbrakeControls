using System;
using System.Collections.Generic;
using System.Reflection;

namespace ThrottleFlapsAirbrakeControls
{
    /// <summary>
    /// Enables the vanilla rotation animation on high-lift moving parts at runtime.
    /// The game serializes these flags as false on the preview aircraft.
    /// </summary>
    public static class HighLiftMovingParts
    {
        private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Dictionary<Type, CachedFields> FieldCache = new Dictionary<Type, CachedFields>();
        private static readonly object CacheLock = new object();

        public static int ForceAnimated(object device)
        {
            if (device == null)
            {
                return 0;
            }

            CachedFields fields = GetCachedFields(device.GetType());
            if (fields == null)
            {
                return 0;
            }

            Array parts = fields.MovingParts.GetValue(device) as Array;
            if (parts == null)
            {
                return 0;
            }

            int count = 0;
            foreach (object part in parts)
            {
                if (part == null)
                {
                    continue;
                }
                // These serialized parts have zero position endpoints but non-zero hinge offsets.
                // Enabling move would snap them to local zero; rotation preserves the hinge position.
                fields.Rotate.SetValue(part, true);
                count++;
            }
            return count;
        }

        private static CachedFields GetCachedFields(Type deviceType)
        {
            lock (CacheLock)
            {
                CachedFields cached;
                if (FieldCache.TryGetValue(deviceType, out cached))
                {
                    return cached;
                }

                FieldInfo movingParts = deviceType.GetField("movingParts", InstanceFields);
                Type partType = movingParts == null ? null : movingParts.FieldType.GetElementType();
                FieldInfo rotate = partType == null ? null : partType.GetField("rotate", InstanceFields);
                CachedFields fields = movingParts == null || rotate == null
                    ? null
                    : new CachedFields(movingParts, rotate);
                FieldCache[deviceType] = fields;
                return fields;
            }
        }

        private sealed class CachedFields
        {
            public readonly FieldInfo MovingParts;
            public readonly FieldInfo Rotate;

            public CachedFields(FieldInfo movingParts, FieldInfo rotate)
            {
                MovingParts = movingParts;
                Rotate = rotate;
            }
        }
    }
}

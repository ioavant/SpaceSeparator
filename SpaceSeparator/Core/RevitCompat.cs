using System;
using System.Reflection;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    /// <summary>
    /// Bridges the API members whose shape changed across the Revit versions this
    /// single assembly has to run in (2023-2026).
    ///
    /// The assembly is compiled against RevitAPI 2023, so only the old members are
    /// visible to the compiler. Members that later versions removed have to be
    /// reached by reflection, resolved once against the RevitAPI.dll actually
    /// loaded in the running Revit.
    /// </summary>
    internal static class RevitCompat
    {
        // ElementId.IntegerValue (int) exists up to Revit 2025 and is gone in 2026;
        // ElementId.Value (long) exists from Revit 2024 on. Nothing covers both, so
        // pick whichever the loaded API offers.
        private static readonly Func<ElementId, long> IdValueAccessor = BuildIdValueAccessor();

        /// <summary>Numeric value of an ElementId on any supported Revit version.</summary>
        public static long IdValue(ElementId id)
        {
            if (id == null) return -1;
            return IdValueAccessor(id);
        }

        private static Func<ElementId, long> BuildIdValueAccessor()
        {
            // Revit 2024+
            MethodInfo modern = GetGetter("Value", typeof(long));
            if (modern != null)
            {
                var getter = (Func<ElementId, long>)Delegate.CreateDelegate(
                    typeof(Func<ElementId, long>), modern);
                return getter;
            }

            // Revit 2023
            MethodInfo legacy = GetGetter("IntegerValue", typeof(int));
            if (legacy != null)
            {
                var getter = (Func<ElementId, int>)Delegate.CreateDelegate(
                    typeof(Func<ElementId, int>), legacy);
                return id => getter(id);
            }

            // Neither member is there: fall back to late-bound reads so a future
            // API change degrades into wrong-looking fingerprints, not a crash.
            return id =>
            {
                PropertyInfo p = typeof(ElementId).GetProperty("Value")
                                 ?? typeof(ElementId).GetProperty("IntegerValue");
                object raw = p != null ? p.GetValue(id, null) : null;
                return raw != null ? Convert.ToInt64(raw) : -1;
            };
        }

        private static MethodInfo GetGetter(string name, Type expected)
        {
            PropertyInfo p = typeof(ElementId).GetProperty(
                name, BindingFlags.Public | BindingFlags.Instance);
            if (p == null || p.PropertyType != expected) return null;
            MethodInfo getter = p.GetGetMethod();
            return getter != null && !getter.IsStatic ? getter : null;
        }
    }
}

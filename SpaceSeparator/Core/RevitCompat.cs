using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Autodesk.Revit.DB;

namespace SpaceSeparator.Core
{
    /// <summary>
    /// Bridges the API members whose shape changed across the Revit versions these
    /// assemblies have to run in (2022-2027).
    ///
    /// The net48 half is compiled against RevitAPI 2022 and the net8 half against
    /// 2025, so each sees only part of the surface. A member that one of them
    /// cannot see at compile time is reached by reflection instead, resolved once
    /// against the API actually loaded in the running Revit.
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

        // Selection.GetReferences() arrived in Revit 2023. It is the only way to
        // learn WHICH element inside a link the user picked: GetElementIds answers
        // with the RevitLinkInstance, the same id whichever wall was selected.
        //
        // Resolved off the object handed in rather than by assembly-qualified name:
        // the Selection instance already carries the type from the RevitAPIUI the
        // host actually loaded, so there is no name to get wrong and no binder to
        // depend on.
        private static MethodInfo _getReferences;
        private static bool _getReferencesResolved;

        /// <summary>
        /// References behind the current selection. <paramref name="supported"/>
        /// comes back false on Revit 2022, whose API cannot report them at all —
        /// which is a different thing from a selection that holds none.
        /// </summary>
        public static List<Reference> SelectedReferences(object selection, out bool supported)
        {
            var result = new List<Reference>();
            supported = false;
            if (selection == null) return result;

            MethodInfo method = ResolveGetReferences(selection);
            supported = method != null;
            if (method == null) return result;

            object raw;
            try { raw = method.Invoke(selection, null); }
            catch (Exception) { return result; }

            var items = raw as IEnumerable;
            if (items == null) return result;

            foreach (object item in items)
            {
                var reference = item as Reference;
                if (reference != null) result.Add(reference);
            }
            return result;
        }

        private static MethodInfo ResolveGetReferences(object selection)
        {
            if (_getReferencesResolved) return _getReferences;
            _getReferencesResolved = true;

            try
            {
                _getReferences = selection.GetType().GetMethod("GetReferences",
                    BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            }
            catch (Exception)
            {
                _getReferences = null;
            }
            return _getReferences;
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

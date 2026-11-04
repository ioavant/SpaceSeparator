using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace SpaceSeparator.Core
{
    public enum LineOrigin
    {
        /// <summary>Created by the plugin and untouched since — safe to rebuild.</summary>
        Plugin,
        /// <summary>Created by the plugin, then moved or reshaped by the user.</summary>
        PluginModified,
        /// <summary>Drawn by the user; the plugin never owned it.</summary>
        User
    }

    public sealed class TrackedLine
    {
        public CurveElement Element { get; set; }
        public LineOrigin Origin { get; set; }
        /// <summary>Fingerprint written at creation time, null for user-drawn lines.</summary>
        public string StoredFingerprint { get; set; }
        public string CurrentFingerprint { get; set; }
        /// <summary>Pinned in Revit — the user asked for it to be left alone.</summary>
        public bool Pinned { get; set; }

        /// <summary>Anything the plugin must not delete or rebuild.</summary>
        public bool IsProtected
        {
            get { return Pinned || Origin != LineOrigin.Plugin; }
        }
    }

    public sealed class TrackingState
    {
        /// <summary>Fingerprints the plugin wrote on its previous run.</summary>
        public HashSet<string> Created { get; set; } = new HashSet<string>();
        /// <summary>Fingerprints the user deleted or edited — never recreated.</summary>
        public HashSet<string> Suppressed { get; set; } = new HashSet<string>();
    }

    /// <summary>
    /// Remembers which separation lines the plugin owns, so that user edits and
    /// deletions survive a re-run.
    ///
    /// Per-line storage carries the geometry fingerprint the line had when it was
    /// created; a mismatch against the live geometry means the user moved it.
    /// Deletions cannot be seen from the elements themselves, so the set of
    /// fingerprints written on the previous run is kept on ProjectInformation:
    /// a recorded fingerprint with no live line behind it was deleted by the user.
    /// </summary>
    public static class LineTracking
    {
        // Fixed schema GUIDs — changing them orphans the tracking data in every
        // model that already carries it.
        private static readonly Guid LineSchemaGuid =
            new Guid("7b3e1c24-95d6-4a1f-8c0b-2d6f41a9e507");
        private static readonly Guid StateSchemaGuid =
            new Guid("a4d0f612-3b58-49e7-9c21-6e5b8f0d3a94");

        private const string VendorId = "VXLD";
        private const double FingerprintUnit = 1.0 / 304.8; // round coordinates to 1 mm

        // ──────────────────────────────────────────────────────────────
        // Fingerprints
        // ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Canonical key of a curve: type, level and endpoints rounded to 1 mm,
        /// with the endpoint order normalised so direction does not matter.
        /// </summary>
        public static string Fingerprint(Curve curve, ElementId levelId)
        {
            if (curve == null) return null;

            string a = Point(curve.GetEndPoint(0));
            string b = Point(curve.GetEndPoint(1));
            string first = string.CompareOrdinal(a, b) <= 0 ? a : b;
            string second = ReferenceEquals(first, a) ? b : a;

            string kind = curve is Line ? "L" : curve is Arc ? "A" : "C";
            string extra = string.Empty;

            if (!(curve is Line))
            {
                // Two endpoints do not pin down an arc; add the midpoint.
                try { extra = "|" + Point(curve.Evaluate(0.5, true)); }
                catch (Exception) { extra = string.Empty; }
            }

            long level = RevitCompat.IdValue(levelId);
            return $"{level}|{kind}|{first}|{second}{extra}";
        }

        private static string Point(XYZ p)
        {
            long x = (long)Math.Round(p.X / FingerprintUnit);
            long y = (long)Math.Round(p.Y / FingerprintUnit);
            return x.ToString(CultureInfo.InvariantCulture) + ","
                   + y.ToString(CultureInfo.InvariantCulture);
        }

        // ──────────────────────────────────────────────────────────────
        // Per-line storage
        // ──────────────────────────────────────────────────────────────

        public static void Stamp(Element element, string fingerprint, string runId)
        {
            if (element == null || string.IsNullOrEmpty(fingerprint)) return;

            var entity = new Entity(LineSchema());
            entity.Set("Fingerprint", fingerprint);
            entity.Set("RunId", runId ?? string.Empty);
            element.SetEntity(entity);
        }

        public static string ReadFingerprint(Element element)
        {
            if (element == null) return null;

            try
            {
                Entity entity = element.GetEntity(LineSchema());
                if (entity == null || !entity.IsValid()) return null;
                string value = entity.Get<string>("Fingerprint");
                return string.IsNullOrEmpty(value) ? null : value;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ──────────────────────────────────────────────────────────────
        // Classification
        // ──────────────────────────────────────────────────────────────

        public static List<TrackedLine> Classify(Document doc, View view, ElementId levelId)
        {
            var result = new List<TrackedLine>();

            var lines = new FilteredElementCollector(doc, view.Id)
                .OfCategory(BuiltInCategory.OST_MEPSpaceSeparationLines)
                .WhereElementIsNotElementType()
                .OfType<CurveElement>();

            foreach (CurveElement line in lines)
            {
                string stored = ReadFingerprint(line);
                string current = Fingerprint(line.GeometryCurve, levelId);

                LineOrigin origin;
                if (stored == null) origin = LineOrigin.User;
                else if (stored == current) origin = LineOrigin.Plugin;
                else origin = LineOrigin.PluginModified;

                result.Add(new TrackedLine
                {
                    Element = line,
                    Origin = origin,
                    Pinned = line.Pinned,
                    StoredFingerprint = stored,
                    CurrentFingerprint = current
                });
            }

            return result;
        }

        /// <summary>
        /// Fingerprints from the previous run that no longer have a line behind
        /// them, plus the originals of lines the user reshaped. These must not be
        /// recreated.
        /// </summary>
        public static HashSet<string> CollectUserRemovals(
            TrackingState state, IList<TrackedLine> tracked)
        {
            var live = new HashSet<string>(tracked
                .Where(t => t.StoredFingerprint != null)
                .Select(t => t.StoredFingerprint));

            var removals = new HashSet<string>();

            foreach (string fingerprint in state.Created)
                if (!live.Contains(fingerprint)) removals.Add(fingerprint);

            foreach (TrackedLine line in tracked)
                if (line.Origin == LineOrigin.PluginModified) removals.Add(line.StoredFingerprint);

            return removals;
        }

        // ──────────────────────────────────────────────────────────────
        // Document-level state
        // ──────────────────────────────────────────────────────────────

        public static TrackingState LoadState(Document doc)
        {
            var state = new TrackingState();
            Element holder = doc.ProjectInformation;
            if (holder == null) return state;

            try
            {
                Entity entity = holder.GetEntity(StateSchema());
                if (entity == null || !entity.IsValid()) return state;

                IList<string> created = entity.Get<IList<string>>("Created");
                IList<string> suppressed = entity.Get<IList<string>>("Suppressed");

                if (created != null) state.Created = new HashSet<string>(created);
                if (suppressed != null) state.Suppressed = new HashSet<string>(suppressed);
            }
            catch (Exception)
            {
                // Unreadable state is treated as empty rather than fatal.
            }

            return state;
        }

        /// <summary>Must be called inside an open transaction.</summary>
        public static void SaveState(Document doc, TrackingState state)
        {
            Element holder = doc.ProjectInformation;
            if (holder == null) return;

            var entity = new Entity(StateSchema());
            entity.Set<IList<string>>("Created", state.Created.ToList());
            entity.Set<IList<string>>("Suppressed", state.Suppressed.ToList());
            holder.SetEntity(entity);
        }

        // ──────────────────────────────────────────────────────────────
        // Schemas
        // ──────────────────────────────────────────────────────────────

        private static Schema LineSchema()
        {
            Schema existing = Schema.Lookup(LineSchemaGuid);
            if (existing != null) return existing;

            var builder = new SchemaBuilder(LineSchemaGuid);
            builder.SetSchemaName("SpaceSeparatorLine");
            builder.SetVendorId(VendorId);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField("Fingerprint", typeof(string));
            builder.AddSimpleField("RunId", typeof(string));
            return builder.Finish();
        }

        private static Schema StateSchema()
        {
            Schema existing = Schema.Lookup(StateSchemaGuid);
            if (existing != null) return existing;

            var builder = new SchemaBuilder(StateSchemaGuid);
            builder.SetSchemaName("SpaceSeparatorState");
            builder.SetVendorId(VendorId);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddArrayField("Created", typeof(string));
            builder.AddArrayField("Suppressed", typeof(string));
            return builder.Finish();
        }
    }
}

using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace MK.Revit.RoomTagHalftone.Helpers
{
    /// <summary>
    /// Cross-version Revit API compatibility helpers for Revit 2021 through Revit 2026.
    /// </summary>
    public static class RevitCompat
    {
        public static long GetIdValue(ElementId id)
        {
            if (id == null) return -1;
#if REVIT2024_OR_GREATER
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        public static ElementId CreateId(long value)
        {
#if REVIT2024_OR_GREATER
            return new ElementId(value);
#else
            return new ElementId((int)value);
#endif
        }

        public static ElementId GetBuiltInParamId(BuiltInParameter bip)
        {
#if REVIT2024_OR_GREATER
            return new ElementId((long)bip);
#else
            return new ElementId((int)bip);
#endif
        }

        /// <summary>
        /// Produces a deterministic, version-independent deduplication key for a LinkElementId.
        /// </summary>
        public static string MakeLinkKey(LinkElementId lid)
        {
            if (lid == null) return string.Empty;
            return $"{GetIdValue(lid.LinkInstanceId)}:{GetIdValue(lid.HostElementId)}:{GetIdValue(lid.LinkedElementId)}";
        }

        /// <summary>
        /// Checks whether a View Template controls a specific BuiltInParameter on the given view.
        /// </summary>
        public static bool IsControlledByViewTemplate(Document doc, View view, BuiltInParameter bip, out string templateName)
        {
            templateName = null;
            if (doc == null || view == null) return false;

            ElementId templateId = view.ViewTemplateId;
            if (templateId == null || templateId == ElementId.InvalidElementId) return false;

            if (!(doc.GetElement(templateId) is View template)) return false;

            templateName = template.Name;
            ElementId paramId = GetBuiltInParamId(bip);

            var allTemplateParams = template.GetTemplateParameterIds();
            if (allTemplateParams == null || !allTemplateParams.Contains(paramId))
                return false;

            var nonControlled = template.GetNonControlledTemplateParameterIds();
            return nonControlled == null || !nonControlled.Contains(paramId);
        }

        /// <summary>
        /// Evaluates whether a room (in a linked or host model) intersects the active plan view's
        /// cut plane / view range and falls within the view's CropBox (when active).
        /// Used on Revit 2021-2023 where FilteredElementCollector(doc, viewId, linkId) is unavailable.
        /// </summary>
        public static bool IsRoomVisibleInPlanView(Document hostDoc, ViewPlan view, Room room, Transform linkToHostTransform, out XYZ hostPoint)
        {
            hostPoint = null;
            if (hostDoc == null || view == null || room == null) return false;

            if (!(room.Location is LocationPoint lp) || room.Area <= 0.0)
                return false;

            Transform xf = linkToHostTransform ?? Transform.Identity;
            hostPoint = xf.OfPoint(lp.Point);

            // 1. Vertical check against the Plan View Range cut plane (or GenLevel fallback)
            double? cutZ = TryGetPlanCutPlaneZ(hostDoc, view);
            double? bottomZ = TryGetPlanPlaneZ(hostDoc, view, PlanViewPlane.BottomClipPlane);
            double? topZ = TryGetPlanPlaneZ(hostDoc, view, PlanViewPlane.TopClipPlane);

            double roomMinZ;
            double roomMaxZ;

            BoundingBoxXYZ bb = room.get_BoundingBox(null);
            if (bb != null && bb.Max.Z > bb.Min.Z)
            {
                XYZ minHost = xf.OfPoint(bb.Min);
                XYZ maxHost = xf.OfPoint(bb.Max);
                roomMinZ = Math.Min(minHost.Z, maxHost.Z);
                roomMaxZ = Math.Max(minHost.Z, maxHost.Z);
            }
            else
            {
                // Fallback to room location Z + unbounded height (default 10 ft if unset)
                roomMinZ = hostPoint.Z;
                double height = room.UnboundedHeight > 0.1 ? room.UnboundedHeight : 10.0;
                roomMaxZ = roomMinZ + height;
            }

            const double zTol = 0.25; // ~75 mm tolerance
            if (cutZ.HasValue)
            {
                // Room must span across the view's cut plane (or overlap [bottomZ, topZ] when RCP/plan)
                bool spansCut = cutZ.Value >= roomMinZ - zTol && cutZ.Value <= roomMaxZ + zTol;
                if (!spansCut)
                {
                    if (bottomZ.HasValue && topZ.HasValue)
                    {
                        double lo = Math.Min(bottomZ.Value, topZ.Value);
                        double hi = Math.Max(bottomZ.Value, topZ.Value);
                        bool overlapsRange = roomMaxZ >= lo - zTol && roomMinZ <= hi + zTol;
                        if (!overlapsRange) return false;
                    }
                    else
                    {
                        return false;
                    }
                }
            }
            else if (view.GenLevel != null)
            {
                double levelZ = view.GenLevel.Elevation;
                if (levelZ < roomMinZ - 1.0 || levelZ > roomMaxZ + 1.0)
                    return false;
            }

            // 2. Horizontal CropBox check (when active)
            if (view.CropBoxActive)
            {
                BoundingBoxXYZ crop = view.CropBox;
                if (crop != null && crop.Transform != null)
                {
                    XYZ localPt = crop.Transform.Inverse.OfPoint(hostPoint);
                    const double xyTol = 0.05;
                    if (localPt.X < crop.Min.X - xyTol || localPt.X > crop.Max.X + xyTol ||
                        localPt.Y < crop.Min.Y - xyTol || localPt.Y > crop.Max.Y + xyTol)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static double? TryGetPlanCutPlaneZ(Document doc, ViewPlan view)
        {
            return TryGetPlanPlaneZ(doc, view, PlanViewPlane.CutPlane);
        }

        private static double? TryGetPlanPlaneZ(Document doc, ViewPlan view, PlanViewPlane plane)
        {
            try
            {
                PlanViewRange range = view.GetViewRange();
                if (range == null) return null;

                ElementId levelId = range.GetLevelId(plane);
                if (levelId == null || levelId == ElementId.InvalidElementId)
                {
                    // Associated level fallback for CutPlane
                    if (plane == PlanViewPlane.CutPlane && view.GenLevel != null)
                        return view.GenLevel.Elevation + range.GetOffset(plane);
                    return null;
                }

                if (doc.GetElement(levelId) is Level lvl)
                {
                    return lvl.Elevation + range.GetOffset(plane);
                }
            }
            catch
            {
                // Some plan views (e.g. area plans) may throw on certain planes
            }

            return null;
        }
    }
}

using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;

namespace MK.Revit.RoomTagHalftone.Helpers
{
    /// <summary>
    /// Cached MEP Space lookup for a plan view so Room Tags and candidate Rooms can be mapped
    /// to their containing MEP Space quickly and accurately across Revit 2021-2026.
    /// </summary>
    public sealed class ViewSpaceIndex
    {
        private readonly Document _doc;
        private readonly Phase _viewPhase;
        private readonly double _sampleZ;
        private readonly List<(Space Space, long IdVal, double MinX, double MinY, double MaxX, double MaxY, double MidZ)> _spaces
            = new List<(Space, long, double, double, double, double, double)>();

        public int Count => _spaces.Count;

        public ViewSpaceIndex(Document doc, View activeView)
        {
            _doc = doc;
            if (doc == null || activeView == null) return;

            Parameter phaseParam = activeView.get_Parameter(BuiltInParameter.VIEW_PHASE);
            if (phaseParam != null)
            {
                ElementId pid = phaseParam.AsElementId();
                if (pid != null && pid != ElementId.InvalidElementId)
                    _viewPhase = doc.GetElement(pid) as Phase;
            }

            if (activeView is ViewPlan plan)
            {
                _sampleZ = RevitCompat.TryGetPlanCutPlaneZ(doc, plan)
                    ?? (plan.GenLevel != null ? plan.GenLevel.Elevation + 3.0 : 3.0);
            }
            else
            {
                _sampleZ = 3.0;
            }

            try
            {
                using (var collector = new FilteredElementCollector(doc, activeView.Id)
                    .OfCategory(BuiltInCategory.OST_MEPSpaces)
                    .WhereElementIsNotElementType())
                {
                    foreach (Element elem in collector)
                    {
                        if (!(elem is Space sp) || sp.Area <= 0.0) continue;

                        BoundingBoxXYZ bb = sp.get_BoundingBox(null);
                        if (bb == null) continue;

                        double midZ = (bb.Min.Z + bb.Max.Z) * 0.5;
                        _spaces.Add((sp, RevitCompat.GetIdValue(sp.Id), bb.Min.X, bb.Min.Y, bb.Max.X, bb.Max.Y, midZ));
                    }
                }
            }
            catch
            {
                // Some non-plan views may not support space iteration; leave empty safely
            }
        }

        /// <summary>
        /// Finds the containing MEP Space ElementId value for a host-space point (XY + optional Z).
        /// </summary>
        public long? FindSpaceIdAtPoint(XYZ hostPoint)
        {
            if (hostPoint == null || _spaces.Count == 0) return null;

            // 1. Fast native Revit lookup at view cut plane Z
            try
            {
                XYZ probe = new XYZ(hostPoint.X, hostPoint.Y, _sampleZ);
                Space hit = _viewPhase != null
                    ? _doc.GetSpaceAtPoint(probe, _viewPhase)
                    : _doc.GetSpaceAtPoint(probe);

                if (hit != null && hit.Area > 0.0)
                    return RevitCompat.GetIdValue(hit.Id);
            }
            catch
            {
                // Fall back to bounding-box prefiltered IsPointInSpace check
            }

            // 2. Fallback: bounding-box prefiltered geometric IsPointInSpace at each space's own mid-Z
            const double xyTol = 0.05;
            foreach (var entry in _spaces)
            {
                if (hostPoint.X < entry.MinX - xyTol || hostPoint.X > entry.MaxX + xyTol ||
                    hostPoint.Y < entry.MinY - xyTol || hostPoint.Y > entry.MaxY + xyTol)
                {
                    continue;
                }

                try
                {
                    if (entry.Space.IsPointInSpace(new XYZ(hostPoint.X, hostPoint.Y, entry.MidZ)))
                        return entry.IdVal;
                }
                catch { }
            }

            return null;
        }
    }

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
        /// Resolves a RoomTag's source priority, display point (in host coordinates), and room name validity.
        /// </summary>
        public static void InspectRoomTagSource(
            Document hostDoc,
            RoomTag tag,
            out long linkInstIdVal,
            out string sourceName,
            out int priority,
            out XYZ hostPoint,
            out bool hasValidRoomName)
        {
            linkInstIdVal = -1;
            sourceName = hostDoc?.Title ?? "Host";
            priority = RoomTagDeduplicator.ComputeSourcePriority(isFromLink: false, linkNameOrTitle: sourceName);
            hostPoint = tag?.TagHeadPosition;
            hasValidRoomName = false;

            if (hostDoc == null || tag == null) return;

            LinkElementId lid = tag.TaggedRoomId;
            if (lid != null && lid.LinkInstanceId != null && lid.LinkInstanceId != ElementId.InvalidElementId)
            {
                linkInstIdVal = GetIdValue(lid.LinkInstanceId);
                if (hostDoc.GetElement(lid.LinkInstanceId) is RevitLinkInstance linkInst)
                {
                    Document linkDoc = linkInst.GetLinkDocument();
                    sourceName = (linkInst.Name ?? string.Empty) + " " + (linkDoc?.Title ?? string.Empty);
                    priority = RoomTagDeduplicator.ComputeSourcePriority(isFromLink: true, linkNameOrTitle: sourceName);

                    if (linkDoc != null && lid.LinkedElementId != null && lid.LinkedElementId != ElementId.InvalidElementId)
                    {
                        if (linkDoc.GetElement(lid.LinkedElementId) is Room linkedRoom)
                        {
                            hasValidRoomName = !string.IsNullOrWhiteSpace(linkedRoom.Name) && linkedRoom.Area > 0.0;
                            if (hostPoint == null && linkedRoom.Location is LocationPoint lp)
                            {
                                hostPoint = linkInst.GetTotalTransform().OfPoint(lp.Point);
                            }
                        }
                    }
                }
            }
            else if (lid != null && lid.HostElementId != null && lid.HostElementId != ElementId.InvalidElementId)
            {
                if (hostDoc.GetElement(lid.HostElementId) is Room hostRoom)
                {
                    hasValidRoomName = !string.IsNullOrWhiteSpace(hostRoom.Name) && hostRoom.Area > 0.0;
                    if (hostPoint == null && hostRoom.Location is LocationPoint lp)
                    {
                        hostPoint = lp.Point;
                    }
                }
            }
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

        public static double? TryGetPlanCutPlaneZ(Document doc, ViewPlan view)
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

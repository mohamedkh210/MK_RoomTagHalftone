using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using MK.Revit.RoomTagHalftone.Helpers;

namespace MK.Revit.RoomTagHalftone.Services
{
    public sealed class RoomTagRunResult
    {
        public bool Success { get; set; }
        public int CreatedHostTags { get; set; }
        public int CreatedLinkedTags { get; set; }
        public int UnhiddenTags { get; set; }
        public int FilteredDuplicateTags { get; set; }
        public int KeptTags { get; set; }
        public int DetectedSpaces { get; set; }
        public int HalftonedTags { get; set; }
        public int AlreadyHalftonedTags { get; set; }
        public int SkippedRooms { get; set; }
        public bool CategoryUnhidden { get; set; }
        public string ErrorMessage { get; set; }
        public string WarningMessage { get; set; }

        public int TotalCreated => CreatedHostTags + CreatedLinkedTags;
    }

    /// <summary>
    /// Core engine for showing hidden room tags, filtering overlapping/duplicate room tags
    /// (keeping 1 Architectural tag per Room & per MEP Space), tagging untagged host and linked rooms,
    /// and applying/resetting halftone graphic overrides across Revit 2021-2026.
    /// </summary>
    public static class RoomTagHalftoneService
    {
        public const string TxShowAndHalftone = "MK Show & Halftone Room Tags";
        public const string TxFilterDuplicates = "MK Filter Duplicate Room Tags";
        public const string TxApplyHalftone = "MK Halftone Room Tags";
        public const string TxResetHalftone = "MK Reset Room Tag Halftone";
        public const string TxAutoHalftone = "MK Auto-Halftone Room Tags";

        public static bool IsOwnTransactionName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.Equals(TxShowAndHalftone, StringComparison.OrdinalIgnoreCase)
                || name.Equals(TxFilterDuplicates, StringComparison.OrdinalIgnoreCase)
                || name.Equals(TxApplyHalftone, StringComparison.OrdinalIgnoreCase)
                || name.Equals(TxResetHalftone, StringComparison.OrdinalIgnoreCase)
                || name.Equals(TxAutoHalftone, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Full 1-click workflow:
        /// 1. Ensures Room Tags category is visible (reporting exact View Template if locked).
        /// 2. Scans existing Room Tags and MEP Spaces, filters duplicate/stacked tags to keep
        ///    at most ONE visible tag per Room and per MEP Space (prioritizing Architectural links).
        /// 3. Unhides kept hidden tags and hides duplicate/overlapping tags cleanly (non-destructive).
        /// 4. Collects all untagged Host & Linked rooms (Revit 2021-2026), sorts by Architectural priority,
        ///    and places at most ONE Room Tag per Room and per MEP Space.
        /// 5. Runs a final visual overlap pass + applies Halftone override to every visible Room Tag.
        /// </summary>
        public static RoomTagRunResult ShowTagAndHalftone(Document doc, View activeView)
        {
            var result = new RoomTagRunResult();

            if (!ValidateEditableView(doc, activeView, result))
                return result;

            Category roomTagCat = Category.GetCategory(doc, BuiltInCategory.OST_RoomTags);
            if (roomTagCat == null)
            {
                result.ErrorMessage = "Room Tags category is not available in this document.";
                return result;
            }

            if (activeView.AreAnnotationCategoriesHidden)
            {
                result.ErrorMessage = "Annotation categories are turned off in this view.\nEnable 'Show annotation categories in this view' in Visibility/Graphics (VG) first.";
                return result;
            }

            bool needCategoryUnhide = false;
            if (activeView.GetCategoryHidden(roomTagCat.Id))
            {
                if (RevitCompat.IsControlledByViewTemplate(doc, activeView, BuiltInParameter.VIS_GRAPHICS_ANNOTATION, out string tplName))
                {
                    result.ErrorMessage = $"Room Tags are hidden by View Template \"{tplName}\".\nEnable 'Room Tags' in that View Template's Annotation Categories and run again.";
                    return result;
                }

                if (!activeView.CanCategoryBeHidden(roomTagCat.Id))
                {
                    result.ErrorMessage = "Room Tags category visibility cannot be modified in this view.";
                    return result;
                }

                needCategoryUnhide = true;
            }

            ViewPlan planView = activeView as ViewPlan;
            bool canTagRoomsInView = planView != null && planView.ViewType != ViewType.AreaPlan;
            bool hasRoomTagType = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_RoomTags)
                .WhereElementIsElementType()
                .Any();

            if (canTagRoomsInView && !hasRoomTagType)
            {
                result.WarningMessage = "No Room Tag family is loaded in this project, so new tags could not be placed. Existing tags were still filtered and halftoned.";
            }
            else if (!canTagRoomsInView)
            {
                result.WarningMessage = "Active view is not a Floor Plan or Ceiling Plan — existing room tags were unhidden, deduplicated, and halftoned, but auto-tagging untagged rooms requires a Floor/Ceiling Plan view.";
            }

            using (var tx = new Transaction(doc, TxShowAndHalftone))
            {
                if (tx.Start() != TransactionStatus.Started)
                {
                    result.ErrorMessage = "Revit could not start a transaction in this document.";
                    return result;
                }

                try
                {
                    // Step 1: Unhide Room Tags category if hidden
                    if (needCategoryUnhide)
                    {
                        activeView.SetCategoryHidden(roomTagCat.Id, false);
                        result.CategoryUnhidden = true;
                    }

                    // Step 2: Build MEP Space spatial index for the active view (enforces max 1 Room Tag per Space)
                    var spaceIndex = new ViewSpaceIndex(doc, activeView);
                    result.DetectedSpaces = spaceIndex.Count;

                    // Step 3: Collect existing Room Tags in this view family & filter duplicates (Arch priority + 1 per Space)
                    HashSet<long> familyViewIds = GetRelatedViewIdValues(doc, activeView);
                    var tagById = new Dictionary<long, RoomTag>();
                    var existingCandidates = CollectExistingTagCandidates(doc, activeView, familyViewIds, spaceIndex, tagById);

                    var (keptExisting, duplicateExisting) = RoomTagDeduplicator.FilterExistingTags(existingCandidates);

                    // Unhide ONLY the winning kept tags that were hidden
                    var toUnhide = new List<ElementId>();
                    foreach (TagCandidateInfo k in keptExisting)
                    {
                        if (k.IsCurrentlyHidden && tagById.TryGetValue(k.ElementIdValue, out RoomTag rt) && rt.CanBeHidden(activeView))
                            toUnhide.Add(rt.Id);
                    }

                    // Hide any duplicate / stacked / orphaned tags that were currently visible
                    var toHide = new List<ElementId>();
                    foreach (TagCandidateInfo dup in duplicateExisting)
                    {
                        if (!dup.IsCurrentlyHidden && tagById.TryGetValue(dup.ElementIdValue, out RoomTag rt) && rt.CanBeHidden(activeView))
                            toHide.Add(rt.Id);
                    }

                    result.UnhiddenTags = SafeUnhideElements(activeView, toUnhide);
                    result.FilteredDuplicateTags = SafeHideElements(activeView, toHide);

                    doc.Regenerate();

                    // Refresh kept state & bounding boxes after unhide/hide so new placements avoid overlapping them
                    var keptList = new List<TagCandidateInfo>();
                    var claimedRoomKeys = new HashSet<string>(StringComparer.Ordinal);
                    var claimedSpaces = new HashSet<long>();

                    foreach (TagCandidateInfo k in keptExisting)
                    {
                        if (tagById.TryGetValue(k.ElementIdValue, out RoomTag rt))
                        {
                            k.ViewBox = GetViewPlanBox2D(rt, activeView);
                        }
                        keptList.Add(k);
                        if (!string.IsNullOrEmpty(k.TaggedRoomKey))
                            claimedRoomKeys.Add(k.TaggedRoomKey);
                        if (k.SpaceIdValue.HasValue)
                            claimedSpaces.Add(k.SpaceIdValue.Value);
                    }

                    // Step 4: Place new tags for untagged Host & Linked rooms (Architectural priority first, max 1 per Space)
                    if (canTagRoomsInView && hasRoomTagType)
                    {
                        PlacePrioritizedRoomTags(
                            doc,
                            planView,
                            spaceIndex,
                            keptList,
                            claimedRoomKeys,
                            claimedSpaces,
                            out int createdLinked,
                            out int createdHost,
                            out int skipped);

                        result.CreatedLinkedTags = createdLinked;
                        result.CreatedHostTags = createdHost;
                        result.SkippedRooms = skipped;

                        doc.Regenerate();

                        // Step 5: Final visual overlap check on currently visible tags in activeView
                        // (catches any newly placed tag whose actual rendered box landed on top of a higher-priority tag)
                        result.FilteredDuplicateTags += RunFinalVisibleDeduplicationPass(doc, activeView, spaceIndex);
                    }

                    // Step 6: Apply Halftone to every remaining visible RoomTag in activeView
                    ApplyHalftoneInTransaction(doc, activeView, enableHalftone: true, out int changed, out int alreadySet);
                    result.HalftonedTags = changed;
                    result.AlreadyHalftonedTags = alreadySet;
                    result.KeptTags = changed + alreadySet;

                    if (tx.Commit() != TransactionStatus.Committed)
                    {
                        result.ErrorMessage = "Revit could not commit the room tag changes.";
                        return result;
                    }

                    result.Success = true;
                    return result;
                }
                catch (Exception ex)
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();

                    result.ErrorMessage = ex.Message;
                    return result;
                }
            }
        }

        /// <summary>
        /// Dedicated command: scans visible Room Tags in the active view, filters out duplicate/stacked tags
        /// (keeping ONLY ONE per Room, per MEP Space, and per stacked location — prioritizing Architectural links),
        /// hides the duplicates cleanly, and does NOT create any new tags.
        /// </summary>
        public static RoomTagRunResult FilterDuplicateRoomTags(Document doc, View activeView)
        {
            var result = new RoomTagRunResult();

            if (!ValidateEditableView(doc, activeView, result))
                return result;

            using (var tx = new Transaction(doc, TxFilterDuplicates))
            {
                if (tx.Start() != TransactionStatus.Started)
                {
                    result.ErrorMessage = "Revit could not start a transaction in this document.";
                    return result;
                }

                try
                {
                    var spaceIndex = new ViewSpaceIndex(doc, activeView);
                    result.DetectedSpaces = spaceIndex.Count;

                    var tagById = new Dictionary<long, RoomTag>();
                    var visibleCandidates = CollectVisibleTagCandidates(doc, activeView, spaceIndex, tagById);

                    var (kept, filtered) = RoomTagDeduplicator.FilterExistingTags(visibleCandidates);
                    result.KeptTags = kept.Count;

                    var toHide = new List<ElementId>();
                    foreach (TagCandidateInfo dup in filtered)
                    {
                        if (tagById.TryGetValue(dup.ElementIdValue, out RoomTag rt) && rt.CanBeHidden(activeView))
                            toHide.Add(rt.Id);
                    }

                    result.FilteredDuplicateTags = SafeHideElements(activeView, toHide);

                    if (tx.Commit() != TransactionStatus.Committed)
                    {
                        result.ErrorMessage = "Revit could not commit the duplicate filtering changes.";
                        return result;
                    }

                    result.Success = true;
                    return result;
                }
                catch (Exception ex)
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();

                    result.ErrorMessage = ex.Message;
                    return result;
                }
            }
        }

        /// <summary>
        /// Applies or removes Halftone override on all visible Room Tags in the active view without creating new tags.
        /// Works in Floor Plans, Ceiling Plans, Sections, Elevations, and Callouts.
        /// </summary>
        public static RoomTagRunResult ApplyHalftoneOnly(Document doc, View activeView, bool enableHalftone)
        {
            var result = new RoomTagRunResult();

            if (!ValidateEditableView(doc, activeView, result))
                return result;

            string txName = enableHalftone ? TxApplyHalftone : TxResetHalftone;
            using (var tx = new Transaction(doc, txName))
            {
                if (tx.Start() != TransactionStatus.Started)
                {
                    result.ErrorMessage = "Revit could not start a transaction in this document.";
                    return result;
                }

                try
                {
                    ApplyHalftoneInTransaction(doc, activeView, enableHalftone, out int changed, out int alreadySet);
                    result.HalftonedTags = changed;
                    result.AlreadyHalftonedTags = alreadySet;

                    if (tx.Commit() != TransactionStatus.Committed)
                    {
                        result.ErrorMessage = "Revit could not commit the halftone override changes.";
                        return result;
                    }

                    result.Success = true;
                    return result;
                }
                catch (Exception ex)
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();

                    result.ErrorMessage = ex.Message;
                    return result;
                }
            }
        }

        /// <summary>
        /// Lightweight background halftone pass called from Idling when Auto-Halftone is enabled.
        /// Never creates a transaction unless at least one visible RoomTag is not yet halftoned.
        /// </summary>
        public static void AutoHalftoneActiveView(UIApplication uiApp)
        {
            if (uiApp?.ActiveUIDocument == null) return;

            Document doc = uiApp.ActiveUIDocument.Document;
            if (doc == null || doc.IsModifiable || doc.IsReadOnly || doc.IsFamilyDocument)
                return;

            try
            {
                View activeView = doc.ActiveView;
                if (activeView == null || activeView.IsTemplate || !activeView.AreGraphicsOverridesAllowed())
                    return;

                if (!FilteredElementCollector.IsViewValidForElementIteration(doc, activeView.Id))
                    return;

                Category cat = Category.GetCategory(doc, BuiltInCategory.OST_RoomTags);
                if (cat != null)
                {
                    using (OverrideGraphicSettings catOgs = activeView.GetCategoryOverrides(cat.Id))
                    {
                        if (catOgs != null && catOgs.Halftone)
                            return;
                    }
                }

                var toHalftone = new List<ElementId>();
                using (var collector = new FilteredElementCollector(doc, activeView.Id)
                    .OfCategory(BuiltInCategory.OST_RoomTags)
                    .WhereElementIsNotElementType())
                {
                    foreach (Element elem in collector)
                    {
                        if (!(elem is RoomTag)) continue;
                        using (OverrideGraphicSettings ogs = activeView.GetElementOverrides(elem.Id))
                        {
                            if (ogs != null && !ogs.Halftone)
                                toHalftone.Add(elem.Id);
                        }
                    }
                }

                if (toHalftone.Count == 0) return;

                using (var tx = new Transaction(doc, TxAutoHalftone))
                {
                    if (tx.Start() != TransactionStatus.Started) return;

                    foreach (ElementId id in toHalftone)
                    {
                        try
                        {
                            using (OverrideGraphicSettings ogs = activeView.GetElementOverrides(id))
                            {
                                ogs.SetHalftone(true);
                                activeView.SetElementOverrides(id, ogs);
                            }
                        }
                        catch { }
                    }

                    if (tx.Commit() != TransactionStatus.Committed)
                    {
                        uiApp.Application.WriteJournalComment("MK Room Tag Halftone: auto-halftone changes did not commit.", false);
                    }
                }
            }
            catch (Exception ex)
            {
                try
                {
                    uiApp.Application.WriteJournalComment("MK Room Tag Halftone: " + ex.Message, false);
                }
                catch { }
            }
        }

        private static bool ValidateEditableView(Document doc, View activeView, RoomTagRunResult result)
        {
            if (doc == null || activeView == null)
            {
                result.ErrorMessage = "No active Revit document or view.";
                return false;
            }

            if (doc.IsFamilyDocument)
            {
                result.ErrorMessage = "Open a project view (this tool does not run inside the Family Editor).";
                return false;
            }

            if (doc.IsReadOnly)
            {
                result.ErrorMessage = "The active document is read-only and cannot be modified.";
                return false;
            }

            if (activeView.IsTemplate || !activeView.AreGraphicsOverridesAllowed() ||
                !FilteredElementCollector.IsViewValidForElementIteration(doc, activeView.Id))
            {
                result.ErrorMessage = "Open a graphical project view (Floor Plan, Reflected Ceiling Plan, Section, or Elevation).";
                return false;
            }

            return true;
        }

        private static List<TagCandidateInfo> CollectExistingTagCandidates(
            Document doc,
            View activeView,
            HashSet<long> familyViewIds,
            ViewSpaceIndex spaceIndex,
            Dictionary<long, RoomTag> tagById)
        {
            var list = new List<TagCandidateInfo>();

            using (var allTagsCollector = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_RoomTags)
                .WhereElementIsNotElementType())
            {
                foreach (RoomTag tag in allTagsCollector.OfType<RoomTag>())
                {
                    if (!familyViewIds.Contains(RevitCompat.GetIdValue(tag.OwnerViewId)))
                        continue;

                    list.Add(BuildTagCandidate(doc, activeView, tag, spaceIndex, tagById));
                }
            }

            return list;
        }

        private static List<TagCandidateInfo> CollectVisibleTagCandidates(
            Document doc,
            View activeView,
            ViewSpaceIndex spaceIndex,
            Dictionary<long, RoomTag> tagById)
        {
            var list = new List<TagCandidateInfo>();

            using (var visibleCollector = new FilteredElementCollector(doc, activeView.Id)
                .OfCategory(BuiltInCategory.OST_RoomTags)
                .WhereElementIsNotElementType())
            {
                foreach (RoomTag tag in visibleCollector.OfType<RoomTag>())
                {
                    list.Add(BuildTagCandidate(doc, activeView, tag, spaceIndex, tagById));
                }
            }

            return list;
        }

        private static TagCandidateInfo BuildTagCandidate(
            Document doc,
            View activeView,
            RoomTag tag,
            ViewSpaceIndex spaceIndex,
            Dictionary<long, RoomTag> tagById)
        {
            long idVal = RevitCompat.GetIdValue(tag.Id);
            tagById[idVal] = tag;

            RevitCompat.InspectRoomTagSource(
                doc,
                tag,
                out long linkInstIdVal,
                out string sourceName,
                out int priority,
                out XYZ hostPoint,
                out bool hasValidName);

            long? spaceId = hostPoint != null ? spaceIndex.FindSpaceIdAtPoint(hostPoint) : null;

            return new TagCandidateInfo
            {
                ElementIdValue = idVal,
                TaggedRoomKey = (!tag.IsOrphaned && tag.TaggedRoomId != null)
                    ? RevitCompat.MakeLinkKey(tag.TaggedRoomId)
                    : string.Empty,
                SpaceIdValue = spaceId,
                LinkInstanceIdValue = linkInstIdVal,
                SourceName = sourceName,
                SourcePriority = priority,
                IsOrphaned = tag.IsOrphaned,
                IsCurrentlyHidden = tag.IsHidden(activeView),
                HasValidRoomName = hasValidName,
                X = hostPoint?.X ?? 0.0,
                Y = hostPoint?.Y ?? 0.0,
                ViewBox = GetViewPlanBox2D(tag, activeView)
            };
        }

        private static PlanBox2D GetViewPlanBox2D(RoomTag tag, View activeView)
        {
            try
            {
                BoundingBoxXYZ bb = tag.get_BoundingBox(activeView);
                if (bb != null && bb.Max.X > bb.Min.X && bb.Max.Y > bb.Min.Y)
                {
                    return new PlanBox2D(bb.Min.X, bb.Min.Y, bb.Max.X, bb.Max.Y);
                }
            }
            catch { }

            return default;
        }

        private sealed class PendingRoomPlacement
        {
            public LinkElementId LinkElementId { get; set; }
            public TagCandidateInfo Candidate { get; set; }
            public XYZ HostPoint { get; set; }
            public bool IsFromLink { get; set; }
        }

        private static void PlacePrioritizedRoomTags(
            Document hostDoc,
            ViewPlan planView,
            ViewSpaceIndex spaceIndex,
            List<TagCandidateInfo> keptList,
            HashSet<string> claimedRoomKeys,
            HashSet<long> claimedSpaces,
            out int createdLinked,
            out int createdHost,
            out int skipped)
        {
            createdLinked = 0;
            createdHost = 0;
            skipped = 0;

            var candidates = new List<PendingRoomPlacement>();

            // 1. Gather candidate rooms from ALL visible Linked Models (scored by Architectural priority)
            using (var linkCollector = new FilteredElementCollector(hostDoc, planView.Id)
                .OfClass(typeof(RevitLinkInstance)))
            {
                foreach (RevitLinkInstance linkInst in linkCollector.OfType<RevitLinkInstance>())
                {
                    Document linkDoc = linkInst.GetLinkDocument();
                    if (linkDoc == null) continue;

                    string linkLabel = (linkInst.Name ?? string.Empty) + " " + (linkDoc.Title ?? string.Empty);
                    int linkPriority = RoomTagDeduplicator.ComputeSourcePriority(isFromLink: true, linkNameOrTitle: linkLabel);
                    long linkInstIdVal = RevitCompat.GetIdValue(linkInst.Id);
                    Transform xf = linkInst.GetTotalTransform();

#if REVIT2024_OR_GREATER
                    using (var linkedRooms = new FilteredElementCollector(hostDoc, planView.Id, linkInst.Id)
                        .OfCategory(BuiltInCategory.OST_Rooms)
                        .WhereElementIsNotElementType())
                    {
                        GatherRoomCandidates(hostDoc, planView, linkedRooms.OfType<Room>(), linkInst, linkInstIdVal, linkLabel, linkPriority, xf, spaceIndex, filterByPlanRange: false, candidates);
                    }
#else
                    using (var linkedRooms = new FilteredElementCollector(linkDoc)
                        .OfCategory(BuiltInCategory.OST_Rooms)
                        .WhereElementIsNotElementType())
                    {
                        GatherRoomCandidates(hostDoc, planView, linkedRooms.OfType<Room>(), linkInst, linkInstIdVal, linkLabel, linkPriority, xf, spaceIndex, filterByPlanRange: true, candidates);
                    }
#endif
                }
            }

            // 2. Gather candidate rooms from Host Model
            int hostPriority = RoomTagDeduplicator.ComputeSourcePriority(isFromLink: false, linkNameOrTitle: hostDoc.Title);
            using (var hostRooms = new FilteredElementCollector(hostDoc, planView.Id)
                .OfCategory(BuiltInCategory.OST_Rooms)
                .WhereElementIsNotElementType())
            {
                GatherRoomCandidates(hostDoc, planView, hostRooms.OfType<Room>(), null, -1, hostDoc.Title, hostPriority, Transform.Identity, spaceIndex, filterByPlanRange: false, candidates);
            }

            // 3. Sort ALL candidate rooms by Architectural priority DESC so Arch link rooms claim each Space/location FIRST!
            candidates.Sort((a, b) =>
            {
                int cmp = b.Candidate.SourcePriority.CompareTo(a.Candidate.SourcePriority);
                if (cmp != 0) return cmp;
                cmp = b.Candidate.HasValidRoomName.CompareTo(a.Candidate.HasValidRoomName);
                if (cmp != 0) return cmp;
                return a.Candidate.ElementIdValue.CompareTo(b.Candidate.ElementIdValue);
            });

            // 4. Place at most ONE Room Tag per Room, per MEP Space, and per overlapping stack
            foreach (PendingRoomPlacement item in candidates)
            {
                if (RoomTagDeduplicator.IsDuplicateOfKept(item.Candidate, keptList, claimedRoomKeys, claimedSpaces))
                    continue;

                try
                {
                    RoomTag newTag = hostDoc.Create.NewRoomTag(
                        item.LinkElementId,
                        new UV(item.HostPoint.X, item.HostPoint.Y),
                        planView.Id);

                    if (newTag != null)
                    {
                        if (newTag.IsOrphaned)
                        {
                            try { hostDoc.Delete(newTag.Id); } catch { }
                            skipped++;
                        }
                        else
                        {
                            item.Candidate.ElementIdValue = RevitCompat.GetIdValue(newTag.Id);
                            keptList.Add(item.Candidate);
                            if (!string.IsNullOrEmpty(item.Candidate.TaggedRoomKey))
                                claimedRoomKeys.Add(item.Candidate.TaggedRoomKey);
                            if (item.Candidate.SpaceIdValue.HasValue)
                                claimedSpaces.Add(item.Candidate.SpaceIdValue.Value);

                            if (item.IsFromLink) createdLinked++;
                            else createdHost++;
                        }
                    }
                    else
                    {
                        skipped++;
                    }
                }
                catch
                {
                    skipped++;
                }
            }
        }

        private static void GatherRoomCandidates(
            Document hostDoc,
            ViewPlan planView,
            IEnumerable<Room> rooms,
            RevitLinkInstance linkInstance,
            long linkInstIdVal,
            string sourceName,
            int priority,
            Transform xf,
            ViewSpaceIndex spaceIndex,
            bool filterByPlanRange,
            List<PendingRoomPlacement> output)
        {
            foreach (Room room in rooms)
            {
                if (room == null || room.Area <= 0.0) continue;

                XYZ hostPoint;
                if (filterByPlanRange)
                {
                    if (!RevitCompat.IsRoomVisibleInPlanView(hostDoc, planView, room, xf, out hostPoint))
                        continue;
                }
                else
                {
                    if (!(room.Location is LocationPoint lp)) continue;
                    hostPoint = xf.OfPoint(lp.Point);
                }

                LinkElementId lid = linkInstance != null
                    ? new LinkElementId(linkInstance.Id, room.Id)
                    : new LinkElementId(room.Id);

                string key = RevitCompat.MakeLinkKey(lid);
                long? spaceId = spaceIndex.FindSpaceIdAtPoint(hostPoint);

                output.Add(new PendingRoomPlacement
                {
                    LinkElementId = lid,
                    HostPoint = hostPoint,
                    IsFromLink = linkInstance != null,
                    Candidate = new TagCandidateInfo
                    {
                        ElementIdValue = RevitCompat.GetIdValue(room.Id),
                        TaggedRoomKey = key,
                        SpaceIdValue = spaceId,
                        LinkInstanceIdValue = linkInstIdVal,
                        SourceName = sourceName,
                        SourcePriority = priority,
                        IsOrphaned = false,
                        IsCurrentlyHidden = false,
                        HasValidRoomName = !string.IsNullOrWhiteSpace(room.Name),
                        X = hostPoint.X,
                        Y = hostPoint.Y
                    }
                });
            }
        }

        private static int RunFinalVisibleDeduplicationPass(Document doc, View activeView, ViewSpaceIndex spaceIndex)
        {
            var tagById = new Dictionary<long, RoomTag>();
            var visibleCandidates = CollectVisibleTagCandidates(doc, activeView, spaceIndex, tagById);
            if (visibleCandidates.Count <= 1) return 0;

            var (_, filtered) = RoomTagDeduplicator.FilterExistingTags(visibleCandidates);
            if (filtered.Count == 0) return 0;

            var toHide = new List<ElementId>();
            foreach (TagCandidateInfo dup in filtered)
            {
                if (tagById.TryGetValue(dup.ElementIdValue, out RoomTag rt) && rt.CanBeHidden(activeView))
                    toHide.Add(rt.Id);
            }

            return SafeHideElements(activeView, toHide);
        }

        private static int SafeUnhideElements(View activeView, List<ElementId> ids)
        {
            if (ids == null || ids.Count == 0) return 0;
            try
            {
                activeView.UnhideElements(ids);
                return ids.Count;
            }
            catch
            {
                int count = 0;
                foreach (ElementId id in ids)
                {
                    try
                    {
                        activeView.UnhideElements(new List<ElementId> { id });
                        count++;
                    }
                    catch { }
                }
                return count;
            }
        }

        private static int SafeHideElements(View activeView, List<ElementId> ids)
        {
            if (ids == null || ids.Count == 0) return 0;
            try
            {
                activeView.HideElements(ids);
                return ids.Count;
            }
            catch
            {
                int count = 0;
                foreach (ElementId id in ids)
                {
                    try
                    {
                        activeView.HideElements(new List<ElementId> { id });
                        count++;
                    }
                    catch { }
                }
                return count;
            }
        }

        private static HashSet<long> GetRelatedViewIdValues(Document doc, View activeView)
        {
            ElementId primaryId = activeView.GetPrimaryViewId();
            View primaryView = (primaryId != null && primaryId != ElementId.InvalidElementId)
                ? (doc.GetElement(primaryId) as View ?? activeView)
                : activeView;

            var ids = new HashSet<long> { RevitCompat.GetIdValue(primaryView.Id) };
            ICollection<ElementId> dependents = primaryView.GetDependentViewIds();
            if (dependents != null)
            {
                foreach (ElementId depId in dependents)
                {
                    ids.Add(RevitCompat.GetIdValue(depId));
                }
            }
            return ids;
        }

        private static void ApplyHalftoneInTransaction(Document doc, View activeView, bool enableHalftone, out int changed, out int alreadyMatching)
        {
            changed = 0;
            alreadyMatching = 0;

            using (var collector = new FilteredElementCollector(doc, activeView.Id)
                .OfCategory(BuiltInCategory.OST_RoomTags)
                .WhereElementIsNotElementType())
            {
                foreach (RoomTag tag in collector.OfType<RoomTag>())
                {
                    try
                    {
                        using (OverrideGraphicSettings ogs = activeView.GetElementOverrides(tag.Id))
                        {
                            if (ogs.Halftone == enableHalftone)
                            {
                                alreadyMatching++;
                                continue;
                            }

                            ogs.SetHalftone(enableHalftone);
                            activeView.SetElementOverrides(tag.Id, ogs);
                            changed++;
                        }
                    }
                    catch { }
                }
            }
        }
    }
}

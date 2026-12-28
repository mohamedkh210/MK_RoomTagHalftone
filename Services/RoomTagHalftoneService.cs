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
        public int HalftonedTags { get; set; }
        public int AlreadyHalftonedTags { get; set; }
        public int SkippedRooms { get; set; }
        public bool CategoryUnhidden { get; set; }
        public string ErrorMessage { get; set; }
        public string WarningMessage { get; set; }

        public int TotalCreated => CreatedHostTags + CreatedLinkedTags;
    }

    /// <summary>
    /// Core engine for showing hidden room tags, tagging untagged host and linked rooms,
    /// and applying/resetting halftone graphic overrides across Revit 2021-2026.
    /// </summary>
    public static class RoomTagHalftoneService
    {
        public const string TxShowAndHalftone = "MK Show & Halftone Room Tags";
        public const string TxApplyHalftone = "MK Halftone Room Tags";
        public const string TxResetHalftone = "MK Reset Room Tag Halftone";
        public const string TxAutoHalftone = "MK Auto-Halftone Room Tags";

        public static bool IsOwnTransactionName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.Equals(TxShowAndHalftone, StringComparison.OrdinalIgnoreCase)
                || name.Equals(TxApplyHalftone, StringComparison.OrdinalIgnoreCase)
                || name.Equals(TxResetHalftone, StringComparison.OrdinalIgnoreCase)
                || name.Equals(TxAutoHalftone, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Full workflow:
        /// 1. Ensures Room Tags category is visible (reporting exact View Template if locked).
        /// 2. Unhides all element-hidden room tags in the active view.
        /// 3. Tags all untagged rooms in the host model AND visible linked architectural models (Revit 2021-2026).
        /// 4. Applies Halftone graphic override to every room tag in the active view.
        /// </summary>
        public static RoomTagRunResult ShowTagAndHalftone(Document doc, View activeView)
        {
            var result = new RoomTagRunResult();

            if (doc == null || activeView == null)
            {
                result.ErrorMessage = "No active Revit document or view.";
                return result;
            }

            if (doc.IsFamilyDocument)
            {
                result.ErrorMessage = "Open a project view (this tool does not run inside the Family Editor).";
                return result;
            }

            if (doc.IsReadOnly)
            {
                result.ErrorMessage = "The active document is read-only and cannot be modified.";
                return result;
            }

            if (activeView.IsTemplate || !activeView.AreGraphicsOverridesAllowed() ||
                !FilteredElementCollector.IsViewValidForElementIteration(doc, activeView.Id))
            {
                result.ErrorMessage = "Open a graphical project view (Floor Plan, Reflected Ceiling Plan, Section, or Elevation).";
                return result;
            }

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
                result.WarningMessage = "No Room Tag family is loaded in this project, so new tags could not be placed. Existing tags were still processed.";
            }
            else if (!canTagRoomsInView)
            {
                result.WarningMessage = "Active view is not a Floor Plan or Ceiling Plan — existing room tags were unhidden and halftoned, but auto-tagging untagged rooms requires a Floor/Ceiling Plan view.";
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

                    // Step 2: Gather primary + dependent views to avoid duplicate tagging
                    HashSet<long> familyViewIds = GetRelatedViewIdValues(doc, activeView);
                    var taggedRoomKeys = new HashSet<string>(StringComparer.Ordinal);
                    var hiddenTagIds = new List<ElementId>();

                    using (var allTagsCollector = new FilteredElementCollector(doc)
                        .OfCategory(BuiltInCategory.OST_RoomTags)
                        .WhereElementIsNotElementType())
                    {
                        foreach (RoomTag tag in allTagsCollector.OfType<RoomTag>())
                        {
                            if (!familyViewIds.Contains(RevitCompat.GetIdValue(tag.OwnerViewId)))
                                continue;

                            if (!tag.IsOrphaned && tag.TaggedRoomId != null)
                            {
                                string key = RevitCompat.MakeLinkKey(tag.TaggedRoomId);
                                if (!string.IsNullOrEmpty(key))
                                    taggedRoomKeys.Add(key);
                            }

                            if (tag.IsHidden(activeView) && tag.CanBeHidden(activeView))
                            {
                                hiddenTagIds.Add(tag.Id);
                            }
                        }
                    }

                    // Step 3: Unhide individually hidden Room Tags
                    if (hiddenTagIds.Count > 0)
                    {
                        try
                        {
                            activeView.UnhideElements(hiddenTagIds);
                            result.UnhiddenTags = hiddenTagIds.Count;
                        }
                        catch
                        {
                            // Fallback: unhide one-by-one so one problematic element never blocks others
                            foreach (ElementId id in hiddenTagIds)
                            {
                                try
                                {
                                    activeView.UnhideElements(new List<ElementId> { id });
                                    result.UnhiddenTags++;
                                }
                                catch { }
                            }
                        }
                    }

                    doc.Regenerate();

                    // Step 4: Place new tags for untagged Host & Linked rooms (Floor/Ceiling/Engineering Plans only)
                    if (canTagRoomsInView && hasRoomTagType)
                    {
                        // 4a. Host rooms visible in planView
                        using (var hostRooms = new FilteredElementCollector(doc, planView.Id)
                            .OfCategory(BuiltInCategory.OST_Rooms)
                            .WhereElementIsNotElementType())
                        {
                            (int created, int skipped) = PlaceTagsFromCollector(doc, planView, hostRooms.OfType<Room>(), null, taggedRoomKeys, filterByPlanRange: false);
                            result.CreatedHostTags += created;
                            result.SkippedRooms += skipped;
                        }

                        // 4b. Linked architectural rooms (Works on Revit 2021-2026!)
                        using (var linkCollector = new FilteredElementCollector(doc, planView.Id)
                            .OfClass(typeof(RevitLinkInstance)))
                        {
                            foreach (RevitLinkInstance linkInst in linkCollector.OfType<RevitLinkInstance>())
                            {
                                Document linkDoc = linkInst.GetLinkDocument();
                                if (linkDoc == null) continue;

#if REVIT2024_OR_GREATER
                                using (var linkedRooms = new FilteredElementCollector(doc, planView.Id, linkInst.Id)
                                    .OfCategory(BuiltInCategory.OST_Rooms)
                                    .WhereElementIsNotElementType())
                                {
                                    (int created, int skipped) = PlaceTagsFromCollector(doc, planView, linkedRooms.OfType<Room>(), linkInst, taggedRoomKeys, filterByPlanRange: false);
                                    result.CreatedLinkedTags += created;
                                    result.SkippedRooms += skipped;
                                }
#else
                                // Revit 2021-2023: collect rooms from linkDoc and filter by active plan ViewRange + CropBox
                                using (var linkedRooms = new FilteredElementCollector(linkDoc)
                                    .OfCategory(BuiltInCategory.OST_Rooms)
                                    .WhereElementIsNotElementType())
                                {
                                    (int created, int skipped) = PlaceTagsFromCollector(doc, planView, linkedRooms.OfType<Room>(), linkInst, taggedRoomKeys, filterByPlanRange: true);
                                    result.CreatedLinkedTags += created;
                                    result.SkippedRooms += skipped;
                                }
#endif
                            }
                        }

                        doc.Regenerate();
                    }

                    // Step 5: Apply Halftone to every visible RoomTag in activeView
                    ApplyHalftoneInTransaction(doc, activeView, enableHalftone: true, out int changed, out int alreadySet);
                    result.HalftonedTags = changed;
                    result.AlreadyHalftonedTags = alreadySet;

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
        /// Applies or removes Halftone override on all visible Room Tags in the active view without creating new tags.
        /// Works in Floor Plans, Ceiling Plans, Sections, Elevations, and Callouts.
        /// </summary>
        public static RoomTagRunResult ApplyHalftoneOnly(Document doc, View activeView, bool enableHalftone)
        {
            var result = new RoomTagRunResult();

            if (doc == null || activeView == null)
            {
                result.ErrorMessage = "No active Revit document or view.";
                return result;
            }

            if (doc.IsFamilyDocument || doc.IsReadOnly || activeView.IsTemplate ||
                !activeView.AreGraphicsOverridesAllowed() ||
                !FilteredElementCollector.IsViewValidForElementIteration(doc, activeView.Id))
            {
                result.ErrorMessage = "Open an editable graphical project view (Plan, Section, or Elevation).";
                return result;
            }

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

                // If the Room Tags category is already halftoned at category level, no per-element work needed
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
                        catch
                        {
                            // Ignore individual element override errors
                        }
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

        private static (int created, int skipped) PlaceTagsFromCollector(
            Document hostDoc,
            ViewPlan planView,
            IEnumerable<Room> rooms,
            RevitLinkInstance linkInstance,
            HashSet<string> taggedRoomKeys,
            bool filterByPlanRange)
        {
            int created = 0;
            int skipped = 0;
            Transform xf = linkInstance != null ? linkInstance.GetTotalTransform() : Transform.Identity;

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

                LinkElementId linkElementId = linkInstance != null
                    ? new LinkElementId(linkInstance.Id, room.Id)
                    : new LinkElementId(room.Id);

                string key = RevitCompat.MakeLinkKey(linkElementId);
                if (!taggedRoomKeys.Add(key))
                    continue;

                try
                {
                    RoomTag newTag = hostDoc.Create.NewRoomTag(linkElementId, new UV(hostPoint.X, hostPoint.Y), planView.Id);
                    if (newTag != null)
                    {
                        if (newTag.IsOrphaned)
                        {
                            try { hostDoc.Delete(newTag.Id); } catch { }
                            skipped++;
                        }
                        else
                        {
                            created++;
                        }
                    }
                    else
                    {
                        skipped++;
                    }
                }
                catch
                {
                    // One unplaced/out-of-phase/out-of-crop room must never abort tagging the rest
                    skipped++;
                }
            }

            return (created, skipped);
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
                    catch
                    {
                        // Skip elements that cannot accept graphic overrides in this view
                    }
                }
            }
        }
    }
}

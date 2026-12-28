using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using MK.Revit.RoomTagHalftone.Helpers;
using MK.Revit.RoomTagHalftone.Services;

namespace MK.Revit.RoomTagHalftone
{
    /// <summary>
    /// Primary 1-click command: unhides Room Tags (category & elements), filters duplicate/stacked tags
    /// (keeping 1 Architectural tag per Room & per MEP Space), tags untagged rooms (max 1 per Space),
    /// and applies Halftone graphic override to all visible room tags in the active view.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ShowAndHalftoneCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application?.ActiveUIDocument;
            if (uidoc == null)
            {
                TaskDialog.Show("MK Room Tag Halftone", "Open a Revit project view first.");
                return Result.Cancelled;
            }

            Document doc = uidoc.Document;
            View activeView = doc.ActiveView;

            RoomTagRunResult res = RoomTagHalftoneService.ShowTagAndHalftone(doc, activeView);
            if (!res.Success)
            {
                TaskDialog.Show("MK Room Tag Halftone", res.ErrorMessage ?? "Operation could not be completed.");
                return Result.Cancelled;
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Active View: {activeView.Name}");
            sb.AppendLine();
            sb.AppendLine($"• Created Room Tags: {res.TotalCreated}  (Arch/Linked: {res.CreatedLinkedTags}, Host: {res.CreatedHostTags})");
            sb.AppendLine($"• Unhidden Room Tags: {res.UnhiddenTags}" + (res.CategoryUnhidden ? "  (+ Room Tags category turned ON)" : ""));
            sb.AppendLine($"• Filtered Duplicates (Hidden): {res.FilteredDuplicateTags}  (1 Arch tag kept per Room/Space)");
            sb.AppendLine($"• Applied Halftone: {res.HalftonedTags}  (Already halftone: {res.AlreadyHalftonedTags})");

            if (res.DetectedSpaces > 0)
            {
                sb.AppendLine($"• MEP Spaces in View: {res.DetectedSpaces}  (enforced max 1 Room Tag per Space)");
            }

            if (res.SkippedRooms > 0)
            {
                sb.AppendLine($"• Skipped Rooms: {res.SkippedRooms}  (unplaced, phase mismatch, or outside crop)");
            }

            if (!string.IsNullOrWhiteSpace(res.WarningMessage))
            {
                sb.AppendLine();
                sb.AppendLine("Note: " + res.WarningMessage);
            }

            TaskDialog.Show("MK Room Tag Halftone", sb.ToString().TrimEnd());
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// Filters duplicate/overlapping Room Tags in the active view so only ONE Architectural tag remains visible
    /// per Room and per MEP Space — without creating any new tags.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FilterDuplicatesCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application?.ActiveUIDocument;
            if (uidoc == null)
            {
                TaskDialog.Show("MK Room Tag Halftone", "Open a Revit project view first.");
                return Result.Cancelled;
            }

            Document doc = uidoc.Document;
            View activeView = doc.ActiveView;

            RoomTagRunResult res = RoomTagHalftoneService.FilterDuplicateRoomTags(doc, activeView);
            if (!res.Success)
            {
                TaskDialog.Show("MK Room Tag Halftone", res.ErrorMessage ?? "Operation could not be completed.");
                return Result.Cancelled;
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Active View: {activeView.Name}");
            sb.AppendLine();
            sb.AppendLine($"• Kept Visible Room Tags: {res.KeptTags}  (Architectural priority)");
            sb.AppendLine($"• Duplicate/Overlapping Tags Hidden: {res.FilteredDuplicateTags}");
            if (res.DetectedSpaces > 0)
            {
                sb.AppendLine($"• MEP Spaces Enforced (max 1 tag/Space): {res.DetectedSpaces}");
            }

            TaskDialog.Show("MK Room Tag Halftone — Filter Duplicates", sb.ToString().TrimEnd());
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// Applies Halftone override to existing visible Room Tags in the active view without creating new tags.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class HalftoneOnlyCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application?.ActiveUIDocument;
            if (uidoc == null)
            {
                TaskDialog.Show("MK Room Tag Halftone", "Open a Revit project view first.");
                return Result.Cancelled;
            }

            Document doc = uidoc.Document;
            View activeView = doc.ActiveView;

            RoomTagRunResult res = RoomTagHalftoneService.ApplyHalftoneOnly(doc, activeView, enableHalftone: true);
            if (!res.Success)
            {
                TaskDialog.Show("MK Room Tag Halftone", res.ErrorMessage ?? "Operation could not be completed.");
                return Result.Cancelled;
            }

            TaskDialog.Show(
                "MK Room Tag Halftone",
                $"Active View: {activeView.Name}\n\n" +
                $"• Applied Halftone: {res.HalftonedTags}\n" +
                $"• Already Halftone: {res.AlreadyHalftonedTags}");
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// Removes per-element Halftone override from all visible Room Tags in the active view.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ResetHalftoneCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application?.ActiveUIDocument;
            if (uidoc == null)
            {
                TaskDialog.Show("MK Room Tag Halftone", "Open a Revit project view first.");
                return Result.Cancelled;
            }

            Document doc = uidoc.Document;
            View activeView = doc.ActiveView;

            RoomTagRunResult res = RoomTagHalftoneService.ApplyHalftoneOnly(doc, activeView, enableHalftone: false);
            if (!res.Success)
            {
                TaskDialog.Show("MK Room Tag Halftone", res.ErrorMessage ?? "Operation could not be completed.");
                return Result.Cancelled;
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Active View: {activeView.Name}");
            sb.AppendLine();
            sb.AppendLine($"• Halftone Removed: {res.HalftonedTags}");
            sb.AppendLine($"• Already Normal: {res.AlreadyHalftonedTags}");

            if (SettingsManager.AutoHalftoneEnabled)
            {
                sb.AppendLine();
                sb.AppendLine("Tip: Auto-Halftone is currently ON. Toggle it OFF from the dropdown if you want room tags to stay non-halftone when re-activating this view.");
            }

            TaskDialog.Show("MK Room Tag Halftone", sb.ToString().TrimEnd());
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// Toggles automatic background room-tag halftoning on view activation and new tag placement.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class ToggleAutoHalftoneCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            bool nextState = !SettingsManager.AutoHalftoneEnabled;
            SettingsManager.AutoHalftoneEnabled = nextState;
            App.RefreshAutoToggleButton(nextState);

            string statusText = nextState
                ? "Auto-Halftone is now ON.\n\nRoom tags in activated views and newly placed room tags will automatically receive halftone."
                : "Auto-Halftone is now OFF.\n\nRoom tags will only be modified when you run commands manually from MK Add-ins.";

            TaskDialog.Show("MK Room Tag Halftone", statusText);
            return Result.Succeeded;
        }
    }
}

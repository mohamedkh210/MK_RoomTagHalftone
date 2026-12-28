using System;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using MK.Revit.RoomTagHalftone.Helpers;
using MK.Revit.RoomTagHalftone.Services;

namespace MK.Revit.RoomTagHalftone
{
    public class App : IExternalApplication
    {
        private const string PanelName = "MK Add-ins";

        private bool _pendingAutoHalftone = true;
        private static PushButton _autoToggleButton;

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                RibbonPanel panel = application
                    .GetRibbonPanels()
                    .FirstOrDefault(p => p.Name.Equals(PanelName, StringComparison.OrdinalIgnoreCase))
                    ?? application.CreateRibbonPanel(PanelName);

                string assemblyPath = Assembly.GetExecutingAssembly().Location;

                var splitData = new SplitButtonData("MK_RoomTagHalftone_Split", "Room Tag\nHalftone");
                var splitButton = panel.AddItem(splitData) as SplitButton;

                if (splitButton != null)
                {
                    // 1. Primary default action: Show + Deduplicate (Arch / 1 per Space) + Tag + Halftone
                    var mainBtnData = new PushButtonData(
                        "MK_RoomTagHalftone_MainBtn",
                        "Room Tag\nHalftone",
                        assemblyPath,
                        typeof(ShowAndHalftoneCommand).FullName)
                    {
                        ToolTip = "MK Room Tag Halftone — Show, Deduplicate (Arch Priority / 1 per Space), Auto-Tag & Halftone",
                        LongDescription = "Unhides Room Tags, filters duplicate/stacked tags to keep only ONE Architectural Room Tag per Room and per MEP Space, tags untagged host & linked rooms (max 1 per Space), and applies Halftone override.",
                        LargeImage = IconHelper.CreateRoomTagHalftoneIcon(32),
                        Image = IconHelper.CreateRoomTagHalftoneIcon(16)
                    };
                    splitButton.AddPushButton(mainBtnData);

                    // 2. Filter duplicate/stacked room tags only (keep 1 Arch tag per Room/Space)
                    var filterDupData = new PushButtonData(
                        "MK_RoomTagHalftone_FilterDupBtn",
                        "Filter Duplicate\nRoom Tags",
                        assemblyPath,
                        typeof(FilterDuplicatesCommand).FullName)
                    {
                        ToolTip = "Filter duplicate/overlapping Room Tags in the active view, keeping only 1 Architectural tag per Room and per MEP Space.",
                        LargeImage = IconHelper.CreateFilterDuplicatesIcon(32),
                        Image = IconHelper.CreateFilterDuplicatesIcon(16)
                    };
                    splitButton.AddPushButton(filterDupData);

                    // 2. Halftone existing tags only (works on Plans, RCPs, Sections, Elevations)
                    var halftoneOnlyData = new PushButtonData(
                        "MK_RoomTagHalftone_OnlyBtn",
                        "Halftone\nExisting Tags",
                        assemblyPath,
                        typeof(HalftoneOnlyCommand).FullName)
                    {
                        ToolTip = "Apply Halftone to all visible Room Tags in the active view (Plans, Sections & Elevations).",
                        LargeImage = IconHelper.CreateHalftoneOnlyIcon(32),
                        Image = IconHelper.CreateHalftoneOnlyIcon(16)
                    };
                    splitButton.AddPushButton(halftoneOnlyData);

                    // 3. Reset halftone overrides in active view
                    var resetData = new PushButtonData(
                        "MK_RoomTagHalftone_ResetBtn",
                        "Reset Tag\nHalftone",
                        assemblyPath,
                        typeof(ResetHalftoneCommand).FullName)
                    {
                        ToolTip = "Remove per-element Halftone override from all visible Room Tags in the active view.",
                        LargeImage = IconHelper.CreateResetHalftoneIcon(32),
                        Image = IconHelper.CreateResetHalftoneIcon(16)
                    };
                    splitButton.AddPushButton(resetData);

                    // 4. Toggle Auto-Halftone ON/OFF
                    bool autoOn = SettingsManager.AutoHalftoneEnabled;
                    var autoData = new PushButtonData(
                        "MK_RoomTagHalftone_AutoBtn",
                        autoOn ? "Auto-Halftone:\nON" : "Auto-Halftone:\nOFF",
                        assemblyPath,
                        typeof(ToggleAutoHalftoneCommand).FullName)
                    {
                        ToolTip = "Toggle automatic halftoning of Room Tags on view activation and new tag placement.",
                        LargeImage = IconHelper.CreateAutoToggleIcon(32, autoOn),
                        Image = IconHelper.CreateAutoToggleIcon(16, autoOn)
                    };
                    _autoToggleButton = splitButton.AddPushButton(autoData);

                    // Keep the first button (Room Tag Halftone) pinned as the default top SplitButton action.
                    // Revit automatically sets Current to item[0] when IsSynchronizedWithCurrentItem = false.
                    splitButton.IsSynchronizedWithCurrentItem = false;
                }

                application.ViewActivated += OnViewActivated;
                application.ControlledApplication.DocumentChanged += OnDocumentChanged;
                application.Idling += OnIdling;

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("MK Room Tag Halftone - Startup Error", ex.Message);
                return Result.Failed;
            }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            application.ViewActivated -= OnViewActivated;
            application.ControlledApplication.DocumentChanged -= OnDocumentChanged;
            application.Idling -= OnIdling;
            _autoToggleButton = null;
            return Result.Succeeded;
        }

        internal static void RefreshAutoToggleButton(bool enabled)
        {
            if (_autoToggleButton == null) return;
            try
            {
                _autoToggleButton.ItemText = enabled ? "Auto-Halftone:\nON" : "Auto-Halftone:\nOFF";
                _autoToggleButton.LargeImage = IconHelper.CreateAutoToggleIcon(32, enabled);
                _autoToggleButton.Image = IconHelper.CreateAutoToggleIcon(16, enabled);
            }
            catch
            {
                // Non-fatal UI refresh failure
            }
        }

        private void OnViewActivated(object sender, ViewActivatedEventArgs e)
        {
            if (SettingsManager.AutoHalftoneEnabled)
                _pendingAutoHalftone = true;
        }

        private void OnDocumentChanged(object sender, DocumentChangedEventArgs e)
        {
            if (!SettingsManager.AutoHalftoneEnabled || _pendingAutoHalftone)
                return;

            // Never re-trigger from our own transactions (especially Reset Halftone!)
            var txNames = e.GetTransactionNames();
            if (txNames != null && txNames.Any(RoomTagHalftoneService.IsOwnTransactionName))
                return;

            using (var filter = new ElementCategoryFilter(BuiltInCategory.OST_RoomTags))
            {
                if (e.GetAddedElementIds(filter).Count > 0)
                {
                    _pendingAutoHalftone = true;
                }
            }
        }

        private void OnIdling(object sender, IdlingEventArgs e)
        {
            if (!_pendingAutoHalftone || !SettingsManager.AutoHalftoneEnabled)
                return;

            if (!(sender is UIApplication uiApp) || uiApp.ActiveUIDocument == null)
                return;

            Document doc = uiApp.ActiveUIDocument.Document;
            if (doc == null || doc.IsModifiable || doc.IsReadOnly)
                return;

            _pendingAutoHalftone = false;
            RoomTagHalftoneService.AutoHalftoneActiveView(uiApp);
        }
    }
}

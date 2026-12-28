# MK Room Tag Halftone (Revit 2021–2026)

A lightweight, production-ready **Autodesk Revit (2021–2026)** C# add-in for **Room Tag Visibility, Host & Linked Architectural Auto-Tagging, and Automatic Halftone Management**, built by **Muhammed Khalid Abd Elrasoul** (Electrical BIM Engineer).

Part of the [**MK Tools — Electrical BIM & CAD Automation Suite**](https://github.com/mohamedkh210/MK-Tools).

---

## Features

- **1-Click Show + Auto-Tag + Halftone (`Room Tag Halftone`):**
  - Automatically turns ON the **Room Tags** annotation category (or reports the exact controlling **View Template** name if locked).
  - Unhides all individually hidden Room Tags in the active view.
  - Detects and tags all untagged rooms in **both the Host Model and Linked Architectural Models** across **Revit 2021 through Revit 2026** (using native link-view collectors on Revit 2024–2026 and exact View Range + CropBox filtering on Revit 2021–2023).
  - Respects Primary & Dependent views to prevent duplicate tags.
  - Applies per-element **Halftone** graphic overrides to every visible Room Tag (works even when a View Template controls V/G overrides).
- **Halftone Existing Tags:** Apply Halftone to visible Room Tags in any graphical view (Floor Plans, Reflected Ceiling Plans, Sections, and Elevations) without creating new tags.
- **Reset Tag Halftone:** Restore normal (non-halftone) display on Room Tags in the active view in one click.
- **Toggleable Auto-Halftone (ON/OFF):** Optional background halftoning when switching views or placing new Room Tags, persisted per Windows user under `%APPDATA%\MK_BIM\MK_RoomTagHalftone\settings.ini`.
- **Unified MK Tools Ribbon:** Seamlessly integrates under **Add-Ins → MK Add-ins** alongside **MK SLD Generator**, **MK Tags Wizard**, and **MK Tray Draw**.

---

## Installation

### Option A — Standalone Setup (`MK_RoomTagHalftone_Setup_v1.0.0.zip`)
1. Download `MK_RoomTagHalftone_Setup_v1.0.0.zip` from [**Releases**](https://github.com/mohamedkh210/MK_RoomTagHalftone/releases/latest).
2. Close Autodesk Revit, extract the archive, and double-click **`Install_MK_RoomTagHalftone.bat`**.
3. Open Revit → **Add-Ins** tab → **MK Add-ins** panel → **Room Tag Halftone**.

### Option B — Full MK Tools Suite (`MK-Tools-Revit-v1.2.0.zip`)
Install all MK Revit Add-ins together from [**MK-Tools Releases**](https://github.com/mohamedkh210/MK-Tools/releases/latest).

### Option C — Build from Source
```powershell
powershell -ExecutionPolicy Bypass -File .\build-and-install.ps1
```
Requires .NET 8.0 SDK (for Revit 2025–2026 `net8.0-windows` and Revit 2021–2024 `net48` builds) and local Autodesk Revit API DLLs.

---

## Author
**Muhammed Khalid Abd Elrasoul** — Electrical BIM Engineer
- Portfolio: https://mohamedkh210.github.io/muhammed-khalid-portfolio/
- Suite: https://github.com/mohamedkh210/MK-Tools

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MK.Revit.RoomTagHalftone.Helpers
{
    /// <summary>
    /// Represents a 2D axis-aligned rectangle in plan coordinates (feet) for overlap testing.
    /// </summary>
    public readonly struct PlanBox2D
    {
        public double MinX { get; }
        public double MinY { get; }
        public double MaxX { get; }
        public double MaxY { get; }
        public bool IsValid => MaxX > MinX && MaxY > MinY;

        public PlanBox2D(double minX, double minY, double maxX, double maxY)
        {
            MinX = Math.Min(minX, maxX);
            MinY = Math.Min(minY, maxY);
            MaxX = Math.Max(minX, maxX);
            MaxY = Math.Max(minY, maxY);
        }

        public double Area => IsValid ? (MaxX - MinX) * (MaxY - MinY) : 0.0;

        /// <summary>
        /// Returns the fraction of the smaller box's area covered by the intersection [0..1].
        /// </summary>
        public double OverlapRatioWith(PlanBox2D other)
        {
            if (!IsValid || !other.IsValid) return 0.0;

            double ix = Math.Min(MaxX, other.MaxX) - Math.Max(MinX, other.MinX);
            double iy = Math.Min(MaxY, other.MaxY) - Math.Max(MinY, other.MinY);
            if (ix <= 0.0 || iy <= 0.0) return 0.0;

            double interArea = ix * iy;
            double minArea = Math.Min(Area, other.Area);
            return minArea > 1e-9 ? interArea / minArea : 0.0;
        }
    }

    /// <summary>
    /// Lightweight descriptor for an existing RoomTag or candidate Room used in pure deduplication logic.
    /// </summary>
    public sealed class TagCandidateInfo
    {
        public long ElementIdValue { get; set; }
        public string TaggedRoomKey { get; set; }
        public long? SpaceIdValue { get; set; }
        public long LinkInstanceIdValue { get; set; } = -1;
        public string SourceName { get; set; }
        public int SourcePriority { get; set; }
        public bool IsOrphaned { get; set; }
        public bool IsCurrentlyHidden { get; set; }
        public bool HasValidRoomName { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public PlanBox2D ViewBox { get; set; }
    }

    /// <summary>
    /// Pure, deterministic deduplication & Architectural-priority filter for Room Tags and MEP Spaces.
    /// Ensures at most ONE visible Room Tag per Room, per MEP Space, and per overlapping stack —
    /// always preferring tags from the Architectural linked model.
    /// </summary>
    public static class RoomTagDeduplicator
    {
        // Distance & visual overlap thresholds in Revit internal feet
        public const double CrossSourceStackToleranceFeet = 1.5;   // ~450 mm: rooms from different links at same spot
        public const double SameSourceStackToleranceFeet = 0.35;   // ~105 mm: duplicate tags literally stacked
        public const double CrossSourceBoxOverlapThreshold = 0.30; // 30% overlap between different sources (Arch vs MEP/Host)
        public const double SameSourceBoxOverlapThreshold = 0.65;  // 65% overlap for same-source stacked tags

        private static readonly Regex ArchTokenRegex = new Regex(
            @"(?<![A-Za-z0-9])(ARC|ARCH|AR|ARCHITECT|ARCHITECTURAL)(?![A-Za-z0-9])|معماري|معمار",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex InteriorTokenRegex = new Regex(
            @"(?<![A-Za-z0-9])(ID|INT|INTERIOR|INTERIORS)(?![A-Za-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NonArchDisciplineRegex = new Regex(
            @"(?<![A-Za-z0-9])(MEP|ELC|ELEC|ELECTRICAL|MECH|MECHANICAL|HVAC|PLB|PLUMB|PLUMBING|STR|ST|STRUCT|STRUCTURAL|FIRE|FF|FP|ICT|ELV|LV|MV|HV|BMS|FA|SECURITY|CIVIL|INFRA)(?![A-Za-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Computes source priority for a Room / RoomTag so Architectural linked models always win.
        /// Higher score = higher priority.
        /// </summary>
        public static int ComputeSourcePriority(bool isFromLink, string linkNameOrTitle)
        {
            if (!isFromLink)
            {
                // Host model (in MEP projects, host rooms rank below Architectural link, above MEP/STR links)
                return 45;
            }

            string text = linkNameOrTitle ?? string.Empty;
            bool isArch = ArchTokenRegex.IsMatch(text);
            bool isNonArch = NonArchDisciplineRegex.IsMatch(text);
            bool isInterior = InteriorTokenRegex.IsMatch(text);

            if (isArch && !isNonArch) return 100;      // Primary Architectural link
            if (isArch && isNonArch) return 80;        // Combined/federated link containing Arch
            if (isInterior && !isNonArch) return 75;   // Interior Design link
            if (!isNonArch) return 70;                 // Unlabeled linked model (likely Arch)
            return 25;                                 // Explicitly MEP / Structural / other discipline link
        }

        /// <summary>
        /// Evaluates existing tags in priority order, partitioning them into Kept (1 best Architectural tag per room/space/stack)
        /// and FilteredDuplicates (to be kept hidden or hidden in the active view).
        /// </summary>
        public static (List<TagCandidateInfo> kept, List<TagCandidateInfo> filtered) FilterExistingTags(
            IEnumerable<TagCandidateInfo> existingTags)
        {
            var kept = new List<TagCandidateInfo>();
            var filtered = new List<TagCandidateInfo>();

            if (existingTags == null) return (kept, filtered);

            // Sort best-first:
            // 1. Non-orphaned first
            // 2. Highest Architectural source priority first
            // 3. Valid room name first
            // 4. Currently visible first (avoid unnecessary hide/unhide churn when tied)
            // 5. Lowest ElementId for deterministic stability
            var ordered = existingTags
                .OrderBy(t => t.IsOrphaned ? 1 : 0)
                .ThenByDescending(t => t.SourcePriority)
                .ThenByDescending(t => t.HasValidRoomName ? 1 : 0)
                .ThenBy(t => t.IsCurrentlyHidden ? 1 : 0)
                .ThenBy(t => t.ElementIdValue)
                .ToList();

            var claimedRoomKeys = new HashSet<string>(StringComparer.Ordinal);
            var claimedSpaces = new HashSet<long>();

            foreach (TagCandidateInfo cand in ordered)
            {
                if (cand.IsOrphaned)
                {
                    filtered.Add(cand);
                    continue;
                }

                if (IsDuplicateOfKept(cand, kept, claimedRoomKeys, claimedSpaces))
                {
                    filtered.Add(cand);
                    continue;
                }

                kept.Add(cand);
                if (!string.IsNullOrEmpty(cand.TaggedRoomKey))
                    claimedRoomKeys.Add(cand.TaggedRoomKey);
                if (cand.SpaceIdValue.HasValue)
                    claimedSpaces.Add(cand.SpaceIdValue.Value);
            }

            return (kept, filtered);
        }

        /// <summary>
        /// Checks whether a candidate tag or room duplicates any already-kept tag
        /// by exact Room key, shared MEP Space, stacked coordinates, or overlapping tag head box.
        /// </summary>
        public static bool IsDuplicateOfKept(
            TagCandidateInfo candidate,
            IReadOnlyList<TagCandidateInfo> kept,
            HashSet<string> claimedRoomKeys,
            HashSet<long> claimedSpaces)
        {
            if (candidate == null) return true;

            // 1. Exact same Room (Host or LinkElementId)
            if (!string.IsNullOrEmpty(candidate.TaggedRoomKey) && claimedRoomKeys.Contains(candidate.TaggedRoomKey))
                return true;

            // 2. Same MEP Space (strictly max 1 Room Tag per MEP Space)
            if (candidate.SpaceIdValue.HasValue && claimedSpaces.Contains(candidate.SpaceIdValue.Value))
                return true;

            // 3. Spatial stacking / overlapping bounding boxes in the active view
            foreach (TagCandidateInfo existing in kept)
            {
                bool sameSource = candidate.LinkInstanceIdValue == existing.LinkInstanceIdValue;

                // Visual tag head bounding box overlap (catches duplicate stacked tags directly on top of each other)
                if (candidate.ViewBox.IsValid && existing.ViewBox.IsValid)
                {
                    double boxThreshold = sameSource ? SameSourceBoxOverlapThreshold : CrossSourceBoxOverlapThreshold;
                    if (candidate.ViewBox.OverlapRatioWith(existing.ViewBox) >= boxThreshold)
                        return true;
                }

                double dx = candidate.X - existing.X;
                double dy = candidate.Y - existing.Y;
                double distSq = dx * dx + dy * dy;

                double tol = sameSource ? SameSourceStackToleranceFeet : CrossSourceStackToleranceFeet;
                if (distSq <= tol * tol)
                    return true;
            }

            return false;
        }
    }
}

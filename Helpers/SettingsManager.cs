using System;
using System.IO;

namespace MK.Revit.RoomTagHalftone.Helpers
{
    /// <summary>
    /// Persists user preferences for MK Room Tag Halftone under %APPDATA%\MK_BIM\MK_RoomTagHalftone\.
    /// </summary>
    public static class SettingsManager
    {
        private static readonly string SettingsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MK_BIM",
            "MK_RoomTagHalftone");

        private static readonly string SettingsFile = Path.Combine(SettingsDir, "settings.ini");

        private static bool? _autoHalftoneEnabled;

        /// <summary>
        /// When true, room tags in activated views or newly placed room tags are automatically set to halftone.
        /// Defaults to true.
        /// </summary>
        public static bool AutoHalftoneEnabled
        {
            get
            {
                if (!_autoHalftoneEnabled.HasValue)
                {
                    _autoHalftoneEnabled = LoadAutoHalftone();
                }
                return _autoHalftoneEnabled.Value;
            }
            set
            {
                _autoHalftoneEnabled = value;
                SaveAutoHalftone(value);
            }
        }

        private static bool LoadAutoHalftone()
        {
            try
            {
                if (!File.Exists(SettingsFile)) return true;

                foreach (string rawLine in File.ReadAllLines(SettingsFile))
                {
                    string line = rawLine?.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;

                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    if (key.Equals("AutoHalftoneEnabled", StringComparison.OrdinalIgnoreCase) &&
                        bool.TryParse(val, out bool parsed))
                    {
                        return parsed;
                    }
                }
            }
            catch
            {
                // Fall back to default if settings file cannot be read
            }

            return true;
        }

        private static void SaveAutoHalftone(bool enabled)
        {
            try
            {
                Directory.CreateDirectory(SettingsDir);
                File.WriteAllText(SettingsFile,
                    "# MK Room Tag Halftone Settings" + Environment.NewLine +
                    $"AutoHalftoneEnabled={enabled}" + Environment.NewLine);
            }
            catch
            {
                // Non-fatal: keep in-memory value even if disk write fails
            }
        }
    }
}

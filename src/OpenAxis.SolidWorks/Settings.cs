using System;
using System.Collections.Generic;
using System.IO;

namespace OpenAxis.SolidWorks
{
    /// <summary>Which point the view orbits about.</summary>
    internal enum PivotFallback
    {
        ModelCenter,   // the part's center of mass
        ViewTarget,    // the point at the center of the viewport (middle-mouse style)
        WorldOrigin,   // world (0,0,0)
    }

    /// <summary>
    /// User configuration. Persisted as a flat <c>key=value</c> text file under
    /// <c>%APPDATA%\OpenAxis\solidworks.settings</c> so it can be hand-edited and needs no
    /// serializer dependency.
    /// </summary>
    internal sealed class Settings
    {
        public bool Enabled = true;
        public string ServerUrl = "ws://127.0.0.1:6607";

        // Which point the view rotates about (BEHAVIOR §6).
        public PivotFallback Fallback = PivotFallback.ModelCenter;

        // Kept as hand-editable knobs (not in the settings dialog).
        public bool ShowPivotIndicator = false;
        public bool RecenterOnPan = false;
        public double PartGain = 1.0, AssemblyGain = 0.8, PanGain = 1.0, ZoomGain = 1.0;
        public bool MoveDrawingSelection = true;
        public double ZoomDeadzone = 1.5, DrawingMoveGain = 0.30, DrawingViewGain = 0.60;
        // Timing in milliseconds, dominance ratios dimensionless.
        public int ZoomEngageMs=35, ZoomReleaseMs=55, PanTakeoverMs=25, PanMemoryMs=75;
        public int InputIdleResetMs=250, OrbitRefocusMs=250, DrawingZoomRefocusMs=200;
        public int OrbitMarkerMs=350, ManualMarkerMs=1000;
        public double ZoomDominance=1.25, PanDominance=1.80;
        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        private static string FilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "OpenAxis", "solidworks.settings");

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (var raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    s.Apply(key, val);
                }
            }
            catch { /* fall back to defaults */ }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var lines = new List<string>
                {
                    "# OpenAxis for SOLIDWORKS settings",
                    "enabled=" + Enabled,
                    "server_url=" + ServerUrl,
                    "pivot_fallback=" + Fallback,
                    "show_pivot_indicator=" + ShowPivotIndicator,
                    "recenter_on_pan=" + RecenterOnPan,
                    "part_gain=" + PartGain.ToString(Inv),
                    "assembly_gain=" + AssemblyGain.ToString(Inv),
                    "pan_gain=" + PanGain.ToString(Inv),
                    "zoom_gain=" + ZoomGain.ToString(Inv),
                    "move_drawing_selection=" + MoveDrawingSelection,
                    "zoom_deadzone=" + ZoomDeadzone.ToString(Inv),
                    "drawing_move_gain=" + DrawingMoveGain.ToString(Inv),
                    "drawing_view_gain=" + DrawingViewGain.ToString(Inv),
                    "zoom_engage_ms=" + ZoomEngageMs.ToString(Inv),
                    "zoom_release_ms=" + ZoomReleaseMs.ToString(Inv),
                    "pan_takeover_ms=" + PanTakeoverMs.ToString(Inv),
                    "pan_memory_ms=" + PanMemoryMs.ToString(Inv),
                    "input_idle_reset_ms=" + InputIdleResetMs.ToString(Inv),
                    "orbit_refocus_ms=" + OrbitRefocusMs.ToString(Inv),
                    "drawing_zoom_refocus_ms=" + DrawingZoomRefocusMs.ToString(Inv),
                    "orbit_marker_ms=" + OrbitMarkerMs.ToString(Inv),
                    "manual_marker_ms=" + ManualMarkerMs.ToString(Inv),
                    "zoom_dominance=" + ZoomDominance.ToString(Inv),
                    "pan_dominance=" + PanDominance.ToString(Inv),
                };
                File.WriteAllLines(FilePath, lines);
            }
            catch { /* non-fatal */ }
        }

        private void Apply(string key, string val)
        {
            switch (key)
            {
                case "enabled": Enabled = ParseBool(val, Enabled); break;
                case "server_url": ServerUrl = val; break;
                case "pivot_fallback": if (Enum.TryParse(val, out PivotFallback f)) Fallback = f; break;
                case "show_pivot_indicator": ShowPivotIndicator = ParseBool(val, ShowPivotIndicator); break;
                case "part_gain": PartGain = Gain(val, PartGain); break;
                case "assembly_gain": AssemblyGain = Gain(val, AssemblyGain); break;
                case "pan_gain": PanGain = Gain(val, PanGain); break;
                case "zoom_gain": ZoomGain = Gain(val, ZoomGain); break;
                case "zoom_deadzone": ZoomDeadzone = Gain(val, ZoomDeadzone); break;
                case "drawing_move_gain": DrawingMoveGain = Gain(val, DrawingMoveGain); break;
                case "drawing_view_gain": DrawingViewGain = Gain(val, DrawingViewGain); break;
                case "zoom_engage_ms": ZoomEngageMs = Time(val, ZoomEngageMs, 0, 500); break;
                case "zoom_release_ms": ZoomReleaseMs = Time(val, ZoomReleaseMs, 0, 500); break;
                case "pan_takeover_ms": PanTakeoverMs = Time(val, PanTakeoverMs, 0, 500); break;
                case "pan_memory_ms": PanMemoryMs = Time(val, PanMemoryMs, 0, 500); break;
                case "input_idle_reset_ms": InputIdleResetMs = Time(val, InputIdleResetMs, 50, 2000); break;
                case "orbit_refocus_ms": OrbitRefocusMs = Time(val, OrbitRefocusMs, 50, 3000); break;
                case "drawing_zoom_refocus_ms": DrawingZoomRefocusMs = Time(val, DrawingZoomRefocusMs, 50, 3000); break;
                case "orbit_marker_ms": OrbitMarkerMs = Time(val, OrbitMarkerMs, 100, 5000); break;
                case "manual_marker_ms": ManualMarkerMs = Time(val, ManualMarkerMs, 100, 5000); break;
                case "zoom_dominance": ZoomDominance = Range(val, ZoomDominance, 0.5, 5); break;
                case "pan_dominance": PanDominance = Range(val, PanDominance, 0.5, 5); break;
                case "move_drawing_selection": MoveDrawingSelection = ParseBool(val, MoveDrawingSelection); break;
                case "recenter_on_pan": RecenterOnPan = ParseBool(val, RecenterOnPan); break;
            }
        }

        private static double Gain(string val, double fallback) =>
            double.TryParse(val, System.Globalization.NumberStyles.Float, Inv, out double n) && n>=0.1 && n<=3 ? n : fallback;
        private static int Time(string val,int fallback,int min,int max) =>
            int.TryParse(val,System.Globalization.NumberStyles.Integer,Inv,out int n) && n>=min && n<=max ? n : fallback;
        private static double Range(string val,double fallback,double min,double max) =>
            double.TryParse(val,System.Globalization.NumberStyles.Float,Inv,out double n) && n>=min && n<=max ? n : fallback;
        private static bool ParseBool(string v, bool fallback) =>
            bool.TryParse(v, out var b) ? b : fallback;
    }
}

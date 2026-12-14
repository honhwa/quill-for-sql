using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Quill.Settings.Ui
{
    /// <summary>
    /// The colors, dark or light. Controls use them as DynamicResource, so switching replaces the brushes and
    /// everything follows; "auto" follows the Windows app mode setting, also when it changes later.
    /// </summary>
    internal static class Theme
    {
        public static bool IsDark { get; private set; } = true;

        /// <summary>Raised after the brushes changed (the editors redraw their colors).</summary>
        public static event Action Changed;

        private static readonly Dictionary<string, (string Dark, string Light)> Palette = new Dictionary<string, (string, string)>
        {
            ["Bg.Window"] = ("#1B1B1C", "#F3F3F3"),
            ["Bg.Panel"] = ("#232325", "#FAFAFA"),
            ["Bg.Toolbar"] = ("#29292B", "#FFFFFF"),
            ["Bg.Editor"] = ("#1E1E1E", "#FFFFFF"),
            ["Bg.Input"] = ("#2E2E31", "#FFFFFF"),
            ["Bg.Hover"] = ("#2F3033", "#EDEDED"),
            ["Bg.Selected"] = ("#33363D", "#E3ECF8"),
            ["Bg.Pressed"] = ("#3A3B40", "#DADADA"),
            ["Bg.Popup"] = ("#2B2B2E", "#FFFFFF"),
            ["Bg.Header"] = ("#232325", "#FAFAFA"),
            ["Border.Default"] = ("#38383C", "#E1E1E1"),
            ["Border.Input"] = ("#48484D", "#C9C9C9"),
            ["Border.Focus"] = ("#5B9BFF", "#0F6CBD"),
            ["Fg.Default"] = ("#E8E8E8", "#1F1F1F"),
            ["Fg.Strong"] = ("#FFFFFF", "#000000"),
            ["Fg.Muted"] = ("#A0A4AB", "#5F6368"),
            ["Fg.Faint"] = ("#74787F", "#8A8D91"),
            ["Fg.Disabled"] = ("#66696E", "#A6A6A6"),
            ["Fg.Error"] = ("#F48771", "#C42B1C"),
            ["Fg.Good"] = ("#89D185", "#107C10"),
            ["Accent"] = ("#4C8DFF", "#0F6CBD"),
            ["Accent.Hover"] = ("#679FFF", "#115EA3"),
            ["Accent.Soft"] = ("#2A3B5C", "#DCE9F8"),
            ["Fg.OnAccent"] = ("#FFFFFF", "#FFFFFF"),
            ["Marker.Dirty"] = ("#E2B93B", "#B7791F"),
            ["Marker.Customized"] = ("#4C8DFF", "#0F6CBD"),
            ["Switch.Off"] = ("#55575C", "#8A8A8A"),
            ["Scroll.Thumb"] = ("#4A4B50", "#C2C2C2"),
            ["Scroll.ThumbHover"] = ("#5E6066", "#A0A0A0"),
            ["Line.Changed"] = ("#2D4A74", "#CFE3FF"),
            ["Line.ChangedBar"] = ("#5B9BFF", "#0F6CBD"),
            ["Line.Impact"] = ("#3D3520", "#FFF1C7"),
            ["Line.ImpactBar"] = ("#E2B93B", "#C28A00"),
            ["Editor.LineNumber"] = ("#6E7681", "#8C8C8C"),
            ["Editor.Selection"] = ("#264F78", "#ADD6FF"),
            ["Syn.Keyword"] = ("#569CD6", "#0000FF"),
            ["Syn.String"] = ("#CE9178", "#A31515"),
            ["Syn.Number"] = ("#B5CEA8", "#098658"),
            ["Syn.Comment"] = ("#6A9955", "#008000"),
            ["Syn.Variable"] = ("#9CDCFE", "#001080"),
            ["Syn.Function"] = ("#DCDCAA", "#795E26"),
            ["Syn.Type"] = ("#4EC9B0", "#267F99"),
            ["Syn.Text"] = ("#D4D4D4", "#1F1F1F"),
        };

        /// <summary>Windows' "Choose your app mode": dark unless it says light.</summary>
        public static bool WindowsPrefersDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return !(key?.GetValue("AppsUseLightTheme") is int light && light != 0);
            }
            catch (Exception)
            {
                return true;
            }
        }

        public static void Apply(ResourceDictionary resources, bool dark)
        {
            IsDark = dark;
            foreach (var kv in Palette)
            {
                var color = (Color)ColorConverter.ConvertFromString(dark ? kv.Value.Dark : kv.Value.Light);
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                resources[kv.Key] = brush;
                resources[kv.Key + ".Color"] = color;
            }
            Changed?.Invoke();
        }

        public static Brush Brush(string key) => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

        /// <summary>Follows the Windows setting from now on (theme "auto").</summary>
        public static void FollowWindows(ResourceDictionary resources)
        {
            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category != UserPreferenceCategory.General) return;
                bool dark = WindowsPrefersDark();
                if (dark == IsDark) return;
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    Apply(resources, dark);
                    foreach (Window w in Application.Current.Windows) DarkTitleBar(w, dark);
                }));
            };
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>A dark title bar to match (Windows 10 2004 and later; ignored elsewhere).</summary>
        public static void DarkTitleBar(Window window, bool dark)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                int on = dark ? 1 : 0;
                if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
            }
            catch (Exception)
            {
                // Older Windows: the standard title bar is fine.
            }
        }
    }
}

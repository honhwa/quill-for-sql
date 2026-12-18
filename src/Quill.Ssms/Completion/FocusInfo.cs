using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>For the log: what has the keyboard focus now, and which code is running (type names only).</summary>
    internal static class FocusInfo
    {
        public static string Now()
        {
            try
            {
                var name = new StringBuilder(128);
                IntPtr window = GetFocus();
                if (window != IntPtr.Zero) GetClassName(window, name, name.Capacity);
                return $"focus on {Keyboard.FocusedElement?.GetType().Name ?? "no WPF element"} in {(window == IntPtr.Zero ? "no window of SSMS" : name.ToString())}";
            }
            catch (Exception ex)
            {
                return "focus unknown: " + ex.Message;
            }
        }

        /// <summary>The methods that led here, nearest first, without this class, its caller and the .NET ones.</summary>
        public static string Callers()
        {
            try
            {
                var names = new StackTrace(2, false).GetFrames()
                    .Select(f => f.GetMethod())
                    .Where(m => m?.DeclaringType != null && !IsFramework(m.DeclaringType.Namespace ?? ""))
                    .Select(m => m.DeclaringType.Name + "." + m.Name)
                    .Distinct()
                    .Take(10);
                return string.Join(" < ", names);
            }
            catch (Exception ex)
            {
                return "unknown: " + ex.Message;
            }
        }

        private static bool IsFramework(string space) =>
            space == "System" || space.StartsWith("System.", StringComparison.Ordinal) || space == "MS" || space.StartsWith("MS.", StringComparison.Ordinal);

        [DllImport("user32.dll")]
        private static extern IntPtr GetFocus();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
    }
}

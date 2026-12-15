using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using Quill.Core;
using Quill.Core.History;
using Quill.Core.Tabs;

// Stand-ins for the SSMS-only types that Quill for SSMS's tab list, notification and execution history windows
// use, so those windows (compiled here from src/Quill.Ssms as they are) run outside SSMS with made-up data. The
// demo scripts fill them in; nothing here reads or writes the user's Quill settings, tabs or history.

namespace Microsoft.VisualStudio.Shell.Interop
{
    internal interface IVsWindowFrame
    {
        int Show();
    }

    internal interface IVsUIShell
    {
        int GetDialogOwnerHwnd(out IntPtr hwnd);
    }

    internal sealed class SVsUIShell
    {
    }
}

namespace Quill.Import
{
    internal sealed class SqlCompleteImportStats
    {
        public int Queries { get; set; }
        public int PreviewOnly { get; set; }
    }

    /// <summary>Never called in the demos (the Import button is hidden).</summary>
    internal static class SqlCompleteHistory
    {
        public static List<HistoryEntry> Read(string path, Func<string, string, string> environment, out SqlCompleteImportStats stats)
        {
            stats = new SqlCompleteImportStats();
            return new List<HistoryEntry>();
        }
    }
}

namespace Quill.Ssms
{
    internal static class Log
    {
        public static readonly List<string> Lines = new List<string>();
        public static void Write(string message) => Lines.Add(message);
        public static void Error(string context, Exception ex) => Write($"ERROR {context}: {ex}");
    }

    internal sealed class ServiceSource
    {
        public T Get<T>(Type serviceType) where T : class => null;
    }

    internal static class QuillHost
    {
        public static QuillEngine Engine { get; set; }
        public static ServiceSource Services => null;
        public static string Status { get; private set; }
        public static void EnsureInitialized() { }
        public static void SetStatus(string text) => Status = text;
    }

    internal sealed class DemoLineSource
    {
        public System.Windows.Media.TextFormatting.TextRunProperties DefaultTextProperties { get; set; }
    }

    internal sealed class DemoTextView
    {
        public Brush Background { get; set; }
        public DemoLineSource FormattedLineSource { get; set; }
    }

    internal sealed class DemoFilter
    {
        public DemoTextView WpfView { get; set; }
    }

    /// <summary>No SQL editor here: TabTheme falls back to dark, SSMS's default.</summary>
    internal static class QuillPackage
    {
        internal static object GetActiveTextView() => null;
        internal static DemoFilter GetFilter(object view) => null;
    }
}

namespace Quill.Ssms.Features
{
    internal static class SettingsWindow
    {
        public static void Open(string page) { }
    }
}

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>An open query window: its record and text (in SSMS, a live editor).</summary>
    internal sealed class TabState
    {
        public TabRecord Record { get; set; } = new TabRecord();
        public string AutoName { get; set; }
        public string DisplayName => Record.CustomName == null ? AutoName : Record.CustomName.Length == 0 ? null : Record.CustomName;
        public string Sql { get; set; } = "";
        public string Text() => Sql;
    }

    internal sealed class OtherWindow
    {
        public Microsoft.VisualStudio.Shell.Interop.IVsWindowFrame Frame { get; set; }
        public TabRecord Record { get; set; }
    }

    internal static class TabsFeature
    {
        public static TabStore Store { get; set; }
        public static List<TabState> Open { get; } = new List<TabState>();
        public static TabState Active { get; set; }
        public static List<TabRecord> Recovered { get; set; } = new List<TabRecord>();
        public static event Action Changed;
        public static TabRecord LastReopened { get; private set; }
        public static TabState LastActivated { get; private set; }

        public static void EnsureStarted() { }
        public static TabState ActiveState() => Active;
        public static List<TabState> OpenStates() => Open.ToList();
        public static List<OtherWindow> OtherWindows() => new List<OtherWindow>();
        public static bool IsTempQueryFile(string path) => true;
        public static void Activate(TabState state) => LastActivated = state;
        public static void Reopen(TabRecord record) => LastReopened = record;
        public static void Forget(TabRecord record) { }
        public static void RaiseChanged() => Changed?.Invoke();
    }
}

namespace Quill.Ssms.Features.History
{
    internal static class HistoryFeature
    {
        public static HistoryStore Store { get; set; }
        public static bool Enabled => true;
        public static event Action Changed;
        public static void RaiseChanged() => Changed?.Invoke();
    }

    internal static class QueryWindowOpener
    {
        public static string Opened { get; private set; }
        public static string Open(string text, string server, string database)
        {
            Opened = text;
            // The message the real QueryWindowOpener gives when the new window connected
            return "Quill: opened in a new query window on " + server + (string.IsNullOrEmpty(database) ? "" : "." + database);
        }

        internal static bool SetClipboard(string text) => true;
    }
}

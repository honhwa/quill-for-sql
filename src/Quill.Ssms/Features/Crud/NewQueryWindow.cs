using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.Crud
{
    /// <summary>
    /// Opens a new query window on the active window's connection and puts a script in it.
    ///
    /// The window is opened with SSMS's own ServiceCache.ScriptFactory.CreateNewBlankScript(ScriptType.Sql,
    /// UIConnectionInfo, null) (IScriptFactory in SqlWorkbench.Interfaces; same signature in SSMS 17 and 19), or the
    /// "File.NewQuery" command when that fails. The text goes into the new, empty editor that became active (through
    /// the editor adapters, else DTE.ActiveDocument). If no new window shows up the script is copied to the clipboard.
    /// Everything is reflection and fails soft.
    /// </summary>
    internal enum NewQueryOutcome
    {
        /// <summary>The script is in a new query window.</summary>
        Opened,
        /// <summary>No new window: the script is on the clipboard.</summary>
        Clipboard,
        /// <summary>Neither worked.</summary>
        Failed,
    }

    internal static class NewQueryWindow
    {
        private const int Attempts = 15;
        private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

        /// <summary>Opens the window and inserts <paramref name="text"/>; <paramref name="done"/> runs on the UI thread with the outcome.</summary>
        public static void Open(string text, Action<NewQueryOutcome> done)
        {
            var before = QuillPackage.GetActiveTextView();
            if (!OpenWithScriptFactory() && !OpenWithCommand())
            {
                done(CopyToClipboard(text));
                return;
            }
            if (TryInsert(text, before))
            {
                done(NewQueryOutcome.Opened);
                return;
            }
            // The new editor can become active a moment later: look again a few times.
            int left = Attempts;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
            timer.Tick += (s, e) =>
            {
                try
                {
                    if (TryInsert(text, before))
                    {
                        timer.Stop();
                        done(NewQueryOutcome.Opened);
                    }
                    else if (--left <= 0)
                    {
                        timer.Stop();
                        Log.Write("CRUD: no new empty query window became active; copying the script to the clipboard");
                        done(CopyToClipboard(text));
                    }
                }
                catch (Exception ex)
                {
                    timer.Stop();
                    Log.Error("CRUD: new query window", ex);
                    done(CopyToClipboard(text));
                }
            };
            timer.Start();
        }

        // ------------------------------------------------------------------ opening

        /// <summary>ServiceCache.ScriptFactory.CreateNewBlankScript(ScriptType.Sql, current UIConnectionInfo, null).</summary>
        private static bool OpenWithScriptFactory()
        {
            try
            {
                var serviceCache = SsmsConnection.ServiceCacheType();
                var factory = serviceCache?.GetProperty("ScriptFactory", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
                if (factory == null)
                {
                    QuillHost.LogOnce("crud-nofactory", "CRUD: ServiceCache.ScriptFactory not found");
                    return false;
                }
                var connection = SsmsConnection.Prop(SsmsConnection.Prop(factory, "CurrentlyActiveWndConnectionInfo"), "UIConnectionInfo");

                // IScriptFactory is implemented explicitly: look on the interfaces first, then the class.
                var methods = factory.GetType().GetInterfaces().SelectMany(i => i.GetMethods())
                    .Concat(factory.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
                    .Where(m => m.Name == "CreateNewBlankScript")
                    .ToList();
                MethodInfo method;
                object[] args;
                var withConnection = connection == null ? null : methods.FirstOrDefault(m =>
                {
                    var p = m.GetParameters();
                    return p.Length == 3 && p[0].ParameterType.IsEnum && p[1].ParameterType.IsInstanceOfType(connection);
                });
                if (withConnection != null)
                {
                    method = withConnection;
                    args = new[] { SqlScriptType(method), connection, null };
                }
                else
                {
                    method = methods.FirstOrDefault(m => m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.IsEnum);
                    if (method == null)
                    {
                        QuillHost.LogOnce("crud-nomethod", "CRUD: IScriptFactory.CreateNewBlankScript not found");
                        return false;
                    }
                    args = new[] { SqlScriptType(method) };
                }
                method.Invoke(factory, args);
                Log.Write($"CRUD: opened a new query window with ScriptFactory.CreateNewBlankScript ({(withConnection != null ? "window connection" : "no connection")})");
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("CRUD: ScriptFactory.CreateNewBlankScript failed: " + (ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException.Message : ex.Message));
                return false;
            }
        }

        private static object SqlScriptType(MethodInfo method) => Enum.Parse(method.GetParameters()[0].ParameterType, "Sql");

        /// <summary>The New Query command (opens on the current connection).</summary>
        private static bool OpenWithCommand()
        {
            var dte = SsmsConnection.Dte();
            if (dte == null) return false;
            try
            {
                dte.GetType().InvokeMember("ExecuteCommand", BindingFlags.InvokeMethod, null, dte, new object[] { "File.NewQuery", "" });
                Log.Write("CRUD: opened a new query window with File.NewQuery");
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("CRUD: File.NewQuery failed: " + (ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException.Message : ex.Message));
                return false;
            }
        }

        // ------------------------------------------------------------------ inserting

        /// <summary>Inserts into the active editor if it is a new one (not <paramref name="before"/>) and still empty.</summary>
        private static bool TryInsert(string text, IVsTextView before)
        {
            var adapter = QuillPackage.GetActiveTextView();
            if (adapter != null && !ReferenceEquals(adapter, before))
            {
                var view = WpfView(adapter);
                if (view != null && !view.IsClosed)
                {
                    if (view.TextBuffer.CurrentSnapshot.GetText().Trim().Length > 0) return false;
                    using (var edit = view.TextBuffer.CreateEdit())
                    {
                        edit.Replace(new Span(0, view.TextBuffer.CurrentSnapshot.Length), text);
                        edit.Apply();
                    }
                    view.Caret.MoveTo(new SnapshotPoint(view.TextBuffer.CurrentSnapshot, 0));
                    view.Caret.EnsureVisible();
                    return true;
                }
            }
            return adapter != null && !ReferenceEquals(adapter, before) && InsertWithDte(text);
        }

        private static IWpfTextView WpfView(IVsTextView adapter)
        {
            try
            {
                var view = QuillHost.AdaptersFactory?.GetWpfTextView(adapter);
                if (view == null && adapter is IVsUserData userData)
                {
                    var key = Guids.WpfTextViewHost;
                    if (userData.GetData(ref key, out object host) >= 0 && host is IWpfTextViewHost wpfHost) view = wpfHost.TextView;
                }
                return view;
            }
            catch (Exception ex)
            {
                Log.Write("CRUD: editor of the new window: " + ex.Message);
                return null;
            }
        }

        /// <summary>DTE.ActiveDocument.Object("TextDocument").StartPoint.CreateEditPoint().Insert(text), if the document is empty.</summary>
        private static bool InsertWithDte(string text)
        {
            try
            {
                var dte = SsmsConnection.Dte();
                var document = SsmsConnection.Prop(dte, "ActiveDocument");
                if (document == null) return false;
                var textDocument = document.GetType().InvokeMember("Object", BindingFlags.InvokeMethod, null, document, new object[] { "TextDocument" });
                if (textDocument == null) return false;
                var end = SsmsConnection.Prop(textDocument, "EndPoint");
                if (end != null && Convert.ToInt32(SsmsConnection.Prop(end, "AbsoluteCharOffset")) > 1) return false; // not a new document
                var start = SsmsConnection.Prop(textDocument, "StartPoint");
                var editPoint = start.GetType().InvokeMember("CreateEditPoint", BindingFlags.InvokeMethod, null, start, null);
                editPoint.GetType().InvokeMember("Insert", BindingFlags.InvokeMethod, null, editPoint, new object[] { text });
                Log.Write("CRUD: script inserted through DTE.ActiveDocument");
                return true;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("crud-dte-insert", "CRUD: inserting through DTE failed: " + ex.Message);
                return false;
            }
        }

        private static NewQueryOutcome CopyToClipboard(string text)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    System.Windows.Clipboard.SetText(text);
                    return NewQueryOutcome.Clipboard;
                }
                catch (COMException)
                {
                    System.Threading.Thread.Sleep(50); // clipboard busy
                }
                catch (Exception ex)
                {
                    Log.Write("CRUD: clipboard: " + ex.Message);
                    break;
                }
            }
            return NewQueryOutcome.Failed;
        }
    }
}

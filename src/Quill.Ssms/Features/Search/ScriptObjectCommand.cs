using System;
using System.Data.SqlClient;
using System.Threading;
using System.Threading.Tasks;
using Quill.Core.Completion;
using Quill.Core.Crud;
using Quill.Core.Search;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Features.History;
using Quill.Ssms.Features.ObjectExplorer;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.Search
{
    /// <summary>
    /// The SQL editor's right-click Script CREATE TABLE (VIEW, PROCEDURE...) and Show in Object Explorer (F12): shown
    /// when the caret is on the name of a table or other object in the connected database.
    /// Script CREATE opens its CREATE script, laid out as SSMS's Script as CREATE writes it (<see cref="SsmsScript"/>;
    /// a table's then formatted your way), in a new query window on the same connection and database.
    /// Show in Object Explorer selects its node there (<see cref="ShowInObjectExplorer"/>).
    /// </summary>
    internal static class ScriptObjectCommand
    {
        private sealed class Target
        {
            public SsmsConnection Connection;
            public string Database;
            public DbObject Object;

            public string Word
            {
                get
                {
                    switch (Object.Kind)
                    {
                        case DbObjectKind.Table: return "TABLE";
                        case DbObjectKind.View: return "VIEW";
                        case DbObjectKind.Procedure: return "PROCEDURE";
                        case DbObjectKind.ScalarFunction:
                        case DbObjectKind.TableFunction: return "FUNCTION";
                        case DbObjectKind.Synonym: return "SYNONYM";
                        case DbObjectKind.TableType: return "TYPE";
                        case DbObjectKind.Trigger: return "TRIGGER";
                        default: return null;
                    }
                }
            }
        }

        // The menu asks more than once as it opens: the answer for the same text, caret and selection is kept.
        private static object _cachedView;
        private static int _cachedVersion = -1;
        private static int _cachedCaret = -1;
        private static int _cachedSelection = -1;
        private static Target _cached;

        /// <summary>Visible, with the kind in its text, only on an object's name.</summary>
        public static void Status(ref uint flags, IntPtr text)
        {
            Target target = null;
            try
            {
                target = Find(true);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("script-create-status", "Script CREATE: menu status failed: " + ex.Message);
            }
            if (target == null)
            {
                flags = OleCmdFlags.Supported | OleCmdFlags.Invisible;
                return;
            }
            flags = OleCmdFlags.Supported | OleCmdFlags.Enabled;
            ObjectExplorer.MyServers.SetText(text, "Script CREATE " + target.Word);
        }

        /// <summary>
        /// Show in Object Explorer: in the menu only on an object's name, but enabled everywhere, so F12 elsewhere
        /// says why it did nothing.
        /// </summary>
        public static void ShowStatus(ref uint flags)
        {
            Target target = null;
            try
            {
                target = Find(true);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("show-oe-status", "Show in Object Explorer: menu status failed: " + ex.Message);
            }
            flags = OleCmdFlags.Supported | OleCmdFlags.Enabled | (target == null ? OleCmdFlags.Invisible : 0);
        }

        public static void Show()
        {
            if (!TryShow())
                QuillHost.SetStatus("Quill: put the caret on the name of a table, view or procedure in a connected query window to show it in Object Explorer");
        }

        /// <summary>
        /// Shows the object at the caret in Object Explorer (Show in Object Explorer, and Go To Definition: F12,
        /// VsVim's gd and Ctrl+]); false when the caret is not on one, so the command can go on to SSMS.
        /// </summary>
        public static bool TryShow()
        {
            try
            {
                var target = Find(false);
                if (target == null) return false;
                var c = target.Connection;
                var o = target.Object;
                string database = target.Database;
                QuillHost.SetStatus("Quill: finding " + o.Schema + "." + o.Name + " in Object Explorer...");
                Task.Run(async () =>
                {
                    // The database knows its type exactly (a trigger's table too); what Quill's list says if it cannot.
                    try
                    {
                        using (var conn = new SqlConnection(c.ConnectionString(database)))
                        {
                            await conn.OpenAsync().ConfigureAwait(false);
                            return await Identify(conn, database, o).ConfigureAwait(false) ?? Guess(database, o);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Show in Object Explorer: could not look up the object's type, going by Quill's list: " + ex.Message);
                        return Guess(database, o);
                    }
                }).ContinueWith(t =>
                {
                    try
                    {
                        ShowInObjectExplorer.Show(c, t.Result, message => QuillHost.SetStatus("Quill: " + message));
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Show in Object Explorer", ex);
                        QuillHost.SetStatus("Quill: could not show it in Object Explorer - " + ex.Message);
                    }
                }, TaskScheduler.FromCurrentSynchronizationContext());
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Show in Object Explorer", ex);
                QuillHost.SetStatus("Quill: could not show it in Object Explorer - " + ex.Message);
                return true;
            }
        }

        /// <summary>The object as a search result from what Quill's list knows (no trigger's table).</summary>
        private static SearchHit Guess(string database, DbObject o)
        {
            string type;
            switch (o.Kind)
            {
                case DbObjectKind.Table: type = "U"; break;
                case DbObjectKind.View: type = "V"; break;
                case DbObjectKind.Procedure: type = "P"; break;
                case DbObjectKind.ScalarFunction: type = "FN"; break;
                case DbObjectKind.TableFunction: type = "IF"; break;
                case DbObjectKind.Synonym: type = "SN"; break;
                case DbObjectKind.TableType: type = "TT"; break;
                case DbObjectKind.Trigger: type = "TR"; break;
                default: type = ""; break;
            }
            return new SearchHit { Database = database, Schema = o.Schema, Name = o.Name, Type = type };
        }

        public static void Run()
        {
            try
            {
                var target = Find(false);
                if (target == null)
                {
                    QuillHost.SetStatus("Quill: put the caret on the name of a table, view or procedure in a connected query window");
                    return;
                }
                Script(target);
            }
            catch (Exception ex)
            {
                Log.Error("Script CREATE", ex);
                QuillHost.SetStatus("Quill: could not script it - " + ex.Message);
            }
        }

        private static Target Find(bool cached)
        {
            var filter = QuillPackage.GetFilter(QuillPackage.GetActiveTextView());
            var view = filter?.WpfView;
            if (view == null) return null;
            var snapshot = view.TextBuffer.CurrentSnapshot;
            int caret = view.Caret.Position.BufferPosition.Position;
            int selectionStart = 0, selectionLength = 0;
            if (!view.Selection.IsEmpty)
            {
                var span = view.Selection.StreamSelectionSpan.SnapshotSpan;
                selectionStart = span.Start.Position;
                selectionLength = span.Length;
            }
            int version = snapshot.Version.VersionNumber;
            int selection = selectionStart * 31 + selectionLength;
            if (cached && ReferenceEquals(_cachedView, view) && _cachedVersion == version && _cachedCaret == caret && _cachedSelection == selection) return _cached;

            var engine = QuillHost.Engine;
            string text = snapshot.GetText();
            Target target = null;
            var name = CrudTarget.At(text, caret, selectionStart, selectionLength, engine.Settings.Formatting.SqlVersion);
            if (name != null)
            {
                SsmsConnection connection = null;
                string caption = null;
                var metadata = QueryWindowMetadata.Resolve(engine, text, caret, ref connection, ref caption, out string database, view);
                var db = metadata == null ? null : string.IsNullOrEmpty(name.Database) ? metadata.Current : metadata.GetDatabase(name.Database);
                var o = db?.Find(string.IsNullOrEmpty(name.Schema) ? null : name.Schema, name.Name);
                if (o != null && connection != null)
                {
                    target = new Target { Connection = connection, Database = db.Name, Object = o };
                    if (target.Word == null) target = null;
                }
            }
            // Metadata still loading answers "not an object" now; the next look (the next right-click) sees it.
            _cachedView = view;
            _cachedVersion = version;
            _cachedCaret = caret;
            _cachedSelection = selection;
            _cached = target;
            return target;
        }

        private const string ObjectSql =
            "select top (1) o.object_id, o.type, s.name, o.name, ps.name, p.name" +
            " from sys.objects o join sys.schemas s on s.schema_id = o.schema_id" +
            " left join sys.objects p on p.object_id = o.parent_object_id left join sys.schemas ps on ps.schema_id = p.schema_id" +
            " where o.object_id = object_id(@name)";

        private const string TableTypeSql =
            "select top (1) tt.type_table_object_id, 'TT', s.name, tt.name, null, null" +
            " from sys.table_types tt join sys.schemas s on s.schema_id = tt.schema_id where tt.name = @type and s.name = @schema";

        private static void Script(Target target)
        {
            var c = target.Connection;
            var o = target.Object;
            string database = target.Database;
            string shown = o.Schema + "." + o.Name;
            var bracketing = QuillHost.Engine.Settings.Completion.Bracketing;
            QuillHost.SetStatus("Quill: scripting " + shown + "...");
            Task.Run(async () =>
            {
                using (var conn = new SqlConnection(c.ConnectionString(database)))
                {
                    await conn.OpenAsync().ConfigureAwait(false);
                    var hit = await Identify(conn, database, o).ConfigureAwait(false);
                    if (hit == null) return null;
                    // As SSMS scripts it; anything it does not cover (a CLR procedure...), as Find in Database's preview.
                    string script = await SsmsScript.LoadAsync(conn, database, hit, DateTime.Now, CancellationToken.None).ConfigureAwait(false)
                        ?? await ObjectPreview.LoadAsync(conn, hit, bracketing, CancellationToken.None).ConfigureAwait(false);
                    return Tuple.Create(hit, script);
                }
            }).ContinueWith(t =>
            {
                try
                {
                    if (t.IsFaulted)
                    {
                        string message = t.Exception?.GetBaseException().Message ?? "";
                        Log.Write($"Script CREATE: {database}.{shown} failed: {message}");
                        QuillHost.SetStatus("Quill: could not script " + shown + " - " + message);
                        return;
                    }
                    if (t.Result == null)
                    {
                        QuillHost.SetStatus("Quill: " + shown + " is not in " + database + " any more (refresh suggestions to update Quill's list)");
                        return;
                    }
                    var hit = t.Result.Item1;
                    string script = t.Result.Item2 ?? "";
                    if (!IsModule(hit) && script.Length > 0 && !script.StartsWith("--", StringComparison.Ordinal))
                    {
                        try
                        {
                            script = QuillHost.Engine.FormatDocument(script).ApplyTo(script);
                        }
                        catch (Exception)
                        {
                            // As made.
                        }
                    }
                    script = script.Replace("\r\n", "\n").Replace("\n", "\r\n");
                    QuillHost.SetStatus(QueryWindowOpener.OpenOn(script, c.UiConnection, c.Server, database));
                }
                catch (Exception ex)
                {
                    Log.Error("Script CREATE (open)", ex);
                    QuillHost.SetStatus("Quill: could not open the script - " + ex.Message);
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private static bool IsModule(SearchHit hit) =>
            hit.Kind == ObjectKind.Procedure || hit.Kind == ObjectKind.View || hit.Kind == ObjectKind.Function || hit.Kind == ObjectKind.Trigger;

        /// <summary>The object's id and type, as a search result for <see cref="ObjectPreview"/>; null when it is gone.</summary>
        private static async Task<SearchHit> Identify(SqlConnection conn, string database, DbObject o)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandTimeout = 30;
                if (o.Kind == DbObjectKind.TableType)
                {
                    cmd.CommandText = TableTypeSql;
                    cmd.Parameters.AddWithValue("@type", o.Name);
                    cmd.Parameters.AddWithValue("@schema", o.Schema);
                }
                else
                {
                    cmd.CommandText = ObjectSql;
                    cmd.Parameters.AddWithValue("@name", Identifiers.Quote(o.Schema) + "." + Identifiers.Quote(o.Name));
                }
                using (var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
                {
                    if (!await r.ReadAsync().ConfigureAwait(false)) return null;
                    return new SearchHit
                    {
                        Database = database,
                        ObjectId = Convert.ToInt32(r.GetValue(0)),
                        Type = Convert.ToString(r.GetValue(1)),
                        Schema = Convert.ToString(r.GetValue(2)),
                        Name = Convert.ToString(r.GetValue(3)),
                        ParentSchema = r.IsDBNull(4) ? null : Convert.ToString(r.GetValue(4)),
                        ParentName = r.IsDBNull(5) ? null : Convert.ToString(r.GetValue(5)),
                    };
                }
            }
        }
    }
}

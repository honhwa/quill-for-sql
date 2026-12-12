using System;
using System.Linq;
using Quill.Core.Crud;
using Quill.Ssms.CodeCompletion;

namespace Quill.Ssms.Features.Crud
{
    /// <summary>
    /// Quill > Generate CRUD Procedures: takes the table name under the caret (or the selected name, or asks for
    /// one), finds it in the query window's database metadata, generates the select/insert/update/delete
    /// procedures (settings.crud, formatted with the active profile) and opens them in a new query window on the
    /// same connection. When the database is still loading, the script opens as soon as it has loaded.
    /// </summary>
    internal static class CrudCommands
    {
        private static readonly TimeSpan LoadWait = TimeSpan.FromSeconds(60);
        private static PendingRequest _pending;

        public static void Generate()
        {
            try
            {
                Run();
            }
            catch (Exception ex)
            {
                Log.Error("CRUD: generate", ex);
                QuillHost.SetStatus("Quill: Generate CRUD Procedures failed - " + ex.Message);
            }
        }

        private static void Run()
        {
            var filter = QuillPackage.GetFilter(QuillPackage.GetActiveTextView());
            if (filter == null)
            {
                QuillHost.SetStatus("Quill: Generate CRUD Procedures works in a query window - put the caret on a table name");
                return;
            }
            var engine = QuillHost.Engine;
            var view = filter.WpfView;
            string text = view.TextBuffer.CurrentSnapshot.GetText();
            int caret = view.Caret.Position.BufferPosition.Position;

            SsmsConnection connection = null;
            string caption = null;
            var metadata = QueryWindowMetadata.Resolve(engine, text, caret, ref connection, ref caption, out string database, view);
            if (metadata == null)
            {
                QuillHost.SetStatus(connection == null
                    ? "Quill: Generate CRUD Procedures needs a query window that is connected to the database"
                    : "Quill: Generate CRUD Procedures does not support this connection's authentication type yet");
                return;
            }

            int selectionStart = 0, selectionLength = 0;
            if (!view.Selection.IsEmpty)
            {
                var span = view.Selection.StreamSelectionSpan.SnapshotSpan;
                selectionStart = span.Start.Position;
                selectionLength = span.Length;
            }
            var name = CrudTarget.At(text, caret, selectionStart, selectionLength, engine.Settings.Formatting.SqlVersion);
            if (name == null)
            {
                _ = metadata.Current; // start loading the database while the prompt is open
                string initial = selectionLength > 0 && selectionLength < 200 ? text.Substring(selectionStart, selectionLength).Trim() : "";
                string typed = TableNamePrompt.Ask(initial, database);
                if (typed == null) return;
                name = CrudTarget.Parse(typed, engine.Settings.Formatting.SqlVersion);
                if (name == null)
                {
                    QuillHost.SetStatus($"Quill: '{typed}' is not a table name (schema.table)");
                    return;
                }
            }

            var request = new PendingRequest
            {
                Connection = connection,
                Database = string.IsNullOrEmpty(name.Database) ? database : name.Database,
                WindowDatabase = database,
                Name = name,
            };
            if (engine.Settings.Completion.ExcludedDatabases.Contains(request.Database, StringComparer.OrdinalIgnoreCase))
            {
                QuillHost.SetStatus($"Quill: {request.Database} is in completion.excludedDatabases, so its tables are not loaded");
                return;
            }
            Cancel();
            if (!TryGenerate(request))
            {
                // The database is still loading: finish when it has loaded.
                _pending = request;
                request.Deadline = DateTime.UtcNow + LoadWait;
                MetadataService.Loaded += OnMetadataLoaded;
                QuillHost.SetStatus($"Quill: loading the objects of {request.Database}; the CRUD script opens when they are loaded");
            }
        }

        /// <summary>Generates and opens the script. False only when the database metadata is still loading.</summary>
        private static bool TryGenerate(PendingRequest request)
        {
            var engine = QuillHost.Engine;
            var metadata = MetadataService.For(request.Connection, request.WindowDatabase);
            var table = CrudTarget.Resolve(metadata, request.Name, out string error, out bool pending);
            if (table == null)
            {
                if (pending) return false;
                QuillHost.SetStatus("Quill: " + error);
                return true;
            }

            var result = engine.GenerateCrud(table, request.Database);
            if (!result.Success)
            {
                QuillHost.SetStatus("Quill: " + result.Message);
                return true;
            }
            Log.Write($"CRUD: {result.Message}: {string.Join(", ", result.Procedures)}");
            foreach (var d in result.Diagnostics) QuillHost.WriteOutput($"CRUD script: {d}");

            NewQueryWindow.Open(result.Script, outcome =>
            {
                switch (outcome)
                {
                    case NewQueryOutcome.Opened:
                        QuillHost.SetStatus("Quill: " + result.Message);
                        break;
                    case NewQueryOutcome.Clipboard:
                        QuillHost.SetStatus($"Quill: {result.Message} - could not open a new query window, so the script is on the clipboard");
                        break;
                    default:
                        QuillHost.SetStatus($"Quill: {result.Message} - but no query window could be opened and the clipboard failed (see the log)");
                        break;
                }
            });
            return true;
        }

        private static void OnMetadataLoaded(object sender, EventArgs e)
        {
            QuillHost.OnUiThread(() =>
            {
                var request = _pending;
                if (request == null)
                {
                    Cancel();
                    return;
                }
                if (DateTime.UtcNow > request.Deadline)
                {
                    Cancel();
                    return;
                }
                try
                {
                    if (TryGenerate(request)) Cancel(); // else another database loaded first: keep waiting
                }
                catch (Exception ex)
                {
                    Cancel();
                    Log.Error("CRUD: generate after load", ex);
                }
            });
        }

        private static void Cancel()
        {
            _pending = null;
            MetadataService.Loaded -= OnMetadataLoaded;
        }

        private sealed class PendingRequest
        {
            public SsmsConnection Connection;
            /// <summary>Where the table is (the name's database part, else the window's database).</summary>
            public string Database;
            /// <summary>The window's database: the metadata view is built for it.</summary>
            public string WindowDatabase;
            public CrudTableName Name;
            public DateTime Deadline;
        }
    }
}

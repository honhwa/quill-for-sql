using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Quill.LanguageServer;
using Quill.LanguageServer.Completion;
using Quill.LanguageServer.Documents;
using Quill.LanguageServer.Handlers;
using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;
using Xunit;
using Range = Quill.LanguageServer.Protocol.Range;

namespace Quill.Core.Tests
{
    /// <summary>
    /// The language server's completion feature: LSP conversion (ranges in UTF-16 on CRLF documents,
    /// sortText, filterText, snippets), triggers, connections, the background metadata cache and Tab
    /// expansions. Metadata comes from an invented "Shop" model through a fake source; nothing connects
    /// to a server.
    /// </summary>
    public sealed class LanguageServerCompletionTests : IDisposable
    {
        private const string Uri = "file:///c%3A/temp/shop.sql";

        private const string ProcDefinition =
            "CREATE PROCEDURE dbo.uspGetCustomer\r\n    @CustomerID int\r\nAS\r\n    SELECT CustomerID FROM Sales.Customer WHERE CustomerID = @CustomerID;\r\n";

        private const string FindOrdersDefinition =
            "CREATE PROCEDURE dbo.uspFindOrders @CustomerID int, @Top int = 10\r\nAS\r\n    SELECT TOP (@Top) SalesOrderID FROM Sales.SalesOrderHeader WHERE CustomerID = @CustomerID;\r\n";

        private readonly string _settingsDir;
        private readonly Logger _log = new Logger(TextWriter.Null, verbose: false);
        private readonly MemoryStream _output = new MemoryStream();
        private readonly EngineHost _engine;
        private readonly DocumentStore _documents = new DocumentStore();
        private readonly Queue<Action> _work = new Queue<Action>();
        private readonly FakeSource _source = new FakeSource();
        private readonly CompletionHandlers _handlers;
        private int _version;

        public LanguageServerCompletionTests()
        {
            _settingsDir = Path.Combine(Path.GetTempPath(), "quill-ls-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_settingsDir);
            _engine = new EngineHost(_log);
            _engine.Start(_settingsDir);
            var server = new LspServer(new MessageTransport(new MemoryStream(), _output, _log), _log);
            _handlers = new CompletionHandlers(_documents, _engine, new ClientNotifier(server), _log, _source, work => _work.Enqueue(work));
            _handlers.Register(server);
        }

        public void Dispose()
        {
            _engine.Dispose();
            try
            {
                Directory.Delete(_settingsDir, recursive: true);
            }
            catch (IOException)
            {
                // The settings watcher may still hold the folder for a moment; it is in %TEMP% anyway.
            }
        }

        // ---------------------------------------------------------------- the model

        private static DbColumn Col(string name, string type, bool pk = false) => new DbColumn { Name = name, DataType = type, IsPrimaryKey = pk };

        private static DatabaseModel Shop(string name = "Shop") => new DatabaseModel
        {
            Name = name,
            DefaultSchema = "dbo",
            Objects =
            {
                new DbObject { Schema = "Sales", Name = "Customer", Kind = DbObjectKind.Table, Columns = { Col("CustomerID", "int", pk: true), Col("PersonID", "int"), Col("AccountNumber", "varchar(10)") } },
                new DbObject { Schema = "Sales", Name = "SalesOrderHeader", Kind = DbObjectKind.Table, Columns = { Col("SalesOrderID", "int", pk: true), Col("CustomerID", "int"), Col("TotalDue", "money") } },
                new DbObject
                {
                    Schema = "dbo", Name = "uspGetCustomer", Kind = DbObjectKind.Procedure,
                    Parameters = { new DbParameter { Name = "@CustomerID", DataType = "int" } },
                },
                new DbObject
                {
                    Schema = "dbo", Name = "uspFindOrders", Kind = DbObjectKind.Procedure,
                    Parameters = { new DbParameter { Name = "@CustomerID", DataType = "int" }, new DbParameter { Name = "@Top", DataType = "int" } },
                },
                new DbObject
                {
                    Schema = "dbo", Name = "tvfOrders", Kind = DbObjectKind.TableFunction,
                    Parameters = { new DbParameter { Name = "@CustomerID", DataType = "int" } },
                    Columns = { Col("SalesOrderID", "int"), Col("TotalDue", "money") },
                },
            },
            ForeignKeys =
            {
                new DbForeignKey
                {
                    Name = "FK_SalesOrderHeader_Customer", ParentSchema = "Sales", ParentTable = "SalesOrderHeader",
                    ReferencedSchema = "Sales", ReferencedTable = "Customer",
                    Columns = { new KeyValuePair<string, string>("CustomerID", "CustomerID") },
                },
            },
        }.Seal();

        private sealed class FakeSource : IMetadataSource
        {
            public readonly Dictionary<string, DatabaseModel> Models = new Dictionary<string, DatabaseModel>(StringComparer.OrdinalIgnoreCase)
            {
                ["Shop"] = Shop(),
                ["Archive"] = Shop("Archive"),
            };

            public string ProbeValue = "1";
            public Exception Fail;
            public int Loads;
            public readonly List<string> Loaded = new List<string>();
            public readonly List<string> DefinitionRequests = new List<string>();

            public LoadedDatabase Load(DocumentConnection connection, string database, bool probe)
            {
                Loads++;
                Loaded.Add(database);
                if (Fail != null) throw Fail;
                if (!Models.TryGetValue(database, out var model)) throw new InvalidOperationException("Cannot open database " + database);
                return new LoadedDatabase(model, probe ? ProbeValue : null);
            }

            public string Probe(DocumentConnection connection, string database) => ProbeValue;

            public List<string> LoadDatabaseNames(DocumentConnection connection) => Models.Keys.ToList();

            public string LoadDefinition(DocumentConnection connection, string database, string schema, string name, int timeoutSeconds)
            {
                DefinitionRequests.Add($"{database}.{schema}.{name}");
                if (string.Equals(name, "uspFindOrders", StringComparison.OrdinalIgnoreCase)) return FindOrdersDefinition;
                return string.Equals(name, "uspGetCustomer", StringComparison.OrdinalIgnoreCase) ? ProcDefinition : null;
            }
        }

        // ---------------------------------------------------------------- helpers

        private void RunBackgroundWork()
        {
            while (_work.Count > 0) _work.Dequeue()();
        }

        /// <summary>Opens (or replaces) the document; the caret is at the '|'. Returns the caret's position.</summary>
        private Position Open(string textWithCaret, out string text)
        {
            int caret = textWithCaret.IndexOf('|');
            Assert.True(caret >= 0, "no caret marker");
            text = textWithCaret.Remove(caret, 1);
            _documents.Open(new TextDocumentItem { Uri = Uri, LanguageId = "sql", Version = ++_version, Text = text });
            return new LineIndex(text).ToPosition(caret);
        }

        private void Connect(string database = "Shop", bool load = true)
        {
            _handlers.SetConnection(new SetConnectionParams { Uri = Uri, Server = ".", Database = database, Source = "test" });
            if (load) RunBackgroundWork();
        }

        private LspCompletionList Complete(string textWithCaret, string triggerCharacter = null)
        {
            var position = Open(textWithCaret, out _);
            return _handlers.Complete(new CompletionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = Uri },
                Position = position,
                Context = triggerCharacter == null
                    ? new CompletionContext { TriggerKind = CompletionTriggerKind.Invoked }
                    : new CompletionContext { TriggerKind = CompletionTriggerKind.TriggerCharacter, TriggerCharacter = triggerCharacter },
            });
        }

        private static List<string> Labels(LspCompletionList list) => list.Items.Select(i => i.Label).ToList();

        private static string Apply(string text, LspTextEdit edit)
        {
            var lines = new LineIndex(text);
            int start = lines.ToOffset(edit.Range.Start);
            int end = lines.ToOffset(edit.Range.End);
            return text.Substring(0, start) + edit.NewText + text.Substring(end);
        }

        private string SentNotifications() => Encoding.UTF8.GetString(_output.ToArray());

        private void WriteSettings(string json)
        {
            File.WriteAllText(Path.Combine(_settingsDir, "settings.json"), json);
            _engine.Reload();
        }

        // ---------------------------------------------------------------- ranges, filter text, sort text

        [Fact]
        public void Range_CountsUtf16_StaysOnTheCaretLine_AndCoversTheWholeWord()
        {
            Connect();
            // A surrogate pair before the word, CRLF line breaks, and the caret in the middle of "Custo".
            const string line0 = "select N'\U0001F600' as e, c.Cus";
            var list = Complete(line0 + "|to\r\nfrom Sales.Customer as c\r\n");

            var item = list.Items.First(i => i.Label == "CustomerID");
            int wordStart = line0.Length - "Cus".Length;
            Assert.Equal(0, item.TextEdit.Range.Start.Line);
            Assert.Equal(wordStart, item.TextEdit.Range.Start.Character);
            Assert.Equal(0, item.TextEdit.Range.End.Line);
            Assert.Equal(wordStart + "Custo".Length, item.TextEdit.Range.End.Character);
            Assert.Equal("CustomerID", item.TextEdit.NewText);
            Assert.Equal("CustomerID", item.FilterText);
            Assert.Equal(LspCompletionItemKind.Field, item.Kind);
            Assert.All(list.Items, i => Assert.Equal(0, i.TextEdit.Range.Start.Line));
        }

        [Fact]
        public void QuotedPrefix_KeepsTheBracketInFilterText()
        {
            Connect();
            // VS Code closes the bracket as it is typed: the word is "[Cus]" and the client filters with "[Cus".
            var list = Complete("select * from Sales.[Cus|]");
            var item = list.Items.First(i => i.Label == "Customer");
            Assert.Equal("[Customer", item.FilterText);
            Assert.Equal("select * from Sales.".Length, item.TextEdit.Range.Start.Character);
            Assert.Equal("select * from Sales.[Cus]".Length, item.TextEdit.Range.End.Character);
        }

        [Fact]
        public void SortText_FollowsQuillsRanking_AndDropsItemsThatDoNotMatch()
        {
            Connect();
            var list = Complete("select * from Sales.Customer as c where c.|");
            var sorted = list.Items.Select(i => i.SortText).ToList();
            Assert.Equal(sorted.OrderBy(s => s, StringComparer.Ordinal), sorted);
            Assert.Equal(sorted.Count, sorted.Distinct().Count());

            var typed = Complete("select * from Sales.Customer as c where c.acc|");
            Assert.Equal("AccountNumber", typed.Items[0].Label);
            Assert.DoesNotContain(typed.Items, i => i.Label == "PersonID");
        }

        [Fact]
        public void Description_FirstLineIsDetail_RestComesFromResolve()
        {
            Connect();
            var list = Complete("select * from Sales.|");
            var table = list.Items.First(i => i.Label == "Customer");
            Assert.Equal("table Sales.Customer", table.Detail);
            Assert.Null(table.Documentation);

            // The client echoes the item; data is a JsonElement by then.
            var echoed = JsonSerializer.Deserialize<LspCompletionItem>(JsonSerializer.Serialize(table, RpcJson.Options), RpcJson.Options);
            var resolved = _handlers.Resolve(echoed);
            var markdown = Assert.IsType<MarkupContent>(resolved.Documentation);
            Assert.Equal(MarkupContent.Markdown, markdown.Kind);
            Assert.Contains("| PK | CustomerID | int |", markdown.Value);
        }

        [Fact]
        public void CaretInsideParentheses_BecomesASnippetTabStop()
        {
            Connect();
            var list = Complete("select * from dbo.tvfO|");
            var item = list.Items.First(i => i.Label == "tvfOrders");
            Assert.Equal(InsertTextFormat.Snippet, item.InsertTextFormat);
            Assert.StartsWith("tvfOrders($0)", item.TextEdit.NewText);
        }

        [Fact]
        public void Snippet_EscapesDollarBraceAndBackslash()
        {
            Assert.Equal(@"a\$b\}c\\d", CompletionConverter.EscapeSnippet(@"a$b}c\d"));
        }

        [Fact]
        public void Snippet_PlaceholdersBecomeLinkedTabStops()
        {
            var engine = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());
            var snippet = new Snippet { Shortcut = "ssf", Body = "select $columns:*$ from $table$ where $table$.x = $$1$end$" };
            var e = engine.ExpandSnippet("ssf", 0, 3, snippet);
            Assert.Equal(@"select ${1:\*} from ${2:table} where $2.x = \$1$0".Replace(@"\*", "*"), CompletionConverter.SnippetText(e));
        }

        [Fact]
        public void Snippet_WithoutMarkersEndsAtTheEnd()
        {
            var engine = new QuillEngine(new QuillSettings(), TestProfiles.LowerCaseLeadingCommas());
            var e = engine.ExpandSnippet("x", 0, 1, new Snippet { Shortcut = "x", Body = "begin tran" });
            Assert.Equal("begin tran$0", CompletionConverter.SnippetText(e));
        }

        [Fact]
        public void Kinds_MapToLspKinds()
        {
            Assert.Equal(LspCompletionItemKind.Class, CompletionConverter.KindOf(CompletionKind.Table));
            Assert.Equal(LspCompletionItemKind.Method, CompletionConverter.KindOf(CompletionKind.Procedure));
            Assert.Equal(LspCompletionItemKind.Keyword, CompletionConverter.KindOf(CompletionKind.Keyword));
            Assert.Equal(LspCompletionItemKind.Variable, CompletionConverter.KindOf(CompletionKind.Variable));
            foreach (CompletionKind kind in Enum.GetValues(typeof(CompletionKind)))
                Assert.NotEqual(LspCompletionItemKind.Text, CompletionConverter.KindOf(kind));
        }

        [Fact]
        public void SplitDescription()
        {
            Assert.Equal(("keyword", (string)null), CompletionConverter.SplitDescription("keyword"));
            Assert.Equal(("table dbo.t", "  a int\n  b int"), CompletionConverter.SplitDescription("table dbo.t\n\n  a int\r\n  b int"));
            Assert.Equal(((string)null, (string)null), CompletionConverter.SplitDescription(""));
        }

        // ---------------------------------------------------------------- triggers

        [Fact]
        public void SpaceTrigger_OnlyAfterListKeywords()
        {
            Connect();
            Assert.Contains("Sales.Customer", Labels(Complete("select * from |", " ")));
            Assert.Empty(Complete("select |", " ").Items);
            Assert.Empty(Complete("set nocount on |", " ").Items);
            Assert.Empty(Complete("set identity_insert dbo.[Order] on |", " ").Items);
            Assert.Equal("h.CustomerID = c.CustomerID", Complete("select * from Sales.Customer as c join Sales.SalesOrderHeader as h on |", " ").Items[0].Label);
        }

        [Fact]
        public void DotTrigger_AfterNamesButNotNumbers()
        {
            Connect();
            Assert.Contains("CustomerID", Labels(Complete("select c.| from Sales.Customer as c", ".")));
            Assert.Empty(Complete("select 1.| from Sales.Customer as c", ".").Items);
            Assert.True(CompletionTriggers.AfterDot("[x].", 4));
            Assert.False(CompletionTriggers.AfterDot(" .", 2));
            Assert.True(CompletionTriggers.AfterKeyword("JOIN ", 5));
            Assert.False(CompletionTriggers.AfterKeyword("x.from ", 7));
        }

        [Fact]
        public void Settings_DisableTriggersOrCompletion()
        {
            Connect();
            WriteSettings("{ \"completion\": { \"autoListMembers\": false } }");
            Assert.Empty(Complete("select * from |", " ").Items);
            Assert.NotEmpty(Complete("select * from |").Items);

            WriteSettings("{ \"completion\": { \"enabled\": false } }");
            Assert.Empty(Complete("select * from |").Items);
        }

        // ---------------------------------------------------------------- connections and loading

        [Fact]
        public void WithoutConnection_ListsKeywordsAndIsComplete()
        {
            var list = Complete("sel|");
            Assert.False(list.IsIncomplete);
            Assert.Contains("SELECT", Labels(list));
            Assert.Equal("none", _handlers.Status(new ConnectionStatusParams { TextDocument = new TextDocumentIdentifier { Uri = Uri } }).State);
        }

        [Fact]
        public void BeforeTheLoad_ListIsIncomplete_ThenTheClientIsAskedToRefresh()
        {
            Open("select * from |", out _);
            Connect(load: false);
            var list = Complete("select * from |");
            Assert.True(list.IsIncomplete);
            Assert.DoesNotContain("Sales.Customer", Labels(list));
            Assert.Equal("loading", _handlers.Status(new ConnectionStatusParams { TextDocument = new TextDocumentIdentifier { Uri = Uri } }).State);

            RunBackgroundWork();
            Assert.Contains("quill/refreshCompletion", SentNotifications());
            Assert.Contains("\"version\":" + _version, SentNotifications());

            list = Complete("select * from |");
            Assert.False(list.IsIncomplete);
            Assert.Contains("Sales.Customer", Labels(list));
            var status = _handlers.Status(new ConnectionStatusParams { TextDocument = new TextDocumentIdentifier { Uri = Uri } });
            Assert.Equal("loaded", status.State);
            Assert.Equal(5, status.Objects);
            Assert.Equal(1, _source.Loads);
        }

        [Fact]
        public void UseStatement_SwitchesTheDatabase()
        {
            Connect();
            Complete("use Archive\r\ngo\r\nselect * from |");
            RunBackgroundWork();
            Assert.Contains("Archive", _source.Loaded);
            var status = _handlers.Status(new ConnectionStatusParams { TextDocument = new TextDocumentIdentifier { Uri = Uri } });
            Assert.Equal("Archive", status.Database);
        }

        [Fact]
        public void FailedLoad_IsReported_AndTheListIsNotIncompleteForever()
        {
            _source.Fail = new InvalidOperationException("Login failed for user 'x'.");
            Connect();
            Assert.Contains("Could not load the objects of Shop", SentNotifications());
            Assert.False(Complete("select * from |").IsIncomplete);
            var status = _handlers.Status(new ConnectionStatusParams { TextDocument = new TextDocumentIdentifier { Uri = Uri } });
            Assert.Equal("failed", status.State);
            Assert.Contains("Login failed", status.Message);
        }

        [Fact]
        public void ClearedConnection_StopsMetadata()
        {
            Connect();
            Assert.Contains("Sales.Customer", Labels(Complete("select * from |")));
            _handlers.SetConnection(new SetConnectionParams { Uri = Uri });
            Assert.DoesNotContain("Sales.Customer", Labels(Complete("select * from |")));
        }

        // ---------------------------------------------------------------- Tab expansions

        [Fact]
        public void Star_IsOfferedFirst_AsANoOpItemThatRunsTheExpandCommand()
        {
            Connect();
            var list = Complete("select *| from Sales.Customer as c");
            var first = list.Items[0];
            Assert.Equal(CompletionConverter.StarExpansionLabel, first.Label);
            Assert.True(first.Preselect);
            Assert.Equal(CompletionConverter.ExpandCommand, first.Command.Command);
            // A no-op: the "*" is rewritten with itself; the command does the expansion.
            Assert.Equal("*", first.TextEdit.NewText);
            Assert.Equal("*", first.FilterText);
            Assert.Equal("select ".Length, first.TextEdit.Range.Start.Character);
            Assert.Equal("select *".Length, first.TextEdit.Range.End.Character);
            Assert.Contains("CustomerID", first.Documentation as string ?? _handlers.Resolve(Echo(first)).Documentation as string);
        }

        [Fact]
        public void Star_ExpandsWithCaretAfterTheColumns_OnACrlfDocument()
        {
            Connect();
            var position = Open("select c.*| from Sales.Customer as c\r\nwhere c.CustomerID = 1\r\n", out var text);
            var result = _handlers.Expand(new ExpandAtCaretParams { TextDocument = new TextDocumentIdentifier { Uri = Uri }, Position = position });
            Assert.NotNull(result);
            string after = Apply(text, result.Edit);
            Assert.Contains("c.CustomerID", after.Substring(0, after.IndexOf("from", StringComparison.OrdinalIgnoreCase)));
            Assert.Contains("c.AccountNumber", after);
            // The statement is laid out by the profile; line breaks stay CRLF.
            Assert.EndsWith("c.CustomerID = 1\r\n", after);
            Assert.Equal(after.Split('\n').Length - 1, after.Split("\r\n").Length - 1);

            // The caret lands right after the last column.
            int caret = new LineIndex(after).ToOffset(result.Caret);
            Assert.EndsWith("AccountNumber", after.Substring(0, caret));
        }

        [Fact]
        public void Exec_ListOffersTheParameters_AndExpandReadsTheDefaults()
        {
            Connect();
            var list = Complete("exec dbo.uspFindOrders|");
            Assert.Equal(CompletionConverter.ParametersExpansionLabel, list.Items[0].Label);
            Assert.Equal(CompletionConverter.ExpandCommand, list.Items[0].Command.Command);
            Assert.Equal("uspFindOrders", list.Items[0].FilterText);
            // Picking the procedure itself only inserts its name.
            Assert.Null(list.Items.First(i => i.Label == "uspFindOrders").Command);
            Assert.Empty(_source.DefinitionRequests);
            Assert.DoesNotContain(CompletionConverter.ParametersExpansionLabel, Labels(Complete("exec dbo.uspGetCustomer| 1")));

            var position = Open("exec dbo.uspFindOrders|\r\n", out var text);
            var result = _handlers.Expand(new ExpandAtCaretParams { TextDocument = new TextDocumentIdentifier { Uri = Uri }, Position = position });
            Assert.NotNull(result);
            Assert.Equal(new[] { "Shop.dbo.uspFindOrders" }, _source.DefinitionRequests);
            string after = Apply(text, result.Edit);
            Assert.StartsWith("exec dbo.uspFindOrders", after, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("@CustomerID = null", after, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("@Top = 10", after);
            Assert.EndsWith("@Top = 10", after.Substring(0, new LineIndex(after).ToOffset(result.Caret)));
        }

        [Fact]
        public void Alter_ListOffersTheDefinition_AndExpandFetchesIt()
        {
            Connect();
            var list = Complete("alter procedure dbo.uspGetCustomer|");
            Assert.Equal(CompletionConverter.AlterExpansionLabel, list.Items[0].Label);
            Assert.Equal("uspGetCustomer", list.Items[0].FilterText);
            var proc = list.Items.First(i => i.Label == "uspGetCustomer");
            Assert.Equal(CompletionConverter.ExpandCommand, proc.Command?.Command);
            Assert.Empty(_source.DefinitionRequests);

            var position = Open("alter procedure dbo.uspGetCustomer|", out var text);
            var result = _handlers.Expand(new ExpandAtCaretParams { TextDocument = new TextDocumentIdentifier { Uri = Uri }, Position = position });
            Assert.NotNull(result);
            Assert.Equal(new[] { "Shop.dbo.uspGetCustomer" }, _source.DefinitionRequests);
            string after = Apply(text, result.Edit);
            Assert.StartsWith("alter PROCEDURE dbo.uspGetCustomer", after);
            Assert.Contains("WHERE CustomerID = @CustomerID;", after);
            // The caret stays right after the name, where it was.
            Assert.Equal("alter PROCEDURE dbo.uspGetCustomer".Length, new LineIndex(after).ToOffset(result.Caret));
        }

        [Fact]
        public void Expand_NothingThere_ReturnsNull()
        {
            Connect();
            var position = Open("select a| from Sales.Customer", out _);
            Assert.Null(_handlers.Expand(new ExpandAtCaretParams { TextDocument = new TextDocumentIdentifier { Uri = Uri }, Position = position }));
        }

        private static LspCompletionItem Echo(LspCompletionItem item) =>
            JsonSerializer.Deserialize<LspCompletionItem>(JsonSerializer.Serialize(item, RpcJson.Options), RpcJson.Options);

        // ---------------------------------------------------------------- connections

        [Fact]
        public void Connection_FromFields_IsWindowsAuthentication()
        {
            var c = DocumentConnection.From(new SetConnectionParams { Server = ".", Database = "Shop" });
            Assert.True(c.Supported);
            Assert.Equal(DocumentConnection.Integrated, c.Authentication);
            string cs = c.ConnectionString("Archive");
            Assert.Contains("Initial Catalog=Archive", cs);
            Assert.Contains("Integrated Security=True", cs);
            Assert.Contains("Application Name=Quill", cs);
            Assert.Contains("Trust Server Certificate=True", cs);
        }

        [Fact]
        public void Connection_SqlLogin_NeedsAPasswordFromTheClient()
        {
            Assert.False(DocumentConnection.From(new SetConnectionParams { Server = "db01", Authentication = "sqlLogin", User = "app" }).Supported);
            Assert.False(DocumentConnection.From(new SetConnectionParams { ConnectionString = "Data Source=db01;User ID=app" }).Supported);
            Assert.False(DocumentConnection.From(new SetConnectionParams { ConnectionString = "Data Source=db01;Authentication=Active Directory Interactive;User ID=a@b.c" }).Supported);
            Assert.Null(DocumentConnection.From(new SetConnectionParams { Uri = Uri }));
        }

        [Fact]
        public void Connection_PasswordNeverAppearsInKeyTextOrErrors()
        {
            const string secret = "S3cret!pw";
            var c = DocumentConnection.From(new SetConnectionParams { ConnectionString = $"Data Source=db01;Initial Catalog=Shop;User ID=app;Password={secret}", Source = "mssql" });
            Assert.True(c.Supported);
            Assert.Equal(DocumentConnection.SqlLogin, c.Authentication);
            Assert.Equal("Shop", c.Database);
            Assert.DoesNotContain(secret, c.Key);
            Assert.DoesNotContain(secret, c.ToString());
            Assert.Contains(secret, c.ConnectionString(null)); // needed to connect

            var ex = Assert.Throws<ArgumentException>(() => DocumentConnection.From(new SetConnectionParams { ConnectionString = $"Data Source=db01;Password='{secret}" }));
            Assert.DoesNotContain(secret, ex.Message);
        }

        [Fact]
        public void Connection_UnknownKeywordsAreLeftOut()
        {
            var c = DocumentConnection.From(new SetConnectionParams { ConnectionString = "Data Source=db01;Initial Catalog=Shop;Integrated Security=True;Some Future Keyword=1" });
            Assert.True(c.Supported);
            Assert.Equal("db01", c.Server);
            Assert.Equal(new[] { "some future keyword" }, c.SkippedKeywords);
            Assert.DoesNotContain("Future", c.ConnectionString(null));
        }

        // ---------------------------------------------------------------- the cache on its own

        [Fact]
        public void Cache_RetriesAFailedLoadAfterAMinute()
        {
            var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var source = new FakeSource { Fail = new InvalidOperationException("down") };
            var cache = new MetadataCache(source, () => new CompletionSettings(), _log, work => work(), () => now);
            var c = DocumentConnection.From(new SetConnectionParams { Server = "." });

            Assert.Null(cache.GetModel(c, "Shop", out var state));
            Assert.Equal(MetadataState.Failed, state);
            cache.GetModel(c, "Shop", out _);
            Assert.Equal(1, source.Loads);

            source.Fail = null;
            now += TimeSpan.FromSeconds(61);
            Assert.NotNull(cache.GetModel(c, "Shop", out state));
            Assert.Equal(MetadataState.Loaded, state);
            Assert.Equal(2, source.Loads);
        }

        [Fact]
        public void Cache_ReloadsOnlyWhenTheProbeChanges()
        {
            var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var source = new FakeSource();
            var cache = new MetadataCache(source, () => new CompletionSettings { MetadataRefreshMinutes = 3 }, _log, work => work(), () => now);
            var c = DocumentConnection.From(new SetConnectionParams { Server = "." });

            cache.GetModel(c, "Shop", out _);
            now += TimeSpan.FromMinutes(4);
            cache.GetModel(c, "Shop", out _);
            Assert.Equal(1, source.Loads);

            source.ProbeValue = "2";
            now += TimeSpan.FromMinutes(4);
            cache.GetModel(c, "Shop", out _);
            Assert.Equal(2, source.Loads);
        }

        [Fact]
        public void Cache_SkipsExcludedDatabases()
        {
            var source = new FakeSource();
            var cache = new MetadataCache(source, () => new CompletionSettings(), _log, work => work());
            var c = DocumentConnection.From(new SetConnectionParams { Server = "." });
            Assert.Null(cache.GetModel(c, "tempdb", out var state));
            Assert.Equal(MetadataState.Excluded, state);
            Assert.Equal(0, source.Loads);
        }

        [Fact]
        public void ReplaceSpan_IsClampedToTheCaretLine()
        {
            var doc = new TextDocument(Uri, "sql", 1, "ab\r\ncd");
            var list = new CompletionList { ReplaceStart = 0, ReplaceLength = 6 };
            Assert.Equal((4, 6), CompletionConverter.ReplaceSpan(doc, 5, list));
            Assert.Equal(new Range(new Position(1, 0), new Position(1, 2)).End.Character, doc.Lines.ToRange(4, 6).End.Character);
        }
    }
}

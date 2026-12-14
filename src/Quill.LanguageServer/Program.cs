using System;
using System.Linq;
using System.Reflection;
using Quill.LanguageServer.Documents;
using Quill.LanguageServer.Handlers;
using Quill.LanguageServer.JsonRpc;

namespace Quill.LanguageServer
{
    /// <summary>
    /// Quill language server: LSP over stdio. Usage: dotnet Quill.LanguageServer.dll [--stdio] [--verbose]
    /// (--stdio is accepted because vscode-languageclient passes it; stdio is the only transport.)
    /// Set QUILL_LS_VERBOSE=1 for the same effect as --verbose.
    /// </summary>
    internal static class Program
    {
        public static string Version { get; } =
            typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(Program).Assembly.GetName().Version?.ToString()
            ?? "0.0.0";

        private static int Main(string[] args)
        {
            if (args.Contains("--version"))
            {
                Console.WriteLine(Version);
                return 0;
            }

            var input = Console.OpenStandardInput();
            var output = Console.OpenStandardOutput();
            // stdout carries the protocol: send anything that writes to Console.Out to stderr instead.
            Console.SetOut(Console.Error);

            bool verbose = args.Contains("--verbose") || Environment.GetEnvironmentVariable("QUILL_LS_VERBOSE") == "1";
            var log = new Logger(Console.Error, verbose);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => log.Error("Unhandled exception", e.ExceptionObject as Exception);
            log.Info($"Quill language server {Version}, .NET {Environment.Version}, pid {Environment.ProcessId}");

            var server = new LspServer(new MessageTransport(input, output, log), log);
            var client = new ClientNotifier(server);
            using var engine = new EngineHost(log);
            var documents = new DocumentStore();

            // One entry per feature; each registers its own handlers and capabilities.
            ILspFeature[] features =
            {
                new TextSyncHandlers(documents, log),
                new FormattingHandlers(documents, engine, client, log),
                new SettingsHandlers(engine, client, log),
                new CompletionHandlers(documents, engine, client, log),
                new RenameHandlers(documents, engine, log),
            };

            new LifecycleHandlers(server, engine, client, features, log).Register();
            foreach (var feature in features) feature.Register(server);

            int exitCode = server.Run();
            log.Info($"Exiting with code {exitCode}");
            return exitCode;
        }
    }
}

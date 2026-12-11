using System;
using System.IO;

namespace Quill.LanguageServer
{
    /// <summary>
    /// Writes to stderr. stdout carries the protocol, so nothing else may ever write there; the VS Code
    /// client copies stderr into the "Quill SQL" output channel.
    /// </summary>
    internal sealed class Logger
    {
        private readonly TextWriter _writer;
        private readonly object _gate = new object();

        public Logger(TextWriter writer, bool verbose)
        {
            _writer = writer;
            Verbose = verbose;
        }

        public bool Verbose { get; }

        public void Trace(string message)
        {
            if (Verbose) Write("trace", message);
        }

        public void Info(string message) => Write("info", message);
        public void Warn(string message) => Write("warn", message);
        public void Error(string message, Exception ex = null) => Write("error", ex == null ? message : message + Environment.NewLine + ex);

        private void Write(string level, string message)
        {
            lock (_gate)
            {
                try
                {
                    _writer.WriteLine($"[{DateTime.Now:HH:mm:ss.fff} {level}] {message}");
                    _writer.Flush();
                }
                catch (IOException)
                {
                    // stderr gone (client exited): nothing useful left to do with the message.
                }
            }
        }
    }
}

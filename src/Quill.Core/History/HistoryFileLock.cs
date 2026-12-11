using System;
using System.IO;
using System.Threading;

namespace Quill.Core.History
{
    /// <summary>
    /// Cross-process write lock for a history folder: an exclusively opened ".lock" file. Every writer (each SSMS
    /// instance, the CLI import) takes it around appends, deletes and cleanup; readers never need it because files
    /// only grow, and deleted lines are overwritten in place with spaces (offsets never move).
    /// </summary>
    internal sealed class HistoryFileLock : IDisposable
    {
        public const string FileName = ".lock";
        private FileStream _stream;

        private HistoryFileLock(FileStream stream)
        {
            _stream = stream;
        }

        /// <summary>Waits up to <paramref name="timeout"/> for the lock. Throws IOException on timeout.</summary>
        public static HistoryFileLock Acquire(string folder, TimeSpan timeout)
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, FileName);
            var deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                try
                {
                    return new HistoryFileLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
                }
                catch (IOException) when (DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(15);
                }
                catch (UnauthorizedAccessException) when (DateTime.UtcNow < deadline)
                {
                    // Seen briefly on Windows while another process closes the file.
                    Thread.Sleep(15);
                }
            }
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _stream = null;
        }
    }
}

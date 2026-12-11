using System;
using System.IO;

namespace Quill.Core.Tests
{
    internal static class TestPaths
    {
        public static string RepoRoot
        {
            get
            {
                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Quill.slnx"))) dir = dir.Parent;
                return dir?.FullName ?? throw new InvalidOperationException("Repository root (Quill.slnx) not found");
            }
        }

        public static string Golden(params string[] parts) => Path.Combine(RepoRoot, "tests", "golden", Path.Combine(parts));

        public static string Lf(string s) => s.Replace("\r\n", "\n");
    }
}

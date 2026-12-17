using System.Collections.Generic;
using System.Linq;
using Quill.Core.Compare;
using Xunit;

namespace Quill.Core.Tests
{
    /// <summary>Compare Schemas' source and target scripts lined up.</summary>
    public class SideBySideTests
    {
        private static string[] Lines(string text) => text.Split('\n').Select(l => l.TrimEnd()).ToArray();

        [Fact]
        public void SameLinesShareARow_BlankRowsWhereOneSideHasMore()
        {
            var s = SideBySide.Of(
                "CREATE TABLE t (\n    Id int,\n    Name nvarchar(100),\n    Email nvarchar(200)\n);",
                "CREATE TABLE t (\n    Id int,\n    Name nvarchar(50)\n);");
            Assert.Equal(new[] { "CREATE TABLE t (", "    Id int,", "    Name nvarchar(100),", "    Email nvarchar(200)", ");" }, Lines(s.Left));
            Assert.Equal(new[] { "CREATE TABLE t (", "    Id int,", "    Name nvarchar(50)", "", ");" }, Lines(s.Right));
            Assert.Equal(5, s.Rows);
            Assert.Equal(new[] { 2 }, s.Changes);
            Assert.Equal(2, s.LeftMarks.Count);
            Assert.Single(s.RightMarks);
        }

        [Fact]
        public void MarksAreBandsAsWideAsTheWidestLine()
        {
            var s = SideBySide.Of("SELECT 1\nFROM a", "SELECT 1\nFROM somewhere_much_longer_than_forty_characters_wide");
            var mark = s.LeftMarks.Single();
            Assert.Equal("SELECT 1\n".Length, mark.Key);
            Assert.Equal(s.Left.Length - mark.Key, mark.Value);
            Assert.Equal(mark.Value, s.RightMarks.Single().Value);
            Assert.True(mark.Value >= "FROM somewhere_much_longer_than_forty_characters_wide".Length);
        }

        [Fact]
        public void NewOnOneSide_AllMarked()
        {
            var s = SideBySide.Of("CREATE PROCEDURE p\nAS\nSELECT 1", null);
            Assert.Equal(3, s.LeftMarks.Count);
            Assert.Empty(s.RightMarks);
            Assert.Equal("\n\n", s.Right);
            Assert.Equal(new[] { 0 }, s.Changes);
        }

        [Fact]
        public void TabsBecomeSpaces_TrailingSpaceAndLineEndsIgnored()
        {
            var s = SideBySide.Of("SELECT\r\n\ta,  \r\n\tb\r\n", "SELECT\n    a,\n    b");
            Assert.Empty(s.Changes);
            Assert.Equal("SELECT\n    a,\n    b", s.Left);
        }

        [Fact]
        public void SeparateChangesAreFoundSeparately()
        {
            var s = SideBySide.Of("a\nb\nc\nd\ne\nf", "a\nB\nc\nd\nE\nf");
            Assert.Equal(new[] { 1, 4 }, s.Changes);
        }

        [Fact]
        public void Loose_SpacingAndCaseAreTheSame()
        {
            var strict = SideBySide.Of("SELECT  a,\n  b\nFROM t", "select a,\n    b\nFROM T");
            Assert.Equal(new[] { 0 }, strict.Changes);
            var loose = SideBySide.Of("SELECT  a,\n  b\nFROM t", "select a,\n    b\nFROM T", loose: true);
            Assert.Empty(loose.Changes);
            // Each side still shows its own text.
            Assert.Equal("select a,\n    b\nFROM T", loose.Right);
        }

        [Fact]
        public void Runs_TheMarkedRowsOfEachSide()
        {
            // Two lines become one, then a line is added.
            var s = SideBySide.Of("a\nb\nc\nd\ne", "a\nX\nd\nY\ne");
            Assert.Equal(new[] { new KeyValuePair<int, int>(1, 2) }, s.LeftRuns);
            Assert.Equal(new[] { new KeyValuePair<int, int>(1, 1), new KeyValuePair<int, int>(4, 1) }, s.RightRuns);
            Assert.Equal(new[] { 1, 4 }, s.Changes);
        }
    }
}

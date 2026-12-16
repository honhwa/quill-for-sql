using Quill.Core.Vim;
using Xunit;

namespace Quill.Core.Tests
{
    public class ChangeListTests
    {
        /// <summary>A list of plain positions: line * 1000 + column.</summary>
        private static void Change(ChangeList<int> list, int line, int column)
        {
            int newest = list.Newest;
            list.Add(line * 1000 + column, line, column, newest / 1000, newest % 1000);
        }

        [Fact]
        public void TypingOnOneLineIsOneChange()
        {
            var list = new ChangeList<int>();
            Change(list, 3, 4);
            Change(list, 3, 5);
            Change(list, 3, 6);
            Assert.Equal(new[] { 3006 }, list.Entries);
        }

        [Fact]
        public void AnotherLineOrFarAlongTheSameLineIsANewChange()
        {
            var list = new ChangeList<int>();
            Change(list, 3, 4);
            Change(list, 9, 0);
            Change(list, 9, 200);
            Assert.Equal(new[] { 3004, 9000, 9200 }, list.Entries);
        }

        [Fact]
        public void GSemicolonGoesOlderAndGCommaNewer()
        {
            var list = new ChangeList<int>();
            Change(list, 1, 0);
            Change(list, 5, 0);
            Change(list, 9, 0);

            Assert.True(list.TryMove(1, out int at, out _));
            Assert.Equal(9000, at); // g; first goes to the newest change
            Assert.True(list.TryMove(1, out at, out _));
            Assert.Equal(5000, at);
            Assert.True(list.TryMove(-1, out at, out _));
            Assert.Equal(9000, at);
            Assert.False(list.TryMove(-1, out _, out string error));
            Assert.StartsWith("E663", error);
        }

        [Fact]
        public void ACountGoesAsFarAsTheListGoes()
        {
            var list = new ChangeList<int>();
            Change(list, 1, 0);
            Change(list, 5, 0);
            Assert.True(list.TryMove(9, out int at, out _));
            Assert.Equal(1000, at);
            Assert.False(list.TryMove(1, out _, out string error));
            Assert.StartsWith("E662", error);
        }

        [Fact]
        public void AChangeStartsOverFromTheNewest()
        {
            var list = new ChangeList<int>();
            Change(list, 1, 0);
            Change(list, 5, 0);
            list.TryMove(2, out _, out _);
            Change(list, 7, 0);
            Assert.True(list.TryMove(1, out int at, out _));
            Assert.Equal(7000, at);
        }

        [Fact]
        public void KeepsTheLastHundred()
        {
            var list = new ChangeList<int>();
            for (int line = 0; line < 150; line++) Change(list, line, 0);
            Assert.Equal(ChangeList<int>.MaxEntries, list.Count);
            Assert.Equal(50000, list.Entries[0]);
        }

        [Fact]
        public void AnEmptyListSaysSo()
        {
            Assert.False(new ChangeList<int>().TryMove(1, out _, out string error));
            Assert.StartsWith("E664", error);
        }
    }
}

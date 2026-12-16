using System;
using System.Collections.Generic;

namespace Quill.Core.Vim
{
    /// <summary>
    /// Vim's change list (:help changelist): where the text was changed, oldest first, for g; and g,. As in Vim,
    /// a change on the same line as the newest entry and within 79 columns of it moves that entry instead of
    /// adding one (typing a word is one change), the list keeps the last 100, and every change puts the place in
    /// the list back after the newest entry. <typeparamref name="T"/> is whatever keeps a position (the editor's
    /// tracking point).
    /// </summary>
    public sealed class ChangeList<T>
    {
        public const int MaxEntries = 100;

        /// <summary>Columns apart on one line that still count as the same change (Vim: 'textwidth', or 79).</summary>
        public const int SameChangeColumns = 79;

        private readonly List<T> _entries = new List<T>();
        private int _index;

        public int Count => _entries.Count;

        public IReadOnlyList<T> Entries => _entries;

        /// <summary>The newest entry, or default when there is none.</summary>
        public T Newest => _entries.Count == 0 ? default(T) : _entries[_entries.Count - 1];

        /// <summary>A change at (line, column); the newest entry is at (newestLine, newestColumn) now.</summary>
        public void Add(T entry, int line, int column, int newestLine, int newestColumn)
        {
            bool sameChange = _entries.Count > 0 && line == newestLine && Math.Abs(column - newestColumn) <= SameChangeColumns;
            if (sameChange) _entries[_entries.Count - 1] = entry;
            else
            {
                _entries.Add(entry);
                if (_entries.Count > MaxEntries) _entries.RemoveAt(0);
            }
            _index = _entries.Count;
        }

        /// <summary>
        /// g; (<paramref name="count"/> older) or g, (newer, a negative count): the entry to go to, as far as the list
        /// goes. False, with Vim's message, when there is nothing further that way.
        /// </summary>
        public bool TryMove(int count, out T entry, out string error)
        {
            entry = default(T);
            error = null;
            if (_entries.Count == 0)
            {
                error = "E664: Changelist is empty";
                return false;
            }
            if (count > 0 && _index == 0)
            {
                error = "E662: At start of changelist";
                return false;
            }
            if (count < 0 && _index >= _entries.Count - 1)
            {
                error = "E663: At end of changelist";
                return false;
            }
            _index = Math.Max(0, Math.Min(_entries.Count - 1, _index - count));
            entry = _entries[_index];
            return true;
        }
    }
}

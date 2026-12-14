namespace Quill.Core.Vim
{
    public enum SurroundKind
    {
        /// <summary>ys{motion}{char}, yss{char}</summary>
        Add,
        /// <summary>ds{char}</summary>
        Delete,
        /// <summary>cs{old}{new}</summary>
        Change,
        /// <summary>Visual mode S{char}</summary>
        Visual,
    }

    public enum SurroundStep
    {
        /// <summary>The key was taken; more are needed.</summary>
        More,
        /// <summary>The key does not fit: the command is dropped without an edit (as vim-surround does).</summary>
        Cancel,
        /// <summary>The command is complete: see <see cref="Surround.Plan"/>.</summary>
        Ready,
    }

    /// <summary>
    /// The keys of one vim-surround command after its start (ys, ds, cs, or S in visual mode), fed one at a time.
    /// What they mean follows tpope/vim-surround: ys takes a motion (w W e E $) or a text object (i/a with
    /// w W " ' ` ( ) b [ ] { } B &lt; &gt;) or s for the line, then the character to surround with; ds takes the
    /// character to delete; cs the old character and the new one.
    /// </summary>
    public sealed class SurroundKeys
    {
        private enum Phase { Motion, Object, Character, Target }

        private Phase _phase;

        private SurroundKeys(SurroundKind kind, bool linewise)
        {
            Kind = kind;
            Linewise = linewise;
            _phase = kind == SurroundKind.Add ? Phase.Motion : kind == SurroundKind.Visual ? Phase.Character : Phase.Target;
            Typed = kind == SurroundKind.Add ? "ys" : kind == SurroundKind.Delete ? "ds" : kind == SurroundKind.Change ? "cs" : "S";
        }

        public static SurroundKeys Add() => new SurroundKeys(SurroundKind.Add, false);
        public static SurroundKeys Delete() => new SurroundKeys(SurroundKind.Delete, false);
        public static SurroundKeys Change() => new SurroundKeys(SurroundKind.Change, false);
        public static SurroundKeys Visual(bool linewise) => new SurroundKeys(SurroundKind.Visual, linewise);

        public SurroundKind Kind { get; }
        /// <summary>Visual line mode: the lines are surrounded, the characters on lines of their own.</summary>
        public bool Linewise { get; }
        /// <summary>'i' or 'a' for a text object, '\0' for a motion.</summary>
        public char Scope { get; private set; }
        /// <summary>The motion (w W e E $), s for the line, or the text object's character (w W " ( ...).</summary>
        public char Motion { get; private set; }
        /// <summary>ds and cs: the surrounding to find.</summary>
        public char Target { get; private set; }
        /// <summary>ys, S and cs: what to surround with.</summary>
        public char Replacement { get; private set; }
        /// <summary>The keys so far, for a status line ("ysiw").</summary>
        public string Typed { get; private set; }

        public SurroundStep Feed(char c)
        {
            switch (_phase)
            {
                case Phase.Motion:
                    if (c == 's' || c == 'w' || c == 'W' || c == 'e' || c == 'E' || c == '$')
                    {
                        Motion = c;
                        _phase = Phase.Character;
                        return Took(c);
                    }
                    if (c == 'i' || c == 'a')
                    {
                        Scope = c;
                        _phase = Phase.Object;
                        return Took(c);
                    }
                    return SurroundStep.Cancel;

                case Phase.Object:
                    if (!IsObject(c)) return SurroundStep.Cancel;
                    Motion = c;
                    _phase = Phase.Character;
                    return Took(c);

                case Phase.Target:
                    if (!Surround.IsSurroundCharacter(c)) return SurroundStep.Cancel;
                    Target = c;
                    if (Kind == SurroundKind.Delete)
                    {
                        Typed += c;
                        return SurroundStep.Ready;
                    }
                    _phase = Phase.Character;
                    return Took(c);

                default:
                    if (!Surround.IsSurroundCharacter(c)) return SurroundStep.Cancel;
                    Replacement = c;
                    Typed += c;
                    return SurroundStep.Ready;
            }
        }

        private SurroundStep Took(char c)
        {
            Typed += c;
            return SurroundStep.More;
        }

        private static bool IsObject(char c) => "wW\"'`()b[]{}B<>".IndexOf(c) >= 0;
    }
}

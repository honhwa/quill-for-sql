using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Quill.Setup
{
    internal sealed class MainForm : Form
    {
        private static readonly Color Accent = Color.FromArgb(46, 72, 170);
        private static readonly Color AccentDark = Color.FromArgb(33, 52, 138);
        private static readonly Color Muted = Color.FromArgb(96, 96, 96);
        private static readonly Color Warn = Color.FromArgb(176, 80, 0);
        private static readonly Color Good = Color.FromArgb(16, 124, 16);
        private static readonly Color Bad = Color.FromArgb(196, 43, 28);
        private static readonly Color FooterBack = Color.FromArgb(243, 243, 243);

        private readonly bool _uninstallMode;
        /// <summary>Started by Quill's Update (/update): updates what has Quill once SSMS has closed, by itself.</summary>
        private readonly bool _updateMode;
        private bool _updateStarted;

        /// <summary>Update started in this SSMS (its Common7\IDE folder): update it alone, without asking anything.</summary>
        private readonly string _onlyIde;

        /// <summary>Open that SSMS again afterwards (Close SSMS and update).</summary>
        private readonly bool _reopenAfter;

        /// <summary>Updating <see cref="_onlyIde"/> unattended: it has Quill. False when it can't be found here (all with Quill are offered instead).</summary>
        private bool _quiet;

        private readonly DateTime _startedUtc = DateTime.UtcNow;

        /// <summary>
        /// Close SSMS and update reopens SSMS only when it closed soon after: closing could be cancelled (unsaved
        /// windows), and SSMS closed hours later at the end of the day should stay closed.
        /// </summary>
        private static readonly TimeSpan ReopenWithin = TimeSpan.FromMinutes(10);
        /// <summary>Update mode: the SSMS folders seen open while waiting, offered to open again afterwards.</summary>
        private readonly HashSet<string> _seenRunning = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Button _reopen;
        private readonly List<Row> _rows = new List<Row>();
        private readonly Timer _timer = new Timer { Interval = 1000 };
        private readonly ToolTip _tips = new ToolTip();

        private FlowLayoutPanel _list;
        private CheckBox _sqlComplete;
        private Label _sqlCompleteNote;
        private LinkLabel _warning;
        private ProgressBar _progress;
        private Label _result;
        private TextBox _details;
        private LinkLabel _toggleDetails;
        private Button _install;
        private Button _uninstall;
        private Button _close;
        private bool _busy;
        private HashSet<string> _running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Quill Settings windows running now (it stays open after SSMS closes, and holds files in Quill's SSMS folder).</summary>
        private List<(int Id, string Path)> _settingsRunning = new List<(int, string)>();
        private readonly HashSet<int> _askedToClose = new HashSet<int>();

        private enum Extra { VsVim, Vimrc, Shortcuts, Look, Options, Profiles, Snippets }

        /// <summary>One of the personal extras under "Also set up".</summary>
        private sealed class ExtraRow
        {
            public Extra Kind;
            public CheckBox Check;
            public Label Note;
            /// <summary>Applies to the SSMS 21+ versions ticked above.</summary>
            public bool PerSsms;
        }

        private readonly List<ExtraRow> _extras = new List<ExtraRow>();
        private Label _extrasTitle;
        private FlowLayoutPanel _extrasPanel;

        // "Advanced": SQL Complete and the extras, folded away behind one line that says what will happen.
        private FlowLayoutPanel _advancedRow;
        private LinkLabel _advancedToggle;
        private Label _advancedSummary;
        private FlowLayoutPanel _advancedPanel;
        private bool _advancedOpen;
        // What is offered, kept apart from Control.Visible, which also reads false while Advanced is folded.
        private bool _offerSqlComplete;
        // Vim keys only mean something with VsVim: this Setup brings it, or an SSMS 21 or later has it.
        private bool _offerVimKeys;
        private bool OfferExtras => !_uninstallMode && !_updateMode && _extras.Any(Offered);
        private bool Offered(ExtraRow x) => x.Kind != Extra.Shortcuts || _offerVimKeys;
        private const int CollapsedHeight = 600;

        private sealed class Row
        {
            public Target Target;
            public CheckBox Check;
            public Label Status;
            /// <summary>"update just this one": acts on this row alone, without the extras.</summary>
            public LinkLabel Only;
            public SsmsTarget Ssms => Target as SsmsTarget;
        }

        public MainForm(bool uninstallMode, bool updateMode = false, string onlyIde = null, bool reopenAfter = false)
        {
            _uninstallMode = uninstallMode;
            _updateMode = updateMode && !uninstallMode;
            _onlyIde = _updateMode && !string.IsNullOrWhiteSpace(onlyIde) ? onlyIde : null;
            _reopenAfter = reopenAfter;
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9F);
            Text = "Quill Setup";
            Icon = LoadIcon();
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            ClientSize = new Size(640, CollapsedHeight);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty, Padding = Padding.Empty };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildBody(), 0, 1);
            root.Controls.Add(BuildFooter(), 0, 2);
            Controls.Add(root);
            ResumeLayout(false);
            PerformLayout();

            _timer.Tick += (s, e) => RefreshRunning();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Detect(firstTime: true);
            _timer.Start();
            // Started by Quill's Update while SSMS is open: wait out of the way, in the taskbar, until it closes.
            if (_quiet)
            {
                // Updating one SSMS for Quill's Update in it: all from the taskbar (it may have started already).
                WindowState = FormWindowState.Minimized;
                if (!_updateStarted) Text = $"Quill Setup - updates {QuietName} when it closes";
            }
            else if (_updateMode && !_updateStarted)
            {
                WindowState = FormWindowState.Minimized;
                Text = "Quill Setup - updates when SSMS closes";
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy)
            {
                e.Cancel = true;
                return;
            }
            _timer.Stop();
            base.OnFormClosing(e);
        }

        // ---------------------------------------------------------------- layout

        private Control BuildHeader()
        {
            var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = AccentDark };
            header.Paint += (s, e) =>
            {
                using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(header.ClientRectangle, Accent, AccentDark, 0f))
                    e.Graphics.FillRectangle(b, header.ClientRectangle);
            };
            var icon = new PictureBox
            {
                Image = LoadLogo(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Location = new Point(22, 18),
                Size = new Size(48, 48),
                BackColor = Color.Transparent,
            };
            var title = new Label
            {
                Text = _uninstallMode ? "Remove Quill" : _updateMode ? "Update Quill" : "Quill",
                Font = new Font("Segoe UI Semibold", 17F),
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(82, 12),
            };
            string built = Payload.BuildTime != null ? ", built " + Payload.BuildTime : "";
            var subtitle = new Label
            {
                Text = "T-SQL formatting and IntelliSense for SQL Server Management Studio\r\nVersion " + Payload.Version + built,
                ForeColor = Color.FromArgb(214, 222, 245),
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(84, 46),
            };
            header.Controls.Add(icon);
            header.Controls.Add(title);
            header.Controls.Add(subtitle);
            return header;
        }

        private Control BuildBody()
        {
            var body = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                Padding = new Padding(22, 16, 22, 6),
                Margin = Padding.Empty,
            };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var intro = new Label
            {
                Text = _uninstallMode ? "Remove Quill from:" : _updateMode ? "Update Quill in:" : "Install Quill into:",
                Font = new Font("Segoe UI Semibold", 10F),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 6),
            };
            _list = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Margin = new Padding(0, 0, 0, 6),
            };
            _sqlComplete = new CheckBox
            {
                Text = "Turn off SQL Complete in the SSMS versions selected above",
                AutoSize = true,
                Checked = true,
                Margin = new Padding(0, 4, 0, 0),
            };
            _sqlComplete.CheckedChanged += (s, e) => UpdateButtons();
            _sqlCompleteNote = new Label
            {
                Text = "Both would format your SQL and pop up suggestions at the same time. Nothing of Devart's is deleted, "
                    + "and removing Quill later turns SQL Complete back on.",
                ForeColor = Muted,
                AutoSize = true,
                MaximumSize = new Size(580, 0),
                Margin = new Padding(18, 0, 0, 8),
            };
            BuildExtras();
            BuildAdvanced();
            // Shown at install: the one thing Quill sends anywhere on its own.
            var updateNote = new Label
            {
                Text = "Quill for SSMS checks GitHub for new versions when SSMS starts and once a day. "
                    + "You can turn this off in Quill Settings > Updates.",
                ForeColor = Muted,
                AutoSize = true,
                MaximumSize = new Size(590, 0),
                Margin = new Padding(0, 6, 0, 2),
                Visible = !_uninstallMode,
            };
            _warning = new LinkLabel { ForeColor = Warn, LinkColor = Accent, ActiveLinkColor = Accent, AutoSize = true, MaximumSize = new Size(590, 0), Margin = new Padding(0, 2, 0, 4), Visible = false };
            _warning.LinkClicked += (s, e) => FileLocks.AskSettingsToClose(BlockingSettings().Select(x => x.Id));
            _progress = new ProgressBar { Style = ProgressBarStyle.Marquee, Height = 6, Dock = DockStyle.Top, Margin = new Padding(0, 4, 0, 4), Visible = false };
            _result = new Label { AutoSize = true, MaximumSize = new Size(590, 0), Margin = new Padding(0, 2, 0, 2), Visible = false };
            _toggleDetails = new LinkLabel { Text = "Show details", AutoSize = true, Margin = new Padding(0, 2, 0, 2), Visible = false, LinkColor = Accent };
            _toggleDetails.LinkClicked += (s, e) => SetDetailsVisible(!_details.Visible);
            _details = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 8.5F),
                BackColor = Color.FromArgb(250, 250, 250),
                Dock = DockStyle.Fill,
                Height = 110,
                Visible = false,
                WordWrap = false,
            };

            body.RowCount = 10;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 8; i++) body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(intro, 0, 0);
            body.Controls.Add(_list, 0, 1);
            body.Controls.Add(_advancedRow, 0, 2);
            body.Controls.Add(_advancedPanel, 0, 3);
            body.Controls.Add(updateNote, 0, 4);
            body.Controls.Add(_warning, 0, 5);
            body.Controls.Add(_progress, 0, 6);
            body.Controls.Add(_result, 0, 7);
            body.Controls.Add(_toggleDetails, 0, 8);
            body.Controls.Add(_details, 0, 9);
            return body;
        }

        private void BuildAdvanced()
        {
            _advancedToggle = new LinkLabel
            {
                Text = "\u25B8 Advanced",
                AutoSize = true,
                LinkColor = Accent,
                ActiveLinkColor = AccentDark,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Font = new Font("Segoe UI Semibold", 9.75F),
                Margin = new Padding(0, 2, 8, 2),
            };
            _advancedToggle.LinkClicked += (s, e) => SetAdvancedOpen(!_advancedOpen);
            _advancedSummary = new Label { AutoSize = true, ForeColor = Muted, MaximumSize = new Size(480, 0), Margin = new Padding(0, 4, 0, 2) };
            _advancedRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 2, 0, 4),
            };
            _advancedRow.Controls.Add(_advancedToggle);
            _advancedRow.Controls.Add(_advancedSummary);
            _advancedPanel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Dock = DockStyle.Top,
                Margin = new Padding(14, 0, 0, 4),
                Visible = false,
            };
            _advancedPanel.Controls.Add(_sqlComplete);
            _advancedPanel.Controls.Add(_sqlCompleteNote);
            _advancedPanel.Controls.Add(_extrasTitle);
            _advancedPanel.Controls.Add(_extrasPanel);
        }

        private void SetAdvancedOpen(bool open)
        {
            _advancedOpen = open;
            _advancedToggle.Text = (open ? "\u25BE" : "\u25B8") + " Advanced";
            _advancedSummary.Visible = !open;
            _advancedPanel.Visible = open;
            int height = CollapsedHeight;
            if (open)
            {
                height += _advancedPanel.GetPreferredSize(new Size(590, 0)).Height;
                height = Math.Min(height, Screen.FromControl(this).WorkingArea.Height - 60);
            }
            ClientSize = new Size(ClientSize.Width, height);
        }

        /// <summary>What the folded "Advanced" part will do, in one line.</summary>
        private void UpdateAdvanced()
        {
            bool any = _offerSqlComplete || OfferExtras;
            _advancedRow.Visible = any;
            if (!any)
            {
                if (_advancedOpen) SetAdvancedOpen(false);
                return;
            }
            var parts = new List<string>();
            if (_offerSqlComplete) parts.Add(_sqlComplete.Checked ? "turns off SQL Complete" : "leaves SQL Complete on");
            var names = _extras.Where(x => x.Check.Checked && x.Check.Enabled).Select(x => ShortName(x.Kind)).ToList();
            if (names.Count > 0) parts.Add((parts.Count > 0 ? "also sets up " : "sets up ") + Join(names));
            string text = parts.Count == 0 ? "nothing extra" : string.Join("; ", parts);
            _advancedSummary.Text = char.ToUpperInvariant(text[0]) + text.Substring(1) + ".";
        }

        private static string ShortName(Extra kind)
        {
            switch (kind)
            {
                case Extra.VsVim: return "VsVim";
                case Extra.Vimrc: return "your " + Personal.VimrcName;
                case Extra.Shortcuts: return "Vim keys";
                case Extra.Look: return "your SSMS look";
                case Extra.Profiles: return ProfilesTitle(lower: true);
                case Extra.Snippets: return "your snippets";
                default: return "your other SSMS options";
            }
        }

        /// <summary>The personal extras this Setup carries (tools\collect-personal.ps1), each with its own box.</summary>
        private void BuildExtras()
        {
            string about = Personal.About;
            _extrasTitle = new Label
            {
                Text = "Also set up" + (about != null ? " (" + char.ToLowerInvariant(about[0]) + about.Substring(1) + ")" : "") + ":",
                Font = new Font("Segoe UI Semibold", 10F),
                AutoSize = true,
                Margin = new Padding(0, 6, 0, 2),
            };
            _extrasPanel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 6),
            };
            void Add(Extra kind, string text, bool perSsms)
            {
                var row = new ExtraRow
                {
                    Kind = kind,
                    PerSsms = perSsms,
                    Check = new CheckBox { Text = text, AutoSize = true, Margin = new Padding(0, 4, 0, 0) },
                    Note = new Label { AutoSize = true, ForeColor = Muted, MaximumSize = new Size(570, 0), Margin = new Padding(18, 0, 0, 2) },
                };
                row.Check.CheckedChanged += (s, e) => UpdateButtons();
                _extras.Add(row);
                _extrasPanel.Controls.Add(row.Check);
                _extrasPanel.Controls.Add(row.Note);
            }
            if (Personal.VsVimFile != null) Add(Extra.VsVim, $"VsVim {Personal.VsVimVersion} (Vim keys) in SSMS 21 and later", true);
            if (Personal.VimrcFile != null) Add(Extra.Vimrc, "Your " + Personal.VimrcName, false);
            Add(Extra.Shortcuts, "Vim keys and SSMS 17 shortcuts in SSMS 21 and later", true);
            if (Personal.SsmsSettings(look: true).Count > 0) Add(Extra.Look, "Your SSMS look", true);
            if (Personal.SsmsSettings(look: false).Count > 0) Add(Extra.Options, "Your other SSMS options", true);
            if (Personal.ProfileFiles.Count > 0) Add(Extra.Profiles, ProfilesTitle(lower: false), false);
            if (Personal.SnippetsFile != null) Add(Extra.Snippets, $"Your snippets ({Personal.SnippetCount})", false);
        }

        /// <summary>"Your Work formatting profile" / "your formatting profiles (Work, Wide)".</summary>
        private static string ProfilesTitle(bool lower)
        {
            var names = Personal.ProfileNames;
            string text = names.Count == 1 ? $"Your {names[0]} formatting profile" : $"Your formatting profiles ({string.Join(", ", names)})";
            return lower ? "y" + text.Substring(1) : text;
        }

        private void UpdateExtras(bool firstTime)
        {
            bool show = OfferExtras;
            _extrasTitle.Visible = show;
            _extrasPanel.Visible = show;
            if (!show) return;
            var found = _rows.Where(r => r.Ssms != null && r.Ssms.NewShell).Select(r => r.Ssms).ToList();
            bool anyTicked = _rows.Any(r => r.Ssms != null && r.Ssms.NewShell && r.Check.Checked);
            foreach (var x in _extras)
            {
                x.Check.Visible = x.Note.Visible = Offered(x);
                if (!Offered(x))
                {
                    x.Check.Checked = false;
                    continue;
                }
                string note;
                bool byDefault = true;
                switch (x.Kind)
                {
                    case Extra.VsVim:
                        note = found.Count == 0 ? "Needs SSMS 21 or later, which was not found."
                            : string.Join("; ", found.Select(t => t.VsVimVersion != null ? $"SSMS {t.Major} has VsVim {t.VsVimVersion}" : $"Not in SSMS {t.Major} yet"))
                              + ". VsVim reads your vimrc.";
                        byDefault = found.Any(t => t.VsVimVersion == null);
                        break;
                    case Extra.Vimrc:
                        switch (Personal.VimrcStateHere)
                        {
                            case VimrcState.Missing:
                                note = "Not on this computer yet; it goes to " + Personal.VimrcTarget + ".";
                                break;
                            case VimrcState.Same:
                                note = "Already the same here.";
                                byDefault = false;
                                break;
                            default:
                                note = $"A different {Personal.VimrcName} is here. Tick this to replace it; the current one is kept as {Personal.VimrcName}.before-quill.";
                                byDefault = false;
                                break;
                        }
                        break;
                    case Extra.Shortcuts:
                        note = "The query editor's Ctrl keys go to Vim, as ViEmu had them in SSMS 17 (Ctrl+E, D, T, R, U, B, F, I, P, Y and more). "
                            + "F5 or Alt+X executes, Alt+R toggles the results pane, Alt+D picks the database, Ctrl+Shift+N opens a new query; "
                            + "Ctrl+C, V, N and Q stay with SSMS. Quill sets them the next time SSMS starts; every other shortcut stays.";
                        break;
                    case Extra.Profiles:
                        string active = Personal.ActiveProfile;
                        string makeActive = active == null ? ""
                            : string.Equals(Personal.ActiveProfileHere, active, StringComparison.OrdinalIgnoreCase) ? $" {active} is already the active profile."
                            : $" {active} becomes the active profile.";
                        switch (Personal.ProfilesStateHere)
                        {
                            case VimrcState.Missing:
                                note = "Goes to " + Personal.ProfilesFolder + "." + makeActive;
                                break;
                            case VimrcState.Same:
                                note = "Already the same here." + makeActive;
                                byDefault = makeActive.Contains("becomes");
                                break;
                            default:
                                note = "A different copy is here. Tick this to replace it; the current one is kept as .json.before-quill." + makeActive;
                                byDefault = false;
                                break;
                        }
                        break;
                    case Extra.Snippets:
                        switch (Personal.SnippetsStateHere)
                        {
                            case VimrcState.Missing:
                                note = "Goes to " + Personal.SnippetsTarget + ". Yours replace Quill's built-in snippets with the same shortcut (ssf, bt ...).";
                                break;
                            case VimrcState.Same:
                                note = "Already the same here.";
                                byDefault = false;
                                break;
                            default:
                                note = "Different snippets are here. Tick this to replace them; the current file is kept as snippets.json.before-quill.";
                                byDefault = false;
                                break;
                        }
                        break;
                    case Extra.Look:
                        var missing = Personal.Fonts.Where(f => !Personal.FontInstalled(f.Name, f.File)).Select(f => Path.GetFileNameWithoutExtension(f.File)).ToList();
                        note = Personal.LookSummary + "." + (missing.Count > 0 ? " Installs the fonts this computer lacks: " + string.Join(", ", missing) + "." : "");
                        break;
                    default:
                        note = OptionsSummary() + ". Paths in your profile follow this account.";
                        break;
                }
                if (x.PerSsms && found.Count > 0 && !anyTicked) note += " Tick an SSMS 21 or later above to apply this.";
                x.Note.Text = note;
                x.Check.Enabled = !_busy && (!x.PerSsms || anyTicked);
                if (firstTime) x.Check.Checked = byDefault && (!x.PerSsms || found.Count > 0);
            }
        }

        private static string OptionsSummary()
        {
            var keys = Personal.SsmsSettings(look: false).Select(kv => kv.Key).ToList();
            var areas = new List<string>();
            void Area(string prefix, string label)
            {
                if (keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) && !areas.Contains(label)) areas.Add(label);
            }
            Area("executionResults.", "query results");
            Area("sqlServerObjectExplorer.", "scripting");
            Area("connectionDialog.", "the connection dialog");
            Area("languages.", "editor");
            Area("environment.", "environment");
            return $"{keys.Count} setting{(keys.Count == 1 ? "" : "s")}" + (areas.Count > 0 ? ": " + string.Join(", ", areas) : "");
        }

        private Control BuildFooter()
        {
            var footer = new Panel { Dock = DockStyle.Fill, BackColor = FooterBack, Margin = Padding.Empty };
            footer.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(224, 224, 224))) e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
            };
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                WrapContents = false,
                Padding = new Padding(0, 13, 14, 0),
                BackColor = FooterBack,
            };
            _close = MakeButton("Close", primary: false);
            _close.Click += (s, e) => Close();
            _uninstall = MakeButton("Uninstall", primary: _uninstallMode);
            _uninstall.Click += async (s, e) => await RunAsync(install: false);
            _install = MakeButton("Install", primary: !_uninstallMode);
            _install.Click += async (s, e) => await RunAsync(install: true);
            _reopen = MakeButton("Open SSMS", primary: true);
            _reopen.Visible = false;
            _reopen.Click += (s, e) => ReopenSsms();
            // Right to left: Close at the far right, then Uninstall, then Install (Open SSMS after an update).
            buttons.Controls.Add(_close);
            buttons.Controls.Add(_uninstall);
            buttons.Controls.Add(_install);
            buttons.Controls.Add(_reopen);
            AcceptButton = _uninstallMode ? _uninstall : _install;
            CancelButton = _close;

            var link = new LinkLabel
            {
                Text = "Settings and logs",
                AutoSize = true,
                Location = new Point(20, 20),
                LinkColor = Accent,
                BackColor = FooterBack,
            };
            link.LinkClicked += (s, e) =>
            {
                Directory.CreateDirectory(Installer.SettingsFolder);
                Process.Start("explorer.exe", "\"" + Installer.SettingsFolder + "\"")?.Dispose();
            };
            // Running SSMS is checked every second anyway; this looks at everything again (Quill, VsVim, fonts).
            var refresh = new LinkLabel
            {
                Text = "Refresh",
                AutoSize = true,
                Location = new Point(20 + link.PreferredWidth + 18, 20),
                LinkColor = Accent,
                BackColor = FooterBack,
            };
            refresh.LinkClicked += (s, e) =>
            {
                if (_busy) return;
                UseWaitCursor = true;
                try
                {
                    Detect(firstTime: false);
                }
                finally
                {
                    UseWaitCursor = false;
                }
            };
            footer.Controls.Add(buttons);
            footer.Controls.Add(link);
            footer.Controls.Add(refresh);
            return footer;
        }

        private static Button MakeButton(string text, bool primary)
        {
            var b = new Button
            {
                Text = text,
                Size = new Size(96, 30),
                Margin = new Padding(8, 0, 0, 0),
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                Cursor = Cursors.Hand,
            };
            void Style()
            {
                if (primary)
                {
                    b.BackColor = b.Enabled ? Accent : Color.FromArgb(200, 205, 222);
                    b.ForeColor = Color.White;
                    b.FlatAppearance.BorderSize = 0;
                    b.FlatAppearance.MouseOverBackColor = AccentDark;
                    b.FlatAppearance.MouseDownBackColor = AccentDark;
                }
                else
                {
                    b.BackColor = Color.White;
                    b.ForeColor = b.Enabled ? Color.Black : Color.FromArgb(160, 160, 160);
                    b.FlatAppearance.BorderColor = Color.FromArgb(204, 204, 204);
                    b.FlatAppearance.BorderSize = 1;
                    b.FlatAppearance.MouseOverBackColor = Color.FromArgb(240, 240, 240);
                }
            }
            b.EnabledChanged += (s, e) => Style();
            Style();
            return b;
        }

        // ---------------------------------------------------------------- state

        private void Detect(bool firstTime)
        {
            var previous = _rows.ToDictionary(r => r.Target.Location, r => r.Check.Checked, StringComparer.OrdinalIgnoreCase);
            var targets = new List<Target>();
            targets.AddRange(SsmsTarget.FindAll());
            if (Payload.HasVsix) targets.AddRange(CodeTarget.FindAll());
            _running = SsmsTarget.RunningIdeFolders();
            _settingsRunning = FileLocks.RunningSettings();
            if (firstTime && _onlyIde != null)
            {
                _quiet = targets.OfType<SsmsTarget>().Any(s => IsOnly(s) && s.Quill != QuillState.NotInstalled);
                Log(_quiet ? "Update: " + _onlyIde + " alone, without asking" : "Update: no Quill in " + _onlyIde + ", offering every install");
            }

            _list.SuspendLayout();
            _list.Controls.Clear();
            _rows.Clear();
            if (targets.Count == 0)
            {
                _list.Controls.Add(new Label
                {
                    Text = "No SQL Server Management Studio was found on this computer.",
                    ForeColor = Muted,
                    AutoSize = true,
                    Margin = new Padding(0, 4, 0, 0),
                });
            }
            foreach (var t in targets)
            {
                // Updating touches only what has Quill: the rest is not listed.
                if (_updateMode && t.Quill == QuillState.NotInstalled) continue;
                if (_quiet && !(t is SsmsTarget only && IsOnly(only))) continue;
                var row = new Row { Target = t };
                row.Check = new CheckBox
                {
                    Text = t.Title,
                    AutoSize = true,
                    Font = new Font("Segoe UI", 9.75F),
                    Margin = new Padding(0, 6, 0, 0),
                    Checked = previous.TryGetValue(t.Location, out bool was) ? was : DefaultChecked(t),
                };
                row.Check.CheckedChanged += (s, e) =>
                {
                    UpdateExtras(firstTime: false);
                    UpdateButtons();
                };
                row.Status = new Label
                {
                    AutoSize = true,
                    ForeColor = Muted,
                    Margin = new Padding(18, 0, 0, 2),
                    MaximumSize = new Size(570, 0),
                };
                row.Only = new LinkLabel
                {
                    AutoSize = true,
                    LinkColor = Accent,
                    ActiveLinkColor = AccentDark,
                    LinkBehavior = LinkBehavior.HoverUnderline,
                    Margin = new Padding(12, 8, 0, 0),
                };
                row.Only.LinkClicked += async (s, e) => await RunAsync(install: !_uninstallMode, only: row);
                var line = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
                line.Controls.Add(row.Check);
                line.Controls.Add(row.Only);
                _tips.SetToolTip(row.Check, t.Location);
                _tips.SetToolTip(row.Status, t.Location);
                _rows.Add(row);
                _list.Controls.Add(line);
                _list.Controls.Add(row.Status);
            }
            _list.ResumeLayout();

            bool anySqlComplete = _rows.Any(r => r.Ssms != null && r.Ssms.SqlComplete != SqlCompleteState.None);
            _offerSqlComplete = anySqlComplete && !_uninstallMode && !_updateMode;
            _sqlComplete.Visible = _offerSqlComplete;
            _sqlCompleteNote.Visible = _offerSqlComplete;
            _offerVimKeys = Personal.VsVimFile != null || _rows.Any(r => r.Ssms != null && r.Ssms.NewShell && r.Ssms.VsVimVersion != null);
            UpdateStatuses();
            UpdateExtras(firstTime);
            UpdateButtons();
        }

        /// <summary>
        /// What starts ticked. Installing: every SSMS without an active SQL Complete (where the two would clash,
        /// the choice is left to you), and VS Code / ADS only to update a Quill already there. Uninstalling:
        /// everything that has Quill.
        /// </summary>
        private bool DefaultChecked(Target t)
        {
            var ssms = t as SsmsTarget;
            if (_updateMode) return t.Quill != QuillState.NotInstalled;
            if (_uninstallMode) return t.Quill != QuillState.NotInstalled || (ssms != null && ssms.SqlComplete == SqlCompleteState.OffByQuill);
            if (ssms != null) return ssms.SqlComplete != SqlCompleteState.On;
            return t.Quill != QuillState.NotInstalled;
        }

        private void UpdateStatuses()
        {
            foreach (var r in _rows)
            {
                var parts = new List<string>();
                switch (r.Target.Quill)
                {
                    case QuillState.NotInstalled: parts.Add("Quill not installed"); break;
                    case QuillState.ThisBuild: parts.Add("Quill installed (this version)"); break;
                    default:
                        var code = r.Target as CodeTarget;
                        parts.Add(code != null ? $"Quill {code.InstalledVersion} installed" : "Quill installed (an older or different build)");
                        break;
                }
                bool running = false;
                if (r.Ssms != null)
                {
                    if (r.Ssms.SqlComplete == SqlCompleteState.On) parts.Add("SQL Complete is on");
                    else if (r.Ssms.SqlComplete == SqlCompleteState.OffByQuill) parts.Add("SQL Complete turned off by Quill");
                    running = r.Ssms.IsRunning(_running);
                    if (running) parts.Add("open now");
                }
                else if (r.Target is CodeTarget && !CodeTarget.DotnetRuntimeFound())
                {
                    parts.Add("needs the .NET 8 runtime, which was not found");
                }
                r.Status.Text = string.Join("  ·  ", parts);
                r.Status.ForeColor = running ? Warn : Muted;
            }
        }

        private void RefreshRunning()
        {
            if (_busy) return;
            var now = SsmsTarget.RunningIdeFolders();
            var settings = FileLocks.RunningSettings();
            if (now.SetEquals(_running) && settings.Select(x => x.Id).OrderBy(x => x).SequenceEqual(_settingsRunning.Select(x => x.Id).OrderBy(x => x))) return;
            _running = now;
            _settingsRunning = settings;
            UpdateStatuses();
            UpdateButtons();
        }

        private IEnumerable<Row> Checked => _rows.Where(r => r.Check.Checked);

        /// <summary>Quill Settings windows running from the Quill folder of a ticked SSMS (or from somewhere Windows won't say).</summary>
        private List<(int Id, string Path)> BlockingSettings()
        {
            var folders = Checked.Where(r => r.Ssms != null).Select(r => r.Ssms.QuillFolder.TrimEnd('\\') + "\\").ToList();
            if (folders.Count == 0) return new List<(int, string)>();
            return _settingsRunning.Where(x => x.Path == null || folders.Any(f => x.Path.StartsWith(f, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        private void UpdateButtons()
        {
            var open = Checked.Where(r => r.Ssms != null && r.Ssms.IsRunning(_running)).Select(r => "SSMS " + r.Ssms.Major).ToList();
            // Update mode waits for SSMS (and Quill Settings) to close until the update has run, once: an SSMS
            // opened after that is not waited for again, and Quill Settings is not asked to close.
            bool waiting = _updateMode && !_updateStarted;
            if (waiting)
                foreach (var r in Checked.Where(r => r.Ssms != null && r.Ssms.IsRunning(_running))) _seenRunning.Add(r.Ssms.Ide);
            var settingsOpen = open.Count == 0 ? BlockingSettings() : new List<(int Id, string Path)>();
            _warning.LinkArea = new LinkArea(0, 0);
            if (open.Count > 0)
            {
                _warning.Text = waiting
                    ? $"Waiting for {Join(open)} to close. Quill updates as soon as {(open.Count == 1 ? "it has" : "they have")}: "
                      + "SSMS only loads extensions when it starts, and it locks Quill's files while it runs."
                    : $"{Join(open)} {(open.Count == 1 ? "is" : "are")} open. Close {(open.Count == 1 ? "it" : "them")} to continue; "
                      + "SSMS only loads extensions when it starts, and it locks Quill's files while it runs. "
                      + "This clears by itself once SSMS has closed.";
                _warning.Visible = true;
            }
            else if (settingsOpen.Count > 0)
            {
                if (waiting)
                {
                    // Quill's Update was chosen in SSMS: close Quill Settings too, once (it still asks about unsaved changes).
                    var ask = settingsOpen.Select(x => x.Id).Where(id => _askedToClose.Add(id)).ToList();
                    if (ask.Count > 0) FileLocks.AskSettingsToClose(ask);
                    _warning.Text = "Waiting for Quill Settings to close. Quill updates as soon as it has: it uses Quill's files while it runs.";
                }
                else
                {
                    const string close = "Close it";
                    _warning.Text = "Quill Settings is open: it uses Quill's files while it runs, and stays open after SSMS closes. " + close + " to continue.";
                    _warning.LinkArea = new LinkArea(_warning.Text.IndexOf(close, StringComparison.Ordinal), close.Length);
                }
                _warning.Visible = true;
            }
            else _warning.Visible = false;

            bool anyExtra = CheckedExtras.Any();
            bool any = Checked.Any() || anyExtra;
            bool anyRemovable = Checked.Any(r => r.Target.Quill != QuillState.NotInstalled
                || (r.Ssms != null && r.Ssms.SqlComplete == SqlCompleteState.OffByQuill));
            _install.Enabled = !_busy && any && open.Count == 0 && settingsOpen.Count == 0;
            _uninstall.Enabled = !_busy && anyRemovable && open.Count == 0 && settingsOpen.Count == 0;
            _install.Text = any && Checked.All(r => r.Target.Quill != QuillState.NotInstalled) ? "Update" : "Install";
            _close.Enabled = !_busy;
            foreach (var r in _rows)
            {
                r.Check.Enabled = !_busy;
                bool removable = r.Target.Quill != QuillState.NotInstalled || (r.Ssms != null && r.Ssms.SqlComplete == SqlCompleteState.OffByQuill);
                r.Only.Text = _uninstallMode ? "remove just this one"
                    : r.Target.Quill == QuillState.NotInstalled ? "install just this one"
                    : r.Target.Quill == QuillState.ThisBuild ? "reinstall just this one"
                    : "update just this one";
                if (!_uninstallMode && r.Ssms != null && r.Ssms.SqlComplete == SqlCompleteState.On && _offerSqlComplete && _sqlComplete.Checked)
                    r.Only.Text += " (turns off SQL Complete)";
                r.Only.Visible = !_busy && !(r.Ssms != null && r.Ssms.IsRunning(_running)) && (!_uninstallMode || removable);
            }
            _sqlComplete.Enabled = !_busy;
            if (_busy) foreach (var x in _extras) x.Check.Enabled = false;
            UpdateAdvanced();

            // Update mode: go as soon as nothing ticked is open (once; afterwards the buttons work as usual).
            if (_updateMode && !_updateStarted && !_busy && Checked.Any() && open.Count == 0 && settingsOpen.Count == 0)
            {
                _updateStarted = true;
                Text = _quiet ? "Quill Setup - updating " + QuietName : "Quill Setup";
                if (!_quiet && WindowState == FormWindowState.Minimized)
                {
                    // SSMS has closed: come up to show the update and offer to open SSMS again.
                    WindowState = FormWindowState.Normal;
                    TopMost = true;
                    TopMost = false;
                    Activate();
                }
                BeginInvoke(new Action(async () => await RunAsync(install: true)));
            }
        }

        private bool IsOnly(SsmsTarget t) => _onlyIde != null && string.Equals(t.Ide.TrimEnd('\\'), _onlyIde, StringComparison.OrdinalIgnoreCase);

        /// <summary>"SSMS 22": the one being updated unattended.</summary>
        private string QuietName => "SSMS " + (_rows.Select(r => r.Ssms).FirstOrDefault(t => t != null)?.Major.ToString() ?? "");

        /// <summary>After an update: the SSMS that was open while Setup waited, started as the signed-in user (not elevated, as Setup is).</summary>
        private void ReopenSsms()
        {
            var target = _rows.Select(r => r.Ssms).Where(t => t != null && (_quiet || _seenRunning.Contains(t.Ide)) && File.Exists(t.Exe))
                .OrderByDescending(t => t.Major).FirstOrDefault();
            if (target == null) return;
            try
            {
                // Explorer starts it in the user's own, unelevated session.
                Process.Start("explorer.exe", "\"" + target.Exe + "\"")?.Dispose();
                Log("Opened SSMS " + target.Major + " after the update");
            }
            catch (Exception ex)
            {
                Log("Could not open SSMS " + target.Major + ": " + ex.Message);
            }
            Close();
        }

        private IEnumerable<Extra> CheckedExtras =>
            _uninstallMode ? Enumerable.Empty<Extra>() : _extras.Where(x => x.Check.Checked && x.Check.Enabled).Select(x => x.Kind);

        private void SetDetailsVisible(bool visible)
        {
            _details.Visible = visible;
            _toggleDetails.Text = visible ? "Hide details" : "Show details";
        }

        // ---------------------------------------------------------------- actions

        /// <summary>Installs or removes Quill in the ticked targets (or only <paramref name="only"/>, without the extras).</summary>
        private async Task RunAsync(bool install, Row only = null)
        {
            if (_busy) return;
            var rows = only != null ? new List<Row> { only } : Checked.ToList();
            // The checked extras run with "just this one" too (their SSMS parts for that SSMS only): a box that is
            // checked but skipped reads as a broken install.
            var extras = install ? CheckedExtras.ToList() : new List<Extra>();
            if (rows.Count == 0 && extras.Count == 0) return;
            bool switchSqlComplete = _offerSqlComplete && _sqlComplete.Checked;
            var extrasDone = new List<string>();
            var problems = new List<string>();

            _busy = true;
            UpdateButtons();
            _details.Clear();
            _progress.Visible = true;
            _result.Visible = false;
            _toggleDetails.Visible = true;
            UseWaitCursor = true;

            var installer = new Installer(Log);
            var done = new List<string>();
            Exception error = null;
            try
            {
                await Task.Run(() =>
                {
                    Log($"Quill Setup {Payload.Version} ({Payload.BuildTime}): {(install ? "install" : "uninstall")}");
                    foreach (var r in rows)
                    {
                        if (r.Ssms != null)
                        {
                            var t = r.Ssms;
                            bool rebuild = false;
                            if (install)
                            {
                                installer.InstallSsms(t);
                                if (switchSqlComplete && t.SqlComplete == SqlCompleteState.On) rebuild = installer.SetSqlComplete(t, on: false);
                            }
                            else
                            {
                                installer.UninstallSsms(t);
                                if (t.SqlComplete == SqlCompleteState.OffByQuill) rebuild = installer.SetSqlComplete(t, on: true);
                            }
                            if (rebuild) installer.RebuildConfiguration(t);
                            done.Add("SSMS " + t.Major);
                        }
                        else if (r.Target is CodeTarget code)
                        {
                            if (install) installer.InstallCode(code);
                            else if (code.Quill != QuillState.NotInstalled) installer.UninstallCode(code);
                            done.Add(code.Title);
                        }
                    }

                    RunExtras(extras, rows.Select(r => r.Ssms).Where(t => t != null && t.NewShell).ToList(), extrasDone, problems);

                    foreach (var r in _rows) r.Target.Refresh();
                    installer.RemoveInstalledAppsEntry();
                });
            }
            catch (Exception ex)
            {
                error = ex;
                Log("Failed: " + ex);
            }
            finally
            {
                UseWaitCursor = false;
                _progress.Visible = false;
                _busy = false;
            }

            Detect(firstTime: false);
            ShowResult(install, done, error, extrasDone, problems);
            if (_quiet && install)
            {
                if (error == null && problems.Count == 0)
                {
                    // Nothing to ask: SSMS again if that was the plan, and away.
                    Log("Update: done");
                    if (_reopenAfter && DateTime.UtcNow - _startedUtc < ReopenWithin) ReopenSsms();
                    else Close();
                    return;
                }
                // Something needs a look: come up with what happened.
                WindowState = FormWindowState.Normal;
                Text = "Quill Setup";
                TopMost = true;
                TopMost = false;
                Activate();
            }
            if (_updateMode && install && error == null)
            {
                var reopen = _rows.Select(r => r.Ssms).Where(t => t != null && _seenRunning.Contains(t.Ide)).OrderByDescending(t => t.Major).FirstOrDefault();
                if (reopen != null)
                {
                    _reopen.Text = "Open SSMS " + reopen.Major;
                    _reopen.Visible = true;
                    _install.Visible = false;
                    _uninstall.Visible = false;
                    AcceptButton = _reopen;
                    _reopen.Focus();
                }
            }
        }

        /// <summary>The ticked extras, each on its own: one that fails is reported and the others still run.</summary>
        private void RunExtras(List<Extra> extras, List<SsmsTarget> ssms, List<string> done, List<string> problems)
        {
            if (extras.Count == 0) return;
            var personal = new PersonalInstaller(Log);
            void Try(string what, Action action)
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Log($"{what} failed: {ex}");
                    problems.Add($"{what}: {ex.Message}");
                }
            }
            string versions = Join(ssms.Select(t => "SSMS " + t.Major).ToList());
            if (extras.Contains(Extra.VsVim))
            {
                foreach (var t in ssms) Try($"VsVim in SSMS {t.Major}", () => personal.InstallVsVim(t));
                if (ssms.Count > 0) done.Add($"VsVim is installed in {versions}.");
            }
            if (extras.Contains(Extra.Shortcuts))
            {
                foreach (var t in ssms) Try($"Shortcuts for SSMS {t.Major}", () => personal.RequestShortcuts(t));
                if (ssms.Count > 0) done.Add($"Quill sets your shortcuts the next time {versions} starts.");
            }
            bool look = extras.Contains(Extra.Look), options = extras.Contains(Extra.Options);
            if (look || options)
            {
                var notStarted = new List<string>();
                foreach (var t in ssms)
                    Try($"Settings for SSMS {t.Major}", () => { if (!personal.ApplySsmsSettings(t, look, options)) notStarted.Add("SSMS " + t.Major); });
                if (look && Personal.Fonts.Count > 0) Try("Fonts", personal.InstallFonts);
                var applied = ssms.Select(t => "SSMS " + t.Major).Except(notStarted).ToList();
                string what = look && options ? "Your look and options are" : look ? "Your look is" : "Your options are";
                if (applied.Count > 0) done.Add($"{what} set in {Join(applied)}.");
                if (notStarted.Count > 0)
                    done.Add($"{Join(notStarted)} {(notStarted.Count == 1 ? "has" : "have")} not been started on this account yet: start it once, close it, and run Setup again for your look and options.");
            }
            if (extras.Contains(Extra.Vimrc))
            {
                Try("vimrc", personal.WriteVimrc);
                done.Add($"Your {Personal.VimrcName} is in place.");
            }
            if (extras.Contains(Extra.Snippets))
            {
                Try("Snippets", personal.WriteSnippets);
                done.Add("Your snippets are in place.");
            }
            if (extras.Contains(Extra.Profiles))
            {
                Try("Formatting profiles", personal.WriteProfiles);
                string active = Personal.ActiveProfile;
                done.Add(ProfilesTitle(lower: false) + (Personal.ProfileFiles.Count == 1 ? " is" : " are") + " in place" + (active != null ? $"; {active} is the active profile." : "."));
            }
        }

        private void ShowResult(bool install, List<string> done, Exception error, List<string> extrasDone, List<string> problems)
        {
            if (error is FilesInUseException)
            {
                // Nothing was removed: say who has the files and what to do, without the stack trace.
                _result.ForeColor = Warn;
                _result.Text = error.Message + (done.Count > 0 ? $"\r\nFinished before that: {Join(done)}." : "");
            }
            else if (error != null)
            {
                _result.ForeColor = Bad;
                _result.Text = "Something went wrong: " + error.Message
                    + (done.Count > 0 ? $"\r\nFinished before that: {Join(done)}." : "")
                    + "\r\nThe details below are also saved in " + Installer.LogFile + ".";
                SetDetailsVisible(true);
            }
            else if (install)
            {
                _result.ForeColor = problems.Count > 0 ? Warn : Good;
                var lines = new List<string>();
                lines.Add(done.Count > 0 ? $"Done. Quill {Payload.Version} is {(_updateMode ? "updated" : "installed")} in {Join(done)}." : "Done.");
                var ssms = done.Where(d => d.StartsWith("SSMS ", StringComparison.Ordinal)).ToList();
                if (ssms.Count > 0)
                    lines.Add(_updateMode
                        ? $"Open {Join(ssms)} to use it. The first start takes a little longer while SSMS rebuilds its caches."
                        : $"Start {Join(ssms)} and look for Quill in the Tools menu. The first start takes a little longer while SSMS rebuilds its caches.");
                if (done.Any(d => !d.StartsWith("SSMS ", StringComparison.Ordinal)))
                    lines.Add("Reload any open VS Code or Azure Data Studio windows to start Quill there.");
                lines.AddRange(extrasDone);
                if (problems.Count > 0)
                {
                    lines.Add("Some extras did not work: " + string.Join("; ", problems) + " (details below).");
                    SetDetailsVisible(true);
                }
                _result.Text = string.Join("\r\n", lines);
            }
            else
            {
                _result.ForeColor = Good;
                _result.Text = $"Done. Quill is removed from {Join(done)}. Your settings in {Installer.SettingsFolder} were kept.";
            }
            _result.Visible = true;
        }

        private void Log(string line)
        {
            Installer.AppendLog(line);
            if (_details.InvokeRequired)
            {
                _details.BeginInvoke(new Action(() => _details.AppendText(line + Environment.NewLine)));
                return;
            }
            _details.AppendText(line + Environment.NewLine);
        }

        private static string Join(IList<string> items)
        {
            if (items.Count <= 1) return items.FirstOrDefault() ?? "";
            return string.Join(", ", items.Take(items.Count - 1)) + " and " + items[items.Count - 1];
        }

        // ---------------------------------------------------------------- icon

        private static Icon LoadIcon()
        {
            using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("Quill.ico"))
                return s != null ? new Icon(s) : null;
        }

        private static Image LoadLogo()
        {
            using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("QuillLogo.png"))
                return s != null ? new Bitmap(Image.FromStream(s)) : null;
        }
    }
}

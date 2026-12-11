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
        private readonly List<Row> _rows = new List<Row>();
        private readonly Timer _timer = new Timer { Interval = 1000 };
        private readonly ToolTip _tips = new ToolTip();

        private FlowLayoutPanel _list;
        private CheckBox _sqlComplete;
        private Label _sqlCompleteNote;
        private Label _warning;
        private ProgressBar _progress;
        private Label _result;
        private TextBox _details;
        private LinkLabel _toggleDetails;
        private Button _install;
        private Button _uninstall;
        private Button _close;
        private bool _busy;
        private HashSet<string> _running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private sealed class Row
        {
            public Target Target;
            public CheckBox Check;
            public Label Status;
            public SsmsTarget Ssms => Target as SsmsTarget;
        }

        public MainForm(bool uninstallMode)
        {
            _uninstallMode = uninstallMode;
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
            ClientSize = new Size(640, 560);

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
                Text = _uninstallMode ? "Remove Quill" : "Quill",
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
                Text = _uninstallMode ? "Remove Quill from:" : "Install Quill into:",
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
            _warning = new Label { ForeColor = Warn, AutoSize = true, MaximumSize = new Size(590, 0), Margin = new Padding(0, 2, 0, 4), Visible = false };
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

            body.RowCount = 9;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 7; i++) body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(intro, 0, 0);
            body.Controls.Add(_list, 0, 1);
            body.Controls.Add(_sqlComplete, 0, 2);
            body.Controls.Add(_sqlCompleteNote, 0, 3);
            body.Controls.Add(_warning, 0, 4);
            body.Controls.Add(_progress, 0, 5);
            body.Controls.Add(_result, 0, 6);
            body.Controls.Add(_toggleDetails, 0, 7);
            body.Controls.Add(_details, 0, 8);
            return body;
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
            // Right to left: Close at the far right, then Uninstall, then Install.
            buttons.Controls.Add(_close);
            buttons.Controls.Add(_uninstall);
            buttons.Controls.Add(_install);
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
            footer.Controls.Add(buttons);
            footer.Controls.Add(link);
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
                var row = new Row { Target = t };
                row.Check = new CheckBox
                {
                    Text = t.Title,
                    AutoSize = true,
                    Font = new Font("Segoe UI", 9.75F),
                    Margin = new Padding(0, 6, 0, 0),
                    Checked = previous.TryGetValue(t.Location, out bool was) ? was : DefaultChecked(t),
                };
                row.Check.CheckedChanged += (s, e) => UpdateButtons();
                row.Status = new Label
                {
                    AutoSize = true,
                    ForeColor = Muted,
                    Margin = new Padding(18, 0, 0, 2),
                    MaximumSize = new Size(570, 0),
                };
                _tips.SetToolTip(row.Check, t.Location);
                _tips.SetToolTip(row.Status, t.Location);
                _rows.Add(row);
                _list.Controls.Add(row.Check);
                _list.Controls.Add(row.Status);
            }
            _list.ResumeLayout();

            bool anySqlComplete = _rows.Any(r => r.Ssms != null && r.Ssms.SqlComplete != SqlCompleteState.None);
            _sqlComplete.Visible = anySqlComplete && !_uninstallMode;
            _sqlCompleteNote.Visible = _sqlComplete.Visible;
            UpdateStatuses();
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
            if (now.SetEquals(_running)) return;
            _running = now;
            UpdateStatuses();
            UpdateButtons();
        }

        private IEnumerable<Row> Checked => _rows.Where(r => r.Check.Checked);

        private void UpdateButtons()
        {
            var open = Checked.Where(r => r.Ssms != null && r.Ssms.IsRunning(_running)).Select(r => "SSMS " + r.Ssms.Major).ToList();
            if (open.Count > 0)
            {
                _warning.Text = $"{Join(open)} {(open.Count == 1 ? "is" : "are")} open. Close {(open.Count == 1 ? "it" : "them")} to continue; "
                    + "SSMS only loads extensions when it starts, and it locks Quill's files while it runs.";
                _warning.Visible = true;
            }
            else _warning.Visible = false;

            bool any = Checked.Any();
            bool anyRemovable = Checked.Any(r => r.Target.Quill != QuillState.NotInstalled
                || (r.Ssms != null && r.Ssms.SqlComplete == SqlCompleteState.OffByQuill));
            _install.Enabled = !_busy && any && open.Count == 0;
            _uninstall.Enabled = !_busy && anyRemovable && open.Count == 0;
            _install.Text = any && Checked.All(r => r.Target.Quill != QuillState.NotInstalled) ? "Update" : "Install";
            _close.Enabled = !_busy;
            foreach (var r in _rows) r.Check.Enabled = !_busy;
            _sqlComplete.Enabled = !_busy;
        }

        private void SetDetailsVisible(bool visible)
        {
            _details.Visible = visible;
            _toggleDetails.Text = visible ? "Hide details" : "Show details";
        }

        // ---------------------------------------------------------------- actions

        private async Task RunAsync(bool install)
        {
            var rows = Checked.ToList();
            if (rows.Count == 0) return;
            bool switchSqlComplete = _sqlComplete.Visible && _sqlComplete.Checked;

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

                    foreach (var r in _rows) r.Target.Refresh();
                    if (_rows.Any(r => r.Target.Quill != QuillState.NotInstalled)) installer.Register();
                    else installer.Unregister();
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
            ShowResult(install, done, error);
        }

        private void ShowResult(bool install, List<string> done, Exception error)
        {
            if (error != null)
            {
                _result.ForeColor = Bad;
                _result.Text = "Something went wrong: " + error.Message
                    + (done.Count > 0 ? $"\r\nFinished before that: {Join(done)}." : "")
                    + "\r\nThe details below are also saved in " + Installer.LogFile + ".";
                SetDetailsVisible(true);
            }
            else if (install)
            {
                _result.ForeColor = Good;
                var lines = new List<string> { $"Done. Quill is installed in {Join(done)}." };
                var ssms = done.Where(d => d.StartsWith("SSMS ", StringComparison.Ordinal)).ToList();
                if (ssms.Count > 0)
                    lines.Add($"Start {Join(ssms)} and look for the Quill menu under Tools. The first start takes a little longer while SSMS rebuilds its caches.");
                if (done.Any(d => !d.StartsWith("SSMS ", StringComparison.Ordinal)))
                    lines.Add("Reload any open VS Code or Azure Data Studio windows to start Quill there.");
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

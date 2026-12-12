using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace FuzzyMacroLauncher
{
    class MainForm : Form
    {
        readonly Launcher launcher = new Launcher();
        List<Instance> instances = new List<Instance>();
        List<Release> releases;
        // Offered when a newer version than the instance's is out.
        bool checking;
        readonly InstanceList list;
        readonly FlatButton newButton, addButton;
        readonly FlatButton renameButton, removeButton;
        readonly FlatButton play;
        readonly FlatButton updateButton;
        readonly FlatButton openFolder;
        readonly FlatButton copyButton;
        readonly Panel playRow;
        readonly Panel subtitleRow;
        readonly Label title;
        readonly Label subtitle;
        readonly Label state;
        readonly Label detail;
        readonly StateDot dot;
        readonly HoneyBar progress;
        readonly TextBox logBox;
        // The buttons that change the instance, off while its macro runs.
        readonly List<Button> actions = new List<Button>();
        // Copy, save, export and clear the log, which the macro writes even when it can't start.
        readonly List<Button> logButtons = new List<Button>();
        // Everything that belongs to the selected instance, hidden when there is none.
        readonly List<Control> instanceViews = new List<Control>();
        readonly System.Windows.Forms.Timer ticker = new System.Windows.Forms.Timer { Interval = 500 };
        readonly Font nameFont = Theme.Type("Medium", 10.5f);
        readonly Font versionFont = Theme.Type("Regular", 9);
        bool busy, dotShown;
        string busyMessage;
        // A note under the state, like "Stopped with an error", until the next launch.
        string notice;
        // The macro: started, then its window opened, then closing. Only one runs at a time.
        Process running;
        string runningFolder;
        bool opened, closing, probing;
        // The macro's own run state, from a file it writes: 0 stopping, 1 starting, 2 running, 4 reconnecting,
        // 6 paused, 3 ready. -1 until it writes one, which older versions never do.
        int macroState = -1;
        string stateFile;
        // What to do once the running macro has closed.
        Action afterClose;
        string logFolder;
        long logOffset;
        bool logEmpty;

        public MainForm()
        {
            Text = "Fuzzy Macro Launcher";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = Theme.Type("Regular", 10);
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 620);
            MinimumSize = new Size(820, 540);

            list = new InstanceList
            {
                Dock = DockStyle.Fill,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 58,
                IntegralHeight = false,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Surface,
            };
            list.DrawItem += DrawInstance;
            list.SelectedIndexChanged += (s, e) => SelectionChanged();
            newButton = new FlatButton("+  New Instance", ButtonKind.Quiet) { Dock = DockStyle.Bottom, Height = 42 };
            newButton.Click += (s, e) => NewInstance();
            var heading = new Label
            {
                Text = "Instances",
                Dock = DockStyle.Top,
                Height = 44,
                ForeColor = Theme.Dim,
                Font = Theme.Type("Medium", 9),
                TextAlign = ContentAlignment.BottomLeft,
                Padding = new Padding(8, 0, 0, 8),
            };
            var sidebar = new Panel { Dock = DockStyle.Left, Width = 250, BackColor = Theme.Surface, Padding = new Padding(12, 14, 12, 16) };
            addButton = new FlatButton("Add Existing…", ButtonKind.Quiet) { Dock = DockStyle.Bottom, Height = 42 };
            addButton.Click += (s, e) => AddExisting();
            sidebar.Controls.Add(list);
            sidebar.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 14, BackColor = Theme.Surface });
            sidebar.Controls.Add(newButton);
            sidebar.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 8, BackColor = Theme.Surface });
            sidebar.Controls.Add(addButton);
            sidebar.Controls.Add(heading);
            list.BringToFront();
            var divider = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border };

            // Who it is: the name, with the instance's rename and delete beside it.
            title = new Label
            {
                Dock = DockStyle.Fill,
                Font = Theme.Type("SemiBold", 22),
                ForeColor = Theme.Text,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
            };
            renameButton = new FlatButton("Rename…", ButtonKind.Quiet) { Size = new Size(92, 32), Location = new Point(0, 10) };
            renameButton.Click += (s, e) => RenameInstance();
            removeButton = new FlatButton("Delete…", ButtonKind.Danger) { Size = new Size(92, 32), Location = new Point(100, 10) };
            removeButton.Click += (s, e) => DeleteInstance();
            actions.Add(renameButton);
            actions.Add(removeButton);
            var renameHolder = new Panel { Dock = DockStyle.Right, Width = 192 };
            renameHolder.Controls.Add(renameButton);
            renameHolder.Controls.Add(removeButton);
            var titleRow = new Panel { Dock = DockStyle.Top, Height = 52 };
            titleRow.Controls.Add(title);
            titleRow.Controls.Add(renameHolder);

            // Its version, with the update when there is one.
            subtitle = new Label
            {
                AutoSize = false,
                Location = new Point(0, 0),
                Height = 28,
                ForeColor = Theme.Dim,
                Font = Theme.Type("Regular", 10.5f),
                TextAlign = ContentAlignment.TopLeft,
            };
            updateButton = new FlatButton("Update", ButtonKind.Primary) { Height = 28, Visible = false };
            updateButton.Font = Theme.Type("SemiBold", 9.5f);
            updateButton.Click += (s, e) => UpdateInstance();
            subtitleRow = new Panel { Dock = DockStyle.Top, Height = 34 };
            subtitleRow.Controls.Add(subtitle);
            subtitleRow.Controls.Add(updateButton);
            subtitleRow.Resize += (s, e) => LayoutSubtitle();

            // What it's doing: the launch button and the state of the macro. While the launcher works, the
            // state shows that work and its progress instead.
            play = new FlatButton("Launch", ButtonKind.Primary) { Size = new Size(220, 54), Location = new Point(0, 16) };
            play.Click += (s, e) => Play();
            dot = new StateDot();
            state = new Label { AutoSize = false, Font = Theme.Type("Medium", 11.5f), ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            detail = new Label { AutoSize = false, Font = Theme.Type("Regular", 9), ForeColor = Theme.Dim, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            progress = new HoneyBar { Visible = false };
            playRow = new Panel { Dock = DockStyle.Top, Height = 92 };
            playRow.Controls.Add(play);
            playRow.Controls.Add(dot);
            playRow.Controls.Add(state);
            playRow.Controls.Add(detail);
            playRow.Controls.Add(progress);
            playRow.Resize += (s, e) => LayoutState();

            // What to do with it.
            var tools = new TableLayoutPanel { Dock = DockStyle.Top, Height = 52, ColumnCount = 3, RowCount = 1 };
            for (int i = 0; i < 3; i++) tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            actions.Add(AddTool(tools, 0, "Change Version…", ChangeVersion));
            actions.Add(AddTool(tools, 1, "Repair…", Repair));
            openFolder = AddTool(tools, 2, "Open Folder", () => Process.Start("explorer.exe", "\"" + Selected.MacroPath + "\""));

            // Its log, filling the rest.
            var logLabel = new Label { Text = "Log", AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Type("Medium", 9), Location = new Point(0, 15) };
            copyButton = AddLogButton("Copy", ButtonKind.Quiet, 76, CopyLog);
            AddLogButton("Save…", ButtonKind.Quiet, 80, SaveLog);
            AddLogButton("Export Debug…", ButtonKind.Quiet, 140, ExportDebug);
            AddLogButton("Clear", ButtonKind.Danger, 76, ClearLog);
            var logTools = new Panel { Dock = DockStyle.Right, Width = 396 };
            int x = 0;
            foreach (var button in logButtons)
            {
                button.Location = new Point(x, 7);
                x += button.Width + 8;
                logTools.Controls.Add(button);
            }
            var logHeader = new Panel { Dock = DockStyle.Top, Height = 44 };
            logHeader.Controls.Add(logLabel);
            logHeader.Controls.Add(logTools);
            logBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                Font = new Font("Consolas", 9.5f),
                MaxLength = int.MaxValue,
            };
            var logPanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Border, Padding = new Padding(1) };
            logPanel.Controls.Add(logBox);

            instanceViews.AddRange(new Control[] { play, renameHolder, tools, logHeader, logPanel });

            var main = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background, Padding = new Padding(44, 40, 44, 24) };
            main.Controls.Add(logPanel);
            main.Controls.Add(logHeader);
            main.Controls.Add(tools);
            main.Controls.Add(playRow);
            main.Controls.Add(subtitleRow);
            main.Controls.Add(titleRow);
            Controls.Add(main);
            Controls.Add(divider);
            Controls.Add(sidebar);
            main.BringToFront();

            // Follows the log as the macro writes it, and notices when the macro's window opens.
            ticker.Tick += (s, e) =>
            {
                PollLog();
                ProbeWindow();
                ReadMacroState();
            };

            object selected;
            Reload(launcher.Settings().TryGetValue("selected", out selected) ? selected as string : null);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LayoutSubtitle();
            LayoutState();
            FindExisting();
            CheckForUpdates();
            ticker.Start();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(this);
        }

        FlatButton AddTool(TableLayoutPanel grid, int column, string text, Action action)
        {
            var button = new FlatButton(text, ButtonKind.Quiet) { Dock = DockStyle.Fill, Margin = new Padding(0, 6, column < 2 ? 10 : 0, 6) };
            button.Click += (s, e) => action();
            grid.Controls.Add(button, column, 0);
            return button;
        }

        FlatButton AddLogButton(string text, ButtonKind kind, int width, Action action)
        {
            var button = new FlatButton(text, kind) { Size = new Size(width, 30) };
            button.Click += (s, e) => action();
            logButtons.Add(button);
            return button;
        }

        // Runs on the UI thread, and does nothing once the window is gone.
        void Post(Action action)
        {
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        Instance Selected
        {
            get { return list.SelectedIndex >= 0 && list.SelectedIndex < instances.Count ? instances[list.SelectedIndex] : null; }
        }

        // Whether the selected instance is the one running.
        bool SelectedRuns
        {
            get { return running != null && Selected != null && runningFolder == Selected.Folder; }
        }

        Instance InstanceIn(string folder)
        {
            return instances.FirstOrDefault(i => i.Folder == folder);
        }

        // What the running macro is doing, in a word.
        string RunWord()
        {
            if (closing) return "Closing";
            if (!opened) return "Launching";
            switch (macroState)
            {
                case 0: return "Stopping";
                case 1: return "Starting";
                case 2: return "Running";
                case 4: return "Reconnecting";
                case 6: return "Paused";
                default: return "Opened";
            }
        }

        // Green while the macro is at rest or running, honey while it's changing or held.
        bool RunSettled()
        {
            return opened && !closing && macroState != 0 && macroState != 1 && macroState != 4 && macroState != 6;
        }

        void Reload(string folder)
        {
            instances = launcher.Instances();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var instance in instances) list.Items.Add(instance.Name);
            list.EndUpdate();
            int row = instances.FindIndex(i => i.Folder == folder);
            if (row < 0 && instances.Count > 0) row = 0;
            list.SelectedIndex = row;
            RefreshView();
        }

        void RefreshView()
        {
            var instance = Selected;
            bool ready = instance != null;
            bool isRunning = SelectedRuns;
            if (!ready)
            {
                title.Text = "No instances yet";
                subtitle.Text = "Click New Instance to install Fuzzy Macro, or Add Existing to use a copy you already have.";
            }
            else
            {
                title.Text = instance.Name;
                var version = instance.Version;
                subtitle.Text = version != null ? "Version " + version : "Files missing";
            }
            foreach (var view in instanceViews) view.Visible = ready;
            play.Text = isRunning ? "Close" : "Launch";
            play.Stop = isRunning;
            // Launching another instance while one runs asks to close it, so only a closing macro blocks it.
            play.Enabled = ready && !busy && !closing;
            foreach (var button in actions) button.Enabled = ready && !busy && !isRunning;
            openFolder.Enabled = ready && !busy;
            foreach (var button in logButtons) button.Enabled = ready && !busy;
            var update = ready ? UpdateFor(instance) : null;
            updateButton.Visible = update != null;
            if (update != null) updateButton.Text = "Update to " + update.Tag;
            updateButton.Enabled = ready && !busy && !isRunning;
            newButton.Enabled = addButton.Enabled = !busy;
            // An instance for a copy the user already had only forgets it; the files stay.
            removeButton.Text = ready && instance.ExternalPath != null ? "Remove…" : "Delete…";
            list.Enabled = !busy;
            list.Invalidate();
            LayoutSubtitle();
            ShowState();
        }

        // The version, then the update button right after it. The empty-state text is long enough to wrap.
        void LayoutSubtitle()
        {
            if (Selected == null)
            {
                subtitle.Size = new Size(Math.Max(100, subtitleRow.ClientSize.Width), 56);
                subtitleRow.Height = 60;
                return;
            }
            subtitleRow.Height = 34;
            subtitle.Size = new Size(TextRenderer.MeasureText(subtitle.Text, subtitle.Font).Width + 8, 28);
            updateButton.Size = new Size(TextRenderer.MeasureText(updateButton.Text, updateButton.Font).Width + 32, 28);
            updateButton.Location = new Point(subtitle.Right + 14, 0);
        }

        // The newest release that's newer than the instance's version. Betas only count for someone on one, or
        // who has turned them on.
        Release UpdateFor(Instance instance)
        {
            var version = instance.Version;
            if (version == null || releases == null) return null;
            object showBeta;
            // A letter after the numbers marks a beta, like 1.4.1b.
            bool beta = (launcher.Settings().TryGetValue("showBeta", out showBeta) && showBeta is bool && (bool)showBeta) || char.IsLetter(version[version.Length - 1]);
            foreach (var release in releases)
            {
                if (release.Beta && !beta) continue;
                return Versions.Compare(release.Tag, version) > 0 ? release : null;
            }
            return null;
        }

        // Looks for new versions quietly, once the window is up. Offline just means no update shows.
        void CheckForUpdates()
        {
            if (releases != null || checking) return;
            checking = true;
            var thread = new Thread(() =>
            {
                List<Release> found = null;
                try { found = launcher.Releases(); }
                catch (Exception) { }
                Post(() =>
                {
                    checking = false;
                    if (found != null && found.Count > 0) releases = found;
                    RefreshView();
                });
            });
            thread.IsBackground = true;
            thread.Start();
        }

        // The state beside the Launch button: the run state of the macro, or the launcher's own work.
        void ShowState()
        {
            var instance = Selected;
            bool ready = instance != null;
            bool shown = ready || busy;
            state.Visible = shown;
            progress.Visible = busy;
            dotShown = shown && !busy;
            dot.Visible = dotShown;
            if (busy)
            {
                state.Text = busyMessage ?? "";
                detail.Visible = false;
            }
            else
            {
                var text = notice;
                if (SelectedRuns)
                {
                    state.Text = RunWord();
                    dot.Color = RunSettled() ? Theme.Live : Theme.Honey;
                    if (!opened && !closing) text = "Waiting for its window to open.";
                }
                else
                {
                    state.Text = "Not running";
                    dot.Color = Theme.Idle;
                    var other = running != null ? InstanceIn(runningFolder) : null;
                    var otherState = RunWord().ToLowerInvariant();
                    if (otherState == "opened") otherState = "open";
                    if (string.IsNullOrEmpty(text) && other != null) text = "“" + other.Name + "” is " + otherState + ".";
                }
                detail.Text = text ?? "";
                detail.Visible = !string.IsNullOrEmpty(text);
            }
            LayoutState();
        }

        void LayoutState()
        {
            // Without an instance there is no button, so the state takes its place.
            int left = Selected != null ? 240 : 0;
            int width = Math.Max(120, playRow.ClientSize.Width - left);
            int dotSpace = dotShown ? 20 : 0;
            dot.Location = new Point(left, 24);
            state.Location = new Point(left + dotSpace, 16);
            state.Size = new Size(Math.Max(100, width - dotSpace), 26);
            detail.Location = new Point(left, 48);
            detail.Size = new Size(width, 22);
            progress.Location = new Point(left, 54);
            progress.Width = width;
        }

        void SetStatus(string message)
        {
            notice = message;
            ShowState();
        }

        void SelectionChanged()
        {
            var instance = Selected;
            if (instance != null)
            {
                var settings = launcher.Settings();
                settings["selected"] = instance.Folder;
                launcher.SaveSettings(settings);
            }
            RefreshView();
            PollLog();
        }

        void DrawInstance(object sender, DrawItemEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(Theme.Surface)) g.FillRectangle(brush, e.Bounds);
            if (e.Index < 0 || e.Index >= instances.Count) return;
            var instance = instances[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var version = instance.Version ?? "Files missing";
            if (running != null && runningFolder == instance.Folder) version += " · " + RunWord();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            if (selected)
            {
                using (var path = Theme.Rounded(new Rectangle(e.Bounds.X, e.Bounds.Y + 2, e.Bounds.Width - 1, e.Bounds.Height - 5), 8))
                using (var brush = new SolidBrush(Theme.Selected))
                {
                    g.FillPath(brush, path);
                }
            }
            using (var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (var nameBrush = new SolidBrush(selected ? Theme.Honey : Theme.Text))
            using (var versionBrush = new SolidBrush(Theme.Dim))
            {
                int left = e.Bounds.Left + 14, width = e.Bounds.Width - 24;
                g.DrawString(instance.Name, nameFont, nameBrush, new RectangleF(left, e.Bounds.Top + 8, width, 26), format);
                g.DrawString(version, versionFont, versionBrush, new RectangleF(left, e.Bounds.Top + 31, width, 22), format);
            }
        }

        #region Background work

        // Runs work off the UI thread with the window locked, showing its progress.
        void Work(Action<Progress> work, Action<bool> done)
        {
            busy = true;
            busyMessage = "Working…";
            progress.Marquee = true;
            RefreshView();
            Progress report = (fraction, message) => Post(() => ShowProgress(fraction, message));
            var thread = new Thread(() =>
            {
                Exception error = null;
                try { work(report); }
                catch (Exception e) { error = e; }
                Post(() =>
                {
                    busy = false;
                    progress.Marquee = false;
                    SetStatus(null);
                    if (error != null) MessageBox.Show(this, error.Message, "Something went wrong", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    if (done != null) done(error == null);
                    Reload(Selected != null ? Selected.Folder : null);
                });
            });
            thread.IsBackground = true;
            thread.Start();
        }

        void ShowProgress(double fraction, string message)
        {
            progress.Marquee = fraction < 0;
            if (fraction >= 0) progress.Value = (int)(fraction * 100);
            busyMessage = message;
            ShowState();
        }

        #endregion

        #region Versions

        void WithReleases(Action then)
        {
            if (releases != null)
            {
                then();
                return;
            }
            List<Release> found = null;
            Work(report =>
            {
                report(-1, "Checking for versions");
                found = launcher.Releases();
            }, ok =>
            {
                if (!ok) return;
                if (found.Count == 0)
                {
                    MessageBox.Show(this, "No version of Fuzzy Macro can run on this PC yet.", "No versions found");
                    return;
                }
                releases = found;
                then();
            });
        }

        // Shows the version picker. Returns the chosen tag, or null when cancelled. When name isn't
        // null, it also asks for a name and returns it there.
        string PickVersion(string heading, string button, string current, ref string name)
        {
            bool askName = name != null;
            var dialog = new Form
            {
                Text = heading,
                Font = Font,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(12),
            };
            var layout = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            var nameBox = new TextBox { Width = 300, Text = name ?? "", Margin = new Padding(0, 0, 0, 12) };
            if (askName)
            {
                layout.Controls.Add(new Label { Text = "Name", AutoSize = true });
                layout.Controls.Add(nameBox);
            }
            layout.Controls.Add(new Label { Text = "Version", AutoSize = true });
            var versions = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 0, 8) };
            layout.Controls.Add(versions);
            object beta;
            var betaBox = new CheckBox
            {
                Text = "Show beta versions",
                AutoSize = true,
                // With nothing but betas to offer, an empty list would leave Create doing nothing.
                Checked = (launcher.Settings().TryGetValue("showBeta", out beta) && beta is bool && (bool)beta) || releases.All(r => r.Beta),
                Margin = new Padding(0, 0, 0, 12),
            };
            layout.Controls.Add(betaBox);

            Action fill = () =>
            {
                versions.Items.Clear();
                Release choice = null;
                foreach (var release in releases.Where(r => !r.Beta || betaBox.Checked || r.Tag == current))
                {
                    versions.Items.Add(release);
                    if (release.Tag == current || (current == null && choice == null && !release.Beta)) choice = release;
                }
                if (choice != null) versions.SelectedItem = choice;
                else if (versions.Items.Count > 0) versions.SelectedIndex = 0;
            };
            betaBox.CheckedChanged += (s, e) =>
            {
                var settings = launcher.Settings();
                settings["showBeta"] = betaBox.Checked;
                launcher.SaveSettings(settings);
                fill();
            };
            fill();

            var ok = new FlatButton(button, ButtonKind.Primary) { DialogResult = DialogResult.OK, Size = new Size(110, 38) };
            var cancel = new FlatButton("Cancel", ButtonKind.Quiet) { DialogResult = DialogResult.Cancel, Size = new Size(110, 38) };
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Width = 300, Margin = new Padding(0) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            layout.Controls.Add(buttons);
            dialog.Controls.Add(layout);
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            Theme.Dress(dialog);

            using (dialog)
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return null;
                var picked = versions.SelectedItem as Release;
                if (picked == null) return null;
                if (askName) name = nameBox.Text.Trim().Length > 0 ? nameBox.Text.Trim() : "Fuzzy Macro";
                return picked.Tag;
            }
        }

        #endregion

        #region Actions

        void NewInstance()
        {
            WithReleases(() =>
            {
                string name = instances.Count > 0 ? "Fuzzy Macro " + (instances.Count + 1) : "Fuzzy Macro";
                var tag = PickVersion("New Instance", "Create", null, ref name);
                if (tag == null) return;
                Instance instance;
                try { instance = launcher.CreateInstance(name); }
                catch (Exception e)
                {
                    MessageBox.Show(this, e.Message, "Couldn't create the instance", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                Reload(instance.Folder);
                Work(report => launcher.InstallRelease(tag, instance, report), ok =>
                {
                    // Nothing of the user's is in a new instance yet, so a failed one is removed.
                    if (!ok && Directory.Exists(instance.Path)) Directory.Delete(instance.Path, true);
                });
            });
        }

        // Fuzzy Macro folders already on this PC show up on their own, once each.
        void FindExisting()
        {
            var thread = new Thread(() =>
            {
                List<string> found;
                try { found = launcher.FindInstallations(); }
                catch (Exception) { return; }
                if (found.Count == 0) return;
                Post(() =>
                {
                    var added = launcher.AdoptInstallations(found);
                    Reload(Selected != null ? Selected.Folder : added[0].Folder);
                    SetStatus(added.Count == 1 ? "Found a Fuzzy Macro on this PC and added it."
                        : "Found " + added.Count + " copies of Fuzzy Macro on this PC and added them.");
                });
            });
            thread.IsBackground = true;
            thread.Start();
        }

        void AddExisting()
        {
            using (var picker = new FolderBrowserDialog { Description = "Choose the Fuzzy Macro folder you already have." })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try { Reload(launcher.AddInstallation(picker.SelectedPath).Folder); }
                catch (LauncherException e) { MessageBox.Show(this, e.Message, "Couldn't add that folder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        void Play()
        {
            var instance = Selected;
            if (SelectedRuns)
            {
                StopMacro(null);
                return;
            }
            if (running != null)
            {
                CloseRunning("Close and Launch", "Only one Fuzzy Macro can run at a time.", () => Launch(instance));
                return;
            }
            Launch(instance);
        }

        // Asks to close the macro that's running, then runs then once it has.
        void CloseRunning(string button, string reason, Action then)
        {
            var other = InstanceIn(runningFolder);
            if (Dialogs.Choose(this, "Close “" + (other != null ? other.Name : "Fuzzy Macro") + "”?", reason, button, "Cancel") != 0) return;
            if (running == null)
            {
                then();
                return;
            }
            StopMacro(then);
        }

        void Launch(Instance instance)
        {
            string python = null, addon = null;
            Work(report => python = launcher.PythonFor(instance, false, report, out addon), ok =>
            {
                if (ok) Start(instance, python, addon);
            });
        }

        // The macro needs administrator rights to read the screen and send input, so Windows asks once.
        // Its window stays hidden and what it prints goes to the instance's log, which the launcher shows.
        void Start(Instance instance, string python, string addon)
        {
            var src = Path.Combine(instance.MacroPath, "src");
            try
            {
                // An empty log for the macro to add to. The state file is the previous run's.
                File.WriteAllBytes(instance.LogPath, new byte[0]);
                File.Delete(instance.StatePath);
            }
            catch (Exception e)
            {
                MessageBox.Show(this, e.Message, "Fuzzy Macro couldn't start", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // An elevated start can't be given environment variables, so cmd sets them. Python writes UTF-8 so
            // the log reads the same on every PC.
            var environment = "set \"PYTHONUNBUFFERED=1\" && set \"PYTHONIOENCODING=utf-8\" && set \"FUZZY_RUN_STATE_FILE=" + instance.StatePath + "\" && "
                + (addon != null ? "set \"PYTHONPATH=" + addon + "\" && " : "");
            // -s leaves out packages the user installed for their own Python.
            var command = "(" + environment + "cd /d \"" + src + "\" && \"" + python + "\" -s main.py) >> \"" + instance.LogPath + "\" 2>&1";
            var info = new ProcessStartInfo("cmd.exe", "/c \"" + command + "\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = src,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            Process process;
            try
            {
                process = Process.Start(info);
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                SetStatus("Fuzzy Macro needs administrator access. Click Launch and choose Yes.");
                return;
            }
            catch (Exception e)
            {
                MessageBox.Show(this, e.Message, "Fuzzy Macro couldn't start", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (process == null) return;
            running = process;
            runningFolder = instance.Folder;
            stateFile = instance.StatePath;
            opened = closing = false;
            macroState = -1;
            notice = null;
            Reload(instance.Folder);
            var waiter = new Thread(() =>
            {
                process.WaitForExit();
                Post(() => MacroEnded(process));
            });
            waiter.IsBackground = true;
            waiter.Start();
        }

        // The macro runs with administrator rights, so ending it takes an elevated taskkill and Windows asks again.
        // then runs once the macro has closed.
        void StopMacro(Action then)
        {
            if (closing) return;
            try
            {
                Process.Start(new ProcessStartInfo("taskkill.exe", "/PID " + running.Id + " /T /F")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
                closing = true;
                afterClose = then;
                RefreshView();
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                SetStatus("Fuzzy Macro is still running. Click Close and choose Yes to end it.");
            }
            catch (Exception e)
            {
                MessageBox.Show(this, e.Message, "Fuzzy Macro couldn't be closed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void MacroEnded(Process process)
        {
            if (process != running) return;
            bool wasClosing = closing;
            int code = 0;
            try { code = process.ExitCode; }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            running = null;
            runningFolder = null;
            opened = closing = false;
            macroState = -1;
            notice = wasClosing || code == 0 ? null : "Stopped with an error. The log shows what happened.";
            Reload(Selected != null ? Selected.Folder : null);
            var then = afterClose;
            afterClose = null;
            if (then != null) then();
        }

        // The macro has its window open once a browser connects to it. Until then it's still launching.
        void ProbeWindow()
        {
            if (running == null || opened || closing || probing) return;
            var process = running;
            probing = true;
            var thread = new Thread(() =>
            {
                bool open = false;
                try { open = MacroWindow.IsOpen(process.Id); }
                catch (Exception) { }
                Post(() =>
                {
                    probing = false;
                    if (!open || process != running || closing) return;
                    opened = true;
                    RefreshView();
                });
            });
            thread.IsBackground = true;
            thread.Start();
        }

        // Follows the run state the macro writes to its file.
        void ReadMacroState()
        {
            if (running == null || !opened || closing) return;
            int value = -1;
            try
            {
                using (var file = new FileStream(stateFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(file))
                {
                    if (!int.TryParse(reader.ReadToEnd().Trim(), out value)) value = -1;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (value == macroState) return;
            macroState = value;
            RefreshView();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (running != null && e.CloseReason == CloseReason.UserClosing)
            {
                var answer = MessageBox.Show(this, "Fuzzy Macro keeps running after the launcher closes.", "Fuzzy Macro is still running",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                if (answer != DialogResult.OK) e.Cancel = true;
            }
            base.OnFormClosing(e);
        }

        void ChangeVersion()
        {
            var instance = Selected;
            WithReleases(() =>
            {
                string name = null;
                var tag = PickVersion("Change the version of “" + instance.Name + "”", "Install", instance.Version, ref name);
                if (tag == null) return;
                Work(report => launcher.InstallRelease(tag, instance, report), null);
            });
        }

        void UpdateInstance()
        {
            var instance = Selected;
            var release = UpdateFor(instance);
            if (release == null) return;
            var choice = Dialogs.Choose(this, "Update “" + instance.Name + "” to " + release.Tag + "?",
                "It's on " + instance.Version + " now." + (release.Beta ? " This is a beta." : "") + " Your profiles and patterns are kept.", "Update", "Cancel");
            if (choice != 0) return;
            Work(report => launcher.InstallRelease(release.Tag, instance, report), ok =>
            {
                if (ok) SetStatus("Updated to " + release.Tag + ".");
            });
        }

        // Two repairs: the instance's own files, or the Python environment all instances share.
        void Repair()
        {
            var instance = Selected;
            var choice = Dialogs.Choose(this, "Repair “" + instance.Name + "”",
                "Repair Install puts this version's files back, the way an update does. Your profiles and patterns are kept.\n\n"
                + "Repair Environment replaces fuzzy-macro-env in your user folder, the Python environment every copy of Fuzzy Macro uses. "
                + "The old one goes to the Recycle Bin.", "Repair Install", "Repair Environment", "Cancel");
            if (choice == 0)
            {
                RepairInstall(instance);
            }
            else if (choice == 1 && running != null)
            {
                CloseRunning("Close and Repair", "Every copy of Fuzzy Macro uses the Python environment Repair Environment replaces.",
                    () => RepairEnvironment(instance));
            }
            else if (choice == 1)
            {
                RepairEnvironment(instance);
            }
        }

        void RepairInstall(Instance instance)
        {
            Work(report =>
            {
                var version = instance.Version;
                if (version == null) throw new LauncherException("Can't tell which version this instance has. Use Change Version to install one.");
                launcher.InstallRelease(version, instance, report);
            }, ok =>
            {
                if (ok) SetStatus("Install repaired.");
            });
        }

        void RepairEnvironment(Instance instance)
        {
            Work(report =>
            {
                string addon;
                launcher.PythonFor(instance, true, report, out addon);
            }, ok =>
            {
                if (ok) SetStatus("Environment repaired.");
            });
        }

        // The whole log file, not just the end the window shows.
        void CopyLog()
        {
            long next;
            var path = Selected.LogPath;
            var text = File.Exists(path) ? Launcher.ReadLog(path, 0, out next) : "";
            if (text.Length == 0)
            {
                MessageBox.Show(this, "The log is empty. Launch Fuzzy Macro first.", "Nothing to copy", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.ExternalException e)
            {
                MessageBox.Show(this, e.Message, "Couldn't copy the log", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            copyButton.Text = "Copied";
            var timer = new System.Windows.Forms.Timer { Interval = 1500 };
            timer.Tick += (s, e) =>
            {
                timer.Dispose();
                copyButton.Text = "Copy";
            };
            timer.Start();
        }

        // A file name from the instance's name, which can hold characters a file can't.
        static string FileSafe(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return new string(name.Where(c => !invalid.Contains(c)).ToArray());
        }

        void SaveLog()
        {
            var instance = Selected;
            if (!File.Exists(instance.LogPath))
            {
                MessageBox.Show(this, "There's no log yet. Launch Fuzzy Macro first.", "Nothing to save", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dialog = new SaveFileDialog { FileName = FileSafe(instance.Name) + " log.txt", Filter = "Text file (*.txt)|*.txt" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    long next;
                    File.WriteAllText(dialog.FileName, Launcher.ReadLog(instance.LogPath, 0, out next), new UTF8Encoding(false));
                }
                catch (Exception e)
                {
                    MessageBox.Show(this, e.Message, "Couldn't save the log", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        void ClearLog()
        {
            var instance = Selected;
            if (Dialogs.Choose(this, "Clear the log of “" + instance.Name + "”?", "This empties the log. Copy or save it first if you want to keep it.",
                "Clear", "Cancel") != 0) return;
            try
            {
                if (File.Exists(instance.LogPath)) Launcher.ClearLog(instance.LogPath);
            }
            catch (Exception e)
            {
                MessageBox.Show(this, e.Message, "Couldn't clear the log", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            PollLog();
        }

        // A zip for support with the profile, log and system info, which works even when the macro won't start.
        void ExportDebug()
        {
            var instance = Selected;
            using (var dialog = new SaveFileDialog
            {
                FileName = "fuzzy_debug_" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ".zip",
                Filter = "Zip file (*.zip)|*.zip",
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var path = dialog.FileName;
                Work(report =>
                {
                    report(-1, "Exporting debug folder");
                    launcher.ExportDebug(instance, path);
                }, ok =>
                {
                    if (!ok) return;
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                    SetStatus("Saved the debug folder.");
                });
            }
        }

        void RenameInstance()
        {
            var instance = Selected;
            using (var dialog = new Form
            {
                Text = "Rename Instance",
                Font = Font,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(12),
            })
            {
                var layout = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
                var box = new TextBox { Width = 300, Text = instance.Name, Margin = new Padding(0, 0, 0, 12) };
                var ok = new FlatButton("Rename", ButtonKind.Primary) { DialogResult = DialogResult.OK, Size = new Size(110, 38) };
                var cancel = new FlatButton("Cancel", ButtonKind.Quiet) { DialogResult = DialogResult.Cancel, Size = new Size(110, 38) };
                var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Width = 300, Margin = new Padding(0) };
                buttons.Controls.Add(cancel);
                buttons.Controls.Add(ok);
                layout.Controls.Add(box);
                layout.Controls.Add(buttons);
                dialog.Controls.Add(layout);
                dialog.AcceptButton = ok;
                dialog.CancelButton = cancel;
                Theme.Dress(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK || box.Text.Trim().Length == 0) return;
                launcher.Rename(instance, box.Text.Trim());
            }
            Reload(instance.Folder);
        }

        void DeleteInstance()
        {
            var instance = Selected;
            bool external = instance.ExternalPath != null;
            var answer = MessageBox.Show(this, external ? "The launcher stops listing it. Your Fuzzy Macro folder stays where it is."
                : "Its files, profiles and settings move to the Recycle Bin.", (external ? "Remove “" : "Delete “") + instance.Name + "”?",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.OK) return;
            try { launcher.Recycle(instance); }
            catch (Exception e) { MessageBox.Show(this, e.Message, "Couldn't delete the instance", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            Reload(null);
        }

        #endregion

        #region Log

        // Shows what the macro has written to the selected instance's log: the end of it when the log is new or
        // was started over, and then only what's added.
        void PollLog()
        {
            var instance = Selected;
            if (instance == null) return;
            long size = 0;
            try { size = new FileInfo(instance.LogPath).Length; }
            catch (IOException) { }
            bool fresh = instance.Folder != logFolder || size < logOffset;
            if (!fresh && size == logOffset) return;

            var text = "";
            if (size > 0)
            {
                // Only the last 200 KB of a long log; the log is for what just happened.
                text = Launcher.ReadLog(instance.LogPath, fresh ? Math.Max(0, size - 200000) : logOffset, out logOffset);
            }
            else
            {
                logOffset = 0;
            }
            logFolder = instance.Folder;
            var color = Theme.Text;
            if (text.Length == 0 && fresh)
            {
                text = "Nothing logged yet.";
                color = Theme.Dim;
                logEmpty = true;
            }
            else if (logEmpty && text.Length > 0)
            {
                fresh = true;
                logEmpty = false;
            }
            // The text box breaks lines on CR LF.
            text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            logBox.ForeColor = color;
            if (fresh) logBox.Text = text;
            else logBox.AppendText(text);
            // Keep the view light: drop the oldest quarter once the log grows past 400K characters.
            if (logBox.TextLength > 400000) logBox.Text = logBox.Text.Substring(100000);
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }

        #endregion
    }
}

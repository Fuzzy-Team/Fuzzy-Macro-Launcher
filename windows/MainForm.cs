using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace FuzzyMacroLauncher
{
    class MainForm : Form
    {
        Process remoteMonitor;
        // Whether the Python environment still has to be updated for this version of the launcher, and whether it's
        // being replaced now, which keeps the Remote bridge closed.
        bool environmentsPending;
        bool updatingEnvironments, replacingEnvironment;
        // The last macro update asked for from the Remote dashboard: folder, state (updating, updated or failed) and
        // version. null when there's none.
        Dictionary<string, string> remoteUpdate;
        readonly Launcher launcher = new Launcher();
        List<Instance> instances = new List<Instance>();
        List<Release> releases;
        // Offered when a newer version than the instance's is out.
        bool checking;
        readonly InstanceList list;
        readonly FlatButton addButton, profilesButton, settingsButton;
        // New Instance and Add Existing, from the + by the heading.
        readonly ContextMenuStrip addMenu = Theme.Menu();
        // Profiles and how instances share them, over the instance's side of the window while it shows.
        readonly ProfilesPage profilesPage;
        readonly SettingsPage settingsPage;
        readonly FlatButton remoteButton, pairButton;
        readonly FlowLayoutPanel remotePage;
        readonly Label remoteTitle, remoteNote;
        readonly TextBox viewerIDs;
        readonly string[] remoteKeys = { "controls", "stream", "reports", "activity", "shareReports", "fullConfig" };
        readonly List<CheckBox> permissions = new List<CheckBox>();
        readonly FlatButton play;
        readonly FlatButton updateButton, changeButton;
        readonly FlatButton moreButton;
        readonly FlatButton copyButton;
        // Right-click an instance, or the more button, for the rest of what it can do.
        readonly ContextMenuStrip instanceMenu = Theme.Menu();
        readonly ToolStripMenuItem deleteItem = new ToolStripMenuItem();
        // Whether the instance's macro starts at sign-in, so it is checked from Windows each time the menu opens.
        readonly ToolStripMenuItem keepRunningItem = new ToolStripMenuItem();
        readonly ToolTip tips = new ToolTip();
        // Offered when a newer launcher is out. Once its update is in, closing doesn't ask.
        readonly FlatButton launcherButton;
        readonly Panel launcherHolder;
        LauncherRelease launcherUpdate;
        bool updatingLauncher, checkingLauncher;
        // Search and errors-only over the log. logRaw is the log's text before they apply.
        readonly TextBox logSearch;
        readonly CheckBox errorsOnly;
        readonly StringBuilder logRaw = new StringBuilder();
        readonly Panel playRow;
        readonly Panel subtitleRow;
        readonly Label title;
        readonly Label subtitle;
        readonly Label state;
        readonly Label detail;
        readonly StateDot dot;
        readonly HoneyBar progress;
        readonly TextBox logBox;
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
        // When the macro last stopped with an error, for the limit on starting it again. A restart that's waiting
        // goes ahead only while restartToken is unchanged; launching or closing anything changes it.
        readonly List<DateTime> crashes = new List<DateTime>();
        int restartToken;
        // Scheduled runs: the minute last checked, like 23:00, and the instance whose start is due this minute.
        string scheduleMinute, scheduleDue;
        // Whether scheduleDue came due while the environment updated, so it waits past its minute.
        bool scheduleWaits;
        // Why the next run starts and how the running one was asked to close, for the run history. null is you.
        string startReason, stopReason;
        // The running macro's CPU and memory, measured every 2 seconds, and its recent history for Export Debug.
        UsageMeter meter;
        string usageText;
        readonly List<string> usageRows = new List<string>();
        string usageFolder;
        DateTime usageCheckedAt;
        bool measuring;
        // When updates were last looked for. The launcher stays open for schedules, so it looks again now and then.
        DateTime updatesCheckedAt = DateTime.UtcNow;
        // The status in the notification area, which also shows notifications. When the status is off, the icon is
        // only there for a notification, until trayHider hides it.
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip trayMenu = Theme.Menu();
        readonly System.Windows.Forms.Timer trayHider = new System.Windows.Forms.Timer { Interval = 15000 };
        // Takes the links other launchers forward, and the link that opened this one.
        Program.Listener listener;
        readonly string startLink;
        readonly ToolStripMenuItem goBackItem = new ToolStripMenuItem();
        string logFolder;
        long logOffset;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, string lParam);

        public MainForm(string link)
        {
            startLink = link;
            Text = "Fuzzy Macro Launcher";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            tray.Icon = Icon;
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += (s, e) => ShowLauncher();
            trayMenu.ShowCheckMargin = true;
            trayMenu.Opening += (s, e) => FillTrayMenu();
            trayHider.Tick += (s, e) =>
            {
                trayHider.Stop();
                UpdateTray();
            };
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
            addButton = new FlatButton("", ButtonKind.Quiet) { Glyph = "\uE710", Size = new Size(38, 30), Location = new Point(0, 9) };
            addButton.Click += (s, e) => addMenu.Show(addButton, new Point(0, addButton.Height + 2));
            tips.SetToolTip(addButton, "New Instance or Add Existing");
            addMenu.Items.Add("New Instance…", null, (s, e) => NewInstance());
            addMenu.Items.Add("Add Existing…", null, (s, e) => AddExisting());
            addMenu.Items.Add("Restore a Backup…", null, (s, e) => RestoreBackup());
            profilesButton = new FlatButton("Profiles", ButtonKind.Nav) { Glyph = "\uE77B", Dock = DockStyle.Bottom, Height = 36 };
            profilesButton.Click += (s, e) => ShowProfiles();
            settingsButton = new FlatButton("Settings", ButtonKind.Nav) { Glyph = "\uE713", Dock = DockStyle.Bottom, Height = 36 };
            settingsButton.Click += (s, e) => ShowSettings();
            launcherButton = new FlatButton("Update Launcher", ButtonKind.Primary) { Dock = DockStyle.Fill };
            launcherButton.Font = Theme.Type("SemiBold", 9.5f);
            launcherButton.Click += (s, e) => UpdateLauncher();
            launcherHolder = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 0, 0, 10), Visible = false };
            launcherHolder.Controls.Add(launcherButton);
            var heading = new Label
            {
                Text = "Instances",
                ForeColor = Theme.Dim,
                Font = Theme.Type("Medium", 9),
                TextAlign = ContentAlignment.BottomLeft,
                Padding = new Padding(8, 0, 0, 8),
                Dock = DockStyle.Fill,
            };
            // Docked controls stack from the last added, so the bottom of the sidebar goes in from the bottom up.
            var sidebar = new Panel { Dock = DockStyle.Left, Width = 250, BackColor = Theme.Surface, Padding = new Padding(12, 14, 12, 16) };
            sidebar.Controls.Add(list);
            sidebar.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 14 });
            sidebar.Controls.Add(launcherHolder);
            sidebar.Controls.Add(profilesButton);
            sidebar.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 2 });
            remoteButton = new FlatButton("Remote Access", ButtonKind.Nav) { Glyph = "\uE774", Dock = DockStyle.Bottom, Height = 36 };
            remoteButton.Click += (s,e) => ShowRemote();
            sidebar.Controls.Add(remoteButton);
            sidebar.Controls.Add(settingsButton);
            var addHolder = new Panel { Dock = DockStyle.Right, Width = 42 };
            addHolder.Controls.Add(addButton);
            var headingRow = new Panel { Dock = DockStyle.Top, Height = 44 };
            headingRow.Controls.Add(heading);
            headingRow.Controls.Add(addHolder);
            sidebar.Controls.Add(headingRow);
            list.BringToFront();
            var divider = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border };

            // Who it is: the name, with More beside it for the rest of what it can do. A right-click on the instance
            // opens the same menu.
            title = new Label
            {
                Dock = DockStyle.Fill,
                Font = Theme.Type("SemiBold", 22),
                ForeColor = Theme.Text,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
            };
            var toolHolder = new Panel { Dock = DockStyle.Right, Width = 38 };
            moreButton = AddIcon(toolHolder, 0, "\uE712", "More", null);
            moreButton.Click += (s, e) => instanceMenu.Show(moreButton, new Point(moreButton.Width - instanceMenu.PreferredSize.Width, moreButton.Height + 2));
            var titleRow = new Panel { Dock = DockStyle.Top, Height = 52 };
            titleRow.Controls.Add(title);
            titleRow.Controls.Add(toolHolder);

            AddMenuItem("Open Folder", () => Process.Start("explorer.exe", "\"" + Selected.MacroPath + "\""), false);
            AddMenuItem("Health Check…", HealthCheck, false);
            AddMenuItem("Run History…", RunHistory, false);
            AddMenuItem("Schedule…", ScheduleInstance, false);
            instanceMenu.ShowCheckMargin = true;
            keepRunningItem.Text = "Keep Running";
            keepRunningItem.Click += (s, e) => KeepRunning();
            instanceMenu.Items.Add(keepRunningItem);

            AddMenuItem("Copy Start Link", CopyStartLink, false);
            instanceMenu.Items.Add(new ToolStripSeparator());
            AddMenuItem("Change Version…", () => ChangeVersion(false), true);
            AddMenuItem("Update from a Commit…", () => ChangeVersion(true), true);
            goBackItem.Click += (s, e) => GoBack();
            goBackItem.Tag = true;
            instanceMenu.Items.Add(goBackItem);
            AddMenuItem("Repair…", Repair, true);
            AddMenuItem("Duplicate", DuplicateInstance, true);
            AddMenuItem("Back Up…", BackUp, false);
            instanceMenu.Items.Add(new ToolStripSeparator());
            AddMenuItem("Rename…", RenameInstance, true);
            deleteItem.Click += (s, e) => DeleteInstance();
            deleteItem.Tag = true;
            instanceMenu.Items.Add(deleteItem);
            instanceMenu.Opening += (s, e) =>
            {
                bool ready = Selected != null && !busy;
                if (!ready) { e.Cancel = true; return; }
                // An instance for a copy the user already had only forgets it; the files stay.
                deleteItem.Text = Selected.ExternalPath != null ? "Remove…" : "Delete…";
                bool? scheduled = launcher.KeepsRunning(Selected);
                keepRunningItem.Checked = scheduled == true;
                keepRunningItem.Text = scheduled.HasValue ? "Keep Running" : "Keep Running (unavailable)";
                var previous = launcher.PreviousVersionOf(Selected);
                goBackItem.Visible = previous != null;
                if (previous != null) goBackItem.Text = "Go Back to " + previous + "…";
                foreach (ToolStripItem item in instanceMenu.Items)
                    if (item is ToolStripMenuItem) item.Enabled = !(item.Tag is bool) || !SelectedRuns;
                keepRunningItem.Enabled = scheduled.HasValue;
            };
            // A click on an instance shows it, even the one already selected.
            list.MouseDown += (s, e) =>
            {
                if (!list.Enabled) return;
                int row = list.IndexFromPoint(e.Location);
                if (row < 0) return;
                if (e.Button == MouseButtons.Left) ShowInstances();
                if (e.Button != MouseButtons.Right) return;
                list.SelectedIndex = row;
                instanceMenu.Show(list, e.Location);
            };

            // Its version, with the update when there is one, and Change Version.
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
            changeButton = new FlatButton("Change Version", ButtonKind.Quiet) { Height = 28 };
            changeButton.Font = Theme.Type("Medium", 9.5f);
            changeButton.Click += (s, e) => ChangeVersion(false);
            subtitleRow = new Panel { Dock = DockStyle.Top, Height = 34 };
            subtitleRow.Controls.Add(subtitle);
            subtitleRow.Controls.Add(updateButton);
            subtitleRow.Controls.Add(changeButton);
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

            // Its log, filling the rest. Above it: the search and errors-only, then copy, save, export and clear.
            var logLabel = new Label { Text = "Log", AutoSize = true, ForeColor = Theme.Dim, Font = Theme.Type("Medium", 9), Anchor = AnchorStyles.Left };
            var logTools = new Panel { Width = 4 * 38 + 3 * 6, Height = 30, Margin = new Padding(0), Anchor = AnchorStyles.Right };
            copyButton = AddLogIcon(logTools, 0, "\uE8C8", "Copy Log", ButtonKind.Quiet, CopyLog);
            AddLogIcon(logTools, 1, "\uE74E", "Save Log…", ButtonKind.Quiet, SaveLog);
            AddLogIcon(logTools, 2, "\uEBE8", "Export Debug…", ButtonKind.Quiet, ExportDebug);
            AddLogIcon(logTools, 3, "\uE74D", "Clear Log", ButtonKind.Danger, ClearLog);
            logSearch = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(16, 0, 12, 0) };
            logSearch.HandleCreated += (s, e) => SendMessage(logSearch.Handle, 0x1501, (IntPtr)1, "Search the log");
            logSearch.TextChanged += (s, e) => ShowLog();
            errorsOnly = new CheckBox { Text = "Errors only", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 16, 0) };
            errorsOnly.CheckedChanged += (s, e) => ShowLog();
            var logHeader = new TableLayoutPanel { Dock = DockStyle.Top, Height = 44, ColumnCount = 4, RowCount = 1 };
            logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            logHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            logHeader.Controls.Add(logLabel, 0, 0);
            logHeader.Controls.Add(logSearch, 1, 0);
            logHeader.Controls.Add(errorsOnly, 2, 0);
            logHeader.Controls.Add(logTools, 3, 0);
            Theme.Dress(logHeader);
            logLabel.ForeColor = Theme.Dim;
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

            instanceViews.AddRange(new Control[] { play, toolHolder, changeButton, logHeader, logPanel });

            var main = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background, Padding = new Padding(44, 40, 44, 24) };
            main.Controls.Add(logPanel);
            main.Controls.Add(logHeader);
            main.Controls.Add(playRow);
            main.Controls.Add(subtitleRow);
            main.Controls.Add(titleRow);
            profilesPage = new ProfilesPage(launcher);
            profilesPage.ExportFrom = ExportProfiles;
            profilesPage.ImportInto = ImportProfiles;
            profilesPage.DeleteProfile = DeleteProfileFrom;
            profilesPage.RunningFolder = () => runningFolder;
            settingsPage = new SettingsPage(launcher);
            settingsPage.CheckForUpdates = CheckUpdates;
            settingsPage.TrayOn = () => TrayOn;
            settingsPage.ToggleTray = ToggleTray;
            Controls.Add(main);
            Controls.Add(profilesPage);
            Controls.Add(settingsPage);
            remotePage = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoScroll = true,
                WrapContents = false, Padding = new Padding(34,36,24,20), BackColor = Theme.Background, ForeColor = Theme.Text, Visible = false };
            remoteTitle = new Label { AutoSize = true, Font = Theme.Type("SemiBold", 18) };
            remotePage.Controls.Add(remoteTitle);
                        viewerIDs = new TextBox { Width = 450 };
            foreach (string caption in new[] { "Allow remote controls", "Show live stream to owner", "Share interactive reports",
                "Show recent Macro logs to owner", "Let viewers read shared reports", "Allow full Macro settings from the dashboard" })
            {
                if (permissions.Count == 4)
                {
                    remotePage.Controls.Add(new Label { Text = "Read-only viewers · up to five Discord IDs, separated by commas", AutoSize = true });
                    remotePage.Controls.Add(viewerIDs);
                }
                var box = new CheckBox { Text = caption, AutoSize = true, Margin = new Padding(4,8,4,8) };
                remotePage.Controls.Add(box);
                permissions.Add(box);
            }
            var actions = new FlowLayoutPanel { Width = 455, Height = 48 };
            var saveAccess = new FlatButton("Save access", ButtonKind.Primary) { Size = new Size(140,36) };
            saveAccess.Click += (s,e) => SaveRemote();
            pairButton = new FlatButton("Pair Remote", ButtonKind.Quiet) { Size = new Size(140,36) };
            pairButton.Click += (s,e) => PairRemote();
            var dashboard = new FlatButton("Dashboard", ButtonKind.Quiet) { Size = new Size(140,36) };
            dashboard.Click += (s,e) => OpenDashboard();
            actions.Controls.AddRange(new Control[] { saveAccess, pairButton, dashboard });
            remotePage.Controls.Add(actions);
            remoteNote = new Label { AutoSize = true, MaximumSize = new Size(455,0) };
            remotePage.Controls.Add(remoteNote);
            Controls.Add(remotePage);
            Controls.Add(divider);
            Controls.Add(sidebar);
            main.BringToFront();

            // Follows the log as the macro writes it, and notices when the macro's window opens.
            ticker.Tick += (s, e) =>
            {
                PollLog();
                ProbeWindow();
                ReadMacroState();
                MeasureUsage();
                if (running != null && recoveredBirth != 0 && UsageMeter.Birth(running.Id) != recoveredBirth) MacroEnded(running);
                RunSchedules();
                UpdateEnvironments();
                ShareUpdates();
                if ((DateTime.UtcNow - updatesCheckedAt).TotalHours > 6)
                {
                    updatesCheckedAt = DateTime.UtcNow;
                    CheckForUpdates();
                    CheckLauncher();
                    environmentsPending = launcher.EnvironmentsPending;
                }
            };

            object selected;
            Reload(launcher.Settings().TryGetValue("selected", out selected) ? selected as string : null);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LayoutSubtitle();
            LayoutState();
            // These name where the exe is, which changes if it moves.
            Launcher.RegisterLinks();
            if (launcher.OpensAtLogin) launcher.OpensAtLogin = true;
            listener = new Program.Listener(message => Post(() => Forwarded(message)));
            // A launch from a link or at sign-in has something else to do, so it doesn't ask.
            FindExisting(startLink == null && !Environment.GetCommandLineArgs().Contains("--login"));
            CheckForUpdates();
            CheckLauncher();
            updatesCheckedAt = DateTime.UtcNow;
            launcher.ReleaseEnvironment = () => Invoke((Action)StopRemoteMonitor);
            environmentsPending = launcher.EnvironmentsPending;
            ticker.Start();
            if (startLink != null) OpenLink(startLink);
            else if (Environment.GetCommandLineArgs().Contains("--login") && launcher.BoolSetting("stayOpen", false))
            {
                Hide();
                UpdateTray();
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (listener != null) listener.Dispose();
            // The icon would stay in the notification area until the mouse passes over it.
            trayHider.Dispose();
            tray.Visible = false;
            tray.Dispose();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(this);
        }

        // An icon button in a row of them, with a tooltip. A null action leaves the click to the caller.
        FlatButton AddIcon(Control row, int column, string glyph, string tip, Action action, ButtonKind kind = ButtonKind.Quiet, int top = 11)
        {
            var button = new FlatButton("", kind) { Glyph = glyph, Size = new Size(38, 30), Location = new Point(column * 44, top) };
            if (action != null) button.Click += (s, e) => action();
            tips.SetToolTip(button, tip);
            row.Controls.Add(button);
            return button;
        }

        FlatButton AddLogIcon(Control row, int column, string glyph, string tip, ButtonKind kind, Action action)
        {
            var button = AddIcon(row, column, glyph, tip, action, kind, 0);
            logButtons.Add(button);
            return button;
        }

        void AddMenuItem(string text, Action action, bool changes)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += (s, e) => action();
            if (changes) item.Tag = true;
            instanceMenu.Items.Add(item);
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

        const string RunKey = @"HKEY_CURRENT_USER\Software\Fuzzy Macro Launcher";
        long recoveredBirth;
        bool checkedRun;

        void RecoverRun()
        {
            if (checkedRun || instances.Count == 0) return;
            checkedRun = true;
            try
            {
                var saved = (Microsoft.Win32.Registry.GetValue(RunKey, "Process", "") as string ?? "").Split(new[] { '|' }, 3);
                int id; long birth;
                if (saved.Length != 3 || !int.TryParse(saved[0], out id) || !long.TryParse(saved[1], out birth)
                    || birth <= 0 || UsageMeter.Birth(id) != birth) return;
                var instance = InstanceIn(saved[2]);
                if (instance == null) return;
                var process = Process.GetProcessById(id);
                if (process.SessionId != Process.GetCurrentProcess().SessionId || !string.Equals(process.ProcessName, "cmd", StringComparison.OrdinalIgnoreCase)) return;
                running = process;
                recoveredBirth = birth;
                runningFolder = instance.Folder;
                stateFile = instance.StatePath;
                opened = true;
                macroState = -1;
                meter = new UsageMeter();
            }
            catch (Exception) { SetStatus("Could not reconnect to Macro. Check the running instance before launching."); }
        }

        void Reload(string folder)
        {
            instances = launcher.Instances();
            RecoverRun();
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
                subtitle.Text = "Install Fuzzy Macro, or add a copy you already have from the + menu.";
            }
            else
            {
                title.Text = instance.Name;
                var version = instance.Version;
                var commit = instance.Commit;
                subtitle.Text = version == null ? "Files missing"
                    : commit != null ? "Version " + version + ", commit " + commit.Substring(0, 7)
                    : "Version " + version;
            }
            foreach (var view in instanceViews) view.Visible = ready;
            // With no instances, the Launch button makes one.
            play.Visible = true;
            play.Text = !ready ? "New Instance" : isRunning ? "Close" : "Launch";
            play.Stop = isRunning;
            // Launching another instance while one runs asks to close it, so only a closing macro blocks it.
            play.Enabled = !busy && (!ready || !closing);
            changeButton.Enabled = ready && !busy && !isRunning;
            moreButton.Enabled = ready && !busy;
            launcherHolder.Visible = launcherUpdate != null;
            if (launcherUpdate != null) launcherButton.Text = "Update Launcher to " + launcherUpdate.Version;
            launcherButton.Enabled = !busy;
            foreach (var button in logButtons) button.Enabled = ready && !busy;
            var update = ready ? UpdateFor(instance) : null;
            updateButton.Visible = update != null;
            if (update != null) updateButton.Text = "Update to " + update.Tag;
            updateButton.Enabled = ready && !busy && !isRunning;
            addButton.Enabled = !busy;
            profilesButton.Selected = profilesPage.Visible;
            remoteButton.Selected = remotePage.Visible;
            remoteButton.Enabled = instance != null && !busy;
            pairButton.Enabled = instances.Count > 0 && !busy;
            settingsButton.Selected = settingsPage.Visible;
            profilesPage.Busy = settingsPage.Busy = busy;
            list.Enabled = !busy;
            list.Invalidate();
            LayoutSubtitle();
            ShowState();
            UpdateTray();
        }

        // The version, then the update button and Change Version right after it. The empty-state text is long enough
        // to wrap.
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
            changeButton.Size = new Size(TextRenderer.MeasureText(changeButton.Text, changeButton.Font).Width + 32, 28);
            changeButton.Location = new Point(updateButton.Visible ? updateButton.Right + 10 : subtitle.Right + 14, 0);
        }

        // Whether betas count for the instance: it takes them, or it's on one. A letter after the numbers marks a
        // beta, like 1.4.1b.
        static bool TakesBetas(Instance instance)
        {
            var version = instance.Version;
            return instance.Beta || (!string.IsNullOrEmpty(version) && char.IsLetter(version[version.Length - 1]));
        }

        // The newest of the releases that's newer than the instance's version.
        static Release NewerRelease(List<Release> list, Instance instance)
        {
            var version = instance.Version;
            if (version == null || list == null) return null;
            bool beta = TakesBetas(instance);
            foreach (var release in list)
            {
                if (release.Beta && !beta) continue;
                return Versions.Compare(release.Tag, version) > 0 ? release : null;
            }
            return null;
        }

        Release UpdateFor(Instance instance)
        {
            return NewerRelease(releases, instance);
        }

        // Looks for new versions quietly, once the window is up. Offline just means no update shows.
        void CheckForUpdates()
        {
            if (checking) return;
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
                    NotifyUpdates();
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
                    else if (string.IsNullOrEmpty(text) && usageText != null && !closing) text = usageText;
                }
                else
                {
                    state.Text = "Not running";
                    dot.Color = Theme.Idle;
                    var other = running != null ? InstanceIn(runningFolder) : null;
                    var otherState = RunWord().ToLowerInvariant();
                    if (otherState == "opened") otherState = "open";
                    if (string.IsNullOrEmpty(text) && other != null) text = "“" + other.Name + "” is " + otherState + ".";
                    if (string.IsNullOrEmpty(text) && ready && instance.ScheduleStart != null)
                    {
                        text = "Runs every day from " + Clock(instance.ScheduleStart) + " to " + Clock(instance.ScheduleStop)
                            + (instance.ScheduleUpdate ? ", and updates first" : "") + ".";
                    }
                }
                detail.Text = text ?? "";
                detail.Visible = !string.IsNullOrEmpty(text);
            }
            LayoutState();
        }

        void LayoutState()
        {
            int left = 240;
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
            if (profilesPage.Visible && message != null) profilesPage.Note = message;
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
            if (remotePage.Visible && instance != null) ShowRemote();
            RefreshView();
            PollLog();
        }

        void DrawInstance(object sender, DrawItemEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(Theme.Surface)) g.FillRectangle(brush, e.Bounds);
            if (e.Index < 0 || e.Index >= instances.Count) return;
            var instance = instances[e.Index];
            // While Profiles or Settings shows, its button in the sidebar has the tint instead.
            bool selected = (e.State & DrawItemState.Selected) != 0 && !remotePage.Visible && !profilesPage.Visible && !settingsPage.Visible;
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
                    replacingEnvironment = false;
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

        // The version picker's last item, for installing a commit instead of a release.
        const string CommitChoice = "From a commit…";

        // Shows the version picker for the instance, or for a new one when instance is null. Returns the chosen tag,
        // or a commit's id with commit set, or null when cancelled. beta is whether Include betas was on. When name
        // isn't null, it also asks for a name and returns it there.
        string PickVersion(string heading, string button, Instance instance, ref string name, bool onCommit, out bool commit, out bool beta)
        {
            commit = beta = false;
            bool askName = name != null;
            string current = instance != null ? instance.Version : null;
            string currentCommit = instance != null ? instance.Commit : null;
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
            var nameBox = new TextBox { Width = 340, Text = name ?? "", Margin = new Padding(0, 0, 0, 12) };
            if (askName)
            {
                layout.Controls.Add(new Label { Text = "Name", AutoSize = true });
                layout.Controls.Add(nameBox);
            }
            layout.Controls.Add(new Label { Text = "Version", AutoSize = true });
            var versions = new ComboBox { Width = 340, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 0, 8) };
            layout.Controls.Add(versions);
            var betas = new CheckBox { Text = "Include betas", AutoSize = true, Checked = instance != null && TakesBetas(instance), Margin = new Padding(0, 0, 0, 12) };
            layout.Controls.Add(betas);
            // The releases, without betas unless Include betas is on, and the instance's own version. With only betas
            // out, those show anyway. The last item installs a commit. What was chosen stays chosen while it's listed.
            Action fillVersions = () =>
            {
                var chosen = versions.SelectedItem is Release ? ((Release)versions.SelectedItem).Tag
                    : versions.SelectedItem != null || currentCommit != null || onCommit ? CommitChoice : current;
                bool all = betas.Checked || releases.All(r => r.Beta);
                versions.Items.Clear();
                foreach (var release in releases.Where(r => !r.Beta || all || r.Tag == current)) versions.Items.Add(release);
                versions.Items.Add(CommitChoice);
                object found = chosen == CommitChoice ? (object)CommitChoice : versions.Items.OfType<Release>().FirstOrDefault(r => r.Tag == chosen);
                versions.SelectedItem = found ?? versions.Items[0];
            };
            fillVersions();

            var note = new Label
            {
                Text = "Commits aren't releases, so they can be unfinished. Your profiles and patterns are kept.",
                MaximumSize = new Size(340, 0),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 8),
            };
            // Picking a commit from the lists fills in its hash, which can also be typed.
            var branchBox = new ComboBox { Width = 340, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 0, 8) };
            var commitBox = new ComboBox { Width = 340, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 0, 8) };
            var hash = new TextBox { Width = 340, Text = currentCommit ?? "", Margin = new Padding(0, 0, 0, 12) };
            hash.HandleCreated += (s, e) => SendMessage(hash.Handle, 0x1501, (IntPtr)1, "Commit hash, or pick one above");
            layout.Controls.Add(note);
            layout.Controls.Add(branchBox);
            layout.Controls.Add(commitBox);
            layout.Controls.Add(hash);

            var ok = new FlatButton(button, ButtonKind.Primary) { DialogResult = DialogResult.OK, Size = new Size(110, 38) };
            Action validate = () =>
            {
                ok.Enabled = Equals(versions.SelectedItem, CommitChoice)
                    ? Regex.IsMatch(hash.Text.Trim(), "^[0-9a-fA-F]{7,40}$")
                    : versions.SelectedItem is Release;
            };
            // Lists a branch's commits, or the first branch's when branch is null, which also lists the branches. It
            // loads in the background while the dialog stays open, and a newer load wins over a slower one.
            int load = 0;
            bool fillingBranches = false;
            Action<string> loadCommits = branch =>
            {
                int mine = ++load;
                commitBox.Items.Clear();
                commitBox.Items.Add("Loading commits…");
                commitBox.SelectedIndex = 0;
                commitBox.Enabled = false;
                validate();
                var thread = new Thread(() =>
                {
                    List<string> branches = null;
                    List<Commit> commits = null;
                    try
                    {
                        if (branch == null) branches = launcher.Branches();
                        var chosen = branch ?? branches.FirstOrDefault();
                        if (chosen != null) commits = launcher.Commits(chosen);
                    }
                    catch (Exception) { }
                    try
                    {
                        dialog.BeginInvoke((Action)(() =>
                        {
                            if (mine != load) return;
                            if (branches != null && branches.Count > 0)
                            {
                                fillingBranches = true;
                                branchBox.Items.AddRange(branches.ToArray());
                                branchBox.SelectedIndex = 0;
                                fillingBranches = false;
                            }
                            commitBox.Items.Clear();
                            if (commits != null && commits.Count > 0) commitBox.Items.Add("Choose a commit");
                            foreach (var found in commits ?? new List<Commit>())
                            {
                                commitBox.Items.Add(found);
                                if (currentCommit != null && found.Sha.StartsWith(currentCommit)) commitBox.SelectedItem = found;
                            }
                            if (commitBox.Items.Count == 0) commitBox.Items.Add(commits != null ? "No commits" : "Couldn't load the commits");
                            if (commitBox.SelectedIndex < 0) commitBox.SelectedIndex = 0;
                            commitBox.Enabled = commits != null && commits.Count > 0;
                            validate();
                        }));
                    }
                    // The dialog closed before the commits came in.
                    catch (InvalidOperationException) { }
                });
                thread.IsBackground = true;
                thread.Start();
            };
            // The commit rows show in place of Include betas while From a commit is chosen. Commits load once the
            // dialog is up, since their answer comes back through its window.
            Action arrange = () =>
            {
                bool isCommit = Equals(versions.SelectedItem, CommitChoice);
                betas.Visible = !isCommit;
                note.Visible = hash.Visible = branchBox.Visible = commitBox.Visible = isCommit;
                if (isCommit && commitBox.Items.Count == 0 && dialog.IsHandleCreated) loadCommits(null);
                validate();
            };
            versions.SelectedIndexChanged += (s, e) => arrange();
            betas.CheckedChanged += (s, e) => fillVersions();
            dialog.Shown += (s, e) => arrange();
            hash.TextChanged += (s, e) => validate();
            commitBox.SelectedIndexChanged += (s, e) =>
            {
                var picked = commitBox.SelectedItem as Commit;
                if (picked != null) hash.Text = picked.Sha;
            };
            branchBox.SelectedIndexChanged += (s, e) =>
            {
                if (!fillingBranches) loadCommits((string)branchBox.SelectedItem);
            };

            var cancel = new FlatButton("Cancel", ButtonKind.Quiet) { DialogResult = DialogResult.Cancel, Size = new Size(110, 38) };
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Width = 340, Margin = new Padding(0) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            layout.Controls.Add(buttons);
            dialog.Controls.Add(layout);
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            Theme.Dress(dialog);
            note.ForeColor = Theme.Dim;
            arrange();

            using (dialog)
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return null;
                if (askName) name = nameBox.Text.Trim().Length > 0 ? nameBox.Text.Trim() : "Fuzzy Macro";
                beta = betas.Checked;
                if (Equals(versions.SelectedItem, CommitChoice))
                {
                    commit = true;
                    return hash.Text.Trim().ToLowerInvariant();
                }
                var release = versions.SelectedItem as Release;
                return release != null ? release.Tag : null;
            }
        }

        // Puts what the picker chose into the instance.
        void Install(string choice, bool commit, Instance instance, Action<bool> done)
        {
            Work(report =>
            {
                if (commit) launcher.InstallCommit(choice, instance, report);
                else launcher.InstallRelease(choice, instance, report);
            }, ok =>
            {
                if (ok && commit) SetStatus("Installed commit " + choice.Substring(0, 7) + ".");
                if (done != null) done(ok);
            });
        }

        #endregion

        #region Actions

        void NewInstance()
        {
            WithReleases(() =>
            {
                string name = instances.Count > 0 ? "Fuzzy Macro " + (instances.Count + 1) : "Fuzzy Macro";
                bool commit, beta;
                var choice = PickVersion("New Instance", "Create", null, ref name, false, out commit, out beta);
                if (choice == null) return;
                Instance instance;
                try
                {
                    instance = launcher.CreateInstance(name);
                    if (beta) launcher.SetBeta(instance, true);
                }
                catch (Exception e)
                {
                    MessageBox.Show(this, e.Message, "Couldn't create the instance", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                ShowInstances();
                Reload(instance.Folder);
                Install(choice, commit, instance, ok =>
                {
                    // Nothing of the user's is in a new instance yet, so a failed one is removed.
                    if (!ok && Directory.Exists(instance.Path)) Directory.Delete(instance.Path, true);
                });
            });
        }

        // Fuzzy Macro folders already on this PC show up on their own, once each.
        void FindExisting(bool offer)
        {
            var thread = new Thread(() =>
            {
                List<string> found;
                try { found = launcher.FindInstallations(); }
                catch (Exception) { return; }
                Post(() =>
                {
                    if (found.Count == 0)
                    {
                        if (offer) OfferInstall();
                        return;
                    }
                    FinishSetup();
                    var added = launcher.AdoptInstallations(found);
                    Reload(Selected != null ? Selected.Folder : added[0].Folder);
                    SetStatus(added.Count == 1 ? "Found a Fuzzy Macro on this PC and added it."
                        : "Found " + added.Count + " copies of Fuzzy Macro on this PC and added them.");
                });
            });
            thread.IsBackground = true;
            thread.Start();
        }

        // Asks once, on the first run, when there's no Fuzzy Macro on this PC to add.
        void OfferInstall()
        {
            // Not over another dialog, or while something else is going on. The next start asks instead.
            if (busy || !CanFocus || launcher.BoolSetting("setupDone", false)) return;
            FinishSetup();
            if (launcher.Instances().Count > 0) return;
            if (Dialogs.Choose(this, "Install Fuzzy Macro?", "The launcher didn't find Fuzzy Macro on this PC. It can install it, or you can choose Not Now and use Add Existing for a copy you already have.",
                "Install", "Not Now") == 0) NewInstance();
        }

        void FinishSetup()
        {
            if (!launcher.BoolSetting("setupDone", false)) launcher.SetBoolSetting("setupDone", true);
        }

        void AddExisting()
        {
            using (var picker = new FolderBrowserDialog { Description = "Choose the Fuzzy Macro folder you already have." })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var instance = launcher.AddInstallation(picker.SelectedPath);
                    ShowInstances();
                    Reload(instance.Folder);
                }
                catch (LauncherException e) { MessageBox.Show(this, e.Message, "Couldn't add that folder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        void Play()
        {
            var instance = Selected;
            if (instance == null)
            {
                NewInstance();
                return;
            }
            if (SelectedRuns)
            {
                StopMacro(null);
                return;
            }
            if (running != null)
            {
                startReason = null;
                CloseRunning("Close and Launch", "Only one Fuzzy Macro can run at a time.", () => Launch(instance, false, false));
                return;
            }
            startReason = null;
            Launch(instance, false, false);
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

        // autostart has the macro start once it's open, instead of waiting for Start. Unattended launches come from a
        // schedule, a restart or a link, with nobody to ask, so a problem is a notification.
        void Launch(Instance instance, bool autostart, bool unattended)
        {
            restartToken++;
            bool locked = false;
            Work(report => locked = Launcher.HasLockedFiles(instance.MacroPath), ok =>
            {
                if (!ok && unattended) Notify("“" + instance.Name + "” didn't start", "The launcher shows what went wrong.");
                if (!ok) return;
                // Locked files can stop the setup itself, so they're fixed before it.
                Action setUp = () => SetUpAndStart(instance, autostart, unattended);
                if (!locked)
                {
                    setUp();
                    return;
                }
                if (unattended)
                {
                    // Nobody is there to answer Windows' administrator prompt.
                    Notify("“" + instance.Name + "” has locked files", "Launch it from the launcher to fix their permissions.");
                    setUp();
                    return;
                }
                // Busy while asking, so a schedule or link doesn't start another macro meanwhile.
                busy = true;
                var choice = Dialogs.Choose(this, "Fix file permissions?", "Some files of “" + instance.Name + "” can only be opened by an administrator, which an older launcher can leave behind. Windows will ask for permission to fix them. Nothing is deleted.", "Fix", "Cancel");
                busy = false;
                if (choice != 0) return;
                bool repaired = false;
                Work(report => repaired = Launcher.RepairPermissions(instance.MacroPath), done =>
                {
                    if (!done) return;
                    if (repaired) setUp();
                    else MessageBox.Show(this, "Some files are still locked. Click Launch to try again and choose Yes when Windows asks.", "Fuzzy Macro couldn't start", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                });
            });
        }

        void SetUpAndStart(Instance instance, bool autostart, bool unattended)
        {
            string python = null, addon = null;
            bool sync = SyncingProfiles;
            Work(report =>
            {
                if (sync) launcher.SyncProfiles(null);
                python = launcher.PythonFor(instance, false, report, out addon);
            }, ok =>
            {
                if (ok) Start(instance, python, addon, autostart, unattended);
                else if (unattended) Notify("“" + instance.Name + "” didn't start", "The launcher shows what went wrong.");
            });
        }

        // The macro's console window stays hidden and what it prints goes to the instance's log, which the launcher shows.
        void Start(Instance instance, string python, string addon, bool autostart, bool unattended)
        {
            Action<string> failed = problem =>
            {
                if (unattended) Notify("“" + instance.Name + "” didn't start", problem);
            };
            var src = Path.Combine(instance.MacroPath, "src");
            var windowRoot = Path.Combine(launcher.Root, "window");
            var launcherWindow = launcher.BoolSetting("launcherWindow", false);
            try
            {
                // Self-updates replace only the executable, so carry the window scripts inside it.
                if (launcherWindow)
                {
                    Directory.CreateDirectory(windowRoot);
                    foreach (var name in new[] { "launch.py", "window.js", "icon.png" })
                    {
                        using (var source = typeof(MainForm).Assembly.GetManifestResourceStream(name))
                        using (var output = File.Create(Path.Combine(windowRoot, name)))
                            source.CopyTo(output);
                    }
                }
                // An empty log for the macro to add to. The state file is the previous run's.
                File.WriteAllBytes(instance.LogPath, new byte[0]);
                File.Delete(instance.StatePath);
            }
            catch (Exception e)
            {
                failed(e.Message);
                MessageBox.Show(this, e.Message, "Fuzzy Macro couldn't start", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // Python writes UTF-8 so the log reads the same on every PC.
            var environment = "set \"PYTHONUNBUFFERED=1\" && set \"PYTHONIOENCODING=utf-8\" && set \"FUZZY_RUN_STATE_FILE=" + instance.StatePath + "\" && "
                // Versions that know it start the macro once it's open. Older ones ignore it.
                + (autostart ? "set \"FUZZY_AUTOSTART=1\" && " : "")
                + (launcherWindow ? "set \"FUZZY_WINDOW_ROOT=" + windowRoot + "\" && " : "")
                + (addon != null ? "set \"PYTHONPATH=" + addon + "\" && " : "");
            // -s leaves out packages the user installed for their own Python.
            var bridge = launcherWindow ? "import os; runpy.run_path(os.path.join(os.environ['FUZZY_WINDOW_ROOT'],'launch.py')); " : "";
            var command = "(" + environment + "cd /d \"" + src + "\" && \"" + python + "\" -s -c \"import importlib.util,runpy; " + bridge + "importlib.util.find_spec('fuzzy_remote') and __import__('fuzzy_remote').attach(); runpy.run_path('main.py',run_name='__main__')\") >> \"" + instance.LogPath + "\" 2>&1";
            var info = new ProcessStartInfo("cmd.exe", "/c \"" + command + "\"")
            {
                UseShellExecute = false,
                WorkingDirectory = src,
                CreateNoWindow = true,
            };
            Process process;
            try
            {
                process = Process.Start(info);
            }
            catch (Exception e)
            {
                failed(e.Message);
                MessageBox.Show(this, e.Message, "Fuzzy Macro couldn't start", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (process == null) return;
            running = process;
            runningFolder = instance.Folder;
            try { Microsoft.Win32.Registry.SetValue(RunKey, "Process", process.Id + "|" + UsageMeter.Birth(process.Id) + "|" + instance.Folder); }
            catch (Exception) { SetStatus("Could not save the running instance for recovery."); }
            launcher.BeginRun(instance, startReason);
            startReason = null;
            stateFile = instance.StatePath;
            opened = closing = false;
            macroState = -1;
            notice = null;
            usageText = null;
            meter = new UsageMeter();
            if (usageFolder != instance.Folder) usageRows.Clear();
            usageFolder = instance.Folder;
            Reload(instance.Folder);
            var waiter = new Thread(() =>
            {
                process.WaitForExit();
                Post(() => MacroEnded(process));
            });
            waiter.IsBackground = true;
            waiter.Start();
        }

        // A macro that runs as administrator, such as one an older launcher started, takes an elevated taskkill, so
        // Windows asks first. then runs once the macro has closed.
        void StopMacro(Action then, string reason = null)
        {
            if (closing) return;
            restartToken++;
            try
            {
                if (recoveredBirth != 0 && UsageMeter.Birth(running.Id) != recoveredBirth) return;
                var allowed = UsageMeter.CanEnd(running.Id);
                Process.Start(new ProcessStartInfo("taskkill.exe", "/PID " + running.Id + " /T /F")
                {
                    UseShellExecute = !allowed,
                    Verb = allowed ? null : "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = allowed,
                });
                closing = true;
                afterClose = then;
                stopReason = reason;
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
            var why = stopReason;
            stopReason = null;
            var instance = InstanceIn(runningFolder);
            // A macro that got its window open and then failed can be started again. One that never opened would
            // only fail the same way. Started or running, it's started again the same way.
            bool wasOpened = opened;
            bool wasRunning = macroState == 1 || macroState == 2 || macroState == 4 || macroState == 6;
            int code = 0;
            try { code = process.ExitCode; }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            recoveredBirth = 0;
            try { Microsoft.Win32.Registry.SetValue(RunKey, "Process", ""); } catch (Exception) { }
            running = null;
            runningFolder = null;
            opened = closing = false;
            macroState = -1;
            usageText = null;
            bool clean = wasClosing || code == 0;
            notice = clean ? null : "Stopped with an error. The log shows what happened.";
            if (instance != null) launcher.EndRun(instance, !clean ? "error" : wasClosing ? (why ?? "closed") : "exited");
            if (!clean && instance != null) Crashed(instance, wasOpened, wasRunning);
            Reload(Selected != null ? Selected.Folder : null);
            SyncProfiles();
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

        bool quitting;

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!quitting && !updatingLauncher && e.CloseReason == CloseReason.UserClosing && launcher.BoolSetting("stayOpen", false))
            {
                e.Cancel = true;
                Hide();
                UpdateTray();
                base.OnFormClosing(e);
                return;
            }
            if (running != null && !updatingLauncher && e.CloseReason == CloseReason.UserClosing)
            {
                var answer = MessageBox.Show(this, "Fuzzy Macro keeps running after the launcher closes.", "Fuzzy Macro is still running",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                if (answer != DialogResult.OK) e.Cancel = true;
            }
            base.OnFormClosing(e);
        }

        void ChangeVersion(bool onCommit)
        {
            var instance = Selected;
            WithReleases(() =>
            {
                string name = null;
                bool commit, beta;
                var heading = onCommit ? "Update “" + instance.Name + "” from a commit" : "Change the version of “" + instance.Name + "”";
                var choice = PickVersion(heading, "Install", instance, ref name, onCommit, out commit, out beta);
                if (choice == null) return;
                launcher.SetBeta(instance, beta);
                Install(choice, commit, instance, null);
            });
        }

        void UpdateInstance()
        {
            var instance = Selected;
            var release = UpdateFor(instance);
            if (release == null) return;
            var notes = release.Notes.Trim();
            var choice = Dialogs.Choose(this, "Update “" + instance.Name + "” to " + release.Tag + "?",
                "It's on " + instance.Version + " now." + (release.Beta ? " This is a beta." : "") + " Your profiles and patterns are kept."
                + (notes.Length > 0 ? "\n\nWhat's new:" : ""), new DialogOptions { Details = notes }, "Update", "Cancel");
            if (choice != 0) return;
            Work(report => launcher.InstallRelease(release.Tag, instance, report), ok =>
            {
                if (ok) SetStatus("Updated to " + release.Tag + ".");
            });
        }

        // Looks for a newer launcher quietly, once the window is up. Offline just means no update shows.
        // Looks for a newer launcher. At startup it's quiet; from the button it says what it found.
        void CheckLauncher(bool announce = false)
        {
            if (checkingLauncher) return;
            checkingLauncher = true;
            var thread = new Thread(() =>
            {
                LauncherRelease found = null;
                string problem = null;
                try { found = launcher.CheckLauncher(); }
                catch (Exception e) { problem = e.Message; }
                Post(() =>
                {
                    checkingLauncher = false;
                    if (found != null) launcherUpdate = found;
                    RefreshView();
                    NotifyUpdates();
                    if (!announce) return;
                    if (found != null) UpdateLauncher();
                    else if (problem != null) Dialogs.Choose(this, "Couldn't check for updates", problem, "OK");
                    else Dialogs.Choose(this, "The launcher is up to date", "You have version " + Launcher.LauncherVersion, "OK");
                });
            });
            thread.IsBackground = true;
            thread.Start();
        }

        void CheckUpdates()
        {
            releases = null;
            CheckForUpdates();
            CheckLauncher(true);
        }

        // fuzzylauncher://update-launcher, from the Remote dashboard. It installs the newest release without asking,
        // and only while no macro runs, since the launcher restarts.
        void UpdateLauncherFromLink()
        {
            if (running != null || busy || checkingLauncher)
            {
                SetStatus("The launcher can update once Macro is closed.");
                return;
            }
            checkingLauncher = true;
            var thread = new Thread(() =>
            {
                LauncherRelease found = null;
                string problem = null;
                try { found = launcher.CheckLauncher(); }
                catch (Exception e) { problem = e.Message; }
                Post(() =>
                {
                    checkingLauncher = false;
                    if (found == null) { SetStatus(problem ?? "The launcher is up to date."); return; }
                    if (running != null || busy) return;
                    launcherUpdate = found;
                    RefreshView();
                    UpdateLauncher(false);
                });
            });
            thread.IsBackground = true;
            thread.Start();
        }

        // fuzzylauncher://update-macro?folder=, from the Remote dashboard. It installs the instance's newest version
        // without asking and leaves the macro closed. The dashboard shows how it went.
        void UpdateMacroFromLink(string folder)
        {
            var instance = InstanceIn(folder);
            // A second request while one is installing leaves the first one's progress alone.
            if (instance == null || (remoteUpdate != null && remoteUpdate["state"] == "updating")) return;
            if (running != null || busy)
            {
                SetRemoteUpdate(folder, "failed", "");
                SetStatus("“" + instance.Name + "” can update once Macro is closed.");
                return;
            }
            // A restart that was waiting after a crash would open the macro again.
            restartToken++;
            var offered = UpdateFor(instance);
            SetRemoteUpdate(folder, "updating", offered != null ? offered.Tag : "");
            List<Release> found = null;
            string updated = null, failed = null;
            Work(report =>
            {
                report(-1, "Checking for updates");
                try
                {
                    found = launcher.Releases();
                    var release = NewerRelease(found, instance);
                    if (release != null) launcher.InstallRelease(release.Tag, instance, report);
                    updated = release != null ? release.Tag : instance.Version;
                    if (updated == null) failed = "Something went wrong.";
                }
                catch (Exception e) { failed = e.Message; }
            }, ok =>
            {
                if (found != null && found.Count > 0) releases = found;
                SetRemoteUpdate(folder, updated != null ? "updated" : "failed", updated ?? "");
                if (updated != null) SetStatus("“" + instance.Name + "” is on " + updated + ".");
                else Notify("“" + instance.Name + "” couldn't update", failed);
            });
        }

        void SetRemoteUpdate(string folder, string state, string version)
        {
            remoteUpdate = new Dictionary<string, string> { { "folder", folder }, { "state", state }, { "version", version } };
        }

        // Tells the Remote bridge which instances have a newer version and how the last update from the dashboard went.
        void ShareUpdates()
        {
            if (running != null) remoteUpdate = null;
            var updates = new Dictionary<string, string>();
            foreach (var instance in instances)
            {
                var update = UpdateFor(instance);
                if (update != null) updates[instance.Folder] = update.Tag;
            }
            launcher.ShareUpdates(updates, remoteUpdate ?? new Dictionary<string, string>());
        }

        void UpdateLauncher(bool confirm = true)
        {
            var update = launcherUpdate;
            if (update == null || busy) return;
            var notes = update.Notes.Trim();
            if (confirm)
            {
                var choice = Dialogs.Choose(this, "Update the launcher to " + update.Version + "?",
                    "It's on " + Launcher.LauncherVersion + " now. The launcher restarts when the update is in." + (notes.Length > 0 ? "\n\nWhat's new:" : ""),
                    new DialogOptions { Details = notes }, "Update", "Cancel");
                if (choice != 0) return;
            }
            string exe = null;
            Work(report => exe = launcher.InstallLauncher(update, report), ok =>
            {
                if (!ok) return;
                updatingLauncher = true;
                // The new launcher waits for this one to close before it takes over.
                try { Process.Start(exe, "--restarted"); }
                catch (Exception e)
                {
                    updatingLauncher = false;
                    MessageBox.Show(this, e.Message, "The launcher couldn't restart", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                // After this work's own cleanup, which touches the window.
                Post(Close);
            });
        }

        // A copy of the instance with its profiles and settings, to try another version beside it.
        void DuplicateInstance()
        {
            var instance = Selected;
            Instance copy = null;
            Work(report =>
            {
                report(-1, "Duplicating");
                copy = launcher.DuplicateInstance(instance);
            }, ok =>
            {
                if (!ok) return;
                Reload(copy.Folder);
                SetStatus("Made “" + copy.Name + "”.");
            });
        }

        void HealthCheck()
        {
            var instance = Selected;
            List<Check> checks = null;
            Work(report =>
            {
                report(-1, "Checking");
                checks = launcher.HealthCheck(instance);
            }, ok =>
            {
                if (!ok) return;
                var lines = checks.Select(c => (c.Ok ? "OK" : "Problem") + "  " + c.Name + ": " + c.Detail);
                var answer = Dialogs.Choose(this, checks.All(c => c.Ok) ? "Everything looks good" : "Something needs attention", string.Join("\n", lines),
                    "Copy Report", "Done");
                if (answer != 0) return;
                try { Clipboard.SetText(launcher.Report(instance, checks, running != null && runningFolder == instance.Folder)); }
                catch (ExternalException e)
                {
                    MessageBox.Show(this, e.Message, "Couldn't copy the report", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                SetStatus("Copied a report with your versions and the health check. Paste it into a support message.");
            });
        }

        void RunHistory()
        {
            var instance = Selected;
            var runs = launcher.Runs(instance);
            bool isRunning = running != null && runningFolder == instance.Folder;
            var title = "Run history for “" + instance.Name + "”";
            if (runs.Count == 0)
            {
                Dialogs.Choose(this, title, "Nothing has run yet. Each run is listed here with when it started, how long it ran and how it ended.", "Done");
                return;
            }
            // The last 7 days, then each run with the newest first.
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long weekAgo = now - 7 * 86400, seconds = 0;
            int count = 0, errors = 0;
            var blocks = new List<string>();
            for (int i = runs.Count - 1; i >= 0; i--)
            {
                var run = runs[i];
                bool current = isRunning && i == runs.Count - 1 && run.End == null;
                if (run.Start >= weekAgo)
                {
                    count++;
                    if (run.Result == "error") errors++;
                    if (run.End != null) seconds += run.End.Value - run.Start;
                    else if (current) seconds += now - run.Start;
                }
                blocks.Add(string.Join("\n", Launcher.RunLines(run, current)));
            }
            long minutes = seconds / 60;
            var summary = "Last 7 days: " + count + " run" + (count == 1 ? "" : "s") + ", " + minutes / 60 + "h " + minutes % 60 + "m running"
                + (errors > 0 ? ", " + errors + " stopped with an error" : "") + ".";
            Dialogs.Choose(this, title, summary, new DialogOptions { Details = string.Join("\n\n", blocks) }, "Done");
        }

        bool SyncingProfiles
        {
            get { return profilesPage.SyncsAutomatically; }
        }

        // Brings the instances' profiles together in the background, except the running one's.
        void SyncProfiles()
        {
            if (!SyncingProfiles) return;
            var skip = runningFolder;
            var thread = new Thread(() =>
            {
                try { launcher.SyncProfiles(skip); }
                catch (Exception) { }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        // The page where profiles are backed up, restored and shared between instances.
        void ShowProfiles()
        {
            if (!profilesPage.Visible)
            {
                profilesPage.Note = null;
                profilesPage.Reload();
            }
            remotePage.Visible = false;
            profilesPage.BringToFront();
            profilesPage.Visible = true;
            settingsPage.Visible = false;
            RefreshView();
        }

        void ShowSettings()
        {
            settingsPage.Reload();
            remotePage.Visible = false;
            settingsPage.BringToFront();
            settingsPage.Visible = true;
            profilesPage.Visible = false;
            RefreshView();
        }

        // Back to the selected instance from Profiles or Settings.
        void ShowInstances()
        {
            if (!remotePage.Visible && !profilesPage.Visible && !settingsPage.Visible) return;
            remotePage.Visible = profilesPage.Visible = settingsPage.Visible = false;
            RefreshView();
        }

        void DeleteProfileFrom(string name, Instance instance)
        {
            if (running != null && runningFolder == instance.Folder)
            {
                Dialogs.Choose(this, "Close the macro first", "“" + instance.Name + "” is running, so its profiles are in use.", "OK");
                return;
            }
            var choice = Dialogs.Choose(this, "Delete “" + name + "” from “" + instance.Name + "”?",
                "The profile moves to the Recycle Bin, and this instance stops sharing it. Other instances keep their copies.", "Delete", "Cancel");
            if (choice != 0) return;
            try { launcher.DeleteProfile(name, instance); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Dialogs.Choose(this, "Couldn't delete the profile", e.Message, "OK");
                return;
            }
            profilesPage.Note = "Deleted “" + name + "” from “" + instance.Name + "”.";
            profilesPage.Reload();
        }

        void ExportProfiles(Instance instance)
        {
            using (var dialog = new SaveFileDialog { FileName = FileSafe(instance.Name) + " profiles.zip", Filter = "Zip file (*.zip)|*.zip" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var path = dialog.FileName;
                Work(report =>
                {
                    report(-1, "Exporting profiles");
                    launcher.ExportProfiles(instance, path);
                }, ok =>
                {
                    if (!ok) return;
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                    SetStatus("Saved the profiles.");
                });
            }
        }

        void ImportProfiles(Instance instance)
        {
            using (var dialog = new OpenFileDialog { Title = "Choose a zip of profiles", Filter = "Zip file (*.zip)|*.zip" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var zip = dialog.FileName;
                string unpacked = null;
                Work(report =>
                {
                    report(-1, "Reading the profiles");
                    unpacked = launcher.UnpackProfiles(zip);
                }, ok =>
                {
                    if (!ok) return;
                    var names = launcher.ProfileNames(unpacked);
                    var existing = names.Where(name => launcher.HasProfile(instance, name)).ToList();
                    if (existing.Count > 0)
                    {
                        var choice = Dialogs.Choose(this, existing.Count == 1 ? "Replace 1 profile?" : "Replace " + existing.Count + " profiles?",
                            string.Join(", ", existing) + (existing.Count == 1 ? " already exists in “" : " already exist in “") + instance.Name
                            + "”. The old ones move to the Recycle Bin.", "Replace", "Cancel");
                        if (choice != 0)
                        {
                            Directory.Delete(unpacked, true);
                            return;
                        }
                    }
                    FinishImport(unpacked, instance, names.Count);
                });
            }
        }

        void FinishImport(string unpacked, Instance instance, int count)
        {
            Work(report =>
            {
                report(-1, "Importing profiles");
                try { launcher.ImportProfiles(unpacked, instance); }
                finally { Directory.Delete(unpacked, true); }
            }, ok =>
            {
                if (!ok) return;
                SetStatus(count == 1 ? "Imported 1 profile." : "Imported " + count + " profiles.");
                profilesPage.Reload();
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
                var commit = instance.Commit;
                if (commit != null)
                {
                    launcher.InstallCommit(commit, instance, report);
                    return;
                }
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

        // After the launcher updated: brings the Python environment it installed up to date, once nothing else is going
        // on. When it can't, the next start tries again.
        void UpdateEnvironments()
        {
            // A dialog over the window could start something else meanwhile.
            if (!environmentsPending || busy || running != null || (Visible && !CanFocus)) return;
            // A macro that stopped with an error is started again first.
            if (crashes.Count > 0 && (DateTime.UtcNow - crashes.Last()).TotalSeconds < 15) return;
            environmentsPending = false;
            updatingEnvironments = true;
            bool changed = false;
            Exception problem = null;
            Work(report =>
            {
                try { changed = launcher.UpdateEnvironments(report); }
                catch (Exception e) { problem = e; }
            }, ok =>
            {
                updatingEnvironments = false;
                if (problem == null || problem is BrokenEnvironmentException) launcher.SetEnvironmentsUpdated();
                if (problem is BrokenEnvironmentException) SetStatus(problem.Message);
                else if (problem != null) SetStatus("The Python environment wasn't updated. " + problem.Message);
                else if (changed) SetStatus("Updated the Python environment.");
            });
        }

        // The Remote bridge runs from the Python environment, so it can't be open while that's replaced.
        void StopRemoteMonitor()
        {
            replacingEnvironment = true;
            if (remoteMonitor == null) return;
            try { remoteMonitor.Kill(); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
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
            copyButton.Glyph = "\uE73E";
            var timer = new System.Windows.Forms.Timer { Interval = 1500 };
            timer.Tick += (s, e) =>
            {
                timer.Dispose();
                copyButton.Glyph = "\uE8C8";
            };
            timer.Start();
        }

        // Explorer hands the link to the browser at the user's normal rights, so an administrator launcher
        // doesn't start the browser as administrator.
        static void OpenDashboard()
        {
            Process.Start("explorer.exe", "\"https://dashboard.fuzzymacro.com/\"");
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
            // The CPU and memory use of this instance's last run, when the launcher measured one.
            var usage = usageFolder == instance.Folder && usageRows.Count > 0 ? "time,cpu_percent,memory_mb\n" + string.Concat(usageRows) : null;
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
                    launcher.ExportDebug(instance, path, usage);
                }, ok =>
                {
                    if (!ok) return;
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                    SetStatus("Saved the debug folder.");
                });
            }
        }

        string AccessPath { get { return Path.Combine(launcher.Root, "instances", "remote-access.json"); } }

        void ShowRemote()
        {
            if (Selected == null) return;
            profilesPage.Visible = settingsPage.Visible = false;
            remotePage.BringToFront();
            remotePage.Visible = true;
            remoteTitle.Text = "Remote Access";
            remoteNote.Text = SelectedRuns ? "Pairing and access apply to every instance on this computer, including running ones." : "Pairing and access apply to every instance on this computer. Revoke a computer from Devices on the dashboard.";
            try
            {
                var data = File.Exists(AccessPath) ? new System.Web.Script.Serialization.JavaScriptSerializer()
                    .Deserialize<Dictionary<string, object>>(File.ReadAllText(AccessPath)) : null;
                for (int i = 0; i < permissions.Count; i++)
                    permissions[i].Checked = data == null ? i < 3 : data.ContainsKey(remoteKeys[i]) && object.Equals(data[remoteKeys[i]], true);
                viewerIDs.Text = data == null ? "" : string.Join(", ", ((System.Collections.IEnumerable)data["viewers"]).Cast<string>());
            }
            catch (Exception)
            {
                foreach (var box in permissions) box.Checked = false;
                viewerIDs.Clear();
                remoteNote.Text = "Could not read access settings.";
            }
            RefreshView();
        }

        void SaveRemote()
        {
            if (Selected == null) return;
            var ids = viewerIDs.Text.Split(',').Select(v => v.Trim()).Where(v => v.Length > 0).Distinct().ToArray();
            if (ids.Length > 5 || ids.Any(v => !Regex.IsMatch(v, "^[0-9]{15,22}$")))
            {
                remoteNote.Text = "Enter up to five numeric Discord user IDs, 15–22 digits each.";
                return;
            }
            var data = new Dictionary<string, object> { { "viewers", ids } };
            for (int i = 0; i < permissions.Count; i++) data[remoteKeys[i]] = permissions[i].Checked;
            try
            {
                string temp = AccessPath + ".tmp";
                File.WriteAllText(temp, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(data));
                if (File.Exists(AccessPath)) File.Replace(temp, AccessPath, null);
                else File.Move(temp, AccessPath);
                remoteNote.Text = "Access saved.";
            }
            catch (Exception error) { remoteNote.Text = error.Message; }
        }

        void PairRemote()
        {
            var instance = Selected ?? instances.FirstOrDefault();
            if (instance == null) return;
            string payload;
            using (var dialog = new Form
            {
                Text = "Pair this computer", Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12)
            })
            {
                var layout = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
                layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(360, 0),
                    Text = "Sign in and choose Pair computer. Only use a code from your own dashboard. Every instance on this computer will appear on the dashboard. Pairing again replaces this computer’s previous key." });
                var open = new FlatButton("Open Dashboard", ButtonKind.Quiet) { Size = new Size(180, 38) };
                open.Click += (sender, e) => OpenDashboard();
                layout.Controls.Add(open);
                var code = new TextBox { Width = 360, UseSystemPasswordChar = true };
                layout.Controls.Add(new Label { AutoSize = true, Text = "Pairing code" });
                layout.Controls.Add(code);
                var pair = new FlatButton("Pair", ButtonKind.Primary) { DialogResult = DialogResult.OK, Size = new Size(110, 38) };
                var cancel = new FlatButton("Cancel", ButtonKind.Quiet) { DialogResult = DialogResult.Cancel, Size = new Size(110, 38) };
                var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Width = 360 };
                buttons.Controls.Add(cancel);
                buttons.Controls.Add(pair);
                layout.Controls.Add(buttons);
                dialog.Controls.Add(layout);
                dialog.AcceptButton = pair;
                dialog.CancelButton = cancel;
                dialog.Shown += (sender, e) => code.Focus();
                Theme.Dress(dialog);
                while (true)
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    if (code.Text.Trim().Length == 32) break;
                    MessageBox.Show(this, "Enter the 32-character pairing code.", "Pair Remote");
                }
                payload = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new { code = code.Text.Trim() });
            }
            Work(report =>
            {
                string addon;
                var python = launcher.PythonFor(instance, false, report, out addon);
                report(-1, "Pairing Remote…");
                var info = new ProcessStartInfo(python, "-I -m fuzzy_remote --launcher-pair \"" + Path.Combine(launcher.Root, "instances") + "\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
                };
                using (var process = Process.Start(info))
                {
                    var data = Encoding.UTF8.GetBytes(payload);
                    process.StandardInput.BaseStream.Write(data, 0, data.Length);
                    process.StandardInput.Close();
                    var message = process.StandardOutput.ReadToEnd().Trim();
                    process.WaitForExit();
                    if (process.ExitCode != 0) throw new LauncherException(message.Length > 0 ? message : "Could not pair Remote. Check Credential Manager access and try again.");
                }
            }, ok =>
            {
                if (ok) remoteNote.Text = "Computer paired. Its instances appear on the dashboard.";
            });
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

        // A scheduled task starts the macro when this user signs in, until this is turned off again.
        void KeepRunning()
        {
            var instance = Selected;
            bool on = keepRunningItem.Checked;
            if (on)
            {
                if (Dialogs.Choose(this, "Stop Keeping “" + instance.Name + "” Running?",
                    "Fuzzy Macro no longer starts when you sign in. The copy the scheduled task started closes now.", "Stop Keeping It Running", "Cancel") != 0) return;
            }
            else if (Dialogs.Choose(this, "Keep “" + instance.Name + "” Running?",
                "Fuzzy Macro starts when you sign in. Windows can't yet tell a crash from a normal close, so a macro that stops with an error "
                + "isn't started again.\n\nThe copy it starts closes any Fuzzy Macro that is already running at that moment.\n\n"
                + "Turn this off again to stop it.", "Keep It Running", "Cancel") != 0) return;
            try { launcher.SetKeepsRunning(instance, !on); }
            catch (LauncherException e)
            {
                MessageBox.Show(this, e.Message, on ? "Couldn't turn Keep Running off" : "Couldn't turn Keep Running on", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        #endregion

        #region Running without the window

        // A schedule's time, like 23:00, the way this PC shows times.
        static string Clock(string time)
        {
            DateTime value;
            return DateTime.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out value) ? value.ToString("t") : time;
        }

        // Whether minute is inside a run from start to stop, which may go past midnight. All are like 23:00.
        static bool InSchedule(string minute, string start, string stop)
        {
            if (string.CompareOrdinal(start, stop) < 0) return string.CompareOrdinal(minute, start) >= 0 && string.CompareOrdinal(minute, stop) < 0;
            return string.CompareOrdinal(minute, start) >= 0 || string.CompareOrdinal(minute, stop) < 0;
        }

        static string Clip(string text, int length)
        {
            return text.Length > length ? text.Substring(0, length - 1) + "…" : text;
        }

        // Menu text, where & marks a shortcut key.
        static string Plain(string text)
        {
            return text.Replace("&", "&&");
        }

        bool TrayOn
        {
            get { return launcher.BoolSetting("menuBar", true); }
        }

        void ToggleTray()
        {
            launcher.SetBoolSetting("menuBar", !TrayOn);
            UpdateTray();
            settingsPage.Reload();
        }

        // What the macro is doing, in the notification area's tooltip.
        void UpdateTray()
        {
            tray.Visible = TrayOn || trayHider.Enabled || !Visible;
            tray.Text = Clip("Fuzzy Macro Launcher: " + (running != null ? RunWord() : "Idle"), 63);
        }

        // The status, Launch or Close for each instance, and the launcher itself. It's built as it opens, so the
        // instances and state in it are current.
        void FillTrayMenu()
        {
            trayMenu.Items.Clear();
            var current = running != null ? InstanceIn(runningFolder) : null;
            trayMenu.Items.Add(new ToolStripMenuItem(Plain(running != null ? (current != null ? current.Name : "Fuzzy Macro") + " — " + RunWord() : "Nothing running")) { Enabled = false });
            trayMenu.Items.Add(new ToolStripSeparator());
            foreach (var instance in instances)
            {
                var folder = instance.Folder;
                bool runs = running != null && runningFolder == folder;
                trayMenu.Items.Add(Plain((runs ? "Close “" : "Launch “") + instance.Name + "”"), null, (s, e) => MenuLaunch(folder));
            }
            if (instances.Count > 0) trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Show Launcher", null, (s, e) => ShowLauncher());
            trayMenu.Items.Add("Quit Launcher", null, (s, e) => { quitting = true; Close(); quitting = false; });
            trayMenu.Items.Add(new ToolStripMenuItem("Show Status in Notification Area", null, (s, e) => ToggleTray()) { Checked = TrayOn });
        }

        void ShowLauncher()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            UpdateTray();
            Activate();
        }

        // Works like the Launch button. Anything it needs to ask shows the launcher.
        void MenuLaunch(string folder)
        {
            var instance = InstanceIn(folder);
            if (instance == null) return;
            if (running != null && runningFolder == folder)
            {
                StopMacro(null);
                return;
            }
            if (busy)
            {
                ShowLauncher();
                return;
            }
            ShowInstances();
            Reload(folder);
            if (running != null) ShowLauncher();
            Play();
        }

        // A notification, when Settings allows them, as a balloon from the notification area icon. With the status
        // turned off, the icon is only there for a moment. Windows doesn't hold one back while the launcher is in
        // front, so this does, since the window already says it.
        void Notify(string title, string body)
        {
            if (!launcher.BoolSetting("notifications", true) || ActiveForm != null) return;
            if (!TrayOn)
            {
                trayHider.Stop();
                trayHider.Start();
                UpdateTray();
            }
            tray.ShowBalloonTip(10000, Clip(title, 63), Clip(body, 255), ToolTipIcon.Info);
        }

        // Tells the user about each new version once.
        void NotifyUpdates()
        {
            var told = launcher.Notified();
            int before = told.Count;
            foreach (var instance in instances)
            {
                var update = UpdateFor(instance);
                if (update == null || told.Contains(update.Tag)) continue;
                told.Add(update.Tag);
                Notify("Fuzzy Macro " + update.Tag + " is out", "Update “" + instance.Name + "” from the launcher.");
            }
            var label = launcherUpdate != null ? "launcher " + launcherUpdate.Version : null;
            if (label != null && !told.Contains(label))
            {
                told.Add(label);
                Notify("Fuzzy Macro Launcher " + launcherUpdate.Version + " is out", "Update it from the launcher's sidebar.");
            }
            if (told.Count != before) launcher.SetNotified(told);
        }

        // Starts the macro again after it stopped with an error, up to 3 times an hour, when Settings allows it.
        void Crashed(Instance instance, bool wasOpened, bool wasRunning)
        {
            var title = "“" + instance.Name + "” stopped with an error";
            crashes.RemoveAll(time => time < DateTime.UtcNow.AddHours(-1));
            if (!launcher.BoolSetting("restartOnCrash", true) || !wasOpened)
            {
                Notify(title, "The log shows what happened.");
                return;
            }
            if (crashes.Count >= 3)
            {
                notice = "Stopped with an error 3 times in an hour, so it wasn't started again. The log shows what happened.";
                Notify(title, "It stopped 3 times in an hour, so it wasn't started again.");
                return;
            }
            crashes.Add(DateTime.UtcNow);
            notice = "Stopped with an error. Starting it again in 10 seconds.";
            Notify(title, "Starting it again in 10 seconds.");
            int token = ++restartToken;
            var timer = new System.Windows.Forms.Timer { Interval = 10000 };
            timer.Tick += (s, e) =>
            {
                timer.Dispose();
                if (token != restartToken || running != null || busy) return;
                var again = InstanceIn(instance.Folder);
                startReason = "restart";
                if (again != null) Launch(again, wasRunning, true);
            };
            timer.Start();
        }

        // Measures the running macro every 2 seconds, keeping the last hour.
        void MeasureUsage()
        {
            if (running == null || !opened || closing || measuring || (DateTime.UtcNow - usageCheckedAt).TotalSeconds < 2) return;
            var process = running;
            var counter = meter;
            int id = process.Id;
            measuring = true;
            usageCheckedAt = DateTime.UtcNow;
            var thread = new Thread(() =>
            {
                double cpu = 0, memory = 0;
                bool ok = false;
                try { ok = counter.Measure(id, out cpu, out memory); }
                catch (Exception) { }
                Post(() =>
                {
                    measuring = false;
                    if (!ok || process != running) return;
                    var megabytes = memory / 1048576;
                    usageText = string.Format(CultureInfo.InvariantCulture, "CPU {0:0}% · Memory {1:0} MB", cpu, megabytes);
                    usageRows.Add(string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd HH:mm:ss},{1:0.0},{2:0}\n", DateTime.Now, cpu, megabytes));
                    if (usageRows.Count > 1800) usageRows.RemoveAt(0);
                    ShowState();
                });
            });
            thread.IsBackground = true;
            thread.Start();
        }

        // Starts and closes instances at their scheduled times. Opening the launcher during a scheduled run starts it.
        void RunSchedules()
        {
            if (!replacingEnvironment && (remoteMonitor == null || remoteMonitor.HasExited))
            {
                var python = Path.Combine(Launcher.EnvironmentPath, "Scripts", "python.exe");
                if (File.Exists(python))
                {
                    try {
                        remoteMonitor = Process.Start(new ProcessStartInfo(python,
                            "-I \"" + Path.Combine(launcher.RemoteFolder(), "fuzzy_remote.py") + "\" \"" + Path.Combine(launcher.Root, "instances") + "\" --monitor " + Process.GetCurrentProcess().Id)
                            { UseShellExecute = false, CreateNoWindow = true });
                    } catch (Win32Exception) {}
                    catch (IOException) {}
                    catch (UnauthorizedAccessException) {}
                }
            }

            var minute = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (minute != scheduleMinute)
            {
                bool first = scheduleMinute == null;
                scheduleMinute = minute;
                if (!scheduleWaits) scheduleDue = null;
                foreach (var instance in instances)
                {
                    if (instance.ScheduleStart == null) continue;
                    bool runs = running != null && runningFolder == instance.Folder;
                    if (runs && instance.ScheduleStop == minute) StopMacro(null, "schedule");
                    if (instance.ScheduleStart == minute || (first && InSchedule(minute, instance.ScheduleStart, instance.ScheduleStop))) scheduleDue = instance.Folder;
                }
            }
            // A busy launcher gets until the end of the minute, or longer when it's updating the environment.
            var due = scheduleDue != null ? InstanceIn(scheduleDue) : null;
            scheduleWaits = due != null && (scheduleWaits || updatingEnvironments);
            if (due == null || busy) return;
            bool waited = scheduleWaits;
            scheduleDue = null;
            scheduleWaits = false;
            // The run can be over by now, or the schedule turned off.
            if (waited && (due.ScheduleStart == null || !InSchedule(minute, due.ScheduleStart, due.ScheduleStop)))
            {
                Notify("“" + due.Name + "” didn't start on schedule", "The launcher was updating the Python environment.");
                return;
            }
            if (running != null && runningFolder == due.Folder) return;
            var problem = LaunchFromOutside(due, true, "schedule", due.ScheduleUpdate);
            if (problem != null) Notify("“" + due.Name + "” didn't start on schedule", problem);
        }

        // Launches an instance for a schedule or a link, without asking anything. Returns why it couldn't, or null.
        string LaunchFromOutside(Instance instance, bool autostart, string reason, bool update)
        {
            if (busy) return "The launcher was busy. Try again when it's done.";
            if (running != null)
            {
                var other = InstanceIn(runningFolder);
                return "“" + (other != null ? other.Name : "Fuzzy Macro") + "” is running, and only one Fuzzy Macro can run at a time.";
            }
            ShowInstances();
            Reload(instance.Folder);
            startReason = reason;
            // An instance installed from a commit stays on it, since that was chosen on purpose.
            if (update && instance.Commit == null) UpdateThenLaunch(instance, autostart);
            else Launch(instance, autostart, true);
            return null;
        }

        // A scheduled start with Update before starting: installs the newest version, then launches. When it can't
        // update, it launches what's there, since a missed run costs more than an old version.
        void UpdateThenLaunch(Instance instance, bool autostart)
        {
            List<Release> found = null;
            string updated = null, failed = null;
            Work(report =>
            {
                report(-1, "Checking for updates");
                try { found = launcher.Releases(); }
                catch (Exception) { }
                var release = NewerRelease(found, instance);
                if (release == null) return;
                report(-1, "Updating to " + release.Tag);
                try
                {
                    launcher.InstallRelease(release.Tag, instance, report);
                    updated = release.Tag;
                }
                catch (Exception e) { failed = e.Message; }
            }, ok =>
            {
                if (found != null && found.Count > 0) releases = found;
                if (updated != null) Notify("“" + instance.Name + "” updated to " + updated, "Starting it now.");
                if (failed != null) Notify("“" + instance.Name + "” couldn't update", failed + " Starting the version it has.");
                Launch(instance, autostart, true);
            });
        }

        void ScheduleInstance()
        {
            var instance = Selected;
            bool scheduled, update;
            string start, stop;
            using (var dialog = new Form
            {
                Text = "Schedule “" + instance.Name + "”",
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
                layout.Controls.Add(new Label
                {
                    Text = "Fuzzy Macro starts at the first time and closes at the second, every day. The launcher has to be open, "
                        + "so turn on Open at startup in Settings to keep the schedule after a restart. Update before starting "
                        + "installs the newest version first.",
                    AutoSize = true,
                    MaximumSize = new Size(360, 0),
                    Margin = new Padding(0, 0, 0, 12),
                });
                var on = new CheckBox { Text = "Run every day", AutoSize = true, Checked = instance.ScheduleStart != null, Margin = new Padding(0, 0, 0, 8) };
                layout.Controls.Add(on);
                var startBox = TimePicker(instance.ScheduleStart ?? "23:00");
                var stopBox = TimePicker(instance.ScheduleStop ?? "07:00");
                var times = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 12) };
                times.Controls.Add(new Label { Text = "Start at", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
                times.Controls.Add(startBox, 1, 0);
                times.Controls.Add(new Label { Text = "Close at", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
                times.Controls.Add(stopBox, 1, 1);
                layout.Controls.Add(times);
                var updateBox = new CheckBox { Text = "Update before starting", AutoSize = true, Checked = instance.ScheduleUpdate, Margin = new Padding(0, 0, 0, 12) };
                layout.Controls.Add(updateBox);
                var ok = new FlatButton("Save", ButtonKind.Primary) { DialogResult = DialogResult.OK, Size = new Size(110, 38) };
                var cancel = new FlatButton("Cancel", ButtonKind.Quiet) { DialogResult = DialogResult.Cancel, Size = new Size(110, 38) };
                var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Width = 360, Margin = new Padding(0) };
                buttons.Controls.Add(cancel);
                buttons.Controls.Add(ok);
                layout.Controls.Add(buttons);
                dialog.Controls.Add(layout);
                dialog.AcceptButton = ok;
                dialog.CancelButton = cancel;
                Theme.Dress(dialog);
                // The time boxes are drawn by Windows in its own colours.
                foreach (var box in new[] { startBox, stopBox })
                {
                    box.ForeColor = SystemColors.WindowText;
                    box.BackColor = SystemColors.Window;
                }
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                scheduled = on.Checked;
                update = updateBox.Checked;
                start = startBox.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
                stop = stopBox.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            if (scheduled && start == stop)
            {
                Dialogs.Choose(this, "Pick two different times", "The schedule needs a time to start and a different time to close.", "OK");
                return;
            }
            launcher.SetSchedule(instance, scheduled ? start : null, scheduled ? stop : null, update);
            Reload(instance.Folder);
        }

        // A time box that shows the time the way this PC does.
        static DateTimePicker TimePicker(string time)
        {
            DateTime value;
            if (!DateTime.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out value)) value = DateTime.Today;
            return new DateTimePicker
            {
                Format = DateTimePickerFormat.Custom,
                CustomFormat = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern,
                ShowUpDown = true,
                Value = value,
                Width = 110,
                Margin = new Padding(8, 0, 0, 6),
            };
        }

        // A link that starts the instance, for a shortcut, Task Scheduler or a Stream Deck.
        void CopyStartLink()
        {
            var instance = Selected;
            try { Clipboard.SetText("fuzzylauncher://start?instance=" + Uri.EscapeDataString(instance.Name)); }
            catch (ExternalException e)
            {
                MessageBox.Show(this, e.Message, "Couldn't copy the link", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SetStatus("Copied a link that starts “" + instance.Name + "”. Open it from a shortcut, Task Scheduler or a Stream Deck.");
        }

        // What a launcher started later forwards: a link, or nothing, which brings this window to the front.
        void Forwarded(string message)
        {
            if (message.Trim().Length == 0) ShowLauncher();
            else OpenLink(message.Trim());
        }

        // fuzzylauncher://launch opens an instance's macro, start also starts it, and close closes whatever runs.
        // ?instance= names the instance; without it, the selected one.
        void OpenLink(string text)
        {
            Uri url;
            if (!Uri.TryCreate(text, UriKind.Absolute, out url) || !string.Equals(url.Scheme, "fuzzylauncher", StringComparison.OrdinalIgnoreCase)) return;
            var action = url.Host.ToLowerInvariant();
            if (action == "close")
            {
                foreach (var entry in url.Query.TrimStart('?').Split('&'))
                {
                    var parts = entry.Split(new[] { '=' }, 2);
                    if (parts.Length == 2 && Uri.UnescapeDataString(parts[0]) == "folder" &&
                        Uri.UnescapeDataString(parts[1]) != runningFolder) return;
                }
                if (running != null) StopMacro(null);
                return;
            }
            if (action == "update-launcher")
            {
                UpdateLauncherFromLink();
                return;
            }
            if (action == "update-macro")
            {
                foreach (var entry in url.Query.TrimStart('?').Split('&'))
                {
                    var parts = entry.Split(new[] { '=' }, 2);
                    if (parts.Length == 2 && Uri.UnescapeDataString(parts[0]) == "folder") UpdateMacroFromLink(Uri.UnescapeDataString(parts[1]));
                }
                return;
            }
            if (action != "launch" && action != "start") return;
            string name = null;
            foreach (var pair in url.Query.TrimStart('?').Split('&'))
            {
                var parts = pair.Split(new[] { '=' }, 2);
                if (parts.Length == 2 && Uri.UnescapeDataString(parts[0]) == "instance") name = Uri.UnescapeDataString(parts[1]);
            }
            var instance = name != null ? instances.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.CurrentCultureIgnoreCase)) : Selected;
            if (instance == null)
            {
                var missing = name != null ? "There's no instance named “" + name + "”." : "There are no instances yet.";
                Notify("Fuzzy Macro didn't launch", missing);
                SetStatus(missing);
                return;
            }
            if (running != null && runningFolder == instance.Folder) return;
            var problem = LaunchFromOutside(instance, action == "start", "link", false);
            if (problem == null) return;
            Notify("“" + instance.Name + "” didn't launch", problem);
            SetStatus(problem);
        }

        #endregion

        #region Going back and backups

        void GoBack()
        {
            var instance = Selected;
            var previous = launcher.PreviousVersionOf(instance);
            if (previous == null) return;
            var choice = Dialogs.Choose(this, "Go back to " + previous + "?",
                "“" + instance.Name + "” is on " + instance.Version + " now. Your profiles and patterns are kept, and you can come back the same way.",
                "Go Back", "Cancel");
            if (choice != 0) return;
            Work(report => launcher.GoBack(instance, report), ok =>
            {
                if (ok) SetStatus("Went back to " + previous + ".");
            });
        }

        void BackUp()
        {
            var instance = Selected;
            using (var dialog = new SaveFileDialog
            {
                FileName = FileSafe(instance.Name) + " backup " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".zip",
                Filter = "Zip file (*.zip)|*.zip",
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var path = dialog.FileName;
                Work(report =>
                {
                    report(-1, "Backing up");
                    launcher.BackUp(instance, path);
                }, ok =>
                {
                    if (!ok) return;
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                    SetStatus("Saved the backup.");
                });
            }
        }

        void RestoreBackup()
        {
            using (var dialog = new OpenFileDialog { Title = "Choose a backup of Fuzzy Macro. It becomes a new instance.", Filter = "Zip file (*.zip)|*.zip" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var zip = dialog.FileName;
                Instance restored = null;
                ShowInstances();
                Work(report =>
                {
                    report(-1, "Restoring the backup");
                    restored = launcher.RestoreBackup(zip);
                }, ok =>
                {
                    if (!ok) return;
                    Reload(restored.Folder);
                    SetStatus("Made “" + restored.Name + "” from the backup.");
                });
            }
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
            bool wasEmpty = logRaw.Length == 0;
            if (fresh) logRaw.Clear();
            logRaw.Append(text);
            // Keep the view light: drop the oldest quarter once the log grows past 400K characters.
            bool trimmed = logRaw.Length > 400000;
            if (trimmed) logRaw.Remove(0, 100000);
            if (fresh || trimmed || wasEmpty || LogFiltered)
            {
                ShowLog();
                return;
            }
            // The text box breaks lines on CR LF.
            logBox.AppendText(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }

        bool LogFiltered
        {
            get { return errorsOnly.Checked || logSearch.Text.Length > 0; }
        }

        static readonly string[] ErrorWords = { "error", "exception", "traceback", "failed", "critical", "fatal" };

        // The log's lines that match the search and, with Errors only, that are errors. A traceback counts whole:
        // its indented lines and the line after them that names the exception.
        string FilteredLog()
        {
            var all = logRaw.ToString().Replace("\r\n", "\n");
            if (!LogFiltered) return all;
            var query = logSearch.Text;
            var kept = new StringBuilder();
            bool inTraceback = false;
            var lines = all.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (i == lines.Length - 1 && line.Length == 0) break;
                bool keep = true;
                if (errorsOnly.Checked)
                {
                    if (inTraceback)
                    {
                        inTraceback = line.StartsWith(" ") || line.StartsWith("\t");
                    }
                    else
                    {
                        keep = ErrorWords.Any(word => line.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
                        inTraceback = keep && line.IndexOf("Traceback", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
                if (keep && query.Length > 0 && line.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) keep = false;
                if (keep) kept.Append(line).Append('\n');
            }
            return kept.ToString();
        }

        // Draws the log with the search and Errors only applied, down to its end.
        void ShowLog()
        {
            var text = FilteredLog();
            var color = Theme.Text;
            if (text.Length == 0)
            {
                text = logRaw.Length > 0 ? "No matching lines." : "Nothing logged yet.";
                color = Theme.Dim;
            }
            logBox.ForeColor = color;
            logBox.Text = text.Replace("\n", "\r\n");
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }

        #endregion
    }
}

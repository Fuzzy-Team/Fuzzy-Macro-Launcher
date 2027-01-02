using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
// A window has a Launcher of its own.
using Engine = FuzzyMacroLauncher.Launcher;
using Path = System.IO.Path;

namespace FuzzyMacroLauncher
{
    class MainWindow : Window
    {
        Process remoteMonitor;
        readonly Launcher launcher = new Launcher();
        List<Instance> instances = new List<Instance>();
        // The newest commits on the macro's Linux branch, or null until they're read. The first is the newest version.
        List<Commit> commits;
        bool checking;
        readonly ListBox list = new ListBox { Background = Brushes.Transparent, Padding = new Thickness(0) };
        readonly FlatButton addButton = new FlatButton("", ButtonKind.Quiet, Icons.Plus) { Width = 36 };
        readonly FlatButton profilesButton = new FlatButton("Profiles", ButtonKind.Nav, Icons.Person);
        readonly FlatButton remoteButton = new FlatButton("Remote Access", ButtonKind.Nav, Icons.Globe);
        readonly FlatButton settingsButton = new FlatButton("Settings", ButtonKind.Nav, Icons.Settings);
        // Offered when a newer launcher is out. Once its update is in, closing doesn't ask.
        readonly FlatButton launcherButton = new FlatButton("Update Launcher", ButtonKind.Primary) { LabelSize = 12.5, Margin = new Thickness(0, 0, 0, 8), IsVisible = false };
        LauncherRelease launcherUpdate;
        bool updatingLauncher, checkingLauncher;
        // The instance's side of the window, and the pages that take its place.
        readonly DockPanel main = new DockPanel { Margin = new Thickness(44, 40, 44, 24) };
        readonly ProfilesPage profilesPage;
        readonly SettingsPage settingsPage;
        readonly RemotePage remotePage;

        readonly TextBlock title = Look.Label("", 29, FontWeight.SemiBold), subtitle = Look.Label("", 14, FontWeight.Normal, Look.Dim);
        readonly FlatButton moreButton = new FlatButton("", ButtonKind.Quiet, Icons.More) { Width = 38 };
        // Offered when the Linux branch has a newer commit than the instance's.
        readonly FlatButton updateButton = new FlatButton("Update", ButtonKind.Primary) { Height = 28, LabelSize = 12.5 };
        readonly FlatButton changeButton = new FlatButton("Change Version", ButtonKind.Quiet) { Height = 28, LabelSize = 12.5 };
        readonly FlatButton play = new FlatButton("Launch", ButtonKind.Primary) { Width = 220, Height = 54, LabelSize = 17 };
        readonly Ellipse dot = new Ellipse { Width = 10, Height = 10, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock state = Look.Label("", 15, FontWeight.Medium), detail = Look.Label("", 12, FontWeight.Normal, Look.Dim);
        readonly HoneyBar progress = new HoneyBar { Margin = new Thickness(0, 8, 0, 0) };
        // The log, with a search and errors-only over it. logRaw is its text before they apply.
        readonly DockPanel logView = new DockPanel();
        readonly TextBox logSearch = new TextBox { PlaceholderText = "Search the log", FontSize = 12.5 };
        readonly CheckBox errorsOnly = new CheckBox { Content = "Errors only" };
        readonly SelectableTextBlock logText = new SelectableTextBlock { FontFamily = new FontFamily("monospace"), FontSize = 12.5, LineHeight = 18, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 8) };
        readonly ScrollViewer logScroller;
        readonly StringBuilder logRaw = new StringBuilder();
        // Copy, save, export and clear the log, which the macro writes even when it can't start.
        readonly List<FlatButton> logButtons = new List<FlatButton>();
        readonly FlatButton copyButton;
        string logFolder;
        long logOffset;

        readonly DispatcherTimer ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        bool busy;
        string busyMessage;
        // A note under the state, like "Stopped with an error", until the next launch.
        string notice;
        // The macro: started, then its window opened, then closing. Only one runs at a time. runningBirth tells it from a
        // later process with the same number, and recovered is set when an earlier launcher started it.
        Process running;
        string runningFolder, runningBirth;
        bool recovered, checkedRun;
        // Set when Keep Running started the macro, so systemd has to close it.
        bool kept, checkingKept;
        DateTime keptCheckedAt;
        // The last macro update asked for from the Remote dashboard: folder, state (updating, updated or failed) and
        // version. null when there's none.
        Dictionary<string, object> remoteUpdate;
        bool opened, closing, probing;
        // The macro's own run state, from a file it writes: 0 stopping, 1 starting, 2 running, 4 reconnecting,
        // 6 paused, 3 ready. -1 until it writes one.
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
        // Why the next run starts and how the running one was asked to close, for the run history. null is you.
        string startReason, stopReason;
        // The running macro's CPU and memory, measured every 2 seconds, and its recent history for Export Debug.
        UsageMeter meter;
        string usageText, usageFolder;
        readonly List<string> usageRows = new List<string>();
        DateTime usageCheckedAt;
        bool measuring;
        // When updates were last looked for. The launcher stays open for schedules, so it looks again now and then.
        DateTime updatesCheckedAt = DateTime.UtcNow;
        readonly TrayIcon tray = new TrayIcon();
        string trayShown;
        // Takes the links other launchers forward, and the link that opened this one.
        Program.Listener listener;
        readonly string startLink;
        bool quitting, reloading;
        // What the instance list was last drawn from.
        string listShown;

        public MainWindow(string link)
        {
            startLink = link;
            Title = "Fuzzy Macro Launcher";
            Width = 960;
            Height = 660;
            MinWidth = 840;
            MinHeight = 560;
            Background = Look.Background;
            Foreground = Look.Text;
            FontFamily = Look.Poppins;
            FontSize = 13;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            using (var icon = typeof(MainWindow).Assembly.GetManifestResourceStream("icon.png")) Icon = tray.Icon = new WindowIcon(new Bitmap(icon));
            tray.Clicked += (s, e) => ShowLauncher();

            // The sidebar: the instances, then the pages.
            Look.Tip(addButton, "New Instance or Add Existing");
            addButton.Click += (s, e) =>
            {
                var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
                menu.Items.Add(Look.Item("New Instance…", NewInstance));
                menu.Items.Add(Look.Item("Add Existing…", AddExisting));
                menu.Items.Add(Look.Item("Restore a Backup…", RestoreBackup));
                menu.ShowAt(addButton);
            };
            profilesButton.Click += (s, e) => ShowPage(profilesPage);
            remoteButton.Click += (s, e) => ShowPage(remotePage);
            settingsButton.Click += (s, e) => ShowPage(settingsPage);
            launcherButton.Click += (s, e) => UpdateLauncher();
            list.ItemsPanel = new FuncTemplate<Panel>(() => new StackPanel());
            list.ItemTemplate = new FuncDataTemplate<Instance>((instance, scope) => InstanceRow(instance));
            list.SelectionChanged += (s, e) => { if (!reloading) SelectionChanged(); };
            // A click on an instance shows it, even the one already selected.
            list.AddHandler(PointerPressedEvent, (s, e) =>
            {
                var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true);
                if (item == null) return;
                if (e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) ShowInstances();
            }, RoutingStrategies.Tunnel);
            list.ContextRequested += (s, e) =>
            {
                var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true);
                if (item == null) return;
                e.Handled = true;
                list.SelectedItem = item.DataContext;
                ShowInstanceMenu(item, true);
            };
            var heading = new DockPanel { Margin = new Thickness(8, 0, 0, 8) };
            Dock(heading, addButton, Avalonia.Controls.Dock.Right);
            heading.Children.Add(Look.Label("Instances", 12, FontWeight.Medium, Look.Dim));
            var sidebar = new DockPanel { Margin = new Thickness(12, 14, 12, 16) };
            Dock(sidebar, heading, Avalonia.Controls.Dock.Top);
            Dock(sidebar, new StackPanel { Spacing = 2, Margin = new Thickness(0, 14, 0, 0), Children = { launcherButton, profilesButton, remoteButton, settingsButton } }, Avalonia.Controls.Dock.Bottom);
            sidebar.Children.Add(list);

            // Who it is: the name, with More beside it for the rest of what it can do.
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            Look.Tip(moreButton, "More");
            moreButton.Click += (s, e) => ShowInstanceMenu(moreButton, false);
            var titleRow = new DockPanel();
            Dock(titleRow, moreButton, Avalonia.Controls.Dock.Right);
            titleRow.Children.Add(title);

            // Its version, with the update when there is one, and Change Version.
            subtitle.TextWrapping = TextWrapping.Wrap;
            updateButton.Click += (s, e) => UpdateInstance();
            changeButton.Click += (s, e) => ChangeVersion();
            var subtitleRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), LineSpacing = 6 };
            subtitle.Margin = new Thickness(0, 0, 14, 0);
            updateButton.Margin = new Thickness(0, 0, 10, 0);
            subtitleRow.Children.AddRange(new Control[] { subtitle, updateButton, changeButton });

            // What it's doing: the launch button and the state of the macro. While the launcher works, the state shows
            // that work and its progress instead.
            play.Click += (s, e) => Play();
            state.TextTrimming = TextTrimming.CharacterEllipsis;
            detail.TextWrapping = TextWrapping.Wrap;
            var stateRow = new DockPanel();
            Dock(stateRow, dot, Avalonia.Controls.Dock.Left);
            stateRow.Children.Add(state);
            var playRow = new DockPanel { Margin = new Thickness(0, 22, 0, 22) };
            Dock(playRow, play, Avalonia.Controls.Dock.Left);
            playRow.Children.Add(new StackPanel { Margin = new Thickness(20, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { stateRow, detail, progress } });

            // Its log, filling the rest.
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
            copyButton = AddLogButton(tools, Icons.Copy, "Copy Log", ButtonKind.Quiet, CopyLog);
            AddLogButton(tools, Icons.Save, "Save Log…", ButtonKind.Quiet, SaveLog);
            AddLogButton(tools, Icons.Package, "Export Debug…", ButtonKind.Quiet, ExportDebug);
            AddLogButton(tools, Icons.Trash, "Clear Log", ButtonKind.Danger, ClearLog);
            logSearch.TextChanged += (s, e) => ShowLog(true);
            errorsOnly.IsCheckedChanged += (s, e) => ShowLog(true);
            var logHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var logLabel = Look.Label("Log", 12, FontWeight.Medium, Look.Dim);
            logLabel.Margin = new Thickness(0, 0, 16, 0);
            errorsOnly.Margin = new Thickness(14, 0, 0, 0);
            Dock(logHeader, logLabel, Avalonia.Controls.Dock.Left);
            Dock(logHeader, tools, Avalonia.Controls.Dock.Right);
            Dock(logHeader, errorsOnly, Avalonia.Controls.Dock.Right);
            logHeader.Children.Add(logSearch);
            logScroller = new ScrollViewer { Content = logText };
            Dock(logView, logHeader, Avalonia.Controls.Dock.Top);
            logView.Children.Add(new Border { Background = Look.Surface, BorderBrush = Look.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = logScroller });

            Dock(main, titleRow, Avalonia.Controls.Dock.Top);
            Dock(main, subtitleRow, Avalonia.Controls.Dock.Top);
            Dock(main, playRow, Avalonia.Controls.Dock.Top);
            main.Children.Add(logView);

            profilesPage = new ProfilesPage(launcher)
            {
                IsVisible = false, ExportFrom = ExportProfiles, ImportInto = ImportProfiles, DeleteProfile = DeleteProfileFrom, RunningFolder = () => runningFolder,
            };
            settingsPage = new SettingsPage(launcher) { IsVisible = false, CheckForUpdates = CheckUpdates, TrayOn = () => TrayOn, ToggleTray = ToggleTray };
            remotePage = new RemotePage(launcher) { IsVisible = false, Pair = PairRemote };
            var window = new Grid { ColumnDefinitions = new ColumnDefinitions("250,1,*") };
            var side = new Border { Background = Look.Surface, Child = sidebar };
            var divider = new Border { Background = Look.Border };
            var pages = new Panel { Children = { main, profilesPage, settingsPage, remotePage } };
            Grid.SetColumn(divider, 1);
            Grid.SetColumn(pages, 2);
            window.Children.AddRange(new Control[] { side, divider, pages });
            Content = window;

            // Follows the log as the macro writes it, and notices when the macro's window opens.
            ticker.Tick += (s, e) =>
            {
                PollLog();
                ProbeWindow();
                ReadMacroState();
                MeasureUsage();
                if (running != null && recovered && MacroProcess.Birth(running.Id) != runningBirth) MacroEnded(running);
                if ((DateTime.UtcNow - keptCheckedAt).TotalSeconds >= 2) FindKept();
                RunSchedules();
                ShareUpdates();
                if ((DateTime.UtcNow - updatesCheckedAt).TotalHours > 6)
                {
                    updatesCheckedAt = DateTime.UtcNow;
                    CheckForUpdates();
                    CheckLauncher();
                }
            };

            object selected;
            Reload(launcher.Settings().TryGetValue("selected", out selected) ? selected as string : null);
            PollLog();
        }

        // Shows the window, unless the launcher opened at login to stay in the background, and starts its work.
        public void Begin(bool atLogin)
        {
            if (!atLogin || !launcher.BoolSetting("stayOpen", false)) Show();
            UpdateTray();
            // These name where the launcher is, which changes if it moves.
            Task.Run(Engine.RegisterLinks);
            Task.Run(Engine.RemoveOldLauncher);
            try
            {
                if (launcher.OpensAtLogin) launcher.OpensAtLogin = true;
                listener = new Program.Listener(launcher.Root, message => Dispatcher.UIThread.Post(() => Forwarded(message)));
            }
            // A socket's path can only be about 100 characters long.
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is System.Net.Sockets.SocketException)
            {
                SetStatus("Links can't reach the launcher: " + e.Message);
            }
            // A launch from a link or at sign-in has something else to do, so it doesn't ask.
            FindExisting(startLink == null && !atLogin);
            CheckForUpdates();
            CheckLauncher();
            ticker.Start();
            if (startLink != null) OpenLink(startLink);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            ticker.Stop();
            listener?.Dispose();
            tray.Dispose();
        }

        static void Dock(DockPanel panel, Control control, Dock side)
        {
            DockPanel.SetDock(control, side);
            panel.Children.Add(control);
        }

        FlatButton AddLogButton(Panel row, string icon, string tip, ButtonKind kind, Action action)
        {
            var button = new FlatButton("", kind, icon) { Width = 36 };
            button.Click += (s, e) => action();
            Look.Tip(button, tip);
            row.Children.Add(button);
            logButtons.Add(button);
            return button;
        }

        // Opens a folder or a web address the way the desktop does.
        public static void OpenPath(string path)
        {
            try { Process.Start(new ProcessStartInfo("xdg-open", new[] { path }) { UseShellExecute = false }); }
            catch (Win32Exception) { }
        }

        async Task<bool> CopyText(string text)
        {
            try
            {
                await Clipboard.SetTextAsync(text);
                return true;
            }
            catch (Exception e)
            {
                await Dialogs.Tell(this, "Couldn't copy it", e.Message);
                return false;
            }
        }

        // Where to save a file, or null when cancelled.
        async Task<string> PickSave(string name, string kind, string extension)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = name,
                DefaultExtension = extension,
                FileTypeChoices = new[] { new FilePickerFileType(kind) { Patterns = new[] { "*." + extension } } },
            });
            return file?.TryGetLocalPath();
        }

        async Task<string> PickZip(string heading)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = heading,
                FileTypeFilter = new[] { new FilePickerFileType("Zip file") { Patterns = new[] { "*.zip" } } },
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }

        Instance Selected { get { return list.SelectedItem as Instance; } }

        // Whether the selected instance is the one running.
        bool SelectedRuns { get { return running != null && Selected != null && runningFolder == Selected.Folder; } }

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

        #region The running macro of an earlier launcher

        string RunPath { get { return Path.Combine(launcher.Root, "running.json"); } }

        void SaveRun(Process process, string folder)
        {
            try
            {
                if (process == null) File.Delete(RunPath);
                else File.WriteAllText(RunPath, Json.Write(new Dictionary<string, object> { { "process", process.Id }, { "birth", runningBirth }, { "folder", folder } }));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                if (process != null) SetStatus("Could not save the running instance for recovery.");
            }
        }

        void RecoverRun()
        {
            if (checkedRun || instances.Count == 0) return;
            checkedRun = true;
            if (!File.Exists(RunPath)) return;
            try
            {
                var saved = (Dictionary<string, object>)Json.Read(File.ReadAllText(RunPath));
                int id = Convert.ToInt32(saved["process"]);
                var birth = saved["birth"] as string;
                var instance = InstanceIn(saved["folder"] as string);
                if (birth == null || instance == null || MacroProcess.Birth(id) != birth) return;
                Follow(Process.GetProcessById(id), birth, instance);
            }
            catch (Exception) { notice = "Could not reconnect to Macro. Check the running instance before launching."; }
        }

        // Follows a macro this launcher didn't start itself.
        void Follow(Process process, string birth, Instance instance)
        {
            running = process;
            runningBirth = birth;
            recovered = true;
            runningFolder = instance.Folder;
            stateFile = instance.StatePath;
            opened = true;
            macroState = -1;
            TrackUsage(instance);
        }

        // Finds a macro that Keep Running started, at sign-in or after a crash.
        async void FindKept()
        {
            keptCheckedAt = DateTime.UtcNow;
            if (running != null || busy || checkingKept) return;
            var on = instances.Where(KeepRunning.IsOn).ToList();
            if (on.Count == 0) return;
            checkingKept = true;
            var found = await Task.Run(() => on.Select(i => (i.Folder, Id: KeepRunning.ProcessOf(i))).FirstOrDefault(each => each.Id > 1));
            checkingKept = false;
            var instance = found.Folder != null ? InstanceIn(found.Folder) : null;
            var birth = instance != null ? MacroProcess.Birth(found.Id) : null;
            if (running != null || busy || birth == null || !KeepRunning.IsOn(instance)) return;
            try { Follow(Process.GetProcessById(found.Id), birth, instance); }
            catch (ArgumentException) { return; }
            kept = true;
            notice = null;
            launcher.BeginKeptRun(instance, birth);
            RefreshView();
        }

        // Its files can't change while it runs, or while Keep Running could start it halfway through.
        bool CanChange(Instance instance) { return !SelectedRuns && !KeepRunning.IsOn(instance); }

        #endregion

        #region Showing it

        Control InstanceRow(Instance instance)
        {
            if (instance == null) return null;
            var chosen = Selected != null && Selected.Folder == instance.Folder && main.IsVisible;
            var name = Look.Label(instance.Name, 14, FontWeight.Medium, chosen ? Look.Honey : Look.Text);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var version = Look.Label((instance.Version ?? "Files missing") + (running != null && runningFolder == instance.Folder ? " · " + RunWord() : ""), 12, FontWeight.Normal, Look.Dim);
            return new StackPanel { Children = { name, version } };
        }

        void Reload(string folder)
        {
            instances = launcher.Instances();
            RecoverRun();
            var before = Selected != null ? Selected.Folder : null;
            Refill(folder);
            if ((Selected != null ? Selected.Folder : null) != before) SelectionChanged();
            else RefreshView();
        }

        // Draws the instance list again when a row changed, keeping folder selected.
        void Refill(string folder)
        {
            var shown = string.Join("\n", instances.Select(i => string.Join("\t", i.Folder, i.Name, i.Version, i.ScheduleStart, i.ScheduleStop, i.ScheduleUpdate)))
                + "\n" + (InstanceIn(folder) ?? instances.FirstOrDefault())?.Folder + "\n" + runningFolder + "\n" + (running != null ? RunWord() : "") + "\n" + main.IsVisible;
            if (shown == listShown) return;
            listShown = shown;
            bool focused = list.IsKeyboardFocusWithin;
            reloading = true;
            list.ItemsSource = null;
            list.ItemsSource = instances;
            list.SelectedItem = InstanceIn(folder) ?? instances.FirstOrDefault();
            reloading = false;
            // The arrow keys go on from the new row.
            if (focused) Dispatcher.UIThread.Post(() => { if (list.SelectedItem != null) list.ContainerFromItem(list.SelectedItem)?.Focus(); });
        }

        void RefreshView()
        {
            var instance = Selected;
            bool ready = instance != null, isRunning = SelectedRuns;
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
                subtitle.Text = version == null ? "Files missing" : "Version " + version + (commit != null ? ", commit " + commit.Substring(0, 7) : "");
            }
            moreButton.IsVisible = changeButton.IsVisible = logView.IsVisible = ready;
            // With no instances, the Launch button makes one.
            play.Label = !ready ? "New Instance" : isRunning ? "Close" : "Launch";
            play.Stop = isRunning;
            // Launching another instance while one runs asks to close it, so only a closing macro blocks it.
            play.IsEnabled = !busy && (!ready || !closing);
            changeButton.IsEnabled = ready && !busy && CanChange(instance);
            moreButton.IsEnabled = ready && !busy;
            launcherButton.IsVisible = launcherUpdate != null;
            if (launcherUpdate != null) launcherButton.Label = "Update Launcher to " + launcherUpdate.Version;
            launcherButton.IsEnabled = !busy;
            foreach (var button in logButtons) button.IsEnabled = ready && !busy;
            var update = ready ? UpdateFor(instance) : null;
            updateButton.IsVisible = update != null;
            if (update != null) updateButton.Label = "Update to " + update.Short;
            updateButton.IsEnabled = changeButton.IsEnabled;
            addButton.IsEnabled = !busy;
            profilesButton.Selected = profilesPage.IsVisible;
            remoteButton.Selected = remotePage.IsVisible;
            settingsButton.Selected = settingsPage.IsVisible;
            remotePage.CanPair = instances.Count > 0 && !busy;
            profilesPage.Busy = settingsPage.Busy = busy;
            list.IsEnabled = !busy;
            list.Classes.Set("away", !main.IsVisible);
            Refill(instance != null ? instance.Folder : null);
            ShowState();
            UpdateTray();
        }

        // The state beside the Launch button: the run state of the macro, or the launcher's own work.
        void ShowState()
        {
            var instance = Selected;
            bool shown = instance != null || busy;
            state.IsVisible = shown;
            progress.IsVisible = busy;
            dot.IsVisible = shown && !busy;
            string text = notice;
            if (busy)
            {
                state.Text = busyMessage ?? "";
                text = null;
            }
            else if (SelectedRuns)
            {
                state.Text = RunWord();
                dot.Fill = RunSettled() ? Look.Live : Look.Honey;
                if (!opened && !closing) text = "Waiting for its window to open.";
                else if (string.IsNullOrEmpty(text) && usageText != null && !closing) text = usageText;
            }
            else
            {
                state.Text = "Not running";
                dot.Fill = Look.Idle;
                var other = running != null ? InstanceIn(runningFolder) : null;
                var otherState = RunWord().ToLowerInvariant();
                if (otherState == "opened") otherState = "open";
                if (string.IsNullOrEmpty(text) && other != null) text = "“" + other.Name + "” is " + otherState + ".";
                if (string.IsNullOrEmpty(text) && instance != null && instance.ScheduleStart != null)
                {
                    text = "Runs every day from " + instance.ScheduleStart + " to " + instance.ScheduleStop + (instance.ScheduleUpdate ? ", and updates first" : "") + ".";
                }
            }
            detail.Text = text ?? "";
            detail.IsVisible = !string.IsNullOrEmpty(text);
        }

        void SetStatus(string message)
        {
            notice = message;
            if (profilesPage.IsVisible && message != null) profilesPage.Note = message;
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

        void ShowPage(Control page)
        {
            if (page == profilesPage && !profilesPage.IsVisible)
            {
                profilesPage.Note = null;
                profilesPage.Reload();
            }
            if (page == settingsPage) settingsPage.Reload();
            if (page == remotePage) remotePage.Reload();
            foreach (var each in new Control[] { main, profilesPage, settingsPage, remotePage }) each.IsVisible = each == page;
            RefreshView();
        }

        // Back to the selected instance from another page.
        void ShowInstances()
        {
            if (!main.IsVisible) ShowPage(main);
        }

        // Everything else the instance can do. Items that change it are off while it runs.
        void ShowInstanceMenu(Control at, bool atPointer)
        {
            var instance = Selected;
            if (instance == null || busy) return;
            bool idle = !SelectedRuns, changes = CanChange(instance);
            var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            menu.Items.Add(Look.Item("Open Folder", () => OpenPath(instance.MacroPath)));
            menu.Items.Add(Look.Item("Health Check…", HealthCheck));
            menu.Items.Add(Look.Item("Run History…", RunHistory));
            menu.Items.Add(Look.Item("Schedule…", ScheduleInstance));
            var keep = Look.Item("Keep Running", KeepInstanceRunning);
            keep.ToggleType = MenuItemToggleType.CheckBox;
            keep.IsChecked = KeepRunning.IsOn(instance);
            menu.Items.Add(keep);
            menu.Items.Add(Look.Item("Copy Start Link", CopyStartLink));
            menu.Items.Add(new Separator());
            menu.Items.Add(Look.Item("Change Version…", ChangeVersion, changes));
            var previous = launcher.PreviousVersionOf(instance);
            if (previous != null) menu.Items.Add(Look.Item("Go Back to " + previous + "…", GoBack, changes));
            menu.Items.Add(Look.Item("Repair…", Repair, changes));
            menu.Items.Add(Look.Item("Duplicate", DuplicateInstance, idle));
            menu.Items.Add(Look.Item("Back Up…", BackUp));
            menu.Items.Add(new Separator());
            menu.Items.Add(Look.Item("Rename…", RenameInstance, idle));
            // An instance for a copy the user already had only forgets it; the files stay.
            menu.Items.Add(Look.Item(instance.ExternalPath != null ? "Remove…" : "Delete…", DeleteInstance, idle));
            menu.ShowAt(at, atPointer);
        }

        #endregion

        #region Background work

        // Runs work off the UI thread with the window locked, showing its progress. Returns whether it worked.
        async Task<bool> Work(Action<Progress> work)
        {
            busy = true;
            busyMessage = "Working…";
            progress.Marquee = true;
            RefreshView();
            Exception error = null;
            Progress report = (fraction, message) => Dispatcher.UIThread.Post(() =>
            {
                if (!busy) return;
                progress.Marquee = fraction < 0;
                progress.Value = fraction;
                busyMessage = message;
                ShowState();
            });
            await Task.Run(() =>
            {
                try { work(report); }
                catch (Exception e) { error = e; }
            });
            busy = false;
            progress.Marquee = false;
            SetStatus(null);
            Reload(Selected != null ? Selected.Folder : null);
            if (error != null) await Dialogs.Tell(this, "Something went wrong", error.Message);
            return error == null;
        }

        #endregion

        #region Versions

        // The commit to update the instance to, or null when it has the newest. A copy whose commit isn't known gets the
        // newest too, unless it's a Git checkout, which its owner updates.
        static Commit UpdateFor(Instance instance, List<Commit> commits)
        {
            if (commits == null || commits.Count == 0 || instance.Version == null) return null;
            var current = instance.Commit;
            if (current == null ? Path.Exists(Path.Combine(instance.MacroPath, ".git")) : commits[0].Sha.StartsWith(current, StringComparison.OrdinalIgnoreCase)) return null;
            return commits[0];
        }

        Commit UpdateFor(Instance instance) { return UpdateFor(instance, commits); }

        // Looks for new commits quietly. Offline just means no update shows.
        async void CheckForUpdates()
        {
            if (checking) return;
            checking = true;
            var found = await Task.Run(() =>
            {
                try { return launcher.Commits(); }
                catch (Exception) { return null; }
            });
            checking = false;
            if (found != null && found.Count > 0) commits = found;
            RefreshView();
            NotifyUpdates();
        }

        // Reads the Linux branch again, saying what went wrong when it can't.
        async Task<bool> LoadCommits()
        {
            List<Commit> found = null;
            bool ok = await Work(report =>
            {
                report(-1, "Checking for versions");
                found = launcher.Commits();
                if (found.Count == 0) throw new LauncherException("The Linux branch has no versions yet.");
            });
            if (ok) commits = found;
            return ok;
        }

        // Asks which commit of the Linux branch to install, and for a name for a new instance. Returns the commit's id, or
        // null when cancelled.
        async Task<(string Sha, string Name)> PickVersion(string heading, string button, Instance instance, string name)
        {
            var dialog = new Dialog(heading, button, "Cancel");
            var nameBox = new TextBox { Text = name };
            if (name != null)
            {
                dialog.Body.Children.Add(Look.Label("Name"));
                dialog.Body.Children.Add(nameBox);
            }
            var current = instance != null ? instance.Commit : null;
            var versions = new ComboBox { ItemsSource = commits, HorizontalAlignment = HorizontalAlignment.Stretch };
            var hash = new TextBox { PlaceholderText = "Commit hash, or pick one above" };
            versions.SelectionChanged += (s, e) =>
            {
                if (versions.SelectedItem is Commit) hash.Text = ((Commit)versions.SelectedItem).Sha;
            };
            hash.TextChanged += (s, e) => dialog.Main.IsEnabled = Regex.IsMatch((hash.Text ?? "").Trim(), "^[0-9a-fA-F]{7,40}$");
            versions.SelectedItem = current == null ? commits[0] : commits.FirstOrDefault(c => c.Sha.StartsWith(current, StringComparison.OrdinalIgnoreCase));
            if (versions.SelectedItem == null) hash.Text = current;
            dialog.Body.Children.Add(Look.Label("Version, newest first"));
            dialog.Body.Children.Add(versions);
            dialog.Body.Children.Add(hash);
            dialog.Body.Children.Add(Look.Paragraph("The Linux version comes from its own branch, not from releases, so it can be unfinished. Your profiles and patterns are kept.", Look.Dim, 12));
            if (await dialog.Ask(this) != 0) return (null, null);
            var chosen = (nameBox.Text ?? "").Trim();
            return (hash.Text.Trim().ToLowerInvariant(), chosen.Length > 0 ? chosen : "Fuzzy Macro");
        }

        async void ChangeVersion()
        {
            var instance = Selected;
            if (!await LoadCommits()) return;
            var choice = await PickVersion("Change the version of “" + instance.Name + "”", "Install", instance, null);
            if (choice.Sha == null) return;
            if (await Work(report => launcher.InstallCommit(choice.Sha, instance, report))) SetStatus("Installed commit " + choice.Sha.Substring(0, 7) + ".");
        }

        async void UpdateInstance()
        {
            var instance = Selected;
            var update = UpdateFor(instance);
            if (update == null) return;
            var current = instance.Commit;
            // Everything listed above the instance's commit is newer. When it's too far back to be listed, that's all of them.
            var newer = commits.TakeWhile(c => current != null && !c.Sha.StartsWith(current, StringComparison.OrdinalIgnoreCase)).Select(c => "• " + c.Summary);
            var details = string.Join("\n", newer);
            if (await Dialogs.Choose(this, "Update “" + instance.Name + "” to " + update.Short + "?",
                "It's on " + instance.Version + (current != null ? ", commit " + current.Substring(0, 7) : "") + " now. Your profiles and patterns are kept."
                + (details.Length > 0 ? "\n\nWhat's new:" : ""), details, "Update", "Cancel") != 0) return;
            if (await Work(report => launcher.InstallCommit(update.Sha, instance, report))) SetStatus("Updated to " + update.Short + ".");
        }

        // fuzzylauncher://update-macro?folder=, from the Remote dashboard. It installs the instance's newest version without
        // asking and leaves the macro closed. The dashboard shows how it went.
        async void UpdateMacroFromLink(string folder)
        {
            var instance = InstanceIn(folder);
            // A second request while one is installing leaves the first one's progress alone.
            if (instance == null || remoteUpdate != null && (string)remoteUpdate["state"] == "updating") return;
            if (running != null || busy || KeepRunning.IsOn(instance))
            {
                SetRemoteUpdate(folder, "failed", "");
                SetStatus("“" + instance.Name + "” can update once Macro is closed.");
                return;
            }
            // A restart that was waiting after a crash would open the macro again.
            restartToken++;
            var offered = UpdateFor(instance);
            SetRemoteUpdate(folder, "updating", offered != null ? offered.Short : "");
            List<Commit> found = null;
            string updated = null, failed = null;
            await Work(report =>
            {
                report(-1, "Checking for updates");
                try
                {
                    found = launcher.Commits();
                    var update = UpdateFor(instance, found);
                    if (update != null) launcher.InstallCommit(update.Sha, instance, report);
                    var commit = instance.Commit;
                    updated = update != null ? update.Short : commit != null ? commit.Substring(0, 7) : instance.Version;
                    if (updated == null) failed = "Something went wrong.";
                }
                catch (Exception e) { failed = e.Message; }
            });
            if (found != null && found.Count > 0) commits = found;
            SetRemoteUpdate(folder, updated != null ? "updated" : "failed", updated ?? "");
            RefreshView();
            if (updated != null) SetStatus("“" + instance.Name + "” is on " + updated + ".");
            else Notify("“" + instance.Name + "” couldn't update", failed);
        }

        void SetRemoteUpdate(string folder, string state, string version)
        {
            remoteUpdate = new Dictionary<string, object> { { "folder", folder }, { "state", state }, { "version", version } };
        }

        // Tells the Remote bridge which instances have a newer version and how the last update from the dashboard went.
        void ShareUpdates()
        {
            if (running != null) remoteUpdate = null;
            var updates = new Dictionary<string, object>();
            foreach (var instance in instances)
            {
                var update = UpdateFor(instance);
                if (update != null && !KeepRunning.IsOn(instance)) updates[instance.Folder] = update.Short;
            }
            launcher.ShareUpdates(updates, remoteUpdate ?? new Dictionary<string, object>());
        }

        #endregion

        #region The launcher's own updates

        // Looks for a newer launcher. At startup it's quiet; from the button it says what it found.
        async void CheckLauncher(bool announce = false)
        {
            if (checkingLauncher) return;
            checkingLauncher = true;
            var problem = await FindLauncher();
            NotifyUpdates();
            if (!announce) return;
            if (launcherUpdate != null) UpdateLauncher();
            else await Dialogs.Tell(this, problem != null ? "Couldn't check for updates" : "The launcher is up to date", problem ?? "You have version " + Engine.LauncherVersion);
        }

        // Fills in launcherUpdate. Returns what went wrong, or null.
        async Task<string> FindLauncher()
        {
            string problem = null;
            var found = await Task.Run(() =>
            {
                try { return launcher.CheckLauncher(); }
                catch (Exception e)
                {
                    problem = e.Message;
                    return null;
                }
            });
            checkingLauncher = false;
            if (found != null) launcherUpdate = found;
            RefreshView();
            return problem;
        }

        void CheckUpdates()
        {
            CheckForUpdates();
            CheckLauncher(true);
        }

        // fuzzylauncher://update-launcher, from the Remote dashboard. It installs the newest release without asking,
        // and only while no macro runs, since the launcher restarts.
        async void UpdateLauncherFromLink()
        {
            if (running != null || busy || checkingLauncher)
            {
                SetStatus("The launcher can update once Macro is closed.");
                return;
            }
            checkingLauncher = true;
            var problem = await FindLauncher();
            if (launcherUpdate == null) SetStatus(problem ?? "The launcher is up to date.");
            else if (running == null && !busy) UpdateLauncher(false);
        }

        async void UpdateLauncher(bool confirm = true)
        {
            var update = launcherUpdate;
            if (update == null || busy) return;
            var notes = update.Notes.Trim();
            if (Engine.SystemPackage)
            {
                // Installing a system package needs a password, so the user does it.
                var question = "It's on " + Engine.LauncherVersion + " now. You installed it as a package, so download the new one and install it the same way.";
                if (!confirm) SetStatus("Launcher " + update.Version + " is out. Install its package from the release page.");
                else if (await Dialogs.Choose(this, "Launcher " + update.Version + " is out", question + (notes.Length > 0 ? "\n\nWhat's new:" : ""), notes, "Open Download Page", "Cancel") == 0)
                    OpenPath(update.Page);
                return;
            }
            if (confirm && await Dialogs.Choose(this, "Update the launcher to " + update.Version + "?",
                "It's on " + Engine.LauncherVersion + " now. The launcher restarts when the update is in." + (notes.Length > 0 ? "\n\nWhat's new:" : ""),
                notes, "Update", "Cancel") != 0) return;
            if (!await Work(report => launcher.InstallLauncher(update, report))) return;
            try { Engine.Reopen(); }
            catch (Win32Exception e)
            {
                await Dialogs.Tell(this, "The launcher couldn't restart", e.Message);
                return;
            }
            updatingLauncher = true;
            Close();
        }

        #endregion

        #region Launching

        async void Play()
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
            startReason = null;
            if (running != null) await CloseRunning("Close and Launch", "Only one Fuzzy Macro can run at a time.", () => Launch(instance, false, false));
            else Launch(instance, false, false);
        }

        // Asks to close the macro that's running, then runs then once it has.
        async Task CloseRunning(string button, string reason, Action then)
        {
            var other = InstanceIn(runningFolder);
            if (await Dialogs.Choose(this, "Close “" + (other != null ? other.Name : "Fuzzy Macro") + "”?", reason, null, button, "Cancel") != 0) return;
            if (running == null) then();
            else StopMacro(then);
        }

        // The macro can't press keys until its installer has allowed it, which needs a password. Returns whether to go on.
        async Task<bool> CheckInput(Instance instance)
        {
            if (Engine.InputAllowed || !Engine.RunsOnLinux(instance.MacroPath)) return true;
            var answer = await Dialogs.Choose(this, "Set up keyboard and mouse control?",
                "Fuzzy Macro needs permission to press keys, move the mouse and read your keyboard for hotkeys. Setup opens a terminal, installs the system "
                + "packages it needs and asks for your password.\n\nEvery program you run gets this permission too. To take it back, delete "
                + "/etc/udev/rules.d/70-fuzzy-macro.rules and /etc/modules-load.d/fuzzy-macro.conf, then restart.",
                null, "Set Up", "Launch Anyway", "Cancel");
            if (answer != 0) return answer == 1;
            if (Engine.OpenSetup(instance)) SetStatus("Finish setup in the terminal, then click Launch.");
            else
            {
                var command = "bash '" + Path.Combine(instance.MacroPath, Engine.InstallerName).Replace("'", "'\\''") + "'";
                if (await Dialogs.Choose(this, "Run setup in a terminal", "The launcher couldn't find a terminal to open. Run this in one, then click Launch:", command, "Copy Command", "Done") == 0)
                    await CopyText(command);
            }
            return false;
        }

        // autostart has the macro start once it's open, instead of waiting for Start. Unattended launches come from a
        // schedule, a restart or a link, with nobody to ask, so a problem is a notification.
        async void Launch(Instance instance, bool autostart, bool unattended)
        {
            int token = ++restartToken;
            if (!unattended && !await CheckInput(instance)) return;
            // Something else may have started while the question was open.
            if (busy || running != null || token != restartToken) return;
            string python = null;
            bool sync = profilesPage.SyncsAutomatically;
            // One that crashed may be waiting for systemd to start it again, beside this one.
            var on = instances.Where(KeepRunning.IsOn).ToList();
            var work = Work(report =>
            {
                foreach (var each in on) KeepRunning.Stop(each);
                if (sync) launcher.SyncProfiles(null);
                python = launcher.PythonFor(instance, false, report);
            });
            bool ok = await work;
            if (ok) Start(instance, python, autostart, unattended);
            else if (unattended) Notify("“" + instance.Name + "” didn't start", "The launcher shows what went wrong.");
        }

        // What the macro prints goes to the instance's log, which the launcher shows. setsid gives the macro a process
        // group of its own, so it keeps running when the launcher closes and its windows can be found afterwards.
        async void Start(Instance instance, string python, bool autostart, bool unattended)
        {
            var windowRoot = Path.Combine(launcher.Root, "window");
            var launcherWindow = launcher.BoolSetting("launcherWindow", false);
            Process process;
            string problem;
            try
            {
                if (launcherWindow)
                {
                    Directory.CreateDirectory(windowRoot);
                    foreach (var name in new[] { "launch.py", "window.js", "icon.png" })
                    {
                        using (var source = typeof(MainWindow).Assembly.GetManifestResourceStream(name))
                        using (var output = File.Create(Path.Combine(windowRoot, name))) source.CopyTo(output);
                    }
                }
                // An empty log for the macro to add to. The state file is the previous run's.
                File.WriteAllBytes(instance.LogPath, new byte[0]);
                File.Delete(instance.StatePath);
                var bridge = launcherWindow ? "import os; runpy.run_path(os.path.join(os.environ['FUZZY_WINDOW_ROOT'],'launch.py')); " : "";
                var code = "import importlib.util,runpy; " + bridge
                    + "importlib.util.find_spec('fuzzy_remote') and __import__('fuzzy_remote').attach(); runpy.run_path('main.py',run_name='__main__')";
                // -s leaves out packages the user installed for their own Python.
                var info = new ProcessStartInfo("setsid", new[] { "bash", "-c", "exec \"$1\" -s -c \"$2\" >> \"$3\" 2>&1 < /dev/null", "bash", python, code, instance.LogPath })
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.Combine(instance.MacroPath, "src"),
                };
                info.Environment["PYTHONUNBUFFERED"] = "1";
                info.Environment["PYTHONIOENCODING"] = "utf-8";
                info.Environment["FUZZY_RUN_STATE_FILE"] = instance.StatePath;
                // The macro ends with MissingLibraries instead of opening its installer where nobody can see it.
                info.Environment["FUZZY_DEFER_INSTALL"] = "1";
                if (autostart) info.Environment["FUZZY_AUTOSTART"] = "1";
                if (launcherWindow) info.Environment["FUZZY_WINDOW_ROOT"] = windowRoot;
                // Python built elsewhere can look for certificates where this system doesn't keep them.
                var certificates = Directory.GetDirectories(Path.Combine(Engine.EnvironmentPath, "lib"), "python3.*")
                    .Select(folder => Path.Combine(folder, "site-packages", "certifi", "cacert.pem")).FirstOrDefault(File.Exists);
                if (certificates != null) info.Environment["SSL_CERT_FILE"] = certificates;
                process = Process.Start(info);
                problem = null;
            }
            catch (Exception e)
            {
                process = null;
                problem = e.Message;
            }
            if (process == null)
            {
                if (unattended) Notify("“" + instance.Name + "” didn't start", problem);
                await Dialogs.Tell(this, "Fuzzy Macro couldn't start", problem);
                return;
            }
            running = process;
            recovered = false;
            runningBirth = MacroProcess.Birth(process.Id);
            runningFolder = instance.Folder;
            SaveRun(process, instance.Folder);
            launcher.BeginRun(instance, startReason);
            startReason = null;
            stateFile = instance.StatePath;
            opened = closing = false;
            macroState = -1;
            notice = null;
            TrackUsage(instance);
            Reload(instance.Folder);
            await process.WaitForExitAsync();
            MacroEnded(process);
        }

        const int MissingLibraries = 78;

        // Asks the macro to close, which lets go of its keys and sends its session report first. run_macro.sh gives it the
        // same 45 seconds before it's ended. then runs once it has closed.
        async void StopMacro(Action then, string reason = null)
        {
            if (closing || running == null) return;
            restartToken++;
            var process = running;
            var birth = runningBirth;
            if (recovered && MacroProcess.Birth(process.Id) != birth) return;
            if (kept)
            {
                closing = true;
                afterClose = then;
                stopReason = reason;
                RefreshView();
                var instance = InstanceIn(runningFolder);
                try { await Task.Run(() => KeepRunning.Stop(instance)); }
                catch (LauncherException e)
                {
                    if (running != process) return;
                    closing = false;
                    afterClose = null;
                    stopReason = null;
                    RefreshView();
                    await Dialogs.Tell(this, "Couldn't close Fuzzy Macro", e.Message);
                }
                return;
            }
            if (!MacroProcess.Stop(process.Id))
            {
                if (running != process || MacroProcess.Birth(process.Id) == null) return;
                await Dialogs.Tell(this, "Fuzzy Macro couldn't be closed", "The system didn't let the launcher close it.");
                return;
            }
            closing = true;
            afterClose = then;
            stopReason = reason;
            RefreshView();
            await Task.Delay(TimeSpan.FromSeconds(45));
            if (running == process && MacroProcess.Birth(process.Id) == birth) await Task.Run(() => MacroProcess.End(process.Id));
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
            // How a macro from an earlier launcher ended isn't known.
            int code = recovered ? 0 : process.ExitCode;
            int group = process.Id;
            Task.Run(() => MacroProcess.CloseWindows(group));
            recovered = kept = false;
            SaveRun(null, null);
            running = null;
            runningFolder = runningBirth = null;
            opened = closing = false;
            macroState = -1;
            usageText = null;
            bool clean = wasClosing || code == 0;
            notice = clean ? null : "Stopped with an error. The log shows what happened.";
            if (!clean && code == MissingLibraries)
            {
                Engine.ForgetLibraries();
                notice = "Some of the macro's libraries are missing. Click Launch to install them again.";
            }
            if (instance != null) launcher.EndRun(instance, !clean ? "error" : wasClosing ? (why ?? "closed") : "exited");
            if (!clean && instance != null) Crashed(instance, wasOpened, wasRunning);
            Reload(Selected != null ? Selected.Folder : null);
            if (profilesPage.SyncsAutomatically)
            {
                Task.Run(() =>
                {
                    try { launcher.SyncProfiles(null); }
                    catch (Exception) { }
                });
            }
            var then = afterClose;
            afterClose = null;
            if (then != null) then();
        }

        // The macro has its window open once a browser connects to it. Until then it's still launching.
        async void ProbeWindow()
        {
            if (running == null || opened || closing || probing) return;
            var process = running;
            probing = true;
            bool open = await Task.Run(() =>
            {
                try { return MacroProcess.IsOpen(process.Id); }
                catch (Exception) { return false; }
            });
            probing = false;
            if (!open || process != running || closing) return;
            opened = true;
            RefreshView();
        }

        // Follows the run state the macro writes to its file.
        void ReadMacroState()
        {
            if (running == null || !opened || closing) return;
            int value = -1;
            try { if (!int.TryParse(File.ReadAllText(stateFile).Trim(), out value)) value = -1; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (value == macroState) return;
            macroState = value;
            RefreshView();
        }

        // Starts the macro again after it stopped with an error, up to 3 times an hour, when Settings allows it.
        void Crashed(Instance instance, bool wasOpened, bool wasRunning)
        {
            var heading = "“" + instance.Name + "” stopped with an error";
            crashes.RemoveAll(time => time < DateTime.UtcNow.AddHours(-1));
            if (!launcher.BoolSetting("restartOnCrash", true) || !wasOpened)
            {
                Notify(heading, "The log shows what happened.");
                return;
            }
            if (crashes.Count >= 3)
            {
                notice = "Stopped with an error 3 times in an hour, so it wasn't started again. The log shows what happened.";
                Notify(heading, "It stopped 3 times in an hour, so it wasn't started again.");
                return;
            }
            crashes.Add(DateTime.UtcNow);
            notice = "Stopped with an error. Starting it again in 10 seconds.";
            Notify(heading, "Starting it again in 10 seconds.");
            int token = ++restartToken;
            DispatcherTimer.RunOnce(() =>
            {
                if (token != restartToken || running != null || busy) return;
                var again = InstanceIn(instance.Folder);
                startReason = "restart";
                if (again != null) Launch(again, wasRunning, true);
            }, TimeSpan.FromSeconds(10));
        }

        void TrackUsage(Instance instance)
        {
            usageText = null;
            meter = new UsageMeter();
            if (usageFolder != instance.Folder) usageRows.Clear();
            usageFolder = instance.Folder;
        }

        // Measures the running macro every 2 seconds, keeping the last hour.
        async void MeasureUsage()
        {
            if (running == null || !opened || closing || measuring || (DateTime.UtcNow - usageCheckedAt).TotalSeconds < 2) return;
            var process = running;
            var counter = meter;
            measuring = true;
            usageCheckedAt = DateTime.UtcNow;
            double cpu = 0, memory = 0;
            bool ok = await Task.Run(() =>
            {
                try { return counter.Measure(process.Id, out cpu, out memory); }
                catch (Exception) { return false; }
            });
            measuring = false;
            if (!ok || process != running) return;
            var megabytes = memory / 1048576;
            usageText = string.Format(CultureInfo.InvariantCulture, "CPU {0:0}% · Memory {1:0} MB", cpu, megabytes);
            usageRows.Add(string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd HH:mm:ss},{1:0.0},{2:0}\n", DateTime.Now, cpu, megabytes));
            if (usageRows.Count > 1800) usageRows.RemoveAt(0);
            ShowState();
        }

        #endregion

        #region Instances

        async void NewInstance()
        {
            if (!await LoadCommits()) return;
            var choice = await PickVersion("New Instance", "Create", null, instances.Count > 0 ? "Fuzzy Macro " + (instances.Count + 1) : "Fuzzy Macro");
            if (choice.Sha == null) return;
            Instance instance;
            try { instance = launcher.CreateInstance(choice.Name); }
            catch (Exception e)
            {
                await Dialogs.Tell(this, "Couldn't create the instance", e.Message);
                return;
            }
            ShowInstances();
            Reload(instance.Folder);
            bool ok = await Work(report =>
            {
                try { launcher.InstallCommit(choice.Sha, instance, report); }
                catch
                {
                    // Nothing of the user's is in a new instance yet, so a failed one is removed.
                    if (Directory.Exists(instance.Path)) Directory.Delete(instance.Path, true);
                    throw;
                }
            });
            if (ok) SetStatus("Installed commit " + choice.Sha.Substring(0, 7) + ".");
        }

        // Fuzzy Macro folders already on this computer show up on their own, once each.
        async void FindExisting(bool offer)
        {
            var found = await Task.Run(() =>
            {
                try { return launcher.FindInstallations(); }
                catch (Exception) { return new List<string>(); }
            });
            if (found.Count == 0)
            {
                if (offer) OfferInstall();
                return;
            }
            FinishSetup();
            var added = launcher.AdoptInstallations(found);
            Reload(Selected != null ? Selected.Folder : added[0].Folder);
            SetStatus(added.Count == 1 ? "Found a Fuzzy Macro on this computer and added it." : "Found " + added.Count + " copies of Fuzzy Macro on this computer and added them.");
        }

        // Asks once, on the first run, when there's no Fuzzy Macro on this computer to add.
        async void OfferInstall()
        {
            // Not over another dialog, or while something else is going on. The next start asks instead.
            if (busy || !IsVisible || OwnedWindows.Count > 0 || launcher.BoolSetting("setupDone", false)) return;
            FinishSetup();
            if (launcher.Instances().Count > 0) return;
            if (await Dialogs.Choose(this, "Install Fuzzy Macro?", "The launcher didn't find Fuzzy Macro on this computer. It can install it, or you can choose Not Now and use Add Existing for a copy you already have.",
                null, "Install", "Not Now") == 0) NewInstance();
        }

        void FinishSetup()
        {
            if (!launcher.BoolSetting("setupDone", false)) launcher.SetBoolSetting("setupDone", true);
        }

        async void AddExisting()
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose the Fuzzy Macro folder you already have." });
            var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            if (path == null) return;
            try
            {
                var instance = launcher.AddInstallation(path);
                ShowInstances();
                Reload(instance.Folder);
            }
            catch (LauncherException e) { await Dialogs.Tell(this, "Couldn't add that folder", e.Message); }
        }

        // A copy of the instance with its profiles and settings, to try another version beside it.
        async void DuplicateInstance()
        {
            var instance = Selected;
            Instance copy = null;
            if (!await Work(report =>
            {
                report(-1, "Duplicating");
                copy = launcher.DuplicateInstance(instance);
            })) return;
            Reload(copy.Folder);
            SetStatus("Made “" + copy.Name + "”.");
        }

        async void RenameInstance()
        {
            var instance = Selected;
            var dialog = new Dialog("Rename Instance", "Rename", "Cancel");
            var box = new TextBox { Text = instance.Name };
            dialog.Body.Children.Add(box);
            dialog.Opened += (s, e) =>
            {
                box.Focus();
                box.SelectAll();
            };
            if (await dialog.Ask(this) != 0 || (box.Text ?? "").Trim().Length == 0) return;
            launcher.Rename(instance, box.Text.Trim());
            Reload(instance.Folder);
        }

        async void DeleteInstance()
        {
            var instance = Selected;
            bool external = instance.ExternalPath != null;
            if (await Dialogs.Choose(this, (external ? "Remove “" : "Delete “") + instance.Name + "”?",
                external ? "The launcher stops listing it. Your Fuzzy Macro folder stays where it is." : "Its files, profiles and settings move to the Trash.",
                null, external ? "Remove" : "Delete", "Cancel") != 0) return;
            try { launcher.Recycle(instance); }
            catch (Exception e) { await Dialogs.Tell(this, "Couldn't delete the instance", e.Message); }
            Reload(null);
        }

        // systemd starts the macro at sign-in and again a minute after it crashes, until this is turned off.
        async void KeepInstanceRunning()
        {
            var instance = Selected;
            if (KeepRunning.IsOn(instance))
            {
                if (await Dialogs.Choose(this, "Stop Keeping “" + instance.Name + "” Running?",
                    "Fuzzy Macro no longer starts when you sign in or after it crashes. The copy Keep Running started closes now.",
                    null, "Stop Keeping It Running", "Cancel") != 0) return;
                await Work(report =>
                {
                    report(-1, "Turning Keep Running off");
                    KeepRunning.TurnOff(instance);
                });
                return;
            }
            if (await Dialogs.Choose(this, "Keep “" + instance.Name + "” Running?",
                "Fuzzy Macro starts now, when you sign in, and again a minute after it crashes. A normal close, such as Discord's /close, "
                + "is not undone; the macro then starts again at your next sign-in.\n\nAny Fuzzy Macro that is already running closes first. "
                + "Turn this off again to stop it.", null, "Keep It Running", "Cancel") != 0) return;
            Action turnOn = async () => await Work(report =>
            {
                // run_macro.sh can't install the libraries, so without them systemd would only try again each minute.
                launcher.PythonFor(instance, false, report);
                report(-1, "Turning Keep Running on");
                KeepRunning.TurnOn(instance);
            });
            // Closing waits for one that's already closing, so it can't also turn this on.
            if (closing) SetStatus("Wait for Fuzzy Macro to close, then turn on Keep Running.");
            else if (running != null) StopMacro(turnOn);
            else turnOn();
        }

        // Two repairs: the instance's own files, or the Python environment all instances share.
        async void Repair()
        {
            var instance = Selected;
            // Keep Running could start a macro while the environment is being replaced.
            bool kept = instances.Any(KeepRunning.IsOn);
            var choice = await Dialogs.Choose(this, "Repair “" + instance.Name + "”",
                "Repair Install puts this version's files back, the way an update does. Your profiles and patterns are kept.\n\n"
                + "Repair Environment replaces fuzzy-macro-env in your home folder, the Python environment every copy of Fuzzy Macro uses. "
                + "The old one goes to the Trash." + (kept ? "\n\nTurn off Keep Running for all instances before repairing the shared environment." : ""),
                null, kept ? new[] { "Repair Install", "Cancel" } : new[] { "Repair Install", "Repair Environment", "Cancel" });
            if (choice == 0) RepairInstall(instance);
            else if (kept) return;
            else if (choice == 1 && running != null)
            {
                await CloseRunning("Close and Repair", "Every copy of Fuzzy Macro uses the Python environment Repair Environment replaces.", () => RepairEnvironment(instance));
            }
            else if (choice == 1) RepairEnvironment(instance);
        }

        // A copy whose commit isn't known, or that isn't the Linux version, gets the newest one.
        async void RepairInstall(Instance instance)
        {
            var commit = Engine.RunsOnLinux(instance.MacroPath) || instance.Version == null ? instance.Commit : null;
            string installed = commit;
            if (await Work(report =>
            {
                if (installed == null) installed = launcher.Commits()[0].Sha;
                launcher.InstallCommit(installed, instance, report);
            })) SetStatus(commit != null ? "Install repaired." : "Install repaired with the newest version, commit " + installed.Substring(0, 7) + ".");
        }

        async void RepairEnvironment(Instance instance)
        {
            if (await Work(report => launcher.PythonFor(instance, true, report))) SetStatus("Environment repaired.");
        }

        async void HealthCheck()
        {
            var instance = Selected;
            List<Check> checks = null;
            if (!await Work(report =>
            {
                report(-1, "Checking");
                checks = launcher.HealthCheck(instance);
            })) return;
            var lines = checks.Select(c => (c.Ok ? "OK" : "Problem") + "  " + c.Name + ": " + c.Detail);
            if (await Dialogs.Choose(this, checks.All(c => c.Ok) ? "Everything looks good" : "Something needs attention", string.Join("\n", lines), null, "Copy Report", "Done") != 0) return;
            if (await CopyText(launcher.Report(instance, checks, running != null && runningFolder == instance.Folder)))
                SetStatus("Copied a report with your versions and the health check. Paste it into a support message.");
        }

        async void RunHistory()
        {
            var instance = Selected;
            var runs = launcher.Runs(instance);
            bool isRunning = running != null && runningFolder == instance.Folder;
            var heading = "Run history for “" + instance.Name + "”";
            if (runs.Count == 0)
            {
                await Dialogs.Choose(this, heading, "Nothing has run yet. Each run is listed here with when it started, how long it ran and how it ended.", null, "Done");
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
                blocks.Add(string.Join("\n", Engine.RunLines(run, current)));
            }
            long minutes = seconds / 60;
            var summary = "Last 7 days: " + count + " run" + (count == 1 ? "" : "s") + ", " + minutes / 60 + "h " + minutes % 60 + "m running"
                + (errors > 0 ? ", " + errors + " stopped with an error" : "") + ".";
            await Dialogs.Choose(this, heading, summary, string.Join("\n\n", blocks), "Done");
        }

        async void GoBack()
        {
            var instance = Selected;
            var previous = launcher.PreviousVersionOf(instance);
            if (previous == null) return;
            if (await Dialogs.Choose(this, "Go back to " + previous + "?",
                "“" + instance.Name + "” is on " + instance.Version + (instance.Commit != null ? ", commit " + instance.Commit.Substring(0, 7) : "")
                + " now. Your profiles and patterns are kept, and you can come back the same way.", null, "Go Back", "Cancel") != 0) return;
            if (await Work(report => launcher.GoBack(instance, report))) SetStatus("Went back to " + previous + ".");
        }

        // A file name from the instance's name, which can hold a slash.
        static string FileSafe(string name)
        {
            return name.Replace("/", "");
        }

        async void BackUp()
        {
            var instance = Selected;
            var path = await PickSave(FileSafe(instance.Name) + " backup " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".zip", "Zip file", "zip");
            if (path == null || !await Work(report =>
            {
                report(-1, "Backing up");
                launcher.BackUp(instance, path);
            })) return;
            SetStatus("Saved the backup.");
        }

        async void RestoreBackup()
        {
            var zip = await PickZip("Choose a backup of Fuzzy Macro. It becomes a new instance.");
            if (zip == null) return;
            Instance restored = null;
            ShowInstances();
            if (!await Work(report =>
            {
                report(-1, "Restoring the backup");
                restored = launcher.RestoreBackup(zip);
            })) return;
            Reload(restored.Folder);
            SetStatus("Made “" + restored.Name + "” from the backup.");
        }

        #endregion

        #region Profiles

        async void DeleteProfileFrom(string name, Instance instance)
        {
            if (running != null && runningFolder == instance.Folder)
            {
                await Dialogs.Tell(this, "Close the macro first", "“" + instance.Name + "” is running, so its profiles are in use.");
                return;
            }
            if (await Dialogs.Choose(this, "Delete “" + name + "” from “" + instance.Name + "”?",
                "The profile moves to the Trash, and this instance stops sharing it. Other instances keep their copies.", null, "Delete", "Cancel") != 0) return;
            try { launcher.DeleteProfile(name, instance); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                await Dialogs.Tell(this, "Couldn't delete the profile", e.Message);
                return;
            }
            profilesPage.Note = "Deleted “" + name + "” from “" + instance.Name + "”.";
            profilesPage.Reload();
        }

        async void ExportProfiles(Instance instance)
        {
            var path = await PickSave(FileSafe(instance.Name) + " profiles.zip", "Zip file", "zip");
            if (path != null && await Work(report =>
            {
                report(-1, "Exporting profiles");
                launcher.ExportProfiles(instance, path);
            })) SetStatus("Saved the profiles.");
        }

        async void ImportProfiles(Instance instance)
        {
            var zip = await PickZip("Choose a zip of profiles");
            if (zip == null) return;
            string unpacked = null;
            if (!await Work(report =>
            {
                report(-1, "Reading the profiles");
                unpacked = launcher.UnpackProfiles(zip);
            })) return;
            var names = launcher.ProfileNames(unpacked);
            var existing = names.Where(name => launcher.HasProfile(instance, name)).ToList();
            if (existing.Count > 0 && await Dialogs.Choose(this, existing.Count == 1 ? "Replace 1 profile?" : "Replace " + existing.Count + " profiles?",
                string.Join(", ", existing) + (existing.Count == 1 ? " already exists in “" : " already exist in “") + instance.Name + "”. The old ones move to the Trash.",
                null, "Replace", "Cancel") != 0)
            {
                Directory.Delete(unpacked, true);
                return;
            }
            if (!await Work(report =>
            {
                report(-1, "Importing profiles");
                try { launcher.ImportProfiles(unpacked, instance); }
                finally { Directory.Delete(unpacked, true); }
            })) return;
            SetStatus(names.Count == 1 ? "Imported 1 profile." : "Imported " + names.Count + " profiles.");
            profilesPage.Reload();
        }

        #endregion

        #region Remote

        async void PairRemote()
        {
            var instance = Selected ?? instances.FirstOrDefault();
            if (instance == null) return;
            var dialog = new Dialog("Pair this computer", "Pair", "Cancel");
            dialog.Body.Children.Add(Look.Paragraph("Sign in and choose Pair computer. Only use a code from your own dashboard. Every instance on this computer will appear on the dashboard. "
                + "Pairing again replaces this computer’s previous key."));
            var open = new FlatButton("Open Dashboard", ButtonKind.Quiet) { HorizontalAlignment = HorizontalAlignment.Left };
            open.Click += (s, e) => RemotePage.OpenDashboard();
            dialog.Body.Children.Add(open);
            dialog.Body.Children.Add(Look.Label("Pairing code, 32 characters"));
            var code = new TextBox { PasswordChar = '•' };
            dialog.Body.Children.Add(code);
            dialog.Main.IsEnabled = false;
            code.TextChanged += (s, e) => dialog.Main.IsEnabled = (code.Text ?? "").Trim().Length == 32;
            dialog.Opened += (s, e) => code.Focus();
            if (await dialog.Ask(this) != 0) return;
            var payload = Json.Write(new Dictionary<string, object> { { "code", code.Text.Trim() } });
            if (await Work(report =>
            {
                var python = launcher.PythonFor(instance, false, report);
                report(-1, "Pairing Remote…");
                var info = new ProcessStartInfo(python, new[] { "-I", "-m", "fuzzy_remote", "--launcher-pair", Path.Combine(launcher.Root, "instances") })
                {
                    UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                };
                using (var process = Process.Start(info))
                {
                    process.StandardInput.Write(payload);
                    process.StandardInput.Close();
                    var message = process.StandardOutput.ReadToEnd().Trim();
                    process.WaitForExit();
                    if (process.ExitCode != 0) throw new LauncherException(message.Length > 0 ? message : "Could not pair Remote. Check that your desktop's keyring is unlocked and try again.");
                }
            })) remotePage.Note = "Computer paired. Its instances appear on the dashboard.";
        }

        void WatchRemote()
        {
            if (remoteMonitor != null && !remoteMonitor.HasExited) return;
            // Remote installs into the same environment, so it waits until the macro's libraries are in.
            if (busy || !File.Exists(Engine.PythonPath) || !File.Exists(Engine.InstalledPath)) return;
            try
            {
                remoteMonitor = Process.Start(new ProcessStartInfo(Engine.PythonPath, new[]
                {
                    "-I", Path.Combine(AppContext.BaseDirectory, "remote", "fuzzy_remote.py"), Path.Combine(launcher.Root, "instances"), "--monitor", Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                }) { UseShellExecute = false });
            }
            catch (Win32Exception) { }
        }

        #endregion

        #region Running without the window

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);
            if (quitting || updatingLauncher || e.CloseReason == WindowCloseReason.OSShutdown || e.CloseReason == WindowCloseReason.ApplicationShutdown) return;
            if (launcher.BoolSetting("stayOpen", false))
            {
                e.Cancel = true;
                Hide();
                UpdateTray();
            }
            else if (running != null)
            {
                e.Cancel = true;
                Quit();
            }
        }

        async void Quit()
        {
            if (running != null && await Dialogs.Choose(this, "Fuzzy Macro is still running", "Fuzzy Macro keeps running after the launcher closes.", null, "Close Launcher", "Cancel") != 0) return;
            quitting = true;
            Close();
        }

        bool TrayOn { get { return launcher.BoolSetting("menuBar", true); } }

        void ToggleTray()
        {
            launcher.SetBoolSetting("menuBar", !TrayOn);
            UpdateTray();
            if (settingsPage.IsVisible) settingsPage.Reload();
        }

        // The tray's tooltip and menu: the status, Launch or Close for each instance, and the launcher itself.
        void UpdateTray()
        {
            tray.IsVisible = TrayOn || !IsVisible;
            var current = running != null ? InstanceIn(runningFolder) : null;
            var status = running != null ? (current != null ? current.Name : "Fuzzy Macro") + " — " + RunWord() : "Nothing running";
            // The menu is only built again when something in it changed, so it doesn't close while it's open.
            var shown = status + "\n" + string.Join("\n", instances.Select(i => i.Folder + "\t" + i.Name));
            if (shown == trayShown) return;
            trayShown = shown;
            tray.ToolTipText = "Fuzzy Macro Launcher: " + (running != null ? RunWord() : "Idle");
            var menu = new NativeMenu();
            menu.Items.Add(new NativeMenuItem(status) { IsEnabled = false });
            menu.Items.Add(new NativeMenuItemSeparator());
            foreach (var instance in instances)
            {
                var folder = instance.Folder;
                AddTrayItem(menu, (running != null && runningFolder == folder ? "Close “" : "Launch “") + instance.Name + "”", () => MenuLaunch(folder));
            }
            if (instances.Count > 0) menu.Items.Add(new NativeMenuItemSeparator());
            AddTrayItem(menu, "Show Launcher", ShowLauncher);
            AddTrayItem(menu, "Quit Launcher", Quit);
            tray.Menu = menu;
        }

        static void AddTrayItem(NativeMenu menu, string text, Action action)
        {
            var item = new NativeMenuItem(text.Replace("_", "__"));
            item.Click += (s, e) => action();
            menu.Items.Add(item);
        }

        public void ShowLauncher()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            UpdateTray();
        }

        // Works like the Launch button. Anything it needs to ask shows the launcher.
        void MenuLaunch(string folder)
        {
            if (InstanceIn(folder) == null) return;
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
            Play();
        }

        // A notification, when Settings allows them. The window already says it while it's in front.
        void Notify(string heading, string body)
        {
            if (!launcher.BoolSetting("notifications", true) || IsActive) return;
            Task.Run(() => Engine.Output("notify-send", "--app-name=Fuzzy Macro Launcher", "--icon=" + Engine.IconName, "--", heading, body));
        }

        // Tells the user about each new version once.
        void NotifyUpdates()
        {
            var told = launcher.Notified();
            int before = told.Count;
            var behind = instances.Where(i => UpdateFor(i) != null).ToList();
            if (behind.Count > 0 && !told.Contains(commits[0].Short))
            {
                told.Add(commits[0].Short);
                Notify("A new Fuzzy Macro is out", "Update “" + behind[0].Name + "” from the launcher. " + commits[0].Summary);
            }
            var label = launcherUpdate != null ? "launcher " + launcherUpdate.Version : null;
            if (label != null && !told.Contains(label))
            {
                told.Add(label);
                Notify("Fuzzy Macro Launcher " + launcherUpdate.Version + " is out", "Update it from the launcher's sidebar.");
            }
            // Commits come often, so only the last ones are remembered.
            if (told.Count != before) launcher.SetNotified(told.Skip(told.Count - 20).ToList());
        }

        // Whether minute is inside a run from start to stop, which may go past midnight. All are like 23:00.
        static bool InSchedule(string minute, string start, string stop)
        {
            if (string.CompareOrdinal(start, stop) < 0) return string.CompareOrdinal(minute, start) >= 0 && string.CompareOrdinal(minute, stop) < 0;
            return string.CompareOrdinal(minute, start) >= 0 || string.CompareOrdinal(minute, stop) < 0;
        }

        // Starts and closes instances at their scheduled times. Opening the launcher during a scheduled run starts it.
        void RunSchedules()
        {
            WatchRemote();
            var minute = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (minute != scheduleMinute)
            {
                bool first = scheduleMinute == null;
                scheduleMinute = minute;
                scheduleDue = null;
                foreach (var instance in instances)
                {
                    if (instance.ScheduleStart == null) continue;
                    bool runs = running != null && runningFolder == instance.Folder;
                    if (runs && instance.ScheduleStop == minute) StopMacro(null, "schedule");
                    if (instance.ScheduleStart == minute || (first && InSchedule(minute, instance.ScheduleStart, instance.ScheduleStop))) scheduleDue = instance.Folder;
                }
            }
            // A busy launcher gets until the end of the minute.
            var due = scheduleDue != null ? InstanceIn(scheduleDue) : null;
            if (due == null || busy) return;
            scheduleDue = null;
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
            if (update && !KeepRunning.IsOn(instance)) UpdateThenLaunch(instance, autostart);
            else Launch(instance, autostart, true);
            return null;
        }

        // A scheduled start with Update before starting: installs the newest version, then launches. When it can't
        // update, it launches what's there, since a missed run costs more than an old version.
        async void UpdateThenLaunch(Instance instance, bool autostart)
        {
            string failed = null;
            List<Commit> found = null;
            await Work(report =>
            {
                report(-1, "Checking for updates");
                try { found = launcher.Commits(); }
                catch (Exception) { }
            });
            if (found != null && found.Count > 0) commits = found;
            var update = UpdateFor(instance);
            if (update != null)
            {
                await Work(report =>
                {
                    try { launcher.InstallCommit(update.Sha, instance, report); }
                    catch (Exception e) { failed = e.Message; }
                });
                if (failed == null) Notify("“" + instance.Name + "” updated to " + update.Short, "Starting it now.");
                else Notify("“" + instance.Name + "” couldn't update", failed + " Starting the version it has.");
            }
            Launch(instance, autostart, true);
        }

        async void ScheduleInstance()
        {
            var instance = Selected;
            var dialog = new Dialog("Schedule “" + instance.Name + "”", "Save", "Cancel");
            dialog.Body.Children.Add(Look.Paragraph("Fuzzy Macro starts at the first time and closes at the second, every day. The launcher has to be open, so turn on Open at startup in Settings "
                + "to keep the schedule after a restart. Update before starting installs the newest version first."));
            var on = new CheckBox { Content = "Run every day", IsChecked = instance.ScheduleStart != null };
            var start = Clock(instance.ScheduleStart ?? "23:00");
            var stop = Clock(instance.ScheduleStop ?? "07:00");
            var updateBox = new CheckBox { Content = "Update before starting", IsChecked = instance.ScheduleUpdate };
            dialog.Body.Children.Add(on);
            foreach (var row in new[] { ("Start at", start), ("Close at", stop) })
            {
                var label = Look.Label(row.Item1);
                label.Width = 80;
                dialog.Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { label, row.Item2 } });
            }
            dialog.Body.Children.Add(updateBox);
            if (await dialog.Ask(this) != 0) return;
            string from = Clock(start), to = Clock(stop);
            bool scheduled = on.IsChecked == true;
            if (scheduled && from == to)
            {
                await Dialogs.Tell(this, "Pick two different times", "The schedule needs a time to start and a different time to close.");
                return;
            }
            launcher.SetSchedule(instance, scheduled ? from : null, scheduled ? to : null, updateBox.IsChecked == true);
            Reload(instance.Folder);
        }

        static TimePicker Clock(string time)
        {
            TimeSpan value;
            return new TimePicker { ClockIdentifier = "24HourClock", SelectedTime = TimeSpan.TryParseExact(time, "hh\\:mm", CultureInfo.InvariantCulture, out value) ? value : TimeSpan.Zero };
        }

        static string Clock(TimePicker picker)
        {
            return (picker.SelectedTime ?? TimeSpan.Zero).ToString("hh\\:mm", CultureInfo.InvariantCulture);
        }

        // A link that starts the instance, for a shortcut or a script.
        async void CopyStartLink()
        {
            var instance = Selected;
            if (await CopyText("fuzzylauncher://start?instance=" + Uri.EscapeDataString(instance.Name)))
                SetStatus("Copied a link that starts “" + instance.Name + "”. Open it with xdg-open, from a shortcut or a script.");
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
            var values = new Dictionary<string, string>();
            foreach (var pair in url.Query.TrimStart('?').Split('&'))
            {
                var parts = pair.Split(new[] { '=' }, 2);
                if (parts.Length == 2) values[Uri.UnescapeDataString(parts[0])] = Uri.UnescapeDataString(parts[1]);
            }
            var action = url.Host.ToLowerInvariant();
            if (action == "close")
            {
                string folder;
                if (running != null && (!values.TryGetValue("folder", out folder) || folder == runningFolder)) StopMacro(null);
                return;
            }
            if (action == "update-launcher")
            {
                UpdateLauncherFromLink();
                return;
            }
            if (action == "update-macro")
            {
                string folder;
                if (values.TryGetValue("folder", out folder)) UpdateMacroFromLink(folder);
                return;
            }
            if (action != "launch" && action != "start") return;
            string name;
            values.TryGetValue("instance", out name);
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

        #region Log

        // The whole log file, not just the end the window shows.
        async void CopyLog()
        {
            long next;
            var path = Selected.LogPath;
            var text = File.Exists(path) ? Engine.ReadLog(path, 0, out next) : "";
            if (text.Length == 0)
            {
                await Dialogs.Tell(this, "Nothing to copy", "The log is empty. Launch Fuzzy Macro first.");
                return;
            }
            if (!await CopyText(text)) return;
            copyButton.Glyph = Icons.Check;
            DispatcherTimer.RunOnce(() => copyButton.Glyph = Icons.Copy, TimeSpan.FromSeconds(1.5));
        }

        async void SaveLog()
        {
            var instance = Selected;
            if (!File.Exists(instance.LogPath))
            {
                await Dialogs.Tell(this, "Nothing to save", "There's no log yet. Launch Fuzzy Macro first.");
                return;
            }
            var path = await PickSave(FileSafe(instance.Name) + " log.txt", "Text file", "txt");
            if (path == null) return;
            try
            {
                long next;
                File.WriteAllText(path, Engine.ReadLog(instance.LogPath, 0, out next), new UTF8Encoding(false));
            }
            catch (Exception e) { await Dialogs.Tell(this, "Couldn't save the log", e.Message); }
        }

        async void ClearLog()
        {
            var instance = Selected;
            if (await Dialogs.Choose(this, "Clear the log of “" + instance.Name + "”?", "This empties the log. Copy or save it first if you want to keep it.", null, "Clear", "Cancel") != 0) return;
            try { if (File.Exists(instance.LogPath)) Engine.ClearLog(instance.LogPath); }
            catch (Exception e) { await Dialogs.Tell(this, "Couldn't clear the log", e.Message); }
            PollLog();
        }

        // A zip for support with the profile, log and system info, which works even when the macro won't start.
        async void ExportDebug()
        {
            var instance = Selected;
            // The CPU and memory use of this instance's last run, when the launcher measured one.
            var usage = usageFolder == instance.Folder && usageRows.Count > 0 ? "time,cpu_percent,memory_mb\n" + string.Concat(usageRows) : null;
            var path = await PickSave("fuzzy_debug_" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ".zip", "Zip file", "zip");
            if (path != null && await Work(report =>
            {
                report(-1, "Exporting debug folder");
                launcher.ExportDebug(instance, path, usage);
            })) SetStatus("Saved the debug folder.");
        }

        // Shows what the macro has written to the selected instance's log: the end of it when the log is new or
        // was started over, and then only what's added.
        void PollLog()
        {
            var instance = Selected;
            if (instance == null) return;
            var file = new FileInfo(instance.LogPath);
            long size = file.Exists ? file.Length : 0;
            bool fresh = instance.Folder != logFolder || size < logOffset;
            if (!fresh && size == logOffset && logText.Text != null) return;
            var text = "";
            // Only the last 200 KB of a long log; the log is for what just happened.
            if (size > 0) text = Engine.ReadLog(instance.LogPath, fresh ? Math.Max(0, size - 200000) : logOffset, out logOffset);
            else logOffset = 0;
            logFolder = instance.Folder;
            if (fresh) logRaw.Clear();
            logRaw.Append(text);
            // Keep the view light: drop the oldest quarter once the log grows past 400K characters.
            if (logRaw.Length > 400000) logRaw.Remove(0, 100000);
            ShowLog(fresh);
        }

        static readonly string[] ErrorWords = { "error", "exception", "traceback", "failed", "critical", "fatal" };

        // The log's lines that match the search and, with Errors only, that are errors. A traceback counts whole:
        // its indented lines and the line after them that names the exception.
        string FilteredLog()
        {
            var all = logRaw.ToString().Replace("\r\n", "\n");
            var query = logSearch.Text ?? "";
            bool errors = errorsOnly.IsChecked == true;
            if (!errors && query.Length == 0) return all;
            var kept = new StringBuilder();
            bool inTraceback = false;
            var lines = all.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (i == lines.Length - 1 && line.Length == 0) break;
                bool keep = true;
                if (errors)
                {
                    if (inTraceback) inTraceback = line.StartsWith(" ") || line.StartsWith("\t");
                    else
                    {
                        keep = ErrorWords.Any(word => line.Contains(word, StringComparison.OrdinalIgnoreCase));
                        inTraceback = keep && line.Contains("Traceback", StringComparison.OrdinalIgnoreCase);
                    }
                }
                if (keep && query.Length > 0 && !line.Contains(query, StringComparison.OrdinalIgnoreCase)) keep = false;
                if (keep) kept.Append(line).Append('\n');
            }
            return kept.ToString();
        }

        // The whole view is laid out again for each new line, so it holds the end of the log. The search looks further back.
        const int ShownCharacters = 60000;

        // Draws the log with the search and Errors only applied. It follows the end, unless the user scrolled up.
        void ShowLog(bool toEnd)
        {
            var text = FilteredLog().TrimEnd('\n');
            if (text.Length > ShownCharacters) text = text.Substring(text.IndexOf('\n', text.Length - ShownCharacters) + 1);
            bool follow = toEnd || logScroller.Offset.Y >= logScroller.Extent.Height - logScroller.Viewport.Height - 24;
            logText.Foreground = text.Length == 0 ? Look.Dim : Look.Text;
            logText.Text = text.Length > 0 ? text : logRaw.Length > 0 ? "No matching lines." : "Nothing logged yet.";
            if (follow) Dispatcher.UIThread.Post(logScroller.ScrollToEnd, DispatcherPriority.Background);
        }

        #endregion
    }
}

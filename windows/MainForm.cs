using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace FuzzyMacroLauncher
{
    class MainForm : Form
    {
        readonly Launcher launcher = new Launcher();
        List<Instance> instances = new List<Instance>();
        List<Release> releases;
        readonly InstanceList list;
        readonly FlatButton newButton, addButton;
        FlatButton removeButton;
        readonly FlatButton play;
        readonly Panel playHolder;
        readonly Panel gridHolder;
        readonly Label title;
        readonly Label subtitle;
        readonly Label status;
        readonly HoneyBar progress;
        readonly List<Button> actions = new List<Button>();
        readonly Font nameFont = Theme.Type("Medium", 10.5f);
        readonly Font versionFont = Theme.Type("Regular", 9);
        bool busy;
        Process running;
        string runningFolder;

        public MainForm()
        {
            Text = "Fuzzy Macro Launcher";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = Theme.Type("Regular", 10);
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(900, 540);
            MinimumSize = new Size(820, 480);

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

            title = new Label
            {
                Dock = DockStyle.Top,
                Height = 48,
                Font = Theme.Type("SemiBold", 22),
                ForeColor = Theme.Text,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
            };
            subtitle = new Label
            {
                Dock = DockStyle.Top,
                Height = 30,
                ForeColor = Theme.Dim,
                Font = Theme.Type("Regular", 10.5f),
                TextAlign = ContentAlignment.TopLeft,
            };
            play = new FlatButton("Launch", ButtonKind.Primary) { Size = new Size(260, 54), Location = new Point(0, 32) };
            play.Click += (s, e) => Play();
            playHolder = new Panel { Dock = DockStyle.Top, Height = 100 };
            playHolder.Controls.Add(play);

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2 };
            for (int i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            for (int i = 0; i < 2; i++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            AddAction(grid, "Change Version…", ChangeVersion);
            AddAction(grid, "Repair", Repair);
            AddAction(grid, "Open Folder", () => Process.Start("explorer.exe", "\"" + Selected.MacroPath + "\""));
            AddAction(grid, "Rename…", RenameInstance);
            removeButton = AddAction(grid, "Delete…", DeleteInstance, ButtonKind.Danger);
            gridHolder = new Panel { Dock = DockStyle.Top, Height = 100 };
            gridHolder.Controls.Add(grid);

            progress = new HoneyBar { Dock = DockStyle.Bottom, Visible = false };
            status = new Label { Dock = DockStyle.Bottom, Height = 26, ForeColor = Theme.Dim, TextAlign = ContentAlignment.MiddleLeft };
            var footer = new Panel { Dock = DockStyle.Bottom, Height = 46 };
            footer.Controls.Add(progress);
            footer.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 10 });
            footer.Controls.Add(status);

            var main = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background, Padding = new Padding(44, 56, 44, 18) };
            main.Controls.Add(footer);
            main.Controls.Add(gridHolder);
            main.Controls.Add(playHolder);
            main.Controls.Add(subtitle);
            main.Controls.Add(title);
            Controls.Add(main);
            Controls.Add(divider);
            Controls.Add(sidebar);
            main.BringToFront();

            object selected;
            Reload(launcher.Settings().TryGetValue("selected", out selected) ? selected as string : null);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FindExisting();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(this);
        }

        FlatButton AddAction(TableLayoutPanel grid, string text, Action action, ButtonKind kind = ButtonKind.Quiet)
        {
            int n = actions.Count;
            var button = new FlatButton(text, kind) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, n % 3 == 2 ? 0 : 10, 10) };
            button.Click += (s, e) => action();
            grid.Controls.Add(button, n % 3, n / 3);
            actions.Add(button);
            return button;
        }

        Instance Selected
        {
            get { return list.SelectedIndex >= 0 && list.SelectedIndex < instances.Count ? instances[list.SelectedIndex] : null; }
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
            UpdateState();
        }

        void UpdateState()
        {
            var instance = Selected;
            bool isRunning = running != null && instance != null && runningFolder == instance.Folder;
            if (instance == null)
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
            // The empty-state text is long enough to wrap onto a second line.
            subtitle.Height = instance == null ? 56 : 30;
            playHolder.Visible = gridHolder.Visible = instance != null;
            play.Text = isRunning ? "Close" : "Launch";
            play.Stop = isRunning;
            play.Enabled = instance != null && !busy && (running == null || isRunning);
            foreach (var button in actions) button.Enabled = instance != null && !busy && !isRunning;
            newButton.Enabled = addButton.Enabled = !busy;
            // An instance for a copy the user already had only forgets it; the files stay.
            removeButton.Text = instance != null && instance.ExternalPath != null ? "Remove…" : "Delete…";
            list.Enabled = !busy;
            list.Invalidate();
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
            UpdateState();
        }

        void DrawInstance(object sender, DrawItemEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(Theme.Surface)) g.FillRectangle(brush, e.Bounds);
            if (e.Index < 0 || e.Index >= instances.Count) return;
            var instance = instances[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var version = instance.Version ?? "Files missing";
            if (running != null && runningFolder == instance.Folder) version += " · Running";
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
            UpdateState();
            Progress report = (fraction, message) => BeginInvoke((Action)(() => ShowProgress(fraction, message)));
            var thread = new Thread(() =>
            {
                Exception error = null;
                try { work(report); }
                catch (Exception e) { error = e; }
                BeginInvoke((Action)(() =>
                {
                    busy = false;
                    progress.Visible = false;
                    status.Text = "";
                    if (error != null) MessageBox.Show(this, error.Message, "Something went wrong", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    if (done != null) done(error == null);
                    Reload(Selected != null ? Selected.Folder : null);
                }));
            });
            thread.IsBackground = true;
            thread.Start();
        }

        void ShowProgress(double fraction, string message)
        {
            progress.Visible = true;
            progress.Marquee = fraction < 0;
            if (fraction >= 0) progress.Value = (int)(fraction * 100);
            status.Text = message;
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
                BeginInvoke((Action)(() =>
                {
                    var added = launcher.AdoptInstallations(found);
                    Reload(Selected != null ? Selected.Folder : added[0].Folder);
                    status.Text = added.Count == 1 ? "Found a Fuzzy Macro on this PC and added it."
                        : "Found " + added.Count + " copies of Fuzzy Macro on this PC and added them.";
                }));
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
            if (running != null)
            {
                StopMacro();
                return;
            }
            var instance = Selected;
            string python = null, addon = null;
            Work(report => python = launcher.PythonFor(instance, false, report, out addon), ok =>
            {
                if (ok) Start(instance, python, addon);
            });
        }

        // The macro needs administrator rights to read the screen and send input, so Windows asks once.
        // cmd keeps its window open when the macro fails, so the error stays readable.
        void Start(Instance instance, string python, string addon)
        {
            var src = Path.Combine(instance.MacroPath, "src");
            // An elevated start can't be given environment variables, so cmd sets PYTHONPATH.
            var setPath = addon != null ? "set \"PYTHONPATH=" + addon + "\" && " : "";
            // -s leaves out packages the user installed for their own Python.
            var info = new ProcessStartInfo("cmd.exe", "/c \"" + setPath + "cd /d \"" + src + "\" && \"" + python + "\" -s main.py || pause\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = src,
            };
            Process process;
            try
            {
                process = Process.Start(info);
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                status.Text = "Fuzzy Macro needs administrator access. Click Launch and choose Yes.";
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
            status.Text = "Fuzzy Macro is running.";
            Reload(instance.Folder);
            var waiter = new Thread(() =>
            {
                process.WaitForExit();
                BeginInvoke((Action)(() => MacroEnded(process)));
            });
            waiter.IsBackground = true;
            waiter.Start();
        }

        // The macro runs with administrator rights, so ending it takes an elevated taskkill and Windows asks again.
        void StopMacro()
        {
            try
            {
                Process.Start(new ProcessStartInfo("taskkill.exe", "/PID " + running.Id + " /T /F")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
                status.Text = "Closing Fuzzy Macro…";
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                status.Text = "Fuzzy Macro is still running. Click Close and choose Yes to end it.";
            }
            catch (Exception e)
            {
                MessageBox.Show(this, e.Message, "Fuzzy Macro couldn't be closed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void MacroEnded(Process process)
        {
            if (process != running) return;
            running = null;
            runningFolder = null;
            status.Text = "Fuzzy Macro closed.";
            Reload(Selected != null ? Selected.Folder : null);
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

        void Repair()
        {
            var instance = Selected;
            if (running != null)
            {
                MessageBox.Show(this, "Every copy of Fuzzy Macro uses the Python environment Repair replaces.", "Close Fuzzy Macro first",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var answer = MessageBox.Show(this, "Repair installs this version's files again and replaces fuzzy-macro-env in your user folder, the Python "
                + "environment every copy of Fuzzy Macro uses. The old one goes to the Recycle Bin. Your profiles and patterns are kept.",
                "Repair “" + instance.Name + "”?", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (answer != DialogResult.OK) return;
            Work(report =>
            {
                var version = instance.Version;
                if (version == null) throw new LauncherException("Can't tell which version this instance has. Use Change Version to install one.");
                launcher.InstallRelease(version, instance, report);
                string addon;
                launcher.PythonFor(instance, true, report, out addon);
            }, ok =>
            {
                if (ok) status.Text = "Repaired.";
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

        #endregion
    }
}

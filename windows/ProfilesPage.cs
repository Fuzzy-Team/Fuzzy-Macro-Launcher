using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace FuzzyMacroLauncher
{
    // The page for profiles: a grid of every profile against every instance, where each cell says how that
    // instance shares the profile with the others. It covers the instance's side of the window while it shows.
    class ProfilesPage : Panel
    {
        static readonly string[] Modes = { "both", "send", "receive" };
        const int DeleteItem = 4;

        readonly Launcher launcher;
        readonly Panel scroller;
        readonly Label empty, note;
        readonly CheckBox auto;
        readonly FlatButton syncButton;
        readonly ToolTip tips = new ToolTip();
        readonly List<FlatButton> backupButtons = new List<FlatButton>();
        List<Instance> instances = new List<Instance>();
        bool loading, busy;

        public Action Done;
        // Back up or restore one instance's profiles.
        public Action<Instance> ExportFrom, ImportInto;
        // Asks to move the profile to the Recycle Bin. The caller reloads the page afterwards.
        public Action<string, Instance> DeleteProfile;
        // The folder of the instance whose macro is running, which syncing leaves alone.
        public Func<string> RunningFolder;

        public ProfilesPage(Launcher launcher)
        {
            this.launcher = launcher;
            Dock = DockStyle.Fill;
            Visible = false;
            BackColor = Theme.Background;
            Padding = new Padding(44, 40, 44, 24);

            var title = new Label { Text = "Profiles", Dock = DockStyle.Top, Height = 52, Font = Theme.Type("SemiBold", 22), ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft };
            var intro = new Label
            {
                Text = "Choose how each instance shares each profile. Two-way sends its changes and takes the others'. Send only never takes changes in, "
                    + "and Receive only never sends its own. The newest copy of a file wins, and syncing works best between instances on the same version.",
                Dock = DockStyle.Top,
                Height = 78,
                ForeColor = Theme.Dim,
                Font = Theme.Type("Regular", 10),
            };

            scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface };
            empty = new Label
            {
                Text = "No profiles yet. Launch Fuzzy Macro once to create them.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Theme.Dim,
                BackColor = Theme.Surface,
                Visible = false,
            };
            var frame = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Border, Padding = new Padding(1) };
            frame.Controls.Add(empty);
            frame.Controls.Add(scroller);

            note = new Label { Dock = DockStyle.Bottom, Height = 34, ForeColor = Theme.Dim, Font = Theme.Type("Regular", 9.5f), TextAlign = ContentAlignment.MiddleLeft };

            auto = new CheckBox { Text = "Sync when a macro launches or closes", Dock = DockStyle.Fill, ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft };
            auto.CheckedChanged += (s, e) =>
            {
                if (loading) return;
                var settings = launcher.Settings();
                settings["autoSyncProfiles"] = auto.Checked;
                launcher.SaveSettings(settings);
            };
            syncButton = new FlatButton("Sync Now", ButtonKind.Quiet) { Dock = DockStyle.Right, Width = 120 };
            syncButton.Click += (s, e) => SyncNow();
            var done = new FlatButton("Done", ButtonKind.Primary) { Dock = DockStyle.Right, Width = 140 };
            done.Font = Theme.Type("SemiBold", 11);
            done.Click += (s, e) => { if (Done != null) Done(); };
            var bar = new Panel { Dock = DockStyle.Bottom, Height = 60, Padding = new Padding(0, 8, 0, 8) };
            bar.Controls.Add(auto);
            bar.Controls.Add(syncButton);
            bar.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 10 });
            bar.Controls.Add(done);

            Controls.Add(frame);
            Controls.Add(note);
            Controls.Add(bar);
            Controls.Add(intro);
            Controls.Add(title);
        }

        // Whether profiles sync when a macro launches and closes. On unless it's been turned off.
        public bool SyncsAutomatically
        {
            get
            {
                object value;
                return !(launcher.Settings().TryGetValue("autoSyncProfiles", out value) && value is bool && !(bool)value);
            }
        }

        // Locks the buttons while the launcher works.
        public bool Busy
        {
            set
            {
                busy = value;
                syncButton.Enabled = !value;
                foreach (var button in backupButtons) button.Enabled = !value;
            }
        }

        // A line under the grid, for what just happened.
        public string Note
        {
            set { note.Text = value ?? ""; }
        }

        // Reads the instances and their profiles again.
        public void Reload()
        {
            loading = true;
            auto.Checked = SyncsAutomatically;
            var old = scroller.Controls.Cast<Control>().ToList();
            scroller.Controls.Clear();
            foreach (var control in old) control.Dispose();
            backupButtons.Clear();

            instances = launcher.Instances().Where(i => Directory.Exists(i.MacroPath)).ToList();
            var has = instances.Select(i => new HashSet<string>(launcher.ProfileNamesFor(i))).ToList();
            var names = has.SelectMany(set => set).Distinct().OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
            empty.Visible = names.Count == 0;
            if (names.Count == 0)
            {
                loading = false;
                return;
            }

            var table = new TableLayoutPanel
            {
                AutoSize = true,
                ColumnCount = instances.Count + 1,
                RowCount = names.Count + 1,
                Padding = new Padding(18, 12, 18, 12),
                BackColor = Theme.Surface,
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
            foreach (var instance in instances) table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
            for (int row = 0; row <= names.Count; row++) table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var dim = new List<Label>();
            var headerLabel = new Label { Text = "Profile", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 0, 8), Font = Theme.Type("Medium", 9) };
            dim.Add(headerLabel);
            table.Controls.Add(headerLabel, 0, 0);
            for (int column = 0; column < instances.Count; column++)
            {
                var instance = instances[column];
                var cell = new Panel { Size = new Size(144, 30), Margin = new Padding(0, 0, 0, 8) };
                var name = new Label { Text = instance.Name, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Type("Medium", 9) };
                dim.Add(name);
                var backup = new FlatButton("", ButtonKind.Quiet) { Glyph = "", Dock = DockStyle.Right, Width = 34 };
                backup.Enabled = !busy;
                tips.SetToolTip(backup, "Back up or restore the profiles of " + instance.Name);
                backup.Click += (s, e) => ShowBackup(backup, instance);
                backupButtons.Add(backup);
                cell.Controls.Add(name);
                cell.Controls.Add(backup);
                table.Controls.Add(cell, column + 1, 0);
            }

            for (int row = 0; row < names.Count; row++)
            {
                var profile = names[row];
                table.Controls.Add(new Label { Text = profile, AutoEllipsis = true, Width = 190, Height = 24, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 6), Font = Theme.Type("Medium", 10.5f) }, 0, row + 1);
                for (int column = 0; column < instances.Count; column++)
                {
                    var instance = instances[column];
                    var present = has[column].Contains(profile);
                    var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 144, Anchor = AnchorStyles.Left, Margin = new Padding(0, 5, 0, 5) };
                    combo.Items.AddRange(new object[] { present ? "Not synced" : "Not there", "Two-way", "Send only", "Receive only" });
                    if (present) combo.Items.Add("Delete from this instance…");
                    combo.SelectedIndex = IndexOf(launcher.SyncMode(profile, instance));
                    combo.SelectedIndexChanged += (s, e) =>
                    {
                        if (loading) return;
                        if (combo.SelectedIndex == DeleteItem)
                        {
                            loading = true;
                            combo.SelectedIndex = IndexOf(launcher.SyncMode(profile, instance));
                            loading = false;
                            if (DeleteProfile != null) DeleteProfile(profile, instance);
                            return;
                        }
                        launcher.SetSyncMode(profile, instance, combo.SelectedIndex > 0 ? Modes[combo.SelectedIndex - 1] : null);
                        Note = SyncsAutomatically ? "Saved. Profiles sync when a macro launches or closes, or when you press Sync Now."
                                                  : "Saved. Press Sync Now to bring the profiles together.";
                    };
                    table.Controls.Add(combo, column + 1, row + 1);
                }
            }
            Theme.Dress(table);
            foreach (var label in dim) label.ForeColor = Theme.Dim;
            scroller.Controls.Add(table);
            loading = false;
        }

        static int IndexOf(string mode)
        {
            int found = mode == null ? -1 : Array.IndexOf(Modes, mode);
            return found + 1;
        }

        void ShowBackup(Control button, Instance instance)
        {
            var menu = Theme.Menu();
            menu.Items.Add("Export Profiles…", null, (s, e) => { if (ExportFrom != null) ExportFrom(instance); });
            menu.Items.Add("Import Profiles…", null, (s, e) => { if (ImportInto != null) ImportInto(instance); });
            menu.Closed += (s, e) => BeginInvoke((Action)menu.Dispose);
            menu.Show(button, new Point(button.Width - menu.PreferredSize.Width, button.Height + 2));
        }

        void SyncNow()
        {
            var running = RunningFolder != null ? RunningFolder() : null;
            syncButton.Enabled = false;
            Note = "Syncing…";
            var thread = new Thread(() =>
            {
                int count = 0;
                try { count = launcher.SyncProfiles(running); }
                catch (Exception) { }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        syncButton.Enabled = !busy;
                        Note = count == 0 ? "Everything is up to date." : count == 1 ? "Updated 1 profile." : "Updated " + count + " profiles.";
                    }));
                }
                catch (InvalidOperationException) { }
            });
            thread.IsBackground = true;
            thread.Start();
        }
    }
}

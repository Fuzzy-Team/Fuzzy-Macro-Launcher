using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace FuzzyMacroLauncher
{
    // The page for profiles: a row for each profile with a chip for each instance, which says whether that instance
    // syncs the profile with the others. It covers the instance's side of the window while Profiles is chosen in the
    // sidebar.
    class ProfilesPage : Panel
    {
        const int ChipHeight = 28;

        readonly Launcher launcher;
        readonly Panel frame, scroller, list;
        readonly Label intro, empty, note;
        readonly CheckBox auto;
        readonly FlatButton syncButton, backupButton;
        readonly Panel header, bar;
        readonly ToolTip tips = new ToolTip();
        readonly List<Row> rows = new List<Row>();
        List<Instance> instances = new List<Instance>();
        bool loading, busy;

        // Back up or restore one instance's profiles.
        public Action<Instance> ExportFrom, ImportInto;
        // Asks to move the profile to the Recycle Bin. The caller reloads the page afterwards.
        public Action<string, Instance> DeleteProfile;
        // The folder of the instance whose macro is running, which syncing leaves alone.
        public Func<string> RunningFolder;

        // A profile's name, what's synced, and a chip for each instance.
        class Row
        {
            public string Profile;
            public Label Name, Status;
            public List<Chip> Chips;
            public Panel Line;
        }

        public ProfilesPage(Launcher launcher)
        {
            this.launcher = launcher;
            Dock = DockStyle.Fill;
            Visible = false;
            BackColor = Theme.Background;
            Padding = new Padding(44, 40, 44, 24);

            var title = new Label { Text = "Profiles", Dock = DockStyle.Fill, Font = Theme.Type("SemiBold", 22), ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft };
            backupButton = new FlatButton("Back Up or Restore", ButtonKind.Quiet) { Size = new Size(160, 32), Location = new Point(0, 10) };
            backupButton.Click += (s, e) => ShowBackup();
            var backupHolder = new Panel { Dock = DockStyle.Right, Width = 160 };
            backupHolder.Controls.Add(backupButton);
            header = new Panel { Dock = DockStyle.Top, Height = 52 };
            header.Controls.Add(title);
            header.Controls.Add(backupHolder);
            intro = new Label
            {
                Text = "Click an instance to sync a profile with it. Right-click it for one-way sync or to delete the profile.",
                Dock = DockStyle.Top,
                Height = 56,
                ForeColor = Theme.Dim,
                Font = Theme.Type("Regular", 10),
            };

            list = new Panel { Location = Point.Empty, BackColor = Theme.Surface };
            scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface };
            scroller.Controls.Add(list);
            empty = new Label
            {
                Text = "No profiles yet. Launch Fuzzy Macro once to create them.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Theme.Dim,
                BackColor = Theme.Surface,
                Visible = false,
            };
            // As tall as its rows, up to the room it has, and scrolls past that.
            frame = new Panel { Dock = DockStyle.Top, Height = 120, BackColor = Theme.Border, Padding = new Padding(1) };
            frame.Controls.Add(empty);
            frame.Controls.Add(scroller);

            note = new Label { Dock = DockStyle.Bottom, Height = 34, ForeColor = Theme.Dim, Font = Theme.Type("Regular", 9.5f), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };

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
            bar = new Panel { Dock = DockStyle.Bottom, Height = 60, Padding = new Padding(0, 8, 0, 8) };
            bar.Controls.Add(auto);
            bar.Controls.Add(syncButton);

            Controls.Add(frame);
            Controls.Add(note);
            Controls.Add(bar);
            Controls.Add(intro);
            Controls.Add(header);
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
                syncButton.Enabled = backupButton.Enabled = !value;
            }
        }

        // A line under the profiles, for what just happened.
        public string Note
        {
            set { note.Text = value ?? ""; }
        }

        // Reads the instances and their profiles again.
        public void Reload()
        {
            loading = true;
            auto.Checked = SyncsAutomatically;
            var old = list.Controls.Cast<Control>().ToList();
            list.Controls.Clear();
            foreach (var control in old) control.Dispose();
            rows.Clear();

            instances = launcher.Instances().Where(i => Directory.Exists(i.MacroPath)).ToList();
            var has = instances.Select(i => new HashSet<string>(launcher.ProfileNamesFor(i))).ToList();
            var names = has.SelectMany(set => set).Distinct().OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
            empty.Visible = names.Count == 0;
            scroller.Visible = names.Count > 0;

            foreach (var profile in names)
            {
                var row = new Row
                {
                    Profile = profile,
                    Name = new Label { Text = profile, AutoEllipsis = true, Font = Theme.Type("Medium", 10.5f), ForeColor = Theme.Text },
                    Status = new Label { AutoEllipsis = true, Font = Theme.Type("Regular", 9), ForeColor = Theme.Dim },
                    Chips = new List<Chip>(),
                };
                if (rows.Count > 0)
                {
                    row.Line = new Panel { BackColor = Theme.Border };
                    list.Controls.Add(row.Line);
                }
                list.Controls.Add(row.Name);
                list.Controls.Add(row.Status);
                for (int i = 0; i < instances.Count; i++)
                {
                    var instance = instances[i];
                    var chip = new Chip(instance.Name, has[i].Contains(profile));
                    chip.MouseUp += (s, e) =>
                    {
                        if (e.Button == MouseButtons.Left && chip.ClientRectangle.Contains(e.Location))
                            SetMode(row, instance, launcher.SyncMode(profile, instance) == null ? "both" : null);
                        else if (e.Button == MouseButtons.Right) ShowChipMenu(row, instance, chip, e.Location);
                    };
                    chip.KeyUp += (s, e) =>
                    {
                        if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) SetMode(row, instance, launcher.SyncMode(profile, instance) == null ? "both" : null);
                        else if (e.KeyCode == Keys.Apps) ShowChipMenu(row, instance, chip, new Point(0, chip.Height));
                    };
                    row.Chips.Add(chip);
                    list.Controls.Add(chip);
                }
                rows.Add(row);
                ShowModes(row);
            }
            loading = false;
            LayoutRows();
        }

        // The frame's height follows the rows, so it's set once the page has docked its children.
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            LayoutRows();
        }

        int Px(int value)
        {
            return (int)Math.Round(value * DeviceDpi / 96.0);
        }

        // Places the rows down the list and sizes the frame to them. Each row has its name and what's synced on top,
        // and its chips below, wrapping onto more lines when they don't fit.
        void LayoutRows()
        {
            if (bar == null) return;
            int room = ClientSize.Height - Padding.Vertical - header.Height - intro.Height - note.Height - bar.Height;
            if (rows.Count == 0)
            {
                frame.Height = Math.Max(0, Math.Min(Px(120), room));
                return;
            }
            int full = frame.Width - 2;
            if (full <= Px(64)) return;
            int height = Place(full);
            if (height + 2 > room) height = Place(full - SystemInformation.VerticalScrollBarWidth);
            frame.Height = Math.Max(0, Math.Min(height + 2, room));
        }

        int Place(int width)
        {
            int inset = Px(16), gap = Px(8), chipHeight = Px(ChipHeight), space = width - inset * 2, y = 0;
            foreach (var row in rows)
            {
                if (row.Line != null)
                {
                    row.Line.SetBounds(0, y, width, 1);
                    y += 1;
                }
                row.Name.SetBounds(inset, y + Px(12), space, Px(24));
                row.Status.SetBounds(inset, y + Px(36), space, Px(20));
                int x = 0, top = y + Px(64);
                foreach (var chip in row.Chips)
                {
                    var size = chip.GetPreferredSize(Size.Empty);
                    int w = Math.Min(size.Width, space);
                    if (x > 0 && x + w > space)
                    {
                        x = 0;
                        top += chipHeight + gap;
                    }
                    chip.SetBounds(inset + x, top, w, chipHeight);
                    x += w + gap;
                }
                y = top + chipHeight + Px(16);
            }
            list.SetBounds(0, 0, width, y);
            return y;
        }

        // "A", "A and B", "A, B and C".
        static string Join(List<string> names)
        {
            if (names.Count < 2) return names.FirstOrDefault() ?? "";
            return string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];
        }

        // Shows the row's current modes on its chips and says what's synced.
        void ShowModes(Row row)
        {
            var synced = new List<string>();
            var holders = new List<string>();
            for (int i = 0; i < instances.Count; i++)
            {
                var chip = row.Chips[i];
                chip.Mode = launcher.SyncMode(row.Profile, instances[i]);
                tips.SetToolTip(chip, chip.Tip);
                if (chip.Mode != null) synced.Add(instances[i].Name);
                if (chip.Present) holders.Add(instances[i].Name);
            }
            row.Status.Text = synced.Count > 1 ? "Synced between " + Join(synced)
                            : synced.Count == 1 ? "Pick another instance to sync with " + synced[0]
                            : holders.Count == 1 ? "Only in " + holders[0]
                            : "In " + Join(holders) + ", not synced";
            tips.SetToolTip(row.Status, row.Status.Text);
        }

        void SetMode(Row row, Instance instance, string mode)
        {
            launcher.SetSyncMode(row.Profile, instance, mode);
            ShowModes(row);
            Note = SyncsAutomatically ? "Saved. Profiles sync when a macro launches or closes, or when you press Sync Now."
                                      : "Saved. Press Sync Now to bring the profiles together.";
        }

        void ShowChipMenu(Row row, Instance instance, Control chip, Point at)
        {
            var menu = Theme.Menu();
            menu.ShowCheckMargin = true;
            var current = launcher.SyncMode(row.Profile, instance);
            var choices = new[] { new[] { "Two-way", "both" }, new[] { "Send changes only", "send" }, new[] { "Receive changes only", "receive" }, new[] { "Don't sync", null } };
            foreach (var choice in choices)
            {
                var mode = choice[1];
                var item = new ToolStripMenuItem(choice[0], null, (s, e) => SetMode(row, instance, mode)) { Checked = mode == current };
                menu.Items.Add(item);
            }
            menu.Items.Add(new ToolStripSeparator());
            var delete = menu.Items.Add("Delete from " + instance.Name + "…", null, (s, e) => { if (DeleteProfile != null) DeleteProfile(row.Profile, instance); });
            delete.Enabled = row.Chips[instances.IndexOf(instance)].Present;
            menu.Closed += (s, e) => BeginInvoke((Action)menu.Dispose);
            menu.Show(chip, at);
        }

        void ShowBackup()
        {
            var menu = Theme.Menu();
            foreach (var instance in instances)
            {
                var target = instance;
                menu.Items.Add("Export from " + instance.Name + "…", null, (s, e) => { if (ExportFrom != null) ExportFrom(target); });
            }
            if (instances.Count > 0) menu.Items.Add(new ToolStripSeparator());
            foreach (var instance in instances)
            {
                var target = instance;
                menu.Items.Add("Import into " + instance.Name + "…", null, (s, e) => { if (ImportInto != null) ImportInto(target); });
            }
            if (instances.Count == 0) menu.Items.Add("No instances yet").Enabled = false;
            menu.Closed += (s, e) => BeginInvoke((Action)menu.Dispose);
            menu.Show(backupButton, new Point(backupButton.Width - menu.PreferredSize.Width, backupButton.Height + 2));
        }

        void SyncNow()
        {
            var running = RunningFolder != null ? RunningFolder() : null;
            syncButton.Enabled = false;
            Note = "Syncing…";
            var thread = new Thread(() =>
            {
                int count = 0;
                bool heldBack = false;
                try { count = launcher.SyncProfiles(running, out heldBack); }
                catch (Exception) { }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        syncButton.Enabled = !busy;
                        var result = count == 1 ? "Updated 1 profile." : count > 0 ? "Updated " + count + " profiles."
                            : heldBack ? "" : "Everything is up to date.";
                        if (heldBack) result += (count > 0 ? " " : "") + "Instances on different builds weren't synced.";
                        Note = result;
                    }));
                }
                catch (InvalidOperationException) { }
            });
            thread.IsBackground = true;
            thread.Start();
        }
    }

    // One instance in a profile's row: honey while it syncs, with an arrow for one-way, and dashed when the instance
    // doesn't have the profile.
    class Chip : Control
    {
        static readonly Font IconFont = new Font("Segoe MDL2 Assets", 8.5f, GraphicsUnit.Point);
        string mode;
        bool hover, pressed;

        public readonly bool Present;

        public Chip(string name, bool present)
        {
            Text = name;
            Present = present;
            Cursor = Cursors.Hand;
            TabStop = true;
            Font = Theme.Type("Medium", 9);
            AccessibleRole = AccessibleRole.CheckButton;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }

        // "both", "send", "receive", or null when it doesn't sync.
        public string Mode
        {
            get { return mode; }
            set
            {
                mode = value;
                AccessibleDescription = value == null ? "Not synced" : value == "both" ? "Two-way" : value == "send" ? "Send changes only" : "Receive changes only";
                Invalidate();
            }
        }

        public string Tip
        {
            get
            {
                return mode == "both" ? Text + " sends and takes changes. Click to stop syncing."
                     : mode == "send" ? Text + " sends its changes but doesn't take others'. Click to stop syncing."
                     : mode == "receive" ? Text + " takes changes but doesn't send its own. Click to stop syncing."
                     : Present ? "Click to sync " + Text + "'s copy."
                     : Text + " doesn't have this profile. Click to sync it there.";
            }
        }

        string Glyph
        {
            get
            {
                if (mode != null) return mode == "send" ? "" : mode == "receive" ? "" : "";
                return Present ? null : "";
            }
        }

        int Px(int value)
        {
            return (int)Math.Round(value * DeviceDpi / 96.0);
        }

        public override Size GetPreferredSize(Size proposed)
        {
            int text = Math.Min(TextRenderer.MeasureText(Text, Font).Width, Px(160));
            return new Size(text + Px(Glyph != null ? 44 : 28), Px(28));
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var parent = Parent != null ? Parent.BackColor : Theme.Surface;
            var fill = mode != null ? Theme.Mix(Theme.Surface, Theme.Honey, hover ? 0.28 : 0.18) : hover ? Theme.SurfaceHover : Theme.Surface;
            if (pressed) fill = Theme.Mix(fill, Color.Black, 0.2);
            var ink = mode != null ? Theme.Honey : Present ? Theme.Text : Theme.Dim;
            var g = e.Graphics;
            g.Clear(parent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Rounded(bounds, bounds.Height / 2))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(mode != null || Focused ? Theme.Honey : Theme.Border))
            {
                g.FillPath(brush, path);
                if (mode == null && !Present && !Focused) pen.DashStyle = DashStyle.Dash;
                g.DrawPath(pen, path);
            }
            int x = Px(14);
            var glyph = Glyph;
            if (glyph != null)
            {
                TextRenderer.DrawText(g, glyph, IconFont, new Rectangle(x - Px(2), 0, Px(16), Height), ink, fill,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                x += Px(18);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x - Px(12), Height), ink, fill,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
    }
}

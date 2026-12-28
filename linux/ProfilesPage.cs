using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace FuzzyMacroLauncher
{
    // The page for profiles: a row for each profile with a chip for each instance, which says whether that instance
    // syncs the profile with the others.
    class ProfilesPage : DockPanel
    {
        readonly Launcher launcher;
        readonly StackPanel list = new StackPanel();
        readonly TextBlock note = Look.Label("", 12.5, FontWeight.Normal, Look.Dim);
        readonly CheckBox auto = new CheckBox { Content = "Sync when a macro launches or closes" };
        readonly FlatButton syncButton = new FlatButton("Sync Now", ButtonKind.Quiet), backupButton = new FlatButton("Back Up or Restore", ButtonKind.Quiet);
        List<Instance> instances = new List<Instance>();
        bool busy;

        // Back up or restore one instance's profiles.
        public Action<Instance> ExportFrom, ImportInto;
        // Asks to move the profile to the Trash. The caller reloads the page afterwards.
        public Action<string, Instance> DeleteProfile;
        // The folder of the instance whose macro is running, which syncing leaves alone.
        public Func<string> RunningFolder;

        // A profile's name, what's synced, and a chip for each instance.
        class Row
        {
            public string Profile;
            public TextBlock Status;
            public List<Chip> Chips = new List<Chip>();
        }

        public ProfilesPage(Launcher launcher)
        {
            this.launcher = launcher;
            Margin = new Thickness(44, 40, 44, 24);
            backupButton.Click += (s, e) => ShowBackup();
            SetDock(backupButton, Dock.Right);
            var header = new DockPanel { Children = { backupButton, Look.Label("Profiles", 29, FontWeight.SemiBold) } };
            var intro = Look.Paragraph("Click an instance to sync a profile with it. Right-click it for one-way sync or to delete the profile.", Look.Dim, 13.5);
            intro.Margin = new Thickness(0, 6, 0, 16);
            auto.Click += (s, e) => launcher.SetBoolSetting("autoSyncProfiles", auto.IsChecked == true);
            syncButton.Click += (s, e) => SyncNow();
            SetDock(syncButton, Dock.Right);
            var bar = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { syncButton, auto } };
            note.Margin = new Thickness(0, 10, 0, 0);
            note.TextTrimming = TextTrimming.CharacterEllipsis;
            SetDock(header, Dock.Top);
            SetDock(intro, Dock.Top);
            SetDock(bar, Dock.Bottom);
            SetDock(note, Dock.Bottom);
            Children.Add(header);
            Children.Add(intro);
            Children.Add(bar);
            Children.Add(note);
            // As tall as its rows, up to the room it has, and scrolls past that.
            Children.Add(new Border
            {
                Background = Look.Surface, BorderBrush = Look.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                VerticalAlignment = VerticalAlignment.Top, Child = new ScrollViewer { Content = list },
            });
        }

        // Whether profiles sync when a macro launches and closes. On unless it's been turned off.
        public bool SyncsAutomatically { get { return launcher.BoolSetting("autoSyncProfiles", true); } }

        // Locks the buttons while the launcher works.
        public bool Busy
        {
            set
            {
                busy = value;
                syncButton.IsEnabled = backupButton.IsEnabled = !value;
            }
        }

        // A line under the profiles, for what just happened.
        public string Note { set { note.Text = value ?? ""; } }

        // Reads the instances and their profiles again.
        public void Reload()
        {
            auto.IsChecked = SyncsAutomatically;
            list.Children.Clear();
            instances = launcher.Instances().Where(i => Directory.Exists(i.MacroPath)).ToList();
            var has = instances.Select(i => new HashSet<string>(launcher.ProfileNamesFor(i))).ToList();
            var names = has.SelectMany(set => set).Distinct().OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (names.Count == 0)
            {
                var empty = Look.Label("No profiles yet. Launch Fuzzy Macro once to create them.", 13, FontWeight.Normal, Look.Dim);
                empty.HorizontalAlignment = HorizontalAlignment.Center;
                empty.Margin = new Thickness(16, 48);
                list.Children.Add(empty);
            }
            foreach (var profile in names)
            {
                var row = new Row { Profile = profile, Status = Look.Label("", 12, FontWeight.Normal, Look.Dim) };
                row.Status.TextTrimming = TextTrimming.CharacterEllipsis;
                var name = Look.Label(profile, 14, FontWeight.Medium);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                var chips = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                for (int i = 0; i < instances.Count; i++)
                {
                    var instance = instances[i];
                    var chip = new Chip(instance.Name, has[i].Contains(profile));
                    chip.Click += (s, e) => SetMode(row, instance, launcher.SyncMode(profile, instance) == null ? "both" : null);
                    chip.ContextRequested += (s, e) =>
                    {
                        e.Handled = true;
                        ShowChipMenu(row, instance, chip);
                    };
                    row.Chips.Add(chip);
                    chips.Children.Add(chip);
                }
                if (list.Children.Count > 0) list.Children.Add(new Border { Height = 1, Background = Look.Border });
                list.Children.Add(new StackPanel { Margin = new Thickness(16, 12, 8, 8), Children = { name, row.Status, chips } });
                ShowModes(row);
            }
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
                if (chip.Mode != null) synced.Add(instances[i].Name);
                if (chip.Present) holders.Add(instances[i].Name);
            }
            row.Status.Text = synced.Count > 1 ? "Synced between " + Join(synced)
                            : synced.Count == 1 ? "Pick another instance to sync with " + synced[0]
                            : holders.Count == 1 ? "Only in " + holders[0]
                            : "In " + Join(holders) + ", not synced";
        }

        void SetMode(Row row, Instance instance, string mode)
        {
            launcher.SetSyncMode(row.Profile, instance, mode);
            ShowModes(row);
            Note = SyncsAutomatically ? "Saved. Profiles sync when a macro launches or closes, or when you press Sync Now."
                                      : "Saved. Press Sync Now to bring the profiles together.";
        }

        void ShowChipMenu(Row row, Instance instance, Chip chip)
        {
            var menu = new MenuFlyout();
            var current = launcher.SyncMode(row.Profile, instance);
            foreach (var choice in new[] { ("Two-way", "both"), ("Send changes only", "send"), ("Receive changes only", "receive"), ("Don't sync", null) })
            {
                var item = Look.Item(choice.Item1, () => SetMode(row, instance, choice.Item2));
                item.ToggleType = MenuItemToggleType.Radio;
                item.IsChecked = choice.Item2 == current;
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Look.Item("Delete from " + instance.Name + "…", () => DeleteProfile(row.Profile, instance), chip.Present));
            menu.ShowAt(chip, true);
        }

        void ShowBackup()
        {
            var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            foreach (var instance in instances) menu.Items.Add(Look.Item("Export from " + instance.Name + "…", () => ExportFrom(instance)));
            if (instances.Count > 0) menu.Items.Add(new Separator());
            foreach (var instance in instances) menu.Items.Add(Look.Item("Import into " + instance.Name + "…", () => ImportInto(instance)));
            if (instances.Count == 0) menu.Items.Add(Look.Item("No instances yet", null, false));
            menu.ShowAt(backupButton);
        }

        async void SyncNow()
        {
            var running = RunningFolder();
            syncButton.IsEnabled = false;
            Note = "Syncing…";
            int count = await Task.Run(() =>
            {
                try { return launcher.SyncProfiles(running); }
                catch (Exception) { return 0; }
            });
            syncButton.IsEnabled = !busy;
            Note = count == 0 ? "Everything is up to date." : count == 1 ? "Updated 1 profile." : "Updated " + count + " profiles.";
        }
    }

    // One instance in a profile's row: honey while it syncs, with an arrow for one-way, and dashed when the instance
    // doesn't have the profile.
    class Chip : Button
    {
        readonly string name;
        string mode;
        public readonly bool Present;

        protected override Type StyleKeyOverride { get { return typeof(Chip); } }

        public Chip(string name, bool present)
        {
            this.name = name;
            Present = present;
            Cursor = new Cursor(StandardCursorType.Hand);
            Height = 28;
            Margin = new Thickness(0, 0, 8, 8);
            Template = new Avalonia.Controls.Templates.FuncControlTemplate<Chip>((chip, scope) =>
                new Avalonia.Controls.Presenters.ContentPresenter { [!Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] = chip[!ContentProperty] });
            Paint();
        }

        // "both", "send", "receive", or null when it doesn't sync.
        public string Mode { get { return mode; } set { mode = value; Paint(); } }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (name != null && (change.Property == IsPointerOverProperty || change.Property == IsFocusedProperty)) Paint();
        }

        void Paint()
        {
            var ink = mode != null ? Look.Honey : Present ? Look.Text : Look.Dim;
            var icon = mode == "both" ? Icons.Both : mode == "send" ? Icons.Up : mode == "receive" ? Icons.Down : Present ? null : Icons.Plus;
            var text = Look.Label(name, 12, FontWeight.Medium, ink);
            text.MaxWidth = 160;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(14, 0) };
            if (icon != null)
            {
                var drawn = Icons.Draw(icon, 13);
                drawn.Stroke = ink;
                drawn.VerticalAlignment = VerticalAlignment.Center;
                line.Children.Add(drawn);
            }
            line.Children.Add(text);
            Content = new Panel
            {
                Children =
                {
                    new Avalonia.Controls.Shapes.Rectangle
                    {
                        RadiusX = 14, RadiusY = 14, StrokeThickness = 1,
                        Fill = mode != null ? (IsPointerOver ? Look.SelectedHover : Look.Selected) : IsPointerOver ? Look.SurfaceHover : Look.Surface,
                        Stroke = mode != null || IsFocused ? Look.Honey : Look.Border,
                        StrokeDashArray = mode == null && !Present && !IsFocused ? new Avalonia.Collections.AvaloniaList<double> { 4, 3 } : null,
                    },
                    line,
                },
            };
            Look.Tip(this, mode == "both" ? name + " sends and takes changes. Click to stop syncing."
                : mode == "send" ? name + " sends its changes but doesn't take others'. Click to stop syncing."
                : mode == "receive" ? name + " takes changes but doesn't send its own. Click to stop syncing."
                : Present ? "Click to sync " + name + "'s copy."
                : name + " doesn't have this profile. Click to sync it there.");
        }
    }
}

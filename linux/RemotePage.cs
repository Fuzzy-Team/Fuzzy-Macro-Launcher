using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FuzzyMacroLauncher
{
    // Who can see and control this computer from the dashboard, and pairing it.
    class RemotePage : ScrollViewer
    {
        static readonly string[] Keys = { "controls", "stream", "reports", "activity", "shareReports", "fullConfig" };
        static readonly string[] Captions =
        {
            "Allow remote controls", "Show live stream to owner", "Share interactive reports",
            "Show recent Macro logs to owner", "Let viewers read shared reports", "Allow full Macro settings from the dashboard",
        };
        const string Dashboard = "https://dashboard.fuzzymacro.com/";

        readonly string path;
        readonly List<CheckBox> permissions = new List<CheckBox>();
        readonly TextBox viewers = new TextBox();
        readonly TextBlock note = Look.Paragraph("", Look.Dim);
        readonly FlatButton pairButton = new FlatButton("Pair Remote", ButtonKind.Quiet) { Height = 36 };

        public Action Pair;

        public RemotePage(Launcher launcher)
        {
            path = Path.Combine(launcher.Root, "instances", "remote-access.json");
            var page = new StackPanel { Margin = new Thickness(44, 40, 44, 24), Spacing = 6, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
            var title = Look.Label("Remote Access", 29, FontWeight.SemiBold);
            title.Margin = new Thickness(0, 0, 0, 10);
            page.Children.Add(title);
            for (int i = 0; i < Keys.Length; i++)
            {
                if (i == 4)
                {
                    var label = Look.Paragraph("Read-only viewers · up to five Discord IDs, separated by commas");
                    label.Margin = new Thickness(0, 10, 0, 0);
                    page.Children.Add(label);
                    page.Children.Add(viewers);
                }
                var box = new CheckBox { Content = Captions[i] };
                permissions.Add(box);
                page.Children.Add(box);
            }
            var save = new FlatButton("Save access", ButtonKind.Primary);
            save.Click += (s, e) => Save();
            pairButton.Click += (s, e) => Pair();
            var dashboard = new FlatButton("Dashboard", ButtonKind.Quiet) { Height = 36 };
            dashboard.Click += (s, e) => OpenDashboard();
            page.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12), Children = { save, pairButton, dashboard } });
            page.Children.Add(note);
            Content = page;
        }

        public static void OpenDashboard()
        {
            MainWindow.OpenPath(Dashboard);
        }

        public string Note { set { note.Text = value; } }

        public bool CanPair { set { pairButton.IsEnabled = value; } }

        // Reads the saved access again. Before anything is saved, the first three are on.
        public void Reload()
        {
            Note = "Pairing and access apply to every instance on this computer. Revoke a computer from Devices on the dashboard.";
            try
            {
                var data = File.Exists(path) ? (Dictionary<string, object>)Json.Read(File.ReadAllText(path)) : null;
                for (int i = 0; i < Keys.Length; i++) permissions[i].IsChecked = data == null ? i < 3 : data.ContainsKey(Keys[i]) && Equals(data[Keys[i]], true);
                viewers.Text = data == null ? "" : string.Join(", ", ((IEnumerable)data["viewers"]).Cast<string>());
            }
            catch (Exception)
            {
                foreach (var box in permissions) box.IsChecked = false;
                viewers.Text = "";
                Note = "Could not read access settings.";
            }
        }

        void Save()
        {
            var ids = (viewers.Text ?? "").Split(',').Select(v => v.Trim()).Where(v => v.Length > 0).Distinct().ToArray();
            if (ids.Length > 5 || ids.Any(v => !Regex.IsMatch(v, "^[0-9]{15,22}$")))
            {
                Note = "Enter up to five numeric Discord user IDs, 15–22 digits each.";
                return;
            }
            var data = new Dictionary<string, object> { { "viewers", ids } };
            for (int i = 0; i < Keys.Length; i++) data[Keys[i]] = permissions[i].IsChecked == true;
            try
            {
                var temporary = path + ".tmp";
                File.WriteAllText(temporary, Json.Write(data));
                File.Move(temporary, path, true);
                Note = "Access saved.";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Note = e.Message; }
        }
    }
}

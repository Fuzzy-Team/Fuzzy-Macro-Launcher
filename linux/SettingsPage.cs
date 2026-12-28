using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FuzzyMacroLauncher
{
    // The launcher's own settings: its version and updates, the tray, opening at login, restarts, notifications, and
    // the folders it keeps.
    class SettingsPage : DockPanel
    {
        readonly Launcher launcher;
        readonly TextBlock environmentDetail = new TextBlock();
        readonly FlatButton checkButton = new FlatButton("Check for Updates", ButtonKind.Quiet), environmentButton = new FlatButton("Open", ButtonKind.Quiet);
        readonly CheckBox trayBox, loginBox, backgroundBox, windowBox, restartBox, notificationsBox;

        public Action CheckForUpdates;
        // Whether the tray shows the status, and a change of that, which the window carries out.
        public Func<bool> TrayOn;
        public Action ToggleTray;

        public SettingsPage(Launcher launcher)
        {
            this.launcher = launcher;
            Margin = new Thickness(44, 40, 44, 24);
            var title = Look.Label("Settings", 29, FontWeight.SemiBold);
            title.Margin = new Thickness(0, 0, 0, 14);
            SetDock(title, Dock.Top);
            Children.Add(title);

            checkButton.Click += (s, e) => CheckForUpdates();
            var rootButton = new FlatButton("Open", ButtonKind.Quiet);
            rootButton.Click += (s, e) => MainWindow.OpenPath(launcher.Root);
            environmentButton.Click += (s, e) => MainWindow.OpenPath(Launcher.EnvironmentPath);
            trayBox = Box(on => ToggleTray());
            loginBox = Box(on =>
            {
                try { launcher.OpensAtLogin = on; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Reload(); }
            });
            backgroundBox = Box(on => launcher.SetBoolSetting("stayOpen", on));
            windowBox = Box(on => launcher.SetBoolSetting("launcherWindow", on));
            restartBox = Box(on => launcher.SetBoolSetting("restartOnCrash", on));
            notificationsBox = Box(on => launcher.SetBoolSetting("notifications", on));

            var rows = new StackPanel();
            Row(rows, "Version " + Launcher.LauncherVersion, "Checks for a newer launcher when it opens.", checkButton);
            Row(rows, "Show status in the tray", "See whether the macro is running, and launch it, without opening this window. Some desktops need an extension to show it.", trayBox);
            Row(rows, "Open at startup", "Opens the launcher when you sign in, so schedules still run after a restart.", loginBox);
            Row(rows, "Stay open in the background", "Keep Remote and schedules active when you close the window. Open the launcher again to bring it back.", backgroundBox);
            Row(rows, "Open Fuzzy Macro in a launcher window", "Downloads Chromium on first use. Applies the next time you launch.", windowBox);
            Row(rows, "Restart the macro if it crashes", "Starts it again 10 seconds after it stops with an error, up to 3 times an hour.", restartBox);
            Row(rows, "Notifications", "Tells you when the macro stops with an error and when updates are out.", notificationsBox);
            Row(rows, "Launcher folder", launcher.Root, rootButton);
            Row(rows, "Python environment", environmentDetail, environmentButton);
            Children.Add(new ScrollViewer
            {
                Content = new Border
                {
                    Background = Look.Surface, BorderBrush = Look.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                    VerticalAlignment = VerticalAlignment.Top, Child = rows,
                },
            });
        }

        // Click, not a change of the check, so showing the saved state doesn't save it again.
        static CheckBox Box(Action<bool> clicked)
        {
            var box = new CheckBox { MinWidth = 0 };
            box.Click += (s, e) => clicked(box.IsChecked == true);
            return box;
        }

        static void Row(StackPanel rows, string title, string detail, Control control)
        {
            Row(rows, title, new TextBlock { Text = detail }, control);
        }

        // A setting's name and what it does on the left, and its control on the right.
        static void Row(StackPanel rows, string title, TextBlock detail, Control control)
        {
            detail.FontSize = 12;
            detail.Foreground = Look.Dim;
            detail.TextWrapping = TextWrapping.Wrap;
            Avalonia.Automation.AutomationProperties.SetName(control, title);
            control.VerticalAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(16, 0, 0, 0);
            SetDock(control, Dock.Right);
            var line = new DockPanel { Margin = new Thickness(16, 11) };
            line.Children.Add(control);
            line.Children.Add(new StackPanel { Children = { Look.Label(title, 14, FontWeight.Medium), detail } });
            if (rows.Children.Count > 0) rows.Children.Add(new Border { Height = 1, Background = Look.Border });
            rows.Children.Add(line);
        }

        // Reads the launcher's settings again.
        public void Reload()
        {
            trayBox.IsChecked = TrayOn();
            loginBox.IsChecked = launcher.OpensAtLogin;
            backgroundBox.IsChecked = launcher.BoolSetting("stayOpen", false);
            windowBox.IsChecked = launcher.BoolSetting("launcherWindow", false);
            restartBox.IsChecked = launcher.BoolSetting("restartOnCrash", true);
            notificationsBox.IsChecked = launcher.BoolSetting("notifications", true);
            bool exists = Directory.Exists(Launcher.EnvironmentPath);
            environmentDetail.Text = Launcher.EnvironmentPath + (exists ? ", shared by every instance and run_macro" : " isn't there yet. Launching an instance sets it up.");
            environmentButton.IsEnabled = exists;
        }

        // Locks the buttons while the launcher works.
        public bool Busy { set { checkButton.IsEnabled = !value; } }
    }
}

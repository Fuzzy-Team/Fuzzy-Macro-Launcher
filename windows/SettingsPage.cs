using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace FuzzyMacroLauncher
{
    // The launcher's own settings: its version and updates, the notification area status, opening when Windows
    // starts, restarts, notifications, and the folders it keeps. It covers the instance's side of the window while
    // Settings is chosen in the sidebar.
    class SettingsPage : Panel
    {
        const int RowHeight = 62;

        readonly Label environmentDetail;
        readonly FlatButton checkButton, environmentButton;
        readonly CheckBox backgroundBox = new CheckBox { AutoSize = true };
        readonly CheckBox trayBox = new CheckBox { AutoSize = true }, loginBox = new CheckBox { AutoSize = true };
        readonly CheckBox windowBox = new CheckBox { AutoSize = true };
        readonly CheckBox restartBox = new CheckBox { AutoSize = true }, notificationsBox = new CheckBox { AutoSize = true };
        readonly Launcher launcher;

        public Action CheckForUpdates;
        // Whether the notification area shows the status, and a change of that, which the window carries out.
        public Func<bool> TrayOn;
        public Action ToggleTray;

        public SettingsPage(Launcher launcher)
        {
            this.launcher = launcher;
            Dock = DockStyle.Fill;
            Visible = false;
            BackColor = Theme.Background;
            Padding = new Padding(44, 40, 44, 24);

            var title = new Label { Text = "Settings", Dock = DockStyle.Top, Height = 52, Font = Theme.Type("SemiBold", 22), ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft };

            checkButton = new FlatButton("Check for Updates", ButtonKind.Quiet) { Size = new Size(150, 32) };
            checkButton.Click += (s, e) => { if (CheckForUpdates != null) CheckForUpdates(); };
            var rootButton = new FlatButton("Open", ButtonKind.Quiet) { Size = new Size(90, 32) };
            rootButton.Click += (s, e) => Open(launcher.Root);
            environmentButton = new FlatButton("Open", ButtonKind.Quiet) { Size = new Size(90, 32) };
            environmentButton.Click += (s, e) => Open(Launcher.EnvironmentPath);
            environmentDetail = new Label();

            // Click, not CheckedChanged, so showing the saved state doesn't save it again.
            trayBox.Click += (s, e) => { if (ToggleTray != null) ToggleTray(); };
            backgroundBox.Click += (s, e) => launcher.SetBoolSetting("stayOpen", backgroundBox.Checked);
            loginBox.Click += (s, e) =>
            {
                bool on = loginBox.Checked;
                launcher.OpensAtLogin = on;
                loginBox.Checked = launcher.OpensAtLogin;
                if (loginBox.Checked != on)
                    MessageBox.Show(this, "Windows didn't save the change. Try again, and choose Yes if Windows asks for permission.", "Couldn't change Open at startup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            windowBox.Click += (s, e) => launcher.SetBoolSetting("launcherWindow", windowBox.Checked);
            restartBox.Click += (s, e) => launcher.SetBoolSetting("restartOnCrash", restartBox.Checked);
            notificationsBox.Click += (s, e) => launcher.SetBoolSetting("notifications", notificationsBox.Checked);

            // Scrolls when the window is too short for every row.
            var rows = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, 8, 0, 8) };
            rows.Controls.Add(Frame(
                Row("Version " + Launcher.LauncherVersion, new Label { Text = "Checks for a newer launcher when it opens." }, checkButton),
                Row("Show status in the notification area", new Label { Text = "See whether the macro is running, and launch it, without opening this window." }, trayBox),
                Row("Open at startup", new Label { Text = "Opens the launcher when Windows starts, so schedules still run after a restart." }, loginBox),
                Row("Stay open in the background", new Label { Text = "Keep Remote and schedules active when you close the window. Reopen from the tray." }, backgroundBox),
                Row("Open Fuzzy Macro in a launcher window", new Label { Text = "Downloads Chromium on first use. Applies the next time you launch." }, windowBox),
                Row("Restart the macro if it crashes", new Label { Text = "Starts it again 10 seconds after it stops with an error, up to 3 times an hour." }, restartBox),
                Row("Notifications", new Label { Text = "Tells you when the macro stops with an error and when updates are out." }, notificationsBox),
                Row("Launcher folder", new Label { Text = launcher.Root }, rootButton),
                Row("Python environment", environmentDetail, environmentButton)));

            Controls.Add(rows);
            Controls.Add(title);
        }

        // A setting's name and what it does on the left, and its control on the right.
        static Panel Row(string title, Label detail, Control control)
        {
            var row = new Panel { Dock = DockStyle.Top, Height = RowHeight, Padding = new Padding(16, 10, 16, 10), BackColor = Theme.Surface };
            var name = new Label { Text = title, Dock = DockStyle.Top, Height = 22, Font = Theme.Type("Medium", 10.5f), ForeColor = Theme.Text };
            detail.Dock = DockStyle.Fill;
            detail.Font = Theme.Type("Regular", 9);
            detail.ForeColor = Theme.Dim;
            detail.AutoEllipsis = true;
            var text = new Panel { Dock = DockStyle.Fill };
            text.Controls.Add(detail);
            text.Controls.Add(name);
            var size = control.AutoSize ? control.PreferredSize : control.Size;
            var holder = new Panel { Dock = DockStyle.Right, Width = size.Width + 16 };
            control.Location = new Point(16, (RowHeight - 20 - size.Height) / 2);
            holder.Controls.Add(control);
            row.Controls.Add(text);
            row.Controls.Add(holder);
            return row;
        }

        // A bordered panel of rows with lines between them.
        static Panel Frame(params Panel[] rows)
        {
            var inner = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            for (int i = rows.Length - 1; i >= 0; i--)
            {
                inner.Controls.Add(rows[i]);
                if (i > 0) inner.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.Border });
            }
            var frame = new Panel { Dock = DockStyle.Top, Height = rows.Length * RowHeight + rows.Length - 1 + 2, BackColor = Theme.Border, Padding = new Padding(1) };
            frame.Controls.Add(inner);
            return frame;
        }

        // Reads the launcher's settings again.
        public void Reload()
        {
            trayBox.Checked = TrayOn != null && TrayOn();
            backgroundBox.Checked = launcher.BoolSetting("stayOpen", false);
            loginBox.Checked = launcher.OpensAtLogin;
            windowBox.Checked = launcher.BoolSetting("launcherWindow", false);
            restartBox.Checked = launcher.BoolSetting("restartOnCrash", true);
            notificationsBox.Checked = launcher.BoolSetting("notifications", true);
            bool exists = Directory.Exists(Launcher.EnvironmentPath);
            environmentDetail.Text = Launcher.EnvironmentPath + (exists ? ", shared by every instance and run_macro"
                                                                        : " isn't there yet. Launching an instance downloads it.");
            environmentButton.Enabled = exists;
        }

        // Locks the buttons while the launcher works.
        public bool Busy
        {
            set { checkButton.Enabled = !value; }
        }

        static void Open(string path)
        {
            Process.Start("explorer.exe", "\"" + path + "\"");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace FuzzyMacroLauncher
{
    // Starts an instance's macro at sign-in and again after it crashes. systemd runs the macro as one of the user's own
    // services, and an autostart file starts that service once the desktop is up. The switch is on while the autostart
    // file exists.
    static class KeepRunning
    {
        // How long systemd waits before starting a crashed macro again.
        const int RestartSeconds = 60;
        // A longer name than this is shortened to one character more, so the files' names stay under the file system's 255.
        const int NameLimit = 60, DigestDigits = 8;
        // What the macro needs to find the screen, which systemd may not know.
        static readonly string[] Screen = { "DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY", "XDG_CURRENT_DESKTOP", "XDG_SESSION_TYPE" };

        // The folder's name with every byte outside letters, digits, "-" and "." written as "_" and two hex digits, so
        // each folder has a service of its own. The same rule as the other launchers'.
        static string Name(string folder)
        {
            var encoded = new StringBuilder();
            foreach (byte b in Encoding.UTF8.GetBytes(folder))
            {
                if (b < 128 && char.IsLetterOrDigit((char)b) || b == '.' || b == '-') encoded.Append((char)b);
                else encoded.Append('_').Append(b.ToString("x2", CultureInfo.InvariantCulture));
            }
            if (encoded.Length <= NameLimit) return encoded.ToString();
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder))).ToLowerInvariant();
            return encoded.ToString(0, NameLimit - DigestDigits) + "-" + digest.Substring(0, DigestDigits);
        }

        static string Service(Instance instance) { return "fuzzy-macro-keep-running-" + Name(instance.Folder) + ".service"; }

        static string Config(params string[] parts)
        {
            return Path.Combine(parts.Prepend(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify)).ToArray());
        }

        static string ServicePath(Instance instance) { return Config("systemd", "user", Service(instance)); }

        static string AutostartPath(Instance instance) { return Config("autostart", Path.ChangeExtension(Service(instance), ".desktop")); }

        public static bool IsOn(Instance instance) { return File.Exists(AutostartPath(instance)); }

        // A value in quotes the way a service file reads it.
        static string Quote(string value)
        {
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("%", "%%") + "\"";
        }

        static string ServiceFile(Instance instance, string script)
        {
            return "[Unit]\nDescription=Fuzzy Macro, kept running by its launcher\nPartOf=graphical-session.target\n\n"
                // The script the user would run in a terminal. A $ in its path isn't a variable.
                + "[Service]\nExecStart=/usr/bin/env bash " + Quote(script).Replace("$", "$$") + "\n"
                + "Environment=PYTHONUNBUFFERED=1 PYTHONIOENCODING=utf-8 " + Quote("FUZZY_RUN_STATE_FILE=" + instance.StatePath) + "\n"
                // Each run's log starts empty, as one the launcher starts does.
                + "StandardOutput=truncate:" + instance.LogPath.Replace("%", "%%") + "\nStandardError=inherit\n"
                // Only a crash starts the macro again. 143 is a macro that something asked to close.
                + "Restart=on-failure\nRestartSec=" + RestartSeconds + "\nSuccessExitStatus=143\n"
                // The macro lets go of its keys and sends its session report before it closes.
                + "TimeoutStopSec=45\n";
        }

        static string AutostartFile(Instance instance)
        {
            return "[Desktop Entry]\nType=Application\nName=Fuzzy Macro\nComment=Started by Keep Running in Fuzzy Macro Launcher\nExec=sh -c \"systemctl --user import-environment "
                + string.Join(" ", Screen) + "; exec systemctl --user restart " + Service(instance) + "\"\nTerminal=false\nNoDisplay=true\n";
        }

        // Whether systemctl took the command. answer is what it said.
        static bool Run(out string answer, params string[] arguments)
        {
            var info = new ProcessStartInfo("systemctl", arguments.Prepend("--user")) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            try
            {
                using (var process = Process.Start(info))
                {
                    var error = process.StandardError.ReadToEndAsync();
                    answer = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    if (process.ExitCode == 0) return true;
                    answer = (answer + error.Result).Trim();
                    return false;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                answer = "It needs systemd, which this system doesn't have.";
                return false;
            }
        }

        // The process systemd runs the macro as, or 0 when it isn't running.
        public static int ProcessOf(Instance instance)
        {
            string answer;
            int id;
            return Run(out answer, "show", "--property=MainPID", "--value", Service(instance)) && int.TryParse(answer.Trim(), out id) ? id : 0;
        }

        // Closes the macro and stops starting it again until the next sign-in. This waits for it to close.
        public static void Stop(Instance instance)
        {
            string answer, state;
            if (Run(out answer, "stop", Service(instance))) return;
            // A service that's already gone is as good as stopped.
            if (Run(out state, "show", "--property=LoadState", "--value", Service(instance)) && state.Trim() == "not-found") return;
            throw new LauncherException("systemd couldn't stop “" + instance.Name + "”. " + answer);
        }

        public static void TurnOn(Instance instance)
        {
            var script = Path.Combine(instance.MacroPath, "run_macro.sh");
            if (!File.Exists(script)) throw new LauncherException("This instance has no Fuzzy Macro installed yet. Install one before keeping it running.");
            string service = ServicePath(instance), autostart = AutostartPath(instance), answer;
            Directory.CreateDirectory(Path.GetDirectoryName(service));
            Directory.CreateDirectory(Path.GetDirectoryName(autostart));
            try
            {
                File.WriteAllText(service, ServiceFile(instance, script));
                File.WriteAllText(autostart, AutostartFile(instance));
            }
            catch (Exception)
            {
                File.Delete(autostart);
                File.Delete(service);
                throw;
            }
            var screen = Screen.Where(name => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)));
            if (Run(out answer, "daemon-reload") && Run(out answer, screen.Prepend("import-environment").ToArray()) && Run(out answer, "restart", Service(instance))) return;
            File.Delete(autostart);
            File.Delete(service);
            throw new LauncherException("systemd couldn't start “" + instance.Name + "”. " + answer);
        }

        public static void TurnOff(Instance instance)
        {
            Stop(instance);
            File.Delete(AutostartPath(instance));
            File.Delete(ServicePath(instance));
            string answer;
            Run(out answer, "daemon-reload");
        }
    }
}

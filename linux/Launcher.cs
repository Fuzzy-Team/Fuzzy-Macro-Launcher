using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FuzzyMacroLauncher
{
    // fraction is 0-1, or below 0 while the amount of work is unknown.
    delegate void Progress(double fraction, string message);

    // A problem to show the user as is.
    class LauncherException : Exception
    {
        public LauncherException(string message) : base(message) { }
    }

    // A commit of the macro, as the version picker lists it.
    class Commit
    {
        public string Sha;
        public string Summary;
        // The day it was made, like 2026-12-12.
        public string Date;

        public string Short { get { return Sha.Substring(0, 7); } }

        public override string ToString()
        {
            var summary = Summary.Length > 56 ? Summary.Substring(0, 55) + "…" : Summary;
            return Sha.Substring(0, 7) + "  " + Date + "  " + summary;
        }
    }

    // A newer version of the launcher itself.
    class LauncherRelease
    {
        public string Version;
        public string Url;
        // The download's SHA-256, or null when GitHub didn't give one.
        public string Sha256;
        // The release's page, where packages the launcher can't install itself are downloaded.
        public string Page;
        // The release's text on GitHub, or empty when it couldn't be read.
        public string Notes = "";
    }

    // One line of the health check.
    class Check
    {
        public string Name;
        public bool Ok;
        public string Detail;
    }

    // One time the macro ran, from history.json in the instance's folder. A run with no End is running now, or
    // the launcher closed while it ran.
    class Run
    {
        // Seconds since 1970.
        public long Start;
        public long? End;
        public string Version = "";
        // The macro process of a run Keep Running started, which tells it from the next one. null for the others.
        public string Birth;
        // Why it started (you, schedule, restart, link, keepRunning) and how it ended (closed, schedule, error, exited).
        public string Reason = "you", Result;
    }

    class Instance
    {
        public string Folder;
        public string Name;
        public string Path;
        // The folder of a Fuzzy Macro the user already had, for an instance added with Add Existing or found
        // automatically. null for instances the launcher installed itself. Removing such an instance leaves it alone.
        public string ExternalPath;
        // A daily run: start and stop times like 23:00, or null when the instance has no schedule.
        public string ScheduleStart, ScheduleStop;
        // Whether a scheduled start installs the newest commit first.
        public bool ScheduleUpdate;
        public string MacroPath { get { return ExternalPath ?? System.IO.Path.Combine(Path, "macro"); } }
        // What the macro prints while the launcher runs it.
        public string LogPath { get { return System.IO.Path.Combine(Path, "latest.log"); } }
        public string HistoryPath { get { return System.IO.Path.Combine(Path, "history.json"); } }
        // The macro writes its run state here as it changes.
        public string StatePath { get { return System.IO.Path.Combine(Path, "run_state"); } }

        // Read from the macro's files each time, since the macro can update itself. null when missing.
        public string Version
        {
            get
            {
                try
                {
                    var text = File.ReadAllText(System.IO.Path.Combine(MacroPath, "src", "webapp", "version.txt")).Trim();
                    return text.Length > 0 ? text : null;
                }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }
        }

        // The commit the files came from, or null. It's read from the macro's own record, which its window
        // shows after the version and its updater writes and removes too.
        public string Commit
        {
            get
            {
                MoveCommitNote(Path, MacroPath, CommitMarker(MacroPath));
                return ReadCommit(CommitMarker(MacroPath));
            }
        }

        public static string CommitMarker(string macro) { return System.IO.Path.Combine(macro, "src", "webapp", "updated_commit.txt"); }

        static string ReadTrimmed(string path)
        {
            try { return File.ReadAllText(path).Trim(); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        // A commit marker's id, or null when the file doesn't hold one.
        public static string ReadCommit(string marker)
        {
            var text = ReadTrimmed(marker);
            return text != null && Regex.IsMatch(text, "^[0-9a-fA-F]{7,40}$") ? text : null;
        }

        public static void WriteCommit(string sha, string marker)
        {
            File.WriteAllText(marker, sha.Substring(0, Math.Min(7, sha.Length)));
        }

        // Earlier launchers kept the commit in their own commit.txt, as "version id". It moves into the marker,
        // unless the macro has changed version since or has written the marker more recently.
        public static void MoveCommitNote(string folder, string macro, string marker)
        {
            var note = System.IO.Path.Combine(folder, "commit.txt");
            var text = ReadTrimmed(note);
            var version = ReadTrimmed(System.IO.Path.Combine(macro, "src", "webapp", "version.txt"));
            // Without the macro's files there's nothing to compare against yet.
            if (text == null || version == null) return;
            var parts = text.Split(' ');
            try
            {
                if (parts.Length == 2 && parts[0] == version
                    && (!File.Exists(marker) || File.GetLastWriteTimeUtc(marker) < File.GetLastWriteTimeUtc(note)))
                {
                    WriteCommit(parts[1], marker);
                }
                File.Delete(note);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static class Versions
    {
        static readonly Regex Pattern = new Regex(@"^(\d+)\.(\d+)\.(\d+)([A-Za-z]?)$");

        public static bool IsVersion(string text)
        {
            return text != null && Pattern.IsMatch(text);
        }

        // Versions look like 1.4.1 or 1.4.1b. A letter marks a beta of that version, so 1.4.1b < 1.4.1,
        // the same order the macro's own updater uses.
        public static int Compare(string a, string b)
        {
            var ma = Pattern.Match(a ?? "");
            var mb = Pattern.Match(b ?? "");
            if (!ma.Success || !mb.Success) return string.CompareOrdinal(a, b);
            for (int i = 1; i <= 3; i++)
            {
                int c = long.Parse(ma.Groups[i].Value).CompareTo(long.Parse(mb.Groups[i].Value));
                if (c != 0) return c;
            }
            string la = ma.Groups[4].Value, lb = mb.Groups[4].Value;
            if (la == lb) return 0;
            if (la.Length == 0) return 1;
            if (lb.Length == 0) return -1;
            return string.CompareOrdinal(la, lb);
        }
    }

    class Launcher
    {
        const string MacroRepo = "https://github.com/Fuzzy-Team/Fuzzy-Macro";
        const string MacroApi = "https://api.github.com/repos/Fuzzy-Team/Fuzzy-Macro";
        // The Linux launcher has its own branch and its own releases, tagged linux-v0.9.2, which are never the
        // repository's latest release. The macOS and Windows launchers update from that one.
        const string LauncherReleasesApi = "https://api.github.com/repos/Fuzzy-Team/Fuzzy-Macro-Launcher/releases?per_page=100";
        const string LauncherTag = "linux-v";
        // Names the macro's Linux branch. It's read from the launcher's Linux branch, so the macro's can be renamed
        // without a launcher release.
        const string ChannelUrl = "https://raw.githubusercontent.com/Fuzzy-Team/Fuzzy-Macro-Launcher/feat/linux-launcher/linux/channel.json";

        public readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify), "fuzzy-macro-launcher");
        // The Python environment every copy of Fuzzy Macro uses, run_macro.sh too.
        public static readonly string EnvironmentPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "fuzzy-macro-env");
        public static string PythonPath { get { return Path.Combine(EnvironmentPath, "bin", "python"); } }


        string InstancesPath { get { return Path.Combine(Root, "instances"); } }
        string Downloads { get { return Path.Combine(Root, "downloads"); } }

        public Launcher()
        {
            foreach (var folder in new[] { "instances", "downloads" }) Directory.CreateDirectory(Path.Combine(Root, folder));
        }

        #region Instances

        public List<Instance> Instances()
        {
            var instances = new List<Instance>();
            foreach (var path in Directory.GetDirectories(InstancesPath))
            {
                var folder = Path.GetFileName(path);
                if (!folder.StartsWith(".")) instances.Add(LoadInstance(folder));
            }
            return instances.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        Instance LoadInstance(string folder)
        {
            var instance = new Instance { Folder = folder, Path = Path.Combine(InstancesPath, folder), Name = folder };
            var info = ReadJson(Path.Combine(instance.Path, "instance.json")) as Dictionary<string, object>;
            object name;
            if (info != null && info.TryGetValue("name", out name) && name is string) instance.Name = (string)name;
            object macro;
            if (info != null && info.TryGetValue("macro", out macro) && macro is string) instance.ExternalPath = (string)macro;
            object schedule, start, stop;
            var times = info != null && info.TryGetValue("schedule", out schedule) ? schedule as Dictionary<string, object> : null;
            if (times != null && times.TryGetValue("start", out start) && start is string && times.TryGetValue("stop", out stop) && stop is string)
            {
                instance.ScheduleStart = (string)start;
                instance.ScheduleStop = (string)stop;
                object update;
                instance.ScheduleUpdate = times.TryGetValue("update", out update) && update is bool && (bool)update;
            }
            return instance;
        }

        public Instance CreateInstance(string name, string externalPath = null)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim().TrimEnd('.').TrimStart('.');
            if (cleaned.Length == 0) cleaned = "Fuzzy Macro";
            var folder = cleaned;
            for (int n = 2; Directory.Exists(Path.Combine(InstancesPath, folder)); n++) folder = cleaned + " " + n;
            var instance = new Instance { Folder = folder, Path = Path.Combine(InstancesPath, folder), Name = name, ExternalPath = externalPath };
            // With an external folder, the instance folder only holds the launcher's notes.
            Directory.CreateDirectory(externalPath != null ? instance.Path : instance.MacroPath);
            SaveInstance(instance);
            return instance;
        }

        #region Existing installations

        // A Fuzzy Macro folder has the files the launcher runs and reads the version from.
        static bool IsMacro(string path)
        {
            return File.Exists(Path.Combine(path, "src", "webapp", "version.txt")) && File.Exists(Path.Combine(path, "src", "main.py"));
        }

        // Whether that copy has the Linux version's files. The macOS and Windows releases don't.
        public static bool RunsOnLinux(string path)
        {
            return IsMacro(path) && File.Exists(Path.Combine(path, InstallerName));
        }

        static string Normal(string path)
        {
            var full = Path.GetFullPath(path);
            return full == "/" ? full : full.TrimEnd('/');
        }

        // Looks for Fuzzy Macro folders under root, depth folders down. A match isn't searched further.
        static void Search(string root, int depth, List<string> found)
        {
            if (RunsOnLinux(root))
            {
                found.Add(root);
                return;
            }
            if (depth == 0) return;
            string[] folders;
            try { folders = Directory.GetDirectories(root); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            foreach (var folder in folders)
            {
                var name = System.IO.Path.GetFileName(folder);
                if (name.StartsWith(".")) continue;
                // Links are skipped so a loop can't trap the search.
                try { if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue; }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                Search(folder, depth - 1, found);
            }
        }

        // Fuzzy Macro folders already on this computer that aren't instances yet (and weren't removed earlier). This
        // walks folders, so call it off the UI thread.
        public List<string> FindInstallations()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var found = new List<string>();
            // Downloads, the Desktop and Documents hold the unzipped folder, sometimes inside another folder.
            foreach (var folder in new[] { "Desktop", "Documents", "Downloads" }) Search(Path.Combine(home, folder), 3, found);
            Search(home, 1, found);

            var known = new HashSet<string>(StringComparer.Ordinal);
            object seen;
            if (Settings().TryGetValue("seen", out seen) && seen is object[]) foreach (var path in ((object[])seen).OfType<string>()) known.Add(path);
            foreach (var instance in Instances()) if (instance.ExternalPath != null) known.Add(instance.ExternalPath);
            var result = new List<string>();
            foreach (var path in found.Select(Normal))
            {
                if (!known.Contains(path) && !result.Contains(path, StringComparer.Ordinal)) result.Add(path);
            }
            return result;
        }

        // Makes instances of those folders, and remembers them so removing one keeps it gone.
        public List<Instance> AdoptInstallations(List<string> paths)
        {
            var adopted = new List<Instance>();
            foreach (var path in paths)
            {
                adopted.Add(CreateInstance(Path.GetFileName(path), path));
                Remember(path);
            }
            return adopted;
        }

        // An instance for a folder the user picked, or the one it already has.
        public Instance AddInstallation(string path)
        {
            var full = Normal(path);
            if (!RunsOnLinux(full)) throw new LauncherException("That folder doesn't have the Linux version of Fuzzy Macro in it. Pick the folder that holds run_macro.sh.");
            var existing = Instances().FirstOrDefault(i => i.ExternalPath == full);
            if (existing != null) return existing;
            var instance = CreateInstance(Path.GetFileName(full), full);
            Remember(full);
            return instance;
        }

        // Removing an instance later must not bring it back through the automatic search.
        void Remember(string path)
        {
            var settings = Settings();
            object seen;
            var list = settings.TryGetValue("seen", out seen) && seen is object[] ? ((object[])seen).OfType<string>().ToList() : new List<string>();
            list.Add(path);
            settings["seen"] = list;
            SaveSettings(settings);
        }

        #endregion

        public void Rename(Instance instance, string name)
        {
            instance.Name = name;
            SaveInstance(instance);
        }

        // Pass null for both to stop running the instance on a schedule.
        public void SetSchedule(Instance instance, string start, string stop, bool update)
        {
            instance.ScheduleStart = start;
            instance.ScheduleStop = stop;
            instance.ScheduleUpdate = start != null && update;
            SaveInstance(instance);
        }

        #region Run history

        static long Now()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        static bool IsNumber(object value)
        {
            return value is int || value is long || value is decimal || value is double;
        }

        // Each time the macro ran, oldest first. The last 50 are kept.
        public List<Run> Runs(Instance instance)
        {
            var runs = new List<Run>();
            var list = ReadJson(instance.HistoryPath) as object[];
            if (list == null) return runs;
            foreach (var item in list.OfType<Dictionary<string, object>>())
            {
                object start, end, version, reason, result, birth;
                if (!item.TryGetValue("start", out start) || !IsNumber(start)) continue;
                var run = new Run { Start = Convert.ToInt64(start) };
                if (item.TryGetValue("end", out end) && IsNumber(end)) run.End = Convert.ToInt64(end);
                if (item.TryGetValue("version", out version) && version is string) run.Version = (string)version;
                if (item.TryGetValue("reason", out reason) && reason is string) run.Reason = (string)reason;
                if (item.TryGetValue("result", out result) && result is string) run.Result = (string)result;
                if (item.TryGetValue("birth", out birth) && birth is string) run.Birth = (string)birth;
                runs.Add(run);
            }
            return runs;
        }

        void SaveRuns(Instance instance, List<Run> runs)
        {
            var list = runs.Select(run =>
            {
                var item = new Dictionary<string, object> { { "start", run.Start }, { "version", run.Version }, { "reason", run.Reason } };
                if (run.End != null) item["end"] = run.End.Value;
                if (run.Result != null) item["result"] = run.Result;
                if (run.Birth != null) item["birth"] = run.Birth;
                return item;
            }).ToList();
            try { File.WriteAllText(instance.HistoryPath, Json.Write(list)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // A run Keep Running started, once for each process. It may have started before the launcher opened.
        public void BeginKeptRun(Instance instance, string birth)
        {
            var runs = Runs(instance);
            if (runs.Count > 0 && runs[runs.Count - 1].End == null && runs[runs.Count - 1].Birth == birth) return;
            AddRun(instance, runs, new Run { Start = Now() - MacroProcess.Age(birth), Version = instance.Version ?? "", Reason = "keepRunning", Birth = birth });
        }

        // A run is written when it starts and finished when it ends.
        public void BeginRun(Instance instance, string reason)
        {
            AddRun(instance, Runs(instance), new Run { Start = Now(), Version = instance.Version ?? "", Reason = reason ?? "you" });
        }

        void AddRun(Instance instance, List<Run> runs, Run run)
        {
            runs.Add(run);
            if (runs.Count > 50) runs.RemoveRange(0, runs.Count - 50);
            SaveRuns(instance, runs);
        }

        public void EndRun(Instance instance, string result)
        {
            var runs = Runs(instance);
            if (runs.Count == 0 || runs[runs.Count - 1].End != null) return;
            runs[runs.Count - 1].End = Now();
            runs[runs.Count - 1].Result = result;
            SaveRuns(instance, runs);
        }

        static string Duration(long seconds)
        {
            seconds = Math.Max(0, seconds);
            long hours = seconds / 3600, minutes = seconds % 3600 / 60;
            if (hours > 0) return hours + "h " + minutes + "m";
            if (minutes > 0) return minutes + "m";
            return seconds + "s";
        }

        // A run as two lines: when it ran, and how it started and ended.
        public static string[] RunLines(Run run, bool runningNow)
        {
            var head = new List<string> { DateTimeOffset.FromUnixTimeSeconds(run.Start).LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) };
            if (run.End != null) head.Add(Duration(run.End.Value - run.Start));
            else if (runningNow) head.Add(Duration(Now() - run.Start));
            if (run.Version.Length > 0) head.Add(run.Version);
            var started = new Dictionary<string, string>
            {
                { "schedule", "Started by the schedule" }, { "restart", "Started again after an error" }, { "link", "Started from a link" },
                { "keepRunning", "Started by Keep Running" },
            };
            var ended = new Dictionary<string, string>
            {
                { "closed", "Closed" }, { "schedule", "Closed on schedule" }, { "error", "Stopped with an error" }, { "exited", "Ended on its own" },
            };
            string began, how;
            if (!started.TryGetValue(run.Reason ?? "", out began)) began = "Started by you";
            if (run.Result == null || !ended.TryGetValue(run.Result, out how)) how = runningNow ? "Running now" : "The launcher closed while it ran";
            return new[] { string.Join("  ·  ", head), began + ". " + how + "." };
        }

        #endregion

        void SaveInstance(Instance instance)
        {
            var info = new Dictionary<string, object> { { "name", instance.Name } };
            if (instance.ExternalPath != null) info["macro"] = instance.ExternalPath;
            if (instance.ScheduleStart != null && instance.ScheduleStop != null)
            {
                var schedule = new Dictionary<string, object> { { "start", instance.ScheduleStart }, { "stop", instance.ScheduleStop } };
                if (instance.ScheduleUpdate) schedule["update"] = true;
                info["schedule"] = schedule;
            }
            File.WriteAllText(Path.Combine(instance.Path, "instance.json"), Json.Write(info));
        }

        public void Recycle(Instance instance)
        {
            // An instance for a copy the user already had keeps its folder, so its service would go on starting it.
            if (KeepRunning.IsOn(instance)) KeepRunning.TurnOff(instance);
            RecycleFolder(instance.Path);
        }

        // Moves the folder to the Trash the way the desktop does. gio knows the Trash of every drive; without it, only
        // the one in the home folder is used.
        static void RecycleFolder(string path)
        {
            if (Output("gio", "trash", "--", path) != null) return;
            var trash = Path.Combine(Path.GetDirectoryName(DataPath("x")), "Trash");
            var name = Path.GetFileName(path);
            Directory.CreateDirectory(Path.Combine(trash, "files"));
            Directory.CreateDirectory(Path.Combine(trash, "info"));
            string free = name;
            for (int n = 2; Directory.Exists(Path.Combine(trash, "files", free)) || File.Exists(Path.Combine(trash, "info", free + ".trashinfo")); n++) free = name + " " + n;
            var info = Path.Combine(trash, "info", free + ".trashinfo");
            File.WriteAllText(info, "[Trash Info]\nPath=" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString))
                + "\nDeletionDate=" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "\n");
            try { Directory.Move(path, Path.Combine(trash, "files", free)); }
            catch
            {
                File.Delete(info);
                throw;
            }
        }

        public Dictionary<string, object> Settings()
        {
            return ReadJson(Path.Combine(Root, "launcher.json")) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        public void SaveSettings(Dictionary<string, object> settings)
        {
            File.WriteAllText(Path.Combine(Root, "launcher.json"), Json.Write(settings));
        }

        // An on/off setting in launcher.json, and what it is before the user changes it.
        public bool BoolSetting(string key, bool fallback)
        {
            object value;
            return Settings().TryGetValue(key, out value) && value is bool ? (bool)value : fallback;
        }

        public void SetBoolSetting(string key, bool on)
        {
            lock (SyncLock)
            {
                var settings = Settings();
                settings[key] = on;
                SaveSettings(settings);
            }
        }

        // The versions the user was already told about, like 1.4.1 or "launcher 0.3.1".
        public List<string> Notified()
        {
            object told;
            return Settings().TryGetValue("notified", out told) && told is object[] ? ((object[])told).OfType<string>().ToList() : new List<string>();
        }

        public void SetNotified(List<string> told)
        {
            lock (SyncLock)
            {
                var settings = Settings();
                settings["notified"] = told;
                SaveSettings(settings);
            }
        }

        // What the Remote bridge was last told about updates.
        string sharedUpdates;

        // Writes which instances have a newer version, by folder, and the last update from the Remote dashboard for the
        // Remote bridge. A write that fails is tried again on the next call.
        public void ShareUpdates(Dictionary<string, object> updates, Dictionary<string, object> last)
        {
            if (!File.Exists(Path.Combine(InstancesPath, "remote-computer-id"))) return;
            var text = Json.Write(new Dictionary<string, object> { { "updates", updates }, { "last", last } });
            if (text == sharedUpdates) return;
            var path = Path.Combine(InstancesPath, "remote-updates.json");
            try
            {
                // Swapped in whole, since the bridge may be reading it.
                File.WriteAllText(path + ".tmp", text);
                File.Move(path + ".tmp", path, true);
                sharedUpdates = text;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        #region Open at login and links

        const string DesktopName = "fuzzy-macro-launcher.desktop";

        const string FlatpakId = "com.fuzzymacro.Launcher";

        static string ExePath
        {
            get { return Environment.ProcessPath; }
        }

        // How this copy was installed, from the file linux/package.sh puts beside it: deb, rpm, pacman, appimage or
        // flatpak. null for install.sh's.
        static readonly string Package = ReadPackage();

        static string ReadPackage()
        {
            try { return File.ReadAllText(Path.Combine(Path.GetDirectoryName(ExePath), "package")).Trim(); }
            catch (IOException) { return null; }
        }

        // Whether the system's package manager installed this copy, so only it can replace the files.
        public static bool SystemPackage { get { return Package == "deb" || Package == "rpm" || Package == "pacman"; } }

        public static string IconName { get { return Package == "flatpak" ? FlatpakId : "fuzzy-macro-launcher"; } }

        // What opens this copy from outside: the program, then its arguments. An AppImage's program is in a folder that's
        // only there while it runs, and a Flatpak's folder changes with each update.
        static string[] OpenCommand
        {
            get
            {
                if (Package == "flatpak") return new[] { "flatpak", "run", FlatpakId };
                return new[] { Package == "appimage" ? Environment.GetEnvironmentVariable("APPIMAGE") ?? ExePath : ExePath };
            }
        }

        // Starts this copy again after an update. It waits for the running one to close.
        public static void Reopen()
        {
            Process.Start(new ProcessStartInfo(OpenCommand[0], OpenCommand.Skip(1).Append("--restarted")) { UseShellExecute = false });
        }

        // A path in ~/.local/share, or where XDG_DATA_HOME puts it.
        static string DataPath(params string[] parts)
        {
            return Path.Combine(parts.Prepend(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify)).ToArray());
        }

        static string AutostartPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
                    "autostart", DesktopName);
            }
        }

        // The Exec line quotes the path, where these characters need a backslash and % is doubled.
        static string DesktopEntry(string argument)
        {
            var command = string.Join(" ", OpenCommand.Select(part => "\"" + Regex.Replace(part, "([\"`$\\\\])", "\\$1").Replace("\\", "\\\\").Replace("%", "%%") + "\""));
            return "[Desktop Entry]\nType=Application\nName=Fuzzy Macro Launcher\nComment=Install and run Fuzzy Macro\nExec=" + command + " " + argument
                + "\nIcon=" + IconName + "\nTerminal=false\nCategories=Game;Utility;\nStartupWMClass=fuzzy-macro-launcher\n";
        }

        // Whether the launcher opens when you sign in.
        public bool OpensAtLogin
        {
            get { return File.Exists(AutostartPath); }
            set
            {
                if (!value)
                {
                    File.Delete(AutostartPath);
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(AutostartPath));
                File.WriteAllText(AutostartPath, DesktopEntry("--login"));
            }
        }

        // Puts the launcher in the app menu and makes fuzzylauncher:// links open it. It's done each time the launcher
        // opens in case it moved. The other packages bring their own files for this.
        public static void RegisterLinks()
        {
            if (!OperatingSystem.IsLinux() || Package != null && Package != "appimage") return;
            try
            {
                var icon = DataPath("icons", "hicolor", "256x256", "apps", "fuzzy-macro-launcher.png");
                Directory.CreateDirectory(Path.GetDirectoryName(icon));
                using (var source = typeof(Launcher).Assembly.GetManifestResourceStream("icon.png"))
                using (var output = File.Create(icon)) source.CopyTo(output);
                var entry = DataPath("applications", DesktopName);
                var text = DesktopEntry("%u") + "MimeType=x-scheme-handler/fuzzylauncher;\n";
                Directory.CreateDirectory(Path.GetDirectoryName(entry));
                if (File.Exists(entry) && File.ReadAllText(entry) == text) return;
                File.WriteAllText(entry, text);
                Output("update-desktop-database", Path.GetDirectoryName(entry));
                Output("xdg-mime", "default", DesktopName, "x-scheme-handler/fuzzylauncher");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        #endregion

        #endregion

        #region Network and files

        // What a refused request says. GitHub answers 403 or 429 once an internet connection has used up its requests.
        static LauncherException StatusError(HttpWebResponse response)
        {
            var status = (int)response.StatusCode;
            if (status == 429 || (status == 403 && (response.Headers["X-RateLimit-Remaining"] == "0" || response.Headers["Retry-After"] != null)))
                return new LauncherException("GitHub is limiting requests from your internet connection. Wait up to an hour, then try again. A VPN or shared network can cause this.");
            return new LauncherException("The server answered with error " + status + ".");
        }

        static HttpWebResponse Open(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Fuzzy-Macro-Launcher";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 60000;
            try
            {
                return (HttpWebResponse)request.GetResponse();
            }
            catch (WebException e)
            {
                var response = e.Response as HttpWebResponse;
                if (response != null) throw StatusError(response);
                throw new LauncherException("Couldn't reach GitHub. Check your internet connection.");
            }
        }

        static string GetText(string url)
        {
            using (var response = Open(url))
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        // GitHub's API answers an anonymous caller 60 times an hour. The last answer is kept with its ETag, which
        // GitHub counts for nothing when nothing changed, and it's used when the limit or the connection stops a
        // new one.
        static string GetCachedText(string url, string cachePath)
        {
            var etagPath = cachePath + ".etag";
            string cached = null, etag = null;
            try
            {
                cached = File.ReadAllText(cachePath, Encoding.UTF8);
                etag = File.ReadAllText(etagPath, Encoding.UTF8);
            }
            catch (IOException) { }
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Fuzzy-Macro-Launcher";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 60000;
            if (cached != null && !string.IsNullOrEmpty(etag)) request.Headers[HttpRequestHeader.IfNoneMatch] = etag;
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    var text = reader.ReadToEnd();
                    var fresh = response.Headers[HttpResponseHeader.ETag];
                    if (!string.IsNullOrEmpty(fresh))
                    {
                        File.WriteAllText(cachePath, text, Encoding.UTF8);
                        File.WriteAllText(etagPath, fresh, Encoding.UTF8);
                    }
                    return text;
                }
            }
            catch (WebException e)
            {
                // A 304 arrives as an exception here, and a limit or a lost connection isn't worth an error
                // with an earlier answer on hand. A 404 means the branch is gone, which an old answer would hide.
                var response = e.Response as HttpWebResponse;
                if (cached != null && (response == null || response.StatusCode != HttpStatusCode.NotFound)) return cached;
                if (response != null) throw StatusError(response);
                throw new LauncherException("Couldn't reach GitHub. Check your internet connection.");
            }
        }

        static void Download(string url, string destination, string message, Progress progress)
        {
            progress(-1, message);
            var part = destination + ".part";
            using (var response = Open(url))
            using (var input = response.GetResponseStream())
            using (var output = File.Create(part))
            {
                long total = response.ContentLength, done = 0;
                var buffer = new byte[1 << 16];
                int read, shown = -1;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    done += read;
                    if (total > 0 && (int)(done * 100 / total) != shown)
                    {
                        shown = (int)(done * 100 / total);
                        progress((double)done / total, message);
                    }
                }
            }
            if (File.Exists(destination)) File.Delete(destination);
            File.Move(part, destination);
        }

        static object ReadJson(string path)
        {
            try { return Json.Read(File.ReadAllText(path)); }
            catch (Exception) { return null; }
        }

        static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var file = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
            }
        }

        // Regular files under root, as relative paths with "/".
        static List<string> ListFiles(string root)
        {
            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(path => path.Substring(root.Length + 1)).ToList();
        }

        // The program's output, or null when it fails or isn't installed.
        internal static string Output(string program, params string[] arguments)
        {
            var info = new ProcessStartInfo(program, arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            try
            {
                using (var process = Process.Start(info))
                {
                    process.ErrorDataReceived += (s, e) => { };
                    process.BeginErrorReadLine();
                    var text = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    return process.ExitCode == 0 ? text : null;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }

        static bool OnPath(string program)
        {
            return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(folder => folder.Length > 0 && File.Exists(Path.Combine(folder, program)));
        }

        static void DeleteFolder(string path)
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }

        #endregion

        #region Log and debug export

        // The log's text from offset on, without a character cut off at either end. next is where the following
        // read starts. The macro may be writing, so the file is opened shared. Clearing the log while the macro
        // writes can leave blank bytes before its next lines, which are dropped.
        public static string ReadLog(string path, long offset, out long next)
        {
            next = offset;
            byte[] data;
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    file.Seek(offset, SeekOrigin.Begin);
                    data = new byte[Math.Max(0, file.Length - offset)];
                    int read = 0, count;
                    while (read < data.Length && (count = file.Read(data, read, data.Length - read)) > 0) read += count;
                    if (read < data.Length) Array.Resize(ref data, read);
                }
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }

            int start = 0, end = data.Length;
            // A read that starts mid-file may start inside a character, and one that ends may end inside one.
            while (start < end && start < 3 && (data[start] & 0xC0) == 0x80) start++;
            for (int i = end; i > start && i + 4 > end; i--)
            {
                var b = data[i - 1];
                if ((b & 0xC0) == 0x80) continue;
                int length = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
                if (end - (i - 1) < length) end = i - 1;
                break;
            }
            next = offset + end;
            return new string(Encoding.UTF8.GetString(data, start, end - start).Where(c => c != '\0').ToArray());
        }

        // Empties the log. The macro can have it open.
        public static void ClearLog(string path)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) file.SetLength(0);
        }

        // The webhook, bot token and private server links a profile can hold. The macro's own profile export
        // empties the same ones.
        static bool IsSensitiveSetting(string key, string value)
        {
            return key == "discord_bot_token" || key == "webhook_link" || key == "field_alt_webhook"
                || key == "pattern_sync_webhook"
                || (key.StartsWith("tad_alt_", StringComparison.Ordinal) && key.EndsWith("_webhook", StringComparison.Ordinal))
                || key.Contains("private_server_link")
                || (key.StartsWith("route_", StringComparison.Ordinal) && value.StartsWith("https://", StringComparison.Ordinal));
        }

        // A settings file with its sensitive values emptied. Lines are key=value.
        static string ScrubSettings(string text)
        {
            var lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int equals = lines[i].IndexOf('=');
                if (equals < 0) continue;
                var key = lines[i].Substring(0, equals);
                if (IsSensitiveSetting(key, lines[i].Substring(equals + 1))) lines[i] = key + "=" + (lines[i].EndsWith("\r") ? "\r" : "");
            }
            return string.Join("\n", lines);
        }

        static void AddText(ZipArchive zip, string name, string text)
        {
            var bytes = new UTF8Encoding(false).GetBytes(text);
            using (var stream = zip.CreateEntry(name).Open()) stream.Write(bytes, 0, bytes.Length);
        }

        // A zip for support with the profile, log and system info, which works even when the macro won't start.
        // usage, when given, is a CSV of the macro's CPU and memory use while it ran, saved as usage.csv.
        public void ExportDebug(Instance instance, string zipPath, string usage)
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                // The profile as saved, so a profile the macro can't load is still in it.
                var macro = instance.MacroPath;
                string current = "";
                try { current = File.ReadAllText(Path.Combine(macro, "src", "data", "user", "current_profile.txt")).Trim(); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                var name = current.Length > 0 && current.IndexOfAny(new[] { '/', '\\' }) < 0 && !current.Contains("..") ? current : "default";
                var profile = Path.Combine(macro, "settings", "profiles", name);
                if (Directory.Exists(profile))
                {
                    foreach (var file in new[] { "settings.txt", "generalsettings.txt", "fields.txt" })
                    {
                        string text;
                        try { text = File.ReadAllText(Path.Combine(profile, file)); }
                        catch (IOException) { continue; }
                        catch (UnauthorizedAccessException) { continue; }
                        AddText(zip, "profile/" + name + "/" + file, file == "fields.txt" ? text : ScrubSettings(text));
                    }
                }
                else
                {
                    AddText(zip, "profile_export_error.txt", "Profile '" + name + "' not found");
                }

                long next;
                if (File.Exists(instance.LogPath)) AddText(zip, "latest.log", ReadLog(instance.LogPath, 0, out next));

                var python = (Output(PythonPath, "--version") ?? "").Trim().Replace("Python ", "");
                var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1e9;
                AddText(zip, "system_info.txt", "platform=" + SystemName() + "\nkernel=" + Environment.OSVersion.VersionString + "\ndesktop=" + Desktop() + "\nmachine=" + RuntimeInformation.OSArchitecture + "\ncpu_cores=" + Environment.ProcessorCount
                    + "\nmemory_gb=" + memory.ToString("0.0", CultureInfo.InvariantCulture) + "\npython_version="
                    + (python.Length > 0 ? python : "missing") + "\nmacro_version=" + (instance.Version ?? "files missing") + "\nmacro_commit=" + (instance.Commit ?? "unknown") + "\nlauncher_version="
                    + LauncherVersion + "\ninstance=" + instance.Name + "\n");
                if (!string.IsNullOrEmpty(usage)) AddText(zip, "usage.csv", usage);
            }
        }

        #endregion

        #region Duplicate

        static void CopyFolder(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            foreach (var folder in Directory.GetDirectories(source)) CopyFolder(folder, Path.Combine(target, Path.GetFileName(folder)));
        }

        // A copy of the instance's macro, profiles and settings as a new instance. This copies files, so call it
        // off the UI thread.
        public Instance DuplicateInstance(Instance instance)
        {
            var copy = CreateInstance(instance.Name + " copy");
            try
            {
                // The new instance's empty macro folder makes way for the copy.
                DeleteFolder(copy.MacroPath);
                CopyFolder(instance.MacroPath, copy.MacroPath);
                var shipped = Path.Combine(instance.Path, "shipped.txt");
                if (File.Exists(shipped)) File.Copy(shipped, Path.Combine(copy.Path, "shipped.txt"));
            }
            catch
            {
                DeleteFolder(copy.Path);
                throw;
            }
            return copy;
        }

        #endregion

        #region Going back

        static string PreviousPath(Instance instance)
        {
            return Path.Combine(instance.Path, "previous");
        }

        // Copies the files the instance's version shipped, not the user's, into folder\macro, with its commit.
        static bool Snapshot(Instance instance, string folder)
        {
            DeleteFolder(folder);
            var macro = instance.MacroPath;
            var target = Path.Combine(folder, "macro");
            var shippedPath = Path.Combine(instance.Path, "shipped.txt");
            try
            {
                var shipped = File.Exists(shippedPath) ? File.ReadAllLines(shippedPath).Where(line => line.Length > 0).ToList() : new List<string>();
                foreach (var relative in shipped.Count > 0 ? shipped : ListFiles(macro))
                {
                    if (IsUserData(relative) || relative.Contains("..")) continue;
                    // Hidden folders like .git, and Python's caches, aren't part of the version.
                    if (relative.StartsWith(".") || relative.Contains("/.") || relative.Contains("__pycache__")) continue;
                    var source = Path.Combine(macro, relative);
                    if (!File.Exists(source)) continue;
                    var copy = Path.Combine(target, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(copy));
                    File.Copy(source, copy, true);
                }
                if (!IsMacro(target))
                {
                    DeleteFolder(folder);
                    return false;
                }
                var commit = instance.Commit;
                if (commit != null) Instance.WriteCommit(commit, Path.Combine(folder, "updated_commit.txt"));
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                DeleteFolder(folder);
                return false;
            }
        }

        // Before another version goes in, the current one is kept. If it can't be, the install goes ahead anyway.
        void KeepPreviousOf(Instance instance)
        {
            var previous = PreviousPath(instance);
            var fresh = previous + ".new";
            if (!Snapshot(instance, fresh)) return;
            try
            {
                DeleteFolder(previous);
                Directory.Move(fresh, previous);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                DeleteFolder(fresh);
            }
        }

        // The version kept, like 1.4.0, or null when there's none to go back to.
        public string PreviousVersionOf(Instance instance)
        {
            var previous = PreviousPath(instance);
            string version;
            try
            {
                version = File.ReadAllText(Path.Combine(previous, "macro", "src", "webapp", "version.txt")).Trim();
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            if (version.Length == 0) return null;
            var marker = Path.Combine(previous, "updated_commit.txt");
            Instance.MoveCommitNote(previous, Path.Combine(previous, "macro"), marker);
            var commit = Instance.ReadCommit(marker);
            // Nothing to go back to when it's the same as what's installed.
            if (version == (instance.Version ?? "") && commit == instance.Commit) return null;
            return commit != null ? version + ", commit " + commit.Substring(0, 7) : version;
        }

        // Puts the kept version back, keeping the current one in its place. The user's profiles and patterns stay.
        public void GoBack(Instance instance, Progress progress)
        {
            var previous = PreviousPath(instance);
            var current = previous + ".new";
            progress(-1, "Keeping the current version");
            if (!Snapshot(instance, current))
            {
                throw new LauncherException("The launcher couldn't keep a copy of the current version, so nothing changed. Check there's free disk space.");
            }
            progress(-1, "Installing files");
            try
            {
                CopyRelease(Path.Combine(previous, "macro"), instance);
            }
            catch
            {
                DeleteFolder(current);
                throw;
            }
            var marker = Path.Combine(previous, "updated_commit.txt");
            Instance.MoveCommitNote(previous, Path.Combine(previous, "macro"), marker);
            File.Delete(Instance.CommitMarker(instance.MacroPath));
            if (File.Exists(marker)) File.Copy(marker, Instance.CommitMarker(instance.MacroPath));
            // A note that hasn't moved yet belongs to the version just replaced.
            File.Delete(Path.Combine(instance.Path, "commit.txt"));
            // The version it was on becomes the one to go back to.
            DeleteFolder(previous);
            Directory.Move(current, previous);
        }

        #endregion

        #region Backups

        // A zip of the instance's whole Fuzzy Macro folder, profiles and patterns included. Files the macro has open
        // are read shared, so a backup works while it runs.
        public void BackUp(Instance instance, string zipPath)
        {
            var macro = instance.MacroPath;
            if (!IsMacro(macro)) throw new LauncherException("This instance's files are missing, so there's nothing to back up.");
            if (File.Exists(zipPath)) File.Delete(zipPath);
            var top = Path.GetFileName(macro.TrimEnd('/'));
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var relative in ListFiles(macro))
                {
                    var path = Path.Combine(macro, relative);
                    var entry = zip.CreateEntry(top + "/" + relative, CompressionLevel.Optimal);
                    // Profile syncing goes by file dates, so a restored backup keeps them.
                    var date = File.GetLastWriteTime(path);
                    // The scripts stay runnable in a restored backup.
                    entry.ExternalAttributes = (0x8000 | (int)File.GetUnixFileMode(path)) << 16;
                    entry.LastWriteTime = date.Year >= 1980 ? date : new DateTime(1980, 1, 1);
                    using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var output = entry.Open())
                    {
                        input.CopyTo(output);
                    }
                }
            }
        }

        // A new instance from a backup, named after the zip. This copies files, so call it off the UI thread.
        public Instance RestoreBackup(string zipPath)
        {
            var folder = Path.Combine(Downloads, Guid.NewGuid().ToString("N"));
            const string notBackup = "That zip isn't a backup of Fuzzy Macro.";
            try
            {
                try { ZipFile.ExtractToDirectory(zipPath, folder); }
                catch (Exception e) when (e is InvalidDataException || e is IOException || e is UnauthorizedAccessException || e is NotSupportedException)
                {
                    throw new LauncherException(notBackup);
                }
                // The Fuzzy Macro folder is the zip's top folder, or the zip itself.
                var found = IsMacro(folder) ? folder : null;
                foreach (var path in Directory.GetDirectories(folder))
                {
                    if (found == null && !Path.GetFileName(path).StartsWith(".") && IsMacro(path)) found = path;
                }
                if (found == null) throw new LauncherException(notBackup);
                var instance = CreateInstance(Path.GetFileNameWithoutExtension(zipPath));
                try
                {
                    DeleteFolder(instance.MacroPath);
                    Directory.Move(found, instance.MacroPath);
                }
                catch
                {
                    DeleteFolder(instance.Path);
                    throw;
                }
                return instance;
            }
            finally
            {
                DeleteFolder(folder);
            }
        }

        #endregion

        #region Profiles

        static string ProfilesPath(Instance instance)
        {
            return Path.Combine(instance.MacroPath, "settings", "profiles");
        }

        // The folder in an unpacked zip that holds the profile folders: its "profiles" folder when it has one.
        static string ProfileRoot(string unpacked)
        {
            var inner = Path.Combine(unpacked, "profiles");
            return Directory.Exists(inner) ? inner : unpacked;
        }

        // Saves all of the instance's profiles to a zip.
        public void ExportProfiles(Instance instance, string zipPath)
        {
            var profiles = ProfilesPath(instance);
            if (!Directory.Exists(profiles) || Directory.GetFileSystemEntries(profiles).Length == 0)
            {
                throw new LauncherException("This instance has no profiles yet. Launch Fuzzy Macro once to create them.");
            }
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(profiles, zipPath, CompressionLevel.Optimal, true);
        }

        // The folder the zip was unpacked into. Throws when it holds no profiles. Delete it when done.
        public string UnpackProfiles(string zipPath)
        {
            var folder = Path.Combine(Downloads, Guid.NewGuid().ToString("N"));
            try
            {
                ZipFile.ExtractToDirectory(zipPath, folder);
            }
            catch (InvalidDataException)
            {
                DeleteFolder(folder);
                throw new LauncherException("That file isn't a zip the launcher can read.");
            }
            if (ProfileNames(folder).Count == 0)
            {
                DeleteFolder(folder);
                throw new LauncherException("That zip doesn't hold any profiles.");
            }
            return folder;
        }

        // A profile is a folder with its settings in it.
        static List<string> NamesIn(string root)
        {
            if (!Directory.Exists(root)) return new List<string>();
            return Directory.GetDirectories(root).Select(Path.GetFileName)
                .Where(name => !name.StartsWith(".") && (File.Exists(Path.Combine(root, name, "settings.txt"))
                                                        || File.Exists(Path.Combine(root, name, "generalsettings.txt")))).ToList();
        }

        public List<string> ProfileNames(string unpacked)
        {
            return NamesIn(ProfileRoot(unpacked));
        }

        public List<string> ProfileNamesFor(Instance instance)
        {
            return NamesIn(ProfilesPath(instance));
        }

        public bool HasProfile(Instance instance, string name)
        {
            return Directory.Exists(Path.Combine(ProfilesPath(instance), name));
        }

        // Adds the unpacked profiles to the instance. Profiles it already has go to the Trash first.
        public void ImportProfiles(string unpacked, Instance instance)
        {
            var root = ProfileRoot(unpacked);
            var profiles = ProfilesPath(instance);
            Directory.CreateDirectory(profiles);
            foreach (var name in ProfileNames(unpacked))
            {
                var target = Path.Combine(profiles, name);
                if (Directory.Exists(target)) RecycleFolder(target);
                CopyFolder(Path.Combine(root, name), target);
                // Imported files count as new, so syncing doesn't put another instance's older copy over them.
                foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            }
        }

        static readonly object SyncLock = new object();

        // Which instances share each profile, and how: profileLinks in the settings maps a profile's name to
        // a dictionary of instance folder to "both", "send" or "receive". An instance that isn't there doesn't
        // share it. Returns null when it doesn't.
        public string SyncMode(string profile, Instance instance)
        {
            object links, modes, mode = null;
            if (Settings().TryGetValue("profileLinks", out links))
            {
                var all = links as Dictionary<string, object>;
                if (all != null && all.TryGetValue(profile, out modes))
                {
                    var forProfile = modes as Dictionary<string, object>;
                    if (forProfile != null) forProfile.TryGetValue(instance.Folder, out mode);
                }
            }
            return mode as string;
        }

        // Pass null to stop sharing the profile from this instance.
        public void SetSyncMode(string profile, Instance instance, string mode)
        {
            lock (SyncLock)
            {
                var settings = Settings();
                object value;
                var links = settings.TryGetValue("profileLinks", out value) ? value as Dictionary<string, object> : null;
                if (links == null) links = new Dictionary<string, object>();
                var modes = links.TryGetValue(profile, out value) ? value as Dictionary<string, object> : null;
                if (modes == null) modes = new Dictionary<string, object>();
                if (mode != null) modes[instance.Folder] = mode;
                else modes.Remove(instance.Folder);
                if (modes.Count > 0) links[profile] = modes;
                else links.Remove(profile);
                settings["profileLinks"] = links;
                SaveSettings(settings);
            }
        }

        // Moves the profile to the Trash and stops sharing it from this instance.
        public void DeleteProfile(string name, Instance instance)
        {
            RecycleFolder(Path.Combine(ProfilesPath(instance), name));
            SetSyncMode(name, instance, null);
        }

        // For each shared profile, the newest copy of each of its files among the instances that send it goes
        // to the ones that receive it, leaving out the instance in skipFolder, which is running. A file is only
        // replaced by a newer one, and nothing is deleted. Returns how many profiles changed.
        public int SyncProfiles(string skipFolder)
        {
            lock (SyncLock)
            {
                object value;
                var links = Settings().TryGetValue("profileLinks", out value) ? value as Dictionary<string, object> : null;
                if (links == null) return 0;
                var byFolder = Instances().Where(i => Directory.Exists(i.MacroPath)).ToDictionary(i => i.Folder);
                var changed = new HashSet<string>();
                foreach (var link in links)
                {
                    var modes = link.Value as Dictionary<string, object>;
                    if (modes == null) continue;
                    // The newest copy of each file among the instances that send it, and the folder it's in.
                    var newest = new Dictionary<string, KeyValuePair<DateTime, string>>();
                    foreach (var mode in modes)
                    {
                        Instance instance;
                        if (!byFolder.TryGetValue(mode.Key, out instance) || (mode.Value as string) == "receive") continue;
                        var root = Path.Combine(ProfilesPath(instance), link.Key);
                        if (!Directory.Exists(root)) continue;
                        foreach (var relative in ListFiles(root))
                        {
                            var date = File.GetLastWriteTimeUtc(Path.Combine(root, relative));
                            KeyValuePair<DateTime, string> best;
                            if (!newest.TryGetValue(relative, out best) || date > best.Key) newest[relative] = new KeyValuePair<DateTime, string>(date, root);
                        }
                    }
                    foreach (var mode in modes)
                    {
                        Instance instance;
                        if (!byFolder.TryGetValue(mode.Key, out instance) || (mode.Value as string) == "send" || instance.Folder == skipFolder) continue;
                        var root = Path.Combine(ProfilesPath(instance), link.Key);
                        foreach (var entry in newest)
                        {
                            if (entry.Value.Value == root) continue;
                            var target = Path.Combine(root, entry.Key);
                            var exists = File.Exists(target);
                            if (exists && (entry.Value.Key - File.GetLastWriteTimeUtc(target)).TotalSeconds <= 1) continue;
                            // Copied beside it first, so a copy that fails leaves the profile as it was.
                            var temporary = target + ".sync";
                            try
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(target));
                                File.Copy(Path.Combine(entry.Value.Value, entry.Key), temporary, true);
                                File.SetLastWriteTimeUtc(temporary, entry.Value.Key);
                                if (exists) File.Replace(temporary, target, null);
                                else File.Move(temporary, target);
                                changed.Add(link.Key);
                            }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                        }
                    }
                }
                return changed.Count;
            }
        }

        #endregion

        #region Health check

        // The apps that run Roblox, by Flatpak and by the command their other packages install. Sober only comes as a
        // Flatpak, and only Cordial has ARM packages.
        static readonly (string Name, string Flatpak, string Command)[] RobloxApps =
        {
            ("Sober", "org.vinegarhq.Sober", null),
            ("Cordial", "io.github.luohoa97.Cordial", "cordial"),
            ("Nightcap", "io.github.CoderDayton.nightcap", "mocktail"),
        };

        // What's working and what isn't, for the instance. This runs tools, so call it off the UI thread.
        public List<Check> HealthCheck(Instance instance)
        {
            var checks = new List<Check>();
            var version = instance.Version;
            bool linux = RunsOnLinux(instance.MacroPath);
            checks.Add(new Check
            {
                Name = "Fuzzy Macro files",
                Ok = version != null && linux,
                Detail = version == null ? "The files are missing. Change Version or Repair Install puts them back."
                    : linux ? "Version " + version : "Version " + version + " isn't the Linux version. Repair Install puts the Linux version in.",
            });
            bool supported = RuntimeInformation.OSArchitecture == Architecture.X64 || RuntimeInformation.OSArchitecture == Architecture.Arm64;
            checks.Add(new Check
            {
                Name = "This computer",
                Ok = supported,
                Detail = supported ? SystemName() + ", " + Desktop() : "Fuzzy Macro needs a 64-bit Intel, AMD or ARM processor.",
            });

            if (!Directory.Exists(EnvironmentPath))
            {
                checks.Add(new Check { Name = "Python environment", Ok = true, Detail = "Not installed yet. It downloads the first time you launch." });
            }
            else
            {
                var python = (Output(PythonPath, "--version") ?? "").Trim();
                checks.Add(new Check
                {
                    Name = "Python environment",
                    Ok = python.Length > 0,
                    Detail = python.Length > 0 ? python : "fuzzy-macro-env in your home folder doesn't work. Repair Environment replaces it.",
                });
            }

            var roblox = RobloxApps.Where(app => app.Command != null && OnPath(app.Command) || Output("flatpak", "info", app.Flatpak) != null).Select(app => app.Name).ToList();
            checks.Add(new Check
            {
                Name = "Roblox",
                Ok = roblox.Count > 0,
                Detail = roblox.Count > 0 ? "Runs through " + string.Join(" or ", roblox)
                    : RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "Cordial, which runs Roblox on ARM, isn't installed. Get it from github.com/luohoa97/cordial."
                    : "Sober, which runs Roblox on Linux, isn't installed. Get it from sober.vinegarhq.org.",
            });
            checks.Add(new Check
            {
                Name = "Keyboard and mouse control",
                Ok = InputAllowed,
                Detail = InputAllowed ? "Allowed" : "Not allowed yet. Launch offers to set it up. If you already did, log out and back in.",
            });

            double gigabytes = new DriveInfo(Path.GetPathRoot(Root)).AvailableFreeSpace / 1e9;
            checks.Add(new Check
            {
                Name = "Disk space",
                Ok = gigabytes >= 1,
                Detail = gigabytes.ToString("0.0") + " GB free" + (gigabytes >= 1 ? "" : ". Free some space so updates can install."),
            });
            return checks;
        }

        // Whether the macro can press keys, move the mouse and read the keyboard for hotkeys, which
        // install_dependencies.sh sets up. Other programs' rules, such as Steam's, can allow the first two alone.
        public static bool InputAllowed
        {
            get { return access("/dev/uinput", 2) == 0 && KeyboardReadable(); }
        }

        // The macro's own test: one real keyboard can be read, or there is none.
        static bool KeyboardReadable()
        {
            var found = false;
            try
            {
                foreach (var folder in Directory.GetDirectories("/sys/class/input", "event*"))
                {
                    try
                    {
                        if (File.ReadAllText(Path.Combine(folder, "device", "name")).StartsWith("Fuzzy Macro")) continue;
                        // The lowest keys are in the last word, and a keyboard has every key from Esc to S.
                        var keys = File.ReadAllText(Path.Combine(folder, "device", "capabilities", "key")).Trim().Split(' ').Last();
                        if ((Convert.ToUInt64(keys, 16) & 0xFFFFFFFE) != 0xFFFFFFFE) continue;
                    }
                    catch (IOException) { continue; } // unplugged just now
                    if (access("/dev/input/" + Path.GetFileName(folder), 4) == 0) return true;
                    found = true;
                }
            }
            catch (IOException) { } // no input devices to list
            return !found;
        }

        [DllImport("libc", SetLastError = true)]
        static extern int access(string path, int mode);

        // The distribution, like Fedora Linux 43.
        static string SystemName()
        {
            try
            {
                var line = File.ReadLines("/etc/os-release").FirstOrDefault(l => l.StartsWith("PRETTY_NAME="));
                if (line != null) return line.Substring(12).Trim('"');
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return "Linux";
        }

        // The desktop and how it draws, like GNOME on wayland.
        static string Desktop()
        {
            var name = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP");
            var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
            return (string.IsNullOrEmpty(name) ? "unknown desktop" : name) + (string.IsNullOrEmpty(session) ? "" : " on " + session);
        }

        // What to paste into a support message: versions, this computer, the health check and the last runs.
        public string Report(Instance instance, List<Check> checks, bool running)
        {
            var lines = new List<string>
            {
                "Fuzzy Macro Launcher " + LauncherVersion,
                SystemName() + ", " + Desktop() + ", " + RuntimeInformation.OSArchitecture,
            };
            var commit = instance.Commit;
            lines.Add("Fuzzy Macro " + (instance.Version ?? "not installed")
                + (commit != null ? ", from commit " + commit.Substring(0, Math.Min(7, commit.Length)) : "")
                + (instance.ExternalPath != null ? ", a copy that was already on this computer" : ""));
            lines.Add("");
            foreach (var check in checks) lines.Add((check.Ok ? "OK" : "Problem") + "  " + check.Name + ": " + check.Detail);
            var runs = Runs(instance);
            if (runs.Count > 0)
            {
                lines.Add("");
                lines.Add("Last runs");
                var last = runs.Skip(Math.Max(0, runs.Count - 3)).Reverse().ToList();
                for (int i = 0; i < last.Count; i++) lines.Add(string.Join(". ", RunLines(last[i], running && i == 0)));
            }
            return string.Join("\n", lines);
        }

        #endregion

        #region Launcher update

        public static string LauncherVersion
        {
            get { return typeof(Launcher).Assembly.GetName().Version.ToString(3); }
        }

        // A newer release of the launcher, or null when this one is the newest. This uses the network and blocks.
        public LauncherRelease CheckLauncher()
        {
            var list = Json.Read(GetCachedText(LauncherReleasesApi, Path.Combine(Root, "launcher-releases.json"))) as object[];
            if (list == null) throw new LauncherException("GitHub sent a list of versions the launcher couldn't read.");
            var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            LauncherRelease newest = null;
            foreach (var item in list.OfType<Dictionary<string, object>>())
            {
                object tag, body, assets, name, link, digest, page;
                if (!item.TryGetValue("tag_name", out tag) || !(tag is string) || !((string)tag).StartsWith(LauncherTag)) continue;
                var version = ((string)tag).Substring(LauncherTag.Length);
                if (!Versions.IsVersion(version) || Versions.Compare(version, newest != null ? newest.Version : LauncherVersion) <= 0) continue;
                // A release still being published doesn't have its files yet.
                var file = "Fuzzy-Macro-Launcher-" + version + "-Linux-" + arch + (Package == null ? ".tar.gz" : Package == "appimage" ? ".AppImage"
                    : Package == "pacman" ? ".pkg.tar.zst" : "." + Package);
                var asset = item.TryGetValue("assets", out assets) && assets is object[] ? ((object[])assets).OfType<Dictionary<string, object>>()
                    .FirstOrDefault(a => a.TryGetValue("name", out name) && (name as string) == file) : null;
                if (asset == null || !asset.TryGetValue("browser_download_url", out link) || !(link is string)) continue;
                newest = new LauncherRelease
                {
                    Version = version,
                    Url = (string)link,
                    Page = item.TryGetValue("html_url", out page) ? page as string : null,
                    Notes = item.TryGetValue("body", out body) && body is string ? (string)body : "",
                    Sha256 = asset.TryGetValue("digest", out digest) && digest is string && ((string)digest).StartsWith("sha256:") ? ((string)digest).Substring(7) : null,
                };
            }
            return newest;
        }

        // Removes the launcher an update replaced, which was still running then.
        public static void RemoveOldLauncher()
        {
            var folder = Path.GetDirectoryName(ExePath);
            if (Package != null || Path.GetFileName(folder) != "app") return;
            try { DeleteFolder(folder + ".old"); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Downloads the update and puts it in place of the running launcher. The caller then calls Reopen and quits.
        public void InstallLauncher(LauncherRelease update, Progress progress)
        {
            if (Package == null) InstallFolder(update, progress);
            else InstallPackage(update, progress);
        }

        // An AppImage is one file. Flatpak replaces its own app, for this user or for everyone, wherever it is now.
        void InstallPackage(LauncherRelease update, Progress progress)
        {
            var file = Path.Combine(Downloads, "launcher." + Package);
            Download(update.Url, file, "Downloading launcher " + update.Version, progress);
            progress(-1, "Installing the update");
            try
            {
                if (update.Sha256 != null && Sha256(file) != update.Sha256) throw new LauncherException("The download was damaged. Try again.");
                if (Package == "flatpak")
                {
                    var data = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/";
                    if (Output("flatpak", "install", ExePath.StartsWith(data) ? "--user" : "--system", "--noninteractive", "--or-update", "-y", file) == null)
                        throw new LauncherException("Flatpak couldn't install the update. Download it from GitHub and open it instead.");
                    return;
                }
                var image = OpenCommand[0];
                // Beside the current one, so the swap is a rename.
                File.Copy(file, image + ".new", true);
                File.SetUnixFileMode(image + ".new", File.GetUnixFileMode(image));
                File.Move(image + ".new", image, true);
            }
            catch (UnauthorizedAccessException)
            {
                throw new LauncherException("The launcher can't replace " + OpenCommand[0] + ". Move it to a folder you can write to first.");
            }
            finally { File.Delete(file); }
        }

        void InstallFolder(LauncherRelease update, Progress progress)
        {
            var exe = ExePath;
            var folder = Path.GetDirectoryName(exe);
            // Only a folder of the launcher's own is replaced, never one that also holds other files.
            if (Path.GetFileName(folder) != "app" || !File.Exists(Path.Combine(folder, "remote", "install.py")))
            {
                throw new LauncherException("The launcher can't replace itself in " + folder + ". Download the new version from GitHub and run its install.sh.");
            }
            var archive = Path.Combine(Downloads, "launcher.tar.gz");
            Download(update.Url, archive, "Downloading launcher " + update.Version, progress);
            progress(-1, "Preparing the update");
            // Beside the current folder, so the swap is a rename.
            var unpacked = folder + ".new";
            var old = folder + ".old";
            try
            {
                if (update.Sha256 != null && Sha256(archive) != update.Sha256) throw new LauncherException("The download was damaged. Try again.");
                DeleteFolder(unpacked);
                DeleteFolder(old);
                Directory.CreateDirectory(unpacked);
                using (var file = File.OpenRead(archive))
                using (var gzip = new GZipStream(file, CompressionMode.Decompress))
                {
                    System.Formats.Tar.TarFile.ExtractToDirectory(gzip, unpacked, true);
                }
                var fresh = Path.Combine(unpacked, "fuzzy-macro-launcher", "app");
                if (!File.Exists(Path.Combine(fresh, Path.GetFileName(exe)))) throw new LauncherException("The download didn't contain the launcher.");
                Directory.Move(folder, old);
                try { Directory.Move(fresh, folder); }
                catch
                {
                    // The old launcher stays if the new one can't be put in.
                    Directory.Move(old, folder);
                    throw;
                }
            }
            catch (Exception e) when (e is InvalidDataException || e is FormatException || e is EndOfStreamException)
            {
                throw new LauncherException("The download was damaged. Try again.");
            }
            catch (UnauthorizedAccessException)
            {
                throw new LauncherException("The launcher can't replace itself in " + folder + ". Move it to a folder you can write to first.");
            }
            finally
            {
                File.Delete(archive);
                DeleteFolder(unpacked);
            }
        }

        #endregion

        #region The Linux branch

        // The macro's branch with Linux support, which installs and updates come from. The Linux version has no
        // releases, since those are made from main. The last answer is used when offline, and the copy the launcher
        // was built with before there is one. FUZZY_LAUNCHER_BRANCH names another branch, for testing.
        public string MacroBranch()
        {
            var chosen = Environment.GetEnvironmentVariable("FUZZY_LAUNCHER_BRANCH");
            if (!string.IsNullOrEmpty(chosen)) return chosen;
            var cache = Path.Combine(Root, "channel.json");
            try
            {
                var text = GetText(ChannelUrl);
                var fresh = BranchIn(text);
                if (fresh != null)
                {
                    File.WriteAllText(cache, text);
                    return fresh;
                }
            }
            catch (LauncherException) { }
            catch (IOException) { }
            string cached = null;
            try { cached = BranchIn(File.ReadAllText(cache)); }
            catch (IOException) { }
            if (cached != null) return cached;
            using (var stream = typeof(Launcher).Assembly.GetManifestResourceStream("channel.json"))
            using (var reader = new StreamReader(stream)) return BranchIn(reader.ReadToEnd());
        }

        static string BranchIn(string text)
        {
            object branch;
            Dictionary<string, object> channel;
            try { channel = Json.Read(text) as Dictionary<string, object>; }
            catch (Exception) { return null; }
            return channel != null && channel.TryGetValue("macroBranch", out branch) && branch is string && ((string)branch).Length > 0 ? (string)branch : null;
        }

        #endregion

        #region Installing

        // Puts a commit's files into the instance, which remembers it for Repair. Files the previous install shipped and
        // this one doesn't are removed; the user's profiles and patterns are kept.
        public void InstallCommit(string sha, Instance instance, Progress progress)
        {
            var commit = instance.Commit;
            bool keep = instance.Version != null && !(commit != null && sha.StartsWith(commit, StringComparison.OrdinalIgnoreCase));
            InstallArchive(MacroRepo + "/archive/" + sha + ".zip", sha, "Downloading Fuzzy Macro commit " + sha.Substring(0, 7), instance, keep, progress);
            File.Delete(Path.Combine(instance.Path, "commit.txt"));
            Instance.WriteCommit(sha, Instance.CommitMarker(instance.MacroPath));
        }

        // The newest commits on the Linux branch that have the Linux version, newest first. This uses the network and blocks.
        public List<Commit> Commits()
        {
            var query = Uri.EscapeDataString(MacroBranch());
            var list = Json.Read(GetCachedText(MacroApi + "/commits?per_page=100&sha=" + query,
                Path.Combine(Root, "commits-" + query + ".json"))) as object[];
            if (list == null) throw new LauncherException("GitHub sent a list of commits the launcher couldn't read.");
            var linux = LinuxCommits(list, query);
            var commits = new List<Commit>();
            foreach (var item in list.OfType<Dictionary<string, object>>())
            {
                object sha, info, author, date, message;
                if (!item.TryGetValue("sha", out sha) || !(sha is string) || ((string)sha).Length < 7) continue;
                if (linux != null && !linux.Contains((string)sha)) continue;
                var details = item.TryGetValue("commit", out info) ? info as Dictionary<string, object> : null;
                if (details == null) continue;
                var summary = details.TryGetValue("message", out message) && message is string ? ((string)message).Split('\n')[0].TrimEnd('\r') : "";
                var day = details.TryGetValue("author", out author) && author is Dictionary<string, object>
                    && ((Dictionary<string, object>)author).TryGetValue("date", out date) && date is string && ((string)date).Length >= 10
                    ? ((string)date).Substring(0, 10) : "";
                commits.Add(new Commit { Sha = (string)sha, Summary = summary, Date = day });
            }
            return commits;
        }

        // The listed commits that have the Linux version. The branch's history also holds main's commits, which don't: only
        // the first commit with the installer and those built on it do. null when that commit isn't listed, so all may.
        HashSet<string> LinuxCommits(object[] list, string branch)
        {
            string first;
            try
            {
                var touched = Json.Read(GetCachedText(MacroApi + "/commits?per_page=100&path=" + InstallerName + "&sha=" + branch,
                    Path.Combine(Root, "commits-installer-" + branch + ".json"))) as object[];
                first = touched != null && touched.Length > 0 ? ((Dictionary<string, object>)touched[touched.Length - 1])["sha"] as string : null;
            }
            catch (LauncherException) { return null; }
            var parents = list.OfType<Dictionary<string, object>>().ToDictionary(c => (string)c["sha"],
                c => ((object[])c["parents"]).OfType<Dictionary<string, object>>().Select(p => (string)p["sha"]).ToList());
            if (first == null || !parents.ContainsKey(first)) return null;
            var linux = new HashSet<string> { first };
            // Until a pass over the list finds no more.
            for (int before = 0; before != linux.Count;)
            {
                before = linux.Count;
                foreach (var commit in parents) if (commit.Value.Any(linux.Contains)) linux.Add(commit.Key);
            }
            return linux;
        }

        void InstallArchive(string url, string name, string message, Instance instance, bool keepPrevious, Progress progress)
        {
            var zip = Path.Combine(Downloads, name + ".zip");
            Download(url, zip, message, progress);
            progress(-1, "Installing files");
            var unpacked = Path.Combine(Downloads, Guid.NewGuid().ToString("N"));
            try
            {
                ZipFile.ExtractToDirectory(zip, unpacked);
                var top = Directory.GetFileSystemEntries(unpacked);
                if (top.Length != 1 || !Directory.Exists(top[0])) throw new LauncherException("The download didn't contain Fuzzy Macro.");
                if (!RunsOnLinux(top[0])) throw new LauncherException("That commit doesn't have the Linux version of Fuzzy Macro. Pick a newer one.");
                if (keepPrevious) KeepPreviousOf(instance);
                CopyRelease(top[0], instance);
            }
            catch (InvalidDataException)
            {
                throw new LauncherException("The download was damaged. Try again.");
            }
            finally
            {
                File.Delete(zip);
                DeleteFolder(unpacked);
            }
        }

        // The user's own files. Installs only add them when missing; the macro copies its default
        // patterns into settings/patterns itself.
        static bool IsUserData(string relative)
        {
            return relative.StartsWith("settings/profiles/") || relative.StartsWith("settings/patterns/");
        }

        // A .fuzzignore line, which follows .gitignore's rules, as a regex over a path inside the macro.
        static Regex IgnorePattern(string glob)
        {
            var anchored = glob.Contains("/");
            if (glob.StartsWith("/")) glob = glob.Substring(1);
            var regex = new StringBuilder(anchored ? "^" : "(?:^|/)");
            for (var i = 0; i < glob.Length; i++)
            {
                var c = glob[i];
                var end = c == '[' && i + 2 < glob.Length ? glob.IndexOf(']', i + 2) : -1;
                if (string.CompareOrdinal(glob, i, "**/", 0, 3) == 0) { regex.Append("(?:.*/)?"); i += 2; }
                else if (string.CompareOrdinal(glob, i, "**", 0, 2) == 0) { regex.Append(".*"); i += 1; }
                else if (c == '*') regex.Append("[^/]*");
                else if (c == '?') regex.Append("[^/]");
                else if (end >= 0)
                {
                    var set = glob.Substring(i + 1, end - i - 1);
                    if (set.StartsWith("!")) set = "^" + set.Substring(1);
                    regex.Append('[').Append(set).Append(']');
                    i = end;
                }
                else
                {
                    if (c == '\\' && i + 1 < glob.Length) c = glob[++i];
                    regex.Append(Regex.Escape(c.ToString()));
                }
            }
            return new Regex(regex.Append('$').ToString());
        }

        // The files a release ships: all but those its .fuzzignore lists. GitHub's source archives hold every
        // tracked file, so the launcher leaves them out the way the macro's release build does.
        static List<string> ReleaseFiles(string source)
        {
            var ignore = Path.Combine(source, ".fuzzignore");
            var rules = new List<Tuple<Regex, bool, bool>>();
            foreach (var raw in File.Exists(ignore) ? File.ReadAllLines(ignore) : new string[0])
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var keep = line.StartsWith("!");
                if (keep) line = line.Substring(1);
                var folderOnly = line.EndsWith("/");
                if (folderOnly) line = line.Substring(0, line.Length - 1);
                try { rules.Add(Tuple.Create(IgnorePattern(line), keep, folderOnly)); }
                catch (ArgumentException) { }
            }
            return ListFiles(source).Where(file =>
            {
                // Each folder on the way, then the file. As in git, nothing inside a left-out folder comes back.
                var parts = file.Split('/');
                for (var depth = 1; depth <= parts.Length; depth++)
                {
                    var path = string.Join("/", parts, 0, depth);
                    var ignored = false;
                    foreach (var rule in rules)
                    {
                        if (rule.Item3 && depth == parts.Length) continue;
                        if (rule.Item1.IsMatch(path)) ignored = !rule.Item2;
                    }
                    if (ignored) return false;
                }
                return true;
            }).ToList();
        }

        static void CopyRelease(string source, Instance instance)
        {
            var macro = instance.MacroPath;
            var shippedPath = Path.Combine(instance.Path, "shipped.txt");
            var files = ReleaseFiles(source);
            var removed = new HashSet<string>(File.Exists(shippedPath) ? File.ReadAllLines(shippedPath) : new string[0]);
            removed.ExceptWith(files);
            foreach (var relative in removed)
            {
                if (relative.Length == 0 || IsUserData(relative) || relative.Contains("..")) continue;
                var path = Path.Combine(macro, relative);
                if (File.Exists(path)) File.Delete(path);
                // Remove folders the deleted file leaves empty.
                for (var dir = Path.GetDirectoryName(path); dir.Length > macro.Length && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any(); dir = Path.GetDirectoryName(dir))
                {
                    Directory.Delete(dir);
                }
            }

            foreach (var relative in files)
            {
                var target = Path.Combine(macro, relative);
                if (IsUserData(relative) && File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(Path.Combine(source, relative), target, true);
            }

            // The macro's updater always replaces these two shipped patterns, since they must match the
            // macro's own AI code.
            var patterns = Path.Combine(macro, "settings", "patterns");
            foreach (var name in new[] { "blooms_ai.py", "fuzzy_ai_gather.py" })
            {
                var shipped = Path.Combine(source, "settings", "defaults", "patterns", name);
                if (Directory.Exists(patterns) && File.Exists(shipped)) File.Copy(shipped, Path.Combine(patterns, name), true);
            }
            File.WriteAllText(shippedPath, string.Join("\n", files));

            foreach (var name in new[] { "run_macro.sh", InstallerName })
            {
                var script = Path.Combine(macro, name);
                if (File.Exists(script)) File.SetUnixFileMode(script, File.GetUnixFileMode(script) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            }
        }

        public const string InstallerName = "install_dependencies.sh";

        // Which install_dependencies.sh scripts have set the environment up, as their SHA-256s, one a line. It's in the
        // environment, so a replaced one starts over.
        public static string InstalledPath
        {
            get { return Path.Combine(EnvironmentPath, "fuzzy-launcher-installed"); }
        }

        // The macro says when a library is missing, so the next launch installs them again.
        public static void ForgetLibraries()
        {
            try { File.Delete(InstalledPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Where the environment being replaced stays until the new one is ready. The installer only makes
        // fuzzy-macro-env itself, so the current one moves aside.
        static readonly string ReplacedPath = EnvironmentPath + ".replaced";

        // Finishes a replacement that was cut off: puts the old environment back, or trashes it when the new one has
        // its libraries.
        static void FinishReplacing()
        {
            if (!Directory.Exists(ReplacedPath)) return;
            try
            {
                if (File.Exists(InstalledPath)) RecycleFolder(ReplacedPath);
                else
                {
                    if (Directory.Exists(EnvironmentPath)) RecycleFolder(EnvironmentPath);
                    Directory.Move(ReplacedPath, EnvironmentPath);
                }
            }
            // The next one tries again.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Python from fuzzy-macro-env. The macro's own installer makes the environment and its libraries, and runs again
        // when a version brings a different installer, since that's where its libraries are listed. replaceEnvironment
        // makes a new one and sends the current one to the Trash. The current one stays if that fails.
        public string PythonFor(Instance instance, bool replaceEnvironment, Progress progress)
        {
            var macro = instance.MacroPath;
            if (instance.Version == null) throw new LauncherException("This instance's files are missing. Use Change Version to install them again.");
            if (!RunsOnLinux(macro)) throw new LauncherException("This copy of Fuzzy Macro isn't the Linux version. Use Change Version to put the Linux version in.");
            FinishReplacing();
            bool replacing = replaceEnvironment && Directory.Exists(EnvironmentPath);
            if (replacing)
            {
                if (Directory.Exists(ReplacedPath))
                    throw new LauncherException("The launcher couldn't move “" + ReplacedPath + "” to the Trash. Move it there and try again.");
                Directory.Move(EnvironmentPath, ReplacedPath);
            }
            try
            {
                var script = Path.Combine(macro, InstallerName);
                var hash = Sha256(script);
                bool installed = File.Exists(PythonPath) && File.Exists(InstalledPath) && File.ReadAllLines(InstalledPath).Contains(hash);
                if (!installed)
                {
                    InstallLibraries(instance, script, progress);
                    File.AppendAllText(InstalledPath, hash + "\n");
                }

                var remote = Path.Combine(AppContext.BaseDirectory, "remote", "install.py");
                progress(-1, "Preparing Remote");
                if (!File.Exists(remote) || Output(PythonPath, "-s", remote) == null)
                    throw new LauncherException("Remote setup failed. Check your internet connection and try Launch again.");
            }
            catch when (replacing)
            {
                DeleteFolder(EnvironmentPath);
                Directory.Move(ReplacedPath, EnvironmentPath);
                throw;
            }
            FinishReplacing();
            return PythonPath;
        }

        // Runs the installer for the libraries only, which needs no password. What it prints goes to the instance's log.
        static void InstallLibraries(Instance instance, string script, Progress progress)
        {
            const string message = "Installing Python and libraries. This can take a few minutes";
            progress(-1, message);
            var info = new ProcessStartInfo("bash", new[] { script, "--libraries-only" })
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                WorkingDirectory = instance.MacroPath,
            };
            using (var log = new StreamWriter(new FileStream(instance.LogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true })
            using (var process = Process.Start(info))
            {
                process.StandardInput.Close();
                DataReceivedEventHandler write = (s, e) =>
                {
                    if (e.Data == null) return;
                    // Without the colors meant for a terminal.
                    lock (log) log.WriteLine(Regex.Replace(e.Data, "\\x1b\\[[0-9;]*m", ""));
                };
                process.OutputDataReceived += write;
                process.ErrorDataReceived += write;
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new LauncherException("Installing Python and the macro's libraries failed. The log shows what happened.");
            }
        }

        // The terminals desktops come with, and what each needs before a command.
        static readonly string[][] Terminals =
        {
            new[] { "xdg-terminal-exec" }, new[] { "ptyxis", "--" }, new[] { "kgx", "--" }, new[] { "gnome-terminal", "--" }, new[] { "konsole", "-e" },
            new[] { "xfce4-terminal", "-x" }, new[] { "mate-terminal", "-x" }, new[] { "cosmic-term", "--" }, new[] { "kitty" }, new[] { "alacritty", "-e" }, new[] { "foot" },
            new[] { "wezterm", "start", "--" }, new[] { "x-terminal-emulator", "-e" }, new[] { "xterm", "-e" },
        };

        // Opens the macro's installer in a terminal, where it asks for the password itself. It adds the system packages
        // and the rule that lets the macro press keys. Returns false when there's no terminal to open.
        public static bool OpenSetup(Instance instance)
        {
            // $0 is the script, so its path needs no quoting.
            const string command = "bash \"$0\"; echo; read -r -p 'Press Enter to close this window. '";
            foreach (var terminal in Terminals)
            {
                if (!OnPath(terminal[0])) continue;
                var arguments = terminal.Skip(1).Concat(new[] { "bash", "-c", command, Path.Combine(instance.MacroPath, InstallerName) });
                try
                {
                    Process.Start(new ProcessStartInfo(terminal[0], arguments) { UseShellExecute = false, WorkingDirectory = instance.MacroPath });
                    return true;
                }
                catch (System.ComponentModel.Win32Exception) { }
            }
            return false;
        }

        #endregion
    }
}

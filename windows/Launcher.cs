using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace FuzzyMacroLauncher
{
    // fraction is 0-1, or below 0 while the amount of work is unknown.
    delegate void Progress(double fraction, string message);

    // A problem to show the user as is.
    class LauncherException : Exception
    {
        public LauncherException(string message) : base(message) { }
    }

    // A downloaded environment that doesn't run on this PC. Downloading it again wouldn't help.
    class BrokenEnvironmentException : LauncherException
    {
        public BrokenEnvironmentException() : base("The new Python environment doesn't work on this PC, so the launcher kept the current one.") { }
    }

    class Release
    {
        public string Tag;
        public bool Beta;
        // The release's text on GitHub, which says what changed.
        public string Notes = "";

        // How the version picker lists it.
        public override string ToString()
        {
            return Beta ? Tag + " (beta)" : Tag;
        }
    }

    // A commit of the macro, as the version picker lists it.
    class Commit
    {
        public string Sha;
        public string Summary;
        // The day it was made, like 2026-12-12.
        public string Date;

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
        // Why it started (you, schedule, restart, link) and how it ended (closed, schedule, error, exited).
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
        // Whether the instance takes betas: the version picker lists them and updates offer them.
        public bool Beta;
        // A daily run: start and stop times like 23:00, or null when the instance has no schedule.
        public string ScheduleStart, ScheduleStop;
        // Whether a scheduled start installs the newest version first.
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
        const string ReleasesApi = "https://api.github.com/repos/Fuzzy-Team/Fuzzy-Macro/releases?per_page=100";
        // The launcher's own releases are read from github.com, which has no hourly limit like the API does.
        const string LauncherLatestPage = "https://github.com/Fuzzy-Team/Fuzzy-Macro-Launcher/releases/latest";
        const string LauncherDownloadUrl = "https://github.com/Fuzzy-Team/Fuzzy-Macro-Launcher/releases/download";
        const string ManifestUrl = "https://raw.githubusercontent.com/Fuzzy-Team/Fuzzy-Macro-Launcher/main/runtimes.json";
        const string LauncherReleaseApi = "https://api.github.com/repos/Fuzzy-Team/Fuzzy-Macro-Launcher/releases/tags/";
        public const string Platform = "windows-x64";

        public readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fuzzy Macro Launcher");
        // The Python environment every copy of Fuzzy Macro uses, run_macro.bat too.
        public static readonly string EnvironmentPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "fuzzy-macro-env");
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        string InstancesPath { get { return Path.Combine(Root, "instances"); } }
        string Downloads { get { return Path.Combine(Root, "downloads"); } }

        public Launcher()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            // The copies updates replaced can only be deleted once those launchers have quit.
            var exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            try
            {
                foreach (var old in Directory.GetFiles(Path.GetDirectoryName(exe), Path.GetFileName(exe) + "*.old"))
                {
                    try { File.Delete(old); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            foreach (var folder in new[] { "instances", "addons", "downloads" }) Directory.CreateDirectory(Path.Combine(Root, folder));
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
            object beta;
            instance.Beta = info != null && info.TryGetValue("beta", out beta) && beta is bool && (bool)beta;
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

        static string Normal(string path)
        {
            var full = Path.GetFullPath(path);
            return Path.GetPathRoot(full) == full ? full : full.TrimEnd('\\');
        }

        // Looks for Fuzzy Macro folders under root, depth folders down. A match isn't searched further.
        static void Search(string root, int depth, List<string> found)
        {
            if (IsMacro(root))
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
                if (name.StartsWith(".") || name == "AppData") continue;
                // Links are skipped so a loop can't trap the search.
                try { if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue; }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                Search(folder, depth - 1, found);
            }
        }

        // Fuzzy Macro folders already on this PC that aren't instances yet (and weren't removed earlier). This
        // walks folders, so call it off the UI thread.
        public List<string> FindInstallations()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var found = new List<string>();
            // Downloads, the Desktop and Documents hold the unzipped folder, sometimes inside another folder.
            foreach (var folder in new[] { "Desktop", "Documents", "Downloads" }) Search(Path.Combine(home, folder), 3, found);
            Search(home, 1, found);
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)) Search(drive.RootDirectory.FullName, 1, found);

            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            object seen;
            if (Settings().TryGetValue("seen", out seen) && seen is object[]) foreach (var path in ((object[])seen).OfType<string>()) known.Add(path);
            foreach (var instance in Instances()) if (instance.ExternalPath != null) known.Add(instance.ExternalPath);
            var result = new List<string>();
            foreach (var path in found.Select(Normal))
            {
                if (!known.Contains(path) && !result.Contains(path, StringComparer.OrdinalIgnoreCase)) result.Add(path);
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
            if (!IsMacro(full)) throw new LauncherException("That folder doesn't have Fuzzy Macro in it. Pick the folder that holds run_macro.bat.");
            var existing = Instances().FirstOrDefault(i => string.Equals(i.ExternalPath, full, StringComparison.OrdinalIgnoreCase));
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

        public void SetBeta(Instance instance, bool beta)
        {
            instance.Beta = beta;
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
                object start, end, version, reason, result;
                if (!item.TryGetValue("start", out start) || !IsNumber(start)) continue;
                var run = new Run { Start = Convert.ToInt64(start) };
                if (item.TryGetValue("end", out end) && IsNumber(end)) run.End = Convert.ToInt64(end);
                if (item.TryGetValue("version", out version) && version is string) run.Version = (string)version;
                if (item.TryGetValue("reason", out reason) && reason is string) run.Reason = (string)reason;
                if (item.TryGetValue("result", out result) && result is string) run.Result = (string)result;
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
                return item;
            }).ToList();
            try { File.WriteAllText(instance.HistoryPath, Json.Serialize(list)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // A run is written when it starts and finished when it ends.
        public void BeginRun(Instance instance, string reason)
        {
            var runs = Runs(instance);
            runs.Add(new Run { Start = Now(), Version = instance.Version ?? "", Reason = reason ?? "you" });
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
            var head = new List<string> { DateTimeOffset.FromUnixTimeSeconds(run.Start).LocalDateTime.ToString("g", CultureInfo.CurrentCulture) };
            if (run.End != null) head.Add(Duration(run.End.Value - run.Start));
            else if (runningNow) head.Add(Duration(Now() - run.Start));
            if (run.Version.Length > 0) head.Add(run.Version);
            var started = new Dictionary<string, string>
            {
                { "schedule", "Started by the schedule" }, { "restart", "Started again after an error" }, { "link", "Started from a link" },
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
            if (instance.Beta) info["beta"] = true;
            if (instance.ScheduleStart != null && instance.ScheduleStop != null)
            {
                var schedule = new Dictionary<string, object> { { "start", instance.ScheduleStart }, { "stop", instance.ScheduleStop } };
                if (instance.ScheduleUpdate) schedule["update"] = true;
                info["schedule"] = schedule;
            }
            File.WriteAllText(Path.Combine(instance.Path, "instance.json"), Json.Serialize(info));
        }

        public void Recycle(Instance instance)
        {
            // An instance for a copy the user already had keeps its folder, so its task would go on starting it.
            SetKeepsRunning(instance, false);
            RecycleFolder(instance.Path);
        }

        static void RecycleFolder(string path)
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }

        public Dictionary<string, object> Settings()
        {
            return ReadJson(Path.Combine(Root, "launcher.json")) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        public void SaveSettings(Dictionary<string, object> settings)
        {
            File.WriteAllText(Path.Combine(Root, "launcher.json"), Json.Serialize(settings));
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

        #region Open when Windows starts and links

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string StartupTaskName = "Fuzzy Macro Launcher";

        static string ExePath
        {
            get { return System.Reflection.Assembly.GetExecutingAssembly().Location; }
        }

        public static bool IsElevated
        {
            get
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
        }

        // Whether this user is refused any file in the folder. Older launchers ran as administrator, and Python 3.12
        // gives folders it makes there for temporary use access to administrators only, which files moved out keep.
        public static bool HasLockedFiles(string folder)
        {
            var pending = new Stack<string>();
            pending.Push(folder);
            while (pending.Count > 0)
            {
                try
                {
                    var current = new DirectoryInfo(pending.Pop());
                    foreach (var entry in current.EnumerateFileSystemInfos())
                    {
                        // A link can point anywhere, including back up the tree.
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (entry is DirectoryInfo)
                        {
                            pending.Push(entry.FullName);
                            continue;
                        }
                        try { new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).Dispose(); }
                        catch (IOException) { } // in use or just removed, which isn't a permission problem
                    }
                }
                catch (UnauthorizedAccessException) { return true; }
                catch (IOException) { }
            }
            return false;
        }

        public const string RepairArgument = "--repair-permissions";
        public const string RepairRootArgument = "--root";

        // Gives everything in the folder the permissions of the folder it's in again. Windows asks for administrator
        // rights first, for another copy of the launcher to do it. Nothing is deleted. False when that was refused or
        // something is still locked.
        public static bool RepairPermissions(string folder)
        {
            // The folder itself keeps its own permissions unless it's the part that can't be opened. Checked here,
            // as an administrator can open it either way.
            var root = "";
            try { Directory.GetFileSystemEntries(folder); }
            catch (UnauthorizedAccessException) { root = " " + RepairRootArgument; }
            catch (IOException) { }
            try
            {
                var info = new ProcessStartInfo(ExePath, RepairArgument + " \"" + folder.TrimEnd('\\') + "\"" + root)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                };
                using (var process = Process.Start(info)) process.WaitForExit();
            }
            catch (Win32Exception) { return false; }
            return !HasLockedFiles(folder);
        }

        // Runs as administrator. Links and junctions are left alone, along with what they point at, so nothing outside
        // the folder changes. That's why this walks the tree itself instead of using icacls /T.
        public static void ResetPermissions(string folder, bool includeRoot)
        {
            var pending = new Stack<FileSystemInfo>();
            var root = new DirectoryInfo(folder);
            if (includeRoot) pending.Push(root);
            else
            {
                try
                {
                    foreach (var entry in root.GetFileSystemInfos()) pending.Push(entry);
                }
                catch (UnauthorizedAccessException) { pending.Push(root); }
                catch (IOException) { }
            }
            while (pending.Count > 0)
            {
                var entry = pending.Pop();
                try
                {
                    var directory = entry as DirectoryInfo;
                    if (entry != root && (entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (directory != null)
                    {
                        // Before listing it, which may be what was refused.
                        var security = new DirectorySecurity();
                        security.SetAccessRuleProtection(false, false);
                        directory.SetAccessControl(security);
                        foreach (var child in directory.GetFileSystemInfos()) pending.Push(child);
                    }
                    else
                    {
                        var security = new FileSecurity();
                        security.SetAccessRuleProtection(false, false);
                        ((FileInfo)entry).SetAccessControl(security);
                    }
                }
                // Whatever can't be reset shows up in the check afterwards.
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
                catch (InvalidOperationException) { }
            }
        }

        string remoteFolder;

        // The folder with the Remote bridge. Self-updates replace only the executable, so it carries the bridge inside
        // it and writes it out once each time the launcher opens.
        public string RemoteFolder()
        {
            // Launching and the timer can both ask first.
            lock (Json)
            {
                if (remoteFolder != null) return remoteFolder;
                var folder = Path.Combine(Root, "remote");
                Directory.CreateDirectory(folder);
                foreach (var name in new[] { "fuzzy_remote.py", "install.py", "requirements.txt" })
                {
                    using (var source = typeof(Launcher).Assembly.GetManifestResourceStream(name))
                    using (var output = File.Create(Path.Combine(folder, name)))
                        source.CopyTo(output);
                }
                return remoteFolder = folder;
            }
        }

        // What the Remote bridge was last told about updates.
        string sharedUpdates;

        // Writes which instances have a newer version, by folder, and the last update from the Remote dashboard for the
        // Remote bridge. A write that fails is tried again on the next call.
        public void ShareUpdates(Dictionary<string, string> updates, Dictionary<string, string> last)
        {
            if (!File.Exists(Path.Combine(InstancesPath, "remote-computer-id"))) return;
            var text = Json.Serialize(new Dictionary<string, object> { { "updates", updates }, { "last", last } });
            if (text == sharedUpdates) return;
            var path = Path.Combine(InstancesPath, "remote-updates.json");
            try
            {
                // Swapped in whole, since the bridge may be reading it.
                File.WriteAllText(path + ".tmp", text);
                if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
                else File.Move(path + ".tmp", path);
                sharedUpdates = text;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static bool RunSchtasks(string arguments)
        {
            string complaint;
            return RunSchtasks(arguments, out complaint);
        }

        // Whether schtasks took the command. complaint is what it said when it didn't.
        static bool RunSchtasks(string arguments, out string complaint)
        {
            complaint = "";
            var info = new ProcessStartInfo("schtasks.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            try
            {
                using (var process = Process.Start(info))
                {
                    if (process == null) return false;
                    var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                    process.WaitForExit();
                    if (process.ExitCode == 0) return true;
                    complaint = output.Trim();
                    return false;
                }
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        static bool HasStartupTask()
        {
            return RunSchtasks("/Query /TN \"" + StartupTaskName + "\"");
        }

        const string TaskSettings = "  <Settings>\r\n"
            + "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n"
            + "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n"
            + "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n"
            + "    <AllowHardTerminate>false</AllowHardTerminate>\r\n"
            + "    <StartWhenAvailable>true</StartWhenAvailable>\r\n"
            + "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n"
            + "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n"
            + "    <Enabled>true</Enabled>\r\n"
            + "    <Hidden>false</Hidden>\r\n"
            + "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n"
            + "    <WakeToRun>false</WakeToRun>\r\n"
            + "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n"
            + "    <Priority>7</Priority>\r\n"
            + "  </Settings>\r\n";

        static bool DeleteStartupTask()
        {
            return RunSchtasks("/Delete /TN \"" + StartupTaskName + "\" /F");
        }

        static string RunCommand { get { return "\"" + ExePath + "\" --login"; } }

        static object SavedRunCommand()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                return key == null ? null : key.GetValue(StartupTaskName);
            }
        }

        static void SetRunValue(bool on)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) key.SetValue(StartupTaskName, RunCommand);
                    else key.DeleteValue(StartupTaskName, false);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            catch (IOException) { }
        }

        // Whether the launcher opens when Windows starts. Older launchers that ran as administrator used
        // Task Scheduler instead of HKCU Run. Their task starts this one as administrator too, so turning it on,
        // which every start does while it's on, replaces the task. Only an administrator may delete it.
        public bool OpensAtLogin
        {
            get
            {
                return SavedRunCommand() != null || HasStartupTask();
            }
            set
            {
                if (value)
                {
                    SetRunValue(true);
                    // The task goes only once its replacement is saved, and with both the launcher would start twice.
                    if (RunCommand.Equals(SavedRunCommand()) && HasStartupTask() && !DeleteStartupTask()) SetRunValue(false);
                }
                else
                {
                    SetRunValue(false);
                    if (HasStartupTask() && !DeleteStartupTask() && !IsElevated)
                    {
                        try
                        {
                            using (var process = Process.Start(new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + StartupTaskName + "\" /F")
                            {
                                UseShellExecute = true,
                                Verb = "runas",
                                WindowStyle = ProcessWindowStyle.Hidden,
                            }))
                            {
                                if (process != null) process.WaitForExit();
                            }
                        }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
                }
            }
        }

        // A scheduled task starts an instance's macro when this user signs in. Windows can't yet tell a crash
        // from a normal close, since run_macro.bat exits 0 after the macro closes either way, so unlike the Mac
        // the macro isn't started again after it stops with an error.
        const string KeepRunningPrefix = "Fuzzy Macro Launcher - Keep Running - ";

        // The task's name, from this account and the instance's folder name. Tasks are one list for the whole
        // computer while instance folders are each account's own, so without the account two accounts with a
        // folder of the same name would share a task. Its security identifier is shortened to a digest, and the
        // folder's name is encoded by the same rule as the Mac launcher's, so both name a folder alike.
        public static string KeepRunningName(string folder)
        {
            string sid;
            using (var identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
            byte[] digest;
            using (var sha = SHA256.Create()) digest = sha.ComputeHash(Encoding.UTF8.GetBytes(sid));
            return KeepRunningPrefix + digest[0].ToString("x2") + digest[1].ToString("x2") + digest[2].ToString("x2") + " - " + KeepRunningFolderName(folder);
        }

        // The folder's name with every byte outside letters, digits, "-" and "." written as "_" and two hex digits,
        // and "_" itself written that way, so each folder has one name and each name comes from one folder. A name
        // longer than 60 characters is shortened to 61: its first 52 and 8 hex digits of a digest of the whole
        // folder name, so the task's name stays under Task Scheduler's 238 characters, as the Mac's job file stays
        // under the file system's 255. Being one character longer than any name kept as it is, a shortened name
        // never reads like a folder's own name. The same rule as the Mac launcher's, so both name a folder alike.
        const int KeepRunningNameLimit = 60;
        const int KeepRunningDigestDigits = 8;

        static string KeepRunningFolderName(string folder)
        {
            var encoded = new StringBuilder();
            foreach (byte b in Encoding.UTF8.GetBytes(folder))
            {
                bool plain = (b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z') || (b >= '0' && b <= '9') || b == '.' || b == '-';
                if (plain) encoded.Append((char)b);
                else encoded.Append('_').Append(b.ToString("x2"));
            }
            if (encoded.Length <= KeepRunningNameLimit) return encoded.ToString();
            // The digest is of the folder's name, not of the start that is kept, so two long names that differ only
            // at the end still get their own. The name is KeepRunningNameLimit + 1 characters, longer than any name
            // kept as it is, so a folder named exactly like it is shortened in turn and the two don't share a task.
            byte[] digest;
            using (var sha = SHA256.Create()) digest = sha.ComputeHash(Encoding.UTF8.GetBytes(folder));
            var name = new StringBuilder(encoded.ToString(0, KeepRunningNameLimit - KeepRunningDigestDigits), KeepRunningNameLimit + 1).Append('-');
            for (int i = 0; i < KeepRunningDigestDigits / 2; i++) name.Append(digest[i].ToString("x2"));
            return name.ToString();
        }

        // Whether Windows starts the instance's macro at sign-in, which is whether its task exists.
        public bool? KeepsRunning(Instance instance)
        {
            try
            {
                dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
                service.Connect();
                dynamic root = service.GetFolder(@"\");
                string name = KeepRunningName(instance.Folder);
                try { return root.GetTask(name) != null; }
                catch (FileNotFoundException) { return false; }
                catch (System.Runtime.InteropServices.COMException e) when (e.HResult == unchecked((int)0x80070002)) { return false; }
            }
            catch (Exception) { return null; }
        }

        void RequireKeepRunningOff(Instance instance)
        {
            bool? scheduled = KeepsRunning(instance);
            if (!scheduled.HasValue)
                throw new LauncherException("Windows couldn’t check Keep Running. Check Task Scheduler and try again.");
            if (scheduled.Value)
                throw new LauncherException("Turn off Keep Running for “" + instance.Name + "” before changing its files or repairing the shared environment.");
        }

        // Throws a LauncherException when Windows wouldn't schedule or remove the task.
        public void SetKeepsRunning(Instance instance, bool on)
        {
            var task = "/TN \"" + KeepRunningName(instance.Folder) + "\"";
            if (!on)
            {
                bool? scheduled = KeepsRunning(instance);
                if (!scheduled.HasValue)
                    throw new LauncherException("Windows couldn’t check Keep Running. Check Task Scheduler and try again.");
                if (!scheduled.Value) return;
                // Ended first, since deleting a task may leave the macro it started running.
                RunSchtasks("/End " + task);
                if (RunSchtasks("/Delete " + task + " /F")) return;
                throw new LauncherException("Windows couldn't remove the task that keeps “" + instance.Name + "” running. Remove it in Task Scheduler.");
            }
            // Task Scheduler replaces "%...%" in the task's command and working folder with the value of an
            // environment variable, so for a path with a "%" in it, a folder named "%TEMP%" say, the task would
            // start something other than this instance's script. Any "%" is refused, before anything is made.
            if (instance.MacroPath.IndexOf('%') >= 0)
                throw new LauncherException("Windows can't keep a macro running from a path containing “%”, because Task Scheduler reads it as an environment variable and would start something else. Add it again from a folder whose full path has no “%”, then try again.");
            var script = Path.Combine(instance.MacroPath, "run_macro.bat");
            if (!File.Exists(script)) throw new LauncherException("This instance has no Fuzzy Macro installed yet. Install one before keeping it running.");
            string complaint;
            // Keep Running never asks Task Scheduler for administrator rights. Older Fuzzy Macro versions whose
            // run_macro.bat wants those rights will show the same UAC prompt at sign-in that they show when
            // double-clicked.
            if (CreateKeepRunningTask(task, script, instance.MacroPath, out complaint)) return;
            throw new LauncherException("Windows couldn't schedule the task that starts “" + instance.Name + "” at sign-in. " + complaint);
        }

        static bool CreateKeepRunningTask(string task, string script, string workingFolder, out string complaint)
        {
            string user;
            using (var identity = WindowsIdentity.GetCurrent()) user = SecurityElement.Escape(identity.Name);
            var xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n"
                + "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n"
                + "  <Triggers>\r\n"
                + "    <LogonTrigger>\r\n"
                + "      <Enabled>true</Enabled>\r\n"
                + "      <UserId>" + user + "</UserId>\r\n"
                + "    </LogonTrigger>\r\n"
                + "  </Triggers>\r\n"
                + "  <Principals>\r\n"
                + "    <Principal id=\"Author\">\r\n"
                + "      <UserId>" + user + "</UserId>\r\n"
                + "      <LogonType>InteractiveToken</LogonType>\r\n"
                + "      <RunLevel>LeastPrivilege</RunLevel>\r\n"
                + "    </Principal>\r\n"
                + "  </Principals>\r\n"
                + TaskSettings
                + "  <Actions Context=\"Author\">\r\n"
                + "    <Exec>\r\n"
                + "      <Command>" + SecurityElement.Escape(script) + "</Command>\r\n"
                + "      <WorkingDirectory>" + SecurityElement.Escape(workingFolder) + "</WorkingDirectory>\r\n"
                + "    </Exec>\r\n"
                + "  </Actions>\r\n"
                + "</Task>\r\n";
            var path = Path.Combine(Path.GetTempPath(), "fuzzy-keep-running-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(path, xml, Encoding.Unicode);
                return RunSchtasks("/Create " + task + " /XML \"" + path + "\" /F", out complaint);
            }
            catch (IOException) { complaint = "The task's settings couldn't be saved to " + Path.GetTempPath(); return false; }
            catch (UnauthorizedAccessException) { complaint = "The task's settings couldn't be saved to " + Path.GetTempPath(); return false; }
            finally
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        // Makes fuzzylauncher:// links open this exe. It's done each time the launcher opens in case the exe moved.
        public static void RegisterLinks()
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\fuzzylauncher"))
                {
                    key.SetValue("", "URL:Fuzzy Macro Launcher");
                    key.SetValue("URL Protocol", "");
                    using (var command = key.CreateSubKey(@"shell\open\command")) command.SetValue("", "\"" + ExePath + "\" \"%1\"");
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (IOException) { }
        }

        #endregion

        #endregion

        #region Network and files

        // Zip names the launcher will unpack: relative, no parent-directory pieces, no drive letters.
        static bool ZipNameSafe(string name)
        {
            if (string.IsNullOrEmpty(name) || name.IndexOf('\0') >= 0) return false;
            var normalized = name.Replace('/', '\\');
            if (Path.IsPathRooted(normalized) || normalized.IndexOf(':') >= 0) return false;
            foreach (var part in normalized.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == "..") return false;
            }
            return true;
        }

        static bool PathInside(string root, string path)
        {
            var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || string.Equals(path, root, StringComparison.OrdinalIgnoreCase);
        }

        // After unpack, a reparse point would let later reads leave the folder. Fuzzy Macro zips don't need them.
        static void RejectReparsePoints(string folder)
        {
            foreach (var path in Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("That zip holds a link the launcher won't unpack.");
            }
        }

        // Unpacks entry by entry so a name with ".." or an absolute path never lands outside folder.
        // .NET Framework 4.8's ExtractToDirectory does not refuse those names.
        static void ExtractZipSafely(string zipPath, string folder)
        {
            Directory.CreateDirectory(folder);
            var root = Path.GetFullPath(folder);
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    var relative = (entry.FullName ?? "").Replace('/', '\\');
                    if (!ZipNameSafe(relative))
                        throw new InvalidDataException("That zip holds a path the launcher won't unpack.");
                    var target = Path.GetFullPath(Path.Combine(root, relative));
                    if (!PathInside(root, target))
                        throw new InvalidDataException("That zip holds a path the launcher won't unpack.");
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }
                    var parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    entry.ExtractToFile(target, true);
                }
            }
            RejectReparsePoints(folder);
        }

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

        // Where a page ends up after its redirects. releases/latest ends at the newest release's page.
        static Uri FinalUrl(string url)
        {
            using (var response = Open(url)) return response.ResponseUri;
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
                // with an earlier answer on hand.
                if (cached != null) return cached;
                var response = e.Response as HttpWebResponse;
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
            try { return Json.DeserializeObject(File.ReadAllText(path)); }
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
                .Select(path => path.Substring(root.Length + 1).Replace('\\', '/')).ToList();
        }

        // The program's output, or null when it fails.
        static string Output(string program, string arguments)
        {
            var info = new ProcessStartInfo(program, arguments) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            try
            {
                using (var process = Process.Start(info))
                {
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

                var python = (Output(Path.Combine(EnvironmentPath, "Scripts", "python.exe"), "--version") ?? "").Trim().Replace("Python ", "");
                var memory = new Microsoft.VisualBasic.Devices.ComputerInfo().TotalPhysicalMemory / 1e9;
                AddText(zip, "system_info.txt", "platform=" + Environment.OSVersion.VersionString + "\nmachine=x86_64\ncpu_cores=" + Environment.ProcessorCount
                    + "\nmemory_gb=" + memory.ToString("0.0", CultureInfo.InvariantCulture) + "\npython_version="
                    + (python.Length > 0 ? python : "missing") + "\nmacro_version=" + (instance.Version ?? "files missing") + "\nlauncher_version="
                    + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + "\ninstance=" + instance.Name + "\n");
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
                SetBeta(copy, instance.Beta);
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
                    var source = Path.Combine(macro, relative.Replace('/', '\\'));
                    if (!File.Exists(source)) continue;
                    var copy = Path.Combine(target, relative.Replace('/', '\\'));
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
            RequireKeepRunningOff(instance);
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
            var top = Path.GetFileName(macro.TrimEnd('\\'));
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var relative in ListFiles(macro))
                {
                    var path = Path.Combine(macro, relative.Replace('/', '\\'));
                    var entry = zip.CreateEntry(top + "/" + relative, CompressionLevel.Optimal);
                    // Profile syncing goes by file dates, so a restored backup keeps them.
                    var date = File.GetLastWriteTime(path);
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
                try { ExtractZipSafely(zipPath, folder); }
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
                ExtractZipSafely(zipPath, folder);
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

        // Adds the unpacked profiles to the instance. Profiles it already has go to the Recycle Bin first.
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

        // Moves the profile to the Recycle Bin and stops sharing it from this instance.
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
                            var date = File.GetLastWriteTimeUtc(Path.Combine(root, relative.Replace('/', '\\')));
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
                            var target = Path.Combine(root, entry.Key.Replace('/', '\\'));
                            var exists = File.Exists(target);
                            if (exists && (entry.Value.Key - File.GetLastWriteTimeUtc(target)).TotalSeconds <= 1) continue;
                            // Copied beside it first, so a copy that fails leaves the profile as it was.
                            var temporary = target + ".sync";
                            try
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(target));
                                File.Copy(Path.Combine(entry.Value.Value, entry.Key.Replace('/', '\\')), temporary, true);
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

        // What's working and what isn't, for the instance. This runs tools, so call it off the UI thread.
        public List<Check> HealthCheck(Instance instance)
        {
            var checks = new List<Check>();
            var version = instance.Version;
            checks.Add(new Check
            {
                Name = "Fuzzy Macro files",
                Ok = version != null,
                Detail = version != null ? "Version " + version : "The files are missing. Change Version or Repair Install puts them back.",
            });
            checks.Add(new Check
            {
                Name = "This PC",
                Ok = Environment.Is64BitOperatingSystem,
                Detail = Environment.Is64BitOperatingSystem ? "Fuzzy Macro can run here." : "Fuzzy Macro needs 64-bit Windows.",
            });

            if (!Directory.Exists(EnvironmentPath))
            {
                checks.Add(new Check { Name = "Python environment", Ok = true, Detail = "Not installed yet. It downloads the first time you launch." });
            }
            else
            {
                var python = (Output(Path.Combine(EnvironmentPath, "Scripts", "python.exe"), "--version") ?? "").Trim();
                checks.Add(new Check
                {
                    Name = "Python environment",
                    Ok = python.Length > 0,
                    Detail = python.Length > 0 ? python : "fuzzy-macro-env in your user folder doesn't work. Repair Environment replaces it.",
                });
            }

            var versions = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Versions");
            bool roblox = false;
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\roblox-player")) roblox = key != null;
            if (!roblox && Directory.Exists(versions))
            {
                roblox = Directory.GetDirectories(versions).Any(folder => File.Exists(Path.Combine(folder, "RobloxPlayerBeta.exe")));
            }
            checks.Add(new Check { Name = "Roblox", Ok = roblox, Detail = roblox ? "Installed" : "Roblox isn't installed. Install it from roblox.com." });

            double gigabytes = new DriveInfo(Path.GetPathRoot(Root)).AvailableFreeSpace / 1e9;
            checks.Add(new Check
            {
                Name = "Disk space",
                Ok = gigabytes >= 1,
                Detail = gigabytes.ToString("0.0") + " GB free" + (gigabytes >= 1 ? "" : ". Free some space so updates can install."),
            });
            return checks;
        }

        static string WindowsName()
        {
            const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            try
            {
                var name = Registry.GetValue(key, "ProductName", null) as string ?? "Windows";
                var display = Registry.GetValue(key, "DisplayVersion", null) as string ?? Registry.GetValue(key, "ReleaseId", null) as string;
                var build = Registry.GetValue(key, "CurrentBuildNumber", null) as string;
                return name + (display != null ? " " + display : "") + (build != null ? " (build " + build + ")" : "");
            }
            catch (Exception) { return "Windows"; }
        }

        // What to paste into a support message: versions, this PC, the health check and the last runs.
        public string Report(Instance instance, List<Check> checks, bool running)
        {
            var lines = new List<string>
            {
                "Fuzzy Macro Launcher " + LauncherVersion,
                WindowsName() + ", " + (Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit"),
            };
            var commit = instance.Commit;
            lines.Add("Fuzzy Macro " + (instance.Version ?? "not installed") + (instance.Beta ? ", betas on" : "")
                + (commit != null ? ", from commit " + commit.Substring(0, Math.Min(7, commit.Length)) : "")
                + (instance.ExternalPath != null ? ", a copy that was already on this PC" : ""));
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
            get { return System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3); }
        }

        // A newer release of the launcher, or null when this one is the newest. This uses the network and blocks.
        public LauncherRelease CheckLauncher()
        {
            var tag = FinalUrl(LauncherLatestPage).Segments.Last().TrimEnd('/');
            var version = tag.StartsWith("v") ? tag.Substring(1) : tag;
            if (!Versions.IsVersion(version) || Versions.Compare(version, LauncherVersion) <= 0) return null;
            var update = new LauncherRelease
            {
                Version = version,
                Url = LauncherDownloadUrl + "/" + tag + "/Fuzzy-Macro-Launcher-" + version + "-Windows.zip",
            };
            // What's new is only on the API. Without it, the update is still offered.
            try
            {
                var release = Json.DeserializeObject(GetText(LauncherReleaseApi + tag)) as Dictionary<string, object>;
                object body;
                if (release != null && release.TryGetValue("body", out body) && body is string) update.Notes = (string)body;
            }
            catch (LauncherException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return update;
        }

        // Downloads the update and puts it in place of the running launcher. A running program can be renamed
        // but not overwritten, so the old copy is renamed to end in .old, which the next start deletes. Each gets
        // its own name, since one from an earlier update may still be in use. The caller then starts the new copy,
        // whose path this returns, and quits.
        public string InstallLauncher(LauncherRelease update, Progress progress)
        {
            var exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            var folder = Path.GetDirectoryName(exe);
            try
            {
                var probe = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(probe, "");
                File.Delete(probe);
            }
            catch (UnauthorizedAccessException)
            {
                throw new LauncherException("The launcher can't replace itself in " + Path.GetFileName(folder) + ". Move it to a folder you can write to first.");
            }
            var zip = Path.Combine(Downloads, "launcher.zip");
            Download(update.Url, zip, "Downloading launcher " + update.Version, progress);
            progress(-1, "Preparing the update");
            var unpacked = Path.Combine(Downloads, Guid.NewGuid().ToString("N"));
            try
            {
                ExtractZipSafely(zip, unpacked);
                var fresh = Directory.GetFiles(unpacked, "*.exe").FirstOrDefault();
                if (fresh == null) throw new LauncherException("The download didn't contain the launcher.");
                var old = exe + "." + Guid.NewGuid().ToString("N") + ".old";
                File.Move(exe, old);
                try
                {
                    File.Copy(fresh, exe, true);
                    if (File.Exists(fresh + ".config")) File.Copy(fresh + ".config", exe + ".config", true);
                }
                catch
                {
                    // The old launcher stays if the new one can't be put in.
                    File.Delete(exe);
                    File.Move(old, exe);
                    throw;
                }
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
            return exe;
        }

        #endregion

        #region Manifest and releases

        // The newest runtimes.json, or the last one fetched when offline. FUZZY_LAUNCHER_MANIFEST points
        // at another URL or file, for testing runtimes before they're published. newest refuses the one kept for
        // offline use.
        Dictionary<string, object> Manifest(bool newest = false)
        {
            var cache = Path.Combine(Root, "runtimes.json");
            var source = Environment.GetEnvironmentVariable("FUZZY_LAUNCHER_MANIFEST") ?? ManifestUrl;
            try
            {
                var text = source.StartsWith("http") ? GetText(source) : File.ReadAllText(source);
                var manifest = Json.DeserializeObject(text) as Dictionary<string, object>;
                if (manifest != null && manifest.ContainsKey("platforms"))
                {
                    File.WriteAllText(cache, text);
                    return manifest;
                }
            }
            catch (LauncherException) { }
            catch (IOException) { }
            catch (ArgumentException) { }
            var cached = newest ? null : ReadJson(cache) as Dictionary<string, object>;
            if (cached == null) throw new LauncherException("Couldn't reach GitHub. Check your internet connection.");
            return cached;
        }

        // This PC's runtimes.json entry, when it can run the version.
        static Dictionary<string, object> PlatformFor(string version, Dictionary<string, object> manifest)
        {
            var platforms = manifest["platforms"] as Dictionary<string, object>;
            object entry;
            if (version == null || platforms == null || !platforms.TryGetValue(Platform, out entry)) return null;
            var platform = entry as Dictionary<string, object>;
            return platform != null && Versions.Compare((string)platform["from"], version) <= 0 ? platform : null;
        }

        // Releases this PC can run, newest first.
        public List<Release> Releases()
        {
            var manifest = Manifest();
            var list = Json.DeserializeObject(GetCachedText(ReleasesApi, Path.Combine(Root, "releases.json"))) as object[];
            if (list == null) throw new LauncherException("GitHub sent a list of versions the launcher couldn't read.");
            var releases = new List<Release>();
            foreach (var item in list.OfType<Dictionary<string, object>>())
            {
                object tag, prerelease, body;
                // Other releases, like the one holding images, aren't versions.
                if (!item.TryGetValue("tag_name", out tag) || !Versions.IsVersion(tag as string)) continue;
                if (PlatformFor((string)tag, manifest) == null) continue;
                releases.Add(new Release
                {
                    Tag = (string)tag,
                    Beta = item.TryGetValue("prerelease", out prerelease) && prerelease is bool && (bool)prerelease,
                    Notes = item.TryGetValue("body", out body) && body is string ? (string)body : "",
                });
            }
            releases.Sort((a, b) => Versions.Compare(b.Tag, a.Tag));
            return releases;
        }

        #endregion

        #region Installing

        // Puts a release's files into the instance. Files the previous install shipped and this one
        // doesn't are removed; the user's profiles and patterns are kept.
        public void InstallRelease(string tag, Instance instance, Progress progress)
        {
            // Repair puts the same version back, which isn't a version to go back to.
            var version = instance.Version;
            bool keep = version != null && (tag != version || instance.Commit != null);
            // The zip built for the release, which the macro's updater downloads too. Older releases have none.
            InstallArchive(MacroRepo + "/releases/download/" + tag + "/Fuzzy-Macro-" + tag + ".zip",
                MacroRepo + "/archive/refs/tags/" + tag + ".zip", tag, "Downloading Fuzzy Macro " + tag, instance, keep, progress);
            File.Delete(Instance.CommitMarker(instance.MacroPath));
            File.Delete(Path.Combine(instance.Path, "commit.txt"));
        }

        // Installs the way InstallRelease does, from a commit. The instance remembers it for Repair.
        public void InstallCommit(string sha, Instance instance, Progress progress)
        {
            var commit = instance.Commit;
            bool keep = instance.Version != null && !(commit != null && sha.StartsWith(commit, StringComparison.OrdinalIgnoreCase));
            InstallArchive(MacroRepo + "/archive/" + sha + ".zip", null, sha, "Downloading Fuzzy Macro commit " + sha.Substring(0, 7), instance, keep, progress);
            File.Delete(Path.Combine(instance.Path, "commit.txt"));
            Instance.WriteCommit(sha, Instance.CommitMarker(instance.MacroPath));
        }

        // The macro's branches, main first.
        public List<string> Branches()
        {
            var list = Json.DeserializeObject(GetCachedText(MacroApi + "/branches?per_page=100", Path.Combine(Root, "branches.json"))) as object[];
            if (list == null) throw new LauncherException("GitHub sent a list of branches the launcher couldn't read.");
            var names = new List<string>();
            foreach (var item in list.OfType<Dictionary<string, object>>())
            {
                object name;
                if (item.TryGetValue("name", out name) && name is string) names.Add((string)name);
            }
            // Where releases are made from, so it's the first thing offered.
            if (names.Remove("main")) names.Insert(0, "main");
            return names;
        }

        // The newest commits on a branch, newest first.
        public List<Commit> Commits(string branch)
        {
            var query = Uri.EscapeDataString(branch);
            var list = Json.DeserializeObject(GetCachedText(MacroApi + "/commits?per_page=50&sha=" + query,
                Path.Combine(Root, "commits-" + query + ".json"))) as object[];
            if (list == null) throw new LauncherException("GitHub sent a list of commits the launcher couldn't read.");
            var commits = new List<Commit>();
            foreach (var item in list.OfType<Dictionary<string, object>>())
            {
                object sha, info, author, date, message;
                if (!item.TryGetValue("sha", out sha) || !(sha is string) || ((string)sha).Length < 7) continue;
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

        void InstallArchive(string url, string fallback, string name, string message, Instance instance, bool keepPrevious, Progress progress)
        {
            if (Directory.Exists(instance.MacroPath) && Directory.EnumerateFileSystemEntries(instance.MacroPath).Any())
                RequireKeepRunningOff(instance);
            var zip = Path.Combine(Downloads, name + ".zip");
            try { Download(url, zip, message, progress); }
            catch (LauncherException) when (fallback != null) { Download(fallback, zip, message, progress); }
            progress(-1, "Installing files");
            var unpacked = Path.Combine(Downloads, Guid.NewGuid().ToString("N"));
            try
            {
                ExtractZipSafely(zip, unpacked);
                var top = Directory.GetFileSystemEntries(unpacked);
                if (top.Length != 1 || !Directory.Exists(top[0])) throw new LauncherException("The download didn't contain Fuzzy Macro.");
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
                var path = Path.Combine(macro, relative.Replace('/', '\\'));
                if (File.Exists(path)) File.Delete(path);
                // Remove folders the deleted file leaves empty.
                for (var dir = Path.GetDirectoryName(path); dir.Length > macro.Length && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any(); dir = Path.GetDirectoryName(dir))
                {
                    Directory.Delete(dir);
                }
            }

            foreach (var relative in files)
            {
                var target = Path.Combine(macro, relative.Replace('/', '\\'));
                if (IsUserData(relative) && File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(Path.Combine(source, relative.Replace('/', '\\')), target, true);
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
        }

        // Called before fuzzy-macro-env is replaced. The window stops the Remote bridge, which runs from it.
        public Action ReleaseEnvironment;

        // Where the environment being replaced stays until the new one is in its place.
        static readonly string ReplacedPath = EnvironmentPath + ".replaced";

        // home is where the environment's python.exe is, which Scripts\python.exe starts. Python ignores the
        // runtime line, which says which one it is. A venv made by Python or install_dependencies.bat has another
        // home and no such line.
        static void WriteConfig(string folder, string home, string id)
        {
            File.WriteAllText(Path.Combine(folder, "pyvenv.cfg"), "home = " + home + "\ninclude-system-site-packages = false\nruntime = " + id + "\n");
        }

        // The runtimes.json id of the environment the launcher installed, or "" when an older launcher did, which
        // didn't note it. null when there's none or something else made it.
        static string InstalledRuntime()
        {
            string home = null, id = "";
            try
            {
                // A link means the user keeps the environment somewhere else.
                if ((File.GetAttributes(EnvironmentPath) & FileAttributes.ReparsePoint) != 0) return null;
                foreach (var line in File.ReadAllLines(Path.Combine(EnvironmentPath, "pyvenv.cfg")))
                {
                    var parts = line.Split(new[] { '=' }, 2);
                    if (parts.Length != 2) continue;
                    if (parts[0].Trim() == "home") home = parts[1].Trim();
                    if (parts[0].Trim() == "runtime") id = parts[1].Trim();
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            return string.Equals(home, EnvironmentPath, StringComparison.OrdinalIgnoreCase) ? id : null;
        }

        static bool EnvironmentInUse()
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (process.MainModule.FileName.StartsWith(EnvironmentPath + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    // Windows' own programs, and ones that just closed.
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
            return false;
        }

        // Programs that were just closed get a few seconds to end.
        void RequireEnvironmentFree()
        {
            if (ReleaseEnvironment != null) ReleaseEnvironment();
            for (var tries = 0; EnvironmentInUse(); tries++)
            {
                if (tries == 20) throw new LauncherException("The Python environment is in use. Close every copy of Fuzzy Macro and try again.");
                System.Threading.Thread.Sleep(500);
            }
        }

        // An antivirus can hold new files for a moment.
        static void MoveFolder(string from, string to)
        {
            for (var tries = 0; ; tries++)
            {
                try
                {
                    Directory.Move(from, to);
                    return;
                }
                catch (IOException) when (tries < 10) { }
                catch (UnauthorizedAccessException) when (tries < 10) { }
                System.Threading.Thread.Sleep(500);
            }
        }

        // Finishes a replacement that was cut off: puts the environment back, or recycles the one that was replaced.
        static void FinishReplacing()
        {
            if (!Directory.Exists(ReplacedPath)) return;
            try
            {
                if (Directory.Exists(EnvironmentPath)) RecycleFolder(ReplacedPath);
                else MoveFolder(ReplacedPath, EnvironmentPath);
            }
            // The next one tries again.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (OperationCanceledException) { }
        }

        // Downloads the runtime as fuzzy-macro-env. One that's already there stays in place until the new one is
        // ready, then goes to the Recycle Bin. One that works isn't replaced by one that doesn't.
        void InstallEnvironment(Dictionary<string, object> runtime, Progress progress)
        {
            FinishReplacing();
            var id = (string)runtime["id"];
            var fresh = EnvironmentPath + ".new";
            bool replacing = Directory.Exists(EnvironmentPath);
            if (replacing)
            {
                if (Directory.Exists(ReplacedPath))
                    throw new LauncherException("The launcher couldn't move “" + ReplacedPath + "” to the Recycle Bin. Delete it and try again.");
                RequireEnvironmentFree();
            }
            DeleteFolder(fresh);
            try
            {
                Fetch(runtime, fresh, "Downloading Python and libraries", progress);
                if (replacing)
                {
                    WriteConfig(fresh, fresh, id);
                    var python = Path.Combine(fresh, "Scripts", "python.exe");
                    progress(-1, "Checking the new environment");
                    if (!LibrariesLoad(python) && LibrariesLoad(Path.Combine(EnvironmentPath, "Scripts", "python.exe")))
                        throw new BrokenEnvironmentException();
                    SetUpRemote(python, progress);
                    RequireEnvironmentFree();
                }
                WriteConfig(fresh, EnvironmentPath, id);
                progress(-1, "Installing files");
                if (replacing) MoveFolder(EnvironmentPath, ReplacedPath);
                try { MoveFolder(fresh, EnvironmentPath); }
                catch
                {
                    if (replacing) MoveFolder(ReplacedPath, EnvironmentPath);
                    throw;
                }
            }
            finally
            {
                DeleteFolder(fresh);
            }
            FinishReplacing();
        }

        static bool LibrariesLoad(string python)
        {
            return File.Exists(python) && Output(python, "-I -c \"import cv2, numpy, eel, gevent, mss, pynput, onnxruntime\"") != null;
        }

        void SetUpRemote(string python, Progress progress)
        {
            var installer = Path.Combine(RemoteFolder(), "install.py");
            progress(-1, "Preparing Remote");
            if (!File.Exists(installer) || Output(python, "-s \"" + installer + "\"") == null)
                throw new LauncherException("Remote setup failed. Check your internet connection and try Launch again.");
        }

        // Whether this version of the launcher still has to look for newer environments.
        public bool EnvironmentsPending
        {
            get
            {
                object version;
                return !Settings().TryGetValue("environmentsVersion", out version) || version as string != LauncherVersion;
            }
        }

        public void SetEnvironmentsUpdated()
        {
            lock (SyncLock)
            {
                var settings = Settings();
                settings["environmentsVersion"] = LauncherVersion;
                SaveSettings(settings);
            }
        }

        // Replaces the environment and add-ons the launcher installed when runtimes.json has newer ones. One that
        // install_dependencies.bat or the user made is left alone. Returns whether anything changed. Throws when it
        // couldn't finish, which leaves what's installed working.
        public bool UpdateEnvironments(Progress progress)
        {
            FinishReplacing();
            if (!Directory.Exists(EnvironmentPath) && Directory.Exists(ReplacedPath))
                throw new LauncherException("The launcher couldn't put “" + ReplacedPath + "” back. Rename it to fuzzy-macro-env.");
            var installed = InstalledRuntime();
            var addonsPath = Path.Combine(Root, "addons");
            var folders = Directory.GetDirectories(addonsPath).Where(path => !path.EndsWith(".partial")).ToList();
            if (installed == null && folders.Count == 0) return false;

            progress(-1, "Checking for updates");
            var platforms = Manifest(true)["platforms"] as Dictionary<string, object>;
            object entry, list;
            var platform = platforms != null && platforms.TryGetValue(Platform, out entry) ? entry as Dictionary<string, object> : null;
            if (platform == null) return false;
            var runtime = (Dictionary<string, object>)platform["runtime"];
            var addons = platform.TryGetValue("addons", out list) && list is object[]
                ? ((object[])list).OfType<Dictionary<string, object>>().ToList() : new List<Dictionary<string, object>>();
            bool replace = installed != null && installed != (string)runtime["id"] && runtime.ContainsKey("url");
            // An id ends in a number that goes up with each build.
            Func<string, string> kind = id => Regex.Replace(id, @"-\d+$", "");
            var old = folders.Where(path => addons.Any(addon => kind((string)addon["id"]) == kind(Path.GetFileName(path)))
                && !addons.Any(addon => (string)addon["id"] == Path.GetFileName(path))).ToList();
            if (!replace && old.Count == 0) return false;

            var instances = Instances();
            foreach (var instance in instances) RequireKeepRunningOff(instance);
            if (replace) InstallEnvironment(runtime, progress);
            foreach (var path in old)
            {
                var addon = addons.First(a => kind((string)a["id"]) == kind(Path.GetFileName(path)));
                var folder = Path.Combine(addonsPath, (string)addon["id"]);
                // Launching downloads one that isn't needed yet.
                if (!Directory.Exists(folder) && addon.ContainsKey("url") && instances.Any(i => i.Version != null && Needs(addon, i.Version)))
                    Fetch(addon, folder, "Downloading libraries for older versions", progress);
                RecycleFolder(path);
            }
            return true;
        }

        // Whether a version of Fuzzy Macro is one the add-on is for.
        static bool Needs(Dictionary<string, object> addon, string version)
        {
            return Versions.Compare(version, (string)addon["through"]) <= 0
                && (!addon.ContainsKey("from") || Versions.Compare(version, (string)addon["from"]) >= 0);
        }

        // Python from fuzzy-macro-env, downloaded when there is none. replaceEnvironment downloads a new one and
        // sends the current one to the Recycle Bin. addon is set when the version needs that folder on PYTHONPATH.
        public string PythonFor(Instance instance, bool replaceEnvironment, Progress progress, out string addon)
        {
            addon = null;
            var version = instance.Version;
            if (version == null) throw new LauncherException("This instance's files are missing. Use Change Version to install them again.");
            var platform = PlatformFor(version, Manifest());
            if (platform == null) throw new LauncherException("Fuzzy Macro " + version + " can't run on this PC. Use Change Version to pick another version.");
            var notReady = "Fuzzy Macro " + version + " isn't ready to download yet. Try again later.";
            const string broken = "The Python environment in your user folder (fuzzy-macro-env) doesn't work. Repair replaces it.";

            var python = Path.Combine(EnvironmentPath, "Scripts", "python.exe");
            FinishReplacing();
            if (replaceEnvironment)
            {
                foreach (var other in Instances()) RequireKeepRunningOff(other);
            }
            if (replaceEnvironment || !Directory.Exists(EnvironmentPath))
            {
                var runtime = (Dictionary<string, object>)platform["runtime"];
                if (!runtime.ContainsKey("url")) throw new LauncherException(notReady);
                InstallEnvironment(runtime, progress);
            }
            else if (!File.Exists(python))
            {
                throw new LauncherException(broken);
            }

            SetUpRemote(python, progress);

            // Older versions need extra libraries on PYTHONPATH. An environment set up for such a version can have
            // them already, which the module check finds.
            object addons;
            if (!platform.TryGetValue("addons", out addons) || !(addons is object[])) return python;
            var folders = new List<string>();
            foreach (var entry in ((object[])addons).OfType<Dictionary<string, object>>())
            {
                if (!Needs(entry, version)) continue;
                var module = entry.ContainsKey("module") ? (string)entry["module"] : "easyocr";
                var found = Output(python, "-s -c \"import importlib.util, sys; print('%d.%d' % sys.version_info[:2], importlib.util.find_spec('" + module + "') is not None)\"");
                var parts = (found ?? "").Trim().Split(' ');
                if (parts.Length != 2) throw new LauncherException(broken);
                if (parts[1] == "True") continue;
                if (!entry.ContainsKey("url")) throw new LauncherException(notReady);
                if (parts[0] != (string)entry["python"])
                {
                    throw new LauncherException("Fuzzy Macro " + version + " needs Python " + entry["python"] + ", and fuzzy-macro-env in your user folder has Python "
                        + parts[0] + ". Repair replaces it.");
                }
                var folder = Path.Combine(Root, "addons", (string)entry["id"]);
                if (replaceEnvironment) DeleteFolder(folder);
                if (!Directory.Exists(folder)) Fetch(entry, folder, "Downloading libraries for older versions", progress);
                folders.Add(folder);
            }
            if (folders.Count > 0) addon = string.Join(";", folders);
            return python;
        }

        // Downloads an archive listed in runtimes.json, checks it and unpacks it as folder.
        void Fetch(Dictionary<string, object> entry, string folder, string message, Progress progress)
        {
            var url = (string)entry["url"];
            var archive = Path.Combine(Downloads, url.Substring(url.LastIndexOf('/') + 1));
            Download(url, archive, message, progress);
            progress(-1, "Checking the download");
            if (new FileInfo(archive).Length != Convert.ToInt64(entry["size"]) || Sha256(archive) != (string)entry["sha256"])
            {
                File.Delete(archive);
                throw new LauncherException("The download was damaged. Try again.");
            }

            // Unpack beside the final folder, so a stopped unpack never looks installed.
            progress(-1, "Unpacking");
            var partial = folder + ".partial";
            DeleteFolder(partial);
            try
            {
                ExtractZipSafely(archive, partial);
                Directory.Move(partial, folder);
            }
            finally
            {
                File.Delete(archive);
                DeleteFolder(partial);
            }
        }

        #endregion
    }
}

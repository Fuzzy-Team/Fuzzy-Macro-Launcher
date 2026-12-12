using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace FuzzyMacroLauncher
{
    // fraction is 0-1, or below 0 while the amount of work is unknown.
    delegate void Progress(double fraction, string message);

    // A problem to show the user as is.
    class LauncherException : Exception
    {
        public LauncherException(string message) : base(message) { }
    }

    class Release
    {
        public string Tag;
        public bool Beta;

        // How the version picker lists it.
        public override string ToString()
        {
            return Beta ? Tag + " (beta)" : Tag;
        }
    }

    class Instance
    {
        public string Folder;
        public string Name;
        public string Path;
        // The folder of a Fuzzy Macro the user already had, for an instance added with Add Existing or found
        // automatically. null for instances the launcher installed itself. Removing such an instance leaves it alone.
        public string ExternalPath;
        public string MacroPath { get { return ExternalPath ?? System.IO.Path.Combine(Path, "macro"); } }
        // What the macro prints while the launcher runs it.
        public string LogPath { get { return System.IO.Path.Combine(Path, "latest.log"); } }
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
        const string ReleasesApi = "https://api.github.com/repos/Fuzzy-Team/Fuzzy-Macro/releases?per_page=100";
        const string ManifestUrl = "https://raw.githubusercontent.com/Fuzzy-Team/Fuzzy-Macro-Launcher/main/runtimes.json";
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

        void SaveInstance(Instance instance)
        {
            var info = new Dictionary<string, object> { { "name", instance.Name } };
            if (instance.ExternalPath != null) info["macro"] = instance.ExternalPath;
            File.WriteAllText(Path.Combine(instance.Path, "instance.json"), Json.Serialize(info));
        }

        public void Recycle(Instance instance)
        {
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

        #endregion

        #region Network and files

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
                if (response != null) throw new LauncherException("The server answered with error " + (int)response.StatusCode + ".");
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
        public void ExportDebug(Instance instance, string zipPath)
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
                AddText(zip, "system_info.txt", "platform=" + Environment.OSVersion.VersionString + "\nmachine=x86_64\npython_version="
                    + (python.Length > 0 ? python : "missing") + "\nmacro_version=" + (instance.Version ?? "files missing") + "\nlauncher_version="
                    + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + "\ninstance=" + instance.Name + "\n");
            }
        }

        #endregion

        #region Manifest and releases

        // The newest runtimes.json, or the last one fetched when offline. FUZZY_LAUNCHER_MANIFEST points
        // at another URL or file, for testing runtimes before they're published.
        Dictionary<string, object> Manifest()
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
            var cached = ReadJson(cache) as Dictionary<string, object>;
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
            var list = Json.DeserializeObject(GetText(ReleasesApi)) as object[];
            if (list == null) throw new LauncherException("GitHub sent a list of versions the launcher couldn't read.");
            var releases = new List<Release>();
            foreach (var item in list.OfType<Dictionary<string, object>>())
            {
                object tag, prerelease;
                // Other releases, like the one holding images, aren't versions.
                if (!item.TryGetValue("tag_name", out tag) || !Versions.IsVersion(tag as string)) continue;
                if (PlatformFor((string)tag, manifest) == null) continue;
                releases.Add(new Release { Tag = (string)tag, Beta = item.TryGetValue("prerelease", out prerelease) && prerelease is bool && (bool)prerelease });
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
            var zip = Path.Combine(Downloads, tag + ".zip");
            Download(MacroRepo + "/archive/refs/tags/" + tag + ".zip", zip, "Downloading Fuzzy Macro " + tag, progress);
            progress(-1, "Installing files");
            var unpacked = Path.Combine(Downloads, Guid.NewGuid().ToString("N"));
            try
            {
                ZipFile.ExtractToDirectory(zip, unpacked);
                var top = Directory.GetFileSystemEntries(unpacked);
                if (top.Length != 1 || !Directory.Exists(top[0])) throw new LauncherException("The download didn't contain Fuzzy Macro.");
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

        static void CopyRelease(string source, Instance instance)
        {
            var macro = instance.MacroPath;
            var shippedPath = Path.Combine(instance.Path, "shipped.txt");
            var files = ListFiles(source);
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

        // Python from fuzzy-macro-env, downloaded when there is none. replaceEnvironment sends the current one
        // to the Recycle Bin first. addon is set when the version needs that folder on PYTHONPATH.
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
            if (replaceEnvironment && Directory.Exists(EnvironmentPath)) RecycleFolder(EnvironmentPath);
            if (!Directory.Exists(EnvironmentPath))
            {
                var runtime = (Dictionary<string, object>)platform["runtime"];
                if (!runtime.ContainsKey("url")) throw new LauncherException(notReady);
                Fetch(runtime, EnvironmentPath, "Downloading Python and libraries", progress);
                // Scripts\python.exe starts the python.exe in home.
                File.WriteAllText(Path.Combine(EnvironmentPath, "pyvenv.cfg"), "home = " + EnvironmentPath + "\ninclude-system-site-packages = false\n");
            }
            else if (!File.Exists(python))
            {
                throw new LauncherException(broken);
            }

            // Older versions need extra libraries on PYTHONPATH. An environment set up for such a version can have
            // them already, which the module check finds.
            object addons;
            if (!platform.TryGetValue("addons", out addons) || !(addons is object[])) return python;
            var folders = new List<string>();
            foreach (var entry in ((object[])addons).OfType<Dictionary<string, object>>())
            {
                if (Versions.Compare(version, (string)entry["through"]) > 0) continue;
                if (entry.ContainsKey("from") && Versions.Compare(version, (string)entry["from"]) < 0) continue;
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
                ZipFile.ExtractToDirectory(archive, partial);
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

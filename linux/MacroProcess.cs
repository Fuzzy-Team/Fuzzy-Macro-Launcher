using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace FuzzyMacroLauncher
{
    // What the launcher needs to know about the running macro, read from /proc.
    static class MacroProcess
    {
        const int Terminate = 15, Kill = 9;

        [DllImport("libc", SetLastError = true)]
        static extern int kill(int pid, int signal);

        // A process's numbers from /proc/<pid>/stat, starting at its state, or null when it's gone. The name before
        // them can hold spaces and brackets.
        static string[] Stat(int pid)
        {
            try
            {
                var text = File.ReadAllText("/proc/" + pid + "/stat");
                var fields = text.Substring(text.LastIndexOf(')') + 2).Split(' ');
                return fields.Length > 21 ? fields : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        static IEnumerable<int> All()
        {
            foreach (var folder in Directory.EnumerateDirectories("/proc"))
            {
                int pid;
                if (int.TryParse(Path.GetFileName(folder), out pid)) yield return pid;
            }
        }

        // When the process started, in ticks since this boot, and which boot. It tells a process from a later one with
        // the same number. null once it has ended.
        public static string Birth(int pid)
        {
            var stat = Stat(pid);
            if (stat == null || stat[0] == "Z") return null;
            try { return stat[19] + "@" + File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(); }
            catch (IOException) { return null; }
        }

        // How many seconds ago a process with this birth started.
        public static long Age(string birth)
        {
            try
            {
                var uptime = double.Parse(File.ReadAllText("/proc/uptime").Split(' ')[0], CultureInfo.InvariantCulture);
                return Math.Max(0, (long)(uptime - long.Parse(birth.Split('@')[0], CultureInfo.InvariantCulture) / 100.0));
            }
            catch (IOException) { return 0; }
        }

        // The process and everything it started.
        public static HashSet<int> Tree(int root)
        {
            var children = new Dictionary<int, List<int>>();
            foreach (var pid in All())
            {
                var stat = Stat(pid);
                if (stat == null) continue;
                int parent = int.Parse(stat[1], CultureInfo.InvariantCulture);
                List<int> list;
                if (!children.TryGetValue(parent, out list)) children[parent] = list = new List<int>();
                list.Add(pid);
            }
            var tree = new HashSet<int> { root };
            var queue = new Queue<int>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                List<int> list;
                if (!children.TryGetValue(queue.Dequeue(), out list)) continue;
                foreach (var child in list) if (tree.Add(child)) queue.Enqueue(child);
            }
            return tree;
        }

        // Asks the macro to close. It lets go of held keys and sends its session report first.
        public static bool Stop(int pid)
        {
            return kill(pid, Terminate) == 0;
        }

        // Ends a macro that didn't close when asked, with everything it started.
        public static void End(int pid)
        {
            foreach (var each in Tree(pid)) kill(each, Kill);
        }

        // The macro's window is a browser that stays open after the macro ends. Only one this macro started is closed:
        // it's in the macro's process group, so a browser of the user's own is left alone.
        public static void CloseWindows(int group)
        {
            foreach (var pid in All())
            {
                var stat = Stat(pid);
                if (stat == null || stat[2] != group.ToString(CultureInfo.InvariantCulture)) continue;
                string command;
                try { command = Encoding.UTF8.GetString(File.ReadAllBytes("/proc/" + pid + "/cmdline")); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                if (command.Contains("--app=http://localhost") || command.Contains("--fuzzy-url=")) kill(pid, Terminate);
            }
        }

        // True once the macro has its window open: it serves the window from a local port, and a browser is connected
        // to that port.
        public static bool IsOpen(int root)
        {
            var sockets = new HashSet<string>();
            foreach (var pid in Tree(root))
            {
                try
                {
                    foreach (var file in new DirectoryInfo("/proc/" + pid + "/fd").EnumerateFileSystemInfos())
                    {
                        var target = file.LinkTarget;
                        if (target != null && target.StartsWith("socket:[")) sockets.Add(target.Substring(8, target.Length - 9));
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            var servers = new HashSet<string>();
            var connected = new HashSet<string>();
            foreach (var table in new[] { "/proc/net/tcp", "/proc/net/tcp6" })
            {
                string[] lines;
                try { lines = File.ReadAllLines(table); }
                catch (IOException) { continue; }
                // Columns: number, local address:port, remote address:port, state, queues, timer, retries, user, timeout, socket.
                foreach (var line in lines.Skip(1))
                {
                    var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (columns.Length < 10 || !sockets.Contains(columns[9])) continue;
                    var port = columns[1].Substring(columns[1].LastIndexOf(':') + 1);
                    if (columns[3] == "0A") servers.Add(port);
                    else if (columns[3] == "01" && IsLocal(columns[1]) && IsLocal(columns[2])) connected.Add(port);
                }
            }
            servers.IntersectWith(connected);
            return servers.Count > 0;
        }

        // 127.0.0.1, ::1 and 127.0.0.1 written as IPv6, in the byte order /proc uses.
        static bool IsLocal(string address)
        {
            var ip = address.Substring(0, address.LastIndexOf(':'));
            return ip == "0100007F" || ip == "00000000000000000000000001000000" || ip == "0000000000000000FFFF00000100007F";
        }

        // The processor time a process has used in ticks of a hundredth of a second, and its memory in bytes.
        internal static bool Usage(int pid, out long ticks, out double memory)
        {
            ticks = 0;
            memory = 0;
            var stat = Stat(pid);
            if (stat == null) return false;
            ticks = long.Parse(stat[11], CultureInfo.InvariantCulture) + long.Parse(stat[12], CultureInfo.InvariantCulture);
            memory = long.Parse(stat[21], CultureInfo.InvariantCulture) * (double)Environment.SystemPageSize;
            return true;
        }
    }

    // The CPU and memory of the macro and everything it started.
    class UsageMeter
    {
        Dictionary<int, long> used = new Dictionary<int, long>();
        long measuredAt;

        // cpu is percent of one core since the last call, and memory is in bytes. The first call only sets the starting
        // point, so it returns false, and so does a macro that has ended.
        public bool Measure(int root, out double cpu, out double memory)
        {
            cpu = memory = 0;
            var now = Stopwatch.GetTimestamp();
            var seen = new Dictionary<int, long>();
            double newTicks = 0;
            foreach (var pid in MacroProcess.Tree(root))
            {
                long ticks, before;
                double bytes;
                if (!MacroProcess.Usage(pid, out ticks, out bytes)) continue;
                seen[pid] = ticks;
                memory += bytes;
                // A process that wasn't there last time started since, so all its time is new.
                newTicks += used.TryGetValue(pid, out before) ? Math.Max(0, ticks - before) : ticks;
            }
            bool started = measuredAt != 0;
            double seconds = (now - measuredAt) / (double)Stopwatch.Frequency;
            used = seen;
            measuredAt = now;
            if (!started || !seen.ContainsKey(root) || seconds <= 0) return false;
            cpu = newTicks / seconds;
            return true;
        }
    }
}

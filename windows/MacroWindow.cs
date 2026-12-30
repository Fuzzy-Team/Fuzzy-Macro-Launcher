using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FuzzyMacroLauncher
{
    // Tells whether a running macro has opened its window. The macro serves its window from a local
    // port, and the window is open once a browser is connected to that port.
    static class MacroWindow
    {
        const uint SnapshotProcesses = 2;

#pragma warning disable 0169, 0649
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ProcessEntry
        {
            public uint Size;
            public uint Usage;
            public uint ProcessId;
            public IntPtr DefaultHeap;
            public uint Module;
            public uint Threads;
            public uint ParentProcessId;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string ExeFile;
        }
#pragma warning restore 0169, 0649

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint process);

        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode)]
        static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode)]
        static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        // The process and everything it started, since cmd starts Python, which can start another Python.
        internal static HashSet<int> Tree(int root)
        {
            var parents = new Dictionary<int, List<int>>();
            var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
            if (snapshot == new IntPtr(-1)) return new HashSet<int> { root };
            try
            {
                var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                for (bool more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
                {
                    List<int> children;
                    if (!parents.TryGetValue((int)entry.ParentProcessId, out children)) parents[(int)entry.ParentProcessId] = children = new List<int>();
                    children.Add((int)entry.ProcessId);
                }
            }
            finally
            {
                CloseHandle(snapshot);
            }
            var tree = new HashSet<int> { root };
            var queue = new Queue<int>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                List<int> children;
                if (!parents.TryGetValue(queue.Dequeue(), out children)) continue;
                foreach (var child in children) if (tree.Add(child)) queue.Enqueue(child);
            }
            return tree;
        }

        static bool IsLocal(string address)
        {
            return address.StartsWith("127.0.0.1:") || address.StartsWith("[::1]:");
        }

        static string Port(string address)
        {
            return address.Substring(address.LastIndexOf(':') + 1);
        }

        // True when the macro (process root, or anything it started) has a connection on a port it listens on.
        // Every row of netstat's list has the same columns in any language: protocol, local address,
        // remote address, state, process. A listening port has no remote port.
        public static bool IsOpen(int root)
        {
            string output;
            try
            {
                var info = new ProcessStartInfo("netstat.exe", "-ano") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (var process = Process.Start(info))
                {
                    output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false;
            }
            var tree = Tree(root);
            var servers = new HashSet<string>();
            var clients = new HashSet<string>();
            foreach (var line in output.Split('\n'))
            {
                var columns = line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                int pid;
                if (columns.Length != 5 || columns[0] != "TCP" || !int.TryParse(columns[4], out pid) || !tree.Contains(pid)) continue;
                var local = columns[1];
                var remote = columns[2];
                if (Port(remote) == "0")
                {
                    servers.Add(Port(local));
                }
                else if (IsLocal(local) && IsLocal(remote))
                {
                    clients.Add(Port(local));
                }
            }
            servers.IntersectWith(clients);
            return servers.Count > 0;
        }
    }

    // The CPU and memory of the macro and everything it started. A macro can run as administrator
    // when the launcher doesn't, so processes are opened for limited information only, which Windows allows.
    class UsageMeter
    {
        const uint Terminate = 0x0001;
        const uint QueryLimitedInformation = 0x1000;
        const int AccessDenied = 5;

#pragma warning disable 0169, 0649
        [StructLayout(LayoutKind.Sequential)]
        struct MemoryCounters
        {
            public uint Size;
            public uint PageFaults;
            public UIntPtr PeakWorkingSet;
            public UIntPtr WorkingSet;
            public UIntPtr QuotaPeakPagedPool;
            public UIntPtr QuotaPagedPool;
            public UIntPtr QuotaPeakNonPagedPool;
            public UIntPtr QuotaNonPagedPool;
            public UIntPtr Pagefile;
            public UIntPtr PeakPagefile;
        }
#pragma warning restore 0169, 0649

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int process);

        [DllImport("kernel32.dll")]
        static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);

        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
        static extern bool GetProcessMemoryInfo(IntPtr process, ref MemoryCounters counters, uint size);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        // Whether this launcher may end the process. Windows refuses when only that one runs as administrator.
        public static bool CanEnd(int id)
        {
            var handle = OpenProcess(Terminate, false, id);
            if (handle == IntPtr.Zero) return Marshal.GetLastWin32Error() != AccessDenied;
            CloseHandle(handle);
            return true;
        }

        // The processor time each process had used at the last measurement, and when that was.
        public static long Birth(int id)
        {
            var handle = OpenProcess(QueryLimitedInformation, false, id);
            if (handle == IntPtr.Zero) return 0;
            try
            {
                long created, exited, kernel, user;
                return GetProcessTimes(handle, out created, out exited, out kernel, out user) && exited == 0 ? created : 0;
            }
            finally { CloseHandle(handle); }
        }

        Dictionary<int, long> used = new Dictionary<int, long>();
        long measuredAt;

        // cpu is percent of one core since the last call, and memory is the working set in bytes. The first call only
        // sets the starting point, so it returns false, and so does a macro that can't be read.
        public bool Measure(int root, out double cpu, out double memory)
        {
            cpu = memory = 0;
            var now = Stopwatch.GetTimestamp();
            var seen = new Dictionary<int, long>();
            double newTime = 0;
            bool rootRead = false;
            foreach (var pid in MacroWindow.Tree(root))
            {
                var handle = OpenProcess(QueryLimitedInformation, false, pid);
                if (handle == IntPtr.Zero) continue;
                try
                {
                    long created, exited, kernel, user;
                    if (!GetProcessTimes(handle, out created, out exited, out kernel, out user)) continue;
                    var total = kernel + user;
                    seen[pid] = total;
                    long before;
                    // A process that wasn't there last time started since, so all its time is new.
                    newTime += used.TryGetValue(pid, out before) ? Math.Max(0, total - before) : total;
                    var counters = new MemoryCounters();
                    counters.Size = (uint)Marshal.SizeOf(typeof(MemoryCounters));
                    if (GetProcessMemoryInfo(handle, ref counters, counters.Size)) memory += (double)counters.WorkingSet.ToUInt64();
                    if (pid == root) rootRead = true;
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            bool started = measuredAt != 0;
            double seconds = (now - measuredAt) / (double)Stopwatch.Frequency;
            used = seen;
            measuredAt = now;
            if (!started || !rootRead || seconds <= 0) return false;
            // Processor time counts in 100 nanosecond steps.
            cpu = newTime / 1e7 / seconds * 100;
            return true;
        }
    }
}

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
        static HashSet<int> Tree(int root)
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
}

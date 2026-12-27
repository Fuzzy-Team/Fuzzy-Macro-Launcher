using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace FuzzyMacroLauncher
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int process);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SetCurrentProcessExplicitAppUserModelID(string id);

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!Environment.Is64BitOperatingSystem)
            {
                MessageBox.Show("Fuzzy Macro needs 64-bit Windows.", "Fuzzy Macro Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            // A fuzzylauncher:// link, which Windows passes as the one argument.
            var link = args.FirstOrDefault(a => a.StartsWith("fuzzylauncher:", StringComparison.OrdinalIgnoreCase));
            bool first;
            var mutex = new Mutex(true, "Local\\FuzzyMacroLauncher", out first);
            // An update starts the new launcher while the old one is still closing.
            if (!first && args.Contains("--restarted"))
            {
                try { first = mutex.WaitOne(15000); }
                catch (AbandonedMutexException) { first = true; }
            }
            if (!first)
            {
                Forward(link ?? "");
                mutex.Dispose();
                return;
            }
            bool skipElevate = args.Contains("--login") || args.Contains("--no-elevate") || args.Contains("--restarted");
            if (!skipElevate && !Launcher.IsElevated && new Launcher().RemoteControlsEnabled())
            {
                mutex.ReleaseMutex();
                mutex.Dispose();
                if (RelaunchElevated(link)) return;
                mutex = new Mutex(true, "Local\\FuzzyMacroLauncher", out first);
                if (!first)
                {
                    Forward(link ?? "");
                    mutex.Dispose();
                    return;
                }
            }
            // Groups Fuzzy Macro's launcher window under the launcher's taskbar button. window.js sets the same ID.
            if (new Launcher().BoolSetting("launcherWindow", false))
                SetCurrentProcessExplicitAppUserModelID("FuzzyTeam.FuzzyMacroLauncher");
            try
            {
                Application.Run(new MainForm(link));
            }
            finally
            {
                mutex.ReleaseMutex();
                mutex.Dispose();
            }
        }

        static bool RelaunchElevated(string link)
        {
            try
            {
                var arguments = link != null ? "\"" + link.Replace("\"", "\\\"") + "\" --restarted" : "--restarted";
                return Process.Start(new ProcessStartInfo(Application.ExecutablePath, arguments)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                }) != null;
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        static string PipeName
        {
            get { return "FuzzyMacroLauncher-" + Environment.UserName; }
        }

        // Hands a link to the launcher that's already open, or an empty message to bring its window to the front.
        static void Forward(string message)
        {
            // This process was just started by the user, so it may pass the front to the other one.
            AllowSetForegroundWindow(-1);
            try
            {
                using (var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    pipe.Connect(5000);
                    var bytes = new UTF8Encoding(false).GetBytes(message);
                    pipe.Write(bytes, 0, bytes.Length);
                }
            }
            catch (TimeoutException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Takes what later launchers forward, on a background thread. received runs on that thread.
        public sealed class Listener : IDisposable
        {
            readonly Action<string> received;
            volatile bool stopped;

            public Listener(Action<string> received)
            {
                this.received = received;
                var thread = new Thread(Run) { IsBackground = true };
                thread.Start();
            }

            [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string stringSecurityDescriptor, uint stringSDRevision, out IntPtr securityDescriptor, out UIntPtr securityDescriptorSize);

            [DllImport("advapi32.dll", SetLastError = true)]
            static extern bool GetSecurityDescriptorSacl(IntPtr pSecurityDescriptor, out bool lpbSaclPresent, out IntPtr pSacl, out bool lpbSaclDefaulted);

            [DllImport("advapi32.dll", SetLastError = true)]
            static extern uint SetSecurityInfo(SafeHandle handle, int objectType, uint securityInfo, IntPtr psidOwner, IntPtr psidGroup, IntPtr pDacl, IntPtr pSacl);

            [DllImport("kernel32.dll")]
            static extern IntPtr LocalFree(IntPtr hMem);

            // Lets standard-privilege links from the same user reach an elevated Launcher's pipe.
            static void AllowMediumIntegrity(SafeHandle handle)
            {
                IntPtr descriptor = IntPtr.Zero;
                try
                {
                    UIntPtr size;
                    bool present, defaulted;
                    IntPtr sacl;
                    if (!ConvertStringSecurityDescriptorToSecurityDescriptor("S:(ML;;NW;;;ME)", 1, out descriptor, out size)) return;
                    if (!GetSecurityDescriptorSacl(descriptor, out present, out sacl, out defaulted) || !present) return;
                    SetSecurityInfo(handle, 6, 0x10, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, sacl);
                }
                catch { }
                finally
                {
                    if (descriptor != IntPtr.Zero) LocalFree(descriptor);
                }
            }

            void Run()
            {
                while (!stopped)
                {
                    try
                    {
                        var security = new PipeSecurity();
                        using (var identity = WindowsIdentity.GetCurrent())
                        {
                            security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
                        }
                        using (var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security))
                        {
                            if (Launcher.IsElevated) AllowMediumIntegrity(pipe.SafePipeHandle);
                            pipe.WaitForConnection();
                            using (var reader = new StreamReader(pipe, Encoding.UTF8))
                            {
                                var message = reader.ReadToEnd();
                                if (!stopped) received(message);
                            }
                        }
                    }
                    catch (IOException)
                    {
                        // A client that left early, or a pipe that couldn't open. Don't spin on it.
                        Thread.Sleep(200);
                    }
                }
            }

            // Wakes the thread, which is waiting for a client, with one of its own.
            public void Dispose()
            {
                stopped = true;
                try
                {
                    using (var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out)) pipe.Connect(500);
                }
                catch (TimeoutException) { }
                catch (IOException) { }
            }
        }
    }
}

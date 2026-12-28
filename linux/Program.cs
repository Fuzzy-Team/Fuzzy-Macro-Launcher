using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace FuzzyMacroLauncher
{
    class App : Application
    {
        public override void Initialize()
        {
            Name = "Fuzzy Macro Launcher";
            Look.Apply(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            if (desktop != null)
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var window = new MainWindow(Program.Link);
                window.Closed += (s, e) => desktop.Shutdown();
                window.Begin(Program.AtLogin);
            }
            base.OnFrameworkInitializationCompleted();
        }
    }

    static class Program
    {
        // The fuzzylauncher:// link that opened the launcher, or null.
        public static string Link;
        public static bool AtLogin;

        [STAThread]
        static int Main(string[] args)
        {
            Link = args.FirstOrDefault(a => a.StartsWith("fuzzylauncher:", StringComparison.OrdinalIgnoreCase));
            AtLogin = args.Contains("--login");
            var root = new Launcher().Root;
            // An update starts the new launcher while the old one is still closing.
            using (var hold = Hold(root, args.Contains("--restarted") ? 15 : 0))
            {
                if (hold == null)
                {
                    Forward(root, Link ?? "");
                    return 0;
                }
                return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
        }

        public static AppBuilder BuildAvaloniaApp()
        {
            var builder = AppBuilder.Configure<App>().UsePlatformDetect().With(new X11PlatformOptions { WmClass = "fuzzy-macro-launcher" });
            // Wayland desktops run X11 apps through XWayland, which is steadier than Avalonia's own Wayland support: that
            // crashes on GNOME when a window hides with a menu open. It's for a desktop without XWayland.
            bool x11 = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
            return x11 || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ? builder : builder.UseWayland();
        }

        // The file only one launcher can hold open, or null when another one has it.
        static FileStream Hold(string root, int seconds)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return new FileStream(Path.Combine(root, "launcher.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException)
                {
                    if (attempt >= seconds * 5) return null;
                    Thread.Sleep(200);
                }
            }
        }

        // remote/fuzzy_remote.py sends its links here too.
        static string SocketPath(string root)
        {
            return Path.Combine(root, "launcher.sock");
        }

        // Hands a link to the launcher that's already open, or an empty message to bring its window to the front.
        static void Forward(string root, string message)
        {
            try
            {
                using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
                {
                    socket.Connect(new UnixDomainSocketEndPoint(SocketPath(root)));
                    socket.Send(Encoding.UTF8.GetBytes(message));
                }
            }
            catch (Exception e) when (e is SocketException || e is ArgumentException) { }
        }

        // Takes what later launchers forward, on a background thread. received runs on that thread.
        public sealed class Listener : IDisposable
        {
            readonly Socket socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            readonly string path;

            public Listener(string root, Action<string> received)
            {
                path = SocketPath(root);
                // Only one launcher runs, so a socket that's already there is left from one that crashed.
                File.Delete(path);
                socket.Bind(new UnixDomainSocketEndPoint(path));
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                socket.Listen(4);
                new Thread(() => Run(received)) { IsBackground = true }.Start();
            }

            void Run(Action<string> received)
            {
                while (true)
                {
                    Socket client;
                    try { client = socket.Accept(); }
                    catch (SocketException) { return; }
                    catch (ObjectDisposedException) { return; }
                    try
                    {
                        client.ReceiveTimeout = 5000;
                        using (var stream = new NetworkStream(client, true))
                        using (var reader = new StreamReader(stream, Encoding.UTF8)) received(reader.ReadToEnd());
                    }
                    catch (Exception e) when (e is IOException || e is SocketException) { }
                }
            }

            public void Dispose()
            {
                socket.Dispose();
                try { File.Delete(path); }
                catch (IOException) { }
            }
        }
    }
}

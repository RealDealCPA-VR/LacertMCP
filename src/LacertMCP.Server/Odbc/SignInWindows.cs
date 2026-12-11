using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LacertMCP.Server.Odbc
{
    /// <summary>
    /// Round 12 — on the office PC, with no live Intuit sign-in, the Lacerte ODBC
    /// driver opened an interactive "Intuit Sign In" window inside the CLI and the
    /// read waited on it forever. A console program (the CLI, the detail-write
    /// worker) shows no window of its own, so a visible top-level window owned by
    /// this process while a read runs is the driver's: the caller stops at once
    /// instead of waiting. Windows only; elsewhere every check answers "none".
    /// </summary>
    public static class SignInWindows
    {
        /// <summary>
        /// The title of a visible top-level window this process owns (not its
        /// console window), "(untitled window)" for one without a title, or null.
        /// Never throws.
        /// </summary>
        public static string? OwnVisibleWindow()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
            try
            {
                uint self = GetCurrentProcessId();
                IntPtr console = GetConsoleWindow();
                string? found = null;
                EnumWindows((h, _) =>
                {
                    if (h == console || !IsWindowVisible(h)) return true;
                    GetWindowThreadProcessId(h, out var pid);
                    if (pid != self) return true;
                    var title = Title(h);
                    found = title.Length > 0 ? title : "(untitled window)";
                    return false;
                }, IntPtr.Zero);
                return found;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>True for a title that names a sign-in: "Intuit", "Sign In", "Sign-in", "SignIn".</summary>
        public static bool LooksLikeSignIn(string? title)
        {
            if (string.IsNullOrEmpty(title)) return false;
            var t = title!.ToLowerInvariant();
            return t.Contains("intuit") || t.Contains("sign in") || t.Contains("sign-in") || t.Contains("signin");
        }

        /// <summary>
        /// Diagnostics: every visible window on this desktop whose title looks like a
        /// sign-in (<see cref="LooksLikeSignIn"/>), as <c>"title" (PROCESS, pid N)</c>.
        /// Never throws.
        /// </summary>
        public static IReadOnlyList<string> SignInLikeWindows()
        {
            var list = new List<string>();
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return list;
            try
            {
                EnumWindows((h, _) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    var title = Title(h);
                    if (!LooksLikeSignIn(title)) return true;
                    GetWindowThreadProcessId(h, out var pid);
                    list.Add("\"" + title + "\" (" + ProcessName(pid) + ", pid " + pid.ToString(CultureInfo.InvariantCulture) + ")");
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception)
            {
                // diagnostics only
            }
            return list;
        }

        /// <summary>
        /// Polls <see cref="OwnVisibleWindow"/> every <paramref name="every"/> on a
        /// background thread and calls <paramref name="onWindow"/> once with the first
        /// title seen. Dispose stops it.
        /// </summary>
        public static IDisposable Watch(Action<string> onWindow, TimeSpan every)
        {
            if (onWindow == null) throw new ArgumentNullException(nameof(onWindow));
            var stop = new CancellationTokenSource();
            var thread = new Thread(() =>
            {
                try
                {
                    while (!stop.Token.WaitHandle.WaitOne(every))
                    {
                        var title = OwnVisibleWindow();
                        if (title != null)
                        {
                            onWindow(title);
                            return;
                        }
                    }
                }
                catch (Exception)
                {
                    // the watch never takes the process down
                }
            })
            {
                IsBackground = true,
                Name = "sign-in window watch",
            };
            thread.Start();
            return new Stopper(stop);
        }

        /// <summary>
        /// Ends this process at once with <paramref name="exitCode"/>. A thread is still
        /// inside the driver (its sign-in window open); a normal exit could wait on it.
        /// The window closes with the process.
        /// </summary>
        public static void TerminateThisProcess(int exitCode)
        {
            try
            {
                Console.Out.Flush();
                Console.Error.Flush();
            }
            catch (Exception)
            {
                // best effort
            }
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                TerminateProcess(GetCurrentProcess(), unchecked((uint)exitCode));
            }
            Environment.Exit(exitCode);
        }

        private sealed class Stopper : IDisposable
        {
            private readonly CancellationTokenSource _stop;
            public Stopper(CancellationTokenSource stop) { _stop = stop; }
            public void Dispose()
            {
                try { _stop.Cancel(); } catch (ObjectDisposedException) { }
            }
        }

        private static string Title(IntPtr h)
        {
            int len = GetWindowTextLength(h);
            if (len <= 0) return string.Empty;
            var sb = new StringBuilder(len + 1);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString().Trim();
        }

        private static string ProcessName(uint pid)
        {
            try
            {
                using var p = Process.GetProcessById((int)pid);
                return p.ProcessName;
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(IntPtr process, uint exitCode);
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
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
    ///
    /// <para>
    /// Round 13 — on the PC the window did not belong to the CLI: Intuit's
    /// <c>AccountServer</c> process showed it ("Sign In"), and it stayed open after
    /// the CLI stopped. Four were open by the end, one per run. So a read also
    /// watches for a NEW visible window of that process (<see cref="SignInWatch"/>),
    /// closes the ones that appeared during its read, and a command refuses to start
    /// reading while one is already open (<see cref="IntuitSignInWindows"/>).
    /// </para>
    /// </summary>
    public static class SignInWindows
    {
        /// <summary>
        /// Round 13 — the Intuit process that shows the sign-in window the Lacerte
        /// driver asks for ("Sign In", <c>AccountServer</c>, on the office PC).
        /// </summary>
        public static readonly IReadOnlyList<string> IntuitSignInProcesses = new[] { "AccountServer" };

        /// <summary>One visible top-level window.</summary>
        public sealed class WindowInfo
        {
            public WindowInfo(IntPtr handle, string title, string process, uint pid)
            {
                Handle = handle;
                Title = title ?? string.Empty;
                Process = process ?? "?";
                Pid = pid;
            }

            public IntPtr Handle { get; }
            public string Title { get; }
            public string Process { get; }
            public uint Pid { get; }

            public override string ToString()
                => "\"" + (Title.Length > 0 ? Title : "(untitled window)") + "\" (" + Process + ", pid " + Pid.ToString(CultureInfo.InvariantCulture) + ")";
        }

        /// <summary>
        /// Round 13 — every visible, titled top-level window of an Intuit sign-in
        /// process (<see cref="IntuitSignInProcesses"/>) on this desktop. Never throws.
        /// </summary>
        public static IReadOnlyList<WindowInfo> IntuitSignInWindows()
        {
            var list = new List<WindowInfo>();
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return list;
            try
            {
                var pids = new Dictionary<uint, string>();
                foreach (var name in IntuitSignInProcesses)
                {
                    foreach (var p in Process.GetProcessesByName(name))
                    {
                        using (p) pids[(uint)p.Id] = name;
                    }
                }
                if (pids.Count == 0) return list;
                EnumWindows((h, _) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    GetWindowThreadProcessId(h, out var pid);
                    if (!pids.TryGetValue(pid, out var name)) return true;
                    var title = Title(h);
                    if (title.Length == 0) return true;
                    if (GetWindowRect(h, out var r) && (r.Right - r.Left <= 0 || r.Bottom - r.Top <= 0)) return true;
                    list.Add(new WindowInfo(h, title, name, pid));
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception)
            {
                // a check that can't run finds nothing
            }
            return list;
        }

        /// <summary>
        /// <c>"Sign In" (AccountServer, pid 25812) x4</c>: the windows grouped by
        /// title and process, "none" for an empty list.
        /// </summary>
        public static string Describe(IEnumerable<WindowInfo>? windows)
        {
            var groups = (windows ?? Enumerable.Empty<WindowInfo>())
                .GroupBy(w => w.ToString(), StringComparer.Ordinal)
                .Select(g => g.Count() > 1 ? g.Key + " x" + g.Count().ToString(CultureInfo.InvariantCulture) : g.Key)
                .ToList();
            return groups.Count == 0 ? "none" : string.Join("; ", groups);
        }

        /// <summary>
        /// Round 13 — asks each window to close (as its X button does: the sign-in it
        /// shows is cancelled) and waits up to <paramref name="wait"/> for it to go.
        /// Only for windows a read of ours made appear. Never throws.
        /// </summary>
        public static (IReadOnlyList<WindowInfo> Closed, IReadOnlyList<WindowInfo> Left) Close(IReadOnlyList<WindowInfo> windows, TimeSpan wait)
        {
            var closed = new List<WindowInfo>();
            var left = new List<WindowInfo>();
            if (windows == null || windows.Count == 0) return (closed, left);
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                left.AddRange(windows);
                return (closed, left);
            }
            try
            {
                foreach (var w in windows) PostMessage(w.Handle, WmClose, IntPtr.Zero, IntPtr.Zero);
                var clock = Stopwatch.StartNew();
                while (windows.Any(w => IsWindow(w.Handle)) && clock.Elapsed < wait) Thread.Sleep(100);
                foreach (var w in windows) (IsWindow(w.Handle) ? left : closed).Add(w);
            }
            catch (Exception)
            {
                left.Clear();
                closed.Clear();
                left.AddRange(windows);
            }
            return (closed, left);
        }

        /// <summary>
        /// Round 16 — puts a sign-in window in front of the others, for <c>lacerte-mcp login</c>
        /// to have the operator finish it. On the office PC (Run 20) AccountServer's "Sign In"
        /// windows opened behind other windows and the operator, at the PC, never saw them.
        /// Restores it if minimized, raises it above every window (topmost, then not), and asks
        /// for the foreground with this thread's input attached to the foreground window's (a
        /// console program may not take the foreground on its own). True when Windows says it is
        /// in front; a false still leaves it raised. Never throws.
        /// </summary>
        public static bool BringToFront(WindowInfo window)
        {
            if (window == null || Environment.OSVersion.Platform != PlatformID.Win32NT) return false;
            try
            {
                var h = window.Handle;
                if (!IsWindow(h)) return false;
                if (IsIconic(h)) ShowWindow(h, SwRestore);
                SetWindowPos(h, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
                SetWindowPos(h, HwndNoTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
                var me = GetCurrentThreadId();
                var front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
                var attached = front != 0 && front != me && AttachThreadInput(me, front, true);
                try
                {
                    BringWindowToTop(h);
                    return SetForegroundWindow(h);
                }
                finally
                {
                    if (attached) AttachThreadInput(me, front, false);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Round 16 — whether the window is still there. Never throws.</summary>
        public static bool StillOpen(WindowInfo window)
        {
            if (window == null || Environment.OSVersion.Platform != PlatformID.Win32NT) return false;
            try { return IsWindow(window.Handle); }
            catch (Exception) { return false; }
        }

        /// <summary>What a stop says about the windows it tried to close.</summary>
        public static string ClosedNote(IReadOnlyList<WindowInfo> closed, IReadOnlyList<WindowInfo> left)
        {
            var parts = new List<string>();
            if (closed.Count > 0) parts.Add("closed the sign-in window it caused (" + Describe(closed) + ")");
            if (left.Count > 0) parts.Add("could not close " + Describe(left) + ": close it by hand");
            return parts.Count == 0 ? string.Empty : string.Join("; ", parts);
        }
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
        /// Polls <paramref name="watch"/> every <paramref name="every"/> on a background
        /// thread and calls <paramref name="onWindow"/> once with the first sighting.
        /// The watch's baseline is taken here, before the first poll. Dispose stops it.
        /// </summary>
        public static IDisposable Watch(SignInWatch watch, Action<SignInSighting> onWindow, TimeSpan every)
        {
            if (watch == null) throw new ArgumentNullException(nameof(watch));
            if (onWindow == null) throw new ArgumentNullException(nameof(onWindow));
            watch.Baseline();
            var stop = new CancellationTokenSource();
            var thread = new Thread(() =>
            {
                try
                {
                    while (!stop.Token.WaitHandle.WaitOne(every))
                    {
                        var seen = watch.Check();
                        if (seen != null)
                        {
                            onWindow(seen);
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

        private const uint WmClose = 0x0010;
        private const int SwRestore = 9;
        private static readonly IntPtr HwndTopmost = new IntPtr(-1);
        private static readonly IntPtr HwndNoTopmost = new IntPtr(-2);
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpShowWindow = 0x0040;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hWnd, int cmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool attach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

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

    /// <summary>
    /// Round 13 — what a read watches for: a window of this process (the driver's,
    /// round 12), or a window of Intuit's sign-in process that was not open when
    /// <see cref="Baseline"/> ran (the driver asked AccountServer for a sign-in).
    /// </summary>
    public sealed class SignInWatch
    {
        private HashSet<IntPtr> _before = new HashSet<IntPtr>();

        public Func<string?> OwnWindow { get; set; } = SignInWindows.OwnVisibleWindow;
        public Func<IReadOnlyList<SignInWindows.WindowInfo>> IntuitWindows { get; set; } = SignInWindows.IntuitSignInWindows;

        /// <summary>Records the Intuit sign-in windows open now and returns them.</summary>
        public IReadOnlyList<SignInWindows.WindowInfo> Baseline()
        {
            var now = IntuitWindows() ?? Array.Empty<SignInWindows.WindowInfo>();
            _before = new HashSet<IntPtr>(now.Select(w => w.Handle));
            return now;
        }

        /// <summary>A sighting, or null while there is none.</summary>
        public SignInSighting? Check()
        {
            var own = OwnWindow();
            var fresh = (IntuitWindows() ?? Array.Empty<SignInWindows.WindowInfo>())
                .Where(w => !_before.Contains(w.Handle))
                .ToList();
            return own == null && fresh.Count == 0 ? null : new SignInSighting(own, fresh);
        }
    }

    /// <summary>Round 13 — a sign-in window that appeared during a read.</summary>
    public sealed class SignInSighting
    {
        public SignInSighting(string? ownWindowTitle, IReadOnlyList<SignInWindows.WindowInfo> newIntuitWindows)
        {
            OwnWindowTitle = ownWindowTitle;
            NewIntuitWindows = newIntuitWindows ?? Array.Empty<SignInWindows.WindowInfo>();
        }

        /// <summary>The title of this process's own window, if one appeared.</summary>
        public string? OwnWindowTitle { get; }

        /// <summary>Intuit sign-in windows that were not open before the read.</summary>
        public IReadOnlyList<SignInWindows.WindowInfo> NewIntuitWindows { get; }

        /// <summary><c>"Sign In" (AccountServer, pid 25812)</c>, or the own window's title.</summary>
        public string Describe()
        {
            var parts = new List<string>();
            if (NewIntuitWindows.Count > 0) parts.Add(SignInWindows.Describe(NewIntuitWindows));
            if (OwnWindowTitle != null) parts.Add("\"" + OwnWindowTitle + "\" (this process)");
            return string.Join("; ", parts);
        }
    }
}

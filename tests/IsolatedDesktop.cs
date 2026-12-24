using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AstraPDF.Tests
{
    // Keep the reader, settings, named pipe and input queue separate from the interactive user.
    // Never switch the input desktop, even when setup fails.
    internal static class IsolatedDesktop
    {
        private const string Prefix = "AstraPDF-Test-";
        private const string ChildVariable = "ASTRAPDF_TEST_DESKTOP";

        internal static bool IsChild => Environment.GetEnvironmentVariable(ChildVariable) != null;

        internal static string VerifyChild()
        {
            string name = Environment.GetEnvironmentVariable(ChildVariable);
            var current = new StringBuilder(256);
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.Substring(Prefix.Length), "N", out _) ||
                !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, current, 512, out _) ||
                current.ToString() != name)
                throw new InvalidOperationException("Refusing to start window tests outside the private desktop.");
            return Path.Combine(Path.GetTempPath(), name);
        }

        internal static int Run()
        {
            string name = Prefix + Guid.NewGuid().ToString("N");
            string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), name)).FullName;
            Console.WriteLine("Private desktop test output: " + root);
            var desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new Win32Exception();
            try
            {
                var start = new Startup { size = Marshal.SizeOf(typeof(Startup)), desktop = @"WinSta0\" + name };
                string exe = typeof(Program).Assembly.Location;
                Environment.SetEnvironmentVariable(ChildVariable, name);
                Environment.SetEnvironmentVariable("ASTRAPDF_SETTINGS_DIR", Path.Combine(root, "settings"));
                if (!CreateProcess(exe, "\"" + exe + "\"", IntPtr.Zero, IntPtr.Zero, false, 0x08000000,
                    IntPtr.Zero, root, ref start, out var child)) throw new Win32Exception();
                try
                {
                    uint status = WaitForSingleObject(child.process, 120000);
                    if (status == 258)
                    {
                        TerminateProcess(child.process, 2);
                        WaitForSingleObject(child.process, 5000);
                        Console.Error.WriteLine("The private window test timed out.");
                    }
                    else if (status != 0) throw new Win32Exception();
                    string log = Path.Combine(root, "results.log");
                    string output = File.Exists(log) ? File.ReadAllText(log) : "";
                    Console.Write(output);
                    if (!GetExitCodeProcess(child.process, out int code)) throw new Win32Exception();
                    return code == 0 && output.Contains("Private window tests passed.") ? 0 : 1;
                }
                finally { CloseHandle(child.thread); CloseHandle(child.process); }
            }
            finally { CloseDesktop(desktop); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Startup
        {
            public int size;
            public string reserved, desktop, title;
            public int x, y, width, height, columns, rows, fill, flags;
            public ushort show, count;
            public IntPtr extra, input, output, error;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Child { public IntPtr process, thread; public int pid, tid; }

        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
        [DllImport("user32")] private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32")] private static extern IntPtr GetThreadDesktop(uint id);
        [DllImport("user32", CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr obj, int index, StringBuilder data, int len, out int required);
        [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, int timeout);
        [DllImport("kernel32", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr handle, out int code);
        [DllImport("kernel32")] private static extern bool TerminateProcess(IntPtr handle, int code);
        [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string exe, string command, IntPtr process, IntPtr thread, bool inherit,
            int flags, IntPtr environment, string directory, ref Startup startup, out Child child);
    }
}

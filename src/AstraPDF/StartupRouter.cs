using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace AstraPDF
{
    internal sealed class StartupRouter : IDisposable
    {
        private const int MaxRequestBytes = 16 * 1024 * 1024;
        private readonly object sync = new object();
        private Mutex hostLease;
        private NamedPipeServerStream listener;
        private bool disposed;

        // Only an acknowledgement from the receiving application permits the caller to exit.
        internal bool TryForwardOrListen(string[] args, Action<string[]> accept)
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                using (var process = Process.GetCurrentProcess())
                {
                    var user = identity.User;
                    var assembly = typeof(StartupRouter).Assembly;
                    string settings = Environment.GetEnvironmentVariable("ASTRAPDF_SETTINGS_DIR") ??
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AstraPDF");
                    string scope = string.Join("\n", user.Value, process.SessionId.ToString(),
                        assembly.Location.ToUpperInvariant(), assembly.ManifestModule.ModuleVersionId.ToString(),
                        Path.GetFullPath(settings).TrimEnd('\\', '/').ToUpperInvariant());
                    string name;
                    using (var sha = SHA256.Create())
                        name = "AstraPDF-" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(scope))).Replace("-", "");

                    if (StartListener(name, user, accept)) return false;
                    // Relative names belong to the launching shell's working directory.
                    byte[] payload = Encoding.UTF8.GetBytes(string.Join("\0", args.Select(ResolveArgument)));
                    if (payload.Length > MaxRequestBytes) return false;
                    if (Forward(name, payload)) return true;
                    // During a close, either this process becomes the next host or another
                    // launcher wins the lease and takes delivery of our arguments.
                    if (!StartListener(name, user, accept)) return Forward(name, payload);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is SecurityException || ex is ArgumentException || ex is NotSupportedException) { }
            return false;
        }

        internal static string ResolveArgument(string path)
        {
            try { return Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException ||
                                       ex is IOException || ex is SecurityException)
            {
                // Report the invalid name in the tab host and continue opening the rest of the batch.
                return path;
            }
        }

        private bool StartListener(string name, SecurityIdentifier user, Action<string[]> accept)
        {
            var lease = new Mutex(false, @"Local\" + name, out bool first);
            if (!first) { lease.Dispose(); return false; }
            try
            {
                var security = new PipeSecurity();
                security.SetAccessRuleProtection(true, false);
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                    PipeAccessRights.FullControl, AccessControlType.Deny));
                security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
                listener = NewListener(name, security);
                hostLease = lease;
                _ = ListenAsync(name, security, accept);
                return true;
            }
            catch { lease.Dispose(); throw; }
        }

        private static NamedPipeServerStream NewListener(string name, PipeSecurity security) =>
            new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);

        private async Task ListenAsync(string name, PipeSecurity security, Action<string[]> accept)
        {
            try
            {
                while (true)
                {
                    var connection = listener;
                    await connection.WaitForConnectionAsync().ConfigureAwait(false);
                    lock (sync)
                    {
                        if (disposed) return;
                        listener = NewListener(name, security);
                    }
                    // A busy window, including a password dialog, must not block other connections.
                    _ = Task.Run(() => Receive(connection, accept));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException ||
                                       ex is OperationCanceledException || ex is UnauthorizedAccessException)
            {
                Dispose();
            }
        }

        private static void Receive(NamedPipeServerStream connection, Action<string[]> accept)
        {
            using (connection)
            using (var input = new BinaryReader(connection, Encoding.UTF8, true))
            {
                try
                {
                    int length = input.ReadInt32();
                    if (length < 0 || length > MaxRequestBytes) return;
                    byte[] bytes = input.ReadBytes(length);
                    if (bytes.Length != length) return;
                    string[] paths = length == 0 ? Array.Empty<string>() : Encoding.UTF8.GetString(bytes).Split('\0');
                    accept(paths);
                    connection.WriteByte(1);
                    connection.Flush();
                }
                // A closed dispatcher or broken connection leaves the sender responsible for opening its files.
                catch (Exception) { }
            }
        }

        private static bool Forward(string name, byte[] payload)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
                    TokenImpersonationLevel.Identification))
                {
                    client.Connect(3000);
                    if (GetNamedPipeServerProcessId(client.SafePipeHandle, out uint pid)) AllowSetForegroundWindow(pid);
                    return SendAsync(client, payload).GetAwaiter().GetResult();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is TimeoutException || ex is UnauthorizedAccessException)
            { return false; }
        }

        private static async Task<bool> SendAsync(Stream client, byte[] payload)
        {
            var acknowledgment = new byte[1];
            var delivery = ExchangeAsync();
            // A hung or exiting process must not swallow an Explorer request indefinitely.
            if (await Task.WhenAny(delivery, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(false) != delivery)
                return false;
            return await delivery.ConfigureAwait(false);

            async Task<bool> ExchangeAsync()
            {
                byte[] size = BitConverter.GetBytes(payload.Length);
                await client.WriteAsync(size, 0, size.Length).ConfigureAwait(false);
                await client.WriteAsync(payload, 0, payload.Length).ConfigureAwait(false);
                return await client.ReadAsync(acknowledgment, 0, 1).ConfigureAwait(false) == 1 && acknowledgment[0] == 1;
            }
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool AllowSetForegroundWindow(uint processId);

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                listener?.Dispose();
                hostLease?.Dispose();
            }
        }
    }
}

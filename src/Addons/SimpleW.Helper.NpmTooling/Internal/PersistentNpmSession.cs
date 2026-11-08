using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SimpleW.Observability;

namespace SimpleW.Helper.NpmTooling.Internal {

    /// <summary>
    /// A backend subscription to a persistent frontend; disposal only disconnects this client.
    /// </summary>
    internal sealed class PersistentNpmSession : INpmSession {
        private readonly Wire _wire;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Task _pump;
        private int _disposed;
        private int _ended;
        private int _exitCode = -1;
        private Exception? _failure;

        public bool HasExited => Volatile.Read(ref _ended) != 0;
        public int ExitCode => _exitCode;

        /// <summary>
        /// Constructor
        /// </summary>
        /// <param name="wire"></param>
        /// <param name="greeting"></param>
        /// <param name="logger"></param>
        /// <param name="observe"></param>
        /// <param name="log"></param>
        private PersistentNpmSession(Wire wire, JsonElement greeting, ILogger logger, Action<string> observe, Action<string> log) {
            _wire = wire;
            foreach (JsonElement announcement in greeting.GetProperty("announcements").EnumerateArray())
                observe(announcement.GetString()!);
            int discarded = greeting.GetProperty("discarded").GetInt32();
            if (discarded > 0) log($"Persistent frontend history is bounded; {discarded} older output lines are no longer available.");
            _pump = Task.Run(() => PumpAsync(logger, observe, log));
        }

        internal static async Task<PersistentNpmSession> ConnectOrStartAsync(NodeToolchain toolchain, string source,
            IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, NpmOptions options,
            Action<string> observe, Func<Task> install, Action<string> log, CancellationToken token) {
            PersistentNpmStore store = new(source);
            using FileStream gate = await store.LockAsync(token).ConfigureAwait(false);
            store.EnsureScript();
            string fingerprint = store.Fingerprint(toolchain, arguments, environment, options.NpmIdleTimeout);
            PersistentNpmState? previous = store.Read();
            if (previous != null) {
                PersistentNpmSession? existing = await AttachAsync(previous, fingerprint, options.ClientLogger, observe, log, token).ConfigureAwait(false);
                if (existing != null) {
                    log("Reconnected to the persistent frontend; npm was not restarted.");
                    return existing;
                }
                // Only reached after a refused/missing endpoint and an expired launch lease.
                // The launch lock excludes all other backend starters; never kill a PID from a state file.
                if (!OperatingSystem.IsWindows()) File.Delete(store.Endpoint);
                File.Delete(store.StatePath);
            }
            else {
                using Wire? unregistered = await Wire.TryOpenAsync(store.Endpoint, token).ConfigureAwait(false);
                if (unregistered != null)
                    throw new IOException("A frontend endpoint is already in use but its session metadata is missing. Its process was not replaced.");
                if (!OperatingSystem.IsWindows()) File.Delete(store.Endpoint);
            }
            await install().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // npm install can create/change package-lock.json; fingerprint the resulting configuration.
            fingerprint = store.Fingerprint(toolchain, arguments, environment, options.NpmIdleTimeout);
            PersistentNpmState state = new(PersistentNpmStore.Protocol, Guid.NewGuid().ToString("N"),
                Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant(), fingerprint,
                store.Source, store.Endpoint, toolchain.Node, toolchain.NpmCli, arguments.ToArray(),
                environment.ToDictionary(entry => entry.Key, entry => entry.Value),
                Math.Ceiling(options.NpmIdleTimeout.TotalMilliseconds), DateTimeOffset.UtcNow.AddSeconds(15).ToUnixTimeMilliseconds());
            store.Write(state);
            try {
                if (OperatingSystem.IsWindows()) WindowsDetachedProcess.Start(toolchain.Node, store.ScriptPath, store.StatePath, store.Source);
                else await LaunchUnixAsync(toolchain.Node, store.ScriptPath, store.StatePath, store.Source, token).ConfigureAwait(false);
            }
            catch {
                // Do not delete the lease here: a detached child may already have started.
                // Another backend will reconnect or recover the expired lease safely.
                log("Persistent frontend launch did not complete. Its launch lease will expire if no supervisor was started.");
                throw;
            }
            PersistentNpmSession session = await AttachAsync(state, fingerprint, options.ClientLogger, observe, log, token).ConfigureAwait(false)
                ?? throw new IOException("The persistent npm supervisor did not open its local endpoint within 15 seconds. Check Node and the host's process permissions.");
            log($"Started persistent frontend. It will stop after {options.NpmIdleTimeout} without a connected backend.");
            return session;
        }

        /// <summary>
        /// Attaches to a compatible session; an incompatible session must expire on its own.
        /// </summary>
        private static async Task<PersistentNpmSession?> AttachAsync(PersistentNpmState state, string fingerprint,
            ILogger logger, Action<string> observe, Action<string> log, CancellationToken token) {
            Wire? wire;
            while ((wire = await Wire.TryOpenAsync(state.Endpoint, token).ConfigureAwait(false)) == null) {
                if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= state.LaunchDeadline) return null;
                await Task.Delay(100, token).ConfigureAwait(false);
            }
            bool transferred = false;
            try {
                using CancellationTokenSource handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
                handshake.CancelAfter(TimeSpan.FromSeconds(10));
                await wire.SendAsync(new { type = "attach", protocol = state.Protocol, session = state.Session, token = state.Token, fingerprint }, handshake.Token).ConfigureAwait(false);
                JsonElement response = await wire.ReadAsync(handshake.Token).ConfigureAwait(false);
                string? type = response.GetProperty("type").GetString();
                if (type == "attached") {
                    if (response.GetProperty("protocol").GetInt32() != state.Protocol || response.GetProperty("session").GetString() != state.Session)
                        throw new InvalidDataException("Unexpected npm supervisor identity or protocol.");
                    PersistentNpmSession session = new(wire, response, logger, observe, log);
                    transferred = true;
                    return session;
                }
                if (type != "mismatch") throw new IOException($"The persistent frontend is unavailable ({type}). Restart the backend after it has stopped.");
                if (response.GetProperty("clients").GetInt32() != 0)
                    throw new InvalidOperationException("Another backend is using this frontend with a different configuration. Disconnect its backends, wait for the existing session's NpmIdleTimeout to expire, then retry.");
                throw new InvalidOperationException("Persistent frontend configuration changed. Wait for the existing session's NpmIdleTimeout to expire, then restart the backend. This connection does not reset its idle countdown.");
            }
            finally { if (!transferred) wire.Dispose(); }
        }

        private static async Task LaunchUnixAsync(string node, string script, string state, string directory, CancellationToken token) {
            ProcessStartInfo info = new(node) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string argument in new[] { script, "launch", state }) info.ArgumentList.Add(argument);
            using Process launcher = Process.Start(info) ?? throw new IOException("Cannot start the persistent npm launcher.");
            launcher.StandardInput.Close();
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            Task<string> output = launcher.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> error = launcher.StandardError.ReadToEndAsync(timeout.Token);
            try {
                await launcher.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                await output.ConfigureAwait(false);
                string details = await error.ConfigureAwait(false);
                if (launcher.ExitCode != 0) throw new IOException($"Persistent npm launcher failed: {details}");
            }
            finally {
                // The detached supervisor must survive cancellation of this short-lived launcher.
                if (!launcher.HasExited) launcher.Kill(entireProcessTree: false);
            }
        }

        private async Task PumpAsync(ILogger logger, Action<string> observe, Action<string> log) {
            long lastSequence = 0;
            try {
                while (true) {
                    JsonElement message = await _wire.ReadAsync(_cancellation.Token).ConfigureAwait(false);
                    string? type = message.GetProperty("type").GetString();
                    if (type is "stdout" or "stderr") {
                        long sequence = message.GetProperty("sequence").GetInt64();
                        if (sequence <= lastSequence) continue;
                        if (lastSequence != 0 && sequence > lastSequence + 1) log("Some frontend output was lost before delivery.");
                        lastSequence = sequence;
                        string text = message.GetProperty("text").GetString()!;
                        try { observe(text); } catch { }
                        if (message.TryGetProperty("history", out JsonElement history) && history.GetBoolean()) text = $"[history #{sequence}] {text}";
                        try { if (type == "stderr") logger.Warn(text); else logger.Info(text); } catch { }
                    }
                    else if (type == "stopped") {
                        _exitCode = message.GetProperty("exitCode").GetInt32();
                        return;
                    }
                    else if (type is not ("historyEnd" or "stopping")) throw new InvalidDataException("Unexpected npm supervisor event.");
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or JsonException or InvalidOperationException) {
                if (Volatile.Read(ref _disposed) == 0) _failure = new IOException("Connection to the persistent npm supervisor was lost. Restart the backend to reconnect.", ex);
            }
            finally {
                _wire.Dispose();
                Volatile.Write(ref _ended, 1);
            }
        }

        public async Task WaitAsync(CancellationToken token) {
            await _pump.WaitAsync(token).ConfigureAwait(false);
            if (_failure != null) throw _failure;
        }

        public async ValueTask DisposeAsync() {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _cancellation.Cancel();
            _wire.Dispose();
            try { await _pump.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (TimeoutException) { /* A blocking consumer logger must not hold up backend shutdown. */ }
            finally { _cancellation.Dispose(); }
        }

        /// <summary>
        /// One authenticated local transport; a missing endpoint is distinct from a broken handshake.
        /// </summary>
        private sealed class Wire : IDisposable {
            private readonly Stream _stream;
            private readonly StreamReader _reader;
            private readonly StreamWriter _writer;
            private int _disposed;

            private Wire(Stream stream) {
                _stream = stream;
                _reader = new(stream, new UTF8Encoding(false, true), false, 4096, leaveOpen: true);
                _writer = new(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\n" };
            }

            internal static async Task<Wire?> TryOpenAsync(string endpoint, CancellationToken token) {
                if (OperatingSystem.IsWindows()) {
                    NamedPipeClientStream pipe = new(".", endpoint[@"\\.\pipe\".Length..], PipeDirection.InOut, PipeOptions.Asynchronous);
                    try {
                        await pipe.ConnectAsync(500, token).ConfigureAwait(false);
                        return new Wire(pipe);
                    }
                    catch (TimeoutException) {
                        pipe.Dispose();
                        // A busy pipe is not a stale session. Never start a duplicate because its reader is slow.
                        if (!WaitNamedPipe(endpoint, 1) && Marshal.GetLastWin32Error() == 2) return null;
                        throw new IOException("The persistent npm pipe exists but is unavailable. Disconnect its backends and wait for the existing session's NpmIdleTimeout to expire before retrying.");
                    }
                    catch { pipe.Dispose(); throw; }
                }
                Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try {
                    using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), timeout.Token).ConfigureAwait(false);
                    return new Wire(new NetworkStream(socket, ownsSocket: true));
                }
                catch (SocketException ex) when (ex.NativeErrorCode == 2 || ex.SocketErrorCode == SocketError.ConnectionRefused) {
                    socket.Dispose();
                    return null;
                }
                catch { socket.Dispose(); throw; }
            }

            internal async Task SendAsync<T>(T message, CancellationToken token) {
                await _writer.WriteLineAsync(JsonSerializer.Serialize(message, PersistentNpmStore.Json).AsMemory(), token).ConfigureAwait(false);
                await _writer.FlushAsync(token).ConfigureAwait(false);
            }

            internal async Task<JsonElement> ReadAsync(CancellationToken token) {
                string line = await _reader.ReadLineAsync(token).ConfigureAwait(false)
                    ?? throw new EndOfStreamException("The npm supervisor closed the connection.");
                if (line.Length > 256 * 1024) throw new InvalidDataException("Oversized npm supervisor frame.");
                return JsonSerializer.Deserialize<JsonElement>(line);
            }

            public void Dispose() {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                // Closing the stream interrupts pending reads. Do not dispose StreamReader while a read is active.
                _stream.Dispose();
            }

            [DllImport("kernel32.dll", EntryPoint = "WaitNamedPipeW", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool WaitNamedPipe(string name, uint timeout);
        }

    }

}

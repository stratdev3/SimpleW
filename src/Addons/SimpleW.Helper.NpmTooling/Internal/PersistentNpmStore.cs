using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SimpleW.Helper.NpmTooling.Internal {

    /// <summary>
    /// Private, per-user rendezvous files shared with the internal Node supervisor.
    /// </summary>
    internal sealed class PersistentNpmStore {
        internal const int Protocol = 1;
        internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private static readonly string ScriptSource = ReadScript();
        internal static readonly string ScriptHash = Hash(ScriptSource);

        internal string Source { get; }
        internal string DirectoryPath { get; }
        internal string StatePath => Path.Combine(DirectoryPath, "session.json");
        internal string Endpoint { get; }
        internal string ScriptPath { get; }

        /// <summary>Resolves the project's session paths and creates the per-user runtime directories.</summary>
        /// <param name="source">Frontend source directory used to derive a stable session identity.</param>
        internal PersistentNpmStore(string source) {
            Source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
            // Keep this normalization and root selection identical to persistent-supervisor.cjs.
            string identity = Hash(OperatingSystem.IsWindows() ? Source.ToUpperInvariant() : Source);
            string root = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleW", "NpmTooling")
                : Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg && Path.IsPathFullyQualified(xdg)
                    ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"), "SimpleW", "NpmTooling");
            root = Path.GetFullPath(root);
            EnsurePrivateDirectory(root);
            DirectoryPath = Path.Combine(root, identity);
            EnsurePrivateDirectory(DirectoryPath);
            string userKey = Hash(OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root)[..16];
            if (OperatingSystem.IsWindows()) {
                Endpoint = $@"\\.\pipe\simplew-npm-{userKey}-{identity}";
            }
            else {
                // A short pathname avoids sockaddr_un's small path limit even for long home directories.
                string socketDirectory = $"/tmp/simplew-npm-{userKey}";
                EnsurePrivateDirectory(socketDirectory);
                Endpoint = Path.Combine(socketDirectory, identity[..32] + ".sock");
            }
            string assets = Path.Combine(root, "scripts");
            EnsurePrivateDirectory(assets);
            ScriptPath = Path.Combine(assets, $"persistent-supervisor-{ScriptHash}.cjs");
        }

        /// <summary>
        /// Serializes backend launch/replacement, including dependency installation.
        /// </summary>
        /// <param name="token">Cancellation token used while retrying acquisition of the exclusive lock.</param>
        /// <returns>The open lock file; dispose it to allow another backend to launch or replace the session.</returns>
        internal async Task<FileStream> LockAsync(CancellationToken token) {
            string path = Path.Combine(DirectoryPath, "launch.lock");
            while (true) {
                token.ThrowIfCancellationRequested();
                RejectLink(path);
                try {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) {
                    await Task.Delay(100, token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Reads session metadata and validates its project, endpoint and protocol before reuse.</summary>
        /// <returns>The stored state, or null if the session file does not exist.</returns>
        internal PersistentNpmState? Read() {
            RejectLink(StatePath);
            if (!File.Exists(StatePath)) {
                return null;
            }
            var state = JsonSerializer.Deserialize<PersistentNpmState>(File.ReadAllText(StatePath), Json)
                        ?? throw new InvalidDataException("Invalid persistent npm session metadata.");
            if (!string.Equals(state.Source, Source, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                || state.Endpoint != Endpoint || state.Protocol != Protocol
            ) {
                throw new InvalidDataException("Persistent npm session metadata does not match this project/protocol. Disconnect the old session's backends and let its NpmIdleTimeout expire before retrying.");
            }
            return state;
        }

        /// <summary>Serializes session metadata and replaces the state file through a temporary file.</summary>
        /// <param name="state">Launch configuration and authentication information to persist.</param>
        internal void Write(PersistentNpmState state) => WritePrivate(StatePath, JsonSerializer.Serialize(state, Json));

        /// <summary>Extracts the embedded supervisor once or verifies that the existing cached script is unchanged.</summary>
        internal void EnsureScript() {
            RejectLink(ScriptPath);
            if (File.Exists(ScriptPath)) {
                if (Hash(File.ReadAllText(ScriptPath)) != ScriptHash) {
                    throw new InvalidDataException("The cached npm supervisor script was modified. Remove that cached script before retrying.");
                }
                return;
            }
            // Multiple projects may extract the same immutable script concurrently.
            string temporary = ScriptPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                WritePrivate(temporary, ScriptSource);
                try {
                    File.Move(temporary, ScriptPath, overwrite: false);
                }
                catch (IOException) when (File.Exists(ScriptPath)) {
                    if (Hash(File.ReadAllText(ScriptPath)) != ScriptHash) {
                        throw;
                    }
                }
            }
            finally { File.Delete(temporary); }
        }

        /// <summary>Hashes the launch settings, package manifests and supervisor source to detect incompatible sessions.</summary>
        /// <param name="toolchain">Resolved Node executable and npm CLI paths.</param>
        /// <param name="arguments">Ordered npm CLI arguments.</param>
        /// <param name="environment">Frontend environment overrides, sorted by key before hashing.</param>
        /// <param name="idleTimeout">Configured lifetime without an attached backend.</param>
        /// <returns>A lowercase SHA-256 fingerprint of the session configuration.</returns>
        internal string Fingerprint(
            NodeToolchain toolchain,
            IReadOnlyList<string> arguments,
            IReadOnlyDictionary<string,
            string> environment,
            TimeSpan idleTimeout
        ) {
            // Include both file contents and absence in the configuration identity.
            string FileHash(string name) {
                string path = Path.Combine(Source, name);
                return File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "missing";
            }
            return Hash(JsonSerializer.Serialize(new {
                source = OperatingSystem.IsWindows() ? Source.ToUpperInvariant() : Source,
                toolchain.Node, toolchain.NpmCli, arguments,
                environment = environment.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToArray(),
                idleMilliseconds = Math.Ceiling(idleTimeout.TotalMilliseconds),
                package = FileHash("package.json"), packageLock = FileHash("package-lock.json"),
                shrinkwrap = FileHash("npm-shrinkwrap.json"), supervisor = ScriptHash
            }, Json));
        }

        /// <summary>Rejects a linked directory and creates it, enforcing owner-only permissions on Unix.</summary>
        /// <param name="path">Runtime directory to create or validate.</param>
        private static void EnsurePrivateDirectory(string path) {
            RejectLink(path);
            if (OperatingSystem.IsWindows()) {
                Directory.CreateDirectory(path);
            }
            else {
                Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        /// <summary>Rejects an existing file or directory marked as a reparse point.</summary>
        /// <param name="path">Runtime path to inspect.</param>
        /// <exception cref="IOException">The existing path is a symbolic link or another reparse point.</exception>
        private static void RejectLink(string path) {
            if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) {
                throw new IOException($"Persistent npm runtime path must not be a symbolic link: {path}");
            }
        }

        /// <summary>Writes UTF-8 text through a temporary file with owner-only Unix permissions, then replaces the destination.</summary>
        /// <param name="path">Destination file, which must not be an existing link.</param>
        /// <param name="value">Text to persist without a UTF-8 byte order mark.</param>
        private static void WritePrivate(string path, string value) {
            RejectLink(path);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (FileStream file = new(temporary, options))
                using (StreamWriter writer = new(file, new UTF8Encoding(false))) writer.Write(value);
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }

        /// <summary>Reads the persistent supervisor JavaScript embedded in the helper assembly.</summary>
        /// <returns>The complete script source used for extraction and integrity checks.</returns>
        private static string ReadScript() {
            using Stream stream = typeof(PersistentNpmStore).Assembly.GetManifestResourceStream("SimpleW.Helper.NpmTooling.persistent-supervisor.cjs")
                  ?? throw new InvalidOperationException("Missing persistent npm supervisor.");
            using StreamReader reader = new(stream);
            return reader.ReadToEnd();
        }

        /// <summary>Computes a stable SHA-256 digest from UTF-8 text.</summary>
        /// <param name="value">Text used for a path identity, integrity check or configuration fingerprint.</param>
        /// <returns>The digest as lowercase hexadecimal characters.</returns>
        private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    /// <summary>
    /// Launch configuration and authentication information; never written to application logs.
    /// </summary>
    /// <param name="Protocol">Local supervision protocol version.</param>
    /// <param name="Session">Unique identity for this supervisor instance.</param>
    /// <param name="Token">Secret token required to authenticate local clients.</param>
    /// <param name="Fingerprint">Hash used to check reconnection compatibility.</param>
    /// <param name="Source">Absolute frontend working directory.</param>
    /// <param name="Endpoint">Windows named pipe or Unix socket path.</param>
    /// <param name="Node">Node executable path.</param>
    /// <param name="NpmCli">npm CLI JavaScript path.</param>
    /// <param name="Arguments">Ordered arguments passed to the npm CLI.</param>
    /// <param name="Environment">Environment overrides passed to the frontend.</param>
    /// <param name="IdleMilliseconds">Time to keep the frontend alive without an attached backend.</param>
    /// <param name="LaunchDeadline">Unix timestamp in milliseconds bounding startup, or zero once listening.</param>
    internal sealed record PersistentNpmState(
        int Protocol, string Session, string Token, string Fingerprint,
        string Source, string Endpoint, string Node, string NpmCli, string[] Arguments,
        Dictionary<string, string> Environment, double IdleMilliseconds, long LaunchDeadline
    );

}

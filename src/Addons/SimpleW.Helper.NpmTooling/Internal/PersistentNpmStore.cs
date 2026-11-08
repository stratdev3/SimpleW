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
        /// <param name="token"></param>
        /// <returns></returns>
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

        internal void Write(PersistentNpmState state) => WritePrivate(StatePath, JsonSerializer.Serialize(state, Json));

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

        internal string Fingerprint(
            NodeToolchain toolchain,
            IReadOnlyList<string> arguments,
            IReadOnlyDictionary<string,
            string> environment,
            TimeSpan idleTimeout
        ) {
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

        private static void RejectLink(string path) {
            if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) {
                throw new IOException($"Persistent npm runtime path must not be a symbolic link: {path}");
            }
        }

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

        private static string ReadScript() {
            using Stream stream = typeof(PersistentNpmStore).Assembly.GetManifestResourceStream("SimpleW.Helper.NpmTooling.persistent-supervisor.cjs")
                  ?? throw new InvalidOperationException("Missing persistent npm supervisor.");
            using StreamReader reader = new(stream);
            return reader.ReadToEnd();
        }

        private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    /// <summary>
    /// Launch configuration and authentication information; never written to application logs.
    /// </summary>
    /// <param name="Protocol"></param>
    /// <param name="Session"></param>
    /// <param name="Token"></param>
    /// <param name="Fingerprint"></param>
    /// <param name="Source"></param>
    /// <param name="Endpoint"></param>
    /// <param name="Node"></param>
    /// <param name="NpmCli"></param>
    /// <param name="Arguments"></param>
    /// <param name="Environment"></param>
    /// <param name="IdleMilliseconds"></param>
    /// <param name="LaunchDeadline"></param>
    internal sealed record PersistentNpmState(
        int Protocol, string Session, string Token, string Fingerprint,
        string Source, string Endpoint, string Node, string NpmCli, string[] Arguments,
        Dictionary<string, string> Environment, double IdleMilliseconds, long LaunchDeadline
    );

}

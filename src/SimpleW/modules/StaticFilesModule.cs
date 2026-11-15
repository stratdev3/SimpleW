using System.Collections.Concurrent;
using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using SimpleW.Observability;


namespace SimpleW.Modules {

    /// <summary>
    /// StaticFilesModuleExtension
    /// </summary>
    public static class StaticFilesModuleExtension {

        /// <summary>
        /// Use Static Files Module
        /// </summary>
        /// <param name="server"></param>
        /// <param name="configure"></param>
        /// <returns></returns>
        /// <exception cref="ArgumentException"></exception>
        /// <example>
        /// server.UseStaticFilesModule(options => {
        ///     options.Path = @"C:\www\spa\refresh\";
        ///     options.Prefix = "/";
        /// });
        /// </example>
        public static SimpleWServer UseStaticFilesModule(this SimpleWServer server, Action<StaticFilesOptions>? configure = null) {
            ArgumentNullException.ThrowIfNull(server);

            StaticFilesOptions options = new();
            configure?.Invoke(options);

            server.UseModule(new StaticFilesModule(options));
            return server;
        }

        /// <summary>
        /// StaticFilesOptions
        /// </summary>
        public sealed class StaticFilesOptions {

            /// <summary>
            /// Path of the file or directory to serve.
            /// </summary>
            public string Path { get; set; } = string.Empty;

            /// <summary>
            /// Indicates whether Path refers to a single file rather than a directory.
            /// </summary>
            internal bool IsOnlySingleFile { get; private set; }

            /// <summary>
            /// Url Prefix to call this module
            /// </summary>
            public string Prefix { get; set; } = "/";

            /// <summary>
            /// Host to call this module
            /// </summary>
            public string? Host { get; set; } = null;

            /// <summary>
            /// Server-side memory cache options, independent of HTTP caching.
            /// </summary>
            public StaticFilesMemoryCacheOptions MemoryCache { get; set; } = new();

            /// <summary>
            /// Source files strictly larger than this size are streamed and cannot enter the memory cache.
            /// Their compressed disk variants are also streamed, regardless of compressed size.
            /// Default: 4 MiB. Null disables the size threshold; zero streams all nonempty files. Negative values are rejected.
            /// </summary>
            public long? StreamFilesAboveBytes { get; set; } = 4 * 1024 * 1024;

            /// <summary>
            /// HTTP cache policy, independent of server-side storage. Resolved at module installation.
            /// </summary>
            public StaticFilesHttpCacheOptions HttpCache { get; set; } = new();

            /// <summary>
            /// If true, compressed gzip/Brotli variants (and Zstandard on NET11 or above) are generated next to the source file.
            /// They are streamed when the source exceeds StreamFilesAboveBytes, otherwise buffered for the response.
            /// ".br", ".gz" or ".zst" is appended to the original file name.
            /// </summary>
            public bool CompressedDiskCache { get; set; } = false;

            /// <summary>
            /// Optional authorization callback. Return Allowed to continue, Challenge to request authentication, or Forbidden to deny.
            /// </summary>
            public Func<HttpSession, AuthorizeResult>? Authorize { get; set; }

            /// <summary>
            /// If true, serves a minimal directory listing when no default document exists.
            /// </summary>
            public bool AutoIndex { get; set; } = false;

            /// <summary>
            /// Default document for directory requests
            /// </summary>
            public string DefaultDocument { get; set; } = "index.html";

            /// <summary>
            /// Add a wildcard to Prefix
            /// </summary>
            public string PrefixWildCard => Prefix == "/" ? Prefix + "*" : Prefix + "/*";

            /// <summary>
            /// Check Properties and return
            /// TODO : need to check for symlink/junction
            /// </summary>
            /// <returns></returns>
            /// <exception cref="ArgumentException"></exception>
            public StaticFilesOptions ValidateAndNormalize() {

                if (string.IsNullOrWhiteSpace(Path)) {
                    throw new ArgumentException($"{nameof(StaticFilesOptions)}.{nameof(Path)} must not be null or empty.", nameof(Path));
                }
                if (string.IsNullOrWhiteSpace(Prefix)) {
                    throw new ArgumentException($"{nameof(StaticFilesOptions)}.{nameof(Prefix)} must not be null or empty.", nameof(Prefix));
                }
                if (string.IsNullOrWhiteSpace(DefaultDocument)) {
                    throw new ArgumentException($"{nameof(StaticFilesOptions)}.{nameof(DefaultDocument)} must not be null or empty.", nameof(DefaultDocument));
                }

                ArgumentNullException.ThrowIfNull(HttpCache);
                HttpCache.Validate();
                ArgumentNullException.ThrowIfNull(MemoryCache);
                MemoryCache.ValidateAndNormalize();
                if (StreamFilesAboveBytes.HasValue && StreamFilesAboveBytes.Value < 0) {
                    throw new ArgumentOutOfRangeException(nameof(StreamFilesAboveBytes), StreamFilesAboveBytes, "The streaming threshold must be nonnegative or null.");
                }

                IsOnlySingleFile = File.Exists(Path);
                Path = IsOnlySingleFile ? System.IO.Path.GetFullPath(Path) : StaticFilesModule.NormalizePath(Path);
                Prefix = SimpleWExtension.NormalizePrefix(Prefix);

                return this;
            }

        }

        /// <summary>
        /// Static Files Module
        /// </summary>
        private class StaticFilesModule : IHttpModule, IDisposable {

            /// <summary>
            /// Logger
            /// </summary>
            private static readonly ILogger _log = new Logger<StaticFilesModule>();

            /// <summary>
            /// Options
            /// </summary>
            private readonly StaticFilesOptions _options;

            /// <summary>
            /// Default Cache Policy
            /// </summary>
            private StaticFilesHttpCachePolicy _httpCache;

            /// <summary>
            /// AutoIndex Cache Policy
            /// </summary>
            private StaticFilesHttpCachePolicy _autoIndexHttpCache;

            /// <summary>
            /// Watcher when cache is enabled
            /// </summary>
            private FileSystemWatcher? _watcher;

            /// <summary>
            /// PathComparer
            /// </summary>
            private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

            /// <summary>
            /// Cache of file when cache is enabled
            /// </summary>
            private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(PathComparer);

            /// <summary>
            /// Current total bytes held by the file cache, including compressed variants.
            /// </summary>
            private long _cacheBytes;

            /// <summary>
            /// Lock used to update _cacheBytes
            /// </summary>
            private readonly object _cacheEvictionLock = new();

            /// <summary>
            /// Cache HTML of auto-index (dir full path)
            /// </summary>
            private readonly ConcurrentDictionary<string, DirIndexCacheEntry> _dirIndexCache = new(PathComparer);

            /// <summary>
            /// In-flight compressed disk variant creation tasks.
            /// </summary>
            private readonly ConcurrentDictionary<string, Lazy<Task<CompressedDiskEntry?>>> _compressedDiskTasks = new(PathComparer);

            /// <summary>
            /// Source versions that did not benefit from disk compression.
            /// </summary>
            private readonly ConcurrentDictionary<string, CompressedDiskRejectedEntry> _compressedDiskRejected = new(PathComparer);

            /// <summary>
            /// Add static content
            /// MemoryCache.Enabled controls server-side caching independently of the HTTP policy.
            /// WatchForChanges and Timeout independently control invalidation.
            /// </summary>
            /// <param name="options"></param>
            public StaticFilesModule(StaticFilesOptions options) {
                _options = options.ValidateAndNormalize() ?? throw new ArgumentNullException(nameof(options));
            }

            /// <summary>
            /// Install Module in server (called by SimpleW)
            /// </summary>
            /// <param name="server"></param>
            public void Install(SimpleWServer server) {
                ArgumentNullException.ThrowIfNull(_options.HttpCache);
                bool hasAuthorization = _options.Authorize != null;
                _httpCache = _options.HttpCache.Resolve(hasAuthorization);
                _autoIndexHttpCache = new StaticFilesHttpCachePolicy(hasAuthorization ? "no-store" : "no-cache", AllowValidators: !hasAuthorization);

                if (!_options.IsOnlySingleFile && !Directory.Exists(_options.Path)) {
                    throw new DirectoryNotFoundException($"StaticFilesModule.Path '{_options.Path}' does not exist.");
                }

                // Use an exact route for a single file, or a wildcard route for a directory.
                string route = _options.IsOnlySingleFile ? JoinUrl(_options.Prefix, Path.GetFileName(_options.Path)) : _options.PrefixWildCard;
                if (_options.IsOnlySingleFile && (route.Contains('*') || route.Contains(':'))) {
                    throw new ArgumentException("Single-file routes must not contain wildcards or route parameters.", nameof(_options.Prefix));
                }

                // A timeout never implicitly enables content caching or filesystem watching.
                if (_options.MemoryCache.Enabled && _options.MemoryCache.WatchForChanges) {
                    StartWatcher();
                }

                // map GET + HEAD
                server.MapExecutor("GET", _options.Host, route, (session, _) => HandlerAsync(session));
                server.MapExecutor("HEAD", _options.Host, route, (session, _) => HandlerAsync(session));

                // Also serve the single file at Prefix when its name matches DefaultDocument.
                if (_options.IsOnlySingleFile && PathComparer.Equals(Path.GetFileName(_options.Path), _options.DefaultDocument)) {
                    server.MapExecutor("GET", _options.Host, _options.Prefix, (session, _) => HandlerAsync(session));
                    server.MapExecutor("HEAD", _options.Host, _options.Prefix, (session, _) => HandlerAsync(session));
                }

                _log.Info($"installed with prefix {_options.Prefix} and host {_options.Host}");
            }

            /// <summary>
            /// Handler for Map GET/HEAD
            /// </summary>
            /// <param name="session"></param>
            /// <returns></returns>
            private async ValueTask HandlerAsync(HttpSession session) {
                AuthorizeResult access = _options.Authorize?.Invoke(session) ?? AuthorizeResult.Allowed;
                if (access != AuthorizeResult.Allowed) {
                    HttpChallengeHandler? challenge = session.Server.Challenge;
                    if (access == AuthorizeResult.Challenge && challenge != null) {
                        await challenge(session).ConfigureAwait(false);
                    }
                    else {
                        await session.Response.Status(403).Text("Forbidden").SendAsync().ConfigureAwait(false);
                    }
                    return;
                }

                HttpRequest request = session.Request;

                // single file serving
                if (_options.IsOnlySingleFile) {
                    await ServeFileAsync(session, request, _options.Path).ConfigureAwait(false);
                    return;
                }

                // resolve FS target (no disk hit here)
                if (!TryResolvePath(session, out string fullPath, out bool endsWithSlash)) {
                    await SendNotFoundAsync(session).ConfigureAwait(false);
                    return;
                }

                // HOT PATH : cache hit
                if (_options.MemoryCache.Enabled) {
                    if (endsWithSlash) {
                        string dirKey = NormalizeDirKey(fullPath);
                        string defaultFile = Path.Combine(dirKey, _options.DefaultDocument);
                        if (_cache.TryGetValue(defaultFile, out CacheEntry? entry) && entry != null && !entry.IsExpired) {
                            await SendCacheEntryAsync(session, request, defaultFile, entry).ConfigureAwait(false);
                            return;
                        }
                        if (_options.AutoIndex && _dirIndexCache.TryGetValue(dirKey, out DirIndexCacheEntry cached) && !cached.IsExpired) {
                            await SendAutoIndexCacheEntryAsync(session, request, cached).ConfigureAwait(false);
                            return;
                        }
                    }
                    else {
                        if (_cache.TryGetValue(fullPath, out CacheEntry? entry) && entry != null && !entry.IsExpired) {
                            await SendCacheEntryAsync(session, request, fullPath, entry).ConfigureAwait(false);
                            return;
                        }
                    }
                }

                // directory request
                if (endsWithSlash) {
                    string dirKey = NormalizeDirKey(fullPath);

                    if (!TryGetKindCached(dirKey, out PathKind dirKind)) {
                        dirKind = ProbeKind(dirKey);
                        SetKindCached(dirKey, dirKind);
                    }
                    // 404 if it's not a directory
                    if (dirKind != PathKind.Directory) {
                        await SendNotFoundAsync(session).ConfigureAwait(false);
                        return;
                    }

                    // try with DefaultDocument
                    string defaultFile = Path.Combine(dirKey, _options.DefaultDocument);
                    if (!TryGetKindCached(defaultFile, out PathKind dfKind)) {
                        dfKind = ProbeKind(defaultFile);
                        SetKindCached(defaultFile, dfKind);
                    }
                    if (dfKind == PathKind.File) {
                        await ServeFileAsync(session, request, defaultFile).ConfigureAwait(false);
                        return;
                    }

                    // autoindex
                    if (_options.AutoIndex) {
                        await SendAutoIndexAsync(session, request, dirKey).ConfigureAwait(false);
                        return;
                    }

                    await SendNotFoundAsync(session).ConfigureAwait(false);
                    return;
                }

                // file request
                if (!TryGetKindCached(fullPath, out PathKind kind)) {
                    kind = ProbeKind(fullPath);
                    SetKindCached(fullPath, kind);
                }
                if (kind == PathKind.File) {
                    await ServeFileAsync(session, request, fullPath).ConfigureAwait(false);
                    return;
                }

                // url without ending "/" but it's a directory
                if (kind == PathKind.Directory) {
                    string dirKey = NormalizeDirKey(fullPath);

                    string defaultFile = Path.Combine(dirKey, _options.DefaultDocument);
                    if (!TryGetKindCached(defaultFile, out PathKind dfKind)) {
                        dfKind = ProbeKind(defaultFile);
                        SetKindCached(defaultFile, dfKind);
                    }
                    if (dfKind == PathKind.File) {
                        await ServeFileAsync(session, request, defaultFile).ConfigureAwait(false);
                        return;
                    }
                    if (_options.AutoIndex) {
                        await SendAutoIndexAsync(session, request, dirKey).ConfigureAwait(false);
                        return;
                    }

                    await SendNotFoundAsync(session).ConfigureAwait(false);
                    return;
                }

                // missing
                await SendNotFoundAsync(session).ConfigureAwait(false);
            }

            /// <summary>
            /// Dispose
            /// </summary>
            public void Dispose() {
                try { _watcher?.Dispose(); }
                catch { }
                _watcher = null;
                _cache.Clear();
                _dirIndexCache.Clear();
                _kindCache.Clear();
                _compressedDiskTasks.Clear();
                _compressedDiskRejected.Clear();
                lock (_cacheEvictionLock) { _cacheBytes = 0; }
            }

            /// <summary>
            /// TryResolvePath
            /// </summary>
            /// <param name="session"></param>
            /// <param name="fullPath"></param>
            /// <param name="endsWithSlash"></param>
            /// <returns></returns>
            private bool TryResolvePath(HttpSession session, out string fullPath, out bool endsWithSlash) {
                fullPath = string.Empty;
                endsWithSlash = false;

                string pathOnly = session.Request.Path;
                endsWithSlash = pathOnly.EndsWith("/", StringComparison.Ordinal);

                // remove prefix
                string relativePath = pathOnly.Length == _options.Prefix.Length ? "" : pathOnly[_options.Prefix.Length..];

                // URL decode (safe)
                try {
                    relativePath = Uri.UnescapeDataString(relativePath);
                }
                catch (UriFormatException) {
                    return false;
                }

                // normalize slashes
                relativePath = relativePath.Replace('\\', '/');
                if (relativePath.StartsWith('/')) {
                    relativePath = relativePath[1..];
                }

                // map to filesystem
                string combined = Path.Combine(_options.Path, relativePath.Replace('/', Path.DirectorySeparatorChar));
                string combinedFull = Path.GetFullPath(combined);

                // anti traversal
                StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!combinedFull.StartsWith(_options.Path, comparison)) {
                    return false;
                }

                fullPath = combinedFull;
                return true;
            }

            #region response

            /// <summary>
            /// ServeFileAsync
            /// </summary>
            /// <param name="session"></param>
            /// <param name="request"></param>
            /// <param name="filePath"></param>
            /// <returns></returns>
            private async ValueTask ServeFileAsync(HttpSession session, HttpRequest request, string filePath) {

                // Cache ON (serve from cache first, fallback disk on miss)
                if (_options.MemoryCache.Enabled) {

                    // 1) cache hit
                    if (_cache.TryGetValue(filePath, out CacheEntry? entry) && entry != null && !entry.IsExpired) {
                        await SendCacheEntryAsync(session, request, filePath, entry).ConfigureAwait(false);
                        return;
                    }

                    // 2) cache miss => fallback disk (verify exists + load)
                    FileInfo fi = new(filePath);
                    if (!fi.Exists) {
                        await SendNotFoundAsync(session).ConfigureAwait(false);
                        return;
                    }

                    DateTimeOffset lastModified = fi.LastWriteTimeUtc;
                    string contentType = HttpResponse.DefaultContentType(fi.Extension);
                    string etag2 = ComputeWeakETag(fi.Length, lastModified);

                    // 304?
                    if (ShouldReturnNotModified(request, etag2, lastModified)) {
                        await SendNotModifiedAsync(session, lastModified, etag2).ConfigureAwait(false);
                        return;
                    }

                    if (ShouldStreamFile(fi.Length)) {
                        if (await TrySendCompressedDiskFileAsync(session, request, fi, contentType, etag2, lastModified).ConfigureAwait(false)) {
                            return;
                        }

                        await SendFileAsync(session, fi, contentType, lastModified, etag2).ConfigureAwait(false);
                        return;
                    }

                    // read file into memory
                    byte[] data;
                    int len;
                    try {
                        data = await File.ReadAllBytesAsync(filePath).ConfigureAwait(false);
                        len = data.Length;
                    }
                    catch {
                        // if file disappears / access denied / etc.
                        await SendNotFoundAsync(session).ConfigureAwait(false);
                        return;
                    }

                    // 3) fill cache and send
                    if (TryCacheFile(filePath, data, len, contentType, etag2, lastModified, out CacheEntry cachedEntry)) {
                        await SendCacheEntryAsync(session, request, filePath, cachedEntry).ConfigureAwait(false);
                    }
                    else {
                        await SendBytesAsync(
                            session,
                            contentType: contentType,
                            body: data.AsMemory(0, len),
                            lastModifiedUtc: lastModified,
                            etag: etag2
                        ).ConfigureAwait(false);
                    }

                    return;
                }

                // Cache OFF (stream from disk)
                FileInfo fi2 = new(filePath);
                if (!fi2.Exists) {
                    await SendNotFoundAsync(session).ConfigureAwait(false);
                    return;
                }

                DateTimeOffset lastModified2 = fi2.LastWriteTimeUtc;
                string ct2 = HttpResponse.DefaultContentType(fi2.Extension);
                string etag3 = ComputeWeakETag(fi2.Length, lastModified2);

                // 304?
                if (ShouldReturnNotModified(request, etag3, lastModified2)) {
                    await SendNotModifiedAsync(session, lastModified2, etag3).ConfigureAwait(false);
                    return;
                }

                if (await TrySendCompressedDiskFileAsync(session, request, fi2, ct2, etag3, lastModified2).ConfigureAwait(false)) {
                    return;
                }

                // 200
                await SendFileAsync(session, fi2, ct2, lastModified2, etag3).ConfigureAwait(false);
            }

            /// <summary>
            /// Apply the installed HTTP policy consistently, regardless of the content's storage.
            /// </summary>
            private void ApplyCacheHeaders(HttpSession session, DateTimeOffset lastModifiedUtc, string? etag, bool autoIndex = false) {
                StaticFilesHttpCachePolicy policy = autoIndex ? _autoIndexHttpCache : _httpCache;
                session.Response.AddHeader("Cache-Control", policy.CacheControl);
                if (!policy.AllowValidators) {
                    return;
                }

                session.Response.AddHeader("Last-Modified", lastModifiedUtc.UtcDateTime.ToString("r", CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(etag)) {
                    session.Response.AddHeader("ETag", etag);
                }
            }

            /// <summary>
            /// A source above the threshold must be streamed, including its compressed disk variants.
            /// The same decision excludes its contents from the memory cache.
            /// </summary>
            private bool ShouldStreamFile(long sourceLength) => _options.StreamFilesAboveBytes.HasValue && sourceLength > _options.StreamFilesAboveBytes.Value;

            /// <summary>
            /// Expiration is absolute from insertion; null entries do not expire.
            /// </summary>
            private DateTimeOffset? GetMemoryCacheExpiration() => _options.MemoryCache.Timeout.HasValue ? DateTimeOffset.UtcNow + _options.MemoryCache.Timeout.Value : null;

            /// <summary>
            /// Send Bytes a 200
            /// </summary>
            /// <param name="session"></param>
            /// <param name="contentType"></param>
            /// <param name="body"></param>
            /// <param name="lastModifiedUtc"></param>
            /// <param name="etag"></param>
            /// <param name="disableCompression"></param>
            /// <param name="autoIndex"></param>
            /// <returns></returns>
            private async ValueTask SendBytesAsync(HttpSession session, string? contentType, ReadOnlyMemory<byte> body, DateTimeOffset lastModifiedUtc, string? etag = null, bool disableCompression = false, bool autoIndex = false) {
                long len = body.Length;

                ApplyCacheHeaders(session, lastModifiedUtc, etag, autoIndex);

                if (session.Request.Method == "HEAD") {
                    if (contentType != null) {
                        session.Response.AddHeader("Content-Type", contentType);
                    }
                    await session.Response
                                 .AddHeader("Content-Length", len.ToString())
                                 .SendAsync()
                                 .ConfigureAwait(false);
                }
                else {
                    HttpResponse response = session.Response.Body(body, contentType);
                    if (!autoIndex) {
                        response.EnableRanges();
                    }
                    if (disableCompression) {
                        response.NoCompression();
                    }
                    await response.SendAsync().ConfigureAwait(false);
                }
            }

            /// <summary>
            /// SendCacheEntryAsync
            /// </summary>
            /// <param name="session"></param>
            /// <param name="request"></param>
            /// <param name="filePath"></param>
            /// <param name="entry"></param>
            /// <returns></returns>
            private async ValueTask SendCacheEntryAsync(HttpSession session, HttpRequest request, string filePath, CacheEntry entry) {
                // 304 ?
                if (ShouldReturnNotModified(request, entry.Etag, entry.LastModifiedUtc)) {
                    await SendNotModifiedAsync(session, entry.LastModifiedUtc, entry.Etag).ConfigureAwait(false);
                    return;
                }

                if (TrySelectCompression(request, entry, out HttpResponse.NegotiatedEncoding encoding)) {
                    if (entry.TryGetCompressed(encoding, out CompressedCacheEntry compressed)) {
                        await SendCompressedBytesAsync(session, entry, compressed).ConfigureAwait(false);
                        return;
                    }

                    if (TryCreateCompressedCacheEntry(entry, encoding, out compressed)) {
                        TryCacheCompressedFile(filePath, entry, compressed);
                        await SendCompressedBytesAsync(session, entry, compressed).ConfigureAwait(false);
                        return;
                    }

                    // Compression was negotiated but not beneficial; avoid recompressing in HttpResponse.
                    await SendBytesAsync(
                        session,
                        contentType: entry.ContentType,
                        body: entry.Data.AsMemory(0, entry.Length),
                        lastModifiedUtc: entry.LastModifiedUtc,
                        etag: entry.Etag,
                        disableCompression: true
                    ).ConfigureAwait(false);
                    return;
                }

                // 200
                await SendBytesAsync(
                    session,
                    contentType: entry.ContentType,
                    body: entry.Data.AsMemory(0, entry.Length),
                    lastModifiedUtc: entry.LastModifiedUtc,
                    etag: entry.Etag
                ).ConfigureAwait(false);

                return;
            }

            /// <summary>
            /// Send a pre-compressed cache entry.
            /// </summary>
            /// <param name="session"></param>
            /// <param name="entry"></param>
            /// <param name="compressed"></param>
            /// <returns></returns>
            private async ValueTask SendCompressedBytesAsync(HttpSession session, CacheEntry entry, CompressedCacheEntry compressed) {
                ApplyCacheHeaders(session, entry.LastModifiedUtc, entry.Etag);
                session.Response
                       .AddHeader("Content-Encoding", ContentEncodingHeaderValue(compressed.Encoding))
                       .AddHeader("Vary", "Accept-Encoding");

                await session.Response
                             .Body(compressed.Data.AsMemory(0, compressed.Length), entry.ContentType)
                             .EnableRanges()
                             .SendAsync()
                             .ConfigureAwait(false);
            }

            /// <summary>
            /// Try to serve a compressed variant stored next to the source file.
            /// </summary>
            /// <param name="session"></param>
            /// <param name="request"></param>
            /// <param name="source"></param>
            /// <param name="contentType"></param>
            /// <param name="etag"></param>
            /// <param name="lastModifiedUtc"></param>
            /// <returns></returns>
            private async ValueTask<bool> TrySendCompressedDiskFileAsync(HttpSession session, HttpRequest request, FileInfo source, string contentType, string etag, DateTimeOffset lastModifiedUtc) {
                if (!_options.CompressedDiskCache
                    || !string.Equals(request.Method, "GET", StringComparison.Ordinal)
                    || request.Headers.TryGetValue("Range", out _)
                    || IsCompressedDiskSidecar(source.FullName)
                    || source.Length < HttpResponse.DefaultCompressionMinSize
                    || !HttpResponse.IsCompressibleContentType(contentType)
                ) {
                    return false;
                }

                HttpResponse.NegotiatedEncoding encoding = HttpResponse.NegotiateEncoding(
                    request.Headers.AcceptEncoding,
                    allowGzip: true,
                    allowDeflate: false,
                    allowBrotli: true
#if NET11_0_OR_GREATER
                    , allowZstandard: true
#endif
                );
                if (encoding == HttpResponse.NegotiatedEncoding.None) {
                    return false;
                }

                string cachePath = CompressedDiskCacheFilePath(source, encoding);
                CompressedDiskEntry? entry;

                if (TryGetCurrentCompressedDiskCacheFile(cachePath, lastModifiedUtc, out FileInfo compressedFile)) {
                    entry = new CompressedDiskEntry(compressedFile, encoding);
                }
                else if (_compressedDiskRejected.TryGetValue(cachePath, out CompressedDiskRejectedEntry rejected)
                         && rejected.Matches(source.Length, lastModifiedUtc)
                ) {
                    return false;
                }
                else {
                    Lazy<Task<CompressedDiskEntry?>> lazyTask = _compressedDiskTasks.GetOrAdd(
                        cachePath,
                        _ => new Lazy<Task<CompressedDiskEntry?>>(
                            () => CreateCompressedDiskEntryAsync(source.FullName, source.Length, lastModifiedUtc, cachePath, encoding)
                        )
                    );
                    try {
                        entry = await lazyTask.Value.ConfigureAwait(false);
                    }
                    finally {
                        _compressedDiskTasks.TryRemove(cachePath, out _);
                    }
                }

                if (entry == null) {
                    return false;
                }

                byte[]? body = null;
                if (!ShouldStreamFile(source.Length)) {
                    try {
                        body = await File.ReadAllBytesAsync(entry.File.FullName).ConfigureAwait(false);
                    }
                    catch {
                        return false;
                    }
                }

                ApplyCacheHeaders(session, lastModifiedUtc, etag);
                session.Response
                       .AddHeader("Content-Encoding", ContentEncodingHeaderValue(entry.Encoding))
                       .AddHeader("Vary", "Accept-Encoding");

                if (body != null) {
                    await session.Response
                                 .Body(body, contentType)
                                 .EnableRanges()
                                 .NoCompression()
                                 .SendAsync()
                                 .ConfigureAwait(false);
                }
                else {
                    await session.Response
                                 .File(entry.File, contentType)
                                 .NoCompression()
                                 .SendAsync()
                                 .ConfigureAwait(false);
                }
                return true;
            }

            /// <summary>
            /// Create a compressed disk variant and publish it atomically.
            /// </summary>
            /// <param name="sourcePath"></param>
            /// <param name="sourceLength"></param>
            /// <param name="sourceLastModifiedUtc"></param>
            /// <param name="cachePath"></param>
            /// <param name="encoding"></param>
            /// <returns></returns>
            private async Task<CompressedDiskEntry?> CreateCompressedDiskEntryAsync(string sourcePath, long sourceLength, DateTimeOffset sourceLastModifiedUtc, string cachePath, HttpResponse.NegotiatedEncoding encoding) {
                string tempPath = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try {
                    Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);

                    await using (FileStream input = new(
                        sourcePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        bufferSize: 64 * 1024,
                        options: FileOptions.Asynchronous | FileOptions.SequentialScan
                    )) {
                        await using FileStream output = new(
                            tempPath,
                            FileMode.CreateNew,
                            FileAccess.Write,
                            FileShare.None,
                            bufferSize: 64 * 1024,
                            options: FileOptions.Asynchronous | FileOptions.SequentialScan
                        );
                        await using Stream compressor = encoding switch {
                            HttpResponse.NegotiatedEncoding.Gzip => new GZipStream(output, CompressionLevel.Fastest, leaveOpen: false),
                            HttpResponse.NegotiatedEncoding.Brotli => new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: false),
#if NET11_0_OR_GREATER
                            HttpResponse.NegotiatedEncoding.Zstandard => new ZstandardStream(output, CompressionLevel.Fastest, leaveOpen: false),
#endif
                            _ => throw new ArgumentOutOfRangeException(nameof(encoding))
                        };
                        await input.CopyToAsync(compressor).ConfigureAwait(false);
                    }

                    FileInfo compressed = new(tempPath);
                    FileInfo source = new(sourcePath);
                    if (!compressed.Exists
                        || !source.Exists
                        || source.Length != sourceLength
                        || source.LastWriteTimeUtc != sourceLastModifiedUtc.UtcDateTime
                    ) {
                        TryDeleteFile(tempPath);
                        return null;
                    }
                    if (compressed.Length >= sourceLength) {
                        TryDeleteFile(tempPath);
                        TryDeleteFile(cachePath);
                        _compressedDiskRejected[cachePath] = new CompressedDiskRejectedEntry(sourceLength, sourceLastModifiedUtc);
                        return null;
                    }

                    File.Move(tempPath, cachePath, overwrite: true);
                    File.SetLastWriteTimeUtc(cachePath, sourceLastModifiedUtc.UtcDateTime);
                    _compressedDiskRejected.TryRemove(cachePath, out _);
                    return new CompressedDiskEntry(new FileInfo(cachePath), encoding);
                }
                catch {
                    TryDeleteFile(tempPath);
                    return null;
                }
            }

            /// <summary>
            /// Build the compressed disk cache path by appending the encoding extension to the source file.
            /// </summary>
            /// <param name="source"></param>
            /// <param name="encoding"></param>
            /// <returns></returns>
            private static string CompressedDiskCacheFilePath(FileInfo source, HttpResponse.NegotiatedEncoding encoding) {
                string extension = encoding switch {
                    HttpResponse.NegotiatedEncoding.Gzip => ".gz",
                    HttpResponse.NegotiatedEncoding.Brotli => ".br",
#if NET11_0_OR_GREATER
                    HttpResponse.NegotiatedEncoding.Zstandard => ".zst",
#endif
                    _ => throw new ArgumentOutOfRangeException(nameof(encoding))
                };
                return source.FullName + extension;
            }

            /// <summary>
            /// Return true when the path is a compressed disk cache sidecar for an existing source file.
            /// </summary>
            /// <param name="path"></param>
            /// <returns></returns>
            private static bool IsCompressedDiskSidecar(string path) {
                string? sourcePath = null;
                if (path.EndsWith(".br", StringComparison.OrdinalIgnoreCase)) {
                    sourcePath = path[..^3];
                }
                else if (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) {
                    sourcePath = path[..^3];
                }
#if NET11_0_OR_GREATER
                else if (path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase)) {
                    sourcePath = path[..^4];
                }
#endif
                return sourcePath != null && File.Exists(sourcePath);
            }

            /// <summary>
            /// Return the compressed disk cache file when it matches the source modification date.
            /// </summary>
            /// <param name="path"></param>
            /// <param name="sourceLastModifiedUtc"></param>
            /// <param name="file"></param>
            /// <returns></returns>
            private static bool TryGetCurrentCompressedDiskCacheFile(string path, DateTimeOffset sourceLastModifiedUtc, out FileInfo file) {
                try {
                    file = new FileInfo(path);
                    return file.Exists && file.LastWriteTimeUtc == sourceLastModifiedUtc.UtcDateTime;
                }
                catch {
                    file = null!;
                    return false;
                }
            }

            /// <summary>
            /// Send File Stream
            /// </summary>
            /// <param name="session"></param>
            /// <param name="fi"></param>
            /// <param name="contentType"></param>
            /// <param name="lastModifiedUtc"></param>
            /// <param name="etag"></param>
            /// <returns></returns>
            private async ValueTask SendFileAsync(HttpSession session, FileInfo fi, string contentType, DateTimeOffset lastModifiedUtc, string etag) {

                ApplyCacheHeaders(session, lastModifiedUtc, etag);

                // headers only
                if (session.Request.Method == "HEAD") {
                    await session.Response
                                 .AddHeader("Content-Type", contentType)
                                 .AddHeader("Content-Length", fi.Length.ToString())
                                 .SendAsync()
                                 .ConfigureAwait(false);
                }
                // header + body file
                else if (!session.Request.Headers.TryGetValue("Range", out _) && !ShouldStreamFile(fi.Length)) {
                    byte[] body = await File.ReadAllBytesAsync(fi.FullName).ConfigureAwait(false);
                    HttpResponse response = session.Response.Body(body, contentType).EnableRanges();
                    if (_options.CompressedDiskCache) {
                        response.NoCompression();
                    }
                    await response.SendAsync().ConfigureAwait(false);
                }
                // header + stream file
                else {
                    await session.Response
                                 .File(fi, contentType)
                                 .SendAsync()
                                 .ConfigureAwait(false);
                }
            }

            /// <summary>
            /// Generate and Send an AutoIndex file
            /// </summary>
            /// <param name="session"></param>
            /// <param name="request"></param>
            /// <param name="dirPath"></param>
            /// <returns></returns>
            private async ValueTask SendAutoIndexAsync(HttpSession session, HttpRequest request, string dirPath) {

                // Cache ON ?
                if (_options.MemoryCache.Enabled) {
                    if (_dirIndexCache.TryGetValue(dirPath, out DirIndexCacheEntry cached) && !cached.IsExpired) {
                        await SendAutoIndexCacheEntryAsync(session, request, cached).ConfigureAwait(false);
                        return;
                    }
                }

                // minimal HTML listing
                StringBuilder sb = new();
                sb.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>Index of ");
                sb.Append(HtmlEncode(request.Path));
                sb.Append("</title></head><body><h1>Index of ");
                sb.Append(HtmlEncode(request.Path));
                sb.Append("</h1><hr /><pre>");

                // parent link
                string reqPath = SimpleWExtension.NormalizePrefix(request.Path);
                bool isAtModuleRoot = (_options.Prefix == "/" && reqPath == "/")
                                      || (_options.Prefix != "/" && string.Equals(reqPath, _options.Prefix, StringComparison.Ordinal));
                if (!isAtModuleRoot) {
                    string parent = reqPath;
                    int lastSlash = parent.LastIndexOf('/');
                    if (lastSlash >= 0) {
                        parent = parent[..(lastSlash + 1)];
                        sb.Append("<a href=\"");
                        sb.Append(HtmlEncode(parent));
                        sb.Append("\">../</a><br />");
                    }
                }

                try {
                    foreach (string d in Directory.EnumerateDirectories(dirPath)) {
                        string name = Path.GetFileName(d);
                        sb.Append("<a href=\"");
                        sb.Append(HtmlEncode(EnsureTrailingSlash(JoinUrl(request.Path, name))));
                        sb.Append("\">");
                        sb.Append(HtmlEncode(name));
                        sb.Append("/</a><br />");
                    }

                    foreach (string f in Directory.EnumerateFiles(dirPath)) {
                        string name = Path.GetFileName(f);
                        sb.Append("<a href=\"");
                        sb.Append(HtmlEncode(JoinUrl(request.Path, name)));
                        sb.Append("\">");
                        sb.Append(HtmlEncode(name));
                        sb.Append("</a><br />");
                    }
                }
                catch (UnauthorizedAccessException) {
                    await SendForbiddenAsync(session).ConfigureAwait(false);
                    return;
                }
                catch {
                    await SendNotFoundAsync(session).ConfigureAwait(false);
                    return;
                }

                sb.Append("</pre><hr /></body></html>");

                byte[] html = Encoding.UTF8.GetBytes(sb.ToString());

                // store HTML in directory index cache
                if (_options.MemoryCache.Enabled) {
                    _dirIndexCache[dirPath] = new DirIndexCacheEntry(
                        Html: html,
                        Length: html.Length,
                        ExpiresUtc: GetMemoryCacheExpiration()
                    );
                }

                await SendBytesAsync(
                    session,
                    contentType: "text/html; charset=utf-8",
                    body: html,
                    lastModifiedUtc: DateTimeOffset.UtcNow,
                    autoIndex: true
                ).ConfigureAwait(false);
            }

            /// <summary>
            /// Send Cached AutoIndex file
            /// </summary>
            /// <param name="session"></param>
            /// <param name="request"></param>
            /// <param name="entry"></param>
            /// <returns></returns>
            private async ValueTask SendAutoIndexCacheEntryAsync(HttpSession session, HttpRequest request, DirIndexCacheEntry entry) {
                await SendBytesAsync(
                            session,
                            contentType: "text/html; charset=utf-8",
                            body: entry.Html.AsMemory(0, entry.Length),
                            lastModifiedUtc: DateTimeOffset.UtcNow,
                            autoIndex: true
                        ).ConfigureAwait(false);
                return;
            }

            /// <summary>
            /// Send a 404
            /// </summary>
            /// <param name="session"></param>
            /// <returns></returns>
            private async ValueTask SendNotFoundAsync(HttpSession session) {
                await session.Response
                             .Status(404)
                             .Text($"Not Found: {session.Request.Path}")
                             .SendAsync()
                             .ConfigureAwait(false);
            }

            /// <summary>
            /// Send a 403
            /// </summary>
            /// <param name="session"></param>
            /// <returns></returns>
            private async ValueTask SendForbiddenAsync(HttpSession session) {
                await session.Response
                             .Status(403)
                             .Text($"Forbidden: {session.Request.Path}")
                             .SendAsync()
                             .ConfigureAwait(false);
            }

            /// <summary>
            /// Send a 304 (must not include body)
            /// </summary>
            /// <param name="session"></param>
            /// <param name="lastModifiedUtc"></param>
            /// <param name="etag"></param>
            /// <returns></returns>
            private async ValueTask SendNotModifiedAsync(HttpSession session, DateTimeOffset lastModifiedUtc, string? etag) {
                ApplyCacheHeaders(session, lastModifiedUtc, etag);

                await session.Response
                       .Status(304)
                       .RemoveBody()
                       .SendAsync().ConfigureAwait(false);
            }

            #endregion response

            #region watcher and cache invalidation

            #region kind cache

            /// <summary>
            /// Type of Kind Cache
            /// </summary>
            private enum PathKind : byte { File, Directory, Missing }

            /// <summary>
            /// KindCache Entry
            /// </summary>
            /// <param name="Kind"></param>
            /// <param name="ExpiresUtc"></param>
            private readonly record struct KindCacheEntry(PathKind Kind, DateTimeOffset ExpiresUtc) {
                public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresUtc;
            }

            /// <summary>
            /// Kind-cache (path -> kind)
            /// </summary>
            private readonly ConcurrentDictionary<string, KindCacheEntry> _kindCache = new(PathComparer);

            /// <summary>
            /// TTL du kind-cache
            /// </summary>
            private static readonly TimeSpan KindCacheTtl = TimeSpan.FromSeconds(5);

            /// <summary>
            /// Normalize path (remote trailing dir separator)
            /// </summary>
            /// <param name="p"></param>
            /// <returns></returns>
            private static string NormalizeDirKey(string p) => Path.TrimEndingDirectorySeparator(p);

            /// <summary>
            /// Try Get Kind Cache
            /// </summary>
            /// <param name="path"></param>
            /// <param name="kind"></param>
            /// <returns></returns>
            private bool TryGetKindCached(string path, out PathKind kind) {
                kind = default;
                if (_kindCache.TryGetValue(path, out KindCacheEntry e) && !e.IsExpired) {
                    kind = e.Kind;
                    return true;
                }
                return false;
            }

            /// <summary>
            /// Set Kind Cache
            /// </summary>
            /// <param name="path"></param>
            /// <param name="kind"></param>
            private void SetKindCached(string path, PathKind kind) {
                _kindCache[path] = new KindCacheEntry(kind, DateTimeOffset.UtcNow + KindCacheTtl);
            }

            /// <summary>
            /// Probe Kind Cache
            /// </summary>
            /// <param name="path"></param>
            /// <returns></returns>
            private static PathKind ProbeKind(string path) {
                try {
                    FileAttributes attrs = File.GetAttributes(path);
                    return (attrs & FileAttributes.Directory) != 0 ? PathKind.Directory : PathKind.File;
                }
                catch (UnauthorizedAccessException) {
                    return PathKind.Missing;
                }
                catch (FileNotFoundException) { return PathKind.Missing; }
                catch (DirectoryNotFoundException) { return PathKind.Missing; }
                catch (PathTooLongException) { return PathKind.Missing; }
                catch { return PathKind.Missing; }
            }

            /// <summary>
            /// Invalide Kind Cache
            /// </summary>
            /// <param name="path"></param>
            private void InvalidateKind(string path) {
                if (string.IsNullOrWhiteSpace(path)) {
                    return;
                }

                _kindCache.TryRemove(path, out _);

                // parent (useful for default doc/autoindex)
                string? parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent)) {
                    _kindCache.TryRemove(parent, out _);
                    _dirIndexCache.TryRemove(NormalizeDirKey(parent), out _);
                }
            }

            #endregion kind cache

            /// <summary>
            /// Start File System Watcher
            /// </summary>
            private void StartWatcher() {
                FileSystemWatcher? watcher = null;
                try {
                    watcher = new FileSystemWatcher(_options.IsOnlySingleFile ? Path.GetDirectoryName(_options.Path)! : _options.Path, "*");
                    watcher.IncludeSubdirectories = !_options.IsOnlySingleFile;
                    watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName;

                    watcher.Changed += OnFsChanged;
                    watcher.Created += OnFsChanged;
                    watcher.Deleted += OnFsChanged;
                    watcher.Renamed += OnFsRenamed;
                    watcher.Error += OnWatcherError;

                    watcher.EnableRaisingEvents = true;
                    _watcher = watcher;
                }
                catch {
                    // Do not silently turn a requested watcher-only cache into a permanent cache.
                    try { watcher?.Dispose(); }
                    catch { }
                    throw;
                }
            }

            /// <summary>
            /// On FileSystem Changed
            /// </summary>
            /// <param name="sender"></param>
            /// <param name="e"></param>
            private void OnFsChanged(object sender, FileSystemEventArgs e) {
                if (string.IsNullOrWhiteSpace(e.FullPath)) {
                    return;
                }
                if (_options.IsOnlySingleFile && !PathComparer.Equals(e.FullPath, _options.Path)) {
                    return;
                }

                lock (_cacheEvictionLock) {
                    RemoveCacheEntryLocked(e.FullPath);
                }

                // invalidate directory index cache for the parent directory
                string? parent = Path.GetDirectoryName(e.FullPath);
                if (!string.IsNullOrEmpty(parent)) {
                    _dirIndexCache.TryRemove(NormalizeDirKey(parent), out _);
                }

                InvalidateKind(e.FullPath);
            }

            /// <summary>
            /// On FileSystem Renamed
            /// </summary>
            /// <param name="sender"></param>
            /// <param name="e"></param>
            private void OnFsRenamed(object sender, RenamedEventArgs e) {
                if (_options.IsOnlySingleFile && !PathComparer.Equals(e.OldFullPath, _options.Path) && !PathComparer.Equals(e.FullPath, _options.Path)) {
                    return;
                }
                InvalidatePathAndDescendants(e.OldFullPath);
                InvalidatePathAndDescendants(e.FullPath);
            }

            /// <summary>
            /// Invalidate a renamed path and its descendants, including cached missing destinations.
            /// The old path no longer exists, so do not rely on filesystem probes to identify directories.
            /// </summary>
            /// <param name="path"></param>
            private void InvalidatePathAndDescendants(string path) {
                if (string.IsNullOrWhiteSpace(path)) {
                    return;
                }

                path = NormalizeDirKey(path);
                string prefix = path + Path.DirectorySeparatorChar;
                StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

                // Include the separator so renaming "assets" does not invalidate "assets-old".
                bool Matches(string candidate) => PathComparer.Equals(candidate, path) || candidate.StartsWith(prefix, comparison);

                lock (_cacheEvictionLock) {
                    foreach (KeyValuePair<string, CacheEntry> entry in _cache) {
                        if (Matches(entry.Key)) {
                            RemoveCacheEntryLocked(entry.Key);
                        }
                    }
                }

                foreach (KeyValuePair<string, DirIndexCacheEntry> entry in _dirIndexCache) {
                    if (Matches(entry.Key)) {
                        _dirIndexCache.TryRemove(entry.Key, out _);
                    }
                }
                foreach (KeyValuePair<string, KindCacheEntry> entry in _kindCache) {
                    if (Matches(entry.Key)) {
                        _kindCache.TryRemove(entry.Key, out _);
                    }
                }

                // Preserve invalidation of the parent directory and its listing.
                InvalidateKind(path);
            }

            /// <summary>
            /// On Watcher Error
            /// </summary>
            /// <param name="sender"></param>
            /// <param name="e"></param>
            /// <exception cref="NotImplementedException"></exception>
            private void OnWatcherError(object sender, ErrorEventArgs e) {
                _cache.Clear();
                _dirIndexCache.Clear();
                _kindCache.Clear();
                lock (_cacheEvictionLock) { _cacheBytes = 0; }
            }

            /// <summary>
            /// Cache Entry
            /// </summary>
            private sealed class CacheEntry {

                private CompressedCacheEntry? _gzip;
                private CompressedCacheEntry? _deflate;
                private CompressedCacheEntry? _brotli;
#if NET11_0_OR_GREATER
                private CompressedCacheEntry? _zstandard;
#endif

                /// <summary>
                /// Constructor
                /// </summary>
                /// <param name="data"></param>
                /// <param name="length"></param>
                /// <param name="contentType"></param>
                /// <param name="etag"></param>
                /// <param name="lastModifiedUtc"></param>
                /// <param name="expiresUtc"></param>
                public CacheEntry(byte[] data, int length, string contentType, string etag, DateTimeOffset lastModifiedUtc, DateTimeOffset? expiresUtc) {
                    Data = data;
                    Length = length;
                    ContentType = contentType;
                    Etag = etag;
                    LastModifiedUtc = lastModifiedUtc;
                    ExpiresUtc = expiresUtc;
                }

                public byte[] Data { get; }

                public int Length { get; }

                public string ContentType { get; }

                public string Etag { get; }

                public DateTimeOffset LastModifiedUtc { get; }

                public DateTimeOffset? ExpiresUtc { get; }

                public bool IsExpired => ExpiresUtc.HasValue && DateTimeOffset.UtcNow >= ExpiresUtc.Value;

                public int TotalLength => Length + GetCompressedLength(HttpResponse.NegotiatedEncoding.Gzip)
                                                 + GetCompressedLength(HttpResponse.NegotiatedEncoding.Deflate)
                                                 + GetCompressedLength(HttpResponse.NegotiatedEncoding.Brotli)
#if NET11_0_OR_GREATER
                                                 + GetCompressedLength(HttpResponse.NegotiatedEncoding.Zstandard)
#endif
                                                 ;

                public bool TryGetCompressed(HttpResponse.NegotiatedEncoding encoding, out CompressedCacheEntry entry) {
                    CompressedCacheEntry? candidate = encoding switch {
                        HttpResponse.NegotiatedEncoding.Gzip => _gzip,
                        HttpResponse.NegotiatedEncoding.Deflate => _deflate,
                        HttpResponse.NegotiatedEncoding.Brotli => _brotli,
#if NET11_0_OR_GREATER
                        HttpResponse.NegotiatedEncoding.Zstandard => _zstandard,
#endif
                        _ => null
                    };

                    if (candidate != null) {
                        entry = candidate;
                        return true;
                    }

                    entry = null!;
                    return false;
                }

                public int GetCompressedLength(HttpResponse.NegotiatedEncoding encoding) {
                    return encoding switch {
                        HttpResponse.NegotiatedEncoding.Gzip => _gzip?.Length ?? 0,
                        HttpResponse.NegotiatedEncoding.Deflate => _deflate?.Length ?? 0,
                        HttpResponse.NegotiatedEncoding.Brotli => _brotli?.Length ?? 0,
#if NET11_0_OR_GREATER
                        HttpResponse.NegotiatedEncoding.Zstandard => _zstandard?.Length ?? 0,
#endif
                        _ => 0
                    };
                }

                public int SetCompressed(CompressedCacheEntry entry) {
                    int oldLength = GetCompressedLength(entry.Encoding);
                    switch (entry.Encoding) {
                        case HttpResponse.NegotiatedEncoding.Gzip:
                            _gzip = entry;
                            break;
                        case HttpResponse.NegotiatedEncoding.Deflate:
                            _deflate = entry;
                            break;
                        case HttpResponse.NegotiatedEncoding.Brotli:
                            _brotli = entry;
                            break;
#if NET11_0_OR_GREATER
                        case HttpResponse.NegotiatedEncoding.Zstandard:
                            _zstandard = entry;
                            break;
#endif
                        default:
                            return 0;
                    }
                    return entry.Length - oldLength;
                }
            }

            /// <summary>
            /// Compressed cache entry.
            /// </summary>
            private sealed class CompressedCacheEntry {

                /// <summary>
                /// Constructor
                /// </summary>
                /// <param name="data"></param>
                /// <param name="length"></param>
                /// <param name="encoding"></param>
                public CompressedCacheEntry(byte[] data, int length, HttpResponse.NegotiatedEncoding encoding) {
                    Data = data;
                    Length = length;
                    Encoding = encoding;
                }

                public byte[] Data { get; }

                public int Length { get; }

                public HttpResponse.NegotiatedEncoding Encoding { get; }
            }

            /// <summary>
            /// Compressed disk cache entry.
            /// </summary>
            private sealed record CompressedDiskEntry(FileInfo File, HttpResponse.NegotiatedEncoding Encoding);

            /// <summary>
            /// Source version that did not benefit from disk compression.
            /// </summary>
            private readonly record struct CompressedDiskRejectedEntry(long SourceLength, DateTimeOffset SourceLastModifiedUtc) {
                public bool Matches(long sourceLength, DateTimeOffset sourceLastModifiedUtc) {
                    return SourceLength == sourceLength && SourceLastModifiedUtc == sourceLastModifiedUtc;
                }
            }

            /// <summary>
            /// DirIndex Cache Entry
            /// </summary>
            /// <param name="Html"></param>
            /// <param name="Length"></param>
            /// <param name="ExpiresUtc"></param>
            private readonly record struct DirIndexCacheEntry(byte[] Html, int Length, DateTimeOffset? ExpiresUtc) {
                public bool IsExpired => ExpiresUtc.HasValue && DateTimeOffset.UtcNow >= ExpiresUtc.Value;
            }

            #endregion watcher and cache invalidation

            #region helpers

            /// <summary>
            /// normalize path, GetFullPath and add trailing slash to avoid path traversal
            /// </summary>
            /// <param name="path"></param>
            /// <returns></returns>
            public static string NormalizePath(string path) {
                path = Path.GetFullPath(path);
                if (!path.EndsWith(Path.DirectorySeparatorChar) && !path.EndsWith(Path.AltDirectorySeparatorChar)) {
                    path += Path.DirectorySeparatorChar;
                }
                return path;
            }

            /// <summary>
            /// Select compression for a cache entry.
            /// </summary>
            /// <param name="request"></param>
            /// <param name="entry"></param>
            /// <param name="encoding"></param>
            /// <returns></returns>
            private static bool TrySelectCompression(HttpRequest request, CacheEntry entry, out HttpResponse.NegotiatedEncoding encoding) {
                encoding = HttpResponse.NegotiatedEncoding.None;

                if (!string.Equals(request.Method, "GET", StringComparison.Ordinal)) {
                    return false;
                }
                // HttpResponse evaluates byte ranges on the original cached representation.
                if (request.Headers.TryGetValue("Range", out _)) {
                    return false;
                }
                if (entry.Length < HttpResponse.DefaultCompressionMinSize) {
                    return false;
                }
                if (!HttpResponse.IsCompressibleContentType(entry.ContentType)) {
                    return false;
                }

                encoding = HttpResponse.NegotiateEncoding(
                    request.Headers.AcceptEncoding,
                    allowGzip: true,
                    allowDeflate: true,
                    allowBrotli: true
#if NET11_0_OR_GREATER
                    , allowZstandard: true
#endif
                );

                return encoding != HttpResponse.NegotiatedEncoding.None;
            }

            /// <summary>
            /// Try create a compressed variant from a raw cache entry.
            /// </summary>
            /// <param name="entry"></param>
            /// <param name="encoding"></param>
            /// <param name="compressed"></param>
            /// <returns></returns>
            private static bool TryCreateCompressedCacheEntry(CacheEntry entry, HttpResponse.NegotiatedEncoding encoding, out CompressedCacheEntry compressed) {
                compressed = null!;

                try {
                    using var writer = HttpResponse.CompressToPooledWriter(
                        ArrayPool<byte>.Shared,
                        entry.Data.AsMemory(0, entry.Length),
                        encoding,
                        CompressionLevel.Fastest
                    );

                    if (writer.Length >= entry.Length) {
                        return false;
                    }

                    byte[] data = new byte[writer.Length];
                    System.Buffer.BlockCopy(writer.Buffer, 0, data, 0, writer.Length);
                    compressed = new CompressedCacheEntry(data, data.Length, encoding);
                    return true;
                }
                catch {
                    return false;
                }
            }

            /// <summary>
            /// Try attach a compressed variant to a raw cache entry while enforcing the shared byte budget.
            /// </summary>
            /// <param name="filePath"></param>
            /// <param name="rawEntry"></param>
            /// <param name="entry"></param>
            /// <returns></returns>
            private bool TryCacheCompressedFile(string filePath, CacheEntry rawEntry, CompressedCacheEntry entry) {
                if (_options.MemoryCache.MaxTotalBytes.HasValue && entry.Length > _options.MemoryCache.MaxTotalBytes.Value) {
                    return false;
                }

                lock (_cacheEvictionLock) {
                    EvictExpiredLocked();

                    if (!_cache.TryGetValue(filePath, out CacheEntry? current) || current == null || !ReferenceEquals(current, rawEntry) || current.IsExpired) {
                        return false;
                    }

                    int delta = entry.Length - current.GetCompressedLength(entry.Encoding);

                    if (_options.MemoryCache.MaxTotalBytes.HasValue && delta > 0) {
                        while (_cacheBytes + delta > _options.MemoryCache.MaxTotalBytes.Value) {
                            if (!EvictOneLocked(exceptKey: filePath)) {
                                return false;
                            }
                            if (!_cache.TryGetValue(filePath, out current) || current == null || !ReferenceEquals(current, rawEntry) || current.IsExpired) {
                                return false;
                            }
                            delta = entry.Length - current.GetCompressedLength(entry.Encoding);
                            if (delta <= 0) {
                                break;
                            }
                        }
                    }

                    _cacheBytes += current.SetCompressed(entry);
                }

                return true;
            }

            /// <summary>
            /// Convert a negotiated encoding to the HTTP header value.
            /// </summary>
            /// <param name="encoding"></param>
            /// <returns></returns>
            private static string ContentEncodingHeaderValue(HttpResponse.NegotiatedEncoding encoding) {
                return encoding switch {
                    HttpResponse.NegotiatedEncoding.Gzip => "gzip",
                    HttpResponse.NegotiatedEncoding.Deflate => "deflate",
                    HttpResponse.NegotiatedEncoding.Brotli => "br",
#if NET11_0_OR_GREATER
                    HttpResponse.NegotiatedEncoding.Zstandard => "zstd",
#endif
                    _ => throw new ArgumentOutOfRangeException(nameof(encoding))
                };
            }

            /// <summary>
            /// Best-effort delete of a temporary file.
            /// </summary>
            /// <param name="path"></param>
            private static void TryDeleteFile(string? path) {
                if (string.IsNullOrWhiteSpace(path)) {
                    return;
                }
                try {
                    File.Delete(path);
                }
                catch { }
            }

            /// <summary>
            /// Try to cache an entry while enforcing cache limits (max file size / max total size / max entries).
            /// Best-effort eviction (expired first, then arbitrary) to make room.
            /// </summary>
            /// <param name="filePath"></param>
            /// <param name="data"></param>
            /// <param name="len"></param>
            /// <param name="contentType"></param>
            /// <param name="etag"></param>
            /// <param name="lastModifiedUtc"></param>
            /// <param name="entry"></param>
            /// <returns></returns>
            private bool TryCacheFile(string filePath, byte[] data, int len, string contentType, string etag, DateTimeOffset lastModifiedUtc, out CacheEntry entry) {
                entry = null!;

                // Files requiring streaming must never enter the memory cache.
                if (ShouldStreamFile(len)) {
                    return false;
                }
                // if a single item is larger than total limit, never cache it
                if (_options.MemoryCache.MaxTotalBytes.HasValue && len > _options.MemoryCache.MaxTotalBytes.Value) {
                    return false;
                }

                DateTimeOffset? expires = GetMemoryCacheExpiration();
                CacheEntry newEntry = new(data, len, contentType, etag, lastModifiedUtc, expires);

                lock (_cacheEvictionLock) {

                    EvictExpiredLocked();
                    _cache.TryGetValue(filePath, out CacheEntry? oldEntry);
                    long oldLength = oldEntry?.TotalLength ?? 0;
                    bool isUpdate = oldEntry != null;

                    // enforce MemoryCache.MaxEntries
                    if (_options.MemoryCache.MaxEntries.HasValue) {
                        while (!isUpdate && _cache.Count >= _options.MemoryCache.MaxEntries.Value) {
                            if (!EvictOneLocked(exceptKey: filePath))
                                return false;
                        }
                    }

                    // enforce MemoryCache.MaxTotalBytes before adding cache
                    if (_options.MemoryCache.MaxTotalBytes.HasValue) {
                        while (_cacheBytes - oldLength + len > _options.MemoryCache.MaxTotalBytes.Value) {
                            if (!EvictOneLocked(exceptKey: filePath)) {
                                return false;
                            }
                            _cache.TryGetValue(filePath, out oldEntry);
                            oldLength = oldEntry?.TotalLength ?? 0;
                        }
                    }

                    if (_cache.TryGetValue(filePath, out oldEntry)) {
                        _cacheBytes -= oldEntry.TotalLength;
                    }
                    _cache[filePath] = newEntry;
                    _cacheBytes += newEntry.TotalLength;

                    // enforce MemoryCache.MaxTotalBytes after added cache
                    if (_options.MemoryCache.MaxTotalBytes.HasValue) {
                        while (_cacheBytes > _options.MemoryCache.MaxTotalBytes.Value) {
                            if (!EvictOneLocked(exceptKey: filePath)) {
                                break;
                            }
                        }
                    }
                }

                entry = newEntry;
                return true;
            }

            /// <summary>
            /// EvictExpiredLocked
            /// </summary>
            private void EvictExpiredLocked() {
                foreach (KeyValuePair<string, CacheEntry> kv in _cache) {
                    if (kv.Value.IsExpired) {
                        RemoveCacheEntryLocked(kv.Key);
                    }
                }
            }

            /// <summary>
            /// EvictOneLocked
            /// </summary>
            /// <param name="exceptKey"></param>
            /// <returns></returns>
            private bool EvictOneLocked(string? exceptKey) {

                // expired entries first
                foreach (KeyValuePair<string, CacheEntry> kv in _cache) {
                    if (kv.Key == exceptKey) {
                        continue;
                    }
                    if (kv.Value.IsExpired) {
                        RemoveCacheEntryLocked(kv.Key);
                        return true;
                    }
                }

                // else evict an arbitrary entry (best-effort)
                foreach (KeyValuePair<string, CacheEntry> kv in _cache) {
                    if (kv.Key == exceptKey) {
                        continue;
                    }
                    RemoveCacheEntryLocked(kv.Key);
                    return true;
                }

                return false;
            }

            /// <summary>
            /// Remove a raw cache entry and all compressed variants. Caller must hold _cacheEvictionLock.
            /// </summary>
            /// <param name="filePath"></param>
            private void RemoveCacheEntryLocked(string filePath) {
                if (_cache.TryRemove(filePath, out CacheEntry? removed) && removed != null) {
                    _cacheBytes -= removed.TotalLength;
                }
            }

            /// <summary>
            /// TryGetIfModifiedSince
            /// </summary>
            /// <param name="request"></param>
            /// <param name="imsUtc"></param>
            /// <returns></returns>
            private static bool TryGetIfModifiedSince(HttpRequest request, out DateTimeOffset imsUtc) {
                imsUtc = default;
                if (!request.Headers.TryGetValue("If-Modified-Since", out var v) || string.IsNullOrWhiteSpace(v)) {
                    return false;
                }

                // RFC1123 generally
                if (DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto)) {
                    imsUtc = dto;
                    return true;
                }
                return false;
            }

            /// <summary>
            /// ComputeWeakETag
            /// </summary>
            /// <param name="length"></param>
            /// <param name="lastModifiedUtc"></param>
            /// <returns></returns>
            private static string ComputeWeakETag(long length, DateTimeOffset lastModifiedUtc) {
                // Weak ETag based on length + last write ticks (UTC)
                // Example: W/"12345-638420123456789012"
                return $"W/\"{length}-{lastModifiedUtc.UtcTicks}\"";
            }

            /// <summary>
            /// IfNoneMatchHasMatch
            /// </summary>
            /// <param name="request"></param>
            /// <param name="currentEtag"></param>
            /// <returns></returns>
            private static bool IfNoneMatchHasMatch(HttpRequest request, string currentEtag) {

                if (!request.Headers.TryGetValue("If-None-Match", out string? inm) || string.IsNullOrWhiteSpace(inm)) {
                    return false;
                }

                inm = inm.Trim();

                // "*" means "any current representation"
                if (inm == "*")
                    return true;

                foreach (string raw in inm.Split(',')) {
                    string token = raw.Trim();
                    if (token.Length == 0) {
                        continue;
                    }

                    // Exact match
                    if (string.Equals(token, currentEtag, StringComparison.Ordinal)) {
                        return true;
                    }

                    // Accept strong/weak equivalent: W/"x" <-> "x"
                    if (NormalizeEtag(token) == NormalizeEtag(currentEtag)) {
                        return true;
                    }
                }

                return false;

                static string NormalizeEtag(string etag) {
                    etag = etag.Trim();
                    if (etag.StartsWith("W/", StringComparison.OrdinalIgnoreCase)) {
                        etag = etag.Substring(2).TrimStart();
                    }
                    return etag;
                }
            }

            /// <summary>
            /// ShouldReturnNotModified
            /// </summary>
            /// <param name="request"></param>
            /// <param name="etag"></param>
            /// <param name="lastModifiedUtc"></param>
            /// <returns></returns>
            private bool ShouldReturnNotModified(HttpRequest request, string etag, DateTimeOffset lastModifiedUtc) {
                if (!_httpCache.AllowValidators) {
                    return false;
                }

                // If-None-Match takes precedence even when it does not match.
                if (request.Headers.TryGetValue("If-None-Match", out _)) {
                    return IfNoneMatchHasMatch(request, etag);
                }

                // 2) Fallback If-Modified-Since
                if (TryGetIfModifiedSince(request, out DateTimeOffset ims) && ims >= TruncateToSeconds(lastModifiedUtc)) {
                    return true;
                }

                return false;
            }

            /// <summary>
            /// Truncate DateTimeOffset To Seconds
            /// </summary>
            /// <param name="dt"></param>
            /// <returns></returns>
            private static DateTimeOffset TruncateToSeconds(DateTimeOffset dt) => dt.AddTicks(-(dt.Ticks % TimeSpan.TicksPerSecond));

            /// <summary>
            /// EnsureTrailingSlash
            /// </summary>
            /// <param name="p"></param>
            /// <returns></returns>
            private static string EnsureTrailingSlash(string p) => p.EndsWith('/') ? p : p + "/";

            /// <summary>
            /// JoinUrl
            /// </summary>
            /// <param name="basePath"></param>
            /// <param name="segment"></param>
            /// <returns></returns>
            private static string JoinUrl(string basePath, string segment) {
                if (string.IsNullOrEmpty(basePath)) {
                    return "/" + segment;
                }
                if (!basePath.EndsWith('/')) {
                    basePath += "/";
                }
                return basePath + Uri.EscapeDataString(segment);
            }

            /// <summary>
            /// HtmlEncode
            /// </summary>
            /// <param name="s"></param>
            /// <returns></returns>
            private static string HtmlEncode(string s) {
                if (string.IsNullOrEmpty(s)) {
                    return string.Empty;
                }
                return WebUtility.HtmlEncode(s);
            }

            #endregion helpers

        }

        #region StaticFilesMemoryCacheOptions

        /// <summary>
        /// Server-side memory caching for static files, independent of HTTP caching.
        /// Configure before installing the module.
        /// </summary>
        public sealed class StaticFilesMemoryCacheOptions {

            /// <summary>
            /// Enable server-side content caching. Default: false, independently of invalidation settings.
            /// </summary>
            public bool Enabled { get; set; } = false;

            /// <summary>
            /// Invalidate cached content on filesystem changes, including subdirectories.
            /// Only starts a watcher when Enabled is true. Default: false.
            /// </summary>
            public bool WatchForChanges { get; set; } = false;

            /// <summary>
            /// Absolute entry lifetime from insertion. Null means no expiration.
            /// A specified duration must be strictly positive, even when Enabled is false.
            /// </summary>
            public TimeSpan? Timeout { get; set; }

            /// <summary>
            /// Maximum cached file bytes in total, including compressed variants. Default: 256 MiB.
            /// Null or nonpositive means unlimited. Does not include temporary response buffers or auxiliary caches.
            /// </summary>
            public long? MaxTotalBytes { get; set; } = 256 * 1024 * 1024;

            /// <summary>
            /// Maximum number of cached files. Default: 10,000. Null or nonpositive means unlimited.
            /// </summary>
            public int? MaxEntries { get; set; } = 10_000;

            /// <summary>
            /// Validate options
            /// </summary>
            /// <exception cref="ArgumentOutOfRangeException"></exception>
            internal void ValidateAndNormalize() {
                if (Timeout.HasValue && Timeout.Value <= TimeSpan.Zero) {
                    throw new ArgumentOutOfRangeException(nameof(Timeout), Timeout, "Timeout must be strictly positive or null for no expiration.");
                }

                MaxTotalBytes = (MaxTotalBytes.HasValue && MaxTotalBytes.Value > 0) ? MaxTotalBytes : null;
                MaxEntries = (MaxEntries.HasValue && MaxEntries.Value > 0) ? MaxEntries : null;
            }

        }

        #endregion

        #region StaticFilesHttpCacheMode

        /// <summary>
        /// HTTP cache policy for static files. Configure before installing the module.
        /// Directory listings use their own no-cache/no-store policy.
        /// </summary>
        public sealed class StaticFilesHttpCacheOptions {

            /// <summary>
            /// Defaults to Auto. Independent of the server's memory cache timeout.
            /// </summary>
            public StaticFilesHttpCacheMode Mode { get; set; } = StaticFilesHttpCacheMode.Auto;

            /// <summary>
            /// Defaults to Auto. Has no effect in NoStore mode.
            /// </summary>
            public StaticFilesHttpCacheScope Scope { get; set; } = StaticFilesHttpCacheScope.Auto;

            /// <summary>
            /// Required only in MaxAge mode. Must be nonnegative and expressed in whole seconds.
            /// </summary>
            public TimeSpan? MaxAge { get; set; }

            /// <summary>
            /// Validate options
            /// </summary>
            /// <exception cref="ArgumentOutOfRangeException"></exception>
            /// <exception cref="ArgumentException"></exception>
            internal void Validate() {
                if (!Enum.IsDefined(Mode)) {
                    throw new ArgumentOutOfRangeException(nameof(Mode), Mode, "Unknown HTTP cache mode.");
                }
                if (!Enum.IsDefined(Scope)) {
                    throw new ArgumentOutOfRangeException(nameof(Scope), Scope, "Unknown HTTP cache scope.");
                }
                if (Mode == StaticFilesHttpCacheMode.MaxAge) {
                    if (!MaxAge.HasValue) {
                        throw new ArgumentException("MaxAge is required in MaxAge mode.", nameof(MaxAge));
                    }
                    if (MaxAge.Value.Ticks < 0 || MaxAge.Value.Ticks % TimeSpan.TicksPerSecond != 0) {
                        throw new ArgumentOutOfRangeException(nameof(MaxAge), MaxAge, "MaxAge must be nonnegative and expressed in whole seconds.");
                    }
                }
                else if (MaxAge.HasValue) {
                    throw new ArgumentException("MaxAge is only allowed in MaxAge mode.", nameof(MaxAge));
                }
            }

            internal StaticFilesHttpCachePolicy Resolve(bool hasAuthorization) {
                Validate();

                StaticFilesHttpCacheMode mode = (Mode == StaticFilesHttpCacheMode.Auto)
                                                    ? (hasAuthorization ? StaticFilesHttpCacheMode.NoStore : StaticFilesHttpCacheMode.NoCache)
                                                    : Mode;

                if (mode == StaticFilesHttpCacheMode.NoStore) {
                    return new StaticFilesHttpCachePolicy("no-store", AllowValidators: false);
                }

                StaticFilesHttpCacheScope scope = Scope;
                if (scope == StaticFilesHttpCacheScope.Auto) {
                    if (hasAuthorization) {
                        scope = StaticFilesHttpCacheScope.Private;
                    }
                    else if (mode == StaticFilesHttpCacheMode.MaxAge) {
                        scope = StaticFilesHttpCacheScope.Public;
                    }
                }

                string prefix = scope switch {
                    StaticFilesHttpCacheScope.Public => "public, ",
                    StaticFilesHttpCacheScope.Private => "private, ",
                    _ => string.Empty
                };
                string directive = (mode == StaticFilesHttpCacheMode.MaxAge)
                                        ? "max-age=" + (MaxAge!.Value.Ticks / TimeSpan.TicksPerSecond).ToString(CultureInfo.InvariantCulture)
                                        : "no-cache";
                return new StaticFilesHttpCachePolicy(prefix + directive, AllowValidators: true);
            }
        }

        /// <summary>
        /// Immutable policy resolved when the static files module is installed.
        /// </summary>
        internal readonly record struct StaticFilesHttpCachePolicy(string CacheControl, bool AllowValidators);

        #endregion

    }


    /// <summary>
    /// HTTP caching behavior, independent of server-side file storage.
    /// </summary>
    public enum StaticFilesHttpCacheMode {
        /// <summary>NoStore when Authorize is configured; otherwise NoCache.</summary>
        Auto,
        /// <summary>Forbid HTTP storage and disable response validators and conditional 304 responses.</summary>
        NoStore,
        /// <summary>Require validation before reusing a stored response.</summary>
        NoCache,
        /// <summary>Allow reuse for the configured MaxAge before revalidation.</summary>
        MaxAge
    }

    /// <summary>
    /// Which HTTP caches may store a response. Ignored in NoStore mode.
    /// </summary>
    public enum StaticFilesHttpCacheScope {
        /// <summary>Private with Authorize; otherwise Public for MaxAge and unspecified for NoCache.</summary>
        Auto,
        /// <summary>Allow private and shared HTTP caches.</summary>
        Public,
        /// <summary>Allow only private HTTP caches, such as the user's browser.</summary>
        Private
    }

}

using SimpleW.Helper.NpmTooling.Internal;
using SimpleW.Modules;


namespace SimpleW.Helper.NpmTooling {

    /// <summary>
    /// Connects npm supervision to the existing SimpleW lifecycle.
    /// </summary>
    /// <param name="options">Environment, frontend settings and loggers used when installing the module.</param>
    internal sealed class NpmToolingModule(NpmOptions options) : IHttpModule {

        /// <summary>
        /// Installs production static hosting or connects development supervision and CORS to the server lifecycle.
        /// </summary>
        /// <param name="server">Server configured before its listener starts.</param>
        public void Install(SimpleWServer server) {

            NpmBuildConfiguration configuration = NpmBuildConfiguration.Read(System.Reflection.Assembly.GetEntryAssembly());
            ApiAddress api = new(configuration.ApiBaseUrl);
            NpmEnvironment environment = NpmEnvironmentResolver.Resolve(options.Environment, configuration.IsPublished);

            // prod
            if (environment != NpmEnvironment.Development) {
                InstallProduction(server, configuration, api);
                return;
            }

            // dev
            InstallDevelopment(server, options, configuration, api);

        }

        #region production

        /// <summary>
        /// Registers static assets, explicit root files and the frontend navigation fallback.
        /// </summary>
        /// <param name="server"></param>
        /// <param name="configuration"></param>
        /// <param name="api"></param>
        /// <exception cref="DirectoryNotFoundException"></exception>
        private static void InstallProduction(SimpleWServer server, NpmBuildConfiguration configuration, ApiAddress api) {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuration.PublishPath, AppContext.BaseDirectory));
            if (!TryResolve(root, "index.html", out string index) || !File.Exists(index)) {
                throw new DirectoryNotFoundException($"SimpleW.Helper.NpmTooling: compiled client missing or unsafe at '{root}'. Publish the client first.");
            }

            // assets
            string assets = Path.Combine(root, "assets");
            if (Directory.Exists(assets)) {
                server.UseStaticFilesModule(staticFiles => {
                    staticFiles.Path = assets;
                    staticFiles.Prefix = "/assets";
                    staticFiles.MemoryCache.Enabled = true;
                    staticFiles.Authorize = session => AuthorizeAsset(session, root, api.PathPrefix);
                    staticFiles.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
                    staticFiles.HttpCache.MaxAge = TimeSpan.FromDays(1);
                });
            }

            // index
            server.UseStaticFilesModule(staticFiles => {
                staticFiles.Path = index;
                staticFiles.Prefix = "/";
                staticFiles.MemoryCache.Enabled = true;
                staticFiles.HttpCache.Mode = StaticFilesHttpCacheMode.NoCache; // never cache index !!
            });

            // layers.css
            if (TryResolve(root, "layers.css", out string layercss) && File.Exists(layercss)) {
                server.UseStaticFilesModule(staticFiles => {
                    staticFiles.Path = layercss;
                    staticFiles.Prefix = "/";
                    staticFiles.MemoryCache.Enabled = true;
                    staticFiles.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
                    staticFiles.HttpCache.MaxAge = TimeSpan.FromDays(1);
                });
            }

            // favicon
            if (TryResolve(root, "favicon.ico", out string favicon) && File.Exists(favicon)) {
                server.UseStaticFilesModule(staticFiles => {
                    staticFiles.Path = favicon;
                    staticFiles.Prefix = "/";
                    staticFiles.MemoryCache.Enabled = true;
                    staticFiles.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
                    staticFiles.HttpCache.MaxAge = TimeSpan.FromDays(1);
                });
            }

            // serve every virtual route path from the SPA.
            server.Router.MapFallback((session, _) => HandleFallbackAsync(session, root, api.PathPrefix));
        }

        /// <summary>
        /// Rejects unsafe assets before the static module resolves or caches their contents.
        /// </summary>
        /// <param name="session"></param>
        /// <param name="root"></param>
        /// <param name="apiPrefix"></param>
        /// <returns></returns>
        private static AuthorizeResult AuthorizeAsset(HttpSession session, string root, string apiPrefix) {
            if (!TryGetRelativePath(session.Request.Path, out string relative)
                || IsApi(session.Request.Path, apiPrefix) || IsApi('/' + relative, apiPrefix)
                || !TryResolve(root, relative, out string file)
            ) {
                return AuthorizeResult.Forbidden;
            }

            // The static module can serve a directory's default document as well as a requested file.
            if (Directory.Exists(file) && !TryResolve(root, relative.TrimEnd('/') + "/index.html", out _)) {
                return AuthorizeResult.Forbidden;
            }

            return AuthorizeResult.Allowed;
        }

        /// <summary>
        /// Serves an explicitly selected production file, rechecking its path on every request.
        /// </summary>
        /// <param name="session"></param>
        /// <param name="root"></param>
        /// <param name="relative"></param>
        /// <param name="apiPrefix"></param>
        /// <returns></returns>
        private static ValueTask ServeProductionFileAsync(HttpSession session, string root, string relative, string apiPrefix) {
            if (IsApi(session.Request.Path, apiPrefix)
                || !TryResolve(root, relative, out string file) || !File.Exists(file)
            ) {
                return NotFoundAsync(session);
            }

            return session.Response.File(file).SendAsync();
        }

        /// <summary>
        /// Serves only the SPA shell for eligible unmatched navigation requests.
        /// </summary>
        /// <param name="session"></param>
        /// <param name="root"></param>
        /// <param name="apiPrefix"></param>
        /// <returns></returns>
        private static ValueTask HandleFallbackAsync(HttpSession session, string root, string apiPrefix) {
            string path = session.Request.Path;
            if (session.Request.Method is not ("GET" or "HEAD")
                || IsApi(path, apiPrefix)
                || !TryGetRelativePath(path, out string relative)
            ) {
                return NotFoundAsync(session);
            }

            string decodedPath = '/' + relative;
            if (IsApi(decodedPath, apiPrefix)
                || decodedPath.Equals("/assets", StringComparison.OrdinalIgnoreCase)
                || decodedPath.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase)
                || Path.HasExtension(decodedPath)
                || !AcceptsHtml(session.Request.Headers.Accept)
                || !TryResolve(root, relative, out _)
            ) {
                return NotFoundAsync(session);
            }

            return ServeProductionFileAsync(session, root, "index.html", apiPrefix);
        }

        /// <summary>
        /// Decodes a request path once before filesystem validation and prefix checks.
        /// </summary>
        /// <param name="path"></param>
        /// <param name="relative"></param>
        /// <returns></returns>
        private static bool TryGetRelativePath(string path, out string relative) {
            relative = string.Empty;
            try {
                relative = Uri.UnescapeDataString(path).TrimStart('/');
                return true;
            }
            catch (UriFormatException) {
                return false;
            }
        }

        /// <summary>
        /// Checks a dedicated API prefix without treating similar names or the whole SPA root as API paths.
        /// </summary>
        /// <param name="path"></param>
        /// <param name="apiPrefix"></param>
        /// <returns></returns>
        private static bool IsApi(string path, string apiPrefix) => apiPrefix != "/"
                                                                    && (path.Equals(apiPrefix, StringComparison.OrdinalIgnoreCase)
                                                                        || path.StartsWith(apiPrefix + '/', StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Checks for an explicit text/html media range that is not disabled by a nonpositive quality value.
        /// </summary>
        /// <param name="accept"></param>
        /// <returns></returns>
        private static bool AcceptsHtml(string? accept) => accept?.Split(',').Any(part => {
            string[] values = part.Split(';', StringSplitOptions.TrimEntries);
            return values[0].Equals("text/html", StringComparison.OrdinalIgnoreCase)
                   && !values.Skip(1).Any(value => value.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                      && double.TryParse(value[2..], System.Globalization.NumberStyles.Float,
                                         System.Globalization.CultureInfo.InvariantCulture, out double quality) && quality <= 0);
        }) == true;

        /// <summary>
        /// Resolves a path inside the production root, rejecting hidden segments, traversal and links in its ancestry.
        /// </summary>
        /// <param name="root"></param>
        /// <param name="relative"></param>
        /// <param name="result"></param>
        /// <returns></returns>
        private static bool TryResolve(string root, string relative, out string result) {
            result = string.Empty;

            // Reject ambiguous paths and Windows alternate data streams on every platform.
            if (relative.Contains('\\') || relative.Contains(':') || relative.Contains('\0')
                || relative.Split('/').Any(part => part is "." or ".." || part.StartsWith('.'))
            ) {
                return false;
            }

            try {
                result = Path.GetFullPath(Path.Combine(root, relative));
                StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                string rootPrefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
                if (!result.Equals(root, comparison) && !result.StartsWith(rootPrefix, comparison)) {
                    return false;
                }

                // Reject symlinks/junctions in the full path, including ancestors of the public root.
                string? current = result;
                while (current != null) {
                    if ((File.Exists(current) || Directory.Exists(current))
                        && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0
                    ) {
                        return false;
                    }
                    current = Path.GetDirectoryName(current);
                }
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) {
                return false;
            }
        }

        /// <summary>
        /// Sends a plain-text 404 response for a request the production frontend cannot serve.
        /// </summary>
        /// <param name="session"></param>
        /// <returns></returns>
        private static ValueTask NotFoundAsync(HttpSession session) => session.Response.Status(404).Text("Not Found").SendAsync();

        #endregion

        #region development

        /// <summary>
        /// Registers Npm handler for Development.
        /// </summary>
        /// <param name="server"></param>
        /// <param name="options"></param>
        /// <param name="configuration"></param>
        /// <param name="api"></param>
        private static void InstallDevelopment(SimpleWServer server, NpmOptions options, NpmBuildConfiguration configuration, ApiAddress api) {

            DevelopmentServer development = new(server, options, configuration, api);

            // cors
            if (options.EnableDevelopmentCors) {
                server.UseCorsModule(cors => {
                    cors.Prefix = api.PathPrefix;
                    cors.OriginValidator = development.IsOriginAllowed;
                    cors.AllowCredentials = true;
                    cors.AllowedHeaders = "Content-Type, Authorization";
                });
            }

            // track server state
            server.OnStateChanged(async (_, state) => {
                if (state == SimpleWServerState.Started) {
                    // installation and HTTP polling never block the serialized server lifecycle.
                    development.Start();
                }
                else if (state is SimpleWServerState.Stopping or SimpleWServerState.Stopped or SimpleWServerState.Faulted) {
                    await development.StopAsync().ConfigureAwait(false);
                }
            });

        }

        #endregion

    }

}

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using SimpleW;
using SimpleW.Modules;
using Xunit;
using StaticFilesOptions = SimpleW.Modules.StaticFilesModuleExtension.StaticFilesOptions;
using StaticFilesHttpCacheOptions = SimpleW.Modules.StaticFilesModuleExtension.StaticFilesHttpCacheOptions;

namespace test {

    public partial class StaticFilesModuleTests {

        [Theory]
        [InlineData(false, StaticFilesHttpCacheMode.Auto, StaticFilesHttpCacheScope.Auto, "no-cache")]
        [InlineData(true, StaticFilesHttpCacheMode.Auto, StaticFilesHttpCacheScope.Auto, "no-store")]
        [InlineData(true, StaticFilesHttpCacheMode.Auto, StaticFilesHttpCacheScope.Public, "no-store")]
        [InlineData(false, StaticFilesHttpCacheMode.NoStore, StaticFilesHttpCacheScope.Public, "no-store")]
        [InlineData(true, StaticFilesHttpCacheMode.NoStore, StaticFilesHttpCacheScope.Private, "no-store")]
        [InlineData(false, StaticFilesHttpCacheMode.NoCache, StaticFilesHttpCacheScope.Auto, "no-cache")]
        [InlineData(true, StaticFilesHttpCacheMode.NoCache, StaticFilesHttpCacheScope.Auto, "private, no-cache")]
        [InlineData(false, StaticFilesHttpCacheMode.NoCache, StaticFilesHttpCacheScope.Private, "private, no-cache")]
        [InlineData(true, StaticFilesHttpCacheMode.NoCache, StaticFilesHttpCacheScope.Public, "public, no-cache")]
        [InlineData(false, StaticFilesHttpCacheMode.MaxAge, StaticFilesHttpCacheScope.Auto, "public, max-age=300")]
        [InlineData(true, StaticFilesHttpCacheMode.MaxAge, StaticFilesHttpCacheScope.Auto, "private, max-age=300")]
        [InlineData(false, StaticFilesHttpCacheMode.MaxAge, StaticFilesHttpCacheScope.Private, "private, max-age=300")]
        [InlineData(true, StaticFilesHttpCacheMode.MaxAge, StaticFilesHttpCacheScope.Public, "public, max-age=300")]
        public async Task HttpCache_Policy_Is_Independent_Of_Memory_Timeout(
            bool authorize, StaticFilesHttpCacheMode mode, StaticFilesHttpCacheScope scope, string expected) {
            foreach (TimeSpan? timeout in new TimeSpan?[] { null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1) }) {
                await WithHttpCacheServerAsync(options => {
                    options.MemoryCache.Enabled = timeout.HasValue;
                    options.MemoryCache.Timeout = timeout;
                    if (authorize) {
                        options.Authorize = _ => AuthorizeResult.Allowed;
                    }
                    options.HttpCache.Mode = mode;
                    options.HttpCache.Scope = scope;
                    if (mode == StaticFilesHttpCacheMode.MaxAge) {
                        options.HttpCache.MaxAge = TimeSpan.FromMinutes(5);
                    }
                }, async (server, client, _) => {
                    // Both the initial load and a subsequent memory-cache hit must use the same HTTP policy.
                    for (int attempt = 0; attempt < 2; attempt++) {
                        using var response = await client.GetAsync(StaticUrl(server, "app.txt"));
                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        AssertHttpCache(response, expected, expected != "no-store");
                        Assert.Equal(HttpCacheTestContent, await response.Content.ReadAsStringAsync());
                    }
                });
            }
        }

        public static IEnumerable<object[]> HttpCacheStorageCases() {
            foreach (string storage in new[] { "memory", "memory-gzip", "memory-br", "rejected", "buffered", "streamed", "disk-gzip", "disk-br-streamed",
#if NET11_0_OR_GREATER
                "memory-zstd", "disk-zstd", "disk-zstd-streamed",
#endif
            }) {
                foreach (StaticFilesHttpCacheMode mode in new[] { StaticFilesHttpCacheMode.NoStore, StaticFilesHttpCacheMode.NoCache, StaticFilesHttpCacheMode.MaxAge }) {
                    yield return new object[] { storage, mode };
                }
            }
        }

        [Theory]
        [MemberData(nameof(HttpCacheStorageCases))]
        public async Task HttpCache_Applies_To_All_Storage_Paths_And_Head(string storage, StaticFilesHttpCacheMode mode) {
            string encoding = storage.Contains("gzip", StringComparison.Ordinal) ? "gzip"
                : storage.Contains("zstd", StringComparison.Ordinal) ? "zstd"
                : storage.Contains("br", StringComparison.Ordinal) ? "br" : "identity";
            string expected = mode == StaticFilesHttpCacheMode.NoStore ? "no-store"
                : mode == StaticFilesHttpCacheMode.NoCache ? "private, no-cache" : "private, max-age=300";

            await WithHttpCacheServerAsync(options => {
                options.HttpCache.Mode = mode;
                options.HttpCache.Scope = StaticFilesHttpCacheScope.Private;
                if (mode == StaticFilesHttpCacheMode.MaxAge) {
                    options.HttpCache.MaxAge = TimeSpan.FromMinutes(5);
                }
                if (storage.StartsWith("memory", StringComparison.Ordinal) || storage == "rejected") {
                    options.MemoryCache.Enabled = true;
                    options.MemoryCache.Timeout = TimeSpan.FromMinutes(1);
                }
                if (storage == "rejected") {
                    options.MemoryCache.MaxTotalBytes = 1; // Exercises the SendBytes path after admission is refused.
                }
                if (storage.EndsWith("streamed", StringComparison.Ordinal)) {
                    options.StreamFilesAboveBytes = 1;
                    options.MemoryCache.Enabled = true;
                    options.MemoryCache.Timeout = TimeSpan.FromMinutes(1); // File-size bypass of RAM caching.
                }
                options.CompressedDiskCache = storage.StartsWith("disk", StringComparison.Ordinal);
            }, async (server, client, path) => {
                for (int attempt = 0; attempt < 2; attempt++) {
                    using var response = await GetWithAcceptEncodingAsync(client, StaticUrl(server, "app.txt"), encoding);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    AssertHttpCache(response, expected, mode != StaticFilesHttpCacheMode.NoStore);
                    Assert.Equal(HttpCacheTestContent, await ReadDecodedContentAsync(response));
                    if (encoding != "identity") {
                        Assert.Contains(encoding, response.Content.Headers.ContentEncoding);
                    }
                }
                if (storage.StartsWith("disk", StringComparison.Ordinal)) {
                    Assert.True(File.Exists(Path.Combine(path, "app.txt" + (encoding == "zstd" ? ".zst" : encoding == "br" ? ".br" : ".gz"))));
                }

                using var head = new HttpRequestMessage(HttpMethod.Head, StaticUrl(server, "app.txt"));
                head.Headers.TryAddWithoutValidation("Accept-Encoding", encoding);
                using var headResponse = await client.SendAsync(head);
                Assert.Equal(HttpStatusCode.OK, headResponse.StatusCode);
                AssertHttpCache(headResponse, expected, mode != StaticFilesHttpCacheMode.NoStore);
                Assert.Empty(await headResponse.Content.ReadAsByteArrayAsync());

                using var conditional = new HttpRequestMessage(HttpMethod.Get, StaticUrl(server, "app.txt"));
                conditional.Headers.TryAddWithoutValidation("Accept-Encoding", encoding);
                conditional.Headers.TryAddWithoutValidation("If-None-Match", "*");
                using var conditionalResponse = await client.SendAsync(conditional);
                Assert.Equal(mode == StaticFilesHttpCacheMode.NoStore ? HttpStatusCode.OK : HttpStatusCode.NotModified, conditionalResponse.StatusCode);
                AssertHttpCache(conditionalResponse, expected, mode != StaticFilesHttpCacheMode.NoStore);
            });
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task HttpCache_NoStore_Ignores_Matching_Validators(bool memory, bool automatic) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = memory;
                options.MemoryCache.Timeout = memory ? TimeSpan.FromMinutes(1) : null;
                if (automatic) {
                    options.Authorize = _ => AuthorizeResult.Allowed;
                }
                else {
                    options.HttpCache.Mode = StaticFilesHttpCacheMode.NoStore;
                }
            }, async (server, client, path) => {
                FileInfo file = new(Path.Combine(path, "app.txt"));
                string etag = FormattableString.Invariant($"W/\"{file.Length}-{file.LastWriteTimeUtc.Ticks}\"");
                string modified = file.LastWriteTimeUtc.ToString("r", CultureInfo.InvariantCulture);
                foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Head }) {
                    foreach (string condition in new[] { "etag", "date", "both" }) {
                        using var request = new HttpRequestMessage(method, StaticUrl(server, "app.txt"));
                        if (condition != "date") {
                            request.Headers.TryAddWithoutValidation("If-None-Match", etag);
                        }
                        if (condition != "etag") {
                            request.Headers.TryAddWithoutValidation("If-Modified-Since", modified);
                        }
                        using var response = await client.SendAsync(request);
                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        AssertHttpCache(response, "no-store", validators: false);
                    }
                }
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task HttpCache_Conditional_Priority_And_304_Work_On_Cold_And_Warm_Cache(bool warm) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = true;
                options.MemoryCache.Timeout = TimeSpan.FromMinutes(1);
                options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
                options.HttpCache.MaxAge = TimeSpan.FromSeconds(300);
            }, async (server, client, path) => {
                if (warm) {
                    using var initial = await client.GetAsync(StaticUrl(server, "app.txt"));
                    Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
                }
                FileInfo file = new(Path.Combine(path, "app.txt"));
                string etag = FormattableString.Invariant($"W/\"{file.Length}-{file.LastWriteTimeUtc.Ticks}\"");
                string modified = file.LastWriteTimeUtc.ToString("r", CultureInfo.InvariantCulture);

                // 304 does not populate a cold memory cache: these exercise both cold and warm paths.
                foreach (string condition in new[] { "etag", "date" }) {
                    using var request = new HttpRequestMessage(HttpMethod.Get, StaticUrl(server, "app.txt"));
                    request.Headers.TryAddWithoutValidation(condition == "etag" ? "If-None-Match" : "If-Modified-Since", condition == "etag" ? etag : modified);
                    using var response = await client.SendAsync(request);
                    Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
                    AssertHttpCache(response, "public, max-age=300", validators: true);
                    Assert.Empty(await response.Content.ReadAsByteArrayAsync());
                }

                using var mismatch = new HttpRequestMessage(HttpMethod.Get, StaticUrl(server, "app.txt"));
                mismatch.Headers.TryAddWithoutValidation("If-None-Match", "W/\"another-version\"");
                mismatch.Headers.TryAddWithoutValidation("If-Modified-Since", modified);
                using var mismatchResponse = await client.SendAsync(mismatch);
                Assert.Equal(HttpStatusCode.OK, mismatchResponse.StatusCode);
                Assert.Equal(HttpCacheTestContent, await mismatchResponse.Content.ReadAsStringAsync());
            });
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task HttpCache_Preserves_Policy_On_Existing_File_Range_Path(bool memory, bool noStore) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = memory;
                options.MemoryCache.Timeout = memory ? TimeSpan.FromMinutes(1) : null;
                options.StreamFilesAboveBytes = 1; // Keep this on the existing file-based Range implementation.
                options.CompressedDiskCache = true;
                options.HttpCache.Mode = noStore ? StaticFilesHttpCacheMode.NoStore : StaticFilesHttpCacheMode.MaxAge;
                options.HttpCache.MaxAge = noStore ? null : TimeSpan.FromMinutes(5);
            }, async (server, client, _) => {
                using var request = new HttpRequestMessage(HttpMethod.Get, StaticUrl(server, "app.txt"));
                request.Headers.Range = new RangeHeaderValue(0, 9);
                request.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
                AssertHttpCache(response, noStore ? "no-store" : "public, max-age=300", validators: !noStore);
                Assert.Equal(HttpCacheTestContent[..10], await response.Content.ReadAsStringAsync());
                Assert.Empty(response.Content.Headers.ContentEncoding);
                Assert.Equal(0L, response.Content.Headers.ContentRange!.From);
                Assert.Equal(9L, response.Content.Headers.ContentRange.To);
            });
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task HttpCache_AutoIndex_Has_An_Independent_Policy(bool authorize, bool memory) {
            await WithHttpCacheServerAsync(options => {
                options.AutoIndex = true;
                options.MemoryCache.Enabled = memory;
                options.MemoryCache.Timeout = memory ? TimeSpan.FromMinutes(1) : null;
                if (authorize) {
                    options.Authorize = _ => AuthorizeResult.Allowed;
                }
                options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
                options.HttpCache.Scope = StaticFilesHttpCacheScope.Public;
                options.HttpCache.MaxAge = TimeSpan.FromDays(1);
            }, async (server, client, _) => {
                // Repeat GET to exercise cached listings, then HEAD.
                foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Get, HttpMethod.Head }) {
                    using var request = new HttpRequestMessage(method, StaticUrl(server, ""));
                    request.Headers.TryAddWithoutValidation("If-None-Match", "*");
                    using var response = await client.SendAsync(request);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.Equal(authorize ? "no-store" : "no-cache", response.Headers.GetValues("Cache-Control").Single());
                    Assert.Null(response.Headers.ETag);
                    Assert.Equal(!authorize, response.Content.Headers.Contains("Last-Modified"));
                }
            });
        }

        [Theory]
        [InlineData(0L)]
        [InlineData(2147483648L)]
        public async Task HttpCache_MaxAge_Uses_Whole_Int64_Seconds(long seconds) {
            await WithHttpCacheServerAsync(options => {
                options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
                options.HttpCache.MaxAge = TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond);
            }, async (server, client, _) => {
                using var response = await client.GetAsync(StaticUrl(server, "app.txt"));
                AssertHttpCache(response, "public, max-age=" + seconds.ToString(CultureInfo.InvariantCulture), validators: true);
            });
        }

        [Fact]
        public async Task HttpCache_Policy_Is_Snapshotted_At_Installation() {
            StaticFilesHttpCacheOptions policy = new() {
                Mode = StaticFilesHttpCacheMode.MaxAge,
                MaxAge = TimeSpan.FromSeconds(300)
            };
            await WithHttpCacheServerAsync(options => options.HttpCache = policy, async (server, client, _) => {
                policy.Mode = StaticFilesHttpCacheMode.NoStore;
                policy.MaxAge = null;
                using var response = await client.GetAsync(StaticUrl(server, "app.txt"));
                AssertHttpCache(response, "public, max-age=300", validators: true);
            });
        }

        [Theory]
        [InlineData("null")]
        [InlineData("mode")]
        [InlineData("scope")]
        [InlineData("missing-age")]
        [InlineData("negative-age")]
        [InlineData("fractional-age")]
        [InlineData("auto-age")]
        [InlineData("no-cache-age")]
        [InlineData("no-store-age")]
        public void HttpCache_Invalid_Configuration_Is_Rejected_At_Installation(string invalid) {
            var server = new SimpleWServer(IPAddress.Loopback, 0);
            Assert.ThrowsAny<ArgumentException>(() => server.UseStaticFilesModule(options => {
                options.Path = AppContext.BaseDirectory;
                switch (invalid) {
                    case "null": options.HttpCache = null!; break;
                    case "mode": options.HttpCache.Mode = (StaticFilesHttpCacheMode)99; break;
                    case "scope": options.HttpCache.Scope = (StaticFilesHttpCacheScope)99; break;
                    case "missing-age": options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge; break;
                    case "negative-age":
                        options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
                        options.HttpCache.MaxAge = TimeSpan.FromSeconds(-1);
                        break;
                    case "fractional-age":
                        options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
                        options.HttpCache.MaxAge = TimeSpan.FromTicks(1);
                        break;
                    default:
                        options.HttpCache.Mode = invalid == "auto-age" ? StaticFilesHttpCacheMode.Auto
                            : invalid == "no-cache-age" ? StaticFilesHttpCacheMode.NoCache : StaticFilesHttpCacheMode.NoStore;
                        options.HttpCache.MaxAge = TimeSpan.Zero;
                        break;
                }
            }));
        }

        private static readonly string HttpCacheTestContent = "static cache policy:" + new string('a', 8192);

        private static void AssertHttpCache(HttpResponseMessage response, string expected, bool validators) {
            // Avoid the typed parser: it rejects max-age values beyond Int32.MaxValue.
            // These policies contain only unquoted directives; compare all of them regardless of order.
            string actual = Assert.Single(response.Headers.NonValidated["Cache-Control"]);
            Assert.Equal(
                expected.Split(',', StringSplitOptions.TrimEntries).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                actual.Split(',', StringSplitOptions.TrimEntries).OrderBy(value => value, StringComparer.Ordinal).ToArray());
            Assert.Equal(validators, response.Headers.Contains("ETag"));
            Assert.Equal(validators, response.Content.Headers.Contains("Last-Modified"));
        }

        private static async Task WithHttpCacheServerAsync(Action<StaticFilesOptions> configure, Func<SimpleWServer, HttpClient, string, Task> check) {
            string path = CreateStaticFilesTestDirectory(nameof(WithHttpCacheServerAsync));
            var server = new SimpleWServer(IPAddress.Loopback, 0);
            bool started = false;
            try {
                File.WriteAllBytes(Path.Combine(path, "app.txt"), Encoding.UTF8.GetBytes(HttpCacheTestContent));
                server.UseStaticFilesModule(options => {
                    options.Path = path;
                    options.Prefix = "/files";
                    configure(options);
                });
                await server.StartAsync();
                started = true;
                using var client = CreateRawClient();
                await check(server, client, path);
            }
            finally {
                await StopIfStartedAsync(server, started);
                TryDeleteDirectory(path);
            }
        }
    }
}

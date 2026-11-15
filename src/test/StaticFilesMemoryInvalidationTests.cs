using System.Diagnostics;
using System.Net;
using System.Text;
using Xunit;

namespace test {

    public partial class StaticFilesModuleTests {

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task Disabled_MemoryCache_Does_Not_Cache_Content_Despite_Invalidation_Settings(bool watch, bool timeout) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = false;
                options.MemoryCache.WatchForChanges = watch;
                options.MemoryCache.Timeout = timeout ? TimeSpan.FromDays(1) : null;
                options.AutoIndex = true;
            }, async (server, client, path) => {
                using var initial = await client.GetAsync(StaticUrl(server, "app.txt"));
                Assert.Equal(HttpCacheTestContent, await initial.Content.ReadAsStringAsync());
                using var initialIndex = await client.GetAsync(StaticUrl(server, ""));
                Assert.DoesNotContain("added.css", await initialIndex.Content.ReadAsStringAsync());

                File.WriteAllText(Path.Combine(path, "app.txt"), "updated without caching");
                File.WriteAllText(Path.Combine(path, "added.css"), "body {}");
                using var updated = await client.GetAsync(StaticUrl(server, "app.txt"));
                Assert.Equal("updated without caching", await updated.Content.ReadAsStringAsync());
                using var updatedIndex = await client.GetAsync(StaticUrl(server, ""));
                Assert.Contains("added.css", await updatedIndex.Content.ReadAsStringAsync());
            });
        }

        [Theory]
        [InlineData("identity")]
        [InlineData("gzip")]
        [InlineData("br")]
        public async Task Enabled_MemoryCache_Without_Invalidation_Keeps_Original_Content(string encoding) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = true;
                // Both defaults intentionally left unset: no watcher and no expiration.
            }, async (server, client, path) => {
                using var initial = await GetWithAcceptEncodingAsync(client, StaticUrl(server, "app.txt"), encoding);
                Assert.Equal(HttpCacheTestContent, await ReadDecodedContentAsync(initial));
                File.WriteAllText(Path.Combine(path, "app.txt"), "new source that must not invalidate the cache");

                // Leave time for an accidentally enabled watcher to deliver its notifications.
                await Task.Delay(150);
                for (int attempt = 0; attempt < 2; attempt++) {
                    using var cached = await GetWithAcceptEncodingAsync(client, StaticUrl(server, "app.txt"), encoding);
                    Assert.Equal(HttpCacheTestContent, await ReadDecodedContentAsync(cached));
                    if (encoding != "identity") {
                        Assert.Contains(encoding, cached.Content.Headers.ContentEncoding);
                    }
                }
            });
        }

        [Theory]
        [InlineData(true, false, "app.txt", "identity")]
        [InlineData(true, false, "nested/styles.css", "gzip")]
        [InlineData(true, false, "nested/script.js", "br")]
        [InlineData(false, true, "app.txt", "identity")]
        [InlineData(false, true, "nested/styles.css", "gzip")]
        [InlineData(true, true, "nested/script.js", "br")]
        public async Task MemoryCache_Invalidates_By_Watcher_Or_Timeout(bool watch, bool timeout, string fileName, string encoding) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = true;
                options.MemoryCache.WatchForChanges = watch;
                // With both mechanisms, the long timeout makes the test depend on watcher invalidation.
                options.MemoryCache.Timeout = timeout
                    ? (watch ? TimeSpan.FromHours(1) : TimeSpan.FromMilliseconds(250))
                    : null;
                string filePath = Path.Combine(options.Path, fileName);
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                File.WriteAllBytes(filePath, Encoding.UTF8.GetBytes(HttpCacheTestContent));
            }, async (server, client, path) => {
                using var initial = await GetWithAcceptEncodingAsync(client, StaticUrl(server, fileName), encoding);
                Assert.Equal(HttpCacheTestContent, await ReadDecodedContentAsync(initial));
                string updated = "updated:" + new string('b', 8192);
                File.WriteAllBytes(Path.Combine(path, fileName), Encoding.UTF8.GetBytes(updated));
                await WaitForStaticContentAsync(client, StaticUrl(server, fileName), encoding, text => text == updated);
            });
        }

        [Theory]
        [InlineData("app.txt", "identity")]
        [InlineData("app.txt", "gzip")]
        [InlineData("app.txt", "br")]
        [InlineData("deep/", "identity")]
        [InlineData("listing/", "identity")]
        public async Task Watcher_Invalidates_Directory_Descendants_On_Rename(string relativeUrl, string encoding) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = true;
                options.MemoryCache.WatchForChanges = true;
                options.MemoryCache.Timeout = null;
                options.AutoIndex = true;
                Directory.CreateDirectory(Path.Combine(options.Path, "before", "deep"));
                Directory.CreateDirectory(Path.Combine(options.Path, "before", "listing"));
                File.WriteAllText(Path.Combine(options.Path, "before", "app.txt"), HttpCacheTestContent);
                File.WriteAllText(Path.Combine(options.Path, "before", "deep", "index.html"), HttpCacheTestContent);
                File.WriteAllText(Path.Combine(options.Path, "before", "listing", "item.txt"), HttpCacheTestContent);
            }, async (server, client, path) => {
                string oldUrl = StaticUrl(server, "before/" + relativeUrl);
                string newUrl = StaticUrl(server, "after/" + relativeUrl);
                using var initial = await GetWithAcceptEncodingAsync(client, oldUrl, encoding);
                Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
                string original = await ReadDecodedContentAsync(initial);
                Assert.Contains(relativeUrl == "listing/" ? "item.txt" : HttpCacheTestContent, original);
                if (encoding != "identity") {
                    Assert.Contains(encoding, initial.Content.Headers.ContentEncoding);
                }

                // Also cache the missing destination: the rename must invalidate both subtrees.
                using var missing = await client.GetAsync(newUrl);
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
                await MoveDirectoryWithTransientLockRetryAsync(Path.Combine(path, "before"), Path.Combine(path, "after"));

                Stopwatch elapsed = Stopwatch.StartNew();
                do {
                    using var oldResponse = await GetWithAcceptEncodingAsync(client, oldUrl, encoding);
                    using var newResponse = await GetWithAcceptEncodingAsync(client, newUrl, encoding);
                    if (oldResponse.StatusCode == HttpStatusCode.NotFound && newResponse.StatusCode == HttpStatusCode.OK) {
                        string updated = await ReadDecodedContentAsync(newResponse);
                        if (relativeUrl == "listing/") {
                            Assert.Contains("/after/listing/item.txt", updated);
                            Assert.DoesNotContain("/before/", updated);
                        }
                        else {
                            Assert.Equal(original, updated);
                        }
                        return;
                    }
                    await Task.Delay(25);
                } while (elapsed.Elapsed < TimeSpan.FromSeconds(5));

                Assert.Fail("The watcher did not invalidate the renamed directory's old and new descendants.");
            });
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task AutoIndex_Uses_The_Configured_Memory_Invalidation(bool watch, bool timeout) {
            await WithHttpCacheServerAsync(options => {
                options.AutoIndex = true;
                options.MemoryCache.Enabled = true;
                options.MemoryCache.WatchForChanges = watch;
                options.MemoryCache.Timeout = timeout
                    ? (watch ? TimeSpan.FromHours(1) : TimeSpan.FromMilliseconds(250))
                    : null;
            }, async (server, client, path) => {
                using var initial = await client.GetAsync(StaticUrl(server, ""));
                string original = await initial.Content.ReadAsStringAsync();
                Assert.DoesNotContain("added.css", original);
                File.WriteAllText(Path.Combine(path, "added.css"), "body {}");

                if (watch || timeout) {
                    await WaitForStaticContentAsync(client, StaticUrl(server, ""), "identity", text => text.Contains("added.css", StringComparison.Ordinal));
                }
                else {
                    await Task.Delay(150);
                    using var cached = await client.GetAsync(StaticUrl(server, ""));
                    Assert.Equal(original, await cached.Content.ReadAsStringAsync());
                }
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task MemoryCache_Without_Expiration_Still_Evicts_For_Capacity(bool byteLimit) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = true;
                options.MemoryCache.MaxEntries = byteLimit ? null : 1;
                options.MemoryCache.MaxTotalBytes = byteLimit ? Encoding.UTF8.GetByteCount(HttpCacheTestContent) : null;
                File.WriteAllBytes(Path.Combine(options.Path, "other.txt"), Encoding.UTF8.GetBytes(HttpCacheTestContent));
            }, async (server, client, path) => {
                using var initial = await client.GetAsync(StaticUrl(server, "app.txt"));
                Assert.Equal(HttpCacheTestContent, await initial.Content.ReadAsStringAsync());
                File.WriteAllText(Path.Combine(path, "app.txt"), "updated after eviction");
                using var cached = await client.GetAsync(StaticUrl(server, "app.txt"));
                Assert.Equal(HttpCacheTestContent, await cached.Content.ReadAsStringAsync());

                // Only the first file can be evicted to make room for this second file.
                using var other = await client.GetAsync(StaticUrl(server, "other.txt"));
                Assert.Equal(HttpCacheTestContent, await other.Content.ReadAsStringAsync());
                using var reloaded = await client.GetAsync(StaticUrl(server, "app.txt"));
                Assert.Equal("updated after eviction", await reloaded.Content.ReadAsStringAsync());
            });
        }

        private static async Task MoveDirectoryWithTransientLockRetryAsync(string source, string destination) {
            // Windows can briefly deny a rename while a filesystem handle is being
            // released. Retry only access/sharing/lock violations, and let persistent
            // failures escape. The watcher assertion's timeout starts after this move.
            Stopwatch elapsed = Stopwatch.StartNew();
            while (true) {
                try {
                    Directory.Move(source, destination);
                    return;
                }
                catch (IOException ex) when (OperatingSystem.IsWindows()
                    && (ex.HResult & 0xFFFF) is 5 or 32 or 33
                    && elapsed.Elapsed < TimeSpan.FromSeconds(2)) {
                    await Task.Delay(25);
                }
            }
        }

        private static async Task WaitForStaticContentAsync(HttpClient client, string url, string encoding, Func<string, bool> matches) {
            Stopwatch elapsed = Stopwatch.StartNew();
            string latest = string.Empty;
            do {
                using var response = await GetWithAcceptEncodingAsync(client, url, encoding);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                latest = await ReadDecodedContentAsync(response);
                if (matches(latest)) {
                    return;
                }
                await Task.Delay(25);
            } while (elapsed.Elapsed < TimeSpan.FromSeconds(5));
            Assert.True(matches(latest), "The cached content was not invalidated within five seconds.");
        }
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using SimpleW.Modules;
using Xunit;
using StaticFilesOptions = SimpleW.Modules.StaticFilesModuleExtension.StaticFilesOptions;

namespace test {

    public partial class StaticFilesModuleTests {

        [Theory]
        [InlineData(-1, false)]
        [InlineData(0, false)]
        [InlineData(1, false)]
        [InlineData(-1, true)]
        [InlineData(0, true)]
        [InlineData(1, true)]
        public async Task Streaming_Threshold_Is_Strict_And_Independent_Of_Memory_Caching(int thresholdOffset, bool memory) {
            long threshold = Encoding.UTF8.GetByteCount(HttpCacheTestContent) + thresholdOffset;
            bool streamed = thresholdOffset < 0;
            await WithHttpCacheServerAsync(options => {
                options.StreamFilesAboveBytes = threshold;
                options.MemoryCache.Enabled = memory;
                options.MemoryCache.Timeout = memory ? TimeSpan.FromMinutes(1) : null;
                options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
                options.HttpCache.MaxAge = TimeSpan.FromMinutes(5);
            }, async (server, client, path) => {
                for (int attempt = 0; attempt < 2; attempt++) {
                    using var response = await client.GetAsync(StaticUrl(server, "app.txt"));
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.Contains("bytes", response.Headers.AcceptRanges);
                    Assert.Equal(HttpCacheTestContent, await response.Content.ReadAsStringAsync());
                    AssertHttpCache(response, "public, max-age=300", validators: true);
                }
                {
                    // Byte ranges work for streamed files and buffered or cached bodies alike.
                    using var request = new HttpRequestMessage(HttpMethod.Get, StaticUrl(server, "app.txt"));
                    request.Headers.Range = new RangeHeaderValue(0, 9);
                    using var response = await client.SendAsync(request);
                    Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
                    Assert.Equal(HttpCacheTestContent[..10], await response.Content.ReadAsStringAsync());
                }
                // Observe storage independently of HTTP headers: streamed files must not enter RAM cache.
                string updated = "updated:" + HttpCacheTestContent;
                File.WriteAllText(Path.Combine(path, "app.txt"), updated);
                using var afterChange = await client.GetAsync(StaticUrl(server, "app.txt"));
                Assert.Equal(memory && !streamed ? HttpCacheTestContent : updated, await afterChange.Content.ReadAsStringAsync());
            });
        }

        [Theory]
        [InlineData(false, "gzip")]
        [InlineData(true, "gzip")]
        [InlineData(false, "br")]
        [InlineData(true, "br")]
#if NET11_0_OR_GREATER
        [InlineData(false, "zstd")]
        [InlineData(true, "zstd")]
#endif
        public async Task Large_Source_Keeps_Small_Compressed_Disk_Variants_Streamed(bool memory, string encoding) {
            const long threshold = 512;
            await WithHttpCacheServerAsync(options => {
                options.StreamFilesAboveBytes = threshold;
                options.MemoryCache.Enabled = memory;
                options.MemoryCache.Timeout = memory ? TimeSpan.FromMinutes(1) : null;
                options.CompressedDiskCache = true;
            }, async (server, client, path) => {
                for (int attempt = 0; attempt < 2; attempt++) {
                    using var response = await GetWithAcceptEncodingAsync(client, StaticUrl(server, "app.txt"), encoding);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.Contains(encoding, response.Content.Headers.ContentEncoding);
                    Assert.Contains("bytes", response.Headers.AcceptRanges);
                    Assert.Equal(HttpCacheTestContent, await ReadDecodedContentAsync(response));
                    AssertHttpCache(response, "no-cache", validators: true);
                }

                var source = new FileInfo(Path.Combine(path, "app.txt"));
                var compressed = new FileInfo(source.FullName + (encoding == "zstd" ? ".zst" : encoding == "br" ? ".br" : ".gz"));
                Assert.True(source.Length > threshold);
                Assert.True(compressed.Exists);
                Assert.True(compressed.Length <= threshold);
            });
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task Null_Streaming_Threshold_Allows_Buffering(bool memory, bool compressedDisk) {
            await WithHttpCacheServerAsync(options => {
                options.StreamFilesAboveBytes = null;
                options.MemoryCache.Enabled = memory;
                options.MemoryCache.Timeout = memory ? TimeSpan.FromMinutes(1) : null;
                options.CompressedDiskCache = compressedDisk;
            }, async (server, client, _) => {
                using var response = await GetWithAcceptEncodingAsync(client, StaticUrl(server, "app.txt"), compressedDisk ? "gzip" : "identity");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Contains("bytes", response.Headers.AcceptRanges);
                Assert.Equal(HttpCacheTestContent, await ReadDecodedContentAsync(response));
                if (compressedDisk) {
                    Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
                }
            });
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task Zero_Streaming_Threshold_Streams_Only_Nonempty_Files(bool memory, bool empty) {
            await WithHttpCacheServerAsync(options => {
                options.StreamFilesAboveBytes = 0;
                options.MemoryCache.Enabled = memory;
                options.MemoryCache.Timeout = memory ? TimeSpan.FromMinutes(1) : null;
                if (empty) {
                    File.WriteAllBytes(Path.Combine(options.Path, "app.txt"), Array.Empty<byte>());
                }
            }, async (server, client, _) => {
                using var response = await client.GetAsync(StaticUrl(server, "app.txt"));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Contains("bytes", response.Headers.AcceptRanges);
                Assert.Equal(empty ? "" : HttpCacheTestContent, await response.Content.ReadAsStringAsync());
            });
        }

        [Fact]
        public void MemoryCache_Group_Preserves_Defaults_And_Normalization() {
            var options = new StaticFilesOptions { Path = AppContext.BaseDirectory };
            Assert.False(options.MemoryCache.Enabled);
            Assert.False(options.MemoryCache.WatchForChanges);
            Assert.Null(options.MemoryCache.Timeout);
            Assert.Equal(256L * 1024 * 1024, options.MemoryCache.MaxTotalBytes);
            Assert.Equal(10_000, options.MemoryCache.MaxEntries);
            Assert.Equal(4L * 1024 * 1024, options.StreamFilesAboveBytes);

            options.MemoryCache.MaxTotalBytes = 0;
            options.MemoryCache.MaxEntries = -1;
            options.StreamFilesAboveBytes = 0;
            options.ValidateAndNormalize();
            Assert.Null(options.MemoryCache.Timeout);
            Assert.Null(options.MemoryCache.MaxTotalBytes);
            Assert.Null(options.MemoryCache.MaxEntries);
            Assert.Equal(0L, options.StreamFilesAboveBytes);
        }

        [Theory]
        [InlineData("null-cache")]
        [InlineData("negative-threshold")]
        public void MemoryCache_And_Streaming_Invalid_Options_Are_Rejected(string invalid) {
            var options = new StaticFilesOptions { Path = AppContext.BaseDirectory };
            switch (invalid) {
                case "null-cache": options.MemoryCache = null!; break;
                case "negative-threshold": options.StreamFilesAboveBytes = -1; break;
            }
            Assert.ThrowsAny<ArgumentException>(() => options.ValidateAndNormalize());
        }

        [Theory]
        [InlineData(false, 0)]
        [InlineData(false, -1)]
        [InlineData(true, 0)]
        [InlineData(true, -1)]
        public void MemoryCache_Rejects_Nonpositive_Timeout_Even_When_Disabled(bool enabled, int seconds) {
            var options = new StaticFilesOptions { Path = AppContext.BaseDirectory };
            options.MemoryCache.Enabled = enabled;
            options.MemoryCache.Timeout = TimeSpan.FromSeconds(seconds);
            Assert.Throws<ArgumentOutOfRangeException>(() => options.ValidateAndNormalize());
        }
    }
}

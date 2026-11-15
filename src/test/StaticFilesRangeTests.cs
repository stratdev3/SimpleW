using System.Net;
using Xunit;

namespace test {

    public partial class StaticFilesModuleTests {

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Static_Directory_Listings_Do_Not_Enable_Ranges(bool memory) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = memory;
                options.AutoIndex = true;
            }, async (server, client, _) => {
                using var file = await client.GetAsync(StaticUrl(server, "app.txt"));
                Assert.Contains("bytes", file.Headers.AcceptRanges);
                using var full = await client.GetAsync(StaticUrl(server, ""));
                string listing = await full.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.OK, full.StatusCode);
                Assert.Empty(full.Headers.AcceptRanges);
                for (int attempt = 0; attempt < 2; attempt++) {
                    using var request = new HttpRequestMessage(HttpMethod.Get, StaticUrl(server, ""));
                    request.Headers.TryAddWithoutValidation("Range", "bytes=0-9");
                    using var response = await client.SendAsync(request);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.Empty(response.Headers.AcceptRanges);
                    Assert.Null(response.Content.Headers.ContentRange);
                    Assert.Equal(listing, await response.Content.ReadAsStringAsync());
                }
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Empty_Static_Files_Still_Enable_Ranges(bool memory) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = memory;
                options.StreamFilesAboveBytes = null;
                File.WriteAllBytes(Path.Combine(options.Path, "app.txt"), Array.Empty<byte>());
            }, async (server, client, _) => {
                using var full = await client.GetAsync(StaticUrl(server, "app.txt"));
                Assert.Contains("bytes", full.Headers.AcceptRanges);
                using var request = new HttpRequestMessage(HttpMethod.Get, StaticUrl(server, "app.txt"));
                request.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
                Assert.Equal("bytes */0", response.Content.Headers.ContentRange?.ToString());
            });
        }

        [Theory]
        [InlineData(false, false, "gzip")]
        [InlineData(true, false, "gzip")]
        [InlineData(false, true, "br")]
        [InlineData(true, true, "br")]
#if NET11_0_OR_GREATER
        [InlineData(true, false, "zstd")]
        [InlineData(false, true, "zstd")]
#endif
        public async Task Static_Ranges_Use_Original_Bytes_On_Cold_And_Warm_Caches(bool memory, bool diskCompression, string encoding) {
            await WithHttpCacheServerAsync(options => {
                options.MemoryCache.Enabled = memory;
                options.StreamFilesAboveBytes = null;
                options.CompressedDiskCache = diskCompression;
            }, async (server, client, path) => {
                // Range on a cold cache, then warm compressed variants before requesting another range.
                for (int attempt = 0; attempt < 2; attempt++) {
                    using var request = new HttpRequestMessage(HttpMethod.Get, StaticUrl(server, "app.txt"));
                    request.Headers.TryAddWithoutValidation("Range", "bytes=5-1004");
                    request.Headers.TryAddWithoutValidation("Accept-Encoding", encoding);
                    using var partial = await client.SendAsync(request);
                    Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
                    Assert.Empty(partial.Content.Headers.ContentEncoding);
                    Assert.Equal(HttpCacheTestContent.Substring(5, 1000), await partial.Content.ReadAsStringAsync());
                    Assert.Equal($"bytes 5-1004/{HttpCacheTestContent.Length}", partial.Content.Headers.ContentRange?.ToString());

                    using var full = await GetWithAcceptEncodingAsync(client, StaticUrl(server, "app.txt"), encoding);
                    Assert.Contains(encoding, full.Content.Headers.ContentEncoding);
                    Assert.Equal(HttpCacheTestContent, await ReadDecodedContentAsync(full));
                }

                if (memory) {
                    // With no invalidation configured, a partial response must use the same cached version as a full GET.
                    File.WriteAllText(Path.Combine(path, "app.txt"), "new disk version");
                    using var request = new HttpRequestMessage(HttpMethod.Get, StaticUrl(server, "app.txt"));
                    request.Headers.TryAddWithoutValidation("Range", "bytes=0-9");
                    using var partial = await client.SendAsync(request);
                    Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
                    Assert.Equal(HttpCacheTestContent[..10], await partial.Content.ReadAsStringAsync());
                }
            });
        }
    }
}

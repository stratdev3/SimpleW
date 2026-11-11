using System.Buffers;
using System.Net;
using System.Text;
using SimpleW;
using Xunit;

namespace test {

    public class ResponseRangeTests {

        private const string Content = "0123456789abcdefghijklmnopqrstuvwxyz";

        [Theory]
        [InlineData("array")]
        [InlineData("segment")]
        [InlineData("memory")]
        [InlineData("owner")]
        [InlineData("text")]
        [InlineData("html")]
        [InlineData("json")]
        [InlineData("empty")]
        public async Task Memory_Bodies_Ignore_Ranges_And_Do_Not_Advertise_Them_By_Default(string kind) {
            await WithServerAsync(response => {
                byte[] padded = Encoding.UTF8.GetBytes("prefix" + Content + "suffix");
                return kind switch {
                    "array" => response.Body(Encoding.UTF8.GetBytes(Content)),
                    "segment" => response.Body(new ArraySegment<byte>(padded, 6, Content.Length)),
                    "memory" => response.Body(new TestMemory(Content).Memory),
                    "owner" => SetOwnedBody(response),
                    "text" => response.Text(Content),
                    "html" => response.Html(Content),
                    "json" => response.Json(new { value = Content }),
                    _ => response.Body(Array.Empty<byte>())
                };
            }, async client => {
                using var full = await client.GetAsync("");
                byte[] expected = await full.Content.ReadAsByteArrayAsync();
                Assert.Equal(HttpStatusCode.OK, full.StatusCode);
                Assert.Empty(full.Headers.AcceptRanges);
                foreach (string range in new[] { "bytes=0-9", "bytes=99999-", "invalid" }) {
                    using var request = Request(range);
                    using var response = await client.SendAsync(request);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    Assert.Empty(response.Headers.AcceptRanges);
                    Assert.Null(response.Content.Headers.ContentRange);
                    Assert.Equal((long)expected.Length, response.Content.Headers.ContentLength);
                    Assert.Equal(expected, await response.Content.ReadAsByteArrayAsync());
                }
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task EnableRanges_Works_Before_Or_After_Body_And_Is_Reset_For_The_Next_Request(bool beforeBody) {
            var responses = new List<HttpResponse>();
            await WithServerAsync(response => {
                responses.Add(response);
                bool enabled = responses.Count == 1;
                if (enabled && beforeBody) {
                    response.EnableRanges();
                }
                response.Text(Content);
                if (enabled && !beforeBody) {
                    response.EnableRanges();
                }
                return response;
            }, async client => {
                for (int attempt = 0; attempt < 2; attempt++) {
                    using var request = Request("bytes=0-9");
                    using var response = await client.SendAsync(request);
                    Assert.Equal(attempt == 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK, response.StatusCode);
                    Assert.Equal(attempt == 0, response.Headers.AcceptRanges.Contains("bytes"));
                    Assert.Equal(attempt == 0 ? $"bytes 0-9/{Content.Length}" : null, response.Content.Headers.ContentRange?.ToString());
                    Assert.Equal(attempt == 0 ? Content[..10] : Content, await response.Content.ReadAsStringAsync());
                }
                // Ensure this actually exercised Reset on a reused response, not a fresh connection.
                Assert.Same(responses[0], responses[1]);
            });
        }

        public static IEnumerable<object[]> BodyRanges() {
            foreach (string kind in new[] { "array", "segment", "memory", "owner", "text", "html", "json", "file" }) {
                foreach (string range in new[] { "bytes=0-9", "bytes=5-", "bytes=-7", "bytes=5-9999", "bytes=-9999" }) {
                    yield return new object[] { kind, range };
                }
            }
        }

        [Theory]
        [MemberData(nameof(BodyRanges))]
        public async Task Range_Slices_All_Body_Kinds_And_Preserves_Next_Response(string kind, string range) {
            string file = Path.Combine(Path.GetTempPath(), "simplew-range-" + Guid.NewGuid().ToString("N"));
            if (kind == "file") {
                await System.IO.File.WriteAllTextAsync(file, Content);
            }
            try {
                await WithServerAsync(response => {
                    if (kind != "file") {
                        response.EnableRanges();
                    }
                    byte[] padded = Encoding.UTF8.GetBytes("prefix" + Content + "suffix");
                    return kind switch {
                        "array" => response.Body(Encoding.UTF8.GetBytes(Content)),
                        "segment" => response.Body(new ArraySegment<byte>(padded, 6, Content.Length)),
                        "memory" => response.Body(new TestMemory(Content).Memory),
                        "owner" => SetOwnedBody(response),
                        "text" => response.Text(Content),
                        "html" => response.Html(Content),
                        "json" => response.Json(new { value = Content }),
                        _ => response.File(new FileInfo(file))
                    };
                }, async client => {
                    using var full = await client.GetAsync("");
                    byte[] original = await full.Content.ReadAsByteArrayAsync();
                    Assert.Contains("bytes", full.Headers.AcceptRanges);
                    int start = range.StartsWith("bytes=5-") ? 5 : range == "bytes=-7" ? original.Length - 7 : 0;
                    int length = range == "bytes=0-9" ? 10 : original.Length - start;
                    using var request = Request(range);
                    using var partial = await client.SendAsync(request);
                    Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
                    Assert.Equal($"bytes {start}-{start + length - 1}/{original.Length}", partial.Content.Headers.ContentRange?.ToString());
                    Assert.Equal((long)length, partial.Content.Headers.ContentLength);
                    Assert.Equal(original.AsSpan(start, length).ToArray(), await partial.Content.ReadAsByteArrayAsync());
                    using var next = await client.GetAsync("");
                    Assert.Equal(HttpStatusCode.OK, next.StatusCode);
                    Assert.Null(next.Content.Headers.ContentRange);
                    Assert.Equal(original, await next.Content.ReadAsByteArrayAsync());
                });
            }
            finally {
                if (kind == "file") {
                    System.IO.File.Delete(file);
                }
            }
        }

        [Theory]
        [InlineData("bytes=999-", 416)]
        [InlineData("bytes=999999999999999999999999-", 400)]
        [InlineData("bytes=-0", 400)]
        [InlineData("bytes=5-2", 400)]
        [InlineData("bytes=abc", 400)]
        [InlineData("items=0-9", 400)]
        [InlineData("bytes=0-1,4-5", 400)]
        public async Task Range_Handles_Invalid_Unsatisfied_And_Unsupported_Requests(string range, int status) {
            await WithServerAsync(response => response.Text(Content).EnableRanges().AddHeader("Content-Length", Content.Length.ToString()), async client => {
                using var request = Request(range);
                using var response = await client.SendAsync(request);
                Assert.Equal(status, (int)response.StatusCode);
                byte[] body = await response.Content.ReadAsByteArrayAsync();
                Assert.Equal((long)body.Length, response.Content.Headers.ContentLength);
                Assert.Equal(status == 416 ? $"bytes */{Content.Length}" : null, response.Content.Headers.ContentRange?.ToString());
            });
        }

        [Theory]
        [InlineData("HEAD", 200)]
        [InlineData("POST", 200)]
        [InlineData("GET", 302)]
        [InlineData("GET", 304)]
        [InlineData("GET", 404)]
        [InlineData("GET", 500)]
        public async Task Range_Is_Only_Applied_To_Get_200(string method, int status) {
            await WithServerAsync(response => response.Text(Content).EnableRanges().Status(status), async client => {
                using var request = Request("bytes=0-9", method);
                using var response = await client.SendAsync(request);
                Assert.Equal(status, (int)response.StatusCode);
                Assert.Null(response.Content.Headers.ContentRange);
                Assert.Equal(method == "HEAD" || status == 304 ? "" : Content, await response.Content.ReadAsStringAsync());
            });
        }

        [Fact]
        public async Task File_Range_Preserves_Existing_Head_Behavior() {
            string file = Path.Combine(Path.GetTempPath(), "simplew-range-" + Guid.NewGuid().ToString("N"));
            await System.IO.File.WriteAllTextAsync(file, Content);
            try {
                await WithServerAsync(response => response.File(new FileInfo(file)), async client => {
                    using var request = Request("bytes=0-9", "HEAD");
                    using var response = await client.SendAsync(request);
                    // Compatibility with the existing file implementation; changing HEAD is a separate task.
                    Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
                    Assert.Equal($"bytes 0-9/{Content.Length}", response.Content.Headers.ContentRange?.ToString());
                    Assert.Equal(10L, response.Content.Headers.ContentLength);
                    Assert.Empty(await response.Content.ReadAsByteArrayAsync());
                });
            }
            finally {
                System.IO.File.Delete(file);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Partial_Body_Is_Not_Automatically_Compressed_And_Replaces_Custom_Length(bool customLength) {
            string large = new string('a', 8192);
            await WithServerAsync(response => {
                response.Text(large).EnableRanges();
                return customLength ? response.AddHeader("Content-Length", large.Length.ToString()) : response;
            }, async client => {
                using var request = Request("bytes=100-1099");
                request.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, br");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
                Assert.Empty(response.Content.Headers.ContentEncoding);
                Assert.Equal(1000L, response.Content.Headers.ContentLength);
                Assert.Equal(large.Substring(100, 1000), await response.Content.ReadAsStringAsync());
            });
        }

        [Theory]
        [InlineData("bytes=1-3", 206)]
        [InlineData("bytes=999-", 416)]
        public async Task Preencoded_Body_Uses_Encoded_Offsets_And_Clears_Encoding_On_Error(string range, int status) {
            // Already-encoded bytes must be sliced as supplied, without decoding or recompressing.
            byte[] encoded = Encoding.ASCII.GetBytes("encoded-payload");
            await WithServerAsync(response => response.Body(encoded).EnableRanges().AddHeader("Content-Encoding", "gzip"), async client => {
                using var request = Request(range);
                using var response = await client.SendAsync(request);
                Assert.Equal(status, (int)response.StatusCode);
                if (status == 206) {
                    Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
                    Assert.Equal(encoded.AsSpan(1, 3).ToArray(), await response.Content.ReadAsByteArrayAsync());
                }
                else {
                    Assert.Empty(response.Content.Headers.ContentEncoding);
                    Assert.Equal("bytes */15", response.Content.Headers.ContentRange?.ToString());
                }
            });
        }

        [Theory]
        [InlineData("bytes=0-9", 206)]
        [InlineData("bytes=999-", 416)]
        public async Task Owned_Memory_Is_Disposed_After_Partial_And_Error_Responses(string range, int status) {
            var owner = new TestMemory(Content);
            await WithServerAsync(response => response.Body(owner.Memory, owner).EnableRanges(), async client => {
                using var request = Request(range);
                using var response = await client.SendAsync(request);
                Assert.Equal(status, (int)response.StatusCode);
            });
            Assert.Equal(1, owner.DisposeCount);
        }

        [Fact]
        public async Task Empty_Memory_Returns_Unsatisfied_Range() {
            await WithServerAsync(response => response.Body(Array.Empty<byte>()).EnableRanges(), async client => {
                using var request = Request("bytes=0-0");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
                Assert.Equal("bytes */0", response.Content.Headers.ContentRange?.ToString());
            });
        }

        private static HttpResponse SetOwnedBody(HttpResponse response) {
            var owner = new TestMemory(Content);
            return response.Body(owner.Memory, owner);
        }

        private static HttpRequestMessage Request(string range, string method = "GET") {
            var request = new HttpRequestMessage(new HttpMethod(method), "");
            request.Headers.TryAddWithoutValidation("Range", range);
            return request;
        }

        private static async Task WithServerAsync(Func<HttpResponse, HttpResponse> configure, Func<HttpClient, Task> check) {
            var server = new SimpleWServer(IPAddress.Loopback, 0);
            foreach (string method in new[] { "GET", "HEAD", "POST" }) {
                server.MapExecutor(method, "/", async (session, _) => await configure(session.Response).SendAsync());
            }
            await server.StartAsync();
            try {
                using var client = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None, AllowAutoRedirect = false }) {
                    BaseAddress = new Uri($"http://{server.Address}:{server.Port}/"),
                    Timeout = TimeSpan.FromSeconds(10)
                };
                await check(client);
            }
            finally {
                await server.StopAsync();
            }
        }

        private sealed class TestMemory(string content) : MemoryManager<byte> {
            private readonly byte[] _data = Encoding.UTF8.GetBytes(content);
            public int DisposeCount { get; private set; }
            public override Span<byte> GetSpan() => _data;
            public override MemoryHandle Pin(int elementIndex = 0) => _data.AsMemory(elementIndex).Pin();
            public override void Unpin() { }
            protected override void Dispose(bool disposing) => DisposeCount++;
        }
    }
}

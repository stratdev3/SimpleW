# StaticFilesModule


The `StaticFilesModule` serves static files and exposes options to adjust its behaviour and performance.


## Definition

```csharp
/// <summary>
/// Use Static Files Module
/// </summary>
/// <param name="server"></param>
/// <param name="configure"></param>
/// <returns></returns>
/// <exception cref="ArgumentException"></exception>
public static SimpleWServer UseStaticFilesModule(this SimpleWServer server, Action<StaticFilesOptions>? configure = null)
```

The options are the following

```csharp
/// <summary>
/// Path of the directory to Server
/// </summary>
public string Path { get; set; }
```

```csharp
/// <summary>
/// Url Prefix to call this module
/// </summary>
public string Prefix { get; set; } = "/";
```

```csharp
/// <summary>
/// Server-side memory cache options, independent of HTTP caching.
/// </summary>
public StaticFilesMemoryCacheOptions MemoryCache { get; set; } = new();
```

```csharp
/// <summary>
/// HTTP cache policy. Resolved and snapshotted when the module is installed.
/// </summary>
public StaticFilesHttpCacheOptions HttpCache { get; set; } = new();
```

```csharp
/// <summary>
/// If true, compressed gzip/Brotli variants (and Zstandard on NET11 or above) are generated next to the source file.
/// They are streamed when the source exceeds StreamFilesAboveBytes, otherwise buffered for the response.
/// ".br", ".gz" or ".zst" is appended to the original file name.
/// </summary>
public bool CompressedDiskCache { get; set; } = false;
```

```csharp
/// <summary>
/// Optional authorization callback. Return Allowed to continue, Challenge to request authentication, or Forbidden to deny.
/// </summary>
public Func<HttpSession, AuthorizeResult>? Authorize { get; set; }
```

```csharp
/// <summary>
/// Source files strictly larger than this size must be streamed and cannot enter the RAM cache.
/// Applies to compressed disk variants based on source size. Default: 4 MiB.
/// Null disables the threshold; zero streams all nonempty files. Negative values are rejected.
/// </summary>
public long? StreamFilesAboveBytes { get; set; } = 4 * 1024 * 1024;
```

```csharp
/// <summary>
/// If true, serves a minimal directory listing when no default document exists.
/// </summary>
public bool AutoIndex { get; set; } = false;
```

```csharp
/// <summary>
/// Default document for directory requests
/// </summary>
public string DefaultDocument { get; set; } = "index.html";
```

## Memory cache and streaming

`StaticFilesMemoryCacheOptions` is a public type in `SimpleW.Modules`. Configure its properties before installing the module:

| Property | Default | Meaning |
| --- | --- | --- |
| `MemoryCache.Enabled` | `false` | Explicitly enable the RAM content cache. Neither a timeout nor watching enables it implicitly. |
| `MemoryCache.WatchForChanges` | `false` | Invalidate entries on filesystem changes when the cache is enabled. Watches all file names and subdirectories. |
| `MemoryCache.Timeout` | `null` | Absolute lifetime from insertion. Null means no expiration; a specified duration must be strictly positive. |
| `MemoryCache.MaxTotalBytes` | 256 MiB | Total cached file bytes, including compressed variants. Null or nonpositive means unlimited. |
| `MemoryCache.MaxEntries` | 10,000 | Maximum cached file count. Null or nonpositive means unlimited. |

A null `MemoryCache` object is rejected. Zero and negative timeouts are rejected even when `Enabled` is false. The byte budget excludes temporary response buffers and auxiliary caches such as directory listings.

With `Enabled = false`, no file or listing content is retained in the RAM cache and no watcher starts, regardless of invalidation settings. With `Enabled = true`, the invalidation modes are:

| `WatchForChanges` | `Timeout` | Invalidation |
| --- | --- | --- |
| `false` | `null` | No automatic invalidation |
| `true` | `null` | Filesystem changes only |
| `false` | Positive duration | Expiration only |
| `true` | Positive duration | Filesystem change or expiration, whichever occurs first |

Timeouts are measured from insertion, not extended by reads. Without automatic invalidation, cached content can remain stale after source changes; file entries can still be evicted to satisfy capacity limits, and all cache contents are released when the module is disposed. Compressed RAM variants follow their source entry. Cached directory listings use the same activation, watching and expiration settings. The separate path-kind cache retains its five-second lifetime.

The watcher uses an internal `"*"` filter and includes subdirectories. If a requested watcher cannot start, its resources are released and module installation fails. There is no configurable watch filter.

`StreamFilesAboveBytes` belongs to the module's file delivery settings, not to `MemoryCache`. Above this threshold, a source file is streamed and never admitted to the RAM cache. Its compressed disk variants are also streamed even if their compressed size is below the threshold. Files at or below the threshold may be read into memory and retained only when caching is enabled and its budget permits it. With memory caching disabled, the buffer is temporary. Existing file-based Range requests continue to use streaming.

The default threshold is 4 MiB. `null` removes the size threshold, `0` streams every nonempty source file, and negative values are rejected. There is no separate per-file memory cache limit. This setting does not affect HTTP cache headers.

## HTTP cache policy

The public types `StaticFilesHttpCacheOptions`, `StaticFilesHttpCacheMode` and `StaticFilesHttpCacheScope` are in `SimpleW.Modules`.

| Property | Values | Default |
| --- | --- | --- |
| `HttpCache.Mode` | `Auto`, `NoStore`, `NoCache`, `MaxAge` | `Auto` |
| `HttpCache.Scope` | `Auto`, `Public`, `Private` | `Auto` |
| `HttpCache.MaxAge` | Nullable `TimeSpan`, in whole nonnegative seconds | `null` |

`Mode.Auto` resolves to `NoCache` without an `Authorize` callback, or `NoStore` when a callback is configured. This depends on the presence of the callback, not its result for a particular request. An explicit mode overrides this default.

| Resolved mode | `Cache-Control` | File validators |
| --- | --- | --- |
| `NoStore` | `no-store`; scope is ignored | No `ETag`, no `Last-Modified`, no conditional `304` |
| `NoCache` | `no-cache`, optionally preceded by `public, ` or `private, ` | `ETag` and `Last-Modified`; conditional `304` supported |
| `MaxAge` | `public, max-age=N` or `private, max-age=N` | `ETag` and `Last-Modified`; conditional `304` supported |

`Scope.Auto` resolves to `Private` when `Authorize` is configured. Otherwise, it resolves to `Public` for `MaxAge` and omits the scope for `NoCache`. An explicit `Public` scope allows shared HTTP caches, including when authorization is configured.

`MaxAge` is required only in `MaxAge` mode and rejected in all other modes. Zero is valid; negative durations and fractions of a second are rejected. Seconds are serialized as a 64-bit integer. A null `HttpCache` object and unknown enum values are rejected when the module is installed. Changing the options after installation does not change the resolved HTTP policy.

The policy applies to file responses from RAM, disk and compressed variants, including `HEAD`, `304` and supported partial responses. In `NoStore` mode, `If-None-Match` and `If-Modified-Since` are ignored. In the other modes, `If-None-Match` takes precedence whenever present, even if it does not match. The existing weak ETag uses file length and modification time, not a content hash.

Directory listings have a separate policy: always `no-cache` without `Authorize`, or `no-store` with `Authorize`, regardless of `HttpCache`. Listings do not emit ETags; protected listings also omit `Last-Modified`. Authorization failures and challenges retain their own response behavior.

HTTP `NoStore` does not disable server-side memory caching or compressed disk storage. Conversely, enabling memory caching does not enable HTTP freshness caching. The filesystem watcher invalidates server entries, not copies already held by browsers or shared caches.

## Example

```csharp
// serve statics files
server.ConfigureChallenge(session =>
    session.Response.Redirect("/auth/login").SendAsync());

server.UseStaticFilesModule(options => {
    options.Path = @"C:\www\";                      // serve your files located here
    options.Prefix = "/";                           // to "/" endpoint
    options.MemoryCache.Enabled = true;                     // enable cache
    options.MemoryCache.WatchForChanges = true;             // refresh cache on file change
    options.MemoryCache.Timeout = TimeSpan.FromDays(1);     // server RAM lifetime only
    options.StreamFilesAboveBytes = 4 * 1024 * 1024;        // stream larger source files; exclude them from RAM cache
    options.MemoryCache.MaxTotalBytes = 256 * 1024 * 1024;  // at most 256 MiB in memory
    options.MemoryCache.MaxEntries = 10_000;                // at most 10,000 cached files
    options.Authorize = session => session.Principal.IsAuthenticated
                                        ? AuthorizeResult.Allowed
                                        : AuthorizeResult.Challenge;
});
```

When `Authorize` returns `AuthorizeResult.Challenge`, the server-wide [`Challenge`](./simplewserver.md#configurechallenge) is invoked when configured and must send the response. Without it, the module responds with `403 Forbidden`. `Forbidden` and unknown enum values always return `403` without invoking the challenge. `Allowed` continues processing; an absent callback also allows access.

See more [examples](../guide/staticfiles.md).

The protected example above uses the default HTTP `no-store` policy while keeping server-side memory caching enabled. To explicitly allow private browser storage for five minutes, add:

```csharp
options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
options.HttpCache.Scope = StaticFilesHttpCacheScope.Private;
options.HttpCache.MaxAge = TimeSpan.FromMinutes(5);
```

## Migration from the previous cache options

This is a breaking API change. No obsolete aliases are provided:

| Previous option | Replacement |
| --- | --- |
| `CacheTimeout` / `MemoryCacheTimeout` | `MemoryCache.Enabled = true` plus `MemoryCache.Timeout` |
| `CacheFilter` / `WatchFilter` / `MemoryCache.WatchFilter` | Removed; `MemoryCache.WatchForChanges` watches all file names |
| `MaxCacheTotalBytes` | `MemoryCache.MaxTotalBytes` |
| `MaxCacheEntries` | `MemoryCache.MaxEntries` |
| `MaxCachedFileBytes` | `StreamFilesAboveBytes` |

Unlike the old per-file limit, `StreamFilesAboveBytes = 0` forces streaming of nonempty files instead of removing the limit; negative values are rejected instead of normalized. Use `null` to remove the threshold. A large source's compressed disk variant now remains streamed even if compression brings it below the threshold.

Setting `MemoryCache.Timeout` no longer enables memory caching or starts a watcher. Set `Enabled = true` explicitly, and also `WatchForChanges = true` if the configuration previously relied on automatic filesystem invalidation. Use `Enabled = false` to disable caching; zero is no longer a valid timeout. Use `Timeout = null` for no expiration.

Renaming the properties does not preserve the old implicit `public, max-age=...` header. Configure `HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge`, a `MaxAge` and the intended scope explicitly if HTTP freshness caching is required.

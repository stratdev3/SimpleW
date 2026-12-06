# SimpleW Migration Guide v26.1.1..v26.2.0

## Status and scope

SimpleW v26.2.0 introduces static-file cache API changes, opt-in byte ranges for in-memory responses, direct route registration, custom-router and logger interface changes, and new trimming/AOT diagnostics.


## Package versions

Upgrade the core library and all SimpleW addons to 26.2.x together. Addon dependencies accept versions in [26.2.0,26.3.0), so do not mix 26.1.x and 26.2.x packages. SimpleW.Templates 26.2.0 generates projects referencing SimpleW 26.2.0 and matching addons, including the stable SimpleW.Helper.NpmTooling 26.2.0 package for the Stack template.

## Quick reference

| v26.1.1 | v26.2.0 |
| --- | --- |
| Positive `CacheTimeout` enables RAM caching and a watcher | Set `MemoryCache.Enabled = true`; choose `WatchForChanges` and `Timeout` separately |
| `CacheTimeout` also controls HTTP `max-age` | Configure `HttpCache` independently |
| `CacheFilter` | Removed; enabled watchers monitor all names and subdirectories |
| `MaxCachedFileBytes` | `StreamFilesAboveBytes`, with different zero/negative and compressed-variant behavior |
| `MaxCacheTotalBytes` | `MemoryCache.MaxTotalBytes` |
| `MaxCacheEntries` | `MemoryCache.MaxEntries` |
| Authorized static files can implicitly return `public, max-age=...` | Default `HttpCache.Mode.Auto` resolves to `no-store` whenever `Authorize` is configured |
| Static files always emit validators | `NoStore` omits validators and disables conditional `304` responses |
| Custom `IRouter` implements delegate fallback only | Also implement `MapFallback(HttpRouteExecutor)` |
| Custom `SimpleW.Observability.ILogger` implements the existing log methods | Also implement `Always(string message)` |
| In-memory response bodies ignore `Range` | Opt in with `HttpResponse.EnableRanges()`; static-file byte responses enable it automatically, except directory listings |
| Reflection-based routing has no explicit trimming/AOT annotations | Review new diagnostics or switch suitable handlers to direct executors |

No obsolete aliases are provided for removed static-file properties. If using an intermediate development build, also replace `MemoryCacheTimeout` with explicit activation plus `MemoryCache.Timeout`, and remove either flat `WatchFilter` or `MemoryCache.WatchFilter` assignments.

## 1. Migrate static-file configuration

The following example preserves the intended RAM lifetime, filesystem watching, capacity limits and HTTP freshness policy for **public assets**.

Before:

```csharp
server.UseStaticFilesModule(options => {
    options.Path = @"C:\www\assets";
    options.Prefix = "/assets";
    options.CacheTimeout = TimeSpan.FromMinutes(10);
    options.CacheFilter = "*";
    options.MaxCachedFileBytes = 4 * 1024 * 1024;
    options.MaxCacheTotalBytes = 256 * 1024 * 1024;
    options.MaxCacheEntries = 10_000;
});
```

After, with `using SimpleW.Modules;`:

```csharp
server.UseStaticFilesModule(options => {
    options.Path = @"C:\www\assets";
    options.Prefix = "/assets";

    options.StreamFilesAboveBytes = 4 * 1024 * 1024;
    options.MemoryCache.Enabled = true;
    options.MemoryCache.WatchForChanges = true;
    options.MemoryCache.Timeout = TimeSpan.FromMinutes(10);
    options.MemoryCache.MaxTotalBytes = 256 * 1024 * 1024;
    options.MemoryCache.MaxEntries = 10_000;

    options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
    options.HttpCache.Scope = StaticFilesHttpCacheScope.Public;
    options.HttpCache.MaxAge = TimeSpan.FromMinutes(10);
});
```

`StaticFilesOptions` remains nested in `StaticFilesModuleExtension`. The new `StaticFilesMemoryCacheOptions`, `StaticFilesHttpCacheOptions`, `StaticFilesHttpCacheMode` and `StaticFilesHttpCacheScope` types are public types in `SimpleW.Modules`.

### Activation and invalidation

The defaults are `Enabled = false`, `WatchForChanges = false` and `Timeout = null`. Assigning a timeout or enabling watching alone does not activate caching. With `Enabled = false`, neither file/listing content caching nor the watcher is active.

When `Enabled = true`:

| `WatchForChanges` | `Timeout` | Effect |
| --- | --- | --- |
| `false` | `null` | No automatic invalidation |
| `true` | `null` | Invalidate on filesystem changes |
| `false` | Positive duration | Expire after the configured lifetime |
| `true` | Positive duration | Invalidate on change or expiration, whichever occurs first |

Timeouts are absolute from insertion and are not renewed by reads. A specified timeout must be strictly positive; zero and negative values now throw even if caching is disabled. To migrate an old `CacheTimeout = TimeSpan.Zero`, negative value or `null` used to disable caching, leave `Enabled = false` and `Timeout = null`. To cache without expiration, set `Enabled = true` and leave `Timeout = null`.

Without automatic invalidation, cached content can remain stale after source changes. Entries can still be evicted to respect `MaxTotalBytes` or `MaxEntries`, and disposal releases the caches. Compressed RAM variants follow their source entry. Cached auto-index listings use the same activation and invalidation settings. The separate path-kind cache retains its five-second lifetime, even when content caching is disabled.

Delete `CacheFilter` assignments. There is no configurable replacement: the watcher uses `"*"` internally and includes subdirectories. If a requested watcher cannot start, module installation now throws after releasing its resources. To deploy without filesystem watching, explicitly choose `WatchForChanges = false` and, if needed, a timeout.

### Capacity and streaming

| Option | Default | Special values |
| --- | --- | --- |
| `MemoryCache.MaxTotalBytes` | 256 MiB | Null or nonpositive means unlimited, as before |
| `MemoryCache.MaxEntries` | 10,000 | Null or nonpositive means unlimited, as before |
| `StreamFilesAboveBytes` | 4 MiB | Null removes the threshold; zero streams nonempty files; negative values throw |

`StreamFilesAboveBytes` is a module-level delivery setting, not a memory-cache option. A source file strictly above the threshold is streamed and cannot enter the RAM cache. A file equal to or below it can be buffered and retained when caching is enabled and its capacity permits it. With caching disabled, such buffers are temporary.

If old code used `MaxCachedFileBytes = 0` or a negative value to remove the limit, replace it with `StreamFilesAboveBytes = null`, not the same numeric value. With no threshold, uncached files can now also be buffered instead of taking the old null-limit streaming path. To force streaming of every nonempty file, use zero.

`CompressedDiskCache` remains available and defaults to `false`. Generated `.gz` and `.br` files retain their existing locations and source-date freshness checks; .NET 11 adds `.zst` variants for Zstandard compression. A source above the streaming threshold now keeps its compressed disk variant streamed even if the compressed file is below the threshold. File responses retain automatic Range handling. Static-file byte responses now also enable ranges, including cached and precompressed bytes; directory listings do not.

For application-owned in-memory response bodies, call `HttpResponse.EnableRanges()` to opt in. It applies to GET responses with status 200 and resets for the next request. Without this call, in-memory bodies continue to ignore `Range`. A selected byte range returns 206 without additional dynamic compression; for precompressed content, offsets refer to the encoded bytes.

The total RAM cache budget includes cached original bytes and compressed variants, but not temporary response buffers or auxiliary caches such as directory listings. The number limit counts source-file entries, not each compressed variant separately.

## 2. Choose the HTTP policy explicitly

RAM caching no longer sets HTTP freshness headers. The `HttpCache` object defaults to `Mode.Auto`, `Scope.Auto` and `MaxAge = null`. Its policy is resolved and retained when the module is installed; configure it before calling `UseStaticFilesModule` completes.

| Mode | `Cache-Control` and behavior |
| --- | --- |
| `Auto` | Resolves to `NoCache` without an `Authorize` callback, or `NoStore` with one |
| `NoStore` | `no-store`; scope has no effect; no file validators or conditional `304` |
| `NoCache` | `no-cache`, optionally preceded by `public` or `private`; storage can be revalidated |
| `MaxAge` | `public, max-age=N` or `private, max-age=N`; explicit freshness duration |

With `Scope.Auto`, authorized modules use `Private` for explicit `NoCache` or `MaxAge` modes. Without authorization, `MaxAge` uses `Public` and `NoCache` omits the scope. An explicit `Public` scope allows shared-cache storage even with authorization; use it only when that is the intended policy. Setting only `Scope.Public` does not override `Mode.Auto` resolving to `NoStore`.

`MaxAge` is required in `MaxAge` mode and forbidden in other modes. It accepts zero and positive whole seconds, rejects negative values and fractions of a second, and is serialized without a 32-bit seconds limit. Null `HttpCache`/`MemoryCache` objects and unknown HTTP mode/scope enum values are rejected.

### Protected files

The new default depends on the presence of `Authorize`, not whether its callback returns `Allowed` for a particular request. The following configuration retains server-side cached content but forbids HTTP storage:

```csharp
server.UseStaticFilesModule(options => {
    options.Path = @"C:\www\private";
    options.Prefix = "/private";
    options.Authorize = session => session.Principal.IsAuthenticated
        ? AuthorizeResult.Allowed
        : AuthorizeResult.Forbidden;

    options.MemoryCache.Enabled = true;
    options.MemoryCache.WatchForChanges = true;
    // Timeout stays null: no expiration; filesystem changes invalidate entries.
    // HttpCache.Mode stays Auto: resolves to NoStore because Authorize is configured.
});
```

For this example, import both `SimpleW` and `SimpleW.Modules`. To deliberately permit private browser caching for five minutes, add:

```csharp
options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
options.HttpCache.Scope = StaticFilesHttpCacheScope.Private;
options.HttpCache.MaxAge = TimeSpan.FromMinutes(5);
```

To allow a browser copy but require validation on every reuse, choose `Mode.NoCache` and `Scope.Private`, leaving `MaxAge` null.

### Validators, listings and existing browser copies

`NoStore` omits `ETag` and `Last-Modified`, ignores `If-None-Match` and `If-Modified-Since`, and does not return conditional `304` responses. Update clients or assertions that previously required those headers/statuses for protected files. This HTTP policy does not disable RAM caching or compressed disk storage.

Other modes retain the existing weak ETag based on file size and modification time, and `Last-Modified`. `If-None-Match` now takes precedence whenever present: a nonmatching ETag cannot fall back to a matching date and incorrectly return `304`.

The file policy applies across RAM, disk and compressed variants, including `HEAD`, `304` and supported partial responses. Auto-index has a separate policy: `no-cache` without `Authorize`, `no-store` with it, regardless of the file policy. Protected listings also omit `Last-Modified`; listings do not emit ETags. Authorization refusals and challenges retain their existing response behavior.

A filesystem watcher invalidates server entries, not browser copies. Existing fresh responses from before the upgrade can still be reused without contacting the server until their previous freshness lifetime ends. Version asset URLs when a deployment must avoid reuse of those older copies.

## 3. Update custom routers

`IRouter` now requires this additional member:

```csharp
void MapFallback(HttpRouteExecutor executor);
```

Implement it alongside the existing `MapFallback(Delegate handler)` and rebuild custom router assemblies. Applications using the built-in `Router` do not need an interface implementation change.

The executor must be stored and invoked directly, without calling `RouteExecutorFactory.Create`. Preserve the router's normal fallback dispatch and middleware behavior. The built-in router rejects null executors, accepts fallback registration only on the root router and uses empty handler metadata for direct fallback executors. A wrapper around the built-in router can forward the new overload to its wrapped instance.

The delegate signature is:

```csharp
public delegate ValueTask HttpRouteExecutor(
    HttpSession session,
    HttpResultHandler resultHandler);
```

The second parameter is the result handler, not a cancellation token. A custom dispatcher supplies its configured `ResultHandler` when invoking the executor. A fallback can send its own response directly:

```csharp
server.Router.MapFallback((HttpRouteExecutor)((session, _) =>
    session.Response.Status(404).Text("Not Found").SendAsync()));
```

## 4. Review trimming and NativeAOT diagnostics

Reflection-based routing APIs now carry `RequiresUnreferencedCode` and `RequiresDynamicCode`: delegate-based `Map`, `MapGet`, `MapPost`, delegate fallback, `MapController`, `MapControllers`, `RouteExecutorFactory.Create` and controller registration. These APIs have not been removed. Ordinary non-trimmed JIT applications can retain them; builds with relevant analysis enabled can report new diagnostics or fail when those diagnostics are treated as errors.

For handlers that do not need automatic binding, register an executor directly:

```csharp
// Before: reflection-based handler adaptation.
server.MapGet("/health", () => "OK");

// After: the executor sends its response explicitly.
server.MapExecutor("GET", "/health", (session, _) =>
    session.Response.Text("OK").SendAsync());

// Host-constrained registration is also available.
server.MapExecutor("GET", "api.example.com", "/health", (session, _) =>
    session.Response.Text("OK").SendAsync());
```

Switching to direct executors also means handling any previously automatic parameter binding yourself. Read route parameters from `session.Request.RouteValues`, validate/convert them and send a response or invoke the supplied result handler. Do not rely on returning a string/object from an executor: it returns `ValueTask`, not an application result.

Server `MapExecutor` registration supplies no inferred handler attributes. If middleware depends on handler metadata, use the existing `server.Router.Map(..., HttpRouteExecutor, HandlerMetadataCollection)` overload with explicit metadata. Direct fallback registration uses empty metadata.

For controller-based applications, either retain reflection-based registration with an appropriate publishing strategy or register the required handlers explicitly. Direct executors remove reflection-based route adaptation, not every possible trimming/AOT issue in an application or its serialization code.

Built-in static-file, SSE, WebSocket and default not-found handlers now use direct executors internally. Their registration no longer relies on delegate adaptation; existing module setup calls remain valid apart from the static-file option migration above.

## 5. Logging and upgrade checks

Custom implementations of `SimpleW.Observability.ILogger` must add `void Always(string message)` and be rebuilt. The built-in `Logger` and `Logger<T>` already implement it. Implementations forwarding to SimpleW can call `Log.Always(source, message)`.

`LogLevel.Always` bypasses SimpleW's `Log.MinimumLevel` when a sink is installed. It is not a minimum-level setting: assigning it to `Log.MinimumLevel`, including through `Log.SetSink(sink, level)`, throws `ArgumentOutOfRangeException`. External sinks still apply their own filters; the Serilog and log4net adapters currently map this level to Information/Info.

`Log.ConsoleWriteLine` now includes the full exception details when an exception is attached to the log entry.

Logged response durations are now reset correctly when telemetry is disabled, including between requests and on error paths. No configuration migration is required for this fix. Request logging remains available independently of telemetry.

After updating configuration, validate the behaviors your application uses:

- Explicit RAM activation, each chosen invalidation mechanism and eviction limits, including files below/at/above the streaming threshold.
- HTTP headers for public/protected files, compressed variants, `HEAD`, conditional requests and supported partial responses.
- Watcher availability in the deployment environment and the intended behavior when the watcher cannot start.
- Custom router fallback dispatch and any explicit handler metadata.
- Custom logger implementations and downstream filtering of `Always` entries.
- Publishing diagnostics for applications that use trimming or NativeAOT.

See the [static-file reference](../reference/staticfilesmodule.md) for the complete option defaults and the [static-file guide](../guide/staticfiles.md) for additional examples.

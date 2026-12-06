# Changelog


Notes :
- It does not strictly follow the semver convention.
- No technical debt : code that needs to be refactored/broken, will be.
- When something breaks, it's documented and a migration guide is provided.
- No long-term support or backports for major versions, just stick to the latest update.


## v26.2.0 / _(2026-12-06)_

This release adds .NET 11 support, improves static-file caching, routing and trimming/NativeAOT diagnostics, and introduces the FileLogSink and NpmTooling addons with a full-stack project template.

### feature

- Add NET11 support.
- feature(SimpleW): add optional Host filtering to CORS, static-file, SSE and WebSocket modules
- feature(SimpleW): support Zstandard compression on NET11 or above.
- feature(SimpleW): serve a single file through `StaticFilesOptions.Path`, with an exact route and the default-document alias when applicable
- feature(SimpleW): add `HttpResponse.EnableRanges()` for opt-in byte ranges on in-memory GET responses with status 200; static-file byte responses enable it automatically, except directory listings
- feature(SimpleW): add `Log.Always()` and `LogLevel.Always` to bypass minimum log level when a sink is installed
- feature(SimpleW): separate static-file HTTP caching from server-side RAM caching with `StaticFilesHttpCacheOptions` and `StaticFilesMemoryCacheOptions`
- feature(SimpleW): explicitly enable the RAM cache with `MemoryCache.Enabled`, independently select filesystem invalidation with `WatchForChanges` and/or expiration with `Timeout`, and support entries without expiration
- feature(SimpleW): configure static-file HTTP storage, revalidation and freshness through `HttpCache.Mode`, `Scope` and `MaxAge`; protected modules default to `no-store`
- feature(SimpleW): introduce `StreamFilesAboveBytes` as the source-file streaming threshold; larger files cannot enter the RAM cache and their compressed disk variants remain streamed regardless of compressed size
- feature(SimpleW): add `SimpleWServer.MapExecutor()` overloads for method/path and method/host/path registration, plus `Router.MapFallback(HttpRouteExecutor)` and the corresponding `IRouter` member
- feature(SimpleW): register built-in static-file, SSE, WebSocket and default not-found handlers as direct executors, avoiding reflection-based delegate adaptation for these handlers
- feature(SimpleW): annotate reflection-based routing and controller discovery APIs with trimming and NativeAOT diagnostics

### fix

- fix(SimpleW): allow setting `Controller.Principal` through `Session.Principal`
- fix(SimpleW): include full exception details in `Log.ConsoleWriteLine`
- fix(SimpleW): correct logged response durations when telemetry is disabled, including timing cleanup between requests and error-response handling (#462)
- fix(SimpleW): give `If-None-Match` precedence over `If-Modified-Since` whenever present, preventing an incorrect `304` when the ETag differs but the date condition matches

### breakingChange

There is a [complete migration guide from v26.1.1 to v26.2.0](https://simplew.net/version/migrate-from-v26.1.1-to-v26.2.0.html).

- Upgrade SimpleW and all SimpleW addons together to 26.2.x. Addon dependencies require SimpleW packages in the range `[26.2.0,26.3.0)`; 26.1.x packages cannot be mixed with this release.
- Removed the flat static-file options `CacheTimeout`, `CacheFilter`, `MaxCachedFileBytes`, `MaxCacheTotalBytes` and `MaxCacheEntries`, without obsolete aliases. Use `MemoryCache.Enabled`, `MemoryCache.Timeout`, `MemoryCache.WatchForChanges`, `StreamFilesAboveBytes`, `MemoryCache.MaxTotalBytes` and `MemoryCache.MaxEntries` as described in the guide. Watch filters have no replacement: enabled watchers monitor all file names and subdirectories.
- A timeout no longer enables RAM caching or starts a watcher. Explicitly enable caching with `MemoryCache.Enabled` and watching with `MemoryCache.WatchForChanges`.
- RAM caching no longer produces `public, max-age=...`. The default HTTP policy is `no-cache` without `Authorize`, or `no-store` when an authorization callback is configured. Explicitly configure `HttpCache` to retain browser/shared-cache freshness. Auto-index responses remain `no-cache` without authorization and now use `no-store` with authorization.
- In `NoStore` mode, static-file responses omit `ETag` and `Last-Modified`, ignore `If-None-Match` and `If-Modified-Since`, and no longer return conditional `304` responses. This does not disable server-side caching or compressed disk storage.
- `StreamFilesAboveBytes = 0` now streams all nonempty source files; negative values are rejected. Use `null` to remove the threshold. Unlike the old per-file option, an unbounded threshold also allows buffering on uncached response paths. Source files above a finite threshold keep their compressed disk variants streamed even when compression makes those variants small.
- Custom `IRouter` implementations must implement the new `MapFallback(HttpRouteExecutor executor)` overload and be rebuilt. The built-in `Router` already implements it.
- Custom `SimpleW.Observability.ILogger` implementations must implement the new `Always(string message)` member and be rebuilt. `LogLevel.Always` is an emission level and cannot be assigned to `Log.MinimumLevel`.



## v26.1.1 / _(2026-09-26)_

This maintenance release fixes and improves authorization and authentication challenges. The previous behavior blurred permission denial and authentication requests; explicit `AuthorizeResult` decisions now make it clear when to allow access, return 403, or start an authentication flow.

### feature

- feature(SimpleW): add a server-wide authentication challenge with `ConfigureChallenge()` for static files, SSE, WebSocket and FileBrowser authorization (#442)
- feature(SimpleW): introduce `AuthorizeResult` to distinguish allowed access, authentication challenges and forbidden requests (#452)
- feature(SimpleW): add `HttpResponse.DisableTelemetry()` to disable HTTP traces and request/response metrics for the current exchange while preserving logs (#443)

### breakingChange

There is a [complete migration guide](https://simplew.net/version/migrate-from-v26.1-to-v26.1.1.html).

- Changed `Authorize` in static files, SSE and WebSocket options from `Func<HttpSession, bool>` to `Func<HttpSession, AuthorizeResult>`. Replace `true` with `AuthorizeResult.Allowed` and `false` with `AuthorizeResult.Forbidden`. Return `AuthorizeResult.Challenge` to invoke the handler registered with `server.ConfigureChallenge(...)`; that handler must send the response. Without a configured handler, a challenge returns HTTP 403 (#452).



## v26.1.0 / _(2026-08-29)_

This major release completely rewrites `ISimpleWEngine` so alternative engines can be provided as addons, and introduces Ioxide as the first alternative engine implementation.

### feature

- feature(SimpleW): expose the transport abstraction required by custom engines, including transport input/output, deferred-flush and TLS features, and delegate-based transports
- feature(SimpleW): make `HttpRequestParser` public for custom engine and parser integrations
- feature(SimpleW): add `ModuleStateRegistry` and `ModuleInstanceRegistry` for per-server addon state and runtime instances
- feature(SimpleW): introduce a real SimpleWServerState (#415)
- feature(SimpleW): replace lifecycle callbacks with OnStateChanged (#416)

### fix

- fix(SimpleW): harden WebSocket handshake, frame validation, UTF-8 handling, message limits, and close handling
- fix(SimpleW): support deferred transport flushes in `ServerSentEventsModule`
- fix(SimpleW): do not apply IP socket options to Unix Domain Sockets
- fix(SimpleW): harden HttpResponse public methods against response splitting (#413)
- fix(SimpleW): allow Content-Length on HEAD responses without a body (#417)
- fix(SimpleW): expose listener reload and rollback failures (#414)

### breakingChange

There is a [complete migration guide](https://simplew.net/version/migrate-from-v26.0-to-v26.1.html).

- Replaced `SimpleWServer.IsStarted`, `SimpleWServer.IsStopping`, and `SimpleWServer.IsListenerReloading` with the thread-safe `SimpleWServer.State` lifecycle machine (`Stopped`, `Starting`, `Started`, `Reloading`, `Stopping`, and `Faulted`). Lifecycle operations are now serialized; recover a `Faulted` server with `StopAsync()` before restarting it.
- Replaced `OnStarted` and `OnStopped` with `OnStateChanged(Action<SimpleWServer, SimpleWServerState>)` and `OnStateChanged(Func<SimpleWServer, SimpleWServerState, Task>)`. Filter the provided state when migrating an existing callback; async callbacks are now awaited in registration order.
- Renamed `HttpSession.IsSsl` to `HttpSession.IsEncrypted`.
- Split `HttpSession.ClientCertificate` into `HttpSession.NegotiatedApplicationProtocol`, `HttpSession.ClientCertificateSubject`, `HttpSession.ClientCertificateEmailAddress` and `HttpSession.IsClientCertificateAuthenticated`.
- Removed `HttpSession.Socket` and `HttpSession.TransportStream` so sessions remain engine-neutral. Use `HttpSession.LocalEndPoint` and `HttpSession.RemoteEndPoint` for endpoint information, and `HttpSession.AbortConnectionAsync()` to abort the underlying connection.
- Moved the default socket and listener options from `SimpleWSServerOptions` to `SimpleWEngineOptions`: `ListenBacklog`, `DualMode`, `TcpNoDelay`, `ReuseAddress`, `ExclusiveAddressUse`, `ReusePort`, `AcceptPerCore`, `TcpKeepAlive`, `TcpKeepAliveTime`, `TcpKeepAliveInterval`, `TcpKeepAliveRetryCount`, and `ReceiveBufferSize`. Configure them with `server.UseEngine(options => ...)` instead of `server.Configure(options => ...)`.
- Moved TLS ownership from `SimpleWServer` and `HttpSession` to the engine. Configure `SimpleWEngineOptions.SslContext` with `server.UseEngine(options => ...)`; during listener reloads, call `SimpleWEngine.UseHttps()` or `SimpleWEngine.DisableHttps()` instead of the removed server/session methods.
- Removed `SimpleWServer.EnableTelemetry()` and `SimpleWServer.DisableTelemetry()`. Use `SimpleWServer.ConfigureTelemetry(options => options.Enabled = true)`; telemetry now starts and stops automatically with the server lifecycle.



## v26.0.1 / _(2026-06-19)_
Maintenance

### fix

- fix(SimpleW): stack overflow on synchronous socket accepts under heavy load (#385)

### feature

- feature(SimpleW): add new Authorize options in StaticFiles, ServerSentEvents and WebSocket modules (#381)
- feature(SimpleW): improve TLS performances (#384)
- feature(SimpleW): StaticFileModule caches compressed variant (#386)
- feature(SimpleW): call `Router.NormalizeHost()` only if a host route exists (#387)
- feature(SimpleW): ignore case when searching for host route (#388)
- feature(SimpleW): support `CompressedDiskCache` in StaticFilesModule (#391)



## v26.0.0 / _(2026-04-26)_

After months of rewrite, testing, release candidates, breaking changes, documentation work, and a few painful but necessary design decisions, **SimpleW v26 is finally ready**.

This release is not just an update. It is a **complete rewrite** of SimpleW.

The old version was built on top of NetCoreServer, mostly through overrides and custom extensions. It worked, it was fast, and it served the project well for a long time. But over time, SimpleW needed its own HTTP architecture: something simpler, cleaner, easier to extend, and easier to maintain.

So v26 was rebuilt from scratch.

The result is a smaller and more explicit core, still focused on performance, but now designed around SimpleW's own model: middleware, modules, addons, a cleaner request/response lifecycle, better routing, better observability, stronger request protection, and a much better foundation for real applications.

### Highlights

- Complete rewrite from scratch
- New middleware and module architecture
- New addon ecosystem
- Cleaner routing, including host-based routing
- Sync and async handlers with request cancellation
- Better static files support with cache, Last-Modified, ETag and Content-Range
- WebSocket and SSE modules with room-based broadcasting
- New Principal / Identity authentication model
- Logging, traces, metrics and enrichment per server instance
- Better malformed request protection
- Easier extensibility with custom router and engine support
- Updated documentation and migration guide

Several addons are already available, including BasicAuth, Jwt, OpenID, Firewall, Hosting, Razor, Swagger, LetsEncrypt, Templates, Serilog, Log4net and Dependency Injection.

SimpleW v26 is now minimal by default, fast by design, and much easier to compose for production applications.

Thank you to everyone who followed the rewrite, tested the prereleases, read the documentation, reported issues, or simply waited patiently.

Now the real fun begins.

### breakingChange

There is a [complete migration guide](https://simplew.net/version/migrate-from-v16-to-v26.html).

### feature / comparison

| Feature / Aspect                     | SimpleW v16 (old) | SimpleW v26 (new) |
|--------------------------------------|-------------------------|-----------------------------|
| NET runtime                          | NET8                       | NET8 but should consider NET9/NET10 for better perfs and RAM usage under heavy load (e.g: NET8 400Mo, NET9 100Mo, NET10 70Mo)|
| Core architecture                    | ⚠️ (tied to NetCoreServer)| ✅ from scratch (custom, simple, clean) |
| Code readability                     | ⚠️                        | ✅                           |
| Overall design philosophy            | ⚠️ wrapper                | ✅ minimal, custom, fast     |
| Long-term maintainability            | ⚠️ harder                 | ✅ much easier               |
| Performance                          | ✅ (very high)            | ✅  (very high)              |
| Middleware                           | ❌                        | ✅                           |
| Modules                              | ❌                        | ✅                           |
| Extensibility                        | ⚠️ (callback, subclass)   | ✅ middleware, module, callback, subclass     |
| Custom Router / Engine               | ❌                        | ✅ `UseRouter()`, `UseEngine()`               |
| Response Builder                     | ✅(status, contentType, headers, body, cookies)   | ✅    (status, contentType, contentLength, headers, body, cookies, compression)  |
| Result Handler                       | ❌                        | ✅ configurable response pipeline                |
| Handler (Expression Tree)            | ✅ sync  ❌async         | ✅ sync ✅ async + RequestAborted                |
| Handler metadata                     | ❌                        | ✅ metadata attributes for middleware and addons |
| Routing                              | ✅ (minimal, attribute, querystring, regexp, path, wildcard) | ✅ (minimal, attribute, querystring, path, wildcard, host) |
| Minimal API                          | ✅                       | ✅                                           |
| Controllers                          | ✅                       | ✅                                           |
| Dependency Injection                 | ❌                       | ✅ (using the Dependency Injection addon)    |
| SSL / HTTPS                          | ✅ (SslContext)          | ✅ (SslContext, mutual authentication)       |
| WebSocket                            | ✅ (full broadcast)      | ✅ (smart broadcast using "rooms")           |
| Server-Sent Events (SSE)             | ✅                       | ✅ (smart broadcast using "rooms")           |
| Unix socket                          | ✅                       | ✅                                           |
| Static files                         | ✅ (Cache, FileWatcher)  | ✅ (Cache, FileWatcher, Last-Modified, Etag) |
| Cross-Origin Resource Sharing (CORS) | ✅                       | ✅                                           |
| Body parsing (JSON)                  | ✅                       | ✅                                           |
| Body parsing (form-urlencoded)       | ✅                       | ✅                                           |
| Body parsing (multipart/form-data)   | ✅                       | ✅ + streaming parser                        |
| Bag                                  | ❌                       | ✅ (share data between middleware)           |
| Auth                                 | ⚠️ custom IWebUser       | ✅ Principal / Identity                      |
| Custom JSON engine                   | ✅                       | ✅                                           |
| HTTP pipelining                      | ❌                       | ✅                                           |
| Content Range                        | ❌                       | ✅                                           |
| Idle Timeout                         | ❌                       | ✅                                           |
| Request Protection                   | ❌                       | ✅(malformed)                                |
| Observability                        | ✅ (traces) & global to all processes  | ✅  (traces, metrics, enrich)  per SimpleWServer instance   |
| Logging                              | ❌                                     | ✅ sinks, levels, lazy logging, bridges                     |
| Listener reload                      | ❌                                     | ✅ `ReloadListenerAsync()`                                  |
| Documentation                        | ✅                                     | ✅ [simplew.net](https://simplew.net/v26/)                  |
| Tests                                | ✅                                     | ✅ (more tests)                                             |
| Support                              | ❌                                     | ✅ [Discord](https://discord.gg/8rVv95jrMN)                 |
| Addons                               | ❌                                     | ✅ BasicAuth, Chaos, Firewall, Hosting, Jwt, Latency, Log4net, OpenID, Razor, Swagger, LetsEncrypt, Templates, Serilog, DependencyInjection, Newtonsoft |



## v16.1.0 / _(2025-11-02)_
Maintenance, rewritten some parts of the code and documentation for easier use.

### breakingChange

- moved the `Controller.MakeAccessResponse()` to `HttpResponse.MakeAccessResponse()` (see [example](https://stratdev3.github.io/SimpleW/guide/api-response.html#helpers))

### feature

- feature: add headers parameter to `HttpResponse.MakeResponse()` (#71)
- feature: add new `HttpResponse.MakeResponse(object content)` methods (#75)
- chore: inject `Session` in `Response` (#73)
- feature(test): add unit test for custom headers and compress types (#80)
- feature: avoid `PerformServerUpgrade` there is no websocket route defined (#79)
- refactor: move `MakeAccessResponse()` into `HttpResponse` class (#76)

### fix

- fix(NetCoreServer): `WebSocket.PerformServerUpgrade()` set `MakeErrorResponse()` when `Connection: "keep-alive"` (#77)



## v16.0.0 / _(2025-10-21)_
Major release, including extensive rewrites and significant performance improvements (+9% req/s)

### breakingChange

- removed the *Newtonsoft.Json* dependency from the [*SimpleW*](https://www.nuget.org/packages/SimpleW) nuget package. The default json engine is now *System.Text.Json*. To switch back, set *Newtonsoft* as the [`JsonEngine`](https://stratdev3.github.io/SimpleW/guide/api-response.html#json-engine) and install the a new [*SimpleW.Newtonsoft*](https://www.nuget.org/packages/SimpleW.Newtonsoft) nuget package to (see [example](https://stratdev3.github.io/SimpleW/guide/api-response.html#json-engine))
- "X-*" headers are not trusted by default. To allow them, set the [`TrustXHeaders`](https://stratdev3.github.io/SimpleW/reference/simplewserver.html#security) server property to true (see [example](https://stratdev3.github.io/SimpleW/guide/observability.html#security)).
- in `Controller`, all `Make*Response()` methods have been replaced by [`Response.Make*Response()`](https://stratdev3.github.io/SimpleW/reference/httpresponse.html) (see [example](https://stratdev3.github.io/SimpleW/guide/api-response.html#helpers))
- removed `Controller.SendResponseAsync()`
- the cache in [`AddStaticContent()`](https://stratdev3.github.io/SimpleW/reference/simplewserver.html#static-content) is now disabled by default. Set the `timeout` parameter to enable caching (see [example](https://stratdev3.github.io/SimpleW/guide/static-files.html#cache))

### feature

- feature: add new [`JsonEngine`](https://stratdev3.github.io/SimpleW/guide/api-response.html#json-engine) property in Server and Netcoreserverextension (#49)
- feature: add new package [*SimpleW.Newtonsoft*](https://www.nuget.org/packages/SimpleW.Newtonsoft) to support *Newtonsoft.Json* as [`JsonEngine`](https://stratdev3.github.io/SimpleW/guide/api-response.html#json-engine) (#50)
- chore: remove the *Newtonsoft.Json dependency* from the SimpleW package
- feature: use [`JsonEngine`](https://stratdev3.github.io/SimpleW/guide/api-response.html#json-engine) for Inline Func return serialization (#58)
- feature: support Accept-Encoding br (Brotli) on `HttpResponse` (#51)
- chore: move all Make*Response from `Controller` to [`HttpResponse`](https://stratdev3.github.io/SimpleW/reference/httpresponse.html) partial class (#44)
- feature: support CORS in `AddStaticContent()` response (#60)
- feature: [`AddStaticContent()`](https://stratdev3.github.io/SimpleW/guide/static-files.html#cache) with no cache (#46)
- feature: improve overall performances in `Router`, `StaticContent` and `DynamicContent`
- feature(test): add unit and integration tests.

### fix

- fix: add new property [`TrustXHeaders`](https://stratdev3.github.io/SimpleW/reference/simplewserver.html#security) (#48)



## v15.1.0 / _(2025-09-19)_
Maintenance

### feature

- chore: expose the `Server` as a property from the `Session` (#47)
- feature: support minimal API with new `MapGet()` and `MapPost()` methods in server class (#45)



## v15.0.0 / _(2025-09-13)_
Major release

### breakingChange

- telemetry is now disabled by default. To enable it, set `EnableTelemetry` property to `true` (#42)

### fix

- fix: AutoIndex must sort directory first then file (#11)
- chore: add missing constructor from NetCoreServer (#43)
- chore: throw exception when using component while the server is already started (#41)

### feature

- feature: handle unix socket (#38), PR by [philippseith](https://github.com/chronoxor/NetCoreServer/pull/250)
- feature: add new server `EnableTelemetry` property to enable telemetry (#42)



## v14.0.1 / _(2025-07-22)_
Maintenance

### fix

- fix possible null exception in `BroadcastSSESessions()` (#37)

### feature

- feature: support CORS in Server Sent Events with `MakeServerSentEventsResponse()` (#40)



## v14.0.0 / _(2025-07-20)_
Major release

### feature

- create a [documentation website](https://stratdev3.github.io/SimpleW/)
- feature: support Server Sent Events SSE (#34)
- chore: update nuget package informations (description, tags, logo, url)

### breakingChange

- refactor: rename all properties `WebUsers` to `WebSocketUsers` in `ISimpleWServer` (#36)



## v13.1.0 / _(2025-04-21)_
Maintenance

### fix

- fix payload parsing for 64 byte payloads (#32), PR by [baris-btcturk](https://github.com/chronoxor/NetCoreServer/pull/329)

### feature

- made possible to append extra response http headers in PerformServerUpgrade stage (#31), PR by [lifeengines](https://github.com/chronoxor/NetCoreServer/pull/297) to fix [bramley-jetcharge
issue](https://github.com/chronoxor/NetCoreServer/issues/328)



## v13.0.0 / _(2025-02-14)_
Major release

### fix

- fix: possible header mismatch when upgrading to websocket connection (#27)

### feature

- chore: bump to NET8 (#26)



## v12.0.1 / _(2024-12-26)_
Maintenance

### feature

- backport fix from `Microsoft.IO.RecyclableMemoryStream` v3.0.1 to v2.3.
- backport fix into `HttpMultipartDataParser` v8.4.0



## v12.0.0 / _(2024-05-02)_
Major release

### feature

- support HTTPS protocol using the new `SimpleWSServer()` class.



## v11.9.0 / _(2024-02-15)_
Maintenance

### breakingChange

- the `getWebUserCallback` delegate set with `SimpleW.SetToken()` is new call by `Controller.JwtToWebUser()` to redress `Controller.webuser` on each request.



## v11.8.0 / _(2024-02-14)_
Maintenance

### breakingChange

- refactor: remove unused `expiration` parameter from `NetCoreServerExtension.ValidateJwt()` (#19)
- refactor: remove unused `Controller.TokenExpiration` property (#18)

### feature

- refactor: change jwt default create expiration from 30min to 15min (#20)



## v11.7.0 / _(2024-02-02)_
Maintenance

### breakingChange

- rename `WebSocketMessage.data` to `WebSocketMessage.body` (#17)

### feature

- documentation



## v11.6.0 / _(2024-02-02)_
Maintenance

### breakingChange

- remove `NetCoreServerExtension.GetBearer()` method.

### feature

- `Controller.GetJwt()` is now virtual and can be overrided in subclass.
- documentation



## v11.5.0 / _(2024-01-14)_
Maintenance

### breakingChange

- rename `SimpleW.SetTokenWebUserCallback()` method to `SimpleW.SetToken()` and reorder parameters (#3).
- rename `Controller.OnBeforeHandler()` method to `Controller.OnBeforeMethod()`.

### fix

- fix(AutoIndex): do not show ".." in root path (#10).

### feature

- feature(WebSocket): handle multiple socket endpoints and not just once (#9).
- documentation



## v11.4.0 / _(2024-01-04)_
Maintenance

### feature

- property `RegExpEnabled` must be explicitly enabled to allow regular expression in route path (#2).
- refactor(Router): use `Dictionnary<Key, Route>` when `RegExpEnabled` is false, performances improvement (#1)



## v11.3.3 / _(2023-12-24)_
Maintenance

### feature

- update nuget package settings


## v11.3.2 / _(2023-12-23)_
Maintenance

### feature

- update nuget package settings



## v11.3.1 / _(2023-12-23)_
Maintenance

### fix

- fix wrong label and status for `OnWsDisconnected` logging



## v11.3.1 / _(2023-12-23)_
Maintenance

### fix

- fix wrong label and status for `OnWsDisconnected` logging

### feature

- add release-notes
- enhance logging



## v11.3.0 / _(2023-12-15)_
Maintenance

### breakingChange

- remove `Prefix` property from `RouteAttribute` class

### feature

- add new `AutoIndex` property to list documents when defaultDocument does not exists
- add new property `RegExpEnabled` to force Router handle regular expression in Routes



## v11.2.0 / _(2023-12-09)_
Maintenance

### feature

- sync with upstream (NetCoreServer fix websocket closing)
- split `Route` with a new `Router` class
- rename `ObjectMethodExecutor` to `ControllerMethodExecutor`
- use `StringComparison.OrdinalIgnoreCase`



## v11.1.0 / _(2023-11-07)_
Maintenance

### feature

- clean code
- add documentation
- add license
- include LitJWT sources in projet files



## v11.0.0 / _(2023-11-01)_
Major release

### fix

- fix huge performances degradation due to old `Trace.Trace*()` methods



## v10.0.0 / _(2023-10-22)_
Maintenance

### breakingChange

- rename `AddApiContent()` to `AddDynamicContent()`



## v9.0.1 / _(2023-10-22)_
Maintenance

### fix

- throw error on starting static server when containing file which size is 0

### feature

- reorganize `CompileHandler()` method
- refactor `ObjectMethodExecutor.Controllers()`
- add some check to `AddApiContent()` and `AddWebSocketContent()` methods
- refactor `RouteAttribute.SetPrefix()`
- clean code



## v9.0.0 / _(2023-10-12)_
Maintenance

### feature

- refactor `mimeTable`
- add NetCoreServer Official Readme
- sync with upstream (HttpMultipartDataParser to v8.2.0)



## v8.1.2 / _(2023-10-12)_
Maintenance

### feature

- compliant to OpenTelemetry http semantic convention



## v8.1.1 / _(2023-10-12)_
Maintenance

### feature

- convert old trace to `system.diagnostics.Activity` for OpenTelemetry



## v8.1.0 / _(2023-10-12)_
Maintenance

### feature

- preliminary support of `system.diagnostics.Activity` for OpenTelemetry



## v8.0.8 / _(2023-08-17)_
Maintenance

### feature

- change scope from protected to public for `Controller.MakeResponse*()`



## v8.0.7 / _(2023-08-16)_
Maintenance

### feature

- add new `MakeDownloadResponse(MemoryStream content)`



## v8.0.6 / _(2023-05-15)_
Maintenance

### breakingChange

- change `MakeRedirectResponse()` scope to private



## v8.0.5 / _(2023-05-15)_
Maintenance

### feature

- add new helper `Controller.MakeRedirectResponse()`



## v8.0.4 / _(2023-03-30)_
Maintenance

### feature

- clean code



## v8.0.3 / _(2023-03-29)_
Maintenance

### feature

- support `DateOnly` in `Controller.Method()` parameter



## v8.0.2 / _(2023-03-19)_
Maintenance

### feature

- sync with upstream (Newtonsoft v13.0.3)
- `BodyMap/JsonMap/BodyMapAnonymous` : add new json custom converter for hh:mm timeonly



## v8.0.1 / _(2023-02-16)_
Maintenance

### feature

- add new `Controller.MakeResponse()`



## v8.0.0 / _(2023-01-25)_
Major release

### breakingChange

- refactor SimpleW with `BodyMap()`, `BodyMapAnonymous()` and `BodyFile()`

### feature

- comment



## v7.0.0 / _(2022-12-01)_
Major release

### feature

- sync with upstream (NetCoreServer v7.0.0)
- sync with upstream (LitJWT v2.0.2)
- sync with upstream (Newtonsoft v13.0.2)
- retargeting to NET7



## v6.2.4 / _(2022-11-30)_
Maintenance

### feature

- uniformize http and websocket log



## v6.2.3 / _(2022-11-30)_
Maintenance

### feature

- comment
- replace special char `"` in logging url



## v6.2.1 / _(2022-10-20)_
Maintenance

### fix

- logging error and exception



## v6.2.0 / _(2022-10-05)_
Maintenance

### feature

- refactor `Controller.GetWebUser()` into `SetWebUser()` and `JwtToWebUser()`
- support `JWT` in `WebSocket` connexion



## v6.1.0 / _(2022-10-04)_
Maintenance

### feature

- refactor `SimpleWServer.AddWebSocketContent()`
- support `JWT` in `WebSocket`



## v6.0.0 / _(2022-10-02)_
New Major Version

### fix

- fix null exception in `Controller.GetJwt()` when parsing request url

### feature

- support `Websocket`
- support `Route` for websocket
- refactor `SimpleWSession/Controller` with `(SimpleWServer)Session.Server`


## v5.0.0 / _(2022-09-30)_
New Major Version

### breakingChange

- rename `AddRESTContent` to `AddApiContent`

### feature

- remove exception message output when http 500 error



## v4.4.5 / _(2022-09-28)_
Maintenance

### feature

- sync with upstream (NetCoreServer v6.6.0)
- sync with upstream (Http-Multipart-Data-Parser v7.0.0)



## v4.4.4 / _(2022-09-27)_
Maintenance

### feature

- support CORS
- add new `HttpResponse.MakeCORSResponse()` method



## v4.4.3 / _(2022-08-29)_
Maintenance

### fix

- replace `X-Scheme` header by `X-Forwarded-Proto`

### feature

- handle `X-Forwarded-Host` header in log



## v4.4.2 / _(2022-08-24)_
Maintenance

### feature

- support `X-Scheme` request header for logging



## v4.4.1 / _(2022-08-24)_
Maintenance

### feature

- log full request url for file in cache and normalize log url
- log real remote ip
- refactor `Route` with the new `FQURL()` method



## v4.4.0 / _(2022-08-24)_
Maintenance

### fix

- `shouldSerializeContractResolver()` handle nested class



## v4.3.2 / _(2022-08-12)_
Maintenance

### fix

- sync with upstream (NetCoreServer v6.5.0 fix websocket regression)



## v4.3.1 / _(2022-08-12)_
Maintenance

### feature

- add new parameter `description` to `RouteAttribute`



## v4.3.0 / _(2022-08-11)_
Maintenance

### feature

- sync with upstream (NetCoreServer v6.4.0 with Span/Memory)



## v4.2.8 / _(2022-07-29)_
Maintenance

### fix

- sync with upstream NetCoreServer (fix deadlock in websocker/wssession)
- sync with upstream NetCoreServer (Add HTTP cookie SameSite=Strict mode)

### feature

- comment
- add new parameter `excepts` to `SimpleW.AddRESTContent()` to exclude controllers
- support wildcard in `RouteAttribute`



## v4.2.7 / _(2022-06-28)_
Maintenance

### feature

- sync with upstream package LitJWT from v1.2.0 to v2.0.1



## v4.2.6 / _(2022-06-28)_
Maintenance

### breakingChange

### feature

- enhance http logging (time, status, user_agent...)



## v4.2.5 / _(2022-06-14)_
Maintenance

### feature

- add new parameter `expiration` to `NetCoreServerExtension.CreateJwt()` to control `JWT` expiration



## v4.2.4 / _(2022-04-27)_
Maintenance

### feature

- enhance http logging (time, status, user_agent...)



## v4.2.3 / _(2022-04-27)_
Maintenance

### feature

- add new paremeter `refresh` in `CreateJwt()` to control how `Session` should refresh the underlying 'IWebUser'



## v4.2.2 / _(2022-04-07)_
Maintenance

### breakingChange

- rename `NetCoreServerExtension.PostMap()` to `NetCoreServerExtension.JsonMap()`



## v4.2.1 / _(2022-04-07)_
Maintenance

### breakingChange

- rename `NetCoreServerExtension.GetBearerToken()` to `NetCoreServerExtension.GetBearer()`



## v4.2.0 / _(2022-04-04)_
Maintenance

### feature

- replace logging `console.log` by `system.diagnostics`



## v4.1.0 / _(2022-03-22)_
Maintenance

### breakingChange

- change some method scope of Route class to private
- rename `Route.Parse()` to `Route.ParseQueryString()`

### feature

- `JWT` HTTP Header can be override by a `jwt` querystring in url
- comment
- add new `NetCoreServerExtension.CreateJwt(IWebUser webuser)`
- refactor `ValidateJwt` with Generic
- refactor and simplify `TokenWebUser` class



## v4.0 / _(2022-03-21)_
New Major Version

### breakingChange

- rename class `Controller` to `ControllerBase`

### feature

- add new parameter `TokenExpiration` to `TokenWebUser`



## v3.2.2 / _(2022-03-20)_
Maintenance

### breakingChange

- rename `DelegateSetTokenWebUser(string login=null)` to `DelegateSetTokenWebUser(Guid id = new Guid())`



## v3.1.2 / _(2022-03-10)_
Maintenance

### fix

- ignore case when parsing http header authorization



## v3.1.1 / _(2022-03-08)_
Maintenance

### feature

- add new ControllerBase `MakeForbiddenResponse()` and `MakeAccessResponse()`



## v3.1.0 / _(2022-02-22)_
Maintenance

### feature

- replace `InvariantCulture` with `Ordinal`
- remove `JsonSerializerSettingsDefaultCulture` from `NetCoreServerExtension.PostMap()`
- enhance exception message in `NetCoreServerExtension.PostMap()`
- add comment



## v3.0.0 / _(2022-02-21)_
Maintenance

### feature

- retargeting to NET6



## v2.3.0 / _(2022-02-11)_
Maintenance

### feature

- add `Http-Multipart-Data-Parser`



## v2.2.1 / _(2022-02-03)_
Maintenance

### fix

- remove debug message



## v2.2 / _(2022-02-03)_
Maintenance

### fix

- fix NetCoreServer `FileCache.InsertFileInternal()` `ReadAllBytes()` error



## v2.1.1 / _(2022-01-31)_
Maintenance

### fix

- fix correct timestamp in console log



## v2.1 / _(2022-01-30)_
Maintenance

### fix

- fix netcoresever `FileCache`
- fix compressTypes in `ControllerBase.SendResponseAsync()`



## v2.0 / _(2022-01-23)_
New Major Version

### feature

- sync with upstream (NetCoreServer v6.1.0)



## v1.1.1 / _(2022-01-03)_
Maintenance

### refactor

- refactor `SimpleWServer.AddWebSocketContent()`



## v1.1.0 / _(2021-12-26)_
Initial nuget package release

### breakingChange

- rename `PostUpdate()` to `PostMap()`



## v1.0.15 / _(2021-12-16)_
Maintenance

### feature

- support Guid parameter in `Controller.Method()`



## v1.0.14 / _(2021-12-16)_
Maintenance

### fix

- parameter null converter in `Controller.Method()`



## v1.0.12 / _(2021-11-10)_
Initial stable release

### features

- serve Statics Files
- serve REST API
- routes
- set default document
- set custom mime type
- log with console.writeline

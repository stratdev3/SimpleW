# Serve Static Files

Not only can you serve all your static files, but SimpleW is also great at serving your JavaScript applications — whether they're built with Vue, React, or anything else.

That's the goal of the [`StaticFilesModule`](../reference/staticfilesmodule.md).

## Feature

The module maps incoming URLs to files in a configured directory and serves them from disk or memory cache, with support for directory listings and partial content requests, as shown below.

```text
Incoming request path
      |
      v
Prefix match?
  | no
  v
next route / 404

  yes
   |
   v
Map URL to file path
   |
   v
File exists?
  | no -------------------------> 404 or auto-index
  |
  yes
   |
   v
Cache enabled?
  | yes --> serve cached entry / refresh via watcher
  | no  --> read from disk
   |
   v
Range header?
  | yes --> Partial Content
  | no  --> Full file
   |
   v
Response sent
```


## Configuration options

| Option name | Default value | Description |
|------------|---------------|-------------|
| `Path` | `""` | Required path of the directory to serve. |
| `Prefix` | `"/"` | URL prefix used to serve the directory. |
| `Host` | `null` | Optional host constraint for the module. |
| `DefaultDocument` | `"index.html"` | Document served for directory requests. |
| `AutoIndex` | `false` | Generate a directory listing when no default document exists. |
| `Authorize` | `null` | Optional callback returning `Allowed`, `Challenge`, or `Forbidden`. |
| `StreamFilesAboveBytes` | 4 MiB | Stream source files above this size and exclude them from the RAM cache. `null` disables the threshold. |
| `MemoryCache.Enabled` | `false` | Keep eligible file contents in server RAM. |
| `MemoryCache.WatchForChanges` | `false` | Invalidate cached entries on filesystem changes when memory caching is enabled. |
| `MemoryCache.Timeout` | `null` | Absolute RAM cache lifetime. `null` means no expiration. |
| `MemoryCache.MaxTotalBytes` | 256 MiB | Maximum cached bytes, including compressed variants. |
| `MemoryCache.MaxEntries` | `10_000` | Maximum number of cached files. |
| `HttpCache.Mode` | `Auto` | HTTP cache policy; automatically uses `NoCache` without `Authorize`, or `NoStore` with it. |
| `HttpCache.Scope` | `Auto` | HTTP cache scope for `MaxAge` mode. |
| `HttpCache.MaxAge` | `null` | HTTP cache lifetime, only allowed in `MaxAge` mode. |
| `CompressedDiskCache` | `false` | Generate compressed variants next to source files. |

For example, to change the default document:

```csharp
options.DefaultDocument = "maintenance.html";
```

See the [complete option reference](../reference/staticfilesmodule.md) for validation rules and cache behavior.


## Minimal example

To serve static files with very few lines of code :

```csharp
using System;
using System.Net;
using SimpleW;
using SimpleW.Modules;

namespace Sample {
    class Program {

        static async Task Main() {

            // debug log
            Log.SetSink(Log.ConsoleWriteLine, LogLevel.Debug);

            // listen to all IPs port 2015
            var server = new SimpleWServer(IPAddress.Any, 2015);

            // use the StaticFilesModule
            server.UseStaticFilesModule(options => {
                options.Path = @"C:\www\spa\";                          // serve your files located here
                options.Prefix = "/";                                   // to "/" endpoint
                options.MemoryCache.Enabled = true;                     // use RAM to store file cache
                options.MemoryCache.WatchForChanges = true;             // refresh cache on file change
                options.AutoIndex = true;                               // enable autoindex if no index.html exists in the directory
            });

            // run server
            await server.RunAsync();
        }
    }
}
```

Then just point your browser to http://localhost:2015/.

Note : if `AutoIndex` is false and the directory does not contain a default document `index.html`, an http 404 error will return.

Note : on Windows, the Firewall can block this simple console app even if exposed on localhost and port > 1024. You need to allow access otherwise you will not reach the server.


## Multiple Directories

SimpleW can handle multiple directories as soon as they are declared under different endpoints.

```csharp
using System;
using System.Net;
using SimpleW;
using SimpleW.Observability;
using SimpleW.Modules;

namespace Sample {
    class Program {

        static async Task Main() {

            // debug log
            Log.SetSink(Log.ConsoleWriteLine, LogLevel.Debug);

            // listen to all IPs port 2015
            var server = new SimpleWServer(IPAddress.Any, 2015);

            // serve directories/endpoints
            server.UseStaticFilesModule(options => {
                options.Path = @"C:\www\frontend\";
                options.Prefix = "/";
                options.MemoryCache.Enabled = true;
                options.MemoryCache.WatchForChanges = true;
            });
            server.UseStaticFilesModule(options => {
                options.Path = @"C:\www\public\";
                options.Prefix = "/public/";
                options.MemoryCache.Enabled = true;
                options.MemoryCache.WatchForChanges = true;
            });

            await server.RunAsync();
        }
    }
}
```


## Server memory cache

By default, the `StaticFilesModule()` serves directories/files from disk to each request.
To enable the server's memory cache, set `MemoryCache.Enabled = true`. Its default is `false`. Invalidation is configured separately using `MemoryCache.WatchForChanges` (default `false`) and `MemoryCache.Timeout` (default `null`, no expiration). These options do not configure HTTP cache headers.

The following example keeps eligible file contents in server RAM for up to one day, while browsers must revalidate before reuse:

```csharp
// serve statics files
server.UseStaticFilesModule(options => {
    options.Path = @"C:\www\";                      // serve your files located here
    options.Prefix = "/";                           // to "/" endpoint
    options.MemoryCache.Enabled = true;
    options.MemoryCache.WatchForChanges = true;
    options.MemoryCache.Timeout = TimeSpan.FromDays(1);     // server RAM lifetime only
    options.StreamFilesAboveBytes = 4 * 1024 * 1024;        // stream larger source files; exclude them from RAM cache
    options.MemoryCache.MaxTotalBytes = 256 * 1024 * 1024;  // at most 256 MiB in memory
    options.MemoryCache.MaxEntries = 10_000;                // at most 10,000 cached files
});
```

The memory cache has two capacity limits, while a separate streaming threshold determines which source files can be admitted:

| Option | Default | Description |
| --- | ---: | --- |
| `StreamFilesAboveBytes` | 4 MiB | Source files strictly above this size are streamed and excluded from the RAM cache. |
| `MemoryCache.MaxTotalBytes` | 256 MiB | Maximum total size of the in-memory cache, including compressed variants. |
| `MemoryCache.MaxEntries` | 10,000 | Maximum number of files stored in the in-memory cache. |

Set any of these options to `null` to remove that limit. Nonpositive values for `MemoryCache.MaxTotalBytes` and `MemoryCache.MaxEntries` are also normalized to `null`. For `StreamFilesAboveBytes`, zero streams all nonempty source files and negative values are rejected.

A file exactly at the threshold may be read into memory; it is retained only when the cache is enabled and its budget permits it. Without memory caching, the buffer is only used for the response. Above the threshold, compressed disk variants are also streamed, even when compression makes them smaller than the threshold. This does not affect the browser's HTTP cache policy.

::: tip NOTE
When both `MemoryCache.Enabled` and `MemoryCache.WatchForChanges` are true, a filesystem watcher invalidates entries on changes to all file names, including in subdirectories. There is no public watch filter. If the requested watcher cannot start, module installation fails instead of silently retaining entries without filesystem invalidation.
Watcher invalidation does not invalidate browser or shared HTTP caches.
:::

With memory caching enabled, choose an invalidation mode:

| `WatchForChanges` | `Timeout` | Behavior |
| --- | --- | --- |
| `false` | `null` | No automatic invalidation |
| `true` | `null` | Invalidate on filesystem changes |
| `false` | Positive duration | Expire after the configured lifetime |
| `true` | Positive duration | Invalidate on change or expiration, whichever happens first |

For example, to keep files until they change without a time limit:

```csharp
options.MemoryCache.Enabled = true;
options.MemoryCache.WatchForChanges = true;
options.MemoryCache.Timeout = null;
```

A timeout is absolute from insertion and is not renewed on reads. If specified, it must be strictly positive, even when caching is disabled. Without either invalidation mechanism, cached files may remain stale, but entries are still evicted when needed to satisfy capacity limits. The module releases its caches when disposed. Compressed RAM variants and cached directory listings follow the same invalidation settings. The internal path-kind cache remains separate with its five-second lifetime.

## HTTP cache

Configure HTTP caching separately using `options.HttpCache`. By default, files use `no-cache` without an `Authorize` callback, and `no-store` with one. These defaults are identical with memory caching enabled or disabled.

- `NoCache` allows storage but requires validation before reuse. File responses include `ETag` and `Last-Modified` so unchanged files can return `304` without transferring their contents.
- `NoStore` forbids HTTP storage, omits both validators and ignores conditional validation headers. It does not disable the server's memory or compressed disk caches.
- `MaxAge` allows reuse for a configured duration. `Private` restricts storage to private caches such as the browser; `Public` also permits shared caches.

For public assets with versioned names, configure a browser lifetime explicitly:

```csharp
server.UseStaticFilesModule(options => {
    options.Path = @"C:\www\assets";
    options.Prefix = "/assets";
    options.MemoryCache.Enabled = true;
    options.MemoryCache.WatchForChanges = true;
    options.MemoryCache.Timeout = TimeSpan.FromMinutes(10);
    options.HttpCache.Mode = StaticFilesHttpCacheMode.MaxAge;
    options.HttpCache.Scope = StaticFilesHttpCacheScope.Public;
    options.HttpCache.MaxAge = TimeSpan.FromDays(1);
});
```

The RAM lifetime is ten minutes; the HTTP lifetime is one day. `MaxAge` must be a nonnegative whole number of seconds and is only allowed in `MaxAge` mode. The policy is resolved at installation, not dynamically from subsequent option changes.

For protected files, leave `Mode.Auto` to get `no-store`. To deliberately allow private caching, select `MaxAge`, `Private` and an appropriate duration. Directory listings always use `no-cache` without `Authorize` or `no-store` with it, regardless of the file policy.

When migrating, enable the cache explicitly with `MemoryCache.Enabled = true`; setting `Timeout` alone no longer enables it. Enable `WatchForChanges` explicitly wherever filesystem invalidation is needed. The old watch-filter option has been removed without an alias. Capacity options are grouped as `MemoryCache.MaxTotalBytes` and `MemoryCache.MaxEntries`. Replace `MaxCachedFileBytes` with the module-level `StreamFilesAboveBytes`; use `null` for no threshold, not zero. Add an explicit HTTP policy wherever the previous automatic `max-age` behavior is desired. See the [complete option reference](../reference/staticfilesmodule.md#memory-cache-and-streaming) for migration and validation.

## Compressed disk cache

To avoid compressing the same static file on every request without keeping its content in memory, enable the compressed disk cache:

```csharp
server.UseStaticFilesModule(options => {
    options.Path = @"C:\www\";
    options.CompressedDiskCache = true;
});
```

The module generates gzip and Brotli variants on demand next to the original file, plus Zstandard on .NET 11 or above. When the source exceeds `StreamFilesAboveBytes`, its variants are streamed directly from disk regardless of their compressed size. Otherwise they may be buffered temporarily for the response. The compression extension is appended to the source name: `assets/app.js.br`, `assets/app.js.gz` or `assets/app.js.zst`. Stale variants are regenerated when the source modification date changes and remain available across server restarts.

Range requests always use the original uncompressed file.


## Range Requests (Streaming Support)

The `StaticFilesModule` automatically supports HTTP **Range requests** when serving files.
This means that clients can request only a portion of a file instead of downloading it entirely.

This feature is particularly important for video files such as `.mp4`.

Modern browsers use Range requests to :
- Start playback instantly
- Jump (seek) to a specific timestamp
- Avoid downloading the full file

With SimpleW, this works out of the box :

```csharp
server.UseStaticFilesModule(options => {
    options.Path = @"C:\videos\";
    options.Prefix = "/videos/";
});
```

Then :

```
http://localhost:2015/videos/movie.mp4
```

The video will :
- Start immediately
- Allow seeking
- Use efficient partial downloads


## How to serve a Vue app

This section shows how to serve a Vue.js application.

First, create your vue/vite application :

```bash
$ npm create vite@latest my-vue-app

> npx
> create-vite my-vue-app
│
◇  Select a framework:
│  Vue
│
◇  Select a variant:
│  JavaScript
│
◇  Use rolldown-vite (Experimental)?:
│  No
│
◇  Install with npm and start now?
│  Yes
│
◇  Scaffolding project in C:\www\toto\myapp\my-vue-app...
│
◇  Installing dependencies with npm...

added 35 packages, and audited 36 packages in 5s

6 packages are looking for funding
  run `npm fund` for details

found 0 vulnerabilities
│
◇  Starting dev server...

> my-vue-app@0.0.0 dev
> vite

  VITE v7.1.12  ready in 397 ms

  ➜  Local:   http://localhost:5173/
  ➜  Network: use --host to expose
  ➜  press h + enter to show help
```

Node will create all files and start serving the application using its own built-in web server.
But we want SimpleW to serve the application in production mode.

So, build the application release :

```bash
$ cd my-vue-app
$ npm run build

> my-vue-app@0.0.0 build
> vite build

vite v7.1.12 building for production...
✓ 16 modules transformed.
dist/index.html                  0.46 kB │ gzip:  0.29 kB
dist/assets/index-CIkLTZfM.css   1.26 kB │ gzip:  0.64 kB
dist/assets/index-Cc-rvdMb.js   61.31 kB │ gzip: 24.69 kB
✓ built in 424ms
```

To get the location of the dist files, run :

```bash
$ pwd
> C:\www\my-vue-app\dist
```

Now, we will serve this directory using the `StaticFilesModule` module of SimpleW :

```csharp
using System;
using System.Net;
using SimpleW;
using SimpleW.Observability;
using SimpleW.Modules;

namespace Sample {
    class Program {

        static async Task Main() {

            // debug log
            Log.SetSink(Log.ConsoleWriteLine, LogLevel.Debug);

            // listen to all IPs port 2015
            var server = new SimpleWServer(IPAddress.Any, 2015);

            server.UseStaticFilesModule(options => {
                options.Path = @"C:\www\my-vue-app\dist\";      // serve your files located here
                options.Prefix = "/";                           // to "/" endpoint
                options.MemoryCache.Enabled = true;             // enable cache
                options.MemoryCache.WatchForChanges = true;     // refresh cache on file change
                options.AutoIndex = true;                       // enable autoindex if no index.html exists in the directory
            });

            // run server
            await server.RunAsync();
        }
    }
}
```

Open your browser to http://localhost:2015/ and you will see your vue.js app.

::: tip NOTE
You can update any files in this directory without having to reload SimpleW.
:::


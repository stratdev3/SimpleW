# HttpResponse

This class is used to build a response which will be sent to the client.

As already said in the [guide](../guide/response#_2-httpresponse-fine‐grained-control), a `Response` can be returned by a `Controller` method
and it will be sent async to the client.

This class exposes a **fluent API**, which means you can chain all its methods :

```csharp
Response.Status(200)
        .AddHeader("key", "value")
        .Text("Hello World");
```


## Constructor

```csharp
/// <summary>
/// Constructor
/// </summary>
/// <param name="session"></param>
/// <param name="bufferPool"></param>
public HttpResponse(HttpSession session, ArrayPool<byte> bufferPool)
```

::: danger
Never instantiate your own `HttpResponse`; this is already handled by [`HttpSession`](./httpsession.md#response) in the proper way ([GC](https://en.wikipedia.org/wiki/Garbage_collection_(computer_science)) friendly).
:::


## Status

```csharp
/// <summary>
/// Set Status
/// </summary>
/// <param name="statusCode">default: 200</param>
/// <param name="statusText">default: "OK"</param>
/// <returns></returns>
public HttpResponse Status(int statusCode, string? statusText = null)
```


## ContentType

```csharp
/// <summary>
/// Set ContentType
/// </summary>
/// <param name="contentType"></param>
/// <returns></returns>
public HttpResponse ContentType(string contentType)
```


## ContextTypeFromExtension

```csharp
/// <summary>
/// Set ContentType from a file extension (e.g: ".html")
/// </summary>
/// <param name="extension"></param>
/// <returns></returns>
public HttpResponse ContextTypeFromExtension(string extension)
```


## AddHeader

```csharp
/// <summary>
/// Add Header
/// </summary>
/// <param name="name"></param>
/// <param name="value"></param>
/// <returns></returns>
public HttpResponse AddHeader(string name, string value)
```


## Body

```csharp
/// <summary>
/// Set Body from byte[] (borrowed stable, array-backed)
/// </summary>
/// <param name="body"></param>
/// <param name="contentType"></param>
/// <returns></returns>
public HttpResponse Body(byte[] body, string? contentType = "application/octet-stream")
```

```csharp
/// <summary>
/// Set Body from ArraySegment (borrowed stable, array-backed, supports offset/len)
/// </summary>
/// <param name="body"></param>
/// <param name="contentType"></param>
/// <returns></returns>
public HttpResponse Body(ArraySegment<byte> body, string? contentType = "application/octet-stream")
```

```csharp
/// <summary>
/// Set Body from ReadOnlyMemory (borrowed stable if no owner provided)
/// If array-backed => store as Segment immediately
/// If not array-backed => store as Memory
/// </summary>
/// <param name="body"></param>
/// <param name="contentType"></param>
/// <returns></returns>
public HttpResponse Body(ReadOnlyMemory<byte> body, string? contentType = "application/octet-stream")
```

```csharp
/// <summary>
/// Set Body with explicit owner (zero-copy + safe lifetime)
/// </summary>
/// <param name="body"></param>
/// <param name="owner"></param>
/// <param name="contentType"></param>
/// <returns></returns>
public HttpResponse Body(ReadOnlyMemory<byte> body, IDisposable owner, string? contentType = "application/octet-stream")
```


## Byte ranges

In-memory bodies (`Body`, `Text`, `Html` and `Json`) ignore `Range` by default and do not automatically send `Accept-Ranges`. Call `EnableRanges()` on the response to enable single `Range: bytes=...` requests using the same parser as `File`:

```csharp
await session.Response.Body(data).EnableRanges().SendAsync();
```

The option can be set before or after the body and is cleared by `Reset()` for the next request. `File()` supports ranges automatically. The static files module explicitly enables ranges for buffered and cached files, including compressed variants; generated directory listings retain the default behavior.

For memory bodies with ranges enabled, ranges apply to `GET` responses that would otherwise return `200`. These responses advertise `Accept-Ranges: bytes`. A valid range produces `206`, `Content-Range` and the partial `Content-Length`, without copying the complete body. Existing file handling is preserved.

Closed ranges (`bytes=0-9`), open-ended ranges (`bytes=100-`) and suffixes (`bytes=-100`) are supported. The existing parser's rules are unchanged: unsatisfiable ranges return `416` with `Content-Range: bytes */N`; malformed or unsupported ranges return `400`. This extension does not add `If-Range` validation.

Partial responses are not automatically compressed. If the application explicitly supplies an already-encoded body and `Content-Encoding`, offsets refer to those encoded bytes. A custom full `Content-Length` is recalculated when a range or range error changes the response body. An explicitly supplied body owner remains owned by the response and is disposed after sending.


## Text

```csharp
/// <summary>
/// Set UTF-8 text Body (owned pooled buffer)
/// </summary>
/// <param name="body"></param>
/// <param name="contentType"></param>
/// <returns></returns>
public HttpResponse Text(string body, string contentType = "text/plain; charset=utf-8")
```


## Json

```csharp
/// <summary>
/// Set JSON Body serialized into pooled buffer
/// </summary>
/// <typeparam name="T"></typeparam>
/// <param name="value"></param>
/// <param name="contentType"></param>
/// <returns></returns>
public HttpResponse Json<T>(T value, string contentType = "application/json; charset=utf-8")
```


## File

```csharp
/// <summary>
/// Set File Body
/// </summary>
/// <param name="path"></param>
/// <param name="contentType"></param>
/// <returns></returns>
public HttpResponse File(string path, string? contentType = null)
```

```csharp
/// <summary>
/// Set File Body from FileInfo (avoids re-stat / allows caller to pre-validate)
/// </summary>
/// <param name="fi"></param>
/// <param name="contentType"></param>
/// <returns></returns>
/// <exception cref="ArgumentNullException"></exception>
public HttpResponse File(FileInfo fi, string? contentType = null)
```


## Compression

```csharp
/// <summary>
/// Configure compression policy for this response
/// </summary>
/// <param name="mode"></param>
/// <param name="minSize"></param>
/// <param name="level"></param>
/// <returns></returns>
public HttpResponse Compression(ResponseCompressionMode mode, int? minSize = null, CompressionLevel? level = null)
```


## NoCompression

```csharp
/// <summary>
/// Convenience: disable compression for this response
/// </summary>
public HttpResponse NoCompression()
```


## DisableTelemetry

```csharp
public HttpResponse DisableTelemetry()
```

Disables SimpleW HTTP traces and request/response metrics for the current exchange while preserving logs. Returns the same response for fluent chaining:

```csharp
server.MapGet("/health", (HttpSession session) =>
    session.Response.DisableTelemetry().Text("OK"));
```

Call it before sending the response, preferably in middleware before the handler when excluding a path. Measurements already emitted cannot be retracted. The flag resets for the next request on the connection and does not change the server-wide telemetry configuration.

See [excluding individual requests](../guide/observability.md#excluding-individual-requests).


## SendAsync

```csharp
/// <summary>
/// Send the response now
/// </summary>
/// <returns></returns>
public async ValueTask SendAsync()
```

This is the proper way of sending data to a client when you want to do it on your own.


## DefaultContentType

```csharp
/// <summary>
/// Get Content Type from a file extension (e.g: ".html")
/// </summary>
/// <param name="extension"></param>
/// <returns></returns>
public static string DefaultContentType(string extension)
```

## DefaultStatusText

```csharp
/// <summary>
/// Get the Default Status Text for a status code
/// </summary>
/// <param name="code"></param>
/// <returns></returns>
public static string DefaultStatusText(int code)
```

## Cookies

```csharp
/// <summary>
/// Set a Cookie
/// So tell client to create a cookie on its side
/// </summary>
/// <param name="name"></param>
/// <param name="value"></param>
/// <param name="options"></param>
/// <returns></returns>
public HttpResponse SetCookie(string name, string value, in CookieOptions options = default)
```

```csharp
/// <summary>
/// Delete a Cookie
/// So tell client to delete the cookie on its side
/// </summary>
/// <param name="name"></param>
/// <param name="path"></param>
/// <param name="domain"></param>
/// <returns></returns>
public HttpResponse DeleteCookie(string name, string? path = "/", string? domain = null)
```

```csharp
/// <summary>
/// Clear all Cookies
/// clear cookies here, so no cookie will be written in the response
/// </summary>
/// <returns></returns>
public HttpResponse ClearCookies()
```


## Aliases

The following methods provide a convenient way for the [common response](../guide/response.md#helpers).

```csharp
/// <summary>
/// Not Found 404
/// </summary>
/// <param name="body"></param>
/// <returns></returns>
public HttpResponse NotFound(string? body = null)
```

```csharp
/// <summary>
/// Internal Server Error 500
/// </summary>
/// <param name="body"></param>
/// <returns></returns>
public HttpResponse InternalServerError(string? body = null)
```

```csharp
/// <summary>
/// Redirect 302
/// </summary>
/// <param name="url"></param>
/// <returns></returns>
public HttpResponse Redirect(string url)
```

```csharp
/// <summary>
/// Unauthorized 401
/// </summary>
/// <param name="body"></param>
/// <returns></returns>
public HttpResponse Unauthorized(string? body = null)
```

```csharp
/// <summary>
/// Forbidden 403
/// </summary>
/// <param name="body"></param>
/// <returns></returns>
public HttpResponse Forbidden(string? body = null)
```

```csharp
/// <summary>
/// Attachment
/// </summary>
/// <returns></returns>
public HttpResponse Attachment(string outputFilename)
```

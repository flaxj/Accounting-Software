using System.Collections.Concurrent;
using System.Text;
using AccountingSoftware.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AccountingSoftware.Web.Shared.Services;

/// <summary>
/// Hands generated content (CSV, HTML, book files) to the browser as a download. A component registers the bytes
/// and gets a short-lived URL served by the minimal API endpoint <c>/api/files/download/{token}</c>; navigating to
/// it (the <c>DownloadButton</c> component does) makes the browser save the file. No JavaScript is involved.
/// </summary>
public sealed class DownloadService
{
    private sealed record Entry(string FileName, string ContentType, byte[] Content, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    /// <summary>How long a registered download stays available.</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Registers content and returns the URL to navigate to.</summary>
    public string Register(byte[] content, string fileName, string contentType = "application/octet-stream")
    {
        Sweep();
        string token = Guid.NewGuid().ToString("N");
        _entries[token] = new Entry(SafeName(fileName), contentType, content, DateTimeOffset.UtcNow + Lifetime);
        return "/api/files/download/" + token;
    }

    /// <summary>Registers text (UTF-8, with a byte-order mark for CSV so spreadsheets detect the encoding).</summary>
    public string RegisterText(string text, string fileName, string contentType = "text/plain; charset=utf-8")
    {
        byte[] body = Encoding.UTF8.GetBytes(text);
        if (contentType.StartsWith("text/csv", StringComparison.OrdinalIgnoreCase)) body = Encoding.UTF8.GetPreamble().Concat(body).ToArray();
        return Register(body, fileName, contentType);
    }

    internal bool TryGet(string token, out string fileName, out string contentType, out byte[] content)
    {
        fileName = contentType = ""; content = Array.Empty<byte>();
        if (!_entries.TryGetValue(token, out var e) || e.Expires < DateTimeOffset.UtcNow) return false;
        (fileName, contentType, content) = (e.FileName, e.ContentType, e.Content);
        return true;
    }

    private void Sweep()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _entries) if (kv.Value.Expires < now) _entries.TryRemove(kv.Key, out _);
    }

    /// <summary>A file name without path or control characters.</summary>
    public static string SafeName(string? name)
    {
        name = Path.GetFileName((name ?? "").Trim());
        var cleaned = new string(name.Select(c => char.IsControl(c) || c is '"' or '\\' or '/' or ':' or '*' or '?' or '<' or '>' or '|' ? '_' : c).ToArray());
        return cleaned.Length == 0 ? "download" : cleaned;
    }

    /// <summary>MIME type for the common export formats.</summary>
    public static string ContentTypeOf(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".csv" => "text/csv; charset=utf-8",
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".txt" or ".txf" or ".qif" or ".ofx" => "text/plain; charset=utf-8",
        ".json" or ".book" => "application/json",
        ".pdf" => "application/pdf",
        _ => "application/octet-stream",
    };
}

/// <summary>An uploaded file held in memory until a component takes it.</summary>
public sealed record UploadedFile(string Name, string ContentType, byte[] Content)
{
    public long Size => Content.LongLength;
    /// <summary>The content as text (UTF-8, byte-order mark removed).</summary>
    public string Text => new UTF8Encoding(false).GetString(Content).TrimStart('\uFEFF');
}

/// <summary>
/// Receives files posted to the minimal API endpoint <c>/api/files/upload</c> (multipart form) and keeps them for a
/// few minutes under a token. Inside Blazor pages prefer the <c>FileUpload</c> component, which reads the file over
/// the circuit and needs neither this store nor a form post.
/// </summary>
public sealed class UploadStore
{
    private sealed record Entry(UploadedFile File, DateTimeOffset Expires);
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    /// <summary>Largest accepted upload in bytes (default 20 MB).</summary>
    public long MaxSize { get; set; } = 20 * 1024 * 1024;
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(10);

    public string Add(UploadedFile file)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _entries) if (kv.Value.Expires < now) _entries.TryRemove(kv.Key, out _);
        string token = Guid.NewGuid().ToString("N");
        _entries[token] = new Entry(file, now + Lifetime);
        return token;
    }

    /// <summary>Returns and removes an upload; null when the token is unknown or expired.</summary>
    public UploadedFile? Take(string token) =>
        _entries.TryRemove(token, out var e) && e.Expires >= DateTimeOffset.UtcNow ? e.File : null;
}

/// <summary>DI registration and endpoints of the shared library; called by the host.</summary>
public static class WebSharedExtensions
{
    /// <summary>
    /// Registers <see cref="BookHost"/> (singleton), <see cref="UserSession"/> and <see cref="ToastService"/> (scoped),
    /// <see cref="DownloadService"/> and <see cref="UploadStore"/> (singletons).
    /// </summary>
    public static IServiceCollection AddAccountingWebShared(this IServiceCollection services, BookHostOptions options, string contentRoot)
    {
        services.AddSingleton(options);
        services.AddSingleton(_ => new BookHost(options, contentRoot));
        services.AddSingleton<DownloadService>();
        services.AddSingleton<UploadStore>();
        services.AddScoped<UserSession>();
        services.AddScoped<ToastService>();
        return services;
    }

    /// <summary>
    /// Maps the minimal API endpoints: <c>GET /api/files/download/{token}</c>, <c>POST /api/files/upload</c>,
    /// <c>GET /api/book/download</c> (the open book file) and <c>GET /api/session/user</c> (remembers the chosen
    /// user in a cookie and returns to the page).
    /// </summary>
    public static IEndpointRouteBuilder MapAccountingWebShared(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/files/download/{token}", (string token, DownloadService downloads) =>
            downloads.TryGet(token, out var name, out var type, out var content)
                ? Results.File(content, type, name)
                : Results.NotFound("This download has expired. Create it again."));

        app.MapPost("/api/files/upload", async (HttpRequest request, UploadStore uploads) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest("Send the file as multipart/form-data.");
            var form = await request.ReadFormAsync();
            var file = form.Files.Count > 0 ? form.Files[0] : null;
            if (file is null || file.Length == 0) return Results.BadRequest("No file was sent.");
            if (file.Length > uploads.MaxSize) return Results.BadRequest($"The file is larger than {uploads.MaxSize / (1024 * 1024)} MB.");
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer);
            string token = uploads.Add(new UploadedFile(DownloadService.SafeName(file.FileName), file.ContentType ?? "application/octet-stream", buffer.ToArray()));
            return Results.Ok(new { token, name = DownloadService.SafeName(file.FileName), size = file.Length });
        }).DisableAntiforgery();

        app.MapGet("/api/book/download", (BookHost host) =>
        {
            if (!host.IsOpen) return Results.NotFound("No book is open.");
            var (name, content) = host.Export();
            return Results.File(content, "application/json", name);
        });

        app.MapGet("/api/session/user", (string? name, string? returnUrl, HttpContext http, BookHost host) =>
        {
            var user = host.Users.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));
            if (user is not null)
                http.Response.Cookies.Append(UserSession.CookieName, user.Name, new CookieOptions
                {
                    HttpOnly = true, IsEssential = true, SameSite = SameSiteMode.Lax, Expires = DateTimeOffset.UtcNow.AddDays(90), Path = "/",
                });
            // local redirects only
            string target = !string.IsNullOrEmpty(returnUrl) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//") && !returnUrl.StartsWith("/\\") ? returnUrl : "/";
            return Results.LocalRedirect(target);
        });

        return app;
    }
}

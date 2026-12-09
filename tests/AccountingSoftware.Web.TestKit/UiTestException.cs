namespace AccountingSoftware.Web.TestKit;

/// <summary>A test drove the page in a way that is not possible (control not found, ambiguous, disabled...).</summary>
public sealed class UiTestException : Exception
{
    public UiTestException(string message) : base(message) { }
}

/// <summary>A file a page offered for download (<c>DownloadButton</c> / <c>DownloadService</c>).</summary>
public sealed record DownloadedFile(string Url, string FileName, string ContentType, byte[] Content)
{
    /// <summary>The content as text (UTF-8, byte-order mark removed).</summary>
    public string Text => new System.Text.UTF8Encoding(false).GetString(Content).TrimStart('\uFEFF');
}

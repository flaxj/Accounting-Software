namespace AccountingSoftware.Web.Shared.Services;

public enum ToastLevel { Info, Success, Warning, Error }

/// <summary>A notification shown by the <c>ToastHost</c> in the layout.</summary>
public sealed record Toast(Guid Id, string Message, ToastLevel Level, DateTimeOffset Created, int Seconds);

/// <summary>Scoped (per circuit) queue of toast notifications. Inject it and call <see cref="Success"/> etc.</summary>
public sealed class ToastService
{
    private readonly List<Toast> _toasts = new();
    private readonly object _gate = new();

    /// <summary>Raised when a toast is added or removed.</summary>
    public event Action? Changed;

    public IReadOnlyList<Toast> Toasts { get { lock (_gate) return _toasts.ToList(); } }

    public Toast Show(string message, ToastLevel level = ToastLevel.Info, int seconds = 5)
    {
        var toast = new Toast(Guid.NewGuid(), message, level, DateTimeOffset.UtcNow, seconds);
        lock (_gate)
        {
            _toasts.Add(toast);
            while (_toasts.Count > 5) _toasts.RemoveAt(0);
        }
        Changed?.Invoke();
        return toast;
    }

    public void Info(string message) => Show(message, ToastLevel.Info);
    public void Success(string message) => Show(message, ToastLevel.Success);
    public void Warning(string message) => Show(message, ToastLevel.Warning, 8);
    /// <summary>Errors stay until dismissed.</summary>
    public void Error(string message) => Show(message, ToastLevel.Error, 0);
    public void Error(Exception ex) => Error(Errors.Friendly(ex));

    public void Dismiss(Guid id)
    {
        bool removed;
        lock (_gate) removed = _toasts.RemoveAll(t => t.Id == id) > 0;
        if (removed) Changed?.Invoke();
    }
}

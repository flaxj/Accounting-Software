using AccountingSoftware.Core;
using Microsoft.AspNetCore.Components;

namespace AccountingSoftware.Web.Shared.Services;

/// <summary>
/// Base class for pages and components that show book data. It injects <see cref="BookHost"/>,
/// <see cref="UserSession"/> and <see cref="ToastService"/>, re-renders when the book or the user changes (any
/// circuit), and offers <see cref="Try(Action{Book}, string?)"/> to run a mutation with friendly error handling.
/// <para>Override <see cref="OnBookChanged"/> to reload view models; it runs on the renderer's thread before the
/// re-render, on initialisation and after every change.</para>
/// </summary>
public abstract class BookComponentBase : ComponentBase, IDisposable
{
    [Inject] protected BookHost Host { get; set; } = default!;
    [Inject] protected UserSession User { get; set; } = default!;
    [Inject] protected ToastService Toasts { get; set; } = default!;

    private bool _subscribed;

    /// <summary>The message of the last failed <see cref="Try(Action{Book}, string?)"/>; bind it to a form's error area.</summary>
    protected string? Error { get; set; }

    /// <summary>True while a book is open.</summary>
    protected bool HasBook => Host.IsOpen;

    protected override void OnInitialized()
    {
        Host.Changed += HandleChanged;
        User.Changed += HandleChanged;
        _subscribed = true;
        SafeReload();
    }

    private void HandleChanged() => _ = InvokeAsync(() =>
    {
        SafeReload();
        StateHasChanged();
    });

    private void SafeReload()
    {
        try { OnBookChanged(); }
        catch (Exception ex) when (Errors.IsExpected(ex)) { Error = Errors.Friendly(ex); }
    }

    /// <summary>Reload cached view data here. Called on initialisation and whenever the book or user changed.</summary>
    protected virtual void OnBookChanged() { }

    /// <summary>Reads from the open book inside the gate.</summary>
    protected T Read<T>(Func<Book, T> query) => Host.Read(query);

    /// <summary>Reads from the open book, or returns <paramref name="fallback"/> when none is open.</summary>
    protected T ReadOr<T>(T fallback, Func<Book, T> query) => Host.ReadOrDefault(query, fallback);

    /// <summary>
    /// Runs a mutation as the signed-in user. Engine rule violations (<see cref="AccountingException"/>) and bad
    /// input do not crash the circuit: the message goes to <see cref="Error"/> (and a toast) and false is returned.
    /// </summary>
    protected bool Try(Action<Book> work, string? successMessage = null)
    {
        try
        {
            User.Execute(work);
            Error = null;
            if (successMessage is not null) Toasts.Success(successMessage);
            return true;
        }
        catch (Exception ex) when (Errors.IsExpected(ex))
        {
            Error = Errors.Friendly(ex);
            Toasts.Error(Error);
            return false;
        }
    }

    /// <summary>Like <see cref="Try(Action{Book}, string?)"/> for work that returns a value (default on failure).</summary>
    protected bool Try<T>(Func<Book, T> work, out T? result, string? successMessage = null)
    {
        try
        {
            result = User.Execute(work);
            Error = null;
            if (successMessage is not null) Toasts.Success(successMessage);
            return true;
        }
        catch (Exception ex) when (Errors.IsExpected(ex))
        {
            result = default;
            Error = Errors.Friendly(ex);
            Toasts.Error(Error);
            return false;
        }
    }

    /// <summary>Runs anything that may throw an expected error (a host operation, a read) with the same handling.</summary>
    protected bool TryRun(Action work, string? successMessage = null)
    {
        try
        {
            work();
            Error = null;
            if (successMessage is not null) Toasts.Success(successMessage);
            return true;
        }
        catch (Exception ex) when (Errors.IsExpected(ex))
        {
            Error = Errors.Friendly(ex);
            Toasts.Error(Error);
            return false;
        }
    }

    public virtual void Dispose()
    {
        if (!_subscribed) return;
        Host.Changed -= HandleChanged;
        User.Changed -= HandleChanged;
        _subscribed = false;
        GC.SuppressFinalize(this);
    }
}

using System.Reflection;
using AccountingSoftware.Web.Shared.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Routing;

namespace AccountingSoftware.Web.TestKit;

/// <summary>
/// The root component of an interactive test: what <c>Routes.razor</c> + <c>MainLayout.razor</c> are in the host,
/// reduced to the parts a page depends on. A real <see cref="Router"/> over the area assembly renders the page
/// that matches the current URL inside an <see cref="ErrorPanel"/> (the layout's error boundary), and one
/// <see cref="ToastHost"/> shows the toasts. The host's navigation, top bar and user switcher are not rendered.
/// </summary>
public sealed class TestApp : ComponentBase, IDisposable
{
    private ErrorPanel? _errors;

    /// <summary>CSS class of the element rendered when no page of the area matches the URL.</summary>
    public const string NotFoundClass = "testkit-not-found";

    /// <summary>The area assembly whose <c>@page</c> components are routable.</summary>
    [Parameter, EditorRequired] public Assembly AppAssembly { get; set; } = default!;

    /// <summary>More assemblies with routable pages (normally none).</summary>
    [Parameter] public IReadOnlyList<Assembly>? AdditionalAssemblies { get; set; }

    [Inject] private NavigationManager Nav { get; set; } = default!;

    protected override void OnInitialized() => Nav.LocationChanged += OnLocationChanged;

    // like MainLayout: a page that failed must not keep the error panel up after the user navigates away
    private void OnLocationChanged(object? sender, LocationChangedEventArgs e) => _ = InvokeAsync(() => { _errors?.Recover(); StateHasChanged(); });

    public void Dispose() => Nav.LocationChanged -= OnLocationChanged;

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "main");
        builder.AddAttribute(1, "class", "main testkit-app");
        builder.OpenComponent<Router>(2);
        builder.AddComponentParameter(3, nameof(Router.AppAssembly), AppAssembly);
        if (AdditionalAssemblies is { Count: > 0 })
            builder.AddComponentParameter(4, nameof(Router.AdditionalAssemblies), AdditionalAssemblies.Where(a => a != AppAssembly).Distinct().ToArray());
        builder.AddComponentParameter(5, nameof(Router.Found), (RenderFragment<RouteData>)(routeData => b =>
        {
            b.OpenComponent<ErrorPanel>(0);
            b.AddComponentParameter(1, nameof(ErrorPanel.ChildContent), (RenderFragment)(inner =>
            {
                // not keyed: as in the application, going from one URL of a page class to another keeps the
                // page instance and only sets its parameters
                inner.OpenComponent<RouteView>(0);
                inner.AddComponentParameter(1, nameof(RouteView.RouteData), routeData);
                inner.CloseComponent();
            }));
            b.AddComponentReferenceCapture(2, panel => _errors = (ErrorPanel)panel);
            b.CloseComponent();
        }));
#pragma warning disable CS0618 // the fragment form is all a test needs
        builder.AddComponentParameter(6, nameof(Router.NotFound), (RenderFragment)(b =>
        {
            b.OpenElement(0, "div");
            b.AddAttribute(1, "class", NotFoundClass);
            b.AddAttribute(2, "data-url", Nav.Uri);
            b.AddContent(3, "No page of this area matches " + Nav.Uri);
            b.CloseElement();
        }));
#pragma warning restore CS0618
        builder.CloseComponent();
        builder.CloseElement();

        builder.OpenComponent<ToastHost>(10);
        builder.CloseComponent();
    }
}

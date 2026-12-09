using AccountingSoftware.Audit;
using Microsoft.AspNetCore.Components;

namespace AccountingSoftware.Web.AuditUi.Steps;

/// <summary>Base class of the thirteen step panels of the engagement workspace.</summary>
public abstract class StepBase : ComponentBase
{
    [CascadingParameter] public AuditContext Ctx { get; set; } = default!;

    /// <summary>The workflow step this panel belongs to.</summary>
    protected abstract AuditStepId Step { get; }

    protected AuditEngagement E => Ctx.E;

    /// <summary>The step can be worked on now by the current user.</summary>
    protected bool Editable => Ctx.StepOpen(Step);

    /// <summary>Runs a change; returns the engine's message when it was refused, null on success.</summary>
    protected string? Do(Action<AuditService, AuditEngagement> work, string? success = null) =>
        Ctx.ActError(work, success);
}

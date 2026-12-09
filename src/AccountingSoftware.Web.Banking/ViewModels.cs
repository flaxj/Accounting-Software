using AccountingSoftware.Core;

namespace AccountingSoftware.Web.Banking;

/// <summary>A candidate row of the reconcile window, copied out of the engine session inside the book gate.</summary>
public sealed record ReconcileRowVm(Guid Id, DateOnly Date, string Num, string Description, string Account, Rational Amount, bool Marked, bool AfterStatement);

/// <summary>What an import wizard reports when it is finished.</summary>
public sealed record ImportOutcome(string Title, IReadOnlyList<string> Lines, IReadOnlyList<string> Warnings, IReadOnlyList<ImportLink>? Links = null);

/// <summary>A follow-up link offered after an import (for example "reconcile this account").</summary>
public sealed record ImportLink(string Text, string Href);

using WinFloat.Core.Models;

namespace WinFloat.Core.Services;

/// <summary>Tracks state and lifecycle metadata for a single floating view instance.</summary>
public sealed class FloatingSession
{
    public FloatingSession(SelectionResult selection, FloatingViewOptions options)
    {
        Id = Guid.NewGuid();
        Selection = selection;
        Options = options;
        CreatedAtUtc = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; }
    public SelectionResult Selection { get; }
    public FloatingViewOptions Options { get; }
    public DateTimeOffset CreatedAtUtc { get; }

    public bool IsVisible { get; set; } = true;
    public SourceState SourceState { get; set; } = SourceState.Active;
}

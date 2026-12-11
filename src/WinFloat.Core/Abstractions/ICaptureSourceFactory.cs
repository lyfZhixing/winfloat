using WinFloat.Core.Models;

namespace WinFloat.Core.Abstractions;

/// <summary>Factory for creating capture source instances from a selection result.</summary>
public interface ICaptureSourceFactory
{
    ICaptureSource Create(SelectionResult selection, FloatingViewOptions options);
}

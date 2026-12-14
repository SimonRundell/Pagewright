namespace Pagewright.Core.Commands;

/// <summary>
/// One undoable edit. DESIGN.md section 5 requires every model mutation to go through a command
/// so undo/redo is uniform — UI code must never mutate the model directly.
/// </summary>
public interface ICommand
{
    /// <summary>Short label for an undo/redo menu item, e.g. "Move shape".</summary>
    string Description { get; }

    void Execute();
    void Undo();
}

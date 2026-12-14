namespace Pagewright.Core.Commands;

/// <summary>Owns the undo/redo stacks for one document. Executing a new command clears the redo stack.</summary>
public sealed class CommandManager
{
    private readonly Stack<ICommand> _undoStack = new();
    private readonly Stack<ICommand> _redoStack = new();

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public event EventHandler? StackChanged;

    public void Execute(ICommand command)
    {
        command.Execute();
        _undoStack.Push(command);
        _redoStack.Clear();
        StackChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (!_undoStack.TryPop(out var command))
        {
            return;
        }

        command.Undo();
        _redoStack.Push(command);
        StackChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Redo()
    {
        if (!_redoStack.TryPop(out var command))
        {
            return;
        }

        command.Execute();
        _undoStack.Push(command);
        StackChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clears both stacks, e.g. after opening a new document.</summary>
    public void Reset()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        StackChanged?.Invoke(this, EventArgs.Empty);
    }
}

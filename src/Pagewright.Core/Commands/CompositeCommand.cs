namespace Pagewright.Core.Commands;

/// <summary>
/// Groups several commands into one undo/redo step — e.g. moving or deleting a multi-selection
/// should undo as one action, not one per frame. Executes in order, undoes in reverse order.
/// </summary>
public sealed class CompositeCommand : ICommand
{
    private readonly IReadOnlyList<ICommand> _commands;

    public string Description { get; }

    public CompositeCommand(IReadOnlyList<ICommand> commands, string description)
    {
        _commands = commands;
        Description = description;
    }

    public void Execute()
    {
        foreach (var command in _commands)
        {
            command.Execute();
        }
    }

    public void Undo()
    {
        for (var i = _commands.Count - 1; i >= 0; i--)
        {
            _commands[i].Undo();
        }
    }
}

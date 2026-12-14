using Pagewright.Core.Model;

namespace Pagewright.Core.Commands;

/// <summary>Adds a guide to a page, removing it again on undo.</summary>
public sealed class AddGuideCommand : ICommand
{
    private readonly Page _page;
    private readonly Guide _guide;

    public string Description => "Add guide";

    public AddGuideCommand(Page page, Guide guide)
    {
        _page = page;
        _guide = guide;
    }

    public void Execute() => _page.Guides.Add(_guide);

    public void Undo() => _page.Guides.Remove(_guide);
}

/// <summary>Removes a guide, restoring it at its original index on undo.</summary>
public sealed class RemoveGuideCommand : ICommand
{
    private readonly Page _page;
    private readonly Guide _guide;
    private int _index;

    public string Description => "Remove guide";

    public RemoveGuideCommand(Page page, Guide guide)
    {
        _page = page;
        _guide = guide;
    }

    public void Execute()
    {
        _index = _page.Guides.IndexOf(_guide);
        _page.Guides.Remove(_guide);
    }

    public void Undo() => _page.Guides.Insert(Math.Clamp(_index, 0, _page.Guides.Count), _guide);
}

/// <summary>Repositions an existing guide, undoable like any other drag (DESIGN.md section 5).</summary>
public sealed class SetGuidePositionCommand : ICommand
{
    private readonly Guide _guide;
    private readonly double _before;
    private readonly double _after;

    public string Description => "Move guide";

    public SetGuidePositionCommand(Guide guide, double before, double after)
    {
        _guide = guide;
        _before = before;
        _after = after;
    }

    public void Execute() => _guide.Position = _after;

    public void Undo() => _guide.Position = _before;
}

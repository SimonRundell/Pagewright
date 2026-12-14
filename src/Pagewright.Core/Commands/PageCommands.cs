using Pagewright.Core.Model;

namespace Pagewright.Core.Commands;

/// <summary>Inserts a page at a given index, removing it again on undo.</summary>
public sealed class InsertPageCommand : ICommand
{
    private readonly Publication _publication;
    private readonly int _index;
    private readonly Page _page;

    public string Description { get; }

    public InsertPageCommand(Publication publication, int index, Page page, string description = "Add page")
    {
        _publication = publication;
        _index = index;
        _page = page;
        Description = description;
    }

    public void Execute() => _publication.Pages.Insert(Math.Clamp(_index, 0, _publication.Pages.Count), _page);

    public void Undo() => _publication.Pages.Remove(_page);
}

/// <summary>Removes a page, restoring it at its original index on undo.</summary>
public sealed class RemovePageCommand : ICommand
{
    private readonly Publication _publication;
    private readonly Page _page;
    private int _index;

    public string Description => "Delete page";

    public RemovePageCommand(Publication publication, Page page)
    {
        _publication = publication;
        _page = page;
    }

    public void Execute()
    {
        _index = _publication.Pages.IndexOf(_page);
        _publication.Pages.Remove(_page);
    }

    public void Undo() => _publication.Pages.Insert(Math.Clamp(_index, 0, _publication.Pages.Count), _page);
}

/// <summary>Moves a page from one index to another (e.g. "move up"/"move down" by one), reversing on undo.</summary>
public sealed class MovePageCommand : ICommand
{
    private readonly Publication _publication;
    private readonly int _fromIndex;
    private readonly int _toIndex;

    public string Description => "Reorder page";

    public MovePageCommand(Publication publication, int fromIndex, int toIndex)
    {
        _publication = publication;
        _fromIndex = fromIndex;
        _toIndex = toIndex;
    }

    public void Execute() => Move(_fromIndex, _toIndex);

    public void Undo() => Move(_toIndex, _fromIndex);

    private void Move(int from, int to)
    {
        var page = _publication.Pages[from];
        _publication.Pages.RemoveAt(from);
        _publication.Pages.Insert(to, page);
    }
}

/// <summary>Changes the publication's page size/orientation (Publisher-style presets apply document-wide, not per page), restoring the previous values on undo.</summary>
public sealed class SetPageSizeCommand : ICommand
{
    private readonly Publication _publication;
    private readonly (double Width, double Height, Orientation Orientation) _before;
    private readonly (double Width, double Height, Orientation Orientation) _after;

    public string Description => "Change page size";

    public SetPageSizeCommand(Publication publication, double width, double height, Orientation orientation)
    {
        _publication = publication;
        _before = (publication.PageWidthPt, publication.PageHeightPt, publication.Orientation);
        _after = (width, height, orientation);
    }

    public void Execute() => Apply(_after);

    public void Undo() => Apply(_before);

    private void Apply((double Width, double Height, Orientation Orientation) size)
    {
        _publication.PageWidthPt = size.Width;
        _publication.PageHeightPt = size.Height;
        _publication.Orientation = size.Orientation;
    }
}

/// <summary>Adds a master page to the publication, removing it again on undo.</summary>
public sealed class AddMasterPageCommand : ICommand
{
    private readonly Publication _publication;
    private readonly MasterPage _masterPage;

    public string Description => "Add master page";

    public AddMasterPageCommand(Publication publication, MasterPage masterPage)
    {
        _publication = publication;
        _masterPage = masterPage;
    }

    public void Execute() => _publication.MasterPages.Add(_masterPage);

    public void Undo() => _publication.MasterPages.Remove(_masterPage);
}

/// <summary>Removes a master page, restoring it at its original index on undo. Callers are expected to have already confirmed no page still references it.</summary>
public sealed class RemoveMasterPageCommand : ICommand
{
    private readonly Publication _publication;
    private readonly MasterPage _masterPage;
    private int _index;

    public string Description => "Delete master page";

    public RemoveMasterPageCommand(Publication publication, MasterPage masterPage)
    {
        _publication = publication;
        _masterPage = masterPage;
    }

    public void Execute()
    {
        _index = _publication.MasterPages.IndexOf(_masterPage);
        _publication.MasterPages.Remove(_masterPage);
    }

    public void Undo() => _publication.MasterPages.Insert(Math.Clamp(_index, 0, _publication.MasterPages.Count), _masterPage);
}

/// <summary>Assigns (or clears) which master page a page uses, restoring the previous assignment on undo.</summary>
public sealed class SetPageMasterCommand : ICommand
{
    private readonly Page _page;
    private readonly Guid? _before;
    private readonly Guid? _after;

    public string Description => "Change page master";

    public SetPageMasterCommand(Page page, Guid? before, Guid? after)
    {
        _page = page;
        _before = before;
        _after = after;
    }

    public void Execute() => _page.MasterPageId = _after;

    public void Undo() => _page.MasterPageId = _before;
}

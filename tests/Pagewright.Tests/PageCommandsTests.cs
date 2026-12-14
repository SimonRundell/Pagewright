using Pagewright.Core.Commands;
using Pagewright.Core.Editing;
using Pagewright.Core.Model;
using Xunit;

namespace Pagewright.Tests;

public class PageCommandsTests
{
    [Fact]
    public void InsertPageCommand_UndoRemovesIt()
    {
        var publication = new Publication();
        var first = new Page();
        publication.Pages.Add(first);
        var inserted = new Page();
        var manager = new CommandManager();

        manager.Execute(new InsertPageCommand(publication, 1, inserted));
        Assert.Equal([first, inserted], publication.Pages);

        manager.Undo();
        Assert.Equal([first], publication.Pages);

        manager.Redo();
        Assert.Equal([first, inserted], publication.Pages);
    }

    [Fact]
    public void RemovePageCommand_UndoRestoresAtOriginalIndex()
    {
        var publication = new Publication();
        var a = new Page();
        var b = new Page();
        var c = new Page();
        publication.Pages.AddRange([a, b, c]);
        var manager = new CommandManager();

        manager.Execute(new RemovePageCommand(publication, b));
        Assert.Equal([a, c], publication.Pages);

        manager.Undo();
        Assert.Equal([a, b, c], publication.Pages);
    }

    [Fact]
    public void MovePageCommand_UndoReversesTheMove()
    {
        var publication = new Publication();
        var a = new Page();
        var b = new Page();
        var c = new Page();
        publication.Pages.AddRange([a, b, c]);
        var manager = new CommandManager();

        manager.Execute(new MovePageCommand(publication, 2, 0));
        Assert.Equal([c, a, b], publication.Pages);

        manager.Undo();
        Assert.Equal([a, b, c], publication.Pages);
    }

    [Fact]
    public void SetPageSizeCommand_UndoRestoresPreviousSizeAndOrientation()
    {
        var publication = new Publication { PageWidthPt = 612, PageHeightPt = 792, Orientation = Orientation.Portrait };
        var manager = new CommandManager();

        manager.Execute(new SetPageSizeCommand(publication, 842, 595, Orientation.Landscape));
        Assert.Equal((842, 595, Orientation.Landscape), (publication.PageWidthPt, publication.PageHeightPt, publication.Orientation));

        manager.Undo();
        Assert.Equal((612, 792, Orientation.Portrait), (publication.PageWidthPt, publication.PageHeightPt, publication.Orientation));
    }

    [Fact]
    public void PageCloner_Clone_GivesTextFrameItsOwnIndependentStory()
    {
        var publication = new Publication();
        var story = new Story();
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "Original", Overrides = new CharacterStyle { Name = "(test)" } } } });
        publication.Stories[story.Id] = story;

        var page = new Page();
        var textFrame = new TextFrame { StoryId = story.Id, X = 10, Y = 10, Width = 100, Height = 50 };
        page.Frames.Add(textFrame);

        var clone = PageCloner.Clone(page, publication);
        var clonedTextFrame = Assert.IsType<TextFrame>(Assert.Single(clone.Frames));

        Assert.NotEqual(textFrame.StoryId, clonedTextFrame.StoryId);
        Assert.True(publication.Stories.ContainsKey(clonedTextFrame.StoryId));
        Assert.Equal("Original", publication.Stories[clonedTextFrame.StoryId].Paragraphs[0].PlainText);

        // Editing the clone's story must never touch the original's.
        publication.Stories[clonedTextFrame.StoryId].Paragraphs[0].Runs[0].Text = "Changed";
        Assert.Equal("Original", story.Paragraphs[0].PlainText);
    }

    [Fact]
    public void PageCloner_Clone_GivesClonedPageANewId()
    {
        var publication = new Publication();
        var page = new Page();
        page.Frames.Add(new ShapeFrame { X = 0, Y = 0, Width = 20, Height = 20 });

        var clone = PageCloner.Clone(page, publication);

        Assert.NotEqual(page.Id, clone.Id);
        Assert.Single(clone.Frames);
    }

    [Fact]
    public void AddMasterPageCommand_UndoRemovesIt()
    {
        var publication = new Publication();
        var master = new MasterPage { Name = "Master A" };
        var manager = new CommandManager();

        manager.Execute(new AddMasterPageCommand(publication, master));
        Assert.Single(publication.MasterPages);

        manager.Undo();
        Assert.Empty(publication.MasterPages);
    }

    [Fact]
    public void RemoveMasterPageCommand_UndoRestoresAtOriginalIndex()
    {
        var publication = new Publication();
        var a = new MasterPage { Name = "A" };
        var b = new MasterPage { Name = "B" };
        publication.MasterPages.AddRange([a, b]);
        var manager = new CommandManager();

        manager.Execute(new RemoveMasterPageCommand(publication, a));
        Assert.Equal([b], publication.MasterPages);

        manager.Undo();
        Assert.Equal([a, b], publication.MasterPages);
    }

    [Fact]
    public void SetPageMasterCommand_UndoRestoresPreviousAssignment()
    {
        var page = new Page();
        var masterId = Guid.NewGuid();
        var manager = new CommandManager();

        manager.Execute(new SetPageMasterCommand(page, null, masterId));
        Assert.Equal(masterId, page.MasterPageId);

        manager.Undo();
        Assert.Null(page.MasterPageId);
    }
}

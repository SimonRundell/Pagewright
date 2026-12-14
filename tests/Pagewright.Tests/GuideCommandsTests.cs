using Pagewright.Core.Commands;
using Pagewright.Core.Model;
using Xunit;

namespace Pagewright.Tests;

public class GuideCommandsTests
{
    [Fact]
    public void AddGuideCommand_UndoRemovesIt()
    {
        var page = new Page();
        var guide = new Guide { IsHorizontal = true, Position = 100 };
        var manager = new CommandManager();

        manager.Execute(new AddGuideCommand(page, guide));
        Assert.Single(page.Guides);

        manager.Undo();
        Assert.Empty(page.Guides);

        manager.Redo();
        Assert.Single(page.Guides);
    }

    [Fact]
    public void RemoveGuideCommand_UndoRestoresAtOriginalIndex()
    {
        var page = new Page();
        var a = new Guide { IsHorizontal = true, Position = 10 };
        var b = new Guide { IsHorizontal = false, Position = 20 };
        var c = new Guide { IsHorizontal = true, Position = 30 };
        page.Guides.AddRange([a, b, c]);
        var manager = new CommandManager();

        manager.Execute(new RemoveGuideCommand(page, b));
        Assert.Equal([a, c], page.Guides);

        manager.Undo();
        Assert.Equal([a, b, c], page.Guides);
    }

    [Fact]
    public void SetGuidePositionCommand_UndoRestoresOriginalPosition()
    {
        var guide = new Guide { IsHorizontal = false, Position = 50 };
        var manager = new CommandManager();

        manager.Execute(new SetGuidePositionCommand(guide, 50, 75));
        Assert.Equal(75, guide.Position);

        manager.Undo();
        Assert.Equal(50, guide.Position);

        manager.Redo();
        Assert.Equal(75, guide.Position);
    }
}

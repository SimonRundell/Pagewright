using Pagewright.Core.Commands;
using Pagewright.Core.Model;
using Xunit;

namespace Pagewright.Tests;

public class CommandManagerTests
{
    [Fact]
    public void UndoRedo_RestoresAndReappliesFrameBounds()
    {
        var frame = new ShapeFrame { X = 0, Y = 0, Width = 50, Height = 50 };
        var manager = new CommandManager();

        manager.Execute(new SetFrameBoundsCommand(frame, 10, 20, 100, 60));
        Assert.Equal((10, 20, 100, 60), (frame.X, frame.Y, frame.Width, frame.Height));

        manager.Undo();
        Assert.Equal((0, 0, 50, 50), (frame.X, frame.Y, frame.Width, frame.Height));

        manager.Redo();
        Assert.Equal((10, 20, 100, 60), (frame.X, frame.Y, frame.Width, frame.Height));
    }

    [Fact]
    public void Execute_AfterUndo_ClearsRedoStack()
    {
        var page = new Page();
        var frame = new ShapeFrame();
        var manager = new CommandManager();

        manager.Execute(new AddFrameCommand(page, frame));
        manager.Undo();
        Assert.Empty(page.Frames);
        Assert.True(manager.CanRedo);

        manager.Execute(new AddFrameCommand(page, new ShapeFrame()));
        Assert.False(manager.CanRedo);
    }
}

using Pagewright.Core.Commands;
using Pagewright.Core.Editing;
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

        manager.Execute(new AddFrameCommand(page.Frames, frame));
        manager.Undo();
        Assert.Empty(page.Frames);
        Assert.True(manager.CanRedo);

        manager.Execute(new AddFrameCommand(page.Frames, new ShapeFrame()));
        Assert.False(manager.CanRedo);
    }

    [Fact]
    public void CompositeCommand_UndoesAllStepsInReverseOrder()
    {
        var page = new Page();
        var frameA = new ShapeFrame();
        var frameB = new ShapeFrame();
        var manager = new CommandManager();

        var composite = new CompositeCommand(
            [new AddFrameCommand(page.Frames, frameA), new AddFrameCommand(page.Frames, frameB)],
            "Add two frames");

        manager.Execute(composite);
        Assert.Equal([frameA, frameB], page.Frames);

        manager.Undo();
        Assert.Empty(page.Frames);

        manager.Redo();
        Assert.Equal([frameA, frameB], page.Frames);
    }

    [Fact]
    public void SetFrameZOrderCommand_UndoRestoresPreviousZOrder()
    {
        var frame = new ShapeFrame { ZOrder = 3 };
        var manager = new CommandManager();

        manager.Execute(new SetFrameZOrderCommand(frame, 10));
        Assert.Equal(10, frame.ZOrder);

        manager.Undo();
        Assert.Equal(3, frame.ZOrder);
    }

    [Fact]
    public void SetFrameRotationCommand_UndoRestoresPreviousAngle()
    {
        var frame = new ShapeFrame { RotationDegrees = 0 };
        var manager = new CommandManager();

        manager.Execute(new SetFrameRotationCommand(frame, 0, 45));
        Assert.Equal(45, frame.RotationDegrees);

        manager.Undo();
        Assert.Equal(0, frame.RotationDegrees);

        manager.Redo();
        Assert.Equal(45, frame.RotationDegrees);
    }

    [Fact]
    public void SetLineBoundsCommand_UndoRestoresBoundsAndEndpointsTogether()
    {
        var frame = new LineFrame { X = 0, Y = 0, Width = 100, Height = 50, StartX = 0, StartY = 0, EndX = 100, EndY = 50 };
        var manager = new CommandManager();

        manager.Execute(new SetLineBoundsCommand(frame, 10, 20, 200, 100, 10, 20, 210, 120));
        Assert.Equal((10, 20, 200, 100, 10, 20, 210, 120), (frame.X, frame.Y, frame.Width, frame.Height, frame.StartX, frame.StartY, frame.EndX, frame.EndY));

        manager.Undo();
        Assert.Equal((0, 0, 100, 50, 0, 0, 100, 50), (frame.X, frame.Y, frame.Width, frame.Height, frame.StartX, frame.StartY, frame.EndX, frame.EndY));
    }

    [Fact]
    public void SetFrameAppearanceCommand_UndoRestoresFillAndOutline()
    {
        var frame = new ShapeFrame();
        frame.Fill.IsVisible = true;
        frame.Fill.Color = DocColor.White;
        frame.Line.IsVisible = false;
        frame.Line.Color = DocColor.Black;
        frame.Line.Weight = 1;
        var before = FrameAppearance.From(frame);

        var manager = new CommandManager();
        var after = before with { FillColor = new DocColor(255, 0, 0), LineVisible = true, LineWeight = 3 };
        manager.Execute(new SetFrameAppearanceCommand(frame, before, after));

        Assert.Equal(new DocColor(255, 0, 0), frame.Fill.Color);
        Assert.True(frame.Line.IsVisible);
        Assert.Equal(3, frame.Line.Weight);

        manager.Undo();
        Assert.Equal(DocColor.White, frame.Fill.Color);
        Assert.False(frame.Line.IsVisible);
        Assert.Equal(1, frame.Line.Weight);
    }

    [Fact]
    public void SetFrameGroupCommand_UndoRestoresPreviousGroupId()
    {
        var frame = new ShapeFrame();
        var manager = new CommandManager();
        var groupId = Guid.NewGuid();

        manager.Execute(new SetFrameGroupCommand(frame, groupId));
        Assert.Equal(groupId, frame.GroupId);

        manager.Undo();
        Assert.Null(frame.GroupId);
    }

    [Fact]
    public void SetFrameGroupCommand_ComposedForUngroup_ClearsEveryFramesGroupIdTogether()
    {
        var groupId = Guid.NewGuid();
        var frameA = new ShapeFrame { GroupId = groupId };
        var frameB = new ShapeFrame { GroupId = groupId };
        var manager = new CommandManager();

        var ungroup = new CompositeCommand(
            [new SetFrameGroupCommand(frameA, null), new SetFrameGroupCommand(frameB, null)],
            "Ungroup");
        manager.Execute(ungroup);
        Assert.Null(frameA.GroupId);
        Assert.Null(frameB.GroupId);

        manager.Undo();
        Assert.Equal(groupId, frameA.GroupId);
        Assert.Equal(groupId, frameB.GroupId);
    }

    [Fact]
    public void SetStoryTextCommand_UndoRestoresOriginalParagraphText()
    {
        var story = new Story();
        story.Paragraphs.Add(new Paragraph { Runs = { new Run { Text = "Hello" } } });
        var before = StoryEditor.CloneParagraphs(story.Paragraphs);

        story.Paragraphs[0].Runs[0].Text = "Hello world";
        var after = StoryEditor.CloneParagraphs(story.Paragraphs);

        var manager = new CommandManager();
        manager.Execute(new SetStoryTextCommand(story, before, after));
        Assert.Equal("Hello world", story.Paragraphs[0].PlainText);

        manager.Undo();
        Assert.Equal("Hello", story.Paragraphs[0].PlainText);

        manager.Redo();
        Assert.Equal("Hello world", story.Paragraphs[0].PlainText);
    }

    [Fact]
    public void SetPicturePropertiesCommand_UndoRestoresMediaCropFitAndFlip()
    {
        var frame = new PictureFrame { MediaId = Guid.NewGuid(), FitMode = PictureFitMode.Fit, Flip = PictureFlip.None };
        var before = PictureProperties.From(frame);
        var newMediaId = Guid.NewGuid();
        var after = new PictureProperties(newMediaId, new DocRectangle(1, 2, 3, 4), PictureFitMode.Fill, PictureFlip.Horizontal);

        var manager = new CommandManager();
        manager.Execute(new SetPicturePropertiesCommand(frame, before, after));
        Assert.Equal((newMediaId, PictureFitMode.Fill, PictureFlip.Horizontal), (frame.MediaId, frame.FitMode, frame.Flip));
        Assert.Equal(new DocRectangle(1, 2, 3, 4), frame.CropRectangle);

        manager.Undo();
        Assert.Equal(before, PictureProperties.From(frame));
        Assert.Null(frame.CropRectangle);
    }
}

using Pagewright.Core.Editing;
using Pagewright.Core.Model;

namespace Pagewright.Core.Commands;

/// <summary>Moves and/or resizes a frame to new bounds, restoring the previous bounds on undo.</summary>
public sealed class SetFrameBoundsCommand : ICommand
{
    private readonly Frame _frame;
    private readonly (double X, double Y, double Width, double Height) _oldBounds;
    private readonly (double X, double Y, double Width, double Height) _newBounds;

    public string Description { get; }

    public SetFrameBoundsCommand(Frame frame, double x, double y, double width, double height, string description = "Move or resize")
    {
        _frame = frame;
        _oldBounds = (frame.X, frame.Y, frame.Width, frame.Height);
        _newBounds = (x, y, width, height);
        Description = description;
    }

    public void Execute() => Apply(_newBounds);

    public void Undo() => Apply(_oldBounds);

    private void Apply((double X, double Y, double Width, double Height) bounds)
    {
        _frame.X = bounds.X;
        _frame.Y = bounds.Y;
        _frame.Width = bounds.Width;
        _frame.Height = bounds.Height;
    }
}

/// <summary>
/// Like <see cref="SetFrameBoundsCommand"/>, but also restores a <see cref="LineFrame"/>'s endpoints.
/// Unlike every other frame type, a line's visual extent is its <see cref="LineFrame.StartX"/>/
/// <see cref="LineFrame.EndX"/> points, not its X/Y/Width/Height bounding box alone — the box only
/// exists for hit-testing and the selection overlay, same as any other frame. Without restoring the
/// endpoints together with the box, an undo would snap the box back but leave the rendered line
/// wherever it last was.
/// </summary>
public sealed class SetLineBoundsCommand : ICommand
{
    private readonly LineFrame _frame;
    private readonly (double X, double Y, double Width, double Height, double StartX, double StartY, double EndX, double EndY) _oldBounds;
    private readonly (double X, double Y, double Width, double Height, double StartX, double StartY, double EndX, double EndY) _newBounds;

    public string Description { get; }

    public SetLineBoundsCommand(LineFrame frame, double x, double y, double width, double height, double startX, double startY, double endX, double endY, string description = "Move or resize")
    {
        _frame = frame;
        _oldBounds = (frame.X, frame.Y, frame.Width, frame.Height, frame.StartX, frame.StartY, frame.EndX, frame.EndY);
        _newBounds = (x, y, width, height, startX, startY, endX, endY);
        Description = description;
    }

    public void Execute() => Apply(_newBounds);

    public void Undo() => Apply(_oldBounds);

    private void Apply((double X, double Y, double Width, double Height, double StartX, double StartY, double EndX, double EndY) bounds)
    {
        _frame.X = bounds.X;
        _frame.Y = bounds.Y;
        _frame.Width = bounds.Width;
        _frame.Height = bounds.Height;
        _frame.StartX = bounds.StartX;
        _frame.StartY = bounds.StartY;
        _frame.EndX = bounds.EndX;
        _frame.EndY = bounds.EndY;
    }
}

/// <summary>
/// Adds a frame to a page's or master page's frame list, removing it again on undo. Takes the list
/// itself rather than a <see cref="Page"/>, so the same command works for editing a <see
/// cref="MasterPage"/>'s own frames too.
/// </summary>
public sealed class AddFrameCommand : ICommand
{
    private readonly List<Frame> _frames;
    private readonly Frame _frame;

    public string Description => "Add frame";

    public AddFrameCommand(List<Frame> frames, Frame frame)
    {
        _frames = frames;
        _frame = frame;
    }

    public void Execute() => _frames.Add(_frame);

    public void Undo() => _frames.Remove(_frame);
}

/// <summary>Removes a frame from a page's or master page's frame list, restoring it at its original index on undo.</summary>
public sealed class DeleteFrameCommand : ICommand
{
    private readonly List<Frame> _frames;
    private readonly Frame _frame;
    private int _index;

    public string Description => "Delete frame";

    public DeleteFrameCommand(List<Frame> frames, Frame frame)
    {
        _frames = frames;
        _frame = frame;
    }

    public void Execute()
    {
        _index = _frames.IndexOf(_frame);
        _frames.Remove(_frame);
    }

    public void Undo() => _frames.Insert(Math.Clamp(_index, 0, _frames.Count), _frame);
}

/// <summary>
/// Replaces a story's paragraphs wholesale with a snapshot (DESIGN.md section 9 phase 2's in-place
/// text editing). One command per edit session, not per keystroke: the caller (MainWindow) captures
/// the "before" snapshot when editing starts and the "after" snapshot when it ends, so a whole typing
/// session undoes as one step.
/// </summary>
public sealed class SetStoryTextCommand : ICommand
{
    private readonly Story _story;
    private readonly List<Paragraph> _before;
    private readonly List<Paragraph> _after;

    public string Description => "Edit text";

    public SetStoryTextCommand(Story story, List<Paragraph> before, List<Paragraph> after)
    {
        _story = story;
        _before = before;
        _after = after;
    }

    public void Execute() => Replace(_after);

    public void Undo() => Replace(_before);

    private void Replace(List<Paragraph> snapshot)
    {
        _story.Paragraphs.Clear();
        _story.Paragraphs.AddRange(StoryEditor.CloneParagraphs(snapshot));
    }
}

/// <summary>Changes a frame's paint order (DESIGN.md section 9 phase 2's "z-order"), restoring the previous value on undo.</summary>
public sealed class SetFrameZOrderCommand : ICommand
{
    private readonly Frame _frame;
    private readonly int _oldZOrder;
    private readonly int _newZOrder;

    public string Description => "Change frame order";

    public SetFrameZOrderCommand(Frame frame, int newZOrder)
    {
        _frame = frame;
        _oldZOrder = frame.ZOrder;
        _newZOrder = newZOrder;
    }

    public void Execute() => _frame.ZOrder = _newZOrder;

    public void Undo() => _frame.ZOrder = _oldZOrder;
}

/// <summary>Changes a frame's rotation about its own centre, restoring the previous angle on undo.</summary>
public sealed class SetFrameRotationCommand : ICommand
{
    private readonly Frame _frame;
    private readonly double _oldDegrees;
    private readonly double _newDegrees;

    public string Description => "Rotate frame";

    public SetFrameRotationCommand(Frame frame, double oldDegrees, double newDegrees)
    {
        _frame = frame;
        _oldDegrees = oldDegrees;
        _newDegrees = newDegrees;
    }

    public void Execute() => _frame.RotationDegrees = _newDegrees;

    public void Undo() => _frame.RotationDegrees = _oldDegrees;
}

/// <summary>
/// Sets or clears a frame's <see cref="Frame.GroupId"/>, restoring the previous value on undo. Group
/// and Ungroup apply this to every selected frame at once via a <see cref="CompositeCommand"/>, same
/// as every other multi-frame action.
/// </summary>
public sealed class SetFrameGroupCommand : ICommand
{
    private readonly Frame _frame;
    private readonly Guid? _oldGroupId;
    private readonly Guid? _newGroupId;

    public string Description => "Group/ungroup frame";

    public SetFrameGroupCommand(Frame frame, Guid? newGroupId)
    {
        _frame = frame;
        _oldGroupId = frame.GroupId;
        _newGroupId = newGroupId;
    }

    public void Execute() => _frame.GroupId = _newGroupId;

    public void Undo() => _frame.GroupId = _oldGroupId;
}

/// <summary>
/// Fill/outline appearance as a flat snapshot for undo — mirrors <c>PictureProperties</c>' "snapshot
/// the handful of fields that change together" shape. Every <see cref="Frame"/> carries a
/// <see cref="Frame.Fill"/> and <see cref="Frame.Line"/>, so this works for a <see cref="ShapeFrame"/>'s
/// fill-and-outline or a <see cref="LineFrame"/>'s outline-only editing alike.
/// </summary>
public readonly record struct FrameAppearance(bool FillVisible, DocColor FillColor, bool LineVisible, DocColor LineColor, double LineWeight)
{
    public static FrameAppearance From(Frame frame) =>
        new(frame.Fill.IsVisible, frame.Fill.Color, frame.Line.IsVisible, frame.Line.Color, frame.Line.Weight);
}

public sealed class SetFrameAppearanceCommand : ICommand
{
    private readonly Frame _frame;
    private readonly FrameAppearance _before;
    private readonly FrameAppearance _after;

    public string Description { get; }

    public SetFrameAppearanceCommand(Frame frame, FrameAppearance before, FrameAppearance after, string description = "Change appearance")
    {
        _frame = frame;
        _before = before;
        _after = after;
        Description = description;
    }

    public void Execute() => Apply(_after);

    public void Undo() => Apply(_before);

    private void Apply(FrameAppearance appearance)
    {
        _frame.Fill.IsVisible = appearance.FillVisible;
        _frame.Fill.Color = appearance.FillColor;
        _frame.Line.IsVisible = appearance.LineVisible;
        _frame.Line.Color = appearance.LineColor;
        _frame.Line.Weight = appearance.LineWeight;
    }
}

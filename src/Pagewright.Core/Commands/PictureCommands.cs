using Pagewright.Core.Model;

namespace Pagewright.Core.Commands;

/// <summary>
/// Snapshot of a <see cref="PictureFrame"/>'s content-related properties (DESIGN.md section 9 phase
/// 2's picture frame editing) — replace image, fit mode, flip and crop all go through
/// <see cref="SetPicturePropertiesCommand"/> rather than one command class each, since every one of
/// them is "change some of these four fields, undo restores the rest."
/// </summary>
public readonly record struct PictureProperties(Guid MediaId, DocRectangle? CropRectangle, PictureFitMode FitMode, PictureFlip Flip)
{
    public static PictureProperties From(PictureFrame frame) => new(frame.MediaId, frame.CropRectangle, frame.FitMode, frame.Flip);
}

public sealed class SetPicturePropertiesCommand : ICommand
{
    private readonly PictureFrame _frame;
    private readonly PictureProperties _before;
    private readonly PictureProperties _after;

    public string Description { get; }

    public SetPicturePropertiesCommand(PictureFrame frame, PictureProperties before, PictureProperties after, string description = "Change picture")
    {
        _frame = frame;
        _before = before;
        _after = after;
        Description = description;
    }

    public void Execute() => Apply(_after);

    public void Undo() => Apply(_before);

    private void Apply(PictureProperties properties)
    {
        _frame.MediaId = properties.MediaId;
        _frame.CropRectangle = properties.CropRectangle;
        _frame.FitMode = properties.FitMode;
        _frame.Flip = properties.Flip;
    }
}

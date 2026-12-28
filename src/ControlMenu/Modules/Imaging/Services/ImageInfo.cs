namespace ControlMenu.Modules.Imaging.Services;

/// <param name="Frames">
/// How many pictures the file holds: the frames of an animation, the pages of a TIFF. Everything
/// else here describes the first.
/// </param>
public record ImageInfo(int Width, int Height, string Format, bool HasAlpha, long SizeBytes, int Frames = 1)
{
    /// <summary>For a page that used the first picture only; null when there is no other.</summary>
    public string? FirstFrameNotice => Frames > 1 ? $"Only the first of {Frames} frames was used." : null;
}

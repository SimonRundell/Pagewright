using System.Text.Json.Serialization;

namespace Pagewright.Core.Model;

/// <summary>
/// An embedded image, stored once in <see cref="Publication.Media"/> and referenced by id from any number of
/// <see cref="PictureFrame"/>s. <see cref="Bytes"/> is excluded from document.json and kept as its own file
/// under media/ in the .pgw zip, so the JSON stays small and diffable (DESIGN.md section 4).
/// </summary>
public sealed class MediaItem
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>MIME type as reported by the source (e.g. "image/png", "image/jpeg").</summary>
    public required string MimeType { get; set; }

    [JsonIgnore]
    public byte[] Bytes { get; set; } = Array.Empty<byte>();

    /// <summary>Natural pixel width/height of the decoded image, used to compute crop and fit without re-decoding.</summary>
    public int PixelWidth { get; set; }
    public int PixelHeight { get; set; }
}

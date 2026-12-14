using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pagewright.Core.Model;

namespace Pagewright.Core.Serialization;

/// <summary>
/// Reads and writes the .pgw file format: a zip container holding document.json plus a media/ folder
/// of the embedded image bytes (DESIGN.md section 3 and 4). This is Pagewright's own format, not .pub —
/// the importer in Pagewright.Import.Pub produces a <see cref="Publication"/> that this class can then save.
/// </summary>
public static class PgwDocument
{
    private const string DocumentEntryName = "document.json";
    private const string MediaFolderName = "media/";

    // Model collections (Pages, Frames, Stories, Media, ...) are get-only, so deserialization must be
    // told to populate the existing instance rather than try to replace it.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
    };

    public static void Save(Publication publication, string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);

        var jsonEntry = archive.CreateEntry(DocumentEntryName, CompressionLevel.Optimal);
        using (var writer = new StreamWriter(jsonEntry.Open()))
        {
            writer.Write(JsonSerializer.Serialize(publication, JsonOptions));
        }

        foreach (var media in publication.Media.Values)
        {
            var mediaEntry = archive.CreateEntry(MediaFolderName + MediaFileName(media), CompressionLevel.Optimal);
            using var mediaStream = mediaEntry.Open();
            mediaStream.Write(media.Bytes, 0, media.Bytes.Length);
        }
    }

    public static Publication Load(string path)
    {
        using var archive = ZipFile.OpenRead(path);

        var jsonEntry = archive.GetEntry(DocumentEntryName)
            ?? throw new InvalidDataException($"{path} has no {DocumentEntryName} entry; it is not a valid .pgw file.");

        Publication publication;
        using (var reader = new StreamReader(jsonEntry.Open()))
        {
            var json = reader.ReadToEnd();
            publication = JsonSerializer.Deserialize<Publication>(json, JsonOptions)
                ?? throw new InvalidDataException($"{path}'s {DocumentEntryName} did not deserialise to a Publication.");
        }

        foreach (var media in publication.Media.Values)
        {
            var mediaEntry = archive.GetEntry(MediaFolderName + MediaFileName(media));
            if (mediaEntry is null)
            {
                media.Bytes = Array.Empty<byte>();
                continue;
            }

            using var mediaStream = mediaEntry.Open();
            using var buffer = new MemoryStream();
            mediaStream.CopyTo(buffer);
            media.Bytes = buffer.ToArray();
        }

        return publication;
    }

    private static string MediaFileName(MediaItem media) => $"{media.Id:N}{ExtensionFor(media.MimeType)}";

    private static string ExtensionFor(string mimeType) => mimeType switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "image/gif" => ".gif",
        "image/bmp" => ".bmp",
        "image/tiff" => ".tiff",
        "image/svg+xml" => ".svg",
        _ => ".bin",
    };
}

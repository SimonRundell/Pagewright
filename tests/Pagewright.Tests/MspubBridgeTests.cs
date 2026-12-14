using Pagewright.Import.Pub;
using Xunit;

namespace Pagewright.Tests;

public class MspubBridgeTests
{
    [Fact]
    public void Import_EveryFileInTestDocuments_Succeeds()
    {
        // TestDocuments/ is user-supplied and git-ignored (DESIGN.md section 12): a machine that
        // hasn't had files dropped into it yet has nothing to test against here, so this passes
        // trivially rather than failing a fresh checkout.
        var corpusDir = FindCorpusDirectory();
        if (corpusDir is null)
        {
            return;
        }

        var pubFiles = Directory.GetFiles(corpusDir, "*.pub");
        if (pubFiles.Length == 0)
        {
            return;
        }

        foreach (var path in pubFiles)
        {
            var result = MspubBridge.Import(File.ReadAllBytes(path));
            Assert.True(result.Succeeded, $"{Path.GetFileName(path)}: {result.Status} — {result.Error}");
            Assert.False(string.IsNullOrEmpty(result.Json));
        }
    }

    [Fact]
    public void Import_GarbageBytes_FailsCleanlyRatherThanCrashing()
    {
        var result = MspubBridge.Import(new byte[] { 1, 2, 3, 4, 5 });

        Assert.False(result.Succeeded);
        Assert.Equal(MspubImportStatus.UnsupportedFormat, result.Status);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    private static string? FindCorpusDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "TestDocuments");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}

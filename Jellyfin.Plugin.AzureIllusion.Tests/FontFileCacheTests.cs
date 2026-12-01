using System.Security.Cryptography;
using Jellyfin.Plugin.AzureIllusion.Subtitles;

namespace Jellyfin.Plugin.AzureIllusion.Tests;

public sealed class FontFileCacheTests
{
    [Fact]
    public async Task ReusesVerifiedFileAcrossInstances_AndRefetchesCorruption()
    {
        using var sandbox = new TestDirectory();
        var font = Font();
        var calls = 0;
        Task<ApprovedAssFont[]> Fetch(HashSet<string> hashes, CancellationToken _)
        {
            Assert.Equal(font.Sha256, Assert.Single(hashes));
            calls++;
            return Task.FromResult(new[] { font });
        }
        var token = CancellationToken.None;
        var cache = new FontFileCache(sandbox.Path, 1024);
        Assert.Equal(font.Data, Assert.Single(await cache.GetAsync([font.Sha256.ToUpperInvariant()], Fetch, token)).Data);
        var second = new FontFileCache(sandbox.Path, 1024);
        Assert.Equal(font.Data, Assert.Single(await second.GetAsync([font.Sha256], Fetch, token)).Data);
        Assert.Empty(await second.GetAsync(["../bad"], Fetch, token));
        Assert.Equal(1, calls);
        await File.WriteAllBytesAsync(sandbox.File(font), [4, 5, 6], token);
        Assert.Equal(font.Data, Assert.Single(await second.GetAsync([font.Sha256], Fetch, token)).Data);
        Assert.Equal(2, calls);
        Assert.Equal(font.Data, await File.ReadAllBytesAsync(sandbox.File(font), token));
    }

    [Fact]
    public async Task KeepsRecentlyUsedFont_WithinTheByteLimit()
    {
        using var sandbox = new TestDirectory();
        var first = Font(120);
        var second = Font(121);
        var third = Font(122);
        var never = Font(123, flags:2);
        var cache = new FontFileCache(sandbox.Path, 248);
        var token = CancellationToken.None;
        Task<ApprovedAssFont[]> Fetch(HashSet<string> missing, CancellationToken _)
            => Task.FromResult(new[] { first, second, third, never }.Where(f => missing.Contains(f.Sha256)).ToArray());
        await cache.GetAsync([first.Sha256, second.Sha256], Fetch, token);
        File.SetLastWriteTimeUtc(sandbox.File(first), DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(sandbox.File(second), DateTime.UtcNow.AddHours(-1));
        await cache.GetAsync([first.Sha256], Fetch, token);
        Assert.Empty(await cache.GetAsync([never.Sha256], Fetch, token));
        await cache.GetAsync([first.Sha256, third.Sha256], Fetch, token);
        Assert.True(File.Exists(sandbox.File(first)));
        Assert.False(File.Exists(sandbox.File(second)));
        Assert.True(File.Exists(sandbox.File(third)));
        Assert.Equal(242, new DirectoryInfo(sandbox.Path).GetFiles().Sum(f => f.Length));
    }

    [Fact]
    public async Task DisabledOrUnavailableCache_DoesNotPreventValidPlayback()
    {
        using var sandbox = new TestDirectory();
        var font = Font();
        var token = CancellationToken.None;
        static Task<ApprovedAssFont[]> Return(ApprovedAssFont font) => Task.FromResult(new[] { font });
        var disabled = new FontFileCache(sandbox.Path, 0);
        Assert.Single(await disabled.GetAsync([font.Sha256], (_, _) => Return(font), token));
        Assert.Empty(Directory.GetFiles(sandbox.Path));
        var blockedDir = Path.Combine(sandbox.Path, "not-a-directory");
        await File.WriteAllTextAsync(blockedDir, "unrelated");
        var blocked = new FontFileCache(blockedDir, 1024);
        Assert.Single(await blocked.GetAsync([font.Sha256], (_, _) => Return(font), token));
        Assert.Equal("unrelated", await File.ReadAllTextAsync(blockedDir));
    }

    private static ApprovedAssFont Font(int size = 120, ushort flags = 0)
    {
        var data = AssFontCopyTests.Font(flags, size);
        return new(data, Convert.ToHexStringLower(SHA256.HashData(data)));
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("azure-font-cache-");
        internal string Path => _root.FullName;
        internal string File(ApprovedAssFont font) => System.IO.Path.Combine(Path, font.Sha256 + ".font");
        public void Dispose() => _root.Delete(recursive: true);
    }
}

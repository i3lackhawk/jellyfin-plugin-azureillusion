using System.Security.Cryptography;

namespace Jellyfin.Plugin.AzureIllusion.Subtitles;

/// <summary>Private, bounded, content-addressed cache for explicitly approved ASS fonts.</summary>
public sealed class FontFileCache
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string? _directory;
    private readonly long? _maximumBytes;
    private const int MaximumFiles = 512;

    public FontFileCache() { }

    internal FontFileCache(string directory, long maximumBytes)
        => (_directory, _maximumBytes) = (directory, maximumBytes);

    internal async Task<ApprovedAssFont[]> GetAsync(HashSet<string> approved,
        Func<HashSet<string>, CancellationToken, Task<ApprovedAssFont[]>> fetch, CancellationToken token)
    {
        var wanted = approved.Where(AssFontCopy.IsSha256).Select(hash => hash.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        if (wanted.Count == 0) return [];
        var directory = _directory ?? (Plugin.Instance is { } plugin ? Path.Combine(plugin.StateDirectory, "font-cache") : null);
        var maximumBytes = _maximumBytes ?? (int.TryParse(Environment.GetEnvironmentVariable("AZUREILLUSION_FONT_CACHE_MIB"), out var configured)
            ? Math.Clamp(configured, 0, 1024) : 256) * 1024L * 1024;
        if (directory is null || maximumBytes <= 0)
            return (await fetch(wanted, token).ConfigureAwait(false)).Where(font => Valid(font, wanted)).ToArray();

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var usable = TryOpenDirectory(directory);
            var result = new List<ApprovedAssFont>();
            foreach (var hash in wanted)
            {
                if (!usable) break;
                var existing = await ReadAsync(Path.Combine(directory, hash + ".font"), hash, token).ConfigureAwait(false);
                if (existing is not null) result.Add(existing);
            }
            var missing = wanted.Except(result.Select(font => font.Sha256), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            if (missing.Count > 0)
            {
                foreach (var font in await fetch(missing, token).ConfigureAwait(false))
                {
                    if (!Valid(font, missing) || !missing.Remove(font.Sha256.ToLowerInvariant())) continue;
                    result.Add(font);
                    if (usable) await StoreAsync(directory, maximumBytes, font, token).ConfigureAwait(false);
                }
            }
            return result.OrderBy(font => font.Sha256, StringComparer.Ordinal).ToArray();
        }
        finally { _gate.Release(); }
    }

    private static bool Valid(ApprovedAssFont font, HashSet<string> wanted)
        => AssFontCopy.IsSha256(font.Sha256) && wanted.Contains(font.Sha256.ToLowerInvariant())
           && Verified(font.Data, font.Sha256);

    private static bool Verified(byte[] data, string hash)
        => data.Length <= AssFontAttachment.MaximumSingleFontBytes
           && Convert.ToHexStringLower(SHA256.HashData(data)).Equals(hash, StringComparison.OrdinalIgnoreCase)
           && AssFontAttachment.VerifyFontPolicy(data, out _);

    private static bool TryOpenDirectory(string path)
    {
        try { return (Directory.CreateDirectory(path).Attributes & FileAttributes.ReparsePoint) == 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task<ApprovedAssFont?> ReadAsync(string path, string hash, CancellationToken token)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0
                || info.Length is 0 or > AssFontAttachment.MaximumSingleFontBytes) return null;
            byte[] data;
            await using (var stream = File.OpenRead(path))
                data = await AssFontCopy.ReadBoundedAsync(stream, AssFontAttachment.MaximumSingleFontBytes, token).ConfigureAwait(false);
            if (!Verified(data, hash)) return null;
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return new(data, hash);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    private static async Task StoreAsync(string directory, long maximumBytes, ApprovedAssFont font, CancellationToken token)
    {
        if (font.Data.Length > maximumBytes) return;
        var name = font.Sha256.ToLowerInvariant();
        var finalPath = Path.Combine(directory, name + ".font");
        var partial = Path.Combine(directory, name + ".part");
        var wrotePartial = false;
        try
        {
            var files = new DirectoryInfo(directory).EnumerateFiles().Where(file =>
                (file.Extension is ".font" or ".part") && AssFontCopy.IsSha256(Path.GetFileNameWithoutExtension(file.Name))
                && (file.Attributes & FileAttributes.ReparsePoint) == 0).ToArray();
            // Stale write remnants are not fonts. Only remove paths with our own hash-based naming.
            foreach (var stale in files.Where(file => file.Extension == ".part")) stale.Delete();
            var entries = files.Where(file => file.Extension == ".font" && !file.Name.Equals(name + ".font", StringComparison.Ordinal)).ToArray();
            var bytes = entries.Sum(file => file.Length);
            var count = entries.Length;
            foreach (var old in entries.OrderBy(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal))
            {
                if (bytes <= maximumBytes - font.Data.Length && count < MaximumFiles) break;
                var size = old.Length;
                old.Delete();
                bytes -= size;
                count--;
            }
            if (File.Exists(finalPath) && (File.GetAttributes(finalPath) & FileAttributes.ReparsePoint) != 0) return;
            // Remove an invalid older instance first so even an in-progress write stays within the cache limit.
            File.Delete(finalPath);
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 32 * 1024, true))
            {
                wrotePartial = true;
                await output.WriteAsync(font.Data, token).ConfigureAwait(false);
            }
            File.Move(partial, finalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* The active request may still use the validated bytes. */ }
        finally
        {
            if (wrotePartial)
            {
                try { File.Delete(partial); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}

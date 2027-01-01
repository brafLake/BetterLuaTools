using System.IO;
using System.Net.Http;

namespace LuaToolsGui.Services.Downloads;

/// <summary>
/// The shared response→file copy loop for manifest and Denuvo-fix downloads, plus the interim staging
/// folder they land in.
/// </summary>
/// <remarks>
/// This body previously existed twice, byte for byte: <c>LuaToolsApiClient.SaveResponseAsync</c> and
/// <c>HubcapService.SaveResponseAsync</c>, each with its own private copy of the staging path constant.
/// Both now delegate here, so the progress contract and the filename sanitising live in one place.
///
/// Staging is under %TEMP% so downloads never pollute the user's Downloads folder. Files are deleted by
/// the caller once installed; <see cref="SweepStale"/> catches whatever a crash or a declined overwrite
/// confirmation left behind.
/// </remarks>
internal static class HttpFileDownloader
{
    /// <summary>Interim staging destination. Downloads land here, then are deleted once installed.</summary>
    public static readonly string StagingFolder =
        Path.Combine(Path.GetTempPath(), "LuaToolsGui", "downloads");

    /// <summary>Stream the response body to a staged file, reporting byte counts as it goes.</summary>
    public static async Task<DownloadedFile> SaveResponseAsync(
        HttpResponseMessage res, string fallbackName,
        IProgress<DownloadProgress>? progress, CancellationToken ct, TimeSpan? stallLimit = null)
    {
        string fileName = res.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? fallbackName;
        foreach (char c in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');

        // A folder per download: two games may fetch files with the same name ("fix.zip") at the same time,
        // and one would overwrite, or fail to open, the other's. The name itself must stay as the server
        // sent it, because LuaInstaller reads the build id and the manifest id from it.
        string folder = Path.Combine(StagingFolder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string filePath = Path.Combine(folder, fileName);

        long? total = res.Content.Headers.ContentLength;
        long written = 0;
        try
        {
            await using var src = await res.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(filePath);

            var buffer = new byte[81920];
            int read;
            while ((read = await src.ReadOrStallAsync(buffer, stallLimit ?? StallLimit, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                written += read;
                progress?.Report(new DownloadProgress(written, total));
            }
        }
        catch
        {
            DeleteStaged(filePath); // half a file is of no use, and can be gigabytes
            throw;
        }

        // One final report so a zero-length or single-chunk body still settles the bar at 100%.
        progress?.Report(new DownloadProgress(written, total ?? written));

        return new DownloadedFile(filePath, fileName);
    }

    /// <summary>How long a download may go without receiving anything. HttpClient's own limit ends with the
    /// headers, so a connection that died in silence kept its download waiting for ever.</summary>
    internal static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(60);

    internal static async ValueTask<int> ReadOrStallAsync(
        this Stream src, Memory<byte> buffer, TimeSpan limit, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(limit);
        try { return await src.ReadAsync(buffer, stall.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException(Resources.Strings.Fixes_Toast_DownloadFailed_Body);
        }
    }

    /// <summary>Best-effort delete of a staged file, along with its own folder when it has one.</summary>
    public static void DeleteStaged(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            string? folder = Path.GetDirectoryName(path);
            if (folder is not null && IsDownloadFolder(folder) && Directory.Exists(folder))
                Directory.Delete(folder); // not recursive: only ever removes an empty folder
        }
        catch { /* best effort */ }
    }

    /// <summary>A per-download folder created by <see cref="SaveResponseAsync"/>, and nothing else.</summary>
    private static bool IsDownloadFolder(string folder) =>
        string.Equals(Path.GetDirectoryName(folder), StagingFolder, StringComparison.OrdinalIgnoreCase)
        && Guid.TryParseExact(Path.GetFileName(folder), "N", out _);

    /// <summary>
    /// Best-effort delete of staged files older than a day. Called once at startup: a download that was
    /// interrupted by a crash, or whose overwrite confirmation was never answered, leaves its zip behind.
    /// </summary>
    public static void SweepStale()
    {
        try
        {
            if (!Directory.Exists(StagingFolder)) return;
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (string path in Directory.EnumerateFiles(StagingFolder))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(path) < cutoff) File.Delete(path);
                }
                catch { /* in use or gone. Next startup gets it */ }
            }
            foreach (string folder in Directory.EnumerateDirectories(StagingFolder).Where(IsDownloadFolder))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(folder) < cutoff) Directory.Delete(folder, recursive: true);
                }
                catch { /* same */ }
            }
        }
        catch { /* best effort */ }
    }
}

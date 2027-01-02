using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Rev4OnlineFixDownloadTests
{
    private sealed class Site(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var res = answer(req);
            res.RequestMessage ??= req;
            return Task.FromResult(res);
        }
    }

    [Fact]
    public async Task ASiteThatCannotBeReachedFailsAsTheSite()
    {
        // ApiException is what makes the queue use the copy of an earlier download.
        var site = new OnlineFixSite(new HttpClient(new Site(_ => throw new HttpRequestException("no network"))));

        await Assert.ThrowsAsync<ApiException>(() =>
            site.DownloadAsync("onlinefix:Test Game/TESTGAME_Fix_Repair_Steam.rar", null, CancellationToken.None));
    }

    [Fact]
    public async Task AnArchiveThatCannotBeRepackedLeavesNothingBehind()
    {
        const string name = "REV4EMPTY_Fix_Repair_Steam.zip";
        var empty = new MemoryStream();
        using (new ZipArchive(empty, ZipArchiveMode.Create, leaveOpen: true)) { }
        var site = new OnlineFixSite(new HttpClient(new Site(req => new(HttpStatusCode.OK)
        {
            Content = req.RequestUri!.AbsolutePath.EndsWith('/')
                ? new StringContent($"<a href=\"{name}\">{name}</a>  15-Dec-2026 23:40  1K")
                : new ByteArrayContent(empty.ToArray()),
        })));
        Directory.CreateDirectory(HttpFileDownloader.StagingFolder);
        string[] Left() => Directory.GetFiles(HttpFileDownloader.StagingFolder, "REV4EMPTY*", SearchOption.AllDirectories);
        foreach (string old in Left()) File.Delete(old);

        await Assert.ThrowsAsync<ApiException>(() => site.DownloadAsync("onlinefix:Test Game/" + name, null, CancellationToken.None));

        Assert.Empty(Left());
    }
}

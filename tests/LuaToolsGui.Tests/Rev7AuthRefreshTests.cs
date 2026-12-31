using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Rev7AuthRefreshTests
{
    /// <summary>A refresh token works once: the first request succeeds, any other is rejected.</summary>
    private sealed class OneUse : HttpMessageHandler
    {
        public readonly TaskCompletionSource Release = new();
        private int _asked;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            int n = Interlocked.Increment(ref _asked);
            await Release.Task;
            return n == 1
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "{\"access_token\":\"renewed\",\"refresh_token\":\"next\",\"expires_in\":3600}") }
                : new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("") };
        }
    }

    [Fact]
    public async Task RestoringTheSessionWhileATokenIsBeingRenewedDoesNotSignOut()
    {
        using var dir = new TempDir();
        string file = dir.File("auth.dat");
        File.WriteAllBytes(file, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(new StoredAuth
        {
            RefreshToken = "fake", AccessToken = "fake", ExpiresAt = DateTimeOffset.UtcNow.AddHours(-1),
        }), null, DataProtectionScope.CurrentUser));
        var server = new OneUse();
        var auth = new AuthService(file, server);

        var first = auth.InitializeAsync();
        var second = auth.InitializeAsync(); // the window's own start beside the one of a silent launch
        server.Release.SetResult();

        Assert.True(await first);
        Assert.True(await second);
        Assert.True(auth.IsSignedIn);
        Assert.True(File.Exists(file));
    }
}

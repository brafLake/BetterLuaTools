using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class SecondNAuthTests
{
    private sealed class Answers(HttpStatusCode status) : HttpMessageHandler
    {
        public Action? BeforeAnswer;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            BeforeAnswer?.Invoke();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("") });
        }
    }

    private static void Save(string file, string refresh, TimeSpan left) =>
        File.WriteAllBytes(file, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(new StoredAuth
        {
            RefreshToken = refresh, AccessToken = "fake", ExpiresAt = DateTimeOffset.UtcNow + left,
        }), null, DataProtectionScope.CurrentUser));

    /// <summary>Signed in with a token about to run out, as after days of the program being open.</summary>
    private static async Task<AuthService> RunningSession(string file, HttpStatusCode refreshAnswer)
    {
        Save(file, "fake", TimeSpan.FromMinutes(2) + TimeSpan.FromMilliseconds(300));
        var auth = new AuthService(file, new Answers(refreshAnswer));
        Assert.True(await auth.InitializeAsync());
        await Task.Delay(400);
        return auth;
    }

    [Fact]
    public async Task A_session_revoked_while_running_signs_out_and_says_so()
    {
        using var dir = new TempDir();
        string file = dir.File("auth.dat");
        var auth = await RunningSession(file, HttpStatusCode.BadRequest);
        int told = 0;
        auth.AuthStateChanged += () => told++;

        await Assert.ThrowsAsync<AuthException>(auth.GetValidAccessTokenAsync);

        Assert.False(auth.IsSignedIn);
        Assert.Equal(1, told);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task A_server_error_keeps_the_session()
    {
        using var dir = new TempDir();
        string file = dir.File("auth.dat");
        var auth = await RunningSession(file, HttpStatusCode.ServiceUnavailable);

        await Assert.ThrowsAsync<AuthException>(auth.GetValidAccessTokenAsync);

        Assert.True(auth.IsSignedIn);
        Assert.True(File.Exists(file));
    }
}

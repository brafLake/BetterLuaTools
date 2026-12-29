using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class AuthSessionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-auth-").FullName;

    private sealed class Answer(HttpStatusCode? status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            status is { } code
                ? Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent("") })
                : throw new HttpRequestException("No such host is known.");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    public async Task OnlyARejectedTokenEndsTheSavedSession(HttpStatusCode? status, bool kept)
    {
        string file = Path.Combine(_root, "auth.dat");
        var stored = new StoredAuth { RefreshToken = "fake", AccessToken = "fake", ExpiresAt = DateTimeOffset.UtcNow.AddHours(-1) };
        File.WriteAllBytes(file, ProtectedData.Protect(
            JsonSerializer.SerializeToUtf8Bytes(stored), null, DataProtectionScope.CurrentUser));
        var auth = new AuthService(file, new Answer(status));

        Assert.Equal(kept, await auth.InitializeAsync());
        Assert.Equal(kept, auth.IsSignedIn);
        Assert.Equal(kept, File.Exists(file));
    }

    /// <summary>Accepts one refresh token and rejects the others. The other program saves its session when
    /// <paramref name="first"/> is called.</summary>
    private sealed class OneTokenServer(string accepted, Action? first = null) : HttpMessageHandler
    {
        public readonly List<string> Asked = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            string body = await r.Content!.ReadAsStringAsync(ct);
            Asked.Add(body);
            if (Asked.Count == 1) first?.Invoke();
            return body.Contains($"\"{accepted}\"")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "{\"access_token\":\"renewed\",\"refresh_token\":\"next\",\"expires_in\":3600}") }
                : new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("") };
        }
    }

    private string Save(string token, double hours, string email = "a@b.c")
    {
        string file = Path.Combine(_root, "auth.dat");
        File.WriteAllBytes(file, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(new StoredAuth
        {
            RefreshToken = token, AccessToken = "access " + token, Email = email, ExpiresAt = DateTimeOffset.UtcNow.AddHours(hours),
        }), null, DataProtectionScope.CurrentUser));
        return file;
    }

    [Theory]
    [InlineData(1, "access other", 1)]    // still valid: used as it is
    [InlineData(-0.5, "renewed", 2)]      // expired again meanwhile: renewed from the newer one
    public async Task ASessionTheOriginalRenewedAtTheSameTimeIsUsed(double hours, string token, int requests)
    {
        string file = Save("mine", -1);
        var server = new OneTokenServer("other", first: () => Save("other", hours));
        var auth = new AuthService(file, server);

        Assert.True(await auth.InitializeAsync());
        Assert.Equal(token, await auth.GetValidAccessTokenAsync());
        Assert.Equal(requests, server.Asked.Count);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task ASessionTheOriginalRenewedEarlierNeedsNoRequest()
    {
        string file = Save("mine", -1);
        var server = new OneTokenServer("nothing");
        var auth = new AuthService(file, new Answer(null));
        Assert.True(await auth.InitializeAsync()); // offline: kept, still expired
        Save("other", 1);
        Assert.Equal("access other", await auth.GetValidAccessTokenAsync());
        Assert.Empty(server.Asked);
    }

    [Theory]
    [InlineData("other", -2, "a@b.c")]   // an older one
    [InlineData("other", 1, "x@y.z")]    // another account
    public async Task AnotherSessionIsNotMistakenForOurs(string token, double hours, string email)
    {
        string file = Save("mine", -1);
        var auth = new AuthService(file, new OneTokenServer("nothing", first: () => Save(token, hours, email)));
        Assert.False(await auth.InitializeAsync());
        Assert.False(auth.IsSignedIn);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

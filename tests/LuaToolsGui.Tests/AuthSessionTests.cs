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

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

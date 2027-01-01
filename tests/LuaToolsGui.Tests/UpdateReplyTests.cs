using System.Text.Json;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class UpdateReplyTests
{
    private static async Task<JsonElement> Ask(Task<UpdateCheckResult> check, int limitMs = 5000)
    {
        var (status, json) = await HttpServerService.UpdateReply(check, () => "9.9.9", TimeSpan.FromMilliseconds(limitMs));
        Assert.Equal(200, status);
        return JsonDocument.Parse(json).RootElement;
    }

    [Fact]
    public async Task NothingNewHasNoMessage()
    {
        var reply = await Ask(Task.FromResult(UpdateCheckResult.UpToDate));
        Assert.True(reply.GetProperty("success").GetBoolean());
        Assert.False(reply.TryGetProperty("message", out _));
    }

    [Fact]
    public async Task ADownloadedVersionIsNamed() =>
        Assert.Contains("9.9.9", (await Ask(Task.FromResult(UpdateCheckResult.Ready))).GetProperty("message").GetString());

    [Fact]
    public async Task AFailedOrEndlessCheckIsAnswered()
    {
        foreach (var check in new[]
        {
            Task.FromResult(UpdateCheckResult.Failed),
            Task.FromException<UpdateCheckResult>(new InvalidOperationException()),
            new TaskCompletionSource<UpdateCheckResult>().Task,
        })
        {
            var reply = await Ask(check, limitMs: 50);
            Assert.False(reply.GetProperty("success").GetBoolean());
            Assert.NotEmpty(reply.GetProperty("error").GetString()!);
        }
    }
}

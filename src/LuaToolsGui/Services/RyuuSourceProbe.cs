using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace LuaToolsGui.Services;

/// <summary>Combine the source probe with the locally configured Ryuu provider.</summary>
internal static class RyuuSourceProbe
{
    internal static async Task<Dictionary<string, string>> CheckAsync(
        Func<Task<Dictionary<string, string>>> probe, SettingsService settings)
    {
        Dictionary<string, string> statuses;
        try
        {
            statuses = await probe();
        }
        catch (Exception ex) when (IsConfigured(settings) && IsTransient(ex))
        {
            // A failed standard probe says nothing about the separately configured Ryuu provider.
            // Do not synthesize any standard or key-gated sources from an unsuccessful response.
            statuses = [];
        }
        statuses["Ryuu"] = IsConfigured(settings) ? "available" : "unavailable";
        return statuses;
    }

    private static bool IsConfigured(SettingsService settings) =>
        !string.IsNullOrWhiteSpace(settings.RyuuAuthKey) &&
        !string.Equals(settings.RyuuMode, "off", StringComparison.OrdinalIgnoreCase);

    private static bool IsTransient(Exception ex) => ex switch
    {
        TimeoutException => true,
        OperationCanceledException { InnerException: TimeoutException } => true,
        JsonException => true,
        HttpRequestException { StatusCode: null } => true,
        HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests } => true,
        HttpRequestException { StatusCode: { } code } => (int)code is >= 500 and <= 599,
        _ => false
    };
}

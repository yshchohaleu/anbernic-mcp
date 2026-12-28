using System.Text.Encodings.Web;
using System.Text.Json;
using ModelContextProtocol;

namespace AnbernicMcp;

internal static class ToolRunner
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        // File names are shown as they are, not as \u escapes.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Runs a tool so that an expected failure reaches Claude as its own message.</summary>
    public static async Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (AnbernicException e)
        {
            throw new McpException(e.Message);
        }
    }

    public static string ToJson(object value) => JsonSerializer.Serialize(value, Json);
}

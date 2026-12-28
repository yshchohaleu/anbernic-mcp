using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AnbernicMcp.Changes;
using ModelContextProtocol;

namespace AnbernicMcp;

internal static class ToolRunner
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        // File names are shown as they are, not as \u escapes.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new McpException(
                $"A file on this PC could not be used: {e.Message} Close anything that has it open, check that " +
                "the folder exists and can be written, then try again.");
        }
    }

    public static string ToJson(object value) => JsonSerializer.Serialize(value, Json);

    /// <summary>What a plan_ tool answers: the change to show the person, and how to make it.</summary>
    public static string Planned(PlannedChange change) => ToJson(new
    {
        ChangeId = change.Id,
        change.Summary,
        change.Details,
        change.ExpiresAt,
        Next = "Nothing has changed yet. Show the person these details, then call apply_change with this " +
               "change_id and summary.",
    });
}

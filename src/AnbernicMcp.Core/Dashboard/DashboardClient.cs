using System.Net.Http.Json;
using System.Text.Json;

namespace AnbernicMcp.Dashboard;

/// <summary>The handheld's Web Dashboard over HTTP. It closes the connection after every request.</summary>
public sealed partial class DashboardClient : IDisposable
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new NumberBooleanConverter() },
    };

    private readonly HttpClient _http;
    private string? _token;

    public DashboardClient(Uri baseUrl, HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler())
        {
            BaseAddress = new Uri(baseUrl.AbsoluteUri.TrimEnd('/') + "/"),
            // Copies can take minutes. Short calls and stalls are limited where they happen.
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public void Dispose() => _http.Dispose();

    public Task<AuthState> GetAuthAsync(CancellationToken ct) => GetJsonAsync<AuthState>("api/auth", ct);

    public async Task EnsureUnlockedAsync(CancellationToken ct)
    {
        var auth = await GetAuthAsync(ct);
        if (auth.Required && !auth.Unlocked) throw NeedsUnlock();
    }

    public async Task UnlockAsync(string code, CancellationToken ct)
    {
        code = code.Replace(" ", "");
        // Checked here so that a typing slip does not use up one of the five tries.
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
            throw new AnbernicException(ErrorKind.Invalid,
                "The code is six digits, as shown under Web Dashboard Code on the handheld.");

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/session") { Content = new ByteArrayContent([]) };
        request.Headers.Add("X-muOS-Code", code);
        try
        {
            var session = await ShortAsync(async token =>
            {
                using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, token);
                return await response.Content.ReadFromJsonAsync<SessionReply>(Json, token);
            }, ct);
            _token = session!.Token;
        }
        catch (AnbernicException e) when (e.HttpStatus == 401)
        {
            throw new AnbernicException(ErrorKind.NeedsUnlock,
                "That code is wrong or has expired. Read the current one from Web Dashboard Code on the handheld.")
            { HttpStatus = 401 };
        }
        catch (AnbernicException e) when (e.HttpStatus == 400 && e.Message.Contains("Authentication is turned off"))
        {
            // Nothing to unlock: the handheld accepts changes without a code.
        }
    }

    public async Task<IReadOnlyList<StorageRoot>> GetRootsAsync(CancellationToken ct) =>
        (await GetJsonAsync<RootsReply>("api/files", ct)).Roots;

    public Task<string> GetStringAsync(string relativeUrl, CancellationToken ct) => ShortAsync(async token =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, token);
        return await response.Content.ReadAsStringAsync(token);
    }, ct);

    internal Task<T> PostForJsonAsync<T>(string relativeUrl, CancellationToken ct) => ShortAsync(async token =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, relativeUrl) { Content = new ByteArrayContent([]) };
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, token);
        return Parse<T>(await response.Content.ReadAsStringAsync(token), relativeUrl);
    }, ct);

    internal Task<byte[]> GetBytesAsync(string relativeUrl, CancellationToken ct) => ShortAsync(async token =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, token);
        return await response.Content.ReadAsByteArrayAsync(token);
    }, ct);

    internal async Task<T> GetJsonAsync<T>(string relativeUrl, CancellationToken ct) =>
        Parse<T>(await GetStringAsync(relativeUrl, ct), relativeUrl);

    private static T Parse<T>(string text, string relativeUrl)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(text, Json)
                ?? throw new AnbernicException(ErrorKind.Refused, $"The dashboard sent an empty answer for {relativeUrl}.");
        }
        catch (JsonException e)
        {
            throw new AnbernicException(ErrorKind.Refused,
                $"The dashboard's answer for {relativeUrl} was not understood. Is this MustardOS 2606.0?", e);
        }
    }

    private async Task<T> ShortAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ShortTimeout);
        try
        {
            return await call(limit.Token);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw Unreachable(e);
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            throw Unreachable(e);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, HttpCompletionOption completion, CancellationToken ct)
    {
        if (_token is not null) request.Headers.Add("X-muOS-Session", _token);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, completion, ct);
        }
        catch (HttpRequestException e)
        {
            throw Unreachable(e);
        }

        if (response.IsSuccessStatusCode) return response;
        using (response) throw await ErrorAsync(response, ct);
    }

    private static async Task<AnbernicException> ErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string? text = null;
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            text = body.RootElement.GetProperty("error").GetString();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException
                                      or HttpRequestException or IOException)
        {
            // The status alone has to do.
        }

        var status = (int)response.StatusCode;
        var (kind, message) = status switch
        {
            401 => (ErrorKind.NeedsUnlock, NeedsUnlock().Message),
            404 => (ErrorKind.NotFound, $"{text ?? "Not found on the handheld"}."),
            409 => (ErrorKind.Busy, $"The handheld is busy: {text ?? "try again shortly"}."),
            429 => (ErrorKind.LockedOut,
                "Too many wrong codes: the handheld refuses codes for up to 15 minutes. Wait before trying again."),
            507 => (ErrorKind.NoSpace, "There is not enough free space on that card."),
            _ => (ErrorKind.Refused, $"The dashboard refused: {text ?? response.ReasonPhrase}."),
        };
        return new AnbernicException(kind, message) { HttpStatus = status };
    }

    private static AnbernicException NeedsUnlock() => new(ErrorKind.NeedsUnlock,
        "The handheld is locked. Ask for the six digits shown under Web Dashboard Code and call unlock with them.");

    private AnbernicException Unreachable(Exception inner) => new(ErrorKind.Unreachable,
        $"No answer from the handheld at {_http.BaseAddress}. It may be asleep, or Wi-Fi or the Web Dashboard " +
        "may be off. The address is set by ANBERNIC_URL.", inner);
}

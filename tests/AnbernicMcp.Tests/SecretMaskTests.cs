using AnbernicMcp.Files;

namespace AnbernicMcp.Tests;

public class SecretMaskTests
{
    [Theory]
    [InlineData("cheevos_password = \"hunter2\"", "cheevos_password = ********")]
    [InlineData("  \"api_token\": \"abc\",", "  \"api_token\": ********,")]
    [InlineData("ClientSecret=xyz", "ClientSecret=********")]
    [InlineData("video_scale = \"2\"", "video_scale = \"2\"")]
    // Wi-Fi profiles on the handheld call it just "pass".
    [InlineData("pass = correct horse", "pass = ********")]
    [InlineData("psk=\"abc\"", "psk=********")]
    [InlineData("compass = 1", "compass = 1")]
    [InlineData("cheevos_token = \"\"", "cheevos_token = \"\"")]
    [InlineData("{\"user\":\"a\",\"password\":\"b\",\"n\":1}", "{\"user\":\"a\",\"password\":********,\"n\":1}")]
    [InlineData("password = \"ab\"cd\"", "password = ********")]
    [InlineData("password = hunter2\r\nx = 1\r\n", "password = ********\r\nx = 1\r\n")]
    [InlineData("Loading Secret of Mana.sfc", "Loading Secret of Mana.sfc")]
    public void Masks_secret_values(string input, string expected) => Assert.Equal(expected, SecretMask.Mask(input));

    [Fact]
    public void Secrets_lists_keys_and_values() =>
        Assert.Equal(
            [("cheevos_password", "\"hunter2\""), ("api_token", "abc")],
            SecretMask.Secrets("cheevos_password = \"hunter2\"\nvolume = 3\napi_token=abc\n"));

    [Fact]
    public void A_very_long_line_is_masked_quickly()
    {
        // Minified JSON and encoded blobs have runs like this, and reading them must not stall the server.
        var text = new string('x', 30_000) + " password = a" + new string(' ', 30_000) + "b";
        var started = System.Diagnostics.Stopwatch.StartNew();

        var masked = SecretMask.Mask(text);

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(2), $"took {started.Elapsed}");
        Assert.EndsWith("password = ********", masked);
    }
}

using AnbernicMcp;
using AnbernicMcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);

// Stdout carries the protocol, so every log line goes to stderr.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddAnbernic(Settings.FromEnvironment(Environment.GetEnvironmentVariable));
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<DeviceTools>()
    .WithTools<FileTools>()
    .WithTools<ChangeTools>()
    .WithTools<GameTools>()
    .WithTools<SaveTools>();

await builder.Build().RunAsync();

using AnbernicMcp;
using AnbernicMcp.Tools;
#if WINDOWS
using AnbernicMcp.Usb;
using AnbernicMcp.Usb.Windows;
#endif
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);

// Stdout carries the protocol, so every log line goes to stderr.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

var settings = Settings.FromEnvironment(Environment.GetEnvironmentVariable);
#if WINDOWS
// Before AddAnbernic, which otherwise settles that there is no USB here.
if (settings.UseUsb) builder.Services.AddSingleton<IUsbHandheld, MtpHandheld>();
#endif
builder.Services.AddAnbernic(settings);
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<DeviceTools>()
    .WithTools<FileTools>()
    .WithTools<ChangeTools>()
    .WithTools<GameTools>()
    .WithTools<SaveTools>()
    .WithTools<CopyTools>()
    .WithCopyGuard();

await builder.Build().RunAsync();

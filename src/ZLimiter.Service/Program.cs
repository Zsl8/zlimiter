using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZLimiter.Core.Ipc;
using ZLimiter.Service;

// ZLimiter.Service entry point.
//
// Runs either:
//   * as a console app  (double-click / `dotnet run`) for development, or
//   * as a Windows Service (when started by the SCM after `sc create`).
//
// Either way it needs Administrator: ETW kernel sessions and the WinDivert driver
// both require elevation. When run as a console without elevation, it logs the
// degraded state instead of crashing.

var builder = Host.CreateApplicationBuilder(args);

// Lets the same binary run under the Service Control Manager.
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = IpcConstants.ServiceName;
});

builder.Services.AddHostedService<MonitorWorker>();

builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "HH:mm:ss ";
});

// When installed as a Windows Service, also write to the Windows Event Log.
if (OperatingSystem.IsWindows())
    builder.Logging.AddEventLog(settings => settings.SourceName = "ZLimiter");

var host = builder.Build();
host.Run();

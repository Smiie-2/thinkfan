using Microsoft.Extensions.Hosting.WindowsServices;
using ThinkFan.Core.Control;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Profiles;
using ThinkFan.Core.Safety;
using ThinkFan.Ipc;
using ThinkFan.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "ThinkFan Service");
builder.Services.Configure<ServiceOptions>(builder.Configuration.GetSection("ThinkFan"));
builder.Services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ServiceOptions>>().Value);
builder.Services.AddSingleton<IEcTransport>(_ =>
{
    var io = new PawnIoPortIo(EcPortLayout.Type2Classic);
    var transport = new AcpiEcTransport(io);
    transport.Open();
    return transport;
});
builder.Services.AddSingleton(sp => new ThinkPadFan(sp.GetRequiredService<IEcTransport>()));
builder.Services.AddSingleton(sp => new FanController(sp.GetRequiredService<ThinkPadFan>(), ProfileLibrary.Balanced,
    new FanControllerOptions { SafetyOptions = new SafetyOptions { HeartbeatTimeout = TimeSpan.FromSeconds(sp.GetRequiredService<ServiceOptions>().HeartbeatTimeoutSeconds) } }));
builder.Services.AddHostedService<PipeWorker>();
await builder.Build().RunAsync();

internal sealed class PipeWorker(ThinkPadFan fan, FanController controller, ServiceOptions options, ILogger<PipeWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await using var pipe = IpcPipe.CreateServer();
            try { await pipe.WaitForConnectionAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            var session = new FanSession(fan, controller, options);
            try
            {
                var read = IpcPipe.ReadMessageAsync(pipe, cancellationToken: stoppingToken).AsTask();
                while (pipe.IsConnected && !stoppingToken.IsCancellationRequested)
                {
                    var delay = Task.Delay(TimeSpan.FromMilliseconds(Math.Max(50, options.PollIntervalMilliseconds)), stoppingToken);
                    var completed = await Task.WhenAny(read, delay);
                    if (completed == read)
                    {
                        var message = await read;
                        if (message is null) break;
                        var response = session.Handle(message);
                        if (response is not null) await IpcPipe.WriteMessageAsync(pipe, response, stoppingToken);
                        read = IpcPipe.ReadMessageAsync(pipe, cancellationToken: stoppingToken).AsTask();
                    }
                    else session.Maintain();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (IOException ex) { logger.LogDebug(ex, "IPC client disconnected"); }
            catch (Exception ex) { logger.LogError(ex, "IPC session failed"); }
            finally { session.Disconnect(); }
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        controller.HandBack(ThinkFan.Core.Safety.SafetyExitReason.Shutdown);
        return base.StopAsync(cancellationToken);
    }
}

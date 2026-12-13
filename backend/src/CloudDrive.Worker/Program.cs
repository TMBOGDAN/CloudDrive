using CloudDrive.Infrastructure;
using CloudDrive.Infrastructure.Persistence;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddCloudDrive(builder.Configuration);
builder.Services.AddHostedService<Worker>();
await builder.Build().RunAsync();

sealed class Worker(IServiceScopeFactory scopes, ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastSweep = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope(); var processor = scope.ServiceProvider.GetRequiredService<JobProcessor>();
                try { await scope.ServiceProvider.GetRequiredService<EmailSender>().SendPendingAsync(stoppingToken); }
                catch (Exception e) when (e is not OperationCanceledException) { logger.LogWarning(e, "Email delivery failed; queued messages remain available for retry"); }
                if (DateTimeOffset.UtcNow - lastSweep > TimeSpan.FromSeconds(30)) { await processor.SweepAsync(stoppingToken); lastSweep = DateTimeOffset.UtcNow; }
                if (!await processor.RunOneAsync(stoppingToken)) await Task.Delay(1000, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { logger.LogError(e, "Worker iteration failed"); await Task.Delay(3000, stoppingToken); }
        }
    }
}

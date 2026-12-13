using CloudDrive.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace CloudDrive.Api;

public sealed class NotificationHub : Hub;
public sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) => connection.User?.FindFirst("sub")?.Value;
}
public sealed class NotificationRelay(IServiceScopeFactory scopes, IHubContext<NotificationHub> hub, ILogger<NotificationRelay> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var events = await db.Notifications.AsNoTracking().Where(x => x.DeliveredAt == null).OrderBy(x => x.CreatedAt).Take(20).ToListAsync(stoppingToken);
                foreach (var e in events)
                {
                    // Best-effort push. The persisted feed is always the recovery authority.
                    var claim = await db.Notifications.Where(x => x.Id == e.Id && x.DeliveredAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.DeliveredAt, DateTimeOffset.UtcNow), stoppingToken);
                    if (claim == 1) await hub.Clients.User(e.UserId.ToString()).SendAsync("notification", new { e.Id, e.EntryId }, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { logger.LogWarning(e, "Realtime relay unavailable; clients recover through notification polling"); }
            await Task.Delay(2000, stoppingToken);
        }
    }
}

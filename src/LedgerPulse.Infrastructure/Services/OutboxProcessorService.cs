using LedgerPulse.Core.Domain;
using LedgerPulse.Infrastructure.Persistence;
using LedgerPulse.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LedgerPulse.Infrastructure.Services;

public sealed record OutboxBatchResult(int Processed, int Retried, int DeadLettered);

public sealed class OutboxDispatcher(LedgerDbContext db, LedgerMetrics metrics, ILogger<OutboxDispatcher> logger)
{
    public async Task<OutboxBatchResult> ProcessDueMessagesAsync(
        bool ignoreBackoffForSimulation = false,
        int batchSize = 50,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var query = db.OutboxMessages
            .Where(m => m.Status == OutboxStatus.Pending);

        if (!ignoreBackoffForSimulation)
        {
            query = query.Where(m => m.NextAttemptAtUtc <= now);
        }

        var messages = await query
            .OrderBy(m => m.CreatedAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

        int processed = 0, retried = 0, deadLettered = 0;

        foreach (var msg in messages)
        {
            using var activity = LedgerMetrics.ActivitySource.StartActivity("DispatchOutboxMessage");
            activity?.SetTag("outbox.id", msg.Id);
            activity?.SetTag("outbox.event_type", msg.EventType);

            msg.Attempts++;
            msg.ConcurrencyVersion++;

            // Delivery is simulated here. A real implementation publishes the message to a broker
            // at this point and treats an exception as a failure.
            var shouldFail = msg.SimulatePermanentFailure
                || (msg.SimulateTransientFailure && msg.Attempts == 1);

            if (shouldFail)
            {
                msg.LastError = msg.SimulatePermanentFailure
                    ? "Downstream ERP webhook returned HTTP 422 Unprocessable Entity (permanent)."
                    : "Downstream broker timeout (HTTP 503 transient), scheduled exponential retry.";

                if (msg.Attempts >= msg.MaxAttempts)
                {
                    msg.Status = OutboxStatus.DeadLettered;
                    deadLettered++;
                    metrics.OutboxDeadLettered.Add(1);
                    logger.LogWarning("Outbox message {MessageId} ({CorrelationId}) moved to DLQ after {Attempts} attempts.",
                        msg.Id, msg.CorrelationId, msg.Attempts);
                }
                else
                {
                    var backoffSeconds = Math.Pow(2, msg.Attempts);
                    msg.NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(backoffSeconds);
                    retried++;
                }
            }
            else
            {
                msg.Status = OutboxStatus.Processed;
                msg.ProcessedAtUtc = DateTime.UtcNow;
                msg.LastError = null;
                processed++;
                metrics.OutboxProcessed.Add(1);
            }
        }

        if (messages.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return new OutboxBatchResult(processed, retried, deadLettered);
    }

    public async Task<bool> ReplayDeadLetterAsync(Guid messageId, CancellationToken ct = default)
    {
        var msg = await db.OutboxMessages.FirstOrDefaultAsync(m => m.Id == messageId, ct);
        if (msg is null || msg.Status != OutboxStatus.DeadLettered)
            return false;

        msg.Status = OutboxStatus.Pending;
        msg.Attempts = 0;
        msg.SimulatePermanentFailure = false;
        msg.SimulateTransientFailure = false;
        msg.LastError = "Requeued manually from Dead-Letter Queue.";
        msg.NextAttemptAtUtc = DateTime.UtcNow;
        msg.ConcurrencyVersion++;

        await db.SaveChangesAsync(ct);
        return true;
    }
}

public sealed class OutboxBackgroundWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<OutboxBackgroundWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<OutboxDispatcher>();
                await dispatcher.ProcessDueMessagesAsync(ct: stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error while polling transactional outbox.");
            }
        }
    }
}

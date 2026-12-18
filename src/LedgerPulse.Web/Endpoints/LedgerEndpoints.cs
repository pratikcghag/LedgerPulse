using LedgerPulse.Core.Domain;
using LedgerPulse.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;

namespace LedgerPulse.Web.Endpoints;

public static class LedgerEndpoints
{
    public static IEndpointRouteBuilder MapLedgerEndpoints(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api");

        api.MapGet("/summary", async (ReconciliationService service, CancellationToken ct) =>
            Results.Ok(await service.GetDashboardSummaryAsync(ct)));

        api.MapGet("/reconciliation", async (ReconciliationService service, CancellationToken ct) =>
            Results.Ok(await service.GetReconciliationRecordsAsync(ct)));

        api.MapGet("/outbox", async (ReconciliationService service, CancellationToken ct) =>
            Results.Ok(await service.GetRecentOutboxMessagesAsync(40, ct)));

        api.MapPost("/ingest/invoice", async (
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            [FromBody] ErpInvoice invoice,
            IngestionService ingestion,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(idempotencyKey))
                return Results.BadRequest(new { error = "Idempotency-Key header is required." });

            var result = await ingestion.IngestInvoiceAsync(idempotencyKey, invoice, ct: ct);
            return result.Outcome switch
            {
                IngestionOutcome.Accepted => Results.Created($"/api/reconciliation", result),
                IngestionOutcome.DuplicateBlocked => Results.Ok(result),
                IngestionOutcome.IdempotencyConflict => Results.Conflict(result),
                _ => Results.BadRequest(result)
            };
        });

        api.MapPost("/ingest/settlement", async (
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            [FromBody] PaymentSettlement settlement,
            IngestionService ingestion,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(idempotencyKey))
                return Results.BadRequest(new { error = "Idempotency-Key header is required." });

            var result = await ingestion.IngestSettlementAsync(idempotencyKey, settlement, ct: ct);
            return result.Outcome switch
            {
                IngestionOutcome.Accepted => Results.Created($"/api/reconciliation", result),
                IngestionOutcome.DuplicateBlocked => Results.Ok(result),
                IngestionOutcome.IdempotencyConflict => Results.Conflict(result),
                _ => Results.BadRequest(result)
            };
        });

        api.MapPost("/chaos/run", async (
            [FromQuery] int invoices,
            ReconciliationService service,
            CancellationToken ct) =>
        {
            var count = Math.Clamp(invoices <= 0 ? 35 : invoices, 5, 250);
            var report = await service.RunChaosBurstAsync(count, ct: ct);
            return Results.Ok(report);
        });

        return routes;
    }
}

using LedgerPulse.Core.Services;
using LedgerPulse.Infrastructure.Persistence;
using LedgerPulse.Infrastructure.Services;
using LedgerPulse.Infrastructure.Telemetry;
using LedgerPulse.Web.Components;
using LedgerPulse.Web.Endpoints;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var provider = builder.Configuration["Database:Provider"] ?? "Sqlite";
var connectionString = builder.Configuration.GetConnectionString("LedgerDb")
    ?? "Data Source=ledgerpulse.db";

builder.Services.AddDbContext<LedgerDbContext>(options =>
{
    if (string.Equals(provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
    {
        options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure(3));
    }
    else
    {
        options.UseSqlite(connectionString);
    }
});

builder.Services.AddSingleton<LedgerMetrics>();
builder.Services.AddSingleton<ReconciliationEngine>();
builder.Services.AddSingleton<ChaosEventGenerator>();
builder.Services.AddScoped<IngestionService>();
builder.Services.AddScoped<OutboxDispatcher>();
builder.Services.AddScoped<ReconciliationService>();
builder.Services.AddHostedService<OutboxBackgroundWorker>();

builder.Services.AddHealthChecks();

builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService(LedgerMetrics.ServiceName, serviceVersion: "1.0.0"))
    .WithTracing(t => t
        .AddSource(LedgerMetrics.ServiceName)
        .AddAspNetCoreInstrumentation())
    .WithMetrics(m => m
        .AddMeter(LedgerMetrics.ServiceName)
        .AddAspNetCoreInstrumentation());

var app = builder.Build();

// Ensure database schema exists and seed one initial chaos run so first-time visitors see live data
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
    await db.Database.EnsureCreatedAsync();

    if (!await db.ErpInvoices.AnyAsync())
    {
        var recon = scope.ServiceProvider.GetRequiredService<ReconciliationService>();
        await recon.RunChaosBurstAsync(invoiceCount: 30, seed: 2026);
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStaticFiles();
app.UseAntiforgery();

app.MapHealthChecks("/health");
app.MapLedgerEndpoints();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

// src/AnalyticsService/Program.cs + SignalR Hub

using AnalyticsService.Hubs;
using AnalyticsService.Services;
using Azure.Messaging.ServiceBus;
using Serilog;

Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

builder.Services.AddSingleton(new ServiceBusClient(
    builder.Configuration["AzureServiceBus:ConnectionString"] ?? ""));

builder.Services.AddSingleton<MetricsStore>();
builder.Services.AddHostedService<MetricsConsumer>();

// SignalR for real-time dashboard push
builder.Services.AddSignalR();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

builder.Services.AddControllers();
builder.Services.AddHealthChecks();

var app = builder.Build();
app.UseCors();
app.MapHub<DashboardHub>("/hubs/dashboard");
app.MapControllers();
app.MapHealthChecks("/health");
app.Run();

// ── Metrics in-memory store ───────────────────────────────────────────────────
namespace AnalyticsService.Services;
using Shared.Events;

public class MetricsStore
{
    private readonly object _lock = new();
    private long _totalTickets;
    private long _resolvedTickets;
    private long _criticalTickets;
    private long _aiTriagesCompleted;
    private readonly Queue<(DateTime, TicketPriority)> _recentTickets = new();
    private readonly Dictionary<string, int> _categoryBreakdown = new();

    public void RecordTicketCreated(TicketCreatedEvent e)
    {
        lock (_lock)
        {
            _totalTickets++;
            if (e.Priority == TicketPriority.Critical) _criticalTickets++;
            _recentTickets.Enqueue((DateTime.UtcNow, e.Priority));
            while (_recentTickets.Count > 1000) _recentTickets.Dequeue();
            var cat = e.Category.ToString();
            _categoryBreakdown[cat] = _categoryBreakdown.GetValueOrDefault(cat, 0) + 1;
        }
    }

    public void RecordTicketResolved() { lock (_lock) _resolvedTickets++; }
    public void RecordAITriage() { lock (_lock) _aiTriagesCompleted++; }

    public DashboardSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            var last24h = _recentTickets.Count(t => t.Item1 > DateTime.UtcNow.AddHours(-24));
            return new DashboardSnapshot
            {
                TotalTickets = _totalTickets,
                ResolvedTickets = _resolvedTickets,
                CriticalTickets = _criticalTickets,
                AITriagesCompleted = _aiTriagesCompleted,
                TicketsLast24h = last24h,
                ResolutionRate = _totalTickets > 0 ? (double)_resolvedTickets / _totalTickets : 0,
                CategoryBreakdown = new Dictionary<string, int>(_categoryBreakdown),
                GeneratedAt = DateTime.UtcNow,
            };
        }
    }
}

public record DashboardSnapshot
{
    public long TotalTickets { get; init; }
    public long ResolvedTickets { get; init; }
    public long CriticalTickets { get; init; }
    public long AITriagesCompleted { get; init; }
    public long TicketsLast24h { get; init; }
    public double ResolutionRate { get; init; }
    public Dictionary<string, int> CategoryBreakdown { get; init; } = new();
    public DateTime GeneratedAt { get; init; }
}

// ── Service Bus consumer for analytics ───────────────────────────────────────
public class MetricsConsumer : BackgroundService
{
    private readonly ServiceBusProcessor _processor;
    private readonly MetricsStore _store;
    private readonly ILogger<MetricsConsumer> _logger;

    public MetricsConsumer(ServiceBusClient client, MetricsStore store, ILogger<MetricsConsumer> logger)
    {
        _store = store;
        _logger = logger;
        _processor = client.CreateProcessor("ticket-events", "analytics-subscription",
            new ServiceBusProcessorOptions { MaxConcurrentCalls = 5, AutoCompleteMessages = false });
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        _processor.ProcessMessageAsync += HandleAsync;
        _processor.ProcessErrorAsync += e => { _logger.LogError(e.Exception, "Analytics bus error"); return Task.CompletedTask; };
        await _processor.StartProcessingAsync(ct);
        await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { });
        await _processor.StopProcessingAsync();
    }

    private async Task HandleAsync(ProcessMessageEventArgs args)
    {
        var subject = args.Message.Subject;
        var body = args.Message.Body.ToStream();

        if (subject == "TicketCreated")
        {
            var e = System.Text.Json.JsonSerializer.Deserialize<TicketCreatedEvent>(body);
            if (e != null) _store.RecordTicketCreated(e);
        }
        else if (subject == "TicketStatusChanged")
        {
            var e = System.Text.Json.JsonSerializer.Deserialize<TicketStatusChangedEvent>(body);
            if (e?.NewStatus == TicketStatus.Resolved) _store.RecordTicketResolved();
        }
        else if (subject == "TicketAITriageCompleted")
        {
            _store.RecordAITriage();
        }

        await args.CompleteMessageAsync(args.Message);
    }
}

// ── SignalR Hub ───────────────────────────────────────────────────────────────
namespace AnalyticsService.Hubs;
using AnalyticsService.Services;
using Microsoft.AspNetCore.SignalR;

public class DashboardHub : Hub
{
    private readonly MetricsStore _store;
    private readonly ILogger<DashboardHub> _logger;

    public DashboardHub(MetricsStore store, ILogger<DashboardHub> logger)
    {
        _store = store;
        _logger = logger;
    }

    // Client calls this to get an immediate snapshot on connect
    public DashboardSnapshot GetSnapshot() => _store.GetSnapshot();

    public override Task OnConnectedAsync()
    {
        _logger.LogInformation("Dashboard client connected: {Id}", Context.ConnectionId);
        return base.OnConnectedAsync();
    }
}

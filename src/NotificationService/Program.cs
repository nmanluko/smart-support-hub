// src/NotificationService/Program.cs + Consumers

using Azure.Messaging.ServiceBus;
using NotificationService.Consumers;
using NotificationService.Services;
using Serilog;

Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

builder.Services.AddSingleton(new ServiceBusClient(
    builder.Configuration["AzureServiceBus:ConnectionString"] ?? ""));

builder.Services.AddSingleton<IEmailService, SmtpEmailService>();
builder.Services.AddHostedService<TicketNotificationConsumer>();
builder.Services.AddHealthChecks();
builder.Services.AddControllers();

var app = builder.Build();
app.MapHealthChecks("/health");
app.MapControllers();
app.Run();

// ──────────────────────────────────────────────────────────────────────────────
// Notification Consumer
namespace NotificationService.Consumers;

using Shared.Events;
using NotificationService.Services;
using System.Text.Json;

public class TicketNotificationConsumer : BackgroundService
{
    private readonly ServiceBusProcessor _processor;
    private readonly IEmailService _emailService;
    private readonly ILogger<TicketNotificationConsumer> _logger;

    public TicketNotificationConsumer(
        ServiceBusClient client,
        IEmailService emailService,
        ILogger<TicketNotificationConsumer> logger)
    {
        _emailService = emailService;
        _logger = logger;
        _processor = client.CreateProcessor("ticket-events", "notification-subscription",
            new ServiceBusProcessorOptions { MaxConcurrentCalls = 10, AutoCompleteMessages = false });
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        _processor.ProcessMessageAsync += HandleAsync;
        _processor.ProcessErrorAsync += ErrorAsync;
        await _processor.StartProcessingAsync(ct);
        await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { });
        await _processor.StopProcessingAsync();
    }

    private async Task HandleAsync(ProcessMessageEventArgs args)
    {
        try
        {
            switch (args.Message.Subject)
            {
                case "TicketCreated":
                    var created = JsonSerializer.Deserialize<TicketCreatedEvent>(args.Message.Body.ToStream());
                    if (created != null)
                        await _emailService.SendAsync(created.CustomerEmail,
                            $"[Ticket #{created.TicketId.ToString()[..8]}] We received your request",
                            $"Hi,\n\nWe've received your support request: \"{created.Title}\".\n" +
                            $"Our team will respond within our SLA window.\n\nTicket ID: {created.TicketId}");
                    break;

                case "TicketAssigned":
                    var assigned = JsonSerializer.Deserialize<TicketAssignedEvent>(args.Message.Body.ToStream());
                    if (assigned != null)
                        await _emailService.SendAsync(assigned.CustomerEmail,
                            $"Your ticket has been assigned",
                            $"Hi,\n\nYour ticket \"{assigned.TicketTitle}\" has been assigned to {assigned.AssignedToAgentName}." +
                            $"\n\nWe're actively working on it.");
                    break;

                case "TicketStatusChanged":
                    var statusChange = JsonSerializer.Deserialize<TicketStatusChangedEvent>(args.Message.Body.ToStream());
                    if (statusChange?.NewStatus == TicketStatus.Resolved)
                        _logger.LogInformation("Ticket {Id} resolved — would notify customer", statusChange.TicketId);
                    break;
            }

            await args.CompleteMessageAsync(args.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Notification handling failed");
            await args.AbandonMessageAsync(args.Message);
        }
    }

    private Task ErrorAsync(ProcessErrorEventArgs args)
    {
        _logger.LogError(args.Exception, "Service Bus error in notification consumer");
        return Task.CompletedTask;
    }
}

// ──────────────────────────────────────────────────────────────────────────────
// Email Service
namespace NotificationService.Services;

public interface IEmailService
{
    Task SendAsync(string to, string subject, string body);
}

public class SmtpEmailService : IEmailService
{
    private readonly ILogger<SmtpEmailService> _logger;
    public SmtpEmailService(ILogger<SmtpEmailService> logger) => _logger = logger;

    public Task SendAsync(string to, string subject, string body)
    {
        // In production: use SendGrid, Azure Communication Services, or SMTP
        // For demo: log the email
        _logger.LogInformation("EMAIL → {To}\nSubject: {Subject}\nBody: {Body}", to, subject, body);
        return Task.CompletedTask;
    }
}

// src/AITriageService/Services/TicketTriageConsumer.cs
// Consumes TicketCreated events from Azure Service Bus and runs AI triage

using Azure.Messaging.ServiceBus;
using Microsoft.SemanticKernel;
using Shared.Events;
using System.Text.Json;
using AITriageService.Agents;

namespace AITriageService.Services;

public class TicketTriageConsumer : BackgroundService
{
    private readonly ServiceBusProcessor _processor;
    private readonly ServiceBusSender _resultSender;
    private readonly TriageAgent _triageAgent;
    private readonly ILogger<TicketTriageConsumer> _logger;

    public TicketTriageConsumer(
        ServiceBusClient serviceBusClient,
        TriageAgent triageAgent,
        ILogger<TicketTriageConsumer> logger)
    {
        _triageAgent = triageAgent;
        _logger = logger;

        // Subscribe to ticket-created topic
        _processor = serviceBusClient.CreateProcessor(
            topicName: "ticket-events",
            subscriptionName: "ai-triage-subscription",
            new ServiceBusProcessorOptions
            {
                MaxConcurrentCalls = 5,
                AutoCompleteMessages = false,
                MaxAutoLockRenewalDuration = TimeSpan.FromMinutes(5),
            });

        // Publish triage results back to Service Bus
        _resultSender = serviceBusClient.CreateSender("ticket-triage-results");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _processor.ProcessMessageAsync += HandleMessageAsync;
        _processor.ProcessErrorAsync += HandleErrorAsync;

        _logger.LogInformation("AI Triage Consumer started — listening for TicketCreated events");
        await _processor.StartProcessingAsync(stoppingToken);

        // Keep running until cancellation
        await Task.Delay(Timeout.Infinite, stoppingToken).ContinueWith(_ => { });

        await _processor.StopProcessingAsync();
    }

    private async Task HandleMessageAsync(ProcessMessageEventArgs args)
    {
        var subject = args.Message.Subject;
        _logger.LogInformation("Processing message: {Subject} | MessageId: {MessageId}",
            subject, args.Message.MessageId);

        if (subject != "TicketCreated")
        {
            await args.CompleteMessageAsync(args.Message);
            return;
        }

        try
        {
            var ticketEvent = JsonSerializer.Deserialize<TicketCreatedEvent>(
                args.Message.Body.ToStream());

            if (ticketEvent is null)
            {
                _logger.LogWarning("Failed to deserialize TicketCreatedEvent");
                await args.DeadLetterMessageAsync(args.Message, "DeserializationFailed");
                return;
            }

            // Run the AI triage
            var triageResult = await _triageAgent.TriageTicketAsync(ticketEvent, args.CancellationToken);

            // Publish result event
            var completedEvent = new TicketAITriageCompletedEvent
            {
                TicketId = triageResult.TicketId,
                SuggestedPriority = triageResult.SuggestedPriority,
                SuggestedCategory = triageResult.SuggestedCategory,
                SuggestedAssigneeTeam = triageResult.SuggestedTeam,
                DraftReply = triageResult.DraftReply,
                SentimentScore = triageResult.SentimentScore,
                ConfidenceScore = triageResult.ConfidenceScore,
                RelevantKbArticles = triageResult.RelevantKbArticles,
                TriagedAt = DateTime.UtcNow,
            };

            var resultMessage = new ServiceBusMessage(JsonSerializer.SerializeToUtf8Bytes(completedEvent))
            {
                Subject = "TicketAITriageCompleted",
                CorrelationId = args.Message.CorrelationId,
                MessageId = Guid.NewGuid().ToString(),
            };

            await _resultSender.SendMessageAsync(resultMessage, args.CancellationToken);

            _logger.LogInformation(
                "Triage complete for {TicketId}: {Priority} | Sentiment: {Sentiment:F2} | Confidence: {Confidence:F2}",
                triageResult.TicketId, triageResult.SuggestedPriority,
                triageResult.SentimentScore, triageResult.ConfidenceScore);

            await args.CompleteMessageAsync(args.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Triage failed for message {MessageId}", args.Message.MessageId);

            // Abandon — allows retry up to MaxDeliveryCount, then dead-letters
            await args.AbandonMessageAsync(args.Message);
        }
    }

    private Task HandleErrorAsync(ProcessErrorEventArgs args)
    {
        _logger.LogError(args.Exception, "Service Bus processor error. Source: {Source}", args.ErrorSource);
        return Task.CompletedTask;
    }

    public override async ValueTask DisposeAsync()
    {
        await _processor.DisposeAsync();
        await _resultSender.DisposeAsync();
        await base.DisposeAsync();
    }
}

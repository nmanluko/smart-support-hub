// src/AITriageService/Agents/TriageAgent.cs
// Semantic Kernel-powered triage agent using plugins and RAG

using Azure.AI.OpenAI;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.Agents;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using Shared.Events;

namespace AITriageService.Agents;

/// <summary>
/// Semantic Kernel agent that triages support tickets using:
/// 1. Native C# plugins (sentiment, priority classifier)
/// 2. RAG via the KnowledgePlugin (Azure AI Search)
/// 3. Structured output for reliable parsing
/// </summary>
public class TriageAgent
{
    private readonly Kernel _kernel;
    private readonly ILogger<TriageAgent> _logger;
    private const string AgentName = "SupportTriageAgent";
    private const string AgentInstructions = """
        You are an expert support ticket triage agent for a SaaS company.
        
        When given a support ticket, you MUST:
        1. Classify the priority (Critical/High/Medium/Low)
        2. Classify the category (Billing/TechnicalSupport/AccountManagement/ProductFeedback/SecurityIncident/GeneralInquiry/Other)
        3. Determine the best team to handle it
        4. Analyze customer sentiment (-1.0 to 1.0 scale)
        5. Search the knowledge base for relevant articles using the search_knowledge_base function
        6. Draft a helpful, empathetic first response
        
        Priority rules:
        - Critical: data loss, security breach, complete service outage, payment failures
        - High: major feature broken, significant performance issues, billing disputes > $1000
        - Medium: partial feature issues, general technical problems
        - Low: general questions, feature requests, minor bugs
        
        Always use the available plugins before responding.
        Return ONLY valid JSON — no markdown, no extra text.
        """;

    public TriageAgent(Kernel kernel, ILogger<TriageAgent> logger)
    {
        _kernel = kernel;
        _logger = logger;
    }

    public async Task<TriageResult> TriageTicketAsync(TicketCreatedEvent ticketEvent, CancellationToken ct = default)
    {
        _logger.LogInformation("Starting AI triage for ticket {TicketId}", ticketEvent.TicketId);

        var prompt = $"""
            Triage this support ticket and respond with JSON only:

            Ticket ID: {ticketEvent.TicketId}
            Title: {ticketEvent.Title}
            Description: {ticketEvent.Description}
            Customer: {ticketEvent.CustomerEmail}
            Current Priority: {ticketEvent.Priority}
            Category: {ticketEvent.Category}

            Required JSON schema:
            {{
              "suggestedPriority": "Critical|High|Medium|Low",
              "suggestedCategory": "Billing|TechnicalSupport|AccountManagement|ProductFeedback|SecurityIncident|GeneralInquiry|Other",
              "suggestedTeam": "billing-team|tech-support|account-management|security-team|general-support",
              "sentimentScore": <float between -1.0 and 1.0>,
              "confidenceScore": <float between 0.0 and 1.0>,
              "draftReply": "<empathetic, helpful first response — 2-4 sentences>",
              "relevantKbArticles": ["<article id or title>"],
              "reasoning": "<brief explanation of priority/category decision>"
            }}
            """;

        var executionSettings = new OpenAIPromptExecutionSettings
        {
            ResponseFormat = "json_object",
            Temperature = 0.1,
            MaxTokens = 1024,
            FunctionChoiceBehavior = FunctionChoiceBehavior.Auto(),  // Auto-invoke plugins
        };

        var result = await _kernel.InvokePromptAsync(prompt, new KernelArguments(executionSettings), cancellationToken: ct);
        var json = result.GetValue<string>() ?? "{}";

        _logger.LogInformation("AI triage completed for ticket {TicketId}", ticketEvent.TicketId);
        return ParseTriageResult(json, ticketEvent.TicketId);
    }

    private TriageResult ParseTriageResult(string json, Guid ticketId)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;

            return new TriageResult
            {
                TicketId = ticketId,
                SuggestedPriority = Enum.Parse<TicketPriority>(root.GetProperty("suggestedPriority").GetString() ?? "Medium"),
                SuggestedCategory = Enum.Parse<TicketCategory>(root.GetProperty("suggestedCategory").GetString() ?? "GeneralInquiry"),
                SuggestedTeam = root.GetProperty("suggestedTeam").GetString() ?? "general-support",
                SentimentScore = root.GetProperty("sentimentScore").GetSingle(),
                ConfidenceScore = root.GetProperty("confidenceScore").GetSingle(),
                DraftReply = root.GetProperty("draftReply").GetString() ?? string.Empty,
                RelevantKbArticles = root.TryGetProperty("relevantKbArticles", out var articles)
                    ? articles.EnumerateArray().Select(a => a.GetString() ?? "").ToArray()
                    : [],
                Reasoning = root.TryGetProperty("reasoning", out var r) ? r.GetString() ?? "" : "",
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse AI triage result for ticket {TicketId}", ticketId);
            return new TriageResult
            {
                TicketId = ticketId,
                SuggestedPriority = TicketPriority.Medium,
                SuggestedCategory = TicketCategory.GeneralInquiry,
                SuggestedTeam = "general-support",
                ConfidenceScore = 0.0f,
                DraftReply = "Thank you for reaching out. We've received your ticket and will respond shortly.",
            };
        }
    }
}

public record TriageResult
{
    public Guid TicketId { get; init; }
    public TicketPriority SuggestedPriority { get; init; }
    public TicketCategory SuggestedCategory { get; init; }
    public string SuggestedTeam { get; init; } = string.Empty;
    public float SentimentScore { get; init; }
    public float ConfidenceScore { get; init; }
    public string DraftReply { get; init; } = string.Empty;
    public string[] RelevantKbArticles { get; init; } = [];
    public string Reasoning { get; init; } = string.Empty;
}

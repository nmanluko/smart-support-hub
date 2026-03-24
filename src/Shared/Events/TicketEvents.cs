// src/Shared/Events/TicketEvents.cs
// Domain events published to Azure Service Bus

namespace Shared.Events;

public record TicketCreatedEvent
{
    public Guid TicketId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string CustomerEmail { get; init; } = string.Empty;
    public string CustomerId { get; init; } = string.Empty;
    public TicketPriority Priority { get; init; }
    public TicketCategory Category { get; init; }
    public DateTime CreatedAt { get; init; }
    public string CorrelationId { get; init; } = Guid.NewGuid().ToString();
}

public record TicketStatusChangedEvent
{
    public Guid TicketId { get; init; }
    public TicketStatus OldStatus { get; init; }
    public TicketStatus NewStatus { get; init; }
    public string ChangedBy { get; init; } = string.Empty;
    public string? Comment { get; init; }
    public DateTime ChangedAt { get; init; }
    public string CorrelationId { get; init; } = Guid.NewGuid().ToString();
}

public record TicketAssignedEvent
{
    public Guid TicketId { get; init; }
    public string AssignedToAgentId { get; init; } = string.Empty;
    public string AssignedToAgentName { get; init; } = string.Empty;
    public string CustomerEmail { get; init; } = string.Empty;
    public string TicketTitle { get; init; } = string.Empty;
    public DateTime AssignedAt { get; init; }
}

public record TicketAITriageCompletedEvent
{
    public Guid TicketId { get; init; }
    public TicketPriority SuggestedPriority { get; init; }
    public TicketCategory SuggestedCategory { get; init; }
    public string SuggestedAssigneeTeam { get; init; } = string.Empty;
    public string DraftReply { get; init; } = string.Empty;
    public float SentimentScore { get; init; }   // -1 to 1
    public float ConfidenceScore { get; init; }  // 0 to 1
    public string[] RelevantKbArticles { get; init; } = [];
    public DateTime TriagedAt { get; init; }
}

// Enums
public enum TicketStatus  { Open, InProgress, Pending, Resolved, Closed }
public enum TicketPriority { Critical = 1, High = 2, Medium = 3, Low = 4 }
public enum TicketCategory
{
    Billing, TechnicalSupport, AccountManagement,
    ProductFeedback, SecurityIncident, GeneralInquiry, Other
}

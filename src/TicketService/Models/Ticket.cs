// src/TicketService/Models/Ticket.cs
// Ticket aggregate root with full lifecycle management

using Shared.Events;

namespace TicketService.Models;

public class Ticket
{
    public Guid Id { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public string CustomerId { get; private set; } = string.Empty;
    public string CustomerEmail { get; private set; } = string.Empty;
    public TicketStatus Status { get; private set; }
    public TicketPriority Priority { get; private set; }
    public TicketCategory Category { get; private set; }
    public string? AssignedAgentId { get; private set; }
    public string? AssignedAgentName { get; private set; }
    public string? AIDraftReply { get; private set; }
    public float? AISentimentScore { get; private set; }
    public TicketPriority? AISuggestedPriority { get; private set; }
    public bool AITriageCompleted { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public DateTime? SlaDeadline { get; private set; }
    public List<TicketComment> Comments { get; private set; } = [];
    public List<TicketAuditEntry> AuditLog { get; private set; } = [];

    // For EF Core
    private Ticket() { }

    public static Ticket Create(
        string title,
        string description,
        string customerId,
        string customerEmail,
        TicketPriority priority = TicketPriority.Medium,
        TicketCategory category = TicketCategory.GeneralInquiry)
    {
        var ticket = new Ticket
        {
            Id = Guid.NewGuid(),
            Title = title,
            Description = description,
            CustomerId = customerId,
            CustomerEmail = customerEmail,
            Status = TicketStatus.Open,
            Priority = priority,
            Category = category,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            SlaDeadline = CalculateSlaDeadline(priority),
        };

        ticket.AddAuditEntry("system", $"Ticket created with priority {priority}");
        return ticket;
    }

    public void Assign(string agentId, string agentName)
    {
        AssignedAgentId = agentId;
        AssignedAgentName = agentName;
        Status = TicketStatus.InProgress;
        UpdatedAt = DateTime.UtcNow;
        AddAuditEntry(agentId, $"Assigned to {agentName}");
    }

    public void UpdateStatus(TicketStatus newStatus, string changedBy, string? comment = null)
    {
        var oldStatus = Status;
        Status = newStatus;
        UpdatedAt = DateTime.UtcNow;

        if (newStatus == TicketStatus.Resolved || newStatus == TicketStatus.Closed)
            ResolvedAt = DateTime.UtcNow;

        AddAuditEntry(changedBy, $"Status changed from {oldStatus} to {newStatus}" +
            (comment != null ? $": {comment}" : ""));
    }

    public void ApplyAITriage(TicketAITriageCompletedEvent triage)
    {
        AISuggestedPriority = triage.SuggestedPriority;
        AIDraftReply = triage.DraftReply;
        AISentimentScore = triage.SentimentScore;
        AITriageCompleted = true;

        // Auto-escalate critical AI-detected tickets
        if (triage.SuggestedPriority == TicketPriority.Critical && Priority > TicketPriority.Critical)
        {
            Priority = TicketPriority.Critical;
            SlaDeadline = CalculateSlaDeadline(TicketPriority.Critical);
            AddAuditEntry("ai-triage", "Priority auto-escalated to Critical by AI triage");
        }

        UpdatedAt = DateTime.UtcNow;
        AddAuditEntry("ai-triage", $"AI triage completed. Suggested: {triage.SuggestedPriority}/{triage.SuggestedCategory}");
    }

    public void AddComment(string authorId, string authorName, string body, bool isInternal = false)
    {
        Comments.Add(new TicketComment
        {
            Id = Guid.NewGuid(),
            TicketId = Id,
            AuthorId = authorId,
            AuthorName = authorName,
            Body = body,
            IsInternal = isInternal,
            CreatedAt = DateTime.UtcNow,
        });
        UpdatedAt = DateTime.UtcNow;
    }

    public bool IsBreachingSla() => SlaDeadline.HasValue && DateTime.UtcNow > SlaDeadline.Value
                                    && Status != TicketStatus.Resolved && Status != TicketStatus.Closed;

    private void AddAuditEntry(string actor, string action) =>
        AuditLog.Add(new TicketAuditEntry { Actor = actor, Action = action, Timestamp = DateTime.UtcNow });

    private static DateTime CalculateSlaDeadline(TicketPriority priority) => priority switch
    {
        TicketPriority.Critical => DateTime.UtcNow.AddHours(1),
        TicketPriority.High     => DateTime.UtcNow.AddHours(4),
        TicketPriority.Medium   => DateTime.UtcNow.AddHours(24),
        TicketPriority.Low      => DateTime.UtcNow.AddDays(3),
        _                       => DateTime.UtcNow.AddDays(7),
    };
}

public class TicketComment
{
    public Guid Id { get; set; }
    public Guid TicketId { get; set; }
    public string AuthorId { get; set; } = string.Empty;
    public string AuthorName { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public bool IsInternal { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class TicketAuditEntry
{
    public string Actor { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
}

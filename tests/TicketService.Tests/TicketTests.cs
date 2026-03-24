// tests/TicketService.Tests/TicketTests.cs
// xUnit tests for the Ticket aggregate root

using Shared.Events;
using TicketService.Models;
using Xunit;

namespace TicketService.Tests;

public class TicketTests
{
    // ── Creation ──────────────────────────────────────────────────────────────
    [Fact]
    public void Create_ShouldSetCorrectDefaults()
    {
        var ticket = Ticket.Create("Login broken", "Can't log in", "cust-1", "user@test.com");

        Assert.NotEqual(Guid.Empty, ticket.Id);
        Assert.Equal(TicketStatus.Open, ticket.Status);
        Assert.Equal(TicketPriority.Medium, ticket.Priority);
        Assert.Equal("Login broken", ticket.Title);
        Assert.NotNull(ticket.SlaDeadline);
        Assert.True(ticket.SlaDeadline > DateTime.UtcNow);
    }

    [Theory]
    [InlineData(TicketPriority.Critical, 2)]     // 1 hour + small buffer
    [InlineData(TicketPriority.High, 5)]          // 4 hours
    [InlineData(TicketPriority.Medium, 25)]       // 24 hours
    [InlineData(TicketPriority.Low, 73)]          // 3 days
    public void Create_ShouldSetCorrectSlaDeadline(TicketPriority priority, int expectedHoursApprox)
    {
        var ticket = Ticket.Create("Test", "Test", "c1", "e@test.com", priority);

        var hoursUntilSla = (ticket.SlaDeadline!.Value - DateTime.UtcNow).TotalHours;
        Assert.True(hoursUntilSla > 0);
        Assert.True(hoursUntilSla <= expectedHoursApprox);
    }

    // ── Assignment ────────────────────────────────────────────────────────────
    [Fact]
    public void Assign_ShouldSetAgentAndChangeStatus()
    {
        var ticket = Ticket.Create("Issue", "Desc", "c1", "e@test.com");

        ticket.Assign("agent-42", "Alice Smith");

        Assert.Equal("agent-42", ticket.AssignedAgentId);
        Assert.Equal("Alice Smith", ticket.AssignedAgentName);
        Assert.Equal(TicketStatus.InProgress, ticket.Status);
    }

    // ── Status transitions ────────────────────────────────────────────────────
    [Fact]
    public void UpdateStatus_ToResolved_ShouldSetResolvedAt()
    {
        var ticket = Ticket.Create("Issue", "Desc", "c1", "e@test.com");

        ticket.UpdateStatus(TicketStatus.Resolved, "agent-1", "Fixed in v2.1");

        Assert.Equal(TicketStatus.Resolved, ticket.Status);
        Assert.NotNull(ticket.ResolvedAt);
        Assert.True(ticket.ResolvedAt <= DateTime.UtcNow);
    }

    [Fact]
    public void UpdateStatus_ShouldAddAuditEntry()
    {
        var ticket = Ticket.Create("Issue", "Desc", "c1", "e@test.com");
        var initialAuditCount = ticket.AuditLog.Count;

        ticket.UpdateStatus(TicketStatus.Pending, "agent-1", "Waiting on customer");

        Assert.Equal(initialAuditCount + 1, ticket.AuditLog.Count);
        Assert.Contains(ticket.AuditLog, a => a.Action.Contains("Pending"));
    }

    // ── AI Triage ────────────────────────────────────────────────────────────
    [Fact]
    public void ApplyAITriage_ShouldSetAIFields()
    {
        var ticket = Ticket.Create("Billing error", "Charged twice", "c1", "e@test.com");

        var triage = new TicketAITriageCompletedEvent
        {
            TicketId = ticket.Id,
            SuggestedPriority = TicketPriority.High,
            SuggestedCategory = TicketCategory.Billing,
            SuggestedAssigneeTeam = "billing-team",
            DraftReply = "We apologize for the double charge. We're investigating.",
            SentimentScore = -0.7f,
            ConfidenceScore = 0.92f,
            RelevantKbArticles = ["billing-faq-001"],
            TriagedAt = DateTime.UtcNow,
        };

        ticket.ApplyAITriage(triage);

        Assert.True(ticket.AITriageCompleted);
        Assert.Equal(TicketPriority.High, ticket.AISuggestedPriority);
        Assert.Equal(-0.7f, ticket.AISentimentScore);
        Assert.NotEmpty(ticket.AIDraftReply!);
    }

    [Fact]
    public void ApplyAITriage_Critical_ShouldEscalatePriority()
    {
        // Start as Medium
        var ticket = Ticket.Create("Data loss", "All files gone", "c1", "e@test.com", TicketPriority.Medium);

        var triage = new TicketAITriageCompletedEvent
        {
            TicketId = ticket.Id,
            SuggestedPriority = TicketPriority.Critical,  // AI detects data loss
            SuggestedCategory = TicketCategory.TechnicalSupport,
            SuggestedAssigneeTeam = "tech-support",
            DraftReply = "We're treating this as critical.",
            SentimentScore = -0.95f,
            ConfidenceScore = 0.98f,
            TriagedAt = DateTime.UtcNow,
        };

        ticket.ApplyAITriage(triage);

        // Should auto-escalate from Medium → Critical
        Assert.Equal(TicketPriority.Critical, ticket.Priority);
        Assert.Contains(ticket.AuditLog, a => a.Action.Contains("escalated"));
    }

    // ── Comments ──────────────────────────────────────────────────────────────
    [Fact]
    public void AddComment_ShouldAppendToCommentsList()
    {
        var ticket = Ticket.Create("Issue", "Desc", "c1", "e@test.com");

        ticket.AddComment("agent-1", "Bob", "Looking into this now.", isInternal: false);
        ticket.AddComment("agent-1", "Bob", "Internal note: suspect DB issue", isInternal: true);

        Assert.Equal(2, ticket.Comments.Count);
        Assert.Equal(1, ticket.Comments.Count(c => c.IsInternal));
        Assert.Equal(1, ticket.Comments.Count(c => !c.IsInternal));
    }

    // ── SLA ───────────────────────────────────────────────────────────────────
    [Fact]
    public void IsBreachingSla_ShouldReturnFalse_WhenRecentlyCreated()
    {
        var ticket = Ticket.Create("Issue", "Desc", "c1", "e@test.com", TicketPriority.High);
        Assert.False(ticket.IsBreachingSla());
    }

    [Fact]
    public void IsBreachingSla_ShouldReturnFalse_WhenResolved()
    {
        var ticket = Ticket.Create("Issue", "Desc", "c1", "e@test.com", TicketPriority.High);
        ticket.UpdateStatus(TicketStatus.Resolved, "agent-1");
        // Even if deadline passed, resolved tickets don't breach SLA
        Assert.False(ticket.IsBreachingSla());
    }
}

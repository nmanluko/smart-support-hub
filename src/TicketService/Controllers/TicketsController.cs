// src/TicketService/Controllers/TicketsController.cs

using Azure.Messaging.ServiceBus;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shared.Events;
using System.Text.Json;
using TicketService.Data;
using TicketService.Models;

namespace TicketService.Controllers;

[ApiController]
[Route("api/[controller]")]
[Produces("application/json")]
public class TicketsController(TicketDbContext db, ServiceBusSender sender, ILogger<TicketsController> logger)
    : ControllerBase
{
    // ── Create ticket ───────────────────────────────────────────────────────
    [HttpPost]
    [ProducesResponseType(typeof(Ticket), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateTicket([FromBody] CreateTicketRequest request, CancellationToken ct)
    {
        var ticket = Ticket.Create(
            request.Title,
            request.Description,
            request.CustomerId,
            request.CustomerEmail,
            request.Priority,
            request.Category
        );

        db.Tickets.Add(ticket);
        await db.SaveChangesAsync(ct);

        // Publish domain event to Service Bus — triggers AI triage asynchronously
        var @event = new TicketCreatedEvent
        {
            TicketId = ticket.Id,
            Title = ticket.Title,
            Description = ticket.Description,
            CustomerEmail = ticket.CustomerEmail,
            CustomerId = ticket.CustomerId,
            Priority = ticket.Priority,
            Category = ticket.Category,
            CreatedAt = ticket.CreatedAt,
        };

        var message = new ServiceBusMessage(JsonSerializer.SerializeToUtf8Bytes(@event))
        {
            Subject = "TicketCreated",
            MessageId = ticket.Id.ToString(),
            CorrelationId = @event.CorrelationId,
        };

        await sender.SendMessageAsync(message, ct);
        logger.LogInformation("Ticket {TicketId} created and event published", ticket.Id);

        return CreatedAtAction(nameof(GetTicket), new { id = ticket.Id }, ticket);
    }

    // ── Get single ticket ───────────────────────────────────────────────────
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(Ticket), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTicket(Guid id, CancellationToken ct)
    {
        var ticket = await db.Tickets.FindAsync([id], ct);
        return ticket is null ? NotFound() : Ok(ticket);
    }

    // ── List tickets with filtering and pagination ──────────────────────────
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<Ticket>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListTickets(
        [FromQuery] TicketStatus? status,
        [FromQuery] TicketPriority? priority,
        [FromQuery] string? assignedAgentId,
        [FromQuery] string? customerId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var query = db.Tickets.AsQueryable();

        if (status.HasValue)        query = query.Where(t => t.Status == status.Value);
        if (priority.HasValue)      query = query.Where(t => t.Priority == priority.Value);
        if (assignedAgentId != null) query = query.Where(t => t.AssignedAgentId == assignedAgentId);
        if (customerId != null)     query = query.Where(t => t.CustomerId == customerId);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(t => t.Priority)
            .ThenByDescending(t => t.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return Ok(new PagedResult<Ticket> { Items = items, Total = total, Page = page, PageSize = pageSize });
    }

    // ── Assign ticket ───────────────────────────────────────────────────────
    [HttpPost("{id:guid}/assign")]
    public async Task<IActionResult> AssignTicket(Guid id, [FromBody] AssignRequest req, CancellationToken ct)
    {
        var ticket = await db.Tickets.FindAsync([id], ct);
        if (ticket is null) return NotFound();

        ticket.Assign(req.AgentId, req.AgentName);
        await db.SaveChangesAsync(ct);

        var @event = new TicketAssignedEvent
        {
            TicketId = ticket.Id,
            AssignedToAgentId = req.AgentId,
            AssignedToAgentName = req.AgentName,
            CustomerEmail = ticket.CustomerEmail,
            TicketTitle = ticket.Title,
            AssignedAt = DateTime.UtcNow,
        };

        await sender.SendMessageAsync(new ServiceBusMessage(JsonSerializer.SerializeToUtf8Bytes(@event))
        {
            Subject = "TicketAssigned",
        }, ct);

        return Ok(ticket);
    }

    // ── Update status ───────────────────────────────────────────────────────
    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdateStatusRequest req, CancellationToken ct)
    {
        var ticket = await db.Tickets.FindAsync([id], ct);
        if (ticket is null) return NotFound();

        ticket.UpdateStatus(req.Status, req.ChangedBy, req.Comment);
        await db.SaveChangesAsync(ct);

        await sender.SendMessageAsync(new ServiceBusMessage(JsonSerializer.SerializeToUtf8Bytes(
            new TicketStatusChangedEvent
            {
                TicketId = ticket.Id,
                OldStatus = ticket.Status,
                NewStatus = req.Status,
                ChangedBy = req.ChangedBy,
                Comment = req.Comment,
                ChangedAt = DateTime.UtcNow,
            }
        )) { Subject = "TicketStatusChanged" }, ct);

        return Ok(ticket);
    }

    // ── Add comment ─────────────────────────────────────────────────────────
    [HttpPost("{id:guid}/comments")]
    public async Task<IActionResult> AddComment(Guid id, [FromBody] AddCommentRequest req, CancellationToken ct)
    {
        var ticket = await db.Tickets.FindAsync([id], ct);
        if (ticket is null) return NotFound();

        ticket.AddComment(req.AuthorId, req.AuthorName, req.Body, req.IsInternal);
        await db.SaveChangesAsync(ct);
        return Ok(ticket);
    }

    // ── SLA breaching tickets ───────────────────────────────────────────────
    [HttpGet("sla-breaching")]
    public async Task<IActionResult> GetSlaBreachingTickets(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var tickets = await db.Tickets
            .Where(t => t.SlaDeadline < now
                && t.Status != TicketStatus.Resolved
                && t.Status != TicketStatus.Closed)
            .OrderBy(t => t.SlaDeadline)
            .ToListAsync(ct);

        return Ok(tickets);
    }
}

// DTOs
public record CreateTicketRequest(
    string Title, string Description, string CustomerId, string CustomerEmail,
    TicketPriority Priority = TicketPriority.Medium,
    TicketCategory Category = TicketCategory.GeneralInquiry);

public record AssignRequest(string AgentId, string AgentName);
public record UpdateStatusRequest(TicketStatus Status, string ChangedBy, string? Comment);
public record AddCommentRequest(string AuthorId, string AuthorName, string Body, bool IsInternal = false);
public record PagedResult<T> { public List<T> Items { get; init; } = []; public int Total { get; init; } public int Page { get; init; } public int PageSize { get; init; } }

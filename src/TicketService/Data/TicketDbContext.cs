// src/TicketService/Data/TicketDbContext.cs

using Microsoft.EntityFrameworkCore;
using TicketService.Models;

namespace TicketService.Data;

public class TicketDbContext(DbContextOptions<TicketDbContext> options) : DbContext(options)
{
    public DbSet<Ticket> Tickets => Set<Ticket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Ticket>(entity =>
        {
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Title).IsRequired().HasMaxLength(500);
            entity.Property(t => t.Description).IsRequired().HasMaxLength(10000);
            entity.Property(t => t.CustomerEmail).IsRequired().HasMaxLength(255);
            entity.Property(t => t.CustomerId).IsRequired().HasMaxLength(255);
            entity.Property(t => t.Status).HasConversion<string>();
            entity.Property(t => t.Priority).HasConversion<string>();
            entity.Property(t => t.Category).HasConversion<string>();
            entity.Property(t => t.AISuggestedPriority).HasConversion<string>();

            // Store comments and audit log as JSON columns (PostgreSQL)
            entity.OwnsMany(t => t.Comments, b =>
            {
                b.ToJson();
                b.Property(c => c.Id);
                b.Property(c => c.AuthorId);
                b.Property(c => c.AuthorName);
                b.Property(c => c.Body);
                b.Property(c => c.IsInternal);
                b.Property(c => c.CreatedAt);
            });

            entity.OwnsMany(t => t.AuditLog, b =>
            {
                b.ToJson();
                b.Property(a => a.Actor);
                b.Property(a => a.Action);
                b.Property(a => a.Timestamp);
            });

            // Indexes for common query patterns
            entity.HasIndex(t => t.Status);
            entity.HasIndex(t => t.Priority);
            entity.HasIndex(t => t.CustomerId);
            entity.HasIndex(t => t.AssignedAgentId);
            entity.HasIndex(t => t.CreatedAt);
            entity.HasIndex(t => t.SlaDeadline);
        });
    }
}

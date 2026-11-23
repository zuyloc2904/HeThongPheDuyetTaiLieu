using DocumentService.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DocumentService.Infrastructure.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<Document> Documents => Set<Document>();

    public DbSet<ApprovalHistory> ApprovalHistories =>
        Set<ApprovalHistory>();

    public DbSet<Notification> Notifications =>
        Set<Notification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Document>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Title)
                .HasMaxLength(200)
                .IsRequired();

            entity.Property(x => x.CreatedBy)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(x => x.Approver)
                .HasMaxLength(100);

            entity.Property(x => x.Status)
                .HasMaxLength(30)
                .IsRequired();
        });

        modelBuilder.Entity<ApprovalHistory>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Action)
                .HasMaxLength(50)
                .IsRequired();

            entity.Property(x => x.Actor)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(x => x.Comment)
                .HasMaxLength(1000);

            entity.HasOne(x => x.Document)
                .WithMany(x => x.ApprovalHistories)
                .HasForeignKey(x => x.DocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(x => x.DocumentId);
        });

        modelBuilder.Entity<Notification>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Recipient)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(x => x.Message)
                .HasMaxLength(500)
                .IsRequired();

            entity.Property(x => x.EventType)
                .HasMaxLength(100)
                .IsRequired();

            entity.HasOne(x => x.Document)
                .WithMany(x => x.Notifications)
                .HasForeignKey(x => x.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => x.DocumentId);
            entity.HasIndex(x => new { x.Recipient, x.IsRead });
        });
    }
}
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Infrastructure.Persistence;

public sealed class LedgerDbContext : DbContext
{
    public LedgerDbContext(DbContextOptions<LedgerDbContext> options)
        : base(options)
    {
    }

    public DbSet<StoredEvent> Events => Set<StoredEvent>();

    public DbSet<StoredSnapshot> Snapshots => Set<StoredSnapshot>();

    public DbSet<IdempotencyRecord> IdempotencyKeys => Set<IdempotencyRecord>();

    public DbSet<AccountProjection> Accounts => Set<AccountProjection>();

    public DbSet<JournalEntryProjection> JournalEntries => Set<JournalEntryProjection>();

    public DbSet<JournalLegProjection> JournalLegs => Set<JournalLegProjection>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StoredEvent>(entity =>
        {
            entity.ToTable("events");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.StreamId).HasMaxLength(80).IsRequired();
            entity.Property(e => e.EventType).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Payload).IsRequired();
            entity.HasIndex(e => new { e.StreamId, e.Version }).IsUnique();
            entity.HasIndex(e => e.OccurredAt);
        });

        modelBuilder.Entity<StoredSnapshot>(entity =>
        {
            entity.ToTable("snapshots");
            entity.HasKey(e => e.StreamId);
            entity.Property(e => e.StreamId).HasMaxLength(80);
            entity.Property(e => e.Payload).IsRequired();
        });

        modelBuilder.Entity<IdempotencyRecord>(entity =>
        {
            entity.ToTable("idempotency_keys");
            entity.HasKey(e => e.Key);
            entity.Property(e => e.Key).HasMaxLength(128);
            entity.Property(e => e.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(e => e.ResponseBody).IsRequired();
        });

        modelBuilder.Entity<AccountProjection>(entity =>
        {
            entity.ToTable("account_projections");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).HasMaxLength(128).IsRequired();
            entity.Property(e => e.Currency).HasMaxLength(3).IsRequired();
            entity.Property(e => e.Type).HasMaxLength(16).IsRequired();
            entity.Property(e => e.Status).HasMaxLength(16).IsRequired();
            entity.HasIndex(e => e.Currency);
        });

        modelBuilder.Entity<JournalEntryProjection>(entity =>
        {
            entity.ToTable("journal_entries");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Description).HasMaxLength(256).IsRequired();
            entity.Property(e => e.Currency).HasMaxLength(3).IsRequired();
            entity.HasMany(e => e.Legs)
                .WithOne()
                .HasForeignKey(l => l.JournalEntryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<JournalLegProjection>(entity =>
        {
            entity.ToTable("journal_legs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Side).HasMaxLength(8).IsRequired();
            entity.Property(e => e.Currency).HasMaxLength(3).IsRequired();
            entity.HasIndex(e => e.AccountId);
        });
    }
}

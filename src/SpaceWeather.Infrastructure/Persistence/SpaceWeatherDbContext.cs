using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using SpaceWeather.Application.Alerts;
using SpaceWeather.Application.Contracts;
using SpaceWeather.Domain.Alerts;
using SpaceWeather.Domain.Common;
using SpaceWeather.Domain.Events;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;
using SpaceWeather.Infrastructure.Messaging;

namespace SpaceWeather.Infrastructure.Persistence;

public sealed class SpaceWeatherDbContext(DbContextOptions<SpaceWeatherDbContext> options, OutboxSignal? outboxSignal = null) : DbContext(options)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public DbSet<SolarEvent> SolarEvents => Set<SolarEvent>();
    public DbSet<NearEarthObject> NearEarthObjects => Set<NearEarthObject>();
    public DbSet<SpaceWeatherAlert> Alerts => Set<SpaceWeatherAlert>();
    public DbSet<SpaceWeatherCondition> Conditions => Set<SpaceWeatherCondition>();
    public DbSet<RawSnapshot> RawSnapshots => Set<RawSnapshot>();
    public DbSet<IngestionCheckpoint> Checkpoints => Set<IngestionCheckpoint>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    /// <summary>Queue an integration event in the outbox (committed with the next SaveChanges).</summary>
    public void Enqueue(IntegrationEvent integrationEvent) =>
        OutboxMessages.Add(new OutboxMessage
        {
            Id = integrationEvent.Id,
            Type = integrationEvent.GetType().Name,
            Payload = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), Json),
            OccurredAtUtc = integrationEvent.OccurredAtUtc,
        });

    /// <summary>Current ingestion checkpoints (tracked + persisted) as DTOs, for real-time deltas.</summary>
    public IReadOnlyList<CheckpointDto> CheckpointSnapshot()
    {
        Checkpoints.Load();
        return [.. Checkpoints.Local.OrderBy(c => c.Source).Select(c => new CheckpointDto(c.Source, c.LastWindowStartUtc, c.LastWindowEndUtc,
            c.LastSuccessAtUtc, c.LastAttemptAtUtc, c.ConsecutiveFailures, c.ItemsLastRun, c.LastError))];
    }

    /// <summary>
    /// Unit of work: dispatches domain events (which may create alerts, which raise more events) and writes
    /// the resulting integration events to the outbox, then commits everything in one transaction.
    /// </summary>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        DispatchDomainEvents();
        var hasOutboxWork = ChangeTracker.Entries<OutboxMessage>().Any(e => e.State == EntityState.Added);
        var written = await base.SaveChangesAsync(cancellationToken);
        // Inside an explicit transaction the rows are not visible yet; the dispatcher's poll picks them up after commit.
        if (hasOutboxWork && Database.CurrentTransaction is null) outboxSignal?.Notify();
        return written;
    }

    public override int SaveChanges() => throw new NotSupportedException("Use SaveChangesAsync.");

    private void DispatchDomainEvents()
    {
        for (var guard = 0; guard < 10; guard++)
        {
            var aggregates = ChangeTracker.Entries<IHasDomainEvents>()
                .Select(e => e.Entity)
                .Where(e => e.DomainEvents.Count > 0)
                .ToList();
            if (aggregates.Count == 0) return;

            var events = aggregates.SelectMany(a => a.DomainEvents).ToList();
            aggregates.ForEach(a => a.ClearDomainEvents());

            foreach (var domainEvent in events)
            {
                if (AlertPolicy.ToAlert(domainEvent) is { } alert) Alerts.Add(alert);

                switch (domainEvent)
                {
                    case SpaceWeatherAlertRaised raised when Alerts.Local.FirstOrDefault(a => a.Id == raised.AlertId) is { } a:
                        Enqueue(new AlertRaisedIntegrationEvent(a.ToDto()));
                        break;
                    case SpaceWeatherAlertAcknowledged ack when Alerts.Local.FirstOrDefault(a => a.Id == ack.AlertId) is { } a:
                        Enqueue(new AlertAcknowledgedIntegrationEvent(a.Id, ack.AcknowledgedBy, a.AcknowledgedAtUtc!.Value));
                        break;
                }
            }
        }
        throw new InvalidOperationException("Domain event dispatch did not converge.");
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        var risk = b.Entity<SolarEvent>();
        risk.ToTable("SolarEvents");
        risk.HasKey(e => e.Id);
        risk.HasDiscriminator(e => e.Kind)
            .HasValue<SolarFlare>(SolarEventKind.FLR)
            .HasValue<CoronalMassEjection>(SolarEventKind.CME)
            .HasValue<GeomagneticStorm>(SolarEventKind.GST);
        risk.Property(e => e.Kind).HasConversion<string>().HasMaxLength(8);
        risk.HasIndex(e => new { e.Kind, e.ExternalId }).IsUnique();
        risk.HasIndex(e => e.StartTimeUtc);
        risk.HasIndex(e => e.Risk);
        risk.Property(e => e.ExternalId).HasMaxLength(128);
        risk.Property(e => e.PayloadHash).HasMaxLength(64);
        risk.Property(e => e.Risk).HasConversion(RiskConverter);
        risk.Property(e => e.RiskFactors).HasConversion(JsonListConverter<string>(), ListComparer<string>());
        risk.Property(e => e.LinkedEventIds).HasConversion(JsonListConverter<string>(), ListComparer<string>());
        risk.Ignore(e => e.DomainEvents);

        b.Entity<SolarFlare>().Property(e => e.FlareClass)
            .HasConversion(v => v.ToString(), v => FlareClass.Parse(v)).HasColumnName("FlareClass").HasMaxLength(8);
        b.Entity<CoronalMassEjection>().Property(e => e.PredictedKp)
            .HasConversion(v => v.HasValue ? v.Value.Value : (double?)null, v => v.HasValue ? new KpIndex(v.Value) : null);
        b.Entity<GeomagneticStorm>(g =>
        {
            g.Property(e => e.MaxKp).HasConversion(v => v.Value, v => new KpIndex(v));
            g.Property(e => e.KpReadings).HasConversion(JsonListConverter<KpReading>(), ListComparer<KpReading>());
        });

        b.Entity<NearEarthObject>(n =>
        {
            n.ToTable("NearEarthObjects");
            n.HasKey(e => e.Id);
            n.HasIndex(e => e.ExternalId).IsUnique();
            n.HasIndex(e => e.Risk);
            n.Property(e => e.ExternalId).HasMaxLength(32);
            n.Property(e => e.Risk).HasConversion(RiskConverter);
            n.Property(e => e.RiskFactors).HasConversion(JsonListConverter<string>(), ListComparer<string>());
            n.OwnsOne(e => e.Approach, a =>
            {
                a.Property(p => p.ApproachTimeUtc).HasColumnName("ApproachTimeUtc");
                a.Property(p => p.MissDistanceKm).HasColumnName("MissDistanceKm");
                a.Property(p => p.RelativeVelocityKmS).HasColumnName("RelativeVelocityKmS");
                a.Property(p => p.IsPotentiallyHazardous).HasColumnName("ApproachIsHazardous");
                a.HasIndex(p => p.ApproachTimeUtc);
            });
            n.Navigation(e => e.Approach).IsRequired();
            n.Ignore(e => e.DomainEvents);
            n.Ignore(e => e.EstimatedDiameterMeanMeters);
        });

        b.Entity<SpaceWeatherAlert>(a =>
        {
            a.ToTable("Alerts");
            a.HasKey(e => e.Id);
            a.Property(e => e.Level).HasConversion(RiskConverter);
            a.Property(e => e.Category).HasConversion<string>().HasMaxLength(32);
            a.Property(e => e.Factors).HasConversion(JsonListConverter<string>(), ListComparer<string>());
            a.HasIndex(e => e.RaisedAtUtc);
            a.HasIndex(e => e.Level);
            a.Ignore(e => e.DomainEvents);
            a.Ignore(e => e.IsAcknowledged);
        });

        b.Entity<SpaceWeatherCondition>(c =>
        {
            c.ToTable("Conditions");
            c.HasKey(e => e.Id);
            c.Property(e => e.Level).HasConversion(RiskConverter);
            c.Property(e => e.Factors).HasConversion(JsonListConverter<string>(), ListComparer<string>());
            c.Ignore(e => e.DomainEvents);
        });

        b.Entity<RawSnapshot>(r =>
        {
            r.ToTable("RawSnapshots");
            r.HasKey(e => e.Id);
            r.HasIndex(e => new { e.Source, e.ExternalId, e.PayloadHash }).IsUnique();
        });

        b.Entity<IngestionCheckpoint>(c =>
        {
            c.ToTable("IngestionCheckpoints");
            c.HasKey(e => e.Source);
        });

        b.Entity<OutboxMessage>(o =>
        {
            o.ToTable("OutboxMessages");
            o.HasKey(e => e.Id);
            o.HasIndex(e => new { e.ProcessedAtUtc, e.OccurredAtUtc });
        });
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Persist every DateTime as UTC and read it back as UTC.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
    }

    private static readonly Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<RiskLevel, int> RiskConverter =
        new(v => v.Severity, v => RiskLevel.FromSeverity(v));

    private static Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<List<T>, string> JsonListConverter<T>() =>
        new(v => JsonSerializer.Serialize(v, Json), v => JsonSerializer.Deserialize<List<T>>(v, Json) ?? new List<T>());

    private static ValueComparer<List<T>> ListComparer<T>() =>
        new((a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, i) => HashCode.Combine(h, i)), v => v.ToList());
}

internal sealed class UtcDateTimeConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
    v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
    v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

internal sealed class NullableUtcDateTimeConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime?, DateTime?>(
    v => v.HasValue ? (v.Value.Kind == DateTimeKind.Utc ? v : v.Value.ToUniversalTime()) : v,
    v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

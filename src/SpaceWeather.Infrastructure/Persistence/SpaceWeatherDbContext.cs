using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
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
    private const int MaxDispatchPasses = 10;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public DbSet<SolarEvent> SolarEvents => Set<SolarEvent>();
    public DbSet<NearEarthObject> NearEarthObjects => Set<NearEarthObject>();
    public DbSet<SpaceWeatherAlert> Alerts => Set<SpaceWeatherAlert>();
    public DbSet<SpaceWeatherCondition> Conditions => Set<SpaceWeatherCondition>();
    public DbSet<RawSnapshot> RawSnapshots => Set<RawSnapshot>();
    public DbSet<IngestionCheckpoint> Checkpoints => Set<IngestionCheckpoint>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public void AddToOutbox(IntegrationEvent integrationEvent) =>
        OutboxMessages.Add(new OutboxMessage
        {
            Id = integrationEvent.Id,
            Type = integrationEvent.GetType().Name,
            Payload = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), Json),
            OccurredAtUtc = integrationEvent.OccurredAtUtc,
        });

    public async Task<IReadOnlyList<CheckpointDto>> GetCheckpointSnapshotAsync(CancellationToken ct)
    {
        await Checkpoints.LoadAsync(ct);
        return [.. Checkpoints.Local
            .OrderBy(checkpoint => checkpoint.Source)
            .Select(checkpoint => new CheckpointDto(
                checkpoint.Source, checkpoint.LastWindowStartUtc, checkpoint.LastWindowEndUtc,
                checkpoint.LastSuccessAtUtc, checkpoint.LastAttemptAtUtc,
                checkpoint.ConsecutiveFailures, checkpoint.ItemsLastRun, checkpoint.LastError))];
    }

    /// <summary>
    /// Antes de gravar, converte os eventos de domínio em alertas e mensagens de outbox, na mesma transação.
    /// </summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        DispatchDomainEvents();
        var hasOutboxWork = ChangeTracker.Entries<OutboxMessage>().Any(entry => entry.State == EntityState.Added);
        var written = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (hasOutboxWork && Database.CurrentTransaction is null) outboxSignal?.Notify();
        return written;
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess) => throw new NotSupportedException("Use SaveChangesAsync.");

    private void DispatchDomainEvents()
    {
        for (var pass = 0; pass < MaxDispatchPasses; pass++)
        {
            var aggregates = ChangeTracker.Entries<IHasDomainEvents>()
                .Select(entry => entry.Entity)
                .Where(aggregate => aggregate.DomainEvents.Count > 0)
                .ToList();
            if (aggregates.Count == 0) return;

            var domainEvents = aggregates.SelectMany(aggregate => aggregate.DomainEvents).ToList();
            aggregates.ForEach(aggregate => aggregate.ClearDomainEvents());

            foreach (var domainEvent in domainEvents)
            {
                if (AlertPolicy.ToAlert(domainEvent) is { } newAlert) Alerts.Add(newAlert);

                switch (domainEvent)
                {
                    case SpaceWeatherAlertRaised raised when FindTrackedAlert(raised.AlertId) is { } alert:
                        AddToOutbox(new AlertRaisedIntegrationEvent(alert.ToDto()));
                        break;
                    case SpaceWeatherAlertAcknowledged acknowledged when FindTrackedAlert(acknowledged.AlertId) is { } alert:
                        AddToOutbox(new AlertAcknowledgedIntegrationEvent(alert.Id, acknowledged.AcknowledgedBy, alert.AcknowledgedAtUtc!.Value));
                        break;
                }
            }
        }
        throw new InvalidOperationException("Domain event dispatch did not converge.");
    }

    private SpaceWeatherAlert? FindTrackedAlert(Guid alertId) => Alerts.Local.FirstOrDefault(alert => alert.Id == alertId);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var solarEvent = modelBuilder.Entity<SolarEvent>();
        solarEvent.ToTable("SolarEvents");
        solarEvent.HasKey(entity => entity.Id);
        solarEvent.HasDiscriminator(entity => entity.Kind)
            .HasValue<SolarFlare>(SolarEventKind.FLR)
            .HasValue<CoronalMassEjection>(SolarEventKind.CME)
            .HasValue<GeomagneticStorm>(SolarEventKind.GST);
        solarEvent.Property(entity => entity.Kind).HasConversion<string>().HasMaxLength(8);
        solarEvent.HasIndex(entity => new { entity.Kind, entity.ExternalId }).IsUnique();
        solarEvent.HasIndex(entity => entity.StartTimeUtc);
        solarEvent.HasIndex(entity => entity.Risk);
        solarEvent.Property(entity => entity.ExternalId).HasMaxLength(128);
        solarEvent.Property(entity => entity.PayloadHash).HasMaxLength(64);
        solarEvent.Property(entity => entity.Risk).HasConversion(RiskConverter);
        solarEvent.Property(entity => entity.RiskFactors).HasConversion(JsonListConverter<string>(), ListComparer<string>());
        solarEvent.Property(entity => entity.LinkedEventIds).HasConversion(JsonListConverter<string>(), ListComparer<string>());
        solarEvent.Ignore(entity => entity.DomainEvents);

        modelBuilder.Entity<SolarFlare>().Property(entity => entity.FlareClass)
            .HasConversion(flareClass => flareClass.ToString(), text => FlareClass.Parse(text)).HasColumnName("FlareClass").HasMaxLength(8);
        modelBuilder.Entity<CoronalMassEjection>().Property(entity => entity.PredictedKp)
            .HasConversion(kp => kp.HasValue ? kp.Value.Value : (double?)null, value => value.HasValue ? new KpIndex(value.Value) : null);
        modelBuilder.Entity<GeomagneticStorm>(storm =>
        {
            storm.Property(entity => entity.MaxKp).HasConversion(kp => kp.Value, value => new KpIndex(value));
            storm.Property(entity => entity.KpReadings).HasConversion(JsonListConverter<KpReading>(), ListComparer<KpReading>());
        });

        modelBuilder.Entity<NearEarthObject>(neo =>
        {
            neo.ToTable("NearEarthObjects");
            neo.HasKey(entity => entity.Id);
            neo.HasIndex(entity => entity.ExternalId).IsUnique();
            neo.HasIndex(entity => entity.Risk);
            neo.Property(entity => entity.ExternalId).HasMaxLength(32);
            neo.Property(entity => entity.Risk).HasConversion(RiskConverter);
            neo.Property(entity => entity.RiskFactors).HasConversion(JsonListConverter<string>(), ListComparer<string>());
            neo.OwnsOne(entity => entity.Approach, approachBuilder =>
            {
                approachBuilder.Property(entity => entity.ApproachTimeUtc).HasColumnName("ApproachTimeUtc");
                approachBuilder.Property(entity => entity.MissDistanceKm).HasColumnName("MissDistanceKm");
                approachBuilder.Property(entity => entity.RelativeVelocityKmS).HasColumnName("RelativeVelocityKmS");
                approachBuilder.Property(entity => entity.IsPotentiallyHazardous).HasColumnName("ApproachIsHazardous");
                approachBuilder.HasIndex(entity => entity.ApproachTimeUtc);
            });
            neo.Navigation(entity => entity.Approach).IsRequired();
            neo.Ignore(entity => entity.DomainEvents);
            neo.Ignore(entity => entity.EstimatedDiameterMeanMeters);
        });

        modelBuilder.Entity<SpaceWeatherAlert>(alert =>
        {
            alert.ToTable("Alerts");
            alert.HasKey(entity => entity.Id);
            alert.Property(entity => entity.Level).HasConversion(RiskConverter);
            alert.Property(entity => entity.Category).HasConversion<string>().HasMaxLength(32);
            alert.Property(entity => entity.Factors).HasConversion(JsonListConverter<string>(), ListComparer<string>());
            alert.HasIndex(entity => entity.RaisedAtUtc);
            alert.HasIndex(entity => entity.Level);
            alert.Ignore(entity => entity.DomainEvents);
            alert.Ignore(entity => entity.IsAcknowledged);
        });

        modelBuilder.Entity<SpaceWeatherCondition>(condition =>
        {
            condition.ToTable("Conditions");
            condition.HasKey(entity => entity.Id);
            condition.Property(entity => entity.Level).HasConversion(RiskConverter);
            condition.Property(entity => entity.Factors).HasConversion(JsonListConverter<string>(), ListComparer<string>());
            condition.Ignore(entity => entity.DomainEvents);
        });

        modelBuilder.Entity<RawSnapshot>(snapshot =>
        {
            snapshot.ToTable("RawSnapshots");
            snapshot.HasKey(entity => entity.Id);
            snapshot.HasIndex(entity => new { entity.Source, entity.ExternalId, entity.PayloadHash }).IsUnique();
        });

        modelBuilder.Entity<IngestionCheckpoint>(checkpoint =>
        {
            checkpoint.ToTable("IngestionCheckpoints");
            checkpoint.HasKey(entity => entity.Source);
        });

        modelBuilder.Entity<OutboxMessage>(outbox =>
        {
            outbox.ToTable("OutboxMessages");
            outbox.HasKey(entity => entity.Id);
            outbox.HasIndex(entity => new { entity.ProcessedAtUtc, entity.OccurredAtUtc });
        });
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
    }

    private static readonly ValueConverter<RiskLevel, int> RiskConverter =
        new(level => level.Severity, severity => RiskLevel.FromSeverity(severity));

    private static ValueConverter<List<T>, string> JsonListConverter<T>() =>
        new(list => JsonSerializer.Serialize(list, Json), json => JsonSerializer.Deserialize<List<T>>(json, Json) ?? new List<T>());

    private static ValueComparer<List<T>> ListComparer<T>() =>
        new(
            (left, right) => left!.SequenceEqual(right!),
            list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
            list => list.ToList());
}

internal sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    value => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime(),
    value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

internal sealed class NullableUtcDateTimeConverter() : ValueConverter<DateTime?, DateTime?>(
    value => value.HasValue ? (value.Value.Kind == DateTimeKind.Utc ? value : value.Value.ToUniversalTime()) : value,
    value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : value);

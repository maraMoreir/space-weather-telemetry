using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SpaceWeather.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261209173118_InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Alerts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Level = table.Column<int>(type: "integer", nullable: false),
                Title = table.Column<string>(type: "text", nullable: false),
                Message = table.Column<string>(type: "text", nullable: false),
                SourceExternalId = table.Column<string>(type: "text", nullable: true),
                TriggeredBy = table.Column<string>(type: "text", nullable: false),
                Factors = table.Column<string>(type: "text", nullable: false),
                EventTimeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                RaisedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                AcknowledgedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                AcknowledgedBy = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Alerts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Conditions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Level = table.Column<int>(type: "integer", nullable: false),
                Factors = table.Column<string>(type: "text", nullable: false),
                EvaluatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Conditions", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "IngestionCheckpoints",
            columns: table => new
            {
                Source = table.Column<string>(type: "text", nullable: false),
                LastWindowStartUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastWindowEndUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastSuccessAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastAttemptAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ConsecutiveFailures = table.Column<int>(type: "integer", nullable: false),
                ItemsLastRun = table.Column<int>(type: "integer", nullable: false),
                LastError = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_IngestionCheckpoints", x => x.Source);
            });

        migrationBuilder.CreateTable(
            name: "NearEarthObjects",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ExternalId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                NasaJplUrl = table.Column<string>(type: "text", nullable: true),
                AbsoluteMagnitudeH = table.Column<double>(type: "double precision", nullable: true),
                EstimatedDiameterMinMeters = table.Column<double>(type: "double precision", nullable: true),
                EstimatedDiameterMaxMeters = table.Column<double>(type: "double precision", nullable: true),
                IsPotentiallyHazardous = table.Column<bool>(type: "boolean", nullable: false),
                IsSentryObject = table.Column<bool>(type: "boolean", nullable: false),
                OrbitClass = table.Column<string>(type: "text", nullable: true),
                ApproachTimeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                MissDistanceKm = table.Column<double>(type: "double precision", nullable: false),
                RelativeVelocityKmS = table.Column<double>(type: "double precision", nullable: false),
                ApproachIsHazardous = table.Column<bool>(type: "boolean", nullable: false),
                PayloadHash = table.Column<string>(type: "text", nullable: false),
                Revision = table.Column<int>(type: "integer", nullable: false),
                Risk = table.Column<int>(type: "integer", nullable: false),
                RiskFactors = table.Column<string>(type: "text", nullable: false),
                FirstSeenAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                LastUpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NearEarthObjects", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "OutboxMessages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Type = table.Column<string>(type: "text", nullable: false),
                Payload = table.Column<string>(type: "text", nullable: false),
                OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ProcessedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                Attempts = table.Column<int>(type: "integer", nullable: false),
                LastError = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OutboxMessages", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "RawSnapshots",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Source = table.Column<string>(type: "text", nullable: false),
                ExternalId = table.Column<string>(type: "text", nullable: false),
                PayloadHash = table.Column<string>(type: "text", nullable: false),
                PayloadJson = table.Column<string>(type: "text", nullable: false),
                FetchedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RawSnapshots", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "SolarEvents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                ExternalId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                StartTimeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                SourceLocation = table.Column<string>(type: "text", nullable: true),
                ActiveRegion = table.Column<int>(type: "integer", nullable: true),
                Link = table.Column<string>(type: "text", nullable: true),
                LinkedEventIds = table.Column<string>(type: "text", nullable: false),
                PayloadHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Revision = table.Column<int>(type: "integer", nullable: false),
                Risk = table.Column<int>(type: "integer", nullable: false),
                RiskFactors = table.Column<string>(type: "text", nullable: false),
                FirstSeenAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                LastUpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                SpeedKmS = table.Column<double>(type: "double precision", nullable: true),
                HalfAngleDeg = table.Column<double>(type: "double precision", nullable: true),
                Latitude = table.Column<double>(type: "double precision", nullable: true),
                Longitude = table.Column<double>(type: "double precision", nullable: true),
                AnalysisType = table.Column<string>(type: "text", nullable: true),
                IsEarthDirected = table.Column<bool>(type: "boolean", nullable: true),
                EstimatedShockArrivalUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                PredictedKp = table.Column<double>(type: "double precision", nullable: true),
                Note = table.Column<string>(type: "text", nullable: true),
                KpReadings = table.Column<string>(type: "text", nullable: true),
                MaxKp = table.Column<double>(type: "double precision", nullable: true),
                FlareClass = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                PeakTimeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                EndTimeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SolarEvents", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Alerts_Level",
            table: "Alerts",
            column: "Level");

        migrationBuilder.CreateIndex(
            name: "IX_Alerts_RaisedAtUtc",
            table: "Alerts",
            column: "RaisedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_NearEarthObjects_ApproachTimeUtc",
            table: "NearEarthObjects",
            column: "ApproachTimeUtc");

        migrationBuilder.CreateIndex(
            name: "IX_NearEarthObjects_ExternalId",
            table: "NearEarthObjects",
            column: "ExternalId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_NearEarthObjects_Risk",
            table: "NearEarthObjects",
            column: "Risk");

        migrationBuilder.CreateIndex(
            name: "IX_OutboxMessages_ProcessedAtUtc_OccurredAtUtc",
            table: "OutboxMessages",
            columns: new[] { "ProcessedAtUtc", "OccurredAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_RawSnapshots_Source_ExternalId_PayloadHash",
            table: "RawSnapshots",
            columns: new[] { "Source", "ExternalId", "PayloadHash" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SolarEvents_Kind_ExternalId",
            table: "SolarEvents",
            columns: new[] { "Kind", "ExternalId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SolarEvents_Risk",
            table: "SolarEvents",
            column: "Risk");

        migrationBuilder.CreateIndex(
            name: "IX_SolarEvents_StartTimeUtc",
            table: "SolarEvents",
            column: "StartTimeUtc");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Alerts");

        migrationBuilder.DropTable(
            name: "Conditions");

        migrationBuilder.DropTable(
            name: "IngestionCheckpoints");

        migrationBuilder.DropTable(
            name: "NearEarthObjects");

        migrationBuilder.DropTable(
            name: "OutboxMessages");

        migrationBuilder.DropTable(
            name: "RawSnapshots");

        migrationBuilder.DropTable(
            name: "SolarEvents");
    }
}

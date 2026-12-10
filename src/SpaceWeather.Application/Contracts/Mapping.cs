using SpaceWeather.Domain.Alerts;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Domain.SolarEvents;

namespace SpaceWeather.Application.Contracts;

public static class Mapping
{
    extension(SolarEvent solarEvent)
    {
        public SolarEventDto ToDto()
        {
            var flare = solarEvent as SolarFlare;
            var cme = solarEvent as CoronalMassEjection;
            var storm = solarEvent as GeomagneticStorm;
            return new SolarEventDto(
                solarEvent.Id, solarEvent.Kind.ToString(), solarEvent.ExternalId, solarEvent.StartTimeUtc,
                solarEvent.Risk.Name, solarEvent.RiskFactors, Summarize(solarEvent),
                flare?.FlareClass.ToString(), flare?.PeakTimeUtc,
                cme?.SpeedKmS, cme?.IsEarthDirected, cme?.EstimatedShockArrivalUtc, cme?.PredictedKp?.Value,
                storm?.MaxKp.Value,
                solarEvent.SourceLocation, solarEvent.ActiveRegion, solarEvent.Link, solarEvent.Revision, solarEvent.LastUpdatedAtUtc);
        }
    }

    extension(NearEarthObject neo)
    {
        public NeoDto ToDto() => new(
            neo.Id, neo.ExternalId, neo.Name, neo.Risk.Name, neo.RiskFactors, neo.IsPotentiallyHazardous, neo.IsSentryObject,
            neo.EstimatedDiameterMinMeters, neo.EstimatedDiameterMaxMeters,
            neo.Approach.ApproachTimeUtc, neo.Approach.MissDistanceKm, neo.Approach.MissDistanceLunar, neo.Approach.RelativeVelocityKmS,
            neo.OrbitClass, neo.NasaJplUrl, neo.Revision, neo.LastUpdatedAtUtc);
    }

    extension(SpaceWeatherAlert alert)
    {
        public AlertDto ToDto() => new(
            alert.Id, alert.Category.ToString(), alert.Level.Name, alert.Title, alert.Message, alert.SourceExternalId, alert.TriggeredBy,
            alert.Factors, alert.EventTimeUtc, alert.RaisedAtUtc, alert.AcknowledgedAtUtc, alert.AcknowledgedBy);
    }

    extension(SpaceWeatherCondition condition)
    {
        public ConditionDto ToDto() => new(condition.Level.Name, condition.Factors, condition.EvaluatedAtUtc);
    }

    private static string Summarize(SolarEvent solarEvent) => solarEvent switch
    {
        SolarFlare flare =>
            $"{flare.FlareClass} flare"
            + (flare.ActiveRegion is { } activeRegion ? $" from AR{activeRegion}" : "")
            + (flare.SourceLocation is { } sourceLocation ? $" @ {sourceLocation}" : ""),
        CoronalMassEjection cme =>
            $"CME {(cme.SpeedKmS is { } speed ? $"{speed:0} km/s" : "speed n/a")}"
            + (cme.IsEarthDirected ? " · Earth-directed" : ""),
        GeomagneticStorm storm => $"Geomagnetic storm Kp {storm.MaxKp} (G{storm.MaxKp.GScale})",
    };
}

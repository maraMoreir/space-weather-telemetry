using SpaceWeather.Domain.Alerts;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Domain.SolarEvents;

namespace SpaceWeather.Application.Contracts;

public static class Mapping
{
    extension(SolarEvent e)
    {
        public SolarEventDto ToDto()
        {
            var flare = e as SolarFlare;
            var cme = e as CoronalMassEjection;
            var gst = e as GeomagneticStorm;
            var summary = e switch
            {
                SolarFlare f => $"{f.FlareClass} flare" + (f.ActiveRegion is { } ar ? $" from AR{ar}" : "") + (f.SourceLocation is { } s ? $" @ {s}" : ""),
                CoronalMassEjection c => $"CME {(c.SpeedKmS is { } sp ? $"{sp:0} km/s" : "speed n/a")}{(c.IsEarthDirected ? " · Earth-directed" : "")}",
                GeomagneticStorm g => $"Geomagnetic storm Kp {g.MaxKp} (G{g.MaxKp.GScale})",
                _ => e.Kind.ToString(),
            };
            return new SolarEventDto(
                e.Id, e.Kind.ToString(), e.ExternalId, e.StartTimeUtc, e.Risk.Name, e.RiskFactors, summary,
                flare?.FlareClass.ToString(), flare?.PeakTimeUtc,
                cme?.SpeedKmS, cme?.IsEarthDirected, cme?.EstimatedShockArrivalUtc, cme?.PredictedKp?.Value,
                gst?.MaxKp.Value,
                e.SourceLocation, e.ActiveRegion, e.Link, e.Revision, e.LastUpdatedAtUtc);
        }
    }

    extension(NearEarthObject n)
    {
        public NeoDto ToDto() => new(
            n.Id, n.ExternalId, n.Name, n.Risk.Name, n.RiskFactors, n.IsPotentiallyHazardous, n.IsSentryObject,
            n.EstimatedDiameterMinMeters, n.EstimatedDiameterMaxMeters,
            n.Approach.ApproachTimeUtc, n.Approach.MissDistanceKm, n.Approach.MissDistanceLunar, n.Approach.RelativeVelocityKmS,
            n.OrbitClass, n.NasaJplUrl, n.Revision, n.LastUpdatedAtUtc);
    }

    extension(SpaceWeatherAlert a)
    {
        public AlertDto ToDto() => new(
            a.Id, a.Category.ToString(), a.Level.Name, a.Title, a.Message, a.SourceExternalId, a.TriggeredBy,
            a.Factors, a.EventTimeUtc, a.RaisedAtUtc, a.AcknowledgedAtUtc, a.AcknowledgedBy);
    }

    extension(SpaceWeatherCondition c)
    {
        public ConditionDto ToDto() => new(c.Level.Name, c.Factors, c.EvaluatedAtUtc);
    }
}

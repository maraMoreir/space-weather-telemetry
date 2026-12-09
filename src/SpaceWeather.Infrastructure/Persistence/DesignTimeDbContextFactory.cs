using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SpaceWeather.Infrastructure.Persistence;

/// <summary>Used only by `dotnet ef` to create migrations (no real connection is opened).</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<SpaceWeatherDbContext>
{
    public SpaceWeatherDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SpaceWeatherDbContext>()
            .UseNpgsql("Host=localhost;Database=spaceweather;Username=postgres;Password=postgres")
            .Options);
}

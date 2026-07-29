using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace TapMood.Api.Data;

public sealed class TapMoodDbContextFactory : IDesignTimeDbContextFactory<TapMoodDbContext>
{
    public TapMoodDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("ConnectionStrings__TapMoodDb")
            ?? "Host=localhost;Port=5432;Database=tap_mood;Username=tap_mood_user;Password=tap_mood_password";
        var options = new DbContextOptionsBuilder<TapMoodDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new TapMoodDbContext(options);
    }
}

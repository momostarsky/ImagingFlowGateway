using Microsoft.EntityFrameworkCore;

namespace ImagingFlow.Gateway.Persistence;

public static class GatewayDbContextOptionsExtensions
{
    public static DbContextOptionsBuilder UseGatewayPostgres(
        this DbContextOptionsBuilder optionsBuilder,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Connection string must not be empty.", nameof(connectionString));
        }

        return optionsBuilder.UseNpgsql(connectionString);
    }

    public static DbContextOptionsBuilder<TContext> UseGatewayPostgres<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        string connectionString)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Connection string must not be empty.", nameof(connectionString));
        }

        return optionsBuilder.UseNpgsql(connectionString);
    }
}

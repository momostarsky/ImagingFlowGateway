using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ImagingFlow.Gateway.Persistence;

public sealed class GatewayDbContextFactory : IDesignTimeDbContextFactory<GatewayDbContext>
{
    public const string ConnectionStringEnvironmentVariable = "GATEWAY_DB_CONNECTION";
    public const string DefaultDesignTimeConnectionString =
        "Host=localhost;Port=5432;Database=imagingflow_gateway;Username=imagingflow;Password=imagingflow";

    public GatewayDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = DefaultDesignTimeConnectionString;
        }

        var optionsBuilder = new DbContextOptionsBuilder<GatewayDbContext>();
        optionsBuilder.UseNpgsql(connectionString);

        return new GatewayDbContext(optionsBuilder.Options);
    }
}

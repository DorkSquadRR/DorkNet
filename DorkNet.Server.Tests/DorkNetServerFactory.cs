using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace DorkNet.Server.Tests;

public sealed class DorkNetServerFactory : WebApplicationFactory<Program>
{
    private const string JwtSecret = "endpoint-contract-secret-000000000000000000000000000000000000000000";
    private readonly string _dataRoot;

    public DorkNetServerFactory()
    {
        _dataRoot = Path.Combine(Path.GetTempPath(), "dorknet-server-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataRoot);
    }

    public string ApexDomain => "dork.test";

    private string TestDatabase(string server) =>
        $"{server};Database=t{Path.GetFileName(_dataRoot)};Maximum Pool Size=20";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Domain:Apex", ApexDomain);
        // DORKNET_TEST_POSTGRES: run against a real Postgres, one new database per server.
        var postgres = Environment.GetEnvironmentVariable("DORKNET_TEST_POSTGRES");
        if (!string.IsNullOrEmpty(postgres))
        {
            using (var admin = new Npgsql.NpgsqlConnection($"{postgres};Database=postgres;Pooling=false"))
            {
                admin.Open();
                // WithWebHostBuilder comes through here again for the same data.
                using var find = new Npgsql.NpgsqlCommand($"SELECT 1 FROM pg_database WHERE datname = 't{Path.GetFileName(_dataRoot)}'", admin);
                using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE t{Path.GetFileName(_dataRoot)} TEMPLATE template0", admin);
                if (find.ExecuteScalar() is null) create.ExecuteNonQuery();
            }
            builder.UseSetting("Database:Provider", "postgres");
            builder.UseSetting("ConnectionStrings:Default", TestDatabase(postgres));
        }
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "*",
                ["Database:Provider"] = string.IsNullOrEmpty(postgres) ? "sqlite" : "postgres",
                // A local settings file must not lead the tests to a real database.
                ["ConnectionStrings:Default"] = string.IsNullOrEmpty(postgres) ? "" : TestDatabase(postgres),
                ["Database:SqlitePath"] = Path.Combine(_dataRoot, "dorknet-test.db"),
                ["Domain:Apex"] = ApexDomain,
                ["Jwt:Secret"] = JwtSecret,
                ["S3:Endpoint"] = "",
                ["S3:AccessKey"] = "",
                ["S3:SecretKey"] = "",
                ["DorkNet:DefaultClientVersion"] = "march_2023_03_21",
                ["DorkNet:SupportedVersions:0"] = "march_2023_03_21",
            });
        });
        builder.ConfigureServices(services =>
        {
            services.PostConfigure<HostFilteringOptions>(options =>
            {
                options.AllowedHosts =
                [
                    ApexDomain,
                    $"*.{ApexDomain}",
                    "localhost",
                    "127.0.0.1",
                ];
                options.AllowEmptyHosts = true;
                options.IncludeFailureMessage = true;
            });
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                    ValidateIssuer = true,
                    ValidIssuer = "https://api.rec.net/",
                    ValidateAudience = false,
                    ClockSkew = TimeSpan.Zero,
                };
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        try
        {
            if (Environment.GetEnvironmentVariable("DORKNET_TEST_POSTGRES") is { Length: > 0 } postgres)
            {
                using var admin = new Npgsql.NpgsqlConnection($"{postgres};Database=postgres;Pooling=false");
                admin.Open();
                using var drop = new Npgsql.NpgsqlCommand($"DROP DATABASE IF EXISTS t{Path.GetFileName(_dataRoot)} WITH (FORCE)", admin);
                drop.ExecuteNonQuery();
            }
            if (Directory.Exists(_dataRoot))
            {
                Directory.Delete(_dataRoot, recursive: true);
            }
        }
        catch
        {
            // Test cleanup must not hide the original test failure.
        }
    }
}

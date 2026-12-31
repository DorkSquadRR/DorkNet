using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using DorkNet.Server.Compat;
using DorkNet.Server.Data;
using DorkNet.Server.Services;
using DorkNet.Server.Services.Operations;
using DorkNet.Server.Services.Plex;
using DorkNet.Server.Services.RoomImport;
using DorkNet.Server.Versions.Late2020;
using Serilog;
using Serilog.Formatting.Compact;
using StackExchange.Redis;
using System.Text;

namespace DorkNet.Server.Startup;

/// <summary>One-stop DI registration for the DorkNet host. Each
/// section is a self-contained private method so the top-level
/// <see cref="AddDorkNetServices"/> reads as a checklist of what the
/// server actually needs. Keep new registrations grouped by topic
/// rather than appended chronologically.</summary>
public static class ServiceCollectionExtensions
{
    public static void AddDorkNetServices(this WebApplicationBuilder builder)
    {
        ConfigureLogging(builder);
        AddDatabase(builder);
        AddDomain(builder);
        AddCoreServices(builder.Services);
        AddVersionCompatibility(builder);
        var redisConn = AddRedis(builder);
        AddAuthentication(builder);
        AddExternalSignIn(builder);
        AddKestrelAndSignalR(builder, redisConn);
    }

    // ── Logging ───────────────────────────────────────────────────────────────
    // Production: structured JSON (one JSON object per line) so the log pipeline
    // can parse fields without regex. Development: human-readable text so the
    // local console stays scannable. JSON output is the same shape no matter the
    // environment — log keys like {Tag}, {Status}, {Method} stay queryable.
    private static void ConfigureLogging(WebApplicationBuilder builder)
    {
        builder.Host.UseSerilog((ctx, services, cfg) =>
        {
            cfg.ReadFrom.Configuration(ctx.Configuration)
               .ReadFrom.Services(services)
               .Enrich.FromLogContext();

            if (ctx.HostingEnvironment.IsDevelopment())
                cfg.WriteTo.Console();
            else
                cfg.WriteTo.Console(new RenderedCompactJsonFormatter());
        });
    }

    // ── Database ──────────────────────────────────────────────────────────────
    // Provider switch — `Database:Provider` config key (or DATABASE__PROVIDER env
    // var) chooses sqlite (default for local dev) or postgres (production).
    private static void AddDatabase(WebApplicationBuilder builder)
    {
        var dbProvider = (builder.Configuration["Database:Provider"] ?? "sqlite").ToLowerInvariant();

        builder.Services.AddDbContext<DorkNetDbContext>(opt =>
        {
            // EF Core 9 throws on every connection if the model drifts from
            // the migrations snapshot. We track migrations + the snapshot
            // by hand for data-only fixes, so this warning is noise — Coolify
            // and local-dev databases still apply real migrations from disk.
            opt.ConfigureWarnings(w => w.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));

            if (dbProvider == "postgres")
            {
                var conn = builder.Configuration.GetConnectionString("Default")
                    ?? throw new InvalidOperationException(
                        "Database:Provider=postgres but ConnectionStrings:Default is not set. " +
                        "Set the ConnectionStrings__Default env var or `ConnectionStrings:Default` " +
                        "in appsettings.Local.json.");
                opt.UseNpgsql(conn, npg => npg.MigrationsAssembly("DorkNet.Server"));
            }
            else
            {
                // Honor an explicit path the host can set via env var
                // (Database__SqlitePath) or appsettings (Database:SqlitePath).
                // The Windows launcher sets this to %APPDATA%\DorkNet\dorknet.db
                // so server installs don't accumulate state under <bin>\data\.
                // Existing Docker / standalone deploys that mounted <bin>\data\
                // keep working because that's still the fallback.
                var dbPath = builder.Configuration["Database:SqlitePath"];
                if (string.IsNullOrWhiteSpace(dbPath))
                    dbPath = Path.Combine(AppContext.BaseDirectory, "data", "dorknet.db");
                Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
                var conn = new SqliteConnectionStringBuilder
                {
                    DataSource = dbPath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Cache = SqliteCacheMode.Shared,
                    DefaultTimeout = 30,
                }.ToString();
                opt.UseSqlite(conn, lite => lite.MigrationsAssembly("DorkNet.Server"));
            }
        });
    }

    // ── Domain ────────────────────────────────────────────────────────────────
    // Single source of truth for the deployment apex. Read once at startup
    // from DORKNET_DOMAIN (env-var) or Domain:Apex (config), defaulting to
    // localhost so existing deploys keep working without setting the env var.
    // Replaces per-controller [Host(...)] filters that hard-coded
    // rec.net/localhost pairs — the singleton DomainConfig is injected
    // anywhere code needs to build outbound URLs.
    private static void AddDomain(WebApplicationBuilder builder)
    {
        var apex =
            builder.Configuration["Domain:Apex"]
            ?? Environment.GetEnvironmentVariable("DORKNET_DOMAIN")
            ?? "localhost";
        var scheme = builder.Configuration["Domain:Scheme"] ?? "https";
        var hostStyle =
            builder.Configuration["Domain:HostStyle"]
            ?? Environment.GetEnvironmentVariable("DORKNET_DOMAIN_STYLE")
            ?? "dot";
        var domain = new DomainConfig(apex, scheme, hostStyle);
        var allowedHosts = new List<string> { apex, "localhost", "127.0.0.1" };
        if (domain.UsesHyphenSubdomains)
        {
            allowedHosts.AddRange(KnownServiceSubdomains
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(domain.Sub));
            allowedHosts.Add(domain.Sub("www"));
        }
        else
        {
            allowedHosts.Add($"*.{apex}");
        }
        var bootstrapApex = builder.Configuration["Domain:BootstrapApex"];
        if (!string.IsNullOrWhiteSpace(bootstrapApex))
        {
            allowedHosts.Add(bootstrapApex);
            allowedHosts.Add($"*.{bootstrapApex}");
        }

        builder.Services.AddSingleton(domain);
        builder.Services.Configure<Microsoft.AspNetCore.HostFiltering.HostFilteringOptions>(opt =>
        {
            opt.AllowedHosts = allowedHosts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            opt.AllowEmptyHosts = true;
            opt.IncludeFailureMessage = true;
        });
        Console.WriteLine($"[domain] apex={apex}, style={domain.HostStyle}, allowedHosts=[{string.Join(", ", allowedHosts)}]");
    }

    private static readonly string[] KnownServiceSubdomains =
    {
        "admin",
        "api",
        "accounts",
        "auth",
        "bugreporting",
        "cards",
        "cdn",
        "chat",
        "clubs",
        "cms",
        "commerce",
        "data",
        "datacollection",
        "discovery",
        "econ",
        "feed",
        "gamelogs",
        "geo",
        "img",
        "leaderboard",
        "link",
        "lists",
        "match",
        "moderation",
        "notify",
        "ns",
        "platformnotifications",
        "playersettings",
        "roomcomments",
        "roomieintegrations",
        "rooms",
        "storage",
        "strings",
        "strings-cdn",
        "studio",
        "thorn",
        "videos",
    };

    // ── Services ──────────────────────────────────────────────────────────────
    private static void AddCoreServices(IServiceCollection services)
    {
        services.AddScoped<PlayerService>();
        services.AddScoped<AccountDeletionService>();
        services.AddScoped<ConfigService>();
        services.AddScoped<AuthService>();
        services.AddScoped<RoomService>();
        services.AddScoped<PlaylistService>();
        services.AddScoped<ClubService>();
        services.AddScoped<LevelService>();
        services.AddScoped<ReputationService>();
        services.AddScoped<StoreService>();
        services.AddSingleton<GameRewardLimit>();
        services.AddScoped<RoomEntryService>();
        services.AddScoped<SeasonPassService>();
        services.AddScoped<WeeklyChallengeService>();
        services.AddScoped<SystemNotificationService>();
        services.AddScoped<RoomUpdatePusher>();
        services.AddScoped<RoomEarningsService>();
        services.AddScoped<RoomCapacityService>();
        services.AddScoped<PartyFollowService>();
        services.AddScoped<VoteKickService>();
        services.AddScoped<QuestRewardService>();
        services.AddScoped<SignupCodeService>();
        // Singleton — the protobuf blob is identical for every room and built
        // once at startup; no need to rebuild per request.
        services.AddSingleton<RoomDataBlobService>();
        services.AddSingleton<RoomBlobNormalizerService>();
        // Importing rooms: from the archive (off until RoomArchive is set up)
        // and from uploaded zips. No client timeout: a big room takes the
        // converter minutes, and RoomConverter limits the wait itself.
        services.AddScoped<RoomImporter>();
        services.AddSingleton<RoomArchiveSettings>();
        services.AddSingleton<RoomArchive>();
        services.AddSingleton<ArchiveScanner>();
        services.AddSingleton<UploadedZips>();
        services.AddHttpClient(RoomConverter.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton<RoomConverter>();
        services.AddSingleton<RoomArchiveJobs>();
        services.AddHostedService(sp => sp.GetRequiredService<RoomArchiveJobs>());
        services.AddHttpClient();
        services.AddSingleton<HtrAssetMirrorService>();
        // QA test cases ↔ GitHub issues. Singleton because it holds only
        // configuration; the reconciler makes its own scope for the DbContext.
        // Both are registered unconditionally — the service reports
        // IsConfigured=false without a token and the reconciler then idles,
        // so a deployment with no GitHub credentials behaves normally.
        services.AddSingleton<IGitHubIssues, GitHubIssueService>();
        services.AddHostedService<TestCaseIssueReconciler>();
        // CI-published client builds for the site's Downloads / Quest pages.
        // Off (IsConfigured=false) without DorkNet:Downloads:BaseUrl. No client
        // timeout: a multi-GB file streams for longer than the default 100 s.
        // DownloadsService limits the wait for headers itself, and the
        // request's own abort token ends the stream.
        services.AddHttpClient(DownloadsService.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton<DownloadsService>();
        // Plex on Remote Video Players. Off until an admin signs in to Plex or
        // DorkNet:Plex:BaseUrl and DorkNet:Plex:Token are set. No client timeout (films stream for hours;
        // PlexService limits each wait itself), no redirects (the token must
        // not follow one elsewhere), and the token stays out of HTTP logs.
        services.AddHttpClient(PlexService.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders([PlexService.TokenHeader]);
        // A Home user's PIN is part of an address there: nothing is logged.
        services.AddHttpClient(PlexTv.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PlexConnections>();
        services.AddHostedService(sp => sp.GetRequiredService<PlexConnections>());
        services.AddSingleton<PlexTv>();
        services.AddScoped<PlexAccounts>();
        services.AddSingleton<PlexWatching>();
        services.AddHostedService(sp => sp.GetRequiredService<PlexWatching>());
        services.AddSingleton<PlexService>();
        services.AddSingleton<PlexLinks>();
        services.AddSingleton<PlexRooms>();
        services.AddScoped<PlexHistory>();
        services.AddScoped<PlexUpNext>();
        services.AddSingleton<PlexConversions>();
        services.AddHostedService(sp => sp.GetRequiredService<PlexConversions>());
        // Scoped (per-request) — these services hold DbContext references and
        // must share the request's scope to participate in the request's
        // transaction lifecycle. Pre-PR-3 they were Singleton with in-process
        // ConcurrentDictionary state; PR 3 moved their state to Postgres and
        // they now resolve from DI per-request like any other DbContext consumer.
        services.AddScoped<GameSessionService>();
        services.AddScoped<PrivateInstanceService>();
        services.AddScoped<PlayerEventService>();
        services.AddScoped<CommunityBoardService>();
        services.AddScoped<ServerSettingsService>();
        services.AddScoped<CharadesWordListService>();
        services.AddScoped<InventionUsageService>();
        // Singletons — these own connectionless state (Redis-backed or
        // process-local) and don't need a per-request scope.
        services.AddSingleton<NotificationService>();
        services.AddSingleton<OrphanAccountTracker>();
        services.AddSingleton<PlayerPresenceService>();
        services.AddSingleton<JoinTimeoutService>();
        services.AddSingleton<OnlinePresenceService>();
        // Friend presence fan-out; resolves its scoped DB per push.
        services.AddSingleton<PresenceBroadcastService>();
        services.AddSingleton<PlayerLogService>();
        // S3-compatible object storage (Garage in production, MinIO/disk in dev)
        // — holds profile images + room-blob bytes. Stateless wrapper around
        // the AWS SDK; safe as a singleton.
        services.AddSingleton<ObjectStorageService>();
        services.AddSingleton<IObjectStorage, MeteredObjectStorage>();
        // What the admin dashboard charts and health checks are made of.
        services.AddSingleton<OperationsRecorder>();
        services.AddSingleton<ServerHealthService>();
        services.AddSingleton<OperationsWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<OperationsWorker>());
        services.AddSingleton<ImageSignatureService>();
        services.AddSingleton<SmallPictures>();
    }

    // ── Client-version compatibility ─────────────────────────────────────────
    // Each Rec Room build the server supports is one IVersionPlugin. Plugins
    // declare which version keys they handle (a single plugin can cover N keys
    // when several builds share the same wire format) and register any
    // generation-specific strategy services into DI.
    //
    // Add a new version family: drop a folder under Versions/, implement
    // IVersionPlugin, and register the singleton here. Add a new version to
    // an existing family (same wire shapes): just list the key in the
    // existing plugin's VersionKeys — no DI change needed.
    private static void AddVersionCompatibility(WebApplicationBuilder builder)
    {
        var pluginInstances = new IVersionPlugin[]
        {
            new Late2020VersionPlugin(),
        };
        foreach (var p in pluginInstances) p.RegisterStrategies(builder.Services);
        foreach (var p in pluginInstances)
            builder.Services.AddSingleton<IVersionPlugin>(p);

        var supported = (builder.Configuration.GetSection("DorkNet:SupportedVersions").Get<string[]>()
                         ?? new[] { "march_2023_03_21" })
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var defaultKey = builder.Configuration["DorkNet:DefaultClientVersion"]
                         ?? "march_2023_03_21";
        builder.Services.AddSingleton(sp => new VersionRegistry(
            sp.GetServices<IVersionPlugin>(),
            supported,
            string.IsNullOrWhiteSpace(defaultKey) ? null : defaultKey));
    }

    // ── Redis ─────────────────────────────────────────────────────────────────
    // IConnectionMultiplexer is registered ONLY when a connection string is
    // present. The Redis-backed services check for it via DI and fall back to
    // process-local state when null. Local dev can run without Redis; Coolify
    // production sets ConnectionStrings__Redis on the linked service.
    private static string? AddRedis(WebApplicationBuilder builder)
    {
        var redisConn = builder.Configuration.GetConnectionString("Redis");
        if (string.IsNullOrWhiteSpace(redisConn)) return null;
        var seRedisConfig = NormalizeRedisConn(redisConn);
        var mux = ConnectionMultiplexer.Connect(seRedisConfig);
        builder.Services.AddSingleton<IConnectionMultiplexer>(mux);
        return redisConn;
    }

    // Coolify hands you a URI like
    //     redis://default:PASSWORD@host:6379/0
    // but StackExchange.Redis.Connect(string) doesn't reliably handle the
    // user-info segment of a URI (the "default:PASSWORD@" part) — passing
    // the URI verbatim ends up with no password applied to the
    // ConfigurationOptions and Connect throws a misleading
    // "Error connecting right now". So we detect a URI prefix and translate
    // to SE.Redis's native config string before handing off.
    internal static string NormalizeRedisConn(string raw)
    {
        if (!raw.StartsWith("redis://", StringComparison.OrdinalIgnoreCase) &&
            !raw.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase))
            return raw;
        var uri = new Uri(raw);
        var host = uri.Host;
        var port = uri.Port > 0 ? uri.Port : 6379;
        string? user = null, pass = null;
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var parts = uri.UserInfo.Split(':', 2);
            user = Uri.UnescapeDataString(parts[0]);
            if (parts.Length == 2) pass = Uri.UnescapeDataString(parts[1]);
        }
        var opts = new ConfigurationOptions
        {
            EndPoints = { { host, port } },
            AbortOnConnectFail = false,
            Ssl = raw.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase),
        };
        if (!string.IsNullOrEmpty(user)) opts.User = user;
        if (!string.IsNullOrEmpty(pass)) opts.Password = pass;
        return opts.ToString();
    }

    // ── JWT Auth ──────────────────────────────────────────────────────────────
    // Resolution order: env-var first (for production / containerised deploys),
    // then `Jwt:Secret` from any configuration source (appsettings.Local.json
    // is the same-machine convenience path the patcher script writes to).
    // Never commit a real secret to appsettings.json. DORKNET_JWT_SECRET is the
    // canonical env var name; RECNET_JWT_SECRET kept for backward compat with
    // older Coolify configs.
    private static void AddAuthentication(WebApplicationBuilder builder)
    {
        var jwtSecret = AuthService.ConfiguredSecret(builder.Configuration)
            ?? throw new InvalidOperationException(
                "JWT secret not configured. Set the DORKNET_JWT_SECRET env var or " +
                "add `Jwt:Secret` to appsettings.Local.json (the install-plugin.ps1 " +
                "script generates one automatically on same-machine setup).");

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(opt =>
            {
                opt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
                    ValidateIssuer = true,
                    ValidIssuer = "https://api.rec.net/",
                    ValidateAudience = false,
                    ClockSkew = TimeSpan.Zero,
                };
                // SignalR over WebSocket: BestHTTP.SignalRCore (the 2020 watch's
                // hub client) negotiates with Authorization: Bearer, but the
                // WebSocket upgrade leg isn't guaranteed to keep the header
                // depending on the proxy in front of us. The hub client falls
                // back to ?access_token=<jwt> on the WS URL, which we extract
                // here for any /hub/* path. Without this, the watch's
                // RecNet.Notifications connect throws "Failed to connect to
                // RecNet Notifications" mid-login.
                opt.Events = new JwtBearerEvents
                {
                    OnMessageReceived = ctx =>
                    {
                        var accessToken = ctx.Request.Query["access_token"];
                        var path = ctx.HttpContext.Request.Path;
                        if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hub"))
                            ctx.Token = accessToken;
                        if (string.IsNullOrEmpty(ctx.Token) &&
                            ctx.Request.Cookies.TryGetValue(AuthService.AccessCookieName, out var cookieToken) &&
                            !string.IsNullOrWhiteSpace(cookieToken))
                        {
                            ctx.Token = cookieToken;
                        }
                        return Task.CompletedTask;
                    },
                };
            });

        builder.Services.AddAuthorization();
        // Use C# property names verbatim — [JsonPropertyName] attributes on each
        // model give the per-key casing the client's LitJson Util.GetKey calls
        // expect (a mix of lowercase, camelCase and snake_case; verified by
        // disassembling each Deserialize body). Don't apply a global naming policy
        // or it will override the explicit per-key attributes.
        builder.Services.AddControllers().AddJsonOptions(opt =>
            opt.JsonSerializerOptions.PropertyNamingPolicy = null);
    }

    // ── External sign-in (OpenID Connect) ─────────────────────────────────────
    // Players sign in to the website (and admins to the admin panel) with an
    // OpenID Connect provider, configured under DorkNet:SignIn. The game
    // client's own token flow is untouched. Two cookie schemes, both per host
    // (the hyphen host style puts the admin panel outside the apex's cookie
    // domain): DorkNet.Web is the signed-in player, DorkNet.External a
    // provider identity waiting to be linked to an account.
    private static void AddExternalSignIn(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var section = builder.Configuration.GetSection("DorkNet:SignIn");
        services.Configure<ExternalSignInOptions>(section);
        var signIn = section.Get<ExternalSignInOptions>() ?? new ExternalSignInOptions();
        var https = !string.Equals(builder.Configuration["Domain:Scheme"] ?? "https", "http", StringComparison.OrdinalIgnoreCase);
        var secure = https ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;

        services.AddScoped<ExternalSignInService>();
        services.AddSingleton<LinkAttemptLimiter>();

        // Cookie encryption keys live in the database, so a redeploy or a
        // second replica doesn't invalidate everyone's session. They're
        // stored encrypted with a key derived from the server secret, which
        // lives outside the database, so a database backup alone can't forge
        // sessions.
        services.AddSingleton(new DataProtectionKeyEncryption(
            AuthService.ConfiguredSecret(builder.Configuration) ?? string.Empty));
        services.AddDataProtection()
            .SetApplicationName("DorkNet")
            .PersistKeysToDbContext<DorkNetDbContext>();
        services.AddOptions<KeyManagementOptions>()
            .Configure<DataProtectionKeyEncryption>((o, enc) => o.XmlEncryptor = enc);

        var auth = services.AddAuthentication()
            .AddCookie(ExternalSignIn.WebScheme, o =>
            {
                o.Cookie.Name = "dorknet_session";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = secure;
                o.ExpireTimeSpan = TimeSpan.FromDays(30);
                o.SlidingExpiration = true;
                // API endpoints answer 401/403 instead of redirecting.
                o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
                o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
                // An unlinked identity, a deleted or banned player ends the session.
                o.Events.OnValidatePrincipal = async ctx =>
                {
                    var issuer = ctx.Principal?.FindFirst(ExternalSignIn.IssuerClaim)?.Value;
                    var subject = ctx.Principal?.FindFirst(ExternalSignIn.SubjectClaim)?.Value;
                    var svc = ctx.HttpContext.RequestServices.GetRequiredService<ExternalSignInService>();
                    var link = issuer is null || subject is null ? null : await svc.FindAsync(issuer, subject);
                    if (link is null || link.PlayerId != ExternalSignIn.PlayerId(ctx.Principal)
                        || await svc.ActivePlayerAsync(link) is null)
                    {
                        ctx.RejectPrincipal();
                        await ctx.HttpContext.SignOutAsync(ExternalSignIn.WebScheme);
                    }
                };
            })
            .AddCookie(ExternalSignIn.ExternalScheme, o =>
            {
                o.Cookie.Name = "dorknet_external";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = secure;
                o.ExpireTimeSpan = TimeSpan.FromMinutes(15);
                o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
            });

        if (!signIn.IsConfigured) return;

        auth.AddOpenIdConnect(ExternalSignIn.OidcScheme, o =>
        {
            o.Authority = signIn.Authority;
            o.ClientId = signIn.ClientId;
            o.ClientSecret = signIn.ClientSecret;
            o.ResponseType = "code";
            o.UsePkce = true;
            o.Scope.Clear();
            foreach (var scope in signIn.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                o.Scope.Add(scope);
            o.SignInScheme = ExternalSignIn.ExternalScheme;
            o.CallbackPath = ExternalSignIn.CallbackPath;
            o.GetClaimsFromUserInfoEndpoint = signIn.UseUserInfoEndpoint;
            o.MapInboundClaims = false;
            o.SaveTokens = false;
            o.CorrelationCookie.SecurePolicy = secure;
            o.NonceCookie.SecurePolicy = secure;
            o.Events.OnRedirectToIdentityProvider = ctx =>
            {
                // Behind TLS-terminating proxies the request arrives as http;
                // the provider must redirect back to the public URL of the
                // host the sign-in started on (website or admin panel).
                var domain = ctx.HttpContext.RequestServices.GetRequiredService<DomainConfig>();
                ctx.ProtocolMessage.RedirectUri = $"{domain.Scheme}://{ctx.Request.Host}{ExternalSignIn.CallbackPath}";
                return Task.CompletedTask;
            };
            o.Events.OnRemoteFailure = ctx =>
            {
                // e.g. the player cancelled at the provider: back to the login
                // page (admin panel) or the site with an error instead of an
                // exception page. The message is logged, not shown.
                var domain = ctx.HttpContext.RequestServices.GetRequiredService<DomainConfig>();
                var admin = string.Equals(ctx.Request.Host.Host, domain.Sub("admin"), StringComparison.OrdinalIgnoreCase);
                ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("DorkNet.SignIn").LogWarning(ctx.Failure, "[signin] provider sign-in failed");
                ctx.Response.Redirect((admin ? "/login" : "/") + "?signin_error=provider_failed");
                ctx.HandleResponse();
                return Task.CompletedTask;
            };
        });
    }

    // ── Kestrel + SignalR ────────────────────────────────────────────────────
    // Kestrel-level limits: defaults trim long-lived sockets earlier than our
    // SignalR ping interval allows.
    //   * KeepAliveTimeout (default 130s) applies to upgraded WebSocket
    //     connections in some hosting paths; bump to 10m so it never beats
    //     SignalR's own ping cadence.
    //   * MinRequestBodyDataRate / MinResponseDataRate enforce a minimum
    //     bytes/sec on streaming bodies; for chunked-upload room imports
    //     that's been the cause of mysterious abort-mid-write errors on
    //     slow links. Disabling them is safer than risking false-positive
    //     "client too slow" closures.
    //
    // SignalR — drives notify.{apex}/hub/v1, consumed client-side by
    // BestHTTP.SignalRCore.HubConnection. The framework handles the
    // /negotiate POST automatically. When Redis is configured, attach
    // the StackExchange.Redis backplane so groups (player:N) fan out
    // across replicas.
    private static void AddKestrelAndSignalR(WebApplicationBuilder builder, string? redisConn)
    {
        builder.WebHost.ConfigureKestrel(kopts =>
        {
            kopts.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(10);
            kopts.Limits.MinRequestBodyDataRate = null;
            kopts.Limits.MinResponseDataRate = null;
        });

        // Keepalive cadence: the server pings every 10s, which keeps frame
        // traffic well below every proxy timeout we've seen in the path
        // (Cloudflare edge ~100s, cloudflared 600s, Coolify/Traefik 180s,
        // Kestrel 130s). The 2023 client pings every 15s, but from its main
        // thread, so a long room-load hitch pauses its pings. It has no
        // timeout of its own and reconnects at most 3 times per login, so a
        // healthy socket the server drops can leave it without live
        // notifications for the rest of the session. Give it 180s.
        var signalR = builder.Services.AddSignalR(opts =>
        {
            opts.KeepAliveInterval = TimeSpan.FromSeconds(10);
            opts.ClientTimeoutInterval = TimeSpan.FromSeconds(180);
            opts.HandshakeTimeout = TimeSpan.FromSeconds(15);
            // Allow large gift / community-board payloads (default 32 KB
            // truncates anything bigger and disconnects the client).
            opts.MaximumReceiveMessageSize = 1024 * 1024;
            opts.EnableDetailedErrors = true;
        });
        if (!string.IsNullOrWhiteSpace(redisConn))
            signalR.AddStackExchangeRedis(NormalizeRedisConn(redisConn), opts =>
            {
                opts.Configuration.ChannelPrefix = RedisChannel.Literal("dorknet-signalr");
            });
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();
    }
}

using Microsoft.EntityFrameworkCore;
using System.Data;
using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using DorkNet.Server.Services;
using Serilog;

namespace DorkNet.Server.Startup;

/// <summary>Boot-time database orchestration: schema migration,
/// idempotent data upgrades, and canonical seed application. Replaces
/// the inline block previously in Program.cs.
///
/// <para>Provider-specific paths:
/// <list type="bullet">
///   <item>SQLite — <c>Database.Migrate()</c> after
///   <see cref="BaselineExistingSchemaIfNeeded"/> reconciles any legacy
///   migration-history state.</item>
///   <item>Postgres — <c>EnsureCreated</c>, with the whole bootstrap
///   (schema and seeds) behind a session advisory lock so concurrent
///   replica boots take turns instead of racing. Connect retries cover the
///   container-orchestrated boot window where Postgres DNS isn't
///   resolvable yet.</item>
/// </list>
/// After the schema step both branches run the same idempotent
/// post-init sequence: system-account seed, avatar-seed self-heal,
/// starter-wallet backfill, dorm backfill, <see cref="LegacyUpgrades"/>
/// data transforms, canonical room seeding + overrides, and per-feature
/// seeders. The <c>/healthz</c> probe flips to 200 only after all of
/// this completes — Coolify's rolling deploy holds traffic at the LB
/// until then.</para></summary>
public static class DatabaseBootstrap
{
    public static async Task RunDatabaseBootstrapAsync(this WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DorkNetDbContext>();

        if (db.Database.IsSqlite())
        {
            await ConfigureSqliteForLocalConcurrencyAsync(db);
            BaselineExistingSchemaIfNeeded(db);
            db.Database.Migrate();
            await RunUpgradesAndSeedsAsync(app, scope, db);
            return;
        }

        // Postgres path: schema generated from the EF Core model via
        // EnsureCreated, then the same upgrades and seeds as SQLite. The
        // whole bootstrap holds a session-level advisory lock, so replicas
        // booting against one database take turns: the first creates the
        // schema and seeds, the rest find everything in place. Holding it
        // only around EnsureCreated left the seeders racing (duplicate keys
        // on a fresh database).
        //
        // Lock key 0x444F524B (ascii "DORK") is hard-coded; it just needs
        // to be the same int64 across replicas and not collide with
        // anything else in the database. It is released in the finally
        // below, and Postgres drops it if the replica's connection dies, so
        // a crashed replica can't wedge the next boot.
        var conn = db.Database.GetDbConnection();

        // Retry initial Postgres connect — on container-orchestrated boots
        // (Coolify, docker-compose) the Postgres service's DNS often isn't
        // resolvable yet when this app starts, surfacing as SocketException
        // errno=11 EAGAIN from Npgsql's Dns.GetHostEntryOrAddressesCore.
        // Postgres itself can also be up-but-not-accepting-connections for
        // a few seconds while it replays WAL. 15 attempts × ~2s backoff
        // covers the typical 5-30s warmup window without looping forever
        // on a permanently broken config.
        var connectLogger = app.Services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("DorkNet.Server.Bootstrap");
        for (var attempt = 1; ; attempt++)
        {
            try { await conn.OpenAsync(); break; }
            catch (Exception ex) when (attempt < 15 &&
                (ex is System.Net.Sockets.SocketException
                 || ex is Npgsql.NpgsqlException
                 || ex is System.Data.Common.DbException))
            {
                var delay = TimeSpan.FromSeconds(Math.Min(attempt, 5));
                connectLogger.LogWarning(
                    "[bootstrap] Postgres connect attempt {Attempt}/15 failed ({Type}: {Message}); retrying in {Delay}s",
                    attempt, ex.GetType().Name, ex.Message, delay.TotalSeconds);
                await Task.Delay(delay);
            }
        }

        // The connection stays open until the finally, so every step below
        // (they all share this scope's DbContext) runs on the session that
        // holds the lock. Waiting for it has no command timeout: another
        // replica may be seeding a fresh database (thumbnail downloads
        // included) for well over the default 30 s.
        connectLogger.LogInformation("[bootstrap] waiting for the database bootstrap lock");
        var previousTimeout = db.Database.GetCommandTimeout();
        db.Database.SetCommandTimeout(0);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(1146246987);");
        }
        finally
        {
            db.Database.SetCommandTimeout(previousTimeout);
        }
        connectLogger.LogInformation("[bootstrap] holding the database bootstrap lock");
        try
        {
            // Begin the transaction through EF, not on the raw connection:
            // EnsureCreated runs its commands through the migration executor,
            // which starts its own transaction unless EF already has one, and
            // fails on a fresh database with "A transaction is already in
            // progress" when the open one is invisible to it.
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                db.Database.EnsureCreated();
                await tx.CommitAsync();
            }
            await RunUpgradesAndSeedsAsync(app, scope, db);
        }
        finally
        {
            // Explicit: Npgsql pools connections, so closing alone would not
            // end the session that holds the lock. If the connection is
            // already broken the unlock fails too; that must not replace the
            // real bootstrap error, and the connection still gets closed
            // (Postgres then drops the lock with the session).
            try
            {
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(1146246987);");
            }
            catch (Exception ex)
            {
                connectLogger.LogWarning(ex, "[bootstrap] releasing the database bootstrap lock failed");
            }
            finally
            {
                await conn.CloseAsync();
            }
        }
    }

    /// <summary>The idempotent post-schema sequence both providers run:
    /// column/table upgrades, system account and backfills, legacy data
    /// transforms, canonical rooms and the per-feature seeders. Flips the
    /// <c>/healthz</c> readiness flag at the end.</summary>
    private static async Task RunUpgradesAndSeedsAsync(WebApplication app, IServiceScope scope, DorkNetDbContext db)
    {
        // Signup-code + pending-device tables. These post-date the
        // consolidated Initial migration, and the Postgres path is
        // EnsureCreated-only (no migration replay), so neither provider
        // gets them automatically on an existing DB. Create them with
        // idempotent raw SQL that works on a fresh DB too (CREATE TABLE
        // IF NOT EXISTS no-ops when EnsureCreated already built them).
        await EnsureSignupCodeTablesAsync(db);
        await EnsureExternalSignInTablesAsync(db);
        await EnsureOperationsTablesAsync(db);
        await EnsurePlexTablesAsync(db);
        await EnsureServerSettingsColumnsAsync(db);
        await EnsureCharadesWordListTableAsync(db);
        await EnsureInventorySchemaAsync(db);
        await EnsureLeaderboardSchemaAsync(db);
        await EnsureRoomColumnsAsync(db);
        await EnsureRoomSceneColumnsAsync(db);
        await EnsureInventionColumnsAsync(db);
        await EnsureGameRewardColumnsAsync(db);
        await EnsureGiftPackageColumnsAsync(db);
        await EnsureAvatarColumnsAsync(db);
        await EnsureMarch2023TablesAsync(db);
        await EnsureClient2023WireColumnsAsync(db);
        await MarkOutfitPicturesAsync(db);
        await StoreService.CountOldItemsInUsesAsync(db);
        await DropAnsweredFriendRequestsAsync(db);
        await PlayerEventService.MoveSettingsAsync(db);
        await ModerationBlocks.MoveSettingsAsync(db);

        // Before anything below adds a row: a database from an older version
        // may have counters that are behind, and then the server didn't start.
        await SyncIdCountersAsync(db);

        // Coach system account at Player.Id=1. The RR-Original room seeder
        // below assigns CreatorPlayerId=1 to every canonical room
        // (RecCenter, Paintball, Dodgeball, etc.), so the FK target needs
        // to exist before we insert rooms. Idempotent: the call no-ops once
        // the row is there. Must run BEFORE roomService.SeedAsync().
        var playerService = scope.ServiceProvider.GetRequiredService<PlayerService>();
        await playerService.EnsureSystemAccountAsync();
        // Self-heal the AvatarEntity seed on every startup so accounts
        // created with old/broken starter values get the current safe
        // GUIDs without needing a one-shot EF migration.
        await playerService.EnsureAvatarSeedAsync();

        // Grant the starter RecCenterTokens balance to any account that
        // doesn't yet have a CurrencyType=2 row. Pre-existing accounts
        // booted into a 0-token wallet and saw "Not enough tokens" on
        // every store tile — this brings them up to the same starting
        // state new accounts get. Idempotent.
        await playerService.BackfillStarterWalletsAsync();

        // Which device an account was last used on, for accounts from before
        // that was recorded.
        await playerService.BackfillCreationDevicesAsync();

        // Backfill the per-player dorm room + DormStateEntity for any
        // legacy account that signed in via a path that didn't run
        // EnsurePersonalDormAsync. Without these rows the watch's
        // /api/rooms/v4/details/{dormId} → cdn.{apex}/room/{blobName}
        // chain hits an empty CurrentDataBlobName.
        var roomService = scope.ServiceProvider.GetRequiredService<RoomService>();
        await roomService.EnsureDormsForAllPlayersAsync();

        // Idempotent data-transform pass for things that can't be expressed
        // as an EF migration against the entity model. MUST run before
        // SeedAsync() so the seed sees the post-rename state.
        var legacyLogger = app.Services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("DorkNet.Server.LegacyUpgrades");
        await LegacyUpgrades.RunAsync(db, app.Configuration, legacyLogger);

        // Seed canonical Rec Room Original rooms so the watch's "Trending"
        // tab has content on first launch. Idempotent — bails if any
        // rooms already exist.
        await roomService.SeedAsync();

        // Canonical room overrides: rename BloodMoon → Crescendo, fold
        // the paintball-map standalone rooms into Paintball as sub-rooms,
        // fold LaserTagHangar into LaserTag, hide MakerRoom + EventRoom
        // from browse, and pull down the user-supplied thumbnails.
        using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
        {
            var imagesDir = Path.Combine(AppContext.BaseDirectory, "data", "images");
            await roomService.ApplyCanonicalOverridesAsync(http, imagesDir);
        }

        // Every non-dorm room needs a real, named entry sub-room (see
        // RoomService.RepairRoomScenesAsync). Runs after the seed and the
        // canonical overrides so it only fills what they left missing.
        await roomService.RepairRoomScenesAsync();

        // Seed default curated playlists, club category tags, store catalog.
        // Must run after SeedAsync so they can reference RR-Originals.
        var playlistService = scope.ServiceProvider.GetRequiredService<PlaylistService>();
        await playlistService.SeedCuratedAsync();
        var clubService = scope.ServiceProvider.GetRequiredService<ClubService>();
        await clubService.SeedDefaultsAsync();
        await clubService.EnsureCreatorClubsAsync();
        await clubService.RepairVisibilityAsync();
        await roomService.CountOldFavoritesAsync();
        await scope.ServiceProvider.GetRequiredService<ReputationService>().RepairCategoriesAsync();
        var storeService = scope.ServiceProvider.GetRequiredService<StoreService>();
        await storeService.SeedAsync();
        await storeService.RepairWardrobesAsync();

        // Seed the three built-in 3D Charades word lists (Default / April
        // Fools / Icebreakers) and bind each client card-source slot to
        // them. Idempotent — no-ops once any list exists so admin edits
        // survive restarts.
        var charadesService = scope.ServiceProvider.GetRequiredService<CharadesWordListService>();
        await charadesService.SeedAsync();
        await SyncIdCountersAsync(db); // some of the rows above brought their own id

        // Tell the /healthz probe migrations are done. Coolify's rolling
        // deploy holds traffic at the LB until this flips and /healthz
        // returns 200.
        Controllers.Health.HealthController.MigrationsComplete = true;
    }

    /// <summary>Moves every id counter of Postgres past the ids that exist.
    /// Rows written with an id of their own (built-in rooms are 100 and up,
    /// restored backups) don't move it, and once it gets there inserting fails
    /// on the primary key. For rooms that was every new room, so also every new
    /// player's dorm, from the 100th on until the counter was past the
    /// built-in ones. Never moves a counter back: a table whose counter is
    /// behind is closed to other replicas' inserts while it is read again and
    /// moved. SQLite keeps up by itself and only gets the start for new rooms,
    /// 1000, since the ids below belong to the built-in ones.</summary>
    public static async Task SyncIdCountersAsync(DorkNetDbContext db)
    {
        if (db.Database.IsSqlite())
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE sqlite_sequence SET seq = 1000 WHERE name = 'Rooms' AND seq < 1000;
                INSERT INTO sqlite_sequence (name, seq) SELECT 'Rooms', 1000 WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = 'Rooms');
                """);
            return;
        }
        if (!db.Database.IsNpgsql()) return;
        await db.Database.ExecuteSqlRawAsync(
            """
            DO $$
            DECLARE c record; highest bigint; given bigint;
            BEGIN
                FOR c IN
                    SELECT n.nspname AS ns, t.relname AS tab, a.attname AS col, s.oid::regclass AS seq
                    FROM pg_class s
                    JOIN pg_depend d ON d.objid = s.oid AND d.classid = 'pg_class'::regclass AND d.deptype IN ('a', 'i')
                    JOIN pg_class t ON t.oid = d.refobjid
                    JOIN pg_namespace n ON n.oid = t.relnamespace
                    JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = d.refobjsubid
                    WHERE s.relkind = 'S' AND n.nspname = current_schema()
                LOOP
                    EXECUTE format('SELECT COALESCE(MAX(%I), 0) FROM %I.%I', c.col, c.ns, c.tab) INTO highest;
                    IF c.tab = 'Rooms' THEN highest := GREATEST(highest, 1000); END IF;
                    EXECUTE format('SELECT CASE WHEN is_called THEN last_value ELSE last_value - 1 END FROM %s', c.seq) INTO given;
                    CONTINUE WHEN highest <= given;
                    -- Changes nothing, but waits for whoever holds a number that isn't
                    -- saved yet, and nobody gets a new one until this is done. Locking
                    -- the table wouldn't stop a number taken before its row (rooms).
                    EXECUTE format('ALTER SEQUENCE %s NO CYCLE', c.seq);
                    EXECUTE format('SELECT setval(%L, GREATEST(%s, (SELECT COALESCE(MAX(%I), 0) FROM %I.%I), last_value)) FROM %s',
                        c.seq, highest, c.col, c.ns, c.tab, c.seq);
                END LOOP;
            END $$;
            """);
    }

    private static async Task ConfigureSqliteForLocalConcurrencyAsync(DorkNetDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        var closeAfter = conn.State != ConnectionState.Open;
        if (closeAfter) await conn.OpenAsync();

        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL;";
            await cmd.ExecuteScalarAsync();

            cmd.CommandText = "PRAGMA busy_timeout=30000;";
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            if (closeAfter) await conn.CloseAsync();
        }
    }

    /// <summary>Idempotently create the SignupCodes + PendingDevices
    /// tables on whichever provider is in use. Safe to run every boot:
    /// CREATE TABLE / INDEX IF NOT EXISTS no-op once they exist (whether
    /// created here or by a fresh-DB EnsureCreated).</summary>
    /// <summary>External sign-in: the identities linked to accounts
    /// (<c>ExternalLogins</c>) and the data-protection keys that encrypt the
    /// sign-in cookies (<c>DataProtectionKeys</c>). Both post-date the Initial
    /// migration, so like the signup-code tables they're created here for
    /// either provider (a no-op once EnsureCreated or an earlier boot made them).</summary>
    private static async Task EnsureExternalSignInTablesAsync(DorkNetDbContext db)
    {
        var pg = db.Database.IsNpgsql();
        var statements = pg
            ? new[]
            {
                """
                CREATE TABLE IF NOT EXISTS "ExternalLogins" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PlayerId" bigint NOT NULL,
                    "Issuer" text NOT NULL,
                    "Subject" text NOT NULL,
                    "Email" text NOT NULL DEFAULT '',
                    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
                    "LastUsedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ExternalLogins_Issuer_Subject"" ON ""ExternalLogins"" (""Issuer"", ""Subject"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_ExternalLogins_PlayerId"" ON ""ExternalLogins"" (""PlayerId"");",
                """
                CREATE TABLE IF NOT EXISTS "DataProtectionKeys" (
                    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "FriendlyName" text NULL,
                    "Xml" text NULL
                );
                """,
            }
            : new[]
            {
                """
                CREATE TABLE IF NOT EXISTS "ExternalLogins" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_ExternalLogins" PRIMARY KEY AUTOINCREMENT,
                    "PlayerId" INTEGER NOT NULL,
                    "Issuer" TEXT NOT NULL,
                    "Subject" TEXT NOT NULL,
                    "Email" TEXT NOT NULL DEFAULT '',
                    "CreatedAt" TEXT NOT NULL,
                    "LastUsedAt" TEXT NOT NULL
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ExternalLogins_Issuer_Subject"" ON ""ExternalLogins"" (""Issuer"", ""Subject"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_ExternalLogins_PlayerId"" ON ""ExternalLogins"" (""PlayerId"");",
                """
                CREATE TABLE IF NOT EXISTS "DataProtectionKeys" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_DataProtectionKeys" PRIMARY KEY AUTOINCREMENT,
                    "FriendlyName" TEXT NULL,
                    "Xml" TEXT NULL
                );
                """,
            };

        foreach (var sql in statements)
            await db.Database.ExecuteSqlRawAsync(sql);
    }

    /// <summary>Tables behind the admin dashboard: server samples, request
    /// counts and failures, player activity and admin notes. All post-date the
    /// Initial migration, so an existing Postgres database gets them here.</summary>
    private static async Task EnsureOperationsTablesAsync(DorkNetDbContext db)
    {
        var tables = db.Database.IsNpgsql()
            ? new[]
            {
                """
                CREATE TABLE IF NOT EXISTS "ServerSamples" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "At" timestamp with time zone NOT NULL,
                    "PlayersOnline" integer NOT NULL DEFAULT 0,
                    "RoomsOpen" integer NOT NULL DEFAULT 0
                );
                """,
                """
                CREATE TABLE IF NOT EXISTS "RequestMetrics" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "At" timestamp with time zone NOT NULL,
                    "Route" text NOT NULL,
                    "Count" integer NOT NULL DEFAULT 0,
                    "Failed" integer NOT NULL DEFAULT 0,
                    "Refused" integer NOT NULL DEFAULT 0,
                    "Ms10" integer NOT NULL DEFAULT 0,
                    "Ms25" integer NOT NULL DEFAULT 0,
                    "Ms50" integer NOT NULL DEFAULT 0,
                    "Ms75" integer NOT NULL DEFAULT 0,
                    "Ms100" integer NOT NULL DEFAULT 0,
                    "Ms150" integer NOT NULL DEFAULT 0,
                    "Ms250" integer NOT NULL DEFAULT 0,
                    "Ms500" integer NOT NULL DEFAULT 0,
                    "Ms1000" integer NOT NULL DEFAULT 0,
                    "Ms2500" integer NOT NULL DEFAULT 0,
                    "MsOver" integer NOT NULL DEFAULT 0
                );
                """,
                """
                CREATE TABLE IF NOT EXISTS "RequestFailures" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "At" timestamp with time zone NOT NULL,
                    "Route" text NOT NULL,
                    "Status" integer NOT NULL DEFAULT 0,
                    "PlayerId" bigint NULL,
                    "Error" text NOT NULL DEFAULT ''
                );
                """,
                """
                CREATE TABLE IF NOT EXISTS "PlayerActivity" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PlayerId" bigint NOT NULL,
                    "At" timestamp with time zone NOT NULL,
                    "Kind" text NOT NULL,
                    "RefId" bigint NOT NULL DEFAULT 0,
                    "InstanceId" bigint NOT NULL DEFAULT 0,
                    "Amount" bigint NOT NULL DEFAULT 0,
                    "Detail" text NOT NULL DEFAULT ''
                );
                """,
                """
                CREATE TABLE IF NOT EXISTS "PlayerNotes" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PlayerId" bigint NOT NULL,
                    "AdminPlayerId" bigint NOT NULL,
                    "Text" text NOT NULL,
                    "CreatedAt" timestamp with time zone NOT NULL
                );
                """,
            }
            : new[]
            {
                """
                CREATE TABLE IF NOT EXISTS "ServerSamples" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_ServerSamples" PRIMARY KEY AUTOINCREMENT,
                    "At" TEXT NOT NULL,
                    "PlayersOnline" INTEGER NOT NULL DEFAULT 0,
                    "RoomsOpen" INTEGER NOT NULL DEFAULT 0
                );
                """,
                """
                CREATE TABLE IF NOT EXISTS "RequestMetrics" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_RequestMetrics" PRIMARY KEY AUTOINCREMENT,
                    "At" TEXT NOT NULL,
                    "Route" TEXT NOT NULL,
                    "Count" INTEGER NOT NULL DEFAULT 0,
                    "Failed" INTEGER NOT NULL DEFAULT 0,
                    "Refused" INTEGER NOT NULL DEFAULT 0,
                    "Ms10" INTEGER NOT NULL DEFAULT 0,
                    "Ms25" INTEGER NOT NULL DEFAULT 0,
                    "Ms50" INTEGER NOT NULL DEFAULT 0,
                    "Ms75" INTEGER NOT NULL DEFAULT 0,
                    "Ms100" INTEGER NOT NULL DEFAULT 0,
                    "Ms150" INTEGER NOT NULL DEFAULT 0,
                    "Ms250" INTEGER NOT NULL DEFAULT 0,
                    "Ms500" INTEGER NOT NULL DEFAULT 0,
                    "Ms1000" INTEGER NOT NULL DEFAULT 0,
                    "Ms2500" INTEGER NOT NULL DEFAULT 0,
                    "MsOver" INTEGER NOT NULL DEFAULT 0
                );
                """,
                """
                CREATE TABLE IF NOT EXISTS "RequestFailures" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_RequestFailures" PRIMARY KEY AUTOINCREMENT,
                    "At" TEXT NOT NULL,
                    "Route" TEXT NOT NULL,
                    "Status" INTEGER NOT NULL DEFAULT 0,
                    "PlayerId" INTEGER NULL,
                    "Error" TEXT NOT NULL DEFAULT ''
                );
                """,
                """
                CREATE TABLE IF NOT EXISTS "PlayerActivity" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerActivity" PRIMARY KEY AUTOINCREMENT,
                    "PlayerId" INTEGER NOT NULL,
                    "At" TEXT NOT NULL,
                    "Kind" TEXT NOT NULL,
                    "RefId" INTEGER NOT NULL DEFAULT 0,
                    "InstanceId" INTEGER NOT NULL DEFAULT 0,
                    "Amount" INTEGER NOT NULL DEFAULT 0,
                    "Detail" TEXT NOT NULL DEFAULT ''
                );
                """,
                """
                CREATE TABLE IF NOT EXISTS "PlayerNotes" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerNotes" PRIMARY KEY AUTOINCREMENT,
                    "PlayerId" INTEGER NOT NULL,
                    "AdminPlayerId" INTEGER NOT NULL,
                    "Text" TEXT NOT NULL,
                    "CreatedAt" TEXT NOT NULL
                );
                """,
            };
        // Same names as the EF model, so whichever ran first, the other finds them.
        var indexes = new[]
        {
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ServerSamples_At"" ON ""ServerSamples"" (""At"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_RequestMetrics_At"" ON ""RequestMetrics"" (""At"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_RequestFailures_At"" ON ""RequestFailures"" (""At"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_RequestFailures_Route_At"" ON ""RequestFailures"" (""Route"", ""At"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_PlayerActivity_PlayerId_At"" ON ""PlayerActivity"" (""PlayerId"", ""At"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_PlayerActivity_InstanceId"" ON ""PlayerActivity"" (""InstanceId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_PlayerActivity_At"" ON ""PlayerActivity"" (""At"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_PlayerNotes_PlayerId"" ON ""PlayerNotes"" (""PlayerId"");",
        };
        foreach (var sql in tables.Concat(indexes))
            await db.Database.ExecuteSqlRawAsync(sql);
    }

    /// <summary>Where players are in Plex titles.</summary>
    private static async Task EnsurePlexTablesAsync(DorkNetDbContext db)
    {
        var statements = new[]
        {
            db.Database.IsNpgsql()
                ? """
                  CREATE TABLE IF NOT EXISTS "PlexProgress" (
                      "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                      "PlayerId" bigint NOT NULL,
                      "Title" bigint NOT NULL,
                      "Show" bigint NULL,
                      "Position" integer NOT NULL DEFAULT 0,
                      "Watched" boolean NOT NULL DEFAULT false,
                      "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                  );
                  """
                : """
                  CREATE TABLE IF NOT EXISTS "PlexProgress" (
                      "Id" INTEGER NOT NULL CONSTRAINT "PK_PlexProgress" PRIMARY KEY AUTOINCREMENT,
                      "PlayerId" INTEGER NOT NULL,
                      "Title" INTEGER NOT NULL,
                      "Show" INTEGER NULL,
                      "Position" INTEGER NOT NULL DEFAULT 0,
                      "Watched" INTEGER NOT NULL DEFAULT 0,
                      "UpdatedAt" TEXT NOT NULL
                  );
                  """,
        };
        foreach (var sql in statements)
            await db.Database.ExecuteSqlRawAsync(sql);

        // The server's id came later. SQLite has no ADD COLUMN IF NOT EXISTS,
        // and doesn't get it from the migration either: those are only marked
        // as applied on a database that already exists.
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""PlexProgress"" ADD COLUMN IF NOT EXISTS ""Library"" character varying(128) NOT NULL DEFAULT '';");
        else if (await db.Database.SqlQueryRaw<int>(
                     @"SELECT COUNT(*) AS ""Value"" FROM pragma_table_info('PlexProgress') WHERE ""name"" = 'Library'").SingleAsync() == 0)
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""PlexProgress"" ADD COLUMN ""Library"" TEXT NOT NULL DEFAULT '';");

        statements =
        [
            @"DROP INDEX IF EXISTS ""IX_PlexProgress_PlayerId_Title"";",
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_PlexProgress_PlayerId_Library_Title"" ON ""PlexProgress"" (""PlayerId"", ""Library"", ""Title"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_PlexProgress_PlayerId_UpdatedAt"" ON ""PlexProgress"" (""PlayerId"", ""UpdatedAt"");",
            db.Database.IsNpgsql()
                ? """
                  CREATE TABLE IF NOT EXISTS "PlexAccount" (
                      "Id" integer NOT NULL CONSTRAINT "PK_PlexAccount" PRIMARY KEY,
                      "AccountId" character varying(128) NOT NULL,
                      "AccountName" character varying(128) NOT NULL,
                      "AccountToken" text NOT NULL,
                      "ServerId" character varying(128) NULL,
                      "ServerName" character varying(128) NULL,
                      "ServerUrl" character varying(512) NULL,
                      "ServerRelay" boolean NOT NULL DEFAULT false,
                      "ServerToken" text NULL,
                      "Libraries" text NULL,
                      "WatcherId" character varying(128) NULL,
                      "WatcherName" character varying(128) NULL,
                      "WatcherToken" text NULL,
                      "WatcherError" character varying(256) NULL,
                      "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                  );
                  """
                : """
                  CREATE TABLE IF NOT EXISTS "PlexAccount" (
                      "Id" INTEGER NOT NULL CONSTRAINT "PK_PlexAccount" PRIMARY KEY,
                      "AccountId" TEXT NOT NULL,
                      "AccountName" TEXT NOT NULL,
                      "AccountToken" TEXT NOT NULL,
                      "ServerId" TEXT NULL,
                      "ServerName" TEXT NULL,
                      "ServerUrl" TEXT NULL,
                      "ServerRelay" INTEGER NOT NULL DEFAULT 0,
                      "ServerToken" TEXT NULL,
                      "Libraries" TEXT NULL,
                      "WatcherId" TEXT NULL,
                      "WatcherName" TEXT NULL,
                      "WatcherToken" TEXT NULL,
                      "WatcherError" TEXT NULL,
                      "UpdatedAt" TEXT NOT NULL
                  );
                  """,
        ];
        foreach (var sql in statements)
            await db.Database.ExecuteSqlRawAsync(sql);
    }

    private static async Task EnsureSignupCodeTablesAsync(DorkNetDbContext db)
    {
        var pg = db.Database.IsNpgsql();
        var statements = pg
            ? new[]
            {
                """
                CREATE TABLE IF NOT EXISTS "SignupCodes" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "Code" text NOT NULL,
                    "Descriptor" text NOT NULL DEFAULT '',
                    "CreatedByPlayerId" bigint NOT NULL DEFAULT 0,
                    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
                    "ExpiresAt" timestamp with time zone NULL,
                    "RedeemedByPlayerId" bigint NULL,
                    "RedeemedAt" timestamp with time zone NULL,
                    "Revoked" boolean NOT NULL DEFAULT false
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_SignupCodes_Code"" ON ""SignupCodes"" (""Code"");",
                """
                CREATE TABLE IF NOT EXISTS "PendingDevices" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "DeviceId" text NOT NULL,
                    "Platform" integer NOT NULL DEFAULT 0,
                    "PlatformId" text NOT NULL DEFAULT '',
                    "LastIp" text NULL,
                    "FirstSeenAt" timestamp with time zone NOT NULL DEFAULT now(),
                    "LastSeenAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_PendingDevices_DeviceId"" ON ""PendingDevices"" (""DeviceId"");",
            }
            : new[]
            {
                """
                CREATE TABLE IF NOT EXISTS "SignupCodes" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_SignupCodes" PRIMARY KEY AUTOINCREMENT,
                    "Code" TEXT NOT NULL,
                    "Descriptor" TEXT NOT NULL DEFAULT '',
                    "CreatedByPlayerId" INTEGER NOT NULL DEFAULT 0,
                    "CreatedAt" TEXT NOT NULL,
                    "ExpiresAt" TEXT NULL,
                    "RedeemedByPlayerId" INTEGER NULL,
                    "RedeemedAt" TEXT NULL,
                    "Revoked" INTEGER NOT NULL DEFAULT 0
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_SignupCodes_Code"" ON ""SignupCodes"" (""Code"");",
                """
                CREATE TABLE IF NOT EXISTS "PendingDevices" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PendingDevices" PRIMARY KEY AUTOINCREMENT,
                    "DeviceId" TEXT NOT NULL,
                    "Platform" INTEGER NOT NULL DEFAULT 0,
                    "PlatformId" TEXT NOT NULL DEFAULT '',
                    "LastIp" TEXT NULL,
                    "FirstSeenAt" TEXT NOT NULL,
                    "LastSeenAt" TEXT NOT NULL
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_PendingDevices_DeviceId"" ON ""PendingDevices"" (""DeviceId"");",
            };

        foreach (var sql in statements)
            await db.Database.ExecuteSqlRawAsync(sql);
    }

    /// <summary>Add post-Initial columns to the Rooms table. Like the other
    /// Ensure*Columns helpers, this exists because the Postgres path is
    /// EnsureCreated-only (no migration replay), so a new entity property
    /// won't appear on an existing DB without an idempotent ALTER.</summary>
    private static async Task EnsureRoomColumnsAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""MaxCapacity"" integer NOT NULL DEFAULT 8;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""IsStudioRoom"" boolean NOT NULL DEFAULT false;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""IsRoomLinkedToRecRoomStudio"" boolean NOT NULL DEFAULT false;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""StudioSessionId"" character varying(128) NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""AllowNewUsers"" boolean NOT NULL DEFAULT true;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""MinLevel"" integer NOT NULL DEFAULT 0;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""MaxPlayerCalculationMode"" integer NOT NULL DEFAULT 0;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""LoadScreensJson"" character varying(4096) NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""PromoImagesJson"" character varying(4096) NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""PromoExternalContentJson"" character varying(4096) NOT NULL DEFAULT '';");
            return;
        }

        try
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS; ignore the duplicate-
            // column error when it already exists.
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN ""MaxCapacity"" INTEGER NOT NULL DEFAULT 8;");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN ""IsStudioRoom"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN ""IsRoomLinkedToRecRoomStudio"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN ""StudioSessionId"" TEXT NOT NULL DEFAULT '';");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN ""AllowNewUsers"" INTEGER NOT NULL DEFAULT 1;");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN ""MinLevel"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN ""MaxPlayerCalculationMode"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN ""LoadScreensJson"" TEXT NOT NULL DEFAULT '';");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN ""PromoImagesJson"" TEXT NOT NULL DEFAULT '';");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Rooms"" ADD COLUMN ""PromoExternalContentJson"" TEXT NOT NULL DEFAULT '';");
        }
        catch { }
    }

    /// <summary>Add the 2023-client avatar columns (OutfitSelectionsV2 +
    /// CustomAvatarItemsJson on Avatars) — post-Initial, so existing DBs
    /// need an idempotent ALTER on both providers.</summary>
    private static async Task EnsureAvatarColumnsAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Avatars"" ADD COLUMN IF NOT EXISTS ""OutfitSelectionsV2"" character varying(8192) NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Avatars"" ADD COLUMN IF NOT EXISTS ""CustomAvatarItemsJson"" text NOT NULL DEFAULT '[]';");
            return;
        }

        try
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS; ignore the duplicate-
            // column error when it already exists.
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Avatars"" ADD COLUMN ""OutfitSelectionsV2"" TEXT NOT NULL DEFAULT '';");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Avatars"" ADD COLUMN ""CustomAvatarItemsJson"" TEXT NOT NULL DEFAULT '[]';");
        }
        catch { }
    }

    private static async Task EnsureInventionColumnsAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Inventions"" ADD COLUMN IF NOT EXISTS ""Price"" integer NOT NULL DEFAULT 0;");
            return;
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""Inventions"" ADD COLUMN ""Price"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch { }
    }

    /// <summary>Post-Initial columns on GameRewardSelections for the real
    /// item-reward flow (offered store-item ids + granted marker).</summary>
    private static async Task EnsureGameRewardColumnsAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var col in new[] { "Offer1ItemId", "Offer2ItemId", "Offer3ItemId", "GrantedItemId" })
                await db.Database.ExecuteSqlRawAsync(
                    $@"ALTER TABLE ""GameRewardSelections"" ADD COLUMN IF NOT EXISTS ""{col}"" bigint NOT NULL DEFAULT 0;");
            return;
        }

        foreach (var col in new[] { "Offer1ItemId", "Offer2ItemId", "Offer3ItemId", "GrantedItemId" })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    $@"ALTER TABLE ""GameRewardSelections"" ADD COLUMN ""{col}"" INTEGER NOT NULL DEFAULT 0;");
            }
            catch { }
        }
    }

    /// <summary>Post-Initial columns on GiftPackages: the exact store item a
    /// quest-reward chest grants on consume, and the id that keeps an admin's
    /// gift from being sent twice.</summary>
    private static async Task EnsureGiftPackageColumnsAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""GiftPackages"" ADD COLUMN IF NOT EXISTS ""SourceStoreItemId"" bigint NOT NULL DEFAULT 0;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""GiftPackages"" ADD COLUMN IF NOT EXISTS ""RequestId"" uuid NULL;");
            await db.Database.ExecuteSqlRawAsync(
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_GiftPackages_RecipientPlayerId_RequestId"" ON ""GiftPackages"" (""RecipientPlayerId"", ""RequestId"");");
            // Some colours have a full id of 147 characters.
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""GiftPackages"" ALTER COLUMN ""AvatarItemDescOrHairDyeDesc"" TYPE character varying(256);");
            return;
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""GiftPackages"" ADD COLUMN ""SourceStoreItemId"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""GiftPackages"" ADD COLUMN ""RequestId"" TEXT NULL;");
        }
        catch { }
        await db.Database.ExecuteSqlRawAsync(
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_GiftPackages_RecipientPlayerId_RequestId"" ON ""GiftPackages"" (""RecipientPlayerId"", ""RequestId"");");
    }

    private static async Task EnsureRoomSceneColumnsAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""RoomScenes"" ADD COLUMN IF NOT EXISTS ""StudioSubRoomDataSaveId"" bigint NULL;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""RoomScenes"" ADD COLUMN IF NOT EXISTS ""StudioUnityAssetId"" character varying(64) NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""RoomScenes"" ADD COLUMN IF NOT EXISTS ""StudioAssetBundleNamesCsv"" character varying(4096) NOT NULL DEFAULT '';");
            return;
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""RoomScenes"" ADD COLUMN ""StudioSubRoomDataSaveId"" INTEGER NULL;");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""RoomScenes"" ADD COLUMN ""StudioUnityAssetId"" TEXT NOT NULL DEFAULT '';");
        }
        catch { }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""RoomScenes"" ADD COLUMN ""StudioAssetBundleNamesCsv"" TEXT NOT NULL DEFAULT '';");
        }
        catch { }
    }

    private static async Task EnsureServerSettingsColumnsAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""PlayMenuTagsJson"" text NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""RecCenterDoorsJson"" text NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""DiscoveredGameConfigsJson"" text NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""GlobalFriendsEnabled"" boolean NOT NULL DEFAULT false;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""ProfanityFilterDisabled"" boolean NOT NULL DEFAULT false;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""CharadesSlotBindingsJson"" text NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""AllAvatarItemsOwned"" boolean NOT NULL DEFAULT false;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""BaseRoomNamesJson"" text NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""RoomBlobVersionClampDisabled"" boolean NOT NULL DEFAULT false;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""YouTubeDisabled"" boolean NOT NULL DEFAULT false;");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""CircuitsV2LimitsJson"" text NOT NULL DEFAULT '';");
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN IF NOT EXISTS ""SplitTestsJson"" text NOT NULL DEFAULT '';");
            return;
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""PlayMenuTagsJson"" TEXT NOT NULL DEFAULT '';");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""RecCenterDoorsJson"" TEXT NOT NULL DEFAULT '';");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""DiscoveredGameConfigsJson"" TEXT NOT NULL DEFAULT '';");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""GlobalFriendsEnabled"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""ProfanityFilterDisabled"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""CharadesSlotBindingsJson"" TEXT NOT NULL DEFAULT '';");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""AllAvatarItemsOwned"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""BaseRoomNamesJson"" TEXT NOT NULL DEFAULT '';");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""RoomBlobVersionClampDisabled"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""YouTubeDisabled"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""CircuitsV2LimitsJson"" TEXT NOT NULL DEFAULT '';");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""ServerSettings"" ADD COLUMN ""SplitTestsJson"" TEXT NOT NULL DEFAULT '';");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. If it already exists,
            // ignore the duplicate-column error; any other schema problem
            // will surface when EF reads ServerSettings.
        }
    }

    private static async Task EnsureInventorySchemaAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""PlayerInventory"" ALTER COLUMN ""ItemSlug"" TYPE character varying(128);
                  ALTER TABLE ""PlayerInventory"" ADD COLUMN IF NOT EXISTS ""Bottle"" integer NOT NULL DEFAULT 0;
                  CREATE UNIQUE INDEX IF NOT EXISTS ""IX_PlayerInventory_PlayerId_ItemSlug_Bottle"" ON ""PlayerInventory"" (""PlayerId"", ""ItemSlug"", ""Bottle"");
                  DROP INDEX IF EXISTS ""IX_PlayerInventory_PlayerId_ItemSlug"";");
            return;
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(@"ALTER TABLE ""PlayerInventory"" ADD COLUMN ""Bottle"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch { } // already there
        await db.Database.ExecuteSqlRawAsync(@"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_PlayerInventory_PlayerId_ItemSlug_Bottle"" ON ""PlayerInventory"" (""PlayerId"", ""ItemSlug"", ""Bottle"");");
        await db.Database.ExecuteSqlRawAsync(@"DROP INDEX IF EXISTS ""IX_PlayerInventory_PlayerId_ItemSlug"";");
    }

    private static async Task EnsureLeaderboardSchemaAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""LeaderboardStats"" ADD COLUMN IF NOT EXISTS ""RoomId"" bigint NOT NULL DEFAULT 0;");
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE "LeaderboardStats"
                SET "RoomId" = COALESCE((
                    SELECT "RoomId"
                    FROM "LeaderboardChannelMeta"
                    WHERE "LeaderboardChannelMeta"."Channel" = "LeaderboardStats"."StatChannel"
                    LIMIT 1
                ), 0)
                WHERE "RoomId" = 0;
                """);
            await db.Database.ExecuteSqlRawAsync(
                @"DROP INDEX IF EXISTS ""IX_LeaderboardStats_PlayerId_StatChannel"";");
            await db.Database.ExecuteSqlRawAsync(
                @"DROP INDEX IF EXISTS ""IX_LeaderboardStats_StatChannel_Value"";");
            await db.Database.ExecuteSqlRawAsync(
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_LeaderboardStats_RoomId_PlayerId_StatChannel""
                  ON ""LeaderboardStats"" (""RoomId"", ""PlayerId"", ""StatChannel"");");
            await db.Database.ExecuteSqlRawAsync(
                @"CREATE INDEX IF NOT EXISTS ""IX_LeaderboardStats_RoomId_StatChannel_Value""
                  ON ""LeaderboardStats"" (""RoomId"", ""StatChannel"", ""Value"");");

            await db.Database.ExecuteSqlRawAsync(
                """
                DO $$
                DECLARE
                    pk_cols text[];
                    pk record;
                BEGIN
                    FOR pk IN
                        SELECT c.conname, array_agg(a.attname::text ORDER BY x.ordinality) AS cols
                        FROM pg_constraint c
                        JOIN unnest(c.conkey) WITH ORDINALITY AS x(attnum, ordinality) ON true
                        JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = x.attnum
                        WHERE c.conrelid = '"LeaderboardChannelMeta"'::regclass
                          AND c.contype = 'p'
                        GROUP BY c.conname
                    LOOP
                        IF pk.cols IS DISTINCT FROM ARRAY['RoomId', 'Channel'] THEN
                            EXECUTE format('ALTER TABLE %I DROP CONSTRAINT %I', 'LeaderboardChannelMeta', pk.conname);
                        END IF;
                    END LOOP;

                    SELECT array_agg(a.attname::text ORDER BY x.ordinality)
                    INTO pk_cols
                    FROM pg_constraint c
                    JOIN unnest(c.conkey) WITH ORDINALITY AS x(attnum, ordinality) ON true
                    JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = x.attnum
                    WHERE c.conrelid = '"LeaderboardChannelMeta"'::regclass
                      AND c.contype = 'p';

                    IF pk_cols IS DISTINCT FROM ARRAY['RoomId', 'Channel'] THEN
                        ALTER TABLE "LeaderboardChannelMeta"
                        ADD CONSTRAINT "PK_LeaderboardChannelMeta" PRIMARY KEY ("RoomId", "Channel");
                    END IF;
                END $$;
                """);
            return;
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"ALTER TABLE ""LeaderboardStats"" ADD COLUMN ""RoomId"" INTEGER NOT NULL DEFAULT 0;");
        }
        catch
        {
            // SQLite has no ADD COLUMN IF NOT EXISTS. Ignore duplicate
            // column errors; later queries verify the resulting shape.
        }

        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "LeaderboardStats"
            SET "RoomId" = COALESCE((
                SELECT "RoomId"
                FROM "LeaderboardChannelMeta"
                WHERE "LeaderboardChannelMeta"."Channel" = "LeaderboardStats"."StatChannel"
                LIMIT 1
            ), 0)
            WHERE "RoomId" = 0;
            """);
        await db.Database.ExecuteSqlRawAsync(
            @"DROP INDEX IF EXISTS ""IX_LeaderboardStats_PlayerId_StatChannel"";");
        await db.Database.ExecuteSqlRawAsync(
            @"DROP INDEX IF EXISTS ""IX_LeaderboardStats_StatChannel_Value"";");
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "__LeaderboardChannelMeta_new" (
                "RoomId" INTEGER NOT NULL,
                "Channel" INTEGER NOT NULL,
                "Name" TEXT NOT NULL,
                "LowerIsBetter" INTEGER NOT NULL,
                "ValueFormat" TEXT NOT NULL,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL,
                CONSTRAINT "PK_LeaderboardChannelMeta" PRIMARY KEY ("RoomId", "Channel")
            );
            """);
        await db.Database.ExecuteSqlRawAsync(@"DELETE FROM ""__LeaderboardChannelMeta_new"";");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT OR REPLACE INTO "__LeaderboardChannelMeta_new"
                ("RoomId", "Channel", "Name", "LowerIsBetter", "ValueFormat", "CreatedAt", "UpdatedAt")
            SELECT "RoomId", "Channel", "Name", "LowerIsBetter", "ValueFormat", "CreatedAt", "UpdatedAt"
            FROM "LeaderboardChannelMeta";
            """);
        await db.Database.ExecuteSqlRawAsync(@"DROP TABLE ""LeaderboardChannelMeta"";");
        await db.Database.ExecuteSqlRawAsync(
            @"ALTER TABLE ""__LeaderboardChannelMeta_new"" RENAME TO ""LeaderboardChannelMeta"";");
        await db.Database.ExecuteSqlRawAsync(
            @"CREATE INDEX IF NOT EXISTS ""IX_LeaderboardChannelMeta_RoomId"" ON ""LeaderboardChannelMeta"" (""RoomId"");");
        await db.Database.ExecuteSqlRawAsync(
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_LeaderboardStats_RoomId_PlayerId_StatChannel"" ON ""LeaderboardStats"" (""RoomId"", ""PlayerId"", ""StatChannel"");");
        await db.Database.ExecuteSqlRawAsync(
            @"CREATE INDEX IF NOT EXISTS ""IX_LeaderboardStats_RoomId_StatChannel_Value"" ON ""LeaderboardStats"" (""RoomId"", ""StatChannel"", ""Value"");");
    }

    /// <summary>Idempotently create the CharadesWordLists table on both
    /// providers. Post-dates the consolidated Initial migration (same
    /// rationale as <see cref="EnsureSignupCodeTablesAsync"/>): Postgres
    /// is EnsureCreated-only and the SQLite Initial migration doesn't
    /// include it, so we create it here with CREATE TABLE IF NOT EXISTS
    /// (a no-op on a fresh DB where EnsureCreated/convention already
    /// built it).</summary>
    private static async Task EnsureCharadesWordListTableAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        var pg = provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase);
        var sql = pg
            ? """
              CREATE TABLE IF NOT EXISTS "CharadesWordLists" (
                  "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                  "Name" text NOT NULL DEFAULT '',
                  "WordsJson" text NOT NULL DEFAULT '[]',
                  "IsBuiltIn" boolean NOT NULL DEFAULT false,
                  "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
                  "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
              );
              """
            : """
              CREATE TABLE IF NOT EXISTS "CharadesWordLists" (
                  "Id" INTEGER NOT NULL CONSTRAINT "PK_CharadesWordLists" PRIMARY KEY AUTOINCREMENT,
                  "Name" TEXT NOT NULL DEFAULT '',
                  "WordsJson" TEXT NOT NULL DEFAULT '[]',
                  "IsBuiltIn" INTEGER NOT NULL DEFAULT 0,
                  "CreatedAt" TEXT NOT NULL,
                  "UpdatedAt" TEXT NOT NULL
              );
              """;
        await db.Database.ExecuteSqlRawAsync(sql);
    }


    /// <summary>Schema introduced by the 2023-client wire-contract work:
    /// playlist settings the client can actually set, a host-chosen room code,
    /// per-role club permissions, the club image gallery, per-message chat
    /// moderation state, and QA comments on test cases.
    ///
    /// This exists for the same reason as the other Ensure* helpers, and the
    /// reason is worth stating plainly because forgetting it is a live outage:
    /// the Postgres path is EnsureCreated-only and never replays migrations, so
    /// an EF migration alone adds nothing to an existing database. A handler
    /// that selects one of these columns then fails with "column does not
    /// exist" on every request — which is exactly how club home, matchmake/dorm
    /// and the presence heartbeat all started returning 500 at once.
    ///
    /// Every statement is idempotent, so this is safe to run on a fresh
    /// database (where EnsureCreated already built everything) and on one that
    /// predates the change.</summary>
    private static async Task EnsureClient2023WireColumnsAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            var statements = new[]
            {
                @"ALTER TABLE ""Playlists"" ADD COLUMN IF NOT EXISTS ""Accessibility"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""Playlists"" ADD COLUMN IF NOT EXISTS ""SupportsLevelVoting"" boolean NOT NULL DEFAULT false;",
                @"ALTER TABLE ""Playlists"" ADD COLUMN IF NOT EXISTS ""SupportsJuniors"" boolean NOT NULL DEFAULT true;",
                @"ALTER TABLE ""Playlists"" ADD COLUMN IF NOT EXISTS ""SupportsScreens"" boolean NOT NULL DEFAULT true;",
                @"ALTER TABLE ""Playlists"" ADD COLUMN IF NOT EXISTS ""SupportsTeleportVR"" boolean NOT NULL DEFAULT true;",
                @"ALTER TABLE ""Playlists"" ADD COLUMN IF NOT EXISTS ""SupportsWalkVR"" boolean NOT NULL DEFAULT true;",
                @"ALTER TABLE ""Playlists"" ADD COLUMN IF NOT EXISTS ""WarningMask"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""Playlists"" ADD COLUMN IF NOT EXISTS ""CustomWarning"" character varying(512) NOT NULL DEFAULT '';",
                @"ALTER TABLE ""PrivateInstances"" ADD COLUMN IF NOT EXISTS ""RoomCode"" character varying(16) NOT NULL DEFAULT '';",
                @"ALTER TABLE ""Clubs"" ADD COLUMN IF NOT EXISTS ""MinLevel"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""Clubs"" ADD COLUMN IF NOT EXISTS ""ClubChatEnabled"" boolean NOT NULL DEFAULT true;",
                @"ALTER TABLE ""ChatMessages"" ADD COLUMN IF NOT EXISTS ""ModerationState"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""TestCases"" ADD COLUMN IF NOT EXISTS ""CommentsJson"" text NOT NULL DEFAULT '[]';",
                // 2023 profile edits (PUT account/me/{emoji,bannerimage,personalpronouns,identityflags}).
                @"ALTER TABLE ""Players"" ADD COLUMN IF NOT EXISTS ""DisplayEmoji"" character varying(32) NOT NULL DEFAULT '';",
                @"ALTER TABLE ""Players"" ADD COLUMN IF NOT EXISTS ""BannerImageName"" character varying(256) NULL;",
                @"ALTER TABLE ""Players"" ADD COLUMN IF NOT EXISTS ""PersonalPronouns"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""Players"" ADD COLUMN IF NOT EXISTS ""IdentityFlags"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""Players"" ADD COLUMN IF NOT EXISTS ""CanUsePlex"" boolean NOT NULL DEFAULT false;",
                @"ALTER TABLE ""Players"" ADD COLUMN IF NOT EXISTS ""RequirePassword"" boolean NOT NULL DEFAULT false;",
                @"ALTER TABLE ""Players"" ADD COLUMN IF NOT EXISTS ""DeletionRequestedAt"" timestamp with time zone NULL;",
                @"ALTER TABLE ""PlayerDevices"" ADD COLUMN IF NOT EXISTS ""PlatformId"" character varying(128) NOT NULL DEFAULT '';",
                @"ALTER TABLE ""Players"" ADD COLUMN IF NOT EXISTS ""BannedAt"" timestamp with time zone NULL;",
                @"ALTER TABLE ""Players"" ADD COLUMN IF NOT EXISTS ""BanReason"" character varying(1000) NULL;",
                @"ALTER TABLE ""Players"" ADD COLUMN IF NOT EXISTS ""BanCategory"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""Photos"" ADD COLUMN IF NOT EXISTS ""SavedImageType"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""ClubAnnouncements"" ADD COLUMN IF NOT EXISTS ""Meta"" character varying(2000) NOT NULL DEFAULT '';",
                // Fields the client sends that had nowhere to go.
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""DisableRoomComments"" boolean NOT NULL DEFAULT false;",
                @"ALTER TABLE ""Rooms"" ADD COLUMN IF NOT EXISTS ""EncryptVoiceChat"" boolean NOT NULL DEFAULT false;",
                @"ALTER TABLE ""RoomScenes"" ADD COLUMN IF NOT EXISTS ""Accessibility"" integer NULL;",
                @"ALTER TABLE ""RoomKeys"" ADD COLUMN IF NOT EXISTS ""PurchaseCurrencyId"" uuid NULL;",
                @"ALTER TABLE ""RoomKeys"" ADD COLUMN IF NOT EXISTS ""ImageName"" character varying(256) NOT NULL DEFAULT '';",
                @"ALTER TABLE ""RoomCurrencyPurchaseOffers"" ADD COLUMN IF NOT EXISTS ""Order"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""PushTokens"" ADD COLUMN IF NOT EXISTS ""AppBundleId"" character varying(128) NOT NULL DEFAULT '';",
                @"ALTER TABLE ""PushTokens"" ADD COLUMN IF NOT EXISTS ""UtcOffsetMinutes"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""PushTokens"" ADD COLUMN IF NOT EXISTS ""RegionCode"" character varying(16) NOT NULL DEFAULT '';",
                @"ALTER TABLE ""ChatMessages"" ADD COLUMN IF NOT EXISTS ""Type"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""ChatMessages"" ADD COLUMN IF NOT EXISTS ""Version"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""PlayerEvents"" ADD COLUMN IF NOT EXISTS ""SubRoomId"" bigint NULL;",
                @"ALTER TABLE ""PlayerEvents"" ADD COLUMN IF NOT EXISTS ""ClubId"" bigint NULL;",
                @"ALTER TABLE ""PlayerEvents"" ADD COLUMN IF NOT EXISTS ""ImageName"" character varying(128) NOT NULL DEFAULT '';",
                @"ALTER TABLE ""PlayerEvents"" ADD COLUMN IF NOT EXISTS ""Accessibility"" integer NOT NULL DEFAULT 1;",
                @"ALTER TABLE ""ObjectiveProgress"" ADD COLUMN IF NOT EXISTS ""Progress"" real NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""PlayerEvents"" ADD COLUMN IF NOT EXISTS ""IsMultiInstance"" boolean NOT NULL DEFAULT false;",
                @"ALTER TABLE ""PlayerEvents"" ADD COLUMN IF NOT EXISTS ""SupportMultiInstanceRoomChat"" boolean NOT NULL DEFAULT false;",
                @"ALTER TABLE ""PlayerEvents"" ADD COLUMN IF NOT EXISTS ""DefaultBroadcastPermissions"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""PlayerEvents"" ADD COLUMN IF NOT EXISTS ""CanRequestBroadcastPermissions"" integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ""PlayerEvents"" ADD COLUMN IF NOT EXISTS ""BroadcastingRoomInstanceId"" bigint NULL;",
                @"ALTER TABLE ""PlayerEvents"" ADD COLUMN IF NOT EXISTS ""TagsCsv"" character varying(512) NOT NULL DEFAULT '';",
                @"ALTER TABLE ""Messages"" ADD COLUMN IF NOT EXISTS ""PlayerEventId"" bigint NULL;",
                @"CREATE INDEX IF NOT EXISTS ""IX_PlayerEvents_ClubId"" ON ""PlayerEvents"" (""ClubId"");",
                // The old one had no invention in it: one invention cheered, and no other could be.
                @"DROP INDEX IF EXISTS ""IX_Cheers_FromPlayerId_TargetPlayerId_TargetRoomId_TargetPhoto~"";",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_Cheers_OncePerTarget"" ON ""Cheers"" (""FromPlayerId"", ""TargetPlayerId"", ""TargetRoomId"", ""TargetPhotoId"", ""TargetInventionId"", ""Type"");",
                @"ALTER TABLE ""Inventions"" ADD COLUMN IF NOT EXISTS ""Accessibility"" integer NULL;",
                @"ALTER TABLE ""ClubMemberships"" ADD COLUMN IF NOT EXISTS ""InvitedByPlayerId"" bigint NULL;",
                @"ALTER TABLE ""RoomDataBlobs"" ADD COLUMN IF NOT EXISTS ""Description"" character varying(512) NOT NULL DEFAULT '';",
                @"ALTER TABLE ""RoomDataBlobs"" ADD COLUMN IF NOT EXISTS ""PersistenceVersion"" integer NULL;",
                @"ALTER TABLE ""RoomDataBlobs"" ADD COLUMN IF NOT EXISTS ""UnityAssetId"" character varying(64) NOT NULL DEFAULT '';",
                """
                CREATE TABLE IF NOT EXISTS "InventionUsages" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "InventionId" bigint NOT NULL,
                    "RoomId" bigint NOT NULL,
                    "PlayerId" bigint NOT NULL,
                    "Count" integer NOT NULL DEFAULT 0,
                    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_InventionUsages_InventionId_PlayerId_RoomId"" ON ""InventionUsages"" (""InventionId"", ""PlayerId"", ""RoomId"");",
                """
                CREATE TABLE IF NOT EXISTS "KickVotes" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "RoomInstanceId" bigint NOT NULL,
                    "TargetPlayerId" bigint NOT NULL,
                    "VoterPlayerId" bigint NOT NULL,
                    "Response" boolean NOT NULL,
                    "StartedByPlayerId" bigint NOT NULL,
                    "Reason" character varying(256) NOT NULL DEFAULT '',
                    "StartedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_KickVotes_RoomInstanceId_TargetPlayerId_VoterPlayerId"" ON ""KickVotes"" (""RoomInstanceId"", ""TargetPlayerId"", ""VoterPlayerId"");",
                """
                CREATE TABLE IF NOT EXISTS "ClubRolePermissions" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "ClubId" bigint NOT NULL,
                    "MembershipType" integer NOT NULL,
                    "EditDetails" boolean NOT NULL DEFAULT false,
                    "ApproveMember" boolean NOT NULL DEFAULT false,
                    "CreateEvent" boolean NOT NULL DEFAULT false,
                    "PostAnnouncement" boolean NOT NULL DEFAULT false,
                    "EditPermissionSettings" boolean NOT NULL DEFAULT false,
                    "BanUnban" boolean NOT NULL DEFAULT false,
                    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ClubRolePermissions_ClubId_MembershipType"" ON ""ClubRolePermissions"" (""ClubId"", ""MembershipType"");",
                """
                CREATE TABLE IF NOT EXISTS "ClubAdditionalImages" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "ClubId" bigint NOT NULL,
                    "Slot" integer NOT NULL,
                    "ImageName" character varying(256) NOT NULL DEFAULT '',
                    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ClubAdditionalImages_ClubId_Slot"" ON ""ClubAdditionalImages"" (""ClubId"", ""Slot"");",
                // 2023 sub-room role-permission matrix
                // (PUT rooms/{id}/subrooms/{sub}/permissions → photon_access_token).
                """
                CREATE TABLE IF NOT EXISTS "RoomRolePermissions" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "RoomId" bigint NOT NULL,
                    "SubRoomId" bigint NOT NULL,
                    "Role" integer NOT NULL,
                    "Permission" character varying(128) NOT NULL DEFAULT '',
                    "Type" integer NOT NULL DEFAULT 0,
                    "Override" boolean NOT NULL DEFAULT false,
                    "Value" character varying(4096) NOT NULL DEFAULT '',
                    "UpdatedByPlayerId" bigint NOT NULL DEFAULT 0,
                    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomRolePermissions_RoomId_SubRoomId_Role_Permission"" ON ""RoomRolePermissions"" (""RoomId"", ""SubRoomId"", ""Role"", ""Permission"");",
            };
            foreach (var sql in statements)
                await db.Database.ExecuteSqlRawAsync(sql);
            return;
        }

        // SQLite gets these from Database.Migrate(), but a database that was
        // baselined past the migration (BaselineExistingSchemaIfNeeded) would
        // skip them, so add the same columns defensively. SQLite has no
        // ADD COLUMN IF NOT EXISTS; the duplicate-column error is the success
        // case on a database that already has them.
        var sqlite = new[]
        {
            @"ALTER TABLE ""Playlists"" ADD COLUMN ""Accessibility"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""Playlists"" ADD COLUMN ""SupportsLevelVoting"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""Playlists"" ADD COLUMN ""SupportsJuniors"" INTEGER NOT NULL DEFAULT 1;",
            @"ALTER TABLE ""Playlists"" ADD COLUMN ""SupportsScreens"" INTEGER NOT NULL DEFAULT 1;",
            @"ALTER TABLE ""Playlists"" ADD COLUMN ""SupportsTeleportVR"" INTEGER NOT NULL DEFAULT 1;",
            @"ALTER TABLE ""Playlists"" ADD COLUMN ""SupportsWalkVR"" INTEGER NOT NULL DEFAULT 1;",
            @"ALTER TABLE ""Playlists"" ADD COLUMN ""WarningMask"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""Playlists"" ADD COLUMN ""CustomWarning"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""PrivateInstances"" ADD COLUMN ""RoomCode"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""Clubs"" ADD COLUMN ""MinLevel"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""Clubs"" ADD COLUMN ""ClubChatEnabled"" INTEGER NOT NULL DEFAULT 1;",
            @"ALTER TABLE ""ChatMessages"" ADD COLUMN ""ModerationState"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""TestCases"" ADD COLUMN ""CommentsJson"" TEXT NOT NULL DEFAULT '[]';",
            // Repair rows created while the ClubPermissionsGalleryAndModeration
            // migration carried defaultValue: "" — the empty string is not
            // valid JSON and made the comment reader throw. Idempotent: ''
            // is never a legitimate value for this column.
            @"UPDATE ""TestCases"" SET ""CommentsJson"" = '[]' WHERE ""CommentsJson"" = '';",
            @"ALTER TABLE ""Players"" ADD COLUMN ""DisplayEmoji"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""Players"" ADD COLUMN ""BannerImageName"" TEXT NULL;",
            @"ALTER TABLE ""Players"" ADD COLUMN ""PersonalPronouns"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""Players"" ADD COLUMN ""IdentityFlags"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""Players"" ADD COLUMN ""CanUsePlex"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""Players"" ADD COLUMN ""RequirePassword"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""Players"" ADD COLUMN ""DeletionRequestedAt"" TEXT NULL;",
            @"ALTER TABLE ""PlayerDevices"" ADD COLUMN ""PlatformId"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""Players"" ADD COLUMN ""BannedAt"" TEXT NULL;",
            @"ALTER TABLE ""Players"" ADD COLUMN ""BanReason"" TEXT NULL;",
            @"ALTER TABLE ""Players"" ADD COLUMN ""BanCategory"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""Photos"" ADD COLUMN ""SavedImageType"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""ClubAnnouncements"" ADD COLUMN ""Meta"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""Rooms"" ADD COLUMN ""DisableRoomComments"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""Rooms"" ADD COLUMN ""EncryptVoiceChat"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""RoomScenes"" ADD COLUMN ""Accessibility"" INTEGER NULL;",
            @"ALTER TABLE ""RoomKeys"" ADD COLUMN ""PurchaseCurrencyId"" TEXT NULL;",
            @"ALTER TABLE ""RoomKeys"" ADD COLUMN ""ImageName"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""RoomCurrencyPurchaseOffers"" ADD COLUMN ""Order"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""PushTokens"" ADD COLUMN ""AppBundleId"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""PushTokens"" ADD COLUMN ""UtcOffsetMinutes"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""PushTokens"" ADD COLUMN ""RegionCode"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""ChatMessages"" ADD COLUMN ""Type"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""ChatMessages"" ADD COLUMN ""Version"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""PlayerEvents"" ADD COLUMN ""SubRoomId"" INTEGER NULL;",
            @"ALTER TABLE ""PlayerEvents"" ADD COLUMN ""ClubId"" INTEGER NULL;",
            @"ALTER TABLE ""PlayerEvents"" ADD COLUMN ""ImageName"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""PlayerEvents"" ADD COLUMN ""Accessibility"" INTEGER NOT NULL DEFAULT 1;",
            @"ALTER TABLE ""ObjectiveProgress"" ADD COLUMN ""Progress"" REAL NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""PlayerEvents"" ADD COLUMN ""IsMultiInstance"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""PlayerEvents"" ADD COLUMN ""SupportMultiInstanceRoomChat"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""PlayerEvents"" ADD COLUMN ""DefaultBroadcastPermissions"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""PlayerEvents"" ADD COLUMN ""CanRequestBroadcastPermissions"" INTEGER NOT NULL DEFAULT 0;",
            @"ALTER TABLE ""PlayerEvents"" ADD COLUMN ""BroadcastingRoomInstanceId"" INTEGER NULL;",
            @"ALTER TABLE ""PlayerEvents"" ADD COLUMN ""TagsCsv"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""Messages"" ADD COLUMN ""PlayerEventId"" INTEGER NULL;",
            @"CREATE INDEX IF NOT EXISTS ""IX_PlayerEvents_ClubId"" ON ""PlayerEvents"" (""ClubId"");",
            // The old one had no invention in it: one invention cheered, and no other could be.
            @"DROP INDEX IF EXISTS ""IX_Cheers_FromPlayerId_TargetPlayerId_TargetRoomId_TargetPhotoId_Type"";",
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_Cheers_OncePerTarget"" ON ""Cheers"" (""FromPlayerId"", ""TargetPlayerId"", ""TargetRoomId"", ""TargetPhotoId"", ""TargetInventionId"", ""Type"");",
            @"ALTER TABLE ""Inventions"" ADD COLUMN ""Accessibility"" INTEGER NULL;",
            @"ALTER TABLE ""ClubMemberships"" ADD COLUMN ""InvitedByPlayerId"" INTEGER NULL;",
            @"ALTER TABLE ""RoomDataBlobs"" ADD COLUMN ""Description"" TEXT NOT NULL DEFAULT '';",
            @"ALTER TABLE ""RoomDataBlobs"" ADD COLUMN ""PersistenceVersion"" INTEGER NULL;",
            @"ALTER TABLE ""RoomDataBlobs"" ADD COLUMN ""UnityAssetId"" TEXT NOT NULL DEFAULT '';",
            """
            CREATE TABLE IF NOT EXISTS "InventionUsages" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_InventionUsages" PRIMARY KEY AUTOINCREMENT,
                "InventionId" INTEGER NOT NULL,
                "RoomId" INTEGER NOT NULL,
                "PlayerId" INTEGER NOT NULL,
                "Count" INTEGER NOT NULL DEFAULT 0,
                "UpdatedAt" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_InventionUsages_InventionId_PlayerId_RoomId"" ON ""InventionUsages"" (""InventionId"", ""PlayerId"", ""RoomId"");",
        };
        foreach (var sql in sqlite)
        {
            // Only the duplicate-column error is expected (the column already
            // exists via Migrate() or a previous boot). Anything else — locked
            // database, missing table, malformed schema — must fail startup
            // here rather than as a 500 on the first endpoint that needs the
            // column.
            try { await db.Database.ExecuteSqlRawAsync(sql); }
            catch (Exception ex) when (
                ex.Message.Contains("duplicate column name", StringComparison.OrdinalIgnoreCase))
            {
            }
        }

        var sqliteTables = new[]
        {
            """
            CREATE TABLE IF NOT EXISTS "ClubRolePermissions" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ClubRolePermissions" PRIMARY KEY AUTOINCREMENT,
                "ClubId" INTEGER NOT NULL,
                "MembershipType" INTEGER NOT NULL,
                "EditDetails" INTEGER NOT NULL DEFAULT 0,
                "ApproveMember" INTEGER NOT NULL DEFAULT 0,
                "CreateEvent" INTEGER NOT NULL DEFAULT 0,
                "PostAnnouncement" INTEGER NOT NULL DEFAULT 0,
                "EditPermissionSettings" INTEGER NOT NULL DEFAULT 0,
                "BanUnban" INTEGER NOT NULL DEFAULT 0,
                "UpdatedAt" TEXT NOT NULL DEFAULT ''
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ClubRolePermissions_ClubId_MembershipType"" ON ""ClubRolePermissions"" (""ClubId"", ""MembershipType"");",
            """
            CREATE TABLE IF NOT EXISTS "ClubAdditionalImages" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ClubAdditionalImages" PRIMARY KEY AUTOINCREMENT,
                "ClubId" INTEGER NOT NULL,
                "Slot" INTEGER NOT NULL,
                "ImageName" TEXT NOT NULL DEFAULT '',
                "UpdatedAt" TEXT NOT NULL DEFAULT ''
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ClubAdditionalImages_ClubId_Slot"" ON ""ClubAdditionalImages"" (""ClubId"", ""Slot"");",
            """
            CREATE TABLE IF NOT EXISTS "KickVotes" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_KickVotes" PRIMARY KEY AUTOINCREMENT,
                "RoomInstanceId" INTEGER NOT NULL,
                "TargetPlayerId" INTEGER NOT NULL,
                "VoterPlayerId" INTEGER NOT NULL,
                "Response" INTEGER NOT NULL,
                "StartedByPlayerId" INTEGER NOT NULL,
                "Reason" TEXT NOT NULL DEFAULT '',
                "StartedAt" TEXT NOT NULL DEFAULT ''
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_KickVotes_RoomInstanceId_TargetPlayerId_VoterPlayerId"" ON ""KickVotes"" (""RoomInstanceId"", ""TargetPlayerId"", ""VoterPlayerId"");",
            """
            CREATE TABLE IF NOT EXISTS "RoomRolePermissions" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_RoomRolePermissions" PRIMARY KEY AUTOINCREMENT,
                "RoomId" INTEGER NOT NULL,
                "SubRoomId" INTEGER NOT NULL,
                "Role" INTEGER NOT NULL,
                "Permission" TEXT NOT NULL DEFAULT '',
                "Type" INTEGER NOT NULL DEFAULT 0,
                "Override" INTEGER NOT NULL DEFAULT 0,
                "Value" TEXT NOT NULL DEFAULT '',
                "UpdatedByPlayerId" INTEGER NOT NULL DEFAULT 0,
                "UpdatedAt" TEXT NOT NULL DEFAULT ''
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomRolePermissions_RoomId_SubRoomId_Role_Permission"" ON ""RoomRolePermissions"" (""RoomId"", ""SubRoomId"", ""Role"", ""Permission"");",
        };
        // CREATE ... IF NOT EXISTS is already idempotent; a failure here is a
        // real problem and must fail startup.
        foreach (var sql in sqliteTables)
        {
            await db.Database.ExecuteSqlRawAsync(sql);
        }
    }

    /// <summary>The picture the game takes of a saved outfit was kept without
    /// saying so. A player's album would show it among the photos.</summary>
    public static Task MarkOutfitPicturesAsync(DorkNetDbContext db) => db.Database.ExecuteSqlRawAsync(
        """
        UPDATE "Photos" SET "SavedImageType" = 2
        WHERE "SavedImageType" = 0 AND EXISTS (
            SELECT 1 FROM "Avatars" a
            WHERE a."PlayerId" = "Photos"."UploaderPlayerId" AND a."SavedOutfitsJson" LIKE '%' || "Photos"."BlobName" || '%');
        """);

    /// <summary>Friend requests used to stay among the messages after they were
    /// answered, and the game kept counting them as new.</summary>
    public static Task DropAnsweredFriendRequestsAsync(DorkNetDbContext db) => db.Messages
        .Where(m => m.Type == SystemNotificationService.MessageType.FriendInvite && !db.Relationships.Any(r =>
            r.RequesterId == m.SenderPlayerId && r.TargetId == m.RecipientPlayerId && r.Status == RelationshipStatus.PendingSent))
        .ExecuteDeleteAsync();

    private static async Task EnsureMarch2023TablesAsync(DorkNetDbContext db)
    {
        var provider = db.Database.ProviderName ?? string.Empty;
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            var statements = new[]
            {
                """
                CREATE TABLE IF NOT EXISTS "CustomAvatarItems" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PublicId" uuid NOT NULL,
                    "CreatorPlayerId" bigint NOT NULL,
                    "Name" character varying(128) NOT NULL,
                    "Description" character varying(1024) NOT NULL,
                    "Price" integer NOT NULL DEFAULT 100,
                    "ItemType" integer NOT NULL DEFAULT 0,
                    "BaseAvatarItemId" integer NOT NULL DEFAULT 0,
                    "Color" character varying(64) NOT NULL DEFAULT '',
                    "ImageName" character varying(256) NOT NULL DEFAULT '',
                    "AssetName" character varying(256) NOT NULL DEFAULT '',
                    "IsPublic" boolean NOT NULL DEFAULT false,
                    "IsFeatured" boolean NOT NULL DEFAULT false,
                    "CheerCount" bigint NOT NULL DEFAULT 0,
                    "PurchaseCount" bigint NOT NULL DEFAULT 0,
                    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
                    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_CustomAvatarItems_PublicId"" ON ""CustomAvatarItems"" (""PublicId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_CustomAvatarItems_CreatorPlayerId"" ON ""CustomAvatarItems"" (""CreatorPlayerId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_CustomAvatarItems_IsPublic"" ON ""CustomAvatarItems"" (""IsPublic"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_CustomAvatarItems_IsFeatured"" ON ""CustomAvatarItems"" (""IsFeatured"");",
                """
                CREATE TABLE IF NOT EXISTS "CustomAvatarItemOwnership" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PlayerId" bigint NOT NULL,
                    "CustomAvatarItemId" bigint NOT NULL,
                    "AcquiredAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_CustomAvatarItemOwnership_PlayerId_CustomAvatarItemId"" ON ""CustomAvatarItemOwnership"" (""PlayerId"", ""CustomAvatarItemId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_CustomAvatarItemOwnership_CustomAvatarItemId"" ON ""CustomAvatarItemOwnership"" (""CustomAvatarItemId"");",
                """
                CREATE TABLE IF NOT EXISTS "FreeGiftStock" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PlayerId" bigint NOT NULL,
                    "ItemSlug" character varying(128) NOT NULL,
                    "Quantity" integer NOT NULL DEFAULT 0,
                    "AddedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_FreeGiftStock_PlayerId_ItemSlug"" ON ""FreeGiftStock"" (""PlayerId"", ""ItemSlug"");",
                """
                CREATE TABLE IF NOT EXISTS "PlayerWarnings" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PlayerId" bigint NOT NULL,
                    "ModeratorId" bigint NOT NULL,
                    "ReportCategory" integer NOT NULL DEFAULT 0,
                    "DisplayReason" character varying(1000) NOT NULL DEFAULT '',
                    "ModeratorNote" character varying(1000) NOT NULL DEFAULT '',
                    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
                    "AcknowledgedAt" timestamp with time zone NULL
                );
                """,
                @"CREATE INDEX IF NOT EXISTS ""IX_PlayerWarnings_PlayerId"" ON ""PlayerWarnings"" (""PlayerId"");",
                """
                CREATE TABLE IF NOT EXISTS "ItemWishlists" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PlayerId" bigint NOT NULL,
                    "ItemKey" character varying(128) NOT NULL,
                    "ItemType" integer NOT NULL DEFAULT 0,
                    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ItemWishlists_PlayerId_ItemKey_ItemType"" ON ""ItemWishlists"" (""PlayerId"", ""ItemKey"", ""ItemType"");",
                """
                CREATE TABLE IF NOT EXISTS "Keepsakes" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PlayerId" bigint NOT NULL,
                    "Category" character varying(64) NOT NULL DEFAULT 'general',
                    "EventKey" character varying(128) NOT NULL DEFAULT '',
                    "Title" character varying(128) NOT NULL DEFAULT '',
                    "Description" character varying(1024) NOT NULL DEFAULT '',
                    "ImageName" character varying(256) NOT NULL DEFAULT '',
                    "EarnedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE INDEX IF NOT EXISTS ""IX_Keepsakes_PlayerId"" ON ""Keepsakes"" (""PlayerId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_Keepsakes_PlayerId_EventKey"" ON ""Keepsakes"" (""PlayerId"", ""EventKey"");",
                """
                CREATE TABLE IF NOT EXISTS "RoomCurrencies" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PublicId" uuid NOT NULL,
                    "RoomId" bigint NOT NULL,
                    "CreatorPlayerId" bigint NOT NULL,
                    "Name" character varying(64) NOT NULL DEFAULT '',
                    "Description" character varying(512) NOT NULL DEFAULT '',
                    "ImageName" character varying(256) NOT NULL DEFAULT '',
                    "DailyLimit" integer NOT NULL DEFAULT 0,
                    "IsDeleted" boolean NOT NULL DEFAULT false,
                    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
                    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomCurrencies_PublicId"" ON ""RoomCurrencies"" (""PublicId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_RoomCurrencies_RoomId"" ON ""RoomCurrencies"" (""RoomId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_RoomCurrencies_CreatorPlayerId"" ON ""RoomCurrencies"" (""CreatorPlayerId"");",
                """
                CREATE TABLE IF NOT EXISTS "RoomCurrencyBalances" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PlayerId" bigint NOT NULL,
                    "RoomCurrencyId" bigint NOT NULL,
                    "Balance" bigint NOT NULL DEFAULT 0,
                    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomCurrencyBalances_PlayerId_RoomCurrencyId"" ON ""RoomCurrencyBalances"" (""PlayerId"", ""RoomCurrencyId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_RoomCurrencyBalances_RoomCurrencyId"" ON ""RoomCurrencyBalances"" (""RoomCurrencyId"");",
                """
                CREATE TABLE IF NOT EXISTS "RoomCurrencyPurchaseOffers" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PublicId" uuid NOT NULL,
                    "RoomCurrencyId" bigint NOT NULL,
                    "Name" character varying(64) NOT NULL DEFAULT '',
                    "Amount" integer NOT NULL DEFAULT 0,
                    "Price" integer NOT NULL DEFAULT 0,
                    "CurrencyType" integer NOT NULL DEFAULT 2,
                    "IsDeleted" boolean NOT NULL DEFAULT false,
                    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
                    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomCurrencyPurchaseOffers_PublicId"" ON ""RoomCurrencyPurchaseOffers"" (""PublicId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_RoomCurrencyPurchaseOffers_RoomCurrencyId"" ON ""RoomCurrencyPurchaseOffers"" (""RoomCurrencyId"");",
                """
                CREATE TABLE IF NOT EXISTS "UgcPurchasables" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PublicId" uuid NOT NULL,
                    "RoomId" bigint NOT NULL,
                    "CreatorPlayerId" bigint NOT NULL,
                    "Name" character varying(128) NOT NULL DEFAULT '',
                    "Description" character varying(1024) NOT NULL DEFAULT '',
                    "ImageName" character varying(256) NOT NULL DEFAULT '',
                    "Price" integer NOT NULL DEFAULT 0,
                    "CurrencyType" integer NOT NULL DEFAULT 2,
                    "ItemType" integer NOT NULL DEFAULT 0,
                    "IsFeatured" boolean NOT NULL DEFAULT false,
                    "SortOrder" integer NOT NULL DEFAULT 0,
                    "IsDeleted" boolean NOT NULL DEFAULT false,
                    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
                    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_UgcPurchasables_PublicId"" ON ""UgcPurchasables"" (""PublicId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_UgcPurchasables_RoomId"" ON ""UgcPurchasables"" (""RoomId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_UgcPurchasables_CreatorPlayerId"" ON ""UgcPurchasables"" (""CreatorPlayerId"");",
                """
                CREATE TABLE IF NOT EXISTS "RoomConsumables" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PublicId" uuid NOT NULL,
                    "RoomId" bigint NOT NULL,
                    "CreatorPlayerId" bigint NOT NULL,
                    "Name" character varying(128) NOT NULL DEFAULT '',
                    "Description" character varying(1024) NOT NULL DEFAULT '',
                    "ImageName" character varying(256) NOT NULL DEFAULT '',
                    "Price" bigint NOT NULL DEFAULT 0,
                    "CurrencyId" uuid NULL,
                    "IsDeleted" boolean NOT NULL DEFAULT false,
                    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now(),
                    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomConsumables_PublicId"" ON ""RoomConsumables"" (""PublicId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_RoomConsumables_RoomId"" ON ""RoomConsumables"" (""RoomId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_RoomConsumables_CreatorPlayerId"" ON ""RoomConsumables"" (""CreatorPlayerId"");",
                """
                CREATE TABLE IF NOT EXISTS "RoomConsumableOwnership" (
                    "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                    "PlayerId" bigint NOT NULL,
                    "RoomConsumableId" bigint NOT NULL,
                    "Count" integer NOT NULL DEFAULT 0,
                    "ConcurrencyCode" uuid NOT NULL,
                    "ModifiedAt" timestamp with time zone NOT NULL DEFAULT now()
                );
                """,
                @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomConsumableOwnership_PlayerId_RoomConsumableId"" ON ""RoomConsumableOwnership"" (""PlayerId"", ""RoomConsumableId"");",
                @"CREATE INDEX IF NOT EXISTS ""IX_RoomConsumableOwnership_RoomConsumableId"" ON ""RoomConsumableOwnership"" (""RoomConsumableId"");",
            };

            foreach (var sql in statements)
                await db.Database.ExecuteSqlRawAsync(sql);
            return;
        }

        var sqliteStatements = new[]
        {
            """
            CREATE TABLE IF NOT EXISTS "CustomAvatarItems" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_CustomAvatarItems" PRIMARY KEY AUTOINCREMENT,
                "PublicId" TEXT NOT NULL,
                "CreatorPlayerId" INTEGER NOT NULL,
                "Name" TEXT NOT NULL,
                "Description" TEXT NOT NULL,
                "Price" INTEGER NOT NULL DEFAULT 100,
                "ItemType" INTEGER NOT NULL DEFAULT 0,
                "BaseAvatarItemId" INTEGER NOT NULL DEFAULT 0,
                "Color" TEXT NOT NULL DEFAULT '',
                "ImageName" TEXT NOT NULL DEFAULT '',
                "AssetName" TEXT NOT NULL DEFAULT '',
                "IsPublic" INTEGER NOT NULL DEFAULT 0,
                "IsFeatured" INTEGER NOT NULL DEFAULT 0,
                "CheerCount" INTEGER NOT NULL DEFAULT 0,
                "PurchaseCount" INTEGER NOT NULL DEFAULT 0,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_CustomAvatarItems_PublicId"" ON ""CustomAvatarItems"" (""PublicId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_CustomAvatarItems_CreatorPlayerId"" ON ""CustomAvatarItems"" (""CreatorPlayerId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_CustomAvatarItems_IsPublic"" ON ""CustomAvatarItems"" (""IsPublic"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_CustomAvatarItems_IsFeatured"" ON ""CustomAvatarItems"" (""IsFeatured"");",
            """
            CREATE TABLE IF NOT EXISTS "CustomAvatarItemOwnership" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_CustomAvatarItemOwnership" PRIMARY KEY AUTOINCREMENT,
                "PlayerId" INTEGER NOT NULL,
                "CustomAvatarItemId" INTEGER NOT NULL,
                "AcquiredAt" TEXT NOT NULL
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_CustomAvatarItemOwnership_PlayerId_CustomAvatarItemId"" ON ""CustomAvatarItemOwnership"" (""PlayerId"", ""CustomAvatarItemId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_CustomAvatarItemOwnership_CustomAvatarItemId"" ON ""CustomAvatarItemOwnership"" (""CustomAvatarItemId"");",
            """
            CREATE TABLE IF NOT EXISTS "FreeGiftStock" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_FreeGiftStock" PRIMARY KEY AUTOINCREMENT,
                "PlayerId" INTEGER NOT NULL,
                "ItemSlug" TEXT NOT NULL,
                "Quantity" INTEGER NOT NULL DEFAULT 0,
                "AddedAt" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_FreeGiftStock_PlayerId_ItemSlug"" ON ""FreeGiftStock"" (""PlayerId"", ""ItemSlug"");",
            """
            CREATE TABLE IF NOT EXISTS "PlayerWarnings" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_PlayerWarnings" PRIMARY KEY AUTOINCREMENT,
                "PlayerId" INTEGER NOT NULL,
                "ModeratorId" INTEGER NOT NULL,
                "ReportCategory" INTEGER NOT NULL DEFAULT 0,
                "DisplayReason" TEXT NOT NULL DEFAULT '',
                "ModeratorNote" TEXT NOT NULL DEFAULT '',
                "CreatedAt" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                "AcknowledgedAt" TEXT NULL
            );
            """,
            @"CREATE INDEX IF NOT EXISTS ""IX_PlayerWarnings_PlayerId"" ON ""PlayerWarnings"" (""PlayerId"");",
            """
            CREATE TABLE IF NOT EXISTS "ItemWishlists" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ItemWishlists" PRIMARY KEY AUTOINCREMENT,
                "PlayerId" INTEGER NOT NULL,
                "ItemKey" TEXT NOT NULL,
                "ItemType" INTEGER NOT NULL DEFAULT 0,
                "CreatedAt" TEXT NOT NULL
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ItemWishlists_PlayerId_ItemKey_ItemType"" ON ""ItemWishlists"" (""PlayerId"", ""ItemKey"", ""ItemType"");",
            """
            CREATE TABLE IF NOT EXISTS "Keepsakes" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Keepsakes" PRIMARY KEY AUTOINCREMENT,
                "PlayerId" INTEGER NOT NULL,
                "Category" TEXT NOT NULL DEFAULT 'general',
                "EventKey" TEXT NOT NULL DEFAULT '',
                "Title" TEXT NOT NULL DEFAULT '',
                "Description" TEXT NOT NULL DEFAULT '',
                "ImageName" TEXT NOT NULL DEFAULT '',
                "EarnedAt" TEXT NOT NULL
            );
            """,
            @"CREATE INDEX IF NOT EXISTS ""IX_Keepsakes_PlayerId"" ON ""Keepsakes"" (""PlayerId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_Keepsakes_PlayerId_EventKey"" ON ""Keepsakes"" (""PlayerId"", ""EventKey"");",
            """
            CREATE TABLE IF NOT EXISTS "RoomCurrencies" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_RoomCurrencies" PRIMARY KEY AUTOINCREMENT,
                "PublicId" TEXT NOT NULL,
                "RoomId" INTEGER NOT NULL,
                "CreatorPlayerId" INTEGER NOT NULL,
                "Name" TEXT NOT NULL DEFAULT '',
                "Description" TEXT NOT NULL DEFAULT '',
                "ImageName" TEXT NOT NULL DEFAULT '',
                "DailyLimit" INTEGER NOT NULL DEFAULT 0,
                "IsDeleted" INTEGER NOT NULL DEFAULT 0,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomCurrencies_PublicId"" ON ""RoomCurrencies"" (""PublicId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_RoomCurrencies_RoomId"" ON ""RoomCurrencies"" (""RoomId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_RoomCurrencies_CreatorPlayerId"" ON ""RoomCurrencies"" (""CreatorPlayerId"");",
            """
            CREATE TABLE IF NOT EXISTS "RoomCurrencyBalances" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_RoomCurrencyBalances" PRIMARY KEY AUTOINCREMENT,
                "PlayerId" INTEGER NOT NULL,
                "RoomCurrencyId" INTEGER NOT NULL,
                "Balance" INTEGER NOT NULL DEFAULT 0,
                "UpdatedAt" TEXT NOT NULL
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomCurrencyBalances_PlayerId_RoomCurrencyId"" ON ""RoomCurrencyBalances"" (""PlayerId"", ""RoomCurrencyId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_RoomCurrencyBalances_RoomCurrencyId"" ON ""RoomCurrencyBalances"" (""RoomCurrencyId"");",
            """
            CREATE TABLE IF NOT EXISTS "RoomCurrencyPurchaseOffers" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_RoomCurrencyPurchaseOffers" PRIMARY KEY AUTOINCREMENT,
                "PublicId" TEXT NOT NULL,
                "RoomCurrencyId" INTEGER NOT NULL,
                "Name" TEXT NOT NULL DEFAULT '',
                "Amount" INTEGER NOT NULL DEFAULT 0,
                "Price" INTEGER NOT NULL DEFAULT 0,
                "CurrencyType" INTEGER NOT NULL DEFAULT 2,
                "IsDeleted" INTEGER NOT NULL DEFAULT 0,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomCurrencyPurchaseOffers_PublicId"" ON ""RoomCurrencyPurchaseOffers"" (""PublicId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_RoomCurrencyPurchaseOffers_RoomCurrencyId"" ON ""RoomCurrencyPurchaseOffers"" (""RoomCurrencyId"");",
            """
            CREATE TABLE IF NOT EXISTS "UgcPurchasables" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_UgcPurchasables" PRIMARY KEY AUTOINCREMENT,
                "PublicId" TEXT NOT NULL,
                "RoomId" INTEGER NOT NULL,
                "CreatorPlayerId" INTEGER NOT NULL,
                "Name" TEXT NOT NULL DEFAULT '',
                "Description" TEXT NOT NULL DEFAULT '',
                "ImageName" TEXT NOT NULL DEFAULT '',
                "Price" INTEGER NOT NULL DEFAULT 0,
                "CurrencyType" INTEGER NOT NULL DEFAULT 2,
                "ItemType" INTEGER NOT NULL DEFAULT 0,
                "IsFeatured" INTEGER NOT NULL DEFAULT 0,
                "SortOrder" INTEGER NOT NULL DEFAULT 0,
                "IsDeleted" INTEGER NOT NULL DEFAULT 0,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_UgcPurchasables_PublicId"" ON ""UgcPurchasables"" (""PublicId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_UgcPurchasables_RoomId"" ON ""UgcPurchasables"" (""RoomId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_UgcPurchasables_CreatorPlayerId"" ON ""UgcPurchasables"" (""CreatorPlayerId"");",
            """
            CREATE TABLE IF NOT EXISTS "RoomConsumables" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_RoomConsumables" PRIMARY KEY AUTOINCREMENT,
                "PublicId" TEXT NOT NULL,
                "RoomId" INTEGER NOT NULL,
                "CreatorPlayerId" INTEGER NOT NULL,
                "Name" TEXT NOT NULL DEFAULT '',
                "Description" TEXT NOT NULL DEFAULT '',
                "ImageName" TEXT NOT NULL DEFAULT '',
                "Price" INTEGER NOT NULL DEFAULT 0,
                "CurrencyId" TEXT NULL,
                "IsDeleted" INTEGER NOT NULL DEFAULT 0,
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomConsumables_PublicId"" ON ""RoomConsumables"" (""PublicId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_RoomConsumables_RoomId"" ON ""RoomConsumables"" (""RoomId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_RoomConsumables_CreatorPlayerId"" ON ""RoomConsumables"" (""CreatorPlayerId"");",
            """
            CREATE TABLE IF NOT EXISTS "RoomConsumableOwnership" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_RoomConsumableOwnership" PRIMARY KEY AUTOINCREMENT,
                "PlayerId" INTEGER NOT NULL,
                "RoomConsumableId" INTEGER NOT NULL,
                "Count" INTEGER NOT NULL DEFAULT 0,
                "ConcurrencyCode" TEXT NOT NULL,
                "ModifiedAt" TEXT NOT NULL
            );
            """,
            @"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_RoomConsumableOwnership_PlayerId_RoomConsumableId"" ON ""RoomConsumableOwnership"" (""PlayerId"", ""RoomConsumableId"");",
            @"CREATE INDEX IF NOT EXISTS ""IX_RoomConsumableOwnership_RoomConsumableId"" ON ""RoomConsumableOwnership"" (""RoomConsumableId"");",
        };

        foreach (var sql in sqliteStatements)
            await db.Database.ExecuteSqlRawAsync(sql);
    }

    /// <summary>SQLite migration-history reconciliation. Handles two
    /// cutover scenarios so legacy DBs boot cleanly without manual SQL:
    /// <list type="number">
    ///   <item><b>Legacy EnsureCreated</b> — schema exists, no
    ///   <c>__EFMigrationsHistory</c>. (Pre-migrations DorkNet builds
    ///   used EnsureCreated for SQLite too.)</item>
    ///   <item><b>Stale history after consolidation</b> — history
    ///   references migration IDs that no longer exist in the assembly.
    ///   Happens once when the per-feature migrations are collapsed into
    ///   a single Initial (see <c>Data/MIGRATIONS.md</c>).</item>
    /// </list>
    /// In both cases the on-disk schema is canonical; we just need history
    /// to reflect the assembly's current migration list so Migrate()
    /// no-ops. Fresh DBs short-circuit (no <c>Players</c> table yet) and
    /// Migrate() does the full CreateTable run normally.</summary>
    private static void BaselineExistingSchemaIfNeeded(DorkNetDbContext db)
    {
        using var conn = db.Database.GetDbConnection();
        conn.Open();

        using (var probe = conn.CreateCommand())
        {
            probe.CommandText =
                "SELECT name FROM sqlite_master WHERE type='table' AND name='Players';";
            var hasPlayers = probe.ExecuteScalar() is not null;
            if (!hasPlayers) return; // Fresh DB — let Migrate() do its full thing.
        }

        var assemblyMigrations = db.Database.GetMigrations().ToList();
        if (assemblyMigrations.Count == 0) return;

        var historyExists = false;
        using (var historyProbe = conn.CreateCommand())
        {
            historyProbe.CommandText =
                "SELECT name FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory';";
            historyExists = historyProbe.ExecuteScalar() is not null;
        }

        var existingIds = new HashSet<string>(StringComparer.Ordinal);
        if (historyExists)
        {
            using var readCmd = conn.CreateCommand();
            readCmd.CommandText = @"SELECT ""MigrationId"" FROM ""__EFMigrationsHistory"";";
            using var reader = readCmd.ExecuteReader();
            while (reader.Read()) existingIds.Add(reader.GetString(0));

            if (existingIds.SetEquals(assemblyMigrations))
                return;
        }
        else
        {
            using var createHistory = conn.CreateCommand();
            createHistory.CommandText = """
                CREATE TABLE "__EFMigrationsHistory" (
                    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
                    "ProductVersion" TEXT NOT NULL
                );
                """;
            createHistory.ExecuteNonQuery();
        }

        using (var wipe = conn.CreateCommand())
        {
            wipe.CommandText = @"DELETE FROM ""__EFMigrationsHistory"";";
            wipe.ExecuteNonQuery();
        }

        var productVersion = typeof(DbContext).Assembly.GetName().Version?.ToString() ?? "10.0.0";
        foreach (var id in assemblyMigrations)
        {
            using var insert = conn.CreateCommand();
            insert.CommandText = """
                INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES ($id, $ver);
                """;
            var pId = insert.CreateParameter(); pId.ParameterName = "$id"; pId.Value = id;  insert.Parameters.Add(pId);
            var pVr = insert.CreateParameter(); pVr.ParameterName = "$ver"; pVr.Value = productVersion; insert.Parameters.Add(pVr);
            insert.ExecuteNonQuery();
        }

        // A previous failed migrate may have left a stale row in
        // __EFMigrationsLock — drop the table so Migrate re-creates it
        // cleanly. Safe — the lock is per-application-instance and
        // we're single-instance here.
        using (var dropLock = conn.CreateCommand())
        {
            dropLock.CommandText = "DROP TABLE IF EXISTS __EFMigrationsLock;";
            dropLock.ExecuteNonQuery();
        }

        var stale = existingIds.Except(assemblyMigrations).Count();
        var added = assemblyMigrations.Except(existingIds).Count();
        Log.Information(
            "[migrations] Reconciled SQLite history: dropped {Stale} stale ids, baselined {Added} assembly migrations ({First} … {Last}).",
            stale, added, assemblyMigrations.First(), assemblyMigrations.Last());
    }
}

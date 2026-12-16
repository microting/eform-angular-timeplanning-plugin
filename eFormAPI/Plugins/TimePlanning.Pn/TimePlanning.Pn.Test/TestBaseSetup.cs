using System;
using System.IO;
using System.Threading.Tasks;
using DotNet.Testcontainers.Containers;
using eFormCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data;
using NSubstitute;
using NUnit.Framework;
using Testcontainers.MariaDb;
using TimePlanning.Pn.Infrastructure.Data.Seed;
using TimePlanning.Pn.Infrastructure.Interceptors;

#nullable enable
namespace TimePlanning.Pn.Test;

public abstract class TestBaseSetup
{
    private const string PluginDbName = "420_eform-angular-items-planning-plugin";
    private const string SdkDbName = "420_SDK";

    // Throwaway database: the data dir lives in RAM and durability is traded
    // for speed (no fsync per commit, no doublewrite buffer, no binlog). A
    // container crash loses everything, which is what a test container wants.
    private readonly MariaDbContainer _mariadbTestcontainer = new MariaDbBuilder()
        .WithImage("mariadb:11")
        .WithDatabase(
            "myDb").WithUsername("bla").WithPassword("secretpassword")
        .WithEnvironment("MYSQL_ROOT_PASSWORD", "Qq1234567$")
        .WithTmpfsMount("/var/lib/mysql")
        .WithCommand(
            "--max_allowed_packet", "32505856",
            "--innodb_flush_log_at_trx_commit=0",
            "--innodb_doublewrite=0",
            "--skip-log-bin")
        .Build();

    protected TimePlanningPnDbContext? TimePlanningPnDbContext;
    protected MicrotingDbContext? MicrotingDbContext;

    // Every container runs the same image, so the server version is detected
    // once per test run instead of opening a connection per context build.
    private static ServerVersion? _serverVersion;

    private ServerVersion GetServerVersion() =>
        _serverVersion ??= new MariaDbServerVersion(ServerVersion.AutoDetect(_mariadbTestcontainer.GetConnectionString()));

    // Snapshots of the migrated + seeded plugin DB and the migrated SDK DB,
    // taken once per fixture; null until that DB has been built.
    private DbTemplate? _pluginTemplate;
    private DbTemplate? _sdkTemplate;

    // SDK reset is lazy: a test that never calls GetCore() never touches the
    // SDK DB, so it neither pays for nor needs a restore.
    private bool _sdkReadyForCurrentTest;

    private string RootConnectionString(string database) => _mariadbTestcontainer.GetConnectionString()
        .Replace("myDb", database).Replace("bla", "root");

    private void BuildAndSeedTimePlanningPnDb()
    {
        using var dbContext = CreateTimePlanningPnDbContext();

        dbContext.Database.EnsureDeleted();
        // Use only migrations to create the schema - don't use EnsureCreated() or SQL scripts
        // as they conflict with migrations
        dbContext.Database.Migrate();

        // Seed configuration data after migrations
        TimePlanningPluginSeed.SeedData(dbContext);
    }

    private MicrotingDbContext GetContext()
    {
        var dbContextOptionsBuilder = new DbContextOptionsBuilder();

        dbContextOptionsBuilder.UseMySql(RootConnectionString(SdkDbName),
            GetServerVersion(),
            mySqlOptionsAction: builder => {
                builder.EnableRetryOnFailure();
            });
        var microtingDbContext = new MicrotingDbContext(dbContextOptionsBuilder.Options);
        var file = Path.Combine("SQL", "420_SDK.sql");
        var rawSql = File.ReadAllText(file);

        // 420_SDK.sql is a full dump: start from an empty database and let Migrate() take it
        // forward. Tables left from newer migrations would make that migration fail.
        microtingDbContext.Database.EnsureDeleted();
        microtingDbContext.GetService<IRelationalDatabaseCreator>().Create();
        microtingDbContext.Database.ExecuteSqlRaw(rawSql);
        microtingDbContext.Database.Migrate();

        return microtingDbContext;
    }

    /// <summary>
    /// Builds a fresh, empty BaseDbContext (the eform-angular-frontend user/
    /// role store) against the test container — same pattern as the
    /// BackendConfiguration integration tests. Dropped and recreated per call
    /// so each test seeds its own users/roles without cross-test pollution.
    /// Needed by tests that exercise service paths gated on
    /// BaseDbContext.Users (e.g. TimePlanningPlanningService.Index()).
    /// </summary>
    protected BaseDbContext GetBaseDbContext()
    {
        var optionsBuilder = new DbContextOptionsBuilder<BaseDbContext>();

        optionsBuilder.UseMySql(
            RootConnectionString("420_Angular"),
            GetServerVersion(),
            mySqlOptionsAction: builder => {
                builder.EnableRetryOnFailure();
            });

        var baseDbContext = new BaseDbContext(optionsBuilder.Options);
        baseDbContext.Database.EnsureDeleted();
        baseDbContext.Database.EnsureCreated();
        return baseDbContext;
    }

    /// <summary>
    /// The context built by <see cref="GetBaseDbContextWithAdminAsync"/>, held
    /// here so <see cref="TearDown"/> disposes it for every fixture instead of
    /// each one repeating the same teardown.
    /// </summary>
    protected BaseDbContext? SeededBaseDbContext;

    /// <summary>
    /// Seeds a <see cref="SeededBaseDbContext"/> holding one admin user and
    /// returns that user's id. Services that scope their result to the signed-in
    /// caller — the planning board, the site-tags lookup, the working-hours grid,
    /// both exports — need a real caller to resolve; this is the admin caller,
    /// for whom scoping is a no-op.
    /// </summary>
    protected async Task<int> GetBaseDbContextWithAdminAsync(string email = "admin@example.com")
    {
        var db = GetBaseDbContext();
        SeededBaseDbContext = db;

        var role = new EformRole { Name = "admin", NormalizedName = "ADMIN" };
        db.Roles.Add(role);
        await db.SaveChangesAsync();

        var user = new EformUser
        {
            UserName = email,
            Email = email,
            FirstName = "Admin",
            LastName = "User"
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        db.UserRoles.Add(new EformUserRole { UserId = user.Id, RoleId = role.Id });
        await db.SaveChangesAsync();

        return user.Id;
    }

    /// <summary>
    /// Seeds the admin caller AND points <paramref name="userService"/> at it —
    /// the two halves belong together, because a service handed
    /// <see cref="SeededBaseDbContext"/> without a matching
    /// <c>GetCurrentUserAsync</c> resolves no caller at all and every scoped
    /// call fails.
    /// </summary>
    protected async Task SeedAdminCallerAsync(
        IUserService userService, string email = "admin@example.com")
    {
        var adminUserId = await GetBaseDbContextWithAdminAsync(email);
        userService.GetCurrentUserAsync().Returns(new EformUser { Id = adminUserId });
    }

    /// <summary>
    /// Seeds a signed-in caller whose SDK worker sits on the site with
    /// MicrotingUid <paramref name="callerSiteUid"/> and points
    /// <paramref name="userService"/> at it: the JWT user, then the Worker by
    /// email, then its SiteWorker's Site, which is how services resolve who is
    /// calling. Seeds into <see cref="SeededBaseDbContext"/>, creating it if the
    /// test has not, so a service must be handed that same context.
    /// </summary>
    protected async Task SeedSiteCallerAsync(IUserService userService, int callerSiteUid)
    {
        SeededBaseDbContext ??= GetBaseDbContext();
        var email = $"site{callerSiteUid}@example.com";
        var user = new EformUser
        {
            UserName = email,
            Email = email,
            FirstName = "Site",
            LastName = $"{callerSiteUid}"
        };
        SeededBaseDbContext.Users.Add(user);
        await SeededBaseDbContext.SaveChangesAsync();
        userService.GetCurrentUserAsync().Returns(new EformUser { Id = user.Id });

        var sdkDbContext = (await GetCore()).DbContextHelper.GetDbContext();
        var site = await GetOrCreateSdkSiteAsync(sdkDbContext, callerSiteUid);
        var worker = new Worker
        {
            FirstName = "Site",
            LastName = $"{callerSiteUid}",
            Email = email,
            MicrotingUid = 3000 + callerSiteUid
        };
        await worker.Create(sdkDbContext);
        await new SiteWorker
        {
            SiteId = site.Id,
            WorkerId = worker.Id,
            MicrotingUid = 4000 + callerSiteUid
        }.Create(sdkDbContext);
    }

    /// <summary>
    /// Makes the site <paramref name="managerSiteUid"/> a manager of the site
    /// <paramref name="workerSiteUid"/>: the worker's SDK site carries a tag
    /// that the manager's AssignedSite manages.
    /// </summary>
    protected async Task SeedManagerOfAsync(int managerSiteUid, int workerSiteUid)
    {
        var sdkDbContext = (await GetCore()).DbContextHelper.GetDbContext();
        var workerSite = await GetOrCreateSdkSiteAsync(sdkDbContext, workerSiteUid);
        var tag = new Tag { Name = $"Managed{workerSiteUid}" };
        await tag.Create(sdkDbContext);
        await sdkDbContext.SiteTags.AddAsync(new SiteTag { SiteId = workerSite.Id, TagId = tag.Id });
        await sdkDbContext.SaveChangesAsync();

        var managerRow = new Microting.TimePlanningBase.Infrastructure.Data.Entities.AssignedSite
        {
            SiteId = managerSiteUid,
            IsManager = true,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await managerRow.Create(TimePlanningPnDbContext!);
        await new Microting.TimePlanningBase.Infrastructure.Data.Entities.AssignedSiteManagingTag
        {
            AssignedSiteId = managerRow.Id,
            TagId = tag.Id,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        }.Create(TimePlanningPnDbContext!);
    }

    /// <summary>
    /// The signed-in caller is a manager of <paramref name="workerSiteUid"/>,
    /// sitting on <paramref name="managerSiteUid"/>.
    /// </summary>
    protected async Task SeedManagerCallerAsync(IUserService userService, int managerSiteUid, int workerSiteUid)
    {
        await SeedSiteCallerAsync(userService, managerSiteUid);
        await SeedManagerOfAsync(managerSiteUid, workerSiteUid);
    }

    private static async Task<Site> GetOrCreateSdkSiteAsync(MicrotingDbContext sdkDbContext, int microtingUid)
    {
        var site = await sdkDbContext.Sites.FirstOrDefaultAsync(x => x.MicrotingUid == microtingUid);
        if (site == null)
        {
            site = new Site { Name = $"Site {microtingUid}", MicrotingUid = microtingUid };
            await site.Create(sdkDbContext);
        }
        return site;
    }

    /// <summary>
    /// The connection string of the plugin database <see cref="Setup"/>
    /// migrates, for tests that must build a context the way production does
    /// (e.g. through TimePlanningDbContextHelper) rather than through this
    /// fixture's own builders.
    /// </summary>
    protected string PluginConnectionString => RootConnectionString(PluginDbName);

    /// <summary>
    /// Root connection string of the SDK database that <see cref="GetCore"/>
    /// provisions, for tests that inspect it with raw SQL.
    /// </summary>
    protected string SdkConnectionString => RootConnectionString(SdkDbName);

    /// <summary>
    /// Builds a NEW TimePlanningPnDbContext against the same (already
    /// migrated) plugin database as <see cref="TimePlanningPnDbContext"/> —
    /// WITHOUT dropping it. Use this to make ITimePlanningDbContextHelper
    /// substitutes hand out a fresh context per call, mirroring production,
    /// for service paths that run per-site work concurrently (Index()).
    /// </summary>
    protected TimePlanningPnDbContext CreateTimePlanningPnDbContext()
    {
        var optionsBuilder = new DbContextOptionsBuilder<TimePlanningPnDbContext>();

        optionsBuilder.UseMySql(
            PluginConnectionString,
            GetServerVersion(),
            mySqlOptionsAction: builder => {
                builder.EnableRetryOnFailure();
            });

        optionsBuilder.AddInterceptors(ReconciledDayLockInterceptor.Instance);

        return new TimePlanningPnDbContext(optionsBuilder.Options);
    }

    /// <summary>
    /// Hands out an SDK <see cref="Core"/> on a database that is fresh for the
    /// current test. The first time in a fixture the SDK DB is built for real
    /// (dump + Migrate(), the expensive part) and, once Core has started on it,
    /// snapshotted into a template schema; after that the first GetCore() of
    /// each test restores it from the template, so every test sees the fully
    /// migrated schema with the dump's data. Done here rather than in
    /// <see cref="Setup"/> so tests that never touch the SDK skip it, and only
    /// once per test so a second GetCore() call never wipes data the test wrote
    /// through an earlier one.
    /// </summary>
    protected async Task<Core> GetCore()
    {
        await EnsureContainerStartedAsync();

        var builtFromScratch = false;
        if (!_sdkReadyForCurrentTest)
        {
            if (_sdkTemplate == null)
            {
                // First use in this fixture (or a first use that failed before
                // the snapshot was taken): build from scratch.
                if (MicrotingDbContext != null)
                {
                    await MicrotingDbContext.DisposeAsync();
                }
                var dbContext = GetContext();
                dbContext.Database.SetCommandTimeout(300);
                MicrotingDbContext = dbContext;
                builtFromScratch = true;
            }
            else
            {
                await _sdkTemplate.RestoreAsync();
                MicrotingDbContext!.ChangeTracker.Clear();
            }
            _sdkReadyForCurrentTest = true;
        }

        // Core.StartSqlOnly does not migrate, but it does upsert a few
        // FieldTypes/Settings rows, which is why the snapshot is taken after it.
        var core = new Core();
        await core.StartSqlOnly(SdkConnectionString);

        if (builtFromScratch)
        {
            _sdkTemplate = await DbTemplate.CreateAsync(SdkConnectionString, SdkDbName);
        }
        return core;
    }

    private async Task EnsureContainerStartedAsync()
    {
        if (_mariadbTestcontainer.State == TestcontainersStates.Undefined)
        {
            await _mariadbTestcontainer.StartAsync();
        }
    }

    [SetUp]
    public async Task Setup()
    {
        await EnsureContainerStartedAsync();

        _sdkReadyForCurrentTest = false;

        // Created before the DB work (it does not connect), so TearDown can
        // dispose it even if the build or restore below throws. Every test,
        // the first included, gets a context with an empty change tracker.
        TimePlanningPnDbContext = CreateTimePlanningPnDbContext();

        if (_pluginTemplate == null)
        {
            BuildAndSeedTimePlanningPnDb();
            _pluginTemplate = await DbTemplate.CreateAsync(PluginConnectionString, PluginDbName);
        }
        else
        {
            await _pluginTemplate.RestoreAsync();
        }
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        Console.WriteLine($"{DateTime.Now} : Stopping MariaDb Container...");
        if (MicrotingDbContext != null)
        {
            await MicrotingDbContext.DisposeAsync();
        }
        await _mariadbTestcontainer.StopAsync();
        await _mariadbTestcontainer.DisposeAsync();
        Console.WriteLine($"{DateTime.Now} : Stopped MariaDb Container");
    }

    [TearDown]
    public async Task TearDown()
    {
        // Null unless this test seeded a caller; disposing blind would mask a
        // SetUp failure with an NRE from TearDown.
        if (SeededBaseDbContext != null)
        {
            await SeededBaseDbContext.DisposeAsync();
            SeededBaseDbContext = null;
        }
        await TimePlanningPnDbContext!.DisposeAsync();
    }
}
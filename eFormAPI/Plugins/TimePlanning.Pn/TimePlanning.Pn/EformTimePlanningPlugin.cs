/*
The MIT License (MIT)

Copyright (c) 2007 - 2021 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

using System.Runtime.InteropServices;
using Microting.eForm.Infrastructure.Models;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Sentry;
using TimePlanning.Pn.Infrastructure.Const;
using TimePlanning.Pn.Infrastructure.Helpers;
using TimePlanning.Pn.Infrastructure.Interceptors;
using TimePlanning.Pn.Services.TimePlanningRegistrationDeviceService;
using TimePlanning.Pn.Services.TimePlanningGpsCoordinateService;
using TimePlanning.Pn.Services.TimePlanningPictureSnapshotService;
using TimePlanning.Pn.Services.AbsenceRequestService;
using TimePlanning.Pn.Services.ContentHandoverService;
using TimePlanning.Pn.Services.PlanPatternApplyService;
using TimePlanning.Pn.Services.PlannerService;
using TimePlanning.Pn.Services.BreakPolicyService;
using TimePlanning.Pn.Services.PayRuleSetService;
using TimePlanning.Pn.Services.PayDayTypeRuleService;
using TimePlanning.Pn.Services.PayTierRuleService;
using TimePlanning.Pn.Services.PayTimeBandRuleService;
using TimePlanning.Pn.Services.PayrollExportService;
using TimePlanning.Pn.Services.DeviceTokenService;
using TimePlanning.Pn.Services.PushNotificationService;
using TimePlanning.Pn.Services.ReconciliationSummaryService;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace TimePlanning.Pn;

using System;
using TimePlanning.Pn.Infrastructure.Intect;
using TimePlanning.Pn.Infrastructure.PayrollPush;
using TimePlanning.Pn.Services.IntectPushService;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Infrastructure.Data.Seed;
using Infrastructure.Data.Seed.Data;
using Infrastructure.Models.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microting.eFormApi.BasePn;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Database.Extensions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using Microting.eFormApi.BasePn.Infrastructure.Settings;
using Microting.TimePlanningBase.Infrastructure.Const;
using Microting.TimePlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data.Factories;
using Services.TimePlanningFlexService;
using Services.TimePlanningSettingService;
using Services.TimePlanningLocalizationService;
using Services.TimePlanningPlanningService;
using Services.TimePlanningWorkingHoursService;
using Services.GrpcServices;

public class EformTimePlanningPlugin : IEformPlugin
{
    public string Name => "Microting Time Planning Plugin";
    public string PluginId => "eform-angular-time-planning-plugin";
    public string PluginPath => PluginAssembly().Location;
    public string PluginBaseUrl => "time-planning-pn";
    private string _connectionString;
    //private IBus _bus;

    public Assembly PluginAssembly()
    {
        return typeof(EformTimePlanningPlugin).GetTypeInfo().Assembly;
    }

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddGrpc();
        services.AddTransient<ITimePlanningLocalizationService, TimePlanningLocalizationService>();
        services.AddTransient<ITimePlanningPlanningService, TimePlanningPlanningService>();
        services.AddTransient<ITimePlanningWorkingHoursService, TimePlanningWorkingHoursService>();
        services.AddTransient<ITimePlanningFlexService, TimePlanningFlexService>();
        services.AddTransient<ITimePlanningRegistrationDeviceService, TimePlanningRegistrationDeviceService>();
        services.AddTransient<ITimePlanningGpsCoordinateService, TimePlanningGpsCoordinateService>();
        services.AddTransient<ITimePlanningPictureSnapshotService, TimePlanningPictureSnapshotService>();
        services.AddTransient<ISettingService, TimeSettingService>();
        services.AddTransient<IAbsenceRequestService, AbsenceRequestService>();
        services.AddTransient<IContentHandoverService, ContentHandoverService>();
        services.AddTransient<IPlanPatternApplyService, PlanPatternApplyService>();
        services.AddTransient<IPlannerService, PlannerService>();
        services.AddTransient<IBreakPolicyService, BreakPolicyService>();
        services.AddTransient<IPayRuleSetService, PayRuleSetService>();
        services.AddTransient<IPayDayTypeRuleService, PayDayTypeRuleService>();
        services.AddTransient<IPayTierRuleService, PayTierRuleService>();
        services.AddTransient<IPayTimeBandRuleService, PayTimeBandRuleService>();
        services.AddTransient<IPayrollExportService, PayrollExportService>();
        services.AddTransient<IReconciliationSummaryService, ReconciliationSummaryService>();
        services.AddTransient<IDeviceTokenService, DeviceTokenService>();
        services.AddScoped<IPushNotificationService, PushNotificationService>();
        services.AddHttpClient("intect", c => c.Timeout = TimeSpan.FromSeconds(60));
        services.AddSingleton<IIntectApiClientFactory, IntectApiClientFactory>();
        services.AddTransient<IPayrollPayLineSource, PayrollPayLineSource>();
        services.AddTransient<IIntectPushService, IntectPushService>();
        services.AddControllers();
    }

    public void AddPluginConfig(IConfigurationBuilder builder, string connectionString)
    {
        var seedData = new TimePlanningConfigurationSeedData();
        var contextFactory = new TimePlanningPnContextFactory();
        builder.AddPluginConfiguration(
            connectionString,
            seedData,
            contextFactory);
    }

    public void ConfigureOptionsServices(
        IServiceCollection services,
        IConfiguration configuration)
    {
        services.ConfigurePluginDbOptions<TimePlanningBaseSettings>(
            configuration.GetSection("TimePlanningBaseSettings"));
    }

    // Declared once, as <AssemblyMetadata Include="SentryDsn" /> in the csproj: the API host reads the
    // same assembly metadata to route this plugin's events to its own Sentry project.
    private static string SentryDsn =>
        typeof(EformTimePlanningPlugin).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(x => x.Key == "SentryDsn")?.Value;

    public void ConfigureDbContext(IServiceCollection services, string connectionString)
    {
        if (!string.IsNullOrWhiteSpace(SentryDsn))
        {
            SentrySdk.Init(options =>
            {
                // A Sentry Data Source Name (DSN) is required.
                // See https://docs.sentry.io/product/sentry-basics/dsn-explainer/
                // You can set it in the SENTRY_DSN environment variable, or you can set it in code here.
                options.Dsn = SentryDsn;

                // When debug is enabled, the Sentry client will emit detailed debugging information to the console.
                // This might be helpful, or might interfere with the normal operation of your application.
                // We enable it here for demonstration purposes when first trying Sentry.
                // You shouldn't do this in your applications unless you're troubleshooting issues with Sentry.
                options.Debug = false;

                // This option is recommended. It enables Sentry's "Release Health" feature.
                options.AutoSessionTracking = true;

                // This option is recommended for client applications only. It ensures all threads use the same global scope.
                // If you're writing a background service of any kind, you should remove this.
                options.IsGlobalModeEnabled = true;
            });
        }

        string pattern = @"Database=(\d+)_eform-angular-time-planning-plugin;";
        Match match = Regex.Match(connectionString!, pattern);

        if (match.Success)
        {
            string numberString = match.Groups[1].Value;
            int number = int.Parse(numberString);
            SentrySdk.ConfigureScope(scope =>
            {
                scope.SetTag("customerNo", number.ToString());
                Console.WriteLine("customerNo: " + number);
                scope.SetTag("osVersion", Environment.OSVersion.ToString());
                Console.WriteLine("osVersion: " + Environment.OSVersion);
                scope.SetTag("osArchitecture", RuntimeInformation.OSArchitecture.ToString());
                Console.WriteLine("osArchitecture: " + RuntimeInformation.OSArchitecture);
                scope.SetTag("osName", RuntimeInformation.OSDescription);
                Console.WriteLine("osName: " + RuntimeInformation.OSDescription);
            });
        }


        _connectionString = connectionString;
        services.AddSingleton<ITimePlanningDbContextHelper>(provider => new TimePlanningDbContextHelper(_connectionString));
        // Keep the options inside ConfigureTimePlanningDbContext: that is where
        // DayLockWiringTests checks the day-lock interceptor is attached.
        services.AddDbContextPool<TimePlanningPnDbContext>(o =>
            ConfigureTimePlanningDbContext(o, connectionString,
                new MariaDbServerVersion(ServerVersion.AutoDetect(connectionString))));

        var contextFactory = new TimePlanningPnContextFactory();
        var context = contextFactory.CreateDbContext(new[] { connectionString });
        Console.WriteLine("Starting to migrate TimePlanningPnDbContext to latest version");
        var historyRepo = context.GetService<IHistoryRepository>();
        if (!historyRepo.Exists() || context.Database.GetPendingMigrations().Any())
        {
            context.Database.Migrate();
        }
        Console.WriteLine("TimePlanningPnDbContext migrated to latest version");

        // Seed database
        SeedDatabase(connectionString);

        // Idempotent repair of absence flags approved before #5568 (#5583).
        // A failure is reported and must never stop the plugin from starting.
        try
        {
            RepairAbsenceFlags(connectionString);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AbsenceFlagRepair] failed, startup continues: {ex.Message}");
            SentrySdk.CaptureException(ex);
        }

        // One-shot, idempotent repair of pauseNId corruption on 5-minute sites,
        // for rows dated after the rolling payroll cutoff
        // (CorruptedPauseIdRepair.FirstUnlockedDate). Safe to run on every startup.
        try
        {
            RepairCorruptedPauseIds(connectionString);
        }
        catch (DayLockedException ex)
        {
            // The repair skips locked days itself, so reaching this means that
            // skip has a bug. The interceptor has already refused the write,
            // and a skip bug in a one-shot repair must never take the whole
            // host down, so report it and keep starting. Any other exception
            // keeps its existing behaviour.
            Console.WriteLine($"[CorruptedPauseIdRepair] stopped by the day lock, startup continues: {ex.Message}");
            SentrySdk.CaptureException(ex);
        }
    }

    /// <summary>
    /// The options of the pooled TimePlanningPnDbContext registration. A
    /// method, not an inline lambda, so DayLockWiringTests can prove the
    /// day-lock interceptor is attached. The caller passes the server version
    /// so that test opens no connection; the registration passes
    /// ServerVersion.AutoDetect, as it always has.
    /// </summary>
    public static void ConfigureTimePlanningDbContext(
        DbContextOptionsBuilder options, string connectionString, ServerVersion serverVersion)
    {
        options.UseMySql(connectionString, serverVersion, mySqlOptionsAction: builder =>
            {
                builder.EnableRetryOnFailure();
                builder.MigrationsAssembly(typeof(EformTimePlanningPlugin).Assembly.FullName);
            })
            .AddInterceptors(ReconciledDayLockInterceptor.Instance);
    }

    public void Configure(IApplicationBuilder appBuilder)
    {
        appBuilder.UseEndpoints(endpoints =>
        {
            endpoints.MapGrpcService<TimePlanningSettingsGrpcService>();
            endpoints.MapGrpcService<TimePlanningAuthGrpcService>();
            endpoints.MapGrpcService<TimePlanningWorkingHoursGrpcService>();
            endpoints.MapGrpcService<TimePlanningPlanningsGrpcService>();
            endpoints.MapGrpcService<TimePlanningAbsenceRequestGrpcService>();
            endpoints.MapGrpcService<TimePlanningContentHandoverGrpcService>();
            endpoints.MapGrpcService<TimePlanningDeviceTokenGrpcService>();
        });
    }

    public List<PluginMenuItemModel> GetNavigationMenu(IServiceProvider serviceProvider)
    {
        List<PluginMenuItemModel> pluginMenu =
        [
            new()
            {
                Name = "Dropdown",
                E2EId = "time-planning-pn",
                Link = "",
                Type = MenuItemTypeEnum.Dropdown,
                Position = 0,
                Translations =
                [
                    new()
                    {
                        LocaleName = LocaleNames.English,
                        Name = "Time Planning",
                        Language = LanguageNames.English
                    },

                    new()
                    {
                        LocaleName = LocaleNames.German,
                        Name = "Time Planning",
                        Language = LanguageNames.German
                    },

                    new()
                    {
                        LocaleName = LocaleNames.Danish,
                        Name = "Timeregistrering",
                        Language = LanguageNames.Danish
                    }
                ],
                ChildItems =
                [
                    new()
                    {
                        Name = "Working hours",
                        E2EId = "time-planning-pn-working-hours",
                        Link = "/plugins/time-planning-pn/working-hours",
                        Type = MenuItemTypeEnum.Link,
                        MenuTemplate = new()
                        {
                            Name = "Working hours",
                            E2EId = "time-planning-pn-working-hours",
                            DefaultLink = "/plugins/time-planning-pn/working-hours",
                            Permissions = [],
                            Translations =
                            [
                                new()
                                {
                                    LocaleName = LocaleNames.English,
                                    Name = "Working hours",
                                    Language = LanguageNames.English
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.German,
                                    Name = "Working hours",
                                    Language = LanguageNames.German
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.Danish,
                                    Name = "Timeregistrering",
                                    Language = LanguageNames.Danish
                                }
                            ]
                        },
                        Translations =
                        [
                            new()
                            {
                                LocaleName = LocaleNames.English,
                                Name = "Working hours",
                                Language = LanguageNames.English
                            },

                            new()
                            {
                                LocaleName = LocaleNames.German,
                                Name = "Working hours",
                                Language = LanguageNames.German
                            },

                            new()
                            {
                                LocaleName = LocaleNames.Danish,
                                Name = "Timeregistrering",
                                Language = LanguageNames.Danish
                            }
                        ]
                    },

                    new()
                    {
                        Name = "Flex",
                        E2EId = "time-planning-pn-flex",
                        Link = "/plugins/time-planning-pn/flex",
                        Type = MenuItemTypeEnum.Link,
                        Position = 2,
                        MenuTemplate = new()
                        {
                            Name = "Flex",
                            E2EId = "time-planning-pn-flex",
                            DefaultLink = "/plugins/time-planning-pn/flex",
                            Permissions = [],
                            Translations =
                            [
                                new()
                                {
                                    LocaleName = LocaleNames.English,
                                    Name = "Flex",
                                    Language = LanguageNames.English
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.German,
                                    Name = "Flex",
                                    Language = LanguageNames.German
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.Danish,
                                    Name = "Flex",
                                    Language = LanguageNames.Danish
                                }
                            ]
                        },
                        Translations =
                        [
                            new()
                            {
                                LocaleName = LocaleNames.English,
                                Name = "Flex",
                                Language = LanguageNames.English
                            },

                            new()
                            {
                                LocaleName = LocaleNames.German,
                                Name = "Flex",
                                Language = LanguageNames.German
                            },

                            new()
                            {
                                LocaleName = LocaleNames.Danish,
                                Name = "Flex",
                                Language = LanguageNames.Danish
                            }
                        ]
                    },

                    new()
                    {
                        Name = "RegistrationDevice",
                        E2EId = "time-planning-pn-registration-devices",
                        Link = "/plugins/time-planning-pn/registration-devices",
                        Type = MenuItemTypeEnum.Link,
                        Position = 2,
                        MenuTemplate = new()
                        {
                            Name = "RegistrationDevice",
                            E2EId = "time-planning-pn-registration-devices",
                            DefaultLink = "/plugins/time-planning-pn/registration-devices",
                            Permissions = [],
                            Translations =
                            [
                                new()
                                {
                                    LocaleName = LocaleNames.English,
                                    Name = "Registration devices",
                                    Language = LanguageNames.English
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.German,
                                    Name = "Registrierungsgeräte",
                                    Language = LanguageNames.German
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.Danish,
                                    Name = "Registreringsenheder",
                                    Language = LanguageNames.Danish
                                }
                            ]
                        },
                        Translations =
                        [
                            new()
                            {
                                LocaleName = LocaleNames.English,
                                Name = "Registration devices",
                                Language = LanguageNames.English
                            },

                            new()
                            {
                                LocaleName = LocaleNames.German,
                                Name = "Registrierungsgeräte",
                                Language = LanguageNames.German
                            },

                            new()
                            {
                                LocaleName = LocaleNames.Danish,
                                Name = "Registreringsenheder",
                                Language = LanguageNames.Danish
                            }
                        ]
                    },

                    new()
                    {
                        Name = "Dashboard",
                        E2EId = "time-planning-pn-planning",
                        Link = "/plugins/time-planning-pn/planning",
                        Type = MenuItemTypeEnum.Link,
                        Position = 3,
                        MenuTemplate = new PluginMenuTemplateModel
                        {
                            Name = "Dashboard",
                            E2EId = "time-planning-pn-planning",
                            DefaultLink = "/plugins/time-planning-pn/planning",
                            Permissions = [],
                            Translations =
                            [
                                new()
                                {
                                    LocaleName = LocaleNames.English,
                                    Name = "Dashboard",
                                    Language = LanguageNames.English
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.German,
                                    Name = "Dashboard",
                                    Language = LanguageNames.German
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.Danish,
                                    Name = "Dashboard",
                                    Language = LanguageNames.Danish
                                }
                            ]
                        },
                        Translations =
                        [
                            new()
                            {
                                LocaleName = LocaleNames.English,
                                Name = "Dashboard",
                                Language = LanguageNames.English
                            },

                            new()
                            {
                                LocaleName = LocaleNames.German,
                                Name = "Dashboard",
                                Language = LanguageNames.German
                            },

                            new()
                            {
                                LocaleName = LocaleNames.Danish,
                                Name = "Dashboard",
                                Language = LanguageNames.Danish
                            }
                        ]
                    },

                    new()
                    {
                        Name = "Timer",
                        E2EId = "time-planning-pn-mobile-working-hours",
                        Link = "/plugins/time-planning-pn/working-hours/mobile-working-hours",
                        Type = MenuItemTypeEnum.Link,
                        Position = 4,
                        MenuTemplate = new PluginMenuTemplateModel
                        {
                            Name = "Timer",
                            E2EId = "time-planning-pn-mobile-working-hours",
                            DefaultLink = "/plugins/time-planning-pn/working-hours/mobile-working-hours",
                            Permissions = [],
                            Translations =
                            [
                                new()
                                {
                                    LocaleName = LocaleNames.English,
                                    Name = "Timer",
                                    Language = LanguageNames.English
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.German,
                                    Name = "Timer",
                                    Language = LanguageNames.German
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.Danish,
                                    Name = "Timer",
                                    Language = LanguageNames.Danish
                                }
                            ]
                        },
                        Translations =
                        [
                            new()
                            {
                                LocaleName = LocaleNames.English,
                                Name = "Timer",
                                Language = LanguageNames.English
                            },

                            new()
                            {
                                LocaleName = LocaleNames.German,
                                Name = "Timer",
                                Language = LanguageNames.German
                            },

                            new()
                            {
                                LocaleName = LocaleNames.Danish,
                                Name = "Timer",
                                Language = LanguageNames.Danish
                            }
                        ]
                    },

                    new()
                    {
                        Name = "Break Policies",
                        E2EId = "time-planning-pn-break-policies",
                        Link = "/plugins/time-planning-pn/break-policies",
                        Type = MenuItemTypeEnum.Link,
                        Position = 5,
                        MenuTemplate = new()
                        {
                            Name = "Break Policies",
                            E2EId = "time-planning-pn-break-policies",
                            DefaultLink = "/plugins/time-planning-pn/break-policies",
                            Permissions = [],
                            Translations =
                            [
                                new()
                                {
                                    LocaleName = LocaleNames.English,
                                    Name = "Break Policies",
                                    Language = LanguageNames.English
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.German,
                                    Name = "Pausenrichtlinien",
                                    Language = LanguageNames.German
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.Danish,
                                    Name = "Pausepolitikker",
                                    Language = LanguageNames.Danish
                                }
                            ]
                        },
                        Translations =
                        [
                            new()
                            {
                                LocaleName = LocaleNames.English,
                                Name = "Break Policies",
                                Language = LanguageNames.English
                            },

                            new()
                            {
                                LocaleName = LocaleNames.German,
                                Name = "Pausenrichtlinien",
                                Language = LanguageNames.German
                            },

                            new()
                            {
                                LocaleName = LocaleNames.Danish,
                                Name = "Pausepolitikker",
                                Language = LanguageNames.Danish
                            }
                        ]
                    },

                    new()
                    {
                        Name = "Pay Rule Sets",
                        E2EId = "time-planning-pn-pay-rule-sets",
                        Link = "/plugins/time-planning-pn/pay-rule-sets",
                        Type = MenuItemTypeEnum.Link,
                        Position = 6,
                        MenuTemplate = new()
                        {
                            Name = "Pay Rule Sets",
                            E2EId = "time-planning-pn-pay-rule-sets",
                            DefaultLink = "/plugins/time-planning-pn/pay-rule-sets",
                            Permissions = [],
                            Translations =
                            [
                                new()
                                {
                                    LocaleName = LocaleNames.English,
                                    Name = "Pay Rule Sets",
                                    Language = LanguageNames.English
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.German,
                                    Name = "Lohnregelwerk",
                                    Language = LanguageNames.German
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.Danish,
                                    Name = "Betalingsregelsæt",
                                    Language = LanguageNames.Danish
                                }
                            ]
                        },
                        Translations =
                        [
                            new()
                            {
                                LocaleName = LocaleNames.English,
                                Name = "Pay Rule Sets",
                                Language = LanguageNames.English
                            },

                            new()
                            {
                                LocaleName = LocaleNames.German,
                                Name = "Lohnregelwerk",
                                Language = LanguageNames.German
                            },

                            new()
                            {
                                LocaleName = LocaleNames.Danish,
                                Name = "Betalingsregelsæt",
                                Language = LanguageNames.Danish
                            }
                        ]
                    },

                    new()
                    {
                        Name = "Absence Requests",
                        E2EId = "time-planning-pn-absence-requests",
                        Link = "/plugins/time-planning-pn/absence-requests",
                        Type = MenuItemTypeEnum.Link,
                        Position = 7,
                        MenuTemplate = new()
                        {
                            Name = "Absence Requests",
                            E2EId = "time-planning-pn-absence-requests",
                            DefaultLink = "/plugins/time-planning-pn/absence-requests",
                            Permissions = [],
                            Translations =
                            [
                                new()
                                {
                                    LocaleName = LocaleNames.English,
                                    Name = "Absence Requests",
                                    Language = LanguageNames.English
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.German,
                                    Name = "Abwesenheitsanträge",
                                    Language = LanguageNames.German
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.Danish,
                                    Name = "Fraværsanmodninger",
                                    Language = LanguageNames.Danish
                                }
                            ]
                        },
                        Translations =
                        [
                            new()
                            {
                                LocaleName = LocaleNames.English,
                                Name = "Absence Requests",
                                Language = LanguageNames.English
                            },

                            new()
                            {
                                LocaleName = LocaleNames.German,
                                Name = "Abwesenheitsanträge",
                                Language = LanguageNames.German
                            },

                            new()
                            {
                                LocaleName = LocaleNames.Danish,
                                Name = "Fraværsanmodninger",
                                Language = LanguageNames.Danish
                            }
                        ]
                    },

                    new()
                    {
                        Name = "Request History",
                        E2EId = "time-planning-pn-request-history",
                        Link = "/plugins/time-planning-pn/request-history",
                        Type = MenuItemTypeEnum.Link,
                        Position = 8,
                        MenuTemplate = new()
                        {
                            Name = "Request History",
                            E2EId = "time-planning-pn-request-history",
                            DefaultLink = "/plugins/time-planning-pn/request-history",
                            Permissions = [],
                            Translations =
                            [
                                new()
                                {
                                    LocaleName = LocaleNames.English,
                                    Name = "Request History",
                                    Language = LanguageNames.English
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.German,
                                    Name = "Antragshistorie",
                                    Language = LanguageNames.German
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.Danish,
                                    Name = "Anmodningshistorik",
                                    Language = LanguageNames.Danish
                                }
                            ]
                        },
                        Translations =
                        [
                            new()
                            {
                                LocaleName = LocaleNames.English,
                                Name = "Request History",
                                Language = LanguageNames.English
                            },

                            new()
                            {
                                LocaleName = LocaleNames.German,
                                Name = "Antragshistorie",
                                Language = LanguageNames.German
                            },

                            new()
                            {
                                LocaleName = LocaleNames.Danish,
                                Name = "Anmodningshistorik",
                                Language = LanguageNames.Danish
                            }
                        ]
                    },

                    // #5489: the web planner beta, behind its own permission.
                    new()
                    {
                        Name = "Planner (beta)",
                        E2EId = "time-planning-pn-planner",
                        Link = "/plugins/time-planning-pn/planner",
                        Type = MenuItemTypeEnum.Link,
                        Position = 9,
                        MenuTemplate = new()
                        {
                            Name = "Planner (beta)",
                            E2EId = "time-planning-pn-planner",
                            DefaultLink = "/plugins/time-planning-pn/planner",
                            Permissions =
                            [
                                new()
                                {
                                    ClaimName = TimePlanningPlannerClaims.Planner,
                                    PermissionName = "Use the planner (beta)",
                                    PermissionTypeName = "Time Planning"
                                }
                            ],
                            Translations =
                            [
                                new()
                                {
                                    LocaleName = LocaleNames.English,
                                    Name = "Planner (beta)",
                                    Language = LanguageNames.English
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.German,
                                    Name = "Planer (Beta)",
                                    Language = LanguageNames.German
                                },

                                new()
                                {
                                    LocaleName = LocaleNames.Danish,
                                    Name = "Planlægning (beta)",
                                    Language = LanguageNames.Danish
                                }
                            ]
                        },
                        Translations =
                        [
                            new()
                            {
                                LocaleName = LocaleNames.English,
                                Name = "Planner (beta)",
                                Language = LanguageNames.English
                            },

                            new()
                            {
                                LocaleName = LocaleNames.German,
                                Name = "Planer (Beta)",
                                Language = LanguageNames.German
                            },

                            new()
                            {
                                LocaleName = LocaleNames.Danish,
                                Name = "Planlægning (beta)",
                                Language = LanguageNames.Danish
                            }
                        ]
                    }
                ]
            }
        ];

        return pluginMenu;
    }

    public MenuModel HeaderMenu(IServiceProvider serviceProvider)
    {
        var localizationService = serviceProvider
            .GetService<ITimePlanningLocalizationService>();

        var result = new MenuModel();
        result.LeftMenu.Add(new MenuItemModel
        {
            Name = localizationService.GetString("Time Planning"),
            E2EId = "time-planning-pn",
            Link = "",
            Guards = [TimePlanningClaims.AccessTimePlanningPlugin],
            MenuItems =
            [
                new()
                {
                    Name = localizationService.GetString("Plannings"),
                    E2EId = "time-planning-pn-planning",
                    Link = "/plugins/time-planning-pn/planning",
                    Guards = [TimePlanningClaims.GetPlanning],
                    Position = 0
                },

                new()
                {
                    Name = localizationService.GetString("Working hours"),
                    E2EId = "time-planning-pn-working-hours",
                    Link = "/plugins/time-planning-pn/working-hours",
                    Guards = [TimePlanningClaims.GetWorkingHours],
                    Position = 1
                },

                new()
                {
                    Name = localizationService.GetString("Flex"),
                    E2EId = "time-planning-pn-flex",
                    Link = "/plugins/time-planning-pn/flex",
                    Position = 2,
                    Guards = [TimePlanningClaims.GetFlex]
                },

                new()
                {
                    Name = localizationService.GetString("Dashboard"),
                    E2EId = "time-planning-pn-planning",
                    Link = "/plugins/time-planning-pn/planning",
                    Position = 3,
                    Guards = [TimePlanningClaims.GetFlex]
                },

                new()
                {
                    Name = localizationService.GetString("Timer"),
                    E2EId = "time-planning-pn-mobile-working-hours",
                    Link = "/plugins/time-planning-pn/working-hours/mobile-working-hours",
                    Position = 4,
                    Guards = [TimePlanningClaims.GetFlex]
                },

                new()
                {
                    Name = localizationService.GetString("Request History"),
                    E2EId = "time-planning-pn-request-history",
                    Link = "/plugins/time-planning-pn/request-history",
                    Position = 5,
                    Guards = [TimePlanningClaims.AccessTimePlanningPlugin]
                },

                // #5489: the web planner beta, only for groups given its permission.
                new()
                {
                    Name = localizationService.GetString("Planner (beta)"),
                    E2EId = "time-planning-pn-planner",
                    Link = "/plugins/time-planning-pn/planner",
                    Position = 6,
                    Guards = [TimePlanningPlannerClaims.Planner]
                }
            ]
        });
        return result;
    }

    public void SeedDatabase(string connectionString)
    {
        var contextFactory = new TimePlanningPnContextFactory();
        using var dbContext = contextFactory.CreateDbContext([connectionString]);

        var activeAssignedSites = dbContext.AssignedSites
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed).ToList();

        // #5489: a retired sheet puts nobody back on it, and until then a
        // worker who has ever had a PlanPattern stays off it: an active one
        // would be silently undone by every restart, and deleting one hands
        // the worker to the weekday template, not back to the sheet. With no
        // PlanPattern rows and the sheet not retired, every worker is put on
        // the sheet exactly as before.
        var sheetRetired = GoogleSheetRetirement.IsRetired(dbContext);
        var patternedAssignedSiteIds = sheetRetired
            ? new HashSet<int>()
            : dbContext.PlanPatterns
                .Select(x => x.AssignedSiteId)
                .ToHashSet();

        foreach (var activeAssignedSite in activeAssignedSites)
        {
            if (!sheetRetired && !patternedAssignedSiteIds.Contains(activeAssignedSite.Id))
            {
                activeAssignedSite.UseGoogleSheetAsDefault = true;
            }
            if (activeAssignedSite.AllowPersonalTimeRegistration)
            {
                activeAssignedSite.EnableMobileAccess = true;
            }
            activeAssignedSite.Update(dbContext).GetAwaiter().GetResult();
        }

        TimePlanningPluginSeed.SeedData(dbContext);
    }

    public void RepairCorruptedPauseIds(string connectionString)
    {
        // Not TimePlanningPnContextFactory: that context has no day-lock
        // interceptor, and this repair writes PlanRegistration rows. The
        // helper builds the same options with the interceptor attached.
        using var dbContext = new TimePlanningDbContextHelper(connectionString).GetDbContext();
        CorruptedPauseIdRepair.Run(dbContext).GetAwaiter().GetResult();
    }

    public void RepairAbsenceFlags(string connectionString)
    {
        // The helper's context carries the day-lock interceptor, as for the pause repair.
        using var dbContext = new TimePlanningDbContextHelper(connectionString).GetDbContext();
        AbsenceFlagRepair.Run(dbContext).GetAwaiter().GetResult();
    }

    public PluginPermissionsManager GetPermissionsManager(string connectionString)
    {
        var contextFactory = new TimePlanningPnContextFactory();
        var context = contextFactory.CreateDbContext([connectionString]);

        return new PluginPermissionsManager(context);
    }
}
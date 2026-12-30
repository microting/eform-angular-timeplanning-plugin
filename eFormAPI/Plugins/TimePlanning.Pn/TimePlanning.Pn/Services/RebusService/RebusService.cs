// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Services.RebusService;

using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Castle.MicroKernel.Registration;
using Castle.Windsor;
using eFormCore;
using Infrastructure.Helpers;
using Installers;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.TimePlanningBase.Infrastructure.Data;
using Rebus.Bus;

public class RebusService : IRebusService
{
    private IBus _bus;
    private IWindsorContainer _container;
    private string _connectionString;
    private readonly IEFormCoreService _coreHelper;

    public RebusService(IEFormCoreService coreHelper)
    {
        _coreHelper = coreHelper;
    }

    public async Task Start(string connectionString, string rabbitMqUser, string rabbitMqPassword, string rabbitMqHost)
    {
        _connectionString = connectionString;
        var dbPrefix = Regex.Match(_connectionString, @"Database=(\d*)_").Groups[1].Value;
        _container = new WindsorContainer();
        _container.Install(
            new RebusHandlerInstaller()
            , new RebusInstaller(dbPrefix, connectionString, 1, 1, rabbitMqUser, rabbitMqPassword, rabbitMqHost)
        );

        Core _core = await _coreHelper.GetCore();
        _container.Register(Component.For<Core>().Instance(_core));
        _container.Register(Component.For<TimePlanningPnDbContext>().Instance(GetContext()));
        _bus = _container.Resolve<IBus>();
    }

    public IBus GetBus()
    {
        return _bus;
    }
    // The day-lock guarded context, not TimePlanningPnContextFactory's: a
    // future handler writing PlanRegistration through this registration must
    // not bypass the lock.
    private TimePlanningPnDbContext GetContext()
        => new TimePlanningDbContextHelper(_connectionString).GetDbContext();
}
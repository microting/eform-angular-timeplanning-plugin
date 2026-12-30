// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Services.RebusService;

using System.Threading.Tasks;
using Rebus.Bus;

public interface IRebusService
{
    Task Start(string connectionString, string rabbitMqUser, string rabbitMqPassword, string rabbitMqHost);
    IBus GetBus();
}
// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace TimePlanning.Pn.Installers;

/// <summary>
/// Queue names for this plugin's Rebus endpoint. Every tenant gets its own input
/// queue and its own error queue, so a failed message never lands in a queue
/// shared with other tenants (Rebus' default is a single "error" queue).
/// </summary>
public static class RebusQueueNames
{
    private const string Endpoint = "eform-angular-time-planning-plugin";

    public static string InputQueue(string customerNo) => $"{customerNo}-{Endpoint}";

    public static string ErrorQueue(string customerNo) => $"{InputQueue(customerNo)}-error";
}

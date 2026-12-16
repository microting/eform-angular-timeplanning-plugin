#nullable enable
using System;

namespace TimePlanning.Pn.Infrastructure.Intect;

public sealed record IntectCredentials(string BaseUrl, string Username, string Password, int? CompanyId)
{
    // The compiler-generated ToString() would print Password; redact it so credentials never leak into logs.
    public override string ToString() =>
        $"IntectCredentials {{ BaseUrl = {BaseUrl}, Username = {Username}, Password = ***, CompanyId = {CompanyId} }}";
}

public sealed record IntectEmployment(int UserEmploymentId, string FullName, string? ExternalReference, bool IsActive);

public sealed record IntectTimeEntryType(int TimeEntryTypeId, string Name, string? Identifier, string? ExternalReference, bool IsActive);

public sealed record IntectTimeEntry(int Id, int UserEmploymentId, DateTime EntryDate, int TimeEntryTypeId,
    decimal Units, int UnitTypeId, string? ExternalIdentifier, string? Description);

#nullable enable
using System;
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.Intect;
using TimePlanning.Pn.Infrastructure.PayrollPush;

namespace TimePlanning.Pn.Test;

/// <summary>A pay line becomes exactly one INTECT time entry.</summary>
[TestFixture]
public class IntectPushMappingTests
{
    private static readonly IntectTimeEntryType[] Types =
    [
        new(11, "Normal", "NORMAL", null, true),
        new(12, "Overtime 50", "OT50", "X-12", true),
        new(13, "Clash by identifier", "X-12", null, true),
        new(14, "Old", "OLD", null, false)
    ];

    [Test]
    public void Line_MapsToEntry()
    {
        var line = new PayrollPayLine(9, 17, new DateTime(2026, 12, 1, 0, 0, 0), "NORMAL", null, 7 * 3600 + 1800);

        var entry = IntectPushMapper.ToEntry(line, userEmploymentId: 1001, timeEntryTypeId: 11, hoursUnitTypeId: 7);

        Assert.That(entry.UserEmploymentId, Is.EqualTo(1001));
        Assert.That(entry.EntryDate, Is.EqualTo(new DateTime(2026, 12, 1)));
        Assert.That(entry.TimeEntryTypeId, Is.EqualTo(11));
        Assert.That(entry.Units, Is.EqualTo(7.5m));
        Assert.That(entry.UnitTypeId, Is.EqualTo(7));
        Assert.That(entry.ExternalIdentifier, Is.EqualTo("tp-17-NORMAL"));
    }

    [Test]
    public void Units_AreHours_RoundedToTwoDecimals()
    {
        Assert.That(IntectPushMapper.Units(3600), Is.EqualTo(1m));
        Assert.That(IntectPushMapper.Units(20 * 60), Is.EqualTo(0.33m));
        Assert.That(IntectPushMapper.Units(45 * 60), Is.EqualTo(0.75m));
    }

    [Test]
    public void ExternalReference_WinsOverIdentifier()
    {
        Assert.That(IntectPushMapper.ResolveType("X-12", Types)!.TimeEntryTypeId, Is.EqualTo(12));
    }

    [Test]
    public void Identifier_IsTheFallback_TrimmedAndCaseInsensitive()
    {
        Assert.That(IntectPushMapper.ResolveType("  normal ", Types)!.TimeEntryTypeId, Is.EqualTo(11));
        Assert.That(IntectPushMapper.ResolveType("ot50", Types)!.TimeEntryTypeId, Is.EqualTo(12));
    }

    [Test]
    public void InactiveOrUnknown_IsNotMapped()
    {
        Assert.That(IntectPushMapper.ResolveType("OLD", Types), Is.Null);
        Assert.That(IntectPushMapper.ResolveType("NOPE", Types), Is.Null);
        Assert.That(IntectPushMapper.ResolveType(null, Types), Is.Null);
    }

    [Test]
    public void MappingKey_IsPayrollCode_ElsePayCode()
    {
        Assert.That(new PayrollPayLine(1, 1, DateTime.Today, "OT", "X-12", 60).MappingKey, Is.EqualTo("X-12"));
        Assert.That(new PayrollPayLine(1, 1, DateTime.Today, "NORMAL", null, 60).MappingKey, Is.EqualTo("NORMAL"));
    }
}

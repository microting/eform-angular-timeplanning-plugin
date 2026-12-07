using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using TimePlanning.Pn.Infrastructure.PayrollExporters;
using TimePlanning.Pn.Models.PayrollExport;

namespace TimePlanning.Pn.Test;

/// <summary>
/// Golden-file safety net: pins the DanLon/DataLon CSV output byte-for-byte so later
/// payroll work cannot silently change the files customers already import.
/// Line endings come from StringBuilder.AppendLine (Environment.NewLine) in the exporters,
/// so the expected text uses Environment.NewLine too.
/// </summary>
[TestFixture]
public class PayrollCsvGoldenTests
{
    private static readonly string Nl = Environment.NewLine;

    private static readonly string ExpectedCsv =
        "MedarbejderNr;Lønart;Timer;FraDato;TilDato" + Nl +
        "EMP001;0100;7.50;2026-04-01;2026-04-01" + Nl +
        "EMP002;0200;2.25;2026-04-02;2026-04-02" + Nl;

    [Test]
    public async Task DanLon_ExactBytes()
    {
        var result = await new DanLonFileExporter().Export(CreateModel());

        Assert.That(result.Success, Is.True);
        Assert.That(result.FileName, Is.EqualTo("DanLon_Export_20260401_20260430.csv"));
        Assert.That(result.FileContent, Is.EqualTo(ExpectedBytes()));
    }

    [Test]
    public async Task DataLon_ExactBytes()
    {
        var result = await new DataLonFileExporter().Export(CreateModel());

        Assert.That(result.Success, Is.True);
        Assert.That(result.FileName, Is.EqualTo("DataLon_Export_20260401_20260430.csv"));
        Assert.That(result.FileContent, Is.EqualTo(ExpectedBytes()));
    }

    private static byte[] ExpectedBytes() =>
        new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(ExpectedCsv)).ToArray();

    private static PayrollExportModel CreateModel() => new()
    {
        PeriodStart = new DateTime(2026, 4, 1),
        PeriodEnd = new DateTime(2026, 4, 30),
        Workers = new List<PayrollExportWorkerModel>
        {
            new()
            {
                EmployeeNo = "EMP001",
                FullName = "Jane Doe",
                Lines = new List<PayrollExportLineModel>
                {
                    new() { PayrollCode = "0100", PayCode = "test", Hours = 7.5m, Date = new DateTime(2026, 4, 1) }
                }
            },
            new()
            {
                EmployeeNo = "EMP002",
                FullName = "John Roe",
                Lines = new List<PayrollExportLineModel>
                {
                    new() { PayrollCode = "0200", PayCode = "test", Hours = 2.25m, Date = new DateTime(2026, 4, 2) }
                }
            }
        }
    };
}

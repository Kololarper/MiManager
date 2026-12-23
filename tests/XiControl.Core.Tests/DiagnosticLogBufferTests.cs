using FluentAssertions;
using XiControl.Diagnostics;
using Xunit;

namespace XiControl.Core.Tests;

public sealed class DiagnosticLogBufferTests
{
    [Fact]
    public void Record_EnforcesCapacity_RaisesEvent_AndFormatsExportReport()
    {
        var buffer = new DiagnosticLogBuffer(capacity: 16);
        DiagnosticLogEntry? lastEvent = null;
        buffer.EntryAdded += e => lastEvent = e;

        for (int i = 0; i < 20; i++)
            buffer.Record("Test", $"Op{i}", i == 19 ? "Failed" : "OK", i == 19 ? "Boom" : null);

        buffer.Count.Should().Be(16);
        lastEvent.Should().NotBeNull();
        lastEvent!.Operation.Should().Be("Op19");
        lastEvent.Error.Should().Be("Boom");

        var newest = buffer.SnapshotNewestFirst();
        newest[0].Operation.Should().Be("Op19");
        newest[^1].Operation.Should().Be("Op4");

        string report = buffer.ExportReport("Model: Xiaomi Book Pro 14 (TM2424)");
        report.Should().Contain("Mi Manager Diagnostic Report");
        report.Should().Contain("Xiaomi Book Pro 14");
        report.Should().Contain("[Test] Op19 => Failed | Error: Boom");

        buffer.Clear();
        buffer.Count.Should().Be(0);
    }
}

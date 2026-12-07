using AssettoServer.RaceControl.Core.Infrastructure;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class AdvancedDiagnosticLogTests
{
    [Test]
    public void WritesOnlyWhileEnabled()
    {
        using var factory = new TestContentFactory();
        var paths = new RaceControlPaths(factory.DataRoot);
        var log = new AdvancedDiagnosticLog(paths);
        string file = Path.Combine(paths.LogsDirectory, AdvancedDiagnosticLog.FileName);

        log.TryWrite("before-opt-in");
        Assert.That(File.Exists(file), Is.False);

        log.Enabled = true;
        Assert.That(log.TryWrite("enabled"), Is.True);
        log.Enabled = false;
        log.TryWrite("after-opt-out");

        Assert.That(File.ReadAllLines(file), Has.Length.EqualTo(1));
        Assert.That(File.ReadAllText(file), Does.Contain("] enabled"));
    }

    [Test]
    public void UnavailableLogDirectoryDoesNotThrow()
    {
        using var factory = new TestContentFactory();
        var paths = new RaceControlPaths(factory.DataRoot);
        Directory.CreateDirectory(paths.DataRoot);
        File.WriteAllText(paths.LogsDirectory, "blocks-directory-creation");
        var log = new AdvancedDiagnosticLog(paths) { Enabled = true };

        Assert.That(log.TryWrite("session-start"), Is.False);
    }
}

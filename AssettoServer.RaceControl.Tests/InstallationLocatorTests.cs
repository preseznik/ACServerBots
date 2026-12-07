using AssettoServer.RaceControl.Core.Content;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class InstallationLocatorTests
{
    [Test]
    public void FindsRegisteredPortableContentManager()
    {
        using var factory = new TestContentFactory();
        string executable = Path.Combine(factory.Root, "Portable Apps", "Content Manager.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "");

        string? found = InstallationLocator.FindContentManagerExecutable($"\"{executable}\" \"%1\"",
            factory.DataRoot, factory.AcRoot);

        Assert.That(found, Is.EqualTo(executable));
    }

    [Test]
    public void FallsBackToTheGameFolderWhenTheRegistrationIsStale()
    {
        using var factory = new TestContentFactory();
        string executable = Path.Combine(factory.AcRoot, "Content Manager", "Content Manager.exe");
        string missingPath = Path.Combine(factory.Root, "Moved", "Content Manager.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "");

        var diagnostics = new List<string>();
        string? found = InstallationLocator.FindContentManagerExecutable($"\"{missingPath}\" \"%1\"",
            factory.DataRoot, factory.AcRoot, diagnostics.Add);

        Assert.Multiple(() =>
        {
            Assert.That(found, Is.EqualTo(executable));
            Assert.That(diagnostics, Is.EqualTo(new[] { "registration=executable-missing lookup=standard-location" }));
        });
    }
}

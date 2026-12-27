using AssettoServer.RaceControl.Core.Web;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

[TestFixture]
public sealed class DedicatedAdminKeyTests
{
    [Test]
    public void ReadNeverCreatesAKeyAndRotationIsExplicit()
    {
        using var factory = new TestContentFactory();
        Directory.CreateDirectory(factory.DataRoot);
        Assert.Throws<InvalidDataException>(() => DedicatedAdminKey.Read(factory.DataRoot));
        var key = DedicatedAdminKey.GetOrCreate(factory.DataRoot);
        Assert.That(key, Does.Match("^[A-F0-9]{64}$"));
        Assert.That(DedicatedAdminKey.GetOrCreate(factory.DataRoot), Is.EqualTo(key));
        var replacement = DedicatedAdminKey.GetOrCreate(factory.DataRoot, regenerate: true);
        Assert.That(replacement, Is.Not.EqualTo(key));
        Assert.That(DedicatedAdminKey.Read(factory.DataRoot), Is.EqualTo(replacement));
        if (!OperatingSystem.IsWindows())
            Assert.That(File.GetUnixFileMode(Path.Combine(factory.DataRoot, "admin-key")),
                Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    [Test]
    public void MalformedKeyIsNeverSilentlyReplaced()
    {
        using var factory = new TestContentFactory();
        Directory.CreateDirectory(factory.DataRoot);
        var path = Path.Combine(factory.DataRoot, "admin-key");
        File.WriteAllText(path, new string('z', 64));
        Assert.Throws<InvalidDataException>(() => DedicatedAdminKey.GetOrCreate(factory.DataRoot));
        Assert.That(File.ReadAllText(path), Is.EqualTo(new string('z', 64)));
    }
}

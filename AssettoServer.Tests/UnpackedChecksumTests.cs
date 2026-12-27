using System.Security.Cryptography;
using AssettoServer.Server;

namespace AssettoServer.Tests;

public sealed class UnpackedChecksumTests
{
    [Test]
    public void HashesAllTopLevelBytesInOrdinalOrderAndRejectsChangedPhysics()
    {
        string data = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(data, "car.ini"), [0x00, 0xFF]);
            File.WriteAllText(Path.Combine(data, "Z.lut"), "Z\r\n");
            File.WriteAllText(Path.Combine(data, "tyres.ini"), "T");
            Directory.CreateDirectory(Path.Combine(data, "backup"));
            File.WriteAllText(Path.Combine(data, "backup", "car.ini"), "ignored");
            File.WriteAllText(Path.Combine(data, "proview_nodes.ini"), "[NODES]\r\n");
            byte[] bytes = [(byte)'Z', 13, 10, 0, 0xFF, .. "[NODES]\r\nT"u8];
            byte[] expected = MD5.HashData(bytes);
            Assert.That(ChecksumManager.CalculateUnpackedChecksum(data), Is.EqualTo(expected));

            File.WriteAllText(Path.Combine(data, "tyres.ini"), "different");
            Assert.That(ChecksumManager.CalculateUnpackedChecksum(data), Is.Not.EqualTo(expected));
        }
        finally
        {
            Directory.Delete(data, true);
        }
    }
}

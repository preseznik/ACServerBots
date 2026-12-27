using System.Text;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.Server.Ai.Physics;

namespace AssettoServer.RaceControl.Core.Staging;

// AC writes this visual index on first load. Later joins include it in the checksum.
internal static class ProviewNodes
{
    public static byte[]? Generate(AcCar car, string data, string skin)
    {
        string lods = Path.Combine(data, "lods.ini");
        string model = File.Exists(lods)
            ? IniDocument.Load(lods).Get("LOD_0", "FILE")?.Split(';')[0].Trim() ?? $"{car.Id}.kn5"
            : $"{car.Id}.kn5";
        if (Path.GetFileName(model) != model || !model.EndsWith(".kn5", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Invalid LOD_0 model for {car.Id}.");
        string path = Path.Combine(car.RootPath, model);
        if (!File.Exists(path)) return null;
        var nodes = Kn5CollisionReader.Read(path, _ => false, hierarchyOnly: true).Hierarchy!;
        var hidden = HiddenNodes(car.RootPath, model, skin);
        var text = new StringBuilder("[NODES]\r\n");
        int skipDepth = int.MaxValue;
        foreach (var (name, depth) in nodes)
        {
            if (depth > skipDepth) continue;
            skipDepth = int.MaxValue;
            if (hidden.Any(pattern => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, name)))
            {
                skipDepth = depth;
                continue;
            }
            text.Append('_', (depth - 1) * 4).Append(name).Append("=0\r\n");
        }
        // AC supplies missing suspension transforms even on cars with no animated suspension.
        foreach (string name in new[] { "SUSP_LF", "SUSP_RF", "SUSP_LR", "SUSP_RR" })
            if (!nodes.Any(node => node.Name == name))
                text.Append(name).Append("=0\r\n");
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private static List<string> HiddenNodes(string root, string model, string skin)
    {
        string config = Path.Combine(root, "extension", "ext_config.ini");
        var hidden = new List<string>();
        if (!File.Exists(config)) return hidden;
        foreach (var section in IniDocument.Load(config).Sections)
        {
            if (!section.Name.StartsWith("MODEL_REPLACEMENT_", StringComparison.OrdinalIgnoreCase)
                || !model.Equals(section.Get("FILE"), StringComparison.OrdinalIgnoreCase)
                || section.Get("ACTIVE") == "0" || section.Get("HIDE") is not { } hide)
                continue;
            if (section.Get("SKINS") is { } skins
                && !skins.Split(',', StringSplitOptions.TrimEntries).Contains(skin, StringComparer.OrdinalIgnoreCase))
                continue;
            foreach (string pattern in hide.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                hidden.Add(pattern.Replace('?', '*'));
        }
        return hidden;
    }
}

namespace AssettoServer.RaceControl.Core.Infrastructure;

public sealed class AdvancedDiagnosticLog(RaceControlPaths paths)
{
    private const int MaxBytes = 256 * 1024;
    public const string FileName = "race-control-diagnostics.log";
    public bool Enabled { get; set; }

    // Callers supply fixed event names, state values and error codes, never raw user data.
    public bool TryWrite(string entry)
    {
        if (!Enabled)
            return true;

        try
        {
            paths.RequireInsidePackage(paths.LogsDirectory);
            Directory.CreateDirectory(paths.LogsDirectory);
            using var file = new FileStream(Path.Combine(paths.LogsDirectory, FileName),
                FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            if (file.Length >= MaxBytes)
                file.SetLength(0);
            file.Position = file.Length;
            using var writer = new StreamWriter(file);
            writer.WriteLine($"[{DateTimeOffset.UtcNow:O}] {entry}");
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

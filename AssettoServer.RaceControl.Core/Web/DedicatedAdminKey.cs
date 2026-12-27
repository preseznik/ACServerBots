using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace AssettoServer.RaceControl.Core.Web;

public static class DedicatedAdminKey
{
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.Create), "RaceControl.Dedicated");

    public static string Read(string directory)
    {
        var file = new FileInfo(Path.Combine(directory, "admin-key"));
        if (!file.Exists || file.Length is < 64 or > 66 || file.LinkTarget != null)
            throw new InvalidDataException("No valid admin-key file in the selected directory.");
        var key = File.ReadAllText(file.FullName).TrimEnd('\r', '\n');
        return key.Length == 64 && key.All(Uri.IsHexDigit) ? key
            : throw new InvalidDataException("Expected 64 hexadecimal digits in admin-key.");
    }

    public static string GetOrCreate(string directory, bool regenerate = false)
    {
        var path = Path.Combine(directory, "admin-key");
        if (!regenerate && File.Exists(path)) return Read(directory);
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        WritePrivate(path, Encoding.ASCII.GetBytes(key + "\n"), regenerate);
        return key;
    }

    // Apply permissions before writing any key material. Replace only complete files.
    public static void WritePrivate(string path, byte[] bytes, bool replace = true)
    {
        var tmp = new FileInfo(path + "." + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = CreatePrivate(tmp)) stream.Write(bytes);
            File.Move(tmp.FullName, path, replace);
        }
        finally { File.Delete(tmp.FullName); }
    }

    private static FileStream CreatePrivate(FileInfo file)
    {
        if (!OperatingSystem.IsWindows())
            return new FileStream(file.FullName, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });

        using var user = WindowsIdentity.GetCurrent();
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(user.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        return file.Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, acl);
    }
}

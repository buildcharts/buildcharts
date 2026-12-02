using System;
using System.IO;
using System.Text;

namespace BuildCharts.Tool.Plugins.Helpers;

public static class SecretFileHelper
{
    private const UnixFileMode SECRET_MODE = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static void Copy(string sourcePath, string destinationPath)
    {
        // Open the source first so an unreadable source cannot leave an empty secret behind.
        using var source = File.OpenRead(sourcePath);
        Write(destinationPath, source.CopyTo);
    }

    public static void RestrictPermissions(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget != null)
        {
            throw new IOException("A credential file must not be a symbolic link.");
        }
        if (file.Exists && !OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, SECRET_MODE);
        }
    }

    public static void WriteAllText(string path, string value)
    {
        Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            writer.Write(value);
        });
    }

    private static void Write(string path, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        // Repair older outputs before any new credential data is written.
        RestrictPermissions(path);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = SECRET_MODE;
            }
            using (var stream = new FileStream(temporaryPath, options))
            {
                // UnixCreateMode is filtered through umask. Set the exact owner permissions.
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(stream.SafeFileHandle, SECRET_MODE);
                }
                write(stream);
            }
            // Publish only a complete file, retaining the temporary file's private mode.
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}

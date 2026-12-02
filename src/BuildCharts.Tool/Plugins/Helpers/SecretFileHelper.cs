using System;
using System.IO;
using System.Text;

namespace BuildCharts.Tool.Plugins.Helpers;

internal static class SecretFileHelper
{
    private const UnixFileMode SECRET_MODE = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static void Copy(string sourcePath, string destinationPath)
    {
        using var source = File.OpenRead(sourcePath);
        Write(destinationPath, source.CopyTo);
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
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}

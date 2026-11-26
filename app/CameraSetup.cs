using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;

namespace Camplay;

internal static class CameraSetup
{
    public const string InstallArgument = "--install-camera";
    public const string RemoveArgument = "--remove-camera";
    private const string ClassId = "{F4A87AA9-065F-49EA-A557-EA0BAE358344}";
    private const string Classes = @"SOFTWARE\Classes\CLSID\";
    private const string CaptureCategory = @"{860BB310-5D01-11D0-BD3B-00A0C911CE86}\Instance\";
    private const string FileName = "CamplayCamera.dll";

    public static (bool HasRegistration, bool IsInstalled) Status()
    {
        using var server = Registry.LocalMachine.OpenSubKey(Classes + ClassId + @"\InprocServer32");
        using var device = Registry.LocalMachine.OpenSubKey(Classes + CaptureCategory + ClassId);
        var path = server?.GetValue(null) as string;
        return (server != null || device != null, device != null && File.Exists(path));
    }

    public static async Task<int> InstallAsync()
    {
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            Arguments = InstallArgument,
            UseShellExecute = true,
            Verb = "runas"
        }) ?? throw new InvalidOperationException("Could not start Camplay setup.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    // This entry point runs in the administrator process and installs the DLL
    // embedded in this build. The registered path is independent of the EXE.
    public static int RunElevated(bool remove)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Camplay", "Virtual Camera");
            var path = Path.Combine(folder, FileName);
            using var stream = typeof(CameraSetup).Assembly.GetManifestResourceStream(FileName)
                ?? throw new InvalidOperationException("The virtual camera is missing from this build.");
            using var content = new MemoryStream();
            stream.CopyTo(content);
            var bytes = content.ToArray();
            Directory.CreateDirectory(folder);
            if (!File.Exists(path) || !SHA256.HashData(bytes).AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))))
            {
                var staged = Path.Combine(folder, Path.GetRandomFileName());
                try
                {
                    File.WriteAllBytes(staged, bytes);
                    File.Move(staged, path, overwrite: true);
                }
                finally { File.Delete(staged); }
            }

            var registration = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "regsvr32.exe"))
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            registration.ArgumentList.Add("/s");
            if (remove) registration.ArgumentList.Add("/u");
            registration.ArgumentList.Add(path);
            using var process = Process.Start(registration) ?? throw new InvalidOperationException("Windows camera registration could not start.");
            process.WaitForExit();
            if (remove && process.ExitCode == 0) File.Delete(path);
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            return ex.HResult;
        }
    }
}

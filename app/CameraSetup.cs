using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;

namespace Camplay;

internal static class CameraSetup
{
    public const string InstallArgument = "--install-camera";
    public const string RemoveArgument = "--remove-camera";
    public const string InstallUserArgument = "--install-user-camera";
    public const string RemoveUserArgument = "--remove-user-camera";
    public const string UninstallArgument = "--uninstall-cameras";
    private const string Classes = @"SOFTWARE\Classes\CLSID\";
    private const string CaptureCategory = Classes + @"{860BB310-5D01-11D0-BD3B-00A0C911CE86}\Instance";
    private const string FileName = "CamplayCamera.dll";
    private static readonly string MachineFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Camplay", "Virtual Camera");
    private static readonly string UserFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Camplay", "Virtual Camera");
    private static readonly IntPtr ClassesRoot = unchecked((int)0x80000000);

    public static (bool HasRegistration, bool IsInstalled) Status(Guid? id = null)
    {
        var user = Status(Registry.CurrentUser, id ?? OutputTab.FirstId);
        var machine = Status(Registry.LocalMachine, id ?? OutputTab.FirstId);
        return (user.HasRegistration || machine.HasRegistration, user.IsInstalled || machine.IsInstalled);
    }

    private static (bool HasRegistration, bool IsInstalled) Status(RegistryKey hive, Guid id)
    {
        var guid = id.ToString("B");
        using var server = hive.OpenSubKey(Classes + guid + @"\InprocServer32");
        using var device = hive.OpenSubKey(CaptureCategory + "\\" + guid);
        return (server != null || device != null, device != null && File.Exists(server?.GetValue(null) as string));
    }

    public static async Task<int> ChangeAsync(OutputTab tab, bool remove = false)
    {
        var systemWide = Status(Registry.LocalMachine, tab.Id).HasRegistration;
        if (remove && systemWide && Status(Registry.CurrentUser, tab.Id).HasRegistration)
        {
            var code = await ChangeInProcessAsync(tab, RemoveUserArgument, elevated: false);
            if (code != 0) return code;
        }
        var argument = systemWide
            ? (remove ? RemoveArgument : InstallArgument)
            : (remove ? RemoveUserArgument : InstallUserArgument);
        return await ChangeInProcessAsync(tab, argument, systemWide);
    }

    private static async Task<int> ChangeInProcessAsync(OutputTab tab, string argument, bool elevated)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = elevated, CreateNoWindow = !elevated };
        if (elevated) start.Verb = "runas";
        start.ArgumentList.Add(argument);
        start.ArgumentList.Add(tab.Id.ToString("D"));
        start.ArgumentList.Add(tab.Number.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Camplay setup.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    public static int RunElevated(bool remove, Guid id, int number, bool all = false)
    {
        if (!OutputTab.IsOutputId(id) || (id == OutputTab.FirstId ? number != 1 : number < 2)) return 87;
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
        return Register(remove, id, number, all ? RegisteredOutputs(Registry.LocalMachine, MachineFolder) : null, currentUser: false);
    }

    public static int RunUser(bool remove, Guid id, int number)
    {
        if (!OutputTab.IsOutputId(id) || (id == OutputTab.FirstId ? number != 1 : number < 2)) return 87;
        return Register(remove, id, number, null, currentUser: true);
    }

    public static int Uninstall()
    {
        var user = RegisteredOutputs(Registry.CurrentUser, UserFolder);
        if (user.Count > 0)
        {
            var result = Register(true, OutputTab.FirstId, 1, user, currentUser: true);
            if (result != 0) return result;
        }
        if (RegisteredOutputs(Registry.LocalMachine, MachineFolder).Count == 0) return 0;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                Arguments = RemoveArgument, UseShellExecute = true, Verb = "runas"
            }) ?? throw new InvalidOperationException("Could not start Camplay setup.");
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return ex.HResult; }
    }

    private static int Register(bool remove, Guid id, int number, List<Guid>? all, bool currentUser)
    {
        try
        {
            var module = NativeLibrary.Load(DeployCamera(currentUser ? UserFolder : MachineFolder));
            try
            {
                int Apply()
                {
                    if (!remove) return Get<RegisterOutput>(module, "CamplayRegisterOutput")(in id, OutputTab.DeviceNameFor(number));
                    var unregister = Get<UnregisterOutput>(module, "CamplayUnregisterOutput");
                    if (all == null) return unregister(in id);
                    foreach (var registered in all)
                    {
                        var result = unregister(in registered);
                        if (result != 0) return result;
                    }
                    return 0;
                }

                if (!currentUser) return Apply();

                // This is a short-lived helper process. DirectShow's registrar
                // writes to HKCR, so direct its writes to this user's classes.
                using var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");
                var overrideError = RegOverridePredefKey(ClassesRoot, classes.Handle.DangerousGetHandle());
                if (overrideError != 0) return overrideError;
                try { return Apply(); }
                finally { RegOverridePredefKey(ClassesRoot, IntPtr.Zero); }
            }
            finally { NativeLibrary.Free(module); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return ex.HResult;
        }
    }

    private static string DeployCamera(string folder)
    {
        using var stream = typeof(CameraSetup).Assembly.GetManifestResourceStream(FileName)
            ?? throw new InvalidOperationException("The virtual camera is missing from this build.");
        using var content = new MemoryStream();
        stream.CopyTo(content);
        var bytes = content.ToArray();
        var hash = SHA256.HashData(bytes);
        // OBS can keep the existing DLL open. New registrations target the new file.
        var path = Path.Combine(folder, $"CamplayCamera-{Convert.ToHexString(hash.AsSpan(0, 8))}.dll");
        Directory.CreateDirectory(folder);
        if (File.Exists(path) && hash.AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(path)))) return path;
        var staged = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(staged, bytes);
            File.Move(staged, path, overwrite: true);
        }
        finally { File.Delete(staged); }
        return path;
    }

    private static List<Guid> RegisteredOutputs(RegistryKey hive, string folder)
    {
        using var category = hive.OpenSubKey(CaptureCategory);
        var result = new List<Guid>();
        if (Status(hive, OutputTab.FirstId).HasRegistration) result.Add(OutputTab.FirstId);
        foreach (var key in category?.GetSubKeyNames() ?? [])
        {
            if (!Guid.TryParse(key, out var id) || id == OutputTab.FirstId || !OutputTab.IsOutputId(id)) continue;
            using var server = hive.OpenSubKey(Classes + key + @"\InprocServer32");
            if (server?.GetValue(null) is string path &&
                string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(path).StartsWith("CamplayCamera-", StringComparison.OrdinalIgnoreCase)) result.Add(id);
        }
        return result;
    }

    private static T Get<T>(IntPtr library, string symbol) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, symbol));

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int RegisterOutput(in Guid id, [MarshalAs(UnmanagedType.LPWStr)] string name);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UnregisterOutput(in Guid id);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int RegOverridePredefKey(IntPtr key, IntPtr replacement);
}

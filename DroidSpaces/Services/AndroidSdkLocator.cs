namespace DroidSpaces.Services;

public sealed record AndroidSdkTools(
    string Root,
    string? Adb,
    string? Emulator,
    string? AvdManager,
    string? SdkManager)
{
    public bool HasAdb => Adb is not null;
    public bool HasEmulator => Emulator is not null;
    public bool HasAvdManager => AvdManager is not null;
    public bool CanManageAvds => HasEmulator && HasAvdManager;
}

public static class AndroidSdkLocator
{
    public static string? FindSdkRoot()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
            Environment.GetEnvironmentVariable("ANDROID_HOME"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk")
        };
        return candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path));
    }

    public static AndroidSdkTools Inspect(string? root)
    {
        string sdkRoot;
        try { sdkRoot = string.IsNullOrWhiteSpace(root) ? "" : Path.GetFullPath(root.Trim().Trim('"')); }
        catch { return new AndroidSdkTools("", null, null, null, null); }
        if (sdkRoot.Length == 0 || !Directory.Exists(sdkRoot))
            return new AndroidSdkTools(sdkRoot, null, null, null, null);

        var adb = Existing(Path.Combine(sdkRoot, "platform-tools", "adb.exe"));
        var emulator = Existing(Path.Combine(sdkRoot, "emulator", "emulator.exe"));
        var cmdLineRoots = new List<string>();
        var latest = Path.Combine(sdkRoot, "cmdline-tools", "latest", "bin");
        if (Directory.Exists(latest)) cmdLineRoots.Add(latest);
        var commandLineTools = Path.Combine(sdkRoot, "cmdline-tools");
        if (Directory.Exists(commandLineTools))
        {
            cmdLineRoots.AddRange(Directory.GetDirectories(commandLineTools)
                .Where(path => !Path.GetFileName(path).Equals("latest", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => Path.Combine(path, "bin")));
        }
        cmdLineRoots.Add(Path.Combine(sdkRoot, "tools", "bin"));

        var avdManager = cmdLineRoots.Select(path => Existing(Path.Combine(path, "avdmanager.bat")))
            .FirstOrDefault(path => path is not null);
        var sdkManager = cmdLineRoots.Select(path => Existing(Path.Combine(path, "sdkmanager.bat")))
            .FirstOrDefault(path => path is not null);

        return new AndroidSdkTools(sdkRoot, adb, emulator, avdManager, sdkManager);
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;
}

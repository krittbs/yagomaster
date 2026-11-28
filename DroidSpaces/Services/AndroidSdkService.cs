using System.Diagnostics;
using System.Text.RegularExpressions;
using DroidSpaces.Models;

namespace DroidSpaces.Services;

public sealed class AndroidSdkService
{
    private readonly AndroidSdkTools _tools;

    public AndroidSdkService(string? sdkRoot) => _tools = AndroidSdkLocator.Inspect(sdkRoot);
    public AndroidSdkTools Tools => _tools;

    public async Task<IReadOnlyList<AvdInstance>> GetAvdsAsync(CancellationToken cancellationToken = default)
    {
        Require(_tools.Emulator, "emulator.exe");
        var list = await ProcessRunner.RunAsync(_tools.Emulator!, ["-list-avds"],
            Path.GetDirectoryName(_tools.Emulator), timeoutMilliseconds: 15_000, cancellationToken: cancellationToken);
        EnsureSuccess(list, "Не удалось прочитать список AVD");

        var names = list.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsSafeAvdName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var running = await GetRunningDevicesAsync(cancellationToken);
        foreach (var device in running)
            if (!device.Name.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase) &&
                !names.Contains(device.Name, StringComparer.OrdinalIgnoreCase)) names.Add(device.Name);

        return names.Select(name =>
        {
            var active = running.FirstOrDefault(device => device.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var details = ReadAvdDetails(name);
            return new AvdInstance
            {
                Name = name,
                AndroidVersion = details.Api,
                DeviceModel = details.Model,
                Serial = active?.Serial,
                State = active is null ? AvdState.Stopped : active.IsOnline ? AvdState.Running : AvdState.Offline
            };
        }).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public IReadOnlyList<AndroidSystemImage> GetInstalledImages()
    {
        var root = Path.Combine(_tools.Root, "system-images");
        if (!Directory.Exists(root)) return [];
        var images = new List<AndroidSystemImage>();
        foreach (var apiDirectory in Directory.GetDirectories(root))
        {
            var api = Path.GetFileName(apiDirectory);
            if (!api.StartsWith("android-", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var variantDirectory in Directory.GetDirectories(apiDirectory))
            foreach (var abiDirectory in Directory.GetDirectories(variantDirectory))
            {
                var variant = Path.GetFileName(variantDirectory);
                var abi = Path.GetFileName(abiDirectory);
                var packageId = $"system-images;{api};{variant};{abi}";
                var apiLevel = api.Replace("android-", "", StringComparison.OrdinalIgnoreCase);
                images.Add(new AndroidSystemImage(packageId, $"Android API {apiLevel} · {DisplayVariant(variant)} · {abi}"));
            }
        }
        return images.OrderByDescending(image => ApiNumber(image.PackageId)).ThenBy(image => image.Label).ToList();
    }

    public async Task<IReadOnlyList<AndroidDeviceProfile>> GetDeviceProfilesAsync(CancellationToken cancellationToken = default)
    {
        if (_tools.AvdManager is null) return [];
        var result = await RunBatchAsync(_tools.AvdManager, ["list", "device"], timeoutMilliseconds: 30_000,
            cancellationToken: cancellationToken);
        if (result.ExitCode != 0) return [];
        var profiles = new List<AndroidDeviceProfile>();
        foreach (Match match in Regex.Matches(result.CombinedOutput, "(?im)^\\s*id:\\s*(?:(?<number>\\d+)\\s+or\\s+)?[\\\"'](?<quoted>[^\\\"']+)[\\\"']"))
        {
            var id = match.Groups["number"].Success ? match.Groups["number"].Value : match.Groups["quoted"].Value.Trim();
            if (!IsSafeAvdName(id)) continue;
            var tail = result.CombinedOutput[match.Index..];
            var nameMatch = Regex.Match(tail, "(?im)^\\s*Name:\\s*(.+)$");
            var displayName = nameMatch.Success ? nameMatch.Groups[1].Value.Trim() : match.Groups["quoted"].Value.Trim();
            profiles.Add(new AndroidDeviceProfile(id, displayName));
        }
        return profiles.DistinctBy(profile => profile.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task CreateAvdAsync(string name, AndroidSystemImage image, AndroidDeviceProfile? device,
        CancellationToken cancellationToken = default)
    {
        Require(_tools.AvdManager, "avdmanager.bat");
        if (!IsSafeAvdName(name)) throw new InvalidOperationException("Имя AVD: латинские буквы, цифры, точка, дефис или подчёркивание; до 40 символов.");
        if (!GetInstalledImages().Any(candidate => candidate.PackageId == image.PackageId))
            throw new InvalidOperationException("Выбранный системный образ больше не найден в Android SDK.");
        if (!Regex.IsMatch(image.PackageId, @"^system-images;android-[0-9]+;[A-Za-z0-9_.-]+;[A-Za-z0-9_.-]+$"))
            throw new InvalidOperationException("Некорректный идентификатор образа Android.");

        var existing = await ProcessRunner.RunAsync(_tools.Emulator!, ["-list-avds"], Path.GetDirectoryName(_tools.Emulator),
            timeoutMilliseconds: 15_000, cancellationToken: cancellationToken);
        EnsureSuccess(existing, "Не удалось проверить существующие AVD");
        if (existing.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(line => line.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"AVD с именем «{name}» уже существует.");

        var args = new List<string> { "create", "avd", "-n", name, "-k", image.PackageId };
        if (device is not null && IsSafeAvdName(device.Id)) { args.Add("-d"); args.Add(device.Id); }
        // avdmanager asks whether to create a custom hardware profile when no device ID is supplied.
        var result = await RunBatchAsync(_tools.AvdManager!, args, device is null ? "no\n" : null,
            timeoutMilliseconds: 120_000, cancellationToken: cancellationToken);
        EnsureSuccess(result, "Не удалось создать AVD");
    }

    public async Task DeleteAvdAsync(string name, CancellationToken cancellationToken = default)
    {
        Require(_tools.AvdManager, "avdmanager.bat");
        if (!IsSafeAvdName(name)) throw new InvalidOperationException("Некорректное имя AVD.");
        var result = await RunBatchAsync(_tools.AvdManager!, ["delete", "avd", "-n", name],
            timeoutMilliseconds: 60_000, cancellationToken: cancellationToken);
        EnsureSuccess(result, "Не удалось удалить AVD");
    }

    public void StartAvd(string name)
    {
        Require(_tools.Emulator, "emulator.exe");
        if (!IsSafeAvdName(name)) throw new InvalidOperationException("Некорректное имя AVD.");
        var info = new ProcessStartInfo(_tools.Emulator!)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(_tools.Emulator)!,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("-avd");
        info.ArgumentList.Add(name);
        info.ArgumentList.Add("-no-boot-anim");
        _ = Process.Start(info) ?? throw new InvalidOperationException("Android Emulator не запустился.");
    }

    public async Task StopAvdAsync(AvdInstance instance, CancellationToken cancellationToken = default)
    {
        Require(_tools.Adb, "adb.exe");
        if (string.IsNullOrWhiteSpace(instance.Serial)) throw new InvalidOperationException("Устройство не подключено к ADB.");
        var result = await ProcessRunner.RunAsync(_tools.Adb!, ["-s", instance.Serial, "emu", "kill"],
            Path.GetDirectoryName(_tools.Adb), timeoutMilliseconds: 15_000, cancellationToken: cancellationToken);
        EnsureSuccess(result, "Не удалось остановить эмулятор");
    }

    public async Task RestartAvdAsync(AvdInstance instance, CancellationToken cancellationToken = default)
    {
        await StopAvdAsync(instance, cancellationToken);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var connected = await GetRunningDevicesAsync(cancellationToken);
            if (connected.All(device => !device.Name.Equals(instance.Name, StringComparison.OrdinalIgnoreCase))) break;
            await Task.Delay(700, cancellationToken);
        }
        StartAvd(instance.Name);
    }

    public async Task<string> InstallApkAsync(AvdInstance instance, string apkPath,
        CancellationToken cancellationToken = default)
    {
        Require(_tools.Adb, "adb.exe");
        if (!instance.IsRunning || string.IsNullOrWhiteSpace(instance.Serial))
            throw new InvalidOperationException("Сначала запустите выбранный эмулятор и дождитесь статуса «Запущен».");
        if (!File.Exists(apkPath) || !Path.GetExtension(apkPath).Equals(".apk", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Выберите существующий APK-файл.");
        var result = await ProcessRunner.RunAsync(_tools.Adb!, ["-s", instance.Serial, "install", "-r", apkPath],
            Path.GetDirectoryName(_tools.Adb), timeoutMilliseconds: 180_000, cancellationToken: cancellationToken);
        EnsureSuccess(result, "Не удалось установить APK");
        return result.CombinedOutput;
    }

    public IReadOnlyList<ToolStatus> GetToolStatus()
    {
        var path = string.IsNullOrWhiteSpace(_tools.Root) ? "SDK не выбран" : _tools.Root;
        return
        [
            new ToolStatus("Android SDK", path, Directory.Exists(_tools.Root)),
            new ToolStatus("ADB", _tools.Adb is null ? "platform-tools не найден" : "Готов", _tools.HasAdb),
            new ToolStatus("Emulator", _tools.Emulator is null ? "эмулятор не найден" : "Готов", _tools.HasEmulator),
            new ToolStatus("AVD Manager", _tools.AvdManager is null ? "cmdline-tools не найдены" : "Готов", _tools.HasAvdManager)
        ];
    }

    private async Task<List<RunningDevice>> GetRunningDevicesAsync(CancellationToken cancellationToken)
    {
        if (_tools.Adb is null) return [];
        var start = await ProcessRunner.RunAsync(_tools.Adb, ["start-server"], Path.GetDirectoryName(_tools.Adb),
            timeoutMilliseconds: 15_000, cancellationToken: cancellationToken);
        if (start.ExitCode != 0) return [];
        var devices = await ProcessRunner.RunAsync(_tools.Adb, ["devices", "-l"], Path.GetDirectoryName(_tools.Adb),
            timeoutMilliseconds: 15_000, cancellationToken: cancellationToken);
        if (devices.ExitCode != 0) return [];

        var result = new List<RunningDevice>();
        foreach (var line in devices.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !parts[0].StartsWith("emulator-", StringComparison.OrdinalIgnoreCase)) continue;
            var serial = parts[0];
            var name = serial;
            var online = parts[1] == "device";
            if (online)
            {
                try
                {
                    var avdName = await ProcessRunner.RunAsync(_tools.Adb, ["-s", serial, "emu", "avd", "name"],
                        Path.GetDirectoryName(_tools.Adb), timeoutMilliseconds: 8_000, cancellationToken: cancellationToken);
                    var parsed = avdName.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .FirstOrDefault(line => line.Length > 0 && !line.StartsWith("OK", StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrWhiteSpace(parsed) && IsSafeAvdName(parsed)) name = parsed;
                }
                catch { /* Keep the serial as a visible fallback until the next refresh. */ }
            }
            result.Add(new RunningDevice(name, serial, online));
        }
        return result;
    }

    private (string Api, string Model) ReadAvdDetails(string name)
    {
        var avdRoot = Environment.GetEnvironmentVariable("ANDROID_AVD_HOME");
        if (string.IsNullOrWhiteSpace(avdRoot)) avdRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android", "avd");
        var configPath = Path.Combine(avdRoot, name + ".avd", "config.ini");
        if (!File.Exists(configPath)) return ("—", "Android Virtual Device");
        try
        {
            var settings = File.ReadAllLines(configPath).Select(line => line.Split('=', 2))
                .Where(parts => parts.Length == 2).ToDictionary(parts => parts[0].Trim(), parts => parts[1].Trim(), StringComparer.OrdinalIgnoreCase);
            var image = settings.GetValueOrDefault("image.sysdir.1", "");
            var apiMatch = Regex.Match(image, @"android-([0-9]+)");
            var api = apiMatch.Success ? "API " + apiMatch.Groups[1].Value : "—";
            var model = settings.GetValueOrDefault("hw.device.name", "Android Virtual Device");
            return (api, model.Replace('_', ' '));
        }
        catch { return ("—", "Android Virtual Device"); }
    }

    private static async Task<ProcessResult> RunBatchAsync(string batchFile, IEnumerable<string> arguments,
        string? standardInput = null, int timeoutMilliseconds = 30_000, CancellationToken cancellationToken = default)
    {
        var cmd = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
        var allArguments = new List<string> { "/d", "/c", BuildBatchCommand(batchFile, arguments) };
        return await ProcessRunner.RunAsync(cmd, allArguments, Path.GetDirectoryName(batchFile), standardInput,
            timeoutMilliseconds, cancellationToken);
    }

    private static string BuildBatchCommand(string batchFile, IEnumerable<string> arguments)
    {
        // The dynamic arguments are limited to identifiers from SDK metadata or validated AVD names.
        var parts = new[] { $"call \"{batchFile}\"" }.Concat(arguments.Select(value => $"\"{value.Replace("\"", "") }\""));
        return string.Join(" ", parts);
    }

    private static void Require(string? path, string tool)
    {
        if (path is null) throw new InvalidOperationException($"Не найден {tool}. Укажите папку Android SDK, где установлен этот инструмент.");
    }

    private static void EnsureSuccess(ProcessResult result, string message)
    {
        if (result.ExitCode != 0) throw new InvalidOperationException(result.CombinedOutput.Length == 0 ? message : $"{message}: {result.CombinedOutput}");
    }

    private static bool IsSafeAvdName(string value) => Regex.IsMatch(value, @"^[A-Za-z0-9_.-]{1,40}$");
    private static int ApiNumber(string packageId)
    {
        var match = Regex.Match(packageId, @"android-([0-9]+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var api) ? api : 0;
    }

    private static string DisplayVariant(string variant) => variant switch
    {
        "google_apis" => "Google APIs",
        "google_apis_playstore" => "Google Play",
        "default" => "AOSP",
        _ => variant.Replace('_', ' ')
    };

    private sealed record RunningDevice(string Name, string Serial, bool IsOnline);
}

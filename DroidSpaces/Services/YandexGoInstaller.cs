using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DroidSpaces.Models;

namespace DroidSpaces.Services;

public sealed class YandexGoInstaller
{
    private const string PackageName = "ru.yandex.taxi";
    private const string StoreApi = "https://backapi.rustore.ru/applicationData";
    private const string StoreFileHost = "static.rustore.ru";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _adb;

    public YandexGoInstaller(string adb) => _adb = adb;

    public async Task<(string Version, string Output)> InstallLatestAsync(
        AvdInstance device,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!device.IsRunning || string.IsNullOrWhiteSpace(device.Serial))
            throw new InvalidOperationException("Сначала запустите выбранный эмулятор и дождитесь статуса «Запущен».");

        progress?.Report("Запрашиваю актуальную версию Яндекс Go из RuStore…");
        var app = await GetAsync<StoreEnvelope<AppInfo>>(
            $"{StoreApi}/overallInfo/{PackageName}", cancellationToken);
        if (!string.Equals(app.Code, "OK", StringComparison.OrdinalIgnoreCase) || app.Body is null ||
            !string.Equals(app.Body.PackageName, PackageName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("RuStore не вернул карточку приложения Яндекс Go.");

        var sdkResult = await RunAdbAsync(device, ["shell", "getprop", "ro.build.version.sdk"], cancellationToken);
        if (!int.TryParse(sdkResult.StandardOutput.Trim(), out var sdkVersion))
            throw new InvalidOperationException("Не удалось определить версию Android в эмуляторе.");
        if (app.Body.MinSdkVersion > sdkVersion)
            throw new InvalidOperationException($"Яндекс Go требует Android API {app.Body.MinSdkVersion}, а в этом AVD API {sdkVersion}.");

        var densityResult = await RunAdbAsync(device, ["shell", "wm", "density"], cancellationToken);
        var densityMatch = Regex.Match(densityResult.StandardOutput, @"(?im)^\s*Physical density:\s*(\d+)");
        var density = densityMatch.Success && int.TryParse(densityMatch.Groups[1].Value, out var parsedDensity)
            ? parsedDensity
            : 420;

        var abiResult = await RunAdbAsync(device, ["shell", "getprop", "ro.product.cpu.abilist"], cancellationToken);
        var abis = abiResult.StandardOutput.Trim().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (abis.Length == 0)
            abis = ["x86_64", "x86", "arm64-v8a", "armeabi-v7a"];

        var download = await GetDownloadAsync(app.Body.AppId, sdkVersion, density, abis, cancellationToken);
        if (!string.Equals(download.Code, "OK", StringComparison.OrdinalIgnoreCase) || download.Body?.DownloadUrls is not { Count: > 0 })
            throw new InvalidOperationException(download.Message ?? "RuStore не выдал ссылку на установочный файл.");

        var file = download.Body.DownloadUrls[0];
        if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var fileUri) ||
            fileUri.Scheme != Uri.UriSchemeHttps || !string.Equals(fileUri.Host, StoreFileHost, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("RuStore вернул неожиданный адрес файла; загрузка отменена.");
        if (file.Size is <= 0 or > 500_000_000)
            throw new InvalidOperationException("Размер установочного файла Яндекс Go выглядит некорректно.");

        var tempRoot = Path.Combine(Path.GetTempPath(), "DroidSpaces");
        Directory.CreateDirectory(tempRoot);
        var apkPath = Path.Combine(tempRoot, $"YandexGo-{Guid.NewGuid():N}.apk");
        try
        {
            progress?.Report($"Скачиваю Яндекс Go {app.Body.VersionName} ({file.Size / 1024d / 1024d:0} МБ)…");
            await DownloadApkAsync(fileUri, apkPath, file.Size, cancellationToken);

            progress?.Report("Устанавливаю приложение в эмулятор…");
            var install = await RunAdbAsync(device, ["install", "-r", apkPath], cancellationToken, 240_000);
            if (!install.CombinedOutput.Contains("Success", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("ADB не подтвердил установку: " + install.CombinedOutput.Trim());

            progress?.Report("Проверяю установленный пакет…");
            var verify = await RunAdbAsync(device, ["shell", "pm", "path", PackageName], cancellationToken);
            if (!verify.StandardOutput.Contains("package:", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Установка завершилась, но пакет ru.yandex.taxi не найден в эмуляторе.");

            return (app.Body.VersionName, install.CombinedOutput.Trim());
        }
        finally
        {
            try { if (File.Exists(apkPath)) File.Delete(apkPath); }
            catch { /* A temporary copy can be cleaned up on the next run if the file is locked. */ }
        }
    }

    private static async Task<T> GetAsync<T>(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        AddStoreHeaders(request);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("RuStore вернул пустой ответ.");
    }

    private static async Task<StoreEnvelope<DownloadInfo>> GetDownloadAsync(
        int appId, int sdkVersion, int density, string[] abis, CancellationToken cancellationToken)
    {
        var requestBody = new DownloadRequest(appId, true, density, sdkVersion, true, abis);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{StoreApi}/v2/download-link")
        {
            Content = JsonContent.Create(requestBody, options: JsonOptions)
        };
        AddStoreHeaders(request);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<StoreEnvelope<DownloadInfo>>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("RuStore вернул пустую ссылку на установочный файл.");
    }

    private static void AddStoreHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("ruStoreVerCode", "247");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("DroidSpaces", "0.2"));
    }

    private static async Task DownloadApkAsync(Uri uri, string destination, long expectedSize, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long contentLength && contentLength != expectedSize)
            throw new InvalidOperationException("Размер файла не совпал с метаданными RuStore.");

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
        await source.CopyToAsync(target, 128 * 1024, cancellationToken);
        await target.FlushAsync(cancellationToken);
        if (target.Length != expectedSize)
            throw new InvalidOperationException("Скачивание APK завершилось не полностью.");
    }

    private async Task<ProcessResult> RunAdbAsync(
        AvdInstance device,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        int timeoutMilliseconds = 30_000)
    {
        var adbArgs = new List<string> { "-s", device.Serial! };
        adbArgs.AddRange(arguments);
        var result = await ProcessRunner.RunAsync(_adb, adbArgs, Path.GetDirectoryName(_adb),
            timeoutMilliseconds: timeoutMilliseconds, cancellationToken: cancellationToken);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(result.CombinedOutput.Length == 0 ? "Команда ADB завершилась ошибкой." : result.CombinedOutput.Trim());
        return result;
    }

    private sealed record StoreEnvelope<T>(string? Code, string? Message, T? Body);
    private sealed record AppInfo(int AppId, string? PackageName, string VersionName, int MinSdkVersion);
    private sealed record DownloadRequest(int AppId, bool FirstInstall, int ScreenDensity, int SdkVersion, bool WithoutSplits, string[] SupportedAbis);
    private sealed record DownloadInfo(List<DownloadFile>? DownloadUrls);
    private sealed record DownloadFile(string Url, long Size, string? Hash);
}

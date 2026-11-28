using System.Collections.ObjectModel;
using System.Diagnostics;
using DroidSpaces.Infrastructure;
using DroidSpaces.Models;
using DroidSpaces.Services;
using Microsoft.Win32;

namespace DroidSpaces.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private AndroidSdkService _android;
    private string _sdkPath;
    private string _statusMessage = "Проверяю Android SDK…";
    private string _logText = "DroidSpaces готов к работе. Выберите SDK и обновите список AVD.\n";
    private AvdInstance? _selectedAvd;
    private int _runningCount;

    public ObservableCollection<AvdInstance> Avds { get; } = [];
    public ObservableCollection<ToolStatus> ToolStatuses { get; } = [];
    public ObservableCollection<AndroidSystemImage> SystemImages { get; } = [];

    public string SdkPath
    {
        get => _sdkPath;
        set
        {
            if (!SetProperty(ref _sdkPath, value)) return;
            try { SettingsService.Save(new AppSettings { AndroidSdkPath = value }); }
            catch (Exception ex) { StatusMessage = "Путь выбран, но не сохранён: " + ex.Message; }
            _android = new AndroidSdkService(value);
            UpdateToolStatuses();
            OnPropertyChanged(nameof(SdkSummary));
            OnPropertyChanged(nameof(ImagesSummary));
            RaiseCommandStates();
        }
    }

    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
    public string LogText { get => _logText; private set => SetProperty(ref _logText, value); }
    public AvdInstance? SelectedAvd
    {
        get => _selectedAvd;
        set
        {
            if (!SetProperty(ref _selectedAvd, value)) return;
            RaiseCommandStates();
        }
    }

    public int AvdCount => Avds.Count;
    public int RunningCount => _runningCount;
    public int ImageCount => SystemImages.Count;
    public string SdkSummary => _android.Tools.CanManageAvds ? "Инструменты обнаружены" : "Требуется настройка SDK";
    public string ImagesSummary => ImageCount == 1 ? "1 системный образ" : $"{ImageCount} системных образов";

    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand CreateCommand { get; }
    public AsyncCommand DeleteCommand { get; }
    public AsyncCommand StartCommand { get; }
    public AsyncCommand StopCommand { get; }
    public AsyncCommand RestartCommand { get; }
    public AsyncCommand InstallApkCommand { get; }
    public AsyncCommand InstallYandexGoCommand { get; }
    public RelayCommand BrowseSdkCommand { get; }
    public RelayCommand OpenSdkFolderCommand { get; }

    public MainViewModel()
    {
        var saved = SettingsService.Load();
        _sdkPath = string.IsNullOrWhiteSpace(saved.AndroidSdkPath)
            ? AndroidSdkLocator.FindSdkRoot() ?? ""
            : saved.AndroidSdkPath;
        _android = new AndroidSdkService(_sdkPath);
        RefreshCommand = new AsyncCommand(RefreshAsync);
        CreateCommand = new AsyncCommand(CreateAvdAsync, () => _android.Tools.CanManageAvds);
        DeleteCommand = new AsyncCommand(DeleteAvdAsync, () => SelectedAvd is not null && _android.Tools.HasAvdManager && !SelectedAvd.IsRunning);
        StartCommand = new AsyncCommand(StartAvdAsync, () => SelectedAvd is not null && _android.Tools.HasEmulator && !SelectedAvd.IsRunning);
        StopCommand = new AsyncCommand(StopAvdAsync, () => SelectedAvd?.IsRunning == true && _android.Tools.HasAdb);
        RestartCommand = new AsyncCommand(RestartAvdAsync, () => SelectedAvd?.IsRunning == true && _android.Tools.HasAdb && _android.Tools.HasEmulator);
        InstallApkCommand = new AsyncCommand(InstallApkAsync, () => SelectedAvd?.IsRunning == true && _android.Tools.HasAdb);
        InstallYandexGoCommand = new AsyncCommand(InstallYandexGoAsync, () => SelectedAvd?.IsRunning == true && _android.Tools.HasAdb);
        BrowseSdkCommand = new RelayCommand(BrowseSdk);
        OpenSdkFolderCommand = new RelayCommand(OpenSdkFolder, () => Directory.Exists(SdkPath));
        UpdateToolStatuses();
    }

    public async Task InitializeAsync() => await RefreshAsync();

    private async Task RefreshAsync()
    {
        try
        {
            StatusMessage = "Обновляю список устройств…";
            UpdateToolStatuses();
            var selectedName = SelectedAvd?.Name;
            var imageList = _android.GetInstalledImages();
            SystemImages.Clear();
            foreach (var image in imageList) SystemImages.Add(image);
            if (_android.Tools.HasEmulator)
            {
                var avdList = await _android.GetAvdsAsync();
                Avds.Clear();
                foreach (var avd in avdList) Avds.Add(avd);
            }
            else Avds.Clear();

            _runningCount = Avds.Count(avd => avd.IsRunning);
            OnPropertyChanged(nameof(AvdCount));
            OnPropertyChanged(nameof(RunningCount));
            OnPropertyChanged(nameof(ImageCount));
            OnPropertyChanged(nameof(ImagesSummary));
            SelectedAvd = selectedName is null
                ? Avds.FirstOrDefault()
                : Avds.FirstOrDefault(item => item.Name == selectedName) ?? Avds.FirstOrDefault();
            StatusMessage = _android.Tools.HasEmulator
                ? $"Найдено устройств: {AvdCount} · запущено: {RunningCount}"
                : "Укажите Android SDK с установленным Android Emulator.";
            AppendLog(StatusMessage);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            AppendLog("Ошибка обновления: " + ex.Message);
        }
        RaiseCommandStates();
    }

    private async Task CreateAvdAsync()
    {
        try
        {
            if (!_android.Tools.CanManageAvds) throw new InvalidOperationException("Для создания AVD нужны Android Emulator и Android SDK Command-line Tools.");
            var images = _android.GetInstalledImages();
            if (images.Count == 0)
                throw new InvalidOperationException("В SDK нет системных образов. Установите образ Android через Android Studio → SDK Manager → SDK Platforms, затем повторите.");
            var devices = await _android.GetDeviceProfilesAsync();
            var dialog = new CreateAvdWindow(images, devices) { Owner = System.Windows.Application.Current.MainWindow };
            if (dialog.ShowDialog() != true || dialog.SelectedImage is null) return;
            StatusMessage = $"Создаю {dialog.AvdName}…";
            await _android.CreateAvdAsync(dialog.AvdName, dialog.SelectedImage, dialog.SelectedDevice);
            AppendLog($"Создано виртуальное устройство «{dialog.AvdName}».");
            await RefreshAsync();
            SelectedAvd = Avds.FirstOrDefault(avd => avd.Name == dialog.AvdName);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            AppendLog("Ошибка создания AVD: " + ex.Message);
        }
    }

    private async Task DeleteAvdAsync()
    {
        if (SelectedAvd is null) return;
        var selected = SelectedAvd;
        var answer = System.Windows.MessageBox.Show(
            $"Удалить устройство «{selected.Name}» и его данные? Это действие нельзя отменить.",
            "Удаление AVD", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
        if (answer != System.Windows.MessageBoxResult.Yes) return;
        try
        {
            await _android.DeleteAvdAsync(selected.Name);
            AppendLog($"Удалено устройство «{selected.Name}».");
            SelectedAvd = null;
            await RefreshAsync();
        }
        catch (Exception ex) { StatusMessage = ex.Message; AppendLog("Ошибка удаления AVD: " + ex.Message); }
    }

    private async Task StartAvdAsync()
    {
        if (SelectedAvd is null) return;
        try
        {
            _android.StartAvd(SelectedAvd.Name);
            StatusMessage = $"Запускаю {SelectedAvd.Name}…";
            AppendLog($"Отправлена команда запуска для «{SelectedAvd.Name}». Обновите список через несколько секунд.");
            await Task.Delay(1200);
            await RefreshAsync();
        }
        catch (Exception ex) { StatusMessage = ex.Message; AppendLog("Ошибка запуска: " + ex.Message); }
    }

    private async Task StopAvdAsync()
    {
        if (SelectedAvd is null) return;
        try
        {
            var name = SelectedAvd.Name;
            await _android.StopAvdAsync(SelectedAvd);
            StatusMessage = $"Останавливаю {name}…";
            AppendLog($"Эмулятор «{name}» остановлен.");
            await Task.Delay(700);
            await RefreshAsync();
        }
        catch (Exception ex) { StatusMessage = ex.Message; AppendLog("Ошибка остановки: " + ex.Message); }
    }

    private async Task RestartAvdAsync()
    {
        if (SelectedAvd is null) return;
        try
        {
            var name = SelectedAvd.Name;
            StatusMessage = $"Перезапускаю {name}…";
            await _android.RestartAvdAsync(SelectedAvd);
            AppendLog($"Эмулятор «{name}» перезапускается.");
            await Task.Delay(1200);
            await RefreshAsync();
        }
        catch (Exception ex) { StatusMessage = ex.Message; AppendLog("Ошибка перезапуска: " + ex.Message); }
    }

    private async Task InstallApkAsync()
    {
        if (SelectedAvd is null) return;
        var dialog = new OpenFileDialog
        {
            Title = "Выберите APK для установки",
            Filter = "Android package (*.apk)|*.apk",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(System.Windows.Application.Current.MainWindow) != true) return;
        try
        {
            StatusMessage = $"Устанавливаю {Path.GetFileName(dialog.FileName)}…";
            var output = await _android.InstallApkAsync(SelectedAvd, dialog.FileName);
            StatusMessage = "APK установлен.";
            AppendLog($"{Path.GetFileName(dialog.FileName)} → {SelectedAvd.Name}: {output}");
        }
        catch (Exception ex) { StatusMessage = ex.Message; AppendLog("Ошибка установки APK: " + ex.Message); }
    }

    private async Task InstallYandexGoAsync()
    {
        if (SelectedAvd is null || _android.Tools.Adb is null) return;
        var device = SelectedAvd;
        try
        {
            StatusMessage = "Готовлю установку Яндекс Go…";
            var installer = new YandexGoInstaller(_android.Tools.Adb);
            var progress = new Progress<string>(message => StatusMessage = message);
            var result = await installer.InstallLatestAsync(device, progress);
            StatusMessage = $"Яндекс Go {result.Version} установлен в {device.Name}.";
            AppendLog($"Яндекс Go {result.Version} → {device.Name}: {result.Output}");
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            AppendLog("Ошибка установки Яндекс Go: " + ex.Message);
        }
    }

    private void BrowseSdk()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Выберите корневую папку Android SDK",
            InitialDirectory = Directory.Exists(SdkPath) ? SdkPath : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        if (dialog.ShowDialog(System.Windows.Application.Current.MainWindow) == true) SdkPath = dialog.FolderName;
    }

    private void OpenSdkFolder()
    {
        if (!Directory.Exists(SdkPath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SdkPath}\"") { UseShellExecute = true });
    }

    private void UpdateToolStatuses()
    {
        ToolStatuses.Clear();
        foreach (var status in _android.GetToolStatus()) ToolStatuses.Add(status);
        OnPropertyChanged(nameof(SdkSummary));
        OnPropertyChanged(nameof(ImagesSummary));
        (OpenSdkFolderCommand)?.RaiseCanExecuteChanged();
    }

    private void RaiseCommandStates()
    {
        CreateCommand?.RaiseCanExecuteChanged();
        DeleteCommand?.RaiseCanExecuteChanged();
        StartCommand?.RaiseCanExecuteChanged();
        StopCommand?.RaiseCanExecuteChanged();
        RestartCommand?.RaiseCanExecuteChanged();
        InstallApkCommand?.RaiseCanExecuteChanged();
        InstallYandexGoCommand?.RaiseCanExecuteChanged();
    }

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        LogText = string.IsNullOrWhiteSpace(LogText) ? line + Environment.NewLine : LogText + line + Environment.NewLine;
        if (LogText.Length > 16_000) LogText = LogText[^12_000..];
    }
}

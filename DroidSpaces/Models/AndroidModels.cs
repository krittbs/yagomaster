namespace DroidSpaces.Models;

public enum AvdState
{
    Stopped,
    Running,
    Offline
}

public sealed class AvdInstance
{
    public string Name { get; init; } = "";
    public string AndroidVersion { get; init; } = "—";
    public string DeviceModel { get; init; } = "Android Virtual Device";
    public string? Serial { get; init; }
    public AvdState State { get; init; }
    public bool IsRunning => State == AvdState.Running;
    public string StateLabel => State switch
    {
        AvdState.Running => "Запущен",
        AvdState.Offline => "Офлайн",
        _ => "Остановлен"
    };
    public string SerialLabel => Serial ?? "—";
}

public sealed record AndroidSystemImage(string PackageId, string Label)
{
    public override string ToString() => Label;
}

public sealed record AndroidDeviceProfile(string Id, string Name)
{
    public override string ToString() => Name;
}

public sealed record ToolStatus(string Name, string Detail, bool IsAvailable);

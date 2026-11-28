# DroidSpaces

DroidSpaces is a Windows manager for independent Android Emulator / AVD instances. Each AVD is a separate virtual Android device with its own data image. It is a full virtual device workflow for Windows; it does not create Android native clone profiles on a phone.

## Current MVP

- Detects Android SDK from `ANDROID_SDK_ROOT`, `ANDROID_HOME`, or the standard Windows SDK location.
- Lists AVDs, Android API levels, and running state.
- Creates AVDs from system images already installed in the SDK.
- Starts, stops, restarts, and deletes virtual devices.
- Installs an APK into a selected running emulator through ADB.
- Shows SDK tool availability and an operation log.
- Saves the selected SDK path in `%APPDATA%\DroidSpaces\settings.json`.

## Requirements

- Windows 10 or 11 x64.
- .NET 8 Desktop Runtime (the project builds with the .NET 8 SDK).
- Android SDK containing Android Emulator, Android SDK Platform-Tools, Android SDK Command-line Tools, and at least one installed system image.

Install the Android SDK components through Android Studio's SDK Manager. Then open DroidSpaces and choose the SDK root folder, usually `%LOCALAPPDATA%\Android\Sdk`.

## Build and run

```powershell
dotnet build .\DroidSpaces\DroidSpaces.csproj
```

Run `DroidSpaces\bin\Debug\net8.0-windows\DroidSpaces.exe`.

To create an Android workspace, select **Создать устройство**, give the AVD a name, and choose an installed system image. Start it, wait until its status is **Запущен**, then choose an APK to install.

## Current limits

The first version uses Android Emulator and AVD as the virtualization layer. AVD names cannot yet be renamed in the UI; SDK downloads, backup/restore, resource charts, and physical-phone management are not included yet. System images must be installed before creating an AVD.

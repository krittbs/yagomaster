using System.Text.RegularExpressions;
using System.Windows;
using DroidSpaces.Models;

namespace DroidSpaces;

public partial class CreateAvdWindow : Window
{
    public string AvdName => NameBox.Text.Trim();
    public AndroidSystemImage? SelectedImage => ImageBox.SelectedItem as AndroidSystemImage;
    public AndroidDeviceProfile? SelectedDevice => DeviceBox.SelectedItem is AndroidDeviceProfile profile && profile.Id.Length > 0 ? profile : null;

    public CreateAvdWindow(IReadOnlyList<AndroidSystemImage> images, IReadOnlyList<AndroidDeviceProfile> devices)
    {
        InitializeComponent();
        ImageBox.ItemsSource = images;
        ImageBox.SelectedIndex = 0;
        var profiles = new List<AndroidDeviceProfile> { new("", "Стандартный профиль") };
        profiles.AddRange(devices);
        DeviceBox.ItemsSource = profiles;
        DeviceBox.SelectedIndex = devices.Count > 0 ? 1 : 0;
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        if (!Regex.IsMatch(AvdName, @"^[A-Za-z0-9_.-]{1,40}$"))
        {
            MessageBox.Show(this, "Имя должно содержать латинские буквы, цифры, точку, дефис или подчёркивание (до 40 символов).",
                "Проверьте имя", MessageBoxButton.OK, MessageBoxImage.Information);
            NameBox.Focus();
            return;
        }
        if (SelectedImage is null)
        {
            MessageBox.Show(this, "Выберите установленный системный образ Android.", "Нет образа Android",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }
}

using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using PDFEditor.Services;

namespace PDFEditor;

/// <summary>앱 이름과 버전을 보여 주는 창.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = UpdateChecker.CurrentVersion;
        PlatformText.Text = $"Windows ({RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()})";
        RepositoryText.Text = UpdateChecker.RepositoryUrl.Replace("https://", "", StringComparison.Ordinal);
        ShowIcon();
    }

    /// <summary>실행 파일에 들어 있는 아이콘을 보여 준다.</summary>
    private void ShowIcon()
    {
        if (Environment.ProcessPath is not { } path) return;
        using var icon = System.Drawing.Icon.ExtractIcon(path, 0, 96);
        if (icon is null) return;
        IconImage.Source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
    }

    private void OnOpenRepository(object sender, RoutedEventArgs e) => Explorer.Open(UpdateChecker.RepositoryUrl);
}

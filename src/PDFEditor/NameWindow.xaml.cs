using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace PDFEditor;

/// <summary>한 줄짜리 이름을 묻는 창.</summary>
public partial class NameWindow : Window
{
    private NameWindow(string heading, string label, string initial)
    {
        InitializeComponent();
        Title = heading;
        Heading.Text = heading;
        AutomationProperties.SetName(Input, label);
        Input.Text = initial;
        ConfirmButton.IsEnabled = initial.Trim().Length > 0;
        Input.SelectAll();
    }

    /// <summary>앞뒤 공백을 뺀 이름. 취소하면 null.</summary>
    public static string? Ask(Window? owner, string heading, string label, string initial)
    {
        var window = new NameWindow(heading, label, initial);
        if (owner is { IsVisible: true }) window.Owner = owner;
        return window.ShowDialog() == true ? window.Input.Text.Trim() : null;
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e) => ConfirmButton.IsEnabled = Input.Text.Trim().Length > 0;

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}

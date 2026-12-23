using System.Windows;

namespace PDFEditor;

/// <summary>PDF의 암호를 묻는 창.</summary>
public partial class PasswordWindow : Window
{
    private PasswordWindow(string heading, string message, string confirm)
    {
        InitializeComponent();
        Heading.Text = heading;
        Message.Text = message;
        ConfirmButton.Content = confirm;
    }

    /// <summary>입력한 암호. 취소하면 null.</summary>
    public static string? Ask(Window? owner, string heading, string message, string confirm = "열기")
    {
        var window = new PasswordWindow(heading, message, confirm);
        if (owner is { IsVisible: true }) window.Owner = owner;
        return window.ShowDialog() == true ? window.Input.Password : null;
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}

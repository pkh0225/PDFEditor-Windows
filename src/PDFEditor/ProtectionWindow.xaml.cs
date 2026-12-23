using System.Windows;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>새 암호를 정하거나 지금 암호를 푸는 창.</summary>
public partial class ProtectionWindow : Window
{
    private PasswordChange? _result;

    private ProtectionWindow(bool isProtected)
    {
        InitializeComponent();
        Title = Heading.Text = isProtected ? "암호 변경 또는 해제" : "암호 설정";
        ConfirmButton.Content = isProtected ? "암호 변경" : "암호 설정";
        RemoveButton.Visibility = isProtected ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <param name="isProtected">지금 암호가 걸려 있는가.</param>
    /// <returns>취소하면 null.</returns>
    public static PasswordChange? Ask(Window? owner, bool isProtected)
    {
        var window = new ProtectionWindow(isProtected);
        if (owner is { IsVisible: true }) window.Owner = owner;
        return window.ShowDialog() == true ? window._result : null;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        ConfirmButton.IsEnabled = NewBox.SecurePassword.Length > 0;
        ProblemText.Text = "";
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        string password = NewBox.Password;
        if (!PasswordChange.IsAllowed(password))
        {
            ProblemText.Text = "이 암호는 쓸 수 없습니다. 영문, 숫자, 기호로 32자까지 입력하세요.";
            NewBox.Focus();
            return;
        }
        if (password != RepeatBox.Password)
        {
            ProblemText.Text = "두 칸에 입력한 암호가 다릅니다.";
            RepeatBox.Focus();
            return;
        }
        Finish(new PasswordChange(password));
    }

    private void OnRemove(object sender, RoutedEventArgs e) => Finish(new PasswordChange(null));

    private void Finish(PasswordChange result)
    {
        _result = result;
        DialogResult = true;
    }
}

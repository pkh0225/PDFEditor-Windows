using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace PDFEditor;

/// <summary>단추 이름을 직접 정하는 확인 창.</summary>
public partial class MessageWindow : Window
{
    private int? _choice;

    private MessageWindow(string heading, string message, UIElement? extra, string cancel, string[] choices)
    {
        InitializeComponent();
        Heading.Text = heading;
        Message.Text = message;
        if (extra is not null)
        {
            Extra.Content = extra;
            Extra.Margin = new Thickness(0, 16, 0, 0);
        }
        AutomationProperties.SetHelpText(this, $"{heading}\n{message}");
        for (int index = 0; index < choices.Length; index++) AddButton(choices[index], index, index == 0);
        AddButton(cancel, null, false);
    }

    private void AddButton(string text, int? choice, bool isDefault)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 88,
            Margin = new Thickness(8, 0, 0, 0),
            IsDefault = isDefault,
            IsCancel = choice is null,
        };
        button.Click += (_, _) =>
        {
            _choice = choice;
            Close();
        };
        Buttons.Children.Add(button);
        if (isDefault) Loaded += (_, _) => button.Focus();
    }

    /// <summary>고른 단추의 순서를 돌려준다. 취소하면 null.</summary>
    public static int? Ask(Window? owner, string heading, string message, params string[] choices) =>
        AskWith(owner, heading, message, null, "취소", choices);

    /// <summary>메시지 아래에 선택지를 더 넣거나 취소 단추의 이름을 바꾼다.</summary>
    internal static int? AskWith(Window? owner, string heading, string message, UIElement? extra, string cancel, params string[] choices)
    {
        var window = new MessageWindow(heading, message, extra, cancel, choices);
        if (owner is { IsVisible: true }) window.Owner = owner;
        window.ShowDialog();
        return window._choice;
    }

    public static bool Confirm(Window? owner, string heading, string message, string button) =>
        Ask(owner, heading, message, button) is not null;

    /// <summary>결과를 알린다. 닫기 대신 <paramref name="button"/>을 눌렀으면 true.</summary>
    public static bool Tell(Window? owner, string heading, string message, string button) =>
        AskWith(owner, heading, message, null, "닫기", button) is not null;

    public static void ShowError(Window? owner, string message)
    {
        // 닫힌 창은 메시지 창의 소유자가 될 수 없다.
        if (owner is { IsVisible: true }) MessageBox.Show(owner, message, "PDF 편집기", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(message, "PDF 편집기", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

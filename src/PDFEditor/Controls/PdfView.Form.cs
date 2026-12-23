using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PDFEditor.Pdfium;

namespace PDFEditor.Controls;

/// <summary>양식 입력. 누른 칸 위에 Windows 입력 상자를 겹쳐 놓아 한글 조합과 붙여넣기가 자연스럽게 되게 한다.</summary>
public sealed partial class PdfView
{
    private static readonly Brush FieldBrush = Freeze(new SolidColorBrush(Color.FromArgb(38, 0, 110, 255)));

    /// <summary>칸 위에 겹쳐 놓은 입력 상자.</summary>
    /// <param name="Read">입력 상자에 지금 적혀 있는 값.</param>
    private sealed record FieldEditor(int Page, FormField Field, Control Control, Func<FieldValue> Read);

    private readonly HashSet<PdfDocument> _loadingForms = [];
    private FieldEditor? _editor;
    /// <summary>입력 상자의 내용이 문서와 다른가.</summary>
    private bool _hasPendingInput;

    /// <summary><see cref="HasPendingInput"/>이 바뀌었다.</summary>
    public event EventHandler? PendingInputChanged;

    /// <summary>아직 문서에 넣지 않은 입력이 있는가.</summary>
    public bool HasPendingInput
    {
        get => _hasPendingInput;
        private set
        {
            if (_hasPendingInput == value) return;
            _hasPendingInput = value;
            PendingInputChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>지금 입력하고 있는 칸.</summary>
    internal FormField? EditingField => _editor?.Field;

    internal Control? EditingControl => _editor?.Control;

    protected override int VisualChildrenCount => _editor is null ? 0 : 1;

    protected override Visual GetVisualChild(int index) => _editor?.Control ?? throw new ArgumentOutOfRangeException(nameof(index));

    // ---- 칸 찾기 ----

    /// <summary>문서를 처음 보여 줄 때 양식 칸을 읽어 둔다.</summary>
    private async void EnsureForm(PdfDocument source)
    {
        if (source.FindForm() is not null || !_loadingForms.Add(source)) return;
        try
        {
            if ((await source.ReadFormAsync()).Count > 0) InvalidateVisual();
        }
        catch (Exception ex) when (ex is InvalidDataException or ObjectDisposedException)
        {
            // 양식을 읽지 못해도 페이지는 볼 수 있다. 탭을 닫는 중일 수도 있다.
            Trace.TraceWarning($"양식을 읽지 못했습니다: {ex.Message}");
        }
        finally
        {
            _loadingForms.Remove(source);
        }
    }

    private IEnumerable<FormField> FillableOn(int page) => Host is { CanFill: true } && Tool == EditTool.Select
        ? _pages[page].Source.FindForm()?.On(_pages[page].Index).Where(field => !field.IsReadOnly) ?? [] : [];

    private FormField? FieldAt(int page, Point position) => ToPage(page, position) is not { } point ? null
        : FillableOn(page).LastOrDefault(field =>
            point.X >= field.Box.Left && point.X <= field.Box.Right && point.Y >= field.Box.Bottom && point.Y <= field.Box.Top);

    private FieldValue ValueOf(int page, FormField field) => _pages[page].Fields?.GetValueOrDefault(field.Name) ?? field.Original;

    private void DrawFields(DrawingContext context, int page)
    {
        if (ToScreen(page) is not { } toScreen) return;
        foreach (var field in FillableOn(page)) context.DrawRectangle(FieldBrush, null, Transform(toScreen, field.Box));
    }

    /// <returns>양식 칸을 눌렀으면 true.</returns>
    private bool PressField(int page, Point position)
    {
        if (FieldAt(page, position) is not { } field) return false;
        ClearTextSelection();
        // 마우스 처리가 끝난 뒤에 초점을 옮겨야 화면이 초점을 도로 가져가지 않는다.
        Dispatcher.InvokeAsync(() =>
        {
            if (page >= PageCount || !FillableOn(page).Contains(field)) return;
            if (field.Kind is FieldKind.CheckBox or FieldKind.RadioButton) SetField(page, field, field.Toggle(ValueOf(page, field)));
            else EditField(page, field);
        });
        return true;
    }

    private void SetField(int page, FormField field, FieldValue value)
    {
        if (!value.Equals(ValueOf(page, field))) Host?.SetField(page, field, value);
    }

    // ---- 입력 상자 ----

    internal void EditField(int page, FormField field)
    {
        CommitField();
        CancelDrag();
        _selected = null;
        ClearTextSelection();
        var (control, read) = CreateEditor(page, field);
        AutomationProperties.SetName(control, field.Label);
        // 창 배율이나 테마와 관계없이 종이 위의 글자처럼 보이게 한다.
        control.UseLayoutRounding = true;
        control.LostKeyboardFocus += OnEditorLostFocus;
        control.PreviewKeyDown += OnEditorKeyDown;
        _editor = new FieldEditor(page, field, control, read);
        AddLogicalChild(control);
        AddVisualChild(control);
        Reveal(page, field.Box);
        ArrangeEditor();
        InvalidateVisual();
        control.Focus();
        switch (control)
        {
            case TextBox box:
                box.SelectAll();
                break;
            case PasswordBox password:
                password.SelectAll();
                break;
            case ComboBox combo:
                combo.IsDropDownOpen = true;
                break;
        }
    }

    private (Control Control, Func<FieldValue> Read) CreateEditor(int page, FormField field)
    {
        var value = ValueOf(page, field);
        switch (field.Kind)
        {
            case FieldKind.CheckBox or FieldKind.RadioButton:
                var toggle = new ToggleButton { IsChecked = field.IsOn(value), Style = Find<Style>("FieldToggle") };
                toggle.Click += (_, _) =>
                {
                    SetField(page, field, field.Toggle(ValueOf(page, field)));
                    toggle.IsChecked = field.IsOn(ValueOf(page, field));
                };
                return (toggle, () => ValueOf(page, field));
            case FieldKind.ComboBox:
                var combo = new ComboBox { ItemsSource = field.Options, IsEditable = field.IsEditable, Style = Find<Style>("FieldCombo") };
                if (value.Selected.Count > 0) combo.SelectedIndex = value.Selected[0];
                else if (field.IsEditable) combo.Text = value.Text;
                combo.SelectionChanged += (_, _) => NotePending();
                combo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => NotePending()));
                combo.DropDownClosed += (_, _) =>
                {
                    // 목록에서 고르면 바로 끝낸다.
                    if (!field.IsEditable && HasPendingInput) FinishField();
                };
                return (combo, () => combo.SelectedIndex >= 0
                    ? new FieldValue(field.Options[combo.SelectedIndex]) { Selected = [combo.SelectedIndex] }
                    : field.IsEditable ? new FieldValue(combo.Text) : value);
            case FieldKind.ListBox:
                var list = new ListBox { SelectionMode = field.AllowsMany ? SelectionMode.Multiple : SelectionMode.Single, Style = Find<Style>("FieldList") };
                // 같은 글자의 항목이 있어도 순서로 구분하도록 항목마다 따로 만든다.
                for (int index = 0; index < field.Options.Count; index++)
                {
                    list.Items.Add(new ListBoxItem { Content = field.Options[index], IsSelected = value.Selected.Contains(index), Style = Find<Style>("FieldListItem") });
                }
                list.SelectionChanged += (_, _) => NotePending();
                return (list, () =>
                {
                    int[] selected = [.. Enumerable.Range(0, list.Items.Count).Where(index => list.Items[index] is ListBoxItem { IsSelected: true })];
                    return selected.SequenceEqual(value.Selected) ? value
                        : new FieldValue(selected.Length == 0 ? "" : field.Options[selected[0]]) { Selected = selected };
                });
            default:
                if (field.IsPassword)
                {
                    var password = new PasswordBox { Password = value.Text, MaxLength = field.MaximumLength, Style = Find<Style>("FieldPassword") };
                    password.PasswordChanged += (_, _) => NotePending();
                    return (password, () => new FieldValue(password.Password));
                }
                var box = new TextBox
                {
                    Text = value.Text,
                    MaxLength = field.MaximumLength,
                    AcceptsReturn = field.IsMultiline,
                    TextWrapping = field.IsMultiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    VerticalContentAlignment = field.IsMultiline ? VerticalAlignment.Top : VerticalAlignment.Center,
                    Style = Find<Style>("FieldText"),
                };
                box.TextChanged += (_, _) => NotePending();
                return (box, () => new FieldValue(box.Text.ReplaceLineEndings("\n")));
        }
    }

    private static T? Find<T>(string key) where T : class => Application.Current?.TryFindResource(key) as T;

    private void NotePending()
    {
        if (_editor is { } editor) HasPendingInput = !editor.Read().Equals(ValueOf(editor.Page, editor.Field));
    }

    /// <summary>입력 상자를 페이지의 칸 위에 맞춘다. 스크롤하거나 배율을 바꿔도 따라간다.</summary>
    private void ArrangeEditor()
    {
        if (_editor is not { } editor) return;
        if (editor.Page >= PageCount || ToScreen(editor.Page) is not { } toScreen) return;
        var bounds = Transform(toScreen, editor.Field.Box);
        // 자동 크기는 PDFium처럼 칸 높이에 맞춘다.
        double size = editor.Field.FontSize > 0 ? editor.Field.FontSize
            : editor.Field.IsMultiline || editor.Field.Kind == FieldKind.ListBox ? 12
            : Math.Clamp(Math.Min(editor.Field.Box.Height, editor.Field.Box.Width) * 0.7, 4, 144);
        editor.Control.FontSize = Math.Max(size * ScreenScale(editor.Page), 1);
        editor.Control.Measure(bounds.Size);
        editor.Control.Arrange(bounds);
    }

    // ---- 마치기 ----

    /// <summary>입력한 내용을 문서에 넣고 입력 상자를 닫는다.</summary>
    public void CommitField()
    {
        if (_editor is not { } editor) return;
        var value = editor.Read();
        CloseEditor();
        if (editor.Page < PageCount) SetField(editor.Page, editor.Field, value);
    }

    /// <summary>입력을 마치고 화면으로 초점을 돌려준다.</summary>
    private void FinishField()
    {
        Focus();
        CommitField();
    }

    private void CloseEditor()
    {
        if (_editor is not { } editor) return;
        // 초점을 잃으면서 다시 불리지 않도록 먼저 비운다. 시각 트리에서 빼기 전에는 자식 수가 맞아야 한다.
        editor.Control.LostKeyboardFocus -= OnEditorLostFocus;
        editor.Control.PreviewKeyDown -= OnEditorKeyDown;
        RemoveVisualChild(editor.Control);
        RemoveLogicalChild(editor.Control);
        _editor = null;
        HasPendingInput = false;
        InvalidateVisual();
    }

    private void OnEditorLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_editor is not { } editor || !ReferenceEquals(sender, editor.Control) || editor.Control.IsKeyboardFocusWithin) return;
        // 다른 앱으로 가거나 메뉴를 여는 동안에는 입력을 유지한다.
        if (e.NewFocus is null or MenuItem or MenuBase) return;
        // 초점이 바뀌는 중에 입력 상자를 없애지 않도록 조금 뒤에 마친다.
        Dispatcher.InvokeAsync(() =>
        {
            if (ReferenceEquals(_editor, editor) && !editor.Control.IsKeyboardFocusWithin) CommitField();
        });
    }

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (_editor is not { } editor) return;
        switch (e.Key)
        {
            case Key.Tab:
                e.Handled = true;
                if (!EditNext(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1)) FinishField();
                break;
            case Key.Escape when editor.Control is ComboBox { IsDropDownOpen: true }:
                break;
            case Key.Escape:
                e.Handled = true;
                Focus();
                CloseEditor();
                break;
            case Key.Enter when editor.Control is ComboBox { IsDropDownOpen: true }:
                break;
            case Key.Enter when !editor.Field.IsMultiline:
                e.Handled = true;
                FinishField();
                break;
        }
    }

    /// <summary>다음(1)이나 이전(-1) 칸으로 간다. 입력하던 칸이 없으면 지금 보는 페이지부터 찾는다.</summary>
    /// <returns>더 갈 칸이 없으면 false.</returns>
    private bool EditNext(int direction)
    {
        var fields = Enumerable.Range(0, PageCount).SelectMany(page => FillableOn(page).Select(field => (Page: page, Field: field))).ToList();
        int index;
        if (_editor is { } editor) index = fields.IndexOf((editor.Page, editor.Field)) + direction;
        else if (direction > 0) index = fields.FindIndex(item => item.Page >= CurrentPageIndex);
        else index = fields.FindLastIndex(item => item.Page <= CurrentPageIndex);
        if (index < 0 || index >= fields.Count) return false;
        var (next, target) = fields[index];
        if (ToScreen(next) is null)
        {
            // 아직 보지 않은 페이지다. 좌표를 읽은 뒤에 칸으로 간다.
            CommitField();
            GoToPage(next);
            Focus();
            _ = EditLaterAsync(next, target);
            return true;
        }
        EditField(next, target);
        return true;
    }

    private async Task EditLaterAsync(int page, FormField field)
    {
        try
        {
            var content = _pages[page];
            await content.Source.ReadFactsAsync(content.Index);
            if (page < PageCount && ReferenceEquals(_pages[page].Source, content.Source) && _pages[page].Index == content.Index && IsKeyboardFocused) EditField(page, field);
        }
        catch (Exception ex) when (ex is InvalidDataException or ObjectDisposedException)
        {
            Trace.TraceWarning($"양식 칸으로 가지 못했습니다: {ex.Message}");
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>주석 도구 막대, 입력 창, 주석 목록.</summary>
public partial class DocumentView : IAnnotationHost
{
    private const double SignatureWidth = 180;
    private const double ImageWidth = 240;

    /// <summary>이미지나 서명 도구로 페이지를 누르면 넣을 그림.</summary>
    private AnnotationPicture? _picture;
    /// <summary>스타일 창에 현재 값을 채우는 중인가.</summary>
    private bool _isSyncingStyle;
    /// <summary>단추를 현재 도구에 맞추는 중인가.</summary>
    private bool _isSyncingTool;

    /// <summary>새 주석의 기본 스타일. 모든 창이 함께 쓴다.</summary>
    private AnnotationStyle Defaults => _manager.AnnotationStyle;

    AnnotationStyle IAnnotationHost.Style => Defaults;

    bool IAnnotationHost.CanAnnotate => _model is { Document.CanAnnotate: true, IsBusy: false };

    bool IAnnotationHost.CanFill => _model is { Document.CanFill: true, IsBusy: false };

    async void IAnnotationHost.SetField(int page, FormField field, FieldValue value) => await RunAsync(() => _model.SetField(_model.Pages[page], field, value));

    private void StartAnnotations()
    {
        Viewer.Host = this;
        Viewer.PendingInputChanged += (_, _) => _model.PendingInput = Viewer.HasPendingInput ? Viewer.CommitField : null;
        foreach (var picker in new[] { TextColorBox, InkColorBox, FillColorBox, MarkupColorBox }) picker.ColorPicked += OnStylePicked;
        TextSizeBox.SelectionChanged += OnStylePicked;
        InkWidthBox.SelectionChanged += OnStylePicked;
        AnnotationList.Closed += (_, _) => ShowAnnotationList(false);
        AnnotationList.GoToRequested += (_, row) =>
        {
            // 도구를 켠 채 찾아가면 누를 때 새 주석이 생기므로 선택 도구로 돌아간다.
            SetTool(EditTool.Select);
            Viewer.Select(row.Page.Index, row.Annotation, true);
        };
        AnnotationList.EditRequested += async (_, row) => await EditAsync(row.Page.Index, row.Annotation);
        AnnotationList.DeleteRequested += async (_, row) => await RunAsync(() => _model.RemoveAnnotationAsync(row.Page, row.Annotation));
        // 다른 탭에서 바꾼 기본 색을 보여 준다.
        IsVisibleChanged += (_, _) => ShowToolColor();
        ShowTool();
    }

    // ---- 도구 ----

    private IEnumerable<ToggleButton> ToolButtons => Tools.Children.OfType<ToggleButton>().Where(button => button.Tag is EditTool);

    /// <summary>주석 도구 막대를 펼치거나 접는다.</summary>
    private void OnToolsToggled(object sender, RoutedEventArgs e)
    {
        bool isShown = ToolsButton.IsChecked == true;
        Tools.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        // 도구가 켜진 채 막대가 사라지면 모르고 그릴 수 있으므로 선택 도구로 돌아간다.
        if (!isShown && Viewer.Tool != EditTool.Select) SetTool(EditTool.Select);
    }

    private void SetTool(EditTool tool)
    {
        Viewer.Tool = tool;
        // 터치로 그릴 때 화면이 함께 밀리지 않게 한다.
        Scroller.PanningMode = tool == EditTool.Select ? PanningMode.Both : PanningMode.None;
        ShowTool();
        if (_model.HasDocument) Viewer.Focus();
    }

    private void ShowTool()
    {
        _isSyncingTool = true;
        foreach (var button in ToolButtons) button.IsChecked = Equals(button.Tag, Viewer.Tool);
        _isSyncingTool = false;
        ShowToolColor();
    }

    private void ShowToolColor() => ToolColor.Background = new SolidColorBrush(Defaults.ColorOf(Viewer.Tool));

    private void OnToolUnchecked(object sender, RoutedEventArgs e)
    {
        if (!_isSyncingTool) SetTool(EditTool.Select);
    }

    /// <summary>내레이터 같은 접근성 도구는 Click 없이 상태만 바꾸므로 Checked로 처리한다.</summary>
    private async void OnToolChecked(object sender, RoutedEventArgs e)
    {
        if (_isSyncingTool || sender is not ToggleButton { Tag: EditTool tool }) return;
        // 파일 고르기를 취소하거나 편집이 제한된 문서일 수 있으므로, 실제로 도구를 켤 때까지 단추는 꺼 둔다.
        ShowTool();
        if (tool == EditTool.Signature)
        {
            OpenSignatureMenu();
            return;
        }
        await RunAsync(async () =>
        {
            _model.RequireAnnotating();
            if (tool == EditTool.Image)
            {
                if (await SignatureWindow.PickImageAsync(OwnerWindow, "페이지 위에 올릴 이미지를 선택하세요") is not { } picture) return;
                _picture = picture;
            }
            SetTool(tool);
        });
    }

    private void OpenSignatureMenu()
    {
        if (SignatureButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = SignatureButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async void OnUseSignature(object sender, RoutedEventArgs e) =>
        await ArmSignatureAsync(() => Task.FromResult(_manager.Signatures.Load() ?? DrawSignature()));

    private async void OnDrawSignature(object sender, RoutedEventArgs e) => await ArmSignatureAsync(() => Task.FromResult(DrawSignature()));

    private async void OnPickSignature(object sender, RoutedEventArgs e) => await ArmSignatureAsync(async () =>
        await SignatureWindow.PickImageAsync(OwnerWindow, "서명 이미지를 선택하세요") is { } picture ? _manager.Signatures.Save(picture) : null);

    private AnnotationPicture? DrawSignature() =>
        SignatureWindow.Ask(OwnerWindow) is { } picture ? _manager.Signatures.Save(picture) : null;

    private Task ArmSignatureAsync(Func<Task<AnnotationPicture?>> choose) => RunAsync(async () =>
    {
        _model.RequireAnnotating();
        if (await choose() is not { } picture) return;
        _picture = picture;
        SetTool(EditTool.Signature);
    });

    /// <summary>워터마크나 페이지 번호를 넣는다.</summary>
    public Task AddLabelsAsync(bool isNumber) => RunAsync(async () =>
    {
        _model.RequireAnnotating();
        var selected = SelectedPages;
        if (LabelWindow.Ask(OwnerWindow, isNumber, _model.Pages.Count, selected.Count) is not { } answer) return;
        await _model.AddLabelsAsync(answer.AllPages ? [.. _model.Pages] : selected, answer.Label);
    });

    // ---- 기본 스타일 ----

    private void OnStyleOpened(object sender, EventArgs e)
    {
        _isSyncingStyle = true;
        TextColorBox.SelectedColor = Defaults.TextColor;
        TextSizeBox.ItemsSource = Palette.With(Palette.TextSizes, Defaults.TextSize);
        TextSizeBox.SelectedItem = Defaults.TextSize;
        InkColorBox.SelectedColor = Defaults.InkColor;
        InkWidthBox.ItemsSource = Palette.With(Palette.LineWidths, Defaults.InkWidth);
        InkWidthBox.SelectedItem = Defaults.InkWidth;
        FillColorBox.SelectedColor = Defaults.Fill;
        MarkupColorBox.SelectedColor = Defaults.MarkupColor;
        _isSyncingStyle = false;
    }

    private void OnStylePicked(object? sender, EventArgs e)
    {
        if (_isSyncingStyle) return;
        Defaults.TextColor = TextColorBox.SelectedColor ?? Defaults.TextColor;
        Defaults.TextSize = TextSizeBox.SelectedItem as double? ?? Defaults.TextSize;
        Defaults.InkColor = InkColorBox.SelectedColor ?? Defaults.InkColor;
        Defaults.InkWidth = InkWidthBox.SelectedItem as double? ?? Defaults.InkWidth;
        Defaults.Fill = FillColorBox.SelectedColor;
        Defaults.MarkupColor = MarkupColorBox.SelectedColor ?? Defaults.MarkupColor;
        ShowToolColor();
    }

    // ---- 화면에서 한 편집 ----

    void IAnnotationHost.CancelTool() => SetTool(EditTool.Select);

    async Task IAnnotationHost.PlaceAsync(int page, Point point)
    {
        if (page >= _model.Pages.Count) return;
        var item = _model.Pages[page];
        await RunAsync(async () =>
        {
            _model.RequireAnnotating();
            var content = item.Content;
            var facts = await content.Source.ReadFactsAsync(content.Index);
            var visible = content.VisibleBox(facts.Boxes);
            int turns = content.TurnsFrom(facts.Boxes);
            if (Make(point, turns, visible) is not { } annotation) return;
            annotation = annotation.ClampTo(visible);
            await _model.AddAnnotationAsync(item, annotation);
            // 켜 둔 채로는 누를 때마다 계속 생긴다. 바로 옮길 수 있게 선택 도구로 돌아간다.
            SetTool(EditTool.Select);
            Viewer.Select(item.Index, annotation);
        });
    }

    private Annotation? Make(Point point, int turns, PdfRect visible)
    {
        switch (Viewer.Tool)
        {
            case EditTool.Text:
                if (AnnotationWindow.AskText(OwnerWindow, "텍스트 추가", "페이지에 넣을 내용과 스타일을 정하세요", "", Defaults.TextColor, Defaults.TextSize)
                    is not { } text) return null;
                // 입력 창에서 고른 색과 크기를 다음 텍스트의 기본값으로 기억한다.
                Defaults.TextColor = text.Color;
                Defaults.TextSize = text.Size;
                return AnnotationFactory.Text(text.Text, point, turns, text.Color, text.Size);
            case EditTool.Note:
                return AnnotationWindow.AskNote(OwnerWindow, "메모", "메모 내용을 입력하세요", "") is { } note
                    ? AnnotationFactory.Note(note, point, turns, Defaults.MarkupColor) : null;
            case EditTool.Image or EditTool.Signature when _picture is { } picture:
                return AnnotationFactory.Image(picture, point, turns, visible, Viewer.Tool == EditTool.Image ? ImageWidth : SignatureWidth);
            default:
                return null;
        }
    }

    Task IAnnotationHost.AddAsync(IReadOnlyList<(int Page, Annotation Annotation)> added) => added.Any(item => item.Page >= _model.Pages.Count)
        ? Task.CompletedTask : RunAsync(() => _model.AddAnnotationsAsync([.. added.Select(item => (_model.Pages[item.Page], item.Annotation))]));

    Task IAnnotationHost.ChangeAsync(int page, Annotation annotation, int target, Annotation changed) => ApplyAsync(page, annotation, target, changed);

    private async Task ApplyAsync(int page, Annotation annotation, int target, Annotation changed)
    {
        if (page >= _model.Pages.Count || target >= _model.Pages.Count) return;
        var item = _model.Pages[target];
        await RunAsync(async () =>
        {
            var result = await _model.ChangeAnnotationAsync(_model.Pages[page], annotation, item, changed);
            Viewer.Select(item.Index, result);
        });
    }

    Task IAnnotationHost.DeleteAsync(int page, Annotation annotation) => page >= _model.Pages.Count
        ? Task.CompletedTask : RunAsync(() => _model.RemoveAnnotationAsync(_model.Pages[page], annotation));

    async Task IAnnotationHost.DeletePageAsync()
    {
        if (SelectedPages.Count > 0) await RunAsync(() => DeleteAsync(SelectedPages));
    }

    Task IAnnotationHost.EditAsync(int page, Annotation annotation) => EditAsync(page, annotation);

    private async Task EditAsync(int page, Annotation annotation)
    {
        if (!annotation.CanEdit) return;
        Annotation? changed = null;
        await RunAsync(() =>
        {
            _model.RequireAnnotating();
            changed = AskChange(annotation);
        });
        if (changed is not null && changed != annotation) await ApplyAsync(page, annotation, page, changed);
        Viewer.Focus();
    }

    /// <summary>주석 종류에 맞는 창을 띄운다. 취소하거나 바뀐 것이 없으면 null.</summary>
    private Annotation? AskChange(Annotation annotation)
    {
        switch (annotation)
        {
            case TextAnnotation text:
                if (AnnotationWindow.AskText(OwnerWindow, "텍스트 수정", "내용과 스타일을 수정하세요", text.Content, text.Color, text.FontSize)
                    is not { } typed || typed == (text.Content, text.Color, text.FontSize)) return null;
                return AnnotationFactory.Restyle(text, typed.Text, typed.Color, typed.Size);
            case NoteAnnotation note:
                return AnnotationWindow.AskNote(OwnerWindow, "메모 수정", "메모 내용을 수정하세요", note.Content) is { } content
                    ? note with { Content = content } : null;
            case MarkupAnnotation markup:
                // 불투명한 형광펜은 흰색을 섞어 칠했으므로 섞기 전의 색을 보여 준다.
                bool isSoft = markup is { Subtype: NativeMethods.AnnotationHighlight, Color.A: byte.MaxValue };
                var current = isSoft ? AnnotationFactory.Deepen(markup.Color) : markup.Color;
                if (AnnotationWindow.AskColor(OwnerWindow, "색 변경", "형광펜/밑줄 색을 고르세요", current) is not { } color) return null;
                if ((color.R, color.G, color.B) == (current.R, current.G, current.B)) return null;
                Defaults.MarkupColor = color;
                ShowToolColor();
                if (isSoft) color = AnnotationFactory.Soften(color);
                return markup with { Color = Color.FromArgb(markup.Color.A, color.R, color.G, color.B) };
            case ShapeAnnotation shape:
                if (AnnotationWindow.AskShape(OwnerWindow, "도형 수정", "테두리와 안쪽 색을 수정하세요", shape.Color, shape.Width, shape.Fill)
                    is not { } style) return null;
                return (shape with { Color = style.Color, Width = style.Width, Fill = style.Fill }).FitArrow();
            case InkAnnotation ink:
                string title = ink.Role switch
                {
                    InkRole.Highlight => "형광펜 수정",
                    InkRole.Underline => "밑줄 수정",
                    _ => "손글씨 수정",
                };
                if (AnnotationWindow.AskInk(OwnerWindow, title, "색상과 굵기를 수정하세요", ink.Color, ink.Width) is not { } pen) return null;
                var inkColor = Color.FromArgb(ink.Color.A, pen.Color.R, pen.Color.G, pen.Color.B);
                return inkColor == ink.Color && pen.Width == ink.Width ? null : AnnotationFactory.Restyle(ink, inkColor, pen.Width);
            default:
                return null;
        }
    }

    // ---- 주석 목록 ----

    private async void OnAnnotationListToggled(object sender, RoutedEventArgs e)
    {
        ShowAnnotationList(AnnotationListButton.IsChecked == true);
        await RefreshAnnotationListAsync();
    }

    /// <summary>주석 목록을 열거나 닫았을 때. 창이 최소 너비를 다시 정한다.</summary>
    internal event EventHandler? AnnotationListToggled;

    internal bool IsAnnotationListShown => AnnotationList.Visibility == Visibility.Visible;

    private void ShowAnnotationList(bool isShown)
    {
        AnnotationListButton.IsChecked = isShown;
        AnnotationList.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        LimitSidebar();
        AnnotationListToggled?.Invoke(this, EventArgs.Empty);
        if (!isShown) AnnotationList.Stop();
    }

    private Task RefreshAnnotationListAsync() =>
        AnnotationList.Visibility == Visibility.Visible ? AnnotationList.RefreshAsync([.. _model.Pages]) : Task.CompletedTask;
}

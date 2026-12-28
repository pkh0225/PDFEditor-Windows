using System.Windows.Input;

namespace PDFEditor;

/// <summary>메뉴, 도구 막대, 단축키가 함께 쓰는 명령. <see cref="MainWindow"/>가 처리한다.</summary>
public static class AppCommands
{
    public static RoutedUICommand New { get; } = Create("새 PDF 만들기", nameof(New), new KeyGesture(Key.N, ModifierKeys.Control));
    public static RoutedUICommand NewTab { get; } = Create("새 탭", nameof(NewTab), new KeyGesture(Key.T, ModifierKeys.Control));
    public static RoutedUICommand NewWindow { get; } = Create("새 창", nameof(NewWindow), new KeyGesture(Key.N, ModifierKeys.Control | ModifierKeys.Shift));
    public static RoutedUICommand Open { get; } = Create("열기…", nameof(Open), new KeyGesture(Key.O, ModifierKeys.Control));
    public static RoutedUICommand CloseTab { get; } = Create("탭 닫기", nameof(CloseTab), new KeyGesture(Key.W, ModifierKeys.Control));
    public static RoutedUICommand Save { get; } = Create("저장", nameof(Save), new KeyGesture(Key.S, ModifierKeys.Control));
    public static RoutedUICommand SaveAs { get; } = Create("새 이름으로 저장…", nameof(SaveAs), new KeyGesture(Key.S, ModifierKeys.Control | ModifierKeys.Shift));
    public static RoutedUICommand ExportPdf { get; } = Create("선택한 페이지를 PDF로 저장…", nameof(ExportPdf), new KeyGesture(Key.E, ModifierKeys.Control));
    public static RoutedUICommand ExportImages { get; } = Create("페이지를 이미지로 저장…", nameof(ExportImages), new KeyGesture(Key.E, ModifierKeys.Control | ModifierKeys.Shift));
    public static RoutedUICommand Split { get; } = Create("PDF 자동 분할…", nameof(Split));
    public static RoutedUICommand SaveCompressed { get; } = Create("용량 줄여 저장…", nameof(SaveCompressed));
    public static RoutedUICommand ChangePassword { get; } = Create("암호 설정…", nameof(ChangePassword));
    public static RoutedUICommand Print { get; } = Create("인쇄…", nameof(Print), new KeyGesture(Key.P, ModifierKeys.Control));
    public static RoutedUICommand Exit { get; } = Create("끝내기", nameof(Exit));

    public static RoutedUICommand Find { get; } = Create("찾기…", nameof(Find), new KeyGesture(Key.F, ModifierKeys.Control));
    public static RoutedUICommand FindNext { get; } = Create("다음 찾기", nameof(FindNext), new KeyGesture(Key.F3), new KeyGesture(Key.G, ModifierKeys.Control));
    public static RoutedUICommand FindPrevious { get; } = Create("이전 찾기", nameof(FindPrevious),
        new KeyGesture(Key.F3, ModifierKeys.Shift), new KeyGesture(Key.G, ModifierKeys.Control | ModifierKeys.Shift));

    public static RoutedUICommand ReadScans { get; } = Create("스캔 글자 읽기…", nameof(ReadScans));

    public static RoutedUICommand AddWatermark { get; } = Create("워터마크…", nameof(AddWatermark));
    public static RoutedUICommand AddNumbers { get; } = Create("페이지 번호…", nameof(AddNumbers));

    public static RoutedUICommand ZoomIn { get; } = Create("확대", nameof(ZoomIn),
        new KeyGesture(Key.OemPlus, ModifierKeys.Control, "Ctrl++"), new KeyGesture(Key.Add, ModifierKeys.Control),
        new KeyGesture(Key.OemPlus, ModifierKeys.Control | ModifierKeys.Shift));
    public static RoutedUICommand ZoomOut { get; } = Create("축소", nameof(ZoomOut),
        new KeyGesture(Key.OemMinus, ModifierKeys.Control, "Ctrl+-"), new KeyGesture(Key.Subtract, ModifierKeys.Control));
    public static RoutedUICommand ActualSize { get; } = Create("실제 크기", nameof(ActualSize),
        new KeyGesture(Key.D0, ModifierKeys.Control, "Ctrl+0"), new KeyGesture(Key.NumPad0, ModifierKeys.Control));
    public static RoutedUICommand FitWidth { get; } = Create("창 너비에 맞추기", nameof(FitWidth),
        new KeyGesture(Key.D9, ModifierKeys.Control, "Ctrl+9"), new KeyGesture(Key.NumPad9, ModifierKeys.Control));
    public static RoutedUICommand FitPage { get; } = Create("페이지 전체를 창에 맞추기", nameof(FitPage));
    /// <summary>페이지 맞춤과 너비 맞춤을 번갈아 적용한다. 한글 자판에서는 ₩ 글쇠다.</summary>
    public static RoutedUICommand ToggleFit { get; } = Create("맞춤 방식 바꾸기", nameof(ToggleFit),
        new KeyGesture(Key.Oem5, ModifierKeys.Control, "Ctrl+\\"));

    public static RoutedUICommand NextTab { get; } = Create("다음 탭", nameof(NextTab), new KeyGesture(Key.Tab, ModifierKeys.Control));
    public static RoutedUICommand PreviousTab { get; } = Create("이전 탭", nameof(PreviousTab), new KeyGesture(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift));
    public static RoutedUICommand DetachTab { get; } = Create("탭을 새 창으로 이동", nameof(DetachTab));

    public static RoutedUICommand CheckUpdate { get; } = Create("업데이트 확인…", nameof(CheckUpdate));
    public static RoutedUICommand ToggleUpdateCheck { get; } = Create("실행할 때 업데이트 확인", nameof(ToggleUpdateCheck));
    public static RoutedUICommand UseAsDefault { get; } = Create("PDF 기본 앱으로 사용", nameof(UseAsDefault));
    public static RoutedUICommand About { get; } = Create("PDF 편집기 정보", nameof(About));

    private static RoutedUICommand Create(string text, string name, params InputGesture[] gestures) =>
        new(text, name, typeof(AppCommands), new InputGestureCollection(gestures));
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PDFEditor.Controls;

/// <summary>정해진 색 중 하나를 고르는 견본 목록. 방향키로도 고를 수 있다.</summary>
public partial class ColorPicker : UserControl
{
    /// <param name="Color">null이면 채우지 않는다.</param>
    public sealed record Swatch(string Name, Color? Color)
    {
        public Brush Brush { get; } = Color is { } color ? new SolidColorBrush(color) : Brushes.White;
    }

    private bool _isUpdating;

    public ColorPicker()
    {
        InitializeComponent();
        Loaded += (_, _) => AutomationProperties.SetName(Swatches, AutomationProperties.GetName(this));
        Fill(null);
    }

    /// <summary>사용자가 색을 골랐다.</summary>
    public event EventHandler? ColorPicked;

    /// <summary>"채우지 않음"을 고를 수 있는가.</summary>
    public bool AllowsNone { get; set; }

    /// <summary>고른 색. "채우지 않음"이면 null이다.</summary>
    public Color? SelectedColor
    {
        get => (Swatches.SelectedItem as Swatch)?.Color;
        set => Fill(value);
    }

    private void Fill(Color? selected)
    {
        List<Swatch> items = [.. Palette.Colors.Select(item => new Swatch(item.Name, item.Color))];
        if (AllowsNone) items.Insert(0, new Swatch("채우지 않음", null));
        // 다른 앱에서 정한 색도 잃지 않게 끝에 보여 준다.
        if (selected is { } color && !items.Any(item => item.Color == color)) items.Add(new Swatch("현재 색", color));
        _isUpdating = true;
        Swatches.ItemsSource = items;
        Swatches.SelectedItem = items.FirstOrDefault(item => item.Color == selected);
        _isUpdating = false;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (!_isUpdating && Swatches.SelectedItem is not null) ColorPicked?.Invoke(this, EventArgs.Empty);
    }
}

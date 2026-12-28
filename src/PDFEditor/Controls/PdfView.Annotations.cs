using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PDFEditor.Pdfium;

namespace PDFEditor.Controls;

/// <summary>주석 만들기, 선택, 이동, 크기, 회전. 끄는 동안은 화면에만 그리고 놓을 때 한 번 편집한다.</summary>
public sealed partial class PdfView
{
    /// <summary>손잡이를 잡을 수 있는 거리(DIP).</summary>
    private const double HandleReach = 12;
    private const double RotateHandleDistance = 22;
    /// <summary>주석 옆을 눌러도 잡히는 거리(pt).</summary>
    private const double HitTolerance = 4;

    public static readonly DependencyProperty SelectionBrushProperty = DependencyProperty.Register(
        nameof(SelectionBrush), typeof(Brush), typeof(PdfView),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    private enum DragMode
    {
        Draw,
        Shape,
        Move,
        Scale,
        Rotate,
    }

    private sealed class Drag(DragMode mode, int page, Point start, Point startOnScreen)
    {
        public DragMode Mode { get; } = mode;
        public int Page { get; } = page;
        /// <summary>누른 자리의 페이지 좌표.</summary>
        public Point Start { get; } = start;
        public Point StartOnScreen { get; } = startOnScreen;
        public List<Point> Points { get; } = [start];
        /// <summary>고치는 주석. 새로 만들면 null이다.</summary>
        public Annotation? Original { get; init; }
        /// <summary>끌기 시작하기 전의 페이지 그림. 모양을 모르는 주석은 여기에서 오려 보여 준다.</summary>
        public Rendered? Image { get; set; }
        public bool HasMoved { get; set; }
        public Annotation? Ghost { get; set; }
        public int GhostPage { get; set; } = page;
        /// <summary>마우스를 놓아 편집을 적용하는 중이다.</summary>
        public bool IsCommitting { get; set; }
    }

    private readonly HashSet<PageContent> _loadingFacts = [];
    /// <summary>파일에서 꺼낸 이미지 주석의 그림. 크기를 조절하는 동안 보여 준다.</summary>
    private readonly ConditionalWeakTable<Annotation, AnnotationPicture> _pictures = [];
    private (int Page, Annotation Annotation)? _selected;
    private Drag? _drag;
    /// <summary>끌고 있는 주석을 뺀 페이지. 원래 자리에 주석이 겹쳐 보이지 않게 한다.</summary>
    private (int Page, PageContent Content)? _lifted;
    private EditTool _tool;

    public IAnnotationHost? Host { get; set; }

    public Brush SelectionBrush
    {
        get => (Brush)GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    public EditTool Tool
    {
        get => _tool;
        set
        {
            // 글자를 따라 칠하던 중이면 고르던 자리를 남기지 않는다.
            if (IsMarking && _textAnchor is not null) ClearTextSelection();
            _tool = value;
            if (value != EditTool.Select)
            {
                CommitField();
                _selected = null;
                ClearTextSelection();
            }
            CancelDrag();
            Cursor = value == EditTool.Select ? null : Cursors.Cross;
            InvalidateVisual();
        }
    }

    /// <summary>고른 주석.</summary>
    public Annotation? SelectedAnnotation => _selected?.Annotation;

    /// <summary>주석만 바뀐 페이지 목록으로 바꾼다. 보던 자리와 배율은 그대로다.</summary>
    public void UpdateAnnotations(IReadOnlyList<PageContent> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        PageContent[] before = [.. Enumerable.Range(0, PageCount).Select(Shown)];
        _lifted = null;
        if (_drag is { IsCommitting: true }) _drag.Ghost = null;
        else CancelDrag();
        _pages = pages;
        for (int page = 0; page < Math.Min(before.Length, pages.Count); page++) Carry(before[page], pages[page]);
        KeepSelection();
        InvalidateVisual();
        UpdateRenders();
    }

    /// <summary>주석을 고른다. 화면에 보이지 않으면 <paramref name="reveals"/>일 때 그 자리로 옮긴다.</summary>
    public void Select(int page, Annotation annotation, bool reveals = false)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (page < 0 || page >= PageCount || !AnnotationsOf(_pages[page]).Any(item => ReferenceEquals(item, annotation))) return;
        ClearTextSelection();
        _selected = (page, annotation);
        LoadPicture(_pages[page], annotation);
        InvalidateVisual();
        if (reveals) Reveal(page, annotation.Bounds);
    }

    public bool IsPageVisible(int page) => page >= 0 && page < PageCount && PageRect(page).IntersectsWith(new Rect(_viewport));

    private void KeepSelection()
    {
        if (_selected is { } selected && (selected.Page >= PageCount
            || !AnnotationsOf(_pages[selected.Page]).Any(item => ReferenceEquals(item, selected.Annotation)))) _selected = null;
    }

    // ---- 페이지와 좌표 ----

    /// <summary>화면에 그릴 페이지. 끌고 있는 주석은 빠져 있다.</summary>
    private PageContent Shown(int page) => _lifted is { } lifted && lifted.Page == page ? lifted.Content : _pages[page];

    private static IReadOnlyList<Annotation> AnnotationsOf(PageContent page) =>
        page.Annotations ?? page.Source.FindFacts(page.Index)?.Annotations ?? [];

    private Matrix? ToScreen(int page) =>
        _pages[page].Source.FindFacts(_pages[page].Index) is { } facts ? _pages[page].ToScreen(facts.Boxes, PageRect(page)) : null;

    private static Rect Transform(Matrix matrix, PdfRect box) =>
        new(matrix.Transform(new Point(box.Left, box.Bottom)), matrix.Transform(new Point(box.Right, box.Top)));

    private Point? ToPage(int page, Point position)
    {
        if (ToScreen(page) is not { HasInverse: true } matrix) return null;
        matrix.Invert();
        return matrix.Transform(position);
    }

    private PdfRect? VisibleBox(int page) =>
        _pages[page].Source.FindFacts(_pages[page].Index) is { } facts ? _pages[page].VisibleBox(facts.Boxes) : null;

    private int? PageUnder(Point position)
    {
        if (PageCount == 0) return null;
        int page = PageAt(position);
        return PageRect(page).Contains(position) ? page : null;
    }

    /// <summary>페이지를 처음 보여 줄 때 주석 정보를 읽어 둔다. 그래야 바로 고를 수 있다.</summary>
    private async void EnsureFacts(PageContent page)
    {
        if (page.Source.FindFacts(page.Index) is not null || !_loadingFacts.Add(page)) return;
        try
        {
            await page.Source.ReadFactsAsync(page.Index);
            InvalidateVisual();
        }
        catch (Exception ex) when (ex is InvalidDataException or ObjectDisposedException)
        {
            // 주석을 읽지 못해도 페이지는 볼 수 있다. 탭을 닫는 중일 수도 있다.
            Trace.TraceWarning($"주석을 읽지 못했습니다: {ex.Message}");
        }
        finally
        {
            _loadingFacts.Remove(page);
        }
    }

    private async void LoadPicture(PageContent page, Annotation annotation)
    {
        if (annotation is not ImageAnnotation { Picture: null, Origin: { } order } || _pictures.TryGetValue(annotation, out _)) return;
        try
        {
            if (await Task.Run(() => page.Source.ReadPicture(page.Index, order)) is { } picture) _pictures.AddOrUpdate(annotation, picture);
        }
        catch (Exception ex) when (ex is InvalidDataException or ObjectDisposedException)
        {
            Trace.TraceWarning($"이미지 주석을 읽지 못했습니다: {ex.Message}");
        }
    }

    /// <summary>
    /// 주석만 다른 페이지로 바뀌면, 새로 그릴 때까지 이전 그림을 계속 보여 주고 더해진 주석은 그 위에 직접 그린다.
    /// </summary>
    private void Carry(PageContent before, PageContent after)
    {
        if (before == after || !before.IsSamePage(after) || !_rendered.TryGetValue(before, out var image)) return;
        if (_rendered.TryGetValue(after, out var existing) && !existing.IsStale) return;
        var known = AnnotationsOf(before).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var annotation in image.Missing) known.Remove(annotation);
        _rendered[after] = image with { IsStale = true, Missing = [.. AnnotationsOf(after).Where(annotation => !known.Contains(annotation))] };
    }

    private void Lift(int page, Annotation annotation)
    {
        var content = _pages[page];
        var without = content with { Annotations = [.. AnnotationsOf(content).Where(item => !ReferenceEquals(item, annotation))] };
        Carry(content, without);
        _lifted = (page, without);
        UpdateRenders();
    }

    private void PutDown()
    {
        if (_lifted is not { } lifted) return;
        _lifted = null;
        if (lifted.Page < PageCount) Carry(lifted.Content, _pages[lifted.Page]);
        UpdateRenders();
    }

    // ---- 그리기 ----

    private void DrawMissing(DrawingContext context, int page, Rendered rendered)
    {
        foreach (var annotation in rendered.Missing) DrawAnnotation(context, page, annotation);
    }

    private void DrawOverlay(DrawingContext context)
    {
        if (_drag is { Ghost: { } ghost } drag)
        {
            context.PushClip(new RectangleGeometry(PageRect(drag.GhostPage)));
            if (!DrawAnnotation(context, drag.GhostPage, ghost)) DrawFromImage(context, drag, ghost);
            context.Pop();
            if (drag.Original is not null) DrawSelection(context, drag.GhostPage, ghost);
        }
        else if (_selected is { } selected && _lifted is null)
        {
            DrawSelection(context, selected.Page, selected.Annotation);
        }
    }

    /// <returns>모양을 몰라 그리지 못했으면 false.</returns>
    private bool DrawAnnotation(DrawingContext context, int page, Annotation annotation)
    {
        if (ToScreen(page) is not { } toScreen) return false;
        if (annotation is ImageAnnotation { Picture: { } picture } image)
        {
            Point[] corners = [.. image.Corners().Select(toScreen.Transform)];
            var across = corners[2] - corners[3];
            var down = corners[0] - corners[3];
            context.PushTransform(new MatrixTransform(across.X, across.Y, down.X, down.Y, corners[3].X, corners[3].Y));
            context.DrawImage(picture.Image, new Rect(0, 0, 1, 1));
            context.Pop();
            return true;
        }
        var art = annotation.Art;
        double scale = PageRect(page).Width / _pages[page].Size.Width;
        foreach (var path in art)
        {
            var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var figure = geometry.Open())
            {
                for (int index = 0; index < path.Steps.Count; index++)
                {
                    var step = path.Steps[index];
                    switch (step.Kind)
                    {
                        case 'M':
                            bool isClosed = path.Steps.Skip(index + 1).TakeWhile(next => next.Kind != 'M').Any(next => next.Kind == 'Z');
                            figure.BeginFigure(toScreen.Transform(step.A), path.Fill is not null, isClosed);
                            break;
                        case 'L':
                            figure.LineTo(toScreen.Transform(step.A), true, path.IsRound);
                            break;
                        case 'C':
                            figure.BezierTo(toScreen.Transform(step.A), toScreen.Transform(step.B), toScreen.Transform(step.C), true, true);
                            break;
                    }
                }
            }
            geometry.Freeze();
            Pen? pen = null;
            if (path.Stroke is { } stroke)
            {
                var cap = path.IsRound ? PenLineCap.Round : PenLineCap.Flat;
                pen = new Pen(new SolidColorBrush(stroke), path.Width * scale)
                {
                    StartLineCap = cap,
                    EndLineCap = cap,
                    LineJoin = path.IsRound ? PenLineJoin.Round : PenLineJoin.Miter,
                };
            }
            context.DrawGeometry(path.Fill is { } fill ? new SolidColorBrush(fill) : null, pen, geometry);
        }
        return art.Count > 0;
    }

    /// <summary>모양을 모르는 주석은 원래 페이지 그림에서 그 부분을 오려 새 자리에 보여 준다.</summary>
    private void DrawFromImage(DrawingContext context, Drag drag, Annotation ghost)
    {
        if (drag.Mode != DragMode.Move || drag.Original is not { } original || drag.Image is not { } image
            || ToScreen(drag.Page) is not { } from || ToScreen(drag.GhostPage) is not { } to) return;
        var source = Transform(from, original.Bounds);
        var target = Transform(to, ghost.Bounds);
        context.PushClip(new RectangleGeometry(target));
        context.PushOpacity(0.8);
        var shown = ImageRect(PageRect(drag.Page), image);
        shown.Offset(target.X - source.X, target.Y - source.Y);
        context.DrawImage(image.Image, shown);
        context.Pop();
        context.Pop();
    }

    private void DrawSelection(DrawingContext context, int page, Annotation annotation)
    {
        if (ToScreen(page) is not { } toScreen) return;
        var pen = new Pen(SelectionBrush, 1.5);
        if (annotation is not BoxAnnotation box)
        {
            pen.DashStyle = new DashStyle([3, 2], 0);
            var bounds = Transform(toScreen, annotation.Bounds);
            bounds.Inflate(2, 2);
            context.DrawRectangle(null, pen, bounds);
            return;
        }
        Point[] corners = [.. box.Corners().Select(toScreen.Transform)];
        for (int index = 0; index < corners.Length; index++) context.DrawLine(pen, corners[index], corners[(index + 1) % corners.Length]);
        if (Host is not { CanAnnotate: true }) return;
        if (box.CanRotate)
        {
            var handle = toScreen.Transform(box.RotateHandle(RotateHandleDistance / ScreenScale(page)));
            context.DrawLine(pen, corners[2] + (corners[3] - corners[2]) / 2, handle);
            context.DrawEllipse(Brushes.White, pen, handle, 5, 5);
        }
        foreach (var corner in corners) context.DrawRectangle(Brushes.White, pen, new Rect(corner.X - 4, corner.Y - 4, 8, 8));
    }

    /// <summary>1pt가 화면에서 차지하는 크기(DIP).</summary>
    private double ScreenScale(int page) => PageRect(page).Width / _pages[page].Size.Width;

    // ---- 찾기 ----

    /// <summary>누른 자리의 맨 위 주석.</summary>
    private Annotation? AnnotationAt(int page, Point position) => ToPage(page, position) is not { } point
        ? null : AnnotationsOf(_pages[page]).LastOrDefault(annotation => annotation.IsHit(point, HitTolerance));

    /// <summary>고른 주석의 손잡이를 눌렀으면 할 일을 돌려준다.</summary>
    private DragMode? HandleAt(Point position)
    {
        if (_selected is not { Annotation: BoxAnnotation box } selected || ToScreen(selected.Page) is not { } toScreen) return null;
        if (box.CanRotate && (toScreen.Transform(box.RotateHandle(RotateHandleDistance / ScreenScale(selected.Page))) - position).Length <= HandleReach)
        {
            return DragMode.Rotate;
        }
        // 작은 주석도 가운데를 잡아 옮길 수 있게 손잡이 영역을 줄인다.
        double reach = Math.Clamp(Math.Min(box.Size.Width, box.Size.Height) * ScreenScale(selected.Page) / 4, 5, HandleReach);
        return box.Corners().Any(corner => (toScreen.Transform(corner) - position).Length <= reach) ? DragMode.Scale : null;
    }

    private void UpdateCursor(Point position)
    {
        if (Tool != EditTool.Select)
        {
            Cursor = IsMarking && PageUnder(position) is { } marked && IsNearText(marked, position) ? Cursors.IBeam : Cursors.Cross;
            return;
        }
        Cursor? cursor = null;
        if (Host is { CanAnnotate: true })
        {
            if (HandleAt(position) is { } handle) cursor = handle == DragMode.Rotate ? Cursors.Hand : Cursors.SizeNWSE;
            else if (PageUnder(position) is { } page && AnnotationAt(page, position) is { } annotation) cursor = annotation.CanMove ? Cursors.SizeAll : Cursors.Hand;
        }
        if (cursor is null && PageUnder(position) is { } filled && FieldAt(filled, position) is { } field)
        {
            cursor = field.Kind == FieldKind.Text ? Cursors.IBeam : Cursors.Hand;
        }
        if (cursor is null && PageUnder(position) is { } under && ToPage(under, position) is { } point && TextOf(under)?.IndexAt(point) is not null) cursor = Cursors.IBeam;
        Cursor = cursor;
    }

    // ---- 마우스 ----

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = Press(e.GetPosition(this), e.ClickCount);
        if (!IsPicking && _drag is not { IsCommitting: false }) return;
        if (CaptureMouse()) return;
        EndTextDrag();
        CancelDrag();
    }

    /// <returns>주석 편집에 쓴 클릭이면 true.</returns>
    internal bool Press(Point position, int clickCount)
    {
        if (Host is not { } host || _drag is not null || PageCount == 0) return false;
        // 두 쪽을 함께 볼 때는 누른 쪽이 현재 페이지다. 회전이나 자르기가 그 쪽에 적용된다.
        if (IsTwoPage && PageUnder(position) is { } pressed) SetCurrentPage(pressed);
        if (Tool == EditTool.Select) return PressToSelect(host, position, clickCount);
        if (PageUnder(position) is not { } page || ToPage(page, position) is not { } point) return false;
        if (Tool is EditTool.Text or EditTool.Note or EditTool.Image or EditTool.Signature)
        {
            // 마우스 처리가 끝난 뒤에 입력 창을 띄운다.
            Dispatcher.InvokeAsync(() => host.PlaceAsync(page, point));
            return true;
        }
        // 글자 위에서 시작하면 글자를 따라 칠하고, 빈 곳에서 시작하면 직선으로 칠한다.
        if (IsMarking && IsNearText(page, position)) return PressText(page, position, 1);
        _drag = new Drag(Tool == EditTool.Draw ? DragMode.Draw : DragMode.Shape, page, point, position) { HasMoved = true };
        return true;
    }

    private bool PressToSelect(IAnnotationHost host, Point position, int clickCount)
    {
        if (clickCount == 1 && host.CanAnnotate && _selected is { } current && HandleAt(position) is { } handle
            && ToPage(current.Page, position) is { } grabbed)
        {
            _drag = new Drag(handle, current.Page, grabbed, position) { Original = current.Annotation };
            return true;
        }
        int? under = PageUnder(position);
        if (under is not { } page || AnnotationAt(page, position) is not { } hit || ToPage(page, position) is not { } point)
        {
            bool wasSelected = _selected is not null;
            _selected = null;
            InvalidateVisual();
            if (under is { } fielded && PressField(fielded, position)) return true;
            if (under is { } pressed) return PressText(pressed, position, clickCount) || wasSelected;
            ClearTextSelection();
            return wasSelected;
        }
        Select(page, hit);
        if (clickCount == 2) Dispatcher.InvokeAsync(() => host.EditAsync(page, hit));
        else if (clickCount == 1 && host.CanAnnotate && hit.CanMove) _drag = new Drag(DragMode.Move, page, point, position) { Original = hit };
        return true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        MoveTo(e.GetPosition(this));
    }

    internal void MoveTo(Point position)
    {
        if (_textAnchor is not null)
        {
            ExtendText(position);
            return;
        }
        if (_scanDrag is not null) return;
        if (_drag is not { IsCommitting: false } drag)
        {
            if (_drag is null && PageCount > 0) UpdateCursor(position);
            return;
        }
        if (!drag.HasMoved)
        {
            var distance = position - drag.StartOnScreen;
            if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            drag.HasMoved = true;
            if (drag.Original is { } original)
            {
                if (_rendered.TryGetValue(_pages[drag.Page], out var image)) drag.Image = image;
                Lift(drag.Page, original);
            }
        }
        Follow(drag, position);
        InvalidateVisual();
    }

    /// <summary>마우스 위치에 맞춰 보여 줄 주석을 만든다.</summary>
    private void Follow(Drag drag, Point position)
    {
        if (ToPage(drag.Page, position) is not { } raw || VisibleBox(drag.Page) is not { } box) return;
        var point = new Point(Math.Clamp(raw.X, box.Left, box.Right), Math.Clamp(raw.Y, box.Bottom, box.Top));
        var style = Host?.Style;
        switch (drag.Mode)
        {
            case DragMode.Draw when style is not null:
                // 떨림으로 점이 지나치게 많아지지 않게 조금 움직였을 때만 더한다.
                if ((point - drag.Points[^1]).Length * ScreenScale(drag.Page) >= 1.5) drag.Points.Add(point);
                drag.Ghost = AnnotationFactory.Ink([.. drag.Points], style.InkColor, style.InkWidth);
                break;
            case DragMode.Shape when style is not null:
                drag.Ghost = style.Make(Tool, drag.Start, point);
                break;
            case DragMode.Move when drag.Original is { } original:
                int target = drag.Page;
                if (original.CanChangePage && PageUnder(position) is { } under && under != drag.Page
                    && ToPage(under, position) is { } other && VisibleBox(under) is { } otherBox)
                {
                    (target, raw, box) = (under, other, otherBox);
                }
                drag.GhostPage = target;
                drag.Ghost = original.MoveBy(raw - drag.Start).ClampTo(box);
                break;
            case DragMode.Scale or DragMode.Rotate when drag.Original is BoxAnnotation shape:
                if (shape is ImageAnnotation { Picture: null } && _pictures.TryGetValue(shape, out var picture)) shape = new ImageAnnotation(picture)
                {
                    Center = shape.Center,
                    Size = shape.Size,
                    Rotation = shape.Rotation,
                    Origin = shape.Origin,
                };
                var from = drag.Start - shape.Center;
                var to = raw - shape.Center;
                if (from.Length < 0.01 || to.Length < 0.01) break;
                if (drag.Mode == DragMode.Scale)
                {
                    drag.Ghost = shape.Scale(Math.Clamp(to.Length / from.Length, 0.15, 12)).ClampTo(box);
                    break;
                }
                double angle = shape.Rotation + Vector.AngleBetween(from, to) * Math.PI / 180;
                // Shift를 누르면 15° 단위로 맞춘다.
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) angle = Math.Round(angle / (Math.PI / 12)) * (Math.PI / 12);
                drag.Ghost = (shape with { Rotation = Math.IEEERemainder(angle, Math.PI * 2) }).ClampTo(box);
                break;
        }
    }

    protected override async void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsPicking && _drag is not { IsCommitting: false }) return;
        e.Handled = true;
        await ReleaseAsync(e.GetPosition(this));
    }

    internal async Task ReleaseAsync(Point position)
    {
        if (_scanDrag is { } scan)
        {
            EndTextDrag();
            if (HasDragged(scan.Position, position)) await SelectScanAsync(scan.Page, scan.Start, position);
            return;
        }
        if (_textAnchor is not null && IsMarking)
        {
            ExtendText(position);
            EndTextDrag();
            await MarkSelectionAsync(Tool == EditTool.Underline);
            ClearTextSelection();
            return;
        }
        if (EndTextDrag()) return;
        if (_drag is not { IsCommitting: false } drag) return;
        // 놓는 순간의 위치까지 반영한다.
        if (drag.HasMoved) Follow(drag, position);
        drag.IsCommitting = true;
        ReleaseMouseCapture();
        try
        {
            if (Host is { } host && drag.Ghost is { } ghost)
            {
                if (drag.Original is { } original) await host.ChangeAsync(drag.Page, original, drag.GhostPage, ghost);
                else if (!IsMarking || !await MarkScanAsync(drag, position)) await host.AddAsync([(drag.Page, ghost)]);
            }
        }
        finally
        {
            if (ReferenceEquals(_drag, drag)) _drag = null;
            PutDown();
            InvalidateVisual();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (IsMarking && _textAnchor is not null) ClearTextSelection();
        EndTextDrag();
        CancelDrag();
    }

    private bool CancelDrag()
    {
        if (_drag is not { IsCommitting: false }) return false;
        _drag = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        PutDown();
        InvalidateVisual();
        return true;
    }

    // ---- 키보드 ----

    private bool HandleAnnotationKey(Key key)
    {
        if (Host is not { } host || PageCount == 0) return false;
        switch (key)
        {
            case Key.Escape:
                if (CancelDrag()) return true;
                if (IsPicking)
                {
                    ClearTextSelection();
                    return true;
                }
                if (Tool != EditTool.Select)
                {
                    host.CancelTool();
                    return true;
                }
                if (_selected is null && !HasTextSelection) return false;
                _selected = null;
                ClearTextSelection();
                InvalidateVisual();
                return true;
            case Key.Delete when _drag is null:
                if (_selected is { } selected) Dispatcher.InvokeAsync(() => host.DeleteAsync(selected.Page, selected.Annotation));
                else Dispatcher.InvokeAsync(host.DeletePageAsync);
                return true;
            case Key.Enter when _drag is null && _selected is { } chosen:
                Dispatcher.InvokeAsync(() => host.EditAsync(chosen.Page, chosen.Annotation));
                return true;
            default:
                return false;
        }
    }
}

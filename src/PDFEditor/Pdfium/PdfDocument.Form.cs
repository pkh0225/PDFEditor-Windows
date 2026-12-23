using System.IO;

namespace PDFEditor.Pdfium;

public enum FieldKind
{
    Text,
    CheckBox,
    RadioButton,
    ComboBox,
    ListBox,
}

/// <summary>양식 칸에 입력한 값. 종류에 맞는 항목만 쓴다.</summary>
/// <param name="Text">글자 칸의 내용, 또는 콤보 상자에 직접 적은 글.</param>
/// <param name="Checked">같은 이름의 칸 중 켜져 있는 칸. 모두 꺼져 있으면 null이다.</param>
public sealed record FieldValue(string Text = "", (int Page, int Order)? Checked = null)
{
    /// <summary>목록에서 고른 항목들의 순서.</summary>
    public IReadOnlyList<int> Selected { get; init; } = [];

    public bool Equals(FieldValue? other) => other is not null && Text == other.Text && Checked == other.Checked && Selected.SequenceEqual(other.Selected);

    public override int GetHashCode() => HashCode.Combine(Text, Checked, Selected.Count);
}

/// <summary>페이지에 있는 양식 칸 하나.</summary>
/// <param name="Order">이 페이지의 양식 칸 중 순서.</param>
/// <param name="Name">필드 이름. 이름이 같은 칸들은 값을 함께 쓴다.</param>
/// <param name="Label">사용자에게 보여 줄 이름.</param>
/// <param name="FontSize">글자 크기(pt). 칸에 맞춰 자동으로 정하면 0이다.</param>
/// <param name="MaximumLength">입력할 수 있는 글자 수. 제한이 없으면 0이다.</param>
/// <param name="Original">파일에 있던 값.</param>
public sealed record FormField(
    int Page, int Order, FieldKind Kind, string Name, string Label, PdfRect Box, int Flags, double FontSize, int MaximumLength,
    IReadOnlyList<string> Options, FieldValue Original)
{
    public bool IsReadOnly => (Flags & 1) != 0;
    public bool IsMultiline => Kind == FieldKind.Text && (Flags & 1 << 12) != 0;
    public bool IsPassword => Kind == FieldKind.Text && (Flags & 1 << 13) != 0;
    public bool IsEditable => Kind == FieldKind.ComboBox && (Flags & 1 << 18) != 0;
    public bool AllowsMany => Kind == FieldKind.ListBox && (Flags & 1 << 21) != 0;

    /// <summary>이 칸이 켜져 있는가.</summary>
    public bool IsOn(FieldValue value) => value.Checked == (Page, Order);

    /// <summary>체크 상자나 라디오 단추를 눌렀을 때의 값.</summary>
    public FieldValue Toggle(FieldValue value) =>
        !IsOn(value) ? new FieldValue(Checked: (Page, Order)) : Kind == FieldKind.CheckBox ? new FieldValue() : value;
}

/// <summary>문서에 있는 모든 양식 칸.</summary>
public sealed class FormFields
{
    private readonly ILookup<int, FormField> _byPage;
    private readonly ILookup<string, FormField> _byName;

    internal FormFields(IReadOnlyList<FormField> fields)
    {
        Count = fields.Count;
        _byPage = fields.ToLookup(field => field.Page);
        _byName = fields.ToLookup(field => field.Name);
    }

    public int Count { get; }

    public IEnumerable<FormField> On(int page) => _byPage[page];

    public IEnumerable<FormField> Named(string name) => _byName[name];
}

/// <summary>양식 읽기와 입력.</summary>
public sealed partial class PdfDocument
{
    private const uint FillBit = 1 << 8;

    private FormFields? _form;
    /// <summary>화면용 문서에 지금 입력되어 있는 값. 파일에 있던 값과 같은 필드는 없다.</summary>
    private readonly Dictionary<string, FieldValue> _filled = [];
    /// <summary>화면용 문서의 양식을 한 번이라도 고쳤는가. 고쳤으면 저장할 때 원본 데이터에서 다시 시작한다.</summary>
    private bool _isFormTouched;

    /// <summary>양식 칸을 채울 수 있는가.</summary>
    public bool CanFill => (Permissions & (FillBit | AnnotateBit | ModifyBit)) != 0;

    /// <summary>이미 읽은 양식 칸. 아직이면 null.</summary>
    public FormFields? FindForm() => Volatile.Read(ref _form);

    public Task<FormFields> ReadFormAsync() => FindForm() is { } known ? Task.FromResult(known) : Task.Run(ReadForm);

    internal FormFields ReadForm()
    {
        List<FormField> fields = [];
        // 페이지마다 잠금을 풀어, 긴 문서를 읽는 동안에도 화면을 그릴 수 있게 한다.
        for (int index = 0; index < PageCount; index++)
        {
            lock (PdfiumLibrary.Sync)
            {
                if (_form is { } known) return known;
                ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
                // XFA 양식은 값을 다른 곳에도 적어 두어, 여기서 채우면 다른 앱에서 보이지 않는다.
                if (_handle.Form == 0 || NativeMethods.FPDF_GetFormType(_handle.Document) > 1) break;
                ReadFields(index, fields);
            }
        }
        lock (PdfiumLibrary.Sync)
        {
            if (_form is { } known) return known;
            Share(fields);
            var form = new FormFields(fields);
            Volatile.Write(ref _form, form);
            return form;
        }
    }

    /// <summary>같은 이름의 체크 상자와 라디오 단추는 켜져 있는 칸 하나를 함께 가리키게 한다.</summary>
    private static void Share(List<FormField> fields)
    {
        var on = fields.Where(field => field.Original.Checked is not null).DistinctBy(field => field.Name).ToDictionary(field => field.Name, field => field.Original);
        for (int index = 0; index < fields.Count; index++)
        {
            if (on.TryGetValue(fields[index].Name, out var value)) fields[index] = fields[index] with { Original = value };
        }
    }

    private void ReadFields(int index, List<FormField> fields)
    {
        nint page = NativeMethods.FPDF_LoadPage(_handle.Document, index);
        if (page == 0) return;
        // 양식 환경에 페이지를 알려야 체크 상태와 글자 크기를 읽을 수 있다.
        NativeMethods.FORM_OnAfterLoadPage(page, _handle.Form);
        try
        {
            int count = NativeMethods.FPDFPage_GetAnnotCount(page);
            int order = 0;
            for (int position = 0; position < count; position++)
            {
                nint annotation = NativeMethods.FPDFPage_GetAnnot(page, position);
                if (annotation == 0) continue;
                if (NativeMethods.FPDFAnnot_GetSubtype(annotation) == NativeMethods.AnnotationWidget && ReadField(annotation, index, order++) is { } field)
                {
                    fields.Add(field);
                }
                NativeMethods.FPDFPage_CloseAnnot(annotation);
            }
        }
        finally
        {
            NativeMethods.FORM_OnBeforeClosePage(page, _handle.Form);
            NativeMethods.FPDF_ClosePage(page);
        }
    }

    private unsafe FormField? ReadField(nint annotation, int page, int order)
    {
        nint form = _handle.Form;
        FieldKind? kind = NativeMethods.FPDFAnnot_GetFormFieldType(form, annotation) switch
        {
            2 => FieldKind.CheckBox,
            3 => FieldKind.RadioButton,
            4 => FieldKind.ComboBox,
            5 => FieldKind.ListBox,
            6 => FieldKind.Text,
            _ => null,
        };
        const int hidden = NativeMethods.AnnotationHidden | 1 << 5;
        var box = ReadRect(annotation);
        if (kind is not { } known || (NativeMethods.FPDFAnnot_GetFlags(annotation) & hidden) != 0 || box.Width <= 0 || box.Height <= 0) return null;
        string name = ReadWide((buffer, bytes) => NativeMethods.FPDFAnnot_GetFormFieldName(form, annotation, buffer, bytes));
        string label = ReadWide((buffer, bytes) => NativeMethods.FPDFAnnot_GetFormFieldAlternateName(form, annotation, buffer, bytes));
        if (name.Length == 0) name = $"\0{page}/{order}";
        string[] options = [];
        if (known is FieldKind.ComboBox or FieldKind.ListBox)
        {
            options = new string[Math.Max(NativeMethods.FPDFAnnot_GetOptionCount(form, annotation), 0)];
            for (int index = 0; index < options.Length; index++)
            {
                int current = index;
                options[index] = ReadWide((buffer, bytes) => NativeMethods.FPDFAnnot_GetOptionLabel(form, annotation, current, buffer, bytes));
            }
        }
        var value = known switch
        {
            FieldKind.CheckBox or FieldKind.RadioButton => new FieldValue(Checked: NativeMethods.FPDFAnnot_IsChecked(form, annotation) != 0 ? (page, order) : null),
            _ => new FieldValue(ReadWide((buffer, bytes) => NativeMethods.FPDFAnnot_GetFormFieldValue(form, annotation, buffer, bytes)).ReplaceLineEndings("\n"))
            {
                Selected = [.. Enumerable.Range(0, options.Length).Where(index => NativeMethods.FPDFAnnot_IsOptionSelected(form, annotation, index) != 0)],
            },
        };
        float size = 0;
        if (NativeMethods.FPDFAnnot_GetFontSize(form, annotation, &size) == 0 || !float.IsFinite(size)) size = 0;
        int flags = NativeMethods.FPDFAnnot_GetFormFieldFlags(form, annotation);
        // 파일을 고르는 칸은 채울 수 없다.
        if (known == FieldKind.Text && (flags & 1 << 20) != 0) flags |= 1;
        return new FormField(page, order, known, name, label.Length > 0 ? label : name.TrimStart('\0'), box, flags, size,
            (int)Math.Clamp(ReadNumber(annotation, "MaxLen") ?? 0, 0, 1_000_000), options, value);
    }

    // ---- 입력 ----

    /// <summary>화면용 문서에서 이 페이지에 있는 양식 칸의 값을 요청한 상태로 맞춘다. 잠금을 잡은 상태에서 부른다.</summary>
    private void Fill(int index, IReadOnlyDictionary<string, FieldValue>? wanted)
    {
        if (wanted is null && _filled.Count == 0) return;
        foreach (var field in ReadForm().On(index).DistinctBy(field => field.Name))
        {
            var target = wanted?.GetValueOrDefault(field.Name) ?? field.Original;
            var current = _filled.GetValueOrDefault(field.Name) ?? field.Original;
            if (target.Equals(current)) continue;
            _isFormTouched = true;
            SetField(field, current, target);
            if (target.Equals(field.Original)) _filled.Remove(field.Name);
            else _filled[field.Name] = target;
        }
    }

    private void SetField(FormField field, FieldValue current, FieldValue target)
    {
        if (field.Kind is not (FieldKind.CheckBox or FieldKind.RadioButton))
        {
            Focus(field.Page, field.Order, page => Enter(page, field, target));
        }
        else if (target.Checked is { } on)
        {
            Focus(on.Page, on.Order, PressSpace);
        }
        else if (current.Checked is { } off)
        {
            Focus(off.Page, off.Order, PressSpace);
            // 라디오 단추는 눌러서 끌 수 없다. 되돌리기로 처음 상태를 보여 줄 때만 필요하므로 모양만 끈다.
            if (field.Kind == FieldKind.RadioButton) WithField(off.Page, off.Order, (_, annotation) => NativeMethods.FPDFAnnot_SetStringValue(annotation, "AS", "Off"));
        }
    }

    private void PressSpace(nint page) => NativeMethods.FORM_OnChar(_handle.Form, page, ' ', 0);

    private void Enter(nint page, FormField field, FieldValue value)
    {
        nint form = _handle.Form;
        if (field.Kind == FieldKind.Text || value.Selected.Count == 0 && field.Kind == FieldKind.ComboBox)
        {
            NativeMethods.FORM_SelectAllText(form, page);
            NativeMethods.FORM_ReplaceSelection(form, page, value.Text.ReplaceLineEndings("\r"));
            return;
        }
        // 고르지 않은 항목을 먼저 풀어야 하나만 고를 수 있는 목록에서 새 선택이 남는다.
        for (int index = 0; index < field.Options.Count; index++)
        {
            if (!value.Selected.Contains(index)) NativeMethods.FORM_SetIndexSelected(form, page, index, 0);
        }
        foreach (int index in value.Selected) NativeMethods.FORM_SetIndexSelected(form, page, index, 1);
    }

    /// <summary>칸에 초점을 주고 <paramref name="edit"/>를 실행한 뒤 초점을 빼서 값을 확정한다.</summary>
    private void Focus(int pageIndex, int order, Action<nint> edit) => WithField(pageIndex, order, (page, annotation) =>
    {
        if (NativeMethods.FORM_SetFocusedAnnot(_handle.Form, annotation) == 0) throw new InvalidDataException("양식 칸에 입력하지 못했습니다.");
        edit(page);
        NativeMethods.FORM_ForceToKillFocus(_handle.Form);
    });

    private void WithField(int pageIndex, int order, Action<nint, nint> use)
    {
        nint page = LoadPage(pageIndex);
        NativeMethods.FORM_OnAfterLoadPage(page, _handle.Form);
        try
        {
            int count = NativeMethods.FPDFPage_GetAnnotCount(page);
            for (int position = 0; position < count; position++)
            {
                nint annotation = NativeMethods.FPDFPage_GetAnnot(page, position);
                if (annotation == 0) continue;
                try
                {
                    if (NativeMethods.FPDFAnnot_GetSubtype(annotation) != NativeMethods.AnnotationWidget || order-- != 0) continue;
                    use(page, annotation);
                    return;
                }
                finally
                {
                    NativeMethods.FPDFPage_CloseAnnot(annotation);
                }
            }
            throw new InvalidDataException("양식 칸을 찾을 수 없습니다.");
        }
        finally
        {
            NativeMethods.FORM_OnBeforeClosePage(page, _handle.Form);
            NativeMethods.FPDF_ClosePage(page);
        }
    }

    /// <summary>
    /// 양식을 고친 적이 있는 화면용 문서 대신, 원본 데이터를 새로 연 문서를 가리키는 페이지들을 만든다.
    /// 되돌린 칸까지 원본의 모양 그대로 저장하기 위해서다.
    /// </summary>
    private PdfDocument Reopen()
    {
        var fresh = Open(_handle.Data ?? throw new InvalidDataException("원본을 다시 읽을 수 없습니다."), _password);
        // 주석을 비교할 때 같은 객체인지 보므로 읽어 둔 정보를 함께 쓴다.
        _facts.CopyTo(fresh._facts, 0);
        fresh._form = _form;
        return fresh;
    }
}

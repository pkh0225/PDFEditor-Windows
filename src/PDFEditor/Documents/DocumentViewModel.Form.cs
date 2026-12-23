using PDFEditor.Pdfium;

namespace PDFEditor.Documents;

/// <summary>양식 입력.</summary>
public sealed partial class DocumentViewModel
{
    private Action? _pendingInput;

    /// <summary>
    /// 화면의 입력 상자에 적고 있지만 아직 문서에 넣지 않은 내용을 넣는 방법. 없으면 null이다.
    /// 저장하거나 인쇄하기 전에 부른다.
    /// </summary>
    public Action? PendingInput
    {
        get => _pendingInput;
        set
        {
            if (_pendingInput is null == value is null)
            {
                _pendingInput = value;
                return;
            }
            _pendingInput = value;
            NotifyState();
        }
    }

    /// <summary>양식 칸의 값을 바꾼다. 이름이 같은 칸은 모든 페이지에서 함께 바뀐다.</summary>
    public void SetField(PageItem page, FormField field, FieldValue value)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(value);
        if (IsBusy) throw new EditException("이미 다른 작업을 하고 있습니다. 잠시 뒤 다시 시도하세요.");
        var source = page.Content.Source;
        if (_document is not { CanFill: true }) throw new EditException("이 PDF는 작성자가 양식 입력을 제한했습니다.");
        if (field.IsReadOnly || source.FindForm() is not { } form) return;
        var owners = form.Named(field.Name).Select(item => item.Page).ToHashSet();
        Replace(Pages.Where(item => item.Content.Source == source && owners.Contains(item.Content.Index))
            .ToDictionary(item => item, item => item.Content with { Fields = With(item.Content.Fields, field, value) }));
    }

    private static Dictionary<string, FieldValue>? With(IReadOnlyDictionary<string, FieldValue>? fields, FormField field, FieldValue value)
    {
        var changed = fields is null ? [] : new Dictionary<string, FieldValue>(fields);
        // 원래 값으로 돌아오면 고치지 않은 것과 같다.
        if (value.Equals(field.Original)) changed.Remove(field.Name);
        else changed[field.Name] = value;
        return changed.Count == 0 ? null : changed;
    }
}

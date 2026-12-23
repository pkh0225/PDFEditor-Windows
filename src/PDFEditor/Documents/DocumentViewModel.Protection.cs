using PDFEditor.Pdfium;

namespace PDFEditor.Documents;

/// <summary>암호. 다음에 저장할 때 적용하고 실행 취소 기록에는 남기지 않는다.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>저장할 때 적용할 암호 변경. 원본에는 반영되지 않으므로 저장한 뒤에도 유지한다. 메모리에만 둔다.</summary>
    private PasswordChange? _password;
    /// <summary>마지막으로 저장한 파일에 적용한 암호 변경.</summary>
    private PasswordChange? _savedPassword;

    /// <summary>저장하면 암호가 걸리는 문서인가.</summary>
    public bool IsProtected => _password is null ? _document is { IsEncrypted: true } : _password.New is not null;

    /// <summary>저장하면 암호 없이 열 수 없는 문서인가.</summary>
    public bool RequiresPassword => _password is null ? _document is { RequiresPassword: true } : _password.New is not null;

    /// <summary>암호를 바꾸기 전에 소유자 암호를 확인해야 하는가.</summary>
    public bool IsOwnerRequired => _document is { IsOwnerRequired: true };

    /// <summary>소유자 암호를 확인해 편집 제한을 푼다.</summary>
    /// <returns>암호가 틀리면 false.</returns>
    public async Task<bool> UnlockAsync(string ownerPassword)
    {
        var document = _document ?? throw new InvalidOperationException("열린 문서가 없습니다.");
        bool isUnlocked = false;
        await RunBusyAsync(async () => isUnlocked = await Task.Run(() => document.Unlock(ownerPassword)));
        return isUnlocked;
    }

    public void SetPassword(PasswordChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (IsBusy) throw new EditException("이미 다른 작업을 하고 있습니다. 잠시 뒤 다시 시도하세요.");
        if (IsOwnerRequired) throw new EditException("암호를 바꾸려면 소유자 암호가 필요합니다.");
        // 원래 암호가 없던 문서의 암호를 풀면 바꿀 것이 없다.
        _password = change.New is null && _document is not { IsEncrypted: true } ? null : change;
        NotifyState();
    }
}

namespace PDFEditor;

/// <summary>암호 설정.</summary>
public partial class DocumentView
{
    /// <summary>제한된 문서면 소유자 암호를 먼저 확인하고, 새 암호를 묻는다.</summary>
    public Task ChangePasswordAsync() => RunAsync(async () =>
    {
        if (!_model.HasDocument) return;
        string message = "작성자가 편집을 제한한 PDF입니다. 암호를 바꾸거나 제한을 풀려면 소유자 암호를 입력하세요.";
        while (_model.IsOwnerRequired)
        {
            if (PasswordWindow.Ask(OwnerWindow, "소유자 암호가 필요합니다", message, "확인") is not { } password) return;
            if (!await _model.UnlockAsync(password)) message = "소유자 암호가 맞지 않습니다. 다시 입력하세요.";
        }
        if (ProtectionWindow.Ask(OwnerWindow, _model.IsProtected) is { } change) _model.SetPassword(change);
    });
}

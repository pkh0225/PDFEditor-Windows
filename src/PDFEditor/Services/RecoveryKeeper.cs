using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using PDFEditor.Documents;

namespace PDFEditor.Services;

/// <summary>편집 중인 문서의 복구 사본을 만들고, 저장하거나 닫으면 지운다. UI 스레드에서만 사용한다.</summary>
internal sealed class RecoveryKeeper(RecoveryStore store, TimeSpan delay)
{
    private sealed class Watched(Guid id, DispatcherTimer timer)
    {
        public Guid Id { get; } = id;
        public DispatcherTimer Timer { get; } = timer;
        public bool IsWriting { get; set; }
        public bool HasCopy { get; set; }
    }

    private readonly Dictionary<DocumentViewModel, Watched> _watched = [];

    /// <summary>문서를 지켜보기 시작한다. <paramref name="recovered"/>는 이 문서가 열린 복구 사본이다.</summary>
    public void Watch(DocumentViewModel document, Guid? recovered = null)
    {
        Forget(document);
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = delay };
        timer.Tick += async (_, _) => await SaveAsync(document);
        _watched[document] = new Watched(recovered ?? Guid.NewGuid(), timer) { HasCopy = recovered is not null };
        document.PropertyChanged += OnChanged;
    }

    /// <summary>문서를 닫았다. 사용자가 저장하거나 버리기로 했으므로 사본도 지운다.</summary>
    public void Forget(DocumentViewModel document)
    {
        if (!_watched.Remove(document, out var watched)) return;
        document.PropertyChanged -= OnChanged;
        watched.Timer.Stop();
        Clear(watched);
    }

    private void Clear(Watched watched)
    {
        if (!watched.HasCopy) return;
        // 쓰는 중이면 다 쓴 뒤에 한 번 더 지운다.
        watched.HasCopy = watched.IsWriting;
        store.Clear(watched.Id);
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DocumentViewModel.IsEdited) || sender is not DocumentViewModel document || !_watched.TryGetValue(document, out var watched)) return;
        if (document.IsEdited)
        {
            // 계속 편집하고 있어도 정해진 시간마다 남도록, 이미 가고 있는 시계는 그대로 둔다.
            if (!watched.Timer.IsEnabled) watched.Timer.Start();
            return;
        }
        watched.Timer.Stop();
        Clear(watched);
    }

    private async Task SaveAsync(DocumentViewModel document)
    {
        // 저장 같은 다른 작업이 끝날 때까지 다음 차례로 미룬다.
        if (!_watched.TryGetValue(document, out var watched) || document.IsBusy || watched.IsWriting) return;
        watched.Timer.Stop();
        watched.IsWriting = true;
        try
        {
            byte[] data = await document.BuildRecoveryAsync();
            if (IsNeeded())
            {
                watched.HasCopy = true;
                await store.SaveAsync(watched.Id, data, document.FilePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            // 사본을 만들지 못해도 편집을 방해하지 않는다. 다음 편집 때 다시 시도한다.
            Trace.TraceWarning($"복구 사본을 만들지 못했습니다: {ex.Message}");
        }
        finally
        {
            watched.IsWriting = false;
        }
        // 만드는 동안 저장했거나 닫았으면 남기지 않는다.
        if (!IsNeeded()) Clear(watched);

        bool IsNeeded() => document.IsEdited && _watched.TryGetValue(document, out var current) && current == watched;
    }
}

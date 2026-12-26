using System.ComponentModel;
using CrispySearchbar.Platform;
using CrispySearchbar.ViewModels;

namespace CrispySearchbar.Emoji;

/// <summary>Owns one external target per search-bar session and serializes focus transfers.</summary>
public sealed class EmojiInputCoordinator(IEmojiTextInputService service)
{
    private ExternalInputTarget? _target;
    private CancellationTokenSource? _pending;
    public bool IsBusy => _pending is not null;

    public void CaptureTarget(bool preserveExisting = false)
    {
        var target = service.CaptureTarget();
        if (target is not null || !preserveExisting)
            _target = target;
    }

    public void Cancel()
    {
        var pending = _pending;
        _pending = null;
        pending?.Cancel();
    }

    public async Task InsertAsync(EmojiModeViewModel emoji, Action restore, Action finish)
    {
        if (IsBusy || emoji.CommitVariant())
            return;

        using var pending = _pending = new CancellationTokenSource();
        var target = _target;
        try
        {
            var selected = await emoji.GetSelectionAsync(pending.Token);
            if (selected is null || pending.IsCancellationRequested)
                return;

            // Keep the picker visible and focused until the triggering keys have been released.
            // Changing the query or selection in the meantime invalidates the pending insertion.
            void SelectionChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(emoji.SelectedIndex) && emoji.Selected != selected
                    && ReferenceEquals(_pending, pending))
                    Cancel();
            }

            EmojiInputResult result;
            emoji.PropertyChanged += SelectionChanged;
            try
            {
                result = await service.InsertAsync(target, selected.Entry.Sequence, pending.Token);
            }
            catch (Exception) { result = EmojiInputResult.Rejected; }
            finally { emoji.PropertyChanged -= SelectionChanged; }

            if (pending.IsCancellationRequested)
                return;
            if (result == EmojiInputResult.Inserted)
                await emoji.RecordAsync(selected.Entry.Sequence);
            if (pending.IsCancellationRequested)
                return;

            if ((result == EmojiInputResult.Inserted && !emoji.KeepOpenAfterInsert) || !service.CanRestorePanel(target))
            {
                finish();
                return;
            }

            emoji.ReportInputResult(result);
            restore();
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_pending, pending))
                _pending = null;
        }
    }
}

using CommunityToolkit.Mvvm.Input;
using System.Threading.Tasks;
using WinUIMusicPlayer.Services;

namespace WinUIMusicPlayer.ViewModel;

public partial class AppViewModel
{
    private readonly LyricsPresentationService _lyricsPresentation;
    public bool CanLikeLyricsColor => State.Presentation.CanRateLyricsColor && !State.Presentation.IsLyricsColorFeedbackBusy;
    public bool CanDislikeLyricsColor => CanLikeLyricsColor && !State.Presentation.LyricsColorCandidatesExhausted;
    public bool CanUndoLyricsColorFeedback => CanLikeLyricsColor &&
        (State.Presentation.CanUndoLyricsColorFeedback || State.Presentation.LyricsColorCandidatesExhausted);
    public string LyricsColorLikeGlyph => State.Presentation.LyricsColorFeedbackPulse is 2 or -2 ? "\uE7BA" :
        State.Presentation.LyricsColorCandidatesExhausted ? "\uE72C" :
        State.Presentation.LyricsColorFeedbackVote == 1 || State.Presentation.LyricsColorFeedbackPulse == 1 ? "\uE73E" : "\uE8E1";
    public string LyricsColorDislikeGlyph => State.Presentation.LyricsColorFeedbackPulse is 2 or -2 ? "\uE7BA" :
        State.Presentation.LyricsColorCandidatesExhausted ? "\uE711" :
        State.Presentation.LyricsColorFeedbackPulse == -1 ? "\uE73E" : "\uE8E0";

    [RelayCommand(CanExecute = nameof(CanLikeLyricsColor))]
    private Task LikeLyricsColorAsync() => _lyricsPresentation.LikeColorAsync();
    [RelayCommand(CanExecute = nameof(CanDislikeLyricsColor))]
    private Task DislikeLyricsColorAsync() => _lyricsPresentation.DislikeColorAsync();
    [RelayCommand(CanExecute = nameof(CanUndoLyricsColorFeedback))]
    private Task UndoLyricsColorFeedbackAsync() => _lyricsPresentation.UndoColorFeedbackAsync();

    private void NotifyLyricsColorFeedback()
    {
        OnPropertyChanged(nameof(CanLikeLyricsColor));
        OnPropertyChanged(nameof(CanDislikeLyricsColor));
        OnPropertyChanged(nameof(CanUndoLyricsColorFeedback));
        OnPropertyChanged(nameof(LyricsColorLikeGlyph));
        OnPropertyChanged(nameof(LyricsColorDislikeGlyph));
        LikeLyricsColorCommand.NotifyCanExecuteChanged();
        DislikeLyricsColorCommand.NotifyCanExecuteChanged();
        UndoLyricsColorFeedbackCommand.NotifyCanExecuteChanged();
    }
}

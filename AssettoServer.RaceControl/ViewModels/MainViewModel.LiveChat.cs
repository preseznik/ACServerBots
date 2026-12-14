using System.IO;
using AssettoServer.RaceControl.Infrastructure;
using AssettoServer.Shared.Model;

namespace AssettoServer.RaceControl.ViewModels;

public sealed partial class MainViewModel
{
    private LiveRaceActivity? _liveActivity;
    private string _chatDraft = "";
    private string _chatError = "";
    private Guid? _lastChatCommand;

    public AsyncRelayCommand SendChatCommand { get; }

    public LiveRaceActivity? LiveActivity
    {
        get => _liveActivity;
        private set
        {
            if (_liveActivity?.RunId != value?.RunId)
            {
                _lastChatCommand = null;
                ChatDraft = "";
                ChatError = "";
            }
            if (SetProperty(ref _liveActivity, value))
                SendChatCommand.RaiseCanExecuteChanged();
        }
    }

    public string ChatDraft
    {
        get => _chatDraft;
        set
        {
            if (!SetProperty(ref _chatDraft, value)) return;
            ChatError = value.TrimStart().StartsWith('/') ? "Only public messages can be sent here." : "";
            SendChatCommand.RaiseCanExecuteChanged();
        }
    }

    public string ChatError
    {
        get => _chatError;
        private set => SetProperty(ref _chatError, value);
    }

    private bool CanSendChat() => CanControlLiveRace() && !_processController.IsSimulation
        && LiveSnapshot is { ServerRunning: true, IsSimulation: false, IsFps: false }
        && LiveActivity != null && LiveActivity.RunId == LiveSnapshot.ActivityId
        && LiveRaceActivity.CanSend(ChatDraft);

    private async Task SendChatAsync()
    {
        if (!CanSendChat() || _lastInstance == null || LiveActivity == null) return;
        var draft = ChatDraft;
        var runId = LiveActivity.RunId;
        try
        {
            var client = new Core.Runtime.LiveRaceControlClient(_lastInstance.RootPath);
            var id = await client.SendChatAsync(runId, draft);
            if (LiveActivity?.RunId != runId) return;
            _lastChatCommand = id;
            if (ChatDraft == draft) ChatDraft = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ChatError = "Could not send message. Check the server status.";
        }
    }
}

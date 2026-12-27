using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.Core.Web;

namespace AssettoServer.RaceControl.ViewModels;

public sealed partial class MainViewModel
{
    internal WebEventState? ReadWebEvent()
    {
        if (IsBusy || _catalog == null || _catalogRoot != NormalizePath(Preset.AssettoCorsaRoot)) return null;
        var copy = Preset.ForStaging();
        copy.Grid = Grid.Select(row => row.ToPreset()).ToList();
        return new(copy, _catalog, _processController.State == ServerProcessState.Stopped, false, RunningHosting: ActiveHosting);
    }

    internal bool TryApplyWebEvent(string revision, RaceControlPreset? preset, AcContentCatalog catalog)
    {
        var current = ReadWebEvent();
        if (current is not { Stopped: true } || current.Revision != revision) return false;
        CancelBackgroundContentRefresh();
        if (preset != null)
        {
            if (preset.AssettoCorsaRoot != Preset.AssettoCorsaRoot || catalog != _catalog) return false;
            Preset = preset;
            RememberModeDraft(preset);
            RefreshSavedPresets();
        }
        ApplyCatalog(Preset.AssettoCorsaRoot, catalog, preserveUi: preset == null);
        return true;
    }
}

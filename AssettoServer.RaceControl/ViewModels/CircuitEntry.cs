using System.IO;
using System.Windows;
using System.Windows.Media;
using AssettoServer.RaceControl.Core.Content;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Staging;
using AssettoServer.RaceControl.Infrastructure;

namespace AssettoServer.RaceControl.ViewModels;

public sealed class CircuitEntry(AcTrackLayout track, int gridSize, bool favorite = false) : ObservableObject
{
    private bool _favorite = favorite;
    private RaceGridReport? _report;
    private readonly Lazy<Geometry?> _outline = new(() => LoadOutline(track));
    public AcTrackLayout Track => track;
    public CircuitSearch Label { get; } = new(track);
    public string Location => string.Join(", ", new[] { track.City, track.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string Distance => track.LengthMeters is > 0 ? $"{track.LengthMeters / 1000:N3} km" : "—";
    public string Capacity => track.PitBoxes switch { 0 => "Pits unknown", 1 => "1 pit box", _ => $"{track.PitBoxes} pit boxes" };
    private int CapacityLimit => Report is { Slots: > 0 } ? Math.Min(track.PitBoxes, Report.Slots) : track.PitBoxes;
    public bool OverCapacity => CapacityLimit > 0 && gridSize > CapacityLimit;
    public string CapacityMessage => OverCapacity ? $"{gridSize} cars requested. Only {CapacityLimit} fit." : "";
    public bool HasLine => track.RaceBotPreflight is { SplinePointCount: > 0 };
    public string LineStatus => HasLine ? "AI line found" : "No readable AI line";
    public string? PreflightIssue { get; } = track.PitBoxes < 2 ? "Fewer than two pit boxes."
        : !track.HasModels || track.RaceBotPreflight is { MissingModelFiles.Count: > 0 } ? "Missing track models."
        : !track.HasFastLane ? "No AI line."
        : track.RaceBotPreflight is { CanPrepare: true } ? null
        : track.RaceBotPreflight is { SplinePointCount: > 0 } ? "AI line does not match the event type."
        : "Unreadable AI line.";
    public RaceGridReport? Report
    {
        get => _report;
        set
        {
            if (!SetProperty(ref _report, value)) return;
            OnPropertyChanged(nameof(GridBadge));
            OnPropertyChanged(nameof(GridStatus));
            OnPropertyChanged(nameof(GridWarning));
            OnPropertyChanged(nameof(Details));
            NotifyCapacity();
        }
    }

    public bool GridWarning => PreflightIssue is not null || Report?.Limit is not null;
    public string GridBadge => PreflightIssue is not null || Report is { Slots: 0 } ? "No bot grid"
        : Report is null ? "Unchecked" : $"{Report.Slots} starts";
    public string GridStatus => PreflightIssue is not null ? $"Bot grid unavailable · {PreflightIssue}"
        : Report switch
        {
            null => "Bot grid not checked",
            { Slots: 0 } => $"Bot grid unavailable · {IssueSummary}",
            { Limit: not null } => $"First {Report.Slots} starts usable · {IssueSummary}",
            { Corrected: 1 } => $"{Report.Slots} starts verified · 1 marker corrected",
            { Corrected: > 1 } => $"{Report.Slots} starts verified · {Report.Corrected} markers corrected",
            _ => $"{Report.Slots} starts verified"
        };
    private string IssueSummary => Report?.Limit?.Split(" • ", 2) is [var marker, _]
        ? $"Cannot safely place a car at {marker}." : Report?.Limit ?? "";
    public string Details => $"{track.DisplayName}\n{track.Key}\n{Location}   ·   {Capacity}   ·   {LineStatus}\n{GridStatus}"
        + (Report?.Limit is { } reason ? $"\n{reason}" : "");
    public bool Favorite { get => _favorite; set => SetProperty(ref _favorite, value); }

    public void UpdateGridSize(int count)
    {
        if (gridSize == count) return;
        gridSize = count;
        NotifyCapacity();
    }

    private void NotifyCapacity()
    {
        OnPropertyChanged(nameof(OverCapacity));
        OnPropertyChanged(nameof(CapacityMessage));
    }

    // WPF binds this asynchronously. One frozen outline serves the thumbnail and large preview.
    public Geometry? Outline => _outline.Value;

    private static Geometry? LoadOutline(AcTrackLayout track)
    {
        if (track.RaceBotPreflight is not { SplinePointCount: > 0 }) return null;
        try
        {
            var points = RaceBotTrackPreflightInspector.ReadOutline(track.FastLanePath);
            var shape = new StreamGeometry();
            using (var context = shape.Open())
            {
                context.BeginFigure(new Point(points[0].X, points[0].Y), false, false);
                for (int i = 1; i < points.Count; i++)
                    context.LineTo(new Point(points[i].X, points[i].Y), true, true);
            }
            shape.Freeze();
            return shape;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A track may have been moved or updated since the catalog scan.
            return null;
        }
    }
}

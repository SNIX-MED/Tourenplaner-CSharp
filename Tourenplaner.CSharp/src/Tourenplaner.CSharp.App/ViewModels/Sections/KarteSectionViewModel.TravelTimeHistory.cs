using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.App.ViewModels.Sections;

public sealed partial class KarteSectionViewModel
{
    private readonly Stack<TravelTimeChange> _travelTimeUndo = new();
    private readonly Stack<TravelTimeChange> _travelTimeRedo = new();

    public bool CanUndoTravelTimeRefresh => !IsRouteCalculating && CanModifyCurrentRoute() && _travelTimeUndo.Count > 0;
    public bool CanRedoTravelTimeRefresh => !IsRouteCalculating && CanModifyCurrentRoute() && _travelTimeRedo.Count > 0;

    internal void ApplyRouteComputation(
        string routeSignature,
        string routingSource,
        IReadOnlyList<GeoPoint> geometry,
        IReadOnlyList<OsrmRouteLeg> legs,
        IReadOnlyList<OsrmRouteTrafficSegment> trafficSegments,
        IReadOnlyList<RouteStopItem> validStops,
        bool refreshTravelTimes)
    {
        var beforeRefresh = refreshTravelTimes ? CaptureTravelTimes() : null;
        ReplaceRouteComputation(geometry, legs, trafficSegments, validStops,
            geometry.Count >= 2 ? routeSignature : string.Empty, $"Routing: {routingSource}");
        RefreshDriveTimesFromCurrentRoute();
        if (beforeRefresh is null) return;

        SetRouteChanged(true);
        _travelTimeUndo.Push(new TravelTimeChange(beforeRefresh, CaptureTravelTimes()));
        _travelTimeRedo.Clear();
        NotifyTravelTimeHistoryChanged();
        if (!RouteStops.Any(stop => !string.IsNullOrWhiteSpace(stop.ScheduleConflictText)))
            StatusText = "Fahrzeiten als Vorschau aktualisiert. Bitte die Tour speichern.";
    }

    internal bool TryUndoTravelTimeRefresh()
    {
        if (!CanUndoTravelTimeRefresh) return false;
        var change = _travelTimeUndo.Pop();
        _travelTimeRedo.Push(change);
        RestoreTravelTimes(change.Before);
        StatusText = "Aktualisierung der Fahrzeiten rückgängig gemacht.";
        return true;
    }

    internal bool TryRedoTravelTimeRefresh()
    {
        if (!CanRedoTravelTimeRefresh) return false;
        var change = _travelTimeRedo.Pop();
        _travelTimeUndo.Push(change);
        RestoreTravelTimes(change.After);
        StatusText = "Aktualisierte Fahrzeiten wiederhergestellt.";
        return true;
    }

    private TravelTimeSnapshot CaptureTravelTimes() => new(
        _routeGeometryPoints.ToArray(), _routeLegs.ToArray(), _routeTrafficSegments.ToArray(), _timedStops.ToArray(),
        _lastSuccessfulRouteSignature, RoutingProviderStatusText, _hasUnsavedRouteChanges,
        RouteStops.Where(stop => stop.IsManualStop)
            .Select(stop => new ManualWindowSnapshot(stop, stop.ManualWindowStart, stop.ManualWindowEnd)).ToArray());

    private void RestoreTravelTimes(TravelTimeSnapshot snapshot)
    {
        _routeRebuildDebounceCts?.Cancel();
        Interlocked.Increment(ref _routeGeometryRevision);
        _lastRouteSignature = string.Empty;
        ReplaceRouteComputation(snapshot.Geometry, snapshot.Legs, snapshot.TrafficSegments, snapshot.TimedStops,
            snapshot.Signature, snapshot.ProviderStatus);
        foreach (var window in snapshot.ManualWindows)
        {
            window.Stop.ManualWindowStart = window.Start;
            window.Stop.ManualWindowEnd = window.End;
        }

        var saved = !snapshot.HadUnsavedChanges && LoadedTourId > 0
            ? _savedTours.FirstOrDefault(tour => tour.Id == LoadedTourId)
            : null;
        if (saved is not null)
            RenderSchedule(saved, saved.Stops.OrderBy(stop => stop.Order).ToList());
        else
            RefreshDriveTimesFromCurrentRoute();
        SetRouteChanged(snapshot.HadUnsavedChanges, preserveTravelTimeHistory: true);
        NotifyTravelTimeHistoryChanged();
    }

    private void ReplaceRouteComputation(
        IReadOnlyList<GeoPoint> geometry,
        IReadOnlyList<OsrmRouteLeg> legs,
        IReadOnlyList<OsrmRouteTrafficSegment> trafficSegments,
        IReadOnlyList<RouteStopItem> timedStops,
        string signature,
        string providerStatus)
    {
        _lastSuccessfulRouteSignature = signature;
        _routeGeometryPoints.Clear();
        _routeGeometryPoints.AddRange(geometry);
        _routeLegs.Clear();
        _routeLegs.AddRange(legs);
        _routeTrafficSegments.Clear();
        _routeTrafficSegments.AddRange(trafficSegments);
        _timedStops.Clear();
        _timedStops.AddRange(timedStops);
        RoutingProviderStatusText = providerStatus;
        OnPropertyChanged(nameof(RouteGeometryPoints));
    }

    private void ClearTravelTimeHistory()
    {
        if (_travelTimeUndo.Count == 0 && _travelTimeRedo.Count == 0) return;
        _travelTimeUndo.Clear();
        _travelTimeRedo.Clear();
        NotifyTravelTimeHistoryChanged();
    }

    private void NotifyTravelTimeHistoryChanged()
    {
        OnPropertyChanged(nameof(CanUndoTravelTimeRefresh));
        OnPropertyChanged(nameof(CanRedoTravelTimeRefresh));
    }

    private sealed record TravelTimeChange(TravelTimeSnapshot Before, TravelTimeSnapshot After);

    private sealed record TravelTimeSnapshot(
        GeoPoint[] Geometry,
        OsrmRouteLeg[] Legs,
        OsrmRouteTrafficSegment[] TrafficSegments,
        RouteStopItem[] TimedStops,
        string Signature,
        string ProviderStatus,
        bool HadUnsavedChanges,
        ManualWindowSnapshot[] ManualWindows);

    private sealed record ManualWindowSnapshot(RouteStopItem Stop, string Start, string End);
}

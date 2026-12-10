using System.Collections.ObjectModel;
using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using Tourenplaner.CSharp.App.Views.Dialogs;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.ViewModels.Commands;
using Tourenplaner.CSharp.Application.Abstractions;
using Tourenplaner.CSharp.Application.Common;
using Tourenplaner.CSharp.Application.Services;
using Tourenplaner.CSharp.Domain.Models;
using Tourenplaner.CSharp.Infrastructure.Repositories.Parity;

namespace Tourenplaner.CSharp.App.ViewModels.Sections;

public sealed partial class KarteSectionViewModel
{

    public IReadOnlyList<WebfleetVehicleSnapshot> GetWebfleetVehicleSnapshot() => _webfleetVehicles.ToList();
    public IReadOnlyList<WebfleetTrackEmployeeOption> GetWebfleetTrackEmployeeOptions() => _webfleetVehicles
            .Where(vehicle => _employeeLabelsByWebfleetObjectUid.ContainsKey(vehicle.ObjectUid))
            .Select(vehicle => new WebfleetTrackEmployeeOption(vehicle.ObjectUid, _employeeLabelsByWebfleetObjectUid[vehicle.ObjectUid]))
            .OrderBy(option => option.EmployeeName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(option => option.ObjectUid, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private readonly SemaphoreSlim _webfleetTrackProbeGate = new(1);
    private readonly Dictionary<string, IReadOnlyList<WebfleetTrackPoint>> _webfleetProbedTracks = new(StringComparer.OrdinalIgnoreCase);
    private DateOnly? _webfleetProbedDate;
    private string _webfleetProbedUser = string.Empty;
    private DateTimeOffset _webfleetProbedAt;

    internal async Task<(IReadOnlyList<WebfleetTrackEmployeeOption> Options, bool Failed)> ProbeWebfleetTracksAsync(
        DateOnly date, CancellationToken cancellationToken)
    {
        await _webfleetTrackProbeGate.WaitAsync(cancellationToken);
        try
        {
            _webfleetProbedTracks.Clear();
            _webfleetProbedAt = default;
            _webfleetProbedDate = date;
            var candidates = GetWebfleetTrackEmployeeOptions();
            if (candidates.Count == 0) return ([], false);
            var settings = await _settingsRepository.LoadAsync();
            _webfleetProbedUser = ResolveCurrentSettingsUserName(settings);
            var webfleet = await ResolveWebfleetSettingsAsync(settings);
            if (!webfleet.IsEnabled || !webfleet.HasCredentials) return ([], true);

            var (from, to) = ResolveWebfleetTrackDay(date);
            var client = new WebfleetConnectService();
            var available = new List<WebfleetTrackEmployeeOption>();
            var failed = false;
            foreach (var candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // Let an in-flight request finish before probing the next date or vehicle.
                    var points = await client.GetTrackAsync(webfleet, candidate.ObjectUid, from, to);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (HasUsableWebfleetTrack(points))
                    {
                        available.Add(candidate);
                        _webfleetProbedTracks[candidate.ObjectUid] = points;
                    }
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    failed = true;
                }
            }
            _webfleetProbedAt = DateTimeOffset.UtcNow;
            return (available, failed);
        }
        finally
        {
            _webfleetTrackProbeGate.Release();
        }
    }

    internal static bool HasUsableWebfleetTrack(IEnumerable<WebfleetTrackPoint> points) =>
        points.Where(point => point.Latitude is >= -90 and <= 90 && point.Longitude is >= -180 and <= 180)
            .DistinctBy(point => point.PositionTime)
            .DistinctBy(point => (point.Latitude, point.Longitude)).Take(2).Count() == 2;

    private static (DateTimeOffset From, DateTimeOffset To) ResolveWebfleetTrackDay(DateOnly date) =>
        (new(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)),
         new DateTimeOffset(date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)).AddTicks(-1));
    public IReadOnlyList<WebfleetTrackPoint> GetWebfleetTrackSnapshot() => _webfleetTrackPoints.ToList();
    public IReadOnlyList<WebfleetPauseMarker> GetWebfleetPauseSnapshot() => _webfleetPauseMarkers.ToList();

    public async Task LoadWebfleetTrackAsync(string objectUid, DateOnly date)
    {
        var loadRevision = ++_webfleetTrackLoadRevision;
        try
        {
            await LoadWebfleetTrackCoreAsync(objectUid, date, loadRevision);
        }
        catch (Exception ex)
        {
            if (loadRevision == _webfleetTrackLoadRevision)
                SetWebfleetTrackFailure($"WEBFLEET-Positionsverlauf konnte nicht geladen werden: {ex.Message}");
        }
    }

    private async Task LoadWebfleetTrackCoreAsync(string objectUid, DateOnly date, int loadRevision)
    {
        var vehicle = _webfleetVehicles.FirstOrDefault(x => string.Equals(x.ObjectUid, objectUid, StringComparison.OrdinalIgnoreCase));
        if (vehicle is null)
        {
            StatusText = "Bitte zuerst die Live-Fahrzeugstandorte laden und danach ein Fahrzeug auswählen.";
            return;
        }

        var (from, to) = ResolveWebfleetTrackDay(date);
        var settings = await _settingsRepository.LoadAsync();
        var webfleet = await ResolveWebfleetSettingsAsync(settings);
        if (loadRevision != _webfleetTrackLoadRevision) return;
        if (!webfleet.IsEnabled || !webfleet.HasCredentials)
        {
            _webfleetTrackStatusText = "WEBFLEET ist noch nicht eingerichtet.";
            OnPropertyChanged(nameof(WebfleetTrackStatusText));
            StatusText = "WEBFLEET ist noch nicht eingerichtet.";
            return;
        }

        _webfleetTrackStatusText = string.Empty;
        OnPropertyChanged(nameof(WebfleetTrackStatusText));
        var webfleetService = new WebfleetConnectService();
        var isRefreshingLoadedTrack = _webfleetLiveTrack.Date == date &&
            string.Equals(_webfleetLiveTrack.ObjectUid, vehicle.ObjectUid, StringComparison.OrdinalIgnoreCase);
        var points = !isRefreshingLoadedTrack && _webfleetProbedDate == date &&
                     string.Equals(_webfleetProbedUser, ResolveCurrentSettingsUserName(settings), StringComparison.OrdinalIgnoreCase) &&
                     DateTimeOffset.UtcNow - _webfleetProbedAt < TimeSpan.FromMinutes(2) &&
                     _webfleetProbedTracks.Remove(vehicle.ObjectUid, out var cached)
            ? cached
            : await webfleetService.GetTrackAsync(webfleet, vehicle.ObjectUid, from, to);

        // Publish the actual track immediately. Loading pauses and the planned tour must never delay the visible trace.
        if (loadRevision != _webfleetTrackLoadRevision) return;
        var generation = _webfleetLiveTrack.Begin(objectUid, date, DateTimeOffset.Now);
        _webfleetLiveTrack.MergeHistory(generation, points);
        _webfleetTrackWarning = null;
        var latestVehicle = _webfleetVehicles.FirstOrDefault(x => string.Equals(x.ObjectUid, objectUid, StringComparison.OrdinalIgnoreCase));
        if (latestVehicle is not null) _webfleetLiveTrack.Append(latestVehicle, DateTimeOffset.Now);
        _webfleetPauseMarkers.Clear();
        _webfleetTrackVehicleName = _employeeLabelsByWebfleetObjectUid.TryGetValue(vehicle.ObjectUid, out var employeeName) ? employeeName : vehicle.Name;
        _webfleetTrackRevision++;
        OnPropertyChanged(nameof(WebfleetTrackRevision));
        OnPropertyChanged(nameof(WebfleetTrackVehicleName));
        PublishWebfleetTrackStatus();

        var pauses = Array.Empty<WebfleetPauseMarker>();
        string? pauseWarning = null;
        if (_webfleetTrackDriversByObjectUid.TryGetValue(vehicle.ObjectUid, out var driverAssignment))
        {
            try
            {
                var workingTimes = await webfleetService.GetWorkingTimesAsync(webfleet, driverAssignment.DriverUid, vehicle.ObjectUid, from, to);
                pauses = BuildWebfleetPauseMarkers(workingTimes, points).ToArray();
            }
            catch (Exception ex)
            {
                pauseWarning = $"Pausen konnten nicht geladen werden: {ex.Message}";
            }
        }
        else
        {
            pauseWarning = "Kein WEBFLEET-Fahrer für diesen Mitarbeiter hinterlegt.";
        }
        if (loadRevision != _webfleetTrackLoadRevision || generation != _webfleetLiveTrack.Generation) return;
        _webfleetPauseMarkers.Clear();
        _webfleetPauseMarkers.AddRange(pauses);
        _webfleetTrackRevision++;
        OnPropertyChanged(nameof(WebfleetTrackRevision));
        _webfleetTrackWarning = pauseWarning;
        PublishWebfleetTrackStatus();
        StatusText = _webfleetTrackPoints.Count > 1
            ? $"WEBFLEET-Verlauf für {vehicle.Name}: {_webfleetTrackPoints.Count} Positionen geladen."
            : $"WEBFLEET lieferte für {vehicle.Name} am {date:dd.MM.yyyy} keine ausreichenden Positionsdaten.";
    }

    public void ClearWebfleetTrack()
    {
        _webfleetTrackLoadRevision++;
        _webfleetLiveTrack.Clear();
        _webfleetTrackWarning = null;
        _webfleetPauseMarkers.Clear();
        _webfleetTrackVehicleName = string.Empty;
        _webfleetTrackRevision++;
        OnPropertyChanged(nameof(WebfleetTrackRevision));
        OnPropertyChanged(nameof(WebfleetTrackVehicleName));
        _webfleetTrackStatusText = string.Empty;
        OnPropertyChanged(nameof(WebfleetTrackStatusText));
        StatusText = "WEBFLEET-Positionsverlauf ausgeblendet.";
    }

    private void PublishWebfleetTrackStatus()
    {
        var analysis = _webfleetTrackPoints.Count > 1
            ? BuildWebfleetArrivalAnalysisPayload(_webfleetLiveTrack.ObjectUid, _webfleetLiveTrack.Date, _webfleetTrackPoints)
            : $"Kein Positionsverlauf für den {_webfleetLiveTrack.Date:dd.MM.yyyy} verfügbar.";
        // A loaded trace needs no explanatory/warning text. Keep the optional
        // arrival table, and only report when no usable trace is available.
        _webfleetTrackStatusText = analysis;
        OnPropertyChanged(nameof(WebfleetTrackStatusText));
    }

    public void SetWebfleetTrackFailure(string message)
    {
        _webfleetTrackStatusText = "Fahrzeugverlauf konnte nicht geladen werden.";
        OnPropertyChanged(nameof(WebfleetTrackStatusText));
        StatusText = message;
    }

    public IReadOnlyDictionary<string, TourTimingPreview> GetLoadedTourTimingPreview(int tourId)
    {
        if (tourId <= 0 || tourId != _activeTourId)
        {
            return new Dictionary<string, TourTimingPreview>(StringComparer.OrdinalIgnoreCase);
        }

        return RouteStops
            .Where(stop => !string.IsNullOrWhiteSpace(stop.OrderId))
            .GroupBy(stop => stop.OrderId.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => new TourTimingPreview(
                    group.First().EtaText ?? string.Empty,
                    group.First().EtaRangeText ?? string.Empty,
                    BuildPreviewDeparture(group.First())),
                StringComparer.OrdinalIgnoreCase);
    }

    private static string BuildPreviewDeparture(RouteStopItem stop)
    {
        if (!TimeOnly.TryParseExact(stop.EtaText, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var arrival))
        {
            return string.Empty;
        }

        return arrival.AddMinutes(Math.Max(0, stop.PlannedStayMinutes)).ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private void ScheduleSearchSuggestions(string? value)
    {
        _searchSuggestionCts?.Cancel();
        _searchSuggestionCts?.Dispose();
        _searchSuggestionCts = new CancellationTokenSource();
        var query = (value ?? string.Empty).Trim();
        if (query.Length < 3)
        {
            ReplaceSearchSuggestions([]);
            return;
        }

        _ = LoadSearchSuggestionsAsync(query, _searchSuggestionCts.Token);
    }

    private async Task LoadSearchSuggestionsAsync(string query, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(450, cancellationToken);
            if (!string.Equals(query, (_searchText ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)) return;

            var local = BuildLocalSearchSuggestions(query);
            if (local.Count > 0)
            {
                ReplaceSearchSuggestions(local);
            }

            if (!_searchSuggestionCache.TryGetValue(query, out var remoteSuggestions))
            {
                var remote = await AddressGeocodingService.SearchSuggestionsAsync(query, _tomTomApiKey, 6, cancellationToken);
                remoteSuggestions = remote.Select(x => new MapSearchSuggestionItem(
                    BuildRemoteSuggestionLabel(x), string.Empty, x.Kind,
                    x.Location.Latitude, x.Location.Longitude, null)).ToList();
                if (remoteSuggestions.Count > 0)
                {
                    _searchSuggestionCache[query] = remoteSuggestions;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(query, (_searchText ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
            {
                // Keep matching orders at the top, but always reserve space for
                // TomTom place/address suggestions when both kinds are available.
                var suggestions = remoteSuggestions.Count == 0
                    ? local
                    : local.Take(2).Concat(remoteSuggestions).Take(6).ToList();
                ReplaceSearchSuggestions(suggestions);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer input superseded this request.
        }
    }

    private static string BuildRemoteSuggestionLabel(TomTomSearchSuggestion suggestion)
    {
        if (string.IsNullOrWhiteSpace(suggestion.SecondaryText)) return suggestion.PrimaryText;
        if (suggestion.SecondaryText.Contains(suggestion.PrimaryText, StringComparison.OrdinalIgnoreCase))
            return suggestion.SecondaryText;

        return $"{suggestion.PrimaryText}, {suggestion.SecondaryText}";
    }

    private IReadOnlyList<MapSearchSuggestionItem> BuildLocalSearchSuggestions(string query)
    {
        var normalized = query.Trim();
        return _allOrders
            .Where(x => !x.IsArchived)
            .Where(x => x.Id.Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
                         ResolveRouteStopName(x).Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
                         ResolveStreet(x).Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
                         ResolvePostalCodeCity(x).Contains(normalized, StringComparison.OrdinalIgnoreCase))
            .Take(6)
            .Select(x => new MapSearchSuggestionItem(
                $"Auftrag {x.Id} · {ResolveRouteStopName(x)}",
                BuildRouteStopAddressLine(ResolveStreet(x), ResolvePostalCodeCity(x), x.Address),
                "Auftrag",
                x.Location?.Latitude ?? double.NaN,
                x.Location?.Longitude ?? double.NaN,
                x.Id))
            .ToList();
    }

    private void ReplaceSearchSuggestions(IEnumerable<MapSearchSuggestionItem> suggestions)
    {
        SearchSuggestions.Clear();
        foreach (var suggestion in suggestions.Where(IsAvailableSearchSuggestion).Take(6)) SearchSuggestions.Add(suggestion);
        SelectedSearchSuggestion = SearchSuggestions.FirstOrDefault();
        IsSearchSuggestionsOpen = SearchSuggestions.Count > 0;
    }

    public void CloseSearchSuggestions() => IsSearchSuggestionsOpen = false;

    private bool IsAvailableSearchSuggestion(MapSearchSuggestionItem suggestion) =>
        string.IsNullOrWhiteSpace(suggestion.OrderId) ||
        _allOrders.Any(order => !order.IsArchived &&
            string.Equals(order.Id, suggestion.OrderId, StringComparison.OrdinalIgnoreCase));

    private void RemoveUnavailableSearchSuggestions()
    {
        foreach (var suggestion in SearchSuggestions.Where(x => !IsAvailableSearchSuggestion(x)).ToList())
            SearchSuggestions.Remove(suggestion);
        if (SelectedSearchSuggestion is not null && !SearchSuggestions.Contains(SelectedSearchSuggestion))
            SelectedSearchSuggestion = SearchSuggestions.FirstOrDefault();
        if (SearchSuggestions.Count == 0) IsSearchSuggestionsOpen = false;
    }

    public void MoveSearchSuggestionSelection(int offset)
    {
        if (SearchSuggestions.Count == 0) return;
        var index = SelectedSearchSuggestion is null ? -1 : SearchSuggestions.IndexOf(SelectedSearchSuggestion);
        index = Math.Clamp(index + offset, 0, SearchSuggestions.Count - 1);
        SelectedSearchSuggestion = SearchSuggestions[index];
        IsSearchSuggestionsOpen = true;
    }

    public async Task ApplySearchSuggestionAsync(MapSearchSuggestionItem? suggestion)
    {
        suggestion ??= SelectedSearchSuggestion ?? SearchSuggestions.FirstOrDefault();
        if (suggestion is null) return;
        if (!IsAvailableSearchSuggestion(suggestion))
        {
            RemoveUnavailableSearchSuggestions();
            return;
        }

        _suppressSearchSuggestionRefresh = true;
        // The suggestion label combines fields and is not a searchable order value.
        // Keep the selected order in the matching marker set after confirming it.
        try { SearchText = string.IsNullOrWhiteSpace(suggestion.OrderId) ? suggestion.PrimaryText : suggestion.OrderId; }
        finally { _suppressSearchSuggestionRefresh = false; }
        IsSearchSuggestionsOpen = false;

        if (!string.IsNullOrWhiteSpace(suggestion.OrderId))
        {
            var order = _allOrders.FirstOrDefault(x => string.Equals(x.Id, suggestion.OrderId, StringComparison.OrdinalIgnoreCase));
            var match = MapOrders.FirstOrDefault(x => string.Equals(x.OrderId, suggestion.OrderId, StringComparison.OrdinalIgnoreCase))
                        ?? (order is null ? null : BuildMapOrderItem(order));
            if (match is not null)
            {
                if (await HandleSearchMatchWithoutPinAsync(match)) return;
                SelectedOrder = match;
                _orderOpenedFromSearchId = match.OrderId;
                _searchFocusRevision++;
                OnPropertyChanged(nameof(SearchFocusRevision));
                ClearTemporarySearchPin();
                StatusText = $"Auftrag {suggestion.OrderId} gefunden.";
            }
            return;
        }

        SetTemporarySearchPin(suggestion.Latitude, suggestion.Longitude,
            string.IsNullOrWhiteSpace(suggestion.SecondaryText) ? suggestion.PrimaryText : suggestion.SecondaryText);
        StatusText = $"Adresse gefunden: {suggestion.PrimaryText}";
        await Task.CompletedTask;
    }

    private async Task SearchAsync()
    {
        if (IsSearchSuggestionsOpen && SearchSuggestions.Count > 0)
        {
            await ApplySearchSuggestionAsync(SelectedSearchSuggestion ?? SearchSuggestions[0]);
            return;
        }
        var query = (_searchText ?? string.Empty).Trim();
        RebuildOrderGrid(preserveSelectedOrderInstance: true);
        if (string.IsNullOrWhiteSpace(query))
        {
            ClearTemporarySearchPin();
            return;
        }

        var localExactMatch = FindExactLocalOrderMatch(query);
        if (localExactMatch is not null)
        {
            if (await HandleSearchMatchWithoutPinAsync(localExactMatch))
            {
                return;
            }

            SelectedOrder = localExactMatch;
            _orderOpenedFromSearchId = localExactMatch.OrderId;
            _searchFocusRevision++;
            OnPropertyChanged(nameof(SearchFocusRevision));
            ClearTemporarySearchPin();
            StatusText = $"Auftrag {localExactMatch.OrderId} gefunden.";
            return;
        }

        var localContainsMatch = FindBestLocalSearchMatch(query);
        if (localContainsMatch is not null && await HandleSearchMatchWithoutPinAsync(localContainsMatch))
        {
            return;
        }

        var geocoded = await AddressGeocodingService.TryResolveAddressAsync(
            street: string.Empty,
            postalCode: string.Empty,
            city: string.Empty,
            fallbackAddress: query,
            tomTomApiKey: _tomTomApiKey,
            cacheFilePath: _geocodeCachePath);

        if (MapSearchResultValidator.IsRelevant(query, geocoded))
        {
            SetTemporarySearchPin(geocoded!.Location.Latitude, geocoded.Location.Longitude, query);
            StatusText = $"Adresse gefunden: {query}";
            return;
        }

        if (localContainsMatch is not null)
        {
            SetTemporarySearchPin(localContainsMatch.Latitude, localContainsMatch.Longitude, localContainsMatch.Address);
            StatusText = $"Lokaler Treffer auf Karte markiert: {localContainsMatch.OrderId}";
            return;
        }

        ClearTemporarySearchPin();
        StatusText = $"Kein Treffer für \"{query}\" gefunden.";
    }

    private async Task<bool> HandleSearchMatchWithoutPinAsync(MapOrderItem match)
    {
        var order = _allOrders.FirstOrDefault(x =>
            string.Equals(x.Id, match.OrderId, StringComparison.OrdinalIgnoreCase));
        if (order is null || (!order.IsArchived && DeliveryMethodExtensions.CanUseLiefertour(order) && order.Location is not null))
        {
            return false;
        }

        ClearTemporarySearchPin();
        var reasons = new List<string>();
        if (order.IsArchived)
        {
            reasons.Add("Der Auftrag ist archiviert.");
        }

        if (!DeliveryMethodExtensions.CanUseLiefertour(order))
        {
            reasons.Add($"Die Versandart „{DeliveryMethodExtensions.GetPlanningDeliveryDisplayLabel(order)}“ hat keinen Karten-Pin.");
        }
        else if (order.Location is null)
        {
            reasons.Add("Für die Adresse sind keine Kartenkoordinaten vorhanden.");
        }

        var address = string.Join(", ", new[] { ResolveStreet(order), ResolvePostalCodeCity(order) }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        if (string.IsNullOrWhiteSpace(address))
        {
            address = string.IsNullOrWhiteSpace(order.Address) ? "Keine Adresse hinterlegt" : order.Address;
        }

        var message = $"Ein passender Auftrag wurde gefunden, hat jedoch keinen Pin auf der Karte.\n\nAuftragsnummer: {order.Id}\nAdresse: {address}\n\nGrund: {string.Join(" ", reasons)}";
        StatusText = $"Auftrag {order.Id} gefunden, jedoch ohne Karten-Pin. {string.Join(" ", reasons)}";
        var canEnableAlternative = !order.IsArchived && !order.IsAlternativeDeliveryEnabled &&
            string.Equals(DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(order.DeliveryType),
                DeliveryMethodExtensions.Spediteur, StringComparison.OrdinalIgnoreCase);
        var dialog = new AppMessageDialogWindow(
            canEnableAlternative ? message + "\n\nSoll der Auftrag auf „Spediteur / Gawela“ gewechselt werden?" : message,
            "Auftrag ohne Karten-Pin",
            canEnableAlternative ? MessageBoxButton.YesNo : MessageBoxButton.OK,
            canEnableAlternative ? MessageBoxImage.Question : MessageBoxImage.Information,
            additionalButtonText: "Auftrag anzeigen")
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        dialog.ShowDialog();
        if (dialog.AdditionalActionRequested && ShowOrderInListAsync is not null)
        {
            await ShowOrderInListAsync(order);
            return true;
        }

        if (!canEnableAlternative || dialog.Result != MessageBoxResult.Yes)
        {
            return true;
        }

        order.IsAlternativeDeliveryEnabled = true;
        var geocodingResult = await ApplyDeliveryMethodRoutingAsync(order, order.Location);
        await ReconcileToursWithOrdersAsync(_allOrders);
        await RefreshAfterLocalMutationAsync(preferredOrderId: order.Id);
        SelectedOrder = MapOrders.FirstOrDefault(x => string.Equals(x.OrderId, order.Id, StringComparison.OrdinalIgnoreCase));
        if (SelectedOrder is not null)
        {
            _searchFocusRevision++;
            OnPropertyChanged(nameof(SearchFocusRevision));
        }

        PublishOrderChange(order.Id, order.Id);
        OrderPinAssignmentWarningService.ShowIfNeeded(order, geocodingResult);
        StatusText = $"Auftrag {order.Id} wurde auf „Spediteur / Gawela“ gewechselt.";
        return true;
    }

    private MapOrderItem? FindExactLocalOrderMatch(string query)
    {
        var normalized = query.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        var exact = MapOrders.FirstOrDefault(x =>
            string.Equals((x.OrderId ?? string.Empty).Trim(), normalized, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        var orderModel = _allOrders.Where(x => !x.IsArchived).FirstOrDefault(x =>
            string.Equals((x.Id ?? string.Empty).Trim(), normalized, StringComparison.OrdinalIgnoreCase));
        if (orderModel is null)
        {
            return null;
        }

        return MapOrders.FirstOrDefault(x => string.Equals(x.OrderId, orderModel.Id, StringComparison.OrdinalIgnoreCase))
            ?? BuildMapOrderItem(orderModel);
    }

    private MapOrderItem? FindBestLocalSearchMatch(string query)
    {
        var normalized = query.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        var exact = MapOrders.FirstOrDefault(x =>
            string.Equals((x.OrderId ?? string.Empty).Trim(), normalized, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        var contains = MapOrders.FirstOrDefault(x =>
            (x.OrderId ?? string.Empty).Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
            (x.Customer ?? string.Empty).Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
            (x.Address ?? string.Empty).Contains(normalized, StringComparison.OrdinalIgnoreCase));
        if (contains is not null)
        {
            return contains;
        }

        var orderModel = _allOrders.Where(x => !x.IsArchived).FirstOrDefault(x =>
            (x.Id ?? string.Empty).Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
            (x.CustomerName ?? string.Empty).Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
            (x.Address ?? string.Empty).Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
            BuildStreetLine(x.DeliveryAddress?.Street, x.DeliveryAddress?.HouseNumber).Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
            (x.DeliveryAddress?.PostalCode ?? string.Empty).Contains(normalized, StringComparison.OrdinalIgnoreCase) ||
            (x.DeliveryAddress?.City ?? string.Empty).Contains(normalized, StringComparison.OrdinalIgnoreCase));
        if (orderModel is null)
        {
            return null;
        }

        return MapOrders.FirstOrDefault(x => string.Equals(x.OrderId, orderModel.Id, StringComparison.OrdinalIgnoreCase))
            ?? BuildMapOrderItem(orderModel);
    }

    private void SetTemporarySearchPin(double latitude, double longitude, string label)
    {
        _hasTemporarySearchPin = true;
        _temporarySearchPinLatitude = latitude;
        _temporarySearchPinLongitude = longitude;
        _temporarySearchPinLabel = (label ?? string.Empty).Trim();
        _temporarySearchPinRevision++;
        OnPropertyChanged(nameof(HasTemporarySearchPin));
        OnPropertyChanged(nameof(TemporarySearchPinLatitude));
        OnPropertyChanged(nameof(TemporarySearchPinLongitude));
        OnPropertyChanged(nameof(TemporarySearchPinLabel));
        OnPropertyChanged(nameof(TemporarySearchPinRevision));
    }

    private void ClearTemporarySearchPin()
    {
        if (!_hasTemporarySearchPin && _temporarySearchPinRevision == 0)
        {
            return;
        }

        _hasTemporarySearchPin = false;
        _temporarySearchPinLatitude = 0d;
        _temporarySearchPinLongitude = 0d;
        _temporarySearchPinLabel = string.Empty;
        _temporarySearchPinRevision++;
        OnPropertyChanged(nameof(HasTemporarySearchPin));
        OnPropertyChanged(nameof(TemporarySearchPinLatitude));
        OnPropertyChanged(nameof(TemporarySearchPinLongitude));
        OnPropertyChanged(nameof(TemporarySearchPinLabel));
        OnPropertyChanged(nameof(TemporarySearchPinRevision));
    }

    private void CenterSelectedOrder()
    {
        if (SelectedOrder is null)
        {
            return;
        }

        _searchFocusRevision++;
        OnPropertyChanged(nameof(SearchFocusRevision));
    }

    public async Task RefreshAsync()
    {
        await _orderRefreshGate.WaitAsync();
        try
        {
            await RefreshCoreAsync();
            await RefreshMapCalendarEntriesAsync();
        }
        finally
        {
            _orderRefreshGate.Release();
        }
    }

    private async Task<bool> RefreshCoreAsync(bool maintainData = true, int? expectedLoadedTourId = null)
    {
        var previousTomTomApiKey = _tomTomApiKey;
        var previousTomTomEnableTileCache = _tomTomEnableTileCache;
        var settingsTask = _settingsRepository.LoadAsync();
        var ordersTask = _orderRepository.GetAllAsync();
        var vehiclesTask = _vehicleRepository.LoadAsync();
        var employeesTask = _employeeRepository.LoadAsync();
        var toursTask = maintainData ? null : _tourRepository.LoadAsync();
        await Task.WhenAll(settingsTask, ordersTask, vehiclesTask, employeesTask);

        var settings = await settingsTask;
        var companyLocation = await AddressGeocodingService.TryGeocodeAddressAsync(
            settings.CompanyStreet, settings.CompanyPostalCode, settings.CompanyCity,
            BuildCompanyAddressText(settings.CompanyStreet, settings.CompanyPostalCode, settings.CompanyCity),
            (settings.TomTomApiKey ?? string.Empty).Trim(), _geocodeCachePath);
        var remoteTours = toursTask is null ? null : await toursTask;
        // A new draft may have been started while the read/geocoding was in flight.
        if (!maintainData && (IsLoadedTourEditing || _hasUnsavedRouteChanges ||
            (expectedLoadedTourId.HasValue && LoadedTourId != expectedLoadedTourId.Value))) return false;
        _additionalMaterialGroups = (settings.AdditionalMaterialGroups ?? []).ToList();
        var currentUserName = ResolveCurrentSettingsUserName(settings);
        var userPreference = settings.ResolveUserPreference(currentUserName);
        MapTopBar = userPreference.MapTopBar ?? new();
        LoadNewXmlOrderPreference(currentUserName, userPreference);
        _vehicleData = await vehiclesTask;
        _avisoEmailSubjectTemplate = string.IsNullOrWhiteSpace(userPreference.AvisoEmailSubjectTemplate)
            ? AppSettings.DefaultAvisoEmailSubjectTemplate
            : userPreference.AvisoEmailSubjectTemplate.Trim();
        _companyName = string.IsNullOrWhiteSpace(settings.CompanyName) ? "Firma" : settings.CompanyName.Trim();
        _companyAddress = BuildCompanyAddressText(settings.CompanyStreet, settings.CompanyPostalCode, settings.CompanyCity);
        _statusColorNotSpecified = NormalizeStatusColor(userPreference.StatusColorNotSpecified, AppSettings.DefaultStatusColorNotSpecified);
        _statusColorOrdered = NormalizeStatusColor(userPreference.StatusColorOrdered, AppSettings.DefaultStatusColorOrdered);
        _statusColorOnTheWay = NormalizeStatusColor(userPreference.StatusColorOnTheWay, AppSettings.DefaultStatusColorOnTheWay);
        _statusColorPartiallyReady = NormalizeStatusColor(userPreference.StatusColorPartiallyReady, AppSettings.DefaultStatusColorPartiallyReady);
        _statusColorPendingPreparation = NormalizeStatusColor(userPreference.StatusColorPendingPreparation, AppSettings.DefaultStatusColorPendingPreparation);
        _statusColorInStock = NormalizeStatusColor(userPreference.StatusColorInStock, AppSettings.DefaultStatusColorInStock);
        _statusColorPlanned = NormalizeStatusColor(userPreference.StatusColorPlanned, AppSettings.DefaultStatusColorPlanned);
        ProductStatusVisualService.Configure(
            _statusColorNotSpecified,
            _statusColorOrdered,
            _statusColorOnTheWay,
            _statusColorInStock);
        _mapUseDistinctPlannedTourColors = userPreference.MapUseDistinctPlannedTourColors;
        _mapAutoOpenDetailsOnPinSelection = userPreference.MapAutoOpenDetailsOnPinSelection;
        _mapSearchDimNonMatchingPins = userPreference.MapSearchDimNonMatchingPins;
        _mapPinInfoCardShowName = userPreference.MapPinInfoCardShowName;
        _mapOpenPinInfoCardOnHover = userPreference.MapOpenPinInfoCardOnHover;
        _mapPinInfoCardShowOrderNumber = userPreference.MapPinInfoCardShowOrderNumber;
        _mapPinInfoCardShowStreet = userPreference.MapPinInfoCardShowStreet;
        _mapPinInfoCardShowPostalCodeCity = userPreference.MapPinInfoCardShowPostalCodeCity;
        _mapPinInfoCardShowNotes = userPreference.MapPinInfoCardShowNotes;
        _mapPinInfoCardShowProducts = userPreference.MapPinInfoCardShowProducts;
        _mapPinInfoCardShowTotalWeight = userPreference.MapPinInfoCardShowTotalWeight;
        _pinInfoCardScale = userPreference.PinInfoCardScale is >= 0.7d and <= 1.8d
            ? userPreference.PinInfoCardScale
            : AppSettings.DefaultPinInfoCardScale;
        _pinInfoCardZoomBehaviorStrength = userPreference.PinInfoCardZoomBehaviorStrength is >= 0.2d and <= 4.0d
            ? userPreference.PinInfoCardZoomBehaviorStrength
            : AppSettings.DefaultPinInfoCardZoomBehaviorStrength;
        _mapRouteCapacityWarningThresholdPercent = userPreference.MapRouteCapacityWarningThresholdPercent is < 0 or > 100
            ? AppSettings.DefaultMapRouteCapacityWarningThresholdPercent
            : userPreference.MapRouteCapacityWarningThresholdPercent;
        _tomTomApiKey = (settings.TomTomApiKey ?? string.Empty).Trim();
        _tomTomShowTrafficFlow = false;
        _tomTomTrafficRefreshSeconds = userPreference.TomTomTrafficRefreshSeconds < 15 ? AppSettings.DefaultTomTomTrafficRefreshSeconds : userPreference.TomTomTrafficRefreshSeconds;
        _tomTomRouteRecalcDebounceMs = userPreference.TomTomRouteRecalcDebounceMs is < 100 or > 10000
            ? AppSettings.DefaultTomTomRouteRecalcDebounceMs
            : userPreference.TomTomRouteRecalcDebounceMs;
        _tomTomVehicleOnlyMaxSpeedKmh = userPreference.TomTomVehicleOnlyMaxSpeedKmh is < 1 or > 250
            ? AppSettings.DefaultTomTomVehicleOnlyMaxSpeedKmh
            : userPreference.TomTomVehicleOnlyMaxSpeedKmh;
        _tomTomVehicleWithTrailerMaxSpeedKmh = userPreference.TomTomVehicleWithTrailerMaxSpeedKmh is < 1 or > 250
            ? AppSettings.DefaultTomTomVehicleWithTrailerMaxSpeedKmh
            : userPreference.TomTomVehicleWithTrailerMaxSpeedKmh;
        _trafficBufferPercentFrom0500To0730 = ResolveTrafficBufferPercent(
            userPreference.TrafficBufferPercentFrom0500To0730,
            userPreference.TrafficBufferPercentPerThirtyMinutes,
            AppSettings.DefaultTrafficBufferPercentFrom0500To0730);
        _trafficBufferPercentFrom0730To0900 = ResolveTrafficBufferPercent(
            userPreference.TrafficBufferPercentFrom0730To0900,
            userPreference.TrafficBufferPercentPerThirtyMinutes,
            AppSettings.DefaultTrafficBufferPercentFrom0730To0900);
        _trafficBufferPercentFrom0900To1530 = ResolveTrafficBufferPercent(
            userPreference.TrafficBufferPercentFrom0900To1530,
            userPreference.TrafficBufferPercentPerThirtyMinutes,
            AppSettings.DefaultTrafficBufferPercentFrom0900To1530);
        _trafficBufferPercentFrom1530To1830 = ResolveTrafficBufferPercent(
            userPreference.TrafficBufferPercentFrom1530To1830,
            userPreference.TrafficBufferPercentPerThirtyMinutes,
            AppSettings.DefaultTrafficBufferPercentFrom1530To1830);
        _stayMinutesFreiBordsteinkante = AppSettings.NormalizeStayMinutes(
            settings.StayMinutesFreiBordsteinkante,
            AppSettings.DefaultStayMinutesFreiBordsteinkante);
        _stayMinutesMitVerteilung = AppSettings.NormalizeStayMinutes(
            settings.StayMinutesMitVerteilung,
            AppSettings.DefaultStayMinutesMitVerteilung);
        _stayMinutesMitVerteilungMontage = AppSettings.NormalizeStayMinutes(
            settings.StayMinutesMitVerteilungMontage,
            AppSettings.DefaultStayMinutesMitVerteilungMontage);
        _tomTomTrafficSeverityMode = AppSettings.NormalizeTomTomTrafficSeverityMode(userPreference.TomTomTrafficSeverityMode);
        _scheduleService.SetTrafficBufferPercentProfile(
            _trafficBufferPercentFrom0500To0730,
            _trafficBufferPercentFrom0730To0900,
            _trafficBufferPercentFrom0900To1530,
            _trafficBufferPercentFrom1530To1830);
        _tomTomEnableTileCache = userPreference.TomTomEnableTileCache;
        settings.MapOverlayPreferencesByUser ??= new Dictionary<string, MapOverlayUserPreference>(StringComparer.OrdinalIgnoreCase);
        if (settings.MapOverlayPreferencesByUser.TryGetValue(currentUserName, out var overlayPreference) && overlayPreference is not null)
        {
            _tomTomMapOverlayStyle = NormalizeMapOverlayStyle(overlayPreference.Style);
            _tomTomShowTrafficFlow = overlayPreference.TrafficRasterOptInConfirmed && overlayPreference.ShowTrafficFlow;
            _tomTomShowTrafficIncidents = overlayPreference.TrafficRasterOptInConfirmed && overlayPreference.ShowTrafficIncidents;
            _tomTomShowRoadLabels = overlayPreference.ShowRoadLabels;
            _tomTomShowPoi = overlayPreference.ShowPoi;
            _tomTomUseVehicleDimensions = overlayPreference.UseVehicleDimensions;
            _tomTomUseVehicleWeightRestrictions = overlayPreference.UseVehicleWeightRestrictions;
            _tomTomUseDepartAtTraffic = overlayPreference.UseDepartAtTraffic;
            _tomTomAvoidFerries = overlayPreference.AvoidFerries;
        }
        else
        {
            _tomTomMapOverlayStyle = AppSettings.DefaultMapOverlayStyle;
            _tomTomShowTrafficFlow = false;
            _tomTomShowTrafficIncidents = false;
            _tomTomShowRoadLabels = true;
            _tomTomShowPoi = true;
            _tomTomUseVehicleDimensions = false;
            _tomTomUseVehicleWeightRestrictions = false;
            _tomTomUseDepartAtTraffic = true;
            _tomTomAvoidFerries = true;
        }
        if (!string.Equals(previousTomTomApiKey, _tomTomApiKey, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(TomTomApiKey));
        }
        OnPropertyChanged(nameof(TomTomShowTrafficFlow));
        OnPropertyChanged(nameof(TomTomShowTrafficIncidents));
        OnPropertyChanged(nameof(TomTomShowRoadLabels));
        OnPropertyChanged(nameof(TomTomShowPoi));
        OnPropertyChanged(nameof(TomTomUseVehicleDimensions));
        OnPropertyChanged(nameof(TomTomUseVehicleWeightRestrictions));
        OnPropertyChanged(nameof(TomTomUseDepartAtTraffic));
        OnPropertyChanged(nameof(TomTomAvoidFerries));
        OnPropertyChanged(nameof(TomTomMapOverlayStyle));
        OnPropertyChanged(nameof(TomTomTrafficRefreshSeconds));
        OnPropertyChanged(nameof(TomTomRouteRecalcDebounceMs));
        OnPropertyChanged(nameof(TomTomVehicleOnlyMaxSpeedKmh));
        OnPropertyChanged(nameof(TomTomVehicleWithTrailerMaxSpeedKmh));
        OnPropertyChanged(nameof(CurrentRouteAppliedMaxSpeedKmh));
        OnPropertyChanged(nameof(HasCurrentRouteAppliedMaxSpeed));
        if (previousTomTomEnableTileCache != _tomTomEnableTileCache)
        {
            OnPropertyChanged(nameof(TomTomEnableTileCache));
        }
        OnPropertyChanged(nameof(MapPinInfoCardShowName));
        OnPropertyChanged(nameof(MapOpenPinInfoCardOnHover));
        OnPropertyChanged(nameof(MapPinInfoCardShowOrderNumber));
        OnPropertyChanged(nameof(MapPinInfoCardShowStreet));
        OnPropertyChanged(nameof(MapPinInfoCardShowPostalCodeCity));
        OnPropertyChanged(nameof(MapPinInfoCardShowNotes));
        OnPropertyChanged(nameof(MapPinInfoCardShowProducts));
        OnPropertyChanged(nameof(MapPinInfoCardShowTotalWeight));
        OnPropertyChanged(nameof(PinInfoCardScale));
        OnPropertyChanged(nameof(PinInfoCardScalePercentText));
        OnPropertyChanged(nameof(PinInfoCardZoomBehaviorStrength));
        OnPropertyChanged(nameof(PinInfoCardZoomBehaviorStrengthText));
        var (defaultHour, defaultMinute) = ParseStartTimePartsOrDefault(userPreference.TourDefaultStartTime);
        _defaultRouteStartHour = defaultHour;
        _defaultRouteStartMinute = defaultMinute;
        NotifyLegendColorsChanged();
        IsDetailsPanelExpanded = userPreference.MapDetailsPanelExpanded;
        _companyLocation = companyLocation;
        _employeeLabelsById.Clear();
        _employeeLabelsByWebfleetObjectUid.Clear();
        _employeeIdsByWebfleetObjectUid.Clear();
        _webfleetTrackDriversByObjectUid.Clear();
        foreach (var employee in await employeesTask)
        {
            if (!string.IsNullOrWhiteSpace(employee.Id))
            {
                _employeeLabelsById[employee.Id] = employee.DisplayName;
            }
            if (!employee.IsDeleted && !string.IsNullOrWhiteSpace(employee.WebfleetObjectUid) && !string.IsNullOrWhiteSpace(employee.DisplayName))
            {
                _employeeLabelsByWebfleetObjectUid[employee.WebfleetObjectUid.Trim()] = employee.DisplayName;
                if (!string.IsNullOrWhiteSpace(employee.Id))
                {
                    _employeeIdsByWebfleetObjectUid[employee.WebfleetObjectUid.Trim()] = employee.Id.Trim();
                }
                if (!string.IsNullOrWhiteSpace(employee.WebfleetDriverUid))
                {
                    _webfleetTrackDriversByObjectUid[employee.WebfleetObjectUid.Trim()] = new WebfleetTrackDriverAssignment(
                        employee.WebfleetDriverUid.Trim(),
                        employee.WebfleetDriverName.Trim());
                }
            }
        }
        EnsureCompanyAnchors();
        OnPropertyChanged(nameof(CompanyMarker));
        var loadedOrders = DeduplicateOrders(await ordersTask);
        _allOrders.Clear();
        _allOrders.AddRange(loadedOrders);

        var beforeMaintenance = OrderMaintenancePersistenceService.CreateSnapshot(_allOrders);
        var statusSynchronized = maintainData && SyncDerivedOrderStatuses(_allOrders);
        var deliveriesSynchronized = maintainData && SynchronizePartialDeliveries(_allOrders);
        var suspiciousLocationsCleared = maintainData && AddressGeocodingService.ClearSuspiciousSharedOrderLocations(_allOrders) > 0;
        var locationBackfilled = maintainData && await BackfillMissingLocationsAsync();
        if (statusSynchronized || deliveriesSynchronized || suspiciousLocationsCleared || locationBackfilled)
        {
            await OrderMaintenancePersistenceService.SaveChangesAsync(_orderRepository, beforeMaintenance, _allOrders);
        }

        RefreshOrderFilterOptions();
        RebuildOrderGrid();
        await LoadSavedToursAsync(reconcile: maintainData, loadedTours: remoteTours);
        RebuildPlannedTourRouteOverlays();
        if (maintainData) RequestRouteGeometryRebuild();
        UpdateRouteSummary();
        return true;
    }

    private async Task RefreshAfterLocalMutationAsync(int? preferredTourId = null, string? preferredOrderId = null,
        bool reconcileTours = true)
    {
        // Successful local writes have already updated _allOrders. Only reload tours,
        // then rebuild the derived UI state instead of reloading every repository and
        // repeating settings/geocoding work through RefreshAsync().
        RebuildOrderGrid(preferredOrderId ?? SelectedOrder?.OrderId);
        await LoadSavedToursAsync(preferredTourId, reconcileTours);
        RebuildPlannedTourRouteOverlays();
        RequestRouteGeometryRebuild();
        UpdateRouteSummary();
    }

    private OrderDelivery? FindSelectedDelivery(Order order) => string.IsNullOrWhiteSpace(SelectedOrder?.DeliveryId)
        ? null
        : (order.Deliveries ?? []).FirstOrDefault(x => string.Equals(x.Id, SelectedOrder.DeliveryId, StringComparison.OrdinalIgnoreCase));

    private IReadOnlyList<OrderProductInfo> GetSelectedDeliveryProducts()
    {
        var order = FindSelectedOrderModel();
        if (order is null)
        {
            return [];
        }
        var delivery = FindSelectedDelivery(order);
        if (delivery is null)
        {
            return order.Products ?? [];
        }
        var quantities = (delivery.Lines ?? []).ToDictionary(x => x.OrderProductPositionId, x => x.Quantity, StringComparer.OrdinalIgnoreCase);
        return (order.Products ?? []).Select(x => quantities.TryGetValue(x.PositionId, out var quantity) && quantity != 0
            ? new OrderProductInfo
            {
                PositionId = x.PositionId,
                ExternalPositionId = x.ExternalPositionId,
                Name = x.Name,
                Supplier = x.Supplier,
                ExpectedDelivery = x.ExpectedDelivery,
                Quantity = quantity,
                UnitWeightKg = OrderProductFormatter.ResolveUnitWeightKg(x),
                WeightKg = OrderProductFormatter.ResolveUnitWeightKg(x) * quantity,
                Dimensions = x.Dimensions,
                EffectiveUnitWeightKg = x.EffectiveUnitWeightKg,
                RequiresNoVehicleSpace = x.RequiresNoVehicleSpace,
                EffectiveDimensions = x.EffectiveDimensions,
                DeliveryStatus = x.DeliveryStatus
            }
            : new OrderProductInfo()).ToList();
    }

    private double ResolveSelectedDeliveryWeight(Order order)
    {
        var delivery = FindSelectedDelivery(order);
        return delivery is null ? order.ResolveTotalWeightKg() : new OrderDeliveryService().ResolveWeightKg(order, delivery);
    }

    private static string FormatOrderAddress(Order? order)
    {
        if (order is null)
        {
            return "Keine Auswahl";
        }

        var lines = new[]
        {
            (order.OrderAddress?.Name ?? string.Empty).Trim(),
            BuildStreetLine(order.OrderAddress?.Street, order.OrderAddress?.HouseNumber),
            string.Join(' ', new[]
            {
                (order.OrderAddress?.PostalCode ?? string.Empty).Trim(),
                (order.OrderAddress?.City ?? string.Empty).Trim()
            }.Where(x => !string.IsNullOrWhiteSpace(x)))
        }
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .ToList();

        return lines.Count == 0
            ? (string.IsNullOrWhiteSpace(order.Address) ? "Keine Auswahl" : NormalizeUiText(order.Address))
            : NormalizeUiText(string.Join(Environment.NewLine, lines));
    }

    private static string FormatDeliveryAddress(Order? order)
    {
        if (order is null)
        {
            return "Keine Auswahl";
        }

        var lines = new[]
        {
            (order.DeliveryAddress?.Name ?? string.Empty).Trim(),
            (order.DeliveryAddress?.ContactPerson ?? string.Empty).Trim(),
            BuildStreetLine(order.DeliveryAddress?.Street, order.DeliveryAddress?.HouseNumber),
            string.Join(' ', new[]
            {
                (order.DeliveryAddress?.PostalCode ?? string.Empty).Trim(),
                (order.DeliveryAddress?.City ?? string.Empty).Trim()
            }.Where(x => !string.IsNullOrWhiteSpace(x)))
        }
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .ToList();

        return lines.Count == 0
            ? (string.IsNullOrWhiteSpace(order.CustomerName) ? "Keine Auswahl" : NormalizeUiText(order.CustomerName))
            : NormalizeUiText(string.Join(Environment.NewLine, lines));
    }

    public void AddOrderToRouteById(string orderId)
    {
        if (!EnsureCurrentRouteCanBeModified()) return;

        var match = FindMapOrderByMarkerOrOrderId(orderId);
        if (match is null)
        {
            return;
        }

        SelectedOrder = match;
        AddSelectedOrderToRoute();
    }

    public async Task ManuallyPlaceOrderPinAsync(string? orderId)
    {
        var normalizedOrderId = FindMapOrderByMarkerOrOrderId(orderId)?.OrderId ?? (orderId ?? string.Empty).Trim();
        var orderIndex = _allOrders.FindIndex(x =>
            string.Equals(x.Id, normalizedOrderId, StringComparison.OrdinalIgnoreCase));
        if (orderIndex < 0 || _allOrders[orderIndex].Location is null)
        {
            StatusText = $"Auftrag {normalizedOrderId}: Pin konnte nicht geöffnet werden.";
            return;
        }

        var order = _allOrders[orderIndex];
        var originalAddress = BuildRouteStopAddressLine(
            ResolveStreet(order),
            ResolvePostalCodeCity(order),
            order.Address);
        var currentLocation = order.Location!;
        var resolutionTask = AddressGeocodingService.TryResolveOrderWithDiagnosticsAsync(
            order,
            TomTomApiKey,
            _geocodeCachePath);
        var provisionalResult = new AddressGeocodingResult(
            currentLocation,
            true,
            originalAddress,
            "Wird geladen",
            null,
            ResultFreeformAddress: originalAddress);

        var dialog = new PinAddressInfoDialogWindow(
            order,
            originalAddress,
            provisionalResult,
            string.Empty,
            TomTomApiKey,
            currentLocation,
            order.IsLocationManuallySet,
            order.ManualLocationRequiresReview,
            resolutionTask)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };

        if (dialog.ShowDialog() != true || dialog.SelectedLocation is null)
        {
            return;
        }

        var updated = JsonSerializer.Deserialize<Order>(JsonSerializer.Serialize(order))!;
        updated.Location = dialog.SelectedLocation;
        updated.IsLocationManuallySet = dialog.IsSelectedLocationManual;
        updated.ManualLocationAddress = dialog.IsSelectedLocationManual ? originalAddress : string.Empty;
        updated.ManualLocationRequiresReview = false;

        if (_orderMutationRepository is not null)
        {
            await _orderMutationRepository.UpsertAsync(updated);
        }
        else
        {
            var snapshot = _allOrders.ToList();
            snapshot[orderIndex] = updated;
            await _orderRepository.SaveAllAsync(snapshot);
        }

        _allOrders[orderIndex] = updated;
        foreach (var stop in RouteStops.Where(x =>
                     string.Equals(x.OrderId, normalizedOrderId, StringComparison.OrdinalIgnoreCase)))
        {
            stop.Latitude = updated.Location.Latitude;
            stop.Longitude = updated.Location.Longitude;
        }

        RebuildOrderGrid(normalizedOrderId);
        RouteVisualRevision++;
        StatusText = $"Pin für Auftrag {normalizedOrderId} wurde aktualisiert.";
    }

    public IReadOnlyList<RouteStopItem> GetRouteSnapshot()
    {
        return RouteStops
            .Where(IsOrderStop)
            .Select(x => new RouteStopItem
            {
                Position = x.Position,
                DisplayIndex = x.DisplayIndex,
                OrderId = x.OrderId,
                DeliveryId = x.DeliveryId,
                DeliverySequenceNumber = x.DeliverySequenceNumber,
                Customer = x.Customer,
                Address = x.Address,
                Latitude = x.Latitude,
                Longitude = x.Longitude,
                PlannedStayMinutes = x.PlannedStayMinutes,
                EmployeeInfoText = x.EmployeeInfoText,
                DeliveryLabel = x.DeliveryLabel,
                IsManualStop = x.IsManualStop
            })
            .ToList();
    }

    public MapOrderVisualInfo ResolveOrderVisualInfo(string? orderId, string? deliveryId = null)
    {
        var order = _allOrders.FirstOrDefault(x => string.Equals(x.Id, orderId, StringComparison.OrdinalIgnoreCase));
        if (order is null)
        {
            return new MapOrderVisualInfo(
                DeliveryLabel: "Frei Bordsteinkante",
                StatusLabel: Order.DefaultOrderStatus,
                IsAssigned: false,
                AvisoStatusLabel: "nicht avisiert",
                HasPendingPreparation: false,
                IstVorauszahlung: false,
                IsLocationManuallySet: false,
                ManualLocationRequiresReview: false,
                StatusColorHex: ResolveOrderStatusColor((string?)null, isAssigned: false));
        }

        var delivery = string.IsNullOrWhiteSpace(deliveryId)
            ? null
            : (order.Deliveries ?? []).FirstOrDefault(x => string.Equals(x.Id, deliveryId, StringComparison.OrdinalIgnoreCase));
        var isAssigned = delivery is null
            ? IsOrderAssignedOrInDraftRoute(order)
            : !string.IsNullOrWhiteSpace(delivery.AssignedTourId) || RouteStops.Any(x =>
                string.Equals(x.OrderId, order.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.DeliveryId, delivery.Id, StringComparison.OrdinalIgnoreCase));
        return new MapOrderVisualInfo(
            DeliveryLabel: NormalizeDeliveryType(order.DeliveryType),
            StatusLabel: ResolveEffectiveOrderStatus(order, delivery),
            IsAssigned: isAssigned,
            AvisoStatusLabel: NormalizeAvisoStatus(order.AvisoStatus),
            HasPendingPreparation: HasPendingPreparationProduct(ResolveStatusProducts(order, delivery)),
            IstVorauszahlung: order.IstVorauszahlung,
            IsLocationManuallySet: order.IsLocationManuallySet,
            ManualLocationRequiresReview: order.ManualLocationRequiresReview,
            StatusColorHex: ResolveOrderStatusColor(order, delivery, isAssigned));
    }

    public MapOrderOverlapAddress ResolveOrderOverlapAddress(string? orderId)
    {
        var order = _allOrders.FirstOrDefault(x => string.Equals(x.Id, orderId, StringComparison.OrdinalIgnoreCase));
        return order is null
            ? new MapOrderOverlapAddress(string.Empty, string.Empty)
            : new MapOrderOverlapAddress(ResolveStreet(order), ResolvePostalCodeCity(order));
    }

    public IReadOnlyList<GeoPoint> GetRouteGeometrySnapshot()
    {
        if (_isReturnToCompanyLegVisible || _routeGeometryPoints.Count < 2)
        {
            return _routeGeometryPoints.ToList();
        }

        var lastDeliveryStop = RouteStops
            .Where(x => !IsCompanyStop(x) && !IsPauseStop(x) && HasValidCoordinate(x))
            .LastOrDefault();
        if (lastDeliveryStop is null)
        {
            return _routeGeometryPoints.ToList();
        }

        return BuildVisibleRouteGeometry(
            _routeGeometryPoints,
            lastDeliveryStop.Latitude,
            lastDeliveryStop.Longitude,
            RouteStops.TakeWhile(stop => !ReferenceEquals(stop, lastDeliveryStop))
                .Where(stop => !IsCompanyStop(stop) && !IsPauseStop(stop) && HasValidCoordinate(stop))
                .Select(stop => new GeoPoint(stop.Latitude, stop.Longitude)).ToList());
    }

    public IReadOnlyList<OsrmRouteTrafficSegment> GetRouteTrafficSegmentSnapshot()
    {
        var visiblePointCount = GetRouteGeometrySnapshot().Count;
        if (visiblePointCount < 2)
        {
            return Array.Empty<OsrmRouteTrafficSegment>();
        }

        return _routeTrafficSegments
            .Where(x => x.StartIndex < visiblePointCount - 1)
            .Select(x => new OsrmRouteTrafficSegment(
                x.StartIndex,
                Math.Min(x.EndIndex, visiblePointCount - 1),
                x.TrafficLevel))
            .Where(x => x.EndIndex > x.StartIndex)
            .ToList();
    }

    internal static IReadOnlyList<GeoPoint> BuildVisibleRouteGeometry(
        IReadOnlyList<GeoPoint> geometry,
        double latitude,
        double longitude,
        IReadOnlyList<GeoPoint>? precedingStops = null)
    {
        // A route can pass the final destination on its way to an earlier stop.
        // Only search for its arrival after all preceding stops have been visited.
        var startIndex = 0;
        foreach (var stop in precedingStops ?? [])
        {
            var precedingIndex = FindClosestGeometryIndex(geometry, stop.Latitude, stop.Longitude, startIndex);
            if (precedingIndex >= 0) startIndex = precedingIndex;
        }
        var bestIndex = FindClosestGeometryIndex(geometry, latitude, longitude, startIndex);
        return bestIndex < 0 ? geometry.ToList() : geometry.Take(bestIndex + 1).ToList();
    }

    private static int FindClosestGeometryIndex(IReadOnlyList<GeoPoint> geometry, double latitude,
        double longitude, int startIndex)
    {
        var bestIndex = -1;
        var bestDistanceSquared = double.MaxValue;
        for (var i = startIndex; i < geometry.Count; i++)
        {
            var latitudeDelta = geometry[i].Latitude - latitude;
            var longitudeDelta = geometry[i].Longitude - longitude;
            var distanceSquared = latitudeDelta * latitudeDelta + longitudeDelta * longitudeDelta;
            if (distanceSquared < bestDistanceSquared)
            {
                bestDistanceSquared = distanceSquared;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    public string GetActiveRoutePolylineColor()
    {
        var totalWeightKg = ResolveDraftRouteOrderWeightKg();
        totalWeightKg += ResolveAdditionalMaterialWeightKg(_currentAdditionalMaterials);
        var assignments = BuildVehicleAssignments(
            _currentRouteVehicleId,
            _currentRouteTrailerId,
            _currentRouteSecondaryVehicleId,
            _currentRouteSecondaryTrailerId, _currentRouteAdditionalVehicles);
        return ResolveRoutePolylineColorHex(totalWeightKg, assignments);
    }

    public IReadOnlyList<PlannedTourRouteOverlay> GetPlannedTourRouteOverlaySnapshot()
    {
        if (!IsAllPlannedToursVisible && _selectedTourOverviewId <= 0)
        {
            return [];
        }

        return _plannedTourRouteOverlays
            .Select(x => x.Clone())
            .ToList();
    }

    public void SelectRouteStopByOrderId(string orderId)
    {
        var selectedMarker = FindMapOrderByMarkerOrOrderId(orderId);
        var selectedDeliveryId = selectedMarker?.DeliveryId ?? string.Empty;
        if (string.IsNullOrWhiteSpace(selectedDeliveryId))
        {
            _ = TryParseDeliveryMarkerId(orderId, out _, out selectedDeliveryId);
        }
        var resolvedOrderId = ResolveCanonicalOrderId(orderId);
        var match = RouteStops.FirstOrDefault(x =>
            (string.Equals(x.OrderId, resolvedOrderId, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(x.OrderId, orderId, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(selectedDeliveryId) ||
             string.Equals(x.DeliveryId, selectedDeliveryId, StringComparison.OrdinalIgnoreCase)));
        if (match is not null)
        {
            _preferLegSelectionVisual = false;
            SelectedRouteStop = match;
            if (ReferenceEquals(SelectedRouteStop, match))
            {
                UpdateRouteSelectionVisuals(match, selectLeg: false);
            }

            SelectOrderDetailsById(match.MarkerId);
            if (SelectedOrder is not null)
            {
                IsDetailsOpen = true;
                IsDetailsPanelExpanded = true;
            }
        }
        else
        {
            UpdateRouteSelectionVisuals(null, selectLeg: false);
            SelectOrderDetailsById(resolvedOrderId);
        }
    }

    public void SelectRouteLegByOrderId(string orderId)
    {
        var resolvedOrderId = ResolveCanonicalOrderId(orderId);
        var match = RouteStops.FirstOrDefault(x =>
            string.Equals(x.OrderId, resolvedOrderId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(x.OrderId, orderId, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            _preferLegSelectionVisual = true;
            SelectedRouteStop = match;
            UpdateRouteSelectionVisuals(match, selectLeg: true);
        }
        else
        {
            UpdateRouteSelectionVisuals(null, selectLeg: true);
        }
    }

    public void SelectOrderDetailsByOrderId(string? orderId)
    {
        SelectOrderDetailsById(orderId);
    }

    public void SelectOrderFromMapPin(string? orderId)
    {
        // A regular map pin and a planned route stop are mutually exclusive selections.
        // Clear the previous route-stop highlight before opening the new pin's details.
        if (SelectedRouteStop is not null)
        {
            SelectedRouteStop = null;
        }

        var previousSuppress = _suppressAutoDetailsOpenForNextSelection;
        _suppressAutoDetailsOpenForNextSelection = !_mapAutoOpenDetailsOnPinSelection;
        try
        {
            var match = FindMapOrderByMarkerOrOrderId(orderId);
            if (match is not null)
            {
                SelectedOrder = match;
            }
            else
            {
                SelectOrderDetailsById(orderId);
            }
        }
        finally
        {
            _suppressAutoDetailsOpenForNextSelection = previousSuppress;
        }
    }

    private MapOrderItem? FindMapOrderByMarkerOrOrderId(string? value)
    {
        var normalized = (value ?? string.Empty).Trim();
        return MapOrders.FirstOrDefault(x => string.Equals(x.MarkerId, normalized, StringComparison.OrdinalIgnoreCase))
               ?? MapOrders.FirstOrDefault(x => string.Equals(x.OrderId, normalized, StringComparison.OrdinalIgnoreCase));
    }

    public async Task FocusTourAsync(int tourId, bool reconcileTours = true)
    {
        var isChangingTour = _activeTourId != tourId;
        if (isChangingTour && _hasUnsavedRouteChanges && RouteStops.Any(x => !IsCompanyStop(x)))
        {
            var confirmSwitch = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Die aktuelle Tour hat ungespeicherte Änderungen.\n\nMöchtest du wirklich zu einer anderen Tour wechseln?",
                "Ungespeicherte Änderungen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirmSwitch != MessageBoxResult.Yes)
            {
                return;
            }
            SetRouteChanged(false);
        }

        if (_loadedTourLeaseId > 0 && _loadedTourLeaseId != tourId)
        {
            ReleaseLoadedTourLeases();
        }
        if (isChangingTour) await RefreshDeferredRemoteChangesAsync();

        await LoadSavedToursAsync(tourId, reconcile: reconcileTours);
        await LoadTourIntoRouteAsync(tourId);
    }

    public async Task FocusTourOverviewAsync(int tourId)
    {
        if (tourId <= 0)
        {
            return;
        }

        var target = TourOverviewItems.FirstOrDefault(item => item.TourId == tourId);
        if (target is null)
        {
            await LoadSavedToursAsync(tourId);
            target = TourOverviewItems.FirstOrDefault(item => item.TourId == tourId);
        }

        if (target is not null)
        {
            SelectedTourOverviewItem = target;
        }
    }

    public void ClearTourOverviewSelection()
    {
        SelectedTourOverviewItem = null;
    }

    public void ToggleBatchOrderSelectionById(string? orderId)
    {
        var normalizedOrderId = (orderId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedOrderId))
        {
            return;
        }

        var mapOrder = GetMapMarkerSnapshot()
            .FirstOrDefault(x => string.Equals(x.OrderId, normalizedOrderId, StringComparison.OrdinalIgnoreCase));
        if (mapOrder is null)
        {
            return;
        }

        if (_selectedBatchOrderIds.Contains(normalizedOrderId))
        {
            _selectedBatchOrderIds.Remove(normalizedOrderId);
        }
        else
        {
            _selectedBatchOrderIds.Add(normalizedOrderId);
        }

        if (SelectedOrder is null ||
            !string.Equals(SelectedOrder.OrderId, normalizedOrderId, StringComparison.OrdinalIgnoreCase))
        {
            SelectOrderDetailsById(normalizedOrderId);
        }

        NotifyBatchOrderSelectionChanged();
        RebuildOrderGrid(normalizedOrderId);
    }

    public void SetHoveredTourOverviewId(int tourId)
    {
        var normalized = tourId > 0 ? tourId : 0;
        if (_hoveredTourOverviewId == normalized)
        {
            return;
        }

        _hoveredTourOverviewId = normalized;
        OnPropertyChanged(nameof(PlannedTourOverlayHighlightTourId));
    }

    public void SelectTourOverviewById(int tourId)
    {
        if (tourId <= 0)
        {
            return;
        }

        var target = TourOverviewItems.FirstOrDefault(x => x.TourId == tourId);
        if (target is null)
        {
            return;
        }

        SelectedTourOverviewItem = target;
    }

    public async Task FocusAndEditTourAsync(int tourId)
    {
        await FocusTourAsync(tourId);

        if (EditSelectedTourCommand?.CanExecute(null) == true)
        {
            EditSelectedTourCommand.Execute(null);
        }
    }

    public bool MoveRouteStopByOrderIds(string sourceOrderId, string targetOrderId, bool insertAfter)
    {
        if (!EnsureCurrentRouteCanBeModified()) return false;

        if (string.IsNullOrWhiteSpace(sourceOrderId) || string.IsNullOrWhiteSpace(targetOrderId))
        {
            return false;
        }

        if (string.Equals(sourceOrderId, targetOrderId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var source = RouteStops.FirstOrDefault(x => string.Equals(x.OrderId, sourceOrderId, StringComparison.OrdinalIgnoreCase));
        var target = RouteStops.FirstOrDefault(x => string.Equals(x.OrderId, targetOrderId, StringComparison.OrdinalIgnoreCase));
        if (source is null || target is null || IsCompanyStop(source) || IsCompanyStop(target))
        {
            return false;
        }

        var sourceIndex = RouteStops.IndexOf(source);
        if (sourceIndex < 0)
        {
            return false;
        }

        RouteStops.RemoveAt(sourceIndex);
        var targetIndex = RouteStops.IndexOf(target);
        if (targetIndex < 0)
        {
            RouteStops.Insert(Math.Min(sourceIndex, RouteStops.Count), source);
            return false;
        }

        var insertIndex = insertAfter ? targetIndex + 1 : targetIndex;
        insertIndex = Math.Max(0, Math.Min(insertIndex, RouteStops.Count));
        RouteStops.Insert(insertIndex, source);
        SelectedRouteStop = source;
        RebuildPositions(calculateRouteImmediately: true);
        MarkRouteChanged();
        return true;
    }

    public bool MovePauseBlockByAnchorOrderIds(string sourceAnchorOrderId, string targetOrderId, bool insertAfter)
    {
        if (!EnsureCurrentRouteCanBeModified()) return false;

        if (string.IsNullOrWhiteSpace(sourceAnchorOrderId) || string.IsNullOrWhiteSpace(targetOrderId))
        {
            return false;
        }

        var sourceAnchor = RouteStops.FirstOrDefault(x => string.Equals(x.OrderId, sourceAnchorOrderId, StringComparison.OrdinalIgnoreCase));
        var target = RouteStops.FirstOrDefault(x => string.Equals(x.OrderId, targetOrderId, StringComparison.OrdinalIgnoreCase));
        if (sourceAnchor is null || target is null || IsCompanyStop(sourceAnchor) || IsCompanyStop(target) || IsPauseStop(target))
        {
            return false;
        }

        var pauses = GetPauseStopsAfter(sourceAnchor);
        if (pauses.Count == 0)
        {
            return false;
        }

        if (string.Equals(sourceAnchor.OrderId, target.OrderId, StringComparison.OrdinalIgnoreCase) && insertAfter)
        {
            return false;
        }

        foreach (var pause in pauses)
        {
            RouteStops.Remove(pause);
        }

        var targetIndex = RouteStops.IndexOf(target);
        if (targetIndex < 0)
        {
            foreach (var pause in pauses)
            {
                RouteStops.Add(pause);
            }

            return false;
        }

        var insertIndex = insertAfter ? targetIndex + 1 : targetIndex;
        insertIndex = Math.Max(0, Math.Min(insertIndex, RouteStops.Count));
        for (var i = 0; i < pauses.Count; i++)
        {
            RouteStops.Insert(insertIndex + i, pauses[i]);
        }

        SelectedRouteStop = target;
        RebuildPositions(calculateRouteImmediately: true);
        MarkRouteChanged();
        return true;
    }

    public void SwapRouteStops(string sourceOrderId, string targetOrderId)
    {
        if (!EnsureCurrentRouteCanBeModified()) return;

        var swapped = _mapRouteService.SwapStops(ToMapRouteStops(), sourceOrderId, targetOrderId);
        ApplyRouteStops(swapped, sourceOrderId, calculateRouteImmediately: true);
    }

    public void UpdateRouteStopCoordinates(string orderId, double lat, double lon)
    {
        if (!EnsureCurrentRouteCanBeModified()) return;

        var match = RouteStops.FirstOrDefault(x => string.Equals(x.OrderId, orderId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            return;
        }

        match.Latitude = lat;
        match.Longitude = lon;
        RebuildPositions(calculateRouteImmediately: true);
        MarkRouteChanged();
    }

    public async Task EditSelectedRouteStopStayMinutesAsync()
    {
        if (!EnsureCurrentRouteCanBeModified()) return;

        var selectedStop = SelectedRouteStop;
        if (selectedStop is null || IsCompanyStop(selectedStop))
        {
            return;
        }

        var isManualStop = IsManualStop(selectedStop);
        if (isManualStop)
        {
            // Calculate the same current arrival window used for normal stops.
            RefreshDriveTimesFromCurrentRoute();
            var manualDialog = new ManualRouteStopDialogWindow(
                selectedStop.Customer,
                selectedStop.PlannedStayMinutes,
                selectedStop.EmployeeInfoText, selectedStop.ManualAvisoStatus)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };
            if (manualDialog.ShowDialog() != true)
            {
                return;
            }

            var previousStay = selectedStop.PlannedStayMinutes;
            selectedStop.PlannedStayMinutes = manualDialog.StayMinutes;
            if (!TryApplyManualStopAvisoStatus(selectedStop, manualDialog.AvisoStatus, out var avisoError))
            {
                selectedStop.PlannedStayMinutes = previousStay;
                RefreshDriveTimesFromCurrentRoute();
                AppMessageBox.Show(avisoError, "Avisierung nicht möglich", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            selectedStop.Customer = manualDialog.StopName;
            selectedStop.PlannedStayMinutes = manualDialog.StayMinutes;
            selectedStop.EmployeeInfoText = manualDialog.Notes;
            NotifyManualStopDetailsChanged();
            RebuildPositions();
            SelectedRouteStop = selectedStop;
            SelectedOrder = null;
            IsDetailsOpen = true;
            IsDetailsPanelExpanded = true;
            NotifyManualStopDetailsChanged();
            MarkRouteChanged();
            StatusText = $"Stopp \"{selectedStop.Customer}\" gespeichert.";
            return;
        }

        var order = IsPauseStop(selectedStop) || isManualStop
            ? null
            : _allOrders.FirstOrDefault(x => string.Equals(x.Id, selectedStop.OrderId, StringComparison.OrdinalIgnoreCase));
        var currentAvisoStatus = NormalizeAvisoStatus(order?.AvisoStatus);
        var dialog = new RouteStopStayMinutesDialogWindow(
            selectedStop.PlannedStayMinutes,
            order is null ? [] : _avisoStatusOptions,
            currentAvisoStatus,
            selectedStop.EmployeeInfoText)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };

        if (dialog.ShowDialog() != true || dialog.StayMinutes is null)
        {
            return;
        }

        selectedStop.PlannedStayMinutes = dialog.StayMinutes.Value;
        selectedStop.EmployeeInfoText = dialog.EmployeeInfoText;

        var selectedAvisoStatus = NormalizeAvisoStatus(dialog.SelectedAvisoStatus);
        RefreshDriveTimesFromCurrentRoute();
        if ((string.Equals(selectedAvisoStatus, "Informiert", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(selectedAvisoStatus, "Bestätigt", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(selectedStop.ScheduleConflictText))
        {
            MarkRouteChanged();
            StatusText = "Aufenthalt geändert. Avisierung nicht möglich: Bitte zuerst den Zeitfensterkonflikt lösen.";
            return;
        }
        var avisoStatusChanged = false;
        var keepFixedArrivalWindow = false;
        if (order is not null &&
            !string.Equals(NormalizeAvisoStatus(order.AvisoStatus), selectedAvisoStatus, StringComparison.OrdinalIgnoreCase))
        {
            keepFixedArrivalWindow = ShouldKeepFixedArrivalWindowAfterAvisoReset(
                NormalizeAvisoStatus(order.AvisoStatus),
                selectedAvisoStatus);
            avisoStatusChanged = true;
            order.AvisoStatus = selectedAvisoStatus;
            selectedStop.AvisoStatus = selectedAvisoStatus;
            if (SelectedOrder is not null &&
                string.Equals(SelectedOrder.OrderId, order.Id, StringComparison.OrdinalIgnoreCase))
            {
                SelectedOrder.AvisoStatusLabel = selectedAvisoStatus;
            }

            RebuildOrderGrid(order.Id);
            RebuildTourOverviewItems();
            OnPropertyChanged(nameof(RouteStops));
            OnPropertyChanged(nameof(DetailAvisoStatus));
            PublishOrderChange(order.Id, order.Id);
        }
        RefreshDriveTimesFromCurrentRoute();
        if (order is not null && avisoStatusChanged)
        {
            await UpdateArrivalWindowFixationAsync(order, selectedAvisoStatus, keepFixedArrivalWindow);
        }
        MarkRouteChanged();
        StatusText = IsPauseStop(selectedStop)
            ? $"Pausendauer gespeichert: {selectedStop.PlannedStayMinutes} min."
            : isManualStop
                ? $"Aufenthaltsdauer für Stopp \"{selectedStop.Customer}\" gespeichert: {selectedStop.PlannedStayMinutes} min."
                : $"Stoppdaten für Auftrag {selectedStop.OrderId} gespeichert (Aufenthalt {selectedStop.PlannedStayMinutes} min, Aviso {selectedAvisoStatus}).";

    }

    public Task EditRouteStartTimeAsync()
    {
        if (!EnsureCurrentRouteCanBeModified()) return Task.CompletedTask;
        var dialog = new RouteStartTimeDialogWindow(RouteStartTime)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        if (dialog.ShowDialog() == true) ApplyEditedRouteStartTime(dialog.SelectedTime);
        return Task.CompletedTask;
    }

    internal void ApplyEditedRouteStartTime(string time)
    {
        if (!CanModifyCurrentRoute() || string.Equals(time, RouteStartTime, StringComparison.Ordinal)) return;
        if (!TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return;
        var wasSuppressed = _suppressRouteChangeTracking;
        _suppressRouteChangeTracking = true;
        try
        {
            RouteStartHour = parsed.Hour.ToString("00", CultureInfo.InvariantCulture);
            RouteStartMinute = parsed.Minute.ToString("00", CultureInfo.InvariantCulture);
        }
        finally { _suppressRouteChangeTracking = wasSuppressed; }
        MarkRouteChanged();
        ApplyRouteStartTimeFromInput();
        StatusText = "Abfahrtszeit geändert. Bitte die Tour speichern.";
    }
    public Task AddPauseAfterSelectedRouteStopAsync()
    {
        if (!EnsureCurrentRouteCanBeModified()) return Task.CompletedTask;

        if (SelectedRouteStop is null || IsCompanyStop(SelectedRouteStop))
        {
            return Task.CompletedTask;
        }

        var dialog = new RouteStopStayMinutesDialogWindow(DefaultPauseMinutes)
        {
            Owner = System.Windows.Application.Current?.MainWindow,
            Title = "Pause einfügen"
        };

        if (dialog.ShowDialog() != true || dialog.StayMinutes is null)
        {
            return Task.CompletedTask;
        }

        var sourceIndex = RouteStops.IndexOf(SelectedRouteStop);
        if (sourceIndex < 0)
        {
            return Task.CompletedTask;
        }

        var insertIndex = Math.Min(sourceIndex + 1, Math.Max(0, RouteStops.Count - 1));
        var pauseStop = new RouteStopItem
        {
            OrderId = $"{PauseStopIdPrefix}{Guid.NewGuid():N}",
            Customer = "Pause",
            Address = string.Empty,
            Latitude = double.NaN,
            Longitude = double.NaN,
            PlannedStayMinutes = Math.Max(0, dialog.StayMinutes.Value),
            IsPauseStop = true,
            EmployeeInfoText = string.Empty
        };

        RouteStops.Insert(insertIndex, pauseStop);
        SelectedRouteStop = RouteStops[Math.Max(0, sourceIndex)];
        RebuildPositions();
        MarkRouteChanged();
        StatusText = $"Pause mit {pauseStop.PlannedStayMinutes} min eingefügt.";
        return Task.CompletedTask;
    }

    internal bool TryApplyManualStopAvisoStatus(RouteStopItem stop, string status, out string error)
    {
        if (ArrivalWindowFixation.IsFixedStatus(status) && !EnsureCurrentRouteTimingReady())
        {
            error = "Bitte warten, bis die Fahrzeiten berechnet sind, und die Avisierung erneut versuchen.";
            return false;
        }
        var oldStatus = stop.ManualAvisoStatus;
        var oldStart = stop.ManualWindowStart;
        var oldEnd = stop.ManualWindowEnd;
        ApplyManualStopAvisoStatus(stop, status);
        RefreshDriveTimesFromCurrentRoute();
        error = ArrivalWindowFixation.IsFixedStatus(status) &&
                (string.IsNullOrWhiteSpace(stop.ManualWindowStart) || !string.IsNullOrWhiteSpace(stop.ScheduleConflictText))
            ? (string.IsNullOrWhiteSpace(stop.ScheduleConflictText)
                ? "Bitte zuerst die Tour berechnen, damit ein gültiges Zeitfenster vorliegt."
                : stop.ScheduleConflictText)
            : string.Empty;
        if (error.Length == 0) return true;
        stop.ManualAvisoStatus = oldStatus;
        stop.ManualWindowStart = oldStart;
        stop.ManualWindowEnd = oldEnd;
        stop.AvisoStatus = oldStatus;
        RefreshDriveTimesFromCurrentRoute();
        return false;
    }
    internal static void ApplyManualStopAvisoStatus(RouteStopItem stop, string status)
    {
        var keepPromise = ArrivalWindowFixation.IsFixedStatus(stop.ManualAvisoStatus) && ArrivalWindowFixation.IsFixedStatus(status);
        stop.ManualAvisoStatus = status;
        if (!keepPromise)
        {
            stop.ManualWindowStart = string.Empty;
            stop.ManualWindowEnd = string.Empty;
            if (ArrivalWindowFixation.IsFixedStatus(status) && TryParseArrivalRange(stop.EtaRangeText, out var start, out var end))
            {
                stop.ManualWindowStart = start;
                stop.ManualWindowEnd = end;
            }
        }
        stop.AvisoStatus = status;
    }
    private string? GetSearchPinAddress(double latitude, double longitude)
    {
        // The map bridge rounds coordinates to six decimal places.
        if (!_hasTemporarySearchPin || string.IsNullOrWhiteSpace(_temporarySearchPinLabel)
            || Math.Abs(latitude - _temporarySearchPinLatitude) > 0.000001
            || Math.Abs(longitude - _temporarySearchPinLongitude) > 0.000001)
            return null;

        return _temporarySearchPinLabel;
    }

    public async Task AddManualRouteStopAsync(double latitude, double longitude)
    {
        if (ShowRouteStopsPanel && !EnsureCurrentRouteCanBeModified()) return;

        if (!double.IsFinite(latitude) || !double.IsFinite(longitude) ||
            latitude is < -90 or > 90 || longitude is < -180 or > 180)
        {
            return;
        }

        var targetTourId = ResolveCurrentTourId();
        var targetStops = RouteStops.ToArray();
        var searchAddress = GetSearchPinAddress(latitude, longitude);
        var dialog = new ManualRouteStopDialogWindow
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        StatusText = "Adresse für den neuen Stopp wird ermittelt...";
        var resolvedAddress = searchAddress ?? await AddressGeocodingService.TryReverseGeocodeAddressAsync(
            latitude,
            longitude,
            _tomTomApiKey);
        var address = string.IsNullOrWhiteSpace(resolvedAddress)
            ? $"{latitude:F6}, {longitude:F6}"
            : resolvedAddress;

        var manualStop = new RouteStopItem
        {
            OrderId = $"{ManualStopIdPrefix}{Guid.NewGuid():N}",
            Customer = dialog.StopName,
            Address = address,
            Latitude = latitude,
            Longitude = longitude,
            PlannedStayMinutes = dialog.StayMinutes,
            IsManualStop = true,
            ManualAvisoStatus = dialog.AvisoStatus,
            AvisoStatus = dialog.AvisoStatus,
            EmployeeInfoText = dialog.Notes
        };

        AddManualStopToRoute(manualStop, targetTourId, targetStops);
    }

    private bool AddManualStopToRoute(RouteStopItem manualStop, int targetTourId, IReadOnlyList<RouteStopItem> targetStops)
    {
        // The modal dialog and reverse geocoding both yield to the UI. Never insert into a different tour
        // or a draft whose stops have changed while the lookup was running.
        if (ResolveCurrentTourId() != targetTourId || !RouteStops.SequenceEqual(targetStops))
        {
            StatusText = "Die Tour wurde während der Adressabfrage geändert. Bitte den Stopp erneut hinzufügen.";
            return false;
        }
        if (ShowRouteStopsPanel && !CanModifyCurrentRoute()) return false;

        if (!ShowRouteStopsPanel)
        {
            // An overview selection is not an editable route. Start a new draft,
            // just as when adding the first order, so saving cannot overwrite it.
            ClearRoute(rebuildOrderGrid: false);
        }
        if (!CanModifyCurrentRoute()) return false;

        var endIndex = RouteStops
            .Select((stop, index) => new { stop, index })
            .FirstOrDefault(x => IsCompanyStop(x.stop) && string.Equals(x.stop.OrderId, CompanyEndStopId, StringComparison.OrdinalIgnoreCase))
            ?.index ?? RouteStops.Count;

        RouteStops.Insert(endIndex, manualStop);
        SelectedRouteStop = manualStop;
        RebuildPositions(calculateRouteImmediately: true);
        RebuildOrderGrid();
        MarkRouteChanged();
        StatusText = $"Stopp \"{manualStop.Customer}\" mit {manualStop.PlannedStayMinutes} min hinzugefügt.";
        return true;
    }

    public Task EditPauseAfterSelectedRouteStopAsync()
    {
        if (!EnsureCurrentRouteCanBeModified()) return Task.CompletedTask;

        if (SelectedRouteStop is null || IsCompanyStop(SelectedRouteStop))
        {
            return Task.CompletedTask;
        }

        var pauses = GetPauseStopsAfter(SelectedRouteStop);
        if (pauses.Count == 0)
        {
            return Task.CompletedTask;
        }

        var currentMinutes = pauses.Sum(x => Math.Max(0, x.PlannedStayMinutes));
        var dialog = new RouteStopStayMinutesDialogWindow(currentMinutes)
        {
            Owner = System.Windows.Application.Current?.MainWindow,
            Title = "Pause bearbeiten"
        };

        if (dialog.ShowDialog() != true || dialog.StayMinutes is null)
        {
            return Task.CompletedTask;
        }

        var targetMinutes = Math.Max(0, dialog.StayMinutes.Value);
        pauses[0].PlannedStayMinutes = targetMinutes;
        for (var i = pauses.Count - 1; i >= 1; i--)
        {
            RouteStops.Remove(pauses[i]);
        }

        RebuildPositions();
        MarkRouteChanged();
        StatusText = $"Pause auf {targetMinutes} min geändert.";
        return Task.CompletedTask;
    }

    public void RemovePauseAfterSelectedRouteStop()
    {
        if (!EnsureCurrentRouteCanBeModified()) return;

        if (SelectedRouteStop is null || IsCompanyStop(SelectedRouteStop))
        {
            return;
        }

        var pauses = GetPauseStopsAfter(SelectedRouteStop);
        if (pauses.Count == 0)
        {
            return;
        }

        foreach (var pause in pauses)
        {
            RouteStops.Remove(pause);
        }

        RebuildPositions();
        MarkRouteChanged();
        StatusText = "Pause entfernt.";
    }

    public bool HasPauseAfterSelectedRouteStop()
    {
        return SelectedRouteStop is not null &&
               !IsCompanyStop(SelectedRouteStop) &&
               GetPauseStopsAfter(SelectedRouteStop).Count > 0;
    }

    private List<RouteStopItem> GetPauseStopsAfter(RouteStopItem routeStop)
    {
        var pauses = new List<RouteStopItem>();
        var startIndex = RouteStops.IndexOf(routeStop);
        if (startIndex < 0)
        {
            return pauses;
        }

        for (var i = startIndex + 1; i < RouteStops.Count; i++)
        {
            var candidate = RouteStops[i];
            if (IsPauseStop(candidate))
            {
                pauses.Add(candidate);
                continue;
            }

            break;
        }

        return pauses;
    }

    private void TogglePinInfoCards()
    {
        ArePinInfoCardsVisible = !ArePinInfoCardsVisible;
    }

    private void NotifyLegendColorsChanged()
    {
        OnPropertyChanged(nameof(LegendStatusColorNotSpecified));
        OnPropertyChanged(nameof(LegendStatusColorOrdered));
        OnPropertyChanged(nameof(LegendStatusColorOnTheWay));
        OnPropertyChanged(nameof(LegendStatusColorPartiallyReady));
        OnPropertyChanged(nameof(LegendStatusColorPendingPreparation));
        OnPropertyChanged(nameof(LegendStatusColorInStock));
        OnPropertyChanged(nameof(LegendStatusColorPlanned));
        OnPropertyChanged(nameof(LegendAvisoBadgeColorNotAvisiert));
        OnPropertyChanged(nameof(LegendAvisoBadgeColorInformiert));
        OnPropertyChanged(nameof(LegendAvisoBadgeColorBestaetigt));
        OnPropertyChanged(nameof(DetailOrderStatusColor));
        OnPropertyChanged(nameof(DetailOrderStatusBadgeBackgroundColor));
        RaiseDetailProductCollectionsChanged();
    }

    private string _confirmedFullTourSignature = string.Empty;
    internal Func<TourRecord?, bool> ConfirmFullTourWarning { get; set; } = tour => TourFullWarning.Confirm(tour);

    private bool ConfirmFullTourAddition(TourRecord? tour, bool onlyIfChanged = false)
    {
        if (tour?.IsFull != true) return true;
        var signature = JsonSerializer.Serialize(new { tour.Id, tour.FullReason, tour.FullNote });
        if (onlyIfChanged && signature == _confirmedFullTourSignature) return true;
        if (!ConfirmFullTourWarning(tour)) return false;
        _confirmedFullTourSignature = signature;
        return true;
    }

    private void AddSelectedOrderToRoute()
    {
        if (SelectedOrder is null)
        {
            return;
        }

        if (!ConfirmOrderReassignmentIfNeeded(SelectedOrder))
        {
            return;
        }

        if (!RouteStops.Any(stop => string.Equals(stop.OrderId, SelectedOrder.OrderId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(stop.DeliveryId, SelectedOrder.DeliveryId, StringComparison.OrdinalIgnoreCase)) &&
            !ConfirmFullTourAddition(_savedTours.FirstOrDefault(tour => tour.Id == LoadedTourId))) return;

        if (!TryAddOrderToDraftRoute(SelectedOrder))
        {
            var existing = RouteStops.FirstOrDefault(x => string.Equals(x.OrderId, SelectedOrder.OrderId, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                SelectedRouteStop = existing;
            }
            return;
        }

        RebuildPositions(calculateRouteImmediately: true);
        RebuildOrderGrid();
        MarkRouteChanged();
    }

    private bool CanAddSelectedOrderToCurrentRoute()
    {
        return CanModifyCurrentRoute() && SelectedOrder is not null && ShowRouteStopsPanel;
    }

    private bool CanAddSelectedOrderToNewTour()
    {
        return SelectedOrder is not null && !ShowRouteStopsPanel;
    }

    private void AddSelectedOrderToNewTour()
    {
        if (SelectedOrder is null)
        {
            return;
        }

        // A route only selected in the overview is not loaded for editing. Clear that
        // selection before adding, otherwise saving would overwrite the selected tour
        // with a route containing only the newly added stop.
        // AddSelectedOrderToRoute rebuilds the locally cached order grid after the
        // new draft route has been created. Avoid rebuilding it once here as well.
        ClearRoute(rebuildOrderGrid: false);
        AddSelectedOrderToRoute();
    }

    private bool TryAddOrderToDraftRoute(MapOrderItem order)
    {
        var existing = RouteStops.FirstOrDefault(x =>
            string.Equals(x.OrderId, order.OrderId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.DeliveryId, order.DeliveryId, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return false;
        }

        var item = new RouteStopItem
        {
            Position = 0,
            OrderId = order.OrderId,
            DeliveryId = order.DeliveryId,
            DeliverySequenceNumber = order.DeliverySequenceNumber,
            Customer = ResolveRouteStopName(order.OrderId, order.Customer),
            Address = BuildRouteStopAddressLine(order.Street, order.PostalCodeCity, order.Address),
            Latitude = order.Latitude,
            Longitude = order.Longitude,
            DeliveryLabel = order.DeliveryLabel,
            PlannedStayMinutes = ResolveDefaultServiceMinutesForDeliveryType(order.DeliveryLabel)
        };

        var endIndex = RouteStops
            .Select((stop, index) => new { stop, index })
            .FirstOrDefault(x => IsCompanyStop(x.stop) && string.Equals(x.stop.OrderId, CompanyEndStopId, StringComparison.OrdinalIgnoreCase))
            ?.index ?? RouteStops.Count;

        RouteStops.Insert(endIndex, item);
        return true;
    }

    private IReadOnlyList<MapOrderItem> GetSelectedBatchMapOrders()
    {
        if (_selectedBatchOrderIds.Count == 0)
        {
            return [];
        }

        return GetMapMarkerSnapshot()
            .Where(x => _selectedBatchOrderIds.Contains(x.OrderId))
            .GroupBy(x => x.OrderId, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First())
            .ToList();
    }

    private bool CanAddSelectedOrdersToRoute()
    {
        return CanModifyCurrentRoute() && GetSelectedBatchMapOrders().Count > 0;
    }

    private bool CanRemoveSelectedOrdersFromTour()
    {
        if (!CanModifyCurrentRoute())
        {
            return false;
        }

        if (_selectedBatchOrderIds.Count == 0)
        {
            return false;
        }

        foreach (var orderId in _selectedBatchOrderIds)
        {
            var order = _allOrders.FirstOrDefault(x => string.Equals(x.Id, orderId, StringComparison.OrdinalIgnoreCase));
            if (order is not null && IsOrderAssignedOrInDraftRoute(order))
            {
                return true;
            }

            if (RouteStops.Any(x => !IsCompanyStop(x) && string.Equals(x.OrderId, orderId, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private void ClearSelectedBatchOrders()
    {
        if (_selectedBatchOrderIds.Count == 0)
        {
            return;
        }

        _selectedBatchOrderIds.Clear();
        NotifyBatchOrderSelectionChanged();
        RebuildOrderGrid(SelectedOrder?.OrderId);
    }

    private void NotifyBatchOrderSelectionChanged(bool raiseCommandStates = true)
    {
        OnPropertyChanged(nameof(SelectedBatchOrderCount));
        OnPropertyChanged(nameof(HasSelectedBatchOrders));
        OnPropertyChanged(nameof(SelectedBatchOrderSummary));
        if (raiseCommandStates)
        {
            RaiseCommandStates();
        }
    }

    private bool ConfirmBatchReassignmentIfNeeded(IReadOnlyList<MapOrderItem> orders)
    {
        var targetTourId = ResolveCurrentTourId();
        var reassignedOrders = orders
            .Where(order =>
            {
                var assignedTourIdText = (order.AssignedTourId ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(assignedTourIdText))
                {
                    return false;
                }

                if (!int.TryParse(assignedTourIdText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var assignedTourId) || assignedTourId <= 0)
                {
                    return true;
                }

                return assignedTourId != targetTourId;
            })
            .ToList();

        if (reassignedOrders.Count == 0)
        {
            return true;
        }

        var targetTourLabel = targetTourId > 0
            ? BuildTourLabelById(targetTourId.ToString(CultureInfo.InvariantCulture))
            : "die aktuelle neue Route";
        var message =
            $"{reassignedOrders.Count} markierte Aufträge sind bereits anderen Touren zugeordnet.\n\n" +
            $"Beim Speichern werden diese nach {targetTourLabel} umgeplant.\n\n" +
            "Trotzdem alle markierten Aufträge hinzufügen?";

        var result = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            message,
            "Aufträge bereits eingeplant",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        return result == MessageBoxResult.Yes;
    }

    private void AddSelectedOrdersToRoute()
    {
        var selectedOrders = GetSelectedBatchMapOrders();
        if (selectedOrders.Count == 0)
        {
            return;
        }

        if (!ConfirmBatchReassignmentIfNeeded(selectedOrders))
        {
            return;
        }

        if (selectedOrders.Any(order => !RouteStops.Any(stop =>
                string.Equals(stop.OrderId, order.OrderId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(stop.DeliveryId, order.DeliveryId, StringComparison.OrdinalIgnoreCase))) &&
            !ConfirmFullTourAddition(_savedTours.FirstOrDefault(tour => tour.Id == LoadedTourId))) return;

        var added = 0;
        var alreadyInRoute = 0;
        foreach (var order in selectedOrders)
        {
            if (TryAddOrderToDraftRoute(order))
            {
                added++;
            }
            else
            {
                alreadyInRoute++;
            }
        }

        if (added > 0)
        {
            RebuildPositions(calculateRouteImmediately: true);
            RebuildOrderGrid();
            MarkRouteChanged();
        }

        StatusText = added > 0
            ? $"{added} Auftrag/Aufträge zur Route hinzugefügt. Bereits vorhanden: {alreadyInRoute}."
            : "Alle markierten Aufträge sind bereits in der aktuellen Route.";
    }

    private bool ConfirmOrderReassignmentIfNeeded(MapOrderItem order)
    {
        var assignedTourIdText = (order.AssignedTourId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(assignedTourIdText))
        {
            return true;
        }

        var targetTourId = ResolveCurrentTourId();
        if (int.TryParse(assignedTourIdText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var assignedTourId) &&
            assignedTourId > 0 &&
            assignedTourId == targetTourId)
        {
            // Already assigned to the currently edited tour.
            return true;
        }

        var assignedTourLabel = BuildTourLabelById(assignedTourIdText);
        var targetTourLabel = targetTourId > 0
            ? BuildTourLabelById(targetTourId.ToString(CultureInfo.InvariantCulture))
            : "die aktuelle neue Route";

        var message =
            $"Der Auftrag {order.OrderId} ist bereits in {assignedTourLabel} eingeplant.\n\n" +
            $"Wenn du fortfährst, wird der Auftrag beim Speichern nach {targetTourLabel} umgeplant.\n\n" +
            "Trotzdem hinzufügen?";

        var result = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            message,
            "Auftrag bereits eingeplant",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        return result == MessageBoxResult.Yes;
    }

    private string BuildTourLabelById(string? tourIdText)
    {
        var text = (tourIdText ?? string.Empty).Trim();
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tourId) || tourId <= 0)
        {
            return $"Tour {text}";
        }

        var match = _savedTours.FirstOrDefault(x => x.Id == tourId);
        if (match is not null && !string.IsNullOrWhiteSpace(match.Name))
        {
            return $"Tour {tourId} ({match.Name.Trim()})";
        }

        return $"Tour {tourId}";
    }

    private void RemoveSelectedRouteStop()
    {
        if (SelectedRouteStop is null)
        {
            return;
        }

        if (IsCompanyStop(SelectedRouteStop))
        {
            return;
        }

        PushDraftRouteStopRemovalSnapshot(SelectedRouteStop);

        RouteStops.Remove(SelectedRouteStop);
        SelectedRouteStop = RouteStops.FirstOrDefault(x => !IsCompanyStop(x));
        RebuildPositions(calculateRouteImmediately: true);
        RebuildOrderGrid();
        MarkRouteChanged();
    }

    public bool TryUndoDraftRouteStopRemoval()
    {
        if (!EnsureCurrentRouteCanBeModified()) return false;

        if (_draftRouteStopRemovalUndoStack.Count == 0)
        {
            return false;
        }

        var snapshot = _draftRouteStopRemovalUndoStack.Pop();
        ApplyRouteStops(
            snapshot.RouteStops,
            snapshot.SelectedOrderId,
            markRouteChanged: false,
            calculateRouteImmediately: true);
        RebuildOrderGrid(snapshot.SelectedOrderId);
        SetRouteChanged(snapshot.HadUnsavedRouteChanges);
        StatusText = $"Stopp {snapshot.SelectedOrderId} wurde wiederhergestellt.";
        RaiseDraftRouteStopUndoStateChanged();
        return true;
    }

    private async Task RemoveSelectedOrderFromTourAsync()
    {
        var order = FindSelectedOrderModel();
        if (order is null)
        {
            return;
        }

        var isInDraftRoute = RouteStops.Any(x =>
            !IsCompanyStop(x) &&
            string.Equals(x.OrderId, order.Id, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(SelectedOrder?.DeliveryId) || string.Equals(x.DeliveryId, SelectedOrder.DeliveryId, StringComparison.OrdinalIgnoreCase)));

        if (!IsOrderAssignedOrInDraftRoute(order))
        {
            if (!isInDraftRoute)
            {
                return;
            }

            var draftOrderId = order.Id;
            RemoveDraftRouteStop(draftOrderId, SelectedOrder?.DeliveryId);

            RebuildPositions(calculateRouteImmediately: true);
            RebuildOrderGrid(draftOrderId);
            MarkRouteChanged();
            if (_selectedBatchOrderIds.Remove(draftOrderId))
            {
                NotifyBatchOrderSelectionChanged();
            }
            SelectedOrder = MapOrders.FirstOrDefault(x => string.Equals(x.OrderId, draftOrderId, StringComparison.OrdinalIgnoreCase))
                           ?? BuildMapOrderItem(order);
            StatusText = $"Auftrag {draftOrderId} wurde aus der aktuellen Route entfernt.";
            return;
        }

        var selectedOrderId = order.Id;
        var selectedDelivery = string.IsNullOrWhiteSpace(SelectedOrder?.DeliveryId)
            ? null
            : (order.Deliveries ?? []).FirstOrDefault(x => string.Equals(x.Id, SelectedOrder.DeliveryId, StringComparison.OrdinalIgnoreCase));
        var tourKey = (selectedDelivery?.AssignedTourId ?? order.AssignedTourId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(tourKey))
        {
            StatusText = "Auftrag ist keiner gespeicherten Tour zugeordnet.";
            return;
        }

        var tours = (await _tourRepository.LoadAsync()).ToList();
        var tour = tours.FirstOrDefault(x => string.Equals(x.Id.ToString(CultureInfo.InvariantCulture), tourKey, StringComparison.OrdinalIgnoreCase));
        if (tour is not null)
        {
            tour.Stops = (tour.Stops ?? [])
                .Where(x => !string.Equals(x.Auftragsnummer, selectedOrderId, StringComparison.OrdinalIgnoreCase) ||
                            (!string.IsNullOrWhiteSpace(selectedDelivery?.Id) && !string.Equals(x.DeliveryId, selectedDelivery.Id, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            for (var i = 0; i < tour.Stops.Count; i++)
            {
                tour.Stops[i].Order = i + 1;
            }

        }

        if (selectedDelivery is not null)
        {
            selectedDelivery.AssignedTourId = null;
            if (selectedDelivery.Status == OrderDeliveryStatus.Planned)
            {
                selectedDelivery.Status = OrderDeliveryStatus.ReadyForPlanning;
            }
        }
        else
        {
            order.AssignedTourId = string.Empty;
        }
        order.AvisoStatus = NormalizeAvisoStatus(string.Empty);
        await SaveToursAndOrdersAsync(tours, _allOrders);
        if (tour is not null)
        {
            _dataSyncService.PublishTours(_instanceId, tour.Id.ToString(CultureInfo.InvariantCulture), tour.Id.ToString(CultureInfo.InvariantCulture));
        }
        PublishOrderChange(selectedOrderId, selectedOrderId);

        var currentTourId = ResolveCurrentTourId();
        await RefreshAfterLocalMutationAsync(currentTourId, selectedOrderId);
        if (tour is not null && currentTourId == tour.Id)
        {
            await FocusTourAsync(tour.Id);
        }

        SelectedOrder = MapOrders.FirstOrDefault(x => string.Equals(x.OrderId, selectedOrderId, StringComparison.OrdinalIgnoreCase));
        if (_selectedBatchOrderIds.Remove(selectedOrderId))
        {
            NotifyBatchOrderSelectionChanged();
        }
        StatusText = $"Auftrag {selectedOrderId} wurde aus der Tour entfernt.";
    }

    private async Task RemoveSelectedOrdersFromTourAsync()
    {
        var selectedOrderIds = _selectedBatchOrderIds
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (selectedOrderIds.Count == 0)
        {
            return;
        }

        var removedFromDraftRoute = 0;
        foreach (var orderId in selectedOrderIds)
        {
            var draftStop = RouteStops.FirstOrDefault(x =>
                !IsCompanyStop(x) &&
                string.Equals(x.OrderId, orderId, StringComparison.OrdinalIgnoreCase));
            if (draftStop is null)
            {
                continue;
            }

            RouteStops.Remove(draftStop);
            removedFromDraftRoute++;
        }

        if (removedFromDraftRoute > 0)
        {
            RebuildPositions(calculateRouteImmediately: true);
            MarkRouteChanged();
        }

        var assignedOrders = _allOrders
            .Where(x => selectedOrderIds.Contains(x.Id, StringComparer.OrdinalIgnoreCase))
            .Where(x => !string.IsNullOrWhiteSpace((x.AssignedTourId ?? string.Empty).Trim()))
            .ToList();

        var touchedTourIds = new HashSet<int>();
        if (assignedOrders.Count > 0)
        {
            var tours = (await _tourRepository.LoadAsync()).ToList();
            var originalTours = CloneItems(tours);
            var originalOrders = CloneItems(_allOrders);
            var selectedOrderIdSet = new HashSet<string>(selectedOrderIds, StringComparer.OrdinalIgnoreCase);
            var toursChanged = false;
            foreach (var tour in tours)
            {
                var stops = tour.Stops ?? [];
                var filteredStops = stops
                    .Where(x => !selectedOrderIdSet.Contains((x.Auftragsnummer ?? string.Empty).Trim()))
                    .ToList();
                if (filteredStops.Count == stops.Count)
                {
                    continue;
                }

                for (var i = 0; i < filteredStops.Count; i++)
                {
                    filteredStops[i].Order = i + 1;
                }

                tour.Stops = filteredStops;
                toursChanged = true;
                touchedTourIds.Add(tour.Id);
            }

            foreach (var order in assignedOrders)
            {
                order.AssignedTourId = string.Empty;
                order.AvisoStatus = NormalizeAvisoStatus(string.Empty);
            }

            await SaveChangedToursAndOrdersAsync(originalTours, tours, originalOrders, _allOrders);
            if (toursChanged)
            {
                foreach (var touchedTourId in touchedTourIds)
                {
                    var tourKey = touchedTourId.ToString(CultureInfo.InvariantCulture);
                    _dataSyncService.PublishTours(_instanceId, tourKey, tourKey);
                }
            }
            PublishOrderChange(null, null);
        }

        if (removedFromDraftRoute > 0 || assignedOrders.Count > 0)
        {
            var currentTourId = ResolveCurrentTourId();
            await RefreshAfterLocalMutationAsync(currentTourId);
            if (currentTourId > 0 && touchedTourIds.Contains(currentTourId))
            {
                await FocusTourAsync(currentTourId);
            }
        }
        else
        {
            RebuildOrderGrid();
        }

        if (_selectedBatchOrderIds.RemoveWhere(x => selectedOrderIds.Contains(x, StringComparer.OrdinalIgnoreCase)) > 0)
        {
            NotifyBatchOrderSelectionChanged();
        }

        StatusText = $"Batch-Aktion abgeschlossen: {removedFromDraftRoute} aus aktueller Route entfernt, {assignedOrders.Count} aus gespeicherten Touren entfernt.";
    }

    private void RemoveDraftRouteStop(string orderId, string? deliveryId = null)
    {
        var draftStop = RouteStops.FirstOrDefault(x =>
            !IsCompanyStop(x) &&
            string.Equals(x.OrderId, orderId, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(deliveryId) || string.Equals(x.DeliveryId, deliveryId, StringComparison.OrdinalIgnoreCase)));
        if (draftStop is not null)
        {
            RouteStops.Remove(draftStop);
        }
    }

    private void MoveSelectedStopUp()
    {
        MoveSelectedStop(-1);
    }

    private void MoveSelectedStopDown()
    {
        MoveSelectedStop(1);
    }

    private void MoveSelectedStop(int delta)
    {
        if (SelectedRouteStop is null)
        {
            return;
        }

        var moved = _mapRouteService.MoveStop(ToMapRouteStops(), SelectedRouteStop.OrderId, delta);
        ApplyRouteStops(moved, SelectedRouteStop.OrderId, calculateRouteImmediately: true);
    }

    private bool CanMoveSelectedStop(int delta)
    {
        if (!CanModifyCurrentRoute())
        {
            return false;
        }

        if (SelectedRouteStop is null)
        {
            return false;
        }

        if (IsCompanyStop(SelectedRouteStop))
        {
            return false;
        }

        var index = RouteStops.IndexOf(SelectedRouteStop);
        var newIndex = index + delta;
        if (index < 0 || newIndex < 0 || newIndex >= RouteStops.Count)
        {
            return false;
        }

        return !IsCompanyStop(RouteStops[newIndex]);
    }

    private async Task OptimizeRouteAsync()
    {
        var movableStops = RouteStops.Where(x => !IsCompanyStop(x)).ToList();
        if (movableStops.Count < 3)
        {
            return;
        }

        var start = RouteStops.FirstOrDefault(x => IsCompanyStop(x) && string.Equals(x.OrderId, CompanyStartStopId, StringComparison.OrdinalIgnoreCase));
        var end = RouteStops.FirstOrDefault(x => IsCompanyStop(x) && string.Equals(x.OrderId, CompanyEndStopId, StringComparison.OrdinalIgnoreCase));
        if (start is null || end is null)
        {
            return;
        }

        var optimizationStopwatch = Stopwatch.StartNew();
        var optimized = await OptimizeMovableStopsByTravelTimeAsync(start, movableStops, end);
        optimizationStopwatch.Stop();

        RouteStops.ReplaceAll([start, .. optimized, end]);

        RebuildPositions(calculateRouteImmediately: true);
        MarkRouteChanged();
        var optimizationMs = (int)Math.Round(optimizationStopwatch.Elapsed.TotalMilliseconds);
        StatusText = $"Route optimiert (minimale Fahrzeit, Optimierung: {optimizationMs} ms).";
        Debug.WriteLine($"Route optimization: total={optimizationMs}ms, movableStops={movableStops.Count}");
    }

    private async Task SaveRouteAsTourAsync()
    {
        await SaveRouteAsTourAsync(
            routeName: RouteName,
            routeDate: RouteDate,
            startTime: RouteStartTime,
            vehicleId: null,
            trailerId: null,
            secondaryVehicleId: null,
            secondaryTrailerId: null,
            employeeIds: [],
            additionalMaterials: []);
    }

    private async Task SaveCurrentTourAsync()
    {
        if (!CanSaveCurrentTour())
        {
            return;
        }

        if (_activeTourId <= 0 && _selectedTourOverviewId > 0 && !RouteStops.Any(x => !IsCompanyStop(x)))
        {
            await SaveSelectedTourOverviewStartTimeAsync(_selectedTourOverviewId);
            return;
        }

        var selectedTourId = ResolveCurrentTourId();
        if (selectedTourId > 0)
        {
            var tour = _savedTours.FirstOrDefault(x => x.Id == selectedTourId);
            if (tour is null)
            {
                await LoadSavedToursAsync(selectedTourId);
                tour = _savedTours.FirstOrDefault(x => x.Id == selectedTourId);
            }

            if (tour is null)
            {
                Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                    "Die ausgewählte Tour wurde nicht gefunden. Bitte als neue Tour speichern.",
                    "Tour speichern",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
                await OpenCreateTourDialogAsync();
                return;
            }

            await UpdateExistingTourAsync(
                selectedTourId,
                RouteName,
                RouteDate,
                RouteStartTime,
                tour.VehicleId,
                tour.TrailerId,
                tour.SecondaryVehicleId,
                tour.SecondaryTrailerId,
                tour.EmployeeIds ?? [],
                tour.AdditionalMaterials ?? []);
            return;
        }

        await OpenCreateTourDialogAsync();
    }

    private async Task OpenCreateTourDialogAsync()
    {
        var hasRouteStops = RouteStops.Any(IsOrderStop);
        var (employees, vehicles, trailers) = await LoadTourDialogOptionsAsync(RouteDate, $"{RouteStartHour}:{RouteStartMinute}");

        RouteName = TourNameFormatter.NormalizeNewTourName(RouteName, RouteDate);

        var dialog = new CreateTourDialogWindow(
            RouteDate,
            RouteName,
            RouteStartHour,
            RouteStartMinute,
            vehicles,
            trailers,
            employees,
            GetSingleEmployeeWarningDeliveryTypesForRouteStops(RouteStops.Where(x => !IsCompanyStop(x)).Select(x => x.OrderId)),
            additionalMaterialGroups: _additionalMaterialGroups,
            selectedAdditionalMaterials: _currentAdditionalMaterials,
            hasFixedDeliveryOrder: HasFixedDeliveryOrder(RouteStops.Where(IsOrderStop).Select(stop => stop.OrderId)))
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };

        if (dialog.ShowDialog() != true || dialog.Result is null)
        {
            return;
        }

        if (!hasRouteStops)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Bitte zuerst mindestens einen Auftrag oder manuellen Stopp zur Route hinzufügen.",
                "Neue Tour",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        var result = dialog.Result;
        await SaveRouteAsTourAsync(
            result.RouteName,
            result.RouteDate,
            result.StartTime,
            result.VehicleId,
            result.TrailerId,
            result.SecondaryVehicleId,
            result.SecondaryTrailerId,
            result.EmployeeIds,
            result.AdditionalMaterials,
            result.EmployeeRecommendationConfirmed,
            tourDetails: result);
    }

    internal Func<Func<CreateTourDialogWindow>, CreateTourDialogResult?> ShowTourDetailsDialog { get; set; } = createDialog =>
    {
        var dialog = createDialog();
        return dialog.ShowDialog() == true ? dialog.Result : null;
    };

    private Task OpenEditSelectedTourDialogAsync() => OpenEditTourDetailsAsync(ResolveTourIdForDetailsEditing());

    internal async Task<bool> PrepareTourDetailsEditingAsync(int tourId)
    {
        if (tourId <= 0) return false;
        if (LoadedTourId != tourId)
        {
            // Loading uses the existing discard confirmation when another route is dirty.
            await FocusTourAsync(tourId, reconcileTours: false);
            if (LoadedTourId != tourId) return false;
        }
        var tour = _savedTours.FirstOrDefault(x => x.Id == tourId);
        if (tour is null) return false;
        if (!IsEditingTour(tourId) && !await EnsureLoadedTourEditingAsync(tour)) return false;
        return IsEditingTour(tourId);
    }

    private async Task OpenEditTourDetailsAsync(int selectedTourId)
    {
        if (selectedTourId <= 0)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Bitte zuerst eine gespeicherte Tour auswählen oder auf der Karte laden.",
                "Tour bearbeiten",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        var tour = _savedTours.FirstOrDefault(x => x.Id == selectedTourId);
        if (tour is null)
        {
            await LoadSavedToursAsync(selectedTourId);
            tour = _savedTours.FirstOrDefault(x => x.Id == selectedTourId);
        }

        if (tour is null)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Die ausgewählte Tour wurde nicht gefunden.",
                "Tour bearbeiten",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        var editingWasActive = IsEditingTour(selectedTourId);
        var dialogConfirmed = false;
        CollaborationResourceLease? detailsLease = null;
        try
        {
            if (!await PrepareTourDetailsEditingAsync(selectedTourId)) return;
            detailsLease = _loadedTourLease;
            tour = _savedTours.FirstOrDefault(x => x.Id == selectedTourId) ?? tour;
            var (editHour, editMinute) = ParseStartTimePartsOrDefault(tour.StartTime);
            var (employees, vehicles, trailers) = await LoadTourDialogOptionsAsync(tour.Date, tour.StartTime);

            if (!IsEditingTour(selectedTourId) || !ReferenceEquals(_loadedTourLease, detailsLease)) return;
            var result = ShowTourDetailsDialog(() => new CreateTourDialogWindow(
                routeDate: string.IsNullOrWhiteSpace(tour.Date) ? RouteDate : tour.Date.Trim(),
                routeName: string.IsNullOrWhiteSpace(tour.Name) ? $"Tour {tour.Id}" : tour.Name.Trim(),
                routeStartHour: editHour,
                routeStartMinute: editMinute,
                vehicleOptions: vehicles,
                trailerOptions: trailers,
                employeeOptions: employees,
                singleEmployeeWarningDeliveryTypes: GetSingleEmployeeWarningDeliveryTypesForRouteStops(
                    RouteStops.Any(x => !IsCompanyStop(x))
                        ? RouteStops.Where(x => !IsCompanyStop(x)).Select(x => x.OrderId)
                        : ExtractNonCompanyTourOrderIds(tour)),
                selectedVehicleId: tour.VehicleId,
                selectedTrailerId: tour.TrailerId,
                selectedSecondaryVehicleId: tour.SecondaryVehicleId,
                selectedSecondaryTrailerId: tour.SecondaryTrailerId,
                selectedEmployeeIds: tour.EmployeeIds,
                additionalMaterialGroups: _additionalMaterialGroups,
                selectedAdditionalMaterials: tour.AdditionalMaterials,
                editTourId: tour.Id,
                existingTour: tour,
                hasFixedDeliveryOrder: HasFixedDeliveryOrder(RouteStops.Any(IsOrderStop)
                    ? RouteStops.Where(IsOrderStop).Select(stop => stop.OrderId)
                    : ExtractNonCompanyTourOrderIds(tour)))
            {
                Owner = System.Windows.Application.Current?.MainWindow
            });

            if (result is null || !IsEditingTour(selectedTourId) || !ReferenceEquals(_loadedTourLease, detailsLease))
            {
                return;
            }

            dialogConfirmed = true;
            await UpdateExistingTourAsync(
                selectedTourId,
                result.RouteName,
                result.RouteDate,
                result.StartTime,
                result.VehicleId,
                result.TrailerId,
                result.SecondaryVehicleId,
                result.SecondaryTrailerId,
                result.EmployeeIds,
                result.AdditionalMaterials,
                result.EmployeeRecommendationConfirmed,
                tourDetails: result);
        }
        finally
        {
            if (!editingWasActive && detailsLease is not null && ReferenceEquals(_loadedTourLease, detailsLease) &&
                (!dialogConfirmed || _activeTourId != selectedTourId))
            {
                ReleaseLoadedTourLeases();
                await RefreshDeferredRemoteChangesAsync();
            }
        }
    }

    private async Task StartSelectedTourEditingAsync()
    {
        var selectedTourId = LoadedTourId;
        if (selectedTourId <= 0)
        {
            return;
        }

        var tour = _savedTours.FirstOrDefault(x => x.Id == selectedTourId);
        if (tour is null)
        {
            await LoadSavedToursAsync(selectedTourId);
            tour = _savedTours.FirstOrDefault(x => x.Id == selectedTourId);
        }

        if (tour is null || !await EnsureLoadedTourEditingAsync(tour))
        {
            return;
        }

        ToastNotificationService.ShowInfo("Bearbeitungsmodus für Tourstopps aktiviert.");
    }

    private async Task<(List<TourEmployeeOption> Employees, List<TourLookupOption> Vehicles, List<TourLookupOption> Trailers)> LoadTourDialogOptionsAsync(string? routeDate, string? routeTime)
    {
        var employeeTask = _employeeRepository.LoadAsync();
        var vehicleTask = _vehicleRepository.LoadAsync();
        await Task.WhenAll(employeeTask, vehicleTask);

        var employees = (await employeeTask)
            .Where(x => x.Active && !x.IsDeleted)
            .OrderByDescending(x => x.IsFavorite)
            .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(x => new TourEmployeeOption(x.Id, x.DisplayName, x.IsFavorite, x.UnavailabilityPeriods))
            .ToList();
        _employeeLabelsById.Clear();
        foreach (var employee in await employeeTask)
        {
            if (!string.IsNullOrWhiteSpace(employee.Id))
            {
                _employeeLabelsById[employee.Id] = employee.DisplayName;
            }
        }

        var vehicleData = await vehicleTask;
        var vehicles = vehicleData.Vehicles
            .Where(x => x.Active && !x.IsDeleted)
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new TourLookupOption(x.Id, $"{x.Name} [{x.LicensePlate}]", x.UnavailabilityPeriods))
            .ToList();
        var trailers = vehicleData.Trailers
            .Where(x => x.Active && !x.IsDeleted)
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new TourLookupOption(x.Id, $"{x.Name} [{x.LicensePlate}]", x.UnavailabilityPeriods))
            .ToList();

        return (employees, vehicles, trailers);
    }

    private (string Hour, string Minute) ParseStartTimePartsOrDefault(string? startTime)
    {
        var value = (startTime ?? string.Empty).Trim();
        if (TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return (parsed.Hour.ToString("00", CultureInfo.InvariantCulture), parsed.Minute.ToString("00", CultureInfo.InvariantCulture));
        }

        return (_defaultRouteStartHour, _defaultRouteStartMinute);
    }

    private async Task SaveRouteAsTourAsync(
        string routeName,
        string routeDate,
        string startTime,
        string? vehicleId,
        string? trailerId,
        string? secondaryVehicleId,
        string? secondaryTrailerId,
        IReadOnlyList<string> employeeIds,
        IReadOnlyList<TourAdditionalMaterial> additionalMaterials,
        bool employeeRecommendationConfirmed = false,
        CreateTourDialogResult? tourDetails = null)
    {
        var wasCommitted = false;
        try
        {
            if (!RouteStops.Any(IsOrderStop))
            {
                return;
            }

            if (!await EnsureLoadedTourOrderLeasesAsync(RouteStops.Where(IsOrderStop).Select(x => x.OrderId)))
            {
                return;
            }

            var availabilityError = await BuildAvailabilityErrorAsync(routeDate, startTime, vehicleId, trailerId, secondaryVehicleId, secondaryTrailerId, employeeIds, tourDetails?.AdditionalVehicles);
            if (!string.IsNullOrWhiteSpace(availabilityError))
            {
                Tourenplaner.CSharp.App.Services.AppMessageBox.Show(availabilityError, "Ausfall prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!employeeRecommendationConfirmed && !ConfirmSingleEmployeeDeliveryWarning(
                    employeeIds,
                    RouteStops.Where(IsOrderStop).Select(stop => stop.OrderId)))
            {
                return;
            }

            if (!ConfirmCapacityWarning(vehicleId, trailerId, secondaryVehicleId, secondaryTrailerId, additionalMaterials, tourDetails?.AdditionalVehicles))
            {
                return;
            }

            var tours = (await _tourRepository.LoadAsync()).ToList();
            var originalTours = CloneItems(tours);
            var originalOrders = CloneItems(_allOrders);
            var nextId = _mapRouteService.DetermineNextTourId(tours);
            if (!EnsureCurrentRouteTimingReady()) return;
            var tour = _mapRouteService.BuildTour(
                ToMapRouteStops(),
                nextId,
                routeName,
                routeDate,
                startTime,
                _companyName,
                _companyAddress,
                _companyLocation,
                defaultServiceMinutes: _stayMinutesFreiBordsteinkante);
            ApplyCurrentRouteTravelTimeCaches(tour);
            ApplyCurrentAvisoArrivalWindowFixations(tour);
            _scheduleService.ApplySchedule(tour);
            tour.VehicleId = string.IsNullOrWhiteSpace(vehicleId) ? null : vehicleId.Trim();
            tour.TrailerId = string.IsNullOrWhiteSpace(trailerId) ? null : trailerId.Trim();
            tour.SecondaryVehicleId = string.IsNullOrWhiteSpace(secondaryVehicleId) ? null : secondaryVehicleId.Trim();
            tour.SecondaryTrailerId = string.IsNullOrWhiteSpace(secondaryTrailerId) ? null : secondaryTrailerId.Trim();
            tour.AdditionalVehicles = tourDetails?.AdditionalVehicles.ToList() ?? tour.AdditionalVehicles;
            tour.EmployeeIds = (employeeIds ?? [])
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            tour.AdditionalMaterials = CloneAdditionalMaterials(additionalMaterials);
            tourDetails?.ApplyFullStatusTo(tour);

            if (!TourMissingWeightWarning.Confirm(tour, await _orderRepository.GetAllAsync())) return;
            if (!ConfirmMissingPauseWarning(tour)) return;

            var previewTours = tours.ToList();
            previewTours.Add(tour);
            if (!ConfirmAssignmentConflictWarning(previewTours, tour.Id))
            {
                return;
            }

            var routeOrderIds = _mapRouteService.ExtractRouteOrderIds(ToMapRouteStops());
            tours.Add(tour);
            RemoveRouteOrderStopsFromOtherTours(tours, tour.Stops, nextId);

            foreach (var order in _allOrders.Where(o => routeOrderIds.Contains(o.Id)))
            {
                AssignDeliveriesFromTour(order, tour, nextId.ToString(CultureInfo.InvariantCulture));
            }

            await SaveChangedToursAndOrdersAsync(originalTours, tours, originalOrders, _allOrders);
            wasCommitted = true;
            SetRouteChanged(false);
            var successMessage = TourNotificationMessageFormatter.FormatTourCreatedMessage(tour);
            StatusText = successMessage;
            ToastNotificationService.ShowInfo(successMessage);
            _dataSyncService.PublishTours(_instanceId, nextId.ToString(CultureInfo.InvariantCulture), nextId.ToString(CultureInfo.InvariantCulture));
            PublishOrderChange(null, null);
            await RefreshAfterLocalMutationAsync(nextId);
            await FocusTourAsync(nextId);
            SetRouteChanged(false);
            ClearDraftRouteStopRemovalUndoHistory();
        }
        catch (ConcurrencyConflictException conflict)
        {
            StatusText = wasCommitted
                ? "Tour wurde gespeichert; die anschliessende Aktualisierung ist fehlgeschlagen."
                : "Tour wurde wegen eines Mehrbenutzer-Konflikts nicht gespeichert.";
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                wasCommitted
                    ? $"Die Tour wurde erfolgreich gespeichert. Beim anschliessenden Aktualisieren trat ein Konflikt auf. Die Daten werden neu geladen.\n\n{conflict.Message}"
                    : $"Die Tour wurde nicht gespeichert. Die Daten werden neu geladen.\n\n{conflict.Message}",
                "Mehrbenutzer-Konflikt",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            await RefreshAsync();
        }
        catch (Exception ex) when (PostgreSqlCapacityError.IsCapacityError(ex))
        {
            StatusText = PostgreSqlCapacityError.SaveMessage(wasCommitted);
            AppMessageBox.Show(StatusText, wasCommitted ? "Tour gespeichert – Aktualisierung offen" : "Datenbank ausgelastet",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (IOException ioEx)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Die Tour konnte nicht gespeichert werden, weil eine Datendatei gerade gesperrt ist.\n\nDetails: {ioEx.Message}",
                "Speichern fehlgeschlagen",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            StatusText = "Speichern fehlgeschlagen: Datendatei gesperrt.";
        }
    }

    private async Task UpdateExistingTourAsync(
        int tourId,
        string routeName,
        string routeDate,
        string startTime,
        string? vehicleId,
        string? trailerId,
        string? secondaryVehicleId,
        string? secondaryTrailerId,
        IReadOnlyList<string> employeeIds,
        IReadOnlyList<TourAdditionalMaterial> additionalMaterials,
        bool employeeRecommendationConfirmed = false,
        CreateTourDialogResult? tourDetails = null)
    {
        var wasCommitted = false;
        var expectedDetailsLease = tourDetails is not null ? _loadedTourLease : null;
        bool DetailsSessionIsCurrent() => tourDetails is null ||
            (expectedDetailsLease is not null && ReferenceEquals(_loadedTourLease, expectedDetailsLease) && IsEditingTour(tourId));
        try
        {
            if (!DetailsSessionIsCurrent()) return;
            // Details of an unchanged saved tour use its persisted stops and routing data.
            // Only a modified route needs rebuilding and newly calculated travel times.
            var hasDraftRouteStops = RouteStops.Any(x => !IsCompanyStop(x)) &&
                (tourDetails is null || _hasUnsavedRouteChanges);
            var isOverviewEdit = !hasDraftRouteStops && _activeTourId <= 0 && _selectedTourOverviewId == tourId;
            var isSavedDetailsEdit = tourDetails is not null && IsEditingTour(tourId);

            if (hasDraftRouteStops && !await EnsureLoadedTourOrderLeasesAsync(RouteStops.Where(IsOrderStop).Select(x => x.OrderId), expectedDetailsLease))
            {
                return;
            }

            var tours = (await _tourRepository.LoadAsync()).ToList();
            if (!DetailsSessionIsCurrent()) return;
            var originalTours = CloneItems(tours);
            var originalOrders = CloneItems(_allOrders);
            var index = tours.FindIndex(x => x.Id == tourId);
            if (index < 0)
            {
                Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                    "Die Tour konnte nicht mehr gefunden werden.",
                    "Tour bearbeiten",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
                await RefreshAsync();
                return;
            }

            var existingTour = tours[index];
            EnsureTourEditVersionIsCurrent(existingTour);
            var additionalVehicles = tourDetails?.AdditionalVehicles ?? existingTour.AdditionalVehicles;
            if (!hasDraftRouteStops && !isOverviewEdit && !isSavedDetailsEdit)
            {
                Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                    "Bitte zuerst mindestens einen Auftrag zur Route hinzufügen.",
                    "Tour bearbeiten",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information);
                return;
            }

            var availabilityError = await BuildAvailabilityErrorAsync(routeDate, startTime, vehicleId, trailerId, secondaryVehicleId, secondaryTrailerId, employeeIds, additionalVehicles);
            if (!DetailsSessionIsCurrent()) return;
            if (!string.IsNullOrWhiteSpace(availabilityError))
            {
                Tourenplaner.CSharp.App.Services.AppMessageBox.Show(availabilityError, "Ausfall prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var warningOrderIds = hasDraftRouteStops
                ? RouteStops.Where(IsOrderStop).Select(stop => stop.OrderId)
                : ExtractNonCompanyTourOrderIds(existingTour);
            if (!employeeRecommendationConfirmed && !ConfirmSingleEmployeeDeliveryWarning(employeeIds, warningOrderIds))
            {
                return;
            }

            if (!ConfirmCapacityWarning(vehicleId, trailerId, secondaryVehicleId, secondaryTrailerId, additionalMaterials, additionalVehicles))
            {
                return;
            }

            TourRecord updated;
            if (hasDraftRouteStops)
            {
                if (!EnsureCurrentRouteTimingReady()) return;
                updated = _mapRouteService.BuildTour(
                    ToMapRouteStops(),
                    tourId,
                    routeName,
                    routeDate,
                    startTime,
                    _companyName,
                    _companyAddress,
                    _companyLocation,
                    defaultServiceMinutes: _stayMinutesFreiBordsteinkante);
                ApplyCurrentRouteTravelTimeCaches(updated);
                PreserveFixedArrivalWindows(updated, existingTour);
                ApplyCurrentAvisoArrivalWindowFixations(updated);
                _scheduleService.ApplySchedule(updated);
            }
            else
            {
                updated = CloneTourRecord(existingTour);
                updated.Name = string.IsNullOrWhiteSpace(routeName) ? $"Tour {tourId}" : routeName.Trim();
                updated.Date = (routeDate ?? string.Empty).Trim();
                updated.StartTime = string.IsNullOrWhiteSpace(startTime) ? "08:00" : startTime.Trim();
                if (updated.Date != existingTour.Date || updated.StartTime != existingTour.StartTime)
                    _scheduleService.ApplySchedule(updated);
            }

            // BuildTour creates a new TourRecord and therefore has no database version.
            // Keep the token of the freshly loaded record so PostgreSQL performs an
            // optimistic-concurrency update instead of treating the tour as a new row.
            updated.ConcurrencyToken = existingTour.ConcurrencyToken;
            updated.IsFull = existingTour.IsFull;
            updated.IsManuallyFixed = existingTour.IsManuallyFixed;
            updated.FullReason = existingTour.FullReason;
            updated.FullNote = existingTour.FullNote;
            updated.LoadPlanPlacements = (existingTour.LoadPlanPlacements ?? []).Select(item => new TourLoadPlanPlacement
            {
                ProductId = item.ProductId,
                LoadingAreaId = item.LoadingAreaId,
                Xcm = item.Xcm,
                Ycm = item.Ycm,
                IsRotated = item.IsRotated
            }).ToList();
            updated.LoadPlanPackages = CloneLoadPlanPackages(existingTour.LoadPlanPackages);
            updated.LoadPlanSourceSignature = existingTour.LoadPlanSourceSignature;
            updated.LoadPlanSavedAtUtc = existingTour.LoadPlanSavedAtUtc;
            tourDetails?.ApplyFullStatusTo(updated);
            // Recheck against the freshly loaded record if the full marker changed remotely.
            if (updated.Stops.Any(stop => !TourStopIdentity.IsCompanyStop(stop) && !TourStopIdentity.IsPauseStop(stop) &&
                    !string.Equals(stop.StopKind, "manual", StringComparison.OrdinalIgnoreCase) &&
                    !stop.Id.StartsWith("manual:", StringComparison.OrdinalIgnoreCase) && !existingTour.Stops.Any(previous =>
                        string.Equals(previous.Auftragsnummer, stop.Auftragsnummer, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(previous.DeliveryId, stop.DeliveryId, StringComparison.OrdinalIgnoreCase))) &&
                !ConfirmFullTourAddition(updated, onlyIfChanged: true)) return;
            // Keep all previously sent stops, including removed ones, until WEBFLEET
            // synchronization has deleted their remote orders.
            updated.WebfleetDispatch = CloneTourRecord(existingTour).WebfleetDispatch;
            updated.AddressReviewOrderIds = existingTour.AddressReviewOrderIds.ToList();
            updated.AddressReviewRoutingError = existingTour.AddressReviewRoutingError;

            updated.VehicleId = string.IsNullOrWhiteSpace(vehicleId) ? null : vehicleId.Trim();
            updated.TrailerId = string.IsNullOrWhiteSpace(trailerId) ? null : trailerId.Trim();
            updated.SecondaryVehicleId = string.IsNullOrWhiteSpace(secondaryVehicleId) ? null : secondaryVehicleId.Trim();
            updated.SecondaryTrailerId = string.IsNullOrWhiteSpace(secondaryTrailerId) ? null : secondaryTrailerId.Trim();
            updated.AdditionalVehicles = additionalVehicles.ToList();
            updated.EmployeeIds = (employeeIds ?? [])
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            updated.AdditionalMaterials = CloneAdditionalMaterials(additionalMaterials);

            var previewTours = tours.ToList();
            previewTours[index] = updated;
            var warningOrders = await _orderRepository.GetAllAsync();
            if (!DetailsSessionIsCurrent()) return;
            if (!TourMissingWeightWarning.Confirm(updated, warningOrders)) return;
            if (!ConfirmMissingPauseWarning(updated)) return;
            if (!ConfirmAssignmentConflictWarning(previewTours, updated.Id))
            {
                return;
            }
            if (!DetailsSessionIsCurrent()) return;

            var keepSavedAssignments = isSavedDetailsEdit && !hasDraftRouteStops;
            if (keepSavedAssignments)
            {
                // A capacity/name/resource change does not reassign deliveries or reset their status.
                await SaveTourRecordAsync(updated, previewTours);
            }
            else
            {
                var routeOrderIds = hasDraftRouteStops
                    ? _mapRouteService.ExtractRouteOrderIds(ToMapRouteStops())
                    : ExtractNonCompanyTourOrderIds(existingTour);
                tours[index] = updated;
                RemoveRouteOrderStopsFromOtherTours(tours, updated.Stops, tourId);

                var tourKey = tourId.ToString(CultureInfo.InvariantCulture);
                var retainedDeliveryIds = (updated.Stops ?? []).Select(x => x.DeliveryId)
                    .Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var delivery in _allOrders.SelectMany(x => x.Deliveries ?? [])
                             .Where(x => string.Equals(x.AssignedTourId, tourKey, StringComparison.OrdinalIgnoreCase) && !retainedDeliveryIds.Contains(x.Id)))
                {
                    delivery.AssignedTourId = null;
                    if (delivery.Status == OrderDeliveryStatus.Planned)
                    {
                        delivery.Status = OrderDeliveryStatus.ReadyForPlanning;
                    }
                }
                foreach (var order in _allOrders.Where(o => string.Equals(o.AssignedTourId, tourKey, StringComparison.OrdinalIgnoreCase)))
                {
                    if (routeOrderIds.Contains(order.Id))
                    {
                        continue;
                    }

                    order.AssignedTourId = string.Empty;
                    order.AvisoStatus = NormalizeAvisoStatus(string.Empty);
                }

                foreach (var order in _allOrders.Where(o => routeOrderIds.Contains(o.Id)))
                {
                    AssignDeliveriesFromTour(order, updated, tourKey);
                }

                await SaveChangedToursAndOrdersAsync(originalTours, tours, originalOrders, _allOrders);
            }
            wasCommitted = true;
            if (!DetailsSessionIsCurrent())
            {
                _dataSyncService.PublishTours(_instanceId, tourId.ToString(CultureInfo.InvariantCulture), tourId.ToString(CultureInfo.InvariantCulture));
                if (!keepSavedAssignments) PublishOrderChange(null, null);
                return;
            }
            SetRouteChanged(false);
            if (_loadedTourLeaseId == tourId) _loadedTourEditConcurrencyToken = updated.ConcurrencyToken;
            var successMessage = TourNotificationMessageFormatter.FormatTourUpdatedMessage(updated);
            StatusText = successMessage;
            ToastNotificationService.ShowInfo(successMessage);
            _dataSyncService.PublishTours(_instanceId, tourId.ToString(CultureInfo.InvariantCulture), tourId.ToString(CultureInfo.InvariantCulture));
            if (!keepSavedAssignments) PublishOrderChange(null, null);
            await RefreshAfterLocalMutationAsync(tourId, reconcileTours: !keepSavedAssignments);
            if (!DetailsSessionIsCurrent()) return;
            SetRouteChanged(false);
            ClearDraftRouteStopRemovalUndoHistory();
            if (isOverviewEdit)
            {
                SelectTourOverviewById(tourId);
            }
            else
            {
                if (tourDetails is not null) await LoadTourIntoRouteAsync(tourId);
                else await FocusTourAsync(tourId);
            }
        }
        catch (ConcurrencyConflictException conflict)
        {
            StatusText = wasCommitted
                ? "Tour wurde gespeichert; die anschliessende Aktualisierung ist fehlgeschlagen."
                : "Tour wurde wegen eines Mehrbenutzer-Konflikts nicht gespeichert.";
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                wasCommitted
                    ? $"Die Tour wurde erfolgreich gespeichert. Beim anschliessenden Aktualisieren trat ein Konflikt auf. Die Daten werden neu geladen.\n\n{conflict.Message}"
                    : $"Die Tour wurde nicht gespeichert. Die Daten werden neu geladen.\n\n{conflict.Message}",
                "Mehrbenutzer-Konflikt",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            await RefreshAsync();
        }
        catch (Exception ex) when (PostgreSqlCapacityError.IsCapacityError(ex))
        {
            StatusText = PostgreSqlCapacityError.SaveMessage(wasCommitted);
            AppMessageBox.Show(StatusText, wasCommitted ? "Tour gespeichert – Aktualisierung offen" : "Datenbank ausgelastet",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (IOException ioEx)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Die Tour konnte nicht gespeichert werden, weil eine Datendatei gerade gesperrt ist.\n\nDetails: {ioEx.Message}",
                "Speichern fehlgeschlagen",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            StatusText = "Speichern fehlgeschlagen: Datendatei gesperrt.";
        }
    }

    private async Task LoadSavedToursAsync(int? preferredTourId = null, bool reconcile = true,
        IReadOnlyList<TourRecord>? loadedTours = null)
    {
        var allTours = (loadedTours ?? await _tourRepository.LoadAsync()).ToList();
        var originalTours = TourReconciliationPersistenceService.CreateSnapshot(allTours);
        var cleanup = reconcile
            ? TourOrderReferenceService.ReconcileActiveToursWithOrders(allTours, _allOrders)
            : new TourOrderReferenceReconciliationResult(0, [], [], []);
        if (cleanup.HasChanges)
        {
            foreach (var changedTourId in cleanup.RescheduledTourIds)
            {
                var changedTour = allTours.FirstOrDefault(x => x.Id == changedTourId);
                if (changedTour is not null)
                {
                    _scheduleService.ApplySchedule(changedTour);
                }
            }

        }

        if (cleanup.HasChanges)
        {
            try
            {
                await TourReconciliationPersistenceService.SaveAsync(_tourRepository, originalTours, allTours, cleanup);
                foreach (var committed in allTours)
                {
                    var original = originalTours.FirstOrDefault(x => x.Id == committed.Id);
                    if (original is not null) AcceptCommittedTourVersion(committed, original.ConcurrencyToken);
                }
                _dataSyncService.PublishTours(_instanceId);
            }
            catch (ConcurrencyConflictException conflict)
            {
                // Reconciliation during refresh is maintenance, not the user's save.
                // Another refresh may already have updated this tour in the same app.
                // Never retry stale cleanup or derive assignments from its discarded result.
                Debug.WriteLine($"Tour reconciliation deferred after conflict: {conflict.Message}");
                allTours = (await _tourRepository.LoadAsync()).ToList();
            }
        }
        var originalOrders = OrderMaintenancePersistenceService.CreateSnapshot(_allOrders);
        var assignmentsChanged = reconcile && new OrderDeliveryService().SynchronizeTourAssignments(_allOrders, allTours);
        if (assignmentsChanged)
        {
            await OrderMaintenancePersistenceService.SaveChangesAsync(_orderRepository, originalOrders, _allOrders);
            PublishOrderChange(null, null);
            RebuildOrderGrid(SelectedOrder?.OrderId);
        }

        _savedTours.Clear();
        _savedTours.AddRange(allTours
            .Where(t => !t.IsArchived)

            .OrderByDescending(t => ParseDateForSort(t.Date))
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase));

        SavedTours.Clear();
        SavedTours.Add(new SavedTourLookupItem
        {
            TourId = 0,
            Label = "Neue Tour"
        });

        foreach (var tour in _savedTours)
        {
            SavedTours.Add(new SavedTourLookupItem
            {
                TourId = tour.Id,
                Label = BuildTourLookupLabel(tour)
            });
        }
        RebuildTourOverviewItems();

        var keepId = preferredTourId ?? ResolveCurrentTourId();
        var selected = SavedTours.FirstOrDefault(x => x.TourId == keepId) ?? SavedTours.FirstOrDefault();
        _savedTourSelectionSync = true;
        try
        {
            SelectedSavedTour = selected;
        }
        finally
        {
            _savedTourSelectionSync = false;
        }

        var selectedOverview = TourOverviewItems.FirstOrDefault(x => x.TourId == keepId);
        SelectedTourOverviewItem = selectedOverview;

        RebuildPlannedTourRouteOverlays();
        RaiseCommandStates();
        NotifyRoutePanelVisibilityChanged();
    }

    private async Task ToggleAllPlannedToursAsync()
    {
        if (IsAllPlannedToursVisible)
        {
            IsAllPlannedToursVisible = false;
            RebuildPlannedTourRouteOverlays();
            StatusText = "Alle geplanten Tourlinien wurden ausgeblendet.";
            return;
        }

        if (_savedTours.Count == 0)
        {
            await LoadSavedToursAsync();
        }

        IsAllPlannedToursVisible = true;
        RebuildPlannedTourRouteOverlays();
        if (_plannedTourRouteOverlays.Count == 0)
        {
            StatusText = "Keine geplanten Touren mit gültigen Koordinaten gefunden.";
        }
        else
        {
            StatusText = $"{_plannedTourRouteOverlays.Count} geplante Tourlinie(n) auf der Karte angezeigt.";
        }
    }

    private static HashSet<string> ExtractNonCompanyTourOrderIds(TourRecord tour)
    {
        return (tour.Stops ?? [])
            .Where(IsCustomerTourStop)
            .Select(ExtractTourStopOrderId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static TourRecord CloneTourRecord(TourRecord source)
    {
        return new TourRecord
        {
            WebfleetDispatch = JsonSerializer.Deserialize<WebfleetDispatchRecord>(
                JsonSerializer.Serialize(source.WebfleetDispatch)) ?? new WebfleetDispatchRecord(),
            AddressReviewOrderIds = source.AddressReviewOrderIds.ToList(),
            AddressReviewRoutingError = source.AddressReviewRoutingError,
            ScheduleVersion = source.ScheduleVersion,
            ScheduleCalculatedAtUtc = source.ScheduleCalculatedAtUtc,
            ScheduleTrafficBufferPercentages = source.ScheduleTrafficBufferPercentages.ToList(),
            Id = source.Id,
            Date = (source.Date ?? string.Empty).Trim(),
            Name = (source.Name ?? string.Empty).Trim(),
            Stops = (source.Stops ?? [])
                .Select(stop => new TourStopRecord
                {
                    Id = (stop.Id ?? string.Empty).Trim(),
                    StopKind = (stop.StopKind ?? string.Empty).Trim(),
                    Name = (stop.Name ?? string.Empty).Trim(),
                    Address = (stop.Address ?? string.Empty).Trim(),
                    Auftragsnummer = (stop.Auftragsnummer ?? string.Empty).Trim(),
                    DeliveryId = (stop.DeliveryId ?? string.Empty).Trim(),
                    DeliverySequenceNumber = stop.DeliverySequenceNumber,
                    Lat = stop.Lat,
                    Lon = stop.Lon,
                    Lng = stop.Lng,
                    Order = stop.Order,
                    TimeWindowStart = (stop.TimeWindowStart ?? string.Empty).Trim(),
                    TimeWindowEnd = (stop.TimeWindowEnd ?? string.Empty).Trim(),
                    PlannedArrivalOptimistic = (stop.PlannedArrivalOptimistic ?? string.Empty).Trim(),
                    ServiceMinutes = stop.ServiceMinutes,
                    CalculatedArrivalOptimistic = stop.CalculatedArrivalOptimistic,
                    CalculatedArrival = stop.CalculatedArrival,
                    CalculatedArrivalPessimistic = stop.CalculatedArrivalPessimistic,
                    CalculatedDeparture = stop.CalculatedDeparture,
                    CalculatedTrafficBufferMinutes = stop.CalculatedTrafficBufferMinutes,
                    ArrivalWindowStart = stop.ArrivalWindowStart,
                    ArrivalWindowEnd = stop.ArrivalWindowEnd,
                    PlannedArrival = (stop.PlannedArrival ?? string.Empty).Trim(),
                    PlannedArrivalPessimistic = (stop.PlannedArrivalPessimistic ?? string.Empty).Trim(),
                    ManualAvisoStatus = stop.ManualAvisoStatus,
                    IsArrivalWindowFixed = stop.IsArrivalWindowFixed,
                    PlannedDeparture = (stop.PlannedDeparture ?? string.Empty).Trim(),
                    WaitMinutes = stop.WaitMinutes,
                    ScheduleConflict = stop.ScheduleConflict,
                    ScheduleConflictText = (stop.ScheduleConflictText ?? string.Empty).Trim(),
                    Gewicht = (stop.Gewicht ?? string.Empty).Trim(),
                    EmployeeInfoText = (stop.EmployeeInfoText ?? string.Empty).Trim()
                })
                .ToList(),
            EmployeeIds = (source.EmployeeIds ?? [])
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .ToList(),
            AdditionalMaterials = CloneAdditionalMaterials(source.AdditionalMaterials),
            StartTime = string.IsNullOrWhiteSpace(source.StartTime) ? "08:00" : source.StartTime.Trim(),
            RouteMode = string.IsNullOrWhiteSpace(source.RouteMode) ? "car" : source.RouteMode.Trim(),
            VehicleId = string.IsNullOrWhiteSpace(source.VehicleId) ? null : source.VehicleId.Trim(),
            TrailerId = string.IsNullOrWhiteSpace(source.TrailerId) ? null : source.TrailerId.Trim(),
            SecondaryVehicleId = string.IsNullOrWhiteSpace(source.SecondaryVehicleId) ? null : source.SecondaryVehicleId.Trim(),
            SecondaryTrailerId = string.IsNullOrWhiteSpace(source.SecondaryTrailerId) ? null : source.SecondaryTrailerId.Trim(),
            AdditionalVehicles = source.AdditionalVehicles.ToList(),
            IsArchived = source.IsArchived,
            IsFull = source.IsFull,
            IsManuallyFixed = source.IsManuallyFixed,
            FullReason = source.FullReason,
            FullNote = source.FullNote,
            LoadPlanPlacements = (source.LoadPlanPlacements ?? []).Select(item => new TourLoadPlanPlacement
            {
                ProductId = item.ProductId,
                LoadingAreaId = item.LoadingAreaId,
                Xcm = item.Xcm,
                Ycm = item.Ycm,
                IsRotated = item.IsRotated
            }).ToList(),
            LoadPlanPackages = CloneLoadPlanPackages(source.LoadPlanPackages),
            LoadPlanSourceSignature = source.LoadPlanSourceSignature,
            LoadPlanSavedAtUtc = source.LoadPlanSavedAtUtc,
            ConcurrencyToken = source.ConcurrencyToken,
            TravelTimeCache = (source.TravelTimeCache ?? new Dictionary<string, int>())
                .ToDictionary(x => (x.Key ?? string.Empty).Trim(), x => x.Value, StringComparer.OrdinalIgnoreCase),
            TravelTimeProfileCache = (source.TravelTimeProfileCache ?? new Dictionary<string, TourTravelTimeProfile>())
                .ToDictionary(
                    x => (x.Key ?? string.Empty).Trim(),
                    x => new TourTravelTimeProfile
                    {
                        OptimisticMinutes = Math.Max(0, x.Value?.OptimisticMinutes ?? 0),
                        RealisticMinutes = Math.Max(0, x.Value?.RealisticMinutes ?? 0),
                        PessimisticMinutes = Math.Max(0, x.Value?.PessimisticMinutes ?? 0),
                        DistanceKm = x.Value?.DistanceKm
                    },
                    StringComparer.OrdinalIgnoreCase),
            RouteGeometrySignature = source.RouteGeometrySignature,
            RouteGeometryPoints = (source.RouteGeometryPoints ?? [])
                .Where(point => point.Latitude is >= -90 and <= 90 && point.Longitude is >= -180 and <= 180)
                .Select(point => new GeoPoint(point.Latitude, point.Longitude))
                .ToList()
        };
    }

    private static List<TourLoadPlanPackage> CloneLoadPlanPackages(IEnumerable<TourLoadPlanPackage>? packages) =>
        (packages ?? []).Select(item => new TourLoadPlanPackage
        {
            Id = item.Id,
            OrderId = item.OrderId,
            Name = item.Name,
            PackageType = item.PackageType,
            WidthMm = item.WidthMm,
            DepthMm = item.DepthMm,
            HeightMm = item.HeightMm,
            WeightKg = item.WeightKg,
            ProductIds = (item.ProductIds ?? []).ToList()
        }).ToList();

    private async Task LoadSelectedSavedTourAsync(int previousTourId)
    {
        var targetTourId = SelectedSavedTour?.TourId ?? 0;
        if (targetTourId == previousTourId)
        {
            RaiseCommandStates();
            return;
        }

        var hasUnsavedChanges = _hasUnsavedRouteChanges && RouteStops.Any(x => !IsCompanyStop(x));
        if (hasUnsavedChanges)
        {
            var result = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Die aktuelle Tour hat ungespeicherte Änderungen.\n\nMöchtest du die aktuelle Tour verlassen und zur gewählten Tour wechseln?",
                "Ungespeicherte Änderungen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result != MessageBoxResult.Yes)
            {
                _savedTourSelectionSync = true;
                try
                {
                    SelectedSavedTour = SavedTours.FirstOrDefault(x => x.TourId == previousTourId) ?? SavedTours.FirstOrDefault();
                }
                finally
                {
                    _savedTourSelectionSync = false;
                }

                RaiseCommandStates();
                return;
            }
        }

        // Discard was explicitly confirmed above. Deferred data must be loaded before
        // selecting another tour, rather than leaving the dirty flag blocking the refresh.
        if (hasUnsavedChanges) SetRouteChanged(false);
        if (targetTourId <= 0)
        {
            ReleaseLoadedTourLeases();
            await RefreshDeferredRemoteChangesAsync();
            ClearRoute();
            StatusText = "Tour verlassen.";
            RaiseCommandStates();
            return;
        }

        ReleaseLoadedTourLeases();
        await RefreshDeferredRemoteChangesAsync();
        await LoadTourIntoRouteAsync(targetTourId);
    }

    private async Task LoadTourIntoRouteAsync(int tourId, bool recalculateRoute = true)
    {
        var tour = _savedTours.FirstOrDefault(x => x.Id == tourId);
        if (tour is null)
        {
            await LoadSavedToursAsync(tourId);
            tour = _savedTours.FirstOrDefault(x => x.Id == tourId);
        }

        if (tour is null)
        {
            ReleaseLoadedTourLeases();
            return;
        }

        _activeTourId = tour.Id;
        SetHoveredTourOverviewId(0);
        RebuildPlannedTourRouteOverlays();
        OnPropertyChanged(nameof(LoadedTourId));
        NotifyLoadedTourAccessChanged();
        _currentRouteVehicleId = (tour.VehicleId ?? string.Empty).Trim();
        _currentRouteTrailerId = (tour.TrailerId ?? string.Empty).Trim();
        _currentRouteSecondaryVehicleId = (tour.SecondaryVehicleId ?? string.Empty).Trim();
        _currentRouteSecondaryTrailerId = (tour.SecondaryTrailerId ?? string.Empty).Trim();
        _currentRouteAdditionalVehicles = tour.AdditionalVehicles.ToList();
        _currentAdditionalMaterials = CloneAdditionalMaterials(tour.AdditionalMaterials);
        OnPropertyChanged(nameof(CurrentRouteAppliedMaxSpeedKmh));
        OnPropertyChanged(nameof(HasCurrentRouteAppliedMaxSpeed));
        _suppressRouteChangeTracking = true;
        try
        {
            RouteName = string.IsNullOrWhiteSpace(tour.Name) ? $"Tour {tour.Id}" : NormalizeUiText(tour.Name);
            RouteDate = (tour.Date ?? string.Empty).Trim();
            (RouteStartHour, RouteStartMinute) = ParseStartTimePartsOrDefault(tour.StartTime);
        }
        finally
        {
            _suppressRouteChangeTracking = false;
        }

        ApplyTourStopsToRoute(tour, requestRouteRebuild: false);
        if (recalculateRoute)
        {
            ShowSavedTourGeometryImmediately(tour);
        }
        SetRouteChanged(false);
        ClearDraftRouteStopRemovalUndoHistory();
        StatusText = "Tour auf Karte geladen (Nur Ansicht).";
        RaiseCommandStates();
        UpdateRouteSummary();
        RefreshDriveTimesFromCurrentRoute();
        _displayedTourSnapshot = TourDisplaySnapshot(tour);
        _displayedTourRoutingSnapshot = TourRoutingSnapshot(tour);
    }

    private async Task<bool> EnsureLoadedTourOrderLeasesAsync(IEnumerable<string> orderIds, CollaborationResourceLease? expectedTourLease = null)
    {
        var acquiredNow = new List<string>();
        foreach (var orderId in (orderIds ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (expectedTourLease is not null && !ReferenceEquals(_loadedTourLease, expectedTourLease)) return false;
            if (_loadedTourOrderLeases.ContainsKey(orderId)) continue;
            var attempt = await CollaborationSessionService.TryAcquireResourceAsync("order", orderId);
            if (expectedTourLease is not null && !ReferenceEquals(_loadedTourLease, expectedTourLease))
            {
                attempt.Lease?.Dispose();
                return false;
            }
            if (attempt.Lease is null)
            {
                foreach (var acquiredId in acquiredNow)
                {
                    _loadedTourOrderLeases[acquiredId].Dispose();
                    _loadedTourOrderLeases.Remove(acquiredId);
                }
                Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                    $"Auftrag {orderId} wird aktuell von {attempt.Result.LockedByUserName} bearbeitet. Die Tour kann deshalb nicht bearbeitet oder gespeichert werden.",
                    "Auftrag gesperrt",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return false;
            }
            _loadedTourOrderLeases[orderId] = attempt.Lease;
            acquiredNow.Add(orderId);
        }
        if (acquiredNow.Count > 0)
        {
            var currentOrders = DeduplicateOrders(await _orderRepository.GetAllAsync());
            if (expectedTourLease is not null && !ReferenceEquals(_loadedTourLease, expectedTourLease)) return false;
            _allOrders.Clear();
            _allOrders.AddRange(currentOrders);
        }
        return true;
    }

    private void ReleaseLoadedTourLeases()
    {
        ClearTravelTimeHistory();
        foreach (var lease in _loadedTourOrderLeases.Values) lease.Dispose();
        _loadedTourOrderLeases.Clear();
        _loadedTourLease?.Dispose();
        _loadedTourLease = null;
        _loadedTourLeaseId = 0;
        _loadedTourEditConcurrencyToken = null;
        _isLoadedTourEditing = false;
        NotifyLoadedTourAccessChanged();
    }

    private async Task<bool> EnsureLoadedTourEditingAsync(TourRecord tour)
    {
        var requestedLoadedTourId = LoadedTourId;
        await _tourAccessSyncGate.WaitAsync();
        try
        {
            if (LoadedTourId != requestedLoadedTourId) return false;
            return await AcquireLoadedTourEditingAsync(tour, requestedLoadedTourId);
        }
        finally { _tourAccessSyncGate.Release(); }
    }

    internal void EnsureTourEditVersionIsCurrent(TourRecord current)
    {
        if (_isLoadedTourEditing && _loadedTourLeaseId == current.Id &&
            !string.Equals(_loadedTourEditConcurrencyToken, current.ConcurrencyToken, StringComparison.Ordinal))
            throw new ConcurrencyConflictException("Tour", current.Id.ToString(CultureInfo.InvariantCulture));
    }

    private async Task<bool> AcquireLoadedTourEditingAsync(TourRecord tour, int requestedLoadedTourId)
    {
        if (_isLoadedTourEditing && _loadedTourLeaseId == tour.Id && _loadedTourLease is not null)
        {
            return true;
        }

        ReleaseLoadedTourLeases();
        await RefreshDeferredRemoteChangesAsync();
        if (LoadedTourId != requestedLoadedTourId) return false;
        tour = _savedTours.FirstOrDefault(x => x.Id == tour.Id) ?? tour;
        var lockAttempt = await CollaborationSessionService.TryAcquireResourceAsync(
            "tour",
            tour.Id.ToString(CultureInfo.InvariantCulture));
        if (lockAttempt.Lease is null)
        {
            StatusText = $"Nur Ansicht: Die Tour wird aktuell von {lockAttempt.Result.LockedByUserName} bearbeitet.";
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Diese Liefertour wird aktuell von {lockAttempt.Result.LockedByUserName} bearbeitet. Sie bleibt im Lesemodus geöffnet.",
                "Liefertour gesperrt",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            NotifyLoadedTourAccessChanged();
            return false;
        }

        if (LoadedTourId != requestedLoadedTourId)
        {
            lockAttempt.Lease.Dispose();
            return false;
        }
        _loadedTourLease = lockAttempt.Lease;
        _loadedTourLeaseId = tour.Id;
        var acquiredLease = lockAttempt.Lease;
        try
        {
            // Lock first, then replace the preview with a fresh database snapshot.
            var current = _tourMutationStore is not null
                ? await _tourMutationStore.GetByIdAsync(tour.Id)
                : (await _tourRepository.LoadAsync()).FirstOrDefault(x => x.Id == tour.Id);
            if (!ReferenceEquals(_loadedTourLease, acquiredLease)) return false;
            if (LoadedTourId != requestedLoadedTourId) { ReleaseLoadedTourLeases(); return false; }
            if (current is null || current.IsArchived)
            {
                ReleaseLoadedTourLeases();
                StatusText = "Die Tour ist nicht mehr zur Bearbeitung verfügbar. Bitte die Ansicht aktualisieren.";
                return false;
            }
            if (!await EnsureLoadedTourOrderLeasesAsync(ExtractNonCompanyTourOrderIds(current), acquiredLease))
            {
                if (ReferenceEquals(_loadedTourLease, acquiredLease))
                {
                    ReleaseLoadedTourLeases();
                    StatusText = "Nur Ansicht: Mindestens ein Auftrag der Tour ist gesperrt.";
                }
                return false;
            }
            var currentOrders = DeduplicateOrders(await _orderRepository.GetAllAsync());
            if (!ReferenceEquals(_loadedTourLease, acquiredLease)) return false;
            if (LoadedTourId != requestedLoadedTourId) { ReleaseLoadedTourLeases(); return false; }
            _allOrders.Clear();
            _allOrders.AddRange(currentOrders);
            var index = _savedTours.FindIndex(x => x.Id == current.Id);
            if (index >= 0) _savedTours[index] = current;
            else _savedTours.Add(current);
            RebuildOrderGrid(SelectedOrder?.OrderId);
            if (LoadedTourId == current.Id) await LoadTourIntoRouteAsync(current.Id);
            if (!ReferenceEquals(_loadedTourLease, acquiredLease)) return false;
            _loadedTourEditConcurrencyToken = current.ConcurrencyToken;
            _isLoadedTourEditing = true;
            NotifyLoadedTourAccessChanged();
            StatusText = "Bearbeitungsmodus mit aktuellem Datenstand aktiviert.";
            return true;
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_loadedTourLease, acquiredLease))
            {
                ReleaseLoadedTourLeases();
                StatusText = $"Bearbeitung konnte nicht gestartet werden: {ex.Message}";
            }
            return false;
        }
    }

    private bool CanModifyCurrentRoute() => ResolveCurrentTourId() <= 0 || IsLoadedTourEditing;

    private bool EnsureCurrentRouteCanBeModified()
    {
        if (CanModifyCurrentRoute())
        {
            return true;
        }

        StatusText = "Die Tour ist im Lesemodus. Bitte zuerst 'Tour bearbeiten' wählen.";
        ToastNotificationService.ShowInfo(StatusText);
        return false;
    }

    private void NotifyLoadedTourAccessChanged()
    {
        OnPropertyChanged(nameof(IsLoadedTourEditing));
        OnPropertyChanged(nameof(IsLoadedTourReadOnly));
        OnPropertyChanged(nameof(CanReorderRouteStops));
        OnPropertyChanged(nameof(StartTourEditingToolTip));
        RaiseCommandStates();
    }

    private void PushDraftRouteStopRemovalSnapshot(RouteStopItem routeStop)
    {
        var selectedOrderId = (routeStop.OrderId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(selectedOrderId))
        {
            return;
        }

        _draftRouteStopRemovalUndoStack.Push(new RouteStopRemovalUndoSnapshot(
            ToMapRouteStops(),
            selectedOrderId,
            _hasUnsavedRouteChanges));

        if (_draftRouteStopRemovalUndoStack.Count > MaxDraftRouteUndoEntries)
        {
            var kept = _draftRouteStopRemovalUndoStack.Take(MaxDraftRouteUndoEntries).Reverse().ToArray();
            _draftRouteStopRemovalUndoStack.Clear();
            foreach (var item in kept)
            {
                _draftRouteStopRemovalUndoStack.Push(item);
            }
        }

        RaiseDraftRouteStopUndoStateChanged();
    }

    private void ClearDraftRouteStopRemovalUndoHistory()
    {
        if (_draftRouteStopRemovalUndoStack.Count == 0)
        {
            return;
        }

        _draftRouteStopRemovalUndoStack.Clear();
        RaiseDraftRouteStopUndoStateChanged();
    }

    private void RaiseDraftRouteStopUndoStateChanged()
    {
        OnPropertyChanged(nameof(CanUndoDraftRouteStopRemoval));
    }

    private void ApplyTourStopsToRoute(TourRecord tour, bool requestRouteRebuild = true)
    {
        _suppressRouteChangeTracking = true;
        try
        {
            EnsureCompanyAnchors();

            var start = RouteStops.FirstOrDefault(x => IsCompanyStop(x) && string.Equals(x.OrderId, CompanyStartStopId, StringComparison.OrdinalIgnoreCase));
            var end = RouteStops.FirstOrDefault(x => IsCompanyStop(x) && string.Equals(x.OrderId, CompanyEndStopId, StringComparison.OrdinalIgnoreCase));
            var middle = (tour.Stops ?? [])
                .OrderBy(x => x.Order)
                .Where(x => !IsCompanyTourStop(x))
                .Select(stop =>
                {
                    var isPause = IsPauseTourStop(stop);
                    var isManual = IsManualTourStop(stop);
                    return new RouteStopItem
                    {
                        OrderId = isPause
                            ? (string.IsNullOrWhiteSpace(stop.Id) ? $"{PauseStopIdPrefix}{Guid.NewGuid():N}" : stop.Id.Trim())
                            : isManual
                                ? (string.IsNullOrWhiteSpace(stop.Id) ? $"{ManualStopIdPrefix}{Guid.NewGuid():N}" : stop.Id.Trim())
                                : ExtractTourStopOrderId(stop),
                        DeliveryId = stop.DeliveryId ?? string.Empty,
                        DeliverySequenceNumber = stop.DeliverySequenceNumber,
                        Customer = isPause ? "Pause" : isManual ? stop.Name : ResolveRouteStopName(ExtractTourStopOrderId(stop), stop.Name),
                        Address = isPause
                            ? string.Empty
                            : isManual ? stop.Address : ResolveRouteStopAddress(ExtractTourStopOrderId(stop), stop.Address),
                        Latitude = isPause ? double.NaN : stop.Lat ?? double.NaN,
                        Longitude = isPause ? double.NaN : stop.Lng ?? stop.Lon ?? double.NaN,
                        IsCompanyAnchor = false,
                        IsPauseStop = isPause,
                        IsManualStop = isManual, ManualAvisoStatus = stop.ManualAvisoStatus, ManualWindowStart = stop.IsArrivalWindowFixed ? stop.PlannedArrivalOptimistic : string.Empty, ManualWindowEnd = stop.IsArrivalWindowFixed ? stop.PlannedArrivalPessimistic : string.Empty, AvisoStatus = isManual ? stop.ManualAvisoStatus : string.Empty,
                        DeliveryLabel = isPause || isManual
                            ? DeliveryMethodExtensions.FreiBordsteinkante
                            : NormalizeDeliveryType(_allOrders.FirstOrDefault(order =>
                                string.Equals(order.Id, ExtractTourStopOrderId(stop), StringComparison.OrdinalIgnoreCase))?.DeliveryType),
                        PlannedStayMinutes = isPause
                            ? Math.Max(0, stop.ServiceMinutes)
                            : isManual ? Math.Max(0, stop.ServiceMinutes) : ResolvePlannedStayMinutes(stop.ServiceMinutes, ExtractTourStopOrderId(stop)),
                        FixedArrivalRangeText = stop.IsArrivalWindowFixed
                            ? FormatStoredArrivalWindow(stop)
                            : string.Empty,
                        EmployeeInfoText = isPause ? string.Empty : stop.EmployeeInfoText ?? string.Empty
                    };
                })
                .ToList();

            var nextStops = new List<RouteStopItem>();
            if (start is not null)
            {
                nextStops.Add(start);
            }

            nextStops.AddRange(middle);

            if (end is not null)
            {
                nextStops.Add(end);
            }

            RouteStops.ReplaceAll(nextStops);

            RebuildPositions(requestRouteRebuild: requestRouteRebuild);
            RebuildOrderGrid();
        }
        finally
        {
            _suppressRouteChangeTracking = false;
        }
    }

    private static string ExtractTourStopOrderId(TourStopRecord stop)
        => TourStopIdentity.ResolveOrderId(stop);

    private static void RemoveRouteOrderStopsFromOtherTours(
        List<TourRecord> tours,
        IEnumerable<TourStopRecord> targetStops,
        int targetTourId)
    {
        var deliveryIds = (targetStops ?? []).Where(x => !string.IsNullOrWhiteSpace(x.DeliveryId)).Select(x => x.DeliveryId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var legacyOrderIds = (targetStops ?? []).Where(x => string.IsNullOrWhiteSpace(x.DeliveryId)).Select(ExtractTourStopOrderId).Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (deliveryIds.Count == 0 && legacyOrderIds.Count == 0)
        {
            return;
        }

        foreach (var tour in tours.Where(t => t.Id != targetTourId))
        {
            var filtered = (tour.Stops ?? [])
                .Where(stop =>
                    TourStopIdentity.IsCompanyStop(stop) ||
                    (!deliveryIds.Contains(stop.DeliveryId) &&
                     !(string.IsNullOrWhiteSpace(stop.DeliveryId) && legacyOrderIds.Contains(ExtractTourStopOrderId(stop)))))
                .ToList();

            if (filtered.Count == (tour.Stops?.Count ?? 0))
            {
                continue;
            }

            for (var i = 0; i < filtered.Count; i++)
            {
                filtered[i].Order = i + 1;
            }

            tour.Stops = filtered;
        }
    }

    private static void AssignDeliveriesFromTour(Order order, TourRecord tour, string tourKey)
    {
        var deliveryIds = (tour.Stops ?? []).Where(x => string.Equals(x.Auftragsnummer, order.Id, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.DeliveryId).Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (deliveryIds.Count == 0)
        {
            order.AssignedTourId = tourKey;
            NewXmlOrderReviewService.MarkPlanned(order);
            return;
        }
        foreach (var delivery in order.Deliveries ?? [])
        {
            if (deliveryIds.Contains(delivery.Id))
            {
                delivery.AssignedTourId = tourKey;
                delivery.Status = OrderDeliveryStatus.Planned;
            }
        }
        order.AssignedTourId = (order.Deliveries ?? []).Where(x => x.Status != OrderDeliveryStatus.Cancelled)
            .Select(x => x.AssignedTourId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
            ? tourKey : string.Empty;
        NewXmlOrderReviewService.MarkPlanned(order);
    }

    private static bool IsCompanyTourStop(TourStopRecord stop)
    {
        return TourStopIdentity.IsCompanyStop(stop);
    }

    private static bool IsPauseTourStop(TourStopRecord stop)
    {
        var stopKind = (stop.StopKind ?? string.Empty).Trim();
        var id = (stop.Id ?? string.Empty).Trim();
        return string.Equals(stopKind, PauseStopKind, StringComparison.OrdinalIgnoreCase) ||
               id.StartsWith(PauseStopIdPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsManualTourStop(TourStopRecord stop)
    {
        var stopKind = (stop.StopKind ?? string.Empty).Trim();
        var id = (stop.Id ?? string.Empty).Trim();
        return string.Equals(stopKind, ManualStopKind, StringComparison.OrdinalIgnoreCase) ||
               id.StartsWith(ManualStopIdPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCustomerTourStop(TourStopRecord stop)
    {
        return !IsCompanyTourStop(stop) && !IsPauseTourStop(stop);
    }

    private static void MergeManualPauseStops(TourRecord updatedTour, TourRecord existingTour)
    {
        var existingStops = (existingTour.Stops ?? [])
            .OrderBy(x => x.Order)
            .ToList();
        if (!existingStops.Any(IsPauseTourStop))
        {
            return;
        }

        const string startAnchorKey = "__start__";
        var pausesByAnchor = new Dictionary<string, List<TourStopRecord>>(StringComparer.OrdinalIgnoreCase);
        string currentAnchor = startAnchorKey;

        foreach (var stop in existingStops)
        {
            if (IsCustomerTourStop(stop))
            {
                currentAnchor = ExtractTourStopOrderId(stop);
                continue;
            }

            if (!IsPauseTourStop(stop))
            {
                continue;
            }

            if (!pausesByAnchor.TryGetValue(currentAnchor, out var pauses))
            {
                pauses = new List<TourStopRecord>();
                pausesByAnchor[currentAnchor] = pauses;
            }

            pauses.Add(CloneTourStop(stop));
        }

        var start = updatedTour.Stops.FirstOrDefault(x => string.Equals((x.Id ?? string.Empty).Trim(), CompanyStartStopId, StringComparison.OrdinalIgnoreCase));
        var end = updatedTour.Stops.FirstOrDefault(x => string.Equals((x.Id ?? string.Empty).Trim(), CompanyEndStopId, StringComparison.OrdinalIgnoreCase));
        var customerStops = updatedTour.Stops.Where(IsCustomerTourStop).ToList();
        var mergedStops = new List<TourStopRecord>();

        if (pausesByAnchor.TryGetValue(startAnchorKey, out var leadingPauses))
        {
            mergedStops.AddRange(leadingPauses.Select(CloneTourStop));
        }

        foreach (var customerStop in customerStops)
        {
            mergedStops.Add(customerStop);
            var anchor = ExtractTourStopOrderId(customerStop);
            if (string.IsNullOrWhiteSpace(anchor) || !pausesByAnchor.TryGetValue(anchor, out var anchoredPauses))
            {
                continue;
            }

            mergedStops.AddRange(anchoredPauses.Select(CloneTourStop));
        }

        updatedTour.Stops = [
            .. (start is null ? [] : new[] { start }),
            .. mergedStops,
            .. (end is null ? [] : new[] { end })
        ];

        for (var i = 0; i < updatedTour.Stops.Count; i++)
        {
            updatedTour.Stops[i].Order = i + 1;
        }
    }

    private static TourStopRecord CloneTourStop(TourStopRecord stop)
    {
        return new TourStopRecord
        {
            Id = (stop.Id ?? string.Empty).Trim(),
            StopKind = (stop.StopKind ?? string.Empty).Trim(),
            Name = (stop.Name ?? string.Empty).Trim(),
            Address = (stop.Address ?? string.Empty).Trim(),
            Auftragsnummer = (stop.Auftragsnummer ?? string.Empty).Trim(),
            DeliveryId = (stop.DeliveryId ?? string.Empty).Trim(),
            DeliverySequenceNumber = stop.DeliverySequenceNumber,
            Lat = stop.Lat,
            Lon = stop.Lon,
            Lng = stop.Lng,
            Order = stop.Order,
            TimeWindowStart = (stop.TimeWindowStart ?? string.Empty).Trim(),
            TimeWindowEnd = (stop.TimeWindowEnd ?? string.Empty).Trim(),
            PlannedArrivalOptimistic = (stop.PlannedArrivalOptimistic ?? string.Empty).Trim(),
            ServiceMinutes = stop.ServiceMinutes,
            CalculatedArrivalOptimistic = stop.CalculatedArrivalOptimistic,
            CalculatedArrival = stop.CalculatedArrival,
            CalculatedArrivalPessimistic = stop.CalculatedArrivalPessimistic,
            CalculatedDeparture = stop.CalculatedDeparture,
            CalculatedTrafficBufferMinutes = stop.CalculatedTrafficBufferMinutes,
            ArrivalWindowStart = stop.ArrivalWindowStart,
            ArrivalWindowEnd = stop.ArrivalWindowEnd,
            PlannedArrival = (stop.PlannedArrival ?? string.Empty).Trim(),
            PlannedArrivalPessimistic = (stop.PlannedArrivalPessimistic ?? string.Empty).Trim(),
            ManualAvisoStatus = stop.ManualAvisoStatus,
            IsArrivalWindowFixed = stop.IsArrivalWindowFixed,
            PlannedDeparture = (stop.PlannedDeparture ?? string.Empty).Trim(),
            WaitMinutes = stop.WaitMinutes,
            ScheduleConflict = stop.ScheduleConflict,
            ScheduleConflictText = (stop.ScheduleConflictText ?? string.Empty).Trim(),
            Gewicht = (stop.Gewicht ?? string.Empty).Trim(),
            EmployeeInfoText = (stop.EmployeeInfoText ?? string.Empty).Trim()
        };
    }

    private static string NormalizeTourStopName(string? value)
    {
        return TourStopIdentity.NormalizeCompanyStopDisplayName(value);
    }

    private void ApplyCurrentRouteTravelTimeCaches(TourRecord tour)
    {
        tour.RouteGeometrySignature = _lastSuccessfulRouteSignature;
        tour.TravelTimeCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        tour.TravelTimeProfileCache = new Dictionary<string, TourTravelTimeProfile>(StringComparer.OrdinalIgnoreCase);
        tour.RouteGeometryPoints = _routeGeometryPoints
            .Where(point => point.Latitude is >= -90 and <= 90 && point.Longitude is >= -180 and <= 180)
            .Select(point => new GeoPoint(point.Latitude, point.Longitude))
            .ToList();

        var orderedStops = (tour.Stops ?? [])
            .Where(x => x is not null)
            .OrderBy(x => x.Order)
            .ToList();
        var routedIndices = orderedStops
            .Select((stop, index) => new { stop, index })
            .Where(x => !string.Equals((x.stop.StopKind ?? string.Empty).Trim(), PauseStopKind, StringComparison.OrdinalIgnoreCase))
            .Where(x => x.stop.Lat.HasValue && x.stop.Lng.HasValue)
            .ToList();

        if (routedIndices.Count < 2 || _routeLegs.Count == 0)
        {
            return;
        }

        var legCount = Math.Min(_routeLegs.Count, routedIndices.Count - 1);
        for (var legIndex = 0; legIndex < legCount; legIndex++)
        {
            var from = routedIndices[legIndex];
            var to = routedIndices[legIndex + 1];
            var leg = _routeLegs[legIndex];
            var betweenStops = orderedStops
                .Skip(from.index + 1)
                .Take(to.index - from.index - 1)
                .ToList();

            var previousStopId = (from.stop.Id ?? string.Empty).Trim();
            foreach (var pause in betweenStops)
            {
                var pauseId = (pause.Id ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(previousStopId) || string.IsNullOrWhiteSpace(pauseId))
                {
                    continue;
                }

                tour.TravelTimeCache[$"{previousStopId}|{pauseId}"] = 0;
                tour.TravelTimeProfileCache[$"{previousStopId}|{pauseId}"] = new TourTravelTimeProfile();
                previousStopId = pauseId;
            }

            var targetStopId = (to.stop.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(previousStopId) || string.IsNullOrWhiteSpace(targetStopId))
            {
                continue;
            }

            tour.TravelTimeCache[$"{previousStopId}|{targetStopId}"] = leg.RealisticDurationMinutes;
            tour.TravelTimeProfileCache[$"{previousStopId}|{targetStopId}"] = new TourTravelTimeProfile
            {
                OptimisticMinutes = leg.OptimisticDurationMinutes,
                RealisticMinutes = leg.RealisticDurationMinutes,
                PessimisticMinutes = leg.PessimisticDurationMinutes,
                DistanceKm = leg.DistanceKm
            };
        }
    }

    public void ToggleReturnToCompanyLegVisibility()
    {
        _isReturnToCompanyLegVisible = !_isReturnToCompanyLegVisible;
        OnPropertyChanged(nameof(IsReturnToCompanyLegVisible));
        UpdateReturnToCompanyLegToggleState();
        OnPropertyChanged(nameof(RouteGeometryPoints));
    }

    private static string BuildTourLookupLabel(TourRecord tour)
    {
        var name = string.IsNullOrWhiteSpace(tour.Name) ? "Tour" : NormalizeUiText(tour.Name);
        return name;
    }

    private static DateTime ParseDateForSort(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        var formats = new[] { "dd.MM.yyyy", "yyyy-MM-dd", "dd-MM-yyyy", "dd/MM/yyyy" };
        foreach (var format in formats)
        {
            if (DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                return parsed.Date;
            }
        }

        return DateTime.MinValue;
    }

    private bool CanExportRoute()
    {
        return GetExportPoints().Count >= 2;
    }

    private List<GeoPoint> GetExportPoints()
    {
        return RouteStops
            .Where(x => !double.IsNaN(x.Latitude) && !double.IsNaN(x.Longitude))
            .Where(x => x.Latitude is >= -90 and <= 90 && x.Longitude is >= -180 and <= 180)
            .Select(x => new GeoPoint(x.Latitude, x.Longitude))
            .ToList();
    }

    private async Task ExportRouteAsync()
    {
        if (!TryBuildRouteExportSnapshot(out var snapshot, out var error))
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                error,
                "Route exportieren",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        var dialog = new RouteExportOptionsDialogWindow
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };

        if (dialog.ShowDialog() != true || dialog.SelectedOption is null)
        {
            return;
        }

        if (dialog.SelectedOption == RouteExportOption.GoogleMaps)
        {
            ExportRouteToGoogleMaps(snapshot);
            return;
        }

        if (PdfExportHandler is null)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Der PDF-Export ist momentan nicht verfügbar.",
                "Route exportieren",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning);
            return;
        }

        // PDF generation is asynchronous: keep track of the exported tour so a
        // selection change cannot accidentally send a different tour afterwards.
        var exportedTourId = ResolveCurrentTourId();
        var result = await PdfExportHandler(snapshot);
        if (result.Cancelled)
        {
            return;
        }

        if (result.Succeeded)
        {
            StatusText = result.Message;
            var synchronize = AppMessageBox.Show(
                "Das Tour-PDF wurde gespeichert. Möchtest du die Tour jetzt auch mit dem Fahrer auf WEBFLEET synchronisieren?",
                "Tour mit WEBFLEET synchronisieren",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);
            if (synchronize != System.Windows.MessageBoxResult.Yes)
            {
                return;
            }

            if (exportedTourId <= 0 || ResolveCurrentTourId() != exportedTourId)
            {
                AppMessageBox.Show(
                    "Bitte die exportierte Tour zuerst speichern und auswählen und anschließend über „An WEBFLEET senden“ synchronisieren.",
                    "WEBFLEET-Tour prüfen",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information);
                return;
            }

            await SendCurrentTourToWebfleetAsync();
            return;
        }

        Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            result.Message,
            "Route exportieren",
            System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Error);
    }

    private void ExportRouteToGoogleMaps(RouteExportSnapshot snapshot)
    {
        if (!GoogleMapsRouteExportService.TryBuildUrl(snapshot.GoogleMapsPoints, out var url, out var error))
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                error,
                "Route exportieren",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url)
            {
                UseShellExecute = true
            });
            StatusText = "Route in Google Maps geöffnet.";
        }
        catch (Exception ex)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Google Maps konnte nicht geöffnet werden.\n{ex.Message}",
                "Route exportieren",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }

    private bool TryBuildRouteExportSnapshot(out RouteExportSnapshot snapshot, out string error)
    {
        error = string.Empty;
        snapshot = default!;

        var googleMapsPoints = GetExportPoints();
        if (googleMapsPoints.Count < 2)
        {
            error = "Für den Export werden mindestens zwei Stopps mit Koordinaten benötigt.";
            return false;
        }

        var routeStops = RouteStops.Where(IsOrderStop).ToList();
        if (routeStops.Count == 0)
        {
            error = "Es ist aktuell keine gültige Tour geladen.";
            return false;
        }

        var stops = routeStops.Select((stop, index) =>
            {
                var arrivalText = ResolveArrivalTimeText(stop.OrderId, stop.DeliveryId);
                return new RouteExportStopInfo(
                    stop.Position,
                    ToAlphaLabel(index + 1),
                    string.IsNullOrWhiteSpace(stop.Customer) ? stop.Address : stop.Customer,
                    stop.Address,
                    ResolveDeliveryTypeText(stop.OrderId),
                    stop.OrderId,
                    stop.Latitude,
                    stop.Longitude,
                    ResolveTimeWindow(stop.OrderId, stop.DeliveryId),
                    string.IsNullOrWhiteSpace(arrivalText) ? stop.EtaText : arrivalText,
                    ResolveArrivalRangeText(stop.OrderId, stop.DeliveryId),
                    ResolveWeightText(stop.OrderId, stop.DeliveryId),
                    stop.EmployeeInfoText,
                    GetPauseStopsAfter(stop).Sum(x => Math.Max(0, x.PlannedStayMinutes)),
                    ResolveOrderNotes(stop.OrderId));
            })
            .ToList();

        snapshot = new RouteExportSnapshot(
            string.IsNullOrWhiteSpace(RouteName) ? "Aktuelle Route" : RouteName.Trim(),
            string.IsNullOrWhiteSpace(RouteDate) ? string.Empty : RouteDate.Trim(),
            $"{NormalizeTimePart(RouteStartHour, 23)}:{NormalizeTimePart(RouteStartMinute, 59)}",
            JoinExportLabels([ResolveVehicleLabel(_currentRouteVehicleId), ResolveVehicleLabel(_currentRouteSecondaryVehicleId), .. _currentRouteAdditionalVehicles.Select(x => ResolveVehicleLabel(x.VehicleId))]),
            JoinExportLabels([ResolveTrailerLabel(_currentRouteTrailerId), ResolveTrailerLabel(_currentRouteSecondaryTrailerId), .. _currentRouteAdditionalVehicles.Select(x => ResolveTrailerLabel(x.TrailerId))]),
            stops,
            googleMapsPoints,
            _routeGeometryPoints.ToList(),
            _companyLocation is null
                ? null
                : new RouteExportCompanyInfo(_companyName, _companyAddress, _companyLocation.Latitude, _companyLocation.Longitude),
            CloneAdditionalMaterials(_currentAdditionalMaterials),
            BuildExportEmployeeNames());

        return true;
    }

    private static string? JoinExportLabels(params string?[] labels)
    {
        var values = labels.Where(label => !string.IsNullOrWhiteSpace(label)).Select(label => label!.Trim()).ToList();
        return values.Count == 0 ? null : string.Join(Environment.NewLine, values);
    }

    private string BuildExportEmployeeNames()
    {
        var tourId = ResolveCurrentTourId();
        if (tourId <= 0)
        {
            return string.Empty;
        }

        var selectedTour = _savedTours.FirstOrDefault(x => x.Id == tourId);
        if (selectedTour is null || selectedTour.EmployeeIds is null || selectedTour.EmployeeIds.Count == 0)
        {
            return string.Empty;
        }

        var employees = selectedTour.EmployeeIds
            .Select(ResolveEmployeeLabel)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return string.Join(", ", employees);
    }

    private static string FormatStoredArrivalWindow(TourStopRecord stop) =>
        string.IsNullOrWhiteSpace(stop.PlannedArrivalOptimistic) || string.IsNullOrWhiteSpace(stop.PlannedArrivalPessimistic)
            ? string.Empty : stop.PlannedArrivalOptimistic + " - " + stop.PlannedArrivalPessimistic;

    private string ResolveTimeWindow(string orderId, string? deliveryId = null)
    {
        var displayed = RouteStops.FirstOrDefault(candidate =>
            string.Equals(candidate.OrderId, orderId, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(deliveryId) || string.Equals(candidate.DeliveryId, deliveryId, StringComparison.OrdinalIgnoreCase)));
        if (!string.IsNullOrWhiteSpace(displayed?.EtaRangeText)) return displayed.EtaRangeText;
        var stop = FindCurrentTourStop(orderId, deliveryId);

        if (stop is null)
        {
            return string.Empty;
        }

        var arrivalRange = FormatStoredArrivalWindow(stop);
        if (!string.IsNullOrWhiteSpace(arrivalRange))
        {
            return arrivalRange;
        }

        if (!string.IsNullOrWhiteSpace(stop.TimeWindowStart) && !string.IsNullOrWhiteSpace(stop.TimeWindowEnd))
        {
            return $"{stop.TimeWindowStart} - {stop.TimeWindowEnd}";
        }

        return stop.TimeWindowStart ?? stop.TimeWindowEnd ?? string.Empty;
    }

    private string ResolveArrivalTimeText(string orderId, string? deliveryId = null)
    {
        var currentRouteStop = RouteStops.FirstOrDefault(candidate =>
            string.Equals(candidate.OrderId, orderId, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(deliveryId) || string.Equals(candidate.DeliveryId, deliveryId, StringComparison.OrdinalIgnoreCase)));
        if (!string.IsNullOrWhiteSpace(currentRouteStop?.EtaText))
        {
            return currentRouteStop.EtaText.Trim();
        }

        var stop = FindCurrentTourStop(orderId, deliveryId);

        if (stop is null)
        {
            return string.Empty;
        }

        var realistic = (stop.PlannedArrival ?? string.Empty).Trim();
        var optimistic = (stop.PlannedArrivalOptimistic ?? string.Empty).Trim();
        var pessimistic = (stop.PlannedArrivalPessimistic ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(optimistic) || string.IsNullOrWhiteSpace(pessimistic) ||
            string.Equals(optimistic, pessimistic, StringComparison.Ordinal))
        {
            return realistic;
        }

        return string.IsNullOrWhiteSpace(realistic)
            ? $"{optimistic} - {pessimistic}"
            : $"{realistic} ({optimistic} - {pessimistic})";
    }

    private string ResolveArrivalRangeText(string orderId, string? deliveryId = null)
    {
        var currentRouteStop = RouteStops.FirstOrDefault(candidate =>
            string.Equals(candidate.OrderId, orderId, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(deliveryId) || string.Equals(candidate.DeliveryId, deliveryId, StringComparison.OrdinalIgnoreCase)));
        if (!string.IsNullOrWhiteSpace(currentRouteStop?.EtaRangeText))
        {
            return currentRouteStop.EtaRangeText.Trim();
        }

        var stop = FindCurrentTourStop(orderId, deliveryId);

        if (stop is null)
        {
            return string.Empty;
        }

        return FormatStoredArrivalWindow(stop);
    }

    private string ResolveWeightText(string orderId, string? deliveryId = null)
    {
        var normalizedOrderId = (orderId ?? string.Empty).Trim();
        var order = _allOrders.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, normalizedOrderId, StringComparison.OrdinalIgnoreCase));
        if (order is not null)
        {
            var currentWeight = OrderDeliveryWeightService.ResolveStopWeightKg(order, deliveryId, ResolveCurrentTourId().ToString());
            return $"{currentWeight:0.##} kg";
        }

        var stop = FindCurrentTourStop(normalizedOrderId);
        return stop?.Gewicht ?? string.Empty;
    }

    private TourStopRecord? FindCurrentTourStop(string? orderId, string? deliveryId = null)
    {
        var normalizedOrderId = (orderId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedOrderId))
        {
            return null;
        }

        var currentTourId = ResolveCurrentTourId();
        var currentTour = currentTourId > 0
            ? _savedTours.FirstOrDefault(tour => tour.Id == currentTourId)
            : null;
        var currentStop = (currentTour?.Stops ?? [])
            .FirstOrDefault(stop => IsMatchingTourStop(stop, normalizedOrderId) &&
                (string.IsNullOrWhiteSpace(deliveryId) || string.Equals(stop.DeliveryId, deliveryId, StringComparison.OrdinalIgnoreCase)));
        if (currentStop is not null)
        {
            return currentStop;
        }

        return _savedTours
            .Where(tour => !tour.IsArchived)
            .SelectMany(tour => tour.Stops ?? [])
            .FirstOrDefault(stop => IsMatchingTourStop(stop, normalizedOrderId) &&
                (string.IsNullOrWhiteSpace(deliveryId) || string.Equals(stop.DeliveryId, deliveryId, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsMatchingTourStop(TourStopRecord stop, string orderId) =>
        string.Equals(stop.Id, orderId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(stop.Auftragsnummer, orderId, StringComparison.OrdinalIgnoreCase);

    private string ResolveOrderNotes(string orderId)
    {
        return _allOrders.FirstOrDefault(x =>
            string.Equals(x.Id, orderId, StringComparison.OrdinalIgnoreCase))?.Notes ?? string.Empty;
    }

    private string? ResolveVehicleLabel(string? vehicleId)
    {
        if (string.IsNullOrWhiteSpace(vehicleId))
        {
            return null;
        }

        var vehicle = _vehicleData.Vehicles.FirstOrDefault(x => string.Equals(x.Id, vehicleId, StringComparison.OrdinalIgnoreCase));
        if (vehicle is null)
        {
            return vehicleId;
        }

        return string.IsNullOrWhiteSpace(vehicle.LicensePlate)
            ? vehicle.Name
            : $"{vehicle.Name} [{vehicle.LicensePlate}]";
    }

    private string? ResolveTrailerLabel(string? trailerId)
    {
        if (string.IsNullOrWhiteSpace(trailerId))
        {
            return null;
        }

        var trailer = _vehicleData.Trailers.FirstOrDefault(x => string.Equals(x.Id, trailerId, StringComparison.OrdinalIgnoreCase));
        if (trailer is null)
        {
            return trailerId;
        }

        return string.IsNullOrWhiteSpace(trailer.LicensePlate)
            ? trailer.Name
            : $"{trailer.Name} [{trailer.LicensePlate}]";
    }

    private static string ToAlphaLabel(int index)
    {
        var value = Math.Max(1, index);
        var label = string.Empty;
        while (value > 0)
        {
            var remainder = (value - 1) % 26;
            label = (char)('A' + remainder) + label;
            value = (value - 1) / 26;
        }

        return label;
    }

    private IReadOnlyList<MapRouteStop> ToMapRouteStops()
    {
        return RouteStops
            .Where(x => !IsCompanyStop(x))
            .Select((x, index) => new MapRouteStop(
                index + 1,
                x.OrderId,
                x.Customer,
                x.Address,
                x.Latitude,
                x.Longitude,
                x.PlannedStayMinutes,
                x.EmployeeInfoText,
                x.IsPauseStop ? PauseStopKind : x.IsManualStop ? ManualStopKind : string.Empty,
                x.DeliveryId,
                x.DeliverySequenceNumber, x.ManualAvisoStatus, x.ManualWindowStart, x.ManualWindowEnd))
            .ToList();
    }

    private void ApplyRouteStops(
        IReadOnlyList<MapRouteStop> routeStops,
        string? selectedOrderId = null,
        bool markRouteChanged = true,
        bool calculateRouteImmediately = false)
    {
        _suppressRouteChangeTracking = true;
        try
        {
            var start = RouteStops.FirstOrDefault(x => IsCompanyStop(x) && string.Equals(x.OrderId, CompanyStartStopId, StringComparison.OrdinalIgnoreCase));
            var end = RouteStops.FirstOrDefault(x => IsCompanyStop(x) && string.Equals(x.OrderId, CompanyEndStopId, StringComparison.OrdinalIgnoreCase));

            var nextStops = new List<RouteStopItem>();
            if (start is not null)
            {
                nextStops.Add(start);
            }

            foreach (var stop in routeStops)
            {
                nextStops.Add(new RouteStopItem
                {
                    Position = stop.Position,
                    OrderId = stop.OrderId ?? string.Empty,
                    DeliveryId = stop.DeliveryId ?? string.Empty,
                    DeliverySequenceNumber = stop.DeliverySequenceNumber,
                    Customer = ResolveRouteStopName(stop.OrderId, stop.Customer),
                    Address = ResolveRouteStopAddress(stop.OrderId, stop.Address),
                    Latitude = stop.Latitude,
                    Longitude = stop.Longitude,
                    IsCompanyAnchor = false,
                    IsPauseStop = string.Equals((stop.StopKind ?? string.Empty).Trim(), PauseStopKind, StringComparison.OrdinalIgnoreCase) ||
                                  (stop.OrderId ?? string.Empty).StartsWith(PauseStopIdPrefix, StringComparison.OrdinalIgnoreCase),
                    IsManualStop = string.Equals((stop.StopKind ?? string.Empty).Trim(), ManualStopKind, StringComparison.OrdinalIgnoreCase) ||
                                   (stop.OrderId ?? string.Empty).StartsWith(ManualStopIdPrefix, StringComparison.OrdinalIgnoreCase),
                    DeliveryLabel = NormalizeDeliveryType(_allOrders.FirstOrDefault(order =>
                        string.Equals(order.Id, stop.OrderId, StringComparison.OrdinalIgnoreCase))?.DeliveryType),
                    IsArchivedOrder = IsRouteStopArchived(stop.OrderId),
                    PlannedStayMinutes = string.Equals((stop.StopKind ?? string.Empty).Trim(), PauseStopKind, StringComparison.OrdinalIgnoreCase) ||
                                         (stop.OrderId ?? string.Empty).StartsWith(PauseStopIdPrefix, StringComparison.OrdinalIgnoreCase)
                        ? Math.Max(0, stop.ServiceMinutes)
                        : ResolvePlannedStayMinutes(stop.ServiceMinutes, stop.OrderId),
                    ManualAvisoStatus = stop.ManualAvisoStatus, ManualWindowStart = stop.ManualWindowStart, ManualWindowEnd = stop.ManualWindowEnd, AvisoStatus = stop.ManualAvisoStatus,
                    EmployeeInfoText = stop.EmployeeInfoText
                });
            }

            if (end is not null)
            {
                nextStops.Add(end);
            }

            RouteStops.ReplaceAll(nextStops);

            RebuildPositions(calculateRouteImmediately);
            if (!string.IsNullOrWhiteSpace(selectedOrderId))
            {
                SelectRouteStopByOrderId(selectedOrderId);
            }
        }
        finally
        {
            _suppressRouteChangeTracking = false;
        }

        if (markRouteChanged)
        {
            MarkRouteChanged();
        }
    }

    private void ClearRoute()
    {
        ClearRoute(rebuildOrderGrid: true);
    }

    private void ClearRoute(bool rebuildOrderGrid)
    {
        _confirmedFullTourSignature = string.Empty;
        ClearDraftRouteStopRemovalUndoHistory();
        _activeTourId = 0;
        OnPropertyChanged(nameof(LoadedTourId));
        _currentRouteVehicleId = string.Empty;
        _currentRouteTrailerId = string.Empty;
        _currentRouteSecondaryVehicleId = string.Empty;
        _currentRouteSecondaryTrailerId = string.Empty;
        _currentRouteAdditionalVehicles = [];
        _currentAdditionalMaterials.Clear();
        OnPropertyChanged(nameof(CurrentRouteAppliedMaxSpeedKmh));
        OnPropertyChanged(nameof(HasCurrentRouteAppliedMaxSpeed));
        _suppressRouteChangeTracking = true;
        RouteDate = DateOnly.FromDateTime(DateTime.Today).ToString("dd.MM.yyyy");
        RouteStartHour = _defaultRouteStartHour;
        RouteStartMinute = _defaultRouteStartMinute;
        _isRouteNameAutoManaged = true;
        SetRouteNameFromDate(RouteDate);
        ResetRouteToCompanyAnchors();
        SelectedRouteStop = RouteStops.FirstOrDefault(x => !x.IsCompanyAnchor);
        SelectedRouteStop = RouteStops.FirstOrDefault(x => !IsCompanyStop(x));
        _savedTourSelectionSync = true;
        try
        {
            SelectedSavedTour = SavedTours.FirstOrDefault();
        }
        finally
        {
            _savedTourSelectionSync = false;
            _suppressRouteChangeTracking = false;
        }
        SelectedTourOverviewItem = null;

        RebuildPositions();
        if (rebuildOrderGrid)
        {
            RebuildOrderGrid();
        }
        SetRouteChanged(false);
        UpdateRouteSummary();
        RebuildPlannedTourRouteOverlays();
    }

    private static string BuildDefaultRouteName(string? routeDate)
    {
        return TourNameFormatter.BuildDefault(routeDate);
    }

    private void SetRouteNameFromDate(string? routeDate)
    {
        var autoName = BuildDefaultRouteName(routeDate);
        _suppressRouteNameAutoDetection = true;
        try
        {
            SetProperty(ref _routeName, autoName, nameof(RouteName));
        }
        finally
        {
            _suppressRouteNameAutoDetection = false;
        }
    }

    private void ResetRouteToCompanyAnchors()
    {
        RouteStops.ReplaceAll([
            new RouteStopItem
            {
                Position = 1,
                OrderId = CompanyStartStopId,
                Customer = string.Empty,
                Address = _companyName,
                Latitude = _companyLocation?.Latitude ?? double.NaN,
                Longitude = _companyLocation?.Longitude ?? double.NaN,
                IsCompanyAnchor = true,
                PlannedStayMinutes = 0
            },
            new RouteStopItem
            {
                Position = 2,
                OrderId = CompanyEndStopId,
                Customer = string.Empty,
                Address = _companyName,
                Latitude = _companyLocation?.Latitude ?? double.NaN,
                Longitude = _companyLocation?.Longitude ?? double.NaN,
                IsCompanyAnchor = true,
                PlannedStayMinutes = 0
            }
        ]);
    }

    private void LeaveSelectedTour()
    {
        if (!ShowRouteStopsPanel)
        {
            return;
        }

        var hasUnsavedChanges = _hasUnsavedRouteChanges && RouteStops.Any(x => !IsCompanyStop(x));
        if (hasUnsavedChanges)
        {
            var confirmLeave = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Die aktuelle Tour hat ungespeicherte Änderungen.\n\nMöchtest du die Tour wirklich verlassen und zur Routenübersicht wechseln?",
                "Ungespeicherte Änderungen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirmLeave != MessageBoxResult.Yes)
            {
                return;
            }
        }

        ClearRoute();
        ReleaseLoadedTourLeases();
        RefreshDeferredRemoteChangesAsync().Forget();
        StatusText = "Tour verlassen.";
        ToastNotificationService.ShowInfo("Tour wurde verlassen.");
    }

    private async Task DeleteSelectedTourAsync()
    {
        var selectedTourId = ResolveCurrentTourId();
        if (selectedTourId <= 0)
        {
            return;
        }

        var tours = (await _tourRepository.LoadAsync()).ToList();
        var target = tours.FirstOrDefault(x => x.Id == selectedTourId);
        if (target is null)
        {
            await LoadSavedToursAsync();
            return;
        }

        var tourLabel = string.IsNullOrWhiteSpace(target.Name)
            ? $"Tour {target.Id.ToString(CultureInfo.InvariantCulture)}"
            : target.Name.Trim();
        var confirmDelete = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            $"Soll {tourLabel} wirklich gelöscht werden?",
            "Tour löschen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmDelete != MessageBoxResult.Yes)
        {
            return;
        }

        if (!await EnsureLoadedTourEditingAsync(target))
        {
            return;
        }

        tours.Remove(target);

        var tourKey = target.Id.ToString(CultureInfo.InvariantCulture);
        foreach (var delivery in _allOrders.SelectMany(x => x.Deliveries ?? [])
                     .Where(x => string.Equals(x.AssignedTourId, tourKey, StringComparison.OrdinalIgnoreCase)))
        {
            delivery.AssignedTourId = null;
            if (delivery.Status == OrderDeliveryStatus.Planned)
            {
                delivery.Status = OrderDeliveryStatus.ReadyForPlanning;
            }
        }
        foreach (var order in _allOrders.Where(x => string.Equals(x.AssignedTourId, tourKey, StringComparison.OrdinalIgnoreCase)))
        {
            order.AssignedTourId = string.Empty;
            order.AvisoStatus = NormalizeAvisoStatus(string.Empty);
        }

        await SaveToursAndOrdersAsync(tours, _allOrders, [target]);
        _dataSyncService.PublishTours(_instanceId, tourKey, null);
        PublishOrderChange(null, null);

        await RefreshAfterLocalMutationAsync();
        ClearRoute();
        ReleaseLoadedTourLeases();
        await RefreshDeferredRemoteChangesAsync();

        StatusText = $"Tour {tourLabel} wurde gelöscht.";
        ToastNotificationService.ShowInfo($"Tour {tourLabel} wurde gelöscht.");
    }

    private async Task ArchiveSelectedTourAsync()
    {
        var selectedTourId = ResolveCurrentTourId();
        if (selectedTourId <= 0)
        {
            return;
        }

        var tours = (await _tourRepository.LoadAsync()).ToList();
        var target = tours.FirstOrDefault(x => x.Id == selectedTourId);
        if (target is null || target.IsArchived)
        {
            await LoadSavedToursAsync();
            return;
        }

        if (!await EnsureLoadedTourEditingAsync(target))
        {
            return;
        }

        var archivedOrderCount = 0;
        var archivedPartialDeliveryCount = 0;
        var tourKey = target.Id.ToString(CultureInfo.InvariantCulture);
        var archiveOrderService = new TourArchiveOrderService();
        var impact = archiveOrderService.GetImpact(target, _allOrders);
        if (impact.HasTargets)
        {
            var archiveQuestion = impact.PartialDeliveryCount > 0 && impact.WholeOrderCount > 0
                ? $"Sollen die {impact.WholeOrderCount} zugehörigen Aufträge und {impact.PartialDeliveryCount} Teillieferungen ebenfalls als geliefert archiviert werden?"
                : impact.PartialDeliveryCount > 0
                    ? impact.PartialDeliveryCount == 1 ? "Soll die zugehörige Teillieferung ebenfalls als geliefert archiviert werden?" : $"Sollen die {impact.PartialDeliveryCount} zugehörigen Teillieferungen ebenfalls als geliefert archiviert werden?"
                    : impact.WholeOrderCount == 1 ? "Soll der zugehörige Auftrag ebenfalls archiviert werden?" : $"Sollen die {impact.WholeOrderCount} zugehörigen Aufträge ebenfalls archiviert werden?";
            var confirmation = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"{archiveQuestion}\n\nBei «Nein» wird nur die Tour archiviert; die Lieferung(en) stehen danach wieder zur Planung bereit.",
                "Lieferungen mitführen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirmation is not MessageBoxResult.Yes and not MessageBoxResult.No)
            {
                return;
            }
            var result = archiveOrderService.Apply(
                target,
                _allOrders,
                confirmation == MessageBoxResult.Yes,
                DateTimeOffset.Now);
            archivedOrderCount = result.ArchivedOrderCount;
            archivedPartialDeliveryCount = result.ArchivedPartialDeliveryCount;
        }

        target.IsArchived = true;
        await SaveToursAndOrdersAsync(tours, _allOrders);
        if (impact.HasTargets) PublishOrderChange(null, null);
        _dataSyncService.PublishTours(_instanceId, tourKey, tourKey);

        await LoadSavedToursAsync();

        var tourLabel = string.IsNullOrWhiteSpace(target.Name)
            ? $"Tour {target.Id.ToString(CultureInfo.InvariantCulture)}"
            : target.Name.Trim();
        StatusText = $"Tour {tourLabel} wurde archiviert.";
        var archiveParts = new List<string>();
        if (archivedOrderCount > 0)
        {
            archiveParts.Add($"{archivedOrderCount} Auftrag/Aufträge");
        }
        if (archivedPartialDeliveryCount > 0)
        {
            archiveParts.Add($"{archivedPartialDeliveryCount} Teillieferung(en)");
        }
        var orderInfo = archiveParts.Count > 0
            ? $" {string.Join(" und ", archiveParts)} wurden ebenfalls als geliefert archiviert."
            : string.Empty;
        ToastNotificationService.ShowInfo($"Tour {tourLabel} wurde archiviert.{orderInfo}");
    }

    private void RebuildPositions(bool calculateRouteImmediately = false, bool requestRouteRebuild = true)
    {
        EnsureCompanyAnchorOrdering();
        var displayIndex = 0;
        for (var i = 0; i < RouteStops.Count; i++)
        {
            var stop = RouteStops[i];
            stop.Position = i + 1;
            stop.DisplayIndex = IsCompanyStop(stop) || IsPauseStop(stop) ? 0 : ++displayIndex;
            stop.AvisoStatus = IsManualStop(stop) ? stop.ManualAvisoStatus : IsOrderStop(stop)
                ? NormalizeAvisoStatus(_allOrders.FirstOrDefault(order =>
                    string.Equals(order.Id, stop.OrderId, StringComparison.OrdinalIgnoreCase))?.AvisoStatus)
                : string.Empty;
        }

        UpdateReturnToCompanyLegToggleState();
        ClearRouteStopEtaValues();

        OnPropertyChanged(nameof(RouteStops));
        UpdateRouteDistanceFromStops();
        UpdateDriveTimePlaceholderState();
        UpdateRouteSummary();
        RebuildPlannedTourRouteOverlays();
        if (requestRouteRebuild) RequestRouteGeometryRebuild(calculateRouteImmediately);
        UpdateStatus();
        RaiseCommandStates();
        NotifyRoutePanelVisibilityChanged();
    }

    private void ClearRouteStopEtaValues()
    {
        foreach (var stop in RouteStops)
        {
            stop.EtaText = string.Empty;
            stop.EtaRangeText = string.Empty;
            stop.IsReturnToCompanyLegVisible = stop.IsRouteEnd && _isReturnToCompanyLegVisible;
            stop.ClearNextLeg();
            stop.ClearPauseAfter();
            stop.ClearTrafficBufferAfter();
        }
    }

    private void UpdateReturnToCompanyLegToggleState()
    {
        foreach (var stop in RouteStops)
        {
            stop.IsReturnToCompanyLegVisible = stop.IsRouteEnd && _isReturnToCompanyLegVisible;
        }
    }

    private void UpdateRouteDistanceFromStops()
    {
        var distancePoints = RouteStops
            .Where(x => !IsPauseStop(x))
            .Where(x => !double.IsNaN(x.Latitude) && !double.IsNaN(x.Longitude))
            .ToList();
        RouteDistanceKm = _optimizationService.ComputeTotalDistanceKm(distancePoints, x => x.Latitude, x => x.Longitude);
    }

    private void UpdateDriveTimePlaceholderState()
    {
        if (!RouteStops.Any(IsOrderStop))
        {
            ClearDriveTimes();
            return;
        }

        RouteTimingSummary = "Fahrzeiten werden berechnet...";
        DriveTimesText = "Fahrzeiten werden berechnet...";
    }

    private void UpdateStatus()
    {
        var routeStopCount = RouteStops.Count(IsOrderStop);
        StatusText = $"Map orders: {MapOrders.Count} | Route stops: {routeStopCount} | Route distance: {RouteDistanceKm:0.##} km";
    }

    private void UpdateRouteSummary()
    {
        var totalWeightKg = ResolveDraftRouteOrderWeightKg();
        totalWeightKg += ResolveAdditionalMaterialWeightKg(_currentAdditionalMaterials);
        var summaryVehicleId = _currentRouteVehicleId;
        var summaryTrailerId = _currentRouteTrailerId;
        var summarySecondaryVehicleId = _currentRouteSecondaryVehicleId;
        var summarySecondaryTrailerId = _currentRouteSecondaryTrailerId;
        var summaryAdditionalVehicles = _currentRouteAdditionalVehicles;

        var hasRouteStops = RouteStops.Any(IsOrderStop);
        var selectedOverviewTour = !hasRouteStops && _activeTourId <= 0 && _selectedTourOverviewId > 0
            ? _savedTours.FirstOrDefault(tour => tour.Id == _selectedTourOverviewId)
            : null;
        OverviewLoadPlanPreview = selectedOverviewTour is null
            ? null
            : BuildLoadPlanPreview(selectedOverviewTour, useSavedStops: true);
        if (selectedOverviewTour is not null)
        {
            summaryVehicleId = (selectedOverviewTour.VehicleId ?? string.Empty).Trim();
            summaryTrailerId = (selectedOverviewTour.TrailerId ?? string.Empty).Trim();
            summarySecondaryVehicleId = (selectedOverviewTour.SecondaryVehicleId ?? string.Empty).Trim();
            summarySecondaryTrailerId = (selectedOverviewTour.SecondaryTrailerId ?? string.Empty).Trim();
            summaryAdditionalVehicles = selectedOverviewTour.AdditionalVehicles;
            totalWeightKg = ResolveSavedTourTotalWeightKg(selectedOverviewTour);
        }

        RouteTotalWeightText = $"Totalgewicht: {totalWeightKg} kg";

        var assignments = BuildVehicleAssignments(
            summaryVehicleId,
            summaryTrailerId,
            summarySecondaryVehicleId,
            summarySecondaryTrailerId, summaryAdditionalVehicles);
        var loadSummaryParts = new List<string>();
        for (var i = 0; i < assignments.Count; i++)
        {
            var assignment = assignments[i];
            var display = VehicleCombinationDisplayResolver.Resolve(_vehicleData, assignment.VehicleId, assignment.TrailerId);
            var prefix = assignments.Count > 1 ? $"Fahrzeug {i + 1}: " : string.Empty;
            var details = new List<string>();
            if (display.HasVehiclePayload)
            {
                details.Add($"Ladegewicht: {display.VehiclePayloadKg} kg");
            }

            if (display.TrailerLoadKg.HasValue)
            {
                details.Add($"Anhängelast: {display.TrailerLoadKg} kg");
            }

            if (details.Count > 0)
            {
                loadSummaryParts.Add($"{prefix}{string.Join(" | ", details)}");
            }
        }

        RouteLoadSummaryText = string.Join(Environment.NewLine, loadSummaryParts);
        var loadedTour = _savedTours.FirstOrDefault(tour => tour.Id == LoadedTourId);
        LoadedTourSummary = loadedTour is null ? null : new SavedTourOverviewItem(
            loadedTour.Id, RouteName, RouteDate, RouteStartTime, RouteStops.Count(IsOrderStop),
            string.Empty, string.Empty, string.Empty, string.Empty,
            string.Join(", ", (loadedTour.EmployeeIds ?? []).Select(ResolveEmployeeLabel)
                .Where(name => !string.IsNullOrWhiteSpace(name)).Select(ExtractEmployeeFirstName)
                .Distinct(StringComparer.OrdinalIgnoreCase)),
            totalWeightKg,
            assignments.Select(assignment => VehicleCombinationDisplayResolver.Resolve(
                    _vehicleData, assignment.VehicleId, assignment.TrailerId))
                .Sum(display => display.VehiclePayloadKg.GetValueOrDefault() + display.TrailerLoadKg.GetValueOrDefault()))
        {
            IsFull = loadedTour.IsFull,
            ShowFullBadge = false,
            FullDescription = TourFullWarning.Description(loadedTour),
            VehicleName = string.IsNullOrWhiteSpace(summaryVehicleId) ? "Nicht zugewiesen" :
                _vehicleData.Vehicles.FirstOrDefault(vehicle => string.Equals(vehicle.Id, summaryVehicleId, StringComparison.OrdinalIgnoreCase))?.Name ?? summaryVehicleId,
            TrailerName = string.IsNullOrWhiteSpace(summaryTrailerId) ? string.Empty :
                _vehicleData.Trailers.FirstOrDefault(trailer => string.Equals(trailer.Id, summaryTrailerId, StringComparison.OrdinalIgnoreCase))?.Name ?? summaryTrailerId,
            VehicleCombinationLines = BuildVehicleCombinationLines(assignments),
            LoadPlanPreview = BuildLoadPlanPreview(loadedTour)
        };
        RouteVisualRevision++;
    }

    private void ShowSavedTourGeometryImmediately(TourRecord tour)
    {
        _lastSuccessfulRouteSignature = tour.RouteGeometrySignature ?? string.Empty;
        _routeRebuildDebounceCts?.Cancel();
        Interlocked.Increment(ref _routeGeometryRevision);
        _routeGeometryPoints.Clear();
        _routeGeometryPoints.AddRange((tour.RouteGeometryPoints ?? [])
            .Where(point => point.Latitude is >= -90 and <= 90 && point.Longitude is >= -180 and <= 180)
            .Select(point => new GeoPoint(point.Latitude, point.Longitude)));
        _routeLegs.Clear();
        _routeTrafficSegments.Clear();
        _timedStops.Clear();
        var stops = tour.Stops.OrderBy(stop => stop.Order).ToList();
        var routedStops = RouteStops.Where(stop => !IsPauseStop(stop) && HasValidCoordinate(stop)).ToList();
        var legs = new List<OsrmRouteLeg>();
        for (var i = 1; i < routedStops.Count; i++)
        {
            var index = stops.FindIndex(stop => MatchesScheduleStop(routedStops[i], stop));
            if (index < 1) break;

            var key = stops[index - 1].Id + "|" + stops[index].Id;
            var from = routedStops[i - 1];
            var to = routedStops[i];
            var distance = ComputeDistanceKm(new GeoPoint(from.Latitude, from.Longitude), new GeoPoint(to.Latitude, to.Longitude));
            if (tour.TravelTimeProfileCache?.TryGetValue(key, out var profile) == true)
            {
                legs.Add(new OsrmRouteLeg(new RouteLegTravelTimeProfile(
                    profile.OptimisticMinutes, profile.RealisticMinutes, profile.PessimisticMinutes), profile.DistanceKm ?? distance));
            }
            else if (tour.TravelTimeCache?.TryGetValue(key, out var minutes) == true)
            {
                legs.Add(new OsrmRouteLeg(minutes, distance));
            }
            else
            {
                break;
            }
        }
        if (legs.Count == routedStops.Count - 1)
        {
            _routeLegs.AddRange(legs);
            _timedStops.AddRange(routedStops);
        }
        OnPropertyChanged(nameof(RouteGeometryPoints));
    }

    private void RebuildPlannedTourRouteOverlays()
    {
        _plannedTourRouteOverlays.Clear();
        if (IsAllPlannedToursVisible || (ShowTourOverviewPanel && _selectedTourOverviewId > 0))
        {
            foreach (var tour in _savedTours.Where(x =>
                         !x.IsArchived &&
                         x.Id != _activeTourId &&
                         (IsAllPlannedToursVisible || x.Id == _selectedTourOverviewId)))
            {
                var points = (tour.RouteGeometryPoints ?? [])
                    .Where(point => point.Latitude is >= -90 and <= 90 && point.Longitude is >= -180 and <= 180)
                    .Select(point => new GeoPoint(point.Latitude, point.Longitude))
                    .ToList();
                if (points.Count < 2)
                {
                    continue;
                }

                var assignments = BuildVehicleAssignments(
                    tour.VehicleId,
                    tour.TrailerId,
                    tour.SecondaryVehicleId,
                    tour.SecondaryTrailerId, tour.AdditionalVehicles);
                var totalWeightKg = ResolveSavedTourTotalWeightKg(tour);
                var colorHex = ResolvePlannedTourOverlayColorHex(tour.Id);
                var warningOutlineColorHex = HasRouteCapacityWarning(totalWeightKg, assignments)
                    ? "#DC2626"
                    : string.Empty;
                var label = BuildTourLookupLabel(tour);

                _plannedTourRouteOverlays.Add(new PlannedTourRouteOverlay(
                    tour.Id,
                    label,
                    colorHex,
                    warningOutlineColorHex,
                    points,
                    (tour.Stops ?? [])
                        .Where(IsManualTourStop)
                        .Select(TryMapStopToPoint)
                        .OfType<GeoPoint>()
                        .Where(p => p.Latitude is >= -90 and <= 90 && p.Longitude is >= -180 and <= 180)
                        .ToList()));
            }
        }

        PlannedTourOverlayRevision++;
    }

    private static GeoPoint? TryMapStopToPoint(TourStopRecord? stop)
    {
        if (stop is null)
        {
            return null;
        }

        var lat = stop.Lat;
        var lon = stop.Lon ?? stop.Lng;
        if (!lat.HasValue || !lon.HasValue || double.IsNaN(lat.Value) || double.IsNaN(lon.Value))
        {
            return null;
        }

        return new GeoPoint(lat.Value, lon.Value);
    }

    private static bool IsCompanyEndTourStop(TourStopRecord stop)
    {
        return string.Equals((stop.Id ?? string.Empty).Trim(), TourStopIdentity.CompanyEndStopId, StringComparison.OrdinalIgnoreCase) ||
               string.Equals((stop.Auftragsnummer ?? string.Empty).Trim(), TourStopIdentity.CompanyEndOrderNumber, StringComparison.OrdinalIgnoreCase);
    }

    private string ResolveRoutePolylineColorHex(int totalWeightKg, IReadOnlyList<(string VehicleId, string TrailerId)> assignments)
    {
        return HasRouteCapacityWarning(totalWeightKg, assignments)
            ? "#DC2626"
            : "#2563EB";
    }

    private bool HasRouteCapacityWarning(int totalWeightKg, IReadOnlyList<(string VehicleId, string TrailerId)> assignments)
    {
        var warning = TourCapacityWarningService.EvaluateFleet(_vehicleData, assignments, totalWeightKg);
        if (!warning.AllowedWeightKg.HasValue || warning.AllowedWeightKg.Value <= 0)
        {
            return false;
        }

        var remainingPercent = ((warning.AllowedWeightKg.Value - totalWeightKg) / (double)warning.AllowedWeightKg.Value) * 100d;
        return remainingPercent <= _mapRouteCapacityWarningThresholdPercent;
    }

    private string ResolvePlannedTourOverlayColorHex(int tourId)
    {
        if (!_mapUseDistinctPlannedTourColors)
        {
            return "#2563EB";
        }

        if (PlannedTourOverlayPalette.Length == 0)
        {
            return "#2563EB";
        }

        var index = Math.Abs(tourId) % PlannedTourOverlayPalette.Length;
        return PlannedTourOverlayPalette[index];
    }

    private int ResolveSavedTourTotalWeightKg(TourRecord tour)
    {
        var totalWeightKg = OrderDeliveryWeightService.ResolveTourOrderWeightKg(tour, _allOrders);

        return totalWeightKg + ResolveAdditionalMaterialWeightKg(tour.AdditionalMaterials);
    }

    private bool ConfirmAssignmentConflictWarning(IEnumerable<TourRecord> tours, int targetTourId)
    {
        var conflicts = _conflictService.FindSameDayAssignmentConflicts(tours)
            .Where(c => c.TourIdA == targetTourId || c.TourIdB == targetTourId)
            .ToList();
        if (conflicts.Count == 0)
        {
            return true;
        }

        if (!ConfirmEmployeeAssignmentConflictWarning(conflicts))
        {
            return false;
        }

        conflicts = conflicts
            .Where(c => !string.Equals((c.ResourceType ?? string.Empty).Trim(), "Mitarbeiter", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals((c.ResourceType ?? string.Empty).Trim(), "employee", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (conflicts.Count == 0)
        {
            return true;
        }

        var grouped = conflicts
            .Select(c => new
            {
                Group = GetAssignmentConflictGroupLabel(c),
                Text = BuildAssignmentConflictDisplayText(c)
            })
            .GroupBy(x => x.Group)
            .OrderBy(g => g.Key switch
            {
                "Fahrzeug" => 0,
                "Anhänger" => 1,
                "Mitarbeiter" => 2,
                _ => 3
            })
            .ToList();

        var lines = new List<string>();
        var shown = 0;
        const int maxEntries = 12;
        foreach (var group in grouped)
        {
            if (shown >= maxEntries)
            {
                break;
            }

            lines.Add($"{group.Key}:");
            foreach (var item in group.Select(x => x.Text).Distinct())
            {
                if (shown >= maxEntries)
                {
                    break;
                }

                lines.Add($"- {item}");
                shown++;
            }

            lines.Add(string.Empty);
        }

        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var totalDistinct = conflicts.Select(BuildAssignmentConflictDisplayText).Distinct().Count();
        var remaining = Math.Max(0, totalDistinct - shown);
        if (remaining > 0)
        {
            lines.Add($"... und {remaining} weitere Konflikte");
        }

        var listText = string.Join(Environment.NewLine, lines);
        var message =
            "Es wurden Doppelbelegungen am selben Tag erkannt:" + Environment.NewLine + Environment.NewLine +
            listText + Environment.NewLine + Environment.NewLine +
            "Trotzdem speichern?";

        return Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                   message,
                   "Konfliktwarnung",
                   MessageBoxButton.YesNo,
                   MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private bool ConfirmEmployeeAssignmentConflictWarning(IReadOnlyList<TourAssignmentConflict> conflicts)
    {
        var employeeConflicts = conflicts
            .Where(c => string.Equals((c.ResourceType ?? string.Empty).Trim(), "Mitarbeiter", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals((c.ResourceType ?? string.Empty).Trim(), "employee", StringComparison.OrdinalIgnoreCase))
            .Select(BuildAssignmentConflictDisplayText)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (employeeConflicts.Count == 0)
        {
            return true;
        }

        var message =
            "Mindestens ein ausgewählter Mitarbeiter ist am selben Tag bereits einer anderen Tour zugeordnet:" + Environment.NewLine + Environment.NewLine +
            string.Join(Environment.NewLine, employeeConflicts.Select(x => $"- {x}")) + Environment.NewLine + Environment.NewLine +
            "Trotzdem speichern?";

        return Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                   message,
                   "Mitarbeiter-Konflikt",
                   MessageBoxButton.YesNo,
                   MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private string BuildAssignmentConflictDisplayText(TourAssignmentConflict conflict)
    {
        var resourceType = (conflict.ResourceType ?? string.Empty).Trim().ToLowerInvariant();
        var resourceName = resourceType switch
        {
            "vehicle" or "fahrzeug" => ResolveVehicleLabel(conflict.ResourceId),
            "trailer" or "anhänger" or "anhaenger" => ResolveTrailerLabel(conflict.ResourceId),
            "employee" or "mitarbeiter" => ResolveEmployeeLabel(conflict.ResourceId),
            _ => conflict.ResourceId
        };
        if (string.IsNullOrWhiteSpace(resourceName))
        {
            resourceName = conflict.ResourceId;
        }

        var label = resourceType switch
        {
            "vehicle" or "fahrzeug" => "Fahrzeug",
            "trailer" or "anhänger" or "anhaenger" => "Anhänger",
            "employee" or "mitarbeiter" => "Mitarbeiter",
            _ => "Ressource"
        };

        var leftEndText = string.Equals(conflict.EndA.ToString("HH:mm"), (conflict.PessimisticEndA ?? conflict.EndA).ToString("HH:mm"), StringComparison.Ordinal)
            ? conflict.EndA.ToString("HH:mm")
            : $"{conflict.EndA:HH:mm} bis {(conflict.PessimisticEndA ?? conflict.EndA):HH:mm}";
        var rightEndText = string.Equals(conflict.EndB.ToString("HH:mm"), (conflict.PessimisticEndB ?? conflict.EndB).ToString("HH:mm"), StringComparison.Ordinal)
            ? conflict.EndB.ToString("HH:mm")
            : $"{conflict.EndB:HH:mm} bis {(conflict.PessimisticEndB ?? conflict.EndB):HH:mm}";
        return $"{label}: {resourceName} (Tour {conflict.TourIdA}: {conflict.StartA:HH:mm}-{leftEndText} / Tour {conflict.TourIdB}: {conflict.StartB:HH:mm}-{rightEndText}, {conflict.StartA:dd.MM.yyyy})";
    }

    private static string GetAssignmentConflictGroupLabel(TourAssignmentConflict conflict)
    {
        var resourceType = (conflict.ResourceType ?? string.Empty).Trim().ToLowerInvariant();
        return resourceType switch
        {
            "vehicle" or "fahrzeug" => "Fahrzeug",
            "trailer" or "anhänger" or "anhaenger" => "Anhänger",
            "employee" or "mitarbeiter" => "Mitarbeiter",
            _ => "Andere"
        };
    }

    private string ResolveEmployeeLabel(string? employeeId)
    {
        var id = (employeeId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(id))
        {
            return string.Empty;
        }

        return _employeeLabelsById.TryGetValue(id, out var label) ? label : id;
    }

    private static string ExtractEmployeeFirstName(string label)
    {
        var parts = (label ?? string.Empty)
            .Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? string.Empty : parts[0];
    }

    private static bool ConfirmMissingPauseWarning(TourRecord tour)
    {
        if (tour.Stops.Any(stop => TourStopIdentity.IsPauseStop(stop) && stop.ServiceMinutes > 0))
        {
            return true;
        }

        return Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            "In dieser Tour ist keine Pause eingeplant.\n\nMöchtest du die Tour trotzdem speichern?\nMit Nein kehrst du zur Planung zurück und kannst eine Pause einfügen.",
            "Keine Pause eingeplant",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private bool ConfirmCapacityWarning(string? vehicleId, string? trailerId, string? secondaryVehicleId, string? secondaryTrailerId, IReadOnlyList<TourAdditionalMaterial>? additionalMaterials = null, IReadOnlyList<TourVehicleAssignment>? additionalVehicles = null)
    {
        var totalWeightKg = ResolveDraftRouteOrderWeightKg();
        totalWeightKg += ResolveAdditionalMaterialWeightKg(additionalMaterials ?? _currentAdditionalMaterials);
        var assignments = BuildVehicleAssignments(vehicleId, trailerId, secondaryVehicleId, secondaryTrailerId, additionalVehicles);
        var warning = TourCapacityWarningService.EvaluateFleet(_vehicleData, assignments, totalWeightKg);
        if (!warning.IsOverCapacity)
        {
            return true;
        }

        return Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                   warning.BuildWarningMessage(),
                   "Kapazitätswarnung",
                   MessageBoxButton.YesNo,
                   MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private static List<(string VehicleId, string TrailerId)> BuildVehicleAssignments(
        string? vehicleId,
        string? trailerId,
        string? secondaryVehicleId,
        string? secondaryTrailerId, IReadOnlyList<TourVehicleAssignment>? additionalVehicles = null)
    {
        var items = new List<(string VehicleId, string TrailerId)>
        {
            ((vehicleId ?? string.Empty).Trim(), (trailerId ?? string.Empty).Trim()),
            ((secondaryVehicleId ?? string.Empty).Trim(), (secondaryTrailerId ?? string.Empty).Trim())
        };

        return items.Concat((additionalVehicles ?? []).Select(x => (VehicleId: x.VehicleId, TrailerId: x.TrailerId ?? string.Empty)))
            .Where(x => !string.IsNullOrWhiteSpace(x.VehicleId) || !string.IsNullOrWhiteSpace(x.TrailerId))
            .GroupBy(x => $"{x.VehicleId}|{x.TrailerId}", StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
    }

    private IReadOnlyList<string> BuildVehicleCombinationLines(IEnumerable<(string VehicleId, string TrailerId)> assignments)
    {
        return assignments.Select(assignment =>
        {
            var vehicle = _vehicleData.Vehicles.FirstOrDefault(item =>
                string.Equals(item.Id, assignment.VehicleId, StringComparison.OrdinalIgnoreCase));
            var trailer = _vehicleData.Trailers.FirstOrDefault(item =>
                string.Equals(item.Id, assignment.TrailerId, StringComparison.OrdinalIgnoreCase));
            return SavedTourOverviewItem.FormatVehicleCombination(
                vehicle?.Name ?? assignment.VehicleId, trailer?.Name ?? assignment.TrailerId);
        }).DefaultIfEmpty("Nicht zugewiesen").ToList();
    }

    private static int ResolveAdditionalMaterialWeightKg(IEnumerable<TourAdditionalMaterial>? materials) =>
        (int)Math.Ceiling((materials ?? []).Sum(x => Math.Max(0, x.WeightKg)));

    private static List<TourAdditionalMaterial> CloneAdditionalMaterials(IEnumerable<TourAdditionalMaterial>? materials) =>
        (materials ?? []).Select(x => new TourAdditionalMaterial
        {
            GroupId = (x.GroupId ?? string.Empty).Trim(),
            GroupName = (x.GroupName ?? string.Empty).Trim(),
            WeightKg = Math.Max(0, x.WeightKg),
            RequiresLoadingSpace = x.RequiresLoadingSpace || (x.Items ?? []).Any(i => i.RequiresLoadingSpace),
            WidthMm = ResolveAdditionalMaterialGroupWidth(x),
            DepthMm = ResolveAdditionalMaterialGroupDepth(x),
            HeightMm = ResolveAdditionalMaterialGroupHeight(x),
            Items = (x.Items ?? []).Select(i => new AdditionalMaterialItem
            {
                Id = string.IsNullOrWhiteSpace(i.Id) ? Guid.NewGuid().ToString("N") : i.Id,
                Name = (i.Name ?? string.Empty).Trim(),
                Quantity = Math.Max(1, i.Quantity), WeightKg = Math.Max(0, i.WeightKg),
                RequiresLoadingSpace = i.RequiresLoadingSpace,
                WidthMm = Math.Max(0, i.WidthMm), DepthMm = Math.Max(0, i.DepthMm), HeightMm = Math.Max(0, i.HeightMm)
            }).ToList()
        }).ToList();

    private static int ResolveAdditionalMaterialGroupWidth(TourAdditionalMaterial group) =>
        group.WidthMm > 0 ? group.WidthMm : (group.Items ?? []).Select(item => Math.Max(0, item.WidthMm)).DefaultIfEmpty().Max();

    private static int ResolveAdditionalMaterialGroupDepth(TourAdditionalMaterial group) =>
        group.DepthMm > 0 ? group.DepthMm : (group.Items ?? []).Sum(item => Math.Max(0, item.DepthMm) * Math.Max(1, item.Quantity));

    private static int ResolveAdditionalMaterialGroupHeight(TourAdditionalMaterial group) =>
        group.HeightMm > 0 ? group.HeightMm : (group.Items ?? []).Select(item => Math.Max(0, item.HeightMm)).DefaultIfEmpty().Max();

    private async Task<string?> BuildAvailabilityErrorAsync(
        string routeDate,
        string? routeTime,
        string? vehicleId,
        string? trailerId,
        string? secondaryVehicleId,
        string? secondaryTrailerId,
        IReadOnlyList<string> employeeIds, IReadOnlyList<TourVehicleAssignment>? additionalVehicles = null)
    {
        var date = ResourceAvailabilityService.ParseDate(routeDate);
        if (!date.HasValue)
        {
            return null;
        }

        var employeesTask = _employeeRepository.LoadAsync();
        var vehiclesTask = _vehicleRepository.LoadAsync();
        await Task.WhenAll(employeesTask, vehiclesTask);

        var employees = await employeesTask;
        var vehicleData = await vehiclesTask;
        var blocked = new List<string>();

        var normalizedEmployeeIds = (employeeIds ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var employee in employees.Where(x => normalizedEmployeeIds.Contains(x.Id, StringComparer.OrdinalIgnoreCase)))
        {
            if (ResourceAvailabilityService.IsUnavailableAt(employee.UnavailabilityPeriods, date.Value, routeTime))
            {
                blocked.Add($"Mitarbeiter: {employee.DisplayName}");
            }
        }

        foreach (var assignment in BuildVehicleAssignments(vehicleId, trailerId, secondaryVehicleId, secondaryTrailerId, additionalVehicles))
        {
            var vehicle = vehicleData.Vehicles.FirstOrDefault(x => string.Equals(x.Id, assignment.VehicleId, StringComparison.OrdinalIgnoreCase));
            if (vehicle is not null && ResourceAvailabilityService.IsUnavailableAt(vehicle.UnavailabilityPeriods, date.Value, routeTime))
            {
                blocked.Add($"Fahrzeug: {vehicle.Name}");
            }

            var trailer = vehicleData.Trailers.FirstOrDefault(x => string.Equals(x.Id, assignment.TrailerId, StringComparison.OrdinalIgnoreCase));
            if (trailer is not null && ResourceAvailabilityService.IsUnavailableAt(trailer.UnavailabilityPeriods, date.Value, routeTime))
            {
                blocked.Add($"Anhänger: {trailer.Name}");
            }
        }

        if (blocked.Count == 0)
        {
            return null;
        }

        return $"Für {routeDate} sind folgende Ressourcen nicht verfügbar:{Environment.NewLine}{string.Join(Environment.NewLine, blocked.Distinct(StringComparer.OrdinalIgnoreCase))}";
    }

    private string? BuildVehicleTrailerLinesForExport(
        string? primaryVehicleId,
        string? primaryTrailerId,
        string? secondaryVehicleId,
        string? secondaryTrailerId)
    {
        var lines = BuildVehicleAssignments(primaryVehicleId, primaryTrailerId, secondaryVehicleId, secondaryTrailerId)
            .Select(x =>
            {
                var vehicleLabel = ResolveVehicleLabel(x.VehicleId);
                var trailerLabel = ResolveTrailerLabel(x.TrailerId);
                var vehicleText = string.IsNullOrWhiteSpace(vehicleLabel) ? "-" : vehicleLabel;
                return string.IsNullOrWhiteSpace(trailerLabel)
                    ? vehicleText
                    : $"{vehicleText} + {trailerLabel}";
            })
            .ToList();

        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    private int ResolveDraftRouteOrderWeightKg()
    {
        var stops = RouteStops.Where(IsOrderStop).Select(s => new TourStopRecord
        {
            Auftragsnummer = s.OrderId, DeliveryId = s.DeliveryId
        }).ToList();
        return stops.Count == 0 ? 0 : OrderDeliveryWeightService.ResolveTourOrderWeightKg(
            new TourRecord { Id = ResolveCurrentTourId(), Stops = stops }, _allOrders);
    }

    private string ResolveDeliveryTypeText(string? orderId)
    {
        var normalizedOrderId = (orderId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedOrderId))
        {
            return string.Empty;
        }

        var order = _allOrders.FirstOrDefault(x => string.Equals(x.Id, normalizedOrderId, StringComparison.OrdinalIgnoreCase));
        return order is null
            ? string.Empty
            : NormalizeDeliveryType(order.DeliveryType);
    }

    private IReadOnlyList<string> GetSingleEmployeeWarningDeliveryTypesForRouteStops(IEnumerable<string?> orderIds)
    {
        var normalizedOrderIds = (orderIds ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (normalizedOrderIds.Count == 0)
        {
            return [];
        }

        var presentDeliveryTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var order in _allOrders.Where(x => normalizedOrderIds.Contains(x.Id)))
        {
            var deliveryType = NormalizeDeliveryType(order.DeliveryType);
            if (TourStaffingWarningService.IsDistributionDeliveryType(deliveryType))
            {
                presentDeliveryTypes.Add(deliveryType);
            }
        }

        return presentDeliveryTypes
            .OrderBy(x => string.Equals(x, DeliveryMethodExtensions.MitVerteilung, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToList();
    }

    private bool ConfirmSingleEmployeeDeliveryWarning(
        IReadOnlyList<string> employeeIds,
        IEnumerable<string?> orderIds)
    {
        var deliveryTypes = GetSingleEmployeeWarningDeliveryTypesForRouteStops(orderIds);
        if (!TourStaffingWarningService.TryBuildSingleEmployeeWarning(employeeIds, deliveryTypes, out var warning))
        {
            return true;
        }

        return Tourenplaner.CSharp.App.Services.AppMessageBox.ShowConfirmation(
                   System.Windows.Application.Current?.MainWindow,
                   warning,
                   TourStaffingWarningService.ConfirmationTitle,
                   TourStaffingWarningService.ConfirmationCancelText,
                   TourStaffingWarningService.ConfirmationAcceptText,
                   MessageBoxImage.Warning,
                   requireExplicitPrimaryConfirmation: true) == MessageBoxResult.Yes;
    }

    private void RaiseCommandStates()
    {
        RaiseCanExecuteChangedIfSupported(RecalculateScheduleCommand);
        RaiseCanExecuteChangedIfSupported(AddToRouteCommand);
        RaiseCanExecuteChangedIfSupported(CenterSelectedOrderCommand);
        RaiseCanExecuteChangedIfSupported(AddToNewTourCommand);
        RaiseCanExecuteChangedIfSupported(AddSelectedOrdersToRouteCommand);
        RaiseCanExecuteChangedIfSupported(RemoveOrderFromTourCommand);
        RaiseCanExecuteChangedIfSupported(RemoveSelectedOrdersFromTourCommand);
        RaiseCanExecuteChangedIfSupported(ClearSelectedOrdersCommand);
        RaiseCanExecuteChangedIfSupported(RemoveFromRouteCommand);
        RaiseCanExecuteChangedIfSupported(MoveStopUpCommand);
        RaiseCanExecuteChangedIfSupported(MoveStopDownCommand);
        RaiseCanExecuteChangedIfSupported(OptimizeRouteCommand);
        RaiseCanExecuteChangedIfSupported(OpenCreateTourDialogCommand);
        RaiseCanExecuteChangedIfSupported(EditSelectedTourCommand);
        RaiseCanExecuteChangedIfSupported(OpenLoadPlanCommand);
        RaiseCanExecuteChangedIfSupported(EditSelectedTourOverviewCommand);
        RaiseCanExecuteChangedIfSupported(StartSelectedTourEditingCommand);
        RaiseCanExecuteChangedIfSupported(ArchiveSelectedTourCommand);
        RaiseCanExecuteChangedIfSupported(ExportRouteCommand);
        RaiseCanExecuteChangedIfSupported(SaveRouteAsTourCommand);
        RaiseCanExecuteChangedIfSupported(SaveCurrentTourCommand);
        OnPropertyChanged(nameof(CurrentTourPrimaryActionText));
        OnPropertyChanged(nameof(CurrentTourPrimaryActionToolTip));
        OnPropertyChanged(nameof(CurrentTourPrimaryActionAccessibleName));
        OnPropertyChanged(nameof(CurrentLoadPlanNeedsReview));
        RaiseCanExecuteChangedIfSupported(SendCurrentTourToWebfleetCommand);
        RaiseCanExecuteChangedIfSupported(OpenSelectedTourOverviewCommand);
        RaiseCanExecuteChangedIfSupported(ClearRouteCommand);
        RaiseCanExecuteChangedIfSupported(LeaveSelectedTourCommand);
        RaiseCanExecuteChangedIfSupported(PreviousTourCommand);
        RaiseCanExecuteChangedIfSupported(NextTourCommand);
        RaiseCanExecuteChangedIfSupported(DeleteSelectedTourCommand);
        RaiseCanExecuteChangedIfSupported(CloseDetailsCommand);
        RaiseCanExecuteChangedIfSupported(ArchiveSelectedDeliveryCommand);
        RaiseCanExecuteChangedIfSupported(SendEmailCommand);
        RaiseCanExecuteChangedIfSupported(EditOrderCommand);
        RaiseCanExecuteChangedIfSupported(ShowSelectedOrderTourCommand);
        OnPropertyChanged(nameof(CurrentStopViewTourName));
    }

    private static void RaiseCanExecuteChangedIfSupported(ICommand command)
    {
        switch (command)
        {
            case DelegateCommand sync:
                sync.RaiseCanExecuteChanged();
                break;
            case AsyncCommand async:
                async.RaiseCanExecuteChanged();
                break;
        }
    }

    private int ResolveCurrentTourId()
    {
        if (_activeTourId > 0) return _activeTourId;
        var selectedTourId = SelectedSavedTour?.TourId ?? 0;
        if (selectedTourId > 0)
        {
            return selectedTourId;
        }

        if (_selectedTourOverviewId > 0)
        {
            return _selectedTourOverviewId;
        }

        return _activeTourId > 0 ? _activeTourId : 0;
    }

    private bool CanEditOrLeaveSelectedTour()
    {
        return ResolveCurrentTourId() > 0;
    }

    private bool CanOpenLoadPlan() => ResolveCurrentTourId() > 0 && RouteStops.Any(IsOrderStop);

    public bool CurrentLoadPlanNeedsReview
    {
        get
        {
            var tour = _savedTours.FirstOrDefault(candidate => candidate.Id == ResolveCurrentTourId());
            if (tour is null || ((tour.LoadPlanPlacements?.Count ?? 0) == 0 &&
                                 (tour.LoadPlanPackages?.Count ?? 0) == 0 &&
                                 string.IsNullOrWhiteSpace(tour.LoadPlanSourceSignature))) return false;
            if (string.IsNullOrWhiteSpace(tour.LoadPlanSourceSignature)) return true;
            var orders = BuildCurrentLoadPlanOrders();
            var areas = BuildCurrentLoadPlanAreas(tour);
            var packages = BuildEffectiveLoadPlanPackages(tour, orders);
            return !string.Equals(tour.LoadPlanSourceSignature,
                BuildLoadPlanSourceSignature(tour, orders, areas, packages), StringComparison.OrdinalIgnoreCase);
        }
    }

    private List<LoadPlanOrderItem> BuildCurrentLoadPlanOrders() => RouteStops
        .Where(IsOrderStop)
        .Select((stop, index) => BuildLoadPlanOrder(stop, BuildLoadPlanStopLetter(index)))
        .Where(order => order is not null).Cast<LoadPlanOrderItem>().ToList();

    private List<LoadPlanAreaItem> BuildCurrentLoadPlanAreas(TourRecord tour) =>
        BuildVehicleAssignments(tour.VehicleId, tour.TrailerId, tour.SecondaryVehicleId, tour.SecondaryTrailerId, tour.AdditionalVehicles)
            .SelectMany((assignment, index) => BuildLoadPlanAreas(assignment.VehicleId, assignment.TrailerId, index + 1))
            .ToList();

    private LoadPlanPreview? _overviewLoadPlanPreview;
    public LoadPlanPreview? OverviewLoadPlanPreview
    {
        get => _overviewLoadPlanPreview;
        private set => SetProperty(ref _overviewLoadPlanPreview, value);
    }

    private LoadPlanPreview BuildLoadPlanPreview(TourRecord tour, bool useSavedStops = false)
    {
        var orders = useSavedStops
            ? tour.Stops.Where(stop => !IsCompanyTourStop(stop) && !IsPauseTourStop(stop))
                .OrderBy(stop => stop.Order)
                .Select((stop, index) => BuildLoadPlanOrder(new RouteStopItem
                {
                    OrderId = ExtractTourStopOrderId(stop),
                    DeliveryId = stop.DeliveryId ?? string.Empty,
                    Customer = stop.Name,
                    Address = stop.Address
                }, BuildLoadPlanStopLetter(index)))
                .OfType<LoadPlanOrderItem>().ToList()
            : BuildCurrentLoadPlanOrders();
        var packages = BuildEffectiveLoadPlanPackages(tour, orders);
        LoadPlanWindow.LoadPackages(orders, packages);
        var areas = BuildCurrentLoadPlanAreas(tour);
        var placementItems = LoadPlanWindow.EnumeratePlacementItems(orders, BuildLoadPlanAdditionalMaterials(tour)).ToList();
        var preview = LoadPlanPreviewDrawing.Create(
            areas, placementItems,
            LoadPlanSurfaceControl.RevalidatePackagePlacements(GetCurrentLoadPlanPlacements(tour, packages), placementItems, areas));
        return (tour.AdditionalMaterials ?? []).Any(group => group.RequiresLoadingSpace &&
            (ResolveAdditionalMaterialGroupWidth(group) <= 0 || ResolveAdditionalMaterialGroupDepth(group) <= 0))
            ? preview with { IsIncomplete = true }
            : preview;
    }

    private List<TourLoadPlanPackage> BuildEffectiveLoadPlanPackages(TourRecord tour, IReadOnlyList<LoadPlanOrderItem> orders)
    {
        var excludedProductIds = orders.SelectMany(order => order.Products)
            .Where(product => product.RequiresNoVehicleSpace)
            .Select(product => product.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var packages = CloneLoadPlanPackages(tour.LoadPlanPackages)
            .Where(package => !package.Id.StartsWith("order-package:", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var package in packages)
            package.ProductIds.RemoveAll(excludedProductIds.Contains);
        packages.RemoveAll(package => package.ProductIds.Count == 0);
        foreach (var loadOrder in orders)
        {
            var sourceOrder = _allOrders.FirstOrDefault(order => string.Equals(order.Id, loadOrder.OrderId, StringComparison.OrdinalIgnoreCase));
            foreach (var package in sourceOrder?.Packages ?? [])
            {
                var packageId = $"order-package:{package.Id}";
                var positions = (package.ProductPositionIds ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var productIds = loadOrder.Products.Where(product => !product.RequiresNoVehicleSpace &&
                    positions.Contains(product.SourceProductPositionId))
                    .Select(product => product.Id).ToList();
                if (!ContainsCompletePackagePositions(sourceOrder!, loadOrder.Products.Where(product =>
                    productIds.Contains(product.Id, StringComparer.OrdinalIgnoreCase)), positions)) continue;
                var existing = packages.FirstOrDefault(candidate => string.Equals(candidate.Id, packageId, StringComparison.OrdinalIgnoreCase));
                if (existing is null)
                {
                    existing = new TourLoadPlanPackage { Id = packageId };
                    packages.Add(existing);
                }
                existing.OrderId = loadOrder.LoadPlanKey;
                existing.Name = package.Name;
                existing.PackageType = package.PackageType;
                existing.WidthMm = package.WidthMm;
                existing.DepthMm = package.DepthMm;
                existing.HeightMm = package.HeightMm;
                existing.WeightKg = package.WeightKg;
                existing.ProductIds = productIds;
            }
        }
        return packages.OrderByDescending(package => package.Id.StartsWith("order-package:", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static string BuildLoadPlanSourceSignature(TourRecord tour, IEnumerable<LoadPlanOrderItem> orders,
        IEnumerable<LoadPlanAreaItem> areas, IEnumerable<TourLoadPlanPackage> packages)
    {
        var value = new StringBuilder()
            .Append(tour.VehicleId).Append('|').Append(tour.TrailerId).Append('|')
            .Append(tour.SecondaryVehicleId).Append('|').Append(tour.SecondaryTrailerId).AppendLine();
        foreach (var assignment in tour.AdditionalVehicles)
            value.Append(assignment.VehicleId).Append('|').Append(assignment.TrailerId).AppendLine();
        foreach (var area in areas.OrderBy(area => area.Id, StringComparer.OrdinalIgnoreCase))
            value.Append(area.Id).Append('|').Append(area.LengthCm).Append('|').Append(area.WidthCm).Append('|').Append(area.HeightCm).Append('|').Append(area.MaxPayloadKg).AppendLine();
        foreach (var product in orders.SelectMany(order => order.Products).OrderBy(product => product.Id, StringComparer.OrdinalIgnoreCase))
            value.Append(product.Id).Append('|').Append(product.Name).Append('|')
                .Append(product.DimensionsMm.Width).Append('|').Append(product.DimensionsMm.Depth).Append('|').Append(product.DimensionsMm.Height).Append('|')
                .Append(product.WeightKg.ToString("R", CultureInfo.InvariantCulture))
                .Append(product.RequiresNoVehicleSpace ? "|no-loading-space" : string.Empty).AppendLine();
        foreach (var group in (tour.AdditionalMaterials ?? []).OrderBy(group => group.GroupId, StringComparer.OrdinalIgnoreCase))
        {
            value.Append("material-group|").Append(group.GroupId).Append('|').Append(group.GroupName).Append('|')
                .Append(group.RequiresLoadingSpace).Append('|').Append(ResolveAdditionalMaterialGroupWidth(group)).Append('|')
                .Append(ResolveAdditionalMaterialGroupDepth(group)).Append('|').Append(ResolveAdditionalMaterialGroupHeight(group)).Append('|')
                .Append(group.WeightKg.ToString("R", CultureInfo.InvariantCulture)).AppendLine();
            foreach (var item in (group.Items ?? []).OrderBy(item => item.Id, StringComparer.OrdinalIgnoreCase))
                value.Append("material-item|").Append(item.Id).Append('|').Append(item.Name).Append('|')
                    .Append(Math.Max(1, item.Quantity)).Append('|')
                    .Append(item.WeightKg.ToString("R", CultureInfo.InvariantCulture)).AppendLine();
        }
        foreach (var package in packages.OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase))
        {
            value.Append(package.Id).Append('|').Append(package.OrderId).Append('|').Append(package.Name).Append('|').Append(package.PackageType).Append('|')
                .Append(package.WidthMm).Append('|').Append(package.DepthMm).Append('|').Append(package.HeightMm).Append('|')
                .Append(package.WeightKg?.ToString("R", CultureInfo.InvariantCulture)).Append('|');
            foreach (var id in (package.ProductIds ?? []).OrderBy(id => id, StringComparer.OrdinalIgnoreCase)) value.Append(id).Append(',');
            value.AppendLine();
        }
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value.ToString())));
    }

    private async Task OpenLoadPlanAsync()
    {
        if (!CanOpenLoadPlan())
        {
            return;
        }

        var orders = BuildCurrentLoadPlanOrders();

        var tour = _savedTours.FirstOrDefault(candidate => candidate.Id == ResolveCurrentTourId());
        var loadingAreas = tour is null ? [] : BuildCurrentLoadPlanAreas(tour);
        var loadPlanPackages = tour is null ? [] : BuildEffectiveLoadPlanPackages(tour, orders);
        var packageSnapshots = _allOrders.ToDictionary(order => order.Id,
            order => JsonSerializer.Serialize(order.Packages), StringComparer.OrdinalIgnoreCase);
        var additionalMaterials = tour is null ? [] : BuildLoadPlanAdditionalMaterials(tour);

        var dialog = new LoadPlanWindow(
            string.IsNullOrWhiteSpace(RouteName) ? $"Tour {ResolveCurrentTourId()}" : RouteName.Trim(),
            orders,
            additionalMaterials,
            loadingAreas,
            loadPlanPackages,
            GetCurrentLoadPlanPlacements(tour, loadPlanPackages),
            EditLoadPlanProductAsync,
            _additionalMaterialGroups,
            tour?.AdditionalMaterials ?? [],
            ManageAdditionalMaterialGroupsFromLoadPlanAsync)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };

        if (dialog.ShowDialog() != true || tour is null) return;

        try
        {
            List<TourRecord>? fallbackSnapshot = null;
            TourRecord? current;
            if (_tourMutationStore is not null)
            {
                current = await _tourMutationStore.GetByIdAsync(tour.Id);
            }
            else
            {
                fallbackSnapshot = (await _tourRepository.LoadAsync()).ToList();
                current = fallbackSnapshot.FirstOrDefault(candidate => candidate.Id == tour.Id);
            }
            if (current is null)
            {
                ToastNotificationService.ShowInfo("Die Tour wurde zwischenzeitlich gelöscht.");
                return;
            }

            EnsureTourEditVersionIsCurrent(current);
            if (!string.Equals(tour.ConcurrencyToken, current.ConcurrencyToken, StringComparison.Ordinal))
                throw new InvalidOperationException("Die Tour wurde zwischenzeitlich geändert. Bitte den Ladeplan erneut öffnen.");

            var currentOrders = (await _orderRepository.GetAllAsync()).ToList();
            var changedOrders = SynchronizeLoadPlanPackages(currentOrders, orders, loadPlanPackages,
                dialog.SavedPackages, packageSnapshots, out var placementIds);

            current.LoadPlanPlacements = dialog.SavedPlacements.Select(item => new TourLoadPlanPlacement
            {
                ProductId = placementIds.GetValueOrDefault(item.ProductId, item.ProductId),
                LoadingAreaId = item.LoadingAreaId,
                Xcm = item.Xcm,
                Ycm = item.Ycm,
                IsRotated = item.IsRotated
            }).ToList();
            current.LoadPlanPackages = dialog.SavedPackages.Select(item => new TourLoadPlanPackage
            {
                Id = placementIds.GetValueOrDefault(item.Id, item.Id),
                OrderId = item.OrderId,
                Name = item.Name,
                PackageType = item.PackageType,
                WidthMm = item.WidthMm,
                DepthMm = item.DepthMm,
                HeightMm = item.HeightMm,
                WeightKg = item.WeightKg,
                ProductIds = item.ProductIds.ToList()
            }).ToList();
            current.AdditionalMaterials = CloneAdditionalMaterials(dialog.SavedAdditionalMaterials);
            current.LoadPlanSourceSignature = BuildLoadPlanSourceSignature(current, orders, loadingAreas, current.LoadPlanPackages);
            current.LoadPlanSavedAtUtc = DateTimeOffset.UtcNow;
            if (fallbackSnapshot is not null)
            {
                var index = fallbackSnapshot.FindIndex(candidate => candidate.Id == current.Id);
                if (index >= 0) fallbackSnapshot[index] = current;
            }
            // Keep the active editor on the version produced by its own
            // load-plan write, so its next save is not treated as foreign.
            if (changedOrders.Count > 0)
            {
                if (_tourOrderTransactionStore is null && fallbackSnapshot is null)
                {
                    fallbackSnapshot = (await _tourRepository.LoadAsync()).ToList();
                    var index = fallbackSnapshot.FindIndex(candidate => candidate.Id == current.Id);
                    if (index < 0 || fallbackSnapshot[index].ConcurrencyToken != current.ConcurrencyToken)
                        throw new InvalidOperationException("Die Tour wurde zwischenzeitlich geändert.");
                    fallbackSnapshot[index] = current;
                }
                await SaveToursAndOrdersAsync(_tourOrderTransactionStore is null ? fallbackSnapshot! : [current],
                    _tourOrderTransactionStore is null ? currentOrders : changedOrders);
                foreach (var changed in changedOrders)
                {
                    ReplaceCommittedOrder(changed);
                    PublishOrderChange(changed.Id, changed.Id);
                }
                RaiseDetailProductCollectionsChanged();
                OnPropertyChanged(nameof(DetailOrderPackageItems));
            }
            else
                await SaveTourRecordAsync(current, fallbackSnapshot ?? []);

            var localIndex = _savedTours.FindIndex(candidate => candidate.Id == current.Id);
            if (localIndex >= 0) _savedTours[localIndex] = current;
            UpdateRouteSummary();
            OnPropertyChanged(nameof(CurrentLoadPlanNeedsReview));
            _dataSyncService.PublishTours(_instanceId, current.Id.ToString(CultureInfo.InvariantCulture),
                current.Id.ToString(CultureInfo.InvariantCulture));
            ToastNotificationService.ShowInfo("Ladeplan gespeichert.");
        }
        catch (Exception ex)
        {
            ToastNotificationService.ShowInfo($"Ladeplan konnte nicht gespeichert werden: {ex.Message}");
        }
    }

    internal static List<TourLoadPlanPlacement> GetCurrentLoadPlanPlacements(TourRecord? tour,
        IReadOnlyList<TourLoadPlanPackage> effectivePackages)
    {
        var changedPackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removedPackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var saved in tour?.LoadPlanPackages ?? [])
        {
            var current = effectivePackages.FirstOrDefault(package =>
                string.Equals(package.Id, saved.Id, StringComparison.OrdinalIgnoreCase));
            if (current is null)
            {
                removedPackageIds.Add(saved.Id);
                continue;
            }
            if (saved.WidthMm != current.WidthMm || saved.DepthMm != current.DepthMm ||
                saved.HeightMm != current.HeightMm || saved.WeightKg != current.WeightKg ||
                !new HashSet<string>(saved.ProductIds ?? [], StringComparer.OrdinalIgnoreCase)
                    .SetEquals(current.ProductIds))
                changedPackageIds.Add(saved.Id);
        }
        return (tour?.LoadPlanPlacements ?? [])
            .Where(placement => !removedPackageIds.Contains(placement.ProductId))
            .OrderBy(placement => changedPackageIds.Contains(placement.ProductId)).ToList();
    }

    internal static List<Order> SynchronizeLoadPlanPackages(IReadOnlyList<Order> currentOrders,
        IReadOnlyList<LoadPlanOrderItem> loadOrders, IReadOnlyList<TourLoadPlanPackage> before,
        IReadOnlyList<TourLoadPlanPackage> after, IReadOnlyDictionary<string, string> snapshots,
        out Dictionary<string, string> placementIds)
    {
        const string prefix = "order-package:";
        placementIds = new(StringComparer.OrdinalIgnoreCase);
        var changed = new List<Order>();
        foreach (var group in loadOrders.GroupBy(x => x.OrderId, StringComparer.OrdinalIgnoreCase))
        {
            var keys = group.Select(x => x.LoadPlanKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var visibleIds = before.Where(x => keys.Contains(x.OrderId) && x.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Id[prefix.Length..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var saved = after.Where(x => keys.Contains(x.OrderId)).ToList();
            if (visibleIds.Count == 0 && saved.Count == 0) continue;
            var order = currentOrders.FirstOrDefault(x => string.Equals(x.Id, group.Key, StringComparison.OrdinalIgnoreCase));
            if (order is null || !snapshots.TryGetValue(group.Key, out var snapshot) ||
                snapshot != JsonSerializer.Serialize(order.Packages))
                throw new InvalidOperationException($"Die Packstücke von Auftrag {group.Key} wurden zwischenzeitlich geändert.");
            var updated = (order.Packages ?? []).Where(x => !visibleIds.Contains(x.Id)).ToList();
            foreach (var item in saved)
            {
                var loadOrder = group.Single(x => string.Equals(x.LoadPlanKey, item.OrderId, StringComparison.OrdinalIgnoreCase));
                var members = loadOrder.Products.Where(x => item.ProductIds.Contains(x.Id, StringComparer.OrdinalIgnoreCase)).ToList();
                var positions = members.Select(x => x.SourceProductPositionId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (members.Count != item.ProductIds.Count || !ContainsCompletePackagePositions(order, members, positions) ||
                    updated.Any(x => x.ProductPositionIds.Any(positions.Contains)))
                    throw new InvalidOperationException($"Packstück «{item.Name}» muss vollständige, unverpackte Produktpositionen derselben Lieferung enthalten.");
                var id = item.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    ? item.Id[prefix.Length..] : Guid.NewGuid().ToString("N");
                placementIds[item.Id] = prefix + id;
                updated.Add(new OrderPackageInfo
                {
                    Id = id, Name = item.Name, PackageType = item.PackageType,
                    WidthMm = item.WidthMm, DepthMm = item.DepthMm, HeightMm = item.HeightMm,
                    WeightKg = item.WeightKg, ProductPositionIds = positions.ToList()
                });
            }
            if (snapshot == JsonSerializer.Serialize(updated)) continue;
            order.Packages = updated;
            changed.Add(order);
        }
        return changed;
    }

    private static bool ContainsCompletePackagePositions(Order order, IEnumerable<LoadPlanProductItem> products,
        IReadOnlySet<string> positions)
    {
        var counts = products.GroupBy(x => x.SourceProductPositionId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
        return positions.Count > 0 && OrderDeliveryService.IsPackageWithinOneDelivery(order, positions) &&
            positions.All(id => !string.IsNullOrWhiteSpace(id) &&
            order.Products.Any(x => string.Equals(x.PositionId, id, StringComparison.OrdinalIgnoreCase) &&
                !x.RequiresNoVehicleSpace && OrderProductInfo.NormalizeQuantity(x.Quantity) == counts.GetValueOrDefault(id)));
    }

    private async Task<IReadOnlyList<AdditionalMaterialGroup>?> ManageAdditionalMaterialGroupsFromLoadPlanAsync()
    {
        var owner = System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>()
            .FirstOrDefault(window => window.IsActive) ?? System.Windows.Application.Current?.MainWindow;
        var dialog = new AdditionalMaterialGroupsDialogWindow(_additionalMaterialGroups) { Owner = owner };
        if (dialog.ShowDialog() != true) return null;

        var settings = await _settingsRepository.LoadAsync();
        settings.AdditionalMaterialGroups = dialog.Result.ToList();
        await _settingsRepository.SaveAsync(settings);
        _additionalMaterialGroups = dialog.Result.ToList();
        ToastNotificationService.ShowInfo("Zusatzmaterial gespeichert.");
        return _additionalMaterialGroups;
    }

    private async Task<OrderProductInfo?> EditLoadPlanProductAsync(LoadPlanProductItem item)
    {
        var source = _allOrders.FirstOrDefault(order =>
            string.Equals(order.Id, item.SourceOrderId, StringComparison.OrdinalIgnoreCase));
        if (source is null) return null;
        var candidate = OrderEditPersistenceService.CreateCandidate(source);
        var products = candidate.Products ?? [];
        var index = products.FindIndex(product =>
            string.Equals(product.PositionId, item.SourceProductPositionId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return null;

        var dialog = new OrderProductDialogWindow(ProductLineInput.FromOrderProductInfo(products[index]))
        {
            Owner = System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>()
                .FirstOrDefault(window => window.IsActive) ?? System.Windows.Application.Current?.MainWindow
        };
        if (dialog.ShowDialog() != true || dialog.Result is null) return null;

        var updated = dialog.Result.ToOrderProductInfo();
        products[index] = updated;
        candidate.OrderStatus = Order.ResolveOrderStatusFromProducts(products);
        await SaveOrderCandidateAsync(candidate);
        RebuildOrderGrid(candidate.Id);
        RefreshRouteVisualsAfterOrderMutation();
        PublishOrderChange(candidate.Id, candidate.Id);
        StatusText = $"Produkt in Auftrag {candidate.Id} wurde aktualisiert.";
        return updated;
    }

    private static List<LoadPlanProductItem> BuildLoadPlanAdditionalMaterials(TourRecord tour)
    {
        var result = new List<LoadPlanProductItem>();
        foreach (var group in tour.AdditionalMaterials ?? [])
        {
            var widthMm = ResolveAdditionalMaterialGroupWidth(group);
            var depthMm = ResolveAdditionalMaterialGroupDepth(group);
            var heightMm = ResolveAdditionalMaterialGroupHeight(group);
            if (!group.RequiresLoadingSpace || widthMm <= 0 || depthMm <= 0) continue;
            var groupId = string.IsNullOrWhiteSpace(group.GroupId)
                ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    Encoding.UTF8.GetBytes(group.GroupName ?? string.Empty)))[..12]
                : group.GroupId;
            result.Add(new LoadPlanProductItem(
                $"material-group:{groupId}", (group.GroupName ?? string.Empty).Trim(), 1, 1,
                new ProductDimensionsMm(widthMm, depthMm, heightMm),
                Math.Max(0, group.WeightKg), "Z", "square"));
        }
        return result;
    }

    private IEnumerable<LoadPlanAreaItem> BuildLoadPlanAreas(string vehicleId, string trailerId, int assignmentNumber)
    {
        var capacity = VehicleCombinationDisplayResolver.Resolve(_vehicleData, vehicleId, trailerId);
        var vehicle = _vehicleData.Vehicles.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, vehicleId, StringComparison.OrdinalIgnoreCase));
        if (vehicle is not null)
        {
            yield return new LoadPlanAreaItem(
                $"vehicle:{vehicle.Id}",
                assignmentNumber,
                false,
                string.IsNullOrWhiteSpace(vehicle.Name) ? vehicle.Id : vehicle.Name,
                vehicle.LicensePlate,
                vehicle.LoadingArea?.LengthCm ?? 0,
                vehicle.LoadingArea?.WidthCm ?? 0,
                vehicle.LoadingArea?.HeightCm ?? 0,
                Math.Max(0, capacity.VehiclePayloadKg ?? vehicle.MaxPayloadKg));
        }

        var trailer = _vehicleData.Trailers.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, trailerId, StringComparison.OrdinalIgnoreCase));
        if (trailer is not null)
        {
            yield return new LoadPlanAreaItem(
                $"trailer:{trailer.Id}",
                assignmentNumber,
                true,
                string.IsNullOrWhiteSpace(trailer.Name) ? trailer.Id : trailer.Name,
                trailer.LicensePlate,
                trailer.LoadingArea?.LengthCm ?? 0,
                trailer.LoadingArea?.WidthCm ?? 0,
                trailer.LoadingArea?.HeightCm ?? 0,
                Math.Max(0, capacity.TrailerLoadKg ?? trailer.MaxPayloadKg));
        }
    }

    private LoadPlanOrderItem? BuildLoadPlanOrder(RouteStopItem stop, string stopLetter)
    {
        var order = _allOrders.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, stop.OrderId, StringComparison.OrdinalIgnoreCase));
        if (order is null)
        {
            return null;
        }

        var products = order.Products ?? [];
        if (!string.IsNullOrWhiteSpace(stop.DeliveryId))
        {
            var delivery = (order.Deliveries ?? []).FirstOrDefault(candidate =>
                string.Equals(candidate.Id, stop.DeliveryId, StringComparison.OrdinalIgnoreCase));
            if (delivery is not null)
            {
                var quantities = (delivery.Lines ?? [])
                    .ToDictionary(line => line.OrderProductPositionId, line => line.Quantity, StringComparer.OrdinalIgnoreCase);
                products = products
                    .Where(product => quantities.TryGetValue(product.PositionId, out var quantity) && quantity > 0)
                    .Select(product => new OrderProductInfo
                    {
                        PositionId = product.PositionId,
                        ExternalPositionId = product.ExternalPositionId,
                        Name = product.Name,
                        Quantity = quantities[product.PositionId],
                        UnitWeightKg = OrderProductFormatter.ResolveUnitWeightKg(product),
                        WeightKg = OrderProductFormatter.ResolveUnitWeightKg(product) * quantities[product.PositionId],
                        Dimensions = product.Dimensions,
                        EffectiveUnitWeightKg = product.EffectiveUnitWeightKg,
                        RequiresNoVehicleSpace = product.RequiresNoVehicleSpace,
                        EffectiveDimensions = product.EffectiveDimensions
                    })
                    .ToList();
            }
        }

        var productItems = products
            .Where(product => !string.IsNullOrWhiteSpace(product.Name))
            .SelectMany(product =>
            {
                var quantity = OrderProductInfo.NormalizeQuantity(product.Quantity);
                var loadDimensions = string.IsNullOrWhiteSpace(product.EffectiveDimensions)
                    ? product.Dimensions : product.EffectiveDimensions;
                var dimensions = ProductDimensionsMm.TryParse(loadDimensions, out var parsedDimensions)
                    ? parsedDimensions
                    : default;
                return Enumerable.Range(1, Math.Max(0, quantity)).Select(unit => new LoadPlanProductItem(
                    $"{stop.MarkerId}:{product.PositionId}:{unit}",
                    product.Name.Trim(),
                    unit,
                    quantity,
                    dimensions,
                    OrderProductFormatter.ResolveUnitWeightKg(product),
                    stopLetter,
                    ResolveLoadPlanMarkerShape(order.DeliveryType),
                    order.Id,
                    product.PositionId, product.RequiresNoVehicleSpace));
            })
            .ToList();

        return new LoadPlanOrderItem(stop.MarkerId, stop.OrderId, stop.Customer, stop.Address, stopLetter,
            ResolveLoadPlanMarkerShape(order.DeliveryType), productItems);
    }

    private static string BuildLoadPlanStopLetter(int index)
    {
        var value = Math.Max(0, index) + 1;
        var result = string.Empty;
        while (value > 0)
        {
            value--;
            result = (char)('A' + value % 26) + result;
            value /= 26;
        }
        return result;
    }

    private static string ResolveLoadPlanMarkerShape(string? deliveryType)
    {
        var normalized = DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(deliveryType);
        if (normalized.Contains("Montage", StringComparison.OrdinalIgnoreCase)) return "triangle";
        if (normalized.Contains("Verteilung", StringComparison.OrdinalIgnoreCase)) return "square";
        return "circle";
    }

    private bool CanStartSelectedTourEditing()
    {
        return LoadedTourId > 0 && !IsLoadedTourEditing;
    }

    private bool CanLeaveSelectedTour()
    {
        return ShowRouteStopsPanel;
    }

    private bool CanSaveCurrentTour()
    {
        if (IsRouteCalculating || !CanModifyCurrentRoute())
        {
            return false;
        }

        if (!_hasUnsavedRouteChanges)
        {
            return false;
        }

        if (RouteStops.Any(IsOrderStop))
        {
            return true;
        }

        return _activeTourId <= 0 && _selectedTourOverviewId > 0;
    }

    private bool CanSendCurrentTourToWebfleet() =>
        !IsRouteCalculating &&
        ResolveCurrentTourId() > 0;

    private bool CanOpenSelectedTourOverview()
    {
        if (IsRouteCalculating)
        {
            return false;
        }

        if (!ShowTourOverviewPanel)
        {
            return false;
        }

        return (SelectedTourOverviewItem?.TourId ?? 0) > 0;
    }

    private async Task OpenSelectedTourOverviewAsync()
    {
        var selectedTourId = SelectedTourOverviewItem?.TourId ?? 0;
        if (selectedTourId <= 0)
        {
            return;
        }

        await FocusTourAsync(selectedTourId);
    }

    private static bool HasNeighbour(IReadOnlyList<int> tourIds, int currentTourId, int offset)
    {
        if (tourIds.Count == 0 || currentTourId <= 0)
        {
            return false;
        }

        var index = FindTourIndex(tourIds, currentTourId);
        if (index < 0)
        {
            return false;
        }

        var targetIndex = index + offset;
        return targetIndex >= 0 && targetIndex < tourIds.Count;
    }

    private static int FindTourIndex(IReadOnlyList<int> tourIds, int tourId)
    {
        for (var i = 0; i < tourIds.Count; i++)
        {
            if (tourIds[i] == tourId)
            {
                return i;
            }
        }

        return -1;
    }

    private IReadOnlyList<int> GetTourIdsForStopNavigation()
    {
        if (TourOverviewItems.Count > 0)
        {
            return TourOverviewItems
                .Select(x => x.TourId)
                .Where(x => x > 0)
                .Distinct()
                .ToList();
        }

        return _savedTours
            .OrderBy(t => ParseDateForSort(t.Date))
            .ThenBy(t => BuildTourLookupLabel(t), StringComparer.OrdinalIgnoreCase)
            .Select(t => t.Id)
            .Where(x => x > 0)
            .Distinct()
            .ToList();
    }

    private bool CanSwitchToPreviousTour()
    {
        if (IsRouteCalculating)
        {
            return false;
        }

        if (!ShowRouteStopsPanel)
        {
            return false;
        }

        var tourIds = GetTourIdsForStopNavigation();
        return HasNeighbour(tourIds, ResolveCurrentTourId(), -1);
    }

    private bool CanSwitchToNextTour()
    {
        if (IsRouteCalculating)
        {
            return false;
        }

        if (!ShowRouteStopsPanel)
        {
            return false;
        }

        var tourIds = GetTourIdsForStopNavigation();
        return HasNeighbour(tourIds, ResolveCurrentTourId(), 1);
    }

    private bool CanOptimizeRoute()
    {
        if (IsRouteCalculating || !CanModifyCurrentRoute())
        {
            return false;
        }

        return RouteStops.Count(x => !IsCompanyStop(x)) > 2;
    }

    private void SwitchToPreviousTour()
    {
        SwitchToRelativeTour(-1);
    }

    private void SwitchToNextTour()
    {
        SwitchToRelativeTour(1);
    }

    private void SwitchToRelativeTour(int offset)
    {
        var tourIds = GetTourIdsForStopNavigation();
        var currentTourId = ResolveCurrentTourId();
        var currentIndex = FindTourIndex(tourIds, currentTourId);
        if (currentIndex < 0)
        {
            return;
        }

        var targetIndex = currentIndex + offset;
        if (targetIndex < 0 || targetIndex >= tourIds.Count)
        {
            return;
        }

        var targetTourId = tourIds[targetIndex];
        var target = SavedTours.FirstOrDefault(x => x.TourId == targetTourId);
        if (target is null)
        {
            return;
        }

        SelectedSavedTour = target;
    }

    private string ResolveCurrentStopViewTourName()
    {
        if (!ShowRouteStopsPanel)
        {
            return string.Empty;
        }

        var tourId = ResolveCurrentTourId();
        if (tourId > 0)
        {
            var tour = _savedTours.FirstOrDefault(x => x.Id == tourId);
            if (tour is not null && !string.IsNullOrWhiteSpace(tour.Name))
            {
                return NormalizeUiText(tour.Name);
            }

            return $"Tour {tourId}";
        }

        return string.IsNullOrWhiteSpace(RouteName) ? "Aktuelle Tour" : RouteName.Trim();
    }

    private bool CanRemoveSelectedOrderFromTour()
    {
        return CanModifyCurrentRoute() && IsSelectedDeliveryAssignedOrInDraftRoute();
    }

    private bool CanShowSelectedOrderTour()
    {
        return IsSelectedDeliveryAssignedOrInDraftRoute();
    }

    private string RouteStartTime => $"{NormalizeTimePart(RouteStartHour, 23)}:{NormalizeTimePart(RouteStartMinute, 59)}";

    private bool IsTourOverviewStartTimeAutoSaveMode()
    {
        return CanModifyCurrentRoute() &&
               !_suppressRouteChangeTracking &&
               _activeTourId <= 0 &&
               _selectedTourOverviewId > 0 &&
               !RouteStops.Any(x => !IsCompanyStop(x));
    }

    private void ScheduleTourOverviewStartTimeAutoSave()
    {
        if (!IsTourOverviewStartTimeAutoSaveMode() || !_hasUnsavedRouteChanges)
        {
            return;
        }

        if (RouteStartHour.Length < 2 || RouteStartMinute.Length < 2)
        {
            return;
        }

        _tourOverviewStartTimeAutoSaveCts?.Cancel();
        _tourOverviewStartTimeAutoSaveCts = new CancellationTokenSource();
        var token = _tourOverviewStartTimeAutoSaveCts.Token;
        _ = AutoSaveTourOverviewStartTimeAsync(_selectedTourOverviewId, token);
    }

    private async Task AutoSaveTourOverviewStartTimeAsync(int tourId, CancellationToken token)
    {
        try
        {
            await Task.Delay(450, token);
            if (token.IsCancellationRequested || tourId <= 0)
            {
                return;
            }

            if (!IsTourOverviewStartTimeAutoSaveMode() ||
                _selectedTourOverviewId != tourId ||
                !_hasUnsavedRouteChanges)
            {
                return;
            }

            await SaveSelectedTourOverviewStartTimeAsync(
                tourId,
                suppressNoChangeStatus: true,
                suppressSuccessStatus: true,
                cancellationToken: token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ApplyRouteStartTimeFromInput()
    {
        RefreshDriveTimesFromCurrentRoute();
        RequestRouteGeometryRebuild();
        UpdateStatus();
    }

    private void ApplyRouteStartTime()
    {
        var normalizedHour = NormalizeTimePart(RouteStartHour, 23);
        var normalizedMinute = NormalizeTimePart(RouteStartMinute, 59);
        var hasChange = !string.Equals(RouteStartHour, normalizedHour, StringComparison.Ordinal) ||
                        !string.Equals(RouteStartMinute, normalizedMinute, StringComparison.Ordinal);
        RouteStartHour = normalizedHour;
        RouteStartMinute = normalizedMinute;
        RefreshDriveTimesFromCurrentRoute();
        UpdateStatus();
        if (hasChange)
        {
            MarkRouteChanged();
        }
    }

    private void MarkRouteChanged()
    {
        if (_suppressRouteChangeTracking)
        {
            return;
        }

        ClearTravelTimeHistory();
        SetRouteChanged(true);
        // Older saved tours can have a timetable without reusable leg profiles.
        if (IsLoadedTourEditing && !IsRouteCalculating && _routeLegs.Count == 0 && HasRebuildableCurrentRoute())
            RequestRouteGeometryRebuild();
    }

    private void SetRouteChanged(bool value, bool preserveTravelTimeHistory = false)
    {
        if (!value && !preserveTravelTimeHistory) ClearTravelTimeHistory();
        if (_hasUnsavedRouteChanges == value)
        {
            return;
        }

        _hasUnsavedRouteChanges = value;
        RaiseCommandStates();
    }

    private async Task ToggleDetailsPanelAsync()
    {
        IsDetailsPanelExpanded = !IsDetailsPanelExpanded;
        await SaveDetailsPanelStateAsync();
    }

    private bool CanArchiveSelectedDelivery()
    {
        var order = FindSelectedOrderModel();
        var delivery = order is null ? null : FindSelectedDelivery(order);
        return order is not null && !order.IsArchived &&
               delivery is not null &&
               delivery.Status is not OrderDeliveryStatus.Delivered and not OrderDeliveryStatus.Cancelled;
    }

    private async Task ArchiveSelectedDeliveryAsync()
    {
        var order = FindSelectedOrderModel();
        var delivery = order is null ? null : FindSelectedDelivery(order);
        if (order is null || delivery is null || !CanArchiveSelectedDelivery())
        {
            return;
        }

        var confirmation = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            $"Lieferung {delivery.SequenceNumber} als geliefert archivieren?\n\nDer zugehörige Pin wird danach nicht mehr als offene Lieferung angezeigt.",
            "Teillieferung archivieren",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        new OrderDeliveryService().MarkDelivered(order, delivery.Id, DateTimeOffset.Now);
        await ReconcileToursWithOrdersAsync(_allOrders);
        PublishOrderChange(order.Id, order.Id);
        var archivedWholeOrder = order.IsArchived;
        await RefreshAfterLocalMutationAsync(preferredOrderId: order.Id);
        StatusText = archivedWholeOrder
            ? $"Lieferung {delivery.SequenceNumber} und Auftrag {order.Id} wurden archiviert."
            : $"Lieferung {delivery.SequenceNumber} wurde archiviert.";
        ToastNotificationService.ShowInfo(StatusText);
    }

    private void CloseDetails()
    {
        var clearSuccessfulOrderSearch =
            SelectedOrder is not null &&
            !string.IsNullOrWhiteSpace(SearchText) &&
            string.Equals(SelectedOrder.OrderId, _orderOpenedFromSearchId, StringComparison.OrdinalIgnoreCase);
        SelectedOrder = null;
        SelectedRouteStop = null;
        if (clearSuccessfulOrderSearch)
        {
            SearchText = string.Empty;
        }
    }

    private void NotifyManualStopDetailsChanged()
    {
        OnPropertyChanged(nameof(IsSelectedRouteStopManual));
        OnPropertyChanged(nameof(ManualStopDetailName));
        OnPropertyChanged(nameof(ManualStopDetailAddress));
        OnPropertyChanged(nameof(ManualStopDetailStay));
        OnPropertyChanged(nameof(ManualStopDetailNotes));
    }

    private void SendEmailToSelectedOrder()
    {
        var order = FindSelectedOrderModel();
        if (order is null || string.IsNullOrWhiteSpace(order.Email))
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Für diesen Auftrag ist keine E-Mail-Adresse hinterlegt.",
                "E-Mail senden",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        var subject = BuildAvisoEmailSubject(order.Id);
        var uri = $"mailto:{Uri.EscapeDataString(order.Email.Trim())}?subject={Uri.EscapeDataString(subject)}";

        try
        {
            Process.Start(new ProcessStartInfo(uri)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Das E-Mail-Programm konnte nicht geöffnet werden.\n{ex.Message}",
                "E-Mail senden",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }

    private async Task ShowSelectedOrderTourAsync()
    {
        var order = FindSelectedOrderModel();
        if (order is null)
        {
            return;
        }

        var selectedDelivery = FindSelectedDelivery(order);
        if (!IsSelectedDeliveryAssignedOrInDraftRoute())
        {
            if (RouteStops.Any(x => !IsCompanyStop(x) &&
                                    string.Equals(x.OrderId, order.Id, StringComparison.OrdinalIgnoreCase) &&
                                    (selectedDelivery is null || string.Equals(x.DeliveryId, selectedDelivery.Id, StringComparison.OrdinalIgnoreCase))))
            {
                StatusText = selectedDelivery is null
                    ? $"Auftrag {order.Id} ist in der aktuellen Route enthalten."
                    : $"Lieferung {selectedDelivery.SequenceNumber} ist in der aktuellen Route enthalten.";
            }

            return;
        }

        var assignedTourId = (selectedDelivery?.AssignedTourId ?? order.AssignedTourId ?? string.Empty).Trim();
        if (!int.TryParse(assignedTourId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tourId) || tourId <= 0)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Für diesen Auftrag ist keine gültige Tour zugeordnet.",
                "Tour anzeigen",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        await FocusTourAsync(tourId);
        var refreshedOrder = _allOrders.FirstOrDefault(x => string.Equals(x.Id, order.Id, StringComparison.OrdinalIgnoreCase));
        var refreshedDelivery = selectedDelivery is null
            ? null
            : (refreshedOrder?.Deliveries ?? []).FirstOrDefault(x => string.Equals(x.Id, selectedDelivery.Id, StringComparison.OrdinalIgnoreCase));
        SelectedOrder = refreshedOrder is null
            ? null
            : refreshedDelivery is null
                ? BuildMapOrderItem(refreshedOrder)
                : BuildMapOrderItem(refreshedOrder, refreshedDelivery);
        StatusText = selectedDelivery is null
            ? $"Tour {tourId} für Auftrag {order.Id} angezeigt."
            : $"Tour {tourId} für Lieferung {selectedDelivery.SequenceNumber} angezeigt.";
    }

    private async Task EditSelectedOrderAsync()
    {
        var source = FindSelectedOrderModel();
        var selected = source is null ? null : OrderEditPersistenceService.CreateCandidate(source);
        if (selected is null)
        {
            return;
        }

        var originalId = selected.Id;
        AddressGeocodingResult? updatedGeocodingResult = null;
        var dialog = new ManualOrderDialogWindow(selected)
        {
            Owner = System.Windows.Application.Current?.MainWindow,
            BeforeSaveAsync = async (candidate, owner) =>
            {
                if (OrderPinSaveValidationService.HasDeliveryAddressChanged(selected, candidate) &&
                    DeliveryMethodExtensions.CanUseLiefertour(candidate))
                {
                    var validation = await OrderPinSaveValidationService.ValidateAsync(
                        selected, candidate, _tomTomApiKey, _geocodeCachePath, owner);
                    updatedGeocodingResult = validation.GeocodingResult;
                    return validation.Confirmed;
                }

                updatedGeocodingResult = await ApplyDeliveryMethodRoutingAsync(candidate, selected.Location);
                return true;
            }
        };

        var dialogResult = dialog.ShowDialog();
        if (dialog.DeleteRequested)
        {
            var confirmation = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Soll der Auftrag {selected.Id} wirklich gelöscht werden?",
                "Auftrag löschen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirmation != MessageBoxResult.Yes)
            {
                return;
            }

            _allOrders.RemoveAll(x => string.Equals(x.Id, selected.Id, StringComparison.OrdinalIgnoreCase));
            try
            {
                await ReconcileToursWithOrdersAsync(_allOrders, [selected]);
            }
            catch
            {
                if (_allOrders.All(x => !string.Equals(x.Id, selected.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    _allOrders.Add(selected);
                }
                throw;
            }
            await RefreshAfterLocalMutationAsync();
            PublishOrderChange(selected.Id, null);
            StatusText = $"Auftrag {selected.Id} wurde gelöscht.";
            return;
        }

        if (dialogResult != true || dialog.CreatedOrder is null)
        {
            return;
        }

        var updated = dialog.CreatedOrder;
        updated.ConcurrencyToken = selected.ConcurrencyToken;

        var deliveryService = new OrderDeliveryService();
        if (!deliveryService.TryValidateUpdate(selected, updated, out var deliveryValidationError))
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                deliveryValidationError,
                "Teillieferungen prüfen",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!await ConfirmManualArchiveForAssignedActiveTourAsync(selected, updated))
        {
            return;
        }

        OrderEditorSaveResult saveResult;
        await _orderRefreshGate.WaitAsync();
        try
        {
            saveResult = await OrderEditorSaveService.SaveAsync(
                _orderRepository, _tourRepository, selected, updated, tour => _scheduleService.ApplySchedule(tour));
            ApplyCommittedEditorResult(originalId, saveResult);
        }
        catch
        {
            // A failed commit must never leave an edited candidate visible as saved data.
            try
            {
                var committedOrders = await _orderRepository.GetAllAsync();
                _allOrders.Clear();
                _allOrders.AddRange(committedOrders);
                await RefreshAfterLocalMutationAsync(preferredOrderId: originalId, reconcileTours: false);
            }
            catch { /* Keep the original save failure if the connection is still unavailable. */ }
            throw;
        }
        finally { _orderRefreshGate.Release(); }
        updated = saveResult.Order;
        if (IsLoadedTourEditing && _loadedTourLease is not null &&
            !await EnsureLoadedTourOrderLeasesAsync(RouteStops.Where(IsOrderStop).Select(s => s.OrderId), _loadedTourLease))
        {
            ReleaseLoadedTourLeases();
            NotifyLoadedTourAccessChanged();
        }
        if (saveResult.ToursChanged) _dataSyncService.PublishTours(_instanceId);
        await RefreshAfterLocalMutationAsync(preferredOrderId: updated.Id, reconcileTours: false);
        SelectedOrder = MapOrders.FirstOrDefault(x => string.Equals(x.OrderId, updated.Id, StringComparison.OrdinalIgnoreCase));
        PublishOrderChange(originalId, updated.Id);
        OrderPinAssignmentWarningService.ShowIfNeeded(updated, updatedGeocodingResult);
        StatusText = saveResult.RequiresAddressReview
            ? $"Auftrag {updated.Id} wurde aktualisiert. Adresse geändert: Tour neu berechnen, Planung prüfen und erneut avisieren."
            : $"Auftrag {updated.Id} wurde aktualisiert.";
    }

    internal void ApplyCommittedEditorResult(string originalId, OrderEditorSaveResult result)
    {
        foreach (var commit in result.TourCommits)
            AcceptCommittedTourVersion(commit.Tour, commit.ExpectedToken);
        _allOrders.Clear();
        _allOrders.AddRange(result.CurrentOrders);
        if (!DeliveryMethodExtensions.CanUseLiefertour(result.Order))
        {
            foreach (var stop in RouteStops.Where(s => string.Equals(s.OrderId, originalId, StringComparison.OrdinalIgnoreCase)).ToList())
                RouteStops.Remove(stop);
        }
        RefreshRouteStopsFromOrders(new OrderChangedEventArgs(_instanceId, originalId, result.Order.Id));
        foreach (var stop in RouteStops.Where(s => string.Equals(s.OrderId, result.Order.Id, StringComparison.OrdinalIgnoreCase)))
        {
            stop.AvisoStatus = NormalizeAvisoStatus(result.Order.AvisoStatus);
            if (result.RequiresAddressReview) stop.FixedArrivalRangeText = string.Empty;
        }
    }

    private async Task<AddressGeocodingResult?> ApplyDeliveryMethodRoutingAsync(Order order, GeoPoint? fallbackLocation = null)
    {
        return await OrderDeliveryRoutingService.ApplyAsync(
            order,
            fallbackLocation,
            x => AddressGeocodingService.TryResolveOrderAsync(x, _tomTomApiKey, _geocodeCachePath));
    }

    private async Task ReconcileToursWithOrdersAsync(
        IReadOnlyList<Order> orders,
        IReadOnlyList<Order>? ordersToDelete = null)
    {
        var allTours = (await _tourRepository.LoadAsync()).ToList();
        var originalTours = TourReconciliationPersistenceService.CreateSnapshot(allTours);
        var cleanup = TourOrderReferenceService.ReconcileActiveToursWithOrders(allTours, orders);
        if (cleanup.HasChanges)
        {
            foreach (var changedTourId in cleanup.RescheduledTourIds)
            {
                var changedTour = allTours.FirstOrDefault(x => x.Id == changedTourId);
                if (changedTour is not null) _scheduleService.ApplySchedule(changedTour);
            }
        }

        var deletedTours = originalTours.Where(x => cleanup.DeletedTourIds.Contains(x.Id)).ToList();
        await SaveToursAndOrdersAsync(allTours, orders, deletedTours, ordersToDelete);
        if (cleanup.HasChanges) _dataSyncService.PublishTours(_instanceId);
    }

    private async Task<bool> ConfirmManualArchiveForAssignedActiveTourAsync(Order existing, Order updated)
    {
        if (existing.IsArchived || !updated.IsArchived)
        {
            return true;
        }

        var assignedTourId = (existing.AssignedTourId ?? string.Empty).Trim();
        if (!int.TryParse(assignedTourId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var assignedTourIdNumber) ||
            assignedTourIdNumber <= 0)
        {
            return true;
        }

        var tours = await _tourRepository.LoadAsync();
        var assignedTour = tours.FirstOrDefault(t => t.Id == assignedTourIdNumber);
        if (assignedTour is null || assignedTour.IsArchived)
        {
            return true;
        }

        var tourLabel = string.IsNullOrWhiteSpace(assignedTour.Name)
            ? $"Tour {assignedTour.Id}"
            : $"{assignedTour.Name.Trim()} (Tour {assignedTour.Id})";
        var confirmation = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            $"Der Auftrag ist in {tourLabel} eingeplant, und diese Tour ist nicht archiviert.{Environment.NewLine}{Environment.NewLine}" +
            "Auftrag trotzdem archivieren?",
            "Auftrag in aktiver Tour",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        return confirmation == MessageBoxResult.Yes;
    }

    public async Task EditDetailProductAsync(DetailProductItem? detailItem)
    {
        var selected = FindSelectedOrderModel();
        var order = selected is null ? null : OrderEditPersistenceService.CreateCandidate(selected);
        if (order is null || detailItem is null)
        {
            return;
        }

        var products = order.Products ?? [];
        var productIndex = detailItem.ProductIndex;
        if (productIndex < 0 || productIndex >= products.Count)
        {
            return;
        }

        var dialog = new OrderProductDialogWindow(ProductLineInput.FromOrderProductInfo(products[productIndex]))
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };

        if (dialog.ShowDialog() != true || dialog.Result is null)
        {
            return;
        }

        products[productIndex] = dialog.Result.ToOrderProductInfo();
        order.OrderStatus = Order.ResolveOrderStatusFromProducts(products);
        await SaveOrderCandidateAsync(order);
        RebuildOrderGrid(order.Id);
        OnPropertyChanged(nameof(DetailProducts));
        RaiseDetailProductCollectionsChanged();
        OnPropertyChanged(nameof(DetailOrderStatus));
        OnPropertyChanged(nameof(DetailOrderStatusColor));
        OnPropertyChanged(nameof(DetailOrderStatusBadgeBackgroundColor));
        RefreshRouteVisualsAfterOrderMutation();
        PublishOrderChange(order.Id, order.Id);
        StatusText = $"Produkt in Auftrag {order.Id} wurde aktualisiert.";
    }

    public async Task CreateDetailPackageAsync()
    {
        if (!CanCreateDetailPackage) return;
        var selected = FindSelectedOrderModel();
        var order = selected is null ? null : OrderEditPersistenceService.CreateCandidate(selected);
        if (order is null) return;
        var products = _selectedDetailProductIndices.Where(index => index >= 0 && index < order.Products.Count)
            .Select(index => order.Products[index]).ToList();
        if (products.Count < 2) return;

        if (!OrderDeliveryService.IsPackageWithinOneDelivery(order, products.Select(product => product.PositionId)))
        {
            AppMessageBox.Show("Die Produkte eines Packstücks müssen vollständig derselben Lieferung zugeordnet sein.",
                "Packstück prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new LoadPlanPackageDialogWindow($"Packstück {(order.Packages?.Count ?? 0) + 1}")
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        if (dialog.ShowDialog() != true) return;

        order.Packages ??= [];
        order.Packages.Add(new OrderPackageInfo
        {
            Id = Guid.NewGuid().ToString("N"), Name = dialog.PackageName, PackageType = dialog.PackageType,
            WidthMm = dialog.WidthMm, DepthMm = dialog.DepthMm, HeightMm = dialog.HeightMm,
            WeightKg = dialog.WeightKg,
            ProductPositionIds = products.Select(product => product.PositionId).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        });
        await SaveOrderCandidateAsync(order);
        RebuildOrderGrid(order.Id);
        ClearDetailProductSelection(raiseDetailItemsChanged: false);
        RaiseDetailProductCollectionsChanged();
        OnPropertyChanged(nameof(DetailUngroupedProductItems));
        OnPropertyChanged(nameof(DetailOrderPackageItems));
        OnPropertyChanged(nameof(CanCreateDetailPackage));
        RefreshRouteVisualsAfterOrderMutation();
        PublishOrderChange(order.Id, order.Id);
        StatusText = $"{dialog.PackageName} wurde in Auftrag {order.Id} erstellt.";
    }

    public async Task EditDetailPackageAsync(DetailOrderPackageItem? packageItem)
    {
        var selected = FindSelectedOrderModel();
        var order = selected is null ? null : OrderEditPersistenceService.CreateCandidate(selected);
        var package = order?.Packages?.FirstOrDefault(candidate => string.Equals(
            candidate.Id, packageItem?.Id, StringComparison.OrdinalIgnoreCase));
        if (order is null || package is null) return;

        var dialog = new LoadPlanPackageDialogWindow(package.Name, package.PackageType,
            package.WidthMm, package.DepthMm, package.HeightMm, package.WeightKg)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };
        if (dialog.ShowDialog() != true) return;

        package.Name = dialog.PackageName;
        package.PackageType = dialog.PackageType;
        package.WidthMm = dialog.WidthMm;
        package.DepthMm = dialog.DepthMm;
        package.HeightMm = dialog.HeightMm;
        package.WeightKg = dialog.WeightKg;
        await SaveDetailPackageChangeAsync(order, $"{package.Name} wurde aktualisiert.");
    }

    public async Task DissolveDetailPackageAsync(DetailOrderPackageItem? packageItem)
    {
        var selected = FindSelectedOrderModel();
        var order = selected is null ? null : OrderEditPersistenceService.CreateCandidate(selected);
        var package = order?.Packages?.FirstOrDefault(candidate => string.Equals(
            candidate.Id, packageItem?.Id, StringComparison.OrdinalIgnoreCase));
        if (order is null || package is null) return;

        var confirmation = AppMessageBox.ShowConfirmation(
            System.Windows.Application.Current?.MainWindow,
            $"Soll das Packstück \"{package.Name}\" aufgelöst werden? Die Produkte bleiben im Auftrag erhalten.",
            "Packstück auflösen", "Abbrechen", "Auflösen");
        if (confirmation != MessageBoxResult.Yes) return;

        order.Packages.Remove(package);
        await SaveDetailPackageChangeAsync(order, $"{package.Name} wurde aufgelöst.");
    }

    private async Task SaveDetailPackageChangeAsync(Order order, string statusText)
    {
        await SaveOrderCandidateAsync(order);
        RebuildOrderGrid(order.Id);
        ClearDetailProductSelection(raiseDetailItemsChanged: false);
        RaiseDetailProductCollectionsChanged();
        OnPropertyChanged(nameof(CanCreateDetailPackage));
        RefreshRouteVisualsAfterOrderMutation();
        PublishOrderChange(order.Id, order.Id);
        StatusText = statusText;
    }

    public async Task SaveDetailManualTotalWeightAsync(string? value, string? info)
    {
        if (!IsWholeOrderWeightEditable) return;
        var selected = FindSelectedOrderModel();
        var order = selected is null ? null : OrderEditPersistenceService.CreateCandidate(selected);
        if (order is null)
        {
            return;
        }

        double? manualWeight = null;
        var normalized = (value ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(normalized))
        {
            normalized = normalized.Replace(',', '.');
            if (!double.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) || parsed < 0)
            {
                Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                    "Bitte ein gültiges Gesamtgewicht in kg eingeben oder das Feld leeren.",
                    "Ungültiges Gewicht",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                OnPropertyChanged(nameof(DetailManualTotalWeightKgText));
                return;
            }

            manualWeight = parsed;
        }

        var normalizedInfo = (info ?? string.Empty).Trim();
        if (order.ManualTotalWeightKg == manualWeight &&
            string.Equals(order.ManualTotalWeightInfo ?? string.Empty, normalizedInfo, StringComparison.Ordinal))
        {
            return;
        }

        order.ManualTotalWeightKg = manualWeight;
        order.ManualTotalWeightInfo = normalizedInfo;
        await SaveOrderCandidateAsync(order);

        RebuildOrderGrid(order.Id);
        RebuildTourOverviewItems();
        OnPropertyChanged(nameof(DetailManualTotalWeightKgText));
        OnPropertyChanged(nameof(DetailManualTotalWeightInfoText));
        OnPropertyChanged(nameof(DetailEffectiveTotalWeightText));
        OnPropertyChanged(nameof(DetailProductsTotalWeightText));
        OnPropertyChanged(nameof(RouteStops));
        RefreshRouteVisualsAfterOrderMutation();
        PublishOrderChange(order.Id, order.Id);
        StatusText = manualWeight.HasValue
            ? $"Manuelles Gesamtgewicht für Auftrag {order.Id} gespeichert."
            : $"Auftrag {order.Id} verwendet wieder die Summe der Produktgewichte.";
    }

    public void ToggleDetailProductSelection(DetailProductItem? detailItem)
    {
        var productIndex = detailItem?.ProductIndex ?? -1;
        if (productIndex < 0)
        {
            return;
        }

        if (_selectedDetailProductIndices.Contains(productIndex))
        {
            _selectedDetailProductIndices.Remove(productIndex);
        }
        else
        {
            _selectedDetailProductIndices.Add(productIndex);
        }

        SyncDetailSelectedProductStatusFromSelection();
        RaiseDetailProductCollectionsChanged();
        OnPropertyChanged(nameof(HasSelectedDetailProducts));
        OnPropertyChanged(nameof(CanCreateDetailPackage));
        OnPropertyChanged(nameof(DetailSelectedProductsSummary));
        RaiseCommandStates();
    }

    public void SelectSingleDetailProduct(DetailProductItem? detailItem)
    {
        var productIndex = detailItem?.ProductIndex ?? -1;
        if (productIndex < 0)
        {
            return;
        }

        if (_selectedDetailProductIndices.Count == 1 && _selectedDetailProductIndices.Contains(productIndex))
        {
            return;
        }

        _selectedDetailProductIndices.Clear();
        _selectedDetailProductIndices.Add(productIndex);
        SyncDetailSelectedProductStatusFromSelection();
        RaiseDetailProductCollectionsChanged();
        OnPropertyChanged(nameof(HasSelectedDetailProducts));
        OnPropertyChanged(nameof(CanCreateDetailPackage));
        OnPropertyChanged(nameof(DetailSelectedProductsSummary));
        RaiseCommandStates();
    }

    public void SelectAllDetailProducts()
    {
        var productIndices = DetailProductItems
            .Select(item => item.ProductIndex)
            .ToHashSet();

        if (_selectedDetailProductIndices.SetEquals(productIndices))
        {
            return;
        }

        _selectedDetailProductIndices.Clear();
        _selectedDetailProductIndices.UnionWith(productIndices);
        SyncDetailSelectedProductStatusFromSelection();
        RaiseDetailProductCollectionsChanged();
        OnPropertyChanged(nameof(HasSelectedDetailProducts));
        OnPropertyChanged(nameof(CanCreateDetailPackage));
        OnPropertyChanged(nameof(DetailSelectedProductsSummary));
        RaiseCommandStates();
    }

    private void ClearDetailProductSelection(bool raiseDetailItemsChanged = true)
    {
        if (_selectedDetailProductIndices.Count == 0)
        {
            SyncDetailSelectedProductStatusFromSelection();
            return;
        }

        _selectedDetailProductIndices.Clear();
        if (raiseDetailItemsChanged)
        {
            RaiseDetailProductCollectionsChanged();
        }

        SyncDetailSelectedProductStatusFromSelection();
        OnPropertyChanged(nameof(HasSelectedDetailProducts));
        OnPropertyChanged(nameof(CanCreateDetailPackage));
        OnPropertyChanged(nameof(DetailSelectedProductsSummary));
        RaiseCommandStates();
    }

    private void ResetDetailProductSelectionForCurrentOrder(bool raiseDetailItemsChanged = true)
    {
        _selectedDetailProductIndices.Clear();
        EnsureDetailProductSelection(raiseDetailItemsChanged);
    }

    private void EnsureDetailProductSelection(bool raiseDetailItemsChanged = true)
    {
        var selectableProductIndices = DetailProductItems
            .Select(x => x.ProductIndex)
            .ToHashSet();
        _selectedDetailProductIndices.RemoveWhere(index => !selectableProductIndices.Contains(index));
        var hasSelectableProduct = selectableProductIndices.Count > 0;
        if (hasSelectableProduct && _selectedDetailProductIndices.Count == 0)
        {
            _selectedDetailProductIndices.Add(selectableProductIndices.Min());
        }

        if (!hasSelectableProduct)
        {
            _selectedDetailProductIndices.Clear();
        }

        if (raiseDetailItemsChanged)
        {
            RaiseDetailProductCollectionsChanged();
        }

        SyncDetailSelectedProductStatusFromSelection();
        OnPropertyChanged(nameof(HasSelectedDetailProducts));
        OnPropertyChanged(nameof(CanCreateDetailPackage));
        OnPropertyChanged(nameof(DetailSelectedProductsSummary));
        RaiseCommandStates();
    }

    private void RestoreDetailProductSelection(
        IEnumerable<int> productIndices,
        IReadOnlyList<OrderProductInfo> products,
        bool raiseDetailItemsChanged = true)
    {
        _selectedDetailProductIndices.Clear();
        foreach (var index in productIndices.Distinct().OrderBy(x => x))
        {
            if (index < 0 || index >= products.Count)
            {
                continue;
            }

            var product = products[index];
            if (product is null || string.IsNullOrWhiteSpace(product.Name))
            {
                continue;
            }

            _selectedDetailProductIndices.Add(index);
        }

        if (_selectedDetailProductIndices.Count == 0)
        {
            EnsureDetailProductSelection(raiseDetailItemsChanged);
            return;
        }

        if (raiseDetailItemsChanged)
        {
            RaiseDetailProductCollectionsChanged();
        }

        SyncDetailSelectedProductStatusFromSelection();
        OnPropertyChanged(nameof(HasSelectedDetailProducts));
        OnPropertyChanged(nameof(CanCreateDetailPackage));
        OnPropertyChanged(nameof(DetailSelectedProductsSummary));
        RaiseCommandStates();
    }

    private void SyncDetailSelectedProductStatusFromSelection()
    {
        string? nextStatus = null;
        var order = FindSelectedOrderModel();
        if (order is not null && _selectedDetailProductIndices.Count > 0)
        {
            var products = order.Products ?? [];
            var distinctStatuses = _selectedDetailProductIndices
                .Where(index => index >= 0 && index < products.Count && products[index] is not null)
                .Select(index => OrderProductInfo.NormalizeDeliveryStatus(products[index]!.DeliveryStatus))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (distinctStatuses.Count == 1)
            {
                nextStatus = distinctStatuses[0];
            }
        }

        _suppressDetailSelectedProductStatusApply = true;
        try
        {
            DetailSelectedProductStatus = nextStatus;
        }
        finally
        {
            _suppressDetailSelectedProductStatusApply = false;
        }
    }

    private async Task ApplySelectedDetailProductStatusAsync(string statusToApply)
    {
        var selected = FindSelectedOrderModel();
        var order = selected is null ? null : OrderEditPersistenceService.CreateCandidate(selected);
        if (order is null)
        {
            return;
        }

        var products = order.Products ?? [];
        if (products.Count == 0 || _selectedDetailProductIndices.Count == 0)
        {
            return;
        }

        var normalizedStatus = OrderProductInfo.NormalizeDeliveryStatus(statusToApply);
        var changedCount = 0;
        foreach (var index in _selectedDetailProductIndices.OrderBy(x => x))
        {
            if (index < 0 || index >= products.Count)
            {
                continue;
            }

            var product = products[index];
            if (product is null)
            {
                continue;
            }

            product.DeliveryStatus = normalizedStatus;
            changedCount++;
        }

        if (changedCount == 0)
        {
            return;
        }

        var selectedProductIndices = _selectedDetailProductIndices.OrderBy(x => x).ToList();
        order.OrderStatus = Order.ResolveOrderStatusFromProducts(products);
        await SaveOrderCandidateAsync(order);
        RebuildOrderGrid(order.Id);
        RestoreDetailProductSelection(selectedProductIndices, products, raiseDetailItemsChanged: false);
        OnPropertyChanged(nameof(DetailProducts));
        RaiseDetailProductCollectionsChanged();
        OnPropertyChanged(nameof(DetailOrderStatus));
        OnPropertyChanged(nameof(DetailOrderStatusColor));
        OnPropertyChanged(nameof(DetailOrderStatusBadgeBackgroundColor));
        RefreshRouteVisualsAfterOrderMutation();
        PublishOrderChange(order.Id, order.Id);
        StatusText = $"{changedCount} Produkt(e) in Auftrag {order.Id} auf \"{normalizedStatus}\" gesetzt.";
    }

    private Order? FindSelectedOrderModel()
    {
        if (SelectedOrder is null)
        {
            return null;
        }

        return _allOrders.FirstOrDefault(x => string.Equals(x.Id, SelectedOrder.OrderId, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsOrderAssignedOrInDraftRoute(Order? order)
    {
        if (order is null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(order.AssignedTourId))
        {
            return true;
        }

        return RouteStops.Any(x =>
            !IsCompanyStop(x) &&
            string.Equals(x.OrderId, order.Id, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsSelectedDeliveryAssignedOrInDraftRoute()
    {
        var order = FindSelectedOrderModel();
        if (order is null)
        {
            return false;
        }

        var delivery = FindSelectedDelivery(order);
        if (delivery is null)
        {
            return IsOrderAssignedOrInDraftRoute(order);
        }

        return !string.IsNullOrWhiteSpace(delivery.AssignedTourId) || RouteStops.Any(x =>
            !IsCompanyStop(x) &&
            string.Equals(x.OrderId, order.Id, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.DeliveryId, delivery.Id, StringComparison.OrdinalIgnoreCase));
    }

    private void SelectOrderDetailsById(string? orderId)
    {
        if (string.IsNullOrWhiteSpace(orderId))
        {
            SelectedOrder = null;
            return;
        }

        var markerMatch = FindMapOrderByMarkerOrOrderId(orderId);
        if (markerMatch is not null)
        {
            SelectedOrder = markerMatch;
            return;
        }

        if (TryParseDeliveryMarkerId(orderId, out var markerOrderId, out var markerDeliveryId))
        {
            var markerOrder = _allOrders.FirstOrDefault(x => string.Equals(x.Id, markerOrderId, StringComparison.OrdinalIgnoreCase));
            var markerDelivery = markerOrder?.Deliveries?.FirstOrDefault(x =>
                string.Equals(x.Id, markerDeliveryId, StringComparison.OrdinalIgnoreCase));
            if (markerOrder is not null && markerDelivery is not null)
            {
                SelectedOrder = BuildMapOrderItem(markerOrder, markerDelivery);
                return;
            }
        }

        var resolvedOrderId = ResolveCanonicalOrderId(orderId);
        var match = MapOrders.FirstOrDefault(x => string.Equals(x.OrderId, resolvedOrderId, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            SelectedOrder = match;
            return;
        }

        var order = _allOrders.FirstOrDefault(x => string.Equals(x.Id, resolvedOrderId, StringComparison.OrdinalIgnoreCase));
        SelectedOrder = order is null ? null : BuildMapOrderItem(order);
    }

    private string ResolveCanonicalOrderId(string? rawOrderId)
    {
        var normalized = (rawOrderId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        if (TryParseDeliveryMarkerId(normalized, out var markerOrderId, out _))
        {
            return markerOrderId;
        }

        var markerMatch = FindMapOrderByMarkerOrOrderId(normalized);
        if (markerMatch is not null)
        {
            return markerMatch.OrderId;
        }

        var direct = _allOrders.FirstOrDefault(x => string.Equals(x.Id, normalized, StringComparison.OrdinalIgnoreCase));
        if (direct is not null)
        {
            return direct.Id;
        }

        if (normalized.StartsWith("auftrag:", StringComparison.OrdinalIgnoreCase))
        {
            var parsed = normalized["auftrag:".Length..].Trim();
            if (!string.IsNullOrWhiteSpace(parsed))
            {
                var parsedMatch = _allOrders.FirstOrDefault(x => string.Equals(x.Id, parsed, StringComparison.OrdinalIgnoreCase));
                if (parsedMatch is not null)
                {
                    return parsedMatch.Id;
                }
            }
        }

        foreach (var stop in _savedTours.SelectMany(x => x.Stops ?? []))
        {
            var stopId = (stop.Id ?? string.Empty).Trim();
            var stopNumber = (stop.Auftragsnummer ?? string.Empty).Trim();
            if (!string.Equals(stopId, normalized, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(stopNumber, normalized, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var candidate = ExtractTourStopOrderId(stop);
            var candidateMatch = _allOrders.FirstOrDefault(x => string.Equals(x.Id, candidate, StringComparison.OrdinalIgnoreCase));
            if (candidateMatch is not null)
            {
                return candidateMatch.Id;
            }
        }

        return normalized;
    }

    private static bool TryParseDeliveryMarkerId(string? value, out string orderId, out string deliveryId)
    {
        const string separator = "::delivery::";
        var normalized = (value ?? string.Empty).Trim();
        var separatorIndex = normalized.IndexOf(separator, StringComparison.OrdinalIgnoreCase);
        if (separatorIndex <= 0)
        {
            orderId = string.Empty;
            deliveryId = string.Empty;
            return false;
        }

        orderId = normalized[..separatorIndex].Trim();
        deliveryId = normalized[(separatorIndex + separator.Length)..].Trim();
        return !string.IsNullOrWhiteSpace(orderId) && !string.IsNullOrWhiteSpace(deliveryId);
    }

    private async Task UpdateSelectedOrderStatusAsync(string? nextStatus)
    {
        var selected = FindSelectedOrderModel();
        var order = selected is null ? null : OrderEditPersistenceService.CreateCandidate(selected);
        if (order is null)
        {
            return;
        }

        if ((order.Products ?? []).Count > 0)
        {
            var derivedStatus = Order.ResolveOrderStatusFromProducts(order.Products);
            var currentStatus = NormalizeOrderStatus(order.OrderStatus);
            if (!string.Equals(currentStatus, derivedStatus, StringComparison.OrdinalIgnoreCase))
            {
                order.OrderStatus = derivedStatus;
                await SaveOrderCandidateAsync(order);
                RebuildOrderGrid(order.Id);
                OnPropertyChanged(nameof(RouteStops));
                OnPropertyChanged(nameof(DetailOrderStatus));
                OnPropertyChanged(nameof(DetailOrderStatusColor));
                OnPropertyChanged(nameof(DetailOrderStatusBadgeBackgroundColor));
                PublishOrderChange(order.Id, order.Id);
            }

            _suppressDetailStatusSave = true;
            try
            {
                DetailSelectedStatus = derivedStatus;
            }
            finally
            {
                _suppressDetailStatusSave = false;
            }

            StatusText = $"Status für Auftrag {order.Id} wird automatisch aus den Produktstatuswerten abgeleitet ({derivedStatus}).";
            return;
        }

        var normalizedStatus = NormalizeOrderStatus(nextStatus);
        if (string.Equals(NormalizeOrderStatus(order.OrderStatus), normalizedStatus, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        order.OrderStatus = normalizedStatus;
        await SaveOrderCandidateAsync(order);

        _suppressDetailStatusSave = true;
        try
        {
            DetailSelectedStatus = normalizedStatus;
        }
        finally
        {
            _suppressDetailStatusSave = false;
        }

        RebuildOrderGrid(order.Id);
        RebuildTourOverviewItems();
        OnPropertyChanged(nameof(RouteStops));
        OnPropertyChanged(nameof(DetailOrderStatus));
        OnPropertyChanged(nameof(DetailOrderStatusColor));
        OnPropertyChanged(nameof(DetailOrderStatusBadgeBackgroundColor));
        StatusText = $"Status für Auftrag {order.Id} gespeichert.";
        PublishOrderChange(order.Id, order.Id);
    }

    private async Task SaveOrderCandidateAsync(Order candidate)
    {
        await OrderEditPersistenceService.SaveAsync(_orderRepository, _allOrders, candidate);
        ReplaceCommittedOrder(candidate);
        OnPropertyChanged(nameof(CurrentLoadPlanNeedsReview));
    }

    private void ReplaceCommittedOrder(Order candidate)
    {
        var index = _allOrders.FindIndex(x => string.Equals(x.Id, candidate.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) _allOrders[index] = candidate;
        else _allOrders.Add(candidate);
    }

    private async Task RunDetailSaveAsync(Func<Task> save)
    {
        var markerId = SelectedOrder?.MarkerId;
        await _orderRefreshGate.WaitAsync();
        try
        {
            if (!string.Equals(markerId, SelectedOrder?.MarkerId, StringComparison.OrdinalIgnoreCase)) return;
            await save();
        }
        catch (Exception ex)
        {
            // Property setters cannot await. Always observe failures and restore the
            // committed state instead of leaving an unsaved status visible as success.
            var reloadError = string.Empty;
            try { await RefreshCoreAsync(); }
            catch (Exception reload) { reloadError = $"\n\nNeuladen ebenfalls fehlgeschlagen: {reload.Message}"; }
            StatusText = "Änderung wurde nicht gespeichert.";
            AppMessageBox.Show($"Die Änderung wurde nicht gespeichert.\n\n{ex.Message}{reloadError}",
                "Speichern fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _orderRefreshGate.Release();
        }
    }

    private static bool SyncDerivedOrderStatuses(IEnumerable<Order> orders)
    {
        var changed = false;
        foreach (var order in orders)
        {
            if (order is null)
            {
                continue;
            }

            var derivedStatus = Order.ResolveOrderStatusFromProducts(order.Products);
            if (string.Equals(NormalizeOrderStatus(order.OrderStatus), derivedStatus, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            order.OrderStatus = derivedStatus;
            changed = true;
        }

        return changed;
    }

    private async Task UpdateSelectedAvisoStatusAsync(string? nextStatus)
    {
        var selected = FindSelectedOrderModel();
        var order = selected is null ? null : OrderEditPersistenceService.CreateCandidate(selected);
        if (order is null)
        {
            return;
        }

        if (!IsOrderAssignedOrInDraftRoute(order))
        {
            _suppressDetailAvisoStatusSave = true;
            try
            {
                DetailSelectedAvisoStatus = NormalizeAvisoStatus(order.AvisoStatus);
            }
            finally
            {
                _suppressDetailAvisoStatusSave = false;
            }

            StatusText = "Avisierungsstatus kann nur für eingeplante Aufträge geändert werden.";
            return;
        }

        var previousStatus = NormalizeAvisoStatus(order.AvisoStatus);
        var normalizedStatus = NormalizeAvisoStatus(nextStatus);
        if ((string.Equals(normalizedStatus, "Informiert", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(normalizedStatus, "Bestätigt", StringComparison.OrdinalIgnoreCase)) && RouteStops.Any(x =>
                string.Equals(x.OrderId, order.Id, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(x.ScheduleConflictText)))
        {
            StatusText = "Avisierung nicht möglich: Bitte zuerst den Zeitfensterkonflikt lösen.";
            _suppressDetailAvisoStatusSave = true;
            try { DetailSelectedAvisoStatus = previousStatus; }
            finally { _suppressDetailAvisoStatusSave = false; }
            return;
        }
        if (string.Equals(previousStatus, normalizedStatus, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var keepFixedArrivalWindow = ShouldKeepFixedArrivalWindowAfterAvisoReset(previousStatus, normalizedStatus);
        order.AvisoStatus = normalizedStatus;
        var routeStop = RouteStops.FirstOrDefault(stop =>
            string.Equals(stop.OrderId, order.Id, StringComparison.OrdinalIgnoreCase));
        if (routeStop is not null)
        {
            routeStop.AvisoStatus = normalizedStatus;
        }
        if (SelectedOrder is not null &&
            string.Equals(SelectedOrder.OrderId, order.Id, StringComparison.OrdinalIgnoreCase))
        {
            SelectedOrder.AvisoStatusLabel = normalizedStatus;
        }

        await UpdateArrivalWindowFixationAsync(order, normalizedStatus, keepFixedArrivalWindow);

        _suppressDetailAvisoStatusSave = true;
        try
        {
            DetailSelectedAvisoStatus = normalizedStatus;
        }
        finally
        {
            _suppressDetailAvisoStatusSave = false;
        }

        RebuildOrderGrid(order.Id);
        RebuildTourOverviewItems();
        OnPropertyChanged(nameof(RouteStops));
        OnPropertyChanged(nameof(DetailAvisoStatus));
        PublishOrderChange(order.Id, order.Id);
        StatusText = $"Avisierungsstatus f\u00FCr Auftrag {order.Id} gespeichert.";
    }

    private async Task UpdateArrivalWindowFixationAsync(Order order, string avisoStatus, bool keepFixedArrivalWindow = false)
    {
        var shouldFix = ArrivalWindowFixation.IsFixedStatus(avisoStatus) ||
                        keepFixedArrivalWindow;
        var routeStop = RouteStops.FirstOrDefault(stop =>
            string.Equals(stop.OrderId, order.Id, StringComparison.OrdinalIgnoreCase));
        // Keep repository snapshots untouched if validation or persistence fails.
        var tours = CloneItems(await _tourRepository.LoadAsync());
        var changedTours = new List<TourRecord>();
        foreach (var tour in tours)
        {
            if (ApplyOrderArrivalWindowFixation(tour, order.Id, shouldFix)) changedTours.Add(tour);
        }

        if (changedTours.Count == 0)
        {
            await SaveOrderCandidateAsync(order);
            return;
        }

        await SaveToursAndOrdersAsync(
            _tourOrderTransactionStore is null ? tours : changedTours,
            _tourOrderTransactionStore is null
                ? _allOrders.Where(x => !string.Equals(x.Id, order.Id, StringComparison.OrdinalIgnoreCase)).Append(order).ToList()
                : [order]);
        ReplaceCommittedOrder(order);
        _dataSyncService.PublishTours(_instanceId, order.AssignedTourId, order.AssignedTourId);

        if (routeStop is not null)
        {
            routeStop.FixedArrivalRangeText = shouldFix ? routeStop.EtaRangeText : string.Empty;
        }

        await LoadSavedToursAsync(ResolveCurrentTourId());
    }

    private bool ApplyOrderArrivalWindowFixation(TourRecord tour, string orderId, bool shouldFix)
    {
        var targets = tour.Stops.Where(stop => string.Equals(ExtractTourStopOrderId(stop), orderId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (targets.Count == 0) return false;
        foreach (var stop in targets)
        {
            if (shouldFix)
            {
                var displayed = tour.Id == ResolveCurrentTourId()
                    ? RouteStops.FirstOrDefault(item => MatchesScheduleStop(item, stop)) : null;
                if (displayed is not null && TryParseArrivalRange(displayed.EtaRangeText, out var start, out var end))
                {
                    // The currently displayed range is the promise the dispatcher is confirming.
                    // Recapture it even when a stale persisted flag already marks the stop as fixed;
                    // otherwise an older stored range can replace what was visible at the status change.
                    stop.IsArrivalWindowFixed = false;
                    ArrivalWindowFixation.Apply(stop, shouldFix, start, end);
                }
            }
            // Existing promises and windows of the same order on other tours must never be replaced by the current pin's window.
            stop.IsArrivalWindowFixed = shouldFix;
        }
        _scheduleService.ApplySchedule(tour);
        if (shouldFix && targets.Any(stop => stop.ScheduleConflict))
            throw new InvalidOperationException("Avisierung nicht möglich: " + string.Join(" ", targets.Where(stop => stop.ScheduleConflict).Select(stop => stop.ScheduleConflictText)));
        return true;
    }

    private static bool ShouldKeepFixedArrivalWindowAfterAvisoReset(string previousStatus, string nextStatus)
    {
        var wasFixedByAviso = string.Equals(previousStatus, "Informiert", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(previousStatus, "Bestätigt", StringComparison.OrdinalIgnoreCase);
        if (!wasFixedByAviso || !string.Equals(nextStatus, "nicht avisiert", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var result = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            "Der Auftrag ist nicht mehr avisiert. Soll das bisher fixierte Zeitfenster freigegeben und anhand der aktuellen Route neu berechnet werden?",
            "Zeitfenster neu berechnen?",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        return result != MessageBoxResult.Yes;
    }

    private static bool TryParseArrivalRange(string? text, out string start, out string end)
    {
        start = string.Empty;
        end = string.Empty;
        var parts = (text ?? string.Empty).Split(['-', '–'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            !TimeOnly.TryParseExact(parts[0], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedStart) ||
            !TimeOnly.TryParseExact(parts[1], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedEnd))
        {
            return false;
        }

        start = parsedStart.ToString("HH:mm", CultureInfo.InvariantCulture);
        end = parsedEnd.ToString("HH:mm", CultureInfo.InvariantCulture);
        return true;
    }

    private static bool SynchronizePartialDeliveries(IEnumerable<Order> orders)
    {
        var service = new OrderDeliveryService();
        var changed = false;
        foreach (var order in orders)
        {
            changed |= service.Normalize(order);
            changed |= service.EnsureRemainderDelivery(order) is not null;
            changed |= service.DistributeOrderNotesToDeliveries(order);
        }
        return changed;
    }

    private static IReadOnlyList<Order> DeduplicateOrders(IEnumerable<Order> orders)
    {
        var result = new List<Order>();
        var seenOrderIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var order in orders)
        {
            var orderId = (order.Id ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(orderId) || seenOrderIds.Add(orderId))
            {
                result.Add(order);
            }
        }

        return result;
    }

    private void RefreshRouteStopsFromOrders(OrderChangedEventArgs args)
    {
        var removedAny = false;
        var coordinatesChanged = false;
        foreach (var stop in RouteStops.Where(x => IsOrderStop(x) && !IsManualStop(x)).ToList())
        {
            if (!string.IsNullOrWhiteSpace(args.PreviousOrderId) &&
                string.Equals(stop.OrderId, args.PreviousOrderId, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(args.CurrentOrderId))
            {
                stop.OrderId = args.CurrentOrderId;
            }

            var order = _allOrders.FirstOrDefault(x => string.Equals(x.Id, stop.OrderId, StringComparison.OrdinalIgnoreCase));
            if (order is null)
            {
                RouteStops.Remove(stop);
                removedAny = true;
                continue;
            }

            stop.Customer = ResolveRouteStopName(order);
            stop.Address = BuildRouteStopAddressLine(
                ResolveStreet(order),
                ResolvePostalCodeCity(order),
                order.Address);
            var latitude = order.Location?.Latitude ?? stop.Latitude;
            var longitude = order.Location?.Longitude ?? stop.Longitude;
            coordinatesChanged |= !stop.Latitude.Equals(latitude) || !stop.Longitude.Equals(longitude);
            stop.Latitude = latitude;
            stop.Longitude = longitude;
            stop.IsArchivedOrder = order.IsArchived;
            stop.AvisoStatus = NormalizeAvisoStatus(order.AvisoStatus);
        }

        if (removedAny)
        {
            RebuildPositions();
            return;
        }

        if (coordinatesChanged) RequestRouteGeometryRebuild();
    }

    private bool IsRouteStopArchived(string? orderId)
    {
        var normalizedOrderId = (orderId ?? string.Empty).Trim();
        return !string.IsNullOrWhiteSpace(normalizedOrderId) &&
               _allOrders.FirstOrDefault(x => string.Equals(x.Id, normalizedOrderId, StringComparison.OrdinalIgnoreCase))?.IsArchived == true;
    }

    private static string? ResolvePreferredOrderId(OrderChangedEventArgs args, string? currentOrderId)
    {
        if (!string.IsNullOrWhiteSpace(currentOrderId) &&
            string.Equals(currentOrderId, args.PreviousOrderId, StringComparison.OrdinalIgnoreCase))
        {
            return args.CurrentOrderId;
        }

        return currentOrderId;
    }

    private void PublishOrderChange(string? previousOrderId, string? currentOrderId)
    {
        RebuildTourOverviewItems();
        _dataSyncService.PublishOrders(_instanceId, previousOrderId, currentOrderId);
    }

    private void RefreshRouteVisualsAfterOrderMutation()
    {
        var toursById = _savedTours.ToLookup(tour => tour.Id);
        foreach (var row in TourOverviewItems)
        {
            if (toursById[row.TourId].FirstOrDefault() is { } tour)
                row.FixedDescription = BuildFixedDescription(tour);
        }
        UpdateRouteSummary();
        RebuildPlannedTourRouteOverlays();
    }

    private void OnDataChanged(object? sender, AppDataChangedEventArgs args)
    {
        if (args.SourceId == _instanceId)
        {
            return;
        }

        var relevantKinds = AppDataKind.Orders | AppDataKind.Tours | AppDataKind.Vehicles | AppDataKind.Employees | AppDataKind.Settings;
        if ((args.Kinds & relevantKinds) == AppDataKind.None)
        {
            return;
        }

        RefreshAfterRemoteChangeAsync(args).Forget(ex => Debug.WriteLine($"Map synchronization failed: {ex.Message}"));
    }

    private async Task ReloadMapDisplaySettingsAsync()
    {
        try
        {
            var settings = await _settingsRepository.LoadAsync();
            var nextTomTomApiKey = (settings.TomTomApiKey ?? string.Empty).Trim();
            if (!string.Equals(_tomTomApiKey, nextTomTomApiKey, StringComparison.Ordinal))
            {
                _tomTomApiKey = nextTomTomApiKey;
                OnPropertyChanged(nameof(TomTomApiKey));
            }
            var userPreference = settings.ResolveUserPreference(ResolveCurrentSettingsUserName(settings));
            var nextCompanyName = string.IsNullOrWhiteSpace(settings.CompanyName) ? "Firma" : settings.CompanyName.Trim();
            var nextCompanyAddress = BuildCompanyAddressText(settings.CompanyStreet, settings.CompanyPostalCode, settings.CompanyCity);
            var nextCompanyLocation = await AddressGeocodingService.TryGeocodeAddressAsync(
                settings.CompanyStreet,
                settings.CompanyPostalCode,
                settings.CompanyCity,
                nextCompanyAddress,
                _tomTomApiKey,
                _geocodeCachePath);
            var nextScale = userPreference.PinInfoCardScale is >= 0.7d and <= 1.8d
                ? userPreference.PinInfoCardScale
                : AppSettings.DefaultPinInfoCardScale;
            var nextZoomBehaviorStrength = userPreference.PinInfoCardZoomBehaviorStrength is >= 0.2d and <= 4.0d
                ? userPreference.PinInfoCardZoomBehaviorStrength
                : AppSettings.DefaultPinInfoCardZoomBehaviorStrength;
            var nextMapOpenPinInfoCardOnHover = userPreference.MapOpenPinInfoCardOnHover;
            var nextMapRouteCapacityWarningThresholdPercent = userPreference.MapRouteCapacityWarningThresholdPercent is < 0 or > 100
                ? AppSettings.DefaultMapRouteCapacityWarningThresholdPercent
                : userPreference.MapRouteCapacityWarningThresholdPercent;
            var nextStatusColorNotSpecified = NormalizeStatusColor(userPreference.StatusColorNotSpecified, AppSettings.DefaultStatusColorNotSpecified);
            var nextStatusColorOrdered = NormalizeStatusColor(userPreference.StatusColorOrdered, AppSettings.DefaultStatusColorOrdered);
            var nextStatusColorOnTheWay = NormalizeStatusColor(userPreference.StatusColorOnTheWay, AppSettings.DefaultStatusColorOnTheWay);
            var nextStatusColorPartiallyReady = NormalizeStatusColor(userPreference.StatusColorPartiallyReady, AppSettings.DefaultStatusColorPartiallyReady);
            var nextStatusColorPendingPreparation = NormalizeStatusColor(userPreference.StatusColorPendingPreparation, AppSettings.DefaultStatusColorPendingPreparation);
            var nextStatusColorInStock = NormalizeStatusColor(userPreference.StatusColorInStock, AppSettings.DefaultStatusColorInStock);
            var nextStatusColorPlanned = NormalizeStatusColor(userPreference.StatusColorPlanned, AppSettings.DefaultStatusColorPlanned);
            var nextMapUseDistinctPlannedTourColors = userPreference.MapUseDistinctPlannedTourColors;
            var nextMapAutoOpenDetailsOnPinSelection = userPreference.MapAutoOpenDetailsOnPinSelection;
            var nextTrafficBufferPercentFrom0500To0730 = ResolveTrafficBufferPercent(
                userPreference.TrafficBufferPercentFrom0500To0730,
                userPreference.TrafficBufferPercentPerThirtyMinutes,
                AppSettings.DefaultTrafficBufferPercentFrom0500To0730);
            var nextTrafficBufferPercentFrom0730To0900 = ResolveTrafficBufferPercent(
                userPreference.TrafficBufferPercentFrom0730To0900,
                userPreference.TrafficBufferPercentPerThirtyMinutes,
                AppSettings.DefaultTrafficBufferPercentFrom0730To0900);
            var nextTrafficBufferPercentFrom0900To1530 = ResolveTrafficBufferPercent(
                userPreference.TrafficBufferPercentFrom0900To1530,
                userPreference.TrafficBufferPercentPerThirtyMinutes,
                AppSettings.DefaultTrafficBufferPercentFrom0900To1530);
            var nextTrafficBufferPercentFrom1530To1830 = ResolveTrafficBufferPercent(
                userPreference.TrafficBufferPercentFrom1530To1830,
                userPreference.TrafficBufferPercentPerThirtyMinutes,
                AppSettings.DefaultTrafficBufferPercentFrom1530To1830);
            var nextTomTomTrafficSeverityMode = AppSettings.NormalizeTomTomTrafficSeverityMode(userPreference.TomTomTrafficSeverityMode);
            var nextStayMinutesFreiBordsteinkante = AppSettings.NormalizeStayMinutes(
                settings.StayMinutesFreiBordsteinkante,
                AppSettings.DefaultStayMinutesFreiBordsteinkante);
            var nextStayMinutesMitVerteilung = AppSettings.NormalizeStayMinutes(
                settings.StayMinutesMitVerteilung,
                AppSettings.DefaultStayMinutesMitVerteilung);
            var nextStayMinutesMitVerteilungMontage = AppSettings.NormalizeStayMinutes(
                settings.StayMinutesMitVerteilungMontage,
                AppSettings.DefaultStayMinutesMitVerteilungMontage);
            var nextAvisoEmailSubjectTemplate = string.IsNullOrWhiteSpace(userPreference.AvisoEmailSubjectTemplate)
                ? AppSettings.DefaultAvisoEmailSubjectTemplate
                : userPreference.AvisoEmailSubjectTemplate.Trim();
            var changed = false;
            var routeRebuildRequired = false;

            _avisoEmailSubjectTemplate = nextAvisoEmailSubjectTemplate;

            if (Math.Abs(_pinInfoCardScale - nextScale) > 0.0001d)
            {
                _pinInfoCardScale = nextScale;
                OnPropertyChanged(nameof(PinInfoCardScale));
                OnPropertyChanged(nameof(PinInfoCardScalePercentText));
                changed = true;
            }

            if (Math.Abs(_pinInfoCardZoomBehaviorStrength - nextZoomBehaviorStrength) > 0.0001d)
            {
                _pinInfoCardZoomBehaviorStrength = nextZoomBehaviorStrength;
                OnPropertyChanged(nameof(PinInfoCardZoomBehaviorStrength));
                OnPropertyChanged(nameof(PinInfoCardZoomBehaviorStrengthText));
                changed = true;
            }

            if (_mapOpenPinInfoCardOnHover != nextMapOpenPinInfoCardOnHover)
            {
                _mapOpenPinInfoCardOnHover = nextMapOpenPinInfoCardOnHover;
                OnPropertyChanged(nameof(MapOpenPinInfoCardOnHover));
                changed = true;
            }

            if (_mapRouteCapacityWarningThresholdPercent != nextMapRouteCapacityWarningThresholdPercent)
            {
                _mapRouteCapacityWarningThresholdPercent = nextMapRouteCapacityWarningThresholdPercent;
                RebuildPlannedTourRouteOverlays();
                changed = true;
            }

            if (_statusColorNotSpecified != nextStatusColorNotSpecified ||
                _statusColorOrdered != nextStatusColorOrdered ||
                _statusColorOnTheWay != nextStatusColorOnTheWay ||
                _statusColorPartiallyReady != nextStatusColorPartiallyReady ||
                _statusColorPendingPreparation != nextStatusColorPendingPreparation ||
                _statusColorInStock != nextStatusColorInStock ||
                _statusColorPlanned != nextStatusColorPlanned)
            {
                _statusColorNotSpecified = nextStatusColorNotSpecified;
                _statusColorOrdered = nextStatusColorOrdered;
                _statusColorOnTheWay = nextStatusColorOnTheWay;
                _statusColorPartiallyReady = nextStatusColorPartiallyReady;
                _statusColorPendingPreparation = nextStatusColorPendingPreparation;
                _statusColorInStock = nextStatusColorInStock;
                _statusColorPlanned = nextStatusColorPlanned;
                ProductStatusVisualService.Configure(
                    _statusColorNotSpecified,
                    _statusColorOrdered,
                    _statusColorOnTheWay,
                    _statusColorInStock);
                NotifyLegendColorsChanged();
                changed = true;
            }

            if (_mapUseDistinctPlannedTourColors != nextMapUseDistinctPlannedTourColors)
            {
                _mapUseDistinctPlannedTourColors = nextMapUseDistinctPlannedTourColors;
                RebuildPlannedTourRouteOverlays();
                changed = true;
            }

            if (_mapAutoOpenDetailsOnPinSelection != nextMapAutoOpenDetailsOnPinSelection)
            {
                _mapAutoOpenDetailsOnPinSelection = nextMapAutoOpenDetailsOnPinSelection;
            }

            if (_trafficBufferPercentFrom0500To0730 != nextTrafficBufferPercentFrom0500To0730 ||
                _trafficBufferPercentFrom0730To0900 != nextTrafficBufferPercentFrom0730To0900 ||
                _trafficBufferPercentFrom0900To1530 != nextTrafficBufferPercentFrom0900To1530 ||
                _trafficBufferPercentFrom1530To1830 != nextTrafficBufferPercentFrom1530To1830)
            {
                _trafficBufferPercentFrom0500To0730 = nextTrafficBufferPercentFrom0500To0730;
                _trafficBufferPercentFrom0730To0900 = nextTrafficBufferPercentFrom0730To0900;
                _trafficBufferPercentFrom0900To1530 = nextTrafficBufferPercentFrom0900To1530;
                _trafficBufferPercentFrom1530To1830 = nextTrafficBufferPercentFrom1530To1830;
                _scheduleService.SetTrafficBufferPercentProfile(
                    _trafficBufferPercentFrom0500To0730,
                    _trafficBufferPercentFrom0730To0900,
                    _trafficBufferPercentFrom0900To1530,
                    _trafficBufferPercentFrom1530To1830);
                routeRebuildRequired = true;
            }

            if (!string.Equals(_tomTomTrafficSeverityMode, nextTomTomTrafficSeverityMode, StringComparison.Ordinal))
            {
                _tomTomTrafficSeverityMode = nextTomTomTrafficSeverityMode;
                routeRebuildRequired = true;
            }

            _stayMinutesFreiBordsteinkante = nextStayMinutesFreiBordsteinkante;
            _stayMinutesMitVerteilung = nextStayMinutesMitVerteilung;
            _stayMinutesMitVerteilungMontage = nextStayMinutesMitVerteilungMontage;

            if (!string.Equals(_companyName, nextCompanyName, StringComparison.Ordinal) ||
                !string.Equals(_companyAddress, nextCompanyAddress, StringComparison.Ordinal) ||
                !AreGeoPointsEqual(_companyLocation, nextCompanyLocation))
            {
                _companyName = nextCompanyName;
                _companyAddress = nextCompanyAddress;
                _companyLocation = nextCompanyLocation;
                EnsureCompanyAnchors();
                OnPropertyChanged(nameof(CompanyMarker));
                changed = true;
                routeRebuildRequired = true;
            }

            if (changed)
            {
                OnPropertyChanged(nameof(RouteVisualRevision));
            }

            if (routeRebuildRequired && HasRebuildableCurrentRoute())
            {
                RequestRouteGeometryRebuild();
            }
        }
        catch
        {
            // Ignore transient settings reload errors; regular refresh paths still recover state.
        }
    }
    private string BuildAvisoEmailSubject(string orderId)
    {
        var template = string.IsNullOrWhiteSpace(_avisoEmailSubjectTemplate)
            ? AppSettings.DefaultAvisoEmailSubjectTemplate
            : _avisoEmailSubjectTemplate;

        if (template.Contains("X", StringComparison.Ordinal))
        {
            return template.Replace("X", orderId, StringComparison.Ordinal);
        }

        return $"{template} {orderId}".Trim();
    }

    private static bool AreGeoPointsEqual(GeoPoint? left, GeoPoint? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return Math.Abs(left.Latitude - right.Latitude) < 0.000001d &&
               Math.Abs(left.Longitude - right.Longitude) < 0.000001d;
    }

    private void EnsureCompanyAnchors()
    {
        var movable = RouteStops.Where(x => !IsCompanyStop(x)).ToList();
        var nextStops = new List<RouteStopItem>();

        var position = 1;
        var start = RouteStops.FirstOrDefault(s => s.OrderId == CompanyStartStopId) ?? new RouteStopItem();
        start.Position = position++;
        start.OrderId = CompanyStartStopId;
        start.Customer = string.Empty;
        start.Address = _companyName;
        start.Latitude = _companyLocation?.Latitude ?? double.NaN;
        start.Longitude = _companyLocation?.Longitude ?? double.NaN;
        start.IsCompanyAnchor = true;
        start.PlannedStayMinutes = 0;
        nextStops.Add(start);

        foreach (var stop in movable)
        {
            stop.Position = position++;
            stop.IsCompanyAnchor = false;
            nextStops.Add(stop);
        }

        var end = RouteStops.FirstOrDefault(s => s.OrderId == CompanyEndStopId) ?? new RouteStopItem();
        end.Position = position;
        end.OrderId = CompanyEndStopId;
        end.Customer = string.Empty;
        end.Address = _companyName;
        end.Latitude = _companyLocation?.Latitude ?? double.NaN;
        end.Longitude = _companyLocation?.Longitude ?? double.NaN;
        end.IsCompanyAnchor = true;
        end.PlannedStayMinutes = 0;
        nextStops.Add(end);
        if (!RouteStops.SequenceEqual(nextStops)) RouteStops.ReplaceAll(nextStops);
    }

    private void EnsureCompanyAnchorOrdering()
    {
        var start = RouteStops.FirstOrDefault(x => IsCompanyStop(x) && string.Equals(x.OrderId, CompanyStartStopId, StringComparison.OrdinalIgnoreCase));
        var end = RouteStops.FirstOrDefault(x => IsCompanyStop(x) && string.Equals(x.OrderId, CompanyEndStopId, StringComparison.OrdinalIgnoreCase));
        if (start is null || end is null)
        {
            return;
        }

        var middle = RouteStops
            .Where(x => !IsCompanyStop(x))
            .ToList();

        RouteStops.ReplaceAll([start, .. middle, end]);
    }

    private static bool IsCompanyStop(RouteStopItem stop)
    {
        return stop.IsCompanyAnchor || IsCompanyOrderId(stop.OrderId);
    }

    private bool HasRebuildableCurrentRoute()
    {
        return RouteStops.Any(x =>
            !IsPauseStop(x) &&
            !IsCompanyStop(x) &&
            !double.IsNaN(x.Latitude) &&
            !double.IsNaN(x.Longitude) &&
            x.Latitude is >= -90 and <= 90 &&
            x.Longitude is >= -180 and <= 180);
    }

    private void UpdateRouteSelectionVisuals(RouteStopItem? selectedStop, bool selectLeg)
    {
        foreach (var stop in RouteStops)
        {
            var isSelected = selectedStop is not null && ReferenceEquals(stop, selectedStop);
            stop.IsStopSelected = isSelected && !selectLeg;
            stop.IsLegSelected = isSelected && selectLeg;
        }
    }

    private static bool IsPauseStop(RouteStopItem stop)
    {
        var orderId = (stop.OrderId ?? string.Empty).Trim();
        return stop.IsPauseStop || orderId.StartsWith(PauseStopIdPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsManualStop(RouteStopItem stop)
    {
        var orderId = (stop.OrderId ?? string.Empty).Trim();
        return stop.IsManualStop || orderId.StartsWith(ManualStopIdPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOrderStop(RouteStopItem stop)
    {
        return !IsCompanyStop(stop) && !IsPauseStop(stop);
    }

    private static bool IsCompanyOrderId(string? orderId)
    {
        var id = (orderId ?? string.Empty).Trim();
        return string.Equals(id, CompanyStartStopId, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(id, CompanyEndStopId, StringComparison.OrdinalIgnoreCase) ||
               id.StartsWith("__company_", StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildTourOverviewItems()
    {
        RouteOverviewRows.Clear();
        TourOverviewItems.Clear();
        foreach (var tour in _savedTours
                     .OrderBy(t => ParseDateForSort(t.Date))
                     .ThenBy(t => BuildTourLookupLabel(t), StringComparer.OrdinalIgnoreCase))
        {
            var parsedDate = ParseDateForSort(tour.Date);
            var dateText = parsedDate == DateTime.MinValue
                ? (tour.Date ?? string.Empty).Trim()
                : parsedDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            var startTimeText = string.IsNullOrWhiteSpace(tour.StartTime)
                ? "--:--"
                : (tour.StartTime ?? string.Empty).Trim();
            var stopCount = (tour.Stops ?? []).Count(IsCustomerTourStop);
            var totalWeightKg = ResolveSavedTourTotalWeightKg(tour);
            var employeeNames = (tour.EmployeeIds ?? [])
                .Select(ResolveEmployeeLabel)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(ExtractEmployeeFirstName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var assignments = BuildVehicleAssignments(tour.VehicleId, tour.TrailerId, tour.SecondaryVehicleId, tour.SecondaryTrailerId, tour.AdditionalVehicles);
            var loadCapacityKg = assignments
                .Select(assignment => VehicleCombinationDisplayResolver.Resolve(_vehicleData, assignment.VehicleId, assignment.TrailerId))
                .Sum(display => display.VehiclePayloadKg.GetValueOrDefault() + display.TrailerLoadKg.GetValueOrDefault());
            var status = ResolveTourOverviewStatus(tour, parsedDate);
            TourOverviewItems.Add(new SavedTourOverviewItem(
                tour.Id,
                BuildTourLookupLabel(tour),
                dateText,
                startTimeText,
                stopCount,
                status.Label,
                status.Background,
                status.Foreground,
                status.Glyph,
                string.Join(", ", employeeNames),
                totalWeightKg,
                loadCapacityKg)
            {
                CalendarWeekSuffix = parsedDate == DateTime.MinValue ? string.Empty : $" (KW {ISOWeek.GetWeekOfYear(parsedDate)})",
                IsFull = tour.IsFull,
                FixedDescription = BuildFixedDescription(tour),
                FullDescription = TourFullWarning.Description(tour),
                VehicleName = string.IsNullOrWhiteSpace(tour.VehicleId) ? "Nicht zugewiesen" :
                    _vehicleData.Vehicles.FirstOrDefault(vehicle => string.Equals(vehicle.Id, tour.VehicleId, StringComparison.OrdinalIgnoreCase))?.Name ?? tour.VehicleId,
                TrailerName = string.IsNullOrWhiteSpace(tour.TrailerId) ? string.Empty :
                    _vehicleData.Trailers.FirstOrDefault(trailer => string.Equals(trailer.Id, tour.TrailerId, StringComparison.OrdinalIgnoreCase))?.Name ?? tour.TrailerId,
                VehicleCombinationLines = BuildVehicleCombinationLines(assignments)
            });
        }
        foreach (var tour in TourOverviewItems) RouteOverviewRows.Add(tour);
        InsertMapCalendarEntries();
    }

    private bool HasFixedDeliveryOrder(IEnumerable<string> orderIds) => FindFixedDeliveryOrders(orderIds).Any();

    private IEnumerable<Order> FindFixedDeliveryOrders(IEnumerable<string> orderIds)
    {
        var ids = orderIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _allOrders.Where(order => ids.Contains(order.Id) && order.DeliveryDate.HasValue && !order.DeliveryCanOccurEarlier);
    }

    private string BuildFixedDescription(TourRecord tour)
    {
        var reasons = new List<string>();
        if (tour.IsManuallyFixed) reasons.Add("Manuell als fix markiert");

        var orderIds = FindFixedDeliveryOrders(ExtractNonCompanyTourOrderIds(tour))
            .Select(order => order.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (orderIds.Count == 1)
            reasons.Add($"Fix-Lieferdatum bei Auftrag {orderIds[0]}");
        else if (orderIds.Count > 1)
            reasons.Add($"Fix-Lieferdatum bei Aufträgen {string.Join(", ", orderIds)}");

        return string.Join(Environment.NewLine, reasons);
    }

    internal async Task RefreshMapCalendarEntriesAsync()
    {
        if (CalendarEntryStore is not { } store) return;
        var revision = ++_mapCalendarRefreshRevision;
        var entries = await store.LoadAsync();
        if (revision != _mapCalendarRefreshRevision) return;

        _mapCalendarEntries = entries.Where(entry => entry.ShowInMapTab)
            .Select(entry => new MapCalendarEntryRow(entry.Id, ParseDateForSort(entry.Date), entry.Title, entry.Time,
                entry.Description, entry.ColorHex))
            .Where(entry => entry.Date != DateTime.MinValue)
            .OrderBy(entry => entry.Date).ThenBy(entry => entry.Time, StringComparer.Ordinal)
            .ToList();
        foreach (var previous in RouteOverviewRows.OfType<MapCalendarEntryRow>().ToList())
            RouteOverviewRows.Remove(previous);
        InsertMapCalendarEntries();
    }

    private void InsertMapCalendarEntries()
    {
        var index = 0;
        foreach (var entry in _mapCalendarEntries)
        {
            while (index < RouteOverviewRows.Count && RouteOverviewRows[index] is SavedTourOverviewItem tour &&
                   ParseDateForSort(tour.DateText) <= entry.Date)
                index++;
            RouteOverviewRows.Insert(index++, entry);
        }
    }

    private (string Label, string Background, string Foreground, string Glyph) ResolveTourOverviewStatus(TourRecord tour, DateTime parsedDate)
    {
        var tourDate = parsedDate == DateTime.MinValue ? DateTime.MaxValue.Date : parsedDate.Date;
        if (tourDate < DateTime.Today)
        {
            return ("Abgeschlossen", "#DCFCE7", "#15803D", "\uE73E");
        }

        if (tourDate == DateTime.Today)
        {
            return ("Aktiv", "#F3E8FF", "#7E22CE", "\uE768");
        }

        var avisoStates = ResolveTourAvisoStates(tour);

        if (avisoStates.Count > 0 && avisoStates.All(status => string.Equals(status, "Bestätigt", StringComparison.OrdinalIgnoreCase)))
        {
            return ("Bestätigt", "#DCFCE7", "#15803D", "\uE73E");
        }

        if (avisoStates.Count > 0 &&
            avisoStates.All(status => !string.Equals(status, "nicht avisiert", StringComparison.OrdinalIgnoreCase)))
        {
            return ("Avisiert", "#FFEDD5", "#EA580C", "\uE121");
        }

        return ("Geplant", "#FEE2E2", "#DC2626", "\uE121");
    }

    private List<string> ResolveTourAvisoStates(TourRecord tour)
    {
        var orderIds = (tour.Stops ?? [])
            .Where(stop => IsCustomerTourStop(stop) && !IsManualTourStop(stop))
            .Select(ExtractTourStopOrderId)
            .Where(orderId => !string.IsNullOrWhiteSpace(orderId))
            .Select(orderId => orderId.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return orderIds
            .Select(orderId => _allOrders.FirstOrDefault(order => string.Equals(order.Id, orderId, StringComparison.OrdinalIgnoreCase)))
            .Select(order => NormalizeAvisoStatus(order?.AvisoStatus))
            .Concat((tour.Stops ?? []).Where(IsManualTourStop).Where(x => x.ManualAvisoStatus != "Keine Avisierung nötig").Select(x => x.ManualAvisoStatus)).ToList();

    }

    private void ApplyTourOverviewSelection(SavedTourOverviewItem? selection)
    {
        _selectedTourOverviewId = selection?.TourId ?? 0;
        OnPropertyChanged(nameof(PlannedTourOverlayHighlightTourId));
        RebuildPlannedTourRouteOverlays();
        // Rebuilding the overview can clear and restore its selection. It must
        // never replace the loaded route's time or discard its unsaved changes.
        if (_activeTourId > 0) return;
        if (_selectedTourOverviewId <= 0)
        {
            UpdateRouteSummary();
            SetRouteChanged(false);
            RaiseCommandStates();
            return;
        }

        var selectedTour = _savedTours.FirstOrDefault(x => x.Id == _selectedTourOverviewId);
        if (selectedTour is null)
        {
            UpdateRouteSummary();
            SetRouteChanged(false);
            RaiseCommandStates();
            return;
        }

        var (hour, minute) = ParseStartTimePartsOrDefault(selectedTour.StartTime);
        _suppressRouteChangeTracking = true;
        try
        {
            RouteStartHour = hour;
            RouteStartMinute = minute;
        }
        finally
        {
            _suppressRouteChangeTracking = false;
        }

        UpdateRouteSummary();
        SetRouteChanged(false);
        RaiseCommandStates();
    }

    private void NotifyRoutePanelVisibilityChanged()
    {
        OnPropertyChanged(nameof(ShowRouteStopsPanel));
        OnPropertyChanged(nameof(ShowTourOverviewPanel));
        OnPropertyChanged(nameof(PlannedTourOverlayHighlightTourId));
        OnPropertyChanged(nameof(CanEditDetailAvisoStatus));
    }

    private static string NormalizeTimePart(string? value, int max)
    {
        if (!int.TryParse(value, out var parsed))
        {
            parsed = 0;
        }

        parsed = Math.Clamp(parsed, 0, max);
        return parsed.ToString("00");
    }

    private static string NormalizeTimeInputPartForEditing(string? value)
    {
        return new string((value ?? string.Empty).Where(char.IsDigit).Take(2).ToArray());
    }

    private bool HasAssignedPrimaryVehicle()
    {
        return !string.IsNullOrWhiteSpace(_currentRouteVehicleId) &&
               _vehicleData.Vehicles.Any(x => string.Equals(x.Id, _currentRouteVehicleId, StringComparison.OrdinalIgnoreCase));
    }

    private Vehicle? ResolvePrimaryAssignedVehicle()
    {
        if (string.IsNullOrWhiteSpace(_currentRouteVehicleId))
        {
            return null;
        }

        return _vehicleData.Vehicles.FirstOrDefault(x => string.Equals(x.Id, _currentRouteVehicleId, StringComparison.OrdinalIgnoreCase));
    }

    private TomTomRoutingService GetTomTomRoutingServiceForCurrentRoute()
    {
        var maxSpeedKmh = ResolveCurrentRouteMaxSpeedKmh();
        if (_tomTomUseVehicleDimensions || _tomTomUseVehicleWeightRestrictions || maxSpeedKmh > 0)
        {
            var vehicle = ResolvePrimaryAssignedVehicle();
            var dimensions = vehicle?.ExternalDimensions;
            var hasWeightRestriction = _tomTomUseVehicleWeightRestrictions && (vehicle?.GrossWeightKg ?? 0) > 0;
            if (dimensions is not null || hasWeightRestriction || maxSpeedKmh > 0)
            {
                var lengthMeters = _tomTomUseVehicleDimensions ? Math.Clamp((dimensions?.LengthCm ?? 0) / 100d, 0d, 50d) : 0d;
                var widthMeters = _tomTomUseVehicleDimensions ? Math.Clamp((dimensions?.WidthCm ?? 0) / 100d, 0d, 10d) : 0d;
                var heightMeters = _tomTomUseVehicleDimensions ? Math.Clamp((dimensions?.HeightCm ?? 0) / 100d, 0d, 10d) : 0d;
                var weightKg = hasWeightRestriction ? Math.Clamp(vehicle?.GrossWeightKg ?? 0, 0, 100000) : 0;
                var hasRoutingConstraint = lengthMeters > 0d || widthMeters > 0d || heightMeters > 0d || weightKg > 0 || maxSpeedKmh > 0;
                if (hasRoutingConstraint)
                {
                    var profile = new TomTomRoutingProfile(
                        global::Tourenplaner.CSharp.App.Services.TomTomRoutingMode.HeightAware,
                        heightMeters,
                        lengthMeters,
                        widthMeters,
                        weightKg,
                        maxSpeedKmh,
                        ResolveTomTomTrafficSeverityMode(_tomTomTrafficSeverityMode),
                        _tomTomAvoidFerries);
                    return new TomTomRoutingService(_tomTomApiKey, profile);
                }
            }
        }

        return new TomTomRoutingService(
            _tomTomApiKey,
            TomTomRoutingProfile.Default with
            {
                TrafficSeverityMode = ResolveTomTomTrafficSeverityMode(_tomTomTrafficSeverityMode),
                AvoidFerries = _tomTomAvoidFerries
            });
    }

    private int ResolveCurrentRouteMaxSpeedKmh()
    {
        var hasVehicle = !string.IsNullOrWhiteSpace(_currentRouteVehicleId) || !string.IsNullOrWhiteSpace(_currentRouteSecondaryVehicleId);
        if (!hasVehicle)
        {
            return 0;
        }

        var hasTrailer = !string.IsNullOrWhiteSpace(_currentRouteTrailerId) || !string.IsNullOrWhiteSpace(_currentRouteSecondaryTrailerId) || _currentRouteAdditionalVehicles.Any(x => !string.IsNullOrWhiteSpace(x.TrailerId));
        return hasTrailer
            ? Math.Clamp(_tomTomVehicleWithTrailerMaxSpeedKmh, 1, 250)
            : Math.Clamp(_tomTomVehicleOnlyMaxSpeedKmh, 1, 250);
    }

    public async Task UpdateMapOverlayOptionsAsync(string style, bool showTrafficFlow, bool showTrafficIncidents, bool showRoadLabels, bool showPoi, bool useVehicleDimensions, bool useVehicleWeightRestrictions, bool useDepartAtTraffic, bool avoidFerries)
    {
        var hasLoadedRoute = RouteStops.Any(IsOrderStop);
        if (hasLoadedRoute &&
            (useVehicleDimensions || useVehicleWeightRestrictions) &&
            !HasAssignedPrimaryVehicle())
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Bitte ordnen Sie der Tour zuerst ein Fahrzeug zu, damit Fahrzeugmasse berücksichtigt werden können.",
                "Fahrzeug zuordnen",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            useVehicleDimensions = false;
            useVehicleWeightRestrictions = false;
        }

        var normalizedStyle = NormalizeMapOverlayStyle(style);
        var changed = false;
        var routingOptionsChanged = false;

        if (!string.Equals(_tomTomMapOverlayStyle, normalizedStyle, StringComparison.OrdinalIgnoreCase))
        {
            _tomTomMapOverlayStyle = normalizedStyle;
            OnPropertyChanged(nameof(TomTomMapOverlayStyle));
            changed = true;
        }

        if (_tomTomShowTrafficFlow != showTrafficFlow)
        {
            _tomTomShowTrafficFlow = showTrafficFlow;
            OnPropertyChanged(nameof(TomTomShowTrafficFlow));
            changed = true;
        }

        if (_tomTomShowTrafficIncidents != showTrafficIncidents)
        {
            _tomTomShowTrafficIncidents = showTrafficIncidents;
            OnPropertyChanged(nameof(TomTomShowTrafficIncidents));
            changed = true;
        }

        if (_tomTomShowRoadLabels != showRoadLabels)
        {
            _tomTomShowRoadLabels = showRoadLabels;
            OnPropertyChanged(nameof(TomTomShowRoadLabels));
            changed = true;
        }

        if (_tomTomShowPoi != showPoi)
        {
            _tomTomShowPoi = showPoi;
            OnPropertyChanged(nameof(TomTomShowPoi));
            changed = true;
        }

        if (_tomTomUseVehicleDimensions != useVehicleDimensions)
        {
            _tomTomUseVehicleDimensions = useVehicleDimensions;
            OnPropertyChanged(nameof(TomTomUseVehicleDimensions));
            changed = true;
            routingOptionsChanged = true;
        }

        if (_tomTomUseVehicleWeightRestrictions != useVehicleWeightRestrictions)
        {
            _tomTomUseVehicleWeightRestrictions = useVehicleWeightRestrictions;
            OnPropertyChanged(nameof(TomTomUseVehicleWeightRestrictions));
            changed = true;
            routingOptionsChanged = true;
        }

        if (_tomTomUseDepartAtTraffic != useDepartAtTraffic)
        {
            _tomTomUseDepartAtTraffic = useDepartAtTraffic;
            OnPropertyChanged(nameof(TomTomUseDepartAtTraffic));
            changed = true;
            routingOptionsChanged = true;
        }

        if (_tomTomAvoidFerries != avoidFerries)
        {
            _tomTomAvoidFerries = avoidFerries;
            OnPropertyChanged(nameof(TomTomAvoidFerries));
            changed = true;
            routingOptionsChanged = true;
        }

        if (!changed)
        {
            return;
        }

        var settings = await _settingsRepository.LoadAsync();
        settings.CurrentUserName = ResolveCurrentSettingsUserName(settings);
        settings.MapOverlayPreferencesByUser ??= new Dictionary<string, MapOverlayUserPreference>(StringComparer.OrdinalIgnoreCase);
        settings.MapOverlayPreferencesByUser[settings.CurrentUserName] = new MapOverlayUserPreference
        {
            Style = normalizedStyle,
            ShowTrafficFlow = showTrafficFlow,
            TrafficRasterOptInConfirmed = true,
            ShowTrafficIncidents = showTrafficIncidents,
            ShowRoadLabels = showRoadLabels,
            ShowPoi = showPoi,
            UseVehicleDimensions = useVehicleDimensions,
            UseVehicleWeightRestrictions = useVehicleWeightRestrictions,
            UseDepartAtTraffic = useDepartAtTraffic,
            AvoidFerries = avoidFerries
        };
        await _settingsRepository.SaveAsync(settings);
        if (routingOptionsChanged)
        {
            RequestRouteGeometryRebuild();
        }
    }

    private void RequestPinInfoCardScaleSave()
    {
        _pinInfoCardScaleAutoSaveCts?.Cancel();
        _pinInfoCardScaleAutoSaveCts?.Dispose();
        _pinInfoCardScaleAutoSaveCts = new CancellationTokenSource();
        var token = _pinInfoCardScaleAutoSaveCts.Token;
        _ = SavePinInfoCardScaleAsync(token);
    }

    private async Task SavePinInfoCardScaleAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(250, cancellationToken);
            var settings = await _settingsRepository.LoadAsync(cancellationToken);
            var currentUserName = ResolveCurrentSettingsUserName(settings);
            var userPreference = settings.ResolveUserPreference(currentUserName);
            var clampedScale = Math.Clamp(_pinInfoCardScale, 0.7d, 1.8d);
            var clampedZoomBehaviorStrength = Math.Clamp(_pinInfoCardZoomBehaviorStrength, 0.2d, 4.0d);
            if (Math.Abs(userPreference.PinInfoCardScale - clampedScale) < 0.0001d &&
                Math.Abs(userPreference.PinInfoCardZoomBehaviorStrength - clampedZoomBehaviorStrength) < 0.0001d)
            {
                return;
            }

            userPreference.PinInfoCardScale = clampedScale;
            userPreference.PinInfoCardZoomBehaviorStrength = clampedZoomBehaviorStrength;
            settings.SetUserPreference(currentUserName, userPreference);
            await _settingsRepository.SaveAsync(settings, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Slider moved again; persist only the latest value.
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to save pin info card scale: {ex.Message}");
        }
    }

    private static string ResolveCurrentSettingsUserName(AppSettings settings)
    {
        var localUser = (LocalUserSessionService.CurrentUserName ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(localUser))
        {
            return localUser;
        }

        var configured = (settings.CurrentUserName ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        var environmentUser = (Environment.UserName ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(environmentUser) ? "default" : environmentUser;
    }

    private static async Task<WebfleetConnectionSettings> ResolveWebfleetSettingsAsync(AppSettings settings)
    {
        var profile = await WebfleetUserSettingsService.LoadOrMigrateLegacyAsync(settings, ResolveCurrentSettingsUserName(settings))
            ?? new WebfleetConnectionSettings();
        profile.ApiKey = WebfleetCredentialProtector.Unprotect(profile.ApiKey);
        profile.Password = WebfleetCredentialProtector.Unprotect(profile.Password);
        return profile;
    }

    private static string NormalizeMapOverlayStyle(string? value)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "standard" => "standard",
            "light" => "light",
            "dark" => "dark",
            "satellite" => "satellite",
            _ => AppSettings.DefaultMapOverlayStyle
        };
    }

    private void RequestRouteGeometryRebuild(bool calculateImmediately = false)
    {
        ClearTravelTimeHistory();
        _routeRebuildDebounceCts?.Cancel();
        _routeRebuildDebounceCts?.Dispose();
        _routeRebuildDebounceCts = new CancellationTokenSource();
        var requestStartedTimestamp = Stopwatch.GetTimestamp();
        RequestRouteGeometryRebuildAsync(
                _routeRebuildDebounceCts.Token,
                calculateImmediately,
                requestStartedTimestamp)
            .Forget(ex =>
            Debug.WriteLine($"Route geometry rebuild failed: {ex.Message}"));
    }

    private async Task RequestRouteGeometryRebuildAsync(
        CancellationToken token,
        bool calculateImmediately,
        long requestStartedTimestamp)
    {
        var debounceMs = ResolveRouteRecalculationDebounceMs(
            _tomTomRouteRecalcDebounceMs,
            calculateImmediately);
        if (debounceMs > 0)
        {
            await Task.Delay(debounceMs, token);
        }
        if (token.IsCancellationRequested)
        {
            return;
        }

        // Intentionally stay on UI context because we touch bindable state.
        await RebuildRouteGeometryAsync(token, requestStartedTimestamp, debounceMs);
    }

    internal static int ResolveRouteRecalculationDebounceMs(int configuredDebounceMs, bool calculateImmediately)
    {
        return calculateImmediately ? 0 : Math.Clamp(configuredDebounceMs, 100, 10000);
    }

    private async Task RebuildRouteGeometryAsync(
        CancellationToken cancellationToken = default,
        long requestStartedTimestamp = 0,
        int configuredDebounceMs = 0,
        bool refreshTravelTimes = false)
    {
        if (requestStartedTimestamp == 0)
        {
            requestStartedTimestamp = Stopwatch.GetTimestamp();
        }

        Interlocked.Increment(ref _routeGeometryInFlightCount);
        IsRouteCalculating = true;
        var revision = Interlocked.Increment(ref _routeGeometryRevision);
        var editLease = _loadedTourLease;
        try
        {
            var providerStopwatch = Stopwatch.StartNew();
            var validStops = RouteStops
                .Where(x => !IsPauseStop(x))
                .Where(x => !double.IsNaN(x.Latitude) && !double.IsNaN(x.Longitude))
                .Where(x => x.Latitude is >= -90 and <= 90 && x.Longitude is >= -180 and <= 180)
                .ToList();
            var waypoints = validStops.Select(x => new GeoPoint(x.Latitude, x.Longitude)).ToList();
            var plannedDeparture = BuildPlannedDepartureDateTime();
            var trafficDeparture = _tomTomUseDepartAtTraffic ? plannedDeparture : null;
            var routeSignature = BuildRouteSignature(waypoints, trafficDeparture);

            IReadOnlyList<GeoPoint> geometry = Array.Empty<GeoPoint>();
            IReadOnlyList<OsrmRouteLeg> legs = Array.Empty<OsrmRouteLeg>();
            IReadOnlyList<OsrmRouteTrafficSegment> trafficSegments = Array.Empty<OsrmRouteTrafficSegment>();
            var routingSource = "Fallback (Schaetzung)";
            if (waypoints.Count >= 2)
            {
                var activeRoutingService = GetTomTomRoutingServiceForCurrentRoute();
                if (!activeRoutingService.IsConfigured)
                {
                    geometry = Array.Empty<GeoPoint>();
                    legs = BuildEstimatedLegs(waypoints);
                    trafficSegments = Array.Empty<OsrmRouteTrafficSegment>();
                    routingSource = "TomTom-Key fehlt (Schaetzung)";
                }
                else
                {
                    if (!refreshTravelTimes && TryLoadRouteComputationCache(routeSignature, trafficDeparture,
                            out var cachedGeometry, out var cachedLegs, out var cachedTrafficSegments, out var cachedSource))
                    {
                        geometry = cachedGeometry;
                        legs = cachedLegs;
                        trafficSegments = cachedTrafficSegments;
                        routingSource = $"Cache ({cachedSource})";
                        _lastRouteSignature = routeSignature;
                        _lastRouteProviderCallUtc = DateTime.UtcNow;
                    }
                    else
                    {
                        var needsRemoteRefresh = refreshTravelTimes || !string.Equals(routeSignature, _lastRouteSignature, StringComparison.Ordinal) ||
                                                 DateTime.UtcNow - _lastRouteProviderCallUtc >= TimeSpan.FromSeconds(Math.Max(15, _tomTomTrafficRefreshSeconds)) ||
                                                 _routeTrafficSegments.Count == 0;

                        if (needsRemoteRefresh)
                        {
                            var tomTomResult = await activeRoutingService.TryBuildRouteWithLegsAsync(waypoints, trafficDeparture, cancellationToken);
                            if (tomTomResult.GeometryPoints.Count >= 2 && tomTomResult.Legs.Count == waypoints.Count - 1)
                            {
                                geometry = tomTomResult.GeometryPoints;
                                legs = tomTomResult.Legs;
                                trafficSegments = tomTomResult.TrafficSegments ?? Array.Empty<OsrmRouteTrafficSegment>();
                                routingSource = "TomTom";
                            }
                            else
                            {
                                geometry = Array.Empty<GeoPoint>();
                                legs = BuildEstimatedLegs(waypoints);
                                trafficSegments = Array.Empty<OsrmRouteTrafficSegment>();
                                routingSource = "TomTom keine Route (Schaetzung)";
                            }

                            if (!cancellationToken.IsCancellationRequested && revision == _routeGeometryRevision &&
                                (!refreshTravelTimes || routingSource == "TomTom"))
                            {
                                _lastRouteProviderCallUtc = DateTime.UtcNow;
                                _lastRouteSignature = routeSignature;
                            }
                        }
                        else
                        {
                            geometry = string.Equals(_lastSuccessfulRouteSignature, routeSignature, StringComparison.Ordinal)
                                ? _routeGeometryPoints.ToList() : Array.Empty<GeoPoint>();
                            legs = _routeLegs.Count == waypoints.Count - 1 ? _routeLegs.ToList() : BuildEstimatedLegs(waypoints);
                            trafficSegments = _routeTrafficSegments.Count > 0 ? _routeTrafficSegments.ToList() : Array.Empty<OsrmRouteTrafficSegment>();
                            routingSource = "Cache";
                        }
                    }
                }

                if (!refreshTravelTimes && (geometry.Count < 2 || legs.Count != waypoints.Count - 1))
                {
                    geometry = Array.Empty<GeoPoint>();
                    legs = BuildEstimatedLegs(waypoints);
                    trafficSegments = Array.Empty<OsrmRouteTrafficSegment>();
                    routingSource = "Keine Straßenroute verfügbar (Zeiten geschätzt)";
                    if (TryRetainStreetRoute(routeSignature, trafficDeparture, waypoints.Count - 1, out var retainedGeometry, out var retainedLegs))
                    {
                        geometry = retainedGeometry;
                        legs = retainedLegs;
                        routingSource = "Cache (Straßenverlauf beibehalten; Verkehrsdaten möglicherweise veraltet)";
                    }
                }

                if (!cancellationToken.IsCancellationRequested && revision == _routeGeometryRevision &&
                    (!refreshTravelTimes || ReferenceEquals(editLease, _loadedTourLease)) &&
                    geometry.Count >= 2 && legs.Count == waypoints.Count - 1 && routingSource == "TomTom")
                {
                    SaveRouteComputationCache(routeSignature, geometry, legs, trafficSegments, routingSource);
                }
            }
            else
            {
                routingSource = "Noch nicht berechnet";
            }
            providerStopwatch.Stop();

            if (cancellationToken.IsCancellationRequested || revision != _routeGeometryRevision ||
                (refreshTravelTimes && !ReferenceEquals(editLease, _loadedTourLease)))
            {
                return;
            }

            if (refreshTravelTimes && routingSource != "TomTom")
            {
                StatusText = "Fahrzeiten konnten nicht aktualisiert werden. Die bisherigen Zeiten bleiben erhalten.";
                return;
            }

            var applyStopwatch = Stopwatch.StartNew();
            ApplyRouteComputation(routeSignature, routingSource, geometry, legs, trafficSegments, validStops, refreshTravelTimes);
            applyStopwatch.Stop();

            var totalMs = (int)Math.Round(Stopwatch.GetElapsedTime(requestStartedTimestamp).TotalMilliseconds);
            var providerMs = (int)Math.Round(providerStopwatch.Elapsed.TotalMilliseconds);
            var applyMs = (int)Math.Round(applyStopwatch.Elapsed.TotalMilliseconds);
            Debug.WriteLine(
                $"Route calculation [{routingSource}]: total={totalMs}ms, debounce={configuredDebounceMs}ms, provider/cache={providerMs}ms, apply={applyMs}ms, waypoints={waypoints.Count}");
        }
        finally
        {
            var remaining = Interlocked.Decrement(ref _routeGeometryInFlightCount);
            if (remaining < 0)
            {
                Interlocked.Exchange(ref _routeGeometryInFlightCount, 0);
                remaining = 0;
            }

            IsRouteCalculating = remaining > 0;
        }
    }

    private string BuildRouteSignature(IReadOnlyList<GeoPoint> waypoints, DateTimeOffset? plannedDeparture)
    {
        var path = string.Join("|", waypoints.Select(x => $"{x.Latitude:F6},{x.Longitude:F6}"));
        var departAt = plannedDeparture?.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture) ?? "none";
        var vehicle = ResolvePrimaryAssignedVehicle();
        var dimensions = vehicle?.ExternalDimensions;
        var maxSpeedKmh = ResolveCurrentRouteMaxSpeedKmh();

        var vehicleLengthMeters = _tomTomUseVehicleDimensions
            ? Math.Clamp((dimensions?.LengthCm ?? 0) / 100d, 0d, 50d)
            : 0d;
        var vehicleWidthMeters = _tomTomUseVehicleDimensions
            ? Math.Clamp((dimensions?.WidthCm ?? 0) / 100d, 0d, 10d)
            : 0d;
        var vehicleHeightMeters = _tomTomUseVehicleDimensions
            ? Math.Clamp((dimensions?.HeightCm ?? 0) / 100d, 0d, 10d)
            : 0d;
        var vehicleWeightKg = _tomTomUseVehicleWeightRestrictions
            ? Math.Clamp(vehicle?.GrossWeightKg ?? 0, 0, 100000)
            : 0;

        var restrictionsSignature = FormattableString.Invariant(
            $"dims={(_tomTomUseVehicleDimensions ? 1 : 0)}:{vehicleLengthMeters:0.###},{vehicleWidthMeters:0.###},{vehicleHeightMeters:0.###};weight={(_tomTomUseVehicleWeightRestrictions ? 1 : 0)}:{vehicleWeightKg};maxSpeed={maxSpeedKmh};avoidFerries={(_tomTomAvoidFerries ? 1 : 0)}");
        var trafficSeveritySignature = AppSettings.NormalizeTomTomTrafficSeverityMode(_tomTomTrafficSeverityMode);

        // Die Zeitfenster-Logik ist Teil des berechneten Routenprofils. Eine neue
        // Profilversion erzwingt einmalig eine TomTom-Neuberechnung statt alte,
        // bereits gespeicherte pessimistische Werte weiter anzuzeigen.
        return $"{path}#departAt={departAt}#trafficV3#arrivalWindowV4#{restrictionsSignature};severity={trafficSeveritySignature}";
    }

    private bool TryRetainStreetRoute(string signature, DateTimeOffset? departure, int legCount,
        out IReadOnlyList<GeoPoint> geometry, out IReadOnlyList<OsrmRouteLeg> legs)
    {
        geometry = Array.Empty<GeoPoint>();
        legs = Array.Empty<OsrmRouteLeg>();
        if (string.Equals(_lastSuccessfulRouteSignature, signature, StringComparison.Ordinal) &&
            _routeGeometryPoints.Count >= 2)
        {
            var retainedLegs = _routeLegs.Count == legCount ? _routeLegs.ToList() :
                BuildEstimatedLegs(RouteStops.Where(stop => !IsPauseStop(stop))
                    .Where(stop => double.IsFinite(stop.Latitude) && double.IsFinite(stop.Longitude) &&
                        stop.Latitude is >= -90 and <= 90 && stop.Longitude is >= -180 and <= 180)
                    .Select(stop => new GeoPoint(stop.Latitude, stop.Longitude)).ToList());
            if (retainedLegs.Count != legCount) return false;
            geometry = _routeGeometryPoints.ToList();
            legs = retainedLegs;
            return true;
        }
        if (TryLoadRouteComputationCache(signature, departure, out var cachedGeometry, out var cachedLegs,
                out _, out _, allowStale: true) && cachedLegs.Count == legCount)
        {
            geometry = cachedGeometry;
            legs = cachedLegs;
            return true;
        }
        return false;
    }

    private bool TryLoadRouteComputationCache(
        string routeSignature,
        DateTimeOffset? plannedDeparture,
        out IReadOnlyList<GeoPoint> geometry,
        out IReadOnlyList<OsrmRouteLeg> legs,
        out IReadOnlyList<OsrmRouteTrafficSegment> trafficSegments,
        out string source,
        bool allowStale = false)
    {
        geometry = Array.Empty<GeoPoint>();
        legs = Array.Empty<OsrmRouteLeg>();
        trafficSegments = Array.Empty<OsrmRouteTrafficSegment>();
        source = "n/a";

        try
        {
            if (string.IsNullOrWhiteSpace(_routeComputationCachePath) || !File.Exists(_routeComputationCachePath))
            {
                return false;
            }

            var json = File.ReadAllText(_routeComputationCachePath);
            var cache = JsonSerializer.Deserialize<RouteComputationCacheEntry>(json);
            if (cache is null || !string.Equals(cache.Signature, routeSignature, StringComparison.Ordinal))
            {
                return false;
            }

            if (!string.Equals(cache.Source, "TomTom", StringComparison.Ordinal) ||
                (!allowStale && !IsRouteCacheEntryFresh(cache, plannedDeparture)))
            {
                return false;
            }

            if (cache.GeometryPoints is null || cache.Legs is null || cache.GeometryPoints.Count < 2 || cache.Legs.Count < 1)
            {
                return false;
            }

            geometry = cache.GeometryPoints
                .Select(x => new GeoPoint(x.Latitude, x.Longitude))
                .ToList();
            legs = cache.Legs
                .Select(x => new OsrmRouteLeg(
                    new RouteLegTravelTimeProfile(
                        Math.Max(0, x.OptimisticDurationMinutes ?? x.DurationMinutes),
                        Math.Max(0, x.RealisticDurationMinutes ?? x.DurationMinutes),
                        Math.Max(0, x.PessimisticDurationMinutes ?? x.DurationMinutes)),
                    Math.Max(0d, x.DistanceKm)))
                .ToList();
            trafficSegments = (cache.TrafficSegments ?? new List<RouteTrafficSegmentCacheItem>())
                .Select(x => new OsrmRouteTrafficSegment(
                    Math.Max(0, x.StartIndex),
                    Math.Max(0, x.EndIndex),
                    string.IsNullOrWhiteSpace(x.TrafficLevel) ? "unknown" : x.TrafficLevel.Trim()))
                .Where(x => x.EndIndex > x.StartIndex)
                .ToList();
            source = string.IsNullOrWhiteSpace(cache.Source) ? "unbekannt" : cache.Source.Trim();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool IsRouteCacheEntryFresh(RouteComputationCacheEntry cache, DateTimeOffset? plannedDeparture)
    {
        var source = (cache.Source ?? string.Empty).Trim();
        if (!source.Contains("TomTom", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!DateTime.TryParse(cache.SavedUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var savedUtcDateTime))
        {
            return false;
        }

        var savedUtc = new DateTimeOffset(savedUtcDateTime.ToUniversalTime(), TimeSpan.Zero);
        var nowUtc = DateTimeOffset.UtcNow;
        var age = nowUtc - savedUtc;

        // Keep long cache for historical/far-future planning, but force fresh traffic for near-now routes.
        if (!plannedDeparture.HasValue)
        {
            return age <= TimeSpan.FromMinutes(10);
        }

        var deltaToDeparture = (plannedDeparture.Value.ToUniversalTime() - nowUtc).Duration();
        if (deltaToDeparture <= TimeSpan.FromHours(24))
        {
            return age <= TimeSpan.FromMinutes(10);
        }

        return age <= TimeSpan.FromDays(7);
    }

    private void SaveRouteComputationCache(
        string routeSignature,
        IReadOnlyList<GeoPoint> geometry,
        IReadOnlyList<OsrmRouteLeg> legs,
        IReadOnlyList<OsrmRouteTrafficSegment> trafficSegments,
        string source)
    {
        if (!string.Equals(source, "TomTom", StringComparison.Ordinal)) return;
        try
        {
            if (string.IsNullOrWhiteSpace(_routeComputationCachePath))
            {
                return;
            }

            var dir = Path.GetDirectoryName(_routeComputationCachePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var payload = new RouteComputationCacheEntry
            {
                Signature = routeSignature,
                Source = source,
                SavedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                GeometryPoints = geometry.Select(x => new RouteGeometryPointCacheItem
                {
                    Latitude = x.Latitude,
                    Longitude = x.Longitude
                }).ToList(),
                Legs = legs.Select(x => new RouteLegCacheItem
                {
                    DurationMinutes = x.DurationMinutes,
                    OptimisticDurationMinutes = x.OptimisticDurationMinutes,
                    RealisticDurationMinutes = x.RealisticDurationMinutes,
                    PessimisticDurationMinutes = x.PessimisticDurationMinutes,
                    DistanceKm = x.DistanceKm
                }).ToList(),
                TrafficSegments = trafficSegments.Select(x => new RouteTrafficSegmentCacheItem
                {
                    StartIndex = x.StartIndex,
                    EndIndex = x.EndIndex,
                    TrafficLevel = x.TrafficLevel
                }).ToList()
            };

            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = false });
            File.WriteAllText(_routeComputationCachePath, json);
        }
        catch
        {
        }
    }

    private bool CanRefreshTravelTimes() =>
        !IsRouteCalculating && HasRebuildableCurrentRoute() &&
        RouteStops.Count(stop => !IsPauseStop(stop) && HasValidCoordinate(stop)) >= 2;

    private async Task RecalculateScheduleAsync()
    {
        var tourId = LoadedTourId;
        if (!CanRefreshTravelTimes()) return;
        if (IsLoadedTourReadOnly) await StartSelectedTourEditingAsync();
        if (LoadedTourId != tourId || !CanModifyCurrentRoute() || !CanRefreshTravelTimes()) return;

        _routeRebuildDebounceCts?.Cancel();
        _routeRebuildDebounceCts?.Dispose();
        _routeRebuildDebounceCts = new CancellationTokenSource();
        await RebuildRouteGeometryAsync(_routeRebuildDebounceCts.Token, refreshTravelTimes: true);
    }

    private bool EnsureCurrentRouteTimingReady()
    {
        if (!IsRouteCalculating && _routeLegs.Count == RouteStops.Count(x => !IsPauseStop(x) && HasValidCoordinate(x)) - 1)
            return true;
        StatusText = "Bitte warten, bis die Fahrzeiten berechnet sind, und die Tour danach speichern.";
        return false;
    }

    // Read-only tours render the persisted snapshot. Drafts and explicit recalculations use the same service as saving.
    private void RefreshDriveTimesFromCurrentRoute()
    {
        var saved = IsLoadedTourReadOnly ? _savedTours.FirstOrDefault(x => x.Id == ResolveCurrentTourId()) : null;
        if (saved is not null)
        {
            RenderSchedule(saved, saved.Stops.OrderBy(x => x.Order).ToList());
            return;
        }
        if (RouteStops.Count < 2 || _routeLegs.Count != RouteStops.Count(x => !IsPauseStop(x) && HasValidCoordinate(x)) - 1)
        {
            ClearRouteStopEtaValues();
            foreach (var item in RouteStops) item.ScheduleConflictText = string.Empty;
            ClearDriveTimes();
            return;
        }
        var preview = new TourRecord { Date = BuildStartDateTime().ToString("dd.MM.yyyy"), StartTime = BuildStartDateTime().ToString("HH:mm") };
        TourStopRecord? previous = null;
        var legIndex = 0;
        var savedStops = _savedTours.FirstOrDefault(x => x.Id == ResolveCurrentTourId())?.Stops;
        for (var i = 0; i < RouteStops.Count; i++)
        {
            var item = RouteStops[i];
            var original = savedStops?.FirstOrDefault(x => MatchesScheduleStop(item, x));
            var stop = original is null ? new TourStopRecord() : CloneTourStop(original);
            if (item.IsManualStop)
            {
                stop.ManualAvisoStatus = item.ManualAvisoStatus;
                stop.TimeWindowStart = string.Empty;
                stop.TimeWindowEnd = string.Empty;
                stop.IsArrivalWindowFixed = ArrivalWindowFixation.IsFixedStatus(item.ManualAvisoStatus) && !string.IsNullOrWhiteSpace(item.ManualWindowStart) && !string.IsNullOrWhiteSpace(item.ManualWindowEnd);
                stop.ArrivalWindowStart = null; stop.ArrivalWindowEnd = null;
                stop.PlannedArrivalOptimistic = item.ManualWindowStart;
                stop.PlannedArrivalPessimistic = item.ManualWindowEnd;
            }
            stop.Id = "preview:" + i;
            stop.Order = i + 1;
            stop.StopKind = IsPauseStop(item) ? PauseStopKind : IsCompanyStop(item) ? "company" : item.IsManualStop ? ManualStopKind : string.Empty;
            stop.Auftragsnummer = IsCompanyStop(item) ? (item.IsRouteEnd ? TourStopIdentity.CompanyEndOrderNumber : TourStopIdentity.CompanyStartOrderNumber) : item.OrderId;
            stop.ServiceMinutes = IsCompanyStop(item) ? 0 : Math.Max(0, item.PlannedStayMinutes);
            preview.Stops.Add(stop);
            if (previous is not null)
            {
                var profile = new TourTravelTimeProfile();
                if (!IsPauseStop(item) && HasValidCoordinate(item) && legIndex < _routeLegs.Count)
                {
                    var leg = _routeLegs[legIndex++];
                    profile = new() { OptimisticMinutes = leg.OptimisticDurationMinutes, RealisticMinutes = leg.RealisticDurationMinutes, PessimisticMinutes = leg.PessimisticDurationMinutes };
                }
                preview.TravelTimeProfileCache[previous.Id + "|" + stop.Id] = profile;
            }
            previous = stop;
        }
        _scheduleService.ApplySchedule(preview);
        RenderSchedule(preview, preview.Stops);
        foreach (var item in RouteStops.Where(x => x.IsManualStop && ArrivalWindowFixation.IsFixedStatus(x.ManualAvisoStatus)))
        {
            if (string.IsNullOrWhiteSpace(item.ManualWindowStart) &&
                TryParseArrivalRange(item.EtaRangeText, out var start, out var end))
            {
                item.ManualWindowStart = start;
                item.ManualWindowEnd = end;
            }
        }
    }

    private static bool MatchesScheduleStop(RouteStopItem item, TourStopRecord stop)
    {
        // UI anchors use __company_start__/__company_end__; persisted stops use company:start/company:end.
        if (item.IsRouteStart || item.OrderId == TourStopIdentity.CompanyStartStopId)
            return string.Equals(stop.Id, TourStopIdentity.CompanyStartStopId, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(stop.Auftragsnummer, TourStopIdentity.CompanyStartOrderNumber, StringComparison.OrdinalIgnoreCase);
        if (item.IsRouteEnd || item.OrderId == TourStopIdentity.CompanyEndStopId)
            return string.Equals(stop.Id, TourStopIdentity.CompanyEndStopId, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(stop.Auftragsnummer, TourStopIdentity.CompanyEndOrderNumber, StringComparison.OrdinalIgnoreCase);
        return !string.IsNullOrWhiteSpace(item.DeliveryId)
            ? string.Equals(item.DeliveryId, stop.DeliveryId, StringComparison.OrdinalIgnoreCase)
            : string.Equals(item.OrderId, stop.Id, StringComparison.OrdinalIgnoreCase) ||
              string.Equals(item.OrderId, ExtractTourStopOrderId(stop), StringComparison.OrdinalIgnoreCase);
    }

    private void RenderSchedule(TourRecord tour, IReadOnlyList<TourStopRecord> stops)
    {
        ClearRouteStopEtaValues();
        var conflicts = new List<string>();
        var drive = 0;
        var buffer = 0;
        var stay = 0;
        var distance = 0d;
        var legIndex = 0;
        RouteStopItem? previousRouted = null;
        TourStopRecord? previousRecord = null;
        for (var i = 0; i < RouteStops.Count; i++)
        {
            var item = RouteStops[i];
            var stop = tour.Id > 0 ? stops.FirstOrDefault(x => MatchesScheduleStop(item, x)) : stops.ElementAtOrDefault(i);
            if (stop is null) continue;
            item.EtaText = stop.PlannedArrival;
            item.EtaRangeText = IsCompanyStop(item) || IsPauseStop(item) ? string.Empty :
                string.IsNullOrWhiteSpace(stop.PlannedArrivalOptimistic) || string.IsNullOrWhiteSpace(stop.PlannedArrivalPessimistic)
                ? string.Empty : stop.PlannedArrivalOptimistic + " - " + stop.PlannedArrivalPessimistic;
            item.ScheduleConflictText = stop.ScheduleConflict ? stop.ScheduleConflictText : string.Empty;
            if (stop.ScheduleConflict) conflicts.Add(item.Customer + ": " + stop.ScheduleConflictText);
            stay += Math.Max(0, stop.ServiceMinutes) + Math.Max(0, stop.WaitMinutes);
            if (IsPauseStop(item)) { previousRecord = stop; continue; }
            if (previousRouted is not null)
            {
                var leg = _routeLegs.ElementAtOrDefault(legIndex++) ?? new OsrmRouteLeg(0, 0);
                var storedKey = previousRecord?.Id + "|" + stop.Id;
                var duration = tour.TravelTimeProfileCache.TryGetValue(storedKey, out var storedProfile)
                    ? storedProfile.RealisticMinutes
                    : tour.TravelTimeCache.TryGetValue(storedKey, out var storedDuration) ? storedDuration : leg.DurationMinutes;
                var trafficBuffer = ResolveDisplayedTrafficBufferMinutes(tour, previousRecord, stop, duration);
                buffer += trafficBuffer;
                drive += duration;
                distance += leg.DistanceKm;
                previousRouted.SetNextLeg(FormatDuration(duration), $"{leg.DistanceKm:0.0} km",
                    previousRecord?.PlannedDeparture ?? tour.StartTime, stop.PlannedArrival, item.EtaRangeText,
                    legIndex % 2 == 1 ? "#7BC6A4" : "#8EC6E8");
                if (trafficBuffer > 0) previousRouted.AddTrafficBufferAfter(trafficBuffer);
            }
            previousRouted = item;
            previousRecord = stop;
        }
        RouteDistanceKm = distance;
        var end = stops.LastOrDefault()?.PlannedDeparture ?? "--";
        RouteTimingSummary = $"Start: {tour.StartTime} | Fahrt: {drive} min | Staupuffer: {buffer} min | Aufenthalt: {stay} min | Ende: {end}";
        RouteOperationalSummaryText = $"Gesamt Fahrzeit: {FormatDuration(drive)} | Staupuffer: {FormatDuration(buffer)} | Gesamt Distanz: {distance:0.0} km | Start: {tour.StartTime} | Ende: {end}";
        DriveTimesText = conflicts.Count > 0 ? string.Join(Environment.NewLine, conflicts) : RouteTimingSummary;
        if (conflicts.Count > 0) StatusText = "Zeitfenster prüfen: " + string.Join(" | ", conflicts);
        else if (tour.Id > 0 && tour.ScheduleVersion < TourScheduleService.CurrentVersion)
            StatusText = "Gespeicherter Zeitplan: Für die neue Zeitfensterprüfung die Tour bearbeiten, Fahrzeiten prüfen und speichern.";
    }

    private static int ResolveDisplayedTrafficBufferMinutes(TourRecord tour, TourStopRecord? previous, TourStopRecord stop, int driveMinutes)
    {
        if (stop.CalculatedTrafficBufferMinutes > 0 ||
            (tour.ScheduleVersion >= TourScheduleService.CurrentVersion && stop.CalculatedArrival.HasValue))
            return Math.Max(0, stop.CalculatedTrafficBufferMinutes);
        // Older snapshots contain the buffer in their arrival times, but have no separate buffer field.
        // Recover it from the saved timeline, never from the current workplace's settings.
        if (previous is null || !TimeOnly.TryParse(previous.PlannedDeparture, out var departure) ||
            !TimeOnly.TryParse(stop.PlannedArrival, out var arrival)) return 0;
        var baseline = departure.ToTimeSpan().Add(TimeSpan.FromMinutes(Math.Max(0, driveMinutes)));
        var actual = arrival.ToTimeSpan();
        while (actual < departure.ToTimeSpan()) actual = actual.Add(TimeSpan.FromDays(1));
        var waitStart = stop.IsArrivalWindowFixed ? stop.PlannedArrivalOptimistic : stop.TimeWindowStart;
        if (TimeOnly.TryParse(waitStart, out var windowStart))
        {
            var constraint = windowStart.ToTimeSpan();
            if (actual.TotalDays >= 1 && constraint < departure.ToTimeSpan()) constraint += TimeSpan.FromDays(1);
            if (constraint > baseline) baseline = constraint;
        }
        return Math.Max(0, (int)Math.Round((actual - baseline).TotalMinutes));
    }

    private static string BuildTimeRangeText(DateTime optimistic, DateTime realistic, DateTime pessimistic)
    {
        var displayedRange = TourArrivalDisplayFormatter.BuildDisplayedArrivalRange(optimistic, realistic, pessimistic);
        var optimisticText = displayedRange.Optimistic.ToString("HH:mm");
        var pessimisticText = displayedRange.Pessimistic.ToString("HH:mm");
        return string.Equals(optimisticText, pessimisticText, StringComparison.Ordinal)
            ? string.Empty
            : $"{optimisticText} - {pessimisticText}";
    }

    private static DateTime Max(DateTime left, DateTime right) => left >= right ? left : right;

    private void ClearDriveTimes()
    {
        RouteTimingSummary = "Noch keine Stopps geplant.";
        DriveTimesText = "Noch keine Stopps geplant.";
        RouteOperationalSummaryText = "Noch keine Stopps geplant.";
        RoutingProviderStatusText = "Routing: Noch nicht berechnet";
    }

    private static string FormatDuration(int totalMinutes)
    {
        var safeMinutes = Math.Max(0, totalMinutes);
        var hours = safeMinutes / 60;
        var minutes = safeMinutes % 60;
        return hours > 0 ? $"{hours}h {minutes}min" : $"{minutes}min";
    }

    private DateTime BuildStartDateTime()
    {
        var routeDate = ParseRouteDateOrToday();
        var hour = 8;
        var minute = 0;
        _ = int.TryParse(RouteStartHour, NumberStyles.Integer, CultureInfo.InvariantCulture, out hour);
        _ = int.TryParse(RouteStartMinute, NumberStyles.Integer, CultureInfo.InvariantCulture, out minute);
        hour = Math.Clamp(hour, 0, 23);
        minute = Math.Clamp(minute, 0, 59);
        return new DateTime(routeDate.Year, routeDate.Month, routeDate.Day, hour, minute, 0, DateTimeKind.Local);
    }

    private DateTimeOffset? BuildPlannedDepartureDateTime()
    {
        var start = BuildStartDateTime();
        return new DateTimeOffset(start);
    }

    private DateTime ParseRouteDateOrToday()
    {
        var parsed = ParseDateForSort(RouteDate);
        return parsed == DateTime.MinValue ? DateTime.Today : parsed.Date;
    }

    private static IReadOnlyList<OsrmRouteLeg> BuildEstimatedLegs(IReadOnlyList<GeoPoint> waypoints)
    {
        if (waypoints.Count < 2)
        {
            return Array.Empty<OsrmRouteLeg>();
        }

        var legs = new List<OsrmRouteLeg>();
        for (var i = 0; i < waypoints.Count - 1; i++)
        {
            var a = waypoints[i];
            var b = waypoints[i + 1];
            var distanceKm = ComputeDistanceKm(a, b);
            var durationMinutes = Math.Max(1, (int)Math.Round(distanceKm / 55d * 60d, MidpointRounding.AwayFromZero));
            legs.Add(new OsrmRouteLeg(durationMinutes, distanceKm));
        }

        return legs;
    }

    private async Task<IReadOnlyList<RouteStopItem>> OptimizeMovableStopsByTravelTimeAsync(
        RouteStopItem start,
        IReadOnlyList<RouteStopItem> movableStops,
        RouteStopItem end)
    {
        var matrixStops = new List<RouteStopItem>(movableStops.Count + 2) { start };
        matrixStops.AddRange(movableStops);
        matrixStops.Add(end);

        IReadOnlyList<IReadOnlyList<int>>? matrix = null;
        if (matrixStops.All(HasValidCoordinate))
        {
            var points = matrixStops.Select(x => new GeoPoint(x.Latitude, x.Longitude)).ToList();
            var plannedDeparture = BuildPlannedDepartureDateTime();
            var activeRoutingService = GetTomTomRoutingServiceForCurrentRoute();
            matrix = await activeRoutingService.TryBuildDurationMatrixMinutesAsync(points, plannedDeparture);
        }

        var indexByStop = new Dictionary<RouteStopItem, int>();
        for (var i = 0; i < matrixStops.Count; i++)
        {
            indexByStop[matrixStops[i]] = i;
        }

        double TravelCost(RouteStopItem from, RouteStopItem to)
        {
            if (matrix is not null &&
                indexByStop.TryGetValue(from, out var fromIndex) &&
                indexByStop.TryGetValue(to, out var toIndex) &&
                fromIndex < matrix.Count &&
                toIndex < matrix[fromIndex].Count)
            {
                var duration = matrix[fromIndex][toIndex];
                if (duration >= 0 && duration < int.MaxValue / 8)
                {
                    return duration;
                }
            }

            return EstimateTravelDurationMinutes(from, to);
        }

        return _optimizationService.OptimizeWithFixedEndpoints(start, movableStops, end, TravelCost);
    }

    private static bool HasValidCoordinate(RouteStopItem stop)
    {
        return !double.IsNaN(stop.Latitude) &&
               !double.IsNaN(stop.Longitude) &&
               stop.Latitude is >= -90 and <= 90 &&
               stop.Longitude is >= -180 and <= 180;
    }

    private static double EstimateTravelDurationMinutes(RouteStopItem from, RouteStopItem to)
    {
        if (!HasValidCoordinate(from) || !HasValidCoordinate(to))
        {
            return 999999d;
        }

        var distanceKm = ComputeDistanceKm(new GeoPoint(from.Latitude, from.Longitude), new GeoPoint(to.Latitude, to.Longitude));
        return Math.Max(1d, Math.Round(distanceKm / 55d * 60d, MidpointRounding.AwayFromZero));
    }

    private static double ComputeDistanceKm(GeoPoint a, GeoPoint b)
    {
        const double earthRadiusKm = 6371d;
        var dLat = DegreesToRadians(b.Latitude - a.Latitude);
        var dLon = DegreesToRadians(b.Longitude - a.Longitude);
        var lat1 = DegreesToRadians(a.Latitude);
        var lat2 = DegreesToRadians(b.Latitude);
        var h =
            Math.Sin(dLat / 2d) * Math.Sin(dLat / 2d) +
            Math.Cos(lat1) * Math.Cos(lat2) * Math.Sin(dLon / 2d) * Math.Sin(dLon / 2d);
        var c = 2d * Math.Atan2(Math.Sqrt(h), Math.Sqrt(1d - h));
        return earthRadiusKm * c;
    }

    private static double DegreesToRadians(double value)
    {
        return value * Math.PI / 180d;
    }

    private string BuildStopLabel(RouteStopItem stop, bool isFrom)
    {
        if (IsCompanyStop(stop))
        {
            var company = string.IsNullOrWhiteSpace(_companyName) ? "Firma" : _companyName.Trim();
            return isFrom ? $"Start ({company})" : company;
        }

        return !string.IsNullOrWhiteSpace(stop.Customer) ? stop.Customer : stop.Address;
    }

    private async Task<bool> BackfillMissingLocationsAsync()
    {
        var changed = false;
        var candidates = _allOrders
            .Where(x => DeliveryMethodExtensions.CanUseLiefertour(x) &&
                        !x.IsArchived &&
                        !x.IsLocationManuallySet &&
                        (x.Location is null || AddressGeocodingService.IsLikelyCountryCentroid(x.Location)))
            .ToList();

        foreach (var order in candidates)
        {
            var geocodingResult = await AddressGeocodingService.TryResolveOrderAsync(order, _tomTomApiKey, _geocodeCachePath);
            if (geocodingResult?.IsPrecise != true)
            {
                continue;
            }

            order.Location = geocodingResult.Location;
            changed = true;
        }

        return changed;
    }

    private async Task SaveDetailsPanelStateAsync()
    {
        var settings = await _settingsRepository.LoadAsync();
        var currentUserName = ResolveCurrentSettingsUserName(settings);
        var userPreference = settings.ResolveUserPreference(currentUserName);
        userPreference.MapDetailsPanelExpanded = IsDetailsPanelExpanded;
        settings.SetUserPreference(currentUserName, userPreference);
        await _settingsRepository.SaveAsync(settings);
    }

    public MapOrderItem ResolveRoutePinInfoCard(RouteStopItem stop)
    {
        var order = _allOrders.FirstOrDefault(o => string.Equals(o.Id, stop.OrderId, StringComparison.OrdinalIgnoreCase));
        if (order is not null && !stop.IsManualStop && !stop.IsPauseStop)
        {
            var delivery = (order.Deliveries ?? []).FirstOrDefault(d =>
                !string.IsNullOrWhiteSpace(stop.DeliveryId) && string.Equals(d.Id, stop.DeliveryId, StringComparison.OrdinalIgnoreCase));
            if (delivery is null && string.IsNullOrWhiteSpace(stop.DeliveryId))
            {
                var assigned = (order.Deliveries ?? []).Where(d => d.Status != OrderDeliveryStatus.Cancelled &&
                    d.AssignedTourId == ResolveCurrentTourId().ToString(CultureInfo.InvariantCulture)).ToList();
                if (assigned.Count == 1) delivery = assigned[0];
            }
            return BuildMapOrderItem(order, delivery);
        }
        return new MapOrderItem { OrderId = stop.OrderId, DeliveryId = stop.DeliveryId,
            Customer = stop.Customer, Street = stop.Address, Address = stop.Address };
    }

    private MapOrderItem BuildMapOrderItem(Order order, bool isDimmed = false)
        => BuildMapOrderItem(order, null, isDimmed);

    private MapOrderItem BuildMapOrderItem(Order order, OrderDelivery? delivery, bool isDimmed = false)
    {
        var deliveryService = new OrderDeliveryService();
        var totalWeightKg = delivery is null ? order.ResolveTotalWeightKg() : deliveryService.ResolveWeightKg(order, delivery);
        var isAssigned = delivery is null ? IsOrderAssignedOrInDraftRoute(order) : !string.IsNullOrWhiteSpace(delivery.AssignedTourId);
        var assignedTourId = delivery is null ? order.AssignedTourId : delivery.AssignedTourId;
        var assignedTour = _savedTours.FirstOrDefault(t => t.Id.ToString(CultureInfo.InvariantCulture) == assignedTourId);
        var avisoStates = assignedTour is null ? [] : ResolveTourAvisoStates(assignedTour);
        var tourConfirmed = avisoStates.Count > 0 && avisoStates.All(status =>
            string.Equals(status, "Bestätigt", StringComparison.OrdinalIgnoreCase));
        var cardDate = OrderDeliveryDateDisplayService.BuildCardDate(order, _savedTours, delivery, tourConfirmed);
        return new MapOrderItem
        {
            OrderId = order.Id,
            DeliveryId = delivery?.Id ?? string.Empty,
            DeliverySequenceNumber = delivery?.SequenceNumber,
            Customer = delivery is null || order.Deliveries.Count <= 1
                ? ResolveRouteStopName(order)
                : $"{ResolveRouteStopName(order)} · Lieferung Teil {delivery.SequenceNumber}",
            Address = NormalizeUiText(order.Address),
            Street = ResolveStreet(order),
            PostalCodeCity = ResolvePostalCodeCity(order),
            Notes = NormalizeUiText(!string.IsNullOrWhiteSpace(delivery?.Notes) ? delivery.Notes : order.Notes),
            ProductLines = delivery is null ? BuildProductLineItems(order.Products) : BuildDeliveryProductLines(order, delivery),
            TotalWeightKgText = totalWeightKg.ToString("0.##", CultureInfo.CurrentCulture),
            ScheduledDate = order.ScheduledDate.ToString("yyyy-MM-dd"),
            DeliveryDate = cardDate.Text,
            DeliveryDateKind = cardDate.Kind,
            DeliveryCanOccurEarlier = order.DeliveryCanOccurEarlier,
            DeliveryPeriod = order.DeliveryPeriod,
            IsAlternativeLiefertour = order.IsAlternativeDeliveryEnabled &&
                                       string.Equals(
                                           DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(order.DeliveryType),
                                           DeliveryMethodExtensions.Spediteur,
                                           StringComparison.OrdinalIgnoreCase),
            AssignedTourId = delivery?.AssignedTourId ?? order.AssignedTourId ?? string.Empty,
            IsAssigned = isAssigned,
            IsNewXmlImport = IsNewXmlOrder(order) && !isAssigned,
            Latitude = order.Location?.Latitude ?? double.NaN,
            Longitude = order.Location?.Longitude ?? double.NaN,
            DeliveryLabel = NormalizeDeliveryType(order.DeliveryType),
            StatusLabel = ResolveEffectiveOrderStatus(order, delivery),
            StatusColorHex = ResolveOrderStatusColor(order, delivery, isAssigned),
            AvisoStatusLabel = NormalizeAvisoStatus(order.AvisoStatus),
            TourStatusLabel = ResolveTourStatus(order, delivery),
            HasPendingPreparation = HasPendingPreparationProduct(ResolveStatusProducts(order, delivery)),
            IstVorauszahlung = order.IstVorauszahlung,
            IsDimmed = isDimmed,
            IsBatchSelected = _selectedBatchOrderIds.Contains(order.Id),
            IsLocationManuallySet = order.IsLocationManuallySet
            ,
            ManualLocationRequiresReview = order.ManualLocationRequiresReview
        };
    }

    private static List<string> BuildDeliveryProductLines(Order order, OrderDelivery delivery)
    {
        var products = (order.Products ?? []).ToDictionary(x => x.PositionId, StringComparer.OrdinalIgnoreCase);
        return (delivery.Lines ?? []).Where(x => products.ContainsKey(x.OrderProductPositionId))
            .Select(x => $"{x.Quantity} × {products[x.OrderProductPositionId].Name}").ToList();
    }

    private static bool MatchesSearchQuery(Order order, string query)
    {
        return order.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               order.CustomerName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               order.Address.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               NormalizeDeliveryType(order.DeliveryType).Contains(query, StringComparison.OrdinalIgnoreCase) ||
               NormalizeOrderStatus(order.OrderStatus).Contains(query, StringComparison.OrdinalIgnoreCase) ||
               NormalizeAvisoStatus(order.AvisoStatus).Contains(query, StringComparison.OrdinalIgnoreCase) ||
               (order.AssignedTourId ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveStreet(Order order)
    {
        var street = BuildStreetLine(order.DeliveryAddress?.Street, order.DeliveryAddress?.HouseNumber);
        if (!string.IsNullOrWhiteSpace(street))
        {
            return NormalizeUiText(street);
        }

        if (!string.IsNullOrWhiteSpace(order.DeliveryAddress?.PostalCode)
            || !string.IsNullOrWhiteSpace(order.DeliveryAddress?.City))
            return string.Empty;

        street = BuildStreetLine(order.OrderAddress?.Street, order.OrderAddress?.HouseNumber);
        if (!string.IsNullOrWhiteSpace(street))
        {
            return NormalizeUiText(street);
        }

        var fallback = (order.Address ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(fallback))
        {
            return string.Empty;
        }

        var commaIndex = fallback.IndexOf(',');
        return NormalizeUiText(commaIndex < 0 ? fallback : fallback[..commaIndex].Trim());
    }

    private static string ResolvePostalCodeCity(Order order)
    {
        var delivery = string.Join(' ', new[]
        {
            (order.DeliveryAddress?.PostalCode ?? string.Empty).Trim(),
            (order.DeliveryAddress?.City ?? string.Empty).Trim()
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (!string.IsNullOrWhiteSpace(delivery))
        {
            return NormalizeUiText(delivery);
        }

        if (!string.IsNullOrWhiteSpace(order.DeliveryAddress?.Street)
            || !string.IsNullOrWhiteSpace(order.DeliveryAddress?.HouseNumber))
            return string.Empty;

        var orderAddress = string.Join(' ', new[]
        {
            (order.OrderAddress?.PostalCode ?? string.Empty).Trim(),
            (order.OrderAddress?.City ?? string.Empty).Trim()
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (!string.IsNullOrWhiteSpace(orderAddress))
        {
            return NormalizeUiText(orderAddress);
        }

        var fallback = (order.Address ?? string.Empty).Trim();
        var commaIndex = fallback.IndexOf(',');
        if (commaIndex >= 0 && commaIndex + 1 < fallback.Length)
        {
            return NormalizeUiText(fallback[(commaIndex + 1)..].Trim());
        }

        return string.Empty;
    }

    private int ResolveDefaultServiceMinutesForOrder(string? orderId)
    {
        var order = _allOrders.FirstOrDefault(x => string.Equals(x.Id, orderId, StringComparison.OrdinalIgnoreCase));
        return ResolveDefaultServiceMinutesForDeliveryType(order?.DeliveryType);
    }

    private int ResolveDefaultServiceMinutesForDeliveryType(string? deliveryType)
    {
        return DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(deliveryType) switch
        {
            DeliveryMethodExtensions.MitVerteilung => _stayMinutesMitVerteilung,
            DeliveryMethodExtensions.MitVerteilungMontage => _stayMinutesMitVerteilungMontage,
            _ => _stayMinutesFreiBordsteinkante
        };
    }

    private int ResolvePlannedStayMinutes(int serviceMinutes, string? orderId)
    {
        return serviceMinutes < 0
            ? ResolveDefaultServiceMinutesForOrder(orderId)
            : Math.Max(0, serviceMinutes);
    }

    private static IReadOnlyList<WebfleetPauseMarker> BuildWebfleetPauseMarkers(
        IReadOnlyList<WebfleetWorkingTimeInterval> workingTimes,
        IReadOnlyList<WebfleetTrackPoint> trackPoints)
    {
        return workingTimes
            .Where(interval => interval.WorkState == 2)
            .Select(interval =>
            {
                var fallbackPoint = trackPoints
                    .Where(point => point.PositionTime <= interval.StartTime)
                    .OrderByDescending(point => point.PositionTime)
                    .FirstOrDefault()
                    ?? trackPoints.OrderBy(point => point.PositionTime).FirstOrDefault();
                var latitude = interval.Latitude ?? fallbackPoint?.Latitude;
                var longitude = interval.Longitude ?? fallbackPoint?.Longitude;
                return latitude.HasValue && longitude.HasValue
                    ? new WebfleetPauseMarker(interval.StartTime, interval.EndTime, latitude.Value, longitude.Value, !interval.EndTime.HasValue)
                    : null;
            })
            .Where(marker => marker is not null)
            .Cast<WebfleetPauseMarker>()
            .ToList();
    }

    private string BuildWebfleetArrivalAnalysisPayload(
        string objectUid,
        DateOnly date,
        IReadOnlyList<WebfleetTrackPoint> trackPoints)
    {
        if (!_employeeIdsByWebfleetObjectUid.TryGetValue(objectUid, out var employeeId))
        {
            return string.Empty;
        }

        var tour = _savedTours
            .Where(candidate => ResourceAvailabilityService.ParseDate(candidate.Date) == date)
            .Where(candidate => (candidate.EmployeeIds ?? []).Any(id =>
                string.Equals(id, employeeId, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(candidate => candidate.Id == ResolveCurrentTourId() ? 0 : 1)
            .FirstOrDefault();
        if (tour is null)
        {
            return string.Empty;
        }

        var analysisTour = BuildCurrentArrivalAnalysisTour(tour);
        var results = WebfleetArrivalAnalysisService.Analyze(
            analysisTour,
            trackPoints,
            date,
            resolveStopName: stop => IsManualTourStop(stop)
                ? stop.Name
                : ResolveRouteStopName(ExtractTourStopOrderId(stop), stop.Name));
        if (results.Count == 0)
        {
            return string.Empty;
        }

        var displayModel = WebfleetArrivalAnalysisService.BuildDisplayModel(results);
        return "arrival-analysis:" + JsonSerializer.Serialize(displayModel, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
    }

    private TourRecord BuildCurrentArrivalAnalysisTour(TourRecord tour)
    {
        // Actual arrivals are compared with the committed promise, never an unsaved draft.
        if (tour.ScheduleVersion >= TourScheduleService.CurrentVersion) return tour;
        if (tour.Id != ResolveCurrentTourId() || !RouteStops.Any(IsOrderStop))
        {
            return tour;
        }

        var analysisTour = CloneTourRecord(tour);
        foreach (var stop in analysisTour.Stops ?? [])
        {
            var orderId = ExtractTourStopOrderId(stop);
            var routeStop = RouteStops.FirstOrDefault(candidate =>
                string.Equals(candidate.OrderId, orderId, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(stop.DeliveryId) || string.Equals(candidate.DeliveryId, stop.DeliveryId, StringComparison.OrdinalIgnoreCase)));
            if (routeStop is null || !TryParseArrivalRange(routeStop.EtaRangeText, out var start, out var end))
            {
                continue;
            }

            stop.PlannedArrivalOptimistic = start;
            stop.PlannedArrivalPessimistic = end;
            if (!string.IsNullOrWhiteSpace(routeStop.EtaText))
            {
                stop.PlannedArrival = routeStop.EtaText;
            }
        }

        return analysisTour;
    }

    private static void PreserveFixedArrivalWindows(TourRecord updatedTour, TourRecord existingTour)
    {
        var existingByOrderId = (existingTour.Stops ?? [])
            .GroupBy(ScheduleStopKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var stop in updatedTour.Stops ?? [])
        {
            var orderId = ScheduleStopKey(stop);
            if (string.IsNullOrWhiteSpace(orderId) || !existingByOrderId.TryGetValue(orderId, out var existing))
            {
                continue;
            }

            if (IsManualTourStop(stop)) continue;
            stop.TimeWindowStart = existing.TimeWindowStart;
            stop.TimeWindowEnd = existing.TimeWindowEnd;
            stop.WaitMinutes = existing.WaitMinutes;
            if (!existing.IsArrivalWindowFixed) continue;
            stop.IsArrivalWindowFixed = true;
            stop.PlannedArrivalOptimistic = existing.PlannedArrivalOptimistic;
            stop.PlannedArrivalPessimistic = existing.PlannedArrivalPessimistic;
            stop.ArrivalWindowStart = existing.ArrivalWindowStart;
            stop.ArrivalWindowEnd = existing.ArrivalWindowEnd;
        }
    }

    private static string ScheduleStopKey(TourStopRecord stop) =>
        !string.IsNullOrWhiteSpace(stop.DeliveryId) ? "delivery:" + stop.DeliveryId :
        IsCustomerTourStop(stop) && !IsManualTourStop(stop) ? "order:" + ExtractTourStopOrderId(stop) : "stop:" + stop.Id;

    private void ApplyCurrentAvisoArrivalWindowFixations(TourRecord tour)
    {
        foreach (var stop in tour.Stops ?? [])
        {
            if (stop.IsArrivalWindowFixed) continue;
            var orderId = ExtractTourStopOrderId(stop);
            var order = _allOrders.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, orderId, StringComparison.OrdinalIgnoreCase));
            var status = NormalizeAvisoStatus(order?.AvisoStatus);
            var shouldFix = string.Equals(status, "Informiert", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(status, "Bestätigt", StringComparison.OrdinalIgnoreCase);
            if (!shouldFix)
            {
                continue;
            }

            var routeStop = RouteStops.FirstOrDefault(candidate =>
                string.Equals(candidate.OrderId, orderId, StringComparison.OrdinalIgnoreCase));
            if (routeStop is null || !TryParseArrivalRange(routeStop.EtaRangeText, out var start, out var end))
            {
                continue;
            }

            stop.IsArrivalWindowFixed = true;
            stop.PlannedArrivalOptimistic = start;
            stop.PlannedArrivalPessimistic = end;
        }
    }

    private string ResolveRouteStopAddress(string? orderId, string? fallbackAddress)
    {
        var order = _allOrders.FirstOrDefault(x => string.Equals(x.Id, orderId, StringComparison.OrdinalIgnoreCase));
        if (order is null)
        {
            return BuildRouteStopAddressLine(null, null, fallbackAddress);
        }

        return BuildRouteStopAddressLine(
            ResolveStreet(order),
            ResolvePostalCodeCity(order),
            order.Address);
    }

    private string ResolveRouteStopName(string? orderId, string? fallbackName)
    {
        var order = _allOrders.FirstOrDefault(x => string.Equals(x.Id, orderId, StringComparison.OrdinalIgnoreCase));
        return order is null ? NormalizeTourStopName(fallbackName) : ResolveRouteStopName(order);
    }

    private static string ResolveRouteStopName(Order order)
    {
        var deliveryAddressName = NormalizeUiText(order.DeliveryAddress?.Name);
        if (!string.IsNullOrWhiteSpace(deliveryAddressName))
        {
            return deliveryAddressName;
        }

        var customerName = NormalizeUiText(order.CustomerName);
        if (!string.IsNullOrWhiteSpace(customerName))
        {
            return customerName;
        }

        return NormalizeUiText(order.OrderAddress?.Name);
    }

    private static string StripTrailingStandaloneNumber(string? value)
    {
        var normalizedValue = NormalizeUiText(value);
        if (string.IsNullOrWhiteSpace(normalizedValue))
        {
            return string.Empty;
        }

        var parts = normalizedValue.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length >= 2 &&
            int.TryParse(parts[^1], out _) &&
            parts[^1].Length >= 5)
        {
            return string.Join(" ", parts[..^1]);
        }

        return normalizedValue;
    }

    private static List<string> BuildProductLineItems(IEnumerable<OrderProductInfo>? products)
    {
        var lines = new List<string>();
        foreach (var product in products ?? [])
        {
            if (product is null || string.IsNullOrWhiteSpace(product.Name))
            {
                continue;
            }

            var quantity = OrderProductInfo.NormalizeQuantity(product.Quantity);
            var supplier = NormalizeUiText(product.Supplier);
            var supplierSuffix = string.IsNullOrWhiteSpace(supplier) ? string.Empty : $" [{supplier}]";
            lines.Add($"{quantity}x {NormalizeUiText(product.Name)}{supplierSuffix}");
        }

        return lines;
    }

    private static bool HasPendingPreparationProduct(IEnumerable<OrderProductInfo>? products)
    {
        return (products ?? []).Any(product =>
            product is not null &&
            !string.IsNullOrWhiteSpace(product.Name) &&
            string.Equals(
                OrderProductInfo.NormalizeDeliveryStatus(product.DeliveryStatus),
                OrderProductInfo.PendingPreparationStatus,
                StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeUiText(string? value)
    {
        var current = (value ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(current))
        {
            return string.Empty;
        }

        for (var i = 0; i < 2; i++)
        {
            if (!LooksLikeMojibake(current))
            {
                break;
            }

            var bytes = Encoding.GetEncoding(1252).GetBytes(current);
            var decoded = Encoding.UTF8.GetString(bytes);
            if (string.Equals(decoded, current, StringComparison.Ordinal))
            {
                break;
            }

            current = decoded;
        }

        return current;
    }

    private static bool LooksLikeMojibake(string value)
    {
        return value.Contains("\u00C3", StringComparison.Ordinal) ||
               value.Contains("\u00C2", StringComparison.Ordinal) ||
               value.Contains("\u00E2", StringComparison.Ordinal);
    }

    private static string NormalizeOrderStatus(string? status)
    {
        var normalized = string.IsNullOrWhiteSpace(status) ? Order.DefaultOrderStatus : status.Trim();
        return string.Equals(normalized, "Bereits eingeplant", StringComparison.OrdinalIgnoreCase)
            ? Order.DefaultOrderStatus
            : Order.NormalizeOrderStatus(normalized);
    }

    private static string ResolveEffectiveOrderStatus(Order? order)
        => ResolveEffectiveOrderStatus(order, null);

    private static string ResolveEffectiveOrderStatus(Order? order, OrderDelivery? delivery)
    {
        if (order is null)
        {
            return Order.DefaultOrderStatus;
        }

        var products = ResolveStatusProducts(order, delivery);
        if (delivery is not null)
        {
            return Order.ResolveOrderStatusFromProducts(products);
        }

        return products.Count > 0
            ? Order.ResolveOrderStatusFromProducts(products)
            : NormalizeOrderStatus(order.OrderStatus);
    }

    private static IReadOnlyList<OrderProductInfo> ResolveStatusProducts(Order order, OrderDelivery? delivery)
    {
        return delivery is null
            ? order.Products ?? []
            : new OrderDeliveryService().ResolveProducts(order, delivery);
    }

    private static string NormalizeDeliveryType(string? deliveryType)
    {
        var normalized = string.IsNullOrWhiteSpace(deliveryType) ? "Frei Bordsteinkante" : deliveryType.Trim();
        return NormalizeUiText(normalized);
    }

    private static string NormalizeAvisoStatus(string? status)
    {
        var normalized = string.IsNullOrWhiteSpace(status) ? "nicht avisiert" : status.Trim();
        if (string.Equals(normalized, "-", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "nicht avisiert";
        }

        if (string.Equals(normalized, "Best\u00E4tigt", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "Best\u00E4tigt";
        }

        return _avisoStatusOptions.Contains(normalized, StringComparer.OrdinalIgnoreCase)
            ? _avisoStatusOptions.First(x => string.Equals(x, normalized, StringComparison.OrdinalIgnoreCase))
            : "nicht avisiert";
    }

    private static string ResolveTourStatus(Order order, OrderDelivery? delivery = null)
    {
        return string.IsNullOrWhiteSpace(delivery?.AssignedTourId ?? order.AssignedTourId)
            ? "Offen"
            : PlannedTourStatus;
    }

    public string ResolveOrderStatusColor(string? orderStatus, bool isAssigned)
    {
        var rawStatus = (orderStatus ?? string.Empty).Trim();
        if (string.Equals(rawStatus, PlannedTourStatus, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rawStatus, "Bereits eingeplant", StringComparison.OrdinalIgnoreCase))
        {
            return _statusColorNotSpecified;
        }

        var normalized = NormalizeOrderStatus(orderStatus);
        if (string.Equals(normalized, Order.OrderedStatus, StringComparison.OrdinalIgnoreCase))
        {
            return _statusColorOrdered;
        }

        if (string.Equals(normalized, Order.PartiallyInTransitStatus, StringComparison.OrdinalIgnoreCase))
        {
            return _statusColorOrdered;
        }

        if (string.Equals(normalized, Order.PendingPreparationStatus, StringComparison.OrdinalIgnoreCase))
        {
            return _statusColorInStock;
        }

        if (string.Equals(normalized, Order.PartiallyPendingPreparationStatus, StringComparison.OrdinalIgnoreCase))
        {
            return _statusColorPendingPreparation;
        }

        if (string.Equals(normalized, Order.InTransitStatus, StringComparison.OrdinalIgnoreCase))
        {
            return _statusColorOnTheWay;
        }

        if (string.Equals(normalized, Order.PartiallyReadyStatus, StringComparison.OrdinalIgnoreCase))
        {
            return _statusColorPartiallyReady;
        }

        if (string.Equals(normalized, Order.ReadyToDeliverStatus, StringComparison.OrdinalIgnoreCase))
        {
            return _statusColorInStock;
        }

        return _statusColorNotSpecified;
    }

    public string ResolveOrderStatusColor(Order? order, bool isAssigned)
        => ResolveOrderStatusColor(order, null, isAssigned);

    private string ResolveOrderStatusColor(Order? order, OrderDelivery? delivery, bool isAssigned)
    {
        if (order is null)
        {
            return ResolveOrderStatusColor((string?)null, isAssigned);
        }

        var products = ResolveStatusProducts(order, delivery);
        if (products.Any(product =>
                product is not null &&
                !string.IsNullOrWhiteSpace(product.Name) &&
                string.Equals(
                    OrderProductInfo.NormalizeDeliveryStatus(product.DeliveryStatus),
                    OrderProductInfo.DefaultDeliveryStatus,
                    StringComparison.OrdinalIgnoreCase)))
        {
            return _statusColorNotSpecified;
        }

        var normalizedStatus = ResolveEffectiveOrderStatus(order, delivery);
        if (string.Equals(normalizedStatus, Order.PartiallyPendingPreparationStatus, StringComparison.OrdinalIgnoreCase))
        {
            var baseStatus = Order.ResolvePartiallyPendingPreparationBaseStatus(products);
            return ResolveOrderStatusColor(baseStatus, isAssigned);
        }

        return ResolveOrderStatusColor(normalizedStatus, isAssigned);
    }

    private string ResolveProductDeliveryStatusColor(string? deliveryStatus)
    {
        var normalized = OrderProductInfo.NormalizeDeliveryStatus(deliveryStatus);
        if (string.Equals(normalized, OrderProductInfo.PendingPreparationStatus, StringComparison.OrdinalIgnoreCase))
        {
            return ProductStatusColorPendingPreparation;
        }

        return ResolveOrderStatusColor(normalized, isAssigned: false);
    }

    private static string NormalizeStatusColor(string? value, string fallback)
    {
        var normalized = (value ?? string.Empty).Trim();
        return normalized.Length == 7 && normalized.StartsWith('#') ? normalized.ToUpperInvariant() : fallback;
    }

    private void RaiseDetailProductCollectionsChanged()
    {
        OnPropertyChanged(nameof(DetailProductItems));
        OnPropertyChanged(nameof(DetailUngroupedProductItems));
        OnPropertyChanged(nameof(DetailOrderPackageItems));
    }

    private IReadOnlyList<DetailProductItem> BuildDetailProductItems(IEnumerable<OrderProductInfo>? products)
    {
        var culture = CultureInfo.CurrentCulture;
        var items = new List<DetailProductItem>();
        var sourceProducts = (products ?? []).ToList();
        var orderProducts = FindSelectedOrderModel()?.Products ?? sourceProducts;
        for (var i = 0; i < sourceProducts.Count; i++)
        {
            var product = sourceProducts[i];
            if (product is null || string.IsNullOrWhiteSpace(product.Name))
            {
                continue;
            }

            var quantity = OrderProductInfo.NormalizeQuantity(product.Quantity);
            var unitWeightKg = OrderProductFormatter.ResolveUnitWeightKg(product);
            var totalWeightKg = OrderProductFormatter.ResolveTotalWeightKg(product);
            var dimensionsLine = string.IsNullOrWhiteSpace(product.Dimensions)
                ? string.Empty
                : $"Masse: {product.Dimensions.Trim()}";
            var weightLine = $"{unitWeightKg.ToString("0.##", culture)} kg/Stk";
            var totalLine = $"Gesamt: {totalWeightKg.ToString("0.##", culture)} kg";
            var deliveryStatus = OrderProductInfo.NormalizeDeliveryStatus(product.DeliveryStatus);
            var borderColor = ResolveProductDeliveryStatusColor(deliveryStatus);
            var backgroundColor = CreateSoftStatusBackground(deliveryStatus, borderColor);

            var productIndex = orderProducts.FindIndex(candidate => string.Equals(
                candidate.PositionId, product.PositionId, StringComparison.OrdinalIgnoreCase));
            if (productIndex < 0) productIndex = i;
            items.Add(new DetailProductItem(
                productIndex,
                product.PositionId,
                $"{quantity}x {product.Name.Trim()}",
                (product.Supplier ?? string.Empty).Trim(),
                OrderProductInfo.ShouldShowExpectedDelivery(product.ExpectedDelivery, deliveryStatus)
                    ? product.ExpectedDelivery.Trim()
                    : string.Empty,
                dimensionsLine,
                weightLine,
                totalLine,
                deliveryStatus,
                backgroundColor,
                borderColor,
                _selectedDetailProductIndices.Contains(i)));
        }

        return items;
    }

    private static string CreateSoftStatusBackground(string? deliveryStatus, string? statusColor)
    {
        if (string.Equals(
                OrderProductInfo.NormalizeDeliveryStatus(deliveryStatus),
                OrderProductInfo.DefaultDeliveryStatus,
                StringComparison.OrdinalIgnoreCase))
        {
            return "#FFFFFFFF";
        }

        var normalized = (statusColor ?? string.Empty).Trim();
        if (normalized.Length == 7 && normalized.StartsWith('#'))
        {
            return $"#33{normalized[1..]}";
        }

        return "#FFF8FAFC";
    }

    private static string CreateOrderStatusBackground(Order? order, string? statusColor)
    {
        var normalizedStatus = ResolveEffectiveOrderStatus(order);
        if (string.Equals(normalizedStatus, Order.DefaultOrderStatus, StringComparison.OrdinalIgnoreCase))
        {
            return "#FFFFFFFF";
        }

        var normalized = (statusColor ?? string.Empty).Trim();
        if (normalized.Length == 7 && normalized.StartsWith('#'))
        {
            return $"#33{normalized[1..]}";
        }

        return "#FFF8FAFC";
    }

    private static TomTomTrafficSeverityMode ResolveTomTomTrafficSeverityMode(string? value)
    {
        return AppSettings.NormalizeTomTomTrafficSeverityMode(value) switch
        {
            "standard" => TomTomTrafficSeverityMode.Standard,
            "strict" => TomTomTrafficSeverityMode.Strict,
            _ => TomTomTrafficSeverityMode.SlightlyStricter
        };
    }
}

public sealed class DetailProductItem
{
    public DetailProductItem(
        int productIndex,
        string positionId,
        string title,
        string supplier,
        string expectedDelivery,
        string dimensionsLine,
        string weightLine,
        string totalLine,
        string deliveryStatus,
        string backgroundColor,
        string borderColor,
        bool isSelected)
    {
        ProductIndex = productIndex;
        PositionId = positionId ?? string.Empty;
        Title = title;
        Supplier = supplier ?? string.Empty;
        ExpectedDelivery = expectedDelivery ?? string.Empty;
        DimensionsLine = dimensionsLine ?? string.Empty;
        WeightLine = weightLine ?? string.Empty;
        TotalLine = totalLine ?? string.Empty;
        DeliveryStatus = deliveryStatus ?? OrderProductInfo.DefaultDeliveryStatus;
        BackgroundColor = backgroundColor ?? "#FFF8FAFC";
        BorderColor = borderColor ?? "#D7E0EC";
        IsSelected = isSelected;
    }

    public int ProductIndex { get; }
    public string PositionId { get; }
    public string Title { get; }
    public string Supplier { get; }
    public string ExpectedDelivery { get; }
    public string DimensionsLine { get; }
    public string WeightLine { get; }
    public string TotalLine { get; }
    public string DeliveryStatus { get; }
    public string BackgroundColor { get; }
    public string BorderColor { get; }
    public bool IsSelected { get; }
    public bool HasSupplier => !string.IsNullOrWhiteSpace(Supplier);
    public bool HasExpectedDelivery => !string.IsNullOrWhiteSpace(ExpectedDelivery);
    public bool HasDimensions => !string.IsNullOrWhiteSpace(DimensionsLine);
}

public sealed record DetailOrderPackageItem(
    string Id,
    string Heading,
    string Dimensions,
    IReadOnlyList<DetailProductItem> Products)
{
    public string Summary => $"{Dimensions} · {Products.Count} Produkte";
}

public sealed class MapOrderItem
{
    public bool IsNewXmlImport { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public string DeliveryId { get; set; } = string.Empty;
    public int? DeliverySequenceNumber { get; set; }
    public string MarkerId => string.IsNullOrWhiteSpace(DeliveryId) ? OrderId : $"{OrderId}::delivery::{DeliveryId}";
    public string Customer { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string Street { get; set; } = string.Empty;
    public string PostalCodeCity { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public List<string> ProductLines { get; set; } = new();
    public string TotalWeightKgText { get; set; } = string.Empty;
    public string ScheduledDate { get; set; } = string.Empty;
    public string DeliveryDate { get; set; } = string.Empty;
    public string DeliveryDateKind { get; set; } = string.Empty;
    public string DeliveryPeriod { get; set; } = string.Empty;
    public bool DeliveryCanOccurEarlier { get; set; }
    public bool IsAlternativeLiefertour { get; set; }
    public string AssignedTourId { get; set; } = string.Empty;
    public bool IsAssigned { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string DeliveryLabel { get; set; } = "Frei Bordsteinkante";
    public string StatusLabel { get; set; } = Order.DefaultOrderStatus;
    public string StatusColorHex { get; set; } = AppSettings.DefaultStatusColorNotSpecified;
    public string AvisoStatusLabel { get; set; } = "nicht avisiert";
    public string TourStatusLabel { get; set; } = "Offen";
    public bool HasPendingPreparation { get; set; }
    public bool IstVorauszahlung { get; set; }
    public bool IsDimmed { get; set; }
    public bool IsBatchSelected { get; set; }
    public bool IsLocationManuallySet { get; set; }
    public bool ManualLocationRequiresReview { get; set; }
}

public sealed class MapOrderFilterOption : ObservableObject
{
    private bool _isSelected;

    public MapOrderFilterOption(string label, bool isSelected = true)
    {
        Label = (label ?? string.Empty).Trim();
        _isSelected = isSelected;
    }

    public string Label { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed record RouteStopRemovalUndoSnapshot(
    IReadOnlyList<MapRouteStop> RouteStops,
    string SelectedOrderId,
    bool HadUnsavedRouteChanges);

public sealed class RouteStopItem : ObservableObject
{
    public string DeliveryId { get; set; } = string.Empty;
    public int? DeliverySequenceNumber { get; set; }
    public string MarkerId => string.IsNullOrWhiteSpace(DeliveryId)
        ? OrderId
        : $"{OrderId}::delivery::{DeliveryId}";
    private int _position;
    private int _displayIndex;
    private string _orderId = string.Empty;
    private string _customer = string.Empty;
    private string _address = string.Empty;
    private double _latitude;
    private double _longitude;
    private bool _isCompanyAnchor;
    private bool _isPauseStop;
    private bool _isManualStop;
    private bool _isStopSelected;
    private bool _isLegSelected;
    private bool _isDropTargetBefore;
    private bool _isDropTargetAfter;
    private bool _isReturnToCompanyLegVisible;
    private bool _isArchivedOrder;
    private int _plannedStayMinutes = 10;
    private string _etaText = string.Empty;
    private string _etaRangeText = string.Empty;
    private string _fixedArrivalRangeText = string.Empty;
    private string _avisoStatus = string.Empty;
    private string _nextLegDurationText = string.Empty;
    private string _nextLegDistanceText = string.Empty;
    private string _nextLegDepartureText = string.Empty;
    private string _nextLegArrivalText = string.Empty;
    private string _nextLegArrivalRangeText = string.Empty;
    private string _nextLegAccentColor = "#8EC6E8";
    private string _employeeInfoText = string.Empty;
    private string _deliveryLabel = DeliveryMethodExtensions.FreiBordsteinkante;
    private int _pauseAfterMinutes;
    private int _trafficBufferAfterMinutes;

    public int Position
    {
        get => _position;
        set
        {
            if (SetProperty(ref _position, value))
            {
                OnPropertyChanged(nameof(DisplayPosition));
                OnPropertyChanged(nameof(DisplayEta));
            }
        }
    }

    public int DisplayIndex
    {
        get => _displayIndex;
        set
        {
            if (SetProperty(ref _displayIndex, value))
            {
                OnPropertyChanged(nameof(DisplayPosition));
            }
        }
    }

    public string OrderId
    {
        get => _orderId;
        set
        {
            if (SetProperty(ref _orderId, value))
            {
                OnPropertyChanged(nameof(DisplayOrder));
                OnPropertyChanged(nameof(DisplayPosition));
                OnPropertyChanged(nameof(DisplayStay));
                OnPropertyChanged(nameof(DisplayEta));
                OnPropertyChanged(nameof(IsRouteStart));
                OnPropertyChanged(nameof(IsRouteEnd));
                OnPropertyChanged(nameof(RouteBadgeText));
                OnPropertyChanged(nameof(DisplayNameWithOrder));
                OnPropertyChanged(nameof(DisplayAvisoStatus));
            }
        }
    }

    public string Customer
    {
        get => _customer;
        set
        {
            if (SetProperty(ref _customer, value))
            {
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(DisplayNameWithOrder));
            }
        }
    }

    public string Address
    {
        get => _address;
        set
        {
            if (SetProperty(ref _address, value))
            {
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(DisplayNameWithOrder));
                OnPropertyChanged(nameof(DisplayAddress));
            }
        }
    }

    public double Latitude
    {
        get => _latitude;
        set => SetProperty(ref _latitude, value);
    }

    public double Longitude
    {
        get => _longitude;
        set => SetProperty(ref _longitude, value);
    }

    public bool IsCompanyAnchor
    {
        get => _isCompanyAnchor;
        set
        {
            if (SetProperty(ref _isCompanyAnchor, value))
            {
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(DisplayOrder));
                OnPropertyChanged(nameof(DisplayStay));
                OnPropertyChanged(nameof(DisplayPosition));
                OnPropertyChanged(nameof(DisplayEta));
                OnPropertyChanged(nameof(IsRouteStart));
                OnPropertyChanged(nameof(IsRouteEnd));
                OnPropertyChanged(nameof(RouteBadgeText));
                OnPropertyChanged(nameof(DisplayNameWithOrder));
            }
        }
    }

    public bool IsPauseStop
    {
        get => _isPauseStop;
        set
        {
            if (SetProperty(ref _isPauseStop, value))
            {
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(DisplayOrder));
                OnPropertyChanged(nameof(DisplayStay));
                OnPropertyChanged(nameof(DisplayPosition));
                OnPropertyChanged(nameof(DisplayEta));
                OnPropertyChanged(nameof(RouteBadgeText));
                OnPropertyChanged(nameof(DisplayNameWithOrder));
                OnPropertyChanged(nameof(DisplayAddress));
                OnPropertyChanged(nameof(DisplayEmployeeInfo));
                OnPropertyChanged(nameof(DisplayAvisoStatus));
            }
        }
    }

    public bool IsManualStop
    {
        get => _isManualStop;
        set
        {
            if (SetProperty(ref _isManualStop, value))
            {
                OnPropertyChanged(nameof(DisplayOrder));
                OnPropertyChanged(nameof(DisplayNameWithOrder));
                OnPropertyChanged(nameof(DisplayAvisoStatus));
                OnPropertyChanged(nameof(AvisoBadgeColor));
            }
        }
    }

    public bool IsStopSelected
    {
        get => _isStopSelected;
        set => SetProperty(ref _isStopSelected, value);
    }

    public bool IsLegSelected
    {
        get => _isLegSelected;
        set => SetProperty(ref _isLegSelected, value);
    }

    public bool IsDropTargetBefore
    {
        get => _isDropTargetBefore;
        set => SetProperty(ref _isDropTargetBefore, value);
    }

    public bool IsDropTargetAfter
    {
        get => _isDropTargetAfter;
        set => SetProperty(ref _isDropTargetAfter, value);
    }

    public bool IsReturnToCompanyLegVisible
    {
        get => _isReturnToCompanyLegVisible;
        set => SetProperty(ref _isReturnToCompanyLegVisible, value);
    }

    public bool IsArchivedOrder
    {
        get => _isArchivedOrder;
        set => SetProperty(ref _isArchivedOrder, value);
    }

    public int PlannedStayMinutes
    {
        get => _plannedStayMinutes;
        set
        {
            var clamped = Math.Max(0, value);
            if (SetProperty(ref _plannedStayMinutes, clamped))
            {
                OnPropertyChanged(nameof(DisplayStay));
            }
        }
    }

    public string EtaText
    {
        get => _etaText;
        set
        {
            if (SetProperty(ref _etaText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(DisplayEta));
            }
        }
    }

    public string EtaRangeText
    {
        get => _etaRangeText;
        set
        {
            if (SetProperty(ref _etaRangeText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasEtaRange));
            }
        }
    }

    public string FixedArrivalRangeText
    {
        get => _fixedArrivalRangeText;
        set => SetProperty(ref _fixedArrivalRangeText, value ?? string.Empty);
    }

    private string _scheduleConflictText = string.Empty;
    public string ScheduleConflictText
    {
        get => _scheduleConflictText;
        set => SetProperty(ref _scheduleConflictText, value);
    }

    public string AvisoStatus
    {
        get => _avisoStatus;
        set
        {
            if (SetProperty(ref _avisoStatus, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(DisplayAvisoStatus));
                OnPropertyChanged(nameof(AvisoBadgeColor));
            }
        }
    }

    public string NextLegDurationText
    {
        get => _nextLegDurationText;
        private set
        {
            if (SetProperty(ref _nextLegDurationText, value))
            {
                OnPropertyChanged(nameof(HasNextLeg));
            }
        }
    }

    public string NextLegDistanceText
    {
        get => _nextLegDistanceText;
        private set
        {
            if (SetProperty(ref _nextLegDistanceText, value))
            {
                OnPropertyChanged(nameof(HasNextLeg));
            }
        }
    }

    public string NextLegDepartureText
    {
        get => _nextLegDepartureText;
        private set => SetProperty(ref _nextLegDepartureText, value);
    }

    public string NextLegArrivalText
    {
        get => _nextLegArrivalText;
        private set => SetProperty(ref _nextLegArrivalText, value);
    }

    public string NextLegArrivalRangeText
    {
        get => _nextLegArrivalRangeText;
        private set => SetProperty(ref _nextLegArrivalRangeText, value);
    }

    public string NextLegAccentColor
    {
        get => _nextLegAccentColor;
        private set => SetProperty(ref _nextLegAccentColor, value);
    }

    public string EmployeeInfoText
    {
        get => _employeeInfoText;
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            if (SetProperty(ref _employeeInfoText, normalized))
            {
                OnPropertyChanged(nameof(DisplayEmployeeInfo));
            }
        }
    }

    public string DeliveryLabel
    {
        get => _deliveryLabel;
        set
        {
            if (SetProperty(ref _deliveryLabel, value ?? DeliveryMethodExtensions.FreiBordsteinkante))
                OnPropertyChanged(nameof(DeliveryMarkerShape));
        }
    }

    public int PauseAfterMinutes
    {
        get => _pauseAfterMinutes;
        private set
        {
            var clamped = Math.Max(0, value);
            if (SetProperty(ref _pauseAfterMinutes, clamped))
            {
                OnPropertyChanged(nameof(HasPauseAfter));
                OnPropertyChanged(nameof(PauseAfterText));
            }
        }
    }

    public int TrafficBufferAfterMinutes
    {
        get => _trafficBufferAfterMinutes;
        private set
        {
            var clamped = Math.Max(0, value);
            if (SetProperty(ref _trafficBufferAfterMinutes, clamped))
            {
                OnPropertyChanged(nameof(HasTrafficBufferAfter));
                OnPropertyChanged(nameof(TrafficBufferAfterText));
            }
        }
    }

    private bool IsCompanyDisplay => IsCompanyAnchor ||
                                     string.Equals(OrderId, "__company_start__", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(OrderId, "__company_end__", StringComparison.OrdinalIgnoreCase) ||
                                     (OrderId ?? string.Empty).StartsWith("__company_", StringComparison.OrdinalIgnoreCase);

    public bool IsRouteStart => string.Equals(OrderId, "__company_start__", StringComparison.OrdinalIgnoreCase);
    public bool IsRouteEnd => string.Equals(OrderId, "__company_end__", StringComparison.OrdinalIgnoreCase);
    public string RouteBadgeText => IsRouteStart ? "Start" : IsRouteEnd ? "Ende" : string.Empty;
    public bool HasNextLeg => !string.IsNullOrWhiteSpace(NextLegDurationText) && !string.IsNullOrWhiteSpace(NextLegDistanceText);
    public bool HasEtaRange => !string.IsNullOrWhiteSpace(EtaRangeText);
    public bool HasPauseAfter => PauseAfterMinutes > 0;
    public bool HasTrafficBufferAfter => TrafficBufferAfterMinutes > 0;
    public string DisplayPosition => IsPauseStop ? "P" : ToAlphaLabel(DisplayIndex > 0 ? DisplayIndex : Position);
    public string DeliveryMarkerShape => DeliveryLabel.Contains("Montage", StringComparison.OrdinalIgnoreCase)
        ? "triangle"
        : DeliveryLabel.Contains("Verteilung", StringComparison.OrdinalIgnoreCase) ? "square" : "circle";
    public string DisplayName => IsCompanyDisplay ? Address : (IsPauseStop ? "Pause" : (!string.IsNullOrWhiteSpace(Customer) ? Customer : Address));
    public string DisplayNameWithOrder =>
        IsCompanyDisplay || string.IsNullOrWhiteSpace(DisplayOrder) || string.Equals(DisplayOrder, "-", StringComparison.Ordinal)
            ? DisplayName
            : $"{DisplayName} ({DisplayOrder})";
    public string DisplayAddress
    {
        get
        {
            if (IsPauseStop || string.Equals(DisplayName, Address, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            return KarteSectionViewModel.BuildRouteStopAddressLine(null, null, Address);
        }
    }
    private string _manualAvisoStatus = "Keine Avisierung nötig";
    public string ManualAvisoStatus
    {
        get => _manualAvisoStatus;
        set
        {
            if (!SetProperty(ref _manualAvisoStatus, value)) return;
            OnPropertyChanged(nameof(AvisoBadgeColor));
            OnPropertyChanged(nameof(DisplayAvisoStatus));
        }
    }
    public string ManualWindowStart { get; set; } = "";
    public string ManualWindowEnd { get; set; } = "";
    public string DisplayWindow => "--";
    public string DisplayOrder => IsPauseStop || IsManualStop ? string.Empty : (string.IsNullOrWhiteSpace(OrderId) ? "-" : OrderId);
    public string DisplayStay => IsCompanyDisplay ? string.Empty : $"{PlannedStayMinutes} min";
    public string AvisoBadgeColor => IsManualStop && ManualAvisoStatus == "Keine Avisierung nötig" ? "#4EBA74" : AvisoStatusVisualService.ResolveBadgeColor(IsManualStop ? ManualAvisoStatus : AvisoStatus);
    public string DisplayEta => string.IsNullOrWhiteSpace(EtaText) ? "--:--" : EtaText;
    public string DisplayAvisoStatus => IsCompanyDisplay || IsPauseStop || (IsManualStop && ManualAvisoStatus == "Keine Avisierung nötig")
        ? string.Empty
        : (IsManualStop ? ManualAvisoStatus : AvisoStatus).Trim().ToLowerInvariant() switch
        {
            "informiert" => "Kunde informiert",
            "bestätigt" => "Termin bestätigt",
            _ => "Nicht avisiert"
        };
    public string DisplayEmployeeInfo => IsCompanyDisplay || IsPauseStop ? string.Empty : EmployeeInfoText;
    public string PauseAfterText => $"{PauseAfterMinutes} min";
    public string TrafficBufferAfterText => $"+ {TrafficBufferAfterMinutes} min";

    public void SetNextLeg(string durationText, string distanceText, string departureText, string arrivalText, string arrivalRangeText, string accentColorHex)
    {
        NextLegDurationText = durationText ?? string.Empty;
        NextLegDistanceText = distanceText ?? string.Empty;
        NextLegDepartureText = departureText ?? string.Empty;
        NextLegArrivalText = arrivalText ?? string.Empty;
        NextLegArrivalRangeText = arrivalRangeText ?? string.Empty;
        NextLegAccentColor = string.IsNullOrWhiteSpace(accentColorHex) ? "#8EC6E8" : accentColorHex;
    }

    public void ClearNextLeg()
    {
        NextLegDurationText = string.Empty;
        NextLegDistanceText = string.Empty;
        NextLegDepartureText = string.Empty;
        NextLegArrivalText = string.Empty;
        NextLegArrivalRangeText = string.Empty;
        NextLegAccentColor = "#8EC6E8";
    }

    public void AddPauseAfter(int minutes)
    {
        PauseAfterMinutes += Math.Max(0, minutes);
    }

    public void AddTrafficBufferAfter(int minutes)
    {
        TrafficBufferAfterMinutes += Math.Max(0, minutes);
    }

    public void ClearPauseAfter()
    {
        PauseAfterMinutes = 0;
    }

    public void ClearTrafficBufferAfter()
    {
        TrafficBufferAfterMinutes = 0;
    }

    private static string ToAlphaLabel(int position)
    {
        var value = Math.Max(1, position);
        var label = string.Empty;
        while (value > 0)
        {
            var remainder = (value - 1) % 26;
            label = (char)('A' + remainder) + label;
            value = (value - 1) / 26;
        }

        return label;
    }

}

public sealed record MapOrderVisualInfo(string DeliveryLabel, string StatusLabel, bool IsAssigned, string AvisoStatusLabel, bool HasPendingPreparation, bool IstVorauszahlung, bool IsLocationManuallySet, bool ManualLocationRequiresReview, string StatusColorHex);

public sealed record MapOrderOverlapAddress(string Street, string PostalCodeCity);

public sealed record MapSearchSuggestionItem(
    string PrimaryText,
    string SecondaryText,
    string Kind,
    double Latitude,
    double Longitude,
    string? OrderId);

public sealed record CompanyMarkerInfo(string Name, string Address, double Latitude, double Longitude);

public sealed class PlannedTourRouteOverlay
{
    public PlannedTourRouteOverlay(int tourId, string label, string colorHex, string? warningOutlineColorHex, IReadOnlyList<GeoPoint> points, IReadOnlyList<GeoPoint> manualStops)
    {
        TourId = tourId;
        Label = string.IsNullOrWhiteSpace(label) ? $"Tour {tourId}" : label.Trim();
        ColorHex = string.IsNullOrWhiteSpace(colorHex) ? "#2563EB" : colorHex.Trim();
        WarningOutlineColorHex = string.IsNullOrWhiteSpace(warningOutlineColorHex) ? string.Empty : warningOutlineColorHex.Trim();
        Points = (points ?? []).Select(x => new GeoPoint(x.Latitude, x.Longitude)).ToList();
        ManualStops = manualStops.Select(x => new GeoPoint(x.Latitude, x.Longitude)).ToList();
    }

    public int TourId { get; }
    public string Label { get; }
    public string ColorHex { get; }
    public string WarningOutlineColorHex { get; }
    public IReadOnlyList<GeoPoint> Points { get; }
    public IReadOnlyList<GeoPoint> ManualStops { get; }

    public PlannedTourRouteOverlay Clone()
    {
        return new PlannedTourRouteOverlay(TourId, Label, ColorHex, WarningOutlineColorHex, Points, ManualStops);
    }
}

public sealed record WebfleetTrackEmployeeOption(string ObjectUid, string EmployeeName);

public sealed record WebfleetPauseMarker(DateTimeOffset StartTime, DateTimeOffset? EndTime, double Latitude, double Longitude, bool IsActive);

internal sealed record WebfleetTrackDriverAssignment(string DriverUid, string DriverName);

public sealed record TourTimingPreview(string Arrival, string ArrivalRange, string Departure);

public sealed class SavedTourLookupItem
{
    public int TourId { get; set; }
    public string Label { get; set; } = string.Empty;

    public override string ToString()
    {
        return Label;
    }
}

public sealed record MapCalendarEntryRow(string Id, DateTime Date, string Title, string Time, string Description, string ColorHex)
{
    public bool IsCalendarEntry => true;
}

public sealed class SavedTourOverviewItem : ObservableObject
{
    private string _fixedDescription = string.Empty;
    public bool IsFixed => FixedDescription.Length > 0;
    public string FixedDescription
    {
        get => _fixedDescription;
        set
        {
            if (SetProperty(ref _fixedDescription, value)) OnPropertyChanged(nameof(IsFixed));
        }
    }
    public bool IsCalendarEntry => false;
    public string CalendarWeekSuffix { get; init; } = string.Empty;
    public bool IsFull { get; set; }
    public bool ShowFullBadge { get; set; } = true;
    public string FullDescription { get; set; } = string.Empty;
    public string VehicleName { get; set; } = "Nicht zugewiesen";
    public string TrailerName { get; set; } = string.Empty;
    public string VehicleCombinationText => FormatVehicleCombination(VehicleName, TrailerName);
    public IReadOnlyList<string> VehicleCombinationLines { get; init; } = ["Nicht zugewiesen"];

    internal static string FormatVehicleCombination(string vehicle, string trailer) => string.Join(" + ",
        new[] { vehicle, trailer }.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()));
    public SavedTourOverviewItem(int tourId, string tourName, string dateText, string startTimeText, int stopCount, string statusLabel, string statusBackground, string statusForeground, string statusGlyph, string employeeNames, double totalWeightKg, int loadCapacityKg)
    {
        TourId = tourId;
        TourName = string.IsNullOrWhiteSpace(tourName) ? $"Tour {tourId}" : tourName.Trim();
        DateText = string.IsNullOrWhiteSpace(dateText) ? "-" : dateText.Trim();
        StartTimeText = string.IsNullOrWhiteSpace(startTimeText) ? "--:--" : startTimeText.Trim();
        StopCount = Math.Max(0, stopCount);
        StatusLabel = statusLabel;
        StatusBackground = statusBackground;
        StatusForeground = statusForeground;
        StatusGlyph = statusGlyph;
        EmployeeNames = string.IsNullOrWhiteSpace(employeeNames) ? "Nicht zugewiesen" : employeeNames;
        TotalWeightText = $"{totalWeightKg:0.##} kg";
        LoadWeightSummaryText = loadCapacityKg > 0 ? $"{totalWeightKg:0.##} / {loadCapacityKg} kg" : TotalWeightText;
    }

    public int TourId { get; }
    public string TourName { get; }
    public string DateText { get; }
    public string StartTimeText { get; }
    public int StopCount { get; }
    public string StopCountText => $"{StopCount} Stopps";
    public string StatusLabel { get; }
    public string StatusBackground { get; }
    public string StatusForeground { get; }
    public string StatusGlyph { get; }
    public string EmployeeNames { get; }
    public string TotalWeightText { get; }
    public string LoadWeightSummaryText { get; }
    public LoadPlanPreview? LoadPlanPreview { get; init; }
}

internal sealed class RouteComputationCacheEntry
{
    public string Signature { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string SavedUtc { get; set; } = string.Empty;
    public List<RouteGeometryPointCacheItem> GeometryPoints { get; set; } = new();
    public List<RouteLegCacheItem> Legs { get; set; } = new();
    public List<RouteTrafficSegmentCacheItem> TrafficSegments { get; set; } = new();
}

internal sealed class RouteGeometryPointCacheItem
{
    public double Latitude { get; set; }
    public double Longitude { get; set; }
}

internal sealed class RouteLegCacheItem
{
    public int DurationMinutes { get; set; }
    public int? OptimisticDurationMinutes { get; set; }
    public int? RealisticDurationMinutes { get; set; }
    public int? PessimisticDurationMinutes { get; set; }
    public double DistanceKm { get; set; }
}

internal sealed class RouteTrafficSegmentCacheItem
{
    public int StartIndex { get; set; }
    public int EndIndex { get; set; }
    public string TrafficLevel { get; set; } = string.Empty;
}

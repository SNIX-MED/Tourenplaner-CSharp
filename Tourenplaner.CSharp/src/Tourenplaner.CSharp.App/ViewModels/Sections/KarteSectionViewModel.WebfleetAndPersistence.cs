using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.Views.Dialogs;
using Tourenplaner.CSharp.Application.Common;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.App.ViewModels.Sections;

public sealed partial class KarteSectionViewModel
{
    private Task SendCurrentTourToWebfleetAsync()
    {
        return SendCurrentTourToWebfleetCoreAsync(CancellationToken.None);
    }

    private async Task SendCurrentTourToWebfleetCoreAsync(CancellationToken cancellationToken)
    {
        if (_hasUnsavedRouteChanges)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Die Tour enthält noch ungespeicherte Änderungen. Bitte speichere die Tour zuerst, damit WEBFLEET exakt den aktuellen Stand mit Stoppreihenfolge und Zeiten erhält.",
                "WEBFLEET-Tour synchronisieren",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var tourId = ResolveCurrentTourId();
        var tours = (await _tourRepository.LoadAsync(cancellationToken)).ToList();
        var tour = tours.FirstOrDefault(x => x.Id == tourId);
        if (tour is null)
        {
            StatusText = "Bitte zuerst eine gespeicherte Tour auswählen.";
            return;
        }

        var tourBeforeConfirmation = JsonSerializer.Serialize(tour);
        if (tour.ScheduleVersion < Tourenplaner.CSharp.Application.Services.TourScheduleService.CurrentVersion)
        {
            StatusText = "Bitte die Tour zuerst bearbeiten, die Fahrzeiten und Zeitfenster prüfen und speichern, bevor sie an WEBFLEET gesendet wird.";
            return;
        }
        var settings = await _settingsRepository.LoadAsync(cancellationToken);
        var webfleet = await ResolveWebfleetSettingsAsync(settings);
        if (!webfleet.IsEnabled || !webfleet.HasCredentials)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show("WEBFLEET ist noch nicht vollständig eingerichtet. Bitte zuerst unter Einstellungen > WEBFLEET aktivieren, API-Key und Passwort eingeben und die Verbindung testen.", "WEBFLEET", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var employees = await _employeeRepository.LoadAsync(cancellationToken);
        var driverCandidates = employees.Where(employee => !employee.IsDeleted && (tour.EmployeeIds ?? []).Any(id => string.Equals(id, employee.Id, StringComparison.OrdinalIgnoreCase)) && !string.IsNullOrWhiteSpace(employee.WebfleetObjectUid)).ToList();
        if (driverCandidates.Count == 0)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show("Keinem der für die Tour zugeordneten Mitarbeiter ist ein WEBFLEET-Gerät zugeordnet.", "WEBFLEET-Fahrer prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var allowAll = tour.GetVehicleIds().Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 &&
                       driverCandidates.Select(x => x.WebfleetObjectUid).Distinct(StringComparer.Ordinal).Count() > 1;
        IReadOnlyList<Employee> selectedDrivers = [driverCandidates[0]];
        var syncAll = false;
        if (driverCandidates.Count > 1)
        {
            var dialog = new WebfleetDriverSelectionDialogWindow(driverCandidates, allowAll) { Owner = System.Windows.Application.Current?.MainWindow };
            if (dialog.ShowDialog() != true) return;
            syncAll = dialog.AllSelected;
            selectedDrivers = syncAll ? driverCandidates : [dialog.SelectedDriver!];
        }
        var vehicles = selectedDrivers.DistinctBy(driver => driver.WebfleetObjectUid, StringComparer.Ordinal)
            .Select(driver => new Vehicle { Id = driver.Id, Name = driver.DisplayName, WebfleetObjectUid = driver.WebfleetObjectUid, WebfleetObjectNumber = driver.WebfleetObjectNumber })
            .ToList();
        var primaryUid = tour.WebfleetDispatch?.ObjectUid;
        if (string.IsNullOrWhiteSpace(primaryUid)) primaryUid = vehicles[0].WebfleetObjectUid;
        var targets = vehicles.Select(vehicle => (Vehicle: vehicle, Additional:
            !string.Equals(vehicle.WebfleetObjectUid, primaryUid, StringComparison.Ordinal) &&
            (syncAll || tour.WebfleetDispatch?.AdditionalDevices.ContainsKey(vehicle.WebfleetObjectUid) == true))).ToList();
        var currentOrders = await _orderRepository.GetAllAsync(cancellationToken);
        var destinationsBeforeConfirmation = TourAddressReviewService.DestinationSnapshot([tour], currentOrders);
        var dispatch = new WebfleetTourDispatchService(currentOrders, _companyLocation);
        var errors = targets.SelectMany(target => dispatch.Validate(tour, target.Vehicle)).Distinct().ToList();
        if (errors.Count > 0)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(string.Join(Environment.NewLine, errors), "WEBFLEET-Versand prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var webfleetClient = new WebfleetConnectService();
        var previews = new List<(Vehicle Vehicle, bool Additional, WebfleetTourSyncResult Result)>();
        foreach (var target in targets)
        {
            var preview = await dispatch.PreviewSynchronizationAsync(tour, target.Vehicle, webfleet, webfleetClient, cancellationToken, target.Additional);
            previews.Add((target.Vehicle, target.Additional, preview));
        }
        if (previews.All(preview => !preview.Result.HasChanges))
        {
            StatusText = "WEBFLEET: Alle ausgewählten Geräte sind bereits aktuell.";
            return;
        }

        var synchronizationMessage = $"Tour \"{tour.Name}\" synchronisieren?{Environment.NewLine}{Environment.NewLine}" +
            string.Join(Environment.NewLine, previews.Select(preview =>
                $"{preview.Vehicle.Name}: {preview.Result.CreateCount} neu, {preview.Result.UpdateCount} aktualisieren, " +
                $"{preview.Result.UnchangedCount} unverändert, {preview.Result.DeleteCount} löschen"));
        if (syncAll)
            synchronizationMessage += $"{Environment.NewLine}{Environment.NewLine}Die Aufträge können auf jedem Gerät separat gestartet werden.";
        if (Tourenplaner.CSharp.App.Services.AppMessageBox.Show(synchronizationMessage, "WEBFLEET-Tour synchronisieren", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        // The confirmation dialog may remain open while another client edits an order.
        var latestTours = (await _tourRepository.LoadAsync(cancellationToken)).ToList();
        var latestTour = latestTours.FirstOrDefault(t => t.Id == tour.Id);
        if (latestTour is null || JsonSerializer.Serialize(latestTour) != tourBeforeConfirmation)
        {
            AppMessageBox.Show("Die Tour wurde zwischenzeitlich geändert. Bitte die aktuelle Planung prüfen und den Versand erneut starten.",
                "WEBFLEET-Versand prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        currentOrders = await _orderRepository.GetAllAsync(cancellationToken);
        if (TourAddressReviewService.DestinationSnapshot([tour], currentOrders) != destinationsBeforeConfirmation)
        {
            AppMessageBox.Show("Ein Fahrtziel wurde zwischenzeitlich geändert. Bitte Route und Zeiten prüfen und den Versand erneut starten.",
                "WEBFLEET-Versand prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        dispatch = new WebfleetTourDispatchService(currentOrders, _companyLocation);
        errors = targets.SelectMany(target => dispatch.Validate(tour, target.Vehicle)).Distinct().ToList();
        if (errors.Count > 0)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(string.Join(Environment.NewLine, errors), "WEBFLEET-Versand prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var messages = new List<string>();
        foreach (var target in previews.OrderBy(preview => preview.Additional))
        {
            var result = await dispatch.DispatchAsync(latestTour, target.Vehicle, webfleet, webfleetClient, cancellationToken, target.Additional);
            await _tourRepository.SaveAsync(latestTours, cancellationToken);
            messages.Add(result.LastMessage);
        }
        StatusText = string.Join(Environment.NewLine, messages);
        await RefreshAfterLocalMutationAsync(tour.Id);
    }

    private Task ToggleWebfleetVehiclesAsync()
    {
        return ToggleWebfleetVehiclesCoreAsync(CancellationToken.None);
    }

    private async Task ToggleWebfleetVehiclesCoreAsync(CancellationToken cancellationToken)
    {
        if (_areWebfleetVehiclesVisible)
        {
            StopWebfleetVehicleAutoRefresh();
            _webfleetVehicles.Clear();
            _webfleetTrackLoadRevision++;
            _webfleetLiveTrack.Clear();
            _webfleetTrackWarning = null;
            _webfleetPauseMarkers.Clear();
            _areWebfleetVehiclesVisible = false;
            _webfleetVehicleRevision++;
            _webfleetTrackRevision++;
            OnPropertyChanged(nameof(WebfleetVehicleRevision));
            OnPropertyChanged(nameof(WebfleetTrackRevision));
            OnPropertyChanged(nameof(AreWebfleetVehiclesVisible));
            OnPropertyChanged(nameof(WebfleetVehiclesButtonToolTip));
            OnPropertyChanged(nameof(WebfleetVehiclesButtonImagePath));
            StatusText = "WEBFLEET-Fahrzeugpositionen ausgeblendet.";
            return;
        }

        await RefreshWebfleetVehiclesAsync(cancellationToken);
        if (_areWebfleetVehiclesVisible)
        {
            StartWebfleetVehicleAutoRefresh();
        }
    }

    private void StartWebfleetVehicleAutoRefresh()
    {
        StopWebfleetVehicleAutoRefresh();
        _webfleetVehicleRefreshCts = new CancellationTokenSource();
        RefreshWebfleetVehiclesPeriodicallyAsync(_webfleetVehicleRefreshCts.Token).Forget();
    }

    private void StopWebfleetVehicleAutoRefresh()
    {
        _webfleetVehicleRefreshCts?.Cancel();
        _webfleetVehicleRefreshCts?.Dispose();
        _webfleetVehicleRefreshCts = null;
    }

    private async Task RefreshWebfleetVehiclesPeriodicallyAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && _areWebfleetVehiclesVisible)
        {
            try
            {
                var settings = await _settingsRepository.LoadAsync(cancellationToken);
                var webfleet = await ResolveWebfleetSettingsAsync(settings);
                var refreshSeconds = Math.Clamp(webfleet.PositionRefreshSeconds, 30, 3600);
                await Task.Delay(TimeSpan.FromSeconds(refreshSeconds), cancellationToken);
                if (cancellationToken.IsCancellationRequested || !_areWebfleetVehiclesVisible)
                {
                    break;
                }

                await RefreshWebfleetVehiclesAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                StatusText = $"WEBFLEET-Fahrzeugpositionen konnten nicht automatisch aktualisiert werden: {ex.Message}";
            }
        }
    }

    private async Task RefreshWebfleetVehiclesAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _settingsRepository.LoadAsync(cancellationToken);
        var webfleet = await ResolveWebfleetSettingsAsync(settings);
        if (!webfleet.IsEnabled || !webfleet.HasCredentials)
        {
            StatusText = "WEBFLEET ist noch nicht eingerichtet.";
            return;
        }
        var vehicles = await new WebfleetConnectService().GetVehiclesAsync(webfleet, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _webfleetVehicles.Clear();
        _webfleetVehicles.AddRange(vehicles.Where(x => x.Latitude.HasValue && x.Longitude.HasValue));
        _areWebfleetVehiclesVisible = true;
        _webfleetVehicleRevision++;
        OnPropertyChanged(nameof(WebfleetVehicleRevision));
        OnPropertyChanged(nameof(AreWebfleetVehiclesVisible));
        OnPropertyChanged(nameof(WebfleetVehiclesButtonToolTip));
        OnPropertyChanged(nameof(WebfleetVehiclesButtonImagePath));
        StatusText = $"WEBFLEET: {_webfleetVehicles.Count} Fahrzeugposition(en) aktualisiert.";
        var trackedVehicle = _webfleetVehicles.FirstOrDefault(x => string.Equals(x.ObjectUid, _webfleetLiveTrack.ObjectUid, StringComparison.OrdinalIgnoreCase));
        if (trackedVehicle is not null && _webfleetLiveTrack.Append(trackedVehicle, DateTimeOffset.Now))
        {
            _webfleetTrackRevision++;
            OnPropertyChanged(nameof(WebfleetTrackRevision));
            PublishWebfleetTrackStatus();
        }
        if (!_webfleetTrackHistoryRefreshRunning && _webfleetLiveTrack.TryBeginHistoryRefresh(DateTimeOffset.Now))
        {
            RefreshLiveWebfleetTrackHistoryAsync(webfleet, cancellationToken).Forget();
        }
    }

    private async Task RefreshLiveWebfleetTrackHistoryAsync(WebfleetConnectionSettings settings, CancellationToken cancellationToken)
    {
        _webfleetTrackHistoryRefreshRunning = true;
        var generation = _webfleetLiveTrack.Generation;
        var objectUid = _webfleetLiveTrack.ObjectUid;
        var date = _webfleetLiveTrack.Date;
        try
        {
            var from = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));
            var points = await new WebfleetConnectService().GetTrackAsync(settings, objectUid, from, from.AddDays(1).AddTicks(-1), cancellationToken);
            if (cancellationToken.IsCancellationRequested || !_webfleetLiveTrack.IsToday(DateTimeOffset.Now) ||
                !_webfleetLiveTrack.MergeHistory(generation, points)) return;
            _webfleetTrackRevision++;
            OnPropertyChanged(nameof(WebfleetTrackRevision));
            PublishWebfleetTrackStatus();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Retain the displayed track and continue appending live positions on history failure.
            if (generation == _webfleetLiveTrack.Generation)
                StatusText = $"WEBFLEET-Verlauf konnte nicht nachgeladen werden; Live-Positionen werden weiter ergänzt: {ex.Message}";
        }
        finally
        {
            _webfleetTrackHistoryRefreshRunning = false;
        }
    }

    private async Task SaveSelectedTourOverviewStartTimeAsync(
        int tourId,
        bool suppressNoChangeStatus = false,
        bool suppressSuccessStatus = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var tours = (await _tourRepository.LoadAsync(cancellationToken)).ToList();
            var tour = tours.FirstOrDefault(x => x.Id == tourId);
            if (tour is null)
            {
                Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                    "Die ausgewählte Tour wurde nicht gefunden.",
                    "Tour speichern",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                await RefreshAsync();
                return;
            }

            var updatedStartTime = RouteStartTime;
            if (string.Equals((tour.StartTime ?? string.Empty).Trim(), updatedStartTime, StringComparison.Ordinal))
            {
                SetRouteChanged(false);
                if (!suppressNoChangeStatus)
                {
                    StatusText = "Keine Änderungen zum Speichern.";
                }
                return;
            }

            tour.StartTime = updatedStartTime;
            await SaveTourRecordAsync(tour, tours, cancellationToken);
            _dataSyncService.PublishTours(_instanceId, tourId.ToString(CultureInfo.InvariantCulture), tourId.ToString(CultureInfo.InvariantCulture));
            await LoadSavedToursAsync(tourId);
            SetRouteChanged(false);
            if (!suppressSuccessStatus)
            {
                StatusText = $"Startzeit für {BuildTourLookupLabel(tour)} gespeichert.";
            }
        }
        catch (ConcurrencyConflictException conflict)
        {
            StatusText = "Tour wurde wegen eines Mehrbenutzer-Konflikts nicht gespeichert.";
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Die Tour wurde nicht gespeichert. Die Daten werden neu geladen.\n\n{conflict.Message}",
                "Mehrbenutzer-Konflikt",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            await RefreshAsync();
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

    private async Task SaveTourRecordAsync(
        TourRecord tour,
        IReadOnlyList<TourRecord> fallbackSnapshot,
        CancellationToken cancellationToken = default)
    {
        var expectedToken = tour.ConcurrencyToken;
        if (_tourMutationStore is not null) await _tourMutationStore.UpsertAsync(tour, cancellationToken);
        else await _tourRepository.SaveAsync(fallbackSnapshot, cancellationToken);
        AcceptCommittedTourVersion(tour, expectedToken);
    }

    private async Task SaveToursAndOrdersAsync(
        IReadOnlyList<TourRecord> tours,
        IReadOnlyList<Order> orders,
        IReadOnlyList<TourRecord>? toursToDelete = null,
        IReadOnlyList<Order>? ordersToDelete = null,
        CancellationToken cancellationToken = default)
    {
        var expectedTokens = tours.ToDictionary(x => x.Id, x => x.ConcurrencyToken);
        if (_tourOrderTransactionStore is not null)
        {
            await _tourOrderTransactionStore.SaveAsync(tours, orders, toursToDelete, ordersToDelete, cancellationToken);
        }
        else
        {
            await _tourRepository.SaveAsync(tours, cancellationToken);
            // The fallback stores commit independently. A later order failure
            // cannot roll back the already committed tour version.
            foreach (var tour in tours) AcceptCommittedTourVersion(tour, expectedTokens[tour.Id]);
            await _orderRepository.SaveAllAsync(orders, cancellationToken);
            return;
        }
        foreach (var tour in tours) AcceptCommittedTourVersion(tour, expectedTokens[tour.Id]);
    }

    internal void AcceptCommittedTourVersion(TourRecord committed, string? expectedToken)
    {
        // Only advance the draft for a write based on its own current version.
        // Reloading an unrelated/newer snapshot must never acknowledge a remote edit.
        if (IsLoadedTourEditing && committed.Id == _loadedTourLeaseId &&
            string.Equals(_loadedTourEditConcurrencyToken, expectedToken, StringComparison.Ordinal))
            _loadedTourEditConcurrencyToken = committed.ConcurrencyToken;
    }

    private Task SaveChangedToursAndOrdersAsync(
        IReadOnlyList<TourRecord> originalTours,
        IReadOnlyList<TourRecord> currentTours,
        IReadOnlyList<Order> originalOrders,
        IReadOnlyList<Order> currentOrders,
        CancellationToken cancellationToken = default)
    {
        return _tourOrderTransactionStore is not null
            ? SaveToursAndOrdersAsync(
                SelectChangedItems(originalTours, currentTours, x => x.Id.ToString(CultureInfo.InvariantCulture)),
                SelectChangedItems(originalOrders, currentOrders, x => x.Id),
                cancellationToken: cancellationToken)
            : SaveToursAndOrdersAsync(currentTours, currentOrders, cancellationToken: cancellationToken);
    }

    private static List<T> CloneItems<T>(IEnumerable<T> items)
        => JsonSerializer.Deserialize<List<T>>(JsonSerializer.Serialize(items ?? [])) ?? [];

    private static IReadOnlyList<T> SelectChangedItems<T>(
        IEnumerable<T> originalItems,
        IEnumerable<T> currentItems,
        Func<T, string> keySelector)
    {
        var originals = (originalItems ?? []).ToDictionary(keySelector, StringComparer.OrdinalIgnoreCase);
        return (currentItems ?? [])
            .Where(item => !originals.TryGetValue(keySelector(item), out var original) || !AreEquivalentWithoutConcurrencyToken(original, item))
            .ToList();
    }

    private static bool AreEquivalentWithoutConcurrencyToken<T>(T left, T right)
    {
        static string Serialize(T value)
        {
            var node = JsonSerializer.SerializeToNode(value) as JsonObject;
            node?.Remove("ConcurrencyToken");
            node?.Remove("concurrencyToken");
            return node?.ToJsonString() ?? string.Empty;
        }

        return string.Equals(Serialize(left), Serialize(right), StringComparison.Ordinal);
    }

}

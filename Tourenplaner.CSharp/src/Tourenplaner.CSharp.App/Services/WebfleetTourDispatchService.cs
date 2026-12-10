using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Tourenplaner.CSharp.Application.Common;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.App.Services;

public sealed record WebfleetTourSyncResult(int CreateCount, int UpdateCount, int UnchangedCount, int DeleteCount)
{
    public bool HasChanges => CreateCount + UpdateCount + DeleteCount > 0;
}

public sealed class WebfleetTourDispatchService
{
    private readonly IReadOnlyDictionary<string, Order>? _orders;
    private readonly GeoPoint? _companyLocation;

    public WebfleetTourDispatchService(IEnumerable<Order>? orders = null, GeoPoint? companyLocation = null)
    {
        _companyLocation = companyLocation;
        _orders = orders?.Where(order => !string.IsNullOrWhiteSpace(order.Id))
            .ToDictionary(order => order.Id.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    public (string Street, string PostalCode, string City, double Latitude, double Longitude) ResolveDestination(TourStopRecord stop)
    {
        if (IsCompanyEndStop(stop))
        {
            var latitude = stop.Lat;
            var longitude = stop.Lon ?? stop.Lng;
            if (!latitude.HasValue || !longitude.HasValue)
                (latitude, longitude) = (_companyLocation?.Latitude, _companyLocation?.Longitude);
            return ("Konstanzerstrasse 14", "8274", "Tägerwilen", latitude ?? double.NaN, longitude ?? double.NaN);
        }
        if (IsManualStop(stop) || _orders is null)
            return (stop.Address, string.Empty, string.Empty, stop.Lat ?? double.NaN, stop.Lon ?? stop.Lng ?? double.NaN);
        if (!_orders.TryGetValue((stop.Auftragsnummer ?? string.Empty).Trim(), out var order))
            throw new InvalidOperationException($"Stopp {stop.Order}: Auftrag für die Lieferadresse wurde nicht gefunden.");
        var address = order.DeliveryAddress;
        var street = OrderAddressFormatting.BuildStreetLine(address?.Street, address?.HouseNumber);
        if (string.IsNullOrWhiteSpace(street) || string.IsNullOrWhiteSpace(address?.PostalCode) || string.IsNullOrWhiteSpace(address.City))
            throw new InvalidOperationException($"Auftrag {order.Id}: Die Lieferadresse ist unvollständig. WEBFLEET-Versand abgebrochen.");
        if (order.ManualLocationRequiresReview || order.Location is null ||
            !double.IsFinite(order.Location.Latitude) || order.Location.Latitude is < -90 or > 90 ||
            !double.IsFinite(order.Location.Longitude) || order.Location.Longitude is < -180 or > 180)
            throw new InvalidOperationException($"Auftrag {order.Id}: Die Position der Lieferadresse muss geprüft werden.");
        return (street, address.PostalCode.Trim(), address.City.Trim(), order.Location.Latitude, order.Location.Longitude);
    }

    public IReadOnlyList<string> Validate(TourRecord tour, Vehicle? vehicle)
    {
        var errors = new List<string>();
        if (tour is null) return ["Die Tour fehlt."];
        if (tour.AddressReviewOrderIds.Count > 0)
            errors.Add(TourAddressReviewService.Warning + ": Aufträge " + string.Join(", ", tour.AddressReviewOrderIds) +
                ". Bitte die Adressänderung unter Touren prüfen und bestätigen. " + tour.AddressReviewRoutingError);
        if (vehicle is null || string.IsNullOrWhiteSpace(vehicle.WebfleetObjectUid)) errors.Add("Dem Tourfahrzeug ist noch kein WEBFLEET-Fahrzeug zugeordnet.");
        foreach (var stop in tour.Stops.Where(IsDispatchableStop))
        {
            if (stop.ScheduleConflict) errors.Add($"Stopp {stop.Order}: {stop.ScheduleConflictText}");
            try
            {
                var destination = ResolveDestination(stop);
                if (double.IsNaN(destination.Latitude) || double.IsNaN(destination.Longitude))
                    errors.Add($"Stopp {stop.Order}: Koordinaten fehlen.");
                else if (!double.IsFinite(destination.Latitude) || !double.IsFinite(destination.Longitude) ||
                    Math.Abs(destination.Latitude) > 90 || Math.Abs(destination.Longitude) > 180)
                    errors.Add($"Stopp {stop.Order}: Ungültige Koordinaten.");
            }
            catch (InvalidOperationException ex) { errors.Add(ex.Message); }
            if (RequiresCustomerOrder(stop) && string.IsNullOrWhiteSpace(stop.Auftragsnummer)) errors.Add($"Stopp {stop.Order}: Auftragsnummer fehlt.");
        }
        return errors;
    }

    public async Task<WebfleetTourSyncResult> PreviewSynchronizationAsync(TourRecord tour, Vehicle vehicle, WebfleetConnectionSettings settings, WebfleetConnectService client, CancellationToken cancellationToken = default, bool additionalDevice = false)
    {
        var errors = Validate(tour, vehicle);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        var dispatch = ResolveDispatch(tour, vehicle, additionalDevice);
        EnsureSameObject(dispatch, vehicle);
        var stopsToDispatch = GetDispatchStops(tour);
        var plan = await BuildSynchronizationPlanAsync(tour, vehicle, settings, client, dispatch, stopsToDispatch, cancellationToken, additionalDevice);
        return plan.Result;
    }

    public async Task<WebfleetDispatchRecord> DispatchAsync(TourRecord tour, Vehicle vehicle, WebfleetConnectionSettings settings, WebfleetConnectService client, CancellationToken cancellationToken = default, bool additionalDevice = false)
    {
        var errors = Validate(tour, vehicle);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        var dispatch = ResolveDispatch(tour, vehicle, additionalDevice);
        EnsureSameObject(dispatch, vehicle);
        var stopsToDispatch = GetDispatchStops(tour);
        var plan = await BuildSynchronizationPlanAsync(tour, vehicle, settings, client, dispatch, stopsToDispatch, cancellationToken, additionalDevice);
        dispatch.ObjectUid = vehicle.WebfleetObjectUid;
        dispatch.ObjectName = vehicle.Name;
        dispatch.State = "sending";
        foreach (var orderId in plan.OrderIdsToDelete)
        {
            await client.DeleteOrderAsync(settings, orderId, cancellationToken);
        }
        foreach (var item in plan.Items)
        {
            if (item.Action == SynchronizationAction.Create)
            {
                try
                {
                    await client.SendDestinationOrderAsync(settings, item.Request, cancellationToken);
                }
                catch (InvalidOperationException exception) when (IsOrderAlreadyPresent(exception))
                {
                    await client.UpdateDestinationOrderAsync(settings, item.Request, cancellationToken);
                    item.Action = SynchronizationAction.Update;
                }
            }
            else if (item.Action == SynchronizationAction.Update)
            {
                await client.UpdateDestinationOrderAsync(settings, item.Request, cancellationToken);
            }
        }

        dispatch.Stops = plan.Items.Select(item => new WebfleetStopDispatchRecord
        {
            StopId = item.Stop.Id,
            WebfleetOrderId = item.Request.OrderId,
            ScheduledDate = item.Request.ScheduledDate,
            StateCode = 100,
            StateLabel = item.Action == SynchronizationAction.Unchanged ? "Bereits vorhanden" : "Gesendet",
            StateChangedAtUtc = DateTimeOffset.UtcNow
        }).ToList();
        dispatch.State = "sent";
        if (additionalDevice) tour.WebfleetDispatch.AdditionalDevices[vehicle.WebfleetObjectUid] = dispatch;
        dispatch.SentAtUtc = DateTimeOffset.UtcNow;
        var result = new WebfleetTourSyncResult(
            plan.Items.Count(item => item.Action == SynchronizationAction.Create),
            plan.Items.Count(item => item.Action == SynchronizationAction.Update),
            plan.Items.Count(item => item.Action == SynchronizationAction.Unchanged),
            plan.OrderIdsToDelete.Count);
        dispatch.LastMessage = BuildSynchronizationMessage(result, vehicle.Name);
        return dispatch;
    }

    private async Task<SynchronizationPlan> BuildSynchronizationPlanAsync(
        TourRecord tour,
        Vehicle vehicle,
        WebfleetConnectionSettings settings,
        WebfleetConnectService client,
        WebfleetDispatchRecord dispatch,
        IReadOnlyList<TourStopRecord> stops,
        CancellationToken cancellationToken, bool additionalDevice)
    {
        if (_orders is null && stops.Any(RequiresCustomerOrder))
            throw new InvalidOperationException("WEBFLEET-Versand benötigt aktuelle Auftragsdaten zur Prüfung der Lieferadressen.");
        var devicePrefix = additionalDevice ? BuildDeviceOrderPrefix(tour.Id, vehicle.WebfleetObjectUid) : null;
        var items = stops.Select((stop, dispatchPosition) =>
        {
            var sourceOrder = IsCompanyEndStop(stop) ? "ZIEL" :
                IsManualStop(stop) ? "MANUELL" : stop.Auftragsnummer ?? string.Empty;
            var orderId = devicePrefix is null ? BuildOrderId(tour.Id, dispatchPosition + 1, sourceOrder) :
                devicePrefix + dispatchPosition.ToString("X6", CultureInfo.InvariantCulture);
            var arrivalWindow = BuildWebfleetArrivalWindow(tour, stop);
            var destination = ResolveDestination(stop);
            return new SynchronizationItem(stop, new WebfleetDestinationOrderRequest(
                vehicle.WebfleetObjectUid,
                orderId,
                BuildOrderText(tour, stop, dispatchPosition + 1),
                destination.Latitude,
                destination.Longitude,
                "CH",
                destination.PostalCode,
                destination.City,
                destination.Street,
                ResolveDispatchDate(tour, arrivalWindow.PlannedArrival),
                arrivalWindow.PlannedArrival,
                arrivalWindow.ArrivalToleranceMinutes));
        }).ToList();

        var remoteOrders = new List<WebfleetOrderSnapshot>();
        foreach (var date in ResolveSynchronizationDates(tour, items.Select(item => item.Request.ScheduledDate), dispatch))
            remoteOrders.AddRange(await client.GetOrdersAsync(settings, vehicle.WebfleetObjectUid, date, cancellationToken));
        var remoteOrdersById = remoteOrders
            .GroupBy(order => order.OrderId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var item in items)
        {
            item.Action = !remoteOrdersById.TryGetValue(item.Request.OrderId, out var remoteOrder)
                ? SynchronizationAction.Create
                : IsChanged(remoteOrder, item.Request) ? SynchronizationAction.Update : SynchronizationAction.Unchanged;
        }

        var desiredOrderIds = items.Select(item => item.Request.OrderId).ToHashSet(StringComparer.Ordinal);
        var orderIdsToDelete = FindObsoleteOrderIds(tour.Id, dispatch, desiredOrderIds, remoteOrdersById.Keys, devicePrefix);
        foreach (var companyStop in tour.Stops.Where(stop => !additionalDevice && (IsCompanyStartStop(stop) || IsCompanyEndStop(stop))))
        {
            var companyOrderNumber = IsCompanyStartStop(companyStop)
                ? TourStopIdentity.CompanyStartOrderNumber
                : TourStopIdentity.CompanyEndOrderNumber;
            var legacyCompanyOrderId = BuildLegacyPaddedOrderId(tour.Id, companyStop.Order, companyStop.Auftragsnummer ?? companyOrderNumber);
            if (!desiredOrderIds.Contains(legacyCompanyOrderId) &&
                await client.GetOrderAsync(settings, legacyCompanyOrderId, cancellationToken) is not null)
            {
                orderIdsToDelete.Add(legacyCompanyOrderId);
            }
        }
        orderIdsToDelete = orderIdsToDelete.Distinct(StringComparer.Ordinal).ToList();
        var result = new WebfleetTourSyncResult(
            items.Count(item => item.Action == SynchronizationAction.Create),
            items.Count(item => item.Action == SynchronizationAction.Update),
            items.Count(item => item.Action == SynchronizationAction.Unchanged),
            orderIdsToDelete.Count);
        return new SynchronizationPlan(items, orderIdsToDelete, result);
    }

    private static bool IsChanged(WebfleetOrderSnapshot remoteOrder, WebfleetDestinationOrderRequest desiredOrder) =>
        !string.Equals(remoteOrder.OrderText, desiredOrder.OrderText, StringComparison.Ordinal) ||
        !AreSameCoordinates(remoteOrder.Latitude, desiredOrder.Latitude) ||
        !AreSameCoordinates(remoteOrder.Longitude, desiredOrder.Longitude) ||
        !string.Equals(remoteOrder.Street, desiredOrder.Street, StringComparison.Ordinal) ||
        (!string.IsNullOrWhiteSpace(desiredOrder.PostalCode) && !string.Equals(remoteOrder.PostalCode, desiredOrder.PostalCode, StringComparison.Ordinal)) ||
        (!string.IsNullOrWhiteSpace(desiredOrder.City) && !string.Equals(remoteOrder.City, desiredOrder.City, StringComparison.Ordinal)) ||
        remoteOrder.ScheduledDate != desiredOrder.ScheduledDate ||
        (desiredOrder.PlannedArrival.HasValue &&
            (remoteOrder.PlannedArrivalTime != TimeOnly.FromDateTime(desiredOrder.PlannedArrival.Value.DateTime) ||
             remoteOrder.ArrivalToleranceMinutes != desiredOrder.ArrivalToleranceMinutes));

    private static bool AreSameCoordinates(double? first, double second) => first.HasValue && Math.Abs(first.Value - second) < 0.000001d;

    private static bool IsOrderAlreadyPresent(InvalidOperationException exception) =>
        exception.Message.Contains("2515", StringComparison.Ordinal) ||
        exception.Message.Contains("order already exists", StringComparison.OrdinalIgnoreCase);

    private static void EnsureSameObject(WebfleetDispatchRecord dispatch, Vehicle vehicle)
    {
        if (dispatch.Stops.Count > 0 && !string.IsNullOrWhiteSpace(dispatch.ObjectUid) && !string.Equals(dispatch.ObjectUid, vehicle.WebfleetObjectUid, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Diese Tour wurde bereits an ein anderes WEBFLEET-Gerät gesendet. Bitte die bestehende Zuweisung nicht überschreiben.");
        }
    }

    private static string BuildSynchronizationMessage(WebfleetTourSyncResult result, string vehicleName) =>
        $"WEBFLEET synchronisiert: {result.CreateCount} neu, {result.UpdateCount} aktualisiert, {result.UnchangedCount} unverändert, {result.DeleteCount} gelöscht ({vehicleName}).";

    private sealed record SynchronizationPlan(IReadOnlyList<SynchronizationItem> Items, IReadOnlyList<string> OrderIdsToDelete, WebfleetTourSyncResult Result);

    private sealed class SynchronizationItem(TourStopRecord stop, WebfleetDestinationOrderRequest request)
    {
        public TourStopRecord Stop { get; } = stop;
        public WebfleetDestinationOrderRequest Request { get; } = request;
        public SynchronizationAction Action { get; set; }
    }

    private enum SynchronizationAction
    {
        Create,
        Update,
        Unchanged
    }

    private static string BuildOrderId(int tourId, int dispatchPosition, string sourceOrder)
    {
        var prefix = $"T{tourId}-{dispatchPosition}";
        return $"{prefix}-{sourceOrder}".Length <= 20 ? $"{prefix}-{sourceOrder}" : prefix;
    }

    private static WebfleetDispatchRecord ResolveDispatch(TourRecord tour, Vehicle vehicle, bool additionalDevice)
    {
        if (!additionalDevice) return tour.WebfleetDispatch ??= new WebfleetDispatchRecord();
        return tour.WebfleetDispatch.AdditionalDevices.GetValueOrDefault(vehicle.WebfleetObjectUid) ?? new WebfleetDispatchRecord();
    }

    private static string BuildDeviceOrderPrefix(int tourId, string objectUid)
    {
        var key = tourId.ToString(CultureInfo.InvariantCulture) + ":" + objectUid;
        return "W" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..13];
    }

    private static List<string> FindObsoleteOrderIds(int tourId, WebfleetDispatchRecord dispatch,
        IReadOnlySet<string> desiredOrderIds, IEnumerable<string> remoteOrderIds, string? devicePrefix)
    {
        var remoteIds = remoteOrderIds.ToHashSet(StringComparer.Ordinal);
        return dispatch.Stops.Select(stop => stop.WebfleetOrderId)
            .Concat(remoteIds.Where(orderId => devicePrefix is null ? IsTourOrderId(orderId, tourId) :
                orderId.Length == 20 && orderId.StartsWith(devicePrefix, StringComparison.Ordinal)))
            .Where(orderId => !string.IsNullOrWhiteSpace(orderId) && !desiredOrderIds.Contains(orderId) && remoteIds.Contains(orderId))
            .Distinct(StringComparer.Ordinal).ToList();
    }

    private static bool IsTourOrderId(string orderId, int tourId)
    {
        // Match the complete generated tour/position components, including legacy
        // padded IDs. Never use a loose prefix that could include another tour.
        var parts = orderId.Split('-', 3);
        return parts.Length >= 2 && parts[0].StartsWith('T') &&
            int.TryParse(parts[0].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id == tourId &&
            int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var position) && position > 0;
    }

    private static string BuildLegacyPaddedOrderId(int tourId, int stopOrder, string sourceOrder)
    {
        var prefix = $"T{tourId:D5}-{stopOrder:D3}";
        return $"{prefix}-{sourceOrder}".Length <= 20 ? $"{prefix}-{sourceOrder}" : prefix;
    }
    private static string BuildOrderText(TourRecord tour, TourStopRecord stop, int dispatchPosition) =>
        IsCompanyEndStop(stop) ? "Gawela GmbH" : $"{tour.Name} · Stopp {dispatchPosition}: {stop.Name}";

    private static IReadOnlyList<TourStopRecord> GetDispatchStops(TourRecord tour) =>
        tour.Stops.Where(IsDispatchableStop).OrderBy(IsCompanyEndStop).ThenBy(stop => stop.Order).ToList();

    private static bool RequiresCustomerOrder(TourStopRecord stop) =>
        !IsCompanyEndStop(stop) && !IsManualStop(stop);

    private static bool IsDispatchableStop(TourStopRecord stop) =>
        !IsCompanyStartStop(stop) &&
        !string.Equals(stop.StopKind, "pause", StringComparison.OrdinalIgnoreCase);

    private static bool IsManualStop(TourStopRecord stop) =>
        string.Equals(stop.StopKind?.Trim(), "manual", StringComparison.OrdinalIgnoreCase) ||
        (stop.Id ?? string.Empty).Trim().StartsWith("manual:", StringComparison.OrdinalIgnoreCase);

    private static bool IsCompanyStartStop(TourStopRecord stop) =>
        string.Equals(stop.Id, "__company_start__", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(stop.Id, TourStopIdentity.CompanyStartStopId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(stop.Auftragsnummer, TourStopIdentity.CompanyStartOrderNumber, StringComparison.OrdinalIgnoreCase);

    private static bool IsCompanyEndStop(TourStopRecord stop) =>
        string.Equals(stop.Id, "__company_end__", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(stop.Id, TourStopIdentity.CompanyEndStopId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(stop.Auftragsnummer, TourStopIdentity.CompanyEndOrderNumber, StringComparison.OrdinalIgnoreCase);

    private static DateOnly ParseTourDate(string tourDate)
    {
        if (DateOnly.TryParse(tourDate, CultureInfo.GetCultureInfo("de-CH"), DateTimeStyles.None, out var result)) return result;
        if (DateOnly.TryParse(tourDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out result)) return result;
        throw new InvalidOperationException("Das Tourdatum ist ungültig. Der WEBFLEET-Versand kann nicht auf bestehende Aufträge geprüft werden.");
    }

    private static (DateTimeOffset? PlannedArrival, int? ArrivalToleranceMinutes) BuildWebfleetArrivalWindow(TourRecord tour, TourStopRecord stop)
    {
        if (stop.ArrivalWindowStart.HasValue && stop.ArrivalWindowEnd.HasValue && stop.CalculatedArrival.HasValue)
            return (RoundWebfleetArrival(new DateTimeOffset(stop.CalculatedArrival.Value)),
                (int)(stop.ArrivalWindowEnd.Value - stop.ArrivalWindowStart.Value).TotalMinutes);
        if (TryParseTourTime(stop.PlannedArrivalOptimistic, out var optimistic) &&
            TryParseTourTime(stop.PlannedArrivalPessimistic, out var pessimistic))
        {
            var realistic = TryParseTourTime(stop.PlannedArrival, out var parsedRealistic) ? parsedRealistic : optimistic;
            var date = ParseTourDate(tour.Date);
            var range = TourArrivalDisplayFormatter.BuildDisplayedArrivalRange(
                date.ToDateTime(optimistic),
                date.ToDateTime(realistic),
                date.ToDateTime(pessimistic));
            var tolerance = (int)(range.Pessimistic - range.Optimistic).TotalMinutes;
            return (RoundWebfleetArrival(new DateTimeOffset(date.ToDateTime(realistic))), tolerance);
        }

        var plannedArrival = ParseArrival(tour, stop);
        return (plannedArrival.HasValue ? RoundWebfleetArrival(plannedArrival.Value) : null, plannedArrival.HasValue ? 0 : null);
    }

    private static DateTimeOffset RoundWebfleetArrival(DateTimeOffset arrival)
    {
        var rounded = new DateTimeOffset(arrival.Year, arrival.Month, arrival.Day,
            arrival.Hour, arrival.Minute / 15 * 15, 0, arrival.Offset);
        // The agreed minute-based rule rounds up from minute 7 (e.g. 09:22 -> 09:30).
        return arrival.Minute % 15 >= 7 ? rounded.AddMinutes(15) : rounded;
    }

    private static DateOnly ResolveDispatchDate(TourRecord tour, DateTimeOffset? roundedArrival) =>
        roundedArrival.HasValue ? DateOnly.FromDateTime(roundedArrival.Value.DateTime) : ParseTourDate(tour.Date);

    private static IEnumerable<DateOnly> ResolveSynchronizationDates(TourRecord tour, IEnumerable<DateOnly> desiredDates, WebfleetDispatchRecord dispatch) =>
        desiredDates.Concat(dispatch.Stops.Where(stop => stop.ScheduledDate.HasValue).Select(stop => stop.ScheduledDate!.Value))
            .Append(ParseTourDate(tour.Date)).Distinct();

    private static bool TryParseTourTime(string? value, out TimeOnly time) =>
        TimeOnly.TryParse(value, CultureInfo.GetCultureInfo("de-CH"), DateTimeStyles.None, out time) ||
        TimeOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private static DateTimeOffset? ParseArrival(TourRecord tour, TourStopRecord stop)
    {
        if (string.IsNullOrWhiteSpace(stop.PlannedArrival)) return null;
        if (!TryParseTourTime(stop.PlannedArrival, out var time)) return null;
        var result = ParseTourDate(tour.Date).ToDateTime(time);
        return new DateTimeOffset(result);
    }
}

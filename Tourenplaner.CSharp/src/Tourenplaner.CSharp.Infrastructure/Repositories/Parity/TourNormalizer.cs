using System.Globalization;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.Infrastructure.Repositories.Parity;

internal static class TourNormalizer
{
    private static readonly string[] AcceptedFormats =
    [
        "yyyy-MM-dd",
        "dd-MM-yyyy",
        "dd.MM.yyyy",
        "dd/MM/yyyy"
    ];

    public static TourRecord NormalizeTour(TourRecord source)
    {
        source.Stops = source.Stops
            .Where(x => x is not null)
            .Select((stop, index) => NormalizeStop(stop, index + 1))
            .ToList();

        source.Date = NormalizeDateString(source.Date);
        source.Name = (source.Name ?? string.Empty).Trim();
        source.FullReason = (source.FullReason ?? string.Empty).Trim();
        source.FullNote = (source.FullNote ?? string.Empty).Trim();
        source.AddressReviewOrderIds = (source.AddressReviewOrderIds ?? [])
            .Select(id => (id ?? string.Empty).Trim()).Where(id => id.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        source.AddressReviewRoutingError = (source.AddressReviewRoutingError ?? string.Empty).Trim();
        source.StartTime = string.IsNullOrWhiteSpace(source.StartTime) ? "08:00" : source.StartTime.Trim();
        source.RouteMode = string.IsNullOrWhiteSpace(source.RouteMode) ? "car" : source.RouteMode.Trim();
        source.VehicleId = string.IsNullOrWhiteSpace(source.VehicleId) ? null : source.VehicleId.Trim();
        source.TrailerId = string.IsNullOrWhiteSpace(source.TrailerId) ? null : source.TrailerId.Trim();
        source.SecondaryVehicleId = string.IsNullOrWhiteSpace(source.SecondaryVehicleId) ? null : source.SecondaryVehicleId.Trim();
        source.SecondaryTrailerId = string.IsNullOrWhiteSpace(source.SecondaryTrailerId) ? null : source.SecondaryTrailerId.Trim();
        source.AdditionalVehicles = (source.AdditionalVehicles ?? [])
            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.VehicleId))
            .Select(x => new TourVehicleAssignment(x.VehicleId.Trim(), string.IsNullOrWhiteSpace(x.TrailerId) ? null : x.TrailerId.Trim()))
            .ToList();
        source.LoadPlanSourceSignature = (source.LoadPlanSourceSignature ?? string.Empty).Trim();
        source.EmployeeIds = source.EmployeeIds
            .Select(x => (x ?? string.Empty).Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .ToList();
        source.LoadPlanPlacements = (source.LoadPlanPlacements ?? [])
            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.ProductId) && !string.IsNullOrWhiteSpace(x.LoadingAreaId))
            .Select(x => new TourLoadPlanPlacement
            {
                ProductId = x.ProductId.Trim(),
                LoadingAreaId = x.LoadingAreaId.Trim(),
                Xcm = Math.Max(0, x.Xcm),
                Ycm = Math.Max(0, x.Ycm),
                IsRotated = x.IsRotated
            })
            .GroupBy(x => x.ProductId, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Last())
            .ToList();
        source.LoadPlanPackages = (source.LoadPlanPackages ?? [])
            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Id) &&
                        !string.IsNullOrWhiteSpace(x.OrderId) && x.WidthMm > 0 && x.DepthMm > 0 && x.HeightMm >= 0)
            .Select(x => new TourLoadPlanPackage
            {
                Id = x.Id.Trim(),
                OrderId = x.OrderId.Trim(),
                Name = string.IsNullOrWhiteSpace(x.Name) ? "Packstück" : x.Name.Trim(),
                PackageType = (x.PackageType ?? string.Empty).Trim(),
                WidthMm = x.WidthMm,
                DepthMm = x.DepthMm,
                HeightMm = x.HeightMm,
                WeightKg = x.WeightKg,
                ProductIds = (x.ProductIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            })
            .Where(x => x.ProductIds.Count > 0)
            .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Last())
            .ToList();

        source.TravelTimeCache = source.TravelTimeCache
            .Where(x => !string.IsNullOrWhiteSpace(x.Key))
            .ToDictionary(x => x.Key.Trim(), x => x.Value);
        source.TravelTimeProfileCache = (source.TravelTimeProfileCache ?? new Dictionary<string, TourTravelTimeProfile>())
            .Where(x => !string.IsNullOrWhiteSpace(x.Key))
            .ToDictionary(
                x => x.Key.Trim(),
                x => new TourTravelTimeProfile
                {
                    OptimisticMinutes = Math.Max(0, x.Value?.OptimisticMinutes ?? 0),
                    RealisticMinutes = Math.Max(0, x.Value?.RealisticMinutes ?? x.Value?.OptimisticMinutes ?? 0),
                    PessimisticMinutes = Math.Max(0, x.Value?.PessimisticMinutes ?? x.Value?.RealisticMinutes ?? x.Value?.OptimisticMinutes ?? 0),
                    DistanceKm = x.Value?.DistanceKm
                });
        source.RouteGeometryPoints = (source.RouteGeometryPoints ?? [])
            .Where(point => point.Latitude is >= -90 and <= 90 && point.Longitude is >= -180 and <= 180)
            .Select(point => new GeoPoint(point.Latitude, point.Longitude))
            .ToList();

        return source;
    }

    public static TourStopRecord NormalizeStop(TourStopRecord source, int order)
    {
        source.Id = string.IsNullOrWhiteSpace(source.Id)
            ? StopIdFromLegacy(source)
            : source.Id.Trim();
        source.Name = (source.Name ?? string.Empty).Trim();
        source.Address = (source.Address ?? string.Empty).Trim();
        source.Order = source.Order > 0 ? source.Order : order;
        source.Lng ??= source.Lon;
        source.Lon ??= source.Lng;
        source.TimeWindowStart = (source.TimeWindowStart ?? string.Empty).Trim();
        source.TimeWindowEnd = (source.TimeWindowEnd ?? string.Empty).Trim();
        source.PlannedArrivalOptimistic = (source.PlannedArrivalOptimistic ?? string.Empty).Trim();
        source.PlannedArrival = (source.PlannedArrival ?? string.Empty).Trim();
        source.PlannedArrivalPessimistic = (source.PlannedArrivalPessimistic ?? string.Empty).Trim();
        source.PlannedDeparture = (source.PlannedDeparture ?? string.Empty).Trim();
        source.ScheduleConflictText = (source.ScheduleConflictText ?? string.Empty).Trim();
        source.Gewicht = (source.Gewicht ?? string.Empty).Trim();
        source.EmployeeInfoText = (source.EmployeeInfoText ?? string.Empty).Trim();

        if (source.ServiceMinutes < 0)
        {
            source.ServiceMinutes = 0;
        }

        if (source.WaitMinutes < 0)
        {
            source.WaitMinutes = 0;
        }

        return source;
    }

    public static string NormalizeDateString(string? value)
    {
        var parsed = ParseDate(value);
        return parsed?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static DateTime? ParseDate(string? value)
    {
        var raw = (value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        foreach (var format in AcceptedFormats)
        {
            if (DateTime.TryParseExact(raw, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                return parsed.Date;
            }
        }

        return null;
    }

    private static string StopIdFromLegacy(TourStopRecord stop)
    {
        if (!string.IsNullOrWhiteSpace(stop.Auftragsnummer))
        {
            return $"auftrag:{stop.Auftragsnummer.Trim()}";
        }

        if (stop.Lat.HasValue && stop.Lng.HasValue)
        {
            return $"coord:{Math.Round(stop.Lat.Value, 6)}:{Math.Round(stop.Lng.Value, 6)}";
        }

        return Guid.NewGuid().ToString();
    }
}

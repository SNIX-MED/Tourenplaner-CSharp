namespace Tourenplaner.CSharp.Domain.Models;

public sealed class TourRecord
{
    public int Id { get; set; }
    public string Date { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<TourStopRecord> Stops { get; set; } = new();
    public List<string> EmployeeIds { get; set; } = new();
    public List<TourAdditionalMaterial> AdditionalMaterials { get; set; } = new();
    public string StartTime { get; set; } = "08:00";
    public int ScheduleVersion { get; set; }
    public DateTimeOffset? ScheduleCalculatedAtUtc { get; set; }
    public List<int> ScheduleTrafficBufferPercentages { get; set; } = new();
    public string RouteMode { get; set; } = "car";
    public string? VehicleId { get; set; }
    public string? TrailerId { get; set; }
    public string? SecondaryVehicleId { get; set; }
    public string? SecondaryTrailerId { get; set; }
    public List<TourVehicleAssignment> AdditionalVehicles { get; set; } = [];

    public IEnumerable<string> GetVehicleIds() => new[] { VehicleId, SecondaryVehicleId }
        .Concat(AdditionalVehicles.Select(x => x.VehicleId)).OfType<string>().Where(x => !string.IsNullOrWhiteSpace(x));

    public IEnumerable<string> GetTrailerIds() => new[] { TrailerId, SecondaryTrailerId }
        .Concat(AdditionalVehicles.Select(x => x.TrailerId)).OfType<string>().Where(x => !string.IsNullOrWhiteSpace(x));
    public bool IsArchived { get; set; }
    public bool IsFull { get; set; }
    public bool IsManuallyFixed { get; set; }
    public string FullReason { get; set; } = string.Empty;
    public string FullNote { get; set; } = string.Empty;
    public List<string> AddressReviewOrderIds { get; set; } = new();
    public string AddressReviewRoutingError { get; set; } = string.Empty;
    public Dictionary<string, int> TravelTimeCache { get; set; } = new();
    public Dictionary<string, TourTravelTimeProfile> TravelTimeProfileCache { get; set; } = new();
    public List<GeoPoint> RouteGeometryPoints { get; set; } = new();
    public string RouteGeometrySignature { get; set; } = string.Empty;
    public string? ConcurrencyToken { get; set; }
    public WebfleetDispatchRecord WebfleetDispatch { get; set; } = new();
    public List<TourLoadPlanPlacement> LoadPlanPlacements { get; set; } = new();
    public List<TourLoadPlanPackage> LoadPlanPackages { get; set; } = new();
    public string LoadPlanSourceSignature { get; set; } = string.Empty;
    public DateTimeOffset? LoadPlanSavedAtUtc { get; set; }
}

public sealed class TourLoadPlanPackage
{
    public string Id { get; set; } = string.Empty;
    public string OrderId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string PackageType { get; set; } = string.Empty;
    public int WidthMm { get; set; }
    public int DepthMm { get; set; }
    public int HeightMm { get; set; }
    public List<string> ProductIds { get; set; } = new();
    public double? WeightKg { get; set; }
}

public sealed class TourLoadPlanPlacement
{
    public string ProductId { get; set; } = string.Empty;
    public string LoadingAreaId { get; set; } = string.Empty;
    public double Xcm { get; set; }
    public double Ycm { get; set; }
    public bool IsRotated { get; set; }
}

public sealed class TourAdditionalMaterial
{
    public string GroupId { get; set; } = string.Empty;
    public string GroupName { get; set; } = string.Empty;
    public double WeightKg { get; set; }
    public bool RequiresLoadingSpace { get; set; }
    public int WidthMm { get; set; }
    public int DepthMm { get; set; }
    public int HeightMm { get; set; }
    public List<AdditionalMaterialItem> Items { get; set; } = new();
}

public sealed class TourTravelTimeProfile
{
    public int OptimisticMinutes { get; set; }
    public int RealisticMinutes { get; set; }
    public int PessimisticMinutes { get; set; }
    public double? DistanceKm { get; set; }
}

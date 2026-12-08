using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.ViewModels.Commands;
using Tourenplaner.CSharp.Domain.Models;
using Tourenplaner.CSharp.Infrastructure.Repositories.Parity;

namespace Tourenplaner.CSharp.App.ViewModels.Sections;

public sealed class VehiclesSectionViewModel : SectionViewModelBase
{
    private readonly IVehicleDataStore _repository;
    private readonly ITourRecordStore _tourRepository;
    private readonly AppDataSyncService _dataSyncService;
    private readonly List<Vehicle> _vehicles = new();
    private string? _concurrencyToken;
    private readonly List<TrailerRecord> _trailers = new();
    private readonly List<VehicleCombinationRecord> _combinations = new();
    private readonly Guid _instanceId = Guid.NewGuid();
    private FleetDisplayMode _displayMode = FleetDisplayMode.Vehicles;
    private string _statusText = "Lade Fahrzeuge...";
    private string _modeCountText = string.Empty;

    public VehiclesSectionViewModel(IVehicleDataStore repository, ITourRecordStore tourRepository, AppDataSyncService dataSyncService)
        : base("Fahrzeugverwaltung", "Zugfahrzeuge, Anhänger und Ausfälle verwalten.")
    {
        _repository = repository;
        _tourRepository = tourRepository;
        _dataSyncService = dataSyncService;

        RefreshCommand = new AsyncCommand(RefreshAsync);
        ShowVehiclesCommand = new DelegateCommand(() => SetDisplayMode(FleetDisplayMode.Vehicles));
        ShowTrailersCommand = new DelegateCommand(() => SetDisplayMode(FleetDisplayMode.Trailers));
        ShowCombinationsCommand = new DelegateCommand(() => SetDisplayMode(FleetDisplayMode.Combinations));
        RequestAddEntryCommand = new DelegateCommand(() => AddEntryRequested?.Invoke(this, EventArgs.Empty));
        _dataSyncService.DataChanged += OnDataChanged;

        _ = RefreshAsync();
    }

    public ObservableCollection<FleetEntryCardItem> Entries { get; } = new();

    public ICommand RefreshCommand { get; }

    public ICommand ShowVehiclesCommand { get; }

    public ICommand ShowTrailersCommand { get; }

    public ICommand ShowCombinationsCommand { get; }

    public ICommand RequestAddEntryCommand { get; }

    public event EventHandler? AddEntryRequested;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string ModeCountText
    {
        get => _modeCountText;
        private set => SetProperty(ref _modeCountText, value);
    }

    public bool IsVehicleMode => _displayMode == FleetDisplayMode.Vehicles;

    public bool IsTrailerMode => _displayMode == FleetDisplayMode.Trailers;

    public bool IsCombinationMode => _displayMode == FleetDisplayMode.Combinations;

    public string AddButtonText => _displayMode switch
    {
        FleetDisplayMode.Vehicles => "+ Fahrzeug",
        FleetDisplayMode.Trailers => "+ Anhänger",
        FleetDisplayMode.Combinations => "+ Fahrzeugkombination",
        _ => "+ Eintrag"
    };

    public VehicleEditorSeed CreateSeedForCreate()
    {
        var isTrailer = IsTrailerMode;
        return new VehicleEditorSeed(
            Id: null,
            IsTrailer: isTrailer,
            Type: isTrailer ? "trailer" : "truck",
            Name: string.Empty,
            LicensePlate: string.Empty,
            GrossWeightKg: 0,
            MaxPayloadKg: 0,
            MaxTrailerLoadKg: 0,
            VolumeM3: 0,
            ExternalLengthCm: 0,
            ExternalWidthCm: 0,
            ExternalHeightCm: 0,
            LengthCm: 0,
            WidthCm: 0,
            HeightCm: 0,
            Notes: string.Empty,
            RegisterOutage: false,
            OutageStartDate: string.Empty,
            OutageEndDate: string.Empty);
    }

    public VehicleEditorSeed CreateSeedForEdit(FleetEntryCardItem entry)
    {
        var sourceVehicle = _vehicles.FirstOrDefault(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        var sourceTrailer = _trailers.FirstOrDefault(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        var editablePeriod = GetEditablePeriod((entry.IsTrailer ? sourceTrailer?.UnavailabilityPeriods : sourceVehicle?.UnavailabilityPeriods) ?? []);
        return new VehicleEditorSeed(
            Id: entry.Id,
            IsTrailer: entry.IsTrailer,
            Type: entry.Type,
            Name: entry.Name,
            LicensePlate: entry.LicensePlate,
            GrossWeightKg: entry.GrossWeightKg,
            MaxPayloadKg: entry.MaxPayloadKg,
            MaxTrailerLoadKg: entry.MaxTrailerLoadKg,
            VolumeM3: entry.VolumeM3,
            ExternalLengthCm: entry.ExternalLengthCm,
            ExternalWidthCm: entry.ExternalWidthCm,
            ExternalHeightCm: entry.ExternalHeightCm,
            LengthCm: entry.LengthCm,
            WidthCm: entry.WidthCm,
            HeightCm: entry.HeightCm,
            Notes: entry.Notes,
            RegisterOutage: editablePeriod is not null,
            OutageStartDate: editablePeriod?.StartDate.ToString("dd.MM.yyyy") ?? string.Empty,
            OutageEndDate: editablePeriod?.EndDate.ToString("dd.MM.yyyy") ?? string.Empty,
            UnavailabilityPeriods: (entry.IsTrailer ? sourceTrailer?.UnavailabilityPeriods : sourceVehicle?.UnavailabilityPeriods) ?? [],
            WebfleetObjectUid: sourceVehicle?.WebfleetObjectUid ?? string.Empty,
            WebfleetObjectNumber: sourceVehicle?.WebfleetObjectNumber ?? string.Empty);
    }

    public VehicleCombinationEditorSeed CreateCombinationSeedForCreate()
    {
        return new VehicleCombinationEditorSeed(
            Id: null,
            VehicleId: string.Empty,
            TrailerId: string.Empty,
            VehiclePayloadKg: 0,
            TrailerLoadKg: 0,
            Notes: string.Empty,
            Active: true);
    }

    public VehicleCombinationEditorSeed CreateCombinationSeedForEdit(FleetEntryCardItem entry)
    {
        return new VehicleCombinationEditorSeed(
            Id: entry.Id,
            VehicleId: entry.VehicleId,
            TrailerId: entry.TrailerId,
            VehiclePayloadKg: entry.CombinationVehiclePayloadKg,
            TrailerLoadKg: entry.CombinationTrailerLoadKg,
            Notes: entry.Notes,
            Active: entry.Active);
    }

    public IReadOnlyList<VehicleCombinationOption> BuildCombinationOptions()
    {
        return _vehicles
            .Where(x => x.Active && !x.IsDeleted)
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new VehicleCombinationOption(x.Id, BuildVehicleLabel(x)))
            .ToList();
    }

    public IReadOnlyList<VehicleCombinationOption> BuildTrailerOptions()
    {
        return _trailers
            .Where(x => x.Active && !x.IsDeleted)
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new VehicleCombinationOption(x.Id, BuildTrailerLabel(x)))
            .ToList();
    }

    public async Task<string?> ApplyEditorResultAsync(VehicleEditorResult result)
    {
        var id = string.IsNullOrWhiteSpace(result.Id) ? Guid.NewGuid().ToString() : result.Id.Trim();
        ValidateVehicleResult(result, id);

        string? warning = null;

        var existingVehicle = _vehicles.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        var existingTrailer = _trailers.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existingVehicle?.IsDeleted == true || existingTrailer?.IsDeleted == true)
        {
            throw new InvalidOperationException("Dieser Eintrag wurde inzwischen gelöscht. Bitte die Fahrzeugliste aktualisieren.");
        }

        _vehicles.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        _trailers.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));

        var loadingArea = BuildDimensions(result.LengthCm, result.WidthCm, result.HeightCm);
        var externalDimensions = BuildDimensions(result.ExternalLengthCm, result.ExternalWidthCm, result.ExternalHeightCm);
        if (result.IsTrailer)
        {
            var periods = (result.UnavailabilityPeriods ?? []).Select(ClonePeriod).ToList();
            if (result.RegisterOutage && periods.Count == 0)
            {
                AppendOutagePeriod(periods, result.OutageStartDate, result.OutageEndDate);
                warning = await BuildOutageAssignmentWarningAsync(
                    id,
                    result.Name,
                    result.OutageStartDate,
                    result.OutageEndDate,
                    isTrailer: true);
            }
            if (periods.Count > 0)
            {
                warning = await BuildOutageWarningsAsync(id, result.Name, periods, isTrailer: true);
            }

            _trailers.Add(new TrailerRecord
            {
                Id = id,
                Name = result.Name.Trim(),
                LicensePlate = result.LicensePlate.Trim(),
                GrossWeightKg = Math.Max(0, result.GrossWeightKg),
                MaxPayloadKg = Math.Max(0, result.MaxPayloadKg),
                VolumeM3 = Math.Max(0, result.VolumeM3),
                ExternalDimensions = externalDimensions,
                LoadingArea = loadingArea,
                Active = existingTrailer?.Active ?? true,
                Notes = result.Notes.Trim(),
                UnavailabilityPeriods = periods
            });
            _displayMode = FleetDisplayMode.Trailers;
        }
        else
        {
            var periods = (result.UnavailabilityPeriods ?? []).Select(ClonePeriod).ToList();
            if (result.RegisterOutage && periods.Count == 0)
            {
                AppendOutagePeriod(periods, result.OutageStartDate, result.OutageEndDate);
                warning = await BuildOutageAssignmentWarningAsync(
                    id,
                    result.Name,
                    result.OutageStartDate,
                    result.OutageEndDate,
                    isTrailer: false);
            }
            if (periods.Count > 0)
            {
                warning = await BuildOutageWarningsAsync(id, result.Name, periods, isTrailer: false);
            }

            _vehicles.Add(new Vehicle
            {
                Id = id,
                Type = NormalizeVehicleType(result.Type),
                Name = result.Name.Trim(),
                LicensePlate = result.LicensePlate.Trim(),
                WebfleetObjectUid = result.WebfleetObjectUid.Trim(),
                WebfleetObjectNumber = result.WebfleetObjectNumber.Trim(),
                GrossWeightKg = Math.Max(0, result.GrossWeightKg),
                MaxPayloadKg = Math.Max(0, result.MaxPayloadKg),
                MaxTrailerLoadKg = Math.Max(0, result.MaxTrailerLoadKg),
                VolumeM3 = Math.Max(0, result.VolumeM3),
                ExternalDimensions = externalDimensions,
                LoadingArea = loadingArea,
                Active = existingVehicle?.Active ?? true,
                Notes = result.Notes.Trim(),
                UnavailabilityPeriods = periods
            });
            _displayMode = FleetDisplayMode.Vehicles;
        }

        await SaveCurrentStateAsync();
        return warning;
    }

    internal async Task<string?> UpdateOutageAsync(CalendarResourceAbsence absence, ResourceUnavailabilityPeriod replacement)
    {
        await RefreshAsync();
        var isTrailer = absence.Kind == CalendarResourceKind.Trailer;
        var resources = isTrailer
            ? _trailers.Where(item => !item.IsDeleted).Select(item => (item.Id, item.Name, item.UnavailabilityPeriods))
            : _vehicles.Where(item => !item.IsDeleted).Select(item => (item.Id, item.Name, item.UnavailabilityPeriods));
        var resource = resources.FirstOrDefault(item =>
            string.Equals(item.Id, absence.ResourceId, StringComparison.OrdinalIgnoreCase));
        if (resource.UnavailabilityPeriods is null)
            throw new InvalidOperationException("Dieses Fahrzeug oder dieser Anhänger ist nicht mehr vorhanden.");

        absence.ReplacePeriod(resource.UnavailabilityPeriods, replacement);
        await SaveCurrentStateAsync();
        return await BuildOutageWarningsAsync(resource.Id, resource.Name, [replacement], isTrailer);
    }

    public async Task ApplyCombinationEditorResultAsync(VehicleCombinationEditorResult result)
    {
        var vehicleId = (result.VehicleId ?? string.Empty).Trim();
        var trailerId = (result.TrailerId ?? string.Empty).Trim();
        if (!_vehicles.Any(x => !x.IsDeleted && string.Equals(x.Id, vehicleId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Das gewählte Zugfahrzeug existiert nicht mehr.");
        }

        if (!_trailers.Any(x => !x.IsDeleted && string.Equals(x.Id, trailerId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Der gewählte Anhänger existiert nicht mehr.");
        }

        var id = string.IsNullOrWhiteSpace(result.Id) ? Guid.NewGuid().ToString() : result.Id.Trim();
        if (_combinations.Any(x => x.IsDeleted && string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Diese Fahrzeugkombination wurde inzwischen gelöscht. Bitte die Fahrzeugliste aktualisieren.");
        }
        ValidateCombinationResult(result, id);
        _combinations.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        _combinations.Add(new VehicleCombinationRecord
        {
            Id = id,
            VehicleId = vehicleId,
            TrailerId = trailerId,
            VehiclePayloadKg = Math.Max(0, result.VehiclePayloadKg),
            TrailerLoadKg = Math.Max(0, result.TrailerLoadKg),
            Notes = (result.Notes ?? string.Empty).Trim(),
            Active = result.Active
        });

        _displayMode = FleetDisplayMode.Combinations;
        await SaveCurrentStateAsync();
    }

    private void ValidateVehicleResult(VehicleEditorResult result, string id)
    {
        var name = (result.Name ?? string.Empty).Trim();
        var plateKey = NormalizeLicensePlateKey(result.LicensePlate);

        if (result.IsTrailer)
        {
            if (_trailers.Any(x => !x.IsDeleted &&
                    !string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Es existiert bereits ein Anhänger mit diesem Namen.");
            }

            if (!string.IsNullOrWhiteSpace(plateKey) &&
                _trailers.Any(x => !x.IsDeleted &&
                    !string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(NormalizeLicensePlateKey(x.LicensePlate), plateKey, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Es existiert bereits ein Anhänger mit diesem Kennzeichen.");
            }

            return;
        }

        if (_vehicles.Any(x => !x.IsDeleted &&
                !string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Es existiert bereits ein Zugfahrzeug mit diesem Namen.");
        }

        if (!string.IsNullOrWhiteSpace(plateKey) &&
            _vehicles.Any(x => !x.IsDeleted &&
                !string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(NormalizeLicensePlateKey(x.LicensePlate), plateKey, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Es existiert bereits ein Zugfahrzeug mit diesem Kennzeichen.");
        }
    }

    private void ValidateCombinationResult(VehicleCombinationEditorResult result, string id)
    {
        var vehicleId = (result.VehicleId ?? string.Empty).Trim();
        var trailerId = (result.TrailerId ?? string.Empty).Trim();

        if (_combinations.Any(x => !x.IsDeleted &&
                !string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.VehicleId, vehicleId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.TrailerId, trailerId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Diese Fahrzeugkombination ist bereits vorhanden.");
        }
    }

    private static string NormalizeLicensePlateKey(string? value)
    {
        return (value ?? string.Empty).Replace(" ", string.Empty).Trim().ToUpperInvariant();
    }

    public async Task<string?> DeleteEntryAsync(FleetEntryCardItem entry)
    {
        var retainHistory = false;
        if (!entry.IsCombination)
        {
            var tours = await _tourRepository.LoadAsync();
            var referencedTours = tours
                .Where(tour => entry.IsTrailer
                    ? string.Equals(tour.TrailerId, entry.Id, StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(tour.SecondaryTrailerId, entry.Id, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(tour.VehicleId, entry.Id, StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(tour.SecondaryVehicleId, entry.Id, StringComparison.OrdinalIgnoreCase))
                .OrderBy(tour => ResourceAvailabilityService.ParseDate(tour.Date))
                .ThenBy(tour => tour.StartTime, StringComparer.OrdinalIgnoreCase)
                .ToList();
            retainHistory = referencedTours.Count > 0;
            var blockingTours = referencedTours.Where(tour => ResourceAvailabilityService.BlocksResourceDeletion(tour, DateOnly.FromDateTime(DateTime.Today))).ToList();
            if (blockingTours.Count > 0)
            {
                return BuildDeletionBlockedMessage(entry.IsTrailer ? "Anhänger" : "Fahrzeug", entry.Name, blockingTours);
            }
        }

        var payload = JsonSerializer.Deserialize<VehicleDataRecord>(JsonSerializer.Serialize(new VehicleDataRecord
        {
            ConcurrencyToken = _concurrencyToken,
            Vehicles = _vehicles,
            Trailers = _trailers,
            VehicleCombinations = _combinations
        }))!;

        if (entry.IsCombination)
        {
            payload.VehicleCombinations.RemoveAll(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        }
        else if (retainHistory)
        {
            if (entry.IsTrailer)
            {
                var trailer = payload.Trailers.Single(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
                trailer.IsDeleted = true;
                trailer.Active = false;
            }
            else
            {
                var vehicle = payload.Vehicles.Single(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
                vehicle.IsDeleted = true;
                vehicle.Active = false;
            }
            foreach (var combination in payload.VehicleCombinations.Where(x => entry.IsTrailer
                         ? string.Equals(x.TrailerId, entry.Id, StringComparison.OrdinalIgnoreCase)
                         : string.Equals(x.VehicleId, entry.Id, StringComparison.OrdinalIgnoreCase)))
            {
                combination.IsDeleted = true;
                combination.Active = false;
            }
        }
        else if (entry.IsTrailer)
        {
            payload.Trailers.RemoveAll(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            payload.Vehicles.RemoveAll(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            payload.VehicleCombinations.RemoveAll(x => string.Equals(x.VehicleId, entry.Id, StringComparison.OrdinalIgnoreCase));
        }

        if (entry.IsTrailer && !retainHistory)
        {
            payload.VehicleCombinations.RemoveAll(x => string.Equals(x.TrailerId, entry.Id, StringComparison.OrdinalIgnoreCase));
        }

        await _repository.SaveAsync(payload);
        _dataSyncService.PublishVehicles(_instanceId);
        await RefreshAsync();
        return null;
    }

    private static string BuildDeletionBlockedMessage(string resourceLabel, string resourceName, IReadOnlyList<TourRecord> tours)
    {
        var lines = tours.Take(6).Select(tour => $"{tour.Date} {tour.StartTime} – {tour.Name}").ToList();
        if (tours.Count > lines.Count)
        {
            lines.Add($"… und {tours.Count - lines.Count} weitere Tour(en).");
        }

        return $"{resourceLabel} \"{resourceName}\" kann nicht gelöscht werden, weil noch Touren darauf verweisen:{Environment.NewLine}{string.Join(Environment.NewLine, lines)}";
    }

    public async Task RefreshAsync()
    {
        var payload = await _repository.LoadAsync();
        _concurrencyToken = payload.ConcurrencyToken;
        _vehicles.Clear();
        _vehicles.AddRange(payload.Vehicles);
        _trailers.Clear();
        _trailers.AddRange(payload.Trailers);
        _combinations.Clear();
        _combinations.AddRange(payload.VehicleCombinations);
        RebuildEntries();
        RaiseCommandStates();
    }

    private async Task SaveCurrentStateAsync()
    {
        await _repository.SaveAsync(new VehicleDataRecord
        {
            ConcurrencyToken = _concurrencyToken,
            Vehicles = _vehicles.ToList(),
            Trailers = _trailers.ToList(),
            VehicleCombinations = _combinations.ToList()
        });
        _dataSyncService.PublishVehicles(_instanceId);
        await RefreshAsync();
    }

    private void OnDataChanged(object? sender, AppDataChangedEventArgs args)
    {
        if (args.SourceId == _instanceId || !args.Kinds.HasFlag(AppDataKind.Vehicles))
        {
            return;
        }

        _ = RefreshAsync();
    }

    private void SetDisplayMode(FleetDisplayMode mode)
    {
        if (_displayMode == mode)
        {
            return;
        }

        _displayMode = mode;
        OnPropertyChanged(nameof(IsVehicleMode));
        OnPropertyChanged(nameof(IsTrailerMode));
        OnPropertyChanged(nameof(IsCombinationMode));
        RebuildEntries();
        RaiseCommandStates();
    }

    private void RebuildEntries()
    {
        Entries.Clear();

        var vehiclesById = _vehicles.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var trailersById = _trailers.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);

        var today = DateOnly.FromDateTime(DateTime.Today);
        if (_displayMode == FleetDisplayMode.Vehicles)
        {
            foreach (var vehicle in _vehicles.Where(x => !x.IsDeleted)
                         .OrderByDescending(x => x.Active)
                         .ThenByDescending(x => ResourceAvailabilityService.IsUnavailableOnDate(x.UnavailabilityPeriods, today))
                         .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                var isUnavailableToday = ResourceAvailabilityService.IsUnavailableOnDate(vehicle.UnavailabilityPeriods, today);
                Entries.Add(new FleetEntryCardItem
                {
                    Id = vehicle.Id,
                    IsTrailer = false,
                    IsCombination = false,
                    Type = NormalizeVehicleType(vehicle.Type),
                    Name = vehicle.Name,
                    LicensePlate = vehicle.LicensePlate,
                    GrossWeightKg = vehicle.GrossWeightKg,
                    MaxPayloadKg = vehicle.MaxPayloadKg,
                    MaxTrailerLoadKg = vehicle.MaxTrailerLoadKg,
                    VolumeM3 = vehicle.VolumeM3,
                    ExternalLengthCm = vehicle.ExternalDimensions?.LengthCm ?? 0,
                    ExternalWidthCm = vehicle.ExternalDimensions?.WidthCm ?? 0,
                    ExternalHeightCm = vehicle.ExternalDimensions?.HeightCm ?? 0,
                    LengthCm = vehicle.LoadingArea?.LengthCm ?? 0,
                    WidthCm = vehicle.LoadingArea?.WidthCm ?? 0,
                    HeightCm = vehicle.LoadingArea?.HeightCm ?? 0,
                    Notes = vehicle.Notes,
                    Active = vehicle.Active,
                    IsUnavailableToday = isUnavailableToday,
                    NextUnavailabilityText = BuildNextUnavailabilityText(vehicle.UnavailabilityPeriods, today)
                });
            }
        }
        else if (_displayMode == FleetDisplayMode.Trailers)
        {
            foreach (var trailer in _trailers.Where(x => !x.IsDeleted)
                         .OrderByDescending(x => x.Active)
                         .ThenByDescending(x => ResourceAvailabilityService.IsUnavailableOnDate(x.UnavailabilityPeriods, today))
                         .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                var isUnavailableToday = ResourceAvailabilityService.IsUnavailableOnDate(trailer.UnavailabilityPeriods, today);
                Entries.Add(new FleetEntryCardItem
                {
                    Id = trailer.Id,
                    IsTrailer = true,
                    IsCombination = false,
                    Type = "trailer",
                    Name = trailer.Name,
                    LicensePlate = trailer.LicensePlate,
                    GrossWeightKg = trailer.GrossWeightKg,
                    MaxPayloadKg = trailer.MaxPayloadKg,
                    MaxTrailerLoadKg = 0,
                    VolumeM3 = trailer.VolumeM3,
                    ExternalLengthCm = trailer.ExternalDimensions?.LengthCm ?? 0,
                    ExternalWidthCm = trailer.ExternalDimensions?.WidthCm ?? 0,
                    ExternalHeightCm = trailer.ExternalDimensions?.HeightCm ?? 0,
                    LengthCm = trailer.LoadingArea?.LengthCm ?? 0,
                    WidthCm = trailer.LoadingArea?.WidthCm ?? 0,
                    HeightCm = trailer.LoadingArea?.HeightCm ?? 0,
                    Notes = trailer.Notes,
                    Active = trailer.Active,
                    IsUnavailableToday = isUnavailableToday,
                    NextUnavailabilityText = BuildNextUnavailabilityText(trailer.UnavailabilityPeriods, today)
                });
            }
        }
        else
        {
            foreach (var combination in _combinations.Where(x => !x.IsDeleted).OrderBy(x => !x.Active).ThenBy(x => ResolveVehicleName(vehiclesById, x.VehicleId), StringComparer.OrdinalIgnoreCase).ThenBy(x => ResolveTrailerName(trailersById, x.TrailerId), StringComparer.OrdinalIgnoreCase))
            {
                var vehicleName = ResolveVehicleName(vehiclesById, combination.VehicleId);
                var trailerName = ResolveTrailerName(trailersById, combination.TrailerId);
                Entries.Add(new FleetEntryCardItem
                {
                    Id = combination.Id,
                    IsCombination = true,
                    VehicleId = combination.VehicleId,
                    TrailerId = combination.TrailerId,
                    Name = $"{vehicleName} + {trailerName}",
                    VehicleName = vehicleName,
                    TrailerName = trailerName,
                    CombinationVehiclePayloadKg = combination.VehiclePayloadKg,
                    CombinationTrailerLoadKg = combination.TrailerLoadKg,
                    Notes = combination.Notes,
                    Active = combination.Active,
                    IsUnavailableToday = false,
                    NextUnavailabilityText = "Keine Ausfallplanung"
                });
            }
        }

        var unavailableVehicles = _vehicles.Count(x => !x.IsDeleted && ResourceAvailabilityService.IsUnavailableOnDate(x.UnavailabilityPeriods, today));
        var unavailableTrailers = _trailers.Count(x => !x.IsDeleted && ResourceAvailabilityService.IsUnavailableOnDate(x.UnavailabilityPeriods, today));
        StatusText = $"Zugfahrzeuge: {_vehicles.Count(x => !x.IsDeleted)} (heute Ausfall {unavailableVehicles}) | Anhänger: {_trailers.Count(x => !x.IsDeleted)} (heute Ausfall {unavailableTrailers}) | Kombinationen: {_combinations.Count(x => !x.IsDeleted)}";
        ModeCountText = _displayMode switch
        {
            FleetDisplayMode.Vehicles => $"Zugfahrzeuge: {Entries.Count}",
            FleetDisplayMode.Trailers => $"Anhänger: {Entries.Count}",
            FleetDisplayMode.Combinations => $"Fahrzeugkombinationen: {Entries.Count}",
            _ => string.Empty
        };

        OnPropertyChanged(nameof(IsVehicleMode));
        OnPropertyChanged(nameof(IsTrailerMode));
        OnPropertyChanged(nameof(IsCombinationMode));
        OnPropertyChanged(nameof(AddButtonText));
    }

    private static VehicleDimensions? BuildDimensions(int lengthCm, int widthCm, int heightCm)
    {
        lengthCm = Math.Max(0, lengthCm);
        widthCm = Math.Max(0, widthCm);
        heightCm = Math.Max(0, heightCm);
        if (lengthCm == 0 && widthCm == 0 && heightCm == 0)
        {
            return null;
        }

        return new VehicleDimensions
        {
            LengthCm = lengthCm,
            WidthCm = widthCm,
            HeightCm = heightCm
        };
    }

    private static string NormalizeVehicleType(string? value)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "truck" => "truck",
            "van" => "van",
            "car" => "car",
            "other" => "other",
            _ => "truck"
        };
    }

    private static string BuildVehicleLabel(Vehicle vehicle)
    {
        return string.IsNullOrWhiteSpace(vehicle.LicensePlate)
            ? vehicle.Name
            : $"{vehicle.Name} [{vehicle.LicensePlate}]";
    }

    private static string BuildTrailerLabel(TrailerRecord trailer)
    {
        return string.IsNullOrWhiteSpace(trailer.LicensePlate)
            ? trailer.Name
            : $"{trailer.Name} [{trailer.LicensePlate}]";
    }

    private static string ResolveVehicleName(IReadOnlyDictionary<string, Vehicle> vehiclesById, string vehicleId)
    {
        return vehiclesById.TryGetValue(vehicleId, out var vehicle) && !string.IsNullOrWhiteSpace(vehicle.Name)
            ? vehicle.Name
            : vehicleId;
    }

    private static string ResolveTrailerName(IReadOnlyDictionary<string, TrailerRecord> trailersById, string trailerId)
    {
        return trailersById.TryGetValue(trailerId, out var trailer) && !string.IsNullOrWhiteSpace(trailer.Name)
            ? trailer.Name
            : trailerId;
    }

    private void RaiseCommandStates()
    {
        if (ShowVehiclesCommand is DelegateCommand showVehicles)
        {
            showVehicles.RaiseCanExecuteChanged();
        }

        if (ShowTrailersCommand is DelegateCommand showTrailers)
        {
            showTrailers.RaiseCanExecuteChanged();
        }

        if (ShowCombinationsCommand is DelegateCommand showCombinations)
        {
            showCombinations.RaiseCanExecuteChanged();
        }
    }

    private static ResourceUnavailabilityPeriod ClonePeriod(ResourceUnavailabilityPeriod period) => new()
    {
        StartDate = period.StartDate,
        EndDate = period.EndDate,
        StartTime = period.StartTime,
        EndTime = period.EndTime,
        Note = period.Note
    };

    private async Task<string?> BuildOutageWarningsAsync(
        string id,
        string name,
        IEnumerable<ResourceUnavailabilityPeriod> periods,
        bool isTrailer)
    {
        var warnings = new List<string>();
        foreach (var period in periods)
        {
            var warning = await BuildOutageAssignmentWarningAsync(id, name, period.StartDate, period.EndDate, isTrailer);
            if (!string.IsNullOrWhiteSpace(warning)) warnings.Add(warning);
        }
        return warnings.Count == 0 ? null : string.Join(Environment.NewLine + Environment.NewLine, warnings.Distinct());
    }

    private static void AppendOutagePeriod(List<ResourceUnavailabilityPeriod> periods, string? startRaw, string? endRaw)
    {
        var start = ResourceAvailabilityService.ParseDate(startRaw);
        var end = ResourceAvailabilityService.ParseDate(endRaw);
        if (!start.HasValue || !end.HasValue)
        {
            return;
        }

        var from = start.Value <= end.Value ? start.Value : end.Value;
        var to = start.Value <= end.Value ? end.Value : start.Value;
        periods.Add(new ResourceUnavailabilityPeriod
        {
            StartDate = from.ToString("yyyy-MM-dd"),
            EndDate = to.ToString("yyyy-MM-dd")
        });
    }

    private async Task<string?> BuildOutageAssignmentWarningAsync(
        string resourceId,
        string resourceName,
        string? startRaw,
        string? endRaw,
        bool isTrailer)
    {
        var start = ResourceAvailabilityService.ParseDate(startRaw);
        var end = ResourceAvailabilityService.ParseDate(endRaw);
        if (!start.HasValue || !end.HasValue)
        {
            return null;
        }

        var from = start.Value <= end.Value ? start.Value : end.Value;
        var to = start.Value <= end.Value ? end.Value : start.Value;

        var tours = await _tourRepository.LoadAsync();
        var affected = tours
            .Where(t =>
            {
                var date = ResourceAvailabilityService.ParseDate(t.Date);
                if (!date.HasValue || date.Value < from || date.Value > to)
                {
                    return false;
                }

                return isTrailer
                    ? string.Equals(t.TrailerId, resourceId, StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(t.SecondaryTrailerId, resourceId, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(t.VehicleId, resourceId, StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(t.SecondaryVehicleId, resourceId, StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(t => ResourceAvailabilityService.ParseDate(t.Date))
            .ThenBy(t => t.StartTime, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (affected.Count == 0)
        {
            return null;
        }

        var lines = affected
            .Take(6)
            .Select(t => $"{t.Date} {t.StartTime} - {t.Name}")
            .ToList();
        if (affected.Count > lines.Count)
        {
            lines.Add($"... und {affected.Count - lines.Count} weitere Tour(en).");
        }

        var label = isTrailer ? "Anhänger" : "Fahrzeug";
        return $"Achtung: {label} \"{resourceName}\" ist im gewählten Ausfallzeitraum bereits in Touren eingeplant:{Environment.NewLine}{string.Join(Environment.NewLine, lines)}";
    }

    private static string BuildNextUnavailabilityText(IEnumerable<ResourceUnavailabilityPeriod>? periods, DateOnly today)
    {
        var upcoming = (periods ?? [])
            .Select(x => new
            {
                Start = ResourceAvailabilityService.ParseDate(x.StartDate),
                End = ResourceAvailabilityService.ParseDate(x.EndDate)
            })
            .Where(x => x.Start.HasValue && x.End.HasValue)
            .Select(x => new
            {
                Start = x.Start!.Value <= x.End!.Value ? x.Start.Value : x.End.Value,
                End = x.Start!.Value <= x.End!.Value ? x.End.Value : x.Start.Value
            })
            .Where(x => x.End >= today)
            .OrderBy(x => x.Start)
            .FirstOrDefault();

        if (upcoming is null)
        {
            return "Kein Ausfall geplant";
        }

        return $"Ausfall: {upcoming.Start:dd.MM.yyyy} - {upcoming.End:dd.MM.yyyy}";
    }

    private static (DateOnly StartDate, DateOnly EndDate)? GetEditablePeriod(IEnumerable<ResourceUnavailabilityPeriod>? periods)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var upcoming = (periods ?? [])
            .Select(x => new
            {
                Start = ResourceAvailabilityService.ParseDate(x.StartDate),
                End = ResourceAvailabilityService.ParseDate(x.EndDate)
            })
            .Where(x => x.Start.HasValue && x.End.HasValue)
            .Select(x => new
            {
                Start = x.Start!.Value <= x.End!.Value ? x.Start.Value : x.End.Value,
                End = x.Start!.Value <= x.End!.Value ? x.End.Value : x.Start.Value
            })
            .Where(x => x.End >= today)
            .OrderBy(x => x.Start)
            .FirstOrDefault();

        return upcoming is null ? null : (upcoming.Start, upcoming.End);
    }
}

public sealed class FleetEntryCardItem : ObservableObject
{
    public string Id { get; set; } = string.Empty;
    public bool IsTrailer { get; set; }
    public bool IsCombination { get; set; }
    public string Type { get; set; } = "truck";
    public string Name { get; set; } = string.Empty;
    public string LicensePlate { get; set; } = string.Empty;
    public int GrossWeightKg { get; set; }
    public int MaxPayloadKg { get; set; }
    public int MaxTrailerLoadKg { get; set; }
    public int VolumeM3 { get; set; }
    public int ExternalLengthCm { get; set; }
    public int ExternalWidthCm { get; set; }
    public int ExternalHeightCm { get; set; }
    public int LengthCm { get; set; }
    public int WidthCm { get; set; }
    public int HeightCm { get; set; }
    public string Notes { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    public bool IsUnavailableToday { get; set; }
    public string NextUnavailabilityText { get; set; } = string.Empty;
    public string VehicleId { get; set; } = string.Empty;
    public string TrailerId { get; set; } = string.Empty;
    public string VehicleName { get; set; } = string.Empty;
    public string TrailerName { get; set; } = string.Empty;
    public int CombinationVehiclePayloadKg { get; set; }
    public int CombinationTrailerLoadKg { get; set; }

    public string AvailabilityLabel => !Active ? "Inaktiv" : IsUnavailableToday ? "Ausfall" : "Verfügbar";

    public string HeaderTypeLabel => IsCombination ? "Fahrzeugkombination" : (IsTrailer ? "Anhänger" : "Zugfahrzeug");

    public string DetailsLine
    {
        get
        {
            var parts = new List<string>();
            if (IsCombination)
            {
                parts.Add($"Zugfahrzeug: {VehicleName}");
                parts.Add($"Anhänger: {TrailerName}");

                if (CombinationVehiclePayloadKg > 0)
                {
                    parts.Add($"Ladegewicht Zugfahrzeug: {CombinationVehiclePayloadKg} kg");
                }

                if (CombinationTrailerLoadKg > 0)
                {
                    parts.Add($"Anhängelast: {CombinationTrailerLoadKg} kg");
                }

                return string.Join(" | ", parts);
            }

            if (!string.IsNullOrWhiteSpace(LicensePlate))
            {
                parts.Add($"Kennzeichen: {LicensePlate}");
            }

            if (MaxPayloadKg > 0)
            {
                parts.Add($"Nutzlast: {MaxPayloadKg} kg");
            }

            if (GrossWeightKg > 0)
            {
                parts.Add($"Gesamtgewicht: {GrossWeightKg} kg");
            }

            if (!IsTrailer && MaxTrailerLoadKg > 0)
            {
                parts.Add($"Anhängelast: {MaxTrailerLoadKg} kg");
            }

            if (VolumeM3 > 0)
            {
                parts.Add($"Volumen: {VolumeM3} m3");
            }

            if (LengthCm > 0 || WidthCm > 0 || HeightCm > 0)
            {
                parts.Add($"Ladefläche: {FormatMeters(LengthCm)} x {FormatMeters(WidthCm)} x {FormatMeters(HeightCm)} m");
            }

            if (ExternalLengthCm > 0 || ExternalWidthCm > 0 || ExternalHeightCm > 0)
            {
                parts.Add($"Aussenmasse: {FormatMeters(ExternalLengthCm)} x {FormatMeters(ExternalWidthCm)} x {FormatMeters(ExternalHeightCm)} m");
            }

            if (!string.IsNullOrWhiteSpace(NextUnavailabilityText))
            {
                parts.Add(NextUnavailabilityText);
            }

            return string.Join(" | ", parts);
        }
    }

    private static string FormatMeters(int centimeters)
    {
        var meters = Math.Max(0, centimeters) / 100d;
        return meters.ToString("0.##");
    }
}

public enum FleetDisplayMode
{
    Vehicles,
    Trailers,
    Combinations
}

public sealed record VehicleCombinationOption(string Id, string Label)
{
    public override string ToString()
    {
        return Label;
    }
}


using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.ViewModels.Commands;
using Tourenplaner.CSharp.Domain.Models;
using Tourenplaner.CSharp.Infrastructure.Repositories.Parity;

namespace Tourenplaner.CSharp.App.ViewModels.Sections;

public sealed class EmployeesSectionViewModel : SectionViewModelBase
{
    private readonly IEmployeeDataStore _repository;
    private readonly IEmployeeMutationStore? _mutationStore;
    private readonly ITourRecordStore _tourRepository;
    private readonly IAppSettingsStore _settingsRepository;
    private readonly AppDataSyncService _dataSyncService;
    private readonly List<Employee> _employees = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly Guid _instanceId = Guid.NewGuid();
    private string _statusText = "Lade Mitarbeiter...";
    private string _countText = string.Empty;

    public EmployeesSectionViewModel(IEmployeeDataStore repository, ITourRecordStore tourRepository, IAppSettingsStore settingsRepository, AppDataSyncService dataSyncService)
        : base("Mitarbeiterverwaltung", "Mitarbeiter anlegen, bearbeiten und Abwesenheiten planen.")
    {
        _repository = repository;
        _mutationStore = repository as IEmployeeMutationStore;
        _tourRepository = tourRepository;
        _settingsRepository = settingsRepository;
        _dataSyncService = dataSyncService;
        RefreshCommand = new AsyncCommand(RefreshAsync);
        RequestAddEntryCommand = new DelegateCommand(() => AddEntryRequested?.Invoke(this, EventArgs.Empty));
        _dataSyncService.DataChanged += OnDataChanged;
        _ = RefreshAsync();
    }

    public ObservableCollection<EmployeeCardItem> Entries { get; } = new();

    public ICommand RefreshCommand { get; }
    public ICommand RequestAddEntryCommand { get; }
    public event EventHandler? AddEntryRequested;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string CountText
    {
        get => _countText;
        private set => SetProperty(ref _countText, value);
    }

    public EmployeeEditorSeed CreateSeedForCreate()
    {
        return new EmployeeEditorSeed(
            Id: null,
            Name: string.Empty,
            ShortCode: string.Empty,
            Phone: string.Empty,
            HasProgramProfile: true,
            IsFavorite: false,
            RegisterAbsence: false,
            AbsenceStartDate: string.Empty,
            AbsenceEndDate: string.Empty,
            UnavailabilityPeriods: [],
            WebfleetDriverUid: string.Empty,
            WebfleetDriverNumber: string.Empty,
            WebfleetDriverName: string.Empty);
    }

    public EmployeeEditorSeed CreateSeedForEdit(EmployeeCardItem entry)
    {
        var source = _employees.FirstOrDefault(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        var editablePeriod = GetEditablePeriod(source?.UnavailabilityPeriods);
        return new EmployeeEditorSeed(
            Id: entry.Id,
            Name: entry.Name,
            ShortCode: entry.ShortCode,
            Phone: entry.Phone,
            HasProgramProfile: source?.HasProgramProfile ?? true,
            IsFavorite: source?.IsFavorite ?? false,
            RegisterAbsence: editablePeriod is not null,
            AbsenceStartDate: editablePeriod?.StartDate.ToString("dd.MM.yyyy") ?? string.Empty,
            AbsenceEndDate: editablePeriod?.EndDate.ToString("dd.MM.yyyy") ?? string.Empty,
            UnavailabilityPeriods: source?.UnavailabilityPeriods ?? [],
            WebfleetObjectUid: source?.WebfleetObjectUid ?? string.Empty,
            WebfleetObjectNumber: source?.WebfleetObjectNumber ?? string.Empty,
            WebfleetDriverUid: source?.WebfleetDriverUid ?? string.Empty,
            WebfleetDriverNumber: source?.WebfleetDriverNumber ?? string.Empty,
            WebfleetDriverName: source?.WebfleetDriverName ?? string.Empty);
    }

    public async Task<bool> IsWebfleetEnabledAsync()
    {
        var settings = await _settingsRepository.LoadAsync();
        var webfleet = await WebfleetUserSettingsService.LoadOrMigrateLegacyAsync(
            settings,
            LocalUserSessionService.CurrentUserName);
        return webfleet?.IsEnabled == true;
    }

    public async Task<IReadOnlyList<WebfleetVehicleSnapshot>> GetWebfleetVehiclesAsync(string? employeeId = null)
    {
        var settings = await _settingsRepository.LoadAsync();
        var webfleet = await WebfleetUserSettingsService.LoadOrMigrateLegacyAsync(settings, LocalUserSessionService.CurrentUserName) ?? new WebfleetConnectionSettings();
        webfleet.ApiKey = WebfleetCredentialProtector.Unprotect(webfleet.ApiKey);
        webfleet.Password = WebfleetCredentialProtector.Unprotect(webfleet.Password);
        if (!webfleet.IsEnabled)
        {
            throw new InvalidOperationException("WEBFLEET ist in den gespeicherten Einstellungen noch nicht aktiviert. Bitte unter Einstellungen > WEBFLEET aktivieren und speichern.");
        }

        if (!webfleet.HasCredentials)
        {
            throw new InvalidOperationException("Die gespeicherten WEBFLEET-Zugangsdaten sind unvollständig. Bitte API-Key und Passwort unter Einstellungen > WEBFLEET speichern.");
        }

        var assignedObjectUids = _employees.Where(x => !x.IsDeleted)
            .Where(x => !string.Equals(x.Id, employeeId, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.WebfleetObjectUid)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (await new WebfleetConnectService().GetVehiclesAsync(webfleet))
            .Where(x => !assignedObjectUids.Contains(x.ObjectUid))
            .ToList();
    }

    public async Task<IReadOnlyList<WebfleetDriverSnapshot>> GetWebfleetDriversAsync(string? employeeId = null)
    {
        var settings = await _settingsRepository.LoadAsync();
        var webfleet = await WebfleetUserSettingsService.LoadOrMigrateLegacyAsync(settings, LocalUserSessionService.CurrentUserName) ?? new WebfleetConnectionSettings();
        webfleet.ApiKey = WebfleetCredentialProtector.Unprotect(webfleet.ApiKey);
        webfleet.Password = WebfleetCredentialProtector.Unprotect(webfleet.Password);
        if (!webfleet.IsEnabled || !webfleet.HasCredentials)
        {
            throw new InvalidOperationException("WEBFLEET ist noch nicht vollständig eingerichtet. Bitte die Verbindung unter Einstellungen > WEBFLEET prüfen.");
        }

        var assignedDriverUids = _employees.Where(x => !x.IsDeleted)
            .Where(x => !string.Equals(x.Id, employeeId, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.WebfleetDriverUid)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (await new WebfleetConnectService().GetDriversAsync(webfleet))
            .Where(x => !assignedDriverUids.Contains(x.DriverUid))
            .ToList();
    }

    public string GetWebfleetAssignmentHint(string? employeeId)
    {
        var assignments = _employees.Where(x => !x.IsDeleted)
            .Where(x => !string.Equals(x.Id, employeeId, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(x.WebfleetObjectUid))
            .Select(x => string.IsNullOrWhiteSpace(x.WebfleetObjectNumber)
                ? x.DisplayName
                : $"{x.WebfleetObjectNumber} – {x.DisplayName}")
            .ToList();
        return assignments.Count == 0
            ? "Keine WEBFLEET-Objekte geladen. Bitte Verbindung und Berechtigungen prüfen."
            : $"Bereits einem anderen Mitarbeiter zugeordnet: {string.Join(", ", assignments)}.";
    }

    public bool HasDuplicateWebfleetAssignment(string? employeeId)
    {
        var current = _employees.FirstOrDefault(x => string.Equals(x.Id, employeeId, StringComparison.OrdinalIgnoreCase));
        return current is not null &&
               !string.IsNullOrWhiteSpace(current.WebfleetObjectUid) &&
               _employees.Any(x => !x.IsDeleted && !string.Equals(x.Id, employeeId, StringComparison.OrdinalIgnoreCase) &&
                                   string.Equals(x.WebfleetObjectUid, current.WebfleetObjectUid, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<string?> ApplyEditorResultAsync(EmployeeEditorResult result)
    {
        var id = string.IsNullOrWhiteSpace(result.Id) ? Guid.NewGuid().ToString() : result.Id.Trim();
        var existing = _employees.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing?.IsDeleted == true)
        {
            throw new InvalidOperationException("Dieser Mitarbeiter wurde inzwischen gelöscht. Bitte die Mitarbeiterliste aktualisieren.");
        }
        var conflictingEmployee = _employees.FirstOrDefault(x => !x.IsDeleted &&
            !string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(result.WebfleetObjectUid) &&
            string.Equals(x.WebfleetObjectUid, result.WebfleetObjectUid, StringComparison.OrdinalIgnoreCase));
        if (conflictingEmployee is not null)
        {
            throw new InvalidOperationException($"Das WEBFLEET-Gerät {result.WebfleetObjectNumber} ist bereits dem Mitarbeiter \"{conflictingEmployee.DisplayName}\" zugeordnet.");
        }
        var conflictingDriver = _employees.FirstOrDefault(x => !x.IsDeleted &&
            !string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(result.WebfleetDriverUid) &&
            string.Equals(x.WebfleetDriverUid, result.WebfleetDriverUid, StringComparison.OrdinalIgnoreCase));
        if (conflictingDriver is not null)
        {
            throw new InvalidOperationException($"Der WEBFLEET-Fahrer {result.WebfleetDriverName} ist bereits dem Mitarbeiter \"{conflictingDriver.DisplayName}\" zugeordnet.");
        }
        var periods = (result.UnavailabilityPeriods ?? [])
            .Select(ClonePeriod)
            .ToList();

        string? warning = null;
        if (result.RegisterAbsence && periods.Count == 0)
        {
            var absenceStart = ResourceAvailabilityService.ParseDate(result.AbsenceStartDate);
            var absenceEnd = ResourceAvailabilityService.ParseDate(result.AbsenceEndDate);
            if (absenceStart.HasValue && absenceEnd.HasValue)
            {
                var from = absenceStart.Value <= absenceEnd.Value ? absenceStart.Value : absenceEnd.Value;
                var to = absenceStart.Value <= absenceEnd.Value ? absenceEnd.Value : absenceStart.Value;
                periods.Add(new ResourceUnavailabilityPeriod
                {
                    StartDate = from.ToString("yyyy-MM-dd"),
                    EndDate = to.ToString("yyyy-MM-dd")
                });
            }
        }

        var warnings = new List<string>();
        foreach (var period in periods)
        {
            var from = ResourceAvailabilityService.ParseDate(period.StartDate);
            var to = ResourceAvailabilityService.ParseDate(period.EndDate);
            if (!from.HasValue || !to.HasValue) continue;
            var periodWarning = await BuildAbsenceAssignmentWarningAsync(id, result.Name, from.Value, to.Value);
            if (!string.IsNullOrWhiteSpace(periodWarning)) warnings.Add(periodWarning);
        }
        warning = warnings.Count == 0 ? null : string.Join(Environment.NewLine + Environment.NewLine, warnings.Distinct());

        _employees.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        var savedEmployee = new Employee
        {
            Id = id,
            DisplayName = result.Name.Trim(),
            ShortCode = result.ShortCode.Trim(),
            Phone = result.Phone.Trim(),
            WebfleetObjectUid = result.WebfleetObjectUid.Trim(),
            WebfleetObjectNumber = result.WebfleetObjectNumber.Trim(),
            WebfleetDriverUid = result.WebfleetDriverUid.Trim(),
            WebfleetDriverNumber = result.WebfleetDriverNumber.Trim(),
            WebfleetDriverName = result.WebfleetDriverName.Trim(),
            HasProgramProfile = result.HasProgramProfile,
            IsFavorite = result.IsFavorite,
            Role = result.ShortCode.Trim(),
            Active = existing?.Active ?? true,
            UnavailabilityPeriods = periods
        };
        _employees.Add(savedEmployee);

        await SaveCurrentStateAsync(savedEmployee: savedEmployee);
        return warning;
    }

    internal async Task<string?> UpdateAbsenceAsync(CalendarResourceAbsence absence, ResourceUnavailabilityPeriod replacement)
    {
        await RefreshAsync();
        var employee = _employees.FirstOrDefault(item => !item.IsDeleted &&
            string.Equals(item.Id, absence.ResourceId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Dieser Mitarbeiter ist nicht mehr vorhanden.");

        absence.ReplacePeriod(employee.UnavailabilityPeriods, replacement);
        await SaveCurrentStateAsync(savedEmployee: employee);

        var start = ResourceAvailabilityService.ParseDate(replacement.StartDate);
        var end = ResourceAvailabilityService.ParseDate(replacement.EndDate);
        return start is { } from && end is { } to
            ? await BuildAbsenceAssignmentWarningAsync(employee.Id, employee.DisplayName, from, to)
            : null;
    }

    private static ResourceUnavailabilityPeriod ClonePeriod(ResourceUnavailabilityPeriod period) => new()
    {
        StartDate = period.StartDate,
        EndDate = period.EndDate,
        StartTime = period.StartTime,
        EndTime = period.EndTime,
        Note = period.Note
    };

    public async Task<string?> DeleteEntryAsync(EmployeeCardItem entry)
    {
        var tours = await _tourRepository.LoadAsync();
        var referencedTours = tours
            .Where(tour => (tour.EmployeeIds ?? []).Any(id =>
                string.Equals((id ?? string.Empty).Trim(), entry.Id, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(tour => ResourceAvailabilityService.ParseDate(tour.Date))
            .ThenBy(tour => tour.StartTime, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var blockingTours = referencedTours.Where(tour => ResourceAvailabilityService.BlocksResourceDeletion(tour, DateOnly.FromDateTime(DateTime.Today))).ToList();
        if (blockingTours.Count > 0)
        {
            return BuildDeletionBlockedMessage("Mitarbeiter", entry.Name, blockingTours);
        }

        if (referencedTours.Count > 0)
        {
            var source = _employees.Single(x => string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            var employee = JsonSerializer.Deserialize<Employee>(JsonSerializer.Serialize(source))!;
            employee.IsDeleted = true;
            employee.Active = false;
            employee.HasProgramProfile = false;
            await SaveCurrentStateAsync(savedEmployee: employee);
        }
        else
        {
            await SaveCurrentStateAsync(deletedEmployeeId: entry.Id);
        }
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
        await _refreshGate.WaitAsync();
        try
        {
            var employees = await _repository.LoadAsync();
            _employees.Clear();
            _employees.AddRange(employees);
            RebuildEntries();
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task SaveCurrentStateAsync(Employee? savedEmployee = null, string? deletedEmployeeId = null)
    {
        if (_mutationStore is not null && savedEmployee is not null)
        {
            await _mutationStore.UpsertAsync(savedEmployee);
        }
        else if (_mutationStore is not null && !string.IsNullOrWhiteSpace(deletedEmployeeId))
        {
            await _mutationStore.DeleteAsync(deletedEmployeeId);
        }
        else
        {
            var employees = _employees.Where(x =>
                !string.Equals(x.Id, deletedEmployeeId, StringComparison.OrdinalIgnoreCase) &&
                (savedEmployee is null || !string.Equals(x.Id, savedEmployee.Id, StringComparison.OrdinalIgnoreCase))).ToList();
            if (savedEmployee is not null) employees.Add(savedEmployee);
            await _repository.SaveAsync(employees);
        }
        _dataSyncService.PublishEmployees(_instanceId);
        await RefreshAsync();
    }

    private void OnDataChanged(object? sender, AppDataChangedEventArgs args)
    {
        if (args.SourceId == _instanceId || !args.Kinds.HasFlag(AppDataKind.Employees))
        {
            return;
        }

        _ = RefreshAsync();
    }

    private void RebuildEntries()
    {
        Entries.Clear();
        var today = DateOnly.FromDateTime(DateTime.Today);
        foreach (var employee in _employees.Where(x => !x.IsDeleted)
                     .OrderByDescending(x => x.Active)
                     .ThenByDescending(x => x.IsFavorite)
                     .ThenByDescending(x => ResourceAvailabilityService.IsUnavailableOnDate(x.UnavailabilityPeriods, today))
                     .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            var isUnavailableToday = ResourceAvailabilityService.IsUnavailableOnDate(employee.UnavailabilityPeriods, today);
            Entries.Add(new EmployeeCardItem
            {
                Id = employee.Id,
                Name = employee.DisplayName,
                ShortCode = employee.ShortCode,
                Phone = employee.Phone,
                Active = employee.Active,
                IsFavorite = employee.IsFavorite,
                IsUnavailableToday = isUnavailableToday,
                NextUnavailabilityText = BuildNextUnavailabilityText(employee.UnavailabilityPeriods, today)
            });
        }

        var unavailableToday = Entries.Count(x => x.IsUnavailableToday);
        StatusText = $"Mitarbeiter: {Entries.Count} | Heute abwesend: {unavailableToday}";
        CountText = $"Mitarbeiter: {Entries.Count}";
    }

    private async Task<string?> BuildAbsenceAssignmentWarningAsync(string employeeId, string employeeName, DateOnly from, DateOnly to)
    {
        var tours = await _tourRepository.LoadAsync();
        var affected = tours
            .Where(t =>
            {
                var date = ResourceAvailabilityService.ParseDate(t.Date);
                if (!date.HasValue || date.Value < from || date.Value > to)
                {
                    return false;
                }

                return t.EmployeeIds.Any(x => string.Equals((x ?? string.Empty).Trim(), employeeId, StringComparison.OrdinalIgnoreCase));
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

        return $"Achtung: Mitarbeiter \"{employeeName}\" ist im gewählten Abwesenheitszeitraum bereits in Touren eingeplant:{Environment.NewLine}{string.Join(Environment.NewLine, lines)}";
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
            return "Keine Abwesenheit geplant";
        }

        return $"Abwesend: {upcoming.Start:dd.MM.yyyy} - {upcoming.End:dd.MM.yyyy}";
    }
}

public sealed class EmployeeCardItem : ObservableObject
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ShortCode { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    public bool IsFavorite { get; set; }
    public bool IsUnavailableToday { get; set; }
    public string NextUnavailabilityText { get; set; } = string.Empty;

    public string AvailabilityLabel => !Active ? "Inaktiv" : IsUnavailableToday ? "Abwesend" : "Verfügbar";

    public string DetailsLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(ShortCode))
            {
                parts.Add($"Kürzel: {ShortCode}");
            }

            if (!string.IsNullOrWhiteSpace(Phone))
            {
                parts.Add($"Telefon: {Phone}");
            }

            if (!string.IsNullOrWhiteSpace(NextUnavailabilityText))
            {
                parts.Add(NextUnavailabilityText);
            }

            return string.Join(" | ", parts);
        }
    }
}

public sealed record EmployeeEditorSeed(
    string? Id,
    string Name,
    string ShortCode,
    string Phone,
    bool HasProgramProfile,
    bool IsFavorite,
    bool RegisterAbsence,
    string AbsenceStartDate,
    string AbsenceEndDate,
    IReadOnlyList<ResourceUnavailabilityPeriod>? UnavailabilityPeriods = null,
    string WebfleetObjectUid = "",
    string WebfleetObjectNumber = "",
    string WebfleetDriverUid = "",
    string WebfleetDriverNumber = "",
    string WebfleetDriverName = "");

public sealed record EmployeeEditorResult(
    string? Id,
    string Name,
    string ShortCode,
    string Phone,
    bool HasProgramProfile,
    bool IsFavorite,
    bool RegisterAbsence,
    string AbsenceStartDate,
    string AbsenceEndDate,
    IReadOnlyList<ResourceUnavailabilityPeriod>? UnavailabilityPeriods = null,
    string WebfleetObjectUid = "",
    string WebfleetObjectNumber = "",
    string WebfleetDriverUid = "",
    string WebfleetDriverNumber = "",
    string WebfleetDriverName = "");

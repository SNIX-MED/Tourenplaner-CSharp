using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using Tourenplaner.CSharp.App.ViewModels;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.App.Views.Dialogs;

public partial class CreateTourDialogWindow : Window
{
    private CollaborationResourceLease? _editLease;
    private string _lockConflictUserName = string.Empty;
    private bool _isSubmitting;

    public CreateTourDialogWindow(
        string routeDate,
        string routeName,
        string routeStartHour,
        string routeStartMinute,
        IReadOnlyList<TourLookupOption> vehicleOptions,
        IReadOnlyList<TourLookupOption> trailerOptions,
        IReadOnlyList<TourEmployeeOption> employeeOptions,
        IReadOnlyList<string>? singleEmployeeWarningDeliveryTypes = null,
        string? selectedVehicleId = null,
        string? selectedTrailerId = null,
        string? selectedSecondaryVehicleId = null,
        string? selectedSecondaryTrailerId = null,
        IReadOnlyList<string>? selectedEmployeeIds = null,
        bool showOpenOnMapButton = false,
        IReadOnlyList<AdditionalMaterialGroup>? additionalMaterialGroups = null,
        IReadOnlyList<TourAdditionalMaterial>? selectedAdditionalMaterials = null,
        int? editTourId = null,
        TourRecord? existingTour = null,
        bool hasFixedDeliveryOrder = false)
    {
        InitializeComponent();
        ViewModel = new CreateTourDialogViewModel(
            routeDate,
            routeName,
            routeStartHour,
            routeStartMinute,
            vehicleOptions,
            trailerOptions,
            employeeOptions,
            singleEmployeeWarningDeliveryTypes,
            selectedVehicleId,
            selectedTrailerId,
            selectedSecondaryVehicleId,
            selectedSecondaryTrailerId,
            selectedEmployeeIds,
            additionalMaterialGroups,
            selectedAdditionalMaterials,
            normalizeLegacyDefaultName: editTourId is not > 0);
        ViewModel.IsFull = existingTour?.IsFull == true;
        foreach (var assignment in existingTour?.AdditionalVehicles ?? [])
            ViewModel.AddVehicleRow(assignment);
        ViewModel.HasFixedDeliveryOrder = hasFixedDeliveryOrder;
        ViewModel.IsFixed = existingTour?.IsManuallyFixed == true;
        DataContext = ViewModel;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) => ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        UnsavedChangesGuard.Attach(this,
            () => UnsavedChangesGuard.Capture(ViewModel, new
            {
                Vehicle = ViewModel.SelectedVehicle?.Id, Trailer = ViewModel.SelectedTrailer?.Id,
                SecondaryVehicle = ViewModel.SelectedSecondaryVehicle?.Id, SecondaryTrailer = ViewModel.SelectedSecondaryTrailer?.Id,
                Employees = ViewModel.Employees.Where(x => x.IsSelected).Select(x => x.Id).ToArray(),
                Materials = ViewModel.AdditionalMaterialOptions.Where(x => x.IsSelected).Select(x => x.CreateSnapshot()).ToArray()
            }), () => DialogResult == true);
        ShowOpenOnMapButton = showOpenOnMapButton;
        OpenOnMapButton.Visibility = showOpenOnMapButton ? Visibility.Visible : Visibility.Collapsed;
        if (editTourId is > 0)
        {
            Title = "Liefertour bearbeiten";
            DialogHeading.Text = "Liefertour bearbeiten";
            SaveButton.Content = "Änderungen übernehmen";
            OpenOnMapButton.Visibility = Visibility.Collapsed;
            System.Windows.Controls.Grid.SetColumn(SaveButton, 1);
            System.Windows.Controls.Grid.SetColumnSpan(SaveButton, 2);

            var lockAttempt = Task.Run(
                    () => CollaborationSessionService.TryAcquireResourceAsync(
                        "tour",
                        editTourId.Value.ToString(CultureInfo.InvariantCulture)))
                .GetAwaiter()
                .GetResult();
            _editLease = lockAttempt.Lease;
            _lockConflictUserName = lockAttempt.Result.LockedByUserName;
            if (_editLease is null) Loaded += OnEditLockConflictLoaded;
            Closed += (_, _) => _editLease?.Dispose();
        }
    }

    public CreateTourDialogViewModel ViewModel { get; }

    public CreateTourDialogResult? Result { get; private set; }

    private void OnAddVehicleClicked(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.UseSecondaryVehicle)
        {
            ViewModel.SelectedSecondaryVehicle = ViewModel.VehicleOptions.First();
            ViewModel.SelectedSecondaryTrailer = ViewModel.TrailerOptions.First();
            ViewModel.UseSecondaryVehicle = true;
        }
        else ViewModel.AddVehicleRow();
    }

    private void OnRemoveVehicleClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TourVehicleRow row })
            ViewModel.AdditionalVehicleRows.Remove(row);
        else if (ViewModel.AdditionalVehicleRows.FirstOrDefault() is { } next)
        {
            ViewModel.SelectedSecondaryVehicle = next.Vehicle;
            ViewModel.SelectedSecondaryTrailer = next.Trailer;
            ViewModel.AdditionalVehicleRows.RemoveAt(0);
        }
        else
            ViewModel.UseSecondaryVehicle = false;
    }

    public bool ShowOpenOnMapButton { get; }

    public bool OpenOnMapRequested { get; private set; }

    private void OnEditLockConflictLoaded(object sender, RoutedEventArgs e)
    {
        Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            this,
            $"Diese Liefertour wird aktuell von {_lockConflictUserName} bearbeitet.",
            "Liefertour gesperrt",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        Close();
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void OnCreateClicked(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting)
        {
            return;
        }

        if (!ViewModel.TryBuildResult(out var result, out var validationError))
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(this, validationError, "Eingabe prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (ViewModel.RequiresEmployeeRecommendationConfirmation &&
            AppMessageBox.ShowConfirmation(
                this,
                ViewModel.EmployeeRecommendationConfirmationMessage,
                TourStaffingWarningService.ConfirmationTitle,
                TourStaffingWarningService.ConfirmationCancelText,
                TourStaffingWarningService.ConfirmationAcceptText,
                MessageBoxImage.Warning,
                requireExplicitPrimaryConfirmation: true) != MessageBoxResult.Yes)
        {
            return;
        }

        result = result with { EmployeeRecommendationConfirmed = true };
        _isSubmitting = true;
        SaveButton.IsEnabled = false;
        Result = result;
        DialogResult = true;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CreateTourDialogViewModel.HasEmployeeRecommendationWarning))
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            var peer = UIElementAutomationPeer.FromElement(EmployeeRecommendationWarning) ??
                       UIElementAutomationPeer.CreatePeerForElement(EmployeeRecommendationWarning);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        });
    }

    private void OnOpenOnMapClicked(object sender, RoutedEventArgs e)
    {
        OpenOnMapRequested = true;
        DialogResult = false;
    }
}

public sealed class CreateTourDialogViewModel : ObservableObject
{
    private string _dateText = DateTime.Today.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    private string _name = string.Empty;
    private bool _isNameAutoManaged = true;
    private bool _suppressNameAutoDetection;
    private string _selectedHour = "07";
    private string _selectedMinute = "30";
    private TourLookupOption? _selectedVehicle;
    private TourLookupOption? _selectedTrailer;
    private bool _useSecondaryVehicle;
    private TourLookupOption? _selectedSecondaryVehicle;
    private TourLookupOption? _selectedSecondaryTrailer;

    public CreateTourDialogViewModel(
        string routeDate,
        string routeName,
        string routeStartHour,
        string routeStartMinute,
        IReadOnlyList<TourLookupOption> vehicleOptions,
        IReadOnlyList<TourLookupOption> trailerOptions,
        IReadOnlyList<TourEmployeeOption> employeeOptions,
        IReadOnlyList<string>? singleEmployeeWarningDeliveryTypes = null,
        string? selectedVehicleId = null,
        string? selectedTrailerId = null,
        string? selectedSecondaryVehicleId = null,
        string? selectedSecondaryTrailerId = null,
        IReadOnlyList<string>? selectedEmployeeIds = null,
        IReadOnlyList<AdditionalMaterialGroup>? additionalMaterialGroups = null,
        IReadOnlyList<TourAdditionalMaterial>? selectedAdditionalMaterials = null,
        bool normalizeLegacyDefaultName = true)
    {
        HourOptions = Enumerable.Range(0, 24).Select(x => x.ToString("00", CultureInfo.InvariantCulture)).ToList();
        MinuteOptions = Enumerable.Range(0, 12).Select(x => (x * 5).ToString("00", CultureInfo.InvariantCulture)).ToList();

        if (DateTime.TryParseExact(routeDate, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            _dateText = parsedDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        }

        _name = normalizeLegacyDefaultName
            ? TourNameFormatter.NormalizeNewTourName(routeName, _dateText)
            : (routeName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(_name))
        {
            _isNameAutoManaged = true;
            SetNameFromDate(_dateText);
        }
        else
        {
            _isNameAutoManaged = string.Equals(
                _name,
                BuildDefaultTourName(_dateText),
                StringComparison.OrdinalIgnoreCase);
        }
        var normalizedStartHour = routeStartHour ?? string.Empty;
        var normalizedStartMinute = routeStartMinute ?? string.Empty;
        _selectedHour = HourOptions.Contains(normalizedStartHour) ? normalizedStartHour : "07";
        _selectedMinute = MinuteOptions.Contains(normalizedStartMinute)
            ? normalizedStartMinute
            : NormalizeMinuteToFiveStep(normalizedStartMinute);

        _allVehicles = new List<TourLookupOption> { new(string.Empty, "Bitte wählen") };
        _allVehicles.AddRange(vehicleOptions ?? []);
        foreach (var option in _allVehicles) option.IsAvailable = IsAvailable(option.UnavailabilityPeriods);
        var normalizedVehicleId = (selectedVehicleId ?? string.Empty).Trim();
        SelectedVehicle = VehicleOptions.FirstOrDefault(x =>
            string.Equals(x.Id, normalizedVehicleId, StringComparison.OrdinalIgnoreCase)) ?? VehicleOptions.FirstOrDefault();

        _allTrailers = new List<TourLookupOption> { new(string.Empty, "Kein Anhänger") };
        _allTrailers.AddRange(trailerOptions ?? []);
        foreach (var option in _allTrailers) option.IsAvailable = IsAvailable(option.UnavailabilityPeriods);
        var normalizedTrailerId = (selectedTrailerId ?? string.Empty).Trim();
        SelectedTrailer = TrailerOptions.FirstOrDefault(x =>
            string.Equals(x.Id, normalizedTrailerId, StringComparison.OrdinalIgnoreCase)) ?? TrailerOptions.FirstOrDefault();
        var normalizedSecondaryVehicleId = (selectedSecondaryVehicleId ?? string.Empty).Trim();
        SelectedSecondaryVehicle = VehicleOptions.FirstOrDefault(x =>
            string.Equals(x.Id, normalizedSecondaryVehicleId, StringComparison.OrdinalIgnoreCase)) ?? VehicleOptions.FirstOrDefault();
        var normalizedSecondaryTrailerId = (selectedSecondaryTrailerId ?? string.Empty).Trim();
        SelectedSecondaryTrailer = TrailerOptions.FirstOrDefault(x =>
            string.Equals(x.Id, normalizedSecondaryTrailerId, StringComparison.OrdinalIgnoreCase)) ?? TrailerOptions.FirstOrDefault();
        UseSecondaryVehicle = !string.IsNullOrWhiteSpace(normalizedSecondaryVehicleId) ||
                              !string.IsNullOrWhiteSpace(normalizedSecondaryTrailerId);

        _allEmployees = (employeeOptions ?? [])
            .Select(x => new SelectableEmployee(x.Id, x.Label, x.IsFavorite, x.UnavailabilityPeriods))
            .OrderByDescending(x => x.IsFavorite)
            .ThenBy(x => x.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        foreach (var employee in _allEmployees) employee.IsAvailable = IsAvailable(employee.UnavailabilityPeriods);
        if (selectedEmployeeIds is not null)
        {
            ApplySelectedEmployees(selectedEmployeeIds);
        }

        _singleEmployeeWarningDeliveryTypes = NormalizeDistributionDeliveryTypes(singleEmployeeWarningDeliveryTypes);

        foreach (var employee in _allEmployees)
        {
            employee.PropertyChanged += OnEmployeePropertyChanged;
        }
        RefreshEmployeesSummary();

        var selectedMaterials = selectedAdditionalMaterials ?? [];
        var selectedMaterialIds = selectedMaterials.Select(x => x.GroupId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var availableGroups = (additionalMaterialGroups ?? []).ToList();
        foreach (var selected in selectedMaterials.Where(x => !availableGroups.Any(g => string.Equals(g.Id, x.GroupId, StringComparison.OrdinalIgnoreCase))))
        {
            availableGroups.Add(new AdditionalMaterialGroup
            {
                Id = selected.GroupId,
                Name = selected.GroupName,
                TotalWeightKg = selected.WeightKg,
                RequiresLoadingSpace = selected.RequiresLoadingSpace,
                WidthMm = selected.WidthMm,
                DepthMm = selected.DepthMm,
                HeightMm = selected.HeightMm,
                Items = (selected.Items ?? []).Select(SelectableAdditionalMaterial.CloneMaterialItem).ToList()
            });
        }
        AdditionalMaterialOptions = availableGroups
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .Select(x => new SelectableAdditionalMaterial(x, selectedMaterialIds.Contains(x.Id)))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<string> HourOptions { get; }

    public IReadOnlyList<string> MinuteOptions { get; }

    private readonly List<TourLookupOption> _allVehicles;
    private readonly List<TourLookupOption> _allTrailers;
    private readonly List<SelectableEmployee> _allEmployees;
    public List<TourLookupOption> VehicleOptions => _allVehicles;

    public List<TourLookupOption> TrailerOptions => _allTrailers;

    public System.Collections.ObjectModel.ObservableCollection<TourVehicleRow> AdditionalVehicleRows { get; } = [];

    public void AddVehicleRow(TourVehicleAssignment? assignment = null) =>
        AdditionalVehicleRows.Add(new TourVehicleRow
        {
            Vehicle = VehicleOptions.FirstOrDefault(x => string.Equals(x.Id, assignment?.VehicleId, StringComparison.OrdinalIgnoreCase)) ?? VehicleOptions.First(),
            Trailer = TrailerOptions.FirstOrDefault(x => string.Equals(x.Id, assignment?.TrailerId, StringComparison.OrdinalIgnoreCase)) ?? TrailerOptions.First()
        });

    public List<SelectableEmployee> Employees => _allEmployees;

    private IReadOnlyList<string> _singleEmployeeWarningDeliveryTypes = [];
    public IReadOnlyList<string> SingleEmployeeWarningDeliveryTypes => _singleEmployeeWarningDeliveryTypes;
    public List<SelectableAdditionalMaterial> AdditionalMaterialOptions { get; }
    public bool HasAdditionalMaterialOptions => AdditionalMaterialOptions.Count > 0;
    private bool _isFull;
    public bool IsFull { get => _isFull; set => SetProperty(ref _isFull, value); }
    private bool _isManuallyFixed;
    public bool HasFixedDeliveryOrder { get; set; }
    public bool CanSetFixed => !HasFixedDeliveryOrder;
    public bool IsFixed
    {
        get => HasFixedDeliveryOrder || _isManuallyFixed;
        set => SetProperty(ref _isManuallyFixed, value);
    }

    public string DateText
    {
        get => _dateText;
        set
        {
            if (!SetProperty(ref _dateText, value))
            {
                return;
            }

            RefreshAvailability();
            if (_isNameAutoManaged)
            {
                SetNameFromDate(value);
            }
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            if (!SetProperty(ref _name, value))
            {
                return;
            }

            if (_suppressNameAutoDetection)
            {
                return;
            }

            _isNameAutoManaged = string.Equals(
                (_name ?? string.Empty).Trim(),
                BuildDefaultTourName(DateText),
                StringComparison.OrdinalIgnoreCase);
        }
    }

    public string SelectedHour
    {
        get => _selectedHour;
        set { if (SetProperty(ref _selectedHour, value)) RefreshAvailability(); }
    }

    public string SelectedMinute
    {
        get => _selectedMinute;
        set { if (SetProperty(ref _selectedMinute, value)) RefreshAvailability(); }
    }

    private bool IsAvailable(IEnumerable<ResourceUnavailabilityPeriod>? periods)
    {
        var date = ResourceAvailabilityService.ParseDate(DateText);
        return !date.HasValue || !ResourceAvailabilityService.IsUnavailableAt(periods, date.Value, $"{SelectedHour}:{SelectedMinute}");
    }

    private void RefreshAvailability()
    {
        if (_allEmployees is null) return;
        foreach (var option in _allVehicles.Concat(_allTrailers)) option.IsAvailable = IsAvailable(option.UnavailabilityPeriods);
        foreach (var employee in _allEmployees)
        {
            employee.IsAvailable = IsAvailable(employee.UnavailabilityPeriods);
            if (!employee.IsAvailable) employee.IsSelected = false;
        }
        var vehicle = SelectedVehicle;
        var trailer = SelectedTrailer;
        var secondaryVehicle = SelectedSecondaryVehicle;
        var secondaryTrailer = SelectedSecondaryTrailer;
        OnPropertyChanged(nameof(VehicleOptions));
        OnPropertyChanged(nameof(TrailerOptions));
        OnPropertyChanged(nameof(Employees));
        SelectedVehicle = VehicleOptions.FirstOrDefault(x => x.Id == vehicle?.Id && x.IsAvailable) ?? VehicleOptions.First();
        SelectedTrailer = TrailerOptions.FirstOrDefault(x => x.Id == trailer?.Id && x.IsAvailable) ?? TrailerOptions.First();
        SelectedSecondaryVehicle = VehicleOptions.FirstOrDefault(x => x.Id == secondaryVehicle?.Id && x.IsAvailable) ?? VehicleOptions.First();
        SelectedSecondaryTrailer = TrailerOptions.FirstOrDefault(x => x.Id == secondaryTrailer?.Id && x.IsAvailable) ?? TrailerOptions.First();
        RefreshEmployeesSummary();
    }

    private static string NormalizeMinuteToFiveStep(string? rawMinute)
    {
        if (!int.TryParse((rawMinute ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minute))
        {
            return "30";
        }

        minute = Math.Clamp(minute, 0, 59);
        var rounded = (int)Math.Round(minute / 5d, MidpointRounding.AwayFromZero) * 5;
        if (rounded >= 60)
        {
            rounded = 55;
        }

        return rounded.ToString("00", CultureInfo.InvariantCulture);
    }

    public TourLookupOption? SelectedVehicle
    {
        get => _selectedVehicle;
        set => SetProperty(ref _selectedVehicle, value);
    }

    public TourLookupOption? SelectedTrailer
    {
        get => _selectedTrailer;
        set => SetProperty(ref _selectedTrailer, value);
    }

    public bool UseSecondaryVehicle
    {
        get => _useSecondaryVehicle;
        set
        {
            if (SetProperty(ref _useSecondaryVehicle, value))
            {
                RefreshStaffingRecommendation();
            }
        }
    }

    public TourLookupOption? SelectedSecondaryVehicle
    {
        get => _selectedSecondaryVehicle;
        set => SetProperty(ref _selectedSecondaryVehicle, value);
    }

    public TourLookupOption? SelectedSecondaryTrailer
    {
        get => _selectedSecondaryTrailer;
        set => SetProperty(ref _selectedSecondaryTrailer, value);
    }

    private string _selectedEmployeesSummary = "Kein Mitarbeiter ausgewählt";
    public string SelectedEmployeesSummary
    {
        get => _selectedEmployeesSummary;
        private set => SetProperty(ref _selectedEmployeesSummary, value);
    }

    public void ApplySelectedEmployees(IReadOnlyList<string> selectedIds)
    {
        var selectedSet = new HashSet<string>(selectedIds ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var employee in _allEmployees)
        {
            employee.IsSelected = selectedSet.Contains(employee.Id);
        }

        RefreshEmployeesSummary();
    }

    public bool ContainsDistributionOrder => StaffingAssessment.ContainsDistributionOrder;
    public int RecommendedEmployeeCount => TourStaffingWarningService.RecommendedEmployeeCount;
    public bool HasEmployeeRecommendationWarning => StaffingAssessment.HasEmployeeRecommendationWarning;
    public bool RequiresEmployeeRecommendationConfirmation => StaffingAssessment.RequiresSaveConfirmation;
    public string EmployeeRecommendationMessage => StaffingAssessment.EmployeeRecommendationMessage;
    public string EmployeeRecommendationConfirmationMessage => StaffingAssessment.ConfirmationMessage;
    public string EmployeeRecommendationAccessibleName => HasEmployeeRecommendationWarning
        ? $"Personalempfehlung. {EmployeeRecommendationMessage}"
        : "Keine Personalempfehlung erforderlich";

    private TourStaffingAssessment StaffingAssessment => TourStaffingWarningService.Evaluate(
        Employees.Where(employee => employee.IsSelected).Select(employee => employee.Id).ToList(),
        SingleEmployeeWarningDeliveryTypes);

    public void UpdateSingleEmployeeWarningDeliveryTypes(IReadOnlyList<string>? deliveryTypes)
    {
        _singleEmployeeWarningDeliveryTypes = NormalizeDistributionDeliveryTypes(deliveryTypes);
        RefreshStaffingRecommendation();
    }

    public bool TryBuildResult(out CreateTourDialogResult result, out string error)
    {
        result = default!;
        error = string.Empty;

        var normalizedDateText = (DateText ?? string.Empty).Trim();
        if (!DateTime.TryParseExact(normalizedDateText, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            error = Tourenplaner.CSharp.App.Resources.GermanDateUiText.InvalidTourDate;
            return false;
        }

        if (parsedDate.Date < DateTime.Today)
        {
            error = $"Touren können nicht in der Vergangenheit geplant werden. Bitte ein Datum ab {DateTime.Today:dd.MM.yyyy} wählen.";
            return false;
        }

        var primaryVehicleId = (SelectedVehicle?.Id ?? string.Empty).Trim();
        var secondaryVehicleId = (SelectedSecondaryVehicle?.Id ?? string.Empty).Trim();
        var secondaryTrailerId = (SelectedSecondaryTrailer?.Id ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(primaryVehicleId))
        {
            error = "Bitte ein Fahrzeug auswählen.";
            return false;
        }

        if (UseSecondaryVehicle && string.IsNullOrWhiteSpace(secondaryVehicleId))
        {
            error = "Bitte für das zweite Fahrzeug eine Auswahl treffen.";
            return false;
        }

        if (UseSecondaryVehicle &&
            string.Equals(primaryVehicleId, secondaryVehicleId, StringComparison.OrdinalIgnoreCase))
        {
            error = "Das zweite Fahrzeug muss sich vom ersten Fahrzeug unterscheiden.";
            return false;
        }

        var extraVehicles = AdditionalVehicleRows.Select(row =>
            new TourVehicleAssignment(row.Vehicle?.Id ?? string.Empty, row.Trailer?.Id)).ToList();
        var vehicleIds = new[] { primaryVehicleId, UseSecondaryVehicle ? secondaryVehicleId : null }
            .OfType<string>().Concat(extraVehicles.Select(x => x.VehicleId)).ToList();
        var trailerIds = new[] { SelectedTrailer?.Id, UseSecondaryVehicle ? secondaryTrailerId : null }
            .Concat(extraVehicles.Select(x => x.TrailerId)).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        if (vehicleIds.Any(string.IsNullOrWhiteSpace) ||
            vehicleIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() != vehicleIds.Count ||
            trailerIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() != trailerIds.Count)
        {
            error = "Bitte pro Kombination ein Fahrzeug auswählen und jedes Fahrzeug und jeden Anhänger nur einmal zuweisen.";
            return false;
        }

        if (SelectedVehicle?.IsAvailable == false || SelectedTrailer?.IsAvailable == false ||
            AdditionalVehicleRows.Any(x => x.Vehicle?.IsAvailable == false || x.Trailer?.IsAvailable == false) ||
            (UseSecondaryVehicle && (SelectedSecondaryVehicle?.IsAvailable == false || SelectedSecondaryTrailer?.IsAvailable == false)) ||
            Employees.Any(x => x.IsSelected && !x.IsAvailable))
        {
            error = "Eine ausgewählte Ressource ist zum Tourdatum und zur Startzeit nicht verfügbar. Bitte die Zuweisung anpassen.";
            return false;
        }

        var employees = Employees.Where(x => x.IsSelected).Select(x => x.Id).ToList();
        if (employees.Count < 1)
        {
            error = "Bitte mindestens 1 Mitarbeiter auswählen.";
            return false;
        }

        if (employees.Count < vehicleIds.Count)
        {
            error = $"Für {vehicleIds.Count} Fahrzeuge müssen mindestens {vehicleIds.Count} Mitarbeiter ausgewählt werden.";
            return false;
        }

        var tourDate = parsedDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        var tourName = string.IsNullOrWhiteSpace(Name) ? BuildDefaultTourName(tourDate) : Name.Trim();
        var startTime = $"{(SelectedHour ?? "07").PadLeft(2, '0')}:{(SelectedMinute ?? "30").PadLeft(2, '0')}";

        result = new CreateTourDialogResult(
            tourName,
            tourDate,
            startTime,
            primaryVehicleId,
            SelectedTrailer?.Id,
            UseSecondaryVehicle ? secondaryVehicleId : null,
            UseSecondaryVehicle && !string.IsNullOrWhiteSpace(secondaryTrailerId) ? secondaryTrailerId : null,
            employees,
            AdditionalMaterialOptions.Where(x => x.IsSelected).Select(x => x.CreateSnapshot()).ToList())
        {
            IsFull = IsFull,
            AdditionalVehicles = extraVehicles,
            IsManuallyFixed = _isManuallyFixed
        };
        return true;
    }

    public bool TryBuildSingleEmployeeWarning(IReadOnlyList<string> employeeIds, out string warning)
    {
        return Tourenplaner.CSharp.App.Services.TourStaffingWarningService.TryBuildSingleEmployeeWarning(
            employeeIds,
            SingleEmployeeWarningDeliveryTypes,
            out warning);
    }

    private void RefreshEmployeesSummary()
    {
        var count = Employees.Count(x => x.IsSelected);
        SelectedEmployeesSummary = count switch
        {
            0 => "Kein Mitarbeiter ausgewählt",
            1 => "1 Mitarbeiter ausgewählt",
            _ => $"{count} Mitarbeiter ausgewählt"
        };
        RefreshStaffingRecommendation();
    }

    private void RefreshStaffingRecommendation()
    {
        OnPropertyChanged(nameof(ContainsDistributionOrder));
        OnPropertyChanged(nameof(RecommendedEmployeeCount));
        OnPropertyChanged(nameof(HasEmployeeRecommendationWarning));
        OnPropertyChanged(nameof(RequiresEmployeeRecommendationConfirmation));
        OnPropertyChanged(nameof(EmployeeRecommendationMessage));
        OnPropertyChanged(nameof(EmployeeRecommendationConfirmationMessage));
        OnPropertyChanged(nameof(EmployeeRecommendationAccessibleName));
    }

    private static IReadOnlyList<string> NormalizeDistributionDeliveryTypes(IReadOnlyList<string>? deliveryTypes) =>
        (deliveryTypes ?? [])
            .Where(TourStaffingWarningService.IsDistributionDeliveryType)
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void OnEmployeePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SelectableEmployee.IsSelected))
        {
            RefreshEmployeesSummary();
        }
    }

    private void SetNameFromDate(string? dateText)
    {
        var autoName = BuildDefaultTourName(dateText);
        _suppressNameAutoDetection = true;
        try
        {
            SetProperty(ref _name, autoName, nameof(Name));
        }
        finally
        {
            _suppressNameAutoDetection = false;
        }
    }

    private static string BuildDefaultTourName(string? dateText)
    {
        return TourNameFormatter.BuildDefault(dateText);
    }
}

public sealed class SelectableEmployee : ObservableObject
{
    private bool _isSelected;
    private bool _isAvailable = true;
    public bool IsAvailable
    {
        get => _isAvailable;
        set => SetProperty(ref _isAvailable, value);
    }

    public SelectableEmployee(string id, string label, bool isFavorite = false, IReadOnlyList<ResourceUnavailabilityPeriod>? unavailabilityPeriods = null)
    {
        Id = id;
        Label = label;
        IsFavorite = isFavorite;
        UnavailabilityPeriods = unavailabilityPeriods;
    }

    public string Id { get; }
    public string Label { get; }
    public bool IsFavorite { get; }
    public IReadOnlyList<ResourceUnavailabilityPeriod>? UnavailabilityPeriods { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class TourLookupOption(string id, string label, IReadOnlyList<ResourceUnavailabilityPeriod>? unavailabilityPeriods = null) : ObservableObject
{
    public string Id { get; } = id;
    public string Label { get; } = label;
    public IReadOnlyList<ResourceUnavailabilityPeriod>? UnavailabilityPeriods { get; } = unavailabilityPeriods;
    private bool _isAvailable = true;
    public bool IsAvailable
    {
        get => _isAvailable;
        set => SetProperty(ref _isAvailable, value);
    }

    public override string ToString()
    {
        return Label;
    }
}
public sealed record TourEmployeeOption(string Id, string Label, bool IsFavorite, IReadOnlyList<ResourceUnavailabilityPeriod>? UnavailabilityPeriods = null);
public sealed class TourVehicleRow
{
    public TourLookupOption? Vehicle { get; set; }
    public TourLookupOption? Trailer { get; set; }
}

public sealed record CreateTourDialogResult(
    string RouteName,
    string RouteDate,
    string StartTime,
    string? VehicleId,
    string? TrailerId,
    string? SecondaryVehicleId,
    string? SecondaryTrailerId,
    IReadOnlyList<string> EmployeeIds,
    IReadOnlyList<TourAdditionalMaterial> AdditionalMaterials,
    bool EmployeeRecommendationConfirmed = false)
{
    public bool IsFull { get; init; }
    public IReadOnlyList<TourVehicleAssignment> AdditionalVehicles { get; init; } = [];
    public bool IsManuallyFixed { get; init; }

    public void ApplyFullStatusTo(TourRecord tour)
    {
        tour.IsFull = IsFull;
        tour.IsManuallyFixed = IsManuallyFixed;
    }
}

public sealed class SelectableAdditionalMaterial : ObservableObject
{
    private bool _isSelected;
    private readonly AdditionalMaterialGroup _source;
    public SelectableAdditionalMaterial(AdditionalMaterialGroup source, bool isSelected) { _source = source; _isSelected = isSelected; }
    public string Name => _source.Name;
    public double WeightKg => _source.ResolveWeightKg();
    public string Label => $"{Name} ({WeightKg:0.##} kg)";
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
    public TourAdditionalMaterial CreateSnapshot() => new()
    {
        GroupId = _source.Id,
        GroupName = _source.Name,
        WeightKg = WeightKg,
        RequiresLoadingSpace = _source.RequiresLoadingSpace,
        WidthMm = _source.WidthMm,
        DepthMm = _source.DepthMm,
        HeightMm = _source.HeightMm,
        Items = (_source.Items ?? []).Select(CloneMaterialItem).ToList()
    };

    public static AdditionalMaterialItem CloneMaterialItem(AdditionalMaterialItem x) => new()
    {
        Id = string.IsNullOrWhiteSpace(x.Id) ? Guid.NewGuid().ToString("N") : x.Id,
        Name = x.Name,
        Quantity = Math.Max(1, x.Quantity), WeightKg = Math.Max(0, x.WeightKg),
        RequiresLoadingSpace = x.RequiresLoadingSpace,
        WidthMm = Math.Max(0, x.WidthMm), DepthMm = Math.Max(0, x.DepthMm), HeightMm = Math.Max(0, x.HeightMm)
    };
}




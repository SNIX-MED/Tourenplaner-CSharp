using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.Views.Dialogs;
using Tourenplaner.CSharp.App.ViewModels.Commands;
using Tourenplaner.CSharp.Application.Abstractions;
using Tourenplaner.CSharp.Application.Common;
using Tourenplaner.CSharp.Application.Services;
using Tourenplaner.CSharp.Domain.Models;
using Tourenplaner.CSharp.Infrastructure.Repositories.Parity;

namespace Tourenplaner.CSharp.App.ViewModels.Sections;

public sealed class ToursSectionViewModel : SectionViewModelBase
{
    private const string PauseStopKind = "pause";
    private const string PauseStopIdPrefix = "pause:";
    private const string ManualStopKind = "manual";
    private const string ManualStopIdPrefix = "manual:";
    private const int DefaultPauseMinutes = 15;
    private static readonly CultureInfo UiCulture = CultureInfo.GetCultureInfo("de-CH");
    private readonly ITourRecordStore _tourRepository;
    private readonly IOrderRepository _orderRepository;
    private readonly IOrderMutationRepository? _orderMutationRepository;
    private readonly IEmployeeDataStore _employeeRepository;
    private readonly IVehicleDataStore _vehicleRepository;
    private readonly IAppSettingsStore _settingsRepository;
    private readonly ITourRecordMutationStore? _tourMutationStore;
    private readonly AppDataSyncService _dataSyncService;
    private readonly TourScheduleService _scheduleService;
    private readonly TourConflictService _conflictService;
    private readonly RouteOptimizationService _routeOptimizationService;
    private VehicleDataRecord _vehicleData = new();

    private readonly List<TourRecord> _loadedTours = new();
    private readonly Dictionary<string, Order> _ordersById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _vehicleLabelsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _trailerLabelsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _employeeLabelsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<int, Task>? _openTourOnMapAsync;
    private readonly Func<Task>? _openMapAsync;
    private readonly Guid _instanceId = Guid.NewGuid();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private bool _editorSyncInProgress;
    private bool _dateFilterSyncInProgress;
    private bool _isFromDatePopupOpen;
    private bool _isToDatePopupOpen;
    private DateTime _fromCalendarMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime _toCalendarMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private string _fromMonthDisplayText = string.Empty;
    private string _toMonthDisplayText = string.Empty;
    private DateFilterCalendarDayItem? _selectedFromCalendarDay;
    private DateFilterCalendarDayItem? _selectedToCalendarDay;

    private string _statusText = "Lade Touren...";
    private string _editorDate = string.Empty;
    private string _editorStartTime = "08:00";
    private string _editorConflictText = string.Empty;
    private string _fromDateText = string.Empty;
    private string _toDateText = string.Empty;
    private DateTime? _fromDate;
    private DateTime? _toDate;
    private string _filterInfoText = "Alle Touren | Treffer: 0";
    private string _searchText = string.Empty;
    private string _selectedTourLoadSummaryText = string.Empty;
    private string _selectedTourStatusText = "Keine Tour ausgewählt";
    private string _selectedTourTimeText = "-";
    private string _selectedTourDistanceText = "-";
    private string _selectedTourDurationText = "-";
    private string _selectedTourServiceTimeText = "-";
    private string _selectedTourWebfleetText = "Nicht gesendet";
    private string _selectedTourTotalWeightValueText = "0 kg";
    private string _selectedTourCapacityValueText = "-";
    private string _selectedTourCapacityPercentText = string.Empty;
    private string _selectedTourVehicleAssignmentText = "-";
    private string _selectedTourEmployeeText = "–";
    private string _dragPreviewEtaText = string.Empty;
    private string _dragPreviewDurationText = string.Empty;
    private string _dragPreviewDistanceText = string.Empty;
    private string _lastDragPreviewSignature = string.Empty;
    private int _trafficBufferPercentFrom0500To0730 = AppSettings.DefaultTrafficBufferPercentFrom0500To0730;
    private int _trafficBufferPercentFrom0730To0900 = AppSettings.DefaultTrafficBufferPercentFrom0730To0900;
    private int _trafficBufferPercentFrom0900To1530 = AppSettings.DefaultTrafficBufferPercentFrom0900To1530;
    private int _trafficBufferPercentFrom1530To1830 = AppSettings.DefaultTrafficBufferPercentFrom1530To1830;
    private LookupItem? _selectedVehicle;
    private LookupItem? _selectedTrailer;
    private TourOverviewItem? _selectedTour;
    private TourStopOverviewItem? _selectedTourStop;
    private bool _showArchivedTours;
    private bool _showCalendarLayout;
    private bool _isToursFilterPanelVisible;
    private bool _showOnlyToursWithWarnings;
    private Func<int> _getMapLoadedTourId = static () => 0;
    private Func<bool> _isMapLoadedTourEditing = static () => false;
    private Func<int, IReadOnlyDictionary<string, TourTimingPreview>> _getMapTimingPreview =
        static _ => new Dictionary<string, TourTimingPreview>(StringComparer.OrdinalIgnoreCase);

    public ToursSectionViewModel(
        ITourRecordStore tourRepository,
        IOrderRepository orderRepository,
        IEmployeeDataStore employeeRepository,
        IVehicleDataStore vehicleRepository,
        IAppSettingsStore settingsRepository,
        Func<int, Task>? openTourOnMapAsync = null,
        AppDataSyncService? dataSyncService = null,
        Func<Task>? openMapAsync = null)
        : base("Tours", "Tour creation, stop sequencing, ETA/ETD and assignment conflict checks.")
    {
        _tourRepository = tourRepository;
        _orderRepository = orderRepository;
        _orderMutationRepository = orderRepository as IOrderMutationRepository;
        _employeeRepository = employeeRepository;
        _vehicleRepository = vehicleRepository;
        _settingsRepository = settingsRepository;
        _tourMutationStore = tourRepository as ITourRecordMutationStore;
        _dataSyncService = dataSyncService ?? new AppDataSyncService();
        _scheduleService = new TourScheduleService(
            AppSettings.DefaultTrafficBufferPercentFrom0500To0730,
            AppSettings.DefaultTrafficBufferPercentFrom0730To0900,
            AppSettings.DefaultTrafficBufferPercentFrom0900To1530,
            AppSettings.DefaultTrafficBufferPercentFrom1530To1830);
        _conflictService = new TourConflictService(_scheduleService);
        _routeOptimizationService = new RouteOptimizationService();
        _openTourOnMapAsync = openTourOnMapAsync;
        _openMapAsync = openMapAsync;

        RefreshCommand = new AsyncCommand(RefreshAsync);
        RecalculateCommand = new AsyncCommand(RecalculateAndSaveAsync, () => SelectedTour is not null);
        ConfirmAddressReviewCommand = new AsyncCommand(ConfirmAddressReviewAsync);
        SaveAssignmentCommand = new AsyncCommand(SaveSelectedAssignmentAsync, () => SelectedTour is not null && !IsTourLockedByMap(SelectedTour.TourId));
        SaveFullStatusCommand = new AsyncCommand(SaveFullStatusAsync, () => SelectedTour is not null && !IsTourLockedByMap(SelectedTour.TourId));
        OpenTourOnMapCommand = new AsyncCommand(OpenSelectedTourOnMapAsync, () => SelectedTour is not null);
        EditTourOnMapCommand = new AsyncCommand(OpenSelectedTourOnMapForEditAsync, () => SelectedTour is not null);
        ApplyDateFilterCommand = new DelegateCommand(ApplyDateFilter);
        FilterTodayCommand = new DelegateCommand(SetTodayFilter);
        FilterTomorrowCommand = new DelegateCommand(SetTomorrowFilter);
        FilterThisWeekCommand = new DelegateCommand(SetWeekFilter);
        ResetDateFilterCommand = new DelegateCommand(ResetDateFilter);
        ToggleFromDatePopupCommand = new DelegateCommand(ToggleFromDatePopup);
        ToggleToDatePopupCommand = new DelegateCommand(ToggleToDatePopup);
        PreviousFromMonthCommand = new DelegateCommand(ShowPreviousFromMonth);
        NextFromMonthCommand = new DelegateCommand(ShowNextFromMonth);
        PreviousToMonthCommand = new DelegateCommand(ShowPreviousToMonth);
        NextToMonthCommand = new DelegateCommand(ShowNextToMonth);
        DeleteTourCommand = new AsyncCommand(DeleteSelectedToursAsync, CanModifySelectedTours);
        ToggleArchiveTourCommand = new AsyncCommand(ToggleArchiveSelectedToursAsync, CanModifySelectedTours);
        ShowActiveToursCommand = new DelegateCommand(() => ShowArchivedTours = false);
        ShowArchivedToursCommand = new DelegateCommand(() => ShowArchivedTours = true);
        ShowListLayoutCommand = new DelegateCommand(() => ShowCalendarLayout = false);
        ShowCalendarLayoutCommand = new DelegateCommand(() => ShowCalendarLayout = true);
        ToggleLayoutCommand = new DelegateCommand(() => ShowCalendarLayout = !ShowCalendarLayout);
        ToggleWarningsFilterCommand = new DelegateCommand(() => ShowOnlyToursWithWarnings = !ShowOnlyToursWithWarnings);
        EditSelectedTourStopStayMinutesCommand = new AsyncCommand(EditSelectedTourStopStayMinutesAsync, CanModifySelectedTourStop);
        RemoveSelectedTourStopCommand = new AsyncCommand(RemoveSelectedTourStopAsync, CanModifySelectedTourStop);
        EditSelectedTourStopOrderCommand = new AsyncCommand(EditSelectedTourStopOrderAsync, CanModifySelectedTourStop);
        RebuildFromCalendarDays();
        RebuildToCalendarDays();
        _dataSyncService.DataChanged += OnDataChanged;
        _ = RefreshAsync();
    }

    public ObservableCollection<TourOverviewItem> Tours { get; } = new();
    public ObservableCollection<TourOverviewItem> SelectedTours { get; } = new();

    public ObservableCollection<TourStopOverviewItem> SelectedTourStops { get; } = new();

    public ObservableCollection<TourWarningDisplayItem> SelectedTourWarnings { get; } = new();

    public ObservableCollection<TourCalendarDayGroupItem> CalendarDayGroups { get; } = new();

    public ObservableCollection<LookupItem> AvailableVehicles { get; } = new();

    public ObservableCollection<LookupItem> AvailableTrailers { get; } = new();

    public ObservableCollection<SelectableEmployeeItem> AvailableEmployees { get; } = new();

    public ICommand RefreshCommand { get; }

    public ICommand RecalculateCommand { get; }
    public ICommand ConfirmAddressReviewCommand { get; }
    public bool HasSelectedTourAddressReview => _loadedTours.Any(t => t.Id == SelectedTour?.TourId && t.AddressReviewOrderIds.Count > 0);

    private async Task ConfirmAddressReviewAsync()
    {
        if (SelectedTour is null || !EnsureTourCanBeModified(SelectedTour.TourId)) return;
        var tour = (await _tourRepository.LoadAsync()).FirstOrDefault(t => t.Id == SelectedTour.TourId);
        if (tour is null || tour.AddressReviewOrderIds.Count == 0) return;
        var tourBeforeReview = System.Text.Json.JsonSerializer.Serialize(tour);
        var snapshotTour = TourReconciliationPersistenceService.CreateSnapshot([tour]);
        var orders = (await _orderRepository.GetAllAsync()).ToList();
        var destinationsBeforeReview = TourAddressReviewService.DestinationSnapshot(snapshotTour, orders);
        var reconciliation = TourOrderReferenceService.ReconcileActiveToursWithOrders(new List<TourRecord> { tour }, orders);
        if (tour.IsArchived || reconciliation.DeletedTourIds.Contains(tour.Id))
        {
            StatusText = "Die Tour ist nicht mehr aktiv. Die Tourübersicht wird aktualisiert.";
            await RefreshAsync();
            return;
        }
        await TourAddressReviewService.RecalculateAsync(tour, orders, await _settingsRepository.LoadAsync(),
            await _vehicleRepository.LoadAsync(), LocalUserSessionService.CurrentUserName);
        if (!string.IsNullOrEmpty(tour.AddressReviewRoutingError))
        {
            AppMessageBox.Show(tour.AddressReviewRoutingError, "Fahrtziel prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (AppMessageBox.Show("Lieferadressen, Route und Zeiten dieser Tour sind geprüft?\n\nBetroffene Aufträge: " +
                string.Join(", ", tour.AddressReviewOrderIds), "Adressänderung geprüft", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (!EnsureTourCanBeModified(tour.Id)) return;
        tour.AddressReviewOrderIds.Clear();
        var originalTours = await _tourRepository.LoadAsync();
        var currentTour = originalTours.FirstOrDefault(t => t.Id == tour.Id);
        if (currentTour is null || System.Text.Json.JsonSerializer.Serialize(currentTour) != tourBeforeReview ||
            TourAddressReviewService.DestinationSnapshot(snapshotTour, await _orderRepository.GetAllAsync()) != destinationsBeforeReview)
        {
            await HandleConcurrencyConflictAsync(tour.Id);
            return;
        }
        var updatedTours = originalTours.Select(t => t.Id == tour.Id ? tour : t).ToList();
        try
        {
            await TourReconciliationPersistenceService.SaveAsync(_tourRepository, originalTours, updatedTours,
                new TourOrderReferenceReconciliationResult(0, [tour.Id], [], []));
        }
        catch (ConcurrencyConflictException)
        {
            await HandleConcurrencyConflictAsync(tour.Id);
            return;
        }
        _dataSyncService.PublishTours(_instanceId);
        await RefreshAsync();
    }

    public ICommand SaveAssignmentCommand { get; }

    public ICommand ApplyDateFilterCommand { get; }

    public ICommand FilterTodayCommand { get; }

    public ICommand FilterTomorrowCommand { get; }

    public ICommand FilterThisWeekCommand { get; }

    public ICommand ResetDateFilterCommand { get; }

    public ICommand DeleteTourCommand { get; }

    public ICommand ToggleArchiveTourCommand { get; }

    public ICommand ShowActiveToursCommand { get; }

    public ICommand ShowArchivedToursCommand { get; }

    public ICommand ShowListLayoutCommand { get; }

    public ICommand ShowCalendarLayoutCommand { get; }

    public ICommand ToggleLayoutCommand { get; }

    public ICommand ToggleWarningsFilterCommand { get; }

    public ICommand EditSelectedTourStopStayMinutesCommand { get; }

    public ICommand RemoveSelectedTourStopCommand { get; }

    public ICommand EditSelectedTourStopOrderCommand { get; }

    public ICommand SaveFullStatusCommand { get; }
    private bool _editorIsFull;
    public bool EditorIsFull { get => _editorIsFull; set => SetProperty(ref _editorIsFull, value); }
    internal Func<TourRecord?, bool> ConfirmFullTourWarning { get; set; } = tour => TourFullWarning.Confirm(tour);

    public async Task SaveFullStatusAsync()
    {
        var selected = SelectedTour;
        if (selected is null || !EnsureTourCanBeModified(selected.TourId)) return;
        // Capture the editor before awaiting: selection and remote reloads can change it.
        var isFull = EditorIsFull;
        var attempt = await CollaborationSessionService.TryAcquireResourceAsync("tour", selected.TourId.ToString(CultureInfo.InvariantCulture));
        using var lease = attempt.Lease;
        if (lease is null)
        {
            StatusText = $"Die Tour wird aktuell von {attempt.Result.LockedByUserName} bearbeitet.";
            ToastNotificationService.ShowInfo(StatusText);
            return;
        }
        if (!EnsureTourCanBeModified(selected.TourId)) return;
        var target = _loadedTours.FirstOrDefault(t => t.Id == selected.TourId);
        if (target is null) return;
        // A refreshed record must not silently receive edits made against an older version.
        if (!ReferenceEquals(target, selected.Source))
        {
            StatusText = "Die Tour wurde zwischenzeitlich aktualisiert. Bitte die Markierung erneut prüfen und speichern.";
            ToastNotificationService.ShowInfo(StatusText);
            return;
        }
        var previous = (target.IsFull, target.FullReason, target.FullNote);
        target.IsFull = isFull;
        try
        {
            if (!await SaveTourAsync(target))
            {
                (target.IsFull, target.FullReason, target.FullNote) = previous;
                return;
            }
        }
        catch
        {
            (target.IsFull, target.FullReason, target.FullNote) = previous;
            throw;
        }
        _dataSyncService.PublishTours(_instanceId, target.Id.ToString(CultureInfo.InvariantCulture), target.Id.ToString(CultureInfo.InvariantCulture));
        await RefreshAsync();
    }

    public ICommand OpenTourOnMapCommand { get; }

    public ICommand EditTourOnMapCommand { get; }

    public ICommand ToggleFromDatePopupCommand { get; }

    public ICommand ToggleToDatePopupCommand { get; }

    public ICommand PreviousFromMonthCommand { get; }

    public ICommand NextFromMonthCommand { get; }

    public ICommand PreviousToMonthCommand { get; }

    public ICommand NextToMonthCommand { get; }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool IsSelectedTourLockedByMap => SelectedTour is not null && IsTourLockedByMap(SelectedTour.TourId);

    public string SelectedTourMapLockText => IsSelectedTourLockedByMap
        ? "Diese Tour wird aktuell im Karten-Tab bearbeitet. Änderungen sind hier vorübergehend gesperrt."
        : string.Empty;

    public void ConfigureMapLoadedTourProvider(Func<int> provider, Func<bool>? isEditingProvider = null)
    {
        _getMapLoadedTourId = provider ?? (static () => 0);
        _isMapLoadedTourEditing = isEditingProvider ?? (static () => false);
        NotifyMapLoadedTourChanged();
    }

    public void ConfigureMapTimingPreviewProvider(Func<int, IReadOnlyDictionary<string, TourTimingPreview>> provider)
    {
        _getMapTimingPreview = provider ??
            (static _ => new Dictionary<string, TourTimingPreview>(StringComparer.OrdinalIgnoreCase));
    }

    public void NotifyMapLoadedTourChanged()
    {
        if (SelectedTour is not null && IsTourLockedByMap(SelectedTour.TourId))
        {
            LoadSelectedTourStops();
        }

        OnPropertyChanged(nameof(IsSelectedTourLockedByMap));
        OnPropertyChanged(nameof(SelectedTourMapLockText));
        RaiseCommandStates();
    }

    public bool ShowArchivedTours
    {
        get => _showArchivedTours;
        set
        {
            if (!SetProperty(ref _showArchivedTours, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ShowActiveTours));
            RebuildTourRowsWithCurrentFilter(keepSelectionTourId: SelectedTour?.TourId);
        }
    }

    public bool ShowActiveTours => !ShowArchivedTours;

    public bool ShowCalendarLayout
    {
        get => _showCalendarLayout;
        set
        {
            if (!SetProperty(ref _showCalendarLayout, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ShowListLayout));
            OnPropertyChanged(nameof(LayoutToggleButtonText));
        }
    }

    public bool ShowListLayout => !ShowCalendarLayout;

    public string LayoutToggleButtonText => ShowCalendarLayout ? "Listenansicht" : "Tourenansicht";

    public bool IsToursFilterPanelVisible
    {
        get => _isToursFilterPanelVisible;
        set => SetProperty(ref _isToursFilterPanelVisible, value);
    }

    public bool ShowOnlyToursWithWarnings
    {
        get => _showOnlyToursWithWarnings;
        set
        {
            if (SetProperty(ref _showOnlyToursWithWarnings, value))
            {
                RebuildTourRowsWithCurrentFilter(keepSelectionTourId: SelectedTour?.TourId);
            }
        }
    }

    public string ToggleArchiveTourButtonText => SelectedTour?.Source.IsArchived == true ? "Tour reaktivieren" : "Tour archivieren";

    public string EditorDate
    {
        get => _editorDate;
        set
        {
            if (SetProperty(ref _editorDate, value))
            {
                UpdateEditorConflictPreview();
            }
        }
    }

    public string EditorStartTime
    {
        get => _editorStartTime;
        set
        {
            if (SetProperty(ref _editorStartTime, value))
            {
                UpdateEditorConflictPreview();
            }
        }
    }

    public LookupItem? SelectedVehicle
    {
        get => _selectedVehicle;
        set
        {
            if (SetProperty(ref _selectedVehicle, value))
            {
                UpdateEditorConflictPreview();
                UpdateSelectedTourSummary();
            }
        }
    }

    public LookupItem? SelectedTrailer
    {
        get => _selectedTrailer;
        set
        {
            if (SetProperty(ref _selectedTrailer, value))
            {
                UpdateEditorConflictPreview();
                UpdateSelectedTourSummary();
            }
        }
    }

    public string EditorConflictText
    {
        get => _editorConflictText;
        private set => SetProperty(ref _editorConflictText, value);
    }

    public string DragPreviewEtaText
    {
        get => _dragPreviewEtaText;
        private set => SetProperty(ref _dragPreviewEtaText, value);
    }

    public string DragPreviewDurationText
    {
        get => _dragPreviewDurationText;
        private set => SetProperty(ref _dragPreviewDurationText, value);
    }

    public string DragPreviewDistanceText
    {
        get => _dragPreviewDistanceText;
        private set => SetProperty(ref _dragPreviewDistanceText, value);
    }

    public bool HasDragPreview => !string.IsNullOrWhiteSpace(DragPreviewEtaText);

    public string FromDateText
    {
        get => _fromDateText;
        set
        {
            if (!SetProperty(ref _fromDateText, value))
            {
                return;
            }

            if (_dateFilterSyncInProgress)
            {
                return;
            }

            _dateFilterSyncInProgress = true;
            try
            {
                var parsed = ParseDate(value);
                if (_fromDate != parsed)
                {
                    _fromDate = parsed;
                    OnPropertyChanged(nameof(FromDate));
                    OnPropertyChanged(nameof(FromDateDisplayText));
                    if (parsed.HasValue)
                    {
                        _fromCalendarMonth = new DateTime(parsed.Value.Year, parsed.Value.Month, 1);
                    }

                    RebuildFromCalendarDays();
                    ApplyDateFilter();
                }
            }
            finally
            {
                _dateFilterSyncInProgress = false;
            }
        }
    }

    public string ToDateText
    {
        get => _toDateText;
        set
        {
            if (!SetProperty(ref _toDateText, value))
            {
                return;
            }

            if (_dateFilterSyncInProgress)
            {
                return;
            }

            _dateFilterSyncInProgress = true;
            try
            {
                var parsed = ParseDate(value);
                if (_toDate != parsed)
                {
                    _toDate = parsed;
                    OnPropertyChanged(nameof(ToDate));
                    OnPropertyChanged(nameof(ToDateDisplayText));
                    if (parsed.HasValue)
                    {
                        _toCalendarMonth = new DateTime(parsed.Value.Year, parsed.Value.Month, 1);
                    }

                    RebuildToCalendarDays();
                    ApplyDateFilter();
                }
            }
            finally
            {
                _dateFilterSyncInProgress = false;
            }
        }
    }

    public DateTime? FromDate
    {
        get => _fromDate;
        set
        {
            var normalized = value?.Date;
            if (_fromDate == normalized)
            {
                return;
            }

            _fromDate = normalized;
            OnPropertyChanged();

            if (_dateFilterSyncInProgress)
            {
                return;
            }

            _dateFilterSyncInProgress = true;
            try
            {
                var text = normalized.HasValue
                    ? normalized.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
                    : string.Empty;
                if (_fromDateText != text)
                {
                    _fromDateText = text;
                    OnPropertyChanged(nameof(FromDateText));
                }
            }
            finally
            {
                _dateFilterSyncInProgress = false;
            }

            OnPropertyChanged(nameof(FromDateDisplayText));
            if (normalized.HasValue)
            {
                _fromCalendarMonth = new DateTime(normalized.Value.Year, normalized.Value.Month, 1);
            }

            RebuildFromCalendarDays();
            ApplyDateFilter();
        }
    }

    public DateTime? ToDate
    {
        get => _toDate;
        set
        {
            var normalized = value?.Date;
            if (_toDate == normalized)
            {
                return;
            }

            _toDate = normalized;
            OnPropertyChanged();

            if (_dateFilterSyncInProgress)
            {
                return;
            }

            _dateFilterSyncInProgress = true;
            try
            {
                var text = normalized.HasValue
                    ? normalized.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
                    : string.Empty;
                if (_toDateText != text)
                {
                    _toDateText = text;
                    OnPropertyChanged(nameof(ToDateText));
                }
            }
            finally
            {
                _dateFilterSyncInProgress = false;
            }

            OnPropertyChanged(nameof(ToDateDisplayText));
            if (normalized.HasValue)
            {
                _toCalendarMonth = new DateTime(normalized.Value.Year, normalized.Value.Month, 1);
            }

            RebuildToCalendarDays();
            ApplyDateFilter();
        }
    }

    public string FromDateDisplayText => FromDate?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "Von";

    public string ToDateDisplayText => ToDate?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "Bis";

    public bool IsFromDatePopupOpen
    {
        get => _isFromDatePopupOpen;
        set => SetProperty(ref _isFromDatePopupOpen, value);
    }

    public bool IsToDatePopupOpen
    {
        get => _isToDatePopupOpen;
        set => SetProperty(ref _isToDatePopupOpen, value);
    }

    public string FromMonthDisplayText
    {
        get => _fromMonthDisplayText;
        private set => SetProperty(ref _fromMonthDisplayText, value);
    }

    public string ToMonthDisplayText
    {
        get => _toMonthDisplayText;
        private set => SetProperty(ref _toMonthDisplayText, value);
    }

    public ObservableCollection<DateFilterCalendarDayItem> FromCalendarDays { get; } = new();

    public ObservableCollection<DateFilterCalendarDayItem> ToCalendarDays { get; } = new();

    public DateFilterCalendarDayItem? SelectedFromCalendarDay
    {
        get => _selectedFromCalendarDay;
        set
        {
            if (!SetProperty(ref _selectedFromCalendarDay, value) || value is null)
            {
                return;
            }

            FromDate = value.Date;
            IsFromDatePopupOpen = false;
            _selectedFromCalendarDay = null;
            OnPropertyChanged();
        }
    }

    public DateFilterCalendarDayItem? SelectedToCalendarDay
    {
        get => _selectedToCalendarDay;
        set
        {
            if (!SetProperty(ref _selectedToCalendarDay, value) || value is null)
            {
                return;
            }

            ToDate = value.Date;
            IsToDatePopupOpen = false;
            _selectedToCalendarDay = null;
            OnPropertyChanged();
        }
    }

    public string FilterInfoText
    {
        get => _filterInfoText;
        private set => SetProperty(ref _filterInfoText, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                RebuildTourRowsWithCurrentFilter(keepSelectionTourId: SelectedTour?.TourId);
            }
        }
    }

    public string SelectedTourStatusText
    {
        get => _selectedTourStatusText;
        private set => SetProperty(ref _selectedTourStatusText, value);
    }

    public string SelectedTourTimeText
    {
        get => _selectedTourTimeText;
        private set => SetProperty(ref _selectedTourTimeText, value);
    }

    public string SelectedTourDistanceText
    {
        get => _selectedTourDistanceText;
        private set => SetProperty(ref _selectedTourDistanceText, value);
    }

    public string SelectedTourDurationText
    {
        get => _selectedTourDurationText;
        private set => SetProperty(ref _selectedTourDurationText, value);
    }

    public string SelectedTourServiceTimeText
    {
        get => _selectedTourServiceTimeText;
        private set => SetProperty(ref _selectedTourServiceTimeText, value);
    }

    public string SelectedTourWebfleetText
    {
        get => _selectedTourWebfleetText;
        private set => SetProperty(ref _selectedTourWebfleetText, value);
    }

    public string SelectedTourTotalWeightValueText
    {
        get => _selectedTourTotalWeightValueText;
        private set => SetProperty(ref _selectedTourTotalWeightValueText, value);
    }

    public string SelectedTourCapacityValueText
    {
        get => _selectedTourCapacityValueText;
        private set => SetProperty(ref _selectedTourCapacityValueText, value);
    }

    public string SelectedTourCapacityPercentText
    {
        get => _selectedTourCapacityPercentText;
        private set => SetProperty(ref _selectedTourCapacityPercentText, value);
    }

    public string SelectedTourVehicleAssignmentText
    {
        get => _selectedTourVehicleAssignmentText;
        private set => SetProperty(ref _selectedTourVehicleAssignmentText, value);
    }

    public string SelectedTourEmployeeText
    {
        get => _selectedTourEmployeeText;
        private set => SetProperty(ref _selectedTourEmployeeText, value);
    }

    public bool HasSelectedTourWarnings => SelectedTourWarnings.Count > 0;

    public string SelectedTourLoadSummaryText
    {
        get => _selectedTourLoadSummaryText;
        private set => SetProperty(ref _selectedTourLoadSummaryText, value);
    }

    public TourOverviewItem? SelectedTour
    {
        get => _selectedTour;
        set
        {
            if (SetProperty(ref _selectedTour, value))
            {
                ClearDragReorderPreview();
                LoadSelectedTourStops();
                SyncEditorFromSelection();
                UpdateSelectedTourSummary();
                OnPropertyChanged(nameof(ToggleArchiveTourButtonText));
                OnPropertyChanged(nameof(IsSelectedTourLockedByMap));
                OnPropertyChanged(nameof(SelectedTourMapLockText));
                RaiseCommandStates();
            }
        }
    }

    public void UpdateSelectedTours(IEnumerable<TourOverviewItem> tours)
    {
        SelectedTours.Clear();
        foreach (var tour in tours)
        {
            SelectedTours.Add(tour);
        }

        if (SelectedTours.Count > 0 && (SelectedTour is null || !SelectedTours.Contains(SelectedTour)))
        {
            SelectedTour = SelectedTours.Last();
        }

        RaiseCommandStates();
    }

    public TourStopOverviewItem? SelectedTourStop
    {
        get => _selectedTourStop;
        set
        {
            if (SetProperty(ref _selectedTourStop, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public async Task RefreshAsync()
        => await RefreshAsync(maintainData: true);

    private async Task RefreshAsync(bool maintainData)
    {
        await _refreshGate.WaitAsync();
        try
        {
            await RefreshCoreAsync(maintainData);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task RefreshCoreAsync(bool maintainData = true)
    {
        await LoadReferenceDataAsync();
        var settings = await _settingsRepository.LoadAsync();
        var userPreference = settings.ResolveUserPreference(AppSettings.NormalizeUserName(LocalUserSessionService.CurrentUserName));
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
        _scheduleService.SetTrafficBufferPercentProfile(
            _trafficBufferPercentFrom0500To0730,
            _trafficBufferPercentFrom0730To0900,
            _trafficBufferPercentFrom0900To1530,
            _trafficBufferPercentFrom1530To1830);
        var orders = await _orderRepository.GetAllAsync();
        _ordersById.Clear();
        foreach (var order in orders.Where(x => !string.IsNullOrWhiteSpace(x.Id)))
        {
            _ordersById[order.Id.Trim()] = order;
        }

        var loadedTours = await _tourRepository.LoadAsync();
        var originalTours = TourReconciliationPersistenceService.CreateSnapshot(loadedTours);
        _loadedTours.Clear();
        _loadedTours.AddRange(loadedTours
            .GroupBy(tour => tour.Id)
            .Select(group => group.First()));
        var tourReconciliation = maintainData
            ? TourOrderReferenceService.ReconcileActiveToursWithOrders(_loadedTours, _ordersById.Values)
            : new TourOrderReferenceReconciliationResult(0, [], [], []);
        foreach (var changedTourId in tourReconciliation.RescheduledTourIds)
        {
            var changedTour = _loadedTours.FirstOrDefault(x => x.Id == changedTourId);
            if (changedTour is not null)
            {
                _scheduleService.ApplySchedule(changedTour);
            }
        }

        var companyStopsNormalized = maintainData && NormalizeCompanyStops(_loadedTours, settings);
        if (tourReconciliation.HasChanges || companyStopsNormalized)
        {
            await TourReconciliationPersistenceService.SaveAsync(_tourRepository, originalTours, _loadedTours, tourReconciliation);
            _dataSyncService.PublishTours(_instanceId);
        }

        RebuildTourRowsWithCurrentFilter(keepSelectionTourId: SelectedTour?.TourId);
        RaiseCommandStates();
    }

    public async Task RecalculateAndSaveAsync()
    {
        if (SelectedTour is null)
        {
            StatusText = "Bitte zuerst eine Tour auswählen.";
            return;
        }

        var loadedTourId = _getMapLoadedTourId();
        if (loadedTourId > 0 && _isMapLoadedTourEditing())
        {
            if (loadedTourId == SelectedTour.TourId && _openMapAsync is not null)
            {
                StatusText = "Die Tour ist bereits auf der Karte berechnet und geöffnet.";
                await _openMapAsync();
                return;
            }

            ShowMapEditLockNotice();
            return;
        }

        if (_openTourOnMapAsync is null)
        {
            StatusText = "Die Routenberechnung konnte nicht geöffnet werden.";
            ToastNotificationService.ShowInfo(StatusText);
            return;
        }

        var tourId = SelectedTour.TourId;
        StatusText = $"Tour {tourId} wird auf der Karte neu berechnet.";
        await _openTourOnMapAsync(tourId);
    }

    public async Task SaveSelectedAssignmentAsync()
    {
        if (SelectedTour is null)
        {
            return;
        }

        if (!EnsureTourCanBeModified(SelectedTour.TourId))
        {
            return;
        }

        var target = _loadedTours.FirstOrDefault(t => t.Id == SelectedTour.TourId);
        if (target is null)
        {
            return;
        }

        var originalAssignment = CaptureAssignment(target);

        target.Date = (EditorDate ?? string.Empty).Trim();
        target.StartTime = (EditorStartTime ?? string.Empty).Trim();
        target.VehicleId = SelectedVehicle?.Id;
        target.TrailerId = SelectedTrailer?.Id;
        target.EmployeeIds = AvailableEmployees
            .Where(e => e.IsSelected)
            .Select(e => e.Id)
            .ToList();

        var availabilityError = await BuildAvailabilityErrorAsync(
            target.Date,
            target.StartTime,
            target.VehicleId,
            target.TrailerId,
            target.SecondaryVehicleId,
            target.SecondaryTrailerId,
            target.EmployeeIds, target.AdditionalVehicles);
        if (!string.IsNullOrWhiteSpace(availabilityError))
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(availabilityError, "Ausfall prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            RestoreAssignment(target, originalAssignment);
            return;
        }

        if (!ConfirmPlanningWarnings(_loadedTours, target.Id))
        {
            RestoreAssignment(target, originalAssignment);
            return;
        }

        _scheduleService.ApplySchedule(target);
        if (!await SaveTourAsync(target))
        {
            return;
        }
        _dataSyncService.PublishTours(_instanceId, target.Id.ToString(CultureInfo.InvariantCulture), target.Id.ToString(CultureInfo.InvariantCulture));
        await RefreshAsync();
    }

    private void ApplyDateFilter()
    {
        RebuildTourRowsWithCurrentFilter(keepSelectionTourId: SelectedTour?.TourId);
    }

    private void ToggleFromDatePopup()
    {
        ToggleDatePopup(isFrom: true);
    }

    private void ToggleToDatePopup()
    {
        ToggleDatePopup(isFrom: false);
    }

    private void ShowPreviousFromMonth()
    {
        ShiftCalendarMonth(isFrom: true, monthDelta: -1);
    }

    private void ShowNextFromMonth()
    {
        ShiftCalendarMonth(isFrom: true, monthDelta: 1);
    }

    private void ShowPreviousToMonth()
    {
        ShiftCalendarMonth(isFrom: false, monthDelta: -1);
    }

    private void ShowNextToMonth()
    {
        ShiftCalendarMonth(isFrom: false, monthDelta: 1);
    }

    private void SetTodayFilter()
    {
        var today = DateTime.Today;
        SetDateFilter(today, today);
    }

    private void SetTomorrowFilter()
    {
        var tomorrow = DateTime.Today.AddDays(1);
        SetDateFilter(tomorrow, tomorrow);
    }

    private void SetWeekFilter()
    {
        var today = DateTime.Today;
        var offset = (7 + ((int)today.DayOfWeek - (int)DayOfWeek.Monday)) % 7;
        var start = today.AddDays(-offset);
        var end = start.AddDays(6);
        SetDateFilter(start, end);
    }

    private void ResetDateFilter()
    {
        SetDateFilter(null, null);
    }

    public async Task FocusTourAsync(int tourId, bool revealIfFiltered = false)
    {
        var match = Tours.FirstOrDefault(t => t.TourId == tourId);
        if (match is null)
        {
            await RefreshAsync();
            match = Tours.FirstOrDefault(t => t.TourId == tourId);
        }

        var filtersWereReset = false;
        if (match is null && revealIfFiltered)
        {
            var source = _loadedTours.FirstOrDefault(t => t.Id == tourId);
            if (source is not null)
            {
                ShowArchivedTours = source.IsArchived;
                SearchText = string.Empty;
                ShowOnlyToursWithWarnings = false;
                FromDate = null;
                ToDate = null;
                RebuildTourRowsWithCurrentFilter(keepSelectionTourId: tourId);
                match = Tours.FirstOrDefault(t => t.TourId == tourId);
                filtersWereReset = match is not null;
            }
        }

        if (match is not null)
        {
            SelectedTour = match;
            if (filtersWereReset)
            {
                StatusText = $"Filter wurden zurückgesetzt, damit {match.Name} angezeigt werden kann.";
            }
        }
    }

    public void ClearTourSelection()
    {
        SelectedTours.Clear();
        SelectedTour = null;
    }

    public async Task FocusDateAsync(DateTime date, int? preferredTourId = null)
    {
        if (_loadedTours.Count == 0)
        {
            await RefreshAsync();
        }

        var dayText = date.Date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        FromDateText = dayText;
        ToDateText = dayText;
        RebuildTourRowsWithCurrentFilter(keepSelectionTourId: preferredTourId);

        if (preferredTourId.HasValue)
        {
            var preferred = Tours.FirstOrDefault(t => t.TourId == preferredTourId.Value);
            if (preferred is not null)
            {
                SelectedTour = preferred;
                return;
            }
        }

        SelectedTour = Tours.FirstOrDefault();
    }

    public async Task<bool> MoveStopWithinSelectedTourAsync(
        TourStopOverviewItem sourceItem,
        TourStopOverviewItem? targetItem,
        bool insertAfterTarget)
    {
        if (sourceItem.Source is null ||
            sourceItem.IsCompanyStop ||
            SelectedTour?.Source is null)
        {
            return false;
        }

        if (!EnsureTourCanBeModified(SelectedTour.TourId))
        {
            return false;
        }

        var tour = _loadedTours.FirstOrDefault(x => x.Id == SelectedTour.TourId);
        if (tour is null)
        {
            return false;
        }

        var beforeMetrics = BuildTourOrderMetrics(tour);
        if (!TryBuildReorderedStops(tour, sourceItem.Source, targetItem?.Source, insertAfterTarget, out var reorderedStops))
        {
            return false;
        }

        tour.Stops = reorderedStops;
        _scheduleService.ApplySchedule(tour);

        if (!await SaveTourAsync(tour))
        {
            return false;
        }
        _dataSyncService.PublishTours(_instanceId, tour.Id.ToString(CultureInfo.InvariantCulture), tour.Id.ToString(CultureInfo.InvariantCulture));

        RebuildTourRowsWithCurrentFilter(keepSelectionTourId: tour.Id);
        ClearDragReorderPreview();

        var afterMetrics = BuildTourOrderMetrics(tour);
        var etaDelta = FormatSignedMinutes(afterMetrics.EndMinutes - beforeMetrics.EndMinutes);
        var durationDelta = FormatSignedMinutes(afterMetrics.DurationMinutes - beforeMetrics.DurationMinutes);
        var distanceDelta = FormatSignedDistance(afterMetrics.DistanceKm - beforeMetrics.DistanceKm);
        StatusText = $"Stopps in Tour {tour.Name} neu angeordnet | ETA: {afterMetrics.EndTime}{FormatEtaRangeSuffix(afterMetrics)} ({etaDelta}) | Dauer: {FormatDuration(afterMetrics.DurationMinutes)} ({durationDelta}) | Distanz: {afterMetrics.DistanceKm:0.0} km ({distanceDelta})";
        return true;
    }

    public void UpdateDragReorderPreview(TourStopOverviewItem sourceItem, TourStopOverviewItem? targetItem, bool insertAfterTarget)
    {
        if (sourceItem.Source is null ||
            sourceItem.IsCompanyStop ||
            SelectedTour?.Source is null)
        {
            ClearDragReorderPreview();
            return;
        }

        var tour = _loadedTours.FirstOrDefault(x => x.Id == SelectedTour.TourId);
        if (tour is null)
        {
            ClearDragReorderPreview();
            return;
        }

        var signature = $"{tour.Id}|{sourceItem.Source.Id}|{targetItem?.Source?.Id ?? "_tail"}|{insertAfterTarget}";
        if (string.Equals(signature, _lastDragPreviewSignature, StringComparison.Ordinal))
        {
            return;
        }

        _lastDragPreviewSignature = signature;
        if (!TryBuildReorderedStops(tour, sourceItem.Source, targetItem?.Source, insertAfterTarget, out var reorderedStops))
        {
            ClearDragReorderPreview();
            return;
        }

        var currentMetrics = BuildTourOrderMetrics(tour);
        var previewMetrics = BuildTourOrderMetrics(tour, reorderedStops);

        DragPreviewEtaText = $"ETA Ende: {previewMetrics.EndTime}{FormatEtaRangeSuffix(previewMetrics)} ({FormatSignedMinutes(previewMetrics.EndMinutes - currentMetrics.EndMinutes)})";
        DragPreviewDurationText = $"Dauer: {FormatDuration(previewMetrics.DurationMinutes)} ({FormatSignedMinutes(previewMetrics.DurationMinutes - currentMetrics.DurationMinutes)})";
        DragPreviewDistanceText = $"Distanz: {previewMetrics.DistanceKm:0.0} km ({FormatSignedDistance(previewMetrics.DistanceKm - currentMetrics.DistanceKm)})";
        OnPropertyChanged(nameof(HasDragPreview));
    }

    public void ClearDragReorderPreview()
    {
        _lastDragPreviewSignature = string.Empty;
        DragPreviewEtaText = string.Empty;
        DragPreviewDurationText = string.Empty;
        DragPreviewDistanceText = string.Empty;
        OnPropertyChanged(nameof(HasDragPreview));
    }

    public async Task<bool> MoveStopToTourAsync(TourStopOverviewItem sourceItem, TourOverviewItem targetTourItem)
    {
        if (sourceItem.Source is null ||
            sourceItem.IsCompanyStop)
        {
            return false;
        }

        var sourceTour = _loadedTours.FirstOrDefault(x => x.Id == sourceItem.SourceTourId);
        var targetTour = _loadedTours.FirstOrDefault(x => x.Id == targetTourItem.TourId);
        if (sourceTour is null || targetTour is null || sourceTour.Id == targetTour.Id)
        {
            return false;
        }

        if (!EnsureTourCanBeModified(sourceTour.Id) || !EnsureTourCanBeModified(targetTour.Id))
        {
            return false;
        }

        if (!IsPauseStop(sourceItem.Source) && !ConfirmFullTourWarning(targetTour)) return false;

        if (!ConfirmStopReassignment(sourceItem, sourceTour, targetTour))
        {
            return false;
        }

        var sourceMovable = sourceTour.Stops.Where(s => !IsCompanyStop(s)).ToList();
        var targetMovable = targetTour.Stops.Where(s => !IsCompanyStop(s)).ToList();

        var sourceIndex = sourceMovable.IndexOf(sourceItem.Source);
        if (sourceIndex < 0)
        {
            return false;
        }

        var movedStop = sourceMovable[sourceIndex];
        sourceMovable.RemoveAt(sourceIndex);
        targetMovable.Add(movedStop);

        RebuildTourStopsWithAnchors(sourceTour, sourceMovable);
        RebuildTourStopsWithAnchors(targetTour, targetMovable);
        _scheduleService.ApplySchedule(sourceTour);
        _scheduleService.ApplySchedule(targetTour);

        var movedOrderId = ExtractOrderIdFromStop(movedStop);
        var updatedOrder = false;
        if (!string.IsNullOrWhiteSpace(movedOrderId))
        {
            var orders = (await _orderRepository.GetAllAsync()).ToList();
            var order = orders.FirstOrDefault(o => string.Equals(o.Id, movedOrderId, StringComparison.OrdinalIgnoreCase));
            if (order is not null)
            {
                var delivery = (order.Deliveries ?? []).FirstOrDefault(x => string.Equals(x.Id, movedStop.DeliveryId, StringComparison.OrdinalIgnoreCase));
                if (delivery is not null)
                {
                    delivery.AssignedTourId = targetTour.Id.ToString(CultureInfo.InvariantCulture);
                    delivery.Status = OrderDeliveryStatus.Planned;
                }
                else
                {
                    order.AssignedTourId = targetTour.Id.ToString(CultureInfo.InvariantCulture);
                }
                NewXmlOrderReviewService.MarkPlanned(order);
                if (!await SaveOrderAsync(order, orders))
                {
                    return false;
                }
                updatedOrder = true;
            }
        }

        if (!await SaveTourAsync(sourceTour) || !await SaveTourAsync(targetTour))
        {
            return false;
        }
        _dataSyncService.PublishTours(
            _instanceId,
            sourceTour.Id.ToString(CultureInfo.InvariantCulture),
            targetTour.Id.ToString(CultureInfo.InvariantCulture));
        if (updatedOrder)
        {
            _dataSyncService.PublishOrders(_instanceId);
        }

        RebuildTourRowsWithCurrentFilter(keepSelectionTourId: targetTour.Id);
        StatusText = $"Stopp wurde von Tour {sourceTour.Name} nach {targetTour.Name} verschoben.";
        return true;
    }

    public async Task EditSelectedTourStopStayMinutesAsync()
    {
        if (SelectedTourStop?.Source is null ||
            SelectedTourStop.IsCompanyStop)
        {
            return;
        }

        var sourceTour = _loadedTours.FirstOrDefault(x => x.Id == SelectedTourStop.SourceTourId);
        if (sourceTour is null)
        {
            return;
        }

        if (!EnsureTourCanBeModified(sourceTour.Id))
        {
            return;
        }

        var stop = sourceTour.Stops.FirstOrDefault(x => ReferenceEquals(x, SelectedTourStop.Source)) ??
                   sourceTour.Stops.FirstOrDefault(x =>
                       x.Order == SelectedTourStop.Source.Order &&
                       string.Equals(x.Auftragsnummer, SelectedTourStop.Source.Auftragsnummer, StringComparison.OrdinalIgnoreCase));
        if (stop is null)
        {
            return;
        }

        var dialog = new RouteStopStayMinutesDialogWindow(stop.ServiceMinutes)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };

        if (dialog.ShowDialog() != true || !dialog.StayMinutes.HasValue)
        {
            return;
        }

        stop.ServiceMinutes = Math.Max(0, dialog.StayMinutes.Value);
        _scheduleService.ApplySchedule(sourceTour);
        if (!await SaveTourAsync(sourceTour))
        {
            return;
        }
        _dataSyncService.PublishTours(_instanceId, sourceTour.Id.ToString(CultureInfo.InvariantCulture), sourceTour.Id.ToString(CultureInfo.InvariantCulture));
        RebuildTourRowsWithCurrentFilter(keepSelectionTourId: sourceTour.Id);
        StatusText = $"Zeit für {BuildStopDisplayLabel(stop)} gesetzt: {stop.ServiceMinutes} min.";
    }

    public async Task AddPauseAfterSelectedTourStopAsync()
    {
        if (SelectedTourStop?.Source is null ||
            SelectedTourStop.IsCompanyStop)
        {
            return;
        }

        var sourceTour = _loadedTours.FirstOrDefault(x => x.Id == SelectedTourStop.SourceTourId);
        if (sourceTour is null)
        {
            return;
        }

        if (!EnsureTourCanBeModified(sourceTour.Id))
        {
            return;
        }

        var movableStops = sourceTour.Stops.Where(s => !IsCompanyStop(s)).ToList();
        var sourceIndex = movableStops.IndexOf(SelectedTourStop.Source);
        if (sourceIndex < 0)
        {
            return;
        }

        var dialog = new RouteStopStayMinutesDialogWindow(DefaultPauseMinutes)
        {
            Owner = System.Windows.Application.Current?.MainWindow,
            Title = "Pause einfügen"
        };

        if (dialog.ShowDialog() != true || !dialog.StayMinutes.HasValue)
        {
            return;
        }

        var pauseStop = CreatePauseStop(dialog.StayMinutes.Value);
        movableStops.Insert(sourceIndex + 1, pauseStop);
        RebuildTourStopsWithAnchors(sourceTour, movableStops);
        _scheduleService.ApplySchedule(sourceTour);
        await _tourRepository.SaveAsync(_loadedTours);
        _dataSyncService.PublishTours(_instanceId, sourceTour.Id.ToString(CultureInfo.InvariantCulture), sourceTour.Id.ToString(CultureInfo.InvariantCulture));
        RebuildTourRowsWithCurrentFilter(keepSelectionTourId: sourceTour.Id);
        StatusText = $"Pause mit {pauseStop.ServiceMinutes} min hinter {BuildStopDisplayLabel(SelectedTourStop.Source)} eingefügt.";
    }

    public async Task RemoveSelectedTourStopAsync()
    {
        if (SelectedTourStop?.Source is null ||
            SelectedTourStop.IsCompanyStop)
        {
            return;
        }

        var sourceTour = _loadedTours.FirstOrDefault(x => x.Id == SelectedTourStop.SourceTourId);
        if (sourceTour is null)
        {
            return;
        }

        if (!EnsureTourCanBeModified(sourceTour.Id))
        {
            return;
        }

        var movableStops = sourceTour.Stops.Where(s => !IsCompanyStop(s)).ToList();
        var removeIndex = movableStops.IndexOf(SelectedTourStop.Source);
        if (removeIndex < 0)
        {
            return;
        }

        var removedStop = movableStops[removeIndex];
        var removedOrderId = ExtractOrderIdFromStop(removedStop);
        movableStops.RemoveAt(removeIndex);
        RebuildTourStopsWithAnchors(sourceTour, movableStops);
        _scheduleService.ApplySchedule(sourceTour);

        var updatedOrderAssignment = false;
        if (!string.IsNullOrWhiteSpace(removedOrderId))
        {
            var orders = (await _orderRepository.GetAllAsync()).ToList();
            var order = orders.FirstOrDefault(o => string.Equals(o.Id, removedOrderId, StringComparison.OrdinalIgnoreCase));
            if (order is not null)
            {
                var delivery = (order.Deliveries ?? []).FirstOrDefault(x => string.Equals(x.Id, removedStop.DeliveryId, StringComparison.OrdinalIgnoreCase));
                if (delivery is not null)
                {
                    delivery.AssignedTourId = null;
                    if (delivery.Status == OrderDeliveryStatus.Planned)
                    {
                        delivery.Status = OrderDeliveryStatus.ReadyForPlanning;
                    }
                }
                else
                {
                    order.AssignedTourId = string.Empty;
                }
                if (!await SaveOrderAsync(order, orders))
                {
                    return;
                }
                updatedOrderAssignment = true;
            }
        }

        if (!await SaveTourAsync(sourceTour))
        {
            return;
        }
        _dataSyncService.PublishTours(_instanceId, sourceTour.Id.ToString(CultureInfo.InvariantCulture), sourceTour.Id.ToString(CultureInfo.InvariantCulture));
        if (updatedOrderAssignment)
        {
            _dataSyncService.PublishOrders(_instanceId);
        }

        RebuildTourRowsWithCurrentFilter(keepSelectionTourId: sourceTour.Id);
        StatusText = $"{BuildStopDisplayLabel(removedStop)} wurde aus der Tour entfernt.";
    }

    public async Task EditSelectedTourStopOrderAsync()
    {
        if (SelectedTourStop?.Source is null ||
            SelectedTourStop.IsCompanyStop ||
            SelectedTourStop.IsPauseStop)
        {
            return;
        }

        if (!EnsureTourCanBeModified(SelectedTourStop.SourceTourId))
        {
            return;
        }

        var orderId = ExtractOrderIdFromStop(SelectedTourStop.Source);
        if (string.IsNullOrWhiteSpace(orderId))
        {
            return;
        }

        var orders = (await _orderRepository.GetAllAsync()).ToList();
        var existing = orders.FirstOrDefault(o => string.Equals(o.Id, orderId, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            return;
        }

        AddressGeocodingResult? updatedGeocodingResult = null;
        var dialog = new ManualOrderDialogWindow(
            existing,
            deliveryTypes: DeliveryMethodExtensions.AllDeliveryTypeOptions,
            defaultOrderType: existing.Type)
        {
            Owner = System.Windows.Application.Current?.MainWindow,
            BeforeSaveAsync = async (candidate, owner) =>
            {
                if (OrderPinSaveValidationService.HasDeliveryAddressChanged(existing, candidate) &&
                    DeliveryMethodExtensions.CanUseLiefertour(candidate))
                {
                    var settings = await _settingsRepository.LoadAsync();
                    var validation = await OrderPinSaveValidationService.ValidateAsync(
                        existing, candidate, settings.TomTomApiKey, geocodeCachePath: null, owner: owner);
                    updatedGeocodingResult = validation.GeocodingResult;
                    return validation.Confirmed;
                }

                updatedGeocodingResult = await ApplyDeliveryMethodRoutingAsync(candidate, existing.Location);
                return true;
            }
        };

        var dialogResult = dialog.ShowDialog();
        if (dialog.DeleteRequested)
        {
            var confirmation = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Soll der Auftrag {existing.Id} wirklich gelöscht werden?",
                "Auftrag löschen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirmation != MessageBoxResult.Yes)
            {
                return;
            }

            orders.RemoveAll(x => string.Equals(x.Id, existing.Id, StringComparison.OrdinalIgnoreCase));

            if (_orderMutationRepository is not null)
            {
                try
                {
                    await _orderMutationRepository.DeleteAsync(existing.Id, existing.ConcurrencyToken);
                }
                catch (ConcurrencyConflictException)
                {
                    await HandleConcurrencyConflictAsync(SelectedTour?.TourId);
                    return;
                }
            }
            else
            {
                await _orderRepository.SaveAllAsync(orders);
            }

            _dataSyncService.PublishOrders(_instanceId, existing.Id, null);
            StatusText = $"Auftrag {existing.Id} wurde gelöscht.";
            return;
        }

        if (dialogResult != true || dialog.CreatedOrder is null)
        {
            return;
        }

        var updated = dialog.CreatedOrder;
        updated.ConcurrencyToken = existing.ConcurrencyToken;

        orders.RemoveAll(x => string.Equals(x.Id, existing.Id, StringComparison.OrdinalIgnoreCase));
        orders.RemoveAll(x => !string.Equals(x.Id, existing.Id, StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(x.Id, updated.Id, StringComparison.OrdinalIgnoreCase));
        orders.Add(updated);

        if (!string.Equals(existing.Id, updated.Id, StringComparison.OrdinalIgnoreCase) && _orderMutationRepository is not null)
        {
            try
            {
                await _orderMutationRepository.DeleteAsync(existing.Id, existing.ConcurrencyToken);
                updated.ConcurrencyToken = null;
                await _orderMutationRepository.UpsertAsync(updated);
            }
            catch (ConcurrencyConflictException)
            {
                await HandleConcurrencyConflictAsync(SelectedTour?.TourId);
                return;
            }
        }
        else if (_orderMutationRepository is not null)
        {
            if (!await SaveOrderAsync(updated, orders))
            {
                return;
            }
        }
        else
        {
            await _orderRepository.SaveAllAsync(orders);
        }
        await ReconcileToursWithOrdersAsync(orders);
        _dataSyncService.PublishOrders(_instanceId);
        OrderPinAssignmentWarningService.ShowIfNeeded(updated, updatedGeocodingResult);
        StatusText = $"Auftrag {updated.Id} wurde aktualisiert.";
    }

    private async Task<AddressGeocodingResult?> ApplyDeliveryMethodRoutingAsync(Order order, GeoPoint? fallbackLocation = null)
    {
        return await OrderDeliveryRoutingService.ApplyAsync(order, fallbackLocation, TryResolveOrderAsync);
    }

    private async Task ReconcileToursWithOrdersAsync(IEnumerable<Order> orders)
    {
        var originalTours = TourReconciliationPersistenceService.CreateSnapshot(_loadedTours);
        var cleanup = TourOrderReferenceService.ReconcileActiveToursWithOrders(_loadedTours, orders);
        if (!cleanup.HasChanges)
        {
            return;
        }

        foreach (var changedTourId in cleanup.RescheduledTourIds)
        {
            var changedTour = _loadedTours.FirstOrDefault(x => x.Id == changedTourId);
            if (changedTour is not null)
            {
                _scheduleService.ApplySchedule(changedTour);
            }
        }

        await TourReconciliationPersistenceService.SaveAsync(_tourRepository, originalTours, _loadedTours, cleanup);
        _dataSyncService.PublishTours(_instanceId);
    }

    private async Task<AddressGeocodingResult?> TryResolveOrderAsync(Order order)
    {
        var settings = await _settingsRepository.LoadAsync();
        var tomTomApiKey = (settings.TomTomApiKey ?? string.Empty).Trim();
        return await AddressGeocodingService.TryResolveOrderAsync(order, tomTomApiKey);
    }

    private static bool ConfirmStopReassignment(TourStopOverviewItem sourceItem, TourRecord sourceTour, TourRecord targetTour)
    {
        var orderNumber = string.IsNullOrWhiteSpace(sourceItem.OrderNumber)
            ? (string.IsNullOrWhiteSpace(sourceItem.Name) ? "unbekannt" : sourceItem.Name)
            : sourceItem.OrderNumber;
        var sourceName = string.IsNullOrWhiteSpace(sourceTour.Name) ? $"Tour {sourceTour.Id}" : sourceTour.Name.Trim();
        var targetName = string.IsNullOrWhiteSpace(targetTour.Name) ? $"Tour {targetTour.Id}" : targetTour.Name.Trim();

        var message =
            $"Der Auftrag/Stopp \"{orderNumber}\" ist bereits in \"{sourceName}\" eingeplant.{Environment.NewLine}{Environment.NewLine}" +
            $"Soll er wirklich nach \"{targetName}\" umgeplant werden?";

        var result = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            message,
            "Umplanung bestätigen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        return result == MessageBoxResult.Yes;
    }

    private async Task LoadReferenceDataAsync()
    {
        var employees = await _employeeRepository.LoadAsync();
        var vehicles = await _vehicleRepository.LoadAsync();
        _vehicleData = vehicles;

        _vehicleLabelsById.Clear();
        _trailerLabelsById.Clear();
        _employeeLabelsById.Clear();

        AvailableVehicles.Clear();
        AvailableVehicles.Add(new LookupItem { Id = string.Empty, Label = "(none)" });
        foreach (var vehicle in vehicles.Vehicles.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
        {
            var label = $"{vehicle.Name} [{vehicle.LicensePlate}]";
            if (!vehicle.IsDeleted) AvailableVehicles.Add(new LookupItem { Id = vehicle.Id, Label = label });
            _vehicleLabelsById[vehicle.Id] = label;
        }

        AvailableTrailers.Clear();
        AvailableTrailers.Add(new LookupItem { Id = string.Empty, Label = "(none)" });
        foreach (var trailer in vehicles.Trailers.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
        {
            var label = $"{trailer.Name} [{trailer.LicensePlate}]";
            if (!trailer.IsDeleted) AvailableTrailers.Add(new LookupItem { Id = trailer.Id, Label = label });
            _trailerLabelsById[trailer.Id] = label;
        }

        AvailableEmployees.Clear();
        foreach (var employee in employees.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            _employeeLabelsById[employee.Id] = employee.DisplayName;
            if (employee.IsDeleted) continue;
            var item = new SelectableEmployeeItem
            {
                Id = employee.Id,
                Label = employee.DisplayName,
                IsSelected = false
            };

            item.PropertyChanged += (_, args) =>
            {
                if (_editorSyncInProgress || args.PropertyName != nameof(SelectableEmployeeItem.IsSelected))
                {
                    return;
                }

                EnforceEmployeeSelectionLimit(item);
                UpdateEditorConflictPreview();
            };
            AvailableEmployees.Add(item);
        }
    }

    private void EnforceEmployeeSelectionLimit(SelectableEmployeeItem changedItem)
    {
        if (!changedItem.IsSelected)
        {
            return;
        }

        var selected = AvailableEmployees.Where(x => x.IsSelected).ToList();
        if (selected.Count <= 2)
        {
            return;
        }

        var toDisable = selected.FirstOrDefault(x => x != changedItem);
        if (toDisable is not null)
        {
            toDisable.IsSelected = false;
        }
    }

    private async Task ToggleArchiveSelectedTourAsync()
    {
        if (SelectedTour is null)
        {
            return;
        }

        if (!EnsureTourCanBeModified(SelectedTour.TourId))
        {
            return;
        }

        var target = _loadedTours.FirstOrDefault(x => x.Id == SelectedTour.TourId);
        if (target is null)
        {
            return;
        }

        var nextTourArchivedState = !target.IsArchived;
        var changedOrderCount = 0;
        var changedPartialDeliveryCount = 0;

        var tourKey = target.Id.ToString(CultureInfo.InvariantCulture);
        var orders = (await _orderRepository.GetAllAsync()).ToList();
        var archiveOrderService = new TourArchiveOrderService();
        var impact = nextTourArchivedState
            ? archiveOrderService.GetImpact(target, orders)
            : new TourArchiveImpact(0, 0);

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

            var result = archiveOrderService.Apply(target, orders, confirmation == MessageBoxResult.Yes, DateTimeOffset.Now);
            if (_orderMutationRepository is null)
            {
                await _orderRepository.SaveAllAsync(orders);
            }
            else
            {
                var changedOrderIds = (target.Stops ?? [])
                    .Select(x => (x.Auftragsnummer ?? string.Empty).Trim())
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var order in orders.Where(x => changedOrderIds.Contains(x.Id)))
                {
                    await _orderMutationRepository.UpsertAsync(order);
                }
            }
            _dataSyncService.PublishOrders(_instanceId);
            changedOrderCount = result.ArchivedOrderCount;
            changedPartialDeliveryCount = result.ArchivedPartialDeliveryCount;
        }
        else if (!nextTourArchivedState)
        {
            // Preserve the established whole-order reactivation flow. Delivered partial
            // deliveries remain delivered and are deliberately never reopened implicitly.
            var affectedOrders = orders
                .Where(x => x.IsArchived &&
                            string.Equals((x.AssignedTourId ?? string.Empty).Trim(), tourKey, StringComparison.OrdinalIgnoreCase) &&
                            (x.Deliveries ?? []).Count < 2)
                .ToList();
            if (affectedOrders.Count > 0)
            {
                var confirmation = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                    $"Sollen die {affectedOrders.Count} zugehörigen Aufträge ebenfalls reaktiviert werden?",
                    "Aufträge mitführen",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (confirmation is not MessageBoxResult.Yes and not MessageBoxResult.No)
                {
                    return;
                }
                if (confirmation == MessageBoxResult.Yes)
                {
                    foreach (var order in affectedOrders)
                    {
                        order.IsArchived = false;
                    }
                    if (_orderMutationRepository is null)
                    {
                        await _orderRepository.SaveAllAsync(orders);
                    }
                    else
                    {
                        foreach (var order in affectedOrders)
                        {
                            await _orderMutationRepository.UpsertAsync(order);
                        }
                    }
                    _dataSyncService.PublishOrders(_instanceId);
                    changedOrderCount = affectedOrders.Count;
                }
            }
        }

        target.IsArchived = nextTourArchivedState;
        if (!await SaveTourAsync(target))
        {
            return;
        }
        _dataSyncService.PublishTours(_instanceId, target.Id.ToString(CultureInfo.InvariantCulture), target.Id.ToString(CultureInfo.InvariantCulture));
        RebuildTourRowsWithCurrentFilter(keepSelectionTourId: target.Id);
        OnPropertyChanged(nameof(ToggleArchiveTourButtonText));

        var label = string.IsNullOrWhiteSpace(target.Name)
            ? target.Id.ToString(CultureInfo.InvariantCulture)
            : target.Name.Trim();
        var action = target.IsArchived ? "archiviert" : "reaktiviert";
        var archiveParts = new List<string>();
        if (changedOrderCount > 0)
        {
            archiveParts.Add($"{changedOrderCount} Auftrag/Aufträge");
        }
        if (changedPartialDeliveryCount > 0)
        {
            archiveParts.Add($"{changedPartialDeliveryCount} Teillieferung(en)");
        }
        var orderInfo = archiveParts.Count > 0
            ? $" {string.Join(" und ", archiveParts)} wurden ebenfalls als geliefert archiviert."
            : string.Empty;
        ToastNotificationService.ShowInfo($"Tour {label} wurde {action}.{orderInfo}");
    }

    private async Task ToggleArchiveSelectedToursAsync()
    {
        var targets = SelectedTours.ToList();
        if (targets.Count == 0 && SelectedTour is not null)
        {
            targets.Add(SelectedTour);
        }

        foreach (var tour in targets)
        {
            if (!_loadedTours.Any(x => x.Id == tour.TourId))
            {
                continue;
            }

            SelectedTour = Tours.FirstOrDefault(x => x.TourId == tour.TourId);
            await ToggleArchiveSelectedTourAsync();
        }
    }

    private async Task DeleteSelectedTourAsync()
    {
        if (SelectedTour is null)
        {
            return;
        }

        if (!EnsureTourCanBeModified(SelectedTour.TourId))
        {
            return;
        }

        var target = _loadedTours.FirstOrDefault(x => x.Id == SelectedTour.TourId);
        if (target is null)
        {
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

        _loadedTours.Remove(target);
        if (!await DeleteTourAsync(target.Id, target.ConcurrencyToken))
        {
            return;
        }
        await ClearAssignedTourReferencesAsync(target.Id);
        _dataSyncService.PublishTours(_instanceId, target.Id.ToString(CultureInfo.InvariantCulture), null);
        _dataSyncService.PublishOrders(_instanceId);
        RebuildTourRowsWithCurrentFilter();
        var deletedTourLabel = string.IsNullOrWhiteSpace(target.Name) ? target.Id.ToString(CultureInfo.InvariantCulture) : target.Name.Trim();
        ToastNotificationService.ShowInfo($"Tour {deletedTourLabel} wurde gelöscht.");
    }

    private async Task DeleteSelectedToursAsync()
    {
        var targets = SelectedTours.ToList();
        if (targets.Count == 0 && SelectedTour is not null)
        {
            targets.Add(SelectedTour);
        }

        var deleted = 0;

        if (targets.Count > 1)
        {
            var confirmation = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Sollen die {targets.Count} markierten Touren wirklich gelöscht werden?",
                "Touren löschen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirmation != MessageBoxResult.Yes)
            {
                return;
            }
        }

        foreach (var tour in targets)
        {
            var target = _loadedTours.FirstOrDefault(x => x.Id == tour.TourId);
            if (target is null)
            {
                continue;
            }

            if (targets.Count == 1)
            {
                SelectedTour = Tours.FirstOrDefault(x => x.TourId == target.Id);
                await DeleteSelectedTourAsync();
                continue;
            }

            if (!EnsureTourCanBeModified(target.Id))
            {
                continue;
            }

            if (!await DeleteTourAsync(target.Id, target.ConcurrencyToken))
            {
                continue;
            }

            _loadedTours.Remove(target);
            await ClearAssignedTourReferencesAsync(target.Id);
            _dataSyncService.PublishTours(_instanceId, target.Id.ToString(CultureInfo.InvariantCulture), null);
            _dataSyncService.PublishOrders(_instanceId);
            deleted++;
        }

        if (targets.Count > 1)
        {
            RebuildTourRowsWithCurrentFilter();
            ToastNotificationService.ShowInfo($"{deleted} Touren wurden gelöscht.");
        }
    }

    private async Task OpenSelectedTourOnMapAsync()
    {
        if (SelectedTour is null || _openTourOnMapAsync is null)
        {
            return;
        }

        await _openTourOnMapAsync(SelectedTour.TourId);
    }

    private async Task OpenSelectedTourOnMapForEditAsync()
    {
        if (SelectedTour?.Source is null)
        {
            return;
        }

        var tour = SelectedTour.Source;
        if (IsTourLockedByMap(tour.Id))
        {
            ShowMapEditLockNotice();
            return;
        }

        var editLeases = await TryAcquireTourEditLeasesAsync(tour);
        if (editLeases is null)
        {
            return;
        }

        var openOnMapAfterSave = false;
        try
        {
            var (editHour, editMinute) = ParseStartTimeParts(tour.StartTime);
            var (employees, vehicles, trailers) = await LoadTourDialogOptionsAsync(tour.Date, tour.StartTime);
            var materialGroups = (await _settingsRepository.LoadAsync()).AdditionalMaterialGroups ?? [];
            var (singleEmployeeWarningDeliveryTypes, hasFixedDeliveryOrder) = await LoadTourOrderFlagsAsync(tour);

            var dialog = new CreateTourDialogWindow(
                routeDate: string.IsNullOrWhiteSpace(tour.Date) ? DateTime.Today.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : tour.Date.Trim(),
                routeName: string.IsNullOrWhiteSpace(tour.Name) ? $"Tour {tour.Id}" : tour.Name.Trim(),
                routeStartHour: editHour,
                routeStartMinute: editMinute,
                vehicleOptions: vehicles,
                trailerOptions: trailers,
                employeeOptions: employees,
                singleEmployeeWarningDeliveryTypes: singleEmployeeWarningDeliveryTypes,
                selectedVehicleId: tour.VehicleId,
                selectedTrailerId: tour.TrailerId,
                selectedSecondaryVehicleId: tour.SecondaryVehicleId,
                selectedSecondaryTrailerId: tour.SecondaryTrailerId,
                selectedEmployeeIds: tour.EmployeeIds,
                showOpenOnMapButton: true,
                additionalMaterialGroups: materialGroups,
                selectedAdditionalMaterials: tour.AdditionalMaterials,
                editTourId: tour.Id,
                existingTour: tour,
                hasFixedDeliveryOrder: hasFixedDeliveryOrder)
            {
                Owner = System.Windows.Application.Current?.MainWindow,
                Title = "Tour bearbeiten"
            };

            if (dialog.ShowDialog() != true)
            {
                if (dialog.OpenOnMapRequested && _openTourOnMapAsync is not null)
                {
                    await _openTourOnMapAsync(tour.Id);
                }
                return;
            }

            if (dialog.Result is null)
            {
                return;
            }

            var result = dialog.Result;
            if (!TourMissingWeightWarning.Confirm(tour, await _orderRepository.GetAllAsync())) return;
            var originalName = tour.Name;
            var originalDate = tour.Date;
            var originalStartTime = tour.StartTime;
            var originalVehicleId = tour.VehicleId;
            var originalTrailerId = tour.TrailerId;
            var originalSecondaryVehicleId = tour.SecondaryVehicleId;
            var originalSecondaryTrailerId = tour.SecondaryTrailerId;
            var originalAdditionalVehicles = tour.AdditionalVehicles;
            var originalEmployeeIds = tour.EmployeeIds.ToList();
            var originalAdditionalMaterials = CloneAdditionalMaterials(tour.AdditionalMaterials);

            tour.Name = result.RouteName;
            tour.Date = result.RouteDate;
            tour.StartTime = result.StartTime;
            tour.VehicleId = string.IsNullOrWhiteSpace(result.VehicleId) ? null : result.VehicleId.Trim();
            tour.TrailerId = string.IsNullOrWhiteSpace(result.TrailerId) ? null : result.TrailerId.Trim();
            tour.SecondaryVehicleId = string.IsNullOrWhiteSpace(result.SecondaryVehicleId) ? null : result.SecondaryVehicleId.Trim();
            tour.SecondaryTrailerId = string.IsNullOrWhiteSpace(result.SecondaryTrailerId) ? null : result.SecondaryTrailerId.Trim();
            tour.AdditionalVehicles = result.AdditionalVehicles.ToList();
            tour.EmployeeIds = (result.EmployeeIds ?? [])
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            tour.AdditionalMaterials = CloneAdditionalMaterials(result.AdditionalMaterials);

            var availabilityError = await BuildAvailabilityErrorAsync(
                tour.Date,
                tour.StartTime,
                tour.VehicleId,
                tour.TrailerId,
                tour.SecondaryVehicleId,
                tour.SecondaryTrailerId,
                tour.EmployeeIds, tour.AdditionalVehicles);
            if (!string.IsNullOrWhiteSpace(availabilityError))
            {
                Tourenplaner.CSharp.App.Services.AppMessageBox.Show(availabilityError, "Ausfall prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
                tour.Name = originalName;
                tour.Date = originalDate;
                tour.StartTime = originalStartTime;
                tour.VehicleId = originalVehicleId;
                tour.TrailerId = originalTrailerId;
                tour.SecondaryVehicleId = originalSecondaryVehicleId;
                tour.SecondaryTrailerId = originalSecondaryTrailerId;
                tour.AdditionalVehicles = originalAdditionalVehicles;
                tour.EmployeeIds = originalEmployeeIds;
                tour.AdditionalMaterials = originalAdditionalMaterials;
                return;
            }

            if (!ConfirmPlanningWarnings(_loadedTours, tour.Id))
            {
                tour.Name = originalName;
                tour.Date = originalDate;
                tour.StartTime = originalStartTime;
                tour.VehicleId = originalVehicleId;
                tour.TrailerId = originalTrailerId;
                tour.SecondaryVehicleId = originalSecondaryVehicleId;
                tour.SecondaryTrailerId = originalSecondaryTrailerId;
                tour.AdditionalVehicles = originalAdditionalVehicles;
                tour.EmployeeIds = originalEmployeeIds;
                tour.AdditionalMaterials = originalAdditionalMaterials;
                return;
            }

            var originalTourFlags = (tour.IsFull, tour.FullReason, tour.FullNote, tour.IsManuallyFixed);
            result.ApplyFullStatusTo(tour);
            _scheduleService.ApplySchedule(tour);
            try
            {
                if (!await SaveTourAsync(tour))
                {
                    (tour.IsFull, tour.FullReason, tour.FullNote, tour.IsManuallyFixed) = originalTourFlags;
                    return;
                }
            }
            catch
            {
                (tour.IsFull, tour.FullReason, tour.FullNote, tour.IsManuallyFixed) = originalTourFlags;
                throw;
            }
            StatusText = TourNotificationMessageFormatter.FormatTourUpdatedMessage(tour);
            ToastNotificationService.ShowInfo(StatusText);
            _dataSyncService.PublishTours(_instanceId, tour.Id.ToString(CultureInfo.InvariantCulture), tour.Id.ToString(CultureInfo.InvariantCulture));
            await RefreshAsync();
            await FocusTourAsync(tour.Id);
            openOnMapAfterSave = true;
        }
        finally
        {
            foreach (var lease in editLeases)
            {
                lease.Dispose();
            }
        }

        if (openOnMapAfterSave && _openTourOnMapAsync is not null)
        {
            await _openTourOnMapAsync(tour.Id);
        }
    }

    private async Task<List<CollaborationResourceLease>?> TryAcquireTourEditLeasesAsync(TourRecord tour)
    {
        var leases = new List<CollaborationResourceLease>();
        var tourAttempt = await CollaborationSessionService.TryAcquireResourceAsync(
            "tour",
            tour.Id.ToString(CultureInfo.InvariantCulture));
        if (tourAttempt.Lease is null)
        {
            StatusText = $"Die Tour wird aktuell von {tourAttempt.Result.LockedByUserName} bearbeitet.";
            ToastNotificationService.ShowInfo(StatusText);
            return null;
        }

        leases.Add(tourAttempt.Lease);
        var orderIds = (tour.Stops ?? [])
            .Where(stop => stop is not null &&
                           !TourStopIdentity.IsCompanyStop(stop) &&
                           !TourStopIdentity.IsPauseStop(stop))
            .Select(stop => (stop.Auftragsnummer ?? string.Empty).Trim())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase);

        foreach (var orderId in orderIds)
        {
            var orderAttempt = await CollaborationSessionService.TryAcquireResourceAsync("order", orderId);
            if (orderAttempt.Lease is not null)
            {
                leases.Add(orderAttempt.Lease);
                continue;
            }

            foreach (var lease in leases)
            {
                lease.Dispose();
            }
            StatusText = $"Auftrag {orderId} wird aktuell von {orderAttempt.Result.LockedByUserName} bearbeitet. Die Tour kann nicht bearbeitet werden.";
            ToastNotificationService.ShowInfo(StatusText);
            return null;
        }

        return leases;
    }

    private async Task<(IReadOnlyList<string> DeliveryTypes, bool HasFixedDeliveryOrder)> LoadTourOrderFlagsAsync(TourRecord tour)
    {
        var orderIds = (tour.Stops ?? [])
            .Where(stop => stop is not null && !TourStopIdentity.IsCompanyStop(stop))
            .Select(TourStopIdentity.ResolveOrderId)
            .Where(id => id.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (orderIds.Count == 0)
        {
            return ([], false);
        }

        var orders = await _orderRepository.GetAllAsync();
        var deliveryTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasFixedDeliveryOrder = false;
        foreach (var order in orders.Where(x => orderIds.Contains(x.Id)))
        {
            hasFixedDeliveryOrder |= order.DeliveryDate.HasValue && !order.DeliveryCanOccurEarlier;
            var deliveryType = DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(order.DeliveryType);
            if (string.Equals(deliveryType, DeliveryMethodExtensions.MitVerteilung, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(deliveryType, DeliveryMethodExtensions.MitVerteilungMontage, StringComparison.OrdinalIgnoreCase))
            {
                deliveryTypes.Add(deliveryType);
            }
        }

        return (deliveryTypes
            .OrderBy(x => string.Equals(x, DeliveryMethodExtensions.MitVerteilung, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToList(), hasFixedDeliveryOrder);
    }

    private async Task<bool> SaveTourAsync(TourRecord tour, CancellationToken cancellationToken = default)
    {
        try
        {
            if (_tourMutationStore is not null)
            {
                await _tourMutationStore.UpsertAsync(tour, cancellationToken);
            }
            else
            {
                await _tourRepository.SaveAsync(_loadedTours, cancellationToken);
            }

            return true;
        }
        catch (ConcurrencyConflictException)
        {
            await HandleConcurrencyConflictAsync(tour.Id);
            return false;
        }
    }

    private async Task<bool> DeleteTourAsync(int tourId, string? concurrencyToken = null, CancellationToken cancellationToken = default)
    {
        try
        {
            if (_tourMutationStore is not null)
            {
                await _tourMutationStore.DeleteAsync(tourId, concurrencyToken, cancellationToken);
            }
            else
            {
                await _tourRepository.SaveAsync(_loadedTours, cancellationToken);
            }

            return true;
        }
        catch (ConcurrencyConflictException)
        {
            await HandleConcurrencyConflictAsync(tourId);
            return false;
        }
    }

    private async Task<bool> SaveOrderAsync(Order order, IReadOnlyList<Order>? fallbackSnapshot = null, CancellationToken cancellationToken = default)
    {
        try
        {
            if (_orderMutationRepository is not null)
            {
                await _orderMutationRepository.UpsertAsync(order, cancellationToken);
            }
            else
            {
                await _orderRepository.SaveAllAsync(fallbackSnapshot ?? Array.Empty<Order>(), cancellationToken);
            }

            return true;
        }
        catch (ConcurrencyConflictException)
        {
            await HandleConcurrencyConflictAsync(null);
            return false;
        }
    }

    private async Task HandleConcurrencyConflictAsync(int? preferredTourId)
    {
        await RefreshAsync();
        if (preferredTourId.HasValue)
        {
            await FocusTourAsync(preferredTourId.Value);
        }

        Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            "Die Tour- oder Auftragsdaten wurden zwischenzeitlich von einem anderen Benutzer geändert oder gelöscht. Die Ansicht wurde neu geladen.",
            "Mehrbenutzerkonflikt",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        StatusText = "Tourdaten wurden nach einem Mehrbenutzerkonflikt neu geladen.";
    }

    private async Task<(List<TourEmployeeOption> Employees, List<TourLookupOption> Vehicles, List<TourLookupOption> Trailers)> LoadTourDialogOptionsAsync(string? routeDate, string? routeTime)
    {
        var employeesTask = _employeeRepository.LoadAsync();
        var vehiclesTask = _vehicleRepository.LoadAsync();
        await Task.WhenAll(employeesTask, vehiclesTask);

        var employees = (await employeesTask)
            .Where(x => x.Active && !x.IsDeleted)
            .OrderByDescending(x => x.IsFavorite)
            .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(x => new TourEmployeeOption(x.Id, x.DisplayName, x.IsFavorite, x.UnavailabilityPeriods))
            .ToList();

        var vehicleData = await vehiclesTask;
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

    private static (string Hour, string Minute) ParseStartTimeParts(string? startTime)
    {
        var value = (startTime ?? string.Empty).Trim();
        if (TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return (parsed.Hour.ToString("00", CultureInfo.InvariantCulture), parsed.Minute.ToString("00", CultureInfo.InvariantCulture));
        }

        return ("08", "00");
    }

    private async Task ClearAssignedTourReferencesAsync(int tourId)
    {
        var tourKey = tourId.ToString(CultureInfo.InvariantCulture);
        var orders = (await _orderRepository.GetAllAsync()).ToList();
        var changed = false;

        foreach (var delivery in orders.SelectMany(x => x.Deliveries ?? [])
                     .Where(x => string.Equals(x.AssignedTourId, tourKey, StringComparison.OrdinalIgnoreCase)))
        {
            delivery.AssignedTourId = null;
            if (delivery.Status == OrderDeliveryStatus.Planned)
            {
                delivery.Status = OrderDeliveryStatus.ReadyForPlanning;
            }
            changed = true;
        }

        foreach (var order in orders.Where(x => string.Equals(x.AssignedTourId, tourKey, StringComparison.OrdinalIgnoreCase)))
        {
            order.AssignedTourId = string.Empty;
            changed = true;
        }

        if (changed)
        {
            await _orderRepository.SaveAllAsync(orders);
        }
    }

    private void RebuildTourRowsWithCurrentFilter(int? keepSelectionTourId = null)
    {
        var from = FromDate ?? ParseDate(FromDateText);
        var to = ToDate ?? ParseDate(ToDateText);
        var filtered = ApplySearchFilterToTours(ApplyDateFilterToTours(_loadedTours, from, to));
        if (ShowOnlyToursWithWarnings)
        {
            filtered = filtered.Where(HasPlanningWarning);
        }
        RebuildTourRows(filtered, keepSelectionTourId);
        FilterInfoText = BuildDateFilterInfoText(from, to, Tours.Count, ShowArchivedTours) +
                         (string.IsNullOrWhiteSpace(SearchText) ? string.Empty : $" | Suche: {SearchText.Trim()}") +
                         (ShowOnlyToursWithWarnings ? " | Nur Warnungen" : string.Empty);
    }

    private bool HasPlanningWarning(TourRecord tour)
    {
        if ((tour.EmployeeIds ?? []).Count == 0 ||
            BuildVehicleAssignments(tour.VehicleId, tour.TrailerId, tour.SecondaryVehicleId, tour.SecondaryTrailerId, tour.AdditionalVehicles).Count == 0)
        {
            return true;
        }

        return BuildPlanningWarnings(_loadedTours, tour.Id).Count > 0;
    }

    private IEnumerable<TourRecord> ApplySearchFilterToTours(IEnumerable<TourRecord> tours)
    {
        var terms = (SearchText ?? string.Empty)
            .Split([' ', '\t', '\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
        {
            return tours;
        }

        return tours.Where(tour =>
        {
            var orderSearchParts = (tour.Stops ?? [])
                .Where(IsCustomerStop)
                .SelectMany(stop =>
                {
                    _ordersById.TryGetValue((stop.Auftragsnummer ?? string.Empty).Trim(), out var order);
                    return new[]
                    {
                        stop.Auftragsnummer,
                        stop.Name,
                        stop.Address,
                        order?.CustomerName,
                        order?.DeliveryAddress?.Name,
                        order?.DeliveryAddress?.ContactPerson,
                        order?.DeliveryType,
                        order?.OrderStatus,
                        order?.Notes
                    };
                });
            var searchable = string.Join(" ", new[]
                {
                    tour.Name,
                    tour.Date,
                    tour.StartTime,
                    BuildEmployeeFirstNameText(tour.EmployeeIds ?? []),
                    BuildVehicleOverviewText(tour),
                    BuildTrailerOverviewText(tour),
                    tour.WebfleetDispatch?.State,
                    tour.WebfleetDispatch?.LastMessage
                }
                .Concat(orderSearchParts)
                .Where(value => !string.IsNullOrWhiteSpace(value)));

            return terms.All(term => searchable.Contains(term, StringComparison.OrdinalIgnoreCase));
        });
    }

    private IEnumerable<TourRecord> ApplyDateFilterToTours(IEnumerable<TourRecord> tours, DateTime? from, DateTime? to)
    {
        var modeFiltered = tours.Where(t => t.IsArchived == ShowArchivedTours);
        if (from is null && to is null)
        {
            return modeFiltered;
        }

        var fromValue = from ?? DateTime.MinValue.Date;
        var toValue = to ?? DateTime.MaxValue.Date;
        if (fromValue > toValue)
        {
            (fromValue, toValue) = (toValue, fromValue);
        }

        return modeFiltered.Where(t =>
        {
            var tourDate = ParseDate(t.Date);
            if (tourDate is null)
            {
                return false;
            }

            return tourDate.Value.Date >= fromValue && tourDate.Value.Date <= toValue;
        });
    }

    private static string BuildDateFilterInfoText(DateTime? from, DateTime? to, int matches, bool showArchived)
    {
        var modeLabel = showArchived ? "Archiviert" : "Aktiv";
        if (from is null && to is null)
        {
            return $"{modeLabel} | Alle Touren | Treffer: {matches}";
        }

        var fromText = from?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "offen";
        var toText = to?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "offen";
        return $"{modeLabel} | {fromText} - {toText} | Treffer: {matches}";
    }

    private static DateTime? ParseDate(string? value)
    {
        if (DateTime.TryParseExact((value ?? string.Empty).Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed.Date;
        }

        return null;
    }

    private void RebuildFromCalendarDays()
    {
        FromMonthDisplayText = _fromCalendarMonth.ToString("MMMM yyyy", UiCulture);
        RebuildCalendarDays(FromCalendarDays, _fromCalendarMonth, FromDate);
    }

    private void RebuildToCalendarDays()
    {
        ToMonthDisplayText = _toCalendarMonth.ToString("MMMM yyyy", UiCulture);
        RebuildCalendarDays(ToCalendarDays, _toCalendarMonth, ToDate);
    }

    private static void RebuildCalendarDays(
        ObservableCollection<DateFilterCalendarDayItem> target,
        DateTime monthStart,
        DateTime? selectedDate)
    {
        target.Clear();
        var firstOfMonth = new DateTime(monthStart.Year, monthStart.Month, 1);
        var offset = ((int)firstOfMonth.DayOfWeek + 6) % 7;
        var start = firstOfMonth.AddDays(-offset);

        for (var i = 0; i < 42; i++)
        {
            var date = start.AddDays(i).Date;
            target.Add(new DateFilterCalendarDayItem
            {
                Date = date,
                DayText = date.Day.ToString(CultureInfo.InvariantCulture),
                IsCurrentMonth = date.Month == monthStart.Month && date.Year == monthStart.Year,
                IsToday = date == DateTime.Today,
                IsSelected = selectedDate.HasValue && date == selectedDate.Value.Date
            });
        }
    }

    private void RebuildTourRows(IEnumerable<TourRecord> tours, int? keepSelectionTourId)
    {
        SelectedTours.Clear();
        var tourList = tours.ToList();
        var conflicts = _conflictService.FindAssignmentConflicts(tourList)
            .GroupBy(c => c.TourIdA)
            .ToDictionary(g => g.Key, g => g.Count());

        Tours.Clear();
        foreach (var tour in tourList.OrderBy(t => ParseDate(t.Date) ?? DateTime.MinValue).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            var schedule = TourScheduleService.ReadSchedule(tour);
            var metrics = BuildTourOrderMetrics(tour);
            var employeeText = BuildEmployeeFirstNameText(tour.EmployeeIds ?? []);
            var totalWeight = CalculateTourWeightKg(tour);
            var assignments = BuildVehicleAssignments(tour.VehicleId, tour.TrailerId, tour.SecondaryVehicleId, tour.SecondaryTrailerId, tour.AdditionalVehicles);
            var capacity = TourCapacityWarningService.EvaluateFleet(_vehicleData, assignments, totalWeight);
            var warningCount = schedule.Stops.Count(s => s.HasConflict) +
                               (conflicts.TryGetValue(tour.Id, out var resourceConflictCount) ? resourceConflictCount : 0) +
                               (capacity.IsOverCapacity ? 1 : 0) +
                               (tour.EmployeeIds?.Count > 0 ? 0 : 1) +
                               (assignments.Count > 0 ? 0 : 1);
            if (tour.AddressReviewOrderIds.Count > 0) warningCount++;
            var allowedWeight = capacity.AllowedWeightKg.GetValueOrDefault();
            var utilizationPercent = allowedWeight > 0
                ? (int)Math.Round(totalWeight * 100d / allowedWeight)
                : 0;
            var webfleetText = ResolveWebfleetStatusText(tour.WebfleetDispatch);
            var overviewStatus = ResolveTourOverviewStatus(tour, ParseDate(tour.Date));
            Tours.Add(new TourOverviewItem
            {
                TourId = tour.Id,
                Name = tour.Name,
                Date = tour.Date,
                Start = schedule.Start.ToString("HH:mm"),
                End = schedule.End.ToString("HH:mm"),
                VehicleId = BuildVehicleOverviewText(tour),
                TrailerId = BuildTrailerOverviewText(tour),
                Employees = employeeText,
                StopCount = tour.Stops.Count(IsCustomerStop),
                TotalWeightKg = totalWeight,
                StopConflicts = schedule.Stops.Count(s => s.HasConflict),
                AssignmentConflicts = resourceConflictCount,
                WarningCount = warningCount,
                HasWarnings = warningCount > 0,
                HasAddressReview = tour.AddressReviewOrderIds.Count > 0,
                WarningText = tour.AddressReviewOrderIds.Count > 0 ? TourAddressReviewService.Warning : warningCount == 0 ? "Keine Warnungen" : $"{warningCount} Warnung{(warningCount == 1 ? string.Empty : "en")}",
                DurationText = FormatDuration(metrics.DurationMinutes),
                DistanceText = $"{metrics.DistanceKm:0.0} km",
                TimeRangeText = $"{schedule.Start:HH:mm}–{schedule.End:HH:mm}",
                WeightSummaryText = allowedWeight > 0
                    ? $"{totalWeight:N0} / {allowedWeight:N0} kg ({utilizationPercent} %)"
                    : $"{totalWeight:N0} kg",
                CapacityPercent = utilizationPercent,
                IsOverCapacity = capacity.IsOverCapacity,
                WebfleetStatusText = webfleetText,
                OperationalStatusText = ResolveOperationalStatusText(tour, warningCount, webfleetText),
                StatusLabel = overviewStatus.Label,
                StatusBackground = overviewStatus.Background,
                StatusForeground = overviewStatus.Foreground,
                StatusGlyph = overviewStatus.Glyph,
                IsArchived = tour.IsArchived,
                TourDateValue = ParseDate(tour.Date),
                CalendarSummary = BuildCalendarSummaryText(schedule.Start, tour),
                CalendarWeightText = BuildCalendarWeightText(tour),
                CalendarStops = BuildCalendarStops(tour),
                Source = tour
            });
        }

        RebuildCalendarDayGroups();
        SelectedTour = Tours.FirstOrDefault(t => keepSelectionTourId.HasValue && t.TourId == keepSelectionTourId.Value) ?? Tours.FirstOrDefault();
        var modeLabel = ShowArchivedTours ? "Archiviert" : "Aktiv";
        StatusText = $"Tours ({modeLabel}): {Tours.Count} | Stop conflicts: {Tours.Sum(t => t.StopConflicts)} | Assignment conflicts: {Tours.Sum(t => t.AssignmentConflicts)}";
    }

    private string ResolveVehicleLabel(string? vehicleId)
    {
        var id = (vehicleId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(id))
        {
            return string.Empty;
        }

        return _vehicleLabelsById.TryGetValue(id, out var label) ? label : id;
    }

    private void RebuildCalendarDayGroups()
    {
        CalendarDayGroups.Clear();
        foreach (var group in Tours
                     .OrderBy(t => t.TourDateValue ?? DateTime.MaxValue)
                     .ThenBy(t => t.Start, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                     .GroupBy(t => t.TourDateValue?.Date))
        {
            var date = group.Key;
            var items = group.ToList();
            CalendarDayGroups.Add(new TourCalendarDayGroupItem
            {
                Date = date,
                Headline = date.HasValue
                    ? $"Einträge am {date.Value.ToString("dddd, dd.MM.yyyy", UiCulture)}"
                    : "Einträge ohne Datum",
                Tours = new ObservableCollection<TourOverviewItem>(items)
            });
        }
    }

    private string BuildCalendarSummaryText(DateTime scheduleStart, TourRecord tour)
    {
        var customerStopCount = (tour.Stops ?? []).Count(IsCustomerStop);
        return $"{scheduleStart:HH:mm} ({customerStopCount} {(customerStopCount == 1 ? "Stopp" : "Stopps")})";
    }

    private string BuildCalendarWeightText(TourRecord tour)
    {
        var totalWeight = CalculateTourWeightKg(tour);
        return totalWeight > 0 ? $"Total: {totalWeight} kg" : string.Empty;
    }

    private ObservableCollection<TourCalendarCardStopItem> BuildCalendarStops(TourRecord tour)
    {
        var customerStops = (tour.Stops ?? [])
            .Where(IsCustomerStop)
            .OrderBy(s => s.Order > 0 ? s.Order : int.MaxValue)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var items = new ObservableCollection<TourCalendarCardStopItem>();
        for (var index = 0; index < customerStops.Count; index++)
        {
            var stop = customerStops[index];
            _ordersById.TryGetValue((stop.Auftragsnummer ?? string.Empty).Trim(), out var order);

            items.Add(new TourCalendarCardStopItem
            {
                StopLetter = BuildStopMarker(index),
                OrderAddress = (stop.Address ?? string.Empty).Trim(),
                DeliveryAddress = BuildCalendarStopDisplayName(order, stop),
                WindowText = BuildCalendarWindowText(stop),
                ArrivalRangeText = BuildArrivalRangeText(stop),
                DepartureText = BuildCalendarDepartureText(stop),
                DisplayTime = BuildCalendarDisplayTime(stop),
                TimeLabel = "Ankunft",
                ProductLines = BuildCalendarProductLines(order, stop, tour.Id.ToString()),
                WeightText = BuildCalendarStopWeightText(order, stop, tour.Id.ToString())
            });
        }

        return items;
    }

    private static string BuildStopMarker(int index)
    {
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        if (index >= 0 && index < letters.Length)
        {
            return letters[index].ToString();
        }

        return (index + 1).ToString(CultureInfo.InvariantCulture);
    }

    private static string BuildCalendarStopDisplayName(Order? order, TourStopRecord stop)
    {
        var orderName = (order?.CustomerName ?? string.Empty).Trim();
        var stopName = (stop.Name ?? string.Empty).Trim();
        var displayName = !string.IsNullOrWhiteSpace(orderName) ? orderName : stopName;
        var orderNumber = (stop.Auftragsnummer ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(displayName) && !string.IsNullOrWhiteSpace(orderNumber))
        {
            return $"{displayName} ({orderNumber})";
        }

        return displayName;
    }

    private static string BuildCalendarWindowText(TourStopRecord stop)
    {
        var arrivalRange = FormatStoredCalendarWindow(stop);
        if (!string.IsNullOrWhiteSpace(arrivalRange))
        {
            return arrivalRange;
        }

        var start = (stop.TimeWindowStart ?? string.Empty).Trim();
        var end = (stop.TimeWindowEnd ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(start) && string.IsNullOrWhiteSpace(end))
        {
            return string.Empty;
        }

        return $"{start} - {end}".Trim(' ', '-');
    }

    private static string BuildCalendarDepartureText(TourStopRecord stop)
    {
        var departure = (stop.PlannedDeparture ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(departure) ? string.Empty : departure;
    }

    private static string BuildCalendarDisplayTime(TourStopRecord stop)
    {
        var arrival = (stop.PlannedArrival ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(arrival))
        {
            return arrival;
        }

        return (stop.PlannedDeparture ?? string.Empty).Trim();
    }

    private static string BuildArrivalRangeText(TourStopRecord stop)
    {
        return FormatStoredCalendarWindow(stop);
    }

    private static string FormatStoredCalendarWindow(TourStopRecord stop) =>
        string.IsNullOrWhiteSpace(stop.PlannedArrivalOptimistic) || string.IsNullOrWhiteSpace(stop.PlannedArrivalPessimistic)
            ? string.Empty : stop.PlannedArrivalOptimistic.Trim() + " - " + stop.PlannedArrivalPessimistic.Trim();

    private static IReadOnlyList<string> BuildCalendarProductLines(Order? order, TourStopRecord stop, string? tourId = null)
    {
        if (order?.Products is not null && order.Products.Count > 0)
        {
            return OrderDeliveryWeightService.ResolveStopProducts(order, stop.DeliveryId, tourId)
                .Select(p =>
                {
                    var name = (p.Name ?? string.Empty).Trim();
                    var supplier = (p.Supplier ?? string.Empty).Trim();
                    var quantity = OrderProductInfo.NormalizeQuantity(p.Quantity);
                    var weight = OrderProductFormatter.ResolveTotalWeightKg(p);
                    var supplierSuffix = string.IsNullOrWhiteSpace(supplier) ? string.Empty : $" [{supplier}]";
                    return string.IsNullOrWhiteSpace(name)
                        ? $"{quantity}x ({weight:0.##} kg)"
                        : $"{quantity}x {name}{supplierSuffix} ({weight:0.##} kg)";
                })
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToList();
        }

        if (order is not null)
        {
            var orderWeight = OrderDeliveryWeightService.ResolveStopWeightKg(order, stop.DeliveryId, tourId);
            if (orderWeight != 0)
            {
                return [$"Gewicht: {orderWeight:0.##} kg"];
            }
        }

        var fallbackWeight = ParseWeightKg(stop.Gewicht);
        return fallbackWeight != 0 ? [$"Gewicht: {fallbackWeight} kg"] : [];
    }

    private static string BuildCalendarStopWeightText(Order? order, TourStopRecord stop, string? tourId = null)
    {
        if (order is not null)
        {
            var total = OrderDeliveryWeightService.ResolveStopWeightKg(order, stop.DeliveryId, tourId);
            return $"Total: {total:0.##} kg";
        }

        var fallbackWeight = ParseWeightKg(stop.Gewicht);
        return fallbackWeight != 0 ? $"Total: {fallbackWeight:0.##} kg" : string.Empty;
    }

    private bool TryBuildReorderedStops(
        TourRecord tour,
        TourStopRecord sourceStop,
        TourStopRecord? targetStop,
        bool insertAfterTarget,
        out List<TourStopRecord> reorderedStops)
    {
        reorderedStops = new List<TourStopRecord>();
        var movableStops = tour.Stops.Where(s => !IsCompanyStop(s)).ToList();
        if (movableStops.Count < 2)
        {
            return false;
        }

        var sourceIndex = movableStops.IndexOf(sourceStop);
        if (sourceIndex < 0)
        {
            return false;
        }

        var targetIndex = targetStop is null || IsCompanyStop(targetStop)
            ? movableStops.Count
            : movableStops.IndexOf(targetStop);
        if (targetIndex < 0)
        {
            return false;
        }

        var moved = movableStops[sourceIndex];
        movableStops.RemoveAt(sourceIndex);

        if (sourceIndex < targetIndex)
        {
            targetIndex--;
        }

        if (insertAfterTarget && targetStop is not null && !IsCompanyStop(targetStop))
        {
            targetIndex++;
        }

        targetIndex = Math.Clamp(targetIndex, 0, movableStops.Count);
        if (targetIndex == sourceIndex)
        {
            return false;
        }

        movableStops.Insert(targetIndex, moved);

        var previewTour = CloneTour(tour);
        RebuildTourStopsWithAnchors(previewTour, movableStops);
        reorderedStops = previewTour.Stops;
        return true;
    }

    private TourOrderMetrics BuildTourOrderMetrics(TourRecord tour, List<TourStopRecord>? orderedStopsOverride = null)
    {
        var scheduleSource = orderedStopsOverride is null
            ? tour
            : new TourRecord
            {
                Date = tour.Date,
                StartTime = tour.StartTime,
                ScheduleTrafficBufferPercentages = tour.ScheduleTrafficBufferPercentages.ToList(),
                TravelTimeCache = new Dictionary<string, int>(tour.TravelTimeCache),
                TravelTimeProfileCache = (tour.TravelTimeProfileCache ?? new Dictionary<string, TourTravelTimeProfile>()).ToDictionary(
                    kv => kv.Key,
                    kv => new TourTravelTimeProfile
                    {
                        OptimisticMinutes = kv.Value.OptimisticMinutes,
                        RealisticMinutes = kv.Value.RealisticMinutes,
                        PessimisticMinutes = kv.Value.PessimisticMinutes,
                        DistanceKm = kv.Value.DistanceKm
                    }),
                Stops = orderedStopsOverride
            };

        var schedule = orderedStopsOverride is null ? TourScheduleService.ReadSchedule(tour) : _scheduleService.BuildSchedule(scheduleSource);
        var totalDurationMinutes = Math.Max(0, (int)Math.Round((schedule.End - schedule.Start).TotalMinutes));
        var orderedStops = (orderedStopsOverride ?? tour.Stops)
            .OrderBy(s => s.Order)
            .ToList();
        var routeDistanceKm = orderedStopsOverride is null && HasCompleteRouteGeometry(tour, orderedStops)
            ? _routeOptimizationService.ComputeTotalDistanceKm(
                tour.RouteGeometryPoints,
                point => point.Latitude,
                point => point.Longitude)
            : CalculateRouteDistanceKm(orderedStops);

        return new TourOrderMetrics(
            EndTime: schedule.End.ToString("HH:mm"),
            EndMinutes: (int)Math.Round(schedule.End.TimeOfDay.TotalMinutes),
            PessimisticEndTime: (schedule.PessimisticEnd ?? schedule.End).ToString("HH:mm"),
            PessimisticEndMinutes: (int)Math.Round((schedule.PessimisticEnd ?? schedule.End).TimeOfDay.TotalMinutes),
            DurationMinutes: totalDurationMinutes,
            DistanceKm: routeDistanceKm);
    }

    private double CalculateRouteDistanceKm(IReadOnlyList<TourStopRecord> orderedStops)
    {
        var points = orderedStops
            .Select(stop => new
            {
                Lat = stop.Lat,
                Lon = stop.Lon ?? stop.Lng
            })
            .Where(p => p.Lat.HasValue && p.Lon.HasValue)
            .Select(p => new GeoPoint(p.Lat!.Value, p.Lon!.Value))
            .ToList();

        return _routeOptimizationService.ComputeTotalDistanceKm(points, p => p.Latitude, p => p.Longitude);
    }

    private static bool HasCompleteRouteGeometry(TourRecord tour, IReadOnlyList<TourStopRecord> orderedStops)
    {
        var geometry = tour.RouteGeometryPoints;
        if (geometry is null || geometry.Count < 2)
        {
            return false;
        }

        var routedStops = orderedStops
            .Where(stop => !IsPauseStop(stop))
            .Where(stop => stop.Lat.HasValue && (stop.Lon ?? stop.Lng).HasValue)
            .ToList();
        if (routedStops.Count < 2)
        {
            return false;
        }

        var geometryStart = geometry[0];
        var geometryEnd = geometry[^1];
        var routeStart = routedStops[0];
        var routeEnd = routedStops[^1];
        return AreCoordinatesClose(geometryStart, routeStart) && AreCoordinatesClose(geometryEnd, routeEnd);
    }

    private static bool AreCoordinatesClose(GeoPoint geometryPoint, TourStopRecord stop)
    {
        var longitude = stop.Lon ?? stop.Lng;
        return stop.Lat.HasValue && longitude.HasValue &&
               Math.Abs(geometryPoint.Latitude - stop.Lat.Value) <= 0.001d &&
               Math.Abs(geometryPoint.Longitude - longitude.Value) <= 0.001d;
    }

    private static string FormatSignedMinutes(int deltaMinutes)
    {
        if (deltaMinutes == 0)
        {
            return "±0 min";
        }

        var sign = deltaMinutes > 0 ? "+" : "-";
        return $"{sign}{Math.Abs(deltaMinutes)} min";
    }

    private static string FormatEtaRangeSuffix(TourOrderMetrics metrics)
    {
        if (string.IsNullOrWhiteSpace(metrics.PessimisticEndTime) ||
            string.Equals(metrics.EndTime, metrics.PessimisticEndTime, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return $" (bis {metrics.PessimisticEndTime})";
    }

    private static string FormatSignedDistance(double deltaKm)
    {
        if (Math.Abs(deltaKm) < 0.05d)
        {
            return "±0.0 km";
        }

        var sign = deltaKm > 0 ? "+" : "-";
        return $"{sign}{Math.Abs(deltaKm):0.0} km";
    }

    private static string FormatDuration(int totalMinutes)
    {
        var safeMinutes = Math.Max(0, totalMinutes);
        var hours = safeMinutes / 60;
        var minutes = safeMinutes % 60;
        return $"{hours}h {minutes:00}m";
    }

    private static string ResolveWebfleetStatusText(WebfleetDispatchRecord? dispatch)
    {
        if (dispatch is null || string.IsNullOrWhiteSpace(dispatch.State) ||
            string.Equals(dispatch.State, "not_sent", StringComparison.OrdinalIgnoreCase))
        {
            return "Nicht gesendet";
        }

        return dispatch.State.Trim().ToLowerInvariant() switch
        {
            "sent" => "Gesendet",
            "partially_sent" => "Teilweise gesendet",
            "failed" or "error" => "Versandfehler",
            "completed" => "Abgeschlossen",
            _ => dispatch.State.Trim().Replace('_', ' ')
        };
    }

    private static string ResolveOperationalStatusText(TourRecord tour, int warningCount, string webfleetStatus)
    {
        if (tour.IsArchived)
        {
            return "Archiviert";
        }

        if (warningCount > 0)
        {
            return "Prüfung nötig";
        }

        if (string.Equals(webfleetStatus, "Abgeschlossen", StringComparison.OrdinalIgnoreCase))
        {
            return "Abgeschlossen";
        }

        if (!string.Equals(webfleetStatus, "Nicht gesendet", StringComparison.OrdinalIgnoreCase))
        {
            return "Gesendet";
        }

        return "Bereit";
    }

    private (string Label, string Background, string Foreground, string Glyph) ResolveTourOverviewStatus(
        TourRecord tour,
        DateTime? parsedDate)
    {
        var tourDate = parsedDate?.Date ?? DateTime.MaxValue.Date;
        if (tourDate < DateTime.Today)
        {
            return ("Abgeschlossen", "#DCFCE7", "#15803D", "\uE73E");
        }

        if (tourDate == DateTime.Today)
        {
            return ("Aktiv", "#F3E8FF", "#7E22CE", "\uE768");
        }

        var avisoStates = (tour.Stops ?? [])
            .Where(stop => IsCustomerStop(stop) && !IsManualStop(stop))
            .Select(ExtractOrderIdFromStop)
            .Where(orderId => !string.IsNullOrWhiteSpace(orderId))
            .Select(orderId => orderId.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(orderId => _ordersById.TryGetValue(orderId, out var order) ? order : null)
            .Select(order => string.IsNullOrWhiteSpace(order?.AvisoStatus) ? "nicht avisiert" : order.AvisoStatus.Trim())
            .Concat((tour.Stops ?? []).Where(IsManualStop).Where(x => x.ManualAvisoStatus != "Keine Avisierung nötig").Select(x => x.ManualAvisoStatus))
            .ToList();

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

    private static void RebuildTourStopsWithAnchors(TourRecord tour, List<TourStopRecord> movableStops)
    {
        var start = tour.Stops.FirstOrDefault(s => string.Equals(s.Id, TourStopIdentity.CompanyStartStopId, StringComparison.OrdinalIgnoreCase));
        var end = tour.Stops.FirstOrDefault(s => string.Equals(s.Id, TourStopIdentity.CompanyEndStopId, StringComparison.OrdinalIgnoreCase));
        if (start is null || end is null)
        {
            // Fallback for unexpected legacy data without explicit company anchors.
            tour.Stops = movableStops;
            for (var i = 0; i < tour.Stops.Count; i++)
            {
                tour.Stops[i].Order = i + 1;
            }

            return;
        }

        tour.Stops = [start, .. movableStops, end];
        for (var i = 0; i < tour.Stops.Count; i++)
        {
            tour.Stops[i].Order = i + 1;
        }
    }

    private static string ExtractOrderIdFromStop(TourStopRecord stop)
    {
        if (IsPauseStop(stop))
        {
            return string.Empty;
        }

        var orderNumber = (stop.Auftragsnummer ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(orderNumber))
        {
            return orderNumber;
        }

        var id = (stop.Id ?? string.Empty).Trim();
        if (id.StartsWith("auftrag:", StringComparison.OrdinalIgnoreCase))
        {
            return id["auftrag:".Length..];
        }

        return id;
    }

    private string ResolveVehicleShortLabel(string? vehicleId)
    {
        var label = ResolveVehicleLabel(vehicleId);
        if (string.IsNullOrWhiteSpace(label))
        {
            return label;
        }

        // Keep the table compact: hide license plate suffix like " [TG 123456]".
        var bracketIndex = label.LastIndexOf(" [", StringComparison.Ordinal);
        if (bracketIndex > 0 && label.EndsWith(']'))
        {
            return label[..bracketIndex].Trim();
        }

        return label;
    }

    private string BuildVehicleOverviewText(TourRecord tour)
    {
        var lines = BuildVehicleTrailerOverviewLines(
            tour.VehicleId,
            tour.TrailerId,
            tour.SecondaryVehicleId,
            tour.SecondaryTrailerId,
            useShortVehicleLabel: true, additionalVehicles: tour.AdditionalVehicles);

        return lines.Count == 0 ? "-" : string.Join(Environment.NewLine, lines);
    }

    private string BuildTrailerOverviewText(TourRecord tour)
    {
        var lines = BuildVehicleAssignments(
            tour.VehicleId,
            tour.TrailerId,
            tour.SecondaryVehicleId,
            tour.SecondaryTrailerId, tour.AdditionalVehicles)
            .Select(x => ResolveTrailerLabel(x.TrailerId))
            .Select(x => string.IsNullOrWhiteSpace(x) ? "-" : x)
            .ToList();

        return lines.Count == 0 ? "-" : string.Join(Environment.NewLine, lines);
    }

    private List<string> BuildVehicleTrailerOverviewLines(
        string? vehicleId,
        string? trailerId,
        string? secondaryVehicleId,
        string? secondaryTrailerId,
        bool useShortVehicleLabel, IReadOnlyList<TourVehicleAssignment>? additionalVehicles = null)
    {
        return BuildVehicleAssignments(vehicleId, trailerId, secondaryVehicleId, secondaryTrailerId, additionalVehicles)
            .Select(x =>
            {
                var vehicleLabel = useShortVehicleLabel
                    ? ResolveVehicleShortLabel(x.VehicleId)
                    : ResolveVehicleLabel(x.VehicleId);
                var trailerLabel = ResolveTrailerLabel(x.TrailerId);
                return $"{(string.IsNullOrWhiteSpace(vehicleLabel) ? "-" : vehicleLabel)} & {(string.IsNullOrWhiteSpace(trailerLabel) ? "-" : trailerLabel)}";
            })
            .ToList();
    }

    private string ResolveTrailerLabel(string? trailerId)
    {
        var id = (trailerId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(id))
        {
            return string.Empty;
        }

        return _trailerLabelsById.TryGetValue(id, out var label) ? label : id;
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

    private string BuildEmployeeFirstNameText(IEnumerable<string> employeeIds)
    {
        var firstNames = employeeIds
            .Select(ResolveEmployeeLabel)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(ExtractFirstName)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();

        return string.Join(", ", firstNames);
    }

    private static string ExtractFirstName(string label)
    {
        var parts = (label ?? string.Empty)
            .Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? string.Empty : parts[0];
    }

    private void LoadSelectedTourStops()
    {
        SelectedTourStops.Clear();
        SelectedTourStop = null;
        if (SelectedTour?.Source is null)
        {
            return;
        }

        var orderedStops = SelectedTour.Source.Stops
            .OrderBy(GetStopDisplayOrderGroup)
            .ThenBy(s => s.Order)
            .ToList();
        var customerStopIndex = 0;
        var timingPreview = _getMapLoadedTourId() == SelectedTour.TourId
            ? _getMapTimingPreview(SelectedTour.TourId)
            : new Dictionary<string, TourTimingPreview>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < orderedStops.Count; index++)
        {
            var stop = orderedStops[index];
            var isCompanyStop = IsCompanyStop(stop);
            var isPauseStop = IsPauseStop(stop);
            var stopMarker = isCompanyStop || isPauseStop ? string.Empty : BuildStopMarker(customerStopIndex++);
            var isRouteStart = index == 0;
            var isRouteEnd = index == orderedStops.Count - 1;
            timingPreview.TryGetValue(BuildTimingPreviewKey(stop), out var preview);
            var arrival = !string.IsNullOrWhiteSpace(preview?.Arrival)
                ? preview.Arrival
                : stop.PlannedArrival ?? string.Empty;
            var departure = !string.IsNullOrWhiteSpace(preview?.Departure)
                ? preview.Departure
                : stop.PlannedDeparture ?? string.Empty;
            Order? sourceOrder = null;
            if (!isCompanyStop && !isPauseStop)
            {
                _ordersById.TryGetValue((stop.Auftragsnummer ?? string.Empty).Trim(), out sourceOrder);
            }
            var isArchivedOrder = sourceOrder?.IsArchived == true;

            SelectedTourStops.Add(new TourStopOverviewItem
            {
                SourceTourId = SelectedTour.TourId,
                Source = stop,
                IsCompanyStop = isCompanyStop,
                IsPauseStop = isPauseStop,
                IsManualStop = IsManualStop(stop),
                IsRouteStart = isRouteStart,
                IsRouteEnd = isRouteEnd,
                IsArchivedOrder = isArchivedOrder,
                Order = stopMarker,
                OrderNumber = isCompanyStop || isPauseStop ? string.Empty : stop.Auftragsnummer ?? string.Empty,
                Name = isCompanyStop ? NormalizeCompanyStopName(stop.Name) : (isPauseStop ? "Pause" : stop.Name),
                Address = isCompanyStop || isPauseStop ? string.Empty : stop.Address,
                Window = isCompanyStop || isPauseStop ? string.Empty : BuildCalendarWindowText(stop),
                Arrival = arrival,
                ArrivalRangeText = isCompanyStop
                    ? string.Empty
                    : !string.IsNullOrWhiteSpace(preview?.ArrivalRange)
                        ? preview.ArrivalRange
                        : BuildArrivalRangeText(stop),
                Departure = departure,
                Weight = isCompanyStop || isPauseStop ? string.Empty : BuildStopWeightText(sourceOrder, stop, SelectedTour.TourId.ToString()),
                Conflict = isCompanyStop || isPauseStop ? string.Empty : (stop.ScheduleConflict ? (string.IsNullOrWhiteSpace(stop.ScheduleConflictText) ? "Yes" : stop.ScheduleConflictText) : string.Empty),
                HasConflict = !isCompanyStop && !isPauseStop && stop.ScheduleConflict,
                ServiceTimeText = isCompanyStop || isPauseStop ? string.Empty : $"{Math.Max(0, stop.ServiceMinutes)} min Aufenthalt",
                DeliveryType = sourceOrder?.DeliveryType ?? string.Empty,
                OrderStatus = sourceOrder?.OrderStatus ?? string.Empty,
                AvisoStatus = IsManualStop(stop) ? stop.ManualAvisoStatus : sourceOrder?.AvisoStatus ?? string.Empty,
                HasNotes = !string.IsNullOrWhiteSpace(sourceOrder?.Notes),
                NotesPreview = BuildNotesPreview(sourceOrder?.Notes),
                PinStatusText = sourceOrder?.IsLocationManuallySet == true
                    ? (sourceOrder.ManualLocationRequiresReview ? "Manueller Pin · prüfen" : "Pin manuell gesetzt")
                    : string.Empty,
                PauseDurationText = isPauseStop ? $"{Math.Max(0, stop.ServiceMinutes)} min" : string.Empty,
                PauseTimeRangeText = isPauseStop ? BuildPauseTimeRangeText(arrival, departure) : string.Empty
            });
        }

    }

    private static int GetStopDisplayOrderGroup(TourStopRecord stop)
    {
        if (string.Equals(stop.Id, TourStopIdentity.CompanyStartStopId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(stop.Auftragsnummer, TourStopIdentity.CompanyStartOrderNumber, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (string.Equals(stop.Id, TourStopIdentity.CompanyEndStopId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(stop.Auftragsnummer, TourStopIdentity.CompanyEndOrderNumber, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        return 1;
    }

    private void UpdateSelectedTourSummary()
    {
        SelectedTourWarnings.Clear();
        OnPropertyChanged(nameof(HasSelectedTourAddressReview));
        if (SelectedTour?.Source is null)
        {
            SelectedTourLoadSummaryText = string.Empty;
            SelectedTourStatusText = "Keine Tour ausgewählt";
            SelectedTourTimeText = "-";
            SelectedTourDistanceText = "-";
            SelectedTourDurationText = "-";
            SelectedTourServiceTimeText = "-";
            SelectedTourWebfleetText = "Nicht gesendet";
            SelectedTourTotalWeightValueText = "0 kg";
            SelectedTourCapacityValueText = "-";
            SelectedTourCapacityPercentText = string.Empty;
            SelectedTourVehicleAssignmentText = "-";
            SelectedTourEmployeeText = "–";
            OnPropertyChanged(nameof(HasSelectedTourWarnings));
            return;
        }

        var tour = SelectedTour.Source;
        var totalWeight = CalculateTourWeightKg(tour);
        SelectedTourTotalWeightValueText = $"{totalWeight:N0} kg";

        var assignments = BuildVehicleAssignments(
            SelectedTour.Source.VehicleId,
            SelectedTour.Source.TrailerId,
            SelectedTour.Source.SecondaryVehicleId,
            SelectedTour.Source.SecondaryTrailerId, SelectedTour.Source.AdditionalVehicles);

        var loadSummaryLines = new List<string>();
        for (var i = 0; i < assignments.Count; i++)
        {
            var assignment = assignments[i];
            var display = VehicleCombinationDisplayResolver.Resolve(_vehicleData, assignment.VehicleId, assignment.TrailerId);
            var prefix = assignments.Count > 1 ? $"Fahrzeug {i + 1}: " : string.Empty;
            if (display.HasVehiclePayload)
            {
                loadSummaryLines.Add($"{prefix}Ladegewicht: {display.VehiclePayloadKg} kg");
            }

            if (display.TrailerLoadKg.HasValue)
            {
                loadSummaryLines.Add($"{prefix}Anhängelast: {display.TrailerLoadKg} kg");
            }
        }

        SelectedTourLoadSummaryText = string.Join(Environment.NewLine, loadSummaryLines);
        var totalCapacityKg = assignments
            .Select(assignment => VehicleCombinationDisplayResolver.Resolve(_vehicleData, assignment.VehicleId, assignment.TrailerId))
            .Sum(display => display.VehiclePayloadKg.GetValueOrDefault() + display.TrailerLoadKg.GetValueOrDefault());
        SelectedTourCapacityValueText = totalCapacityKg <= 0
            ? "-"
            : $"{totalWeight:N0} / {totalCapacityKg:N0} kg";
        SelectedTourCapacityPercentText = totalCapacityKg <= 0
            ? string.Empty
            : $"{(double)totalWeight / totalCapacityKg:P0} ausgelastet";

        var assignmentLines = assignments.Select((assignment, index) =>
        {
            var display = VehicleCombinationDisplayResolver.Resolve(_vehicleData, assignment.VehicleId, assignment.TrailerId);
            var prefix = assignments.Count > 1 ? $"Gespann {index + 1}: " : string.Empty;
            var vehicle = string.IsNullOrWhiteSpace(display.VehicleLabel) ? "–" : display.VehicleLabel;
            return string.IsNullOrWhiteSpace(display.TrailerLabel)
                ? $"{prefix}{vehicle}"
                : $"{prefix}{vehicle} + {display.TrailerLabel}";
        }).ToList();
        SelectedTourVehicleAssignmentText = assignmentLines.Count == 0 ? "–" : string.Join(Environment.NewLine, assignmentLines);

        var employeeNames = (tour.EmployeeIds ?? [])
            .Select(ResolveEmployeeLabel)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();
        var employeeText = employeeNames.Count == 0 ? "–" : string.Join(", ", employeeNames);
        SelectedTourEmployeeText = employeeText;

        var metrics = BuildTourOrderMetrics(tour);
        var serviceMinutes = (tour.Stops ?? []).Where(IsCustomerStop).Sum(stop => Math.Max(0, stop.ServiceMinutes));
        SelectedTourTimeText = $"{tour.StartTime}–{metrics.EndTime}";
        SelectedTourDistanceText = $"{metrics.DistanceKm:0.0} km";
        SelectedTourDurationText = FormatDuration(metrics.DurationMinutes);
        SelectedTourServiceTimeText = FormatDuration(serviceMinutes);
        SelectedTourWebfleetText = ResolveWebfleetStatusText(tour.WebfleetDispatch);

        var warnings = BuildPlanningWarnings(_loadedTours, tour.Id).ToList();
        if ((tour.EmployeeIds ?? []).Count == 0)
        {
            warnings.Add(new TourPlanningWarningItem("Personal", "Der Tour ist kein Mitarbeiter zugewiesen.", "Mitarbeiter in «Tour bearbeiten» zuweisen."));
        }

        if (BuildVehicleAssignments(tour.VehicleId, tour.TrailerId, tour.SecondaryVehicleId, tour.SecondaryTrailerId, tour.AdditionalVehicles).Count == 0)
        {
            warnings.Add(new TourPlanningWarningItem("Fahrzeug", "Der Tour ist kein Fahrzeug zugewiesen.", "Fahrzeug in «Tour bearbeiten» zuweisen."));
        }

        foreach (var warning in warnings.Distinct())
        {
            SelectedTourWarnings.Add(new TourWarningDisplayItem
            {
                Title = warning.Title,
                Message = warning.Message,
                Suggestion = warning.Suggestion
            });
        }

        SelectedTourStatusText = ResolveOperationalStatusText(tour, SelectedTourWarnings.Count, SelectedTourWebfleetText);
        OnPropertyChanged(nameof(HasSelectedTourWarnings));
    }

    private static int ParseWeightKg(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        var numericText = new string(text
            .Where(character => char.IsDigit(character) || character is '.' or ',' or '-' or '+')
            .ToArray())
            .Replace(',', '.');
        if (double.TryParse(numericText, NumberStyles.Float, CultureInfo.InvariantCulture, out var localizedValue))
        {
            return (int)Math.Ceiling(localizedValue);
        }

        return 0;
    }

    private static string BuildStopWeightText(Order? order, TourStopRecord stop, string? tourId = null)
    {
        var weight = order is null ? ParseWeightKg(stop.Gewicht) :
            (int)Math.Ceiling(OrderDeliveryWeightService.ResolveStopWeightKg(order, stop.DeliveryId, tourId));
        return weight != 0 ? $"{weight:N0} kg" : string.Empty;
    }

    private static string BuildNotesPreview(string? notes)
    {
        var normalized = string.Join(" ", (notes ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return normalized.Length <= 90 ? normalized : $"{normalized[..87]}...";
    }

    private string? _savedAssignmentState;
    private string CaptureEditorAssignment() => System.Text.Json.JsonSerializer.Serialize(new
    {
        EditorDate,
        EditorStartTime,
        Vehicle = SelectedVehicle?.Id ?? string.Empty,
        Trailer = SelectedTrailer?.Id ?? string.Empty,
        Employees = AvailableEmployees.Where(x => x.IsSelected).Select(x => x.Id).OrderBy(x => x).ToArray()
    });
    public override bool HasUnsavedChanges => SelectedTour is not null &&
        ((_savedAssignmentState is not null && _savedAssignmentState != CaptureEditorAssignment()) ||
         EditorIsFull != SelectedTour.Source.IsFull);

    private void SyncEditorFromSelection()
    {
        EditorIsFull = SelectedTour?.Source.IsFull == true;
        _editorSyncInProgress = true;
        try
        {
            if (SelectedTour?.Source is null)
            {
                EditorDate = string.Empty;
                EditorStartTime = "08:00";
                SelectedVehicle = AvailableVehicles.FirstOrDefault();
                SelectedTrailer = AvailableTrailers.FirstOrDefault();
                foreach (var employee in AvailableEmployees)
                {
                    employee.IsSelected = false;
                }

                EditorConflictText = string.Empty;
                return;
            }

            var source = SelectedTour.Source;
            EditorDate = source.Date;
            EditorStartTime = source.StartTime;
            SelectedVehicle = AvailableVehicles.FirstOrDefault(v => v.Id == (source.VehicleId ?? string.Empty)) ?? AvailableVehicles.FirstOrDefault();
            SelectedTrailer = AvailableTrailers.FirstOrDefault(v => v.Id == (source.TrailerId ?? string.Empty)) ?? AvailableTrailers.FirstOrDefault();

            var selectedEmployees = new HashSet<string>(source.EmployeeIds ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (var employee in AvailableEmployees)
            {
                employee.IsSelected = selectedEmployees.Contains(employee.Id);
            }
        }
        finally
        {
            _editorSyncInProgress = false;
            _savedAssignmentState = CaptureEditorAssignment();
        }

        UpdateEditorConflictPreview();
    }

    private void UpdateEditorConflictPreview()
    {
        if (_editorSyncInProgress || SelectedTour?.Source is null)
        {
            return;
        }

        var selectedTourId = SelectedTour.TourId;
        var previewTours = _loadedTours
            .Select(CloneTour)
            .ToList();

        var preview = previewTours.FirstOrDefault(t => t.Id == selectedTourId);
        if (preview is null)
        {
            EditorConflictText = string.Empty;
            return;
        }

        preview.Date = (EditorDate ?? string.Empty).Trim();
        preview.StartTime = (EditorStartTime ?? string.Empty).Trim();
        preview.VehicleId = SelectedVehicle?.Id;
        preview.TrailerId = SelectedTrailer?.Id;
        preview.EmployeeIds = AvailableEmployees.Where(e => e.IsSelected).Select(e => e.Id).ToList();

        var warnings = BuildPlanningWarnings(previewTours, selectedTourId);
        if (warnings.Count == 0)
        {
            EditorConflictText = "Keine Konflikte in aktueller Auswahl.";
            return;
        }

        var previewLines = warnings
            .Take(3)
            .Select(x => $"{x.Title}: {x.Message}")
            .ToList();

        var remaining = warnings.Count - previewLines.Count;
        if (remaining > 0)
        {
            previewLines.Add($"+{remaining} weitere Warnung(en)");
        }

        EditorConflictText = string.Join(" | ", previewLines);
    }

    private static TourRecord CloneTour(TourRecord source)
    {
        return new TourRecord
        {
            Id = source.Id,
            AddressReviewOrderIds = source.AddressReviewOrderIds.ToList(),
            AddressReviewRoutingError = source.AddressReviewRoutingError,
            RouteGeometrySignature = source.RouteGeometrySignature,
            RouteGeometryPoints = (source.RouteGeometryPoints ?? []).Select(point => new GeoPoint(point.Latitude, point.Longitude)).ToList(),
            Date = source.Date,
            Name = source.Name,
            StartTime = source.StartTime,
            ScheduleVersion = source.ScheduleVersion,
            ScheduleCalculatedAtUtc = source.ScheduleCalculatedAtUtc,
            ScheduleTrafficBufferPercentages = source.ScheduleTrafficBufferPercentages.ToList(),
            RouteMode = source.RouteMode,
            VehicleId = source.VehicleId,
            TrailerId = source.TrailerId,
            SecondaryVehicleId = source.SecondaryVehicleId,
            SecondaryTrailerId = source.SecondaryTrailerId,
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
            LoadPlanPackages = (source.LoadPlanPackages ?? []).Select(item => new TourLoadPlanPackage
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
            }).ToList(),
            LoadPlanSourceSignature = source.LoadPlanSourceSignature,
            LoadPlanSavedAtUtc = source.LoadPlanSavedAtUtc,
            ConcurrencyToken = source.ConcurrencyToken,
            EmployeeIds = source.EmployeeIds.ToList(),
            AdditionalMaterials = CloneAdditionalMaterials(source.AdditionalMaterials),
            TravelTimeCache = source.TravelTimeCache.ToDictionary(kv => kv.Key, kv => kv.Value),
            TravelTimeProfileCache = (source.TravelTimeProfileCache ?? new Dictionary<string, TourTravelTimeProfile>()).ToDictionary(
                kv => kv.Key,
                kv => new TourTravelTimeProfile
                {
                    OptimisticMinutes = kv.Value.OptimisticMinutes,
                    RealisticMinutes = kv.Value.RealisticMinutes,
                    PessimisticMinutes = kv.Value.PessimisticMinutes,
                    DistanceKm = kv.Value.DistanceKm
                }),
            Stops = source.Stops.Select(stop => new TourStopRecord
            {
                Id = stop.Id,
                StopKind = stop.StopKind,
                Name = stop.Name,
                Address = stop.Address,
                Auftragsnummer = stop.Auftragsnummer,
                DeliveryId = stop.DeliveryId,
                DeliverySequenceNumber = stop.DeliverySequenceNumber,
                Lat = stop.Lat,
                Lon = stop.Lon,
                Lng = stop.Lng,
                Order = stop.Order,
                TimeWindowStart = stop.TimeWindowStart,
                TimeWindowEnd = stop.TimeWindowEnd,
                PlannedArrivalOptimistic = stop.PlannedArrivalOptimistic,
                ServiceMinutes = stop.ServiceMinutes,
                PlannedArrival = stop.PlannedArrival,
                CalculatedArrivalOptimistic = stop.CalculatedArrivalOptimistic,
                CalculatedArrival = stop.CalculatedArrival,
                CalculatedArrivalPessimistic = stop.CalculatedArrivalPessimistic,
                CalculatedDeparture = stop.CalculatedDeparture,
                CalculatedTrafficBufferMinutes = stop.CalculatedTrafficBufferMinutes,
                ArrivalWindowStart = stop.ArrivalWindowStart,
                ArrivalWindowEnd = stop.ArrivalWindowEnd,
                PlannedArrivalPessimistic = stop.PlannedArrivalPessimistic,
                IsArrivalWindowFixed = stop.IsArrivalWindowFixed,
                PlannedDeparture = stop.PlannedDeparture,
                WaitMinutes = stop.WaitMinutes,
                ScheduleConflict = stop.ScheduleConflict,
                ScheduleConflictText = stop.ScheduleConflictText,
                Gewicht = stop.Gewicht,
                EmployeeInfoText = stop.EmployeeInfoText
            }).ToList()
        };
    }

    private void RaiseCommandStates()
    {
        RaiseCanExecuteChangedIfSupported(RefreshCommand);
        RaiseCanExecuteChangedIfSupported(RecalculateCommand);
        RaiseCanExecuteChangedIfSupported(SaveAssignmentCommand);
        RaiseCanExecuteChangedIfSupported(SaveFullStatusCommand);
        RaiseCanExecuteChangedIfSupported(DeleteTourCommand);
        RaiseCanExecuteChangedIfSupported(ToggleArchiveTourCommand);
        RaiseCanExecuteChangedIfSupported(OpenTourOnMapCommand);
        RaiseCanExecuteChangedIfSupported(EditTourOnMapCommand);
        RaiseCanExecuteChangedIfSupported(EditSelectedTourStopStayMinutesCommand);
        RaiseCanExecuteChangedIfSupported(RemoveSelectedTourStopCommand);
        RaiseCanExecuteChangedIfSupported(EditSelectedTourStopOrderCommand);
    }

    private bool IsTourLockedByMap(int tourId)
        => tourId > 0 && _getMapLoadedTourId() == tourId && _isMapLoadedTourEditing();

    private bool CanModifySelectedTours()
    {
        var selected = SelectedTours.Count > 0
            ? SelectedTours
            : SelectedTour is null ? [] : [SelectedTour];
        return selected.Count > 0 && selected.All(tour => !IsTourLockedByMap(tour.TourId));
    }

    private bool CanModifySelectedTourStop()
        => SelectedTourStop is not null &&
           !SelectedTourStop.IsCompanyStop &&
           !IsTourLockedByMap(SelectedTourStop.SourceTourId);

    private bool EnsureTourCanBeModified(int tourId)
    {
        if (!IsTourLockedByMap(tourId))
        {
            return true;
        }

        ShowMapEditLockNotice();
        return false;
    }

    private void ShowMapEditLockNotice()
    {
        StatusText = "Diese Tour wird aktuell im Karten-Tab bearbeitet. Änderungen sind hier vorübergehend gesperrt.";
        ToastNotificationService.ShowInfo(StatusText);
    }

    private void ToggleDatePopup(bool isFrom)
    {
        IsFromDatePopupOpen = isFrom ? !IsFromDatePopupOpen : false;
        IsToDatePopupOpen = isFrom ? false : !IsToDatePopupOpen;

        if (isFrom && IsFromDatePopupOpen)
        {
            if (FromDate.HasValue)
            {
                _fromCalendarMonth = new DateTime(FromDate.Value.Year, FromDate.Value.Month, 1);
            }

            RebuildFromCalendarDays();
            return;
        }

        if (!isFrom && IsToDatePopupOpen)
        {
            if (ToDate.HasValue)
            {
                _toCalendarMonth = new DateTime(ToDate.Value.Year, ToDate.Value.Month, 1);
            }

            RebuildToCalendarDays();
        }
    }

    private static string BuildTimingPreviewKey(TourStopRecord stop)
    {
        if (IsCompanyStop(stop) || IsPauseStop(stop))
        {
            return (stop.Id ?? string.Empty).Trim();
        }

        var orderId = ExtractOrderIdFromStop(stop);
        return string.IsNullOrWhiteSpace(orderId)
            ? (stop.Id ?? string.Empty).Trim()
            : orderId.Trim();
    }

    private static bool HasIncompleteStopSchedule(TourRecord tour)
    {
        var stops = tour.Stops ?? [];
        return stops.Count > 0 && stops.Any(stop =>
            string.IsNullOrWhiteSpace(stop.PlannedArrival) ||
            string.IsNullOrWhiteSpace(stop.PlannedDeparture) ||
            string.IsNullOrWhiteSpace(stop.PlannedArrivalOptimistic) ||
            string.IsNullOrWhiteSpace(stop.PlannedArrivalPessimistic));
    }

    private void ShiftCalendarMonth(bool isFrom, int monthDelta)
    {
        if (isFrom)
        {
            _fromCalendarMonth = _fromCalendarMonth.AddMonths(monthDelta);
            RebuildFromCalendarDays();
            return;
        }

        _toCalendarMonth = _toCalendarMonth.AddMonths(monthDelta);
        RebuildToCalendarDays();
    }

    private void SetDateFilter(DateTime? fromDate, DateTime? toDate)
    {
        FromDate = fromDate;
        ToDate = toDate;
        ApplyDateFilter();
    }

    private static TourAssignmentSnapshot CaptureAssignment(TourRecord target)
    {
        return new TourAssignmentSnapshot(
            target.Date,
            target.StartTime,
            target.VehicleId,
            target.TrailerId,
            target.SecondaryVehicleId,
            target.SecondaryTrailerId,
            target.EmployeeIds.ToList());
    }

    private static void RestoreAssignment(TourRecord target, TourAssignmentSnapshot snapshot)
    {
        target.Date = snapshot.Date;
        target.StartTime = snapshot.StartTime;
        target.VehicleId = snapshot.VehicleId;
        target.TrailerId = snapshot.TrailerId;
        target.SecondaryVehicleId = snapshot.SecondaryVehicleId;
        target.SecondaryTrailerId = snapshot.SecondaryTrailerId;
        target.EmployeeIds = snapshot.EmployeeIds;
    }

    private static void RaiseCanExecuteChangedIfSupported(ICommand command)
    {
        if (command is AsyncCommand asyncCommand)
        {
            asyncCommand.RaiseCanExecuteChanged();
        }
    }

    private readonly record struct TourAssignmentSnapshot(
        string Date,
        string StartTime,
        string? VehicleId,
        string? TrailerId,
        string? SecondaryVehicleId,
        string? SecondaryTrailerId,
        List<string> EmployeeIds);

    private bool ConfirmPlanningWarnings(IEnumerable<TourRecord> tours, int targetTourId)
    {
        var allTours = (tours ?? [])
            .Where(x => x is not null)
            .ToList();

        var assignmentConflicts = _conflictService.FindSameDayAssignmentConflicts(allTours)
            .Where(c => c.TourIdA == targetTourId || c.TourIdB == targetTourId)
            .ToList();
        if (!ConfirmEmployeeAssignmentConflictWarning(assignmentConflicts))
        {
            return false;
        }

        var warnings = BuildPlanningWarnings(allTours, targetTourId, assignmentConflicts);
        if (warnings.Count == 0)
        {
            return true;
        }

        var grouped = warnings
            .GroupBy(x => x.Title)
            .ToList();

        var lines = new List<string>
        {
            "Folgende Planungswarnungen wurden erkannt:",
            string.Empty
        };

        foreach (var group in grouped)
        {
            lines.Add($"{group.Key}:");
            foreach (var item in group.Take(6))
            {
                lines.Add($"- {item.Message}");
                if (!string.IsNullOrWhiteSpace(item.Suggestion))
                {
                    lines.Add($"  Vorschlag: {item.Suggestion}");
                }
            }

            var remaining = group.Count() - 6;
            if (remaining > 0)
            {
                lines.Add($"- ... und {remaining} weitere");
            }

            lines.Add(string.Empty);
        }

        lines.Add("Trotzdem speichern?");
        return Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                   string.Join(Environment.NewLine, lines),
                   "Planungswarnung",
                   MessageBoxButton.YesNo,
                   MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    private IReadOnlyList<TourPlanningWarningItem> BuildPlanningWarnings(
        IEnumerable<TourRecord> tours,
        int targetTourId,
        IReadOnlyList<TourAssignmentConflict>? knownAssignmentConflicts = null)
    {
        var allTours = (tours ?? [])
            .Where(x => x is not null)
            .ToList();
        var targetTour = allTours.FirstOrDefault(x => x.Id == targetTourId);
        if (targetTour is null)
        {
            return Array.Empty<TourPlanningWarningItem>();
        }

        var warnings = new List<TourPlanningWarningItem>();
        if (targetTour.AddressReviewOrderIds.Count > 0)
            warnings.Add(new TourPlanningWarningItem(TourAddressReviewService.Warning,
                "Aufträge: " + string.Join(", ", targetTour.AddressReviewOrderIds) + ". " + targetTour.AddressReviewRoutingError,
                "Lieferadressen, Route und Zeiten prüfen und anschließend «Adressänderung geprüft» bestätigen."));

        var assignmentConflicts = (knownAssignmentConflicts ?? _conflictService.FindSameDayAssignmentConflicts(allTours))
            .Where(c => c.TourIdA == targetTourId || c.TourIdB == targetTourId)
            .Where(c => !string.Equals((c.ResourceType ?? string.Empty).Trim(), "Mitarbeiter", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals((c.ResourceType ?? string.Empty).Trim(), "employee", StringComparison.OrdinalIgnoreCase))
            .Select(BuildAssignmentConflictDisplayText)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var conflictText in assignmentConflicts)
        {
            warnings.Add(new TourPlanningWarningItem(
                Title: "Doppelbelegung",
                Message: conflictText,
                Suggestion: "Startzeit oder Datum verschieben oder andere Ressourcen zuweisen."));
        }

        var schedulePreview = _scheduleService.BuildSchedule(targetTour);
        var orderedStops = (targetTour.Stops ?? [])
            .OrderBy(s => s.Order > 0 ? s.Order : int.MaxValue)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (var i = 0; i < schedulePreview.Stops.Count && i < orderedStops.Count; i++)
        {
            var scheduleEntry = schedulePreview.Stops[i];
            var stop = orderedStops[i];
            if (!scheduleEntry.HasConflict)
            {
                continue;
            }

            var stopLabel = string.IsNullOrWhiteSpace(stop.Auftragsnummer)
                ? stop.Name
                : $"{stop.Name} ({stop.Auftragsnummer})";

            warnings.Add(new TourPlanningWarningItem(
                Title: "Zeitfenster",
                Message: $"{stopLabel}: {scheduleEntry.ConflictText}",
                Suggestion: "Zeitfenster anpassen, Startzeit vorziehen oder Aufenthaltszeit reduzieren."));
        }

        var assignments = BuildVehicleAssignments(
            targetTour.VehicleId,
            targetTour.TrailerId,
            targetTour.SecondaryVehicleId,
            targetTour.SecondaryTrailerId, targetTour.AdditionalVehicles);

        var totalWeight = CalculateTourWeightKg(targetTour);
        var capacity = TourCapacityWarningService.EvaluateFleet(_vehicleData, assignments, totalWeight);
        if (capacity.IsOverCapacity)
        {
            var overloadKg = capacity.AllowedWeightKg.HasValue
                ? Math.Max(0, totalWeight - capacity.AllowedWeightKg.Value)
                : 0;
            warnings.Add(new TourPlanningWarningItem(
                Title: "Überladung",
                Message: capacity.AllowedWeightKg.HasValue
                    ? $"Totalgewicht {totalWeight} kg, zulässig {capacity.AllowedWeightKg.Value} kg, Überladung {overloadKg} kg."
                    : $"Totalgewicht {totalWeight} kg ist höher als die bekannte Kapazität.",
                Suggestion: "Tour aufteilen oder Fahrzeug/Anhänger mit höherer Kapazität wählen."));
        }

        foreach (var assignment in assignments)
        {
            if (string.IsNullOrWhiteSpace(assignment.TrailerId))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(assignment.VehicleId))
            {
                warnings.Add(new TourPlanningWarningItem(
                    Title: "Fahrzeugklasse",
                    Message: $"Anhänger {ResolveTrailerLabel(assignment.TrailerId)} ist ohne Zugfahrzeug zugewiesen.",
                    Suggestion: "Passendes Zugfahrzeug zuweisen oder Anhänger entfernen."));
                continue;
            }

            var hasActiveCombination = _vehicleData.VehicleCombinations.Any(x =>
                x.Active &&
                string.Equals(x.VehicleId, assignment.VehicleId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.TrailerId, assignment.TrailerId, StringComparison.OrdinalIgnoreCase));

            if (!hasActiveCombination)
            {
                warnings.Add(new TourPlanningWarningItem(
                    Title: "Fahrzeugklasse",
                    Message: $"Keine aktive Kombination für {ResolveVehicleLabel(assignment.VehicleId)} + {ResolveTrailerLabel(assignment.TrailerId)}.",
                    Suggestion: "Kombination in Fahrzeugverwaltung aktivieren oder kompatible Kombination wählen."));
            }
        }

        return warnings
            .DistinctBy(x => $"{x.Title}|{x.Message}", StringComparer.OrdinalIgnoreCase)
            .ToList();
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

    private int CalculateTourWeightKg(TourRecord tour)
    {
        var orderWeight = OrderDeliveryWeightService.ResolveTourOrderWeightKg(tour, _ordersById.Values);

        return orderWeight + (int)Math.Ceiling((tour.AdditionalMaterials ?? []).Sum(x => Math.Max(0, x.WeightKg)));
    }

    private static List<TourAdditionalMaterial> CloneAdditionalMaterials(IEnumerable<TourAdditionalMaterial>? materials) =>
        (materials ?? []).Select(x => new TourAdditionalMaterial
        {
            GroupId = x.GroupId,
            GroupName = x.GroupName,
            WeightKg = Math.Max(0, x.WeightKg),
            RequiresLoadingSpace = x.RequiresLoadingSpace || (x.Items ?? []).Any(i => i.RequiresLoadingSpace),
            WidthMm = Math.Max(0, x.WidthMm), DepthMm = Math.Max(0, x.DepthMm), HeightMm = Math.Max(0, x.HeightMm),
            Items = (x.Items ?? []).Select(i => new AdditionalMaterialItem { Id = string.IsNullOrWhiteSpace(i.Id) ? Guid.NewGuid().ToString("N") : i.Id, Name = i.Name, Quantity = Math.Max(1, i.Quantity), WeightKg = Math.Max(0, i.WeightKg), RequiresLoadingSpace = i.RequiresLoadingSpace, WidthMm = Math.Max(0, i.WidthMm), DepthMm = Math.Max(0, i.DepthMm), HeightMm = Math.Max(0, i.HeightMm) }).ToList()
        }).ToList();

    private void OnDataChanged(object? sender, AppDataChangedEventArgs args)
    {
        if (args.SourceId == _instanceId)
        {
            return;
        }

        var relevantKinds = AppDataKind.Orders | AppDataKind.Tours | AppDataKind.Vehicles | AppDataKind.Employees;
        if ((args.Kinds & relevantKinds) == AppDataKind.None)
        {
            return;
        }

        RefreshAsync(maintainData: false).Forget();
    }

    private static bool NormalizeCompanyStops(IReadOnlyList<TourRecord> tours, AppSettings settings)
    {
        var changed = false;
        var companyName = string.IsNullOrWhiteSpace(settings.CompanyName) ? "Firma" : settings.CompanyName.Trim();
        var companyAddress = BuildCompanyAddress(settings);

        foreach (var tour in tours)
        {
            var originalCount = tour.Stops.Count;
            tour.Stops = (tour.Stops ?? [])
                .Where(s => !IsEmptyPlaceholderStop(s))
                .ToList();
            if (tour.Stops.Count != originalCount)
            {
                changed = true;
            }

            var start = tour.Stops.FirstOrDefault(s => string.Equals(s.Id, TourStopIdentity.CompanyStartStopId, StringComparison.OrdinalIgnoreCase));
            if (start is null)
            {
                start = new TourStopRecord();
                tour.Stops.Insert(0, start);
                changed = true;
            }

            start.Id = TourStopIdentity.CompanyStartStopId;
            start.Auftragsnummer = TourStopIdentity.CompanyStartOrderNumber;
            start.Name = $"{companyName} (Start)";
            start.Address = companyAddress;
            start.ServiceMinutes = 0;

            var end = tour.Stops.LastOrDefault(s => string.Equals(s.Id, TourStopIdentity.CompanyEndStopId, StringComparison.OrdinalIgnoreCase));
            if (end is null)
            {
                end = new TourStopRecord();
                tour.Stops.Add(end);
                changed = true;
            }

            end.Id = TourStopIdentity.CompanyEndStopId;
            end.Auftragsnummer = TourStopIdentity.CompanyEndOrderNumber;
            end.Name = $"{companyName} (Ende)";
            end.Address = companyAddress;
            end.ServiceMinutes = 0;

            // Keep exactly one company start/end at deterministic positions.
            var middle = tour.Stops
                .Where(s => !string.Equals(s.Id, TourStopIdentity.CompanyStartStopId, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(s.Id, TourStopIdentity.CompanyEndStopId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            tour.Stops = [start, .. middle, end];
            for (var i = 0; i < tour.Stops.Count; i++)
            {
                tour.Stops[i].Order = i + 1;
            }
        }

        return changed;
    }

    private static bool IsEmptyPlaceholderStop(TourStopRecord stop)
    {
        return string.IsNullOrWhiteSpace(stop.Id) &&
               string.IsNullOrWhiteSpace(stop.Name) &&
               string.IsNullOrWhiteSpace(stop.Auftragsnummer) &&
               string.IsNullOrWhiteSpace(stop.Address);
    }

    private static bool IsCompanyStop(TourStopRecord stop)
    {
        return TourStopIdentity.IsCompanyStop(stop);
    }

    private static bool IsPauseStop(TourStopRecord stop)
    {
        var stopKind = (stop.StopKind ?? string.Empty).Trim();
        var id = (stop.Id ?? string.Empty).Trim();
        return string.Equals(stopKind, PauseStopKind, StringComparison.OrdinalIgnoreCase) ||
               id.StartsWith(PauseStopIdPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCustomerStop(TourStopRecord stop)
    {
        return !IsCompanyStop(stop) && !IsPauseStop(stop);
    }

    private static bool IsManualStop(TourStopRecord stop)
    {
        var stopKind = (stop.StopKind ?? string.Empty).Trim();
        var id = (stop.Id ?? string.Empty).Trim();
        return string.Equals(stopKind, ManualStopKind, StringComparison.OrdinalIgnoreCase) ||
               id.StartsWith(ManualStopIdPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static TourStopRecord CreatePauseStop(int serviceMinutes)
    {
        return new TourStopRecord
        {
            Id = $"{PauseStopIdPrefix}{Guid.NewGuid():N}",
            StopKind = PauseStopKind,
            Name = "Pause",
            ServiceMinutes = Math.Max(0, serviceMinutes)
        };
    }

    private static string BuildPauseTimeRangeText(string arrival, string departure)
    {
        var from = (arrival ?? string.Empty).Trim();
        var to = (departure ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(to))
        {
            return $"{from} - {to}";
        }

        return !string.IsNullOrWhiteSpace(from) ? from : to;
    }

    private static string BuildStopDisplayLabel(TourStopRecord stop)
    {
        if (IsPauseStop(stop))
        {
            return "Pause";
        }

        var orderId = ExtractOrderIdFromStop(stop);
        if (!string.IsNullOrWhiteSpace(orderId))
        {
            return $"Auftrag {orderId}";
        }

        var name = (stop.Name ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(name) ? "Stopp" : name;
    }

    private static string NormalizeCompanyStopName(string name)
    {
        return TourStopIdentity.NormalizeCompanyStopDisplayName(name);
    }

    private static string BuildCompanyAddress(AppSettings settings)
    {
        var street = (settings.CompanyStreet ?? string.Empty).Trim();
        var postalCode = (settings.CompanyPostalCode ?? string.Empty).Trim();
        var city = (settings.CompanyCity ?? string.Empty).Trim();
        var zipCity = string.Join(' ', new[] { postalCode, city }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var parts = new[] { street, zipCity }.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        return parts.Length == 0 ? "Firmenadresse nicht gesetzt" : string.Join(", ", parts);
    }

    private static int ResolveTrafficBufferPercent(int explicitValue, int legacyValue, int fallbackValue)
    {
        if (explicitValue is >= 0 and <= 100)
        {
            return explicitValue;
        }

        if (legacyValue is >= 0 and <= 100)
        {
            return legacyValue;
        }

        return fallbackValue;
    }
}

internal readonly record struct TourOrderMetrics(
    string EndTime,
    int EndMinutes,
    string PessimisticEndTime,
    int PessimisticEndMinutes,
    int DurationMinutes,
    double DistanceKm);

internal readonly record struct TourPlanningWarningItem(
    string Title,
    string Message,
    string Suggestion);

public sealed class TourOverviewItem
{
    public bool HasAddressReview { get; set; }
    public int TourId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;
    public DateTime? TourDateValue { get; set; }
    public string Start { get; set; } = string.Empty;
    public string End { get; set; } = string.Empty;
    public string VehicleId { get; set; } = string.Empty;
    public string TrailerId { get; set; } = string.Empty;
    public string Employees { get; set; } = string.Empty;
    public int StopCount { get; set; }
    public int TotalWeightKg { get; set; }
    public int StopConflicts { get; set; }
    public int AssignmentConflicts { get; set; }
    public int WarningCount { get; set; }
    public bool HasWarnings { get; set; }
    public string WarningText { get; set; } = string.Empty;
    public string DurationText { get; set; } = string.Empty;
    public string DistanceText { get; set; } = string.Empty;
    public string TimeRangeText { get; set; } = string.Empty;
    public string WeightSummaryText { get; set; } = string.Empty;
    public int CapacityPercent { get; set; }
    public bool IsOverCapacity { get; set; }
    public string WebfleetStatusText { get; set; } = string.Empty;
    public string OperationalStatusText { get; set; } = string.Empty;
    public string StatusLabel { get; set; } = string.Empty;
    public string StatusBackground { get; set; } = string.Empty;
    public string StatusForeground { get; set; } = string.Empty;
    public string StatusGlyph { get; set; } = string.Empty;
    public bool IsArchived { get; set; }
    public string CalendarSummary { get; set; } = string.Empty;
    public string CalendarWeightText { get; set; } = string.Empty;
    public ObservableCollection<TourCalendarCardStopItem> CalendarStops { get; set; } = [];
    public TourRecord Source { get; set; } = new();
    public bool IsFull => Source.IsFull;
    public string FullDescription => TourFullWarning.Description(Source);
}

public sealed class TourCalendarDayGroupItem
{
    public DateTime? Date { get; set; }
    public string Headline { get; set; } = string.Empty;
    public ObservableCollection<TourOverviewItem> Tours { get; set; } = [];
}

public sealed class TourCalendarCardStopItem
{
    public string StopLetter { get; set; } = string.Empty;
    public string OrderAddress { get; set; } = string.Empty;
    public string DeliveryAddress { get; set; } = string.Empty;
    public string WindowText { get; set; } = string.Empty;
    public string ArrivalRangeText { get; set; } = string.Empty;
    public string DepartureText { get; set; } = string.Empty;
    public string DisplayTime { get; set; } = string.Empty;
    public string TimeLabel { get; set; } = string.Empty;
    public IReadOnlyList<string> ProductLines { get; set; } = [];
    public string WeightText { get; set; } = string.Empty;
}

public sealed class TourStopOverviewItem
{
    public bool IsManualStop { get; set; }
    public string AvisoStatus { get; set; } = string.Empty;
    public string AvisoBadgeColor => IsManualStop && (string.IsNullOrWhiteSpace(AvisoStatus) || AvisoStatus == "Keine Avisierung nötig") ? "#4EBA74" : AvisoStatusVisualService.ResolveBadgeColor(AvisoStatus);
    public int SourceTourId { get; set; }
    public TourStopRecord Source { get; set; } = new();
    public bool IsCompanyStop { get; set; }
    public bool IsPauseStop { get; set; }
    public bool IsRouteStart { get; set; }
    public bool IsRouteEnd { get; set; }
    public bool IsArchivedOrder { get; set; }
    public string Order { get; set; } = string.Empty;
    public string OrderNumber { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string Window { get; set; } = string.Empty;
    public string Arrival { get; set; } = string.Empty;
    public string ArrivalRangeText { get; set; } = string.Empty;
    public string Departure { get; set; } = string.Empty;
    public string Weight { get; set; } = string.Empty;
    public bool HasWeight => !string.IsNullOrWhiteSpace(Weight);
    public string Conflict { get; set; } = string.Empty;
    public bool HasConflict { get; set; }
    public string ServiceTimeText { get; set; } = string.Empty;
    public string DeliveryType { get; set; } = string.Empty;
    public string DeliveryMarkerShape => DeliveryType.Contains("Montage", StringComparison.OrdinalIgnoreCase)
        ? "triangle"
        : DeliveryType.Contains("Verteilung", StringComparison.OrdinalIgnoreCase) ? "square" : "circle";
    public string OrderStatus { get; set; } = string.Empty;
    public bool HasNotes { get; set; }
    public string NotesPreview { get; set; } = string.Empty;
    public string PinStatusText { get; set; } = string.Empty;
    public string PauseDurationText { get; set; } = string.Empty;
    public string PauseTimeRangeText { get; set; } = string.Empty;
    public string DisplayName => IsPauseStop ? "Pause" : (string.IsNullOrWhiteSpace(OrderNumber) ? Name : $"{Name} ({OrderNumber})");
    public string DisplayTime => !string.IsNullOrWhiteSpace(Arrival) ? Arrival : Departure;
}

public sealed class TourWarningDisplayItem
{
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Suggestion { get; set; } = string.Empty;
}

public sealed class LookupItem
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
}

public sealed class SelectableEmployeeItem : ObservableObject
{
    private bool _isSelected;

    public string Id { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class DateFilterCalendarDayItem : ObservableObject
{
    private bool _isSelected;

    public DateTime Date { get; set; }

    public string DayText { get; set; } = string.Empty;

    public bool IsCurrentMonth { get; set; }

    public bool IsToday { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}




using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.ViewModels.Commands;
using Tourenplaner.CSharp.App.ViewModels.Sections;
using Tourenplaner.CSharp.App.Views.Dialogs;
using Tourenplaner.CSharp.Application.Abstractions;
using Tourenplaner.CSharp.Application.Common;
using Tourenplaner.CSharp.Application.Services;
using Tourenplaner.CSharp.Domain.Models;
using Tourenplaner.CSharp.Infrastructure.Repositories.Parity;
using System.Threading;
using System.Windows;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;

namespace Tourenplaner.CSharp.App.ViewModels;

public sealed partial class MainShellViewModel : ObservableObject
{
    private static readonly HashSet<string> ToolSettingsPropertyNames =
    [
        nameof(SettingsSectionViewModel.ShowGpsTool),
        nameof(SettingsSectionViewModel.ShowSpediteurTool),
        nameof(SettingsSectionViewModel.GpsToolUrl),
        nameof(SettingsSectionViewModel.SpediteurToolUrl)
    ];

    private readonly KarteSectionViewModel _mapSection;
    private readonly ToursSectionViewModel _toursSection;
    private readonly IAppDataHistoryService _historyService;
    private readonly AppDataSyncService _dataSyncService;
    private readonly IOrderRepository _orderRepository;
    private readonly ITourRecordStore _tourRepository;
    private readonly IOrderMutationRepository? _orderMutationRepository;
    private readonly IAppSettingsStore _appSettingsRepository;
    private readonly IEmployeeDataStore _employeesRepository;
    private readonly string _geocodeCachePath;
    private readonly Guid _instanceId = Guid.NewGuid();
    private NavigationItemViewModel? _selectedNavigationItem;
    private object? _currentSection;
    private string _globalSearchText = string.Empty;
    private string _currentUserName = Environment.UserName;
    private string _selectedUserName = Environment.UserName;
    private bool _suppressUserSelectionChange;
    private readonly NavigationItemViewModel _settingsNavigationItem;
    private int _toastVersion;
    private bool _isToastVisible;
    private string _toastMessage = string.Empty;
    private readonly GpsSectionViewModel _gpsSection;
    private readonly SpediteurSectionViewModel _spediteurSection;
    private readonly SettingsSectionViewModel _settingsSection;
    private readonly StartSectionViewModel _startSection;
    private readonly KalenderSectionViewModel _calendarSection;
    private readonly NavigationItemViewModel _gpsNavigationItem;
    private readonly NavigationItemViewModel _spediteurNavigationItem;
    private NavigationItemViewModel? _lastNonSettingsNavigationItem;
    private readonly HashSet<object> _activatedSections = new(ReferenceEqualityComparer.Instance);
    private bool _isSidebarCollapsed = true;
    private int? _pendingTourSelectionId;
    private bool _hasPendingTourSelectionSync;
    private bool _isTourSelectionSyncRunning;
    private bool _suppressTourSelectionSyncEvents;

    public MainShellViewModel(
        IAppDataHistoryService historyService,
        AppDataSyncService dataSyncService,
        StorageRepositoryBundle repositories,
        string? startupUserName = null)
    {
        _historyService = historyService;
        _dataSyncService = dataSyncService;
        _orderRepository = repositories.OrderRepository;
        _tourRepository = repositories.TourRecordStore;
        _orderMutationRepository = repositories.OrderRepository as IOrderMutationRepository;
        _appSettingsRepository = repositories.AppSettingsStore;
        _employeesRepository = repositories.EmployeeDataStore;
        _geocodeCachePath = Path.Combine(repositories.DataRootPath, "geocode-cache.json");
        if (!string.IsNullOrWhiteSpace(startupUserName))
        {
            _currentUserName = startupUserName.Trim();
            _selectedUserName = _currentUserName;
        }
        LocalUserSessionService.Initialize(repositories.DataRootPath);
        WebfleetUserSettingsService.Initialize(repositories.DataRootPath);
        var map = new KarteSectionViewModel(
            repositories.OrderRepository,
            repositories.TourRecordStore,
            repositories.EmployeeDataStore,
            repositories.VehicleDataStore,
            repositories.AppSettingsStore,
            repositories.DataRootPath,
            dataSyncService);
        _mapSection = map;
        map.CalendarEntryStore = repositories.CalendarManualEntryStore;
        var tours = new ToursSectionViewModel(
            repositories.TourRecordStore,
            repositories.OrderRepository,
            repositories.EmployeeDataStore,
            repositories.VehicleDataStore,
            repositories.AppSettingsStore,
            tourId => NavigateToMapTourAsync(map, tourId),
            dataSyncService,
            () => NavigateToMapAsync(map));
        _toursSection = tours;
        tours.ConfigureMapLoadedTourProvider(() => map.LoadedTourId, () => map.IsLoadedTourEditing);
        tours.ConfigureMapTimingPreviewProvider(map.GetLoadedTourTimingPreview);
        var calendar = new KalenderSectionViewModel(
            repositories.TourRecordStore,
            repositories.OrderRepository,
            repositories.CalendarManualEntryStore,
            repositories.AppSettingsStore,
            repositories.EmployeeDataStore,
            repositories.VehicleDataStore,
            tourId => NavigateToTourAsync(tours, tourId),
            tourId => NavigateToTourAndEditAsync(tours, tourId),
            tourId => NavigateToMapTourAsync(map, tourId),
            date => NavigateToTourDateAsync(tours, date),
            orderId => OpenOrderEditorFromCalendarAsync(orderId),
            dataSyncService: dataSyncService);
        _calendarSection = calendar;
        map.EditCalendarEntryAsync = (owner, entry) =>
            Views.Sections.KalenderSectionView.OpenManualEntryEditorAsync(calendar, owner, entry.Date, entry.Id);
        var ordersWorkflowService = new OrderSectionWorkflowService(
            repositories.OrderRepository,
            repositories.TourRecordStore,
            repositories.AppSettingsStore,
            dataSyncService,
            Path.Combine(repositories.DataRootPath, "geocode-cache.json"),
            Guid.NewGuid(),
            tourId => NavigateToTourAsync(tours, tourId));
        var orders = new OrdersSectionViewModel(
            ordersWorkflowService,
            repositories.AppSettingsStore,
            repositories.DataRootPath);
        var nonMapOrdersWorkflowService = new OrderSectionWorkflowService(
            repositories.OrderRepository,
            repositories.TourRecordStore,
            repositories.AppSettingsStore,
            dataSyncService,
            Path.Combine(repositories.DataRootPath, "geocode-cache.json"),
            Guid.NewGuid(),
            tourId => NavigateToTourAsync(tours, tourId));
        var nonMapOrders = new NonMapOrdersSectionViewModel(
            nonMapOrdersWorkflowService,
            repositories.AppSettingsStore,
            repositories.DataRootPath);
        map.ShowOrderInListAsync = async order =>
        {
            if (order.Type == OrderType.NonMap)
            {
                await nonMapOrders.FocusOrderAsync(order.Id, order.IsArchived);
                SelectNavigationItemForSection(nonMapOrders);
            }
            else
            {
                await orders.FocusOrderAsync(order.Id, order.IsArchived);
                SelectNavigationItemForSection(orders);
            }
        };
        var employees = new EmployeesSectionViewModel(repositories.EmployeeDataStore, repositories.TourRecordStore, repositories.AppSettingsStore, dataSyncService);
        var vehicles = new VehiclesSectionViewModel(repositories.VehicleDataStore, repositories.TourRecordStore, dataSyncService);
        calendar.SaveResourceAbsenceAsync = (absence, replacement) => absence.Kind == CalendarResourceKind.Employee
            ? employees.UpdateAbsenceAsync(absence, replacement)
            : vehicles.UpdateOutageAsync(absence, replacement);
        var start = new StartSectionViewModel(
            repositories.TourRecordStore,
            repositories.OrderRepository,
            repositories.EmployeeDataStore,
            repositories.VehicleDataStore,
            repositories.CalendarManualEntryStore,
            repositories.AppSettingsStore,
            "pack://application:,,,/Tourenplaner.CSharp.App;component/Assets/Banner.png",
            () => NavigateToMapAsync(map),
            () => NavigateToSectionAsync(tours),
            () => NavigateToSectionAsync(calendar),
            () => NavigateToSectionAsync(orders),
            tourId => NavigateToTourAsync(tours, tourId),
            () => NavigateToSectionAsync(employees),
            () => NavigateToSectionAsync(vehicles),
            (orderId, _) => NavigateToMapOrderAsync(map, orderId),
            dataSyncService);
        _startSection = start;

        var settings = new SettingsSectionViewModel(
            repositories.AppSettingsStore,
            repositories.DataRootPath,
            repositories.OrderRepository,
            repositories.SettingsRepository,
            dataSyncService,
            repositories.StorageMode,
            repositories.TourRecordStore,
            historyService,
            repositories.VehicleDataStore);
        _settingsSection = settings;
        var gps = new GpsSectionViewModel();
        _gpsSection = gps;
        var spediteur = new SpediteurSectionViewModel();
        _spediteurSection = spediteur;

        NavigationItems =
        [
            new NavigationItemViewModel("Start", start, "Planung", "\uE80F"),
            new NavigationItemViewModel("Kalender", calendar, "Planung", "\uE787"),
            new NavigationItemViewModel("Karte", map, "Planung", "\uE707"),
            new NavigationItemViewModel("Liefertouren", tours, "Planung", "\uE7C1"),
            new NavigationItemViewModel("Auftragsliste", orders, "Stammdaten", "\uE8A5"),
            new NavigationItemViewModel("Post/Spedition/Abholung", nonMapOrders, "Stammdaten", "\uE715"),
            new NavigationItemViewModel("Mitarbeiter", employees, "Stammdaten", "\uE716"),
            new NavigationItemViewModel("Fahrzeuge", vehicles, "Stammdaten", "\uE806"),
            new NavigationItemViewModel("GPS", gps, "Tools", "\uE81E"),
            new NavigationItemViewModel("Spediteur", spediteur, "Tools", "\uE7C1"),
            new NavigationItemViewModel("Einstellungen", settings, "Tools", "\uE713")
        ];

        _settingsNavigationItem = NavigationItems.First(item => item.DisplayName == "Einstellungen");
        _gpsNavigationItem = NavigationItems.First(item => item.DisplayName == "GPS");
        _spediteurNavigationItem = NavigationItems.First(item => item.DisplayName == "Spediteur");
        _lastNonSettingsNavigationItem = NavigationItems.FirstOrDefault(item => !ReferenceEquals(item, _settingsNavigationItem));
        SidebarNavigationItems = [];
        AvailableUserNames = [];
        ApplyToolSettingsFromSettingsSection();
        RebuildSidebarNavigation();
        _settingsSection.PropertyChanged += OnSettingsSectionPropertyChanged;

        OpenSettingsCommand = new DelegateCommand(OpenSettings);
        ToggleSidebarCommand = new DelegateCommand(ToggleSidebar);
        UndoCommand = new AsyncCommand(UndoAsync, () => CanUndo);
        RedoCommand = new AsyncCommand(RedoAsync, () => CanRedo);
        _historyService.StateChanged += OnHistoryStateChanged;
        _mapSection.PropertyChanged += OnMapSectionPropertyChanged;
        _toursSection.PropertyChanged += OnToursSectionPropertyChanged;
        _dataSyncService.DataChanged += OnDataChanged;
        ToastNotificationService.NotificationRequested += OnToastNotificationRequested;
        SelectedNavigationItem = NavigationItems[0];

        start.RefreshAsync().Forget();
        InitializeUserSelectionAsync().Forget();
    }

    public IReadOnlyList<NavigationItemViewModel> NavigationItems { get; }

    public ObservableCollection<NavigationItemViewModel> SidebarNavigationItems { get; }
    public ObservableCollection<string> AvailableUserNames { get; }

    public DelegateCommand OpenSettingsCommand { get; }

    public DelegateCommand ToggleSidebarCommand { get; }

    public AsyncCommand UndoCommand { get; }

    public AsyncCommand RedoCommand { get; }

    public bool CanUndo => CanUndoTravelTimeRefresh || CanUndoDraftRouteStopRemoval || _historyService.CanUndo;

    public bool CanRedo => CanRedoTravelTimeRefresh || _historyService.CanRedo;

    public string UndoToolTip => CanUndoTravelTimeRefresh
        ? "Rückgängig: Fahrzeiten aktualisieren (Strg+Z)"
        : CanUndoDraftRouteStopRemoval
        ? "Rückgängig: Stopp entfernen (Strg+Z)"
        : (CanUndo
            ? $"Rückgängig: {_historyService.UndoDescription} (Strg+Z)"
            : "Keine rückgängig zu machende Änderung (Strg+Z)");

    public string RedoToolTip => CanRedoTravelTimeRefresh
        ? "Wiederholen: Fahrzeiten aktualisieren (Strg+Y / Strg+Umschalt+Z)"
        : CanRedo
        ? $"Wiederholen: {_historyService.RedoDescription} (Strg+Y / Strg+Umschalt+Z)"
        : "Keine wiederholbare Änderung (Strg+Y / Strg+Umschalt+Z)";

    public string GlobalSearchText
    {
        get => _globalSearchText;
        set => SetProperty(ref _globalSearchText, value);
    }

    public string CurrentUserName
    {
        get => _currentUserName;
        private set => SetProperty(ref _currentUserName, value);
    }

    public string SelectedUserName
    {
        get => _selectedUserName;
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            if (!SetProperty(ref _selectedUserName, normalized))
            {
                return;
            }

            if (_suppressUserSelectionChange || string.IsNullOrWhiteSpace(normalized))
            {
                return;
            }

            SwitchCurrentUserAsync(normalized).Forget();
        }
    }

    public NavigationItemViewModel? SelectedNavigationItem
    {
        get => _selectedNavigationItem;
        set
        {
            if (value is null)
            {
                value = ReferenceEquals(_selectedNavigationItem, _settingsNavigationItem)
                    ? _settingsNavigationItem
                    : _selectedNavigationItem ?? SidebarNavigationItems.FirstOrDefault() ?? _settingsNavigationItem;
            }

            if (SetProperty(ref _selectedNavigationItem, value))
            {
                if (value is not null && !ReferenceEquals(value, _settingsNavigationItem))
                {
                    _lastNonSettingsNavigationItem = value;
                }

                CurrentSection = value?.Section;
                TriggerSectionRefreshOnce(value?.Section);
            }
        }
    }

    public object? CurrentSection
    {
        get => _currentSection;
        private set
        {
            if (!SetProperty(ref _currentSection, value))
            {
                return;
            }

            OnCurrentSectionChanged();
        }
    }

    public KarteSectionViewModel MapSection => _mapSection;

    public SettingsSectionViewModel SettingsSection => _settingsSection;

    public object? NonMapCurrentSection => IsMapSectionActive ? null : CurrentSection;

    public bool IsSidebarCollapsed => _isSidebarCollapsed;

    public bool IsSettingsSectionActive => CurrentSection is SettingsSectionViewModel;

    public bool IsSidebarVisible => !IsSettingsSectionActive && !IsSidebarCollapsed;

    public bool IsCompactSidebarVisible => !IsSettingsSectionActive && IsSidebarCollapsed;

    public GridLength SidebarColumnWidth => IsSettingsSectionActive
        ? new GridLength(0)
        : new GridLength(IsSidebarCollapsed ? 72 : 280);

    public bool IsSidebarToggleVisible => !IsSettingsSectionActive;

    public string SidebarToggleGlyph => IsSidebarCollapsed ? "\uE76C" : "\uE76B";

    public string SidebarToggleToolTip => IsSidebarCollapsed ? "Seitenmenü einblenden" : "Seitenmenü ausblenden";

    public bool IsMapSectionActive => CurrentSection is KarteSectionViewModel;

    public bool IsToursSectionActive => CurrentSection is ToursSectionViewModel;

    public bool IsEmployeesSectionActive => CurrentSection is EmployeesSectionViewModel;

    public bool IsVehiclesSectionActive => CurrentSection is VehiclesSectionViewModel;

    public bool IsGpsSectionActive => CurrentSection is GpsSectionViewModel;

    public bool IsSpediteurSectionActive => CurrentSection is SpediteurSectionViewModel;

    public bool IsTopBarSectionControlsVisible =>
        CurrentSection is StartSectionViewModel ||
        IsMapSectionActive ||
        IsToursSectionActive ||
        CurrentSection is KalenderSectionViewModel ||
        CurrentSection is OrdersSectionViewModel ||
        CurrentSection is NonMapOrdersSectionViewModel ||
        IsEmployeesSectionActive ||
        IsVehiclesSectionActive ||
        IsGpsSectionActive ||
        IsSpediteurSectionActive;

    public bool IsToastVisible
    {
        get => _isToastVisible;
        private set => SetProperty(ref _isToastVisible, value);
    }

    public string ToastMessage
    {
        get => _toastMessage;
        private set => SetProperty(ref _toastMessage, value);
    }

    private async Task NavigateToTourAsync(ToursSectionViewModel toursSection, int tourId)
    {
        await toursSection.FocusTourAsync(tourId);
        SelectNavigationItemForSection(toursSection);
    }

    private async Task NavigateToTourAndEditAsync(ToursSectionViewModel toursSection, int tourId)
    {
        await toursSection.FocusTourAsync(tourId);
        SelectNavigationItemForSection(toursSection);
        if (toursSection.EditTourOnMapCommand.CanExecute(null))
        {
            toursSection.EditTourOnMapCommand.Execute(null);
        }
    }

    private async Task NavigateToTourDateAsync(ToursSectionViewModel toursSection, DateTime date)
    {
        SelectNavigationItemForSection(toursSection);
        await toursSection.FocusDateAsync(date);
    }

    private async Task NavigateToMapTourAsync(KarteSectionViewModel mapSection, int tourId)
    {
        SelectNavigationItemForSection(mapSection);
        await mapSection.FocusTourAsync(tourId);
    }

    private async Task NavigateToMapAsync(KarteSectionViewModel mapSection)
    {
        SelectNavigationItemForSection(mapSection);
        await mapSection.RefreshAsync();
    }

    private Task NavigateToSectionAsync(object section)
    {
        SelectNavigationItemForSection(section);
        return Task.CompletedTask;
    }

    private async Task NavigateToMapOrderAsync(KarteSectionViewModel mapSection, string orderId)
    {
        await NavigateToMapAsync(mapSection);
        mapSection.SelectOrderDetailsByOrderId(orderId);
    }

    private void OpenSettings()
    {
        if (ReferenceEquals(SelectedNavigationItem, _settingsNavigationItem))
        {
            SelectedNavigationItem = _lastNonSettingsNavigationItem
                ?? SidebarNavigationItems.FirstOrDefault()
                ?? NavigationItems.FirstOrDefault()
                ?? _settingsNavigationItem;
            return;
        }

        if (SelectedNavigationItem is not null && !ReferenceEquals(SelectedNavigationItem, _settingsNavigationItem))
        {
            _lastNonSettingsNavigationItem = SelectedNavigationItem;
        }

        SelectedNavigationItem = _settingsNavigationItem;
    }

    private void ToggleSidebar()
    {
        SetSidebarCollapsed(!IsSidebarCollapsed);
        _sidebarChangeRevision++;
        PendingSidebarSave = SaveSidebarPreferenceAsync(CurrentUserName, IsSidebarCollapsed);
    }

    private void SetSidebarCollapsed(bool isCollapsed)
    {
        if (SetProperty(ref _isSidebarCollapsed, isCollapsed, nameof(IsSidebarCollapsed)))
        {
            OnPropertyChanged(nameof(IsSidebarVisible));
            OnPropertyChanged(nameof(IsCompactSidebarVisible));
            OnPropertyChanged(nameof(SidebarColumnWidth));
            OnPropertyChanged(nameof(IsSidebarToggleVisible));
            OnPropertyChanged(nameof(SidebarToggleGlyph));
            OnPropertyChanged(nameof(SidebarToggleToolTip));
        }
    }

    private void TriggerSectionRefreshOnce(object? section)
    {
        if (section is null || !_activatedSections.Add(section))
        {
            return;
        }

        TryRefreshSectionAsync(section).Forget();
    }

    private void OnSettingsSectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsSectionViewModel.MapTopBar))
        {
            _mapSection.MapTopBar = _settingsSection.MapTopBar;
            return;
        }

        if (!ToolSettingsPropertyNames.Contains(e.PropertyName ?? string.Empty))
        {
            return;
        }

        ApplyToolSettingsFromSettingsSection();
        RebuildSidebarNavigation();
    }

    private void ApplyToolSettingsFromSettingsSection()
    {
        _gpsSection.SetConfiguredUrl(_settingsSection.GpsToolUrl);
        _spediteurSection.SetConfiguredUrl(_settingsSection.SpediteurToolUrl);
    }

    private void RebuildSidebarNavigation()
    {
        SidebarNavigationItems.Clear();
        foreach (var item in NavigationItems)
        {
            if (!IsNavigationItemVisibleInSidebar(item))
            {
                continue;
            }

            SidebarNavigationItems.Add(item);
        }

        EnsureSelectedNavigationItemIsVisible();
    }

    private void OnCurrentSectionChanged()
    {
        if (CurrentSection is ToursSectionViewModel)
        {
            _toursSection.NotifyMapLoadedTourChanged();
        }

        OnPropertyChanged(nameof(IsSidebarCollapsed));
        OnPropertyChanged(nameof(IsSettingsSectionActive));
        OnPropertyChanged(nameof(IsSidebarVisible));
        OnPropertyChanged(nameof(IsCompactSidebarVisible));
        OnPropertyChanged(nameof(SidebarColumnWidth));
        OnPropertyChanged(nameof(IsSidebarToggleVisible));
        OnPropertyChanged(nameof(SidebarToggleGlyph));
        OnPropertyChanged(nameof(SidebarToggleToolTip));
        OnPropertyChanged(nameof(IsMapSectionActive));
        OnPropertyChanged(nameof(NonMapCurrentSection));
        OnPropertyChanged(nameof(IsToursSectionActive));
        OnPropertyChanged(nameof(IsEmployeesSectionActive));
        OnPropertyChanged(nameof(IsVehiclesSectionActive));
        OnPropertyChanged(nameof(IsGpsSectionActive));
        OnPropertyChanged(nameof(IsSpediteurSectionActive));
        OnPropertyChanged(nameof(IsTopBarSectionControlsVisible));
        RefreshUndoRedoState();
    }

    private bool IsDraftRouteUndoContext()
    {
        return CurrentSection is KarteSectionViewModel;
    }

    private bool CanUndoDraftRouteStopRemoval => IsDraftRouteUndoContext() && _mapSection.CanUndoDraftRouteStopRemoval;
    private bool CanUndoTravelTimeRefresh => IsMapSectionActive && _mapSection.CanUndoTravelTimeRefresh;
    private bool CanRedoTravelTimeRefresh => IsMapSectionActive && _mapSection.CanRedoTravelTimeRefresh;

    private void SelectNavigationItemForSection(object section)
    {
        SelectedNavigationItem = NavigationItems.FirstOrDefault(x => ReferenceEquals(x.Section, section)) ?? SelectedNavigationItem;
    }

    public void ActivateSidebarNavigationItem(NavigationItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (ReferenceEquals(_selectedNavigationItem, item))
        {
            if (!ReferenceEquals(CurrentSection, item.Section))
            {
                CurrentSection = item.Section;
                TriggerSectionRefreshOnce(item.Section);
            }

            if (!ReferenceEquals(item, _settingsNavigationItem))
            {
                _lastNonSettingsNavigationItem = item;
            }

            return;
        }

        SelectedNavigationItem = item;
    }

    private static Task TryRefreshSectionAsync(object section)
    {
        return section switch
        {
            StartSectionViewModel start => start.RefreshAsync(),
            KarteSectionViewModel map => map.RefreshAsync(),
            ToursSectionViewModel tours => tours.RefreshAsync(),
            KalenderSectionViewModel calendar => calendar.RefreshAsync(),
            VehiclesSectionViewModel vehicles => vehicles.RefreshAsync(),
            OrdersSectionViewModel orders => orders.RefreshAsync(),
            NonMapOrdersSectionViewModel nonMap => nonMap.RefreshAsync(),
            SettingsSectionViewModel settings => settings.RefreshAsync(),
            _ => Task.CompletedTask
        };
    }

    private bool IsNavigationItemVisibleInSidebar(NavigationItemViewModel item)
    {
        if (ReferenceEquals(item, _settingsNavigationItem))
        {
            return false;
        }

        if (ReferenceEquals(item, _gpsNavigationItem) && !_settingsSection.ShowGpsTool)
        {
            return false;
        }

        if (ReferenceEquals(item, _spediteurNavigationItem) && !_settingsSection.ShowSpediteurTool)
        {
            return false;
        }

        return true;
    }

    private void EnsureSelectedNavigationItemIsVisible()
    {
        if (SelectedNavigationItem is null)
        {
            return;
        }

        if (ReferenceEquals(SelectedNavigationItem, _gpsNavigationItem) && !_settingsSection.ShowGpsTool)
        {
            SelectedNavigationItem = SidebarNavigationItems.FirstOrDefault() ?? _settingsNavigationItem;
            return;
        }

        if (ReferenceEquals(SelectedNavigationItem, _spediteurNavigationItem) && !_settingsSection.ShowSpediteurTool)
        {
            SelectedNavigationItem = SidebarNavigationItems.FirstOrDefault() ?? _settingsNavigationItem;
        }
    }

    private async Task OpenOrderEditorFromCalendarAsync(string orderId)
    {
        var normalizedId = (orderId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedId))
        {
            return;
        }

        var orders = (await _orderRepository.GetAllAsync()).ToList();
        var existing = orders.FirstOrDefault(x => string.Equals(x.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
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
                    var settings = await _appSettingsRepository.LoadAsync();
                    var validation = await OrderPinSaveValidationService.ValidateAsync(
                        existing, candidate, settings.TomTomApiKey, _geocodeCachePath, owner);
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

            try
            {
                if (_orderMutationRepository is not null)
                {
                    await _orderMutationRepository.DeleteAsync(existing.Id, existing.ConcurrencyToken);
                }
                else
                {
                    orders.RemoveAll(x => string.Equals(x.Id, existing.Id, StringComparison.OrdinalIgnoreCase));
                    await _orderRepository.SaveAllAsync(orders);
                }
            }
            catch (ConcurrencyConflictException)
            {
                Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                    "Der Auftrag wurde zwischenzeitlich von einem anderen Benutzer geändert oder gelöscht. Bitte öffnen Sie den Auftrag erneut.",
                    "Mehrbenutzerkonflikt",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            _dataSyncService.PublishOrders(_instanceId, existing.Id, null);
            return;
        }

        if (dialogResult != true || dialog.CreatedOrder is null)
        {
            return;
        }

        var updated = dialog.CreatedOrder;
        updated.ConcurrencyToken = existing.ConcurrencyToken;

        var deliveryService = new OrderDeliveryService();
        if (!deliveryService.TryValidateUpdate(existing, updated, out var deliveryValidationError))
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                deliveryValidationError,
                "Teillieferungen prüfen",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var originalId = existing.Id;
        orders.RemoveAll(x => string.Equals(x.Id, originalId, StringComparison.OrdinalIgnoreCase));
        orders.RemoveAll(x => !string.Equals(x.Id, originalId, StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(x.Id, updated.Id, StringComparison.OrdinalIgnoreCase));
        orders.Add(updated);

        try
        {
            if (!string.Equals(originalId, updated.Id, StringComparison.OrdinalIgnoreCase) && _orderMutationRepository is not null)
            {
                await _orderMutationRepository.DeleteAsync(originalId, existing.ConcurrencyToken);
                updated.ConcurrencyToken = null;
                await _orderMutationRepository.UpsertAsync(updated);
            }
            else if (_orderMutationRepository is not null)
            {
                await _orderMutationRepository.UpsertAsync(updated);
            }
            else
            {
                await _orderRepository.SaveAllAsync(orders);
            }
        }
        catch (ConcurrencyConflictException)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Der Auftrag wurde zwischenzeitlich von einem anderen Benutzer geändert oder gelöscht. Bitte öffnen Sie den Auftrag erneut.",
                "Mehrbenutzerkonflikt",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        _dataSyncService.PublishOrders(_instanceId, originalId, updated.Id);
        await ReconcileToursWithOrdersAsync(orders);
        OrderPinAssignmentWarningService.ShowIfNeeded(updated, updatedGeocodingResult);
    }

    private async Task<AddressGeocodingResult?> ApplyDeliveryMethodRoutingAsync(Order order, GeoPoint? fallbackLocation = null)
    {
        return await OrderDeliveryRoutingService.ApplyAsync(order, fallbackLocation, TryResolveOrderAsync);
    }

    private async Task ReconcileToursWithOrdersAsync(IEnumerable<Order> orders)
    {
        var tours = (await _tourRepository.LoadAsync()).ToList();
        var originalTours = TourReconciliationPersistenceService.CreateSnapshot(tours);
        var cleanup = TourOrderReferenceService.ReconcileActiveToursWithOrders(tours, orders);
        if (!cleanup.HasChanges)
        {
            return;
        }

        var scheduleService = new TourScheduleService();
        foreach (var changedTourId in cleanup.RescheduledTourIds)
        {
            var changedTour = tours.FirstOrDefault(x => x.Id == changedTourId);
            if (changedTour is not null)
            {
                scheduleService.ApplySchedule(changedTour);
            }
        }

        await TourReconciliationPersistenceService.SaveAsync(_tourRepository, originalTours, tours, cleanup);
        _dataSyncService.PublishTours(_instanceId);
    }

    private async Task<AddressGeocodingResult?> TryResolveOrderAsync(Order order)
    {
        var settings = await _appSettingsRepository.LoadAsync();
        var tomTomApiKey = (settings.TomTomApiKey ?? string.Empty).Trim();
        return await AddressGeocodingService.TryResolveOrderAsync(order, tomTomApiKey, _geocodeCachePath);
    }

    private async Task UndoAsync()
    {
        if (CanUndoTravelTimeRefresh && _mapSection.TryUndoTravelTimeRefresh()) return;

        if (CanUndoDraftRouteStopRemoval && _mapSection.TryUndoDraftRouteStopRemoval())
        {
            RefreshUndoRedoState();
            return;
        }

        try
        {
            await _historyService.UndoAsync();
        }
        catch (PostgreSqlHistoryConflictException ex)
        {
            AppMessageBox.Show(
                ex.Message + Environment.NewLine + Environment.NewLine +
                "Die aktuellen Daten wurden nicht verändert. Bitte laden Sie den Datensatz erneut.",
                "Rückgängig nicht möglich",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppMessageBox.Show(
                $"Die Änderung konnte nicht rückgängig gemacht werden.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                "Rückgängig fehlgeschlagen",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task RedoAsync()
    {
        if (CanRedoTravelTimeRefresh && _mapSection.TryRedoTravelTimeRefresh()) return;

        try
        {
            await _historyService.RedoAsync();
        }
        catch (PostgreSqlHistoryConflictException ex)
        {
            AppMessageBox.Show(
                ex.Message + Environment.NewLine + Environment.NewLine +
                "Die aktuellen Daten wurden nicht verändert. Bitte laden Sie den Datensatz erneut.",
                "Wiederholen nicht möglich",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppMessageBox.Show(
                $"Die Änderung konnte nicht wiederholt werden.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                "Wiederholen fehlgeschlagen",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void OnHistoryStateChanged(object? sender, EventArgs e)
    {
        if (System.Windows.Application.Current?.Dispatcher?.CheckAccess() == false)
        {
            _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => OnHistoryStateChanged(sender, e));
            return;
        }

        RefreshUndoRedoState();
    }

    private void OnMapSectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(KarteSectionViewModel.SelectedTourOverviewItem), StringComparison.Ordinal))
        {
            // A loaded route is an editing context, not a selection in the route overview.
            // Loading it clears the hidden overview selection; that must not change the
            // independent selection in the Liefertouren tab.
            if (!_mapSection.ShowTourOverviewPanel)
            {
                return;
            }

            QueueTourSelectionSync(_mapSection.SelectedTourOverviewItem?.TourId);
            return;
        }

        if (string.Equals(e.PropertyName, nameof(KarteSectionViewModel.LoadedTourId), StringComparison.Ordinal) ||
            string.Equals(e.PropertyName, nameof(KarteSectionViewModel.IsLoadedTourEditing), StringComparison.Ordinal))
        {
            _toursSection.NotifyMapLoadedTourChanged();
            return;
        }

        if (e.PropertyName is not (nameof(KarteSectionViewModel.CanUndoDraftRouteStopRemoval) or
            nameof(KarteSectionViewModel.CanUndoTravelTimeRefresh) or nameof(KarteSectionViewModel.CanRedoTravelTimeRefresh)))
        {
            return;
        }

        RefreshUndoRedoState();
    }

    private void OnToursSectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(ToursSectionViewModel.SelectedTour), StringComparison.Ordinal))
        {
            QueueTourSelectionSync(_toursSection.SelectedTour?.TourId);
        }
    }

    private void QueueTourSelectionSync(int? tourId)
    {
        if (_suppressTourSelectionSyncEvents)
        {
            return;
        }

        _pendingTourSelectionId = tourId is > 0 ? tourId : null;
        _hasPendingTourSelectionSync = true;
        if (!_isTourSelectionSyncRunning)
        {
            SynchronizePendingTourSelectionAsync().Forget();
        }
    }

    private async Task SynchronizePendingTourSelectionAsync()
    {
        _isTourSelectionSyncRunning = true;
        try
        {
            while (_hasPendingTourSelectionSync)
            {
                var tourId = _pendingTourSelectionId;
                _pendingTourSelectionId = null;
                _hasPendingTourSelectionSync = false;

                _suppressTourSelectionSyncEvents = true;
                try
                {
                    if (!tourId.HasValue)
                    {
                        _toursSection.ClearTourSelection();
                        _mapSection.ClearTourOverviewSelection();
                        continue;
                    }

                    if (_toursSection.SelectedTour?.TourId != tourId.Value)
                    {
                        await _toursSection.FocusTourAsync(tourId.Value, revealIfFiltered: true);
                    }

                    if ((_mapSection.SelectedTourOverviewItem?.TourId ?? 0) != tourId.Value)
                    {
                        await _mapSection.FocusTourOverviewAsync(tourId.Value);
                    }
                }
                finally
                {
                    _suppressTourSelectionSyncEvents = false;
                }
            }
        }
        finally
        {
            _isTourSelectionSyncRunning = false;
            if (_hasPendingTourSelectionSync)
            {
                SynchronizePendingTourSelectionAsync().Forget();
            }
        }
    }

    private void RefreshUndoRedoState()
    {
        UndoCommand.RaiseCanExecuteChanged();
        RedoCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoToolTip));
        OnPropertyChanged(nameof(RedoToolTip));
    }

    private void OnToastNotificationRequested(object? sender, ToastNotification notification)
    {
        if (System.Windows.Application.Current?.Dispatcher?.CheckAccess() == false)
        {
            _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => OnToastNotificationRequested(sender, notification));
            return;
        }

        ShowToastAsync(notification).Forget();
    }

    private async Task ShowToastAsync(ToastNotification notification)
    {
        ToastMessage = notification.Message;
        IsToastVisible = true;
        var version = Interlocked.Increment(ref _toastVersion);
        await Task.Delay(notification.DurationMs);
        if (version == _toastVersion)
        {
            IsToastVisible = false;
        }
    }

}

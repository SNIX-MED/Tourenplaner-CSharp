using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows.Input;
using System.Reflection;
using System.Globalization;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using Microsoft.Win32;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.ViewModels.Commands;
using Tourenplaner.CSharp.Application.Common;
using Tourenplaner.CSharp.Application.Services;
using Tourenplaner.CSharp.Application.Abstractions;
using Tourenplaner.CSharp.App.Views.Dialogs;
using Tourenplaner.CSharp.Domain.Models;
using Tourenplaner.CSharp.Infrastructure.Repositories.Parity;
using Tourenplaner.CSharp.Infrastructure.Services;

namespace Tourenplaner.CSharp.App.ViewModels.Sections;

public sealed partial class SettingsSectionViewModel : SectionViewModelBase
{
    private const int MaxXmlImportPreviewItems = 100;
    private readonly Guid _instanceId = Guid.NewGuid();
    private readonly IAppSettingsStore _repository;
    private readonly SettingsValidator _validator;
    private readonly BackupManager _backupManager;
    private readonly IOrderRepository? _orderRepository;
    private readonly ITourRecordStore? _tourRecordStore;
    private readonly IVehicleDataStore? _xmlImportVehicleStore;
    private readonly IOrderMutationRepository? _orderMutationRepository;
    private readonly ISettingsRepository? _settingsRepository;
    private readonly AppDataSyncService? _dataSyncService;
    private readonly IAppDataHistoryService? _historyService;
    private readonly string _dataRoot;
    private SettingsCategoryNavigationItem? _selectedSettingsCategory;
    private List<AdditionalMaterialGroup> _additionalMaterialGroups = new();

    private string _statusText = string.Empty;

    // XML Import Settings
    private string _xmlImportFilePath = string.Empty;
    private bool _isImportingOrders = false;
    private string _importStatusMessage = "";
    private bool _isPreviewingXmlImport;
    private string _xmlImportPreviewSummary = string.Empty;
    private int _xmlImportPreviewHiddenItemCount;
    private bool _hasPendingXmlImportPreview;
    private readonly List<XmlOrderImportData> _previewedXmlOrders = new();
    private DateTime _xmlImportPreviewLastWriteUtc;
    private long _xmlImportPreviewFileLength;

    private string _avisoEmailSubjectTemplate = AppSettings.DefaultAvisoEmailSubjectTemplate;
    private string _companyName = "Firma";
    private string _companyStreet = string.Empty;
    private string _companyPostalCode = string.Empty;
    private string _companyCity = string.Empty;
    private string _statusColorNotSpecified = AppSettings.DefaultStatusColorNotSpecified;
    private string _statusColorOrdered = AppSettings.DefaultStatusColorOrdered;
    private string _statusColorOnTheWay = AppSettings.DefaultStatusColorOnTheWay;
    private string _statusColorPartiallyReady = AppSettings.DefaultStatusColorPartiallyReady;
    private string _statusColorPendingPreparation = AppSettings.DefaultStatusColorPendingPreparation;
    private string _statusColorInStock = AppSettings.DefaultStatusColorInStock;
    private string _statusColorPlanned = AppSettings.DefaultStatusColorPlanned;
    private string _calendarLoadWarningColor = AppSettings.DefaultCalendarLoadWarningColor;
    private string _calendarLoadCriticalColor = AppSettings.DefaultCalendarLoadCriticalColor;
    private bool _mapUseDistinctPlannedTourColors = true;
    private int _calendarLoadWarningPeopleThreshold = 1;
    private int _calendarLoadCriticalPeopleThreshold = 2;
    private bool _mapAutoOpenDetailsOnPinSelection = true;
    private bool _mapSearchDimNonMatchingPins;
    private bool _mapOpenPinInfoCardOnHover = true;
    private bool _mapPinInfoCardShowName = true;
    private bool _mapPinInfoCardShowOrderNumber = true;
    private bool _mapPinInfoCardShowStreet = true;
    private bool _mapPinInfoCardShowPostalCodeCity = true;
    private bool _mapPinInfoCardShowNotes = true;
    private bool _mapPinInfoCardShowProducts = true;
    private bool _mapPinInfoCardShowTotalWeight = true;
    private double _pinInfoCardZoomBehaviorStrength = AppSettings.DefaultPinInfoCardZoomBehaviorStrength;
    private int _mapRouteCapacityWarningThresholdPercent = AppSettings.DefaultMapRouteCapacityWarningThresholdPercent;
    private string _tomTomApiKey = AppSettings.ResolveDefaultTomTomApiKey();
    private int _tomTomTrafficRefreshSeconds = AppSettings.DefaultTomTomTrafficRefreshSeconds;
    private int _tomTomRouteRecalcDebounceMs = AppSettings.DefaultTomTomRouteRecalcDebounceMs;
    private int _tomTomVehicleOnlyMaxSpeedKmh = AppSettings.DefaultTomTomVehicleOnlyMaxSpeedKmh;
    private int _tomTomVehicleWithTrailerMaxSpeedKmh = AppSettings.DefaultTomTomVehicleWithTrailerMaxSpeedKmh;
    private int _trafficBufferPercentFrom0500To0730 = AppSettings.DefaultTrafficBufferPercentFrom0500To0730;
    private int _trafficBufferPercentFrom0730To0900 = AppSettings.DefaultTrafficBufferPercentFrom0730To0900;
    private int _trafficBufferPercentFrom0900To1530 = AppSettings.DefaultTrafficBufferPercentFrom0900To1530;
    private int _trafficBufferPercentFrom1530To1830 = AppSettings.DefaultTrafficBufferPercentFrom1530To1830;
    private int _stayMinutesFreiBordsteinkante = AppSettings.DefaultStayMinutesFreiBordsteinkante;
    private int _stayMinutesMitVerteilung = AppSettings.DefaultStayMinutesMitVerteilung;
    private int _stayMinutesMitVerteilungMontage = AppSettings.DefaultStayMinutesMitVerteilungMontage;
    private string _tomTomTrafficSeverityMode = AppSettings.DefaultTomTomTrafficSeverityMode;
    private bool _tomTomEnableTileCache = true;
    private string _webfleetAccountName = "gawela";
    private string _webfleetUserName = "Janine Fäsi";
    private string _webfleetApiKey = string.Empty;
    private string _webfleetPassword = string.Empty;
    private int _webfleetPositionRefreshSeconds = WebfleetConnectionSettings.DefaultPositionRefreshSeconds;
    private bool _backupsEnabled;
    private string _backupDir = string.Empty;
    private string _backupModeDefault = "full";
    private int _backupRetentionDays = 30;
    private bool _autoBackupEnabled;
    private int _autoBackupIntervalDays = 7;
    private string _lastBackupIso = string.Empty;
    private string _applicationVersion = string.Empty;
    private string _runtimeVersion = string.Empty;
    private string _updateStatusText = "Noch nicht geprüft.";
    private string _availableUpdateVersion = "Noch nicht geprüft";
    private string _lastUpdateCheckText = "Noch nicht geprüft";
    private string _updatePublishedAtText = "-";
    private string _updateConfigPath = "Nicht gefunden";
    private string _updateActionUrl = string.Empty;
    private bool _isUpdateAvailable;
    private string _startupStatusText = "Noch keine Startdiagnose vorhanden.";
    private string _startupDetailText = "-";
    private string _startupRecordedAtText = "Noch keine Startdiagnose vorhanden.";
    private string _startupLastStepText = "-";
    private string _diagnosticsFilePath = string.Empty;
    private string _crashLogPath = string.Empty;
    private string _syncStatusText = "Lokaler Dateibetrieb ohne Live-Sync.";
    private string _syncModeText = "Lokaler Dateibetrieb";
    private string _lastSyncStatusChangeText = "Noch keine Statusänderung";
    private string _lastRemoteSyncText = "Noch keine externe Änderung";
    private string _lastLocalSyncText = "Noch keine lokale Änderung";
    private string _lastSyncActivityText = "Noch keine Synchronisationsaktivitaet";
    private string _syncErrorText = "-";
    private string _latestBackupFile = "n/a";
    private string _latestBackupModifiedText = "n/a";
    private int _availableBackupsCount;
    private bool _showGpsTool = true;
    private string _gpsToolUrl = AppSettings.DefaultGpsToolUrl;
    private bool _showSpediteurTool = true;
    private string _spediteurToolUrl = AppSettings.DefaultSpediteurToolUrl;
    private string _tourDefaultStartTime = AppSettings.DefaultTourStartTime;
    private string _validationSummary = string.Empty;
    private bool _suppressAutoSave;
    private long _settingsChangeRevision;
    private long _savedSettingsRevision;
    public override bool HasUnsavedChanges => _settingsChangeRevision != _savedSettingsRevision;
    private CancellationTokenSource? _autoSaveCts;
    private bool _autoSaveInProgress;
    private CancellationTokenSource? _pinInfoCardZoomBehaviorSaveCts;
    private string _currentUserName = string.Empty;
    private Dictionary<string, MapOverlayUserPreference> _mapOverlayPreferencesByUser = new(StringComparer.OrdinalIgnoreCase);
    private AppStorageMode _storageMode = AppStorageMode.JsonFiles;
    private string _postgreSqlHost = "localhost";
    private int _postgreSqlPort = 5432;
    private string _postgreSqlDatabase = "tourenplaner";
    private string _postgreSqlSchema = "app";
    private string _postgreSqlUsername = "postgres";
    private string _postgreSqlPassword = string.Empty;
    private bool _postgreSqlUseSsl;
    private int _postgreSqlTimeoutSeconds = 10;
    private int _postgreSqlChangeHistoryRetentionDays = PostgreSqlStorageSettings.DefaultChangeHistoryRetentionDays;
    private string _changeHistoryStatusText = string.Empty;
    private AppStorageMode _activeStorageMode = AppStorageMode.JsonFiles;

    public SettingsSectionViewModel(
        IAppSettingsStore settingsStore,
        string dataRoot,
        IOrderRepository? orderRepository = null,
        ISettingsRepository? settingsRepository = null,
        AppDataSyncService? dataSyncService = null,
        AppStorageMode activeStorageMode = AppStorageMode.JsonFiles,
        ITourRecordStore? tourRecordStore = null,
        IAppDataHistoryService? historyService = null,
        IVehicleDataStore? vehicleDataStore = null)
        : base("Settings", "Appearance, backup policy and restore operations.")
    {
        _repository = settingsStore;
        _validator = new SettingsValidator();
        _backupManager = new BackupManager();
        _orderRepository = orderRepository;
        _tourRecordStore = tourRecordStore;
        _xmlImportVehicleStore = vehicleDataStore;
        _orderMutationRepository = orderRepository as IOrderMutationRepository;
        _settingsRepository = settingsRepository;
        _dataSyncService = dataSyncService;
        _historyService = historyService;
        _dataRoot = dataRoot;
        _backupDir = GetDefaultBackupDirectory();
        _activeStorageMode = activeStorageMode;

        BackupModes =
        [
            "full",
            "incremental"
        ];

        StorageModeOptions =
        [
            new StorageModeOption(AppStorageMode.JsonFiles, "Lokale JSON-Dateien"),
            new StorageModeOption(AppStorageMode.PostgreSql, "PostgreSQL Mehrbenutzer")
        ];

        TomTomTrafficSeverityOptions =
        [
            new TomTomTrafficSeverityOption("standard", "TomTom Standard"),
            new TomTomTrafficSeverityOption("slightly_stricter", "Etwas strenger"),
            new TomTomTrafficSeverityOption("strict", "Streng")
        ];

        SettingsCategories =
        [
            new SettingsCategoryNavigationItem("general", "Allgemein", "Firmendaten, E-Mail-Vorlagen, Standard-Startzeit und eingeblendete Werkzeuge.", "\uE713"),
            new SettingsCategoryNavigationItem("map-display", "Karte & Darstellung", "Farben, Tourlinien, Karten-Infokarten, Filter und Zoomverhalten.", "\uE787"),
            new SettingsCategoryNavigationItem("tour-planning", "Touren & Planung", "Werkzeuggruppen, Aufenthaltszeiten, Kapazitätswarnungen, Geschwindigkeiten und Staupuffer.", "\uE8F1"),
            new SettingsCategoryNavigationItem("tomtom-routing", "TomTom & Routing", "API-Key, Karten-Cache und technische Aktualisierungswerte für TomTom.", "\uE81E"),
            new SettingsCategoryNavigationItem("webfleet", "WEBFLEET", "Fahrzeugpositionen, Auftragsversand und Verbindung zu TomTom GO Fleet.", "\uE707"),
            new SettingsCategoryNavigationItem("data-sync", "Datenquelle & Sync", "Lokale oder zentrale Datenspeicherung, PostgreSQL-Verbindung und Synchronisationsstatus.", "\uE8D4"),
            new SettingsCategoryNavigationItem("imports", "Importe", "XML-Dateien prüfen, Feldzuordnung anpassen und Aufträge kontrolliert importieren.", "\uE9F9"),
            new SettingsCategoryNavigationItem("backup", "Backup", "Sicherungen erstellen, Aufbewahrung festlegen und vorhandene Backups wiederherstellen.", "\uE72C"),
            new SettingsCategoryNavigationItem("system", "System", "Installierte Version, Updates, Startdiagnose, Protokolle und Konfigurationsprüfung.", "\uE895")
        ];
        _selectedSettingsCategory = SettingsCategories.FirstOrDefault();

        RefreshCommand = new AsyncCommand(RefreshAsync);
        SaveCommand = new AsyncCommand(SaveAsync);
        ValidateCommand = new DelegateCommand(ValidateCurrentSettings);
        ResetStatusColorsCommand = new DelegateCommand(ResetStatusColors);
        PickStatusColorNotSpecifiedCommand = CreateColorPickerCommand(
            "Nicht festgelegt",
            "Statusfarbe für Aufträge ohne Lieferstatus.",
            () => StatusColorNotSpecified,
            AppSettings.DefaultStatusColorNotSpecified,
            value => StatusColorNotSpecified = value);
        PickStatusColorOrderedCommand = CreateColorPickerCommand(
            "Bestellt",
            "Statusfarbe für bestellte Aufträge.",
            () => StatusColorOrdered,
            AppSettings.DefaultStatusColorOrdered,
            value => StatusColorOrdered = value);
        PickStatusColorOnTheWayCommand = CreateColorPickerCommand(
            "Unterwegs",
            "Statusfarbe für unterwegs befindliche Aufträge.",
            () => StatusColorOnTheWay,
            AppSettings.DefaultStatusColorOnTheWay,
            value => StatusColorOnTheWay = value);
        PickStatusColorPartiallyReadyCommand = CreateColorPickerCommand(
            "Teilweise bereit",
            "Statusfarbe für teilweise bereite Aufträge.",
            () => StatusColorPartiallyReady,
            AppSettings.DefaultStatusColorPartiallyReady,
            value => StatusColorPartiallyReady = value);
        PickStatusColorPendingPreparationCommand = CreateColorPickerCommand(
            "Zu richten / Teilweise zu richten",
            "Statusfarbe für zu richtende oder teilweise zu richtende Aufträge.",
            () => StatusColorPendingPreparation,
            AppSettings.DefaultStatusColorPendingPreparation,
            value => StatusColorPendingPreparation = value);
        PickStatusColorInStockCommand = CreateColorPickerCommand(
            "Lieferbereit",
            "Statusfarbe für voll lieferbereite Aufträge.",
            () => StatusColorInStock,
            AppSettings.DefaultStatusColorInStock,
            value => StatusColorInStock = value);
        PickStatusColorPlannedCommand = CreateColorPickerCommand(
            "Eingeplant",
            "Statusfarbe für bereits eingeplante Aufträge und Tourhinweise.",
            () => StatusColorPlanned,
            AppSettings.DefaultStatusColorPlanned,
            value => StatusColorPlanned = value);
        PickCalendarLoadWarningColorCommand = CreateColorPickerCommand(
            "Kalender-Warnung",
            "Akzentfarbe für stark ausgelastete Kalendertage.",
            () => CalendarLoadWarningColor,
            AppSettings.DefaultCalendarLoadWarningColor,
            value => CalendarLoadWarningColor = value);
        PickCalendarLoadCriticalColorCommand = CreateColorPickerCommand(
            "Kalender-Kritisch",
            "Akzentfarbe für kritische Kalendertage.",
            () => CalendarLoadCriticalColor,
            AppSettings.DefaultCalendarLoadCriticalColor,
            value => CalendarLoadCriticalColor = value);
        CreateBackupCommand = new AsyncCommand(CreateBackupAsync);
        RestoreLatestBackupCommand = new AsyncCommand(RestoreLatestBackupAsync);
        CleanupBackupsCommand = new DelegateCommand(CleanupBackups);
        BrowseBackupDirectoryCommand = new DelegateCommand(BrowseBackupDirectory);
        CheckForUpdatesCommand = new AsyncCommand(CheckForUpdatesAsync);
        DownloadAvailableUpdateCommand = new DelegateCommand(DownloadAvailableUpdate, () => CanDownloadAvailableUpdate);
        TestPostgreSqlConnectionCommand = new AsyncCommand(
            TestPostgreSqlConnectionAsync,
            () => IsPostgreSqlStorageMode);
        ActivatePostgreSqlAndRestartCommand = new AsyncCommand(
            ActivatePostgreSqlAndRestartAsync,
            () => IsPostgreSqlStorageMode);
        RefreshChangeHistoryCommand = new AsyncCommand(
            RefreshChangeHistoryAsync,
            () => IsPostgreSqlHistoryAvailable);
        TestWebfleetConnectionCommand = new AsyncCommand(TestWebfleetConnectionAsync, () => HasWebfleetCredentials);

        // XML Import Commands
        BrowseXmlImportFileCommand = new DelegateCommand(BrowseXmlImportFile);
        DownloadXmlTemplateCommand = new DelegateCommand(DownloadXmlTemplateFile);
        PreviewXmlImportCommand = new AsyncCommand(
            PreviewXmlImportAsync,
            canExecute: () => !string.IsNullOrWhiteSpace(XmlImportFilePath) && !IsXmlImportBusy);
        ImportOrdersCommand = new AsyncCommand(
            ImportOrdersAsync,
            canExecute: CanImportOrders);

        XmlImportPreviewItems = [];
        XmlImportPreviewErrors = [];
        XmlImportPreviewWarnings = [];
        XmlImportPinIssueItems = [];
        XmlImportStructureFields = CreateXmlImportStructureFields();
        XmlImportAddressFields = CreateXmlImportAddressFields();
        XmlImportOrderFields = CreateXmlImportOrderFields();
        XmlImportProductFields = CreateXmlImportProductFields();
        XmlImportProductExclusionFields = CreateXmlImportProductExclusionFields();
        XmlImportDeliveryTypeFields = CreateXmlImportDeliveryTypeFields();
        ChangeHistoryItems = [];

        AttachXmlImportFieldHandlers(XmlImportStructureFields);
        AttachXmlImportFieldHandlers(XmlImportAddressFields);
        AttachXmlImportFieldHandlers(XmlImportOrderFields);
        AttachXmlImportFieldHandlers(XmlImportProductFields);
        AttachXmlImportFieldHandlers(XmlImportProductExclusionFields);
        AttachXmlImportFieldHandlers(XmlImportDeliveryTypeFields);
        if (_dataSyncService is not null)
        {
            _dataSyncService.StatusChanged += OnSyncStatusChanged;
            _dataSyncService.DataChanged += OnHistoryDataChanged;
        }
        ApplySyncDiagnostics(_dataSyncService?.GetDiagnosticsSnapshot());

        PropertyChanged += OnSelfPropertyChanged;

        _ = RefreshAsync();
    }

    public ObservableCollection<string> BackupModes { get; }
    public ObservableCollection<StorageModeOption> StorageModeOptions { get; }
    public ObservableCollection<TomTomTrafficSeverityOption> TomTomTrafficSeverityOptions { get; }
    public ObservableCollection<SettingsCategoryNavigationItem> SettingsCategories { get; }

    public ICommand RefreshCommand { get; }

    public ICommand SaveCommand { get; }

    public ICommand ValidateCommand { get; }

    public ICommand ResetStatusColorsCommand { get; }

    public ICommand PickStatusColorNotSpecifiedCommand { get; }

    public ICommand PickStatusColorOrderedCommand { get; }

    public ICommand PickStatusColorOnTheWayCommand { get; }

    public ICommand PickStatusColorPartiallyReadyCommand { get; }

    public ICommand PickStatusColorPendingPreparationCommand { get; }

    public ICommand PickStatusColorInStockCommand { get; }

    public ICommand PickStatusColorPlannedCommand { get; }

    public ICommand PickCalendarLoadWarningColorCommand { get; }

    public ICommand PickCalendarLoadCriticalColorCommand { get; }

    public ICommand CreateBackupCommand { get; }

    public ICommand RestoreLatestBackupCommand { get; }

    public ICommand CleanupBackupsCommand { get; }

    public ICommand BrowseBackupDirectoryCommand { get; }

    public AsyncCommand CheckForUpdatesCommand { get; }

    public DelegateCommand DownloadAvailableUpdateCommand { get; }

    public AsyncCommand TestPostgreSqlConnectionCommand { get; }

    public AsyncCommand ActivatePostgreSqlAndRestartCommand { get; }

    public AsyncCommand RefreshChangeHistoryCommand { get; }

    public ObservableCollection<AppDataHistoryDisplayItem> ChangeHistoryItems { get; }

    public ICommand BrowseXmlImportFileCommand { get; }

    public ICommand DownloadXmlTemplateCommand { get; }

    public AsyncCommand PreviewXmlImportCommand { get; }

    public AsyncCommand ImportOrdersCommand { get; }

    public ObservableCollection<XmlImportPreviewListItemViewModel> XmlImportPreviewItems { get; }

    public ObservableCollection<string> XmlImportPreviewErrors { get; }

    public ObservableCollection<string> XmlImportPreviewWarnings { get; }

    public ObservableCollection<XmlImportPinIssueListItemViewModel> XmlImportPinIssueItems { get; }

    public ObservableCollection<XmlImportMappingFieldViewModel> XmlImportStructureFields { get; }

    public ObservableCollection<XmlImportMappingFieldViewModel> XmlImportAddressFields { get; }

    public ObservableCollection<XmlImportMappingFieldViewModel> XmlImportOrderFields { get; }

    public ObservableCollection<XmlImportMappingFieldViewModel> XmlImportProductFields { get; }

    public ObservableCollection<XmlImportMappingFieldViewModel> XmlImportProductExclusionFields { get; }

    public ObservableCollection<XmlImportMappingFieldViewModel> XmlImportDeliveryTypeFields { get; }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public SettingsCategoryNavigationItem? SelectedSettingsCategory
    {
        get => _selectedSettingsCategory;
        set
        {
            var target = value ?? SettingsCategories.FirstOrDefault();
            if (SetProperty(ref _selectedSettingsCategory, target))
            {
                OnPropertyChanged(nameof(SelectedSettingsCategoryKey));
                OnPropertyChanged(nameof(SelectedSettingsCategoryTitle));
                OnPropertyChanged(nameof(SelectedSettingsCategoryDescription));
                if (string.Equals(target?.Key, "data-sync", StringComparison.Ordinal))
                {
                    RefreshChangeHistoryAsync().Forget();
                }
            }
        }
    }

    public string SelectedSettingsCategoryKey => SelectedSettingsCategory?.Key ?? string.Empty;

    public void SelectSettingsCategory(string key)
    {
        var normalizedKey = (key ?? string.Empty).Trim();
        SelectedSettingsCategory = SettingsCategories.FirstOrDefault(category =>
            string.Equals(category.Key, normalizedKey, StringComparison.OrdinalIgnoreCase));
    }

    public string AdditionalMaterialGroupsSummary => _additionalMaterialGroups.Count == 0
        ? "Noch keine Werkzeuggruppen eingerichtet."
        : $"{_additionalMaterialGroups.Count} Werkzeuggruppe(n) eingerichtet.";

    public IReadOnlyList<AdditionalMaterialGroup> GetAdditionalMaterialGroups() =>
        _additionalMaterialGroups.Select(CloneAdditionalMaterialGroup).ToList();

    public async Task SetAdditionalMaterialGroupsAsync(IEnumerable<AdditionalMaterialGroup> groups)
    {
        _additionalMaterialGroups = (groups ?? []).Select(CloneAdditionalMaterialGroup).ToList();
        OnPropertyChanged(nameof(AdditionalMaterialGroupsSummary));
        await SaveCoreAsync(showToast: true);
    }

    public string SelectedSettingsCategoryTitle => SelectedSettingsCategory?.Title ?? "Allgemein";

    public string SelectedSettingsCategoryDescription => SelectedSettingsCategory?.Description ?? "Verwalte die wichtigsten Standardwerte für den Tourenplaner.";

    public string ValidationSummary
    {
        get => _validationSummary;
        private set => SetProperty(ref _validationSummary, value);
    }

    public string AvisoEmailSubjectTemplate
    {
        get => _avisoEmailSubjectTemplate;
        set => SetProperty(ref _avisoEmailSubjectTemplate, value);
    }

    public string CompanyName
    {
        get => _companyName;
        set => SetProperty(ref _companyName, value);
    }

    public string CompanyStreet
    {
        get => _companyStreet;
        set => SetProperty(ref _companyStreet, value);
    }

    public string CompanyPostalCode
    {
        get => _companyPostalCode;
        set => SetProperty(ref _companyPostalCode, value);
    }

    public string CompanyCity
    {
        get => _companyCity;
        set => SetProperty(ref _companyCity, value);
    }

    public AppStorageMode StorageMode
    {
        get => _storageMode;
        set
        {
            if (SetProperty(ref _storageMode, value))
            {
                OnPropertyChanged(nameof(SelectedStorageModeOption));
                OnPropertyChanged(nameof(IsPostgreSqlStorageMode));
                OnPropertyChanged(nameof(StorageModeChangeHintText));
                TestPostgreSqlConnectionCommand.RaiseCanExecuteChanged();
                ActivatePostgreSqlAndRestartCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public StorageModeOption? SelectedStorageModeOption
    {
        get => StorageModeOptions.FirstOrDefault(x => x.Value == StorageMode);
        set
        {
            if (value is not null)
            {
                StorageMode = value.Value;
            }
        }
    }

    public bool IsPostgreSqlStorageMode => StorageMode == AppStorageMode.PostgreSql;

    public bool IsPostgreSqlHistoryAvailable => _activeStorageMode == AppStorageMode.PostgreSql &&
                                                _historyService?.HasPersistentHistory == true;

    public bool HasChangeHistoryItems => ChangeHistoryItems.Count > 0;

    public string ChangeHistoryStatusText
    {
        get => _changeHistoryStatusText;
        private set => SetProperty(ref _changeHistoryStatusText, value);
    }

    public string ActiveStorageModeDisplayName => _activeStorageMode == AppStorageMode.PostgreSql
        ? "PostgreSQL Mehrbenutzer"
        : "Lokale JSON-Dateien";

    public string ActiveStorageModeDetailText => _activeStorageMode == AppStorageMode.PostgreSql
        ? "Mehrbenutzerbetrieb mit zentraler Datenbank aktiv"
        : "Lokaler Dateibetrieb aktiv";

    public string StorageModeChangeHintText => IsPostgreSqlStorageMode
        ? "Nach dem Speichern startet die App beim nächsten Öffnen im PostgreSQL-Mehrbenutzerbetrieb."
        : "Nach dem Speichern startet die App beim nächsten Öffnen mit lokalen JSON-Dateien.";

    public string PostgreSqlHost
    {
        get => _postgreSqlHost;
        set => SetProperty(ref _postgreSqlHost, value);
    }

    public int PostgreSqlPort
    {
        get => _postgreSqlPort;
        set => SetProperty(ref _postgreSqlPort, value);
    }

    public string PostgreSqlDatabase
    {
        get => _postgreSqlDatabase;
        set => SetProperty(ref _postgreSqlDatabase, value);
    }

    public string PostgreSqlSchema
    {
        get => _postgreSqlSchema;
        set => SetProperty(ref _postgreSqlSchema, value);
    }

    public string PostgreSqlUsername
    {
        get => _postgreSqlUsername;
        set => SetProperty(ref _postgreSqlUsername, value);
    }

    public string PostgreSqlPassword
    {
        get => _postgreSqlPassword;
        set => SetProperty(ref _postgreSqlPassword, value);
    }

    public bool PostgreSqlUseSsl
    {
        get => _postgreSqlUseSsl;
        set => SetProperty(ref _postgreSqlUseSsl, value);
    }

    public int PostgreSqlTimeoutSeconds
    {
        get => _postgreSqlTimeoutSeconds;
        set => SetProperty(ref _postgreSqlTimeoutSeconds, value);
    }

    public int PostgreSqlChangeHistoryRetentionDays
    {
        get => _postgreSqlChangeHistoryRetentionDays;
        set => SetProperty(ref _postgreSqlChangeHistoryRetentionDays, value);
    }

    public string StatusColorNotSpecified
    {
        get => _statusColorNotSpecified;
        set => SetColorProperty(ref _statusColorNotSpecified, value, AppSettings.DefaultStatusColorNotSpecified);
    }

    public string StatusColorOrdered
    {
        get => _statusColorOrdered;
        set => SetColorProperty(ref _statusColorOrdered, value, AppSettings.DefaultStatusColorOrdered);
    }

    public string StatusColorOnTheWay
    {
        get => _statusColorOnTheWay;
        set => SetColorProperty(ref _statusColorOnTheWay, value, AppSettings.DefaultStatusColorOnTheWay);
    }

    public string StatusColorPartiallyReady
    {
        get => _statusColorPartiallyReady;
        set => SetColorProperty(ref _statusColorPartiallyReady, value, AppSettings.DefaultStatusColorPartiallyReady);
    }

    public string StatusColorPendingPreparation
    {
        get => _statusColorPendingPreparation;
        set => SetColorProperty(ref _statusColorPendingPreparation, value, AppSettings.DefaultStatusColorPendingPreparation);
    }

    public string StatusColorInStock
    {
        get => _statusColorInStock;
        set => SetColorProperty(ref _statusColorInStock, value, AppSettings.DefaultStatusColorInStock);
    }

    public string StatusColorPlanned
    {
        get => _statusColorPlanned;
        set => SetColorProperty(ref _statusColorPlanned, value, AppSettings.DefaultStatusColorPlanned);
    }

    public string CalendarLoadWarningColor
    {
        get => _calendarLoadWarningColor;
        set => SetColorProperty(ref _calendarLoadWarningColor, value, AppSettings.DefaultCalendarLoadWarningColor);
    }

    public string CalendarLoadCriticalColor
    {
        get => _calendarLoadCriticalColor;
        set => SetColorProperty(ref _calendarLoadCriticalColor, value, AppSettings.DefaultCalendarLoadCriticalColor);
    }

    public bool MapUseDistinctPlannedTourColors
    {
        get => _mapUseDistinctPlannedTourColors;
        set => SetProperty(ref _mapUseDistinctPlannedTourColors, value);
    }

    public int CalendarLoadWarningPeopleThreshold
    {
        get => _calendarLoadWarningPeopleThreshold;
        set => SetProperty(ref _calendarLoadWarningPeopleThreshold, value);
    }

    public int CalendarLoadCriticalPeopleThreshold
    {
        get => _calendarLoadCriticalPeopleThreshold;
        set => SetProperty(ref _calendarLoadCriticalPeopleThreshold, value);
    }

    public bool MapAutoOpenDetailsOnPinSelection
    {
        get => _mapAutoOpenDetailsOnPinSelection;
        set => SetProperty(ref _mapAutoOpenDetailsOnPinSelection, value);
    }

    public bool MapSearchDimNonMatchingPins
    {
        get => _mapSearchDimNonMatchingPins;
        set => SetProperty(ref _mapSearchDimNonMatchingPins, value);
    }

    public bool MapOpenPinInfoCardOnHover
    {
        get => _mapOpenPinInfoCardOnHover;
        set => SetProperty(ref _mapOpenPinInfoCardOnHover, value);
    }

    public bool MapPinInfoCardShowName
    {
        get => _mapPinInfoCardShowName;
        set => SetProperty(ref _mapPinInfoCardShowName, value);
    }

    private MapTopBarPreference _mapTopBar = new();
    internal MapTopBarPreference MapTopBar
    {
        get => _mapTopBar;
        private set
        {
            if (!SetProperty(ref _mapTopBar, value)) return;
            OnPropertyChanged(nameof(ShowMapTopBarFilter));
            OnPropertyChanged(nameof(ShowMapTopBarLegend));
            OnPropertyChanged(nameof(ShowMapTopBarPlannedTours));
            OnPropertyChanged(nameof(ShowMapTopBarInfoCards));
            OnPropertyChanged(nameof(ShowMapTopBarWebfleet));
            OnPropertyChanged(nameof(ShowMapTopBarXmlImport));
            OnPropertyChanged(nameof(ShowMapTopBarRouteExport));
            OnPropertyChanged(nameof(ShowMapTopBarUserSelection));
            OnPropertyChanged(nameof(ShowMapTopBarUndo));
            OnPropertyChanged(nameof(ShowMapTopBarRedo));
        }
    }

    public bool ShowMapTopBarFilter
    {
        get => MapTopBar.ShowFilter;
        set => MapTopBar = MapTopBar with { ShowFilter = value };
    }

    public bool ShowMapTopBarLegend
    {
        get => MapTopBar.ShowLegend;
        set => MapTopBar = MapTopBar with { ShowLegend = value };
    }

    public bool ShowMapTopBarPlannedTours
    {
        get => MapTopBar.ShowPlannedTours;
        set => MapTopBar = MapTopBar with { ShowPlannedTours = value };
    }

    public bool ShowMapTopBarInfoCards
    {
        get => MapTopBar.ShowInfoCards;
        set => MapTopBar = MapTopBar with { ShowInfoCards = value };
    }

    public bool ShowMapTopBarWebfleet
    {
        get => MapTopBar.ShowWebfleet;
        set => MapTopBar = MapTopBar with { ShowWebfleet = value };
    }

    public bool ShowMapTopBarXmlImport
    {
        get => MapTopBar.ShowXmlImport;
        set => MapTopBar = MapTopBar with { ShowXmlImport = value };
    }

    public bool ShowMapTopBarRouteExport
    {
        get => MapTopBar.ShowRouteExport;
        set => MapTopBar = MapTopBar with { ShowRouteExport = value };
    }

    public bool ShowMapTopBarUserSelection
    {
        get => MapTopBar.ShowUserSelection;
        set => MapTopBar = MapTopBar with { ShowUserSelection = value };
    }

    public bool ShowMapTopBarUndo
    {
        get => MapTopBar.ShowUndo;
        set => MapTopBar = MapTopBar with { ShowUndo = value };
    }

    public bool ShowMapTopBarRedo
    {
        get => MapTopBar.ShowRedo;
        set => MapTopBar = MapTopBar with { ShowRedo = value };
    }


    public bool MapPinInfoCardShowOrderNumber
    {
        get => _mapPinInfoCardShowOrderNumber;
        set => SetProperty(ref _mapPinInfoCardShowOrderNumber, value);
    }

    public bool MapPinInfoCardShowStreet
    {
        get => _mapPinInfoCardShowStreet;
        set => SetProperty(ref _mapPinInfoCardShowStreet, value);
    }

    public bool MapPinInfoCardShowPostalCodeCity
    {
        get => _mapPinInfoCardShowPostalCodeCity;
        set => SetProperty(ref _mapPinInfoCardShowPostalCodeCity, value);
    }

    public bool MapPinInfoCardShowNotes
    {
        get => _mapPinInfoCardShowNotes;
        set => SetProperty(ref _mapPinInfoCardShowNotes, value);
    }

    public bool MapPinInfoCardShowProducts
    {
        get => _mapPinInfoCardShowProducts;
        set => SetProperty(ref _mapPinInfoCardShowProducts, value);
    }

    public bool MapPinInfoCardShowTotalWeight
    {
        get => _mapPinInfoCardShowTotalWeight;
        set => SetProperty(ref _mapPinInfoCardShowTotalWeight, value);
    }

    public double PinInfoCardZoomBehaviorStrength
    {
        get => _pinInfoCardZoomBehaviorStrength;
        set
        {
            var clamped = Math.Clamp(value, 0.2d, 4.0d);
            if (SetProperty(ref _pinInfoCardZoomBehaviorStrength, clamped))
            {
                RequestPinInfoCardZoomBehaviorStrengthSave();
            }
        }
    }

    public int MapRouteCapacityWarningThresholdPercent
    {
        get => _mapRouteCapacityWarningThresholdPercent;
        set => SetProperty(ref _mapRouteCapacityWarningThresholdPercent, value);
    }

    public string TomTomApiKey
    {
        get => _tomTomApiKey;
        set => SetProperty(ref _tomTomApiKey, value);
    }

    public int TomTomTrafficRefreshSeconds
    {
        get => _tomTomTrafficRefreshSeconds;
        set => SetProperty(ref _tomTomTrafficRefreshSeconds, value);
    }

    public int TomTomRouteRecalcDebounceMs
    {
        get => _tomTomRouteRecalcDebounceMs;
        set => SetProperty(ref _tomTomRouteRecalcDebounceMs, value);
    }

    public int TomTomVehicleOnlyMaxSpeedKmh
    {
        get => _tomTomVehicleOnlyMaxSpeedKmh;
        set => SetProperty(ref _tomTomVehicleOnlyMaxSpeedKmh, value);
    }

    public int TomTomVehicleWithTrailerMaxSpeedKmh
    {
        get => _tomTomVehicleWithTrailerMaxSpeedKmh;
        set => SetProperty(ref _tomTomVehicleWithTrailerMaxSpeedKmh, value);
    }

    public int TrafficBufferPercentFrom0500To0730
    {
        get => _trafficBufferPercentFrom0500To0730;
        set => SetProperty(ref _trafficBufferPercentFrom0500To0730, value);
    }

    public int TrafficBufferPercentFrom0730To0900
    {
        get => _trafficBufferPercentFrom0730To0900;
        set => SetProperty(ref _trafficBufferPercentFrom0730To0900, value);
    }

    public int TrafficBufferPercentFrom0900To1530
    {
        get => _trafficBufferPercentFrom0900To1530;
        set => SetProperty(ref _trafficBufferPercentFrom0900To1530, value);
    }

    public int TrafficBufferPercentFrom1530To1830
    {
        get => _trafficBufferPercentFrom1530To1830;
        set => SetProperty(ref _trafficBufferPercentFrom1530To1830, value);
    }

    public int StayMinutesFreiBordsteinkante
    {
        get => _stayMinutesFreiBordsteinkante;
        set => SetProperty(ref _stayMinutesFreiBordsteinkante, value);
    }

    public int StayMinutesMitVerteilung
    {
        get => _stayMinutesMitVerteilung;
        set => SetProperty(ref _stayMinutesMitVerteilung, value);
    }

    public int StayMinutesMitVerteilungMontage
    {
        get => _stayMinutesMitVerteilungMontage;
        set => SetProperty(ref _stayMinutesMitVerteilungMontage, value);
    }

    public TomTomTrafficSeverityOption? SelectedTomTomTrafficSeverityOption
    {
        get => TomTomTrafficSeverityOptions.FirstOrDefault(x => string.Equals(x.Key, _tomTomTrafficSeverityMode, StringComparison.OrdinalIgnoreCase))
               ?? TomTomTrafficSeverityOptions.FirstOrDefault();
        set
        {
            if (value is null)
            {
                return;
            }

            TomTomTrafficSeverityMode = value.Key;
        }
    }

    public string TomTomTrafficSeverityMode
    {
        get => _tomTomTrafficSeverityMode;
        set
        {
            var normalized = AppSettings.NormalizeTomTomTrafficSeverityMode(value);
            if (SetProperty(ref _tomTomTrafficSeverityMode, normalized))
            {
                OnPropertyChanged(nameof(SelectedTomTomTrafficSeverityOption));
            }
        }
    }

    public bool TomTomEnableTileCache
    {
        get => _tomTomEnableTileCache;
        set => SetProperty(ref _tomTomEnableTileCache, value);
    }

    public string WebfleetAccountName { get => _webfleetAccountName; set { if (SetProperty(ref _webfleetAccountName, value)) { OnPropertyChanged(nameof(HasWebfleetCredentials)); RaiseWebfleetCommandStates(); } } }
    public string WebfleetUserName { get => _webfleetUserName; set { if (SetProperty(ref _webfleetUserName, value)) { OnPropertyChanged(nameof(HasWebfleetCredentials)); RaiseWebfleetCommandStates(); } } }
    public string WebfleetApiKey { get => _webfleetApiKey; set { if (SetProperty(ref _webfleetApiKey, value)) { OnPropertyChanged(nameof(HasWebfleetCredentials)); RaiseWebfleetCommandStates(); } } }
    public string WebfleetPassword { get => _webfleetPassword; set { if (SetProperty(ref _webfleetPassword, value)) { OnPropertyChanged(nameof(HasWebfleetCredentials)); RaiseWebfleetCommandStates(); } } }
    public int WebfleetPositionRefreshSeconds { get => _webfleetPositionRefreshSeconds; set => SetProperty(ref _webfleetPositionRefreshSeconds, value); }
    public bool HasWebfleetCredentials => !string.IsNullOrWhiteSpace(WebfleetAccountName) && !string.IsNullOrWhiteSpace(WebfleetUserName) && !string.IsNullOrWhiteSpace(WebfleetApiKey) && !string.IsNullOrWhiteSpace(WebfleetPassword);
    public ICommand TestWebfleetConnectionCommand { get; }

    public bool BackupsEnabled
    {
        get => _backupsEnabled;
        set => SetProperty(ref _backupsEnabled, value);
    }

    public string BackupDir
    {
        get => _backupDir;
        set => SetProperty(ref _backupDir, value);
    }

    public string BackupModeDefault
    {
        get => _backupModeDefault;
        set => SetProperty(ref _backupModeDefault, value);
    }

    public int BackupRetentionDays
    {
        get => _backupRetentionDays;
        set => SetProperty(ref _backupRetentionDays, value);
    }

    public bool AutoBackupEnabled
    {
        get => _autoBackupEnabled;
        set => SetProperty(ref _autoBackupEnabled, value);
    }

    public int AutoBackupIntervalDays
    {
        get => _autoBackupIntervalDays;
        set => SetProperty(ref _autoBackupIntervalDays, value);
    }

    public string LastBackupIso
    {
        get => _lastBackupIso;
        private set => SetProperty(ref _lastBackupIso, value);
    }

    public string ApplicationVersion
    {
        get => _applicationVersion;
        private set => SetProperty(ref _applicationVersion, value);
    }

    public string RuntimeVersion
    {
        get => _runtimeVersion;
        private set => SetProperty(ref _runtimeVersion, value);
    }

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    public string AvailableUpdateVersion
    {
        get => _availableUpdateVersion;
        private set => SetProperty(ref _availableUpdateVersion, value);
    }

    public string LastUpdateCheckText
    {
        get => _lastUpdateCheckText;
        private set => SetProperty(ref _lastUpdateCheckText, value);
    }

    public string UpdatePublishedAtText
    {
        get => _updatePublishedAtText;
        private set => SetProperty(ref _updatePublishedAtText, value);
    }

    public string UpdateConfigPath
    {
        get => _updateConfigPath;
        private set => SetProperty(ref _updateConfigPath, value);
    }

    public string StartupStatusText
    {
        get => _startupStatusText;
        private set => SetProperty(ref _startupStatusText, value);
    }

    public string StartupDetailText
    {
        get => _startupDetailText;
        private set => SetProperty(ref _startupDetailText, value);
    }

    public string StartupRecordedAtText
    {
        get => _startupRecordedAtText;
        private set => SetProperty(ref _startupRecordedAtText, value);
    }

    public string StartupLastStepText
    {
        get => _startupLastStepText;
        private set => SetProperty(ref _startupLastStepText, value);
    }

    public string DiagnosticsFilePath
    {
        get => _diagnosticsFilePath;
        private set => SetProperty(ref _diagnosticsFilePath, value);
    }

    public string CrashLogPath
    {
        get => _crashLogPath;
        private set => SetProperty(ref _crashLogPath, value);
    }

    public string SyncStatusText
    {
        get => _syncStatusText;
        private set => SetProperty(ref _syncStatusText, value);
    }

    public string SyncModeText
    {
        get => _syncModeText;
        private set => SetProperty(ref _syncModeText, value);
    }

    public string LastSyncStatusChangeText
    {
        get => _lastSyncStatusChangeText;
        private set => SetProperty(ref _lastSyncStatusChangeText, value);
    }

    public string LastRemoteSyncText
    {
        get => _lastRemoteSyncText;
        private set => SetProperty(ref _lastRemoteSyncText, value);
    }

    public string LastLocalSyncText
    {
        get => _lastLocalSyncText;
        private set => SetProperty(ref _lastLocalSyncText, value);
    }

    public string LastSyncActivityText
    {
        get => _lastSyncActivityText;
        private set => SetProperty(ref _lastSyncActivityText, value);
    }

    public string SyncErrorText
    {
        get => _syncErrorText;
        private set => SetProperty(ref _syncErrorText, value);
    }

    public bool CanDownloadAvailableUpdate => _isUpdateAvailable && !string.IsNullOrWhiteSpace(_updateActionUrl);

    public string LatestBackupFile
    {
        get => _latestBackupFile;
        private set
        {
            if (SetProperty(ref _latestBackupFile, value))
            {
                OnPropertyChanged(nameof(LatestBackupSummaryText));
            }
        }
    }

    public string LatestBackupModifiedText
    {
        get => _latestBackupModifiedText;
        private set
        {
            if (SetProperty(ref _latestBackupModifiedText, value))
            {
                OnPropertyChanged(nameof(LatestBackupSummaryText));
            }
        }
    }

    public int AvailableBackupsCount
    {
        get => _availableBackupsCount;
        private set => SetProperty(ref _availableBackupsCount, value);
    }

    public string LatestBackupSummaryText =>
        string.Equals(LatestBackupFile, "n/a", StringComparison.OrdinalIgnoreCase)
            ? "Keine Sicherung vorhanden"
            : $"{LatestBackupModifiedText} | {LatestBackupFile}";

    public bool ShowGpsTool
    {
        get => _showGpsTool;
        set => SetProperty(ref _showGpsTool, value);
    }

    public string GpsToolUrl
    {
        get => _gpsToolUrl;
        set => SetProperty(ref _gpsToolUrl, value);
    }

    public bool ShowSpediteurTool
    {
        get => _showSpediteurTool;
        set => SetProperty(ref _showSpediteurTool, value);
    }

    public string SpediteurToolUrl
    {
        get => _spediteurToolUrl;
        set => SetProperty(ref _spediteurToolUrl, value);
    }

    public string TourDefaultStartTime
    {
        get => _tourDefaultStartTime;
        set => SetProperty(ref _tourDefaultStartTime, value);
    }

    public string XmlImportFilePath
    {
        get => _xmlImportFilePath;
        set => SetProperty(ref _xmlImportFilePath, value);
    }

    public bool IsImportingOrders
    {
        get => _isImportingOrders;
        set
        {
            if (SetProperty(ref _isImportingOrders, value))
            {
                OnPropertyChanged(nameof(IsXmlImportBusy));
            }
        }
    }

    public bool IsPreviewingXmlImport
    {
        get => _isPreviewingXmlImport;
        private set
        {
            if (SetProperty(ref _isPreviewingXmlImport, value))
            {
                OnPropertyChanged(nameof(IsXmlImportBusy));
            }
        }
    }

    public string ImportStatusMessage
    {
        get => _importStatusMessage;
        set => SetProperty(ref _importStatusMessage, value);
    }

    public string XmlImportPreviewSummary
    {
        get => _xmlImportPreviewSummary;
        private set => SetProperty(ref _xmlImportPreviewSummary, value);
    }

    public bool IsXmlImportBusy => IsImportingOrders || IsPreviewingXmlImport;

    public bool HasXmlImportPreview => !string.IsNullOrWhiteSpace(XmlImportPreviewSummary);

    public bool HasXmlImportPreviewItems => XmlImportPreviewItems.Count > 0;

    public bool HasXmlImportPreviewErrors => XmlImportPreviewErrors.Count > 0;

    public bool HasXmlImportPreviewWarnings => XmlImportPreviewWarnings.Count > 0;

    public bool HasXmlImportPinIssues => XmlImportPinIssueItems.Count > 0;

    public bool HasXmlImportWarningsOrPinIssues => HasXmlImportPreviewWarnings || HasXmlImportPinIssues;

    public bool HasXmlImportPreviewHiddenItems => _xmlImportPreviewHiddenItemCount > 0;

    public string XmlImportPreviewHiddenItemsText => HasXmlImportPreviewHiddenItems
        ? $"{_xmlImportPreviewHiddenItemCount} weitere Position(en) sind aus Performance-Gründen ausgeblendet."
        : string.Empty;

    public async Task RefreshAsync()
    {
        _suppressAutoSave = true;
        try
        {
            var entryAssembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            ApplicationVersion =
                entryAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? entryAssembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version
                ?? entryAssembly.GetName().Version?.ToString()
                ?? "0.0.0";
            RuntimeVersion = Environment.Version.ToString();
            ResetUpdateStatus();
            UpdateConfigPath = AppRuntimeDiagnosticsService.FindUpdateConfigPath(AppContext.BaseDirectory) ?? "Nicht gefunden";
            CrashLogPath = AppRuntimeDiagnosticsService.GetCrashLogPath(_dataRoot);
            DiagnosticsFilePath = AppRuntimeDiagnosticsService.GetStartupDiagnosticsPath(_dataRoot);
            ApplyStartupDiagnostics(AppRuntimeDiagnosticsService.LoadStartupDiagnostics(_dataRoot));
            ApplySyncDiagnostics(_dataSyncService?.GetDiagnosticsSnapshot());

            var settings = await _repository.LoadAsync();
            ApplyModel(settings);
            await ApplyWebfleetUserProfileAsync(settings);
            OnPropertyChanged(nameof(ActiveStorageModeDisplayName));
            OnPropertyChanged(nameof(ActiveStorageModeDetailText));
            OnPropertyChanged(nameof(IsPostgreSqlHistoryAvailable));
            RefreshChangeHistoryCommand.RaiseCanExecuteChanged();
            await RefreshChangeHistoryAsync();
            UpdateBackupStatus(BackupDir);
            ValidationSummary = string.Empty;
            StatusText = string.Empty;
            await CheckForUpdatesCoreAsync(showToastWhenUpToDate: false);
        }
        finally
        {
            _suppressAutoSave = false;
        }
    }

    public async Task SaveAsync()
    {
        await SaveCoreAsync(showToast: true);
    }

    private async Task SaveCoreAsync(bool showToast)
    {
        var savingRevision = _settingsChangeRevision;
        var existingSettings = await _repository.LoadAsync();
        var model = BuildModel(existingSettings);
        var validation = _validator.Validate(model);
        if (!validation.IsValid)
        {
            ValidationSummary = string.Join(Environment.NewLine, validation.Errors);
            StatusText = showToast
                ? "Validation failed. Settings were not saved."
                : "Auto-save paused: validation failed.";
            return;
        }

        await _repository.SaveAsync(model);
        await WebfleetUserSettingsService.SaveAsync(_currentUserName, BuildWebfleetUserProfile());
        _savedSettingsRevision = savingRevision;
        ValidationSummary = string.Empty;
        UpdateBackupStatus(model.BackupDir);
        _dataSyncService?.PublishSettings(_instanceId);
        if (IsPostgreSqlHistoryAvailable && _historyService is not null)
        {
            await _historyService.CleanupExpiredEntriesAsync(model.PostgreSqlStorage.ChangeHistoryRetentionDays);
            await RefreshChangeHistoryAsync();
        }
        StatusText = showToast ? "Settings saved." : string.Empty;
        if (showToast)
        {
            ToastNotificationService.ShowInfo("Einstellungen gespeichert.");
        }
    }

    private void OnSelfPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(XmlImportFilePath))
        {
            ClearXmlImportPreview(clearStatus: false);
            RaiseXmlImportCommandStates();
        }
        else if (e.PropertyName == nameof(IsImportingOrders) || e.PropertyName == nameof(IsPreviewingXmlImport))
        {
            RaiseXmlImportCommandStates();
        }

        if (_suppressAutoSave || _autoSaveInProgress)
        {
            return;
        }

        if (!ShouldAutoSaveProperty(e.PropertyName))
        {
            return;
        }

        ScheduleAutoSave();
    }

    private void ScheduleAutoSave()
    {
        _settingsChangeRevision++;
        _autoSaveCts?.Cancel();
        _autoSaveCts?.Dispose();
        _autoSaveCts = new CancellationTokenSource();
        ScheduleAutoSaveAsync(_autoSaveCts.Token).Forget(ex =>
            Debug.WriteLine($"Auto-save failed: {ex.Message}"));
    }

    private async Task ScheduleAutoSaveAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(700, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _autoSaveInProgress = true;
            await SaveCoreAsync(showToast: false);
        }
        finally
        {
            _autoSaveInProgress = false;
        }
    }

    private static bool ShouldAutoSaveProperty(string? propertyName)
    {
        return propertyName is
            nameof(AvisoEmailSubjectTemplate) or
            nameof(CompanyName) or
            nameof(CompanyStreet) or
            nameof(CompanyPostalCode) or
            nameof(CompanyCity) or
            nameof(StorageMode) or
            nameof(PostgreSqlHost) or
            nameof(PostgreSqlPort) or
            nameof(PostgreSqlDatabase) or
            nameof(PostgreSqlSchema) or
            nameof(PostgreSqlUsername) or
            nameof(PostgreSqlPassword) or
            nameof(PostgreSqlUseSsl) or
            nameof(PostgreSqlTimeoutSeconds) or
            nameof(PostgreSqlChangeHistoryRetentionDays) or
            nameof(StatusColorNotSpecified) or
            nameof(StatusColorOrdered) or
            nameof(StatusColorOnTheWay) or
            nameof(StatusColorPartiallyReady) or
            nameof(StatusColorPendingPreparation) or
            nameof(StatusColorInStock) or
            nameof(StatusColorPlanned) or
            nameof(CalendarLoadWarningColor) or
            nameof(CalendarLoadCriticalColor) or
            nameof(MapUseDistinctPlannedTourColors) or
            nameof(CalendarLoadWarningPeopleThreshold) or
            nameof(CalendarLoadCriticalPeopleThreshold) or
            nameof(MapAutoOpenDetailsOnPinSelection) or
            nameof(MapSearchDimNonMatchingPins) or
            nameof(MapOpenPinInfoCardOnHover) or
            nameof(MapPinInfoCardShowName) or
            nameof(MapTopBar) or
            nameof(MapPinInfoCardShowOrderNumber) or
            nameof(MapPinInfoCardShowStreet) or
            nameof(MapPinInfoCardShowPostalCodeCity) or
            nameof(MapPinInfoCardShowNotes) or
            nameof(MapPinInfoCardShowProducts) or
            nameof(MapPinInfoCardShowTotalWeight) or
            nameof(PinInfoCardZoomBehaviorStrength) or
            nameof(MapRouteCapacityWarningThresholdPercent) or
            nameof(TomTomApiKey) or
            nameof(TomTomTrafficRefreshSeconds) or
            nameof(TomTomRouteRecalcDebounceMs) or
            nameof(TomTomVehicleOnlyMaxSpeedKmh) or
            nameof(TomTomVehicleWithTrailerMaxSpeedKmh) or
            nameof(TrafficBufferPercentFrom0500To0730) or
            nameof(TrafficBufferPercentFrom0730To0900) or
            nameof(TrafficBufferPercentFrom0900To1530) or
            nameof(TrafficBufferPercentFrom1530To1830) or
            nameof(StayMinutesFreiBordsteinkante) or
            nameof(StayMinutesMitVerteilung) or
            nameof(StayMinutesMitVerteilungMontage) or
            nameof(TomTomTrafficSeverityMode) or
            nameof(TomTomEnableTileCache) or
            nameof(WebfleetAccountName) or
            nameof(WebfleetUserName) or
            nameof(WebfleetApiKey) or
            nameof(WebfleetPassword) or
            nameof(WebfleetPositionRefreshSeconds) or
            nameof(BackupsEnabled) or
            nameof(BackupDir) or
            nameof(BackupModeDefault) or
            nameof(BackupRetentionDays) or
            nameof(AutoBackupEnabled) or
            nameof(AutoBackupIntervalDays) or
            nameof(ShowGpsTool) or
            nameof(GpsToolUrl) or
            nameof(ShowSpediteurTool) or
            nameof(SpediteurToolUrl) or
            nameof(TourDefaultStartTime) or
            nameof(XmlImportFilePath);
    }

    public async Task CreateBackupAsync()
    {
        var model = BuildModel(await _repository.LoadAsync());
        BackupDir = model.BackupDir;
        var validation = _validator.Validate(model);
        if (!validation.IsValid)
        {
            ValidationSummary = string.Join(Environment.NewLine, validation.Errors);
            StatusText = "Backup cancelled because settings are invalid.";
            return;
        }

        try
        {
            var backupPath = await PreUpdateBackupService.CreateAsync(
                _dataRoot,
                ApplicationVersion,
                "manual",
                destinationDirectory: model.BackupDir,
                fileNamePurpose: "manual");

            model.LastBackupIso = DateTimeOffset.Now.ToString("O");
            LastBackupIso = model.LastBackupIso;
            await _repository.SaveAsync(model);
            UpdateBackupStatus(model.BackupDir);

            StatusText = $"Backup erstellt: {Path.GetFileName(backupPath)}";
            ValidationSummary = string.Empty;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            StatusText = "Backup konnte nicht erstellt werden.";
            ValidationSummary = $"Das Backup-Verzeichnis konnte nicht verwendet werden: {ex.Message}";
        }
    }

    public async Task RestoreLatestBackupAsync()
    {
        var model = BuildModel(await _repository.LoadAsync());
        var initialDirectory = string.IsNullOrWhiteSpace(model.BackupDir)
            ? GetDefaultBackupDirectory()
            : model.BackupDir;
        var dialog = new OpenFileDialog
        {
            Title = "Tourenplaner-Sicherung auswählen",
            Filter = "Tourenplaner-Sicherungen (*.zip;*.bak)|*.zip;*.bak|Alle Dateien (*.*)|*.*",
            InitialDirectory = Directory.Exists(Path.Combine(initialDirectory, "pre-update"))
                ? Path.Combine(initialDirectory, "pre-update")
                : initialDirectory,
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var backupPath = dialog.FileName;
        if (string.Equals(Path.GetExtension(backupPath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var sourceMode = UnifiedBackupRestoreService.ReadSourceMode(backupPath);
                var sourceName = sourceMode == AppStorageMode.PostgreSql ? "PostgreSQL" : "lokale Dateien";
                var targetName = IsPostgreSqlStorageMode ? "PostgreSQL" : "lokale Dateien";
                var impactWarning = IsPostgreSqlStorageMode
                    ? "Die Wiederherstellung ersetzt die zentralen Daten für alle verbundenen PCs. Bitte stellen Sie sicher, dass die anderen Benutzer den Tourenplaner geschlossen haben.\n\n"
                    : "Die Wiederherstellung ersetzt die lokalen Daten auf diesem PC.\n\n";
                var confirm = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                    $"Quelle: {sourceName}\nZiel: {targetName}\n\n" + impactWarning +
                    "Vorher wird automatisch eine zusätzliche Sicherung des aktuellen Zustands erstellt.\n\n" +
                    $"Sicherung: {Path.GetFileName(backupPath)}\n\nJetzt wiederherstellen?",
                    "Tourenplaner-Sicherung wiederherstellen",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes)
                {
                    return;
                }

                StatusText = "Aktueller Zustand wird zusätzlich gesichert...";
                await PreUpdateBackupService.CreateAsync(
                    _dataRoot,
                    $"restore-safety-{ApplicationVersion}",
                    "before-restore");
                StatusText = "Sicherung wird wiederhergestellt...";
                await new UnifiedBackupRestoreService().RestoreAsync(
                    backupPath,
                    _dataRoot,
                    IsPostgreSqlStorageMode ? AppStorageMode.PostgreSql : AppStorageMode.JsonFiles,
                    IsPostgreSqlStorageMode ? BuildPostgreSqlStorageSettings() : null);
                _dataSyncService?.Publish(new AppDataChangedEventArgs(
                    _instanceId,
                    AppDataKind.Orders | AppDataKind.Tours | AppDataKind.Vehicles | AppDataKind.Employees |
                    AppDataKind.Settings | AppDataKind.CalendarEntries));
                StatusText = "Sicherung wurde wiederhergestellt. Der Speichermodus dieses PCs wurde beibehalten. Bitte das Programm neu starten.";
                ValidationSummary = string.Empty;
            }
            catch (Exception ex)
            {
                StatusText = "Wiederherstellung fehlgeschlagen.";
                ValidationSummary = ex.Message;
            }
            return;
        }

        var legacyConfirm = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            "Diese ältere .bak-Sicherung wird in das neue einheitliche Format konvertiert. " +
            (IsPostgreSqlStorageMode
                ? "Danach werden die zentralen PostgreSQL-Daten für alle verbundenen PCs ersetzt.\n\n"
                : "Danach werden die lokalen Daten dieses PCs ersetzt.\n\n") +
            "Vorher wird automatisch eine zusätzliche Sicherung des aktuellen Zustands erstellt.\n\n" +
            $"Sicherung: {Path.GetFileName(backupPath)}\n\nJetzt wiederherstellen?",
            "Ältere Sicherung wiederherstellen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (legacyConfirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            StatusText = "Aktueller Zustand wird zusätzlich gesichert...";
            await PreUpdateBackupService.CreateAsync(
                _dataRoot,
                $"restore-safety-{ApplicationVersion}",
                "before-restore");
            StatusText = "Ältere Sicherung wird konvertiert und wiederhergestellt...";
            await new UnifiedBackupRestoreService().RestoreLegacyBakAsync(
                backupPath,
                _dataRoot,
                IsPostgreSqlStorageMode ? AppStorageMode.PostgreSql : AppStorageMode.JsonFiles,
                IsPostgreSqlStorageMode ? BuildPostgreSqlStorageSettings() : null);
            StatusText = "Sicherung wurde wiederhergestellt. Der Speichermodus dieses PCs wurde beibehalten. Bitte das Programm neu starten.";
            ValidationSummary = string.Empty;
        }
        catch (Exception ex)
        {
            StatusText = "Wiederherstellung fehlgeschlagen.";
            ValidationSummary = ex.Message;
        }
    }

    public void CleanupBackups()
    {
        var model = BuildModel();
        _backupManager.CleanupOldBackups(model.BackupDir, model.BackupRetentionDays);
        UpdateBackupStatus(model.BackupDir);
        StatusText = "Backup cleanup executed.";
    }

    private async Task CheckForUpdatesAsync()
    {
        await CheckForUpdatesCoreAsync(showToastWhenUpToDate: true);
    }

    private async Task TestPostgreSqlConnectionAsync()
    {
        try
        {
            var databaseName = await VerifyPostgreSqlConnectionAsync();

            ValidationSummary = string.Empty;
            StatusText = $"PostgreSQL-Verbindung erfolgreich. Datenbank: {databaseName ?? PostgreSqlDatabase}, Schema: {BuildPostgreSqlStorageSettings().Schema}.";
            ToastNotificationService.ShowInfo("PostgreSQL-Verbindung erfolgreich getestet.");
        }
        catch (Exception ex)
        {
            StatusText = $"PostgreSQL-Verbindung fehlgeschlagen: {ex.Message}";
        }
    }

    private async Task TestWebfleetConnectionAsync()
    {
        try
        {
            var service = new WebfleetConnectService();
            var result = await service.TestConnectionAsync(new WebfleetConnectionSettings
            {
                AccountName = WebfleetAccountName.Trim(),
                UserName = WebfleetUserName.Trim(),
                ApiKey = WebfleetApiKey.Trim(),
                Password = WebfleetPassword,
                PositionRefreshSeconds = WebfleetPositionRefreshSeconds
            });
            StatusText = result;
            ToastNotificationService.ShowInfo(result);
        }
        catch (Exception ex)
        {
            StatusText = $"WEBFLEET-Verbindung fehlgeschlagen: {ex.Message}";
        }
    }

    private void RaiseWebfleetCommandStates()
    {
        if (TestWebfleetConnectionCommand is AsyncCommand command)
        {
            command.RaiseCanExecuteChanged();
        }
    }

    private async Task ActivatePostgreSqlAndRestartAsync()
    {
        var postgreSqlSettings = BuildPostgreSqlStorageSettings();
        try
        {
            await VerifyPostgreSqlConnectionAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"PostgreSQL-Aktivierung abgebrochen: {ex.Message}";
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Die PostgreSQL-Verbindung konnte nicht geprüft werden.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                "PostgreSQL aktivieren",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var model = BuildModel();
        var validation = _validator.Validate(model);
        if (!validation.IsValid)
        {
            ValidationSummary = string.Join(Environment.NewLine, validation.Errors);
            StatusText = "PostgreSQL-Aktivierung abgebrochen: Einstellungen sind noch ungültig.";
            return;
        }

        try
        {
            var targetEmployees = await new PostgreSqlEmployeesRepository(postgreSqlSettings).LoadAsync();
            if (targetEmployees.Count == 0)
            {
                var localEmployeesPath = Path.Combine(_dataRoot, "employees.json");
                var localEmployees = await new JsonEmployeesRepository(localEmployeesPath).LoadAsync();
                if (!localEmployees.Any(x => x.HasProgramProfile && !string.IsNullOrWhiteSpace(x.DisplayName)))
                {
                    throw new InvalidOperationException(
                        "Die lokalen Daten enthalten keinen Mitarbeiter mit Programmprofil. " +
                        "PostgreSQL kann deshalb nicht als startfähiger Datenspeicher aktiviert werden.");
                }

                StatusText = "Lokale Daten werden nach PostgreSQL übertragen...";
                var migrationBackup = await PreUpdateBackupService.CreateAsync(
                    _dataRoot,
                    ApplicationVersion,
                    "postgresql-activation",
                    fileNamePurpose: "before-postgresql-activation",
                    storageModeOverride: AppStorageMode.JsonFiles);
                await new UnifiedBackupRestoreService().RestoreAsync(
                    migrationBackup,
                    _dataRoot,
                    AppStorageMode.PostgreSql,
                    postgreSqlSettings);
            }
        }
        catch (Exception ex)
        {
            StatusText = $"PostgreSQL-Aktivierung abgebrochen: {ex.Message}";
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Die lokalen Daten konnten nicht sicher nach PostgreSQL übertragen werden.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                "PostgreSQL aktivieren",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        await _repository.SaveAsync(model);
        ValidationSummary = string.Empty;
        StatusText = "PostgreSQL wird aktiviert. Die App startet neu...";

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            StatusText = "Neustart fehlgeschlagen: Programmdatei wurde nicht gefunden.";
            return;
        }

        Process.Start(new ProcessStartInfo(executablePath)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty
        });

        System.Windows.Application.Current.Shutdown();
    }

    private async Task CheckForUpdatesCoreAsync(bool showToastWhenUpToDate)
    {
        UpdateStatusText = "Suche nach Updates...";
        UpdateConfigPath = AppRuntimeDiagnosticsService.FindUpdateConfigPath(AppContext.BaseDirectory) ?? "Nicht gefunden";

        try
        {
            var result = await AppUpdateStatusService.CheckAsync();
            ApplicationVersion = result.CurrentVersion;
            UpdateStatusText = result.StatusText;
            AvailableUpdateVersion = result.IsUpdateAvailable
                ? result.AvailableVersion ?? "-"
                : "Kein Update verfügbar";
            LastUpdateCheckText = result.CheckedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
            UpdatePublishedAtText = TryFormatPublishedAt(result.PublishedAtUtc);
            _updateActionUrl = result.InstallerUrl?.Trim() ?? string.Empty;
            _isUpdateAvailable = result.IsUpdateAvailable;
            DownloadAvailableUpdateCommand.RaiseCanExecuteChanged();

            if (result.IsUpdateAvailable)
            {
                UpdateStatusText = $"Update {result.AvailableVersion} wird vorbereitet...";

                var progress = new Progress<string>(message => UpdateStatusText = message);
                var installResult = await InstalledAppUpdateService.TryApplyUpdateAsync(progress);
                if (installResult.UpdateWasStarted)
                {
                    System.Windows.Application.Current.Shutdown();
                    return;
                }

                if (!string.IsNullOrWhiteSpace(installResult.ErrorMessage))
                {
                    UpdateStatusText = $"Update konnte nicht gestartet werden: {installResult.ErrorMessage}";
                    ToastNotificationService.ShowInfo("Das Update konnte nicht gestartet werden.");
                    return;
                }

                UpdateStatusText = $"Update {result.AvailableVersion} ist verfügbar.";
            }
            else if (showToastWhenUpToDate)
            {
                ToastNotificationService.ShowInfo("Es ist bereits die neueste Version installiert.");
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"Update-Prüfung fehlgeschlagen: {ex.Message}";
            AvailableUpdateVersion = "Nicht verfügbar";
            LastUpdateCheckText = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss");
            UpdatePublishedAtText = "-";
            _updateActionUrl = string.Empty;
            _isUpdateAvailable = false;
            DownloadAvailableUpdateCommand.RaiseCanExecuteChanged();
            ToastNotificationService.ShowInfo("Die Update-Prüfung konnte nicht abgeschlossen werden.");
        }
    }

    private void DownloadAvailableUpdate()
    {
        if (string.IsNullOrWhiteSpace(_updateActionUrl))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(_updateActionUrl)
        {
            UseShellExecute = true
        });
    }

    private void ValidateCurrentSettings()
    {
        var validation = _validator.Validate(BuildModel());
        ValidationSummary = validation.IsValid
            ? "Settings validation successful."
            : string.Join(Environment.NewLine, validation.Errors);
        StatusText = validation.IsValid ? "Validation OK." : "Validation reported issues.";
    }

    private void ResetStatusColors()
    {
        StatusColorNotSpecified = AppSettings.DefaultStatusColorNotSpecified;
        StatusColorOrdered = AppSettings.DefaultStatusColorOrdered;
        StatusColorOnTheWay = AppSettings.DefaultStatusColorOnTheWay;
        StatusColorPartiallyReady = AppSettings.DefaultStatusColorPartiallyReady;
        StatusColorPendingPreparation = AppSettings.DefaultStatusColorPendingPreparation;
        StatusColorInStock = AppSettings.DefaultStatusColorInStock;
        StatusColorPlanned = AppSettings.DefaultStatusColorPlanned;
        CalendarLoadWarningColor = AppSettings.DefaultCalendarLoadWarningColor;
        CalendarLoadCriticalColor = AppSettings.DefaultCalendarLoadCriticalColor;
        MapUseDistinctPlannedTourColors = true;
        StatusText = "Farben auf Standard zurückgesetzt.";
    }

    private void ResetUpdateStatus()
    {
        UpdateStatusText = "Noch nicht geprüft.";
        AvailableUpdateVersion = "Noch nicht geprüft";
        LastUpdateCheckText = "Noch nicht geprüft";
        UpdatePublishedAtText = "-";
        UpdateConfigPath = AppRuntimeDiagnosticsService.FindUpdateConfigPath(AppContext.BaseDirectory) ?? "Nicht gefunden";
        _updateActionUrl = string.Empty;
        _isUpdateAvailable = false;
        DownloadAvailableUpdateCommand.RaiseCanExecuteChanged();
    }

    private void OnSyncStatusChanged(object? sender, AppDataSyncDiagnosticsSnapshot snapshot)
    {
        if (System.Windows.Application.Current?.Dispatcher?.CheckAccess() == false)
        {
            _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => OnSyncStatusChanged(sender, snapshot));
            return;
        }

        ApplySyncDiagnostics(snapshot);
    }

    private void OnHistoryDataChanged(object? sender, AppDataChangedEventArgs args)
    {
        if (!IsPostgreSqlHistoryAvailable ||
            !string.Equals(SelectedSettingsCategoryKey, "data-sync", StringComparison.Ordinal))
        {
            return;
        }

        RefreshChangeHistoryAsync().Forget();
    }

    private void ApplyStartupDiagnostics(AppStartupDiagnosticsSnapshot snapshot)
    {
        StartupStatusText = snapshot.Summary;
        StartupDetailText = string.IsNullOrWhiteSpace(snapshot.Detail) ? "-" : snapshot.Detail!;
        StartupLastStepText = string.IsNullOrWhiteSpace(snapshot.LastStep) ? "-" : snapshot.LastStep!;
        StartupRecordedAtText = snapshot.RecordedAtUtc == DateTime.MinValue
            ? "Noch keine Startdiagnose vorhanden."
            : snapshot.RecordedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
        DiagnosticsFilePath = string.IsNullOrWhiteSpace(snapshot.DiagnosticsFilePath)
            ? AppRuntimeDiagnosticsService.GetStartupDiagnosticsPath(_dataRoot)
            : snapshot.DiagnosticsFilePath;
        CrashLogPath = string.IsNullOrWhiteSpace(snapshot.CrashLogPath)
            ? AppRuntimeDiagnosticsService.GetCrashLogPath(_dataRoot)
            : snapshot.CrashLogPath;
    }

    private void ApplySyncDiagnostics(AppDataSyncDiagnosticsSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            SyncModeText = "Lokaler Dateibetrieb";
            SyncStatusText = "Lokaler Dateibetrieb ohne Live-Sync.";
            LastSyncStatusChangeText = "Noch keine Statusänderung";
            LastRemoteSyncText = "Noch keine externe Änderung";
            LastLocalSyncText = "Noch keine lokale Änderung";
            LastSyncActivityText = "Noch keine Synchronisationsaktivitaet";
            SyncErrorText = "-";
            return;
        }

        SyncModeText = snapshot.IsRemoteSyncEnabled
            ? (snapshot.IsRemoteSyncConnected ? "PostgreSQL Mehrbenutzer verbunden" : "PostgreSQL Mehrbenutzer getrennt")
            : "Lokaler Dateibetrieb";
        SyncStatusText = snapshot.StatusText;
        LastSyncStatusChangeText = FormatOptionalDateTime(snapshot.LastStatusChangeUtc, "Noch keine Statusänderung");
        LastRemoteSyncText = FormatOptionalDateTime(snapshot.LastRemoteChangeUtc, "Noch keine externe Änderung");
        LastLocalSyncText = FormatOptionalDateTime(snapshot.LastLocalPublishUtc, "Noch keine lokale Änderung");
        LastSyncActivityText = FormatOptionalDateTime(snapshot.LastAnyChangeUtc, "Noch keine Synchronisationsaktivitaet");
        SyncErrorText = string.IsNullOrWhiteSpace(snapshot.LastErrorMessage) ? "-" : snapshot.LastErrorMessage!;
    }

    private AppSettings BuildModel(AppSettings? existingSettings = null)
    {
        var model = existingSettings ?? new AppSettings();
        var currentUserName = AppSettings.NormalizeUserName(_currentUserName);
        var userPreference = model.ResolveUserPreference(currentUserName);

        userPreference.AppearanceMode = "Light";
        userPreference.AvisoEmailSubjectTemplate = string.IsNullOrWhiteSpace(AvisoEmailSubjectTemplate)
            ? AppSettings.DefaultAvisoEmailSubjectTemplate
            : AvisoEmailSubjectTemplate.Trim();
        userPreference.StatusColorNotSpecified = NormalizeHexColor(StatusColorNotSpecified, AppSettings.DefaultStatusColorNotSpecified);
        userPreference.StatusColorOrdered = NormalizeHexColor(StatusColorOrdered, AppSettings.DefaultStatusColorOrdered);
        userPreference.StatusColorOnTheWay = NormalizeHexColor(StatusColorOnTheWay, AppSettings.DefaultStatusColorOnTheWay);
        userPreference.StatusColorPartiallyReady = NormalizeHexColor(StatusColorPartiallyReady, AppSettings.DefaultStatusColorPartiallyReady);
        userPreference.StatusColorPendingPreparation = NormalizeHexColor(StatusColorPendingPreparation, AppSettings.DefaultStatusColorPendingPreparation);
        userPreference.StatusColorInStock = NormalizeHexColor(StatusColorInStock, AppSettings.DefaultStatusColorInStock);
        userPreference.StatusColorPlanned = NormalizeHexColor(StatusColorPlanned, AppSettings.DefaultStatusColorPlanned);
        userPreference.CalendarLoadWarningColor = NormalizeHexColor(CalendarLoadWarningColor, AppSettings.DefaultCalendarLoadWarningColor);
        userPreference.CalendarLoadCriticalColor = NormalizeHexColor(CalendarLoadCriticalColor, AppSettings.DefaultCalendarLoadCriticalColor);
        userPreference.MapUseDistinctPlannedTourColors = MapUseDistinctPlannedTourColors;
        userPreference.CalendarLoadWarningPeopleThreshold = CalendarLoadWarningPeopleThreshold;
        userPreference.CalendarLoadCriticalPeopleThreshold = CalendarLoadCriticalPeopleThreshold;
        userPreference.MapAutoOpenDetailsOnPinSelection = MapAutoOpenDetailsOnPinSelection;
        userPreference.MapSearchDimNonMatchingPins = MapSearchDimNonMatchingPins;
        userPreference.MapOpenPinInfoCardOnHover = MapOpenPinInfoCardOnHover;
        userPreference.MapPinInfoCardShowName = MapPinInfoCardShowName;
        userPreference.MapTopBar = MapTopBar;
        userPreference.MapPinInfoCardShowOrderNumber = MapPinInfoCardShowOrderNumber;
        userPreference.MapPinInfoCardShowStreet = MapPinInfoCardShowStreet;
        userPreference.MapPinInfoCardShowPostalCodeCity = MapPinInfoCardShowPostalCodeCity;
        userPreference.MapPinInfoCardShowNotes = MapPinInfoCardShowNotes;
        userPreference.MapPinInfoCardShowProducts = MapPinInfoCardShowProducts;
        userPreference.MapPinInfoCardShowTotalWeight = MapPinInfoCardShowTotalWeight;
        userPreference.PinInfoCardZoomBehaviorStrength = Math.Clamp(PinInfoCardZoomBehaviorStrength, 0.2d, 4.0d);
        userPreference.MapRouteCapacityWarningThresholdPercent = Math.Clamp(MapRouteCapacityWarningThresholdPercent, 0, 100);
        userPreference.ShowGpsTool = ShowGpsTool;
        userPreference.GpsToolUrl = string.IsNullOrWhiteSpace(GpsToolUrl) ? AppSettings.DefaultGpsToolUrl : GpsToolUrl.Trim();
        userPreference.ShowSpediteurTool = ShowSpediteurTool;
        userPreference.SpediteurToolUrl = string.IsNullOrWhiteSpace(SpediteurToolUrl) ? AppSettings.DefaultSpediteurToolUrl : SpediteurToolUrl.Trim();
        userPreference.TourDefaultStartTime = NormalizeTourDefaultStartTime(TourDefaultStartTime);
        userPreference.TomTomTrafficRefreshSeconds = Math.Max(15, TomTomTrafficRefreshSeconds);
        userPreference.TomTomRouteRecalcDebounceMs = Math.Clamp(TomTomRouteRecalcDebounceMs, 100, 10000);
        userPreference.TomTomVehicleOnlyMaxSpeedKmh = Math.Clamp(TomTomVehicleOnlyMaxSpeedKmh, 1, 250);
        userPreference.TomTomVehicleWithTrailerMaxSpeedKmh = Math.Clamp(TomTomVehicleWithTrailerMaxSpeedKmh, 1, 250);
        userPreference.TrafficBufferPercentPerThirtyMinutes = Math.Clamp(TrafficBufferPercentFrom0500To0730, 0, 100);
        userPreference.TrafficBufferPercentFrom0500To0730 = Math.Clamp(TrafficBufferPercentFrom0500To0730, 0, 100);
        userPreference.TrafficBufferPercentFrom0730To0900 = Math.Clamp(TrafficBufferPercentFrom0730To0900, 0, 100);
        userPreference.TrafficBufferPercentFrom0900To1530 = Math.Clamp(TrafficBufferPercentFrom0900To1530, 0, 100);
        userPreference.TrafficBufferPercentFrom1530To1830 = Math.Clamp(TrafficBufferPercentFrom1530To1830, 0, 100);
        userPreference.TomTomTrafficSeverityMode = AppSettings.NormalizeTomTomTrafficSeverityMode(TomTomTrafficSeverityMode);
        userPreference.TomTomEnableTileCache = TomTomEnableTileCache;

        model.AppearanceMode = "Light";
        model.CompanyName = string.IsNullOrWhiteSpace(CompanyName) ? "Firma" : CompanyName.Trim();
        model.CompanyStreet = (CompanyStreet ?? string.Empty).Trim();
        model.CompanyPostalCode = (CompanyPostalCode ?? string.Empty).Trim();
        model.CompanyCity = (CompanyCity ?? string.Empty).Trim();
        model.StorageMode = StorageMode;
        model.PostgreSqlStorage = BuildPostgreSqlStorageSettings();
        model.TomTomApiKey = (TomTomApiKey ?? string.Empty).Trim();
        model.TomTomTrafficRefreshSeconds = Math.Max(15, TomTomTrafficRefreshSeconds);
        model.TomTomRouteRecalcDebounceMs = Math.Clamp(TomTomRouteRecalcDebounceMs, 100, 10000);
        model.TomTomVehicleOnlyMaxSpeedKmh = Math.Clamp(TomTomVehicleOnlyMaxSpeedKmh, 1, 250);
        model.TomTomVehicleWithTrailerMaxSpeedKmh = Math.Clamp(TomTomVehicleWithTrailerMaxSpeedKmh, 1, 250);
        model.TrafficBufferPercentPerThirtyMinutes = Math.Clamp(TrafficBufferPercentFrom0500To0730, 0, 100);
        model.TrafficBufferPercentFrom0500To0730 = Math.Clamp(TrafficBufferPercentFrom0500To0730, 0, 100);
        model.TrafficBufferPercentFrom0730To0900 = Math.Clamp(TrafficBufferPercentFrom0730To0900, 0, 100);
        model.TrafficBufferPercentFrom0900To1530 = Math.Clamp(TrafficBufferPercentFrom0900To1530, 0, 100);
        model.TrafficBufferPercentFrom1530To1830 = Math.Clamp(TrafficBufferPercentFrom1530To1830, 0, 100);
        model.StayMinutesFreiBordsteinkante = AppSettings.NormalizeStayMinutes(StayMinutesFreiBordsteinkante, AppSettings.DefaultStayMinutesFreiBordsteinkante);
        model.StayMinutesMitVerteilung = AppSettings.NormalizeStayMinutes(StayMinutesMitVerteilung, AppSettings.DefaultStayMinutesMitVerteilung);
        model.StayMinutesMitVerteilungMontage = AppSettings.NormalizeStayMinutes(StayMinutesMitVerteilungMontage, AppSettings.DefaultStayMinutesMitVerteilungMontage);
        model.TomTomTrafficSeverityMode = AppSettings.NormalizeTomTomTrafficSeverityMode(TomTomTrafficSeverityMode);
        model.CurrentUserName = currentUserName;
        model.MapOverlayPreferencesByUser = new Dictionary<string, MapOverlayUserPreference>(
            model.MapOverlayPreferencesByUser ?? _mapOverlayPreferencesByUser ?? new Dictionary<string, MapOverlayUserPreference>(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        model.BackupsEnabled = BackupsEnabled;
        model.BackupDir = ResolveBackupDirectory(BackupDir);
        model.BackupModeDefault = (BackupModeDefault ?? string.Empty).Trim();
        model.BackupRetentionDays = BackupRetentionDays;
        model.AutoBackupEnabled = AutoBackupEnabled;
        model.AutoBackupIntervalDays = AutoBackupIntervalDays;
        model.LastBackupIso = LastBackupIso;
        model.XmlImportFilePath = (XmlImportFilePath ?? string.Empty).Trim();
        model.XmlImportMapping = BuildXmlImportMapping().WithDefaults();
        model.AdditionalMaterialGroups = _additionalMaterialGroups.Select(CloneAdditionalMaterialGroup).ToList();
        model.QuickAccessItems = new List<string>();
        model.SetUserPreference(currentUserName, userPreference);

        return model;
    }

    private void ApplyModel(AppSettings settings)
    {
        var currentUserName = AppSettings.NormalizeUserName(LocalUserSessionService.CurrentUserName);
        var userPreference = settings.ResolveUserPreference(currentUserName);

        AvisoEmailSubjectTemplate = string.IsNullOrWhiteSpace(userPreference.AvisoEmailSubjectTemplate)
            ? AppSettings.DefaultAvisoEmailSubjectTemplate
            : userPreference.AvisoEmailSubjectTemplate;
        CompanyName = string.IsNullOrWhiteSpace(settings.CompanyName) ? "Firma" : settings.CompanyName;
        CompanyStreet = settings.CompanyStreet ?? string.Empty;
        CompanyPostalCode = settings.CompanyPostalCode ?? string.Empty;
        CompanyCity = settings.CompanyCity ?? string.Empty;
        StorageMode = settings.StorageMode;
        PostgreSqlHost = string.IsNullOrWhiteSpace(settings.PostgreSqlStorage?.Host) ? "localhost" : settings.PostgreSqlStorage.Host;
        PostgreSqlPort = settings.PostgreSqlStorage?.Port > 0 ? settings.PostgreSqlStorage.Port : 5432;
        PostgreSqlDatabase = string.IsNullOrWhiteSpace(settings.PostgreSqlStorage?.Database) ? "tourenplaner" : settings.PostgreSqlStorage.Database;
        PostgreSqlSchema = string.IsNullOrWhiteSpace(settings.PostgreSqlStorage?.Schema) ? "app" : settings.PostgreSqlStorage.Schema;
        PostgreSqlUsername = string.IsNullOrWhiteSpace(settings.PostgreSqlStorage?.Username) ? "postgres" : settings.PostgreSqlStorage.Username;
        PostgreSqlPassword = settings.PostgreSqlStorage?.Password ?? string.Empty;
        PostgreSqlUseSsl = settings.PostgreSqlStorage?.UseSsl ?? false;
        PostgreSqlTimeoutSeconds = settings.PostgreSqlStorage?.TimeoutSeconds > 0 ? settings.PostgreSqlStorage.TimeoutSeconds : 10;
        PostgreSqlChangeHistoryRetentionDays = settings.PostgreSqlStorage?.ChangeHistoryRetentionDays > 0
            ? settings.PostgreSqlStorage.ChangeHistoryRetentionDays
            : PostgreSqlStorageSettings.DefaultChangeHistoryRetentionDays;
        StatusColorNotSpecified = NormalizeHexColor(userPreference.StatusColorNotSpecified, AppSettings.DefaultStatusColorNotSpecified);
        StatusColorOrdered = NormalizeHexColor(userPreference.StatusColorOrdered, AppSettings.DefaultStatusColorOrdered);
        StatusColorOnTheWay = NormalizeHexColor(userPreference.StatusColorOnTheWay, AppSettings.DefaultStatusColorOnTheWay);
        StatusColorPartiallyReady = NormalizeHexColor(userPreference.StatusColorPartiallyReady, AppSettings.DefaultStatusColorPartiallyReady);
        StatusColorPendingPreparation = NormalizeHexColor(userPreference.StatusColorPendingPreparation, AppSettings.DefaultStatusColorPendingPreparation);
        StatusColorInStock = NormalizeHexColor(userPreference.StatusColorInStock, AppSettings.DefaultStatusColorInStock);
        StatusColorPlanned = NormalizeHexColor(userPreference.StatusColorPlanned, AppSettings.DefaultStatusColorPlanned);
        CalendarLoadWarningColor = NormalizeHexColor(userPreference.CalendarLoadWarningColor, AppSettings.DefaultCalendarLoadWarningColor);
        CalendarLoadCriticalColor = NormalizeHexColor(userPreference.CalendarLoadCriticalColor, AppSettings.DefaultCalendarLoadCriticalColor);
        MapUseDistinctPlannedTourColors = userPreference.MapUseDistinctPlannedTourColors;
        CalendarLoadWarningPeopleThreshold = userPreference.CalendarLoadWarningPeopleThreshold < 1 ? 1 : userPreference.CalendarLoadWarningPeopleThreshold;
        CalendarLoadCriticalPeopleThreshold = userPreference.CalendarLoadCriticalPeopleThreshold < 1 ? 2 : userPreference.CalendarLoadCriticalPeopleThreshold;
        MapAutoOpenDetailsOnPinSelection = userPreference.MapAutoOpenDetailsOnPinSelection;
        MapSearchDimNonMatchingPins = userPreference.MapSearchDimNonMatchingPins;
        MapOpenPinInfoCardOnHover = userPreference.MapOpenPinInfoCardOnHover;
        MapPinInfoCardShowName = userPreference.MapPinInfoCardShowName;
        MapTopBar = userPreference.MapTopBar ?? new();
        MapPinInfoCardShowOrderNumber = userPreference.MapPinInfoCardShowOrderNumber;
        MapPinInfoCardShowStreet = userPreference.MapPinInfoCardShowStreet;
        MapPinInfoCardShowPostalCodeCity = userPreference.MapPinInfoCardShowPostalCodeCity;
        MapPinInfoCardShowNotes = userPreference.MapPinInfoCardShowNotes;
        MapPinInfoCardShowProducts = userPreference.MapPinInfoCardShowProducts;
        MapPinInfoCardShowTotalWeight = userPreference.MapPinInfoCardShowTotalWeight;
        PinInfoCardZoomBehaviorStrength = userPreference.PinInfoCardZoomBehaviorStrength is >= 0.2d and <= 4.0d
            ? userPreference.PinInfoCardZoomBehaviorStrength
            : AppSettings.DefaultPinInfoCardZoomBehaviorStrength;
        MapRouteCapacityWarningThresholdPercent = userPreference.MapRouteCapacityWarningThresholdPercent is < 0 or > 100
            ? AppSettings.DefaultMapRouteCapacityWarningThresholdPercent
            : userPreference.MapRouteCapacityWarningThresholdPercent;
        TomTomApiKey = settings.TomTomApiKey ?? string.Empty;
        TomTomTrafficRefreshSeconds = userPreference.TomTomTrafficRefreshSeconds < 15 ? AppSettings.DefaultTomTomTrafficRefreshSeconds : userPreference.TomTomTrafficRefreshSeconds;
        TomTomRouteRecalcDebounceMs = userPreference.TomTomRouteRecalcDebounceMs is < 100 or > 10000 ? AppSettings.DefaultTomTomRouteRecalcDebounceMs : userPreference.TomTomRouteRecalcDebounceMs;
        TomTomVehicleOnlyMaxSpeedKmh = userPreference.TomTomVehicleOnlyMaxSpeedKmh is < 1 or > 250 ? AppSettings.DefaultTomTomVehicleOnlyMaxSpeedKmh : userPreference.TomTomVehicleOnlyMaxSpeedKmh;
        TomTomVehicleWithTrailerMaxSpeedKmh = userPreference.TomTomVehicleWithTrailerMaxSpeedKmh is < 1 or > 250 ? AppSettings.DefaultTomTomVehicleWithTrailerMaxSpeedKmh : userPreference.TomTomVehicleWithTrailerMaxSpeedKmh;
        TrafficBufferPercentFrom0500To0730 = ResolveTrafficBufferPercent(
            userPreference.TrafficBufferPercentFrom0500To0730,
            userPreference.TrafficBufferPercentPerThirtyMinutes,
            AppSettings.DefaultTrafficBufferPercentFrom0500To0730);
        TrafficBufferPercentFrom0730To0900 = ResolveTrafficBufferPercent(
            userPreference.TrafficBufferPercentFrom0730To0900,
            userPreference.TrafficBufferPercentPerThirtyMinutes,
            AppSettings.DefaultTrafficBufferPercentFrom0730To0900);
        TrafficBufferPercentFrom0900To1530 = ResolveTrafficBufferPercent(
            userPreference.TrafficBufferPercentFrom0900To1530,
            userPreference.TrafficBufferPercentPerThirtyMinutes,
            AppSettings.DefaultTrafficBufferPercentFrom0900To1530);
        TrafficBufferPercentFrom1530To1830 = ResolveTrafficBufferPercent(
            userPreference.TrafficBufferPercentFrom1530To1830,
            userPreference.TrafficBufferPercentPerThirtyMinutes,
            AppSettings.DefaultTrafficBufferPercentFrom1530To1830);
        StayMinutesFreiBordsteinkante = AppSettings.NormalizeStayMinutes(
            settings.StayMinutesFreiBordsteinkante,
            AppSettings.DefaultStayMinutesFreiBordsteinkante);
        StayMinutesMitVerteilung = AppSettings.NormalizeStayMinutes(
            settings.StayMinutesMitVerteilung,
            AppSettings.DefaultStayMinutesMitVerteilung);
        StayMinutesMitVerteilungMontage = AppSettings.NormalizeStayMinutes(
            settings.StayMinutesMitVerteilungMontage,
            AppSettings.DefaultStayMinutesMitVerteilungMontage);
        TomTomTrafficSeverityMode = AppSettings.NormalizeTomTomTrafficSeverityMode(userPreference.TomTomTrafficSeverityMode);
        TomTomEnableTileCache = userPreference.TomTomEnableTileCache;
        _currentUserName = currentUserName;
        _mapOverlayPreferencesByUser = new Dictionary<string, MapOverlayUserPreference>(
            settings.MapOverlayPreferencesByUser ?? new Dictionary<string, MapOverlayUserPreference>(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        BackupsEnabled = settings.BackupsEnabled;
        BackupDir = ResolveBackupDirectory(settings.BackupDir);
        BackupModeDefault = settings.BackupModeDefault;
        BackupRetentionDays = settings.BackupRetentionDays;
        AutoBackupEnabled = settings.AutoBackupEnabled;
        AutoBackupIntervalDays = settings.AutoBackupIntervalDays;
        LastBackupIso = settings.LastBackupIso;
        ShowGpsTool = userPreference.ShowGpsTool;
        GpsToolUrl = string.IsNullOrWhiteSpace(userPreference.GpsToolUrl) ? AppSettings.DefaultGpsToolUrl : userPreference.GpsToolUrl;
        ShowSpediteurTool = userPreference.ShowSpediteurTool;
        SpediteurToolUrl = string.IsNullOrWhiteSpace(userPreference.SpediteurToolUrl) ? AppSettings.DefaultSpediteurToolUrl : userPreference.SpediteurToolUrl;
        TourDefaultStartTime = NormalizeTourDefaultStartTime(userPreference.TourDefaultStartTime);
        _additionalMaterialGroups = (settings.AdditionalMaterialGroups ?? []).Select(CloneAdditionalMaterialGroup).ToList();
        OnPropertyChanged(nameof(AdditionalMaterialGroupsSummary));

        XmlImportFilePath = settings.XmlImportFilePath ?? string.Empty;
        ApplyXmlImportMapping(settings.XmlImportMapping);
    }

    private static AdditionalMaterialGroup CloneAdditionalMaterialGroup(AdditionalMaterialGroup source) => new()
    {
        Id = string.IsNullOrWhiteSpace(source.Id) ? Guid.NewGuid().ToString("N") : source.Id.Trim(),
        Name = (source.Name ?? string.Empty).Trim(),
        TotalWeightKg = source.TotalWeightKg,
        RequiresLoadingSpace = source.RequiresLoadingSpace,
        WidthMm = Math.Max(0, source.WidthMm),
        DepthMm = Math.Max(0, source.DepthMm),
        HeightMm = Math.Max(0, source.HeightMm),
        Items = (source.Items ?? []).Select(x => new AdditionalMaterialItem
        {
            Id = string.IsNullOrWhiteSpace(x.Id) ? Guid.NewGuid().ToString("N") : x.Id,
            Name = (x.Name ?? string.Empty).Trim(),
            Quantity = Math.Max(1, x.Quantity), WeightKg = Math.Max(0, x.WeightKg),
            RequiresLoadingSpace = x.RequiresLoadingSpace,
            WidthMm = Math.Max(0, x.WidthMm), DepthMm = Math.Max(0, x.DepthMm), HeightMm = Math.Max(0, x.HeightMm)
        }).ToList()
    };

    private WebfleetConnectionSettings BuildWebfleetUserProfile() => new()
    {
        IsEnabled = HasWebfleetCredentials,
        AccountName = (WebfleetAccountName ?? string.Empty).Trim(),
        UserName = (WebfleetUserName ?? string.Empty).Trim(),
        ApiKey = WebfleetCredentialProtector.Protect((WebfleetApiKey ?? string.Empty).Trim()),
        Password = WebfleetCredentialProtector.Protect(WebfleetPassword),
        PositionRefreshSeconds = Math.Clamp(WebfleetPositionRefreshSeconds, 30, 3600)
    };

    private async Task ApplyWebfleetUserProfileAsync(AppSettings settings)
    {
        var profile = await WebfleetUserSettingsService.LoadOrMigrateLegacyAsync(settings, _currentUserName);
        WebfleetAccountName = string.IsNullOrWhiteSpace(profile?.AccountName) ? "gawela" : profile.AccountName;
        WebfleetUserName = profile?.UserName ?? string.Empty;
        WebfleetApiKey = profile is null ? string.Empty : WebfleetCredentialProtector.Unprotect(profile.ApiKey);
        WebfleetPassword = profile is null ? string.Empty : WebfleetCredentialProtector.Unprotect(profile.Password);
        WebfleetPositionRefreshSeconds = profile is null || profile.PositionRefreshSeconds is < 30 or > 3600
            ? WebfleetConnectionSettings.DefaultPositionRefreshSeconds
            : profile.PositionRefreshSeconds;
    }

    private PostgreSqlStorageSettings BuildPostgreSqlStorageSettings()
    {
        return new PostgreSqlStorageSettings
        {
            Host = (PostgreSqlHost ?? string.Empty).Trim(),
            Port = PostgreSqlPort,
            Database = (PostgreSqlDatabase ?? string.Empty).Trim(),
            Schema = string.IsNullOrWhiteSpace(PostgreSqlSchema) ? "app" : PostgreSqlSchema.Trim(),
            Username = (PostgreSqlUsername ?? string.Empty).Trim(),
            Password = PostgreSqlPassword ?? string.Empty,
            UseSsl = PostgreSqlUseSsl,
            TimeoutSeconds = Math.Max(1, PostgreSqlTimeoutSeconds),
            ChangeHistoryRetentionDays = Math.Clamp(PostgreSqlChangeHistoryRetentionDays, 1, 3650)
        };
    }

    private async Task RefreshChangeHistoryAsync()
    {
        ChangeHistoryItems.Clear();
        OnPropertyChanged(nameof(HasChangeHistoryItems));
        if (!IsPostgreSqlHistoryAvailable || _historyService is null)
        {
            ChangeHistoryStatusText = "Der Änderungsverlauf ist nur im aktiven PostgreSQL-Modus verfügbar.";
            return;
        }

        try
        {
            var entries = await _historyService.LoadRecentEntriesAsync(100);
            foreach (var entry in entries) ChangeHistoryItems.Add(entry);
            OnPropertyChanged(nameof(HasChangeHistoryItems));
            ChangeHistoryStatusText = entries.Count == 0
                ? "Noch keine Änderungen protokolliert."
                : $"Die letzten {entries.Count} Änderungen werden angezeigt.";
        }
        catch (Exception ex)
        {
            ChangeHistoryStatusText = $"Änderungsverlauf konnte nicht geladen werden: {ex.Message}";
        }
    }

    private async Task<string?> VerifyPostgreSqlConnectionAsync()
    {
        var settings = BuildPostgreSqlStorageSettings();
        var connectionFactory = new PostgreSqlConnectionFactory();
        var schemaInitializer = new PostgreSqlSchemaInitializer();

        await using var connection = connectionFactory.CreateConnection(settings);
        await connection.OpenAsync();
        await schemaInitializer.EnsureSchemaAsync(connection, settings);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT current_database();";
        return (await command.ExecuteScalarAsync()) as string;
    }

    private ObservableCollection<XmlImportMappingFieldViewModel> CreateXmlImportStructureFields()
    {
        return
        [
            new XmlImportMappingFieldViewModel("Adress-Datensatz", XmlImportMappingSettings.DefaultAddressRecordElement, XmlImportMappingSettings.DefaultAddressRecordElement),
            new XmlImportMappingFieldViewModel("Auftrags-Datensatz", XmlImportMappingSettings.DefaultOrderRecordElement, XmlImportMappingSettings.DefaultOrderRecordElement),
            new XmlImportMappingFieldViewModel("Produkt-Datensatz", XmlImportMappingSettings.DefaultProductRecordElement, XmlImportMappingSettings.DefaultProductRecordElement)
        ];
    }

    private ObservableCollection<XmlImportMappingFieldViewModel> CreateXmlImportAddressFields()
    {
        return
        [
            new XmlImportMappingFieldViewModel("Rechnungsadresse", XmlImportMappingSettings.DefaultOrderBillingAddressBlock, XmlImportMappingSettings.DefaultOrderBillingAddressBlock),
            new XmlImportMappingFieldViewModel("Lieferadresse", XmlImportMappingSettings.DefaultOrderDeliveryAddressBlock, XmlImportMappingSettings.DefaultOrderDeliveryAddressBlock)
        ];
    }

    private ObservableCollection<XmlImportMappingFieldViewModel> CreateXmlImportOrderFields()
    {
        return
        [
            new XmlImportMappingFieldViewModel("Auftrags-ID", XmlImportMappingSettings.DefaultOrderId, XmlImportMappingSettings.DefaultOrderId),
            new XmlImportMappingFieldViewModel("Auftragsnummer", XmlImportMappingSettings.DefaultOrderNumber, XmlImportMappingSettings.DefaultOrderNumber),
            new XmlImportMappingFieldViewModel("Typ", XmlImportMappingSettings.DefaultOrderType, XmlImportMappingSettings.DefaultOrderType),
            new XmlImportMappingFieldViewModel("Auftragsdatum", XmlImportMappingSettings.DefaultOrderDate, XmlImportMappingSettings.DefaultOrderDate),
            new XmlImportMappingFieldViewModel("Adress-ID", XmlImportMappingSettings.DefaultOrderAddressId, XmlImportMappingSettings.DefaultOrderAddressId),
            new XmlImportMappingFieldViewModel("Adress-Nr. Auftraggeber", XmlImportMappingSettings.DefaultOrderAddressNumber, XmlImportMappingSettings.DefaultOrderAddressNumber),
            new XmlImportMappingFieldViewModel("Adress-Nr. Lieferung", XmlImportMappingSettings.DefaultOrderDeliveryAddressNumber, XmlImportMappingSettings.DefaultOrderDeliveryAddressNumber),
            new XmlImportMappingFieldViewModel("Person Auftraggeber", XmlImportMappingSettings.DefaultOrderContactPerson, XmlImportMappingSettings.DefaultOrderContactPerson),
            new XmlImportMappingFieldViewModel("Person Lieferung", XmlImportMappingSettings.DefaultOrderDeliveryContactPerson, XmlImportMappingSettings.DefaultOrderDeliveryContactPerson),
            new XmlImportMappingFieldViewModel("Lieferbedingung", XmlImportMappingSettings.DefaultOrderDeliveryCondition, XmlImportMappingSettings.DefaultOrderDeliveryCondition),
            new XmlImportMappingFieldViewModel("Lieferdatum", XmlImportMappingSettings.DefaultOrderDeliveryDate, XmlImportMappingSettings.DefaultOrderDeliveryDate),
            new XmlImportMappingFieldViewModel("Lieferung kann früher erfolgen", XmlImportMappingSettings.DefaultOrderDeliveryCanOccurEarlier, XmlImportMappingSettings.DefaultOrderDeliveryCanOccurEarlier),
            new XmlImportMappingFieldViewModel("Lieferzeit / Produktstatus", XmlImportMappingSettings.DefaultOrderDeliveryTime, XmlImportMappingSettings.DefaultOrderDeliveryTime),
            new XmlImportMappingFieldViewModel("Zahlungsbedingung", XmlImportMappingSettings.DefaultOrderPaymentTerms, XmlImportMappingSettings.DefaultOrderPaymentTerms),
            new XmlImportMappingFieldViewModel("Vorauszahlungsstatus", XmlImportMappingSettings.DefaultOrderPrepaymentStatus, XmlImportMappingSettings.DefaultOrderPrepaymentStatus),
            new XmlImportMappingFieldViewModel("Archiviert", XmlImportMappingSettings.DefaultOrderArchived, XmlImportMappingSettings.DefaultOrderArchived),
            new XmlImportMappingFieldViewModel("Gesperrt", XmlImportMappingSettings.DefaultOrderLocked, XmlImportMappingSettings.DefaultOrderLocked),
            new XmlImportMappingFieldViewModel("Notiz", XmlImportMappingSettings.DefaultOrderNote, XmlImportMappingSettings.DefaultOrderNote),
            new XmlImportMappingFieldViewModel("Lieferzeitraum", XmlImportMappingSettings.DefaultOrderDeliveryPeriod, XmlImportMappingSettings.DefaultOrderDeliveryPeriod)
        ];
    }

    private ObservableCollection<XmlImportMappingFieldViewModel> CreateXmlImportProductFields()
    {
        return
        [
            new XmlImportMappingFieldViewModel("Produkt-Auftrags-ID", XmlImportMappingSettings.DefaultProductOrderId, XmlImportMappingSettings.DefaultProductOrderId),
            new XmlImportMappingFieldViewModel("Artikelnummer", XmlImportMappingSettings.DefaultProductArticleNumber, XmlImportMappingSettings.DefaultProductArticleNumber),
            new XmlImportMappingFieldViewModel("Bezeichnung", XmlImportMappingSettings.DefaultProductDescription, XmlImportMappingSettings.DefaultProductDescription),
            new XmlImportMappingFieldViewModel("Lieferant", XmlImportMappingSettings.DefaultProductSupplier, XmlImportMappingSettings.DefaultProductSupplier),
            new XmlImportMappingFieldViewModel("Menge", XmlImportMappingSettings.DefaultProductQuantity, XmlImportMappingSettings.DefaultProductQuantity),
            new XmlImportMappingFieldViewModel("Gewicht", XmlImportMappingSettings.DefaultProductWeight, XmlImportMappingSettings.DefaultProductWeight),
            new XmlImportMappingFieldViewModel("Positionscode", XmlImportMappingSettings.DefaultProductPositionCode, XmlImportMappingSettings.DefaultProductPositionCode)
        ];
    }

    private ObservableCollection<XmlImportMappingFieldViewModel> CreateXmlImportProductExclusionFields()
    {
        return
        [
            new XmlImportMappingFieldViewModel("Artikelnummern", "(keine)", XmlImportMappingSettings.DefaultExcludedProductArticleNumbers),
            new XmlImportMappingFieldViewModel("Bezeichnungen", XmlImportMappingSettings.DefaultExcludedProductDescriptions, XmlImportMappingSettings.DefaultExcludedProductDescriptions),
            new XmlImportMappingFieldViewModel("Positionscodes", XmlImportMappingSettings.DefaultExcludedProductPositionCodes, XmlImportMappingSettings.DefaultExcludedProductPositionCodes)
        ];
    }

    private ObservableCollection<XmlImportMappingFieldViewModel> CreateXmlImportDeliveryTypeFields()
    {
        return
        [
            new XmlImportMappingFieldViewModel("Frei Bordsteinkante", XmlImportMappingSettings.DefaultDeliveryTypeFreiBordsteinkanteArticleNumbers, XmlImportMappingSettings.DefaultDeliveryTypeFreiBordsteinkanteArticleNumbers),
            new XmlImportMappingFieldViewModel("Mit Verteilung", XmlImportMappingSettings.DefaultDeliveryTypeMitVerteilungArticleNumbers, XmlImportMappingSettings.DefaultDeliveryTypeMitVerteilungArticleNumbers),
            new XmlImportMappingFieldViewModel("Mit Verteilung & Montage", XmlImportMappingSettings.DefaultDeliveryTypeMitVerteilungMontageArticleNumbers, XmlImportMappingSettings.DefaultDeliveryTypeMitVerteilungMontageArticleNumbers),
            new XmlImportMappingFieldViewModel("Spediteur", XmlImportMappingSettings.DefaultDeliveryTypeSpediteurArticleNumbers, XmlImportMappingSettings.DefaultDeliveryTypeSpediteurArticleNumbers),
            new XmlImportMappingFieldViewModel("Post", XmlImportMappingSettings.DefaultDeliveryTypePostArticleNumbers, XmlImportMappingSettings.DefaultDeliveryTypePostArticleNumbers),
            new XmlImportMappingFieldViewModel("Tresor-Bordstein", XmlImportMappingSettings.DefaultDeliveryTypeTresorBordsteinArticleNumbers, XmlImportMappingSettings.DefaultDeliveryTypeTresorBordsteinArticleNumbers),
            new XmlImportMappingFieldViewModel("Tresor-Verwendung", XmlImportMappingSettings.DefaultDeliveryTypeTresorVerwendungArticleNumbers, XmlImportMappingSettings.DefaultDeliveryTypeTresorVerwendungArticleNumbers),
            new XmlImportMappingFieldViewModel("Selbstabholung", XmlImportMappingSettings.DefaultDeliveryTypeSelbstabholungArticleNumbers, XmlImportMappingSettings.DefaultDeliveryTypeSelbstabholungArticleNumbers)
        ];
    }

    private void AttachXmlImportFieldHandlers(IEnumerable<XmlImportMappingFieldViewModel> fields)
    {
        foreach (var field in fields)
        {
            field.PropertyChanged += OnXmlImportFieldPropertyChanged;
        }
    }

    private void OnXmlImportFieldPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(XmlImportMappingFieldViewModel.XmlName))
        {
            return;
        }

        ClearXmlImportPreview(clearStatus: false);

        if (_suppressAutoSave || _autoSaveInProgress)
        {
            return;
        }

        ScheduleAutoSave();
    }

    private XmlImportMappingSettings BuildXmlImportMapping()
    {
        return new XmlImportMappingSettings
        {
            AddressRecordElement = XmlImportStructureFields[0].XmlName,
            OrderRecordElement = XmlImportStructureFields[1].XmlName,
            ProductRecordElement = XmlImportStructureFields[2].XmlName,
            OrderBillingAddressBlock = XmlImportAddressFields[0].XmlName,
            OrderDeliveryAddressBlock = XmlImportAddressFields[1].XmlName,
            OrderId = XmlImportOrderFields[0].XmlName,
            OrderNumber = XmlImportOrderFields[1].XmlName,
            OrderType = XmlImportOrderFields[2].XmlName,
            OrderDate = XmlImportOrderFields[3].XmlName,
            OrderAddressId = XmlImportOrderFields[4].XmlName,
            OrderDeliveryAddressId = XmlImportMappingSettings.DefaultOrderDeliveryAddressId,
            OrderAddressNumber = XmlImportOrderFields[5].XmlName,
            OrderDeliveryAddressNumber = XmlImportOrderFields[6].XmlName,
            OrderContactPerson = XmlImportOrderFields[7].XmlName,
            OrderDeliveryContactPerson = XmlImportOrderFields[8].XmlName,
            OrderDeliveryCondition = XmlImportOrderFields[9].XmlName,
            OrderDeliveryDate = XmlImportOrderFields[10].XmlName,
            OrderDeliveryCanOccurEarlier = XmlImportOrderFields[11].XmlName,
            OrderDeliveryTime = XmlImportOrderFields[12].XmlName,
            OrderPaymentTerms = XmlImportOrderFields[13].XmlName,
            OrderPrepaymentStatus = XmlImportOrderFields[14].XmlName,
            OrderArchived = XmlImportOrderFields[15].XmlName,
            OrderLocked = XmlImportOrderFields[16].XmlName,
            OrderNote = XmlImportOrderFields[17].XmlName,
            OrderDeliveryPeriod = XmlImportOrderFields[18].XmlName,
            ProductOrderId = XmlImportProductFields[0].XmlName,
            ProductArticleNumber = XmlImportProductFields[1].XmlName,
            ProductDescription = XmlImportProductFields[2].XmlName,
            ProductSupplier = XmlImportProductFields[3].XmlName,
            ProductQuantity = XmlImportProductFields[4].XmlName,
            ProductWeight = XmlImportProductFields[5].XmlName,
            ProductPositionCode = XmlImportProductFields[6].XmlName,
            ExcludedProductArticleNumbers = XmlImportProductExclusionFields[0].XmlName,
            ExcludedProductDescriptions = XmlImportProductExclusionFields[1].XmlName,
            ExcludedProductPositionCodes = XmlImportProductExclusionFields[2].XmlName,
            DeliveryTypeFreiBordsteinkanteArticleNumbers = XmlImportDeliveryTypeFields[0].XmlName,
            DeliveryTypeMitVerteilungArticleNumbers = XmlImportDeliveryTypeFields[1].XmlName,
            DeliveryTypeMitVerteilungMontageArticleNumbers = XmlImportDeliveryTypeFields[2].XmlName,
            DeliveryTypeSpediteurArticleNumbers = XmlImportDeliveryTypeFields[3].XmlName,
            DeliveryTypePostArticleNumbers = XmlImportDeliveryTypeFields[4].XmlName,
            DeliveryTypeTresorBordsteinArticleNumbers = XmlImportDeliveryTypeFields[5].XmlName,
            DeliveryTypeTresorVerwendungArticleNumbers = XmlImportDeliveryTypeFields[6].XmlName,
            DeliveryTypeSelbstabholungArticleNumbers = XmlImportDeliveryTypeFields[7].XmlName
        };
    }

    private void ApplyXmlImportMapping(XmlImportMappingSettings? mapping)
    {
        var effective = (mapping ?? XmlImportMappingSettings.CreateDefault()).WithDefaults();

        _suppressAutoSave = true;
        try
        {
            XmlImportStructureFields[0].XmlName = effective.AddressRecordElement;
            XmlImportStructureFields[1].XmlName = effective.OrderRecordElement;
            XmlImportStructureFields[2].XmlName = effective.ProductRecordElement;

            XmlImportAddressFields[0].XmlName = effective.OrderBillingAddressBlock;
            XmlImportAddressFields[1].XmlName = effective.OrderDeliveryAddressBlock;

            XmlImportOrderFields[0].XmlName = effective.OrderId;
            XmlImportOrderFields[1].XmlName = effective.OrderNumber;
            XmlImportOrderFields[2].XmlName = effective.OrderType;
            XmlImportOrderFields[3].XmlName = effective.OrderDate;
            XmlImportOrderFields[4].XmlName = effective.OrderAddressId;
            XmlImportOrderFields[5].XmlName = effective.OrderAddressNumber;
            XmlImportOrderFields[6].XmlName = effective.OrderDeliveryAddressNumber;
            XmlImportOrderFields[7].XmlName = effective.OrderContactPerson;
            XmlImportOrderFields[8].XmlName = effective.OrderDeliveryContactPerson;
            XmlImportOrderFields[9].XmlName = effective.OrderDeliveryCondition;
            XmlImportOrderFields[10].XmlName = effective.OrderDeliveryDate;
            XmlImportOrderFields[11].XmlName = effective.OrderDeliveryCanOccurEarlier;
            XmlImportOrderFields[12].XmlName = effective.OrderDeliveryTime;
            XmlImportOrderFields[13].XmlName = effective.OrderPaymentTerms;
            XmlImportOrderFields[14].XmlName = effective.OrderPrepaymentStatus;
            XmlImportOrderFields[15].XmlName = effective.OrderArchived;
            XmlImportOrderFields[16].XmlName = effective.OrderLocked;
            XmlImportOrderFields[17].XmlName = effective.OrderNote;
            XmlImportOrderFields[18].XmlName = effective.OrderDeliveryPeriod;

            XmlImportProductFields[0].XmlName = effective.ProductOrderId;
            XmlImportProductFields[1].XmlName = effective.ProductArticleNumber;
            XmlImportProductFields[2].XmlName = effective.ProductDescription;
            XmlImportProductFields[3].XmlName = effective.ProductSupplier;
            XmlImportProductFields[4].XmlName = effective.ProductQuantity;
            XmlImportProductFields[5].XmlName = effective.ProductWeight;
            XmlImportProductFields[6].XmlName = effective.ProductPositionCode;

            XmlImportProductExclusionFields[0].XmlName = effective.ExcludedProductArticleNumbers;
            XmlImportProductExclusionFields[1].XmlName = effective.ExcludedProductDescriptions;
            XmlImportProductExclusionFields[2].XmlName = effective.ExcludedProductPositionCodes;

            XmlImportDeliveryTypeFields[0].XmlName = effective.DeliveryTypeFreiBordsteinkanteArticleNumbers;
            XmlImportDeliveryTypeFields[1].XmlName = effective.DeliveryTypeMitVerteilungArticleNumbers;
            XmlImportDeliveryTypeFields[2].XmlName = effective.DeliveryTypeMitVerteilungMontageArticleNumbers;
            XmlImportDeliveryTypeFields[3].XmlName = effective.DeliveryTypeSpediteurArticleNumbers;
            XmlImportDeliveryTypeFields[4].XmlName = effective.DeliveryTypePostArticleNumbers;
            XmlImportDeliveryTypeFields[5].XmlName = effective.DeliveryTypeTresorBordsteinArticleNumbers;
            XmlImportDeliveryTypeFields[6].XmlName = effective.DeliveryTypeTresorVerwendungArticleNumbers;
            XmlImportDeliveryTypeFields[7].XmlName = effective.DeliveryTypeSelbstabholungArticleNumbers;
        }
        finally
        {
            _suppressAutoSave = false;
        }
    }

    private static string NormalizeTourDefaultStartTime(string? value)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (TimeOnly.TryParseExact(normalized, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        var parts = normalized.Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hour) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minute) &&
            hour is >= 0 and <= 23 &&
            minute is >= 0 and <= 59)
        {
            return $"{hour:00}:{minute:00}";
        }

        return AppSettings.DefaultTourStartTime;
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

    private static string TryFormatPublishedAt(string? publishedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(publishedAtUtc))
        {
            return "-";
        }

        return DateTime.TryParse(publishedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
            : publishedAtUtc;
    }

    private static string FormatOptionalDateTime(DateTime? value, string fallback)
    {
        return value.HasValue
            ? value.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss")
            : fallback;
    }

    private string ResolveBackupDirectory(string? configuredDirectory)
    {
        return string.IsNullOrWhiteSpace(configuredDirectory)
            ? GetDefaultBackupDirectory()
            : configuredDirectory.Trim();
    }

    private string GetDefaultBackupDirectory()
    {
        var normalizedDataRoot = Path.GetFullPath(_dataRoot);
        var applicationRoot = Directory.GetParent(normalizedDataRoot)?.FullName ?? normalizedDataRoot;
        return Path.Combine(applicationRoot, "backups");
    }

    private void BrowseBackupDirectory()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Backup-Verzeichnis auswählen",
            InitialDirectory = Directory.Exists(BackupDir) ? BackupDir : GetDefaultBackupDirectory(),
            Multiselect = false
        };

        if (dialog.ShowDialog() == true)
        {
            BackupDir = dialog.FolderName;
        }
    }

    private void UpdateBackupStatus(string? backupDir)
    {
        if (!string.IsNullOrWhiteSpace(backupDir) && Directory.Exists(backupDir))
        {
            var files = Directory.GetFiles(backupDir, "*.bak", SearchOption.TopDirectoryOnly)
                .Concat(Directory.GetFiles(backupDir, "*.zip", SearchOption.TopDirectoryOnly))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();

            AvailableBackupsCount = files.Count;
            if (files.FirstOrDefault() is { } latest)
            {
                LatestBackupFile = Path.GetFileName(latest);
                LatestBackupModifiedText = File.GetLastWriteTime(latest).ToString("dd.MM.yyyy HH:mm");
            }
            else
            {
                LatestBackupFile = "n/a";
                LatestBackupModifiedText = "n/a";
            }
            return;
        }

        AvailableBackupsCount = 0;
        LatestBackupFile = "n/a";
        LatestBackupModifiedText = "n/a";
    }

    private void BrowseXmlImportFile()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "XML-Dateien (*.xml)|*.xml|Alle Dateien (*.*)|*.*",
            Title = "XML-Importdatei auswählen",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
        {
            XmlImportFilePath = dialog.FileName;
            ImportStatusMessage = $"Ausgewählte XML-Datei: {XmlImportFilePath}";
            ImportOrdersCommand.RaiseCanExecuteChanged();
        }
    }

    private void RequestPinInfoCardZoomBehaviorStrengthSave()
    {
        if (_suppressAutoSave)
        {
            return;
        }

        _pinInfoCardZoomBehaviorSaveCts?.Cancel();
        _pinInfoCardZoomBehaviorSaveCts?.Dispose();
        _pinInfoCardZoomBehaviorSaveCts = new CancellationTokenSource();
        var token = _pinInfoCardZoomBehaviorSaveCts.Token;
        _ = SavePinInfoCardZoomBehaviorStrengthAsync(token);
    }

    private async Task SavePinInfoCardZoomBehaviorStrengthAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(150, cancellationToken);
            var settings = await _repository.LoadAsync(cancellationToken);
            var currentUserName = AppSettings.NormalizeUserName(LocalUserSessionService.CurrentUserName);
            var userPreference = settings.ResolveUserPreference(currentUserName);
            var clamped = Math.Clamp(_pinInfoCardZoomBehaviorStrength, 0.2d, 4.0d);
            if (Math.Abs(userPreference.PinInfoCardZoomBehaviorStrength - clamped) < 0.0001d)
            {
                return;
            }

            userPreference.PinInfoCardZoomBehaviorStrength = clamped;
            settings.SetUserPreference(currentUserName, userPreference);
            await _repository.SaveAsync(settings, cancellationToken);
            _dataSyncService?.PublishSettings(_instanceId);
        }
        catch (OperationCanceledException)
        {
            // Keep only the latest slider value.
        }
        catch
        {
            // Ignore transient write failures; normal save flow can still persist values.
        }
    }

    private DelegateCommand CreateColorPickerCommand(
        string title,
        string description,
        Func<string> getCurrentValue,
        string fallbackColor,
        Action<string> applyColor)
    {
        return new DelegateCommand(() =>
            OpenColorPicker(title, description, getCurrentValue(), fallbackColor, applyColor));
    }

    private void OpenColorPicker(
        string title,
        string description,
        string currentColor,
        string fallbackColor,
        Action<string> applyColor)
    {
        var dialog = new ColorPickerDialogWindow(
            title,
            description,
            currentColor,
            fallbackColor)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };

        if (dialog.ShowDialog() == true)
        {
            applyColor(dialog.SelectedColorHex);
        }
    }

    private bool SetColorProperty(
        ref string field,
        string? value,
        string fallback,
        [CallerMemberName] string? propertyName = null)
    {
        return SetProperty(ref field, NormalizeHexColor(value, fallback), propertyName);
    }

    private static string NormalizeHexColor(string? value, string fallback)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (normalized.Length == 7 &&
            normalized.StartsWith('#') &&
            normalized.Skip(1).All(Uri.IsHexDigit))
        {
            return normalized.ToUpperInvariant();
        }

        return fallback;
    }

    public sealed record StorageModeOption(AppStorageMode Value, string DisplayName);
    public sealed record TomTomTrafficSeverityOption(string Key, string DisplayName);

}

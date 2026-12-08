using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.ViewModels.Commands;
using Tourenplaner.CSharp.Application.Abstractions;
using Tourenplaner.CSharp.Application.Common;
using Tourenplaner.CSharp.Domain.Models;
using Tourenplaner.CSharp.Infrastructure.Repositories.Parity;

using Tourenplaner.CSharp.Application.Services;

namespace Tourenplaner.CSharp.App.ViewModels.Sections;

public sealed class KalenderSectionViewModel : SectionViewModelBase
{
    private static readonly CultureInfo UiCulture = new("de-CH");
    private static readonly string[] SupportedDateFormats = ["dd.MM.yyyy", "yyyy-MM-dd", "dd-MM-yyyy", "dd/MM/yyyy"];
    private const int PreviewWeekCount = 4;
    private const int PreviewNavigationMonths = 6;

    private readonly ITourRecordStore _repository;
    private readonly ITourRecordMutationStore? _tourMutationStore;
    private readonly IOrderRepository _orderRepository;
    private readonly ICalendarManualEntryStore _manualEntryRepository;
    private readonly IEmployeeDataStore _employeeRepository;
    private readonly IVehicleDataStore _vehicleRepository;
    private readonly ICalendarManualEntryMutationStore? _manualEntryMutationStore;
    private readonly IAppSettingsStore _settingsRepository;
    private readonly AppDataSyncService _dataSyncService;
    private readonly Func<int, Task>? _openTourAsync;
    private readonly Func<int, Task>? _editTourAsync;
    private readonly Func<int, Task>? _openTourOnMapAsync;
    private readonly Func<DateTime, Task>? _openDayInToursAsync;
    private readonly Func<string, Task>? _openOrderEditorAsync;
    private readonly List<TourRecord> _allTours = [];
    private readonly List<Order> _allOrders = [];
    private readonly List<CalendarManualEntry> _manualEntries = [];
    private readonly List<Employee> _employees = [];
    private readonly List<Vehicle> _vehicles = [];
    private readonly List<TrailerRecord> _trailers = [];
    private readonly List<CalendarDayItem> _interactiveDays = [];
    private readonly Guid _instanceId = Guid.NewGuid();

    private DateTime _rangeStartMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime _upcomingWeeksStartDate = GetStartOfWeek(DateTime.Today);
    private DateTime _upcomingWeeksMinStartDate = GetStartOfWeek(DateTime.Today.AddMonths(-PreviewNavigationMonths));
    private DateTime _upcomingWeeksMaxStartDate = GetStartOfWeek(DateTime.Today.AddMonths(PreviewNavigationMonths));
    private string _rangeTitleText = string.Empty;
    private string _statusText = "Kalender wird geladen...";
    private string _selectedDayHeadline = "Ausgewählter Tag";
    private string _calendarLoadWarningColor = AppSettings.DefaultCalendarLoadWarningColor;
    private string _calendarLoadCriticalColor = AppSettings.DefaultCalendarLoadCriticalColor;
    private int _calendarLoadWarningPeopleThreshold = 1;
    private int _calendarLoadCriticalPeopleThreshold = 2;
    private CalendarDayItem? _selectedDay;
    private CalendarTourItem? _selectedDayTour;
    private UpcomingDayCardItem? _selectedUpcomingDay;

    public KalenderSectionViewModel(
        ITourRecordStore tourRepository,
        IOrderRepository orderRepository,
        ICalendarManualEntryStore manualEntryRepository,
        IAppSettingsStore settingsRepository,
        IEmployeeDataStore employeeRepository,
        IVehicleDataStore vehicleRepository,
        Func<int, Task>? openTourAsync = null,
        Func<int, Task>? editTourAsync = null,
        Func<int, Task>? openTourOnMapAsync = null,
        Func<DateTime, Task>? openDayInToursAsync = null,
        Func<string, Task>? openOrderEditorAsync = null,
        AppDataSyncService? dataSyncService = null)
        : base("Kalender", "Übersicht aller geplanten Touren. Ein Doppelklick öffnet den Tag in den Liefertouren.")
    {
        _repository = tourRepository;
        _tourMutationStore = tourRepository as ITourRecordMutationStore;
        _orderRepository = orderRepository;
        _manualEntryRepository = manualEntryRepository;
        _employeeRepository = employeeRepository;
        _vehicleRepository = vehicleRepository;
        _manualEntryMutationStore = manualEntryRepository as ICalendarManualEntryMutationStore;
        _settingsRepository = settingsRepository;
        _dataSyncService = dataSyncService ?? new AppDataSyncService();
        _openTourAsync = openTourAsync;
        _editTourAsync = editTourAsync;
        _openTourOnMapAsync = openTourOnMapAsync;
        _openDayInToursAsync = openDayInToursAsync;
        _openOrderEditorAsync = openOrderEditorAsync;

        PreviousRangeCommand = new DelegateCommand(ShowPreviousRange);
        NextRangeCommand = new DelegateCommand(ShowNextRange);
        PreviousWeekRangeCommand = new DelegateCommand(ShowPreviousWeekRange, CanShowPreviousWeekRange);
        NextWeekRangeCommand = new DelegateCommand(ShowNextWeekRange, CanShowNextWeekRange);
        TodayCommand = new DelegateCommand(() =>
        {
            SetUpcomingWeekStart(DateTime.Today);
            SelectDayByDate(DateTime.Today);
        });
        RefreshCommand = new AsyncCommand(RefreshAsync);
        OpenSelectedTourCommand = new AsyncCommand(OpenSelectedTourAsync, () => SelectedDayTour is not null);
        DeleteSelectedTourCommand = new AsyncCommand(DeleteSelectedTourAsync, () => SelectedDayTour is not null);
        _dataSyncService.DataChanged += OnDataChanged;

        _ = RefreshAsync();
    }

    public ObservableCollection<CalendarMonthItem> VisibleMonths { get; } = [];

    public ObservableCollection<CalendarTourItem> SelectedDayTours { get; } = [];
    public ObservableCollection<CalendarManualEntryItem> SelectedDayManualEntries { get; } = [];

    public ObservableCollection<UpcomingDayCardItem> UpcomingDayCards { get; } = [];
    public ObservableCollection<CalendarWeekItem> UpcomingWeeks { get; } = [];
    public ObservableCollection<CalendarMonthOption> NavigationMonths { get; } = [];
    internal Func<CalendarResourceAbsence, ResourceUnavailabilityPeriod, Task<string?>>? SaveResourceAbsenceAsync { get; set; }

    public DateTime? NavigationMonth
    {
        get
        {
            var endOfWeek = _upcomingWeeksStartDate.AddDays(6);
            return new DateTime(endOfWeek.Year, endOfWeek.Month, 1);
        }
        set
        {
            if (value is DateTime month && month != NavigationMonth)
                SetUpcomingWeekStart(month);
        }
    }

    public ICommand PreviousRangeCommand { get; }

    public ICommand NextRangeCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand OpenSelectedTourCommand { get; }

    public ICommand DeleteSelectedTourCommand { get; }
    public ICommand PreviousWeekRangeCommand { get; }

    public ICommand NextWeekRangeCommand { get; }
    public ICommand TodayCommand { get; }

    public IReadOnlyList<string> ManualEntryColorOptions { get; } =
    [
        "#7DD3FC",
        "#1D4ED8",
        "#86EFAC",
        "#15803D",
        "#DC2626",
        "#F97316",
        "#FACC15",
        "#6B7280"
    ];

    public string DefaultManualEntryColor => ManualEntryColorOptions[0];

    public string RangeTitleText
    {
        get => _rangeTitleText;
        private set => SetProperty(ref _rangeTitleText, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string SelectedDayHeadline
    {
        get => _selectedDayHeadline;
        private set => SetProperty(ref _selectedDayHeadline, value);
    }

    public CalendarDayItem? SelectedDay
    {
        get => _selectedDay;
        set
        {
            if (!SetProperty(ref _selectedDay, value))
            {
                return;
            }

            UpdateDaySelectionFlags();
            LoadSelectedDayTours();
            SyncSelectedUpcomingCardFromSelectedDay();
            RaiseCommandStates();
        }
    }

    public CalendarTourItem? SelectedDayTour
    {
        get => _selectedDayTour;
        set
        {
            if (SetProperty(ref _selectedDayTour, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public UpcomingDayCardItem? SelectedUpcomingDay
    {
        get => _selectedUpcomingDay;
        set
        {
            if (!SetProperty(ref _selectedUpcomingDay, value))
            {
                return;
            }

            if (value is null)
            {
                return;
            }

            SelectDayByDate(value.Date);
        }
    }

    public async Task RefreshAsync()
    {
        var settingsTask = _settingsRepository.LoadAsync();
        var toursTask = _repository.LoadAsync();
        var ordersTask = _orderRepository.GetAllAsync();
        var manualEntriesTask = _manualEntryRepository.LoadAsync();
        var employeesTask = _employeeRepository.LoadAsync();
        var vehiclesTask = _vehicleRepository.LoadAsync();
        await Task.WhenAll(settingsTask, toursTask, ordersTask, manualEntriesTask, employeesTask, vehiclesTask);

        var settings = await settingsTask;
        var userPreference = settings.ResolveUserPreference(LocalUserSessionService.CurrentUserName);
        _calendarLoadWarningColor = NormalizeHexColor(userPreference.CalendarLoadWarningColor, AppSettings.DefaultCalendarLoadWarningColor);
        _calendarLoadCriticalColor = NormalizeHexColor(userPreference.CalendarLoadCriticalColor, AppSettings.DefaultCalendarLoadCriticalColor);
        _calendarLoadWarningPeopleThreshold = userPreference.CalendarLoadWarningPeopleThreshold < 1 ? 1 : userPreference.CalendarLoadWarningPeopleThreshold;
        _calendarLoadCriticalPeopleThreshold = userPreference.CalendarLoadCriticalPeopleThreshold < _calendarLoadWarningPeopleThreshold
            ? _calendarLoadWarningPeopleThreshold
            : userPreference.CalendarLoadCriticalPeopleThreshold;

        _allTours.Clear();
        _allTours.AddRange(await toursTask);
        _allOrders.Clear();
        _allOrders.AddRange(await ordersTask);
        _manualEntries.Clear();
        _manualEntries.AddRange(await manualEntriesTask);
        _employees.Clear();
        _employees.AddRange(await employeesTask);
        var fleet = await vehiclesTask;
        _vehicles.Clear();
        _vehicles.AddRange(fleet.Vehicles);
        _trailers.Clear();
        _trailers.AddRange(fleet.Trailers);
        _upcomingWeeksMinStartDate = GetStartOfWeek(DateTime.Today.AddMonths(-PreviewNavigationMonths));
        _upcomingWeeksMaxStartDate = GetStartOfWeek(DateTime.Today.AddMonths(PreviewNavigationMonths));
        _upcomingWeeksStartDate = ClampUpcomingWeekStart(_upcomingWeeksStartDate);
        BuildCalendarRange(preserveSelectionDate: SelectedDay?.Date ?? DateTime.Today);
        RaiseWeekRangeCommandStates();
    }

    public void HandleDayDoubleClick()
    {
        if (CanOpenSelectedDayInTours())
        {
            _ = OpenSelectedDayInToursAsync();
        }
    }

    public async Task<ManualEntrySaveResult> SaveManualEntryAsync(
        DateTime date,
        string? time,
        string? title,
        string? description,
        string? colorHex,
        bool showInMapTab = false,
        string? endTime = null)
    {
        var validation = ValidateManualEntryInput(time, endTime, title);
        if (!validation.Success)
        {
            return ManualEntrySaveResult.Fail(validation.Message);
        }

        var entry = new CalendarManualEntry
        {
            Id = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Time = validation.NormalizedTime,
            EndTime = (endTime ?? string.Empty).Trim(),
            Title = validation.NormalizedTitle,
            Description = (description ?? string.Empty).Trim(),
            ColorHex = NormalizeHexColor(colorHex, DefaultManualEntryColor),
            ShowInMapTab = showInMapTab
        };

        _manualEntries.Add(entry);
        if (_manualEntryMutationStore is not null) await _manualEntryMutationStore.UpsertAsync(entry);
        else await _manualEntryRepository.SaveAsync(_manualEntries);
        _dataSyncService.PublishCalendarEntries(_instanceId, null, entry.Id);

        BuildCalendarRange(date);
        SelectDayByDate(date);

        return ManualEntrySaveResult.Ok();
    }

    public async Task<ManualEntrySaveResult> UpdateManualEntryAsync(
        string? entryId,
        DateTime date,
        string? time,
        string? title,
        string? description,
        string? colorHex,
        bool showInMapTab = false,
        string? endTime = null)
    {
        var normalizedId = (entryId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedId))
        {
            return ManualEntrySaveResult.Fail("Manueller Eintrag konnte nicht gefunden werden.");
        }

        var existing = _manualEntries.FirstOrDefault(x => string.Equals(x.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            return ManualEntrySaveResult.Fail("Manueller Eintrag konnte nicht gefunden werden.");
        }

        var validation = ValidateManualEntryInput(time, endTime, title);
        if (!validation.Success)
        {
            return ManualEntrySaveResult.Fail(validation.Message);
        }

        existing.Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        existing.Time = validation.NormalizedTime;
        existing.EndTime = (endTime ?? string.Empty).Trim();
        existing.Title = validation.NormalizedTitle;
        existing.Description = (description ?? string.Empty).Trim();
        existing.ColorHex = NormalizeHexColor(colorHex, DefaultManualEntryColor);
        existing.ShowInMapTab = showInMapTab;

        if (_manualEntryMutationStore is not null) await _manualEntryMutationStore.UpsertAsync(existing);
        else await _manualEntryRepository.SaveAsync(_manualEntries);
        _dataSyncService.PublishCalendarEntries(_instanceId, existing.Id, existing.Id);

        BuildCalendarRange(date);
        SelectDayByDate(date);

        return ManualEntrySaveResult.Ok();
    }

    public async Task<ManualEntrySaveResult> DeleteManualEntryAsync(string? entryId)
    {
        var normalizedId = (entryId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedId))
        {
            return ManualEntrySaveResult.Fail("Manueller Eintrag konnte nicht gefunden werden.");
        }

        var (lease, conflict) = await LockManualEntryAsync(normalizedId);
        using var deleteLease = lease;
        if (conflict is not null) return ManualEntrySaveResult.Fail(conflict);

        await ReloadManualEntryForEditAsync(normalizedId);
        var removed = _manualEntries.RemoveAll(x => string.Equals(x.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return ManualEntrySaveResult.Fail("Manueller Eintrag konnte nicht gefunden werden.");
        }

        if (_manualEntryMutationStore is not null) await _manualEntryMutationStore.DeleteAsync(normalizedId);
        else await _manualEntryRepository.SaveAsync(_manualEntries);
        _dataSyncService.PublishCalendarEntries(_instanceId, normalizedId, null);

        var focusDate = SelectedDay?.Date ?? DateTime.Today;
        BuildCalendarRange(focusDate);
        SelectDayByDate(focusDate);

        return ManualEntrySaveResult.Ok();
    }

    internal async Task<(CollaborationResourceLease? Lease, string? Conflict)> LockManualEntryAsync(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return (null, null);
        var (lease, result) = await CollaborationSessionService.TryAcquireResourceAsync("calendar-entry", id);
        return (lease, result.Acquired ? null : $"Der Kalendereintrag wird bereits bearbeitet ({result.LockedByUserName}).");
    }

    internal async Task<CalendarManualEntryEditItem?> ReloadManualEntryForEditAsync(string id)
    {
        var entries = await _manualEntryRepository.LoadAsync();
        _manualEntries.Clear();
        _manualEntries.AddRange(entries);
        var entry = entries.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        return entry is not null && ParseManualEntryDate(entry.Date) is { } date
            ? GetManualEntriesForDate(date).FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    public IReadOnlyList<CalendarManualEntryEditItem> GetManualEntriesForDate(DateTime date)
    {
        return _manualEntries
            .Where(x => ParseManualEntryDate(x.Date)?.Date == date.Date)
            .Select(x =>
            {
                TryNormalizeManualTime(x.Time, out var normalizedTime);
                return new
                {
                    Entry = x,
                    Time = normalizedTime
                };
            })
            .OrderBy(x => ParseStartTimeMinutes(string.IsNullOrEmpty(x.Time) ? x.Entry.EndTime : x.Time))
            .ThenBy(x => x.Entry.Title, StringComparer.OrdinalIgnoreCase)
            .Select(x => new CalendarManualEntryEditItem
            {
                Id = (x.Entry.Id ?? string.Empty).Trim(),
                Date = ParseManualEntryDate(x.Entry.Date) ?? date.Date,
                Time = x.Time,
                EndTime = (x.Entry.EndTime ?? string.Empty).Trim(),
                Title = (x.Entry.Title ?? string.Empty).Trim(),
                Description = (x.Entry.Description ?? string.Empty).Trim(),
                ColorHex = NormalizeHexColor(x.Entry.ColorHex, DefaultManualEntryColor),
                ShowInMapTab = x.Entry.ShowInMapTab
            })
            .ToList();
    }

    private void ShowPreviousRange()
    {
        _rangeStartMonth = _rangeStartMonth.AddMonths(-1);
        BuildCalendarRange(preserveSelectionDate: SelectedDay?.Date ?? _rangeStartMonth);
    }

    private void ShowNextRange()
    {
        _rangeStartMonth = _rangeStartMonth.AddMonths(1);
        BuildCalendarRange(preserveSelectionDate: SelectedDay?.Date ?? _rangeStartMonth);
    }

    private bool CanShowPreviousWeekRange() => _upcomingWeeksStartDate > _upcomingWeeksMinStartDate;

    private bool CanShowNextWeekRange() => _upcomingWeeksStartDate < _upcomingWeeksMaxStartDate;

    private void ShowPreviousWeekRange() => SetUpcomingWeekStart(_upcomingWeeksStartDate.AddDays(-7));

    private void ShowNextWeekRange() => SetUpcomingWeekStart(_upcomingWeeksStartDate.AddDays(7));

    private void SetUpcomingWeekStart(DateTime date)
    {
        var next = ClampUpcomingWeekStart(date);
        if (next == _upcomingWeeksStartDate)
        {
            return;
        }

        _upcomingWeeksStartDate = next;
        BuildUpcomingCards();
        SyncSelectedUpcomingCardFromSelectedDay();
        RaiseWeekRangeCommandStates();
    }

    private void BuildCalendarRange(DateTime? preserveSelectionDate)
    {
        VisibleMonths.Clear();
        _interactiveDays.Clear();

        var firstMonth = new DateTime(_rangeStartMonth.Year, _rangeStartMonth.Month, 1);
        var secondMonth = firstMonth.AddMonths(1);

        VisibleMonths.Add(BuildMonth(firstMonth));
        VisibleMonths.Add(BuildMonth(secondMonth));

        RangeTitleText = $"{firstMonth.ToString("MMMM yyyy", UiCulture)}  |  {secondMonth.ToString("MMMM yyyy", UiCulture)}";

        BuildUpcomingCards();

        if (preserveSelectionDate is DateTime date)
        {
            SelectDayByDate(date);
        }

        if (SelectedDay is null)
        {
            SelectDayByDate(DateTime.Today);
        }

        if (SelectedDay is null)
        {
            SelectedDay = _interactiveDays.FirstOrDefault();
        }

        UpdateStatusText();
    }

    private CalendarMonthItem BuildMonth(DateTime monthStart)
    {
        var monthItem = new CalendarMonthItem
        {
            MonthTitle = monthStart.ToString("MMMM yyyy", UiCulture)
        };

        var firstDay = monthStart;
        var lastDay = monthStart.AddMonths(1).AddDays(-1);
        var leadingPlaceholderCount = ((int)firstDay.DayOfWeek + 6) % 7;

        for (var i = 0; i < leadingPlaceholderCount; i++)
        {
            monthItem.DayCells.Add(new CalendarDayItem
            {
                IsPlaceholder = true,
                DayLabel = string.Empty,
                TourCount = 0
            });
        }

        var dayLoadByDate = BuildDayLoadByDate();

        for (var day = 1; day <= lastDay.Day; day++)
        {
            var date = new DateTime(monthStart.Year, monthStart.Month, day).Date;
            if (!dayLoadByDate.TryGetValue(date, out var dayLoad))
            {
                dayLoad = new CalendarDayLoad(0, 0);
            }

            var agendaEntries = BuildAgendaEntriesForDate(date);
            var item = new CalendarDayItem
            {
                IsPlaceholder = false,
                Date = date,
                DayLabel = day.ToString(UiCulture),
                TourCount = dayLoad.TourCount,
                ManualEntryCount = agendaEntries.Count(x => x.IsManual),
                EntryCount = agendaEntries.Count,
                AssignedPeopleCount = dayLoad.AssignedPeopleCount,
                IsToday = date == DateTime.Today,
                PreviewEntries = agendaEntries
                    .Take(3)
                    .Select(x => new CalendarDayPreviewEntry
                    {
                        TimeText = x.TimeText,
                        Title = x.Title,
                        KindLabel = x.IsManual ? "Manuell" : "Tour",
                        AccentColor = x.ColorHex
                    })
                    .ToList(),
                TooltipEntries = agendaEntries
                    .Select(x => new CalendarDayTooltipEntry
                    {
                        TimeText = x.TimeText,
                        Title = x.Title,
                        Description = x.Description,
                        KindLabel = x.IsManual ? "Manuell" : "Tour",
                        AccentColor = x.ColorHex
                    })
                    .ToList(),
                MoreEntryCount = Math.Max(0, agendaEntries.Count - 3)
            };

            ApplyDayLoadAppearance(item, dayLoad.AssignedPeopleCount);

            monthItem.DayCells.Add(item);
            _interactiveDays.Add(item);
        }

        return monthItem;
    }

    private void BuildUpcomingCards()
    {
        var firstWeekEnd = _upcomingWeeksMinStartDate.AddDays(6);
        var firstMonth = new DateTime(firstWeekEnd.Year, firstWeekEnd.Month, 1);
        var lastWeekEnd = _upcomingWeeksMaxStartDate.AddDays(6);
        var lastMonth = new DateTime(lastWeekEnd.Year, lastWeekEnd.Month, 1);
        if (NavigationMonths.Count == 0 || NavigationMonths[0].Start != firstMonth || NavigationMonths[^1].Start != lastMonth)
        {
            NavigationMonths.Clear();
            for (var month = firstMonth; month <= lastMonth; month = month.AddMonths(1))
                NavigationMonths.Add(new CalendarMonthOption(month, month.ToString("MMMM yyyy", UiCulture)));
        }
        OnPropertyChanged(nameof(NavigationMonth));
        UpcomingDayCards.Clear();
        UpcomingWeeks.Clear();

        var previewStartDate = _upcomingWeeksStartDate.Date;

        CalendarWeekItem? currentWeek = null;
        for (var i = 0; i < PreviewWeekCount * 7; i++)
        {
            var date = previewStartDate.AddDays(i).Date;
            var toursForDay = _allTours
                .Where(t => ParseTourDate(t.Date)?.Date == date)
                .ToList();
            var dayEntries = BuildAgendaEntriesForDate(date);
            var assignedPeopleCount = toursForDay.Sum(GetAssignedPeopleCount);
            var weekdayShort = UiCulture.DateTimeFormat.GetAbbreviatedDayName(date.DayOfWeek).TrimEnd('.');

            var card = new UpcomingDayCardItem
            {
                Date = date,
                DateText = $"{weekdayShort} {date:dd.MM.}",
                AgendaEntries = dayEntries,
                TourCountText = $"{dayEntries.Count} Eintrag/Einträge",
                SummaryText = dayEntries.Count == 0
                    ? string.Empty
                    : string.Join(Environment.NewLine, dayEntries.Select(x => x.CompactText)),
                SummaryLines = dayEntries.Select(x => new UpcomingDaySummaryLine
                {
                    Text = x.CompactText,
                    ShowManualDot = x.IsManual,
                    DotColor = x.ColorHex
                }).ToList(),
                IsToday = date == DateTime.Today,
                IsPast = date < DateTime.Today
            };
            ApplyDayLoadAppearance(card, assignedPeopleCount);
            UpcomingDayCards.Add(card);

            if (i % 7 == 0)
            {
                currentWeek = new CalendarWeekItem(date);
                UpcomingWeeks.Add(currentWeek);
            }

            currentWeek!.Days.Add(card);
        }
    }

    private DateTime ClampUpcomingWeekStart(DateTime value)
    {
        var normalized = GetStartOfWeek(value);
        if (normalized < _upcomingWeeksMinStartDate)
        {
            return _upcomingWeeksMinStartDate;
        }

        if (normalized > _upcomingWeeksMaxStartDate)
        {
            return _upcomingWeeksMaxStartDate;
        }

        return normalized;
    }

    private void RaiseWeekRangeCommandStates()
    {
        if (PreviousWeekRangeCommand is DelegateCommand previous)
        {
            previous.RaiseCanExecuteChanged();
        }

        if (NextWeekRangeCommand is DelegateCommand next)
        {
            next.RaiseCanExecuteChanged();
        }
    }

    private void LoadSelectedDayTours()
    {
        SelectedDayTours.Clear();
        SelectedDayManualEntries.Clear();

        if (SelectedDay?.Date is not DateTime selectedDate)
        {
            SelectedDayHeadline = "Ausgewählter Tag";
            StatusText = "Kein Kalendertag ausgewählt.";
            SelectedDayTour = null;
            return;
        }

        var dayTours = _allTours
            .Where(t => ParseTourDate(t.Date)?.Date == selectedDate)
            .OrderBy(t => ParseStartTimeMinutes(t.StartTime))
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var tour in dayTours)
        {
            SelectedDayTours.Add(new CalendarTourItem
            {
                TourId = tour.Id,
                DateText = selectedDate.ToString("dd.MM.yyyy", UiCulture),
                Name = tour.Name,
                StartTime = NormalizeStartTime(tour.StartTime),
                StopCount = tour.Stops.Count(IsCalendarStop),
                Summary = BuildTourSummary(tour, includeName: false)
            });
        }

        var dayManualEntries = _manualEntries
            .Where(x => ParseManualEntryDate(x.Date)?.Date == selectedDate)
            .Select(x =>
            {
                TryNormalizeManualTime(x.Time, out var normalizedTime);
                return new
                {
                    Entry = x,
                    Time = normalizedTime
                };
            })
            .OrderBy(x => ParseStartTimeMinutes(string.IsNullOrEmpty(x.Time) ? x.Entry.EndTime : x.Time))
            .ThenBy(x => x.Entry.Title, StringComparer.OrdinalIgnoreCase)
            .Select(x => new CalendarManualEntryItem
            {
                EntryId = x.Entry.Id,
                TimeText = CalendarManualEntry.FormatTimeRange(x.Time, x.Entry.EndTime),
                HasTime = !string.IsNullOrEmpty(x.Time) || !string.IsNullOrWhiteSpace(x.Entry.EndTime),
                Title = x.Entry.Title,
                Description = x.Entry.Description,
                ColorHex = NormalizeHexColor(x.Entry.ColorHex, "#7DD3FC")
            })
            .ToList();

        foreach (var manualEntry in dayManualEntries)
        {
            SelectedDayManualEntries.Add(manualEntry);
        }

        SelectedDayTour = SelectedDayTours.FirstOrDefault();
        SelectedDayHeadline = $"Einträge am {selectedDate.ToString("dddd, dd.MM.yyyy", UiCulture)}";

        if (SelectedDayTours.Count == 0 && SelectedDayManualEntries.Count == 0)
        {
            StatusText = $"{selectedDate:dd.MM.yyyy}: kein Eintrag.";
        }
        else
        {
            StatusText = $"{selectedDate:dd.MM.yyyy}: {SelectedDayTours.Count} Tour(en), {SelectedDayManualEntries.Count} manueller Eintrag/Einträge.";
        }
    }

    private async Task OpenSelectedDayInToursAsync()
    {
        if (SelectedDay?.Date is not DateTime selectedDate || _openDayInToursAsync is null)
        {
            return;
        }

        await _openDayInToursAsync(selectedDate);
    }

    public async Task OpenOrderEditorAsync(string? orderId)
    {
        var normalized = (orderId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalized) || _openOrderEditorAsync is null)
        {
            return;
        }

        await _openOrderEditorAsync(normalized);
    }

    public async Task OpenSelectedTourForEditAsync()
    {
        if (SelectedDayTour is null || _editTourAsync is null)
        {
            return;
        }

        await _editTourAsync(SelectedDayTour.TourId);
    }

    private async Task OpenSelectedTourAsync()
    {
        if (SelectedDayTour is null || _openTourAsync is null)
        {
            return;
        }

        await _openTourAsync(SelectedDayTour.TourId);
    }

    public async Task OpenTourOnMapAsync(int tourId)
    {
        if (_openTourOnMapAsync is null || tourId <= 0)
        {
            return;
        }

        await _openTourOnMapAsync(tourId);
    }

    public bool NavigateSelectedDay(int deltaDays)
    {
        if (SelectedDay?.Date is not DateTime selectedDate)
        {
            return false;
        }

        var target = selectedDate.AddDays(deltaDays).Date;
        var rangeStart = new DateTime(_rangeStartMonth.Year, _rangeStartMonth.Month, 1);
        var rangeEnd = rangeStart.AddMonths(2).AddDays(-1);
        if (target < rangeStart || target > rangeEnd)
        {
            _rangeStartMonth = new DateTime(target.Year, target.Month, 1);
            BuildCalendarRange(target);
            return true;
        }

        SelectDayByDate(target);
        return SelectedDay?.Date == target;
    }

    private async Task DeleteSelectedTourAsync()
    {
        if (SelectedDayTour is null)
        {
            return;
        }

        var toRemove = _allTours.FirstOrDefault(t => t.Id == SelectedDayTour.TourId);
        if (toRemove is null)
        {
            return;
        }

        var tourLabel = string.IsNullOrWhiteSpace(toRemove.Name)
            ? $"Tour {toRemove.Id.ToString(CultureInfo.InvariantCulture)}"
            : toRemove.Name.Trim();
        var confirmDelete = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            $"Soll {tourLabel} wirklich gelöscht werden?",
            "Tour löschen",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirmDelete != System.Windows.MessageBoxResult.Yes)
        {
            return;
        }

        _allTours.Remove(toRemove);
        if (_tourMutationStore is not null) await _tourMutationStore.DeleteAsync(toRemove.Id, toRemove.ConcurrencyToken);
        else await _repository.SaveAsync(_allTours);
        await ClearAssignedTourReferencesAsync(toRemove.Id);
        _dataSyncService.PublishTours(_instanceId, toRemove.Id.ToString(CultureInfo.InvariantCulture), null);
        _dataSyncService.PublishOrders(_instanceId);

        var keepDate = SelectedDay?.Date ?? DateTime.Today;
        BuildCalendarRange(keepDate);
    }

    private void SelectDayByDate(DateTime date)
    {
        var match = _interactiveDays.FirstOrDefault(day => day.Date == date.Date);
        if (match is not null)
        {
            SelectedDay = match;
            return;
        }

        var rangeStart = new DateTime(_rangeStartMonth.Year, _rangeStartMonth.Month, 1);
        var rangeEnd = rangeStart.AddMonths(2).AddDays(-1);
        if (date.Date < rangeStart || date.Date > rangeEnd)
        {
            _rangeStartMonth = new DateTime(date.Year, date.Month, 1);
            BuildCalendarRange(date);
        }
    }

    private void UpdateDaySelectionFlags()
    {
        foreach (var day in _interactiveDays)
        {
            day.IsSelected = SelectedDay?.Date == day.Date;
        }
    }

    private void SyncSelectedUpcomingCardFromSelectedDay()
    {
        if (SelectedDay?.Date is not DateTime selectedDate)
        {
            return;
        }

        foreach (var card in UpcomingDayCards)
        {
            card.IsSelected = card.Date == selectedDate;
        }

        var match = UpcomingDayCards.FirstOrDefault(card => card.Date == selectedDate);
        if (!ReferenceEquals(_selectedUpcomingDay, match))
        {
            _selectedUpcomingDay = match;
            OnPropertyChanged(nameof(SelectedUpcomingDay));
        }
    }

    private static int ParseStartTimeMinutes(string? raw)
    {
        var value = NormalizeStartTime(raw);
        return TimeSpan.TryParseExact(value, "hh\\:mm", CultureInfo.InvariantCulture, out var parsed)
            ? (int)parsed.TotalMinutes
            : int.MaxValue;
    }

    private static string NormalizeStartTime(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed.ToString("hh\\:mm", CultureInfo.InvariantCulture);
        }

        return string.IsNullOrWhiteSpace(text) ? "--:--" : text;
    }

    private static bool TryNormalizeManualTime(string? raw, out string normalized)
    {
        normalized = string.Empty;
        var text = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var parsed))
        {
            normalized = parsed.ToString("hh\\:mm", CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }

    internal static string? GetManualEntryTimeError(string? time, string? endTime)
    {
        var start = (time ?? string.Empty).Trim();
        var end = (endTime ?? string.Empty).Trim();
        var hasStart = TimeOnly.TryParseExact(start, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startTime);
        var hasEnd = TimeOnly.TryParseExact(end, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedEndTime);
        if ((!hasStart && start.Length > 0) || (!hasEnd && end.Length > 0))
            return "Bitte die Uhrzeiten im Format HH:mm eingeben (z. B. 08:30).";
        if (hasStart && hasEnd && parsedEndTime < startTime)
            return "Die Bis-Zeit darf nicht vor der Von-Zeit liegen.";
        return null;
    }

    private static ManualEntryValidationResult ValidateManualEntryInput(string? time, string? endTime, string? title)
    {
        var normalizedTitle = (title ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedTitle))
        {
            return ManualEntryValidationResult.Fail("Bitte einen Titel für den manuellen Eintrag eingeben.");
        }

        if (GetManualEntryTimeError(time, endTime) is { } timeError)
        {
            return ManualEntryValidationResult.Fail(timeError);
        }

        return ManualEntryValidationResult.Ok(normalizedTitle, (time ?? string.Empty).Trim());
    }

    private List<CalendarAgendaEntry> BuildAgendaEntriesForDate(DateTime date)
    {
        var entries = new List<CalendarAgendaEntry>();
        foreach (var tour in _allTours
                     .Where(t => ParseTourDate(t.Date)?.Date == date.Date)
                     .OrderBy(t => ParseStartTimeMinutes(t.StartTime))
                     .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            var startTime = NormalizeStartTime(tour.StartTime);
            var title = string.IsNullOrWhiteSpace(tour.Name)
                ? $"Tour {tour.Id.ToString(CultureInfo.InvariantCulture)}"
                : $"Tour {tour.Name.Trim()}";
            var stopCount = tour.Stops.Count(IsCalendarStop);
            var peopleCount = GetAssignedPeopleCount(tour);
            entries.Add(new CalendarAgendaEntry
            {
                TourId = tour.Id,
                StopCount = stopCount,
                IsFull = tour.IsFull,
                IsFixed = tour.IsManuallyFixed,
                IsManual = false,
                TimeText = startTime,
                Title = title,
                Description = $"{stopCount} Stopps · {peopleCount} zugewiesen",
                ColorHex = "#475569",
                SortTimeMinutes = ParseStartTimeMinutes(startTime)
            });
        }

        foreach (var manualEntry in _manualEntries
                     .Where(x => ParseManualEntryDate(x.Date)?.Date == date.Date))
        {
            TryNormalizeManualTime(manualEntry.Time, out var normalizedTime);
            var timeText = CalendarManualEntry.FormatTimeRange(normalizedTime, manualEntry.EndTime);
            entries.Add(new CalendarAgendaEntry
            {
                IsManual = true,
                ManualEntryId = manualEntry.Id,
                TimeText = timeText,
                Title = string.IsNullOrWhiteSpace(manualEntry.Title) ? "(Ohne Titel)" : manualEntry.Title.Trim(),
                Description = (manualEntry.Description ?? string.Empty).Trim(),
                ColorHex = NormalizeHexColor(manualEntry.ColorHex, "#7DD3FC"),
                SortTimeMinutes = ParseStartTimeMinutes(string.IsNullOrEmpty(normalizedTime) ? manualEntry.EndTime : normalizedTime)
            });
        }

        foreach (var employee in _employees.Where(x => !x.IsDeleted))
        {
            AddUnavailabilityEntries(entries, employee.UnavailabilityPeriods, date, $"Abwesend: {employee.DisplayName}", "#DC2626", employee.Id, CalendarResourceKind.Employee);
        }
        foreach (var vehicle in _vehicles.Where(x => !x.IsDeleted))
        {
            AddUnavailabilityEntries(entries, vehicle.UnavailabilityPeriods, date, $"Ausfall: {vehicle.Name}", "#F97316", vehicle.Id, CalendarResourceKind.Vehicle);
        }
        foreach (var trailer in _trailers.Where(x => !x.IsDeleted))
        {
            AddUnavailabilityEntries(entries, trailer.UnavailabilityPeriods, date, $"Ausfall: {trailer.Name}", "#F97316", trailer.Id, CalendarResourceKind.Trailer);
        }

        return entries
            .OrderBy(x => x.SortTimeMinutes)
            .ThenBy(x => x.IsManual)
            .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void AddUnavailabilityEntries(
        ICollection<CalendarAgendaEntry> entries,
        IEnumerable<ResourceUnavailabilityPeriod>? periods,
        DateTime date,
        string title,
        string color,
        string resourceId,
        CalendarResourceKind kind)
    {
        var day = DateOnly.FromDateTime(date);
        foreach (var period in periods ?? [])
        {
            var start = ResourceAvailabilityService.ParseDate(period.StartDate);
            var end = ResourceAvailabilityService.ParseDate(period.EndDate);
            if (!start.HasValue || !end.HasValue || day < start.Value || day > end.Value) continue;
            var startTime = day == start.Value ? (period.StartTime ?? string.Empty).Trim() : string.Empty;
            var endTime = day == end.Value ? (period.EndTime ?? string.Empty).Trim() : string.Empty;
            var timeText = CalendarManualEntry.FormatTimeRange(startTime, endTime);
            entries.Add(new CalendarAgendaEntry
            {
                ResourceAbsence = new CalendarResourceAbsence(kind, resourceId, period),
                IsManual = false,
                TimeText = timeText.Length == 0 ? "ganztägig" : timeText,
                Title = title,
                Description = (period.Note ?? string.Empty).Trim(),
                ColorHex = color,
                SortTimeMinutes = startTime.Length == 0 ? 0 : ParseStartTimeMinutes(startTime)
            });
        }
    }

    private static string BuildTourSummary(TourRecord tour, bool includeName)
    {
        var stopCount = tour.Stops.Count(IsCalendarStop);
        var lead = includeName
            ? $"{NormalizeStartTime(tour.StartTime)} {tour.Name}".Trim()
            : $"{NormalizeStartTime(tour.StartTime)}";
        return $"{lead} ({stopCount} Stopps)";
    }

    private static bool IsCalendarStop(TourStopRecord stop)
    {
        return !TourStopIdentity.IsCompanyStop(stop) && !TourStopIdentity.IsPauseStop(stop);
    }

    private Dictionary<DateTime, CalendarDayLoad> BuildDayLoadByDate()
    {
        return _allTours
            .Select(t => new { Tour = t, Date = ParseTourDate(t.Date) })
            .Where(x => x.Date is not null)
            .GroupBy(x => x.Date!.Value.Date)
            .ToDictionary(
                g => g.Key,
                g => new CalendarDayLoad(
                    g.Count(),
                    g.Sum(x => GetAssignedPeopleCount(x.Tour))));
    }

    private void ApplyDayLoadAppearance(CalendarLoadItem item, int assignedPeopleCount)
    {
        item.LoadBackground = "#FFFFFF";
        item.LoadBorderBrush = "#D8DEE7";
        item.LoadForeground = "#0F172A";
        item.LoadAccent = "Transparent";

        if (assignedPeopleCount >= _calendarLoadCriticalPeopleThreshold)
        {
            item.LoadBackground = _calendarLoadCriticalColor;
            item.LoadBorderBrush = _calendarLoadCriticalColor;
            item.LoadForeground = "#FFFFFF";
            item.LoadAccent = _calendarLoadCriticalColor;
            return;
        }

        if (assignedPeopleCount >= _calendarLoadWarningPeopleThreshold)
        {
            item.LoadBackground = _calendarLoadWarningColor;
            item.LoadBorderBrush = _calendarLoadWarningColor;
            item.LoadForeground = "#FFFFFF";
            item.LoadAccent = _calendarLoadWarningColor;
        }
    }

    private bool CanOpenSelectedDayInTours()
    {
        return SelectedDay?.Date is not null && _openDayInToursAsync is not null;
    }

    private void UpdateStatusText()
    {
        var rangeStart = new DateTime(_rangeStartMonth.Year, _rangeStartMonth.Month, 1);
        var rangeEnd = rangeStart.AddMonths(2).AddDays(-1);

        var toursInRange = _allTours.Count(t =>
        {
            var date = ParseTourDate(t.Date);
            return date is not null && date.Value.Date >= rangeStart && date.Value.Date <= rangeEnd;
        });

        var manualInRange = _manualEntries.Count(x =>
        {
            var date = ParseManualEntryDate(x.Date);
            return date is not null && date.Value.Date >= rangeStart && date.Value.Date <= rangeEnd;
        });

        var uniqueDays = _allTours
            .Select(t => ParseTourDate(t.Date))
            .Where(d => d is not null && d.Value.Date >= rangeStart && d.Value.Date <= rangeEnd)
            .Select(d => d!.Value.Date)
            .Concat(_manualEntries
                .Select(x => ParseManualEntryDate(x.Date))
                .Where(d => d is not null && d.Value.Date >= rangeStart && d.Value.Date <= rangeEnd)
                .Select(d => d!.Value.Date))
            .Distinct()
            .Count();

        StatusText = $"Zeitraum: {toursInRange} Tour(en), {manualInRange} manueller Eintrag/Einträge auf {uniqueDays} Tag(en).";
    }

    private void RaiseCommandStates()
    {
        if (OpenSelectedTourCommand is AsyncCommand openTour)
        {
            openTour.RaiseCanExecuteChanged();
        }

        if (DeleteSelectedTourCommand is AsyncCommand deleteTour)
        {
            deleteTour.RaiseCanExecuteChanged();
        }
    }

    private void OnDataChanged(object? sender, AppDataChangedEventArgs args)
    {
        if (args.SourceId == _instanceId ||
            (args.Kinds & (AppDataKind.Orders | AppDataKind.Tours | AppDataKind.Employees |
                           AppDataKind.Vehicles | AppDataKind.CalendarEntries)) == AppDataKind.None)
        {
            return;
        }

        _ = RefreshAsync();
    }

    private async Task ClearAssignedTourReferencesAsync(int tourId)
    {
        var tourKey = tourId.ToString(CultureInfo.InvariantCulture);
        var orders = (await _orderRepository.GetAllAsync()).ToList();
        var changed = false;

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

    private static DateTime? ParseTourDate(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        foreach (var format in SupportedDateFormats)
        {
            if (DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
            {
                return exact.Date;
            }
        }

        if (DateTime.TryParse(value, UiCulture, DateTimeStyles.AssumeLocal, out var parsed))
        {
            return parsed.Date;
        }

        return null;
    }

    private static DateTime? ParseManualEntryDate(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            return exact.Date;
        }

        return ParseTourDate(value);
    }

    private static int GetAssignedPeopleCount(TourRecord tour)
    {
        return (tour.EmployeeIds ?? [])
            .Count(x => !string.IsNullOrWhiteSpace(x));
    }

    private static string NormalizeHexColor(string? value, string fallback)
    {
        var normalized = (value ?? string.Empty).Trim();
        return normalized.Length == 7 && normalized.StartsWith('#') ? normalized.ToUpperInvariant() : fallback;
    }

    private static DateTime GetStartOfWeek(DateTime date)
    {
        var daysFromWeekStart = ((int)date.DayOfWeek + 6) % 7; // Monday = 0
        return date.Date.AddDays(-daysFromWeekStart);
    }
}

public sealed record CalendarMonthOption(DateTime Start, string Label);

public sealed class CalendarWeekItem(DateTime start)
{
    public string Label => $"KW {ISOWeek.GetWeekOfYear(start)}";
    public string DateRange => $"{start:dd.MM.} – {start.AddDays(6):dd.MM.yyyy}";
    public ObservableCollection<UpcomingDayCardItem> Days { get; } = [];
}

public sealed class CalendarMonthItem
{
    public string MonthTitle { get; set; } = string.Empty;

    public ObservableCollection<CalendarDayItem> DayCells { get; } = [];
}

public abstract class CalendarLoadItem : ObservableObject
{
    public string LoadAccent { get; set; } = "Transparent";

    private string _loadBackground = "#FFFFFF";
    private string _loadBorderBrush = "#D8DEE7";
    private string _loadForeground = "#0F172A";

    public string LoadBackground
    {
        get => _loadBackground;
        set => SetProperty(ref _loadBackground, value);
    }

    public string LoadBorderBrush
    {
        get => _loadBorderBrush;
        set => SetProperty(ref _loadBorderBrush, value);
    }

    public string LoadForeground
    {
        get => _loadForeground;
        set => SetProperty(ref _loadForeground, value);
    }
}

public sealed class CalendarDayItem : CalendarLoadItem
{
    private bool _isSelected;

    public bool IsPlaceholder { get; set; }

    public DateTime? Date { get; set; }

    public string DayLabel { get; set; } = string.Empty;

    public int TourCount { get; set; }

    public int ManualEntryCount { get; set; }

    public int EntryCount { get; set; }

    public int MoreEntryCount { get; set; }

    public int AssignedPeopleCount { get; set; }

    public bool IsToday { get; set; }

    public IReadOnlyList<CalendarDayPreviewEntry> PreviewEntries { get; set; } = [];

    public IReadOnlyList<CalendarDayTooltipEntry> TooltipEntries { get; set; } = [];

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool HasTours => TourCount > 0;

    public bool HasEntries => EntryCount > 0;

    public bool HasMoreEntries => MoreEntryCount > 0;

    public string TourCountBadge => TourCount.ToString(CultureInfo.InvariantCulture);

    public string EntryCountBadge => EntryCount.ToString(CultureInfo.InvariantCulture);
}

public sealed class CalendarDayPreviewEntry
{
    public string TimeText { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string KindLabel { get; set; } = string.Empty;

    public string AccentColor { get; set; } = "#475569";
}

public sealed class CalendarDayTooltipEntry
{
    public string TimeText { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string KindLabel { get; set; } = string.Empty;

    public string AccentColor { get; set; } = "#475569";
}

public sealed class CalendarTourItem
{
    public int TourId { get; set; }

    public string DateText { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string StartTime { get; set; } = string.Empty;

    public int StopCount { get; set; }

    public string Summary { get; set; } = string.Empty;
}

public sealed class CalendarManualEntryItem
{
    public string EntryId { get; set; } = string.Empty;

    public string TimeText { get; set; } = string.Empty;

    public bool HasTime { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string ColorHex { get; set; } = "#7DD3FC";
}

public sealed class CalendarManualEntryEditItem
{
    public bool ShowInMapTab { get; set; }
    public string Id { get; set; } = string.Empty;

    public DateTime Date { get; set; } = DateTime.Today;

    public string Time { get; set; } = string.Empty;
    public string EndTime { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string ColorHex { get; set; } = "#7DD3FC";
}

public sealed class UpcomingDayCardItem : CalendarLoadItem
{
    private bool _isSelected;

    public DateTime Date { get; set; }

    public string DateText { get; set; } = string.Empty;

    public string TourCountText { get; set; } = string.Empty;

    public string SummaryText { get; set; } = string.Empty;

    public IReadOnlyList<UpcomingDaySummaryLine> SummaryLines { get; set; } = [];
    public IReadOnlyList<CalendarAgendaEntry> AgendaEntries { get; set; } = [];

    public bool IsToday { get; set; }

    public bool IsPast { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class UpcomingDaySummaryLine
{
    public string Text { get; set; } = string.Empty;

    public bool ShowManualDot { get; set; }

    public string DotColor { get; set; } = "#7DD3FC";
}

public sealed record CalendarDayLoad(int TourCount, int AssignedPeopleCount);

public sealed class CalendarAgendaEntry
{
    internal CalendarResourceAbsence? ResourceAbsence { get; set; }
    public int? TourId { get; set; }
    public string? ManualEntryId { get; set; }
    public int StopCount { get; set; }
    public bool IsFull { get; set; }
    public bool IsFixed { get; set; }
    public bool IsManual { get; set; }

    public string TimeText { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string ColorHex { get; set; } = "#475569";

    public int SortTimeMinutes { get; set; } = int.MaxValue;

    public string CompactText => $"{TimeText} {Title}".Trim();

    public string DescriptionPreview => IsManual || ResourceAbsence is not null
        ? Description.ReplaceLineEndings(" ").Trim()
        : string.Empty;
}

internal enum CalendarResourceKind { Employee, Vehicle, Trailer }

internal sealed record CalendarResourceAbsence(CalendarResourceKind Kind, string ResourceId, ResourceUnavailabilityPeriod Period)
{
    public void ReplacePeriod(List<ResourceUnavailabilityPeriod> periods, ResourceUnavailabilityPeriod replacement)
    {
        var index = periods.FindIndex(item =>
            item.StartDate == Period.StartDate && item.EndDate == Period.EndDate &&
            item.StartTime == Period.StartTime && item.EndTime == Period.EndTime && item.Note == Period.Note);
        if (index < 0)
            throw new InvalidOperationException("Dieser Zeitraum wurde inzwischen geändert oder entfernt. Bitte öffne den Eintrag erneut.");

        periods[index] = replacement;
    }
}

public sealed class ManualEntrySaveResult
{
    private ManualEntrySaveResult(bool success, string message)
    {
        Success = success;
        Message = message;
    }

    public bool Success { get; }

    public string Message { get; }

    public static ManualEntrySaveResult Ok()
    {
        return new ManualEntrySaveResult(true, string.Empty);
    }

    public static ManualEntrySaveResult Fail(string message)
    {
        return new ManualEntrySaveResult(false, (message ?? string.Empty).Trim());
    }
}

internal sealed class ManualEntryValidationResult
{
    private ManualEntryValidationResult(bool success, string message, string normalizedTitle, string normalizedTime)
    {
        Success = success;
        Message = message;
        NormalizedTitle = normalizedTitle;
        NormalizedTime = normalizedTime;
    }

    public bool Success { get; }

    public string Message { get; }

    public string NormalizedTitle { get; }

    public string NormalizedTime { get; }

    public static ManualEntryValidationResult Ok(string normalizedTitle, string normalizedTime)
    {
        return new ManualEntryValidationResult(true, string.Empty, normalizedTitle, normalizedTime);
    }

    public static ManualEntryValidationResult Fail(string message)
    {
        return new ManualEntryValidationResult(false, (message ?? string.Empty).Trim(), string.Empty, string.Empty);
    }
}



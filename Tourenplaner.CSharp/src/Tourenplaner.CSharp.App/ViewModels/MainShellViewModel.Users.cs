using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.Views.Dialogs;
using Tourenplaner.CSharp.Application.Common;

namespace Tourenplaner.CSharp.App.ViewModels;

public sealed partial class MainShellViewModel
{
    private readonly SemaphoreSlim _sidebarPreferenceGate = new(1, 1);
    private int _sidebarChangeRevision;
    internal Task PendingSidebarSave { get; private set; } = Task.CompletedTask;

    private async Task InitializeUserSelectionAsync()
    {
        var sidebarRevision = _sidebarChangeRevision;
        try
        {
            var settingsTask = _appSettingsRepository.LoadAsync();
            var employeesTask = _employeesRepository.LoadAsync();
            var localUserTask = LocalUserSessionService.LoadAsync();
            await Task.WhenAll(settingsTask, employeesTask);

            var settings = await settingsTask;
            var names = (await employeesTask)
                .Where(x => x is not null && x.HasProgramProfile && !string.IsNullOrWhiteSpace(x.DisplayName))
                .Select(x => x.DisplayName.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var localUserName = (await localUserTask).Trim();
            var preferred = string.IsNullOrWhiteSpace(localUserName)
                ? ResolvePreferredStartupUserName((settings.CurrentUserName ?? string.Empty).Trim(), names)
                : ResolvePreferredUserName(localUserName, names);

            if (string.IsNullOrWhiteSpace(localUserName) && names.Count > 0)
            {
                var prompted = PromptForUserSelection(names, preferred);
                if (!string.IsNullOrWhiteSpace(prompted))
                {
                    preferred = prompted;
                }
            }

            _suppressUserSelectionChange = true;
            AvailableUserNames.Clear();
            foreach (var name in names)
            {
                AvailableUserNames.Add(name);
            }

            SelectedUserName = preferred;
            _suppressUserSelectionChange = false;
            var userChanged = !string.Equals(CurrentUserName, preferred, StringComparison.OrdinalIgnoreCase);
            CurrentUserName = preferred;
            if (userChanged || sidebarRevision == _sidebarChangeRevision)
                SetSidebarCollapsed(settings.ResolveUserPreference(preferred).IsSidebarCollapsed);
            await LocalUserSessionService.SaveAsync(preferred);
        }
        catch
        {
            _suppressUserSelectionChange = true;
            AvailableUserNames.Clear();
            AvailableUserNames.Add(CurrentUserName);
            SelectedUserName = CurrentUserName;
            _suppressUserSelectionChange = false;
        }
    }

    private async Task SaveSidebarPreferenceAsync(string userName, bool isCollapsed)
    {
        await _sidebarPreferenceGate.WaitAsync();
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var settings = await _appSettingsRepository.LoadAsync();
                var preference = settings.ResolveUserPreference(userName);
                if (preference.IsSidebarCollapsed == isCollapsed) return;
                preference.IsSidebarCollapsed = isCollapsed;
                settings.SetUserPreference(userName, preference);
                try
                {
                    await _appSettingsRepository.SaveAsync(settings);
                    return;
                }
                catch (ConcurrencyConflictException) when (attempt < 2) { }
            }
        }
        catch (Exception)
        {
            ToastNotificationService.ShowInfo("Die Sidebar-Einstellung konnte nicht gespeichert werden.");
        }
        finally
        {
            _sidebarPreferenceGate.Release();
        }
    }

    private async Task RestoreSidebarPreferenceAsync(string userName)
    {
        SetSidebarCollapsed(true);
        var sidebarRevision = _sidebarChangeRevision;
        await _sidebarPreferenceGate.WaitAsync();
        try
        {
            var settings = await _appSettingsRepository.LoadAsync();
            if (sidebarRevision == _sidebarChangeRevision &&
                string.Equals(CurrentUserName, userName, StringComparison.OrdinalIgnoreCase))
                SetSidebarCollapsed(settings.ResolveUserPreference(userName).IsSidebarCollapsed);
        }
        catch (Exception)
        {
            ToastNotificationService.ShowInfo("Die Sidebar-Einstellung konnte nicht geladen werden.");
        }
        finally
        {
            _sidebarPreferenceGate.Release();
        }
    }

    private async Task SwitchCurrentUserAsync(string userName)
    {
        var normalized = (userName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalized) ||
            string.Equals(CurrentUserName, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (CollaborationSessionService.HasActiveResourceLocks)
        {
            _suppressUserSelectionChange = true;
            SelectedUserName = CurrentUserName;
            _suppressUserSelectionChange = false;
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                "Bitte schließen Sie zuerst alle geöffneten Aufträge und verlassen Sie die geladene Liefertour.",
                "Benutzerwechsel nicht möglich",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        var login = await CollaborationSessionService.TryLoginAsync(normalized);
        if (!login.Acquired)
        {
            _suppressUserSelectionChange = true;
            SelectedUserName = CurrentUserName;
            _suppressUserSelectionChange = false;
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                $"Der Benutzer {normalized} wird bereits verwendet.",
                "Benutzer bereits angemeldet",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning);
            return;
        }

        await LocalUserSessionService.SaveAsync(normalized);
        CurrentUserName = normalized;
        await RestoreSidebarPreferenceAsync(normalized);
        await _historyService.ResetSessionAsync(normalized);
        if (!AvailableUserNames.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            if (AvailableUserNames.Count == 0)
            {
                AvailableUserNames.Add(normalized);
            }
            else
            {
                return;
            }
        }

        await _mapSection.RefreshAsync();
        await _startSection.RefreshAsync();
        await _calendarSection.RefreshAsync();
        await _settingsSection.RefreshAsync();
        ApplyToolSettingsFromSettingsSection();
        RebuildSidebarNavigation();
        ToastNotificationService.ShowInfo($"Aktiver Benutzer: {normalized}");
    }

    private void OnDataChanged(object? sender, AppDataChangedEventArgs args)
    {
        if (args.Kinds.HasFlag(AppDataKind.CalendarEntries))
        {
            _mapSection.RefreshMapCalendarEntriesAsync().Forget();
        }

        if (!args.Kinds.HasFlag(AppDataKind.Employees))
        {
            return;
        }

        ReloadAvailableUsersAsync().Forget();
    }

    private async Task ReloadAvailableUsersAsync()
    {
        try
        {
            var employees = await _employeesRepository.LoadAsync();
            var names = employees
                .Where(x => x is not null && x.HasProgramProfile && !string.IsNullOrWhiteSpace(x.DisplayName))
                .Select(x => x.DisplayName.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var resolvedCurrent = ResolvePreferredUserName(CurrentUserName, names);
            if (!string.Equals(resolvedCurrent, CurrentUserName, StringComparison.OrdinalIgnoreCase))
            {
                await LocalUserSessionService.SaveAsync(resolvedCurrent);
                CurrentUserName = resolvedCurrent;
                _suppressUserSelectionChange = true;
                SelectedUserName = resolvedCurrent;
                _suppressUserSelectionChange = false;
            }

            _suppressUserSelectionChange = true;
            AvailableUserNames.Clear();
            foreach (var name in names)
            {
                AvailableUserNames.Add(name);
            }

            _suppressUserSelectionChange = false;
        }
        catch
        {
        }
    }

    private static string ResolvePreferredUserName(string preferred, IReadOnlyList<string> employeeNames)
    {
        if (employeeNames.Count == 0)
        {
            return string.IsNullOrWhiteSpace(preferred) ? "default" : preferred;
        }

        var normalizedPreferred = (preferred ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalizedPreferred))
        {
            return employeeNames[0];
        }

        var exact = employeeNames.FirstOrDefault(x => string.Equals(x, normalizedPreferred, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        var firstNameMatches = employeeNames
            .Where(x =>
            {
                var firstToken = x.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
                return string.Equals(firstToken, normalizedPreferred, StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        if (firstNameMatches.Count == 1)
        {
            return firstNameMatches[0];
        }

        return employeeNames[0];
    }

    private static string ResolvePreferredStartupUserName(string sharedPreferred, IReadOnlyList<string> employeeNames)
    {
        if (!string.IsNullOrWhiteSpace(sharedPreferred))
        {
            return ResolvePreferredUserName(sharedPreferred, employeeNames);
        }

        var environmentUser = (Environment.UserName ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(environmentUser))
        {
            return ResolvePreferredUserName(environmentUser, employeeNames);
        }

        return ResolvePreferredUserName("default", employeeNames);
    }

    private static string PromptForUserSelection(IReadOnlyList<string> names, string preferred)
    {
        var dialog = new UserSelectionDialogWindow(names, preferred)
        {
            Owner = System.Windows.Application.Current?.MainWindow
        };

        return dialog.ShowDialog() == true
            ? (dialog.SelectedUserName ?? string.Empty).Trim()
            : (preferred ?? string.Empty).Trim();
    }
}

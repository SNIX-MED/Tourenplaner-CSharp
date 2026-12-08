using System.Windows.Controls;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using Tourenplaner.CSharp.App.ViewModels.Sections;
using Tourenplaner.CSharp.App.Views.Dialogs;

namespace Tourenplaner.CSharp.App.Views.Sections;

public partial class KalenderSectionView : UserControl
{
    public KalenderSectionView()
    {
        InitializeComponent();
    }

    private async void OnDayBackgroundMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 ||
            DataContext is not KalenderSectionViewModel vm ||
            sender is not FrameworkElement { DataContext: UpcomingDayCardItem day } ||
            e.OriginalSource is not DependencyObject source ||
            VisualTreeUtilities.FindAncestor<ButtonBase>(source) is not null ||
            VisualTreeUtilities.FindAncestor<ScrollBar>(source) is not null)
            return;

        e.Handled = true;
        vm.SelectedUpcomingDay = day;
        await OpenManualEntryEditorAsync(vm, Window.GetWindow(this), day.Date, null);
    }

    private async void OnEntryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || DataContext is not KalenderSectionViewModel vm ||
            sender is not Button { Tag: UpcomingDayCardItem day, DataContext: CalendarAgendaEntry entry })
            return;

        if (entry.TourId is int tourId)
        {
            e.Handled = true;
            await OpenTourOnMapAsync(vm, tourId);
        }
        else if (entry.ManualEntryId is { Length: > 0 } entryId)
        {
            e.Handled = true;
            vm.SelectedUpcomingDay = day;
            await OpenManualEntryEditorAsync(vm, Window.GetWindow(this), day.Date, entryId);
        }
        else if (entry.ResourceAbsence is { } absence && vm.SaveResourceAbsenceAsync is { } saveAbsence)
        {
            e.Handled = true;
            try
            {
                var action = absence.Kind == CalendarResourceKind.Employee ? "Abwesenheit bearbeiten" : "Ausfall bearbeiten";
                var dialog = new UnavailabilityEditorDialogWindow([absence.Period], action)
                {
                    Owner = Window.GetWindow(this)
                };
                if (dialog.ShowDialog() == true && dialog.Result is [var replacement])
                {
                    var warning = await saveAbsence(absence, replacement);
                    if (!string.IsNullOrWhiteSpace(warning)) ShowWarning(warning);
                }
            }
            catch (Exception ex)
            {
                ShowWarning($"Bearbeiten fehlgeschlagen: {ex.Message}");
            }
        }
    }

    private void OnEntryLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CalendarAgendaEntry entry } button ||
            (entry.TourId is null && string.IsNullOrWhiteSpace(entry.ManualEntryId)) ||
            button.ContextMenu is not null)
            return;

        var menu = new ContextMenu { DataContext = button };
        if (entry.TourId is not null)
        {
            AddAction("Tour öffnen", OnTourMenuOpen);
            AddAction("Auf Karte öffnen", OnTourMenuMap);
            AddAction("Tour bearbeiten", OnTourMenuEdit);
            menu.Items.Add(new Separator());
            AddAction("Tour löschen", OnTourMenuDelete);
        }
        else
        {
            AddAction("Eintrag löschen", OnManualEntryMenuDelete);
        }
        button.ContextMenu = menu;

        void AddAction(string header, RoutedEventHandler handler)
        {
            var item = new MenuItem { Header = header };
            item.Click += handler;
            menu.Items.Add(item);
        }
    }

    private async void OnManualEntryMenuDelete(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KalenderSectionViewModel vm ||
            sender is not MenuItem
            {
                DataContext: Button
                {
                    Tag: UpcomingDayCardItem day,
                    DataContext: CalendarAgendaEntry { ManualEntryId: { Length: > 0 } entryId }
                }
            })
            return;

        var confirm = Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
            "Diesen manuellen Eintrag wirklich löschen?", "Kalender",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        vm.SelectedUpcomingDay = day;
        try
        {
            var result = await vm.DeleteManualEntryAsync(entryId);
            if (!result.Success) ShowWarning(result.Message);
        }
        catch (Exception ex)
        {
            ShowWarning($"Löschen fehlgeschlagen: {ex.Message}");
        }
    }

    private void OnTourMenuOpen(object sender, RoutedEventArgs e)
    {
        if (DataContext is KalenderSectionViewModel vm && SelectMenuTour(vm, sender) &&
            vm.OpenSelectedTourCommand.CanExecute(null))
            vm.OpenSelectedTourCommand.Execute(null);
    }

    private async void OnTourMenuMap(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KalenderSectionViewModel vm || !SelectMenuTour(vm, sender) ||
            vm.SelectedDayTour is not { } tour)
            return;

        await OpenTourOnMapAsync(vm, tour.TourId);
    }

    private async Task OpenTourOnMapAsync(KalenderSectionViewModel vm, int tourId)
    {
        try { await vm.OpenTourOnMapAsync(tourId); }
        catch (Exception ex) { ShowWarning(ex.Message); }
    }

    private async void OnTourMenuEdit(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KalenderSectionViewModel vm || !SelectMenuTour(vm, sender))
            return;

        try { await vm.OpenSelectedTourForEditAsync(); }
        catch (Exception ex) { ShowWarning(ex.Message); }
    }

    private void OnTourMenuDelete(object sender, RoutedEventArgs e)
    {
        if (DataContext is KalenderSectionViewModel vm && SelectMenuTour(vm, sender) &&
            vm.DeleteSelectedTourCommand.CanExecute(null))
            vm.DeleteSelectedTourCommand.Execute(null);
    }

    private static bool SelectMenuTour(KalenderSectionViewModel vm, object sender) =>
        sender is MenuItem { DataContext: Button button } && SelectTour(vm, button);

    private static bool SelectTour(KalenderSectionViewModel vm, Button button)
    {
        if (button is not { Tag: UpcomingDayCardItem day, DataContext: CalendarAgendaEntry { TourId: int id } })
            return false;

        vm.SelectedUpcomingDay = day;
        vm.SelectedDayTour = vm.SelectedDayTours.FirstOrDefault(tour => tour.TourId == id);
        return vm.SelectedDayTour is not null;
    }

    internal static async Task OpenManualEntryEditorAsync(KalenderSectionViewModel vm, Window? owner, DateTime date, string? entryId)
    {
        try
        {
            var (lease, conflict) = await vm.LockManualEntryAsync(entryId);
            using var editLease = lease;
            if (conflict is not null)
            {
                ShowWarning(owner, conflict);
                return;
            }

            var existingEntry = entryId is null ? null : await vm.ReloadManualEntryForEditAsync(entryId);
            if (entryId is not null && existingEntry is null)
            {
                ShowWarning(owner, "Der Kalendereintrag ist nicht mehr vorhanden.");
                return;
            }

            var dialog = new CalendarManualEntryDialogWindow(
                existingEntry?.Date ?? date,
                vm.ManualEntryColorOptions,
                vm.DefaultManualEntryColor,
                existingEntry)
            {
                Owner = owner
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            ManualEntrySaveResult result;
            if (dialog.DeleteRequested)
            {
                result = await vm.DeleteManualEntryAsync(dialog.ExistingEntryId);
            }
            else if (dialog.EntryDate is not DateTime selectedDate)
            {
                return;
            }
            else if (dialog.IsEditMode)
            {
                result = await vm.UpdateManualEntryAsync(
                    dialog.ExistingEntryId,
                    selectedDate,
                    dialog.EntryTime,
                    dialog.EntryTitle,
                    dialog.EntryDescription,
                    dialog.EntryColor,
                    dialog.ShowInMapTab,
                    dialog.EntryEndTime);
            }
            else
            {
                result = await vm.SaveManualEntryAsync(
                    selectedDate,
                    dialog.EntryTime,
                    dialog.EntryTitle,
                    dialog.EntryDescription,
                    dialog.EntryColor,
                    dialog.ShowInMapTab,
                    dialog.EntryEndTime);
            }

            if (!result.Success)
            {
                ShowWarning(owner, result.Message);
            }
        }
        catch (Exception ex)
        {
            ShowWarning(owner, $"Bearbeiten fehlgeschlagen: {ex.Message}");
        }
    }

    private void ShowWarning(string message) => ShowWarning(Window.GetWindow(this), message);

    private static void ShowWarning(Window? owner, string message)
    {
        if (owner is not null)
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(owner, message, "Kalender", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Tourenplaner.CSharp.App.Services.AppMessageBox.Show(message, "Kalender", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}


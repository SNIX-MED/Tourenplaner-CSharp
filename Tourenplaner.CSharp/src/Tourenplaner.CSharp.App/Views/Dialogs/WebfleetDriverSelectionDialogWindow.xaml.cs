using System.Collections.ObjectModel;
using System.Windows;
using Tourenplaner.CSharp.App.ViewModels;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.App.Views.Dialogs;

public partial class WebfleetDriverSelectionDialogWindow : Window
{
    public WebfleetDriverSelectionDialogWindow(IReadOnlyList<Employee> drivers, bool allowAll = false)
    {
        InitializeComponent();
        DataContext = ViewModel = new WebfleetDriverSelectionViewModel(drivers, allowAll);
    }

    public WebfleetDriverSelectionViewModel ViewModel { get; }
    public Employee? SelectedDriver => ViewModel.SelectedDriver?.Employee;
    public bool AllSelected => ViewModel.SelectedDriver is { Employee: null };
    private void OnCancelClicked(object sender, RoutedEventArgs e) => DialogResult = false;
    private void OnSendClicked(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedDriver is null) return;
        DialogResult = true;
    }
}

public sealed class WebfleetDriverSelectionViewModel : ObservableObject
{
    public WebfleetDriverSelectionViewModel(IReadOnlyList<Employee> drivers, bool allowAll = false)
    {
        Drivers = new ObservableCollection<WebfleetDriverOption>((drivers ?? []).Select(x => new WebfleetDriverOption(x)));
        SelectedDriver = Drivers.FirstOrDefault();
        if (allowAll) Drivers.Add(new WebfleetDriverOption(null));
    }
    public ObservableCollection<WebfleetDriverOption> Drivers { get; }
    private WebfleetDriverOption? _selectedDriver;
    public WebfleetDriverOption? SelectedDriver { get => _selectedDriver; set => SetProperty(ref _selectedDriver, value); }
}

public sealed record WebfleetDriverOption(Employee? Employee)
{
    public string Label => Employee is null ? "Alle Fahrer mit WEBFLEET-Gerät" :
        string.IsNullOrWhiteSpace(Employee.WebfleetObjectNumber) ? Employee.DisplayName : $"{Employee.DisplayName} ({Employee.WebfleetObjectNumber})";

    public override string ToString() => Label;
}

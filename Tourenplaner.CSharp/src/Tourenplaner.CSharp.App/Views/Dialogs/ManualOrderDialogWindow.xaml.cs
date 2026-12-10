using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.ViewModels.Sections;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.App.Views.Dialogs;

public partial class ManualOrderDialogWindow : Window
{
    private readonly bool _isEditMode;
    private CollaborationResourceLease? _editLease;
    private string _lockConflictUserName = string.Empty;

    public ManualOrderDialogWindow(
        Order? existingOrder = null,
        IReadOnlyList<string>? deliveryTypes = null,
        OrderType defaultOrderType = OrderType.Map)
    {
        InitializeComponent();
        _isEditMode = existingOrder is not null;
        ViewModel = new ManualOrderDialogViewModel(existingOrder, deliveryTypes, defaultOrderType);
        DataContext = ViewModel;
        UnsavedChangesGuard.Attach(this,
            () => UnsavedChangesGuard.Capture(ViewModel, new
            {
                Products = ViewModel.ProductLines.Select(x => UnsavedChangesGuard.Capture(x)).ToArray(),
                DeliveryNotes = ViewModel.DeliveryNotes.Select(x => new { x.DeliveryId, x.Notes }).ToArray()
            }, nameof(ManualOrderDialogViewModel.IsEditingEnabled), nameof(ManualOrderDialogViewModel.SelectedProductDeliveryStatus)),
            () => DialogResult == true || DeleteRequested);
        PreviewMouseDown += OnWindowPreviewMouseDown;
        Deactivated += OnWindowDeactivated;
        Title = existingOrder is null ? "Kundenkartei" : $"Auftrag bearbeiten - {existingOrder.Id}";
        DeleteButton.Visibility = _isEditMode ? Visibility.Visible : Visibility.Collapsed;
        if (_isEditMode && existingOrder is not null)
        {
            var lockAttempt = Task.Run(
                    () => CollaborationSessionService.TryAcquireResourceAsync("order", existingOrder.Id))
                .GetAwaiter()
                .GetResult();
            _editLease = lockAttempt.Lease;
            _lockConflictUserName = lockAttempt.Result.LockedByUserName;
            if (_editLease is null)
            {
                Loaded += OnEditLockConflictLoaded;
            }
            Closed += (_, _) => _editLease?.Dispose();
        }
    }

    public ManualOrderDialogViewModel ViewModel { get; }

    public Order? CreatedOrder { get; private set; }

    public bool DeleteRequested { get; private set; }

    public Func<Order, Window, Task<bool>>? BeforeSaveAsync { get; init; }

    private void OnEditLockConflictLoaded(object sender, RoutedEventArgs e)
    {
        AppMessageBox.Show(
            this,
            $"Dieser Auftrag wird aktuell von {_lockConflictUserName} bearbeitet.",
            "Auftrag gesperrt",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        Close();
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void OnDeleteClicked(object sender, RoutedEventArgs e)
    {
        DeleteRequested = true;
        DialogResult = false;
    }

    private async void OnSaveClicked(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.TryBuildOrder(out var order, out var validationError))
        {
            Tourenplaner.CSharp.App.Services.AppMessageBox.Show(
                this,
                validationError,
                "Eingabe prüfen",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (order is not null &&
            !string.IsNullOrWhiteSpace(order.AssignedTourId) &&
            !DeliveryMethodExtensions.CanUseLiefertour(order))
        {
            var confirmation = AppMessageBox.ShowConfirmation(
                this,
                $"Der Auftrag ist in Tour {order.AssignedTourId} eingeplant. Soll er aus dieser Tour entfernt und ohne Liefertour gespeichert werden?",
                "Tourzuordnung entfernen",
                "Abbrechen",
                "Aus Tour entfernen");
            if (confirmation != MessageBoxResult.Yes)
            {
                return;
            }

            order.AssignedTourId = string.Empty;
        }

        if (order is not null && BeforeSaveAsync is not null)
        {
            SaveButton.IsEnabled = false;
            try
            {
                if (!await BeforeSaveAsync(order, this))
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                AppMessageBox.Show(
                    this,
                    $"Die Kartenposition konnte nicht geprüft werden: {ex.Message}",
                    "Kartenposition prüfen",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
            finally
            {
                SaveButton.IsEnabled = true;
            }
        }

        DeleteRequested = false;
        CreatedOrder = order;
        DialogResult = true;
    }

    private void OnXmlImportLockClicked(object sender, RoutedEventArgs e)
    {
        if (AppMessageBox.ShowConfirmation(
                this,
                "Auftragsdaten müssen immer mit dem ERP übereinstimmen",
                "ERP-Auftrag bearbeiten",
                "Abbrechen",
                "Trotzdem bearbeiten") == MessageBoxResult.Yes)
        {
            ViewModel.UnlockEditing();
        }
    }

    private void OnAddProductClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OrderProductDialogWindow
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && dialog.Result is not null)
        {
            ViewModel.AddProductLine(dialog.Result);
        }
    }

    private void OnEditProductClicked(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedProductLine is null)
        {
            return;
        }

        var dialog = new OrderProductDialogWindow(ViewModel.SelectedProductLine)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && dialog.Result is not null)
        {
            ViewModel.UpdateSelectedProductLine(dialog.Result);
        }
    }

    private void OnRemoveProductClicked(object sender, RoutedEventArgs e)
    {
        ViewModel.RemoveSelectedProductLine();
    }

    private void OnCreatePackageClicked(object sender, RoutedEventArgs e)
    {
        var products = ViewModel.GetSelectedProductsForPackage();
        if (products.Count < 2) return;
        var dialog = new LoadPlanPackageDialogWindow($"Packstück {ViewModel.OrderPackages.Count + 1}") { Owner = this };
        if (dialog.ShowDialog() == true)
            ViewModel.CreatePackage(dialog.PackageName, dialog.PackageType, dialog.WidthMm, dialog.DepthMm, dialog.HeightMm, products, dialog.WeightKg);
    }

    private void OnEditOrderPackageClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not OrderPackageInput package) return;
        var dialog = new LoadPlanPackageDialogWindow(package.Name, package.PackageType,
            package.WidthMm, package.DepthMm, package.HeightMm, package.WeightKg) { Owner = this };
        if (dialog.ShowDialog() == true)
            ViewModel.UpdatePackage(package, dialog.PackageName, dialog.PackageType,
                dialog.WidthMm, dialog.DepthMm, dialog.HeightMm, dialog.WeightKg);
    }

    private void OnDissolveOrderPackageClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is OrderPackageInput package)
            ViewModel.DissolvePackage(package);
    }

    private void OnProductGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel.SelectedProductLine is null)
        {
            return;
        }

        OnEditProductClicked(sender, new RoutedEventArgs());
    }

    private void OnProductGridPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (ContentScrollViewer is null)
        {
            return;
        }

        ContentScrollViewer.ScrollToVerticalOffset(ContentScrollViewer.VerticalOffset - (e.Delta / 3d));
        e.Handled = true;
    }

    private void OnProductSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox listBox)
        {
            ViewModel.SetSelectedProductLines(listBox.SelectedItems.Cast<ProductLineInput>());
        }
    }

    private void OnProductListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ListBox listBox ||
            e.Key != Key.A ||
            (Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            return;
        }

        listBox.SelectAll();
        e.Handled = true;
    }

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SupplierFilterPopup.IsOpen &&
            !SupplierFilterButton.IsMouseOver &&
            !IsPointerOverSupplierFilterPopup())
        {
            SupplierFilterPopup.IsOpen = false;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (!IsPointerOverSupplierFilterPopup())
        {
            SupplierFilterPopup.IsOpen = false;
        }
    }

    private bool IsPointerOverSupplierFilterPopup() =>
        SupplierFilterPopup.Child is UIElement { IsMouseOver: true };

    private void OnSupplierFilterClicked(object sender, RoutedEventArgs e)
    {
        SupplierFilterPopup.IsOpen = !SupplierFilterPopup.IsOpen;
    }

    private void OnSupplierFilterLabelClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SupplierFilterItem filter })
        {
            filter.IsSelected = !filter.IsSelected;
            e.Handled = true;
        }
    }

    private void OnUseOrderAddressForDeliveryClicked(object sender, RoutedEventArgs e)
    {
        ViewModel.CopyOrderAddressToDeliveryAddress();
    }

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 3)
        {
            return;
        }

        if (e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        var textBox = FindAncestor<TextBox>(source);
        if (textBox is null)
        {
            return;
        }

        textBox.Focus();
        textBox.SelectAll();
        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject? source)
        where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T typed)
            {
                return typed;
            }

            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }

        return null;
    }
}

public sealed class ManualOrderDialogViewModel : INotifyPropertyChanged
{
    private const string WithoutSupplierFilter = "Ohne Lieferant";
    private static readonly IReadOnlyList<string> Statuses =
    [
        Order.DefaultOrderStatus,
        Order.OrderedStatus,
        Order.InTransitStatus,
        Order.PartiallyInTransitStatus,
        Order.PendingPreparationStatus,
        Order.PartiallyPendingPreparationStatus,
        Order.PartiallyReadyStatus,
        Order.ReadyToDeliverStatus
    ];

    private readonly IReadOnlyList<string> _deliveryTypes;
    private ProductLineInput? _selectedProductLine;
    private readonly HashSet<ProductLineInput> _selectedProductLines = [];
    private string? _selectedProductDeliveryStatus;
    private bool _synchronizingSelectedProductStatus;
    private string _orderNumber = string.Empty;
    private string _orderDateText = DateTime.Today.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    private string _deliveryDateText = string.Empty;
    private string _deliveryPeriod = string.Empty;
    private bool _deliveryCanOccurEarlier;
    private string _orderAddressName = string.Empty;
    private string _orderAddressContactPerson = string.Empty;
    private string _orderAddressStreet = string.Empty;
    private string _orderAddressHouseNumber = string.Empty;
    private string _orderAddressPostalCode = string.Empty;
    private string _orderAddressCity = string.Empty;
    private string _deliveryName = string.Empty;
    private string _deliveryContactPerson = string.Empty;
    private string _deliveryStreet = string.Empty;
    private string _deliveryHouseNumber = string.Empty;
    private string _deliveryPostalCode = string.Empty;
    private string _deliveryCity = string.Empty;
    private string _email = string.Empty;
    private string _phone = string.Empty;
    private string _selectedDeliveryType = string.Empty;
    private string _selectedStatus = Statuses[0];
    private string _notes = string.Empty;
    private string _manualTotalWeightKgText = string.Empty;
    private string _manualTotalWeightInfoText = string.Empty;
    private bool _istVorauszahlung;
    private bool _istVorauszahlungBezahlt;
    private bool _isArchived;
    private bool _isAlternativeDeliveryEnabled;
    private bool _isSelfPickupAlternativeEnabled;
    private bool _isXmlImported;
    private DateTimeOffset? _existingXmlCreatedAtUtc;
    private bool _existingXmlNewOrderWasPlanned;
    private bool _isEditingEnabled = true;

    private GeoPoint? _existingLocation;
    private string? _existingAssignedTourId;
    private string _existingAvisoStatus = "nicht avisiert";
    private string _existingOrderAddressAdditional = string.Empty;
    private string _existingDeliveryAddressAdditional = string.Empty;
    private bool _existingIsLocationManuallySet;
    private string _existingManualLocationAddress = string.Empty;
    private bool _existingManualLocationRequiresReview;
    private string _existingDeliveryAddressKey = string.Empty;
    private readonly List<OrderDelivery> _existingDeliveries = [];

    public ManualOrderDialogViewModel(
        Order? existingOrder = null,
        IReadOnlyList<string>? deliveryTypes = null,
        OrderType defaultOrderType = OrderType.Map)
    {
        _deliveryTypes = (deliveryTypes ?? DeliveryMethodExtensions.AllDeliveryTypeOptions)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (_deliveryTypes.Count == 0)
        {
            _deliveryTypes = DeliveryMethodExtensions.AllDeliveryTypeOptions;
        }

        _selectedDeliveryType = _deliveryTypes.FirstOrDefault(x =>
            DeliveryMethodExtensions.ResolveOrderType(x) == defaultOrderType) ?? _deliveryTypes[0];
        FilteredProductLines = CollectionViewSource.GetDefaultView(ProductLines);
        FilteredProductLines.Filter = MatchesSelectedSupplier;
        ProductLines.CollectionChanged += (_, e) =>
        {
            if (e.OldItems is not null)
                foreach (ProductLineInput line in e.OldItems) line.PropertyChanged -= OnProductWeightChanged;
            if (e.NewItems is not null)
                foreach (ProductLineInput line in e.NewItems) line.PropertyChanged += OnProductWeightChanged;
            OnPropertyChanged(nameof(ProductsTotalWeightText));
        };
        ApplyExistingOrder(existingOrder);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ProductLineInput> ProductLines { get; } = new();

    public ObservableCollection<OrderPackageInput> OrderPackages { get; } = new();

    public ObservableCollection<DeliveryNoteInput> DeliveryNotes { get; } = new();

    public ObservableCollection<DeliveryProductGroup> DeliveryProductGroups { get; } = new();

    public string ProductsTotalWeightText => $"Gesamtgewicht aller Produkte: {ProductLines.Sum(x => x.TotalWeightKg).ToString("0.##", CultureInfo.CurrentCulture)} kg";

    private void OnProductWeightChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProductLineInput.Quantity) or nameof(ProductLineInput.UnitWeightKg))
            OnPropertyChanged(nameof(ProductsTotalWeightText));
    }

    public bool HasDeliveryProductGroups => DeliveryProductGroups.Count > 0;

    public bool HasNoDeliveryProductGroups => DeliveryProductGroups.Count == 0;

    public bool HasDeliveryNotes => DeliveryNotes.Count > 0;

    public bool HasNoDeliveryNotes => DeliveryNotes.Count == 0;

    public ICollectionView FilteredProductLines { get; }

    public ObservableCollection<SupplierFilterItem> SupplierFilterItems { get; } = [];

    public string SupplierFilterToolTip
    {
        get
        {
            var selectedCount = SupplierFilterItems.Count(item => item.IsSelected);
            return selectedCount == SupplierFilterItems.Count
                ? "Lieferanten filtern"
                : $"Lieferanten filtern ({selectedCount} von {SupplierFilterItems.Count} ausgewählt)";
        }
    }

    public IReadOnlyList<string> DeliveryTypeOptions => _deliveryTypes;

    public IReadOnlyList<string> StatusOptions => Statuses;

    public IReadOnlyList<string> ProductDeliveryStatusOptions => OrderProductInfo.DeliveryStatusOptions;

    public bool IsXmlImported
    {
        get => _isXmlImported;
        private set => SetProperty(ref _isXmlImported, value);
    }

    public bool IsEditingEnabled
    {
        get => _isEditingEnabled;
        private set
        {
            if (SetProperty(ref _isEditingEnabled, value))
            {
                OnPropertyChanged(nameof(CanEditOrRemoveProductLine));
                OnPropertyChanged(nameof(CanEditDeliveryCanOccurEarlier));
                OnPropertyChanged(nameof(CanChangeSelectedProductStatus));
                OnPropertyChanged(nameof(CanCreatePackage));
            }
        }
    }

    public ProductLineInput? SelectedProductLine
    {
        get => _selectedProductLine;
        set
        {
            if (SetProperty(ref _selectedProductLine, value))
            {
                OnPropertyChanged(nameof(CanEditOrRemoveProductLine));
            }
        }
    }

    public bool CanEditOrRemoveProductLine => IsEditingEnabled && SelectedProductLine is not null;

    public bool CanChangeSelectedProductStatus => _selectedProductLines.Count > 0;

    public bool CanCreatePackage => _selectedProductLines.Count >= 2 &&
        _selectedProductLines.All(product => !product.RequiresNoVehicleSpace && !IsProductPackaged(product.PositionId));

    public string SelectedProductsSummary => _selectedProductLines.Count switch
    {
        0 => "Keine Produkte ausgewählt",
        1 => "1 Produkt ausgewählt",
        _ => $"{_selectedProductLines.Count} Produkte ausgewählt"
    };

    public string? SelectedProductDeliveryStatus
    {
        get => _selectedProductDeliveryStatus;
        set
        {
            if (!SetProperty(ref _selectedProductDeliveryStatus, value) ||
                _synchronizingSelectedProductStatus ||
                string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            ApplyDeliveryStatusToSelectedProducts(value);
        }
    }

    public void SetSelectedProductLines(IEnumerable<ProductLineInput> selectedProducts)
    {
        _selectedProductLines.Clear();
        foreach (var selected in selectedProducts)
        {
            var product = ProductLines.FirstOrDefault(x =>
                string.Equals(x.PositionId, selected.PositionId, StringComparison.OrdinalIgnoreCase));
            if (product is not null)
            {
                _selectedProductLines.Add(product);
            }
        }
        SelectedProductLine = _selectedProductLines.FirstOrDefault();

        SynchronizeSelectedProductStatus();
        OnPropertyChanged(nameof(CanChangeSelectedProductStatus));
        OnPropertyChanged(nameof(CanCreatePackage));
        OnPropertyChanged(nameof(SelectedProductsSummary));
    }

    public IReadOnlyList<ProductLineInput> GetSelectedProductsForPackage() =>
        _selectedProductLines.Where(product => !product.RequiresNoVehicleSpace && !IsProductPackaged(product.PositionId)).ToList();

    public void CreatePackage(string name, string packageType, int widthMm, int depthMm, int heightMm,
        IReadOnlyList<ProductLineInput> products, double? weightKg = null)
    {
        OrderPackages.Add(new OrderPackageInput(Guid.NewGuid().ToString("N"), name, packageType,
            widthMm, depthMm, heightMm, products, weightKg));
        RefreshPackagePresentation();
    }

    public void UpdatePackage(OrderPackageInput package, string name, string packageType,
        int widthMm, int depthMm, int heightMm, double? weightKg = null)
    {
        package.Update(name, packageType, widthMm, depthMm, heightMm, weightKg);
    }

    public void DissolvePackage(OrderPackageInput package)
    {
        OrderPackages.Remove(package);
        RefreshPackagePresentation();
    }

    private bool IsProductPackaged(string? positionId) => !string.IsNullOrWhiteSpace(positionId) &&
        OrderPackages.Any(package => package.ProductPositionIds.Contains(positionId, StringComparer.OrdinalIgnoreCase));

    private void RefreshPackagePresentation()
    {
        FilteredProductLines.Refresh();
        RebuildDeliveryProductGroups();
        OnPropertyChanged(nameof(CanCreatePackage));
    }

    public string OrderNumber
    {
        get => _orderNumber;
        set => SetProperty(ref _orderNumber, value);
    }

    public string OrderDateText
    {
        get => _orderDateText;
        set => SetProperty(ref _orderDateText, value);
    }

    public string DeliveryDateText
    {
        get => _deliveryDateText;
        set
        {
            if (!SetProperty(ref _deliveryDateText, value))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                DeliveryCanOccurEarlier = false;
            }

            OnPropertyChanged(nameof(CanEditDeliveryCanOccurEarlier));
        }
    }

    public bool CanEditDeliveryCanOccurEarlier =>
        IsEditingEnabled && !string.IsNullOrWhiteSpace(DeliveryDateText);

    public string DeliveryPeriod
    {
        get => _deliveryPeriod;
        set => SetProperty(ref _deliveryPeriod, value);
    }

    public bool DeliveryCanOccurEarlier
    {
        get => _deliveryCanOccurEarlier;
        set => SetProperty(ref _deliveryCanOccurEarlier, value);
    }

    public string OrderAddressName
    {
        get => _orderAddressName;
        set => SetProperty(ref _orderAddressName, value);
    }

    public string OrderAddressStreet
    {
        get => _orderAddressStreet;
        set => SetProperty(ref _orderAddressStreet, value);
    }

    public string OrderAddressContactPerson
    {
        get => _orderAddressContactPerson;
        set => SetProperty(ref _orderAddressContactPerson, value);
    }

    public string OrderAddressPostalCode
    {
        get => _orderAddressPostalCode;
        set => SetProperty(ref _orderAddressPostalCode, value);
    }

    public string OrderAddressHouseNumber
    {
        get => _orderAddressHouseNumber;
        set => SetProperty(ref _orderAddressHouseNumber, value);
    }

    public string OrderAddressCity
    {
        get => _orderAddressCity;
        set => SetProperty(ref _orderAddressCity, value);
    }

    public string DeliveryName
    {
        get => _deliveryName;
        set => SetProperty(ref _deliveryName, value);
    }

    public string DeliveryContactPerson
    {
        get => _deliveryContactPerson;
        set => SetProperty(ref _deliveryContactPerson, value);
    }

    public string DeliveryStreet
    {
        get => _deliveryStreet;
        set => SetProperty(ref _deliveryStreet, value);
    }

    public string DeliveryHouseNumber
    {
        get => _deliveryHouseNumber;
        set => SetProperty(ref _deliveryHouseNumber, value);
    }

    public string DeliveryPostalCode
    {
        get => _deliveryPostalCode;
        set => SetProperty(ref _deliveryPostalCode, value);
    }

    public string DeliveryCity
    {
        get => _deliveryCity;
        set => SetProperty(ref _deliveryCity, value);
    }

    public string Email
    {
        get => _email;
        set => SetProperty(ref _email, value);
    }

    public string Phone
    {
        get => _phone;
        set => SetProperty(ref _phone, value);
    }

    public string SelectedDeliveryType
    {
        get => _selectedDeliveryType;
        set
        {
            var previous = DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(_selectedDeliveryType);
            if (!SetProperty(ref _selectedDeliveryType, value))
            {
                return;
            }

            var current = DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(value);
            if (!string.Equals(previous, current, StringComparison.OrdinalIgnoreCase))
            {
                IsAlternativeDeliveryEnabled = false;
                IsSelfPickupAlternativeEnabled = false;
            }

            OnPropertyChanged(nameof(ShowAlternativeDeliveryOption));
            OnPropertyChanged(nameof(AlternativeDeliveryLabel));
            OnPropertyChanged(nameof(ShowSelfPickupAlternativeOption));
        }
    }

    public bool IsAlternativeDeliveryEnabled
    {
        get => _isAlternativeDeliveryEnabled;
        set => SetProperty(ref _isAlternativeDeliveryEnabled, value);
    }

    public bool ShowAlternativeDeliveryOption =>
        DeliveryMethodExtensions.SupportsAlternativeDelivery(SelectedDeliveryType);

    public string AlternativeDeliveryLabel =>
        DeliveryMethodExtensions.GetAlternativeDeliveryLabel(SelectedDeliveryType);

    public bool IsSelfPickupAlternativeEnabled
    {
        get => _isSelfPickupAlternativeEnabled;
        set => SetProperty(ref _isSelfPickupAlternativeEnabled, value);
    }

    public bool ShowSelfPickupAlternativeOption =>
        !string.Equals(
            DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(SelectedDeliveryType),
            DeliveryMethodExtensions.SelbstabholungLabel,
            StringComparison.OrdinalIgnoreCase);

    public string SelectedStatus
    {
        get => _selectedStatus;
        set
        {
            if (SetProperty(ref _selectedStatus, value))
            {
                OnPropertyChanged(nameof(SelectedStatusBadgeBackground));
                OnPropertyChanged(nameof(SelectedStatusBadgeBorderBrush));
                OnPropertyChanged(nameof(SelectedStatusBadgeForeground));
            }
        }
    }

    public string SelectedStatusBadgeBackground => ResolveSelectedStatusPalette().BackgroundHex;

    public string SelectedStatusBadgeBorderBrush => ResolveSelectedStatusPalette().BorderHex;

    public string SelectedStatusBadgeForeground => ResolveSelectedStatusPalette().ForegroundHex;

    public string Notes
    {
        get => _notes;
        set => SetProperty(ref _notes, value);
    }

    public string ManualTotalWeightKgText
    {
        get => _manualTotalWeightKgText;
        set => SetProperty(ref _manualTotalWeightKgText, value);
    }

    public string ManualTotalWeightInfoText
    {
        get => _manualTotalWeightInfoText;
        set => SetProperty(ref _manualTotalWeightInfoText, value);
    }

    public bool IstVorauszahlung
    {
        get => _istVorauszahlung;
        set => SetProperty(ref _istVorauszahlung, value);
    }

    public bool IstVorauszahlungBezahlt
    {
        get => _istVorauszahlungBezahlt;
        set => SetProperty(ref _istVorauszahlungBezahlt, value);
    }

    public bool IsArchived
    {
        get => _isArchived;
        set
        {
            if (SetProperty(ref _isArchived, value))
            {
                OnPropertyChanged(nameof(ArchiveToggleText));
            }
        }
    }

    public string ArchiveToggleText => IsArchived ? "Archiviert" : "Auftrag archivieren";

    public bool TryBuildOrder(out Order? order, out string error)
    {
        order = null;
        error = string.Empty;

        var id = (OrderNumber ?? string.Empty).Trim();
        var deliveryName = (DeliveryName ?? string.Empty).Trim();
        var deliveryStreet = (DeliveryStreet ?? string.Empty).Trim();
        var deliveryHouseNumber = (DeliveryHouseNumber ?? string.Empty).Trim();
        var deliveryPostalCode = (DeliveryPostalCode ?? string.Empty).Trim();
        var deliveryCity = (DeliveryCity ?? string.Empty).Trim();
        var deliveryAddressKey = BuildDeliveryAddressKey(
            deliveryStreet,
            deliveryHouseNumber,
            deliveryPostalCode,
            deliveryCity);
        var normalizedOrderDateText = (OrderDateText ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(id) ||
            string.IsNullOrWhiteSpace(deliveryName) ||
            string.IsNullOrWhiteSpace(deliveryStreet) ||
            string.IsNullOrWhiteSpace(deliveryPostalCode) ||
            string.IsNullOrWhiteSpace(deliveryCity))
        {
            error = "Bitte mindestens Auftragsnummer, Liefername und Lieferadresse ausfüllen.";
            return false;
        }

        if (!DateTime.TryParseExact(
                normalizedOrderDateText,
                "dd.MM.yyyy",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsedOrderDate))
        {
            error = Tourenplaner.CSharp.App.Resources.GermanDateUiText.InvalidOrderDate;
            return false;
        }

        var normalizedDeliveryDateText = (DeliveryDateText ?? string.Empty).Trim();
        DateOnly? deliveryDate = null;
        if (!string.IsNullOrWhiteSpace(normalizedDeliveryDateText))
        {
            if (!DateTime.TryParseExact(normalizedDeliveryDateText, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDeliveryDate))
            {
                error = Tourenplaner.CSharp.App.Resources.GermanDateUiText.InvalidDeliveryDate;
                return false;
            }

            deliveryDate = DateOnly.FromDateTime(parsedDeliveryDate);
        }

        var deliveryStreetLine = BuildStreetLine(deliveryStreet, deliveryHouseNumber);

        var products = ProductLines
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .Select(x => x.ToOrderProductInfo())
            .ToList();

        double? manualTotalWeightKg = null;
        var normalizedManualTotalWeight = (ManualTotalWeightKgText ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(normalizedManualTotalWeight))
        {
            var normalizedNumber = normalizedManualTotalWeight.Replace(',', '.');
            if (!double.TryParse(normalizedNumber, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedManualWeight) ||
                parsedManualWeight < 0)
            {
                error = "Bitte ein gültiges manuelles Gesamtgewicht eingeben.";
                return false;
            }

            manualTotalWeightKg = parsedManualWeight;
        }

        order = new Order
        {
            Id = id,
            ScheduledDate = DateOnly.FromDateTime(parsedOrderDate),
            DeliveryDate = deliveryDate,
            DeliveryPeriod = (DeliveryPeriod ?? string.Empty).Trim(),
            DeliveryCanOccurEarlier = deliveryDate.HasValue && DeliveryCanOccurEarlier,
            Type = DeliveryMethodExtensions.ResolveOrderType(SelectedDeliveryType),
            CustomerName = deliveryName,
            Address = $"{deliveryStreetLine}, {deliveryPostalCode} {deliveryCity}",
            OrderAddress = new OrderAddressInfo
            {
                Name = (OrderAddressName ?? string.Empty).Trim(),
                ContactPerson = (OrderAddressContactPerson ?? string.Empty).Trim(),
                Additional = _existingOrderAddressAdditional,
                Street = (OrderAddressStreet ?? string.Empty).Trim(),
                HouseNumber = (OrderAddressHouseNumber ?? string.Empty).Trim(),
                PostalCode = (OrderAddressPostalCode ?? string.Empty).Trim(),
                City = (OrderAddressCity ?? string.Empty).Trim()
            },
            DeliveryAddress = new DeliveryAddressInfo
            {
                Name = deliveryName,
                ContactPerson = (DeliveryContactPerson ?? string.Empty).Trim(),
                Additional = _existingDeliveryAddressAdditional,
                Street = deliveryStreet,
                HouseNumber = deliveryHouseNumber,
                PostalCode = deliveryPostalCode,
                City = deliveryCity
            },
            Email = (Email ?? string.Empty).Trim(),
            Phone = (Phone ?? string.Empty).Trim(),
            Products = products,
            Packages = OrderPackages.Select(package => package.ToOrderPackageInfo()).ToList(),
            Deliveries = _existingDeliveries.Select(delivery => new OrderDelivery
            {
                Id = delivery.Id,
                SequenceNumber = delivery.SequenceNumber,
                Status = delivery.Status,
                PlannedDeliveryDate = delivery.PlannedDeliveryDate,
                IsPlannedDeliveryDateExplicit = delivery.IsPlannedDeliveryDateExplicit,
                DeliveredAt = delivery.DeliveredAt,
                AssignedTourId = delivery.AssignedTourId,
                Notes = DeliveryNotes.FirstOrDefault(x => string.Equals(x.DeliveryId, delivery.Id, StringComparison.OrdinalIgnoreCase))?.Notes?.Trim() ?? string.Empty,
                Lines = (delivery.Lines ?? []).Select(line => new OrderDeliveryLine
                {
                    OrderProductPositionId = line.OrderProductPositionId,
                    Quantity = line.Quantity
                }).ToList()
            }).ToList(),
            ManualTotalWeightKg = manualTotalWeightKg,
            ManualTotalWeightInfo = (ManualTotalWeightInfoText ?? string.Empty).Trim(),
            DeliveryType = DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(
                (SelectedDeliveryType ?? _deliveryTypes[0]).Trim()),
            IsAlternativeDeliveryEnabled = ShowAlternativeDeliveryOption && IsAlternativeDeliveryEnabled,
            IsSelfPickupAlternativeEnabled = ShowSelfPickupAlternativeOption && IsSelfPickupAlternativeEnabled,
            OrderStatus = Order.ResolveOrderStatusFromProducts(products),
            IstVorauszahlung = IstVorauszahlung,
            IstVorauszahlungBezahlt = IstVorauszahlungBezahlt,
            Notes = (Notes ?? string.Empty).Trim(),
            AssignedTourId = _existingAssignedTourId,
            AvisoStatus = _existingAvisoStatus,
            Location = _existingLocation,
            IsLocationManuallySet = _existingIsLocationManuallySet,
            ManualLocationAddress = _existingManualLocationAddress,
            ManualLocationRequiresReview = _existingManualLocationRequiresReview ||
                                           (_existingIsLocationManuallySet &&
                                            !string.Equals(_existingDeliveryAddressKey, deliveryAddressKey, StringComparison.Ordinal)),
            IsArchived = IsArchived,
            IsXmlImported = IsXmlImported,
            XmlCreatedAtUtc = _existingXmlCreatedAtUtc,
            XmlNewOrderWasPlanned = _existingXmlNewOrderWasPlanned
        };

        var candidate = order;
        var invalidPackage = candidate.Packages.FirstOrDefault(package =>
            !Tourenplaner.CSharp.Application.Services.OrderDeliveryService.IsPackageWithinOneDelivery(candidate, package.ProductPositionIds));
        if (invalidPackage is not null)
        {
            error = $"Die Produkte des Packstücks «{invalidPackage.Name}» müssen vollständig derselben Lieferung zugeordnet sein.";
            order = null;
            return false;
        }
        return true;
    }

    public void AddProductLine(ProductLineInput line)
    {
        if (string.IsNullOrWhiteSpace(line.PositionId))
            line.PositionId = Guid.NewGuid().ToString("N");
        ProductLines.Add(line);
        RefreshSupplierFilters();
        RebuildDeliveryProductGroups();
        SelectedProductLine = line;
        RefreshSelectedStatusFromProducts();
    }

    public void UpdateSelectedProductLine(ProductLineInput line)
    {
        if (SelectedProductLine is null)
        {
            return;
        }

        var index = ProductLines.IndexOf(SelectedProductLine);
        if (index < 0)
        {
            return;
        }

        ProductLines[index] = line;
        foreach (var package in OrderPackages.Where(package => package.ProductPositionIds.Contains(
                     SelectedProductLine.PositionId, StringComparer.OrdinalIgnoreCase)))
            package.ReplaceProduct(SelectedProductLine, line);
        RefreshSupplierFilters();
        RebuildDeliveryProductGroups();
        SelectedProductLine = line;
        RefreshSelectedStatusFromProducts();
    }

    public void RemoveSelectedProductLine()
    {
        if (SelectedProductLine is null)
        {
            return;
        }

        var index = ProductLines.IndexOf(SelectedProductLine);
        foreach (var package in OrderPackages.Where(package => package.ProductPositionIds.Contains(
                     SelectedProductLine.PositionId, StringComparer.OrdinalIgnoreCase)).ToList())
            DissolvePackage(package);
        ProductLines.Remove(SelectedProductLine);
        RefreshSupplierFilters();
        RebuildDeliveryProductGroups();
        SelectedProductLine = ProductLines.ElementAtOrDefault(Math.Max(0, index - 1)) ?? ProductLines.FirstOrDefault();
        RefreshSelectedStatusFromProducts();
    }

    public void CopyOrderAddressToDeliveryAddress()
    {
        _existingDeliveryAddressAdditional = _existingOrderAddressAdditional;
        DeliveryName = (OrderAddressName ?? string.Empty).Trim();
        DeliveryContactPerson = (OrderAddressContactPerson ?? string.Empty).Trim();
        DeliveryStreet = (OrderAddressStreet ?? string.Empty).Trim();
        DeliveryHouseNumber = (OrderAddressHouseNumber ?? string.Empty).Trim();
        DeliveryPostalCode = (OrderAddressPostalCode ?? string.Empty).Trim();
        DeliveryCity = (OrderAddressCity ?? string.Empty).Trim();
    }

    public void UnlockEditing() => IsEditingEnabled = true;

    private void ApplyExistingOrder(Order? existingOrder)
    {
        if (existingOrder is null)
        {
            return;
        }

        _existingLocation = existingOrder.Location;
        _existingIsLocationManuallySet = existingOrder.IsLocationManuallySet;
        _existingManualLocationAddress = existingOrder.ManualLocationAddress;
        _existingManualLocationRequiresReview = existingOrder.ManualLocationRequiresReview;
        _existingDeliveryAddressKey = BuildDeliveryAddressKey(
            existingOrder.DeliveryAddress?.Street,
            existingOrder.DeliveryAddress?.HouseNumber,
            existingOrder.DeliveryAddress?.PostalCode,
            existingOrder.DeliveryAddress?.City);
        _existingAssignedTourId = existingOrder.AssignedTourId;
        _existingAvisoStatus = existingOrder.AvisoStatus;
        _existingOrderAddressAdditional = existingOrder.OrderAddress?.Additional ?? string.Empty;
        _existingDeliveryAddressAdditional = existingOrder.DeliveryAddress?.Additional ?? string.Empty;
        IsXmlImported = existingOrder.IsXmlImported;
        _existingXmlCreatedAtUtc = existingOrder.XmlCreatedAtUtc;
        _existingXmlNewOrderWasPlanned = existingOrder.XmlNewOrderWasPlanned;
        IsEditingEnabled = !IsXmlImported;
        OrderNumber = existingOrder.Id;
        OrderDateText = existingOrder.ScheduledDate.ToDateTime(TimeOnly.MinValue).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        DeliveryDateText = FormatNullableDeliveryDate(existingOrder.DeliveryDate);
        DeliveryPeriod = existingOrder.DeliveryPeriod;
        DeliveryCanOccurEarlier = !string.IsNullOrWhiteSpace(DeliveryDateText) && existingOrder.DeliveryCanOccurEarlier;
        OrderAddressName = existingOrder.OrderAddress?.Name ?? string.Empty;
        OrderAddressContactPerson = existingOrder.OrderAddress?.ContactPerson ?? string.Empty;
        OrderAddressStreet = existingOrder.OrderAddress?.Street ?? string.Empty;
        OrderAddressHouseNumber = existingOrder.OrderAddress?.HouseNumber ?? string.Empty;
        OrderAddressPostalCode = existingOrder.OrderAddress?.PostalCode ?? string.Empty;
        OrderAddressCity = existingOrder.OrderAddress?.City ?? string.Empty;
        DeliveryName = existingOrder.DeliveryAddress?.Name ?? existingOrder.CustomerName ?? string.Empty;
        DeliveryContactPerson = existingOrder.DeliveryAddress?.ContactPerson ?? string.Empty;
        DeliveryStreet = existingOrder.DeliveryAddress?.Street ?? string.Empty;
        DeliveryHouseNumber = existingOrder.DeliveryAddress?.HouseNumber ?? string.Empty;
        DeliveryPostalCode = existingOrder.DeliveryAddress?.PostalCode ?? string.Empty;
        DeliveryCity = existingOrder.DeliveryAddress?.City ?? string.Empty;
        Email = existingOrder.Email ?? string.Empty;
        Phone = existingOrder.Phone ?? string.Empty;
        var normalizedDeliveryType = DeliveryMethodExtensions.NormalizeDeliveryTypeLabel(existingOrder.DeliveryType);
        SelectedDeliveryType = _deliveryTypes.Any(x => string.Equals(x, normalizedDeliveryType, StringComparison.OrdinalIgnoreCase))
            ? _deliveryTypes.First(x => string.Equals(x, normalizedDeliveryType, StringComparison.OrdinalIgnoreCase))
            : _deliveryTypes[0];
        IsAlternativeDeliveryEnabled = existingOrder.IsAlternativeDeliveryEnabled && ShowAlternativeDeliveryOption;
        IsSelfPickupAlternativeEnabled = existingOrder.IsSelfPickupAlternativeEnabled && ShowSelfPickupAlternativeOption;
        Notes = existingOrder.Notes ?? string.Empty;
        _existingDeliveries.Clear();
        DeliveryNotes.Clear();
        foreach (var delivery in (existingOrder.Deliveries ?? []).OrderBy(x => x.SequenceNumber))
        {
            var copy = new OrderDelivery
            {
                Id = delivery.Id,
                SequenceNumber = delivery.SequenceNumber,
                Status = delivery.Status,
                PlannedDeliveryDate = delivery.PlannedDeliveryDate,
                IsPlannedDeliveryDateExplicit = delivery.IsPlannedDeliveryDateExplicit,
                DeliveredAt = delivery.DeliveredAt,
                AssignedTourId = delivery.AssignedTourId,
                Notes = delivery.Notes ?? string.Empty,
                Lines = (delivery.Lines ?? []).Select(line => new OrderDeliveryLine
                {
                    OrderProductPositionId = line.OrderProductPositionId,
                    Quantity = line.Quantity
                }).ToList()
            };
            _existingDeliveries.Add(copy);
            if (existingOrder.Deliveries?.Count > 1)
                DeliveryNotes.Add(new DeliveryNoteInput(copy.Id, copy.SequenceNumber, copy.Notes, true, existingOrder.Deliveries.Count));
        }
        if (_existingDeliveries.Count == 1)
        {
            var deliveryNotes = System.Text.RegularExpressions.Regex.Replace(
                _existingDeliveries[0].Notes.Trim(), @"^Lieferung\s+\d+\s*/\s*\d+\s*:\s*", string.Empty,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim();
            if (!string.IsNullOrWhiteSpace(deliveryNotes) &&
                !string.Equals(Notes.Trim(), deliveryNotes, StringComparison.Ordinal))
                Notes = string.IsNullOrWhiteSpace(Notes) ? deliveryNotes : $"{Notes.Trim()}{Environment.NewLine}{deliveryNotes}";
        }
        ManualTotalWeightKgText = existingOrder.ManualTotalWeightKg?.ToString("0.##", CultureInfo.CurrentCulture) ?? string.Empty;
        ManualTotalWeightInfoText = existingOrder.ManualTotalWeightInfo ?? string.Empty;
        IstVorauszahlung = existingOrder.IstVorauszahlung;
        IstVorauszahlungBezahlt = existingOrder.IstVorauszahlungBezahlt;
        IsArchived = existingOrder.IsArchived;

        ProductLines.Clear();
        foreach (var product in existingOrder.Products ?? [])
        {
            ProductLines.Add(ProductLineInput.FromOrderProductInfo(product));
        }

        OrderPackages.Clear();
        foreach (var package in existingOrder.Packages ?? [])
        {
            var members = ProductLines.Where(product => package.ProductPositionIds.Contains(
                product.PositionId, StringComparer.OrdinalIgnoreCase)).ToList();
            if (members.Count > 0)
                OrderPackages.Add(OrderPackageInput.FromOrderPackageInfo(package, members));
        }

        RefreshSupplierFilters();
        RebuildDeliveryProductGroups();
        RefreshSelectedStatusFromProducts();
        SelectedProductLine = ProductLines.FirstOrDefault();
    }

    private bool MatchesSelectedSupplier(object item)
    {
        if (item is not ProductLineInput product)
        {
            return true;
        }

        if (IsProductPackaged(product.PositionId)) return false;
        var supplier = (product.Supplier ?? string.Empty).Trim();
        var filterLabel = supplier.Length == 0 ? WithoutSupplierFilter : supplier;
        return SupplierFilterItems.Any(filter =>
            filter.IsSelected &&
            string.Equals(filter.Label, filterLabel, StringComparison.OrdinalIgnoreCase));
    }

    private void RebuildDeliveryProductGroups()
    {
        DeliveryProductGroups.Clear();
        if (_existingDeliveries.Count <= 1)
        {
            OnPropertyChanged(nameof(HasDeliveryProductGroups));
            OnPropertyChanged(nameof(HasNoDeliveryProductGroups));
            return;
        }

        var productsById = ProductLines
            .Where(x => !string.IsNullOrWhiteSpace(x.PositionId))
            .ToDictionary(x => x.PositionId, StringComparer.OrdinalIgnoreCase);
        var deliveries = _existingDeliveries.OrderBy(x => x.SequenceNumber).ToList();
        for (var index = 0; index < deliveries.Count; index++)
        {
            var delivery = deliveries[index];
            var productCards = (delivery.Lines ?? [])
                .Where(x => x.Quantity != 0 && productsById.TryGetValue(x.OrderProductPositionId, out var product) && MatchesSelectedSupplier(product))
                .Select(x =>
                {
                    var source = productsById[x.OrderProductPositionId];
                    var card = ProductLineInput.FromOrderProductInfo(source.ToOrderProductInfo());
                    card.Quantity = x.Quantity;
                    return card;
                })
                .ToList();
            DeliveryProductGroups.Add(new DeliveryProductGroup(
                $"Produkte Lieferung {index + 1}/{deliveries.Count}",
                delivery.Status == OrderDeliveryStatus.Delivered ? "Geliefert" : "Offen",
                delivery.Status == OrderDeliveryStatus.Delivered,
                productCards));
        }
        OnPropertyChanged(nameof(HasDeliveryProductGroups));
        OnPropertyChanged(nameof(HasNoDeliveryProductGroups));
    }

    private void RefreshSupplierFilters()
    {
        var previousSelections = SupplierFilterItems.ToDictionary(
            item => item.Label,
            item => item.IsSelected,
            StringComparer.OrdinalIgnoreCase);
        var suppliers = ProductLines
            .Select(product => (product.Supplier ?? string.Empty).Trim())
            .Where(supplier => supplier.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(supplier => supplier, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        SupplierFilterItems.Clear();
        foreach (var supplier in suppliers)
        {
            SupplierFilterItems.Add(CreateSupplierFilterItem(
                supplier,
                !previousSelections.TryGetValue(supplier, out var wasSelected) || wasSelected));
        }

        if (ProductLines.Any(product => string.IsNullOrWhiteSpace(product.Supplier)))
        {
            SupplierFilterItems.Add(CreateSupplierFilterItem(
                WithoutSupplierFilter,
                !previousSelections.TryGetValue(WithoutSupplierFilter, out var wasSelected) || wasSelected));
        }

        FilteredProductLines.Refresh();
        OnPropertyChanged(nameof(SupplierFilterToolTip));
    }

    private SupplierFilterItem CreateSupplierFilterItem(string label, bool isSelected)
    {
        return new SupplierFilterItem(label, isSelected, () =>
        {
            FilteredProductLines.Refresh();
            RebuildDeliveryProductGroups();
            OnPropertyChanged(nameof(SupplierFilterToolTip));
        });
    }

    private void RefreshSelectedStatusFromProducts()
    {
        var products = ProductLines
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .Select(x => x.ToOrderProductInfo());

        SelectedStatus = Order.ResolveOrderStatusFromProducts(products);
    }

    private void SynchronizeSelectedProductStatus()
    {
        var statuses = _selectedProductLines
            .Select(product => OrderProductInfo.NormalizeDeliveryStatus(product.DeliveryStatus))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _synchronizingSelectedProductStatus = true;
        try
        {
            SelectedProductDeliveryStatus = statuses.Count == 1 ? statuses[0] : null;
        }
        finally
        {
            _synchronizingSelectedProductStatus = false;
        }
    }

    private void ApplyDeliveryStatusToSelectedProducts(string deliveryStatus)
    {
        var normalized = OrderProductInfo.NormalizeDeliveryStatus(deliveryStatus);
        foreach (var product in _selectedProductLines.ToList())
        {
            product.DeliveryStatus = normalized;
        }

        RefreshSelectedStatusFromProducts();
        SynchronizeSelectedProductStatus();
        RebuildDeliveryProductGroups();
    }

    private static string FormatNullableDeliveryDate(DateOnly? deliveryDate)
    {
        return !deliveryDate.HasValue || deliveryDate.Value == DateOnly.MinValue
            ? string.Empty
            : deliveryDate.Value.ToDateTime(TimeOnly.MinValue).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    }

    private OrderStatusPalette ResolveSelectedStatusPalette()
    {
        var products = ProductLines
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .Select(x => x.ToOrderProductInfo())
            .ToList();

        var order = new Order
        {
            OrderStatus = SelectedStatus,
            Products = products
        };

        return OrderStatusDisplayPalette.Resolve(order);
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private static string BuildStreetLine(string? street, string? houseNumber)
    {
        return string.Join(" ", new[]
        {
            (street ?? string.Empty).Trim(),
            (houseNumber ?? string.Empty).Trim()
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
    }

    private static string BuildDeliveryAddressKey(
        string? street,
        string? houseNumber,
        string? postalCode,
        string? city)
    {
        var value = string.Join(" ", new[] { street, houseNumber, postalCode, city }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        return SwissAddressNormalization.NormalizeForComparison(value)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
    }
}

public sealed class SupplierFilterItem : INotifyPropertyChanged
{
    private readonly Action _selectionChanged;
    private bool _isSelected;

    public SupplierFilterItem(string label, bool isSelected, Action selectionChanged)
    {
        Label = label;
        _isSelected = isSelected;
        _selectionChanged = selectionChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Label { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            _selectionChanged();
        }
    }
}

public sealed class DeliveryNoteInput : INotifyPropertyChanged
{
    private string _notes;
    private readonly bool _isPartialDelivery;
    private readonly int _totalDeliveries;

    public DeliveryNoteInput(string deliveryId, int sequenceNumber, string notes, bool isPartialDelivery = false, int totalDeliveries = 2)
    {
        DeliveryId = deliveryId;
        SequenceNumber = sequenceNumber;
        _notes = Tourenplaner.CSharp.Application.Services.OrderDeliveryService.RemoveLegacyDeliveryNotePrefix(notes);
        _isPartialDelivery = isPartialDelivery;
        _totalDeliveries = totalDeliveries;
    }

    public string DeliveryId { get; }
    public int SequenceNumber { get; }
    public string Heading => _isPartialDelivery ? $"Notizen Lieferung {SequenceNumber}/{_totalDeliveries}" : "Notizen";
    public string Notes
    {
        get => _notes;
        set
        {
            var normalized = value ?? string.Empty;
            if (_notes == normalized) return;
            _notes = normalized;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Notes)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record DeliveryProductGroup(
    string Heading,
    string Status,
    bool IsDelivered,
    IReadOnlyList<ProductLineInput> ProductLines);

public sealed class OrderPackageInput : INotifyPropertyChanged
{
    private string _name;
    private string _packageType;
    private int _widthMm;
    private int _depthMm;
    private int _heightMm;

    public OrderPackageInput(string id, string name, string packageType, int widthMm, int depthMm,
        int heightMm, IEnumerable<ProductLineInput> products, double? weightKg = null)
    {
        Id = id;
        _name = name;
        _packageType = packageType;
        _widthMm = widthMm;
        _depthMm = depthMm;
        _heightMm = heightMm;
        WeightKg = weightKg;
        Products = new ObservableCollection<ProductLineInput>(products);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Id { get; }
    public string Name => _name;
    public string PackageType => _packageType;
    public int WidthMm => _widthMm;
    public int DepthMm => _depthMm;
    public int HeightMm => _heightMm;
    public double? WeightKg { get; private set; }
    public ObservableCollection<ProductLineInput> Products { get; }
    public IReadOnlyList<string> ProductPositionIds => Products.Select(product => product.PositionId).ToList();
    public string Heading => $"{(string.IsNullOrWhiteSpace(PackageType) ? "Packstück" : PackageType)}: {Name}";
    public string Summary => $"{WidthMm} × {DepthMm}{(HeightMm > 0 ? $" × {HeightMm}" : string.Empty)} mm · {Products.Count} Produkte · {(WeightKg ?? Products.Sum(product => product.TotalWeightKg)):0.##} kg";

    public void Update(string name, string packageType, int widthMm, int depthMm, int heightMm, double? weightKg = null)
    {
        _name = name; _packageType = packageType; _widthMm = widthMm; _depthMm = depthMm; _heightMm = heightMm;
        WeightKg = weightKg;
        foreach (var property in new[] { nameof(Name), nameof(PackageType), nameof(WidthMm), nameof(DepthMm), nameof(HeightMm), nameof(Heading), nameof(Summary) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    public void ReplaceProduct(ProductLineInput oldProduct, ProductLineInput newProduct)
    {
        var index = Products.IndexOf(oldProduct);
        if (index >= 0) Products[index] = newProduct;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProductPositionIds)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
    }

    public OrderPackageInfo ToOrderPackageInfo() => new()
    {
        Id = Id, Name = Name, PackageType = PackageType, WidthMm = WidthMm, DepthMm = DepthMm,
        HeightMm = HeightMm, WeightKg = WeightKg, ProductPositionIds = ProductPositionIds.ToList()
    };

    public static OrderPackageInput FromOrderPackageInfo(OrderPackageInfo package, IEnumerable<ProductLineInput> products) =>
        new(package.Id, package.Name, package.PackageType, package.WidthMm, package.DepthMm, package.HeightMm, products, package.WeightKg);
}

public sealed class ProductLineInput : INotifyPropertyChanged
{
    public string PositionId { get; set; } = string.Empty;
    public string ExternalPositionId { get; set; } = string.Empty;
    private string _name = string.Empty;
    private string _supplier = string.Empty;
    private string _expectedDelivery = string.Empty;
    private int _quantity = 1;
    private double _unitWeightKg;
    private string _dimensions = string.Empty;
    private double? _effectiveUnitWeightKg;
    private string _effectiveDimensions = string.Empty;
    private string _deliveryStatus = OrderProductInfo.DefaultDeliveryStatus;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
            {
                OnPropertyChanged(nameof(TotalWeightKg));
                OnPropertyChanged(nameof(TotalWeightKgRoundedUp));
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    public string Supplier
    {
        get => _supplier;
        set
        {
            if (SetProperty(ref _supplier, value))
            {
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(HasSupplier));
            }
        }
    }

    public string ExpectedDelivery
    {
        get => _expectedDelivery;
        set
        {
            if (SetProperty(ref _expectedDelivery, value))
            {
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(DisplayExpectedDelivery));
                OnPropertyChanged(nameof(HasExpectedDelivery));
            }
        }
    }

    public int Quantity
    {
        get => _quantity;
        set
        {
            var normalized = OrderProductInfo.NormalizeQuantity(value);
            if (SetProperty(ref _quantity, normalized))
            {
                OnPropertyChanged(nameof(TotalWeightKg));
                OnPropertyChanged(nameof(TotalWeightKgRoundedUp));
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(DisplayTitle));
                OnPropertyChanged(nameof(TotalLine));
            }
        }
    }

    public double UnitWeightKg
    {
        get => _unitWeightKg;
        set
        {
            var normalized = Math.Max(0d, value);
            if (SetProperty(ref _unitWeightKg, normalized))
            {
                OnPropertyChanged(nameof(TotalWeightKg));
                OnPropertyChanged(nameof(UnitWeightKgRoundedUp));
                OnPropertyChanged(nameof(TotalWeightKgRoundedUp));
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(WeightLine));
                OnPropertyChanged(nameof(TotalLine));
            }
        }
    }

    public string Dimensions
    {
        get => _dimensions;
        set
        {
            if (SetProperty(ref _dimensions, value))
            {
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(DimensionsLine));
                OnPropertyChanged(nameof(HasDimensions));
            }
        }
    }

    public double? EffectiveUnitWeightKg
    {
        get => _effectiveUnitWeightKg;
        set => SetProperty(ref _effectiveUnitWeightKg, value is >= 0 ? value : null);
    }

    public bool RequiresNoVehicleSpace { get; set; }

    public string EffectiveDimensions
    {
        get => _effectiveDimensions;
        set => SetProperty(ref _effectiveDimensions, value ?? string.Empty);
    }

    public string DeliveryStatus
    {
        get => _deliveryStatus;
        set
        {
            var normalized = OrderProductInfo.NormalizeDeliveryStatus(value);
            if (SetProperty(ref _deliveryStatus, normalized))
            {
                OnPropertyChanged(nameof(Summary));
                OnPropertyChanged(nameof(StatusBorderColor));
                OnPropertyChanged(nameof(StatusBackgroundColor));
                OnPropertyChanged(nameof(DisplayExpectedDelivery));
                OnPropertyChanged(nameof(HasExpectedDelivery));
            }
        }
    }

    public double TotalWeightKg => Quantity * UnitWeightKg;

    public double UnitWeightKgRoundedUp => Math.Ceiling(UnitWeightKg * 100d) / 100d;

    public double TotalWeightKgRoundedUp => Math.Ceiling(TotalWeightKg * 100d) / 100d;

    public string DisplayTitle => $"{OrderProductInfo.NormalizeQuantity(Quantity)}x {(Name ?? string.Empty).Trim()}";

    public string DisplayExpectedDelivery => OrderProductInfo.ShouldShowExpectedDelivery(ExpectedDelivery, DeliveryStatus)
        ? (ExpectedDelivery ?? string.Empty).Trim()
        : string.Empty;

    public string DimensionsLine => string.IsNullOrWhiteSpace(Dimensions)
        ? string.Empty
        : $"Masse: {Dimensions.Trim()}";

    public string WeightLine => $"{UnitWeightKgRoundedUp.ToString("0.##", CultureInfo.CurrentCulture)} kg/Stk";

    public string TotalLine => $"Gesamt: {TotalWeightKgRoundedUp.ToString("0.##", CultureInfo.CurrentCulture)} kg";

    public bool HasSupplier => !string.IsNullOrWhiteSpace(Supplier);

    public bool HasExpectedDelivery => !string.IsNullOrWhiteSpace(DisplayExpectedDelivery);

    public bool HasDimensions => !string.IsNullOrWhiteSpace(DimensionsLine);

    public string StatusBorderColor => ProductStatusVisualService.ResolveBorderColor(DeliveryStatus);

    public string StatusBackgroundColor => ProductStatusVisualService.ResolveBackgroundColor(DeliveryStatus);

    public string Summary => OrderProductFormatter.BuildDetails([ToOrderProductInfo()]);

    public OrderProductInfo ToOrderProductInfo()
    {
        return new OrderProductInfo
        {
            PositionId = string.IsNullOrWhiteSpace(PositionId) ? Guid.NewGuid().ToString("N") : PositionId,
            ExternalPositionId = ExternalPositionId,
            Name = (Name ?? string.Empty).Trim(),
            Supplier = (Supplier ?? string.Empty).Trim(),
            ExpectedDelivery = (ExpectedDelivery ?? string.Empty).Trim(),
            Quantity = OrderProductInfo.NormalizeQuantity(Quantity),
            UnitWeightKg = Math.Max(0d, UnitWeightKg),
            WeightKg = OrderProductInfo.NormalizeQuantity(Quantity) * Math.Max(0d, UnitWeightKg),
            Dimensions = (Dimensions ?? string.Empty).Trim(),
            EffectiveUnitWeightKg = EffectiveUnitWeightKg,
            RequiresNoVehicleSpace = RequiresNoVehicleSpace,
            EffectiveDimensions = (EffectiveDimensions ?? string.Empty).Trim(),
            DeliveryStatus = OrderProductInfo.NormalizeDeliveryStatus(DeliveryStatus)
        };
    }

    public static ProductLineInput FromOrderProductInfo(OrderProductInfo product)
    {
        return new ProductLineInput
        {
            PositionId = product.PositionId,
            ExternalPositionId = product.ExternalPositionId,
            Name = product.Name ?? string.Empty,
            Supplier = product.Supplier ?? string.Empty,
            ExpectedDelivery = product.ExpectedDelivery ?? string.Empty,
            Quantity = OrderProductInfo.NormalizeQuantity(product.Quantity),
            UnitWeightKg = OrderProductFormatter.ResolveUnitWeightKg(product),
            Dimensions = product.Dimensions ?? string.Empty,
            EffectiveUnitWeightKg = product.EffectiveUnitWeightKg,
            RequiresNoVehicleSpace = product.RequiresNoVehicleSpace,
            EffectiveDimensions = product.EffectiveDimensions ?? string.Empty,
            DeliveryStatus = OrderProductInfo.NormalizeDeliveryStatus(product.DeliveryStatus)
        };
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}



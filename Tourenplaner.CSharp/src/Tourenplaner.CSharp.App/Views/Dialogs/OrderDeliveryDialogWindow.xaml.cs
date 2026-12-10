using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.Application.Services;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.App.Views.Dialogs;

public partial class OrderDeliveryDialogWindow : Window
{
    public OrderDeliveryDialogWindow(Order order)
    {
        InitializeComponent();
        ViewModel = new OrderDeliveryDialogViewModel(order);
        DataContext = ViewModel;
        UnsavedChangesGuard.Attach(this, () => UnsavedChangesGuard.Capture(ViewModel, ViewModel.Lines.Select(x => UnsavedChangesGuard.Capture(x)).ToArray()), () => DialogResult == true);
    }

    public OrderDeliveryDialogViewModel ViewModel { get; }
    public IReadOnlyList<OrderDeliveryLine>? ResultLines { get; private set; }
    public DateOnly? Delivery1PlannedDate { get; private set; }
    public DateOnly? Delivery2PlannedDate { get; private set; }
    public string Delivery1Notes { get; private set; } = string.Empty;
    public string Delivery2Notes { get; private set; } = string.Empty;

    private void OnCancel(object sender, RoutedEventArgs e) { DialogResult = false; }
    private void OnTogglePackage(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeliveryPackageInput package })
            package.IsExpanded = !package.IsExpanded;
    }
    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.TryBuild(out var lines, out var error))
        {
            AppMessageBox.Show(this, error, "Eingabe prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ResultLines = lines;
        Delivery1PlannedDate = ViewModel.Delivery1PlannedDate.HasValue ? DateOnly.FromDateTime(ViewModel.Delivery1PlannedDate.Value) : null;
        Delivery2PlannedDate = ViewModel.Delivery2PlannedDate.HasValue ? DateOnly.FromDateTime(ViewModel.Delivery2PlannedDate.Value) : null;
        Delivery1Notes = ViewModel.Delivery1Notes;
        Delivery2Notes = ViewModel.Delivery2Notes;
        DialogResult = true;
    }
}

public sealed class OrderDeliveryDialogViewModel : INotifyPropertyChanged
{
    private readonly Order _order;

    public OrderDeliveryDialogViewModel(Order order)
    {
        _order = order;
        var service = new OrderDeliveryService();
        var remaining = service.GetRemainingQuantities(order);
        Lines = new ObservableCollection<OrderDeliveryLineInput>(order.Products
            .Where(x => !string.IsNullOrWhiteSpace(x.Name) && remaining.GetValueOrDefault(x.PositionId) != 0)
            .Select(x => new OrderDeliveryLineInput(x.PositionId, x.Name, OrderProductInfo.NormalizeQuantity(x.Quantity), remaining[x.PositionId])));
        var orderPackages = order.Packages ?? [];
        var packageCountByPosition = orderPackages.SelectMany(package =>
                package.ProductPositionIds.Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var packages = new List<DeliveryPackageInput>();
        foreach (var package in orderPackages)
        {
            var ids = package.ProductPositionIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var members = Lines.Where(line => ids.Contains(line.PositionId)).ToList();
            if (members.Count == 0) continue;
            var unavailableReason = ids.Any(id => packageCountByPosition[id] > 1)
                ? "Mindestens ein Produkt gehört zu mehreren Packstücken. Bitte prüfe die Packstücke im Auftrag."
                : members.Count != ids.Count || members.Any(line => line.OrderedQuantity != line.RemainingQuantity)
                    ? "Das Packstück ist nicht mehr vollständig verfügbar. Bitte prüfe die bisherige Lieferaufteilung."
                    : string.Empty;
            packages.Add(new DeliveryPackageInput(package, members, unavailableReason, order.Products));
        }
        Packages = packages;
        LooseLines = Lines.Where(line => !packageCountByPosition.ContainsKey(line.PositionId)).ToList();
        foreach (var line in Lines) line.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not (nameof(OrderDeliveryLineInput.Quantity) or nameof(OrderDeliveryLineInput.IsSelected))) return;
            PropertyChanged?.Invoke(this, new(nameof(Summary)));
            PropertyChanged?.Invoke(this, new(nameof(PackageConflict)));
        };
        Delivery1PlannedDate = order.DeliveryDate?.ToDateTime(TimeOnly.MinValue);
        Delivery2PlannedDate = order.DeliveryDate?.ToDateTime(TimeOnly.MinValue);
        Delivery1Notes = order.Notes ?? string.Empty;
        Delivery2Notes = order.Notes ?? string.Empty;
    }
    public ObservableCollection<OrderDeliveryLineInput> Lines { get; }
    public IReadOnlyList<OrderDeliveryLineInput> LooseLines { get; }
    public IReadOnlyList<DeliveryPackageInput> Packages { get; }
    public bool HasPackages => Packages.Count > 0;
    public bool HasLooseLines => LooseLines.Count > 0;
    public DateTime? Delivery1PlannedDate { get; set; }
    public DateTime? Delivery2PlannedDate { get; set; }
    public string Delivery1Notes { get; set; } = string.Empty;
    public string Delivery2Notes { get; set; } = string.Empty;
    public string Summary => $"Ausgewählte Menge: {Lines.Sum(x => x.Quantity)}";
    public string PackageConflict
    {
        get
        {
            var selected = Lines.Where(line => line.IsSelected && line.Quantity != 0)
                .ToDictionary(line => line.PositionId, StringComparer.OrdinalIgnoreCase);
            var conflicts = (_order.Packages ?? []).Where(package =>
                package.ProductPositionIds.Any(selected.ContainsKey) &&
                package.ProductPositionIds.Any(id => !selected.TryGetValue(id, out var line) || line.Quantity != line.OrderedQuantity));
            return string.Join(Environment.NewLine, conflicts.Select(package =>
                $"«{package.Name}» zusammen lassen: " + string.Join(", ", _order.Products
                    .Where(product => package.ProductPositionIds.Contains(product.PositionId, StringComparer.OrdinalIgnoreCase))
                    .Select(product => $"{OrderProductInfo.NormalizeQuantity(product.Quantity)} × {product.Name}"))));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool TryBuild(out IReadOnlyList<OrderDeliveryLine> lines, out string error)
    {
        error = string.Empty;
        if (Lines.Any(x => x.IsSelected && (!x.HasValidQuantity || x.Quantity == 0 || !OrderDeliveryService.IsQuantityWithinAvailable(x.Quantity, x.RemainingQuantity))))
        {
            lines = [];
            error = "Eine Liefermenge liegt ausserhalb der verfügbaren Restmenge.";
            return false;
        }
        lines = Lines.Where(x => x.IsSelected && x.Quantity != 0).Select(x => new OrderDeliveryLine { OrderProductPositionId = x.PositionId, Quantity = x.Quantity }).ToList();
        if (lines.Count == 0)
        {
            error = "Bitte mindestens eine Menge für diese Lieferung eingeben.";
            return false;
        }
        if (PackageConflict.Length > 0)
        {
            lines = [];
            error = PackageConflict;
            return false;
        }
        return true;
    }
}

public sealed class DeliveryPackageInput : INotifyPropertyChanged
{
    private readonly IReadOnlyList<OrderDeliveryLineInput> _lines;
    private bool _isExpanded;

    public DeliveryPackageInput(OrderPackageInfo package, IReadOnlyList<OrderDeliveryLineInput> lines,
        string unavailableReason, IEnumerable<OrderProductInfo> products)
    {
        _lines = lines;
        UnavailableReason = unavailableReason;
        var members = products.Where(product => package.ProductPositionIds.Contains(product.PositionId,
            StringComparer.OrdinalIgnoreCase)).ToList();
        Products = members.Select(product => $"{OrderProductInfo.NormalizeQuantity(product.Quantity)} × {product.Name}").ToList();
        Heading = string.IsNullOrWhiteSpace(package.PackageType) ? package.Name : $"{package.PackageType}: {package.Name}";
        Dimensions = $"{package.WidthMm} × {package.DepthMm}{(package.HeightMm > 0 ? $" × {package.HeightMm}" : "")} mm";
        var weight = package.WeightKg ?? members.Sum(product => OrderProductFormatter.ResolveUnitWeightKg(product) *
            OrderProductInfo.NormalizeQuantity(product.Quantity));
        ProductSummary = $"{members.Count} Produkte · {weight:0.##} kg";
    }

    public string Heading { get; }
    public string Dimensions { get; }
    public string ProductSummary { get; }
    public IReadOnlyList<string> Products { get; }
    public bool CanSelect => UnavailableReason.Length == 0;
    public string UnavailableReason { get; }
    public bool IsSelected
    {
        get => _lines.All(line => line.IsSelected);
        set
        {
            if (!CanSelect) return;
            foreach (var line in _lines) line.IsSelected = value;
            PropertyChanged?.Invoke(this, new(nameof(IsSelected)));
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
            PropertyChanged?.Invoke(this, new(nameof(ExpandGlyph)));
        }
    }
    public string ExpandGlyph => IsExpanded ? "▾" : "▸";
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class OrderDeliveryLineInput : INotifyPropertyChanged
{
    private int _quantity;
    private bool _isSelected;
    private string _quantityText = "0";
    public OrderDeliveryLineInput(string positionId, string name, int orderedQuantity, int remainingQuantity)
    { PositionId = positionId; Name = name; OrderedQuantity = orderedQuantity; RemainingQuantity = remainingQuantity; }
    public string PositionId { get; }
    public string Name { get; }
    public int OrderedQuantity { get; }
    public int RemainingQuantity { get; }
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            if (value && Quantity == 0) QuantityText = RemainingQuantity.ToString();
            if (!value) QuantityText = "0";
            PropertyChanged?.Invoke(this, new(nameof(IsSelected)));
        }
    }
    public string QuantityText
    {
        get => _quantityText;
        set
        {
            var next = value ?? string.Empty;
            if (_quantityText == next) return;
            _quantityText = next;
            _quantity = int.TryParse(next, out var parsed) ? parsed : 0;
            PropertyChanged?.Invoke(this, new(nameof(QuantityText)));
            PropertyChanged?.Invoke(this, new(nameof(Quantity)));
            PropertyChanged?.Invoke(this, new(nameof(HasValidQuantity)));
        }
    }
    public int Quantity { get => _quantity; private set => QuantityText = value.ToString(); }
    public bool HasValidQuantity => int.TryParse(QuantityText, out _);
    public event PropertyChangedEventHandler? PropertyChanged;
}

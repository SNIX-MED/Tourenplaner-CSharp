using System.Collections.Specialized;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Globalization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Tourenplaner.CSharp.App.Services;
using Tourenplaner.CSharp.App.ViewModels.Sections;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.App.Views.Sections;

public partial class KarteSectionView : UserControl
{
    [Flags]
    private enum MapRefreshOperation
    {
        None = 0,
        Markers = 1 << 0,
        Route = 1 << 1,
        MarkerSelection = 1 << 2,
        RouteSelection = 1 << 3,
        PinInfoCardsVisibility = 1 << 4,
        PinInfoCardScale = 1 << 5,
        PinInfoCardZoomBehavior = 1 << 6,
        DetailsToggle = 1 << 7,
        PlannedTourOverlayHighlight = 1 << 8,
        TemporarySearchPin = 1 << 9,
        SpeedLimitBadge = 1 << 10,
        RouteWithoutAutoCenter = 1 << 11,
        PinInfoCardHoverBehavior = 1 << 12,
        NewXmlOrdersFocus = 1 << 13,
        PreserveViewport = 1 << 14
    }

    private static readonly GridLength DefaultRoutePanelWidth = new(460d, GridUnitType.Pixel);
    private static readonly GridLength DefaultDetailsPanelWidth = new(390d, GridUnitType.Pixel);
    private static readonly GridLength HiddenDetailsPanelWidth = new(0d, GridUnitType.Pixel);
    private const int DataRefreshDebounceMilliseconds = 45;
    private const int UiRefreshDebounceMilliseconds = 12;
    private const int TourOverviewDoubleClickDelayMilliseconds = 500;
    private const int PinInfoCardScaleScriptThrottleMilliseconds = 16;
    private const double DetailsPanelMinWidthExpanded = 280d;
    private const double RouteDragAutoScrollEdgeSize = 72d;
    private const double RouteDragAutoScrollMaximumStep = 18d;
    private bool _viewInitialized;
    private bool _mapReady;
    private bool _mapScriptReady;
    private bool _hasAutoCenteredRouteForCurrentMapDocument;
    private long _suppressAutomaticMapFocusUntilTick;
    private INotifyPropertyChanged? _vmNotifier;
    private INotifyCollectionChanged? _ordersCollection;
    private INotifyCollectionChanged? _routeCollection;
    private bool _suppressSelectionSync;
    private GridLength _lastDetailsPanelWidth = DefaultDetailsPanelWidth;
    private Point? _routeGridDragStart;
    private RouteDragPayload? _routeGridDragItem;
    private ListBoxItem? _routeDragSourceContainer;
    private double _routeDragSourceOriginalOpacity = 1d;
    private AdornerLayer? _routeDragAdornerLayer;
    private RouteDragAdorner? _routeDragAdorner;
    private DispatcherTimer? _routeDragAutoScrollTimer;
    private double _routeDragAutoScrollVelocity;
    private int _mapRefreshRevision;
    private CancellationTokenSource? _tourOverviewDeselectCts;
    private bool _isMapRefreshLoopRunning;
    private MapRefreshOperation _pendingMapRefresh;
    private int _consecutiveMapRefreshFailures;
    private bool _mapRecoveryInProgress;
    private CancellationTokenSource? _pinInfoCardScaleThrottleCts;
    private double _pendingPinInfoCardScale = 1.0d;
    private double _lastAppliedPinInfoCardScale = double.NaN;
    private int _lastFocusedTemporarySearchPinRevision = -1;
    private string? _lastCompanyMarkerPayloadJson;
    private readonly WebViewRouteExportService _routeExportService = new();

    private sealed record RouteDragPayload(string SourceOrderId, bool IsPauseBlock);

    private sealed class RouteDragAdorner : Adorner
    {
        private const double PreviewScale = 0.72d;
        private const double MaximumPreviewWidth = 280d;
        private readonly ImageSource _snapshot;
        private readonly Size _size;
        private Point _position;

        public RouteDragAdorner(UIElement adornedElement, ImageSource snapshot, Size size)
            : base(adornedElement)
        {
            _snapshot = snapshot;
            var scale = Math.Min(PreviewScale, MaximumPreviewWidth / Math.Max(1d, size.Width));
            _size = new Size(size.Width * scale, size.Height * scale);
            IsHitTestVisible = false;
            Opacity = 0.92d;
            Effect = new DropShadowEffect
            {
                BlurRadius = 18d,
                ShadowDepth = 5d,
                Direction = 270d,
                Opacity = 0.28d,
                Color = Colors.Black
            };
        }

        public void UpdatePosition(Point position)
        {
            _position = position;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var rect = new Rect(
                _position.X - (_size.Width / 2d),
                _position.Y - (_size.Height / 2d),
                _size.Width,
                _size.Height);
            drawingContext.DrawRoundedRectangle(
                new ImageBrush(_snapshot) { Stretch = Stretch.Fill },
                null,
                rect,
                10d,
                10d);
        }
    }

    public KarteSectionView()
    {
        try
        {
            InitializeComponent();
            _viewInitialized = true;
        }
        catch (Exception ex)
        {
            _viewInitialized = false;
            Content = new Border
            {
                Margin = new Thickness(16),
                Padding = new Thickness(12),
                BorderBrush = System.Windows.Media.Brushes.IndianRed,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"Karte konnte nicht initialisiert werden: {ex.Message}"
                }
            };
        }

        if (!_viewInitialized)
        {
            return;
        }

        Loaded += OnLoaded;
        DataContextChanged += OnDataContextChanged;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_viewInitialized)
        {
            return;
        }

        try
        {
            await EnsureMapInitializedAsync();
            QueueMapRefresh(MapRefreshOperation.Markers);
        }
        catch
        {
            MapWebView.Visibility = Visibility.Collapsed;
            MapFallbackNotice.Visibility = Visibility.Visible;
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_viewInitialized)
        {
            return;
        }

        if (_vmNotifier is not null)
        {
            _vmNotifier.PropertyChanged -= OnViewModelPropertyChanged;
        }

        if (_ordersCollection is not null)
        {
            _ordersCollection.CollectionChanged -= OnOrdersCollectionChanged;
        }
        if (_routeCollection is not null)
        {
            _routeCollection.CollectionChanged -= OnRouteCollectionChanged;
        }

        if (e.OldValue is KarteSectionViewModel oldVm)
        {
            oldVm.PdfExportHandler = null;
        }

        if (DataContext is KarteSectionViewModel vm)
        {
            _vmNotifier = vm;
            _vmNotifier.PropertyChanged += OnViewModelPropertyChanged;
            _ordersCollection = vm.MapOrders;
            _ordersCollection.CollectionChanged += OnOrdersCollectionChanged;
            _routeCollection = vm.RouteStops;
            _routeCollection.CollectionChanged += OnRouteCollectionChanged;
            vm.PdfExportHandler = ExportRoutePdfAsync;
            ApplyDetailsPanelLayout(vm);
        }

        QueueMapRefresh(MapRefreshOperation.Markers | MapRefreshOperation.Route, DataRefreshDebounceMilliseconds);
    }

    private void OnOrdersCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        QueueMapRefresh(MapRefreshOperation.Markers, DataRefreshDebounceMilliseconds);
    }

    private void OnRouteCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        QueueMapRefresh(MapRefreshOperation.Markers | MapRefreshOperation.RouteWithoutAutoCenter, DataRefreshDebounceMilliseconds);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_viewInitialized)
        {
            return;
        }

        if (e.PropertyName == nameof(KarteSectionViewModel.SelectedOrder) && !_suppressSelectionSync)
        {
            if (DataContext is KarteSectionViewModel routeVm &&
                routeVm.SelectedRouteStop is { IsLegSelected: true })
            {
                QueueMapRefresh(MapRefreshOperation.MarkerSelection | MapRefreshOperation.RouteSelection);
            }
            else
            {
                QueueMapRefresh(MapRefreshOperation.MarkerSelection);
            }
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.SearchFocusRevision))
        {
            QueueMapRefresh(MapRefreshOperation.MarkerSelection, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.NewXmlFocusRevision))
        {
            QueueMapRefresh(MapRefreshOperation.Markers | MapRefreshOperation.NewXmlOrdersFocus, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.SelectedRouteStop))
        {
            QueueMapRefresh(MapRefreshOperation.MarkerSelection | MapRefreshOperation.RouteSelection);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.RouteStops))
        {
            QueueMapRefresh(MapRefreshOperation.RouteWithoutAutoCenter, DataRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.SelectedTourOverviewItem))
        {
            QueueMapRefresh(MapRefreshOperation.PlannedTourOverlayHighlight, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.DetailSelectedProductStatus) ||
                 e.PropertyName == nameof(KarteSectionViewModel.DetailSelectedStatus) ||
                 e.PropertyName == nameof(KarteSectionViewModel.DetailOrderStatus) ||
                 e.PropertyName == nameof(KarteSectionViewModel.DetailSelectedAvisoStatus) ||
                 e.PropertyName == nameof(KarteSectionViewModel.DetailAvisoStatus))
        {
            SuppressAutomaticMapFocus();
            QueueMapRefresh(MapRefreshOperation.Markers | MapRefreshOperation.RouteWithoutAutoCenter, DataRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.RouteGeometryPoints))
        {
            QueueMapRefresh(MapRefreshOperation.RouteWithoutAutoCenter, DataRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.RouteVisualRevision))
        {
            QueueMapRefresh(MapRefreshOperation.RouteWithoutAutoCenter, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.IsAllPlannedToursVisible) ||
                 e.PropertyName == nameof(KarteSectionViewModel.PlannedTourOverlayRevision))
        {
            QueueMapRefresh(MapRefreshOperation.RouteWithoutAutoCenter, DataRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.SelectedBatchOrderCount))
        {
            QueueMapRefresh(MapRefreshOperation.Markers, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.PlannedTourOverlayHighlightTourId))
        {
            QueueMapRefresh(MapRefreshOperation.PlannedTourOverlayHighlight, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.ArePinInfoCardsVisible))
        {
            QueueMapRefresh(MapRefreshOperation.PinInfoCardsVisibility, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.PinInfoCardScale))
        {
            QueueMapRefresh(MapRefreshOperation.PinInfoCardScale, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.PinInfoCardZoomBehaviorStrength))
        {
            QueueMapRefresh(MapRefreshOperation.PinInfoCardZoomBehavior, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.MapOpenPinInfoCardOnHover))
        {
            QueueMapRefresh(MapRefreshOperation.PinInfoCardHoverBehavior, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.MapPinInfoCardShowName) ||
                 e.PropertyName == nameof(KarteSectionViewModel.MapPinInfoCardShowOrderNumber) ||
                 e.PropertyName == nameof(KarteSectionViewModel.MapPinInfoCardShowStreet) ||
                 e.PropertyName == nameof(KarteSectionViewModel.MapPinInfoCardShowPostalCodeCity) ||
                 e.PropertyName == nameof(KarteSectionViewModel.MapPinInfoCardShowNotes) ||
                 e.PropertyName == nameof(KarteSectionViewModel.MapPinInfoCardShowProducts) ||
                 e.PropertyName == nameof(KarteSectionViewModel.MapPinInfoCardShowTotalWeight))
        {
            QueueMapRefresh(MapRefreshOperation.Markers | MapRefreshOperation.RouteWithoutAutoCenter, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.TemporarySearchPinRevision))
        {
            QueueMapRefresh(MapRefreshOperation.TemporarySearchPin, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.WebfleetVehicleRevision))
        {
            QueueMapRefresh(MapRefreshOperation.Markers, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.WebfleetTrackRevision))
        {
            QueueMapRefresh(MapRefreshOperation.Markers, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.WebfleetTrackStatusText))
        {
            QueueMapRefresh(MapRefreshOperation.Markers, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.IsDetailsOpen) ||
                 e.PropertyName == nameof(KarteSectionViewModel.IsDetailsPanelExpanded) ||
                 e.PropertyName == nameof(KarteSectionViewModel.DetailsToggleGlyph))
        {
            QueueMapRefresh(MapRefreshOperation.DetailsToggle, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.CurrentRouteAppliedMaxSpeedKmh))
        {
            QueueMapRefresh(MapRefreshOperation.SpeedLimitBadge, UiRefreshDebounceMilliseconds);
        }
        else if (e.PropertyName == nameof(KarteSectionViewModel.TomTomApiKey) ||
                 e.PropertyName == nameof(KarteSectionViewModel.TomTomEnableTileCache))
        {
            _ = ReloadMapDocumentAsync(preserveViewport: DataContext is KarteSectionViewModel { IsApplyingRemoteSnapshot: true });
        }
    }

    private async Task ReloadMapDocumentAsync(bool preserveViewport = false)
    {
        if (!_mapReady || MapWebView.CoreWebView2 is null || DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        MapViewport? viewport = null;
        if (preserveViewport && _mapScriptReady)
        {
            var cameraJson = await MapWebView.CoreWebView2.ExecuteScriptAsync("window.gawelaGetViewport?.() ?? null");
            viewport = JsonSerializer.Deserialize<MapViewport>(cameraJson);
        }

        _mapScriptReady = false;
        _fleetTrackProbeCancellation?.Cancel();
        _hasAutoCenteredRouteForCurrentMapDocument = viewport is not null;
        _lastCompanyMarkerPayloadJson = null;
        var html = MapHtmlDocumentBuilder.Build(
            vm.TomTomApiKey,
            vm.TomTomShowTrafficFlow,
            vm.TomTomEnableTileCache,
            vm.TomTomMapOverlayStyle,
            vm.TomTomShowTrafficIncidents,
            vm.TomTomShowRoadLabels,
            vm.TomTomShowPoi,
            vm.TomTomUseVehicleDimensions,
            vm.TomTomUseVehicleWeightRestrictions,
            vm.TomTomUseDepartAtTraffic,
            vm.TomTomAvoidFerries,
            vm.PinInfoCardScale,
            vm.CurrentRouteAppliedMaxSpeedKmh,
            viewport);
        MapWebView.NavigateToString(html);
        await Task.CompletedTask;
    }

    private void QueueMapRefresh(MapRefreshOperation operation, int debounceMilliseconds = 0)
    {
        if (DataContext is KarteSectionViewModel { IsApplyingRemoteSnapshot: true })
            operation |= MapRefreshOperation.PreserveViewport;
        _pendingMapRefresh |= operation;
        _ = ProcessMapRefreshQueueAsync(debounceMilliseconds);
    }

    private async Task ProcessMapRefreshQueueAsync(int debounceMilliseconds)
    {
        var revision = Interlocked.Increment(ref _mapRefreshRevision);
        // PropertyChanged runs inside setters: selecting a route stop notifies us
        // before its order details have been selected. Never send that intermediate
        // state back to JavaScript (it would close the just-clicked popup).
        // Yield to finish the complete synchronous selection transaction first.
        await Task.Yield();
        if (debounceMilliseconds > 0)
        {
            await Task.Delay(debounceMilliseconds);
            if (revision != Volatile.Read(ref _mapRefreshRevision))
            {
                return;
            }
        }

        if (_isMapRefreshLoopRunning)
        {
            return;
        }

        _isMapRefreshLoopRunning = true;
        try
        {
            while (true)
            {
                var operation = _pendingMapRefresh;
                if (operation == MapRefreshOperation.None)
                {
                    break;
                }

                _pendingMapRefresh = MapRefreshOperation.None;
                await ExecuteMapRefreshWithRetryAsync(operation);
            }
        }
        finally
        {
            _isMapRefreshLoopRunning = false;
            if (_pendingMapRefresh != MapRefreshOperation.None)
            {
                _ = ProcessMapRefreshQueueAsync(0);
            }
        }
    }

    private async Task ExecuteMapRefreshWithRetryAsync(MapRefreshOperation operation)
    {
        try
        {
            await ExecuteMapRefreshAsync(operation);
            _consecutiveMapRefreshFailures = 0;
        }
        catch (Exception firstError)
        {
            // A transient WebView/JavaScript timing failure must not hide an otherwise
            // usable map. Retry the idempotent update once before escalating.
            await Task.Delay(100);
            try
            {
                await ExecuteMapRefreshAsync(operation);
                _consecutiveMapRefreshFailures = 0;
            }
            catch (Exception retryError)
            {
                _consecutiveMapRefreshFailures++;
                Debug.WriteLine($"Map refresh failed ({operation}): {firstError.Message}; retry: {retryError.Message}");

                // Recreate the document only after repeated failures. Keep the current
                // map visible while WebView navigation performs the recovery.
                if (_consecutiveMapRefreshFailures >= 3 && !_mapRecoveryInProgress)
                {
                    _mapRecoveryInProgress = true;
                    await ReloadMapDocumentAsync();
                }
            }
        }
    }

    private async Task ExecuteMapRefreshAsync(MapRefreshOperation operation)
    {
        var allowFocus = (operation & MapRefreshOperation.PreserveViewport) == 0 &&
                         DataContext is not KarteSectionViewModel { IsApplyingRemoteSnapshot: true };
        var focusRouteStop = allowFocus && (operation & MapRefreshOperation.RouteSelection) != 0;

        if ((operation & MapRefreshOperation.DetailsToggle) != 0)
        {
            await ApplyDetailsToggleStateAsync();
        }

        if ((operation & MapRefreshOperation.SpeedLimitBadge) != 0)
        {
            await ApplySpeedLimitBadgeAsync();
        }

        if ((operation & MapRefreshOperation.Markers) != 0)
        {
            await PushMarkersToMapAsync(allowFocus);
            if ((operation & MapRefreshOperation.MarkerSelection) != 0)
            {
                await HighlightSelectedMarkerAsync(allowFocus);
            }
        }
        else
        {
            if ((operation & MapRefreshOperation.PinInfoCardsVisibility) != 0)
            {
                await ApplyPinInfoCardsVisibilityAsync();
            }

            if ((operation & MapRefreshOperation.PinInfoCardScale) != 0)
            {
                await ApplyPinInfoCardScaleAsync();
            }
            if ((operation & MapRefreshOperation.PinInfoCardZoomBehavior) != 0)
            {
                await ApplyPinInfoCardZoomBehaviorAsync();
            }
            if ((operation & MapRefreshOperation.PinInfoCardHoverBehavior) != 0)
            {
                await ApplyPinInfoCardHoverBehaviorAsync();
            }

            if ((operation & MapRefreshOperation.TemporarySearchPin) != 0)
            {
                await ApplyTemporarySearchPinAsync(allowFocus);
            }

            if ((operation & MapRefreshOperation.MarkerSelection) != 0)
            {
                await HighlightSelectedMarkerAsync(allowFocus);
            }
        }

        if ((operation & MapRefreshOperation.Route) != 0)
        {
            // A regular route refresh may be raised again when order/product data changes.
            // Only the first route render of a map document may choose the initial viewport;
            // subsequent route refreshes preserve the user's viewport.
            var allowInitialAutoCenter = allowFocus && !_hasAutoCenteredRouteForCurrentMapDocument && !IsAutomaticMapFocusSuppressed;
            await PushRouteToMapAsync(allowInitialAutoCenter, focusRouteStop);
            if (allowInitialAutoCenter && _mapReady && _mapScriptReady)
            {
                _hasAutoCenteredRouteForCurrentMapDocument = true;
            }
        }
        else if ((operation & MapRefreshOperation.RouteWithoutAutoCenter) != 0)
        {
            await PushRouteToMapAsync(allowAutoCenter: false, focusRouteStop: focusRouteStop);
        }
        else
        {
            if ((operation & MapRefreshOperation.RouteSelection) != 0)
            {
                await HighlightSelectedRouteStopAsync(focusRouteStop);
            }

            if ((operation & MapRefreshOperation.PlannedTourOverlayHighlight) != 0)
            {
                await HighlightPlannedTourOverlayAsync();
            }
        }

        if (allowFocus && (operation & MapRefreshOperation.NewXmlOrdersFocus) != 0) await FocusNewXmlOrdersAsync();
    }

    private async Task FocusNewXmlOrdersAsync()
    {
        if (!_mapReady || !_mapScriptReady || MapWebView.CoreWebView2 is null || DataContext is not KarteSectionViewModel vm) return;
        var points = vm.NewXmlFocusPoints.Select(point => new { lat = point.Latitude, lon = point.Longitude }).ToArray();
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaFocusNewOrders === 'function') window.gawelaFocusNewOrders({JsonSerializer.Serialize(points)});");
    }

    private bool IsAutomaticMapFocusSuppressed =>
        Environment.TickCount64 < _suppressAutomaticMapFocusUntilTick;

    private void SuppressAutomaticMapFocus()
    {
        // Product changes publish several follow-up notifications asynchronously. Keep all
        // resulting route/overlay refreshes from changing a viewport chosen by the user.
        _suppressAutomaticMapFocusUntilTick = Environment.TickCount64 + 5000;
        _pendingMapRefresh &= ~MapRefreshOperation.Route;
    }

    private void OnDetailsPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer detailsViewer)
        {
            return;
        }

        var delta = e.Delta / 3d;
        var target = detailsViewer.VerticalOffset - delta;

        if (detailsViewer.ScrollableHeight > 0 && target >= 0 && target <= detailsViewer.ScrollableHeight)
        {
            detailsViewer.ScrollToVerticalOffset(target);
            e.Handled = true;
            return;
        }

        if (PageScrollViewer is null || PageScrollViewer.ScrollableHeight <= 0)
        {
            return;
        }

        var pageTarget = PageScrollViewer.VerticalOffset - delta;
        if (pageTarget < 0)
        {
            pageTarget = 0;
        }
        else if (pageTarget > PageScrollViewer.ScrollableHeight)
        {
            pageTarget = PageScrollViewer.ScrollableHeight;
        }

        PageScrollViewer.ScrollToVerticalOffset(pageTarget);
        e.Handled = true;
    }

    private void OnRouteStopsPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var stopsViewer = GetActiveRouteStopsScrollViewer();
        ScrollRoutePanelWithMouseWheel(stopsViewer, e);
    }

    private void OnTourOverviewPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var listViewer = VisualTreeUtilities.FindDescendant<ScrollViewer>(TourOverviewList);
        var viewer = listViewer?.ScrollableHeight > 0 ? listViewer : TourOverviewScrollViewer;
        ScrollRoutePanelWithMouseWheel(viewer, e);
    }

    private static void ScrollRoutePanelWithMouseWheel(ScrollViewer? stopsViewer, MouseWheelEventArgs e)
    {
        if (stopsViewer is null || stopsViewer.ScrollableHeight <= 0)
        {
            return;
        }

        var delta = stopsViewer.CanContentScroll
            ? Math.Sign(e.Delta) * Math.Max(1, SystemParameters.WheelScrollLines)
            : e.Delta / 3d;
        var target = stopsViewer.VerticalOffset - delta;

        if (target < 0)
        {
            target = 0;
        }
        else if (target > stopsViewer.ScrollableHeight)
        {
            target = stopsViewer.ScrollableHeight;
        }

        stopsViewer.ScrollToVerticalOffset(target);
        e.Handled = true;
    }

    private async void OnDetailProductMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not DetailProductItem productItem)
        {
            return;
        }

        DetailProductsItemsControl.Focus();

        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            vm.ToggleDetailProductSelection(productItem);
            e.Handled = true;
            return;
        }

        vm.SelectSingleDetailProduct(productItem);

        if (e.ClickCount != 2)
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;
        await vm.EditDetailProductAsync(productItem);
    }

    private void OnDetailProductsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.A ||
            (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control ||
            DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        vm.SelectAllDetailProducts();
        e.Handled = true;
    }

    private async void OnCreateDetailPackageClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is KarteSectionViewModel vm && vm.CanCreateDetailPackage)
            await vm.CreateDetailPackageAsync();
    }

    private async void OnEditDetailPackageClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is KarteSectionViewModel vm &&
            sender is MenuItem { CommandParameter: DetailOrderPackageItem package })
            await vm.EditDetailPackageAsync(package);
    }

    private async void OnDissolveDetailPackageClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is KarteSectionViewModel vm &&
            sender is MenuItem { CommandParameter: DetailOrderPackageItem package })
            await vm.DissolveDetailPackageAsync(package);
    }

    private void OnStartTimePreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = string.IsNullOrWhiteSpace(e.Text) || !e.Text.All(char.IsDigit);
    }

    private void OnStartTimePasting(object sender, DataObjectPastingEventArgs e)
    {
        if (!e.DataObject.GetDataPresent(DataFormats.Text))
        {
            e.CancelCommand();
            return;
        }

        var text = e.DataObject.GetData(DataFormats.Text) as string;
        if (string.IsNullOrWhiteSpace(text) || !text.All(char.IsDigit))
        {
            e.CancelCommand();
        }
    }

    private void OnStartTimeFieldLostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm || sender is not TextBox textBox)
        {
            return;
        }

        var isMinuteField = string.Equals(textBox.Tag as string, "minute", StringComparison.OrdinalIgnoreCase);
        var max = isMinuteField ? 59 : 23;
        var normalized = NormalizeTwoDigitTimePart(textBox.Text, max);
        if (isMinuteField)
        {
            vm.RouteStartMinute = normalized;
        }
        else
        {
            vm.RouteStartHour = normalized;
        }
    }

    private void OnDetailManualTotalWeightPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox textBox)
        {
            e.Handled = true;
            return;
        }

        var candidate = textBox.Text.Remove(textBox.SelectionStart, textBox.SelectionLength)
            .Insert(textBox.SelectionStart, e.Text);
        e.Handled = !IsValidWeightInput(candidate);
    }

    private void OnDetailManualTotalWeightPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox textBox ||
            !e.DataObject.GetDataPresent(DataFormats.Text) ||
            e.DataObject.GetData(DataFormats.Text) is not string text ||
            !IsValidWeightInput(textBox.Text.Remove(textBox.SelectionStart, textBox.SelectionLength)
                .Insert(textBox.SelectionStart, text)))
        {
            e.CancelCommand();
        }
    }

    private async void OnDetailManualWeightFieldLostFocus(object sender, RoutedEventArgs e)
    {
        await SaveDetailManualWeightFieldsAsync();
    }

    private async void OnDetailManualWeightFieldKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        await SaveDetailManualWeightFieldsAsync();
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    private async Task SaveDetailManualWeightFieldsAsync()
    {
        if (DataContext is KarteSectionViewModel vm)
        {
            await vm.SaveDetailManualTotalWeightAsync(
                DetailManualTotalWeightTextBox.Text,
                DetailManualTotalWeightInfoTextBox.Text);
        }
    }

    private static bool IsValidWeightInput(string? value)
    {
        var text = value ?? string.Empty;
        var separatorCount = text.Count(character => character is ',' or '.');
        return separatorCount <= 1 && text.All(character => char.IsDigit(character) || character is ',' or '.');
    }

    private static string NormalizeTwoDigitTimePart(string? value, int max)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            parsed = 0;
        }

        parsed = Math.Clamp(parsed, 0, max);
        return parsed.ToString("00", CultureInfo.InvariantCulture);
    }

    private void OnMainSplitterMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RoutePanelColumn is null)
        {
            return;
        }

        RoutePanelColumn.Width = DefaultRoutePanelWidth;
        e.Handled = true;
    }

    private void OnDetailsSplitterMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DetailsPanelColumn is null || DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        if (!vm.IsDetailsOpen || !vm.IsDetailsPanelExpanded)
        {
            return;
        }

        _lastDetailsPanelWidth = DefaultDetailsPanelWidth;
        DetailsPanelColumn.MinWidth = DetailsPanelMinWidthExpanded;
        DetailsPanelColumn.Width = DefaultDetailsPanelWidth;
        e.Handled = true;
    }

    private async Task EnsureMapInitializedAsync()
    {
        if (!_viewInitialized)
        {
            return;
        }

        if (_mapReady)
        {
            return;
        }

        try
        {
            var environment = await WebView2EnvironmentFactory.CreateAsync("Map");
            await MapWebView.EnsureCoreWebView2Async(environment);
            MapWebView.DefaultBackgroundColor = System.Drawing.Color.Transparent;
            MapWebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            MapWebView.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
            MapWebView.CoreWebView2.ContextMenuRequested += OnMapContextMenuRequested;
            _hasAutoCenteredRouteForCurrentMapDocument = false;
            var vm = DataContext as KarteSectionViewModel;
            var html = MapHtmlDocumentBuilder.Build(
                vm?.TomTomApiKey,
                vm?.TomTomShowTrafficFlow ?? false,
                vm?.TomTomEnableTileCache ?? true,
                vm?.TomTomMapOverlayStyle ?? AppSettings.DefaultMapOverlayStyle,
                vm?.TomTomShowTrafficIncidents ?? false,
                vm?.TomTomShowRoadLabels ?? true,
                vm?.TomTomShowPoi ?? true,
                vm?.TomTomUseVehicleDimensions ?? false,
                vm?.TomTomUseVehicleWeightRestrictions ?? false,
                vm?.TomTomUseDepartAtTraffic ?? true,
                vm?.TomTomAvoidFerries ?? true,
                vm?.PinInfoCardScale ?? AppSettings.DefaultPinInfoCardScale,
                vm?.CurrentRouteAppliedMaxSpeedKmh ?? 0);
            MapWebView.NavigateToString(html);
            _mapReady = true;
            MapWebView.Visibility = Visibility.Visible;
            MapFallbackNotice.Visibility = Visibility.Collapsed;
            QueueMapRefresh(MapRefreshOperation.DetailsToggle);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MapWebView.Visibility = Visibility.Collapsed;
            MapFallbackNotice.Visibility = Visibility.Visible;
        }
        catch
        {
            MapWebView.Visibility = Visibility.Collapsed;
            MapFallbackNotice.Visibility = Visibility.Visible;
        }
    }

    private async void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        _mapRecoveryInProgress = false;
        if (!e.IsSuccess || MapWebView.CoreWebView2 is null)
        {
            _mapScriptReady = false;
            MapFallbackNotice.Text = "Karte nicht verfügbar. Navigation zur Kartenansicht fehlgeschlagen.";
            MapFallbackNotice.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            _mapScriptReady = false;
            for (var i = 0; i < 30; i++)
            {
                var ready = await MapWebView.CoreWebView2.ExecuteScriptAsync(
                    "(document.readyState === 'complete' && window.gawelaMapReady === true && typeof window.gawelaSetMarkers === 'function' && typeof window.gawelaSetRoute === 'function' && typeof window.gawelaSetPlannedTourOverlays === 'function' && typeof window.gawelaSetCompanyMarker === 'function' && typeof window.gawelaHighlightPlannedTourOverlay === 'function') ? 'true' : 'false';");
                _mapScriptReady = ready.Contains("true", StringComparison.OrdinalIgnoreCase);
                if (_mapScriptReady)
                {
                    break;
                }

                await Task.Delay(100);
            }

            if (_mapScriptReady)
            {
                _consecutiveMapRefreshFailures = 0;
                MapFallbackNotice.Visibility = Visibility.Collapsed;
                QueueMapRefresh(
                    MapRefreshOperation.Markers |
                    MapRefreshOperation.Route |
                    MapRefreshOperation.PinInfoCardScale |
                    MapRefreshOperation.PinInfoCardZoomBehavior |
                    MapRefreshOperation.DetailsToggle);
            }
            else
            {
                MapFallbackNotice.Text = "Karte nicht verfügbar: Map-Skript wurde nicht initialisiert.";
                MapFallbackNotice.Visibility = Visibility.Visible;
            }
        }
        catch
        {
            _mapScriptReady = false;
            MapFallbackNotice.Text = "Karte nicht verfügbar: Fehler beim Laden der Kartenlogik.";
            MapFallbackNotice.Visibility = Visibility.Visible;
        }
    }

    private void OnMapContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        RemoveBlockedMapContextMenuItems(e.MenuItems);
    }

    private static void RemoveBlockedMapContextMenuItems(IList<CoreWebView2ContextMenuItem> menuItems)
    {
        for (var i = menuItems.Count - 1; i >= 0; i--)
        {
            var item = menuItems[i];
            if (item.Children.Count > 0)
            {
                RemoveBlockedMapContextMenuItems(item.Children);
            }

            var name = (item.Name ?? string.Empty).Trim();
            var label = (item.Label ?? string.Empty).Trim();
            var blockByName = string.Equals(name, "saveAs", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(name, "inspectElement", StringComparison.OrdinalIgnoreCase);
            var blockByLabel = string.Equals(label, "Speichern unter", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(label, "Untersuchen", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(label, "Save as", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(label, "Inspect", StringComparison.OrdinalIgnoreCase);

            if (blockByName || blockByLabel)
            {
                menuItems.RemoveAt(i);
            }
        }
    }

    private async Task PushMarkersToMapAsync(bool allowFocus)
    {
        if (!_mapReady || !_mapScriptReady || DataContext is not KarteSectionViewModel vm || MapWebView.CoreWebView2 is null)
        {
            return;
        }

        var markers = vm.GetMapMarkerSnapshot().Select(x => new
        {
            id = x.MarkerId,
            orderNumber = x.OrderId,
            deliveryNumber = x.DeliverySequenceNumber,
            customer = x.Customer,
            street = x.Street,
            postalCodeCity = x.PostalCodeCity,
            notes = x.Notes,
            products = x.ProductLines,
            totalWeightKgText = x.TotalWeightKgText,
            deliveryDate = x.DeliveryDate,
            deliveryDateKind = x.DeliveryDateKind,
            deliveryPeriod = x.DeliveryPeriod,
            deliveryCanOccurEarlier = x.DeliveryCanOccurEarlier,
            isAlternativeLiefertour = x.IsAlternativeLiefertour,
            showName = vm.MapPinInfoCardShowName,
            showOrderNumber = vm.MapPinInfoCardShowOrderNumber,
            showStreet = vm.MapPinInfoCardShowStreet,
            showPostalCodeCity = vm.MapPinInfoCardShowPostalCodeCity,
            showNotes = vm.MapPinInfoCardShowNotes,
            showProducts = vm.MapPinInfoCardShowProducts,
            showTotalWeight = vm.MapPinInfoCardShowTotalWeight,
            status = x.StatusLabel,
            avisoStatus = x.AvisoStatusLabel,
            isAssigned = x.IsAssigned,
            isNewXmlImport = x.IsNewXmlImport,
            isLocationManuallySet = x.IsLocationManuallySet,
            manualLocationRequiresReview = x.ManualLocationRequiresReview,
            isDimmed = x.IsDimmed,
            isBatchSelected = x.IsBatchSelected,
            hasPendingPreparation = x.HasPendingPreparation,
            istVorauszahlung = x.IstVorauszahlung,
            color = x.StatusColorHex,
            shape = ResolveDeliveryShape(x.DeliveryLabel),
            lat = x.Latitude,
            lon = x.Longitude
        }).ToList();

        var json = JsonSerializer.Serialize(markers);
        var allowFocusJson = allowFocus ? "true" : "false";
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaSetMarkers === 'function') window.gawelaSetMarkers({json}, {allowFocusJson});");
        var webfleetVehicles = vm.GetWebfleetVehicleSnapshot().Select(x => new
        {
            name = x.Name, driver = x.DriverName, lat = x.Latitude, lon = x.Longitude,
            positionTime = x.PositionTime?.ToLocalTime().ToString("dd.MM.yyyy HH:mm"), position = x.PositionText,
            orderId = x.CurrentOrderId, destination = x.DestinationText
        }).ToList();
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaSetFleetVehicles === 'function') window.gawelaSetFleetVehicles({JsonSerializer.Serialize(webfleetVehicles)});");
        var hasFleetTrackCandidates = vm.GetWebfleetTrackEmployeeOptions().Count > 0 ? "true" : "false";
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"window.gawelaSetFleetTrackAvailability?.({hasFleetTrackCandidates});");
        var fleetTrack = vm.GetWebfleetTrackSnapshot().Select(x => new
        {
            lat = x.Latitude,
            lon = x.Longitude,
            time = x.PositionTime.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
            speed = x.SpeedKmh,
            course = x.CourseDegrees
        }).ToList();
        var fleetTrackMeta = new { name = vm.WebfleetTrackVehicleName };
        var fleetPauses = vm.GetWebfleetPauseSnapshot().Select(x => new
        {
            lat = x.Latitude,
            lon = x.Longitude,
            start = x.StartTime.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
            end = x.EndTime?.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
            active = x.IsActive
        }).ToList();
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaSetFleetTrack === 'function') window.gawelaSetFleetTrack({JsonSerializer.Serialize(fleetTrack)}, {JsonSerializer.Serialize(fleetTrackMeta)}, {JsonSerializer.Serialize(fleetPauses)});");
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaSetFleetTrackStatus === 'function') window.gawelaSetFleetTrackStatus({JsonSerializer.Serialize(vm.WebfleetTrackStatusText)});");
        var company = vm.CompanyMarker is null
            ? null
            : new
            {
                name = vm.CompanyMarker.Name,
                address = vm.CompanyMarker.Address,
                lat = vm.CompanyMarker.Latitude,
                lon = vm.CompanyMarker.Longitude
            };
        var companyJson = JsonSerializer.Serialize(company);
        if (!string.Equals(_lastCompanyMarkerPayloadJson, companyJson, StringComparison.Ordinal))
        {
            await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaSetCompanyMarker === 'function') window.gawelaSetCompanyMarker({companyJson});");
            _lastCompanyMarkerPayloadJson = companyJson;
        }

        await ApplyPinInfoCardsVisibilityAsync();
        await ApplyPinInfoCardScaleAsync();
        await ApplyPinInfoCardZoomBehaviorAsync();
        await ApplyPinInfoCardHoverBehaviorAsync();
        await ApplyTemporarySearchPinAsync(allowFocus);
    }

    private async Task ApplySpeedLimitBadgeAsync()
    {
        if (!_mapReady || !_mapScriptReady || MapWebView.CoreWebView2 is null || DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        await MapWebView.CoreWebView2.ExecuteScriptAsync(
            $"if (typeof window.gawelaSetSpeedLimit === 'function') window.gawelaSetSpeedLimit({vm.CurrentRouteAppliedMaxSpeedKmh});");
    }

    private async Task PushRouteToMapAsync(bool allowAutoCenter, bool focusRouteStop)
    {
        if (!_mapReady || !_mapScriptReady || DataContext is not KarteSectionViewModel vm || MapWebView.CoreWebView2 is null)
        {
            return;
        }

        var route = vm.GetRouteSnapshot()
            .Select(r =>
            {
                var visual = vm.ResolveOrderVisualInfo(r.OrderId, r.DeliveryId);
                var infoCard = vm.ResolveRoutePinInfoCard(r);
                return new
                {
                    id = r.MarkerId,
                    orderNumber = r.OrderId,
                    deliveryNumber = r.DeliverySequenceNumber,
                    customer = infoCard.Customer,
                    notes = infoCard.Notes,
                    products = infoCard.ProductLines,
                    totalWeightKgText = infoCard.TotalWeightKgText,
                    deliveryDate = infoCard.DeliveryDate,
                    deliveryDateKind = infoCard.DeliveryDateKind,
                    deliveryPeriod = infoCard.DeliveryPeriod,
                    deliveryCanOccurEarlier = infoCard.DeliveryCanOccurEarlier,
                    isAlternativeLiefertour = infoCard.IsAlternativeLiefertour,
                    showName = vm.MapPinInfoCardShowName,
                    showOrderNumber = vm.MapPinInfoCardShowOrderNumber,
                    showStreet = vm.MapPinInfoCardShowStreet,
                    showPostalCodeCity = vm.MapPinInfoCardShowPostalCodeCity,
                    showNotes = vm.MapPinInfoCardShowNotes,
                    showProducts = vm.MapPinInfoCardShowProducts,
                    showTotalWeight = vm.MapPinInfoCardShowTotalWeight,
                    street = infoCard.Street,
                    postalCodeCity = infoCard.PostalCodeCity,
                    position = r.Position,
                    label = r.DisplayPosition,
                    avisoStatus = visual.AvisoStatusLabel,
                    isAssigned = visual.IsAssigned,
                    hasPendingPreparation = visual.HasPendingPreparation,
                    istVorauszahlung = visual.IstVorauszahlung,
                    isLocationManuallySet = visual.IsLocationManuallySet,
                    manualLocationRequiresReview = visual.ManualLocationRequiresReview,
                    color = r.IsManualStop ? "#374151" : visual.StatusColorHex,
                    shape = r.IsManualStop ? "circle" : ResolveDeliveryShape(visual.DeliveryLabel),
                    lat = r.Latitude,
                    lon = r.Longitude
                };
            })
            .ToList();
        var geometry = vm.GetRouteGeometrySnapshot()
            .Select(x => new { lat = x.Latitude, lon = x.Longitude })
            .ToList();
        var trafficSegments = vm.GetRouteTrafficSegmentSnapshot()
            .Select(x => new
            {
                startIndex = x.StartIndex,
                endIndex = x.EndIndex,
                trafficLevel = x.TrafficLevel
            })
            .ToList();
        var overlays = vm.GetPlannedTourRouteOverlaySnapshot()
            .Select(x => new
            {
                id = x.TourId,
                label = x.Label,
                color = x.ColorHex,
                outlineColor = x.WarningOutlineColorHex,
                manualStops = x.ManualStops.Select(p => new { lat = p.Latitude, lon = p.Longitude }).ToList(),
                path = x.Points.Select(p => new { lat = p.Latitude, lon = p.Longitude }).ToList()
            })
            .ToList();

        var routeJson = JsonSerializer.Serialize(route);
        var geometryJson = JsonSerializer.Serialize(geometry);
        var trafficSegmentsJson = JsonSerializer.Serialize(trafficSegments);
        var routeColorJson = JsonSerializer.Serialize(vm.GetActiveRoutePolylineColor());
        var overlaysJson = JsonSerializer.Serialize(overlays);
        var routeInfoJson = JsonSerializer.Serialize(vm.RoutingProviderStatusText);
        var allowAutoCenterJson = allowAutoCenter ? "true" : "false";
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaSetPlannedTourOverlays === 'function') window.gawelaSetPlannedTourOverlays({overlaysJson});");
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaUpdateRoute === 'function') window.gawelaUpdateRoute({routeJson}, {geometryJson}, {routeColorJson}, {trafficSegmentsJson}, {allowAutoCenterJson});");
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaSetRouteInfo === 'function') window.gawelaSetRouteInfo({routeInfoJson});");
        await HighlightSelectedRouteStopAsync(focusRouteStop);
        await HighlightPlannedTourOverlayAsync();
    }

    private async Task HighlightSelectedMarkerAsync(bool allowFocus)
    {
        if (!_mapReady || !_mapScriptReady || DataContext is not KarteSectionViewModel vm || MapWebView.CoreWebView2 is null)
        {
            return;
        }

        var id = vm.SelectedRouteStop is { IsLegSelected: true }
            ? string.Empty
            : vm.SelectedOrder?.MarkerId ?? vm.SelectedRouteStop?.MarkerId ?? string.Empty;
        var jsonId = JsonSerializer.Serialize(id);
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaSetStickyPopupOrderId === 'function') window.gawelaSetStickyPopupOrderId({jsonId});");
        var allowFocusJson = allowFocus ? "true" : "false";
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaHighlightMarker === 'function') window.gawelaHighlightMarker({jsonId}, {allowFocusJson});");
    }

    private async Task HighlightSelectedRouteStopAsync(bool allowFocus)
    {
        if (!_mapReady || !_mapScriptReady || DataContext is not KarteSectionViewModel vm || MapWebView.CoreWebView2 is null)
        {
            return;
        }

        var id = vm.SelectedRouteStop is { IsLegSelected: true }
            ? string.Empty
            : vm.SelectedRouteStop?.MarkerId ?? string.Empty;
        var allowFocusJson = allowFocus ? "true" : "false";
        await MapWebView.CoreWebView2.ExecuteScriptAsync($"if (typeof window.gawelaHighlightRouteStop === 'function') window.gawelaHighlightRouteStop({JsonSerializer.Serialize(id)}, {allowFocusJson});");
    }

    private async Task HighlightPlannedTourOverlayAsync()
    {
        if (!_mapReady || !_mapScriptReady || DataContext is not KarteSectionViewModel vm || MapWebView.CoreWebView2 is null)
        {
            return;
        }

        var tourIdJson = JsonSerializer.Serialize(vm.PlannedTourOverlayHighlightTourId);
        await MapWebView.CoreWebView2.ExecuteScriptAsync(
            $"if (typeof window.gawelaHighlightPlannedTourOverlay === 'function') window.gawelaHighlightPlannedTourOverlay({tourIdJson});");
    }

    private async Task ApplyPinInfoCardsVisibilityAsync()
    {
        if (!_mapReady || !_mapScriptReady || MapWebView.CoreWebView2 is null || DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        await MapWebView.CoreWebView2.ExecuteScriptAsync(
            $"if (typeof window.gawelaSetAllMarkerPopupsVisible === 'function') window.gawelaSetAllMarkerPopupsVisible({(vm.ArePinInfoCardsVisible ? "true" : "false")});");
    }

    private async Task ApplyPinInfoCardScaleAsync()
    {
        if (!_mapReady || !_mapScriptReady || MapWebView.CoreWebView2 is null || DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        _pendingPinInfoCardScale = vm.PinInfoCardScale;
        _pinInfoCardScaleThrottleCts?.Cancel();
        var throttleCts = new CancellationTokenSource();
        _pinInfoCardScaleThrottleCts = throttleCts;

        try
        {
            await Task.Delay(PinInfoCardScaleScriptThrottleMilliseconds, throttleCts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        if (throttleCts.IsCancellationRequested)
        {
            return;
        }

        var targetScale = _pendingPinInfoCardScale;
        if (Math.Abs(targetScale - _lastAppliedPinInfoCardScale) < 0.0001d)
        {
            return;
        }

        _lastAppliedPinInfoCardScale = targetScale;
        var scaleJson = JsonSerializer.Serialize(targetScale);
        await MapWebView.CoreWebView2.ExecuteScriptAsync(
            $"if (typeof window.gawelaSetPopupSizeMultiplier === 'function') window.gawelaSetPopupSizeMultiplier({scaleJson});" +
            $"if (typeof window.gawelaSetMapOptionsPinInfoCardScale === 'function') window.gawelaSetMapOptionsPinInfoCardScale({scaleJson});");
    }

    private async Task ApplyPinInfoCardZoomBehaviorAsync()
    {
        if (!_mapReady || !_mapScriptReady || MapWebView.CoreWebView2 is null || DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        var strengthJson = JsonSerializer.Serialize(vm.PinInfoCardZoomBehaviorStrength);
        await MapWebView.CoreWebView2.ExecuteScriptAsync(
            $"if (typeof window.gawelaSetPopupZoomBehaviorStrength === 'function') window.gawelaSetPopupZoomBehaviorStrength({strengthJson});");
    }

    private async Task ApplyPinInfoCardHoverBehaviorAsync()
    {
        if (!_mapReady || !_mapScriptReady || MapWebView.CoreWebView2 is null || DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        await MapWebView.CoreWebView2.ExecuteScriptAsync(
            $"if (typeof window.gawelaSetMarkerPopupHoverEnabled === 'function') window.gawelaSetMarkerPopupHoverEnabled({(vm.MapOpenPinInfoCardOnHover ? "true" : "false")});");
    }

    private async Task ApplyDetailsToggleStateAsync()
    {
        if (DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        ApplyDetailsPanelLayout(vm);

        if (!_mapReady || !_mapScriptReady || MapWebView.CoreWebView2 is null)
        {
            return;
        }

        var isVisible = vm.IsDetailsOpen && !vm.IsDetailsPanelExpanded;
        var glyph = vm.DetailsToggleGlyph;
        await MapWebView.CoreWebView2.ExecuteScriptAsync(
            $"if (typeof window.gawelaSetDetailsToggle === 'function') window.gawelaSetDetailsToggle({(isVisible ? "true" : "false")}, {JsonSerializer.Serialize(glyph)});");
    }

    private void ApplyDetailsPanelLayout(KarteSectionViewModel vm)
    {
        if (DetailsPanelColumn is null)
        {
            return;
        }

        var showDetailsPanel = vm.IsDetailsOpen && vm.IsDetailsPanelExpanded;
        if (!showDetailsPanel)
        {
            if (DetailsPanelColumn.Width is { GridUnitType: GridUnitType.Pixel } currentWidth && currentWidth.Value > 0d)
            {
                _lastDetailsPanelWidth = currentWidth;
            }

            DetailsPanelColumn.MinWidth = 0d;
            DetailsPanelColumn.Width = HiddenDetailsPanelWidth;
            return;
        }

        var targetWidth = _lastDetailsPanelWidth;
        if (targetWidth.GridUnitType != GridUnitType.Pixel || targetWidth.Value < DetailsPanelMinWidthExpanded)
        {
            targetWidth = DefaultDetailsPanelWidth;
        }

        DetailsPanelColumn.MinWidth = DetailsPanelMinWidthExpanded;
        DetailsPanelColumn.Width = targetWidth;
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        var raw = e.TryGetWebMessageAsString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        if (raw.StartsWith("openFleetMaps:", StringComparison.Ordinal))
        {
            var parts = raw.Split(':');
            if (parts.Length == 3 &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var latitude) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var longitude) &&
                double.IsFinite(latitude) && double.IsFinite(longitude) &&
                latitude >= -90 && latitude <= 90 && longitude >= -180 && longitude <= 180)
            {
                var url = FormattableString.Invariant($"https://www.google.com/maps/search/?api=1&query={latitude},{longitude}");
                try
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Google Maps konnte nicht geöffnet werden: {ex.Message}");
                }
            }
            return;
        }

        if (raw.StartsWith("add:", StringComparison.OrdinalIgnoreCase))
        {
            var addId = raw["add:".Length..];
            vm.AddOrderToRouteById(addId);
            return;
        }
        if (raw.StartsWith("newXmlSeen:", StringComparison.Ordinal))
        {
            vm.MarkNewXmlOrderSeenAsync(raw["newXmlSeen:".Length..]).Forget(ex =>
                AppMessageBox.Show($"Die Markierung konnte nicht gespeichert werden.\n\n{ex.Message}", "Als gesehen markieren", MessageBoxButton.OK, MessageBoxImage.Warning));
            return;
        }

        if (raw.StartsWith("maperrorlog:", StringComparison.Ordinal))
        {
            try
            {
                var logDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tourenplaner", "Logs");
                Directory.CreateDirectory(logDirectory);
                var logPath = Path.Combine(logDirectory, $"map-errors-{DateTime.Now:yyyy-MM-dd}.jsonl");
                // Bound diagnostic disk usage during tile-error storms; keep the first failures of the day.
                if (raw.Length <= 32 * 1024 && (!File.Exists(logPath) || new FileInfo(logPath).Length < 1024 * 1024))
                    File.AppendAllText(logPath, raw["maperrorlog:".Length..] + Environment.NewLine);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Kartenfehler konnte nicht protokolliert werden: {ex.Message}");
            }
            return;
        }

        if (raw.StartsWith("mapdiag:", StringComparison.OrdinalIgnoreCase))
        {
            if (raw.StartsWith("mapdiag:error:", StringComparison.OrdinalIgnoreCase))
            {
                var reason = raw["mapdiag:error:".Length..];
                MapFallbackNotice.Text = $"Karte nicht verfügbar: {reason}";
                MapFallbackNotice.Visibility = Visibility.Visible;
            }
            else if (raw.StartsWith("mapdiag:ok:", StringComparison.OrdinalIgnoreCase))
            {
                MapFallbackNotice.Visibility = Visibility.Collapsed;
            }

            return;
        }

        if (raw.StartsWith("batchToggle:", StringComparison.OrdinalIgnoreCase))
        {
            var orderId = raw["batchToggle:".Length..];
            vm.ToggleBatchOrderSelectionById(orderId);
            return;
        }

        if (raw.StartsWith("mapopts:", StringComparison.OrdinalIgnoreCase))
        {
            var payload = raw["mapopts:".Length..];
            var parts = payload.Split('|');
            if (parts.Length >= 4)
            {
                var style = (parts[0] ?? string.Empty).Trim();
                var showTrafficFlow = string.Equals(parts[1], "1", StringComparison.Ordinal);
                var showTrafficIncidents = string.Equals(parts[2], "1", StringComparison.Ordinal);
                var showRoadLabels = parts.Length >= 5
                    ? string.Equals(parts[3], "1", StringComparison.Ordinal)
                    : true;
                var showPoi = string.Equals(parts.Length >= 5 ? parts[4] : parts[3], "1", StringComparison.Ordinal);
                var useVehicleDimensions = parts.Length >= 6 && string.Equals(parts[5], "1", StringComparison.Ordinal);
                var useVehicleWeightRestrictions = parts.Length >= 7 && string.Equals(parts[6], "1", StringComparison.Ordinal);
                var useDepartAtTraffic = parts.Length >= 8 ? string.Equals(parts[7], "1", StringComparison.Ordinal) : true;
                var avoidFerries = parts.Length >= 9 ? string.Equals(parts[8], "1", StringComparison.Ordinal) : true;
                _ = ApplyMapOptionsFromWebAsync(vm, style, showTrafficFlow, showTrafficIncidents, showRoadLabels, showPoi, useVehicleDimensions, useVehicleWeightRestrictions, useDepartAtTraffic, avoidFerries);
            }

            return;
        }

        if (raw.StartsWith("pinInfoCardScale:", StringComparison.OrdinalIgnoreCase))
        {
            var valueText = raw["pinInfoCardScale:".Length..];
            if (double.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale))
            {
                vm.PinInfoCardScale = Math.Clamp(scale, 0.7d, 1.8d);
            }

            return;
        }

        if (raw.StartsWith("addManualStop:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = raw.Split(':');
            if (parts.Length == 3 &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var latitude) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var longitude))
            {
                _ = vm.AddManualRouteStopAsync(latitude, longitude);
            }

            return;
        }

        if (raw.StartsWith("manuallyPlacePin:", StringComparison.OrdinalIgnoreCase))
        {
            var orderId = raw["manuallyPlacePin:".Length..];
            // Do not open a modal WebView2 dialog while WebView2 is still dispatching
            // this message. The nested preview controller otherwise cannot finish its
            // initialization and remains on "Kartenvorschau wird geladen ...".
            Dispatcher.BeginInvoke(new Action(() => _ = vm.ManuallyPlaceOrderPinAsync(orderId)));
            return;
        }

        if (string.Equals(raw, "webfleetTrack:clear", StringComparison.OrdinalIgnoreCase))
        {
            vm.ClearWebfleetTrack();
            return;
        }

        if (raw.StartsWith("webfleetTrackProbe:", StringComparison.Ordinal))
        {
            var parts = raw["webfleetTrackProbe:".Length..].Split('|');
            if (parts.Length == 2 &&
                DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
                day < DateOnly.MaxValue &&
                int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var requestId))
                _ = ProbeWebfleetTracksAsync(vm, day, requestId);
            return;
        }

        if (raw.StartsWith("webfleetTrack:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = raw["webfleetTrack:".Length..].Split('|');
            if (parts.Length >= 2 && DateOnly.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                _ = LoadWebfleetTrackSafeAsync(vm, parts[0], date);
            }
            return;
        }

        if (raw.StartsWith("swap:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = raw.Split(':');
            if (parts.Length == 3)
            {
                vm.SwapRouteStops(parts[1], parts[2]);
            }
            return;
        }

        if (raw.StartsWith("move:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = raw.Split(':');
            if (parts.Length == 4 &&
                double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lat) &&
                double.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lon))
            {
                vm.UpdateRouteStopCoordinates(parts[1], lat, lon);
            }
            return;
        }

        if (raw.StartsWith("routeSelect:", StringComparison.OrdinalIgnoreCase))
        {
            var id = raw["routeSelect:".Length..];
            vm.SelectRouteStopByOrderId(id);
            return;
        }

        if (raw.StartsWith("plannedTourSelect:", StringComparison.OrdinalIgnoreCase))
        {
            var tourIdText = raw["plannedTourSelect:".Length..];
            if (int.TryParse(tourIdText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tourId) && tourId > 0)
            {
                vm.SelectTourOverviewById(tourId);
            }

            return;
        }

        if (string.Equals(raw, "toggleDetails", StringComparison.OrdinalIgnoreCase))
        {
            if (vm.ToggleDetailsPanelCommand.CanExecute(null))
            {
                vm.ToggleDetailsPanelCommand.Execute(null);
            }

            return;
        }

        var match = vm.MapOrders.FirstOrDefault(x => string.Equals(x.MarkerId, raw, StringComparison.OrdinalIgnoreCase))
                    ?? vm.MapOrders.FirstOrDefault(x => string.Equals(x.OrderId, raw, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            try
            {
                _suppressSelectionSync = true;
                vm.SelectOrderFromMapPin(match.MarkerId);
            }
            finally
            {
                _suppressSelectionSync = false;
            }

            return;
        }

        vm.SelectOrderFromMapPin(raw);
    }

    private CancellationTokenSource? _fleetTrackProbeCancellation;

    private async Task ProbeWebfleetTracksAsync(KarteSectionViewModel vm, DateOnly date, int requestId)
    {
        _fleetTrackProbeCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _fleetTrackProbeCancellation = cancellation;
        var webView = MapWebView.CoreWebView2;
        try
        {
            (IReadOnlyList<WebfleetTrackEmployeeOption> Options, bool Failed) result;
            try { result = await vm.ProbeWebfleetTracksAsync(date, cancellation.Token); }
            catch (Exception) when (!cancellation.IsCancellationRequested) { result = ([], true); }
            if (cancellation.IsCancellationRequested || webView is null ||
                !ReferenceEquals(webView, MapWebView.CoreWebView2) || !ReferenceEquals(vm, DataContext)) return;

            var options = result.Options.Select(option => new { uid = option.ObjectUid, name = option.EmployeeName });
            var payload = JsonSerializer.Serialize(new { id = requestId, options, failed = result.Failed });
            await webView.ExecuteScriptAsync($"window.gawelaSetFleetTrackProbe?.({payload});");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (InvalidOperationException) when (cancellation.IsCancellationRequested || !IsLoaded) { }
        finally
        {
            if (ReferenceEquals(_fleetTrackProbeCancellation, cancellation))
                _fleetTrackProbeCancellation = null;
        }
    }

    private static async Task LoadWebfleetTrackSafeAsync(KarteSectionViewModel viewModel, string objectUid, DateOnly date)
    {
        try
        {
            await viewModel.LoadWebfleetTrackAsync(objectUid, date);
        }
        catch (Exception ex)
        {
            viewModel.SetWebfleetTrackFailure($"WEBFLEET-Positionsverlauf konnte nicht geladen werden: {ex.Message}");
        }
    }

    private async Task ApplyMapOptionsFromWebAsync(
        KarteSectionViewModel vm,
        string style,
        bool showTrafficFlow,
        bool showTrafficIncidents,
        bool showRoadLabels,
        bool showPoi,
        bool useVehicleDimensions,
        bool useVehicleWeightRestrictions,
        bool useDepartAtTraffic,
        bool avoidFerries)
    {
        await vm.UpdateMapOverlayOptionsAsync(style, showTrafficFlow, showTrafficIncidents, showRoadLabels, showPoi, useVehicleDimensions, useVehicleWeightRestrictions, useDepartAtTraffic, avoidFerries);
        if ((useVehicleDimensions && !vm.TomTomUseVehicleDimensions) ||
            (useVehicleWeightRestrictions && !vm.TomTomUseVehicleWeightRestrictions))
        {
            if (MapWebView.CoreWebView2 is not null)
            {
                await MapWebView.CoreWebView2.ExecuteScriptAsync(
                    $"if (window.gawelaSetVehicleRoutingOptions) {{ window.gawelaSetVehicleRoutingOptions({(vm.TomTomUseVehicleDimensions ? "true" : "false")}, {(vm.TomTomUseVehicleWeightRestrictions ? "true" : "false")}); }}");
            }
        }
    }

    private async void RouteStopsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        // MouseDoubleClick is raised separately by the ListBox even when the
        // start-time TextBlock handled MouseLeftButtonDown. Use the clicked row,
        // not a possibly stale SelectedItem, and never open stay editing for anchors.
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(RouteStopsList, source) is not ListBoxItem { DataContext: RouteStopItem clicked } ||
            clicked.IsCompanyAnchor)
        {
            return;
        }

        e.Handled = true;
        RouteStopsList.SelectedItem = clicked;
        await vm.EditSelectedRouteStopStayMinutesAsync();
    }

    private async void OnRouteStartTimeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 ||
            DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement { DataContext: RouteStopItem { IsRouteStart: true } })
        {
            return;
        }

        e.Handled = true;
        await vm.EditRouteStartTimeAsync();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape ||
            DataContext is not KarteSectionViewModel { SelectedTourOverviewItem: not null } vm)
        {
            return;
        }

        vm.ClearTourOverviewSelection();
        vm.SetHoveredTourOverviewId(0);
        e.Handled = true;
    }

    private void OnOpenDeliveryAddressInGoogleMaps(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel { DeliveryAddressGoogleMapsUrl: { } url }) return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            AppMessageBox.Show("Google Maps konnte nicht geöffnet werden.", "Google Maps",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void TourOverviewList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not ListBox listBox)
        {
            return;
        }

        if (FindCalendarOverviewHit(listBox, e) is { } calendarEntry)
        {
            CancelPendingTourOverviewDeselection();
            e.Handled = true;
            if (e.ClickCount == 2 && vm.EditCalendarEntryAsync is { } edit)
                await edit(Window.GetWindow(this), calendarEntry);
            return;
        }

        var listItem = VisualTreeUtilities.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (listItem?.DataContext is SavedTourOverviewItem selected)
        {
            CancelPendingTourOverviewDeselection();

            if (e.ClickCount >= 2 && selected.TourId > 0)
            {
                vm.SelectTourOverviewById(selected.TourId);
                SuppressAutomaticMapFocus();
                e.Handled = true;
                await vm.FocusTourAsync(selected.TourId);
                return;
            }

            if (vm.SelectedTourOverviewItem?.TourId == selected.TourId)
            {
                e.Handled = true;
                ScheduleTourOverviewDeselection(vm, selected.TourId);
                return;
            }

            vm.SelectTourOverviewById(selected.TourId);
            return;
        }

        CancelPendingTourOverviewDeselection();
        listBox.SelectedItem = null;
        vm.SetHoveredTourOverviewId(0);
    }

    private async void ScheduleTourOverviewDeselection(KarteSectionViewModel vm, int tourId)
    {
        var cancellation = new CancellationTokenSource();
        _tourOverviewDeselectCts = cancellation;

        try
        {
            await Task.Delay(TourOverviewDoubleClickDelayMilliseconds, cancellation.Token);
            if (vm.SelectedTourOverviewItem?.TourId == tourId)
            {
                vm.ClearTourOverviewSelection();
                vm.SetHoveredTourOverviewId(0);
            }
        }
        catch (OperationCanceledException)
        {
            // A second click turns the gesture into a double-click and keeps the selection intact.
        }
        finally
        {
            if (ReferenceEquals(_tourOverviewDeselectCts, cancellation))
            {
                _tourOverviewDeselectCts = null;
            }

            cancellation.Dispose();
        }
    }

    private void CancelPendingTourOverviewDeselection()
    {
        _tourOverviewDeselectCts?.Cancel();
        _tourOverviewDeselectCts = null;
    }

    private void TourOverviewList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox listBox)
        {
            return;
        }

        if (FindCalendarOverviewHit(listBox, e) is not null)
        {
            CancelPendingTourOverviewDeselection();
            e.Handled = true;
            return;
        }

        var listItem = VisualTreeUtilities.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (listItem?.DataContext is SavedTourOverviewItem selected)
        {
            listBox.SelectedItem = selected;
            return;
        }

        listBox.SelectedItem = null;
        if (DataContext is KarteSectionViewModel vm)
        {
            vm.SetHoveredTourOverviewId(0);
        }
    }

    private static MapCalendarEntryRow? FindCalendarOverviewHit(ListBox listBox, MouseEventArgs e)
    {
        // Visual hit testing also finds disabled calendar rows.
        var hit = System.Windows.Media.VisualTreeHelper.HitTest(listBox, e.GetPosition(listBox));
        return VisualTreeUtilities.FindAncestor<ListBoxItem>(hit?.VisualHit)?.DataContext as MapCalendarEntryRow;
    }

    private void TourOverviewList_MouseMove(object sender, MouseEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        var listItem = VisualTreeUtilities.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (listItem?.DataContext is SavedTourOverviewItem tour && tour.TourId > 0)
        {
            vm.SetHoveredTourOverviewId(tour.TourId);
            return;
        }

        vm.SetHoveredTourOverviewId(0);
    }

    private void TourOverviewList_MouseLeave(object sender, MouseEventArgs e)
    {
        if (DataContext is KarteSectionViewModel vm)
        {
            vm.SetHoveredTourOverviewId(0);
        }
    }

    private void TourOverviewList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not ListBox listBox ||
            DataContext is not KarteSectionViewModel vm ||
            listBox.SelectedItem is not SavedTourOverviewItem selected ||
            selected.TourId <= 0)
        {
            e.Handled = true;
            return;
        }

        vm.SelectTourOverviewById(selected.TourId);
    }

    private void OnRouteStopContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor)
        {
            e.Handled = true;
            return;
        }

        vm.SelectRouteStopByOrderId(stopItem.OrderId);
    }

    private async void OnRouteStopEditStayMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor)
        {
            return;
        }

        vm.SelectRouteStopByOrderId(stopItem.OrderId);
        await vm.EditSelectedRouteStopStayMinutesAsync();
    }

    private async void OnManualStopDetailEditClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is KarteSectionViewModel vm && vm.IsSelectedRouteStopManual)
        {
            await vm.EditSelectedRouteStopStayMinutesAsync();
        }
    }

    private void OnRouteStopMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor)
        {
            return;
        }

        vm.SelectRouteStopByOrderId(stopItem.OrderId);
        QueueMapRefresh(MapRefreshOperation.RouteSelection);
    }

    private async void OnRouteStopAddPauseMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor)
        {
            return;
        }

        vm.SelectRouteStopByOrderId(stopItem.OrderId);
        await vm.AddPauseAfterSelectedRouteStopAsync();
    }

    private void OnRouteStopRemoveMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor)
        {
            return;
        }

        vm.SelectRouteStopByOrderId(stopItem.OrderId);
        if (vm.RemoveFromRouteCommand.CanExecute(null))
        {
            vm.RemoveFromRouteCommand.Execute(null);
        }
    }

    private void OnRouteStopEditOrderMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor ||
            stopItem.IsManualStop)
        {
            return;
        }

        vm.SelectRouteStopByOrderId(stopItem.OrderId);
        if (vm.EditOrderCommand.CanExecute(null))
        {
            vm.EditOrderCommand.Execute(null);
        }
    }

    private void OnRouteLegContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor)
        {
            e.Handled = true;
            return;
        }

        vm.SelectRouteLegByOrderId(stopItem.OrderId);
        if (element.ContextMenu is not ContextMenu contextMenu)
        {
            e.Handled = true;
            return;
        }

        var hasPause = vm.HasPauseAfterSelectedRouteStop();
        if (contextMenu.Items.Count >= 3 &&
            contextMenu.Items[0] is MenuItem addPauseMenuItem &&
            contextMenu.Items[1] is MenuItem editPauseMenuItem &&
            contextMenu.Items[2] is MenuItem removePauseMenuItem)
        {
            addPauseMenuItem.Visibility = hasPause ? Visibility.Collapsed : Visibility.Visible;
            editPauseMenuItem.Visibility = hasPause ? Visibility.Visible : Visibility.Collapsed;
            removePauseMenuItem.Visibility = hasPause ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnRouteLegMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor)
        {
            return;
        }

        vm.SelectRouteLegByOrderId(stopItem.OrderId);
        QueueMapRefresh(MapRefreshOperation.RouteSelection);
        e.Handled = true;
    }

    private void OnReturnToCompanyLegToggleClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            !stopItem.IsRouteEnd)
        {
            return;
        }

        vm.ToggleReturnToCompanyLegVisibility();
        e.Handled = true;
    }

    private async void OnRouteLegAddPauseMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor)
        {
            return;
        }

        vm.SelectRouteStopByOrderId(stopItem.OrderId);
        await vm.AddPauseAfterSelectedRouteStopAsync();
    }

    private async void OnRouteLegEditPauseMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor)
        {
            return;
        }

        vm.SelectRouteStopByOrderId(stopItem.OrderId);
        await vm.EditPauseAfterSelectedRouteStopAsync();
    }

    private void OnRouteLegRemovePauseMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            sender is not FrameworkElement element ||
            element.DataContext is not RouteStopItem stopItem ||
            stopItem.IsCompanyAnchor)
        {
            return;
        }

        vm.SelectRouteStopByOrderId(stopItem.OrderId);
        vm.RemovePauseAfterSelectedRouteStop();
    }

    private async Task ApplyTemporarySearchPinAsync(bool allowFocus)
    {
        if (!_mapReady || !_mapScriptReady || MapWebView.CoreWebView2 is null || DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        if (!vm.HasTemporarySearchPin)
        {
            await MapWebView.CoreWebView2.ExecuteScriptAsync(
                "if (typeof window.gawelaClearTempSearchMarker === 'function') window.gawelaClearTempSearchMarker();");
            return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            lat = vm.TemporarySearchPinLatitude,
            lon = vm.TemporarySearchPinLongitude,
            label = vm.TemporarySearchPinLabel,
            focus = allowFocus && vm.TemporarySearchPinRevision != _lastFocusedTemporarySearchPinRevision
        });
        await MapWebView.CoreWebView2.ExecuteScriptAsync(
            $"if (typeof window.gawelaSetTempSearchMarker === 'function') window.gawelaSetTempSearchMarker({payload});");
        _lastFocusedTemporarySearchPinRevision = vm.TemporarySearchPinRevision;
    }

    private void RouteStopsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _routeGridDragStart = null;
        _routeGridDragItem = null;
        _routeDragSourceContainer = null;
        ClearRouteDropIndicator();

        if (DataContext is not KarteSectionViewModel vm || !vm.CanReorderRouteStops)
        {
            return;
        }

        if (VisualTreeUtilities.FindAncestor<ScrollBar>(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        var listItem = VisualTreeUtilities.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (listItem?.DataContext is not RouteStopItem item || item.IsCompanyAnchor)
        {
            return;
        }

        if (HasAncestorTag(e.OriginalSource as DependencyObject, "RoutePauseDragHandle"))
        {
            if (!item.HasPauseAfter)
            {
                return;
            }

            _routeGridDragStart = e.GetPosition(RouteStopsList);
            _routeGridDragItem = new RouteDragPayload(item.OrderId, true);
            _routeDragSourceContainer = listItem;
            return;
        }

        if (HasAncestorTag(e.OriginalSource as DependencyObject, "RouteLegSurface"))
        {
            return;
        }

        _routeGridDragStart = e.GetPosition(RouteStopsList);
        _routeGridDragItem = new RouteDragPayload(item.OrderId, false);
        _routeDragSourceContainer = listItem;
    }

    private void RouteStopsList_MouseMove(object sender, MouseEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm || !vm.CanReorderRouteStops)
        {
            _routeGridDragStart = null;
            _routeGridDragItem = null;
            _routeDragSourceContainer = null;
            return;
        }

        if (_routeGridDragStart is null || _routeGridDragItem is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var current = e.GetPosition(RouteStopsList);
        var delta = current - _routeGridDragStart.Value;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var dragItem = _routeGridDragItem;
        _routeGridDragStart = null;
        _routeGridDragItem = null;
        StartRouteDragAutoScroll();
        StartRouteDragVisual(_routeDragSourceContainer, dragItem.IsPauseBlock);
        try
        {
            DragDrop.DoDragDrop(RouteStopsList, new DataObject(typeof(RouteDragPayload), dragItem), DragDropEffects.Move);
        }
        finally
        {
            StopRouteDragAutoScroll();
            StopRouteDragVisual();
            ClearRouteDropIndicator();
            Mouse.SetCursor(Cursors.Arrow);
        }
    }

    private void RouteStopsList_GiveFeedback(object sender, GiveFeedbackEventArgs e)
    {
        Mouse.SetCursor((e.Effects & DragDropEffects.Move) == DragDropEffects.Move
            ? Cursors.Hand
            : Cursors.Arrow);
        e.UseDefaultCursors = false;
        e.Handled = true;
    }

    private void RouteStopsList_DragOver(object sender, DragEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            !vm.CanReorderRouteStops ||
            !e.Data.GetDataPresent(typeof(RouteDragPayload)))
        {
            ClearRouteDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        UpdateRouteDragAutoScrollVelocity(e);
        UpdateRouteDragVisualPosition(e);

        var payload = e.Data.GetData(typeof(RouteDragPayload)) as RouteDragPayload;
        var targetItem = VisualTreeUtilities.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        var targetStop = targetItem?.DataContext as RouteStopItem;
        if (payload is null ||
            string.IsNullOrWhiteSpace(payload.SourceOrderId) ||
            targetItem is null ||
            targetStop is null ||
            targetStop.IsCompanyAnchor)
        {
            ClearRouteDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var sourceStop = vm.RouteStops.FirstOrDefault(x => string.Equals(x.OrderId, payload.SourceOrderId, StringComparison.OrdinalIgnoreCase));
        if (sourceStop is null || sourceStop.IsCompanyAnchor)
        {
            ClearRouteDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var insertAfter = GetInsertAfter(targetItem, e);
        if (!payload.IsPauseBlock && IsNoOpRouteStopDrop(vm, sourceStop, targetStop, insertAfter))
        {
            ClearRouteDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (payload.IsPauseBlock &&
            string.Equals(sourceStop.OrderId, targetStop.OrderId, StringComparison.OrdinalIgnoreCase) &&
            insertAfter)
        {
            ClearRouteDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        SetRouteDropIndicator(vm, targetStop, insertAfter);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void UpdateRouteDragAutoScrollVelocity(DragEventArgs e)
    {
        var stopsViewer = GetActiveRouteStopsScrollViewer();
        if (stopsViewer is null || stopsViewer.ScrollableHeight <= 0)
        {
            _routeDragAutoScrollVelocity = 0d;
            return;
        }

        var pointerY = e.GetPosition(stopsViewer).Y;
        _routeDragAutoScrollVelocity = CalculateRouteDragAutoScrollDelta(
            pointerY,
            stopsViewer.ActualHeight,
            stopsViewer.ScrollableHeight);
    }

    private void StartRouteDragVisual(ListBoxItem? sourceContainer, bool isPauseBlock)
    {
        StopRouteDragVisual();
        if (sourceContainer is null)
        {
            return;
        }

        var previewElement = FindDescendantByTag(
            sourceContainer,
            isPauseBlock ? "RouteLegSurface" : "RouteStopCardSurface") ?? sourceContainer;
        if (previewElement.ActualWidth <= 0 || previewElement.ActualHeight <= 0)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(previewElement);
        var pixelWidth = Math.Max(1, (int)Math.Ceiling(previewElement.ActualWidth * dpi.DpiScaleX));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(previewElement.ActualHeight * dpi.DpiScaleY));
        var snapshot = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        snapshot.Render(previewElement);
        snapshot.Freeze();

        var adornedElement = (UIElement?)RouteStopsScrollViewer ?? RouteStopsList;
        _routeDragAdornerLayer = AdornerLayer.GetAdornerLayer(adornedElement);
        if (_routeDragAdornerLayer is null)
        {
            return;
        }

        _routeDragSourceOriginalOpacity = sourceContainer.Opacity;
        _routeDragSourceContainer = sourceContainer;
        sourceContainer.Opacity = 0.38d;
        _routeDragAdorner = new RouteDragAdorner(
            adornedElement,
            snapshot,
            new Size(previewElement.ActualWidth, previewElement.ActualHeight));
        _routeDragAdornerLayer.Add(_routeDragAdorner);
        _routeDragAdorner.UpdatePosition(Mouse.GetPosition(adornedElement));
    }

    private void UpdateRouteDragVisualPosition(DragEventArgs e)
    {
        if (_routeDragAdorner is null)
        {
            return;
        }

        _routeDragAdorner.UpdatePosition(e.GetPosition(_routeDragAdorner.AdornedElement));
    }

    private void StopRouteDragVisual()
    {
        if (_routeDragAdorner is not null && _routeDragAdornerLayer is not null)
        {
            _routeDragAdornerLayer.Remove(_routeDragAdorner);
        }

        if (_routeDragSourceContainer is not null)
        {
            _routeDragSourceContainer.Opacity = _routeDragSourceOriginalOpacity;
        }

        _routeDragAdorner = null;
        _routeDragAdornerLayer = null;
        _routeDragSourceContainer = null;
        _routeDragSourceOriginalOpacity = 1d;
    }

    private static FrameworkElement? FindDescendantByTag(DependencyObject parent, string tag)
    {
        var childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (var index = 0; index < childCount; index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is FrameworkElement element && string.Equals(element.Tag as string, tag, StringComparison.Ordinal))
            {
                return element;
            }

            var match = FindDescendantByTag(child, tag);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private void StartRouteDragAutoScroll()
    {
        _routeDragAutoScrollVelocity = 0d;
        _routeDragAutoScrollTimer ??= new DispatcherTimer(
            TimeSpan.FromMilliseconds(16),
            DispatcherPriority.Input,
            (_, _) => ApplyRouteDragAutoScroll(),
            Dispatcher);
        _routeDragAutoScrollTimer.Start();
    }

    private void StopRouteDragAutoScroll()
    {
        _routeDragAutoScrollVelocity = 0d;
        _routeDragAutoScrollTimer?.Stop();
    }

    private void ApplyRouteDragAutoScroll()
    {
        if (Math.Abs(_routeDragAutoScrollVelocity) < 0.05d)
        {
            return;
        }

        var stopsViewer = GetActiveRouteStopsScrollViewer();
        if (stopsViewer is null || stopsViewer.ScrollableHeight <= 0)
        {
            return;
        }

        var targetOffset = Math.Clamp(
            stopsViewer.VerticalOffset + _routeDragAutoScrollVelocity,
            0d,
            stopsViewer.ScrollableHeight);
        stopsViewer.ScrollToVerticalOffset(targetOffset);
    }

    private ScrollViewer? GetActiveRouteStopsScrollViewer()
    {
        var listViewer = VisualTreeUtilities.FindDescendant<ScrollViewer>(RouteStopsList);
        if (listViewer is not null && listViewer.ScrollableHeight > 0)
        {
            return listViewer;
        }

        return RouteStopsScrollViewer?.ScrollableHeight > 0 ? RouteStopsScrollViewer : listViewer;
    }

    internal static double CalculateRouteDragAutoScrollDelta(
        double pointerY,
        double viewportHeight,
        double scrollableHeight)
    {
        if (viewportHeight <= 0 || scrollableHeight <= 0)
        {
            return 0d;
        }

        var edgeSize = Math.Min(RouteDragAutoScrollEdgeSize, viewportHeight / 2d);
        if (edgeSize <= 0)
        {
            return 0d;
        }

        if (pointerY < edgeSize)
        {
            var strength = Math.Clamp((edgeSize - Math.Max(0d, pointerY)) / edgeSize, 0d, 1d);
            return -RouteDragAutoScrollMaximumStep * strength * strength;
        }

        var lowerEdgeStart = viewportHeight - edgeSize;
        if (pointerY > lowerEdgeStart)
        {
            var strength = Math.Clamp((Math.Min(viewportHeight, pointerY) - lowerEdgeStart) / edgeSize, 0d, 1d);
            return RouteDragAutoScrollMaximumStep * strength * strength;
        }

        return 0d;
    }

    private void RouteStopsList_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is not KarteSectionViewModel vm ||
            !vm.CanReorderRouteStops ||
            !e.Data.GetDataPresent(typeof(RouteDragPayload)))
        {
            ClearRouteDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var payload = e.Data.GetData(typeof(RouteDragPayload)) as RouteDragPayload;
        var targetItem = VisualTreeUtilities.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        var targetStop = targetItem?.DataContext as RouteStopItem;
        if (payload is null || string.IsNullOrWhiteSpace(payload.SourceOrderId) || targetItem is null || targetStop is null)
        {
            ClearRouteDropIndicator();
            return;
        }

        var insertAfter = GetInsertAfter(targetItem, e);
        var sourceStop = vm.RouteStops.FirstOrDefault(x =>
            string.Equals(x.OrderId, payload.SourceOrderId, StringComparison.OrdinalIgnoreCase));
        if (!payload.IsPauseBlock &&
            (sourceStop is null || IsNoOpRouteStopDrop(vm, sourceStop, targetStop, insertAfter)))
        {
            ClearRouteDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var moved = payload.IsPauseBlock
            ? vm.MovePauseBlockByAnchorOrderIds(payload.SourceOrderId, targetStop.OrderId, insertAfter)
            : vm.MoveRouteStopByOrderIds(payload.SourceOrderId, targetStop.OrderId, insertAfter);

        ClearRouteDropIndicator();
        if (moved && vm.SelectedRouteStop is not null)
        {
            RouteStopsList.SelectedItem = vm.SelectedRouteStop;
            RouteStopsList.ScrollIntoView(vm.SelectedRouteStop);
        }
    }

    private void RouteStopsList_DragLeave(object sender, DragEventArgs e)
    {
        var position = e.GetPosition(RouteStopsList);
        if (position.X >= 0 && position.X <= RouteStopsList.ActualWidth &&
            position.Y >= 0 && position.Y <= RouteStopsList.ActualHeight)
        {
            return;
        }

        _routeDragAutoScrollVelocity = 0d;
        ClearRouteDropIndicator();
    }

    private static bool GetInsertAfter(ListBoxItem targetItem, DragEventArgs e)
    {
        var stopCard = FindDescendantByTag(targetItem, "RouteStopCardSurface");
        if (stopCard?.IsVisible != true)
        {
            stopCard = FindDescendantByTag(targetItem, "RoutePauseCardSurface");
        }

        if (stopCard?.IsVisible == true && stopCard.ActualHeight > 0d)
        {
            var position = e.GetPosition(stopCard);
            return position.Y > stopCard.ActualHeight / 2d;
        }

        var fallbackPosition = e.GetPosition(targetItem);
        return fallbackPosition.Y > targetItem.ActualHeight / 2d;
    }

    private static bool IsNoOpRouteStopDrop(
        KarteSectionViewModel vm,
        RouteStopItem sourceStop,
        RouteStopItem targetStop,
        bool insertAfter)
    {
        var sourceIndex = vm.RouteStops.IndexOf(sourceStop);
        var targetIndex = vm.RouteStops.IndexOf(targetStop);
        if (sourceIndex < 0 || targetIndex < 0)
        {
            return true;
        }

        // Dropping onto the source itself, directly after its predecessor or directly
        // before its successor leaves the route order unchanged.
        return sourceIndex == targetIndex ||
               (insertAfter && targetIndex == sourceIndex - 1) ||
               (!insertAfter && targetIndex == sourceIndex + 1);
    }

    private void SetRouteDropIndicator(KarteSectionViewModel vm, RouteStopItem targetStop, bool insertAfter)
    {
        foreach (var stop in vm.RouteStops)
        {
            stop.IsDropTargetBefore = false;
            stop.IsDropTargetAfter = false;
        }

        targetStop.IsDropTargetBefore = !insertAfter;
        targetStop.IsDropTargetAfter = insertAfter;
    }

    private void ClearRouteDropIndicator()
    {
        if (DataContext is not KarteSectionViewModel vm)
        {
            return;
        }

        foreach (var stop in vm.RouteStops)
        {
            stop.IsDropTargetBefore = false;
            stop.IsDropTargetAfter = false;
        }
    }

    private static bool HasAncestorTag(DependencyObject? child, string tag)
    {
        while (child is not null)
        {
            if (child is FrameworkElement element &&
                string.Equals(element.Tag as string, tag, StringComparison.Ordinal))
            {
                return true;
            }

            child = VisualTreeHelper.GetParent(child);
        }

        return false;
    }

    private static string ResolveDeliveryShape(string? deliveryLabel)
    {
        var normalized = (deliveryLabel ?? string.Empty).Trim();
        if (normalized.Contains("Montage", StringComparison.OrdinalIgnoreCase))
        {
            return "triangle";
        }

        if (normalized.Contains("Verteilung", StringComparison.OrdinalIgnoreCase))
        {
            return "square";
        }

        return "circle";
    }

    private async Task<RoutePdfExportResult> ExportRoutePdfAsync(RouteExportSnapshot snapshot)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Tour als PDF exportieren",
            Filter = "PDF-Datei (*.pdf)|*.pdf",
            FileName = BuildDefaultPdfFileName(snapshot),
            AddExtension = true,
            DefaultExt = ".pdf",
            OverwritePrompt = true
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return RoutePdfExportResult.UserCancelled();
        }

        try
        {
            var tomTomApiKey = (DataContext as KarteSectionViewModel)?.TomTomApiKey;
            var mapImageBytes = await _routeExportService.CaptureMapImageAsync(snapshot, tomTomApiKey);
            var mapImageBase64 = mapImageBytes is null || mapImageBytes.Length == 0
                ? null
                : Convert.ToBase64String(mapImageBytes);
            var html = TourPdfHtmlBuilder.Build(snapshot, mapImageBase64);
            await _routeExportService.ExportPdfAsync(html, dialog.FileName);
            return RoutePdfExportResult.Success($"Tour-PDF gespeichert: {dialog.FileName}");
        }
        catch (Exception ex)
        {
            return RoutePdfExportResult.Failure($"Der PDF-Export ist fehlgeschlagen.\n{ex.Message}");
        }
    }

    private static string BuildDefaultPdfFileName(RouteExportSnapshot snapshot)
    {
        var name = string.IsNullOrWhiteSpace(snapshot.TourName) ? "Tour-Export" : snapshot.TourName.Trim();
        var raw = $"{name}.pdf";
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(raw.Select(ch => invalid.Contains(ch) ? '_' : ch));
    }
}


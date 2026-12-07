using System.Windows;
using System.Windows.Media;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.App.Views.Dialogs;

public sealed record LoadPlanPreview(DrawingImage? Image, bool IsIncomplete);

internal static class LoadPlanPreviewDrawing
{
    public static LoadPlanPreview Create(
        IEnumerable<LoadPlanAreaItem> areas,
        IEnumerable<LoadPlanProductItem> products,
        IReadOnlyList<TourLoadPlanPlacement> placements)
    {
        var validAreas = areas.Where(area => area.HasDimensions).ToList();
        var requiredProducts = products.Where(product => !product.RequiresNoVehicleSpace).ToList();
        if (validAreas.Count == 0 || placements.Count == 0)
            return new LoadPlanPreview(null, requiredProducts.Count > 0);

        var byProductId = requiredProducts.Where(product => product.CanBePlaced)
            .ToLookup(product => product.Id, StringComparer.OrdinalIgnoreCase);
        var byAreaId = placements.ToLookup(placement => placement.LoadingAreaId, StringComparer.OrdinalIgnoreCase);
        var drawing = new DrawingGroup();
        var placedProductIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var x = 0d;
        var maxWidth = validAreas.Max(area => area.WidthCm);
        var productFill = new SolidColorBrush(Color.FromArgb(210, 34, 197, 94));
        var productOutline = new Pen(new SolidColorBrush(Color.FromRgb(21, 128, 61)), 5);
        using (var context = drawing.Open())
        {
            foreach (var area in validAreas)
            {
                var bounds = new Rect(x, (maxWidth - area.WidthCm) / 2d, area.LengthCm, area.WidthCm);
                var fill = area.IsTrailer ? Color.FromRgb(255, 247, 237) : Color.FromRgb(239, 246, 255);
                var outline = area.IsTrailer ? Color.FromRgb(234, 88, 12) : Color.FromRgb(37, 99, 235);
                context.DrawRoundedRectangle(new SolidColorBrush(fill),
                    new Pen(new SolidColorBrush(outline), 7), bounds, 14, 14);

                context.PushClip(new RectangleGeometry(bounds, 14, 14));
                foreach (var placement in byAreaId[area.Id])
                {
                    var product = byProductId[placement.ProductId].FirstOrDefault();
                    if (product is null || !double.IsFinite(placement.Xcm) || !double.IsFinite(placement.Ycm))
                        continue;

                    var length = (placement.IsRotated ? product.DimensionsMm.Width : product.DimensionsMm.Depth) / 10d;
                    var width = (placement.IsRotated ? product.DimensionsMm.Depth : product.DimensionsMm.Width) / 10d;
                    var productBounds = new Rect(bounds.Left + placement.Xcm, bounds.Top + placement.Ycm, length, width);
                    if (!bounds.IntersectsWith(productBounds)) continue;
                    context.DrawRoundedRectangle(productFill, productOutline, productBounds, 8, 8);
                    placedProductIds.Add(product.Id);
                }
                context.Pop();
                x = bounds.Right + 32;
            }
        }

        if (placedProductIds.Count == 0) return new LoadPlanPreview(null, requiredProducts.Count > 0);
        var image = new DrawingImage(drawing);
        image.Freeze();
        return new LoadPlanPreview(image, requiredProducts.Any(product => !placedProductIds.Contains(product.Id)));
    }
}

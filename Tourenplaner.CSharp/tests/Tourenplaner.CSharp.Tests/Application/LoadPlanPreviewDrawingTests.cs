using Tourenplaner.CSharp.App.Views.Dialogs;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.Tests.Application;

public sealed class LoadPlanPreviewDrawingTests
{
    [Fact]
    public void PreviewRequiresAPlacementOnAnAvailableLoadingArea()
    {
        LoadPlanAreaItem[] areas = [new("vehicle:1", 1, false, "Renault", "", 420, 210, 220, 700)];
        LoadPlanProductItem[] products = [new("box", "Packstück", 1, 1, new(800, 1200, 500), 50, "A", "square")];
        var placement = new TourLoadPlanPlacement { ProductId = "box", LoadingAreaId = "vehicle:1", Xcm = 20, Ycm = 15, IsRotated = true };

        var empty = LoadPlanPreviewDrawing.Create(areas, products, []);
        Assert.Null(empty.Image);
        Assert.True(empty.IsIncomplete);
        var preview = LoadPlanPreviewDrawing.Create(areas, products, [placement]);
        Assert.NotNull(preview.Image);
        Assert.True(preview.Image.IsFrozen);
        Assert.False(preview.IsIncomplete);
        placement.LoadingAreaId = "trailer:removed";
        var missingArea = LoadPlanPreviewDrawing.Create(areas, products, [placement]);
        Assert.Null(missingArea.Image);
        Assert.True(missingArea.IsIncomplete);
    }

    [Fact]
    public void PreviewIgnoresProductsThatDoNotNeedSpaceButFlagsMissingDimensions()
    {
        var noSpace = new LoadPlanProductItem("service", "Service", 1, 1, default, 0, "A", "square",
            requiresNoVehicleSpace: true);
        var missingDimensions = new LoadPlanProductItem("box", "Packstück", 1, 1, default, 20, "A", "square");

        Assert.False(LoadPlanPreviewDrawing.Create([], [noSpace], []).IsIncomplete);
        Assert.True(LoadPlanPreviewDrawing.Create([], [noSpace, missingDimensions], []).IsIncomplete);
    }
}

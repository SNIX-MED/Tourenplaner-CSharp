using Tourenplaner.CSharp.App.Views.Dialogs;
using Xunit;

namespace Tourenplaner.CSharp.Tests.Application;

public sealed class LoadPlanSnappingTests
{
    [Theory]
    [InlineData(5, 20, 100, 8, 0, 0)]
    [InlineData(76, 20, 100, 8, 80, 100)]
    [InlineData(36, 20, 100, 8, 40, 60)]
    [InlineData(63, 20, 100, 8, 60, 60)]
    [InlineData(-7, 120, 100, 8, 0, 0)]
    public void SnapsTheNearestAllowedEdge(double position, double size, double area,
        double tolerance, double expectedPosition, double expectedGuide)
    {
        var result = LoadPlanSurfaceControl.SnapAxis(position, size, area, tolerance, [60]);
        Assert.Equal(expectedPosition, result.Position);
        Assert.Equal(expectedGuide, result.Guide);
    }

    [Fact]
    public void ReleasesBeyondTheTolerance()
    {
        var result = LoadPlanSurfaceControl.SnapAxis(49, 20, 100, 8, [60]);
        Assert.Equal(49d, result.Position);
        Assert.Null(result.Guide);
    }
}

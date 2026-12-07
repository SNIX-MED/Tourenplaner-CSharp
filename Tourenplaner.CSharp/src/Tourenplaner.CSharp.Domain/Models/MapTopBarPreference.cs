namespace Tourenplaner.CSharp.Domain.Models;

public sealed record MapTopBarPreference
{
    public bool ShowFilter { get; init; } = true;
    public bool ShowLegend { get; init; } = true;
    public bool ShowPlannedTours { get; init; } = true;
    public bool ShowInfoCards { get; init; }
    public bool ShowWebfleet { get; init; } = true;
    public bool ShowXmlImport { get; init; } = true;
    public bool ShowRouteExport { get; init; } = true;
    public bool ShowUserSelection { get; init; }
    public bool ShowUndo { get; init; } = true;
    public bool ShowRedo { get; init; } = true;
}

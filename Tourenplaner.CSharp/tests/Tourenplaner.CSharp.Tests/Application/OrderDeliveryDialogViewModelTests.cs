using Tourenplaner.CSharp.App.Views.Dialogs;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.Tests.Application;

public sealed class OrderDeliveryDialogViewModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncompleteOrOverlappingPackagesCannotBeSelected(bool overlapping)
    {
        var order = new Order
        {
            Products = [new() { PositionId = "a", Name = "Regal", Quantity = 2 },
                        new() { PositionId = "b", Name = "Kiste", Quantity = 1 }],
            Packages = [new() { Name = "Palette", ProductPositionIds = ["a"] }]
        };
        if (overlapping)
            order.Packages.Add(new() { Name = "Zweite Palette", ProductPositionIds = ["a"] });
        else
            order.Deliveries.Add(new() { Id = "d1", Lines = [new() { OrderProductPositionId = "a", Quantity = 1 }] });

        var model = new OrderDeliveryDialogViewModel(order);
        Assert.Equal(overlapping ? 2 : 1, model.Packages.Count);
        Assert.All(model.Packages, package =>
        {
            Assert.False(package.CanSelect);
            Assert.NotEmpty(package.UnavailableReason);
            package.IsSelected = true;
            Assert.False(package.IsSelected);
        });
        Assert.Equal("b", Assert.Single(model.LooseLines).PositionId);
    }

    [Fact]
    public void PackageSelectionAssignsAllMembersAndKeepsLooseProductsEditable()
    {
        var model = new OrderDeliveryDialogViewModel(new Order
        {
            Products = [new() { PositionId = "a", Name = "Regal", Quantity = 2 },
                        new() { PositionId = "b", Name = "Boden", Quantity = 4 },
                        new() { PositionId = "c", Name = "Kiste", Quantity = 3 }],
            Packages = [new() { Name = "Palette", ProductPositionIds = ["a", "b"], WeightKg = 25 }]
        });
        var package = Assert.Single(model.Packages);
        var loose = Assert.Single(model.LooseLines);
        Assert.Equal("c", loose.PositionId);
        Assert.Contains("25 kg", package.ProductSummary);
        package.IsSelected = true;
        Assert.True(model.TryBuild(out var lines, out var error), error);
        Assert.Equal(new[] { 2, 4 }, lines.Select(line => line.Quantity));
        package.IsSelected = false;
        loose.IsSelected = true;
        loose.QuantityText = "1";
        Assert.True(model.TryBuild(out lines, out error), error);
        Assert.Equal("c", Assert.Single(lines).OrderProductPositionId);
        Assert.Equal(1, lines[0].Quantity);
    }

    [Fact]
    public void PackageConflictUpdatesWhileEditingAndClearsWhenAllMembersAreSelected()
    {
        var order = new Order
        {
            Products = [new() { PositionId = "p1", Name = "Regal", Quantity = 2 },
                        new() { PositionId = "p2", Name = "Fachboden", Quantity = 1 }],
            Packages = [new() { Name = "Palette 1", ProductPositionIds = ["p1", "p2"] }]
        };
        var model = new OrderDeliveryDialogViewModel(order);
        var notifications = new List<string?>();
        model.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        Assert.Empty(model.PackageConflict);
        model.Lines[0].IsSelected = true;
        Assert.Contains(nameof(model.PackageConflict), notifications);
        Assert.Contains("Palette 1", model.PackageConflict);
        Assert.Contains("1 × Fachboden", model.PackageConflict);
        Assert.False(model.TryBuild(out _, out _));
        model.Lines[1].IsSelected = true;
        Assert.Empty(model.PackageConflict);
        Assert.True(model.TryBuild(out _, out var error), error);
        model.Lines[0].QuantityText = "1";
        Assert.False(model.TryBuild(out _, out _));
    }
    [Theory]
    [InlineData("-3", true)]
    [InlineData("3", false)]
    [InlineData("-11", false)]
    public void NegativePositionCanBeAllocatedWithMatchingSign(string input, bool expected)
    {
        var order = new Order { Products = [new() { PositionId = "N", Name = "Abzug", Quantity = -10 }] };
        var model = new OrderDeliveryDialogViewModel(order);
        var line = Assert.Single(model.Lines);
        line.IsSelected = true;
        Assert.Equal(-10, line.Quantity);
        line.QuantityText = input;
        Assert.Equal(expected, model.TryBuild(out var lines, out _));
        if (expected) Assert.Equal(-3, Assert.Single(lines).Quantity);
    }

    [Fact]
    public void NewPartialDelivery_PrefillsBothDatesFromMainDeliveryDate()
    {
        var order = new Order
        {
            ScheduledDate = new DateOnly(2026, 10, 12),
            DeliveryDate = new DateOnly(2026, 10, 20),
            Products = [new OrderProductInfo { PositionId = "P1", Name = "Produkt", Quantity = 3 }]
        };

        var viewModel = new OrderDeliveryDialogViewModel(order);

        Assert.Equal(new DateTime(2026, 10, 20), viewModel.Delivery1PlannedDate);
        Assert.Equal(new DateTime(2026, 10, 20), viewModel.Delivery2PlannedDate);
    }

    [Fact]
    public void NewPartialDelivery_DoesNotUseOrderDateAsDeliveryDate()
    {
        var order = new Order
        {
            ScheduledDate = new DateOnly(2026, 10, 12),
            Products = [new OrderProductInfo { PositionId = "P1", Name = "Produkt", Quantity = 3 }]
        };

        var viewModel = new OrderDeliveryDialogViewModel(order);

        Assert.Null(viewModel.Delivery1PlannedDate);
        Assert.Null(viewModel.Delivery2PlannedDate);
    }

    [Fact]
    public void NewPartialDelivery_PrefillsBothDeliveryNotesFromOrderNote()
    {
        var order = new Order
        {
            Notes = "Hauptauftragsnotiz",
            Products = [new OrderProductInfo { PositionId = "P1", Name = "Produkt", Quantity = 3 }]
        };

        var viewModel = new OrderDeliveryDialogViewModel(order);

        Assert.Equal("Hauptauftragsnotiz", viewModel.Delivery1Notes);
        Assert.Equal("Hauptauftragsnotiz", viewModel.Delivery2Notes);
    }

    [Fact]
    public void SelectingProduct_UsesFullRemainingQuantityAndBuildsLine()
    {
        var order = new Order
        {
            Products = [new OrderProductInfo { PositionId = "P1", Name = "Produkt", Quantity = 3 }]
        };
        var viewModel = new OrderDeliveryDialogViewModel(order);

        viewModel.Lines[0].IsSelected = true;

        Assert.Equal("3", viewModel.Lines[0].QuantityText);
        Assert.True(viewModel.TryBuild(out var lines, out _));
        Assert.Equal(3, Assert.Single(lines).Quantity);
    }

    [Fact]
    public void SelectingProduct_UsesRemainingQuantityInsteadOfOriginalOrderQuantity()
    {
        var order = new Order
        {
            Products = [new OrderProductInfo { PositionId = "P1", Name = "Produkt", Quantity = 10 }],
            Deliveries =
            [
                new OrderDelivery
                {
                    Id = "D1",
                    SequenceNumber = 1,
                    Lines = [new OrderDeliveryLine { OrderProductPositionId = "P1", Quantity = 4 }]
                }
            ]
        };
        var viewModel = new OrderDeliveryDialogViewModel(order);

        viewModel.Lines[0].IsSelected = true;

        Assert.Equal("6", viewModel.Lines[0].QuantityText);
    }

    [Fact]
    public void QuantityAboveRemainder_IsRejected()
    {
        var order = new Order
        {
            Products = [new OrderProductInfo { PositionId = "P1", Name = "Produkt", Quantity = 3 }]
        };
        var viewModel = new OrderDeliveryDialogViewModel(order);
        viewModel.Lines[0].IsSelected = true;
        viewModel.Lines[0].QuantityText = "4";

        Assert.False(viewModel.TryBuild(out _, out var error));
        Assert.Contains("Restmenge", error);
    }

    [Fact]
    public void InvalidQuantityText_IsRejected()
    {
        var order = new Order
        {
            Products = [new OrderProductInfo { PositionId = "P1", Name = "Produkt", Quantity = 3 }]
        };
        var viewModel = new OrderDeliveryDialogViewModel(order);
        viewModel.Lines[0].IsSelected = true;
        viewModel.Lines[0].QuantityText = "abc";

        Assert.False(viewModel.TryBuild(out _, out _));
    }
}

using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tourenplaner.CSharp.App.ViewModels.Sections;
using Tourenplaner.CSharp.App.Views.Sections;
using Tourenplaner.CSharp.Domain.Models;

namespace Tourenplaner.CSharp.Tests.Application;

public sealed class KalenderSectionViewTests
{
    [Theory]
    [InlineData("", "", true)]
    [InlineData("11:00", "", true)]
    [InlineData("", "12:00", true)]
    [InlineData("11:00", "12:30", true)]
    [InlineData("9:00", "12:00", false)]
    [InlineData("11:00", "24:00", false)]
    [InlineData("11:00", "10:59", false)]
    public void ManualEntryValidatesOptionalTimeRange(string start, string end, bool valid)
    {
        Assert.Equal(valid, KalenderSectionViewModel.GetManualEntryTimeError(start, end) is null);
    }

    [Fact]
    public void CalendarRendersTourAndManualDeleteActionsAndAbsenceNote()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var date = new DateTime(2026, 12, 7);
                var week = new CalendarWeekItem(date);
                var entry = new CalendarAgendaEntry { TourId = 1, Title = "Dienstagstour", StopCount = 4 };
                var manual = new CalendarAgendaEntry { ManualEntryId = "manual", IsManual = true, Title = "Termin" };
                var absence = new CalendarAgendaEntry
                {
                    Title = "Abwesend",
                    Description = "Erste Zeile\r\nZweite Zeile",
                    ResourceAbsence = new CalendarResourceAbsence(CalendarResourceKind.Employee, "employee", new ResourceUnavailabilityPeriod())
                };
                week.Days.Add(new UpcomingDayCardItem { Date = date, AgendaEntries = [entry, manual, absence] });
                var view = new KalenderSectionView
                {
                    DataContext = new { UpcomingWeeks = new[] { week } }
                };

                var bounds = new Rect(0, 0, 1000, 700);
                view.Measure(bounds.Size);
                view.Arrange(bounds);
                view.UpdateLayout();

                var button = Assert.Single(FindVisuals<Button>(view), candidate => ReferenceEquals(candidate.DataContext, entry));
                button.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Assert.Contains(button.ContextMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Tour löschen"));
                var manualButton = Assert.Single(FindVisuals<Button>(view), candidate => ReferenceEquals(candidate.DataContext, manual));
                manualButton.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Assert.Contains(manualButton.ContextMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Eintrag löschen"));
                var absenceButton = Assert.Single(FindVisuals<Button>(view), candidate => ReferenceEquals(candidate.DataContext, absence));
                var preview = Assert.Single(FindVisuals<TextBlock>(absenceButton), text => text.Text == "Erste Zeile Zweite Zeile");
                Assert.Equal(TextWrapping.NoWrap, preview.TextWrapping);
                Assert.Equal(TextTrimming.CharacterEllipsis, preview.TextTrimming);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static IEnumerable<T> FindVisuals<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var descendant in FindVisuals<T>(child)) yield return descendant;
        }
    }
}

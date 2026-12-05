using EnergyBillingEngine.Domain;
using Shouldly;

namespace EnergyBillingEngine.Tests.Unit.Domain;

public sealed class GermanCalendarTests
{
    [Theory]
    [InlineData(2026, 3, 29, 23)]
    [InlineData(2026, 10, 25, 25)]
    [InlineData(2026, 3, 28, 24)]
    [InlineData(2026, 6, 15, 24)]
    [InlineData(2027, 3, 28, 23)]
    [InlineData(2027, 10, 31, 25)]
    public void Days_last_23_24_or_25_hours(int year, int month, int day, int hours)
    {
        GermanCalendar.LengthOf(new DateOnly(year, month, day)).ShouldBe(TimeSpan.FromHours(hours));
    }

    [Theory]
    [InlineData("2030-03-31T22:30:00Z", 2030, 4, 1)]
    [InlineData("2030-03-31T21:59:59Z", 2030, 3, 31)]
    [InlineData("2030-12-31T22:59:59Z", 2030, 12, 31)]
    [InlineData("2030-12-31T23:00:00Z", 2031, 1, 1)]
    public void The_german_day_of_an_instant_follows_local_midnight(string instant, int year, int month, int day)
    {
        GermanCalendar.DayOf(DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture)).ShouldBe(new DateOnly(year, month, day));
    }

    [Fact]
    public void Midnight_carries_the_offset_of_winter_or_summer_time()
    {
        GermanCalendar.StartOfDay(new DateOnly(2026, 1, 15)).Offset.ShouldBe(TimeSpan.FromHours(1));
        GermanCalendar.StartOfDay(new DateOnly(2026, 7, 15)).Offset.ShouldBe(TimeSpan.FromHours(2));
    }
}

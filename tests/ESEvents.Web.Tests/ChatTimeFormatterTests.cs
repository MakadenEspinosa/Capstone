using ESEvents.Web.Services;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class ChatTimeFormatterTests
{
    [Theory]
    [InlineData(7, 0, "12:00 AM")]
    [InlineData(19, 0, "12:00 PM")]
    [InlineData(6, 45, "11:45 PM")]
    public void FormatMessageTime_UsesTwelveHourLocalTime(int hour, int minute, string expected)
    {
        var utc = new DateTime(2026, 12, 4, hour, minute, 0, DateTimeKind.Utc);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Denver");

        Assert.Equal(expected, ChatTimeFormatter.FormatMessageTime(utc, zone));
    }

    [Theory]
    [InlineData(2026, 3, 8, 6, 30, 1, 30)]
    [InlineData(2026, 3, 8, 7, 30, 3, 30)]
    public void ToBrowserTime_UsesOffsetAtMessageTime(
        int year, int month, int day, int hour, int minute, int expectedHour, int expectedMinute)
    {
        var utc = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Utc);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        var local = ChatTimeFormatter.ToBrowserTime(utc, zone);

        Assert.Equal(new DateTime(year, month, day, expectedHour, expectedMinute, 0), local);
    }

    [Fact]
    public void ToBrowserTime_UsesLocalDateForUnspecifiedUtcTimestamp()
    {
        var storedUtc = new DateTime(2026, 12, 4, 1, 15, 0, DateTimeKind.Unspecified);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");

        var local = ChatTimeFormatter.ToBrowserTime(storedUtc, zone);

        Assert.Equal(new DateTime(2026, 12, 3, 17, 15, 0), local);
    }

    [Theory]
    [InlineData("Asia/Kolkata")]
    [InlineData("Asia/Calcutta")]
    public void ToBrowserTime_SupportsHalfHourOffsets(string timeZoneId)
    {
        var utc = new DateTime(2026, 12, 4, 1, 15, 0, DateTimeKind.Utc);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);

        var local = ChatTimeFormatter.ToBrowserTime(utc, zone);

        Assert.Equal(new DateTime(2026, 12, 4, 6, 45, 0), local);
    }
}

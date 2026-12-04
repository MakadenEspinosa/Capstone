using System.Globalization;

namespace ESEvents.Web.Services;

public static class ChatTimeFormatter
{
    public static DateTime ToBrowserTime(DateTime timestampUtc, TimeZoneInfo browserTimeZone) =>
        TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(timestampUtc, DateTimeKind.Utc), browserTimeZone);

    public static string FormatMessageTime(DateTime timestampUtc, TimeZoneInfo browserTimeZone) =>
        ToBrowserTime(timestampUtc, browserTimeZone).ToString("h:mm tt", CultureInfo.InvariantCulture);
}

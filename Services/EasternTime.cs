namespace CareConnect.Services
{
    /// <summary>
    /// Eastern Time (EST in winter, EDT in summer) helpers. Dates are stored in UTC; the dashboard shows
    /// and groups them by the Eastern day so "today" matches the clock in the top bar.
    /// </summary>
    public static class EasternTime
    {
        private static readonly TimeZoneInfo Zone = Find();

        private static TimeZoneInfo Find()
        {
            foreach (var id in new[] { "America/New_York", "Eastern Standard Time" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
            }
            return TimeZoneInfo.CreateCustomTimeZone("EST", TimeSpan.FromHours(-5), "EST", "EST");
        }

        private static DateTime AsUtc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

        public static DateTime FromUtc(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(AsUtc(utc), Zone);

        /// <summary>"EST" or "EDT" for that moment.</summary>
        public static string Label(DateTime utc) => Zone.IsDaylightSavingTime(FromUtc(utc)) ? "EDT" : "EST";

        /// <summary>"2024-11-15 08:30:45 EST" for a stored UTC time.</summary>
        public static string Format(DateTime utc) => FromUtc(utc).ToString("yyyy-MM-dd HH:mm:ss") + " " + Label(utc);

        /// <summary>The UTC moment at which the current Eastern day began (midnight Eastern).</summary>
        public static DateTime TodayStartUtc()
        {
            var localDay = FromUtc(DateTime.UtcNow).Date;
            var unspecified = DateTime.SpecifyKind(localDay, DateTimeKind.Unspecified);
            return TimeZoneInfo.ConvertTimeToUtc(unspecified, Zone);
        }
    }
}

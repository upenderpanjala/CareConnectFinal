namespace CareConnect.Services
{
    /// <summary>Time-range choices for the Monitoring message log (all times UTC).</summary>
    public static class LogRange
    {
        public static readonly string[] Keys = { "today", "24h", "7d", "30d", "all" };

        public static string Normalize(string? r)
        {
            var k = (r ?? "").Trim().ToLowerInvariant();
            return Array.IndexOf(Keys, k) >= 0 ? k : "today";
        }

        public static DateTime Since(string range) => range switch
        {
            "24h" => DateTime.UtcNow.AddHours(-24),
            "7d"  => DateTime.UtcNow.AddDays(-7),
            "30d" => DateTime.UtcNow.AddDays(-30),
            "all" => new DateTime(2000, 1, 1),
            _     => EasternTime.TodayStartUtc()
        };

        public static string Label(string range) => range switch
        {
            "24h" => "Last 24 h",
            "7d"  => "Last 7 days",
            "30d" => "Last 30 days",
            "all" => "All time",
            _     => "Today"
        };
    }
}

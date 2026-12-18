using CareConnect.Models;
using CareConnect.Services;

namespace CareConnect.Tests
{
    public class MessageJobRunnerTests
    {
        private static List<MbField> F(params (string name, string type, bool req)[] f)
            => f.Select(x => new MbField { Name = x.name, Type = x.type, DbCol = x.name, Required = x.req }).ToList();

        [Theory]
        [InlineData("Patients", true)]
        [InlineData("Order Date", true)]
        [InlineData("Bad;Name", false)]
        [InlineData("1abc", false)]
        [InlineData("", false)]
        [InlineData("a]b", false)]
        public void ValidIdent_only_allows_safe_names(string name, bool ok)
            => Assert.Equal(ok, MessageJobRunner.ValidIdent(name));

        [Theory]
        [InlineData("dbo.Patients", "[dbo].[Patients]")]
        [InlineData("Patients", "[Patients]")]
        [InlineData("a.b.c", null)]
        [InlineData("x;DROP TABLE y", null)]
        [InlineData(null, null)]
        public void QuoteTable_quotes_or_refuses(string? table, string? expected)
            => Assert.Equal(expected, MessageJobRunner.QuoteTable(table));

        [Fact]
        public void ParseSchema_reads_good_json_and_survives_bad_json()
        {
            var ok = MessageJobRunner.ParseSchema("[{\"name\":\"A\",\"type\":\"integer\",\"dbCol\":\"A\",\"required\":true}]");
            Assert.Single(ok);
            Assert.True(ok[0].Required);
            Assert.Empty(MessageJobRunner.ParseSchema("not json"));
        }

        [Fact]
        public void ParseRecords_json_flattens_nested_objects()
        {
            var job = new MessageJob { FileFormat = "Json" };
            var rows = MessageJobRunner.ParseRecords("[{\"a\":\"1\",\"b\":{\"c\":\"x\"}},{\"a\":\"2\"}]", job, F(), out var err);
            Assert.Null(err);
            Assert.Equal(2, rows.Count);
            Assert.Equal("x", rows[0]["b.c"]);
        }

        [Fact]
        public void ParseRecords_csv_maps_by_header_and_handles_quoted_commas()
        {
            var job = new MessageJob { FileFormat = "Csv", HasHeader = true };
            var rows = MessageJobRunner.ParseRecords("Amount,JobId\n10,BJ-1\n\"1,5\",BJ-2", job, F(("JobId", "string", false), ("Amount", "decimal", false)), out var err);
            Assert.Null(err);
            Assert.Equal(2, rows.Count);
            Assert.Equal("BJ-1", rows[0]["JobId"]);
            Assert.Equal("1,5", rows[1]["Amount"]);
        }

        [Theory]
        [InlineData("~")]
        [InlineData("]")]
        [InlineData(";")]
        [InlineData("-")]
        [InlineData("~~")]
        public void ParseRecords_delimited_with_any_separator(string sep)
        {
            var job = new MessageJob { FileFormat = "Delimited", Delimiter = sep, HasHeader = true };
            var text = "JobId" + sep + "Amount\nBJ-1" + sep + "10\nBJ-2" + sep + "20";
            var rows = MessageJobRunner.ParseRecords(text, job, F(("JobId", "string", false), ("Amount", "decimal", false)), out var err);
            Assert.Null(err);
            Assert.Equal(2, rows.Count);
            Assert.Equal("BJ-2", rows[1]["JobId"]);
            Assert.Equal("20", rows[1]["Amount"]);
        }

        [Fact]
        public void ParseRecords_delimited_tab_typed_as_backslash_t()
        {
            var job = new MessageJob { FileFormat = "Delimited", Delimiter = "\\t", HasHeader = false };
            var rows = MessageJobRunner.ParseRecords("BJ-1\t10", job, F(("JobId", "string", false), ("Amount", "decimal", false)), out var err);
            Assert.Null(err);
            Assert.Equal("10", rows[0]["Amount"]);
        }

        [Fact]
        public void ParseRecords_delimited_without_header_uses_field_order()
        {
            var job = new MessageJob { FileFormat = "Delimited", Delimiter = "|", HasHeader = false };
            var rows = MessageJobRunner.ParseRecords("x|y", job, F(("A", "string", false), ("B", "string", false)), out var err);
            Assert.Null(err);
            Assert.Equal("x", rows[0]["A"]);
            Assert.Equal("y", rows[0]["B"]);
        }

        [Fact]
        public void ParseRecords_reports_broken_json()
        {
            var job = new MessageJob { FileFormat = "Json" };
            MessageJobRunner.ParseRecords("{\"a\":", job, F(), out var err);
            Assert.NotNull(err);
        }

        [Fact]
        public void ToRow_converts_each_value_to_its_type()
        {
            var fields = F(("Id", "integer", true), ("Amt", "decimal", false), ("Ok", "boolean", false), ("D", "date", false), ("S", "string", false));
            var rec = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                { ["Id"] = "42", ["Amt"] = "250.50", ["Ok"] = "yes", ["D"] = "2026-12-13", ["S"] = " hi " };
            var err = MessageJobRunner.ToRow(rec, fields, out var v);
            Assert.Null(err);
            Assert.Equal(42L, v[0]);
            Assert.Equal(250.50m, v[1]);
            Assert.Equal(true, v[2]);
            Assert.Equal(new DateTime(2026, 12, 13), v[3]);
            Assert.Equal("hi", v[4]);
        }

        [Fact]
        public void ToRow_rejects_a_missing_required_value()
        {
            var err = MessageJobRunner.ToRow(new Dictionary<string, string?> { ["Id"] = "" }, F(("Id", "integer", true)), out _);
            Assert.NotNull(err);
            Assert.Contains("required", err);
        }

        [Fact]
        public void ToRow_rejects_a_value_of_the_wrong_type()
        {
            var err = MessageJobRunner.ToRow(new Dictionary<string, string?> { ["Id"] = "abc" }, F(("Id", "integer", false)), out _);
            Assert.NotNull(err);
            Assert.Contains("not a valid", err);
        }

        [Fact]
        public void ToRow_turns_an_optional_empty_value_into_null()
        {
            var err = MessageJobRunner.ToRow(new Dictionary<string, string?> { ["S"] = "" }, F(("S", "string", false)), out var v);
            Assert.Null(err);
            Assert.Equal(DBNull.Value, v[0]);
        }

        [Fact]
        public void ComputeNext_interval_never_goes_below_five_minutes()
        {
            var from = new DateTime(2026, 12, 13, 12, 0, 0);
            Assert.Equal(from.AddMinutes(10), MessageJobRunner.ComputeNext(new MessageJob { ScheduleType = "Interval", IntervalMinutes = 10 }, from));
            Assert.Equal(from.AddMinutes(5), MessageJobRunner.ComputeNext(new MessageJob { ScheduleType = "Interval", IntervalMinutes = 1 }, from));
        }

        [Fact]
        public void ComputeNext_daily_picks_today_or_tomorrow()
        {
            var job = new MessageJob { ScheduleType = "Daily", ScheduleTime = "02:00" };
            Assert.Equal(new DateTime(2026, 12, 13, 2, 0, 0), MessageJobRunner.ComputeNext(job, new DateTime(2026, 12, 13, 1, 0, 0)));
            Assert.Equal(new DateTime(2026, 12, 14, 2, 0, 0), MessageJobRunner.ComputeNext(job, new DateTime(2026, 12, 13, 3, 0, 0)));
        }

        [Fact]
        public void ComputeNext_weekly_finds_the_next_chosen_weekday()
        {
            // 2026-12-13 is a Sunday.
            var from = new DateTime(2026, 12, 13, 10, 0, 0);
            Assert.Equal(new DateTime(2026, 12, 14, 9, 0, 0), MessageJobRunner.ComputeNext(new MessageJob { ScheduleType = "Weekly", ScheduleDay = 1, ScheduleTime = "09:00" }, from));
            Assert.Equal(new DateTime(2026, 12, 20, 9, 0, 0), MessageJobRunner.ComputeNext(new MessageJob { ScheduleType = "Weekly", ScheduleDay = 0, ScheduleTime = "09:00" }, from));
        }

        [Fact]
        public void ComputeNext_with_a_broken_time_falls_back_to_2am()
        {
            var next = MessageJobRunner.ComputeNext(new MessageJob { ScheduleType = "Daily", ScheduleTime = "xx" }, new DateTime(2026, 12, 13, 3, 0, 0));
            Assert.Equal(new DateTime(2026, 12, 14, 2, 0, 0), next);
        }
    }
}

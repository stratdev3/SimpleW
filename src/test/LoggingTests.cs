using System.Diagnostics;
using SimpleW.Observability;
using Xunit;

namespace test {

    [CollectionDefinition("Logger state", DisableParallelization = true)]
    public sealed class LoggerStateCollection { }

    [Collection("Logger state")]
    public sealed class LoggingTests : IDisposable {
        private readonly Action<LogEntry>? _previousSink = Log.Sink;
        private readonly LogLevel _previousLevel = Log.MinimumLevel;
        private readonly List<LogEntry> _entries = new();

        public LoggingTests() {
            Log.SetSink(_entries.Add, LogLevel.Information);
        }

        public static IEnumerable<object[]> AlwaysCases() {
            foreach (LogLevel minimum in Enum.GetValues<LogLevel>().Where(level => level != LogLevel.Always)) {
                for (int entryPoint = 0; entryPoint < 3; entryPoint++) {
                    yield return new object[] { minimum, entryPoint };
                }
            }
        }

        [Theory]
        [MemberData(nameof(AlwaysCases))]
        public void Always_Bypasses_Every_Minimum_From_Every_Entry_Point(LogLevel minimum, int entryPoint) {
            Log.MinimumLevel = minimum;
            using var activity = new Activity("logging-test").SetIdFormat(ActivityIdFormat.W3C).Start();
            long before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string expectedSource = "source";

            switch (entryPoint) {
                case 0:
                    Log.Always(expectedSource, "message");
                    break;
                case 1:
                    ILogger logger = new Logger(expectedSource);
                    logger.Always("message");
                    break;
                case 2:
                    ILogger genericLogger = new Logger<LoggingTests>();
                    expectedSource = typeof(LoggingTests).FullName!;
                    genericLogger.Always("message");
                    break;
            }

            var entry = Assert.Single(_entries);
            Assert.Equal(LogLevel.Always, entry.Level);
            Assert.True(Log.IsEnabledFor(LogLevel.Always));
            Assert.Equal(expectedSource, entry.Source);
            Assert.Equal("message", entry.Message);
            Assert.Null(entry.Exception);
            Assert.InRange(entry.TimestampUnixMs, before, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            Assert.Equal(activity.TraceId, entry.TraceId);
            Assert.Equal(activity.SpanId, entry.SpanId);
            Assert.Equal("A", entry.LevelName1Len);
            Assert.Equal("AW", entry.LevelName2Len);
            Assert.Equal("ALW", entry.LevelName3Len);
            Assert.Equal("ALWA", entry.LevelName4Len);
            Assert.Equal("ALWAY", entry.LevelName5Len);
            Assert.Equal("😎", entry.LevelSmiley);
            Assert.Equal(minimum, Log.MinimumLevel);
        }

        [Theory]
        [InlineData(LogLevel.Trace)]
        [InlineData(LogLevel.Debug)]
        [InlineData(LogLevel.Information)]
        [InlineData(LogLevel.Warning)]
        [InlineData(LogLevel.Error)]
        [InlineData(LogLevel.Fatal)]
        public void Ordinary_Logs_Respect_Minimum(LogLevel minimum) {
            Log.MinimumLevel = minimum;

            Log.Trace("source", "trace");
            Log.Debug("source", "debug");
            Log.Info("source", "info");
            Log.Warn("source", "warn");
            Log.Error("source", "error");
            Log.Fatal("source", "fatal");

            var expectedLevels = Enum.GetValues<LogLevel>().Where(level => level != LogLevel.Always && level >= minimum).ToArray();
            Assert.Equal(expectedLevels, _entries.Select(entry => entry.Level).ToArray());
            foreach (LogLevel level in Enum.GetValues<LogLevel>()) {
                Assert.Equal(level >= minimum, Log.IsEnabledFor(level));
            }
        }

        [Fact]
        public void Always_Without_Sink_Does_Not_Throw() {
            Log.RemoveSink(_entries.Add);
            Log.MinimumLevel = LogLevel.Fatal;

            Log.Always("source", "message");
            new Logger("source").Always("message");
            new Logger<LoggingTests>().Always("message");

            Assert.Null(Log.Sink);
            Assert.False(Log.IsEnabled);
            Assert.All(Enum.GetValues<LogLevel>(), level => Assert.False(Log.IsEnabledFor(level)));
            Assert.Empty(_entries);
        }

        [Fact]
        public void Always_Is_Delivered_To_Each_Registered_Sink() {
            var otherEntries = new List<LogEntry>();
            Log.AddSink(otherEntries.Add);
            Log.MinimumLevel = LogLevel.Fatal;

            Log.Always("source", "message");

            var entry = Assert.Single(_entries);
            Assert.Equal(LogLevel.Always, entry.Level);
            Assert.Equal(entry, Assert.Single(otherEntries));
        }

        [Fact]
        public void Positional_Entry_Defaults_To_Normal_Information_Presentation() {
            var entry = new LogEntry(0, LogLevel.Information, "source", "message", null);

            Assert.Equal("I", entry.LevelName1Len);
            Assert.Equal("IN", entry.LevelName2Len);
            Assert.Equal("INF", entry.LevelName3Len);
            Assert.Equal("INFO", entry.LevelName4Len);
            Assert.Equal("INFOR", entry.LevelName5Len);
            Assert.Equal("😴", entry.LevelSmiley);
        }

        [Fact]
        public void Filtered_Factories_Are_Not_Evaluated_After_Always() {
            Log.MinimumLevel = LogLevel.Fatal;
            Log.Always("source", "message");

            Log.Trace("source", () => throw new InvalidOperationException("Trace factory was called"));
            Log.Debug("source", () => throw new InvalidOperationException("Debug factory was called"));

            Assert.Single(_entries);
        }

        [Fact]
        public void MinimumLevel_Rejects_Always_Without_Changing_The_Current_Level() {
            Log.MinimumLevel = LogLevel.Warning;

            var exception = Assert.Throws<ArgumentOutOfRangeException>(() => Log.MinimumLevel = LogLevel.Always);

            Assert.Equal(LogLevel.Always, exception.ActualValue);
            Assert.Equal(LogLevel.Warning, Log.MinimumLevel);
            Log.Always("source", "message");
            Assert.Equal(LogLevel.Always, Assert.Single(_entries).Level);
        }

        [Fact]
        public void SetSink_Rejects_Always_Without_Replacing_The_Sink_Or_Minimum() {
            var previousSink = Log.Sink;
            var otherEntries = new List<LogEntry>();

            Assert.Throws<ArgumentOutOfRangeException>(() => Log.SetSink(otherEntries.Add, LogLevel.Always));

            Assert.Same(previousSink, Log.Sink);
            Assert.Equal(LogLevel.Information, Log.MinimumLevel);
            Log.Info("source", "message");
            Assert.Single(_entries);
            Assert.Empty(otherEntries);
        }

        public void Dispose() {
            Log.SetSink(_previousSink!, _previousLevel);
        }
    }
}

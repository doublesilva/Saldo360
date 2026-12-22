using System.Globalization;
using Saldo360.Application.Notifications;
using Saldo360.Domain.Notifications;

namespace Saldo360.Tests.Application;

[Trait("Category", "CORE")]
[Trait("Area", "Notifications")]
public sealed class TelegramSummaryScheduleTests
{
    // 22/12/2026 é terça-feira; 08:00 em Brasília = 11:00 UTC.
    [Theory]
    [InlineData("Daily", null, null, "2026-12-22T10:59:00Z", "2026-12-22T11:00:00Z")]
    [InlineData("Daily", null, null, "2026-12-22T11:00:00Z", "2026-12-23T11:00:00Z")]
    [InlineData("Daily", null, null, "2026-12-23T01:30:00Z", "2026-12-23T11:00:00Z")] // ainda é dia 22 em Brasília
    [InlineData("Weekly", 1, null, "2026-12-22T15:00:00Z", "2026-12-28T11:00:00Z")]
    [InlineData("Weekly", 2, null, "2026-12-22T10:00:00Z", "2026-12-22T11:00:00Z")]
    [InlineData("Monthly", null, 5, "2026-12-22T15:00:00Z", "2027-01-05T11:00:00Z")]
    [InlineData("Monthly", null, 28, "2027-02-01T00:00:00Z", "2027-02-28T11:00:00Z")]
    public void NextAfter_UsesBrasiliaTime(string frequency, int? weekday, int? day, string from, string expected) =>
        Assert.Equal(At(expected), new TelegramSummarySchedule(Enum.Parse<TelegramSummaryFrequency>(frequency), weekday, day, 8 * 60).NextAfter(At(from)));

    [Theory]
    [InlineData(TelegramSummaryFrequency.Daily, 1, null, 480)]
    [InlineData(TelegramSummaryFrequency.Weekly, null, null, 480)]
    [InlineData(TelegramSummaryFrequency.Weekly, 7, null, 480)]
    [InlineData(TelegramSummaryFrequency.Monthly, null, 29, 480)]
    [InlineData(TelegramSummaryFrequency.Daily, null, null, 1440)]
    public void IncompleteSchedule_IsInvalid(TelegramSummaryFrequency frequency, int? weekday, int? day, int minute) =>
        Assert.False(new TelegramSummarySchedule(frequency, weekday, day, minute).IsValid);

    [Theory]
    [InlineData("https://app.example.test/visao?competence=2026-12&token=x", "https://app.example.test")]
    [InlineData("http://app.example.test", null)]
    [InlineData("", null)]
    public void AppUrl_NeverCarriesPathOrParameters(string configured, string? expected) => Assert.Equal(expected, new TelegramOptions { AppUrl = configured }.SafeAppUrl);

    private static DateTimeOffset At(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
}

using AgentsToTabs.Core.Domain;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class ForecastTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Reset = Now.AddHours(3);

    [Fact]
    public void SteadyUseThatRunsOutBeforeTheResetGivesATime()
    {
        var at = UsageForecast.RunsOutAt([new(Now.AddMinutes(-30), 40, Reset), new(Now.AddMinutes(-15), 50, Reset), new(Now, 60, Reset)], Now);
        Assert.Equal(Now.AddMinutes(60), at);
    }

    [Fact]
    public void NoForecastWhenItWouldOutlastTheResetOrDataIsThin()
    {
        Assert.Null(UsageForecast.RunsOutAt([new(Now.AddMinutes(-60), 59, Reset), new(Now, 60, Reset)], Now));
        Assert.Null(UsageForecast.RunsOutAt([new(Now.AddMinutes(-5), 40, Reset), new(Now, 60, Reset)], Now));
        Assert.Null(UsageForecast.RunsOutAt([new(Now, 60, Reset)], Now));
        Assert.Null(UsageForecast.RunsOutAt([new(Now.AddMinutes(-30), 60, Reset), new(Now, 60, Reset)], Now));
        Assert.Null(UsageForecast.RunsOutAt([new(Now.AddMinutes(-30), 40, Now.AddMinutes(-1)), new(Now.AddMinutes(-20), 60, Now.AddMinutes(-1))], Now));
        Assert.Null(UsageForecast.RunsOutAt([new(Now.AddHours(-3), 10, Reset), new(Now.AddHours(-2), 90, Reset)], Now));
    }

    [Fact]
    public void ANewWindowIgnoresReadingsFromTheOldOne()
    {
        var oldReset = Now.AddMinutes(30);
        var at = UsageForecast.RunsOutAt([new(Now.AddMinutes(-40), 95, oldReset), new(Now.AddMinutes(-20), 10, Reset), new(Now, 30, Reset)], Now);
        Assert.Equal(Now.AddMinutes(70), at);
    }
}

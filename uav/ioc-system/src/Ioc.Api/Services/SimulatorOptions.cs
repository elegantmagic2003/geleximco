namespace Ioc.Api.Services;

public sealed class SimulatorOptions
{
    public const string SectionName = "Simulator";

    public double TimeScale { get; init; } = 10;
    public int PositionUpdateIntervalMilliseconds { get; init; } = 250;
}

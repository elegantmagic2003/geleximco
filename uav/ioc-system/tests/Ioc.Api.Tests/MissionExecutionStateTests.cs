using Ioc.Api.Domain;
using Ioc.Api.Services;

namespace Ioc.Api.Tests;

public sealed class MissionExecutionStateTests
{
    [Fact]
    public void Paused_execution_remains_active_and_can_resume_same_waypoint()
    {
        var now = DateTimeOffset.UtcNow;
        var definition = new MissionDefinition(
            Guid.NewGuid(), "Route", "UAV-01", "DOCK-01", MissionType.Patrol, 1,
            MissionDefinitionStatus.Active,
            [new MissionWaypoint(1, 20.99, 105.86, 60, AltitudeReference.RelativeToHome, 10, 0)],
            500, 60, now, now);
        var service = new InMemoryMissionExecutionService();
        var execution = service.Create(definition);
        service.UpdateProgress(execution.Id, MissionExecutionStatus.Executing, 1, 25);

        var paused = service.UpdateProgress(execution.Id, MissionExecutionStatus.Paused);
        var resumed = service.UpdateProgress(execution.Id, MissionExecutionStatus.Executing);

        Assert.Equal(MissionExecutionStatus.Paused, paused.Status);
        Assert.Equal(1, paused.CurrentWaypointSequence);
        Assert.Equal(25, paused.ProgressPercent);
        Assert.Equal(execution.Id, service.GetActiveExecution(definition.VehicleId)?.Id);
        Assert.Equal(MissionExecutionStatus.Executing, resumed.Status);
        Assert.Equal(1, resumed.CurrentWaypointSequence);
        Assert.Equal(25, resumed.ProgressPercent);
    }

    [Fact]
    public void Aborted_execution_releases_vehicle_for_next_execution()
    {
        var now = DateTimeOffset.UtcNow;
        var definition = new MissionDefinition(
            Guid.NewGuid(), "Route", "UAV-01", "DOCK-01", MissionType.Patrol, 1,
            MissionDefinitionStatus.Active,
            [new MissionWaypoint(1, 20.99, 105.86, 60, AltitudeReference.RelativeToHome, 10, 0)],
            500, 60, now, now);
        var service = new InMemoryMissionExecutionService();
        var first = service.Create(definition);
        service.UpdateProgress(first.Id, MissionExecutionStatus.Aborting);
        service.UpdateProgress(first.Id, MissionExecutionStatus.Aborted);

        var second = service.Create(definition);

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(second.Id, service.GetActiveExecution(definition.VehicleId)?.Id);
    }
}

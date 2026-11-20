using Ioc.Api.Domain;
using Ioc.Api.Services;

namespace Ioc.Api.Tests;

public sealed class MissionTemplateEditingTests
{
    [Fact]
    public void Attached_route_must_be_unset_before_editing_and_existing_execution_keeps_its_snapshot()
    {
        using var fixture = new ReturnHomeCommandTests.Fixture(new ReturnPlanner());
        var missions = new InMemoryMissionService(fixture.Gateway);
        var route = missions.SetActive(missions.Create(Request()).Id);
        var execution = fixture.Executions.Create(route);
        Assert.Throws<InvalidOperationException>(() => missions.Update(route.Id, Request("Updated route", 0.003)));
        var draft = missions.UnsetActive(route.Id);
        Assert.Null(missions.GetActiveMission("UAV"));
        Assert.Equal(MissionDefinitionStatus.Draft, draft.Status);
        Assert.Equal(route.Version, draft.Version);
        Assert.Equal(draft, missions.UnsetActive(route.Id));
        var saved = missions.Update(route.Id, Request("Updated route", 0.003));

        Assert.Equal(route.Version + 1, saved.Version);
        Assert.Equal(MissionDefinitionStatus.Draft, saved.Status);
        Assert.Equal(0.003, Assert.Single(saved.Waypoints).Longitude);
        Assert.Equal(route.Version, fixture.Executions.GetExecution(execution.Id)!.MissionDefinitionVersion);
        Assert.Equal(0.002, Assert.Single(fixture.Executions.GetExecution(execution.Id)!.WaypointSnapshot).Longitude);
        Assert.Equal(saved.Version, missions.SetActive(saved.Id).Version);
    }

    [Fact]
    public void Switching_assignment_releases_previous_route_for_editing()
    {
        using var fixture = new ReturnHomeCommandTests.Fixture(new ReturnPlanner());
        var missions = new InMemoryMissionService(fixture.Gateway);
        var previous = missions.SetActive(missions.Create(Request()).Id);
        var selected = missions.SetActive(missions.Create(Request("Other route")).Id);
        Assert.Equal(MissionDefinitionStatus.Draft, missions.GetMission(previous.Id)!.Status);
        Assert.Equal(selected.Id, missions.GetActiveMission("UAV")!.Id);
        missions.UnsetActive(previous.Id);
        Assert.Equal(selected.Id, missions.GetActiveMission("UAV")!.Id);
        missions.UnsetActive(selected.Id);
        Assert.Null(missions.GetActiveMission("UAV"));
    }

    [Theory]
    [InlineData(MissionDefinitionStatus.Draft)]
    [InlineData(MissionDefinitionStatus.Active)]
    public void Deleting_hides_route_but_preserves_history_and_cannot_reactivate(MissionDefinitionStatus status)
    {
        using var fixture = new ReturnHomeCommandTests.Fixture(new ReturnPlanner());
        var missions = new InMemoryMissionService(fixture.Gateway);
        var route = missions.Create(Request());
        if (status != MissionDefinitionStatus.Draft) missions.SetActive(route.Id);
        var execution = fixture.Executions.Create(missions.GetMission(route.Id)!);
        if (status == MissionDefinitionStatus.Active)
        {
            var attached = missions.GetMission(route.Id);
            Assert.Throws<InvalidOperationException>(() => missions.Delete(route.Id));
            Assert.Equal(attached, missions.GetMission(route.Id));
            Assert.Equal(route.Id, missions.GetActiveMission("UAV")!.Id);
            missions.UnsetActive(route.Id);
        }
        missions.Delete(route.Id);
        missions.Delete(route.Id);

        Assert.DoesNotContain(missions.GetMissions(), mission => mission.Id == route.Id);
        Assert.Equal(MissionDefinitionStatus.Deleted, missions.GetMission(route.Id)!.Status);
        Assert.NotEqual(route.Id, missions.GetActiveMission("UAV")?.Id);
        Assert.Equal(execution, fixture.Executions.GetExecution(execution.Id));
        Assert.Throws<InvalidOperationException>(() => missions.SetActive(route.Id));
        Assert.Throws<InvalidOperationException>(() => missions.Update(route.Id, Request()));
        Assert.Throws<InvalidOperationException>(() => missions.UnsetActive(route.Id));
    }

    [Fact]
    public void Editing_unset_route_still_rejects_invalid_waypoints()
    {
        using var fixture = new ReturnHomeCommandTests.Fixture(new ReturnPlanner());
        var missions = new InMemoryMissionService(fixture.Gateway);
        var route = missions.SetActive(missions.Create(Request()).Id);
        missions.UnsetActive(route.Id);
        var invalid = Request() with { Waypoints = [new(0, 0.002, double.NaN)] };
        Assert.Throws<MissionValidationException>(() => missions.Update(route.Id, invalid));
        Assert.Equal(1, missions.GetMission(route.Id)!.Version);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Starting_rejects_selected_route_or_version_that_does_not_match_assignment(bool differentRoute)
    {
        using var fixture = new ReturnHomeCommandTests.Fixture(new ReturnPlanner());
        var missions = new InMemoryMissionService(fixture.Gateway);
        var assigned = missions.SetActive(missions.Create(Request()).Id);
        var starts = new InMemoryMissionStartService(missions, fixture.Executions, new UnexpectedPreflight(), fixture.Gateway);
        var request = new StartMissionRequest(Guid.NewGuid().ToString(),
            differentRoute ? Guid.NewGuid() : assigned.Id, differentRoute ? assigned.Version : assigned.Version + 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => starts.StartAsync("UAV", request));
        Assert.Empty(fixture.Executions.GetExecutions());
    }

    private sealed class UnexpectedPreflight : IMissionPreflightService
    {
        public Task<MissionPreflightAssessment> AssessActiveMissionAsync(string vehicleId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MissionPreflightAssessment> AssessAsync(MissionDefinition mission, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static SaveMissionDefinitionRequest Request(string name = "Route", double longitude = 0.002) =>
        new(name, "UAV", MissionType.Patrol, [new(0, longitude, 180)]);

    private sealed class ReturnPlanner : IReturnHomeRoutePlanner
    {
        public Task<ReturnHomePlan> PlanAsync(VehicleTelemetry telemetry, DockSummary home, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}

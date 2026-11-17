using Ioc.Api.Domain;
using Ioc.Api.Services;
using static Ioc.Api.Tests.ReturnHomeCommandTests;

namespace Ioc.Api.Tests;

public sealed class ExecutionControlTests
{
    [Fact]
    public async Task Applied_revision_retargets_live_flight_without_mutating_original_snapshot_and_replays_once()
    {
        var preflight = new Preflight();
        using var fixture = new Fixture(new Returning(), 20, true, preflight);
        var execution = await Start(fixture);
        var original = execution.WaypointSnapshot;
        var replacement = ExecutionRoutePreflightTests.Point(0.0002, 0.0003, 600);
        var applied = await fixture.Gateway.AmendExecutionAsync(execution.Id, new(1, "amend", [replacement]), default);
        Assert.Equal(2, applied.LivePlan!.Revision);
        Assert.Equal(original, applied.WaypointSnapshot);
        Assert.Equal(replacement.Id, Assert.Single(applied.LivePlan.Waypoints).Id);
        Assert.Equal("amend", Assert.Single(applied.LivePlan.Changes).IdempotencyKey);
        var replay = await fixture.Gateway.AmendExecutionAsync(execution.Id, new(1, "amend", [replacement]), default);
        Assert.Equal(2, replay.LivePlan!.Revision);
        Assert.Equal(1, preflight.Calls);
        await WaitFor(() => fixture.Gateway.GetExecutionPlan(execution.Id)!.Phase == "Observing");
        Assert.Equal(replacement.Latitude, fixture.Gateway.GetTelemetry("UAV")!.Latitude);
        Assert.Equal(replacement.Longitude, fixture.Gateway.GetTelemetry("UAV")!.Longitude);
        await Cleanup(fixture);
    }

    [Fact]
    public async Task Rejected_route_preserves_old_revision_and_keeps_same_mission_paused()
    {
        using var fixture = new Fixture(new Returning(), 20, true, new Preflight(reject: true));
        var execution = await Start(fixture);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Gateway.AmendExecutionAsync(execution.Id,
            new(1, "unsafe", [ExecutionRoutePreflightTests.Point(0, 0.003)]), default));
        Assert.Equal(1, fixture.Gateway.GetExecutionPlan(execution.Id)!.Revision);
        Assert.Equal(MissionExecutionStatus.Paused, fixture.Executions.GetExecution(execution.Id)!.Status);
        Assert.Equal(VehicleFlightState.Holding, fixture.Gateway.GetTelemetry("UAV")!.FlightState);
        Assert.Contains(fixture.Store.Commands.Values, c => c.Type == "AMEND_MISSION" && c.Status == CommandStatus.Failed);
        await Cleanup(fixture);
    }

    [Fact]
    public async Task Stale_revision_is_not_validated_or_applied_and_key_cannot_change_payload()
    {
        var check = new Preflight();
        using var fixture = new Fixture(new Returning(), 20, true, check);
        var execution = await Start(fixture);
        var point = ExecutionRoutePreflightTests.Point(0, 0.01, 600);
        await fixture.Gateway.AmendExecutionAsync(execution.Id, new(1, "key", [point]), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Gateway.AmendExecutionAsync(execution.Id, new(1, "stale", [point]), default));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Gateway.AmendExecutionAsync(execution.Id,
            new(2, "key", [point with { HoldSeconds = 300 }]), default));
        Assert.Equal(1, check.Calls);
        await Cleanup(fixture);
    }

    [Fact]
    public async Task Removing_all_remaining_points_checks_feasibility_then_holds_instead_of_completing_or_returning()
    {
        var check = new Preflight();
        using var fixture = new Fixture(new Returning(), 20, true, check);
        var execution = await Start(fixture);
        var applied = await fixture.Gateway.AmendExecutionAsync(execution.Id, new(1, "empty", []), default);
        Assert.Equal(1, check.Calls);
        Assert.Equal("AwaitingInstructions", applied.LivePlan!.Phase);
        Assert.Equal(MissionExecutionStatus.Paused, applied.Status);
        Assert.Null(applied.CompletedAt);
        Assert.Null(applied.CurrentWaypointSequence);
        Assert.Null(fixture.Gateway.GetTelemetry("UAV")!.CurrentWaypointSequence);
        Assert.Equal(VehicleFlightState.Holding, fixture.Gateway.GetTelemetry("UAV")!.FlightState);
        await Cleanup(fixture);
    }

    [Fact]
    public async Task Changing_total_dwell_preserves_observed_time_and_operator_pause()
    {
        using var fixture = new Fixture(new Returning(), 20, true, new Preflight());
        var execution = await Start(fixture, close: true);
        await WaitFor(() => fixture.Gateway.GetExecutionPlan(execution.Id) is { Phase: "Observing", ObservedSeconds: > 1 });
        await fixture.Gateway.SendCommandAsync("UAV", "HOLD", "hold", default);
        var before = fixture.Gateway.GetExecutionPlan(execution.Id)!;
        var current = before.Waypoints[0] with { HoldSeconds = 500 };
        var applied = await fixture.Gateway.AmendExecutionAsync(execution.Id, new(1, "dwell", [current]), default);
        Assert.Equal(before.ObservedSeconds, applied.LivePlan!.ObservedSeconds);
        Assert.Equal(MissionExecutionStatus.Paused, applied.Status);
        await Task.Delay(150);
        Assert.Equal(before.ObservedSeconds, fixture.Gateway.GetExecutionPlan(execution.Id)!.ObservedSeconds);
        await fixture.Gateway.SendCommandAsync("UAV", "RESUME", "resume", default);
        await WaitFor(() => fixture.Gateway.GetExecutionPlan(execution.Id)!.ObservedSeconds > before.ObservedSeconds);
        await Cleanup(fixture);
    }

    [Fact]
    public async Task Completed_waypoints_cannot_be_deleted()
    {
        using var fixture = new Fixture(new Returning(), 20, true, new Preflight());
        var execution = await Start(fixture, firstCompleted: true);
        await WaitFor(() => fixture.Gateway.GetExecutionPlan(execution.Id)!.CompletedWaypointIds.Count == 1);
        var plan = fixture.Gateway.GetExecutionPlan(execution.Id)!;
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Gateway.AmendExecutionAsync(execution.Id,
            new(1, "remove-completed", plan.Waypoints.Skip(1).ToArray()), default));
        await Cleanup(fixture);
    }

    [Fact]
    public async Task Emergency_rth_supersedes_an_amendment_waiting_on_preflight()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = new Preflight(gate: gate.Task);
        using var fixture = new Fixture(new Returning(), 20, true, check);
        var execution = await Start(fixture);
        var amendment = fixture.Gateway.AmendExecutionAsync(execution.Id,
            new(1, "superseded", [ExecutionRoutePreflightTests.Point(0, 0.003)]), default);
        await WaitFor(() => check.Calls == 1);
        await fixture.Gateway.SendCommandAsync("UAV", "RTH", "urgent-return", default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => amendment);
        Assert.Equal(1, fixture.Gateway.GetExecutionPlan(execution.Id)!.Revision);
        await WaitFor(() => fixture.Store.Commands.Values.Any(c => c.Type == "RTH" && c.Status == CommandStatus.Completed));
        Assert.DoesNotContain(fixture.Store.Commands.Values, c => c.Type == "AMEND_MISSION" && c.Status == CommandStatus.Completed);
    }

    private static async Task<MissionExecution> Start(Fixture fixture, bool close = false, bool firstCompleted = false)
    {
        var now = DateTimeOffset.UtcNow;
        var points = firstCompleted
            ? new[] { ExecutionRoutePreflightTests.Point(0, 0, 0), ExecutionRoutePreflightTests.Point(0, 0.02, 600) }
            : new[] { ExecutionRoutePreflightTests.Point(0, close ? 0.0001 : 0.02, 600) };
        var mission = new MissionDefinition(Guid.NewGuid(), "Editable", "UAV", "HOME", MissionType.Patrol, 1,
            MissionDefinitionStatus.Active, points.Select((p, i) => p with { Sequence = i + 1 }).ToArray(), 1000, 200, now, now);
        var execution = fixture.Executions.Create(mission);
        await fixture.Gateway.StartMissionAsync(mission, execution.Id, "start", default);
        await WaitFor(() => fixture.Gateway.GetAvailableCommands("UAV").Any(c => c.Type == "HOLD"));
        return execution;
    }
    private static async Task Cleanup(Fixture fixture)
    {
        await fixture.Gateway.SendCommandAsync("UAV", "LAND", "cleanup", default);
        await WaitFor(() => fixture.Store.Commands.Values.Any(c => c.Type == "LAND" && c.Status == CommandStatus.Completed));
    }
    private sealed class Returning : IReturnHomeRoutePlanner
    {
        public Task<ReturnHomePlan> PlanAsync(VehicleTelemetry telemetry, DockSummary home, CancellationToken cancellationToken) =>
            Task.FromResult(new ReturnHomePlan([new(home.Latitude, home.Longitude, telemetry.AltitudeMeters)], false));
    }
    private sealed class Preflight(bool reject = false, Task? gate = null) : IExecutionRoutePreflight
    {
        public int Calls { get; private set; }
        public Task CheckAsync(VehicleTelemetry telemetry, DockSummary home, ExecutionRouteState plan, CancellationToken cancellationToken)
        { Calls++; if (reject) throw new InvalidOperationException("Building blocks proposed route"); return gate?.WaitAsync(cancellationToken) ?? Task.CompletedTask; }
    }
}

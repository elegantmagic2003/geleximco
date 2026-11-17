using Ioc.Api.Domain;

namespace Ioc.Api.Services;

public interface IMissionService
{
    IReadOnlyCollection<MissionDefinition> GetMissions(string? vehicleId = null);
    MissionDefinition? GetMission(Guid missionId);
    MissionDefinition? GetActiveMission(string vehicleId);
    MissionValidationResult Validate(SaveMissionDefinitionRequest request);
    MissionDefinition Create(SaveMissionDefinitionRequest request);
    MissionDefinition Update(Guid missionId, SaveMissionDefinitionRequest request);
    MissionDefinition SetActive(Guid missionId);
    MissionDefinition UnsetActive(Guid missionId);
    void Delete(Guid missionId);
}

public sealed class MissionValidationException : Exception
{
    public MissionValidationException(IReadOnlyList<string> errors)
        : base(string.Join(" ", errors))
    {
        Errors = errors;
    }

    public IReadOnlyList<string> Errors { get; }
}

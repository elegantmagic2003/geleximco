namespace Ioc.Api.Domain;

public enum MediaStreamAvailability
{
    AwaitingSource,
    Online,
    MediaGatewayUnavailable
}

public sealed record MediaStreamSession(
    string VehicleId,
    string StreamPath,
    string Protocol,
    string WhepEndpoint,
    MediaStreamAvailability Availability,
    DateTimeOffset IssuedAt);


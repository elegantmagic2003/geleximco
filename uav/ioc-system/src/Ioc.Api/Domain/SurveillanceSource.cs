namespace Ioc.Api.Domain;

public sealed record SurveillanceSource(string Id, string SourceType, string WhepEndpoint, bool Ready);

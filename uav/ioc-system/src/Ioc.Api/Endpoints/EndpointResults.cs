namespace Ioc.Api.Endpoints;

internal static class EndpointResults
{
    public static T Require<T>(T? value, string message) where T : class =>
        value ?? throw new KeyNotFoundException(message);
}

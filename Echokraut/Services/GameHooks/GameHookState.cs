namespace Echokraut.Services.GameHooks;

/// <summary>Whether one named game hook runs; <see cref="Reason"/> says why not.</summary>
public sealed record GameHookState(string Name, bool Active, string? Reason);

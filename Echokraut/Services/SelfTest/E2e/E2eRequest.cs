using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Echokraut.Services.SelfTest.E2e;

/// <summary>
/// What <c>tools/e2e/start.sh</c> uploads as <c>pluginConfigs\Echokraut-e2e\request.json</c>
/// (plan <c>docs/plans/ingame-e2e.md</c> › Trigger and gate). <see cref="RemoteUrl"/> comes from a
/// file on the Mac that is in no repo; it never goes into the report or the log.
/// <see cref="TestWrapper"/>: <c>first-time</c> installs the developer's local wrapper zip
/// (<c>IEchokrauTtsInstanceService.TestWrapperZipPath</c>, pushed by <c>tools/e2e/push-test-wrapper.sh</c>) instead of the
/// published release — for testing a wrapper before it is released.
/// <see cref="WrapperVersion"/>: <c>first-time</c> installs that published wrapper release (GitHub tag) instead of the one
/// <c>RemoteUrls.json</c> names — the old half of a mixed state (plan › B8, stage <c>wrapper-mixed</c>).
/// <see cref="BubbleWaitMinutes"/>: how long the opt-in stage <c>bubble-wait</c> waits for a speech bubble (plan › C4).
/// <see cref="KeepModels"/>: <c>first-time</c> empties the install root but keeps the wrapper's downloaded models, so a
/// run does not depend on the download speed of multi-GB models (the default stays a fresh install).
/// </summary>
public sealed record E2eRequest(
    string Id,
    string InstallRoot,
    IReadOnlyList<string> Engines,
    string? RemoteUrl,
    IReadOnlyList<string>? Stages,
    bool TestWrapper = false,
    string? WrapperVersion = null,
    int? BubbleWaitMinutes = null,
    bool KeepModels = false)
{
    /// <summary>Longest wait the opt-in stage <c>bubble-wait</c> accepts (plan › C4).</summary>
    public const int MaxBubbleWaitMinutes = 30;

    /// <summary>Decision D1: every EchokrauTTS sub-engine, best-first like the catalog (still filtered by catalog and
    /// wrapper version at run time).</summary>
    public static readonly IReadOnlyList<string> AllEngines = ["omnivoice", "qwen-1.7b", "qwen-0.6b", "xtts", "f5", "pocket", "moss"];

    // The id ends up in file names (e2e-<id>.json) and in every log line the watcher greps.
    private static readonly Regex IdPattern = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);

    private static readonly Regex VersionPattern = new(@"^[0-9]+(\.[0-9]+){1,3}$", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions ReadOpts = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// True when the stage is part of this run (<see cref="Stages"/> null = all, except
    /// <paramref name="explicitOnly"/> stages, which must be listed).
    /// </summary>
    public bool Includes(string stageId, bool explicitOnly = false) =>
        Stages == null ? !explicitOnly : Stages.Contains(stageId, StringComparer.OrdinalIgnoreCase);

    /// <summary>Parses and validates the request file. Never throws.</summary>
    public static (E2eRequest? Request, string? Error) Parse(string json)
    {
        Dto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<Dto>(json, ReadOpts);
        }
        catch (JsonException ex)
        {
            return (null, $"request.json is not valid JSON: {ex.Message}");
        }
        if (dto == null) return (null, "request.json is empty.");

        if (string.IsNullOrWhiteSpace(dto.Id) || !IdPattern.IsMatch(dto.Id))
            return (null, "\"id\" is missing or has characters other than letters, digits, '-' and '_' (max 64).");
        if (string.IsNullOrWhiteSpace(dto.InstallRoot))
            return (null, "\"installRoot\" is missing.");

        var engines = dto.Engines is { Count: > 0 }
            ? dto.Engines.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : AllEngines.ToList();

        string? remote = null;
        if (!string.IsNullOrWhiteSpace(dto.RemoteUrl))
        {
            if (!Uri.TryCreate(dto.RemoteUrl.Trim(), UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return (null, "\"remoteUrl\" must be an absolute http(s) URL.");
            remote = dto.RemoteUrl.Trim();
        }

        var wrapperVersion = string.IsNullOrWhiteSpace(dto.WrapperVersion) ? null : dto.WrapperVersion.Trim();
        if (wrapperVersion != null && !VersionPattern.IsMatch(wrapperVersion))
            return (null, "\"wrapperVersion\" must be a release tag like 0.0.1.9.");
        if (wrapperVersion != null && dto.TestWrapper)
            return (null, "\"wrapperVersion\" and \"testWrapper\" exclude each other: first-time installs one wrapper.");

        if (dto.BubbleWaitMinutes is { } minutes && (minutes < 1 || minutes > MaxBubbleWaitMinutes))
            return (null, $"\"bubbleWaitMinutes\" must be 1-{MaxBubbleWaitMinutes}.");

        var stages = dto.Stages?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        return (new E2eRequest(dto.Id, dto.InstallRoot.Trim(), engines, remote, stages, dto.TestWrapper, wrapperVersion,
            dto.BubbleWaitMinutes, dto.KeepModels), null);
    }

    /// <summary>The request as it may appear in the report: without the remote URL.</summary>
    public E2eRequest ForReport() => this with { RemoteUrl = RemoteUrl == null ? null : "<remote>" };

    private sealed class Dto
    {
        public string? Id { get; set; }
        public string? InstallRoot { get; set; }
        public List<string>? Engines { get; set; }
        public string? RemoteUrl { get; set; }
        public List<string>? Stages { get; set; }
        public bool TestWrapper { get; set; }
        public string? WrapperVersion { get; set; }
        public int? BubbleWaitMinutes { get; set; }
        public bool KeepModels { get; set; }
    }
}

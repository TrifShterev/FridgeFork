using FridgeFork.Domain.Ai;

namespace FridgeFork.Infrastructure.Ai.Routing;

/// <summary>
/// How the AI router behaves in a host. Set in code by the host (the <c>Ai:Routing</c> configuration section is also bound):
/// <list type="bullet">
/// <item>The API sets <see cref="SeedIfEmpty"/> = true: the first read of the AI configuration on an empty database seeds it from the
/// effective <c>Ai:OpenRouter</c> options.</item>
/// <item>The importer leaves it false: on an empty database it uses its options in memory and logs one warning, so importer-only
/// user-secrets can never decide what production is seeded with.</item>
/// </list>
/// </summary>
public sealed class AiRoutingOptions
{
    public const string SectionName = "Ai:Routing";

    /// <summary>True lets this host write the first configuration rows (the API). False never writes (the importer, tests).</summary>
    public bool SeedIfEmpty { get; set; }

    /// <summary>
    /// The source recorded on usage rows. Null (default) infers it: <see cref="AiCallSource.Api"/> when <see cref="SeedIfEmpty"/>,
    /// otherwise <see cref="AiCallSource.Importer"/>.
    /// </summary>
    public AiCallSource? Source { get; set; }

    /// <summary>How often a running instance checks <c>AiSettings.ConfigVersion</c> for changes made by another instance.</summary>
    public TimeSpan VersionCheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    public AiCallSource EffectiveSource => Source ?? (SeedIfEmpty ? AiCallSource.Api : AiCallSource.Importer);
}

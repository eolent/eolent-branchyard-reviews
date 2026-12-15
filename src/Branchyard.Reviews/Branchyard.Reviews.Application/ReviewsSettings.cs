using System;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Settings;

namespace Branchyard.Reviews.Application;

/// <summary>The settings the module declares in its manifest (PRD sections 4.3 and 4.4).</summary>
public static class ReviewsSettings
{
    /// <summary>The run timeout in minutes: a running run whose heartbeat is older is stalled (X2). 15 by default.</summary>
    public const string RunTimeoutMinutes = "Reviews.RunTimeoutMinutes";

    /// <summary>The most findings stored per run, the most severe first (X6). 50 by default.</summary>
    public const string MaxFindings = "Reviews.MaxFindings";

    /// <summary>How long a run waits for the checks of its head, in minutes (W1). 30 by default; no effect until <c>sources</c> offers a build status.</summary>
    public const string WaitForChecksMinutes = "Reviews.WaitForChecksMinutes";

    /// <summary>The confidence cut-off in percent (plan decision D2): a finding whose confidence is below it is dropped (X6). 80 by default.</summary>
    public const string MinConfidencePercent = "Reviews.MinConfidencePercent";
}

/// <summary>Where the use cases read the settings from, so they can be tested without the settings module.</summary>
public interface IReviewsConfiguration
{
    /// <summary>The run timeout (X2).</summary>
    Task<TimeSpan> GetRunTimeoutAsync(CancellationToken cancellationToken);

    /// <summary>The most findings stored per run (X6).</summary>
    Task<int> GetMaxFindingsAsync(CancellationToken cancellationToken);

    /// <summary>The confidence cut-off, from 0 to 1 (X6, plan decision D2).</summary>
    Task<decimal> GetMinConfidenceAsync(CancellationToken cancellationToken);
}

/// <summary>The settings module as the source of <see cref="IReviewsConfiguration"/>; a value that is not positive takes the default.</summary>
public sealed class SettingsReviewsConfiguration : IReviewsConfiguration
{
    private readonly ISettings _settings;

    /// <summary>Creates the configuration.</summary>
    public SettingsReviewsConfiguration(ISettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <inheritdoc />
    public async Task<TimeSpan> GetRunTimeoutAsync(CancellationToken cancellationToken)
    {
        var minutes = await _settings.GetAsync<int>(ReviewsSettings.RunTimeoutMinutes, null, cancellationToken).ConfigureAwait(false);
        return TimeSpan.FromMinutes(minutes > 0 ? minutes : 15);
    }

    /// <inheritdoc />
    public async Task<int> GetMaxFindingsAsync(CancellationToken cancellationToken)
    {
        var count = await _settings.GetAsync<int>(ReviewsSettings.MaxFindings, null, cancellationToken).ConfigureAwait(false);
        return count > 0 ? count : 50;
    }

    /// <inheritdoc />
    /// <remarks>A value outside 1 to 100 takes the default, 80.</remarks>
    public async Task<decimal> GetMinConfidenceAsync(CancellationToken cancellationToken)
    {
        var percent = await _settings.GetAsync<int>(ReviewsSettings.MinConfidencePercent, null, cancellationToken).ConfigureAwait(false);
        return (percent is >= 1 and <= 100 ? percent : 80) / 100m;
    }
}

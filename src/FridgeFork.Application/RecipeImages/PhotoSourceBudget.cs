namespace FridgeFork.Application.RecipeImages;

/// <summary>
/// The daily download cap of each photo search source (Pixabay forbids systematic mass downloads). Singleton, thread-safe,
/// in memory.
/// <list type="bullet">
/// <item><b>Who counts:</b> a source cannot see downloads (the handler downloads through <see cref="IPhotoDownloader"/>), so
/// the <b>worker</b> calls <see cref="RecordDownload"/> after every download attempt of a photo from that source (Matched or
/// Failed: a failed attempt may still have fetched the file), and checks <see cref="HasDownloadsLeft"/> before it starts
/// one; a pick it cannot download stays undecided.</item>
/// <item><b>Who refuses:</b> the source itself checks <see cref="HasDownloadsLeft"/> before every search and throws
/// <see cref="PhotoSourceThrottledException"/> with <see cref="UntilReset"/>, so no search is spent on photos that could
/// not be downloaded today.</item>
/// <item>The day is the UTC day. The counts are lost on a restart (the cap is a politeness limit, not an accounting one;
/// one restart a day at most doubles it).</item>
/// <item>The cap of a source comes from the options (<see cref="LimitFor"/>); a source without one is unlimited.</item>
/// </list>
/// </summary>
public sealed class PhotoSourceBudget(RecipeImageOptions options, TimeProvider clock)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);
    private DateOnly _day;

    /// <summary>The daily cap of <paramref name="source"/>, or null when it has none.</summary>
    public int? LimitFor(string source)
    {
        if (string.Equals(source, PhotoSearchSourceNames.Pixabay, StringComparison.OrdinalIgnoreCase))
        {
            return options.Search.Pixabay.MaxDownloadsPerDay;
        }

        if (string.Equals(source, PhotoSearchSourceNames.Wikimedia, StringComparison.OrdinalIgnoreCase))
        {
            return options.Search.Wikimedia.MaxDownloadsPerDay;
        }

        return null;
    }

    /// <summary>True when <paramref name="source"/> may still download a photo today.</summary>
    public bool HasDownloadsLeft(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var limit = LimitFor(source);
        if (limit is null)
        {
            return true;
        }

        lock (_gate)
        {
            Roll();
            return _counts.GetValueOrDefault(source) < limit.Value;
        }
    }

    /// <summary>Counts one download (attempt) from <paramref name="source"/> today.</summary>
    public void RecordDownload(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            Roll();
            _counts[source] = _counts.GetValueOrDefault(source) + 1;
        }
    }

    /// <summary>The downloads counted for <paramref name="source"/> today.</summary>
    public int UsedToday(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            Roll();
            return _counts.GetValueOrDefault(source);
        }
    }

    /// <summary>The time until the counts reset (the next UTC midnight).</summary>
    public TimeSpan UntilReset()
    {
        var now = clock.GetUtcNow();
        var midnight = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        return midnight - now;
    }

    private void Roll()
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (today != _day)
        {
            _day = today;
            _counts.Clear();
        }
    }
}

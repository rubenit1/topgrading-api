namespace Topgrading.Api.Services;

/// <summary>One job as the candidate entered it. Dates are month precision in the form.</summary>
public sealed record JobPeriod(short SortOrder, DateOnly StartDate, DateOnly? EndDate)
{
    /// <summary>"Still employed": the block runs to today on the Snapshot.</summary>
    public bool IsCurrent => EndDate is null;

    public DateOnly EffectiveEnd(DateOnly today) => EndDate ?? today;
}

public sealed record EmploymentGap(DateOnly From, DateOnly To)
{
    public int Months => ((To.Year - From.Year) * 12) + To.Month - From.Month;
}

public sealed record DateOverlap(short FirstJob, short SecondJob);

/// <summary>
/// Everything the Snapshot and the inconsistency flags are derived from. Pure functions over the
/// job list: no database, no clock of its own — the caller passes today, so the analysis of a
/// submitted form is reproducible instead of drifting with the calendar.
/// </summary>
public static class EmploymentHistoryAnalyzer
{
    /// <summary>A gap only counts past this length; a month between jobs is ordinary.</summary>
    public const int MinimumGapMonths = 1;

    /// <summary>
    /// Stretches with no full-time job, drawn as the shaded band on the Snapshot. Overlapping
    /// jobs are merged first: two simultaneous jobs are one continuous period of employment,
    /// and comparing consecutive rows without merging would invent gaps that never existed.
    /// </summary>
    public static IReadOnlyList<EmploymentGap> FindGaps(IEnumerable<JobPeriod> jobs, DateOnly today)
    {
        var periods = jobs
            .Select(j => (Start: j.StartDate, End: j.EffectiveEnd(today)))
            .Where(p => p.End >= p.Start)
            .OrderBy(p => p.Start)
            .ToList();

        if (periods.Count < 2) return [];

        var gaps    = new List<EmploymentGap>();
        var covered = periods[0].End;

        foreach (var period in periods.Skip(1))
        {
            if (period.Start > covered)
            {
                var gap = new EmploymentGap(covered, period.Start);
                if (gap.Months > MinimumGapMonths) gaps.Add(gap);
            }

            if (period.End > covered) covered = period.End;
        }

        return gaps;
    }

    /// <summary>
    /// Jobs whose dates overlap. Since the owner asked for it, saving such a pair is refused
    /// (<c>fn_form_save_job</c>, code 42204) and an old pair blocks the submit, so a new submission
    /// no longer carries this flag. It stays for the forms submitted before the rule: their stored
    /// flags are history and the Snapshot keeps showing them.
    /// </summary>
    public static IReadOnlyList<DateOverlap> FindOverlaps(IEnumerable<JobPeriod> jobs, DateOnly today)
    {
        var ordered  = jobs.OrderBy(j => j.SortOrder).ToList();
        var overlaps = new List<DateOverlap>();

        for (var i = 0; i < ordered.Count; i++)
        {
            for (var j = i + 1; j < ordered.Count; j++)
            {
                var first  = ordered[i];
                var second = ordered[j];

                // Touching endpoints are not an overlap: leaving one job the same month another
                // starts is the normal way people change employers.
                if (first.StartDate < second.EffectiveEnd(today)
                    && second.StartDate < first.EffectiveEnd(today))
                {
                    overlaps.Add(new DateOverlap(first.SortOrder, second.SortOrder));
                }
            }
        }

        return overlaps;
    }

    /// <summary>
    /// More than one job left open. Normally there is exactly one, or none. Two jobs still held
    /// always overlap, so since the overlap rule a new submission cannot carry this flag either;
    /// like <see cref="FindOverlaps"/>, it stays for the forms submitted before the rule.
    /// </summary>
    public static IReadOnlyList<short> FindMultipleCurrent(IEnumerable<JobPeriod> jobs)
    {
        var current = jobs.Where(j => j.IsCurrent).Select(j => j.SortOrder).OrderBy(o => o).ToList();

        return current.Count > 1 ? current : [];
    }
}

/// <summary>
/// Turns a finished history into the inconsistency flags stored with the submission. Lives in a
/// service, not in the controller: it is business judgement about a candidate, and it is worth
/// testing without an HTTP host in the way.
/// </summary>
public static class EmploymentFlagCalculator
{
    public static IReadOnlyList<(string Code, string Detail)> Calculate(
        IEnumerable<JobPeriod> jobs, DateOnly today)
    {
        var periods = jobs.ToList();
        var flags   = new List<(string, string)>();

        foreach (var gap in EmploymentHistoryAnalyzer.FindGaps(periods, today))
            flags.Add((FlagCode.EmploymentGap, GapDetail(gap)));

        foreach (var overlap in EmploymentHistoryAnalyzer.FindOverlaps(periods, today))
            flags.Add((FlagCode.DateOverlap, $"Empleos {overlap.FirstJob} y {overlap.SecondJob}"));

        var current = EmploymentHistoryAnalyzer.FindMultipleCurrent(periods);
        if (current.Count > 0)
            flags.Add((FlagCode.MultipleCurrentJobs, $"Empleos {string.Join(", ", current)}"));

        return flags;
    }

    /// <summary>
    /// El texto que la reclutadora lee en el Snapshot, no una etiqueta de desarrollo: se guarda en
    /// <c>application_flag.detail</c> y la pantalla lo pinta literal. Va en español y sin flechas
    /// ni símbolos, que en la hoja impresa se leen como ruido.
    /// </summary>
    private static string GapDetail(EmploymentGap gap)
    {
        var meses = gap.Months == 1 ? "1 mes" : $"{gap.Months} meses";
        return $"de {gap.From:yyyy-MM} a {gap.To:yyyy-MM} ({meses})";
    }
}

/// <summary>Codes of <c>flag_type</c>, mirrored from the seed in <c>V002__seed.sql</c>.</summary>
public static class FlagCode
{
    public const string DateOverlap         = "DATE_OVERLAP";
    public const string EmploymentGap       = "EMPLOYMENT_GAP";
    public const string MultipleCurrentJobs = "MULTIPLE_CURRENT_JOBS";
}

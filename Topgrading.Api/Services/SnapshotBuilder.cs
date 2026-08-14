using Topgrading.Api.DTOs.Snapshot;

namespace Topgrading.Api.Services;

/// <summary>One job as it comes back from <c>fn_snapshot_job_list</c>.</summary>
public sealed record SnapshotJobRow
{
    public int       JobId                   { get; init; }
    public short     SortOrder               { get; init; }
    public string    CompanyName             { get; init; } = string.Empty;
    public string    PositionName            { get; init; } = string.Empty;
    public DateOnly  StartDate               { get; init; }
    public DateOnly? EndDate                 { get; init; }
    public decimal   MonthlySalary           { get; init; }
    public string    LeavingReasonCode       { get; init; } = string.Empty;
    public string    LeavingReasonLabel      { get; init; } = string.Empty;
    public string    SupervisorRatingCode    { get; init; } = string.Empty;
    public string    SupervisorRatingLabel   { get; init; } = string.Empty;
    public string    RatingColorHex          { get; init; } = string.Empty;
    public string?   ReferenceOutcomeCode    { get; init; }
    public string?   ReferenceOutcomeLabel   { get; init; }
    public string?   VerifiedRatingCode      { get; init; }
    public string?   VerifiedRatingLabel     { get; init; }
    public string?   VerifiedRatingColorHex  { get; init; }
    public bool?     RatingMatches           { get; init; }
    public bool      Discrepancy             { get; init; }
}

/// <summary>
/// Turns a submitted employment history into the geometry of the Snapshot: which company gets
/// which letter, where each block starts and ends, and what the two axes are.
///
/// Pure functions, no database and no clock of its own — the caller passes the generation date.
/// A Snapshot already sent to a client must redraw identically tomorrow, and a chart that read
/// <c>DateTime.Today</c> from three call sites could not promise that.
/// </summary>
public static class SnapshotBuilder
{
    /// <summary>Enough ticks to read a trajectory, few enough to fit a one-page export.</summary>
    private const int TargetSalaryTicks = 5;

    /// <summary>
    /// No axis step below Q100. Two jobs paid Q8,000.33 and Q8,000.34 derive a step of two
    /// tenths of a cent, and the reader gets an axis of thousandths of a Quetzal on a chart
    /// whose whole point is reading a salary staircase.
    /// </summary>
    private const decimal MinimumSalaryStep = 100m;

    public static SnapshotDto Build(
        SnapshotHeaderDto header,
        IReadOnlyList<SnapshotJobRow> jobs,
        IReadOnlyList<SnapshotFlagDto> flags,
        DateOnly generatedOn,
        TimelineAxisDto? sharedTimeline = null,
        SalaryAxisDto? sharedSalary = null)
    {
        // Chronological, not the order the candidate happened to type them in: the letters, the
        // position numbers and the blocks all have to tell the same story left to right.
        var ordered = jobs.OrderBy(j => j.StartDate).ThenBy(j => j.SortOrder).ToList();

        var companies = Companies(ordered);
        var letters   = companies.ToDictionary(c => c.Name, c => c.Letter, CompanyComparer);

        var blocks = ordered.Select((job, index) =>
        {
            var end = job.EndDate ?? generatedOn;

            return new SnapshotBlockDto
            {
                JobId                  = job.JobId,
                PositionNumber         = index + 1,
                CompanyLetter          = letters[job.CompanyName.Trim()],
                CompanyName            = job.CompanyName,
                PositionName           = job.PositionName,
                StartDate              = job.StartDate,
                EndDate                = end,
                IsCurrent              = job.EndDate is null,
                MonthlySalary          = job.MonthlySalary,
                Months                 = MonthsBetween(job.StartDate, end),
                LeavingReasonCode      = job.LeavingReasonCode,
                LeavingReasonLabel     = job.LeavingReasonLabel,
                SupervisorRatingCode   = job.SupervisorRatingCode,
                SupervisorRatingLabel  = job.SupervisorRatingLabel,
                RatingColorHex         = job.RatingColorHex,
                ReferenceOutcomeCode   = job.ReferenceOutcomeCode,
                ReferenceOutcomeLabel  = job.ReferenceOutcomeLabel,
                VerifiedRatingCode     = job.VerifiedRatingCode,
                VerifiedRatingLabel    = job.VerifiedRatingLabel,
                VerifiedRatingColorHex = job.VerifiedRatingColorHex,
                RatingMatches          = job.RatingMatches,
                Discrepancy            = job.Discrepancy
            };
        }).ToList();

        var gaps = EmploymentHistoryAnalyzer
            .FindGaps(ordered.Select(j => new JobPeriod(j.SortOrder, j.StartDate, j.EndDate)), generatedOn)
            .Select(g => new EmploymentGapDto(g.From, g.To, g.Months))
            .ToList();

        return new SnapshotDto
        {
            Header      = header,
            GeneratedOn = generatedOn,
            Timeline    = sharedTimeline ?? Timeline(ordered, generatedOn),
            Salary      = sharedSalary ?? SalaryAxis(ordered.Select(j => j.MonthlySalary)),
            Companies   = companies,
            Blocks      = blocks,
            Gaps        = gaps,
            Flags       = flags
        };
    }

    /// <summary>
    /// Legend letters A, B, C… by first appearance. Companies are matched ignoring case and
    /// surrounding spaces: "Banco X" and "banco x " are one employer, and giving them two
    /// letters would draw a job change that never happened.
    /// </summary>
    public static IReadOnlyList<CompanyDto> Companies(IEnumerable<SnapshotJobRow> chronologicalJobs)
    {
        var seen  = new Dictionary<string, string>(CompanyComparer);
        var names = new List<CompanyDto>();

        foreach (var job in chronologicalJobs)
        {
            var name = job.CompanyName.Trim();
            if (seen.ContainsKey(name)) continue;

            var letter = Letter(names.Count);
            seen[name] = letter;
            names.Add(new CompanyDto(letter, name));
        }

        return names;
    }

    /// <summary>From the first job to the day of generation, one tick per calendar year.</summary>
    public static TimelineAxisDto Timeline(IReadOnlyList<SnapshotJobRow> jobs, DateOnly generatedOn)
    {
        if (jobs.Count == 0) return new TimelineAxisDto(generatedOn, generatedOn, [generatedOn.Year]);

        var from = jobs.Min(j => j.StartDate);

        // A form can only hold past dates, but the axis is drawn from data and a bad row must not
        // produce a timeline that runs backwards.
        var to = jobs.Max(j => j.EndDate ?? generatedOn);
        if (to < generatedOn) to = generatedOn;
        if (from > to) from = to;

        var years = Enumerable.Range(from.Year, to.Year - from.Year + 1).ToList();

        return new TimelineAxisDto(from, to, years);
    }

    /// <summary>
    /// A round scale that fits the trajectory. The floor sits one step below the lowest salary
    /// rather than at it: a block measured from its own value would be drawn with no height at
    /// all, and the first job would vanish from the chart.
    /// </summary>
    public static SalaryAxisDto SalaryAxis(IEnumerable<decimal> salaries)
    {
        var values = salaries.Where(s => s > 0).ToList();
        if (values.Count == 0) return new SalaryAxisDto(0, 0, 0, []);

        var lowest  = values.Min();
        var highest = values.Max();

        // One salary, or several identical ones: there is no range to derive a step from, so the
        // step comes from the value itself.
        var range = highest - lowest;
        if (range <= 0) range = highest;

        var step = NiceStep(range);
        var min  = Math.Floor(lowest / step) * step;
        if (min >= lowest) min -= step;
        if (min < 0) min = 0;

        var max = Math.Ceiling(highest / step) * step;
        if (max <= highest) max += step;

        var ticks = new List<decimal>();
        for (var tick = min; tick <= max; tick += step) ticks.Add(tick);

        return new SalaryAxisDto(min, max, step, ticks);
    }

    /// <summary>
    /// Two or three histories on one sheet, sharing both axes. Comparing salary steps drawn on
    /// different scales is the one way this chart can actively mislead, so the shared scale is
    /// computed over everyone before anybody is drawn.
    /// </summary>
    public static SnapshotComparisonDto Compare(
        IReadOnlyList<(SnapshotHeaderDto Header, IReadOnlyList<SnapshotJobRow> Jobs,
                       IReadOnlyList<SnapshotFlagDto> Flags)> candidates,
        DateOnly generatedOn)
    {
        var allJobs = candidates.SelectMany(c => c.Jobs).ToList();
        var salary   = SalaryAxis(allJobs.Select(j => j.MonthlySalary));
        var timeline = Timeline(allJobs, generatedOn);

        return new SnapshotComparisonDto
        {
            GeneratedOn = generatedOn,
            Timeline    = timeline,
            Salary      = salary,
            Snapshots   = candidates
                .Select(c => Build(c.Header, c.Jobs, c.Flags, generatedOn, timeline, salary))
                .ToList()
        };
    }

    // ---------------------------------------------------------------- internals

    private static readonly StringComparer CompanyComparer = StringComparer.OrdinalIgnoreCase;

    /// <summary>1, 2, 2.5 or 5 times a power of ten — the steps a reader can add up in their head.</summary>
    private static decimal NiceStep(decimal range)
    {
        var rough     = range / TargetSalaryTicks;
        var magnitude = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)rough)));

        foreach (var multiple in new[] { 1m, 2m, 2.5m, 5m })
            if (rough <= multiple * magnitude) return Math.Max(multiple * magnitude, MinimumSalaryStep);

        return Math.Max(10m * magnitude, MinimumSalaryStep);
    }

    /// <summary>A, B … Z, then AA, AB — five jobs never reach it, but the axis should not break.</summary>
    private static string Letter(int index)
    {
        var letter = string.Empty;

        for (var value = index; ; value = value / 26 - 1)
        {
            letter = (char)('A' + value % 26) + letter;
            if (value < 26) return letter;
        }
    }

    private static int MonthsBetween(DateOnly from, DateOnly to) =>
        ((to.Year - from.Year) * 12) + to.Month - from.Month;
}

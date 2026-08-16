namespace Topgrading.Api.DTOs.Snapshot;

/// <summary>
/// Everything the Snapshot chart is drawn from. The API answers geometry-ready data — axes,
/// blocks, bands — and never an image: the SVG is drawn in the browser, and the PDF is that same
/// page printed server-side, so there is exactly one drawing implementation.
/// </summary>
public sealed record SnapshotDto
{
    public required SnapshotHeaderDto Header { get; init; }

    /// <summary>The day the chart was generated. A current job is drawn up to here.</summary>
    public required DateOnly GeneratedOn { get; init; }

    public required TimelineAxisDto Timeline { get; init; }
    public required SalaryAxisDto Salary { get; init; }

    /// <summary>Legend "Posiciones y Compañías": one letter per company, in chronological order.</summary>
    public required IReadOnlyList<CompanyDto> Companies { get; init; }

    public required IReadOnlyList<SnapshotBlockDto> Blocks { get; init; }

    /// <summary>Drawn as the shaded "sin empleo de tiempo completo" band.</summary>
    public required IReadOnlyList<EmploymentGapDto> Gaps { get; init; }

    public required IReadOnlyList<SnapshotFlagDto> Flags { get; init; }
}

public sealed record SnapshotHeaderDto
{
    public int       ApplicationId     { get; init; }
    public int       CandidateId       { get; init; }
    /// <summary>Not for display: what a comparison checks before drawing two people together.</summary>
    public int       VacancyId         { get; init; }
    public int       ClientId          { get; init; }
    public string    CandidateName     { get; init; } = string.Empty;
    public string    ClientName        { get; init; } = string.Empty;
    public string    PositionName      { get; init; } = string.Empty;
    public string    StatusCode        { get; init; } = string.Empty;
    public string    StatusName        { get; init; } = string.Empty;
    public DateTime? SubmittedAt       { get; init; }
    public decimal?  CompetencyAverage { get; init; }
    public short?    ExamScore         { get; init; }
    public string?   DecisionReason    { get; init; }
    public DateTime? DecidedAt         { get; init; }
    public decimal?  SalaryExpectation { get; init; }
    public bool      HasPhoto          { get; init; }
    public string?   PhotoUrl          { get; init; }
}

/// <summary>Horizontal axis: years, from the first job to the day of generation.</summary>
public sealed record TimelineAxisDto(DateOnly From, DateOnly To, IReadOnlyList<int> Years);

/// <summary>
/// Vertical axis: monthly salary in Q. The floor is not zero — the spec's own reference chart
/// runs Q40,000–Q290,000 so the trajectory fills the area instead of hugging the top.
/// </summary>
public sealed record SalaryAxisDto(decimal Min, decimal Max, decimal Step, IReadOnlyList<decimal> Ticks);

public sealed record CompanyDto(string Letter, string Name);

/// <summary>One job: a block whose height is the salary and whose width is its duration.</summary>
public sealed record SnapshotBlockDto
{
    public int      JobId          { get; init; }
    /// <summary>Band "Posiciones Ocupadas": 1, 2, 3… in chronological order.</summary>
    public int      PositionNumber { get; init; }
    /// <summary>Band "Compañías": the letter of this block's company.</summary>
    public string   CompanyLetter  { get; init; } = string.Empty;
    public string   CompanyName    { get; init; } = string.Empty;
    public string   PositionName   { get; init; } = string.Empty;
    public DateOnly StartDate      { get; init; }
    /// <summary>What gets drawn: the real end, or the generation date if still employed.</summary>
    public DateOnly EndDate        { get; init; }
    public bool     IsCurrent      { get; init; }
    public decimal  MonthlySalary  { get; init; }
    public int      Months         { get; init; }

    public string LeavingReasonCode    { get; init; } = string.Empty;
    public string LeavingReasonLabel   { get; init; } = string.Empty;
    public string SupervisorRatingCode { get; init; } = string.Empty;
    public string SupervisorRatingLabel{ get; init; } = string.Empty;
    /// <summary>Band "Evaluación de Desempeño": the colour of this rating.</summary>
    public string RatingColorHex       { get; init; } = string.Empty;

    public string? ReferenceOutcomeCode     { get; init; }
    public string? ReferenceOutcomeLabel    { get; init; }
    public string? VerifiedRatingCode       { get; init; }
    public string? VerifiedRatingLabel      { get; init; }
    public string? VerifiedRatingColorHex   { get; init; }
    public bool?   RatingMatches            { get; init; }
    public bool    Discrepancy              { get; init; }
}

public sealed record EmploymentGapDto(DateOnly From, DateOnly To, int Months);

public sealed record SnapshotFlagDto(string Code, string Name, string? Detail);

/// <summary>
/// Two or three candidates on one sheet. Both axes are shared: side-by-side charts on different
/// scales would make the weaker history look like the stronger one.
/// </summary>
public sealed record SnapshotComparisonDto
{
    public required DateOnly GeneratedOn { get; init; }
    public required TimelineAxisDto Timeline { get; init; }
    public required SalaryAxisDto Salary { get; init; }
    public required IReadOnlyList<SnapshotDto> Snapshots { get; init; }
}

namespace Topgrading.Api.DTOs.Dashboard;

/// <summary>
/// The opening screen. Every number is counted at read time, never stored: an indicator that
/// disagrees with the list underneath it is worse than no indicator.
/// </summary>
public sealed record DashboardIndicatorsDto
{
    public long OpenVacancies      { get; init; }
    public long ActiveApplications { get; init; }
    /// <summary>Waiting on the candidate: invited or filling.</summary>
    public long AwaitingForm       { get; init; }
    /// <summary>Waiting on us: the form is in and the evaluation is not closed.</summary>
    public long AwaitingEvaluation { get; init; }
    public long Flagged            { get; init; }
    public long DecidedLast30Days  { get; init; }
    /// <summary>
    /// After how many days without a response a candidate is considered stale.
    /// Injected from configuration so the frontend does not hardcode a threshold.
    /// </summary>
    public int  StaleThresholdDays { get; init; }
}

/// <summary>One workflow state and how many processes sit in it. Empty states are included.</summary>
public sealed record PipelineStageDto
{
    public string StatusCode       { get; init; } = string.Empty;
    public string StatusName       { get; init; } = string.Empty;
    public short  SortOrder        { get; init; }
    public long   ApplicationCount { get; init; }
}

/// <summary>A submitted history carrying at least one inconsistency worth asking about.</summary>
public sealed record FlaggedApplicationDto
{
    public int       ApplicationId { get; init; }
    public string    CandidateName { get; init; } = string.Empty;
    public string    PositionName  { get; init; } = string.Empty;
    public string    ClientName    { get; init; } = string.Empty;
    public string    StatusCode    { get; init; } = string.Empty;
    public string    StatusName    { get; init; } = string.Empty;
    public DateTime? SubmittedAt   { get; init; }
    public long      FlagCount     { get; init; }
    /// <summary>The flag codes present, so the list can be read without a second call.</summary>
    public string[]  FlagCodes     { get; init; } = [];
    public long      TotalCount    { get; init; }
}

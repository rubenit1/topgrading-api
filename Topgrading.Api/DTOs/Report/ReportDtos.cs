namespace Topgrading.Api.DTOs.Report;

public sealed record ClientReportRowDto(
    int ClientId,
    string ClientName,
    DateOnly Month,
    long VacanciesOpened,
    long CandidatesEnrolled,
    long FormsSubmitted,
    long EvaluatedCount,
    long HiredCount,
    decimal? AvgHoursToSubmit
);

public sealed record RecruiterReportRowDto(
    int RecruiterId,
    string RecruiterName,
    DateOnly Month,
    long VacanciesOpened,
    long CandidatesEnrolled,
    long FormsSubmitted,
    long EvaluatedCount,
    long HiredCount,
    decimal? AvgHoursToSubmit
);

public sealed record FunnelReportDto(
    long TotalEnrolled,
    long TotalSubmitted,
    long TotalEvaluated,
    long TotalPresented,
    long TotalHired,
    decimal PctSubmitted,
    decimal PctEvaluated,
    decimal PctPresented,
    decimal PctHired,
    decimal? AvgHoursToSubmit,
    decimal? AvgHoursToDecide
);

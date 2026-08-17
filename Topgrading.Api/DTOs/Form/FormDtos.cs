using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.Form;

/// <summary>What the candidate sees when they sign in: their processes, newest first.</summary>
public sealed record MyApplicationDto
{
    public int       ApplicationId { get; init; }
    public int       VacancyId     { get; init; }
    public string    PositionName  { get; init; } = string.Empty;
    public string    ClientName    { get; init; } = string.Empty;
    public string    StatusCode    { get; init; } = string.Empty;
    public DateTime? SubmittedAt   { get; init; }
    /// <summary>False once submitted — the wizard renders it read-only.</summary>
    public bool      Writable      { get; init; }
}

public sealed record FormEducationDto
{
    public int?    Id                 { get; init; }
    public short   EducationLevelId   { get; init; }
    public string  LevelName          { get; init; } = string.Empty;
    public bool    Required           { get; init; }
    public short?  UniversityId       { get; init; }
    public string? UniversityName     { get; init; }
    public string? Institution        { get; init; }
    public string? ProgramName        { get; init; }
    public short?  EducationStatusId  { get; init; }
    public string? StatusName         { get; init; }
    public bool?   NeedsTerm          { get; init; }
    public string? TermRegime         { get; init; }
    public short?  TermNumber         { get; init; }
}

public sealed record SaveEducationDto : IValidatableObject
{
    [Required, Range(1, short.MaxValue)]
    public short EducationLevelId { get; init; }

    public short? UniversityId { get; init; }

    [MaxLength(200)]
    public string? Institution { get; init; }

    [Required, MaxLength(200)]
    public string ProgramName { get; init; } = string.Empty;

    public short? EducationStatusId { get; init; }

    [RegularExpression("^[ST]$", ErrorMessage = "Term regime must be S (semester) or T (trimester).")]
    public string? TermRegime { get; init; }

    public short? TermNumber { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // For level 1 (Diversificado): institution required, university_id must be null
        if (EducationLevelId == 1)
        {
            if (UniversityId is not null)
                yield return new ValidationResult("Diversificado cannot have a university.", [nameof(UniversityId)]);

            if (string.IsNullOrWhiteSpace(Institution))
                yield return new ValidationResult("Institution is required for Diversificado.", [nameof(Institution)]);
        }
        else
        {
            // For higher levels: exactly one of UniversityId or Institution
            if (UniversityId is not null && !string.IsNullOrWhiteSpace(Institution))
                yield return new ValidationResult("Provide either a university from the list or a custom institution name, not both.", [nameof(UniversityId), nameof(Institution)]);

            if (UniversityId is null && string.IsNullOrWhiteSpace(Institution))
                yield return new ValidationResult("Institution or university is required.", [nameof(UniversityId), nameof(Institution)]);
        }

        // Term regime and term number must be both null or both provided
        if ((TermRegime is null) != (TermNumber is null))
            yield return new ValidationResult("Both term regime and term number are required when specifying term progress.", [nameof(TermRegime), nameof(TermNumber)]);

        if (TermRegime == "S" && (TermNumber < 1 || TermNumber > 10))
            yield return new ValidationResult("Semester must be between 1 and 10.", [nameof(TermNumber)]);

        if (TermRegime == "T" && (TermNumber < 1 || TermNumber > 20))
            yield return new ValidationResult("Trimester must be between 1 and 20.", [nameof(TermNumber)]);
    }
}

public sealed record FormJobDto
{
    public int       Id                   { get; init; }
    public short     SortOrder            { get; init; }
    public string    CompanyName          { get; init; } = string.Empty;
    public string    PositionName         { get; init; } = string.Empty;
    public DateOnly  StartDate            { get; init; }
    public DateOnly? EndDate              { get; init; }
    public decimal   MonthlySalary        { get; init; }
    public string    LeavingReasonCode    { get; init; } = string.Empty;
    public string    SupervisorRatingCode { get; init; } = string.Empty;
    public string    SupervisorName       { get; init; } = string.Empty;
    public string    SupervisorTitle      { get; init; } = string.Empty;
    public string?   SupervisorPhone      { get; init; }
    public string?   SupervisorEmail      { get; init; }
}

/// <summary>
/// One job page of the wizard. The supervisor fields are mandatory by the TORC rule: the
/// candidate is told up front that these people will be called, and that is what makes the
/// answers honest.
/// </summary>
public sealed record SaveJobDto : IValidatableObject
{
    [Required, MaxLength(200)]
    public string CompanyName { get; init; } = string.Empty;

    [Required, MaxLength(200)]
    public string PositionName { get; init; } = string.Empty;

    [Required]
    public DateOnly? StartDate { get; init; }

    /// <summary>Null means still employed, which must pair with leaving reason 'N'.</summary>
    public DateOnly? EndDate { get; init; }

    [Required, Range(0.01, 99999999.99)]
    public decimal? MonthlySalary { get; init; }

    [Required, RegularExpression("^[ABCND]$")]
    public string LeavingReasonCode { get; init; } = string.Empty;

    [Required, RegularExpression("^[54321I]$")]
    public string SupervisorRatingCode { get; init; } = string.Empty;

    [Required, MaxLength(200)]
    public string SupervisorName { get; init; } = string.Empty;

    [Required, MaxLength(200)]
    public string SupervisorTitle { get; init; } = string.Empty;

    [MaxLength(30)]
    public string? SupervisorPhone { get; init; }

    [EmailAddress, MaxLength(254)]
    public string? SupervisorEmail { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(SupervisorPhone) && string.IsNullOrWhiteSpace(SupervisorEmail))
            yield return new ValidationResult(
                "A phone number or an e-mail address for the supervisor is required.",
                [nameof(SupervisorPhone), nameof(SupervisorEmail)]);

        if ((LeavingReasonCode == "N") != (EndDate is null))
            yield return new ValidationResult(
                "A job still held has no end date, and a job that ended needs one.",
                [nameof(EndDate), nameof(LeavingReasonCode)]);

        if (EndDate is not null && StartDate is not null && EndDate < StartDate)
            yield return new ValidationResult(
                "The end date cannot precede the start date.", [nameof(EndDate)]);
    }
}

public sealed record SaveSalaryExpectationDto
{
    // Deliberately NOT [Required]: null clears the field, which the wizard needs while the
    // candidate is still filling the form (see Candidate_can_clear_salary_expectation_with_null).
    // Being mandatory is enforced at submit time by fn_form_blockers, not here — adding
    // [Required] would also make validation answer 400 before the ownership check reaches 404.
    [Range(0.01, 99999999.99)]
    public decimal? SalaryExpectation { get; init; }
}

public sealed record TermsVersionDto(
    short Id,
    string Version,
    string Title,
    string Body,
    DateTime PublishedAt);

public sealed record AcceptConsentDto(short? TermsVersionId = null);

/// <summary>
/// What the candidate is shown before sending: their own answers plus whatever still blocks
/// the submission, so nothing is discovered only after pressing the button.
/// </summary>
public sealed record FormReviewDto
{
    public IReadOnlyList<FormEducationDto> Education         { get; init; } = [];
    public IReadOnlyList<FormJobDto>       Jobs              { get; init; } = [];
    public decimal?                        SalaryExpectation { get; init; }
    public bool                            HasPhoto          { get; init; }
    public string?                         PhotoUrl          { get; init; }
    public bool                            ConsentGiven      { get; init; }
    public bool                            TermsAccepted     { get; init; }
    public string?                         TermsVersion      { get; init; }
    public IReadOnlyList<string>           Blockers          { get; init; } = [];
    public bool                            CanSubmit         => Blockers.Count == 0;
}

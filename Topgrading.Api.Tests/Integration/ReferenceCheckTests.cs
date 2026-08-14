using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.DTOs.Evaluation;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class ReferenceCheckTests : IntegrationTest
{
    public ReferenceCheckTests(ApiFixture fixture) : base(fixture) { }

    [Fact]
    public async Task Reference_check_with_discrepant_rating_is_flagged_as_discrepancy()
    {
        var (staff, applicationId, jobId) = await SeedCandidateWithJobsAsync();

        // Recruiter calls the supervisor and records verified rating '3' when candidate declared '5'
        var save = await staff.PutAsJsonAsync(
            $"/api/application/{applicationId}/evaluation/reference-checks/{jobId}",
            new SaveReferenceCheckDto
            {
                OutcomeCode = "C",
                ContactedAt = DateTime.UtcNow,
                VerifiedRatingCode = "3",
                VerifiedPosition = "Gerente de Operaciones",
                VerifiedDatesMatch = true,
                Notes = "El supervisor indicó que su desempeño fue promedio."
            });

        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        // Fetch reference checks
        var list = await staff.GetFromJsonAsync<List<ReferenceCheckDto>>(
            $"/api/application/{applicationId}/evaluation/reference-checks");

        Assert.NotNull(list);
        var check = Assert.Single(list, x => x.JobId == jobId);
        Assert.Equal("C", check.OutcomeCode);
        Assert.Equal("Contactado", check.OutcomeLabel);
        Assert.Equal("5", check.DeclaredRatingCode);
        Assert.Equal("3", check.VerifiedRatingCode);
        Assert.False(check.RatingMatches);
        Assert.True(check.Discrepancy);
    }

    [Fact]
    public async Task Reference_check_with_uncontacted_outcome_is_not_flagged_as_discrepancy()
    {
        var (staff, applicationId, jobId) = await SeedCandidateWithJobsAsync();

        // Recruiter marks the job as uncontacted ('N')
        var save = await staff.PutAsJsonAsync(
            $"/api/application/{applicationId}/evaluation/reference-checks/{jobId}",
            new SaveReferenceCheckDto
            {
                OutcomeCode = "N",
                ContactedAt = DateTime.UtcNow,
                VerifiedRatingCode = null,
                Notes = "Número fuera de servicio tras varios intentos."
            });

        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        var list = await staff.GetFromJsonAsync<List<ReferenceCheckDto>>(
            $"/api/application/{applicationId}/evaluation/reference-checks");

        Assert.NotNull(list);
        var check = Assert.Single(list, x => x.JobId == jobId);
        Assert.Equal("N", check.OutcomeCode);
        Assert.Null(check.VerifiedRatingCode);
        Assert.Null(check.RatingMatches);
        Assert.False(check.Discrepancy); // Not contacted must NEVER be treated as a discrepancy
    }

    [Fact]
    public async Task Reference_check_with_matching_rating_returns_rating_matches_true()
    {
        var (staff, applicationId, jobId) = await SeedCandidateWithJobsAsync();

        // Recruiter records verified rating '5' matching declared '5'
        var save = await staff.PutAsJsonAsync(
            $"/api/application/{applicationId}/evaluation/reference-checks/{jobId}",
            new SaveReferenceCheckDto
            {
                OutcomeCode = "C",
                ContactedAt = DateTime.UtcNow,
                VerifiedRatingCode = "5",
                VerifiedPosition = "Gerente de Operaciones",
                VerifiedDatesMatch = true,
                Notes = "Excelente profesional, totalmente recomendado."
            });

        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        var list = await staff.GetFromJsonAsync<List<ReferenceCheckDto>>(
            $"/api/application/{applicationId}/evaluation/reference-checks");

        Assert.NotNull(list);
        var check = Assert.Single(list, x => x.JobId == jobId);
        Assert.Equal("5", check.DeclaredRatingCode);
        Assert.Equal("5", check.VerifiedRatingCode);
        Assert.True(check.RatingMatches);
        Assert.False(check.Discrepancy);
    }

    [Fact]
    public async Task Reference_check_check_constraint_rejects_rating_when_not_contacted()
    {
        var (staff, applicationId, jobId) = await SeedCandidateWithJobsAsync();

        // Attempting to provide a verified rating when outcome is 'N' (not contacted) must be rejected
        var save = await staff.PutAsJsonAsync(
            $"/api/application/{applicationId}/evaluation/reference-checks/{jobId}",
            new SaveReferenceCheckDto
            {
                OutcomeCode = "N",
                VerifiedRatingCode = "4", // Illegal per check constraint
                Notes = "Intento ilegal"
            });

        Assert.Equal(HttpStatusCode.BadRequest, save.StatusCode);
        var problem = await save.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.InvalidPayload, problem!.ErrorCode);
    }

    private async Task<(HttpClient Staff, int ApplicationId, int JobId)> SeedCandidateWithJobsAsync()
    {
        var staff = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var applicationId = await EnrolCandidateAsync(staff, vacancyId, "Roberto Gómez");

        // Insert job with declared supervisor rating '5'
        await ExecuteAsync(
            @"INSERT INTO job (application_id, sort_order, company_name, position_name, start_date,
                               end_date, monthly_salary, leaving_reason_code, supervisor_rating_code,
                               supervisor_name, supervisor_title, supervisor_phone)
              VALUES (@applicationId, 1, 'Logística Central', 'Gerente de Operaciones', '2020-01-01', '2023-01-01', 15000,
                      'A', '5', 'Lic. Estrada', 'Director', '5555-1234')",
            new { applicationId });

        var jobId = await QuerySingleAsync<int>(
            "SELECT id FROM job WHERE application_id = @applicationId LIMIT 1", new { applicationId });

        await SubmitAsync(applicationId);

        return (staff, applicationId, jobId);
    }
}

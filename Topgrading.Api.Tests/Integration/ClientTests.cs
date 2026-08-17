using System.Net;
using System.Net.Http.Json;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class ClientTests : IntegrationTest
{
    public ClientTests(ApiFixture fixture) : base(fixture) { }

    private static string UniqueName() => $"Cliente {Guid.NewGuid():N}"[..24];

    private sealed record ClientBody(
        int Id,
        string Name,
        string? ContactName,
        string? ContactPhone1,
        string? ContactPhone2,
        string? Email,
        string? Nit,
        long VacancyCount,
        long OpenCount,
        bool Active,
        DateTime CreatedAt);

    private sealed record ClientMonthlyBody(
        DateOnly Month,
        long CandidateCount,
        long VacancyCount,
        long HiredCount);

    [Fact]
    public async Task Creating_a_client_with_all_contact_fields_and_reading_it_back()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var name = UniqueName();
        var nit = $"{Random.Shared.Next(10000000, 99999999)}-K";

        var createResponse = await staff.PostAsJsonAsync("/api/client", new
        {
            name,
            contactName = "Lic. Roberto Gómez",
            contactPhone1 = "+502 2333-4455",
            contactPhone2 = "+502 5555-6677",
            email = "roberto.gomez@empresa.gt",
            nit
        });

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<CreatedBody>();
        Assert.NotNull(created);

        var getResponse = await staff.GetAsync($"/api/client/{created.Id}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var client = await getResponse.Content.ReadFromJsonAsync<ClientBody>();
        Assert.NotNull(client);
        Assert.Equal(name, client.Name);
        Assert.Equal("Lic. Roberto Gómez", client.ContactName);
        Assert.Equal("+502 2333-4455", client.ContactPhone1);
        Assert.Equal("+502 5555-6677", client.ContactPhone2);
        Assert.Equal("roberto.gomez@empresa.gt", client.Email);
        Assert.Equal(nit, client.Nit);
    }

    [Fact]
    public async Task Quick_client_creation_without_optional_fields_succeeds()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var name = UniqueName();

        var response = await staff.PostAsJsonAsync("/api/client", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var created = await response.Content.ReadFromJsonAsync<CreatedBody>();
        Assert.NotNull(created);

        var client = await (await staff.GetAsync($"/api/client/{created.Id}")).Content.ReadFromJsonAsync<ClientBody>();
        Assert.NotNull(client);
        Assert.Equal(name, client.Name);
        Assert.Null(client.ContactName);
        Assert.Null(client.ContactPhone1);
        Assert.Null(client.ContactPhone2);
        Assert.Null(client.Email);
        Assert.Null(client.Nit);
    }

    [Fact]
    public async Task Updating_a_client_preserves_unmodified_fields()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var name = UniqueName();
        var nit = $"{Random.Shared.Next(10000000, 99999999)}-1";

        var createResponse = await staff.PostAsJsonAsync("/api/client", new
        {
            name,
            contactName = "Contacto Original",
            contactPhone1 = "12345678",
            contactPhone2 = "87654321",
            email = "original@empresa.gt",
            nit
        });
        var created = await createResponse.Content.ReadFromJsonAsync<CreatedBody>();
        Assert.NotNull(created);

        // Update only phone1, sending original name, email and nit
        var updateResponse = await staff.PutAsJsonAsync($"/api/client/{created.Id}", new
        {
            name,
            contactName = "Contacto Original",
            contactPhone1 = "+502 9999-0000",
            contactPhone2 = "87654321",
            email = "original@empresa.gt",
            nit
        });
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);

        var updated = await (await staff.GetAsync($"/api/client/{created.Id}")).Content.ReadFromJsonAsync<ClientBody>();
        Assert.NotNull(updated);
        Assert.Equal("+502 9999-0000", updated.ContactPhone1);
        Assert.Equal("original@empresa.gt", updated.Email);
        Assert.Equal(nit, updated.Nit);
    }

    [Fact]
    public async Task Duplicate_NIT_is_rejected_with_40901()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var nit = $"{Random.Shared.Next(10000000, 99999999)}-2";

        var first = await staff.PostAsJsonAsync("/api/client", new
        {
            name = UniqueName(),
            nit
        });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await staff.PostAsJsonAsync("/api/client", new
        {
            name = UniqueName(),
            nit
        });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var problem = await second.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.NotNull(problem);
        Assert.Equal(ErrorCode.Duplicate, problem.ErrorCode);
    }

    [Fact]
    public async Task Client_mutations_write_audit_trail()
    {
        var admin = await ClientForAsync(RoleCode.Admin);
        var name = UniqueName();

        // 1. Create
        var createResponse = await admin.PostAsJsonAsync("/api/client", new { name });
        var created = await createResponse.Content.ReadFromJsonAsync<CreatedBody>();
        Assert.NotNull(created);

        // 2. Update
        await admin.PutAsJsonAsync($"/api/client/{created.Id}", new { name = $"{name} Modificado" });

        // 3. Deactivate
        await admin.DeleteAsync($"/api/client/{created.Id}");

        // 4. Reactivate
        await admin.PostAsync($"/api/client/{created.Id}/reactivate", null);

        // Verify audit log directly against the database table
        var audits = await QueryAsync<string>(
            "SELECT action FROM audit_event WHERE entity_name = 'client' AND entity_id = @id ORDER BY occurred_at ASC",
            new { id = created.Id });

        Assert.Contains(AuditAction.ClientCreated, audits);
        Assert.Contains(AuditAction.ClientUpdated, audits);
        Assert.Contains(AuditAction.ClientDeactivated, audits);
        Assert.Contains(AuditAction.ClientReactivated, audits);
    }

    [Fact]
    public async Task Monthly_history_calculates_counts_and_includes_zero_activity_months()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var name = UniqueName();

        var createResponse = await staff.PostAsJsonAsync("/api/client", new { name });
        var created = await createResponse.Content.ReadFromJsonAsync<CreatedBody>();
        Assert.NotNull(created);
        var clientId = created.Id;

        // Seed 1 vacancy under this client
        var templateId = await QuerySingleAsync<short>("SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);

        var vacancyResponse = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId,
            positionName = "Gerente de Operaciones",
            positionTemplateId = templateId,
            recruiterId,
            salaryMin = 5000m,
            salaryMax = 8000m
        });
        Assert.Equal(HttpStatusCode.Created, vacancyResponse.StatusCode);
        var vacancyId = (await vacancyResponse.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        // Seed candidate application
        var applicationId = await EnrolCandidateAsync(staff, vacancyId, "Candidato Histórico");
        await SubmitAsync(applicationId, "ACCEPTED");

        // Request 6 months of history
        var response = await staff.GetAsync($"/api/client/{clientId}/monthly?months=6");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var history = await response.Content.ReadFromJsonAsync<List<ClientMonthlyBody>>();
        Assert.NotNull(history);
        Assert.Equal(6, history.Count); // Exactly 6 continuous months returned

        var currentMonth = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1 - DateTime.UtcNow.Day);
        var currentEntry = history.FirstOrDefault(h => h.Month == currentMonth);
        Assert.NotNull(currentEntry);
        Assert.True(currentEntry.CandidateCount >= 1);
        Assert.True(currentEntry.VacancyCount >= 1);
        Assert.True(currentEntry.HiredCount >= 1);

        // Past months with no activity must have count == 0 and not be skipped
        var pastEntries = history.Where(h => h.Month < currentMonth).ToList();
        Assert.NotEmpty(pastEntries);
        Assert.All(pastEntries, entry =>
        {
            Assert.Equal(0, entry.CandidateCount);
            Assert.Equal(0, entry.VacancyCount);
            Assert.Equal(0, entry.HiredCount);
        });
    }
}

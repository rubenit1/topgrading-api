using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.DTOs.University;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class UniversityTests : IntegrationTest
{
    public UniversityTests(ApiFixture fixture) : base(fixture) { }

    // ---------------------------------------------------------------- access control

    [Fact]
    public async Task Anonymous_callers_cannot_access_university_endpoints()
    {
        var anon = _fixture.CreateAnonymousClient();

        var list       = await anon.GetAsync("/api/university");
        var single     = await anon.GetAsync("/api/university/1");
        var create     = await anon.PostAsJsonAsync("/api/university", new { name = "Anon U" });
        var update     = await anon.PutAsJsonAsync("/api/university/1", new { name = "Anon U" });
        var delete     = await anon.DeleteAsync("/api/university/1");
        var reactivate = await anon.PostAsync("/api/university/1/reactivate", null);

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, single.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, update.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, reactivate.StatusCode);
    }

    [Fact]
    public async Task Candidates_and_recruiters_can_read_but_cannot_mutate()
    {
        var candidate = _fixture.CreateClientFor(RoleCode.Candidate);
        var recruiter = _fixture.CreateClientFor(RoleCode.Recruiter);

        // Read access
        var candList = await candidate.GetAsync("/api/university");
        var recList  = await recruiter.GetAsync("/api/university");
        var candGet  = await candidate.GetAsync("/api/university/1");

        Assert.Equal(HttpStatusCode.OK, candList.StatusCode);
        Assert.Equal(HttpStatusCode.OK, recList.StatusCode);
        Assert.Equal(HttpStatusCode.OK, candGet.StatusCode);

        // Mutation rejected (403 Forbidden)
        var candCreate = await candidate.PostAsJsonAsync("/api/university", new { name = "Cand U" });
        var candUpdate = await candidate.PutAsJsonAsync("/api/university/1", new { name = "Cand U" });
        var candDelete = await candidate.DeleteAsync("/api/university/1");
        var recCreate  = await recruiter.PostAsJsonAsync("/api/university", new { name = "Rec U" });

        Assert.Equal(HttpStatusCode.Forbidden, candCreate.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, candUpdate.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, candDelete.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, recCreate.StatusCode);
    }

    // ---------------------------------------------------------------- CRUD & audit

    [Fact]
    public async Task Admin_performs_full_university_lifecycle_with_audit()
    {
        var (admin, adminId) = await AdminClientWithIdAsync();
        var uniqueName = $"Test University {Guid.NewGuid():N}"[..30];

        // 1. Create
        var createResponse = await admin.PostAsJsonAsync("/api/university", new UniversityCreateDto(uniqueName));
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<UniversityCreatedResponse>();
        Assert.NotNull(created);
        Assert.True(created.Id > 0);

        // Audit check
        var createAudit = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE app_user_id = @adminId AND action = 'UNIVERSITY_CREATED'
                 AND entity_name = 'university' AND entity_id = @id",
            new { adminId, id = created.Id });
        Assert.Equal(1, createAudit);

        // 2. Get by Id
        var getResponse = await admin.GetAsync($"/api/university/{created.Id}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var item = await getResponse.Content.ReadFromJsonAsync<UniversityDto>();
        Assert.NotNull(item);
        Assert.Equal(uniqueName, item.Name);
        Assert.True(item.Active);

        // 3. Update
        var updatedName = uniqueName + " Updated";
        var updateResponse = await admin.PutAsJsonAsync($"/api/university/{created.Id}", new UniversityUpdateDto(updatedName));
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);

        var updateAudit = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE app_user_id = @adminId AND action = 'UNIVERSITY_UPDATED'
                 AND entity_name = 'university' AND entity_id = @id",
            new { adminId, id = created.Id });
        Assert.Equal(1, updateAudit);

        // 4. Deactivate
        var deleteResponse = await admin.DeleteAsync($"/api/university/{created.Id}");
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);

        var deactivateAudit = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE app_user_id = @adminId AND action = 'UNIVERSITY_DEACTIVATED'
                 AND entity_name = 'university' AND entity_id = @id",
            new { adminId, id = created.Id });
        Assert.Equal(1, deactivateAudit);

        // Candidate listing should not include inactive
        var candidateList = await _fixture.CreateClientFor(RoleCode.Candidate).GetFromJsonAsync<UniversityDto[]>("/api/university");
        Assert.DoesNotContain(candidateList!, u => u.Id == created.Id);

        // Admin listing with includeInactive=true includes it
        var adminList = await admin.GetFromJsonAsync<UniversityDto[]>("/api/university?includeInactive=true");
        Assert.Contains(adminList!, u => u.Id == created.Id && !u.Active);

        // 5. Reactivate
        var reactivateResponse = await admin.PostAsync($"/api/university/{created.Id}/reactivate", null);
        Assert.Equal(HttpStatusCode.OK, reactivateResponse.StatusCode);

        var reactivateAudit = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE app_user_id = @adminId AND action = 'UNIVERSITY_REACTIVATED'
                 AND entity_name = 'university' AND entity_id = @id",
            new { adminId, id = created.Id });
        Assert.Equal(1, reactivateAudit);
    }

    [Fact]
    public async Task Creating_duplicate_university_returns_409()
    {
        var (admin, _) = await AdminClientWithIdAsync();
        var uniqueName = $"Uni Dupe {Guid.NewGuid():N}"[..25];

        var first = await admin.PostAsJsonAsync("/api/university", new UniversityCreateDto(uniqueName));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        // Exact name
        var second = await admin.PostAsJsonAsync("/api/university", new UniversityCreateDto(uniqueName));
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        // Case-insensitive duplicate
        var third = await admin.PostAsJsonAsync("/api/university", new UniversityCreateDto(uniqueName.ToUpperInvariant()));
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
    }

    [Fact]
    public async Task Updating_to_existing_duplicate_name_returns_409()
    {
        var (admin, _) = await AdminClientWithIdAsync();
        var nameA = $"Uni A {Guid.NewGuid():N}"[..25];
        var nameB = $"Uni B {Guid.NewGuid():N}"[..25];

        var resA = await admin.PostAsJsonAsync("/api/university", new UniversityCreateDto(nameA));
        var resB = await admin.PostAsJsonAsync("/api/university", new UniversityCreateDto(nameB));

        var createdA = await resA.Content.ReadFromJsonAsync<UniversityCreatedResponse>();
        var createdB = await resB.Content.ReadFromJsonAsync<UniversityCreatedResponse>();

        var conflict = await admin.PutAsJsonAsync($"/api/university/{createdB!.Id}", new UniversityUpdateDto(nameA));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
    }

    [Fact]
    public async Task Non_existent_university_returns_404()
    {
        var (admin, _) = await AdminClientWithIdAsync();
        const short nonExistentId = 9999;

        var get = await admin.GetAsync($"/api/university/{nonExistentId}");
        var put = await admin.PutAsJsonAsync($"/api/university/{nonExistentId}", new UniversityUpdateDto("Does not exist"));
        var del = await admin.DeleteAsync($"/api/university/{nonExistentId}");
        var react = await admin.PostAsync($"/api/university/{nonExistentId}/reactivate", null);

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, del.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, react.StatusCode);
    }

    [Fact]
    public async Task University_seed_carries_the_seventeen_authorised_guatemalan_universities()
    {
        // Counted over the seeded names, never over the whole table: other tests add and
        // soft-delete their own universities, so `count(*)` here would depend on run order.
        // The 17 are the 16 CEPS-authorised private universities plus USAC (public).
        string[] seeded =
        [
            "Universidad de San Carlos de Guatemala", "Universidad Rafael Landívar",
            "Universidad del Valle de Guatemala",     "Universidad Mariano Gálvez",
            "Universidad Francisco Marroquín",        "Universidad Galileo",
            "Universidad Rural",                      "Universidad Mesoamericana",
            "Universidad Panamericana",               "Universidad de San Pablo",
            "Universidad del Istmo",                  "Universidad InterNaciones",
            "Universidad de Occidente",               "Universidad Da Vinci de Guatemala",
            "Universidad Regional de Guatemala",      "Universidad Juan José Arévalo Bermejo",
            "Universidad Americana"
        ];

        using var connection = _fixture.OpenConnection();
        var present = (await connection.QueryAsync<string>(
            "SELECT name FROM university WHERE name = ANY(@seeded)", new { seeded })).ToList();

        Assert.Equal(17, seeded.Length);
        Assert.Empty(seeded.Except(present));
    }

    // ---------------------------------------------------------------- direct SQL coverage

    [Fact]
    public void Direct_sql_fn_crud_university_handles_all_branches()
    {
        using var conn = _fixture.OpenConnection();

        // 1. Invalid option
        var invalid = conn.QueryFirst<(string? Message, int? Code, short? Id, string? Name, bool? Active)>(
            "SELECT * FROM fn_crud_university('Z', NULL::smallint, NULL::varchar, false, NULL::integer)");
        Assert.Equal(40001, invalid.Code);

        // 2. Empty create
        var emptyCreate = conn.QueryFirst<(string? Message, int? Code, short? Id, string? Name, bool? Active)>(
            "SELECT * FROM fn_crud_university('C', NULL::smallint, '   '::varchar, false, NULL::integer)");
        Assert.Equal(40001, emptyCreate.Code);

        // 3. Update with empty name
        var emptyUpdate = conn.QueryFirst<(string? Message, int? Code, short? Id, string? Name, bool? Active)>(
            "SELECT * FROM fn_crud_university('U', 1::smallint, '   '::varchar, false, NULL::integer)");
        Assert.Equal(40001, emptyUpdate.Code);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<(HttpClient Client, int AdminId)> AdminClientWithIdAsync()
    {
        using var connection = _fixture.OpenConnection();
        var adminId = await connection.QuerySingleAsync<int>(
            @"INSERT INTO app_user (full_name, email, password_hash, role_id, must_change_password)
              SELECT 'Uni Admin', @email, 'x', r.id, false FROM role r WHERE r.code = 'ADMIN'
              RETURNING id",
            new { email = $"uni-admin-{Guid.NewGuid():N}@example.com" });

        return (_fixture.CreateClientFor(RoleCode.Admin, adminId), adminId);
    }

    private sealed record UniversityCreatedResponse(short Id, string Message);
}


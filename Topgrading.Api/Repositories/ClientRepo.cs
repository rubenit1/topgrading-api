using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.Client;

namespace Topgrading.Api.Repositories;

/// <summary>The hiring companies Assertive recruits for.</summary>
public sealed class ClientRepo
{
    private const string Fn =
        "SELECT * FROM fn_crud_client(@option::char(1), @id, @name, @contactName, @contactPhone1, @contactPhone2, @email, @nit, @page, @pageSize, @actorId)";

    private const string FnMonthly =
        "SELECT * FROM fn_client_monthly_history(@clientId, @months)";

    private readonly string _cs;

    public ClientRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    private static object Args(
        string option, int? id = null, string? name = null,
        string? contactName = null, string? contactPhone1 = null, string? contactPhone2 = null,
        string? email = null, string? nit = null,
        int page = 1, int pageSize = 20, int? actorId = null)
        => new
        {
            option,
            id,
            name,
            contactName,
            contactPhone1,
            contactPhone2,
            email,
            nit,
            page,
            pageSize,
            actorId
        };

    public async Task<(ProcMsg Result, int? Id)> CreateAsync(ClientCreateDto dto, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            Fn,
            Args("C",
                name: dto.Name,
                contactName: dto.ContactName,
                contactPhone1: dto.ContactPhone1,
                contactPhone2: dto.ContactPhone2,
                email: dto.Email,
                nit: dto.Nit,
                actorId: actorId));

        return (new ProcMsg(row?.Message, row?.Code), row?.Id);
    }

    public async Task<IReadOnlyList<ClientDto>> ListAsync(int page, int pageSize)
    {
        using var conn = Open();
        return (await conn.QueryAsync<ClientDto>(Fn, Args("R", page: page, pageSize: pageSize)))
            .ToList();
    }

    public async Task<ClientDto?> GetAsync(int id)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<ClientDto>(Fn, Args("I", id));
    }

    public async Task<ProcMsg> UpdateAsync(int id, ClientUpdateDto dto, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            Fn,
            Args("U",
                id: id,
                name: dto.Name,
                contactName: dto.ContactName,
                contactPhone1: dto.ContactPhone1,
                contactPhone2: dto.ContactPhone2,
                email: dto.Email,
                nit: dto.Nit,
                actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> DeactivateAsync(int id, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            Fn, Args("D", id, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> ReactivateAsync(int id, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            Fn, Args("A", id, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<IReadOnlyList<ClientMonthlyHistoryDto>> MonthlyHistoryAsync(int clientId, int months)
    {
        using var conn = Open();
        return (await conn.QueryAsync<ClientMonthlyHistoryDto>(
            FnMonthly, new { clientId, months })).ToList();
    }
}

namespace Topgrading.Api.Repositories;

/// <summary>
/// The single shape every <c>fn_crud_*</c> mutation returns. Init-only properties, not a
/// positional record: Dapper matches a positional record by full constructor signature, which
/// cannot work against the wider result sets these functions share with their read options.
/// </summary>
internal sealed record MutationRow
{
    public string? Message { get; init; }
    public int?    Code    { get; init; }
    public int?    Id      { get; init; }
}

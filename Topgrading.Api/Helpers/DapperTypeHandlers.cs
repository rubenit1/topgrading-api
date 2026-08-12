using System.Data;
using Dapper;

namespace Topgrading.Api.Helpers;

/// <summary>
/// Dapper cannot pass a <see cref="DateOnly"/> as a parameter on its own, even though Npgsql
/// maps PostgreSQL <c>date</c> to it in both directions. Without these the job pages fail at
/// runtime with "cannot be used as a parameter value".
///
/// <see cref="DateOnly"/> is the right type here: employment dates have month precision and no
/// time zone, and a <see cref="DateTime"/> would invite an offset to creep into a birthday or a
/// start date.
/// </summary>
public sealed class DateOnlyTypeHandler : SqlMapper.TypeHandler<DateOnly>
{
    public override void SetValue(IDbDataParameter parameter, DateOnly value)
    {
        parameter.DbType = DbType.Date;
        parameter.Value  = value.ToDateTime(TimeOnly.MinValue);
    }

    public override DateOnly Parse(object value) => value switch
    {
        DateOnly date     => date,
        DateTime dateTime => DateOnly.FromDateTime(dateTime),
        string text       => DateOnly.Parse(text),
        _ => throw new InvalidCastException($"Cannot read {value.GetType()} as a DateOnly.")
    };
}

public static class DapperConfiguration
{
    public static void Register()
    {
        // monthly_salary -> MonthlySalary, without aliasing every column in every function.
        DefaultTypeMap.MatchNamesWithUnderscores = true;

        SqlMapper.AddTypeHandler(new DateOnlyTypeHandler());
    }
}

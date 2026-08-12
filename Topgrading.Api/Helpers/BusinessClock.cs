namespace Topgrading.Api.Helpers;

/// <summary>
/// The date the business is on. Assertive works in Guatemala; the server may not be there, and a
/// Snapshot generated at nine at night should not be dated tomorrow because the host runs in UTC.
///
/// A fixed offset, not a time-zone lookup: Guatemala has had no daylight saving since 2006, so
/// UTC-6 is exact and does not depend on the tz database the hosting happens to ship.
/// </summary>
public static class BusinessClock
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(-6);

    public static DateOnly Today => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(Offset).Date);
}

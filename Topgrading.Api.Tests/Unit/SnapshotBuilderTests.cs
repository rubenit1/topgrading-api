using Topgrading.Api.DTOs.Snapshot;
using Topgrading.Api.Services;

namespace Topgrading.Api.Tests.Unit;

/// <summary>
/// The geometry of the Snapshot. Everything here is a pure function over a job list, which is
/// why it is worth testing without a database or an HTTP host in the way: these are the rules
/// that decide whether a chart handed to a client company tells the truth.
/// </summary>
public sealed class SnapshotBuilderTests
{
    private static readonly DateOnly Today = new(2026, 8, 12);

    // ---------------------------------------------------------------- companies and order

    [Fact]
    public void Companies_get_their_letter_by_first_appearance()
    {
        var snapshot = Build(
            Job(1, "2015-01-01", "2018-01-01", 8000,  company: "Banco Uno"),
            Job(2, "2018-02-01", "2021-01-01", 12000, company: "Seguros Dos"),
            Job(3, "2021-02-01", null,         20000, company: "Banco Uno"));

        Assert.Equal(["A", "B"], snapshot.Companies.Select(c => c.Letter));
        Assert.Equal(["Banco Uno", "Seguros Dos"], snapshot.Companies.Select(c => c.Name));

        // Returning to a former employer keeps its letter; a third one would draw a move that
        // never happened.
        Assert.Equal(["A", "B", "A"], snapshot.Blocks.Select(b => b.CompanyLetter));
    }

    [Fact]
    public void The_same_company_typed_differently_is_still_one_company()
    {
        var snapshot = Build(
            Job(1, "2015-01-01", "2018-01-01", 8000,  company: "Banco Uno"),
            Job(2, "2018-02-01", null,         12000, company: " banco uno "));

        Assert.Single(snapshot.Companies);
        Assert.Equal(["A", "A"], snapshot.Blocks.Select(b => b.CompanyLetter));
    }

    [Fact]
    public void Positions_are_numbered_chronologically_not_in_the_order_they_were_typed()
    {
        // The form lets the candidate add jobs in any order; the chart reads left to right.
        var snapshot = Build(
            Job(1, "2021-01-01", null,         20000, company: "Tres"),
            Job(2, "2015-01-01", "2018-01-01", 8000,  company: "Uno"),
            Job(3, "2018-02-01", "2020-12-01", 12000, company: "Dos"));

        Assert.Equal(["Uno", "Dos", "Tres"], snapshot.Blocks.Select(b => b.CompanyName));
        Assert.Equal([1, 2, 3], snapshot.Blocks.Select(b => b.PositionNumber));
    }

    // ---------------------------------------------------------------- blocks

    [Fact]
    public void A_current_job_is_drawn_up_to_the_generation_date()
    {
        var snapshot = Build(Job(1, "2024-02-01", null, 15000));

        var block = Assert.Single(snapshot.Blocks);
        Assert.True(block.IsCurrent);
        Assert.Equal(Today, block.EndDate);
        Assert.Equal(30, block.Months);
    }

    [Fact]
    public void A_gap_longer_than_a_month_is_drawn_a_shorter_one_is_not()
    {
        var withGap = Build(
            Job(1, "2015-01-01", "2018-01-01", 8000),
            Job(2, "2018-09-01", null,         12000, company: "Otra"));

        var gap = Assert.Single(withGap.Gaps);
        Assert.Equal(new DateOnly(2018, 1, 1), gap.From);
        Assert.Equal(8, gap.Months);

        var continuous = Build(
            Job(1, "2015-01-01", "2018-01-01", 8000),
            Job(2, "2018-02-01", null,         12000, company: "Otra"));

        Assert.Empty(continuous.Gaps);
    }

    // ---------------------------------------------------------------- salary axis

    [Fact]
    public void The_axis_floor_sits_below_the_lowest_salary_so_the_first_job_is_visible()
    {
        // Measured from its own value, the shortest block would be drawn with no height at all.
        var snapshot = Build(
            Job(1, "2015-01-01", "2018-01-01", 40000),
            Job(2, "2018-02-01", null,         290000, company: "Otra"));

        Assert.True(snapshot.Salary.Min < 40000);
        Assert.True(snapshot.Salary.Max >= 290000);
        Assert.Equal(snapshot.Salary.Ticks.First(), snapshot.Salary.Min);
        Assert.Equal(snapshot.Salary.Ticks.Last(), snapshot.Salary.Max);
    }

    [Fact]
    public void The_step_is_a_round_number_and_the_ticks_are_evenly_spaced()
    {
        var axis = SnapshotBuilder.SalaryAxis([7350m, 41200m]);

        Assert.Contains(axis.Step / (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)axis.Step))),
                        new[] { 1m, 2m, 2.5m, 5m });
        Assert.All(axis.Ticks.Zip(axis.Ticks.Skip(1)), pair => Assert.Equal(axis.Step, pair.Second - pair.First));
    }

    [Fact]
    public void A_single_salary_still_produces_a_usable_scale()
    {
        var axis = SnapshotBuilder.SalaryAxis([40000m]);

        Assert.True(axis.Min < 40000);
        Assert.True(axis.Max > 40000);
        Assert.True(axis.Step > 0);
    }

    [Fact]
    public void An_empty_history_produces_an_empty_chart_rather_than_an_error()
    {
        // A submitted form always has jobs, but the recruiter can open a Snapshot of anything
        // and a crash here would take down the whole screen.
        var snapshot = Build();

        Assert.Empty(snapshot.Blocks);
        Assert.Empty(snapshot.Companies);
        Assert.Empty(snapshot.Salary.Ticks);
        Assert.Equal([Today.Year], snapshot.Timeline.Years);
    }

    // ---------------------------------------------------------------- timeline

    [Fact]
    public void The_timeline_runs_from_the_first_job_to_the_day_of_generation()
    {
        var snapshot = Build(
            Job(1, "2015-06-01", "2018-01-01", 8000),
            Job(2, "2018-02-01", "2019-01-01", 12000, company: "Otra"));

        Assert.Equal(new DateOnly(2015, 6, 1), snapshot.Timeline.From);
        Assert.Equal(Today, snapshot.Timeline.To);
        Assert.Equal(Enumerable.Range(2015, 12), snapshot.Timeline.Years);
    }

    // ---------------------------------------------------------------- comparison

    [Fact]
    public void Compared_candidates_share_both_axes()
    {
        // Side by side on their own scales, the weaker history would look like the stronger one:
        // the same bar height would mean Q12,000 on one chart and Q90,000 on the other.
        var modest = new[] { Job(1, "2019-01-01", null, 12000) };
        var senior = new[] { Job(1, "2012-01-01", null, 90000, company: "Otra") };

        var comparison = SnapshotBuilder.Compare(
            [(Header("Ana"), modest, []), (Header("Beto"), senior, [])], Today);

        Assert.Equal(2, comparison.Snapshots.Count);
        Assert.All(comparison.Snapshots, s => Assert.Equal(comparison.Salary, s.Salary));
        Assert.All(comparison.Snapshots, s => Assert.Equal(comparison.Timeline, s.Timeline));

        // The shared scale is the one that fits everybody, not the first candidate's.
        Assert.True(comparison.Salary.Max >= 90000);
        Assert.True(comparison.Salary.Min <= 12000);
        Assert.Equal(2012, comparison.Timeline.Years.First());
    }

    // ---------------------------------------------------------------- helpers

    private static SnapshotDto Build(params SnapshotJobRow[] jobs) =>
        SnapshotBuilder.Build(Header("Ana"), jobs, [], Today);

    private static SnapshotHeaderDto Header(string name) => new()
    {
        ApplicationId = 1, CandidateName = name, ClientName = "Cliente", PositionName = "Gerente"
    };

    private static SnapshotJobRow Job(
        short sortOrder, string start, string? end, decimal salary, string company = "ACME") => new()
    {
        JobId                 = sortOrder,
        SortOrder             = sortOrder,
        CompanyName           = company,
        PositionName          = "Analista",
        StartDate             = DateOnly.Parse(start),
        EndDate               = end is null ? null : DateOnly.Parse(end),
        MonthlySalary         = salary,
        LeavingReasonCode     = end is null ? "N" : "A",
        LeavingReasonLabel    = end is null ? "Aún Laborando" : "Renuncia",
        SupervisorRatingCode  = "5",
        SupervisorRatingLabel = "Excelente",
        RatingColorHex        = "#2E7D32"
    };
}

using Topgrading.Api.Services;

namespace Topgrading.Api.Tests.Unit;

/// <summary>
/// The gap and flag rules feed both the Snapshot and the recruiter's warnings, and they are the
/// signals used to tell an A-Player from a Non-A Player. Pure functions, so they get pure tests.
/// </summary>
public sealed class EmploymentHistoryAnalyzerTests
{
    private static readonly DateOnly Today = new(2026, 8, 11);

    private static JobPeriod Job(short order, string start, string? end = null) =>
        new(order, DateOnly.Parse(start), end is null ? null : DateOnly.Parse(end));

    // ---------------------------------------------------------------- gaps

    [Fact]
    public void Consecutive_jobs_leave_no_gap()
    {
        var jobs = new[] { Job(1, "2020-01-01", "2022-01-01"), Job(2, "2022-01-01", "2024-01-01") };

        Assert.Empty(EmploymentHistoryAnalyzer.FindGaps(jobs, Today));
    }

    [Fact]
    public void A_single_month_between_jobs_is_not_reported()
    {
        // Changing employers with a month in between is ordinary, not a red flag.
        var jobs = new[] { Job(1, "2020-01-01", "2022-01-01"), Job(2, "2022-02-01", "2024-01-01") };

        Assert.Empty(EmploymentHistoryAnalyzer.FindGaps(jobs, Today));
    }

    [Fact]
    public void A_longer_break_is_reported_with_its_boundaries()
    {
        var jobs = new[] { Job(1, "2020-01-01", "2022-01-01"), Job(2, "2022-09-01", "2024-01-01") };

        var gap = Assert.Single(EmploymentHistoryAnalyzer.FindGaps(jobs, Today));

        Assert.Equal(new DateOnly(2022, 1, 1), gap.From);
        Assert.Equal(new DateOnly(2022, 9, 1), gap.To);
        Assert.Equal(8, gap.Months);
    }

    [Fact]
    public void Overlapping_jobs_do_not_invent_a_gap_between_them()
    {
        // Two jobs at once is one continuous stretch of employment. Comparing consecutive rows
        // without merging would report the space between job 1 and job 3 as unemployment.
        var jobs = new[]
        {
            Job(1, "2020-01-01", "2023-01-01"),
            Job(2, "2021-01-01", "2021-06-01"),
            Job(3, "2023-01-01", "2024-01-01")
        };

        Assert.Empty(EmploymentHistoryAnalyzer.FindGaps(jobs, Today));
    }

    [Fact]
    public void A_gap_after_a_job_that_ended_early_is_measured_from_the_latest_end()
    {
        var jobs = new[]
        {
            Job(1, "2018-01-01", "2021-06-01"),
            Job(2, "2019-01-01", "2019-03-01"),   // fully inside the first
            Job(3, "2022-06-01", "2024-01-01")
        };

        var gap = Assert.Single(EmploymentHistoryAnalyzer.FindGaps(jobs, Today));

        Assert.Equal(new DateOnly(2021, 6, 1), gap.From);
        Assert.Equal(12, gap.Months);
    }

    [Fact]
    public void A_job_still_running_extends_to_today_and_closes_the_gap()
    {
        var jobs = new[] { Job(1, "2020-01-01", "2022-01-01"), Job(2, "2022-02-01") };

        Assert.Empty(EmploymentHistoryAnalyzer.FindGaps(jobs, Today));
    }

    [Fact]
    public void A_single_job_can_never_produce_a_gap()
    {
        Assert.Empty(EmploymentHistoryAnalyzer.FindGaps([Job(1, "2020-01-01")], Today));
        Assert.Empty(EmploymentHistoryAnalyzer.FindGaps([], Today));
    }

    // ---------------------------------------------------------------- overlaps

    [Fact]
    public void Jobs_that_share_time_are_reported_as_an_overlap()
    {
        var jobs = new[] { Job(1, "2020-01-01", "2022-06-01"), Job(2, "2022-01-01", "2024-01-01") };

        var overlap = Assert.Single(EmploymentHistoryAnalyzer.FindOverlaps(jobs, Today));

        Assert.Equal(1, overlap.FirstJob);
        Assert.Equal(2, overlap.SecondJob);
    }

    [Fact]
    public void Leaving_one_job_the_month_another_starts_is_not_an_overlap()
    {
        var jobs = new[] { Job(1, "2020-01-01", "2022-01-01"), Job(2, "2022-01-01", "2024-01-01") };

        Assert.Empty(EmploymentHistoryAnalyzer.FindOverlaps(jobs, Today));
    }

    [Fact]
    public void Two_jobs_left_open_overlap_with_each_other()
    {
        var jobs = new[] { Job(1, "2020-01-01"), Job(2, "2021-01-01") };

        Assert.Single(EmploymentHistoryAnalyzer.FindOverlaps(jobs, Today));
    }

    // ---------------------------------------------------------------- still employed

    [Fact]
    public void One_current_job_is_normal_and_not_flagged()
    {
        var jobs = new[] { Job(1, "2020-01-01", "2022-01-01"), Job(2, "2022-01-01") };

        Assert.Empty(EmploymentHistoryAnalyzer.FindMultipleCurrent(jobs));
    }

    [Fact]
    public void More_than_one_current_job_is_flagged_with_every_offender()
    {
        var jobs = new[] { Job(1, "2020-01-01"), Job(2, "2021-01-01"), Job(3, "2019-01-01", "2020-01-01") };

        var flagged = EmploymentHistoryAnalyzer.FindMultipleCurrent(jobs);

        Assert.Equal(new short[] { 1, 2 }, flagged);
    }

    // ---------------------------------------------------------------- reproducibility

    [Fact]
    public void The_analysis_depends_on_the_given_date_not_on_the_calendar()
    {
        // The caller passes today so a submitted form analysed twice gives the same answer.
        var jobs = new[] { Job(1, "2020-01-01", "2021-01-01"), Job(2, "2022-01-01") };

        var atSubmission = EmploymentHistoryAnalyzer.FindGaps(jobs, new DateOnly(2022, 6, 1));
        var muchLater    = EmploymentHistoryAnalyzer.FindGaps(jobs, new DateOnly(2030, 1, 1));

        Assert.Equal(atSubmission.Single().Months, muchLater.Single().Months);
    }
}

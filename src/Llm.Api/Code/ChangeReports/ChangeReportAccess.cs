// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Access;
using Llm.Core.Code;
using Llm.Core.Identity;
using Microsoft.Extensions.Options;

namespace Llm.Api.Code.ChangeReports;

/// <summary>Reviews:* settings.</summary>
public sealed class ReviewOptions
{
    public const string Off = "off";
    public const string Admins = "admins";
    public const string Reviewers = "reviewers";

    /// <summary>Who may run a change report, and read one about other people.</summary>
    public string ChangeReports { get; set; } = Admins;
}

/// <summary>
/// Who may run and read change reports: they say what other people did and how well. Reviews admins alone, unless an admin
/// opened it to everyone who may run reviews (who then read their own runs' only), or turned it off for all.
/// </summary>
public sealed class ChangeReportAccess(AccessService access, IOptionsMonitor<ReviewOptions> options)
{
    public const string RefusedRun = "Change reports are for reviews admins here: they say what other people did. An admin can open them (Settings: Who may run change reports).";
    public const string Away = "Change reports are turned off here.";

    public const string RefusedMetrics = "People's code metrics are for reviews admins. Your own are in Your account.";

    /// <summary>Whether change reports, and the metrics from them, are used here at all.</summary>
    public bool On => Who != ReviewOptions.Off;

    private string Who => options.CurrentValue.ChangeReports;

    /// <summary>Why the person may not run one, or null.</summary>
    public async Task<string?> RunRefusalAsync(AppUser user, CancellationToken ct) =>
        Who == ReviewOptions.Off ? Away
        : await access.MayAsync(user, Who == ReviewOptions.Reviewers ? Core.Access.Permissions.ReviewRun : Core.Access.Permissions.ReviewsAdmin, ct)
            || await access.MayAsync(user, Core.Access.Permissions.ReviewsAdmin, ct) ? null : RefusedRun;

    /// <summary>Why the person may not read a run's report, or null. Asked at each read: who ran it while they might does not keep it after.</summary>
    public async Task<string?> ReadRefusalAsync(AppUser user, CodeReviewRun run, CancellationToken ct) =>
        Who == ReviewOptions.Off ? Away
        : await access.MayAsync(user, Core.Access.Permissions.ReviewsAdmin, ct) ? null
        : Who == ReviewOptions.Reviewers && run.UserId == user.Id && await access.MayAsync(user, Core.Access.Permissions.ReviewRun, ct) ? null : RefusedRun;

    /// <summary>
    /// Why the person may not read other people's metrics, or null. Reviews admins' alone, even where reports are opened: the
    /// metrics name parts of repositories the reader may have no access to.
    /// </summary>
    public async Task<string?> MetricsRefusalAsync(AppUser user, CancellationToken ct) =>
        !On ? Away : await access.MayAsync(user, Core.Access.Permissions.ReviewsAdmin, ct) ? null : RefusedMetrics;
}

// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace TimePlanning.Pn.Infrastructure.Models.Planning;

using System.Collections.Generic;

/// <summary>
/// The site-to-tag edges of the planning board, one row per non-removed
/// AssignedSite. Deliberately date-free and free of per-day work: it exists so a
/// dialog can answer "how many workers does this tag selection cover?" with one
/// cheap call when it opens, instead of re-running the planning query.
/// </summary>
public class SiteTagsModel
{
    /// <summary>The site's SDK MicrotingUid — the same identifier
    /// AssignedSite.SiteId and the planning grid rows carry.</summary>
    public int SiteId { get; set; }

    /// <summary>Ids of the non-removed SDK tags on the site; empty when untagged.</summary>
    public List<int> TagIds { get; set; } = new();

    /// <summary>Resigned workers are hidden by default on the board and excluded
    /// from the all-workers export, so a count must be able to drop them.</summary>
    public bool Resigned { get; set; }
}

// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Identity;
using Llm.Core.IncidentMemory;
using Microsoft.EntityFrameworkCore;

namespace Llm.Core.Data;

public partial class AppDbContext
{
    public DbSet<OpsIncident> OpsIncidents => Set<OpsIncident>();

    /// <summary>OpsIncident memory: incidents, their causes and fixes, and postmortems signed off by a person (Llm.Api/Incidents).</summary>
    private static void IncidentModel(ModelBuilder builder) =>
        builder.Entity<OpsIncident>(e =>
        {
            e.ToTable("ops_incidents");
            e.Property(x => x.Scope).HasMaxLength(20);
            e.Property(x => x.Title).HasMaxLength(OpsIncident.MostTitle);
            e.Property(x => x.Severity).HasMaxLength(8);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.Services).HasMaxLength(OpsIncident.MostServices);
            e.Property(x => x.Source).HasMaxLength(16);
            e.Property(x => x.SourceRef).HasMaxLength(500);
            e.Property(x => x.PostmortemState).HasMaxLength(16);
            e.HasIndex(x => new { x.UserId, x.StartedAt });
            e.HasIndex(x => x.Scope).HasFilter("\"Scope\" = 'company'");
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
}

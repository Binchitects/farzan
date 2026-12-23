// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Chat;
using Llm.Core.Experts;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Core.Data;

public partial class AppDbContext
{
    public DbSet<ExpertOptOut> ExpertOptOuts => Set<ExpertOptOut>();
    public DbSet<ExpertSignal> ExpertSignals => Set<ExpertSignal>();

    /// <summary>The expert finder: who asked not to be found, and the authors documents named (Llm.Api/Experts).</summary>
    private static void ExpertModel(ModelBuilder builder)
    {
        builder.Entity<ExpertOptOut>(e =>
        {
            e.ToTable("expert_opt_outs");
            e.HasKey(x => x.UserId);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ExpertSignal>(e =>
        {
            e.ToTable("expert_signals");
            e.Property(x => x.Person).HasMaxLength(320);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.HasIndex(x => x.DocumentId);
            e.HasIndex(x => x.Person);
            e.HasOne<KnowledgeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

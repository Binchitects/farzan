// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Compliance;
using Microsoft.EntityFrameworkCore;

namespace Llm.Core.Data;

public partial class AppDbContext
{
    public DbSet<Questionnaire> Questionnaires => Set<Questionnaire>();
    public DbSet<QuestionnaireItem> QuestionnaireItems => Set<QuestionnaireItem>();

    /// <summary>The questionnaire workbench: customers' security questionnaires and the answers drafted and approved (Llm.Api/Compliance/Questionnaires).</summary>
    private static void QuestionnaireModel(ModelBuilder builder)
    {
        builder.Entity<Questionnaire>(e =>
        {
            e.ToTable("questionnaires");
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.FileName).HasMaxLength(300);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(256);
            e.HasIndex(x => x.CreatedAt);
        });
        builder.Entity<QuestionnaireItem>(e =>
        {
            e.ToTable("questionnaire_items");
            e.Property(x => x.Sheet).HasMaxLength(200);
            e.Property(x => x.Ref).HasMaxLength(100);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.Covered).HasMaxLength(8);
            e.Property(x => x.AnsweredBy).HasMaxLength(8);
            e.Property(x => x.ApprovedBy).HasMaxLength(256);
            e.HasIndex(x => new { x.QuestionnaireId, x.Sheet, x.Row }).IsUnique();
            e.HasOne<Questionnaire>().WithMany().HasForeignKey(x => x.QuestionnaireId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

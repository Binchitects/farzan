// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Chat;
using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;

namespace Llm.Core.Data;

public partial class AppDbContext
{
    /// <summary>Company knowledge and the chat's files read by their passages (Llm.Api/Knowledge).</summary>
    private static void KnowledgeModel(ModelBuilder builder)
    {
        builder.Entity<KnowledgeSource>(e =>
        {
            e.ToTable("knowledge_sources");
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Location).HasMaxLength(2000);
            e.Property(x => x.Hosts).HasMaxLength(1000);
            e.Property(x => x.Spaces).HasMaxLength(1000);
            e.Property(x => x.Account).HasMaxLength(320);
            e.Property(x => x.Tenant).HasMaxLength(100);
            e.Property(x => x.State).HasMaxLength(20);
            e.Property(x => x.Error).HasMaxLength(2000);
            e.Property(x => x.Mirror).HasMaxLength(2000);
            e.HasIndex(x => x.Name).IsUnique();
        });
        builder.Entity<KnowledgeDocument>(e =>
        {
            e.ToTable("knowledge_documents");
            e.Property(x => x.Key).HasMaxLength(1000);
            e.Property(x => x.Title).HasMaxLength(500);
            e.Property(x => x.Url).HasMaxLength(2000);
            e.Property(x => x.Version).HasMaxLength(200);
            e.Property(x => x.Model).HasMaxLength(200);
            e.Property(x => x.Readers).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.Requires).HasDefaultValueSql("'{}'::text[]");
            e.HasIndex(x => new { x.SourceId, x.Key }).IsUnique();
            e.HasIndex(x => x.AttachmentId);
            e.HasIndex(x => x.Readers).HasMethod("gin");
            // Its title's words, for the full-text search (kept by Postgres; "simple": no stemming, any language).
            e.Property<NpgsqlTsVector>("TitleSearch").HasColumnType("tsvector").HasComputedColumnSql("to_tsvector('simple', \"Title\")", stored: true);
            e.HasIndex("TitleSearch").HasMethod("gin");
            e.HasOne<KnowledgeSource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ChatAttachment>().WithMany().HasForeignKey(x => x.AttachmentId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<KnowledgeChunk>(e =>
        {
            e.ToTable("knowledge_chunks");
            e.Property(x => x.Heading).HasMaxLength(500);
            e.HasIndex(x => x.DocumentId);
            // Its heading's and text's words, for the full-text search (kept by Postgres; "simple": no stemming, any language).
            e.Property<NpgsqlTsVector>("Search").HasColumnType("tsvector")
                .HasComputedColumnSql("to_tsvector('simple', coalesce(\"Heading\", '') || ' ' || \"Text\")", stored: true);
            e.HasIndex("Search").HasMethod("gin");
            e.HasOne<KnowledgeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<KnowledgeQuestion>(e =>
        {
            e.ToTable("knowledge_questions");
            e.Property(x => x.Query).HasMaxLength(500);
            e.HasIndex(x => x.At);
        });
        builder.Entity<KnowledgeHit>(e =>
        {
            e.ToTable("knowledge_hits");
            e.HasKey(x => new { x.DocumentId, x.Day });
            e.HasIndex(x => x.Day);
            e.HasOne<KnowledgeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<KnowledgeAsk>(e =>
        {
            e.ToTable("knowledge_asks");
            e.Property(x => x.Query).HasMaxLength(2000);
            e.Property(x => x.Owner).HasMaxLength(320);
            e.Property(x => x.State).HasMaxLength(20);
            e.HasIndex(x => x.At);
            e.HasOne<KnowledgeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.SetNull);
        });
        builder.Entity<KnowledgeReport>(e =>
        {
            e.ToTable("knowledge_reports");
            e.HasKey(x => x.Day);
        });
        builder.Entity<KnowledgeTrust>(e =>
        {
            e.ToTable("knowledge_trust");
            e.HasKey(x => x.DocumentId);
            e.Property(x => x.Owner).HasMaxLength(320);
            e.Property(x => x.VerifiedBy).HasMaxLength(320);
            e.HasIndex(x => x.ReviewBy);
            e.HasOne<KnowledgeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<KnowledgeLink>(e =>
        {
            e.ToTable("knowledge_links");
            e.HasKey(x => new { x.SrcId, x.DstId, x.Kind });
            e.Property(x => x.Kind).HasMaxLength(20);
            e.HasIndex(x => x.DstId);
            e.HasOne<KnowledgeDocument>().WithMany().HasForeignKey(x => x.SrcId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<KnowledgeDocument>().WithMany().HasForeignKey(x => x.DstId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<KnowledgeReaders>(e =>
        {
            e.ToTable("knowledge_readers");
            e.HasKey(x => new { x.SourceId, x.Key });
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(500);
            e.Property(x => x.People).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.Activity).HasMaxLength(100);
            e.HasIndex(x => x.People).HasMethod("gin");
            e.HasOne<KnowledgeSource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

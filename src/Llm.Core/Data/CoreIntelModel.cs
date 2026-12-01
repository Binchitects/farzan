// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.CoreIntel;
using Microsoft.EntityFrameworkCore;

namespace Llm.Core.Data;

public partial class AppDbContext
{
    public DbSet<CoreIntelSource> CoreIntelSources => Set<CoreIntelSource>();
    public DbSet<Scope> Scopes => Set<Scope>();
    public DbSet<ScopeItem> ScopeItems => Set<ScopeItem>();
    public DbSet<ScopeMember> ScopeMembers => Set<ScopeMember>();

    /// <summary>A new chat in a project with a scope starts locked to it, wherever it is made (the chat, Code Arena, a meeting, a room).</summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await ScopeNewChatsAsync(cancellationToken);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ScopeNewChatsAsync(CancellationToken.None).GetAwaiter().GetResult();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private async Task ScopeNewChatsAsync(CancellationToken ct)
    {
        var chats = ChangeTracker.Entries<Chat.Conversation>()
            .Where(e => e.State == EntityState.Added && e.Entity.ScopeId is null && e.Entity.WorkProjectId is not null).Select(e => e.Entity).ToList();
        if (chats.Count == 0)
        {
            return;
        }
        var projects = chats.Select(c => c.WorkProjectId!.Value).Distinct().ToList();
        var scopes = await Set<Projects.Project>().AsNoTracking().Where(p => projects.Contains(p.Id) && p.ScopeId != null)
            .ToDictionaryAsync(p => p.Id, p => p.ScopeId, ct);
        foreach (var c in chats)
        {
            c.ScopeId = scopes.GetValueOrDefault(c.WorkProjectId!.Value);
        }
    }

    /// <summary>Core Intel's sources (one model of code, documents, data and packs) and the scopes made of them (Llm.Api/CoreIntel).</summary>
    private static void CoreIntelModel(ModelBuilder builder)
    {
        builder.Entity<CoreIntelSource>(e =>
        {
            e.ToTable("core_intel_sources");
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Ref).HasMaxLength(500);
            e.Property(x => x.Name).HasMaxLength(500);
            e.Property(x => x.Detail).HasMaxLength(2000);
            e.HasIndex(x => new { x.Kind, x.Ref }).IsUnique();
        });
        builder.Entity<Scope>(e =>
        {
            e.ToTable("scopes");
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.HasIndex(x => x.Key).IsUnique();
            e.HasOne<Scope>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ScopeItem>(e =>
        {
            e.ToTable("scope_items");
            e.Property(x => x.Refs).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.Paths).HasDefaultValueSql("'{}'::text[]");
            e.HasIndex(x => new { x.ScopeId, x.SourceId }).IsUnique();
            e.HasOne<Scope>().WithMany().HasForeignKey(x => x.ScopeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CoreIntelSource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ScopeMember>(e =>
        {
            e.ToTable("scope_members");
            e.HasKey(x => new { x.ScopeId, x.Kind, x.PrincipalId });
            e.Property(x => x.Kind).HasMaxLength(10);
            e.Property(x => x.Role).HasMaxLength(10);
            e.HasIndex(x => x.PrincipalId);
            e.HasOne<Scope>().WithMany().HasForeignKey(x => x.ScopeId).OnDelete(DeleteBehavior.Cascade);
        });
        // A chat or project locked to a scope that is deleted is locked to none.
        builder.Entity<Chat.Conversation>().HasOne<Scope>().WithMany().HasForeignKey(c => c.ScopeId).OnDelete(DeleteBehavior.SetNull);
        builder.Entity<Projects.Project>().HasOne<Scope>().WithMany().HasForeignKey(p => p.ScopeId).OnDelete(DeleteBehavior.SetNull);
        builder.Entity<Studio.Workflow>().HasOne<Scope>().WithMany().HasForeignKey(w => w.ScopeId).OnDelete(DeleteBehavior.SetNull);
    }
}

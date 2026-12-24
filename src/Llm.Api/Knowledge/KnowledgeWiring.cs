// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Api.Knowledge;

/// <summary>Company knowledge and retrieval: the embedder, the store, the connectors, the sync loop and the file index.</summary>
public static class KnowledgeWiring
{
    public static void AddKnowledge(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<KnowledgeOptions>(config.GetSection("Knowledge"));
        services.AddHttpClient(Embedder.Client, c => c.Timeout = TimeSpan.FromMinutes(2));
        services.AddScoped<Embedder>();
        services.AddHttpClient(Reranker.Client, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<Reranker>();
        services.AddSingleton<VectorSupport>();
        services.AddScoped<KnowledgeStore>();
        services.AddScoped<KnowledgeLinks>();
        services.AddSingleton<IWikiHistory, WikiHistory>();
        services.AddScoped<GitLabConnector>();
        services.AddScoped<IKnowledgeConnector>(sp => sp.GetRequiredService<GitLabConnector>());
        services.AddScoped<IKnowledgeConnector, FolderConnector>();
        services.AddScoped<IKnowledgeConnector, UploadConnector>();
        services.AddScoped<IKnowledgeConnector, GitHubConnector>();
        services.AddScoped<IKnowledgeConnector, JiraConnector>();
        services.AddScoped<IKnowledgeConnector, NotionConnector>();
        services.AddScoped<IKnowledgeConnector, FeedConnector>();
        services.AddScoped<IKnowledgeConnector, WebDavConnector>();
        services.AddScoped<IKnowledgeConnector, S3Connector>();
        services.AddHttpClient(ServiceConnector.Client, c => c.Timeout = TimeSpan.FromMinutes(2));
        services.AddSingleton<DocumentReader>();
        services.AddScoped<IKnowledgeConnector, WebsiteConnector>();
        services.AddHttpClient(ConfluenceConnector.Client, c => c.Timeout = TimeSpan.FromMinutes(1));
        services.AddScoped<IKnowledgeConnector, ConfluenceConnector>();
        services.AddHttpClient(SharePointConnector.Client, c => c.Timeout = TimeSpan.FromMinutes(2));
        services.AddScoped<IKnowledgeConnector, SharePointConnector>();
        services.AddScoped<KnowledgeSyncer>();
        services.AddSingleton<KnowledgeSync>();
        services.AddHostedService(sp => sp.GetRequiredService<KnowledgeSync>());
        services.AddSingleton<FileIndex>();
        services.AddHostedService(sp => sp.GetRequiredService<FileIndex>());
        services.AddSingleton<KnowledgeTrustNightly>();
        services.AddHostedService(sp => sp.GetRequiredService<KnowledgeTrustNightly>());
        services.AddScoped<Retrieval>();
        services.AddScoped<KnowledgeSearch>();
        services.AddScoped<KnowledgeAccess>();
        services.AddScoped<KnowledgeTool>();
    }
}

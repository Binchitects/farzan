// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Models;

namespace Llm.Tests;

/// <summary>The reranker's file is among the default models its service waits for, in the folder the compose service and the chart read.</summary>
public sealed class RerankModelTests
{
    [Fact]
    public void The_rerank_server_is_fetched_into_the_folder_its_service_reads()
    {
        var (_, files) = Assert.Single(MediaModels.Servers, s => s.Server == "rerank");
        var file = Assert.Single(files);
        Assert.Equal(("gpustack/bge-reranker-v2-m3-GGUF", "bge-reranker-v2-m3-Q8_0.gguf", "rerank"), (file.Repo, file.Name, file.Dir));
        // Both the compose service and the chart wait for exactly this path.
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "deploy", "docker-compose.yml")))
        {
            root = Path.GetDirectoryName(root);
        }
        Assert.NotNull(root);
        foreach (var path in new[] { "deploy/docker-compose.yml", "deploy/helm/arena/templates/engines.yaml" })
        {
            Assert.Contains($"/models/{file.Dir}/{file.Name}", File.ReadAllText(Path.Combine(root!, path)), StringComparison.Ordinal);
        }
    }
}

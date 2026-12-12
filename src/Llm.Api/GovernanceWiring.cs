// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Api;

/// <summary>Retention and legal hold, groups' credit, API keys' rate limits, prices and costs, the gateway's guardrail, storage and compliance: their services and endpoints.</summary>
public static class GovernanceWiring
{
    public static void AddGovernance(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<Retention.RetentionOptions>(config.GetSection("Retention"));
        services.AddScoped<Retention.Retention>();
        services.AddScoped<Retention.DataExport>();
        services.AddScoped<Retention.RecordRetention>();
        services.AddHostedService<Retention.RetentionSweep>();
        services.Configure<Gateway.CreditOptions>(config.GetSection("Credit"));
        services.AddSingleton<Gateway.CreditBook>();
        services.AddScoped<Gateway.Credit>();
        services.AddScoped<Gateway.UserLookup>();
        services.AddScoped<Gateway.Billing>();
        services.Configure<Gateway.RateLimitOptions>(config.GetSection("Gateway"));
        services.AddScoped<Gateway.RateLimits>();
        services.AddSingleton<Gateway.ModelCalls>();
        services.Configure<Gateway.PriceOptions>(config.GetSection("Prices"));
        services.Configure<Reports.CostOptions>(config.GetSection("Costs"));
        services.AddScoped<Gateway.PriceBook>();
        services.AddSingleton<Gateway.SpendLog>();
        services.AddSingleton<Gateway.LedgerSql>();
        services.AddScoped<Gateway.CostRecalculation>();
        services.Configure<Compliance.ExportOptions>(config.GetSection("Exports"));
        services.AddScoped<Compliance.ExportMarks>();
        services.AddSingleton<Gateway.CostRecalculationRunner>();
        services.AddHostedService(sp => sp.GetRequiredService<Gateway.CostRecalculationRunner>());
        services.AddScoped<Dashboards.PromptUsage>();
        Storage.StorageEndpoints.AddStorage(services, config);
        Compliance.ComplianceEndpoints.AddCompliance(services, config);
    }

    public static void MapGovernance(this IEndpointRouteBuilder app)
    {
        Retention.RetentionEndpoints.MapRetention(app);
        Dashboards.PromptEndpoints.MapPrompts(app);
        Storage.StorageEndpoints.MapStorage(app);
        Compliance.ComplianceEndpoints.MapCompliance(app);
        Gateway.CostRecalculationEndpoints.MapCostRecalculations(app);
        Compliance.ExportMarkEndpoints.MapExportMarks(app);
    }
}

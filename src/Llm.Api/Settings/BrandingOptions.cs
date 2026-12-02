// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Branding;
namespace Llm.Api.Settings;

/// <summary>Configuration section "Branding": what people see the service called (Settings page, applies at once).</summary>
public sealed class BrandingOptions
{
    public string ProductName { get; set; } = $"{Brand.Product}";
    public string? SignInHeadline { get; set; } = "Your organisation's model, code search and usage, in one place.";
    public string? SupportContact { get; set; }

    /// <summary>Under every answer a model writes, and in every export of one: that it can be wrong.</summary>
    public string AiNotice { get; set; } = DefaultAiNotice;

    public const string DefaultAiNotice = "AI can make mistakes. Double-check answers.";

    /// <summary>The notice as it is said now (never empty).</summary>
    public string Notice => string.IsNullOrWhiteSpace(AiNotice) ? DefaultAiNotice : AiNotice.Trim();

    /// <summary>A model's Markdown as it leaves Arena: the notice at its end.</summary>
    public string WithNotice(string markdown) => $"{markdown.TrimEnd()}\n\n---\n\n*{Notice}*\n";

    /// <summary>Where this version's complete source is: the AGPL (section 13) has every user of it offered the source.</summary>
    public string SourceUrl { get; set; } = "https://github.com/Binchitects/farzan";
}

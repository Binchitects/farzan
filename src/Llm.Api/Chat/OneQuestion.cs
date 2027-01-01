// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using System.Text.Json.Nodes;
using Llm.Api.Endpoints;
using Llm.Api.Models;
using Llm.Core.Identity;
using Microsoft.Extensions.Options;

namespace Llm.Api.Chat;

/// <summary>What the model answered, or why it was not asked (the problem to return).</summary>
/// <param name="Unreached">The model could not be reached, or did not answer in time: worth asking again later (not a refusal).</param>
public sealed record Asked(string? Text, string? Model, IResult? Problem, bool Unreached = false)
{
    /// <summary>What the gateway counted, when it said.</summary>
    public UsageReport? Usage { get; init; }
}

/// <summary>
/// One question to the model as a person, outside a chat (an app's arena.ask, a question to the company's data): their
/// default model (or the model for small steps), their credit, their safeguards (the question's rules before, the
/// answer's after). No thinking: the answer is wanted at once.
/// </summary>
public sealed class OneQuestion(Safeguards.Safeguards safeguards, GatewayChat gateway, ModelPolicy policy, ChatModels models, IOptionsMonitor<ChatOptions> chat)
{
    /// <summary>
    /// The model to ask as the person: "small" for the model for small steps, a model's name when they may use it, else their
    /// default; or why there is none for them (none, or a rule refuses it).
    /// </summary>
    public async Task<(string? Model, IResult? Problem)> ModelAsync(AppUser me, string? choice, CancellationToken ct, bool sees = false)
    {
        var mine = await policy.ForAsync(me, await models.ListAsync(ct), ct);
        var model = choice == "small" && chat.CurrentValue.SmallModel is { Length: > 0 } small && mine.Models.Any(m => m.Name == small) ? small
            : choice is { Length: > 0 } named && mine.Models.Any(m => m.Name == named) ? named
            : mine.Default?.Name;
        if (sees && mine.Models.FirstOrDefault(m => m.Name == model) is not { Vision: true })
        {
            // A picture goes to a model that sees: the one asked for, else one loaded, else any the person may use.
            model = mine.Models.Where(m => m.Vision).OrderByDescending(m => policy.Loaded(m.Name, mine.OnEngine)).FirstOrDefault()?.Name;
            if (model is null)
            {
                return (null, AuthEndpoints.Problem(503, "model", "No chat model you may use sees pictures. An administrator can add one, or a vision projector (mmproj) to one that is here, under Admin → Models."));
            }
        }
        if (model is null)
        {
            return (null, AuthEndpoints.Problem(503, "model", "No model is there for you to ask."));
        }
        return await policy.RefusalAsync(me, model, ct) is { } refused ? (model, AuthEndpoints.Problem(403, "model", refused)) : (model, null);
    }

    /// <summary>
    /// A conversation's next answer as the person (a plugin's models.chat): each of its user turns through the question's rules
    /// (masked as they say, or the whole refused), its answer through the answer's; their model, credit and policy as for a question.
    /// </summary>
    public async Task<Asked> ChatAsync(AppUser me, IReadOnlyList<(string Role, string Content)> turns, string? choice, int maxTokens, double? temperature,
        string tag, ModelSource source, CancellationToken ct, Func<string, Task>? onText = null)
    {
        var (model, problem) = await ModelAsync(me, choice, ct);
        if (problem is not null)
        {
            return new(null, model, problem);
        }
        var messages = new JsonArray();
        foreach (var (role, content) in turns)
        {
            var words = content;
            if (role == "user")
            {
                var verdict = await safeguards.CheckMessageAsync(me, content, 0, false, model, ct);
                if (!verdict.Allowed)
                {
                    return new(null, model, Safeguards.Safeguards.Problem(verdict));
                }
                (words, model) = (verdict.Text ?? content, verdict.Model ?? model);
            }
            messages.Add(new JsonObject { ["role"] = role, ["content"] = words });
        }
        var request = new JsonObject
        {
            ["model"] = model, ["messages"] = messages, ["stream"] = true, ["max_tokens"] = Math.Clamp(maxTokens, 16, 8000), ["user"] = me.Email,
            ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
            ["metadata"] = new JsonObject { ["tags"] = new JsonArray(tag) },
        };
        if (temperature is { } t)
        {
            request["temperature"] = Math.Clamp(t, 0, 2);
        }
        var said = new StringBuilder();
        UsageReport? usage = null;
        // Pieces go out only where no answer rule watches: a rule reads the whole answer, and a sent piece cannot be taken back.
        var live = onText is not null && !await safeguards.WatchesAsync("answer", me, model, ct) ? onText : null;
        var waiting = new StringBuilder();
        var sent = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await foreach (var e in gateway.StreamAsync(request, me.Email!, source, ct))
            {
                if (e is ContentDelta c)
                {
                    said.Append(c.Text);
                    if (live is not null)
                    {
                        // Gathered: a message a token would be most of the traffic.
                        waiting.Append(c.Text);
                        if (waiting.Length >= 200 || sent.ElapsedMilliseconds >= 100)
                        {
                            await live(waiting.ToString());
                            waiting.Clear();
                            sent.Restart();
                        }
                    }
                }
                else if (e is UsageReport u)
                {
                    usage = u;
                }
            }
            if (live is not null && waiting.Length > 0)
            {
                await live(waiting.ToString());
            }
        }
        catch (ChatGatewayException ex)
        {
            return new(null, model, AuthEndpoints.Problem(502, "model", ex.Message), Unreached: true);
        }
        var answer = await safeguards.RunAsync(new Safeguards.RuleRun("answer", said.ToString()) { User = me, Model = model }, ct);
        if (!answer.Blocked && onText is not null && live is null && answer.Text.Length > 0)
        {
            // Watched: the pieces still add up to the answer, as one.
            await onText(answer.Text);
        }
        return answer.Blocked
            ? new(null, model, AuthEndpoints.Problem(answer.Status, "safeguard", answer.Reason ?? "The answer was withheld by a rule."))
            : new(answer.Text, model, null) { Usage = usage };
    }

    /// <param name="question">The person's own words: the safeguards read these.</param>
    /// <param name="choice">"small" for the model for small steps, or a model's name; when the person may use it, else their default.</param>
    /// <param name="source">What the question is for, as the ledger books it (Model use).</param>
    /// <param name="picture">A picture the question is about, as a data URL (a model that sees pictures).</param>
    /// <param name="after">Turns after the question (an earlier answer and what was wrong with it), to ask again.</param>
    public async Task<Asked> AskAsync(AppUser me, string question, string? system, string? choice, int maxTokens, string tag, ModelSource source, CancellationToken ct,
        IReadOnlyList<JsonObject>? after = null, string? picture = null)
    {
        var (model, problem) = await ModelAsync(me, choice, ct, sees: picture is not null);
        if (problem is not null)
        {
            return new(null, model, problem);
        }
        var verdict = await safeguards.CheckMessageAsync(me, question, 0, false, model, ct);
        if (!verdict.Allowed)
        {
            return new(null, model, Safeguards.Safeguards.Problem(verdict));
        }
        var messages = new JsonArray();
        if (system is { Length: > 0 })
        {
            messages.Add(new JsonObject { ["role"] = "system", ["content"] = system });
        }
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = picture is null ? verdict.Text ?? question : new JsonArray(
            new JsonObject { ["type"] = "text", ["text"] = verdict.Text ?? question }, new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = picture } }) });
        foreach (var turn in after ?? [])
        {
            messages.Add(turn.DeepClone());
        }
        var request = new JsonObject
        {
            ["model"] = verdict.Model ?? model, ["messages"] = messages, ["stream"] = true, ["max_tokens"] = Math.Clamp(maxTokens, 16, 8000), ["user"] = me.Email,
            ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
            ["metadata"] = new JsonObject { ["tags"] = new JsonArray(tag) },
        };
        var said = new StringBuilder();
        UsageReport? usage = null;
        try
        {
            await foreach (var e in gateway.StreamAsync(request, me.Email!, source, ct))
            {
                if (e is ContentDelta c)
                {
                    said.Append(c.Text);
                }
                else if (e is UsageReport u)
                {
                    usage = u;
                }
            }
        }
        catch (ChatGatewayException ex)
        {
            return new(null, model, AuthEndpoints.Problem(502, "model", ex.Message), Unreached: true);
        }
        var answer = await safeguards.RunAsync(new Safeguards.RuleRun("answer", said.ToString()) { User = me, Model = model }, ct);
        return answer.Blocked
            ? new(null, model, AuthEndpoints.Problem(answer.Status, "safeguard", answer.Reason ?? "The answer was withheld by a rule."))
            : new(answer.Text, model, null) { Usage = usage };
    }
}

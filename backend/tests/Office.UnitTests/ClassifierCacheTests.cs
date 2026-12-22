using System.Text.Json;
using Anthropic.Models.Messages;
using Office.Application.Costs;
using Office.Application.Responders;
using Office.Infrastructure.Ai;

namespace Office.UnitTests;

/// <summary>
/// 2026-12-22 (the owner: «اه، جهّزه»): the classifier's prompt is cached for an hour instead of five minutes, and the cost report
/// prices a write that lives an hour at twice the input (Anthropic's prompt caching pricing).
/// </summary>
public sealed class ClassifierCacheTests
{
    private static readonly HazemSettings Settings = new(new Dictionary<string, string>());

    [Fact]
    public void The_classifier_s_prompt_is_cached_for_an_hour()
    {
        var block = Assert.Single(AnthropicIntentClassifier.SystemPrompt(Settings));
        Assert.Equal(OpenAiIntentClassifier.PromptFor(Settings), block.Text);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(block));
        var cache = json.RootElement.GetProperty("cache_control");
        Assert.Equal("ephemeral", cache.GetProperty("type").GetString());
        Assert.Equal("1h", cache.GetProperty("ttl").GetString());
    }

    [Fact]
    public void An_hour_s_cache_write_costs_twice_the_input()
    {
        // Opus 5.5 ($4 in, $20 out): 934 uncached at $4, 19,468 written for an hour at $8, 237 out at $20 (the call of 18:25)
        Assert.Equal(0.16422m, AiPrices.Cost("claude-opus-5-5", new TokenUsage(934, 0, 19468, 237, CacheWrite1h: 19468)));
        // part of a write for an hour ($8), the rest for five minutes ($5)
        Assert.Equal(0.0068m, AiPrices.Cost("claude-opus-5-5", new TokenUsage(0, 0, 1000, 0, CacheWrite1h: 600)));
        // Haiku 5.5: $0.10 in, so $0.20 for an hour
        Assert.Equal(0.0002m, AiPrices.Cost("claude-haiku-5-5", new TokenUsage(0, 0, 1000, 0, CacheWrite1h: 1000)));
        // OpenRouter's name, the same price
        Assert.Equal(0.008m, AiPrices.Cost("anthropic/claude-opus-5.5", new TokenUsage(0, 0, 1000, 0, CacheWrite1h: 1000)));
    }

    [Fact]
    public void Without_an_hour_s_part_the_price_is_as_before_and_it_never_exceeds_the_write()
    {
        Assert.Equal(0.005m, AiPrices.Cost("claude-opus-5-5", new TokenUsage(0, 0, 1000, 0)));               // five minutes: $5
        Assert.Equal(0.0008m, AiPrices.Cost("claude-opus-5-5", new TokenUsage(0, 0, 100, 0, CacheWrite1h: 500))); // at most the write
        Assert.Equal(new TokenUsage(4400, 0, 0, 110), new TokenUsage(4400, 0, 0, 110, 0));                    // the old rows are equal
    }

    [Fact]
    public void Anthropic_s_usage_gives_the_hour_s_part_of_the_write()
    {
        var usage = JsonSerializer.Deserialize<Usage>("""
            {"input_tokens":934,"cache_read_input_tokens":0,"cache_creation_input_tokens":19468,
             "cache_creation":{"ephemeral_5m_input_tokens":0,"ephemeral_1h_input_tokens":19468},"output_tokens":237}
            """)!;
        Assert.Equal(new TokenUsage(934, 0, 19468, 237, 19468), AnthropicReplyWriter.ModelTokens(usage));
    }

    [Fact]
    public void A_usage_without_the_split_counts_as_five_minutes_and_does_not_fail()
    {
        var usage = JsonSerializer.Deserialize<Usage>("""
            {"input_tokens":934,"cache_read_input_tokens":0,"cache_creation_input_tokens":19468,"output_tokens":237}
            """)!;
        Assert.Equal(new TokenUsage(934, 0, 19468, 237), AnthropicReplyWriter.ModelTokens(usage));

        var half = JsonSerializer.Deserialize<Usage>("""
            {"input_tokens":1,"cache_read_input_tokens":0,"cache_creation_input_tokens":5,"cache_creation":{},"output_tokens":1}
            """)!;
        Assert.Equal(new TokenUsage(1, 0, 5, 1), AnthropicReplyWriter.ModelTokens(half));
    }
}

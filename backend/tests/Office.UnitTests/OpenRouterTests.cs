using Office.Application.Costs;
using Office.Infrastructure;

namespace Office.UnitTests;

/// <summary>
/// 2026-12-09 (the owner: «انا عايزك تشتغل بClaude O بس»): Claude through OpenRouter. Its model names («anthropic/claude-opus-5.5»)
/// are Claude for the writer and the reviewer and cost Anthropic's prices; the Anthropic path's address is a setting.
/// </summary>
public sealed class OpenRouterTests
{
    [Theory]
    [InlineData("claude-opus-5-5", true)]
    [InlineData("anthropic/claude-opus-5.5", true)]
    [InlineData("anthropic/claude-haiku-5.5", true)]
    [InlineData("openai/gpt-4.1-mini", false)]
    [InlineData("gpt-4.1-mini", false)]
    [InlineData(null, false)]
    public void A_claude_model_by_either_name(string? model, bool claude) => Assert.Equal(claude, AiModels.IsClaude(model));

    [Theory]
    [InlineData("anthropic/claude-opus-5.5", "claude-opus-5-5")]
    [InlineData("anthropic/claude-haiku-5.5", "claude-haiku-5-5")]
    [InlineData("claude-opus-5-5", "claude-opus-5-5")]
    [InlineData("openai/gpt-4.1-mini", "openai/gpt-4.1-mini")]
    public void OpenRouter_s_names_read_as_anthropic_s(string model, string canonical) => Assert.Equal(canonical, AiModels.Canonical(model));

    [Fact]
    public void Claude_through_openrouter_costs_anthropic_s_price()
    {
        var t = new TokenUsage(500, 14000, 0, 190);
        Assert.Equal(AiPrices.Cost("claude-opus-5-5", t), AiPrices.Cost("anthropic/claude-opus-5.5", t));
        Assert.Equal(AiPrices.Cost("claude-haiku-5-5", t), AiPrices.Cost("anthropic/claude-haiku-5.5", t));
        Assert.Null(AiPrices.Cost("openai/gpt-4.1-mini", t));
    }

    [Fact]
    public void The_anthropic_address_is_anthropic_s_unless_set_and_must_be_a_url()
    {
        static HazemOptions Valid() => new()
        {
            ApiToken = new string('a', 40), N8nInternalSendToken = new string('b', 40), N8nInternalSendUrl = "http://n8n:5678/webhook/x",
        };

        Assert.Equal("https://api.anthropic.com", Valid().AnthropicBaseUrl);
        var openRouter = Valid();
        openRouter.AnthropicBaseUrl = "https://openrouter.ai/api";
        Assert.True(new HazemOptionsValidator().Validate(null, openRouter).Succeeded);
        var bad = Valid();
        bad.AnthropicBaseUrl = "openrouter.ai";
        Assert.Contains("ANTHROPIC_BASE_URL", new HazemOptionsValidator().Validate(null, bad).FailureMessage, StringComparison.Ordinal);
    }
}

using Microsoft.Extensions.Options;

namespace Office.Infrastructure;

/// <summary>Settings from the environment (Hazem__*); the two tokens come from .env (T-18).</summary>
public sealed class HazemOptions
{
    public const string Section = "Hazem";
    public const int MinTokenLength = 32;

    /// <summary>What n8n must send in X-Hazem-Token (HAZEM_API_TOKEN).</summary>
    public string ApiToken { get; set; } = "";

    /// <summary>n8n's internal send webhook, e.g. http://n8n:5678/webhook/hazem-internal-send.</summary>
    public string N8nInternalSendUrl { get; set; } = "";

    /// <summary>What the API sends to that webhook in X-Hazem-Token (N8N_INTERNAL_SEND_TOKEN).</summary>
    public string N8nInternalSendToken { get; set; } = "";

    /// <summary>
    /// HAZEM_OPENAI_API_KEY: the .NET key, separate from n8n's transcription key (T-08). May be
    /// empty: classification is then off and Hazem answers every text turn as unclear.
    /// </summary>
    public string OpenAiApiKey { get; set; } = "";

    /// <summary>
    /// OPENAI_MODEL. The default is a documented starting point only: the final model is chosen
    /// by the owner after running classify-eval on the sample set (T-08).
    /// </summary>
    public string OpenAiModel { get; set; } = DefaultOpenAiModel;

    /// <summary>OPENAI_BASE_URL.</summary>
    public string OpenAiBaseUrl { get; set; } = DefaultOpenAiBaseUrl;

    /// <summary>
    /// v1.26: HAZEM_ANTHROPIC_API_KEY, the second classifier's key (hazem.settings ai.provider picks the first one; the other
    /// answers when it fails). Entered by the owner; may be empty.
    /// </summary>
    public string AnthropicApiKey { get; set; } = "";

    /// <summary>ANTHROPIC_MODEL, chosen by the owner after classify-eval --provider anthropic.</summary>
    public string AnthropicModel { get; set; } = DefaultAnthropicModel;

    /// <summary>
    /// ANTHROPIC_BASE_URL (2026-12-09, the owner: «انا عايزك تشتغل بClaude O بس»): where the Anthropic path sends its requests.
    /// Anthropic's own by default; OpenRouter (https://openrouter.ai/api) takes the same Messages requests, schema and cache
    /// included, with its own key in HAZEM_ANTHROPIC_API_KEY and its model names (ANTHROPIC_MODEL=anthropic/claude-opus-5.5).
    /// </summary>
    public string AnthropicBaseUrl { get; set; } = DefaultAnthropicBaseUrl;

    /// <summary>
    /// GOOGLE_SERVICE_ACCOUNT_JSON (TASK 08, P2): the Google Cloud service account's key file, as
    /// base64. Entered by the owner only; may be empty (booking then offers no times).
    /// </summary>
    public string GoogleServiceAccountJson { get; set; } = "";

    /// <summary>
    /// v1.121 (B-04.1): WATHEQ_BASE_URL, Watheq's API for Hazem, e.g. http://host.docker.internal:8081/api/integrations/hazem.
    /// Empty: the case question never runs (Watheq «unavailable»: the office answers as before, B-04).
    /// </summary>
    public string WatheqBaseUrl { get; set; } = "";

    /// <summary>v1.121: WATHEQ_API_KEY, sent in X-Hazem-Key. Entered by the owner only; never logged.</summary>
    public string WatheqApiKey { get; set; } = "";

    public const string DefaultOpenAiModel = "gpt-4.1-mini";
    public const string DefaultOpenAiBaseUrl = "https://api.openai.com/v1";
    public const string DefaultAnthropicModel = "claude-opus-5-5";
    public const string DefaultAnthropicBaseUrl = "https://api.anthropic.com";
}

public sealed class HazemOptionsValidator : IValidateOptions<HazemOptions>
{
    public ValidateOptionsResult Validate(string? name, HazemOptions o)
    {
        var errors = new List<string>();
        if (o.ApiToken.Length < HazemOptions.MinTokenLength)
        {
            errors.Add($"Hazem:ApiToken (HAZEM_API_TOKEN) must be at least {HazemOptions.MinTokenLength} characters.");
        }

        if (o.N8nInternalSendToken.Length < HazemOptions.MinTokenLength)
        {
            errors.Add($"Hazem:N8nInternalSendToken (N8N_INTERNAL_SEND_TOKEN) must be at least {HazemOptions.MinTokenLength} characters.");
        }

        if (o.ApiToken == o.N8nInternalSendToken)
        {
            errors.Add("HAZEM_API_TOKEN and N8N_INTERNAL_SEND_TOKEN must be different.");
        }

        if (!Uri.TryCreate(o.N8nInternalSendUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
        {
            errors.Add("Hazem:N8nInternalSendUrl must be an absolute http(s) URL.");
        }

        if (!Uri.TryCreate(o.OpenAiBaseUrl, UriKind.Absolute, out var ai) || ai.Scheme is not ("http" or "https"))
        {
            errors.Add("Hazem:OpenAiBaseUrl (OPENAI_BASE_URL) must be an absolute http(s) URL.");
        }

        if (!Uri.TryCreate(o.AnthropicBaseUrl, UriKind.Absolute, out var claude) || claude.Scheme is not ("http" or "https"))
        {
            errors.Add("Hazem:AnthropicBaseUrl (ANTHROPIC_BASE_URL) must be an absolute http(s) URL.");
        }

        if (string.IsNullOrWhiteSpace(o.AnthropicModel))
        {
            errors.Add("Hazem:AnthropicModel (ANTHROPIC_MODEL) must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(o.OpenAiModel))
        {
            errors.Add("Hazem:OpenAiModel (OPENAI_MODEL) must not be empty.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

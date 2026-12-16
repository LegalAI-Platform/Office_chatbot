using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Office.Application.Conversations;
using Office.Application.Ports;
using Office.Application.Texts;
using Office.Application.Understanding;
using Office.Infrastructure.Ai;
using Office.Application.Responders;
using Office.Application.UseCases;
using Office.Infrastructure.N8n;
using Office.Infrastructure.Persistence;
using Polly;

namespace Office.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionName = "Office"; // office_api: schema hazem only

    public static IServiceCollection AddOfficeInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString(ConnectionName)
            ?? throw new InvalidOperationException($"ConnectionStrings:{ConnectionName} is missing.");

        services.AddDbContext<HazemDbContext>(o => o
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention());

        services.AddOptions<HazemOptions>().Bind(config.GetSection(HazemOptions.Section)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<HazemOptions>, HazemOptionsValidator>();

        services.AddHttpClient<IWhatsAppGateway, N8nWhatsAppGateway>(N8nWhatsAppGateway.HttpClientName, c =>
            {
                c.Timeout = Timeout.InfiniteTimeSpan; // the resilience pipeline owns timeouts
            })
            .RemoveAllLoggers() // request headers carry the token
            .AddResilienceHandler("n8n", b =>
            {
                b.AddTimeout(TimeSpan.FromSeconds(100));
                // Retrying is safe: n8n never sends the same idempotency key twice.
                b.AddRetry(new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = 2,
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                    Delay = TimeSpan.FromSeconds(1),
                    ShouldHandle = args => ValueTask.FromResult(
                        args.Outcome.Exception is HttpRequestException or TimeoutException
                            or Polly.Timeout.TimeoutRejectedException
                        || args.Outcome.Result?.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                            or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
                            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout),
                });
                b.AddTimeout(TimeSpan.FromSeconds(30));
            });

        services.AddScoped<ITurnStore, TurnStore>();
        services.AddScoped<ISettingsReader, SettingsReader>();
        services.AddScoped<ISendResultStore, SendResultStore>();
        // T-08: the classifier. One call within 15 s and one retry are handled inside it; the
        // client has no loggers because the Authorization header carries the key.
        services.AddHttpClient<OpenAiIntentClassifier>(OpenAiIntentClassifier.HttpClientName,
                c => c.Timeout = Timeout.InfiniteTimeSpan)
            .RemoveAllLoggers();
        // v1.26: Anthropic beside it (one client, its connections reused); ai.provider picks who answers first.
        services.AddSingleton<AnthropicIntentClassifier>();
        services.AddTransient<IIntentClassifier>(sp => new RoutingIntentClassifier(
            sp.GetRequiredService<OpenAiIntentClassifier>(), sp.GetRequiredService<AnthropicIntentClassifier>()));
        // v1.41 (TASK 17): the writer of the everyday replies, the same providers and keys, and the conversation it sees.
        services.AddSingleton<AnthropicReplyWriter>();
        services.AddTransient<OpenAiReplyWriter>();
        services.AddTransient<Application.Writing.IReplyWriter>(sp => new RoutingReplyWriter(
            sp.GetRequiredService<OpenAiReplyWriter>(), sp.GetRequiredService<AnthropicReplyWriter>()));
        services.AddScoped<Application.Writing.IConversationHistory, ConversationHistory>();
        services.AddSingleton<Application.Writing.IReplyReviewer, AnthropicReplyReviewer>(); // v1.53 (B-34): the free answer's meaning

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IConversationStore, ConversationStore>();
        services.AddScoped<IApprovedTexts, ApprovedTextStore>();
        services.AddScoped<IClientLists, ClientListStore>();
        services.AddScoped<StaffEvents>();
        services.AddScoped<Lists.ListImporter>();
        services.AddScoped<Lists.TaskMaintenance>();
        services.AddScoped<ITurnResponder, HazemResponder>();
        services.AddScoped<ITurnResponder, EchoResponder>();
        services.AddScoped<IResponderSelector, ResponderSelector>();
        services.AddScoped<HandleTurn>();
        services.AddScoped<RecordSendResults>();
        services.AddScoped<SendOutbound>();

        // TASK 07a: the panel's accounts (RBAC, T-23) and tasks.
        services.AddSingleton<Application.Panel.IPanelSecrets, Panel.PanelSecrets>();
        services.AddScoped<Application.Panel.IPanelUserStore, Panel.PanelUserStore>();
        services.AddScoped<Application.Panel.IPanelTaskStore, Panel.PanelTaskStore>();
        services.AddScoped<Application.Panel.PanelAccounts>();
        services.AddScoped<Application.Panel.PanelAvatars>();
        services.AddScoped<Application.Panel.PanelTasks>();
        // v1.110: the search bar's one search (the clients, their appointments, the tasks)
        services.AddScoped<Application.Panel.IPanelSearchStore, Panel.PanelSearchStore>();
        services.AddScoped<Application.Panel.PanelSearch>();
        // v1.110: «المستندات», every file a client sent (hazem.client_documents)
        services.AddScoped<Application.Panel.IPanelDocumentStore, Panel.PanelDocumentStore>();
        services.AddScoped<Application.Panel.PanelDocuments>();
        // v1.9: sign-up, e-mail codes (the owner's SMTP) and the authenticator app.
        services.AddSingleton<Application.Panel.IPanelCrypto, Panel.PanelCrypto>();
        services.AddSingleton<Application.Panel.IPanelMailer, Panel.SmtpPanelMailer>();
        services.AddScoped<Application.Panel.IPanelCodeStore, Panel.PanelCodeStore>();
        services.AddScoped<Application.Panel.PanelSignup>();
        services.AddScoped<Application.Panel.PanelTwoFactor>();

        // TASK 07c: the client's files, read-only (S3_API_*), and the office's alerts (the worker is added by the api).
        services.AddSingleton<Application.Panel.IClientFiles, Panel.S3ClientFiles>();
        services.AddScoped<Application.Panel.IPanelAlertStore, Panel.PanelAlertStore>();
        services.AddScoped<Application.Panel.PanelAlerts>();
        services.AddSingleton<Application.Panel.AlertSignal>(); // v1.104: wakes the bell's live stream
        services.AddSingleton<Application.Panel.DataSignal>(); // v1.106: wakes the same stream when the home's data changed
        services.AddMetrics(); // v1.107: IMeterFactory (the host adds it too; the CLI's host may not)
        services.AddSingleton<Monitoring.AlertMetrics>(); // v1.107: the alerts' rounds and e-mails, for the monitoring
        services.AddScoped<Panel.PanelTools>();
        services.AddScoped<Panel.PanelTesting>();
        services.AddScoped<Panel.PanelPrices>(); // TASK 06

        // TASK 07b (T-24): Chatwoot, through its API inbox and platform API. Off without its tokens.
        services.AddOptions<Chatwoot.ChatwootOptions>().Bind(config.GetSection(Chatwoot.ChatwootOptions.Section));
        services.AddHttpClient<Application.Chatwoot.IChatwootApi, Chatwoot.ChatwootApi>(Chatwoot.ChatwootApi.HttpClientName,
                c => c.Timeout = TimeSpan.FromSeconds(20))
            .RemoveAllLoggers(); // request headers carry the tokens
        services.AddScoped<Application.Chatwoot.IChatwootStore, Chatwoot.ChatwootStore>();
        // v1.117: a picture's line in Chatwoot links to the client's files in the panel («المستندات»)
        services.AddSingleton(new Application.Chatwoot.PanelLinks(config["Panel:PublicUrl"]));
        services.AddScoped<Application.Chatwoot.ChatwootMirror>();
        services.AddScoped<Application.Chatwoot.ChatwootEvents>();
        services.AddScoped<Application.Chatwoot.ChatwootAccounts>();
        // v1.119 (TASK 22): «📩 ابعت رسالة متابعة» and the WhatsApp-window labels
        services.AddScoped<Application.Chatwoot.IFollowUpStore, Chatwoot.FollowUpStore>();
        services.AddScoped<Application.Chatwoot.FollowUps>();

        // TASK 08 (DECISIONS v1.12): the booking. The hours from the panel, the busy times from the
        // lawyer's Google Calendar (a service account; no loggers: the requests carry its token).
        services.AddScoped<Booking.BookingStore>();
        services.AddScoped<Application.Booking.IBookingStore>(sp => sp.GetRequiredService<Booking.BookingStore>());
        services.AddHttpClient<Booking.GoogleCalendar>(Booking.GoogleCalendar.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
            .RemoveAllLoggers();
        services.AddScoped<Application.Booking.IBusyCalendar>(sp => sp.GetRequiredService<Booking.GoogleCalendar>());
        services.AddScoped<Application.Booking.BookingDesk>();
        services.AddScoped<Booking.CalendarSync>();
        services.AddScoped<Booking.NoticeSender>();
        services.AddScoped<Booking.BookingNotices>();
        services.AddScoped<Booking.ReminderNotices>(); // TASK 12
        services.AddScoped<Booking.UrgentNotices>(); // v1.33 (B-09): the lawyer's alert, the escalation and «هكلمه»
        services.AddScoped<Application.Booking.IUrgentCalls>(sp => sp.GetRequiredService<Booking.UrgentNotices>());
        services.AddScoped<Booking.PanelBooking>();
        services.AddScoped<Booking.PanelPayments>();

        // TASK 10 (DECISIONS v1.14): the written services, from the request to the delivered file.
        services.AddScoped<Application.Services.IServiceStore, Services.ServiceStore>();
        services.AddScoped<Application.Services.ServiceDesk>();
        services.AddSingleton<Services.IDeliverables, Services.S3Deliverables>();
        services.AddScoped<Services.ServiceNotices>();
        services.AddScoped<Services.PanelServices>();
        services.AddScoped<Application.Urf.IUrfStore, Urf.UrfStore>(); // TASK 11
        services.AddScoped<Application.Urf.UrfDesk>();
        services.AddScoped<Urf.UrfNotices>();
        services.AddScoped<Urf.PanelUrf>();

        // v1.121 (B-04.1): «قضيتي وصلت لإيه» from Watheq. The client has no loggers: X-Hazem-Key and the token are in its headers.
        services.AddHttpClient<Application.CaseStatus.IWatheqClient, CaseStatus.WatheqClient>(CaseStatus.WatheqClient.HttpClientName,
                c => c.Timeout = TimeSpan.FromSeconds(8))
            .RemoveAllLoggers();
        services.AddScoped<Application.CaseStatus.ICaseSessionStore, CaseStatus.CaseSessionStore>();
        services.AddSingleton<Application.CaseStatus.IDecisionSimplifier, AnthropicDecisionSimplifier>();
        services.AddSingleton<Application.CaseStatus.ICaseWriter, AnthropicCaseWriter>(); // v1.122: hazem.case_status_writer
        services.AddScoped<Application.CaseStatus.CaseStatusDesk>();

        // v1.31 (B-01.7, B-26): the returning client's new request and the service rating.
        services.AddScoped<Ratings.RatingStore>();
        services.AddScoped<Application.Ratings.IRatingStore>(sp => sp.GetRequiredService<Ratings.RatingStore>());
        services.AddScoped<IIntakeHistory>(sp => sp.GetRequiredService<Ratings.RatingStore>());
        services.AddScoped<Ratings.RatingNotices>();

        return services;
    }
}

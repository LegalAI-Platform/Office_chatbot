using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Office.Application.Chatwoot;
using Office.Application.Panel;

namespace Office.Api.Panel;

/// <summary>
/// /api/panel (docs/panel-api.md): what the React panel calls through nginx. Every endpoint names
/// its permission (RBAC, T-23); a test walks all of them. JSON is snake_case like the rest of the API.
/// </summary>
public static class PanelEndpoints
{
    /// <summary>v1.104: how long the bell's stream stays open, and how often it says it is still there.</summary>
    private static readonly TimeSpan StreamFor = TimeSpan.FromMinutes(5), StreamPing = TimeSpan.FromSeconds(25);

    public static void MapPanelApi(this IEndpointRouteBuilder app)
    {
        var panel = app.MapGroup("/api/panel")
            .AddEndpointFilter<NoStoreFilter>()
            .AddEndpointFilter<AntiforgeryFilter>();

        // ---------- anonymous: the antiforgery token and sign-in ----------
        panel.MapGet("/auth/csrf", (HttpContext ctx, IAntiforgery antiforgery) =>
            Results.Ok(new { token = antiforgery.GetAndStoreTokens(ctx).RequestToken }))
            .AllowAnonymous();

        panel.MapPost("/auth/login", async (LoginRequest? body, HttpContext ctx, PanelAccounts accounts, IDataProtectionProvider dp, TimeProvider clock, CancellationToken ct) =>
        {
            var r = await accounts.SignInAsync(body?.Username, body?.Password, ct);
            if (r.Outcome != PanelOutcome.Ok)
            {
                // Only the right password learns that a registered account still waits (v1.9).
                return r.Error is PanelAccounts.EmailNotVerified or PanelAccounts.PendingApproval
                    ? Results.Json(new { error = r.Error, email = r.Error == PanelAccounts.EmailNotVerified ? r.Value?.Email : null },
                        statusCode: StatusCodes.Status403Forbidden)
                    : Results.Json(new { error = PanelAccounts.InvalidCredentials }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var user = r.Value!;
            if (user.TotpEnabled)
            {
                // No session yet: a five-minute ticket for the second step, tied to this password (the stamp).
                var until = (clock.GetUtcNow() + PanelAuth.SecondStepFor).ToUnixTimeSeconds();
                var ticket = SecondStepTicket(dp).Protect($"{user.Id:N}|{user.SecurityStamp}|{until}");
                return Results.Ok(new { two_factor = true, ticket });
            }

            await PanelAuth.SignInAsync(ctx, user);
            return Results.Ok(Me(user, ctx));
        })
        .AllowAnonymous()
        .RequireRateLimiting(PanelAuth.LoginLimiter);

        panel.MapPost("/auth/login/2fa", async (SecondStepRequest? body, HttpContext ctx, PanelTwoFactor twoFactor, IDataProtectionProvider dp, TimeProvider clock, CancellationToken ct) =>
        {
            var parts = Unticket(dp, body?.Ticket)?.Split('|');
            if (parts is not [var id, var stamp, var until] || !Guid.TryParseExact(id, "N", out var userId)
                || !long.TryParse(until, out var untilSeconds) || clock.GetUtcNow().ToUnixTimeSeconds() > untilSeconds)
            {
                return Results.Json(new { error = "expired_ticket" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var r = await twoFactor.SecondStepAsync(userId, stamp, body?.Code, ct);
            if (r.Outcome != PanelOutcome.Ok)
            {
                return Results.Json(new { error = PanelSignup.InvalidCode }, statusCode: StatusCodes.Status401Unauthorized);
            }

            await PanelAuth.SignInAsync(ctx, r.Value!);
            return Results.Ok(Me(r.Value!, ctx));
        })
        .AllowAnonymous()
        .RequireRateLimiting(PanelAuth.LoginLimiter);

        // ---------- anonymous: sign-up and a forgotten password (v1.9); codes by e-mail ----------
        var open = panel.MapGroup("/auth").AllowAnonymous().RequireRateLimiting(PanelAuth.LoginLimiter);

        open.MapGet("/signup", (PanelSignup signup) => Results.Ok(new { available = signup.Ready }));

        open.MapPost("/register", async (RegisterRequest? body, PanelSignup signup, CancellationToken ct) =>
        {
            var r = await signup.RegisterAsync(new PanelSignup.Registration(body?.Username, body?.DisplayName, body?.Email, body?.Password), ct);
            return r.Outcome == PanelOutcome.Ok ? Results.Accepted(value: new { mail_sent = r.Value }) : Refused(r);
        });

        open.MapPost("/register/resend", async (EmailRequest? body, PanelSignup signup, CancellationToken ct) =>
        {
            var r = await signup.ResendAsync(body?.Email, ct);
            return r.Outcome == PanelOutcome.Ok ? Results.Accepted() : Refused(r);
        });

        open.MapPost("/register/verify", async (CodeRequest? body, PanelSignup signup, CancellationToken ct) =>
        {
            var r = await signup.VerifyEmailAsync(body?.Email, body?.Code, ct);
            return r.Outcome == PanelOutcome.Ok ? Results.NoContent() : Refused(r);
        });

        open.MapPost("/forgot", async (ForgotRequest? body, PanelSignup signup, CancellationToken ct) =>
        {
            var r = await signup.ForgotAsync(body?.Login, ct);
            return r.Outcome == PanelOutcome.Ok ? Results.Accepted() : Refused(r);
        });

        open.MapPost("/reset", async (ResetRequest? body, PanelSignup signup, CancellationToken ct) =>
        {
            var r = await signup.ResetAsync(body?.Login, body?.Code, body?.NewPassword, ct);
            return r.Outcome == PanelOutcome.Ok ? Results.NoContent() : Refused(r);
        });

        // ---------- the signed-in account ----------
        var self = panel.MapGroup("/auth").RequireAuthorization(PanelAuth.Policy(Permissions.AccountSelf));

        self.MapGet("/me", (HttpContext ctx) => Results.Ok(Me(ctx.CurrentUser(), ctx)));

        self.MapPost("/logout", async (HttpContext ctx, PanelAccounts accounts, CancellationToken ct) =>
        {
            await accounts.AuditAsync(ctx.CurrentUser().Id, "logout", ct);
            await ctx.SignOutAsync(PanelAuth.Scheme);
            return Results.NoContent();
        });

        self.MapPost("/change-password", async (ChangePasswordRequest? body, HttpContext ctx, PanelAccounts accounts, CancellationToken ct) =>
        {
            var r = await accounts.ChangePasswordAsync(ctx.CurrentUser().Id, body?.CurrentPassword, body?.NewPassword, ct);
            if (r.Outcome != PanelOutcome.Ok)
            {
                return Refused(r);
            }

            // Every other session ends (new stamp); this one continues with a fresh cookie.
            await PanelAuth.SignInAsync(ctx, r.Value!);
            return Results.NoContent();
        }).RequireRateLimiting(PanelAuth.SensitiveLimiter);

        // ---------- everything else: not until a temporary password is changed ----------
        var work = panel.MapGroup("").AddEndpointFilter<MustChangePasswordFilter>().AddEndpointFilter<TwoFactorRequiredFilter>();

        // ---------- the authenticator app (v1.9), from «حسابي» ----------
        // Outside «work»: a manager who must turn it on can still reach it (after a temporary password).
        var twoFa = panel.MapGroup("/auth/2fa").AddEndpointFilter<MustChangePasswordFilter>()
            .RequireAuthorization(PanelAuth.Policy(Permissions.AccountSelf));

        twoFa.MapGet("", async (HttpContext ctx, PanelTwoFactor tf, IPanelCrypto crypto, CancellationToken ct) =>
        {
            var s = await tf.StatusAsync(ctx.CurrentUser(), ct);
            return Results.Ok(new { enabled = s.Enabled, recovery_codes_left = s.RecoveryCodesLeft, available = crypto.Configured });
        });

        twoFa.MapPost("/setup", async (HttpContext ctx, PanelTwoFactor tf, CancellationToken ct) =>
        {
            var r = await tf.SetupAsync(ctx.CurrentUser().Id, ct);
            return r.Outcome == PanelOutcome.Ok ? Results.Ok(new { secret = r.Value!.Secret, uri = r.Value.Uri }) : Refused(r);
        });

        twoFa.MapPost("/enable", async (OneCodeRequest? body, HttpContext ctx, PanelTwoFactor tf, PanelAccounts accounts, CancellationToken ct) =>
        {
            var r = await tf.EnableAsync(ctx.CurrentUser().Id, body?.Code, ct);
            if (r.Outcome != PanelOutcome.Ok)
            {
                return Refused(r);
            }

            // Every other session ended (new stamp); this one continues with a fresh cookie.
            await PanelAuth.SignInAsync(ctx, (await accounts.FindAsync(ctx.CurrentUser().Id, ct))!);
            return Results.Ok(new { recovery_codes = r.Value });
        }).RequireRateLimiting(PanelAuth.SensitiveLimiter);

        twoFa.MapPost("/disable", async (DisableTwoFactorRequest? body, HttpContext ctx, PanelTwoFactor tf, PanelAccounts accounts, CancellationToken ct) =>
        {
            var r = await tf.DisableAsync(ctx.CurrentUser().Id, body?.Password, body?.Code, ct);
            if (r.Outcome != PanelOutcome.Ok)
            {
                return Refused(r);
            }

            await PanelAuth.SignInAsync(ctx, (await accounts.FindAsync(ctx.CurrentUser().Id, ct))!);
            return Results.NoContent();
        }).RequireRateLimiting(PanelAuth.SensitiveLimiter);

        twoFa.MapPost("/recovery-codes", async (OneCodeRequest? body, HttpContext ctx, PanelTwoFactor tf, CancellationToken ct) =>
        {
            var r = await tf.RenewRecoveryCodesAsync(ctx.CurrentUser().Id, body?.Code, ct);
            return r.Outcome == PanelOutcome.Ok ? Results.Ok(new { recovery_codes = r.Value }) : Refused(r);
        }).RequireRateLimiting(PanelAuth.SensitiveLimiter);

        // ---------- the account's photo, from «حسابي» (migration 0040) ----------
        // The body is the image itself with its Content-Type (the panel sends a 256×256 JPEG).
        var account = work.MapGroup("/account").RequireAuthorization(PanelAuth.Policy(Permissions.AccountSelf));

        account.MapPut("/avatar", async (HttpContext ctx, PanelAvatars avatars, CancellationToken ct) =>
        {
            if (ctx.Request.ContentLength > PanelAvatars.MaxBytes)
            {
                return Results.BadRequest(new { error = PanelAvatars.TooLarge });
            }

            var r = await avatars.SetAsync(ctx.CurrentUser().Id, ctx.Request.ContentType, await ReadUpTo(ctx.Request.Body, PanelAvatars.MaxBytes + 1, ct), ct);
            return r.Outcome == PanelOutcome.Ok ? Results.Ok(new { avatar_at = r.Value }) : Refused(r);
        });

        account.MapDelete("/avatar", async (HttpContext ctx, PanelAvatars avatars, CancellationToken ct) =>
        {
            await avatars.RemoveAsync(ctx.CurrentUser().Id, ct);
            return Results.NoContent();
        });

        // v1.102 (migration 0075): the account skipped or finished the panel's tour; /auth/me says tour_seen from now on.
        account.MapPost("/tour-seen", async (HttpContext ctx, PanelAccounts accounts, CancellationToken ct) =>
        {
            await accounts.MarkTourSeenAsync(ctx.CurrentUser().Id, ct);
            return Results.NoContent();
        });

        // Anyone signed in sees anyone's photo (the lists show them). The address carries ?v=<avatar_at>,
        // so a day in the browser's own cache never shows an old photo.
        work.MapGet("/users/{id:guid}/avatar", async (Guid id, HttpContext ctx, PanelAvatars avatars, CancellationToken ct) =>
        {
            if (await avatars.FindAsync(id, ct) is not { } avatar)
            {
                return Results.NotFound(new { error = "not_found" });
            }

            ctx.Response.Headers.CacheControl = "private, max-age=86400";
            ctx.Response.Headers.Remove("Pragma");
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(avatar.Bytes, avatar.Type);
        }).RequireAuthorization(PanelAuth.Policy(Permissions.AccountSelf));

        var tasks = work.MapGroup("/tasks");
        tasks.MapGet("", async (string? scope, string? state, int? page, string? q, HttpContext ctx, PanelTasks use, CancellationToken ct) =>
        {
            if (!Enum.TryParse<TaskScope>(scope ?? "mine", true, out var sc) || !Enum.TryParse<TaskStateFilter>(state ?? "active", true, out var st))
            {
                return Results.BadRequest(new { error = "invalid_filter" });
            }

            var r = await use.ListAsync(ctx.CurrentUser().AsViewer(), new TaskQuery(sc, st, Math.Clamp(page ?? 1, 1, 10_000), Search: q is { Length: > 0 and <= 60 } ? q : null), ct);
            return r.Outcome == PanelOutcome.Ok ? Results.Ok(TaskPageDto.From(r.Value!)) : Refused(r);
        }).RequireAuthorization(PanelAuth.Policy(Permissions.TasksViewOwn));

        tasks.MapGet("/{id:guid}", async (Guid id, HttpContext ctx, PanelTasks use, CancellationToken ct) =>
            Answer(await use.GetAsync(ctx.CurrentUser().AsViewer(), id, ct)))
            .RequireAuthorization(PanelAuth.Policy(Permissions.TasksViewOwn));

        foreach (var action in new[] { PanelTasks.ActionStart, PanelTasks.ActionDone, PanelTasks.ActionCancel })
        {
            tasks.MapPost($"/{{id:guid}}/{action}", async (Guid id, HttpContext ctx, PanelTasks use, CancellationToken ct) =>
                Answer(await use.ActAsync(ctx.CurrentUser().AsViewer(), id, action, ct)))
                .RequireAuthorization(PanelAuth.Policy(Permissions.TasksUpdate));
        }

        // TASK 07c: a file the client sent, for whoever may see the task. Shown in the browser only
        // when it is a picture, a sound, a video or a PDF; anything else downloads. Never cached.
        tasks.MapGet("/{id:guid}/files/{index:int}", async (Guid id, int index, HttpContext ctx, PanelTasks use, IClientFiles files,
            CancellationToken ct) =>
        {
            if (!files.Configured)
            {
                return Results.Json(new { error = "not_configured" }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var r = await use.FileAsync(ctx.CurrentUser().AsViewer(), id, index, ct);
            if (r.Outcome != PanelOutcome.Ok || await files.OpenAsync(r.Value!, ct) is not { } file)
            {
                return Results.NotFound(new { error = "not_found" });
            }

            return await Serve(ctx, file, index, ct);
        }).RequireAuthorization(PanelAuth.Policy(Permissions.TasksViewOwn));

        tasks.MapPost("/{id:guid}/assign", async (Guid id, AssignRequest? body, HttpContext ctx, PanelTasks use, CancellationToken ct) =>
            Answer(await use.AssignAsync(ctx.CurrentUser().AsViewer(), id, body?.StaffId, ct)))
            .RequireAuthorization(PanelAuth.Policy(Permissions.TasksAssign));

        // The home screen: counts, the last 7 days, the latest tasks and the ones that need doing first.
        work.MapGet("/dashboard", async (HttpContext ctx, PanelTasks use, CancellationToken ct) =>
            Results.Ok(DashboardDto.From(await use.DashboardAsync(ctx.CurrentUser().AsViewer(), ct))))
            .RequireAuthorization(PanelAuth.Policy(Permissions.TasksViewOwn));

        // v1.110 (the owner: «اعمل بحث شامل»): the search bar's one search: the clients, their appointments, the tasks. The term
        // goes in the body, never in the address: a number typed there would stay in the browser's history and the edge's log.
        work.MapPost("/search", async (SearchBody? body, HttpContext ctx, PanelSearch use, CancellationToken ct) =>
            Results.Ok(await use.SearchAsync(ctx.CurrentUser().AsViewer(), body?.Q, ct)))
            .RequireAuthorization(PanelAuth.Policy(Permissions.TasksViewOwn));

        // v1.110 (the owner: «…/documents شوف دي عاوز تعملها»): «المستندات», every file a client sent, by client. The search
        // goes in the body, as the search bar's; a file opens like a task's (never cached, shown only when it is safe), recorded.
        work.MapPost("/documents", async (DocumentsBody? body, HttpContext ctx, PanelDocuments use, CancellationToken ct) =>
            Results.Ok(await use.ListAsync(ctx.CurrentUser().AsViewer(),
                new DocumentQuery(body?.Q, body?.Kind, body?.Source, body?.Page ?? 1, body?.Client), ct)))
            .RequireAuthorization(PanelAuth.Policy(Permissions.TasksViewOwn));
        work.MapGet("/documents/{source}/{id:guid}/{index:int}", async (string source, Guid id, int index, HttpContext ctx, PanelDocuments use,
            IClientFiles files, CancellationToken ct) =>
        {
            if (!files.Configured)
            {
                return Results.Json(new { error = "not_configured" }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var viewer = ctx.CurrentUser().AsViewer();
            if (await use.FileAsync(viewer, source, id, index, ct) is not { } found || await files.OpenAsync(found, ct) is not { } file)
            {
                return Results.NotFound(new { error = "not_found" });
            }

            await use.RecordOpenedAsync(viewer, source, id, ct);
            return await Serve(ctx, file, index, ct);
        }).RequireAuthorization(PanelAuth.Policy(Permissions.TasksViewOwn));

        // TASK 07c: the bell. Only what the person may see (their tasks and the unassigned, or all).
        work.MapGet("/alerts", async (HttpContext ctx, PanelAlerts alerts, CancellationToken ct) =>
        {
            var (items, unread, unreadSystem) = await alerts.ListAsync(ctx.CurrentUser().AsViewer(), ct);
            return Results.Ok(new
            {
                unread,
                unreadSystem, // v1.104: the bell counts the clients' requests, and shows the system's problems below them
                items = items.Select(a => new AlertDto(a.Id, a.Kind, a.TaskId, a.TaskType, a.ClientName, a.DueAt, a.CreatedAt, a.Read, a.SystemWhat,
                    a.PhoneLast3, a.MatterType, a.StaffName, a.ReceiptFor, a.Amount, a.Messages)),
            });
        }).RequireAuthorization(PanelAuth.Policy(Permissions.TasksViewOwn));

        // v1.104: the bell's live stream (the owner: «ريل تايم»). It says only that something changed; each panel then asks
        // again, which keeps who sees what:
        // - `event: alerts`: an alert was made or read (the page asks /alerts);
        // - `event: data` (v1.106): the areas of the office's data that changed, by name (`data: tasks,payments`), never a
        //   row; the pages on the screen that show them ask again.
        // - A comment every 25 s keeps nginx and Cloudflare from closing it.
        // - It ends after 5 minutes, so the browser comes back through the session check, and at once when the API stops.
        // - nginx (the panel's and the edge's) does not buffer it.
        work.MapGet("/alerts/stream", async (HttpContext ctx, AlertSignal alertSignal, DataSignal dataSignal, IHostApplicationLifetime life,
            CancellationToken ct) =>
        {
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, life.ApplicationStopping);
            var stop = both.Token;
            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-store, no-transform";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
            var until = DateTimeOffset.UtcNow + StreamFor;
            var (seenAlerts, seenData) = (alertSignal.Version, dataSignal.Version);
            try
            {
                await ctx.Response.WriteAsync("retry: 5000\n\n", stop);
                await ctx.Response.Body.FlushAsync(stop);
                while (DateTimeOffset.UtcNow < until)
                {
                    // the next pulses first, then the versions: a pulse in between is never missed
                    var (nextAlerts, nextData) = (alertSignal.Next, dataSignal.Next);
                    if (alertSignal.Version == seenAlerts && dataSignal.Version == seenData)
                    {
                        using var tick = CancellationTokenSource.CreateLinkedTokenSource(stop);
                        await Task.WhenAny(nextAlerts, nextData, Task.Delay(StreamPing, tick.Token));
                        await tick.CancelAsync();
                        stop.ThrowIfCancellationRequested();
                    }

                    var (alerts, data) = (alertSignal.Version, dataSignal.Version);
                    IReadOnlyList<string> areas = data != seenData ? dataSignal.ChangedSince(seenData) : [];
                    var said = (alerts != seenAlerts ? "event: alerts\ndata: new\n\n" : "")
                        + (areas.Count > 0 ? $"event: data\ndata: {string.Join(',', areas)}\n\n" : "");
                    (seenAlerts, seenData) = (alerts, data);
                    await ctx.Response.WriteAsync(said.Length > 0 ? said : ": ping\n\n", stop);
                    await ctx.Response.Body.FlushAsync(stop);
                }
            }
            catch (OperationCanceledException)
            {
                // the browser went away, or the API is stopping
            }
            catch (IOException)
            {
                // the connection broke
            }
        }).RequireAuthorization(PanelAuth.Policy(Permissions.TasksViewOwn));

        work.MapPost("/alerts/read", async (AlertsReadRequest? body, HttpContext ctx, PanelAlerts alerts, CancellationToken ct) =>
        {
            if (body?.Ids is { Count: > 100 })
            {
                return Results.BadRequest(new { error = "invalid" });
            }

            await alerts.MarkReadAsync(ctx.CurrentUser().AsViewer(), body?.Ids, ct);
            return Results.NoContent();
        }).RequireAuthorization(PanelAuth.Policy(Permissions.TasksViewOwn));

        work.MapGet("/staff", async (PanelTasks use, CancellationToken ct) =>
            Results.Ok((await use.StaffAsync(ct)).Select(s => new StaffDto(s.Id, s.Name))))
            .RequireAuthorization(PanelAuth.Policy(Permissions.TasksAssign));

        // ---------- accounts (the manager) ----------
        var users = work.MapGroup("/users").RequireAuthorization(PanelAuth.Policy(Permissions.UsersManage));

        users.MapGet("", async (PanelAccounts accounts, TimeProvider clock, CancellationToken ct) =>
            Results.Ok((await accounts.ListAsync(ct)).Select(u => UserDto.From(u, clock.GetUtcNow()))));

        users.MapPost("", async (NewUserRequest? body, HttpContext ctx, PanelAccounts accounts, TimeProvider clock, CancellationToken ct) =>
        {
            var r = await accounts.CreateAsync(ctx.CurrentUser().Id,
                new PanelAccounts.NewAccount(body?.Username, body?.DisplayName, body?.Email, body?.Role, body?.StaffName), null, ct);
            if (r.Outcome == PanelOutcome.Ok)
            {
                await SyncChatwoot(ctx, r.Value.User);
            }

            return r.Outcome == PanelOutcome.Ok
                ? Results.Ok(new { user = UserDto.From(r.Value.User, clock.GetUtcNow()), temporary_password = r.Value.TemporaryPassword })
                : Refused(r);
        });

        users.MapPost("/{id:guid}/disable", async (Guid id, HttpContext ctx, PanelAccounts a, TimeProvider clock, CancellationToken ct) =>
            await Synced(ctx, await a.DisableAsync(ctx.CurrentUser().Id, id, ct), clock));
        users.MapPost("/{id:guid}/enable", async (Guid id, HttpContext ctx, PanelAccounts a, TimeProvider clock, CancellationToken ct) =>
            await Synced(ctx, await a.EnableAsync(ctx.CurrentUser().Id, id, ct), clock));
        users.MapPost("/{id:guid}/role", async (Guid id, RoleRequest? body, HttpContext ctx, PanelAccounts a, TimeProvider clock, CancellationToken ct) =>
            await Synced(ctx, await a.ChangeRoleAsync(ctx.CurrentUser().Id, id, body?.Role, ct), clock));
        users.MapPost("/{id:guid}/reset-password", async (Guid id, HttpContext ctx, PanelAccounts a, CancellationToken ct) =>
        {
            var r = await a.ResetPasswordAsync(ctx.CurrentUser().Id, id, null, ct);
            return r.Outcome == PanelOutcome.Ok ? Results.Ok(new { temporary_password = r.Value }) : Refused(r);
        });
        // v1.9: a registered account waits for the manager, who picks its role (or refuses it).
        users.MapPost("/{id:guid}/approve", async (Guid id, ApproveRequest? body, HttpContext ctx, PanelSignup s, TimeProvider clock, CancellationToken ct) =>
            await Synced(ctx, await s.ApproveAsync(ctx.CurrentUser().Id, id, body?.Role, body?.StaffName, ct), clock));
        users.MapPost("/{id:guid}/reject", async (Guid id, HttpContext ctx, PanelSignup s, CancellationToken ct) =>
        {
            var r = await s.RejectAsync(ctx.CurrentUser().Id, id, ct);
            return r.Outcome == PanelOutcome.Ok ? Results.NoContent() : Refused(r);
        });
        users.MapPost("/{id:guid}/reset-2fa", async (Guid id, HttpContext ctx, PanelTwoFactor tf, TimeProvider clock, CancellationToken ct) =>
            UserAnswer(await tf.ResetAsync(ctx.CurrentUser().Id, id, ct), clock));
    }

    private static MeDto Me(PanelUser u, HttpContext ctx) =>
        new(u.Id, u.Username, u.DisplayName, u.Email, u.Role, Permissions.Of(u.Role), u.MustChangePassword, u.TotpEnabled,
            PanelAuth.NeedsTwoFactor(ctx, u), u.AvatarAt, u.TourSeenAt is not null);

    /// <summary>At most <paramref name="max"/> bytes of the body: a longer one is cut there (and then refused as too large).</summary>
    private static async Task<byte[]> ReadUpTo(Stream body, int max, CancellationToken ct)
    {
        var buffer = new byte[max];
        var read = 0;
        int n;
        while (read < max && (n = await body.ReadAsync(buffer.AsMemory(read, max - read), ct)) > 0)
        {
            read += n;
        }

        return buffer[..read];
    }

    /// <summary>Encrypted and signed; the expiry inside is checked against the API's clock.</summary>
    private static IDataProtector SecondStepTicket(IDataProtectionProvider dp) => dp.CreateProtector("panel.login.second-step");

    private static string? Unticket(IDataProtectionProvider dp, string? ticket)
    {
        if (string.IsNullOrEmpty(ticket) || ticket.Length > 1000)
        {
            return null;
        }

        try
        {
            return SecondStepTicket(dp).Unprotect(ticket);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null; // expired, forged, or made before the API restarted
        }
    }

    /// <summary>
    /// TASK 07c: a file a client sent, as the browser may show it: in the page only when it is a picture, a sound, a video or a
    /// PDF; anything else downloads. Never cached, in a sandbox. v1.110: «المستندات» serves its files the same way.
    /// </summary>
    private static async Task<IResult> Serve(HttpContext ctx, ClientFile file, int index, CancellationToken ct)
    {
        var type = ClientFileTypes.Safe(file.ContentType);
        ctx.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'; img-src 'self'; media-src 'self'";
        var name = ClientFileTypes.Name(index, file.Filename, type);
        // Safari plays audio and video only from byte ranges: those (WhatsApp keeps them under 16 MB)
        // are read whole so a range can be answered. Everything else streams.
        if ((type.StartsWith("audio/", StringComparison.Ordinal) || type.StartsWith("video/", StringComparison.Ordinal))
            && file.Length is > 0 and <= ClientFileTypes.MaxRanged)
        {
            var whole = new MemoryStream((int)file.Length.Value);
            await using (file.Content)
            {
                await file.Content.CopyToAsync(whole, ct);
            }

            whole.Position = 0;
            return Results.Stream(whole, type, null, enableRangeProcessing: true);
        }

        return Results.Stream(file.Content, type, ClientFileTypes.Inline(type) ? null : name, enableRangeProcessing: false);
    }

    private static IResult Answer(PanelResult<TaskView> r) =>
        r.Outcome == PanelOutcome.Ok ? Results.Ok(TaskDetailDto.From(r.Value!)) : Refused(r);

    /// <summary>
    /// TASK 07b: the account's Chatwoot user follows the change (made, re-roled, taken out). The
    /// panel never waits on Chatwoot: a failure is logged and the next sync fixes it.
    /// </summary>
    private static async Task SyncChatwoot(HttpContext ctx, PanelUser user)
    {
        try
        {
            await ctx.RequestServices.GetRequiredService<ChatwootAccounts>().SyncAsync(user, ctx.RequestAborted);
        }
        catch (Exception e) when (!ctx.RequestAborted.IsCancellationRequested)
        {
            ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Office.Api.Chatwoot")
                .LogWarning("Chatwoot account sync failed for {UserId}: {Kind}: {Message}", user.Id, e.GetType().Name, e.Message);
        }
    }

    private static async Task<IResult> Synced(HttpContext ctx, PanelResult<PanelUser> r, TimeProvider clock)
    {
        if (r.Outcome == PanelOutcome.Ok)
        {
            await SyncChatwoot(ctx, r.Value!);
        }

        return UserAnswer(r, clock);
    }

    private static IResult UserAnswer(PanelResult<PanelUser> r, TimeProvider clock) =>
        r.Outcome == PanelOutcome.Ok ? Results.Ok(UserDto.From(r.Value!, clock.GetUtcNow())) : Refused(r);

    private static IResult Refused<T>(PanelResult<T> r) => r.Outcome switch
    {
        PanelOutcome.NotFound => Results.NotFound(new { error = "not_found" }),
        PanelOutcome.Forbidden => Results.Json(new { error = r.Error ?? "forbidden" }, statusCode: StatusCodes.Status403Forbidden),
        PanelOutcome.Conflict => Results.Conflict(new { error = r.Error }),
        PanelOutcome.Unavailable => Results.Json(new { error = r.Error ?? "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable),
        _ => Results.BadRequest(new
        {
            error = r.Error ?? "invalid",
            errors = r.Fields?.ToDictionary(f => f.Key, f => new[] { f.Value }),
        }),
    };
}

// ---------- requests ----------

public sealed record LoginRequest(string? Username, string? Password);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

public sealed record AssignRequest(Guid? StaffId);

public sealed record RoleRequest(string? Role);

public sealed record NewUserRequest(string? Username, string? DisplayName, string? Email, string? Role, string? StaffName);

public sealed record SecondStepRequest(string? Ticket, string? Code);

public sealed record RegisterRequest(string? Username, string? DisplayName, string? Email, string? Password);

public sealed record EmailRequest(string? Email);

public sealed record CodeRequest(string? Email, string? Code);

public sealed record ForgotRequest(string? Login);

public sealed record ResetRequest(string? Login, string? Code, string? NewPassword);

public sealed record OneCodeRequest(string? Code);

public sealed record DisableTwoFactorRequest(string? Password, string? Code);

public sealed record ApproveRequest(string? Role, string? StaffName);

/// <summary>Null ids: every alert the person may see.</summary>
public sealed record AlertsReadRequest(IReadOnlyList<long>? Ids);

// ---------- responses ----------

/// <summary>
/// <see cref="AvatarAt"/>: null without a photo; the panel builds /users/{id}/avatar?v=… from it. <see cref="TourSeen"/> (v1.102):
/// the account skipped or finished the panel's tour; until then the panel shows it.
/// </summary>
public sealed record MeDto(Guid Id, string Username, string DisplayName, string Email, string Role,
    IReadOnlyList<string> Permissions, bool MustChangePassword, bool TwoFactor, bool TwoFactorRequired, DateTimeOffset? AvatarAt,
    bool TourSeen);

public sealed record StaffDto(Guid Id, string Name);

/// <summary>v1.110: what the search bar sends (POST /search).</summary>
public sealed record SearchBody(string? Q);

/// <summary>
/// v1.110: «المستندات»'s page (POST /documents): a search, «image» or «document», where it came from, the page. v1.117: one client
/// (his id in the panel, from Chatwoot's link).
/// </summary>
public sealed record DocumentsBody(string? Q, string? Kind, string? Source, int? Page, Guid? Client = null);

/// <summary>
/// v1.111: a receipt's alert has no task: <c>receipt_for</c> (an appointment's service or a written service's kind) and
/// <c>amount</c> (due). v1.112: a task's alert, <c>messages</c>: the client's messages it holds (his later ones join it).
/// </summary>
public sealed record AlertDto(long Id, string Kind, Guid? TaskId, string? TaskType, string? ClientName, DateTimeOffset? DueAt,
    DateTimeOffset CreatedAt, bool Read, string? SystemWhat, string? PhoneLast3, string? MatterType, string? StaffName,
    string? ReceiptFor = null, int? Amount = null, int? Messages = null);

public sealed record DashboardTaskDto(Guid Id, string Type, string State, DateTimeOffset DueAt, DateTimeOffset CreatedAt,
    string? ClientName, string? StaffName, bool Late);

public sealed record DashboardDto(int Urgent, int Overdue, int Unassigned, int Active, IReadOnlyList<int> UrgentByDay,
    IReadOnlyList<int> OverdueByDay, IReadOnlyList<DashboardTaskDto> Recent, IReadOnlyList<DashboardTaskDto> Priority)
{
    private static DashboardTaskDto Map(DashboardTask t) =>
        new(t.Id, t.Type, t.State, t.DueAt, t.CreatedAt, t.ClientName, t.StaffName, t.Late);

    public static DashboardDto From(Dashboard d) => new(d.Urgent, d.Overdue, d.Unassigned, d.Active, d.UrgentByDay, d.OverdueByDay,
        d.Recent.Select(Map).ToList(), d.Priority.Select(Map).ToList());
}

public sealed record TaskItemDto(Guid Id, string Type, string State, DateTimeOffset DueAt, DateTimeOffset CreatedAt, StaffDto? Staff,
    string? ClientName, string PhoneLast3, string? ClientType, string? MatterType);

public sealed record TaskPageDto(IReadOnlyList<TaskItemDto> Items, int Total, int Page, int PageSize)
{
    public static TaskPageDto From(TaskList l) => new(
        l.Items.Select(t => new TaskItemDto(t.Id, t.Type, t.State, t.DueAt, t.CreatedAt,
            t.Staff is { } s ? new StaffDto(s.Id, s.Name) : null, t.ClientName, t.PhoneLast3, t.ClientType, t.MatterType)).ToList(),
        l.Total, l.Page, l.PageSize);
}

public sealed record ClientDto(string? Name, string Phone, string? ClientType, string? Source, string? ConversationState);

public sealed record ClientWordDto(string Type, string? Text, string? Caption, string? Transcript, string? MediaStatus, DateTimeOffset? SentAt);

public sealed record CanDto(bool Start, bool Done, bool Cancel, bool Assign);

public sealed record TaskDetailDto(Guid Id, string Type, string State, DateTimeOffset DueAt, DateTimeOffset CreatedAt, StaffDto? Staff,
    ClientDto Client, string? MatterType, string? MatterSubtype, IReadOnlyList<ClientWordDto> ClientWords, CanDto Can)
{
    public static TaskDetailDto From(TaskView v)
    {
        var t = v.Task;
        return new(t.Id, t.Type, t.State, t.DueAt, t.CreatedAt, t.Staff is { } s ? new StaffDto(s.Id, s.Name) : null,
            new ClientDto(t.ClientName, t.WaId, t.ClientType, t.Source, t.ConversationState), t.MatterType, t.MatterSubtype,
            t.ClientWords.Select(w => new ClientWordDto(w.Type, w.Text, w.Caption, w.Transcript, w.MediaStatus, w.SentAt)).ToList(),
            new CanDto(v.Can.Start, v.Can.Done, v.Can.Cancel, v.Can.Assign));
    }
}

/// <summary>A pending account (v1.9) has no role yet: <see cref="Role"/> is null until the manager approves it.</summary>
public sealed record UserDto(Guid Id, string Username, string DisplayName, string Email, string? Role, StaffDto? Staff,
    bool Active, bool Locked, bool MustChangePassword, DateTimeOffset? LastLoginAt, bool Pending, bool EmailVerified,
    bool TwoFactor, DateTimeOffset CreatedAt)
{
    public static UserDto From(PanelUser u, DateTimeOffset now) => new(u.Id, u.Username, u.DisplayName, u.Email,
        u.Pending ? null : u.Role, u.StaffId is { } s ? new StaffDto(s, u.StaffName ?? "") : null, u.Active, u.IsLocked(now),
        u.MustChangePassword, u.LastLoginAt, u.Pending, u.EmailVerifiedAt is not null, u.TotpEnabled, u.CreatedAt);
}

/// <summary>What a client's file may be shown as (TASK 07c): anything that could run in the panel's
/// origin (HTML, SVG, scripts) is only ever downloaded.</summary>
public static class ClientFileTypes
{
    /// <summary>Audio and video up to this size are answered in byte ranges (Safari needs them).</summary>
    public const long MaxRanged = 32L * 1024 * 1024;

    // A PDF downloads: the browser's PDF viewer does not run in a sandboxed page.
    private static readonly string[] InlinePrefixes = ["image/jpeg", "image/png", "image/webp", "image/gif", "audio/", "video/"];

    public static string Safe(string type)
    {
        var t = type.Split(';')[0].Trim().ToLowerInvariant();
        return t.Length is > 0 and <= 100 && !t.Contains('\n') ? t : "application/octet-stream";
    }

    public static bool Inline(string type) => InlinePrefixes.Any(p => type.StartsWith(p, StringComparison.Ordinal));

    /// <summary>A download name without the client's own file name (it may hold a name or a case number).</summary>
    public static string Name(int index, string? filename, string type)
    {
        var ext = Path.GetExtension(filename ?? "") is { Length: > 1 and <= 6 } e && e.Skip(1).All(char.IsAsciiLetterOrDigit) ? e : "";
        return $"client-file-{index + 1}{ext}";
    }
}

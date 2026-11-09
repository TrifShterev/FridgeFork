using FridgeFork.Api.Http;
using FridgeFork.Api.Localization;
using FridgeFork.Application.Contact;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// The contact form (<c>POST /contact</c>). Open to everyone and never behind the launch switch (it works before
/// launch). Turnstile and the <c>contact</c> rate limit (5 an hour per IP) guard it. Responses are <c>no-store</c>.
/// </summary>
internal static class ContactEndpoints
{
    public const string ContactTag = "Contact";

    public static RouteGroupBuilder MapContact(this RouteGroupBuilder v1)
    {
        v1.MapPost("/contact", async Task<Results<Accepted, ProblemHttpResult>> (
                SendContactMessageRequest request,
                SendContactMessageHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var outcome = await handler.HandleAsync(
                    new SendContactMessageCommand(request, context.GetRequestLanguage()), cancellationToken);
                return outcome switch
                {
                    ContactOutcome.Sent => TypedResults.Accepted((string?)null),
                    ContactOutcome.TurnstileFailed => Problems.Create(context, StatusCodes.Status400BadRequest,
                        ProblemTypes.TurnstileFailed, ProblemMessages.TitleTurnstileFailed),
                    _ => Problems.Create(context, StatusCodes.Status503ServiceUnavailable,
                        ProblemTypes.EmailUnavailable, ProblemMessages.TitleEmailUnavailable, ProblemMessages.DetailEmailUnavailable),
                };
            })
            .WithTags(ContactTag)
            .AddEndpointFilter(AuthEndpoints.NoStore)
            .WithValidation<SendContactMessageRequest>()
            .RequireRateLimiting(RateLimits.Contact)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("SendContactMessage")
            .WithSummary("Send a message through the contact form")
            .WithDescription(
                "Checks the Turnstile token, then e-mails the message to the FridgeFork team from the site's own address " +
                "with the visitor's e-mail as `Reply-To` (the team answers by replying; the visitor gets no copy). " +
                "`store`, `restaurant`, `producer` and `tech` go to the partners inbox; `question`, `suggestion` and " +
                "`other` to the general inbox. Success: 202 with an empty body. Invalid fields: 400 `validation` (name " +
                "1–100 and company up to 100, one line each; e-mail up to 254; message 1–4,000; `consent` must be true). " +
                "Failed bot check: 400 `turnstile-failed`. The mail server failed: 503 `email-unavailable` (nothing was " +
                "sent; try again later). 5 messages an hour per IP, then 429 `too-many-requests` with `Retry-After`. " +
                "Works before launch too.");

        return v1;
    }
}

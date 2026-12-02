using Blog.Core.Domain;
using Blog.Core.Interfaces;
using Blog.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace Blog.Web.Controllers;

[Route("newsletter")]
public class NewsletterController : Controller
{
    private readonly IMemberRepository _members;
    private readonly IEmailService _email;
    private readonly ISettingRepository _settings;
    private readonly ITenantContext _tenantContext;
    private readonly IUserRepository _users;
    private readonly ReCaptchaService _recaptcha;
    private readonly IAntiforgery _antiforgery;
    private readonly SiteText _text;

    public NewsletterController(IMemberRepository members, IEmailService email,
        ISettingRepository settings, ITenantContext tenantContext, IUserRepository users,
        ReCaptchaService recaptcha, IAntiforgery antiforgery, SiteText text)
    {
        _text = text;
        _antiforgery = antiforgery;
        _members = members;
        _email = email;
        _settings = settings;
        _tenantContext = tenantContext;
        _users = users;
        _recaptcha = recaptcha;
    }

    /// <summary>
    /// The sign-up form's anti-forgery token, fetched by its script when the reader presses Subscribe.
    /// The form is rendered without one, so the home page and posts carry no cookie and no
    /// <c>no-store</c>, and a CDN can cache them. This response is never cached (the antiforgery
    /// service marks it <c>no-store</c>).
    /// </summary>
    [HttpGet("token")]
    public IActionResult Token()
    {
        Response.Headers["X-Robots-Tag"] = "noindex";
        return Json(new { token = _antiforgery.GetAndStoreTokens(HttpContext).RequestToken });
    }

    // The anti-forgery check is made here rather than by [ValidateAntiForgeryToken], so that a form
    // posted without a token (no JavaScript, or a page served from a cache) gets a page to finish on
    // instead of a 400. Without a valid token nothing is written.
    [HttpPost("subscribe")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Subscribe(string email, string? name)
    {
        email = email?.Trim().ToLowerInvariant() ?? string.Empty;
        var isAjax = Request.Headers["X-Requested-With"] == "XMLHttpRequest";

        if (!await _antiforgery.IsRequestValidAsync(HttpContext))
        {
            if (isAjax)
                return BadRequest(new { success = false, message = _text["Public.Newsletter.Expired"] });
            return View("Subscribe", new NewsletterSubscribeViewModel(email, name?.Trim(), null, false));
        }

        IActionResult Fail(string msg)
        {
            if (isAjax) return Json(new { success = false, message = msg });
            return View("Subscribe", new NewsletterSubscribeViewModel(email, name?.Trim(), msg, false));
        }

        IActionResult Ok(string msg)
        {
            if (isAjax) return Json(new { success = true, message = msg });
            return View("Subscribe", new NewsletterSubscribeViewModel(email, name?.Trim(), msg, true));
        }

        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
            return Fail(_text["Public.Newsletter.InvalidEmail"]);

        var captchaToken = Request.Form["g-recaptcha-response"].ToString();
        if (!await _recaptcha.ValidateAsync(captchaToken))
            return Fail(_text["Public.Newsletter.CaptchaFailed"]);

        var existing = await _members.GetByEmailAsync(email);
        // Someone who left, or whose address once bounced, can join again: they confirm afresh, like anyone new.
        // (They used to be told a confirmation "was already sent" and could never return.)
        if (existing is { Status: "unsubscribed" or Blog.Core.Services.SmtpBounce.BouncedStatus })
        {
            var token = await _members.RestartAsync(existing.Id);
            var site = (await _settings.GetSettingsAsync(await GetOwnerIdAsync())).SiteName ?? "Blog";
            await _email.SendAsync(email, existing.Name ?? email, _text.Get("Email.Newsletter.ConfirmSubject", ("site", site)),
                BuildConfirmEmail(site, $"{Request.Scheme}://{Request.Host}/newsletter/confirm/{token}", existing.Name));
            return Ok(_text["Public.Newsletter.AlmostDone"]);
        }
        if (existing != null)
        {
            var dupMsg = existing.Status == "confirmed"
                ? _text["Public.Newsletter.AlreadySubscribed"]
                : _text["Public.Newsletter.ConfirmationAlreadySent"];
            return Ok(dupMsg);
        }

        var member = new Member
        {
            Email = email,
            Name = name?.Trim(),
            Status = "pending",
            Subscribed = false,
            // Which page the form was on (path only), so the owner can see which posts bring subscribers.
            SourcePath = Blog.Core.Services.SignupSource.FromReferer(Request.Headers.Referer.ToString(), Request.Host.Value)
        };
        await _members.CreateAsync(member);

        var ownerId = await GetOwnerIdAsync();
        var siteSettings = await _settings.GetSettingsAsync(ownerId);
        var baseUrl = $"{Request.Scheme}://{Request.Host}";
        var confirmUrl = $"{baseUrl}/newsletter/confirm/{member.ConfirmToken}";

        var siteName = siteSettings.SiteName ?? "Blog";
        var html = BuildConfirmEmail(siteName, confirmUrl, name);
        await _email.SendAsync(email, name ?? email, _text.Get("Email.Newsletter.ConfirmSubject", ("site", siteName)), html);

        return Ok(_text["Public.Newsletter.AlmostThere"]);
    }

    [HttpGet("confirm/{token}")]
    public async Task<IActionResult> Confirm(string token)
    {
        var member = await _members.GetByConfirmTokenAsync(token);
        if (member == null)
            return View("NewsletterResult", new NewsletterResultViewModel(_text["Public.Newsletter.InvalidConfirm"], false));

        if (member.Status == "confirmed")
            return View("NewsletterResult", new NewsletterResultViewModel(_text["Public.Newsletter.AlreadyConfirmed"], true));

        await _members.ConfirmAsync(member.Id);
        await HttpContext.RequestServices.GetRequiredService<Blog.Web.Services.Webhooks.WebhookPublisher>().SubscriberChangedAsync(HttpContext, member, confirmed: true);

        var ownerId = await GetOwnerIdAsync();
        var siteSettings = await _settings.GetSettingsAsync(ownerId);
        var siteName = siteSettings.SiteName ?? "Blog";
        var unsubUrl = $"{Request.Scheme}://{Request.Host}/newsletter/unsubscribe/{member.UnsubscribeToken}";
        var html = BuildWelcomeEmail(siteName, member.Name ?? member.Email, unsubUrl);
        await _email.SendAsync(member.Email, member.Name ?? member.Email, _text.Get("Email.Newsletter.WelcomeSubject", ("site", siteName)), html);

        return View("NewsletterResult", new NewsletterResultViewModel(_text.Get("Public.Newsletter.Confirmed", ("site", siteName)), true));
    }

    /// <summary>
    /// The link in every newsletter and welcome email. It only asks: mail systems open links to scan them, and a
    /// GET that unsubscribed would remove people who never clicked. The button posts to the action below.
    /// </summary>
    [HttpGet("unsubscribe/{token}")]
    public async Task<IActionResult> Unsubscribe(string token)
    {
        var member = await _members.GetByUnsubscribeTokenAsync(token);
        if (member == null)
            return View("NewsletterResult", new NewsletterResultViewModel(_text["Public.Newsletter.InvalidUnsubUsed"], false));
        if (member.Status == "unsubscribed")
            return View("NewsletterResult", new NewsletterResultViewModel(_text["Public.Newsletter.AlreadyUnsubscribed"], true));
        Response.Headers["X-Robots-Tag"] = "noindex";
        return View("Unsubscribe", new NewsletterUnsubscribeViewModel(token, member.Email));
    }

    /// <summary>
    /// Unsubscribes. Also the RFC 8058 one-click target of the List-Unsubscribe-Post header, which mail providers
    /// call without cookies, so there is no anti-forgery token: the unguessable token in the address is the proof.
    /// </summary>
    [HttpPost("unsubscribe/{token}")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> UnsubscribeConfirmed(string token)
    {
        var member = await _members.GetByUnsubscribeTokenAsync(token);
        var oneClick = Request.HasFormContentType && Request.Form["List-Unsubscribe"] == "One-Click";
        if (member == null)
            return oneClick ? NotFound() : View("NewsletterResult", new NewsletterResultViewModel(_text["Public.Newsletter.InvalidUnsub"], false));
        if (member.Status != "unsubscribed")
        {
            await _members.UnsubscribeAsync(member.Id);
            await HttpContext.RequestServices.GetRequiredService<Blog.Web.Services.Webhooks.WebhookPublisher>().SubscriberChangedAsync(HttpContext, member, confirmed: false);
        }
        if (oneClick) return Content("Unsubscribed.", "text/plain");
        return View("NewsletterResult", new NewsletterResultViewModel(_text["Public.Newsletter.Unsubscribed"], true));
    }

    private async Task<Guid> GetOwnerIdAsync()
    {
        if (_tenantContext.IsCloudMode && _tenantContext.IsResolved)
            return _tenantContext.UserId;
        var admin = await _users.GetFirstAdminAsync();
        return admin?.Id ?? Guid.Empty;
    }

    private string BuildConfirmEmail(string siteName, string confirmUrl, string? name)
    {
        // The name is what the reader typed, so it is encoded before it enters the sentence.
        var greeting = string.IsNullOrEmpty(name)
            ? _text["Email.Newsletter.HiThere"]
            : _text.Get("Email.Newsletter.HiName", ("name", System.Net.WebUtility.HtmlEncode(name)));
        var site = System.Net.WebUtility.HtmlEncode(siteName);
        var href = System.Net.WebUtility.HtmlEncode(confirmUrl);
        var thanks = _text["Email.Newsletter.Thanks"];
        var button = System.Net.WebUtility.HtmlEncode(_text["Email.Newsletter.ConfirmButton"]);
        var paste = _text["Email.Newsletter.Paste"];
        var ignore = _text["Email.Newsletter.Ignore"];
        return $"""
            <!DOCTYPE html><html><body style="font-family:sans-serif;max-width:600px;margin:40px auto;color:#111;line-height:1.6">
            <h2 style="margin-bottom:8px">{site}</h2>
            <p>{greeting},</p>
            <p>{thanks}</p>
            <p style="margin:32px 0">
              <a href="{href}" style="background:#111;color:#fff;padding:12px 24px;border-radius:6px;text-decoration:none;font-weight:600">{button}</a>
            </p>
            <p style="font-size:13px;color:#666">{paste}<br><a href="{href}">{href}</a></p>
            <p style="font-size:12px;color:#6b6b6b;margin-top:40px">{ignore}</p>
            </body></html>
            """;
    }

    private string BuildWelcomeEmail(string siteName, string name, string unsubUrl)
    {
        var heading = _text.Get("Email.Newsletter.WelcomeHeading", ("site", System.Net.WebUtility.HtmlEncode(siteName)));
        var greeting = _text.Get("Email.Newsletter.HiName", ("name", System.Net.WebUtility.HtmlEncode(name)));
        var subscribed = _text["Email.Newsletter.NowSubscribed"];
        var dontWant = _text["Email.Newsletter.DontWant"];
        var unsubscribe = System.Net.WebUtility.HtmlEncode(_text["Email.Newsletter.Unsubscribe"]);
        var href = System.Net.WebUtility.HtmlEncode(unsubUrl);
        return $"""
            <!DOCTYPE html><html><body style="font-family:sans-serif;max-width:600px;margin:40px auto;color:#111;line-height:1.6">
            <h2 style="margin-bottom:8px">{heading}</h2>
            <p>{greeting},</p>
            <p>{subscribed}</p>
            <p style="font-size:12px;color:#6b6b6b;margin-top:40px">
              {dontWant} <a href="{href}" style="color:#6b6b6b">{unsubscribe}</a>
            </p>
            </body></html>
            """;
    }
}

public record NewsletterResultViewModel(string Message, bool Success);

/// <summary>The sign-up page for a form posted without JavaScript: a confirm step, an error to fix, or the result.</summary>
/// <summary>The unsubscribe confirmation page.</summary>
public record NewsletterUnsubscribeViewModel(string Token, string Email);

public record NewsletterSubscribeViewModel(string Email, string? Name, string? Message, bool Success);

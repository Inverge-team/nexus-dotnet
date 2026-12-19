using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Inverge.Nexus.Resources;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Inverge.Nexus.AspNetCore;

/// <summary>Live Chat settings for the widget tag helper and the webhook endpoint.</summary>
public sealed class NexusLiveChatOptions
{
    /// <summary>The widget to embed (<c>lcw_…</c>, Live Chat → Widgets).</summary>
    public string? WidgetKey { get; set; }

    /// <summary>Prepended to the user's id (e.g. <c>client:</c>) so ids from different user stores never collide.</summary>
    public string UserIdPrefix { get; set; } = string.Empty;

    /// <summary>The <c>whsec_…</c> of the Messaging webhook endpoint that receives Live Chat events.</summary>
    public string? WebhookSecret { get; set; }

    /// <summary>
    /// How a signed-in user becomes a chat identity. Default: <c>UserIdPrefix</c> + the
    /// <see cref="ClaimTypes.NameIdentifier"/> (or <c>sub</c>) claim, with the name and email claims.
    /// Return <see langword="null"/> to keep a user anonymous.
    /// </summary>
    public Func<ClaimsPrincipal, NexusLiveChatUser?>? Identify { get; set; }
}

/// <summary>Who a signed-in user is in the chat.</summary>
public sealed class NexusLiveChatUser
{
    /// <summary>Your user id (1–128 characters).</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string? Name { get; set; }

    /// <summary>Email.</summary>
    public string? Email { get; set; }

    /// <summary>Phone.</summary>
    public string? Phone { get; set; }

    /// <summary>An https avatar URL.</summary>
    public string? AvatarUrl { get; set; }
}

/// <summary>Registers and maps Live Chat for ASP.NET Core.</summary>
public static class NexusLiveChatExtensions
{
    /// <summary>
    /// Live Chat settings (widget key, user id prefix, webhook secret, identity mapping). The
    /// identity secret and server key live on <see cref="NexusOptions"/> (<c>AddNexus</c>).
    /// </summary>
    public static IServiceCollection AddNexusLiveChat(this IServiceCollection services, Action<NexusLiveChatOptions>? configure = null)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        services.AddOptions();
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        if (configure is not null) services.Configure(configure);
        return services;
    }

    /// <summary>
    /// A POST endpoint for Live Chat webhooks. The signature, timestamp and nonce (replays,
    /// remembered in <see cref="IMemoryCache"/>) are checked before <paramref name="handler"/>
    /// runs; anything else gets a 401.
    /// </summary>
    /// <example>
    /// <code>
    /// app.MapNexusLiveChatWebhook("/webhooks/nexus", async (context, evt) =>
    /// {
    ///     if ((string?)evt["type"] == "livechat.message") { /* … */ }
    ///     context.Response.StatusCode = 204;
    /// });
    /// </code>
    /// </example>
    public static IEndpointConventionBuilder MapNexusLiveChatWebhook(this IEndpointRouteBuilder endpoints, string pattern, Func<HttpContext, JsonObject, Task> handler)
    {
        if (endpoints is null) throw new ArgumentNullException(nameof(endpoints));
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        return endpoints.MapPost(pattern, async context =>
        {
            JsonObject evt;
            try
            {
                evt = await NexusLiveChatWebhook.VerifyAsync(context.Request).ConfigureAwait(false);
            }
            catch (NexusLiveChatWebhookException)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync("{\"error\":{\"code\":\"invalid_signature\"}}").ConfigureAwait(false);
                return;
            }

            await handler(context, evt).ConfigureAwait(false);
        });
    }
}

/// <summary>Verify a Live Chat webhook from an ASP.NET Core request (e.g. inside an MVC controller).</summary>
public static class NexusLiveChatWebhook
{
    private static readonly ConcurrentDictionary<string, DateTimeOffset> LocalNonces = new ConcurrentDictionary<string, DateTimeOffset>(StringComparer.Ordinal);

    /// <summary>Reads the raw body and verifies it with <see cref="NexusLiveChatOptions.WebhookSecret"/>.</summary>
    /// <exception cref="NexusLiveChatWebhookException">Verification failed.</exception>
    public static async Task<JsonObject> VerifyAsync(HttpRequest request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        var services = request.HttpContext.RequestServices;
        var secret = services.GetService<IOptions<NexusLiveChatOptions>>()?.Value.WebhookSecret ?? string.Empty;
        string body;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync().ConfigureAwait(false);
        }

        var headers = request.Headers.Select(h => new KeyValuePair<string, string>(h.Key, h.Value.ToString()));
        var cache = services.GetService<IMemoryCache>();
        return LiveChatResource.VerifyWebhook(body, headers, secret, seenNonce: nonce => Seen(cache, nonce));
    }

    private static bool Seen(IMemoryCache? cache, string nonce)
    {
        var key = "nexus:webhook-nonce:" + Convert.ToBase64String(SHA256Create(nonce));
        if (cache is not null)
        {
            // Single process: TryGetValue + Set is enough for a replay window of minutes.
            if (cache.TryGetValue(key, out _)) return true;
            cache.Set(key, true, TimeSpan.FromMinutes(10));
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var old in LocalNonces.Where(kv => now - kv.Value > TimeSpan.FromMinutes(10)).Select(kv => kv.Key).ToList()) LocalNonces.TryRemove(old, out _);
        return !LocalNonces.TryAdd(key, now);
    }

    private static byte[] SHA256Create(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}

/// <summary>
/// <c>&lt;nexus-live-chat /&gt;</c> — the Live Chat website widget, signed in as the current user
/// (anonymous for guests, or without an identity secret). Add
/// <c>@addTagHelper *, Inverge.Nexus.AspNetCore</c> to <c>_ViewImports.cshtml</c>.
/// </summary>
/// <example>
/// <code>
/// &lt;nexus-live-chat /&gt;
/// &lt;nexus-live-chat locale="ar" attr-plan="@Model.Plan" /&gt;
/// &lt;nexus-live-chat widget="lcw_…" identity="false" /&gt;
/// </code>
/// </example>
[HtmlTargetElement("nexus-live-chat", TagStructure = TagStructure.WithoutEndTag)]
public sealed class NexusLiveChatTagHelper : TagHelper
{
    private readonly INexusClient _client;
    private readonly NexusLiveChatOptions _options;
    private readonly IHttpContextAccessor _http;

    /// <summary>Created by Razor.</summary>
    public NexusLiveChatTagHelper(INexusClient client, IOptions<NexusLiveChatOptions> options, IHttpContextAccessor http)
    {
        _client = client;
        _options = options.Value;
        _http = http;
    }

    /// <summary>Another widget than <see cref="NexusLiveChatOptions.WidgetKey"/>.</summary>
    public string? Widget { get; set; }

    /// <summary>The chat's language (default: the request culture).</summary>
    public string? Locale { get; set; }

    /// <summary><see langword="false"/> keeps the visitor anonymous even when signed in.</summary>
    public bool Identity { get; set; } = true;

    /// <summary>Start with the chat button hidden.</summary>
    public bool Hidden { get; set; }

    /// <summary><c>attr-plan="pro"</c> — shown to your agents.</summary>
    [HtmlAttributeName(DictionaryAttributePrefix = "attr-")]
    public IDictionary<string, string> Attributes { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <inheritdoc />
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = null;
        var key = Widget ?? _options.WidgetKey;
        if (string.IsNullOrEmpty(key) || _client is not NexusClient nexus)
        {
            output.SuppressOutput();
            return;
        }

        var user = _http.HttpContext?.User;
        IReadOnlyDictionary<string, string>? identity = null;
        if (Identity && user?.Identity?.IsAuthenticated == true && !string.IsNullOrEmpty(nexus.Options.LiveChatIdentitySecret ?? Environment.GetEnvironmentVariable("NEXUS_LIVE_CHAT_IDENTITY_SECRET")))
        {
            var who = (_options.Identify ?? DefaultIdentify)(user);
            if (who is not null && !string.IsNullOrEmpty(who.UserId))
            {
                identity = nexus.LiveChat.Identity(who.UserId, who.Name, who.Email, who.Phone, who.AvatarUrl);
            }
        }

        var locale = Locale ?? System.Globalization.CultureInfo.CurrentUICulture.Name;
        var attributes = Attributes.Count > 0 ? new Dictionary<string, string>(Attributes, StringComparer.Ordinal) : null;
        output.Content.SetHtmlContent(nexus.LiveChat.WidgetScript(key!, identity, string.IsNullOrEmpty(locale) ? null : locale, attributes, Hidden));
    }

    private NexusLiveChatUser? DefaultIdentify(ClaimsPrincipal user)
    {
        var id = user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.FindFirst("sub")?.Value;
        if (string.IsNullOrEmpty(id)) return null;
        return new NexusLiveChatUser
        {
            UserId = _options.UserIdPrefix + id,
            Name = user.FindFirst(ClaimTypes.Name)?.Value ?? user.FindFirst("name")?.Value,
            Email = user.FindFirst(ClaimTypes.Email)?.Value ?? user.FindFirst("email")?.Value,
        };
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Inverge.Nexus.Internal;

namespace Inverge.Nexus.Resources;

/// <summary>
/// Live Chat — support chat with your team, and conversations between your users.
/// </summary>
/// <remarks>
/// <code>
/// // Website or app: prove who the signed-in user is (needs the identity secret).
/// var identity = nexus.LiveChat.Identity("user_42", name: "Ada", email: "ada@example.com");
/// var html = nexus.LiveChat.WidgetScript("lcw_…", identity);          // before &lt;/body&gt;
///
/// // Your server: a conversation between two of your users, and a session for each.
/// var thread = await nexus.LiveChat.CreateThreadAsync("group", new LiveChatMember[] { "client:7", "pilot:3" },
///     externalRef: "order:91", subject: "Order #91");
/// var session = await nexus.LiveChat.SessionAsync("client:7", name: "Ada");   // give session.Token to the app
/// await nexus.LiveChat.PostAsync(thread!["id"]!.GetValue&lt;string&gt;(), "Your order is on its way");
/// </code>
/// Two ways to say who a user is: <b>identity verification</b> (<see cref="Identity"/> /
/// <see cref="UserHash"/> sign the user id with <see cref="NexusOptions.LiveChatIdentitySecret"/> —
/// the secret never leaves your server) and <b>server access</b> (<see cref="SessionAsync"/> and every
/// conversation call need an API key granted "Live Chat — server access";
/// <see cref="NexusOptions.LiveChatServerKey"/> when it isn't the client's key). Server keys only —
/// such a key reads and writes any user's chats. Server calls run directly and throw on failure
/// (<see cref="NexusApiException"/>); switched off (<c>NEXUS_LIVE_CHAT_ENABLED=false</c>) they
/// return <see langword="null"/> / <see langword="false"/>.
/// </remarks>
public sealed class LiveChatResource : NexusResource
{
    private const string Base = "/partner/livechat/server";

    /// <summary>Event types Live Chat sends besides the generic <c>message.*</c> ones.</summary>
    public static readonly IReadOnlyList<string> WebhookEvents = new[] { "livechat.message", "livechat.thread_created", "livechat.rated", "livechat.chat_ended", "livechat.user_blocked" };

    private static readonly Regex WidgetKey = new Regex("^lcw_[0-9a-z]{20}$", RegexOptions.CultureInvariant);

    private readonly string? _secret;
    private readonly string? _serverKey;

    internal LiveChatResource(NexusClient client, string? identitySecret = null, string? serverKey = null) : base(client)
    {
        _secret = identitySecret;
        _serverKey = serverKey;
    }

    /// <summary>A copy that uses another identity secret and/or server key.</summary>
    public LiveChatResource Using(string? identitySecret = null, string? serverKey = null)
        => new LiveChatResource(Client, identitySecret ?? _secret, serverKey ?? _serverKey);

    private string IdentitySecret => _secret ?? Client.Options.LiveChatIdentitySecret ?? Environment.GetEnvironmentVariable("NEXUS_LIVE_CHAT_IDENTITY_SECRET") ?? string.Empty;

    private string? ServerKey
    {
        get
        {
            var key = _serverKey ?? Client.Options.LiveChatServerKey ?? Environment.GetEnvironmentVariable("NEXUS_LIVE_CHAT_SERVER_KEY");
            return string.IsNullOrWhiteSpace(key) ? null : key;
        }
    }

    // ── identity verification ───────────────────────────────────────────────

    /// <summary>The proof that <paramref name="userId"/> is who your server says: hex HMAC-SHA256 with the identity secret.</summary>
    public string UserHash(string userId) => ComputeUserHash(IdentitySecret, userId);

    /// <summary>Hex HMAC-SHA256 of <paramref name="userId"/> with <paramref name="secret"/> — what Live Chat checks.</summary>
    public static string ComputeUserHash(string secret, string userId)
    {
        if (string.IsNullOrEmpty(userId) || userId.Length > 128) throw new ArgumentException("userId must be 1–128 characters.", nameof(userId));
        if (string.IsNullOrEmpty(secret))
        {
            throw new InvalidOperationException("Live Chat identity secret missing. Create it under Live Chat → Security & apps and set NexusOptions.LiveChatIdentitySecret (NEXUS_LIVE_CHAT_IDENTITY_SECRET).");
        }

        return Hex(HmacSha256(secret, Encoding.UTF8.GetBytes(userId)));
    }

    /// <summary>A verified identity for the website widget or an app SDK: <c>userId</c>, <c>userHash</c> and the profile you pass.</summary>
    public IReadOnlyDictionary<string, string> Identity(string userId, string? name = null, string? email = null, string? phone = null, string? avatarUrl = null)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal) { ["userId"] = userId, ["userHash"] = UserHash(userId) };
        if (!string.IsNullOrEmpty(name)) d["name"] = name!;
        if (!string.IsNullOrEmpty(email)) d["email"] = email!;
        if (!string.IsNullOrEmpty(phone)) d["phone"] = phone!;
        if (!string.IsNullOrEmpty(avatarUrl)) d["avatarUrl"] = avatarUrl!;
        return d;
    }

    /// <summary>
    /// The website widget's embed code (before <c>&lt;/body&gt;</c>), served from this client's base URL.
    /// With <paramref name="identity"/> (from <see cref="Identity"/>) the visitor is signed in. Every
    /// value is escaped, so a user's name can't break out of the script.
    /// </summary>
    public string WidgetScript(string widgetKey, IReadOnlyDictionary<string, string>? identity = null, string? locale = null, IReadOnlyDictionary<string, string>? attributes = null, bool hidden = false)
        => BuildWidgetScript(widgetKey, Client.Options.BaseUrl, identity, locale, attributes, hidden);

    /// <summary>The widget embed code for any base URL — see <see cref="WidgetScript"/>.</summary>
    public static string BuildWidgetScript(string widgetKey, string baseUrl, IReadOnlyDictionary<string, string>? identity = null, string? locale = null, IReadOnlyDictionary<string, string>? attributes = null, bool hidden = false)
    {
        if (widgetKey == null || !WidgetKey.IsMatch(widgetKey)) throw new ArgumentException("That is not a Live Chat widget key (lcw_ followed by 20 letters and digits).", nameof(widgetKey));
        var settings = new JsonObject();
        if (identity != null) settings["identity"] = ToObject(identity);
        if (!string.IsNullOrEmpty(locale)) settings["locale"] = locale;
        if (attributes != null) settings["attributes"] = ToObject(attributes);
        if (hidden) settings["hidden"] = true;
        var src = WebUtility.HtmlEncode(baseUrl.TrimEnd('/') + "/lc/widget.js");
        var html = new StringBuilder();
        if (settings.Count > 0)
        {
            // The default encoder \u-escapes < > & ' " so no value can close the <script> element.
            html.Append("<script>window.NexusChatSettings = ").Append(settings.ToJsonString()).Append(";</script>\n");
        }

        return html.Append("<script src=\"").Append(src).Append("\" data-widget=\"").Append(WebUtility.HtmlEncode(widgetKey)).Append("\" async></script>").ToString();
    }

    // ── server access ───────────────────────────────────────────────────────

    /// <summary>A chat session for a user your server vouches for — give <see cref="LiveChatSession.Token"/> to the app.</summary>
    public async Task<LiveChatSession?> SessionAsync(string userId, string? name = null, string? email = null, string? phone = null, string? avatarUrl = null, CancellationToken cancellationToken = default)
    {
        var body = new LiveChatMember(userId) { Name = name, Email = email, Phone = phone, AvatarUrl = avatarUrl }.ToJson();
        return await CallAsync("POST", "/sessions", body, retryable: true, cancellationToken).ConfigureAwait(false) is JsonObject o ? new LiveChatSession(o) : null;
    }

    /// <summary>
    /// A <c>direct</c> (2 members) or <c>group</c> (2–50) conversation. With <paramref name="externalRef"/>
    /// (your id, e.g. <c>order:91</c>) creating it again returns the same one.
    /// </summary>
    public Task<JsonObject?> CreateThreadAsync(string kind, IEnumerable<LiveChatMember> members, string? externalRef = null, string? subject = null, IReadOnlyDictionary<string, string>? metadata = null, CancellationToken cancellationToken = default)
    {
        if (kind != "direct" && kind != "group") throw new ArgumentException("kind must be 'direct' or 'group'.", nameof(kind));
        if (members == null) throw new ArgumentNullException(nameof(members));
        var list = new JsonArray();
        foreach (var m in members) list.Add((JsonNode)m.ToJson());
        var body = new JsonObject { ["kind"] = kind, ["members"] = list };
        if (externalRef != null) body["externalRef"] = externalRef;
        if (subject != null) body["subject"] = subject;
        if (metadata != null) body["metadata"] = ToObject(metadata);
        return AsObject(CallAsync("POST", "/threads", body, retryable: externalRef != null, cancellationToken));
    }

    /// <summary>The conversation between exactly these two users (the same one every time).</summary>
    public Task<JsonObject?> DirectAsync(LiveChatMember a, LiveChatMember b, string? externalRef = null, string? subject = null, CancellationToken cancellationToken = default)
        => CreateThreadAsync("direct", new[] { a, b }, externalRef, subject, null, cancellationToken);

    /// <summary>A conversation by id (<c>lct_…</c>).</summary>
    public Task<JsonObject?> GetThreadAsync(string threadId, CancellationToken cancellationToken = default)
        => AsObject(CallAsync("GET", "/threads/" + Seg(threadId), null, retryable: true, cancellationToken));

    /// <summary>Events in order (gap-free <c>seq</c>): <paramref name="after"/> = what's new since, <paramref name="before"/> = history. <c>{seq, events, hasMore}</c>.</summary>
    public Task<JsonObject?> EventsAsync(string threadId, int? after = null, int? before = null, int? limit = null, CancellationToken cancellationToken = default)
    {
        var q = new List<string>();
        if (after != null) q.Add("after=" + after.Value.ToString(CultureInfo.InvariantCulture));
        if (before != null) q.Add("before=" + before.Value.ToString(CultureInfo.InvariantCulture));
        if (limit != null) q.Add("limit=" + limit.Value.ToString(CultureInfo.InvariantCulture));
        return AsObject(CallAsync("GET", "/threads/" + Seg(threadId) + "/events" + (q.Count > 0 ? "?" + string.Join("&", q) : string.Empty), null, retryable: true, cancellationToken));
    }

    /// <summary>Add someone to a group conversation (they see its history).</summary>
    public Task<JsonObject?> AddMemberAsync(string threadId, LiveChatMember member, CancellationToken cancellationToken = default)
        => AsObject(CallAsync("POST", "/threads/" + Seg(threadId) + "/members", member.ToJson(), retryable: true, cancellationToken));

    /// <summary>Remove someone from a conversation (e.g. the order was reassigned).</summary>
    public async Task<bool> RemoveMemberAsync(string threadId, string userId, CancellationToken cancellationToken = default)
        => Ok(await CallAsync("DELETE", "/threads/" + Seg(threadId) + "/members/" + Seg(userId), null, retryable: true, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Post to a direct/group conversation from your system — or as a member (<paramref name="asUserId"/>).
    /// <paramref name="clientId"/> makes a retry safe; pass your own when you may retry across requests.
    /// </summary>
    public Task<JsonObject?> PostAsync(string threadId, string text, string? clientId = null, string? asUserId = null, IReadOnlyDictionary<string, string>? data = null, CancellationToken cancellationToken = default)
    {
        Guard.NotBlank(text, nameof(text));
        var body = new JsonObject { ["text"] = text, ["clientId"] = clientId ?? "srv_" + Guid.NewGuid().ToString("N") };
        if (asUserId != null) body["asUserId"] = asUserId;
        if (data != null) body["data"] = ToObject(data);
        return AsObject(CallAsync("POST", "/threads/" + Seg(threadId) + "/messages", body, retryable: true, cancellationToken));
    }

    /// <summary>Sign the user out of chat on every device.</summary>
    public async Task<bool> LogoutAsync(string userId, CancellationToken cancellationToken = default)
        => Ok(await CallAsync("POST", "/users/" + Seg(userId) + "/logout", new JsonObject(), retryable: true, cancellationToken).ConfigureAwait(false));

    /// <summary>Erase the user's chat data (a deletion request). Irreversible.</summary>
    public async Task<bool> EraseAsync(string userId, CancellationToken cancellationToken = default)
        => Ok(await CallAsync("DELETE", "/users/" + Seg(userId), null, retryable: true, cancellationToken).ConfigureAwait(false));

    // ── webhooks ────────────────────────────────────────────────────────────

    /// <summary>
    /// Verify a Live Chat webhook and return its event (<c>{id, type, channel, created_at, data}</c> — dedupe on <c>id</c>).
    /// HMAC-SHA256 (hex) of <c>"{timestamp}.{nonce}.{raw body}"</c> with the endpoint's <c>whsec_…</c> secret,
    /// in <c>x-nexus-signature</c> / <c>x-nexus-timestamp</c> / <c>x-nexus-nonce</c>.
    /// <paramref name="seenNonce"/> returning true rejects a replay.
    /// </summary>
    /// <exception cref="NexusLiveChatWebhookException">The signature, timestamp or nonce fails.</exception>
    public static JsonObject VerifyWebhook(string rawBody, IEnumerable<KeyValuePair<string, string>> headers, string secret, int toleranceSeconds = 300, Func<string, bool>? seenNonce = null)
    {
        if (string.IsNullOrEmpty(secret)) throw new NexusLiveChatWebhookException("Live Chat webhook: no signing secret configured");
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in headers) h[kv.Key] = kv.Value;
        h.TryGetValue("x-nexus-signature", out var sig);
        h.TryGetValue("x-nexus-timestamp", out var ts);
        h.TryGetValue("x-nexus-nonce", out var nonce);
        if (string.IsNullOrEmpty(sig) || string.IsNullOrEmpty(ts) || string.IsNullOrEmpty(nonce))
        {
            throw new NexusLiveChatWebhookException("Live Chat webhook: missing x-nexus-signature / x-nexus-timestamp / x-nexus-nonce");
        }

        if (!long.TryParse(ts, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - seconds) > toleranceSeconds)
        {
            throw new NexusLiveChatWebhookException($"Live Chat webhook: timestamp outside the {toleranceSeconds}s tolerance");
        }

        var expected = Encoding.ASCII.GetBytes(Hex(HmacSha256(secret, Encoding.UTF8.GetBytes(ts + "." + nonce + "." + (rawBody ?? string.Empty)))));
        var given = Encoding.ASCII.GetBytes(sig!.ToLowerInvariant());
        if (!FixedTimeEquals(expected, given)) throw new NexusLiveChatWebhookException("Live Chat webhook: signature mismatch");
        if (seenNonce != null && seenNonce(nonce!)) throw new NexusLiveChatWebhookException("Live Chat webhook: nonce already used (replay)");
        try
        {
            return JsonNode.Parse(rawBody ?? "{}") as JsonObject ?? new JsonObject();
        }
        catch (JsonException e)
        {
            throw new NexusLiveChatWebhookException("Live Chat webhook: the body is not JSON", e);
        }
    }

    // ── internals ───────────────────────────────────────────────────────────

    private Task<JsonNode?> CallAsync(string method, string path, JsonObject? body, bool retryable, CancellationToken cancellationToken)
    {
        var key = ServerKey;
        var headers = key != null ? new Dictionary<string, string>(StringComparer.Ordinal) { ["x-api-key"] = key } : null;
        return Client.ExecuteMessagingAsync(new NexusRequest(method, Base + path, body, headers, retryable), cancellationToken);
    }

    private static async Task<JsonObject?> AsObject(Task<JsonNode?> call) => await call.ConfigureAwait(false) as JsonObject;

    private static bool Ok(JsonNode? node) => node is JsonObject o && o["ok"] is JsonValue v && v.TryGetValue<bool>(out var ok) && ok;

    private static JsonObject ToObject(IReadOnlyDictionary<string, string> values)
    {
        var o = new JsonObject();
        foreach (var kv in values) o[kv.Key] = kv.Value;
        return o;
    }

    private static string Seg(string value)
    {
        Guard.NotBlank(value, nameof(value));
        return Uri.EscapeDataString(value);
    }

    private static byte[] HmacSha256(string secret, byte[] data)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return hmac.ComputeHash(data);
    }

    private static string Hex(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    private static bool FixedTimeEquals(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        var diff = 0;
        for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }
}

/// <summary>A conversation member: your user id plus an optional profile. A plain string converts to one.</summary>
public sealed class LiveChatMember
{
    /// <summary>A member by your user id (1–128 characters).</summary>
    public LiveChatMember(string userId)
    {
        if (string.IsNullOrEmpty(userId) || userId.Length > 128) throw new ArgumentException("Every member needs a user id of 1–128 characters.", nameof(userId));
        UserId = userId;
    }

    /// <summary>Your user id.</summary>
    public string UserId { get; }

    /// <summary>Display name.</summary>
    public string? Name { get; set; }

    /// <summary>Email (shown to your team in support chats).</summary>
    public string? Email { get; set; }

    /// <summary>Phone.</summary>
    public string? Phone { get; set; }

    /// <summary>An https avatar URL.</summary>
    public string? AvatarUrl { get; set; }

    /// <summary>A member from a user id.</summary>
    public static implicit operator LiveChatMember(string userId) => new LiveChatMember(userId);

    internal JsonObject ToJson()
    {
        var o = new JsonObject { ["userId"] = UserId };
        if (!string.IsNullOrEmpty(Name)) o["name"] = Name;
        if (!string.IsNullOrEmpty(Email)) o["email"] = Email;
        if (!string.IsNullOrEmpty(Phone)) o["phone"] = Phone;
        if (!string.IsNullOrEmpty(AvatarUrl)) o["avatarUrl"] = AvatarUrl;
        return o;
    }
}

/// <summary>A minted chat session.</summary>
public sealed class LiveChatSession
{
    internal LiveChatSession(JsonObject o)
    {
        Raw = o;
        Token = o["token"]?.GetValue<string>() ?? string.Empty;
        ExpiresAt = o["expiresAt"]?.GetValue<string>() is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null;
    }

    /// <summary>The session token — give it to the app (e.g. as a chat ticket).</summary>
    public string Token { get; }

    /// <summary>When it expires (the app renews it through your server).</summary>
    public DateTimeOffset? ExpiresAt { get; }

    /// <summary>The whole response (includes <c>user</c>).</summary>
    public JsonObject Raw { get; }
}

/// <summary>A Live Chat webhook failed verification (signature, timestamp or replayed nonce).</summary>
public sealed class NexusLiveChatWebhookException : Exception
{
    /// <summary>Creates the exception.</summary>
    public NexusLiveChatWebhookException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Inverge.Nexus.AspNetCore;
using Inverge.Nexus.Resources;
using Inverge.Nexus.Tests.Support;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Inverge.Nexus.Tests.Unit;

public class LiveChatTests
{
    private const string Key = "lcw_abcdefghij0123456789";

    private static Dictionary<string, string> Signed(string body, string secret = "whsec_test", string nonce = "n1", long? ts = null)
    {
        var t = (ts ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture);
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var sig = string.Concat(h.ComputeHash(Encoding.UTF8.GetBytes(t + "." + nonce + "." + body)).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        return new Dictionary<string, string> { ["X-Nexus-Signature"] = sig, ["X-Nexus-Timestamp"] = t, ["X-Nexus-Nonce"] = nonce };
    }

    private static List<RecordedRequest> R(RecordingTransport t) => t.Requests.ToList();

    private static JsonObject SettingsOf(string html)
    {
        const string marker = "window.NexusChatSettings = ";
        var i = html.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return new JsonObject();
        var start = i + marker.Length;
        return (JsonObject)JsonNode.Parse(html.Substring(start, html.IndexOf(";</script>", start, StringComparison.Ordinal) - start))!;
    }

    [Fact]
    public async Task UserHash_matches_the_server_and_Identity_carries_the_profile()
    {
        var (client, _) = TestClient.Create(configure: o => o.LiveChatIdentitySecret = "s3cret");
        await using var __ = client;
        Assert.Equal("54a8d0ea0edc9a32c29975c61fda1dbcf65ea76911f7bcfae2b27602fe3dcefb", client.LiveChat.UserHash("client:7"));
        var id = client.LiveChat.Identity("client:7", name: "Ada", email: "ada@example.com");
        Assert.Equal(new[] { "userId", "userHash", "name", "email" }, id.Keys.ToArray());
        Assert.Equal(LiveChatResource.ComputeUserHash("other", "u"), client.LiveChat.Using(identitySecret: "other").UserHash("u"));
    }

    [Fact]
    public async Task Missing_secret_says_where_to_get_it()
    {
        var (client, _) = TestClient.Create();
        await using var __ = client;
        var e = Assert.Throws<InvalidOperationException>(() => client.LiveChat.Using(identitySecret: null).UserHash("u"));
        Assert.Contains("NEXUS_LIVE_CHAT_IDENTITY_SECRET", e.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => LiveChatResource.ComputeUserHash("s", new string('x', 129)));
    }

    [Fact]
    public async Task WidgetScript_escapes_every_value()
    {
        var (client, _) = TestClient.Create();
        await using var __ = client;
        Assert.Equal($"<script src=\"https://nexus.test/lc/widget.js\" data-widget=\"{Key}\" async></script>", client.LiveChat.WidgetScript(Key));
        const string evil = "</script><script>alert(1)</script>";
        var html = client.LiveChat.WidgetScript(Key, new Dictionary<string, string> { ["userId"] = "u", ["userHash"] = "h", ["name"] = evil }, "ar", new Dictionary<string, string> { ["plan"] = "pro' \"x\" & <b>" });
        Assert.DoesNotContain("</script><script>alert", html, StringComparison.Ordinal);
        Assert.Equal(2, html.Split("</script>").Length - 1);
        var s = SettingsOf(html);
        Assert.Equal(evil, (string?)s["identity"]!["name"]);
        Assert.Equal("pro' \"x\" & <b>", (string?)s["attributes"]!["plan"]);
        Assert.Throws<ArgumentException>(() => client.LiveChat.WidgetScript("nxs_x\"><script>"));
    }

    [Fact]
    public async Task Server_calls_use_the_api_field_names_and_the_server_key()
    {
        var replies = new Queue<string>(new[] { """{"token":"lcs_x","expiresAt":"2027-01-01T00:00:00Z"}""", """{"id":"lct_1"}""", """{"seq":9,"events":[],"hasMore":false}""", """{"ok":true}""", """{"id":"lce_1"}""", """{"ok":true}""", """{"ok":true}""" });
        var (client, transport) = TestClient.Create(_ => RecordingTransport.Json(200, replies.Dequeue()), o => o.LiveChatServerKey = "nxs_server");
        await using var __ = client;
        var chat = client.LiveChat;

        var session = await chat.SessionAsync("client:7", name: "Ada", avatarUrl: "https://cdn/a.png");
        Assert.Equal("lcs_x", session!.Token);
        Assert.Equal(2027, session.ExpiresAt!.Value.Year);
        Assert.Equal(("POST", "/partner/livechat/server/sessions"), (R(transport)[0].Method, R(transport)[0].Path));
        Assert.Equal("nxs_server", R(transport)[0].Headers["x-api-key"]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"userId":"client:7","name":"Ada","avatarUrl":"https://cdn/a.png"}"""), R(transport)[0].Json));

        await chat.CreateThreadAsync("group", new LiveChatMember[] { "client:7", new LiveChatMember("pilot:3") { Name = "Sam" } }, externalRef: "order:91", subject: "Order #91", metadata: new Dictionary<string, string>());
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"kind":"group","members":[{"userId":"client:7"},{"userId":"pilot:3","name":"Sam"}],"externalRef":"order:91","subject":"Order #91","metadata":{}}"""),
            R(transport)[1].Json));

        var page = await chat.EventsAsync("lct/../x", after: 4, limit: 20);
        Assert.Equal(9, (int)page!["seq"]!);
        Assert.Equal("/partner/livechat/server/threads/lct%2F..%2Fx/events?after=4&limit=20", R(transport)[2].Path);
        Assert.True(await chat.RemoveMemberAsync("lct_1", "pilot:3"));
        Assert.Equal(("DELETE", "/partner/livechat/server/threads/lct_1/members/pilot%3A3"), (R(transport)[3].Method, R(transport)[3].Path));
        await chat.PostAsync("lct_1", "On its way", data: new Dictionary<string, string> { ["link"] = "app://orders/91" });
        Assert.Matches("^srv_[0-9a-f]{32}$", (string)R(transport)[4].Object["clientId"]!);
        Assert.True(await chat.LogoutAsync("client:7"));
        Assert.Equal("/partner/livechat/server/users/client%3A7/logout", R(transport)[5].Path);
        Assert.True(await chat.EraseAsync("client:7"));
        Assert.Equal("DELETE", R(transport)[6].Method);
    }

    [Fact]
    public async Task Without_a_server_key_the_client_key_is_used_and_bad_input_sends_nothing()
    {
        var (client, transport) = TestClient.Create(_ => RecordingTransport.Json(200, """{"id":"lct_1"}"""));
        await using var __ = client;
        await client.LiveChat.Using(serverKey: null).GetThreadAsync("lct_1");
        Assert.Equal(TestClient.ApiKey, transport.Single().Headers["x-api-key"]);
        await Assert.ThrowsAsync<ArgumentException>(() => client.LiveChat.CreateThreadAsync("support", new LiveChatMember[] { "a", "b" }));
        Assert.Throws<ArgumentException>(() => (LiveChatMember)"");
        await Assert.ThrowsAsync<ArgumentException>(() => client.LiveChat.PostAsync("lct_1", ""));
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task Switched_off_sends_nothing()
    {
        var (client, transport) = TestClient.Create(configure: o => o.Services[NexusServices.LiveChat] = false);
        await using var __ = client;
        Assert.Null(await client.LiveChat.SessionAsync("u"));
        Assert.False(await client.LiveChat.EraseAsync("u"));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public void Webhook_verifies_and_rejects()
    {
        const string body = """{"id":"evt_1","type":"livechat.message","channel":"livechat","data":{}}""";
        var evt = LiveChatResource.VerifyWebhook(body, Signed(body), "whsec_test");
        Assert.Contains((string)evt["type"]!, LiveChatResource.WebhookEvents);

        Assert.Throws<NexusLiveChatWebhookException>(() => LiveChatResource.VerifyWebhook(body.Replace("evt_1", "evt_2", StringComparison.Ordinal), Signed(body), "whsec_test"));
        Assert.Throws<NexusLiveChatWebhookException>(() => LiveChatResource.VerifyWebhook(body, Signed(body), "whsec_other"));
        Assert.Throws<NexusLiveChatWebhookException>(() => LiveChatResource.VerifyWebhook(body, Signed(body, ts: DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 301), "whsec_test"));
        Assert.Throws<NexusLiveChatWebhookException>(() => LiveChatResource.VerifyWebhook(body, new Dictionary<string, string>(), "whsec_test"));
        Assert.Throws<NexusLiveChatWebhookException>(() => LiveChatResource.VerifyWebhook(body, Signed(body), ""));
        var seen = new HashSet<string>();
        LiveChatResource.VerifyWebhook(body, Signed(body, nonce: "r1"), "whsec_test", seenNonce: n => !seen.Add(n));
        var e = Assert.Throws<NexusLiveChatWebhookException>(() => LiveChatResource.VerifyWebhook(body, Signed(body, nonce: "r1"), "whsec_test", seenNonce: n => !seen.Add(n)));
        Assert.Contains("replay", e.Message, StringComparison.Ordinal);
    }

    // ── ASP.NET Core ─────────────────────────────────────────────────────────

    private static string RenderTag(NexusClient client, ClaimsPrincipal user, Action<NexusLiveChatTagHelper>? configure = null, Action<NexusLiveChatOptions>? options = null)
    {
        var o = new NexusLiveChatOptions { WidgetKey = Key, UserIdPrefix = "client:" };
        options?.Invoke(o);
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = user } };
        var tag = new NexusLiveChatTagHelper(client, Options.Create(o), http) { Locale = "ar" };
        configure?.Invoke(tag);
        var output = new TagHelperOutput("nexus-live-chat", new TagHelperAttributeList(), (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        tag.Process(new TagHelperContext(new TagHelperAttributeList(), new Dictionary<object, object>(), "id"), output);
        return output.Content.GetContent();
    }

    private static ClaimsPrincipal SignedIn() => new ClaimsPrincipal(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, "42"), new Claim(ClaimTypes.Name, "Ada <Lovelace>"), new Claim(ClaimTypes.Email, "ada@example.com"),
    }, "test"));

    [Fact]
    public async Task Tag_helper_signs_in_the_current_user_and_leaves_guests_anonymous()
    {
        var (client, _) = TestClient.Create(configure: o => o.LiveChatIdentitySecret = "s3cret");
        await using var __ = client;

        var html = RenderTag(client, SignedIn(), t => t.Attributes["plan"] = "pro");
        var s = SettingsOf(html);
        Assert.Equal("client:42", (string?)s["identity"]!["userId"]);
        Assert.Equal(LiveChatResource.ComputeUserHash("s3cret", "client:42"), (string?)s["identity"]!["userHash"]);
        Assert.Equal("Ada <Lovelace>", (string?)s["identity"]!["name"]);
        Assert.DoesNotContain("<Lovelace>", html, StringComparison.Ordinal);
        Assert.Equal("ar", (string?)s["locale"]);
        Assert.Equal("pro", (string?)s["attributes"]!["plan"]);

        Assert.Null(SettingsOf(RenderTag(client, new ClaimsPrincipal(new ClaimsIdentity())))["identity"]);
        Assert.Null(SettingsOf(RenderTag(client, SignedIn(), t => t.Identity = false))["identity"]);
        var custom = SettingsOf(RenderTag(client, SignedIn(), options: o => o.Identify = u => new NexusLiveChatUser { UserId = "member:" + u.FindFirst(ClaimTypes.NameIdentifier)!.Value, Phone = "+964" }));
        Assert.Equal("member:42", (string?)custom["identity"]!["userId"]);
        Assert.Equal(string.Empty, RenderTag(client, SignedIn(), options: o => o.WidgetKey = null));
    }

    [Fact]
    public async Task VerifyAsync_reads_the_raw_body_and_refuses_replays()
    {
        var services = new ServiceCollection().AddNexusLiveChat(o => o.WebhookSecret = "whsec_test").BuildServiceProvider();
        const string body = """{"id":"evt_9","type":"livechat.rated"}""";

        HttpRequest Request(Dictionary<string, string> headers, string content = body)
        {
            var ctx = new DefaultHttpContext { RequestServices = services };
            ctx.Request.Method = "POST";
            ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(content));
            foreach (var kv in headers) ctx.Request.Headers[kv.Key] = kv.Value;
            return ctx.Request;
        }

        var evt = await NexusLiveChatWebhook.VerifyAsync(Request(Signed(body, nonce: "asp-1")));
        Assert.Equal("livechat.rated", (string?)evt["type"]);
        await Assert.ThrowsAsync<NexusLiveChatWebhookException>(() => NexusLiveChatWebhook.VerifyAsync(Request(Signed(body, nonce: "asp-1"))));
        await Assert.ThrowsAsync<NexusLiveChatWebhookException>(() => NexusLiveChatWebhook.VerifyAsync(Request(Signed(body, "whsec_x", nonce: "asp-2"))));
    }
}

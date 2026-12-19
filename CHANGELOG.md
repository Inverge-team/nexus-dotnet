# Changelog

All notable changes to the Nexus .NET SDK are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/) and the project uses
[semantic versioning](https://semver.org/).

## [1.0.0-rc.14] — 2026-12-19
### Added — Live Chat
- `client.LiveChat`: `UserHash` / `Identity` for signed-in users,
  `WidgetScript` (the website widget's embed code, every value escaped), and —
  with an API key granted Live Chat server access — `SessionAsync`,
  `CreateThreadAsync` / `DirectAsync`, `GetThreadAsync`, `EventsAsync`,
  `AddMemberAsync` / `RemoveMemberAsync`, `PostAsync` (retry-safe client id),
  `LogoutAsync`, `EraseAsync`; `Using(identitySecret, serverKey)`.
  `NexusOptions.LiveChatIdentitySecret` / `LiveChatServerKey`
  (`NEXUS_LIVE_CHAT_IDENTITY_SECRET` / `NEXUS_LIVE_CHAT_SERVER_KEY`, or the
  `Nexus` configuration section). `LiveChatResource.VerifyWebhook`.
- ASP.NET Core: `AddNexusLiveChat(...)`, the `<nexus-live-chat />` tag helper
  (signed in as the current user), `MapNexusLiveChatWebhook(...)` and
  `NexusLiveChatWebhook.VerifyAsync(request)` (signature, window, replays).
- `NEXUS_LIVE_CHAT_ENABLED` switch (`NexusServices.LiveChat`).

## [1.0.0-rc.13] — 2026-11-23

### Added — Messaging forwards your end user's IP
- `Verifications.StartAsync` and sends with `MessageClass = "otp"` send the
  request's client IP as `X-Client-IP`, for the per-IP rate limit. `UseNexus()`
  binds `HttpContext.Connection.RemoteIpAddress` (put `UseForwardedHeaders()`
  first behind a proxy); it flows into `Task.Run`. For queued jobs, carry
  `NexusClientIp.Current` and wrap the work in `NexusClientIp.Use(ip)`.
- `StartVerification.ClientIp` overrides it. `NexusClientIp.Enabled = false` or
  `NEXUS_FORWARD_CLIENT_IP=false` turns it off. Private and proxy addresses are
  never sent.

## [1.0.0-rc.12] — 2026-11-22

### Changed — Live Activities are delivered asynchronously
- `StartAsync` / `UpdateAsync` / `EndAsync` (resource and builder) are accepted
  at once (HTTP 202) and Nexus delivers them in the background — per-push
  timeouts, retries, strict order per activity — so a call never waits on Apple
  or Google and no longer times out when they're slow. `LiveActivityResult` now
  carries `Accepted`, `JobId`, `ActivityId`, `Status`; its device counts
  (`Ios`, `Android`, `IosTargets`, `IosWarning`, `Total`) are `[Obsolete]` and
  always empty.

### Added
- `LiveActivities.GetJobAsync(jobId)` → `LiveActivityJob`: `Status`,
  `Attempts`, `LastError`, and the devices reached (`Ios`, `Android`, `Total`,
  `IosTargets`, `IosWarning`).

### Fixed
- A repeated start for an activity a user already has now updates it instead
  of starting a second one, so retrying a start is safe.

## [1.0.0-rc.11] — 2026-11-22

### Added
- **Billing suspension stops all calls.** After one `402 billing_suspended` a
  client sends nothing for the pause the API asks for (`details.retryAfterSeconds`,
  default 5 minutes): telemetry is dropped, other calls throw
  `NexusBillingSuspendedException` with `IsLocal` (and `RetryAfter`) without a
  request. When the pause ends one probe goes out; a refusal starts a new pause,
  success resumes. `NexusClient.ResetBillingSuspension()` lifts it at once.
- `NexusDeliveryFailure.Is(exception)`; `Errors.CaptureExceptionAsync` (and so
  the ASP.NET Core middleware and the logger bridge) never reports the SDK's own
  failure to reach Nexus.

### Changed
- Telemetry (`Events`, `Logs`, `Errors`, Telescope, replay) returns its neutral
  value instead of throwing while suspended.
- A `402 insufficient_balance` (empty Messaging wallet) is a plain
  `NexusApiException`, no longer `NexusBillingSuspendedException`.

## [1.0.0-rc.9] — 2026-11-06

### Added
- **Scheduled push**: `SendAt(DateTimeOffset?)`, `ScheduleAsync(at)` and `Name()` on
  `PushNotificationBuilder`; `PushSendResult.IsScheduled` / `ScheduledId` /
  `ScheduledAt`. `Push.ScheduledAsync(id)` and `Push.CancelScheduledAsync(id)`
  return the new `PushScheduledSend`.
- **`When()` / `Unless()`** on the push builder: `When(bool, then, otherwise)` and
  `When<T>(value, (p, v) => …, otherwise)` (null, false, zero, "" and empty
  collections are falsy).
- **Per-language push**: `Title(IReadOnlyDictionary<string, string>)` /
  `Body(IReadOnlyDictionary<string, string>)` and `DefaultLanguage(lang)`; each
  device gets its language's, empty translations fall back to the default
  language (else `en`, else the first given).

### Changed
- `Body(null)` / `Image(null)` leave the field unset.

## [1.0.0-rc.8] — 2026-11-04

### Added
- `StartVerification.Channels` / `WhatsAppTemplate` / `WhatsAppLanguage`: codes now go out on
  the cheaper of WhatsApp and Telegram for the number first (the API's
  new default); `Channels` sets the order.
- **Messaging** — send on WhatsApp, Telegram, SMS and the other channels from
  your backend. `client.Messaging.SendAsync(new SendMessage(channel, to) { Body
  | Template + Variables | Content })`, `GetAsync`, `EventsAsync`,
  `UploadMediaAsync` (WhatsApp) and `UploadTelegramFileAsync` (bytes or a
  path); OTP codes over Telegram with SMS fallback via
  `client.Messaging.Verifications.StartAsync/CheckAsync/GetAsync/CancelAsync`.
  Typed results (`MessageSendResult`, `MessageInfo`, `MessageEvent`,
  `MessagingUpload`, `Verification`), each with `Raw`.
  - Every send carries an `Idempotency-Key` (generated, or `IdempotencyKey`),
    so it is retried safely; verification start/check are never retried.
  - Always direct and always throwing (`NexusApiException.Code`), whatever the
    dispatcher or `Silent` — a failed send must not look sent. Not on
    `INexusClient`, so existing implementers keep compiling.
  - New switch `NexusServices.Messaging` / `NEXUS_MESSAGING_ENABLED`.
  - `NexusRequest` can carry a raw body (`RawBody` + `ContentType`) for uploads.

## [1.0.0-rc.7] — 2026-10-28

### Added
- **Nexus DocStore** — the document database, in `Inverge.Nexus.DocStore`.
  `client.DocStore()` (service key from `NEXUS_DOCSTORE_SERVICE_KEY` or the
  argument — rules bypassed) and `.AsUser(jwt)` (security rules apply).
  - `Collection(name).Doc(id).GetAsync/SetAsync/UpdateAsync/DeleteAsync`,
    `AddAsync`, immutable queries (`Where`, `Filter.Or/And/Not/Related`,
    `OrderBy`, `Limit`, `StartAfter`, `Select`, `Expand`, `Search`, `AsOf`,
    `WithCount`, `GetAsync`, `CountAsync`, `AggregateAsync` with group-by).
  - `FieldValue.Increment / Multiply / Minimum / Maximum / ArrayUnion /
    ArrayRemove / ArrayPush / ServerTimestamp / Delete / Merge`.
  - `Batch()`, `RunTransactionAsync` (optimistic, retried on a race),
    `ifVersion` preconditions, `HistoryAsync`, `RestoreAsync`, whole-collection
    `RestoreAsync(asOf, dryRun)`.
  - `ChangesAsync` / `WatchChangesAsync(handler, since)` — resumable change stream.
  - `DeployCollectionAsync` — collections as code.
  - `DocStoreWebhook.Verify` for DocStore trigger webhooks.
  - New `NexusConflictException` (409, `IsPreconditionFailed`) and
    `NexusServiceDisabledException`. DocStore calls always throw (also with
    `Silent`) and bypass the background dispatcher. New service switch
    `NexusServices.DocStore` / `NEXUS_DOCSTORE_ENABLED`.

### Changed
- A `429` whose error code is `usage_limit_exceeded` (a usage limit set in the
  console was reached) is thrown at once instead of retried — waiting cannot
  lift it before next month. Other `429`s still back off and retry.

## [1.0.0-rc.6] — 2026-10-27

### Added
- **Telescope: ignore response statuses.** `TelescopeOptions.IgnoreStatuses`
  (`"200"`, `"3xx"`, `"401-403"`; or `NEXUS_TELESCOPE_IGNORE_STATUSES=200,304`):
  a request answered with a matching status is never sent, together with every
  entry it recorded. Merged with the list set in the console (Telescope →
  Settings), which the SDK now also applies before sending.
  `NexusTelescope.IgnoresStatus(status)`.

## [1.0.0-rc.5] — 2026-10-27

### Added
- **Nexus Shield** — `client.Shield.VerifyRequestAsync(headers, method, url,
  body, resource)` / `VerifyAsync(token, proof, method, url, resource,
  bodyHash)`: verify that a request comes from your genuine app on a real
  device. Reads `X-Nexus-Shield` + `DPoP`, binds the raw body
  (`ShieldResource.BodyHash`), returns a `ShieldVerdict` (`Allowed`, `Reason`,
  `Score`, `Level`, `Providers`, `DeviceId`, …). Replay protection, blocked
  devices and the resource's console policy are applied by Nexus. Never
  retried (a retry would see its own proof as replayed).
- Service switch `NexusServices.Shield` / `NEXUS_SHIELD_ENABLED`.

## [1.0.0-rc.4] — 2026-10-25

### Added

- **`Inverge.Nexus.Telescope`** (new package, net8/net9) — Nexus Telescope request
  journeys built on `System.Diagnostics.Activity`: ASP.NET Core requests, message
  consumers (MassTransit, Azure SDK) and your own `RunAsync(...)` jobs/commands are
  units of work; HttpClient calls (W3C propagation), EF Core / SqlClient queries
  with parameters, Npgsql and any other Activity become entries; an ILogger
  provider records log lines. `services.AddNexusTelescope()`; spans with
  `telescope.Span(...)`; tail sampling and console settings.
- **`app.UseNexusTelescope()`** in `Inverge.Nexus.AspNetCore` — adds the request
  details (route pattern, headers, bodies, user, unhandled exceptions as 500).
- `NexusServices.Telescope` (`NEXUS_TELESCOPE_ENABLED`).

## [1.0.0-rc.3] — 2026-10-22

### Added

- **Switch services off without removing code** — every service is on by default;
  `NEXUS_<SERVICE>_ENABLED=false` / `NEXUS_ENABLED=false`, or
  `NexusOptions.Services[...] = false` / `Enabled = false`, or
  `"Nexus": { "Services": { ... } }` in configuration. Off wins. A switched-off
  service makes no request and never throws (even without `Silent`), events/logs
  aren't buffered, the realtime socket doesn't connect.
  `NexusClient.IsServiceEnabled`, `NexusServices` constants.

## [1.0.0-rc.2] — 2026-10-21

### Added

- **Live Activity templates.** `LiveActivities.Template(key, activityId)` starts an
  activity from a template designed in the Nexus console (or an inline design) and
  sends only data; the mobile SDKs render it on iOS + Android in each device's
  language. New builder setters `Step`, `EtaAt`, `Eta`, `Value`/`Values`,
  `Canceled`, `Done`, `Data`, plus `Lang` / `Alert` for the start; updates and ends
  send partial `data` the server merges. Plain methods `StartTemplateAsync`,
  `UpdateDataAsync`, `EndWithDataAsync`. `LiveActivityResult` gains `IosTargets` /
  `IosWarning`. The existing `EndAsync` signature is unchanged.

## [1.0.0-rc.1] — 2026-10-04

First published version. Full coverage of the Nexus partner API from .NET.

Shipped as a release candidate deliberately: the 134 tests all run against a fake
transport or a loopback HTTP server, so no call in this package has yet been made
against the live Nexus API. The wire contract was written from the backend's
`partner*.controller.ts` files rather than transcribed from another SDK, but that is
a careful reading, not a verification. 1.0.0 follows once an rc has been exercised
against a real environment.

### Added

- **`Inverge.Nexus`** — `NexusClient` / `INexusClient` covering sessions, events,
  logs, errors, feature flags, Remote Config, realtime rooms, deep links, surveys,
  push, in-app messages, Live Activities, session replay, and Voice
  (sessions/legs/IVR/transfer/conference/presence/quality/recordings). No
  third-party dependencies on net8.0 or net9.0.
- **Target frameworks** — net8.0, net9.0 and netstandard2.0, so .NET Framework
  4.6.2+ deployments are reachable.
- **Ambient context** — `NexusContext` on `AsyncLocal<T>`: bind identity, session,
  device and scope properties once at the edge of a request and everything captured
  underneath inherits them. Resolution order is options → ambient → per-call.
- **Buffered ingest** — events and log lines batch on a background loop, grouped by
  identity, with a bounded queue that drops and counts rather than growing memory,
  and a flush on dispose.
- **`Inverge.Nexus.Extensions.Logging`** — `services.AddNexus()` bound to
  `IConfiguration` and `IHttpClientFactory`, a `NexusLoggerProvider` that forwards
  `ILogger` records to Nexus logs (and records carrying an exception to error
  monitoring), the SDK's own diagnostics routed to `ILogger`, and an
  `IHostedService` that flushes on shutdown.
- **`Inverge.Nexus.AspNetCore`** — middleware that binds the request's identity,
  route, device and country, and reports unhandled exceptions before rethrowing
  them unchanged.
- **`Inverge.Nexus.Realtime`** — a Socket.IO listener with automatic re-join after
  a reconnect, since server-side room membership does not survive one.
- **Typed errors** — `NexusException` and friends carrying status, code and
  details, including a dedicated `NexusBillingSuspendedException` for the 402 the
  data plane returns while an organisation's invoices are unpaid.
- **Retries** — exponential backoff with jitter and `Retry-After`, applied per
  endpoint rather than per verb: ingest and reads are retried; push sends, voice
  legs, realtime emits and survey responses never are.
- **Fluent builders** — `Push.Notification()` and `LiveActivities.Activity()`, both
  refusing to send without a title or an audience.
- **Typed results with the raw payload attached**, so a field the server adds does
  not need an SDK upgrade.
- Trim- and native-AOT-compatible core, with the one reflection path (serializing a
  caller's POCO) documented and avoidable.
- XML documentation on every public member; 119 tests.

### Notes

- The `nxs_…` API key format and the `/partner/*` surface match the Python, PHP,
  TypeScript and Flutter SDKs.
- `Inverge.Nexus.Realtime` pins `SocketIOClient` to the 3.1 line. Version 4 depends
  on `Microsoft.Extensions.Logging` 10.x, which would push out-of-band 10.x
  assemblies onto every .NET 8 consumer of an optional package.

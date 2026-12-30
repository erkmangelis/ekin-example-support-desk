# Support desk: an Ekin example

A help desk sold to small companies as a service, built with [Ekin](https://getekin.dev) 1.5.0 as
an example and a lab test of the template. Each company gets its own desk: customers write in from
a public help page without an account and follow their request through a private link; agents,
admins and owners work one shared queue with internal notes, attachments, assignment, priorities
and live updates. Companies pay per seat on Free, Team or Business plans through a simulated
payment provider. The sample companies, Northwind Cloud and Brightlane Hardware, are made up.

What it had to do: [docs/needs.md](docs/needs.md). What fit in Ekin and what did not:
[docs/findings.md](docs/findings.md).

![The agents' queue](docs/screenshots/agent-queue.png)

## Try it

With [Docker Desktop](https://www.docker.com/products/docker-desktop/) running, from this folder:

```bash
docker compose -f compose.demo.yaml up --build
```

Open <http://localhost:8080>. The first build takes a few minutes. Every browser tab gets its own
copy of the sample desks (its own PostgreSQL database): open requests as a customer, sign in as any
sample agent in one click, reply, assign, pay for a plan with the test card 4242 4242 4242 4242, and
close the tab to start fresh. Nobody sees what anyone else typed. Emails do not go out; the
**Emails** button in the top bar shows what was sent, with working links. Stop with `Ctrl+C`;
nothing is kept. Port 8080 taken? `DEMO_PORT=8090 docker compose -f compose.demo.yaml up --build`.

| | |
| --- | --- |
| ![A customer writes in](docs/screenshots/help-page.png) | ![The customer's private link](docs/screenshots/customer-ticket.png) |
| ![An agent works a ticket](docs/screenshots/agent-ticket.png) | ![Plans and the simulated payment](docs/screenshots/billing.png) |

## How it was made

```bash
ek new SupportDesk --auth identity --db postgres --email smtp --jobs hangfire --storage s3 \
  --realtime --tenancy shared --billing plans --agents claude
```

The first commit is that output, untouched, so `git diff` from it shows everything added for the
desk. Why each option: [docs/findings.md](docs/findings.md#the-command-and-why). The desk lives in
`src/SupportDesk.Api/Features/Desk/`, the simulated payments in
`src/SupportDesk.Api/Features/Billing/SimulatedPayments.cs`, the web app in `web/` and the
demo-only parts in `src/SupportDesk.Api/Demo/` and `web/src/demo/`. The slim bar on top of the app
is demo-only; it tells the same story inside the app and can be hidden.

## Develop

The rest of this file is Ekin's own guide to the generated API, kept as it came, with the desk in
place of Ekin's notes example. Build the web app once with `cd web && npm ci && npm run build`
(or run `npm run dev` beside the API for hot reload).

### Run it

```bash
cp .env.example .env                 # set MSSQL_ACCEPT_EULA=Y and MSSQL_SA_PASSWORD
docker compose up -d db
dotnet user-secrets set ConnectionStrings:Default "Server=localhost;Database=app;User Id=sa;Password=<the same password>;TrustServerCertificate=True" --project src/SupportDesk.Api
dotnet run --project src/SupportDesk.Api
```

Open <http://localhost:5080/scalar> for the API reference. Health: `/health/live` and `/health/ready`.
[docs/api.md](docs/api.md) covers paging, filtering, concurrent edits and safe retries, and
[docs/background-work.md](docs/background-work.md) covers work that runs outside requests.
[docs/files.md](docs/files.md) covers uploads, downloads, signed links and file cleanup; run
`docker compose up -d storage` and set the storage keys in user secrets first.
[docs/realtime.md](docs/realtime.md) covers SignalR, server-sent events and WebSockets.
[docs/outbound-http.md](docs/outbound-http.md) covers calling other services safely.
[docs/tenancy.md](docs/tenancy.md) covers organizations, invitations, the organization header, how
each organization's data is kept apart and each organization's settings, and
[docs/compliance.md](docs/compliance.md) the audit history, suspension, data export, deletion and
approvals.
[docs/billing.md](docs/billing.md) covers plans, feature gates and quotas, and paying for a plan.
[docs/analyzers.md](docs/analyzers.md) covers the project's own code rules (EK0001 and on).
[docs/localization.md](docs/localization.md) covers answering in English, Turkish or another language,
and [docs/feature-flags.md](docs/feature-flags.md) turning features on and off without a deploy.

### Sign in

1. `POST /v1/auth/register` with `{ "email": "...", "password": "..." }`. A password needs 12
   characters or more, with a lower-case and an upper-case letter, a digit and a symbol (Identity's
   rules, set in `Features/Auth/AuthSetup.cs`), and must not be in a known data breach.
2. In Development the confirmation link is written to the console log. Open it.
3. `POST /v1/auth/login` returns an access token and a refresh token. Send `Authorization: Bearer <accessToken>`.
4. `POST /v1/auth/refresh` with the refresh token when the access token expires (after 60 minutes).

Two-factor sign-in with an authenticator app is built in: `POST /v1/auth/manage/2fa` returns a
shared key for the app, and the same endpoint with `{ "enable": true, "twoFactorCode": "..." }`
turns it on and returns recovery codes. After that, `/login` needs `twoFactorCode` or
`twoFactorRecoveryCode` as well.

Passkeys: a signed-in user calls `POST /v1/auth/passkeys/creation-options`, passes the result to
`navigator.credentials.create()`, and posts the credential to `POST /v1/auth/passkeys`. To sign in,
`POST /v1/auth/passkeys/request-options`, `navigator.credentials.get()`, then
`POST /v1/auth/passkeys/login`. Send cookies on both calls of each pair. If the frontend and the API
are on different hosts of one site, set `Passkeys:ServerDomain` to the site (for example `example.com`).

Browser frontends on the same site (for example a Next.js app on `app.example.com` calling
`api.example.com`) should use a cookie session instead of tokens:

1. `POST /v1/auth/login?useCookies=true`. The session cookie is HttpOnly, Secure, SameSite=Strict.
2. `GET /v1/auth/antiforgery`, then send its `token` in the `X-CSRF-TOKEN` header on every
   POST, PUT, PATCH and DELETE. Requests made with the cookie and without the token get 400.
3. `POST /v1/auth/logout` ends the session.

If the frontend calls the API from another origin, list it in `Cors:AllowedOrigins` and set
`Cors:AllowCredentials` to `true`. A frontend that proxies the API under its own origin needs neither.

Account security: passwords found in data breaches are refused; `GET /v1/auth/sessions` lists the
signed-in devices and `DELETE /v1/auth/sessions/{id}` ends one; changing the email, two-factor
settings, passkeys or API keys more than five minutes after signing in answers 403
`reauthentication_required` until the client posts the password to `POST /v1/auth/reauthenticate`.
Outside Development the app needs `DataProtection:Certificate`
(`bash scripts/dataprotection-certificate.sh`). Security events go to the `SupportDesk.Security` log
category. All of it: [docs/account-security.md](docs/account-security.md).

To get the sample desks and their agents (`maya@northwind.example` and others), set a password in user secrets before
the first run: `dotnet user-secrets set DevelopmentSeed:UserPassword "<password>" --project src/SupportDesk.Api`.


### Email

In Development, email is written to the console log (`Email:Transport` is `Log`). To see real
messages, start Mailpit and point the app at it, then open <http://localhost:8025>:

```bash
docker compose --profile mail up -d mailpit
dotnet user-secrets set Email:Transport Smtp --project src/SupportDesk.Api
dotnet user-secrets set Email:Smtp:Host localhost --project src/SupportDesk.Api
dotnet user-secrets set Email:Smtp:Port 1025 --project src/SupportDesk.Api
dotnet user-secrets set Email:Smtp:Security None --project src/SupportDesk.Api
```

In production, set `EMAIL_FROM` and the `SMTP_*` values in `.env`. The messages themselves live in
`src/SupportDesk.Api/Infrastructure/Email/EmailTemplates.cs`.

### Roles and permissions

Endpoints check permissions; roles grant them. `src/SupportDesk.Api/Features/Auth/Permissions.cs`
lists both: `admin` can do everything, `auditor` can read everything. Admin endpoints live under
`/v1/admin`, for example `GET /v1/admin/organizations`.
The roles are seeded by the migrations. Admins change a user's roles with
`PUT /v1/admin/users/{id}/roles`; the change applies from the user's next sign-in. To make the first
admin, add the role in the database:

```sql
INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
SELECT u."Id", r."Id" FROM "AspNetUsers" u, "AspNetRoles" r
WHERE u."NormalizedEmail" = upper('you@example.com') AND r."Name" = 'admin';
```

The development seed user `dev@example.com` is an admin.

### API keys

Scripts and other services call the API with a key instead of a user session. A signed-in user
creates one, and the response shows the key once:

```http
POST /v1/api-keys
{ "name": "Nightly export", "scopes": ["files:read"], "expiresInDays": 90 }
```

Send it as the `X-Api-Key` header. A key acts as its owner but only within its scopes
(`files:read`, `files:write`; the desk itself takes no keys), and it never reaches `/v1/api-keys` or `/v1/admin`. Only a SHA-256
hash is stored. `POST /v1/api-keys/{id}/rotate` issues a replacement and keeps the old key working
for `overlapHours` (default 0), and `DELETE /v1/api-keys/{id}` revokes it.
A key carries its owner's roles, so an endpoint whose policy also asks for a permission
(`AddUserOrKeyPolicy(name, scope, permission)`) takes the key only while its owner holds that
permission, and a locked-out owner's keys stop working.

### Profile and preferences

`GET /v1/me` returns the signed-in user's id, email, roles, permissions and profile, so a frontend
can shape its UI in one call. `PUT /v1/me/profile` replaces the profile: `displayName`, `timeZone`
(IANA, such as `Europe/Istanbul`), `locale` (such as `tr-TR`) and `theme` (`system`, `light` or
`dark`). Users without a saved profile get UTC, `en` and `system`.

## Test it

```bash
dotnet build
dotnet format --verify-no-changes
dotnet test
```

Integration tests start throwaway SQL Server and RustFS containers with Testcontainers, so Docker must be running.
CI (`.github/workflows/ci.yml`) runs the same commands with warnings as errors, then starts the
container and runs the k6 load test in `loadtest/` against it ([docs/load-testing.md](docs/load-testing.md)).
`.github/workflows/security.yml` and `codeql.yml` check for vulnerable packages, leaked secrets
and code flaws ([docs/security-scanning.md](docs/security-scanning.md)).

## Layout

```text
src/SupportDesk.Api/
  Program.cs              composition root
  Infrastructure/         options, ProblemDetails, OpenAPI, rate limits, CORS, security headers, telemetry,
                          health, languages, feature flags
  Infrastructure/Idempotency/  Idempotency-Key handling for retried writes
  Infrastructure/Http/    clients for other services: timeouts, retries, allowed hosts
  Infrastructure/Jobs/    background work: the scoped background loop and Hangfire jobs
  Infrastructure/Email/   email transports (SMTP, development log) and message templates
  Infrastructure/Storage/ private S3-compatible object storage and signed links
  Common/                 shared types: paging, sorting, record metadata, soft delete
  Resources/              messages in English (Messages.resx) and Turkish (Messages.tr.resx)
  Features/Desk/          the help desk: tickets, messages, attachments, customer links, emails, sample data
  Demo/                   demo-only: a database per visitor, the inbox, sample sign-in
  Features/Realtime/      SignalR hub, server-sent events and the WebSocket protocol
  Features/Files/         uploads (API, signed links, tus), checks, thumbnails, downloads, cleanup
  Features/Tenancy/       organizations, memberships, invitations, settings and the request's organization
  Features/Billing/       plans, entitlements, usage counters, subscriptions and the payment provider
  Features/Auth/          ASP.NET Core Identity setup and email senders
  Data/                   AppDbContext, entity configuration, audit interceptor, migrations, development seed
  Features/Audit/         audit history endpoints
src/SupportDesk.Analyzers/  the project's own code rules, with code fixes in SupportDesk.Analyzers.CodeFixes
tests/SupportDesk.Api.UnitTests/
tests/SupportDesk.Api.IntegrationTests/
tests/SupportDesk.Analyzers.Tests/
loadtest/                 k6 load test
```

Add a feature as a new folder under `Features/` with its own endpoints, contracts and storage, and
register it in `Program.cs` the way the desk is.

## Ship it

`docker compose up -d --build` runs the production image locally. [docs/deployment.md](docs/deployment.md)
covers the Raspberry Pi or VPS setup with HTTPS through a Cloudflare Tunnel.
[docs/database.md](docs/database.md) covers migrations, the migration bundle and backups, and
[docs/dapper.md](docs/dapper.md) hand-written SQL for a hot read path.

## Secrets

Nothing secret lives in the repository. Development uses user secrets; containers read environment
variables from `.env`, which git ignores. The app refuses to start when a required setting is
missing or invalid.

## Update from the template

`template-origin.json` records the template version and options this project was generated with.
With the [`ek` tool](https://github.com/erkmangelis/dotNET-Template/blob/main/docs/cli.md), run
`ek update` on a clean git working tree to take a newer template version's changes: it merges them
into your files, marks conflicts for review and never overwrites what you changed.

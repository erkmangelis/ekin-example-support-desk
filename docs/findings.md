# Findings: building the support desk with Ekin 1.5.0

This app is the second lab test of [Ekin](https://getekin.dev): a help desk sold to small companies
as a service, built from `ek-api` and taken as far as a first paying customer could use it. The
needs were written first ([needs.md](needs.md)), before looking at Ekin's options, so the project
decided and the template had to fit. Below is what fit, what was missing, what was in excess and
what was confusing.

Findings marked **(repeat)** also came up in the first example,
[booking](https://github.com/erkmangelis/ekin-example-booking/blob/main/docs/findings.md). Two
different apps hitting the same thing makes those the strongest candidates for the next Ekin release.
Demo-only machinery is kept apart at the end, so it counts neither for Ekin nor against it.

## The command and why

```bash
ek new SupportDesk --auth identity --db postgres --email smtp --jobs hangfire --storage s3 \
  --realtime --tenancy shared --billing plans --agents claude
```

| Option | Why |
| --- | --- |
| `--tenancy shared` | Many companies, each with its own team and tickets, in one database. One person (a contractor) may work for two companies. |
| `--billing plans` | Free, Team and Business plans with seat, ticket and storage limits. |
| `--auth identity` | Agents sign in with email and password. Customers never get an account. |
| `--db postgres` | Many companies writing at once, and case-insensitive search (`ILIKE`). |
| `--storage s3` | Screenshots and logs on tickets, kept out of the database. |
| `--realtime` | New tickets and replies show up for every agent at once. |
| `--jobs hangfire` | Emails after the request, sent once even on a retry; solved tickets close themselves after 7 days. Durable, because several app instances would share it. |
| `--email smtp` | Customers get their link and every reply by email. |
| `--agents claude` | The build was done by an AI agent, and the project's AGENTS.md rules are part of what was tested. |
| Left at none | Cache, search, AI, media, messaging, documents: not needed for a first version. |

## Fine: what fit without a fight

- **Generation and the green start.** 283 files, about 25,000 lines of C#, 382 tests (381 passing,
  one skipped by design) out of the box.
- **Tenancy.** The named `Tenant` query filter and `AuditableEntityInterceptor` kept every desk's
  tickets apart without one `Where(OrganizationId == …)` in the desk code. `TenantContext.Enter`
  made the public help page, the customer link and the hourly auto-close job (which looks across
  desks with `IgnoreQueryFilters([TenantFilter.Name])`, then enters each) straightforward.
- **Entitlements.** `Entitlements.TryUseAsync(Meters.Tickets)` before opening a ticket and
  `ReleaseAsync` when a file is refused gave a race-safe monthly quota; `RequireEntitlement` gated
  the CSV export. New meters (`tickets`, `storage`) were one line each.
- **Files.** `FileProcessor` and `FileSignatures` decided types from the bytes and kept storage keys
  out of client hands, so customer uploads on a public form were safe without extra work.
- **Jobs.** `IJobQueue` plus `JobIdempotency.RunOnceAsync` made "each email once, even if the job
  runs twice" a one-liner. Hangfire survived a restart in the tests as promised.
- **Data export and deletion.** Tenant-owned tables (tickets, messages, attachments, help desks)
  went into the organization export and the erase by themselves.
- **Organizations, invitations, roles.** Owner, admin and member mapped straight onto owner, admin
  and agent. Invitations and seat counting (`members` meter) needed nothing new.
- **Sign-up open by default.** Right for SaaS: a new company signs up and starts a desk. This is the
  opposite of booking, where it had to be closed, which argues for a setting rather than a default.
- **AGENTS.md as guard rails.** The rules (ProblemDetails with codes, 404 for another tenant's data,
  `TimeProvider`, `[LoggerMessage]`) were right for this app and kept the code consistent.

## Missing: what had to be built by hand

1. **Erasing an organization fails when one tenant table references another.** `DataDeletion`
   deletes tenant-owned tables in name order. `StoredFile` ("Files") comes before
   `TicketAttachment`, so with a `Restrict` foreign key from attachments to files the erase failed
   and was retried forever ("Could not erase organization …"). Only an integration test caught it.
   The fix here was `Cascade`, but any app with a link table between two tenant tables meets this.
   Suggest deleting in dependency order (EF Core's model knows the foreign keys) or documenting the
   rule in `docs/compliance.md`.
2. **No way to keep a secret out of the audit or the export.** The audit records every property of
   an `IAudited` entity, so a ticket's link hash went into the history. A `[NotAudited]` attribute
   was added to the interceptor. The organization export still writes rows "as stored", including
   the hash and the data-protected copy of the link. Suggest one attribute that both the audit and
   the export honour.
3. **Real-time has no organization audience.** `AppEvent` goes to one user or, with a null user, to
   everyone on the server: across every tenant. A desk event had to be sent to each member in turn
   (`DeskEvents`). Suggest `AppEvent.ForOrganization(id)` with a SignalR group per organization.
4. **Anonymous people have no place.** Customers have no account, so they get no live events (their
   page polls), `StoredFile.OwnerId` wanted a user id (customers got `customer:<ticket>`), and the
   anonymous idempotency scope is shared by everyone. **(repeat)** Booking needed the same public,
   accountless pattern: a tight per-address rate limit, a secret link stored hashed, 404 for a wrong
   link. Suggest a documented "public form and secret link" recipe, or a small helper for it.
5. **Plans have no price, and there is no offline payment provider.** `PlanOptions` has features
   and limits but no price, so a pricing page cannot be built from it; `PricePerSeat` was added.
   `--billing plans` has no checkout at all and `stripe`/`iyzico` need real sandbox accounts, so a
   demo or a test cannot take a payment. A simulated provider (checkout, payment page, a signed
   event delivered by a job, renewals) was written. Suggest a `simulated` billing provider in Ekin
   for demos and tests.
6. **Member lists have no names.** `MemberResponse` carries a user id, role and join date. An
   assignee picker needs names and emails, so a team endpoint joining profiles was written.
7. **Invitation emails carry a code, not a link.** The invitee has to copy a token. A SaaS invite
   is normally one link that signs up or signs in, then joins.
8. **Creating an organization has no hook.** A desk is an organization plus a `HelpDesk` row, made
   together. Ekin's `POST /v1/organizations` cannot be extended, so `POST /v1/desks` does both in one
   transaction.
9. **Multipart forms skip validation.** The built-in validation runs on JSON bodies. The help page
   form (fields and files in one multipart request) was validated by hand with
   `Validator.TryValidateObject`.
10. **Email layout.** **(repeat)** `EmailTemplates` renders one paragraph per line; ticket emails
    (who wrote, the message, a button) needed their own layout class again.
11. **Front-end hosting.** **(repeat)** Ekin still has no path to serve a web app: the static files,
    the SPA fallback, a CSP for app pages and the Node stage in the Dockerfile were copied over
    from booking. Copying it also showed a gap in booking's version: the SPA fallback answered
    `/v2/anything` with the web page instead of 404; here every `/v{n}` path is the API's.
12. **CI's container job fails on a fresh `--email smtp` project.** **(repeat)** `ci.yml` writes
    only `DATAPROTECTION_CERTIFICATE` to `.env`; `compose.yaml` also requires `EMAIL_FROM` and
    `SMTP_HOST`. Fixed here before the first push.

## Excess: what came along and was not needed

1. **The notes example is woven through everything.** **(repeat, the biggest cost again)** Removing
   it touched about 30 test files: idempotency, audit, jobs, job restarts, real-time, impersonation,
   tenant admin, compliance, billing, localization, API keys, feature flags, API versions, and the
   k6 load test. Each had to be rewritten onto tickets, which took longer than the billing feature.
   Ten docs keep notes as their worked example; here they got a short "in this app" note on top.
   Suggest `--example none`, or infrastructure tests that bring their own tiny test-only endpoint.
2. **A second API version only for notes.** **(repeat)** `V2` and its document served only notes.
3. **A personal organization for every user.** Right for a notes app, odd for B2B: every agent gets
   an empty organization that is not a desk, and requests without `X-Organization-Id` land there.
   Suggest a tenancy setting for "organizations only".
4. **File endpoints the desk does not use.** `/v1/files`, tus uploads and signed links stayed (Ekin's
   tests cover them), but tickets store files only through their own routes.
5. **Full-text search is notes-only.** `--search` would have indexed notes; the desk uses `ILIKE`.

## Confusing: what cost time

1. **403 or 404 for another organization?** AGENTS.md says another organization's endpoints answer
   404, but the tenant middleware answers **403 "Not a member"** for an `X-Organization-Id` the
   caller does not belong to, which also tells them the organization exists. Tests here assert what
   Ekin does.
2. **Idempotency keys depend on whether an endpoint is inside an organization.** The scope is
   "caller@organization" only where the endpoint entered one; `POST /v1/desks` (outside any) scopes
   by caller alone. Ekin's own tests assumed the personal organization.
3. **The audit stores enums as numbers.** History reads `"Status": {"from": 0, "to": 2}`; the desk
   maps them back. **(repeat in spirit)** Booking's API enums came out as numbers too.
4. **"Never set `CreatedAt` by hand" vs sample data.** **(repeat)** Seeded tickets need past times,
   so the desk entities keep their own `OpenedAt`/`CreatedAt`, as booking did.
5. **Dependabot opens failing PRs on day one.** **(repeat)** On booking it opened eight; here
   `open-pull-requests-limit: 0` went in before the first push, so none were opened. Its `dotnet-ef`
   11 bump needs .NET 11 and would fail, so it is ignored here too.

## What a real support desk still needs that this app does not do

Email in (replying to the notification email), saved replies, SLAs and reports, a customer-facing
knowledge base, and single sign-on for agents. They were left out on purpose ([needs.md](needs.md)).

## Demo-only (not counted for or against Ekin)

So that every visitor can change anything without others seeing it:

- `Demo:Enabled` turns it on. Each browser tab gets its own PostgreSQL database, made with
  `CREATE DATABASE … TEMPLATE` from a seeded template, named by a random id kept in the tab's
  `sessionStorage` and sent as `X-Demo-Session` (or `?demo=` on the event stream). Idle copies are
  dropped after 45 minutes. `DatabaseRouting` points a request at its copy.
- The copies share the same ids, so real-time events are keyed by demo session too
  (`DemoRealtimeAudience`), and jobs run inline in the visitor's database.
- Emails go to an in-memory inbox per visitor (the "Emails" button in the bar), not out.
- The sign-in page offers every sample account in one click.
- The Ekin bar on top and its "How it's built" panel.

All of it lives in `src/SupportDesk.Api/Demo/` and `web/src/demo/`, and a real deployment leaves it off.

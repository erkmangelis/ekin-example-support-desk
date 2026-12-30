# SQL Server trial

A trial branch, not for merging: the support desk on Ekin 1.6.0 with `--db sqlserver` instead of
PostgreSQL, to find out what breaks or is missing in Ekin's SQL Server option. `main` stays on
PostgreSQL.

## How the switch was made

1. `ek update` from 1.5.0 to 1.6.0 (own commit). Five files had conflicts; 1.6.0 also needs an
   `ICountedMeter` for every meter that is not monthly, so storage got `StoredBytes`.
2. Ekin has no way to change an option after `ek new`. The switch was made by hand the way
   `ek update` works: the same options were generated twice with 1.6.0 (`--db postgres` and
   `--db sqlserver`), and the difference between the two was merged into the app file by file with
   `git merge-file`. 24 files changed, with 2 small conflicts (the docs intro and the user secrets id).
3. Migrations: the app's PostgreSQL migrations were replaced with Ekin's SQL Server ones, then one
   new `SupportDesk` migration added the desk tables.
4. The app's own PostgreSQL-only code (Ekin's switch cannot reach it):
   - `Ticket.Version` was PostgreSQL's `xmin` (`uint`); SQL Server's `rowversion` needs `ulong`.
   - Ticket search used `EF.Functions.ILike`; SQL Server has `Like`, which ignores case through the
     default collation, and `[` must be escaped too.
   - The demo (a database per visitor with `CREATE DATABASE ... TEMPLATE`) is PostgreSQL only. It
     still builds (plain `Npgsql` package) but only works on PostgreSQL. It is off unless
     `Demo:Enabled` is set.
5. `Program.cs` now prepares storage before the database, because the development seed stores the
   sample tickets' files. This was a bug on PostgreSQL too.

## Results

- `dotnet build -warnaserror`, `dotnet format --verify-no-changes`: pass.
- `dotnet test`: 373 passed, 1 skipped (the OpenAPI export, skipped on every database), on SQL
  Server 2022 CU21 in Testcontainers. Same count as on PostgreSQL.
- Ran the app against SQL Server Express in Docker: sample data, the help form, a customer ticket
  with Turkish text, emoji and a file, agent reply with an image, status and priority changes
  (rowversion), search with `[`, `%` and mixed case, CSV export, billing usage, Hangfire jobs
  (emails), backup and restore by hand.

## What breaks or is missing in Ekin

1. **The first `dotnet run` on an empty SQL Server crashes** (Ekin's untouched output too).
   Hangfire's storage connects before the EF migration creates the database, gets "Cannot open
   database", and SqlClient's connection pool then repeats that error for a while, so the host
   fails to start even after the migration made the database. The second start works. PostgreSQL
   never sees this because its image creates the database. Compose is fine (the migrator runs first).
2. **`scripts/backup.sh` fails on the default edition**: `BACKUP ... WITH COMPRESSION` is not
   supported on Express, which compose uses by default (`MSSQL_PID=Express`). Without
   `COMPRESSION` the backup and the documented restore work.
3. **No way to change the database after `ek new`**: `ek update` only moves between versions with
   the same options. Switching took two generated projects and a hand-made three-way merge.
4. **The app connects as `sa`** in compose and the README; there is no login with only the rights
   the app needs (PostgreSQL uses an `app` user that owns one database).
5. **Docs mention a Raspberry Pi / SD card** for backups, but compose says SQL Server has no ARM image.
6. **Nothing tells you which of your own code is PostgreSQL-only**: `xmin`/`uint` versions and
   `ILike` compile fine with Npgsql and only fail when you switch. `docs/database.md` could list
   the provider-specific pieces to look for.

What did not break: every Ekin feature this app uses (identity, shared tenancy and its filters,
plans and quotas, files on S3, SignalR, Hangfire, audit, export and deletion, approvals) works on
SQL Server with no code change beyond Ekin's own switch.

# Server

`src/Offbeat.Server` is the leaderboard server: ASP.NET Core minimal APIs on Postgres. It re-scores submitted runs with
the same `Offbeat.Core` code the client uses, so a score is never taken on the client's word.

## Running it on the homelab

1. Install Docker with the compose plugin.
2. `cp deploy/.env.example deploy/.env`, then set `POSTGRES_PASSWORD` (e.g. `openssl rand -base64 32`).
3. `docker compose -f deploy/compose.yaml --env-file deploy/.env up -d --build`
4. Point the reverse proxy at `http://127.0.0.1:8080` and have it terminate TLS. A proxy on the host reaches the server
   through the compose network's gateway, `172.30.0.1`, which is the default `TRUSTED_PROXY`; a proxy in a container on
   that network needs its own address (or `172.30.0.0/24`). Only trusted addresses' `X-Forwarded-For` /
   `X-Forwarded-Proto` are believed, and with none set, nobody's are.
5. Check `https://<your host>/healthz` says `{"status":"ok","database":"ok"}`.

The schema migrates itself on start-up, before anything is served. Several server instances can start at once: an
advisory lock means only one migrates. A server older than its database refuses to start rather than run on a schema it
doesn't know.

Back up the `database` volume (or `pg_dump`) on a schedule.

## Configuration

Everything is in the `Offbeat` section, so as environment variables:

| Variable | What |
|---|---|
| `Offbeat__Database` | Postgres connection string (required). |
| `Offbeat__TrustedProxies__0`, `__1`… | Reverse proxy addresses or networks (CIDR) whose forwarded headers are believed. None: nobody's. |
| `Offbeat__MinimumClientVersion` | Oldest client allowed to submit runs; empty for any. |
| `Offbeat__MigrateOnStart` | `false` to skip migrating on start-up (tests). |

## Endpoints

| | |
|---|---|
| `GET /healthz` | 200 when the database answers, 503 when it doesn't. |
| `GET /v1/version` | The server's version, the newest drill generator and tap log versions it can re-score, and the minimum client version. |

## Developing

Server tests that need Postgres run when `OFFBEAT_TEST_DATABASE` is a connection string to a server where the user may
create databases (each test makes and drops its own), e.g. with a throwaway container:

```
docker run --rm -d -p 5432:5432 -e POSTGRES_PASSWORD=dev postgres:17
set OFFBEAT_TEST_DATABASE=Host=localhost;Username=postgres;Password=dev;Database=postgres
dotnet test tests/Offbeat.Server.Tests
```

Without it they're skipped; CI's `server` job runs them against a Postgres service.

Migrations are `src/Offbeat.Server/Migrations/NNNN_name.sql`, applied in order, each in a transaction. Never edit one
that has shipped: add the next.

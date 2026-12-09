# Server

`src/Offbeat.Server` is the leaderboard server: ASP.NET Core minimal APIs on Postgres. It re-scores submitted runs with
the same `Offbeat.Core` code the client uses, so a score is never taken on the client's word.

## Running it on the homelab

1. Install Docker with the compose plugin.
2. `cp deploy/.env.example deploy/.env`, then set `POSTGRES_PASSWORD` (e.g. `openssl rand -base64 32`).
3. `docker compose -f deploy/compose.yaml --env-file deploy/.env up -d --build`
4. Point the reverse proxy at `http://127.0.0.1:8080` (or the `PORT` set in `.env`, if 8080 is taken) and have it terminate TLS.
   A proxy on the host reaches the server through the compose network's gateway, `172.30.0.1`, which is the default `TRUSTED_PROXY`; a proxy in a container on
   that network needs its own address (or `172.30.0.0/24`). Only trusted addresses' `X-Forwarded-For` /
   `X-Forwarded-Proto` are believed, and with none set, nobody's are.
5. Check `https://<your host>/healthz` says `{"status":"ok","database":"ok"}`.

The schema migrates itself on start-up, before anything is served. Several server instances can start at once: an
advisory lock means only one migrates. A server older than its database refuses to start rather than run on a schema it
doesn't know.

## Updating

`deploy/update.sh` pulls `main`, rebuilds and restarts the server. It stamps the latest release tag and the commit into
the image, so `GET /v1/version` says what's running.

## Backups

`deploy/backup.sh` dumps the database with `pg_dump` (custom format) into `~/backups/offbeat` and deletes dumps older
than 14 days (`KEEP_DAYS`). Run it once by hand first (it creates the folder the cron line logs to), then nightly from
the deploying user's crontab:

```cron
30 3 * * * /home/you/offbeat/deploy/backup.sh >> /home/you/backups/offbeat/backup.log 2>&1
```

The dumps sit on the same machine as the database, so they cover mistakes and corruption, not losing the disk: copy them
elsewhere too if the leaderboards matter.

To restore a dump, replacing everything in the database: stop the server (so nothing writes meanwhile), empty the schema
(a restore only drops what the dump has, and tables from later migrations left behind would stop the server starting),
restore in one transaction, and start the server again. It migrates anything newer on start-up.

```sh
cd ~/offbeat/deploy
dc="docker compose -f compose.yaml --env-file .env"
$dc stop server
$dc exec -T database psql -U offbeat -d offbeat -v ON_ERROR_STOP=1 \
  -c "DROP SCHEMA public CASCADE" -c "CREATE SCHEMA public AUTHORIZATION offbeat"
$dc exec -T database pg_restore -U offbeat -d offbeat --no-owner --single-transaction --exit-on-error \
  < ~/backups/offbeat/offbeat-YYYYMMDD-HHMMSS.dump
$dc start server
```

## Configuration

Everything is in the `Offbeat` section, so as environment variables:

| Variable | What |
|---|---|
| `Offbeat__Database` | Postgres connection string (required). |
| `Offbeat__TrustedProxies__0`, `__1`… | Reverse proxy addresses or networks (CIDR) whose forwarded headers are believed. None: nobody's. |
| `Offbeat__MinimumClientVersion` | Oldest client allowed to submit runs; empty for any. |
| `Offbeat__MigrateOnStart` | `false` to skip migrating on start-up (tests). |
| `Offbeat__PublicUrl` | How players reach the server, e.g. `https://offbeat.example.com`. Needed for sign-in. |
| `Offbeat__OsuClientId`, `Offbeat__OsuClientSecret` | The osu! OAuth application's (see below). The secret never leaves the server. |

## osu! sign-in

1. At https://osu.ppy.sh/home/account/edit#oauth, create an OAuth application whose callback URL is exactly
   `{PublicUrl}/v1/auth/callback`.
2. Put its client ID and secret in `deploy/.env` (`OSU_CLIENT_ID`, `OSU_CLIENT_SECRET`) with `PUBLIC_URL`, and restart.
3. In Offbeat, Account → enter the server's address → Sign in with osu!.

How it works:

1. Offbeat listens on a random loopback port (127.0.0.1) and asks the server to start a sign-in, sending the port and a
   random tag. It gets back a secret login ID and osu!'s sign-in address, which it opens in the browser.
2. osu! sends the browser to the server's callback. The server swaps the code for a token (with the client secret, which
   never leaves the server), reads who the player is (`/me`, the always-granted `identify` scope), revokes osu!'s token
   (identity is all it needs), and redirects the browser to `http://127.0.0.1:{port}/offbeat-sign-in` with the tag and a
   one-time completion code.
3. Offbeat, holding the login ID and now the code, completes the sign-in and gets a session token.

Someone who starts a sign-in and gets another player to follow the link gets nothing: the redirect, and its code, land
on that player's own machine. The tag means a web page poking the loopback port can't interfere. On a machine shared by
several Windows users, another user already listening on the port a sign-in comes back to could catch its code; that
needs local access and the player following a link they didn't start, and is accepted.

Session tokens last 180 days from their last use, are stored only as SHA-256 hashes, and are kept on the client in
Windows Credential Manager. Starting sign-ins is limited to 10 a minute per address.

## Endpoints

| | |
|---|---|
| `GET /healthz` | 200 when the database answers, 503 when it doesn't. |
| `GET /v1/version` | The server's version, the newest drill generator and tap log versions it can re-score, and the minimum client version. |
| `POST /v1/auth/start` | `{port, returnTag}` → `{loginId, authorizeUrl, expiresInSeconds}`. |
| `GET /v1/auth/callback` | Where osu! sends the player back; redirects to the client's loopback port with a code or an error. |
| `POST /v1/auth/complete` | `{loginId, code}` → `{sessionToken, player}`, once. |
| `GET /v1/me` | The signed-in player (`Authorization: Bearer {token}`). |
| `POST /v1/auth/logout` | Ends the session. |
| `GET /v1/runs/{id}/log` | A leaderboard run's tap log `{runId, drillId, player, overallDifficulty, completed, log}`, to race as a ghost: only a player's best on the board (finished, shown, not banned); 20 a minute per address. Resubmitting a served log from another account is flagged `replay` by the existing duplicate-log check. |
| `POST /v1/plans` | `{plan}` (a training plan as Offbeat writes it) → `{code}`. Signed in; checked and stored without drill seeds; 20 a day per player. |
| `GET /v1/plans/{code}` | `{code, plan, author, publishedAt}`. Codes are 8 characters (dashes, spaces and case ignored). Hidden plans and banned players' plans aren't served. |

## Moderation

Runs the plausibility checks question are kept as "flagged": off the leaderboards until someone looks. There's no admin
login to attack; moderation is a command line on the server itself:

```
docker compose -f deploy/compose.yaml exec server dotnet Offbeat.Server.dll admin <command>
```

| Command | |
|---|---|
| `flagged [limit]` | Runs waiting for review, oldest first. |
| `run <run id>` | One run in full, including how many others sent the same log. |
| `approve <run id> [note]` | Show a flagged run on the leaderboards. |
| `hide <run id> [note]` | Take a run off the leaderboards (it's kept). |
| `ban <player id> [note]` / `unban …` | A ban hides the player's runs, ends their sessions and stops them signing in. |
| `drills` | Ranked drills and challenges, with how many players each has. |
| `rank <spec.json> <od> <title…>` | Make a ranked drill from a drill spec (as `DrillJson` writes them). |
| `unrank <drill id> [note]` | Stop a drill taking runs; its board stays readable. |
| `hide-plan <code> [note]` | Stop a published plan being served. |
| `audit [limit]` | Everything above, and every automatic flag, newest first. |

Every change is written to the audit log with who ran it: inside the container that's always "app", so name yourself with
`docker compose … exec -e OFFBEAT_ADMIN=yourname server dotnet Offbeat.Server.dll admin …`. This week's challenge can't
be unranked (it retires itself when its week ends).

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

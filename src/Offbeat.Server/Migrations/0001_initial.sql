-- Players, their sessions, the drills that have leaderboards, submitted runs, and an audit trail.
-- Later features add their own migrations.

CREATE TABLE users (
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    osu_id      bigint NOT NULL UNIQUE,
    username    text NOT NULL,
    country     text,
    global_rank integer,
    created_at  timestamptz NOT NULL DEFAULT now(),
    last_seen   timestamptz NOT NULL DEFAULT now(),
    banned      boolean NOT NULL DEFAULT false
);

CREATE TABLE sessions (
    token_hash bytea PRIMARY KEY,
    user_id    bigint NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    created_at timestamptz NOT NULL DEFAULT now(),
    expires_at timestamptz NOT NULL,
    last_used  timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX sessions_by_user ON sessions (user_id);

-- A drill with a leaderboard: a fixed spec (seed included).
CREATE TABLE drills (
    id         bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    spec       jsonb NOT NULL,
    title      text NOT NULL,
    ranked     boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE runs (
    id             bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_id        bigint NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    drill_id       bigint NOT NULL REFERENCES drills (id),
    od             double precision NOT NULL,
    log            bytea NOT NULL,
    client_version text NOT NULL,
    completed      boolean NOT NULL,
    accuracy       double precision NOT NULL,
    unstable_rate  double precision NOT NULL,
    taps_per_second double precision NOT NULL,
    top_bpm        double precision NOT NULL,
    status         text NOT NULL DEFAULT 'ok' CHECK (status IN ('ok', 'flagged', 'hidden')),
    flags          text[] NOT NULL DEFAULT '{}',
    log_sha256     bytea NOT NULL,
    submitted_at   timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX runs_by_drill ON runs (drill_id, status);
CREATE INDEX runs_by_user ON runs (user_id, submitted_at);
-- The same player sending the same run twice is one run; another account sending it is a replay to flag, so findable.
CREATE UNIQUE INDEX runs_no_duplicates ON runs (user_id, log_sha256);
CREATE INDEX runs_by_log ON runs (log_sha256);

CREATE TABLE audit_log (
    id     bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    at     timestamptz NOT NULL DEFAULT now(),
    actor  text NOT NULL,
    action text NOT NULL,
    target text,
    detail jsonb
);

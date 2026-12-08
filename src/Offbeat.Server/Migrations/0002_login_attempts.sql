-- A sign-in in progress. The client listens on a loopback port; after osu! the server sends the browser there with a
-- one-time code, and only the client holding both the login ID and that code gets a session. Someone who starts a
-- sign-in and sends the link to another player gets nothing: the redirect lands on that player's own machine.
-- Secrets are stored hashed; the session token is made only when the client completes.
CREATE TABLE login_attempts (
    id_hash         bytea PRIMARY KEY,
    state           text NOT NULL UNIQUE,
    port            integer NOT NULL CHECK (port BETWEEN 1024 AND 65535),
    -- Echoed in the redirect, so the client can tell the real return from a web page poking its port.
    return_tag      text NOT NULL,
    claimed         boolean NOT NULL DEFAULT false,
    user_id         bigint REFERENCES users (id) ON DELETE CASCADE,
    completion_hash bytea,
    created_at      timestamptz NOT NULL DEFAULT now(),
    expires_at      timestamptz NOT NULL
);

CREATE INDEX login_attempts_by_expiry ON login_attempts (expires_at);
CREATE INDEX sessions_by_expiry ON sessions (expires_at);

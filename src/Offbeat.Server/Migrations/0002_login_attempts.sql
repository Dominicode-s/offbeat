-- A sign-in in progress: the client polls with its secret (stored hashed) until osu! has sent the player back with a
-- code. The session token is only made when the client collects it, so no usable token ever sits in the database.
CREATE TABLE login_attempts (
    id_hash    bytea PRIMARY KEY,
    state      text NOT NULL UNIQUE,
    user_id    bigint REFERENCES users (id) ON DELETE CASCADE,
    error      text,
    created_at timestamptz NOT NULL DEFAULT now(),
    expires_at timestamptz NOT NULL
);

CREATE INDEX login_attempts_by_expiry ON login_attempts (expires_at);

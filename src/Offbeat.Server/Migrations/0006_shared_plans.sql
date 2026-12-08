-- Training plans players have published, fetched by a short code.
CREATE TABLE shared_plans (
    code       text PRIMARY KEY CHECK (length(code) = 8),
    user_id    bigint NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    name       text NOT NULL,
    plan       jsonb NOT NULL,
    hidden     boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX shared_plans_by_user ON shared_plans (user_id, created_at);

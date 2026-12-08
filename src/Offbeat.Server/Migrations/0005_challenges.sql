-- Weekly challenges: a drill made fresh each week (same seed for everyone), ranked while its week runs.
CREATE TABLE challenges (
    id         bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    drill_id   bigint NOT NULL UNIQUE REFERENCES drills (id),
    starts_at  timestamptz NOT NULL UNIQUE,
    ends_at    timestamptz NOT NULL,
    CHECK (ends_at > starts_at)
);

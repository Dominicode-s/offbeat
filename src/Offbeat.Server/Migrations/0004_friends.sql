-- Players you follow, for the friends leaderboard. (osu!'s own friends list would need the friends.read scope; sign-in
-- asks only for identify.)
CREATE TABLE friends (
    user_id    bigint NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    friend_id  bigint NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, friend_id),
    CHECK (user_id <> friend_id)
);

CREATE INDEX runs_for_boards ON runs (drill_id, user_id) WHERE status = 'ok' AND completed;

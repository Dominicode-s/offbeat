-- Ranked drills are judged at one OD each, so every run on a leaderboard is comparable.
ALTER TABLE drills ADD COLUMN od double precision NOT NULL DEFAULT 8;

-- The first ranked drills (admin tooling adds more later). Seeds are fixed: everyone plays the same notes.
INSERT INTO drills (title, spec, od) VALUES
    ('Stream · 200 BPM · 256 notes', '{"kind":"stream","version":1,"seed":0,"bpm":200,"notes":256,"tapStyle":"Alternate"}'::jsonb, 8),
    ('Bursts · 210 BPM · 32 × 5', '{"kind":"burst","version":1,"seed":0,"bpm":210,"burstSize":5,"sizeVariation":0,"gapQuarters":3,"bursts":32,"tapStyle":"Alternate"}'::jsonb, 8),
    ('Deathstream · 180 BPM · 60 s', '{"kind":"deathstream","version":1,"seed":0,"startBpm":180,"endBpm":180,"seconds":60,"tapStyle":"Alternate"}'::jsonb, 8),
    ('Speed · 10 s', '{"kind":"speed-test","version":1,"seed":0,"seconds":10,"taps":null}'::jsonb, 8),
    ('Single-tap · 1/2 at 180', '{"kind":"single-tap","version":1,"seed":0,"bpm":180,"snap":"Half","notes":128}'::jsonb, 8),
    ('Alternate check · 190 BPM', '{"kind":"alternate-check","version":1,"seed":0,"bpm":190,"notes":128,"strict":true}'::jsonb, 8),
    ('Rhythm · 150 BPM · mixed', '{"kind":"rhythm","version":1,"seed":20261207,"bpm":150,"snaps":"Half, Third, Quarter, Rest","beats":64}'::jsonb, 8),
    ('BPM ladder · from 150', '{"kind":"bpm-ladder","version":1,"seed":0,"startBpm":150,"stepBpm":10,"notesPerSet":64,"maxUnstableRate":150,"maxSets":15,"tapStyle":"Alternate"}'::jsonb, 8);

-- What leaderboards rank and show, beyond 0001's columns.
ALTER TABLE runs
    ADD COLUMN keyed_accuracy double precision NOT NULL DEFAULT 0,
    ADD COLUMN top_set_ur double precision NOT NULL DEFAULT 0,
    ADD COLUMN mean_error_ms double precision NOT NULL DEFAULT 0,
    ADD COLUMN max_combo integer NOT NULL DEFAULT 0,
    ADD COLUMN wrong_keys integer NOT NULL DEFAULT 0;

-- A duplicate is the same player's same run on the same drill (matching the submission check).
DROP INDEX runs_no_duplicates;
CREATE UNIQUE INDEX runs_no_duplicates ON runs (user_id, drill_id, log_sha256);

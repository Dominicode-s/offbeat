-- Runs whose tap logs have been handed out (to race as ghosts): new submissions are checked against these for copies.
ALTER TABLE runs ADD COLUMN log_served boolean NOT NULL DEFAULT false;

CREATE INDEX runs_served ON runs (drill_id) WHERE log_served;

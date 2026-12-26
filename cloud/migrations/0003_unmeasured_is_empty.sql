-- The first version wrote -1 for "not measured". Empty is the honest value.
UPDATE sessions SET straightest = NULL WHERE straightest < 0;
UPDATE sessions SET pain = NULL WHERE pain < 0;
-- A check-up has no score, waves or success; it wrote zeros.
UPDATE sessions SET score = NULL, success_percent = NULL, avg_bend = NULL, done = NULL, planned = NULL, stage = NULL
  WHERE game LIKE 'Check%';

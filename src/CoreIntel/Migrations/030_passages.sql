-- Passages: what a file says, embedded for questions about a whole scope, which one symbol's vector cannot answer
-- (measured: docs/measurements/retrieval.md). Two kinds per file:
--   card  - the file as a whole, by its path, its symbols' names and the first lines of their doc comments;
--   chunk - a span of the file, cut where its symbols (or a document's headings) begin, never mid-symbol.
-- The vector tables (vec0, from sqlite-vec loaded per connection) are made at first use, as the symbols' are.
-- repo_id is on the row for the access filter, as symbol_embeddings has it.
CREATE TABLE IF NOT EXISTS passages (
  id           INTEGER PRIMARY KEY,
  file_id      INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
  repo_id      INTEGER NOT NULL REFERENCES repos(id) ON DELETE CASCADE,
  kind         TEXT NOT NULL,
  start_line   INTEGER NOT NULL,
  end_line     INTEGER NOT NULL,
  text_sha     TEXT NOT NULL,
  model        TEXT,
  dim          INTEGER,
  text_version TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_passages_file ON passages(file_id);
CREATE INDEX IF NOT EXISTS idx_passages_repo ON passages(repo_id, kind);

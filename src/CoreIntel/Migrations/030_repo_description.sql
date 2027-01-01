-- What GitLab says a repository is, in its own words: shown beside its path where a repository is chosen.
-- Empty until GitLab is next listed (each index pass does, and Admin's refresh).
ALTER TABLE repo_choices ADD COLUMN description TEXT;

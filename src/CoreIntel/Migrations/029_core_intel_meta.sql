-- The service is Core Intel from 8.4, core-intel inside: its key/value table follows. 028 made it code_intel_meta,
-- so a database of any age has it under that name by the time this runs.
ALTER TABLE code_intel_meta RENAME TO core_intel_meta;

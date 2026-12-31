ALTER TABLE bundles ADD COLUMN integrity_verdict TEXT
  CHECK (integrity_verdict IS NULL OR integrity_verdict IN ('clean', 'dirty', 'unverified_build', 'dev_build'));
ALTER TABLE bundles ADD COLUMN integrity_reasons TEXT
  CHECK (integrity_reasons IS NULL OR length(integrity_reasons) <= 2048);
ALTER TABLE bundles ADD COLUMN integrity_minisign INTEGER
  CHECK (integrity_minisign IS NULL OR integrity_minisign IN (0, 1));

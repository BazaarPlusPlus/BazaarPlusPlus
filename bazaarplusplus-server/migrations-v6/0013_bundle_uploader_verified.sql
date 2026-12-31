ALTER TABLE bundles ADD COLUMN uploader_verified INTEGER NOT NULL DEFAULT 0 CHECK (uploader_verified IN (0, 1));

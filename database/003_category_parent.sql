-- Run once after 002_mobile_refresh_tokens.sql on an existing database.
BEGIN;
ALTER TABLE categories ADD COLUMN IF NOT EXISTS "ParentId" uuid;

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ck_category_parent_not_self') THEN
        ALTER TABLE categories ADD CONSTRAINT ck_category_parent_not_self CHECK ("ParentId" IS NULL OR "ParentId" <> "Id");
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'FK_categories_categories_FundId_ParentId') THEN
        ALTER TABLE categories ADD CONSTRAINT "FK_categories_categories_FundId_ParentId"
            FOREIGN KEY ("FundId", "ParentId") REFERENCES categories ("FundId", "Id") ON DELETE RESTRICT;
    END IF;
END $$;

CREATE INDEX IF NOT EXISTS "IX_categories_FundId_ParentId" ON categories ("FundId", "ParentId");
COMMIT;

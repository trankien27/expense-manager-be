-- Run once after 001_initial_schema.sql on an existing database.
BEGIN;
CREATE TABLE mobile_refresh_tokens (
    "Id" uuid NOT NULL PRIMARY KEY,
    "FamilyId" uuid NOT NULL,
    "UserId" uuid NOT NULL REFERENCES users ("Id") ON DELETE CASCADE,
    "TokenHash" character varying(64) NOT NULL,
    "ExpiresAt" timestamp with time zone NOT NULL,
    "RevokedAt" timestamp with time zone,
    "CreatedAt" timestamp with time zone NOT NULL
);
CREATE UNIQUE INDEX "IX_mobile_refresh_tokens_TokenHash" ON mobile_refresh_tokens ("TokenHash");
CREATE INDEX "IX_mobile_refresh_tokens_FamilyId" ON mobile_refresh_tokens ("FamilyId");
CREATE INDEX "IX_mobile_refresh_tokens_UserId" ON mobile_refresh_tokens ("UserId");
COMMIT;

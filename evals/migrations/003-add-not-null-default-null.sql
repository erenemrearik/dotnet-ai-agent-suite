-- expect: ESG001
-- why: DEFAULT NULL does not fill a NOT NULL column, so the ADD still fails on a table with rows.

ALTER TABLE [Orders] ADD [Priority] int NOT NULL DEFAULT NULL;

-- expect: none
-- why: The table is created in the same script, so altering its column touches no rows.

CREATE TABLE [Coupons] ([Id] int NOT NULL PRIMARY KEY, [Code] nvarchar(20) NOT NULL);
ALTER TABLE [Coupons] ALTER COLUMN [Code] varchar(20) NOT NULL;

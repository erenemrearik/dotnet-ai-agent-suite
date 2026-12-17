-- expect: none
-- why: A non-persisted computed column stores nothing and is added as metadata only.

ALTER TABLE [Orders] ADD [TotalWithTax] AS ([Total] * 1.2);

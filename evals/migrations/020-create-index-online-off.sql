-- expect: ESG004
-- why: ONLINE = OFF is an offline build.

CREATE UNIQUE INDEX [IX_Customers_Email] ON [Customers] ([Email]) WITH (ONLINE = OFF);

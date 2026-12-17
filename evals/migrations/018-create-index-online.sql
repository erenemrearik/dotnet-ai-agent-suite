-- expect: none
-- why: ONLINE = ON keeps the table writable during the build.

CREATE INDEX [IX_Orders_CreatedAt] ON [Orders] ([CreatedAt]) WITH (ONLINE = ON);

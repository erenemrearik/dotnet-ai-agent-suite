-- expect: none
-- why: A scratch table created and dropped in the same script never held production data.

CREATE TABLE [#Staging] ([Id] int NOT NULL);
INSERT INTO [#Staging] ([Id]) VALUES (1);
DROP TABLE [#Staging];

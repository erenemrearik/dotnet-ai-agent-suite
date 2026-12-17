-- expect: none
-- why: UPDATE TOP (n) in a loop without an open transaction commits each batch.

WHILE 1 = 1
BEGIN
    UPDATE TOP (5000) [Orders] SET [TrackingCode] = CONCAT(N'TRK-', [Id]) WHERE [TrackingCode] IS NULL;
    IF @@ROWCOUNT = 0 BREAK;
END;

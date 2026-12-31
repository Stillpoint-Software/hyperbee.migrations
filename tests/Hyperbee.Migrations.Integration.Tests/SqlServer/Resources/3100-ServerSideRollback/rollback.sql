CREATE TABLE half_done (id int);
GO
-- The server rolls the whole transaction back when a conversion fails.
SELECT CONVERT(int, N'not a number');

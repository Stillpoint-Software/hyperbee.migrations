CREATE TABLE widget (id int IDENTITY PRIMARY KEY, name nvarchar(50) NOT NULL);
GO
-- CREATE VIEW must be the first statement in its batch.
CREATE VIEW widget_names AS SELECT name FROM widget;
GO

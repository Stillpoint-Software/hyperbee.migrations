-- The server knows where the body ends, so this needs no DELIMITER.
CREATE PROCEDURE add_widgets(IN total int)
BEGIN
    DECLARE i int DEFAULT 0;
    WHILE i < total DO
        INSERT INTO widget (name) VALUES ('seed');
        SET i = i + 1;
    END WHILE;
END;

CREATE INDEX ix_widget_name ON widget (name);

ALTER TABLE person ADD COLUMN full_name varchar(200) NULL;

-- The application still writes only the old columns. The triggers fill the new one for it.
CREATE TRIGGER person_insert BEFORE INSERT ON person FOR EACH ROW
    SET NEW.full_name = CONCAT(NEW.first_name, ' ', NEW.last_name);

CREATE TRIGGER person_update BEFORE UPDATE ON person FOR EACH ROW
    SET NEW.full_name = CONCAT(NEW.first_name, ' ', NEW.last_name);

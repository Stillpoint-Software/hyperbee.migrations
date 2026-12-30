-- First, because it fails while any row has no value, and then nothing has been dropped.
ALTER TABLE person MODIFY COLUMN full_name varchar(200) NOT NULL;

DROP TRIGGER person_insert;
DROP TRIGGER person_update;

ALTER TABLE person
    DROP COLUMN first_name,
    DROP COLUMN last_name;

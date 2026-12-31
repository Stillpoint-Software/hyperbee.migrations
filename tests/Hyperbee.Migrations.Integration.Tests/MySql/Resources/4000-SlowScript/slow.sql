-- MySQL ends a bare SELECT SLEEP without an error when it is stopped, so read it from rows.
SELECT SLEEP(30) FROM (SELECT 1 UNION ALL SELECT 2) t;
CREATE TABLE after_the_timeout (id int);

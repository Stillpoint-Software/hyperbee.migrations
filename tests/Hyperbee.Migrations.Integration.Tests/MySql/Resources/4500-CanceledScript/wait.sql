CREATE TABLE waiting (id int);
INSERT INTO waiting VALUES (1);
SELECT * FROM waiting WHERE SLEEP(30);
CREATE TABLE after_the_cancellation (id int);

BEGIN BATCH
    INSERT INTO shop.users (id, name, age) VALUES (1, 'O''Brien; -- not a comment', 41);
    INSERT INTO shop.users (id, name, age) VALUES (2, 'Ada', 36);
APPLY BATCH;

INSERT INTO widget (id, name) SELECT id + 1, 'second' FROM widget WHERE name = 'first';

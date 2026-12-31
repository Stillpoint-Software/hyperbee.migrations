/* The keyspace; and its tables. */
CREATE KEYSPACE shop WITH replication = {'class': 'SimpleStrategy', 'replication_factor': 1};
CREATE TABLE shop.users (id int PRIMARY KEY, name text, age int);

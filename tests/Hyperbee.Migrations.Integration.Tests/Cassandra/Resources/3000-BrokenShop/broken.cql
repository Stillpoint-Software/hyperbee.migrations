CREATE KEYSPACE shop WITH replication = {'class': 'SimpleStrategy', 'replication_factor': 1};
CREATE TABLE shop.broken (id nonsense PRIMARY KEY);
CREATE TABLE shop.never (id int PRIMARY KEY);

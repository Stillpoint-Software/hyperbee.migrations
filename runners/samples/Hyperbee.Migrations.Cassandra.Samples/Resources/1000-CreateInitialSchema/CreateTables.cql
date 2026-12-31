-- One node is enough for the sample. In production, use NetworkTopologyStrategy with three
-- replicas in each data center.
CREATE KEYSPACE IF NOT EXISTS sample
    WITH replication = {'class': 'SimpleStrategy', 'replication_factor': 1};

CREATE TABLE IF NOT EXISTS sample.users (
    id int PRIMARY KEY,
    name text,
    email text
);

CREATE TABLE IF NOT EXISTS sample.products (
    category text,
    name text,
    price decimal,
    PRIMARY KEY (category, name)
);

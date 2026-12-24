-- Create the users and products tables
CREATE TABLE users
(
    user_id      INTEGER PRIMARY KEY AUTOINCREMENT,
    name         TEXT,
    email        TEXT NOT NULL,
    active       INTEGER NOT NULL DEFAULT 0 CHECK (active IN (0, 1)),
    role         TEXT,
    created_date TEXT NOT NULL
);

CREATE TABLE products
(
    product_id   INTEGER PRIMARY KEY,
    name         TEXT,
    category     TEXT,
    price        NUMERIC,
    active       INTEGER NOT NULL DEFAULT 0 CHECK (active IN (0, 1)),
    created_date TEXT NOT NULL
);

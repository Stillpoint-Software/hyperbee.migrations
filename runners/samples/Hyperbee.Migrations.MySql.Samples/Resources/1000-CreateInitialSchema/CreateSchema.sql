-- MySQL commits each CREATE TABLE by itself, so IF NOT EXISTS lets this script run again
-- after a failure halfway.
CREATE TABLE IF NOT EXISTS users
(
    user_id      int AUTO_INCREMENT PRIMARY KEY,
    name         varchar(200),
    email        varchar(320) NOT NULL,
    active       boolean NOT NULL DEFAULT false,
    role         varchar(50),
    created_date datetime(6) NOT NULL
);

CREATE TABLE IF NOT EXISTS products
(
    product_id   int AUTO_INCREMENT PRIMARY KEY,
    name         varchar(200),
    category     varchar(100),
    price        decimal(10, 2),
    active       boolean NOT NULL DEFAULT false,
    created_date datetime(6) NOT NULL
);

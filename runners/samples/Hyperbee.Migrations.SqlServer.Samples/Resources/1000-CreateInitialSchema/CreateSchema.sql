-- CREATE SCHEMA must be the only statement in its batch, so GO ends the batch.
CREATE SCHEMA sample;
GO

CREATE TABLE sample.users
(
    user_id      int IDENTITY PRIMARY KEY,
    name         nvarchar(200),
    email        nvarchar(320) NOT NULL,
    active       bit NOT NULL DEFAULT 0,
    role         nvarchar(50),
    created_date datetimeoffset NOT NULL
);

CREATE TABLE sample.products
(
    product_id   int IDENTITY PRIMARY KEY,
    name         nvarchar(200),
    category     nvarchar(100),
    price        decimal(10, 2),
    active       bit NOT NULL DEFAULT 0,
    created_date datetimeoffset NOT NULL
);
GO

CREATE VIEW sample.active_users AS
    SELECT user_id, name, email FROM sample.users WHERE active = 1;

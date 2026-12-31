-- One ALTER TABLE per table: it adds all of its indexes or none.
ALTER TABLE users
    ADD UNIQUE INDEX ix_users_email (email),
    ADD INDEX ix_users_active (active),
    ADD INDEX ix_users_role (role);

ALTER TABLE products
    ADD INDEX ix_products_category (category),
    ADD INDEX ix_products_price (price);

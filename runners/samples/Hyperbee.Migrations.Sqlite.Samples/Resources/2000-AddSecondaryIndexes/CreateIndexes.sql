-- Index the users and products tables
CREATE UNIQUE INDEX ix_users_email ON users (email);
CREATE INDEX ix_users_active ON users (active);
CREATE INDEX ix_users_role ON users (role);
CREATE INDEX ix_products_category ON products (category);
CREATE INDEX ix_products_price ON products (price);

CREATE VIEW active_products AS
SELECT product_id, name, category, price
FROM products
WHERE active = 1;

-- A trigger body holds statements of its own
CREATE TRIGGER trg_products_price
BEFORE UPDATE OF price ON products
BEGIN
    SELECT CASE WHEN NEW.price < 0 THEN RAISE(ABORT, 'price cannot be negative') END;
END;

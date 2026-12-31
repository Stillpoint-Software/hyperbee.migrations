-- Create secondary indexes on the users and products tables
CREATE UNIQUE INDEX ix_users_email ON sample.users (email);
CREATE INDEX ix_users_active ON sample.users (active);
CREATE INDEX ix_users_role ON sample.users (role);
CREATE INDEX ix_products_category ON sample.products (category);
CREATE INDEX ix_products_price ON sample.products (price);

CREATE TABLE widget (id int AUTO_INCREMENT PRIMARY KEY, name varchar(50) NOT NULL);
CREATE VIEW widget_names AS SELECT name FROM widget;

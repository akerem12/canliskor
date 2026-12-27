-- A role for the server that can read and write rows, but not create, change or drop a table. Migrations then use the
-- owner's address (MIGRATION_DATABASE_URL), the server this one's (DATABASE_URL).
--
-- Run it once as the owner, after "migrate up", with a long random password in place of CHANGE-ME. On Neon use the SQL
-- editor: a role made with the console's own button gets far more rights than this.
create role canliskor_app login password 'CHANGE-ME';

revoke create on schema public from public;
grant usage on schema public to canliskor_app;
grant select, insert, update, delete on all tables in schema public to canliskor_app;
-- Which migrations are in is for the owner to write down.
revoke insert, update, delete on schema_migrations from canliskor_app;
-- The same for the tables that later migrations add.
alter default privileges in schema public grant select, insert, update, delete on tables to canliskor_app;

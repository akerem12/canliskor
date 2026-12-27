-- Gives every subscription an id and room for the hash of its owner's secret.
-- Only adds: existing rows keep everything, and the version before this one keeps working on the table (it leaves both
-- columns alone; a row it adds gets its id from the default).
alter table push_subscribers add column if not exists id uuid;
alter table push_subscribers add column if not exists secret_hash text;

-- The same id the server gives a row it reads before this has run (PostgresPushSubscriberStore), so a server that is
-- already running still means the same subscription afterwards. An id is no secret.
update push_subscribers set id = md5(endpoint)::uuid where id is null;
alter table push_subscribers alter column id set default gen_random_uuid(), alter column id set not null;
create unique index if not exists push_subscribers_id_key on push_subscribers (id);

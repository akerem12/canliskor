-- No subscriber is lost, only the ids and secrets; browsers get new ones on their next visit.
-- Going back to the version before doesn't need this: it works with the columns there.
drop index if exists push_subscribers_id_key;
alter table push_subscribers drop column if exists secret_hash;
alter table push_subscribers drop column if exists id;
